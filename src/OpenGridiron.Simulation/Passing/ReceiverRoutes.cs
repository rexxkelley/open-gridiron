// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Passing;

/// <summary>Next movement intent and the route cursor to carry into the following tick.</summary>
internal readonly record struct RouteStep(MoveIntent Intent, int Index);

/// <summary>
/// Authored route shapes and bounded route/chase guidance. The helpers only request an M1
/// <see cref="MoveIntent"/>; they never write a player pose.
/// </summary>
internal static class ReceiverRoutes
{
    internal const float TippedPassPursuitRangeMeters = 7f;

    internal const float ArrivalRadiusMeters = 0.45f;
    private const float PositionEpsilonMeters = 0.0001f;
    private const float SpeedEpsilonMetersPerSecond = 0.0001f;
    private const float InterceptArrivalSpeedMetersPerSecond = 2f;
    private const float MaximumPredictionSeconds = 10f;
    private const float PredictionStepSeconds = 1f / 60f;
    private const int MaximumPredictionSteps = 600;

    // Canonical offsets are meters for an offense attacking +X from a receiver aligned on the
    // +Y (left) half. Plan and Predict mirror lateral offsets for a receiver on the -Y half so
    // inside/outside routes stay relative to the formation. The first point is the anchor.
    private static readonly Vector2[] SlantPoints =
    [
        new(0f, 0f),
        new(1.2f, -0.45f),
        new(3.2f, -1.65f),
        new(5.2f, -3f)
    ];

    private static readonly Vector2[] StreakPoints =
    [
        new(0f, 0f),
        new(4.6f, 0f),
        new(9.1f, 0f),
        new(13.7f, 0f)
    ];

    private static readonly Vector2[] CurlPoints =
    [
        new(0f, 0f),
        new(4.6f, 0.15f),
        new(9.1f, 0.1f),
        new(7.8f, -0.5f)
    ];

    private static readonly Vector2[] OutPoints =
    [
        new(0f, 0f),
        new(4.6f, 0.15f),
        new(4.6f, 2.1f),
        new(4.6f, 3.7f)
    ];

    private static readonly Vector2[] DigPoints =
    [
        new(0f, 0f),
        new(4.6f, 0.15f),
        new(9.1f, 0.1f),
        new(9.1f, -1.9f),
        new(9.1f, -3.7f)
    ];

    private static readonly Vector2[] PostPoints =
    [
        new(0f, 0f),
        new(4.6f, 0.1f),
        new(9.1f, 0f),
        new(11.7f, -2f),
        new(14.4f, -4.1f)
    ];

    private static readonly Vector2[] CornerPoints =
    [
        new(0f, 0f),
        new(4.6f, -0.1f),
        new(9.1f, 0f),
        new(11.7f, 2f),
        new(14.4f, 4.1f)
    ];

    private static readonly Vector2[] FlatPoints =
    [
        new(0f, 0f),
        new(0.8f, 0.2f),
        new(0.8f, 1.8f),
        new(0.8f, 3.4f)
    ];

    private static readonly Vector2[] DragPoints =
    [
        new(0f, 0f),
        new(0.9f, -0.2f),
        new(3.2f, -2f),
        new(5.8f, -4f),
        new(8f, -5.4f)
    ];

    /// <summary>Nine authored polyline offsets in meters. The first point is the route anchor.</summary>
    internal static ReadOnlySpan<Vector2> Waypoints(RouteKind route) => route switch
    {
        RouteKind.Slant => SlantPoints,
        RouteKind.Streak => StreakPoints,
        RouteKind.Curl => CurlPoints,
        RouteKind.Out => OutPoints,
        RouteKind.Dig => DigPoints,
        RouteKind.Post => PostPoints,
        RouteKind.Corner => CornerPoints,
        RouteKind.Flat => FlatPoints,
        RouteKind.Drag => DragPoints,
        _ => throw new ArgumentOutOfRangeException(nameof(route), route, "Unknown route kind.")
    };

    internal static Vector3? Intercept(BallSnapshot ball, PlayerSnapshot receiver,
        PlayerPhysicalProperties physical, float dt) =>
        InterceptWithTime(ball, receiver, physical, dt)?.Point;

    internal readonly record struct BallIntercept(Vector3 Point, float Seconds);

    internal static BallIntercept? InterceptWithTime(BallSnapshot ball, PlayerSnapshot receiver,
        PlayerPhysicalProperties physical, float dt, float fallbackReachMeters = 3.6f)
    {
        if (ball.Phase is not (BallPhase.InFlight or BallPhase.Loose))
        {
            return null;
        }

        Vector2 receiverPos = new(receiver.PositionMeters.X, receiver.PositionMeters.Y);
        Vector2 receiverVel = new(receiver.VelocityMetersPerSecond.X, receiver.VelocityMetersPerSecond.Y);
        float maxHeight = physical.HeightMeters + 0.85f;
        float reachMargin = CatchAttributes.Reference.ReachMeters * 0.95f;
        float maxSprint = physical.MaxSprintSpeedMetersPerSecond;
        float accel = physical.AccelerationMetersPerSecondSquared * physical.GroundTraction;

        BallIntercept? bestPoint = null;
        float bestScore = float.MaxValue;
        BallIntercept? fallbackPoint = null;
        float fallbackGap = float.MaxValue;
        float idealHeight = physical.HeightMeters * 0.72f;
        for (float t = 0.06f; t <= 3.00f; t += 0.06f)
        {
            Vector3 future = FootballPhysics.PredictPosition(ball.PositionMeters, ball.VelocityMetersPerSecond,
                FootballProperties.Reference, dt, t);
            if (future.Z < 0.30f)
            {
                break;
            }

            if (future.Z > maxHeight)
            {
                continue;
            }

            Vector2 futurePlanar = new(future.X, future.Y);
            // Weight chest-height catch alignment heavily so receivers run to the true descending catch point
            // on arced Touch/Lob throws (never running past it to chase a ground-impact point), while keeping
            // a stride-continuity term so flat Bullet throws are caught smoothly in stride.
            Vector2 naturalPos = receiverPos + receiverVel * (t * 0.92f);
            float correctionDist = Vector2.Distance(futurePlanar, naturalPos);
            float directDist = Vector2.Distance(futurePlanar, receiverPos);
            float currentToward = directDist > 0.01f
                ? MathF.Max(0f, Vector2.Dot(receiverVel, (futurePlanar - receiverPos) / directDist))
                : receiverVel.Length();
            float directAttainable = MathF.Min(maxSprint, currentToward + accel * t * 0.78f) * t * 0.98f + reachMargin;
            float heightPenalty = MathF.Abs(future.Z - idealHeight) * 2.4f;
            float lowHeightPenalty = future.Z < 0.65f ? (0.65f - future.Z) * 4.0f : 0f;

            if (directDist <= directAttainable)
            {
                float score = 0.28f * correctionDist + heightPenalty + lowHeightPenalty;
                if (score < bestScore)
                {
                    bestScore = score;
                    bestPoint = new BallIntercept(future, t);
                }
            }
            else if (directDist <= directAttainable + fallbackReachMeters)
            {
                float gap = (directDist - directAttainable) + heightPenalty + lowHeightPenalty;
                if (gap < fallbackGap)
                {
                    fallbackGap = gap;
                    fallbackPoint = new BallIntercept(future, t);
                }
            }
        }

        return bestPoint ?? fallbackPoint;
    }

    /// <summary>
    /// Builds depth-scaled waypoints for 11v11 play execution while keeping the M2 canonical templates untouched.
    /// </summary>
    internal static int ScaledWaypoints(RouteKind route, float targetDepthMeters, Span<Vector2> destination, RouteMove move = RouteMove.None)
    {
        if (move != RouteMove.None)
        {
            return Intelligence.RouteMoves.Waypoints(move, targetDepthMeters, destination);
        }

        ReadOnlySpan<Vector2> canonical = Waypoints(route);
        int count = canonical.Length;
        float canonicalDepth = 0f;
        for (int i = 0; i < count; i++)
        {
            canonicalDepth = MathF.Max(canonicalDepth, canonical[i].X);
        }

        float scaleX = targetDepthMeters > 1.5f && canonicalDepth > 0.5f
            ? Math.Clamp(targetDepthMeters / canonicalDepth, 0.55f, 2.25f)
            : 1f;
        float scaleY = route is RouteKind.Post or RouteKind.Corner or RouteKind.Slant or RouteKind.Drag
            ? Math.Clamp(0.65f + 0.35f * scaleX, 0.8f, 1.55f)
            : 1f;

        for (int i = 0; i < count; i++)
        {
            destination[i] = new Vector2(canonical[i].X * scaleX, canonical[i].Y * scaleY);
        }

        return count;
    }

    /// <summary>
    /// 11v11 play route execution: respects authored assignment depth, continues smoothly past the break on
    /// moving routes instead of braking to a dead stop, adjusts curl sit windows away from zone defenders,
    /// and tracks reachable incoming passes cleanly.
    /// </summary>
    internal static RouteStep PlanForPlay(
        RouteKind route,
        Vector3 anchor,
        PlayerSnapshot player,
        int index,
        PlayerPhysicalProperties physical,
        BallIntercept? intercept,
        float targetDepthMeters,
        MatchSnapshot? context,
        out DecisionReason reason,
        out Vector2 aimPoint,
        RouteMove move = RouteMove.None)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(physical);
        Span<Vector2> pointsBuffer = stackalloc Vector2[8];
        int pointCount = ScaledWaypoints(route, targetDepthMeters, pointsBuffer, move);
        ReadOnlySpan<Vector2> points = pointsBuffer[..pointCount];

        float lateralSign = LateralSign(anchor);
        Vector2 position = new(player.PositionMeters.X, player.PositionMeters.Y);
        bool sitRoute = route == RouteKind.Curl;
        int cursor = index >= pointCount && !sitRoute
            ? pointCount
            : AdvanceCursor(points, anchor, lateralSign, position, index);

        if (!sitRoute && cursor == pointCount - 1)
        {
            Vector2 lastPoint = WorldPoint(points, pointCount - 1, anchor, lateralSign);
            Vector2 prevPoint = WorldPoint(points, pointCount - 2, anchor, lateralSign);
            Vector2 segDir = lastPoint - prevPoint;
            float segLen = segDir.Length();
            bool passedEnd = segLen > 0.01f &&
                Vector2.Dot(position - lastPoint, segDir / segLen) >= -0.35f &&
                Vector2.Distance(position, lastPoint) <= 2.2f;
            if (Vector2.Distance(position, lastPoint) <= 1.15f || passedEnd)
            {
                cursor = pointCount;
            }
        }

        if (intercept is { } requestedIntercept)
        {
            reason = DecisionReason.BallTrackAdjust;
            aimPoint = new Vector2(requestedIntercept.Point.X, requestedIntercept.Point.Y);
            Vector2 toBall = aimPoint - position;
            float dist = toBall.Length();
            if (dist <= 0.22f)
            {
                return new RouteStep(default, cursor);
            }

            // Kinematic arrival pacing: match the ball's arrival time so the receiver neither arrives late nor
            // sprints full-speed right past the catch point while the ball is still descending.
            Vector2 dir = toBall / dist;
            float maxSprint = physical.MaxSprintSpeedMetersPerSecond;
            float brake = physical.BrakingMetersPerSecondSquared * physical.GroundTraction;
            float requiredSpeed = dist / MathF.Max(requestedIntercept.Seconds, 0.08f);
            Vector2 vel = new(player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y);
            float towardSpeed = Vector2.Dot(vel, dir);
            float stoppingDist = towardSpeed > 0.5f ? towardSpeed * towardSpeed / (2f * brake) : 0f;

            // If we would overshoot the catch point before the ball arrives, brake smoothly into the catch pocket!
            if (requestedIntercept.Seconds > 0.14f && dist <= stoppingDist && requiredSpeed < maxSprint * 0.72f)
            {
                return new RouteStep(default, cursor);
            }

            float targetSpeed = MathF.Min(maxSprint, MathF.Max(requiredSpeed * 1.12f, 1.8f));
            bool trackSprint = requiredSpeed >= physical.MaxSpeedMetersPerSecond * 0.92f || dist > 3.5f;
            float speedCap = trackSprint ? maxSprint : physical.MaxSpeedMetersPerSecond;
            float trackIntensity = Math.Clamp(targetSpeed / MathF.Max(speedCap, 1f), 0.25f, 1f);
            return new RouteStep(new MoveIntent(dir.X * trackIntensity, dir.Y * trackIntensity, Sprint: trackSprint), cursor);
        }

        bool pastFinalWaypoint = !sitRoute && cursor >= pointCount;

        Vector2 target;
        float cornerSpeed;
        bool finalStop;
        if (!sitRoute && pastFinalWaypoint)
        {
            // Continue running smoothly along the post-break vector (clamped safely inside field bounds)
            // instead of stopping dead while the quarterback is still reading or the ball is in flight.
            Vector2 prev = WorldPoint(points, pointCount - 2, anchor, lateralSign);
            Vector2 last = WorldPoint(points, pointCount - 1, anchor, lateralSign);
            Vector2 runDir = last - prev;
            if (runDir.LengthSquared() < 0.001f)
            {
                runDir = Vector2.UnitX;
            }
            else
            {
                runDir = Vector2.Normalize(runDir);
            }

            Vector2 projected = position + runDir * 6.5f;
            const float sidelineLimit = 22.0f;
            const float endLineLimit = 46.0f;
            if (MathF.Abs(projected.Y) > sidelineLimit)
            {
                // Turn upfield along the sideline rather than running out of bounds.
                projected = new Vector2(
                    MathF.Min(endLineLimit, position.X + 5.5f),
                    Math.Clamp(position.Y, -sidelineLimit, sidelineLimit));
            }
            else
            {
                projected.X = MathF.Min(endLineLimit, projected.X);
            }

            target = projected;
            cornerSpeed = physical.MaxSprintSpeedMetersPerSecond;
            finalStop = false;
            reason = DecisionReason.RouteBreak;
        }
        else if (sitRoute && cursor >= pointCount - 1)
        {
            // Curl sits in the open zone window: shift subtly away from any defender sitting on top of the landmark.
            target = WorldPoint(points, pointCount - 1, anchor, lateralSign);
            if (context is not null)
            {
                Vector2 shift = ZoneSitAdjustment(target, player, context);
                target += shift;
            }

            cornerSpeed = 0f;
            finalStop = true;
            reason = DecisionReason.ZoneSitWindow;
        }
        else
        {
            target = WorldPoint(points, cursor, anchor, lateralSign);
            finalStop = sitRoute && cursor >= pointCount - 1;
            cornerSpeed = finalStop ? 0f : CornerSpeed(points, cursor);
            reason = cursor <= 1 ? DecisionReason.RouteStem : DecisionReason.RouteBreak;
        }

        aimPoint = target;
        Vector2 toTarget = target - position;
        float distance = toTarget.Length();
        if (distance <= PositionEpsilonMeters)
        {
            return new RouteStep(default, cursor);
        }

        Vector2 planarVelocity = new(player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y);
        float speed = planarVelocity.Length();
        float braking = physical.BrakingMetersPerSecondSquared * physical.GroundTraction;
        bool holding = finalStop && distance <= ArrivalRadiusMeters &&
            speed <= InterceptArrivalSpeedMetersPerSecond;
        bool stopping = finalStop && speed > SpeedEpsilonMetersPerSecond &&
            distance <= speed * speed / (2f * braking);
        if (holding || stopping)
        {
            return new RouteStep(default, cursor);
        }

        float approachSpeed = finalStop
            ? MathF.Sqrt(2f * braking * distance)
            : MathF.Sqrt(cornerSpeed * cornerSpeed + 2f * braking * distance);
        approachSpeed = MathF.Min(approachSpeed, physical.MaxSprintSpeedMetersPerSecond);
        Vector2 direction = toTarget / distance;
        float intensity = Math.Clamp(approachSpeed / physical.MaxSprintSpeedMetersPerSecond, 0.35f, 1f);
        bool sprint = !finalStop || distance > 2.5f;
        return new RouteStep(new MoveIntent(direction.X * intensity, direction.Y * intensity, Sprint: sprint), cursor);
    }

    /// <summary>
    /// A receiver knocked off his line does not go back for a point of the stem he is already past: he picks the route
    /// up from where he is.
    /// </summary>
    internal static int SkipPassed(RouteKind route, Vector3 anchor, PlayerSnapshot player, int index, float targetDepthMeters,
        RouteMove move = RouteMove.None)
    {
        Span<Vector2> buffer = stackalloc Vector2[8];
        ReadOnlySpan<Vector2> points = buffer[..ScaledWaypoints(route, targetDepthMeters, buffer, move)];
        float lateral = LateralSign(anchor);
        while (index < points.Length - 1 && points[index + 1].X > points[index].X)
        {
            Vector2 point = WorldPoint(points, index, anchor, lateral);
            if (player.PositionMeters.X < point.X - 0.15f || MathF.Abs(player.PositionMeters.Y - point.Y) > 2.5f)
            {
                break;
            }

            index++;
        }

        return index;
    }

    /// <summary>
    /// Depth-scaled, continuation-aware route projection matching <see cref="PlanForPlay"/> so quarterback
    /// anticipation leads agree with actual receiver motion.
    /// </summary>
    internal static Vector3 PredictForPlay(
        RouteKind route,
        Vector3 anchor,
        PlayerSnapshot player,
        int index,
        float seconds,
        PlayerPhysicalProperties physical,
        float targetDepthMeters,
        RouteMove move = RouteMove.None)
    {
        if (seconds <= 0f)
        {
            return player.PositionMeters;
        }

        Span<Vector2> pointsBuffer = stackalloc Vector2[8];
        int pointCount = ScaledWaypoints(route, targetDepthMeters, pointsBuffer, move);
        ReadOnlySpan<Vector2> points = pointsBuffer[..pointCount];

        float lateralSign = LateralSign(anchor);
        Vector2 position = new(player.PositionMeters.X, player.PositionMeters.Y);
        Vector2 velocity = new(player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y);
        bool sitRoute = route == RouteKind.Curl;
        int cursor = index >= pointCount && !sitRoute
            ? pointCount
            : AdvanceCursor(points, anchor, lateralSign, position, index);
        float remaining = MathF.Min(seconds, MaximumPredictionSeconds);
        float acceleration = physical.AccelerationMetersPerSecondSquared * physical.GroundTraction;
        float braking = physical.BrakingMetersPerSecondSquared * physical.GroundTraction;
        float maximumSpeed = physical.MaxSprintSpeedMetersPerSecond;

        for (int step = 0; step < MaximumPredictionSteps && remaining > 0; step++)
        {
            float dt = MathF.Min(PredictionStepSeconds, remaining);
            remaining -= dt;

            if (!sitRoute && cursor == pointCount - 1)
            {
                Vector2 lastPoint = WorldPoint(points, pointCount - 1, anchor, lateralSign);
                if (Vector2.Distance(position, lastPoint) <= 1.15f)
                {
                    cursor = pointCount;
                }
            }

            bool pastFinal = !sitRoute && cursor >= pointCount;
            Vector2 target;
            float cornerSpeed;
            bool finalStop;
            if (!sitRoute && pastFinal)
            {
                Vector2 prev = WorldPoint(points, pointCount - 2, anchor, lateralSign);
                Vector2 last = WorldPoint(points, pointCount - 1, anchor, lateralSign);
                Vector2 runDir = last - prev;
                runDir = runDir.LengthSquared() < 0.001f ? Vector2.UnitX : Vector2.Normalize(runDir);
                Vector2 projected = position + runDir * 6.5f;
                if (MathF.Abs(projected.Y) > 22.0f)
                {
                    projected = new Vector2(MathF.Min(46.0f, position.X + 5.5f), Math.Clamp(position.Y, -22.0f, 22.0f));
                }
                else
                {
                    projected.X = MathF.Min(46.0f, projected.X);
                }

                target = projected;
                cornerSpeed = maximumSpeed;
                finalStop = false;
            }
            else
            {
                target = WorldPoint(points, cursor, anchor, lateralSign);
                finalStop = sitRoute && cursor >= pointCount - 1;
                cornerSpeed = finalStop ? 0f : CornerSpeed(points, cursor);
            }

            Vector2 toTarget = target - position;
            float distance = toTarget.Length();
            float speed = velocity.Length();
            if (finalStop && distance <= ArrivalRadiusMeters && speed <= InterceptArrivalSpeedMetersPerSecond)
            {
                velocity = Vector2.Zero;
                break;
            }

            float allowed = finalStop
                ? MathF.Min(maximumSpeed, MathF.Sqrt(2f * braking * distance))
                : MathF.Min(maximumSpeed, MathF.Sqrt(cornerSpeed * cornerSpeed + 2f * braking * distance));
            Vector2 direction = distance <= PositionEpsilonMeters ? Vector2.Zero : toTarget / distance;
            Vector2 desired = direction * allowed;
            float budget = (allowed >= speed ? acceleration : braking) * dt;
            Vector2 difference = desired - velocity;
            float differenceLength = difference.Length();
            if (differenceLength > budget)
            {
                difference *= budget / differenceLength;
            }

            velocity += difference;
            float velocityLength = velocity.Length();
            if (velocityLength > maximumSpeed)
            {
                velocity *= maximumSpeed / velocityLength;
            }

            position += velocity * dt;
            while (cursor < pointCount - 1 &&
                Vector2.Distance(position, WorldPoint(points, cursor, anchor, lateralSign)) <= ArrivalRadiusMeters)
            {
                cursor++;
            }
        }

        return new Vector3(position.X, position.Y, 0f);
    }

    private static Vector2 ZoneSitAdjustment(Vector2 landmark, PlayerSnapshot receiver, MatchSnapshot context)
    {
        Vector2 repel = Vector2.Zero;
        foreach (PlayerSnapshot other in context.Players)
        {
            if (other.TeamId == receiver.TeamId)
            {
                continue;
            }

            Vector2 defPos = new(other.PositionMeters.X, other.PositionMeters.Y);
            Vector2 away = landmark - defPos;
            float dist = away.Length();
            if (dist is > 0.05f and < 2.6f)
            {
                float weight = (2.6f - dist) / 2.6f;
                // Bias lateral slide into the soft spot of zone rather than drifting deep into coverage.
                repel += new Vector2(away.X * 0.25f, away.Y) / dist * (1.8f * weight);
            }
        }

        float len = repel.Length();
        if (len > 1.8f)
        {
            repel *= 1.8f / len;
        }

        return repel;
    }

    /// <summary>
    /// Selects the next route or intercept target. The returned intent is applied through M1;
    /// speed is limited by the braking budget so sharp breaks and the route end are reachable.
    /// </summary>
    internal static RouteStep Plan(
        RouteKind route,
        Vector3 anchor,
        PlayerSnapshot player,
        int index,
        PlayerPhysicalProperties physical,
        Vector3? intercept)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(physical);
        if (!IsFinite(anchor))
        {
            throw new ArgumentOutOfRangeException(nameof(anchor));
        }

        ReadOnlySpan<Vector2> points = Waypoints(route);
        float lateralSign = LateralSign(anchor);
        Vector2 position = new(player.PositionMeters.X, player.PositionMeters.Y);
        int cursor = AdvanceCursor(points, anchor, lateralSign, position, index);

        bool intercepting = intercept.HasValue;
        Vector2 target;
        float cornerSpeed;
        bool finalApproach;
        if (intercept is { } requestedIntercept)
        {
            if (!IsFinite(requestedIntercept))
            {
                throw new ArgumentOutOfRangeException(nameof(intercept));
            }

            target = new Vector2(requestedIntercept.X, requestedIntercept.Y);
            cornerSpeed = InterceptArrivalSpeedMetersPerSecond;
            finalApproach = false;
        }
        else
        {
            target = WorldPoint(points, cursor, anchor, lateralSign);
            finalApproach = cursor >= points.Length - 1;
            cornerSpeed = finalApproach ? 0f : CornerSpeed(points, cursor);
        }

        Vector2 toTarget = target - position;
        float distance = toTarget.Length();
        if (distance <= PositionEpsilonMeters)
        {
            return new RouteStep(default, cursor);
        }

        Vector2 planarVelocity = new(player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y);
        float speed = planarVelocity.Length();
        float braking = physical.BrakingMetersPerSecondSquared * physical.GroundTraction;
        bool arrived = intercepting && distance <= ArrivalRadiusMeters;
        bool holding = finalApproach && distance <= ArrivalRadiusMeters &&
            speed <= InterceptArrivalSpeedMetersPerSecond;
        bool stopping = finalApproach && speed > SpeedEpsilonMetersPerSecond &&
            distance <= speed * speed / (2f * braking);
        if (arrived || holding || stopping)
        {
            return new RouteStep(default, cursor);
        }

        float approachSpeed = MathF.Sqrt(cornerSpeed * cornerSpeed + 2f * braking * distance);
        approachSpeed = MathF.Min(approachSpeed, physical.MaxSprintSpeedMetersPerSecond);
        Vector2 direction = toTarget / distance;
        float intensity = Math.Clamp(approachSpeed / physical.MaxSprintSpeedMetersPerSecond, 0f, 1f);
        var intent = new MoveIntent(direction.X * intensity, direction.Y * intensity, Sprint: true);
        return new RouteStep(intent, cursor);
    }

    /// <summary>
    /// Advisory planar projection of the receiver following the authored route. It uses a fixed
    /// 60 Hz integration step, the authored cut-speed budget and at most ten simulated seconds.
    /// </summary>
    internal static Vector3 Predict(
        RouteKind route,
        Vector3 anchor,
        PlayerSnapshot player,
        int index,
        float seconds,
        PlayerPhysicalProperties physical)
    {
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(physical);
        if (!IsFinite(anchor))
        {
            throw new ArgumentOutOfRangeException(nameof(anchor));
        }

        if (!float.IsFinite(seconds) || seconds < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(seconds));
        }

        if (seconds == 0)
        {
            return player.PositionMeters;
        }

        ReadOnlySpan<Vector2> points = Waypoints(route);
        float lateralSign = LateralSign(anchor);
        Vector2 position = new(player.PositionMeters.X, player.PositionMeters.Y);
        Vector2 velocity = new(player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y);
        int cursor = AdvanceCursor(points, anchor, lateralSign, position, index);
        float remaining = MathF.Min(seconds, MaximumPredictionSeconds);
        float acceleration = physical.AccelerationMetersPerSecondSquared * physical.GroundTraction;
        float braking = physical.BrakingMetersPerSecondSquared * physical.GroundTraction;
        float maximumSpeed = physical.MaxSprintSpeedMetersPerSecond;

        for (int step = 0; step < MaximumPredictionSteps && remaining > 0; step++)
        {
            float dt = MathF.Min(PredictionStepSeconds, remaining);
            remaining -= dt;

            Vector2 target = WorldPoint(points, cursor, anchor, lateralSign);
            Vector2 toTarget = target - position;
            float distance = toTarget.Length();
            bool finalApproach = cursor >= points.Length - 1;
            float speed = velocity.Length();
            if (finalApproach && distance <= ArrivalRadiusMeters &&
                speed <= InterceptArrivalSpeedMetersPerSecond)
            {
                velocity = Vector2.Zero;
                break;
            }

            float cornerSpeed = finalApproach ? 0f : CornerSpeed(points, cursor);
            float allowed = MathF.Min(
                maximumSpeed, MathF.Sqrt(cornerSpeed * cornerSpeed + 2f * braking * distance));
            Vector2 direction = distance <= PositionEpsilonMeters
                ? Vector2.Zero
                : toTarget / distance;
            Vector2 desired = direction * allowed;
            float budget = (allowed >= speed ? acceleration : braking) * dt;
            Vector2 difference = desired - velocity;
            float differenceLength = difference.Length();
            if (differenceLength > budget)
            {
                difference *= budget / differenceLength;
            }

            velocity += difference;
            float velocityLength = velocity.Length();
            if (velocityLength > maximumSpeed)
            {
                velocity *= maximumSpeed / velocityLength;
            }

            position += velocity * dt;
            while (cursor < points.Length - 1 &&
                Vector2.Distance(position, WorldPoint(points, cursor, anchor, lateralSign)) <= ArrivalRadiusMeters)
            {
                cursor++;
            }
        }

        return new Vector3(position.X, position.Y, 0f);
    }

    private static int AdvanceCursor(
        ReadOnlySpan<Vector2> points,
        Vector3 anchor,
        float lateralSign,
        Vector2 position,
        int index)
    {
        int cursor = Math.Clamp(index, 0, points.Length - 1);
        while (cursor < points.Length - 1 &&
            Vector2.Distance(position, WorldPoint(points, cursor, anchor, lateralSign)) <= ArrivalRadiusMeters)
        {
            cursor++;
        }

        return cursor;
    }

    private static Vector2 WorldPoint(ReadOnlySpan<Vector2> points, int index, Vector3 anchor, float lateralSign) =>
        new(anchor.X + points[index].X, anchor.Y + points[index].Y * lateralSign);

    private static float LateralSign(Vector3 anchor) => anchor.Y < 0 ? -1f : 1f;

    /// <summary>Largest route speed that can still reach the waypoint's outgoing cut.</summary>
    private static float CornerSpeed(ReadOnlySpan<Vector2> points, int cursor)
    {
        if (cursor <= 0 || cursor >= points.Length - 1)
        {
            return 20f;
        }

        Vector2 incoming = points[cursor] - points[cursor - 1];
        Vector2 outgoing = points[cursor + 1] - points[cursor];
        float incomingLength = incoming.Length();
        float outgoingLength = outgoing.Length();
        if (incomingLength <= PositionEpsilonMeters || outgoingLength <= PositionEpsilonMeters)
        {
            return 20f;
        }

        float cosine = Math.Clamp(Vector2.Dot(incoming, outgoing) / (incomingLength * outgoingLength), -1f, 1f);
        float turn = SimMath.Acos(cosine);
        return turn switch
        {
            <= 0.35f => 20f,
            <= 0.8f => 6.5f,
            <= 1.4f => 4f,
            <= 2f => 2.6f,
            <= 2.7f => 1.4f,
            _ => 0.7f
        };
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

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
        PlayerPhysicalProperties physical, float dt)
    {
        Vector2 offset = new(ball.PositionMeters.X - receiver.PositionMeters.X,
            ball.PositionMeters.Y - receiver.PositionMeters.Y);
        float seconds = Math.Clamp(offset.Length() / Math.Max(5, ball.VelocityMetersPerSecond.Length()), 0.08f, 0.58f);
        Vector3 future = FootballPhysics.PredictPosition(ball.PositionMeters, ball.VelocityMetersPerSecond,
            FootballProperties.Reference, dt, seconds);
        float reach = physical.MaxSpeedMetersPerSecond * seconds + CatchAttributes.Reference.ReachMeters;
        return future.Z is >= 0.40f and <= 2.65f &&
            Vector2.DistanceSquared(new(future.X, future.Y),
                new(receiver.PositionMeters.X, receiver.PositionMeters.Y)) <= reach * reach
            ? future
            : null;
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
        float turn = MathF.Acos(cosine);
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

// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Runtime.CompilerServices;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Passing;

internal readonly record struct ThrowPlan(Vector3 Aim, Vector3 Velocity, Vector3 Landing, bool Reachable);

/// <summary>
/// Deterministic quarterback release planning. The plan chooses a bounded launch velocity from
/// the requested style, leads a live receiver by its committed velocity and deflects the release
/// by seeded skill dispersion. Ball flight itself remains owned by <c>FootballPhysics</c>.
/// </summary>
internal static class Quarterback
{
    private const float MinimumReleaseSeconds = 0.16f;
    private const float MaximumReleaseSeconds = 0.48f;
    private const float MaximumPlacementMeters = 4f;
    private const float MaximumFlightSeconds = 8f;
    private const float TouchLaunchRadians = 0.384f;
    private const float LobLaunchRadians = 0.698f;
    // Short-throw timing: a 10 yard touch pass arrives in about 0.6 s and a 15 yard one in about 0.8 s, while a
    // lob still hangs about a quarter second longer. Past 30 m both styles keep their fixed-angle deep arcs.
    private const float TouchBaseSeconds = 0.27f;
    private const float TouchSecondsPerMeter = 0.037f;
    private const float LobBaseSeconds = 0.46f;
    private const float LobSecondsPerMeter = 0.044f;
    private const float DrivenArcBlendStartMeters = 13f;
    private const float DrivenArcBlendEndMeters = 30f;
    private const float ReferenceArmMetersPerSecond = 30f;
    private const float MaximumBulletMetersPerSecond = 24f;
    private const float SpeedTolerance = 0.002f;
    private const float HitToleranceMeters = 0.35f;
    /// <summary>Matches the M2-02 release/prediction ceiling; keeps the search inside physics validation.</summary>
    private const float MaximumBallSpeedMetersPerSecond = 50f;
    private const float GoldenRatio = 0.61803398875f;
    private const int VelocityIterations = 9;
    private const int MinimumTimeIterations = 18;
    private const int FeasibleTimeIterations = 14;
    private const int GoldenSectionIterations = 13;
    private const int ApproximationSamples = 17;
    private const int ApproximationRefinements = 2;

    internal static int PreparationTicks(QuarterbackAttributes skill, int tickRateHz)
    {
        ArgumentNullException.ThrowIfNull(skill);
        skill.Validate();
        if (tickRateHz is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(tickRateHz), "Tick rate must be between 1 and 1000 Hz.");
        }

        float seconds = MaximumReleaseSeconds - (MaximumReleaseSeconds - MinimumReleaseSeconds) * skill.ReleaseSpeed;
        return Math.Max(1, (int)Math.Ceiling(seconds * tickRateHz));
    }

    /// <summary>
    /// Computes the exact drag- and gravity-inclusive ballistic flight time for a planned throw style so
    /// route-lead prediction matches <see cref="Plan"/> without range/drag drift.
    /// </summary>
    internal static float EstimateFlightSeconds(
        Vector3 origin,
        Vector3 aim,
        PassStyle style,
        float velocityPreference,
        QuarterbackAttributes skill,
        FootballProperties ball,
        float dt)
    {
        float preference = Math.Clamp(velocityPreference, -1f, 1f);
        Vector3 fallback = FallbackDirection(0, origin, aim);
        FlightSolution solution = BuildTrajectory(
            origin, aim, skill.MaximumThrowMetersPerSecond, style, preference, ball, dt, fallback);
        return Math.Clamp(solution.Seconds, 0.12f, MaximumFlightSeconds);
    }

    internal static ThrowPlan Plan(
        PlayerSnapshot quarterback,
        Vector3 origin,
        PlayerSnapshot? receiver,
        Vector3 target,
        Vector2 placement,
        PassStyle style,
        float velocityPreference,
        QuarterbackAttributes skill,
        FootballProperties ball,
        Vector2 halfExtents,
        float dt,
        ref SplitMix64 random,
        float pressureFactor = 0f,
        float fullFieldDispersionScale = 1f)
    {
        ArgumentNullException.ThrowIfNull(quarterback);
        ArgumentNullException.ThrowIfNull(skill);
        ArgumentNullException.ThrowIfNull(ball);
        skill.Validate();
        ball.Validate();
        ValidatePose(quarterback, nameof(quarterback));
        ValidateFinite(origin, nameof(origin));
        ValidateFinite(target, nameof(target));
        ValidateFinite(placement, nameof(placement));
        if (!float.IsFinite(velocityPreference))
        {
            throw new ArgumentOutOfRangeException(nameof(velocityPreference), "Velocity preference must be finite.");
        }

        if (!Enum.IsDefined(style))
        {
            throw new ArgumentOutOfRangeException(nameof(style), "Unknown pass style.");
        }

        if (!float.IsFinite(dt) || dt is <= 0 or > 0.25f)
        {
            throw new ArgumentOutOfRangeException(nameof(dt), "The fixed step must be finite and in (0, 0.25] seconds.");
        }

        if (!IsFinite(halfExtents) || halfExtents.X <= 0 || halfExtents.Y <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(halfExtents), "Practice bounds must be finite and positive.");
        }

        float preference = Math.Clamp(velocityPreference, -1, 1);
        Vector3 requested = target + PlacementOffset(placement);
        if (!IsFinite(requested))
        {
            throw new ArgumentOutOfRangeException(nameof(target), "The requested target is outside the finite numeric range.");
        }

        float movement = MathF.Min(HorizontalSpeed(quarterback.VelocityMetersPerSecond) / 8f, 1.5f);
        float leadFactor = 0.55f + 0.45f * skill.Anticipation;
        Vector3 fallbackDirection = FallbackDirection(quarterback.HeadingRadians, origin, requested);

        Vector3 aim = requested;
        FlightSolution solution = BuildTrajectory(
            origin, aim, SkillSpeedBudget(skill, movement, OrientationPenalty(quarterback.HeadingRadians, origin, aim)),
            style, preference, ball, dt, fallbackDirection);

        if (receiver is not null)
        {
            Vector3 receiverVelocity = new(receiver.VelocityMetersPerSecond.X, receiver.VelocityMetersPerSecond.Y, 0);
            if (!solution.Feasible)
            {
                float estimate = MathF.Max(
                    solution.Seconds,
                    MathF.Min(HorizontalDistance(origin, requested) / NominalHorizontalSpeed(style), 2f));
                Vector3 lead = receiverVelocity * (estimate * leadFactor);
                Vector3 nextAim = requested + lead;
                if (IsFinite(nextAim))
                {
                    aim = nextAim;
                    float orientation = OrientationPenalty(quarterback.HeadingRadians, origin, aim);
                    solution = BuildTrajectory(
                        origin, aim, SkillSpeedBudget(skill, movement, orientation), style, preference, ball, dt, fallbackDirection);
                }
            }
            else
            {
                for (int pass = 0; pass < 3; pass++)
                {
                    if (!solution.Feasible)
                    {
                        break;
                    }

                    Vector3 lead = receiverVelocity * (solution.Seconds * leadFactor);
                    Vector3 nextAim = requested + lead;
                    if (!IsFinite(nextAim) || Vector3.Distance(nextAim, aim) <= 0.01f)
                    {
                        break;
                    }

                    aim = nextAim;
                    float orientation = OrientationPenalty(quarterback.HeadingRadians, origin, aim);
                    solution = BuildTrajectory(
                        origin, aim, SkillSpeedBudget(skill, movement, orientation), style, preference, ball, dt, fallbackDirection);
                }
            }
        }

        bool withinBounds = MathF.Abs(aim.X) <= halfExtents.X + 0.001f && MathF.Abs(aim.Y) <= halfExtents.Y + 0.001f;
        bool reachable = solution.Feasible && withinBounds && aim.Z >= 0;
        Vector3 velocity = solution.Velocity;
        if (!reachable)
        {
            velocity = BestApproximation(
                origin, aim,
                SkillSpeedBudget(skill, movement, OrientationPenalty(quarterback.HeadingRadians, origin, aim)),
                ball, halfExtents, dt, fallbackDirection);
        }

        float orientationPenalty = OrientationPenalty(quarterback.HeadingRadians, origin, aim);
        float aimDistance = HorizontalDistance(origin, aim);
        velocity = Disperse(velocity, skill, movement, orientationPenalty, aimDistance, style, ref random,
            pressureFactor, fullFieldDispersionScale, quarterback.PlayerId.Value);
        velocity = ClampSpeed(velocity, SkillSpeedBudget(skill, movement, orientationPenalty));
        if (!IsFinite(velocity))
        {
            velocity = fallbackDirection * MathF.Min(1, skill.MaximumThrowMetersPerSecond);
        }

        Vector3 landing = FootballPhysics.PredictLanding(origin, velocity, ball, halfExtents, dt);
        if (!IsFinite(landing))
        {
            landing = origin;
        }

        return new ThrowPlan(aim, velocity, landing, reachable);
    }

    private static Vector3 PlacementOffset(Vector2 placement)
    {
        double x = placement.X;
        double y = placement.Y;
        double length = Math.Sqrt(x * x + y * y);
        if (length <= MaximumPlacementMeters)
        {
            return new Vector3(placement.X, placement.Y, 0);
        }

        double scale = MaximumPlacementMeters / length;
        return new Vector3((float)(x * scale), (float)(y * scale), 0);
    }

    private static float SkillSpeedBudget(QuarterbackAttributes skill, float movement, float orientationPenalty)
    {
        float movingFactor = 1 - 0.15f * movement * (1 - skill.MovingStrength);
        float orientationFactor = 1 - 0.10f * orientationPenalty * skill.OrientationSensitivity;
        return skill.MaximumThrowMetersPerSecond * MathF.Max(movingFactor * orientationFactor, 0.55f);
    }

    private static float NominalHorizontalSpeed(PassStyle style) => style switch
    {
        PassStyle.Bullet => 24f,
        PassStyle.Lob => 11f,
        _ => 17f
    };

    private static float OrientationPenalty(double headingRadians, Vector3 origin, Vector3 aim)
    {
        Vector2 facing = new((float)SimMath.Cos(headingRadians), (float)SimMath.Sin(headingRadians));
        Vector2 direction = PlanarDirection(origin, aim);
        if (direction.LengthSquared() <= 0.000001f)
        {
            return 0;
        }

        float alignment = Math.Clamp(Vector2.Dot(facing, direction), -1, 1);
        return (1 - alignment) * 0.5f;
    }

    private static Vector3 FallbackDirection(double headingRadians, Vector3 origin, Vector3 aim)
    {
        Vector2 facing = new((float)SimMath.Cos(headingRadians), (float)SimMath.Sin(headingRadians));
        Vector2 direction = PlanarDirection(origin, aim);
        if (direction.LengthSquared() > 0.000001f)
        {
            return new Vector3(direction.X, direction.Y, 0);
        }

        return new Vector3(facing.X, facing.Y, 0);
    }

    private static Vector2 PlanarDirection(Vector3 origin, Vector3 aim)
    {
        double x = (double)aim.X - origin.X;
        double y = (double)aim.Y - origin.Y;
        double length = Math.Sqrt(x * x + y * y);
        if (!double.IsFinite(length) || length <= 1e-9)
        {
            return Vector2.Zero;
        }

        return new Vector2((float)(x / length), (float)(y / length));
    }

    private static FlightSolution BuildTrajectory(
        Vector3 origin,
        Vector3 aim,
        float speedBudget,
        PassStyle style,
        float preference,
        FootballProperties ball,
        float dt,
        Vector3 fallbackDirection)
    {
        float horizontalDistance = HorizontalDistance(origin, aim);
        float verticalDistance = aim.Z - origin.Z;
        if (horizontalDistance <= 0.01f && MathF.Abs(verticalDistance) <= 0.01f)
        {
            return new FlightSolution(fallbackDirection * MathF.Min(2, speedBudget), dt, false);
        }

        float gravity = MathF.Max(ball.GravityMetersPerSecondSquared, 0.001f);
        float floorSeconds = MathF.Max(dt, horizontalDistance / MathF.Max(speedBudget, 0.001f));
        if (!float.IsFinite(floorSeconds) || floorSeconds > MaximumFlightSeconds)
        {
            return new FlightSolution(fallbackDirection * speedBudget, dt, false);
        }

        float optimumSeconds = MathF.Sqrt(2 * MathF.Max(MathF.Max(horizontalDistance, MathF.Abs(verticalDistance)), 0.05f) / gravity);
        float ceilingSeconds = MathF.Min(
            MaximumFlightSeconds,
            MathF.Max(optimumSeconds * 2.4f, floorSeconds + 2 * dt));
        if (ceilingSeconds <= floorSeconds)
        {
            ceilingSeconds = floorSeconds + dt;
        }

        FlightSolution floorSolution = RequiredVelocity(origin, aim, floorSeconds, ball, dt);
        FlightSolution ceilingSolution = RequiredVelocity(origin, aim, ceilingSeconds, ball, dt);

        FlightSolution best = floorSolution.Within(speedBudget)
            ? floorSolution
            : ceilingSolution.Within(speedBudget)
                ? ceilingSolution
                : floorSolution.Error <= ceilingSolution.Error ? floorSolution : ceilingSolution;
        float bestSpeed = best.Speed;
        float left = floorSeconds;
        float right = ceilingSeconds;
        for (int i = 0; i < GoldenSectionIterations && right - left > 0.0005f; i++)
        {
            float first = right - GoldenRatio * (right - left);
            float second = left + GoldenRatio * (right - left);
            FlightSolution firstSolution = RequiredVelocity(origin, aim, first, ball, dt);
            FlightSolution secondSolution = RequiredVelocity(origin, aim, second, ball, dt);
            if (firstSolution.Speed < bestSpeed && firstSolution.Error <= HitToleranceMeters)
            {
                best = firstSolution;
                bestSpeed = firstSolution.Speed;
            }

            if (secondSolution.Speed < bestSpeed && secondSolution.Error <= HitToleranceMeters)
            {
                best = secondSolution;
                bestSpeed = secondSolution.Speed;
            }

            if (firstSolution.Speed <= secondSolution.Speed)
            {
                right = second;
            }
            else
            {
                left = first;
            }
        }

        if (best.Speed > speedBudget * (1 + SpeedTolerance) || best.Error > HitToleranceMeters)
        {
            return new FlightSolution(best.Velocity, best.Seconds, false);
        }

        float minimumSeconds = best.Seconds;
        if (floorSolution.Speed <= speedBudget * (1 + SpeedTolerance) && floorSolution.Error <= HitToleranceMeters)
        {
            minimumSeconds = floorSeconds;
        }
        else
        {
            float lower = floorSeconds;
            float upper = minimumSeconds;
            for (int i = 0; i < MinimumTimeIterations && upper - lower > 0.0002f; i++)
            {
                float middle = (lower + upper) * 0.5f;
                FlightSolution candidate = RequiredVelocity(origin, aim, middle, ball, dt);
                if (candidate.Speed <= speedBudget * (1 + SpeedTolerance) && candidate.Error <= HitToleranceMeters)
                {
                    upper = middle;
                }
                else
                {
                    lower = middle;
                }
            }

            minimumSeconds = upper;
        }

        float arcSeconds = MathF.Sqrt(2 * MathF.Max(horizontalDistance, 0.1f) / gravity);
        float styleSeconds = StyleFlightSeconds(
            style, minimumSeconds, speedBudget, horizontalDistance, verticalDistance, gravity, arcSeconds, preference);
        styleSeconds = Math.Clamp(styleSeconds, minimumSeconds, MathF.Max(minimumSeconds, MaximumFlightSeconds));
        FlightSolution desired = RequiredVelocity(origin, aim, styleSeconds, ball, dt);
        if (!desired.Within(speedBudget) || desired.Error > HitToleranceMeters)
        {
            if (styleSeconds > best.Seconds)
            {
                float lower = best.Seconds;
                float upper = styleSeconds;
                for (int i = 0; i < FeasibleTimeIterations && upper - lower > 0.0002f; i++)
                {
                    float middle = (lower + upper) * 0.5f;
                    FlightSolution candidate = RequiredVelocity(origin, aim, middle, ball, dt);
                    if (candidate.Within(speedBudget) && candidate.Error <= HitToleranceMeters)
                    {
                        lower = middle;
                    }
                    else
                    {
                        upper = middle;
                    }
                }

                desired = RequiredVelocity(origin, aim, lower, ball, dt);
            }
            else
            {
                desired = RequiredVelocity(origin, aim, minimumSeconds, ball, dt);
            }
        }

        bool feasible = desired.Within(speedBudget) && desired.Error <= HitToleranceMeters;
        return new FlightSolution(desired.Velocity, desired.Seconds, feasible);
    }

    /// <summary>
    /// Bullet uses a crisp, nearly flat trajectory. Deep touch and lob throws aim at the flight time of a 22- and
    /// 40-degree launch, giving them distinct, readable arcs. A fixed launch angle makes short throws float
    /// (a 22-degree, 10-yard touch pass hangs for almost a second), so short and intermediate touch and lob
    /// throws instead use a driven, distance-proportional flight time that blends into the arc between
    /// <see cref="DrivenArcBlendStartMeters"/> and <see cref="DrivenArcBlendEndMeters"/>. A stronger arm drives
    /// the short throws a little quicker.
    /// </summary>
    private static float StyleFlightSeconds(
        PassStyle style,
        float minimumSeconds,
        float speedBudget,
        float horizontalDistance,
        float verticalDistance,
        float gravity,
        float arcSeconds,
        float preference)
    {
        float bias = 1 - 0.10f * preference;
        float armScale = Math.Clamp(1f + 0.5f * (ReferenceArmMetersPerSecond / MathF.Max(speedBudget, 1f) - 1f),
            0.9f, 1.15f);
        float arcBlend = SmoothStep(DrivenArcBlendStartMeters, DrivenArcBlendEndMeters, horizontalDistance);
        float touchArc = FlightSecondsForElevation(
            horizontalDistance, verticalDistance, TouchLaunchRadians, gravity, arcSeconds * 0.62f);
        float touchDriven = (TouchBaseSeconds + TouchSecondsPerMeter * horizontalDistance) * armScale;
        float touchSeconds = MathF.Max(
            minimumSeconds,
            (touchDriven + (touchArc - touchDriven) * arcBlend) * bias);
        // Bullet uses a crisp, flat trajectory scaled by available speed budget so off-axis or moving throws
        // lose release velocity proportionally while staying catchable on short/intermediate throws.
        float budgetScale = Math.Clamp(speedBudget / 30f, 0.55f, 1.15f);
        float bulletTargetSpeed = Math.Clamp(19.5f + horizontalDistance * 0.22f, 19.5f, 26.0f) *
            budgetScale * (1 + 0.08f * preference);
        // Floor the flight time at the catchable bullet speed after arm, preference and touch-ceiling scaling:
        // a strong arm otherwise fired short bullets near 29 m/s, above the receiver catch envelope, so the
        // ball passed through the receiver and landed several metres long (GF-26).
        float bulletSeconds = MathF.Max(
            Math.Clamp(
                horizontalDistance / MathF.Max(bulletTargetSpeed, 1f),
                minimumSeconds,
                MathF.Max(minimumSeconds, touchSeconds * 0.82f)),
            horizontalDistance / MaximumBulletMetersPerSecond);
        float lobArc = FlightSecondsForElevation(
            horizontalDistance, verticalDistance, LobLaunchRadians, gravity, arcSeconds * 0.95f);
        float lobDriven = (LobBaseSeconds + LobSecondsPerMeter * horizontalDistance) * armScale;
        return style switch
        {
            PassStyle.Bullet => MathF.Max(minimumSeconds, bulletSeconds * (1 + 0.08f * MathF.Max(0, -preference))),
            PassStyle.Touch => touchSeconds,
            PassStyle.Lob => MathF.Max(
                touchSeconds * 1.2f,
                (lobDriven + (lobArc - lobDriven) * arcBlend) * bias),
            _ => minimumSeconds
        };
    }

    private static float SmoothStep(float edge0, float edge1, float value)
    {
        float t = Math.Clamp((value - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float FlightSecondsForElevation(
        float horizontalDistance, float verticalDistance, float elevationRadians, float gravity, float fallbackSeconds)
    {
        float rise = horizontalDistance * SimMath.Tan(elevationRadians) - verticalDistance;
        return rise > 0.01f ? MathF.Sqrt(2 * rise / gravity) : fallbackSeconds;
    }

    private static FlightSolution RequiredVelocity(
        Vector3 origin,
        Vector3 aim,
        float seconds,
        FootballProperties ball,
        float dt)
    {
        if (!float.IsFinite(seconds) || seconds <= 0)
        {
            return new FlightSolution(Vector3.Zero, MathF.Max(seconds, dt), false);
        }

        Vector3 delta = aim - origin;
        float inverseSeconds = 1f / seconds;
        var velocity = new Vector3(
            delta.X * inverseSeconds,
            delta.Y * inverseSeconds,
            delta.Z * inverseSeconds + 0.5f * ball.GravityMetersPerSecondSquared * seconds);
        float error = float.MaxValue;
        for (int i = 0; i < VelocityIterations; i++)
        {
            if (!IsFinite(velocity) || velocity.Length() > MaximumBallSpeedMetersPerSecond)
            {
                return new FlightSolution(velocity, seconds, false);
            }

            Vector3 predicted = FootballPhysics.PredictPosition(origin, velocity, ball, dt, seconds);
            if (!IsFinite(predicted) || !IsFinite(velocity))
            {
                return new FlightSolution(Vector3.Zero, seconds, false);
            }

            Vector3 residual = aim - predicted;
            error = residual.Length();
            if (error <= 0.005f)
            {
                break;
            }

            velocity += residual * (0.85f * inverseSeconds);
            if (velocity.Length() > MaximumBallSpeedMetersPerSecond)
            {
                return new FlightSolution(velocity, seconds, false);
            }
        }

        if (!IsFinite(velocity) || error > 0.005f)
        {
            if (!IsFinite(velocity) || velocity.Length() > MaximumBallSpeedMetersPerSecond)
            {
                return new FlightSolution(Vector3.Zero, seconds, false);
            }

            Vector3 finalPosition = FootballPhysics.PredictPosition(origin, velocity, ball, dt, seconds);
            error = IsFinite(finalPosition) ? Vector3.Distance(finalPosition, aim) : float.MaxValue;
        }

        return new FlightSolution(velocity, seconds, error <= HitToleranceMeters, error);
    }

    private static Vector3 BestApproximation(
        Vector3 origin,
        Vector3 aim,
        float speedBudget,
        FootballProperties ball,
        Vector2 halfExtents,
        float dt,
        Vector3 fallbackDirection)
    {
        Vector2 planar = PlanarDirection(origin, aim);
        if (planar.LengthSquared() <= 0.000001f)
        {
            planar = new Vector2(fallbackDirection.X, fallbackDirection.Y);
        }

        if (planar.LengthSquared() <= 0.000001f)
        {
            planar = Vector2.UnitX;
        }
        else
        {
            planar = Vector2.Normalize(planar);
        }

        float bestAngle = 0.6f;
        float bestDistance = float.MaxValue;
        float lower = -0.35f;
        float upper = 1.48f;
        for (int refinement = 0; refinement <= ApproximationRefinements; refinement++)
        {
            float step = (upper - lower) / (ApproximationSamples - 1);
            for (int i = 0; i < ApproximationSamples; i++)
            {
                float angle = lower + step * i;
                Vector3 velocity = LaunchAtAngle(planar, speedBudget, angle);
                Vector3 landing = FootballPhysics.PredictLanding(origin, velocity, ball, halfExtents, dt);
                if (!IsFinite(landing))
                {
                    continue;
                }

                float distance = Vector3.Distance(landing, aim);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestAngle = angle;
                }
            }

            lower = MathF.Max(-0.35f, bestAngle - step * 2);
            upper = MathF.Min(1.48f, bestAngle + step * 2);
        }

        return LaunchAtAngle(planar, speedBudget, bestAngle);
    }

    private static Vector3 LaunchAtAngle(Vector2 direction, float speed, float elevationRadians)
    {
        float horizontal = speed * SimMath.Cos(elevationRadians);
        return new Vector3(direction.X * horizontal, direction.Y * horizontal, speed * SimMath.Sin(elevationRadians));
    }

    private static Vector3 Disperse(
        Vector3 velocity,
        QuarterbackAttributes skill,
        float movement,
        float orientationPenalty,
        float distanceMeters,
        PassStyle style,
        ref SplitMix64 random,
        float pressureFactor,
        float fullFieldDispersionScale,
        int actor)
    {
        float speed = velocity.Length();
        if (speed <= 0.0001f)
        {
            return velocity;
        }

        float baseSigma = (1 - skill.Accuracy) * 0.044f
            + (1 - skill.Mechanics) * 0.014f
            + 0.0006f;
        float movementSigma = MathF.Min(movement, 1.5f) * (1 - skill.MovingAccuracy) * 0.068f
            * (1.25f - 0.5f * skill.Footwork);
        float stationaryScale = movement < 0.25f ? 0.45f : 1f;
        float orientationSigma = orientationPenalty * skill.OrientationSensitivity * 0.048f * stationaryScale;
        float distanceSigma = MathF.Min(distanceMeters / 35f, 1.6f) * 0.0075f;
        float pressureSigma = Math.Clamp(pressureFactor, 0f, 1f) * 0.044f;
        float styleFactor = style switch
        {
            PassStyle.Bullet => 0.88f,
            PassStyle.Lob => 1.18f,
            _ => 1f
        };
        float sigma = ((baseSigma + movementSigma + orientationSigma + distanceSigma) * fullFieldDispersionScale +
            pressureSigma) * styleFactor;

        float yaw = BoundedNormal(ref random, DrawSite.QbDispersionYaw, actor) * sigma;
        float pitch = BoundedNormal(ref random, DrawSite.QbDispersionPitch, actor) * sigma * 0.56f;
        float movingSpeedSigma = MathF.Min(movement, 1.5f) * (1 - skill.MovingAccuracy) * 0.012f;
        float speedError = BoundedNormal(ref random, DrawSite.QbDispersionSpeed, actor) * (0.005f + 0.018f * (1 - skill.Mechanics) + movingSpeedSigma);

        float yawCosine = SimMath.Cos(yaw);
        float yawSine = SimMath.Sin(yaw);
        var rotated = new Vector3(
            velocity.X * yawCosine - velocity.Y * yawSine,
            velocity.X * yawSine + velocity.Y * yawCosine,
            velocity.Z);
        float horizontal = MathF.Sqrt(rotated.X * rotated.X + rotated.Y * rotated.Y);
        if (horizontal > 0.0001f)
        {
            rotated.Z += SimMath.Tan(pitch) * horizontal;
        }

        float length = rotated.Length();
        if (length <= 0.0001f || !float.IsFinite(length))
        {
            return velocity;
        }

        float dispersedSpeed = speed * (1 + speedError);
        return rotated * (dispersedSpeed / length);
    }

    /// <summary>Three bounded uniforms form a zero-mean, approximately normal draw in [-3, 3].</summary>
    private static float BoundedNormal(ref SplitMix64 random, DrawSite site, int actor,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        double sum = random.NextUnitInterval(site, actor, file, line) +
            random.NextUnitInterval(site, actor, file, line) + random.NextUnitInterval(site, actor, file, line);
        return (float)((sum - 1.5) * 2);
    }

    private static Vector3 ClampSpeed(Vector3 velocity, float maximum)
    {
        float speed = velocity.Length();
        if (!float.IsFinite(speed) || speed <= maximum || speed <= 0.0001f)
        {
            return velocity;
        }

        return velocity * (maximum / speed);
    }

    private static float HorizontalDistance(Vector3 first, Vector3 second)
    {
        double x = (double)second.X - first.X;
        double y = (double)second.Y - first.Y;
        return (float)Math.Sqrt(x * x + y * y);
    }

    private static float HorizontalSpeed(Vector3 velocity) =>
        MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y);

    private static void ValidatePose(PlayerSnapshot quarterback, string parameterName)
    {
        if (!IsFinite(quarterback.PositionMeters) || !IsFinite(quarterback.VelocityMetersPerSecond))
        {
            throw new ArgumentOutOfRangeException(parameterName, "The quarterback pose must be finite.");
        }
    }

    private static void ValidateFinite(Vector3 value, string parameterName)
    {
        if (!IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(parameterName, "The launch geometry must be finite.");
        }
    }

    private static void ValidateFinite(Vector2 value, string parameterName)
    {
        if (!IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(parameterName, "The launch geometry must be finite.");
        }
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool IsFinite(Vector2 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y);

    private readonly record struct FlightSolution
    {
        internal FlightSolution(Vector3 velocity, float seconds, bool feasible, float error = 0)
        {
            Velocity = velocity;
            Seconds = seconds;
            Feasible = feasible;
            Error = error;
        }

        internal Vector3 Velocity { get; }
        internal float Seconds { get; }
        internal bool Feasible { get; }
        internal float Error { get; }
        internal float Speed => Velocity.Length();

        internal bool Within(float speedBudget) =>
            Feasible && Speed <= speedBudget * (1 + SpeedTolerance);
    }
}

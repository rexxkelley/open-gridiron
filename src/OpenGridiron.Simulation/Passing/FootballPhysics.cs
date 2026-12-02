// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Passing;

/// <summary>
/// One deterministic ball step. <see cref="SweepStart"/> and <see cref="SweepEnd"/> describe the
/// first separated flight segment, ending at the first ground or boundary hit. The paired snapshot
/// carries the post-contact velocity so the match runner can gate the phase transition.
/// </summary>
internal readonly record struct BallStep(
    BallSnapshot Ball,
    Vector3 SweepStart,
    Vector3 SweepEnd,
    bool GroundContact,
    bool OutOfBounds,
    float SweepSeconds = 0);

/// <summary>
/// Bounded deterministic football flight and contact approximation. Positions are simulation-space
/// meters, velocities meters per second, orientations proper local-to-world quaternions with local
/// +X as the long axis, and angular velocities world-space radians per second. The contact model
/// uses a sphere of <see cref="FootballProperties.RadiusMeters"/> around the geometric center; a
/// full spheroid support-height model is intentionally deferred so bounce and roll stay stable and
/// stay consistent with the authoritative center pose.
/// </summary>
internal static class FootballPhysics
{
    /// <summary>The largest accepted release or prediction speed. Quarterback caps are lower than this.</summary>
    internal const float MaximumBallSpeedMetersPerSecond = 50f;

    /// <summary>
    /// The largest accepted ongoing flight speed. Gravity may accelerate an already released ball
    /// beyond the release cap, so step validation is wider than the release/prediction bound.
    /// </summary>
    internal const float MaximumBallStepSpeedMetersPerSecond = 100f;

    /// <summary>The largest accepted ball angular speed for a controlled spiral or tumble.</summary>
    internal const float MaximumAngularSpeedRadiansPerSecond = 250f;

    /// <summary>The longest accepted analytical prediction horizon.</summary>
    internal const float MaximumPredictionSeconds = 20f;

    /// <summary>A step must be a short fixed-tick interval, not an unbounded catch-up frame.</summary>
    internal const float MaximumStepSeconds = 0.25f;

    /// <summary>The practice rectangle is clipped to this half extent, matching the movement kernel.</summary>
    internal const float MaximumHalfExtentMeters = 1024f;

    private const float MaximumBallHeightMeters = 250f;

    // Flight uses a canonical fine substep so Step and PredictPosition share exactly the same
    // gravity/drag path regardless of the caller's fixed tick rate. A 120 Hz substep is twice the
    // default 60 Hz authority tick and keeps quadratic-drag integration stable at the speed cap.
    private const float IntegrationSubstepSeconds = 1f / 120f;
    private const int MaximumPredictionChunks = 2401;
    private const float GroundToleranceMeters = 0.0001f;
    private const float OutsideToleranceMeters = 0.0001f;
    private const float ContactTimeToleranceSeconds = 0.000001f;
    private const float ContactSpeedToleranceMetersPerSecond = 0.0001f;
    private const float RestingVerticalSpeedMetersPerSecond = 0.5f;
    private const float RestingHorizontalSpeedMetersPerSecond = 0.2f;
    private const float RollingStopSpeedMetersPerSecond = 0.05f;
    private const float RollingAngularDampingPerSecond = 3f;
    private const float ImpactAngularDampingPerGroundFriction = 0.5f;
    private const float MinimumAxisLength = 0.000001f;

    /// <summary>
    /// Builds the shortest proper orientation that maps the ball's local +X long axis to
    /// <paramref name="direction"/>. A zero direction is the identity; a vertical direction uses
    /// world +Y as the roll reference so the result stays finite and right-handed.
    /// </summary>
    internal static Quaternion Align(Vector3 direction)
    {
        if (!IsFinite(direction))
        {
            throw new ArgumentOutOfRangeException(nameof(direction), "The alignment direction must be finite.");
        }

        float length = direction.Length();
        if (!float.IsFinite(length))
        {
            throw new ArgumentOutOfRangeException(nameof(direction), "The alignment direction magnitude is too large.");
        }

        if (length <= MinimumAxisLength)
        {
            return Quaternion.Identity;
        }

        Vector3 longAxis = direction / length;
        Vector3 reference = MathF.Abs(longAxis.Z) < 0.999f ? Vector3.UnitZ : Vector3.UnitY;
        Vector3 localY = Vector3.Cross(reference, longAxis);
        float yLength = localY.Length();
        if (yLength <= MinimumAxisLength)
        {
            reference = MathF.Abs(longAxis.Y) < 0.999f ? Vector3.UnitY : Vector3.UnitX;
            localY = Vector3.Cross(reference, longAxis);
            yLength = localY.Length();
        }

        localY /= yLength;
        Vector3 localZ = Vector3.Cross(longAxis, localY);
        var basis = new Matrix4x4(
            longAxis.X, longAxis.Y, longAxis.Z, 0,
            localY.X, localY.Y, localY.Z, 0,
            localZ.X, localZ.Y, localZ.Z, 0,
            0, 0, 0, 1);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis));
    }

    /// <summary>
    /// Advances an in-flight or loose ball by at most one fixed tick. The step stops at the first
    /// ground or practice-boundary hit and returns that first separated segment. Rolling, bouncing
    /// and settling continue on subsequent steps; held and grounded phases do not move here.
    /// </summary>
    internal static BallStep Step(
        BallSnapshot ball, FootballProperties properties, Vector2 halfExtents, float dt)
    {
        using var mathStage = new SimMath.StageScope(MathStage.Ball);
        ValidateProperties(properties);
        ValidateHalfExtents(halfExtents);
        ValidateStepSeconds(dt);

        if (!Enum.IsDefined(ball.Phase))
        {
            throw new ArgumentOutOfRangeException(nameof(ball), "The ball phase is not a defined value.");
        }

        ValidateBallSnapshot(ball, halfExtents,
            out Vector3 position, out Vector3 velocity, out Vector3 angularVelocity,
            out Quaternion orientation);

        Vector3 sweepStart = ball.PositionMeters;
        float radius = properties.RadiusMeters;
        if (ball.Phase is not (BallPhase.InFlight or BallPhase.Loose))
        {
            return new BallStep(ball, sweepStart, sweepStart, false, false);
        }

        if (IsOutside(position, halfExtents))
        {
            ClampToBounds(ref position, halfExtents);
            bool grounded = position.Z <= radius + GroundToleranceMeters;
            if (grounded)
            {
                position.Z = radius;
            }

            var stopped = ball with
            {
                PositionMeters = position,
                VelocityMetersPerSecond = Vector3.Zero,
                Orientation = orientation,
                AngularVelocityRadiansPerSecond = Vector3.Zero
            };
            return new BallStep(stopped, sweepStart, position, grounded, true);
        }

        ClampToBounds(ref position, halfExtents);
        if (position.Z < radius)
        {
            position.Z = radius;
        }

        // An in-flight ball released without explicit spin gets the reference spiral about its
        // long axis. A caller wanting a tumble supplies any non-zero angular velocity instead.
        if (ball.Phase == BallPhase.InFlight && angularVelocity == Vector3.Zero
            && properties.SpiralRadiansPerSecond > 0)
        {
            Vector3 longAxis = Vector3.Transform(Vector3.UnitX, orientation);
            angularVelocity = longAxis * properties.SpiralRadiansPerSecond;
        }

        bool onGround = position.Z <= radius + GroundToleranceMeters;
        if (onGround && velocity.Z <= 0)
        {
            if (velocity.Z < -ContactSpeedToleranceMetersPerSecond)
            {
                position.Z = radius;
                Bounce(ref velocity, ref angularVelocity, properties);
                var bounced = ball with
                {
                    PositionMeters = position,
                    VelocityMetersPerSecond = velocity,
                    Orientation = orientation,
                    AngularVelocityRadiansPerSecond = angularVelocity
                };
                return new BallStep(bounced, sweepStart, position, true, false);
            }

            return Roll(ball, sweepStart, position, velocity, angularVelocity, orientation,
                properties, halfExtents, dt);
        }

        bool hit = AdvanceFlight(ref position, ref velocity, dt, properties, halfExtents,
            out bool groundContact, out bool outOfBounds, out float elapsed);
        orientation = Rotate(orientation, angularVelocity, elapsed);

        if (hit)
        {
            if (groundContact)
            {
                position.Z = radius;
                Bounce(ref velocity, ref angularVelocity, properties);
            }

            if (outOfBounds)
            {
                ClampToBounds(ref position, halfExtents);
                velocity = Vector3.Zero;
                angularVelocity = Vector3.Zero;
            }
        }

        var next = ball with
        {
            PositionMeters = position,
            VelocityMetersPerSecond = velocity,
            Orientation = orientation,
            AngularVelocityRadiansPerSecond = angularVelocity
        };
        return new BallStep(next, sweepStart, position, groundContact, outOfBounds, elapsed);
    }

    /// <summary>
    /// Integrates free flight for <paramref name="seconds"/> using the same canonical gravity and
    /// quadratic-drag substeps as <see cref="Step"/>. <paramref name="dt"/> is validated against the
    /// fixed-tick contract, while the canonical substep sequence makes the path independent of how
    /// the caller partitions time. Contact is intentionally not applied; this is the analytical
    /// query used for timing and target intersections.
    /// </summary>
    internal static Vector3 PredictPosition(
        Vector3 origin, Vector3 velocity, FootballProperties properties, float dt, float seconds)
    {
        ValidateProperties(properties);
        ValidateStepSeconds(dt);
        ValidatePredictionSeconds(seconds);
        ValidateFreePosition(origin);
        ValidateBallSpeed(velocity);

        Vector3 position = origin;
        Vector3 currentVelocity = velocity;
        float remaining = seconds;
        for (int chunk = 0; chunk < MaximumPredictionChunks && remaining > 0; chunk++)
        {
            float substep = MathF.Min(remaining, IntegrationSubstepSeconds);
            AdvanceChunk(position, currentVelocity, substep, properties,
                out Vector3 nextPosition, out Vector3 nextVelocity, out _);
            position = nextPosition;
            currentVelocity = nextVelocity;
            remaining -= substep;
        }

        return position;
    }

    /// <summary>
    /// Predicts the first ground or practice-boundary contact point for a released ball. The query
    /// is bounded to <see cref="MaximumPredictionSeconds"/> and shares the flight integrator with
    /// <see cref="Step"/>, so the first contact agrees with the swept step segment.
    /// </summary>
    internal static Vector3 PredictLanding(
        Vector3 origin, Vector3 velocity, FootballProperties properties,
        Vector2 halfExtents, float dt)
    {
        ValidateProperties(properties);
        ValidateHalfExtents(halfExtents);
        ValidateStepSeconds(dt);
        ValidatePredictionOrigin(origin, halfExtents);
        ValidateBallSpeed(velocity);

        Vector3 position = origin;
        if (position.Z < properties.RadiusMeters)
        {
            position.Z = properties.RadiusMeters;
        }

        float radius = properties.RadiusMeters;
        Vector3 currentVelocity = velocity;
        _ = AdvanceFlight(ref position, ref currentVelocity, MaximumPredictionSeconds, properties,
            halfExtents, out bool groundContact, out _, out _);
        if (groundContact)
        {
            position.Z = radius;
        }

        ClampToBounds(ref position, halfExtents);
        return position;
    }

    private static BallStep Roll(
        BallSnapshot ball, Vector3 sweepStart, Vector3 position, Vector3 velocity,
        Vector3 angularVelocity, Quaternion orientation, FootballProperties properties,
        Vector2 halfExtents, float dt)
    {
        float radius = properties.RadiusMeters;
        position.Z = radius;
        velocity.Z = 0;
        var horizontal = new Vector2(velocity.X, velocity.Y);
        float speed = horizontal.Length();
        if (speed <= RollingStopSpeedMetersPerSecond)
        {
            var resting = ball with
            {
                PositionMeters = position,
                VelocityMetersPerSecond = Vector3.Zero,
                Orientation = orientation,
                AngularVelocityRadiansPerSecond = Vector3.Zero
            };
            return new BallStep(resting, sweepStart, position, false, false);
        }

        Vector2 direction = horizontal / speed;
        float deceleration = properties.GroundFriction * properties.GravityMetersPerSecondSquared;
        float travelSeconds = dt;
        if (deceleration > 0)
        {
            float stopSeconds = speed / deceleration;
            if (stopSeconds < travelSeconds)
            {
                travelSeconds = stopSeconds;
            }
        }

        float travelDistance = speed * travelSeconds
            - 0.5f * deceleration * travelSeconds * travelSeconds;
        float boundaryDistance = travelDistance;
        if (direction.X > MinimumAxisLength)
        {
            boundaryDistance = MathF.Min(boundaryDistance, (halfExtents.X - position.X) / direction.X);
        }
        else if (direction.X < -MinimumAxisLength)
        {
            boundaryDistance = MathF.Min(boundaryDistance, (-halfExtents.X - position.X) / direction.X);
        }

        if (direction.Y > MinimumAxisLength)
        {
            boundaryDistance = MathF.Min(boundaryDistance, (halfExtents.Y - position.Y) / direction.Y);
        }
        else if (direction.Y < -MinimumAxisLength)
        {
            boundaryDistance = MathF.Min(boundaryDistance, (-halfExtents.Y - position.Y) / direction.Y);
        }

        boundaryDistance = MathF.Max(0, boundaryDistance);
        bool outOfBounds = boundaryDistance < travelDistance - OutsideToleranceMeters;
        float usedDistance = outOfBounds ? boundaryDistance : travelDistance;
        float usedSeconds = TravelSeconds(speed, deceleration, usedDistance);
        position += new Vector3(direction.X, direction.Y, 0) * usedDistance;
        orientation = Rotate(orientation, angularVelocity, usedSeconds);
        angularVelocity *= MathF.Max(0, 1 - RollingAngularDampingPerSecond * usedSeconds);

        if (outOfBounds)
        {
            ClampToBounds(ref position, halfExtents);
            var outBall = ball with
            {
                PositionMeters = position,
                VelocityMetersPerSecond = Vector3.Zero,
                Orientation = orientation,
                AngularVelocityRadiansPerSecond = Vector3.Zero
            };
            return new BallStep(outBall, sweepStart, position, false, true, usedSeconds);
        }

        float nextSpeed = MathF.Max(0, speed - deceleration * usedSeconds);
        if (nextSpeed <= RollingStopSpeedMetersPerSecond)
        {
            nextSpeed = 0;
            angularVelocity = Vector3.Zero;
        }

        var rolling = ball with
        {
            PositionMeters = position,
            VelocityMetersPerSecond = new Vector3(direction.X * nextSpeed, direction.Y * nextSpeed, 0),
            Orientation = orientation,
            AngularVelocityRadiansPerSecond = angularVelocity
        };
        return new BallStep(rolling, sweepStart, position, false, false, usedSeconds);
    }

    private static float TravelSeconds(float speed, float deceleration, float distance)
    {
        if (distance <= 0)
        {
            return 0;
        }

        if (deceleration <= 0)
        {
            return distance / speed;
        }

        float discriminant = speed * speed - 2 * deceleration * distance;
        if (discriminant <= 0)
        {
            return speed / deceleration;
        }

        return (speed - MathF.Sqrt(discriminant)) / deceleration;
    }

    private static bool AdvanceFlight(
        ref Vector3 position, ref Vector3 velocity, float seconds, FootballProperties properties,
        Vector2 halfExtents, out bool groundContact, out bool outOfBounds, out float elapsed)
    {
        groundContact = false;
        outOfBounds = false;
        elapsed = 0;
        float remaining = seconds;
        float radius = properties.RadiusMeters;

        for (int chunk = 0; chunk < MaximumPredictionChunks && remaining > 0; chunk++)
        {
            float substep = MathF.Min(remaining, IntegrationSubstepSeconds);
            Vector3 chunkPosition = position;
            Vector3 chunkVelocity = velocity;
            AdvanceChunk(chunkPosition, chunkVelocity, substep, properties,
                out Vector3 nextPosition, out Vector3 nextVelocity, out Vector3 acceleration);

            if (TryFindContact(chunkPosition, chunkVelocity, acceleration, substep, radius,
                halfExtents, out float contactSeconds, out bool ground, out bool bounds))
            {
                position = PositionAt(chunkPosition, chunkVelocity, acceleration, contactSeconds);
                velocity = chunkVelocity + acceleration * contactSeconds;
                if (ground)
                {
                    position.Z = radius;
                }

                if (bounds)
                {
                    ClampToBounds(ref position, halfExtents);
                }

                groundContact = ground;
                outOfBounds = bounds;
                elapsed += contactSeconds;
                return true;
            }

            position = nextPosition;
            velocity = nextVelocity;
            remaining -= substep;
            elapsed += substep;
        }

        return false;
    }

    private static void AdvanceChunk(
        Vector3 position, Vector3 velocity, float seconds, FootballProperties properties,
        out Vector3 nextPosition, out Vector3 nextVelocity, out Vector3 acceleration)
    {
        // Implicit midpoint: solve v_mid = v0 + 0.5 * h * (gravity + drag(v_mid)) with two fixed
        // point refinements, then use v_mid for the position. The scheme is exact for constant
        // acceleration (the vacuum analytical case) and stable for quadratic drag at the speed cap.
        var gravity = new Vector3(0, 0, -properties.GravityMetersPerSecondSquared);
        float drag = properties.QuadraticDrag * (FootballProperties.Reference.MassKilograms / properties.MassKilograms);
        Vector3 midpoint = velocity + gravity * (0.5f * seconds);
        for (int iteration = 0; iteration < 2; iteration++)
        {
            float midpointSpeed = midpoint.Length();
            Vector3 midpointDrag = -drag * midpointSpeed * midpoint;
            midpoint = velocity + (gravity + midpointDrag) * (0.5f * seconds);
        }

        float finalMidpointSpeed = midpoint.Length();
        Vector3 finalDrag = -drag * finalMidpointSpeed * midpoint;
        acceleration = gravity + finalDrag;
        nextVelocity = velocity + acceleration * seconds;
        nextPosition = position + midpoint * seconds;
    }

    private static bool TryFindContact(
        Vector3 position, Vector3 velocity, Vector3 acceleration, float seconds, float radius,
        Vector2 halfExtents, out float contactSeconds, out bool groundContact, out bool outOfBounds)
    {
        float ground = PlaneContactSeconds(
            position.Z, radius, -1, velocity.Z, acceleration.Z, seconds);
        float positiveX = PlaneContactSeconds(
            position.X, halfExtents.X, 1, velocity.X, acceleration.X, seconds);
        float negativeX = PlaneContactSeconds(
            position.X, -halfExtents.X, -1, velocity.X, acceleration.X, seconds);
        float positiveY = PlaneContactSeconds(
            position.Y, halfExtents.Y, 1, velocity.Y, acceleration.Y, seconds);
        float negativeY = PlaneContactSeconds(
            position.Y, -halfExtents.Y, -1, velocity.Y, acceleration.Y, seconds);

        float best = MathF.Min(ground, MathF.Min(positiveX, MathF.Min(negativeX,
            MathF.Min(positiveY, negativeY))));
        if (!float.IsFinite(best))
        {
            contactSeconds = 0;
            groundContact = false;
            outOfBounds = false;
            return false;
        }

        float earliestWall = MathF.Min(positiveX, MathF.Min(negativeX,
            MathF.Min(positiveY, negativeY)));
        contactSeconds = best;
        groundContact = ground <= best + ContactTimeToleranceSeconds;
        outOfBounds = earliestWall <= best + ContactTimeToleranceSeconds;
        return true;
    }

    /// <summary>
    /// First time a coordinate reaches a plane while moving outward. The signed offset is measured
    /// outward, so a coordinate already outside yields zero and an inward crossing is not a hit.
    /// </summary>
    private static float PlaneContactSeconds(
        float coordinate, float wall, int outwardSign, float velocity, float acceleration,
        float seconds)
    {
        float offset = outwardSign * (coordinate - wall);
        float outwardVelocity = outwardSign * velocity;
        float outwardAcceleration = outwardSign * acceleration;
        if (offset > OutsideToleranceMeters)
        {
            return 0;
        }

        if (MathF.Abs(offset) <= OutsideToleranceMeters)
        {
            if (outwardVelocity > ContactSpeedToleranceMetersPerSecond)
            {
                return 0;
            }

            if (MathF.Abs(outwardVelocity) <= ContactSpeedToleranceMetersPerSecond)
            {
                // At the plane with no outward motion: only an outward acceleration is an
                // immediate contact. Otherwise a resting ball touching a wall is still inside.
                return outwardAcceleration > ContactSpeedToleranceMetersPerSecond
                    ? 0
                    : float.PositiveInfinity;
            }
        }

        float constantTerm = offset;
        float linearTerm = outwardVelocity;
        float halfAcceleration = 0.5f * outwardAcceleration;
        if (MathF.Abs(halfAcceleration) <= float.Epsilon)
        {
            if (MathF.Abs(linearTerm) <= float.Epsilon)
            {
                return float.PositiveInfinity;
            }

            float linear = -constantTerm / linearTerm;
            return IsValidContact(linear, linearTerm, outwardAcceleration, seconds)
                ? Math.Clamp(linear, 0, seconds)
                : float.PositiveInfinity;
        }

        float discriminant = linearTerm * linearTerm - 2 * outwardAcceleration * constantTerm;
        if (discriminant < 0)
        {
            return float.PositiveInfinity;
        }

        float root = MathF.Sqrt(discriminant);
        float first = (-linearTerm - root) / outwardAcceleration;
        float second = (-linearTerm + root) / outwardAcceleration;
        float best = float.PositiveInfinity;
        if (IsValidContact(first, linearTerm, outwardAcceleration, seconds))
        {
            best = MathF.Min(best, first);
        }

        if (IsValidContact(second, linearTerm, outwardAcceleration, seconds))
        {
            best = MathF.Min(best, second);
        }

        return float.IsFinite(best) ? Math.Clamp(best, 0, seconds) : float.PositiveInfinity;
    }

    private static bool IsValidContact(
        float seconds, float outwardVelocity, float outwardAcceleration, float limitSeconds) =>
        seconds >= -ContactTimeToleranceSeconds
        && seconds <= limitSeconds + ContactTimeToleranceSeconds
        && outwardVelocity + outwardAcceleration * seconds >= -ContactSpeedToleranceMetersPerSecond;

    private static Vector3 PositionAt(
        Vector3 position, Vector3 velocity, Vector3 acceleration, float seconds) =>
        position + velocity * seconds + 0.5f * acceleration * seconds * seconds;

    private static void Bounce(
        ref Vector3 velocity, ref Vector3 angularVelocity, FootballProperties properties)
    {
        float impactSpeed = -velocity.Z;
        if (impactSpeed <= ContactSpeedToleranceMetersPerSecond)
        {
            velocity.Z = 0;
        }
        else
        {
            float horizontalSpeed = new Vector2(velocity.X, velocity.Y).Length();
            float frictionLoss = properties.GroundFriction * (1 + properties.Restitution) * impactSpeed;
            float nextHorizontal = MathF.Max(0, horizontalSpeed - frictionLoss);
            if (horizontalSpeed > 0)
            {
                float scale = nextHorizontal / horizontalSpeed;
                velocity.X *= scale;
                velocity.Y *= scale;
            }

            float bounce = impactSpeed * properties.Restitution;
            velocity.Z = bounce <= RestingVerticalSpeedMetersPerSecond ? 0 : bounce;
            angularVelocity *= MathF.Max(0,
                1 - ImpactAngularDampingPerGroundFriction * properties.GroundFriction);
        }

        float restingHorizontal = new Vector2(velocity.X, velocity.Y).Length();
        if (velocity.Z == 0 && restingHorizontal <= RestingHorizontalSpeedMetersPerSecond)
        {
            velocity = Vector3.Zero;
            angularVelocity = Vector3.Zero;
        }
    }

    private static Quaternion Rotate(Quaternion orientation, Vector3 angularVelocity, float seconds)
    {
        float angularSpeed = angularVelocity.Length();
        if (angularSpeed <= MinimumAxisLength || seconds <= 0)
        {
            return orientation;
        }

        Vector3 axis = angularVelocity / angularSpeed;
        Quaternion step = SimMath.CreateFromAxisAngle(axis, angularSpeed * seconds);
        return Quaternion.Normalize(Quaternion.Multiply(step, orientation));
    }

    private static void ValidateProperties(FootballProperties properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        properties.Validate();
    }

    private static void ValidateHalfExtents(Vector2 halfExtents)
    {
        if (!float.IsFinite(halfExtents.X) || !float.IsFinite(halfExtents.Y)
            || halfExtents.X <= 0 || halfExtents.Y <= 0
            || halfExtents.X > MaximumHalfExtentMeters || halfExtents.Y > MaximumHalfExtentMeters)
        {
            throw new ArgumentOutOfRangeException(nameof(halfExtents));
        }
    }

    private static void ValidateStepSeconds(float dt)
    {
        if (!float.IsFinite(dt) || dt <= 0 || dt > MaximumStepSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(dt));
        }
    }

    private static void ValidatePredictionSeconds(float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0 || seconds > MaximumPredictionSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(seconds));
        }
    }

    private static void ValidateBallSnapshot(
        BallSnapshot ball, Vector2 halfExtents,
        out Vector3 position, out Vector3 velocity, out Vector3 angularVelocity,
        out Quaternion orientation)
    {
        position = ball.PositionMeters;
        velocity = ball.VelocityMetersPerSecond;
        angularVelocity = ball.AngularVelocityRadiansPerSecond;
        orientation = ball.Orientation;

        if (!IsFinite(position) || !float.IsFinite(position.Z)
            || position.Z < -1 || position.Z > MaximumBallHeightMeters
            || MathF.Abs(position.X) > halfExtents.X + 100
            || MathF.Abs(position.Y) > halfExtents.Y + 100)
        {
            throw new ArgumentOutOfRangeException(nameof(ball), "The ball position is outside the supported field range.");
        }

        ValidateStateSpeed(velocity);
        if (!IsFinite(angularVelocity) || angularVelocity.Length() > MaximumAngularSpeedRadiansPerSecond)
        {
            throw new ArgumentOutOfRangeException(nameof(ball), "The ball angular velocity is invalid or too large.");
        }

        float orientationLengthSquared = orientation.LengthSquared();
        if (!IsFinite(orientation) || !float.IsFinite(orientationLengthSquared) || orientationLengthSquared <= float.Epsilon)
        {
            throw new ArgumentOutOfRangeException(nameof(ball), "The ball orientation is invalid.");
        }

        orientation = Quaternion.Normalize(orientation);
    }

    private static void ValidateBallSpeed(Vector3 velocity)
    {
        if (!IsFinite(velocity))
        {
            throw new ArgumentOutOfRangeException(nameof(velocity), "The ball velocity must be finite.");
        }

        float speed = velocity.Length();
        if (!float.IsFinite(speed) || speed > MaximumBallSpeedMetersPerSecond)
        {
            throw new ArgumentOutOfRangeException(nameof(velocity), "The ball velocity exceeds the supported range.");
        }
    }

    private static void ValidateStateSpeed(Vector3 velocity)
    {
        if (!IsFinite(velocity))
        {
            throw new ArgumentOutOfRangeException(nameof(velocity), "The ball velocity must be finite.");
        }

        float speed = velocity.Length();
        if (!float.IsFinite(speed) || speed > MaximumBallStepSpeedMetersPerSecond)
        {
            throw new ArgumentOutOfRangeException(nameof(velocity), "The ball velocity exceeds the supported range.");
        }
    }

    private static void ValidateFreePosition(Vector3 position)
    {
        if (!IsFinite(position)
            || MathF.Abs(position.X) > MaximumHalfExtentMeters
            || MathF.Abs(position.Y) > MaximumHalfExtentMeters
            || position.Z < -1 || position.Z > MaximumBallHeightMeters)
        {
            throw new ArgumentOutOfRangeException(nameof(position), "The prediction origin is outside the supported field range.");
        }
    }

    private static void ValidatePredictionOrigin(Vector3 position, Vector2 halfExtents)
    {
        if (!IsFinite(position)
            || MathF.Abs(position.X) > halfExtents.X + 100
            || MathF.Abs(position.Y) > halfExtents.Y + 100
            || position.Z < -1 || position.Z > MaximumBallHeightMeters)
        {
            throw new ArgumentOutOfRangeException(nameof(position), "The prediction origin is outside the supported field range.");
        }
    }

    private static bool IsOutside(Vector3 position, Vector2 halfExtents) =>
        MathF.Abs(position.X) > halfExtents.X + OutsideToleranceMeters
        || MathF.Abs(position.Y) > halfExtents.Y + OutsideToleranceMeters;

    private static void ClampToBounds(ref Vector3 position, Vector2 halfExtents)
    {
        position.X = Math.Clamp(position.X, -halfExtents.X, halfExtents.X);
        position.Y = Math.Clamp(position.Y, -halfExtents.Y, halfExtents.Y);
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool IsFinite(Quaternion value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y)
        && float.IsFinite(value.Z) && float.IsFinite(value.W);
}

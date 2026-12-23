// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Kernel;

internal static class PlayerLocomotion
{
    // Versioned Simulation tuning. Ratios describe the player at full input.
    private const float SideSpeedRatio = 0.63f;
    private const float ReverseSpeedRatio = 0.48f;
    private const float BackpedalAlignment = -0.55f;
    private const float SprintForwardAlignment = 0.8f;
    // Carving authority falls with speed: heading rate and lateral grip at full sprint, relative to rest.
    private const float HeadingSteeringAtFullSpeed = 0.5f;
    // A plant swings the hips toward the new direction at this share of the turn rate, whatever the speed.
    private const float PlantHeadingSteering = 0.8f;
    private const float LateralGripAtFullSpeed = 0.55f;
    // A plant starts once the stick swings about 6 degrees off travel and is complete by about 30. The planted
    // cleat grips with braking traction times (1 + PlantGrip x agility), cancelling the momentum carried off the
    // new line, while the push-off drives along it.
    private const float PlantStartCosine = 0.995f;
    private const float PlantFullCosine = 0.87f;
    private const float PlantGrip = 1.3f;
    // Share of the momentum a cut cancels off the new line that the push-off redirects along it.
    private const float CutMomentumRetention = 0.25f;
    private const float AgilityReferenceRadiansPerSecond = 7f;
    private const float MaximumAgility = 1.25f;
    private const float CarrierBurstScale = 1.18f;
    private const float SharpCutAlignment = -0.05f;
    private const float PivotSpeed = 0.75f;
    private const float SpeedEpsilon = 0.00001f;
    private const float SpeedLimitTolerance = 0.00001f;

    internal static void ValidateInitialPlayer(PlayerInitialization player, Vector2 halfExtents)
    {
        PlayerPhysicalProperties physical = player.PhysicalProperties;
        // A finite but enormous float can overflow length/projection operations. These conservative
        // upper bounds also keep the numerical domain much wider than the authored human profiles.
        if (physical.MaxSpeedMetersPerSecond < 0.1f || physical.MaxSprintSpeedMetersPerSecond > 30 ||
            physical.AccelerationMetersPerSecondSquared is < 0.1f or > 40 ||
            physical.BrakingMetersPerSecondSquared is < 0.1f or > 40 ||
            physical.TurnRateRadiansPerSecond is < 0.1f or > 30)
        {
            throw new ArgumentException("The athlete is outside the supported locomotion capability range.", nameof(player));
        }

        Vector3 position = player.Pose.PositionMeters;
        Vector3 velocity = player.Pose.VelocityMetersPerSecond;
        if (position.Z != 0 || velocity.Z != 0 ||
            MathF.Abs(position.X) > halfExtents.X || MathF.Abs(position.Y) > halfExtents.Y ||
            velocity.Length() > physical.MaxSprintSpeedMetersPerSecond + SpeedLimitTolerance)
        {
            throw new ArgumentException("Locomotion requires a grounded pose inside practice bounds and a bounded velocity.",
                nameof(player));
        }
    }

    internal static PlayerSnapshot Advance(PlayerSnapshot previous, MoveIntent intent,
        PlayerPhysicalProperties physical, float stepSeconds, Vector2 halfExtents, bool carrierBurst = false,
        Action<LocomotionBranch>? observe = null)
    {
        var input = new Vector2(intent.Longitudinal, intent.Lateral);
        var velocity = new Vector2(previous.VelocityMetersPerSecond.X, previous.VelocityMetersPerSecond.Y);
        float inputLength = input.Length();
        float speed = velocity.Length();
        int actor = previous.PlayerId.Value;
        PredicateMargins.Observe(MarginSite.InputSpeedEpsilon, actor, inputLength, SpeedEpsilon);
        if (inputLength <= SpeedEpsilon && velocity == Vector2.Zero)
        {
            observe?.Invoke(LocomotionBranch.Rest);
            return previous;
        }

        float speedFraction = Math.Clamp(speed / physical.MaxSprintSpeedMetersPerSecond, 0, 1);
        float steering = 1 - (1 - LateralGripAtFullSpeed) * speedFraction;
        double heading = previous.HeadingRadians;
        Vector2 target = Vector2.Zero;
        float forwardCap = physical.MaxSpeedMetersPerSecond;
        float accelerationScale = 1f;
        float plant = 0f;
        if (inputLength > SpeedEpsilon)
        {
            Vector2 desired = input / inputLength;
            PredicateMargins.Observe(MarginSite.PlantPivotSpeed, actor, speed, PivotSpeed);
            float cosine = speed > PivotSpeed ? Vector2.Dot(velocity / speed, desired) : 1f;
            PredicateMargins.Observe(MarginSite.PlantStartCosine, actor, cosine, PlantStartCosine);
            PredicateMargins.Observe(MarginSite.PlantFullCosine, actor, cosine, PlantFullCosine);
            plant = Plant(cosine);
            observe?.Invoke(plant == 0 ? LocomotionBranch.NoPlant :
                plant == 1 ? LocomotionBranch.FullPlant : LocomotionBranch.PartialPlant);
            if (!intent.KeepFacing)
            {
                double offset = FieldCoordinates.NormalizeHeadingRadians(SimMath.Atan2((double)desired.Y, desired.X) - heading);
                float carve = 1 - (1 - HeadingSteeringAtFullSpeed) * speedFraction;
                float steer = MathF.Max(carve, carve + (PlantHeadingSteering - carve) * plant);
                float turn = physical.TurnRateRadiansPerSecond * steer * stepSeconds;
                if (PredicateMargins.Observer is not null)
                {
                    PredicateMargins.Observe(MarginSite.TurnLimit, actor, Math.Abs(offset), turn);
                }
                observe?.Invoke(Math.Abs(offset) > turn ? LocomotionBranch.TurnLimited : LocomotionBranch.TurnReached);
                heading = FieldCoordinates.NormalizeHeadingRadians(heading + Math.Clamp(offset, -turn, turn));
            }
            else
            {
                observe?.Invoke(LocomotionBranch.KeepFacing);
            }

            var facing = new Vector2((float)SimMath.Cos(heading), (float)SimMath.Sin(heading));
            float alignment = Math.Clamp(Vector2.Dot(facing, desired), -1, 1);
            if (intent.Sprint)
            {
                PredicateMargins.Observe(MarginSite.SprintAlignment, actor, alignment, SprintForwardAlignment);
            }
            if (intent.Sprint && alignment >= SprintForwardAlignment)
            {
                forwardCap = physical.MaxSprintSpeedMetersPerSecond;
                accelerationScale = carrierBurst ? CarrierBurstScale : 1f;
                observe?.Invoke(carrierBurst ? LocomotionBranch.CarrierBurst : LocomotionBranch.Sprint);
            }
            else if (observe is not null && intent.Sprint)
            {
                observe(LocomotionBranch.SprintDenied);
            }

            observe?.Invoke(alignment >= 0 ? LocomotionBranch.ForwardOrSide : LocomotionBranch.Backpedal);
            float directionalCap = alignment >= 0
                ? forwardCap * (SideSpeedRatio + (1 - SideSpeedRatio) * alignment)
                : forwardCap * (SideSpeedRatio + (SideSpeedRatio - ReverseSpeedRatio) * alignment);
            target = desired * (directionalCap * MathF.Min(inputLength, 1));
        }

        velocity += VelocityChange(velocity, speed, target, physical, stepSeconds, steering,
            accelerationScale, plant, actor, observe);
        // Existing sprint momentum survives a reduced cap. Steering cannot add speed above it.
        float maximumSpeed = MathF.Min(physical.MaxSprintSpeedMetersPerSecond, MathF.Max(speed, forwardCap));
        float nextSpeed = velocity.Length();
        if (nextSpeed > maximumSpeed)
        {
            observe?.Invoke(LocomotionBranch.SpeedRescale);
            velocity *= maximumSpeed / nextSpeed;
        }
        if (observe is not null && speed > forwardCap && nextSpeed > forwardCap && velocity.Length() > forwardCap)
        {
            observe(LocomotionBranch.MomentumAboveRunCap);
        }

        var position = new Vector2(previous.PositionMeters.X, previous.PositionMeters.Y);
        Vector2 proposed = position + velocity * stepSeconds;
        position = Vector2.Clamp(proposed, -halfExtents, halfExtents);
        if ((position.X >= halfExtents.X && velocity.X > 0) || (position.X <= -halfExtents.X && velocity.X < 0))
        {
            observe?.Invoke(LocomotionBranch.ClampX);
            velocity.X = 0;
        }

        if ((position.Y >= halfExtents.Y && velocity.Y > 0) || (position.Y <= -halfExtents.Y && velocity.Y < 0))
        {
            observe?.Invoke(LocomotionBranch.ClampY);
            velocity.Y = 0;
        }

        return new PlayerSnapshot(previous.EntityId, previous.PlayerId, previous.TeamId,
            new Vector3(position, 0), new Vector3(velocity, 0), heading);
    }

    /// <summary>
    /// A retreat facing the play. From a stand a man giving ground can pedal as fast as he could have run for the first
    /// strides, so he keeps his eyes on the play until the order outruns his feet; then it comes back untouched and he
    /// opens his hips and goes. A man already turned to run is left alone.
    /// </summary>
    internal static MoveIntent Backpedal(MoveIntent intent, PlayerSnapshot player, PlayerPhysicalProperties physical,
        float stepSeconds)
    {
        var input = new Vector2(intent.Longitudinal, intent.Lateral);
        float throttle = MathF.Min(1f, input.Length());
        if (intent.KeepFacing || throttle <= SpeedEpsilon)
        {
            return intent;
        }

        Vector2 direction = input / input.Length();
        var facing = new Vector2((float)SimMath.Cos(player.HeadingRadians), (float)SimMath.Sin(player.HeadingRadians));
        float alignment = Math.Clamp(Vector2.Dot(facing, direction), -1, 1);
        float pedal = physical.MaxSpeedMetersPerSecond * (SideSpeedRatio + (SideSpeedRatio - ReverseSpeedRatio) * alignment);
        float wanted = throttle * (intent.Sprint ? physical.MaxSprintSpeedMetersPerSecond : physical.MaxSpeedMetersPerSecond);
        float next = Vector2.Dot(new Vector2(player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y), direction) +
            physical.AccelerationMetersPerSecondSquared * physical.GroundTraction * stepSeconds;
        if (alignment > BackpedalAlignment || MathF.Min(wanted, next) > pedal)
        {
            return intent;
        }

        direction *= MathF.Min(1f, wanted / pedal);
        return new MoveIntent(direction.X, direction.Y, Sprint: false, KeepFacing: true);
    }

    /// <summary>The intent that keeps a moving man on his line at his speed, facing where he faces; none for one who is not really going anywhere.</summary>
    internal static MoveIntent CarryOn(PlayerSnapshot player, PlayerPhysicalProperties physical)
    {
        var velocity = new Vector2(player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y);
        float speed = velocity.Length();
        if (speed < 1.8f)
        {
            return default;
        }

        var facing = new Vector2((float)SimMath.Cos(player.HeadingRadians), (float)SimMath.Sin(player.HeadingRadians));
        float alignment = Math.Clamp(Vector2.Dot(facing, velocity) / speed, -1, 1);
        float cap = physical.MaxSpeedMetersPerSecond * (alignment >= 0
            ? SideSpeedRatio + (1 - SideSpeedRatio) * alignment
            : SideSpeedRatio + (SideSpeedRatio - ReverseSpeedRatio) * alignment);
        velocity *= MathF.Min(1f, speed / cap) / speed;
        return new MoveIntent(velocity.X, velocity.Y, Sprint: false, KeepFacing: true);
    }

    private static Vector2 VelocityChange(Vector2 velocity, float speed, Vector2 target,
        PlayerPhysicalProperties physical, float stepSeconds, float steering, float accelerationScale, float plant,
        int actor, Action<LocomotionBranch>? observe)
    {
        float acceleration = physical.AccelerationMetersPerSecondSquared * physical.GroundTraction * stepSeconds;
        float braking = physical.BrakingMetersPerSecondSquared * physical.GroundTraction * stepSeconds;
        Vector2 difference = target - velocity;
        PredicateMargins.Observe(MarginSite.VelocitySpeedEpsilon, actor, speed, SpeedEpsilon);
        if (speed <= SpeedEpsilon)
        {
            observe?.Invoke(LocomotionBranch.NearRest);
            return ClampLength(difference, target == Vector2.Zero ? braking : acceleration * accelerationScale, observe);
        }

        Vector2 travel = velocity / speed;
        float targetAlongTravel = Vector2.Dot(target, travel);
        if (target == Vector2.Zero)
        {
            // Releasing the stick is a controlled stop at the athlete's braking rate, not a plant.
            observe?.Invoke(speed <= braking ? LocomotionBranch.BrakeToRest : LocomotionBranch.Brake);
            return speed <= braking ? -velocity : -travel * braking;
        }

        float agility = Agility(physical);
        float planting = 1 + PlantGrip * agility * plant;
        float planted = braking * planting;
        PredicateMargins.Observe(MarginSite.ReversePivotSpeed, actor, speed, PivotSpeed);
        if (speed > PivotSpeed && targetAlongTravel < ReverseThreshold(target, targetAlongTravel, actor))
        {
            PredicateMargins.Observe(MarginSite.ReversalToRestSpeed, actor, speed, planted);
            observe?.Invoke(speed <= planted ? LocomotionBranch.ReversalToRest : LocomotionBranch.Reversal);
            return speed <= planted ? -velocity : -travel * planted;
        }

        // Work in the frame of the new direction: the cleats' grip cancels the velocity carried off that line (the
        // old momentum), while the legs drive along it. Carving loses grip with speed; a planted cleat grips fully.
        Vector2 line = target / target.Length();
        float alongLine = Vector2.Dot(velocity, line);
        Vector2 offLine = velocity - line * alongLine;
        float drive = target.Length() - alongLine;
        float carve = steering * agility;
        float grip = braking * (carve + (planting - carve) * plant);
        if (drive >= 0)
        {
            // Propulsion along the line runs alongside the plant; it is limited by acceleration, not by grip.
            observe?.Invoke(LocomotionBranch.Propulsion);
            Vector2 cancel = ClampLength(-offLine, grip, observe);
            float push = acceleration * accelerationScale + CutMomentumRetention * cancel.Length();
            return cancel + line * MathF.Min(drive, push);
        }

        // Slowing along the line and cancelling drift share one friction ellipse, heading straight for the target.
        float slowUse = drive / planted;
        Vector2 gripUse = -offLine / grip;
        float totalUse = MathF.Sqrt(slowUse * slowUse + gripUse.LengthSquared());
        if (totalUse > 1)
        {
            observe?.Invoke(LocomotionBranch.FrictionEllipseLimited);
            slowUse /= totalUse;
            gripUse /= totalUse;
        }
        else
        {
            observe?.Invoke(LocomotionBranch.FrictionEllipseWithinBudget);
        }

        return line * (planted * slowUse) + gripUse * grip;
    }

    private static float ReverseThreshold(Vector2 target, float targetAlongTravel, int actor)
    {
        float threshold = SharpCutAlignment * target.Length();
        if (threshold != 0f)
        {
            // A zero target compares an exact 0 against an exact 0; there is no physical scale to drift across.
            PredicateMargins.Observe(MarginSite.ReverseAlignment, actor, targetAlongTravel, threshold);
        }
        return threshold;
    }

    /// <summary>Lateral and plant authority relative to the reference agility, from the athlete's turn rate.</summary>
    private static float Agility(PlayerPhysicalProperties physical) =>
        MathF.Min(physical.TurnRateRadiansPerSecond / AgilityReferenceRadiansPerSecond, MaximumAgility);

    /// <summary>0 while carving within about 6 degrees of travel, 1 for a hard cut of 30 degrees or more.</summary>
    private static float Plant(float cosine)
    {
        float t = Math.Clamp((PlantStartCosine - cosine) / (PlantStartCosine - PlantFullCosine), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>
    /// The largest horizontal acceleration the athlete can produce, in m/s², reached by a full plant with a carrier
    /// burst push-off. Presentation uses it to tell a planted cut from a collision or boundary spike.
    /// </summary>
    internal static float MaximumPlantMetersPerSecondSquared(PlayerPhysicalProperties physical)
    {
        float grip = physical.BrakingMetersPerSecondSquared * (1 + PlantGrip * Agility(physical));
        float push = physical.AccelerationMetersPerSecondSquared * CarrierBurstScale + CutMomentumRetention * grip;
        return MathF.Sqrt(grip * grip + push * push) * physical.GroundTraction;
    }

    private static Vector2 ClampLength(Vector2 value, float limit, Action<LocomotionBranch>? observe)
    {
        float length = value.Length();
        observe?.Invoke(length > limit ? LocomotionBranch.LengthLimited : LocomotionBranch.LengthWithinBudget);
        return length > limit ? value * (limit / length) : value;
    }
}

// Fixture coverage only. Production callers leave the observer null.
internal enum LocomotionBranch
{
    Rest, NearRest, NoPlant, PartialPlant, FullPlant, TurnLimited, TurnReached, KeepFacing, Sprint, CarrierBurst,
    SprintDenied, ForwardOrSide, Backpedal, BrakeToRest, Brake, ReversalToRest, Reversal, Propulsion,
    FrictionEllipseLimited, FrictionEllipseWithinBudget, LengthLimited, LengthWithinBudget,
    SpeedRescale, MomentumAboveRunCap, ClampX, ClampY
}

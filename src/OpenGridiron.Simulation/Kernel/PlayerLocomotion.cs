// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Kernel;

internal static class PlayerLocomotion
{
    // Versioned Simulation tuning. Ratios describe the player at full input.
    private const float SideSpeedRatio = 0.63f;
    private const float ReverseSpeedRatio = 0.48f;
    private const float SprintForwardAlignment = 0.8f;
    // Carving authority falls with speed: heading rate and lateral grip at full sprint, relative to rest.
    private const float HeadingSteeringAtFullSpeed = 0.5f;
    // A plant swings the hips toward the new direction at this share of the turn rate, whatever the speed.
    private const float PlantHeadingSteering = 0.8f;
    private const float LateralGripAtFullSpeed = 0.55f;
    // A plant starts once the stick swings about 10 degrees off travel and is complete by about 45. The planted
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
        PlayerPhysicalProperties physical, float stepSeconds, Vector2 halfExtents, bool carrierBurst = false)
    {
        var input = new Vector2(intent.Longitudinal, intent.Lateral);
        var velocity = new Vector2(previous.VelocityMetersPerSecond.X, previous.VelocityMetersPerSecond.Y);
        float inputLength = input.Length();
        float speed = velocity.Length();
        if (inputLength <= SpeedEpsilon && velocity == Vector2.Zero)
        {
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
            float cosine = speed > PivotSpeed ? Vector2.Dot(velocity / speed, desired) : 1f;
            plant = Plant(cosine);
            if (!intent.KeepFacing)
            {
                double offset = FieldCoordinates.NormalizeHeadingRadians(Math.Atan2(desired.Y, desired.X) - heading);
                float carve = 1 - (1 - HeadingSteeringAtFullSpeed) * speedFraction;
                float steer = MathF.Max(carve, carve + (PlantHeadingSteering - carve) * plant);
                float turn = physical.TurnRateRadiansPerSecond * steer * stepSeconds;
                heading = FieldCoordinates.NormalizeHeadingRadians(heading + Math.Clamp(offset, -turn, turn));
            }

            var facing = new Vector2((float)Math.Cos(heading), (float)Math.Sin(heading));
            float alignment = Math.Clamp(Vector2.Dot(facing, desired), -1, 1);
            if (intent.Sprint && alignment >= SprintForwardAlignment)
            {
                forwardCap = physical.MaxSprintSpeedMetersPerSecond;
                accelerationScale = carrierBurst ? CarrierBurstScale : 1f;
            }

            float directionalCap = alignment >= 0
                ? forwardCap * (SideSpeedRatio + (1 - SideSpeedRatio) * alignment)
                : forwardCap * (SideSpeedRatio + (SideSpeedRatio - ReverseSpeedRatio) * alignment);
            target = desired * (directionalCap * MathF.Min(inputLength, 1));
        }

        velocity += VelocityChange(velocity, speed, target, physical, stepSeconds, steering,
            accelerationScale, plant);
        // Existing sprint momentum survives a reduced cap. Steering cannot add speed above it.
        float maximumSpeed = MathF.Min(physical.MaxSprintSpeedMetersPerSecond, MathF.Max(speed, forwardCap));
        float nextSpeed = velocity.Length();
        if (nextSpeed > maximumSpeed)
        {
            velocity *= maximumSpeed / nextSpeed;
        }

        var position = new Vector2(previous.PositionMeters.X, previous.PositionMeters.Y);
        Vector2 proposed = position + velocity * stepSeconds;
        position = Vector2.Clamp(proposed, -halfExtents, halfExtents);
        if ((position.X >= halfExtents.X && velocity.X > 0) || (position.X <= -halfExtents.X && velocity.X < 0))
        {
            velocity.X = 0;
        }

        if ((position.Y >= halfExtents.Y && velocity.Y > 0) || (position.Y <= -halfExtents.Y && velocity.Y < 0))
        {
            velocity.Y = 0;
        }

        return new PlayerSnapshot(previous.EntityId, previous.PlayerId, previous.TeamId,
            new Vector3(position, 0), new Vector3(velocity, 0), heading);
    }

    private static Vector2 VelocityChange(Vector2 velocity, float speed, Vector2 target,
        PlayerPhysicalProperties physical, float stepSeconds, float steering, float accelerationScale, float plant)
    {
        float acceleration = physical.AccelerationMetersPerSecondSquared * physical.GroundTraction * stepSeconds;
        float braking = physical.BrakingMetersPerSecondSquared * physical.GroundTraction * stepSeconds;
        Vector2 difference = target - velocity;
        if (speed <= SpeedEpsilon)
        {
            return ClampLength(difference, target == Vector2.Zero ? braking : acceleration * accelerationScale);
        }

        Vector2 travel = velocity / speed;
        float targetAlongTravel = Vector2.Dot(target, travel);
        if (target == Vector2.Zero)
        {
            // Releasing the stick is a controlled stop at the athlete's braking rate, not a plant.
            return speed <= braking ? -velocity : -travel * braking;
        }

        float agility = Agility(physical);
        float planting = 1 + PlantGrip * agility * plant;
        float planted = braking * planting;
        if (speed > PivotSpeed && targetAlongTravel < SharpCutAlignment * target.Length())
        {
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
            Vector2 cancel = ClampLength(-offLine, grip);
            float push = acceleration * accelerationScale + CutMomentumRetention * cancel.Length();
            return cancel + line * MathF.Min(drive, push);
        }

        // Slowing along the line and cancelling drift share one friction ellipse, heading straight for the target.
        float slowUse = drive / planted;
        Vector2 gripUse = -offLine / grip;
        float totalUse = MathF.Sqrt(slowUse * slowUse + gripUse.LengthSquared());
        if (totalUse > 1)
        {
            slowUse /= totalUse;
            gripUse /= totalUse;
        }

        return line * (planted * slowUse) + gripUse * grip;
    }

    /// <summary>Lateral and plant authority relative to the reference agility, from the athlete's turn rate.</summary>
    private static float Agility(PlayerPhysicalProperties physical) =>
        MathF.Min(physical.TurnRateRadiansPerSecond / AgilityReferenceRadiansPerSecond, MaximumAgility);

    /// <summary>0 while carving within about 10 degrees of travel, 1 for a hard cut of 45 degrees or more.</summary>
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

    private static Vector2 ClampLength(Vector2 value, float limit)
    {
        float length = value.Length();
        return length > limit ? value * (limit / length) : value;
    }
}

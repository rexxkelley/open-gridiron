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
    private const float SteeringAtFullSpeed = 0.38f;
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
        float steering = 1 - (1 - SteeringAtFullSpeed) * speedFraction;
        double heading = previous.HeadingRadians;
        Vector2 target = Vector2.Zero;
        float forwardCap = physical.MaxSpeedMetersPerSecond;
        float accelerationScale = 1f;
        if (inputLength > SpeedEpsilon)
        {
            Vector2 desired = input / inputLength;
            if (!intent.KeepFacing)
            {
                double offset = FieldCoordinates.NormalizeHeadingRadians(Math.Atan2(desired.Y, desired.X) - heading);
                float turn = physical.TurnRateRadiansPerSecond * steering * stepSeconds;
                heading = FieldCoordinates.NormalizeHeadingRadians(heading + Math.Clamp(offset, -turn, turn));
            }

            var facing = new Vector2((float)Math.Cos(heading), (float)Math.Sin(heading));
            float alignment = Math.Clamp(Vector2.Dot(facing, desired), -1, 1);
            if (intent.Sprint && alignment >= SprintForwardAlignment)
            {
                forwardCap = physical.MaxSprintSpeedMetersPerSecond;
                accelerationScale = carrierBurst ? 1.18f : 1f;
            }

            float directionalCap = alignment >= 0
                ? forwardCap * (SideSpeedRatio + (1 - SideSpeedRatio) * alignment)
                : forwardCap * (SideSpeedRatio + (SideSpeedRatio - ReverseSpeedRatio) * alignment);
            target = desired * (directionalCap * MathF.Min(inputLength, 1));
        }

        velocity += VelocityChange(velocity, speed, target, physical, stepSeconds, steering,
            accelerationScale);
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
        PlayerPhysicalProperties physical, float stepSeconds, float steering, float accelerationScale)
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
        if (target == Vector2.Zero ||
            (speed > PivotSpeed && targetAlongTravel < SharpCutAlignment * target.Length()))
        {
            return speed <= braking ? -velocity : -travel * braking;
        }

        float along = targetAlongTravel - speed;
        Vector2 across = difference - travel * along;
        float forwardBudget = along < 0 ? braking : acceleration * accelerationScale;
        float sideBudget = acceleration * steering * MathF.Min(physical.TurnRateRadiansPerSecond / 7, 1.25f);
        // A shared traction budget avoids applying full braking and full lateral thrust simultaneously.
        float forwardUse = Math.Clamp(along / forwardBudget, -1, 1);
        Vector2 sideUse = ClampLength(across / sideBudget, 1);
        float totalUse = MathF.Sqrt(forwardUse * forwardUse + sideUse.LengthSquared());
        Vector2 change = travel * (forwardBudget * forwardUse) + sideUse * sideBudget;
        return totalUse > 1 ? change / totalUse : change;
    }

    private static Vector2 ClampLength(Vector2 value, float limit)
    {
        float length = value.Length();
        return length > limit ? value * (limit / length) : value;
    }
}

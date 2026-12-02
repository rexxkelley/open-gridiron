// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Kernel;

// M0 pipeline fixture. M1 replaces this with calibrated player locomotion.
internal static class DrillMovement
{
    internal static PlayerSnapshot Advance(PlayerSnapshot previous, MoveIntent intent, float stepSeconds)
    {
        var direction = new Vector2(intent.Longitudinal, intent.Lateral);
        if (direction == Vector2.Zero && previous.VelocityMetersPerSecond == Vector3.Zero)
        {
            return previous;
        }

        float lengthSquared = direction.LengthSquared();
        if (lengthSquared > 1)
        {
            direction /= MathF.Sqrt(lengthSquared);
        }

        var velocity = new Vector3(direction, 0);
        double heading = direction == Vector2.Zero
            ? previous.HeadingRadians
            : FieldCoordinates.NormalizeHeadingRadians(SimMath.Atan2((double)direction.Y, direction.X));

        Vector3 position = previous.PositionMeters;
        if (direction != Vector2.Zero)
        {
            position += velocity * stepSeconds;
            position.Z = previous.PositionMeters.Z;
        }

        return new PlayerSnapshot(previous.EntityId, previous.PlayerId, previous.TeamId, position, velocity, heading);
    }
}

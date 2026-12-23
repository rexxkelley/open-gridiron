// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Contact;

/// <summary>
/// Leaving his feet for a ball he cannot reach running. The target gets one chance, on the tick the falling ball
/// passes his waist, and only for a ball in front of him and barely out of reach. If he holds on he is on the ground.
/// </summary>
public static class LayoutCatch
{
    /// <summary>The falling ball is judged as it passes this height.</summary>
    public const float LayoutHeightMeters = 1.0f;

    /// <summary>How far past his running reach a full lay-out gets his hands.</summary>
    public const float ExtensionMeters = 1.05f;

    private const float MinimumSpeedMetersPerSecond = 3.5f;
    private const float MinimumAlignment = 0.55f;

    /// <summary>How much of the extension the ball needs, 0..1, or null when a lay-out would not get him there.</summary>
    public static float? Stretch(Vector3 ball, Vector3 receiver, Vector3 receiverVelocity, float reachMeters)
    {
        Vector2 offset = new(ball.X - receiver.X, ball.Y - receiver.Y);
        Vector2 velocity = new(receiverVelocity.X, receiverVelocity.Y);
        float distance = offset.Length(), speed = velocity.Length();
        if (!float.IsFinite(distance) || !float.IsFinite(speed) || speed < MinimumSpeedMetersPerSecond ||
            distance <= reachMeters || distance > reachMeters + ExtensionMeters ||
            Vector2.Dot(offset, velocity) < MinimumAlignment * distance * speed)
        {
            return null;
        }

        return (distance - reachMeters) / ExtensionMeters;
    }

    /// <summary>Contact quality of the attempt for the ordinary catch roll: poor at best, worse the further he stretches.</summary>
    internal static float Quality(float stretch) => 0.5f - 0.35f * stretch;
}

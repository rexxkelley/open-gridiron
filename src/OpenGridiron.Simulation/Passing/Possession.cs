// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Passing;

/// <summary>
/// Authoritative ball placement, snap transfer and held-ball helpers for the M2 practice drill.
/// Presentation and animation only consume the resulting snapshots.
/// </summary>
internal static class Possession
{
    /// <summary>Radial tolerance between the snap arrival point and the quarterback's hand.</summary>
    internal const float SnapCatchToleranceMeters = 0.45f;

    /// <summary>Upper bound on the launch-locked transfer speed.</summary>
    internal const float MaximumSnapSpeedMetersPerSecond = 12.5f;

    internal const float UnderCenterSnapSeconds = 0.30f;
    internal const float ShotgunSnapSeconds = 0.65f;

    internal const float MinimumHeightMeters = 1;
    internal const float MaximumHeightMeters = 2.5f;

    private const float HandForwardMeters = 0.20f;
    private const float HandRightMeters = 0.16f;
    private const float HandHeightRatio = 0.58f;
    private const float MaximumSnapSeconds = 2;
    private const float MaximumStepSeconds = 0.25f;
    private const float MaximumReleaseSpeedMetersPerSecond = 45;
    private const float DirectionEpsilon = 0.00001f;

    /// <summary>Places football 1 at the center's snap spot without a possession owner.</summary>
    internal static BallSnapshot Ready(PlayerSnapshot center, FootballProperties ball)
    {
        ArgumentNullException.ThrowIfNull(center);
        ArgumentNullException.ThrowIfNull(ball);
        ball.Validate();

        Vector3 spot = center.PositionMeters;
        return new BallSnapshot(
            new FootballId(1),
            BallPhase.Ready,
            null,
            new Vector3(spot.X, spot.Y, ball.RadiusMeters),
            Vector3.Zero,
            Quaternion.Identity,
            Vector3.Zero);
    }

    /// <summary>
    /// Approximate throwing-hand socket derived only from authoritative position, heading and height.
    /// Simulation +Y is the player's left, so the hand sits slightly forward and to the right.
    /// </summary>
    internal static Vector3 Hand(PlayerSnapshot player, float heightMeters)
    {
        ArgumentNullException.ThrowIfNull(player);
        ValidateHeight(heightMeters);

        float heading = (float)player.HeadingRadians;
        var forward = new Vector3(SimMath.Cos(heading), SimMath.Sin(heading), 0);
        var right = new Vector3(forward.Y, -forward.X, 0);
        return player.PositionMeters
            + forward * HandForwardMeters
            + right * HandRightMeters
            + new Vector3(0, 0, heightMeters * HandHeightRatio);
    }

    /// <summary>Attaches a held ball to the owner's hand for the possessed or preparing phase.</summary>
    internal static BallSnapshot Attach(BallSnapshot ball, PlayerSnapshot owner, float heightMeters, BallPhase phase)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (phase is not (BallPhase.Possessed or BallPhase.Preparing))
        {
            throw new ArgumentOutOfRangeException(nameof(phase), phase, "A held ball must be possessed or preparing.");
        }

        Vector3 hand = Hand(owner, heightMeters);
        float heading = (float)FieldCoordinates.NormalizeHeadingRadians(owner.HeadingRadians);
        Quaternion orientation = SimMath.CreateFromAxisAngle(Vector3.UnitZ, heading);
        return new BallSnapshot(
            ball.Id,
            phase,
            owner.PlayerId,
            hand,
            owner.VelocityMetersPerSecond,
            orientation,
            Vector3.Zero);
    }

    /// <summary>Reception tick for the style, rounded to the match's fixed tick rate.</summary>
    internal static int SnapTicks(SnapStyle style, int tickRateHz)
    {
        if (!Enum.IsDefined(style))
        {
            throw new ArgumentOutOfRangeException(nameof(style), style, "Unknown snap style.");
        }

        if (tickRateHz is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(tickRateHz));
        }

        float seconds = style switch
        {
            SnapStyle.UnderCenter => UnderCenterSnapSeconds,
            SnapStyle.Shotgun => ShotgunSnapSeconds,
            _ => throw new ArgumentOutOfRangeException(nameof(style), style, "Unknown snap style.")
        };
        return Math.Max(1, (int)MathF.Round(seconds * tickRateHz, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// Starts a launch-locked transfer from the ready spot toward the quarterback's hand.
    /// The target and velocity are fixed from the launch pose; later quarterback movement is not tracked.
    /// </summary>
    internal static BallSnapshot BeginSnap(
        BallSnapshot ball, PlayerSnapshot quarterback, float heightMeters, float durationSeconds)
    {
        ArgumentNullException.ThrowIfNull(quarterback);
        if (ball.Phase != BallPhase.Ready || ball.Owner is not null)
        {
            throw new ArgumentException("A snap must begin from an unowned ready ball.", nameof(ball));
        }

        if (!float.IsFinite(durationSeconds) || durationSeconds < 0.05f || durationSeconds > MaximumSnapSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(durationSeconds));
        }

        Vector3 target = Hand(quarterback, heightMeters);
        Vector3 velocity = (target - ball.PositionMeters) / durationSeconds;
        float speed = velocity.Length();
        if (!IsFinite(velocity) || speed > MaximumSnapSpeedMetersPerSecond)
        {
            throw new ArgumentOutOfRangeException(
                nameof(durationSeconds), "The requested snap exceeds the bounded transfer speed.");
        }

        return ball with
        {
            Phase = BallPhase.Snapping,
            Owner = null,
            VelocityMetersPerSecond = velocity,
            Orientation = speed > 0 ? AlignLongAxis(velocity) : ball.Orientation,
            AngularVelocityRadiansPerSecond = Vector3.Zero
        };
    }

    /// <summary>
    /// Advances one tick of the launch-locked transfer. On the scheduled reception tick the ball is
    /// tested once against the quarterback's current hand; a miss continues as a loose football.
    /// </summary>
    internal static BallSnapshot StepSnap(
        BallSnapshot ball, PlayerSnapshot quarterback, float heightMeters, bool receptionTick, float dt)
    {
        ArgumentNullException.ThrowIfNull(quarterback);
        if (ball.Phase != BallPhase.Snapping)
        {
            throw new ArgumentException("Only a snapping ball transfers toward its receiver.", nameof(ball));
        }

        if (!float.IsFinite(dt) || dt <= 0 || dt > MaximumStepSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(dt));
        }

        Vector3 position = ball.PositionMeters + ball.VelocityMetersPerSecond * dt;
        if (!IsFinite(position))
        {
            throw new InvalidOperationException("The snap produced a non-finite ball position.");
        }

        BallSnapshot advanced = ball with { PositionMeters = position };
        if (!receptionTick)
        {
            return advanced;
        }

        Vector3 hand = Hand(quarterback, heightMeters);
        if (Vector3.Distance(position, hand) <= SnapCatchToleranceMeters)
        {
            return Attach(advanced, quarterback, heightMeters, BallPhase.Possessed);
        }

        return advanced with { Phase = BallPhase.Loose, Owner = null };
    }

    /// <summary>
    /// Commits a throw from the owner's post-move hand pose. The caller owns release legality and events.
    /// </summary>
    internal static BallSnapshot Release(
        BallSnapshot ball,
        PlayerSnapshot owner,
        float heightMeters,
        Vector3 velocityMetersPerSecond,
        Vector3 angularVelocityRadiansPerSecond)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (ball.Phase is not (BallPhase.Possessed or BallPhase.Preparing) || ball.Owner != owner.PlayerId)
        {
            throw new ArgumentException("Only the owning player can release a held ball.", nameof(ball));
        }

        if (!IsFinite(velocityMetersPerSecond))
        {
            throw new ArgumentOutOfRangeException(nameof(velocityMetersPerSecond));
        }

        if (!IsFinite(angularVelocityRadiansPerSecond))
        {
            throw new ArgumentOutOfRangeException(nameof(angularVelocityRadiansPerSecond));
        }

        float speed = velocityMetersPerSecond.Length();
        if (speed <= 0 || speed > MaximumReleaseSpeedMetersPerSecond)
        {
            throw new ArgumentOutOfRangeException(nameof(velocityMetersPerSecond));
        }

        Vector3 hand = Hand(owner, heightMeters);
        return new BallSnapshot(
            ball.Id,
            BallPhase.InFlight,
            null,
            hand,
            velocityMetersPerSecond,
            AlignLongAxis(velocityMetersPerSecond),
            angularVelocityRadiansPerSecond);
    }

    private static Quaternion AlignLongAxis(Vector3 direction)
    {
        Vector3 normalized = Vector3.Normalize(direction);
        Vector3 cross = Vector3.Cross(Vector3.UnitX, normalized);
        float length = cross.Length();
        if (length <= DirectionEpsilon)
        {
            return Vector3.Dot(Vector3.UnitX, normalized) > 0
                ? Quaternion.Identity
                : SimMath.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI);
        }

        return Quaternion.Normalize(
            new Quaternion(cross, 1 + Vector3.Dot(Vector3.UnitX, normalized)));
    }

    private static void ValidateHeight(float heightMeters)
    {
        if (!float.IsFinite(heightMeters) || heightMeters is < MinimumHeightMeters or > MaximumHeightMeters)
        {
            throw new ArgumentOutOfRangeException(nameof(heightMeters));
        }
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

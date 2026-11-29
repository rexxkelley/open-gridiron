// SPDX-License-Identifier: Apache-2.0

using System.Numerics;

namespace OpenGridiron.Contracts;

public enum KickKind { Kickoff, OnsideKick, Punt, FieldGoal, ExtraPoint }

/// <summary>Normalized kicking capabilities.</summary>
public sealed record KickerAttributes(
    float LegStrength = 0.78f, float Accuracy = 0.83f, float Technique = 0.80f, float Consistency = 0.81f)
{
    public static KickerAttributes Reference { get; } = new();
    public static KickerAttributes PunterReference { get; } = new(0.88f, 0.72f, 0.82f, 0.79f);

    public void Validate()
    {
        if (!(LegStrength is >= 0 and <= 1 && Accuracy is >= 0 and <= 1 &&
            Technique is >= 0 and <= 1 && Consistency is >= 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(KickerAttributes));
        }
    }
}

/// <summary>Relative horizontal aim and elevation are in radians.</summary>
public readonly record struct KickIntent(
    KickKind Kind, float Power, float AimOffsetRadians, float ElevationRadians, bool FairCatchSignaled = false)
{
    public bool IsValid() => Enum.IsDefined(Kind) && Power is >= 0 and <= 1 &&
        AimOffsetRadians is >= -MathF.PI and <= MathF.PI && ElevationRadians is >= 0 and <= MathF.PI / 2;
}

public enum KickResultKind
{
    None, Good, MissedWideLeft, MissedWideRight,
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720", Justification = "Short is the football ruling.")]
    Short, Blocked, Touchback35, Touchback20, Returned,
    FairCatch, Downed, OutOfBounds, ShortOfLandingZone, OnsideRecoveredKicking, OnsideRecoveredReceiving
}

public sealed record KickOutcomeSnapshot(
    KickKind Kind, float LaunchSpeedMetersPerSecond, float LaunchAngleRadians, float MaxHeightMeters,
    float HangTimeSeconds, Vector3 LandingSpotMeters, float? GoalpostCrossingYMeters, float? GoalpostCrossingZMeters,
    KickResultKind ResultKind, float ReturnYards, float FinalSpotXMeters);

/// <summary>Live phase of a kick. Pre-snap alignment stays in the normal presentation phase.</summary>
public enum KickLivePhase
{
    Setup,
    Flight,
    Return,
    Dead
}

/// <summary>Committed ball state for a live kickoff or punt.</summary>
public readonly record struct KickBallSnapshot(
    Vector3 PositionMeters,
    Vector3 VelocityMetersPerSecond,
    bool InFlight,
    EntityId? Carrier = null)
{
    public bool IsFinite() =>
        float.IsFinite(PositionMeters.X) && float.IsFinite(PositionMeters.Y) && float.IsFinite(PositionMeters.Z) &&
        float.IsFinite(VelocityMetersPerSecond.X) && float.IsFinite(VelocityMetersPerSecond.Y) &&
        float.IsFinite(VelocityMetersPerSecond.Z);
}

/// <summary>
/// One committed live kick tick. Players are authoritative world positions; the presentation only consumes them.
/// ControlledPlayer is the user's current actor, or null when the unit is fully AI-controlled.
/// </summary>
public sealed record KickLiveSnapshot(
    MatchSnapshot Players,
    KickBallSnapshot Ball,
    KickLivePhase Phase,
    int ElapsedTicks,
    EntityId? ControlledPlayer = null,
    KickOutcomeSnapshot? Outcome = null)
{
    /// <summary>The kick being played live. Null from producers that predate field-goal and try kicks.</summary>
    public KickKind? Kind { get; init; }

    /// <summary>
    /// The committed #37 return direction the live unit is executing. Null when the receiving side made no call
    /// or the kick has no return. Additive and omitted from serialization when null.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ReturnVariant? ReturnCall { get; init; }

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Players);
        if (!Ball.IsFinite() || ElapsedTicks < 0 || Kind is { } kind && !Enum.IsDefined(kind))
        {
            throw new ArgumentException("The live kick snapshot has invalid ball or elapsed state.", nameof(Ball));
        }

        if (Ball.InFlight && Ball.Carrier is not null)
        {
            throw new ArgumentException("A ball in flight cannot have a carrier.", nameof(Ball));
        }

        if (Ball.Carrier is { } carrier && !Players.Players.Any(player => player.EntityId == carrier))
        {
            throw new ArgumentException("The ball carrier must belong to the committed roster.", nameof(Ball));
        }

        if (ControlledPlayer is { } controlled && !Players.Players.Any(player => player.EntityId == controlled))
        {
            throw new ArgumentException("The controlled player must belong to the committed roster.", nameof(ControlledPlayer));
        }

        if (Phase == KickLivePhase.Dead && Outcome is null)
        {
            throw new ArgumentException("A dead live kick must carry its final outcome.", nameof(Outcome));
        }
    }
}

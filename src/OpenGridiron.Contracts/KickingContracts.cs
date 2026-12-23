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

/// <summary>What the man under a kick means to do about it.</summary>
public enum KickFieldingPlan
{
    /// <summary>Get under it and take it.</summary>
    Field,

    /// <summary>He has signaled: he takes it where he stands.</summary>
    FairCatch,

    /// <summary>He wants nothing to do with it, and gets out of its way.</summary>
    LetGo,

    /// <summary>It is on the ground and he is going to get it.</summary>
    PickUp
}

/// <summary>
/// The returner and a kick nobody has yet. <see cref="SpotMeters"/> and <see cref="TicksToBall"/> say where and when the
/// ball will be at hand height for him; once it is on the ground they are where it is now.
/// </summary>
/// <param name="SignalTick">When he put his hand up for a fair catch.</param>
/// <param name="MuffedBy">Who last had it in his hands and lost it.</param>
/// <param name="MuffedTick">When he did.</param>
public sealed record KickFieldingSnapshot(PlayerId Returner, KickFieldingPlan Plan, Vector3 SpotMeters, int TicksToBall,
    SimulationTick? SignalTick = null, PlayerId? MuffedBy = null, SimulationTick? MuffedTick = null);

/// <summary>The kicking team's own business, decided before anybody moves. Ticks count from live setup.</summary>
/// <param name="StrikeTick">When the foot meets the ball.</param>
/// <param name="SnapTicks">When the long snap is in the hands it is for; 0 off a tee.</param>
/// <param name="DropTick">When a punter lets go of the ball; 0 for any other kick.</param>
/// <param name="BlockedBy">Who got a hand on it.</param>
public sealed record KickOperationSnapshot(KickIntent Intent, PlayerId Kicker, int StrikeTick, int SnapTicks = 0,
    int DropTick = 0, PlayerId? Snapper = null, PlayerId? Holder = null, SnapKind Snap = SnapKind.Clean,
    bool LeftFooted = false, PlayerId? BlockedBy = null);

public readonly record struct KickJumpSnapshot(PlayerId Player, SimulationTick LeftGround);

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

    /// <summary>The returner's plan while the ball is his to field. Null on a kick without one.</summary>
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public KickFieldingSnapshot? Fielding { get; init; }

    /// <summary>Who snaps, holds and kicks, and when. Null from producers without a real operation.</summary>
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public KickOperationSnapshot? Operation { get; init; }

    /// <summary>The rushers in the air for a block, with the tick each left his feet. Null when nobody is.</summary>
    [System.Text.Json.Serialization.JsonIgnore(
        Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<KickJumpSnapshot>? Jumps { get; init; }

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

        if (Fielding is { } fielding && (!Enum.IsDefined(fielding.Plan) || !float.IsFinite(fielding.SpotMeters.LengthSquared()) ||
            fielding.TicksToBall < 0 || !Players.Players.Any(player => player.PlayerId == fielding.Returner)))
        {
            throw new ArgumentException("The fielding plan must name a committed player and a finite spot.", nameof(Fielding));
        }

        if (Operation is { } operation && (!operation.Intent.IsValid() || !Enum.IsDefined(operation.Snap) ||
            operation.SnapTicks < 0 || operation.DropTick < 0 || operation.StrikeTick < Math.Max(operation.SnapTicks, operation.DropTick) ||
            !Players.Players.Any(player => player.PlayerId == operation.Kicker)))
        {
            throw new ArgumentException("The kicking operation must name a committed kicker and keep its order.", nameof(Operation));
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

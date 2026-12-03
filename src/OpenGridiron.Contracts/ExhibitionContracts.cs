// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

public enum TeamSide { Home, Away }
public enum ControlMode { Human, Ai }
public enum CoinTossCall { Heads, Tails }
public enum CoinTossChoice { Receive, Defer, Kick }
public enum TryOption { ExtraPoint, TwoPoint }

/// <summary>
/// Receiving-team return direction for a kickoff or punt. Left and right are relative to the receiving
/// team's direction of advance. <see cref="FairCatch"/> is legal only for a punt.
/// </summary>
public enum ReturnVariant { Middle, Left, Right, FairCatch }

/// <summary>
/// Difficulty of a computer-controlled team. It changes how well that team decides (its coach's play calling
/// and its players' awareness, reactions, vision and risk-taking), never speed, strength or any physical
/// ability. <see cref="Pro"/> is the reference: players act on their roster ratings unchanged. The values are
/// signed steps from the reference so the default serializes as nothing and existing replays keep their hashes.
/// </summary>
public enum AiDifficulty { Rookie = -1, Pro = 0, AllPro = 1, Legend = 2 }

public enum ExhibitionPhase
{
    Setup, CoinToss, Pregame, PlaySelection, PreSnap, LivePlay, DeadBall, PenaltyEnforcement,
    BetweenPlays, QuarterBreak, Halftime, OvertimeCoinToss, Overtime, Final
}

public readonly record struct GameClockState(
    int Quarter, bool IsOvertime, int OvertimePeriod, int RemainingTicks, bool Running,
    bool TwoMinuteWarningTriggered, int QuarterLengthTicks);

public readonly record struct PlayClockState(int RemainingTicks, bool Running, int ResetSeconds);

/// <summary>Yard-line values are relative to the current possessing team's own goal.</summary>
public readonly record struct DownDistanceState(
    int Down, float YardsToGain, float LineOfScrimmageYardsFromOwnGoal, float LineToGainYardsFromOwnGoal,
    bool IsGoalToGo, int AttackSign, bool IsTryAttempt, bool IsKickoff);

public sealed record ScoreState(
    int HomeScore, int AwayScore, ImmutableArray<int> HomeQuarterScores, ImmutableArray<int> AwayQuarterScores,
    int HomeTimeouts, int AwayTimeouts);

/// <summary>Frozen match-start configuration. A null quarter-length override uses the ruleset value.</summary>
public sealed record ExhibitionConfig(
    string HomeTeamId, string AwayTeamId, ControlMode HomeControl, ControlMode AwayControl,
    RulesetDefinition Ruleset, ulong Seed = 42, int? QuarterLengthSeconds = null, bool OvertimeEnabled = true,
    string WeatherProfile = "clear")
{
    /// <summary>
    /// Optional accelerated-clock play-clock floor in seconds (e.g., 15 or 20). When set, eligible
    /// running-clock huddle transitions run the game and play clocks down to this floor without
    /// bypassing two-minute warnings or period boundaries. Null disables accelerated clock.
    /// </summary>
    public int? AcceleratedClockFloorSeconds { get; init; }

    /// <summary>
    /// True when the game is played at a neutral site. Additive with a default of false, so existing
    /// configurations are unchanged. Disables the visiting offense's home-field pressure cadence.
    /// </summary>
    public bool NeutralSite { get; init; }

    /// <summary>
    /// Difficulty of the home team when the computer controls it. Additive with a default of
    /// <see cref="AiDifficulty.Pro"/>, which is omitted when serialized so existing configurations and state
    /// hashes are unchanged. A human-controlled team ignores it.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public AiDifficulty HomeDifficulty { get; init; }

    /// <summary>Difficulty of the away team when the computer controls it. See <see cref="HomeDifficulty"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public AiDifficulty AwayDifficulty { get; init; }

    /// <summary>The configured difficulty for one side; it applies only while the computer controls that side.</summary>
    public AiDifficulty DifficultyFor(TeamSide side) => side == TeamSide.Home ? HomeDifficulty : AwayDifficulty;

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Ruleset);
        Ruleset.Validate();
        if (!ExhibitionValidation.IsId(HomeTeamId) || !ExhibitionValidation.IsId(AwayTeamId) ||
            StringComparer.Ordinal.Equals(HomeTeamId, AwayTeamId) || !Enum.IsDefined(HomeControl) ||
            !Enum.IsDefined(AwayControl) || !Enum.IsDefined(HomeDifficulty) || !Enum.IsDefined(AwayDifficulty) ||
            QuarterLengthSeconds is < 120 or > 900 ||
            !ExhibitionValidation.IsId(WeatherProfile) ||
            (AcceleratedClockFloorSeconds is int floor &&
             (floor < 1 || floor >= Ruleset.StandardPlayClockSeconds)))
        {
            throw new ArgumentException("Invalid exhibition configuration.", nameof(ExhibitionConfig));
        }
    }
}

public enum ExhibitionCommandKind
{
    ChooseCoinToss, SelectOffensePlay, SelectDefensePlay, Audible, CallTimeout, Snap,
    AcceptPenalty, DeclinePenalty, AdvancePhase, KickIntent, ChooseTryOption, Rematch,
    RequestHurryUp, SetDefensiveStrength,
    /// <summary>
    /// Additive #18 intent: the human-controlled offense moves one eligible receiver to a new pre-snap
    /// alignment. Accepted only before the snap and only once per snap.
    /// </summary>
    ManualMotion,

    /// <summary>
    /// Additive #23 intent: the human-controlled defense moves one listed defender to a new pre-snap
    /// alignment. Accepted only before the snap, only for the defense, and only once per snap.
    /// </summary>
    RepositionDefender,
    HotRoute, ProtectionSlide,

    /// <summary>
    /// Additive #11 intent: the human-controlled offense mirrors the selected play across the play-frame
    /// lateral axis. Accepted at most once per call, before the snap.
    /// </summary>
    FlipOffensePlay,

    /// <summary>
    /// Additive #37 intent: the human-controlled receiving team commits a kickoff or punt return direction.
    /// Accepted only before the kick, only for the side not kicking, and only once per kick.
    /// </summary>
    ReturnCall
}

/// <summary>Legal direction of a pre-snap pass-protection slide. <see cref="None"/> is the unadjusted call.</summary>
public enum ProtectionSlide { None, Left, Right, Center }

/// <summary>One committed hot-route adjustment: the receiver slot, route kind and its authored depth.</summary>
public readonly record struct HotRouteState(int Slot, RouteKind Route, float DepthMeters);

/// <summary>One game-level intent for the next exhibition tick. Player input uses CommandEnvelope on the active play.</summary>
public sealed record ExhibitionCommand(
    int SchemaVersion, MatchId MatchId, long Sequence, SimulationTick IntendedTick, TeamSide Team,
    ExhibitionCommandKind Kind, string? PlayId = null, CoinTossCall? TossCall = null,
    CoinTossChoice? TossChoice = null, KickIntent? Kick = null, TryOption? Try = null)
{
    /// <summary>Strength call carried only by <see cref="ExhibitionCommandKind.SetDefensiveStrength"/>.</summary>
    public DefensiveStrengthCall? StrengthCall { get; init; }

    /// <summary>Offense-local receiver slot carried only by <see cref="ExhibitionCommandKind.ManualMotion"/>.</summary>
    public int? MotionSlot { get; init; }

    /// <summary>Play-local destination alignment in meters, carried only by <see cref="ExhibitionCommandKind.ManualMotion"/>.</summary>
    public Vector2? MotionAlignmentMeters { get; init; }

    /// <summary>
    /// Play-local defensive player identity (the defensive roster starts after the offensive slots), carried only by
    /// <see cref="ExhibitionCommandKind.RepositionDefender"/>.
    /// </summary>
    public int? DefenderPlayerId { get; init; }

    /// <summary>
    /// Play-local destination alignment in meters, carried only by
    /// <see cref="ExhibitionCommandKind.RepositionDefender"/>.
    /// </summary>
    public Vector2? DefenderAlignmentMeters { get; init; }

    /// <summary>Receiver slot carried only by <see cref="ExhibitionCommandKind.HotRoute"/>.</summary>
    public int? HotRouteSlot { get; init; }

    /// <summary>Route kind carried only by <see cref="ExhibitionCommandKind.HotRoute"/>.</summary>
    public RouteKind? HotRouteRoute { get; init; }

    /// <summary>Slide direction carried only by <see cref="ExhibitionCommandKind.ProtectionSlide"/>.</summary>
    public ProtectionSlide? ProtectionSlide { get; init; }

    /// <summary>Return direction carried only by <see cref="ExhibitionCommandKind.ReturnCall"/>.</summary>
    public ReturnVariant? ReturnCall { get; init; }

    public bool IsWellFormed() =>
        SchemaVersion == 1 && MatchId.Value > 0 && Sequence > 0 && IntendedTick.Value > 0 &&
        Enum.IsDefined(Team) && Enum.IsDefined(Kind) &&
        (Kind is ExhibitionCommandKind.SelectOffensePlay or ExhibitionCommandKind.SelectDefensePlay or ExhibitionCommandKind.Audible
            ? ExhibitionValidation.IsId(PlayId)
            : Kind == ExhibitionCommandKind.RequestHurryUp
                ? PlayId is null || ExhibitionValidation.IsId(PlayId)
                : PlayId is null) &&
        (Kind == ExhibitionCommandKind.ManualMotion
            ? MotionSlot is >= 0 and <= 21 && MotionAlignmentMeters is { } motion &&
              float.IsFinite(motion.X) && float.IsFinite(motion.Y) &&
              MathF.Abs(motion.X) <= 60 && MathF.Abs(motion.Y) <= 40
            : MotionSlot is null && MotionAlignmentMeters is null) &&
        (Kind == ExhibitionCommandKind.RepositionDefender
            ? DefenderPlayerId is >= 1 and <= 22 && DefenderAlignmentMeters is { } alignment &&
              float.IsFinite(alignment.X) && float.IsFinite(alignment.Y) &&
              MathF.Abs(alignment.X) <= 60 && MathF.Abs(alignment.Y) <= 40
            : DefenderPlayerId is null && DefenderAlignmentMeters is null) &&
        (Kind == ExhibitionCommandKind.ChooseCoinToss
            ? TossCall.HasValue && Enum.IsDefined(TossCall.Value) &&
              TossChoice.HasValue && Enum.IsDefined(TossChoice.Value)
            : TossCall is null && TossChoice is null) &&
        (Kind == ExhibitionCommandKind.KickIntent ? Kick is { } kick && kick.IsValid() : Kick is null) &&
        (Kind == ExhibitionCommandKind.ChooseTryOption ? Try.HasValue && Enum.IsDefined(Try.Value) : Try is null) &&
        (Kind == ExhibitionCommandKind.HotRoute
            ? HotRouteSlot is >= 0 and <= 21 && HotRouteRoute is { } route && Enum.IsDefined(route)
            : HotRouteSlot is null && HotRouteRoute is null) &&
        (Kind == ExhibitionCommandKind.ProtectionSlide
            ? ProtectionSlide is { } slide && Enum.IsDefined(slide) && slide != OpenGridiron.Contracts.ProtectionSlide.None
            : ProtectionSlide is null) &&
        (Kind == ExhibitionCommandKind.ReturnCall
            ? ReturnCall.HasValue && Enum.IsDefined(ReturnCall.Value)
            : ReturnCall is null);
}

public enum ExhibitionEventKind
{
    GameStarted, CoinTossResolved, PlaySelected, Snap, PlayRuled, FirstDown, Touchdown, FieldGoalGood, FieldGoalMissed,
    ExtraPointGood, ExtraPointMissed, TwoPointGood, TwoPointFailed, Safety, Touchback, Turnover, TurnoverOnDowns,
    PenaltyFlagged, PenaltyEnforced, PenaltyDeclined, TimeoutCalled, TwoMinuteWarning, QuarterEnded, Halftime,
    OvertimeStarted, GameFinal, HurryUpStarted, AcceleratedClockRunoff,
    /// <summary>An accepted #18 manual pre-snap motion committed a new alignment.</summary>
    ManualMotion,
    /// <summary>An accepted #23 defensive reposition committed a new pre-snap alignment.</summary>
    RepositionDefender, HotRouteChanged, ProtectionSlideChanged,
    /// <summary>An accepted #37 receiving-team return direction is committed for the next kick.</summary>
    ReturnCall,
    /// <summary>An accepted #11 offense flip committed the mirrored play definition.</summary>
    PlayFlipped
}

public sealed record ExhibitionEvent(
    SimulationTick Tick, int Ordinal, ExhibitionEventKind Kind, TeamSide? Team = null, string? Detail = null,
    PlayRuling? Ruling = null, PenaltyFlag? Penalty = null);

/// <summary>
/// Committed lateral mirror of the selected offensive play. <see cref="CommittedPlay"/> is the exact definition
/// the authority builds its execution plan from, so presentation art and executed assignments cannot disagree.
/// </summary>
public sealed record OffensePlayFlipState(string PlayId, PlayDefinition CommittedPlay);

/// <summary>Committed exhibition state. ActivePlaySnapshot contains authoritative world coordinates and play-local IDs.</summary>
public sealed record ExhibitionSnapshot(
    MatchId MatchId, SimulationTick GameTick, ExhibitionPhase Phase, ExhibitionConfig Config,
    TeamSide Possession, TeamSide? KickingTeam, ScoreState Score, GameClockState GameClock, PlayClockState PlayClock,
    DownDistanceState DownDistance, MatchSnapshot? ActivePlaySnapshot, string? SelectedOffensePlayId,
    string? SelectedDefensePlayId, ImmutableArray<PenaltyFlag> PendingPenalties, PlayRuling? LastRuling,
    int PlayNumber, int DriveNumber, TeamSide? Winner, bool IsTie, string StateHash)
{
    public KickOutcomeSnapshot? LastKick { get; init; }
    public bool HurryUpActive { get; init; }
    public int AcceleratedClockRunoffTicks { get; init; }
    public KickLiveSnapshot? KickLive { get; init; }

    /// <summary>Authoritative strength alignment of the prepared scrimmage play; null when no play is aligned.</summary>
    public DefensiveStrengthState? DefensiveStrength { get; init; }

    /// <summary>
    /// Committed pre-snap pass-protection slide for the prepared scrimmage play. Additive: omitted at its default
    /// <see cref="OpenGridiron.Contracts.ProtectionSlide.None"/> so legacy snapshots keep their serialized shape and hashes.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ProtectionSlide ProtectionSlide { get; init; }

    /// <summary>
    /// Authoritative lateral world Y of the next or current snap (P2-Hash). Additive: omitted at the center spot so
    /// legacy snapshots keep their serialized shape and hashes.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float BallSpotYMeters { get; init; }

    /// <summary>
    /// Committed hot-route adjustment for one eligible receiver on the prepared play. Null when the called routes
    /// are unchanged; omitted from serialization when null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HotRouteState? HotRoute { get; init; }

    /// <summary>
    /// Committed #37 receiving-team return direction for the next kick. Null when the receiving side has not
    /// called a return; omitted from serialization when null so legacy snapshots keep their shape and hashes.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ReturnVariant? ReturnCall { get; init; }

    /// <summary>
    /// Committed play mirror when the human offense has accepted a flip for the current call. Null otherwise, so
    /// snapshots without a flip serialize and hash exactly as before.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OffensePlayFlipState? OffenseFlip { get; init; }
}

internal static class ExhibitionValidation
{
    internal static bool IsId(string? value) =>
        value is { Length: > 0 and <= 80 } &&
        char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(static character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    internal static bool IsLabel(string? value) =>
        value is { Length: > 0 and <= 120 } && !string.IsNullOrWhiteSpace(value) &&
        !value.Any(char.IsControl);
}

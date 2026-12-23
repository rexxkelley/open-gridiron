// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

/// <summary>Versioned, data-only rules configuration. Spots are measured from the receiving or offending team's own goal as applicable.</summary>
public sealed record RulesetDefinition(
    string Id = "pro-2025-v1", int SchemaVersion = 1, string Name = "Professional 2025",
    string ReferenceRulebookEdition = "2025 NFL Official Playing Rules",
    int QuarterLengthSeconds = 900, int StandardPlayClockSeconds = 40, int AdministrativePlayClockSeconds = 25,
    int TimeoutsPerHalf = 3, int OvertimePeriodLengthSeconds = 600, bool OvertimeBothTeamsPossess = true,
    bool OvertimeAllowTies = true, int KickoffSpotYards = 35, int KickoffLandingZoneStartYards = 0,
    int KickoffLandingZoneEndYards = 20, int FlyTouchbackYards = 35, int BouncedTouchbackYards = 20,
    int ShortKickoffSpotYards = 40, int ExtraPointSpotYards = 15, int TwoPointSpotYards = 2,
    int TouchdownPoints = 6, int FieldGoalPoints = 3, int SafetyPoints = 2,
    int ExtraPointPoints = 1, int TwoPointPoints = 2, int DefensiveTwoPointPoints = 2,
    float WidthMeters = 5.6388f, float CrossbarHeightMeters = 3.048f,
    int TwoMinuteWarningSeconds = 120, int SecondHalfOutOfBoundsSeconds = 300,
    int FirstHalfOutOfBoundsSeconds = 120, int ScrimmageTouchbackYards = 20, int OvertimeTimeouts = 2)
{
    public static double EndLineXMeters => FieldDimensions.Reference.EndLineXMeters;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ScrimmageFieldFormat FieldFormat { get; init; }

    /// <summary>Maximum distance beyond the line of scrimmage an ineligible receiver may occupy at pass release (NFL 2025 Rule 8 §3 Art. 1: 1 yd; NFHS: 2 yd; NCAA: 3 yd).</summary>
    public float IneligibleDownfieldLimitYards { get; init; } = 1f;

    /// <summary>When false (NFL 2025 Rule 8 §3 Art. 1), ineligible-downfield applies to any legal forward pass; when true (NCAA/NFHS), only when the forward pass crosses the line of scrimmage.</summary>
    public bool IneligibleDownfieldRequiresCrossingLineOfScrimmage { get; init; }

    /// <summary>When true (NFL 2025 Rule 8 §3 Art. 1 Item 1), continuous legal contact initiated within the downfield limit exempts an ineligible blocker driven past it.</summary>
    public bool IneligibleDownfieldAllowsContinuousBlock { get; init; } = true;

    /// <summary>When true (NFL 2025 Rule 8 §3 Art. 1 Item 2), an ineligible player who separated after a legal initial block beyond the limit stays exempt if they stop, move laterally, or retreat before release.</summary>
    public bool IneligibleDownfieldAllowsStopAfterSeparation { get; init; } = true;

    /// <summary>When true (2025 NCAA Rule 7-3-10), a legal untargeted throwaway beyond a sideline does not draw an ineligible-downfield foul.</summary>
    public bool IneligibleDownfieldExemptsSidelineThrowaway { get; init; }

    /// <summary>Yardage enforced from the previous spot for an ineligible receiver downfield foul.</summary>
    public int IneligibleDownfieldPenaltyYards { get; init; } = 5;

    /// <summary>How far beyond the line a defender may keep his hands on a receiver while the quarterback has the ball (NFL 2025 Rule 8 §4: 5 yd). Zero allows it until the pass (NCAA, NFHS).</summary>
    public float DefensiveContactLimitYards { get; init; } = 5f;

    /// <summary>Yardage for defensive holding on a receiver, from the previous spot and with a first down (NFL: 5; NCAA, NFHS: 10).</summary>
    public int DefensiveHoldingPenaltyYards { get; init; } = 5;

    public void Validate()
    {
        if (SchemaVersion != 1 || !ExhibitionValidation.IsId(Id) || !Enum.IsDefined(FieldFormat) ||
            !ExhibitionValidation.IsLabel(Name) || !ExhibitionValidation.IsLabel(ReferenceRulebookEdition) ||
            QuarterLengthSeconds is < 120 or > 900 || StandardPlayClockSeconds is < 1 or > 60 ||
            AdministrativePlayClockSeconds < 1 || AdministrativePlayClockSeconds > StandardPlayClockSeconds ||
            TimeoutsPerHalf is < 0 or > 10 || OvertimeTimeouts is < 0 or > 10 ||
            OvertimePeriodLengthSeconds is < 60 or > 900 || !ValidSpot(KickoffSpotYards) ||
            KickoffLandingZoneStartYards != 0 || !ValidSpot(KickoffLandingZoneEndYards) ||
            !ValidSpot(FlyTouchbackYards) || !ValidSpot(BouncedTouchbackYards) || !ValidSpot(ShortKickoffSpotYards) ||
            !ValidSpot(ExtraPointSpotYards) || !ValidSpot(TwoPointSpotYards) || !ValidSpot(ScrimmageTouchbackYards) ||
            !ValidPoints(TouchdownPoints) || !ValidPoints(FieldGoalPoints) || !ValidPoints(SafetyPoints) ||
            !ValidPoints(ExtraPointPoints) || !ValidPoints(TwoPointPoints) || !ValidPoints(DefensiveTwoPointPoints) ||
            !(WidthMeters is >= 1 and <= 15 && CrossbarHeightMeters is >= 1 and <= 10) ||
            TwoMinuteWarningSeconds < 1 || TwoMinuteWarningSeconds > QuarterLengthSeconds ||
            FirstHalfOutOfBoundsSeconds < 0 || FirstHalfOutOfBoundsSeconds > 900 ||
            SecondHalfOutOfBoundsSeconds < 0 || SecondHalfOutOfBoundsSeconds > 900 ||
            !(float.IsFinite(IneligibleDownfieldLimitYards) && IneligibleDownfieldLimitYards is >= 0f and <= 10f) ||
            IneligibleDownfieldPenaltyYards is < 1 or > 15 ||
            !(DefensiveContactLimitYards is >= 0f and <= 20f) || DefensiveHoldingPenaltyYards is < 1 or > 15)
        {
            throw new ArgumentException("Invalid exhibition ruleset.", nameof(RulesetDefinition));
        }
    }

    private static bool ValidSpot(int yards) => yards is >= 1 and <= 49;
    private static bool ValidPoints(int points) => points is >= 1 and <= 10;
}

public enum PenaltyKind
{
    None, FalseStart, Offside, DelayOfGame, IllegalFormation, OffensiveHolding, DefensiveHolding,
    DefensivePassInterference, IllegalForwardPass, IntentionalGrounding, KickoffOutOfBounds, KickoffShortOfLandingZone,
    IneligibleReceiverDownfield, IllegalContact
}

public enum PenaltyEnforcementSpot { PreviousSpot, SpotOfFoul, SucceedingSpot, EndOfRun }

/// <summary>Observable foul evidence. A null offender identifies a team foul.</summary>
public sealed record PenaltyFlag(
    SimulationTick Tick, PenaltyKind Kind, TeamSide OffendingTeam, PlayerId? OffendingPlayer,
    float Yardage, bool AutomaticFirstDown, bool LossOfDown, bool DeadBallFoul,
    PenaltyEnforcementSpot EnforcementSpot, float SpotXMeters, string Reason);

public enum PenaltyDecisionKind { Accept, Decline, Offsetting }

public enum PlayOutcomeKind
{
    Run, CompletedPass, IncompletePass, BackwardPass, Interception, Fumble, TurnoverOnDowns,
    Touchback, Safety, Touchdown, Try, Kick, NoPlay
}

public enum ScoringKind { None, Touchdown, FieldGoal, Safety, ExtraPoint, TwoPoint, DefensiveTwoPoint }

public enum DeadBallReason
{
    DownByContact, OutOfBounds, IncompletePass, GoalLine, Safety, Touchback, LooseBallDead,
    DeadBallPenalty, KickEnded, SimulationLimit
}

/// <summary>Official result at the whistle, before or after disposition of the attached flags.</summary>
public sealed record PlayRuling(
    PlayOutcomeKind OutcomeKind, ScoringKind ScoringKind, TeamSide? ScoringTeam, int PointsAwarded,
    DeadBallReason DeadBallReason, Vector3 SpotMeters, float ForwardProgressXMeters, float YardsGained,
    bool PossessionChanged, TeamSide NextPossessionTeam, bool FirstDownEarned,
    bool ClockStops, bool ClockRestartsOnReady, bool ClockRestartsOnSnap, int PlayClockResetSeconds,
    bool UntimedDown, ImmutableArray<PenaltyFlag> Penalties, string Summary, bool ReplayDown = false,
    bool Completion = false);

// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

/// <summary>Roster slot role within a play. Formation identity lives in the play definition, not the role.</summary>
public enum PositionRole
{
    Quarterback, RunningBack, Fullback, Receiver, TightEnd, Center,
    Guard, Tackle, End, DefensiveTackle, Linebacker, Cornerback, Safety
}

/// <summary>The primitive a player executes for one play. Bounded to the M4 vertical slice.</summary>
public enum AssignmentKind
{
    PassRoute, PassProtect, RunBlock, Rush, ManCover, ZoneCover, Carry, CheckRelease, Pursue, Contain
}

/// <summary>Defensive shell call for the M4 baseline coverage families.</summary>
public enum CoverageShell { Man, Cover2, Cover3 }

/// <summary>Play family: a dropback pass concept or a designed quarterback run concept.</summary>
public enum PlayKind { Pass, Run }

/// <summary>
/// Authored concept layered on <see cref="PlayKind"/>: standard dropback/run, play-action, bootleg, or a
/// run-pass option. Standard is the default and keeps every schema-v1 document and digest unchanged.
/// </summary>
public enum PlayConcept { Standard, PlayAction, Bootleg, RunPassOption, Toss, Draw, ReadOption, SpeedOption }

/// <summary>One aligned participant slot in a play definition.</summary>
public sealed record PlaySlot(
    int Slot, PositionRole Role, Vector2 AlignmentMeters, bool Eligible)
{
    internal void Validate()
    {
        if (Slot is < 0 or > 21 || !Enum.IsDefined(Role) ||
            !float.IsFinite(AlignmentMeters.X) || !float.IsFinite(AlignmentMeters.Y) ||
            MathF.Abs(AlignmentMeters.X) > 60 || MathF.Abs(AlignmentMeters.Y) > 40)
        {
            throw new ArgumentException("Play slots need a bounded slot index, defined role and finite alignment.");
        }
    }
}

/// <summary>
/// When a pre-snap motion reaches its new alignment. <see cref="Shift"/> is a motion-and-set: the player
/// comes set before the snap. <see cref="AtSnap"/> is legal motion at the snap: the player may still be
/// moving laterally or backward when the ball is snapped.
/// </summary>
public enum MotionTiming { Shift, AtSnap }

/// <summary>
/// One authored pre-snap motion: an eligible receiver leaves its <see cref="PlaySlot.AlignmentMeters"/> and
/// takes <paramref name="AlignmentMeters"/> before the snap. The play then starts from the motion alignment.
/// Authored motion is additive schema-v1 content; a document without it is unchanged.
/// </summary>
public sealed record PlayMotion(int Slot, Vector2 AlignmentMeters, MotionTiming Timing = MotionTiming.Shift)
{
    /// <summary>Shortest legal motion so a request cannot be a no-op.</summary>
    public const float MinimumDisplacementMeters = 0.5f;

    /// <summary>Longest legal motion so a request cannot teleport a receiver across the formation.</summary>
    public const float MaximumDisplacementMeters = 12f;

    /// <summary>Receivers, tight ends and backs may motion; the quarterback and interior linemen may not.</summary>
    public static bool IsMovableRole(PositionRole role) =>
        role is PositionRole.Receiver or PositionRole.TightEnd or PositionRole.RunningBack or PositionRole.Fullback;

    internal void Validate()
    {
        if (Slot is < 0 or > 21 || !Enum.IsDefined(Timing) ||
            !float.IsFinite(AlignmentMeters.X) || !float.IsFinite(AlignmentMeters.Y) ||
            MathF.Abs(AlignmentMeters.X) > 60 || MathF.Abs(AlignmentMeters.Y) > 40)
        {
            throw new ArgumentException("A pre-snap motion needs a bounded slot, defined timing and finite alignment.");
        }
    }
}

/// <summary>
/// One assignment. Route uses the M2 <see cref="RouteKind"/> vocabulary; TargetSlot names the opposing player for
/// man coverage and blocking; ZoneCenter anchors zone drops. Unused fields stay default and are validated by kind.
/// </summary>
public sealed record PlayAssignment(
    int Slot, AssignmentKind Kind, RouteKind Route = RouteKind.Slant,
    int TargetSlot = -1, Vector2 ZoneCenter = default, float DepthMeters = 0)
{
    /// <summary>How the route is run. The simulation chooses it; <see cref="RouteMove.None"/>, and omitted, is as drawn.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RouteMove Move { get; init; }

    internal void Validate()
    {
        if (Slot is < 0 or > 21 || !Enum.IsDefined(Kind) ||
            !float.IsFinite(ZoneCenter.X) || !float.IsFinite(ZoneCenter.Y) ||
            !(DepthMeters is >= -5 and <= 40))
        {
            throw new ArgumentException("Assignments need bounded slots, defined kinds and finite geometry.");
        }

        switch (Kind)
        {
            case AssignmentKind.PassRoute when !Enum.IsDefined(Route):
            case AssignmentKind.ManCover when TargetSlot is < 0 or > 21:
                throw new ArgumentException("The assignment kind requires its route or target slot.");
        }
    }
}

/// <summary>
/// Versioned play definition: eleven offense or defense slots aligned from the line of scrimmage. Offense and
/// defense definitions join at play creation; the authority validates uniqueness and legal participation.
/// <see cref="Concept"/>, <see cref="ReadTargetSlot"/> and <see cref="Motion"/> are additive schema-v1 members;
/// all default to the legacy behavior so existing documents, digests and replay hashes are unchanged.
/// </summary>
public sealed record PlayDefinition(
    string Id, int SchemaVersion, string Name, bool Shotgun,
    IReadOnlyList<PlaySlot> Slots, IReadOnlyList<PlayAssignment> Assignments,
    PlayKind Kind = PlayKind.Pass, CoverageShell? Shell = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] PlayConcept Concept = PlayConcept.Standard,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<PlayMotion>? Motion = null)
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>
    /// Serialized form of <see cref="ReadTargetSlot"/>: omitted when unset so every legacy definition keeps its
    /// existing replay and state hash. Named reads participate in hashes and content digests.
    /// </summary>
    [JsonInclude]
    [JsonPropertyName("readTargetSlot")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal int? SerializedReadTargetSlot { get; init; }

    /// <summary>Authored receiver read target, or -1 when the concept does not name one.</summary>
    [JsonIgnore]
    public int ReadTargetSlot => SerializedReadTargetSlot ?? -1;

    /// <summary>Returns this definition with an explicit read target; -1 clears it.</summary>
    public PlayDefinition WithReadTargetSlot(int readTargetSlot)
    {
        if (readTargetSlot is < -1 or > 21)
        {
            throw new ArgumentOutOfRangeException(nameof(readTargetSlot));
        }

        return this with { SerializedReadTargetSlot = readTargetSlot >= 0 ? readTargetSlot : null };
    }

    /// <summary>
    /// Returns this definition with one existing pass-route assignment replaced by <paramref name="route"/> at
    /// <paramref name="depthMeters"/>. Additive pre-snap hot-route helper; the caller still owns legality checks.
    /// </summary>
    public PlayDefinition WithRoute(int slot, RouteKind route, float depthMeters)
    {
        if (!Enum.IsDefined(route))
        {
            throw new ArgumentOutOfRangeException(nameof(route));
        }

        if (!float.IsFinite(depthMeters) || depthMeters is < -5 or > 40)
        {
            throw new ArgumentOutOfRangeException(nameof(depthMeters));
        }

        ArgumentNullException.ThrowIfNull(Assignments);
        var replacements = Assignments.ToArray();
        for (int index = 0; index < replacements.Length; index++)
        {
            if (replacements[index].Slot != slot)
            {
                continue;
            }

            if (replacements[index].Kind != AssignmentKind.PassRoute)
            {
                throw new ArgumentException("Hot routes may only replace a pass-route assignment.", nameof(slot));
            }

            replacements[index] = replacements[index] with { Route = route, DepthMeters = depthMeters };
            return this with { Assignments = replacements };
        }

        throw new ArgumentOutOfRangeException(nameof(slot), "The play has no assignment for that slot.");
    }

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Slots);
        ArgumentNullException.ThrowIfNull(Assignments);
        if (string.IsNullOrWhiteSpace(Id) || SchemaVersion != CurrentSchemaVersion || Slots.Count is not (> 0 and <= 11))
        {
            throw new ArgumentException("A play definition needs an id, the current schema version and 1-11 slots.");
        }

        if (!Enum.IsDefined(Kind))
        {
            throw new ArgumentException("The play definition kind must be defined.");
        }

        if (!Enum.IsDefined(Concept))
        {
            throw new ArgumentException("The play definition concept must be defined.");
        }

        if (Concept == PlayConcept.PlayAction && Kind != PlayKind.Pass ||
            Concept == PlayConcept.Bootleg && Kind != PlayKind.Pass ||
            Concept is PlayConcept.RunPassOption or PlayConcept.Toss or PlayConcept.Draw or PlayConcept.ReadOption or
                PlayConcept.SpeedOption && Kind != PlayKind.Run)
        {
            throw new ArgumentException("The play concept must agree with the base pass or run kind.");
        }

        if (Shell.HasValue && !Enum.IsDefined(Shell.Value))
        {
            throw new ArgumentException("The play definition coverage shell must be defined.");
        }

        var seen = new HashSet<int>();
        foreach (PlaySlot slot in Slots)
        {
            ArgumentNullException.ThrowIfNull(slot);
            slot.Validate();
            if (!seen.Add(slot.Slot))
            {
                throw new ArgumentException("Play slots must be unique.");
            }
        }

        var assigned = new HashSet<int>();
        foreach (PlayAssignment assignment in Assignments)
        {
            ArgumentNullException.ThrowIfNull(assignment);
            assignment.Validate();
            if (!seen.Contains(assignment.Slot) || !assigned.Add(assignment.Slot))
            {
                throw new ArgumentException("Every slot needs exactly one assignment and assignments must be unique.");
            }

            if (assignment.TargetSlot > 21)
            {
                throw new ArgumentException("Assignment target slots must stay within the 22-player roster bounds.");
            }
        }

        if (assigned.Count != seen.Count)
        {
            throw new ArgumentException("Every play slot needs an assignment.");
        }

        if (ReadTargetSlot is < -1 or > 21 ||
            (ReadTargetSlot >= 0 && !seen.Contains(ReadTargetSlot)))
        {
            throw new ArgumentException("The read target slot must be -1 or a slot defined by this play.");
        }

        ValidateMotion(seen);

        if (Concept == PlayConcept.RunPassOption)
        {
            PlaySlot? readSlot = Slots.FirstOrDefault(slot => slot.Slot == ReadTargetSlot);
            if (readSlot is not { Eligible: true } ||
                !Assignments.Any(assignment =>
                    assignment.Slot == ReadTargetSlot && assignment.Kind == AssignmentKind.PassRoute))
            {
                throw new ArgumentException(
                    "A run-pass option needs an eligible receiver with a pass route as its read target.");
            }
        }
    }

    /// <summary>
    /// Authored motion moves one eligible receiver to a legal pre-snap alignment. A shift may move the player
    /// anywhere on its side of the line; motion at the snap may only move laterally or backward, because a
    /// player moving forward at the snap is a false start. Both stay inside the bounded motion distance.
    /// </summary>
    private void ValidateMotion(HashSet<int> knownSlots)
    {
        if (Motion is null)
        {
            return;
        }

        if (Motion.Count != 1)
        {
            throw new ArgumentException("A play may author at most one pre-snap motion.");
        }

        PlayMotion motion = Motion[0] ?? throw new ArgumentException("A pre-snap motion cannot be null.");
        motion.Validate();
        if (!knownSlots.Contains(motion.Slot))
        {
            throw new ArgumentException("A pre-snap motion must reference a slot defined by this play.");
        }

        PlaySlot source = Slots.First(slot => slot.Slot == motion.Slot);
        if (!source.Eligible || !PlayMotion.IsMovableRole(source.Role))
        {
            throw new ArgumentException("A pre-snap motion must move an eligible receiver.");
        }

        float distanceSquared = Vector2.DistanceSquared(source.AlignmentMeters, motion.AlignmentMeters);
        if (distanceSquared < PlayMotion.MinimumDisplacementMeters * PlayMotion.MinimumDisplacementMeters ||
            distanceSquared > PlayMotion.MaximumDisplacementMeters * PlayMotion.MaximumDisplacementMeters)
        {
            throw new ArgumentException("A pre-snap motion must move within the bounded motion distance.");
        }

        if (motion.AlignmentMeters.X > 0f)
        {
            throw new ArgumentException("A pre-snap motion cannot finish beyond the line of scrimmage.");
        }

        if (motion.Timing == MotionTiming.AtSnap &&
            motion.AlignmentMeters.X > source.AlignmentMeters.X)
        {
            throw new ArgumentException("A motion at the snap cannot move forward.");
        }
    }
}

/// <summary>Committed per-player assignment and decision trace for the film overlay and diagnostics.</summary>
public readonly record struct PlayerAssignmentSnapshot(
    PlayerId Player, AssignmentKind Kind, int TargetSlot, RouteKind Route,
    DecisionTrace Decision, float DepthMeters)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RouteMove Move { get; init; }

    internal void Validate()
    {
        if (Player.Value <= 0 || !Enum.IsDefined(Kind) || !Enum.IsDefined(Decision) ||
            TargetSlot is < -1 or > 21 || !Enum.IsDefined(Route) ||
            !float.IsFinite(DepthMeters))
        {
            throw new ArgumentException("Assignment projections need defined kinds, traces and bounded values.");
        }
    }
}

/// <summary>The bounded decision vocabulary published for the quarterback and ball carrier.</summary>
public enum DecisionTrace { None, Dropback, Read, Throw, Handoff, Scramble, Carry, CheckDown, Sack }

/// <summary>Structured reason explaining why an AI participant chose its action on a tick.</summary>
public enum DecisionReason
{
    None = 0,
    DropbackTiming,
    ProgressionOpen,
    AnticipationWindow,
    PressureHotRead,
    CheckDownSafe,
    ScrambleLaneOpen,
    PocketClimb,
    PocketSlide,
    CoverageTightHold,
    SackedInPocket,
    RunLaneCommit,
    RunCutback,
    RunFollowLead,
    HandoffMesh,
    PassSetAnchor,
    PassSlideHelp,
    DoubleTeamCombo,
    BlitzPickup,
    RunDriveBlock,
    RunReachSeal,
    RunPullLead,
    SecondLevelClimb,
    CheckReleaseHold,
    CheckReleaseFlat,
    RouteStem,
    RouteBreak,
    ZoneSitWindow,
    BallTrackAdjust,
    YacOpenField,
    ManLeverageTrail,
    ManCutRecover,
    ZoneDropLandmark,
    ZoneCarrySeam,
    ZoneHandoff,
    ZoneMatchThreat,
    BreakOnBall,
    RushLaneTrack,
    RushEdgeContain,
    RushStuntExchange,
    RushShedMove,
    RunGapFit,
    RunForceEdge,
    RunCutbackSpy,
    PursuitIntercept,
    TackleCommit,
    LooseBallRecover,
    PlayActionFake,
    BootlegFake,
    BootKeep,
    RunPassOptionRead
}

/// <summary>Structured per-player AI decision diagnostic published when tracing is enabled.</summary>
public readonly record struct PlayerDecisionDiagnostic(
    PlayerId Player,
    DecisionReason Reason,
    PlayerId? TargetPlayer = null,
    Vector2 AimPointMeters = default,
    float Score = 0f,
    float PressureMeters = 0f,
    float SeparationMeters = 0f)
{
    internal void Validate()
    {
        if (Player.Value <= 0 || !Enum.IsDefined(Reason) || TargetPlayer is { Value: <= 0 } ||
            !float.IsFinite(AimPointMeters.X) || !float.IsFinite(AimPointMeters.Y) ||
            !float.IsFinite(Score) || !float.IsFinite(PressureMeters) || !float.IsFinite(SeparationMeters))
        {
            throw new ArgumentException("Decision diagnostics must use valid identities, reasons and finite metrics.");
        }
    }
}

/// <summary>Cognitive and behavioral traits driving reaction latency, vision, discipline and risk assessment.</summary>
public sealed record PlayerIntelligenceProfile(
    float Awareness = 0.75f,
    float ReactionSpeed = 0.75f,
    float RiskTolerance = 0.50f,
    float Vision = 0.75f,
    float TechniqueDiscipline = 0.75f)
{
    public static PlayerIntelligenceProfile Reference { get; } = new();

    public void Validate()
    {
        if (!(Awareness is >= 0 and <= 1 && ReactionSpeed is >= 0 and <= 1 &&
              RiskTolerance is >= 0 and <= 1 && Vision is >= 0 and <= 1 &&
              TechniqueDiscipline is >= 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(PlayerIntelligenceProfile), "Invalid intelligence profile.");
        }
    }
}

/// <summary>Optional match-start capability override for one roster slot in 0..21.</summary>
public sealed record SlotAbilityOverride(
    int Slot,
    PlayerPhysicalProperties? Physical = null,
    ContactAttributes? Contact = null,
    CatchAttributes? Catch = null,
    QuarterbackAttributes? Quarterback = null,
    PlayerIntelligenceProfile? Intelligence = null)
{
    public void Validate()
    {
        if (Slot is < 0 or > 21)
        {
            throw new ArgumentOutOfRangeException(nameof(Slot), "Ability override slot must be between 0 and 21.");
        }

        Contact?.Validate();
        Catch?.Validate();
        Quarterback?.Validate();
        Intelligence?.Validate();
    }
}

/// <summary>Committed intelligence projection: one assignment row per participant plus the ball decision.</summary>
public sealed record IntelligenceSnapshot(
    IReadOnlyList<PlayerAssignmentSnapshot> Players, PlayerId BallHandler, DecisionTrace BallDecision)
{
    public IReadOnlyList<PlayerDecisionDiagnostic>? Diagnostics { get; init; }

    /// <summary>
    /// The receivers with a man over them at the line, in the order of the defenders. Null in a play without
    /// <see cref="PlayOptions.SkilledMovement"/> or without anybody pressed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<PressSnapshot>? Press { get; init; }

    /// <summary>What each back kept in to protect has seen, by slot. Null in a play without <see cref="PlayOptions.SkilledMovement"/> or such a back.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<BackReadSnapshot>? BackReads { get; init; }

    internal void Validate(IReadOnlyList<PlayerSnapshot> roster, SimulationTick tick)
    {
        ArgumentNullException.ThrowIfNull(Players);
        int lastPlayer = 0;
        var known = roster.Select(static player => player.PlayerId).ToHashSet();
        foreach (PlayerAssignmentSnapshot assignment in Players)
        {
            assignment.Validate();
            if (assignment.Player.Value <= lastPlayer || !known.Contains(assignment.Player))
            {
                throw new ArgumentException("Assignment projections must be sorted and reference the roster.");
            }

            lastPlayer = assignment.Player.Value;
        }

        if (!Enum.IsDefined(BallDecision))
        {
            throw new ArgumentException("The ball decision must be a defined trace.");
        }

        foreach (BackReadSnapshot read in BackReads ?? [])
        {
            read.Validate();
        }

        if (Press is not null)
        {
            int lastPress = 0;
            foreach (PressSnapshot press in Press)
            {
                press.Validate(tick);
                if (press.Defender.Value <= lastPress || !known.Contains(press.Defender) || !known.Contains(press.Receiver))
                {
                    throw new ArgumentException("Presses must be sorted by defender and reference the roster.");
                }

                lastPress = press.Defender.Value;
            }
        }

        if (Diagnostics is not null)
        {
            int lastDiag = 0;
            foreach (PlayerDecisionDiagnostic diagnostic in Diagnostics)
            {
                diagnostic.Validate();
                if (diagnostic.Player.Value <= lastDiag || !known.Contains(diagnostic.Player))
                {
                    throw new ArgumentException("Decision diagnostics must be sorted and reference the roster.");
                }

                lastDiag = diagnostic.Player.Value;
            }
        }
    }
}

/// <summary>
/// One post-strength, pre-snap defensive alignment override (#23). A play-local defensive player takes a new
/// play-frame alignment before the snap. It changes alignment only: assignments, man targets, zone landmarks and
/// depths stay authored, and the offense is never moved.
/// </summary>
public sealed record DefenderAlignmentOverride(int PlayerId, Vector2 AlignmentMeters)
{
    internal void Validate()
    {
        if (PlayerId is < 1 or > 22 || !float.IsFinite(AlignmentMeters.X) ||
            !float.IsFinite(AlignmentMeters.Y) || MathF.Abs(AlignmentMeters.X) > 60 ||
            MathF.Abs(AlignmentMeters.Y) > 40)
        {
            throw new ArgumentException("A defender alignment override needs a bounded player identity and finite alignment.");
        }
    }
}

/// <summary>Play practice options: one offensive definition against one defensive definition.</summary>
public sealed record PlayOptions(
    PlayDefinition Offense, PlayDefinition Defense, CoverageShell Shell = CoverageShell.Man,
    ulong Seed = 42, bool ScriptedQuarterback = true,
    IReadOnlyList<SlotAbilityOverride>? AbilityOverrides = null,
    bool IncludeDecisionDiagnostics = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float LineOfScrimmageXMeters = 0f,
    [property: JsonIgnore] int AttackSign = 1,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool FullField = false)
{
    // Preserve the seven-argument constructor and JSON defaults for existing practice tapes.
    [JsonConstructor]
    [OverloadResolutionPriority(-1)]
    public PlayOptions(PlayDefinition Offense, PlayDefinition Defense, CoverageShell Shell = CoverageShell.Man, ulong Seed = 42,
        bool ScriptedQuarterback = true, IReadOnlyList<SlotAbilityOverride>? AbilityOverrides = null,
        bool IncludeDecisionDiagnostics = false)
        : this(Offense, Defense, Shell, Seed, ScriptedQuarterback, AbilityOverrides, IncludeDecisionDiagnostics, 0, 1, false)
    {
    }

    public void Deconstruct(out PlayDefinition offense, out PlayDefinition defense, out CoverageShell shell,
        out ulong seed, out bool scriptedQuarterback, out IReadOnlyList<SlotAbilityOverride>? abilityOverrides,
        out bool includeDecisionDiagnostics) =>
        (offense, defense, shell, seed, scriptedQuarterback, abilityOverrides, includeDecisionDiagnostics) =
        (Offense, Defense, Shell, Seed, ScriptedQuarterback, AbilityOverrides, IncludeDecisionDiagnostics);

    [JsonInclude]
    [JsonPropertyName("attackSign")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal int? SerializedAttackSign
    {
        get => AttackSign == 1 ? null : AttackSign;
        init => AttackSign = value ?? 1;
    }

    /// <summary>
    /// Defense's strength call. Auto aligns eligible defenses to the detected offensive strength; Flip mirrors it.
    /// </summary>
    [JsonPropertyName("defensiveStrengthCall")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public DefensiveStrengthCall DefensiveStrengthCall { get; init; }

    /// <summary>
    /// Optional single-defender pre-snap alignment override (#23), applied to the defensive definition after
    /// strength alignment and before the play is built. Null leaves the called alignment unchanged.
    /// </summary>
    [JsonPropertyName("defenderAlignmentOverride")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DefenderAlignmentOverride? DefenderAlignmentOverride { get; init; }

    /// <summary>
    /// Offense's pre-snap protection slide. Additive: omitted at its default <see cref="ProtectionSlide.None"/> so
    /// existing drill options, content digests and play hashes keep their serialized shape.
    /// </summary>
    [JsonPropertyName("protectionSlide")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ProtectionSlide ProtectionSlide { get; init; }

    /// <summary>
    /// Authoritative lateral world Y of the snapped ball (P2-Hash). Additive: omitted at its default center spot so
    /// existing drill options, content digests and play hashes keep their serialized shape. A nonzero spot implies a
    /// full-field scrimmage and must lie between the hash marks.
    /// </summary>
    [JsonPropertyName("ballSpotYMeters")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public float BallSpotYMeters { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ScrimmageFieldFormat FieldFormat { get; init; }

    /// <summary>
    /// Fuller footwork for a played game: coverage defenders backpedal before they turn and run, computer ball carriers
    /// use their moves, a carrier may hurdle, and one move can follow another. Additive: omitted when off, so reference
    /// plays, their digests and their pinned hashes are unchanged.
    /// </summary>
    [JsonPropertyName("skilledMovement")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SkilledMovement { get; init; }

    /// <summary>
    /// The snap a drill asks for. Null, and omitted, lets the play's seed decide; it only matters with
    /// <see cref="SkilledMovement"/>.
    /// </summary>
    [JsonPropertyName("snap")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SnapKind? Snap { get; init; }

    /// <summary>
    /// The press coverage a drill asks for. Null, and omitted, leaves it to the defense and the players; it only matters
    /// with <see cref="SkilledMovement"/>.
    /// </summary>
    [JsonPropertyName("press")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PressLook? Press { get; init; }

    /// <summary>
    /// What decides which corners walk up, when it has to outlast <see cref="Seed"/>: an audible or a defender moved by
    /// hand rolls the play again, and must not move the others. Null, and omitted, is the play's own seed.
    /// </summary>
    [JsonPropertyName("alignmentSeed")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ulong? AlignmentSeed { get; init; }

    [JsonIgnore]
    public bool UsesFullField => FullField || LineOfScrimmageXMeters != 0 || AttackSign != 1 || BallSpotYMeters != 0 ||
        FieldFormat != ScrimmageFieldFormat.Professional;

    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Offense);
        ArgumentNullException.ThrowIfNull(Defense);
        Offense.Validate();
        Defense.Validate();
        if (Defense.Motion is not null)
        {
            throw new ArgumentException("Authored pre-snap motion belongs to the offense only.");
        }

        if (DefenderAlignmentOverride is { } reposition)
        {
            reposition.Validate();
            if (reposition.PlayerId <= Offense.Slots.Count ||
                reposition.PlayerId > Offense.Slots.Count + Defense.Slots.Count)
            {
                throw new ArgumentException("A defender alignment override must reference a listed defensive player.");
            }
        }

        if (!Enum.IsDefined(Shell))
        {
            throw new ArgumentOutOfRangeException(nameof(Shell));
        }

        if (Snap is { } snap && !Enum.IsDefined(snap))
        {
            throw new ArgumentOutOfRangeException(nameof(Snap));
        }

        Press?.Validate();
        if (ProtectionSlide is not (OpenGridiron.Contracts.ProtectionSlide.None or
            OpenGridiron.Contracts.ProtectionSlide.Left or OpenGridiron.Contracts.ProtectionSlide.Right or
            OpenGridiron.Contracts.ProtectionSlide.Center))
        {
            throw new ArgumentOutOfRangeException(nameof(ProtectionSlide));
        }

        if (AttackSign is not (1 or -1) || !float.IsFinite(LineOfScrimmageXMeters) ||
            MathF.Abs(LineOfScrimmageXMeters) >= (float)FieldDimensions.Reference.GoalLineXMeters)
        {
            throw new ArgumentException("Scrimmage requires a legal yard line and attack sign.");
        }

        if (!float.IsFinite(BallSpotYMeters) ||
            MathF.Abs(BallSpotYMeters) > FieldLayout.ForScrimmage(FieldFormat).BallSpotHashYMeters + 0.0001f)
        {
            throw new ArgumentException("The ball must be spotted on or between the hash marks.");
        }

        if (Offense.Slots.Count != Defense.Slots.Count)
        {
            throw new ArgumentException("The M4 baseline play requires matching 11v11 slot counts.");
        }

        if (UsesFullField && Offense.Slots.Count != 11)
        {
            throw new ArgumentException("Full-field scrimmage requires eleven players on each side.");
        }

        // Man coverage targets are authored in the opposing offense's local slot space (0..offense count-1);
        // the runtime maps them onto roster slots when it builds the play.
        foreach (PlayAssignment assignment in Defense.Assignments)
        {
            if (assignment.TargetSlot >= Offense.Slots.Count)
            {
                throw new ArgumentException(
                    "Defensive man-coverage targets must reference an offensive slot in the opposing definition.");
            }
        }

        foreach (PlayAssignment assignment in Offense.Assignments)
        {
            if (assignment.TargetSlot >= Offense.Slots.Count)
            {
                throw new ArgumentException(
                    "Offensive assignments may only reference their own definition's slots.");
            }
        }

        if (AbilityOverrides is not null)
        {
            var seenOverrides = new HashSet<int>();
            foreach (SlotAbilityOverride entry in AbilityOverrides)
            {
                ArgumentNullException.ThrowIfNull(entry);
                entry.Validate();
                if (!seenOverrides.Add(entry.Slot))
                {
                    throw new ArgumentException("Ability override slots must be unique.");
                }
            }
        }
    }
}

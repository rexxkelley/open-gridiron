// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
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
/// One assignment. Route uses the M2 <see cref="RouteKind"/> vocabulary; TargetSlot names the opposing player for
/// man coverage and blocking; ZoneCenter anchors zone drops. Unused fields stay default and are validated by kind.
/// </summary>
public sealed record PlayAssignment(
    int Slot, AssignmentKind Kind, RouteKind Route = RouteKind.Slant,
    int TargetSlot = -1, Vector2 ZoneCenter = default, float DepthMeters = 0)
{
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
/// </summary>
public sealed record PlayDefinition(
    string Id, int SchemaVersion, string Name, bool Shotgun,
    IReadOnlyList<PlaySlot> Slots, IReadOnlyList<PlayAssignment> Assignments,
    PlayKind Kind = PlayKind.Pass)
{
    public const int CurrentSchemaVersion = 1;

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
    }
}

/// <summary>Committed per-player assignment and decision trace for the film overlay and diagnostics.</summary>
public readonly record struct PlayerAssignmentSnapshot(
    PlayerId Player, AssignmentKind Kind, int TargetSlot, RouteKind Route,
    DecisionTrace Decision, float DepthMeters)
{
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

/// <summary>Committed intelligence projection: one assignment row per participant plus the ball decision.</summary>
public sealed record IntelligenceSnapshot(
    IReadOnlyList<PlayerAssignmentSnapshot> Players, PlayerId BallHandler, DecisionTrace BallDecision)
{
    internal void Validate(IReadOnlyList<PlayerSnapshot> roster)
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
    }
}

/// <summary>Play practice options: one offensive definition against one defensive definition.</summary>
public sealed record PlayOptions(
    PlayDefinition Offense, PlayDefinition Defense, CoverageShell Shell = CoverageShell.Man,
    ulong Seed = 42, bool ScriptedQuarterback = true)
{
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Offense);
        ArgumentNullException.ThrowIfNull(Defense);
        Offense.Validate();
        Defense.Validate();
        if (!Enum.IsDefined(Shell))
        {
            throw new ArgumentOutOfRangeException(nameof(Shell));
        }

        if (Offense.Slots.Count != Defense.Slots.Count)
        {
            throw new ArgumentException("The M4 baseline play requires matching 11v11 slot counts.");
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
    }
}

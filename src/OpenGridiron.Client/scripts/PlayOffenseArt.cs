// SPDX-License-Identifier: GPL-3.0-only

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Client;

/// <summary>Readable family of one pre-snap offensive assignment marker.</summary>
internal enum OffenseArtFamily
{
    Primary,
    Secondary,
    Checkdown,
    Run,
    PassProtect,
    RunBlock,
    Other
}

/// <summary>
/// One committed offensive assignment in the play frame. The anchor is the committed pre-snap pose when the
/// snapshot publishes it; the authored point is the definition alignment. The difference feeds the motion trace,
/// so a shifted receiver is drawn from where the play started to where the commit put them.
/// </summary>
internal readonly record struct OffenseArtRow(
    PlayerId Player,
    int Slot,
    PositionRole Role,
    AssignmentKind Kind,
    RouteKind Route,
    OffenseArtFamily Family,
    string Tag,
    string Detail,
    bool Eligible,
    bool Selected,
    bool Branch,
    float MotionMeters,
    Vector3 AnchorMeters,
    Vector3 AuthoredMeters)
{
    internal string LabelText => FormattableString.Invariant($"{Tag} {Detail}");
}

/// <summary>
/// Pure presentation projection of the offense's committed assignments. It reads the validated play definition
/// and the committed player poses, never the defensive assignment projection, and it never writes state. The
/// symbols are original OpenGridiron markers: a diamond for the current target, an open ring for secondary
/// routes, a release fork for checkdowns, a wedge for run blocks, a bracket for pass protection and a dashed
/// trace for pre-snap motion.
/// </summary>
internal static class PlayOffenseArt
{
    private const float MotionThresholdMeters = 0.35f;

    internal static IReadOnlyList<OffenseArtRow> Build(
        PlayOptions options, MatchSnapshot? snapshot, PlayerId? selectedTarget)
    {
        ArgumentNullException.ThrowIfNull(options);
        var positions = new Dictionary<PlayerId, Vector3>(options.Offense.Slots.Count);
        if (snapshot is not null)
        {
            foreach (PlayerSnapshot player in snapshot.Players)
            {
                positions[player.PlayerId] = player.PositionMeters;
            }
        }

        PlayRouteGeometry.Frame frame = PlayRouteGeometry.For(options);
        var rows = new List<OffenseArtRow>(options.Offense.Slots.Count);
        foreach (PlaySlot slot in options.Offense.Slots)
        {
            PlayAssignment? assignment = FindAssignment(options.Offense, slot.Slot);
            if (assignment is null)
            {
                continue;
            }

            var player = new PlayerId(slot.Slot + 1);
            Vector3 authored = frame.ToWorld(new Vector3(slot.AlignmentMeters.X, slot.AlignmentMeters.Y, 0f));
            Vector3 anchor = positions.TryGetValue(player, out Vector3 committed) ? committed : authored;
            (OffenseArtFamily family, string tag, string detail) = Describe(
                options.Offense.Concept, assignment, selectedTarget == player);
            bool checkdown = assignment.Kind == AssignmentKind.CheckRelease;
            rows.Add(new OffenseArtRow(
                player,
                slot.Slot,
                slot.Role,
                assignment.Kind,
                assignment.Route,
                family,
                tag,
                detail,
                ForwardPassEligibility.IsEligibleReceiver(options, player),
                selectedTarget == player,
                checkdown ||
                (IsBreakRoute(assignment.Route) || IsOptionRead(options.Offense, slot.Slot)) &&
                assignment.Kind == AssignmentKind.PassRoute,
                PlanarDistance(anchor, authored),
                anchor,
                authored));
        }

        return rows;
    }

    /// <summary>True when the committed pose has moved far enough from the authored alignment to draw motion.</summary>
    internal static bool IsMotionRow(in OffenseArtRow row) =>
        row.Eligible && row.MotionMeters > MotionThresholdMeters;

    /// <summary>
    /// Compact pre-snap receiver label: the active device binding, the roster identity and the assignment symbol.
    /// The live throw badge keeps only the binding, so it stays readable while the quarterback scans.
    /// </summary>
    internal static string BadgeText(
        PlayOptions options, PlayerId player, string binding, ActorRosterIdentity? identity,
        PlayerId? selectedTarget)
    {
        ArgumentNullException.ThrowIfNull(options);
        PlaySlot? slot = options.Offense.Slots.FirstOrDefault(candidate => candidate.Slot == player.Value - 1);
        PlayAssignment? assignment = slot is null ? null : FindAssignment(options.Offense, slot.Slot);
        if (slot is null || assignment is null)
        {
            return binding;
        }

        (_, string tag, string detail) = Describe(options.Offense.Concept, assignment, selectedTarget == player);
        if (IsOptionRead(options.Offense, slot.Slot))
        {
            tag = "RPO READ";
        }

        string identityText = identity is null
            ? FormattableString.Invariant($"P{player.Value} · {PlayVisuals.RoleLabel(slot.Role)}")
            : identity.FormatOverheadText(isControlled: false, isBallCarrier: false);
        return FormattableString.Invariant($"{binding} · {identityText}\n{tag} {detail}");
    }

    /// <summary>Active receiver binding index for the current device, or -1 when the player is not eligible.</summary>
    internal static int BindingIndex(PlayOptions options, PlayerId player)
    {
        ArgumentNullException.ThrowIfNull(options);
        IReadOnlyList<PlayerId> eligible = ForwardPassEligibility.EligibleReceivers(options);
        for (int index = 0; index < eligible.Count; index++)
        {
            if (eligible[index] == player)
            {
                return index;
            }
        }

        return -1;
    }

    internal static bool IsOptionRead(PlayDefinition offense, int slot) =>
        offense.Concept == PlayConcept.RunPassOption && offense.ReadTargetSlot == slot;

    private static PlayAssignment? FindAssignment(PlayDefinition offense, int slot) =>
        offense.Assignments.FirstOrDefault(candidate => candidate.Slot == slot);

    private static (OffenseArtFamily Family, string Tag, string Detail) Describe(
        PlayConcept concept, PlayAssignment assignment, bool selected) => assignment.Kind switch
        {
            AssignmentKind.PassRoute when selected => (OffenseArtFamily.Primary, "TGT", RouteName(assignment.Route)),
            AssignmentKind.PassRoute => (OffenseArtFamily.Secondary, "SEC", RouteName(assignment.Route)),
            AssignmentKind.CheckRelease => (OffenseArtFamily.Checkdown, "CHK", RouteName(assignment.Route)),
            AssignmentKind.Carry when concept is PlayConcept.PlayAction or PlayConcept.Bootleg =>
                (OffenseArtFamily.Other, "FAKE", "MESH"),
            AssignmentKind.Carry => (OffenseArtFamily.Run, "RUN", "CARRY"),
            AssignmentKind.PassProtect => (OffenseArtFamily.PassProtect, "PRO", "PROTECT"),
            AssignmentKind.RunBlock => (OffenseArtFamily.RunBlock, "BLK", "BLOCK"),
            _ => (OffenseArtFamily.Other, "ASG", assignment.Kind.ToString().ToUpperInvariant())
        };

    private static string RouteName(RouteKind route) => route.ToString().ToUpperInvariant();

    private static bool IsBreakRoute(RouteKind route) => route is
        RouteKind.Curl or RouteKind.Out or RouteKind.Dig or RouteKind.Post or RouteKind.Corner or RouteKind.Drag;

    private static float PlanarDistance(Vector3 from, Vector3 to)
    {
        float x = from.X - to.X;
        float y = from.Y - to.Y;
        return MathF.Sqrt(x * x + y * y);
    }
}

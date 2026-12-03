// SPDX-License-Identifier: GPL-3.0-only

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// One pre-snap protection reference and run-box read. Every value is derived from the public formation roles,
/// the authored alignment and the committed player poses; no defensive assignment, coverage or pressure row is
/// read, so the cue cannot expose hidden defensive responsibilities.
/// </summary>
internal sealed record ProtectionRead(
    string Banner,
    string Front,
    string RunSide,
    PlayerId? Mike,
    PositionRole? MikeRole,
    Vector3 MikePositionMeters,
    float MikeDepthMeters,
    float MikeLateralMeters,
    int BoxTotal,
    int BoxLeft,
    int BoxRight,
    int BoxMiddle,
    int Protectors,
    int RunBlockers,
    int RunBlockersRunSide,
    int RunBlockersBackSide)
{
    internal static ProtectionRead Empty { get; } = new(
        "MIKE —\nBOX 0 · L 0 R 0", "PASS", "NONE", null, null, Vector3.Zero, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

    internal string MikeLabel => Mike is { } mike
        ? FormattableString.Invariant($"P{mike.Value} · {RoleLabel}")
        : "—";

    internal string RoleLabel => MikeRole is { } role ? PlayVisuals.RoleLabel(role) : "?";
}

/// <summary>
/// Pure presentation projection of the offensive protection reference and the defensive box count by run side.
/// The Mike is the most central second-level defender in the box (linebacker first, then safety, then the
/// nearest second-level defender). The box is a public alignment window: within one metre behind and six metres
/// in front of the line, and 8.5 metres either side of the ball. The run side comes from the authored carry
/// landmark. Strength flips and pre-snap shifts are reflected because positions come from the committed snapshot
/// and roles from the defense formation, never from the opponent's assignment projection.
/// </summary>
internal static class PlayProtectionArt
{
    internal const float BoxFrontMeters = 6f;
    internal const float BoxBackMeters = 1f;
    internal const float BoxHalfWidthMeters = 8.5f;
    internal const float CenterBandMeters = 0.6f;
    internal const float RunSideToleranceMeters = 0.75f;

    internal static ProtectionRead Read(
        PlayOptions options, MatchSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(options);
        PlayRouteGeometry.Frame frame = PlayRouteGeometry.For(options);
        int offenseCount = options.Offense.Slots.Count;
        float ballLateral = BallLateral(options, snapshot);

        PlaySlot[] defenseSlots = [.. options.Defense.Slots.OrderBy(static slot => slot.Slot)];
        var positions = new Dictionary<PlayerId, Vector3>(offenseCount + defenseSlots.Length);
        if (snapshot is not null)
        {
            foreach (PlayerSnapshot player in snapshot.Players)
            {
                positions[player.PlayerId] = player.PositionMeters;
            }
        }

        var box = new List<BoxDefender>(defenseSlots.Length);
        for (int index = 0; index < defenseSlots.Length; index++)
        {
            var player = new PlayerId(offenseCount + index + 1);
            Vector3 position = positions.TryGetValue(player, out Vector3 committed)
                ? committed
                : frame.ToWorld(new Vector3(
                    defenseSlots[index].AlignmentMeters.X, defenseSlots[index].AlignmentMeters.Y, 0f));
            float depth = (position.X - options.LineOfScrimmageXMeters) * options.AttackSign;
            float lateral = options.AttackSign * (position.Y - options.BallSpotYMeters);
            float relative = lateral - ballLateral;
            if (depth is < -BoxBackMeters or > BoxFrontMeters || MathF.Abs(relative) > BoxHalfWidthMeters)
            {
                continue;
            }

            box.Add(new BoxDefender(player, defenseSlots[index].Role, depth, relative, position));
        }

        int left = box.Count(static defender => defender.Relative > CenterBandMeters);
        int right = box.Count(static defender => defender.Relative < -CenterBandMeters);
        int middle = box.Count - left - right;
        BoxDefender? mike = SelectMike(box);
        (string runSide, int runBlockers, int runSideBlockers) = RunRead(options, ballLateral, positions);
        int protectors = options.Offense.Assignments.Count(
            static assignment => assignment.Kind == AssignmentKind.PassProtect);
        int runBlockersTotal = runBlockers;
        int backSideBlockers = runBlockersTotal - runSideBlockers;

        string front = options.Offense.Kind == PlayKind.Run ? "RUN" : "PASS";
        int runSideBox = runSide switch
        {
            "LEFT" => left,
            "RIGHT" => right,
            _ => -1
        };
        int backSideBox = runSideBox < 0 ? box.Count : box.Count - runSideBox - middle;
        string first = front == "RUN"
            ? FormattableString.Invariant(
                $"RUN {runSide} · BLK {runBlockersTotal} (RUN {runSideBlockers} / BACK {backSideBlockers})")
            : FormattableString.Invariant($"MIKE {MikeText(mike)} · PRO {protectors}");
        string second = front == "RUN" && runSideBox >= 0
            ? FormattableString.Invariant($"BOX {box.Count} · RUN {runSideBox} · BACK {backSideBox}") +
                (middle > 0 ? FormattableString.Invariant($" M {middle}") : string.Empty)
            : FormattableString.Invariant($"BOX {box.Count} · L {left} R {right}") +
                (middle > 0 ? FormattableString.Invariant($" M {middle}") : string.Empty);
        if (front == "PASS")
        {
            second += options.ProtectionSlide switch
            {
                ProtectionSlide.Left => " · SLIDE L",
                ProtectionSlide.Right => " · SLIDE R",
                ProtectionSlide.Center => " · SLIDE C",
                _ => string.Empty
            };
        }

        return new ProtectionRead(
            FormattableString.Invariant($"{first}\n{second}"),
            front,
            runSide,
            mike?.Player,
            mike?.Role,
            mike?.Position ?? Vector3.Zero,
            mike?.Depth ?? 0,
            mike?.Relative ?? 0,
            box.Count,
            left,
            right,
            middle,
            protectors,
            runBlockersTotal,
            runSideBlockers,
            backSideBlockers);
    }

    private static float BallLateral(PlayOptions options, MatchSnapshot? snapshot)
    {
        PlaySlot? center = options.Offense.Slots.FirstOrDefault(static slot => slot.Role == PositionRole.Center);
        if (center is null)
        {
            return 0f;
        }

        if (snapshot is not null)
        {
            var centerId = new PlayerId(center.Slot + 1);
            foreach (PlayerSnapshot player in snapshot.Players)
            {
                if (player.PlayerId == centerId)
                {
                    return options.AttackSign * (player.PositionMeters.Y - options.BallSpotYMeters);
                }
            }
        }

        return center.AlignmentMeters.Y;
    }

    private static BoxDefender? SelectMike(List<BoxDefender> box)
    {
        if (box.Count == 0)
        {
            return null;
        }

        List<BoxDefender> candidates = box
            .Where(static defender => defender.Role == PositionRole.Linebacker).ToList();
        if (candidates.Count == 0)
        {
            candidates = box.Where(static defender => defender.Role == PositionRole.Safety).ToList();
        }

        if (candidates.Count == 0)
        {
            candidates = box.Where(static defender => defender.Depth >= 1.5f).ToList();
        }

        if (candidates.Count == 0)
        {
            candidates = box;
        }

        return candidates
            .OrderBy(static defender => MathF.Abs(defender.Relative))
            .ThenBy(static defender => defender.Depth)
            .ThenBy(static defender => defender.Player.Value)
            .First();
    }

    private static (string RunSide, int RunBlockers, int RunSideBlockers) RunRead(
        PlayOptions options, float ballLateral, Dictionary<PlayerId, Vector3> positions)
    {
        int runBlockers = options.Offense.Assignments.Count(
            static assignment => assignment.Kind == AssignmentKind.RunBlock);
        if (options.Offense.Kind != PlayKind.Run)
        {
            return ("NONE", runBlockers, 0);
        }

        string side = "MIDDLE";
        PlayAssignment? carry = options.Offense.Assignments.FirstOrDefault(
            static assignment => assignment.Kind == AssignmentKind.Carry);
        if (carry is not null)
        {
            PlaySlot? carrier = options.Offense.Slots.FirstOrDefault(slot => slot.Slot == carry.Slot);
            float laneLateral = carry.ZoneCenter == Vector2.Zero
                ? carrier?.AlignmentMeters.Y ?? ballLateral
                : carry.ZoneCenter.Y;
            float relative = laneLateral - ballLateral;
            side = relative > RunSideToleranceMeters ? "LEFT"
                : relative < -RunSideToleranceMeters ? "RIGHT"
                : "MIDDLE";
        }

        int runSideBlockers = 0;
        foreach (PlayAssignment assignment in options.Offense.Assignments)
        {
            if (assignment.Kind != AssignmentKind.RunBlock)
            {
                continue;
            }

            PlaySlot? slot = options.Offense.Slots.FirstOrDefault(candidate => candidate.Slot == assignment.Slot);
            if (slot is null)
            {
                continue;
            }

            float lateral = positions.TryGetValue(new PlayerId(slot.Slot + 1), out Vector3 committed)
                ? options.AttackSign * (committed.Y - options.BallSpotYMeters)
                : slot.AlignmentMeters.Y;
            float relative = lateral - ballLateral;
            bool onRunSide = side switch
            {
                "LEFT" => relative >= 0,
                "RIGHT" => relative <= 0,
                _ => true
            };
            if (onRunSide)
            {
                runSideBlockers++;
            }
        }

        return (side, runBlockers, runSideBlockers);
    }

    private static string MikeText(BoxDefender? mike) => mike is { } defender
        ? FormattableString.Invariant($"P{defender.Player.Value} · {PlayVisuals.RoleLabel(defender.Role)}")
        : "—";

    private readonly record struct BoxDefender(
        PlayerId Player, PositionRole Role, float Depth, float Relative, Vector3 Position);
}

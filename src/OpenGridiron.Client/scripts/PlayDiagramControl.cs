// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using NumericsVector2 = System.Numerics.Vector2;

namespace OpenGridiron.Client;

/// <summary>Semantic kind of procedural diagram stroke rendered on a play card.</summary>
public enum DiagramStrokeKind
{
    PassRoutePrimary,
    PassRouteSecondary,
    CheckRelease,
    RunPath,
    HandoffExchange,
    RunBlock,
    PassProtect,
    Rush,
    Blitz,
    ZoneDropStem,
    ManLink,
    Contain,
    KickTrajectory,
    Motion
}

/// <summary>Player marker plotted from a <see cref="PlaySlot"/> alignment.</summary>
public readonly record struct DiagramPlayerNode(
    int Slot,
    PositionRole Role,
    Vector2 NormalizedPosition,
    bool IsLineman,
    bool IsOffense);

/// <summary>Polyline path (route, run lane, block, rush, blitz, man link, or zone stem).</summary>
public readonly record struct DiagramStroke(
    DiagramStrokeKind Kind,
    Vector2[] Points,
    bool HasArrowhead,
    bool HasBlockCap,
    bool Dashed);

/// <summary>Shaded defensive coverage zone bubble.</summary>
public readonly record struct DiagramZoneBubble(
    Vector2 NormalizedCenter,
    Vector2 NormalizedRadii,
    bool IsDeep,
    bool IsPrevent,
    bool IsMatch);

/// <summary>
/// Pure, deterministic 2D diagram geometry generated directly from committed <see cref="PlayDefinition"/>
/// slots and assignments (or synthetic special-teams formations). Normalized to [0..1] x [0..1] where
/// Y=0 is top (downfield) and Y=1 is bottom (backfield).
/// </summary>
public sealed record PlayDiagramModel(
    bool IsOffense,
    float LineOfScrimmageY,
    IReadOnlyList<DiagramPlayerNode> Players,
    IReadOnlyList<DiagramStroke> Strokes,
    IReadOnlyList<DiagramZoneBubble> Zones)
{
    private const float LateralHalfSpanMeters = 20.5f;
    private const float OffenseMinXMeters = -7.8f;
    private const float OffenseMaxXMeters = 20.2f;
    private const float DefenseMinXMeters = -3.6f;
    private const float DefenseMaxXMeters = 26.5f;

    public static PlayDiagramModel Build(PlayDefinition play, bool isOffense)
    {
        ArgumentNullException.ThrowIfNull(play);
        return isOffense ? BuildOffense(play) : BuildDefense(play);
    }

    public static PlayDiagramModel BuildSpecialTeams(KickKind kind)
    {
        var players = new List<DiagramPlayerNode>();
        var strokes = new List<DiagramStroke>();
        var zones = new List<DiagramZoneBubble>();
        float losY = 0.72f;

        switch (kind)
        {
            case KickKind.FieldGoal:
            case KickKind.ExtraPoint:
                for (int i = -3; i <= 3; i++)
                {
                    players.Add(new DiagramPlayerNode(i + 3, PositionRole.Center, new Vector2(0.5f + i * 0.055f, losY), true, true));
                }

                players.Add(new DiagramPlayerNode(8, PositionRole.Quarterback, new Vector2(0.5f, 0.85f), false, true));
                players.Add(new DiagramPlayerNode(9, PositionRole.RunningBack, new Vector2(0.56f, 0.92f), false, true));
                strokes.Add(new DiagramStroke(DiagramStrokeKind.KickTrajectory,
                    [new Vector2(0.50f, 0.85f), new Vector2(0.50f, 0.45f), new Vector2(0.50f, 0.14f)],
                    HasArrowhead: true, HasBlockCap: false, Dashed: false));
                // Goalpost H crossbar at top
                strokes.Add(new DiagramStroke(DiagramStrokeKind.PassProtect,
                    [new Vector2(0.41f, 0.14f), new Vector2(0.59f, 0.14f)], false, false, false));
                strokes.Add(new DiagramStroke(DiagramStrokeKind.PassProtect,
                    [new Vector2(0.41f, 0.14f), new Vector2(0.41f, 0.05f)], false, false, false));
                strokes.Add(new DiagramStroke(DiagramStrokeKind.PassProtect,
                    [new Vector2(0.59f, 0.14f), new Vector2(0.59f, 0.05f)], false, false, false));
                break;

            case KickKind.Punt:
                for (int i = -2; i <= 2; i++)
                {
                    players.Add(new DiagramPlayerNode(i + 2, PositionRole.Center, new Vector2(0.5f + i * 0.06f, losY), true, true));
                }

                players.Add(new DiagramPlayerNode(6, PositionRole.Receiver, new Vector2(0.16f, losY), false, true));
                players.Add(new DiagramPlayerNode(7, PositionRole.Receiver, new Vector2(0.84f, losY), false, true));
                players.Add(new DiagramPlayerNode(8, PositionRole.RunningBack, new Vector2(0.5f, 0.90f), false, true));
                strokes.Add(new DiagramStroke(DiagramStrokeKind.KickTrajectory,
                    [new Vector2(0.5f, 0.90f), new Vector2(0.42f, 0.45f), new Vector2(0.32f, 0.12f)],
                    HasArrowhead: true, HasBlockCap: false, Dashed: false));
                strokes.Add(new DiagramStroke(DiagramStrokeKind.PassRouteSecondary,
                    [new Vector2(0.16f, losY), new Vector2(0.24f, 0.22f)], true, false, true));
                strokes.Add(new DiagramStroke(DiagramStrokeKind.PassRouteSecondary,
                    [new Vector2(0.84f, losY), new Vector2(0.76f, 0.22f)], true, false, true));
                break;

            case KickKind.OnsideKick:
                for (int i = -3; i <= 3; i++)
                {
                    if (i == 0)
                    {
                        continue;
                    }

                    players.Add(new DiagramPlayerNode(i + 4, PositionRole.Receiver, new Vector2(0.5f + i * 0.09f, losY), false, true));
                }

                players.Add(new DiagramPlayerNode(0, PositionRole.Quarterback, new Vector2(0.5f, 0.86f), false, true));
                strokes.Add(new DiagramStroke(DiagramStrokeKind.RunPath,
                    [new Vector2(0.5f, 0.86f), new Vector2(0.62f, 0.62f), new Vector2(0.72f, 0.46f)],
                    HasArrowhead: true, HasBlockCap: false, Dashed: true));
                zones.Add(new DiagramZoneBubble(new Vector2(0.72f, 0.45f), new Vector2(0.11f, 0.10f), IsDeep: false, IsPrevent: false, IsMatch: false));
                break;

            default: // Kickoff
                for (int i = -4; i <= 4; i++)
                {
                    if (i == 0)
                    {
                        continue;
                    }

                    players.Add(new DiagramPlayerNode(i + 5, PositionRole.Receiver, new Vector2(0.5f + i * 0.085f, losY), false, true));
                }

                players.Add(new DiagramPlayerNode(0, PositionRole.Quarterback, new Vector2(0.5f, 0.88f), false, true));
                strokes.Add(new DiagramStroke(DiagramStrokeKind.KickTrajectory,
                    [new Vector2(0.5f, 0.88f), new Vector2(0.5f, 0.48f), new Vector2(0.5f, 0.16f)],
                    HasArrowhead: true, HasBlockCap: false, Dashed: false));
                zones.Add(new DiagramZoneBubble(new Vector2(0.5f, 0.20f), new Vector2(0.28f, 0.12f), IsDeep: true, IsPrevent: false, IsMatch: false));
                break;
        }

        return new PlayDiagramModel(IsOffense: true, losY, players, strokes, zones);
    }

    public static PlayDiagramModel BuildTryOption(TryOption option)
    {
        if (option == TryOption.ExtraPoint)
        {
            return BuildSpecialTeams(KickKind.ExtraPoint);
        }

        // Two-point conversion schematic: spread red-zone scrimmage look from 2-yard line.
        var players = new List<DiagramPlayerNode>();
        var strokes = new List<DiagramStroke>();
        float losY = 0.68f;
        for (int i = -2; i <= 2; i++)
        {
            players.Add(new DiagramPlayerNode(i + 6, PositionRole.Center, new Vector2(0.5f + i * 0.06f, losY), true, true));
        }

        players.Add(new DiagramPlayerNode(0, PositionRole.Quarterback, new Vector2(0.5f, 0.85f), false, true));
        players.Add(new DiagramPlayerNode(1, PositionRole.RunningBack, new Vector2(0.41f, 0.85f), false, true));
        players.Add(new DiagramPlayerNode(2, PositionRole.Receiver, new Vector2(0.16f, losY), false, true));
        players.Add(new DiagramPlayerNode(3, PositionRole.Receiver, new Vector2(0.84f, losY), false, true));
        strokes.Add(new DiagramStroke(DiagramStrokeKind.PassRoutePrimary,
            [new Vector2(0.16f, losY), new Vector2(0.16f, 0.42f), new Vector2(0.32f, 0.24f)], true, false, false));
        strokes.Add(new DiagramStroke(DiagramStrokeKind.PassRouteSecondary,
            [new Vector2(0.84f, losY), new Vector2(0.84f, 0.24f)], true, false, false));
        strokes.Add(new DiagramStroke(DiagramStrokeKind.RunPath,
            [new Vector2(0.41f, 0.85f), new Vector2(0.55f, 0.66f), new Vector2(0.58f, 0.42f)], true, false, true));
        return new PlayDiagramModel(IsOffense: true, losY, players, strokes, Array.Empty<DiagramZoneBubble>());
    }

    private static PlayDiagramModel BuildOffense(PlayDefinition play)
    {
        var players = new List<DiagramPlayerNode>(play.Slots.Count);
        var strokes = new List<DiagramStroke>();
        var slotMap = new Dictionary<int, PlaySlot>(play.Slots.Count);

        PlayMotion? motion = play.Motion is { Count: > 0 } moves ? moves[0] : null;
        foreach (PlaySlot authored in play.Slots)
        {
            PlaySlot slot = authored;
            if (motion is { } move && move.Slot == authored.Slot)
            {
                slot = authored with { AlignmentMeters = move.AlignmentMeters };
                strokes.Add(new DiagramStroke(DiagramStrokeKind.Motion,
                    [ToOffenseUv(authored.AlignmentMeters), ToOffenseUv(slot.AlignmentMeters)],
                    HasArrowhead: true, HasBlockCap: false, Dashed: true));
            }

            slotMap[slot.Slot] = slot;
            bool isLineman = slot.Role is PositionRole.Center or PositionRole.Guard or PositionRole.Tackle;
            players.Add(new DiagramPlayerNode(
                slot.Slot,
                slot.Role,
                ToOffenseUv(slot.AlignmentMeters),
                isLineman,
                IsOffense: true));
        }

        // Determine primary route slot (deepest or first pass route on eligible slot > 0).
        int primaryRouteSlot = -1;
        float bestDepth = -1f;
        foreach (PlayAssignment assignment in play.Assignments)
        {
            if (assignment.Slot > 0 && assignment.Kind == AssignmentKind.PassRoute && assignment.DepthMeters > bestDepth)
            {
                bestDepth = assignment.DepthMeters;
                primaryRouteSlot = assignment.Slot;
            }
        }

        int? handoffSlot = PlayDrill.HandoffTarget(play)?.Value - 1;
        if (handoffSlot is null && play.Kind == PlayKind.Pass)
        {
            // The man who carries out the fake: a back, or the receiver in motion on a jet.
            handoffSlot = play.Assignments.FirstOrDefault(static a => a is { Slot: > 0, Kind: AssignmentKind.Carry })?.Slot;
        }

        PlayAssignment? activeCarry = play.Assignments.FirstOrDefault(
            a => a.Slot == (handoffSlot ?? 0) && a.Kind == AssignmentKind.Carry);
        float runLeanY = activeCarry is not null && MathF.Abs(activeCarry.ZoneCenter.Y) > 0.2f
            ? MathF.Sign(activeCarry.ZoneCenter.Y) * 0.9f
            : 0f;

        if (handoffSlot is { } carrier && slotMap.TryGetValue(0, out PlaySlot? qbSlot) &&
            slotMap.TryGetValue(carrier, out PlaySlot? carrierSlot))
        {
            strokes.Add(new DiagramStroke(
                DiagramStrokeKind.HandoffExchange,
                [ToOffenseUv(qbSlot.AlignmentMeters), ToOffenseUv(carrierSlot.AlignmentMeters)],
                HasArrowhead: false,
                HasBlockCap: false,
                Dashed: true));
        }

        foreach (PlayAssignment assignment in play.Assignments)
        {
            if (!slotMap.TryGetValue(assignment.Slot, out PlaySlot? slot))
            {
                continue;
            }

            switch (assignment.Kind)
            {
                case AssignmentKind.PassRoute when assignment.Slot > 0:
                    {
                        Vector2[] pts = BuildRoutePoints(slot, assignment);
                        if (pts.Length >= 2)
                        {
                            strokes.Add(new DiagramStroke(
                                assignment.Slot == primaryRouteSlot
                                    ? DiagramStrokeKind.PassRoutePrimary
                                    : DiagramStrokeKind.PassRouteSecondary,
                                pts,
                                HasArrowhead: true,
                                HasBlockCap: false,
                                Dashed: false));
                        }

                        break;
                    }

                case AssignmentKind.CheckRelease when assignment.Slot > 0:
                    {
                        Vector2[] pts = BuildRoutePoints(slot, assignment);
                        if (pts.Length >= 2)
                        {
                            strokes.Add(new DiagramStroke(
                                DiagramStrokeKind.CheckRelease,
                                pts,
                                HasArrowhead: true,
                                HasBlockCap: false,
                                Dashed: true));
                        }

                        break;
                    }

                case AssignmentKind.Carry:
                    {
                        if (handoffSlot.HasValue && assignment.Slot == 0)
                        {
                            break;
                        }

                        if (assignment.DepthMeters < 0f)
                        {
                            // Kneel down marker
                            Vector2 start = ToOffenseUv(slot.AlignmentMeters);
                            Vector2 end = ToOffenseUv(slot.AlignmentMeters + new NumericsVector2(-1.4f, 0f));
                            strokes.Add(new DiagramStroke(DiagramStrokeKind.PassProtect, [start, end], false, true, false));
                            break;
                        }

                        float laneY = assignment.ZoneCenter == NumericsVector2.Zero
                            ? slot.AlignmentMeters.Y
                            : assignment.ZoneCenter.Y;
                        float landmarkX = MathF.Max(slot.AlignmentMeters.X + 1.5f, assignment.ZoneCenter.X);
                        float endX = MathF.Max(assignment.DepthMeters, landmarkX + 2.8f);
                        Vector2 p0 = ToOffenseUv(slot.AlignmentMeters);
                        Vector2 p1 = ToOffenseUv(new NumericsVector2(landmarkX, laneY));
                        Vector2 p2 = ToOffenseUv(new NumericsVector2(MathF.Min(endX, OffenseMaxXMeters - 1.2f), laneY));
                        strokes.Add(new DiagramStroke(
                            DiagramStrokeKind.RunPath,
                            [p0, p1, p2],
                            HasArrowhead: true,
                            HasBlockCap: false,
                            Dashed: false));
                        break;
                    }

                case AssignmentKind.RunBlock:
                    {
                        Vector2 p0 = ToOffenseUv(slot.AlignmentMeters);
                        float blockForward = slot.Role is PositionRole.Receiver or PositionRole.TightEnd ? 2.4f : 1.9f;
                        Vector2 p1 = ToOffenseUv(slot.AlignmentMeters + new NumericsVector2(blockForward, runLeanY));
                        strokes.Add(new DiagramStroke(
                            DiagramStrokeKind.RunBlock,
                            [p0, p1],
                            HasArrowhead: false,
                            HasBlockCap: true,
                            Dashed: false));
                        break;
                    }

                case AssignmentKind.PassProtect:
                    {
                        Vector2 p0 = ToOffenseUv(slot.AlignmentMeters);
                        float dropX = slot.Role is PositionRole.Tackle ? -1.4f : -0.9f;
                        float kickY = slot.AlignmentMeters.Y < -0.5f ? -0.55f : slot.AlignmentMeters.Y > 0.5f ? 0.55f : 0f;
                        Vector2 p1 = ToOffenseUv(slot.AlignmentMeters + new NumericsVector2(dropX, kickY));
                        strokes.Add(new DiagramStroke(
                            DiagramStrokeKind.PassProtect,
                            [p0, p1],
                            HasArrowhead: false,
                            HasBlockCap: true,
                            Dashed: false));
                        break;
                    }
            }
        }

        float losY = ToOffenseUv(NumericsVector2.Zero).Y;
        return new PlayDiagramModel(IsOffense: true, losY, players, strokes, Array.Empty<DiagramZoneBubble>());
    }

    private static PlayDiagramModel BuildDefense(PlayDefinition play)
    {
        var players = new List<DiagramPlayerNode>(play.Slots.Count);
        var strokes = new List<DiagramStroke>();
        var zones = new List<DiagramZoneBubble>();
        var slotMap = new Dictionary<int, PlaySlot>(play.Slots.Count);

        foreach (PlaySlot slot in play.Slots)
        {
            slotMap[slot.Slot] = slot;
            bool isLineman = slot.Role is PositionRole.End or PositionRole.DefensiveTackle;
            players.Add(new DiagramPlayerNode(
                slot.Slot,
                slot.Role,
                ToDefenseUv(slot.AlignmentMeters),
                isLineman,
                IsOffense: false));
        }

        PlayMetadata meta = PlayCallerCatalog.Classify(play, isOffense: false);

        foreach (PlayAssignment assignment in play.Assignments)
        {
            if (!slotMap.TryGetValue(assignment.Slot, out PlaySlot? slot))
            {
                continue;
            }

            switch (assignment.Kind)
            {
                case AssignmentKind.Rush:
                    {
                        bool isBlitzRusher = slot.Role is not (PositionRole.End or PositionRole.DefensiveTackle) ||
                            meta.RusherCount >= 6;
                        float attackX = isBlitzRusher ? -2.4f : -1.5f;
                        float slantY = slot.AlignmentMeters.Y * (isBlitzRusher ? 0.45f : 0.72f);
                        Vector2 p0 = ToDefenseUv(slot.AlignmentMeters);
                        Vector2 p1 = ToDefenseUv(assignment.ZoneCenter == NumericsVector2.Zero
                            ? new NumericsVector2(attackX, slantY)
                            : assignment.ZoneCenter);
                        strokes.Add(new DiagramStroke(
                            isBlitzRusher ? DiagramStrokeKind.Blitz : DiagramStrokeKind.Rush,
                            [p0, p1],
                            HasArrowhead: true,
                            HasBlockCap: false,
                            Dashed: isBlitzRusher));
                        break;
                    }

                case AssignmentKind.ZoneCover:
                    {
                        Vector2 start = ToDefenseUv(slot.AlignmentMeters);
                        NumericsVector2 centerMeters = assignment.ZoneCenter == NumericsVector2.Zero
                            ? new NumericsVector2(MathF.Max(slot.AlignmentMeters.X, assignment.DepthMeters), slot.AlignmentMeters.Y)
                            : assignment.ZoneCenter;
                        Vector2 center = ToDefenseUv(centerMeters);
                        bool isDeep = assignment.DepthMeters >= 15f || centerMeters.X >= 15f;
                        bool isPreventZone = meta.IsPrevent && isDeep;
                        Vector2 radii = isPreventZone
                            ? new Vector2(0.115f, 0.095f)
                            : isDeep
                                ? new Vector2(0.105f, 0.085f)
                                : new Vector2(0.085f, 0.068f);

                        strokes.Add(new DiagramStroke(
                            DiagramStrokeKind.ZoneDropStem,
                            [start, center],
                            HasArrowhead: false,
                            HasBlockCap: false,
                            Dashed: meta.IsMatchCoverage));
                        zones.Add(new DiagramZoneBubble(center, radii, isDeep, isPreventZone, meta.IsMatchCoverage));
                        break;
                    }

                case AssignmentKind.ManCover:
                    {
                        Vector2 start = ToDefenseUv(slot.AlignmentMeters);
                        NumericsVector2 targetMeters = CanonicalOffenseTargetSpot(assignment.TargetSlot, slot.AlignmentMeters.Y);
                        Vector2 end = ToDefenseUv(targetMeters);
                        strokes.Add(new DiagramStroke(
                            DiagramStrokeKind.ManLink,
                            [start, end],
                            HasArrowhead: true,
                            HasBlockCap: false,
                            Dashed: false));
                        break;
                    }

                case AssignmentKind.Contain:
                    {
                        Vector2 start = ToDefenseUv(slot.AlignmentMeters);
                        NumericsVector2 landmark = assignment.ZoneCenter == NumericsVector2.Zero
                            ? new NumericsVector2(MathF.Max(2.5f, slot.AlignmentMeters.X), slot.AlignmentMeters.Y)
                            : assignment.ZoneCenter;
                        Vector2 end = ToDefenseUv(landmark);
                        strokes.Add(new DiagramStroke(
                            DiagramStrokeKind.Contain,
                            [start, end],
                            HasArrowhead: false,
                            HasBlockCap: true,
                            Dashed: false));
                        break;
                    }
            }
        }

        float losY = ToDefenseUv(NumericsVector2.Zero).Y;
        return new PlayDiagramModel(IsOffense: false, losY, players, strokes, zones);
    }

    private static NumericsVector2 CanonicalOffenseTargetSpot(int targetSlot, float fallbackY) => targetSlot switch
    {
        1 => new NumericsVector2(-2.2f, Math.Clamp(fallbackY, -4.5f, 4.5f)),
        2 => new NumericsVector2(0.2f, -16.5f),
        3 => new NumericsVector2(0.2f, 16.5f),
        4 => new NumericsVector2(0.2f, 4.8f),
        5 => new NumericsVector2(0.2f, MathF.Abs(fallbackY) > 4f ? MathF.Sign(fallbackY) * 8.5f : 8.5f),
        _ => new NumericsVector2(0.2f, fallbackY)
    };

    private static Vector2[] BuildRoutePoints(PlaySlot slot, PlayAssignment assignment)
    {
        ReadOnlySpan<NumericsVector2> waypoints = RouteWaypoints(assignment.Route);
        if (waypoints.IsEmpty)
        {
            return [];
        }

        float canonicalDepth = 0f;
        foreach (NumericsVector2 wp in waypoints)
        {
            canonicalDepth = MathF.Max(canonicalDepth, wp.X);
        }

        float depth = assignment.DepthMeters;
        float scaleX = depth > 1.5f && canonicalDepth > 0.5f
            ? Math.Clamp(depth / canonicalDepth, 0.55f, 2.25f)
            : 1f;
        float scaleY = assignment.Route is RouteKind.Post or RouteKind.Corner or RouteKind.Slant or RouteKind.Drag
            ? Math.Clamp(0.65f + 0.35f * scaleX, 0.8f, 1.55f)
            : 1f;
        float lateralSign = slot.AlignmentMeters.Y < 0f ? -1f : 1f;

        var points = new Vector2[waypoints.Length];
        for (int i = 0; i < waypoints.Length; i++)
        {
            float px = slot.AlignmentMeters.X + waypoints[i].X * scaleX;
            float py = slot.AlignmentMeters.Y + waypoints[i].Y * scaleY * lateralSign;
            points[i] = ToOffenseUv(new NumericsVector2(px, py));
        }

        return points;
    }

    private static Vector2 ToOffenseUv(NumericsVector2 playLocalMeters)
    {
        // Looking downfield from behind offense: core +Y is left (u < 0.5), core -Y is right (u > 0.5).
        float u = Math.Clamp(0.5f - (playLocalMeters.Y / (2f * LateralHalfSpanMeters)), 0.05f, 0.95f);
        float t = (playLocalMeters.X - OffenseMinXMeters) / (OffenseMaxXMeters - OffenseMinXMeters);
        float v = Math.Clamp(1f - t, 0.06f, 0.94f);
        return new Vector2(u, v);
    }

    private static Vector2 ToDefenseUv(NumericsVector2 playLocalMeters)
    {
        float u = Math.Clamp(0.5f - (playLocalMeters.Y / (2f * LateralHalfSpanMeters)), 0.05f, 0.95f);
        float t = (playLocalMeters.X - DefenseMinXMeters) / (DefenseMaxXMeters - DefenseMinXMeters);
        float v = Math.Clamp(1f - t, 0.06f, 0.94f);
        return new Vector2(u, v);
    }

    private static NumericsVector2[] RouteWaypoints(RouteKind route) => route switch
    {
        RouteKind.Slant => [new(0f, 0f), new(1.2f, -0.45f), new(3.2f, -1.65f), new(5.2f, -3f)],
        RouteKind.Streak => [new(0f, 0f), new(4.6f, 0f), new(9.1f, 0f), new(13.7f, 0f)],
        RouteKind.Curl => [new(0f, 0f), new(4.6f, 0.15f), new(9.1f, 0.1f), new(7.8f, -0.5f)],
        RouteKind.Out => [new(0f, 0f), new(4.6f, 0.15f), new(4.6f, 2.1f), new(4.6f, 3.7f)],
        RouteKind.Dig => [new(0f, 0f), new(4.6f, 0.15f), new(9.1f, 0.1f), new(9.1f, -1.9f), new(9.1f, -3.7f)],
        RouteKind.Post => [new(0f, 0f), new(4.6f, 0.1f), new(9.1f, 0f), new(11.7f, -2f), new(14.4f, -4.1f)],
        RouteKind.Corner => [new(0f, 0f), new(4.6f, -0.1f), new(9.1f, 0f), new(11.7f, 2f), new(14.4f, 4.1f)],
        RouteKind.Flat => [new(0f, 0f), new(0.8f, 0.2f), new(0.8f, 1.8f), new(0.8f, 3.4f)],
        RouteKind.Drag => [new(0f, 0f), new(0.9f, -0.2f), new(3.2f, -2f), new(5.8f, -4f), new(8f, -5.4f)],
        _ => []
    };
}

/// <summary>
/// Custom 2D Godot <see cref="Control"/> that renders a <see cref="PlayDiagramModel"/> onto a
/// chalkboard-turf play card with field yard stripes, LOS line, zones, routes, run lanes, blocks,
/// blitzes, and player markers.
/// </summary>
public sealed partial class PlayDiagramControl : Control
{
    private PlayDiagramModel? _model;
    private Color _accentColor = new("#4ebaff");
    private bool _highlighted;
    private bool _largeMode;

    public PlayDiagramControl()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        ClipContents = true;
    }

    public PlayDiagramModel? Model => _model;

    public void SetModel(PlayDiagramModel? model, Color accentColor, bool largeMode = false)
    {
        _model = model;
        _accentColor = accentColor;
        _largeMode = largeMode;
        QueueRedraw();
    }

    public void SetHighlighted(bool highlighted)
    {
        if (_highlighted == highlighted)
        {
            return;
        }

        _highlighted = highlighted;
        QueueRedraw();
    }

    public override void _Draw()
    {
        Vector2 size = Size;
        if (size.X < 4f || size.Y < 4f)
        {
            return;
        }

        // Broadcast chalkboard: near-black slate with faint bands, hash ticks and yard lines.
        DrawRect(new Rect2(Vector2.Zero, size), new Color("#080c12"), filled: true);
        const int bands = 5;
        float bandH = size.Y / bands;
        for (int i = 0; i < bands; i += 2)
        {
            DrawRect(new Rect2(0f, i * bandH, size.X, bandH), new Color("#0c1119"), filled: true);
        }

        var yardColor = new Color("#ffffff14");
        for (int i = 1; i < bands; i++)
        {
            float y = i * bandH;
            DrawLine(new Vector2(4f, y), new Vector2(size.X - 4f, y), yardColor, 1f);
            DrawLine(new Vector2(size.X * 0.36f, y - 2f), new Vector2(size.X * 0.36f, y + 2f), yardColor, 1f);
            DrawLine(new Vector2(size.X * 0.64f, y - 2f), new Vector2(size.X * 0.64f, y + 2f), yardColor, 1f);
        }

        if (_model is null)
        {
            return;
        }

        // Line of scrimmage.
        float losY = _model.LineOfScrimmageY * size.Y;
        DrawLine(new Vector2(4f, losY), new Vector2(size.X - 4f, losY), new Color("#ffffff66"), _largeMode ? 1.6f : 1.2f);

        // 1. Defensive coverage zone ovals (drawn beneath stems & players).
        foreach (DiagramZoneBubble zone in _model.Zones)
        {
            Vector2 center = ToPixels(zone.NormalizedCenter, size);
            float rx = MathF.Max(8f, zone.NormalizedRadii.X * size.X);
            float ry = MathF.Max(6f, zone.NormalizedRadii.Y * size.Y);
            Color fill = zone.IsPrevent
                ? new Color("#3b82f648")
                : zone.IsMatch
                    ? (zone.IsDeep ? new Color("#8b5cf648") : new Color("#38bdf844"))
                    : zone.IsDeep
                        ? new Color("#2563eb4d")
                        : new Color("#2dd4bf42");
            Color outline = zone.IsPrevent
                ? new Color("#60a5facc")
                : zone.IsMatch
                    ? (zone.IsDeep ? new Color("#c084fccc") : new Color("#7dd3fccc"))
                    : zone.IsDeep
                        ? new Color("#60a5facc")
                        : new Color("#5eead4cc");
            DrawEllipse(center, rx, ry, fill, outline, _largeMode ? 1.8f : 1.3f);
        }

        // 2. Assignment strokes (routes, run paths, blocks, blitzes, man links, zone stems).
        foreach (DiagramStroke stroke in _model.Strokes)
        {
            if (stroke.Points.Length < 2)
            {
                continue;
            }

            (Color color, float width) = StrokeStyle(stroke.Kind, _largeMode);
            var scaled = new Vector2[stroke.Points.Length];
            for (int i = 0; i < stroke.Points.Length; i++)
            {
                scaled[i] = ToPixels(stroke.Points[i], size);
            }

            for (int i = 0; i < scaled.Length - 1; i++)
            {
                if (stroke.Dashed)
                {
                    DrawDashedLine(scaled[i], scaled[i + 1], color, width, dash: _largeMode ? 5f : 3.5f);
                }
                else
                {
                    DrawLine(scaled[i], scaled[i + 1], color, width, antialiased: true);
                }
            }

            Vector2 prev = scaled[^2];
            Vector2 tip = scaled[^1];
            Vector2 dir = tip - prev;
            if (dir.LengthSquared() > 0.01f)
            {
                dir = dir.Normalized();
                if (stroke.HasArrowhead)
                {
                    float headLen = _largeMode ? 7.5f : 5.2f;
                    float headHalf = _largeMode ? 4.2f : 3.0f;
                    Vector2 perp = new(-dir.Y, dir.X);
                    Vector2 back = tip - dir * headLen;
                    DrawLine(tip, back + perp * headHalf, color, width, antialiased: true);
                    DrawLine(tip, back - perp * headHalf, color, width, antialiased: true);
                }
                else if (stroke.HasBlockCap)
                {
                    float capHalf = _largeMode ? 4.5f : 3.2f;
                    Vector2 perp = new(-dir.Y, dir.X);
                    DrawLine(tip - perp * capHalf, tip + perp * capHalf, color, width, antialiased: true);
                }
            }
        }

        // 3. Player alignment markers.
        float nodeR = _largeMode ? 4.4f : 3.0f;
        foreach (DiagramPlayerNode node in _model.Players)
        {
            Vector2 pos = ToPixels(node.NormalizedPosition, size);
            if (node.IsOffense)
            {
                Color fill = node.Role == PositionRole.Quarterback
                    ? new Color("#ffd36e")
                    : node.IsLineman
                        ? new Color("#b8d4e6")
                        : new Color("#f3f8fc");
                if (node.IsLineman)
                {
                    var rect = new Rect2(pos - new Vector2(nodeR, nodeR), new Vector2(nodeR * 2f, nodeR * 2f));
                    DrawRect(rect, fill, filled: node.Role == PositionRole.Center);
                    if (node.Role != PositionRole.Center)
                    {
                        DrawRect(rect, fill, filled: false, width: _largeMode ? 1.6f : 1.2f);
                    }
                }
                else
                {
                    DrawCircle(pos, nodeR, fill);
                }
            }
            else
            {
                // Defense uses crisp X / diamond markers to visually distinguish from offense.
                Color markerColor = node.IsLineman ? new Color("#ff9d76") : new Color("#f3f8fc");
                float arm = nodeR * 0.95f;
                DrawLine(pos + new Vector2(-arm, -arm), pos + new Vector2(arm, arm), markerColor, _largeMode ? 1.9f : 1.4f, antialiased: true);
                DrawLine(pos + new Vector2(-arm, arm), pos + new Vector2(arm, -arm), markerColor, _largeMode ? 1.9f : 1.4f, antialiased: true);
            }
        }

        // Hairline frame; a focused card's diagram gets the signal-color underline.
        DrawRect(new Rect2(Vector2.Zero, size), new Color("#ffffff14"), filled: false, width: 1f);
        if (_highlighted)
        {
            DrawRect(new Rect2(0f, size.Y - 3f, size.X, 3f), UiTheme.Accent, filled: true);
        }
    }

    private void DrawEllipse(Vector2 center, float rx, float ry, Color fill, Color outline, float outlineWidth)
    {
        const int segments = 20;
        var pts = new Vector2[segments];
        for (int i = 0; i < segments; i++)
        {
            float angle = (MathF.Tau * i) / segments;
            pts[i] = center + new Vector2(MathF.Cos(angle) * rx, MathF.Sin(angle) * ry);
        }

        DrawColoredPolygon(pts, fill);
        var closed = new Vector2[segments + 1];
        Array.Copy(pts, closed, segments);
        closed[segments] = pts[0];
        DrawPolyline(closed, outline, outlineWidth, antialiased: true);
    }

    private static (Color Color, float Width) StrokeStyle(DiagramStrokeKind kind, bool large) => kind switch
    {
        DiagramStrokeKind.PassRoutePrimary => (new Color("#ff6b57"), large ? 2.6f : 2.0f),
        DiagramStrokeKind.PassRouteSecondary => (new Color("#ffd36e"), large ? 2.1f : 1.6f),
        DiagramStrokeKind.CheckRelease => (new Color("#66d9ff"), large ? 1.8f : 1.4f),
        DiagramStrokeKind.RunPath => (new Color("#ff922b"), large ? 2.8f : 2.2f),
        DiagramStrokeKind.HandoffExchange => (new Color("#ffd36ecc"), large ? 1.6f : 1.3f),
        DiagramStrokeKind.Motion => (new Color("#6de3ec"), large ? 1.6f : 1.3f),
        DiagramStrokeKind.RunBlock => (new Color("#8ce99a"), large ? 1.6f : 1.2f),
        DiagramStrokeKind.PassProtect => (new Color("#7a9cb3"), large ? 1.5f : 1.1f),
        DiagramStrokeKind.Rush => (new Color("#e4bb78bb"), large ? 1.7f : 1.3f),
        DiagramStrokeKind.Blitz => (new Color("#e4bb78"), large ? 1.9f : 1.5f),
        DiagramStrokeKind.ZoneDropStem => (new Color("#74c0fc"), large ? 1.7f : 1.3f),
        DiagramStrokeKind.ManLink => (new Color("#f472b6"), large ? 2.1f : 1.6f),
        DiagramStrokeKind.Contain => (new Color("#fbbf24"), large ? 2.0f : 1.5f),
        DiagramStrokeKind.KickTrajectory => (new Color("#4ee476"), large ? 2.5f : 2.0f),
        _ => (new Color("#dce9f2"), large ? 1.8f : 1.4f)
    };

    private static Vector2 ToPixels(Vector2 normalized, Vector2 size) =>
        new(normalized.X * size.X, normalized.Y * size.Y);
}

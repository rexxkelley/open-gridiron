// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Passing;
using NumericsVector2 = System.Numerics.Vector2;
using NumericsVector3 = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Presentation-only conversion from authored play-local coordinates to world space. The frame mirrors
/// <c>ScrimmageFrame.ToWorld</c> in the authority so previews land on the same yard line and lateral
/// mirror as the committed play; no method reads or writes simulation state.
/// </summary>
internal static class PlayRouteGeometry
{
    /// <summary>The same translation and half-turn the authority applies to play-local points.</summary>
    internal readonly record struct Frame(float LineOfScrimmageXMeters, int AttackSign, float BallSpotYMeters = 0f)
    {
        internal NumericsVector3 ToWorld(NumericsVector3 playLocal) => new(
            LineOfScrimmageXMeters + AttackSign * playLocal.X, BallSpotYMeters + AttackSign * playLocal.Y, playLocal.Z);

        internal NumericsVector3 Offset(NumericsVector3 playLocalOffset) => new(
            AttackSign * playLocalOffset.X, AttackSign * playLocalOffset.Y, playLocalOffset.Z);
    }

    internal static Frame For(PlayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new Frame(options.LineOfScrimmageXMeters, options.AttackSign, options.BallSpotYMeters);
    }

    /// <summary>World point of one authored play-local offset (ground elevation preserved).</summary>
    internal static Vector3 WorldPoint(Frame frame, NumericsVector3 playLocal) =>
        PracticeField.Point(frame.ToWorld(playLocal));

    /// <summary>
    /// Pre-snap anchor for a slot: the committed world pose when the snapshot publishes it, otherwise the
    /// authored alignment transformed through the scrimmage frame. The first route point always sits here.
    /// </summary>
    internal static Vector3 Anchor(PlayOptions options, PlaySlot slot, MatchSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(slot);
        if (snapshot is not null)
        {
            var playerId = new PlayerId(slot.Slot + 1);
            for (int index = 0; index < snapshot.Players.Count; index++)
            {
                if (snapshot.Players[index].PlayerId == playerId)
                {
                    return PracticeField.Point(snapshot.Players[index].PositionMeters);
                }
            }
        }

        return WorldPoint(For(options), new NumericsVector3(slot.AlignmentMeters.X, slot.AlignmentMeters.Y, 0));
    }

    /// <summary>
    /// World-space route art preserves authored breaks and extends running routes to the field boundary.
    /// Curl routes retain their authored stopping point.
    /// </summary>
    internal static Vector3[] RouteWorldPoints(PlayOptions options, PlaySlot slot, PlayAssignment assignment,
        MatchSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        ReadOnlySpan<NumericsVector2> waypoints = Waypoints(assignment.Route);
        if (waypoints.IsEmpty)
        {
            return [];
        }

        float canonicalDepth = 0;
        foreach (NumericsVector2 waypoint in waypoints)
        {
            canonicalDepth = Mathf.Max(canonicalDepth, waypoint.X);
        }

        // Mirrors ReceiverRoutes.ScaledWaypoints. The simulation's helper is internal to its assembly.
        float depth = assignment.DepthMeters;
        float scaleX = depth > 1.5f && canonicalDepth > 0.5f
            ? Mathf.Clamp(depth / canonicalDepth, 0.55f, 2.25f)
            : 1f;
        float scaleY = assignment.Route is RouteKind.Post or RouteKind.Corner or RouteKind.Slant or RouteKind.Drag
            ? Mathf.Clamp(0.65f + 0.35f * scaleX, 0.8f, 1.55f)
            : 1f;
        Frame frame = For(options);
        Vector3 anchor = Anchor(options, slot, snapshot);
        float lateralSign = -anchor.Z * frame.AttackSign < 0f ? -1f : 1f;
        var path = new Vector3[waypoints.Length];
        for (int index = 0; index < waypoints.Length; index++)
        {
            var localOffset = new NumericsVector3(
                waypoints[index].X * scaleX,
                waypoints[index].Y * scaleY * lateralSign,
                0);
            path[index] = anchor + PracticeField.Point(frame.Offset(localOffset));
        }

        return options.UsesFullField ? CompleteFieldRoute(path, assignment.Route) : path;
    }

    private static Vector3[] CompleteFieldRoute(Vector3[] path, RouteKind route)
    {
        for (int index = 1; index < path.Length; index++)
        {
            Vector3 start = path[index - 1];
            Vector3 segment = path[index] - start;
            float boundary = BoundaryDistance(start, segment);
            if (boundary <= 1f)
            {
                path[index] = start + segment * boundary;
                return path[..(index + 1)];
            }
        }

        if (route == RouteKind.Curl)
        {
            return path;
        }

        Vector3 end = path[^1];
        Vector3 direction = path[^1] - path[^2];
        float distance = BoundaryDistance(end, direction);
        return float.IsFinite(distance) && distance > 0f ? [.. path, end + direction * distance] : path;
    }

    private static float BoundaryDistance(Vector3 point, Vector3 direction)
    {
        float endLine = (float)FieldDimensions.Reference.EndLineXMeters;
        float sideline = (float)FieldDimensions.Reference.SidelineYMeters;
        return Mathf.Max(0f, Mathf.Min(AxisBoundary(point.X, direction.X, endLine),
            AxisBoundary(point.Z, direction.Z, sideline)));
    }

    private static float AxisBoundary(float origin, float direction, float limit)
    {
        return Mathf.Abs(direction) < 0.0001f
            ? float.PositiveInfinity
            : (Mathf.Sign(direction) * limit - origin) / direction;
    }

    /// <summary>True when the authored play hands the ball to slot 1 rather than slot 0.</summary>
    internal static bool IsBackHandoff(PlayDefinition offense)
    {
        ArgumentNullException.ThrowIfNull(offense);
        return offense.Kind == PlayKind.Run && FindCarry(offense, 1) is not null;
    }

    /// <summary>
    /// World-space run lane start, landmark, extension, and optional quarterback-to-carrier handoff line.
    /// </summary>
    internal static bool TryRunPreview(PlayOptions options, PlayDefinition offense, MatchSnapshot? snapshot,
        out Vector3 start, out Vector3 landmark, out Vector3 end, out Vector3? handoffStart, out Vector3? handoffEnd)
    {
        ArgumentNullException.ThrowIfNull(offense);
        start = default;
        landmark = default;
        end = default;
        handoffStart = null;
        handoffEnd = null;

        int? handoffSlot = PlayDrill.HandoffTarget(offense)?.Value - 1;
        if (handoffSlot is null && offense.Kind == PlayKind.Pass && FindCarry(offense, 1) is not null)
        {
            handoffSlot = 1;
        }

        PlayAssignment? carry = FindCarry(offense, handoffSlot ?? 0);
        if (carry is null || FindSlot(offense, carry.Slot) is not { } carrier)
        {
            return false;
        }

        Frame frame = For(options);
        start = Anchor(options, carrier, snapshot);
        if (handoffSlot.HasValue && FindSlot(offense, 0) is { } quarterback)
        {
            handoffStart = Anchor(options, quarterback, snapshot);
            handoffEnd = start;
        }

        float laneY = carry.ZoneCenter == NumericsVector2.Zero &&
            FindSlot(offense, 0) is { } quarterbackSlot ? quarterbackSlot.AlignmentMeters.Y : carry.ZoneCenter.Y;
        landmark = WorldPoint(frame, new NumericsVector3(carry.ZoneCenter.X, laneY, 0));
        end = WorldPoint(frame, new NumericsVector3(
            Mathf.Max(carry.DepthMeters, carry.ZoneCenter.X + 0.75f), laneY, 0));
        return true;
    }

    internal static PlaySlot? FindSlot(PlayDefinition play, int slot) =>
        play.Slots.FirstOrDefault(candidate => candidate.Slot == slot);

    internal static IReadOnlyList<PlayerId> EligibleReceivers(PlayOptions options, MatchSnapshot? alignment)
    {
        if (!options.UsesFullField || alignment is null)
        {
            return ForwardPassEligibility.EligibleReceivers(options);
        }

        Frame frame = For(options);
        var positions = alignment.Players.ToDictionary(static player => player.PlayerId,
            static player => player.PositionMeters);
        PlayDefinition offense = options.Offense with
        {
            Slots = [.. options.Offense.Slots.Select(slot =>
                positions.TryGetValue(new PlayerId(slot.Slot + 1), out NumericsVector3 position)
                    ? slot with
                    {
                        AlignmentMeters = new NumericsVector2(
                            (position.X - frame.LineOfScrimmageXMeters) * frame.AttackSign,
                            (position.Y - frame.BallSpotYMeters) * frame.AttackSign)
                    }
                    : slot)]
        };
        return ForwardPassEligibility.EligibleReceivers(options with { Offense = offense });
    }

    private static PlayAssignment? FindCarry(PlayDefinition play, int slot) =>
        play.Assignments.FirstOrDefault(candidate => candidate.Slot == slot && candidate.Kind == AssignmentKind.Carry);

    // Canonical offsets mirror ReceiverRoutes.Waypoints. Keep longitudinal and lateral units in meters.
    private static NumericsVector2[] Waypoints(RouteKind route) => route switch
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

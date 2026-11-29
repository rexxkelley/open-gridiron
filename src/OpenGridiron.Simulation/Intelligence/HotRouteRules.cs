// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Passing;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// Bounded pre-snap hot-route legality. A hot route may replace one existing pass-route assignment on an eligible
/// receiver. The authored depth comes from the route family, and the mirrored route must stay inside the sideline.
/// The same rules serve authority validation and the read-only options published to the caller.
/// </summary>
internal static class HotRouteRules
{
    internal const float SidelineMarginMeters = 0.75f;

    private static readonly RouteKind[] BackfieldPreference = [RouteKind.Flat, RouteKind.Drag, RouteKind.Curl, RouteKind.Slant];
    private static readonly RouteKind[] OutsidePreference = [RouteKind.Post, RouteKind.Corner, RouteKind.Out, RouteKind.Curl, RouteKind.Streak];
    private static readonly RouteKind[] SlotPreference = [RouteKind.Slant, RouteKind.Post, RouteKind.Corner, RouteKind.Dig, RouteKind.Curl];

    /// <summary>Validates one requested hot route against the called play's formation and returns its committed depth.</summary>
    internal static bool TryCreate(PlayDefinition offense, int slot, RouteKind route,
        out HotRouteState state, out string reason)
    {
        ArgumentNullException.ThrowIfNull(offense);
        state = default;
        if (slot is < 0 or > 21)
        {
            reason = "Hot-route slot is outside the roster bounds.";
            return false;
        }

        PlaySlot? playSlot = offense.Slots.FirstOrDefault(candidate => candidate.Slot == slot);
        if (playSlot is null || !AlignmentValidator.IsEligibleReceiver(offense, playSlot))
        {
            reason = "Hot routes require an eligible receiver.";
            return false;
        }

        PlayAssignment? assignment = offense.Assignments.FirstOrDefault(candidate => candidate.Slot == slot);
        if (assignment is null || assignment.Kind != AssignmentKind.PassRoute)
        {
            reason = "Hot routes may only change an assigned pass route.";
            return false;
        }

        if (DepthFor(route) is not { } depth)
        {
            reason = "The requested route kind is not a supported hot route.";
            return false;
        }

        Span<Vector2> points = stackalloc Vector2[8];
        int count = ReceiverRoutes.ScaledWaypoints(route, depth, points);
        float sign = playSlot.AlignmentMeters.Y < 0f ? -1f : 1f;
        float sideline = (float)FieldDimensions.Reference.SidelineYMeters - SidelineMarginMeters;
        foreach (Vector2 point in points[..count])
        {
            float lateral = playSlot.AlignmentMeters.Y + sign * point.Y;
            if (!float.IsFinite(lateral) || MathF.Abs(lateral) > sideline)
            {
                reason = "The requested route runs out of the field of play.";
                return false;
            }
        }

        state = new HotRouteState(slot, route, depth);
        reason = string.Empty;
        return true;
    }

    /// <summary>One deterministic preferred hot route per eligible pass-route receiver, ordered by slot.</summary>
    internal static ImmutableArray<HotRouteState> Options(PlayDefinition offense)
    {
        ArgumentNullException.ThrowIfNull(offense);
        var builder = ImmutableArray.CreateBuilder<HotRouteState>();
        foreach (PlaySlot slot in offense.Slots.OrderBy(static candidate => candidate.Slot))
        {
            if (!slot.Eligible ||
                offense.Assignments.FirstOrDefault(candidate => candidate.Slot == slot.Slot) is not
                { Kind: AssignmentKind.PassRoute })
            {
                continue;
            }

            foreach (RouteKind route in Preference(slot))
            {
                if (TryCreate(offense, slot.Slot, route, out HotRouteState state, out _))
                {
                    builder.Add(state);
                    break;
                }
            }
        }

        return builder.ToImmutable();
    }

    private static RouteKind[] Preference(PlaySlot slot) => slot.AlignmentMeters.X <= -2f
        ? BackfieldPreference
        : MathF.Abs(slot.AlignmentMeters.Y) >= 12f ? OutsidePreference : SlotPreference;

    private static float? DepthFor(RouteKind route) => route switch
    {
        RouteKind.Slant => 6f,
        RouteKind.Streak => 20f,
        RouteKind.Curl => 9f,
        RouteKind.Out => 10f,
        RouteKind.Dig => 14f,
        RouteKind.Post => 18f,
        RouteKind.Corner => 18f,
        RouteKind.Flat => 2f,
        RouteKind.Drag => 6f,
        _ => null
    };

}

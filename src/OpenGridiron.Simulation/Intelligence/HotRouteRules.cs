// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;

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
        if (playSlot is null || !playSlot.Eligible)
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

        float excursion = LateralExcursion(route, depth);
        float lateral = playSlot.AlignmentMeters.Y +
            (playSlot.AlignmentMeters.Y >= 0f ? excursion : -excursion);
        float sideline = (float)FieldDimensions.Reference.SidelineYMeters - SidelineMarginMeters;
        if (!float.IsFinite(lateral) || MathF.Abs(lateral) > sideline)
        {
            reason = "The requested route runs out of the field of play.";
            return false;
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

    private static float LateralExcursion(RouteKind route, float depth)
    {
        float canonicalDepth = route switch
        {
            RouteKind.Slant => 5.2f,
            RouteKind.Streak => 13.7f,
            RouteKind.Curl => 9.1f,
            RouteKind.Out => 4.6f,
            RouteKind.Dig => 9.1f,
            RouteKind.Post => 14.4f,
            RouteKind.Corner => 14.4f,
            RouteKind.Flat => 0.8f,
            RouteKind.Drag => 8.0f,
            _ => 0f
        };
        float canonicalLateral = route switch
        {
            RouteKind.Slant => 3f,
            RouteKind.Curl => 0.5f,
            RouteKind.Out => 3.7f,
            RouteKind.Dig => 3.7f,
            RouteKind.Post => 4.1f,
            RouteKind.Corner => 4.1f,
            RouteKind.Flat => 3.4f,
            RouteKind.Drag => 5.4f,
            _ => 0f
        };
        float scaleX = depth > 1.5f && canonicalDepth > 0.5f
            ? Math.Clamp(depth / canonicalDepth, 0.55f, 2.25f)
            : 1f;
        float scaleY = route is RouteKind.Post or RouteKind.Corner or RouteKind.Slant or RouteKind.Drag
            ? Math.Clamp(0.65f + 0.35f * scaleX, 0.8f, 1.55f)
            : 1f;
        return canonicalLateral * scaleY;
    }
}

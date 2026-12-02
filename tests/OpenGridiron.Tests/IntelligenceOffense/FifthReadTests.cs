// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceOffense;

/// <summary>
/// D-044 fix 1: a five-route progression must be able to reach its fifth primary read. Before the fix the
/// unlocked-read count was capped at 4, so the deepest route of a 5-wide concept was never evaluated.
/// </summary>
public sealed class FifthReadTests
{
    // Progression order at an even seed is shallow-to-deep: slots 2, 3, 4, 10, then slot 1 (read #5).
    private static readonly (int Slot, float Y, float Depth)[] Routes =
        [(2, 12f, 6f), (3, -12f, 8f), (4, 6f, 10f), (10, -6f, 12f), (1, -18f, 14f)];

    [Fact]
    public void QuarterbackThrowsToTheOnlyOpenReceiverWhenHeIsTheFifthRead()
    {
        PlayDefinition offense = FiveWide();
        PlayOptions options = OffensePolicyScenario.Options(offense);
        RoleAbilityProfiles.ResolvedRoster resolved = RoleAbilityProfiles.Resolve(options);

        var offensePositions = new Dictionary<int, Vector3>();
        var defensePositions = new Dictionary<int, Vector3>();
        for (int index = 0; index < Routes.Length; index++)
        {
            (int slot, float y, float depth) = Routes[index];
            offensePositions[slot] = new Vector3(depth, y, 0f);
            if (index < 4)
            {
                // Blanket the first four reads; the fifth (slot 1) is left alone.
                defensePositions[11 + index] = new Vector3(depth + 0.3f, y, 0f);
            }
        }

        // The rest of the defense sits harmlessly far from the pocket and from slot 1.
        for (int slot = 15; slot < 22; slot++)
        {
            defensePositions[slot] = new Vector3(2f, 20f + slot - 15, 0f);
        }

        MatchSnapshot previous = OffensePolicyScenario.Snapshot(offensePositions, defensePositions, tick: 200);
        int[] cursors = new int[22];
        foreach ((int slot, _, _) in Routes)
        {
            cursors[slot] = 99; // Routes are complete; receivers sit at their break points.
        }

        OffenseCoordination.PlanQuarterbackPlay(
            offense, previous, 200, seed: 2, PlayerIntelligenceProfile.Reference, resolved.Physicals, cursors,
            scrambleCommitted: false, out DecisionTrace decision, out PlayerDecisionDiagnostic diagnostic, out _,
            catches: resolved.Catches);

        Assert.True(decision == DecisionTrace.Throw, $"decision {decision}, reason {diagnostic.Reason}, target {diagnostic.TargetPlayer}");
        Assert.Equal(new PlayerId(2), diagnostic.TargetPlayer);
    }

    private static PlayDefinition FiveWide()
    {
        PlaySlot[] slots =
        [
            new(0, PositionRole.Quarterback, new Vector2(-5f, 0f), false),
            new(1, PositionRole.Receiver, new Vector2(0f, -18f), true),
            new(2, PositionRole.Receiver, new Vector2(0f, 12f), true),
            new(3, PositionRole.Receiver, new Vector2(0f, -12f), true),
            new(4, PositionRole.TightEnd, new Vector2(0f, 6f), true),
            new(5, PositionRole.Center, new Vector2(0f, 0f), false),
            new(6, PositionRole.Guard, new Vector2(0f, 1.5f), false),
            new(7, PositionRole.Guard, new Vector2(0f, -1.5f), false),
            new(8, PositionRole.Tackle, new Vector2(0f, 3f), false),
            new(9, PositionRole.Tackle, new Vector2(0f, -3f), false),
            new(10, PositionRole.Receiver, new Vector2(0f, -6f), true)
        ];
        var assignments = new List<PlayAssignment>
        {
            new(0, AssignmentKind.PassRoute, RouteKind.Slant),
            new(5, AssignmentKind.PassProtect),
            new(6, AssignmentKind.PassProtect),
            new(7, AssignmentKind.PassProtect),
            new(8, AssignmentKind.PassProtect),
            new(9, AssignmentKind.PassProtect)
        };
        foreach ((int slot, _, float depth) in Routes)
        {
            assignments.Add(new PlayAssignment(slot, AssignmentKind.PassRoute, RouteKind.Curl, DepthMeters: depth));
        }

        assignments.Sort(static (a, b) => a.Slot.CompareTo(b.Slot));
        return new PlayDefinition(
            "five-wide-test", PlayDefinition.CurrentSchemaVersion, "Five wide test", true, slots, assignments);
    }
}

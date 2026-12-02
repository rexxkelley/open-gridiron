// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Tests.IntelligenceOffense;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceScenarios;

/// <summary>
/// D-044 fix 7: a designed screen target must be readable in its window. The RB screen's flat is authored to be
/// caught behind the line, so the "has the receiver released past the line" gate must not hide him until the
/// screen has already been rallied to. Mirrors the PlayLab corpus cases (full field, LOS 0, attacking -X).
/// </summary>
public sealed class ScreenTargetTests
{
    [Theory]
    [InlineData(42UL)]
    [InlineData(73UL)]
    [InlineData(199UL)]
    public void RunningBackScreenThrowsToTheRunningBack(ulong seed)
    {
        var options = new PlayOptions(
            PlayScenario.LoadOffense("shotgun-rb-screen"), PlayScenario.LoadDefense("cover1-blitz"),
            Seed: seed, LineOfScrimmageXMeters: 0f, AttackSign: -1, FullField: true);

        PlayRep rep = PlayScenario.Run(options);

        Assert.Equal(1, rep.TargetSlot);
    }

    [Theory]
    [InlineData(2UL)]
    [InlineData(3UL)]
    public void BackfieldCheckdownPassRouteIsNotPromotedToPrimaryReadOnNonScreenPlay(ulong seed)
    {
        // D-058(g): a custom pass play that authors a backfield flat as a PassRoute (DesignedCatchX <= 0) without
        // a screen structure (no eligible RunBlock screen convoy) must NOT promote the RB checkdown to Read #1
        // ahead of downfield primary routes.
        PlayDefinition verticals = PlayScenario.LoadOffense("shotgun-verticals");
        PlayDefinition withBackfieldFlat = verticals with
        {
            Assignments =
            [
                .. verticals.Assignments.Select(static assignment => assignment.Slot == 1
                    ? assignment with { Kind = AssignmentKind.PassRoute, Route = RouteKind.Flat, DepthMeters = 2.2f }
                    : assignment)
            ]
        };

        RoleAbilityProfiles.ResolvedRoster resolved = RoleAbilityProfiles.Resolve(
            new PlayOptions(withBackfieldFlat, PlayScenario.LoadDefense("cover3"), Seed: seed, FullField: true));
        // Place the RB wide open behind the line at his flat catch point AND place primary downfield receiver
        // (slot 2 / PlayerId 3) wide open downfield; keep defenders far away so only progression order decides
        // Read #1 at the first read tick.
        var offensePositions = new Dictionary<int, Vector3>
        {
            [0] = new(-6.5f, 0f, 0f),
            [1] = new(-3.8f, 6.5f, 0f),
            [2] = new(14f, -15f, 0f),
            [3] = new(14f, 15f, 0f),
            [4] = new(12f, 5f, 0f),
            [5] = new(12f, -6f, 0f),
        };
        var defensePositions = new Dictionary<int, Vector3>
        {
            // Keep a normal two-high safety shell so ReadSafeties does not unlock every read at once.
            [11] = new(18f, -8f, 0f),
            [12] = new(18f, 8f, 0f)
        };
        for (int slot = 13; slot < 22; slot++)
        {
            defensePositions[slot] = new Vector3(24f, -20f + (slot - 13) * 5f, 0f);
        }

        // At tick 96 (the first read tick for a shallow-route timing concept), only Read #1 is unlocked.
        MatchSnapshot previous = OffensePolicyScenario.Snapshot(offensePositions, defensePositions, tick: 96);
        int[] cursors = new int[22];
        Array.Fill(cursors, 99);
        OffenseCoordination.PlanQuarterbackPlay(
            withBackfieldFlat, previous, tick: 96, seed: seed, PlayerIntelligenceProfile.Reference,
            resolved.Physicals, cursors, scrambleCommitted: false,
            out DecisionTrace decision, out PlayerDecisionDiagnostic diagnostic, out _,
            fullField: true, catches: resolved.Catches);

        Assert.Equal(DecisionTrace.Throw, decision);
        Assert.NotNull(diagnostic.TargetPlayer);
        Assert.NotEqual(new PlayerId(2), diagnostic.TargetPlayer);
    }
}

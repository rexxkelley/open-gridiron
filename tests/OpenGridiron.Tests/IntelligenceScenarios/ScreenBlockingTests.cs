// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Tests.IntelligenceOffense;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceScenarios;

/// <summary>
/// P2-Screen-RPO verification: designed screen OL release/pickup and lead-blocking convoy stay confined to
/// designed screens, stage within pro ineligible-downfield tolerance before ball release, and transition into
/// credible lead blocking after release without altering unrelated non-screen plays.
/// </summary>
public sealed class ScreenBlockingTests
{
    private const float YardMeters = (float)FootballUnits.MetersPerYard;

    [Theory]
    [InlineData("cover1-blitz", 42UL, 1, false)]
    [InlineData("cover1-blitz", 73UL, -1, false)]
    [InlineData("base-43-cover2", 20UL, 1, false)]
    [InlineData("cover2", 42UL, 1, true)]
    [InlineData("cover3", 42UL, -1, true)]
    public void DesignedScreenStagesLinemenLegallyUnderProThenLeadsConvoyAfterRelease(
        string defenseId, ulong seed, int attackSign, bool flipped)
    {
        PlayDefinition screen = PlayScenario.LoadOffense("shotgun-rb-screen");
        if (flipped)
        {
            screen = PlayFlip.Apply(screen);
        }

        Assert.True(OffenseCoordination.TryGetDesignedScreenTarget(screen, out int targetSlot, out float screenSide));
        Assert.Equal(1, targetSlot);
        Assert.Equal(flipped ? -1f : 1f, screenSide);

        var options = new PlayOptions(
            screen,
            PlayScenario.LoadDefense(defenseId),
            Seed: seed,
            IncludeDecisionDiagnostics: true,
            LineOfScrimmageXMeters: 0f,
            AttackSign: attackSign,
            FullField: true);

        PlayRep rep = PlayScenario.Run(options);
        Assert.True(rep.Ended, PlayScenario.Describe(rep));
        Assert.Equal(1, rep.TargetSlot);

        // Pro 2025 enforces 1-yard ineligible downfield on ANY legal forward pass (including behind-LOS screens).
        // Staging within tolerance before release must keep the screen 100% legal under Pro 2025!
        MatchSnapshot[] history = [.. rep.Ticks.Select(static t => t.Snapshot)];
        DownDistanceState down = new(1, 10f, 50f, 60f, false, attackSign, false, false);
        ImmutableArray<PenaltyFlag> proFlags = PenaltyDetector.InspectLivePlay(
            history, rep.Events, screen, down, TeamSide.Home, rules: RulesetCatalog.Pro2025);
        Assert.DoesNotContain(proFlags, static flag => flag.Kind == PenaltyKind.IneligibleReceiverDownfield);

        PlayTick release = Assert.Single(rep.Ticks, static t =>
            t.Events.Any(static e => e.Kind == SimulationEventKind.PassReleased));

        // Verify every interior OL is within 1 yard of LOS at pass release (play-frame advance <= 1 yd).
        foreach (PlaySlot slot in screen.Slots)
        {
            if (!AlignmentValidator.IsLineman(slot.Role))
            {
                continue;
            }

            float advance = release.Snapshot.Players[slot.Slot].PositionMeters.X * attackSign;
            Assert.True(advance <= YardMeters,
                $"Lineman slot {slot.Slot} ({slot.Role}) was {advance:F2} m past LOS at release on {defenseId} seed={seed}.");
        }

        // PlayFlip mirrors coordinates on the same slots, so slots 9 (play-side G), 10 (play-side T) and 6 (C)
        // always form the play-side OL convoy.
        const int centerSlot = 6;
        const int playSideGuardSlot = 9;
        const int playSideTackleSlot = 10;
        int[] convoySlots = [centerSlot, playSideGuardSlot, playSideTackleSlot];

        int postReleaseLeadDiagnostics = rep.Ticks
            .Where(t => t.Tick >= release.Tick)
            .Sum(t => convoySlots.Count(slot =>
                t.Snapshot.Intelligence!.Diagnostics!.Single(d => d.Player.Value == slot + 1).Reason ==
                DecisionReason.RunPullLead));
        Assert.True(postReleaseLeadDiagnostics >= convoySlots.Length * 5,
            $"Expected sustained post-release RunPullLead diagnostics from screen OL convoy, observed {postReleaseLeadDiagnostics}.");

        // Confirm play-side guard and tackle moved laterally toward the screen side past their starting alignment.
        float guardStartY = screen.Slots.Single(s => s.Slot == playSideGuardSlot).AlignmentMeters.Y;
        float guardPeakScreenY = rep.Ticks
            .Max(t => t.Snapshot.Players[playSideGuardSlot].PositionMeters.Y * attackSign * screenSide);
        Assert.True(guardPeakScreenY > MathF.Abs(guardStartY) + 1.5f,
            $"Play-side guard did not release into the screen alley: start={MathF.Abs(guardStartY):F2}, peak={guardPeakScreenY:F2}.");

        float tackleStartY = screen.Slots.Single(s => s.Slot == playSideTackleSlot).AlignmentMeters.Y;
        float tacklePeakScreenY = rep.Ticks
            .Max(t => t.Snapshot.Players[playSideTackleSlot].PositionMeters.Y * attackSign * screenSide);
        Assert.True(tacklePeakScreenY > MathF.Abs(tackleStartY) + 1.5f,
            $"Play-side tackle did not release into the screen alley: start={MathF.Abs(tackleStartY):F2}, peak={tacklePeakScreenY:F2}.");

        // Replay determinism check.
        PlayRep replay = PlayScenario.Run(options);
        Assert.Equal(rep.FinalHash, replay.FinalHash);
        Assert.Equal(rep.Events, replay.Events);
    }

    [Fact]
    public void ScreenLeadPhaseAssignsDistinctAlleyDefendersAndProducesBoundedLeadBlockIntents()
    {
        PlayDefinition screen = PlayScenario.LoadOffense("shotgun-rb-screen");
        Assert.True(OffenseCoordination.TryGetDesignedScreenTarget(screen, out int targetSlot, out float screenSide));
        Assert.Equal(1, targetSlot);
        Assert.Equal(1f, screenSide);

        // Place RB catching the screen at (-3.5, +5.8), convoy OL staged behind LOS on +Y side,
        // and three defenders threatening the +Y screen alley plus a pass rusher behind the QB.
        var offensePositions = new Dictionary<int, Vector3>
        {
            [0] = new(-6.0f, 0f, 0f),
            [1] = new(-3.5f, 5.8f, 0f),
            [4] = new(-0.5f, 6.4f, 0f),  // TE
            [6] = new(-1.0f, 2.4f, 0f),  // C
            [7] = new(-1.5f, -1.6f, 0f), // Backside G
            [8] = new(-2.2f, -3.5f, 0f), // Backside T
            [9] = new(-0.8f, 4.2f, 0f),  // Play-side G
            [10] = new(-0.6f, 5.6f, 0f)  // Play-side T
        };
        var defensePositions = new Dictionary<int, Vector3>
        {
            [11] = new(-4.8f, -1.2f, 0f), // Pass rusher behind play (must NOT pull screen convoy backward!)
            [12] = new(1.2f, 7.2f, 0f),   // Force CB / outside alley defender
            [13] = new(1.8f, 5.1f, 0f),   // OLB in middle of alley
            [14] = new(2.5f, 3.0f, 0f),   // MLB pursuing inside-out
        };
        for (int slot = 15; slot < 22; slot++)
        {
            defensePositions[slot] = new Vector3(16f, -14f + (slot - 15) * 4f, 0f);
        }

        var ball = new BallSnapshot(new FootballId(1), BallPhase.Possessed, new PlayerId(2),
            new Vector3(-3.5f, 5.8f, 1.1f), Vector3.Zero, Quaternion.Identity, Vector3.Zero);
        var passing = new PassingSnapshot(ball, new SimulationTick(55), default);
        MatchSnapshot snapshot = OffensePolicyScenario.Snapshot(offensePositions, defensePositions, tick: 60, passing: passing);

        Span<int> targets = stackalloc int[11];
        Span<bool> doubleHelp = stackalloc bool[11];
        Span<DecisionReason> reasons = stackalloc DecisionReason[11];
        OffensePolicy.AssignBlocks(screen, snapshot, targets, doubleHelp, reasons);

        // TE (4), Play-side T (10), Play-side G (9), Center (6) should pick up the 3 distinct alley defenders
        // (PlayerIds 13, 14, 15) and NEVER chase the rusher behind the QB (PlayerId 12).
        int[] convoySlots = [4, 6, 9, 10];
        var assignedAlleyTargets = new List<int>();
        foreach (int slot in convoySlots)
        {
            if (targets[slot] > 0)
            {
                assignedAlleyTargets.Add(targets[slot]);
            }
        }
        Assert.Equal(3, assignedAlleyTargets.Count);
        Assert.Equal(3, assignedAlleyTargets.Distinct().Count());
        Assert.DoesNotContain(12, assignedAlleyTargets);
        Assert.All(assignedAlleyTargets, id => Assert.InRange(id, 13, 15));

        foreach (int slot in convoySlots)
        {
            PlaySlot slotDef = screen.Slots.Single(s => s.Slot == slot);
            PlayAssignment assignment = screen.Assignments.Single(a => a.Slot == slot);
            PlayIntent intent = OffensePolicy.PlanForPlay(
                screen, assignment, slotDef, snapshot, slot, tick: 60, targets[slot], doubleHelp[slot],
                ProtectionSlide.None, out PlayerDecisionDiagnostic diagnostic);
            OffensePolicyScenario.AssertBounded(intent);
            Assert.Equal(DecisionReason.RunPullLead, diagnostic.Reason);
            Assert.True(intent.Move.Longitudinal > 0f, $"Convoy slot {slot} should drive upfield ahead of screen carrier.");
        }
    }

    [Fact]
    public void ScreenIdentificationExcludesNonScreenPassRunAndRpoPlays()
    {
        foreach (string id in new[]
        {
            "shotgun-slants",
            "shotgun-verticals",
            "shotgun-inside-zone",
            "shotgun-bubble-rpo",
            "shotgun-doubles-rpo-slant",
            "pistol-rpo-glance",
            "singleback-play-action",
            "empty-choice"
        })
        {
            PlayDefinition play = PlayScenario.LoadOffense(id);
            Assert.False(OffenseCoordination.IsDesignedScreenPlay(play), $"{id} must not be classified as a designed screen.");
            Assert.False(OffenseCoordination.TryGetDesignedScreenTarget(play, out _, out _));
        }

        // Custom backfield checkdown flat without a skill RunBlock convoy is also excluded (D-058g).
        PlayDefinition verticals = PlayScenario.LoadOffense("shotgun-verticals");
        PlayDefinition checkdownOnly = verticals with
        {
            Assignments =
            [
                .. verticals.Assignments.Select(static a => a.Slot == 1
                    ? a with { Kind = AssignmentKind.PassRoute, Route = RouteKind.Flat, DepthMeters = 2.2f }
                    : a)
            ]
        };
        Assert.False(OffenseCoordination.IsDesignedScreenPlay(checkdownOnly));
    }
}

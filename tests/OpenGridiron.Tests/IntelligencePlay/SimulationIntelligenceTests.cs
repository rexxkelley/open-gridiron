// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlay;

/// <summary>
/// Focused M5 intelligence, physics, role-profile, diagnostic-hash-invariance, handoff, sack, and coverage
/// discipline verification tests.
/// </summary>
public sealed class SimulationIntelligenceTests
{
    private static readonly string PlaysRoot = FindPlaysRoot();

    [Fact]
    public void RoleAbilityProfilesDifferentiatePositionsAndApplyOverridesDeterministically()
    {
        PlayDefinition offense = Load("shotgun-slants", offense: true);
        PlayDefinition defense = Load("cover1", offense: false);

        var baseline = new PlayOptions(offense, defense, CoverageShell.Man, Seed: 77);
        RoleAbilityProfiles.ResolvedRoster resolved = RoleAbilityProfiles.Resolve(baseline);

        // Distinct locomotion & contact profiles for DE (slot 11), DT (slot 12), OL (slot 6), CB (slot 17), TE (slot 4)
        Assert.NotEqual(resolved.Physicals[11], resolved.Physicals[6]);
        Assert.NotEqual(resolved.Physicals[11], resolved.Physicals[12]);
        Assert.NotEqual(resolved.Physicals[17], resolved.Physicals[2]);
        Assert.NotEqual(resolved.Physicals[4], resolved.Physicals[2]);

        Assert.True(resolved.Physicals[11].MaxSprintSpeedMetersPerSecond > resolved.Physicals[6].MaxSprintSpeedMetersPerSecond,
            "Edge rushers should be faster than offensive linemen.");
        Assert.True(resolved.Catches[2].Hands > resolved.Catches[17].Hands,
            "Wide receivers should have higher catching hands than cornerbacks.");
        Assert.True(resolved.Contacts[17].TackleTechnique > resolved.Contacts[2].TackleTechnique,
            "Cornerbacks should tackle better than wide receivers.");

        // Match-start override changes capability and content digest deterministically
        var customQb = new QuarterbackAttributes(Accuracy: 0.97f, MaximumThrowMetersPerSecond: 33f);
        var overridden = baseline with
        {
            AbilityOverrides = [new SlotAbilityOverride(0, Quarterback: customQb)]
        };

        RoleAbilityProfiles.ResolvedRoster resolvedOverride = RoleAbilityProfiles.Resolve(overridden);
        Assert.Equal(0.97f, resolvedOverride.Quarterback.Accuracy);
        Assert.NotEqual(PlayDrill.ContentDigest(baseline), PlayDrill.ContentDigest(overridden));
    }

    [Fact]
    public void DecisionDiagnosticsDoNotAlterSimulationStateHashes()
    {
        PlayDefinition offense = Load("shotgun-levels", offense: true);
        PlayDefinition defense = Load("cover3", offense: false);

        var traceOff = new PlayOptions(offense, defense, CoverageShell.Cover3, Seed: 123, IncludeDecisionDiagnostics: false);
        var traceOn = new PlayOptions(offense, defense, CoverageShell.Cover3, Seed: 123, IncludeDecisionDiagnostics: true);

        Assert.Equal(PlayDrill.ContentDigest(traceOff), PlayDrill.ContentDigest(traceOn));

        using MatchRunner offRunner = PlayDrill.Create(traceOff);
        using MatchRunner onRunner = PlayDrill.Create(traceOn);
        Assert.Equal(offRunner.ComputeStateHash(), onRunner.ComputeStateHash());

        int populatedDiagnosticTicks = 0;
        var seenReasons = new HashSet<DecisionReason>();
        for (int tick = 0; tick < 500; tick++)
        {
            StepResult stepOff = offRunner.AdvanceOneTick();
            StepResult stepOn = onRunner.AdvanceOneTick();

            Assert.Equal(offRunner.ComputeStateHash(), onRunner.ComputeStateHash());
            Assert.Null(stepOff.Snapshot.Intelligence!.Diagnostics);

            IReadOnlyList<PlayerDecisionDiagnostic>? diagnostics = stepOn.Snapshot.Intelligence!.Diagnostics;
            Assert.NotNull(diagnostics);
            Assert.Equal(22, diagnostics.Count);
            populatedDiagnosticTicks++;
            foreach (PlayerDecisionDiagnostic diag in diagnostics)
            {
                if (diag.Reason != DecisionReason.None)
                {
                    seenReasons.Add(diag.Reason);
                }
            }

            if (stepOff.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        Assert.True(populatedDiagnosticTicks > 20);
        Assert.True(seenReasons.Count >= 6, $"Expected rich multi-role DecisionReasons, observed {seenReasons.Count}.");
    }

    [Theory]
    [InlineData("shotgun-inside-zone", "cover2", CoverageShell.Cover2)]
    [InlineData("shotgun-outside-zone", "cover3", CoverageShell.Cover3)]
    public void RunningBackHandoffPlayExecutesCleanExchangeAndTerminates(
        string offenseId, string defenseId, CoverageShell shell)
    {
        var options = new PlayOptions(Load(offenseId, offense: true), Load(defenseId, offense: false), shell,
            Seed: 1005, FullField: true);
        using MatchRunner runner = PlayDrill.Create(options);

        bool handoffCompleted = false;
        bool rbOwnedBall = false;
        bool ended = false;
        for (int tick = 0; tick < 500; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            handoffCompleted |= step.Events.Any(static e =>
                e.Kind == SimulationEventKind.HandoffCompleted && e.PlayerId.Value == 2);
            rbOwnedBall |= step.Snapshot.Passing!.Ball.Owner is { Value: 2 };
            Assert.DoesNotContain(step.Events, static e => e.Kind == SimulationEventKind.PassReleased);
            if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
            {
                ended = true;
                break;
            }
        }

        Assert.True(handoffCompleted, $"{offenseId} never emitted HandoffCompleted for RB (P2).");
        Assert.True(rbOwnedBall, $"{offenseId} never transferred possession to RB (P2).");
        Assert.True(ended, $"{offenseId} did not terminate cleanly; runner at {runner.Snapshot.Players[1].PositionMeters}.");
    }

    [Fact]
    public void CollapsingPocketProducesQuarterbackSackedEventWithContiguousOrdinals()
    {
        PlayDefinition offense = Load("shotgun-verticals", offense: true);
        PlayDefinition defense = Load("cover1", offense: false);

        bool observedSack = false;
        for (ulong seed = 1100; seed < 1125 && !observedSack; seed++)
        {
            using MatchRunner runner = PlayDrill.Create(new PlayOptions(
                offense, defense, CoverageShell.Man, Seed: seed));
            for (int tick = 0; tick < 400; tick++)
            {
                StepResult step = runner.AdvanceOneTick();
                int sackIdx = -1;
                int endIdx = -1;
                for (int i = 0; i < step.Events.Count; i++)
                {
                    Assert.Equal(i, step.Events[i].Ordinal);
                    if (step.Events[i].Kind == SimulationEventKind.QuarterbackSacked)
                    {
                        sackIdx = i;
                    }
                    else if (step.Events[i].Kind == SimulationEventKind.PracticeRepEnded)
                    {
                        endIdx = i;
                    }
                }

                if (sackIdx >= 0)
                {
                    observedSack = true;
                    Assert.True(endIdx > sackIdx, "QuarterbackSacked must precede PracticeRepEnded.");
                    Assert.Equal(DecisionTrace.Sack, step.Snapshot.Intelligence!.BallDecision);
                    Assert.True(step.Snapshot.Players[0].PositionMeters.X < 0f,
                        "Sacked quarterback must be downed behind the line of scrimmage.");
                    break;
                }

                if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
                {
                    break;
                }
            }
        }

        Assert.True(observedSack, "Expected at least one QuarterbackSacked event across 25 default verticals vs cover1 seeds.");
    }

    [Fact]
    public void Cover3OutsideCornerbacksDropIntoDeepThirdsInsteadOfChargingLos()
    {
        PlayDefinition offense = Load("shotgun-slants", offense: true);
        PlayDefinition defense = Load("cover3", offense: false);

        using MatchRunner runner = PlayDrill.Create(new PlayOptions(offense, defense, CoverageShell.Cover3, Seed: 42));
        float minLeftCornerX = float.MaxValue;
        float minRightCornerX = float.MaxValue;
        float maxLeftCornerX = float.MinValue;
        float maxRightCornerX = float.MinValue;

        for (int tick = 1; tick <= 90; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            if (step.Snapshot.Passing!.Ball.Phase != BallPhase.Possessed)
            {
                break;
            }

            // Defense slots 6 and 7 are outside deep-third corners (roster slots 17 and 18)
            float leftX = step.Snapshot.Players[17].PositionMeters.X;
            float rightX = step.Snapshot.Players[18].PositionMeters.X;
            minLeftCornerX = MathF.Min(minLeftCornerX, leftX);
            minRightCornerX = MathF.Min(minRightCornerX, rightX);
            maxLeftCornerX = MathF.Max(maxLeftCornerX, leftX);
            maxRightCornerX = MathF.Max(maxRightCornerX, rightX);
        }

        Assert.True(minLeftCornerX >= 6.5f && minRightCornerX >= 6.5f,
            $"Cover 3 outside corners charged downhill toward LOS: minX=({minLeftCornerX:F2}, {minRightCornerX:F2}).");
        Assert.True(maxLeftCornerX >= 12.0f && maxRightCornerX >= 12.0f,
            $"Cover 3 outside corners failed to gain deep-third depth: maxX=({maxLeftCornerX:F2}, {maxRightCornerX:F2}).");
    }

    [Fact]
    public void BulletPassesAreCatchableOnShortAndIntermediateRoutes()
    {
        PlayDefinition offense = Load("shotgun-slants", offense: true);
        PlayDefinition defense = Load("cover3", offense: false);

        int bulletAttempts = 0;
        int bulletCompletions = 0;
        for (ulong seed = 1000; seed < 1030; seed++)
        {
            using MatchRunner runner = PlayDrill.Create(new PlayOptions(offense, defense, CoverageShell.Cover3, Seed: seed));
            bool isBullet = false;
            bool caught = false;
            for (int tick = 0; tick < 400; tick++)
            {
                StepResult step = runner.AdvanceOneTick();
                if (step.Events.Any(static e => e.Kind == SimulationEventKind.PassReleased))
                {
                    isBullet = step.Snapshot.Passing!.Diagnostics.Style == PassStyle.Bullet;
                }

                caught |= step.Events.Any(static e => e.Kind == SimulationEventKind.CatchCompleted);
                if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
                {
                    break;
                }
            }

            if (isBullet)
            {
                bulletAttempts++;
                if (caught)
                {
                    bulletCompletions++;
                }
            }
        }

        Assert.True(bulletAttempts >= 10, $"Expected regular Bullet pass selection on slants, observed {bulletAttempts}.");
        Assert.True(bulletCompletions >= bulletAttempts / 2,
            $"Expected catchable Bullet passes (>= 50%), got {bulletCompletions}/{bulletAttempts}.");
    }

    [Fact]
    public void MutatingCallerAbilityOverridesAfterCreateDoesNotChangeStateHash()
    {
        PlayDefinition offense = Load("shotgun-slants", offense: true);
        PlayDefinition defense = Load("cover1", offense: false);
        var overrides = new List<SlotAbilityOverride>();
        var options = new PlayOptions(offense, defense, CoverageShell.Man, Seed: 55, AbilityOverrides: overrides);

        using MatchRunner runner = PlayDrill.Create(options);
        string initialHash = runner.ComputeStateHash();

        overrides.Add(new SlotAbilityOverride(0, Quarterback: new QuarterbackAttributes(Accuracy: 0.99f)));
        Assert.Equal(initialHash, runner.ComputeStateHash());

        runner.AdvanceOneTick();
        string tick1Hash = runner.ComputeStateHash();
        overrides.Clear();
        Assert.Equal(tick1Hash, runner.ComputeStateHash());
    }

    [Fact]
    public void ReorderedOffenseSlotsPreserveDigestEligibilityAndHash()
    {
        PlayDefinition offense = Load("shotgun-slants", offense: true);
        PlayDefinition defense = Load("cover1", offense: false);
        PlayDefinition reorderedOffense = offense with
        {
            Slots = [.. offense.Slots.Reverse()],
            Assignments = [.. offense.Assignments.Reverse()]
        };

        var canonical = new PlayOptions(offense, defense, CoverageShell.Man, Seed: 88, ScriptedQuarterback: false);
        var reordered = new PlayOptions(reorderedOffense, defense, CoverageShell.Man, Seed: 88, ScriptedQuarterback: false);

        Assert.Equal(PlayDrill.ContentDigest(canonical), PlayDrill.ContentDigest(reordered));

        using MatchRunner canonicalRunner = PlayDrill.Create(canonical);
        using MatchRunner reorderedRunner = PlayDrill.Create(reordered);
        Assert.Equal(canonicalRunner.ComputeStateHash(), reorderedRunner.ComputeStateHash());

        // Slot 2 (PlayerId 3, WR) must be eligible and Slot 6 (PlayerId 7, Center) must be ineligible even when reversed.
        CommandReceipt wrReceipt = reorderedRunner.Submit(PlayDrill.Controller, new CommandEnvelope(
            ContractVersion.Current, reorderedRunner.Metadata.MatchId, PlayDrill.Controller, 1,
            new SimulationTick(1), PlayDrill.QuarterbackId, default,
            new BallIntent(BallActionKind.Pass, Receiver: new PlayerId(3), Style: PassStyle.Touch)));
        CommandReceipt centerReceipt = reorderedRunner.Submit(PlayDrill.Controller, new CommandEnvelope(
            ContractVersion.Current, reorderedRunner.Metadata.MatchId, PlayDrill.Controller, 2,
            new SimulationTick(1), PlayDrill.QuarterbackId, default,
            new BallIntent(BallActionKind.Pass, Receiver: new PlayerId(7), Style: PassStyle.Touch)));

        Assert.True(wrReceipt.IsScheduled, "Wide receiver P3 must remain eligible when offense slots are provided in reverse order.");
        Assert.False(centerReceipt.IsScheduled, "Center P7 must remain ineligible when offense slots are provided in reverse order.");
    }

    [Fact]
    public void ManCoverageRespectsBallReactionDelayOnReleaseTick()
    {
        PlayDefinition offense = Load("shotgun-slants", offense: true);
        PlayDefinition defense = Load("cover1", offense: false);

        using MatchRunner runner = PlayDrill.Create(new PlayOptions(
            offense, defense, CoverageShell.Man, Seed: 42, IncludeDecisionDiagnostics: true));

        bool verifiedReleaseTick = false;
        for (int tick = 0; tick < 300; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            if (step.Events.Any(static e => e.Kind == SimulationEventKind.PassReleased))
            {
                // Advance one tick so Plan() observes BallPhase.InFlight with flightTicks == 0 (< reactionDelay >= 3).
                StepResult firstFlightTick = runner.AdvanceOneTick();
                IReadOnlyList<PlayerDecisionDiagnostic> diagnostics = firstFlightTick.Snapshot.Intelligence!.Diagnostics!;
                for (int slot = 11; slot < 22; slot++)
                {
                    Assert.NotEqual(DecisionReason.BreakOnBall, diagnostics[slot].Reason);
                }

                verifiedReleaseTick = true;
                break;
            }
        }

        Assert.True(verifiedReleaseTick, "Expected a PassReleased event on shotgun-slants vs cover1 seed 42.");
    }

    private static PlayDefinition Load(string id, bool offense) => PlaybookLoader.LoadFile(
        Path.Combine(PlaysRoot, id + (offense ? ".offense.json" : ".defense.json")));

    private static string FindPlaysRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "OpenGridiron.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory.FullName, "content", "base", "plays");
    }
}

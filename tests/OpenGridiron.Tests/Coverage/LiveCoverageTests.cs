// SPDX-License-Identifier: Apache-2.0

using System.IO;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Intelligence.Coverage;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Coverage;

public sealed class LiveCoverageTests
{
    [Fact]
    public void EveryBuiltInCallCanRunInTheSharedMatchRunner()
    {
        Assert.Equal(13, CoveragePlaybook.Calls.Length);
        PlayDefinition offense = Trips();
        foreach (PlayDefinition defense in CoveragePlaybook.Calls)
        {
            var options = new PlayOptions(offense, defense);
            Assert.NotNull(CoveragePlaybook.Align(CoveragePlaybook.Resolve(defense.Id)!, options, out _));
            using MatchRunner runner = PlayDrill.Create(options);
            for (int tick = 0; tick < 75; tick++) runner.AdvanceOneTick();
            Assert.Equal(22, runner.Snapshot.Players.Count);
        }
    }

    [Theory]
    [InlineData("i-form-iso")]
    [InlineData("i-form-pa-shot")]
    [InlineData("strong-i-power")]
    [InlineData("weak-i-counter")]
    [InlineData("pistol-power")]
    [InlineData("pistol-offset-boot-corner")]
    [InlineData("shotgun-jet-motion")]
    public void TwoBackPlaybookFormationsUseAuthoredChecksInEveryInstall(string play)
    {
        PlayDefinition offense = PlaybookLoader.LoadOffenseFile(Path.Combine(
            ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays", play + ".offense.json"));
        foreach (PlayDefinition defense in CoveragePlaybook.Calls)
        {
            var options = new PlayOptions(offense, defense);
            Assert.NotNull(CoveragePlaybook.Align(CoveragePlaybook.Resolve(defense.Id)!, options, out CoverageFormation? formation));
            Assert.Equal(2, formation!.Distribution.Backfield);
            using MatchRunner runner = PlayDrill.Create(options);
            using MatchRunner replay = PlayDrill.Create(options);
            for (int tick = 0; tick < 60; tick++)
            {
                runner.AdvanceOneTick();
                replay.AdvanceOneTick();
            }
            Assert.Equal(runner.ComputeStateHash(), replay.ComputeStateHash());
        }
    }

    [Theory]
    [InlineData(1, 22)]
    [InlineData(-1, -22)]
    public void LiveFireZoneTargetsTheHotReadAndReplaysWithHumanOverride(int attack, float los)
    {
        PlayDefinition fire = CoveragePlaybook.Find("v2-fire-zone")!;
        var options = new PlayOptions(Trips(), fire, Seed: 42, IncludeDecisionDiagnostics: true,
            LineOfScrimmageXMeters: los, AttackSign: attack);
        using MatchRunner live = PlayDrill.Create(options);
        using MatchRunner replay = PlayDrill.Create(options with { IncludeDecisionDiagnostics = false });
        Assert.Equal(live.ComputeStateHash(), replay.ComputeStateHash());

        for (int tick = 1; tick <= 120; tick++)
        {
            if (tick == 2)
            {
                // Give the hot dropper a human move. AI receiver ownership still progresses for the other slots.
                var controller = new ControllerId(2);
                var command = new CommandEnvelope(ContractVersion.Current, live.Metadata.MatchId, controller, 1,
                    new SimulationTick(tick), new PlayerId(22), new MoveIntent(0, attack, false));
                Assert.True(live.Submit(controller, command).IsScheduled);
            }
            StepResult step = live.AdvanceOneTick();
            StepResult verified = replay.AdvanceReplayTick([.. step.AppliedCommands]);
            Assert.Equal(step.Events.ToArray(), verified.Events.ToArray());
            Assert.Equal(live.ComputeStateHash(), replay.ComputeStateHash());
            if (tick == 1)
            {
                var diagnostics = step.Snapshot.Intelligence!.Diagnostics!;
                Assert.Equal(DecisionReason.ZoneDropLandmark, diagnostics[21].Reason);
                Assert.NotNull(diagnostics[21].TargetPlayer);
            }
            if (tick == 2)
            {
                Assert.Equal(new PlayerId(22), Assert.Single(step.AppliedCommands).PlayerId);
                Assert.Equal(DecisionReason.None, step.Snapshot.Intelligence!.Diagnostics![21].Reason);
            }
        }
    }

    [Fact]
    public void UnsupportedFlippedTripsCanStillRunUsingTheScrimmageFallback()
    {
        var options = new PlayOptions(Trips(), CoveragePlaybook.Find("v2-cover-3-match")!)
        {
            DefensiveStrengthCall = DefensiveStrengthCall.Flip
        };
        Assert.Null(CoveragePlaybook.Align(CoveragePlaybook.Resolve(options.Defense.Id)!, options, out _));
        Assert.Equal(StrengthSide.Right, DefensiveStrength.Resolve(options).Applied);
        Assert.Equal(options.Defense.Slots[6].AlignmentMeters, DefensiveStrength.AlignedDefense(options).Slots[6].AlignmentMeters);
        using MatchRunner runner = PlayDrill.Create(options);
        for (int tick = 0; tick < 25; tick++) runner.AdvanceOneTick();
        Assert.Equal(25, runner.Snapshot.Tick.Value);
    }

    private static PlayDefinition Trips() => PlaybookLoader.LoadOffenseFile(Path.Combine(
        ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays", "shotgun-trips-stick.offense.json"));
}

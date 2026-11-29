// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using OpenGridiron.Simulation.Strategy;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceScenarios;

public sealed class ProductionPlaybookTests
{
    private static readonly PlayerId ReceiverCarrier = new(6);

    [Theory]
    [InlineData("shotgun-jet-sweep", 1)]
    [InlineData("shotgun-jet-sweep", -1)]
    [InlineData("singleback-end-around", 1)]
    [InlineData("singleback-end-around", -1)]
    public void ReceiverExchangeGivesTheBallToTheAuthoredCarrierAndReplays(string offense, int direction)
    {
        PlayOptions options = Options(offense, "cover2") with
        {
            FullField = true,
            LineOfScrimmageXMeters = 5f * direction,
            AttackSign = direction
        };
        PlayRep rep = PlayScenario.Run(options);
        SimulationEvent exchange = Assert.Single(rep.Events, static e => e.Kind == SimulationEventKind.HandoffCompleted);
        Assert.Equal(ReceiverCarrier, exchange.PlayerId);
        Assert.DoesNotContain(rep.Events, static e => e.Kind == SimulationEventKind.PassReleased);
        MatchSnapshot before = rep.Ticks[(int)exchange.Tick.Value - 2].Snapshot;
        MatchSnapshot after = rep.Ticks[(int)exchange.Tick.Value - 1].Snapshot;
        Assert.Equal(PlayDrill.QuarterbackId, before.Passing!.Ball.Owner);
        Assert.Equal(ReceiverCarrier, after.Passing!.Ball.Owner);
        Assert.InRange(Vector3.Distance(after.Players[0].PositionMeters, after.Players[5].PositionMeters), 0, 1.45f);
        Assert.True((after.Players[5].PositionMeters.X - options.LineOfScrimmageXMeters) * direction < 0f);
        Assert.True(rep.Ended, PlayScenario.Describe(rep));

        PlayRep replay = PlayScenario.Run(options);
        Assert.Equal(rep.Events, replay.Events);
        Assert.Equal(rep.Ticks.Select(static t => t.Hash), replay.Ticks.Select(static t => t.Hash));
    }

    [Theory]
    [InlineData("shotgun-jet-sweep")]
    [InlineData("singleback-end-around")]
    public void HumanExchangeRejectsTheWrongRecipientAndHandsOffWithNormalCommands(string offense)
    {
        PlayOptions options = Options(offense, "cover2") with { ScriptedQuarterback = false };
        using MatchRunner runner = PlayDrill.Create(options);
        PlayerId? target = PlayDrill.HandoffTarget(options.Offense);
        Assert.Equal(ReceiverCarrier, target);
        Assert.Equal(CommandRejection.DisallowedPhase, Submit(new PlayerId(2)).Rejection);

        int end = PlayDrill.ExchangeEndTick(options.Offense);
        for (int tick = 1; tick <= end; tick++)
        {
            Assert.True(Submit(ReceiverCarrier).IsScheduled);
            StepResult step = runner.AdvanceOneTick();
            if (step.Events.Any(static e => e.Kind == SimulationEventKind.HandoffCompleted))
            {
                Assert.Equal(ReceiverCarrier, step.Snapshot.Passing!.Ball.Owner);
                var steer = new CommandEnvelope(ContractVersion.Current, step.Snapshot.MatchId, PlayDrill.Controller,
                    tick + 1, new SimulationTick(tick + 1), ReceiverCarrier, new MoveIntent(1, 0, true));
                Assert.True(runner.Submit(PlayDrill.Controller, steer).IsScheduled);
                return;
            }
        }

        Assert.Fail("The handoff window expired without exchanging possession.");

        CommandReceipt Submit(PlayerId recipient)
        {
            long next = runner.Snapshot.Tick.Value + 1;
            var command = new CommandEnvelope(ContractVersion.Current, runner.Snapshot.MatchId, PlayDrill.Controller,
                next, new SimulationTick(next), PlayDrill.QuarterbackId, default, BallIntent.Handoff(recipient));
            return runner.Submit(PlayDrill.Controller, command);
        }
    }

    [Theory]
    [InlineData("shotgun-bunch-rpo-flat", 42, 43, 5)]
    [InlineData("shotgun-doubles-rpo-slant", 43, 42, 6)]
    public void OptionCallsCanGiveOrThrowTheAuthoredRead(string offense, ulong throwSeed, ulong giveSeed,
        int targetId)
    {
        PlayRep thrown = PlayScenario.Run(Options(offense, "cover2", throwSeed));
        PlayTick preparation = Assert.Single(thrown.Ticks, static t =>
            t.Events.Any(static e => e.Kind == SimulationEventKind.PassPreparing));
        Assert.Equal(new PlayerId(targetId), preparation.Snapshot.Passing!.Diagnostics.Target);
        Assert.Single(thrown.Events, static e => e.Kind == SimulationEventKind.PassReleased);
        Assert.DoesNotContain(thrown.Events, static e => e.Kind == SimulationEventKind.HandoffCompleted);

        PlayRep given = PlayScenario.Run(Options(offense, "cover2", giveSeed));
        SimulationEvent handoff = Assert.Single(given.Events, static e => e.Kind == SimulationEventKind.HandoffCompleted);
        Assert.Equal(new PlayerId(2), handoff.PlayerId);
        Assert.DoesNotContain(given.Events, static e => e.Kind == SimulationEventKind.PassReleased);
    }

    [Fact]
    public void PistolGlanceCanThrowFromBehindTheLineToTheBacksideReceiver()
    {
        PlayRep rep = PlayScenario.Run(Options("pistol-rpo-glance", "cover2"));
        PlayTick release = Assert.Single(rep.Ticks, static t =>
            t.Events.Any(static e => e.Kind == SimulationEventKind.PassReleased));
        Assert.Equal(new PlayerId(3), release.Snapshot.Passing!.Diagnostics.Target);
        Assert.False(ForwardPassEligibility.HasQuarterbackCrossedLineOfScrimmage(rep.Options,
            release.Snapshot.Players[0]));
    }

    [Theory]
    [InlineData("nickel-double-mug-cover0", 6, 5, 0)]
    [InlineData("nickel-double-mug-sim-two", 4, 0, 2)]
    [InlineData("nickel-slot-fire-three", 5, 0, 3)]
    [InlineData("nickel-safety-sim-three", 4, 0, 3)]
    [InlineData("dime-single-mug-sim-three", 4, 0, 3)]
    [InlineData("dime-two-man", 4, 5, 2)]
    [InlineData("nickel-three-high-quarters", 4, 0, 4)]
    [InlineData("base-34-tite-cover-three", 4, 0, 3)]
    public void DefensiveCallsExecuteTheirPressureAndCoverageFromBothDirections(string defense,
        int rushers, int man, int deep)
    {
        PlayOptions options = Options("shotgun-trips-stick", defense) with { FullField = true };
        PlayOptions mirrored = options with { AttackSign = -1, DefensiveStrengthCall = DefensiveStrengthCall.Flip };
        VerifyFront(options);
        VerifyFront(mirrored);

        void VerifyFront(PlayOptions play)
        {
            using MatchRunner runner = PlayDrill.Create(play);
            IntelligenceSnapshot assignments = runner.AdvanceOneTick().Snapshot.Intelligence!;
            Assert.Equal(rushers, assignments.Players.Count(static d => d.Kind == AssignmentKind.Rush));
            Assert.Equal(man, assignments.Players.Count(static d => d.Kind == AssignmentKind.ManCover));
            Assert.Equal(deep, assignments.Players.Count(static d => d is { Kind: AssignmentKind.ZoneCover, DepthMeters: >= 15 }));

            foreach (PlayAssignment rusher in DefensiveStrength.AlignedDefense(play).Assignments)
            {
                if (rusher.Kind != AssignmentKind.Rush || rusher.ZoneCenter == Vector2.Zero)
                {
                    continue;
                }

                PlayerDecisionDiagnostic diagnostic = assignments.Diagnostics!.Single(d => d.Player.Value == rusher.Slot + 12);
                Assert.Equal(DecisionReason.RushLaneTrack, diagnostic.Reason);
                Assert.Equal(rusher.ZoneCenter * play.AttackSign, diagnostic.AimPointMeters);
            }
        }
    }

    [Fact]
    public void DoubleMugCanShowTheSameFrontThenDropAnEndAndOneOfTheMuggedLinebackers()
    {
        PlayOptions pressure = Options("shotgun-trips-stick", "nickel-double-mug-cover0");
        PlayOptions simulated = pressure with { Defense = PlayScenario.LoadDefense("nickel-double-mug-sim-two") };
        Assert.Equal(pressure.Defense.Slots, simulated.Defense.Slots);
        using MatchRunner blitz = PlayDrill.Create(pressure);
        using MatchRunner sim = PlayDrill.Create(simulated);
        Assert.Equal(blitz.Snapshot.Players, sim.Snapshot.Players);
        IntelligenceSnapshot read = sim.AdvanceOneTick().Snapshot.Intelligence!;
        Assert.Equal(AssignmentKind.ZoneCover, read.Players[11].Kind);
        Assert.Equal(AssignmentKind.Rush, read.Players[15].Kind);
        Assert.Equal(AssignmentKind.ZoneCover, read.Players[16].Kind);
        Assert.Equal(DecisionReason.ZoneDropLandmark, read.Diagnostics!.Single(static d => d.Player.Value == 12).Reason);
    }

    private static PlayOptions Options(string offense, string defense, ulong seed = 42) =>
        new(PlayScenario.LoadOffense(offense), PlayScenario.LoadDefense(defense), Seed: seed,
            IncludeDecisionDiagnostics: true);
}

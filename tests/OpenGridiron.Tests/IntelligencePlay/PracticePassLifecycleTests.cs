// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Tests.IntelligenceScenarios;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlay;

public sealed class PracticePassLifecycleTests
{
    private static readonly ControllerId QuarterbackController = new(1);

    [Fact]
    public void AimedPassEndsAtFirstGroundContact()
    {
        using MatchRunner runner = PlayDrill.Create(PlayScenario.Options(PlayScenario.Slants, CoverageShell.Man, 42));
        // Aim into the empty backfield so ground contact, rather than a catch contest, decides the pass.
        var pass = new BallIntent(BallActionKind.Pass, Style: PassStyle.Bullet, TargetMeters: new Vector3(-12, 8, 0.15f));
        Assert.True(SubmitPass(runner, pass, tick: 1).IsScheduled);

        int releases = 0;
        for (int tick = 0; tick < PlayScenario.MaximumTicks; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            releases += step.Events.Count(static fact => fact.Kind == SimulationEventKind.PassReleased);
            Assert.DoesNotContain(step.Events, static fact => fact.Kind is
                SimulationEventKind.CatchCompleted or SimulationEventKind.Interception or SimulationEventKind.BallRecovered);

            if (step.Events.Any(static fact => fact.Kind == SimulationEventKind.BallGrounded))
            {
                SimulationEvent ground = Assert.Single(step.Events,
                    static fact => fact.Kind == SimulationEventKind.BallGrounded);
                SimulationEvent whistle = Assert.Single(step.Events,
                    static fact => fact.Kind == SimulationEventKind.PracticeRepEnded);
                Assert.Equal(1, releases);
                Assert.True(ground.Ordinal < whistle.Ordinal);
                Assert.Equal(ContactRepState.Ended, step.Snapshot.Contact!.Diagnostics!.Value.RepState);
                Assert.Equal(BallPhase.Dead, step.Snapshot.Passing!.Ball.Phase);
                Assert.Null(step.Snapshot.Passing.Ball.Owner);
                return;
            }

            Assert.DoesNotContain(step.Events, static fact => fact.Kind == SimulationEventKind.PracticeRepEnded);
        }

        Assert.Fail("The aimed pass never reached the ground.");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void APassToAnIneligibleOffensiveSlotCannotPrepareOrRelease(int targetTick)
    {
        PlayOptions options = PlayScenario.Options(PlayScenario.Slants, CoverageShell.Man, 42);
        const int centerSlot = 6;
        PlaySlot target = options.Offense.Slots[centerSlot];
        Assert.Equal(PositionRole.Center, target.Role);
        Assert.False(target.Eligible);
        using MatchRunner runner = PlayDrill.Create(options);
        using MatchRunner control = PlayDrill.Create(options);
        var pass = new BallIntent(BallActionKind.Pass, new PlayerId(centerSlot + 1));

        CommandReceipt receipt = SubmitPass(runner, pass, targetTick);
        Assert.Equal(targetTick == 1 ? CommandRejection.DisallowedPhase : CommandRejection.None, receipt.Rejection);
        for (int tick = 1; tick <= 24; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            Assert.DoesNotContain(step.AppliedCommands, static command => command.Ball.Kind == BallActionKind.Pass);
            StepResult withoutCommand = control.AdvanceOneTick();
            Assert.Equal<SimulationEvent>(withoutCommand.Events, step.Events);
            Assert.Equal(control.ComputeStateHash(), runner.ComputeStateHash());
        }

        if (targetTick > 1)
        {
            Assert.Equal(1, runner.GetDiagnostics().ExecutionRejectedCommands);
            Assert.Equal(CommandRejection.DisallowedPhase, runner.GetDiagnostics().LastExecutionRejection);
        }
    }

    [Fact]
    public void WhistleFreezesPlayerPosesAndBall()
    {
        using MatchRunner runner = PlayDrill.Create(PlayScenario.Options("shotgun-qb-draw", CoverageShell.Cover2, 11));
        for (int tick = 0; tick < PlayScenario.MaximumTicks; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            if (step.Events.All(static fact => fact.Kind != SimulationEventKind.PracticeRepEnded))
            {
                continue;
            }

            MatchSnapshot terminal = step.Snapshot;
            var move = new CommandEnvelope(ContractVersion.Current, runner.Metadata.MatchId, QuarterbackController,
                1, new SimulationTick(terminal.Tick.Value + 1), PlayDrill.QuarterbackId, new MoveIntent(1, 0, true));
            Assert.Equal(CommandRejection.DisallowedPhase, runner.Submit(QuarterbackController, move).Rejection);
            for (int afterWhistle = 0; afterWhistle < 30; afterWhistle++)
            {
                StepResult later = runner.AdvanceOneTick();
                Assert.Empty(later.Events);
                Assert.Equal<PlayerSnapshot>(terminal.Players, later.Snapshot.Players);
                Assert.Equal(terminal.Passing!.Ball, later.Snapshot.Passing!.Ball);
                Assert.Equal(terminal.Contact!.Diagnostics, later.Snapshot.Contact!.Diagnostics);
            }

            return;
        }

        Assert.Fail("The quarterback draw never reached the whistle.");
    }

    [Fact]
    public void ManualDefenseCanTakeAnAssignedPlayerWithoutAutomaticQuarterbackMovement()
    {
        PlayOptions options = PlayScenario.Options(PlayScenario.Slants, CoverageShell.Man, 42) with
        {
            ScriptedQuarterback = false
        };
        using MatchRunner runner = PlayDrill.Create(options);
        var defense = new ControllerId(2);
        var defender = new PlayerId(12);
        PlayerSnapshot initialQuarterback = runner.Snapshot.Players[0];
        var movement = new MoveIntent(0, 1, Sprint: false);
        var command = new CommandEnvelope(ContractVersion.Current, runner.Metadata.MatchId, defense, 1,
            new SimulationTick(1), defender, movement, default, ContactIntent.Tackle());
        Assert.Equal(CommandRejection.UnauthorizedController, runner.Submit(QuarterbackController,
            command with { ControllerId = QuarterbackController }).Rejection);
        Assert.True(runner.Submit(defense, command).IsScheduled);
        Assert.Equal(command, Assert.Single(runner.AdvanceOneTick().AppliedCommands));
        for (int tick = 1; tick < 60; tick++)
        {
            Assert.DoesNotContain(runner.AdvanceOneTick().Events, fact => fact.Kind == SimulationEventKind.PassPreparing);
        }

        Assert.Equal(initialQuarterback, runner.Snapshot.Players[0]);
    }

    [Fact]
    public void CompletedPassLetsTheReceiverBecomeTheControlledRunner()
    {
        foreach (int target in new[] { 3, 4, 5, 6, 2 })
        {
            for (ulong seed = 42; seed < 46; seed++)
            {
                PlayOptions options = PlayScenario.Options(PlayScenario.Slants, CoverageShell.Man, seed) with
                {
                    ScriptedQuarterback = false
                };
                using MatchRunner runner = PlayDrill.Create(options);
                var pass = new BallIntent(BallActionKind.Pass, new PlayerId(target));
                runner.AdvanceTicks(60);
                Assert.True(SubmitPass(runner, pass, 61).IsScheduled);
                StepResult step;
                do
                {
                    step = runner.AdvanceOneTick();
                }
                while (step.Snapshot.Tick.Value < 240 && !step.Events.Any(static fact => fact.Kind is
                    SimulationEventKind.CatchCompleted or SimulationEventKind.PracticeRepEnded));

                if (step.Events.FirstOrDefault(static fact => fact.Kind == SimulationEventKind.CatchCompleted)
                    is not { } completion)
                {
                    continue;
                }

                Assert.Equal(ContactRepState.Live, step.Snapshot.Contact!.Diagnostics!.Value.RepState);
                Assert.Equal(completion.PlayerId, step.Snapshot.Passing!.Ball.Owner);
                Assert.Equal(completion.PlayerId, step.Snapshot.Intelligence!.BallHandler);
                var move = new CommandEnvelope(ContractVersion.Current, runner.Metadata.MatchId, QuarterbackController,
                    2, new SimulationTick(step.Snapshot.Tick.Value + 1), completion.PlayerId,
                    new MoveIntent(1, 0, Sprint: true));
                Assert.True(runner.Submit(QuarterbackController, move).IsScheduled);
                Assert.Equal(move, Assert.Single(runner.AdvanceOneTick().AppliedCommands));
                return;
            }
        }

        Assert.Fail("No seeded manual release produced an offensive completion.");
    }

    private static CommandReceipt SubmitPass(MatchRunner runner, BallIntent pass, int tick)
    {
        var command = new CommandEnvelope(ContractVersion.Current, runner.Metadata.MatchId, QuarterbackController,
            1, new SimulationTick(tick), PlayDrill.QuarterbackId, default, pass);
        return runner.Submit(QuarterbackController, command);
    }
}

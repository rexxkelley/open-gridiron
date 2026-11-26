// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.PassingScenarios;

/// <summary>Deterministic snapshots, state hashes, replay validation and recorded passing replays.</summary>
public sealed class PassingReplayTests
{
    [Fact]
    public void RecordedPassingRep_ReplaysBitIdentically()
    {
        PassingOptions options = PassingScenario.Options(seed: 81);
        var pass = new BallIntent(BallActionKind.Pass, PassingScenario.SecondReceiver, PassStyle.Bullet);
        PassingObservation live = PassingScenario.RunRep(
            options, pass, holdTicks: 17, captureHashes: true);
        PassingScenario.AssertTerminal(live);
        Assert.Equal(live.Steps.Count, live.Hashes.Count);

        using MatchRunner replay = PassingScenario.Create(options);
        for (int index = 0; index < live.Steps.Count; index++)
        {
            StepResult expected = live.Steps[index];
            StepResult actual = replay.AdvanceReplayTick(expected.AppliedCommands.ToArray());

            Assert.Equal(expected.Snapshot.Tick, actual.Snapshot.Tick);
            Assert.Equal(expected.Snapshot.Players, actual.Snapshot.Players);
            Assert.Equal(expected.Snapshot.Passing, actual.Snapshot.Passing);
            Assert.Equal(expected.Events, actual.Events);
            Assert.Equal(expected.AppliedCommands, actual.AppliedCommands);
            Assert.Equal(live.Hashes[index], replay.ComputeStateHash());
        }

        Assert.Equal(live.Final.Tick, replay.Snapshot.Tick);
        Assert.Equal(live.Final.Players, replay.Snapshot.Players);
        Assert.Equal(live.Final.Passing, replay.Snapshot.Passing);
        Assert.NotEqual(PassOutcome.None, live.Outcome);
        Assert.NotEqual(PassOutcome.None, replay.Snapshot.Passing!.Diagnostics.Outcome);
    }

    [Fact]
    public void SameSeedAndScript_ProduceIdenticalHashesAndPassingSnapshots()
    {
        PassingOptions options = PassingScenario.Options(seed: 82);
        var pass = new BallIntent(BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Lob);

        PassingObservation first = PassingScenario.RunRep(
            options, pass, holdTicks: 9, captureHashes: true);
        PassingObservation second = PassingScenario.RunRep(
            options, pass, holdTicks: 9, captureHashes: true);

        Assert.Equal(first.Steps.Count, second.Steps.Count);
        Assert.Equal(first.Hashes, second.Hashes);
        Assert.Equal(first.Final.Players, second.Final.Players);
        Assert.Equal(first.Final.Passing, second.Final.Passing);
        Assert.Equal(first.Outcome, second.Outcome);
    }

    [Fact]
    public void StateHash_ChangesWhenOnlyTheBallPhaseAndFlightDiffer()
    {
        PassingOptions options = PassingScenario.Options(seed: 83);
        PassingObservation holding = PassingScenario.RunHold(options, 90, captureHashes: true);
        var pass = new BallIntent(BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch);
        PassingObservation throwing = PassingScenario.RunRep(
            options, pass, holdTicks: 30, captureHashes: true);

        StepResult? flight = throwing.Steps.FirstOrDefault(
            step => step.Snapshot.Passing?.Ball.Phase == BallPhase.InFlight);
        Assert.NotNull(flight);
        StepResult held = holding.Steps.Single(
            step => step.Snapshot.Tick == flight.Snapshot.Tick);
        Assert.Equal(BallPhase.InFlight, flight.Snapshot.Passing!.Ball.Phase);
        Assert.Contains(held.Snapshot.Passing!.Ball.Phase,
            new[] { BallPhase.Possessed, BallPhase.Preparing });
        Assert.NotEqual(held.Snapshot.Passing, flight.Snapshot.Passing);

        int heldIndex = holding.Steps.ToList().IndexOf(held);
        int flightIndex = throwing.Steps.ToList().IndexOf(flight);
        Assert.NotEqual(holding.Hashes[heldIndex], throwing.Hashes[flightIndex]);
    }

    [Fact]
    public void Replay_RejectsAPassBeforeTheSnap()
    {
        PassingOptions options = PassingScenario.Options(seed: 84);
        using MatchRunner replay = PassingScenario.Create(options);
        var command = new CommandEnvelope(
            ContractVersion.Current,
            replay.Metadata.MatchId,
            PassingScenario.QuarterbackController,
            1,
            new SimulationTick(1),
            PassingScenario.Quarterback,
            default,
            new BallIntent(BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch));

        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => replay.AdvanceReplayTick(new[] { command }));
        Assert.False(string.IsNullOrEmpty(exception.Message));
        Assert.Equal(0, (int)replay.Snapshot.Tick.Value);
        PassingScenario.AssertReady(replay.Snapshot);
    }

    [Fact]
    public void Replay_PreservesTerminalPracticeFacts()
    {
        PassingOptions options = PassingScenario.Options(seed: 85);
        var pass = new BallIntent(BallActionKind.Pass, PassingScenario.ThirdReceiver, PassStyle.Bullet);
        PassingObservation live = PassingScenario.RunRep(
            options, pass, holdTicks: 4, captureHashes: true);

        using MatchRunner replay = PassingScenario.Create(options);
        foreach (StepResult step in live.Steps)
        {
            replay.AdvanceReplayTick(step.AppliedCommands.ToArray());
        }

        PassingScenario.AssertTerminal(live);
        PassingSnapshot expected = live.Final.Passing!;
        PassingSnapshot actual = replay.Snapshot.Passing!;
        Assert.Equal(expected.Ball, actual.Ball);
        Assert.Equal(expected.Diagnostics, actual.Diagnostics);
        Assert.Equal(expected.PhaseStartedTick, actual.PhaseStartedTick);
        Assert.Equal(live.Outcome, actual.Diagnostics.Outcome);
        Assert.Equal(live.Final.Tick, replay.Snapshot.Tick);
    }
}

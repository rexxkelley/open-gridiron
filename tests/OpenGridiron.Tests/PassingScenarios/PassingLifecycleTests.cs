// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.PassingScenarios;

/// <summary>Ready, snap, possession, hold, preparation, release and rejected-ball-action scenarios.</summary>
public sealed class PassingLifecycleTests
{
    [Theory]
    [InlineData(SnapStyle.Shotgun)]
    [InlineData(SnapStyle.UnderCenter)]
    public void ReadyBall_IsAtTheCenterSnapSpotWithoutAnOwner(SnapStyle snap)
    {
        PassingOptions options = PassingScenario.Options(snap: snap, seed: 11);
        using MatchRunner runner = PassingScenario.Create(options);

        PassingScenario.AssertReady(runner.Snapshot);
        PassingSnapshot ready = PassingScenario.Passing(runner);
        Assert.InRange(ready.Ball.PositionMeters.Z, 0f, 2.75f);
        Assert.Equal(Vector3.Zero, ready.Ball.VelocityMetersPerSecond);
        Assert.Equal(5, runner.Snapshot.Players.Count);

        runner.AdvanceOneTick();
        runner.AdvanceOneTick();
        PassingScenario.AssertReady(runner.Snapshot);
        Assert.Equal(ready.Ball, PassingScenario.Passing(runner).Ball);
        Assert.Equal(2, (int)runner.Snapshot.Tick.Value);
    }

    [Theory]
    [InlineData(SnapStyle.Shotgun)]
    [InlineData(SnapStyle.UnderCenter)]
    public void Snap_CompletesIntoSingularQuarterbackPossession(SnapStyle snap)
    {
        PassingOptions options = PassingScenario.Options(snap: snap, seed: 5);
        PassingObservation first = PassingScenario.RunRep(options);

        Assert.InRange(first.SnapTicks, 1, PassingScenario.MaximumSnapTicks);
        Assert.True(first.PossessionTick >= 1);
        Assert.True(first.HasEvent(SimulationEventKind.SnapStarted));
        Assert.True(first.HasEvent(SimulationEventKind.SnapCompleted));
        Assert.True(first.HasEvent(SimulationEventKind.PossessionAcquired));

        PassingSnapshot possessed = PassingScenario.AssertPassing(first.Final);
        Assert.Contains(possessed.Ball.Phase, new[] { BallPhase.Possessed, BallPhase.Preparing });
        Assert.Equal(PassingScenario.Quarterback, possessed.Ball.Owner);
        Assert.InRange(possessed.PhaseStartedTick.Value, 1, first.PossessionTick);
        PassingScenario.AssertBallInvariants(first.Final);

        PassingObservation second = PassingScenario.RunRep(options);
        Assert.Equal(first.Steps.Count, second.Steps.Count);
        Assert.Equal(first.Final.Tick, second.Final.Tick);
        Assert.Equal(first.Final.Players, second.Final.Players);
        Assert.Equal(first.Final.Passing, second.Final.Passing);
    }

    [Theory]
    [InlineData(SnapStyle.Shotgun)]
    [InlineData(SnapStyle.UnderCenter)]
    public void HeldBall_FollowsTheQuarterbackWhileHeMoves(SnapStyle snap)
    {
        PassingOptions options = PassingScenario.Options(snap: snap, seed: 21);
        var move = new MoveIntent(0f, 1f, true);
        PassingObservation observation = PassingScenario.RunHold(options, 60, move);

        PlayerSnapshot start = PassingScenario.Player(observation.Initial, PassingScenario.Quarterback);
        PlayerSnapshot end = PassingScenario.Player(observation.Final, PassingScenario.Quarterback);
        Assert.True(PassingScenario.PlanarDistance(start.PositionMeters, end.PositionMeters) > 1.5f,
            "The moving quarterback did not displace enough to exercise hand attachment.");

        foreach (StepResult step in observation.Steps)
        {
            PassingSnapshot passing = PassingScenario.AssertPassing(step.Snapshot);
            if (passing.Ball.Phase is not (BallPhase.Possessed or BallPhase.Preparing))
            {
                continue;
            }

            Assert.Equal(PassingScenario.Quarterback, passing.Ball.Owner);
            PlayerSnapshot quarterback = PassingScenario.Player(step.Snapshot, PassingScenario.Quarterback);
            Assert.True(
                PassingScenario.PlanarDistance(passing.Ball.PositionMeters, quarterback.PositionMeters) <= 1.5f,
                $"Held ball separated from the quarterback at tick {step.Snapshot.Tick.Value}.");
        }

        Assert.Equal(PassOutcome.None, observation.Outcome);
    }

    [Fact]
    public void Pass_PreparesThenReleasesFromThePostMovePose()
    {
        PassingOptions options = PassingScenario.Options(seed: 33);
        var pass = new BallIntent(
            BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch);
        var move = new MoveIntent(0.4f, 0.8f, true);
        PassingObservation observation = PassingScenario.RunRep(
            options, pass, holdTicks: 30, holdMove: move, prepareMove: move);

        Assert.True(observation.PassRequestTick > 0);
        Assert.True(observation.ReleaseTick >= observation.PassRequestTick);
        Assert.True(observation.HasEvent(SimulationEventKind.PassPreparing));
        Assert.True(observation.HasEvent(SimulationEventKind.PassReleased));
        Assert.True(observation.IndexOfEvent(SimulationEventKind.PassPreparing) <
            observation.IndexOfEvent(SimulationEventKind.PassReleased));

        MatchSnapshot release = Assert.IsType<MatchSnapshot>(observation.ReleaseSnapshot);
        PassingSnapshot released = PassingScenario.AssertPassing(release);
        Assert.Equal(BallPhase.InFlight, released.Ball.Phase);
        Assert.Null(released.Ball.Owner);
        Assert.Equal(observation.ReleaseTick, (int)released.PhaseStartedTick.Value);
        Assert.Equal(PassingScenario.PrimaryReceiver, released.Diagnostics.Target);
        Assert.Equal(PassStyle.Touch, released.Diagnostics.Style);

        PlayerSnapshot quarterback = PassingScenario.Player(release, PassingScenario.Quarterback);
        Assert.True(
            PassingScenario.PlanarDistance(released.Diagnostics.ReleasePositionMeters, quarterback.PositionMeters) <= 1.5f,
            "The release position must be sampled from the quarterback's post-move pose.");
        PlayerSnapshot initialQuarterback = PassingScenario.Player(observation.Initial, PassingScenario.Quarterback);
        Assert.True(
            PassingScenario.PlanarDistance(initialQuarterback.PositionMeters, quarterback.PositionMeters) > 0.4f,
            $"The moving quarterback did not move before release: initial {initialQuarterback.PositionMeters}, " +
            $"release {quarterback.PositionMeters}, request tick {observation.PassRequestTick}, " +
            $"release tick {observation.ReleaseTick}, steps {observation.Steps.Count}.");

        PassingScenario.AssertTerminal(observation);
    }

    [Fact]
    public void PassBeforeSnap_IsRejectedWithoutChangingTheReadyBall()
    {
        PassingOptions options = PassingScenario.Options(seed: 44);
        using MatchRunner runner = PassingScenario.Create(options);
        string before = runner.ComputeStateHash();

        CommandReceipt receipt = PassingScenario.Admission(
            runner,
            default,
            new BallIntent(BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch));

        Assert.False(receipt.IsScheduled);
        Assert.Equal(CommandRejection.DisallowedPhase, receipt.Rejection);
        Assert.Equal(CommandRejection.DisallowedPhase, runner.GetDiagnostics().LastAdmissionRejection);
        Assert.Equal(0, (int)runner.Snapshot.Tick.Value);
        Assert.Equal(before, runner.ComputeStateHash());
        PassingScenario.AssertReady(runner.Snapshot);
    }

    [Fact]
    public void MalformedBallIntents_AreRejectedAtAdmissionWithoutStateChange()
    {
        PassingOptions options = PassingScenario.Options(seed: 45);
        using MatchRunner runner = PassingScenario.Create(options);
        string before = runner.ComputeStateHash();

        BallIntent[] malformed =
        [
            new(BallActionKind.Pass),
            new(BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch, new Vector2(4.5f, 0f)),
            new(BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch, default, null, 1.5f),
            new(BallActionKind.Pass, null, PassStyle.Touch, default, new Vector3(float.NaN, 0f, 0f)),
            new((BallActionKind)99),
            new(BallActionKind.None, PassingScenario.PrimaryReceiver)
        ];

        foreach (BallIntent intent in malformed)
        {
            CommandReceipt receipt = PassingScenario.Admission(runner, default, intent);
            Assert.False(receipt.IsScheduled, $"Malformed intent {intent} was scheduled.");
            Assert.Equal(CommandRejection.Malformed, receipt.Rejection);
        }

        Assert.Equal(0, (int)runner.Snapshot.Tick.Value);
        Assert.Equal(before, runner.ComputeStateHash());
        PassingScenario.AssertReady(runner.Snapshot);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(6)]
    [InlineData(99)]
    public void PassToAnIneligiblePlayer_IsRejectedWithoutStateChange(int receiver)
    {
        PassingOptions options = PassingScenario.Options(seed: 46);
        using MatchRunner runner = PassingScenario.Create(options);
        PassingObservation snap = PassingScenario.Snap(runner);
        Assert.True(snap.PossessionTick > 0);
        PassingSnapshot before = PassingScenario.Passing(runner);

        CommandReceipt receipt = PassingScenario.Admission(
            runner,
            default,
            new BallIntent(BallActionKind.Pass, new PlayerId(receiver), PassStyle.Touch));

        Assert.False(receipt.IsScheduled);
        Assert.Equal(CommandRejection.DisallowedPhase, receipt.Rejection);
        Assert.Equal(snap.PossessionTick, (int)runner.Snapshot.Tick.Value);
        Assert.Equal(before, PassingScenario.Passing(runner));
    }

    [Fact]
    public void SnapWhileTheBallIsInFlight_IsRejectedWithoutResettingThePass()
    {
        PassingOptions options = PassingScenario.Options(seed: 47);
        using MatchRunner runner = PassingScenario.Create(options);
        PassingScenario.Snap(runner);

        PassingScenario.Submit(
            runner,
            default,
            new BallIntent(BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Bullet));
        for (int tick = 0; tick < 120 && PassingScenario.Passing(runner).Ball.Phase != BallPhase.InFlight; tick++)
        {
            runner.AdvanceOneTick();
        }

        PassingSnapshot inFlight = PassingScenario.Passing(runner);
        Assert.Equal(BallPhase.InFlight, inFlight.Ball.Phase);
        long phaseStarted = inFlight.PhaseStartedTick.Value;

        CommandReceipt receipt = PassingScenario.Admission(runner, default, BallIntent.Snap);
        Assert.False(receipt.IsScheduled);
        Assert.Equal(CommandRejection.DisallowedPhase, receipt.Rejection);
        Assert.Equal(inFlight, PassingScenario.Passing(runner));
        Assert.Equal(phaseStarted, PassingScenario.Passing(runner).PhaseStartedTick.Value);
    }
}

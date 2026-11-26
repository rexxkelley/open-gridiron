// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.Kernel;

public sealed class PassingAdmissionTests
{
    [Fact]
    public void ShotgunSnapFromOutsideReceivingAlignmentIsRejectedWithoutMutation()
    {
        using MatchRunner runner = PassingDrill.Create();
        for (int i = 1; i <= 180; i++)
        {
            Assert.True(Submit(runner, i, new MoveIntent(-1, 0, true), default).IsScheduled);
            runner.AdvanceOneTick();
        }

        string hash = runner.ComputeStateHash();
        Assert.Equal(CommandRejection.DisallowedPhase, Submit(runner, 181, default, BallIntent.Snap).Rejection);
        Assert.Equal(hash, runner.ComputeStateHash());
        Assert.Equal(BallPhase.Ready, runner.AdvanceOneTick().Snapshot.Passing!.Ball.Phase);
    }

    [Fact]
    public void DeepFastConfiguredSnapRespectsItsTransferBudget()
    {
        using MatchRunner runner = PassingDrill.Create(new PassingOptions(SnapDepthMeters: 7, SnapTimingMultiplier: 0.65f));
        Assert.True(Submit(runner, 1, default, BallIntent.Snap).IsScheduled);
        BallSnapshot snap = runner.AdvanceOneTick().Snapshot.Passing!.Ball;
        Assert.Equal(BallPhase.Snapping, snap.Phase);
        Assert.InRange(snap.VelocityMetersPerSecond.Length(), 0, Possession.MaximumSnapSpeedMetersPerSecond);
        for (int i = 0; i < 70 && runner.Snapshot.Passing!.Ball.Phase == BallPhase.Snapping; i++)
        {
            runner.AdvanceOneTick();
        }

        Assert.Equal(PassingDrill.QuarterbackId, runner.Snapshot.Passing!.Ball.Owner);
    }

    [Fact]
    public void InitialPossessionCanReleaseButCannotSnapAgain()
    {
        using MatchRunner runner = PassingDrill.Create(new PassingOptions(StartWithPossession: true));
        Assert.Equal(PassingDrill.QuarterbackId, runner.Snapshot.Passing!.Ball.Owner);
        Assert.Equal(CommandRejection.DisallowedPhase, Submit(runner, 1, default, BallIntent.Snap).Rejection);
        var invalid = new BallIntent(BallActionKind.Pass, TargetMeters: new Vector3(float.NaN, 0, 1));
        Assert.Equal(CommandRejection.Malformed, Submit(runner, 1, default, invalid).Rejection);
        Assert.True(Submit(runner, 1, default, new BallIntent(BallActionKind.Pass, new PlayerId(3))).IsScheduled);
        Assert.Equal(BallPhase.Preparing, runner.AdvanceOneTick().Snapshot.Passing!.Ball.Phase);
    }

    private static CommandReceipt Submit(MatchRunner runner, long sequence, MoveIntent move, BallIntent action) =>
        runner.Submit(PassingDrill.Controller, new CommandEnvelope(ContractVersion.Current, runner.Snapshot.MatchId,
            PassingDrill.Controller, sequence, new SimulationTick(runner.Snapshot.Tick.Value + 1),
            PassingDrill.QuarterbackId, move, action));

    [Fact]
    public void UnreachablePassFinishesOnceAndTheBallSettlesOrLeavesPractice()
    {
        using MatchRunner runner = PassingDrill.Create(new PassingOptions(StartWithPossession: true));
        var pass = new BallIntent(BallActionKind.Pass, Style: PassStyle.Bullet, TargetMeters: new Vector3(-45, 20, 1.2f));
        Assert.True(Submit(runner, 1, default, pass).IsScheduled);
        int ended = 0;
        int outEvents = 0;
        for (int i = 0; i < 840; i++)
        {
            foreach (SimulationEvent item in runner.AdvanceOneTick().Events)
            {
                ended += item.Kind == SimulationEventKind.PracticeRepEnded ? 1 : 0;
                outEvents += item.Kind == SimulationEventKind.BallOut ? 1 : 0;
            }
        }

        PassingSnapshot outcome = runner.Snapshot.Passing!;
        Assert.Null(outcome.Ball.Owner);
        Assert.Contains(outcome.Diagnostics.Outcome, new[] { PassOutcome.Incomplete, PassOutcome.OutOfBounds });
        Assert.Contains(outcome.Ball.Phase, new[] { BallPhase.Grounded, BallPhase.Dead });
        Assert.Equal(1, ended);
        Assert.InRange(outEvents, 0, 1);
    }
}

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
}

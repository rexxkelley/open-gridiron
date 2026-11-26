// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using Xunit;

namespace OpenGridiron.Tests.Contracts;

public sealed class PassingContractTests
{
    private static readonly PlayerSnapshot Player = new(new EntityId(1), new PlayerId(1),
        new TeamId(1), Vector3.Zero, Vector3.Zero, 0);
    private static readonly BallSnapshot Ready = new(new FootballId(1), BallPhase.Ready, null,
        new Vector3(0, 0, 0.086f), Vector3.Zero, Quaternion.Identity, Vector3.Zero);

    [Fact]
    public void OwnershipRequiresAnExistingPlayerAndHeldPhase()
    {
        var match = new MatchId(1);
        Assert.Null(new MatchSnapshot(match, default, [Player], new PassingSnapshot(Ready, default, default)).Passing!.Ball.Owner);
        var held = Ready with { Phase = BallPhase.Possessed, Owner = Player.PlayerId };
        Assert.Equal(Player.PlayerId,
            new MatchSnapshot(match, default, [Player], new PassingSnapshot(held, default, default)).Passing!.Ball.Owner);
        Assert.Throws<ArgumentException>(() => Project(held with { Owner = null }));
        Assert.Throws<ArgumentException>(() => Project(held with { Owner = new PlayerId(2) }));
        Assert.Throws<ArgumentException>(() => Project(held with { Phase = BallPhase.InFlight }));
        Assert.Throws<ArgumentException>(() => Project(Ready with { Orientation = default }));

        MatchSnapshot Project(BallSnapshot ball) => new(match, default, [Player], new PassingSnapshot(ball, default, default));
    }

    [Fact]
    public void AdmissionRetainsCanonicalBallActionAlongsideClampedMovement()
    {
        var match = new MatchId(1);
        var controller = new ControllerId(1);
        var intent = new BallIntent(BallActionKind.Pass, new PlayerId(3), PassStyle.Lob,
            new Vector2(2, -1), VelocityPreference: -0.5f);
        var command = new CommandEnvelope(1, match, controller, 1, new SimulationTick(1), Player.PlayerId,
            new MoveIntent(4, -2, false), intent);
        var control = new PlayerControl(Player.PlayerId, controller);
        CommandReceipt receipt = CommandValidation.ValidateAdmission(command, match, default, controller, 0, control,
            out CommandEnvelope accepted);

        Assert.True(receipt.IsScheduled);
        Assert.Equal(new MoveIntent(1, -1, false), accepted.Intent);
        Assert.Equal(intent, accepted.Ball);
        Assert.Equal(CommandRejection.Malformed, Reject(intent with { VelocityPreference = float.NaN }));
        Assert.Equal(CommandRejection.Malformed, Reject(intent with { PlacementMeters = new Vector2(4, 4) }));
        Assert.Equal(CommandRejection.Malformed, Reject(intent with { Receiver = null }));
        Assert.Equal(CommandRejection.Malformed, Reject(intent with { TargetMeters = new Vector3(0, 0, float.PositiveInfinity) }));
        Assert.Equal(CommandRejection.Malformed, Reject(intent with { Kind = BallActionKind.Snap }));

        CommandRejection Reject(BallIntent ball) =>
            CommandValidation.ValidateAdmission(command with { Ball = ball }, match, default, controller, 0, control,
                out _).Rejection;
    }
}

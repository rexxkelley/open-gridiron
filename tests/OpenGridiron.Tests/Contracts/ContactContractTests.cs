// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using Xunit;

namespace OpenGridiron.Tests.Contracts;

public sealed class ContactContractTests
{
    private static readonly PlayerSnapshot First = new(new EntityId(1), new PlayerId(1),
        new TeamId(1), Vector3.Zero, Vector3.Zero, 0);
    private static readonly PlayerSnapshot Second = new(new EntityId(2), new PlayerId(2),
        new TeamId(2), new Vector3(1, 0, 0), Vector3.Zero, 0);

    [Fact]
    public void ContactOptionsAndAttributesValidateTheirBounds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ContactOptions(Defenders: 0).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ContactOptions(Blockers: 4).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ContactOptions(ApproachAngleDegrees: 91).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ContactOptions(CarrierStartSpeedFactor: -0.1f).Validate());
        new ContactOptions(ContactDrillKind.CarrierContact, Seed: 7, Defenders: 3, Blockers: 2,
            CarrierStartSpeedFactor: 0).Validate();
        foreach (ContactDrillKind drill in Enum.GetValues<ContactDrillKind>())
        {
            new ContactOptions(drill).Validate();
        }

        ContactAttributes.Reference.Validate();
        foreach (ContactAttributes bad in new[]
        {
            ContactAttributes.Reference with { Strength = 1.01f },
            ContactAttributes.Reference with { Balance = -0.01f },
            ContactAttributes.Reference with { TackleReachMeters = 0.5f },
            ContactAttributes.Reference with { TackleReachMeters = 1.61f },
            ContactAttributes.Reference with { CollisionRadiusMeters = 0.19f },
            ContactAttributes.Reference with { BallSecurity = float.NaN }
        })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => bad.Validate());
        }
    }

    [Fact]
    public void ContactIntentsAdmitOnlyCanonicalShapes()
    {
        var match = new MatchId(1);
        var controller = new ControllerId(1);
        var blocker = new PlayerId(4);
        var command = new CommandEnvelope(1, match, controller, 1, new SimulationTick(1), First.PlayerId,
            new MoveIntent(0, 0, false), default, ContactIntent.Tackle());
        var control = new PlayerControl(First.PlayerId, controller);

        CommandReceipt Admit(ContactIntent contact) => CommandValidation.ValidateAdmission(
            command with { Contact = contact }, match, default, controller, 0, control, out _);

        foreach (ContactIntent good in new[]
        {
            ContactIntent.Tackle(-1),
            ContactIntent.Tackle(aggressiveness: 0.5f),
            ContactIntent.Block(blocker),
            ContactIntent.Shed(1),
            ContactIntent.ProtectBall(),
            ContactIntent.Recover(),
            (ContactIntent.Tackle(0) with { Kind = ContactActionKind.Block, Target = blocker })
        })
        {
            Assert.True(Admit(good).IsScheduled);
        }

        foreach (ContactIntent bad in new[]
        {
            ContactIntent.Tackle(0) with { Target = blocker },
            ContactIntent.Tackle(0) with { Aggressiveness = 1.5f },
            ContactIntent.Tackle(0) with { Aggressiveness = float.NaN },
            ContactIntent.Block(blocker) with { Aggressiveness = -1.5f },
            ContactIntent.Tackle(0) with { Kind = ContactActionKind.Block },
            ContactIntent.Recover() with { Aggressiveness = 0.5f },
            ContactIntent.ProtectBall() with { Target = blocker },
            ContactIntent.Tackle(0) with { Kind = (ContactActionKind)99 }
        })
        {
            Assert.Equal(CommandRejection.Malformed, Admit(bad).Rejection);
        }
    }

    [Fact]
    public void AdmissionRetainsCanonicalContactAlongsideClampedMovement()
    {
        var match = new MatchId(1);
        var controller = new ControllerId(1);
        var tackle = ContactIntent.Tackle(aggressiveness: 0.6f);
        var command = new CommandEnvelope(1, match, controller, 1, new SimulationTick(1), First.PlayerId,
            new MoveIntent(4, -2, true), default, tackle);
        var control = new PlayerControl(First.PlayerId, controller);
        CommandReceipt receipt = CommandValidation.ValidateAdmission(command, match, default, controller, 0, control,
            out CommandEnvelope accepted);

        Assert.True(receipt.IsScheduled);
        Assert.Equal(new MoveIntent(1, -1, true), accepted.Intent);
        Assert.Equal(tackle, accepted.Contact);

        CommandRejection Reject(ContactIntent contact) =>
            CommandValidation.ValidateAdmission(command with { Contact = contact }, match, default, controller, 0,
                control, out _).Rejection;

        Assert.Equal(CommandRejection.Malformed, Reject(tackle with { Aggressiveness = float.NaN }));
        Assert.Equal(CommandRejection.Malformed, Reject(tackle with { Aggressiveness = -1.01f }));
        Assert.Equal(CommandRejection.Malformed, Reject(tackle with { Target = new PlayerId(2) }));
        Assert.Equal(CommandRejection.Malformed, Reject((tackle with { Kind = (ContactActionKind)99 })));
    }

    [Fact]
    public void MovementOnlyEnvelopesRemainCanonical()
    {
        var match = new MatchId(1);
        var command = new CommandEnvelope(1, match, new ControllerId(1), 1, new SimulationTick(1),
            First.PlayerId, new MoveIntent(0.5f, 0, false));
        Assert.Equal(default, command.Contact);
        CommandReceipt receipt = CommandValidation.ValidateAdmission(command, match, default,
            command.ControllerId, 0, new PlayerControl(First.PlayerId, command.ControllerId), out _);
        Assert.True(receipt.IsScheduled);
    }

    [Fact]
    public void ContactSnapshotRequiresSortedPlayersAndRosterMembership()
    {
        var match = new MatchId(1);
        var players = new[] { First, Second };
        var contact = new ContactSnapshot(
            [new PlayerContactSnapshot(First.PlayerId, ContactStatus.Open, 1),
             new PlayerContactSnapshot(Second.PlayerId, ContactStatus.Wrapped, 0.4f)],
            [new EngagementSnapshot(First.PlayerId, Second.PlayerId, EngagementLeverage.BlockerAdvantage, new SimulationTick(0))])
        {
            Diagnostics = new ContactDiagnostics(
                ContactRepState.Live, new PlayerId(2), TackleOutcome.Wrapped, TackleReason.WrapHeld, 5.2f,
                null, FumbleReason.None, null, null, ContestOutcome.None)
        };
        var snapshot = new MatchSnapshot(match, new SimulationTick(3), players, null, contact);
        Assert.Same(contact, snapshot.Contact);

        Assert.Throws<ArgumentException>(() => new MatchSnapshot(match, new SimulationTick(3), players, null,
            contact with { Players = [.. contact.Players, new PlayerContactSnapshot(new PlayerId(3), ContactStatus.Open, 1)] }));
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(match, new SimulationTick(3), players, null,
            contact with
            {
                Players = [new PlayerContactSnapshot(Second.PlayerId, ContactStatus.Open, 1),
                new PlayerContactSnapshot(First.PlayerId, ContactStatus.Open, 1)]
            }));
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(match, new SimulationTick(3), players, null,
            contact with { Players = [new PlayerContactSnapshot(First.PlayerId, ContactStatus.Open, 1.5f)] }));
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(match, new SimulationTick(3), players, null,
            contact with { Players = [new PlayerContactSnapshot(new PlayerId(9), ContactStatus.Open, 1)] }));
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(match, new SimulationTick(3), players, null,
            contact with
            {
                Engagements = [new EngagementSnapshot(First.PlayerId, First.PlayerId,
                EngagementLeverage.Neutral, new SimulationTick(0))]
            }));
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(match, new SimulationTick(3), players, null,
            contact with
            {
                Engagements = [new EngagementSnapshot(First.PlayerId, Second.PlayerId,
                EngagementLeverage.Neutral, new SimulationTick(4))]
            }));
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(match, new SimulationTick(3), players, null,
            contact with
            {
                Engagements = [new EngagementSnapshot(new PlayerId(9), Second.PlayerId,
                EngagementLeverage.Neutral, new SimulationTick(0))]
            }));
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(match, new SimulationTick(3), players, null,
            contact with { Diagnostics = contact.Diagnostics!.Value with { LastClosingSpeedMetersPerSecond = -1 } }));
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(match, new SimulationTick(3), players, null,
            contact with { Diagnostics = contact.Diagnostics!.Value with { RepState = (ContactRepState)9 } }));

        var downed = new ContactSnapshot(
            [new PlayerContactSnapshot(First.PlayerId, ContactStatus.Downed, 0)], [])
        {
            Diagnostics = new ContactDiagnostics(ContactRepState.Live, null, TackleOutcome.None, TackleReason.None,
                0, null, FumbleReason.None, null, null, ContestOutcome.None)
        };
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(match, new SimulationTick(3), players, null, downed));
    }
}

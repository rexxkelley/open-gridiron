// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using Xunit;

namespace OpenGridiron.Tests.Contracts;

public sealed class CommandContractTests
{
    private static readonly MatchId Match = new(1);
    private static readonly ControllerId Controller = new(2);
    private static readonly PlayerId Player = new(3);
    private static readonly SimulationTick CurrentTick = new(10);
    private static readonly PlayerControl Control = new(Player, Controller);
    private static readonly CommandEnvelope Command = new(
        ContractVersion.Current, Match, Controller, 12, new SimulationTick(11), Player, new(0.5f, 0, false));

    [Fact]
    public void Admission_NormalizesFiniteAxesAndPreservesMetadata()
    {
        CommandEnvelope command = Command with { Intent = new(float.MaxValue, -5, true) };
        Assert.True(Admit(command, out CommandEnvelope normalized).IsScheduled);
        Assert.Equal(Command with { Intent = new(1, -1, true) }, normalized);
        Assert.True(Admit(Command with { Intent = new(-0.0f, 0.25f, false) }, out normalized).IsScheduled);
        Assert.Equal(0, BitConverter.SingleToInt32Bits(normalized.Intent.Longitudinal));
        Assert.Equal(0.25f, normalized.Intent.Lateral);
    }

    [Fact]
    public void Admission_EnforcesVersionIdentitySequenceAndWindow()
    {
        AssertRejected(default, CommandRejection.Malformed);
        AssertRejected(Command with { Sequence = 0 }, CommandRejection.Malformed);
        AssertRejected(Command with { ControllerId = default }, CommandRejection.Malformed);
        AssertRejected(Command with { SchemaVersion = 2 }, CommandRejection.UnsupportedVersion);
        AssertRejected(Command with { MatchId = new MatchId(2) }, CommandRejection.WrongMatch);
        AssertRejected(Command with { ControllerId = new ControllerId(4) }, CommandRejection.UnauthorizedController);
        AssertRejected(Command with { Sequence = 11 }, CommandRejection.NonIncreasingSequence);
        AssertRejected(Command with { IntendedTick = CurrentTick }, CommandRejection.StaleTick);
        AssertRejected(Command with { IntendedTick = new SimulationTick(19) }, CommandRejection.FutureTick);
        Assert.True(Admit(Command with { IntendedTick = new SimulationTick(18) }, out _).IsScheduled);
        Assert.False(default(CommandReceipt).IsScheduled);
    }

    [Theory]
    [InlineData(float.NaN, 0)]
    [InlineData(0, float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity, 0)]
    public void Admission_RejectsNonfiniteInputs(float longitudinal, float lateral)
    {
        AssertRejected(Command with { Intent = new(longitudinal, lateral, false) }, CommandRejection.NonfiniteIntent);
    }

    [Fact]
    public void Admission_RejectsUnknownAndUnownedPlayers()
    {
        Assert.Equal(CommandRejection.UnknownPlayer, Admit(Command with { PlayerId = new PlayerId(9) }, out _).Rejection);
        Assert.Equal(CommandRejection.UnknownPlayer,
            CommandValidation.ValidateAdmission(Command, Match, CurrentTick, Controller, 11, null, out _).Rejection);
        Assert.Equal(CommandRejection.UnauthorizedController,
            CommandValidation.ValidateAdmission(Command, Match, CurrentTick, Controller, 11, Control with { ControllerId = null }, out _).Rejection);
    }

    [Fact]
    public void Execution_RechecksTickControlAndPhaseAfterAdmission()
    {
        Assert.True(Admit(Command, out CommandEnvelope scheduled).IsScheduled);
        Assert.Equal(CommandRejection.None, CommandValidation.ValidateExecution(scheduled, Match, scheduled.IntendedTick, Control, true));
        Assert.Equal(CommandRejection.WrongExecutionTick, CommandValidation.ValidateExecution(scheduled, Match, CurrentTick, Control, true));
        Assert.Equal(CommandRejection.UnknownPlayer, CommandValidation.ValidateExecution(scheduled, Match, scheduled.IntendedTick, null, true));
        Assert.Equal(CommandRejection.UnauthorizedController,
            CommandValidation.ValidateExecution(scheduled, Match, scheduled.IntendedTick, Control with { ControllerId = new ControllerId(4) }, true));
        Assert.Equal(CommandRejection.DisallowedPhase, CommandValidation.ValidateExecution(scheduled, Match, scheduled.IntendedTick, Control, false));
    }

    [Fact]
    public void Execution_RejectsMalformedReplayInputsWithoutClamping()
    {
        Assert.Equal(CommandRejection.WrongMatch, CommandValidation.ValidateExecution(
            Command, new MatchId(7), Command.IntendedTick, Control, true));
        Assert.Equal(CommandRejection.Malformed, CommandValidation.ValidateExecution(
            Command with { Intent = new(1.1f, 0, false) }, Match, Command.IntendedTick, Control, true));
        Assert.Equal(CommandRejection.NonfiniteIntent, CommandValidation.ValidateExecution(
            Command with { Intent = new(0, float.NaN, false) }, Match, Command.IntendedTick, Control, true));
    }

    [Fact]
    public void Admission_DoesNotOverflowAtLastRepresentableTick()
    {
        CommandEnvelope last = Command with { IntendedTick = new SimulationTick(long.MaxValue) };
        Assert.True(CommandValidation.ValidateAdmission(
            last, Match, new SimulationTick(long.MaxValue - 1), Controller, 11, Control, out _).IsScheduled);
    }

    private static CommandReceipt Admit(CommandEnvelope command, out CommandEnvelope scheduled) =>
        CommandValidation.ValidateAdmission(command, Match, CurrentTick, Controller, 11, Control, out scheduled);

    private static void AssertRejected(CommandEnvelope command, CommandRejection rejection)
    {
        CommandReceipt result = Admit(command, out CommandEnvelope scheduled);
        Assert.False(result.IsScheduled);
        Assert.Equal(rejection, result.Rejection);
        Assert.Equal(default, scheduled);
    }
}

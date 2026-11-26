// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Kernel;

public sealed class MatchRunnerCommandAdmissionTests
{
    private static readonly long[] ExpectedPlayerOrderSequences = [6L, 5L];
    [Fact]
    public void Submit_SchedulesCanonicalCommandWithoutAdvancing()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();
        CommandEnvelope command = MatchRunnerScenario.Command(
            sequence: 1, intendedTick: 1, longitudinal: 0.25f, lateral: -0.5f);

        CommandReceipt receipt = match.Submit(new ControllerId(1), command);

        Assert.True(receipt.IsScheduled);
        Assert.Equal(CommandRejection.None, receipt.Rejection);
        Assert.Equal(0L, match.Snapshot.Tick.Value);

        KernelDiagnostics scheduled = match.GetDiagnostics();
        Assert.Equal(1L, scheduled.ScheduledCommands);
        Assert.Equal(1, scheduled.PendingCommands);
        Assert.Equal(0L, scheduled.RejectedSubmissions);

        StepResult result = match.AdvanceOneTick();
        CommandEnvelope applied = Assert.Single(result.AppliedCommands);
        Assert.Equal(command, applied);

        KernelDiagnostics committed = match.GetDiagnostics();
        Assert.Equal(0, committed.PendingCommands);
        Assert.Equal(1L, committed.AppliedCommands);
        Assert.Single(result.Events);
    }

    [Fact]
    public void Submit_ClampsFiniteAxesAndKeepsSprintRequest()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();

        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 1, longitudinal: 4f, lateral: -3f, sprint: true)).IsScheduled);

        StepResult result = match.AdvanceOneTick();
        CommandEnvelope applied = Assert.Single(result.AppliedCommands);

        Assert.Equal(new MoveIntent(1f, -1f, true), applied.Intent);
        PlayerSnapshot player = Assert.Single(result.Snapshot.Players);
        MatchRunnerScenario.AssertClose(1f, player.VelocityMetersPerSecond.Length());
    }

    [Fact]
    public void Submit_RejectsInvalidEnvelopesWithoutMutatingState()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();
        string initialHash = match.ComputeStateHash();
        CommandEnvelope valid = MatchRunnerScenario.Command(sequence: 1, intendedTick: 1);

        MatchRunnerScenario.AssertRejected(match.Submit(new ControllerId(1), default), CommandRejection.Malformed);
        MatchRunnerScenario.AssertRejected(
            match.Submit(new ControllerId(1), valid with { Sequence = 0 }), CommandRejection.Malformed);
        MatchRunnerScenario.AssertRejected(
            match.Submit(new ControllerId(1), valid with { SchemaVersion = 2 }), CommandRejection.UnsupportedVersion);
        MatchRunnerScenario.AssertRejected(
            match.Submit(new ControllerId(1), valid with { MatchId = new MatchId(2) }), CommandRejection.WrongMatch);
        MatchRunnerScenario.AssertRejected(
            match.Submit(new ControllerId(1), valid with { ControllerId = new ControllerId(2) }),
            CommandRejection.UnauthorizedController);
        MatchRunnerScenario.AssertRejected(
            match.Submit(new ControllerId(1), valid with { IntendedTick = new SimulationTick(0) }),
            CommandRejection.StaleTick);
        MatchRunnerScenario.AssertRejected(
            match.Submit(new ControllerId(1), valid with { IntendedTick = new SimulationTick(9) }),
            CommandRejection.FutureTick);
        MatchRunnerScenario.AssertRejected(
            match.Submit(new ControllerId(1), valid with { PlayerId = new PlayerId(2) }),
            CommandRejection.UnknownPlayer);
        MatchRunnerScenario.AssertRejected(
            match.Submit(new ControllerId(1), valid with { Intent = new MoveIntent(float.NaN, 0, false) }),
            CommandRejection.NonfiniteIntent);

        KernelDiagnostics diagnostics = match.GetDiagnostics();
        Assert.Equal(9L, diagnostics.RejectedSubmissions);
        Assert.Equal(0, diagnostics.PendingCommands);
        Assert.Equal(0L, diagnostics.ScheduledCommands);
        Assert.Equal(initialHash, match.ComputeStateHash());

        // Rejections consume neither a sequence nor a queue slot.
        Assert.True(match.Submit(new ControllerId(1), valid).IsScheduled);
    }

    [Fact]
    public void Submit_RejectsRepeatedAndDecreasingSequences()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();

        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 5, intendedTick: 1)).IsScheduled);
        MatchRunnerScenario.AssertRejected(
            match.Submit(new ControllerId(1), MatchRunnerScenario.Command(sequence: 5, intendedTick: 2)),
            CommandRejection.NonIncreasingSequence);
        MatchRunnerScenario.AssertRejected(
            match.Submit(new ControllerId(1), MatchRunnerScenario.Command(sequence: 4, intendedTick: 1)),
            CommandRejection.NonIncreasingSequence);
        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 6, intendedTick: 1)).IsScheduled);
    }

    [Fact]
    public void Submit_SharesSequenceWatermarkAcrossTargetsForOneController()
    {
        using MatchRunner match = MatchRunnerScenario.SharedControllerMatch();

        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 3, intendedTick: 1, player: 1)).IsScheduled);
        MatchRunnerScenario.AssertRejected(
            match.Submit(new ControllerId(1), MatchRunnerScenario.Command(sequence: 2, intendedTick: 1, player: 2)),
            CommandRejection.NonIncreasingSequence);
        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 4, intendedTick: 1, player: 2)).IsScheduled);

        StepResult result = match.AdvanceOneTick();
        Assert.Equal(2, result.AppliedCommands.Count);
        Assert.Equal(Enumerable.Range(1, 2), result.AppliedCommands.Select(command => command.PlayerId.Value));
        Assert.Equal(2, result.Events.Count);
    }

    [Fact]
    public void Supersede_NewestSequenceWinsWithinOneTick()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();

        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 1, intendedTick: 1, longitudinal: 1f, lateral: 0f)).IsScheduled);
        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 2, intendedTick: 1, longitudinal: 0f, lateral: 1f)).IsScheduled);

        Assert.Equal(1L, match.GetDiagnostics().SupersededCommands);
        Assert.Equal(1, match.GetDiagnostics().PendingCommands);

        StepResult result = match.AdvanceOneTick();
        CommandEnvelope applied = Assert.Single(result.AppliedCommands);
        Assert.Equal(2L, applied.Sequence);
        Assert.Equal(new MoveIntent(0f, 1f, false), applied.Intent);
        Assert.Single(result.Events);

        PlayerSnapshot player = Assert.Single(result.Snapshot.Players);
        MatchRunnerScenario.AssertClose(1f, player.VelocityMetersPerSecond.Y);
        Assert.Equal(1L, match.GetDiagnostics().AppliedCommands);
    }

    [Fact]
    public void Commands_ApplyInPlayerIdOrderRegardlessOfSubmissionOrder()
    {
        using MatchRunner match = MatchRunnerScenario.SharedControllerMatch();

        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 5, intendedTick: 1, player: 2)).IsScheduled);
        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 6, intendedTick: 1, player: 1)).IsScheduled);

        StepResult result = match.AdvanceOneTick();

        Assert.Equal(Enumerable.Range(1, 2), result.AppliedCommands.Select(command => command.PlayerId.Value));
        Assert.Equal(ExpectedPlayerOrderSequences, result.AppliedCommands.Select(command => command.Sequence));
        Assert.Equal(Enumerable.Range(0, 2), result.Events.Select(simulationEvent => simulationEvent.Ordinal));
        Assert.Equal(Enumerable.Range(1, 2), result.Events.Select(simulationEvent => simulationEvent.PlayerId.Value));
    }

    [Fact]
    public void RejectedSubmissions_DoNotChangeCommittedOutput()
    {
        ReplayMetadata metadata = MatchRunnerScenario.Metadata(seed: 7);

        using MatchRunner clean = MatchRunner.CreateDrill(metadata);
        using MatchRunner noisy = MatchRunner.CreateDrill(metadata);

        for (int tick = 1; tick <= 20; tick++)
        {
            CommandEnvelope command = ScriptCommand(tick);
            Assert.True(clean.Submit(new ControllerId(1), command).IsScheduled);

            // Rejections at the head of each tick must not consume the controller's sequence.
            MatchRunnerScenario.AssertRejected(
                noisy.Submit(new ControllerId(1),
                    MatchRunnerScenario.Command(sequence: 1000 + tick, intendedTick: tick, player: 2)),
                CommandRejection.UnknownPlayer);
            MatchRunnerScenario.AssertRejected(
                noisy.Submit(new ControllerId(1),
                    MatchRunnerScenario.Command(sequence: 2000 + tick, intendedTick: tick, longitudinal: float.NaN)),
                CommandRejection.NonfiniteIntent);
            Assert.True(noisy.Submit(new ControllerId(1), command).IsScheduled);

            StepResult expected = clean.AdvanceOneTick();
            StepResult actual = noisy.AdvanceOneTick();

            Assert.Equal(expected.Snapshot.Players, actual.Snapshot.Players);
            Assert.Equal(expected.Events, actual.Events);
            Assert.Equal(expected.AppliedCommands, actual.AppliedCommands);
            Assert.Equal(clean.ComputeStateHash(), noisy.ComputeStateHash());
        }

        Assert.Equal(40L, noisy.GetDiagnostics().RejectedSubmissions);
    }

    [Fact]
    public void Snapshot_IsImmutableAndEarlierResultsAreRetained()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();
        StepResult first = match.AdvanceOneTick();
        Vector3 firstPosition = first.Snapshot.Players[0].PositionMeters;

        IList<PlayerSnapshot> players = Assert.IsAssignableFrom<IList<PlayerSnapshot>>(first.Snapshot.Players);
        Assert.Throws<NotSupportedException>(() => players.Add(first.Snapshot.Players[0]));
        Assert.Throws<NotSupportedException>(players.Clear);

        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 1, intendedTick: 2)).IsScheduled);
        match.AdvanceTicks(10);

        Assert.Equal(1L, first.Snapshot.Tick.Value);
        Assert.Equal(firstPosition, first.Snapshot.Players[0].PositionMeters);
        Assert.Equal(11L, match.Snapshot.Tick.Value);
        Assert.NotEqual(firstPosition, match.Snapshot.Players[0].PositionMeters);
    }

    private static CommandEnvelope ScriptCommand(int tick) => MatchRunnerScenario.Command(
        sequence: tick,
        intendedTick: tick,
        longitudinal: tick % 3 == 0 ? 0f : 1f,
        lateral: tick % 4 == 0 ? 0.5f : 0f,
        sprint: tick % 2 == 0);
}

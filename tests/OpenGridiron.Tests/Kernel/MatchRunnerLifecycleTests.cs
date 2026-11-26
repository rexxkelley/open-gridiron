// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Kernel;

public sealed class MatchRunnerLifecycleTests
{
    [Fact]
    public void KernelConstants_PinCompatibilityIdentifiers()
    {
        Assert.Equal("splitmix64-v1", MatchRunner.RandomAlgorithmId);
        Assert.Equal("m0-04-drill-v1", MatchRunner.BackendId);
        Assert.Equal("m0-04-movement-v1", MatchRunner.RulesId);
        Assert.Equal(256, MatchRunner.MaximumBatchTicks);
    }

    [Fact]
    public void CreateDrill_InitializesExplicitBindingAtTickZero()
    {
        ReplayMetadata metadata = MatchRunnerScenario.Metadata();
        using MatchRunner match = MatchRunner.CreateDrill(metadata);

        Assert.Equal(metadata, match.Metadata);
        Assert.Equal(metadata.MatchId, match.Snapshot.MatchId);
        Assert.Equal(metadata.Configuration, match.Configuration);
        Assert.Equal(0L, match.Snapshot.Tick.Value);

        PlayerSnapshot player = Assert.Single(match.Snapshot.Players);
        Assert.Equal(1, player.PlayerId.Value);
        Assert.Equal(1, player.EntityId.Value);
        Assert.Equal(1, player.TeamId.Value);
        Assert.Equal(0f, player.PositionMeters.Z);
        Assert.True(float.IsFinite(player.PositionMeters.X), "Drill pose X must be finite.");
        Assert.True(float.IsFinite(player.PositionMeters.Y), "Drill pose Y must be finite.");
        Assert.Equal(Vector3.Zero, player.VelocityMetersPerSecond);
        Assert.Equal(0d, player.HeadingRadians);

        KernelDiagnostics diagnostics = match.GetDiagnostics();
        Assert.Equal(0L, diagnostics.Tick.Value);
        Assert.Equal(0d, diagnostics.ElapsedSeconds);
        Assert.Equal(1, diagnostics.EntityCount);
        Assert.Equal(0, diagnostics.PendingCommands);
        Assert.Equal(0L, diagnostics.ScheduledCommands);
        Assert.Equal(0L, diagnostics.RejectedSubmissions);
        Assert.Equal(0L, diagnostics.ReplayTicks);
        Assert.True(diagnostics.CommandBufferCapacity > 0);
        Assert.Matches("^[0-9a-f]{64}$", match.ComputeStateHash());
    }

    [Fact]
    public void CreateDrill_UsesProvidedMetadataIdentityAndTickRate()
    {
        var configuration = new SimulationConfiguration(
            SimulationConfiguration.CurrentSchemaVersion, 30, FieldDimensions.Reference);
        ReplayMetadata metadata = MatchRunnerScenario.Metadata(
            configuration: configuration, matchId: new MatchId(7));
        using MatchRunner match = MatchRunner.CreateDrill(metadata);

        Assert.Equal(7, match.Snapshot.MatchId.Value);
        Assert.Equal(30, match.Configuration.TickRateHz);

        CommandEnvelope command = MatchRunnerScenario.Command(
            sequence: 1, intendedTick: 1, matchId: new MatchId(7));
        Assert.True(match.Submit(new ControllerId(1), command).IsScheduled);
        MatchRunnerScenario.AssertRejected(
            match.Submit(new ControllerId(1), command with { Sequence = 2, MatchId = new MatchId(8) }),
            CommandRejection.WrongMatch);

        match.AdvanceTicks(30);
        Assert.Equal(30L, match.Snapshot.Tick.Value);
        Assert.Equal(0L, match.GetDiagnostics().PendingCommands);
        MatchRunnerScenario.AssertClose(1d, match.GetDiagnostics().ElapsedSeconds);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(11)]
    [InlineData(22)]
    public void CreateDrill_AcceptsSupportedPlayerCounts(int playerCount)
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill(playerCount);

        Assert.Equal(playerCount, match.Snapshot.Players.Count);
        Assert.Equal(playerCount, match.GetDiagnostics().EntityCount);

        StepResult result = match.AdvanceOneTick();
        Assert.Equal(1L, result.Snapshot.Tick.Value);
        Assert.Equal(1L, match.Snapshot.Tick.Value);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(23)]
    public void CreateDrill_RejectsUnsupportedPlayerCounts(int playerCount)
    {
        Assert.ThrowsAny<ArgumentException>(() =>
        {
            using MatchRunner unexpected = MatchRunner.CreateDrill(MatchRunnerScenario.Metadata(), playerCount);
            Assert.Equal(playerCount, unexpected.Snapshot.Players.Count);
            Assert.Fail("Expected CreateDrill to reject an unsupported player count.");
        });
    }

    [Fact]
    public void CreateDrill_TwentyTwoPlayersAssignDistinctIdentitiesAndTwoTeams()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill(22);

        Assert.Equal(Enumerable.Range(1, 22), match.Snapshot.Players.Select(player => player.PlayerId.Value));
        Assert.Equal(Enumerable.Range(1, 22), match.Snapshot.Players.Select(player => player.EntityId.Value));

        var teams = match.Snapshot.Players.GroupBy(player => player.TeamId.Value).ToArray();
        Assert.Equal(2, teams.Length);
        Assert.All(teams, team => Assert.Equal(11, team.Count()));

        // The drill's binding is documented as individual per player: controller N drives player N.
        foreach (PlayerSnapshot player in match.Snapshot.Players)
        {
            CommandEnvelope command = MatchRunnerScenario.Command(
                sequence: 1,
                intendedTick: 1,
                player: player.PlayerId.Value,
                controller: player.PlayerId.Value);
            Assert.True(
                match.Submit(new ControllerId(player.PlayerId.Value), command).IsScheduled,
                $"Expected individual controller {player.PlayerId.Value} for player {player.PlayerId.Value}.");
        }

        Assert.Equal(22, match.GetDiagnostics().PendingCommands);

        StepResult step = match.AdvanceOneTick();
        Assert.Equal(Enumerable.Range(1, 22), step.AppliedCommands.Select(command => command.PlayerId.Value));
        Assert.Equal(Enumerable.Range(0, 22), step.Events.Select(simulationEvent => simulationEvent.Ordinal));
        Assert.All(
            step.Events,
            simulationEvent => Assert.Equal(SimulationEventKind.MovementIntentApplied, simulationEvent.Kind));
    }

    [Fact]
    public void Constructor_AcceptsInitializedPlayersAndBindings()
    {
        using MatchRunner match = new(
            MatchRunnerScenario.Metadata(),
            [MatchRunnerScenario.NewPlayer(1, new ControllerId(1), x: 1f), MatchRunnerScenario.NewPlayer(2, null, x: -2f)]);

        Assert.Equal(2, match.Snapshot.Players.Count);
        Assert.Equal(1f, match.Snapshot.Players[0].PositionMeters.X);
        Assert.Equal(-2f, match.Snapshot.Players[1].PositionMeters.X);

        Assert.True(match.Submit(new ControllerId(1), MatchRunnerScenario.Command(player: 1)).IsScheduled);
        StepResult step = match.AdvanceOneTick();

        CommandEnvelope applied = Assert.Single(step.AppliedCommands);
        Assert.Equal(1, applied.PlayerId.Value);
        Assert.Equal(-2f, step.Snapshot.Players[1].PositionMeters.X);
        Assert.Equal(Vector3.Zero, step.Snapshot.Players[1].VelocityMetersPerSecond);
    }

    [Fact]
    public void InterfaceRunner_AdvancesExactlyOneCommittedTick()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();
        long publishedAtStart = match.GetDiagnostics().SnapshotsPublished;

        StepResult result = ((IMatchRunner)match).AdvanceOneTick();

        Assert.Equal(1L, result.Snapshot.Tick.Value);
        Assert.Equal(result.Snapshot.Tick, match.Snapshot.Tick);
        Assert.Equal(publishedAtStart + 1, match.GetDiagnostics().SnapshotsPublished);
        Assert.Empty(result.Events);
        Assert.Empty(result.AppliedCommands);
    }

    [Fact]
    public void AdvanceTicks_ZeroCommitsNothing()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();
        long publishedAtStart = match.GetDiagnostics().SnapshotsPublished;

        IReadOnlyList<StepResult> results = match.AdvanceTicks(0);

        Assert.Empty(results);
        Assert.Equal(0L, match.Snapshot.Tick.Value);
        Assert.Equal(publishedAtStart, match.GetDiagnostics().SnapshotsPublished);
    }

    [Fact]
    public void AdvanceTicks_CommitsMaximumBatchInAscendingTickOrder()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();
        long publishedAtStart = match.GetDiagnostics().SnapshotsPublished;

        IReadOnlyList<StepResult> results = match.AdvanceTicks(MatchRunner.MaximumBatchTicks);

        Assert.Equal(MatchRunner.MaximumBatchTicks, results.Count);
        Assert.Equal(Enumerable.Range(1, MatchRunner.MaximumBatchTicks),
            results.Select(result => (int)result.Snapshot.Tick.Value));
        Assert.Equal((long)MatchRunner.MaximumBatchTicks, match.Snapshot.Tick.Value);
        Assert.Equal(publishedAtStart + MatchRunner.MaximumBatchTicks,
            match.GetDiagnostics().SnapshotsPublished);
    }

    [Fact]
    public void AdvanceTicks_RejectsBatchSizesOutsideSupportedRange()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();
        long publishedAtStart = match.GetDiagnostics().SnapshotsPublished;

        Assert.ThrowsAny<ArgumentException>(() => match.AdvanceTicks(-1));
        Assert.ThrowsAny<ArgumentException>(() => match.AdvanceTicks(MatchRunner.MaximumBatchTicks + 1));

        Assert.Equal(0L, match.Snapshot.Tick.Value);
        Assert.Equal(publishedAtStart, match.GetDiagnostics().SnapshotsPublished);
    }

    [Fact]
    public void Dispose_KeepsReadableProjectionAndRejectsMutation()
    {
        MatchRunner match = MatchRunnerScenario.CreateDrill();
        match.AdvanceOneTick();
        MatchSnapshot snapshot = match.Snapshot;
        SimulationConfiguration configuration = match.Configuration;

        match.Dispose();

        Assert.Same(snapshot, match.Snapshot);
        Assert.Same(configuration, match.Configuration);
        Assert.Throws<ObjectDisposedException>(() => { match.AdvanceOneTick(); });
        Assert.Throws<ObjectDisposedException>(() => { match.AdvanceTicks(1); });
        Assert.Throws<ObjectDisposedException>(() => { match.AdvanceReplayTick(Array.Empty<CommandEnvelope>()); });
        Assert.Throws<ObjectDisposedException>(
            () => { match.Submit(new ControllerId(1), MatchRunnerScenario.Command(sequence: 2, intendedTick: 2)); });
    }

    [Fact]
    public void Dispose_IsIdempotentAndNewRunnerProvidesTickZeroReset()
    {
        ReplayMetadata metadata = MatchRunnerScenario.Metadata();

        using (MatchRunner first = MatchRunner.CreateDrill(metadata))
        {
            string initialHash = first.ComputeStateHash();
            first.AdvanceTicks(5);
            first.Dispose();
            first.Dispose();

            Assert.Equal(5L, first.Snapshot.Tick.Value);

            using MatchRunner reset = MatchRunner.CreateDrill(metadata);
            Assert.Equal(0L, reset.Snapshot.Tick.Value);
            Assert.Equal(initialHash, reset.ComputeStateHash());
            Assert.Equal(1L, reset.GetDiagnostics().SnapshotsPublished);
        }
    }
}

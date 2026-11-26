// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Kernel;

public sealed class MatchRunnerDeterminismTests
{
    [Fact]
    public void StateHash_IsLowercaseSha256()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();

        string hash = match.ComputeStateHash();

        Assert.Equal(64, hash.Length);
        Assert.Matches("^[0-9a-f]{64}$", hash);
    }

    [Fact]
    public void StateHash_ChangesWithCommittedTick()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();
        string atZero = match.ComputeStateHash();

        match.AdvanceOneTick();

        Assert.NotEqual(atZero, match.ComputeStateHash());
    }

    [Fact]
    public void RepeatedRuns_ProduceIdenticalCommitsAndCheckpoints()
    {
        ReplayMetadata metadata = MatchRunnerScenario.Metadata(seed: 11);
        using MatchRunner first = MatchRunner.CreateDrill(metadata);
        using MatchRunner second = MatchRunner.CreateDrill(metadata);

        Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());

        for (int tick = 1; tick <= 60; tick++)
        {
            CommandEnvelope command = ScriptCommand(tick);
            Assert.True(first.Submit(new ControllerId(1), command).IsScheduled);
            Assert.True(second.Submit(new ControllerId(1), command).IsScheduled);

            StepResult expected = first.AdvanceOneTick();
            StepResult actual = second.AdvanceOneTick();

            Assert.Equal(expected.Snapshot.Tick, actual.Snapshot.Tick);
            Assert.Equal(expected.Snapshot.Players, actual.Snapshot.Players);
            Assert.Equal(expected.Events, actual.Events);
            Assert.Equal(expected.AppliedCommands, actual.AppliedCommands);
            Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
        }

        Assert.Equal(first.CaptureCheckpoint(), second.CaptureCheckpoint());
    }

    [Fact]
    public void SameSeed_IsRepeatableForEverySeedStreamInput()
    {
        foreach (ulong seed in new ulong[] { 0, 1, 987654321 })
        {
            ReplayMetadata metadata = MatchRunnerScenario.Metadata(seed: seed);
            using MatchRunner first = MatchRunner.CreateDrill(metadata);
            using MatchRunner second = MatchRunner.CreateDrill(metadata);

            first.AdvanceTicks(12);
            second.AdvanceTicks(12);

            Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
            Assert.Equal(first.CaptureCheckpoint(), second.CaptureCheckpoint());
        }
    }

    [Fact]
    public void Checkpoint_EncodesIndependentSeedStreams()
    {
        using MatchRunner first = MatchRunnerScenario.CreateDrill(seed: 1);
        using MatchRunner second = MatchRunnerScenario.CreateDrill(seed: 2);

        byte[] firstCheckpoint = first.CaptureCheckpoint();
        byte[] secondCheckpoint = second.CaptureCheckpoint();

        Assert.NotEmpty(firstCheckpoint);
        Assert.NotEqual(firstCheckpoint, secondCheckpoint);
    }

    [Fact]
    public void Endurance_HundredThousandTicksKeepBuffersBounded()
    {
        const int totalTicks = 100_000;
        using MatchRunner match = MatchRunnerScenario.CreateDrill();
        int initialCapacity = match.GetDiagnostics().CommandBufferCapacity;
        long publishedAtStart = match.GetDiagnostics().SnapshotsPublished;

        int committed = 0;
        while (committed < totalTicks)
        {
            int batch = Math.Min(MatchRunner.MaximumBatchTicks, totalTicks - committed);
            IReadOnlyList<StepResult> results = match.AdvanceTicks(batch);

            Assert.Equal(batch, results.Count);
            committed += batch;
        }

        KernelDiagnostics diagnostics = match.GetDiagnostics();
        Assert.Equal(totalTicks, (int)match.Snapshot.Tick.Value);
        Assert.Equal(initialCapacity, diagnostics.CommandBufferCapacity);
        Assert.Equal(0, diagnostics.PendingCommands);
        Assert.Equal(0L, diagnostics.ScheduledCommands);
        Assert.Equal(publishedAtStart + totalTicks, diagnostics.SnapshotsPublished);
        Assert.True(diagnostics.CommandBufferCapacity > 0);
        MatchRunnerScenario.AssertClose(totalTicks / 60d, diagnostics.ElapsedSeconds, 1e-6);
        Assert.Matches("^[0-9a-f]{64}$", match.ComputeStateHash());
    }

    private static CommandEnvelope ScriptCommand(int tick) => MatchRunnerScenario.Command(
        sequence: tick,
        intendedTick: tick,
        longitudinal: tick % 3 == 0 ? 0f : 1f,
        lateral: tick % 4 == 0 ? 0.5f : 0f,
        sprint: tick % 2 == 0);
}

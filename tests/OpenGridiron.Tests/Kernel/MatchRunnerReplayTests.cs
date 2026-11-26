// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Kernel;

public sealed class MatchRunnerReplayTests
{
    [Fact]
    public void Replay_FromTickZeroCheckpointAndFreshInstanceMatchLiveRun()
    {
        const int tickCount = 90;
        ReplayMetadata metadata = MatchRunnerScenario.Metadata(seed: 21);
        using MatchRunner live = MatchRunner.CreateDrill(metadata);

        string initialHash = live.ComputeStateHash();
        byte[] initialCheckpoint = live.CaptureCheckpoint();
        var appliedByTick = new List<CommandEnvelope[]>(tickCount);
        var eventsByTick = new List<SimulationEvent[]>(tickCount);
        var hashes = new List<string>(tickCount);

        for (int tick = 1; tick <= tickCount; tick++)
        {
            if (ScriptCommand(tick) is { } command)
            {
                Assert.True(live.Submit(new ControllerId(1), command).IsScheduled);
            }

            if (tick % 7 == 0)
            {
                MatchRunnerScenario.AssertRejected(
                    live.Submit(new ControllerId(1),
                        MatchRunnerScenario.Command(sequence: 1000 + tick, intendedTick: tick - 1)),
                    CommandRejection.StaleTick);
            }

            StepResult result = live.AdvanceOneTick();
            appliedByTick.Add(result.AppliedCommands.ToArray());
            eventsByTick.Add(result.Events.ToArray());
            hashes.Add(live.ComputeStateHash());
        }

        using MatchRunner restored = MatchRunner.RestoreCheckpoint(metadata, initialCheckpoint);
        Assert.Equal(0L, restored.Snapshot.Tick.Value);
        Assert.Equal(initialHash, restored.ComputeStateHash());

        using MatchRunner fresh = MatchRunner.CreateDrill(metadata);

        for (int tick = 1; tick <= tickCount; tick++)
        {
            StepResult restoredStep = restored.AdvanceReplayTick(appliedByTick[tick - 1]);
            StepResult freshStep = fresh.AdvanceReplayTick(appliedByTick[tick - 1]);

            Assert.Equal(tick, (int)restoredStep.Snapshot.Tick.Value);
            Assert.Equal(hashes[tick - 1], restored.ComputeStateHash());
            Assert.Equal(eventsByTick[tick - 1], restoredStep.Events);
            Assert.Equal(hashes[tick - 1], fresh.ComputeStateHash());
            Assert.Equal(eventsByTick[tick - 1], freshStep.Events);
        }

        Assert.Equal(hashes[tickCount - 1], live.ComputeStateHash());
        Assert.Equal(live.CaptureCheckpoint(), restored.CaptureCheckpoint());
        Assert.Equal(live.CaptureCheckpoint(), fresh.CaptureCheckpoint());
        Assert.Equal((long)tickCount, restored.GetDiagnostics().ReplayTicks);
        Assert.Equal((long)tickCount, fresh.GetDiagnostics().ReplayTicks);
        Assert.Equal(0L, live.GetDiagnostics().ReplayTicks);
    }

    [Fact]
    public void Replay_AppliesOutOfOrderTargetTicksInExecutionOrder()
    {
        ReplayMetadata metadata = MatchRunnerScenario.Metadata(seed: 4);
        using MatchRunner live = MatchRunner.CreateDrill(metadata);
        byte[] initialCheckpoint = live.CaptureCheckpoint();

        Assert.True(live.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 1, intendedTick: 2, longitudinal: 0f, lateral: 1f)).IsScheduled);
        Assert.True(live.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 2, intendedTick: 1, longitudinal: 1f, lateral: 0f)).IsScheduled);

        StepResult firstTick = live.AdvanceOneTick();
        string firstHash = live.ComputeStateHash();
        StepResult secondTick = live.AdvanceOneTick();
        string secondHash = live.ComputeStateHash();

        CommandEnvelope firstApplied = Assert.Single(firstTick.AppliedCommands);
        Assert.Equal(2L, firstApplied.Sequence);
        Assert.Equal(1L, firstApplied.IntendedTick.Value);
        MatchRunnerScenario.AssertClose(1f, firstTick.Snapshot.Players[0].VelocityMetersPerSecond.X);

        CommandEnvelope secondApplied = Assert.Single(secondTick.AppliedCommands);
        Assert.Equal(1L, secondApplied.Sequence);
        Assert.Equal(2L, secondApplied.IntendedTick.Value);
        MatchRunnerScenario.AssertClose(1f, secondTick.Snapshot.Players[0].VelocityMetersPerSecond.Y);

        // Replay sees descending sequences in ascending tick order and must accept both winners.
        using MatchRunner replay = MatchRunner.RestoreCheckpoint(metadata, initialCheckpoint);
        replay.AdvanceReplayTick(firstTick.AppliedCommands.ToArray());
        Assert.Equal(firstHash, replay.ComputeStateHash());
        replay.AdvanceReplayTick(secondTick.AppliedCommands.ToArray());
        Assert.Equal(secondHash, replay.ComputeStateHash());
        Assert.Equal(live.CaptureCheckpoint(), replay.CaptureCheckpoint());
    }

    [Fact]
    public void Checkpoint_RestoreThenReplayedSuffixMatchesLiveSuffix()
    {
        const int splitTick = 25;
        const int finalTick = 60;
        ReplayMetadata metadata = MatchRunnerScenario.Metadata(seed: 33);
        using MatchRunner live = MatchRunner.CreateDrill(metadata);

        for (int tick = 1; tick <= splitTick; tick++)
        {
            Assert.True(live.Submit(new ControllerId(1), RequiredScriptCommand(tick)).IsScheduled);
            live.AdvanceOneTick();
        }

        byte[] checkpoint = live.CaptureCheckpoint();
        string checkpointHash = live.ComputeStateHash();
        var appliedByTick = new List<CommandEnvelope[]>(finalTick - splitTick);
        var eventsByTick = new List<SimulationEvent[]>(finalTick - splitTick);
        var hashes = new List<string>(finalTick - splitTick);

        for (int tick = splitTick + 1; tick <= finalTick; tick++)
        {
            Assert.True(live.Submit(new ControllerId(1), RequiredScriptCommand(tick)).IsScheduled);
            StepResult result = live.AdvanceOneTick();
            appliedByTick.Add(result.AppliedCommands.ToArray());
            eventsByTick.Add(result.Events.ToArray());
            hashes.Add(live.ComputeStateHash());
        }

        using MatchRunner restored = MatchRunner.RestoreCheckpoint(metadata, checkpoint);
        Assert.Equal(splitTick, (int)restored.Snapshot.Tick.Value);
        Assert.Equal(checkpointHash, restored.ComputeStateHash());

        for (int tick = splitTick + 1; tick <= finalTick; tick++)
        {
            int index = tick - splitTick - 1;
            StepResult result = restored.AdvanceReplayTick(appliedByTick[index]);
            Assert.Equal(tick, (int)result.Snapshot.Tick.Value);
            Assert.Equal(eventsByTick[index], result.Events);
            Assert.Equal(hashes[index], restored.ComputeStateHash());
        }

        Assert.Equal(live.ComputeStateHash(), restored.ComputeStateHash());
        Assert.Equal(live.CaptureCheckpoint(), restored.CaptureCheckpoint());
    }

    [Fact]
    public void Replay_RejectsNonCanonicalOrMisorderedCommandsWithoutCommitting()
    {
        ReplayMetadata metadata = MatchRunnerScenario.Metadata(seed: 5);
        using MatchRunner live = MatchRunnerScenario.SharedControllerMatch(seed: 5);
        byte[] initialCheckpoint = live.CaptureCheckpoint();
        using MatchRunner replay = MatchRunner.RestoreCheckpoint(metadata, initialCheckpoint);

        CommandEnvelope playerOne = MatchRunnerScenario.Command(sequence: 1, intendedTick: 1, player: 1);
        CommandEnvelope playerTwo = MatchRunnerScenario.Command(sequence: 2, intendedTick: 1, player: 2);

        Assert.ThrowsAny<ArgumentException>(() =>
        {
            replay.AdvanceReplayTick(new[] { playerOne with { Intent = new MoveIntent(1.5f, 0f, false) } });
        });
        Assert.ThrowsAny<ArgumentException>(() =>
        {
            replay.AdvanceReplayTick(new[] { playerOne with { IntendedTick = new SimulationTick(2) } });
        });
        Assert.ThrowsAny<ArgumentException>(() =>
        {
            replay.AdvanceReplayTick(new[] { playerOne with { MatchId = new MatchId(9) } });
        });
        Assert.ThrowsAny<ArgumentException>(() =>
        {
            replay.AdvanceReplayTick(new[] { playerOne with { Sequence = 0 } });
        });
        Assert.ThrowsAny<ArgumentException>(() =>
        {
            replay.AdvanceReplayTick(new[] { playerTwo, playerOne });
        });
        Assert.ThrowsAny<ArgumentException>(() =>
        {
            replay.AdvanceReplayTick(new[] { playerOne, playerOne });
        });

        Assert.Equal(0L, replay.Snapshot.Tick.Value);
        Assert.Equal(0L, replay.GetDiagnostics().ReplayTicks);
        Assert.Equal(initialCheckpoint, replay.CaptureCheckpoint());
    }

    [Fact]
    public void Replay_MixingLiveAndReplayModesIsRejected()
    {
        ReplayMetadata metadata = MatchRunnerScenario.Metadata(seed: 6);

        using (MatchRunner admitted = MatchRunner.CreateDrill(metadata))
        {
            Assert.True(admitted.Submit(new ControllerId(1),
                MatchRunnerScenario.Command(sequence: 1, intendedTick: 1)).IsScheduled);
            Assert.ThrowsAny<InvalidOperationException>(
                () => { admitted.AdvanceReplayTick(Array.Empty<CommandEnvelope>()); });
        }

        using (MatchRunner advanced = MatchRunner.CreateDrill(metadata))
        {
            advanced.AdvanceOneTick();
            Assert.ThrowsAny<InvalidOperationException>(
                () => { advanced.AdvanceReplayTick(Array.Empty<CommandEnvelope>()); });
        }

        using MatchRunner live = MatchRunner.CreateDrill(metadata);
        live.AdvanceOneTick();
        using MatchRunner replayOnly = MatchRunner.RestoreCheckpoint(metadata, live.CaptureCheckpoint());
        Assert.ThrowsAny<InvalidOperationException>(
            () => { replayOnly.Submit(new ControllerId(1), MatchRunnerScenario.Command(sequence: 2, intendedTick: 2)); });
        Assert.ThrowsAny<InvalidOperationException>(() => { replayOnly.AdvanceOneTick(); });
        Assert.ThrowsAny<InvalidOperationException>(() => { replayOnly.AdvanceTicks(1); });

        using MatchRunner replayFirst = MatchRunner.CreateDrill(metadata);
        replayFirst.AdvanceReplayTick(Array.Empty<CommandEnvelope>());
        Assert.ThrowsAny<InvalidOperationException>(
            () => { replayFirst.Submit(new ControllerId(1), MatchRunnerScenario.Command(sequence: 1, intendedTick: 2)); });
    }

    [Fact]
    public void StateHash_ExcludesPendingLiveIngress()
    {
        ReplayMetadata metadata = MatchRunnerScenario.Metadata(seed: 8);
        using MatchRunner withPending = MatchRunner.CreateDrill(metadata);
        using MatchRunner withoutPending = MatchRunner.CreateDrill(metadata);

        withPending.AdvanceOneTick();
        withoutPending.AdvanceOneTick();

        Assert.True(withPending.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 1, intendedTick: 2)).IsScheduled);
        Assert.Equal(1, withPending.GetDiagnostics().PendingCommands);
        Assert.Equal(0, withoutPending.GetDiagnostics().PendingCommands);

        Assert.Equal(withoutPending.ComputeStateHash(), withPending.ComputeStateHash());
    }

    [Fact]
    public void Checkpoint_RestoreRejectsEmptyPayload()
    {
        byte[] empty = Array.Empty<byte>();

        Assert.Throws<InvalidDataException>(() =>
        {
            using MatchRunner unexpected = MatchRunner.RestoreCheckpoint(MatchRunnerScenario.Metadata(), empty);
            Assert.Equal(0L, unexpected.Snapshot.Tick.Value);
            Assert.Fail("Expected RestoreCheckpoint to reject an empty payload.");
        });
    }

    [Fact]
    public void Checkpoint_RestoreRejectsIncompatibleMetadata()
    {
        ReplayMetadata metadata = MatchRunnerScenario.Metadata(seed: 12);
        using MatchRunner match = MatchRunner.CreateDrill(metadata);
        byte[] checkpoint = match.CaptureCheckpoint();

        ReplayMetadata differentMatch = MatchRunnerScenario.Metadata(seed: 12, matchId: new MatchId(2));
        ReplayMetadata differentSeeds = MatchRunnerScenario.Metadata(seed: 13);

        Assert.Throws<InvalidDataException>(() =>
        {
            using MatchRunner unexpected = MatchRunner.RestoreCheckpoint(differentMatch, checkpoint);
            Assert.Equal(0L, unexpected.Snapshot.Tick.Value);
            Assert.Fail("Expected RestoreCheckpoint to reject mismatched match metadata.");
        });
        Assert.Throws<InvalidDataException>(() =>
        {
            using MatchRunner unexpected = MatchRunner.RestoreCheckpoint(differentSeeds, checkpoint);
            Assert.Equal(0L, unexpected.Snapshot.Tick.Value);
            Assert.Fail("Expected RestoreCheckpoint to reject mismatched seed metadata.");
        });
    }

    private static CommandEnvelope? ScriptCommand(int tick) => tick % 5 == 0
        ? null
        : MatchRunnerScenario.Command(
            sequence: tick,
            intendedTick: tick,
            longitudinal: tick % 3 == 0 ? 0f : 1f,
            lateral: tick % 4 == 0 ? -0.5f : 0f,
            sprint: tick % 2 == 0);

    private static CommandEnvelope RequiredScriptCommand(int tick) => ScriptCommand(tick)
        ?? MatchRunnerScenario.Command(sequence: tick, intendedTick: tick, longitudinal: 0f, lateral: 0f);
}

// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Content;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Cli;

internal sealed record ReplayVerdict(
    bool Ok,
    string? Failure,
    long? DivergenceTick,
    int TicksVerified,
    int AppliedCommandCount,
    int EventCount,
    string FinalHash,
    RecordedSnapshot FinalSnapshot,
    RecordingMetadata Metadata,
    int PlayerCount);

internal static class ReplayVerifier
{
    internal static ReplayVerdict Verify(
        string path,
        RecordingDocument recording,
        string buildId,
        string environmentId,
        string? expectedHash,
        ResolvedContentPack? pack)
    {
        RecordingCodec.CheckCompatibility(recording, buildId, environmentId);
        ReplayMetadata metadata = RecordingCodec.ToReplayMetadata(recording);
        byte[] checkpoint = RecordingCodec.ReadCheckpoint(
            path, recording.Initialization.Checkpoint, recording.InitialHash);

        MatchRunner runner;
        try
        {
            runner = MatchRunner.RestoreCheckpoint(metadata, checkpoint);
        }
        catch (InvalidDataException exception)
        {
            throw new CliMalformedInputException(
                $"Recording '{path}' contains a checkpoint this kernel rejects: {exception.Message}", exception);
        }

        using (runner)
        {
            if (pack is not null)
            {
                RequireContentCheckpoint(recording, metadata, pack, runner);
            }

            if (runner.Snapshot.Tick.Value != 0)
            {
                throw new CliMalformedInputException(
                    $"Recording '{path}' checkpoint starts at tick {runner.Snapshot.Tick.Value}; expected zero.");
            }

            if (RecordingComparison.Snapshot(recording.InitialSnapshot, runner.Snapshot, "initial snapshot") is { } initial)
            {
                throw new CliMalformedInputException(
                    $"Recording '{path}' initial snapshot does not match its checkpoint: {initial}");
            }

            int appliedCommands = 0;
            int events = 0;
            for (int index = 0; index < recording.Ticks.Count; index++)
            {
                RecordingTick recordedTick = recording.Ticks[index];
                CommandEnvelope[] commands;
                try
                {
                    commands = recordedTick.AppliedCommands.Select(RecordingComparison.ToCommand).ToArray();
                }
                catch (ArgumentException exception)
                {
                    throw new CliMalformedInputException(
                        $"Recording '{path}' tick {recordedTick.Tick} contains an invalid command: {exception.Message}",
                        exception);
                }

                StepResult actual;
                try
                {
                    actual = runner.AdvanceReplayTick(commands);
                }
                catch (ArgumentException exception)
                {
                    throw new CliMalformedInputException(
                        $"Recording '{path}' tick {recordedTick.Tick} cannot be replayed: {exception.Message}",
                        exception);
                }

                appliedCommands += actual.AppliedCommands.Count;
                events += actual.Events.Count;

                if (RecordingComparison.Commands(recordedTick.AppliedCommands, actual.AppliedCommands) is { } commandFailure)
                {
                    return Divergence(recording, runner, index, recordedTick.Tick, "applied commands", commandFailure,
                        appliedCommands, events);
                }

                if (RecordingComparison.Events(recordedTick.Events, actual.Events) is { } eventFailure)
                {
                    return Divergence(recording, runner, index, recordedTick.Tick, "events", eventFailure,
                        appliedCommands, events);
                }

                if (index == recording.Ticks.Count - 1 &&
                    RecordingComparison.Snapshot(recording.FinalSnapshot, runner.Snapshot, "final snapshot") is { } projectionFailure)
                {
                    return Divergence(recording, runner, index, recordedTick.Tick, "final snapshot", projectionFailure,
                        appliedCommands, events);
                }

                string actualHash = runner.ComputeStateHash();
                if (!string.Equals(actualHash, recordedTick.Hash, StringComparison.Ordinal))
                {
                    return Divergence(recording, runner, index, recordedTick.Tick, "state hash",
                        $"expected {recordedTick.Hash}, actual {actualHash}", appliedCommands, events);
                }
            }

            string finalHash = runner.ComputeStateHash();
            if (RecordingComparison.Snapshot(recording.FinalSnapshot, runner.Snapshot, "final snapshot") is { } snapshotFailure)
            {
                return Divergence(
                    recording, runner, recording.Ticks.Count, recording.FinalSnapshot.Tick, "final snapshot",
                    snapshotFailure, appliedCommands, events);
            }

            if (!string.Equals(finalHash, recording.FinalHash, StringComparison.Ordinal))
            {
                return Divergence(
                    recording, runner, recording.Ticks.Count, recording.FinalSnapshot.Tick, "final hash",
                    $"expected {recording.FinalHash}, actual {finalHash}", appliedCommands, events);
            }

            if (expectedHash is not null && !string.Equals(expectedHash, finalHash, StringComparison.Ordinal))
            {
                return new ReplayVerdict(
                    false,
                    $"Expected final hash {expectedHash}, but this build produced {finalHash} " +
                    $"(recording recorded {recording.FinalHash}).",
                    null,
                    recording.Ticks.Count,
                    appliedCommands,
                    events,
                    finalHash,
                    RecordingConvert.Snapshot(runner.Snapshot),
                    recording.Metadata,
                    recording.Initialization.PlayerCount);
            }

            return new ReplayVerdict(
                true,
                null,
                null,
                recording.Ticks.Count,
                appliedCommands,
                events,
                finalHash,
                RecordingConvert.Snapshot(runner.Snapshot),
                recording.Metadata,
                recording.Initialization.PlayerCount);
        }
    }

    private static void RequireContentCheckpoint(RecordingDocument recording, ReplayMetadata metadata,
        ResolvedContentPack pack, MatchRunner restored)
    {
        if (recording.Initialization.Kind != ContentInput.InitializationKind)
        {
            throw new CliIncompatibleException("The recording was initialized as a synthetic drill.");
        }

        ContentInput.RequireMatch(pack, recording.Initialization.ContentPackId, metadata.ContentSha256,
            metadata.Configuration, recording.Initialization.PlayerCount);
        using MatchRunner expected = ContentDrill.Create(pack, metadata.MatchId, metadata.Seeds,
            metadata.BuildId, metadata.EnvironmentId, metadata.BackendId, metadata.Configuration.PracticeRunoffMeters);
        if (expected.ComputeStateHash() != restored.ComputeStateHash())
        {
            throw new CliIncompatibleException("The recording checkpoint does not match the installed content roster and bindings.");
        }
    }

    private static ReplayVerdict Divergence(
        RecordingDocument recording,
        MatchRunner runner,
        int ticksVerified,
        long tick,
        string area,
        string detail,
        int appliedCommands,
        int events) =>
        new(
            false,
            $"First divergence at tick {tick} ({area}): {detail}",
            tick,
            ticksVerified,
            appliedCommands,
            events,
            runner.ComputeStateHash(),
            RecordingConvert.Snapshot(runner.Snapshot),
            recording.Metadata,
            recording.Initialization.PlayerCount);
}

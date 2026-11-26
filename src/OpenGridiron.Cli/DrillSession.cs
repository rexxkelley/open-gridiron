// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Content;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Cli;

internal sealed record DrillExecution(
    RecordingDocument Recording,
    int AppliedCommandCount,
    int EventCount,
    long FinalTick);

internal static class DrillSession
{
    internal static DrillExecution Run(DrillScenario scenario, string buildId, string environmentId,
        ResolvedContentPack? pack)
    {
        if (pack is null)
        {
            ContentInput.RequireSynthetic(scenario.ContentPackId, scenario.ContentSha256);
        }
        else
        {
            ContentInput.RequireMatch(pack, scenario.ContentPackId, scenario.ContentSha256,
                scenario.Configuration, scenario.PlayerCount);
        }

        using MatchRunner runner = CreateRunner(scenario, buildId, environmentId, pack);
        ReplayMetadata metadata = runner.Metadata;

        string initialHash = runner.ComputeStateHash();
        byte[] checkpoint = runner.CaptureCheckpoint();
        RecordedSnapshot initialSnapshot = RecordingConvert.Snapshot(runner.Snapshot);
        var ticks = new List<RecordingTick>(scenario.Ticks);
        int appliedCommandCount = 0;
        int eventCount = 0;
        int nextInput = 0;

        for (int tick = 1; tick <= scenario.Ticks; tick++)
        {
            long currentTick = tick - 1;
            long maximumLeadTick = currentTick + CommandValidation.MaximumInputLeadTicks;
            while (nextInput < scenario.Inputs.Count && scenario.Inputs[nextInput].Tick <= maximumLeadTick)
            {
                Submit(runner, metadata, scenario.Inputs[nextInput]);
                nextInput++;
            }

            StepResult result;
            try
            {
                result = runner.AdvanceOneTick();
            }
            catch (InvalidOperationException exception)
            {
                throw new CliUsageException($"The drill failed at tick {tick}: {exception.Message}");
            }

            string hash = runner.ComputeStateHash();
            ticks.Add(RecordingConvert.Tick(result, hash));
            appliedCommandCount += result.AppliedCommands.Count;
            eventCount += result.Events.Count;
        }

        if (nextInput != scenario.Inputs.Count)
        {
            throw new CliUsageException(
                $"The drill ended before submitting {scenario.Inputs.Count - nextInput} scenario inputs.");
        }

        string finalHash = ticks.Count == 0 ? initialHash : ticks[^1].Hash;
        var recording = new RecordingDocument
        {
            Format = RecordingCodec.FormatName,
            FormatVersion = RecordingCodec.CurrentFormatVersion,
            Scenario = scenario.Name,
            Metadata = RecordingConvert.Metadata(metadata),
            Initialization = new RecordingInitialization
            {
                Kind = pack is null ? "drill" : ContentInput.InitializationKind,
                PlayerCount = scenario.PlayerCount,
                ContentPackId = scenario.ContentPackId,
                Checkpoint = Convert.ToBase64String(checkpoint)
            },
            InitialHash = initialHash,
            InitialSnapshot = initialSnapshot,
            Ticks = ticks,
            FinalHash = finalHash,
            FinalSnapshot = RecordingConvert.Snapshot(runner.Snapshot)
        };

        return new DrillExecution(recording, appliedCommandCount, eventCount, runner.Snapshot.Tick.Value);
    }

    private static MatchRunner CreateRunner(DrillScenario scenario, string buildId, string environmentId,
        ResolvedContentPack? pack)
    {
        try
        {
            return pack is null
                ? MatchRunner.CreateDrill(scenario.CreateMetadata(buildId, environmentId), scenario.PlayerCount)
                : ContentDrill.Create(pack, new MatchId(scenario.MatchId), scenario.Seeds, buildId, environmentId,
                    scenario.BackendId, scenario.Configuration.PracticeRunoffMeters);
        }
        catch (ArgumentException exception)
        {
            throw new CliUsageException($"Cannot initialize the drill: {exception.Message}");
        }
    }

    private static void Submit(MatchRunner runner, ReplayMetadata metadata, ScheduledInput input)
    {
        var command = new CommandEnvelope(
            ContractVersion.Current,
            metadata.MatchId,
            new ControllerId(input.Controller),
            input.Sequence,
            new SimulationTick(input.Tick),
            new PlayerId(input.Player),
            input.Intent);

        CommandReceipt receipt;
        try
        {
            receipt = runner.Submit(new ControllerId(input.Controller), command);
        }
        catch (InvalidOperationException exception)
        {
            throw new CliUsageException(
                $"Could not submit player {input.Player} tick {input.Tick}: {exception.Message}");
        }

        if (!receipt.IsScheduled)
        {
            throw new CliUsageException(
                $"Scenario input for player {input.Player} at tick {input.Tick} was rejected: {receipt.Rejection}.");
        }
    }
}

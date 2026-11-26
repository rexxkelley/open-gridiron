// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json.Serialization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Cli;

/// <summary>Versioned replay container. The format is separate from the in-memory contracts.</summary>
internal sealed record RecordingDocument
{
    public required string Format { get; init; }
    public required int FormatVersion { get; init; }
    public required string Scenario { get; init; }
    public required RecordingMetadata Metadata { get; init; }
    public required RecordingInitialization Initialization { get; init; }
    public required string InitialHash { get; init; }
    public required RecordedSnapshot InitialSnapshot { get; init; }
    public required List<RecordingTick> Ticks { get; init; }
    public required string FinalHash { get; init; }
    public required RecordedSnapshot FinalSnapshot { get; init; }
}

internal sealed record RecordingMetadata
{
    public required int ContractVersion { get; init; }
    public required int MatchId { get; init; }
    public required RecordingConfiguration Configuration { get; init; }
    public required string ContentSha256 { get; init; }
    public required string RulesId { get; init; }
    public required string BackendId { get; init; }
    public required string BuildId { get; init; }
    public required string EnvironmentId { get; init; }
    public required string RandomAlgorithmId { get; init; }
    public required RecordingSeeds Seeds { get; init; }
}

internal sealed record RecordingConfiguration
{
    public required int SchemaVersion { get; init; }
    public required int TickRateHz { get; init; }
    public required RecordingField Field { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double PracticeRunoffMeters { get; init; }
}

internal sealed record RecordingField
{
    public required double GoalLineDistanceMeters { get; init; }
    public required double EndZoneDepthMeters { get; init; }
    public required double WidthMeters { get; init; }
}

internal sealed record RecordingSeeds
{
    public required ulong Outcomes { get; init; }
    public required ulong Intelligence { get; init; }
    public required ulong WorldGeneration { get; init; }
}

internal sealed record RecordingInitialization
{
    public required string Kind { get; init; }
    public required int PlayerCount { get; init; }
    public required string ContentPackId { get; init; }
    public required string Checkpoint { get; init; }
}

internal sealed record RecordingTick
{
    public required long Tick { get; init; }
    public required List<RecordedCommand> AppliedCommands { get; init; }
    public required List<RecordedEvent> Events { get; init; }
    public required string Hash { get; init; }
}

internal sealed record RecordedCommand
{
    public required int SchemaVersion { get; init; }
    public required int MatchId { get; init; }
    public required int ControllerId { get; init; }
    public required long Sequence { get; init; }
    public required long IntendedTick { get; init; }
    public required int PlayerId { get; init; }
    public required RecordedIntent Intent { get; init; }
}

internal sealed record RecordedIntent
{
    public required float Longitudinal { get; init; }
    public required float Lateral { get; init; }
    public required bool Sprint { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool KeepFacing { get; init; }
}

internal sealed record RecordedEvent
{
    public required long Tick { get; init; }
    public required int Ordinal { get; init; }
    public required string Kind { get; init; }
    public required int PlayerId { get; init; }
}

internal sealed record RecordedSnapshot
{
    public required int MatchId { get; init; }
    public required long Tick { get; init; }
    public required List<RecordedPlayer> Players { get; init; }
}

internal sealed record RecordedPlayer
{
    public required int EntityId { get; init; }
    public required int PlayerId { get; init; }
    public required int TeamId { get; init; }
    public required RecordedVector PositionMeters { get; init; }
    public required RecordedVector VelocityMetersPerSecond { get; init; }
    public required double HeadingRadians { get; init; }
}

internal sealed record RecordedVector
{
    public required float X { get; init; }
    public required float Y { get; init; }
    public required float Z { get; init; }

    internal static RecordedVector From(Vector3 vector) => new() { X = vector.X, Y = vector.Y, Z = vector.Z };
}

internal static class RecordingConvert
{
    internal static RecordingMetadata Metadata(ReplayMetadata metadata) => new()
    {
        ContractVersion = metadata.ContractVersion,
        MatchId = metadata.MatchId.Value,
        Configuration = new RecordingConfiguration
        {
            SchemaVersion = metadata.Configuration.SchemaVersion,
            TickRateHz = metadata.Configuration.TickRateHz,
            PracticeRunoffMeters = metadata.Configuration.PracticeRunoffMeters,
            Field = new RecordingField
            {
                GoalLineDistanceMeters = metadata.Configuration.Field.GoalLineDistanceMeters,
                EndZoneDepthMeters = metadata.Configuration.Field.EndZoneDepthMeters,
                WidthMeters = metadata.Configuration.Field.WidthMeters
            }
        },
        ContentSha256 = metadata.ContentSha256,
        RulesId = metadata.RulesId,
        BackendId = metadata.BackendId,
        BuildId = metadata.BuildId,
        EnvironmentId = metadata.EnvironmentId,
        RandomAlgorithmId = metadata.RandomAlgorithmId,
        Seeds = new RecordingSeeds
        {
            Outcomes = metadata.Seeds.Outcomes,
            Intelligence = metadata.Seeds.Intelligence,
            WorldGeneration = metadata.Seeds.WorldGeneration
        }
    };

    internal static RecordedSnapshot Snapshot(MatchSnapshot snapshot) => new()
    {
        MatchId = snapshot.MatchId.Value,
        Tick = snapshot.Tick.Value,
        Players = snapshot.Players.Select(static player => new RecordedPlayer
        {
            EntityId = player.EntityId.Value,
            PlayerId = player.PlayerId.Value,
            TeamId = player.TeamId.Value,
            PositionMeters = RecordedVector.From(player.PositionMeters),
            VelocityMetersPerSecond = RecordedVector.From(player.VelocityMetersPerSecond),
            HeadingRadians = player.HeadingRadians
        }).ToList()
    };

    internal static RecordedCommand Command(CommandEnvelope command) => new()
    {
        SchemaVersion = command.SchemaVersion,
        MatchId = command.MatchId.Value,
        ControllerId = command.ControllerId.Value,
        Sequence = command.Sequence,
        IntendedTick = command.IntendedTick.Value,
        PlayerId = command.PlayerId.Value,
        Intent = new RecordedIntent
        {
            Longitudinal = command.Intent.Longitudinal,
            Lateral = command.Intent.Lateral,
            Sprint = command.Intent.Sprint,
            KeepFacing = command.Intent.KeepFacing
        }
    };

    internal static RecordedEvent Event(SimulationEvent simulationEvent) => new()
    {
        Tick = simulationEvent.Tick.Value,
        Ordinal = simulationEvent.Ordinal,
        Kind = simulationEvent.Kind.ToString(),
        PlayerId = simulationEvent.PlayerId.Value
    };

    internal static RecordingTick Tick(StepResult result, string hash) => new()
    {
        Tick = result.Snapshot.Tick.Value,
        AppliedCommands = result.AppliedCommands.Select(Command).ToList(),
        Events = result.Events.Select(Event).ToList(),
        Hash = hash
    };
}

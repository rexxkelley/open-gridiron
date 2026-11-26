// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Cli;

internal static class RecordingCodec
{
    internal const string FormatName = "opengridiron.replay";
    internal const int CurrentFormatVersion = 1;
    internal const int MaximumRecordingBytes = 64 * 1024 * 1024;
    internal const int MaximumCheckpointBytes = 4096;
    internal const int MaximumTicks = ScenarioLoader.MaximumTicks;
    internal const int MaximumPlayers = ScenarioLoader.MaximumPlayers;

    internal static RecordingDocument Read(string path)
    {
        byte[] bytes = BoundedFile.Read(path, MaximumRecordingBytes, "recording");
        (string format, int version) = ReadHeader(path, bytes);
        if (format != FormatName)
        {
            throw new CliMalformedInputException(
                $"Recording '{path}' has format '{format}', expected '{FormatName}'.");
        }

        if (version != CurrentFormatVersion)
        {
            throw new CliIncompatibleException(
                $"Recording '{path}' uses unsupported format version {version}; this build supports {CurrentFormatVersion}.");
        }

        RecordingDocument document;
        try
        {
            document = JsonSerializer.Deserialize<RecordingDocument>(bytes, CliJson.InputOptions)
                ?? throw new CliMalformedInputException($"Recording '{path}' contains no document.");
        }
        catch (JsonException exception)
        {
            string location = exception.LineNumber is null
                ? string.Empty
                : $" at line {exception.LineNumber + 1}, byte {exception.BytePositionInLine + 1}";
            throw new CliMalformedInputException(
                $"Malformed recording '{path}'{location}: {exception.Message}", exception);
        }
        catch (NotSupportedException exception)
        {
            throw new CliMalformedInputException(
                $"Recording '{path}' uses an unsupported JSON shape: {exception.Message}", exception);
        }

        ValidateShape(path, document);
        return document;
    }

    internal static byte[] Serialize(RecordingDocument document) =>
        JsonSerializer.SerializeToUtf8Bytes(document, CliJson.InputOptions);

    internal static int Write(string path, RecordingDocument document)
    {
        byte[] bytes = Serialize(document);
        if (bytes.Length > MaximumRecordingBytes)
        {
            throw new CliUsageException(
                $"The recording is {bytes.Length} bytes, exceeding the {MaximumRecordingBytes}-byte limit.");
        }

        BoundedFile.WriteAtomic(path, bytes);
        return bytes.Length;
    }

    internal static byte[] ReadCheckpoint(string path, string checkpoint, string expectedHash)
    {
        if (string.IsNullOrWhiteSpace(checkpoint))
        {
            throw new CliMalformedInputException($"Recording '{path}' is missing its checkpoint.");
        }

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(checkpoint);
        }
        catch (FormatException exception)
        {
            throw new CliMalformedInputException(
                $"Recording '{path}' contains an invalid base64 checkpoint.", exception);
        }

        if (bytes.Length is < 72 or > MaximumCheckpointBytes)
        {
            throw new CliMalformedInputException(
                $"Recording '{path}' contains a checkpoint of {bytes.Length} bytes; expected 72 to {MaximumCheckpointBytes}.");
        }

        string actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (!string.Equals(actual, expectedHash, StringComparison.Ordinal))
        {
            throw new CliMalformedInputException(
                $"Recording '{path}' initial hash does not match its checkpoint. Recorded {expectedHash}, actual {actual}.");
        }

        return bytes;
    }

    internal static ReplayMetadata ToReplayMetadata(RecordingDocument recording)
    {
        RecordingMetadata metadata = recording.Metadata;
        SimulationConfiguration configuration;
        try
        {
            configuration = new SimulationConfiguration(
                metadata.Configuration.SchemaVersion,
                metadata.Configuration.TickRateHz,
                new FieldDimensions(
                    metadata.Configuration.Field.GoalLineDistanceMeters,
                    metadata.Configuration.Field.EndZoneDepthMeters,
                    metadata.Configuration.Field.WidthMeters),
                metadata.Configuration.PracticeRunoffMeters);
        }
        catch (Exception exception) when (exception is ArgumentException or NullReferenceException)
        {
            throw new CliMalformedInputException($"Recording configuration is invalid: {exception.Message}");
        }

        try
        {
            return new ReplayMetadata(
                metadata.ContractVersion,
                new MatchId(metadata.MatchId),
                configuration,
                metadata.ContentSha256,
                metadata.RulesId,
                metadata.BackendId,
                metadata.BuildId,
                metadata.EnvironmentId,
                metadata.RandomAlgorithmId,
                new DeterministicSeeds(metadata.Seeds.Outcomes, metadata.Seeds.Intelligence, metadata.Seeds.WorldGeneration));
        }
        catch (Exception exception) when (exception is ArgumentException or ArgumentOutOfRangeException)
        {
            throw new CliMalformedInputException($"Recording metadata is invalid: {exception.Message}");
        }
    }

    internal static void CheckCompatibility(RecordingDocument recording, string buildId, string environmentId)
    {
        if (recording.FormatVersion != CurrentFormatVersion)
        {
            throw new CliIncompatibleException(
                $"Recording format version {recording.FormatVersion} is not supported; expected {CurrentFormatVersion}.");
        }

        if (recording.Initialization.Kind is not ("drill" or ContentInput.InitializationKind))
        {
            throw new CliIncompatibleException(
                $"Recording initialization kind '{recording.Initialization.Kind}' is not supported.");
        }

        if (recording.Metadata.ContractVersion != ContractVersion.Current)
        {
            throw new CliIncompatibleException(
                $"Recording contract version {recording.Metadata.ContractVersion} is not supported; " +
                $"expected {ContractVersion.Current}.");
        }

        if (recording.Metadata.Configuration.SchemaVersion != SimulationConfiguration.CurrentSchemaVersion)
        {
            throw new CliIncompatibleException(
                $"Recording configuration schema {recording.Metadata.Configuration.SchemaVersion} is not supported; " +
                $"expected {SimulationConfiguration.CurrentSchemaVersion}.");
        }

        if (recording.Initialization.Kind == "drill")
        {
            ContentInput.RequireSynthetic(recording.Initialization.ContentPackId, recording.Metadata.ContentSha256);
        }

        RequireIdentity("rules", recording.Metadata.RulesId, MatchRunner.RulesId);
        if (!MatchRunner.IsSupportedBackend(recording.Metadata.BackendId) ||
            (recording.Metadata.BackendId == MatchRunner.BackendId && recording.Metadata.Configuration.PracticeRunoffMeters != 0))
        {
            throw new CliIncompatibleException(
                $"Recording backend '{recording.Metadata.BackendId}' or its practice configuration is incompatible.");
        }

        RequireIdentity("random algorithm", recording.Metadata.RandomAlgorithmId, MatchRunner.RandomAlgorithmId);
        RequireIdentity("build", recording.Metadata.BuildId, buildId);
        RequireIdentity("environment", recording.Metadata.EnvironmentId, environmentId);
    }

    internal static bool IsCompatible(
        RecordingDocument recording, string buildId, string environmentId, out string? reason)
    {
        try
        {
            CheckCompatibility(recording, buildId, environmentId);
            reason = null;
            return true;
        }
        catch (CliIncompatibleException exception)
        {
            reason = exception.Message;
            return false;
        }
    }

    internal static void ValidateSnapshot(string path, RecordedSnapshot recorded, string label)
    {
        if (recorded is null)
        {
            throw new CliMalformedInputException($"Recording '{path}' is missing its {label}.");
        }

        if (recorded.MatchId <= 0 || recorded.Tick < 0 || recorded.Players is null ||
            recorded.Players.Count is < 1 or > MaximumPlayers)
        {
            throw new CliMalformedInputException($"Recording '{path}' has an invalid {label} header.");
        }

        var players = new List<PlayerSnapshot>(recorded.Players.Count);
        var entityIds = new HashSet<int>();
        int lastPlayerId = 0;
        foreach (RecordedPlayer player in recorded.Players)
        {
            if (player is null || player.PositionMeters is null || player.VelocityMetersPerSecond is null ||
                !float.IsFinite(player.PositionMeters.X) || !float.IsFinite(player.PositionMeters.Y) ||
                !float.IsFinite(player.PositionMeters.Z) || !float.IsFinite(player.VelocityMetersPerSecond.X) ||
                !float.IsFinite(player.VelocityMetersPerSecond.Y) || !float.IsFinite(player.VelocityMetersPerSecond.Z) ||
                !double.IsFinite(player.HeadingRadians))
            {
                throw new CliMalformedInputException($"Recording '{path}' has a non-finite {label} player value.");
            }

            if (player.PlayerId <= lastPlayerId || !entityIds.Add(player.EntityId))
            {
                throw new CliMalformedInputException(
                    $"Recording '{path}' {label} players must be ordered by player ID with unique entity IDs.");
            }

            lastPlayerId = player.PlayerId;
            try
            {
                players.Add(new PlayerSnapshot(
                    new EntityId(player.EntityId),
                    new PlayerId(player.PlayerId),
                    new TeamId(player.TeamId),
                    new Vector3(player.PositionMeters.X, player.PositionMeters.Y, player.PositionMeters.Z),
                    new Vector3(
                        player.VelocityMetersPerSecond.X,
                        player.VelocityMetersPerSecond.Y,
                        player.VelocityMetersPerSecond.Z),
                    player.HeadingRadians));
            }
            catch (ArgumentException exception)
            {
                throw new CliMalformedInputException(
                    $"Recording '{path}' has an invalid {label} player {player.PlayerId}: {exception.Message}", exception);
            }
        }

        try
        {
            _ = new MatchSnapshot(new MatchId(recorded.MatchId), new SimulationTick(recorded.Tick), players);
        }
        catch (ArgumentException exception)
        {
            throw new CliMalformedInputException(
                $"Recording '{path}' has an invalid {label} snapshot: {exception.Message}", exception);
        }
    }

    private static (string Format, int Version) ReadHeader(string path, byte[] bytes)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("format", out JsonElement format) ||
                format.ValueKind != JsonValueKind.String ||
                !document.RootElement.TryGetProperty("formatVersion", out JsonElement version) ||
                version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out int versionValue))
            {
                throw new CliMalformedInputException(
                    $"Recording '{path}' must declare string 'format' and integer 'formatVersion'.");
            }

            return (format.GetString() ?? string.Empty, versionValue);
        }
        catch (JsonException exception)
        {
            throw new CliMalformedInputException(
                $"Malformed recording '{path}': {exception.Message}", exception);
        }
    }

    private static void ValidateShape(string path, RecordingDocument document)
    {
        if (document.Format != FormatName || document.FormatVersion != CurrentFormatVersion)
        {
            throw new CliMalformedInputException(
                $"Recording '{path}' header changed between the format probe and full read.");
        }

        if (document.Metadata is null || document.Initialization is null || document.InitialSnapshot is null ||
            document.FinalSnapshot is null || document.Ticks is null)
        {
            throw new CliMalformedInputException($"Recording '{path}' is missing a required section.");
        }

        if (string.IsNullOrWhiteSpace(document.Scenario) || document.Scenario.Length > 128)
        {
            throw new CliMalformedInputException($"Recording '{path}' has an invalid scenario name.");
        }

        RecordingMetadata metadata = document.Metadata;
        if (metadata.Configuration is null || metadata.Configuration.Field is null || metadata.Seeds is null)
        {
            throw new CliMalformedInputException($"Recording '{path}' is missing configuration or seeds.");
        }

        if (metadata.MatchId <= 0 || metadata.ContractVersion <= 0)
        {
            throw new CliMalformedInputException($"Recording '{path}' has invalid match or contract identity.");
        }

        RequireText(path, "contentSha256", metadata.ContentSha256, 64);
        if (metadata.ContentSha256.Length != 64 || !metadata.ContentSha256.All(char.IsAsciiHexDigitLower))
        {
            throw new CliMalformedInputException(
                $"Recording '{path}' contentSha256 must be lowercase hexadecimal.");
        }

        RequireText(path, "rulesId", metadata.RulesId, 256);
        RequireText(path, "backendId", metadata.BackendId, 256);
        RequireText(path, "buildId", metadata.BuildId, 256);
        RequireText(path, "environmentId", metadata.EnvironmentId, 256);
        RequireText(path, "randomAlgorithmId", metadata.RandomAlgorithmId, 256);

        if (!double.IsFinite(metadata.Configuration.Field.GoalLineDistanceMeters) ||
            !double.IsFinite(metadata.Configuration.Field.EndZoneDepthMeters) ||
            !double.IsFinite(metadata.Configuration.Field.WidthMeters))
        {
            throw new CliMalformedInputException($"Recording '{path}' has non-finite field dimensions.");
        }

        RecordingInitialization initialization = document.Initialization;
        if (initialization.PlayerCount is < 1 or > MaximumPlayers ||
            string.IsNullOrWhiteSpace(initialization.ContentPackId) || initialization.ContentPackId.Length > 128)
        {
            throw new CliMalformedInputException($"Recording '{path}' has an invalid initialization section.");
        }

        ValidateSnapshot(path, document.InitialSnapshot, "initial snapshot");
        ValidateSnapshot(path, document.FinalSnapshot, "final snapshot");
        if (document.InitialSnapshot.Tick != 0)
        {
            throw new CliMalformedInputException($"Recording '{path}' initial snapshot must be at tick zero.");
        }

        if (document.InitialSnapshot.MatchId != metadata.MatchId ||
            document.FinalSnapshot.MatchId != metadata.MatchId)
        {
            throw new CliMalformedInputException($"Recording '{path}' snapshot match identity does not match metadata.");
        }

        if (document.InitialSnapshot.Players.Count != initialization.PlayerCount ||
            document.FinalSnapshot.Players.Count != initialization.PlayerCount)
        {
            throw new CliMalformedInputException(
                $"Recording '{path}' player count does not match its snapshots.");
        }

        RequireHash(path, "initialHash", document.InitialHash);
        RequireHash(path, "finalHash", document.FinalHash);
        _ = ReadCheckpoint(path, document.Initialization.Checkpoint, document.InitialHash);

        if (document.Ticks.Count > MaximumTicks)
        {
            throw new CliMalformedInputException(
                $"Recording '{path}' has more than {MaximumTicks} ticks.");
        }

        var seenSequences = new HashSet<(int Controller, long Sequence)>();
        for (int i = 0; i < document.Ticks.Count; i++)
        {
            RecordingTick tick = document.Ticks[i];
            if (tick is null || tick.AppliedCommands is null || tick.Events is null)
            {
                throw new CliMalformedInputException($"Recording '{path}' has a null tick record.");
            }

            if (tick.Tick != i + 1)
            {
                throw new CliMalformedInputException(
                    $"Recording '{path}' ticks must be contiguous from 1; found {tick.Tick} at index {i}.");
            }

            RequireHash(path, $"tick {tick.Tick} hash", tick.Hash);
            if (tick.AppliedCommands.Count > initialization.PlayerCount ||
                tick.Events.Count > initialization.PlayerCount)
            {
                throw new CliMalformedInputException(
                    $"Recording '{path}' tick {tick.Tick} has more commands or events than players.");
            }

            int lastPlayerId = 0;
            foreach (RecordedCommand command in tick.AppliedCommands)
            {
                if (command is null || command.Intent is null ||
                    command.SchemaVersion <= 0 || command.MatchId != metadata.MatchId ||
                    command.ControllerId <= 0 || command.Sequence <= 0 || command.IntendedTick != tick.Tick ||
                    command.PlayerId <= lastPlayerId || command.PlayerId > initialization.PlayerCount ||
                    !float.IsFinite(command.Intent.Longitudinal) || !float.IsFinite(command.Intent.Lateral))
                {
                    throw new CliMalformedInputException(
                        $"Recording '{path}' tick {tick.Tick} contains an invalid or unsorted applied command.");
                }

                if (!seenSequences.Add((command.ControllerId, command.Sequence)))
                {
                    throw new CliMalformedInputException(
                        $"Recording '{path}' tick {tick.Tick} repeats sequence {command.Sequence} for controller {command.ControllerId}.");
                }

                lastPlayerId = command.PlayerId;
            }

            for (int ordinal = 0; ordinal < tick.Events.Count; ordinal++)
            {
                RecordedEvent simulationEvent = tick.Events[ordinal];
                if (simulationEvent is null || simulationEvent.Tick != tick.Tick ||
                    simulationEvent.Ordinal != ordinal || simulationEvent.PlayerId <= 0 ||
                    simulationEvent.PlayerId > initialization.PlayerCount ||
                    !Enum.TryParse(simulationEvent.Kind, ignoreCase: false, out SimulationEventKind kind) ||
                    kind != SimulationEventKind.MovementIntentApplied)
                {
                    throw new CliMalformedInputException(
                        $"Recording '{path}' tick {tick.Tick} contains an invalid event.");
                }
            }
        }

        long finalTick = document.Ticks.Count == 0 ? 0 : document.Ticks[^1].Tick;
        if (document.FinalSnapshot.Tick != finalTick)
        {
            throw new CliMalformedInputException(
                $"Recording '{path}' final snapshot tick {document.FinalSnapshot.Tick} does not match {finalTick}.");
        }
    }

    private static void RequireIdentity(string label, string actual, string expected)
    {
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            throw new CliIncompatibleException(
                $"Recording {label} '{actual}' is incompatible with this run's '{expected}'.");
        }
    }

    private static void RequireText(string path, string label, string value, int maximumLength)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximumLength)
        {
            throw new CliMalformedInputException(
                $"Recording '{path}' {label} must contain 1 to {maximumLength} characters.");
        }
    }

    private static void RequireHash(string path, string label, string value)
    {
        if (value is null || value.Length != 64 || !value.All(char.IsAsciiHexDigitLower))
        {
            throw new CliMalformedInputException(
                $"Recording '{path}' {label} must be 64 lowercase hexadecimal digits.");
        }
    }
}

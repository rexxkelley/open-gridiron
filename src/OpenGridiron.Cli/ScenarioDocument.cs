// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
namespace OpenGridiron.Cli;

/// <summary>Versioned, bounded JSON scenario accepted by the M0-05 headless driver.</summary>
internal sealed record ScenarioDocument
{
    public required string Format { get; init; }
    public required int FormatVersion { get; init; }
    public required string Name { get; init; }
    public string BackendId { get; init; } = MatchRunner.BackendId;
    public required int PlayerCount { get; init; }
    public required int Ticks { get; init; }
    public required int MatchId { get; init; }
    public required ScenarioSeeds Seeds { get; init; }
    public required ScenarioConfiguration Configuration { get; init; }
    public required string ContentSha256 { get; init; }
    public required string ContentPackId { get; init; }
    public required List<ScenarioInput> Inputs { get; init; }
}

internal sealed record ScenarioSeeds
{
    public required ulong Outcomes { get; init; }
    public required ulong Intelligence { get; init; }
    public required ulong WorldGeneration { get; init; }
}

internal sealed record ScenarioConfiguration
{
    public required int SchemaVersion { get; init; }
    public required int TickRateHz { get; init; }
    public required ScenarioField Field { get; init; }
    public double PracticeRunoffMeters { get; init; }
}

internal sealed record ScenarioField
{
    public required double GoalLineDistanceMeters { get; init; }
    public required double EndZoneDepthMeters { get; init; }
    public required double WidthMeters { get; init; }
}

internal sealed record ScenarioInput
{
    public required int Tick { get; init; }
    public required int Player { get; init; }
    public required int Controller { get; init; }
    public required long Sequence { get; init; }
    public required float Longitudinal { get; init; }
    public required float Lateral { get; init; }
    public required bool Sprint { get; init; }
    public bool KeepFacing { get; init; }
}

/// <summary>Validated scenario with inputs in deterministic execution order.</summary>
internal sealed record DrillScenario(
    string Name,
    string BackendId,
    int PlayerCount,
    int Ticks,
    int MatchId,
    DeterministicSeeds Seeds,
    SimulationConfiguration Configuration,
    string ContentSha256,
    string ContentPackId,
    IReadOnlyList<ScheduledInput> Inputs)
{
    internal ReplayMetadata CreateMetadata(string buildId, string environmentId) => new(
        ContractVersion.Current,
        new MatchId(MatchId),
        Configuration,
        ContentSha256,
        MatchRunner.RulesId,
        BackendId,
        buildId,
        environmentId,
        MatchRunner.RandomAlgorithmId,
        Seeds);
}

internal sealed record ScheduledInput(int Tick, int Player, int Controller, long Sequence, MoveIntent Intent);

internal static class ScenarioLoader
{
    internal const int MaximumScenarioBytes = 1 * 1024 * 1024;
    internal const int MaximumTicks = 10_000;
    internal const int MaximumInputs = 100_000;
    internal const int MaximumPlayers = 22;
    internal const string DrillContentPackId = "opengridiron-drill-pack-v1";
    internal const string DrillContentDescriptor = "opengridiron-drill-pack-v1@m0-05";

    internal static string DrillContentSha256 { get; } =
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(DrillContentDescriptor)));

    internal static DrillScenario Load(string path)
    {
        byte[] bytes = BoundedFile.Read(path, MaximumScenarioBytes, "scenario");
        (string format, int version) = ReadHeader(path, bytes);
        if (format != "opengridiron.scenario")
        {
            throw new CliMalformedInputException(
                $"Scenario '{path}' has format '{format}', expected 'opengridiron.scenario'.");
        }

        if (version != 1)
        {
            throw new CliIncompatibleException(
                $"Scenario '{path}' uses unsupported format version {version}; this build supports 1.");
        }

        ScenarioDocument document;
        try
        {
            document = JsonSerializer.Deserialize<ScenarioDocument>(bytes, CliJson.InputOptions)
                ?? throw new CliMalformedInputException($"Scenario '{path}' contains no document.");
        }
        catch (JsonException exception)
        {
            throw new CliMalformedInputException(DescribeJsonFailure(path, "scenario", exception), exception);
        }
        catch (NotSupportedException exception)
        {
            throw new CliMalformedInputException($"Scenario '{path}' uses an unsupported JSON shape: {exception.Message}",
                exception);
        }

        return Validate(path, document);
    }

    internal static DrillScenario CreateDefault(
        int playerCount,
        int ticks,
        int matchId,
        ulong outcomesSeed,
        ulong intelligenceSeed,
        ulong worldSeed,
        int tickRateHz)
    {
        var document = new ScenarioDocument
        {
            Format = "opengridiron.scenario",
            FormatVersion = 1,
            Name = "flag-drill",
            PlayerCount = playerCount,
            Ticks = ticks,
            MatchId = matchId,
            Seeds = new ScenarioSeeds
            {
                Outcomes = outcomesSeed,
                Intelligence = intelligenceSeed,
                WorldGeneration = worldSeed
            },
            Configuration = new ScenarioConfiguration
            {
                SchemaVersion = SimulationConfiguration.CurrentSchemaVersion,
                TickRateHz = tickRateHz,
                Field = new ScenarioField
                {
                    GoalLineDistanceMeters = FieldDimensions.Reference.GoalLineDistanceMeters,
                    EndZoneDepthMeters = FieldDimensions.Reference.EndZoneDepthMeters,
                    WidthMeters = FieldDimensions.Reference.WidthMeters
                }
            },
            ContentSha256 = DrillContentSha256,
            ContentPackId = DrillContentPackId,
            Inputs = []
        };
        return Validate("<flags>", document);
    }

    private static DrillScenario Validate(string path, ScenarioDocument document)
    {
        if (document.Format != "opengridiron.scenario")
        {
            throw new CliMalformedInputException(
                $"Scenario '{path}' has format '{document.Format}', expected 'opengridiron.scenario'.");
        }

        if (document.FormatVersion != 1)
        {
            throw new CliIncompatibleException(
                $"Scenario '{path}' uses unsupported format version {document.FormatVersion}; this build supports 1.");
        }

        if (string.IsNullOrWhiteSpace(document.Name) || document.Name.Length > 128)
        {
            throw new CliUsageException("Scenario name must contain 1 to 128 characters.");
        }

        if (!MatchRunner.IsSupportedBackend(document.BackendId))
        {
            throw new CliIncompatibleException($"Scenario '{path}' declares an unsupported movement backend.");
        }

        if (document.PlayerCount is < 1 or > MaximumPlayers)
        {
            throw new CliUsageException($"Scenario playerCount must be 1 to {MaximumPlayers}.");
        }

        if (document.Ticks is < 0 or > MaximumTicks)
        {
            throw new CliUsageException($"Scenario ticks must be 0 to {MaximumTicks}.");
        }

        if (document.MatchId <= 0)
        {
            throw new CliUsageException("Scenario matchId must be positive.");
        }

        if (document.Seeds is null)
        {
            throw new CliMalformedInputException($"Scenario '{path}' is missing seeds.");
        }

        if (document.Configuration is null)
        {
            throw new CliMalformedInputException($"Scenario '{path}' is missing configuration.");
        }

        if (document.ContentSha256 is null || document.ContentSha256.Length != 64 ||
            !document.ContentSha256.All(char.IsAsciiHexDigitLower))
        {
            throw new CliUsageException("Scenario contentSha256 must be 64 lowercase hexadecimal digits.");
        }

        if (string.IsNullOrWhiteSpace(document.ContentPackId) || document.ContentPackId.Length > 128)
        {
            throw new CliUsageException("Scenario contentPackId must contain 1 to 128 characters.");
        }

        SimulationConfiguration configuration;
        try
        {
            configuration = new SimulationConfiguration(
                document.Configuration.SchemaVersion,
                document.Configuration.TickRateHz,
                new FieldDimensions(
                    document.Configuration.Field.GoalLineDistanceMeters,
                    document.Configuration.Field.EndZoneDepthMeters,
                    document.Configuration.Field.WidthMeters),
                document.Configuration.PracticeRunoffMeters);
        }
        catch (Exception exception) when (exception is ArgumentException or NullReferenceException)
        {
            throw new CliUsageException($"Scenario configuration is invalid: {exception.Message}");
        }

        if (document.BackendId == MatchRunner.BackendId && configuration.PracticeRunoffMeters != 0)
        {
            throw new CliUsageException("Practice runoff requires the M1 locomotion backend.");
        }

        if (document.Inputs is null)
        {
            throw new CliMalformedInputException($"Scenario '{path}' is missing inputs.");
        }

        if (document.Inputs.Count > MaximumInputs)
        {
            throw new CliUsageException($"Scenario has more than {MaximumInputs} inputs.");
        }

        var scheduled = new List<ScheduledInput>(document.Inputs.Count);
        var seen = new HashSet<(int Tick, int Player)>();
        foreach (ScenarioInput input in document.Inputs)
        {
            if (input is null)
            {
                throw new CliMalformedInputException($"Scenario '{path}' contains a null input.");
            }

            if (input.Tick < 1 || input.Tick > document.Ticks)
            {
                throw new CliUsageException(
                    $"Input tick {input.Tick} for player {input.Player} must be within 1..{document.Ticks}.");
            }

            if (input.Player is < 1 || input.Player > document.PlayerCount)
            {
                throw new CliUsageException(
                    $"Input player {input.Player} must be within 1..{document.PlayerCount}.");
            }

            if (input.Controller != input.Player)
            {
                throw new CliUsageException(
                    $"Input controller {input.Controller} must equal player {input.Player} for the drill binding.");
            }

            if (input.Sequence <= 0)
            {
                throw new CliUsageException($"Input sequence for player {input.Player} at tick {input.Tick} must be positive.");
            }

            if (!float.IsFinite(input.Longitudinal) || !float.IsFinite(input.Lateral))
            {
                throw new CliUsageException(
                    $"Input axes for player {input.Player} at tick {input.Tick} must be finite.");
            }

            if (input.KeepFacing && document.BackendId == MatchRunner.BackendId)
            {
                throw new CliUsageException("Facing lock requires the M1 locomotion backend.");
            }

            if (!seen.Add((input.Tick, input.Player)))
            {
                throw new CliUsageException(
                    $"Scenario has more than one input for player {input.Player} at tick {input.Tick}.");
            }

            scheduled.Add(new ScheduledInput(
                input.Tick, input.Player, input.Controller, input.Sequence,
                new MoveIntent(input.Longitudinal, input.Lateral, input.Sprint, input.KeepFacing)));
        }

        scheduled.Sort(static (left, right) =>
        {
            int tick = left.Tick.CompareTo(right.Tick);
            return tick != 0 ? tick : left.Player.CompareTo(right.Player);
        });

        var lastSequences = new Dictionary<int, long>();
        foreach (ScheduledInput input in scheduled)
        {
            lastSequences.TryGetValue(input.Controller, out long lastSequence);
            if (input.Sequence <= lastSequence)
            {
                throw new CliUsageException(
                    $"Controller {input.Controller} sequence {input.Sequence} at tick {input.Tick} " +
                    "must increase in tick/player order.");
            }

            lastSequences[input.Controller] = input.Sequence;
        }

        return new DrillScenario(
            document.Name,
            document.BackendId,
            document.PlayerCount,
            document.Ticks,
            document.MatchId,
            new DeterministicSeeds(
                document.Seeds.Outcomes, document.Seeds.Intelligence, document.Seeds.WorldGeneration),
            configuration,
            document.ContentSha256,
            document.ContentPackId,
            scheduled);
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
                    $"Scenario '{path}' must declare string 'format' and integer 'formatVersion'.");
            }

            return (format.GetString() ?? string.Empty, versionValue);
        }
        catch (JsonException exception)
        {
            throw new CliMalformedInputException(
                $"Malformed scenario '{path}': {exception.Message}", exception);
        }
    }

    private static string DescribeJsonFailure(string path, string kind, JsonException exception)
    {
        string location = exception.LineNumber is null
            ? string.Empty
            : $" at line {exception.LineNumber + 1}, byte {exception.BytePositionInLine + 1}";
        return $"Malformed {kind} '{path}'{location}: {exception.Message}";
    }
}

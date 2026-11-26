// SPDX-License-Identifier: Apache-2.0

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenGridiron.Cli;
using OpenGridiron.Simulation.Content;
using Xunit;

namespace OpenGridiron.Tests.Foundation;

/// <summary>
/// Shared inputs for the M0-09 content/CLI integration tests.
/// Scenarios are derived at run time from the checked-in M0-05 fixture and the checked-in
/// base pack, so the integration tests add no second copy of either fixture to the repository.
/// </summary>
internal static class FoundationTestSupport
{
    internal const string FixtureBuildId = "m0-05-fixture-build-v1";
    internal const string FixtureEnvironmentId = "m0-05-fixture-environment-v1";

    internal const int ScenarioPlayerCount = 22;
    internal const int ScenarioTicks = 3;
    internal const int ScenarioMatchId = 17;
    internal const ulong OutcomesSeed = 11;
    internal const ulong IntelligenceSeed = 13;
    internal const ulong WorldGenerationSeed = 42;

    internal static string RepositoryRoot { get; } = FindRepositoryRoot();

    internal static string BaseContentDirectory => Path.Combine(RepositoryRoot, "content", "base");

    internal static string ExistingScenarioPath =>
        Path.Combine(RepositoryRoot, "tests", "OpenGridiron.Tests", "Cli", "Fixtures", "seed42-drill-22.scenario.json");

    internal static ResolvedContentPack LoadBaseContent()
    {
        ContentLoadResult result = ContentPackLoader.Load(BaseContentDirectory);
        Assert.True(
            result.IsValid,
            "The checked-in base content pack failed to load: " +
            string.Join("; ", result.Diagnostics.Select(static item => item.ToString())));
        return result.Pack!;
    }

    internal static FoundationCliRun Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exitCode = CliApplication.Run(args, stdout, stderr);
        return new FoundationCliRun(exitCode, stdout.ToString(), stderr.ToString());
    }

    internal static FoundationCliRun RunAsFixture(params string[] args)
    {
        var all = new List<string>(args)
        {
            "--build-id",
            FixtureBuildId,
            "--environment-id",
            FixtureEnvironmentId
        };
        return Run([.. all]);
    }

    internal static JsonElement AssertSuccess(FoundationCliRun run)
    {
        Assert.True(
            run.ExitCode == CliExitCodes.Success,
            $"Expected CLI success but observed exit {run.ExitCode}. stderr: {run.Stderr}");
        Assert.Equal(string.Empty, run.Stderr);
        return run.Json();
    }

    /// <summary>
    /// Asserts a content-related rejection while making a baseline integration gap explicit.
    /// A baseline CLI without <c>--content</c> reports "Unknown option '--content'"; that is a
    /// missing feature, not a content validation result, so it must not satisfy these tests.
    /// </summary>
    internal static void AssertRejectedContentRun(FoundationCliRun run, params string[] expectedFragments)
    {
        Assert.NotEqual(CliExitCodes.Success, run.ExitCode);
        Assert.False(
            run.Stderr.Contains("Unknown option '--content'", StringComparison.Ordinal),
            "M0-09 integration gap: this baseline CLI does not implement --content. " + Describe(run));
        Assert.True(
            run.ExitCode is CliExitCodes.UsageError or CliExitCodes.Incompatible,
            $"Expected a usage (2) or incompatibility (4) rejection for a content mismatch. {Describe(run)}");
        Assert.True(
            expectedFragments.Any(fragment => run.Stderr.Contains(fragment, StringComparison.OrdinalIgnoreCase)),
            $"Expected a diagnostic mentioning one of [{string.Join(", ", expectedFragments)}]. {Describe(run)}");
    }

    internal static void AssertSha256(string? value)
    {
        Assert.NotNull(value);
        Assert.Equal(64, value!.Length);
        Assert.All(value, static character => Assert.True(char.IsAsciiHexDigitLower(character)));
    }

    internal static JsonElement[] ArrayItems(JsonElement element) => element.EnumerateArray().ToArray();

    internal static JsonElement[] ArrayItems(JsonElement parent, string property) =>
        parent.GetProperty(property).EnumerateArray().ToArray();

    internal static JsonObject ReadObject(string path) =>
        JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8))!.AsObject();

    internal static void WriteJson(string path, JsonNode node) =>
        File.WriteAllText(path, node.ToJsonString(JsonOptions), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    internal static string NewTemporaryDirectory(string category)
    {
        string directory = Path.Combine(
            Path.GetTempPath(), "opengridiron-foundation", category, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string Describe(FoundationCliRun run) =>
        $"exit={run.ExitCode}; stdout={run.Stdout}; stderr={run.Stderr}";

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "OpenGridiron.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("The test output directory is not inside the OpenGridiron repository.");
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };
}

internal sealed record FoundationCliRun(int ExitCode, string Stdout, string Stderr)
{
    internal JsonElement Json()
    {
        Assert.True(Stdout.Length > 0, $"Expected JSON output. Exit {ExitCode}, stderr: {Stderr}");
        using JsonDocument document = JsonDocument.Parse(Stdout);
        return document.RootElement.Clone();
    }
}

/// <summary>A disposable scratch directory for generated scenarios and recordings.</summary>
internal sealed class FoundationWorkspace : IDisposable
{
    private readonly string _directory;

    internal FoundationWorkspace()
    {
        _directory = FoundationTestSupport.NewTemporaryDirectory("workspace");
    }

    internal string PathFor(string fileName) => Path.Combine(_directory, fileName);

    /// <summary>
    /// Copies the checked-in seed-42 scenario and makes it select the supplied pack.
    /// Seeds, match ID, ticks and the input schedule are intentionally left untouched.
    /// </summary>
    internal string CreateScenario(
        ResolvedContentPack pack, Action<JsonObject>? mutate = null, bool matchConfiguration = true)
    {
        JsonObject scenario = FoundationTestSupport.ReadObject(FoundationTestSupport.ExistingScenarioPath);
        scenario["contentPackId"] = pack.PackId;
        scenario["contentSha256"] = pack.ContentSha256;
        if (matchConfiguration)
        {
            JsonObject configuration = scenario["configuration"]!.AsObject();
            configuration["schemaVersion"] = pack.Configuration.SchemaVersion;
            configuration["tickRateHz"] = pack.Configuration.TickRateHz;
            JsonObject field = configuration["field"]!.AsObject();
            field["goalLineDistanceMeters"] = pack.Configuration.Field.GoalLineDistanceMeters;
            field["endZoneDepthMeters"] = pack.Configuration.Field.EndZoneDepthMeters;
            field["widthMeters"] = pack.Configuration.Field.WidthMeters;
        }

        mutate?.Invoke(scenario);
        string path = PathFor($"scenario-{Guid.NewGuid():N}.json");
        FoundationTestSupport.WriteJson(path, scenario);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Scratch cleanup is best effort; the directory is outside the repository.
        }
    }
}

/// <summary>
/// A disposable copy of the base pack with one controlled gameplay mutation.
/// The manifest resource digests are recomputed so the pack is structurally valid and has a
/// new gameplay digest only because its bytes changed.
/// </summary>
internal sealed class TempContentPack : IDisposable
{
    private TempContentPack(string directory, ResolvedContentPack pack)
    {
        Directory = directory;
        Pack = pack;
    }

    internal string Directory { get; }

    internal ResolvedContentPack Pack { get; }

    internal static TempContentPack Create(
        Action<JsonObject>? mutateManifest = null,
        Action<JsonObject>? mutateField = null,
        Action<JsonObject>? mutatePlayers = null)
    {
        string directory = FoundationTestSupport.NewTemporaryDirectory("pack");
        foreach (string file in System.IO.Directory.EnumerateFiles(FoundationTestSupport.BaseContentDirectory, "*.json"))
        {
            File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
        }

        string manifestPath = Path.Combine(directory, ContentPackLoader.ManifestFileName);
        string fieldPath = Path.Combine(directory, "field-v1.json");
        string playersPath = Path.Combine(directory, "players-v1.json");

        JsonObject manifest = FoundationTestSupport.ReadObject(manifestPath);
        JsonObject field = FoundationTestSupport.ReadObject(fieldPath);
        JsonObject players = FoundationTestSupport.ReadObject(playersPath);

        mutateField?.Invoke(field);
        mutatePlayers?.Invoke(players);
        FoundationTestSupport.WriteJson(fieldPath, field);
        FoundationTestSupport.WriteJson(playersPath, players);

        mutateManifest?.Invoke(manifest);
        RecomputeResourceHashes(directory, manifest);
        FoundationTestSupport.WriteJson(manifestPath, manifest);

        ContentLoadResult result = ContentPackLoader.Load(directory);
        Assert.True(
            result.IsValid,
            "The generated test pack failed to load: " +
            string.Join("; ", result.Diagnostics.Select(static item => item.ToString())));
        return new TempContentPack(directory, result.Pack!);
    }

    public void Dispose()
    {
        try
        {
            if (System.IO.Directory.Exists(Directory))
            {
                System.IO.Directory.Delete(Directory, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Scratch cleanup is best effort; the directory is outside the repository.
        }
    }

    private static void RecomputeResourceHashes(string directory, JsonObject manifest)
    {
        foreach (JsonNode? node in manifest["resources"]!.AsArray())
        {
            JsonObject resource = node!.AsObject();
            string relativePath = resource["path"]!.GetValue<string>();
            string fullPath = Path.Combine(directory, relativePath);
            resource["sha256"] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(fullPath)));
        }
    }
}

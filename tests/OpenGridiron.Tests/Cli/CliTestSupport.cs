// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using OpenGridiron.Cli;
using Xunit;

namespace OpenGridiron.Tests.Cli;

internal static class CliTestSupport
{
    internal const string FixtureBuildId = "m0-05-fixture-build-v1";
    internal const string FixtureEnvironmentId = "m0-05-fixture-environment-v1";
    internal const string FixtureTickZeroHash = "d1d59c5a82d6699328da01433536605437ebe2ed19c07f575d47e58ac1dda065";
    internal const string FixtureFinalHash = "edabefac633e57e3347e9c3d6c9ae97f52ab5138dccaf58d274890a4031cf1b6";

    internal static string RepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "OpenGridiron.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the repository root.");
    }

    internal static string ScenarioPath =>
        Path.Combine(RepoRoot(), "tests", "OpenGridiron.Tests", "Cli", "Fixtures", "seed42-drill-22.scenario.json");

    internal static string RecordingPath =>
        Path.Combine(RepoRoot(), "tests", "OpenGridiron.Tests", "Cli", "Fixtures", "seed42-drill-22.recording.json");

    internal static string FixtureArguments => $"--build-id {FixtureBuildId} --environment-id {FixtureEnvironmentId}";

    internal static CliRun Run(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exitCode = CliApplication.Run(args, stdout, stderr);
        return new CliRun(exitCode, stdout.ToString(), stderr.ToString());
    }

    internal static JsonElement Parse(CliRun run)
    {
        using JsonDocument document = JsonDocument.Parse(run.Stdout);
        return document.RootElement.Clone();
    }

    internal static string NewTemporaryPath(string extension = ".json")
    {
        string directory = Path.Combine(Path.GetTempPath(), "opengridiron-m0-05");
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, $"{Guid.NewGuid():N}{extension}");
    }

    internal static string MutateRecording(Action<JsonNode> mutate)
    {
        JsonNode root = JsonNode.Parse(File.ReadAllText(RecordingPath))
            ?? throw new InvalidOperationException("Fixture recording did not parse.");
        mutate(root);
        string path = NewTemporaryPath();
        File.WriteAllText(path, root.ToJsonString());
        return path;
    }
}

internal sealed record CliRun(int ExitCode, string Stdout, string Stderr)
{
    internal JsonElement Json()
    {
        Assert.True(ExitCode == 0 || Stdout.Length > 0, $"Expected JSON output. Exit {ExitCode}, stderr: {Stderr}");
        return CliTestSupport.Parse(this);
    }
}

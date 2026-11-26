// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using OpenGridiron.Cli;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceScenarios;

/// <summary>
/// M4-05 replay evidence through the headless play CLI contract: a recorded tape verifies, and a tape whose
/// final tick was removed is rejected with a nonzero verification exit. PlayCli is internal and this branch
/// has no InternalsVisibleTo grant for it, so the tests drive the public CliApplication.Run entry point that
/// dispatches the same play/play-verify commands.
/// </summary>
public sealed class PlayReplayTests
{
    [Fact]
    public void PlayTapeRoundTripsThroughTheCli()
    {
        string directory = NewTemporaryDirectory();
        string tapePath = Path.Combine(directory, "play.tape.json");
        try
        {
            CliRun record = Run("play",
                "--offense", "shotgun-verticals",
                "--defense", "cover3",
                "--shell", "cover3",
                "--seed", "42",
                "--plays-root", PlayScenario.PlaysRoot,
                "--output", tapePath,
                "--json");
            Assert.Equal(CliExitCodes.Success, record.ExitCode);
            using JsonDocument recorded = JsonDocument.Parse(record.Stdout);
            JsonElement result = recorded.RootElement;
            Assert.False(result.GetProperty("verified").GetBoolean());
            int ticks = result.GetProperty("ticks").GetInt32();
            Assert.InRange(ticks, 1, PlayScenario.MaximumTicks);
            string finalHash = result.GetProperty("finalHash").GetString()!;
            PlayScenario.AssertHash(finalHash, "recorded");
            Assert.Equal("Throw", result.GetProperty("decision").GetString());

            Assert.True(File.Exists(tapePath), $"The play CLI did not write {tapePath}.");

            CliRun verify = Run("play-verify", tapePath);
            Assert.Equal(CliExitCodes.Success, verify.ExitCode);
            Assert.Contains("PLAY_VERIFY_OK", verify.Stdout, StringComparison.Ordinal);
            Assert.Contains($"sha256={finalHash}", verify.Stdout, StringComparison.Ordinal);
            Assert.Contains($"ticks={ticks}", verify.Stdout, StringComparison.Ordinal);
            Assert.Empty(verify.Stderr);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void TruncatedPlayTapeIsRejected()
    {
        string directory = NewTemporaryDirectory();
        string tapePath = Path.Combine(directory, "play.tape.json");
        string truncatedPath = Path.Combine(directory, "play.truncated.tape.json");
        try
        {
            CliRun record = Run("play",
                "--offense", "shotgun-slants",
                "--defense", "cover2",
                "--shell", "cover2",
                "--seed", "7",
                "--plays-root", PlayScenario.PlaysRoot,
                "--output", tapePath,
                "--json");
            Assert.Equal(CliExitCodes.Success, record.ExitCode);

            JsonNode tape = JsonNode.Parse(File.ReadAllText(tapePath))
                ?? throw new InvalidOperationException("The recorded play tape did not parse.");
            JsonArray ticks = tape["ticks"]!.AsArray();
            Assert.True(ticks.Count > 1);
            ticks.RemoveAt(ticks.Count - 1);
            File.WriteAllText(truncatedPath, tape.ToJsonString());

            CliRun truncated = Run("play-verify", truncatedPath);
            Assert.Equal(CliExitCodes.VerificationFailed, truncated.ExitCode);
            Assert.Contains("complete repetition", truncated.Stderr, StringComparison.Ordinal);
            Assert.Equal(string.Empty, truncated.Stdout);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static CliRun Run(params string[] arguments)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int exitCode = CliApplication.Run(arguments, stdout, stderr);
        return new CliRun(exitCode, stdout.ToString(), stderr.ToString());
    }

    private static string NewTemporaryDirectory()
    {
        string directory = Path.Combine(Path.GetTempPath(), "opengridiron-m4-05", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private sealed record CliRun(int ExitCode, string Stdout, string Stderr);
}

// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using OpenGridiron.Cli;
using Xunit;

namespace OpenGridiron.Tests.Cli;

/// <summary>M5 statistical calibration command: deterministic seeded sweeps with event-derived distributions.</summary>
public sealed class CalibrateCliTests
{
    private static readonly string[] DepthBucketNames = ["behind-short", "intermediate", "deep"];
    private static readonly string[] PressureBucketNames = ["clean", "pressured"];

    private static string PlaysRoot => Path.Combine(CliTestSupport.RepoRoot(), "content", "base", "plays");

    [Fact]
    public void Calibrate_IsDeterministicAndBuildsEveryMatchupCell()
    {
        string[] arguments =
        [
            "calibrate",
            "--seeds", "2",
            "--base-seed", "8000",
            "--offense-pool", "shotgun-slants,shotgun-qb-draw",
            "--defense-pool", "cover1,cover2",
            "--json",
            "--plays-root", PlaysRoot
        ];

        CliRun first = CliTestSupport.Run(arguments);
        CliRun second = CliTestSupport.Run(arguments);

        Assert.Equal(CliExitCodes.Success, first.ExitCode);
        Assert.Equal(string.Empty, first.Stderr);
        Assert.Equal(CliExitCodes.Success, second.ExitCode);

        JsonElement report = first.Json();
        JsonElement repeated = second.Json();
        Assert.Equal("opengridiron.calibrate", report.GetProperty("format").GetString());
        Assert.Equal(2, report.GetProperty("formatVersion").GetInt32());
        Assert.Equal("calibrate", report.GetProperty("command").GetString());
        Assert.True(report.GetProperty("ok").GetBoolean());

        JsonElement request = report.GetProperty("request");
        Assert.Equal(2, request.GetProperty("seeds").GetInt32());
        Assert.Equal(8000UL, request.GetProperty("baseSeed").GetUInt64());
        Assert.Equal(4, request.GetProperty("matchupCount").GetInt32());

        JsonElement performance = report.GetProperty("performance");
        Assert.Equal(8, performance.GetProperty("repetitions").GetInt32());
        Assert.Equal(8, performance.GetProperty("terminalRepetitions").GetInt32());
        Assert.Equal(0, performance.GetProperty("failedRepetitions").GetInt32());
        Assert.True(performance.GetProperty("totalTicks").GetInt64() > 0);
        Assert.True(performance.GetProperty("wallMilliseconds").GetDouble() > 0);
        Assert.True(performance.GetProperty("ticksPerSecond").GetDouble() > 0);

        JsonElement plays = report.GetProperty("overall").GetProperty("plays");
        Assert.Equal(8, plays.GetProperty("plays").GetInt32());
        Assert.Equal(4, plays.GetProperty("passPlays").GetInt32());
        Assert.Equal(4, plays.GetProperty("runPlays").GetInt32());
        Assert.Equal(8, plays.GetProperty("terminalPlays").GetInt32());

        JsonElement matchups = report.GetProperty("matchups");
        Assert.Equal(4, matchups.GetArrayLength());
        Assert.Equal("shotgun-slants", matchups[0].GetProperty("offense").GetString());
        Assert.Equal("cover1", matchups[0].GetProperty("defense").GetString());
        Assert.Equal("Man", matchups[0].GetProperty("shell").GetString());
        Assert.Equal(8000UL, matchups[0].GetProperty("seedStart").GetUInt64());
        Assert.Equal(8001UL, matchups[0].GetProperty("seedEnd").GetUInt64());
        Assert.Equal(8006UL, matchups[3].GetProperty("seedStart").GetUInt64());
        Assert.Equal(8007UL, matchups[3].GetProperty("seedEnd").GetUInt64());

        Assert.Equal(2, report.GetProperty("byOffense").GetArrayLength());
        Assert.Equal(2, report.GetProperty("byShell").GetArrayLength());

        string digest = report.GetProperty("digest").GetString()!;
        Assert.Equal(64, digest.Length);
        Assert.Equal(digest, repeated.GetProperty("digest").GetString());
        Assert.Equal(
            report.GetProperty("overall").GetRawText(),
            repeated.GetProperty("overall").GetRawText());
        Assert.Equal(
            report.GetProperty("matchups").GetRawText(),
            repeated.GetProperty("matchups").GetRawText());
    }

    [Fact]
    public void Calibrate_JsonContainsEveryMetricFamilyWithConsistentDenominators()
    {
        CliRun run = Run(
            "calibrate",
            "--seeds", "2",
            "--base-seed", "9000",
            "--offense-pool", "shotgun-slants,shotgun-qb-draw",
            "--defense-pool", "cover1,cover3",
            "--json");
        Assert.Equal(CliExitCodes.Success, run.ExitCode);
        Assert.Equal(string.Empty, run.Stderr);

        JsonElement root = run.Json();
        JsonElement overall = root.GetProperty("overall");
        JsonElement plays = overall.GetProperty("plays");
        JsonElement pass = overall.GetProperty("pass");
        int playCount = plays.GetProperty("plays").GetInt32();
        int passPlays = plays.GetProperty("passPlays").GetInt32();
        int runPlays = plays.GetProperty("runPlays").GetInt32();
        int attempts = pass.GetProperty("attempts").GetInt32();
        int completions = pass.GetProperty("completions").GetInt32();
        int interceptions = pass.GetProperty("interceptions").GetInt32();

        Assert.Equal(8, playCount);
        Assert.Equal(passPlays + runPlays, playCount);
        Assert.Equal(4, passPlays);
        Assert.Equal(4, runPlays);
        Assert.InRange(attempts, 0, passPlays);
        Assert.InRange(completions, 0, attempts);
        Assert.InRange(interceptions, 0, attempts);
        Assert.InRange(pass.GetProperty("completionRate").GetDouble(), 0, 1);
        Assert.InRange(pass.GetProperty("interceptionRatePerAttempt").GetDouble(), 0, 1);
        Assert.InRange(pass.GetProperty("sackRatePerDropback").GetDouble(), 0, 1);
        Assert.InRange(pass.GetProperty("pressureRate").GetDouble(), 0, 1);
        Assert.Equal(
            overall.GetProperty("timeToPressure").GetProperty("count").GetInt32(),
            pass.GetProperty("pressuredDropbacks").GetInt32());
        Assert.Equal(attempts - completions - interceptions, pass.GetProperty("incompletions").GetInt32());

        JsonElement depth = overall.GetProperty("completionByDepth");
        Assert.Equal(3, depth.GetArrayLength());
        int depthAttempts = 0;
        foreach (JsonElement bucket in depth.EnumerateArray())
        {
            string name = bucket.GetProperty("bucket").GetString()!;
            Assert.Contains(name, DepthBucketNames, StringComparer.Ordinal);
            int bucketAttempts = bucket.GetProperty("attempts").GetInt32();
            int bucketCompletions = bucket.GetProperty("completions").GetInt32();
            Assert.InRange(bucketCompletions, 0, bucketAttempts);
            Assert.InRange(bucket.GetProperty("completionRate").GetDouble(), 0, 1);
            depthAttempts += bucketAttempts;
        }

        Assert.Equal(attempts, depthAttempts);

        JsonElement pressure = overall.GetProperty("completionByPressure");
        Assert.Equal(2, pressure.GetArrayLength());
        int pressureAttempts = 0;
        foreach (JsonElement bucket in pressure.EnumerateArray())
        {
            Assert.Contains(
                bucket.GetProperty("bucket").GetString(),
                PressureBucketNames,
                StringComparer.Ordinal);
            Assert.Equal(2.25, bucket.GetProperty("thresholdMeters").GetDouble());
            int bucketAttempts = bucket.GetProperty("attempts").GetInt32();
            Assert.InRange(bucket.GetProperty("completions").GetInt32(), 0, bucketAttempts);
            Assert.InRange(bucket.GetProperty("completionRate").GetDouble(), 0, 1);
            pressureAttempts += bucketAttempts;
        }

        Assert.Equal(attempts, pressureAttempts);
        Assert.Equal(attempts, overall.GetProperty("timeToThrow").GetProperty("count").GetInt32());
        Assert.Equal(attempts, overall.GetProperty("passingEfficiency").GetProperty("attempts").GetInt32());
        Assert.Equal(runPlays, overall.GetProperty("rushing").GetProperty("carries").GetInt32());
        Assert.True(overall.GetProperty("rushing").GetProperty("handoffs").GetInt32() >= 0);
        Assert.True(overall.GetProperty("pass").GetProperty("sackEvents").GetInt32() >= 0);
        Assert.Equal(JsonValueKind.Array, overall.GetProperty("passOutcomes").ValueKind);
        Assert.Equal(JsonValueKind.Array, overall.GetProperty("passReasons").ValueKind);
        Assert.Equal(
            runPlays,
            overall.GetProperty("rushing").GetProperty("yardsPerCarry").GetProperty("count").GetInt32());
        Assert.InRange(overall.GetProperty("rushing").GetProperty("stuffedRate").GetDouble(), 0, 1);
        Assert.InRange(overall.GetProperty("rushing").GetProperty("explosiveRate").GetDouble(), 0, 1);
        Assert.InRange(overall.GetProperty("tackling").GetProperty("brokenRatePerAttempt").GetDouble(), 0, 1);
        Assert.InRange(overall.GetProperty("blocking").GetProperty("shedRate").GetDouble(), 0, 1);
        Assert.InRange(overall.GetProperty("fumbles").GetProperty("ratePerPlay").GetDouble(), 0, 1);

        JsonElement blocking = overall.GetProperty("blocking");
        Assert.True(blocking.GetProperty("completedEngagements").GetInt32() <=
            blocking.GetProperty("engagements").GetInt32());
        Assert.Equal(
            blocking.GetProperty("completedEngagements").GetInt32(),
            blocking.GetProperty("durationSeconds").GetProperty("count").GetInt32());

        JsonElement variability = overall.GetProperty("variability");
        Assert.True(variability.GetProperty("uniqueTerminalTicks").GetInt32() >= 1);
        Assert.True(variability.GetProperty("uniqueYardageOutcomes").GetInt32() >= 1);
        Assert.True(variability.GetProperty("netYardsStdDev").GetDouble() >= 0);
        Assert.Equal(playCount, overall.GetProperty("netYards").GetProperty("count").GetInt32());

        Assert.Equal(2, root.GetProperty("byOffense").GetArrayLength());
        Assert.Equal(2, root.GetProperty("byShell").GetArrayLength());
        int groupedPlays = 0;
        foreach (JsonElement group in root.GetProperty("byOffense").EnumerateArray())
        {
            groupedPlays += group.GetProperty("summary").GetProperty("plays").GetProperty("plays").GetInt32();
        }

        Assert.Equal(playCount, groupedPlays);
    }

    [Theory]
    [InlineData("--seeds", "0")]
    [InlineData("--seeds", "501")]
    [InlineData("--seeds", "not-a-number")]
    [InlineData("--offense-pool", "")]
    [InlineData("--offense-pool", "shotgun-slants,")]
    [InlineData("--offense-pool", "shotgun slants")]
    [InlineData("--offense-pool", "shotgun-slants,shotgun-slants")]
    [InlineData("--defense-pool", "cover1/../cover2")]
    [InlineData("--ability-profile", "bogus")]
    [InlineData("--ability-profile", "")]
    public void Calibrate_RejectsInvalidOptions(string option, string value)
    {
        CliRun run = CliTestSupport.Run(
            "calibrate", option, value, "--plays-root", PlaysRoot);
        Assert.Equal(CliExitCodes.UsageError, run.ExitCode);
        Assert.Contains(option, run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Calibrate_RejectsUnknownOption()
    {
        CliRun run = CliTestSupport.Run(
            "calibrate", "--bogus", "value", "--plays-root", PlaysRoot);
        Assert.Equal(CliExitCodes.UsageError, run.ExitCode);
        Assert.Contains("--bogus", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Calibrate_RejectsSeedRangeOverflowAndMissingFixtures()
    {
        CliRun overflow = CliTestSupport.Run(
            "calibrate",
            "--seeds", "2",
            "--base-seed", ulong.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--offense-pool", "shotgun-slants",
            "--defense-pool", "cover1",
            "--plays-root", PlaysRoot);
        Assert.Equal(CliExitCodes.UsageError, overflow.ExitCode);
        Assert.Contains("--base-seed", overflow.Stderr, StringComparison.Ordinal);

        string missingRoot = Path.Combine(Path.GetTempPath(), $"opengridiron-missing-{Guid.NewGuid():N}");
        CliRun missing = CliTestSupport.Run(
            "calibrate", "--seeds", "1", "--plays-root", missingRoot);
        Assert.Equal(CliExitCodes.UsageError, missing.ExitCode);
        Assert.Contains("could not be read", missing.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Calibrate_WritesJsonReportToOutputFile()
    {
        string path = CliTestSupport.NewTemporaryPath();
        try
        {
            CliRun run = Run(
                "calibrate",
                "--seeds", "1",
                "--offense-pool", "shotgun-slants",
                "--defense-pool", "cover1",
                "--output", path);
            Assert.Equal(CliExitCodes.Success, run.ExitCode);
            Assert.Contains("CALIBRATE OK", run.Stdout, StringComparison.Ordinal);
            Assert.Equal(string.Empty, run.Stderr);

            using JsonDocument report = JsonDocument.Parse(File.ReadAllText(path));
            Assert.Equal("opengridiron.calibrate", report.RootElement.GetProperty("format").GetString());
            Assert.Equal(1, report.RootElement.GetProperty("performance").GetProperty("repetitions").GetInt32());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Calibrate_HumanOutputReportsCoreDistributions()
    {
        CliRun run = Run(
            "calibrate",
            "--seeds", "1",
            "--offense-pool", "shotgun-qb-draw",
            "--defense-pool", "cover2");
        Assert.Equal(CliExitCodes.Success, run.ExitCode);
        Assert.Equal(string.Empty, run.Stderr);
        Assert.Contains("CALIBRATE OK", run.Stdout, StringComparison.Ordinal);
        Assert.Contains("OVERALL_PASS", run.Stdout, StringComparison.Ordinal);
        Assert.Contains("OVERALL_DEPTH_", run.Stdout, StringComparison.Ordinal);
        Assert.Contains("OVERALL_RUSH", run.Stdout, StringComparison.Ordinal);
        Assert.Contains("handoffs=", run.Stdout, StringComparison.Ordinal);
        Assert.Contains("OVERALL_VARIABILITY", run.Stdout, StringComparison.Ordinal);
        Assert.Contains("MATCHUP offense=shotgun-qb-draw defense=cover2 shell=Cover2", run.Stdout,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("elite-offense")]
    [InlineData("elite-defense")]
    [InlineData("mismatch-wr-cb")]
    [InlineData("weak-ol")]
    public void Calibrate_AbilityProfileIsRecordedAndDeterministic(string profile)
    {
        string[] arguments =
        [
            "calibrate",
            "--seeds", "1",
            "--base-seed", "6100",
            "--offense-pool", "shotgun-slants,shotgun-qb-draw",
            "--defense-pool", "cover1",
            "--ability-profile", profile,
            "--json",
            "--plays-root", PlaysRoot
        ];

        CliRun first = CliTestSupport.Run(arguments);
        CliRun second = CliTestSupport.Run(arguments);

        Assert.Equal(CliExitCodes.Success, first.ExitCode);
        Assert.Equal(string.Empty, first.Stderr);
        Assert.Equal(CliExitCodes.Success, second.ExitCode);
        JsonElement report = first.Json();
        Assert.Equal(profile, report.GetProperty("request").GetProperty("abilityProfile").GetString());
        int overrideCount = report.GetProperty("request").GetProperty("abilityOverrideCount").GetInt32();
        if (profile == "default")
        {
            Assert.Equal(0, overrideCount);
        }
        else
        {
            Assert.True(overrideCount > 0, "A named ability profile must attach overrides.");
        }
        Assert.Equal(
            report.GetProperty("digest").GetString(),
            second.Json().GetProperty("digest").GetString());
        Assert.Equal(
            report.GetProperty("matchups").GetRawText(),
            second.Json().GetProperty("matchups").GetRawText());
    }

    [Fact]
    public void Calibrate_ExplicitDefaultAbilityProfileMatchesTheImplicitDefault()
    {
        CliRun implicitDefault = Run(
            "calibrate",
            "--seeds", "1",
            "--offense-pool", "shotgun-slants",
            "--defense-pool", "cover1",
            "--json");
        CliRun explicitDefault = Run(
            "calibrate",
            "--seeds", "1",
            "--offense-pool", "shotgun-slants",
            "--defense-pool", "cover1",
            "--ability-profile", "default",
            "--json");

        Assert.Equal(CliExitCodes.Success, implicitDefault.ExitCode);
        Assert.Equal(CliExitCodes.Success, explicitDefault.ExitCode);
        Assert.Equal(
            implicitDefault.Json().GetProperty("digest").GetString(),
            explicitDefault.Json().GetProperty("digest").GetString());
        Assert.Equal("default", explicitDefault.Json()
            .GetProperty("request").GetProperty("abilityProfile").GetString());
    }

    [Fact]
    public void Calibrate_DiagnosticsDoNotChangeCalibrationFactsOrTheDigest()
    {
        string[] arguments =
        [
            "calibrate",
            "--seeds", "1",
            "--base-seed", "6200",
            "--offense-pool", "shotgun-slants,shotgun-qb-draw",
            "--defense-pool", "cover1,cover3",
            "--json",
            "--plays-root", PlaysRoot
        ];

        CliRun without = CliTestSupport.Run(arguments);
        CliRun with = CliTestSupport.Run([.. arguments, "--diagnostics"]);

        Assert.Equal(CliExitCodes.Success, without.ExitCode);
        Assert.Equal(CliExitCodes.Success, with.ExitCode);
        JsonElement baseline = without.Json();
        JsonElement enabled = with.Json();
        Assert.False(baseline.GetProperty("request").GetProperty("includeDecisionDiagnostics").GetBoolean());
        Assert.True(enabled.GetProperty("request").GetProperty("includeDecisionDiagnostics").GetBoolean());
        Assert.Equal(
            baseline.GetProperty("overall").GetRawText(),
            enabled.GetProperty("overall").GetRawText());
        Assert.Equal(
            baseline.GetProperty("matchups").GetRawText(),
            enabled.GetProperty("matchups").GetRawText());
        Assert.Equal(baseline.GetProperty("digest").GetString(), enabled.GetProperty("digest").GetString());
        Assert.False(baseline.TryGetProperty("diagnostics", out _));
        JsonElement diagnostics = enabled.GetProperty("diagnostics");
        Assert.True(diagnostics.GetProperty("samples").GetInt32() >= 0);
        Assert.Equal(JsonValueKind.Array, diagnostics.GetProperty("roles").ValueKind);
    }

    [Fact]
    public void Calibrate_BlitzAndZonePoolsUseTheDeclaredCoverageShells()
    {
        CliRun run = Run(
            "calibrate",
            "--seeds", "1",
            "--offense-pool", "shotgun-slants",
            "--defense-pool", "cover1-blitz,cover3-blitz,cover3",
            "--json");

        Assert.Equal(CliExitCodes.Success, run.ExitCode);
        Assert.Equal(string.Empty, run.Stderr);
        JsonElement report = run.Json();
        JsonElement matchups = report.GetProperty("matchups");
        Assert.Equal(3, matchups.GetArrayLength());
        Assert.Equal("cover1-blitz", matchups[0].GetProperty("defense").GetString());
        Assert.Equal("Man", matchups[0].GetProperty("shell").GetString());
        Assert.Equal("cover3-blitz", matchups[1].GetProperty("defense").GetString());
        Assert.Equal("Cover3", matchups[1].GetProperty("shell").GetString());
        Assert.Equal("cover3", matchups[2].GetProperty("defense").GetString());
        Assert.Equal("Cover3", matchups[2].GetProperty("shell").GetString());

        JsonElement byShell = report.GetProperty("byShell");
        Assert.Equal(2, byShell.GetArrayLength());
        Assert.Equal("Man", byShell[0].GetProperty("group").GetString());
        Assert.Equal("Cover3", byShell[1].GetProperty("group").GetString());
    }

    [Fact]
    public void Calibrate_FallsBackToTheIdShellWhenADefenseOmitsTheShell()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"opengridiron-shell-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            File.Copy(
                Path.Combine(PlaysRoot, "shotgun-slants.offense.json"),
                Path.Combine(directory, "shotgun-slants.offense.json"));
            JsonObject defense = JsonNode.Parse(
                File.ReadAllText(Path.Combine(PlaysRoot, "cover2.defense.json")))!.AsObject();
            defense.Remove("shell");
            File.WriteAllText(
                Path.Combine(directory, "cover2.defense.json"), defense.ToJsonString());

            CliRun run = CliTestSupport.Run(
                "calibrate",
                "--seeds", "1",
                "--offense-pool", "shotgun-slants",
                "--defense-pool", "cover2",
                "--plays-root", directory,
                "--json");

            Assert.Equal(CliExitCodes.Success, run.ExitCode);
            Assert.Equal(string.Empty, run.Stderr);
            JsonElement matchup = run.Json().GetProperty("matchups")[0];
            Assert.Equal("cover2", matchup.GetProperty("defense").GetString());
            Assert.Equal("Cover2", matchup.GetProperty("shell").GetString());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static CliRun Run(params string[] arguments) =>
        CliTestSupport.Run([.. arguments, "--plays-root", PlaysRoot]);
}

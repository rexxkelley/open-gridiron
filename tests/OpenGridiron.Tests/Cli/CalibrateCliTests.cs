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

    [Fact]
    public void Calibrate_PairedSeedsReuseIdenticalSeedWindowAndEmitBaselineDeltas()
    {
        CliRun run = Run(
            "calibrate",
            "--seeds", "3",
            "--base-seed", "7000",
            "--paired-seeds",
            "--offense-pool", "shotgun-slants,shotgun-verticals",
            "--defense-pool", "v2-cover-1,v2-quarters",
            "--json");

        Assert.Equal(CliExitCodes.Success, run.ExitCode);
        Assert.Equal(string.Empty, run.Stderr);

        JsonElement report = run.Json();
        JsonElement request = report.GetProperty("request");
        Assert.True(request.GetProperty("pairedSeeds").GetBoolean());
        Assert.Equal("center", request.GetProperty("hash").GetString());
        Assert.Equal(0.0, request.GetProperty("ballSpotYMeters").GetDouble(), 6);

        JsonElement matchups = report.GetProperty("matchups");
        Assert.Equal(4, matchups.GetArrayLength());
        foreach (JsonElement matchup in matchups.EnumerateArray())
        {
            Assert.Equal(7000UL, matchup.GetProperty("seedStart").GetUInt64());
            Assert.Equal(7002UL, matchup.GetProperty("seedEnd").GetUInt64());
        }

        Assert.False(matchups[0].TryGetProperty("pairedBaseline", out _));
        JsonElement paired = matchups[1].GetProperty("pairedBaseline");
        Assert.Equal("v2-cover-1", paired.GetProperty("baselineDefense").GetString());
        Assert.Equal(3, paired.GetProperty("pairedSeeds").GetInt32());
        Assert.Equal(3, paired.GetProperty("netYardsDelta").GetProperty("count").GetInt32());

        double expectedMeanDelta =
            matchups[1].GetProperty("summary").GetProperty("netYards").GetProperty("mean").GetDouble() -
            matchups[0].GetProperty("summary").GetProperty("netYards").GetProperty("mean").GetDouble();
        Assert.Equal(expectedMeanDelta, paired.GetProperty("netYardsDelta").GetProperty("mean").GetDouble(), 6);
        Assert.Equal(2, report.GetProperty("byDefense").GetArrayLength());
    }

    [Fact]
    public void Calibrate_CoverageV2FlagSelectsAllBuiltInInstallsAndReportsActiveBinding()
    {
        CliRun run = Run(
            "calibrate",
            "--seeds", "1",
            "--base-seed", "5000",
            "--offense-pool", "shotgun-trips-stick",
            "--coverage-v2",
            "--json");

        Assert.Equal(CliExitCodes.Success, run.ExitCode);
        Assert.Equal(string.Empty, run.Stderr);

        JsonElement report = run.Json();
        JsonElement request = report.GetProperty("request");
        Assert.True(request.GetProperty("coverageV2Selected").GetBoolean());
        Assert.Equal(13, request.GetProperty("defensePool").GetArrayLength());

        JsonElement matchups = report.GetProperty("matchups");
        Assert.Equal(13, matchups.GetArrayLength());
        foreach (JsonElement matchup in matchups.EnumerateArray())
        {
            string defense = matchup.GetProperty("defense").GetString()!;
            Assert.StartsWith("v2-", defense, StringComparison.Ordinal);
            Assert.Equal("coverage-v2", matchup.GetProperty("defenseSource").GetString());
            Assert.True(matchup.GetProperty("coverageV2Active").GetBoolean());
            string expectedDist = defense == "v2-cover-6" ? "1x3+1" : "3x1+1";
            Assert.Equal(expectedDist, matchup.GetProperty("coverageDistribution").GetString());
            Assert.Equal(64, matchup.GetProperty("coverageInstallDigest").GetString()!.Length);
            Assert.False(string.IsNullOrWhiteSpace(matchup.GetProperty("offenseFamily").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(matchup.GetProperty("coverageFamily").GetString()));
        }

        CliRun flipped = Run(
            "calibrate",
            "--seeds", "1",
            "--base-seed", "5000",
            "--offense-pool", "shotgun-trips-stick",
            "--defense-pool", "v2-cover-3-match,v2-cover-6",
            "--strength-call", "flip",
            "--json");
        Assert.Equal(CliExitCodes.Success, flipped.ExitCode);
        JsonElement flippedMatchups = flipped.Json().GetProperty("matchups");
        Assert.False(flippedMatchups[0].GetProperty("coverageV2Active").GetBoolean());
        Assert.Equal("1x3+1", flippedMatchups[0].GetProperty("coverageDistribution").GetString());
        Assert.True(flippedMatchups[1].GetProperty("coverageV2Active").GetBoolean());
        Assert.Equal("3x1+1", flippedMatchups[1].GetProperty("coverageDistribution").GetString());
    }

    [Fact]
    public void Calibrate_OutcomesAndTargetShareByReadAndSlotHaveConsistentDenominators()
    {
        CliRun run = Run(
            "calibrate",
            "--seeds", "4",
            "--base-seed", "9100",
            "--paired-seeds",
            "--offense-pool", "shotgun-slants,shotgun-verticals",
            "--defense-pool", "v2-cover-1,v2-cover-3-match",
            "--down", "3",
            "--yards-to-gain", "7",
            "--json");

        Assert.Equal(CliExitCodes.Success, run.ExitCode);
        Assert.Equal(string.Empty, run.Stderr);

        JsonElement overall = run.Json().GetProperty("overall");
        int totalPlays = overall.GetProperty("plays").GetProperty("plays").GetInt32();
        JsonElement outcomes = overall.GetProperty("outcomes");
        Assert.Equal(3, outcomes.GetProperty("down").GetInt32());
        Assert.Equal(7, outcomes.GetProperty("yardsToGain").GetInt32());
        Assert.Equal(7.0, outcomes.GetProperty("successThresholdYards").GetDouble(), 6);
        Assert.InRange(outcomes.GetProperty("successes").GetInt32(), 0, totalPlays);
        Assert.InRange(outcomes.GetProperty("explosivePlays").GetInt32(), 0, totalPlays);
        Assert.InRange(outcomes.GetProperty("negativePlays").GetInt32(), 0, totalPlays);
        Assert.InRange(outcomes.GetProperty("successRate").GetDouble(), 0, 1);
        Assert.InRange(outcomes.GetProperty("explosiveRate").GetDouble(), 0, 1);
        Assert.InRange(outcomes.GetProperty("negativeRate").GetDouble(), 0, 1);

        int passAttempts = overall.GetProperty("pass").GetProperty("attempts").GetInt32();
        JsonElement targetShare = overall.GetProperty("targetShare");
        Assert.Equal(passAttempts, targetShare.GetProperty("attempts").GetInt32());

        string[] allowedReadLabels = ["read-1", "read-2", "read-3", "read-4", "read-5", "checkdown", "unknown"];
        int readAttemptSum = 0;
        double readShareSum = 0;
        foreach (JsonElement read in targetShare.GetProperty("byRead").EnumerateArray())
        {
            Assert.Contains(read.GetProperty("read").GetString(), allowedReadLabels, StringComparer.Ordinal);
            int attempts = read.GetProperty("attempts").GetInt32();
            Assert.True(attempts > 0);
            readAttemptSum += attempts;
            readShareSum += read.GetProperty("targetShare").GetDouble();
            Assert.InRange(read.GetProperty("completionRate").GetDouble(), 0, 1);
            Assert.Equal(attempts, read.GetProperty("releaseSeparation").GetProperty("count").GetInt32());
        }

        Assert.Equal(passAttempts, readAttemptSum);
        if (passAttempts > 0)
        {
            Assert.Equal(1.0, readShareSum, 6);
        }

        int slotAttemptSum = 0;
        double slotShareSum = 0;
        foreach (JsonElement slot in targetShare.GetProperty("bySlot").EnumerateArray())
        {
            int attempts = slot.GetProperty("attempts").GetInt32();
            slotAttemptSum += attempts;
            slotShareSum += slot.GetProperty("targetShare").GetDouble();
            Assert.Equal(attempts, slot.GetProperty("releaseSeparation").GetProperty("count").GetInt32());
            Assert.InRange(
                slot.GetProperty("availableSeparationAtRelease").GetProperty("count").GetInt32(),
                attempts,
                passAttempts);
        }

        Assert.Equal(passAttempts, slotAttemptSum);
        if (passAttempts > 0)
        {
            Assert.Equal(1.0, slotShareSum, 6);
        }
    }

    [Fact]
    public void Calibrate_OptInHashAndFieldConditioningChangeBallSpotAndDigest()
    {
        CliRun center = Run(
            "calibrate",
            "--seeds", "2",
            "--base-seed", "4100",
            "--offense-pool", "shotgun-trips-stick",
            "--defense-pool", "v2-quarters",
            "--json");
        CliRun leftHash = Run(
            "calibrate",
            "--seeds", "2",
            "--base-seed", "4100",
            "--offense-pool", "shotgun-trips-stick",
            "--defense-pool", "v2-quarters",
            "--hash", "left",
            "--json");
        CliRun rightHash = Run(
            "calibrate",
            "--seeds", "2",
            "--base-seed", "4100",
            "--offense-pool", "shotgun-trips-stick",
            "--defense-pool", "v2-quarters",
            "--hash", "right",
            "--los-yards", "85",
            "--attack-sign", "-1",
            "--json");

        Assert.Equal(CliExitCodes.Success, center.ExitCode);
        Assert.Equal(CliExitCodes.Success, leftHash.ExitCode);
        Assert.Equal(CliExitCodes.Success, rightHash.ExitCode);

        JsonElement centerReq = center.Json().GetProperty("request");
        Assert.Equal("center", centerReq.GetProperty("hash").GetString());
        Assert.False(centerReq.GetProperty("fullField").GetBoolean());
        Assert.Equal(0.0, centerReq.GetProperty("ballSpotYMeters").GetDouble(), 6);

        JsonElement leftReq = leftHash.Json().GetProperty("request");
        Assert.Equal("left", leftReq.GetProperty("hash").GetString());
        Assert.True(leftReq.GetProperty("fullField").GetBoolean());
        Assert.True(leftReq.GetProperty("ballSpotYMeters").GetDouble() > 2.5);

        JsonElement rightReq = rightHash.Json().GetProperty("request");
        Assert.Equal("right", rightReq.GetProperty("hash").GetString());
        Assert.True(rightReq.GetProperty("fullField").GetBoolean());
        Assert.Equal(85.0, rightReq.GetProperty("lineOfScrimmageYards").GetDouble(), 6);
        Assert.Equal(-1, rightReq.GetProperty("attackSign").GetInt32());
        Assert.True(rightReq.GetProperty("ballSpotYMeters").GetDouble() > 2.5);

        Assert.NotEqual(
            center.Json().GetProperty("digest").GetString(),
            leftHash.Json().GetProperty("digest").GetString());
    }

    [Fact]
    public void Calibrate_ExportsPracticalRepresentativeReplaysVerifiedByPlayVerify()
    {
        string replaysDir = Path.Combine(Path.GetTempPath(), $"opengridiron-cal-replays-{Guid.NewGuid():N}");
        try
        {
            CliRun defaultConditionRun = Run(
                "calibrate",
                "--seeds", "3",
                "--base-seed", "6400",
                "--paired-seeds",
                "--offense-pool", "shotgun-slants",
                "--defense-pool", "v2-cover-1",
                "--json");
            Assert.Equal(CliExitCodes.Success, defaultConditionRun.ExitCode);
            JsonElement defaultReps = defaultConditionRun.Json().GetProperty("matchups")[0].GetProperty("representatives");
            Assert.InRange(defaultReps.GetArrayLength(), 1, 3);
            Assert.Equal("median", defaultReps[0].GetProperty("category").GetString());
            Assert.Contains("play --offense shotgun-slants --defense v2-cover-1",
                defaultReps[0].GetProperty("playCommand").GetString(), StringComparison.Ordinal);

            CliRun exported = Run(
                "calibrate",
                "--seeds", "3",
                "--base-seed", "6400",
                "--paired-seeds",
                "--offense-pool", "shotgun-slants",
                "--defense-pool", "v2-cover-1,v2-quarters",
                "--hash", "left",
                "--replays-dir", replaysDir,
                "--json");

            Assert.Equal(CliExitCodes.Success, exported.ExitCode);
            Assert.Equal(string.Empty, exported.Stderr);

            foreach (JsonElement matchup in exported.Json().GetProperty("matchups").EnumerateArray())
            {
                JsonElement reps = matchup.GetProperty("representatives");
                Assert.InRange(reps.GetArrayLength(), 1, 3);
                var seenSeeds = new HashSet<ulong>();
                foreach (JsonElement rep in reps.EnumerateArray())
                {
                    Assert.True(seenSeeds.Add(rep.GetProperty("seed").GetUInt64()));
                    Assert.False(rep.TryGetProperty("playCommand", out _));
                    Assert.Contains("calibrate --seeds 1", rep.GetProperty("calibrateCommand").GetString(),
                        StringComparison.Ordinal);

                    string finalHash = rep.GetProperty("finalHash").GetString()!;
                    Assert.Equal(64, finalHash.Length);
                    Assert.True(rep.GetProperty("replaySupported").GetBoolean());

                    string replayFile = rep.GetProperty("replayFile").GetString()!;
                    Assert.True(File.Exists(replayFile));

                    CliRun verified = CliTestSupport.Run("play-verify", replayFile);
                    Assert.Equal(CliExitCodes.Success, verified.ExitCode);
                    Assert.Contains("PLAY_VERIFY_OK", verified.Stdout, StringComparison.Ordinal);
                    Assert.Contains($"sha256={finalHash}", verified.Stdout, StringComparison.Ordinal);
                }
            }
        }
        finally
        {
            if (Directory.Exists(replaysDir))
            {
                Directory.Delete(replaysDir, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("--hash", "bogus")]
    [InlineData("--los-yards", "0")]
    [InlineData("--los-yards", "100")]
    [InlineData("--los-yards", "NaN")]
    [InlineData("--attack-sign", "0")]
    [InlineData("--strength-call", "bogus")]
    [InlineData("--protection-slide", "bogus")]
    [InlineData("--down", "0")]
    [InlineData("--down", "5")]
    [InlineData("--yards-to-gain", "0")]
    [InlineData("--yards-to-gain", "100")]
    public void Calibrate_RejectsInvalidMatchupOptions(string option, string value)
    {
        CliRun run = CliTestSupport.Run(
            "calibrate", option, value, "--plays-root", PlaysRoot);
        Assert.Equal(CliExitCodes.UsageError, run.ExitCode);
        Assert.Contains(option, run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Calibrate_RejectsCoverageV2WithDefensePool()
    {
        CliRun run = CliTestSupport.Run(
            "calibrate", "--coverage-v2", "--defense-pool", "cover1", "--plays-root", PlaysRoot);
        Assert.Equal(CliExitCodes.UsageError, run.ExitCode);
        Assert.Contains("--coverage-v2", run.Stderr, StringComparison.Ordinal);
    }

    private static CliRun Run(params string[] arguments) =>
        CliTestSupport.Run([.. arguments, "--plays-root", PlaysRoot]);
}

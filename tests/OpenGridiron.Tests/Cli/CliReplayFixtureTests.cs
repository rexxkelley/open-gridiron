// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using OpenGridiron.Cli;
using Xunit;

namespace OpenGridiron.Tests.Cli;

public sealed class CliReplayFixtureTests
{
    [Fact]
    public void Seed42Fixture_RecordsVerifiesAndPinsCanonicalHashes()
    {
        string recording = CliTestSupport.NewTemporaryPath();
        try
        {
            CliRun record = CliTestSupport.Run(
                "record",
                "--scenario", CliTestSupport.ScenarioPath,
                "--output", recording,
                "--build-id", CliTestSupport.FixtureBuildId,
                "--environment-id", CliTestSupport.FixtureEnvironmentId,
                "--json");

            Assert.Equal(CliExitCodes.Success, record.ExitCode);
            Assert.Equal(string.Empty, record.Stderr);
            JsonElement recorded = record.Json();
            Assert.True(recorded.GetProperty("ok").GetBoolean());
            Assert.Equal(22, recorded.GetProperty("playerCount").GetInt32());
            Assert.Equal(3, recorded.GetProperty("ticks").GetInt32());
            Assert.Equal(3, recorded.GetProperty("finalTick").GetInt64());
            Assert.Equal(2, recorded.GetProperty("appliedCommandCount").GetInt32());
            Assert.Equal(2, recorded.GetProperty("eventCount").GetInt32());
            Assert.Equal(CliTestSupport.FixtureTickZeroHash, recorded.GetProperty("tickZeroHash").GetString());
            Assert.Equal(CliTestSupport.FixtureFinalHash, recorded.GetProperty("finalHash").GetString());

            CliRun verify = CliTestSupport.Run(
                "verify", recording,
                "--expected-hash", CliTestSupport.FixtureFinalHash,
                "--build-id", CliTestSupport.FixtureBuildId,
                "--environment-id", CliTestSupport.FixtureEnvironmentId,
                "--json");

            Assert.Equal(CliExitCodes.Success, verify.ExitCode);
            Assert.Equal(string.Empty, verify.Stderr);
            JsonElement verified = verify.Json();
            Assert.True(verified.GetProperty("verified").GetBoolean());
            Assert.Equal(3, verified.GetProperty("ticksVerified").GetInt32());
            Assert.Equal(CliTestSupport.FixtureFinalHash, verified.GetProperty("finalHash").GetString());
            Assert.Equal(CliTestSupport.FixtureFinalHash, verified.GetProperty("expectedHash").GetString());
            Assert.Equal(22, verified.GetProperty("finalSnapshot").GetProperty("players").GetArrayLength());
        }
        finally
        {
            File.Delete(recording);
        }
    }

    [Fact]
    public void CheckedInRecording_VerifiesWithFixtureIdentityAndExpectedHash()
    {
        CliRun verify = CliTestSupport.Run(
            "verify", CliTestSupport.RecordingPath,
            "--expected-hash", CliTestSupport.FixtureFinalHash,
            "--build-id", CliTestSupport.FixtureBuildId,
            "--environment-id", CliTestSupport.FixtureEnvironmentId,
            "--json");

        Assert.Equal(CliExitCodes.Success, verify.ExitCode);
        JsonElement result = verify.Json();
        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.True(result.GetProperty("verified").GetBoolean());
        Assert.Equal(CliTestSupport.FixtureTickZeroHash, result.GetProperty("tickZeroHash").GetString());
        Assert.Equal(CliTestSupport.FixtureFinalHash, result.GetProperty("finalHash").GetString());

        JsonElement playerOne = result.GetProperty("finalSnapshot").GetProperty("players")[0];
        Assert.Equal(1, playerOne.GetProperty("playerId").GetInt32());
        Assert.Equal(1.0, playerOne.GetProperty("velocityMetersPerSecond").GetProperty("y").GetDouble(), 12);
        Assert.Equal(0.0, playerOne.GetProperty("velocityMetersPerSecond").GetProperty("x").GetDouble(), 12);
        Assert.Equal(Math.PI / 2, playerOne.GetProperty("headingRadians").GetDouble(), 12);
    }

    [Fact]
    public void CheckedInRecording_OrdersIdleTickBetweenAppliedTicks()
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(CliTestSupport.RecordingPath));
        JsonElement ticks = document.RootElement.GetProperty("ticks");
        Assert.Equal(3, ticks.GetArrayLength());
        Assert.Equal(1, ticks[0].GetProperty("tick").GetInt64());
        Assert.Equal(1, ticks[0].GetProperty("appliedCommands").GetArrayLength());
        Assert.Equal(1, ticks[0].GetProperty("events").GetArrayLength());
        Assert.Equal(1, ticks[0].GetProperty("appliedCommands")[0].GetProperty("sequence").GetInt64());
        Assert.Equal(2, ticks[1].GetProperty("tick").GetInt64());
        Assert.Equal(0, ticks[1].GetProperty("appliedCommands").GetArrayLength());
        Assert.Equal(0, ticks[1].GetProperty("events").GetArrayLength());
        Assert.Equal(3, ticks[2].GetProperty("tick").GetInt64());
        Assert.Equal(2, ticks[2].GetProperty("appliedCommands")[0].GetProperty("sequence").GetInt64());
        Assert.Equal("MovementIntentApplied", ticks[2].GetProperty("events")[0].GetProperty("kind").GetString());
    }

    [Fact]
    public void TwoEqualLiveRuns_ReportIdenticalCommittedOutput()
    {
        string[] arguments =
        [
            "simulate",
            "--scenario", CliTestSupport.ScenarioPath,
            "--build-id", CliTestSupport.FixtureBuildId,
            "--environment-id", CliTestSupport.FixtureEnvironmentId,
            "--json"
        ];

        CliRun first = CliTestSupport.Run(arguments);
        CliRun second = CliTestSupport.Run(arguments);

        Assert.Equal(CliExitCodes.Success, first.ExitCode);
        Assert.Equal(CliExitCodes.Success, second.ExitCode);
        Assert.Equal(first.Stdout, second.Stdout);
        Assert.Equal(CliTestSupport.FixtureTickZeroHash, first.Json().GetProperty("tickZeroHash").GetString());
        Assert.Equal(CliTestSupport.FixtureFinalHash, first.Json().GetProperty("finalHash").GetString());
    }

    [Fact]
    public void Inspect_ReportsCompatibilityWithoutRequiringIt()
    {
        CliRun compatible = CliTestSupport.Run(
            "inspect", CliTestSupport.RecordingPath,
            "--build-id", CliTestSupport.FixtureBuildId,
            "--environment-id", CliTestSupport.FixtureEnvironmentId,
            "--json");
        Assert.Equal(CliExitCodes.Success, compatible.ExitCode);
        JsonElement compatibleJson = compatible.Json();
        Assert.True(compatibleJson.GetProperty("compatibleWithCurrent").GetBoolean());
        Assert.Equal(22, compatibleJson.GetProperty("playerCount").GetInt32());
        Assert.Equal(3, compatibleJson.GetProperty("ticks").GetInt32());
        Assert.Equal(2, compatibleJson.GetProperty("appliedCommandCount").GetInt32());

        CliRun foreign = CliTestSupport.Run("inspect", CliTestSupport.RecordingPath, "--json");
        Assert.Equal(CliExitCodes.Success, foreign.ExitCode);
        JsonElement foreignJson = foreign.Json();
        Assert.False(foreignJson.GetProperty("compatibleWithCurrent").GetBoolean());
        Assert.Contains(
            "build", foreignJson.GetProperty("incompatibility").GetString(), StringComparison.OrdinalIgnoreCase);
    }
}

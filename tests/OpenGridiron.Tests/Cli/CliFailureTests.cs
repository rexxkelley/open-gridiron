// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using OpenGridiron.Cli;
using Xunit;

namespace OpenGridiron.Tests.Cli;

public sealed class CliFailureTests
{
    [Fact]
    public void Verify_AlteredExpectedHash_ReturnsVerificationFailure()
    {
        string wrong = new('0', 64);
        CliRun run = CliTestSupport.Run(
            "verify", CliTestSupport.RecordingPath,
            "--expected-hash", wrong,
            "--build-id", CliTestSupport.FixtureBuildId,
            "--environment-id", CliTestSupport.FixtureEnvironmentId,
            "--json");

        Assert.Equal(CliExitCodes.VerificationFailed, run.ExitCode);
        Assert.Contains("Expected final hash", run.Stderr, StringComparison.Ordinal);
        Assert.Contains(CliTestSupport.FixtureFinalHash, run.Stderr, StringComparison.Ordinal);
        Assert.False(run.Json().GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void Verify_IncompatibleBuildHeader_ReturnsIncompatible()
    {
        string path = CliTestSupport.MutateRecording(root =>
            root["metadata"]!["buildId"] = "tampered-build");
        try
        {
            CliRun run = CliTestSupport.Run(
                "verify", path,
                "--build-id", CliTestSupport.FixtureBuildId,
                "--environment-id", CliTestSupport.FixtureEnvironmentId);

            Assert.Equal(CliExitCodes.Incompatible, run.ExitCode);
            Assert.Contains("build", run.Stderr, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("tampered-build", run.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Verify_IncompatibleEnvironmentHeader_ReturnsIncompatible()
    {
        string path = CliTestSupport.MutateRecording(root =>
            root["metadata"]!["environmentId"] = "tampered-environment");
        try
        {
            CliRun run = CliTestSupport.Run(
                "verify", path,
                "--build-id", CliTestSupport.FixtureBuildId,
                "--environment-id", CliTestSupport.FixtureEnvironmentId);

            Assert.Equal(CliExitCodes.Incompatible, run.ExitCode);
            Assert.Contains("environment", run.Stderr, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("tampered-environment", run.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Verify_UnsupportedFormatVersion_ReturnsIncompatible()
    {
        string path = CliTestSupport.MutateRecording(root =>
            root["formatVersion"] = 2);
        try
        {
            CliRun run = CliTestSupport.Run(
                "verify", path,
                "--build-id", CliTestSupport.FixtureBuildId,
                "--environment-id", CliTestSupport.FixtureEnvironmentId);

            Assert.Equal(CliExitCodes.Incompatible, run.ExitCode);
            Assert.Contains("format version 2", run.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Verify_MalformedRecording_ReturnsMalformedInput()
    {
        string path = CliTestSupport.NewTemporaryPath();
        try
        {
            File.WriteAllText(path, "{\"format\":\"opengridiron.replay\",\"formatVersion\":1");
            CliRun run = CliTestSupport.Run(
                "verify", path,
                "--build-id", CliTestSupport.FixtureBuildId,
                "--environment-id", CliTestSupport.FixtureEnvironmentId);

            Assert.Equal(CliExitCodes.MalformedInput, run.ExitCode);
            Assert.Contains("Malformed recording", run.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Verify_CorruptCheckpoint_ReturnsMalformedInput()
    {
        string path = CliTestSupport.MutateRecording(root =>
            root["initialization"]!["checkpoint"] = Convert.ToBase64String(new byte[72]));
        try
        {
            CliRun run = CliTestSupport.Run(
                "verify", path,
                "--build-id", CliTestSupport.FixtureBuildId,
                "--environment-id", CliTestSupport.FixtureEnvironmentId);

            Assert.Equal(CliExitCodes.MalformedInput, run.ExitCode);
            Assert.Contains("initial hash does not match", run.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Verify_StateDivergence_ReportsFirstDivergingTick()
    {
        string path = CliTestSupport.MutateRecording(root =>
            root["ticks"]![0]!["appliedCommands"]![0]!["intent"]!["longitudinal"] = 0.0);
        try
        {
            CliRun run = CliTestSupport.Run(
                "verify", path,
                "--build-id", CliTestSupport.FixtureBuildId,
                "--environment-id", CliTestSupport.FixtureEnvironmentId);

            Assert.Equal(CliExitCodes.VerificationFailed, run.ExitCode);
            Assert.Contains("First divergence at tick 1", run.Stderr, StringComparison.Ordinal);
            Assert.Contains("state hash", run.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Verify_EventDivergence_ReportsEventBeforeHash()
    {
        string path = CliTestSupport.MutateRecording(root =>
            root["ticks"]![0]!["events"]![0]!["playerId"] = 2);
        try
        {
            CliRun run = CliTestSupport.Run(
                "verify", path,
                "--build-id", CliTestSupport.FixtureBuildId,
                "--environment-id", CliTestSupport.FixtureEnvironmentId);

            Assert.Equal(CliExitCodes.VerificationFailed, run.ExitCode);
            Assert.Contains("First divergence at tick 1 (events)", run.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Verify_InvalidExpectedHashArgument_ReturnsUsageError()
    {
        CliRun run = CliTestSupport.Run(
            "verify", CliTestSupport.RecordingPath,
            "--expected-hash", "NOT-A-HASH",
            "--build-id", CliTestSupport.FixtureBuildId,
            "--environment-id", CliTestSupport.FixtureEnvironmentId);

        Assert.Equal(CliExitCodes.UsageError, run.ExitCode);
        Assert.Contains("--expected-hash", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_MissingFile_ReturnsMalformedInput()
    {
        string path = CliTestSupport.NewTemporaryPath();
        CliRun run = CliTestSupport.Run(
            "verify", path,
            "--build-id", CliTestSupport.FixtureBuildId,
            "--environment-id", CliTestSupport.FixtureEnvironmentId);

        Assert.Equal(CliExitCodes.MalformedInput, run.ExitCode);
        Assert.Contains("does not exist", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Record_DuplicateScheduledInput_ReturnsUsageError()
    {
        JsonNode scenario = JsonNode.Parse(File.ReadAllText(CliTestSupport.ScenarioPath))!;
        JsonArray inputs = scenario["inputs"]!.AsArray();
        inputs.Add(inputs[0]!.DeepClone());
        string path = CliTestSupport.NewTemporaryPath();
        string output = CliTestSupport.NewTemporaryPath();
        try
        {
            File.WriteAllText(path, scenario.ToJsonString());
            CliRun run = CliTestSupport.Run(
                "record",
                "--scenario", path,
                "--output", output,
                "--build-id", CliTestSupport.FixtureBuildId,
                "--environment-id", CliTestSupport.FixtureEnvironmentId);

            Assert.Equal(CliExitCodes.UsageError, run.ExitCode);
            Assert.Contains("more than one input", run.Stderr, StringComparison.Ordinal);
            Assert.False(File.Exists(output));
        }
        finally
        {
            File.Delete(path);
            File.Delete(output);
        }
    }

    [Fact]
    public void Simulate_InvalidPlayerCount_ReturnsUsageError()
    {
        CliRun run = CliTestSupport.Run("simulate", "--players", "23");
        Assert.Equal(CliExitCodes.UsageError, run.ExitCode);
        Assert.Contains("1 to 22", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Record_MissingOutput_ReturnsUsageError()
    {
        CliRun run = CliTestSupport.Run(
            "record",
            "--scenario", CliTestSupport.ScenarioPath,
            "--build-id", CliTestSupport.FixtureBuildId,
            "--environment-id", CliTestSupport.FixtureEnvironmentId);

        Assert.Equal(CliExitCodes.UsageError, run.ExitCode);
        Assert.Contains("--output", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_UnknownOption_ReturnsUsageError()
    {
        CliRun run = CliTestSupport.Run("simulate", "--unknown-option", "value");
        Assert.Equal(CliExitCodes.UsageError, run.ExitCode);
        Assert.Contains("Unknown option", run.Stderr, StringComparison.Ordinal);
    }
}

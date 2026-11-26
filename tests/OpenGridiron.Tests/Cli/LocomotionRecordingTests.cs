// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using OpenGridiron.Cli;
using Xunit;

namespace OpenGridiron.Tests.Cli;

public sealed class LocomotionRecordingTests
{
    [Fact]
    public void LocomotionScenario_RejectsFieldOutsidePositionPrecisionBudget()
    {
        JsonNode scenario = JsonNode.Parse(File.ReadAllText(CliTestSupport.ScenarioPath))!;
        scenario["backendId"] = "m1-locomotion-v1";
        scenario["configuration"]!["field"]!["widthMeters"] = 200_000_000;
        string file = CliTestSupport.NewTemporaryPath();
        try
        {
            File.WriteAllText(file, scenario.ToJsonString());
            CliRun run = CliTestSupport.Run("simulate", "--scenario", file);
            Assert.Equal(CliExitCodes.UsageError, run.ExitCode);
            Assert.Contains("1024 meters", run.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void AuthoredMovement_RoundTripsFacingLockAndRunoff_AndRejectsAlteredLock()
    {
        string root = CliTestSupport.RepoRoot();
        string scenario = Path.Combine(root, "content", "scenarios", "m1-practice.json");
        string pack = Path.Combine(root, "content", "base");
        string recording = CliTestSupport.NewTemporaryPath();
        try
        {
            CliRun record = CliTestSupport.Run("record", "--scenario", scenario, "--content", pack, "--output", recording);
            Assert.True(record.ExitCode == CliExitCodes.Success, record.Stderr);

            CliRun verify = CliTestSupport.Run("verify", recording, "--content", pack);
            Assert.True(verify.ExitCode == CliExitCodes.Success, verify.Stderr);

            JsonNode tape = JsonNode.Parse(File.ReadAllText(recording))!;
            Assert.Equal("m1-locomotion-v1", tape["metadata"]!["backendId"]!.GetValue<string>());
            Assert.Equal(5.0, tape["metadata"]!["configuration"]!["practiceRunoffMeters"]!.GetValue<double>());
            JsonNode intent = tape["ticks"]![2]!["appliedCommands"]![0]!["intent"]!;
            Assert.True(intent["keepFacing"]!.GetValue<bool>());
            const string checkpointMagic = "OGK2";
            byte[] checkpoint = Convert.FromBase64String(tape["initialization"]!["checkpoint"]!.GetValue<string>());
            Assert.Equal(checkpointMagic, System.Text.Encoding.ASCII.GetString(checkpoint, 0, checkpointMagic.Length));

            intent["keepFacing"] = false;
            File.WriteAllText(recording, tape.ToJsonString());
            CliRun altered = CliTestSupport.Run("verify", recording, "--content", pack);
            Assert.Equal(CliExitCodes.VerificationFailed, altered.ExitCode);
            Assert.Contains("tick 3", altered.Stderr, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            File.Delete(recording);
        }
    }
}

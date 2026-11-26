// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using OpenGridiron.Cli;
using Xunit;

namespace OpenGridiron.Tests.Cli;

public sealed class PassingReplayTests
{
    [Fact]
    public void PassingTapeReplaysAndDetectsAlteredCommand()
    {
        string path = CliTestSupport.NewTemporaryPath();
        try
        {
            CliRun record = CliTestSupport.Run("passing", "--output", path, "--json");
            Assert.True(record.ExitCode == CliExitCodes.Success, record.Stderr);
            var expected = record.Json();
            CliRun verify = CliTestSupport.Run("passing-verify", path, "--json");
            Assert.True(verify.ExitCode == CliExitCodes.Success, verify.Stderr);
            Assert.Equal(expected.GetProperty("finalHash").GetString(), verify.Json().GetProperty("finalHash").GetString());

            JsonNode tape = JsonNode.Parse(File.ReadAllText(path))!;
            tape["ticks"]![0]!["applied"] = new JsonArray();
            File.WriteAllText(path, tape.ToJsonString());
            CliRun altered = CliTestSupport.Run("passing-verify", path);
            Assert.Equal(CliExitCodes.VerificationFailed, altered.ExitCode);
            Assert.Contains("tick 1", altered.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }
}

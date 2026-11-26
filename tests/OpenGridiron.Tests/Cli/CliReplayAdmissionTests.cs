// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Cli;
using Xunit;

namespace OpenGridiron.Tests.Cli;

public sealed class CliReplayAdmissionTests
{
    [Theory]
    [InlineData(1, CliExitCodes.MalformedInput)]
    [InlineData(2, CliExitCodes.Success)]
    public void Verify_UsesUniqueControllerSequencesWithoutRequiringTickOrder(int earlySequence, int expected)
    {
        string path = CliTestSupport.MutateRecording(root =>
        {
            root["ticks"]![0]!["appliedCommands"]![0]!["sequence"] = earlySequence;
            root["ticks"]![2]!["appliedCommands"]![0]!["sequence"] = 1;
        });
        try
        {
            CliRun run = Verify(path);
            Assert.Equal(expected, run.ExitCode);
            if (expected != CliExitCodes.Success)
            {
                Assert.Contains("repeats sequence", run.Stderr, StringComparison.Ordinal);
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Verify_RejectsRelabelledSyntheticPack()
    {
        string path = CliTestSupport.MutateRecording(root => root["initialization"]!["contentPackId"] = "og.fake.pack");
        try
        {
            CliRun run = Verify(path);
            Assert.Equal(CliExitCodes.Incompatible, run.ExitCode);
            Assert.Contains("built-in drill", run.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Verify_RejectsDuplicateJsonMembers()
    {
        string path = CliTestSupport.NewTemporaryPath();
        try
        {
            string valid = File.ReadAllText(CliTestSupport.RecordingPath);
            File.WriteAllText(path, "{\"formatVersion\":1," + valid[1..]);
            CliRun run = Verify(path);
            Assert.Equal(CliExitCodes.MalformedInput, run.ExitCode);
            Assert.Contains("Malformed recording", run.Stderr, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static CliRun Verify(string path) =>
        CliTestSupport.Run("verify", path, "--build-id", CliTestSupport.FixtureBuildId,
            "--environment-id", CliTestSupport.FixtureEnvironmentId);
}

// SPDX-License-Identifier: Apache-2.0

using Xunit;

namespace OpenGridiron.Tests.Cli;

/// <summary>M5 practice session command: consecutive scripted plays terminate and summarize.</summary>
public sealed class PracticeCliTests
{
    [Fact]
    public void PracticeSessionRunsConsecutivePlaysToTerminal()
    {
        (int exit, string output, string error) = Run("practice", "--plays", "6", "--seed", "42");
        Assert.Equal(0, exit);
        Assert.Contains("PRACTICE_SESSION_OK plays=6", output);
        Assert.Contains("run_plays=2", output);
        Assert.Contains("PRACTICE_PLAY n=0", output);
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void PracticeSessionRunsOneHundredPlaysWithoutFailure()
    {
        (int exit, string output, string _) = Run("practice", "--plays", "100", "--seed", "7");
        Assert.Equal(0, exit);
        Assert.Contains("PRACTICE_SESSION_OK plays=100", output);
        Assert.DoesNotContain("PRACTICE_FAILED", output);
    }

    private static (int Exit, string Output, string Error) Run(params string[] arguments)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        string[] full = [.. arguments, "--plays-root", FindPlaysRoot()];
        int exit = global::OpenGridiron.Cli.CliApplication.Run(full, stdout, stderr);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static string FindPlaysRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "OpenGridiron.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "content", "base", "plays");
    }
}

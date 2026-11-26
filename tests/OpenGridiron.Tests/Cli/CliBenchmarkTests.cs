// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using OpenGridiron.Cli;
using Xunit;

namespace OpenGridiron.Tests.Cli;

public sealed class CliBenchmarkTests
{
    [Fact]
    public void Benchmark_ReportsMeasurementsAndRepeatableFinalHash()
    {
        string[] arguments =
        [
            "benchmark", "--players", "22", "--ticks", "200", "--warmup", "20", "--seed", "42", "--json"
        ];

        CliRun first = CliTestSupport.Run(arguments);
        CliRun second = CliTestSupport.Run(arguments);

        Assert.Equal(CliExitCodes.Success, first.ExitCode);
        Assert.Equal(string.Empty, first.Stderr);
        Assert.Equal(CliExitCodes.Success, second.ExitCode);

        JsonElement result = first.Json();
        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(22, result.GetProperty("playerCount").GetInt32());
        Assert.Equal(200, result.GetProperty("ticks").GetInt32());
        Assert.Equal(20, result.GetProperty("warmupTicks").GetInt32());
        Assert.Equal(220, result.GetProperty("finalTick").GetInt64());
        Assert.True(result.GetProperty("wallMilliseconds").GetDouble() > 0);
        Assert.True(result.GetProperty("ticksPerSecond").GetDouble() > 0);
        Assert.True(result.GetProperty("p50Microseconds").GetDouble() > 0);
        Assert.True(result.GetProperty("p95Microseconds").GetDouble() >= result.GetProperty("p50Microseconds").GetDouble());
        Assert.True(result.GetProperty("p99Microseconds").GetDouble() >= result.GetProperty("p95Microseconds").GetDouble());
        Assert.True(result.GetProperty("allocatedBytes").GetInt64() >= 0);
        Assert.Equal(64, result.GetProperty("finalHash").GetString()!.Length);
        Assert.Equal(
            result.GetProperty("finalHash").GetString(),
            second.Json().GetProperty("finalHash").GetString());
    }

    [Fact]
    public void Benchmark_InvalidTickCount_ReturnsUsageError()
    {
        CliRun run = CliTestSupport.Run("benchmark", "--ticks", "0");
        Assert.Equal(CliExitCodes.UsageError, run.ExitCode);
        Assert.Contains("--ticks", run.Stderr, StringComparison.Ordinal);
    }
}

// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Cli;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation;
using Xunit;

namespace OpenGridiron.Tests;

public sealed class BootstrapSmokeTests
{
    [Fact]
    public void SimulationRuntimeInfo_UsesContractsBaseline()
    {
        string summary = SimulationRuntimeInfo.GetStatusSummary();

        Assert.Contains(BootstrapMetadata.ProductName, summary, StringComparison.Ordinal);
        Assert.Contains(BootstrapMetadata.BaselineVersion, summary, StringComparison.Ordinal);
        Assert.Contains(BootstrapMetadata.CoreLicense, summary, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData]
    [InlineData("--smoke")]
    [InlineData("smoke")]
    public void CliApplication_Smoke_ReturnsZeroAndWritesMarker(params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int exitCode = CliApplication.Run(args, stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Contains("OPENGRIDIRON_CLI_SMOKE_OK:", stdout.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, stderr.ToString());
    }

    [Fact]
    public void CliApplication_Version_ReturnsZero()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int exitCode = CliApplication.Run(["--version"], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Contains(BootstrapMetadata.BaselineVersion, stdout.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, stderr.ToString());
    }

    [Fact]
    public void CliApplication_Help_ReturnsZero()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int exitCode = CliApplication.Run(["--help"], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Contains("Usage:", stdout.ToString(), StringComparison.Ordinal);
        Assert.Equal(string.Empty, stderr.ToString());
    }

    [Fact]
    public void CliApplication_UnknownArgument_ReturnsNonZero()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        int exitCode = CliApplication.Run(["--unknown-flag"], stdout, stderr);

        Assert.NotEqual(0, exitCode);
        Assert.Equal(string.Empty, stdout.ToString());
        Assert.Contains("Unknown arguments:", stderr.ToString(), StringComparison.Ordinal);
    }
}

// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation;

namespace OpenGridiron.Cli;

public static class Program
{
    public static int Main(string[] args) =>
        CliApplication.Run(args, Console.Out, Console.Error);
}

public static class CliApplication
{
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);

        if (args.Length == 0 || (args.Length == 1 && args[0] is "--smoke" or "smoke"))
        {
            stdout.WriteLine($"OPENGRIDIRON_CLI_SMOKE_OK: {SimulationRuntimeInfo.GetStatusSummary()}");
            return 0;
        }

        if (args.Length == 1 && args[0] is "--version" or "-v")
        {
            stdout.WriteLine($"{BootstrapMetadata.ProductName} {BootstrapMetadata.BaselineVersion}");
            return 0;
        }

        if (args.Length == 1 && args[0] is "--help" or "-h")
        {
            stdout.WriteLine("OpenGridiron CLI (M0-01 Bootstrap)");
            stdout.WriteLine("Usage:");
            stdout.WriteLine("  OpenGridiron.Cli [--smoke]     Run bootstrap smoke check");
            stdout.WriteLine("  OpenGridiron.Cli --version     Print bootstrap version");
            stdout.WriteLine("  OpenGridiron.Cli --help        Show this help");
            return 0;
        }

        stderr.WriteLine($"Unknown arguments: {string.Join(' ', args)}");
        stderr.WriteLine("Run with --help for usage.");
        return 2;
    }
}

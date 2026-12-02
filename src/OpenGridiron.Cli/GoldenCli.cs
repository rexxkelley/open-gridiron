// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenGridiron.Cli;

internal static class GoldenCli
{
    private const string Configuration =
#if DEBUG
        "Debug";
#else
        "Release";
#endif

    internal static int Run(IReadOnlyList<string> arguments, TextWriter stdout, TextWriter stderr)
    {
        CliArguments args = CliArguments.Parse(arguments,
            new HashSet<string>(StringComparer.Ordinal) { "--corpus", "--out", "--source-commit", "--plays-root" },
            new HashSet<string>(StringComparer.Ordinal) { "--bench" });
        if (args.Positionals.Count != 0)
        {
            throw new CliUsageException("golden accepts options only.");
        }

        bool benchmark = args.Has("--bench");
        string? source = args.Optional("--source-commit");
        string? destination = args.Optional("--out");
        if (benchmark)
        {
            if (source is not null || destination is not null || Configuration != "Release")
            {
                throw new CliUsageException("golden --bench requires a Release build and accepts --corpus and --plays-root.");
            }
        }
        else if (source is not { Length: 40 or 64 } || !source.All(char.IsAsciiHexDigitLower) ||
            string.IsNullOrWhiteSpace(destination))
        {
            throw new CliUsageException("golden export requires --out and --source-commit with a full lowercase Git object ID.");
        }

        byte[] corpus = BoundedFile.Read(args.Require("--corpus"), 512 * 1024, "golden corpus");
        GoldenPlay[] plays = GoldenCorpus.Read(corpus).Resolve(args.Optional("--plays-root") ?? "content/base/plays");
        return benchmark
            ? Benchmark(plays, stdout, stderr)
            : Export(plays, destination!, source!, Sha256(corpus), stdout, stderr);
    }

    private static int Export(GoldenPlay[] plays, string destination, string source, string corpusHash,
        TextWriter stdout, TextWriter stderr)
    {
        string output = Directory.CreateDirectory(destination).FullName;
        DirectoryInfo staging = Directory.CreateDirectory(Path.Combine(output, $".golden-{Guid.NewGuid():N}"));
        try
        {
            var cases = new List<GoldenManifestCase>(plays.Length);
            foreach (GoldenPlay play in plays)
            {
                try
                {
                    using var trace = new MemoryStream();
                    GoldenOutcome outcome = GoldenTrace.Write(play, trace);
                    ReadOnlySpan<byte> bytes = trace.GetBuffer().AsSpan(0, checked((int)trace.Length));
                    string file = play.Case.Id + ".json.gz";
                    using var storage = File.Create(Path.Combine(staging.FullName, file));
                    using var gzip = new GZipStream(storage, CompressionLevel.Optimal);
                    gzip.Write(bytes);
                    cases.Add(new GoldenManifestCase(play.Case.Id, file, Sha256(bytes), outcome));
                }
                catch (GoldenTickLimitException error)
                {
                    stderr.WriteLine(error.Message);
                }
            }

            if (cases.Count != plays.Length)
            {
                return CliExitCodes.VerificationFailed;
            }

            var manifest = new
            {
                format = "opengridiron.golden-manifest",
                schemaVersion = 1,
                sourceCommit = source,
                corpusSha256 = corpusHash,
                build = new
                {
                    id = CliIdentity.DefaultBuildId,
                    configuration = typeof(GoldenCli).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration
                },
                environment = new
                {
                    id = CliIdentity.DefaultEnvironmentId,
                    os = RuntimeInformation.OSDescription,
                    architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                    runtime = RuntimeInformation.FrameworkDescription,
                    vectorHardwareAccelerated = System.Numerics.Vector.IsHardwareAccelerated,
                    fma = System.Runtime.Intrinsics.X86.Fma.IsSupported
                },
                cases
            };
            foreach (GoldenManifestCase entry in cases)
            {
                File.Move(Path.Combine(staging.FullName, entry.File), Path.Combine(output, entry.File), overwrite: true);
            }
            string path = Path.Combine(output, "manifest.json");
            BoundedFile.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(manifest, GoldenJson.Indented));
            stdout.WriteLine(FormattableString.Invariant($"GOLDEN OK cases={cases.Count} manifest={path}"));
            return CliExitCodes.Success;
        }
        finally
        {
            staging.Delete(recursive: true);
        }
    }

    private static int Benchmark(GoldenPlay[] plays, TextWriter stdout, TextWriter stderr)
    {
        const int measuredPasses = 3;
        int samples = plays.Length * measuredPasses;
        var milliseconds = new List<double>(samples);
        var ticks = new List<long>(samples);
        var allocations = new List<long>(samples);
        try
        {
            foreach (GoldenPlay play in plays)
            {
                GoldenTrace.RunWithoutDiagnostics(play);
            }

            for (int pass = 0; pass < measuredPasses; pass++)
            {
                foreach (GoldenPlay play in plays)
                {
                    long start = Stopwatch.GetTimestamp();
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long count = GoldenTrace.RunWithoutDiagnostics(play);
                    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                    double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    milliseconds.Add(elapsed);
                    ticks.Add(count);
                    allocations.Add(allocated);
                }
            }
        }
        catch (GoldenTickLimitException error)
        {
            stderr.WriteLine(error.Message);
            return CliExitCodes.VerificationFailed;
        }

        milliseconds.Sort();
        ticks.Sort();
        allocations.Sort();
        stdout.WriteLine(FormattableString.Invariant(
            $"GOLDEN BENCH cases={plays.Length} warmups={plays.Length} plays={samples} configuration={Configuration} environment={CliIdentity.DefaultEnvironmentId}"));
        stdout.WriteLine(FormattableString.Invariant(
            $"wallMsPerPlay p50={Percentile(milliseconds, 0.50):F3} p95={Percentile(milliseconds, 0.95):F3}"));
        stdout.WriteLine(FormattableString.Invariant(
            $"ticksPerPlay mean={ticks.Average():F2} p50={Percentile(ticks, 0.50)} p95={Percentile(ticks, 0.95)}"));
        stdout.WriteLine(FormattableString.Invariant(
            $"allocatedBytesPerPlay mean={allocations.Average():F0} p50={Percentile(allocations, 0.50)} p95={Percentile(allocations, 0.95)}"));
        return CliExitCodes.Success;
    }

    private static T Percentile<T>(List<T> sorted, double percentile) =>
        sorted[(int)Math.Ceiling(sorted.Count * percentile) - 1];

    private static string Sha256(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private sealed record GoldenManifestCase(string Id, string File, string Sha256, GoldenOutcome Outcome);
}

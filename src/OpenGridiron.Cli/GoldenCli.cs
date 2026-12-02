// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.IO.Compression;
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
            new HashSet<string>(StringComparer.Ordinal)
            {
                "--corpus", "--out", "--source-commit", "--plays-root", "--max-seeds", "--los-x", "--attack-sign"
            },
            new HashSet<string>(StringComparer.Ordinal) { "--bench", "--search", "--tree-clean", "--allow-dirty" });
        string playsRoot = args.Optional("--plays-root") ?? "content/base/plays";
        if (args.Has("--search"))
        {
            if (args.Has("--bench") || args.Has("--corpus") || args.Has("--out") || args.Has("--source-commit") ||
                args.Has("--tree-clean") || args.Has("--allow-dirty"))
            {
                throw new CliUsageException("golden --search accepts --max-seeds, --plays-root, --los-x and --attack-sign.");
            }
            return GoldenSearch.Run(args, playsRoot, stdout);
        }
        if (args.Positionals.Count != 0 || args.Has("--max-seeds") || args.Has("--los-x") || args.Has("--attack-sign"))
        {
            throw new CliUsageException("Seed search requires golden --search.");
        }

        bool benchmark = args.Has("--bench");
        string? source = args.Optional("--source-commit");
        string? destination = args.Optional("--out");
        if (benchmark)
        {
            if (source is not null || destination is not null || args.Has("--tree-clean") ||
                args.Has("--allow-dirty") || Configuration != "Release")
            {
                throw new CliUsageException("golden --bench requires a Release build and accepts --corpus and --plays-root.");
            }
        }
        else if (source is not { Length: 40 or 64 } || !source.All(char.IsAsciiHexDigitLower) ||
            string.IsNullOrWhiteSpace(destination))
        {
            throw new CliUsageException("golden export requires --out and --source-commit with a full lowercase Git object ID.");
        }

        if (!benchmark && !args.Has("--tree-clean") && !args.Has("--allow-dirty"))
        {
            throw new CliUsageException("golden export requires --tree-clean from generate.ps1, or --allow-dirty.");
        }

        byte[] bytes = BoundedFile.Read(args.Require("--corpus"), 512 * 1024, "golden corpus");
        GoldenCorpus corpus = GoldenCorpus.Read(bytes);
        if (!benchmark && corpus.SchemaVersion is not (2 or 3))
        {
            throw new CliUsageException("golden export requires a v2 or v3 corpus. Use the original v1 exporter for v1 traces.");
        }

        GoldenPlay[] plays = corpus.Resolve(playsRoot);
        if (benchmark && corpus.SchemaVersion == 1)
        {
            return Benchmark(plays, stdout, stderr);
        }

        var rejections = new GoldenRejections();
        try
        {
            GoldenSelection[] selected = GoldenCorpus.Select(plays, rejections);
            return benchmark
                ? Benchmark(Array.ConvertAll(selected, static entry => entry.Play), stdout, stderr)
                : Export(selected, corpus.SchemaVersion, destination!, source!, Sha256(bytes),
                    args.Has("--tree-clean"), rejections, stdout, stderr);
        }
        catch (Exception error) when (error is GoldenTickLimitException or GoldenSeedLimitException)
        {
            stderr.WriteLine(error.Message);
            return CliExitCodes.VerificationFailed;
        }
    }

    private static int Export(GoldenSelection[] selected, int schemaVersion, string destination, string source, string corpusHash,
        bool treeClean, GoldenRejections rejections, TextWriter stdout, TextWriter stderr)
    {
        string output = Directory.CreateDirectory(destination).FullName;
        string generation = $"generation-{Guid.NewGuid():N}";
        DirectoryInfo staging = Directory.CreateDirectory(Path.Combine(output, "." + generation));
        try
        {
            var cases = new List<GoldenManifestCase>(selected.Length);
            foreach (GoldenSelection entry in selected)
            {
                GoldenPlay play = entry.Play;
                GoldenOutcome result = entry.Outcome;
                using var trace = new MemoryStream();
                GoldenOutcome outcome = GoldenTrace.Write(play, trace, schemaVersion);
                if (outcome.MinimumMargin != result.MinimumMargin || !outcome.Outcomes.SequenceEqual(result.Outcomes))
                {
                    stderr.WriteLine($"GOLDEN trace and seed inspection disagree for case={play.Case.Id}.");
                    return CliExitCodes.VerificationFailed;
                }
                ReadOnlySpan<byte> bytes = trace.GetBuffer().AsSpan(0, checked((int)trace.Length));
                string file = play.Case.Id + ".json.gz";
                using var storage = File.Create(Path.Combine(staging.FullName, file));
                using var gzip = new GZipStream(storage, CompressionLevel.Optimal);
                gzip.Write(bytes);
                cases.Add(new GoldenManifestCase(play.Case.Id, file, Sha256(bytes),
                    entry.RequestedSeed, play.Case.Seed, outcome));
            }

            var manifest = new
            {
                format = "opengridiron.golden-manifest",
                schemaVersion,
                sourceCommit = source,
                treeClean,
                corpusSha256 = corpusHash,
                generation,
                build = new
                {
                    id = CliIdentity.DefaultBuildId,
                    configuration = Configuration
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
                rejectedCases = rejections.Count,
                timedOutCases = rejections.TimedOut,
                rejectedCasesBySite = rejections.Sites,
                cases
            };
            Directory.Move(staging.FullName, Path.Combine(output, generation));
            string path = Path.Combine(output, $"manifest.v{schemaVersion}.json");
            BoundedFile.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(manifest, GoldenJson.Indented));
            stdout.WriteLine(FormattableString.Invariant($"GOLDEN OK cases={cases.Count} {rejections} manifest={path}"));
            return CliExitCodes.Success;

        }
        finally
        {
            if (Directory.Exists(staging.FullName))
            {
                staging.Delete(recursive: true);
            }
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

    private sealed record GoldenManifestCase(string Id, string File, string Sha256,
        ulong RequestedSeed, ulong Seed, GoldenOutcome Outcome);
}

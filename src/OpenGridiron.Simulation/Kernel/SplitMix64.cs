// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using OpenGridiron.Contracts;

[assembly: InternalsVisibleTo("OpenGridiron.Tests")]
[assembly: InternalsVisibleTo("OpenGridiron.Cli")]

namespace OpenGridiron.Simulation.Kernel;

internal readonly record struct RandomStreamState(ulong Outcomes, ulong Intelligence, ulong WorldGeneration)
{
    internal RandomStreamState(DeterministicSeeds seeds) : this(seeds.Outcomes, seeds.Intelligence, seeds.WorldGeneration)
    {
    }
}

internal struct SplitMix64(ulong seed)
{
    private const ulong Increment = 0x9E3779B97F4A7C15UL;

    [ThreadStatic]
    internal static List<RandomDraw>? Recorder;

    internal ulong State { get; private set; } = seed;

    internal static ulong StateAfter(ulong seed, ulong draws) => unchecked(seed + Increment * draws);

    internal ulong Next([CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        unchecked
        {
            State += Increment;
            ulong value = State;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            value ^= value >> 31;
            Recorder?.Add(new RandomDraw(RelativeSite(file, line), value));
            return value;
        }
    }

    internal double NextUnitInterval([CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        (Next(file, line) >> 11) * (1.0 / (1UL << 53));

    private static string RelativeSite(string file, int line)
    {
        string path = file.Replace('\\', '/');
        int start = path.LastIndexOf("/src/", StringComparison.Ordinal);
        if (start < 0)
        {
            start = path.LastIndexOf("/tests/", StringComparison.Ordinal);
        }

        return FormattableString.Invariant($"{path[(start + 1)..]}:{line}");
    }
}

internal readonly record struct RandomDraw(string Site, ulong Value);

// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using OpenGridiron.Contracts;

[assembly: InternalsVisibleTo("OpenGridiron.Tests")]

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

    internal ulong State { get; private set; } = seed;

    internal static ulong StateAfter(ulong seed, ulong draws) => unchecked(seed + Increment * draws);

    internal ulong Next()
    {
        unchecked
        {
            State += Increment;
            ulong value = State;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            return value ^ (value >> 31);
        }
    }

    internal double NextUnitInterval() => (Next() >> 11) * (1.0 / (1UL << 53));
}

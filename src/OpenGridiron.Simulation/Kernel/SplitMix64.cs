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

    internal ulong Next(DrawSite site, int actor,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        ulong value = Next();
        Recorder?.Add(new RandomDraw(site, actor, value, RelativeFile(file), line));
        return value;
    }

    // Raw draws are used by fixtures that exercise the generator independently of a simulation site.
    internal ulong Next()
    {
        unchecked
        {
            State += Increment;
            ulong value = State;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
            value ^= value >> 31;
            return value;
        }
    }

    internal double NextUnitInterval(DrawSite site, int actor,
        [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        (Next(site, actor, file, line) >> 11) * (1.0 / (1UL << 53));

    internal double NextUnitInterval() => (Next() >> 11) * (1.0 / (1UL << 53));

    private static string RelativeFile(string file)
    {
        string path = file.Replace('\\', '/');
        int start = path.LastIndexOf("/src/", StringComparison.Ordinal);
        if (start < 0)
        {
            start = path.LastIndexOf("/tests/", StringComparison.Ordinal);
        }

        return path[(start + 1)..];
    }
}

internal enum DrawSite
{
    QbDispersionYaw,
    QbDispersionPitch,
    QbDispersionSpeed,
    CatchExecution,
    ContestedCatchExecution,
    TackleAttempt,
    SustainWrap,
    CarrierMoveCounter,
    ContactStrip,
    ThrowHitStrip,
    FumbleRecovery,
    WorldGenerationX,
    WorldGenerationY,
    RosterGeneration,
    ExhibitionProgression,
    ExhibitionKicking,
    ExhibitionMatch,
    KickingPhysics,
    LiveKickPlay,
    LiveKickoff,
    LivePlaceKick,
    KickReturnSimulation,
    SituationalCoach,
    BallExchange
}

internal readonly record struct RandomDraw(DrawSite Site, int Actor, ulong Value, string File, int Line);

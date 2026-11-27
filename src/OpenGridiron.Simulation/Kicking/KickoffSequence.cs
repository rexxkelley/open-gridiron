// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;

namespace OpenGridiron.Simulation.Kicking;

/// <summary>Committed ball and return state for one tick of an exhibition kickoff.</summary>
/// <param name="Tick">The exhibition tick that published this frame.</param>
/// <param name="BallPositionMeters">The flight position, or the carrier's ground position after fielding.</param>
/// <param name="FlightTargetMeters">The planned flight endpoint, for camera and returner framing.</param>
/// <param name="ElapsedTicks">Ticks since the kick.</param>
/// <param name="FlightTicks">Ticks through the qualifying fielding or dead-ball event.</param>
/// <param name="FirstGroundContact">The initial landing, available once the contact has committed.</param>
/// <param name="Fielded">Whether the receiver has fielded the ball for a live return.</param>
/// <param name="Outcome">The result once the ball is dead.</param>
/// <param name="Ruling">The ruling at the whistle, before any penalty election.</param>
public sealed record KickoffFrame(
    SimulationTick Tick, Vector3 BallPositionMeters, Vector3 FlightTargetMeters, int ElapsedTicks, int FlightTicks,
    (SimulationTick Tick, Vector3 PositionMeters)? FirstGroundContact, bool Fielded,
    KickOutcomeSnapshot? Outcome, PlayRuling? Ruling);

internal readonly record struct KickoffBallSample(float Seconds, Vector3 PositionMeters);

internal sealed class KickoffCapture
{
    internal List<KickoffBallSample> Flight { get; } = [];
    internal List<Vector3> ReturnPath { get; } = [];
    internal KickoffBallSample? FirstGround { get; set; }
}

internal sealed class KickoffSequence(
    long startTick, KickOutcomeSnapshot outcome, List<KickoffBallSample> flight, KickoffBallSample? firstGround,
    List<Vector3> returnPath)
{
    private const int TicksPerReturnStep = ExhibitionMatch.TickRateHz / KickReturnSimulation.StepsPerSecond;

    internal long StartTick { get; } = startTick;
    internal KickOutcomeSnapshot Outcome { get; } = outcome;
    internal int FlightTicks { get; } = ToTicks(flight[^1].Seconds);
    internal int ReturnTicks { get; } = Math.Max(0, returnPath.Count - 1) * TicksPerReturnStep;
    internal int EndTicks => FlightTicks + ReturnTicks;
    internal Vector3 FlightEndMeters => flight[^1].PositionMeters;

    // Legacy resolvers provide an endpoint and hang time but no post-bounce or return samples.
    internal static KickoffSequence FromOutcome(long tick, KickOutcomeSnapshot kick, Vector3 origin)
    {
        var endpoint = new KickoffBallSample(kick.HangTimeSeconds, kick.LandingSpotMeters);
        List<Vector3> path = [];
        if (kick.ResultKind == KickResultKind.Returned)
        {
            int steps = (int)MathF.Round(MathF.Max(1.8f, MathF.Abs(kick.ReturnYards) / 7.5f) *
                KickReturnSimulation.StepsPerSecond);
            for (int step = 0; step <= steps; step++)
            {
                path.Add(Vector3.Lerp(kick.LandingSpotMeters with { Z = 0 },
                    new Vector3(kick.FinalSpotXMeters, kick.LandingSpotMeters.Y, 0), (float)step / steps));
            }
        }

        return new KickoffSequence(tick, kick, [new(0, origin), endpoint],
            kick.ResultKind == KickResultKind.ShortOfLandingZone ? endpoint : null, path);
    }

    internal KickoffFrame Frame(long tick, PlayRuling? ruling)
    {
        int elapsed = (int)(tick - StartTick);
        bool fielded = ReturnTicks > 0 && elapsed >= FlightTicks;
        (SimulationTick, Vector3)? landing = firstGround is { } ground && elapsed >= ToTicks(ground.Seconds)
            ? (new SimulationTick(StartTick + ToTicks(ground.Seconds)), ground.PositionMeters)
            : null;
        return new KickoffFrame(new SimulationTick(tick), fielded ? SampleReturn(elapsed - FlightTicks) : SampleFlight(elapsed),
            FlightEndMeters, elapsed, FlightTicks, landing, fielded, ruling is null ? null : Outcome, ruling);
    }

    private Vector3 SampleFlight(int ticks)
    {
        if (ticks >= FlightTicks)
        {
            return FlightEndMeters;
        }

        float seconds = (float)ticks / ExhibitionMatch.TickRateHz;
        int index = flight.BinarySearch(new KickoffBallSample(seconds, default), FlightTimeComparer.Instance);
        if (index < 0)
        {
            index = ~index;
            KickoffBallSample before = flight[index - 1];
            KickoffBallSample after = flight[index];
            return Vector3.Lerp(before.PositionMeters, after.PositionMeters,
                (seconds - before.Seconds) / (after.Seconds - before.Seconds));
        }

        return flight[index].PositionMeters;
    }

    private Vector3 SampleReturn(int ticks)
    {
        int step = ticks / TicksPerReturnStep;
        return step >= returnPath.Count - 1 ? returnPath[^1] : Vector3.Lerp(returnPath[step], returnPath[step + 1],
            (float)(ticks % TicksPerReturnStep) / TicksPerReturnStep);
    }

    private static int ToTicks(float seconds) => (int)MathF.Ceiling(seconds * ExhibitionMatch.TickRateHz);

    private sealed class FlightTimeComparer : IComparer<KickoffBallSample>
    {
        internal static FlightTimeComparer Instance { get; } = new();
        public int Compare(KickoffBallSample x, KickoffBallSample y) => x.Seconds.CompareTo(y.Seconds);
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Kicking;

internal readonly record struct KickReturn(KickResultKind Result, float Yards, float FinalX);

internal static class KickReturnSimulation
{
    internal const int StepsPerSecond = 15;
    private const float ReturnStepSeconds = 1f / StepsPerSecond;
    private const float CatchCushionMeters = 3.5f;
    private const float TackleReachMeters = 1.05f;
    private const float DynamicSetupYards = 40;
    private const int CoverageCount = 6;

    internal static bool CanFieldKickoff(Vector3 ball, int attackSign, float flightSeconds, float sinceGround)
    {
        // Two returners start deep and split the width. On a skip kick they must close on the
        // second hop with time to get their hands down before the ball enters the end zone.
        float depth = ScrimmageSpots.Goal - ball.X * attackSign;
        float distance = new Vector2(depth - 7 * ScrimmageSpots.Yard, MathF.Abs(ball.Y) - 8).Length();
        return depth > 0 && ball.Z <= 1.3f && sinceGround >= 0.23f &&
            distance <= 1f + 7f * MathF.Max(0, flightSeconds - 1.65f);
    }

    internal static bool CanCatchPunt(Vector3 ball, int attackSign, float lineX, float hangTime)
    {
        float depth = ScrimmageSpots.Goal - ball.X * attackSign;
        float lineDepth = ScrimmageSpots.Goal - lineX * attackSign;
        float initialDepth = Math.Clamp(lineDepth - 43 * ScrimmageSpots.Yard, 7 * ScrimmageSpots.Yard, 45 * ScrimmageSpots.Yard);
        float distance = new Vector2(depth - initialDepth, ball.Y).Length();
        return depth > 0 && depth < 2 * ScrimmageSpots.Goal &&
            distance <= 1f + 7.5f * MathF.Max(0, hangTime - 0.55f);
    }

    internal static KickReturn Resolve(Vector3 fieldedAt, int attackSign, float lineX,
        float hangTime, bool kickoff, bool fairCatchSignaled, ulong seed, List<Vector3>? path = null)
    {
        // In return coordinates +X points upfield, from the receiving goal toward the kick team.
        Vector2 runner = new(ScrimmageSpots.Goal - attackSign * fieldedAt.X, -attackSign * fieldedAt.Y);
        float startDepth = runner.X;
        var random = new SplitMix64(seed);
        float burst = 7.9f + 2.1f * Unit(ref random);
        float vision = 0.75f + 1.85f * Unit(ref random);
        float teamLeverage = Unit(ref random);
        Span<CoveragePlayer> coverage = stackalloc CoveragePlayer[CoverageCount];
        float lineDepth = ScrimmageSpots.Goal - lineX * attackSign;
        for (int i = 0; i < coverage.Length; i++)
        {
            coverage[i] = AlignCoverage(i, runner, lineDepth, hangTime, kickoff, teamLeverage, ref random);
        }

        if (!kickoff && (fairCatchSignaled || WithinCatchCushion(runner, coverage)))
        {
            return new KickReturn(KickResultKind.FairCatch, 0, fieldedAt.X);
        }

        float lateralLimit = ScrimmageSpots.Sideline - 0.6f;
        float targetY = runner.Y;
        path?.Add(WorldPosition(runner, attackSign));
        for (int tick = 0; tick < 180; tick++)
        {
            float time = tick * ReturnStepSeconds;
            if (tick % 6 == 0)
            {
                targetY = FindLane(runner, coverage, time, vision, lateralLimit);
            }

            float speed = MathF.Min(burst, 2.6f + 5.4f * time);
            var heading = Vector2.Normalize(new Vector2(4.5f, targetY - runner.Y));
            runner += heading * speed * ReturnStepSeconds;
            runner.Y = Math.Clamp(runner.Y, -lateralLimit, lateralLimit);

            if (runner.X >= 2 * ScrimmageSpots.Goal)
            {
                runner.X = 2 * ScrimmageSpots.Goal;
                path?.Add(WorldPosition(runner, attackSign));
                break;
            }

            path?.Add(WorldPosition(runner, attackSign));
            var intercept = runner + heading * speed * 0.20f;
            if (AdvanceCoverage(coverage, runner, intercept, time))
            {
                break;
            }
        }

        return new KickReturn(KickResultKind.Returned, (runner.X - startDepth) / ScrimmageSpots.Yard,
            WorldPosition(runner, attackSign).X);
    }

    private static Vector3 WorldPosition(Vector2 runner, int attackSign) =>
        new(attackSign * (ScrimmageSpots.Goal - runner.X), -attackSign * runner.Y, 0);

    private static CoveragePlayer AlignCoverage(int index, Vector2 runner, float lineDepth, float hangTime,
        bool kickoff, float teamLeverage, ref SplitMix64 random)
    {
        bool safety = index == CoverageCount - 1;
        float lane = safety ? 0 : (index - 2) * 9f;
        float speed = 5.8f + 2.5f * Unit(ref random);
        float gap = Unit(ref random);
        float leverage = Unit(ref random);
        float sustainedBlocks = teamLeverage * teamLeverage * teamLeverage * teamLeverage;
        if (kickoff)
        {
            // Setup players cannot release during the flight. The kicker provides a deeper
            // contain angle while the other lanes negotiate the return team's setup blocks.
            float depth = safety ? lineDepth : DynamicSetupYards * ScrimmageSpots.Yard;
            float delay = safety ? 0.45f + 1.25f * sustainedBlocks * leverage :
                0.55f + 1.1f * leverage + 2.05f * sustainedBlocks;
            speed -= safety ? 1.1f : 0;
            return new CoveragePlayer(new Vector2(depth, lane + (gap - 0.5f) * 3), speed, delay);
        }

        bool gunner = index is 0 or 4;
        var start = new Vector2(lineDepth + (safety ? 13 : 0), lane);
        // A punt vice can delay a gunner's release before the catch. The returner's
        // nearby blockers must maintain their leverage through the catch to open a seam.
        float viceDelay = 2.0f * sustainedBlocks * sustainedBlocks * leverage;
        float release = gunner ? 0.24f + gap * 0.75f + viceDelay : 1.2f + gap;
        speed += gunner ? 0.45f : 0;
        float runDownfield = MathF.Max(0, hangTime - release) * speed * (gunner ? 1 : 0.77f);
        Vector2 position = MoveToward(start, runner, runDownfield);
        float blockDelay = 0.12f + 0.65f * leverage * teamLeverage + viceDelay;
        return new CoveragePlayer(position, speed, blockDelay);
    }

    private static bool WithinCatchCushion(Vector2 runner, ReadOnlySpan<CoveragePlayer> coverage)
    {
        foreach (CoveragePlayer defender in coverage)
        {
            if (Vector2.DistanceSquared(runner, defender.Position) < CatchCushionMeters * CatchCushionMeters)
            {
                return true;
            }
        }

        return false;
    }

    private static float FindLane(Vector2 runner, ReadOnlySpan<CoveragePlayer> coverage, float time, float vision, float limit)
    {
        float target = runner.Y;
        float best = float.NegativeInfinity;
        for (int cut = -1; cut <= 1; cut++)
        {
            float laneY = Math.Clamp(runner.Y + cut * 4f, -limit, limit);
            var ahead = new Vector2(runner.X + 6f, laneY);
            float space = 24;
            foreach (CoveragePlayer defender in coverage)
            {
                if (defender.Position.X >= runner.X - 1 && defender.ReleaseSeconds <= time + 0.75f)
                {
                    space = MathF.Min(space, Vector2.Distance(ahead, defender.Position));
                }
            }

            float score = space * vision - MathF.Abs(laneY - runner.Y) * 0.42f;
            if (score > best)
            {
                best = score;
                target = laneY;
            }
        }

        return target;
    }

    private static bool AdvanceCoverage(Span<CoveragePlayer> coverage, Vector2 runner, Vector2 intercept, float time)
    {
        for (int i = 0; i < coverage.Length; i++)
        {
            CoveragePlayer player = coverage[i];
            if (time < player.ReleaseSeconds)
            {
                continue;
            }

            // Close on the projected intercept and square up when close. Momentum limits
            // how quickly a defender can change direction after the returner cuts.
            Vector2 target = Vector2.DistanceSquared(runner, player.Position) < 9f ? runner : intercept;
            Vector2 desired = MoveToward(Vector2.Zero, (target - player.Position) / ReturnStepSeconds, player.Speed);
            Vector2 velocity = MoveToward(player.Velocity, desired, 16f * ReturnStepSeconds);
            Vector2 next = player.Position + velocity * ReturnStepSeconds;
            coverage[i] = player with { Position = next, Velocity = velocity };
            if (Vector2.DistanceSquared(runner, next) <= TackleReachMeters * TackleReachMeters ||
                Vector2.DistanceSquared(runner, player.Position) <= TackleReachMeters * TackleReachMeters)
            {
                return true;
            }
        }

        return false;
    }

    private static Vector2 MoveToward(Vector2 position, Vector2 target, float distance)
    {
        Vector2 offset = target - position;
        float length = offset.Length();
        return length <= distance ? target : position + offset * (distance / length);
    }

    internal static float Unit(ref SplitMix64 random) => (float)random.NextUnitInterval(DrawSite.KickReturnSimulation, -1);

    private readonly record struct CoveragePlayer(Vector2 Position, float Speed, float ReleaseSeconds, Vector2 Velocity = default);
}

internal readonly record struct OnsideContest(float ReceivingRead, float KickingSpeed, float ReceivingSpeed, float LaneShift)
{
    internal const float LegalTravelMeters = 10 * ScrimmageSpots.Yard;

    internal static OnsideContest Create(ulong seed)
    {
        var random = new SplitMix64(seed);
        return new OnsideContest(
            0.45f + 1.1f * KickReturnSimulation.Unit(ref random),
            6f + 2.4f * KickReturnSimulation.Unit(ref random),
            5f + 2.2f * KickReturnSimulation.Unit(ref random),
            (KickReturnSimulation.Unit(ref random) - 0.5f) * 4);
    }

    internal KickResultKind TryRecover(Vector3 localBall, float elapsed, bool crossedRestrainingLine)
    {
        if (localBall.Z > 1.3f)
        {
            return KickResultKind.None;
        }

        float receiver = Arrival(localBall, 11.8f * ScrimmageSpots.Yard, LaneShift, ReceivingRead, ReceivingSpeed);
        float kicker = crossedRestrainingLine
            ? Arrival(localBall, -0.4f, 0, 0.25f, KickingSpeed)
            : float.PositiveInfinity;
        if (MathF.Min(receiver, kicker) > elapsed)
        {
            return KickResultKind.None;
        }

        return kicker < receiver ? KickResultKind.OnsideRecoveredKicking : KickResultKind.OnsideRecoveredReceiving;
    }

    private static float Arrival(Vector3 ball, float setupX, float setupY, float reaction, float speed)
    {
        float lane = Math.Clamp(MathF.Round((ball.Y - setupY) / 4), -5, 5) * 4 + setupY;
        float meters = new Vector2(ball.X - setupX, ball.Y - lane).Length();
        return reaction + MathF.Max(0, meters - 0.75f) / speed;
    }
}

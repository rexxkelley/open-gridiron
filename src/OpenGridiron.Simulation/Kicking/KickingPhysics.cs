// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Kicking;

internal static class KickingPhysics
{
    private const float StepSeconds = 1f / 120f;
    private const int MaximumSteps = 12 * 120;
    private const float HoldDepthMeters = 7 * ScrimmageSpots.Yard;
    private const float PuntDepthMeters = 14 * ScrimmageSpots.Yard;
    private static readonly FootballProperties BallProperties = FootballProperties.Reference;
    private static readonly float EndLine = (float)FieldDimensions.Reference.EndLineXMeters;

    internal static KickOutcomeSnapshot Resolve(KickResolutionContext context, RulesetDefinition rules,
        KickerAttributes player, KickoffCapture? capture)
    {
        // Draw separate seeds so future flight or rush sampling cannot shift return or recovery behavior.
        var random = new SplitMix64(context.Seed);
        var launchRandom = new SplitMix64(random.Next(DrawSite.KickingPhysics, -1));
        var rushRandom = new SplitMix64(random.Next(DrawSite.KickingPhysics, -1));
        ulong returnSeed = random.Next(DrawSite.KickingPhysics, -1);
        int direction = context.KickingAttackSign;
        KickIntent intent = context.Intent;
        float line = ScrimmageSpots.WorldX(intent.Kind is KickKind.Kickoff or KickKind.OnsideKick
            ? rules.KickoffSpotYards : context.Snapshot.DownDistance.LineOfScrimmageYardsFromOwnGoal, direction);
        KickFlight flight = Launch(intent, direction, line, player, ref launchRandom);

        return intent.Kind switch
        {
            KickKind.FieldGoal or KickKind.ExtraPoint => ResolvePlaceKick(ref flight, intent.Kind, direction, line,
                rules, Rush.Create(intent.Kind, line, direction, player, ref rushRandom)),
            KickKind.Kickoff => ResolveKickoff(ref flight, direction, line, rules, returnSeed, capture),
            KickKind.OnsideKick => ResolveOnside(ref flight, direction, line, returnSeed),
            _ => ResolvePunt(ref flight, intent, direction, line, rules, returnSeed,
                Rush.Create(intent.Kind, line, direction, player, ref rushRandom))
        };
    }

    /// <summary>
    /// Launches a place kick from the holder's spot with the same leg, aim and strike model as the
    /// aggregate resolver, so the live field-goal phase keeps the established make rates.
    /// </summary>
    internal static BallSnapshot LaunchPlaceKick(KickIntent intent, int direction, float line,
        KickerAttributes player, ulong seed, out float speed, out float elevation)
    {
        var random = new SplitMix64(seed);
        KickFlight flight = Launch(intent, direction, line, player, ref random);
        speed = flight.LaunchSpeed;
        elevation = flight.LaunchElevation;
        return flight.Ball;
    }

    /// <summary>
    /// Forecasts the deterministic launch and first landing for a kick intent without consuming
    /// random state, resolving a rush or officiating a result. Presentation uses it for expected
    /// distance and aim feedback; the committed resolver remains the only outcome authority.
    /// </summary>
    internal static KickPreviewSnapshot Preview(KickResolutionContext context, RulesetDefinition rules,
        KickerAttributes player)
    {
        ArgumentNullException.ThrowIfNull(context.Snapshot);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(player);
        KickIntent intent = context.Intent;
        if (!intent.IsValid() || context.KickingAttackSign is not (-1 or 1))
        {
            throw new ArgumentException("The kick preview needs a valid intent and attack direction.", nameof(context));
        }

        int direction = context.KickingAttackSign;
        float line = ScrimmageSpots.WorldX(intent.Kind is KickKind.Kickoff or KickKind.OnsideKick
            ? rules.KickoffSpotYards : context.Snapshot.DownDistance.LineOfScrimmageYardsFromOwnGoal, direction);
        KickFlight flight = LaunchExpected(intent, direction, line, player);
        Vector3 origin = flight.Point;
        float plane = direction * EndLine;
        float? crossingY = null;
        float? crossingZ = null;

        // Same fine fixed step and bounds as the aggregate resolver, stopping at first ground or
        // boundary contact so the forecast describes the landing rather than a bounce.
        var bounds = new Vector2(150, ScrimmageSpots.Sideline);
        while (flight.TryAdvance(bounds, out BallStep step))
        {
            if (crossingY is null &&
                (step.SweepStart.X - plane) * direction < 0 &&
                (step.SweepEnd.X - plane) * direction >= 0)
            {
                float denominator = step.SweepEnd.X - step.SweepStart.X;
                if (MathF.Abs(denominator) > 0.000001f)
                {
                    float fraction = (plane - step.SweepStart.X) / denominator;
                    Vector3 crossing = Vector3.Lerp(step.SweepStart, step.SweepEnd, fraction);
                    crossingY = crossing.Y;
                    crossingZ = crossing.Z;
                }
            }

            if (step.GroundContact || step.OutOfBounds)
            {
                break;
            }
        }

        Vector3 landing = flight.Point;
        float deltaX = landing.X - origin.X;
        float deltaY = landing.Y - origin.Y;
        float carry = MathF.Sqrt(deltaX * deltaX + deltaY * deltaY);
        return new KickPreviewSnapshot(flight.LaunchSpeed, flight.LaunchElevation, flight.Elapsed,
            flight.MaxHeight, landing, carry, crossingY, crossingZ);
    }

    /// <summary>One fixed physics step of a kicked ball, shared by the aggregate and live place kicks.</summary>
    internal static BallStep StepBall(BallSnapshot ball, Vector2 bounds) =>
        FootballPhysics.Step(ball, BallProperties, bounds, StepSeconds);

    internal static float BallRadius => BallProperties.RadiusMeters;

    internal static float PlaceStepSeconds => StepSeconds;

    /// <summary>Reflects a ball off an upright or crossbar with the metal restitution used by both kick paths.</summary>
    internal static BallSnapshot DeflectOffPost(BallSnapshot ball, GoalpostCrossing hit)
    {
        const float metalRestitution = 0.56f;
        Vector3 velocity = ball.VelocityMetersPerSecond;
        float normalSpeed = Vector3.Dot(velocity, hit.ContactNormal);
        return ball with
        {
            PositionMeters = hit.Position + 0.001f * hit.ContactNormal,
            VelocityMetersPerSecond = 0.85f * (velocity - (1 + metalRestitution) * normalSpeed * hit.ContactNormal),
            AngularVelocityRadiansPerSecond = 0.7f * ball.AngularVelocityRadiansPerSecond
        };
    }

    /// <summary>
    /// The receiving team's spot after an unsuccessful field goal that it did not touch beyond the line:
    /// the spot of the kick, or its own 20 when the kick was made from inside the 20.
    /// </summary>
    internal static float MissedFieldGoalSpot(float holdingSpotX, int direction, RulesetDefinition rules) =>
        direction * MathF.Min(holdingSpotX * direction,
            ScrimmageSpots.WorldX(rules.ScrimmageTouchbackYards, -direction) * direction);

    private static KickFlight Launch(KickIntent intent, int direction, float line,
        KickerAttributes player, ref SplitMix64 random)
    {
        float inconsistency = 1 - player.Consistency;
        float inaccuracy = 1 - player.Accuracy;
        float speedError = (0.25f + 1.8f * inconsistency) * Normal(ref random);
        float aimError = (0.022f + 0.12f * inaccuracy + 0.05f * inconsistency) * Normal(ref random);
        float elevationError = (0.018f + 0.10f * (1 - player.Technique) + 0.065f * inaccuracy +
            0.05f * inconsistency) * Normal(ref random);
        return Launch(intent, direction, line, player, speedError, aimError, elevationError);
    }

    private static KickFlight LaunchExpected(KickIntent intent, int direction, float line,
        KickerAttributes player) => Launch(intent, direction, line, player, 0, 0, 0);

    private static KickFlight Launch(KickIntent intent, int direction, float line, KickerAttributes player,
        float speedError, float aimError, float elevationError)
    {
        (float depth, float height, float maxSpeed, float spin, float aimScale) = intent.Kind switch
        {
            KickKind.Kickoff => (0, 0.24f, 22 + 14 * player.LegStrength, 23, 0.65f),
            KickKind.OnsideKick => (0, 0.20f, 9 + 10 * player.LegStrength, 30, 0.75f),
            KickKind.Punt => (PuntDepthMeters, 0.94f, 20 + 14 * player.LegStrength, 53, 0.85f),
            _ => (HoldDepthMeters, 0.16f, 18 + 16 * player.LegStrength, 25, 1)
        };

        float speed = Math.Clamp(
            (maxSpeed + 0.5f * (player.Technique - 0.8f) + speedError) * intent.Power,
            0, FootballPhysics.MaximumBallSpeedMetersPerSecond);
        float aim = intent.AimOffsetRadians + aimScale * aimError;
        float strikeLift = 0.08f * (player.Technique - 0.8f);
        float elevation = Math.Clamp(intent.ElevationRadians + strikeLift + elevationError * aimScale, 0,
            intent.Kind == KickKind.OnsideKick ? 0.22f : MathF.PI / 2);

        var heading = new Vector3(direction * MathF.Cos(aim), direction * MathF.Sin(aim), 0);
        var launchAxis = heading * MathF.Cos(elevation) + Vector3.UnitZ * MathF.Sin(elevation);
        Vector3 angularAxis = intent.Kind == KickKind.Punt ? launchAxis : Vector3.Cross(heading, Vector3.UnitZ);
        var origin = new Vector3(Math.Clamp(line - direction * depth, -EndLine + 0.01f, EndLine - 0.01f), 0, height);
        var ball = new BallSnapshot(new FootballId(1), BallPhase.InFlight, null, origin,
            launchAxis * speed, FootballPhysics.Align(launchAxis), angularAxis * spin);
        return new KickFlight(ball, speed, elevation);
    }

    private static float Normal(ref SplitMix64 random)
    {
        double radius = Math.Sqrt(-2 * Math.Log(1 - random.NextUnitInterval(DrawSite.KickingPhysics, -1)));
        return (float)(radius * Math.Cos(Math.Tau * random.NextUnitInterval(DrawSite.KickingPhysics, -1)));
    }

    private static KickOutcomeSnapshot ResolvePlaceKick(ref KickFlight flight, KickKind kind, int direction, float line,
        RulesetDefinition rules, Rush rush)
    {
        KickResultKind result = KickResultKind.None;
        Vector3? crossing = null;
        float missedSpot = MissedFieldGoalSpot(flight.Point.X, direction, rules);

        // Keep the outgoing ball in the shot after it crosses the uprights so hang time and
        // landing position describe the flight. The extra space is outside the playable field.
        var bounds = new Vector2(150, ScrimmageSpots.Sideline);
        while (flight.TryAdvance(bounds, out BallStep step))
        {
            if (rush.TryBlock(step, flight.Elapsed, direction, out Vector3 impact))
            {
                return flight.Blocked(kind, step, impact);
            }

            if (crossing is null || result != KickResultKind.Good)
            {
                GoalpostCrossing hit = GoalpostGeometry.EvaluateCrossing(
                    step.SweepStart, step.SweepEnd, BallProperties.RadiusMeters, direction, rules);
                if (hit.ContactNormal != Vector3.Zero)
                {
                    // Score a doink only if the deflected ball subsequently clears the opening.
                    result = hit.Result;
                    // The published post coordinates preserve the impact if the kick rebounds.
                    crossing = hit.Position;
                    flight.Deflect(step, hit);
                    continue;
                }

                if (hit.Result != KickResultKind.None &&
                    hit.Position.X == direction * EndLine)
                {
                    result = hit.Result;
                    crossing = hit.Position;
                }
            }

            if (step.GroundContact || step.OutOfBounds)
            {
                break;
            }
        }

        result = result == KickResultKind.None ? KickResultKind.Short : result;
        float final = result == KickResultKind.Good ? direction * EndLine : kind == KickKind.FieldGoal ? missedSpot : line;
        return flight.Finish(kind, result, final, crossing);
    }

    private static KickOutcomeSnapshot ResolveKickoff(ref KickFlight flight, int direction, float line,
        RulesetDefinition rules, ulong seed, KickoffCapture? capture)
    {
        var bounds = new Vector2(EndLine, ScrimmageSpots.Sideline);
        float goal = ScrimmageSpots.WorldX(rules.KickoffLandingZoneStartYards, -direction);
        float zoneEdge = ScrimmageSpots.WorldX(rules.KickoffLandingZoneEndYards, -direction);
        float? firstGroundTime = null;
        Vector3 landing = default;
        capture?.Flight.Add(new KickoffBallSample(0, flight.Point));
        while (flight.TryAdvance(bounds, out BallStep step))
        {
            bool reachedEndZone = (flight.Point.X - goal) * direction >= 0;
            if (reachedEndZone && firstGroundTime.HasValue && (step.SweepStart.X - goal) * direction < 0)
            {
                // After a legal bounce, crossing the goal plane ends the kick before any
                // later sideline or ground contact in this physics step.
                flight.ClipAtX(step, goal);
            }

            bool firstBounce = step.GroundContact && firstGroundTime is null;
            var sample = new KickoffBallSample(flight.Elapsed, flight.Point);
            capture?.Flight.Add(sample);
            if (firstBounce && capture is not null)
            {
                capture.FirstGround = sample;
            }

            if (reachedEndZone && (step.OutOfBounds || step.GroundContact || firstGroundTime.HasValue))
            {
                KickResultKind kind = firstGroundTime.HasValue ? KickResultKind.Touchback20 : KickResultKind.Touchback35;
                int yards = firstGroundTime.HasValue ? rules.BouncedTouchbackYards : rules.FlyTouchbackYards;
                return flight.Finish(KickKind.Kickoff, kind, ScrimmageSpots.WorldX(yards, -direction),
                    landing: firstGroundTime.HasValue ? landing : null, hangTime: firstGroundTime);
            }

            if (step.OutOfBounds || firstBounce && (flight.Point.X - zoneEdge) * direction < 0)
            {
                KickResultKind kind = step.OutOfBounds ? KickResultKind.OutOfBounds : KickResultKind.ShortOfLandingZone;
                return flight.Finish(KickKind.Kickoff, kind, ScrimmageSpots.WorldX(rules.ShortKickoffSpotYards, -direction),
                    landing: firstGroundTime.HasValue ? landing : null, hangTime: firstGroundTime);
            }

            if (firstBounce)
            {
                firstGroundTime = flight.Elapsed;
                landing = flight.Point;
            }

            if (firstGroundTime is not { } hangTime)
            {
                continue;
            }

            if (flight.IsResting || KickReturnSimulation.CanFieldKickoff(flight.Point, direction, flight.Elapsed, flight.Elapsed - hangTime))
            {
                KickReturn result = KickReturnSimulation.Resolve(flight.Point, direction, line, hangTime, kickoff: true,
                    fairCatchSignaled: false, seed, capture?.ReturnPath);
                return flight.Finish(KickKind.Kickoff, result.Result, result.FinalX, landing: landing,
                    hangTime: hangTime, returnYards: result.Yards);
            }
        }

        return flight.Finish(KickKind.Kickoff, KickResultKind.Downed, flight.Point.X,
            landing: firstGroundTime.HasValue ? landing : null, hangTime: firstGroundTime);
    }

    private static KickOutcomeSnapshot ResolveOnside(ref KickFlight flight, int direction, float line, ulong seed)
    {
        var bounds = new Vector2(EndLine, ScrimmageSpots.Sideline);
        OnsideContest contest = OnsideContest.Create(seed);
        bool crossedRestrainingLine = false;
        float? firstGroundTime = null;
        Vector3 landing = default;
        while (flight.TryAdvance(bounds, out BallStep step, stopWhenResting: false))
        {
            var local = new Vector3((flight.Point.X - line) * direction, flight.Point.Y * direction, flight.Point.Z);
            crossedRestrainingLine |= local.X >= OnsideContest.LegalTravelMeters;
            if (step.GroundContact && firstGroundTime is null)
            {
                landing = flight.Point;
                firstGroundTime = flight.Elapsed;
            }

            KickResultKind result = step.OutOfBounds ? KickResultKind.OutOfBounds :
                contest.TryRecover(local, flight.Elapsed, crossedRestrainingLine);
            if (result != KickResultKind.None)
            {
                return flight.Finish(KickKind.OnsideKick, result, flight.Point.X,
                    landing: firstGroundTime.HasValue ? landing : null, hangTime: firstGroundTime);
            }
        }

        return flight.Finish(KickKind.OnsideKick, KickResultKind.OnsideRecoveredReceiving, flight.Point.X,
            landing: firstGroundTime.HasValue ? landing : null, hangTime: firstGroundTime);
    }

    private static KickOutcomeSnapshot ResolvePunt(ref KickFlight flight, KickIntent intent, int direction, float line,
        RulesetDefinition rules, ulong seed, Rush rush)
    {
        const float catchHeight = 1.25f;
        var bounds = new Vector2(EndLine, ScrimmageSpots.Sideline);
        float? firstGroundTime = null;
        Vector3 landing = default;
        while (flight.TryAdvance(bounds, out BallStep step))
        {
            if (rush.TryBlock(step, flight.Elapsed, direction, out Vector3 impact))
            {
                return flight.Blocked(KickKind.Punt, step, impact);
            }

            if (firstGroundTime is null && step.SweepStart.Z > catchHeight && step.SweepEnd.Z <= catchHeight)
            {
                float fraction = (step.SweepStart.Z - catchHeight) / (step.SweepStart.Z - step.SweepEnd.Z);
                Vector3 catchSpot = Vector3.Lerp(step.SweepStart, step.SweepEnd, fraction);
                float hangTime = flight.Elapsed - (1 - fraction) * step.SweepSeconds;
                if (KickReturnSimulation.CanCatchPunt(catchSpot, direction, line, hangTime))
                {
                    KickReturn result = KickReturnSimulation.Resolve(catchSpot, direction, line, hangTime,
                        kickoff: false, intent.FairCatchSignaled, seed);
                    return flight.Finish(KickKind.Punt, result.Result, result.FinalX, landing: catchSpot,
                        hangTime: hangTime, returnYards: result.Yards);
                }
            }

            if (step.GroundContact && firstGroundTime is null)
            {
                landing = flight.Point;
                firstGroundTime = flight.Elapsed;
            }

            if ((step.GroundContact || step.OutOfBounds || firstGroundTime.HasValue) &&
                flight.Point.X * direction >= ScrimmageSpots.Goal)
            {
                return flight.Finish(KickKind.Punt, KickResultKind.Touchback20,
                    ScrimmageSpots.WorldX(rules.ScrimmageTouchbackYards, -direction),
                    landing: firstGroundTime.HasValue ? landing : null, hangTime: firstGroundTime);
            }

            if (step.OutOfBounds)
            {
                return flight.Finish(KickKind.Punt, KickResultKind.OutOfBounds, flight.Point.X,
                    landing: firstGroundTime.HasValue ? landing : null, hangTime: firstGroundTime);
            }
        }

        return flight.Finish(KickKind.Punt, KickResultKind.Downed, flight.Point.X,
            landing: firstGroundTime.HasValue ? landing : null, hangTime: firstGroundTime);
    }

    private struct KickFlight(BallSnapshot ball, float speed, float elevation)
    {
        private BallSnapshot _ball = ball;
        private int _steps;
        private float _maxHeight = ball.PositionMeters.Z;

        internal readonly Vector3 Point => _ball.PositionMeters;
        internal readonly bool IsResting => _ball.VelocityMetersPerSecond == Vector3.Zero && Point.Z <= BallProperties.RadiusMeters;
        internal float Elapsed { readonly get; private set; }

        internal bool TryAdvance(Vector2 bounds, out BallStep step, bool stopWhenResting = true)
        {
            if (_steps++ >= MaximumSteps || stopWhenResting && IsResting)
            {
                step = default;
                return false;
            }

            step = FootballPhysics.Step(_ball, BallProperties, bounds, StepSeconds);
            _ball = step.Ball;
            Elapsed += step.SweepSeconds > 0 ? step.SweepSeconds : StepSeconds;
            _maxHeight = MathF.Max(_maxHeight, Point.Z);
            return true;
        }

        internal readonly BallSnapshot Ball => _ball;
        internal readonly float LaunchSpeed => speed;
        internal readonly float LaunchElevation => elevation;
        internal readonly float MaxHeight => _maxHeight;

        internal void Deflect(BallStep step, GoalpostCrossing hit)
        {
            _ball = DeflectOffPost(_ball, hit);
            Elapsed -= (1 - hit.Fraction) * step.SweepSeconds;
        }

        internal void ClipAtX(BallStep step, float x)
        {
            float fraction = (x - step.SweepStart.X) / (step.SweepEnd.X - step.SweepStart.X);
            _ball = _ball with { PositionMeters = Vector3.Lerp(step.SweepStart, step.SweepEnd, fraction) with { X = x } };
            Elapsed -= (1 - fraction) * step.SweepSeconds;
        }

        internal readonly KickOutcomeSnapshot Blocked(KickKind kind, BallStep step, Vector3 impact)
        {
            float fraction = (impact.X - step.SweepStart.X) / (step.SweepEnd.X - step.SweepStart.X);
            float impactTime = Elapsed - (1 - fraction) * step.SweepSeconds;
            return Finish(kind, KickResultKind.Blocked, impact.X, landing: impact, hangTime: impactTime);
        }

        internal readonly KickOutcomeSnapshot Finish(KickKind kind, KickResultKind result, float final,
            Vector3? crossing = null, Vector3? landing = null, float? hangTime = null, float returnYards = 0) =>
            new(kind, speed, elevation, _maxHeight, hangTime ?? Elapsed, landing ?? Point, crossing?.Y, crossing?.Z,
                result, returnYards, final);
    }

    private readonly record struct Rush(float InterceptX, float Lateral, float ClosureSeconds, float ReleaseSeconds, float Reach)
    {
        internal static Rush Create(KickKind kind, float line, int direction, KickerAttributes player, ref SplitMix64 random)
        {
            bool punt = kind == KickKind.Punt;
            float penetration = punt ? 4f : 0.55f;
            float reaction = 0.14f + 0.15f * KickReturnSimulation.Unit(ref random);
            float shedDelay = 0.85f + 1.1f * KickReturnSimulation.Unit(ref random);
            float burst = 5.5f + 3.7f * KickReturnSimulation.Unit(ref random);
            float release = (punt ? 1.84f : 1.29f) + 0.38f * (0.8f - player.Technique);
            float lateral = (2 * KickReturnSimulation.Unit(ref random) - 1) * 1.1f * direction;
            float reach = 2.30f + 0.45f * KickReturnSimulation.Unit(ref random);
            float closure = reaction + shedDelay + (1.3f + penetration) / burst;
            return new Rush(line - penetration * direction, lateral, closure, release, reach);
        }

        internal bool TryBlock(BallStep step, float elapsed, int direction, out Vector3 impact)
        {
            impact = default;
            if ((step.SweepStart.X - InterceptX) * direction >= 0 || (step.SweepEnd.X - InterceptX) * direction < 0)
            {
                return false;
            }

            float fraction = (InterceptX - step.SweepStart.X) / (step.SweepEnd.X - step.SweepStart.X);
            float arrival = ReleaseSeconds + elapsed - (1 - fraction) * step.SweepSeconds;
            // The interior rusher must win the gap before the ball arrives and can keep
            // a hand in the release lane once there.
            if (arrival < ClosureSeconds)
            {
                return false;
            }

            impact = Vector3.Lerp(step.SweepStart, step.SweepEnd, fraction) with { X = InterceptX };
            return impact.Z <= Reach + BallProperties.RadiusMeters &&
                MathF.Abs(impact.Y - Lateral) <= 0.62f + BallProperties.RadiusMeters;
        }
    }
}

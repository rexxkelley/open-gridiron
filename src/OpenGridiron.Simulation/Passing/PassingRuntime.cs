// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Passing;

internal sealed record PassingState(
    PassingSnapshot Projection, ImmutableArray<int> Routes, long Deadline,
    BallIntent Pending, ulong OutcomeRandomState, long ReleasedTick);

internal sealed class PassingRuntime(
    PassingOptions options, PlayerInitialization[] roster, Vector2 bounds, int rate)
{
    private static readonly JsonSerializerOptions HashOptions = new() { IncludeFields = true };
    private const int QuarterbackSlot = 0;
    private const int CenterSlot = 1;
    private const int FirstReceiver = 2;
    private const int MaximumReceiverSlot = 6;
    private readonly QuarterbackAttributes _quarterback = options.Quarterback!;
    private readonly CatchAttributes _catching = options.Receiver!;
    private readonly FootballProperties _ball = options.Football!;
    private readonly float _dt = 1f / rate;

    public PassingState Initialize()
    {
        BallSnapshot ball = Possession.Ready(roster[CenterSlot].Pose, _ball);
        if (options.StartWithPossession)
        {
            PlayerInitialization qb = roster[QuarterbackSlot];
            ball = Possession.Attach(ball, qb.Pose, qb.PhysicalProperties.HeightMeters, BallPhase.Possessed);
        }

        return new PassingState(new PassingSnapshot(ball, default,
            new PassDiagnostics(ClosestApproachMeters: -1, Target: null, Style: PassStyle.Touch,
                AimMeters: default, ReleasePositionMeters: default, ReleaseVelocityMetersPerSecond: default,
                PredictedLandingMeters: default, FlightSeconds: 0, ThrowDistanceMeters: 0, Outcome: PassOutcome.None,
                Reason: CatchReason.None, CatchKind: CatchKind.None)),
            ImmutableArray.CreateRange(new int[roster.Length]), 0, default, options.Seed, 0);
    }

    public bool Allows(PassingState state, CommandEnvelope command, PlayerSnapshot quarterback)
    {
        BallSnapshot ball = state.Projection.Ball;
        return command.Ball.Kind switch
        {
            BallActionKind.None => true,
            BallActionKind.Snap => command.PlayerId == PassingDrill.QuarterbackId && ball.Phase == BallPhase.Ready &&
                IsSnapAligned(ball, quarterback),
            BallActionKind.Pass => command.PlayerId == PassingDrill.QuarterbackId && ball.Owner == command.PlayerId &&
                ball.Phase == BallPhase.Possessed && ValidPass(command.Ball),
            _ => false
        };
    }

    private bool IsSnapAligned(BallSnapshot ball, PlayerSnapshot quarterback)
    {
        Vector3 delta = quarterback.PositionMeters - ball.PositionMeters;
        float reach = options.Snap == SnapStyle.Shotgun ? 10 : 2.6f;
        return delta.X < -0.10f && delta.LengthSquared() <= reach * reach;
    }

    private bool ValidPass(BallIntent action) =>
        (action.Receiver is null || action.Receiver.Value.Value is >= 3 and <= MaximumReceiverSlot + 1 &&
             action.Receiver.Value.Value <= roster.Length) &&
        (action.TargetMeters is not { } target ||
             MathF.Abs(target.X) <= bounds.X && MathF.Abs(target.Y) <= bounds.Y && target.Z is >= 0.15f and <= 4f);

    public PassingState PlanMovement(PassingState state, MatchSnapshot previous, BallIntent action, MoveIntent[] intents)
    {
        BallSnapshot ball = state.Projection.Ball;
        if ((ball.Phase == BallPhase.Ready && action.Kind != BallActionKind.Snap) ||
            state.Projection.Diagnostics.Outcome != PassOutcome.None)
        {
            return state;
        }

        ImmutableArray<int>.Builder? cursors = null;
        for (int slot = FirstReceiver; slot < roster.Length; slot++)
        {
            PlayerSnapshot player = previous.Players[slot];
            PlayerPhysicalProperties physical = roster[slot].PhysicalProperties;
            Vector3? chase = ball.Phase == BallPhase.InFlight && state.Projection.Diagnostics.Target == player.PlayerId
                ? Intercept(ball, player, physical)
                : null;
            RouteStep move = ReceiverRoutes.Plan(RouteAt(slot), roster[slot].Pose.PositionMeters, player,
                state.Routes[slot], physical, chase);
            intents[slot] = move.Intent;
            if (move.Index != state.Routes[slot])
            {
                (cursors ??= state.Routes.ToBuilder())[slot] = move.Index;
            }
        }

        return cursors is null ? state : state with { Routes = cursors.ToImmutable() };
    }

    private Vector3? Intercept(BallSnapshot ball, PlayerSnapshot receiver, PlayerPhysicalProperties physical)
    {
        Vector3 offset = ball.PositionMeters - receiver.PositionMeters;
        offset.Z = 0;
        float seconds = Math.Clamp(offset.Length() / Math.Max(5, ball.VelocityMetersPerSecond.Length()), 0.08f, 0.58f);
        Vector3 future = FootballPhysics.PredictPosition(ball.PositionMeters, ball.VelocityMetersPerSecond, _ball, _dt, seconds);
        float reach = physical.MaxSpeedMetersPerSecond * seconds + _catching.ReachMeters;
        return future.Z is >= 0.40f and <= 2.65f &&
            Vector2.DistanceSquared(new(future.X, future.Y),
                new(receiver.PositionMeters.X, receiver.PositionMeters.Y)) <= reach * reach
            ? future
            : null;
    }

    public PassingState Advance(PassingState state, MatchSnapshot previous, PlayerSnapshot[] players, SimulationTick tick,
        BallIntent action, List<SimulationEvent> events)
    {
        BallSnapshot ball = state.Projection.Ball;
        PlayerSnapshot quarterback = players[QuarterbackSlot];
        float height = roster[QuarterbackSlot].PhysicalProperties.HeightMeters;
        switch (ball.Phase)
        {
            case BallPhase.Ready when action.Kind == BallActionKind.Snap:
                int snapTicks = Math.Max(1, (int)MathF.Round(Possession.SnapTicks(options.Snap, rate) * options.SnapTimingMultiplier));
                float travel = Vector3.Distance(Possession.Hand(quarterback, height), ball.PositionMeters);
                int speedBound = (int)MathF.Ceiling(travel * rate / (Possession.MaximumSnapSpeedMetersPerSecond * 0.99f));
                snapTicks = Math.Max(snapTicks, speedBound);
                ball = Possession.BeginSnap(ball, quarterback, height, snapTicks * _dt);
                Add(events, tick, SimulationEventKind.SnapStarted, players[CenterSlot].PlayerId);
                return WithBall(state with { Deadline = checked(tick.Value + snapTicks) }, ball, tick);
            case BallPhase.Snapping:
                bool reception = tick.Value >= state.Deadline;
                ball = Possession.StepSnap(ball, quarterback, height, reception, _dt);
                if (ball.Phase == BallPhase.Possessed)
                {
                    Add(events, tick, SimulationEventKind.SnapCompleted, quarterback.PlayerId);
                    Add(events, tick, SimulationEventKind.PossessionAcquired, quarterback.PlayerId);
                }
                else if (reception)
                {
                    Add(events, tick, SimulationEventKind.PracticeRepEnded, quarterback.PlayerId);
                    return WithBall(WithDiagnostics(state, state.Projection.Diagnostics with
                    {
                        Outcome = PassOutcome.MissedSnap,
                        Reason = CatchReason.OutsideReach
                    }), ball, tick);
                }

                return WithBall(state, ball, tick);
            case BallPhase.Possessed when action.Kind == BallActionKind.Pass:
                ball = Possession.Attach(ball, quarterback, height, BallPhase.Preparing);
                Add(events, tick, SimulationEventKind.PassPreparing, quarterback.PlayerId);
                return WithBall(WithDiagnostics(state with
                {
                    Pending = action,
                    Deadline = checked(tick.Value + Quarterback.PreparationTicks(_quarterback, rate))
                }, state.Projection.Diagnostics with { Style = action.Style, Target = action.Receiver }),
                    ball, tick);
            case BallPhase.Preparing when tick.Value >= state.Deadline:
                return Release(state, players, tick, events);
            case BallPhase.Preparing:
            case BallPhase.Possessed:
                int ownerSlot = ball.Owner!.Value.Value - 1;
                return WithBall(state, Possession.Attach(ball, players[ownerSlot],
                    roster[ownerSlot].PhysicalProperties.HeightMeters, ball.Phase), tick);
            case BallPhase.InFlight:
            case BallPhase.Loose:
            case BallPhase.Grounded:
                return AdvanceFree(state, previous, players, tick, events);
            default:
                return state;
        }
    }

    private PassingState Release(PassingState state, PlayerSnapshot[] players, SimulationTick tick, List<SimulationEvent> events)
    {
        PlayerSnapshot qb = players[QuarterbackSlot];
        BallIntent pending = state.Pending;
        float height = roster[QuarterbackSlot].PhysicalProperties.HeightMeters;
        Vector3 origin = Possession.Hand(qb, height) + Vector3.UnitZ * (0.24f * height);
        int targetSlot = pending.Receiver is { } targetId ? targetId.Value - 1 : -1;
        PlayerSnapshot? receiver = targetSlot < 0 ? null : players[targetSlot];
        Vector3 target = pending.TargetMeters ?? receiver!.PositionMeters +
            Vector3.UnitZ * (roster[targetSlot].PhysicalProperties.HeightMeters * 0.72f);
        PlayerSnapshot? lead = receiver is not null && !pending.TargetMeters.HasValue
            ? PredictRouteVelocity(receiver, targetSlot, state.Routes[targetSlot], origin, pending.Style)
            : null;
        var rng = new SplitMix64(state.OutcomeRandomState);
        ThrowPlan plan = Quarterback.Plan(qb, origin, lead, target,
            pending.PlacementMeters, pending.Style, pending.VelocityPreference, _quarterback, _ball, bounds, _dt, ref rng);
        Quaternion orientation = FootballPhysics.Align(plan.Velocity);
        Vector3 spin = Vector3.Transform(Vector3.UnitX, orientation) * _ball.SpiralRadiansPerSecond;
        BallSnapshot ball = Possession.Release(state.Projection.Ball, qb, height, plan.Velocity, spin) with
        {
            PositionMeters = origin,
            Orientation = orientation
        };
        Add(events, tick, SimulationEventKind.PossessionReleased, qb.PlayerId);
        Add(events, tick, SimulationEventKind.PassReleased, qb.PlayerId);
        return WithBall(WithDiagnostics(state with { ReleasedTick = tick.Value, OutcomeRandomState = rng.State, Pending = default },
            state.Projection.Diagnostics with
            {
                AimMeters = plan.Aim,
                ReleasePositionMeters = origin,
                ReleaseVelocityMetersPerSecond = plan.Velocity,
                PredictedLandingMeters = plan.Landing,
                AimReachable = plan.Reachable
            }), ball, tick);
    }

    private PlayerSnapshot PredictRouteVelocity(PlayerSnapshot receiver, int slot, int cursor, Vector3 origin, PassStyle style)
    {
        float horizontalRange = Vector2.Distance(new(origin.X, origin.Y),
            new(receiver.PositionMeters.X, receiver.PositionMeters.Y));
        float nominalHorizontalSpeed = style switch { PassStyle.Bullet => 24, PassStyle.Lob => 11, _ => 17 };
        float horizon = Math.Clamp(horizontalRange / nominalHorizontalSpeed, 0.15f, 2f);
        PlayerPhysicalProperties physical = roster[slot].PhysicalProperties;
        Vector3 projected = ReceiverRoutes.Predict(RouteAt(slot), roster[slot].Pose.PositionMeters,
            receiver, cursor, horizon, physical);
        Vector3 velocity = Vector3.Lerp(receiver.VelocityMetersPerSecond,
            (projected - receiver.PositionMeters) / horizon, 0.7f);
        return new PlayerSnapshot(receiver.EntityId, receiver.PlayerId, receiver.TeamId, receiver.PositionMeters,
            velocity, receiver.HeadingRadians);
    }

    private PassingState AdvanceFree(PassingState state, MatchSnapshot previous, PlayerSnapshot[] players,
        SimulationTick tick, List<SimulationEvent> events)
    {
        BallSnapshot original = state.Projection.Ball;
        BallStep step = FootballPhysics.Step(original, _ball, bounds, _dt);
        PassDiagnostics diagnostics = state.Projection.Diagnostics;
        if (diagnostics.Outcome == PassOutcome.None && original.Phase == BallPhase.InFlight)
        {
            diagnostics = diagnostics with
            {
                FlightSeconds = (tick.Value - state.ReleasedTick - 1) / (float)rate + step.SweepSeconds,
                ThrowDistanceMeters = Vector2.Distance(new(diagnostics.ReleasePositionMeters.X, diagnostics.ReleasePositionMeters.Y),
                    new(step.SweepEnd.X, step.SweepEnd.Y))
            };
            int selected = -1;
            CatchOpportunity best = default;
            float sweepFraction = Math.Clamp(step.SweepSeconds / _dt, 0, 1);
            for (int slot = FirstReceiver; slot <= MaximumReceiverSlot && slot < players.Length; slot++)
            {
                PlayerSnapshot from = previous.Players[slot];
                PlayerSnapshot to = sweepFraction < 0.9999f ? InterpolateReceiver(from, players[slot], sweepFraction) : players[slot];
                CatchOpportunity chance = Catching.Check(step.SweepStart, step.SweepEnd, original.VelocityMetersPerSecond,
                    from, to, roster[slot].PhysicalProperties, _catching);
                if (float.IsFinite(chance.Distance) &&
                    (diagnostics.ClosestApproachMeters < 0 || chance.Distance < diagnostics.ClosestApproachMeters))
                {
                    diagnostics = diagnostics with { ClosestApproachMeters = chance.Distance, Reason = chance.Reason };
                }

                if (chance.Eligible && (selected < 0 || chance.Fraction < best.Fraction))
                {
                    selected = slot;
                    best = chance;
                }
            }

            if (selected >= 0)
            {
                return ResolveCatch(state, original, step, players[selected], roster[selected].PhysicalProperties,
                    diagnostics, best, tick, events);
            }

            if (step.GroundContact || step.OutOfBounds || tick.Value - state.ReleasedTick >= 10 * rate)
            {
                diagnostics = diagnostics with
                {
                    Outcome = step.OutOfBounds ? PassOutcome.OutOfBounds : PassOutcome.Incomplete,
                    Reason = ExplainMiss(diagnostics, step.SweepEnd, players)
                };
                if (!step.GroundContact && !step.OutOfBounds)
                {
                    step = step with { Ball = step.Ball with { Phase = BallPhase.Dead, VelocityMetersPerSecond = Vector3.Zero } };
                }
            }
        }

        if (step.OutOfBounds)
        {
            Add(events, tick, SimulationEventKind.BallOut, PassingDrill.QuarterbackId);
            step = step with { Ball = step.Ball with { Phase = BallPhase.Dead } };
        }
        else if (step.GroundContact)
        {
            Add(events, tick, SimulationEventKind.BallGrounded, PassingDrill.QuarterbackId);
            step = step with { Ball = step.Ball with { Phase = BallPhase.Loose } };
        }

        if (step.Ball.Phase == BallPhase.Loose && step.Ball.PositionMeters.Z <= _ball.RadiusMeters + 0.0001f &&
            step.Ball.VelocityMetersPerSecond == Vector3.Zero)
        {
            step = step with { Ball = step.Ball with { Phase = BallPhase.Grounded } };
        }

        if (state.Projection.Diagnostics.Outcome == PassOutcome.None && diagnostics.Outcome != PassOutcome.None)
        {
            Add(events, tick, SimulationEventKind.PracticeRepEnded, PassingDrill.QuarterbackId);
        }

        return WithBall(WithDiagnostics(state, diagnostics), step.Ball, tick);
    }

    private PassingState ResolveCatch(PassingState state, BallSnapshot original, BallStep step, PlayerSnapshot receiver,
        PlayerPhysicalProperties physical, PassDiagnostics diagnostics, CatchOpportunity chance, SimulationTick tick,
        List<SimulationEvent> events)
    {
        var rng = new SplitMix64(state.OutcomeRandomState);
        Add(events, tick, SimulationEventKind.CatchOpportunity, receiver.PlayerId);
        bool caught = Catching.Resolve(chance, _catching, ref rng);
        Vector3 contact = Vector3.Lerp(step.SweepStart, step.SweepEnd, chance.Fraction);
        BallSnapshot ball = caught
            ? Possession.Attach(original with { Phase = BallPhase.Loose }, receiver, physical.HeightMeters, BallPhase.Possessed)
            : original with
            {
                Phase = BallPhase.Loose,
                VelocityMetersPerSecond = original.VelocityMetersPerSecond * 0.28f,
                PositionMeters = contact
            };
        Add(events, tick, caught ? SimulationEventKind.CatchCompleted : SimulationEventKind.CatchFailed, receiver.PlayerId);
        if (caught)
        {
            Add(events, tick, SimulationEventKind.PossessionAcquired, receiver.PlayerId);
        }

        Add(events, tick, SimulationEventKind.PracticeRepEnded, receiver.PlayerId);
        return WithBall(WithDiagnostics(state with { OutcomeRandomState = rng.State }, diagnostics with
        {
            Outcome = caught ? PassOutcome.Caught : PassOutcome.Dropped,
            Reason = caught ? CatchReason.None : CatchReason.SkillError,
            CatchKind = chance.Kind,
            FlightSeconds = diagnostics.FlightSeconds - step.SweepSeconds * (1 - chance.Fraction),
            ThrowDistanceMeters = Vector2.Distance(new(diagnostics.ReleasePositionMeters.X, diagnostics.ReleasePositionMeters.Y),
                new(contact.X, contact.Y))
        }), ball, tick);
    }

    private static PlayerSnapshot InterpolateReceiver(PlayerSnapshot from, PlayerSnapshot to, float ratio) =>
        new(from.EntityId, from.PlayerId, from.TeamId,
            Vector3.Lerp(from.PositionMeters, to.PositionMeters, ratio),
            Vector3.Lerp(from.VelocityMetersPerSecond, to.VelocityMetersPerSecond, ratio),
            FieldCoordinates.NormalizeHeadingRadians(from.HeadingRadians +
                FieldCoordinates.NormalizeHeadingRadians(to.HeadingRadians - from.HeadingRadians) * ratio));

    private static CatchReason ExplainMiss(PassDiagnostics diagnostics, Vector3 endpoint, PlayerSnapshot[] players)
    {
        if (diagnostics.Target is { } target)
        {
            Vector3 intended = players[target.Value - 1].PositionMeters - diagnostics.ReleasePositionMeters;
            intended.Z = 0;
            float range = intended.Length();
            if (range > 1)
            {
                Vector3 traveled = endpoint - diagnostics.ReleasePositionMeters;
                float shortfall = range - Vector3.Dot(traveled, intended / range);
                if (shortfall > 2 && diagnostics.Reason is CatchReason.OutsideReach or CatchReason.BelowReach)
                {
                    return CatchReason.Underthrown;
                }

                if (shortfall < -2 && diagnostics.Reason == CatchReason.AboveReach)
                {
                    return CatchReason.Overthrown;
                }
            }
        }

        return diagnostics.Reason == CatchReason.None ? CatchReason.NoOpportunity : diagnostics.Reason;
    }

    public byte[] EncodeForHash(PassingState state, byte[] players)
    {
        byte[] passing = JsonSerializer.SerializeToUtf8Bytes(new { options, state }, HashOptions);
        return [.. players, .. passing];
    }

    private RouteKind RouteAt(int slot) => slot <= MaximumReceiverSlot
        ? PassingDrill.RouteFor(options, new PlayerId(slot + 1))
        : (RouteKind)((slot - FirstReceiver) % 9);

    private static PassingState WithBall(PassingState state, BallSnapshot ball, SimulationTick tick) => state with
    {
        Projection = state.Projection with
        {
            Ball = ball,
            PhaseStartedTick = ball.Phase == state.Projection.Ball.Phase ? state.Projection.PhaseStartedTick : tick,
            ScheduledTransitionTick = ball.Phase is BallPhase.Snapping or BallPhase.Preparing ? new SimulationTick(state.Deadline) : null
        }
    };

    private static PassingState WithDiagnostics(PassingState state, PassDiagnostics diagnostics) =>
        state with { Projection = state.Projection with { Diagnostics = diagnostics } };

    private static void Add(List<SimulationEvent> events, SimulationTick tick, SimulationEventKind kind, PlayerId player) =>
        events.Add(new SimulationEvent(tick, events.Count, kind, player));
}

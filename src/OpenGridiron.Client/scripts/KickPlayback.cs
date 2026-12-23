// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Reads a live kick as ticks of an ordinary play, so its players and its ball are drawn by the code that draws every
/// other play. Ownership, flight and events are the committed ones; only the way the ball turns in the air, which the
/// simulation does not say, is worked out here.
/// </summary>
internal sealed class KickPlayback
{
    /// <summary>Place-kick hold: point down, top tilted back toward the kicker.</summary>
    public const float HoldTiltRadians = 12f * MathF.PI / 180f;

    private const float TickSeconds = 1f / 60f;
    private const float TumbleRadiansPerSecond = 36f;
    private const float SpiralRadiansPerSecond = 44f;
    private const int PlacedTicks = 16;

    private KickLiveSnapshot? _last;
    private MatchSnapshot? _shown;
    private Quaternion _turn = Quaternion.Identity;
    private BallPhase _phase;
    private PlayerId? _owner;
    private long _phaseTick;
    private (Vector3 Position, Vector3 Velocity) _release;
    private bool _struck;

    /// <summary>+1 or -1: the way it is kicked along the field.</summary>
    public int Direction { get; private set; } = 1;

    /// <summary>The next tick. The first call sets the scene; the same snapshot twice is time passing after the whistle.</summary>
    public StepResult Read(KickLiveSnapshot now)
    {
        KickLiveSnapshot before = _last ?? now;
        if (_last is null)
        {
            Direction = Aim(now);
            _turn = now.Kind == KickKind.Punt ? Along(new Vector3(Direction, 0, -0.1f)) : Upright(Direction);
        }

        bool lingers = _last is not null && before.ElapsedTicks == now.ElapsedTicks;
        // Tick zero is a play that has not started, which a live kick never is.
        long tick = Math.Max(1, lingers ? _shown!.Tick.Value + 1 : now.Players.Tick.Value);
        (BallPhase phase, PlayerId? owner) = Hold(now);
        bool struck = now.Phase != KickLivePhase.Setup;
        if (phase != _phase || owner != _owner || struck != _struck || _last is null)
        {
            (_phase, _owner, _struck, _phaseTick) = (phase, owner, struck, tick);
            _release = (before.Ball.PositionMeters, now.Ball.VelocityMetersPerSecond);
        }

        Turn(now);
        KickFieldingSnapshot? fielding = now.Fielding;
        Vector3 position = Stood(now);
        Vector3 spot = fielding?.SpotMeters ?? now.Ball.PositionMeters;
        var ball = new BallSnapshot(new FootballId(1), phase, owner, position, now.Ball.VelocityMetersPerSecond, _turn, Vector3.Zero);
        var passing = new PassingSnapshot(ball, new SimulationTick(_phaseTick), new PassDiagnostics(
            fielding?.Returner, PassStyle.Lob, spot, _release.Position, _release.Velocity, spot with { Z = 0 },
            (fielding?.TicksToBall ?? 0) * TickSeconds, 0f, 0f, PassOutcome.None, CatchReason.None, CatchKind.None))
        {
            ScheduledTransitionTick = phase == BallPhase.InFlight && !struck && now.Operation is { } operation
                ? new SimulationTick(tick + Math.Max(0, operation.StrikeTick - now.ElapsedTicks)) : null
        };
        var shown = new MatchSnapshot(now.Players.MatchId, new SimulationTick(tick),
            lingers ? Coast(_shown!.Players, now.Players.Contact) : now.Players.Players, passing, now.Players.Contact);
        List<SimulationEvent> events = lingers || _last is null ? [] : Events(before, now, shown.Tick);
        (_last, _shown) = (now, shown);
        return new StepResult(shown, events, []);
    }

    /// <summary>A held ball stands on its point. The simulation keeps its middle a finger's breadth higher, where it is launched from.</summary>
    private static Vector3 Stood(KickLiveSnapshot now)
    {
        Vector3 at = now.Ball.PositionMeters;
        if (now is { Phase: KickLivePhase.Setup, Kind: KickKind.FieldGoal or KickKind.ExtraPoint, Operation: { } operation } && now.ElapsedTicks > operation.SnapTicks)
        {
            float down = Math.Clamp((0.5f - at.Z) / 0.3f, 0f, 1f);
            at.Z -= 0.023f * down;
        }

        return at;
    }

    /// <summary>How far its middle is from either end.</summary>
    internal const float HalfLengthMeters = 0.14f;

    /// <summary>Nobody stops dead at the whistle: the men still on their feet run themselves out.</summary>
    private static PlayerSnapshot[] Coast(IReadOnlyList<PlayerSnapshot> players, ContactSnapshot? contact)
    {
        const float kept = 0.9f;
        var next = new PlayerSnapshot[players.Count];
        for (int i = 0; i < next.Length; i++)
        {
            PlayerSnapshot player = players[i];
            bool down = contact?.Players.Any(state => state.Player == player.PlayerId && state.Status == ContactStatus.Downed) == true;
            Vector3 velocity = down ? Vector3.Zero : player.VelocityMetersPerSecond * kept;
            next[i] = new PlayerSnapshot(player.EntityId, player.PlayerId, player.TeamId,
                player.PositionMeters + velocity * TickSeconds, velocity, player.HeadingRadians);
        }

        return next;
    }

    private static int Aim(KickLiveSnapshot now)
    {
        if (now.Operation is { } operation && now.Players.Players.FirstOrDefault(player => player.PlayerId == operation.Kicker) is { } kicker)
        {
            return now.Ball.PositionMeters.X >= kicker.PositionMeters.X ? 1 : -1;
        }

        return now.Ball.VelocityMetersPerSecond.X < 0 ? -1 : 1;
    }

    /// <summary>Whose ball it is as it is drawn: a punter has it from the snap until he drops it, a man who has called for a fair catch once he has caught it.</summary>
    private static (BallPhase, PlayerId?) Hold(KickLiveSnapshot now)
    {
        if (now.Ball.Carrier is { } carrier)
        {
            return (BallPhase.Possessed, now.Players.Players.First(player => player.EntityId == carrier).PlayerId);
        }

        if (now.Outcome?.ResultKind == KickResultKind.FairCatch && now.Fielding is { } caught)
        {
            return (BallPhase.Possessed, caught.Returner);
        }

        if (now is { Phase: KickLivePhase.Setup, Operation: { DropTick: > 0 } punt } && now.ElapsedTicks > punt.SnapTicks)
        {
            return now.ElapsedTicks <= punt.DropTick ? (BallPhase.Preparing, punt.Kicker) : (BallPhase.InFlight, null);
        }

        return (now.Ball.InFlight ? BallPhase.InFlight : BallPhase.Loose, null);
    }

    private static List<SimulationEvent> Events(KickLiveSnapshot before, KickLiveSnapshot now, SimulationTick tick)
    {
        var events = new List<SimulationEvent>();
        void Add(SimulationEventKind kind, PlayerId player) => events.Add(new SimulationEvent(tick, events.Count, kind, player));
        (_, PlayerId? had) = Hold(before);
        (BallPhase held, PlayerId? has) = Hold(now);
        if (now.Phase != KickLivePhase.Setup && held == BallPhase.Possessed && had is null && has is { } fielder)
        {
            Add(SimulationEventKind.CatchCompleted, fielder);
        }

        if (now.Fielding is { MuffedBy: { } muffer, MuffedTick: { } muffed } && muffed == now.Players.Tick)
        {
            Add(SimulationEventKind.CatchFailed, muffer);
        }

        ContactSnapshot? contact = now.Players.Contact;
        if (contact?.CarrierMove is { Move: not ContactActionKind.None } move && move.StartedTick == now.Players.Tick)
        {
            Add(SimulationEventKind.CarrierMoveStarted, move.Carrier);
        }

        if (contact?.Diagnostics is { LastTackler: { } tackler } attempt)
        {
            Add(SimulationEventKind.TackleAttempted, tackler);
            if (attempt.LastTackleOutcome == TackleOutcome.Missed)
            {
                Add(SimulationEventKind.TackleMissed, tackler);
            }
            else if (attempt.LastTackleOutcome == TackleOutcome.BrokenByCarrier && has is { } free)
            {
                Add(SimulationEventKind.TackleBroken, free);
            }
        }

        if (now.Phase == KickLivePhase.Dead && has is { } runner)
        {
            if (contact?.CarrierMove is { Outcome: CarrierMoveOutcome.GaveUp } down && down.Carrier == runner)
            {
                Add(SimulationEventKind.CarrierGaveUp, runner);
            }
            else if (contact?.Diagnostics is { LastTackleOutcome: TackleOutcome.Completed })
            {
                Add(SimulationEventKind.CarrierDowned, runner);
            }
        }

        return events;
    }

    private void Turn(KickLiveSnapshot now)
    {
        Vector3 velocity = now.Ball.VelocityMetersPerSecond;
        float speed = velocity.Length();
        if (now.Phase == KickLivePhase.Setup)
        {
            if (now.Kind is KickKind.Kickoff or KickKind.OnsideKick || now.Operation is not { } operation)
            {
                _turn = Upright(Direction);
            }
            else if (now.ElapsedTicks <= operation.SnapTicks)
            {
                _turn = speed > 1f ? Spiral(velocity, now.ElapsedTicks) : _turn;
            }
            else
            {
                // In somebody's hands or falling from them: stood on its point for a placement, laid out along the foot for a punt.
                Quaternion wanted = operation.DropTick > 0 ? Along(new Vector3(Direction, 0.18f * Direction, -0.16f)) : Upright(Direction);
                _turn = Quaternion.Slerp(_turn, wanted, now.ElapsedTicks > operation.SnapTicks + PlacedTicks ? 1f : 0.22f);
            }

            return;
        }

        if (now.Ball.InFlight)
        {
            if (now.Kind == KickKind.Punt)
            {
                _turn = Quaternion.Slerp(_turn, Spiral(velocity, now.ElapsedTicks), 0.35f);
                return;
            }

            // Struck under its middle it goes end over end, backward; over the top of it, forward.
            float over = now.Kind == KickKind.OnsideKick ? 0.55f : -1f;
            Spin(new Vector3(0, Direction, 0), over * TumbleRadiansPerSecond);
        }
        else if (speed > 0.6f)
        {
            Vector3 across = Vector3.Cross(Vector3.UnitZ, velocity);
            across = across.LengthSquared() > 0.01f ? Vector3.Normalize(across) : Vector3.UnitY;
            Spin(Vector3.Normalize(across + new Vector3(0, 0, 0.35f)), MathF.Min(speed / 0.13f, 24f));
        }
        else
        {
            // It comes to rest on its side.
            Vector3 along = Vector3.Transform(Vector3.UnitX, _turn) with { Z = 0 };
            _turn = Quaternion.Slerp(_turn, Along(along.LengthSquared() > 0.01f ? along : Vector3.UnitX), 0.2f);
        }
    }

    private void Spin(Vector3 axis, float radiansPerSecond) =>
        _turn = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis, radiansPerSecond * TickSeconds) * _turn);

    private static Quaternion Spiral(Vector3 velocity, int tick) =>
        Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.Normalize(velocity), tick * TickSeconds * SpiralRadiansPerSecond) * Along(velocity));

    /// <summary>Long axis along <paramref name="way"/>, laces up.</summary>
    private static Quaternion Along(Vector3 way)
    {
        Vector3 along = Vector3.Normalize(way);
        Vector3 side = Vector3.Cross(Vector3.UnitZ, along);
        side = side.LengthSquared() > 1e-5f ? Vector3.Normalize(side) : Vector3.UnitY;
        return Frame(along, side);
    }

    /// <summary>Stood on its point, tipped back toward the kicker, laces to the goal.</summary>
    internal static Quaternion Upright(int direction)
    {
        var along = new Vector3(-direction * MathF.Sin(HoldTiltRadians), 0, MathF.Cos(HoldTiltRadians));
        var laces = new Vector3(direction * MathF.Cos(HoldTiltRadians), 0, MathF.Sin(HoldTiltRadians));
        return Frame(along, Vector3.Cross(laces, along));
    }

    private static Quaternion Frame(Vector3 along, Vector3 side)
    {
        Vector3 laces = Vector3.Cross(along, side);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new System.Numerics.Matrix4x4(
            along.X, along.Y, along.Z, 0, side.X, side.Y, side.Z, 0, laces.X, laces.Y, laces.Z, 0, 0, 0, 0, 1)));
    }
}

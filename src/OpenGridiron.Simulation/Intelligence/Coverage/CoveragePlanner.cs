// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.IO;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using static OpenGridiron.Simulation.Intelligence.Coverage.CoverageFormation;

namespace OpenGridiron.Simulation.Intelligence.Coverage;

internal enum PlayRead { Undeclared, Pass, Scramble, Run }
internal enum ContactRequest { Press, Wall }
internal enum CoverageRule
{
    Inactive, Suspended, Man, Own, Landmark, Match, CarryConflict, ExchangeDeclined, HandOff, Swap,
    ShortStopSwitch, PressureReplacement, Rush, GreenDog, Spy, Scramble, BreakOnBall
}

internal readonly record struct RuleDecision(
    CoverageRule Kind, int? Ordinal = null, MatchAction? Action = null, int? RelatedSlot = null,
    ManTechnique? Technique = null, RushGap? Gap = null, bool Contain = false);

internal readonly record struct DefenderDecision(
    int Slot, EntityId DefenderId, EntityId? ReceiverId, int? Owner, RuleDecision Rule,
    Vector2 Aim, MoveIntent Movement, ContactRequest? Contact);

internal readonly record struct ReceiverDecision(
    ReceiverKey Key, EntityId ReceiverId, int? Owner, int? ZoneHelp, bool Released, bool Uncovered,
    bool BrokeThisTick, bool NewlyUncovered);

internal readonly record struct CoverageSignals(
    BallSnapshot Ball, PlayRead Read = PlayRead.Undeclared, int Inactive = 0,
    int Protecting = 0, int ContactPermitted = 0);

/// <summary>One admitted snap. Reads committed poses and emits requests for the host to resolve.</summary>
internal sealed partial class CoveragePlanner
{
    private const float UnderneathReachSeconds = 1.35f;
    private const float Dt = 1f / 60;
    private enum Mode { Read, Flight, Suspended }
    private readonly record struct Claim(int Target, Leverage Leverage, RuleMatch? Source = null);
    private readonly record struct RuleMatch(int Ordinal, MatchAction Action, int Target);
    private readonly record struct Note(RuleDecision Rule, int Target);
    private struct DefenderState
    {
        internal Claim? Claim;
        internal bool GreenDog;
        internal int Waypoint;
    }

    private readonly CoverageCheck _check;
    private readonly CoverageFormation _formation;
    private readonly CoverageField _field;
    private readonly Recognition _settings;
    private readonly long _snapTick;
    private readonly RouteRecognition[] _recognition;
    private readonly DefenderState[] _defenders;
    private readonly RuleMatch?[] _selected;
    private readonly Note?[] _notes;
    private long? _lastTick;
    private bool _possessionLeftQb;
    private int _uncovered;

    internal Distribution Distribution => _formation.Distribution;
    internal OffenseSide CallSide => _formation.Call;
    internal OffenseSide FieldSide => _formation.Field;
    internal OffenseSide PassingStrength => _formation.Strength;

    internal CoveragePlanner(CoverageDocument document, CoverageFormation formation, SnapGeometry geometry, long tick)
    {
        _formation = formation;
        _field = new CoverageField(document, geometry, formation.Call);
        _settings = document.Recognition;
        _snapTick = tick;
        _check = document.Checks.FirstOrDefault(c => c.Distribution == Distribution)
            ?? throw new ArgumentException($"Unsupported coverage distribution {Distribution}.");
        _recognition = new RouteRecognition[Distribution.Count];
        int count = _check.Assignments.Length;
        _defenders = new DefenderState[count];
        _selected = new RuleMatch?[count];
        _notes = new Note?[count];
        for (int slot = 0; slot < count; slot++)
        {
            if (JobAt(slot) is ManJob man)
                _defenders[slot].Claim = new Claim(Index(man.Target), man.Leverage);
        }
    }

    internal void CopyCommittedState(CoveragePlanner source)
    {
        _lastTick = source._lastTick;
        _possessionLeftQb = source._possessionLeftQb;
        _uncovered = source._uncovered;
        source._recognition.CopyTo(_recognition, 0);
        source._defenders.CopyTo(_defenders, 0);
    }

    internal void WriteCommittedState(BinaryWriter writer)
    {
        writer.Write(_lastTick ?? -1);
        writer.Write(_possessionLeftQb);
        writer.Write(_uncovered);
        foreach (RouteRecognition route in _recognition) route.WriteState(writer);
        foreach (DefenderState state in _defenders)
        {
            writer.Write(state.GreenDog);
            writer.Write(state.Waypoint);
            writer.Write(state.Claim.HasValue);
            if (state.Claim is { } claim)
            {
                writer.Write(claim.Target);
                writer.Write((int)claim.Leverage.Position);
                writer.Write(claim.Leverage.HelpSlot is { } helper ? (int)helper : -1);
                writer.Write(claim.Source?.Ordinal ?? -1);
            }
        }
    }

    internal static CoveragePlanner Bind(CoverageDocument document, CoverageFormat format, CoverageRuleset ruleset,
        long tick, SnapGeometry geometry, ReadOnlySpan<CoveragePlayer> players, EntityId quarterback,
        ReadOnlySpan<EligibleReceiver> eligibles, ReadOnlySpan<DefenderBinding> defenders)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tick);
        CoverageLoader.Validate(document);
        if (document.Applicability.Format != format || document.Applicability.Ruleset != ruleset)
        {
            throw new ArgumentException("Coverage is not applicable to the host ruleset.", nameof(ruleset));
        }
        var formation = CoverageFormation.Bind(document, geometry, players, quarterback, eligibles, defenders);
        return new CoveragePlanner(document, formation, geometry, tick);
    }

    internal EntityId? ReceiverId(ReceiverKey key) =>
        Index(key) is >= 0 and var index ? _formation.Receivers[index].Id : null;

    /// <summary>Supply consecutive committed ticks and caller-owned output buffers. Rejected ticks preserve state.</summary>
    internal void Step(long tick, ReadOnlySpan<CoveragePlayer> players, CoverageSignals signals,
        Span<DefenderDecision> defenders, Span<ReceiverDecision> receivers)
    {
        ValidateObservation(tick, players, signals, defenders.Length, receivers.Length);
        _lastTick = tick;
        long elapsed = tick - _snapTick;
        CoveragePlayer qb = players[_formation.Quarterback];
        BallSnapshot ball = signals.Ball;
        bool ownerIsQb = ball.Owner == qb.Snapshot.PlayerId;
        bool reading = !_possessionLeftQb && (ball.Owner is null || ownerIsQb) &&
            ball.Phase is BallPhase.Snapping or BallPhase.Preparing or BallPhase.Possessed;
        Mode mode = signals.Read == PlayRead.Run ? Mode.Suspended :
            ball.Phase == BallPhase.InFlight ? Mode.Flight : reading ? Mode.Read : Mode.Suspended;

        _possessionLeftQb |= signals.Read == PlayRead.Run ||
            ball.Phase is BallPhase.InFlight or BallPhase.Loose or BallPhase.Grounded or BallPhase.Dead ||
            ball.Phase is BallPhase.Preparing or BallPhase.Possessed && ball.Owner.HasValue && !ownerIsQb;
        Vector2 eyes = mode == Mode.Read
            ? new((float)SimMath.Cos(qb.Snapshot.HeadingRadians), (float)SimMath.Sin(qb.Snapshot.HeadingRadians))
            : default;
        var context = new Tick(players, signals, mode, elapsed, qb, eyes);
        Array.Clear(_selected);
        Array.Clear(_notes);

        for (int slot = 0; slot < _defenders.Length; slot++)
        {
            if (!context.Live(DefenderPlayer(slot)) ||
                _defenders[slot].Claim is { } c && !context.Live(ReceiverPlayer(c.Target)))
            {
                _defenders[slot].Claim = null;
            }
        }

        if (mode == Mode.Read)
        {
            for (int index = 0; index < _recognition.Length; index++)
            {
                Receiver receiver = _formation.Receivers[index];
                if (!context.Live(receiver.Player)) continue;
                CoveragePlayer p = players[receiver.Player];
                _recognition[index].Observe(_field, _settings, receiver.Side, p.Position, p.Velocity,
                    elapsed, Flag(signals.Protecting, receiver.Player));
            }
            ResolveAssignments(ref context);
        }

        for (int slot = 0; slot < _defenders.Length; slot++) defenders[slot] = Decision(context, slot);
        int uncovered = 0;
        for (int index = 0; index < _recognition.Length; index++)
        {
            Receiver receiver = _formation.Receivers[index];
            int? owner = Owner(index);
            bool active = mode == Mode.Read && context.Live(receiver.Player);
            int? help = active ? ZoneHelp(context, index, defenders[.._defenders.Length]) : null;
            bool released = _recognition[index].Released;
            bool exposed = active && released && owner is null && help is null;
            if (exposed) uncovered |= 1 << index;
            receivers[index] = new ReceiverDecision(_formation.Keys[index], receiver.Id, owner, help, released, exposed,
                active && _recognition[index].BreakTick == elapsed, exposed && !Flag(_uncovered, index));
        }
        _uncovered = uncovered;
    }

    private void ValidateObservation(long tick, ReadOnlySpan<CoveragePlayer> players, CoverageSignals signals,
        int defenderCount, int receiverCount)
    {
        long previous = _lastTick ?? _snapTick;
        if (!(_lastTick is null && tick == _snapTick) && (previous == long.MaxValue || tick != previous + 1))
        {
            throw new ArgumentOutOfRangeException(nameof(tick), "Coverage requires consecutive committed ticks.");
        }

        int mask = signals.Inactive | signals.Protecting | signals.ContactPermitted;
        if (players.Length != _formation.Roster.Length || (mask >> players.Length) != 0 ||
            defenderCount < _defenders.Length || receiverCount < _recognition.Length ||
            signals.Read is < PlayRead.Undeclared or > PlayRead.Run)
        {
            throw new ArgumentException("Invalid coverage observation or output buffer.");
        }
        for (int i = 0; i < players.Length; i++)
        {
            if (!Valid(players[i]) || players[i].Snapshot.EntityId != _formation.Roster[i] ||
                players[i].Snapshot.TeamId != _formation.Teams[i])
            {
                throw new ArgumentException("Coverage roster changed after binding.", nameof(players));
            }
        }

        BallSnapshot ball = signals.Ball;
        if (ball.Phase is < BallPhase.Dead or > BallPhase.Grounded ||
            !Finite(ball.PositionMeters) || !Finite(ball.VelocityMetersPerSecond))
        {
            throw new ArgumentException("Invalid coverage ball observation.", nameof(signals));
        }
        static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    }

    private int Index(ReceiverKey key) => Distribution.Index(key);
    private int DefenderPlayer(int slot) => _formation.Defenders[slot].Player;
    private int ReceiverPlayer(int index) => _formation.Receivers[index].Player;
    private CoveragePlayer Target(in Tick t, int index) => t.Players[ReceiverPlayer(index)];
    private Job JobAt(int slot) => _check.Assignments[slot].Job;

    private int? Owner(int index)
    {
        for (int slot = 0; slot < _defenders.Length; slot++)
        {
            if (_defenders[slot].Claim?.Target == index) return slot;
        }
        return null;
    }

    private bool Reads(in Tick t, int slot, RouteRead read)
    {
        int index = Index(read.Receiver);
        return t.Live(ReceiverPlayer(index)) &&
            _recognition[index].Recognizes(read.Cue, _settings, t.Elapsed, _formation.Defenders[slot].Reaction);
    }

    private bool InReach(in Tick t, int slot, Vector2 target, float seconds)
    {
        int player = DefenderPlayer(slot);
        float reach = t.Players[player].SprintSpeed * seconds + Yard;
        return t.Live(player) && Vector2.DistanceSquared(t.Players[player].Position, target) <= reach * reach;
    }

    private Vector2? UnderneathRead(in Tick t, int slot, ZoneJob zone, ReceiverKey key, int index)
    {
        CoveragePlayer receiver = Target(t, index);
        Vector2 pos = receiver.Position;
        if (_field.UnderneathWindow(zone, pos) && InReach(t, slot, pos, UnderneathReachSeconds)) return pos;

        float depth = _field.Depth(pos);
        if (MathF.Abs(receiver.Velocity.Y) > MathF.Abs(receiver.Velocity.X) &&
            depth >= -6 * Yard && depth <= (float)_settings.ShortDepthMeters)
        {
            Vector2 intercept = _field.Clamp(pos + receiver.Velocity * 0.65f);
            bool primaryBack = false;
            if (key is BackfieldReceiver)
            {
                foreach (ReceiverKey read in zone.Reads.AsSpan())
                {
                    if (read != key) continue;
                    primaryBack = true;
                    break;
                }
            }
            if ((primaryBack || _field.UnderneathWindow(zone, intercept)) &&
                InReach(t, slot, intercept, UnderneathReachSeconds)) return intercept;
        }
        return null;
    }

    private int? ZoneHelp(in Tick t, int index, ReadOnlySpan<DefenderDecision> decisions)
    {
        CoveragePlayer pose = Target(t, index);
        Vector2 target = pose.Position;
        EntityId id = _formation.Receivers[index].Id;
        Vector2 velocity = _field.OffenseVector(pose.Velocity);
        bool threatening = velocity.X >= (float)_settings.DirectionMinMetersPerSecond &&
            velocity.X >= MathF.Abs(velocity.Y);
        foreach (DefenderDecision decision in decisions)
        {
            int slot = decision.Slot;
            if (JobAt(slot) is not ZoneJob zone || !t.Live(DefenderPlayer(slot)) || _defenders[slot].Claim.HasValue)
                continue;
            bool deep = zone.DeepLane.HasValue;
            if (decision.ReceiverId == id && decision.Rule.Kind is CoverageRule.ShortStopSwitch or CoverageRule.Match &&
                (InReach(t, slot, target, UnderneathReachSeconds) || deep && _field.DeepWindow(zone, target)))
                return slot;

            bool window = deep
                ? _field.DeepWindow(zone, target) &&
                    (threatening || _field.Depth(target) >= _field.Depth(_field.ZoneSpot(zone)) - 5 * Yard) &&
                    InReach(t, slot, _field.AtDepth(_field.CapDepth(zone, target), target.Y), 1)
                : UnderneathRead(t, slot, zone, _formation.Keys[index], index).HasValue &&
                    (decision.ReceiverId is null || decision.ReceiverId == id ||
                     Vector2.DistanceSquared(decision.Aim, target) <= 25 * Yard * Yard);
            if (window) return slot;
        }
        return null;
    }

    private ref struct Tick(ReadOnlySpan<CoveragePlayer> players, CoverageSignals signals, Mode mode,
        long elapsed, CoveragePlayer qb, Vector2 qbEyes)
    {
        internal readonly ReadOnlySpan<CoveragePlayer> Players = players;
        internal readonly CoverageSignals Signals = signals;
        internal readonly Mode Mode = mode;
        internal readonly long Elapsed = elapsed;
        internal readonly CoveragePlayer Qb = qb;
        internal readonly Vector2 QbEyes = qbEyes;
        internal int Exchanged;

        internal readonly bool Live(int player) => !Flag(Signals.Inactive, player);
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;

namespace OpenGridiron.Client;

/// <summary>
/// The quarterback from the snap until the ball is gone or he runs with it. Where he goes, when he throws and what
/// comes of it are committed facts; this decides only how a man doing those things stands, steps and moves his arms.
/// </summary>
internal sealed partial class ContactView
{
    private enum Pocket { None, Snap, Exchange, Drop, Set, Throw, Roll, Run, Watch }

    private const float TurnPerSecond = 4.5f;
    private const float DropLoopSpeed = 2.4f;
    private const float SnapRestMeters = 0.095f;

    private sealed class Passer
    {
        public required ContactActor Actor;
        public Pocket Doing;
        public float Age;
        /// <summary>Seconds he has been set without going anywhere.</summary>
        public float Settled;
        /// <summary>The way his body is turned from the way the simulation faces him, radians to his left.</summary>
        public float Turn;
        public float TurnTo;
        /// <summary>Where the simulation had him facing on the last tick.</summary>
        public float Root;
        public Vector3 Shift;
        public string? Throw;
        public long ReleaseTick;
        public bool Started;
        public bool Moving;
        public Vector3? Aim;
        public bool Pitched;
        public float NextHitch;
        public int Look;
        public float LookFor;
        public bool Left => Actor.LeftHanded;
    }

    private Passer? _qb;
    private bool _passerGone;
    private PlayDefinition? _offense;
    private ulong _playSeed;
    private SnapResult _snap = new(SnapKind.Clean, SnapExchange.GunArrivalTicks, 0);
    private bool _showSnap = true;

    /// <summary>The snap is drawn while the play is live or waiting; a view between plays has another use for the ball.</summary>
    public void ShowSnap(bool show) => _showSnap = show;

    /// <summary>Tells the view what the committed play is, for what only its call can say: the snap, the mesh, the reads.</summary>
    public void SetPlay(PlayOptions options)
    {
        _snap = SnapExchange.For(options);
        _offense = options.Offense;
        _playSeed = options.Seed;
        SetPlayAction(options.Offense);
    }

    private bool Gun => _offense?.Shotgun != false;

    private ContactActor? Center
    {
        get
        {
            foreach (PlayerId id in _offensiveLine)
            {
                if (ActorFor(id) is { RoleLabel: "C" } actor)
                {
                    return actor;
                }
            }

            return null;
        }
    }

    private float _waited;
    private float _atLine;
    private int _signals;
    private string? _signal;

    /// <summary>Something was called at the line: he tells everybody, as soon as he is standing where he can.</summary>
    public void SignalPreSnap(string clip) => _signal = clip;

    /// <summary>
    /// What he does while the ball is on the ground. Eyes first, then a word with the line, then the count; the snap
    /// takes over from whichever it finds him in.
    /// </summary>
    private void WaitForSnap(float seconds)
    {
        if (_playMode && _current.Tick.Value == 0 && !_lastPaused && !_counting && (_atLine += seconds) > 2f)
        {
            // The count is on: the receivers get their weight over the front foot.
            _counting = true;
            foreach (ContactActor other in _actors.Values)
            {
                if (other.LineStance?.StartsWith("WRStance", StringComparison.Ordinal) == true)
                {
                    ApplyContactState(other.PlayerId, null);
                }
            }
        }

        if (!_playMode || _current.Tick.Value != 0 || _offense is null || _lastPaused ||
            _current.Passing?.Ball.Owner is not { } id || ActorFor(id) is not { } actor || QuarterbackStance(actor) is not { } stance ||
            actor.PlayingClip is { } playing && playing != stance)
        {
            return;
        }

        _waited += seconds;
        if (_signal is { } called)
        {
            if (actor.PlayLineAction(called, 0.18f))
            {
                (_signal, _waited) = (null, 0.4f);
            }

            return;
        }

        // Under center his hands have a job already.
        if (Gun && _waited > (_signals == 0 ? 0.8f : 1.6f))
        {
            float roll = TackleSelection.Roll(TackleSelection.Seed(_current, id, id), 83 + _signals);
            string next = _signals == 0 ? "QBSurvey" : (_signals % 4) switch
            {
                1 => roll < 0.5f ? "QBPoint" : "QBPointLeft",
                2 => "QBCadence",
                3 => roll < 0.5f ? "QBLegLift" : "QBClap",
                _ => "QBCadence"
            };
            if (actor.PlayLineAction(next, 0.18f))
            {
                _signals++;
                _waited = 0f;
            }
        }
    }

    private string? QuarterbackStance(ContactActor actor)
    {
        string stance = Gun ? "QBShotgun" : "QBUnderCenter";
        return _quarterbacks.Contains(actor.PlayerId) && _offense is not null && actor.HasClip(stance) ? stance : null;
    }

    private void ResetQuarterback()
    {
        (_qb, _passerGone) = (null, false);
        (_waited, _signals, _atLine, _counting) = (0f, 0, 0f, false);
        ResetExchange();
        (_downfield, _snapSpot) = (0f, Vector3.Zero);
        foreach (PlayerId id in _quarterbacks)
        {
            if (ActorFor(id) is { } actor && actor.Hands is { } hands)
            {
                (hands.Passer, hands.LeftTuck, hands.Authored) = (true, actor.LeftHanded, null);
            }
        }
    }

    private static string Handed(Passer man, string clip) => man.Left && ClipMarkers.Knows(clip + "Left") ? clip + "Left" : clip;

    /// <summary>Runs once per committed tick, after the line and before the contact states are applied.</summary>
    private void UpdateQuarterback(IReadOnlyList<SimulationEvent> events)
    {
        if (!_playMode || _offense is null || _current.Tick.Value <= 0 || _repEnded)
        {
            if (_repEnded)
            {
                _qb = null;
            }

            return;
        }

        if (_qb is null && !_passerGone && _current.Passing?.Ball.Owner is { } first && _quarterbacks.Contains(first) &&
            ActorFor(first) is { InTackle: false, OnGround: false } actor && actor.HasClip("QBPocketIdle"))
        {
            _qb = new Passer { Actor = actor, Doing = _current.Tick.Value <= 3 ? Pocket.Snap : Pocket.Drop, NextHitch = 0.55f };
            if (_snapSpot == Vector3.Zero)
            {
                _snapSpot = Center?.Root.GlobalPosition ?? actor.Root.GlobalPosition;
            }

            // A view that joins a play under way finds him in the pocket already.
            if (_qb.Doing == Pocket.Snap)
            {
                actor.PlayLineAction(Gun ? QuarterbackMotion.Snap(_snap.Kind, Gun) : UnderCenterSnap(_qb), 0.06f, interrupt: true, seekSeconds: LineTick);
                Hike();
            }
        }

        if (_qb is not { } man || PoseFor(_current, man.Actor.PlayerId) is not { } pose)
        {
            return;
        }

        if (man.Actor.InTackle || man.Actor.OnGround)
        {
            (man.Actor.Hands!.Authored, man.Doing) = (null, Pocket.None);
            (_qb, _passerGone) = (null, true);
            return;
        }

        float dt = LineTick;
        man.Age += dt;
        Vector3 velocity = PracticeField.Point(pose.VelocityMetersPerSecond);
        float speed = velocity.Length();
        foreach (SimulationEvent fact in events)
        {
            if (fact.PlayerId == man.Actor.PlayerId)
            {
                switch (fact.Kind)
                {
                    case SimulationEventKind.PassPreparing:
                        BeginThrow(man, pose, velocity);
                        break;
                    case SimulationEventKind.PassReleased when _current.Passing is { } thrown:
                        Let(man, PracticeField.Point(thrown.Diagnostics.AimMeters));
                        break;
                    case SimulationEventKind.PitchStarted:
                        BeginPitch(man, pose, velocity);
                        break;
                    case SimulationEventKind.PossessionReleased when man.Pitched && _current.Passing is { Ball.Phase: BallPhase.InFlight } pitched:
                        if (_current.Tick.Value < man.ReleaseTick - 2 && !man.Actor.InTackle)
                        {
                            // Somebody has hold of him; it goes now.
                            Vector3 lane = TackleSelection.Flat(PracticeField.Point(pitched.Diagnostics.AimMeters) - man.Actor.Root.GlobalPosition);
                            man.Throw = ExchangeMotion.Pitch(lane.Length(), speed, TackleSelection.SignedAngle(man.Actor.Root.GlobalBasis.Z, lane), hit: true).Clip;
                            man.Moving = man.Actor.PlayLayer(man.Throw, LayerMask.Upper, ClipMarkers.Seconds(man.Throw, "Release") - 0.03f, 0.05f, 0.2f);
                            man.Started = man.Moving;
                        }

                        Let(man, PracticeField.Point(pitched.Diagnostics.AimMeters));
                        break;
                    case SimulationEventKind.PumpFaked:
                        Pump(man, pose);
                        break;
                }
            }
            else if (fact.Kind == SimulationEventKind.TackleMissed && ActorFor(fact.PlayerId) is { } missed)
            {
                Evade(man, missed);
            }
        }

        bool has = _current.Passing?.Ball.Owner == man.Actor.PlayerId;
        if (!has && man.Doing is not (Pocket.Throw or Pocket.Watch))
        {
            // Handed off, or knocked loose.
            Leave(man);
            return;
        }

        switch (man.Doing)
        {
            case Pocket.Snap when MeshLive(man) && _snap.Kind == SnapKind.Clean && _current.Tick.Value >= _snap.ArrivalTick + 3:
                // Turning to the back as soon as he has it; out from under center he is half round already.
                man.Turn = Gun ? 0f : 0.3f * (QuarterbackMotion.OpensLeft(_offense) ? 1f : -1f);
                man.Actor.EndClip(Gun ? QuarterbackMotion.Snap(_snap.Kind, Gun) : UnderCenterSnap(man));
                Enter(man, Pocket.Exchange);
                break;
            case Pocket.Snap when _current.Tick.Value >= Math.Max(_snap.ReadyTick, _snap.ArrivalTick) + (Gun ? 6 : 3):
                Enter(man, Pocket.Drop);
                break;
            case Pocket.Throw:
                Throwing(man, speed);
                break;
        }

        if (man.Doing is Pocket.Snap or Pocket.Exchange or Pocket.Drop or Pocket.Set or Pocket.Roll)
        {
            Travel(man, pose, velocity, speed);
        }

        Turned(man, pose, velocity, speed, dt);
        PoseQuarterback(man, velocity, speed);
    }

    private static void Enter(Passer man, Pocket next)
    {
        if (man.Doing != next)
        {
            (man.Doing, man.Age) = (next, 0f);
        }
    }

    /// <summary>He is no longer a passer: his body goes back to the runner's, or the bystander's, way of moving.</summary>
    private void Leave(Passer man)
    {
        man.Actor.SetLinePose(null);
        if (man.Actor.Hands is { } hands)
        {
            hands.Authored = null;
        }

        // Having given it he finishes the motion, whatever his legs do next.
        if (ContactAnimationPlan.HoldsBall(man.Actor.LayerClip) && man.Actor.LayerClip != _meeting?.Passing && man.Actor.LayerClip != "QBGiveDropped")
        {
            man.Actor.StopLayer(0.12f);
        }

        (_qb, _passerGone) = (null, true);
    }

    /// <summary>The center's side of it.</summary>
    private void Hike()
    {
        if (Center is { } center && center.HasClip("CenterSnapGun") && RosterIndex(center.PlayerId) is >= 0 and var index)
        {
            _lineMen[index].OffTheBall = center.PlayLineAction(Gun ? "CenterSnapGun" : "CenterSnapUnder", 0.05f, interrupt: true, seekSeconds: LineTick);
        }
    }

    private bool Snapping(ContactActor actor) => _playMode && _current.Tick.Value is > 0 and < 16 && actor.RoleLabel == "C" &&
        _offensiveLine.Contains(actor.PlayerId) && _qb is not null;

    /// <summary>Which of the things he does without throwing he is doing now, read from where he is really going.</summary>
    private void Travel(Passer man, PlayerSnapshot pose, Vector3 velocity, float speed)
    {
        DecisionTrace decision = _current.Intelligence?.BallDecision ?? DecisionTrace.None;
        Vector3 downfield = Downfield(pose);
        float upfield = velocity.Dot(downfield);
        bool past = LineAhead(man.Actor.Root.GlobalPosition, downfield) < -0.4f;
        bool runs = past || speed > 2.2f && upfield > 0.5f && decision is DecisionTrace.Scramble or DecisionTrace.Carry ||
            speed > 4.2f && upfield > 1.5f;
        if (runs && man.Doing != Pocket.Snap)
        {
            // Gone. The ball comes down out of his hands into his arm and he is a runner like any other.
            bool pulled = man.Actor.LayerClip?.StartsWith("QBPull", StringComparison.Ordinal) == true;
            if (!pulled)
            {
                man.Actor.PlayLayer(Handed(man, "QBTuck"), LayerMask.Upper, 0f, 0.10f, 0.16f);
            }

            if (man.Actor.Hands is { } hands)
            {
                hands.Passer = false;
                hands.LeftTuck = pulled ? ExchangeMotion.LeadsLeft(man.Actor.LayerClip!) : man.Left;
            }

            Enter(man, Pocket.Run);
            return;
        }

        if (MeshLive(man))
        {
            Enter(man, man.Doing == Pocket.Snap ? Pocket.Snap : Pocket.Exchange);
            return;
        }

        if (man.Doing == Pocket.Exchange)
        {
            // Out of it with the ball: whatever is still running of the fake goes on over the drop.
            if (man.Actor.LayerClip?.StartsWith("QBMeshReady", StringComparison.Ordinal) == true)
            {
                man.Actor.StopLayer(0.14f);
            }

            Enter(man, speed > 1.5f ? Pocket.Drop : Pocket.Set);
        }

        if (man.Doing == Pocket.Snap)
        {
            return;
        }

        float across = MathF.Abs(velocity.Dot(Vector3.Up.Cross(downfield)));
        if (speed > 2.1f && across > 0.6f * speed)
        {
            if (man.Doing != Pocket.Roll)
            {
                Enter(man, Pocket.Roll);
                man.Actor.PlayLayer(Handed(man, "QBRollLook"), LayerMask.Upper, 0f, 0.16f, 0.16f);
            }
        }
        else if (man.Doing == Pocket.Roll && speed < 1.7f)
        {
            man.Actor.StopLayer(0.16f);
            Enter(man, Pocket.Set);
        }
        else if (man.Doing == Pocket.Drop && speed < 1.1f && man.Age > 0.12f)
        {
            Enter(man, Pocket.Set);
            man.Actor.PlayLineAction(Handed(man, "QBSet"), 0.10f);
        }
    }

    /// <summary>The ball is still on its way to a back, or he is still showing that it is.</summary>
    private bool MeshLive(Passer man) => (_meeting is { } meeting && meeting.Live && (meeting.Started || _offense?.Concept != PlayConcept.Draw) ||
            _offense?.Concept == PlayConcept.Toss && !man.Pitched) &&
        man.Doing is Pocket.Snap or Pocket.Drop or Pocket.Set or Pocket.Exchange;

    /// <summary>Under center he comes out of it turning the way he has to go: to the back, or for a drop to his arm side.</summary>
    private string UnderCenterSnap(Passer man) => _offense is { } call && (ExchangeMotion.For(call) is not null || call.Concept == PlayConcept.Toss)
        ? QuarterbackMotion.OpensLeft(call) ? "QBSnapUnderLeft" : "QBSnapUnder" : Handed(man, "QBSnapUnder");

    private Vector3 Downfield(PlayerSnapshot pose)
    {
        // The offense faces its line; the side the center is on says which way that is.
        Vector3 own = PracticeField.Point(pose.PositionMeters);
        Vector3 ahead = Center is { } center ? TackleSelection.Flat(center.Root.GlobalPosition - own) : Vector3.Zero;
        Vector3 axis = PracticeField.Point(System.Numerics.Vector3.UnitX) - PracticeField.Point(System.Numerics.Vector3.Zero);
        if (_downfield == 0f)
        {
            _downfield = ahead.Dot(axis) >= 0f ? 1f : -1f;
        }

        return axis.Normalized() * _downfield;
    }

    private float _downfield;
    private Vector3 _snapSpot;

    /// <summary>Metres still to go to the line of scrimmage.</summary>
    private float LineAhead(Vector3 from, Vector3 downfield) => (_snapSpot - from).Dot(downfield);

    private void BeginThrow(Passer man, PlayerSnapshot pose, Vector3 velocity)
    {
        if (_current.Passing is not { ScheduledTransitionTick: { } release } passing)
        {
            return;
        }

        // Committed, not drawn: the same throw has to look the same at any frame rate.
        Vector3 from = PracticeField.Point(pose.PositionMeters);
        Vector3 downfield = Downfield(pose);
        float window = (release.Value - _current.Tick.Value) / (float)_tickRate;
        Vector3 aim;
        if (passing.Diagnostics.Target is { } id && PoseFor(_current, id) is { } target)
        {
            Vector3 at = PracticeField.Point(target.PositionMeters);
            aim = at + PracticeField.Point(target.VelocityMetersPerSecond) * (window + at.DistanceTo(from) / 21f);
        }
        else
        {
            // Over the nearest sideline.
            Vector3 side = Vector3.Up.Cross(downfield);
            float outward = MathF.Sign(TackleSelection.Flat(from).Dot(side));
            aim = from + side * ((outward == 0f ? -1f : outward) * 14f) + downfield * 9f;
        }

        Vector3 lane = TackleSelection.Flat(aim - from);
        float speed = velocity.Length();
        (float rush, bool ahead) = Rush(man.Actor, lane);
        var look = new ThrowLook(lane.Length(), passing.Diagnostics.Style, passing.Diagnostics.Target is not null, rush, ahead,
            velocity.Dot(downfield), speed, speed > 0.5f ? TackleSelection.SignedAngle(velocity, lane) : 0f,
            LineAhead(aim, downfield) > 0.5f, man.Settled);
        // A play thrown on its timing is always thrown on the same tick; how far it goes tells two of them apart.
        float roll = TackleSelection.Roll(TackleSelection.Seed(_current, man.Actor.PlayerId, man.Actor.PlayerId), 61 + (int)(look.Range * 10f));
        bool pulled = _meeting is { Started: true, Fake: false, Over: false };
        man.Throw = Handed(man, pulled && speed < QuarterbackMotion.MovingSpeed ? "QBThrowPull" : QuarterbackMotion.Throw(look, man.Left, roll));
        if (pulled)
        {
            // Out of the back's belly and up: the back never had it, and runs on as though he did.
            Pull(_meeting!, _meeting!.Clock);
            man.Actor.StopLayer(0.08f);
        }

        man.Moving = speed >= QuarterbackMotion.MovingSpeed;
        man.ReleaseTick = release.Value;
        man.Aim = aim;
        man.Started = false;
        Enter(man, Pocket.Throw);
    }

    private void Throwing(Passer man, float speed)
    {
        if (man.Throw is not { } clip)
        {
            return;
        }

        if (!man.Started)
        {
            float window = (man.ReleaseTick - _current.Tick.Value) / (float)_tickRate;
            if (QuarterbackMotion.Timing(clip, window) is not { } timing || _current.Tick.Value < _snap.ArrivalTick)
            {
                return;
            }

            man.Started = true;
            if (man.Moving)
            {
                man.Actor.PlayLayer(clip, LayerMask.Upper, timing.Seek, 0.08f, 0.22f, timing.Speed);
            }
            else
            {
                man.Actor.PlayBodyClip(clip, timing.Seek, 0.09f, timing.Speed);
            }

            return;
        }

        PassingSnapshot? passing = _current.Passing;
        if (passing?.Ball.Phase == BallPhase.Possessed && passing.Ball.Owner == man.Actor.PlayerId)
        {
            // The pump is over, or the throw was called off by a man on his arm or the line under his feet.
            if (!clip.StartsWith("QBPump", StringComparison.Ordinal))
            {
                man.Actor.StopLayer(0.1f);
                man.Actor.EndClip(clip);
            }

            man.Throw = null;
            (man.Settled, man.NextHitch) = (0f, 0.7f);
            Enter(man, speed > 2.1f ? Pocket.Drop : Pocket.Set);
        }
    }

    /// <summary>The ball is gone: true aim, and the arm goes on at its own pace.</summary>
    private static void Let(Passer man, Vector3 aim)
    {
        man.Aim = aim;
        if (man is { Throw: { } clip, Started: true })
        {
            float release = ClipMarkers.Seconds(clip, "Release");
            if (man.Moving)
            {
                man.Actor.Layer?.JumpTo(release);
                man.Actor.Layer?.SetSpeed(1f);
            }
            else if (man.Actor.PlayingClip == clip)
            {
                man.Actor.ContinueClip(clip, release);
            }
        }

        Enter(man, Pocket.Watch);
        man.Settled = 0f;
    }

    private void Pump(Passer man, PlayerSnapshot pose)
    {
        Vector3 from = PracticeField.Point(pose.PositionMeters);
        man.Aim = LookTarget(man) ?? from + Downfield(pose) * 15f;
        bool deep = man.Aim.Value.DistanceTo(from) > 17f;
        man.Throw = Handed(man, deep ? "QBPumpDeep" : "QBPumpShort");
        man.Moving = false;
        man.Started = true;
        man.ReleaseTick = _current.Tick.Value;
        man.Actor.PlayBodyClip(man.Throw, deep ? 0.06f : 0f, 0.09f, deep ? 1.25f : 1f);
        Enter(man, Pocket.Throw);
    }

    /// <summary>Somebody came for him and got nothing: he went under the arm, or pulled his shoulder out of the way.</summary>
    private void Evade(Passer man, ContactActor missed)
    {
        if (man.Doing is not (Pocket.Set or Pocket.Drop) || missed.Root.GlobalPosition.DistanceTo(man.Actor.Root.GlobalPosition) > 2.4f)
        {
            return;
        }

        float side = BodySide(man, missed.Root.GlobalPosition);
        float roll = TackleSelection.Roll(TackleSelection.Seed(_current, man.Actor.PlayerId, missed.PlayerId), 67);
        man.Actor.PlayLineAction(roll < 0.45f ? Handed(man, "QBDuck") : side > 0f ? "QBSlip" : "QBSlipLeft", 0.07f, 1.1f, interrupt: true);
        man.NextHitch = 0.8f;
    }

    private static float BodySide(Passer man, Vector3 at) =>
        TackleSelection.Flat(at - man.Actor.Root.GlobalPosition).Dot(Vector3.Up.Cross(man.Actor.Root.GlobalBasis.Z.Rotated(Vector3.Up, man.Turn)));

    /// <summary>The nearest man on his feet with nobody holding him, and whether he stands where the ball has to go.</summary>
    private (float Distance, bool Ahead) Rush(ContactActor passer, Vector3 lane)
    {
        float nearest = float.MaxValue;
        bool ahead = false;
        PlayerSnapshot? self = PoseFor(_current, passer.PlayerId);
        Vector3 at = self is null ? passer.Root.GlobalPosition : PracticeField.Point(self.PositionMeters);
        for (int i = 0; i < _rosterActors.Length; i++)
        {
            if (_rosterActors[i] is not { OnGround: false } other || PoseFor(_current, other.PlayerId) is not { } pose || pose.TeamId == self?.TeamId)
            {
                continue;
            }

            Vector3 gap = TackleSelection.Flat(PracticeField.Point(pose.PositionMeters) - at);
            float distance = gap.Length() + (_contacts[i].Status == ContactStatus.Engaged ? 0.7f : 0f);
            if (distance < nearest)
            {
                nearest = distance;
                ahead = gap.Dot(lane) > 0.75f * gap.Length() * lane.Length();
            }
        }

        return (nearest, ahead);
    }

    /// <summary>How far round his body stands, and the shift that keeps the foot he pivots on where it is.</summary>
    private void Turned(Passer man, PlayerSnapshot pose, Vector3 velocity, float speed, float dt)
    {
        Vector3 facing = man.Actor.Root.GlobalBasis.Z;
        float Toward(Vector3 direction) => TackleSelection.SignedAngle(facing, direction);
        Vector3 downfield = Downfield(pose);
        float want = 0f;
        float rate = TurnPerSecond;
        bool pivots = false;
        switch (man.Doing)
        {
            case Pocket.Exchange:
                want = Toward(_meeting?.Facing ?? (PoseFor(_current, new PlayerId(2)) is { } back
                    ? TackleSelection.Flat(PracticeField.Point(back.PositionMeters) - man.Actor.Root.GlobalPosition) : downfield));
                rate = Gun ? 9.5f : 6.5f;
                break;
            case Pocket.Throw or Pocket.Watch when man is { Pitched: true, Moving: true }:
                // Square to where he runs; the pitch is all arm.
                want = speed > 0.8f ? Toward(velocity) : 0f;
                rate = 8f;
                break;
            case Pocket.Throw or Pocket.Watch when man.Aim is { } aim && man.Actor.Root.GlobalPosition is var from:
                float at = Toward(TackleSelection.Flat(aim - from));
                if (man.Moving)
                {
                    // Hips go on running; the shoulders get as far round to it as they can.
                    want = speed > 1.2f ? at - Mathf.Clamp(Mathf.AngleDifference(0.8f * Toward(velocity), at), -0.75f, 0.75f) : at * 0.5f;
                }
                else
                {
                    want = Mathf.Clamp(at, -1.7f, 1.7f);
                    pivots = true;
                    rate = 7.5f;
                }

                if (man.Doing == Pocket.Watch && speed > 1.2f && !man.Moving)
                {
                    want = 0f;
                    pivots = false;
                }

                break;
            case Pocket.Roll when speed > 1.2f:
                want = 0.8f * Toward(velocity);
                rate = 6f;
                break;
            case Pocket.Drop when speed > 1.9f:
                want = Mathf.Clamp(Toward(-velocity), -0.5f, 0.5f);
                break;
            case Pocket.Set or Pocket.Drop:
                float look = LookTarget(man) is { } read ? Mathf.Clamp(Mathf.AngleDifference(Toward(downfield), Toward(TackleSelection.Flat(read - man.Actor.Root.GlobalPosition))), -0.9f, 0.9f) : 0f;
                want = Mathf.Clamp(Toward(downfield) + 0.4f * look, -1.6f, 1.6f);
                rate = 3f;
                break;
        }

        float root = man.Actor.Root.GlobalRotation.Y;
        if (man.Doing == Pocket.Exchange)
        {
            // The simulation swings his heading as he opens out. His body goes round once, the short way.
            man.Turn += Mathf.AngleDifference(root, man.Root);
        }

        man.Root = root;
        man.TurnTo = want;
        man.Turn = Mathf.Wrap(man.Turn + Mathf.Clamp(Mathf.AngleDifference(man.Turn, want), -rate * dt, rate * dt), -Mathf.Pi, Mathf.Pi);
        Vector3 shift = Vector3.Zero;
        if (pivots)
        {
            // Rear foot, in the frame of the clip: across and behind the root.
            float scale = man.Actor.Height / 1.914f;
            Vector3 rear = man.Actor.Root.GlobalBasis * new Vector3((man.Left ? 0.075f : -0.075f) * scale, 0f, -0.225f * scale);
            shift = (rear - rear.Rotated(Vector3.Up, man.Turn)).LimitLength(0.3f);
        }

        man.Shift = shift;
    }

    private Vector3? LookTarget(Passer man)
    {
        IReadOnlyList<PlayerAssignmentSnapshot>? rows = _current.Intelligence?.Players;
        if (rows is null)
        {
            return null;
        }

        int routes = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            routes += rows[i].Kind == AssignmentKind.PassRoute ? 1 : 0;
        }

        int wanted = routes == 0 ? -1 : man.Look % routes;
        for (int i = 0; i < rows.Count && wanted >= 0; i++)
        {
            if (rows[i].Kind == AssignmentKind.PassRoute && wanted-- == 0)
            {
                return PoseFor(_current, rows[i].Player) is { } read ? PracticeField.Point(read.PositionMeters) : null;
            }
        }

        return null;
    }

    /// <summary>The posture and the feet for what he is doing this tick.</summary>
    private void PoseQuarterback(Passer man, Vector3 velocity, float speed)
    {
        ContactActor actor = man.Actor;
        float dt = LineTick;
        FootworkStyle feet = FootworkStyle.Passer(man.Left);
        man.Settled = man.Doing == Pocket.Set && speed < 0.45f ? man.Settled + dt : man.Doing == Pocket.Throw ? man.Settled : 0f;
        man.LookFor -= dt;
        if (man.LookFor <= 0f && man.Doing is Pocket.Drop or Pocket.Set or Pocket.Roll)
        {
            // Down the list: a beat on each man, not the same beat every time.
            man.Look++;
            man.LookFor = 0.42f + 0.3f * TackleSelection.Roll(TackleSelection.Seed(_current, actor.PlayerId, actor.PlayerId), 71 + man.Look);
        }

        switch (man.Doing)
        {
            case Pocket.Snap:
                actor.SetLinePose(new LinePose(Handed(man, "QBPocketIdle"), 1f, Gun ? FootworkStyle.Gather : feet with { ChopSeconds = 0f }));
                return;
            case Pocket.Exchange:
                // The ball at his belt until there is somebody to give it to.
                string carried = _meeting is { } met && ExchangeMotion.LeadsLeft(met.Clips.Give) ? "QBMeshReadyLeft" : "QBMeshReady";
                if (actor.LayerClip is null || !ContactAnimationPlan.HoldsBall(actor.LayerClip))
                {
                    actor.PlayLayer(carried, LayerMask.Upper, 0f, 0.14f, 0.16f);
                }

                actor.SetLinePose(speed < 1.1f ? new LinePose(carried, 1f, FootworkStyle.Gather) : null);
                return;
            case Pocket.Drop when speed > 1.9f && velocity.Dot(actor.Root.GlobalBasis.Z.Rotated(Vector3.Up, man.Turn)) < -0.7f * speed:
                actor.EndClip(QuarterbackMotion.Snap(_snap.Kind, Gun));
                actor.SetLinePose(new LinePose(Handed(man, "QBDropCross"), Mathf.Clamp(speed / DropLoopSpeed, 0.6f, 1.6f)));
                return;
            case Pocket.Drop or Pocket.Set:
                (float rush, _) = Rush(actor, velocity);
                float climb = velocity.Dot(actor.Root.GlobalBasis.Z.Rotated(Vector3.Up, man.Turn));
                string posture = rush < 2.3f ? "QBPocketAlert" : climb > 0.35f ? "QBPocketClimb" : "QBPocketIdle";
                actor.SetLinePose(new LinePose(Handed(man, posture), 1f, feet));
                if (rush < 1.7f && Closing(man) && man.Settled >= 0f && actor.PlayLineAction(Handed(man, "QBBrace"), 0.06f))
                {
                    man.NextHitch = man.Settled + 1.2f;
                }
                else if (man.Doing == Pocket.Set && man.Settled > man.NextHitch && rush > 2.6f && actor.PlayLineAction(Handed(man, "QBHitch"), 0.10f))
                {
                    man.NextHitch = man.Settled + 0.75f + 0.5f * TackleSelection.Roll(TackleSelection.Seed(_current, actor.PlayerId, actor.PlayerId), 73);
                }

                return;
            case Pocket.Throw when !man.Started:
                actor.SetLinePose(man.Moving ? null : new LinePose(Handed(man, "QBPocketIdle"), 1f, feet));
                return;
            case Pocket.Watch when man.Actor.PlayingClip == man.Throw && speed > 1.1f && man.Age > 0.28f:
                // Somewhere to be: he does not finish admiring it.
                actor.EndClip(man.Throw!);
                break;
        }

        actor.SetLinePose(null);
    }

    private bool Closing(Passer man)
    {
        TeamId? own = PoseFor(_current, man.Actor.PlayerId)?.TeamId;
        foreach (PlayerSnapshot other in _current.Players)
        {
            if (other.TeamId == own)
            {
                continue;
            }

            Vector3 gap = man.Actor.Root.GlobalPosition - PracticeField.Point(other.PositionMeters);
            if (gap.Length() < 1.6f && PracticeField.Point(other.VelocityMetersPerSecond).Dot(gap.Normalized()) > 1.8f)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The motion his legs are drawn from: what he really does, seen from the way his body is turned.</summary>
    private PracticeMotion TurnedMotion(ContactActor actor, PracticeMotion motion)
    {
        if (_qb is not { Turn: not 0f } man || man.Actor != actor || man.Doing is not (Pocket.Roll or Pocket.Throw or Pocket.Watch or Pocket.Exchange))
        {
            return motion;
        }

        // x to his left, y ahead.
        Vector2 Seen(Vector2 v) => new(v.X * Mathf.Cos(man.Turn) - v.Y * Mathf.Sin(man.Turn), v.X * Mathf.Sin(man.Turn) + v.Y * Mathf.Cos(man.Turn));
        Vector2 going = Seen(new Vector2(motion.LateralShare, motion.ForwardShare));
        return motion with { LateralShare = going.X, ForwardShare = going.Y, Drive = Seen(motion.Drive) };
    }

    /// <summary>Each frame: the turn of his body and what his eyes and shoulders are on. False when he is not passing.</summary>
    private bool PresentQuarterback(ContactActor actor)
    {
        if (_qb is not { } man || man.Actor != actor || man.Doing is Pocket.Run or Pocket.None)
        {
            return false;
        }

        actor.SetVisualYawTarget(0f);
        actor.SetEngagementPose(man.Turn, 0f, man.Shift, 2.6f);
        actor.Hands?.SetContact(null, ContactGrip.None);
        return true;
    }

    private bool PolishQuarterback(ContactActor actor, BodyPolishModifier polish)
    {
        if (_qb is not { } man || man.Actor != actor || man.Doing is Pocket.Run or Pocket.Exchange or Pocket.None or Pocket.Snap)
        {
            return false;
        }

        if (man.Pitched && man.Doing is Pocket.Throw or Pocket.Watch)
        {
            polish.SetUpperBodyFocus(null, 0f, 0f, 0f);
            polish.SetHeadLookTarget(man.Aim + Vector3.Up * 1.1f, 0.7f);
            return true;
        }

        Vector3 eyes = Vector3.Up * actor.Height * 0.9f;
        Vector3? at = man.Doing is Pocket.Throw or Pocket.Watch ? man.Aim : LookTarget(man);
        bool turns = man is { Moving: true, Doing: Pocket.Throw or Pocket.Watch };
        polish.SetUpperBodyFocus(turns ? man.Aim + eyes : null, 0.6f, 0f, turns ? 1f - Mathf.SmoothStep(0.15f, 0.4f, man.Doing == Pocket.Watch ? man.Age : 0f) : 0f);
        polish.SetHeadLookTarget(at is { } spot ? spot + Vector3.Up * 1.5f : null, 0.85f);
        return true;
    }

    /// <summary>The ball on its way from the turf under the center to the quarterback, drawn into the hands the clip has out for it.</summary>
    private void PresentSnap(float alpha)
    {
        long tick = _current.Tick.Value;
        if (!_playMode || !_showSnap || _offense is null || _repEnded || tick > _snap.ArrivalTick || Center is not { } center ||
            _current.Passing?.Ball is not { Owner: { } owner } || !_quarterbacks.Contains(owner) || ActorFor(owner) is not { } passer)
        {
            _ball.ClearSnapFlight();
            return;
        }

        if (tick == 0)
        {
            Vector3 mark = center.Root.GlobalPosition;
            _snapSpot = new Vector3(mark.X, SnapRestMeters, mark.Z);
            _ball.SetSnapFlight(_snapSpot, _snapSpot, 0f);
            return;
        }

        Vector3 hand = passer.Hands is { } hands && passer.HasRig ? hands.HeldBallPose().Origin
            : passer.Root.GlobalPosition + Vector3.Up * passer.Height * 0.58f;
        float progress = (tick - 1 + Mathf.Clamp(alpha, 0f, 1f)) / _snap.ArrivalTick;
        // It starts with the center's arm and is at full speed when it leaves his fingers.
        _ball.SetSnapFlight(_snapSpot, hand, MathF.Pow(Mathf.Clamp(progress, 0f, 1f), 1.25f), Gun ? 0.16f : 0.02f);
        if (progress >= 1f)
        {
            _ball.ClearSnapFlight();
        }
    }
}

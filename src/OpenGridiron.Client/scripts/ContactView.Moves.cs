// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Ball-carrier moves as they are drawn. The simulation says which move started, whom it met and who won; this picks the
/// variant for the speed, room and man it started with, brings the hand or the shoulder to him as the bodies really meet,
/// and shows both men the committed result. A move that is interrupted goes on from the pose it had reached.
/// </summary>
internal sealed partial class ContactView
{
    private const float ArmsLength = 1.2f;
    private CarrierAct? _act;
    private int _wrongSide;
    private long _switchedTick = -1000;

    private sealed class CarrierAct(ContactActor actor, ContactActionKind kind, string clip, long started)
    {
        public ContactActor Actor => actor;
        public ContactActionKind Kind => kind;
        public string Clip { get; set; } = clip;
        public long Started => started;
        public ContactActor? Man { get; set; }
        public float Seconds { get; set; } = 9f;
        public CarrierMoveOutcome Outcome { get; set; } = CarrierMoveOutcome.Active;
        public long ResolvedTick { get; set; } = -1;
        public bool Layered => actor.LayerClip == Clip;
    }

    /// <summary>The runner whose hands and shoulders a move is using, so nothing else sends them elsewhere.</summary>
    private bool Acting(ContactActor actor) => _act is { } act && act.Actor == actor;

    private void StartMove(ContactActor actor, CarrierMoveSnapshot move)
    {
        if (actor.InTackle && ContactStatusFor(actor.PlayerId) == ContactStatus.Open)
        {
            // Out of a bump or a broken tackle straight into the next thing.
            ReleaseTackle();
        }

        MoveFacts facts = FactsFor(actor, move, out ContactActor? man);
        if (CarrierMoveSelection.Clip(facts) is not { } clip || !actor.HasClip(clip))
        {
            actor.PlayCarrierMove(move.Move, move.Side, CutDirection(actor.PlayerId, move.Side));
            return;
        }

        if (actor.InTackle)
        {
            // Held, he can only throw himself down: the muscles take it up and the grip decides how far it gets.
            actor.PlayTackleClip(clip, 0f, 0.08f, 1f, ContactAnimationPlan.CarryProtect);
            return;
        }

        // The committed change of speed is instant; a body takes a step over it.
        Vector3 now = VelocityOf(_current, actor.PlayerId), before = VelocityOf(_previous, actor.PlayerId);
        actor.AbsorbImpulse(now - before);
        if (!actor.ShowingRig && move.Move is ContactActionKind.Juke or ContactActionKind.Spin)
        {
            actor.ApplyContactImpulse(CutDirection(actor.PlayerId, move.Side), move.Move == ContactActionKind.Juke ? 3f : 2f);
        }

        bool chained = _act is { } last && last.Actor == actor;
        float blend = chained ? 0.10f : 0.07f;
        if (ContactAnimationPlan.IsWholeBodyMove(clip))
        {
            float laid = ContactAnimationPlan.TravelSpeed(clip);
            actor.PlayBodyClip(clip, 0f, blend, laid > 0f ? Mathf.Clamp(now.Length() / laid, 0.85f, 1.25f) : 1f);
        }
        else
        {
            actor.PlayLayer(clip, LayerMask.Upper.WithoutArm(actor.BallInLeftArm), 0f, blend, 0.16f);
        }

        _act = new CarrierAct(actor, move.Move, clip, move.StartedTick.Value) { Man = man, Seconds = facts.Seconds };
    }

    private MoveFacts FactsFor(ContactActor actor, CarrierMoveSnapshot move, out ContactActor? man)
    {
        PlayerId id = actor.PlayerId;
        man = null;
        if ((PoseFor(_previous, id) ?? PoseFor(_current, id)) is not { } pose)
        {
            return new MoveFacts(move.Move, 0f, move.Side, actor.BallInLeftArm);
        }

        Vector3 velocity = PracticeField.Point(pose.VelocityMetersPerSecond) with { Y = 0f };
        float speed = velocity.Length();
        Vector3 travel = speed > 0.5f ? velocity / speed : actor.Root.GlobalBasis.Z.Normalized();
        var threat = Threat(id, _previous, floored: move.Move == ContactActionKind.Hurdle);
        man = threat?.Man;
        MoveMan stance = man is null ? MoveMan.None : ContactStatusFor(man.PlayerId) switch
        {
            ContactStatus.Floored or ContactStatus.Downed => MoveMan.Down,
            ContactStatus.Stumbled => MoveMan.Low,
            _ => BalanceFor(man.PlayerId) < 0.5f ? MoveMan.Low : MoveMan.Upright
        };
        float power = man is null ? 0f
            : 0.7f * ((actor.Strength ?? 0.6f) - (man.Strength ?? 0.6f)) + (actor.MassKilograms - man.MassKilograms) / 110f;
        FieldDimensions field = FieldDimensions.Reference;
        float across = MathF.Sign(pose.VelocityMetersPerSecond.X);
        return new MoveFacts(move.Move, speed, move.Side, actor.BallInLeftArm, stance,
            threat is { } seen ? TackleSelection.SignedAngle(travel, seen.Gap) : 0f, threat?.Gap.Length() ?? 9f, threat?.Seconds ?? 9f, power,
            BalanceFor(id), across == 0f ? 99f : (float)field.GoalLineXMeters - pose.PositionMeters.X * across,
            HalfWidth - pose.PositionMeters.Y * across, HalfWidth + pose.PositionMeters.Y * across,
            ContactStatusFor(id) == ContactStatus.Wrapped, actor.LeftFootBack,
            TackleSelection.Roll(TackleSelection.Seed(_current, id, man?.PlayerId ?? id), 57));
    }

    /// <summary>The opponent who will reach him first, or failing one the nearest in front of him.</summary>
    private (ContactActor Man, Vector3 Gap, float Seconds)? Threat(PlayerId id, MatchSnapshot snapshot, bool floored)
    {
        if ((PoseFor(snapshot, id) ?? PoseFor(_current, id)) is not { } pose)
        {
            return null;
        }

        Vector3 velocity = PracticeField.Point(pose.VelocityMetersPerSecond) with { Y = 0f };
        Vector3 travel = velocity.Length() > 0.5f ? velocity.Normalized() : ActorFor(id)!.Root.GlobalBasis.Z.Normalized();
        (ContactActor Man, Vector3 Gap, float Seconds)? best = null;
        for (int i = 0; i < snapshot.Players.Count; i++)
        {
            PlayerSnapshot other = snapshot.Players[i];
            ContactStatus status = ContactStatusFor(other.PlayerId);
            if (other.TeamId == pose.TeamId || status == ContactStatus.Engaged || ActorFor(other.PlayerId) is not { } man ||
                !floored && status is ContactStatus.Floored or ContactStatus.Downed)
            {
                continue;
            }

            Vector3 gap = (PracticeField.Point(other.PositionMeters) - PracticeField.Point(pose.PositionMeters)) with { Y = 0f };
            float distance = gap.Length();
            if (distance is < 0.05f or > 5f || gap.Dot(travel) < -0.5f * distance)
            {
                continue;
            }

            float seconds = SecondsToReach(gap, PracticeField.Point(other.VelocityMetersPerSecond) - velocity);
            if (best is not { } known || seconds < known.Seconds || known.Seconds >= 9f && distance < known.Gap.Length())
            {
                best = (man, gap, seconds);
            }
        }

        return best;
    }

    private static readonly float HalfWidth = (float)FieldDimensions.Reference.SidelineYMeters;

    /// <summary>Until two men closing at <paramref name="relative"/> are an arm's length apart; nine when they never are.</summary>
    private static float SecondsToReach(Vector3 gap, Vector3 relative)
    {
        const float reach = 0.85f;
        relative.Y = 0f;
        float distance = gap.Length();
        if (distance <= reach)
        {
            return 0f;
        }

        float a = relative.LengthSquared(), b = gap.Dot(relative), c = distance * distance - reach * reach;
        float inside = b * b - a * c;
        return a < 0.01f || b >= 0f || inside < 0f ? 9f : MathF.Min(9f, (-b - MathF.Sqrt(inside)) / a);
    }

    private Vector3 VelocityOf(MatchSnapshot snapshot, PlayerId id) =>
        PoseFor(snapshot, id) is { } pose ? PracticeField.Point(pose.VelocityMetersPerSecond) with { Y = 0f } : Vector3.Zero;

    /// <summary>
    /// Whether a committed attempt was answered by the move in progress, which then shows it itself. An attempt the runner
    /// lost to and is held or brought down by belongs to the tackle, which starts from the pose the move had reached.
    /// </summary>
    private bool MoveAnswers(PlayerId tackler, MatchSnapshot snapshot)
    {
        if (_act is not { Outcome: CarrierMoveOutcome.Active } act || snapshot.Contact?.CarrierMove is not { } move ||
            move.StartedTick.Value != act.Started || move.Carrier != act.Actor.PlayerId ||
            move.Outcome is not (CarrierMoveOutcome.Broke or CarrierMoveOutcome.Evaded or CarrierMoveOutcome.Failed))
        {
            return false;
        }

        act.Outcome = move.Outcome;
        act.ResolvedTick = snapshot.Tick.Value;
        act.Man = ActorFor(tackler) ?? act.Man;
        ContactStatus runner = ContactStatusFor(act.Actor.PlayerId);
        if (move.Outcome == CarrierMoveOutcome.Failed && runner is ContactStatus.Wrapped or ContactStatus.Downed)
        {
            _act = null;
            return false;
        }

        if (act.Actor.InTackle || act.Actor.OnGround || act.Man is not { } man)
        {
            return false;
        }

        Vector3 change = VelocityOf(_current, act.Actor.PlayerId) - VelocityOf(_previous, act.Actor.PlayerId);
        act.Actor.AbsorbImpulse(change);
        if (move.Outcome == CarrierMoveOutcome.Failed)
        {
            LoseMove(act, man);
        }
        else
        {
            WinMove(act, man, ContactAnimationPlan.UseDiveTackle(snapshot, tackler, act.Actor.PlayerId));
        }

        return true;
    }

    private void WinMove(CarrierAct act, ContactActor man, bool dived)
    {
        ContactActor runner = act.Actor;
        Vector3 toMan = TackleSelection.Flat(man.Root.GlobalPosition - runner.Root.GlobalPosition).Normalized();
        bool hisLeft = man.Root.GlobalBasis.X.Dot(runner.Root.GlobalPosition - man.Root.GlobalPosition) > 0f;
        switch (act.Kind)
        {
            case ContactActionKind.StiffArm when (man.Root.GlobalPosition - runner.Root.GlobalPosition).Length() > ArmsLength:
                // He threw himself at him from too far out for a hand to have been what stopped him.
                act.Man = null;
                PresentMiss(man, runner.PlayerId);
                break;
            case ContactActionKind.StiffArm when BallSide(runner, toMan) > 0.8f:
                // Nobody stiff-arms round his own back: he shrugs him off with the shoulder that is there.
                _act = null;
                runner.StopLayer(0.1f);
                PlayBroken(runner, man, completedPowerMove: false);
                break;
            case ContactActionKind.StiffArm:
                // The shoulder the hand is on goes; the hand stays on it until he is gone.
                runner.Layer?.JumpTo(CarrierMoveSelection.HitSeconds(act.Clip));
                man.AbsorbImpulse(VelocityOf(_current, man.PlayerId) - VelocityOf(_previous, man.PlayerId));
                man.PlayLayer(hisLeft ? "StiffArmedLeft" : "StiffArmed", LayerMask.Upper, 0f, 0.05f, 0.25f);
                AddCameraShake(0.2f);
                break;
            case ContactActionKind.Truck:
                runner.Layer?.JumpTo(CarrierMoveSelection.HitSeconds(act.Clip));
                runner.ApplyContactImpulse(-toMan, 0.8f);
                if (ContactStatusFor(man.PlayerId) != ContactStatus.Floored)
                {
                    man.AbsorbImpulse(VelocityOf(_current, man.PlayerId) - VelocityOf(_previous, man.PlayerId));
                    man.ApplyContactImpulse(toMan, 2.2f);
                    man.PlayLayer(hisLeft ? "TruckedLeft" : "Trucked", LayerMask.Upper, 0f, 0.04f, 0.25f);
                }

                AddCameraShake(0.45f);
                break;
            case ContactActionKind.Hurdle when act.Clip.StartsWith("HurdleLow", StringComparison.Ordinal) ||
                act.Clip.StartsWith("HurdleHigh", StringComparison.Ordinal):
                // He clears a man who has thrown himself flat, and only just clears one who has not.
                ChangeBody(act, dived ? "HurdleDivingDefender" : "HurdlePartialContact", runner.ClipSeconds, 0.09f);
                break;
        }
    }

    /// <summary>How far round toward the arm with the ball a man is, in radians from straight ahead.</summary>
    private static float BallSide(ContactActor runner, Vector3 toMan) =>
        TackleSelection.SignedAngle(runner.Root.GlobalBasis.Z, toMan) * (runner.BallInLeftArm ? 1f : -1f);

    /// <summary>
    /// With time to do it, the ball goes to the arm away from the man who is coming, which leaves the near one free for
    /// him. Once settled it stays there a while; a passer keeps his where he can throw it.
    /// </summary>
    private void MindTheBall()
    {
        if (_liveCarrier is not { } id || _repEnded || ActorFor(id) is not { Hands: { Passer: false, Switching: null } hands } runner ||
            runner.InTackle || runner.OnGround || Acting(runner) || ReceptionOf(id) is not null ||
            ContactStatusFor(id) != ContactStatus.Open || !LocomotionPlayback.IsLocomotion(runner.PlayingClip) || !WrongArm(runner))
        {
            _wrongSide = 0;
            return;
        }

        if (++_wrongSide > 5 && _current.Tick.Value - _switchedTick > 2 * _tickRate)
        {
            _switchedTick = _current.Tick.Value;
            _wrongSide = 0;
            hands.SwitchArms();
        }
    }

    private bool WrongArm(ContactActor runner)
    {
        var threat = Threat(runner.PlayerId, _current, floored: false);
        if (threat is { } man && (man.Seconds < 1.3f || man.Gap.Length() < 4.5f))
        {
            return man.Seconds > 0.42f && BallSide(runner, man.Gap) is > 0.35f and < 2.4f;
        }

        // Nobody near: by the sideline it belongs in the outside arm.
        if (PoseFor(_current, runner.PlayerId) is not { } pose || HalfWidth - MathF.Abs(pose.PositionMeters.Y) > 8f)
        {
            return false;
        }

        Vector3 outside = PracticeField.Point(new System.Numerics.Vector3(0, pose.PositionMeters.Y, 0)) - PracticeField.Point(System.Numerics.Vector3.Zero);
        return BallSide(runner, TackleSelection.Flat(outside)) is < -0.5f and > -2.6f;
    }

    private void LoseMove(CarrierAct act, ContactActor man)
    {
        ContactActor runner = act.Actor;
        bool hisLeft = act.Clip.EndsWith("Left", StringComparison.Ordinal);
        switch (act.Kind)
        {
            case ContactActionKind.StiffArm:
                ChangeLayer(act, hisLeft ? "StiffArmFailedLeft" : "StiffArmFailed", 9 / 60f);
                break;
            case ContactActionKind.Truck:
                bool both = ContactStatusFor(man.PlayerId) == ContactStatus.Stumbled;
                ChangeLayer(act, (both ? "TruckMutual" : "TruckFailed") + (hisLeft ? "Left" : string.Empty), 10 / 60f);
                Vector3 off = TackleSelection.Flat(man.Root.GlobalPosition - runner.Root.GlobalPosition).Normalized();
                runner.ApplyContactImpulse(-off, 1.8f);
                man.ApplyContactImpulse(off, 1.6f);
                AddCameraShake(0.4f);
                break;
            case ContactActionKind.Spin:
                ChangeBody(act, "SpinFailed", MathF.Min(runner.ClipSeconds, 11 / 60f), 0.12f);
                break;
            case ContactActionKind.Hurdle:
                ChangeBody(act, "HurdleFailed", MathF.Min(runner.ClipSeconds, 9 / 60f), 0.10f);
                break;
            default:
                // Clipped in the middle of a cut: the next step is a stumble.
                runner.Layer?.Stop(0.08f);
                runner.PlayStumble(MathF.Max(0.35f, 1f - BalanceFor(runner.PlayerId)),
                    TackleSelection.SignedAngle(runner.Root.GlobalBasis.Z, man.Root.GlobalPosition - runner.Root.GlobalPosition) > 0f);
                break;
        }
    }

    private static void ChangeLayer(CarrierAct act, string clip, float seconds)
    {
        act.Actor.PlayLayer(clip, LayerMask.Upper.WithoutArm(act.Actor.BallInLeftArm), seconds, 0.07f, 0.2f);
        act.Clip = clip;
    }

    private static void ChangeBody(CarrierAct act, string clip, float seconds, float blend)
    {
        // Same side, same moment: only what happens from here on is different.
        clip += act.Clip.EndsWith("Left", StringComparison.Ordinal) ? "Left" : string.Empty;
        float laid = ContactAnimationPlan.TravelSpeed(clip);
        act.Actor.PlayBodyClip(clip, seconds, blend, laid > 0f ? 1.1f : 1f);
        act.Clip = clip;
    }

    /// <summary>Once per committed tick: the hit is brought to the man, and a move whose clip is over lets go.</summary>
    private void UpdateMove()
    {
        MindTheBall();
        if (_act is not { } act)
        {
            return;
        }

        ContactActor runner = act.Actor;
        if (runner.InTackle || runner.OnGround || _repEnded || runner.LayerClip != act.Clip && runner.PlayingClip != act.Clip ||
            _current.Passing?.Ball.Owner != runner.PlayerId)
        {
            _act = null;
            return;
        }

        if (!act.Layered || CarrierMoveSelection.HitSeconds(act.Clip) is not (> 0f and var hit) || runner.Layer is not { } layer)
        {
            return;
        }

        act.Seconds = 9f;
        if (act.Outcome == CarrierMoveOutcome.Active && Threat(runner.PlayerId, _current, floored: false) is { } next)
        {
            // Whoever is going to get there first is the one it is for.
            (act.Man, act.Seconds) = (next.Man, next.Seconds);
        }

        float left = hit - layer.Time;
        // He winds up no faster than an arm moves and waits, arm out or pads down, for a man who is still coming.
        layer.SetSpeed(act.Outcome != CarrierMoveOutcome.Active || act.Seconds > 0.6f ? 1f
            : left > 0f ? Mathf.Clamp(left / MathF.Max(act.Seconds - 0.04f, 0.02f), 0.45f, 2.2f)
            : 0.3f);
    }

    /// <summary>The move being drawn, for the lab: clip, its time, when the man arrives, and how far the free palm is from him.</summary>
    internal string TraceMove()
    {
        if (_act is not { } act)
        {
            return $"move=- carrier={_liveCarrier} " + (_liveCarrier is { } id && ActorFor(id) is { } man0 ? $"{man0.PlayingClip}+{man0.LayerClip} ball={(man0.BallInLeftArm ? "L" : "R")} wrong={_wrongSide} threat={(Threat(id, _current, false) is { } t ? $"{BallSide(man0, t.Gap) * 57.3f:F0}deg {t.Gap.Length():F1}m {t.Seconds:F2}s" : "-")} status={ContactStatusFor(id)}" : "");
        }

        ContactActor runner = act.Actor;
        float time = act.Layered ? runner.Layer!.Time : runner.PlayingClip == act.Clip ? runner.ClipSeconds : -1f;
        (float left, float right) = runner.Hands?.BlockHandWeights ?? default;
        float gap = act.Man is { } man && runner.Hands is { } hands
            ? hands.Palm(right: runner.BallInLeftArm).DistanceTo(man.BodyPosition + Vector3.Up * man.Height * 0.66f) : -1f;
        return FormattableString.Invariant(
            $"move={act.Clip} t={time:F2} arrives={act.Seconds:F2} {act.Outcome} ballside={(act.Man is { } it ? BallSide(runner, TackleSelection.Flat(it.Root.GlobalPosition - runner.Root.GlobalPosition)) * 57.3f : 0f):F0} hands={left:F2}/{right:F2} palm={gap:F2} apart={(act.Man is { } him ? him.Root.GlobalPosition.DistanceTo(runner.Root.GlobalPosition) : -1f):F2}");
    }

    private const float StiffArmMeters = 1.12f;

    /// <summary>
    /// How far a stiff-arm keeps this body from where the simulation has it. The committed spots come closer than an arm is
    /// long; the man it is on gives most of the difference and the runner leans off him for the rest.
    /// </summary>
    private Vector3 HeldOff(ContactActor actor)
    {
        if (_act is not { Kind: ContactActionKind.StiffArm, Layered: true, Man: { OnGround: false, InTackle: false } man } act ||
            actor != man && actor != act.Actor || act.Outcome == CarrierMoveOutcome.Failed || ArmReach(act) is not (> 0.01f and var reach))
        {
            return Vector3.Zero;
        }

        Vector3 between = TackleSelection.Flat(man.Root.GlobalPosition - act.Actor.Root.GlobalPosition);
        float short_ = MathF.Max(0f, StiffArmMeters - between.Length()) * reach;
        return between.Normalized() * (short_ * (actor == man ? 0.70f : -0.30f));
    }

    /// <summary>How much of a stiff-arm is on the man, 0..1: up as the hand arrives, gone once he is on his way.</summary>
    private float ArmReach(CarrierAct act)
    {
        float hit = CarrierMoveSelection.HitSeconds(act.Clip);
        float since = act.ResolvedTick < 0 ? 0f : (_current.Tick.Value - act.ResolvedTick) / (float)_tickRate;
        return hit > 0f && act.Actor.Layer is { } layer
            ? Mathf.SmoothStep(hit - 0.09f, hit - 0.01f, layer.Time) * (1f - Mathf.SmoothStep(0.18f, 0.34f, since)) : 0f;
    }

    /// <summary>Puts the free hand on the man it is meant for. True while the move owns this runner's hands.</summary>
    private bool PresentMove(ContactActor actor)
    {
        if (_act is not { } act || act.Actor != actor)
        {
            return false;
        }

        float reach = 0f;
        if (act is { Kind: ContactActionKind.StiffArm, Layered: true, Man: { OnGround: false } man })
        {
            reach = ArmReach(act);
            bool left = !actor.BallInLeftArm;
            HandSpot spot = act.Clip.StartsWith("StiffArmGlancing", StringComparison.Ordinal) ? HandSpot.UpperArm : HandSpot.Chest;
            actor.Hands?.SetBlockHands(reach > 0.01f ? man : null, spot, left ? reach : 0f, spot, left ? 0f : reach, reaching: true);
            // Across his own body he has to turn further to get it there.
            float across = Mathf.Clamp(BallSide(actor, TackleSelection.Flat(man.Root.GlobalPosition - actor.Root.GlobalPosition)), 0f, 0.8f);
            actor.SetVisualYawTarget(VisualYawOffsetToward(actor, man.Root.GlobalPosition, 0.30f + 0.45f * across) * reach);
        }

        if (reach <= 0.01f)
        {
            actor.Hands?.SetContact(null, ContactGrip.None);
            actor.SetVisualYawTarget(0f);
        }

        return true;
    }
}

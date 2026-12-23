// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using Vec2 = System.Numerics.Vector2;

namespace OpenGridiron.Client;

/// <summary>
/// Route running and coverage from the hips up: the stem, the lie, the break; the pedal, the hips turning, the running
/// with him and the looking for the ball. The legs are the gait's own. A break is started early enough that its plant
/// falls where the called route turns; everything else is read from where the two men are and how they are moving.
/// </summary>
internal sealed partial class ContactView
{
    // The trunk and the eyes of a man running with another; the arms stay the stride's.
    private static readonly LayerMask Running = new(0.6f, 0.8f, 1f, 0f, 0f);

    /// <summary>Metres downfield at which a route turns, the clip for it, and whether it turns out (1) or in (-1).</summary>
    private readonly record struct RouteBreak(float Depth, string Clip, float Out);

    private static RouteBreak[] BreaksOf(RouteKind route, RouteMove move, float depth) => move switch
    {
        // The first half of a double move is the route it pretends to be.
        RouteMove.HitchAndGo => [new(5.6f, "WRBreakDoubleMove", -1f)],
        RouteMove.SlantAndGo => [new(2.4f, "WRBreakSlant", -1f), new(4.9f, "WRStemReaccelerate", 1f)],
        RouteMove.OutAndUp => [new(4.8f, "WRBreakSpeedOut", 1f), new(5.4f, "WRStemReaccelerate", -1f)],
        RouteMove.PostCorner => [new(depth * 0.42f, "WRBreakPost", -1f), new(depth * 0.58f, "WRBreakCorner", 1f)],
        RouteMove.CornerPost => [new(depth * 0.40f, "WRBreakCorner", 1f), new(depth * 0.55f, "WRBreakPost", -1f)],
        RouteMove.Comeback => [new(depth + 0.4f, "WRBreakComeback", 1f)],
        RouteMove.Whip => [new(2.6f, "WRBreakPivot", 1f)],
        _ => route switch
        {
            RouteKind.Slant => [new(MathF.Max(depth, 3f) * 0.24f + 0.4f, "WRBreakSlant", -1f)],
            RouteKind.Post => [new(depth * 0.63f, "WRBreakPost", -1f)],
            RouteKind.Corner => [new(depth * 0.63f, "WRBreakCorner", 1f)],
            RouteKind.Out => [new(MathF.Max(depth, 2.6f), depth <= 6f ? "WRBreakSpeedOut" : "WRBreakSquareOut", 1f)],
            RouteKind.Dig => [new(MathF.Max(depth, 5f), "WRBreakSquareIn", -1f)],
            RouteKind.Curl => [new(MathF.Max(depth, 5f) - 0.2f, depth >= 7f ? "WRBreakCurl" : "WRBreakStop", -1f)],
            _ => []
        }
    };

    private static string Turned(string clip, bool left) => ClipMarkers.Knows(clip + "Right") ? clip + (left ? "Left" : "Right") : Sided(clip, left);

    // ---- The receiver ----

    /// <summary>True when what he is doing belongs to his route and nothing more general should be laid over it.</summary>
    private bool RunRoute(ContactActor actor, ref Runner man, int index, PracticeMotion motion, PlayerSnapshot pose, bool releasing)
    {
        if (index >= 11 || _attack == 0f || _current.Intelligence?.Players is not { } rows || index >= rows.Count || rows[index].Kind != AssignmentKind.PassRoute ||
            !WithThePasser || _quarterbacks.Contains(actor.PlayerId) || !actor.HasClip("WRStemVertical"))
        {
            return false;
        }

        Vec2 spot = InPlay(pose), going = GoingInPlay(pose);
        man.From ??= spot;
        float ran = spot.X - man.From.Value.X, outward = MathF.Sign(man.From.Value.Y - _ballY);
        RouteBreak[] breaks = man.Route ??= BreaksOf(rows[index].Route, rows[index].Move, rows[index].DepthMeters);
        float left = float.MaxValue;
        if (man.Breaks < breaks.Length)
        {
            RouteBreak next = breaks[man.Breaks];
            string clip = Turned(next.Clip, ToHisLeft(pose, new Vec2(0f, next.Out * outward)) > 0f);
            float plant = ClipMarkers.Seconds(clip, "Plant", 0.1f), speed = MathF.Max(going.X, 0.1f);
            left = (next.Depth - ran) / speed - plant;
            if (ran > next.Depth + 1.2f)
            {
                man.Breaks++;
            }
            else if (left <= 0f && motion.Speed > 2f)
            {
                man.Breaks++;
                Begin(actor, ref man, Accent.Route, clip, false, Mathf.Clamp(-left, 0f, plant), 0.09f);
                return true;
            }
            else if (!releasing && man.Braking > 0.05f && next.Depth - ran < 5f)
            {
                // Getting under control for the break is not stopping.
                if (man.Playing == Accent.None && !man.Faked && left > 0.2f)
                {
                    man.Faked = true;
                    Begin(actor, ref man, Accent.Fake, Sided("WRStemThrottle", TackleSelection.Roll(TackleSelection.Seed(_current, actor.PlayerId, actor.PlayerId), 47) < 0.5f), false, 0f, 0.12f);
                }

                return true;
            }
        }

        if (releasing || man.Playing == Accent.Route && man.Age < 0.55f)
        {
            return true;
        }

        if (man.Breaks == breaks.Length && breaks.Length > 0 && rows[index].Move != RouteMove.HitchAndGo && motion.Speed < 2.4f)
        {
            // He has sat down in his route and is waiting on the ball, not setting off again.
            return true;
        }

        if (man.Playing != Accent.None || motion.Speed < 3.2f || man.Age < 0.35f)
        {
            // Between the last stride of one thing and the first of the next he only runs.
            return false;
        }

        ulong seed = TackleSelection.Seed(_current, actor.PlayerId, actor.PlayerId);
        if (!man.Faked && man.Breaks < breaks.Length && left is > 0.18f and < 0.42f)
        {
            man.Faked = true;
            float roll = TackleSelection.Roll(seed, 41);
            if (roll < 0.62f)
            {
                // The other way from where he is going.
                bool there = ToHisLeft(pose, new Vec2(0f, -breaks[man.Breaks].Out * outward)) > 0f;
                Begin(actor, ref man, Accent.Fake, Sided(roll < 0.2f ? "RouteNod" : roll < 0.42f ? "WRStemShoulderFake" : "WRStemHeadFake", there), false, 0f, 0.08f);
                return true;
            }
        }

        if (left < 0.45f || man.Age < 0.55f || Stem(pose, man, motion, going, seed) is not { } stem)
        {
            return false;
        }

        man.Stems++;
        Begin(actor, ref man, Accent.Fake, stem, false, 0f, 0.14f);
        return true;
    }

    /// <summary>What he does with the ground between the line and the break depends on where the man covering him is.</summary>
    private string? Stem(PlayerSnapshot pose, in Runner man, PracticeMotion motion, Vec2 going, ulong seed)
    {
        bool either = TackleSelection.Roll(seed, 43 + man.Stems) < 0.5f;
        if (motion.Drive.Y < -2.2f)
        {
            return Sided("WRStemThrottle", either);
        }

        if (motion.Drive.Y > 2.6f && motion.Speed < 5.6f && man.Stems > 0)
        {
            return Sided("WRStemReaccelerate", either);
        }

        if (NearestOpponent(pose) is { } other)
        {
            Vec2 gap = InPlay(other) - InPlay(pose);
            float across = ToHisLeft(pose, gap);
            bool on = across > 0f;
            if (gap.X > 1.6f && gap.Length() < 6f)
            {
                return Sided("WRStemAttackLeverage", on);
            }

            if (MathF.Abs(gap.X) < 0.9f && MathF.Abs(across) < 1.35f)
            {
                return Sided("WRStemLean", on);
            }

            if (gap.X < -0.6f && gap.Length() < 2.6f)
            {
                return Sided("WRStemStackDefender", on);
            }
        }

        float drift = going.X > 1f ? going.Y / going.X : 0f;
        if (MathF.Abs(drift) is > 0.09f and < 0.7f)
        {
            bool inside = drift * (InPlay(pose).Y - _ballY) < 0f;
            return Sided(inside ? "WRStemInside" : "WRStemOutside", ToHisLeft(pose, new Vec2(0f, drift)) > 0f);
        }

        return man.Stems < 2 ? Sided("WRStemVertical", either) : null;
    }

    /// <summary>The ball is still the passer's to throw, or in the air.</summary>
    private bool WithThePasser => _current.Passing is { Ball: { } ball } && Kick is null &&
        (ball.Phase is BallPhase.InFlight or BallPhase.Snapping or BallPhase.Preparing || ball.Owner is { } owner && _quarterbacks.Contains(owner));

    private int FlightTicks => _current.Passing is { Ball.Phase: BallPhase.InFlight } live ? (int)(_current.Tick.Value - live.PhaseStartedTick.Value) : -1;

    private PlayerSnapshot? NearestOpponent(PlayerSnapshot self)
    {
        PlayerSnapshot? best = null;
        float nearest = float.MaxValue;
        foreach (PlayerSnapshot other in _current.Players)
        {
            float away = System.Numerics.Vector3.DistanceSquared(other.PositionMeters, self.PositionMeters);
            if (other.TeamId != self.TeamId && away < nearest)
            {
                (best, nearest) = (other, away);
            }
        }

        return best;
    }

    // ---- The defender ----

    /// <summary>The receiver he is with: the one he was given, or whoever is in his way.</summary>
    private PlayerSnapshot? MarkOf(int index, PlayerSnapshot pose)
    {
        if (_current.Intelligence?.Players is not { } rows || index >= rows.Count)
        {
            return null;
        }

        if (rows[index].Kind == AssignmentKind.ManCover && rows[index].TargetSlot is > 0 and < 11)
        {
            return _current.Players[rows[index].TargetSlot];
        }

        PlayerSnapshot? best = null;
        float nearest = 4.5f;
        for (int i = 1; i < 11; i++)
        {
            float away = (InPlay(_current.Players[i]) - InPlay(pose)).Length();
            if (rows[i].Kind == AssignmentKind.PassRoute && away < nearest)
            {
                (best, nearest) = (_current.Players[i], away);
            }
        }

        return best;
    }

    private bool Cover(ContactActor actor, ref Runner man, int index, PracticeMotion motion, PlayerSnapshot pose, bool wasBackward)
    {
        if (index < 11 || _attack == 0f || !WithThePasser || AssignmentOf(actor.PlayerId) is not (AssignmentKind.ManCover or AssignmentKind.ZoneCover) ||
            !actor.HasClip("DBHipOpenRight"))
        {
            return false;
        }

        man.Opened += LineTick;
        PlayerSnapshot? mark = MarkOf(index, pose);
        Vec2 gap = mark is null ? default : InPlay(mark) - InPlay(pose);
        if (FlightTicks >= 0 && Look(actor, ref man, motion, pose, mark, gap))
        {
            return true;
        }

        if (man.Playing == Accent.Open && man.Age < 0.42f)
        {
            return true;
        }

        if (Open(actor, ref man, motion, pose, gap, wasBackward))
        {
            return true;
        }

        if (man.Backward)
        {
            Pedal(actor, ref man, motion, mark, gap);
            return true;
        }

        if (man.Playing == Accent.Pedal)
        {
            bool weaving = man.Held?.StartsWith("DBWeave", StringComparison.Ordinal) == true;
            if (weaving && motion.Speed < 1.2f)
            {
                Begin(actor, ref man, Accent.Cover, Sided("DBWeaveRecover", man.Held == "DBWeaveLeft"), false, 0f, 0.1f);
            }
            else
            {
                man.Playing = Accent.None;
                actor.StopLayer(0.14f);
            }

            man.Held = null;
        }

        if (man.Driving > 0.03f && motion.Speed < 2.6f && man.Playing != Accent.Cover && _current.Tick.Value > 12)
        {
            Vec2 going = GoingInPlay(pose);
            bool left = ToHisLeft(pose, new Vec2(0f, going.Y)) > 0f;
            string clip = FlightTicks >= 0 && going.X < 0.5f ? Sided("DBBreakDownhill", actor.LeftFootBack)
                : MathF.Abs(going.Y) > 0.75f * MathF.Abs(going.X) + 0.3f
                    ? Sided(going.Y * (InPlay(pose).Y - _ballY) < 0f ? "DBBreakInside" : "DBBreakOutside", left)
                    : Sided("DBBreakForward", actor.LeftFootBack);
            Begin(actor, ref man, Accent.Cover, clip, false, 0.04f, 0.09f);
            return true;
        }

        if (man.Playing == Accent.Cover && man.Age < 0.45f)
        {
            return true;
        }

        return mark is not null && motion.Speed > 3.2f && motion.ForwardShare > 0.6f && gap.Length() < 5f && Stride(actor, ref man, motion, pose, mark, gap);
    }

    /// <summary>His hips: out of the pedal, back the other way, or all the way round after a man who crossed him.</summary>
    private bool Open(ContactActor actor, ref Runner man, PracticeMotion motion, PlayerSnapshot pose, Vec2 gap, bool wasBackward)
    {
        if (motion.Speed < 1.1f || MathF.Abs(motion.YawRateRadiansPerSecond) < 3f || MathF.Abs(man.Turned) < 0.22f)
        {
            return false;
        }

        bool left = man.Turned > 0f, passed = gap.X > 0.4f && gap.Length() is > 0.1f and < 3.5f;
        bool back = man.Opened < 1.3f && man.OpenedLeft != left;
        // Caught going the wrong way with no time to do it properly.
        bool fooled = back && man.Opened < 0.62f || PressOf(actor.PlayerId) is { } press && _duels.TryGetValue(press.Defender, out Duel? duel) && duel.FalseStep && man.Opened > 5f;
        string? clip = fooled ? "DBFalseStepRecover" : back ? "DBHipFlip"
            : !wasBackward && passed && MathF.Abs(man.Turned) > 0.9f ? "DBSpeedTurn"
            : !wasBackward ? null
            : passed && ToHisLeft(pose, gap) * man.Turned < 0f ? "DBSpeedTurn"
            : MathF.Abs(gap.Y) > 1.6f && gap.Length() < 6f ? "DBCrossoverRun" : "DBHipOpen";
        if (clip is null)
        {
            return false;
        }

        Begin(actor, ref man, Accent.Open, Turned(clip, left), false, back ? 0.07f : 0.05f, 0.08f);
        (man.Opened, man.OpenedLeft, man.Held) = (0f, left, null);
        return true;
    }

    private void Pedal(ContactActor actor, ref Runner man, PracticeMotion motion, PlayerSnapshot? mark, Vec2 gap)
    {
        bool zone = AssignmentOf(actor.PlayerId) == AssignmentKind.ZoneCover;
        string clip = MathF.Abs(motion.LateralShare) > 0.30f && motion.Speed > 1.1f ? motion.LateralShare > 0f ? "DBWeaveLeft" : "DBWeaveRight"
            : motion.Speed > 3.1f ? "DBBackpedalFast"
            : zone && (mark is null || gap.Length() > 8f) ? "DBSoftPedal"
            : motion.Speed < 1.7f ? "DBBackpedalRead" : "DBBackpedalControlled";
        if (man.Playing == Accent.Pedal && (man.Held == clip || man.Age < 0.28f) || man.Playing == Accent.Cover && man.Age < 0.3f)
        {
            return;
        }

        Keep(actor, ref man, Accent.Pedal, clip, LayerMask.Upper);
    }

    /// <summary>Running with a receiver: behind him, beside him, or getting there.</summary>
    private bool Stride(ContactActor actor, ref Runner man, PracticeMotion motion, PlayerSnapshot pose, PlayerSnapshot mark, Vec2 gap)
    {
        Vec2 his = GoingInPlay(mark), own = GoingInPlay(pose);
        if (his.Length() < 2.5f)
        {
            Drop(actor, ref man);
            return false;
        }

        Vec2 way = Vec2.Normalize(his);
        float ahead = Vec2.Dot(gap, way), across = ToHisLeft(pose, gap);
        bool on = across > 0f, level = MathF.Abs(ahead) < 0.9f && MathF.Abs(across) < 2.2f;
        if (man.Playing is Accent.None or Accent.Match)
        {
            if (ahead > 1.9f && motion.Drive.Y > 1.2f && man.Chased < 1 && his.Length() > 4.5f)
            {
                man.Chased++;
                Begin(actor, ref man, Accent.Cover, Sided("DBRecoverySprint", on), false, 0f, 0.12f);
                return true;
            }

            if (level && man.Trailed > 0.35f && own.Length() > his.Length() - 0.4f)
            {
                man.Trailed = -9f;
                Begin(actor, ref man, Accent.Cover, Sided("DBRecoverTopPosition", on), false, 0.05f, 0.12f);
                return true;
            }

            float edge = (float)FieldDimensions.Reference.SidelineYMeters - MathF.Abs(InPlay(mark).Y);
            if (level && !man.Squeezed && edge < 4.5f && MathF.Abs(InPlay(pose).Y) < MathF.Abs(InPlay(mark).Y) && MathF.Abs(across) < 1.5f)
            {
                man.Squeezed = true;
                Begin(actor, ref man, Accent.Cover, Sided("DBSqueezeBoundary", on), false, 0f, 0.14f);
                return true;
            }
        }

        if (man.Playing is not (Accent.None or Accent.Match))
        {
            return false;
        }

        man.Trailed = ahead >= 0.9f ? man.Trailed + LineTick : man.Trailed;
        bool inside = MathF.Abs(InPlay(pose).Y - _ballY) < MathF.Abs(InPlay(mark).Y - _ballY);
        string clip = level ? on ? "DBInPhaseLeft" : "DBInPhaseRight"
            : ahead >= 0.9f && gap.Length() < 3f ? MathF.Abs(across) < 0.45f ? "DBTrailBehind" : Sided(inside ? "DBTrailInside" : "DBTrailOutside", on)
            : Sided("DBMatchStride", on);
        if (man.Playing == Accent.None || man.Held != clip && man.Age > 0.4f)
        {
            Keep(actor, ref man, Accent.Match, clip, Running);
        }

        return MathF.Abs(motion.YawRateRadiansPerSecond) < 2.5f;
    }

    /// <summary>
    /// The ball is up. A man who is level sees the receiver's eyes and turns to find it; one who is behind never does, and
    /// plays the receiver's hands instead.
    /// </summary>
    private bool Look(ContactActor actor, ref Runner man, PracticeMotion motion, PlayerSnapshot pose, PlayerSnapshot? mark, Vec2 gap)
    {
        if (mark is null || _current.Passing!.Diagnostics.Target != mark.PlayerId || FlightTicks < 9 || motion.Speed < 2.5f || man.Looked)
        {
            return man.Looked && man.Playing == Accent.Look;
        }

        Vec2 his = GoingInPlay(mark);
        float ahead = his.Length() > 1f ? Vec2.Dot(gap, Vec2.Normalize(his)) : 0f;
        if (ahead < 0.95f)
        {
            Vec2 ball = new((_current.Passing.Ball.PositionMeters.X - _line) * _attack, _current.Passing.Ball.PositionMeters.Y * _attack);
            if (motion.ForwardShare < 0.5f || GoingInPlay(pose).X < 1.5f)
            {
                // Facing it already.
                return false;
            }

            man.Looked = man.Located = true;
            Begin(actor, ref man, Accent.Look, ToHisLeft(pose, ball - InPlay(pose)) > 0f ? "DBLocateBallLeft" : "DBLocateBallRight", false, 0f, 0.1f);
            return true;
        }

        if (gap.Length() < 2.3f && ReceptionOf(actor.PlayerId) is null && ReceptionOf(mark.PlayerId) is { Since: < 0f } catching &&
            catching.Until <= ClipMarkers.Seconds("DBPlayThroughHands", "Contact", 0.3f))
        {
            man.Looked = true;
            Begin(actor, ref man, Accent.Look, Sided("DBPlayThroughHands", ToHisLeft(pose, gap) > 0f), false,
                MathF.Max(0f, ClipMarkers.Seconds("DBPlayThroughHands", "Contact", 0.3f) - catching.Until), 0.08f);
            return true;
        }

        return false;
    }

    /// <summary>A held shape, in step with the legs under it.</summary>
    private static void Keep(ContactActor actor, ref Runner man, Accent accent, string clip, LayerMask mask)
    {
        actor.PlayLayer(clip, mask, 0f, 0.16f, 0.18f, stride: true);
        (man.Playing, man.Age, man.Held) = (accent, 0f, clip);
    }

    private static void Drop(ContactActor actor, ref Runner man)
    {
        if (man.Playing == Accent.Match)
        {
            (man.Playing, man.Held) = (Accent.None, null);
            actor.StopLayer(0.16f);
        }
    }

    // ---- Eyes ----

    /// <summary>
    /// Who a receiver or a coverage man is watching. A receiver runs his route with his eyes up the field and looks for
    /// the ball when he has made his break; a man in coverage watches the receiver's middle until he has a reason to look
    /// for the ball; a man in a zone reads the quarterback.
    /// </summary>
    private (Vector3 Point, float Weight)? Gaze(ContactActor actor, int index)
    {
        if (!_playMode || _repEnded || _attack == 0f || _current.Tick.Value <= 0 || !WithThePasser || PoseFor(_current, actor.PlayerId) is not { } pose ||
            _current.Intelligence?.Players is not { } rows || index >= rows.Count)
        {
            return null;
        }

        if (_protectors.TryGetValue(actor.PlayerId, out Protector? back) && back is { Seen: true, Released: false, Threat: { } coming } && ActorFor(coming) is { } rusher)
        {
            return (rusher.BodyPosition + Vector3.Up * (rusher.Height * 0.7f), 0.8f);
        }

        if (PressOf(actor.PlayerId) is { Phase: not (PressPhase.Done or PressPhase.Recover) } press &&
            ActorFor(press.Defender == actor.PlayerId ? press.Receiver : press.Defender) is { } facing)
        {
            return (facing.BodyPosition + Vector3.Up * (facing.Height * 0.58f), 0.8f);
        }

        ref Runner man = ref _runners[index];
        if (index < 11)
        {
            return rows[index].Kind == AssignmentKind.PassRoute && FlightTicks < 6 &&
                man.Breaks < (man.Route?.Length ?? 1)
                ? (actor.BodyPosition + actor.Root.GlobalBasis.Z * 7f + Vector3.Up * (actor.Height * 0.86f), 0.6f) : null;
        }

        return rows[index].Kind == AssignmentKind.ManCover && !man.Located && FlightTicks < 24 && MarkOf(index, pose) is { } mark && ActorFor(mark.PlayerId) is { } his
            ? (his.BodyPosition + Vector3.Up * (his.Height * 0.55f), 0.75f) : null;
    }
}

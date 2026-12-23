// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// The ball in the air and everybody who can get to it. While it flies each of them is timed to where it will really be:
/// eyes first, then the hands, late. The committed events then say who has it, who dropped it and who got a hand in.
/// </summary>
internal sealed partial class ContactView
{
    private const float ContestReachMeters = 1.25f;
    private const float HandsLeadSeconds = 0.20f;

    private readonly List<Reception> _receptions = [];
    private float _presentAlpha;
    private PlayerId? _passer;

    private sealed class Reception(ContactActor actor, bool defends)
    {
        public ContactActor Actor => actor;
        public bool Defends => defends;
        public CatchPlan Plan;
        /// <summary>From his feet to the ball in his hands, in world axes; it travels with him.</summary>
        public Vector3 Offset;
        public Vector3 Shift;
        public Vector3 Travel;
        /// <summary>Seconds until the simulation rules on it, and how much longer it then takes to be in his hands.</summary>
        public float Until;
        public float Late;
        public bool Started;
        /// <summary>Seconds since the ball arrived, or negative while it is on its way.</summary>
        public float Since = -1f;
        public bool Holds;
        public bool Released;
        /// <summary>The man he is going up against for it, on the same clock, and what was written for the two of them.</summary>
        public Reception? Rival;
        public ContestPlan? Contest;
    }

    private void ResetCatch()
    {
        foreach (Reception reception in _receptions)
        {
            reception.Actor.Hands?.SetCatch(null, default, 0f, 0f);
        }

        _receptions.Clear();
        _ball.Reception = null;
        _passer = null;
    }

    private Reception? ReceptionOf(PlayerId player)
    {
        foreach (Reception reception in _receptions)
        {
            if (reception.Actor.PlayerId == player && !reception.Released)
            {
                return reception;
            }
        }

        return null;
    }

    /// <summary>Runs once per committed tick in play mode, after the events of the tick have been read.</summary>
    private void UpdateCatch(IReadOnlyList<SimulationEvent> events)
    {
        if (!_playMode || _current.Passing is not { } passing)
        {
            return;
        }

        float dt = LineTick;
        for (int i = _receptions.Count - 1; i >= 0; i--)
        {
            Reception known = _receptions[i];
            known.Until -= dt;
            if (known.Holds)
            {
                known.Since = known.Since >= 0f ? known.Since + dt : known.Until + known.Late <= 0f ? 0f : known.Since;
            }

            if (known is { Since: < 0f, Started: true, Holds: false } && known.Until + known.Late < -0.05f)
            {
                // Gone past him: out of bounds, or a hair too far. The hands do not stay where it was.
                known.Since = 0f;
            }

            if (known.Since > 0.7f || known.Released || known.Actor.InTackle)
            {
                known.Actor.Hands?.SetCatch(null, default, 0f, 0f);
                _receptions.RemoveAt(i);
            }
        }

        // The events come first: on the tick a ball is caught it is no longer in the air.
        for (int i = 0; i < events.Count; i++)
        {
            switch (events[i].Kind)
            {
                case SimulationEventKind.PassReleased or SimulationEventKind.PitchStarted:
                    _passer = events[i].PlayerId;
                    break;
                case SimulationEventKind.CatchCompleted or SimulationEventKind.Interception:
                case SimulationEventKind.HandoffCompleted when Pitching:
                    Secure(events[i].PlayerId);
                    break;
                case SimulationEventKind.CatchFailed:
                    Lose(events[i].PlayerId);
                    break;
                case SimulationEventKind.PassDefended:
                    Deflect(events[i].PlayerId);
                    break;
            }
        }

        if (Kick is { } kick)
        {
            AnticipateKick(kick);
        }
        else if (passing.Ball.Phase == BallPhase.InFlight && !_repEnded)
        {
            Anticipate(passing);
        }
        else
        {
            foreach (Reception late in _receptions)
            {
                late.Released |= late.Since < 0f && !late.Holds;
            }
        }

        if (_repEnded)
        {
            // Nobody gets up from a lay-out before the after-play gives him his turn.
            foreach (ContactActor actor in _actors.Values)
            {
                actor.StayDownFromDive();
            }
        }
    }

    private void Anticipate(PassingSnapshot passing)
    {
        PlayerId? target = passing.Diagnostics.Target;
        float targetReach = float.MaxValue;
        for (int pass = 0; pass < 2; pass++)
        {
            // The man it is meant for first: the others need to know how near he is.
            for (int i = 0; i < _rosterActors.Length; i++)
            {
                if (_rosterActors[i] is not { } actor || (actor.PlayerId == target) != (pass == 0) || actor.OnGround || actor.InTackle ||
                    _contacts[i].Status is not (ContactStatus.Open or ContactStatus.Engaged) ||
                    !MayPlayTheBall(actor.PlayerId, pass == 0) || PoseFor(_current, actor.PlayerId) is not { } pose ||
                    CatchSelection.Arrival(passing.Ball, pose, actor.Height) is not { } arrival)
                {
                    continue;
                }

                float distance = TackleSelection.Flat(arrival.Ball - arrival.Feet).Length();
                float? stretch = null;
                if (pass == 0 && distance > CatchSelection.RunningReach &&
                    CatchSelection.LayOut(passing.Ball, pose, 0.92f) is { } layout)
                {
                    (arrival, stretch) = layout;
                }

                targetReach = pass == 0 ? distance : targetReach;
                AssignmentKind? job = AssignmentOf(actor.PlayerId);
                bool defends = _current.Players.Count > 0 && target is { } meant && PoseFor(_current, meant)?.TeamId != pose.TeamId;
                Reception? reception = ReceptionOf(actor.PlayerId);
                // One on its way to somebody else goes by, unless it is coming straight at him.
                bool ignores = pass == 1 && !defends &&
                    (arrival.Ball.Y > 2f || _current.Tick.Value - passing.PhaseStartedTick.Value < 15);
                if (ignores || reception is { Since: >= 0f } || _contacts[i].Status == ContactStatus.Engaged && reception is null ||
                    distance > (pass == 0 ? 2.6f : job == AssignmentKind.Rush ? 0.6f : defends ? ContestReachMeters : 0.5f) || arrival.Seconds > (pass == 0 ? 0.95f : 0.6f))
                {
                    if (reception is { Since: < 0f, Started: false })
                    {
                        Part(reception);
                        _receptions.Remove(reception);
                    }

                    continue;
                }

                if (pass == 1 && reception is { Rival: not null })
                {
                    // His half of it runs on the receiver's clock.
                    continue;
                }

                if (reception is null)
                {
                    reception = new Reception(actor, defends);
                    _receptions.Add(reception);
                }

                Track(reception, arrival, pose, targetReach, stretch);
            }
        }
    }

    /// <summary>The passer is done with it, and a blocker is not allowed it: the simulation would not give it to them either.</summary>
    private bool MayPlayTheBall(PlayerId player, bool target) => target || player != _passer &&
        AssignmentOf(player) is not (AssignmentKind.PassProtect or AssignmentKind.RunBlock);

    private void Track(Reception reception, in BallArrival arrival, PlayerSnapshot pose, float targetReach, float? stretch)
    {
        ContactActor actor = reception.Actor;
        float scale = actor.Height / 1.914f;
        Basis heading = new(Vector3.Up, Heading(pose));
        Vector3 local = heading.Inverse() * (arrival.Ball - arrival.Feet) / scale;
        Vector3 incoming = heading.Inverse() * (arrival.Velocity - arrival.Run) / scale;
        float opponent = NearestOpponentMeters(pose);
        float reach = new Vector2(local.X, local.Z).Length();
        // A swat meets it where it is ruled on; hands take it a moment later, where they can hold it.
        (float late, Vector3 spot) = Kick is not null ? (0f, local)
            : Pitching && !reception.Defends ? ExchangeMotion.PitchHands(local, incoming)
            : reception.Started ? Continue(reception, local, incoming)
            : reach > CatchSelection.RunningReach ? (0f, local)
            : CatchSelection.Hands(local, incoming, opponent < 1.25f && local.Y > 1.95f);
        if (!reception.Started)
        {
            float half = (float)FieldDimensions.Reference.SidelineYMeters;
            float left = heading.X.Z;
            var facts = new CatchFacts(spot, incoming, arrival.Run.Length(),
                MathF.Abs(left) < 0.35f ? 99f : half - MathF.Abs(arrival.Feet.Z), left * arrival.Feet.Z > 0f, opponent, stretch,
                TackleSelection.Roll(TackleSelection.Seed(_current, actor.PlayerId, actor.PlayerId), 17));
            reception.Plan = Kick is not null ? PlanKick(facts)
                : !reception.Defends ? Pitching ? ExchangeMotion.TakePitch(facts) : CatchSelection.Receive(facts)
                : AssignmentOf(actor.PlayerId) == AssignmentKind.Rush ? CatchSelection.HandsUp
                : CatchSelection.Defend(facts, reach * scale < targetReach);
            if (reception.Defends && reception.Plan.OneHand)
            {
                (late, spot) = (0f, local);
            }

            if (Kick is null && !Pitching && !reception.Defends)
            {
                Contend(reception, facts, arrival, heading, scale);
            }
        }

        reception.Until = arrival.Seconds;
        reception.Late = late;
        reception.Travel = (arrival.Velocity - arrival.Run).LengthSquared() > 0.01f ? (arrival.Velocity - arrival.Run).Normalized() : -heading.Z;
        Place(reception, spot, incoming, heading, scale);
        if (!reception.Started && arrival.Seconds + late <= reception.Plan.Contact)
        {
            reception.Started = true;
            StartReach(reception, reception.Plan.Contact - arrival.Seconds - late, 0.12f);
        }

        if (reception.Rival is { Released: false } rival)
        {
            Shadow(rival, reception, arrival);
        }

        static (float, Vector3) Continue(Reception reception, Vector3 local, Vector3 incoming) => (reception.Late,
            local + incoming * reception.Late + Vector3.Down * (4.9f * reception.Late * reception.Late));
    }

    /// <summary>Finds the man who will be there with him and gives the two of them one plan, while there is still time to start it.</summary>
    private void Contend(Reception reception, in CatchFacts facts, in BallArrival arrival, Basis heading, float scale)
    {
        Part(reception);
        PlayerSnapshot? nearest = null;
        Vector3 offset = Vector3.Zero, closing = Vector3.Zero;
        float hit = float.MaxValue;
        TeamId own = PoseFor(_current, reception.Actor.PlayerId)!.TeamId;
        IReadOnlyList<EngagementSnapshot> blocks = _current.Contact?.Engagements ?? [];
        // A man with a blocker on him has his hands full, unless it is the receiver himself who has hold of him.
        bool Free(PlayerId id) => ContactStatusFor(id) == ContactStatus.Open || ContactStatusFor(id) == ContactStatus.Engaged &&
            blocks.All(block => block.Defender != id || block.Blocker == reception.Actor.PlayerId);
        foreach (PlayerSnapshot other in _current.Players)
        {
            if (other.TeamId == own || !Free(other.PlayerId) ||
                ActorFor(other.PlayerId) is not { InTackle: false, OnGround: false } || !MayPlayTheBall(other.PlayerId, target: false))
            {
                continue;
            }

            Vector3 run = PracticeField.Point(other.VelocityMetersPerSecond), relative = heading.Inverse() * (run - arrival.Run) / scale;
            Vector3 there = heading.Inverse() * (PracticeField.Point(other.PositionMeters) + run * arrival.Seconds - arrival.Feet) / scale;
            float apart = new Vector2(there.X, there.Z).Length();
            float speed = apart > 0.05f ? -(relative.X * there.X + relative.Z * there.Z) / apart : 0f;
            hit = speed > 2.5f ? MathF.Min(hit, MathF.Max(0f, apart - 0.8f) / speed) : hit;
            if (nearest is null || apart < new Vector2(offset.X, offset.Z).Length())
            {
                (nearest, offset, closing) = (other, there, relative);
            }
        }

        if (nearest is null || !reception.Actor.HasClip("ContestSideReceiver"))
        {
            return;
        }

        float turn = Mathf.Wrap(Heading(nearest) - heading.GetEuler().Y, -Mathf.Pi, Mathf.Pi);
        if (CatchContest.Choose(facts, reception.Plan, offset, turn, closing) is { } plan)
        {
            Reception? rival = ReceptionOf(nearest.PlayerId);
            if (rival is { Started: true })
            {
                return;
            }

            if (rival is null)
            {
                rival = new Reception(ActorFor(nearest.PlayerId)!, defends: true);
                _receptions.Add(rival);
            }

            (reception.Plan, reception.Contest, reception.Rival) = (plan.Receiver, plan, rival);
            (rival.Plan, rival.Contest, rival.Rival) = (plan.Defender, plan, reception);
        }
        else if (hit < 0.34f && reception.Plan is { FullBody: false, OneHand: false } && facts.Ball is { Y: > 1f and < 1.65f, Z: > 0.1f } && MathF.Abs(facts.Ball.X) < 0.4f)
        {
            reception.Plan = CatchContest.Brace(offset.X < 0f);
        }
    }

    private static void Part(Reception reception)
    {
        if (reception.Rival is { } rival)
        {
            (rival.Rival, rival.Contest) = (null, null);
        }

        (reception.Rival, reception.Contest) = (null, null);
    }

    /// <summary>The defender's half: the same ball at the same moment, from where he will be.</summary>
    private void Shadow(Reception rival, Reception receiver, in BallArrival arrival)
    {
        if (PoseFor(_current, rival.Actor.PlayerId) is not { } pose || rival.Since >= 0f)
        {
            return;
        }

        float scale = rival.Actor.Height / 1.914f;
        Basis heading = new(Vector3.Up, Heading(pose));
        Vector3 run = PracticeField.Point(pose.VelocityMetersPerSecond), ball = arrival.Feet + receiver.Offset;
        Vector3 spot = heading.Inverse() * (ball - PracticeField.Point(pose.PositionMeters) - run * arrival.Seconds) / scale;
        (rival.Until, rival.Late, rival.Travel) = (receiver.Until, receiver.Late, receiver.Travel);
        Place(rival, spot, heading.Inverse() * (arrival.Velocity - run) / scale, heading, scale);
        rival.Shift = rival.Shift.LimitLength(0.34f * scale);
        if (!rival.Started && rival.Until + rival.Late <= rival.Plan.Contact)
        {
            rival.Started = true;
            StartReach(rival, rival.Plan.Contact - rival.Until - rival.Late, 0.12f);
        }
    }

    private static float Heading(PlayerSnapshot pose)
    {
        Vector3 forward = PracticeField.Point(new System.Numerics.Vector3(MathF.Cos((float)pose.HeadingRadians),
            MathF.Sin((float)pose.HeadingRadians), 0f)) - PracticeField.Point(System.Numerics.Vector3.Zero);
        return Mathf.Atan2(forward.X, forward.Z);
    }

    /// <summary>
    /// How far he moves his body for the ball. One that comes over his shoulder would hit him in the back of the head on its
    /// straight line, so he leans out of its way; one out of comfortable reach pulls him after it.
    /// </summary>
    private static void Place(Reception reception, Vector3 spot, Vector3 incoming, Basis heading, float scale)
    {
        Vector3 shift = Vector3.Zero;
        if (reception.Plan.FullBody)
        {
            shift = TackleSelection.Flat(spot - reception.Plan.Hands);
        }
        else if (!reception.Plan.OneHand || !reception.Defends)
        {
            if (incoming.Z > 1f)
            {
                float side = reception.Plan.Clip.EndsWith("Left", StringComparison.Ordinal) ? 1f : -1f;
                shift.X = -side * Mathf.Clamp(0.21f - side * spot.X, 0f, 0.24f);
            }
            else if (spot.Z is > -0.1f and < 0.36f)
            {
                shift.Z = MathF.Max(spot.Z - 0.36f, -0.22f);
            }

            float reach = new Vector2(spot.X - shift.X, spot.Z - shift.Z).Length();
            if (reach > 0.62f)
            {
                shift += TackleSelection.Flat(spot - shift).Normalized() * MathF.Min(reach - 0.62f, 0.32f);
            }
        }

        reception.Shift = heading * shift * scale;
        reception.Offset = heading * spot * scale;
    }

    private static void StartReach(Reception reception, float seek, float blend)
    {
        CatchPlan plan = reception.Plan;
        if (plan.FullBody)
        {
            reception.Actor.PlayBodyClip(plan.Clip, seek, blend);
        }
        else
        {
            reception.Actor.PlayLayer(plan.Clip, LayerMask.Upper, seek, blend, 0.2f);
        }
    }

    /// <summary>He has it. The ball is drawn the rest of the way into his hands from where it was last seen.</summary>
    private void Secure(PlayerId player)
    {
        if (ActorFor(player) is not { } actor || PoseFor(_current, player) is not { } pose || actor.InTackle)
        {
            return;
        }

        Reception? contender = ReceptionOf(player);
        if (contender is { Defends: true, Started: true, Contest: { } stolen })
        {
            // His hand was there first; from here the clip is of a man who has it.
            contender.Plan = CatchContest.Pick(stolen);
            contender.Since = -1f;
            StartReach(contender, contender.Plan.Contact, 0.07f);
        }

        if (contender is not { Since: < 0f, Started: true } reception || reception is { Plan: { Right: false, Left: false } } or
            { Defends: true, Plan.OneHand: true })
        {
            // A ball nobody could see coming, or a swat that stuck: straight to the hands.
            reception = Improvise(actor, pose);
        }

        reception.Holds = true;
        float flight = Mathf.Clamp(reception.Until + reception.Late, 0f, 0.18f);
        (reception.Until, reception.Late) = (flight, 0f);
        bool bobbled = !reception.Plan.FullBody && reception.Plan.Clip is "CatchChest" or "CatchAcross" or "CatchAcrossLeft" &&
            NearestOpponentMeters(pose) < 1.3f && TackleSelection.Roll(TackleSelection.Seed(_current, player, player), 23) < 0.4f;
        if (reception.Contest is { Kind: not (ContestKind.Sideline or ContestKind.BackShoulder) } && actor.Hands is { } covering)
        {
            // Into the arm away from the other man.
            covering.LeftTuck = reception.Plan.Clip.EndsWith("Left", StringComparison.Ordinal);
        }

        if (Pitching && actor.Hands is { } arms)
        {
            // Into the arm away from the men chasing it.
            arms.LeftTuck = ExchangeMotion.LeadsLeft(reception.Plan.Clip);
            bobbled = NearestOpponentMeters(pose) < 2.5f && TackleSelection.Roll(TackleSelection.Seed(_current, player, player), 29) < 0.25f;
        }

        if (bobbled)
        {
            string clip = !Pitching ? "CatchBobble" : ExchangeMotion.LeadsLeft(reception.Plan.Clip) ? "RBPitchBobbleLeft" : "RBPitchBobble";
            actor.PlayLayer(clip, LayerMask.Upper, ClipMarkers.Seconds(Pitching ? clip : null, "Catch"), 0.05f + flight, 0.2f);
        }

        _ball.Reception = new BallReception(reception.Plan.FullBody, reception.Plan.OneHand, reception.Plan.Left,
            flight, bobbled ? 0.62f : reception.Plan.Dive ? 1.2f : 0.36f);
        reception.Since = flight <= 0f ? 0f : -1f;
        foreach (Reception other in _receptions)
        {
            if (other != reception && other is { Started: true, Contest: { } lost, Plan.FullBody: false })
            {
                other.Actor.PlayLayer(other.Defends ? CatchContest.Beaten(lost) : CatchContest.Lost(lost), LayerMask.Upper, 0f, 0.09f, 0.22f);
            }
            else if (other != reception && other is { Started: true, Defends: true, Plan: { FullBody: false, OneHand: true } })
            {
                // Beaten to it: the arm goes through empty air and takes him with it.
                other.Actor.PlayLayer(other.Plan.Left ? "BreakupFailedLeft" : "BreakupFailed", LayerMask.Upper, 0f, 0.08f, 0.2f);
            }

            other.Released |= other != reception;
        }
    }

    private Reception Improvise(ContactActor actor, PlayerSnapshot pose)
    {
        if (ReceptionOf(actor.PlayerId) is { } stale)
        {
            _receptions.Remove(stale);
        }

        var reception = new Reception(actor, defends: false);
        float scale = actor.Height / 1.914f;
        Basis heading = new(Vector3.Up, Heading(pose));
        Vector3 ball = _previous.Passing is { } before ? PracticeField.Point(before.Ball.PositionMeters)
            : actor.Root.GlobalPosition + Vector3.Up * 1.3f;
        Vector3 travel = _previous.Passing is { } air ? PracticeField.Point(air.Ball.VelocityMetersPerSecond) : -heading.Z;
        Vector3 run = PracticeField.Point(pose.VelocityMetersPerSecond);
        Vector3 local = (heading.Inverse() * (ball - PracticeField.Point(pose.PositionMeters)) / scale).LimitLength(2.6f);
        Vector3 incoming = heading.Inverse() * (travel - run) / scale;
        (reception.Late, Vector3 spot) = Kick is not null ? (0f, local) : Pitching ? ExchangeMotion.PitchHands(local, incoming) : CatchSelection.Hands(local, incoming, contested: false);
        var facts = new CatchFacts(spot with
        {
            X = Mathf.Clamp(spot.X, -0.8f, 0.8f),
            Z = Mathf.Clamp(spot.Z, -0.5f, 0.55f)
        }, incoming, run.Length(), 99f, false, 99f, null, 0.5f);
        reception.Plan = Kick is not null ? PlanKick(facts) : Pitching ? ExchangeMotion.TakePitch(facts) : CatchSelection.Receive(facts);
        reception.Travel = (travel - run).LengthSquared() > 0.01f ? (travel - run).Normalized() : -heading.Z;
        reception.Started = true;
        Place(reception, spot, incoming, heading, scale);
        StartReach(reception, MathF.Max(0f, reception.Plan.Contact - reception.Late), 0.07f);
        _receptions.Add(reception);
        return reception;
    }

    private void Lose(PlayerId player)
    {
        if (ActorFor(player) is not { InTackle: false, OnGround: false } actor || PoseFor(_current, player) is not { } pose)
        {
            return;
        }

        Reception? reception = ReceptionOf(player);
        float height = (_previous.Passing?.Ball.PositionMeters.Z ?? 1.3f) / (actor.Height / 1.914f);
        if (reception is { Defends: true } || reception?.Plan.FullBody == true)
        {
            // In the air already: he comes down without it.
            reception.Released = true;
            return;
        }

        // His hands are where he was taking it, wherever the ball was ruled on.
        height = reception is { Started: true } ? reception.Offset.Y / (actor.Height / 1.914f) : height;
        bool hit = NearestOpponentMeters(pose) < 0.95f;
        if (reception is { Started: true, Contest: { } contest })
        {
            // Somebody else's hand was in it.
            actor.PlayLayer(CatchContest.Lost(contest), LayerMask.Upper, 0f, 0.06f, 0.24f);
            reception.Released = true;
            return;
        }

        string dropped = Kick is not null ? "ReturnCatchMuff" : !Pitching ? CatchSelection.Drop(height, hit)
            : reception?.Plan.Clip is { } reached && ExchangeMotion.LeadsLeft(reached) ? "RBPitchDropLeft" : "RBPitchDrop";
        actor.PlayLayer(dropped, LayerMask.Upper, ClipMarkers.Seconds(dropped, "Catch"), 0.06f, 0.24f);
        if (reception is not null)
        {
            reception.Released = true;
        }
    }

    /// <summary>A hand in the way: his own swat runs on, and the man it was meant for closes on nothing.</summary>
    private void Deflect(PlayerId defender)
    {
        if (ActorFor(defender) is { InTackle: false, OnGround: false } actor && PoseFor(_current, defender) is { } pose)
        {
            Reception? own = ReceptionOf(defender);
            Vector3 ball = _previous.Passing is { } before
                ? new Basis(Vector3.Up, Heading(pose)).Inverse() * (PracticeField.Point(before.Ball.PositionMeters) - PracticeField.Point(pose.PositionMeters))
                : Vector3.Zero;
            if (CatchSelection.LaysOutToDeflect(ball, pose.VelocityMetersPerSecond.Length()))
            {
                // Only once he has touched it: a man on the ground cannot also be the one still chasing the catch.
                actor.PlayBodyClip(ball.X > 0f ? "BreakupDiveLeft" : "BreakupDive", 14f / 60f, 0.14f);
                own?.Released = true;
            }
            else if (own is not { Started: true })
            {
                CatchPlan swat = CatchSelection.Defend(new CatchFacts(ball, -ball, 0f, 99f, false, 99f, null, 1f), first: false);
                (own ??= new Reception(actor, defends: true)).Plan = swat;
                own.Started = true;
                own.Since = 0f;
                if (!_receptions.Contains(own))
                {
                    _receptions.Add(own);
                }

                StartReach(own, swat.Contact - 0.07f, 0.07f);
            }
        }

        foreach (Reception reception in _receptions)
        {
            if (reception.Actor.PlayerId != defender && !reception.Defends && reception is { Started: true, Since: < 0f, Plan.FullBody: false })
            {
                reception.Actor.PlayLayer(reception.Contest is { } contest ? CatchContest.Lost(contest) : "CatchDislodged", LayerMask.Upper, 0f, 0.06f, 0.24f);
            }

            // The tipped ball is a new one; whoever has not spent his reach yet starts over.
            if (reception is { Since: < 0f, Holds: false })
            {
                reception.Since = reception.Started ? 0f : reception.Since;
                reception.Released |= !reception.Started;
            }
        }
    }

    private float NearestOpponentMeters(PlayerSnapshot self)
    {
        float best = float.MaxValue;
        for (int i = 0; i < _current.Players.Count; i++)
        {
            PlayerSnapshot other = _current.Players[i];
            if (other.TeamId != self.TeamId)
            {
                best = MathF.Min(best, System.Numerics.Vector3.DistanceSquared(other.PositionMeters, self.PositionMeters));
            }
        }

        return MathF.Sqrt(best);
    }

    /// <summary>Lab readout, in his own frame (left, up, ahead): ball, catch point, palms, and how far on the catch is.</summary>
    internal string TraceCatch(PlayerId player)
    {
        if (ActorFor(player) is not { } actor)
        {
            return "-";
        }

        Reception? reception = _receptions.Find(r => r.Actor == actor);
        string At(Vector3 world) => (actor.Root.GlobalBasis.Orthonormalized().Inverse() * (world - actor.Root.GlobalPosition)).ToString("F2");
        return FormattableString.Invariant($"ball={At(_ball.Root.GlobalPosition)} spot={(reception is null ? "-" : At(actor.Root.GlobalPosition + reception.Offset))} until={reception?.Until:F3} late={reception?.Late:F3} since={reception?.Since:F2} shift={reception?.Shift.ToString("F2")} {reception?.Plan.Clip} {(reception?.Released == true ? "released" : "")} layer={actor.LayerClip}");
    }

    /// <summary>The point the ball is flying to moves with the man who is catching it; the ball is drawn before he is posed.</summary>
    private void PlaceCatchPoint()
    {
        foreach (Reception reception in _receptions)
        {
            if (reception.Holds)
            {
                _ball.CatchPoint = reception.Actor.Root.GlobalPosition + reception.Offset + (Kick is null ? Vector3.Zero : KickGive(reception));
            }
        }
    }

    /// <summary>The hand a defender keeps on the man while the other one goes for the ball.</summary>
    private static void Lean(Reception reception)
    {
        bool feels = reception is { Defends: true, Holds: false, Released: false, Contest.Kind: ContestKind.Rear or ContestKind.High, Rival.Actor.InTackle: false };
        if (!feels)
        {
            reception.Actor.Hands?.SetContact(null, ContactGrip.None);
            return;
        }

        float into = reception.Actor.LayerClip == reception.Plan.Clip ? reception.Actor.Layer!.Time : reception.Actor.ClipSeconds;
        float weight = Mathf.SmoothStep(0.10f, 0.22f, into) * (1f - Mathf.SmoothStep(0.55f, 0.75f, into));
        HandSpot spot = reception.Contest!.Value.Kind == ContestKind.Rear ? HandSpot.Ribs : HandSpot.Shoulder;
        reception.Actor.Hands?.SetBlockHands(weight > 0.01f ? reception.Rival!.Actor : null, spot, reception.Plan.Left ? 0f : weight, spot,
            reception.Plan.Left ? weight : 0f, reaching: true);
    }

    /// <summary>Each frame: the body where it has to be for the ball, and the palms closing on the ball itself.</summary>
    private bool PresentCatch(ContactActor actor)
    {
        if (ReceptionOf(actor.PlayerId) is not { Started: true } reception)
        {
            actor.Hands?.SetCatch(null, default, 0f, 0f);
            return false;
        }

        float until = reception.Since >= 0f ? 0f : reception.Until + reception.Late - _presentAlpha * LineTick;
        float home = 1f - Mathf.SmoothStep(0.15f, 0.5f, MathF.Max(0f, reception.Since));
        actor.SetVisualYawTarget(0f);
        actor.SetEngagementPose(0f, 0f, reception.Shift * (reception.Plan.Dive ? 1f : home));
        float weight = reception.Since >= 0f ? 0f : 1f - Mathf.SmoothStep(0.03f, HandsLeadSeconds, until);
        Vector3 spot = actor.Root.GlobalPosition + reception.Offset;
        actor.Hands?.SetCatch(spot, reception.Travel, reception.Plan.Left ? weight : 0f, reception.Plan.Right ? weight : 0f);
        Lean(reception);
        return true;
    }
}

/// <summary>How the ball goes from the air into the hands of the man who just caught it.</summary>
/// <param name="FlightSeconds">How much longer it is in the air, as drawn, after the simulation has given it to him.</param>
internal readonly record struct BallReception(bool FullBody, bool OneHand, bool LeftHand, float FlightSeconds, float SecureSeconds);

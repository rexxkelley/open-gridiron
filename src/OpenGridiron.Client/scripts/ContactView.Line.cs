// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Blocking and pass rush as <see cref="ContactView"/> presents them. The simulation says who is blocking whom, who is
/// winning, what the rusher is trying and when he gets free; this decides the posture, the hands and the feet that show
/// it. A committed block often lasts a few ticks and then starts again half a second later with the same two men still
/// chest to chest, so the fight on screen lasts for as long as they are actually together.
/// </summary>
internal sealed partial class ContactView
{
    // Two padded chests at arm's length; the committed spots are usually closer than that.
    private const float ArmsLengthMeters = 0.86f;
    private const float FightReachMeters = 1.22f;
    private const float FightMemorySeconds = 0.62f;
    private const float EscapeSpeed = 1.15f;
    private const float PostureSeconds = 0.30f;

    private readonly List<LinePair> _linePairs = [];
    private readonly LineMan[] _lineMen;
    private float LineTick => 1f / Math.Max(1, _tickRate);

    /// <summary>Two men in one block, for as long as they stay in reach of each other.</summary>
    private sealed class LinePair
    {
        public required PlayerId Blocker;
        public required PlayerId Defender;
        public required int Seed;
        public bool Engaged;
        public float Apart;
        public float Age;
        public EngagementLeverage Leverage;
        public RushTechnique Rush;
        public RushTechnique Tried;
        public float Side = 1f;
        public Vector3 Drift;
        public float NextExchange;
        public int Exchanges;
        public float ShedAge = float.PositiveInfinity;
        public bool Escaped;
        public Hand BlockerLeft = new(HandSpot.Chest);
        public Hand BlockerRight = new(HandSpot.Chest);
        public Hand DefenderLeft = new(HandSpot.Shoulder);
        public Hand DefenderRight = new(HandSpot.Chest);
        public (float At, string Clip, bool Blocker)? Answer;
    }

    /// <summary>A hand's target and how long it is off it.</summary>
    private struct Hand(HandSpot spot)
    {
        public HandSpot Spot = spot;
        public float OffSeconds;
        public readonly float Weight => OffSeconds > 0f ? 0f : 1f;
    }

    private struct LineMan
    {
        public string? Posture;
        public float PostureAge;
        public float Alone;
        public bool OffTheBall;
        public float Lean;
        public float Yaw;
        public Vector3 Offset;
    }

    private void ResetLine()
    {
        _floored.Clear();
        _endings.Clear();
        ResetCatch();
        ResetKick();
        ResetMovement();
        _linePairs.Clear();
        Array.Clear(_lineMen);
        foreach (ContactActor actor in _actors.Values)
        {
            actor.SetLinePose(null);
        }
    }

    /// <summary>The live fight this player is in, or null. A double-teamed man belongs to two; the first is returned.</summary>
    private LinePair? FightOf(PlayerId player)
    {
        foreach (LinePair pair in _linePairs)
        {
            if (!pair.Escaped && (pair.Blocker == player || pair.Defender == player))
            {
                return pair;
            }
        }

        return null;
    }

    private int BlockersOn(PlayerId defender)
    {
        int count = 0;
        foreach (LinePair pair in _linePairs)
        {
            count += pair.Defender == defender && !pair.Escaped ? 1 : 0;
        }

        return count;
    }

    /// <summary>Runs once per committed tick, before the contact states are applied.</summary>
    private void UpdateLine(IReadOnlyList<SimulationEvent> events)
    {
        if (_repEnded)
        {
            foreach (LinePair pair in _linePairs)
            {
                Release(pair);
            }

            // A block that was as good as won when the whistle went: nobody falls any more.
            _endings.FindAll(static ending => !ending.Over).ForEach(Conclude);
            _endings.Clear();
            _linePairs.Clear();
            foreach (ContactActor actor in _actors.Values)
            {
                actor.SetLinePose(null);
            }

            return;
        }

        float dt = LineTick;
        EndBlockFinishes();
        UpdateFloored();
        FollowPairs(events, dt);
        BeginBlockFinishes();
        foreach (LinePair pair in _linePairs)
        {
            if (!pair.Escaped)
            {
                Fight(pair, dt);
            }
        }

        for (int index = 0; index < _rosterActors.Length; index++)
        {
            if (_rosterActors[index] is { } actor)
            {
                PoseLineman(actor, index, dt);
            }
        }
    }

    private void FollowPairs(IReadOnlyList<SimulationEvent> events, float dt)
    {
        IReadOnlyList<EngagementSnapshot> committed = _current.Contact?.Engagements ?? [];
        foreach (LinePair pair in _linePairs)
        {
            pair.Engaged = false;
        }

        for (int i = 0; i < committed.Count; i++)
        {
            EngagementSnapshot now = committed[i];
            LinePair? pair = null;
            foreach (LinePair known in _linePairs)
            {
                if (known.Blocker == now.Blocker && known.Defender == now.Defender)
                {
                    pair = known;
                    break;
                }
            }

            if (pair is null || pair.Escaped)
            {
                if (pair is not null)
                {
                    _linePairs.Remove(pair);
                }

                pair = new LinePair
                {
                    Blocker = now.Blocker,
                    Defender = now.Defender,
                    Seed = HashCode.Combine(now.Blocker.Value * 31 + now.Defender.Value, now.StartedTick.Value)
                };
                pair.NextExchange = 0.34f + 0.3f * Chance(pair, 1);
                _linePairs.Add(pair);
                StrikePair(pair);
            }

            pair.Engaged = true;
            pair.Apart = 0f;
            pair.Leverage = now.Leverage;
            if (now.Rush != RushTechnique.None)
            {
                pair.Tried = now.Rush == pair.Rush ? pair.Tried : pair.Rush;
                pair.Rush = now.Rush;
                pair.Side = now.RushSide == 0f ? pair.Side : now.RushSide;
            }
        }

        for (int i = 0; i < events.Count; i++)
        {
            if (events[i].Kind == SimulationEventKind.BlockShed)
            {
                foreach (LinePair pair in _linePairs)
                {
                    if (pair.Defender == events[i].PlayerId && !pair.Engaged && !pair.Escaped && pair.Apart == 0f)
                    {
                        pair.ShedAge = 0f;
                        BeginShed(pair);
                    }
                }
            }
        }

        for (int i = _linePairs.Count - 1; i >= 0; i--)
        {
            LinePair pair = _linePairs[i];
            if (PoseFor(_current, pair.Blocker) is not { } blocker || PoseFor(_current, pair.Defender) is not { } defender)
            {
                _linePairs.RemoveAt(i);
                continue;
            }

            pair.Age += dt;
            pair.ShedAge += dt;
            Vector3 gap = TackleSelection.Flat(PracticeField.Point(defender.PositionMeters) - PracticeField.Point(blocker.PositionMeters));
            Vector3 blockerVelocity = TackleSelection.Flat(PracticeField.Point(blocker.VelocityMetersPerSecond));
            Vector3 defenderVelocity = TackleSelection.Flat(PracticeField.Point(defender.VelocityMetersPerSecond));
            pair.Drift = pair.Drift.Lerp((blockerVelocity + defenderVelocity) * 0.5f, 1f - Mathf.Exp(-7f * dt));
            if (pair.Engaged)
            {
                continue;
            }

            pair.Apart += dt;
            bool gone = gap.Length() > FightReachMeters || pair.Apart > FightMemorySeconds ||
                (defenderVelocity - blockerVelocity).Length() > EscapeSpeed ||
                ContactStatusFor(pair.Defender) is ContactStatus.Wrapping or ContactStatus.Downed or ContactStatus.Floored ||
                ContactStatusFor(pair.Blocker) is ContactStatus.Downed;
            if (!pair.Escaped && gone)
            {
                Escape(pair, gap, defenderVelocity - blockerVelocity);
            }

            if (pair.Escaped && pair.Apart > 1.2f)
            {
                _linePairs.RemoveAt(i);
            }
        }
    }

    /// <summary>Contact: a run blocker lifts through his man, a protector shoots his hands, and the rusher answers.</summary>
    private void StrikePair(LinePair pair)
    {
        if (ActorFor(pair.Blocker) is not { } blocker || ActorFor(pair.Defender) is not { } defender)
        {
            return;
        }

        float closing = 0f;
        if (PoseFor(_previous, pair.Blocker) is { } a && PoseFor(_previous, pair.Defender) is { } b)
        {
            Vector3 gap = TackleSelection.Flat(PracticeField.Point(b.PositionMeters) - PracticeField.Point(a.PositionMeters));
            closing = PracticeField.Point(a.VelocityMetersPerSecond - b.VelocityMetersPerSecond).Dot(gap.Normalized());
        }

        bool protect = Protecting(pair.Blocker);
        if (IsProtectingBack(pair.Blocker) && StrikeBack(pair, blocker, defender, closing))
        {
            Jolt();
            return;
        }

        if (protect)
        {
            // A rusher who arrives with speed stands him up; one who does not meets the punch.
            blocker.PlayLineAction(closing > 2.6f && pair.Rush != RushTechnique.Speed ? "BlockAbsorb" : "BlockPunch", 0.08f,
                interrupt: true, seekSeconds: 0.06f);
        }
        else if (closing > 1.2f || ContactAnimationPlan.IsLineStance(blocker.PlayingClip))
        {
            blocker.PlayLineAction("BlockFireOut", 0.07f, interrupt: true, seekSeconds: 0.12f);
        }

        defender.PlayLineAction("RushPunch", 0.08f, interrupt: true, seekSeconds: 0.05f);
        Jolt();

        void Jolt()
        {
            if (closing > 3f)
            {
                // Both men give at the hips for an instant.
                Vector3 push = PracticeField.Point(PoseFor(_current, pair.Defender)!.PositionMeters -
                    PoseFor(_current, pair.Blocker)!.PositionMeters);
                defender.ApplyContactImpulse(push, MathF.Min(closing * 0.35f, 2.4f));
                blocker.ApplyContactImpulse(-push, MathF.Min(closing * 0.35f, 2.4f));
            }
        }
    }

    private static string Sided(string clip, bool left) => left ? clip + "Left" : clip;

    private static float Chance(LinePair pair, int salt)
    {
        uint x = (uint)(pair.Seed * 0x9E3779B1 + salt * 0x85EBCA77);
        x = (x ^ (x >> 15)) * 0x2C1B3C6D;
        return ((x ^ (x >> 13)) & 0xFFFF) / 65536f;
    }

    private bool Protecting(PlayerId blocker) =>
        AssignmentOf(blocker) is AssignmentKind.PassProtect or AssignmentKind.CheckRelease;

    private AssignmentKind? AssignmentOf(PlayerId player)
    {
        if (_current.Intelligence?.Players is { } rows)
        {
            int index = RosterIndex(player);
            if (index >= 0 && index < rows.Count && rows[index].Player == player)
            {
                return rows[index].Kind;
            }
        }

        return null;
    }

    /// <summary>The hands never rest: a strike, a swipe, a hand that is lost and put back somewhere better.</summary>
    private void Fight(LinePair pair, float dt)
    {
        pair.BlockerLeft.OffSeconds -= dt;
        pair.BlockerRight.OffSeconds -= dt;
        pair.DefenderLeft.OffSeconds -= dt;
        pair.DefenderRight.OffSeconds -= dt;
        ContactActor? blocker = ActorFor(pair.Blocker);
        ContactActor? defender = ActorFor(pair.Defender);
        if (blocker is null || defender is null || EndingOf(blocker) is not null || EndingOf(defender) is not null)
        {
            return;
        }

        if (pair.Answer is { } answer)
        {
            if ((answer.At - dt) is var left && left <= 0f)
            {
                (answer.Blocker ? blocker : defender).PlayLineAction(answer.Clip);
                pair.Answer = null;
            }
            else
            {
                pair.Answer = answer with { At = left };
            }
        }

        pair.NextExchange -= dt;
        if (pair.NextExchange > 0f || pair.ShedAge < 0.5f)
        {
            return;
        }

        int turn = ++pair.Exchanges * 7;
        float roll = Chance(pair, turn);
        // Defender working to his right is fighting the blocker's left hand.
        bool right = pair.Side > 0f;
        ref Hand target = ref right ? ref pair.BlockerLeft : ref pair.BlockerRight;
        ref Hand other = ref right ? ref pair.BlockerRight : ref pair.BlockerLeft;
        pair.NextExchange = Mathf.Lerp(0.42f, 0.95f, Chance(pair, turn + 1));
        if (IsProtectingBack(pair.Blocker) && FightBack(pair, blocker, defender, Chance(pair, turn + 6)))
        {
            pair.NextExchange += 0.25f;
            return;
        }

        if (pair.Rush == RushTechnique.None || pair.Leverage == EngagementLeverage.BlockerAdvantage && roll < 0.42f)
        {
            // The blocker's turn: a fresh punch, or a hand worked back inside.
            bool leftHand = Chance(pair, turn + 2) < 0.5f;
            ref Hand moved = ref leftHand ? ref pair.BlockerLeft : ref pair.BlockerRight;
            if (roll < 0.16f && Protecting(pair.Blocker) && blocker.PlayLineAction("BlockPunch"))
            {
                pair.BlockerLeft.OffSeconds = pair.BlockerRight.OffSeconds = 0.13f;
                pair.Answer = (0.12f, "RushSwipe" + (leftHand ? "Left" : ""), false);
            }
            else if (blocker.PlayLineAction(Sided(roll < 0.3f ? "BlockPunchSide" : "BlockHandReplace", leftHand)))
            {
                moved.OffSeconds = 0.17f;
                moved.Spot = moved.Spot == HandSpot.Chest ? HandSpot.Ribs : HandSpot.Chest;
            }

            return;
        }

        if (pair.Leverage == EngagementLeverage.BlockerAdvantage && roll > 0.86f &&
            defender.PlayLineAction(Sided("ShedFailed", !right)))
        {
            // He goes for it and gets stood up.
            pair.DefenderLeft.OffSeconds = pair.DefenderRight.OffSeconds = 0.3f;
            pair.Answer = (0.16f, "BlockPunch", true);
            return;
        }

        string attack = pair.Rush switch
        {
            RushTechnique.Bull => "RushPunch",
            RushTechnique.Speed => roll < 0.6f ? Sided("RushChop", !right) : Sided("RushSwipe", !right),
            _ => roll < 0.4f ? "RushClear" : roll < 0.7f ? Sided("RushSwipe", !right) : Sided("RushChop", !right)
        };
        if (!defender.PlayLineAction(attack))
        {
            return;
        }

        // The hand that does the work comes off him, and the one it hits is knocked loose and has to find a new spot.
        (right ? ref pair.DefenderRight : ref pair.DefenderLeft).OffSeconds = 0.24f;
        if (attack == "RushClear")
        {
            pair.DefenderLeft.OffSeconds = pair.DefenderRight.OffSeconds = 0.22f;
            other.OffSeconds = 0.26f;
        }

        if (attack != "RushPunch")
        {
            target.OffSeconds = 0.28f + 0.14f * Chance(pair, turn + 3);
            target.Spot = (HandSpot)(int)(Chance(pair, turn + 4) * 3.99f);
            pair.Answer = (0.13f, Sided(roll < 0.5f ? "BlockDeflect" : "BlockHandReplace", right), true);
        }
        else if (Protecting(pair.Blocker))
        {
            pair.Answer = (0.09f, "BlockAbsorb", true);
        }

        ref Hand defenders = ref right ? ref pair.DefenderRight : ref pair.DefenderLeft;
        defenders.Spot = (HandSpot)(int)(Chance(pair, turn + 5) * 3.99f);
    }

    /// <summary>
    /// The committed shed. He starts the move that beat the block now; whether the blocker is left behind shows when the
    /// two actually part.
    /// </summary>
    private void BeginShed(LinePair pair)
    {
        if (ActorFor(pair.Defender) is not { } defender)
        {
            return;
        }

        if (!defender.HasClip("ShedPush"))
        {
            // The plain capsules have no moves to make; one lurches past and the other after him.
            Vector3 past = ActorFor(pair.Blocker) is { } beaten
                ? TackleSelection.Flat(defender.Root.GlobalPosition - beaten.Root.GlobalPosition).Normalized() : Vector3.Zero;
            defender.PlayBlockShed(past);
            ActorFor(pair.Blocker)?.PlayBeatenBlock(past);
            return;
        }

        bool right = pair.Side > 0f;
        float roll = Chance(pair, 91 + pair.Exchanges);
        float speed = PracticeField.Point(PoseFor(_current, pair.Defender)?.VelocityMetersPerSecond ?? default).Length();
        bool split = BlockersOn(pair.Defender) > 1;
        // A move that follows a different one is a counter: it uses what the first one made the blocker do.
        string move = split ? "RushSplit" : (pair.Tried, pair.Rush) switch
        {
            (RushTechnique.Speed, RushTechnique.Rip) => speed < 2.6f && roll < 0.6f ? "RushSpin" : "RushClub",
            (RushTechnique.Bull, RushTechnique.Rip) => roll < 0.5f ? "RushRip" : roll < 0.8f ? "RushClub" : "ShedPull",
            (RushTechnique.Bull, RushTechnique.Speed) => roll < 0.6f ? "RushSwim" : "ShedPull",
            (_, RushTechnique.Bull) => roll < 0.55f ? "ShedPush" : "ShedPull",
            (_, RushTechnique.Speed) => roll < 0.5f ? "RushSwim" : "RushRip",
            (_, RushTechnique.Rip) => roll < 0.45f ? "RushRip" : roll < 0.75f ? "RushClub" : "RushSpin",
            _ => roll < 0.4f ? "ShedPush" : roll < 0.7f ? "ShedPull" : "RushSwim"
        };
        if (IsProtectingBack(pair.Blocker) && !split && move != "RushSpin" && Chance(pair, 92 + pair.Exchanges) < 0.5f &&
            ActorFor(pair.Blocker) is { } back && back.HasClip("RBBlockPushPast"))
        {
            // He cannot hold him, so he helps him by. Drawn for a rusher who goes past the back's right.
            Duet(back, Sided("RBBlockPushPast", right), defender, Sided("BlitzPushedPast", right));
            pair.DefenderLeft.OffSeconds = pair.DefenderRight.OffSeconds = 0.55f;
            return;
        }

        if (move == "RushSpin" && speed > 2.6f)
        {
            move = "RushRip";
        }

        if (!defender.PlayLineAction(Sided(move, !right), 0.08f, 1.12f, interrupt: true))
        {
            return;
        }

        if (move == "RushSpin")
        {
            defender.PlaySpin(right ? 1f : -1f, 0.52f);
        }

        pair.DefenderLeft.OffSeconds = pair.DefenderRight.OffSeconds = 0.55f;
        ref Hand near = ref right ? ref pair.BlockerLeft : ref pair.BlockerRight;
        near.OffSeconds = 0.4f;
        if (split)
        {
            // Both of them are turned out of the way by the man coming between.
            foreach (LinePair other in _linePairs)
            {
                if (other.Defender == pair.Defender && ActorFor(other.Blocker) is { } parted)
                {
                    bool partedLeft = (parted.Root.GlobalPosition - defender.Root.GlobalPosition).Dot(
                        Vector3.Up.Cross(parted.Root.GlobalBasis.Z)) > 0f;
                    parted.PlayLineAction(Sided("BlockClubbed", !partedLeft), 0.06f, interrupt: true);
                }
            }
        }
        else if (move == "RushClub" && ActorFor(pair.Blocker) is { } blocker)
        {
            // A blocker facing him is swept toward the hand the rusher is leaving behind.
            blocker.PlayLineAction(Sided("BlockClubbed", !right), 0.05f, interrupt: true);
        }
    }

    private void Escape(LinePair pair, Vector3 gap, Vector3 parting)
    {
        pair.Escaped = true;
        if (ActorFor(pair.Blocker) is not { } blocker)
        {
            return;
        }

        if (float.IsPositiveInfinity(pair.ShedAge) || pair.ShedAge > 1f)
        {
            // Nobody won it. Two men who barely touched at speed still turned each other.
            if (pair.Age < 0.35f && parting.Length() > 1.8f && !Protecting(pair.Blocker))
            {
                bool hitLeft = gap.Dot(Vector3.Up.Cross(blocker.Root.GlobalBasis.Z)) > 0f;
                blocker.PlayLineAction(Sided("BlockGlance", !hitLeft), 0.07f, interrupt: true, seekSeconds: 0.1f);
            }

            return;
        }

        // Which way he went, seen by the blocker.
        Vector3 facing = blocker.Root.GlobalBasis.Z;
        float left = (gap + parting * 0.25f).Dot(Vector3.Up.Cross(facing));
        bool ahead = gap.Dot(facing) > 0.45f && MathF.Abs(left) < 0.35f;
        string reaction = pair.Rush == RushTechnique.Bull && Protecting(pair.Blocker) ? "BlockDrivenBack"
            : ahead ? "BlockOverextend"
            : !Protecting(pair.Blocker) && gap.Length() > 0.9f ? Sided("OpenFieldMiss", left > 0f)
            : Sided("BlockBeaten", left > 0f);
        if (IsProtectingBack(pair.Blocker) && blocker.HasClip("RBBlockMiss"))
        {
            if (_protectors.TryGetValue(pair.Blocker, out Protector? man))
            {
                man.Beaten = true;
            }

            if (blocker.PlayingClip?.StartsWith("RBBlockPushPast", StringComparison.Ordinal) == true)
            {
                return;
            }

            reaction = ahead || gap.Length() > 0.85f ? Sided("RBBlockMiss", left > 0f) : reaction;
        }

        blocker.PlayLineAction(reaction, 0.09f, interrupt: true);
    }

    private void Release(LinePair pair)
    {
        ActorFor(pair.Blocker)?.Hands?.SetContact(null, ContactGrip.None);
        ActorFor(pair.Defender)?.Hands?.SetContact(null, ContactGrip.None);
    }

    /// <summary>Posture and feet for one man: fighting, set to protect, breaking down in space, or none of these.</summary>
    private void PoseLineman(ContactActor actor, int index, float dt)
    {
        ref LineMan man = ref _lineMen[index];
        PlayerId id = actor.PlayerId;
        man.PostureAge += dt;
        man.Alone += dt;
        if (_current.Passing?.Ball.Owner == id || actor.InTackle || actor.OnGround || OperatesKick(actor) || PoseFor(_current, id) is not { } pose)
        {
            Stand(actor, ref man);
            return;
        }

        if (PoseEnding(actor, ref man))
        {
            return;
        }

        float speed = PracticeField.Point(pose.VelocityMetersPerSecond).Length();
        if (FightOf(id) is { } fight)
        {
            man.Alone = 0f;
            man.OffTheBall = true;
            PoseFighter(actor, ref man, fight, pose, speed);
            return;
        }

        man.Yaw = man.Lean = 0f;
        man.Offset = Vector3.Zero;
        AssignmentKind? job = AssignmentOf(id);
        bool snapped = _current.Tick.Value > 0;
        if (!snapped)
        {
            man.OffTheBall = false;
            Stand(actor, ref man);
            return;
        }

        if (!man.OffTheBall && _current.Tick.Value >= 3)
        {
            man.OffTheBall = true;
            GetOff(actor, pose, job, speed);
        }

        Vector3 forward = actor.Root.GlobalBasis.Z;
        Vector3 velocity = PracticeField.Point(pose.VelocityMetersPerSecond);
        bool passing = _current.Passing is { Ball.Phase: BallPhase.Possessed or BallPhase.Preparing or BallPhase.Snapping } live &&
            (live.Ball.Owner is not { } holder || _quarterbacks.Contains(holder));
        if (_runningBacks.Contains(id) && PoseBack(actor, ref man, pose, speed))
        {
            return;
        }

        if (job is AssignmentKind.PassProtect && passing && speed < 2.9f && velocity.Dot(forward) < 1.4f)
        {
            Hold(actor, ref man, ContactAnimationPlan.PassSet, FootworkStyle.PassSet, 1f);
            return;
        }

        // Down to a walk in front of an opponent he means to block or tackle: hips down, feet alive.
        if (job is AssignmentKind.RunBlock or AssignmentKind.PassProtect or AssignmentKind.CheckRelease && speed < 2.1f &&
            OpponentWithin(pose, 2.4f))
        {
            Hold(actor, ref man, ContactAnimationPlan.OpenFieldBreakdown, FootworkStyle.Mirror, 1f);
            return;
        }

        // A lineman between blocks keeps his pads down and his hands in front of him.
        if (_defensiveLine.Contains(id) && speed < 2.1f && OpponentWithin(pose, 1.5f))
        {
            Hold(actor, ref man, ContactAnimationPlan.RushFight, FootworkStyle.Fight, 1f);
            return;
        }

        Stand(actor, ref man);
    }

    private void PoseFighter(ContactActor actor, ref LineMan man, LinePair fight, PlayerSnapshot pose, float speed)
    {
        bool blocks = fight.Blocker == actor.PlayerId;
        if (ActorFor(blocks ? fight.Defender : fight.Blocker) is not { } opponent)
        {
            return;
        }

        Vector3 gap = TackleSelection.Flat(opponent.Root.GlobalPosition - actor.Root.GlobalPosition);
        float distance = MathF.Max(gap.Length(), 0.01f);
        Vector3 toward = distance > 0.05f ? gap / distance : actor.Root.GlobalBasis.Z;
        Vector3 across = Vector3.Up.Cross(toward);
        // Ground gained toward the opponent, and slide to this man's left.
        float gaining = fight.Drift.Dot(toward);
        float sliding = fight.Drift.Dot(across);
        bool winning = fight.Leverage == (blocks ? EngagementLeverage.BlockerAdvantage : EngagementLeverage.DefenderAdvantage);
        bool losing = fight.Leverage == (blocks ? EngagementLeverage.DefenderAdvantage : EngagementLeverage.BlockerAdvantage);
        int blockers = BlockersOn(fight.Defender);
        bool right = fight.Side > 0f;
        string posture;
        FootworkStyle feet;
        float lean, turn = 1f;
        if (blocks && (Protecting(fight.Blocker) || IsProtectingBack(fight.Blocker)))
        {
            bool pressed = fight.Rush == RushTechnique.Bull && fight.Age > 0.12f || gaining < -0.32f;
            (posture, feet, lean) = blockers > 1
                ? (DoubleSide(fight, actor), FootworkStyle.Fight, 0.05f)
                : _runningBacks.Contains(fight.Blocker) && actor.HasClip("RBBlockAnchor")
                    ? losing || gaining < -0.6f ? ("RBBlockLoseGround", FootworkStyle.Reel, -0.03f)
                    : winning && !pressed ? ("RBBlockDrive", FootworkStyle.Drive, 0.09f)
                    : ("RBBlockAnchor", FootworkStyle.Anchor, 0.07f)
                : pressed ? (ContactAnimationPlan.PassProtectAnchor, FootworkStyle.Anchor, 0.07f)
                : (ContactAnimationPlan.PassProtectFit, FootworkStyle.PassSet, losing ? -0.04f : 0.02f);
        }
        else if (blocks)
        {
            (posture, feet, lean) = blockers > 1 ? (DoubleSide(fight, actor), FootworkStyle.Drive, 0.12f)
                : MathF.Abs(sliding) > 0.34f ? (Sided(ContactAnimationPlan.BlockSeal, sliding > 0f), FootworkStyle.Fight, 0.06f)
                : losing ? (ContactAnimationPlan.BlockFit, FootworkStyle.Fight, 0.04f)
                : (ContactAnimationPlan.BlockDrive, FootworkStyle.Drive, 0.11f);
        }
        else if (blockers > 1)
        {
            (posture, feet, lean) = (ContactAnimationPlan.DoubleTeamHeld, FootworkStyle.Anchor, 0.08f);
        }
        else if (AssignmentOf(fight.Blocker) is AssignmentKind.RunBlock)
        {
            // Playing the run he holds his ground first: locked out on one arm, or square and heavy.
            bool longArm = Chance(fight, 3) < 0.4f && !losing;
            (posture, feet, lean) = longArm
                ? (Sided(ContactAnimationPlan.RushLongArm, right), FootworkStyle.Fight, 0.05f)
                : (ContactAnimationPlan.RushFight, gaining < -0.25f ? FootworkStyle.Anchor : FootworkStyle.Fight, 0.06f);
        }
        else
        {
            switch (fight.Rush)
            {
                case RushTechnique.Bull:
                    (posture, feet, lean) = Chance(fight, 5) < 0.3f
                        ? (Sided(ContactAnimationPlan.RushLongArm, right), FootworkStyle.Drive, 0.11f)
                        : (ContactAnimationPlan.BullRushDrive, FootworkStyle.Drive, 0.13f);
                    break;
                case RushTechnique.Speed:
                    (posture, feet, lean) = (Sided(ContactAnimationPlan.RushEdge, !right), FootworkStyle.Drive, 0.03f);
                    turn = 0.55f;
                    break;
                default:
                    (posture, feet, lean) = (ContactAnimationPlan.RushFight, FootworkStyle.Fight, 0.06f);
                    turn = 0.8f;
                    break;
            }
        }

        // A posture is held long enough to read; the committed state can flicker between ticks.
        if (man.Posture is not null && man.Posture != posture && man.PostureAge < PostureSeconds)
        {
            posture = man.Posture;
            feet = actor.LinePoseForCheck?.Feet ?? feet;
        }

        float effort = Mathf.Lerp(0.85f, 1.25f, Mathf.Clamp(speed / 0.9f, 0f, 1f)) * (winning ? 1.08f : losing ? 0.94f : 1f);
        Hold(actor, ref man, posture, feet, effort);
        float limit = blocks ? 1.7f : 1.45f;
        man.Yaw = VisualYawOffsetToward(actor, opponent.Root.GlobalPosition, limit) * turn;
        man.Lean = lean;
        // Whoever is losing the block gives most of the room.
        float room = MathF.Max(0f, ArmsLengthMeters * 0.5f * (actor.Height + opponent.Height) / 1.914f - distance);
        float share = winning ? 0.38f : losing ? 0.62f : 0.5f;
        man.Offset = -toward * (blocks || blockers < 2 ? room * share : room * 0.3f);
    }

    /// <summary>The shoulder a double-team blocker drives with depends on which side of the man he is on.</summary>
    private string DoubleSide(LinePair fight, ContactActor actor)
    {
        foreach (LinePair other in _linePairs)
        {
            if (other != fight && other.Defender == fight.Defender && !other.Escaped && ActorFor(other.Blocker) is { } partner)
            {
                float partnerLeft = (partner.Root.GlobalPosition - actor.Root.GlobalPosition).Dot(
                    Vector3.Up.Cross(actor.Root.GlobalBasis.Z));
                return Sided(ContactAnimationPlan.DoubleTeamDrive, partnerLeft < 0f);
            }
        }

        return ContactAnimationPlan.DoubleTeamDrive;
    }

    /// <summary>
    /// Stances follow what both teams can see before the snap: tackles stand up in front of a shotgun quarterback, ends
    /// set like sprinters, and tackles inside get down on all fours against a two-back run look.
    /// </summary>
    private string? StanceFor(ContactActor actor)
    {
        float depth = 0f;
        int backs = 0;
        foreach (PlayerSnapshot pose in _current.Players)
        {
            depth = _quarterbacks.Contains(pose.PlayerId) ? MathF.Max(depth, DepthBehindLine(pose)) : depth;
            backs += _runningBacks.Contains(pose.PlayerId) && DepthBehindLine(pose) > 2f ? 1 : 0;
        }

        return actor.RoleLabel switch
        {
            "C" when actor.HasClip("CenterStance") => "CenterStance",
            "T" when depth > 3f => Sided(ContactAnimationPlan.OffensiveLineStanceTall, LineSide(actor.PlayerId, _offensiveLine) < 0f),
            "DE" => Sided(ContactAnimationPlan.EdgeStance, LineSide(actor.PlayerId, _defensiveLine) < 0f),
            "DT" when depth < 3f && backs > 1 => ContactAnimationPlan.DefensiveLineStanceFour,
            _ => null
        };

        float DepthBehindLine(PlayerSnapshot pose)
        {
            float line = 0f;
            int count = 0;
            foreach (PlayerId blocker in _offensiveLine)
            {
                if (PoseFor(_current, blocker) is { } set)
                {
                    line += set.PositionMeters.X;
                    count++;
                }
            }

            return count == 0 ? 0f : MathF.Abs(line / count - pose.PositionMeters.X);
        }
    }

    /// <summary>The first step out of the stance says what the play is.</summary>
    private void GetOff(ContactActor actor, PlayerSnapshot pose, AssignmentKind? job, float speed)
    {
        Vector3 forward = actor.Root.GlobalBasis.Z;
        Vector3 velocity = PracticeField.Point(pose.VelocityMetersPerSecond);
        float left = velocity.Dot(Vector3.Up.Cross(forward));
        float ahead = velocity.Dot(forward);
        bool lineman = _offensiveLine.Contains(actor.PlayerId);
        if (job == AssignmentKind.PassProtect && lineman)
        {
            bool tackle = actor.RoleLabel == "T";
            actor.PlayLineAction(tackle ? Sided("PassSetKick", LineSide(actor.PlayerId, _offensiveLine) > 0f) : "PassSetQuick", 0.08f,
                0.92f + 0.16f * BodyPolishModifier.PhaseOffsetFor(actor.PlayerId.Value), interrupt: true);
        }
        else if (job == AssignmentKind.RunBlock && lineman && speed > 0.05f)
        {
            float angle = Mathf.Atan2(left, ahead);
            float rate = 0.92f + 0.16f * BodyPolishModifier.PhaseOffsetFor(actor.PlayerId.Value);
            if (MathF.Abs(angle) > 1.15f)
            {
                actor.PlayLayer(Sided("BlockPull", left > 0f), LayerMask.Upper, 0.02f, 0.08f, 0.2f, rate);
            }
            else
            {
                actor.PlayLineAction(MathF.Abs(angle) < 0.3f ? "BlockFireOut"
                    : Sided(MathF.Abs(angle) > 0.7f ? "BlockReach" : "BlockDown", left > 0f), 0.08f, rate, interrupt: true);
            }
        }
        else if (job == AssignmentKind.Rush || _defensiveLine.Contains(actor.PlayerId))
        {
            actor.PlayLayer("RushGetOff", LayerMask.Upper, 0f, 0.07f, 0.22f,
                0.9f + 0.25f * BodyPolishModifier.PhaseOffsetFor(actor.PlayerId.Value));
        }
    }

    /// <summary>+1 when the lineman plays on his own left of the ball.</summary>
    private float LineSide(PlayerId player, IReadOnlySet<PlayerId> line)
    {
        PlayerSnapshot? self = PoseFor(_current, player);
        float middle = 0f;
        int count = 0;
        foreach (PlayerId other in line)
        {
            if (PoseFor(_current, other) is { } pose)
            {
                middle += pose.PositionMeters.Y;
                count++;
            }
        }

        if (self is null || count == 0 || ActorFor(player) is not { } actor)
        {
            return 1f;
        }

        Vector3 out_ = PracticeField.Point(new System.Numerics.Vector3(0, self.PositionMeters.Y - middle / count, 0)) -
            PracticeField.Point(System.Numerics.Vector3.Zero);
        return out_.Dot(Vector3.Up.Cross(actor.Root.GlobalBasis.Z)) >= 0f ? 1f : -1f;
    }

    private bool OpponentWithin(PlayerSnapshot self, float meters)
    {
        for (int i = 0; i < _current.Players.Count; i++)
        {
            PlayerSnapshot other = _current.Players[i];
            if (other.TeamId != self.TeamId &&
                System.Numerics.Vector3.DistanceSquared(other.PositionMeters, self.PositionMeters) < meters * meters)
            {
                return true;
            }
        }

        return false;
    }

    private static void Hold(ContactActor actor, ref LineMan man, string posture, FootworkStyle feet, float speed)
    {
        if (man.Posture != posture)
        {
            man.Posture = posture;
            man.PostureAge = 0f;
        }

        actor.SetLinePose(new LinePose(posture, speed, feet));
    }

    private static void Stand(ContactActor actor, ref LineMan man)
    {
        man.Posture = null;
        man.Yaw = man.Lean = 0f;
        man.Offset = Vector3.Zero;
        actor.SetLinePose(null);
    }

    /// <summary>Each frame: bodies squared up an arm's length apart, and each hand where its owner wants it.</summary>
    private bool PresentLineman(ContactActor actor, int index)
    {
        if (!_repEnded && PresentEnding(actor, index))
        {
            return true;
        }

        if (FightOf(actor.PlayerId) is not { } fight || _repEnded)
        {
            return false;
        }

        ref LineMan man = ref _lineMen[index];
        actor.SetVisualYawTarget(0f);
        actor.SetEngagementPose(man.Yaw, man.Lean, man.Offset);
        bool blocks = fight.Blocker == actor.PlayerId;
        if (actor.Hands is { } hands && ActorFor(blocks ? fight.Defender : fight.Blocker) is { } opponent)
        {
            Hand left = blocks ? fight.BlockerLeft : fight.DefenderLeft;
            Hand right = blocks ? fight.BlockerRight : fight.DefenderRight;
            float hold = actor.Footwork?.Stepping == false || Snapping(actor) ? 0f : 1f;
            hands.SetBlockHands(opponent, left.Spot, left.Weight * hold, right.Spot, right.Weight * hold);
        }

        return true;
    }
}

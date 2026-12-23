// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// A ball on the ground. The simulation says who lost it, who goes for it and how, when his hands get there and what came
/// of it, and who comes out of a pile with it; this shows the man who lost it finding out, each way of going after it, the
/// miss that belongs to the reason he missed, and two or three men on one ball until it is somebody's.
/// </summary>
internal sealed partial class ContactView
{
    // A man this far from the ball at his reach has somebody under him already (ContactRuntime.LooseBall).
    private const float JoinsPileMeters = 1.05f;
    private const float HandsCloseSeconds = 0.13f;

    private readonly Dictionary<PlayerId, Scrambler> _scramblers = [];
    private readonly HashSet<PlayerId> _ownFall = [];
    private (ContactActor Man, string Clip, bool Body)? _lost;
    private ContactActor? _gathering;

    /// <summary>One man's go at the ball as it is being shown.</summary>
    private sealed class Scrambler(ContactActor actor)
    {
        public ContactActor Actor => actor;
        public RecoverySnapshot Go = null!;
        public string Clip = "";
        /// <summary>What he does on the ground once he has landed.</summary>
        public string? Holds;
        public bool Left;
        public long MissedTick = -1000;
        public bool Away;
    }

    private void ResetLooseBall()
    {
        _scramblers.Clear();
        _ownFall.Clear();
        _lost = null;
        _gathering = null;
    }

    /// <summary>He put himself on the ground: nobody knocked him there.</summary>
    private bool OwnFall(PlayerId player) => _ownFall.Contains(player);

    private void UpdateLooseBall(IReadOnlyList<SimulationEvent> events)
    {
        _ownFall.Clear();
        if (!_playMode)
        {
            return;
        }

        foreach (SimulationEvent fact in events)
        {
            if (fact.Kind == SimulationEventKind.FumbleForced && ActorFor(fact.PlayerId) is { } unlucky)
            {
                LoseBall(unlucky);
            }
        }

        if (_lost is { Man.InTackle: false } lost)
        {
            _lost = null;
            PlayLoss(lost.Man, lost.Clip, lost.Body);
        }

        if (_current.Contact?.LooseBall is not { Attempts: { Count: > 0 } attempts })
        {
            return;
        }

        for (int i = 0; i < attempts.Count; i++)
        {
            RecoverySnapshot go = attempts[i];
            if (ActorFor(go.Player) is not { } actor || PoseFor(_current, go.Player) is not { } pose || HasLater(attempts, i))
            {
                continue;
            }

            if (!_scramblers.TryGetValue(go.Player, out Scrambler? man))
            {
                _scramblers[go.Player] = man = new Scrambler(actor);
            }

            RecoverySnapshot? before = man.Go;
            bool fresh = before is null || before.StartedTick != go.StartedTick || before.Try != go.Try;
            man.Go = go;
            if (fresh)
            {
                Commit(man, pose);
            }

            if (go.Phase != (fresh ? RecoveryPhase.Going : before!.Phase))
            {
                Resolve(man, pose);
            }

            if (man.Go.Phase == RecoveryPhase.Secured && !man.Away && go.Technique == RecoveryTechnique.Scoop &&
                _current.Passing?.Ball.Owner == go.Player && Since(go.HandsTick) > 0.27f && actor.LayerClip == man.Clip)
            {
                // Up with it, and nobody in front of him.
                man.Away = true;
                if (NearestOpponentMeters(pose) > 3.2f)
                {
                    actor.PlayLayer(Sided("RecoverScoopAccelerate", actor.BallInLeftArm), LayerMask.Upper.WithoutArm(actor.BallInLeftArm), 0f, 0.14f, 0.24f);
                }
            }
        }

        Pile(attempts);
    }

    private static bool HasLater(IReadOnlyList<RecoverySnapshot> attempts, int index)
    {
        for (int i = index + 1; i < attempts.Count; i++)
        {
            if (attempts[i].Player == attempts[index].Player)
            {
                return true;
            }
        }

        return false;
    }

    private float Since(SimulationTick tick) => (_current.Tick.Value - tick.Value) * LineTick;

    // ---- Losing it ----

    /// <summary>The way it came out: read from who hit him, from where, and what it did to him.</summary>
    private void LoseBall(ContactActor man)
    {
        if (PoseFor(_previous, man.PlayerId) is not { } pose || _meeting is { } meeting && (meeting.Back == man || meeting.Passer == man))
        {
            return;
        }

        float balance = BalanceFor(man.PlayerId), speed = pose.VelocityMetersPerSecond.Length();
        FumbleReason why = _current.Contact?.Diagnostics?.LastFumbleReason ?? FumbleReason.None;
        PlayerSnapshot? hitter = NearestOpponent(pose, 2.2f) is { } near ? PoseFor(_previous, near) : null;
        float bearing = 0f;
        if (hitter is not null)
        {
            Vector3 at = PracticeField.Point(hitter.PositionMeters) - PracticeField.Point(pose.PositionMeters);
            bearing = TackleSelection.SignedAngle(man.Root.GlobalBasis.Z, at);
        }

        float roll = TackleSelection.Roll(_playSeed + (ulong)_current.Tick.Value, 71);
        bool passer = _quarterbacks.Contains(man.PlayerId) && (why == FumbleReason.HitWhilePreparing || speed < 3.5f);
        (string clip, bool body) = passer ? ("FumbleQuarterbackHit", false)
            : balance < 0.12f && roll < 0.4f ? ("FumbleReachRecovery", true)
            : balance < 0.45f && roll < 0.6f ? ("FumbleStumbleRelease", true)
            : MathF.Abs(bearing) > 1.75f ? (roll is < 0.4f or > 0.8f ? "FumbleRealization" : "FumbleStripRelease", false)
            : hitter is null || why == FumbleReason.CollisionStrip && roll < 0.35f ? ("FumbleDrop", false)
            : ("FumbleHitRelease", false);
        _lost = (man, clip == "FumbleDrop" ? clip : Sided(clip, man.BallInLeftArm), body);
    }

    private static void PlayLoss(ContactActor man, string clip, bool body)
    {
        if (man.OnGround)
        {
            return;
        }

        if (body)
        {
            man.PlayBodyClip(clip, 0f, 0.09f);
        }
        else
        {
            man.PlayLayer(clip, LayerMask.Upper, 0f, 0.07f, 0.24f);
        }
    }

    // ---- Going for it ----

    private void Commit(Scrambler man, PlayerSnapshot pose)
    {
        RecoverySnapshot go = man.Go;
        ContactActor actor = man.Actor;
        if (_lost?.Man == actor)
        {
            _lost = null;
        }

        if (actor.InTackle && _tackleFinish is { Live: true } live && live.Involves(actor))
        {
            ReleaseTackle();
        }

        (man.Clip, man.Left, man.Holds, man.Away) = ("", false, null, false);
        if (actor.OnGround || actor.InTackle)
        {
            return;
        }

        float speed = pose.VelocityMetersPerSecond.Length();
        float roll = TackleSelection.Roll(_playSeed + (ulong)go.StartedTick.Value * 31UL + (ulong)go.Player.Value, 72);
        var going = new Vector2(pose.VelocityMetersPerSecond.X, pose.VelocityMetersPerSecond.Y);
        float across = speed > 1f ? Mathf.Wrap(go.Bearing - going.Angle(), -MathF.PI, MathF.PI) : 0f;
        float turned = Mathf.Wrap(go.Bearing - (float)pose.HeadingRadians, -MathF.PI, MathF.PI);
        bool ballLeft = turned > 0f;
        // Up again straight off a miss, he goes from where he is.
        bool again = go.Try > 1 && _current.Tick.Value - man.MissedTick < 75;
        bool joins = go.Grounds && go.ReachMeters > JoinsPileMeters;
        (string clip, bool sided, bool left) = go.Technique switch
        {
            _ when joins => (speed > 3.2f ? "RecoveryDiveContestSecond" : "RecoveryPileArrival", true, ballLeft),
            RecoveryTechnique.Kneel or RecoveryTechnique.Fall when again => ("RecoverSecondAttempt", true, ballLeft),
            RecoveryTechnique.Kneel => ("RecoverKneel", true, roll < 0.5f),
            RecoveryTechnique.Fall when BalanceFor(go.Player) < 0.8f => ("RecoverCollapse", true, turned < 0f),
            RecoveryTechnique.Fall => Falls(pose, roll),
            RecoveryTechnique.Slide => ("RecoverSlide", true, turned < 0f),
            RecoveryTechnique.Dive when MathF.Abs(across) > 0.42f => ("RecoverDiveLateral", true, across < 0f),
            RecoveryTechnique.Dive => ("RecoverDiveForward", false, false),
            RecoveryTechnique.Reach => ("RecoverReach", true, ballLeft),
            _ => Scoops(go, pose, speed, roll, ballLeft)
        };
        man.Left = left;
        man.Clip = sided ? Sided(clip, left) : clip;
        float hands = ClipMarkers.Seconds(man.Clip, "Hands", 0.25f);
        float pace = hands / MathF.Max(LineTick, (go.HandsTick.Value - go.StartedTick.Value) * LineTick);
        float seek = Since(go.StartedTick) * pace;
        if (go.Technique == RecoveryTechnique.Scoop)
        {
            actor.PlayLayer(man.Clip, LayerMask.Upper, seek, 0.10f, 0.22f, pace);
        }
        else
        {
            actor.PlayBodyClip(man.Clip, seek, 0.10f, pace);
        }
    }

    private (string Clip, bool Sided, bool Left) Falls(PlayerSnapshot pose, float roll)
    {
        // With somebody at his shoulder he goes down on the other one, his back to the man.
        if (NearestOpponent(pose, 2.6f) is { } near && PoseFor(_current, near) is { } rival)
        {
            var at = new Vector2(rival.PositionMeters.X - pose.PositionMeters.X, rival.PositionMeters.Y - pose.PositionMeters.Y);
            float side = Mathf.Wrap(at.Angle() - (float)pose.HeadingRadians, -MathF.PI, MathF.PI);
            if (MathF.Abs(side) is > 0.5f and < 2.6f)
            {
                return (side > 0f ? "RecoverFallRight" : "RecoverFallLeft", false, side < 0f);
            }
        }

        return roll < 0.7f ? ("RecoverFallForward", false, false) : roll < 0.85f ? ("RecoverFallRight", false, false) : ("RecoverFallLeft", false, true);
    }

    private (string Clip, bool Sided, bool Left) Scoops(RecoverySnapshot go, PlayerSnapshot pose, float speed, float roll, bool ballLeft)
    {
        // The offense goes on the way it was going; a defender has to turn round.
        float upfield = RosterIndex(go.Player) < 11 ? _attack : -_attack;
        float turn = _attack == 0f ? 0f : Mathf.Wrap((upfield > 0f ? 0f : MathF.PI) - go.Bearing, -MathF.PI, MathF.PI);
        BallSnapshot? ball = _current.Passing?.Ball;
        return go.AimMeters.Z > 0.32f || ball is { } bouncing && MathF.Abs(bouncing.VelocityMetersPerSecond.Z) > 1.6f && bouncing.PositionMeters.Z > 0.35f
            ? ("RecoverScoopBounce", false, false)
            : MathF.Abs(turn) > 1.9f && speed < 6f ? ("RecoverScoopTurn", true, turn > 0f)
            : roll < 0.3f && speed < 6.5f ? ("RecoverScoopTwoHand", false, false)
            : speed > 5.2f ? ("RecoverScoopMoving", true, ballLeft)
            : (ballLeft ? "RecoverScoopLeft" : "RecoverScoopRight", false, ballLeft);
    }

    // ---- What came of it ----

    private void Resolve(Scrambler man, PlayerSnapshot pose)
    {
        RecoverySnapshot go = man.Go;
        ContactActor actor = man.Actor;
        switch (go.Phase)
        {
            case RecoveryPhase.Secured when !go.Grounds:
                if (man.Clip.EndsWith("Left", StringComparison.Ordinal) || ClipMarkers.Knows(man.Clip + "Left") || man.Clip.EndsWith("Right", StringComparison.Ordinal))
                {
                    actor.BallInLeftArm = man.Clip.EndsWith("Left", StringComparison.Ordinal);
                }

                break;
            case RecoveryPhase.Secured or RecoveryPhase.Contested when man.Clip.Length > 0 || actor.Lying:
                // On top of it: he is not getting up until this is settled.
                man.Holds = go.Phase == RecoveryPhase.Contested ? man.Holds : Curled(man);
                actor.GoDown(actor.Lying ? man.Holds ?? Curled(man) : man.Clip, 0f, 0.2f, man.Holds ?? Curled(man), rises: Sided("DiveRecovery", actor.BallInLeftArm));
                break;
            case RecoveryPhase.Missed:
                man.MissedTick = _current.Tick.Value;
                Miss(man, pose);
                break;
        }
    }

    /// <summary>Round the ball the way he fell on it.</summary>
    private static string Curled(Scrambler man)
    {
        bool onHisSide = man.Clip.StartsWith("RecoverSlide", StringComparison.Ordinal) || man.Clip.StartsWith("RecoverCollapse", StringComparison.Ordinal) ||
            man.Clip.StartsWith("RecoverDiveLateral", StringComparison.Ordinal) || man.Clip is "RecoverFallLeft" or "RecoverFallRight";
        // Falling to his right is the mirror of the base in everything that is not called by its side.
        bool mirrored = man.Clip == "RecoverFallRight" || man.Clip != "RecoverFallLeft" && man.Clip.EndsWith("Left", StringComparison.Ordinal);
        return Sided(onHisSide ? "TwoPlayerRecoveryReachFirst" : "RecoverySecureUnderContact", mirrored);
    }

    private void Miss(Scrambler man, PlayerSnapshot pose)
    {
        RecoverySnapshot go = man.Go;
        ContactActor actor = man.Actor;
        if (actor.Lying)
        {
            // Somebody else has it: everybody stops pulling.
            actor.GoDown(Sided("RecoveryPileSettle", man.Left), 0f, 0.16f, ContactAnimationPlan.Grounded, rises: Sided("RecoveryPileSeparation", man.Left));
            return;
        }

        if (actor.OnGround || actor.InTackle || man.Clip.Length == 0)
        {
            return;
        }

        _ownFall.Add(go.Player);
        float speed = pose.VelocityMetersPerSecond.Length();
        switch (go.Technique)
        {
            case RecoveryTechnique.Scoop:
                actor.PlayLayer(Sided(go.Miss == RecoveryMiss.Overrun || speed > 5.5f && go.Miss == RecoveryMiss.Late ? "RecoverOverrun" : "RecoverScoopMiss", man.Left),
                    LayerMask.Upper, 0f, 0.08f, 0.24f);
                break;
            case RecoveryTechnique.Reach when go.Miss == RecoveryMiss.Overrun && speed > 2f:
                actor.PlayLayer(Sided("RecoverOverrun", man.Left), LayerMask.Upper, 0f, 0.08f, 0.24f);
                break;
            case RecoveryTechnique.Reach:
                actor.PlayBodyClip(man.Left ? "RecoverReachMissLeft" : "RecoverReachMissRight", 0f, 0.09f);
                break;
            default:
                bool early = _current.Tick.Value < go.HandsTick.Value;
                string clip = go.Miss == RecoveryMiss.Contact ? "RecoverCollisionMiss"
                    : go.Technique is RecoveryTechnique.Dive || go.ReachMeters > JoinsPileMeters ? "RecoverDiveMiss"
                    : go.Miss == RecoveryMiss.Bobble ? "RecoverBobble" : "RecoverBounceAway";
                bool left = go.Miss == RecoveryMiss.Contact ? RivalOnTheLeft(pose) : man.Left;
                // Not down yet, he takes longer over it.
                actor.PlayBodyClip(Sided(clip, left), 0f, early ? 0.2f : 0.10f, early ? 0.85f : 1f);
                break;
        }
    }

    private bool RivalOnTheLeft(PlayerSnapshot pose) => NearestOpponent(pose, 2f) is { } near && PoseFor(_current, near) is { } rival &&
        Mathf.Wrap(new Vector2(rival.PositionMeters.X - pose.PositionMeters.X, rival.PositionMeters.Y - pose.PositionMeters.Y).Angle() -
            (float)pose.HeadingRadians, -MathF.PI, MathF.PI) > 0f;

    // ---- More than one man on it ----

    /// <summary>Everybody with a hand on it, in the order they got there, each in his part of the pile.</summary>
    private void Pile(IReadOnlyList<RecoverySnapshot> attempts)
    {
        Scrambler? first = null, second = null;
        int count = 0;
        foreach (RecoverySnapshot go in attempts)
        {
            count += go.Phase == RecoveryPhase.Contested ? 1 : 0;
        }

        int place = 0;
        foreach (RecoverySnapshot go in attempts)
        {
            if (go.Phase != RecoveryPhase.Contested || !_scramblers.TryGetValue(go.Player, out Scrambler? man) || man.Go != go || !man.Actor.Lying)
            {
                continue;
            }

            place++;
            (first, second) = place == 1 ? (man, second) : (first, second ?? man);
            string holds = count == 1 ? Curled(man)
                : count > 2 ? Sided(place == 1 ? "RecoveryThreePlayerPileFirst" : place == 2 ? "RecoveryThreePlayerPileSecond" : "RecoveryThreePlayerPileThird", man.Left)
                : "";
            if (count == 2)
            {
                RecoverySnapshot other = attempts.First(row => row.Phase == RecoveryPhase.Contested && row.Player != go.Player);
                float apart = Mathf.Wrap(other.Bearing - go.Bearing, -MathF.PI, MathF.PI);
                // Both halves are drawn for the second man coming from the first one's left.
                string family = MathF.Abs(apart) > 2.3f ? "TwoPlayerRecoveryOpposed" : MathF.Abs(apart) > 1.4f ? "TwoPlayerRecoverySide" : "TwoPlayerRecoveryReach";
                holds = Sided(family + (place == 1 ? "First" : "Second"), place == 1 ? apart > 0f : apart < 0f);
            }

            bool settled = man.Actor.PlayingClip is { } now && (ContactAnimationPlan.SituationLoops.Contains(now) ||
                man.Actor.ClipSeconds >= ClipMarkers.Seconds(now, "Tucked", 0.35f));
            if (man.Holds != holds && settled)
            {
                bool jolted = place == 1 && count == 2 && attempts.Any(row => row.Phase == RecoveryPhase.Contested && row.Player != go.Player &&
                    row.Technique == RecoveryTechnique.Dive && Since(row.HandsTick) < 0.25f);
                man.Holds = holds;
                man.Actor.GoDown(jolted ? Sided("RecoveryDiveContestFirst", man.Left) : holds, 0f, 0.2f, holds,
                    rises: Sided(place == 1 ? "DiveRecovery" : "RecoveryPileSeparation", man.Left));
            }
        }
    }

    // ---- Each frame ----

    /// <summary>The ball in the hands of the man who is picking it up or lying on it, before it is drawn.</summary>
    private void PresentGathering()
    {
        ContactActor? owner = _current.Passing?.Ball.Owner is { } id && _scramblers.ContainsKey(id) ? ActorFor(id) : null;
        if (_gathering is { Hands: { } before } && _gathering != owner)
        {
            before.Authored = null;
        }

        _gathering = owner;
        if (owner?.Hands is { } hands)
        {
            hands.Authored = ContactAnimationPlan.RecoversBall(owner.LayerClip) || ContactAnimationPlan.RecoversBall(owner.PlayingClip) ? owner.Holding : null;
        }
    }

    /// <summary>His palms close on the ball where it really is as they get to it, and stay on it while it is fought over.</summary>
    private bool PresentScramble(ContactActor actor)
    {
        if (!_scramblers.TryGetValue(actor.PlayerId, out Scrambler? man) || actor.InTackle || man.Clip.Length == 0)
        {
            return false;
        }

        RecoverySnapshot go = man.Go;
        float until = (go.HandsTick.Value - _current.Tick.Value - _presentAlpha + 1f) * LineTick;
        bool holds = go.Phase == RecoveryPhase.Contested;
        float weight = go.Phase == RecoveryPhase.Going ? 1f - Mathf.SmoothStep(0.02f, HandsCloseSeconds, until) : holds ? 0.6f : 0f;
        Vector3 ball = _ball.Root.GlobalPosition;
        if (weight > 0f && _current.Passing?.Ball.Owner is null &&
            TackleSelection.Flat(ball - actor.Root.GlobalPosition).Length() is var away && away > 0.2f && away < go.ReachMeters + 0.4f)
        {
            bool one = go.Technique == RecoveryTechnique.Reach;
            actor.Hands?.SetCatch(ball, (Vector3.Down * 0.6f + TackleSelection.Flat(ball - actor.Root.GlobalPosition).Normalized()).Normalized(),
                one && !man.Left ? 0f : weight, one && man.Left ? 0f : weight);
        }
        else
        {
            actor.Hands?.SetCatch(null, default, 0f, 0f);
        }

        if (go.Phase is RecoveryPhase.Missed || go is { Phase: RecoveryPhase.Secured, Grounds: false })
        {
            // Back to whatever he is doing with everybody else.
            return false;
        }

        actor.SetVisualYawTarget(0f);
        actor.Hands?.SetContact(null, ContactGrip.None);
        return true;
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Vec2 = System.Numerics.Vector2;

namespace OpenGridiron.Client;

/// <summary>
/// A back kept in to protect. The simulation says who is his, when he sees him, when he may go, and what a chip or a cut
/// came to; this shows him looking, stepping up, squaring to the man, and giving where a lineman would not. A draw starts
/// with the same steps, so that nobody can tell.
/// </summary>
internal sealed partial class ContactView
{
    private const float SquareUpMeters = 2.7f;

    private readonly Dictionary<PlayerId, Protector> _protectors = [];
    private readonly Dictionary<PlayerId, BackBlockOutcome> _shownBackBlocks = [];
    private ContactActor? _drawRunner;

    /// <summary>What one back has shown so far.</summary>
    private sealed class Protector
    {
        public PlayerId? Threat;
        public bool Seen;
        public bool Squared;
        public bool Released;
        public bool Chipped;
        /// <summary>Seconds until he looks somewhere else.</summary>
        public float Scan = 0.25f;
        public int Scans;
        public bool Fights;
        public bool Beaten;
        /// <summary>A fight has ended and he has not yet got himself back in shape for the next.</summary>
        public bool Shaken;
        public float Alone = 9f;
        /// <summary>Seconds since he last had somebody to watch.</summary>
        public float Lost;
    }

    private void ResetProtection()
    {
        _protectors.Clear();
        _shownBackBlocks.Clear();
        _drawRunner = null;
    }

    /// <summary>Kept in from the start, or picking somebody up once a fake is over.</summary>
    private bool IsProtectingBack(PlayerId player) => _runningBacks.Contains(player) &&
        (Protecting(player) || _offense?.Kind == PlayKind.Pass && AssignmentOf(player) == AssignmentKind.Carry);

    private BackReadSnapshot? ReadOf(PlayerId player)
    {
        if (_current.Intelligence?.BackReads is { } reads)
        {
            foreach (BackReadSnapshot read in reads)
            {
                if (read.Back == player)
                {
                    return read;
                }
            }
        }

        return null;
    }

    /// <summary>Once per committed tick, before the line decides who is on the ground.</summary>
    private void UpdateProtection()
    {
        if (!_playMode || _repEnded || _current.Tick.Value <= 0)
        {
            return;
        }

        FindTheLine();
        foreach (BackBlockSnapshot row in _current.Contact?.BackBlocks ?? [])
        {
            bool known = _shownBackBlocks.TryGetValue(row.Back, out BackBlockOutcome shown);
            if (!known || shown != row.Outcome)
            {
                _shownBackBlocks[row.Back] = row.Outcome;
                (row.Style == BlockStyle.Chip ? (Action<BackBlockSnapshot, bool>)ShowChip : ShowCut)(row, known);
            }
        }

        foreach (BackReadSnapshot read in _current.Intelligence?.BackReads ?? [])
        {
            if (ActorFor(read.Back) is { } actor && PoseFor(_current, read.Back) is { } pose && actor.HasClip("RBProtectReady"))
            {
                if (!_protectors.TryGetValue(read.Back, out Protector? man))
                {
                    _protectors[read.Back] = man = new Protector();
                }

                Protect(actor, man, read, pose);
            }
        }

        if (_drawRunner is { } runner && (runner.LayerClip is not { } take || !take.StartsWith("RBTake", StringComparison.Ordinal) ||
            runner.Layer!.Time > ClipMarkers.Seconds(take, "Tucked", 0.7f) + 0.05f))
        {
            _drawRunner = null;
            if (!runner.InTackle && !runner.OnGround && !Acting(runner) && _current.Passing?.Ball.Owner == runner.PlayerId)
            {
                runner.PlayLayer(Sided("RBDrawAccelerate", runner.BallInLeftArm), LayerMask.Upper.WithoutArm(runner.BallInLeftArm), 0f, 0.12f, 0.22f);
            }
        }
    }

    private void Protect(ContactActor actor, Protector man, BackReadSnapshot read, PlayerSnapshot pose)
    {
        man.Scan -= LineTick;
        man.Alone += LineTick;
        bool fights = FightOf(actor.PlayerId) is not null;
        if (fights != man.Fights)
        {
            (man.Fights, man.Alone, man.Shaken) = (fights, 0f, !fights);
        }

        if (fights || actor.InTackle || actor.OnGround || ContactStatusFor(actor.PlayerId) != ContactStatus.Open ||
            actor.PlayingClip?.StartsWith("RBCutBlock", StringComparison.Ordinal) == true || _current.Passing?.Ball.Owner == actor.PlayerId || ReceptionOf(actor.PlayerId) is not null)
        {
            return;
        }

        bool chipping = actor.LayerClip is { } layer && layer.StartsWith("RBChip", StringComparison.Ordinal) && actor.Layer!.Time < ClipMarkers.Seconds(layer, "Off", 0f);
        Vec2 going = GoingInPlay(pose);
        float across = ToHisLeft(pose, going);
        if (read.Released)
        {
            if (!man.Released && !chipping)
            {
                man.Released = true;
                string clip = !man.Chipped ? "RBCheckAndRelease" : MathF.Abs(going.Y) > MathF.Abs(going.X) ? "RBChipReleaseFlat" : "RBChipReleaseMiddle";
                actor.PlayLayer(Sided(clip, across > 0f), LayerMask.Upper, 0f, 0.12f, 0.24f);
            }

            return;
        }

        if (man.Shaken && man.Alone > 0.3f)
        {
            // Beaten, he looks for where the man went; when the rusher leaves because the ball has, he is only getting his feet back.
            actor.PlayLayer(Sided(man.Beaten && PocketLive() ? "RBBlockRecover" : "RBProtectRecover", across > 0f), LayerMask.Upper, 0f, 0.14f, 0.22f);
            (man.Shaken, man.Beaten) = (false, false);
        }

        if (chipping || !PocketLive())
        {
            return;
        }

        PlayerSnapshot? threat = read.Threat is { } his && _current.Tick.Value >= read.SeenTick.Value ? PoseFor(_current, his) : null;
        if (threat is null)
        {
            man.Lost += LineTick;
            if (man.Lost > 0.7f)
            {
                (man.Seen, man.Squared) = (false, false);
            }

            if (man.Scan <= 0f && actor.LayerClip is null && going.Length() < 2.2f)
            {
                // From the inside out, then back again.
                bool inside = man.Scans++ % 2 == 0;
                bool ballLeft = ToHisLeft(pose, new Vec2(0f, _ballY - InPlay(pose).Y)) > 0f;
                actor.PlayLayer(inside == ballLeft ? "RBProtectScanLeft" : "RBProtectScanRight", LayerMask.Upper, 0f, 0.14f, 0.2f);
                man.Scan = 1.25f;
            }

            return;
        }

        Vec2 gap = InPlay(threat) - InPlay(pose);
        float distance = gap.Length(), left = ToHisLeft(pose, gap);
        man.Lost = 0f;
        bool another = man.Seen && man.Threat != read.Threat;
        if (!man.Seen || another)
        {
            (man.Seen, man.Squared, man.Threat) = (true, distance < 1.6f, read.Threat);
            float own = InPlay(pose).Y - _ballY, from = InPlay(threat).Y - _ballY;
            actor.PlayLayer(another && distance < SquareUpMeters ? Sided("RBProtectAdjust", left > 0f)
                : own * from < 0f && MathF.Abs(from - own) > 1.4f ? Sided("RBProtectCrossFace", left > 0f)
                : Sided("RBProtectStepUp", left > 0f), LayerMask.Upper, 0f, 0.09f, 0.2f);
        }
        else if (!man.Squared && distance < SquareUpMeters)
        {
            man.Squared = true;
            // Set by the time the man arrives.
            Vec2 closing = GoingInPlay(threat) - going;
            float time = Mathf.Clamp((distance - 0.9f) / MathF.Max(0.5f, -Vec2.Dot(closing, gap / distance)), 0.12f, 0.6f);
            float set = ClipMarkers.Seconds("RBProtectSquareUp", "Set", 0.32f);
            actor.PlayLayer("RBProtectSquareUp", LayerMask.Upper, 0f, 0.08f, 0.18f, Mathf.Clamp(set / time, 0.7f, 1.7f));
        }
    }

    /// <summary>The ball is the quarterback's, or on its way to him.</summary>
    private bool PocketLive() => _current.Passing is { Ball.Phase: BallPhase.Possessed or BallPhase.Preparing or BallPhase.Snapping } live &&
        (live.Ball.Owner is not { } holder || _quarterbacks.Contains(holder));

    /// <summary>His hips and feet while nobody is on him: low, square and ready to go either way. A draw looks the same.</summary>
    private bool PoseBack(ContactActor actor, ref LineMan man, PlayerSnapshot pose, float speed)
    {
        bool draws = _meeting is { Over: false } meeting && meeting.Back == actor && meeting.Back.LayerClip != meeting.Taking && _offense?.Concept == PlayConcept.Draw;
        if (!draws && ReadOf(actor.PlayerId) is not { Released: false } || !PocketLive() || speed > 2.9f || !actor.HasClip("RBProtectReady"))
        {
            return false;
        }

        float across = ToHisLeft(pose, GoingInPlay(pose));
        if (MathF.Abs(across) > 0.7f)
        {
            Hold(actor, ref man, across > 0f ? "RBProtectShuffleLeft" : "RBProtectShuffleRight", FootworkStyle.Shuffle, 1f);
        }
        else
        {
            Hold(actor, ref man, "RBProtectReady", FootworkStyle.PassSet, 1f);
        }

        return true;
    }

    /// <summary>Before the exchange of a draw: the first step, and the look or the wait, of a man who is staying in.</summary>
    private void Disguise(Meeting meeting)
    {
        ContactActor back = meeting.Back;
        bool left = ExchangeMotion.LeadsLeft(meeting.Clips.Take);
        if (!meeting.Disguised)
        {
            meeting.Disguised = true;
            back.PlayLayer(Sided("RBDrawPassSet", left), LayerMask.Upper, 0f, 0.09f, 0.2f);
        }
        else if (!meeting.Waited && back.LayerClip is { } now && back.Layer!.Time > ClipMarkers.Seconds(now, "Step", 0.12f) + 0.10f)
        {
            meeting.Waited = true;
            bool looks = TackleSelection.Roll(_playSeed, 77) < 0.5f;
            back.PlayLayer(Sided(looks ? "RBDrawScan" : "RBDrawDelay", left), LayerMask.Upper, 0f, 0.14f, 0.2f);
        }
    }

    // ---- In the block ----

    /// <summary>He is a size smaller: it stops them both, and then he is the one who gives.</summary>
    private static bool StrikeBack(LinePair pair, ContactActor back, ContactActor rusher, float closing)
    {
        if (!back.HasClip("RBBlockStrike"))
        {
            return false;
        }

        bool folds = closing > 2.8f && pair.Rush != RushTechnique.Speed || rusher.MassKilograms - back.MassKilograms > 26f;
        bool left = Chance(pair, 8) < 0.5f;
        // The fake is over: he needs both arms.
        back.StopLayer(0.06f);
        Duet(back, folds ? Sided("RBBlockAbsorb", left) : "RBBlockStrike", rusher, folds ? Sided("BlitzAbsorbed", left) : "BlitzStruck");
        return true;
    }

    private static void Duet(ContactActor back, string his, ContactActor rusher, string other)
    {
        back.PlayLineAction(his, 0.07f, interrupt: true, seekSeconds: ClipMarkers.Seconds(his, "Contact"));
        rusher.PlayLineAction(other, 0.07f, interrupt: true, seekSeconds: ClipMarkers.Seconds(other, "Contact"));
    }

    /// <summary>His turn in the fight, when it is not what a lineman would do. False leaves it to the ordinary exchange.</summary>
    private static bool FightBack(LinePair pair, ContactActor back, ContactActor rusher, float roll)
    {
        if (!back.HasClip("RBBlockStrike"))
        {
            return false;
        }

        if (pair.Rush == RushTechnique.Speed && pair.Leverage != EngagementLeverage.DefenderAdvantage && roll < 0.65f || pair.Side != 0f && roll < 0.22f)
        {
            // A rusher working to his own right wants the back's left.
            string side = pair.Side > 0f ? "Left" : "Right";
            Duet(back, "RBBlockRedirect" + side, rusher, "BlitzRedirected" + side);
            return true;
        }

        if (pair.Leverage == EngagementLeverage.BlockerAdvantage && roll < 0.5f)
        {
            Duet(back, "RBBlockStrike", rusher, "BlitzStruck");
            return true;
        }

        return false;
    }

    // ---- The two that are over as soon as they land ----

    private void ShowChip(BackBlockSnapshot row, bool known)
    {
        if (ActorFor(row.Back) is not { InTackle: false, OnGround: false } back || ActorFor(row.Rusher) is not { } rusher || !back.HasClip("RBChipRight") ||
            PoseFor(_current, row.Back) is not { } pose || PoseFor(_current, row.Rusher) is not { } his)
        {
            return;
        }

        if (_protectors.TryGetValue(row.Back, out Protector? man))
        {
            man.Chipped = true;
        }

        bool left = ToHisLeft(pose, InPlay(his) - InPlay(pose)) > 0f;
        float pace = pose.VelocityMetersPerSecond.Length(), roll = TackleSelection.Roll(_playSeed + (ulong)row.ContactTick.Value, 83);
        string clip = row.Outcome == BackBlockOutcome.Missed ? Sided("RBChipMiss", left)
            : row.Outcome == BackBlockOutcome.Redirected && roll < 0.55f ? Sided("RBChipRedirect", left)
            : pace > 2f ? Sided("RBChipShoulder", left)
            : roll > 0.7f ? Sided("RBChipHand", left)
            : left ? "RBChipLeft" : "RBChipRight";
        float contact = ClipMarkers.Seconds(clip, row.Outcome == BackBlockOutcome.Missed ? "Swing" : "Contact", 0.12f);
        back.PlayLayer(clip, LayerMask.Upper, MathF.Max(0f, contact - 0.05f), 0.05f, 0.2f);
        if (row.Outcome != BackBlockOutcome.Missed && !rusher.InTackle && !rusher.OnGround)
        {
            // The base clip takes it on his right side.
            rusher.PlayLayer(Sided("RusherChipped", row.Side > 0), LayerMask.Upper, 1f / 60f, 0.05f, 0.2f);
            rusher.ApplyContactImpulse(rusher.Root.GlobalPosition - back.Root.GlobalPosition, 1.4f);
        }
    }

    private void ShowCut(BackBlockSnapshot row, bool known)
    {
        if (ActorFor(row.Back) is not { InTackle: false, OnGround: false } back || !back.HasClip("RBCutBlockFront") ||
            PoseFor(_current, row.Back) is not { } pose)
        {
            return;
        }

        if (row.Outcome == BackBlockOutcome.Coming)
        {
            // How far round he has to come to get at him decides whether he goes through him or across him.
            float turn = Mathf.Wrap(new Vector2(row.AimMeters.X - pose.PositionMeters.X, row.AimMeters.Y - pose.PositionMeters.Y).Angle() -
                (float)pose.HeadingRadians, -MathF.PI, MathF.PI);
            string clip = MathF.Abs(turn) < 0.3f ? "RBCutBlockFront" : turn > 0f ? "RBCutBlockAngleLeft" : "RBCutBlockAngleRight";
            back.PlayBodyClip(clip, 0f, 0.08f, ClipMarkers.Seconds(clip, "Contact", 0.23f) / MathF.Max(LineTick, (row.ContactTick.Value - row.StartedTick.Value) * LineTick));
            return;
        }

        _ownFall.Add(row.Back);
        ActorFor(row.Rusher)?.StopLayer(0.08f);
        if (row.Outcome is BackBlockOutcome.Missed)
        {
            back.PlayBodyClip(Sided("RBCutBlockMiss", row.Side < 0), 0f, 0.10f);
            return;
        }

        if (row.Outcome is BackBlockOutcome.Avoided or BackBlockOutcome.Hurdled)
        {
            back.PlayBodyClip(Sided("RBCutBlockAvoided", row.Side > 0), 0f, 0.12f);
        }

        if (ActorFor(row.Rusher) is not { InTackle: false, OnGround: false } rusher)
        {
            return;
        }

        string answer = Sided(row.Outcome switch
        {
            BackBlockOutcome.Avoided => "DefenderCutAvoid",
            BackBlockOutcome.Hurdled => "DefenderCutHurdle",
            BackBlockOutcome.Fell => "DefenderCutFall",
            _ => "DefenderCutStumble"
        }, row.Side > 0);
        bool sawIt = row.Outcome is BackBlockOutcome.Avoided or BackBlockOutcome.Hurdled;
        if (row.Outcome == BackBlockOutcome.Fell)
        {
            _ownFall.Add(row.Rusher);
        }

        rusher.PlayBodyClip(answer, MathF.Max(0f, ClipMarkers.Seconds(answer, "Contact", 0.02f) - (sawIt ? 0.04f : 0f)), sawIt ? 0.09f : 0.06f);
    }
}

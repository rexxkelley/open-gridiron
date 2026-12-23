// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// The men who snap it, hold it, kick it and jump at it. Their clips are laid out on the ticks and the ground the simulation
/// runs the operation on, so each is started at the point it has to have reached by now.
/// </summary>
internal sealed partial class ContactView
{
    /// <summary>A rusher who will be on the punter this soon after he gets going leaves no time for a full swing.</summary>
    private const float HurrySeconds = 1.35f;
    private const float AbortMeters = 1.9f;

    private KickingUnit _unit;

    private struct KickingUnit
    {
        public bool Snapped;
        public bool Released;
        public string? Kick;
        public bool Aborted;
        public KickContactModifier? Contact;
        public HashSet<PlayerId>? Jumped;
        public int Tick;
        public int Strike;
        public List<(ContactActor Man, string Clip, float Start)>? OnTheClock;
    }

    /// <summary>The kicker's foot against the ball at the strike, for checks.</summary>
    internal (float Authored, float Drawn) KickContactGapForCheck => _unit.Contact?.Gap ?? (float.NaN, float.NaN);

    internal float KickMomentForCheck => (_unit.Contact?.Moment ?? float.NaN) - ClipMarkers.Seconds(_unit.Kick, "Contact");

    internal Vector3 KickMissForCheck => _unit.Contact?.Missed ?? Vector3.Zero;

    internal string? KickClipForCheck => _unit.Kick;

    private void UpdateOperation(KickLiveSnapshot kick)
    {
        if (kick.Operation is not { } plan || ActorFor(plan.Kicker) is not { } kicker)
        {
            return;
        }

        int tick = _unit.Tick = kick.Phase == KickLivePhase.Dead ? _unit.Tick + 1 : kick.ElapsedTicks;
        _unit.Strike = plan.StrikeTick;
        bool punt = plan.DropTick > 0;
        if (!_unit.Snapped)
        {
            _unit.Snapped = true;
            if ((_unit.Contact = KickContactModifier.Attach(kicker.Root, plan.LeftFooted)) is { } foot)
            {
                foot.ClipSeconds = () => kicker.ClipSeconds;
            }

            if (kick.Phase == KickLivePhase.Setup)
            {
                Snap(plan, kicker, tick, punt, kick.Kind);
            }
        }

        BlockJumps(kick);
        if (_unit.Contact is { } contact)
        {
            contact.Age = tick - plan.StrikeTick;
            contact.Target = _unit.Kick is null || kick.Phase == KickLivePhase.Dead && plan.BlockedBy is not null ? null : Instep(kick, plan, punt);
        }

        if (kicker.InTackle || kicker.OnGround)
        {
            return;
        }

        if (kick.Phase != KickLivePhase.Setup)
        {
            FinishKick(kick, plan, kicker);
            return;
        }

        // What is started on this tick has moved a frame on by the time it is drawn.
        float remaining = (plan.StrikeTick - tick + 1) * LineTick;
        if (punt && !_unit.Aborted && tick < plan.DropTick && Closing(kicker) is { } rush && rush.Gap < AbortMeters &&
            tick + rush.Seconds / LineTick < plan.DropTick + 2)
        {
            // He is not going to get it off.
            _unit.Aborted = true;
            kicker.PlayBodyClip("PuntAborted", 0f, 0.08f);
            return;
        }

        if (_unit.Aborted && tick >= plan.DropTick)
        {
            // He was let off after all.
            (_unit.Aborted, _unit.Kick) = (false, null);
        }

        if (_unit.Kick is null && !_unit.Aborted)
        {
            string clip = ChooseKick(kick, plan, kicker);
            float into = ClipMarkers.Seconds(clip, "Contact") - remaining;
            if (into >= -0.001f)
            {
                _unit.Kick = clip;
                Operate(kicker, clip, into, into > 0.3f ? 0.08f : 0.16f);
            }
        }
    }

    private void Operate(ContactActor man, string clip, float at, float blend)
    {
        man.PlayBodyClip(clip, at, blend);
        _unit.OnTheClock ??= [];
        _unit.OnTheClock.RemoveAll(entry => entry.Man == man);
        _unit.OnTheClock.Add((man, clip, at - (_unit.Tick - 1) * LineTick));
    }

    /// <summary>
    /// Clips run on drawn time and the kick on its ticks, and a slow frame loses some of one or the other. Before the frame is
    /// drawn, whoever has drifted more than a tick is put back where the operation has got to, and on the strike whoever has drifted at all.
    /// </summary>
    public void KeepKickTime(float frameSeconds)
    {
        float slack = Math.Abs(_unit.Tick - _unit.Strike) <= 1 ? 0.25f : 1.2f;
        foreach ((ContactActor man, string clip, float start) in _unit.OnTheClock ?? [])
        {
            float due = start + _unit.Tick * LineTick - frameSeconds;
            if (man.PlayingClip == clip && MathF.Abs(due - man.ClipSeconds) > slack * LineTick)
            {
                man.SeekClip(clip, due);
            }
        }
    }

    /// <summary>He has a job to finish before anybody can block him, or he anybody.</summary>
    private static bool OperatesKick(ContactActor man) => man.PlayingClip is { } clip &&
        (clip.StartsWith("LongSnap", StringComparison.Ordinal) ? man.ClipSeconds < ClipMarkers.Seconds(clip, "Up")
            : clip == "KickBlockJump" && man.ClipSeconds < ClipMarkers.Seconds(clip, "Down"));

    /// <summary>What the operation's hands have hold of this tick: the punter's snap, the holder's end of the ball.</summary>
    private void UpdateKickHands(KickLiveSnapshot kick)
    {
        if (kick.Operation is not { } plan || _current.Passing is not { } passing)
        {
            return;
        }

        bool setup = kick.Phase == KickLivePhase.Setup;
        if (plan.DropTick > 0 && ActorFor(plan.Kicker) is { Hands: { } hands } punter)
        {
            hands.Authored = setup && passing.Ball.Owner == plan.Kicker ? punter.Holding : null;
        }

        if (plan.Holder is { } id && ActorFor(id) is { } holder)
        {
            Vector3 up = PassingVisualMath.ToGodot(passing.Ball.Orientation) * Vector3.Right;
            holder.SetSpecialHoldTip(setup && kick.ElapsedTicks > plan.SnapTicks + 6
                ? PracticeField.Point(passing.Ball.PositionMeters) + up * (up.Y < 0f ? -KickPlayback.HalfLengthMeters : KickPlayback.HalfLengthMeters)
                : null, plan.LeftFooted);
        }
    }

    private void Snap(KickOperationSnapshot plan, ContactActor kicker, int tick, bool punt, KickKind? kick)
    {
        float at = Math.Max(0, tick - 1) * LineTick;
        kicker.SetSpecialStance(punt ? ContactAnimationPlan.PunterReady : KickMotion.Footed(kick == KickKind.Kickoff ? "KickoffReady" : ContactAnimationPlan.KickerReady, plan.LeftFooted));
        if (plan.Snapper is { } snapper && ActorFor(snapper) is { } snaps)
        {
            Operate(snaps, punt ? "LongSnapPunt" : "LongSnapFieldGoal", at, 0.03f);
        }

        if (punt)
        {
            Operate(kicker, KickMotion.PunterCatch(plan.Snap), at, 0.12f);
        }

        if (plan.Holder is { } holder && ActorFor(holder) is { } holds)
        {
            holds.SetSpecialStance(KickMotion.Footed(ContactAnimationPlan.HolderKneel, plan.LeftFooted));
            Operate(holds, KickMotion.HolderCatch(plan.Snap, plan.LeftFooted), at, 0.12f);
        }
    }

    private string ChooseKick(KickLiveSnapshot kick, KickOperationSnapshot plan, ContactActor kicker)
    {
        float direction = MathF.Sign(kicker.Root.GlobalBasis.Z.X);
        float yards = ((float)FieldDimensions.Reference.EndLineXMeters - direction * kick.Ball.PositionMeters.X) / (float)FootballUnits.MetersPerYard;
        bool hurried = plan.Snap != SnapKind.Clean || Closing(kicker) is { } rush && rush.Gap < 9f && rush.Seconds < HurrySeconds;
        return KickMotion.Kick(plan.Intent, yards, hurried, plan.LeftFooted);
    }

    /// <summary>The nearest man coming at him who is not being blocked.</summary>
    private (float Gap, float Seconds)? Closing(ContactActor man)
    {
        (float Gap, float Seconds)? nearest = null;
        if (PoseFor(_current, man.PlayerId) is not { } self)
        {
            return null;
        }

        foreach (PlayerSnapshot other in _current.Players)
        {
            if (other.TeamId == self.TeamId || ContactStatusFor(other.PlayerId) is ContactStatus.Engaged or ContactStatus.Downed)
            {
                continue;
            }

            Vector3 gap = TackleSelection.Flat(PracticeField.Point(self.PositionMeters - other.PositionMeters));
            float distance = gap.Length();
            float closing = distance > 0.01f ? PracticeField.Point(other.VelocityMetersPerSecond - self.VelocityMetersPerSecond).Dot(gap / distance) : 0f;
            float seconds = closing > 1f ? MathF.Max(0f, distance - 0.8f) / closing : float.MaxValue;
            if (nearest is not { } best || seconds < best.Seconds)
            {
                nearest = (distance, seconds);
            }
        }

        return nearest;
    }

    /// <summary>Behind the middle of a ball on the ground or a tee, under one that is falling.</summary>
    private Vector3 Instep(KickLiveSnapshot kick, KickOperationSnapshot plan, bool punt)
    {
        if (kick.ElapsedTicks <= plan.StrikeTick)
        {
            _strikePoint = PracticeField.Point(_current.Passing?.Ball.PositionMeters ?? kick.Ball.PositionMeters);
        }

        return _strikePoint + (punt ? new Vector3(0f, -0.115f, 0f) : new Vector3(-0.105f * KickHeading(plan), -0.01f, 0f));
    }

    private Vector3 _strikePoint;

    private float KickHeading(KickOperationSnapshot plan) =>
        ActorFor(plan.Kicker) is { } kicker ? MathF.Sign(kicker.Root.GlobalBasis.Z.X) : 1f;

    private void FinishKick(KickLiveSnapshot kick, KickOperationSnapshot plan, ContactActor kicker)
    {
        if (!_unit.Released)
        {
            _unit.Released = true;
            kicker.SetSpecialStance(null);
            if (plan.Holder is { } holder && ActorFor(holder) is { } holds)
            {
                holds.SetSpecialStance(null);
                holds.PlayBodyClip(KickMotion.Footed("HolderRelease", plan.LeftFooted), 0f, 0.05f);
            }
        }

        // Balance back and somewhere to be: his legs are his own again.
        if (_unit.Kick is { } clip && kicker.PlayingClip == clip &&
            VelocityOf(_current, plan.Kicker).Length() > 2.4f && kicker.ClipSeconds > ClipMarkers.Seconds(clip, "Run", ClipMarkers.Seconds(clip, "Recover", 9f)))
        {
            kicker.EndClip(clip);
        }
    }

    private void BlockJumps(KickLiveSnapshot kick)
    {
        _unit.Jumped ??= [];
        foreach (KickJumpSnapshot jump in kick.Jumps ?? [])
        {
            if (_unit.Jumped.Add(jump.Player) && ActorFor(jump.Player) is { } rusher)
            {
                rusher.PlayBodyClip("KickBlockJump", (kick.Players.Tick.Value - jump.LeftGround.Value) * LineTick + ClipMarkers.Seconds("KickBlockJump", "Off"), 0.08f);
            }
        }

        if (kick.Operation is { DropTick: > 0, BlockedBy: { } blocker } && kick.Ball.Carrier is null && _unit.Jumped.Add(blocker) && ActorFor(blocker) is { } reaches)
        {
            reaches.PlayBodyClip("PuntBlockReach", ClipMarkers.Seconds("PuntBlockReach", "Block") - 0.05f, 0.06f);
        }
    }
}

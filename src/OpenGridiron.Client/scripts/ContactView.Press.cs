// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using Vec2 = System.Numerics.Vector2;

namespace OpenGridiron.Client;

/// <summary>
/// The receiver and the corner before the snap and at the line. The simulation says who presses whom, when the hands land,
/// who is getting the better of it and how it ended; this picks the stance, the release and the two halves of the fight,
/// and puts the hands on. The feet are stepped under both of them while they are close and slow, and go back to the run as
/// soon as one of them is through.
/// </summary>
internal sealed partial class ContactView
{
    private const float HandFightSpeed = 2.5f;

    private readonly Dictionary<PlayerId, Duel> _duels = [];
    private float _attack;
    private float _line;
    private float _ballY;

    /// <summary>One press as it is being shown.</summary>
    private sealed class Duel
    {
        public PressPhase Phase = PressPhase.Set;
        public PressOutcome Outcome;
        public long Since = -1;
        public bool Released;
        public bool FalseStep;
        public float Slide;
        public string? Family;
        /// <summary>Seconds each man's hands still belong on the other.</summary>
        public float Hold;
        public bool LeftHand = true;
        public bool RightHand = true;
        public bool Tied;
    }

    private void ResetPress()
    {
        _duels.Clear();
        _attack = 0f;
    }

    // ---- The play as the offense sees it ----

    /// <summary>Metres past the line, and to the offense's left of the middle of the field.</summary>
    private Vec2 InPlay(PlayerSnapshot man) => new((man.PositionMeters.X - _line) * _attack, man.PositionMeters.Y * _attack);

    private Vec2 GoingInPlay(PlayerSnapshot man) => new Vec2(man.VelocityMetersPerSecond.X, man.VelocityMetersPerSecond.Y) * _attack;

    /// <summary>How far to his left something in the play is, for a man facing the way he faces.</summary>
    private float ToHisLeft(PlayerSnapshot man, Vec2 away)
    {
        float heading = (float)man.HeadingRadians;
        return (MathF.Cos(heading) * away.Y - MathF.Sin(heading) * away.X) * _attack;
    }

    private void FindTheLine()
    {
        if (_attack != 0f || _current.Players.Count < 22)
        {
            return;
        }

        float offense = 0f, defense = 0f;
        for (int i = 0; i < 22; i++)
        {
            _ = i < 11 ? offense += _current.Players[i].PositionMeters.X / 11f : defense += _current.Players[i].PositionMeters.X / 11f;
        }

        _attack = defense >= offense ? 1f : -1f;
        int center = Math.Max(0, Enumerable.Range(0, 11).FirstOrDefault(i => _rosterActors[i]?.RoleLabel == "C"));
        (_line, _ballY) = (_current.Players[center].PositionMeters.X, _current.Players[center].PositionMeters.Y * _attack);
    }

    // ---- Stances ----

    /// <summary>What a receiver or a coverage man looks like waiting for the snap, from the split, the call and who is over him.</summary>
    private string? CoverageStance(ContactActor actor)
    {
        if (!_playMode || _offense is null || !actor.HasClip("DBPressStance") || PoseFor(_current, actor.PlayerId) is not { } pose)
        {
            return null;
        }

        FindTheLine();
        PressSnapshot? press = PressOf(actor.PlayerId);
        Vec2 spot = InPlay(pose);
        float split = MathF.Abs(spot.Y - _ballY);
        bool ballLeft = ToHisLeft(pose, new Vec2(0f, _ballY - spot.Y)) > 0f;
        float own = TackleSelection.Roll(_playSeed + (ulong)actor.PlayerId.Value, 61);
        if (actor.RoleLabel is "WR" or "TE" or "RB" or "FB" && RosterIndex(actor.PlayerId) < 11)
        {
            bool moved = _offense.Motion is { Count: > 0 } motion && motion[0].Slot == RosterIndex(actor.PlayerId) && actor.RoleLabel == "WR";
            if ((split < 4.9f || spot.X < -3f) && !moved)
            {
                return null;
            }

            // Inside foot up.
            return Sided(moved ? "WRStanceMotion"
                : press is not null && press.Technique != PressTechnique.Catch ? "WRStancePress"
                : _counting ? "WRReleaseReady"
                : split < 7f ? "WRStanceReducedSplit"
                : actor.RoleLabel != "WR" || own is > 0.72f ? "WRStanceTwoPoint"
                : split < 13f ? "WRStanceSlot" : "WRStanceOutside", !ballLeft);
        }

        if (actor.RoleLabel is not ("CB" or "S"))
        {
            return null;
        }

        if (press is not null)
        {
            return press.Technique switch
            {
                PressTechnique.Bail => Sided("DBPressBailReady", ballLeft),
                PressTechnique.SoftPress => "DBSoftPressStance",
                PressTechnique.Catch => "DBCatchStance",
                _ when press.Leverage == PressLeverage.HeadUp => "DBPressStance",
                _ => Sided(press.Leverage == PressLeverage.Inside ? "DBPressStanceInside" : "DBPressStanceOutside", ballLeft)
            };
        }

        return AssignmentOf(actor.PlayerId) == AssignmentKind.ManCover && spot.X < 11f ? Sided("DBOffManStance", ballLeft)
            : actor.RoleLabel == "CB" || spot.X < 8f ? Sided("DBZoneStance", ballLeft)
            : null;
    }

    /// <summary>They have stood there long enough for the ball to come any moment.</summary>
    private bool _counting;

    private PressSnapshot? PressOf(PlayerId player)
    {
        if (_current.Intelligence?.Press is { } rows)
        {
            foreach (PressSnapshot row in rows)
            {
                if (row.Defender == player || row.Receiver == player)
                {
                    return row;
                }
            }
        }

        return null;
    }

    // ---- The fight ----

    private bool Dueling(PlayerId player) => PressOf(player) is { Phase: not PressPhase.Done } row && _duels.ContainsKey(row.Defender);

    /// <summary>Runs once per committed tick, after the line has had its say and before the contact states are applied.</summary>
    private void UpdatePress()
    {
        if (!_playMode || _repEnded || _current.Tick.Value <= 0 || _current.Intelligence?.Press is not { } rows)
        {
            return;
        }

        FindTheLine();
        foreach (PressSnapshot row in rows)
        {
            if (ActorFor(row.Defender) is { InTackle: false, OnGround: false } corner && ActorFor(row.Receiver) is { InTackle: false, OnGround: false } receiver &&
                PoseFor(_current, row.Defender) is { } own && PoseFor(_current, row.Receiver) is { } his)
            {
                if (!_duels.TryGetValue(row.Defender, out Duel? duel))
                {
                    _duels[row.Defender] = duel = new Duel();
                }

                Contest(duel, row, corner, receiver, own, his);
            }
        }
    }

    private void Contest(Duel duel, PressSnapshot row, ContactActor corner, ContactActor receiver, PlayerSnapshot own, PlayerSnapshot his)
    {
        int tick = (int)_current.Tick.Value;
        // Both halves are drawn for a receiver going to his own right.
        bool left = row.ReleaseSide > 0;
        duel.Hold -= LineTick;
        Vec2 gap = InPlay(his) - InPlay(own);
        float ownSpeed = own.VelocityMetersPerSecond.Length(), hisSpeed = his.VelocityMetersPerSecond.Length();
        bool changed = row.Phase != duel.Phase || row.PhaseStartedTick.Value != duel.Since;
        if (!duel.Released && row.Phase != PressPhase.Done && AssignmentOf(row.Receiver) == AssignmentKind.PassRoute)
        {
            duel.Released = true;
            string release = ReleaseClip(row, his);
            float commit = ClipMarkers.Seconds(release, "Commit", 0f);
            float start = MathF.Max(0f, commit - (PressSnapshot.DriveTick(row.Footwork) - tick) * LineTick);
            receiver.PlayLayer(Sided(release, left), LayerMask.Upper, start, 0.08f, 0.2f);
        }

        if (changed)
        {
            switch (row.Phase)
            {
                case PressPhase.Mirror when row.Technique == PressTechnique.Bail:
                    // He opens to the quarterback.
                    corner.PlayLayer(ToHisLeft(own, new Vec2(0f, _ballY - InPlay(own).Y)) > 0f ? "DBPressBailLeft" : "DBPressBailRight", LayerMask.Upper, 0f, 0.09f, 0.24f);
                    break;
                case PressPhase.Jam:
                    ThrowHands(duel, row, corner, own, gap, tick);
                    break;
                case PressPhase.Fight when duel.Phase == PressPhase.Fight && row.Outcome == PressOutcome.None:
                    // Nobody won the first exchange: a hand comes off, goes round and lands again.
                    duel.Family = "PressNeutralHandFight";
                    Both(corner, receiver, duel.Family, left, 6f / 60f, 0.06f, 1f, row.Jam == JamKind.TwoHand ? null : Sided("DBJamHandReplace", !duel.RightHand));
                    duel.Hold = 0.34f;
                    break;
                case PressPhase.Fight when row.Outcome == PressOutcome.None:
                    Meet(duel, row, corner, receiver, left);
                    break;
                case PressPhase.Recover:
                    Settle(duel, row, corner, receiver, own, his, left);
                    break;
                case PressPhase.Done when row.Outcome is PressOutcome.Avoided or PressOutcome.ReceiverLeverage && gap.X > -0.4f:
                    corner.PlayLayer(Sided("DBLostLeverageRecover", ToHisLeft(own, gap) > 0f), LayerMask.Upper, 0f, 0.08f, 0.22f);
                    break;
            }

            (duel.Phase, duel.Outcome, duel.Since) = (row.Phase, row.Outcome, row.PhaseStartedTick.Value);
        }

        if (row.Phase == PressPhase.Mirror && row.Technique != PressTechnique.Bail)
        {
            Follow(duel, row, corner, own, his);
        }

        // The feet: stepped in place while they are on each other, their own run as soon as they are not.
        bool close = row.Phase is PressPhase.Set or PressPhase.Mirror or PressPhase.Jam or PressPhase.Fight ||
            row.Phase == PressPhase.Recover && row.Outcome is PressOutcome.Redirected or PressOutcome.Pinned;
        if (close && ownSpeed < HandFightSpeed && (row.Technique != PressTechnique.Bail || row.Phase == PressPhase.Set))
        {
            string posture = row.Phase is not (PressPhase.Mirror or PressPhase.Set) ? "DBMirrorIdle" : MirrorPosture(own);
            corner.SetLinePose(new LinePose(posture, 1f, row.Phase == PressPhase.Fight ? FootworkStyle.Fight : FootworkStyle.Shuffle));
        }

        bool working = tick < PressSnapshot.DriveTick(row.Footwork) || row.Phase == PressPhase.Fight ||
            row.Phase == PressPhase.Recover && row.Outcome is PressOutcome.Redirected or PressOutcome.Pinned;
        if (row.Phase != PressPhase.Done && working && hisSpeed < HandFightSpeed && duel.Released && gap.X < 0.3f)
        {
            FootworkStyle feet = row.Phase is PressPhase.Fight or PressPhase.Recover ? FootworkStyle.Fight : row.Footwork switch
            {
                ReleaseFootwork.FootFire => FootworkStyle.FootFire,
                ReleaseFootwork.Split => FootworkStyle.Shuffle with { Width = 0.62f },
                _ => FootworkStyle.Shuffle
            };
            receiver.SetLinePose(new LinePose(Sided("WRStancePress", left), 1f, feet));
        }
    }

    private string ReleaseClip(PressSnapshot row, PlayerSnapshot his) => row.Footwork switch
    {
        ReleaseFootwork.FootFire => "WRReleaseFootFire",
        ReleaseFootwork.Split => "WRReleaseSplit",
        ReleaseFootwork.Hesitation => "WRReleaseHesitation",
        ReleaseFootwork.Diamond => "WRReleaseDiamond",
        ReleaseFootwork.DoubleMove => "WRReleaseDoubleMove",
        // With nobody in his way he just goes.
        _ when row.Technique is PressTechnique.Bail or PressTechnique.Catch => "WRReleaseSpeed",
        _ => row.ReleaseSide * (InPlay(his).Y - _ballY) < 0f ? "WRReleaseInside" : "WRReleaseOutside"
    };

    /// <summary>A shuffle is chosen from the way he is really going, with a beat before it changes its mind.</summary>
    private string MirrorPosture(PlayerSnapshot own)
    {
        Vec2 going = GoingInPlay(own);
        float across = ToHisLeft(own, going), back = going.X;
        return MathF.Abs(across) > 0.45f
            ? (back > 0.55f ? "DBMirrorDiagonal" : "DBMirror") + (across > 0f ? "Left" : "Right")
            : back > 0.55f ? "DBMirrorRetreat" : "DBMirrorIdle";
    }

    private void Follow(Duel duel, PressSnapshot row, ContactActor corner, PlayerSnapshot own, PlayerSnapshot his)
    {
        float across = ToHisLeft(own, GoingInPlay(own)), wanted = ToHisLeft(own, new Vec2(0f, GoingInPlay(his).Y));
        if (!duel.FalseStep && MathF.Abs(across) > 0.7f && row.ReleaseSide * GoingInPlay(own).Y < -0.6f && row.Footwork != ReleaseFootwork.Speed)
        {
            // Going with the fake: the simulation has him moving the wrong way.
            duel.FalseStep = true;
            corner.PlayLayer(Sided("DBMirrorFalseStep", across > 0f), LayerMask.Upper, 0.03f, 0.08f, 0.18f);
        }
        else if (corner.LayerClip is null && duel.Slide * across < 0f && MathF.Abs(across) > 0.5f && wanted * across > 0f)
        {
            corner.PlayLayer(Sided("DBMirrorRecover", across < 0f), LayerMask.Upper, 0.02f, 0.08f, 0.16f);
        }

        duel.Slide = MathF.Abs(across) > 0.5f ? MathF.Sign(across) : duel.Slide;
    }

    /// <summary>The jam is thrown so that the hands are out when the simulation says they land.</summary>
    private void ThrowHands(Duel duel, PressSnapshot row, ContactActor corner, PlayerSnapshot own, Vec2 gap, int tick)
    {
        bool insideLeft = ToHisLeft(own, new Vec2(0f, _ballY - InPlay(own).Y)) > 0f;
        float roll = Roll(row, 3);
        string clip = row.Jam switch
        {
            JamKind.TwoHand => row.Technique == PressTechnique.Catch || roll < 0.3f ? "DBJamPatient" : "DBJamTwoHand",
            JamKind.InsideHand when row.Technique == PressTechnique.SoftPress || roll < 0.35f => insideLeft ? "DBJamQuickStabLeft" : "DBJamQuickStabRight",
            JamKind.InsideHand => Sided("DBJamInsideHand", insideLeft),
            _ => Sided("DBJamOutsideHand", insideLeft)
        };
        // The outside hand of a man with the ball on his right is his left.
        (duel.LeftHand, duel.RightHand) = row.Jam switch
        {
            JamKind.TwoHand => (true, true),
            JamKind.InsideHand => (insideLeft, !insideLeft),
            _ => (!insideLeft, insideLeft)
        };
        float seek = ClipMarkers.Seconds(clip, "Contact", 0.18f) - (row.ContactTick.Value - tick) * LineTick;
        corner.PlayLayer(clip, LayerMask.Upper, MathF.Max(0f, seek), 0.05f, 0.18f);
        duel.Hold = 0f;
    }

    private static void Meet(Duel duel, PressSnapshot row, ContactActor corner, ContactActor receiver, bool left)
    {
        duel.Family = row.Hands switch
        {
            ReleaseHands.Swipe => "PressJamVsSwipe",
            ReleaseHands.Swim => "PressJamVsSwim",
            ReleaseHands.Rip => "PressJamVsRip",
            ReleaseHands.Power => "PressJamVsPowerRelease",
            _ => row.Footwork == ReleaseFootwork.Speed ? "PressJamVsSpeedRelease" : "PressJamVsFootFire"
        };
        float contact = ClipMarkers.Seconds(duel.Family + "Defender", "Contact"), clear = ClipMarkers.Seconds(duel.Family + "Defender", "Clear", 0.4f);
        if (row.Edge < 0)
        {
            // He tries it and does not get rid of him: both keep working until the simulation says what came of it.
            string tries = row.Hands switch
            {
                ReleaseHands.Swipe => "WRReleaseSwipe",
                ReleaseHands.Swim => "WRReleaseSwim",
                ReleaseHands.Rip => "WRReleaseRip",
                ReleaseHands.Power => Sided("WRReleasePower", left),
                _ => ""
            };
            Both(corner, receiver, "PressNeutralHandFight", left, 1f / 60f, 0.05f, 0.85f);
            if (tries.Length > 0)
            {
                receiver.PlayLayer(tries.StartsWith("WRReleasePower", StringComparison.Ordinal) ? tries : tries + (left ? "Left" : "Right"), LayerMask.Upper, 0.03f, 0.06f, 0.2f, 0.8f);
            }

            (duel.Hold, duel.Tied) = (0.7f, true);
        }
        else
        {
            // Won early he is through sooner: the clip's way out is hurried to meet it.
            float speed = row.Edge > 0 ? 1.45f : 1.1f;
            Both(corner, receiver, duel.Family, left, contact, 0.05f, speed);
            (duel.Hold, duel.Tied) = ((clear - contact) * 0.55f / speed, false);
        }

        receiver.ApplyContactImpulse(receiver.Root.GlobalPosition - corner.Root.GlobalPosition, row.Edge < 0 ? 1.5f : 0.8f);
        corner.ApplyContactImpulse(corner.Root.GlobalPosition - receiver.Root.GlobalPosition, 0.6f);
    }

    private void Settle(Duel duel, PressSnapshot row, ContactActor corner, ContactActor receiver, PlayerSnapshot own, PlayerSnapshot his, bool left)
    {
        float roll = Roll(row, 9);
        bool by = ToHisLeft(own, InPlay(his) - InPlay(own)) > 0f;
        switch (row.Outcome)
        {
            case PressOutcome.Missed when roll < 0.45f || !receiver.HasClip("DBJamMissRight"):
                Both(corner, receiver, "PressMissedJam", left, 9f / 60f, 0.07f);
                break;
            case PressOutcome.Missed:
                corner.PlayLayer(row.Jam == JamKind.TwoHand && roll > 0.8f ? "DBJamOverextend" : by ? "DBJamMissLeft" : "DBJamMissRight", LayerMask.Upper, 8f / 60f, 0.06f, 0.24f);
                receiver.PlayLayer(Sided("WRReleaseAvoid", left), LayerMask.Upper, 0.04f, 0.06f, 0.2f);
                break;
            case PressOutcome.Redirected when roll < 0.4f:
                // Turned with the trunk; he goes the other way and has to start again.
                corner.PlayLayer(left ? "DBJamRedirectLeft" : "DBJamRedirectRight", LayerMask.Upper, 8f / 60f, 0.08f, 0.2f);
                receiver.PlayLayer(Sided("WRReleaseDisrupted", left), LayerMask.Upper, 3f / 60f, 0.07f, 0.2f);
                break;
            case PressOutcome.Redirected:
                Both(corner, receiver, "PressSuccessfulRedirect", left, 2f / 60f, 0.08f);
                break;
            case PressOutcome.Pinned:
                Both(corner, receiver, roll < 0.5f ? "PressDefenderCleanWin" : "PressReceiverDisrupted", left, 2f / 60f, 0.08f);
                duel.Hold = 0.12f;
                return;
            case PressOutcome.CleanRelease when row.Hands == ReleaseHands.None || roll < 0.3f:
                Both(corner, receiver, "PressReceiverCleanWin", left, 2f / 60f, 0.08f);
                break;
            case PressOutcome.Even when duel.Tied || roll < 0.3f:
                corner.PlayLayer("DBJamRecover", LayerMask.Upper, 0f, 0.08f, 0.18f);
                receiver.PlayLayer("WRReleaseRecover", LayerMask.Upper, 0.08f, 0.08f, 0.2f);
                break;
        }

        // Otherwise the exchange they are in already shows it.
        duel.Hold = row.Holding ? 0.2f : 0f;
    }

    private static void Both(ContactActor corner, ContactActor receiver, string family, bool left, float seek, float blend, float speed = 1f, string? hisOwn = null)
    {
        corner.PlayLayer(hisOwn ?? Sided(family + "Defender", left), LayerMask.Upper, hisOwn is null ? seek : 0f, blend, 0.22f, speed);
        receiver.PlayLayer(Sided(family + "Receiver", left), LayerMask.Upper, seek, blend, 0.22f, speed);
    }

    private static float Roll(PressSnapshot row, int salt) =>
        TackleSelection.Roll(unchecked((ulong)(row.Defender.Value * 7919 + row.Receiver.Value * 104729) + (ulong)row.ContactTick.Value * 31UL + (ulong)row.ReleaseSide), salt);

    /// <summary>Each frame: palms on the man in front, two chests an arm's length apart.</summary>
    private bool PresentPress(ContactActor actor)
    {
        if (_repEnded || PressOf(actor.PlayerId) is not { Phase: not PressPhase.Done } row || !_duels.TryGetValue(row.Defender, out Duel? duel) ||
            ActorFor(row.Defender == actor.PlayerId ? row.Receiver : row.Defender) is not { } other || actor.Hands is not { } hands)
        {
            return false;
        }

        bool corner = row.Defender == actor.PlayerId;
        bool on = row.Holding || row.Phase == PressPhase.Fight && duel.Hold > 0f || row.Phase == PressPhase.Recover && duel.Hold > 0f;
        Vector3 apart = TackleSelection.Flat(actor.Root.GlobalPosition - other.Root.GlobalPosition);
        float distance = apart.Length();
        float room = row.Phase is PressPhase.Fight or PressPhase.Jam ? MathF.Max(0f, 0.74f - distance) : 0f;
        actor.SetVisualYawTarget(0f);
        actor.SetEngagementPose(corner && row.Phase is PressPhase.Fight or PressPhase.Jam ? VisualYawOffsetToward(actor, other.Root.GlobalPosition, 0.8f) : 0f, 0f,
            distance > 0.05f ? apart / distance * (room * 0.5f) : Vector3.Zero);
        if (corner && on)
        {
            hands.SetBlockHands(other, HandSpot.Chest, duel.LeftHand || row.Holding ? 1f : 0f, row.Holding ? HandSpot.UpperArm : HandSpot.Shoulder, duel.RightHand ? 1f : 0f, reaching: true);
        }
        else if (!corner && on && row.Hands == ReleaseHands.Power)
        {
            hands.SetBlockHands(other, HandSpot.Ribs, 1f, HandSpot.Ribs, 1f);
        }
        else
        {
            hands.SetContact(null, ContactGrip.None);
        }

        return true;
    }
}

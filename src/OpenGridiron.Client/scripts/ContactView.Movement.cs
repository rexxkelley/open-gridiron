// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// What a man does with his body while he runs: how he gets off, how hard he cuts, how he stops and turns round. Every
/// choice is read from committed motion as it happens, so a cut is drawn as deep as the turn really is, and grows if the
/// turn does. The legs keep the ground they are given; these only play over them.
/// </summary>
internal sealed partial class ContactView
{
    private readonly Runner[] _runners = new Runner[22];

    private enum Accent { None, Start, Stop, Cut, Open, Fake, Route, Pedal, Cover, Match, Look }

    private struct Runner
    {
        public Accent Playing;
        public float Age;
        /// <summary>Radians his travel and his facing have come round in the turn he is making, to his left.</summary>
        public float Turned;
        public float Heading;
        public int Grade;
        public float Still;
        public float Braking;
        public float Driving;
        public bool Backward;
        public bool Faked;
        public bool Placed;
        /// <summary>Route: where it began, how many of its breaks are behind him, how much he has said on the stem.</summary>
        public System.Numerics.Vector2? From;
        public int Breaks;
        public RouteBreak[]? Route;
        public int Stems;
        /// <summary>Coverage: the shape he is holding, how long since his hips last turned and which way, and what he has done once.</summary>
        public string? Held;
        public float Opened;
        public bool OpenedLeft;
        public float Trailed;
        public int Chased;
        public bool Squeezed;
        public bool Looked;
        public bool Located;
    }

    private static readonly string[] Cuts = ["CutPlant", "CutSharp", "CutReturn"];
    // How far into each cut he is by the time a turn has shown it is that deep.
    private static readonly float[] CutEntry = [0.05f, 0.10f, 0.20f];

    private void ResetMovement()
    {
        ResetPress();
        ResetLooseBall();
        ResetProtection();
        _together.Clear();
        Array.Clear(_runners);
        _act = null;
        (_wrongSide, _switchedTick) = (0, -1000);
    }

    private void UpdateMovement(IReadOnlyDictionary<PlayerId, PracticeMotion> motions)
    {
        if (!_playMode || _current.Tick.Value <= 0)
        {
            return;
        }

        for (int i = 0; i < _rosterActors.Length && i < _runners.Length; i++)
        {
            if (_rosterActors[i] is { } actor && motions.TryGetValue(actor.PlayerId, out PracticeMotion motion) &&
                PoseFor(_current, actor.PlayerId) is { } pose)
            {
                Move(actor, ref _runners[i], i, motion, pose, _contacts[i].Status);
            }
        }
    }

    private void Move(ContactActor actor, ref Runner man, int index, PracticeMotion motion, PlayerSnapshot pose, ContactStatus status)
    {
        float dt = LineTick;
        float turned = Mathf.AngleDifference(man.Heading, (float)pose.HeadingRadians);
        man.Heading = (float)pose.HeadingRadians;
        man.Age += dt;
        if (!man.Placed)
        {
            (man.Placed, turned, man.Still, man.Opened) = (true, 0f, 1f, 9f);
            man.From = _attack == 0f ? null : InPlay(pose);
        }

        string? layer = actor.LayerClip;
        if (man.Playing != Accent.None && (layer is null || !IsAccent(layer)))
        {
            man.Playing = Accent.None;
        }

        // A short route breaks before the arms are done with the release.
        bool releasing = layer?.StartsWith("WRRelease", StringComparison.Ordinal) == true;
        bool free = status == ContactStatus.Open && !Acting(actor) && !actor.InTackle && !actor.OnGround && !_repEnded &&
            LocomotionPlayback.IsLocomotion(actor.PlayingClip) && ReceptionOf(actor.PlayerId) is null && FightOf(actor.PlayerId) is null &&
            (layer is null || releasing || man.Playing != Accent.None);
        man.Still = motion.Speed < 0.35f ? man.Still + dt : 0f;
        man.Braking = motion.Drive.Y < -5f && motion.Speed > 1.2f ? man.Braking + dt : 0f;
        man.Driving = motion.Drive.Y > 4f ? man.Driving + dt : 0f;
        // A turn is over once the facing has settled for a moment.
        float rate = turned / dt;
        man.Turned = MathF.Abs(rate) > 1.6f ? man.Turned * turned < 0f ? turned : man.Turned + turned : man.Turned * 0.80f;
        bool wasBackward = man.Backward;
        man.Backward = motion.Speed > 1.1f && motion.ForwardShare < -0.35f || man.Backward && motion.ForwardShare < 0.35f && motion.Speed > 0.6f;
        if (!free)
        {
            if (man.Playing != Accent.None && status != ContactStatus.Open)
            {
                man.Playing = Accent.None;
                actor.StopLayer(0.1f);
            }

            return;
        }

        bool carries = _current.Passing?.Ball.Owner == actor.PlayerId;
        if (carries && _quarterbacks.Contains(actor.PlayerId) && motion.Speed < 3.5f)
        {
            // Setting his feet to throw is not a cut.
            return;
        }

        if (RunRoute(actor, ref man, index, motion, pose, releasing) || releasing || Cover(actor, ref man, index, motion, pose, wasBackward))
        {
            return;
        }

        if (Turning(actor, ref man, motion, wasBackward, carries))
        {
            return;
        }

        if (man.Playing is Accent.Cut or Accent.Open or Accent.Route or Accent.Cover or Accent.Look && man.Age < 0.35f)
        {
            return;
        }

        AssignmentKind? job = AssignmentOf(actor.PlayerId);
        if (man.Driving > 0.03f && motion.Speed < 2.4f && man.Playing != Accent.Start &&
            !_offensiveLine.Contains(actor.PlayerId) && !_defensiveLine.Contains(actor.PlayerId))
        {
            bool stance = _current.Tick.Value < 40;
            bool reads = !stance && job is AssignmentKind.ZoneCover or AssignmentKind.ManCover or AssignmentKind.Pursue;
            // Off his other foot when that is the one behind him.
            string clip = Sided(reads ? "BreakForward" : "RunRelease", actor.LeftFootBack);
            Begin(actor, ref man, Accent.Start, clip, carries, stance ? 0f : reads ? 0.06f : 0.10f, 0.09f);
            return;
        }

        if (man.Braking > 0.07f && motion.Speed > 2.4f && MathF.Abs(motion.Drive.X) < 6f && man.Playing != Accent.Stop)
        {
            // Played over the time it will really take him to stop.
            float seconds = Mathf.Clamp(motion.Speed / -motion.Drive.Y, 0.35f, 0.95f);
            Begin(actor, ref man, Accent.Stop, Sided("StopSink", actor.LeftFootBack), carries, 0f, 0.10f, 0.52f / seconds);
            return;
        }
    }

    private static bool Turning(ContactActor actor, ref Runner man, PracticeMotion motion, bool wasBackward, bool carries)
    {
        float turn = man.Turned;
        // Facing goes first and the feet follow, so the gap still to close is part of the same turn.
        float gap = motion.Speed > 1f ? Mathf.Atan2(motion.LateralShare, motion.ForwardShare) : 0f;
        float whole = MathF.Max(MathF.Abs(turn), MathF.Sign(-gap) == MathF.Sign(turn) ? MathF.Abs(gap) : 0f);
        bool left = turn > 0f;
        if (man.Playing == Accent.Open && man.Age < 0.5f)
        {
            return true;
        }

        if (wasBackward && motion.Speed > 1.1f && MathF.Abs(motion.YawRateRadiansPerSecond) > 3f && MathF.Abs(turn) > 0.2f)
        {
            Begin(actor, ref man, Accent.Open, Sided("HipOpen", left), carries, 0.05f, 0.08f);
            return true;
        }

        if (motion.Speed < 1.6f)
        {
            if (whole > 1.3f && motion.Speed > 0.3f && man.Playing is Accent.None)
            {
                Begin(actor, ref man, Accent.Cut, Sided("Pivot", left), carries, 0.05f, 0.09f);
                man.Grade = 2;
                return true;
            }

            return false;
        }

        if (MathF.Abs(motion.Drive.X) < 7f && MathF.Abs(motion.YawRateRadiansPerSecond) < 3f)
        {
            return false;
        }

        int grade = whole > 1.75f ? 2 : whole > 0.95f ? 1 : whole > 0.42f && motion.Speed > 3f ? 0 : -1;
        bool cutting = man.Playing == Accent.Cut && man.Age < 0.45f;
        if (grade < 0 || cutting && grade <= man.Grade)
        {
            return false;
        }

        Begin(actor, ref man, Accent.Cut, Sided(Cuts[grade], left), carries,
            cutting ? MathF.Max(CutEntry[grade], man.Age + 0.03f) : CutEntry[grade], cutting ? 0.12f : 0.07f);
        man.Grade = grade;
        return true;
    }

    private static void Begin(ContactActor actor, ref Runner man, Accent accent, string clip, bool carries, float seek, float blend,
        float speed = 1f)
    {
        // The ball stays where it is carried; only the free arm throws the turn.
        LayerMask mask = carries ? LayerMask.Upper.WithoutArm(actor.BallInLeftArm) : LayerMask.Upper;
        actor.PlayLayer(clip, mask, seek, blend, 0.18f, speed);
        (man.Playing, man.Age, man.Grade) = (accent, 0f, 0);
    }

    private static bool IsAccent(string clip) => clip.StartsWith("Cut", StringComparison.Ordinal) ||
        clip.StartsWith("RunRelease", StringComparison.Ordinal) || clip.StartsWith("Pivot", StringComparison.Ordinal) ||
        clip.StartsWith("HipOpen", StringComparison.Ordinal) || clip.StartsWith("RouteNod", StringComparison.Ordinal) ||
        clip.StartsWith("WRStem", StringComparison.Ordinal) || clip.StartsWith("WRBreak", StringComparison.Ordinal) ||
        clip.StartsWith("DB", StringComparison.Ordinal) && !clip.StartsWith("DBJam", StringComparison.Ordinal) && !clip.StartsWith("DBMirror", StringComparison.Ordinal) ||
        clip.StartsWith("StopSink", StringComparison.Ordinal) || clip.StartsWith("BreakForward", StringComparison.Ordinal);
}

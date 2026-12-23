// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;

namespace OpenGridiron.Client;

/// <summary>
/// The quarterback and a back meeting over the ball. The simulation says where they go, whether it changes hands and on
/// which tick; this puts one clip on both of them, keeps its clock on the moment they will really meet, and lets the
/// quarterback's hands find the back's arms over the last few centimetres.
/// </summary>
internal sealed partial class ContactView
{
    private const float HandsLead = 0.16f;
    // The back leaves his pass set on this tick, just ahead of his feet (BallExchange.DrawSellTicks).
    private const int DrawTurnTick = 23;

    private sealed class Meeting
    {
        public required ContactActor Passer;
        public required ContactActor Back;
        public required ExchangeClips Clips;
        /// <summary>The way the quarterback faces the exchange, in the world.</summary>
        public required Vector3 Facing;
        public bool Fake;
        public bool Started;
        /// <summary>A draw: he has taken his protection step, and has begun to leave it.</summary>
        public bool Disguised;
        public bool Waited;
        /// <summary>It has changed hands, or he has pulled it.</summary>
        public bool Over;
        public bool Given;
        public float Reach;
        public string Passing => Over && !Given || Fake ? Clips.Pull : Clips.Give;
        public string Taking => Over && !Given || Fake ? Clips.Bluff : Clips.Take;
        public float At => ClipMarkers.Seconds(Clips.Give, "Exchange", 0.4f);
        public float Clock => Passer.LayerClip == Passing ? Passer.Layer!.Time : float.MaxValue;
        /// <summary>He is still at it: showing the ball, or showing that he has not got it.</summary>
        public bool Live => !Over || Passer.LayerClip == Passing && Clock < At + 0.2f;
    }

    private Meeting? _meeting;
    private bool _metThisRep;

    private void ResetExchange()
    {
        (_meeting, _metThisRep) = (null, false);
        foreach (ContactActor? actor in _rosterActors)
        {
            if (actor?.Hands is { } hands)
            {
                hands.SetMesh(null, 0f);
            }
        }
    }

    /// <summary>Once per committed tick, before the quarterback decides how to stand.</summary>
    private void UpdateExchange(IReadOnlyList<SimulationEvent> events)
    {
        if (!_playMode || _offense is not { } call || _current.Tick.Value <= 0 || _repEnded)
        {
            if (_repEnded)
            {
                ResetExchange();
            }

            return;
        }

        if (_meeting is null && !_metThisRep && _qb is { } man && ExchangeMotion.For(call) is { } clips &&
            ActorFor(new PlayerId(BallExchange.BackSlot(call) + 1)) is { } back && back.HasClip(clips.Take) && man.Actor.HasClip(clips.Give) &&
            PoseFor(_current, man.Actor.PlayerId) is { } pose)
        {
            ExchangeMesh mesh = BallExchange.Mesh(call);
            Vector3 downfield = Downfield(pose);
            System.Numerics.Vector2 toward = mesh.Crosses ? System.Numerics.Vector2.UnitX : System.Numerics.Vector2.Normalize(mesh.Back - mesh.Quarterback);
            _meeting = new Meeting
            {
                Passer = man.Actor,
                Back = back,
                Clips = clips,
                Fake = call.Kind == PlayKind.Pass,
                Facing = downfield * toward.X + Vector3.Up.Cross(downfield) * toward.Y
            };
            _metThisRep = true;
        }

        if (_meeting is not { } meeting)
        {
            return;
        }

        if (meeting.Passer.InTackle || meeting.Back.InTackle || meeting.Back.OnGround || meeting.Passer.OnGround)
        {
            EndMeeting(meeting);
            return;
        }

        bool given = false, dropped = false;
        foreach (SimulationEvent fact in events)
        {
            given |= fact.Kind == SimulationEventKind.HandoffCompleted;
            dropped |= fact.Kind == SimulationEventKind.FumbleForced && !meeting.Over;
        }

        if (dropped)
        {
            meeting.Passer.PlayLayer("QBGiveDropped", LayerMask.Upper, 0f, 0.05f);
            bool leads = ExchangeMotion.LeadsLeft(meeting.Clips.Take);
            if (meeting.Back.HasClip("FumbleExchangeMiss") && TackleSelection.Roll(_playSeed, 73) < 0.6f)
            {
                meeting.Back.PlayLayer(Sided("FumbleExchangeMiss", leads), LayerMask.Upper, 0f, 0.06f, 0.24f);
            }
            else
            {
                meeting.Back.PlayLayer(Sided("RBTakeBobble", leads), LayerMask.Upper,
                    ClipMarkers.Seconds("RBTakeBobble", "Pop"), 0.06f, end: ClipMarkers.Seconds("RBTakeBobble", "Caught"));
            }

            EndMeeting(meeting);
            return;
        }

        if (given && !meeting.Over)
        {
            Give(meeting);
            return;
        }

        if (meeting.Over)
        {
            if (!meeting.Live)
            {
                EndMeeting(meeting);
            }

            return;
        }

        PlayerSnapshot? from = PoseFor(_current, meeting.Passer.PlayerId), to = PoseFor(_current, meeting.Back.PlayerId);
        BallSnapshot? ball = _current.Passing?.Ball;
        if (from is null || to is null || ball is not { Owner: { } owner } || owner != meeting.Passer.PlayerId)
        {
            EndMeeting(meeting);
            return;
        }

        System.Numerics.Vector3 gap = to.PositionMeters - from.PositionMeters, closing = to.VelocityMetersPerSecond - from.VelocityMetersPerSecond;
        var apart = new Vector2(gap.X, gap.Y);
        float until = ExchangeMotion.Until(apart, new Vector2(closing.X, closing.Y));
        float at = meeting.At;
        bool keeps = !meeting.Fake && _current.Intelligence?.BallDecision is DecisionTrace.Carry or DecisionTrace.Scramble or DecisionTrace.Throw ||
            ball.Value.Phase == BallPhase.Preparing;
        bool draws = _offense.Concept == PlayConcept.Draw && meeting.Back.HasClip("RBDrawPassSet");
        if (draws && _current.Tick.Value > 2 && _current.Tick.Value < DrawTurnTick && meeting.Back.LayerClip != meeting.Taking)
        {
            Disguise(meeting);
        }

        if (!meeting.Started)
        {
            if (keeps || _current.Tick.Value > PlayDrill.ExchangeEndTick(_offense) + 20)
            {
                // They never met: he has kept it before there was anything to show.
                _meeting = null;
                return;
            }

            if (until > at || draws && _current.Tick.Value < DrawTurnTick || _current.Tick.Value < _snap.ArrivalTick + 3 || apart.Length() > 4.2f)
            {
                return;
            }

            meeting.Started = true;
            float seek = MathF.Max(0f, at - until);
            meeting.Passer.PlayLayer(meeting.Passing, LayerMask.Upper, seek, 0.12f, 0.2f);
            if (!draws)
            {
                meeting.Back.PlayLayer(meeting.Taking, LayerMask.Upper, seek, 0.12f, 0.2f);
            }
        }

        if (draws && meeting.Back.LayerClip != meeting.Taking && _current.Tick.Value >= DrawTurnTick)
        {
            // Not a moment before he has to: until then he is staying in to block.
            meeting.Back.PlayLayer(meeting.Taking, LayerMask.Upper, MathF.Max(0f, at - until), 0.14f, 0.2f);
        }

        float clock = meeting.Clock;
        if (keeps && ball.Value.Phase != BallPhase.Preparing || clock == float.MaxValue || meeting.Fake && clock >= at)
        {
            Pull(meeting, clock);
            return;
        }

        // Both clocks run to the same moment. If the back is held up they wait for him with the ball out.
        float left = at - clock;
        float rate = left < 0.03f ? 0.2f : Mathf.Clamp(left / MathF.Max(until, 1f / 60f), 0.45f, 1.7f);
        meeting.Passer.Layer?.SetSpeed(rate);
        if (meeting.Back.LayerClip == meeting.Taking && meeting.Back.Layer is { } arms)
        {
            arms.SetSpeed(rate * Mathf.Clamp(1f + (clock - arms.Time) * 6f, 0.6f, 1.5f));
        }

        meeting.Reach = Mathf.SmoothStep(at - HandsLead, at, clock) * (1f - Mathf.SmoothStep(0.95f, 1.35f, apart.Length()));
    }

    /// <summary>The ball is the back's from this tick.</summary>
    private void Give(Meeting meeting)
    {
        (meeting.Over, meeting.Given) = (true, true);
        float at = meeting.At;
        bool left = ExchangeMotion.LeadsLeft(meeting.Clips.Take);
        if (!meeting.Started)
        {
            meeting.Passer.PlayLayer(meeting.Clips.Give, LayerMask.Upper, at, 0.07f, 0.2f);
        }

        meeting.Passer.Layer?.JumpTo(at);
        meeting.Passer.Layer?.SetSpeed(1f);
        float traffic = PoseFor(_current, meeting.Back.PlayerId) is { } pose ? NearestOpponentMeters(pose) : 9f;
        bool crowded = traffic < 1.9f;
        // The same call meets on the same tick every time; how near the defense has come tells two of them apart.
        float roll = TackleSelection.Roll(TackleSelection.Seed(_current, meeting.Passer.PlayerId, meeting.Back.PlayerId), 97 + (int)(MathF.Min(traffic, 90f) * 20f));
        if (roll < (crowded ? 0.2f : 0.02f))
        {
            meeting.Back.PlayLayer("RBTakeBobble" + (left ? "Left" : ""), LayerMask.Upper, at, 0.05f, 0.2f);
        }
        else if (meeting.Back.LayerClip != meeting.Clips.Take)
        {
            meeting.Back.PlayLayer(meeting.Clips.Take, LayerMask.Upper, at, 0.06f, 0.2f);
        }

        meeting.Back.Layer?.JumpTo(at);
        meeting.Back.Layer?.SetSpeed(1f);
        if (meeting.Back.Hands is { } hands)
        {
            hands.LeftTuck = left;
        }

        _drawRunner = _offense?.Concept == PlayConcept.Draw && meeting.Back.HasClip("RBDrawAccelerate") ? meeting.Back : null;
    }

    /// <summary>He has kept it. Until now nobody could have told.</summary>
    private static void Pull(Meeting meeting, float clock)
    {
        meeting.Over = true;
        if (!meeting.Fake && clock < float.MaxValue)
        {
            meeting.Passer.PlayLayer(meeting.Clips.Pull, LayerMask.Upper, MathF.Max(clock, meeting.At - 0.04f), 0.05f, 0.2f);
            float arms = meeting.Back.LayerClip == meeting.Clips.Take ? meeting.Back.Layer!.Time : clock;
            meeting.Back.PlayLayer(meeting.Clips.Bluff, LayerMask.Upper, MathF.Max(arms, meeting.At - 0.04f), 0.05f, 0.2f);
        }

        meeting.Passer.Layer?.SetSpeed(1f);
        meeting.Back.Layer?.SetSpeed(1f);
    }

    private void EndMeeting(Meeting meeting)
    {
        meeting.Passer.Hands?.SetMesh(null, 0f);
        _meeting = null;
    }

    /// <summary>Per frame: brings the ball the quarterback is holding out to where the back's arms are open.</summary>
    private void PresentExchange()
    {
        if (_meeting is { } meeting && meeting.Passer.Hands is { } giver && meeting.Back.Hands is { } taker)
        {
            float weight = meeting.Over ? meeting.Reach * (1f - Mathf.SmoothStep(meeting.At, meeting.At + 0.09f, meeting.Clock)) : meeting.Reach;
            giver.SetMesh(weight > 0.01f ? taker.Palm(true).Lerp(taker.Palm(false), 0.5f) : null, weight);
        }

        if (_current.Passing?.Ball.Owner is { } owner && ActorFor(owner) is { Hands: { } hands } runner && _qb?.Actor != runner)
        {
            hands.Authored = runner.Holding;
        }
    }

    // --- Pitches ----------------------------------------------------------------------------------------------------

    private bool Pitching => _offense is { } call && BallExchange.Pitches(call);

    private void BeginPitch(Passer man, PlayerSnapshot pose, Vector3 velocity)
    {
        if (_offense is not { } call || _current.Passing is not { ScheduledTransitionTick: { } release } ||
            PoseFor(_current, new PlayerId(BallExchange.BackSlot(call) + 1)) is not { } back)
        {
            return;
        }

        Vector3 from = man.Actor.Root.GlobalPosition;
        float window = (release.Value - _current.Tick.Value) / (float)_tickRate;
        man.Aim = PracticeField.Point(back.PositionMeters) + PracticeField.Point(back.VelocityMetersPerSecond) * (window + 0.35f);
        Vector3 lane = TackleSelection.Flat(man.Aim.Value - from);
        float speed = velocity.Length();
        (string clip, bool running) = ExchangeMotion.Pitch(lane.Length(), speed, speed > 0.5f ? TackleSelection.SignedAngle(velocity, lane) : 0f, hit: false);
        (man.Throw, man.Moving, man.ReleaseTick, man.Started, man.Pitched) = (clip, running, release.Value, false, true);
        Enter(man, Pocket.Throw);
    }
}

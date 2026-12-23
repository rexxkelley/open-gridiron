// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// What a live kick adds to an ordinary play: the man under it, who watches it down, signals or lets it go and takes it at
/// the moment the simulation gives it to him, and the men who snap, hold and kick it.
/// </summary>
internal sealed partial class ContactView
{
    /// <summary>The kick being played, set before each tick is committed; null on a play from scrimmage.</summary>
    internal KickLiveSnapshot? Kick { get; set; }

    private Fielder _fielder;

    private enum Fielding { Watching, Signaling, Waving, LettingGo, Avoiding }

    private struct Fielder
    {
        public Fielding Doing;
        public string? Layer;
        public float Age;
        public bool Called;
        public string? Posture;
    }

    private void ResetKick()
    {
        Kick = null;
        (_fielder, _unit) = (default, default);
    }

    private void UpdateKick()
    {
        if (Kick is not { } kick)
        {
            return;
        }

        UpdateOperation(kick);
        UpdateKickHands(kick);
        UpdateFielder(kick);
    }

    /// <summary>The catch system's view of a kick: only the man it is for, at the spot and tick the simulation expects.</summary>
    private void AnticipateKick(KickLiveSnapshot kick)
    {
        if (kick.Fielding is not { } fielding || kick.Phase != KickLivePhase.Flight || ActorFor(fielding.Returner) is not { } man ||
            man.OnGround || man.InTackle || Muffing(kick, fielding) || PoseFor(_current, fielding.Returner) is not { } pose ||
            KickArrival(kick, fielding, pose) is not { } arrival)
        {
            if (kick.Fielding is { } idle && ReceptionOf(idle.Returner) is { Started: false } unused)
            {
                _receptions.Remove(unused);
            }

            return;
        }

        Reception? reception = ReceptionOf(fielding.Returner);
        if (reception is { Since: >= 0f })
        {
            return;
        }

        if (reception is null)
        {
            reception = new Reception(man, defends: false);
            _receptions.Add(reception);
        }

        Track(reception, arrival, pose, 0f, null);
    }

    /// <summary>He has just had it in his hands and does not know yet where it went.</summary>
    private static bool Muffing(KickLiveSnapshot kick, KickFieldingSnapshot fielding) =>
        fielding.MuffedBy == fielding.Returner && fielding.MuffedTick is { } muffed && kick.Players.Tick.Value - muffed.Value < 24;

    /// <summary>A ball falling fifty feet is not stopped where it is caught: his arms go down with it, and in to his belly.</summary>
    private static Vector3 KickGive(Reception reception)
    {
        float into = Mathf.SmoothStep(0f, 0.16f, MathF.Max(0f, reception.Since));
        Vector3 hands = TackleSelection.Flat(reception.Offset);
        float low = MathF.Min(0f, 0.92f - reception.Offset.Y);
        return new Vector3(0f, MathF.Max(low, -0.30f) * into, 0f) - hands * (0.35f * into);
    }

    private BallArrival? KickArrival(KickLiveSnapshot kick, KickFieldingSnapshot fielding, PlayerSnapshot pose)
    {
        Vector3 run = PracticeField.Point(pose.VelocityMetersPerSecond), feet = PracticeField.Point(pose.PositionMeters);
        Vector3 velocity = PracticeField.Point(kick.Ball.VelocityMetersPerSecond), ball = PracticeField.Point(kick.Ball.PositionMeters);
        if (kick.Ball.InFlight)
        {
            float seconds = fielding.TicksToBall * LineTick;
            if (fielding.Plan is not (KickFieldingPlan.Field or KickFieldingPlan.FairCatch) || seconds > 0.95f)
            {
                return null;
            }

            Vector3 spot = PracticeField.Point(fielding.SpotMeters);
            if (seconds > 0.45f)
            {
                // Where he is making for: under it, and a hand's breadth behind.
                Vector3 behind = TackleSelection.Flat(velocity) is var way && way.LengthSquared() > 0.1f ? way.Normalized() * 0.3f : Vector3.Zero;
                return new BallArrival(seconds, spot, velocity + Vector3.Down * (9.8f * seconds), (spot + behind) with { Y = feet.Y }, run);
            }

            // Where he will really be: the first moment it is low enough for him and near enough, which for a man who is late
            // is at his knees. If there is none he is not going to get there, and plays the bounce.
            Vector3 bend = seconds > 0.02f ? (spot - ball - velocity * seconds) * (2f / (seconds * seconds)) : Vector3.Down * 9.8f;
            for (float t = 0f; t < seconds + 0.2f; t += LineTick)
            {
                Vector3 at0 = ball + velocity * t + bend * (0.5f * t * t), speed = velocity + bend * t;
                float flat = new Vector2(speed.X, speed.Z).Length();
                if (at0.Y >= 0.3f && (at0.Y <= 1.2f || at0.Y <= 2.1f && flat > 1.4f * MathF.Abs(speed.Y)) &&
                    TackleSelection.Flat(at0 - feet - run * t).Length() < 1.15f)
                {
                    return new BallArrival(t, at0, speed, feet + run * t, run);
                }
            }

            return null;
        }

        if (fielding.Plan != KickFieldingPlan.PickUp)
        {
            return null;
        }

        // On the ground: until he is close enough to bend for it.
        Vector3 gap = TackleSelection.Flat(ball - feet);
        float closing = -(velocity - run).Dot(gap) / MathF.Max(0.1f, gap.Length());
        float until = MathF.Max(0f, gap.Length() - 0.55f) / MathF.Max(1.2f, closing);
        if (ball.Y > 1f)
        {
            // Still over his head: it has to come down first.
            until = MathF.Max(until, (velocity.Y + MathF.Sqrt(velocity.Y * velocity.Y + 19.6f * (ball.Y - 0.9f))) / 9.8f);
        }

        if (until > 0.7f)
        {
            return null;
        }

        float drop = velocity.Y * until - 4.9f * until * until;
        Vector3 at = ball + TackleSelection.Flat(velocity) * until;
        at.Y = MathF.Max(0.09f, ball.Y > 0.12f ? ball.Y + drop : ball.Y);
        return new BallArrival(until, at, velocity, feet + run * until, run);
    }

    private CatchPlan PlanKick(in CatchFacts facts) => Kick is { Ball.InFlight: false } ? KickMotion.PickUp(facts)
        : KickMotion.Catch(facts, Kick?.Fielding?.Plan == KickFieldingPlan.FairCatch);

    /// <summary>What he does with himself until he reaches for it.</summary>
    private void UpdateFielder(KickLiveSnapshot kick)
    {
        if (kick.Fielding is not { } fielding || ActorFor(fielding.Returner) is not { } man ||
            PoseFor(_current, fielding.Returner) is not { } pose)
        {
            return;
        }

        _fielder.Age += LineTick;
        if (kick.Phase != KickLivePhase.Flight || man.InTackle || man.OnGround || ReceptionOf(fielding.Returner) is { Started: true })
        {
            // From here he belongs to the catch, and then to whatever ball carriers do.
            Release(ref _fielder, man, keepLayer: true);
            if (kick.Phase == KickLivePhase.Return && man.LayerClip is "ReturnScoopGround" or "ReturnCatchBounce" &&
                man.Layer!.Time > ClipMarkers.Seconds(man.LayerClip, "Catch") + 0.25f)
            {
                // He has it, and nobody would call it carried yet.
                man.PlayLayer("ReturnSecureBall", LayerMask.Upper, 0f, 0.14f, 0.2f);
            }

            if (kick.Phase == KickLivePhase.Dead && kick.Outcome?.ResultKind == KickResultKind.FairCatch && ReceptionOf(fielding.Returner) is null &&
                man.LayerClip is null && _fielder.Doing != Fielding.Waving)
            {
                (_fielder.Doing, _fielder.Layer) = (Fielding.Waving, "ReturnFairCatchRecovery");
                man.PlayLayer("ReturnFairCatchRecovery", LayerMask.Upper, 0f, 0.15f, 0.3f);
            }

            return;
        }

        Vector3 velocity = VelocityOf(_current, fielding.Returner), forward = man.Root.GlobalBasis.Z.Normalized();
        Vector3 toBall = TackleSelection.Flat(PracticeField.Point(kick.Ball.PositionMeters) - man.Root.GlobalPosition);
        float speed = velocity.Length(), seconds = fielding.TicksToBall * LineTick;
        float bearing = toBall.Length() > 1.5f ? TackleSelection.SignedAngle(forward, toBall) : 0f;
        if (fielding.SignalTick is { } signal && kick.Ball.InFlight && _fielder.Doing != Fielding.Signaling)
        {
            // The arm goes up the tick he signals, and is down again in time to catch it.
            (_fielder.Doing, _fielder.Age) = (Fielding.Signaling, 0f);
            string wave = TackleSelection.Roll(TackleSelection.Seed(_current, man.PlayerId, man.PlayerId), 71) < 0.5f && signal.Value > 0
                ? "ReturnFairCatchSignalLeft" : "ReturnFairCatchSignalRight";
            float window = MathF.Max(0.3f, seconds - KickMotion.Catch(new CatchFacts(new Vector3(0, 1.1f, 0.3f), Vector3.Down * 15f, 0f, 9f, false, 9f, null, 0f), fair: true).Contact);
            Layer(ref _fielder, man, wave, 0.10f, Mathf.Clamp(ClipMarkers.Seconds(wave, "Down", 1f) / window, 0.8f, 1.9f));
        }

        if (_fielder.Doing == Fielding.Signaling)
        {
            Posture(ref _fielder, man, speed < KickMotion.StepSpeed ? "ReturnFairCatchSettle" : null, 1f);
            return;
        }

        bool letsGo = fielding.Plan == KickFieldingPlan.LetGo;
        if (letsGo && !kick.Ball.InFlight && toBall.Length() < 5f)
        {
            if (_fielder.Doing != Fielding.Avoiding)
            {
                (_fielder.Doing, _fielder.Age) = (Fielding.Avoiding, 0f);
                Layer(ref _fielder, man, bearing > 0f ? "ReturnAvoidRollingBallLeft" : "ReturnAvoidRollingBall", 0.12f, 1f);
            }

            Posture(ref _fielder, man, speed < KickMotion.StepSpeed ? "ReturnerAvoidBall" : null, 1f);
            return;
        }

        if (letsGo && kick.Ball.InFlight && seconds < 1.3f)
        {
            if (_fielder.Doing != Fielding.LettingGo)
            {
                (_fielder.Doing, _fielder.Age) = (Fielding.LettingGo, 0f);
                Layer(ref _fielder, man, "ReturnLetBallGo", 0.14f, 1f);
            }

            Posture(ref _fielder, man, speed < KickMotion.StepSpeed ? "ReturnerReady" : null, 1f);
            return;
        }

        if (!_fielder.Called && !letsGo && kick.Ball.InFlight && seconds is > 0.8f and < 1.9f && TeammateNear(pose, 16f))
        {
            // It is his: he sweeps the others off it.
            _fielder.Called = true;
            Layer(ref _fielder, man, "ReturnerCallOff", 0.12f, 1f);
        }

        float ahead = speed > 0.3f ? velocity.Dot(forward) / speed : 1f, across = speed > 0.3f ? velocity.Dot(Vector3.Up.Cross(forward)) / speed : 0f;
        string watch = KickMotion.Track(seconds, speed, bearing, ahead, across);
        if (speed < KickMotion.StepSpeed)
        {
            Posture(ref _fielder, man, watch, 1f);
            if (_fielder.Layer is { } running && running.StartsWith("ReturnerTrack", StringComparison.Ordinal))
            {
                man.StopLayer(0.16f);
                _fielder.Layer = null;
            }
        }
        else
        {
            // His legs run; the rest of him watches the ball.
            Posture(ref _fielder, man, null, 1f);
            string over = bearing > 0.45f ? "ReturnerTrackLeft" : bearing < -0.45f ? "ReturnerTrackRight" : "ReturnerTrackHigh";
            if (man.LayerClip is null || man.LayerClip != over && man.LayerClip.StartsWith("ReturnerTrack", StringComparison.Ordinal) && _fielder.Age > 0.35f)
            {
                _fielder.Age = 0f;
                Layer(ref _fielder, man, over, 0.18f, 1f);
            }
        }
    }

    private static void Layer(ref Fielder fielder, ContactActor man, string clip, float blend, float speed)
    {
        fielder.Layer = clip;
        man.PlayLayer(clip, LayerMask.Upper, 0f, blend, 0.2f, speed);
    }

    private static void Posture(ref Fielder fielder, ContactActor man, string? clip, float speed)
    {
        fielder.Posture = clip;
        man.SetLinePose(clip is null ? null : new LinePose(clip, speed, FootworkStyle.Fielder));
    }

    private static void Release(ref Fielder fielder, ContactActor man, bool keepLayer)
    {
        if (fielder.Posture is not null)
        {
            fielder.Posture = null;
            man.SetLinePose(null);
        }

        if (!keepLayer && fielder.Layer is not null)
        {
            man.StopLayer(0.15f);
        }
    }

    private bool TeammateNear(PlayerSnapshot self, float metres)
    {
        foreach (PlayerSnapshot other in _current.Players)
        {
            if (other.TeamId == self.TeamId && other.PlayerId != self.PlayerId &&
                System.Numerics.Vector3.DistanceSquared(other.PositionMeters, self.PositionMeters) < metres * metres)
            {
                return true;
            }
        }

        return false;
    }
}

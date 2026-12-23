// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;

namespace OpenGridiron.Client;

/// <summary>
/// What a reception or a play on the ball looks like is chosen from. Everything is in the man's own frame at the moment
/// the ball gets there (+X his left, +Y up, +Z ahead), in metres on a 1.914 m athlete.
/// </summary>
/// <param name="Ball">Where his hands will meet the ball, from his feet.</param>
/// <param name="Incoming">Ball velocity relative to him.</param>
/// <param name="Sideline">Metres from his feet to the nearest sideline; negative once he is past it.</param>
/// <param name="SidelineLeft">The nearest sideline is on his left.</param>
/// <param name="Opponent">Metres to the nearest opponent.</param>
/// <param name="Stretch">How much of a lay-out the ball needs, when a lay-out would get there.</param>
internal readonly record struct CatchFacts(Vector3 Ball, Vector3 Incoming, float Speed, float Sideline, bool SidelineLeft,
    float Opponent, float? Stretch, float Roll)
{
    public float Reach => new Vector2(Ball.X, Ball.Z).Length();

    /// <summary>Where the ball comes from: 0 ahead of him, positive on his left, ±π behind.</summary>
    public float From => Mathf.Atan2(-Incoming.X, -Incoming.Z);
}

/// <summary>A ball and a man at the moment the simulation rules on the catch, in world axes.</summary>
internal readonly record struct BallArrival(float Seconds, Vector3 Ball, Vector3 Velocity, Vector3 Feet, Vector3 Run);

/// <summary>What one man will do about the ball.</summary>
/// <param name="Contact">Clip time at which the hands are on the ball.</param>
/// <param name="FullBody">The clip owns the legs too; otherwise he keeps running under it.</param>
/// <param name="Right">The right hand goes to the ball.</param>
/// <param name="Left">The left hand goes to the ball.</param>
/// <param name="Hands">Where the clip has the ball at contact, for a full-body clip to be moved onto the real one.</param>
internal readonly record struct CatchPlan(string Clip, float Contact, bool FullBody, bool Right, bool Left, Vector3 Hands)
{
    public bool OneHand => Right != Left;
    public bool Dive => Clip.StartsWith("CatchDive", StringComparison.Ordinal);
}

/// <summary>Deterministic choice of a receiving or pass-defence clip. Reads committed facts and never decides an outcome.</summary>
internal static class CatchSelection
{
    // The authored contact frames of receiving.py at 60 fps.
    private const float RunContact = 20f / 60f;
    private const float SwatContact = 16f / 60f;
    // The sim's own running reach (CatchAttributes.ReachMeters); past it only a lay-out or a miss is left.
    public const float RunningReach = 0.98f;

    public static CatchPlan Receive(in CatchFacts f)
    {
        Vector3 ball = f.Ball;
        float from = f.From;
        bool behind = MathF.Abs(from) > 1.95f && f.Speed > 2.2f;
        bool left = MathF.Abs(ball.X) > 0.07f ? ball.X > 0f : from > 0f;
        if (f.Reach > RunningReach)
        {
            if (f.Stretch is not null)
            {
                return MathF.Abs(Mathf.Atan2(ball.X, ball.Z)) > 0.5f
                    ? Whole("CatchDiveSide", left, 22, new Vector3(-1.01f, 0.86f, 0.63f))
                    : new CatchPlan("CatchDive", 22f / 60f, true, true, true, new Vector3(0f, 0.86f, 1.335f));
            }

            return ball.Z > 0.3f ? new CatchPlan("CatchReachMiss", 18f / 60f, false, false, false, default)
                : new CatchPlan(Sided("CatchBehindMiss", left), 18f / 60f, false, false, false, default);
        }

        if (ball.Y > 2.12f || ball.Y > 1.88f && f.Opponent < 1.25f)
        {
            return f.Speed > 2.6f ? Whole("CatchJumpRun", f.Roll < 0.5f, 25, new Vector3(0f, 2.40f, 0.365f))
                : new CatchPlan("CatchJump", 28f / 60f, true, true, true, new Vector3(0f, 2.46f, 0.33f));
        }

        // Only when the ball is out over the line, or he is about to be: his feet are what keep it a catch.
        if (f.Sideline < 1.15f && ball.Y > 0.7f && (f.SidelineLeft ? ball.X : -ball.X) > -0.3f)
        {
            return Whole("CatchToeTap", f.SidelineLeft, 22, new Vector3(-0.71f, 1.33f, 0.36f));
        }

        if (behind)
        {
            // Over the shoulder it is coming from; dead behind him, the side it will end up on.
            bool over = MathF.Abs(from) < 2.95f ? from > 0f : left;
            return Stride(ball.Y > 1.68f ? "CatchOverShoulderDeep" : "CatchOverShoulder", over);
        }

        if (ball.Y < 0.95f)
        {
            return new CatchPlan("CatchLowRun", RunContact, false, true, true, default);
        }

        if (MathF.Abs(ball.X) > 0.60f)
        {
            return new CatchPlan(Sided("CatchOneHand", left), RunContact, false, !left, left, default);
        }

        if (ball.Z < -0.12f && f.Speed > 2f)
        {
            return MathF.Abs(from) > 1f ? Stride("CatchBackShoulder", from > 0f) : Stride("CatchBehind", left);
        }

        return ball.Y > 1.70f ? new CatchPlan("CatchHighRun", RunContact, false, true, true, default)
            : MathF.Abs(from) > 0.85f ? Stride("CatchAcross", from > 0f)
            : new CatchPlan("CatchChest", RunContact, false, true, true, default);
    }

    /// <param name="first">He is closer to the ball than the man it was thrown to.</param>
    public static CatchPlan Defend(in CatchFacts f, bool first)
    {
        float from = f.From;
        bool left = MathF.Abs(f.Ball.X) > 0.07f ? f.Ball.X > 0f : from > 0f;
        if (first && MathF.Abs(from) < 1.35f && f.Reach < 0.75f && f.Ball.Y is > 0.8f and < 2.3f)
        {
            return Receive(f);
        }

        if (f.Ball.Y > 2.05f && f.Reach < 0.9f)
        {
            return HandsUp;
        }

        if (f.Ball.Y < 0.95f)
        {
            return Swat("BreakupLow", left);
        }

        return MathF.Abs(from) > 1.95f ? Swat("BreakupTrail", left)
            : f.Roll < 0.35f && f.Reach < 0.6f ? new CatchPlan("BreakupThrough", SwatContact, false, true, true, default)
            : Swat("BreakupSwipe", left);
    }

    /// <summary>Straight up at a ball going over him.</summary>
    public static readonly CatchPlan HandsUp = new(ContactAnimationPlan.PassBreakup, ContactAnimationPlan.PassBreakupSwatSeconds,
        true, true, false, default);

    /// <summary>A ball at the end of his reach, ahead of a running man, takes him off his feet.</summary>
    public static bool LaysOutToDeflect(Vector3 ball, float speed) =>
        speed > 3.2f && ball.Z > 0.55f && new Vector2(ball.X, ball.Z).Length() > 0.7f && ball.Y < 1.9f;

    /// <summary>The ball was in his hands and he lost it.</summary>
    public static string Drop(float ballHeight, bool hit) => hit ? "CatchDislodged"
        : ballHeight > 1.75f ? "CatchDropHigh" : ballHeight < 0.95f ? "CatchDropLow" : "CatchDropChest";

    // The simulation gives him the ball once it is this close to the middle of him, or as close as it will come.
    private const float AwardedMeters = 0.35f;
    private const float Gravity = 9.80665f;

    /// <summary>
    /// When the simulation will rule on a ball for a man who keeps his course: seconds from now, and both positions then.
    /// </summary>
    public static BallArrival? Arrival(BallSnapshot ball, PlayerSnapshot man, float height, float horizon = 0.95f)
    {
        const float step = 1f / 60f;
        float top = height + 0.78f, best = float.MaxValue, time = -1f;
        for (float t = 0f; t <= horizon; t += step)
        {
            BallArrival at = At(ball, man, t);
            if (at.Ball.Y < 0.18f)
            {
                break;
            }

            float distance = TackleSelection.Flat(at.Ball - at.Feet).Length();
            if (at.Ball.Y > top || distance >= best)
            {
                continue;
            }

            (best, time) = (distance, t);
            if (distance <= AwardedMeters)
            {
                break;
            }
        }

        return time < 0f || time >= horizon - step ? null : At(ball, man, time);
    }

    /// <summary>The moment a lay-out is judged: the falling ball at his waist.</summary>
    public static (BallArrival Arrival, float Stretch)? LayOut(BallSnapshot ball, PlayerSnapshot man, float reach)
    {
        float drop = ball.PositionMeters.Z - LayoutCatch.LayoutHeightMeters, up = ball.VelocityMetersPerSecond.Z;
        if (drop <= 0f)
        {
            return null;
        }

        float time = (up + MathF.Sqrt(up * up + 2f * Gravity * drop)) / Gravity;
        System.Numerics.Vector3 there = ball.PositionMeters + ball.VelocityMetersPerSecond * time;
        return time < 1f && LayoutCatch.Stretch(there, man.PositionMeters + man.VelocityMetersPerSecond * time,
            man.VelocityMetersPerSecond, reach) is { } stretch ? (At(ball, man, time), stretch) : null;
    }

    private static BallArrival At(BallSnapshot ball, PlayerSnapshot man, float time)
    {
        Vector3 speed = PracticeField.Point(ball.VelocityMetersPerSecond), run = PracticeField.Point(man.VelocityMetersPerSecond);
        return new BallArrival(time,
            PracticeField.Point(ball.PositionMeters) + speed * time + Vector3.Down * (0.5f * Gravity * time * time),
            speed + Vector3.Down * (Gravity * time), PracticeField.Point(man.PositionMeters) + run * time, run);
    }

    /// <summary>
    /// The ball is given to him before it can be in his hands. How much longer it flies, relative to him, until it is
    /// where a man would take it: out in front of his chest. With somebody on him he goes and gets it instead.
    /// </summary>
    public static (float Late, Vector3 Spot) Hands(Vector3 ball, Vector3 incoming, bool contested)
    {
        float best = float.MaxValue, late = 0f;
        Vector3 spot = ball;
        for (float s = 0f; s <= 0.17f; s += 1f / 60f)
        {
            Vector3 at = ball + incoming * s + Vector3.Down * (0.5f * Gravity * s * s);
            float cost = MathF.Abs(at.Z - 0.38f) + 1.2f * MathF.Max(0f, at.Y - (contested ? 2.3f : 1.62f)) +
                1.2f * MathF.Max(0f, 1.05f - at.Y) + (contested ? 6f : 0.9f) * s;
            if (cost < best)
            {
                (best, late, spot) = (cost, s, at);
            }
        }

        return (late, spot);
    }

    private static string Sided(string clip, bool left) => left ? clip + "Left" : clip;

    private static CatchPlan Stride(string clip, bool left) => new(Sided(clip, left), RunContact, false, true, true, default);

    private static CatchPlan Swat(string clip, bool left) => new(Sided(clip, left), SwatContact, false, !left, left, default);

    private static CatchPlan Whole(string clip, bool left, int frame, Vector3 hands) =>
        new(Sided(clip, left), frame / 60f, true, true, true, left ? hands with { X = -hands.X } : hands);
}

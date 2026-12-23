// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>Where the two men are to each other when the ball gets there.</summary>
internal enum ContestKind
{
    /// <summary>Running side by side.</summary>
    Side,

    /// <summary>The defender is deeper, running with his back to him.</summary>
    Over,

    /// <summary>The defender is on his back.</summary>
    Rear,

    /// <summary>The defender is driving on the ball from in front.</summary>
    Front,

    /// <summary>The receiver has stopped and turned; the defender is running by.</summary>
    BackShoulder,

    /// <summary>The receiver is reaching out over the boundary, the defender inside him.</summary>
    Sideline,

    /// <summary>Both leave the ground.</summary>
    High,

    /// <summary>Both leave the ground, and one of them into the other.</summary>
    Midair
}

/// <summary>Both halves of one contest (paired.py). They share a clock: each has its own hand on the ball at its own Contact.</summary>
/// <param name="Left">The defender is on the receiver's right, so both halves are the mirror image.</param>
internal readonly record struct ContestPlan(ContestKind Kind, bool Left, CatchPlan Receiver, CatchPlan Defender);

/// <summary>Deterministic choice of a clip pair for two men and one ball. Reads committed facts; the simulation rules on the ball.</summary>
internal static class CatchContest
{
    private const float RunContact = 20f / 60f;
    private const float JumpContact = 28f / 60f;
    private const float ReachMeters = 1.35f;
    private const float LeapMeters = 1.55f;

    /// <summary>
    /// Everything is in the receiver's frame when the ball arrives (+X his left, +Z ahead), on a 1.914 m athlete.
    /// </summary>
    /// <param name="alone">What he would do with nobody there.</param>
    /// <param name="other">From his feet to the defender's.</param>
    /// <param name="turn">The way the defender is running, from the way he is; positive to his left.</param>
    /// <param name="closing">The defender's velocity relative to his.</param>
    public static ContestPlan? Choose(in CatchFacts facts, CatchPlan alone, Vector3 other, float turn, Vector3 closing)
    {
        float apart = new Vector2(other.X, other.Z).Length();
        bool leaps = alone.Clip.StartsWith("CatchJump", StringComparison.Ordinal);
        if (apart > (leaps ? LeapMeters : ReachMeters) || alone.Dive || alone is { Left: false, Right: false })
        {
            return null;
        }

        bool left = other.X < 0f;
        float across = MathF.Abs(other.X), facing = MathF.Abs(turn);
        float into = apart > 0.05f ? -(closing.X * other.X + closing.Z * other.Z) / apart : 0f;
        if (leaps)
        {
            // They have both settled under it by now. Shoulder to shoulder there is no room for two, and their bodies meet up there.
            return facing > 1.9f ? null : Leap(across > 0.42f && apart < 0.95f || into > 1.2f && across > 0.3f ? ContestKind.Midair : ContestKind.High, left);
        }

        if (alone.Clip.StartsWith("CatchToeTap", StringComparison.Ordinal))
        {
            // Over the line on his right with the defender on his left, or the other way round.
            bool mirrored = alone.Clip.EndsWith("Left", StringComparison.Ordinal);
            return facing > 1.3f || left != mirrored ? null : With(ContestKind.Sideline, mirrored, alone, 22f / 60f);
        }

        if (alone.Clip.StartsWith("CatchBackShoulder", StringComparison.Ordinal))
        {
            return facing > 1.3f ? null : With(ContestKind.BackShoulder, alone.Clip.EndsWith("Left", StringComparison.Ordinal), alone, RunContact);
        }

        // Coming across him: he takes it out of the way he is running, and the hands arrive from in front.
        bool crosses = facing is > 1.25f and <= 2.2f;
        left = crosses ? turn > 0f : left;
        ContestKind? kind = crosses ? ContestKind.Front : facing > 2.2f ? other.Z > 0.15f ? ContestKind.Front : null
            : other.Z > 0.42f && across < 0.62f ? ContestKind.Over
            : other.Z < -0.35f && across < 0.58f ? ContestKind.Rear
            : across > 0.3f ? ContestKind.Side
            : null;
        if (kind is not { } chosen)
        {
            return null;
        }

        // Hands go where the ball is; a ball the pair was not written for is taken the way he would take it alone.
        bool written = facts.Ball.Y is > 1.04f and < 1.86f && MathF.Abs(facts.Ball.X) < 0.5f && facts.Ball.Z > 0.05f && !alone.FullBody;
        return With(chosen, left, written ? new CatchPlan(Sided($"Contest{(crosses ? ContestKind.Side : chosen)}Receiver", left), RunContact, false, true, true, default) : alone, RunContact);
    }

    /// <summary>He has a man arriving on top of the ball: takes it folded up.</summary>
    public static CatchPlan Brace(bool left) => new(Sided("ContestBrace", left), RunContact, false, true, true, default);

    /// <summary>The defender comes down with it.</summary>
    public static CatchPlan Pick(ContestPlan plan) => plan.Kind is ContestKind.High or ContestKind.Midair ? Leap(ContestKind.High, !plan.Left).Receiver
        : new CatchPlan(Sided("ContestPick", LeadsLeft(plan)), 0f, false, true, true, default);

    public static string Lost(ContestPlan plan) => Sided("ContestLost", plan.Left);

    public static string Beaten(ContestPlan plan) => Sided("ContestBeaten", LeadsLeft(plan));

    /// <summary>Whose arm it is: the right one in the base clips, except for the man who has to turn round for it.</summary>
    private static bool LeadsLeft(ContestPlan plan) => plan.Defender is { Left: true, Right: false } || plan.Defender.OneHand is false && plan.Left;

    /// <summary>Where the defender was written to be, from the receiver, for the lab.</summary>
    public static (Vector3 Place, float Turn) Written(ContestKind kind) => kind switch
    {
        ContestKind.Side => (new Vector3(0.70f, 0f, 0.04f), 0f),
        ContestKind.Over => (new Vector3(0.06f, 0f, 0.80f), 0f),
        ContestKind.Rear => (new Vector3(0.08f, 0f, -0.66f), 0f),
        ContestKind.Front => (new Vector3(0.26f, 0f, 0.90f), Mathf.Pi),
        ContestKind.BackShoulder => (new Vector3(0.10f, 0f, 0.85f), 0f),
        ContestKind.Sideline => (new Vector3(0.72f, 0f, 0f), 0f),
        ContestKind.High => (new Vector3(0.60f, 0f, -0.06f), 0f),
        _ => (new Vector3(0.80f, 0f, 0.10f), Mathf.DegToRad(-34f))
    };

    private static ContestPlan With(ContestKind kind, bool left, CatchPlan receiver, float contact)
    {
        string name = kind == ContestKind.BackShoulder ? "ContestBackDefender" : $"Contest{kind}Defender";
        // Over the top he turns to his left for it and sends that arm; from in front both go in.
        bool lefts = kind == ContestKind.Front || (kind == ContestKind.Over) != left, rights = kind == ContestKind.Front || !lefts;
        return new ContestPlan(kind, left, receiver, new CatchPlan(Sided(name, left), contact, false, rights, lefts, default));
    }

    private static ContestPlan Leap(ContestKind kind, bool left)
    {
        (Vector3 his, Vector3 other) = kind == ContestKind.High
            ? (new Vector3(-0.035f, 2.45f, 0.33f), new Vector3(-0.54f, 2.44f, 0.40f))
            : (new Vector3(0f, 2.45f, 0.33f), new Vector3(-0.47f, 2.34f, 0.63f));
        Vector3 Mirror(Vector3 hands) => left ? hands with { X = -hands.X } : hands;
        return new ContestPlan(kind, left, new CatchPlan(Sided($"Contest{kind}Receiver", left), JumpContact, true, true, true, Mirror(his)),
            new CatchPlan(Sided($"Contest{kind}Defender", left), JumpContact, true, !left, left, Mirror(other)));
    }

    private static string Sided(string clip, bool left) => left ? clip + "Left" : clip;
}

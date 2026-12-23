// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;

namespace OpenGridiron.Client;

/// <summary>What a throw looks like from the outside, on the tick he starts it.</summary>
/// <param name="Range">Metres to where the ball is going.</param>
/// <param name="Target">False when nobody is there: he is throwing it away.</param>
/// <param name="Rush">Metres to the nearest man coming for him.</param>
/// <param name="RushAhead">That man is in front of him, in the way of the arm.</param>
/// <param name="Climb">Metres a second he is moving toward the line; negative is giving ground.</param>
/// <param name="Travel">Metres a second he is moving at all.</param>
/// <param name="Across">Where he is going against where he is throwing, radians to his left.</param>
/// <param name="Behind">The ball is not crossing the line.</param>
/// <param name="Settled">Seconds he has been standing in the pocket.</param>
internal readonly record struct ThrowLook(float Range, PassStyle Style, bool Target, float Rush, bool RushAhead,
    float Climb, float Travel, float Across, bool Behind, float Settled);

/// <summary>Which delivery fits a throw. Pure: the same throw always gets the same one, varied only by the play's own roll.</summary>
internal static class QuarterbackMotion
{
    /// <summary>Above this he throws off moving legs.</summary>
    public const float MovingSpeed = 1.6f;

    // Set from what the pocket gives him: a throw in eight is made with a man inside the first, one in four inside the second.
    private const float PressedMeters = 2.9f;
    private const float CrowdedMeters = 4.2f;

    /// <param name="roll">0..1, fixed for this throw.</param>
    public static string Throw(in ThrowLook look, bool leftHanded, float roll)
    {
        if (look.Travel >= MovingSpeed)
        {
            // As a right-hander: positive is a throw to the left of the way he is running, which is his arm's side of it.
            float turn = leftHanded ? -look.Across : look.Across;
            return !look.Target || MathF.Abs(turn) < 0.55f ? "QBThrowOnTheRun" : turn > 0f ? "QBThrowRollout" : "QBThrowAcrossBody";
        }

        if (!look.Target)
        {
            return "QBThrowAway";
        }

        if (look.Rush < PressedMeters)
        {
            return look.Range < 6f && look.RushAhead && roll < 0.45f ? "QBThrowShovel"
                : look.Climb < -0.5f ? "QBThrowFallAway"
                : look.RushAhead && look.Range > 9f ? "QBThrowBackFoot"
                : "QBThrowPressure";
        }

        if (look.Behind)
        {
            return look.Range < 4.5f ? "QBThrowShovel" : "QBThrowScreen";
        }

        if (look.Range > 34f)
        {
            return "QBThrowDeep";
        }

        if (look.Style == PassStyle.Lob)
        {
            return look.Range > 27f ? "QBThrowDeep" : "QBThrowLob";
        }

        if (look.Climb > 0.55f && look.Range > 7f)
        {
            return "QBThrowStepUp";
        }

        if (look.Range < 13f)
        {
            // Bodies in front of him: round them rather than over them.
            return look.RushAhead && look.Rush < CrowdedMeters && roll < 0.6f ? "QBThrowLowSlot" : "QBThrowQuick";
        }

        if (look.Style == PassStyle.Bullet)
        {
            return look.RushAhead && look.Rush < CrowdedMeters && roll < 0.5f ? "QBThrowSidearm"
                : look.Range > 27f ? "QBThrowIntermediate"
                : look.Range < 18f && roll < 0.5f ? "QBThrowShort"
                : "QBThrowBullet";
        }

        return look.Range > 24f ? "QBThrowIntermediate"
            : look.Settled > 0.7f && roll < 0.45f ? "QBThrowHitch"
            : look.Range > 18f ? roll < 0.6f ? "QBThrowTouch" : "QBThrowIntermediate"
            : "QBThrowShort";
    }

    /// <summary>
    /// Where in the clip to start and how fast to play it so the ball is let go <paramref name="window"/> seconds from
    /// now; a null when there is time to wait before starting at all.
    /// </summary>
    public static (float Seek, float Speed)? Timing(string clip, float window)
    {
        const float hurried = 1.55f;
        float release = ClipMarkers.Seconds(clip, "Release", 0.28f);
        if (window > release + 0.02f)
        {
            return null;
        }

        window = MathF.Max(window, 1f / 60f);
        float seek = MathF.Max(0f, release - window * hurried);
        return (seek, Mathf.Clamp((release - seek) / window, 1f, hurried));
    }

    /// <summary>Which way he comes out from under center to give or fake: toward the back's side of him.</summary>
    public static bool OpensLeft(PlayDefinition? offense) => offense is not null && BallExchange.BackSlot(offense) > 0 && BallExchange.Mesh(offense).Side > 0f;

    /// <summary>The snap's clip: how the ball reached him.</summary>
    public static string Snap(SnapKind kind, bool gun) => !gun ? "QBSnapUnder" : kind switch
    {
        SnapKind.High => "QBSnapHigh",
        SnapKind.Low => "QBSnapLow",
        SnapKind.WideRight => "QBSnapWide",
        SnapKind.WideLeft => "QBSnapWideLeft",
        SnapKind.Bobble => "QBSnapBobble",
        _ => "QBSnapGun"
    };
}

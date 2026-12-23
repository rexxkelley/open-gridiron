// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Clip names for special teams (content/assets/source/m3/returning.py and kicking.py) and the deterministic choice between
/// them. Reads committed facts; never decides an outcome.
/// </summary>
internal static class KickMotion
{
    /// <summary>Slower than this he adjusts with small steps instead of running.</summary>
    public const float StepSpeed = 1.5f;

    private static float Contact(string clip) => ClipMarkers.Seconds(clip, "Catch", 20f / 60f);

    /// <summary>How he takes a kick out of the air.</summary>
    /// <param name="fair">He has signaled: he only has to hold on to it.</param>
    public static CatchPlan Catch(in CatchFacts f, bool fair)
    {
        bool left = MathF.Abs(f.Ball.X) > 0.07f ? f.Ball.X > 0f : f.From > 0f;
        // Coming down, or coming at him?
        float flat = new Vector2(f.Incoming.X, f.Incoming.Z).Length(), down = -f.Incoming.Y;
        string clip = f.Ball.Y > 1.5f ? "ReturnCatchHigh"
            : f.Ball.Y < 0.78f ? "ReturnCatchLow"
            : MathF.Abs(f.From) > 2.1f && flat > 0.8f * down && f.Speed > 1.5f ? left ? "ReturnCatchOverShoulderLeft" : "ReturnCatchOverShoulder"
            : MathF.Abs(f.Ball.X) > 0.34f ? left ? "ReturnCatchLateralLeft" : "ReturnCatchLateralRight"
            : fair ? "ReturnFairCatchReceive"
            : f.Speed > 2.2f ? "ReturnCatchRunning"
            : down > 1.4f * flat || f.Roll < 0.5f ? "ReturnCatchBasket"
            : "ReturnCatchChest";
        return new CatchPlan(clip, Contact(clip), false, true, true, default);
    }

    /// <summary>One he picks up: off the turf, or off a bounce when it comes up to him.</summary>
    public static CatchPlan PickUp(in CatchFacts f)
    {
        string clip = f.Ball.Y > 0.42f ? "ReturnCatchBounce" : "ReturnScoopGround";
        return new CatchPlan(clip, Contact(clip), false, true, true, default);
    }

    /// <summary>The same thing done by a left-footed man, or beside one.</summary>
    public static string Footed(string clip, bool left) => left ? clip + "Left" : clip;

    public static string PunterCatch(SnapKind snap) => "PunterReceive" + snap switch
    {
        SnapKind.High => "High",
        SnapKind.Low => "Low",
        SnapKind.WideLeft => "Left",
        SnapKind.WideRight => "Right",
        SnapKind.Bobble => "Bobble",
        _ => string.Empty
    };

    /// <param name="left">A left-footed kicker: the holder is on the other side of the ball.</param>
    public static string HolderCatch(SnapKind snap, bool left) => Footed(snap switch
    {
        SnapKind.High => "HolderReceiveHigh",
        SnapKind.Low => "HolderReceiveLow",
        SnapKind.WideLeft => left ? "HolderReceiveTight" : "HolderReceiveWide",
        SnapKind.WideRight => left ? "HolderReceiveWide" : "HolderReceiveTight",
        SnapKind.Bobble => "HolderBobble",
        _ => "HolderReceive"
    }, left);

    /// <summary>Which swing: by what the kick is asked to do, and by how much time he has.</summary>
    /// <param name="yards">From the spot to the back of the end zone he is kicking at.</param>
    /// <param name="hurried">A bad snap, or a man who is going to be there.</param>
    public static string Kick(in KickIntent intent, float yards, bool hurried, bool left)
    {
        // Positive is to his left.
        float aim = intent.AimOffsetRadians;
        string clip = intent.Kind switch
        {
            KickKind.OnsideKick => "KickoffOnside",
            KickKind.Kickoff => intent.ElevationRadians < 0.42f || intent.Power < 0.62f ? "KickoffSquib"
                : aim > 0.13f ? "KickoffCornerLeft" : aim < -0.13f ? "KickoffCornerRight"
                : intent.Power > 0.92f ? "KickoffDeep" : "KickoffStandard",
            KickKind.Punt => hurried ? "PuntPressure"
                : aim > 0.13f ? "PuntCornerLeft" : aim < -0.13f ? "PuntCornerRight"
                : intent.Power < 0.76f ? "PuntPooch" : "PuntStandard",
            _ => hurried ? "KickFieldGoalRushed"
                : intent.Kind == KickKind.ExtraPoint && yards < 40f || yards < 34f ? "KickFieldGoalShort"
                : yards < 46f ? "KickFieldGoalStandard"
                : yards < 54f ? "KickFieldGoalLong" : "KickFieldGoalMax"
        };
        return Footed(clip, left);
    }

    /// <summary>What he does while the ball is on its way and he is not yet reaching for it.</summary>
    /// <param name="seconds">Until it is there.</param>
    /// <param name="bearing">Where the ball is from the way he faces, radians to his left.</param>
    /// <param name="ahead">Share of his movement that is forward, -1 to 1.</param>
    /// <param name="across">Share that is to his left.</param>
    public static string Track(float seconds, float speed, float bearing, float ahead, float across)
    {
        if (speed > 0.5f && ahead < -0.55f)
        {
            return "ReturnerRetreat";
        }

        if (speed > 0.5f && MathF.Abs(across) > 0.6f)
        {
            return across > 0f ? "ReturnerShuffleLeft" : "ReturnerShuffleRight";
        }

        return seconds < 0.75f && speed < StepSpeed ? "ReturnerSettle"
            : bearing > 0.45f ? "ReturnerTrackLeft"
            : bearing < -0.45f ? "ReturnerTrackRight"
            : seconds > 2.9f && speed < 0.5f ? "ReturnerReady"
            : "ReturnerTrackHigh";
    }
}

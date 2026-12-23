// SPDX-License-Identifier: GPL-3.0-only

namespace OpenGridiron.Client;

/// <summary>
/// Clip names for what a ball carrier does to a defender. A base name works to his right, or uses the right arm or
/// shoulder; an extended dive has the ball in the right hand. <c>Left</c> is the mirror image.
/// </summary>
internal static partial class ContactAnimationPlan
{
    /// <summary>In its own class so it is ready whenever another part of the plan is initialized.</summary>
    private static class MoveLibrary
    {
        // Played from the hips up over running legs.
        private static readonly string[] Layers =
        [
            "JukeQuick", "JukeSpeed", "JukeHard", "JukeDeadLeg", "StiffArmQuick", "StiffArmExtended", "StiffArmPower",
            "StiffArmGlancing", "StiffArmFailed", "TruckPower", "TruckSpeed", "TruckGlancing", "TruckShortYardage", "TruckFailed",
            "TruckMutual", "StiffArmed", "Trucked"
        ];

        // These take the legs as well.
        private static readonly string[] Bodies =
        [
            "JukeJumpCut", "SpinTight", "SpinRunning", "SpinContact", "SpinFailed", "HurdleLow", "HurdleHigh", "HurdleDivingDefender",
            "HurdleFallenPlayer", "HurdlePartialContact", "HurdleFailed", CarrierDive, "DiveExtended", "DivePylon", "DiveLow",
            "DiveThroughContact", "DiveFailed", "DiveRecovery"
        ];

        public static readonly HashSet<string> WholeBody = [.. Bodies, .. Bodies.Select(static clip => clip + "Left")];

        public static readonly string[] Clips =
            [.. Layers, .. Layers.Select(static clip => clip + "Left"), .. WholeBody, "JukeHesitation"];
    }

    public static IReadOnlyCollection<string> RunnerClips => MoveLibrary.Clips;

    /// <summary>A move that takes his legs as well as the rest of him.</summary>
    public static bool IsCarrierMove(string? clip) => clip is not null && MoveLibrary.Clips.Contains(clip);

    public static bool IsWholeBodyMove(string clip) => MoveLibrary.WholeBody.Contains(clip);

    private static bool Named(string? clip, string family) => clip?.StartsWith(family, StringComparison.Ordinal) == true;

    /// <summary>The metres a second the feet of a full-body move were laid out for; zero when they never touch the turf.</summary>
    public static float TravelSpeed(string clip) => clip switch
    {
        _ when Named(clip, "JukeJumpCut") => 3f,
        _ when Named(clip, "SpinTight") => 2.6f,
        _ when Named(clip, "SpinRunning") => 5f,
        _ when Named(clip, "SpinContact") => 2.2f,
        _ when Named(clip, "SpinFailed") => 1.3f,
        _ => 0f
    };

    public static bool IsHurdle(string? clip) => Named(clip, "Hurdle");

    /// <summary>A runner's own dive, from the launch to where he lies.</summary>
    public static bool IsDive(string? clip) => Named(clip, CarrierDive) || Named(clip, "Dive") && !Named(clip, "DiveRecovery");

    /// <summary>He is turning, in the air or going down with the ball tucked away, whichever arm it is in.</summary>
    public static bool IsTuckedMove(string? clip) => Named(clip, "JukeJumpCut") || Named(clip, "Spin") || IsHurdle(clip) ||
        Named(clip, "Dive") && !IsReachingDive(clip);

    /// <summary>The ball is out in the hand, as far as the clip puts it.</summary>
    public static bool IsReachingDive(string? clip) => Named(clip, CarrierDive) || Named(clip, "DiveExtended") || Named(clip, "DivePylon");
}

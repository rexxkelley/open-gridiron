// SPDX-License-Identifier: GPL-3.0-only

namespace OpenGridiron.Client;

internal static partial class ContactAnimationPlan
{
    /// <summary>Held or repeated for as long as they are wanted (content/assets/source/m3/returning.py, kicking.py).</summary>
    public static readonly string[] KickLoops =
    [
        KickerReady + "Left", "KickoffReady", "KickoffReadyLeft", HolderKneel + "Left",
        "ReturnerReady", "ReturnerTrackHigh", "ReturnerTrackRight", "ReturnerTrackLeft", "ReturnerRetreat", "ReturnerRetreatLeft",
        "ReturnerShuffleRight", "ReturnerShuffleLeft", "ReturnerSettle", "ReturnFairCatchSettle", "ReturnerAvoidBall"
    ];

    /// <summary>A punter with a snap in his hands, or about to have it.</summary>
    public static bool PuntsBall(string clip) =>
        clip.StartsWith("PunterReceive", StringComparison.Ordinal) || clip.StartsWith("Punt", StringComparison.Ordinal) && clip != PunterReady && clip != "PuntBlockReach";
}

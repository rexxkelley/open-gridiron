// SPDX-License-Identifier: GPL-3.0-only

namespace OpenGridiron.Client;

/// <summary>
/// Clip names for the quarterback (content/assets/source/m3/quarterback.py). A base name is a right-handed passer;
/// <c>Left</c> is the mirror image.
/// </summary>
internal static partial class ContactAnimationPlan
{
    /// <summary>A clip drawn around a ball in both hands, rather than one the hands have to be brought to.</summary>
    public static bool HoldsBall(string? clip) => clip is not null &&
        (clip.StartsWith("QB", StringComparison.Ordinal) && !PreSnapSignals.Contains(clip) || clip.StartsWith("RBTake", StringComparison.Ordinal) || PuntsBall(clip) ||
            RecoversBall(clip));

    /// <summary>Held or repeated for as long as they are wanted.</summary>
    public static readonly string[] QuarterbackLoops =
    [
        "QBPocketIdle", "QBPocketIdleLeft", "QBPocketAlert", "QBPocketAlertLeft", "QBPocketClimb", "QBPocketClimbLeft",
        "QBMeshReady", "QBMeshReadyLeft", "QBDropCross", "QBDropCrossLeft", "QBRollLook", "QBRollLookLeft", "QBShotgun", "QBUnderCenter", "CenterStance"
    ];

    /// <summary>What a quarterback does before he has the ball.</summary>
    public static readonly HashSet<string> PreSnapSignals = new(StringComparer.Ordinal)
    {
        "QBShotgun", "QBUnderCenter", "QBSurvey", "QBPoint", "QBPointLeft", "QBAudible", "QBProtection", "QBProtectionLeft",
        "QBLegLift", "QBClap", "QBCadence"
    };
}

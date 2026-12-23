// SPDX-License-Identifier: GPL-3.0-only

namespace OpenGridiron.Client;

/// <summary>
/// The names of the clips for line play, receiving and running (content/assets/source/m3/line.py, receiving.py and
/// movement.py), so an asset that lost one is noticed when it loads and not in the middle of a play.
/// </summary>
internal static partial class ContactAnimationPlan
{
    /// <summary>In its own class so it is ready whenever another part of the plan is initialized.</summary>
    private static class MotionLibrary
    {
        // Each has a mirror image with Left at the end.
        private static readonly string[] Sided =
        [
            "BlockSeal", "RushEdge", "RushLongArm", "DoubleTeamDrive", "BlockReach", "BlockDown", "PassSetKick", "BlockPull",
            "BlockPunchSide", "BlockHandReplace", "BlockDeflect", "BlockBeaten", "BlockClubbed", "BlockGlance", "OpenFieldMiss",
            "RushChop", "RushSwipe", "RushRip", "RushSwim", "RushClub", "RushSpin", "ShedPush", "ShedPull", "RushSplit",
            "ShedFailed", "OLStanceTall", "EdgeStance",
            "CatchOverShoulder", "CatchOverShoulderDeep", "CatchAcross", "CatchBehind", "CatchBackShoulder", "CatchOneHand",
            "CatchBehindMiss", "CatchJumpRun", "CatchDiveSide", "CatchToeTap", "BreakupSwipe", "BreakupLow", "BreakupTrail",
            "BreakupFailed", "BreakupDive",
            "RunRelease", "StopSink", "CutPlant", "CutSharp", "CutReturn", "Pivot", "HipOpen", "BreakForward", "RouteNod"
        ];

        private static readonly string[] Centred =
        [
            "PassSet", "PassProtectFit", "PassProtectAnchor", "BlockFit", "RushFight", "DoubleTeamHeld", "OpenFieldBreakdown",
            "BlockFireOut", "PassSetQuick", "RushGetOff", "BlockPunch", "BlockAbsorb", "BlockOverextend", "BlockFinish",
            "BlockDrivenBack", "RushClear", "RushPunch", "DLStanceFour",
            "CatchChest", "CatchHighRun", "CatchLowRun", "CatchDropChest", "CatchDropHigh", "CatchDropLow", "CatchBobble",
            "CatchDislodged", "CatchReachMiss", "CatchJump", "CatchDive", "BreakupThrough"
        ];

        public static readonly string[] Clips = [.. Sided, .. Sided.Select(static clip => clip + "Left"), .. Centred];
    }
}

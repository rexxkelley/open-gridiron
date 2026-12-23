// SPDX-License-Identifier: GPL-3.0-only

namespace OpenGridiron.Client;

/// <summary>
/// The names of the clips for line play, receiving and running (content/assets/source/m3/line.py, receiving.py and
/// movement.py), and for ball handling, kicks and two-man plays (quarterback.py, exchange.py, returning.py, kicking.py and
/// paired.py), so an asset that lost one is noticed when it loads and not in the middle of a play.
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

    private static class HandlingLibrary
    {
        private static readonly string[] Sided =
        [
            "BlockerThrown", "ContestBackDefender", "ContestBeaten", "ContestBrace", "ContestFrontDefender",
            "ContestFrontReceiver", "ContestHighDefender", "ContestHighReceiver", "ContestLost", "ContestMidairDefender",
            "ContestMidairReceiver", "ContestOverDefender", "ContestOverReceiver", "ContestPick", "ContestRearDefender",
            "ContestRearReceiver", "ContestSideDefender", "ContestSideReceiver", "ContestSidelineDefender", "HolderBobble",
            "HolderReceiveHigh", "HolderReceiveLow", "HolderReceiveTight", "HolderReceiveWide", "HolderRelease",
            "KickFieldGoalLong", "KickFieldGoalMax", "KickFieldGoalRushed", "KickFieldGoalShort", "KickFieldGoalStandard",
            "KickerMeasure", "KickoffCornerLeft", "KickoffCornerRight", "KickoffDeep", "KickoffOnside", "KickoffReady",
            "KickoffSignal", "KickoffSquib", "KickoffStandard", "PancakeBlindLoser", "PancakeBoth", "PancakeBothLoser",
            "PancakeDouble", "PancakeLift", "PancakeLiftLoser", "PancakeSide", "PancakeSideLoser", "PancakeSlip",
            "PancakeSlipLoser", "PuntAborted", "PuntCornerLeft", "PuntCornerRight", "PuntPooch", "PuntPressure",
            "PuntStandard", "PunterReceive", "QBBrace", "QBDropCross", "QBDuck", "QBFakeInside", "QBFakeJet", "QBFakeOutside",
            "QBFakePistol", "QBFakeShotgun", "QBFakeStretch", "QBGiveCounter", "QBGiveDraw", "QBGiveDropped", "QBGiveInside",
            "QBGiveJet", "QBGiveOutside", "QBGivePistol", "QBGiveRead", "QBGiveShotgun", "QBGiveStretch", "QBHitch",
            "QBMeshReady", "QBPitchEmergency", "QBPitchOption", "QBPitchToss", "QBPitchUnder", "QBPocketAlert",
            "QBPocketClimb", "QBPocketIdle", "QBPoint", "QBProtection", "QBPullRead", "QBPullShotgun", "QBPumpDeep",
            "QBPumpShort", "QBRollLook", "QBSet", "QBSlip", "QBSnapUnder", "QBSnapWide", "QBThrowAcrossBody", "QBThrowAway",
            "QBThrowBackFoot", "QBThrowBullet", "QBThrowDeep", "QBThrowFallAway", "QBThrowHitch", "QBThrowIntermediate",
            "QBThrowLob", "QBThrowLowSlot", "QBThrowOnTheRun", "QBThrowPressure", "QBThrowPull", "QBThrowQuick",
            "QBThrowRollout", "QBThrowScreen", "QBThrowShort", "QBThrowShovel", "QBThrowSidearm", "QBThrowStepUp",
            "QBThrowTouch", "QBTuck", "RBFakeInside", "RBFakeJet", "RBFakeOutside", "RBFakeShotgun", "RBPitchBehind",
            "RBPitchBobble", "RBPitchCatch", "RBPitchDrop", "RBPitchHigh", "RBPitchLow", "RBTakeBobble", "RBTakeCounter",
            "RBTakeDraw", "RBTakeInside", "RBTakeJet", "RBTakeOutside", "RBTakeShotgun", "ReturnAvoidRollingBall",
            "ReturnCatchOverShoulder", "ReturnerRetreat", "RushThrow"
        ];

        private static readonly string[] Centred =
        [
            "BullCollapse", "BullCollapseLoser", "CenterSnapGun", "CenterSnapUnder", "CenterStance", "HolderKneelLeft", "HolderReceiveLeft",
            "KickBlockJump", "KickerReadyLeft", "LongSnapPunt", "PancakeDoubleLoser", "PancakeDrive", "PancakeDriveLoser",
            "PancakeOpen", "PancakeOpenLoser", "PuntBlockReach", "PunterReceiveBobble", "PunterReceiveHigh",
            "PunterReceiveLow", "PunterReceiveRight", "QBAudible", "QBCadence", "QBClap", "QBLegLift", "QBShotgun",
            "QBSnapBobble", "QBSnapGun", "QBSnapHigh", "QBSnapLow", "QBSurvey", "QBUnderCenter", "ReturnCatchBasket",
            "ReturnCatchBounce", "ReturnCatchChest", "ReturnCatchHigh", "ReturnCatchLateralLeft", "ReturnCatchLateralRight",
            "ReturnCatchLow", "ReturnCatchMuff", "ReturnCatchRunning", "ReturnFairCatchReceive", "ReturnFairCatchRecovery",
            "ReturnFairCatchSettle", "ReturnFairCatchSignalLeft", "ReturnFairCatchSignalRight", "ReturnLetBallGo",
            "ReturnScoopGround", "ReturnSecureBall", "ReturnerAvoidBall", "ReturnerCallOff", "ReturnerReady",
            "ReturnerSettle", "ReturnerShuffleLeft", "ReturnerShuffleRight", "ReturnerTrackHigh", "ReturnerTrackLeft",
            "ReturnerTrackRight"
        ];

        public static readonly string[] Clips = [.. Sided, .. Sided.Select(static clip => clip + "Left"), .. Centred];
    }

    /// <summary>Press coverage, releases, routes and coverage footwork (coverage.py).</summary>
    private static class CoverageLibrary
    {
        // Called by their own two sides: each is ...Right and ...Left.
        private static readonly string[] Handed =
        [
            "DBCrossoverRun", "DBHipFlip", "DBHipOpen", "DBInPhase", "DBJamMiss", "DBJamQuickStab", "DBJamRedirect",
            "DBLocateBall", "DBMirror", "DBMirrorDiagonal", "DBPressBail", "DBSpeedTurn", "DBWeave", "WRBreakComeback",
            "WRBreakCorner", "WRBreakPivot", "WRBreakPost", "WRBreakSlant", "WRBreakSpeedOut", "WRBreakSquareIn",
            "WRBreakSquareOut", "WRReleaseRip", "WRReleaseSwim", "WRReleaseSwipe"
        ];

        private static readonly string[] Sided =
        [
            "DBBreakDownhill", "DBBreakForward", "DBBreakInside", "DBBreakOutside", "DBFalseStepRecover",
            "DBJamHandReplace", "DBJamInsideHand", "DBJamOutsideHand", "DBLostLeverageRecover", "DBMatchStride",
            "DBMirrorFalseStep", "DBMirrorRecover", "DBOffManStance", "DBPlayThroughHands", "DBPressBailReady",
            "DBPressStanceInside", "DBPressStanceOutside", "DBRecoverTopPosition", "DBRecoverySprint",
            "DBSqueezeBoundary", "DBTrailInside", "DBTrailOutside", "DBWeaveRecover", "DBZoneStance",
            "PressDefenderCleanWinDefender", "PressDefenderCleanWinReceiver", "PressJamVsFootFireDefender",
            "PressJamVsFootFireReceiver", "PressJamVsPowerReleaseDefender", "PressJamVsPowerReleaseReceiver",
            "PressJamVsRipDefender", "PressJamVsRipReceiver", "PressJamVsSpeedReleaseDefender",
            "PressJamVsSpeedReleaseReceiver", "PressJamVsSwimDefender", "PressJamVsSwimReceiver",
            "PressJamVsSwipeDefender", "PressJamVsSwipeReceiver", "PressMissedJamDefender", "PressMissedJamReceiver",
            "PressNeutralHandFightDefender", "PressNeutralHandFightReceiver", "PressReceiverCleanWinDefender",
            "PressReceiverCleanWinReceiver", "PressReceiverDisruptedDefender", "PressReceiverDisruptedReceiver",
            "PressSuccessfulRedirectDefender", "PressSuccessfulRedirectReceiver", "WRBreakCurl", "WRBreakDoubleMove",
            "WRBreakStop", "WRReleaseAvoid", "WRReleaseDiamond", "WRReleaseDisrupted", "WRReleaseDoubleMove",
            "WRReleaseFootFire", "WRReleaseHesitation", "WRReleaseInside", "WRReleaseOutside", "WRReleasePower",
            "WRReleaseReady", "WRReleaseRecover", "WRReleaseSpeed", "WRReleaseSplit", "WRStanceMotion", "WRStanceOutside",
            "WRStancePress", "WRStanceReducedSplit", "WRStanceSlot", "WRStanceTwoPoint", "WRStemAttackLeverage",
            "WRStemHeadFake", "WRStemInside", "WRStemLean", "WRStemOutside", "WRStemReaccelerate", "WRStemShoulderFake",
            "WRStemStackDefender", "WRStemThrottle", "WRStemVertical"
        ];

        private static readonly string[] Centred =
        [
            "DBBackpedalControlled", "DBBackpedalFast", "DBBackpedalRead", "DBCatchStance", "DBJamOverextend",
            "DBJamPatient", "DBJamRecover", "DBJamTwoHand", "DBMirrorIdle", "DBMirrorRetreat", "DBPressStance",
            "DBSoftPedal", "DBSoftPressStance", "DBTrailBehind"
        ];

        public static readonly string[] Clips =
        [
            .. Handed.Select(static clip => clip + "Right"), .. Handed.Select(static clip => clip + "Left"), .. Sided,
            .. Sided.Select(static clip => clip + "Left"), .. Centred
        ];
    }
}

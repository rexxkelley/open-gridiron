// SPDX-License-Identifier: GPL-3.0-only

namespace OpenGridiron.Client;

/// <summary>The names of the clips for loose balls, a protecting back and the time after the whistle.</summary>
internal static partial class ContactAnimationPlan
{
    /// <summary>Losing the ball, going for it on the ground, and two or three men on it (looseball.py).</summary>
    private static class RecoveryLibrary
    {
        // Called by their own two sides: each is ...Right and ...Left.
        private static readonly string[] Handed =
        [
            "RecoverFall", "RecoverReachMiss", "RecoverScoop"
        ];

        private static readonly string[] Sided =
        [
            "FumbleExchangeMiss", "FumbleHitRelease", "FumbleQuarterbackHit", "FumbleReachRecovery",
            "FumbleRealization", "FumbleStripRelease", "FumbleStumbleRelease", "RecoverBobble", "RecoverBounceAway",
            "RecoverCollapse", "RecoverCollisionMiss", "RecoverDiveLateral", "RecoverDiveMiss", "RecoverKneel",
            "RecoverOverrun", "RecoverReach", "RecoverScoopAccelerate", "RecoverScoopMiss", "RecoverScoopMoving",
            "RecoverScoopTurn", "RecoverSecondAttempt", "RecoverSlide", "RecoveryDiveContestFirst",
            "RecoveryDiveContestSecond", "RecoveryPileArrival", "RecoveryPileSeparation", "RecoveryPileSettle",
            "RecoverySecureUnderContact", "RecoveryThreePlayerPileFirst", "RecoveryThreePlayerPileSecond",
            "RecoveryThreePlayerPileThird", "TwoPlayerRecoveryOpposedFirst", "TwoPlayerRecoveryOpposedSecond",
            "TwoPlayerRecoveryReachFirst", "TwoPlayerRecoveryReachSecond", "TwoPlayerRecoverySideFirst",
            "TwoPlayerRecoverySideSecond"
        ];

        private static readonly string[] Centred =
        [
            "FumbleDrop", "RecoverDiveForward", "RecoverFallForward", "RecoverScoopBounce", "RecoverScoopTwoHand"
        ];

        public static readonly string[] Clips =
        [
            .. Handed.Select(static clip => clip + "Right"), .. Handed.Select(static clip => clip + "Left"),
            .. Sided, .. Sided.Select(static clip => clip + "Left"), .. Centred
        ];
    }

    /// <summary>A back who stays in to protect, chips or goes low, and the men he meets (protection.py).</summary>
    private static class ProtectionLibrary
    {
        // Called by their own two sides: each is ...Right and ...Left.
        private static readonly string[] Handed =
        [
            "BlitzRedirected", "RBBlockRedirect", "RBChip", "RBCutBlockAngle", "RBProtectScan", "RBProtectShuffle"
        ];

        private static readonly string[] Sided =
        [
            "BlitzAbsorbed", "BlitzPushedPast", "DefenderCutAvoid", "DefenderCutFall", "DefenderCutHurdle",
            "DefenderCutRecover", "DefenderCutStumble", "RBBlockAbsorb", "RBBlockMiss", "RBBlockPushPast",
            "RBBlockRecover", "RBCheckAndRelease", "RBChipHand", "RBChipMiss", "RBChipRedirect",
            "RBChipReleaseFlat", "RBChipReleaseMiddle", "RBChipShoulder", "RBCutBlockAvoided", "RBCutBlockMiss",
            "RBCutBlockRecover", "RBDrawAccelerate", "RBDrawDelay", "RBDrawPassSet", "RBDrawScan",
            "RBProtectAdjust", "RBProtectCrossFace", "RBProtectRecover", "RBProtectStepUp", "RusherChipped"
        ];

        private static readonly string[] Centred =
        [
            "BlitzRunsOver", "BlitzStruck", "RBBlockAnchor", "RBBlockCollapse", "RBBlockDrive", "RBBlockLoseGround",
            "RBBlockStrike", "RBCutBlockFront", "RBProtectReady", "RBProtectSquareUp"
        ];

        public static readonly string[] Clips =
        [
            .. Handed.Select(static clip => clip + "Right"), .. Handed.Select(static clip => clip + "Left"),
            .. Sided, .. Sided.Select(static clip => clip + "Left"), .. Centred
        ];
    }

    /// <summary>What they do with the play over (postplay.py).</summary>
    internal static class AfterPlayLibrary
    {
        private static readonly string[] Sided =
        [
            "AdjustHelmet", "BrushOffJersey", "CatchBreath", "CommunicateAssignment", "CoverageBeatenFrustration",
            "DefensiveHeadNod", "FirstDownArmSweep", "FirstDownBallPoint", "FirstDownChestTap",
            "FirstDownGetUpSignal", "FirstDownPoint", "FourthDownStop", "LinemanMissedBlock", "LookToSideline",
            "PassBreakupChestTap", "PassBreakupFingerWag", "PassBreakupPoint", "PassBreakupRecovery",
            "PassBreakupTeammateReaction", "PointToTeammate", "QBCommunicateReceiver", "QBEncourageTeammate",
            "QBMissedThrowReaction", "QBPressureFrustration", "QuickGetUp", "ReceiverLookBack", "ReceiverSelfTap",
            "RollToKneel", "RunnerStoppedShort", "SackGetUpCelebrate", "SackPointDown", "SackTeamGesture",
            "SlowGetUp", "StandFromKneel", "TackleForLossReaction", "TeammateShoulderBumpFirst",
            "TeammateShoulderBumpSecond", "TurnAndReset", "TurnoverDisappointment"
        ];

        private static readonly string[] Centred =
        [
            "AdjustGloves", "AdjustShoulderPads", "DefensiveHype", "DefensiveStopSignal", "FirstDownNod",
            "FumbleFrustration", "HandsOnHips", "HandsOnKnees", "JogBackToHuddle", "MissedInterceptionFrustration",
            "PassBreakupIncompleteSignal", "QBIncompleteReaction", "ReceiverDropFrustration", "ReceiverHandsUp",
            "ReceiverHeadShake", "ReceiverMissedCatch", "SackChestPound", "SackFlex", "ShakeOutArms",
            "TeammateBackPatFirst", "TeammateBackPatSecond", "TeammateCelebrateTogetherFirst",
            "TeammateCelebrateTogetherSecond", "TeammateEncouragementFirst", "TeammateEncouragementSecond",
            "TeammateHandSlapFirst", "TeammateHandSlapSecond", "TeammateHelmetTapFirst", "TeammateHelmetTapSecond",
            "TeammateHelpUpKneelingHelped", "TeammateHelpUpKneelingHelper", "TeammateHelpUpProneHelped",
            "TeammateHelpUpProneHelper", "TeammateHelpUpSeatedHelped", "TeammateHelpUpSeatedHelper",
            "TeammateHighFiveFirst", "TeammateHighFiveSecond", "TeammateLowFiveFirst", "TeammateLowFiveSecond",
            "WalkBackToHuddle", "WalkToLine"
        ];

        public static readonly string[] Clips =
        [
            .. Sided, .. Sided.Select(static clip => clip + "Left"), .. Centred
        ];
    }

    /// <summary>Held for as long as the pile, the block or the walk lasts.</summary>
    public static readonly string[] SituationLoops =
    [
        "TwoPlayerRecoveryOpposedFirst", "TwoPlayerRecoveryOpposedFirstLeft", "TwoPlayerRecoveryOpposedSecond", "TwoPlayerRecoveryOpposedSecondLeft",
        "TwoPlayerRecoverySideFirst", "TwoPlayerRecoverySideFirstLeft", "TwoPlayerRecoverySideSecond", "TwoPlayerRecoverySideSecondLeft",
        "TwoPlayerRecoveryReachFirst", "TwoPlayerRecoveryReachFirstLeft", "TwoPlayerRecoveryReachSecond", "TwoPlayerRecoveryReachSecondLeft",
        "RecoverySecureUnderContact", "RecoverySecureUnderContactLeft", "RecoveryThreePlayerPileFirst", "RecoveryThreePlayerPileFirstLeft",
        "RecoveryThreePlayerPileSecond", "RecoveryThreePlayerPileSecondLeft", "RecoveryThreePlayerPileThird", "RecoveryThreePlayerPileThirdLeft",
        "RBProtectReady", "RBProtectShuffleRight", "RBProtectShuffleLeft", "RBBlockAnchor", "RBBlockDrive", "RBBlockLoseGround",
        "WalkBackToHuddle", "JogBackToHuddle", "WalkToLine", "HandsOnHips", "HandsOnKnees", "CatchBreath", "CatchBreathLeft"
    ];

    /// <summary>What a clip that leaves him on a knee or on his side goes on into.</summary>
    public static string? Afterwards(string clip) => clip switch
    {
        "RecoveryPileSeparation" or "RollToKneel" => "StandFromKneel",
        "RecoveryPileSeparationLeft" or "RollToKneelLeft" => "StandFromKneelLeft",
        "DefenderCutFall" => "DefenderCutRecover",
        "DefenderCutFallLeft" => "DefenderCutRecoverLeft",
        "RBCutBlockFront" or "RBCutBlockAngleRight" or "RBCutBlockMiss" or "RBCutBlockAvoided" => "RBCutBlockRecover",
        "RBCutBlockAngleLeft" or "RBCutBlockMissLeft" or "RBCutBlockAvoidedLeft" => "RBCutBlockRecoverLeft",
        "RecoverCollisionMiss" => "RollToKneel",
        "RecoverCollisionMissLeft" => "RollToKneelLeft",
        _ => null
    };

    /// <summary>In the hands of a man who is going down on it, or picking it up.</summary>
    public static bool RecoversBall(string? clip) =>
        clip is not null && clip.StartsWith("Recover", StringComparison.Ordinal) && !clip.StartsWith("RecoverScoopAccelerate", StringComparison.Ordinal) || clip?.StartsWith("TwoPlayerRecovery", StringComparison.Ordinal) == true;
}

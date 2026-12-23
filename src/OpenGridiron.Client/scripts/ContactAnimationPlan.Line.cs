// SPDX-License-Identifier: GPL-3.0-only

namespace OpenGridiron.Client;

/// <summary>Clip names for line play. A rusher's base name goes to his right, a blocker's works to his own right.</summary>
internal static partial class ContactAnimationPlan
{
    public const string PassSet = "PassSet";
    public const string PassProtectFit = "PassProtectFit";
    public const string PassProtectAnchor = "PassProtectAnchor";
    public const string BlockFit = "BlockFit";
    public const string BlockSeal = "BlockSeal";
    public const string RushFight = "RushFight";
    public const string RushEdge = "RushEdge";
    public const string RushLongArm = "RushLongArm";
    public const string DoubleTeamDrive = "DoubleTeamDrive";
    public const string DoubleTeamHeld = "DoubleTeamHeld";
    public const string OpenFieldBreakdown = "OpenFieldBreakdown";
    public const string OffensiveLineStanceTall = "OLStanceTall";
    public const string DefensiveLineStanceFour = "DLStanceFour";
    public const string EdgeStance = "EdgeStance";

    /// <summary>Postures held for as long as the block lasts.</summary>
    public static readonly string[] LineLoops =
    [
        PassSet, PassProtectFit, PassProtectAnchor, BlockFit, BlockSeal, BlockSeal + "Left", RushFight, RushEdge,
        RushEdge + "Left", RushLongArm, RushLongArm + "Left", DoubleTeamDrive, DoubleTeamDrive + "Left", DoubleTeamHeld,
        OpenFieldBreakdown, OffensiveLineStanceTall, OffensiveLineStanceTall + "Left", DefensiveLineStanceFour, EdgeStance,
        EdgeStance + "Left"
    ];

    /// <summary>A lineman set before the snap, whichever stance he uses.</summary>
    public static bool IsLineStance(string? clip) => clip is OffensiveLineStance or DefensiveLineStance or
        OffensiveLineStanceTall or OffensiveLineStanceTall + "Left" or DefensiveLineStanceFour or EdgeStance or
        EdgeStance + "Left";

    /// <summary>A lay-out for the ball or the line leaves him lying where it ends.</summary>
    public static bool EndsOnTheGround(string? clip) => clip is "CatchDive" or "CatchDiveSide" or "CatchDiveSideLeft" or
        "FumbleReachRecovery" or "FumbleReachRecoveryLeft" || IsDive(clip);
}

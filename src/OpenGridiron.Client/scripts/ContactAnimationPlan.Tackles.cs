// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Clip names and contact markers for tackles (<c>content/assets/source/m3/tackles.py</c>). A base name leads with the
/// right shoulder, or belongs to a tackler on the carrier's right; the same name with <c>Left</c> appended is its
/// mirror. Every lookup has an older clip to fall back on.
/// </summary>
internal static partial class ContactAnimationPlan
{
    public const string WrapDrive = "WrapDrive";
    public const string LegDrive = "LegDrive";
    public const string DragHold = "DragHold";
    public const string StumbleMinor = "StumbleMinor";
    public const string StumbleSevere = "StumbleSevere";
    public const string MissDive = "MissDive";

    /// <summary>When <see cref="MissDive"/> is on the turf, for a tackler who was already down there.</summary>
    public const float MissDiveLandSeconds = 0.55f;

    /// <summary>In its own class so it is ready whenever another part of the plan is initialized.</summary>
    private static class TackleLibrary
    {
        private static readonly string[] Sided =
        [
            WrapDrive, DragHold, TackleWrap, TackleDrive, "TackleLowWrap", "TackleSide", "TackleRearDrag", "TackleHit", TackleDive,
            "TackleShoestring", "TackleStrip",
            "FinishDriveBackTackler", "FinishDriveBackCarrier", "FinishFallForwardTackler", "FinishFallForwardCarrier",
            "FinishRearDragTackler", "FinishRearDragCarrier", "FinishLowCollapseTackler", "FinishLowCollapseCarrier",
            "FinishTwistDownTackler", "FinishTwistDownCarrier", "FinishStonewallTackler", "FinishStonewallCarrier",
            "FinishDefenderUnderTackler", "FinishDefenderUnderCarrier", "FinishGangTackler", "FinishGangAssist",
            "FinishGangCarrier", "FinishSideRollCarrier",
            "MissOverrun", "MissArmSlip", "MissBrokenWrap", StumbleMinor, StumbleSevere,
            "BreakShrugOff", "BreakHighStep", "BreakArmTackle", "GetUpSide"
        ];

        public static readonly string[] Clips =
        [
            .. Sided, .. Sided.Select(static clip => clip + "Left"), LegDrive, "MissInside", "MissOutside",
            MissDive, "BreakPowerThrough", "CarrierStiffArmRight", "GetUpSupine", "GetUpKneeling", "GetUpSeated"
        ];

        public static readonly Dictionary<string, string> LeftOf =
            Sided.ToDictionary(static clip => clip, static clip => clip + "Left", StringComparer.Ordinal);
    }

    public static readonly string[] TackleLoops = [WrapDrive, WrapDrive + "Left", DragHold, DragHold + "Left", LegDrive];

    // Family order: Wrap, Drive, LowWrap, Side, RearDrag, Hit, Dive, Shoestring, Strip.
    private static readonly (string Clip, float Impact)[] Strikes =
    [
        (TackleWrap, 0.25f), (TackleDrive, 0.25f), ("TackleLowWrap", 0.30f), ("TackleSide", 0.25f),
        ("TackleRearDrag", 0.25f), ("TackleHit", 0.217f), (TackleDive, TackleDiveImpactSeconds),
        ("TackleShoestring", 0.45f), ("TackleStrip", 0.25f)
    ];

    // Finish order as declared. A tackler rides a man down sideways the way he drives one back.
    private static readonly (string Tackler, string Carrier)[] Finishes =
    [
        ("FinishDriveBackTackler", "FinishDriveBackCarrier"), ("FinishFallForwardTackler", "FinishFallForwardCarrier"),
        ("FinishDriveBackTackler", "FinishSideRollCarrier"), ("FinishRearDragTackler", "FinishRearDragCarrier"),
        ("FinishLowCollapseTackler", "FinishLowCollapseCarrier"), ("FinishTwistDownTackler", "FinishTwistDownCarrier"),
        ("FinishStonewallTackler", "FinishStonewallCarrier"), ("FinishDefenderUnderTackler", "FinishDefenderUnderCarrier"),
        ("FinishFallForwardTackler", "FinishFallForwardCarrier"), ("FinishGangTackler", "FinishGangCarrier")
    ];

    public static string Side(string clip, bool left) => !left ? clip
        : TackleLibrary.LeftOf.GetValueOrDefault(clip, clip);

    /// <summary>The attack clip for a plan and the time in it at which the shoulder or hands arrive.</summary>
    public static (string Clip, float ImpactSeconds) Strike(in TacklePlan plan, IReadOnlyCollection<string> clips)
    {
        (string clip, float impact) = Strikes[(int)plan.Family];
        string sided = Side(clip, plan.LeftShoulder);
        return clips.Contains(sided) ? (sided, impact)
            : plan.Family is TackleFamily.Dive or TackleFamily.Shoestring ? (TackleDive, TackleDiveImpactSeconds)
            : (TackleWrap, TackleWrapImpactSeconds);
    }

    /// <summary>What a tackler does while he holds on: drives his feet, or hangs with dead legs when he is low.</summary>
    public static string HoldClip(in TacklePlan plan) => Side(
        plan.Height == ContactHeight.Low || plan.Family is TackleFamily.RearDrag ? DragHold : WrapDrive, plan.LeftShoulder);

    /// <summary>
    /// A body's half of a finish. <paramref name="left"/> means the tackler came from the carrier's left, so the
    /// carrier goes down to his right. The second man of a gang tackle has the low half.
    /// </summary>
    public static string FinishClip(TackleFinish finish, bool left, bool carrier, bool assist = false)
    {
        (string tackler, string runner) = Finishes[(int)finish];
        return Side(carrier ? runner : assist && finish == TackleFinish.Gang ? "FinishGangAssist" : tackler, left);
    }

    /// <summary>The empty tackle. <paramref name="left"/> picks the arm that was on him, or the way he spins.</summary>
    public static string MissClip(TackleMissKind miss, bool left) => miss switch
    {
        TackleMissKind.Inside => "MissInside",
        TackleMissKind.Outside => "MissOutside",
        TackleMissKind.Overrun => Side("MissOverrun", left),
        TackleMissKind.Dive => MissDive,
        TackleMissKind.ArmSlip => Side("MissArmSlip", left),
        _ => Side("MissBrokenWrap", left)
    };

    /// <summary>How the carrier leaves a beaten tackle, and what that does to the man he left.</summary>
    public static (string Carrier, TackleMissKind Tackler) EscapeClips(TackleEscape escape) => escape switch
    {
        TackleEscape.PowerThrough => ("BreakPowerThrough", TackleMissKind.BrokenWrap),
        TackleEscape.ShrugOffLeft => ("BreakShrugOffLeft", TackleMissKind.ArmSlip),
        TackleEscape.ShrugOffRight => ("BreakShrugOff", TackleMissKind.ArmSlip),
        TackleEscape.SpinOutLeft => (CarrierSpinLeft, TackleMissKind.ArmSlip),
        TackleEscape.SpinOutRight => (CarrierSpinRight, TackleMissKind.ArmSlip),
        TackleEscape.HighStep => ("BreakHighStep", TackleMissKind.Dive),
        TackleEscape.ArmTackle => ("BreakArmTackle", TackleMissKind.ArmSlip),
        TackleEscape.StiffArmLeft => (CarrierStiffArm, TackleMissKind.BrokenWrap),
        _ => ("CarrierStiffArmRight", TackleMissKind.BrokenWrap)
    };

    /// <summary>A carrier shaking off contact, by any of the authored ways.</summary>
    public static bool IsEscape(string? clip) => clip == BrokenTackle || Named(clip, "BreakPower") || Named(clip, "BreakShrug") ||
        Named(clip, "BreakHigh") || Named(clip, "BreakArm") || IsCarrierAction(clip) || clip == "CarrierStiffArmRight";

    /// <summary>What it does to a tackler to be beaten: he misses, staggers, is held off or is run over.</summary>
    public static bool IsBeatenTackler(string? clip) => IsMiss(clip) || IsStumble(clip) || Named(clip, "StiffArmed") || Named(clip, "Trucked");

    public static bool IsStumble(string? clip) => clip == Stumble ||
        clip?.StartsWith(Stumble, StringComparison.Ordinal) == true;

    public static bool IsMiss(string? clip) => clip == TackleMiss || clip?.StartsWith("Miss", StringComparison.Ordinal) == true;

    public static bool IsGetUp(string? clip) => clip is not null && (clip.StartsWith(GetUp, StringComparison.Ordinal) ||
        clip.StartsWith("DiveRecovery", StringComparison.Ordinal) || clip.StartsWith("SlowGetUp", StringComparison.Ordinal) ||
        clip.StartsWith("QuickGetUp", StringComparison.Ordinal) || clip.StartsWith("RollToKneel", StringComparison.Ordinal) ||
        clip.StartsWith("RecoveryPileSeparation", StringComparison.Ordinal) || clip.StartsWith("FirstDownGetUpSignal", StringComparison.Ordinal) ||
        clip.StartsWith("SackGetUpCelebrate", StringComparison.Ordinal) ||
        clip.StartsWith("TeammateHelpUp", StringComparison.Ordinal) && clip.EndsWith("Helped", StringComparison.Ordinal));

    /// <summary>
    /// The rise that starts from how a body really came to rest, and the ground direction the player faces while he does
    /// it, so the authored first frame lies on the settled pose instead of turning it over.
    /// </summary>
    public static (string Clip, Vector3 Facing) Rise(in TackleBodyPose pose)
    {
        Vector3 trunk = pose.Chest - pose.Pelvis;
        Vector3 up = trunk.LengthSquared() > 1e-6f ? trunk.Normalized() : Vector3.Up;
        Vector3 left = pose.ShoulderL - pose.ShoulderR + (pose.HipL - pose.HipR);
        Vector3 front = left.Cross(up);
        front = front.LengthSquared() > 1e-6f ? front.Normalized() : pose.TorsoForward;
        Vector3 head = TackleSelection.Flat(trunk);
        // Folded forward over his knees or over another man he goes to his hands first, like anyone face down.
        if (up.Y > (front.Y < -0.3f ? 0.85f : 0.62f))
        {
            return (pose.Pelvis.Y > 0.40f ? "GetUpKneeling" : "GetUpSeated", TackleSelection.Flat(front));
        }

        if (MathF.Abs(front.Y) > 0.5f)
        {
            return front.Y > 0f ? ("GetUpSupine", -head) : (GetUp, head);
        }

        // On his side: the clip lies across the direction he faces, head to the side he is lying on.
        return pose.ShoulderL.Y < pose.ShoulderR.Y ? ("GetUpSide", head.Cross(Vector3.Up)) : ("GetUpSideLeft", Vector3.Up.Cross(head));
    }
}

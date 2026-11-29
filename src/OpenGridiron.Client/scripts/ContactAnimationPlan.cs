// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;
using NumericsVector2 = System.Numerics.Vector2;

namespace OpenGridiron.Client;

/// <summary>
/// Presentation-only clip selection from committed contact facts. Every function reads the snapshot or the
/// ordered event that already committed; no clip, marker or approach estimate feeds back into the simulation.
/// </summary>
internal static class ContactAnimationPlan
{
    public const string TackleWrap = "TackleWrap";
    public const string TackleDive = "TackleDive";
    public const string TackleDrive = "TackleDrive";
    public const string TackleMiss = "TackleMiss";
    public const string WrapDriveFinish = "WrapDriveFinish";
    public const string WrapDrivenDown = "WrapDrivenDown";
    public const string WrapDrivenDownRight = "WrapDrivenDownRight";
    public const string Stumble = "Stumble";
    public const string BrokenTackle = "BrokenTackle";
    public const string FallForward = "FallForward";
    public const string Grounded = "Grounded";
    public const string GetUp = "GetUp";
    public const string OffensiveLineStance = "OLStance";
    public const string DefensiveLineStance = "DLStance";
    public const string BlockEngage = "BlockEngage";
    public const string BlockDrive = "BlockDrive";
    public const string BullRush = "BullRush";
    public const string BullRushDrive = "BullRushDrive";
    public const string BlockShed = "BlockShed";
    public const string CatchElevated = "CatchElevated";
    public const string PassBreakup = "PassBreakup";
    public const string CarryProtect = "CarryProtect";
    public const string CarrierJukeLeft = "CarrierJukeLeft";
    public const string CarrierJukeRight = "CarrierJukeRight";
    public const string CarrierSpinLeft = "CarrierSpinLeft";
    public const string CarrierSpinRight = "CarrierSpinRight";
    public const string CarrierStiffArm = "CarrierStiffArm";
    public const string CarrierTruck = "CarrierTruck";
    public const string CarrierDive = "CarrierDive";
    public const string CarrierSlide = "CarrierSlide";
    public const string CarrierSlideDown = "CarrierSlideDown";

    // Authored contact phase markers from docs/milestones/M3-assets.md.
    public const float TackleWrapStartSeconds = 0.06f;
    public const float TackleDiveStartSeconds = 0.16f;
    public const float TackleWrapImpactSeconds = 0.25f;
    public const float TackleDiveImpactSeconds = 0.483f;
    public const float StumbleImpactSeconds = 0.083f;
    public const float BrokenTackleBreakSeconds = 0.417f;
    public const float BlockEngageImpactSeconds = 0.25f;
    public const float BlockDriveLoadSeconds = 0f;
    public const float BullRushContactSeconds = 0.317f;
    public const float BlockShedShedSeconds = 0.483f;
    public const float CatchElevatedCatchSeconds = 0.483f;
    public const float PassBreakupSwatSeconds = 0.45f;

    public static readonly string[] AllClips =
    [
        TackleWrap, TackleDive, TackleDrive, TackleMiss, WrapDriveFinish, WrapDrivenDown, WrapDrivenDownRight, Stumble, BrokenTackle,
        FallForward, Grounded, GetUp, OffensiveLineStance,
        DefensiveLineStance, BlockEngage, BlockDrive, BullRush, BullRushDrive, BlockShed, CatchElevated, PassBreakup,
        CarryProtect, CarrierJukeLeft, CarrierJukeRight, CarrierSpinLeft, CarrierSpinRight, CarrierStiffArm, CarrierTruck,
        CarrierDive, CarrierSlide, CarrierSlideDown
    ];

    public static string TackleClip(bool dive, bool missed = false, bool power = false) =>
        missed ? TackleMiss : dive ? TackleDive : power ? TackleDrive : TackleWrap;

    public static bool IsWrap(string? clip) => clip is TackleWrap or TackleDrive;

    public static bool IsTackleContact(string? clip) => IsWrap(clip) || clip == TackleDive;

    public static bool IsCarrierAction(string? clip) => clip is
        CarrierJukeLeft or CarrierJukeRight or CarrierSpinLeft or CarrierSpinRight or CarrierStiffArm or
        CarrierTruck or CarrierDive or CarrierSlide or CarrierSlideDown;

    public static string? CarrierMoveClip(ContactActionKind move, float side) => move switch
    {
        ContactActionKind.Juke => side < 0 ? CarrierJukeLeft : CarrierJukeRight,
        ContactActionKind.Spin => side < 0 ? CarrierSpinLeft : CarrierSpinRight,
        ContactActionKind.StiffArm => CarrierStiffArm,
        ContactActionKind.Truck => CarrierTruck,
        ContactActionKind.Dive => CarrierDive,
        ContactActionKind.Slide => CarrierSlide,
        _ => null
    };

    /// <summary>Playback start time for live tackle clips so the lunge/dive windup visibly drives into contact.</summary>
    public static float TackleStartSeconds(bool dive) => dive ? TackleDiveStartSeconds : TackleWrapStartSeconds;

    /// <summary>Authored impact marker time for contact-alignment evaluation.</summary>
    public static float TackleSeekSeconds(bool dive) => dive ? TackleDiveImpactSeconds : TackleWrapImpactSeconds;

    public static string? ContestClip(SimulationEventKind kind) => kind switch
    {
        SimulationEventKind.CatchCompleted or SimulationEventKind.Interception => CatchElevated,
        SimulationEventKind.PassDefended => PassBreakup,
        _ => null
    };

    public static float ContestSeekSeconds(string clip) => clip == PassBreakup ? PassBreakupSwatSeconds : CatchElevatedCatchSeconds;

    /// <summary>
    /// A committed tackle attempt from a tackler clearly ahead of the carrier reads as a wrap; a side or
    /// trailing approach reads as a dive. This chooses a cosmetic clip only after TackleAttempted committed.
    /// </summary>
    public static bool UseDiveTackle(MatchSnapshot snapshot, PlayerId tackler, PlayerId? carrier)
    {
        if (carrier is not { } carrierId || tackler == carrierId)
        {
            return false;
        }

        PlayerSnapshot? tacklerPose = snapshot.Players.FirstOrDefault(player => player.PlayerId == tackler);
        PlayerSnapshot? carrierPose = snapshot.Players.FirstOrDefault(player => player.PlayerId == carrierId);
        if (tacklerPose is null || carrierPose is null)
        {
            return false;
        }

        NumericsVector2 forward = new(carrierPose.VelocityMetersPerSecond.X, carrierPose.VelocityMetersPerSecond.Y);
        float speed = forward.Length();
        forward = speed > 0.2f
            ? forward / speed
            : new NumericsVector2((float)Math.Cos(carrierPose.HeadingRadians),
                (float)Math.Sin(carrierPose.HeadingRadians));
        var toTackler = new NumericsVector2(
            tacklerPose.PositionMeters.X - carrierPose.PositionMeters.X,
            tacklerPose.PositionMeters.Y - carrierPose.PositionMeters.Y);
        return NumericsVector2.Dot(toTackler, forward) < 0.35f;
    }

    public static bool IsContactEvent(SimulationEventKind kind) => kind is
        SimulationEventKind.ContactEngaged or
        SimulationEventKind.EngagementEnded or
        SimulationEventKind.BlockShed or
        SimulationEventKind.TackleAttempted or
        SimulationEventKind.TackleMissed or
        SimulationEventKind.TackleBroken or
        SimulationEventKind.CarrierDowned or
        SimulationEventKind.QuarterbackSacked or
        SimulationEventKind.HandoffCompleted or
        SimulationEventKind.FumbleForced or
        SimulationEventKind.BallRecovered or
        SimulationEventKind.PassDefended or
        SimulationEventKind.Interception or
        SimulationEventKind.CatchCompleted or
        SimulationEventKind.PracticeRepEnded;
}

// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;
using NumericsVector2 = System.Numerics.Vector2;

namespace OpenGridiron.Client;

/// <summary>
/// Presentation-only clip selection from committed contact facts. Every function reads the snapshot or the
/// ordered event that already committed; no clip, marker or approach estimate feeds back into the simulation.
/// </summary>
internal static partial class ContactAnimationPlan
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

    // Pre-snap stances by position. The quarterback keeps the M2 PreSnap clip.
    public const string ReceiverStance = "WRStance";
    public const string BackStance = "RBStance";
    public const string TightEndStance = "TEStance";
    public const string LinebackerStance = "LBStance";
    public const string CornerbackStance = "DBStance";
    public const string SafetyStance = "SafetyStance";

    // Special teams. HolderPlace and LongSnap are authored on the live place-kick clock (one frame per tick).
    public const string KickerReady = "KickerReady";
    public const string PunterReady = "PunterReady";
    public const string HolderKneel = "HolderKneel";
    public const string HolderPlace = "HolderReceive";
    public const string SnapperStance = "SnapperStance";
    public const string LongSnap = "LongSnapFieldGoal";

    // Dead-ball reactions after a score or turnover.
    public const string CelebrateScore = "CelebrateScore";
    public const string CelebrateTeam = "CelebrateTeam";
    public const string CelebrateTurnover = "CelebrateTurnover";
    public const string Dejected = "Dejected";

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
        TackleMiss, WrapDriveFinish, WrapDrivenDown, WrapDrivenDownRight, Stumble, BrokenTackle,
        FallForward, Grounded, GetUp, OffensiveLineStance,
        DefensiveLineStance, BlockEngage, BlockDrive, BullRush, BullRushDrive, BlockShed, CatchElevated, PassBreakup,
        CarryProtect, CarrierJukeLeft, CarrierJukeRight, CarrierSpinLeft, CarrierSpinRight, CarrierStiffArm, CarrierTruck,
        CarrierSlide, CarrierSlideDown, ReceiverStance, BackStance, TightEndStance, LinebackerStance,
        CornerbackStance, SafetyStance, KickerReady, PunterReady, HolderKneel, HolderPlace, SnapperStance, LongSnap,
        CelebrateScore, CelebrateTeam, Dejected, .. TackleLibrary.Clips, .. MotionLibrary.Clips, .. MoveLibrary.Clips, .. HandlingLibrary.Clips,
        .. CoverageLibrary.Clips, .. RecoveryLibrary.Clips, .. ProtectionLibrary.Clips, .. AfterPlayLibrary.Clips
    ];

    /// <summary>Held, breathing loops: position stances, special-teams stances and the dejected reaction.</summary>
    public static readonly string[] StanceLoops =
    [
        ReceiverStance, BackStance, TightEndStance, LinebackerStance, CornerbackStance, SafetyStance, KickerReady,
        PunterReady, HolderKneel, SnapperStance, Dejected
    ];

    /// <summary>
    /// The lined-up stance for a roster role label (<see cref="PlayVisuals.RoleLabel"/>). Linemen are chosen
    /// by the line flags; the quarterback and unknown roles keep the passing library's PreSnap clip.
    /// </summary>
    public static string? PreSnapStance(string? role) => role switch
    {
        "WR" => ReceiverStance,
        "RB" or "KR" or "PR" => BackStance,
        "TE" or "FB" => TightEndStance,
        "LB" => LinebackerStance,
        "CB" => CornerbackStance,
        "S" => SafetyStance,
        "C" or "G" or "T" or "OL" => OffensiveLineStance,
        "DE" or "DT" or "DL" => DefensiveLineStance,
        _ => null
    };

    /// <summary>
    /// Dead-ball reaction for a player after a score: the scorer leaps, the scorer's teammates celebrate and the other
    /// side hangs its heads.
    /// </summary>
    public static string ScoreReaction(bool scorer, bool scoringTeam) =>
        scorer ? CelebrateScore : scoringTeam ? CelebrateTeam : Dejected;

    /// <summary>
    /// Dead-ball reaction for a player after a takeaway: the recoverer/interceptor strikes a turnover pose, the
    /// recovering team celebrates and the losing side hangs its heads.
    /// </summary>
    public static string TurnoverReaction(bool recoverer, bool recoveringTeam) =>
        recoverer ? CelebrateTurnover : recoveringTeam ? CelebrateTeam : Dejected;

    /// <summary>
    /// A stable per-player start offset and tempo so a team never celebrates in unison: up to a quarter
    /// second late and within ±7% speed, from the player id alone.
    /// </summary>
    public static (float DelaySeconds, float PlaybackScale) ReactionVariation(int playerId)
    {
        uint hash = unchecked((uint)playerId * 2654435761u);
        float a = (hash & 0xFFFF) / 65535f;
        float b = (hash >> 16) / 65535f;
        return (0.25f * a, 0.93f + 0.14f * b);
    }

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

    // Hands-on-ball markers of the catch clips (M2 CatchRun and CatchLow, M3 CatchElevated).
    public const float CatchRunContactSeconds = 0.37f;
    public const float CatchLowContactSeconds = 0.53f;

    /// <summary>The catch clip for a ball arriving at <paramref name="ballHeight"/>, and its hands-on-ball marker.</summary>
    public static (string Clip, float ContactSeconds) CatchClip(float ballHeight, float athleteHeight,
        CatchKind kind = CatchKind.None, bool hasLowClip = true)
    {
        if (kind is CatchKind.High or CatchKind.OverShoulder ||
            kind == CatchKind.None && ballHeight > athleteHeight + 0.15f)
        {
            return (CatchElevated, CatchElevatedCatchSeconds);
        }

        return hasLowClip && (kind == CatchKind.Low || kind == CatchKind.None && ballHeight < 0.75f)
            ? ("CatchLow", CatchLowContactSeconds)
            : ("CatchRun", CatchRunContactSeconds);
    }

    /// <summary>
    /// When and how high a committed pass in flight reaches its target's chest, from the snapshot ball and
    /// receiver: the closest approach of the ballistic ball to the receiver moving at constant velocity, within
    /// <paramref name="horizonSeconds"/>. Null when the closest approach misses by more than an arm's reach. The
    /// estimate only times the cosmetic reach; possession is still decided by the simulation.
    /// </summary>
    public static (float Seconds, float BallHeight)? CatchArrival(BallSnapshot ball, PlayerSnapshot receiver,
        float receiverHeight, float horizonSeconds = 0.8f, float reachMeters = 1.4f)
    {
        if (ball.Phase != BallPhase.InFlight)
        {
            return null;
        }

        const float step = 1f / 60f;
        const float gravity = 9.80665f;
        float chest = receiverHeight * 0.62f;
        float best = float.MaxValue;
        float bestTime = 0;
        float bestHeight = 0;
        for (float t = 0; t <= horizonSeconds; t += step)
        {
            float bx = ball.PositionMeters.X + ball.VelocityMetersPerSecond.X * t;
            float by = ball.PositionMeters.Y + ball.VelocityMetersPerSecond.Y * t;
            float bz = ball.PositionMeters.Z + ball.VelocityMetersPerSecond.Z * t - 0.5f * gravity * t * t;
            float rx = receiver.PositionMeters.X + receiver.VelocityMetersPerSecond.X * t;
            float ry = receiver.PositionMeters.Y + receiver.VelocityMetersPerSecond.Y * t;
            float dz = Math.Max(0, Math.Abs(bz - chest) - 0.45f);
            float gap = (bx - rx) * (bx - rx) + (by - ry) * (by - ry) + dz * dz;
            if (gap < best)
            {
                best = gap;
                bestTime = t;
                bestHeight = bz;
            }
        }

        // A closest approach on the last sample is still closing: wait for a later commit.
        return best <= reachMeters * reachMeters && bestTime < horizonSeconds - step ? (bestTime, bestHeight) : null;
    }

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

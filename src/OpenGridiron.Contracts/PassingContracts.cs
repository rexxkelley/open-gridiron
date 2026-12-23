// SPDX-License-Identifier: Apache-2.0

using System.Numerics;

namespace OpenGridiron.Contracts;

public readonly record struct FootballId(int Value);

public enum BallPhase { Dead, Ready, Snapping, Possessed, Preparing, InFlight, Loose, Grounded }
/// <remarks>PumpFake shows a throw and keeps the ball; only a play with <see cref="PlayOptions.SkilledMovement"/> has it.</remarks>
public enum BallActionKind { None, Snap, Pass, Catch, Handoff, PumpFake }
public enum SnapStyle { Shotgun, UnderCenter }
/// <summary>Where a snap comes back to the quarterback, left and right as he sees it.</summary>
public enum SnapKind { Clean, High, Low, WideLeft, WideRight, Bobble }
public enum PassStyle { Touch, Bullet, Lob }
public enum RouteKind { Slant, Streak, Curl, Out, Dig, Post, Corner, Flat, Drag }

/// <summary>What a receiver does to a called route on the way: sell another one first, or finish it differently.</summary>
public enum RouteMove
{
    None, HitchAndGo, SlantAndGo, OutAndUp, PostCorner, CornerPost,

    /// <summary>A curl finished back toward the sideline.</summary>
    Comeback,

    /// <summary>In, off the inside foot and out again.</summary>
    Whip
}

public enum PassOutcome { None, Caught, Dropped, Incomplete, OutOfBounds, MissedSnap }
public enum CatchReason { None, OutsideReach, BelowReach, AboveReach, TooFast, PoorAlignment, SkillError, NoOpportunity, Underthrown, Overthrown }
/// <remarks>Diving is a lay-out for a ball past the receiver's running reach; he is on the ground with it.</remarks>
public enum CatchKind { None, Standing, Running, OverShoulder, High, Low, Diving }

/// <summary>One ball action accompanies the player's optional movement for this tick.</summary>
public readonly record struct BallIntent(
    BallActionKind Kind, PlayerId? Receiver = null, PassStyle Style = PassStyle.Touch,
    Vector2 PlacementMeters = default, Vector3? TargetMeters = null, float VelocityPreference = 0)
{
    public static BallIntent Snap => new(BallActionKind.Snap);
    public static BallIntent Catch => new(BallActionKind.Catch);
    public static BallIntent Handoff(PlayerId receiver) => new(BallActionKind.Handoff, receiver);
    public static BallIntent PumpFake => new(BallActionKind.PumpFake);

    internal bool IsCanonical() => Kind switch
    {
        BallActionKind.None => this == default,
        BallActionKind.Snap => this == Snap,
        BallActionKind.Catch => this == Catch,
        BallActionKind.PumpFake => this == PumpFake,
        BallActionKind.Handoff => Receiver is { Value: > 0 } && Style == PassStyle.Touch &&
            PlacementMeters == default && !TargetMeters.HasValue && VelocityPreference == 0,
        BallActionKind.Pass => Enum.IsDefined(Style) &&
            (Receiver is { Value: > 0 } || (Receiver is null && TargetMeters.HasValue)) &&
            PlacementMeters.LengthSquared() <= 16f && VelocityPreference is >= -1 and <= 1 &&
            (!TargetMeters.HasValue || IsFinite(TargetMeters.Value)),
        _ => false
    };

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

/// <summary>World-space SI pose. At identity the ball's long axis points along simulation +X.</summary>
public readonly record struct BallSnapshot(
    FootballId Id, BallPhase Phase, PlayerId? Owner, Vector3 PositionMeters, Vector3 VelocityMetersPerSecond,
    Quaternion Orientation, Vector3 AngularVelocityRadiansPerSecond)
{
    internal void Validate()
    {
        bool held = Phase is BallPhase.Possessed or BallPhase.Preparing;
        if (Id.Value <= 0 || !Enum.IsDefined(Phase) || held != Owner.HasValue ||
            Owner is { Value: <= 0 } || !Finite(PositionMeters) || !Finite(VelocityMetersPerSecond) ||
            !Finite(AngularVelocityRadiansPerSecond) || !(Orientation.LengthSquared() is >= 0.998f and <= 1.002f))
        {
            throw new ArgumentException("The ball must have a finite pose, unit orientation and a phase-consistent owner.");
        }
    }

    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

/// <summary>Published drill facts used by presentation and deterministic practice replay.</summary>
public readonly record struct PassDiagnostics(
    PlayerId? Target, PassStyle Style, Vector3 AimMeters, Vector3 ReleasePositionMeters,
    Vector3 ReleaseVelocityMetersPerSecond, Vector3 PredictedLandingMeters, float FlightSeconds,
    float ThrowDistanceMeters, float ClosestApproachMeters, PassOutcome Outcome, CatchReason Reason,
    CatchKind CatchKind, bool AimReachable = false);

public sealed record PassingSnapshot(BallSnapshot Ball, SimulationTick PhaseStartedTick, PassDiagnostics Diagnostics)
{
    public SimulationTick? ScheduledTransitionTick { get; init; }
}

/// <summary>SI parameters for the bounded football approximation. Quadratic drag is normalized at the reference mass.</summary>
public sealed record FootballProperties(
    float MassKilograms = 0.411f, float LengthMeters = 0.280f, float RadiusMeters = 0.086f,
    float GravityMetersPerSecondSquared = 9.80665f, float QuadraticDrag = 0.0075f,
    float SpiralRadiansPerSecond = 49f, float Restitution = 0.42f, float GroundFriction = 0.65f)
{
    public static FootballProperties Reference { get; } = new();

    public void Validate()
    {
        if (!(MassKilograms is >= 0.2f and <= 1 && LengthMeters is >= 0.16f and <= 0.5f &&
              RadiusMeters is >= 0.04f and <= 0.16f && RadiusMeters <= LengthMeters / 2 &&
              GravityMetersPerSecondSquared is >= 0 and <= 20 && QuadraticDrag is >= 0 and <= 0.065f &&
              SpiralRadiansPerSecond is >= 0 and <= 120 && Restitution is >= 0 and <= 0.85f &&
              GroundFriction is >= 0.05f and <= 1.5f))
        {
            throw new ArgumentOutOfRangeException(nameof(FootballProperties), "Invalid football dimensions or coefficients.");
        }
    }
}

public sealed record QuarterbackAttributes(
    float MaximumThrowMetersPerSecond = 30, float Accuracy = 0.85f, float ReleaseSpeed = 0.75f,
    float Footwork = 0.8f, float Mechanics = 0.8f, float MovingAccuracy = 0.65f,
    float MovingStrength = 0.8f, float OrientationSensitivity = 0.55f, float Anticipation = 0.9f)
{
    public static QuarterbackAttributes Reference { get; } = new();

    public void Validate()
    {
        if (!(MaximumThrowMetersPerSecond is >= 12 and <= 42 &&
              Accuracy is >= 0 and <= 1 && ReleaseSpeed is >= 0 and <= 1 && Footwork is >= 0 and <= 1 &&
              Mechanics is >= 0 and <= 1 && MovingAccuracy is >= 0 and <= 1 && MovingStrength is >= 0 and <= 1 &&
              OrientationSensitivity is >= 0 and <= 1 && Anticipation is >= 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(QuarterbackAttributes), "Invalid quarterback attributes.");
        }
    }
}

public sealed record CatchAttributes(float Hands = 0.82f, float ReachMeters = 0.92f, float Tracking = 0.84f)
{
    public static CatchAttributes Reference { get; } = new();

    public void Validate()
    {
        if (!(Hands is >= 0 and <= 1 && ReachMeters is >= 0.35f and <= 1.2f && Tracking is >= 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(CatchAttributes), "Invalid catch attributes.");
        }
    }
}

public sealed record PassingOptions(
    SnapStyle Snap = SnapStyle.Shotgun, RouteKind PrimaryRoute = RouteKind.Slant, ulong Seed = 42,
    QuarterbackAttributes? Quarterback = null, CatchAttributes? Receiver = null,
    int PlayerCount = 5, FootballProperties? Football = null, float? SnapDepthMeters = null,
    float SnapTimingMultiplier = 1, bool StartWithPossession = false);

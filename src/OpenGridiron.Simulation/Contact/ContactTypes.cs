// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json.Serialization;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Contact;

/// <summary>
/// One player body entering contact resolution for a tick. The slot is the roster index in ascending player ID.
/// Velocity is the locomotion-proposed planar velocity before contact adjustment.
/// </summary>
internal readonly record struct ContactBody(
    int Slot,
    PlayerId Player,
    Vector3 PositionMeters,
    Vector3 VelocityMetersPerSecond,
    double HeadingRadians,
    float MassKilograms,
    float CollisionRadiusMeters,
    float GroundTraction,
    float HeightMeters,
    ContactAttributes Attributes,
    ContactStatus Status,
    float Balance)
{
    public static ContactBody Create(
        int slot, in PlayerSnapshot pose, PlayerPhysicalProperties physical, ContactAttributes attributes,
        ContactStatus status, float balance) => new(
        slot, pose.PlayerId, pose.PositionMeters, pose.VelocityMetersPerSecond, pose.HeadingRadians,
        physical.MassKilograms, attributes.CollisionRadiusMeters, physical.GroundTraction, physical.HeightMeters,
        attributes, status, balance);
}

/// <summary>
/// A detected pair contact. Normal is the unit planar normal from the first slot toward the second at impact.
/// Fraction is the swept first-touch fraction of the tick in [0, 1]; pre-existing overlap uses 0. Overlap is the
/// positive penetration depth in meters. ClosingSpeed is the normal relative approach speed in m/s.
/// </summary>
internal readonly record struct ContactManifold(
    int FirstSlot, int SecondSlot, float Fraction, Vector2 Normal, float OverlapMeters,
    float ClosingSpeedMetersPerSecond);

/// <summary>Bounded per-tick authoritative output of the contact solver for one body.</summary>
internal readonly record struct ContactAdjustment(
    int Slot, Vector3 PositionCorrectionMeters, Vector3 VelocityAdjustmentMetersPerSecond, float BalanceDelta);

/// <summary>
/// Shared passive-solver tuning. All values are validated finite and bounded; a new backend identity is
/// required whenever a value changes committed playback.
/// </summary>
internal sealed record ContactTuning(
    float PositionCorrectionPercent = 0.8f,
    float MaximumPositionCorrectionMeters = 0.12f,
    float PlayerRestitution = 0.05f,
    int SolverIterations = 4)
{
    public static ContactTuning Reference { get; } = new();

    public void Validate()
    {
        if (!(PositionCorrectionPercent is > 0 and <= 1) ||
            !(MaximumPositionCorrectionMeters is > 0 and <= 0.5f) ||
            !(PlayerRestitution is >= 0 and <= 0.3f) || SolverIterations is < 1 or > 16)
        {
            throw new ArgumentOutOfRangeException(nameof(ContactTuning), "Invalid contact solver tuning.");
        }
    }
}

/// <summary>One tackle attempt resolved this tick. Displacement is bounded planar movement in meters.</summary>
internal readonly record struct TackleResult(
    TackleOutcome Outcome,
    TackleReason Reason,
    ContactStatus TacklerStatus,
    ContactStatus CarrierStatus,
    float TacklerBalanceDelta,
    float CarrierBalanceDelta,
    Vector3 CarrierDisplacementMeters,
    Vector3 TacklerDisplacementMeters,
    bool WrapEstablished)
{
    public static TackleResult NoOp(ContactStatus tacklerStatus, ContactStatus carrierStatus) => new(
        TackleOutcome.None, TackleReason.None, tacklerStatus, carrierStatus, 0, 0, Vector3.Zero, Vector3.Zero, false);
}

/// <summary>Tackle opportunity facts for one candidate defender this tick.</summary>
internal readonly record struct TackleEligibility(
    bool Eligible, TackleReason Reason, float ClosingSpeedMetersPerSecond, float ApproachAngleRadians);

/// <summary>Established multi-tick wrap held in contact runtime state.</summary>
internal readonly record struct WrapState(
    int TacklerSlot, int CarrierSlot, SimulationTick StartedTick, float GripTension)
{
    public readonly bool Matches(int tacklerSlot, int carrierSlot) =>
        TacklerSlot == tacklerSlot && CarrierSlot == carrierSlot;
}

/// <summary>Established blocking engagement held in contact runtime state.</summary>
internal readonly record struct EngagementState(
    int BlockerSlot, int DefenderSlot, SimulationTick StartedTick, EngagementLeverage Leverage)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Restrained { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public long LastManualShedTick { get; init; }

    /// <summary>The latest shed attempt, republished to presentation. Derived from the tick's intents, so unhashed.</summary>
    [JsonIgnore]
    public RushTechnique Rush { get; init; }

    [JsonIgnore]
    public float RushSide { get; init; }

    /// <summary>One of the two has lost it and is on his way down.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BlockFinishSnapshot? Finish { get; init; }

    public readonly bool Matches(int blockerSlot, int defenderSlot) =>
        BlockerSlot == blockerSlot && DefenderSlot == defenderSlot;
}

internal readonly ref struct PlayDefenseInputs(
    ReadOnlySpan<MoveIntent> moves, ReadOnlySpan<bool> commanded, ReadOnlySpan<bool> catches)
{
    private readonly ReadOnlySpan<MoveIntent> _moves = moves;
    private readonly ReadOnlySpan<bool> _commanded = commanded;
    private readonly ReadOnlySpan<bool> _catches = catches;

    public MoveIntent? ManualMove(int slot) =>
        !_commanded.IsEmpty && _commanded[slot] ? _moves[slot] : null;

    // Keeping coverage facing is the manual receiver-play stance. Legacy neutral and sprint
    // inputs retain their passive catch behavior. Catch explicitly overrides that stance.
    public bool RequiresCatchIntent(int slot) => ManualMove(slot) is { KeepFacing: true } && !_catches[slot];
}

/// <summary>One blocking engagement transition resolved this tick.</summary>
internal readonly record struct BlockResult(
    bool Engaged,
    bool Shed,
    EngagementLeverage Leverage,
    ContactStatus BlockerStatus,
    ContactStatus DefenderStatus,
    float BlockerBalanceDelta,
    float DefenderBalanceDelta,
    Vector3 BlockerDisplacementMeters,
    Vector3 DefenderDisplacementMeters)
{
    public RushTechnique Rush { get; init; }

    public float RushSide { get; init; }

    public static BlockResult Neutral(ContactStatus blockerStatus, ContactStatus defenderStatus) => new(
        false, false, EngagementLeverage.Neutral, blockerStatus, defenderStatus, 0, 0, Vector3.Zero, Vector3.Zero);
}

/// <summary>Contact-induced possession decision for the carried football.</summary>
internal readonly record struct FumbleDecision(
    bool Fumbled,
    FumbleReason Reason,
    Vector3 ReleasePositionMeters,
    Vector3 ReleaseVelocityMetersPerSecond,
    Vector3 ReleaseAngularVelocityRadiansPerSecond)
{
    public static FumbleDecision None => new(false, FumbleReason.None, Vector3.Zero, Vector3.Zero, Vector3.Zero);
}

/// <summary>Loose-ball recovery evaluation for one candidate.</summary>
internal readonly record struct RecoveryCandidate(
    int Slot, PlayerId Player, float Fraction, float ReachMeters, ContactStatus Status, float Balance);

/// <summary>One catch-contest candidate, reusing the M2 catch sweep for that participant.</summary>
internal readonly record struct CatchCandidate(
    int Slot, PlayerId Player, OpenGridiron.Simulation.Passing.CatchOpportunity Opportunity, bool Defender);

/// <summary>Resolved catch contest for an in-flight ball and its eligible participants.</summary>
internal readonly record struct ContestResolution(
    ContestOutcome Outcome,
    PlayerId Winner,
    PlayerId? Deflector,
    Vector3 DeflectionVelocityMetersPerSecond,
    CatchReason Reason,
    bool Simultaneous = false)
{
    internal Vector3 DeflectionPositionMeters { get; init; }

    public static ContestResolution None => new(
        ContestOutcome.None, default, null, Vector3.Zero, CatchReason.NoOpportunity);
}

/// <summary>Resolved loose-ball recovery attempt set for one tick.</summary>
internal readonly record struct RecoveryResolution(bool Recovered, int WinnerSlot, PlayerId Recoverer)
{
    public static RecoveryResolution None => new(false, -1, default);
}

/// <summary>Provisional per-position contact capabilities aligned with the M1 locomotion athletes.</summary>
internal static class ContactProfiles
{
    public static ContactAttributes WideReceiver { get; } = new(
        Strength: 0.58f, TackleTechnique: 0.45f, BlockTechnique: 0.40f, ShedTechnique: 0.42f,
        Balance: 0.82f, ContactStability: 0.66f, TackleReachMeters: 1.00f, Grip: 0.55f,
        Anticipation: 0.72f, BallSecurity: 0.78f, MomentumRetention: 0.74f, CollisionRadiusMeters: 0.34f);

    public static ContactAttributes RunningBack { get; } = new(
        Strength: 0.72f, TackleTechnique: 0.40f, BlockTechnique: 0.48f, ShedTechnique: 0.40f,
        Balance: 0.86f, ContactStability: 0.72f, TackleReachMeters: 0.98f, Grip: 0.50f,
        Anticipation: 0.74f, BallSecurity: 0.88f, MomentumRetention: 0.85f, CollisionRadiusMeters: 0.35f);

    public static ContactAttributes Quarterback { get; } = new(
        Strength: 0.52f, TackleTechnique: 0.20f, BlockTechnique: 0.30f, ShedTechnique: 0.20f,
        Balance: 0.68f, ContactStability: 0.58f, TackleReachMeters: 0.95f, Grip: 0.30f,
        Anticipation: 0.66f, BallSecurity: 0.62f, MomentumRetention: 0.50f, CollisionRadiusMeters: 0.36f);

    public static ContactAttributes Linebacker { get; } = new(
        Strength: 0.84f, TackleTechnique: 0.84f, BlockTechnique: 0.35f, ShedTechnique: 0.62f,
        Balance: 0.80f, ContactStability: 0.84f, TackleReachMeters: 1.12f, Grip: 0.80f,
        Anticipation: 0.78f, BallSecurity: 0.55f, MomentumRetention: 0.80f, CollisionRadiusMeters: 0.40f);

    public static ContactAttributes OffensiveLineman { get; } = new(
        Strength: 0.90f, TackleTechnique: 0.30f, BlockTechnique: 0.90f, ShedTechnique: 0.50f,
        Balance: 0.78f, ContactStability: 0.90f, TackleReachMeters: 1.08f, Grip: 0.60f,
        Anticipation: 0.70f, BallSecurity: 0.40f, MomentumRetention: 0.88f, CollisionRadiusMeters: 0.44f);

    public static ContactAttributes DefensiveLineman { get; } = new(
        Strength: 0.88f, TackleTechnique: 0.66f, BlockTechnique: 0.45f, ShedTechnique: 0.84f,
        Balance: 0.76f, ContactStability: 0.82f, TackleReachMeters: 1.10f, Grip: 0.70f,
        Anticipation: 0.72f, BallSecurity: 0.42f, MomentumRetention: 0.82f, CollisionRadiusMeters: 0.43f);

    public static ContactAttributes EdgeRusher { get; } = new(
        Strength: 0.84f, TackleTechnique: 0.76f, BlockTechnique: 0.44f, ShedTechnique: 0.86f,
        Balance: 0.79f, ContactStability: 0.82f, TackleReachMeters: 1.14f, Grip: 0.76f,
        Anticipation: 0.78f, BallSecurity: 0.46f, MomentumRetention: 0.82f, CollisionRadiusMeters: 0.41f);

    public static ContactAttributes Cornerback { get; } = new(
        Strength: 0.64f, TackleTechnique: 0.80f, BlockTechnique: 0.36f, ShedTechnique: 0.50f,
        Balance: 0.82f, ContactStability: 0.76f, TackleReachMeters: 1.08f, Grip: 0.78f,
        Anticipation: 0.82f, BallSecurity: 0.60f, MomentumRetention: 0.72f, CollisionRadiusMeters: 0.35f);

    public static ContactAttributes Safety { get; } = new(
        Strength: 0.76f, TackleTechnique: 0.85f, BlockTechnique: 0.42f, ShedTechnique: 0.58f,
        Balance: 0.82f, ContactStability: 0.82f, TackleReachMeters: 1.12f, Grip: 0.82f,
        Anticipation: 0.82f, BallSecurity: 0.62f, MomentumRetention: 0.78f, CollisionRadiusMeters: 0.37f);

    public static ContactAttributes TightEnd { get; } = new(
        Strength: 0.80f, TackleTechnique: 0.42f, BlockTechnique: 0.74f, ShedTechnique: 0.46f,
        Balance: 0.80f, ContactStability: 0.82f, TackleReachMeters: 1.06f, Grip: 0.62f,
        Anticipation: 0.72f, BallSecurity: 0.82f, MomentumRetention: 0.82f, CollisionRadiusMeters: 0.39f);
}

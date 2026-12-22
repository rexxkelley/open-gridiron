// SPDX-License-Identifier: GPL-3.0-only

namespace OpenGridiron.Client;

/// <summary>
/// Tunable feel of the presentation tackle, loaded with the rest of <see cref="GameplayFeelConfig"/> under
/// <c>tackling</c>. SI units; rates are muscle follow rates in radians per second (higher is stiffer).
/// </summary>
public sealed record TackleTuning
{
    public static TackleTuning Default { get; } = new();

    /// <summary>Least closing speed of the last stride: a tackler who is close lunges the rest of the way.</summary>
    public float LungeSpeed { get; init; } = 3.6f;

    /// <summary>How long before the bodies meet both men start getting ready for it.</summary>
    public float AnticipationSeconds { get; init; } = 0.34f;

    /// <summary>Furthest the live tackler may be drawn from his committed position to reach the carrier.</summary>
    public float MaximumWarpMeters { get; init; } = 0.95f;
    public int MaximumBodies { get; init; } = 4;

    /// <summary>Share of the closing speed the struck part of the body takes at once.</summary>
    public float ImpactResponse { get; init; } = 0.85f;
    public float MomentumBlendSeconds { get; init; } = 0.075f;
    public float LegDriveAcceleration { get; init; } = 5.5f;
    public float EngagedDrag { get; init; } = 1.1f;
    public float MinimumEngageSeconds { get; init; } = 0.10f;

    /// <summary>Furthest a body may be carried past its committed spot once the play is dead.</summary>
    public float MaximumCarryMeters { get; init; } = 2.1f;

    /// <summary>Speed difference between head height and the feet when balance goes.</summary>
    public float ToppleSpeed { get; init; } = 2.4f;
    public float TwistRadiansPerSecond { get; init; } = 3.0f;

    /// <summary>Playback rate of the paired finish clips.</summary>
    public float FinishSpeed { get; init; } = 1.2f;

    public float ReachRate { get; init; } = 34f;
    public float GripBreakMeters { get; init; } = 0.34f;
    public float GripHoldOnTurfSeconds { get; init; } = 0.28f;
    public float BallTuckRate { get; init; } = 30f;
    public float BraceRate { get; init; } = 20f;

    public float TrunkTone { get; init; } = 20f;
    public float NeckTone { get; init; } = 13f;
    public float LegTone { get; init; } = 9f;
    public float ArmTone { get; init; } = 11f;
    public float RestingTone { get; init; } = 0.14f;

    public float TurfStaticFriction { get; init; } = 1.25f;
    public float TurfSlidingFriction { get; init; } = 0.62f;
    public float TurfRestitution { get; init; } = 0.08f;
    public float RestingDamping { get; init; } = 5f;

    /// <summary>How fast a body on the turf loses its spin.</summary>
    public float TumbleDamping { get; init; } = 7f;
    public float MaximumFallSeconds { get; init; } = 2.4f;

    /// <summary>How far to the side of one another stacked bodies end up, and how briskly they roll there.</summary>
    public float PileSpacingMeters { get; init; } = 0.78f;
    public float PileRollAcceleration { get; init; } = 17f;

    /// <summary>Longest a bump without a grip stays physical before both men run on.</summary>
    public float BumpSeconds { get; init; } = 0.26f;
    public float ReleaseFadeSeconds { get; init; } = 0.24f;

    internal TackleTuning Validate()
    {
        foreach ((float value, float minimum, float maximum, string name) in new[]
                 {
                     (LungeSpeed, 0.5f, 9f, nameof(LungeSpeed)), (AnticipationSeconds, 0.05f, 1f, nameof(AnticipationSeconds)),
                     (MaximumWarpMeters, 0f, 1.5f, nameof(MaximumWarpMeters)),
                     (MaximumBodies, 2f, 6f, nameof(MaximumBodies)), (ImpactResponse, 0f, 2f, nameof(ImpactResponse)),
                     (MomentumBlendSeconds, 0.01f, 1f, nameof(MomentumBlendSeconds)),
                     (LegDriveAcceleration, 0f, 20f, nameof(LegDriveAcceleration)), (EngagedDrag, 0f, 10f, nameof(EngagedDrag)),
                     (MinimumEngageSeconds, 0f, 1f, nameof(MinimumEngageSeconds)),
                     (MaximumCarryMeters, 0.5f, 2.4f, nameof(MaximumCarryMeters)), (ToppleSpeed, 0f, 6f, nameof(ToppleSpeed)),
                     (TwistRadiansPerSecond, 0f, 10f, nameof(TwistRadiansPerSecond)), (FinishSpeed, 0.5f, 2f, nameof(FinishSpeed)), (ReachRate, 1f, 90f, nameof(ReachRate)),
                     (GripBreakMeters, 0.05f, 1f, nameof(GripBreakMeters)),
                     (GripHoldOnTurfSeconds, 0f, 3f, nameof(GripHoldOnTurfSeconds)), (BallTuckRate, 1f, 90f, nameof(BallTuckRate)),
                     (BraceRate, 0f, 90f, nameof(BraceRate)), (TrunkTone, 0f, 60f, nameof(TrunkTone)),
                     (NeckTone, 0f, 60f, nameof(NeckTone)), (LegTone, 0f, 60f, nameof(LegTone)), (ArmTone, 0f, 60f, nameof(ArmTone)),
                     (RestingTone, 0f, 1f, nameof(RestingTone)), (TurfStaticFriction, 0f, 4f, nameof(TurfStaticFriction)),
                     (TurfSlidingFriction, 0f, 4f, nameof(TurfSlidingFriction)), (TurfRestitution, 0f, 0.5f, nameof(TurfRestitution)),
                     (RestingDamping, 0f, 30f, nameof(RestingDamping)), (TumbleDamping, 0f, 30f, nameof(TumbleDamping)), (MaximumFallSeconds, 0.5f, 6f, nameof(MaximumFallSeconds)),
                     (PileSpacingMeters, 0f, 1.2f, nameof(PileSpacingMeters)),
                     (PileRollAcceleration, 0f, 40f, nameof(PileRollAcceleration)),
                     (BumpSeconds, 0.05f, 1f, nameof(BumpSeconds)), (ReleaseFadeSeconds, 0f, 1f, nameof(ReleaseFadeSeconds))
                 })
        {
            if (!(value >= minimum && value <= maximum))
            {
                throw new ArgumentOutOfRangeException(name,
                    FormattableString.Invariant($"Must be finite and between {minimum} and {maximum}."));
            }
        }

        return this;
    }
}

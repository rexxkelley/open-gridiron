// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Contact;

/// <summary>
/// Deterministic blocking engagements. A block is a sustained physical contest between two independently
/// simulated bodies: the blocker drives or anchors along his facing while the defender maintains, rushes,
/// redirects or sheds. Every call is stateless with respect to the world; the caller owns the
/// <see cref="EngagementState"/> and applies the bounded displacements and balance deltas.
/// </summary>
/// <remarks>
/// M3 blocking consumes no seeded draws. The <see cref="SplitMix64"/> reference is part of the frozen
/// contract signature and is left untouched, so the outcomes stream stays aligned with the tick order.
/// </remarks>
internal static class Blocking
{
    /// <summary>Absolute cap on either body's planar displacement from one blocking call, in meters.</summary>
    internal const float MaximumDisplacementMetersPerTick = 0.05f;

    /// <summary>Displacement is additionally limited to this planar speed multiplied by the tick length.</summary>
    internal const float MaximumEngagementSpeedMetersPerSecond = 1.5f;

    /// <summary>Reach beyond the touching collision discs at which a sustained engagement breaks, in meters.</summary>
    internal const float EngagementReachMeters = 0.55f;

    /// <summary>Absolute cap on either balance delta reported by one blocking call.</summary>
    internal const float MaximumBalanceDeltaPerTick = 0.05f;

    private const float MinimumTickSeconds = 0.0001f;
    private const float MaximumTickSeconds = 0.25f;
    private const float MaximumPositionMeters = 10_000f;
    private const float MaximumSpeedMetersPerSecond = 1_000f;

    private const float LeverageEnterThreshold = 0.08f;
    private const float LeverageReleaseThreshold = 0.04f;
    private const float LeverageDirectSwitchThreshold = 0.12f;
    private const float ShedThreshold = 0.06f;
    private const float FlooredBalance = 0.2f;

    private const float MaximumDriveSpeedMetersPerSecond = 1.25f;
    private const float ImpactSpeedPerApproachMetersPerSecond = 0.06f;
    private const float MaximumImpactSpeedMetersPerSecond = 0.6f;
    private const float MaximumLateralCueSpeedMetersPerSecond = 0.9f;
    private const float LateralCueGain = 0.18f;
    private const float MaximumRushSpeedMetersPerSecond = 1.35f;

    /// <summary>
    /// Establishes an engagement from an explicit <see cref="ContactActionKind.Block"/> intent. The manifold
    /// must describe the blocker/defender pair this tick; either slot order is accepted. Initial leverage
    /// combines facing, contact orientation, approach momentum, technique and current balance.
    /// </summary>
    internal static BlockResult Engage(
        in ContactBody blocker,
        in ContactBody defender,
        ContactIntent intent,
        in ContactManifold manifold,
        float dt,
        ref SplitMix64 random)
    {
        ValidateTick(dt, nameof(dt));
        ValidateBody(blocker, nameof(blocker));
        ValidateBody(defender, nameof(defender));
        ValidatePair(blocker, defender, nameof(defender));
        ValidateBlockIntent(intent, defender.Player, nameof(intent));
        ValidateManifold(manifold, blocker, defender, nameof(manifold));
        if (blocker.Status == ContactStatus.Downed || defender.Status == ContactStatus.Downed)
        {
            throw new ArgumentException("A downed body cannot establish a blocking engagement.", nameof(defender));
        }

        Vector2 normal = manifold.FirstSlot == blocker.Slot
            ? manifold.Normal
            : -manifold.Normal;
        Vector2 blockerVelocity = Planar(blocker.VelocityMetersPerSecond);
        Vector2 defenderVelocity = Planar(defender.VelocityMetersPerSecond);

        // Momentum transfer uses each body's own approach so a charging defender pushes the blocker
        // backward instead of the pair always moving toward the defender.
        float blockerApproach = MathF.Max(0, Vector2.Dot(blockerVelocity, normal));
        float defenderApproach = MathF.Max(0, Vector2.Dot(-defenderVelocity, normal));
        float missingClosing = MathF.Max(
            0, manifold.ClosingSpeedMetersPerSecond - blockerApproach - defenderApproach);
        blockerApproach += missingClosing;
        float blockerImpactSpeed = MathF.Min(
            MaximumImpactSpeedMetersPerSecond,
            blockerApproach * ImpactSpeedPerApproachMetersPerSecond);
        float defenderImpactSpeed = MathF.Min(
            MaximumImpactSpeedMetersPerSecond,
            defenderApproach * ImpactSpeedPerApproachMetersPerSecond);
        Vector3 normal3 = new(normal.X, normal.Y, 0);
        Vector3 blockerImpact = normal3 * (blockerImpactSpeed * dt);
        Vector3 defenderImpact = -normal3 * (defenderImpactSpeed * dt);
        float anchorEffort = MathF.Max(0, -intent.Aggressiveness);
        // A blocker bracing backward absorbs part of a charging defender's momentum.
        float anchorAbsorption = 1 - 0.5f * anchorEffort;

        Vector3 blockerDisplacement = -blockerImpact * 0.15f + defenderImpact * anchorAbsorption;
        Vector3 defenderDisplacement = blockerImpact - defenderImpact * 0.15f;

        float driveSpeed = DriveSpeed(blocker, defender, intent.Aggressiveness);
        if (driveSpeed > 0)
        {
            Vector3 drive = Forward3(blocker.HeadingRadians) * (driveSpeed * dt);
            blockerDisplacement += drive;
            defenderDisplacement += drive;
        }

        float score = LeverageScore(blocker, defender, normal);
        if (PredicateMargins.Observer is not null)
        {
            PredicateMargins.Observe(MarginSite.BlockEngageLeverage, defender.Player.Value,
                score, score >= 0f ? LeverageEnterThreshold : -LeverageEnterThreshold);
        }
        EngagementLeverage leverage = InitialLeverage(score);
        float impactBalance = MathF.Min(0.02f, 0.5f * (blockerImpactSpeed + defenderImpactSpeed) * 0.05f);
        float blockerBalanceDelta = -0.5f * impactBalance;
        float defenderBalanceDelta = -0.5f * impactBalance;
        if (leverage == EngagementLeverage.BlockerAdvantage)
        {
            defenderBalanceDelta -= impactBalance;
        }
        else if (leverage == EngagementLeverage.DefenderAdvantage)
        {
            blockerBalanceDelta -= impactBalance;
        }

        blockerDisplacement = BoundDisplacement(blockerDisplacement, dt);
        defenderDisplacement = BoundDisplacement(defenderDisplacement, dt);
        return new BlockResult(
            true,
            false,
            leverage,
            ContactStatus.Engaged,
            ContactStatus.Engaged,
            BoundBalanceDelta(blockerBalanceDelta),
            BoundBalanceDelta(defenderBalanceDelta),
            blockerDisplacement,
            defenderDisplacement);
    }

    /// <summary>
    /// Whether a block puts the defender on the ground: a heavier man arriving fast on one who is not squared up to
    /// him, or two blockers driving a man whose balance has run out. Deterministic and rare by construction.
    /// </summary>
    internal static bool Floors(in ContactBody blocker, in ContactBody defender, float approachMetersPerSecond,
        float defenderBalance, EngagementLeverage leverage, bool doubleTeamed = false)
    {
        if (doubleTeamed && leverage == EngagementLeverage.BlockerAdvantage && defenderBalance < FlooredBalance)
        {
            return true;
        }

        Vector2 offset = Planar(blocker.PositionMeters) - Planar(defender.PositionMeters);
        float square = offset.LengthSquared() > 0.0001f
            ? Vector2.Dot(Forward(defender.HeadingRadians), Vector2.Normalize(offset))
            : 1;
        if (square < -0.35f)
        {
            // From behind it is a push in the back, not a pancake.
            return false;
        }

        square = MathF.Max(0, square);
        float blow = approachMetersPerSecond *
            Math.Clamp(blocker.MassKilograms / defender.MassKilograms, 0.8f, 1.3f) *
            (0.85f + 0.15f * blocker.Attributes.Strength);
        float stand = 3.4f + 1.9f * square + 1.1f * defender.Attributes.ContactStability * defenderBalance;
        return blow > stand;
    }

    /// <summary>How likely a blocker with the upper hand is to end it, each time a sustained block is looked at.</summary>
    internal static float FinishChance(in ContactBody blocker, in ContactBody defender, Vector2 normal, float aggressiveness, bool doubleTeamed)
    {
        float score = SustainLeverageScore(blocker, defender, normal, aggressiveness);
        float shaken = 1f - defender.Balance;
        return Math.Clamp((aggressiveness > 0 ? 0.008f : 0.002f) + 0.04f * MathF.Max(0f, score - 0.05f) + 0.12f * shaken + (doubleTeamed ? 0.008f : 0f), 0f, 0.3f);
    }

    /// <summary>How likely a shed is to take the blocker off his feet: strength and weight, and how shaken he already is.</summary>
    internal static float ShedFinishChance(in ContactBody blocker, in ContactBody defender, RushTechnique rush)
    {
        float edge = defender.Attributes.Strength - blocker.Attributes.Strength +
            Math.Clamp((defender.MassKilograms - blocker.MassKilograms) / 160f, -0.2f, 0.2f);
        float shaken = 1f - blocker.Balance;
        return rush switch
        {
            RushTechnique.None => 0f,
            RushTechnique.Bull => Math.Clamp(0.04f + 0.25f * edge + 0.3f * shaken, 0.01f, 0.35f),
            _ => Math.Clamp(0.018f + 0.12f * edge + 0.25f * shaken, 0.005f, 0.3f)
        };
    }

    /// <summary>
    /// Advances an established engagement. Positive blocker aggressiveness drives the pair forward,
    /// negative aggressiveness anchors against displacement and neutral aggressiveness maintains. A
    /// defender's <see cref="ContactActionKind.Shed"/> intent selects bull, speed or rip/swim pressure from
    /// its aggressiveness. The engagement ends when the defender separates beyond reach or wins a shed.
    /// </summary>
    internal static BlockResult Sustain(
        in ContactBody blocker,
        in ContactBody defender,
        in EngagementState engagement,
        ContactIntent blockerIntent,
        ContactIntent defenderIntent,
        float dt,
        ref SplitMix64 random,
        bool doubleTeamed = false,
        float rushFatigueBonus = 0f,
        MoveIntent? manualRush = null,
        float engagementSeconds = 0f)
    {
        ValidateTick(dt, nameof(dt));
        ValidateBody(blocker, nameof(blocker));
        ValidateBody(defender, nameof(defender));
        ValidatePair(blocker, defender, nameof(defender));
        ValidateEngagement(engagement, blocker, defender, nameof(engagement));
        ValidateSustainIntent(blockerIntent, ContactActionKind.Block, defender.Player, nameof(blockerIntent));
        ValidateSustainIntent(defenderIntent, ContactActionKind.Shed, null, nameof(defenderIntent));

        if (blocker.Status == ContactStatus.Downed || defender.Status == ContactStatus.Downed)
        {
            return Disengaged(false, 0, 0, Vector3.Zero, Vector3.Zero, dt);
        }

        Vector2 offset = Planar(defender.PositionMeters) - Planar(blocker.PositionMeters);
        float gap = offset.Length();
        float reach = blocker.CollisionRadiusMeters + defender.CollisionRadiusMeters + EngagementReachMeters;
        if (float.IsFinite(gap))
        {
            PredicateMargins.Observe(MarginSite.BlockEngagementReach, defender.Player.Value, gap, reach);
        }
        if (!float.IsFinite(gap) || gap > reach)
        {
            return Disengaged(false, 0, 0, Vector3.Zero, Vector3.Zero, dt);
        }

        Vector2 normal = gap > 0.0001f ? offset / gap : Forward(blocker.HeadingRadians);
        Vector2 tangent = Perpendicular(normal);
        Vector3 normal3 = new(normal.X, normal.Y, 0);
        Vector3 tangent3 = new(tangent.X, tangent.Y, 0);

        Vector3 blockerDisplacement = Vector3.Zero;
        Vector3 defenderDisplacement = Vector3.Zero;
        float blockerBalanceDelta = 0;
        float defenderBalanceDelta = 0;

        // Run blocking drives the pair along the blocker's facing. Pass protection anchors instead, so
        // the same model covers both without a drill-specific branch.
        float driveSpeed = DriveSpeed(blocker, defender, blockerIntent.Aggressiveness);
        if (driveSpeed > 0)
        {
            Vector3 drive = Forward3(blocker.HeadingRadians) * (driveSpeed * dt);
            blockerDisplacement += drive;
            defenderDisplacement += drive;
            defenderBalanceDelta -= 0.0015f * driveSpeed;
            blockerBalanceDelta -= 0.0005f * driveSpeed;
        }

        // Lateral cues come from the bodies' current velocities. Applying a fraction to both bodies lets
        // the blocker redirect without locking the pair into a shared pose.
        Vector2 lateralVelocity =
            0.6f * Planar(defender.VelocityMetersPerSecond) + 0.4f * Planar(blocker.VelocityMetersPerSecond);
        float lateralCue = Vector2.Dot(lateralVelocity, tangent);
        if (MathF.Abs(lateralCue) > 0.01f)
        {
            float lateralSpeed = Math.Clamp(
                MathF.Abs(lateralCue) * LateralCueGain, 0, MaximumLateralCueSpeedMetersPerSecond);
            Vector3 lateral = tangent3 * (MathF.Sign(lateralCue) * lateralSpeed * dt);
            blockerDisplacement += lateral * 0.75f;
            defenderDisplacement += lateral;
            blockerBalanceDelta -= 0.0002f * lateralSpeed;
            defenderBalanceDelta -= 0.0004f * lateralSpeed;
        }

        RushTechnique rush = RushTechnique.None;
        float rushSide = 0;
        float leverageScore = SustainLeverageScore(
            blocker, defender, normal, blockerIntent.Aggressiveness);
        if (defenderIntent.Kind == ContactActionKind.Shed)
        {
            RushTechnique technique = ClassifyRush(defenderIntent.Aggressiveness);
            float side = RushSide(defender, tangent);
            float margin = RushMargin(
                blocker, defender, tangent, blockerIntent.Aggressiveness,
                defenderIntent.Aggressiveness, engagement.Leverage, doubleTeamed) + rushFatigueBonus;
            if (manualRush is { } move)
            {
                Vector2 direction = new(move.Longitudinal, move.Lateral);
                float lateral = Vector2.Dot(direction, tangent);
                if (MathF.Abs(lateral) >= 0.15f)
                {
                    side = MathF.Sign(lateral);
                }

                margin += ManualRushAdjustment(blocker, defender, technique, direction, normal, tangent,
                    side, engagementSeconds);
            }

            // The tangent is the blocker's left, which is the right hand of the man facing him.
            (rush, rushSide) = (technique, side);
            PredicateMargins.Observe(MarginSite.ShedRushMargin, defender.Player.Value, margin, ShedThreshold);
            bool shed = margin > ShedThreshold;
            float rushScale = MaximumRushSpeedMetersPerSecond * dt;
            if (shed)
            {
                ApplyShedDisplacement(
                    technique, side, rushScale, normal3, tangent3, ref blockerDisplacement,
                    ref defenderDisplacement);
                blockerBalanceDelta -= 0.035f;
                defenderBalanceDelta -= 0.004f;
                return Disengaged(
                    true, blockerBalanceDelta, defenderBalanceDelta, blockerDisplacement,
                    defenderDisplacement, dt) with
                { Rush = rush, RushSide = rushSide };
            }

            float pressureScale = rushScale * Math.Clamp(MathF.Abs(margin) * 2, 0.15f, 0.6f);
            ApplyRushPressure(
                technique, side, pressureScale, normal3, tangent3, ref blockerDisplacement,
                ref defenderDisplacement);
            defenderBalanceDelta -= 0.004f;
            PredicateMargins.ObserveScaled(MarginSite.BlockRushBalance, defender.Player.Value, margin, 0.0, 1.0);
            blockerBalanceDelta -= margin > 0 ? 0.008f : 0.002f;
            // A defender who is winning the technique contest gradually erodes leverage and blocker balance
            // rather than snapping to DefenderAdvantage on tick 1.
            PredicateMargins.Observe(MarginSite.BlockRushPressure, defender.Player.Value, margin, 0.025f);
            if (margin > 0.025f)
            {
                leverageScore = MathF.Min(leverageScore, -0.09f);
            }
            else
            {
                PredicateMargins.Observe(MarginSite.BlockRushPushback, defender.Player.Value, margin, -ShedThreshold);
                if (margin < -ShedThreshold)
                {
                    leverageScore = MathF.Max(leverageScore, 0.09f);
                }
                else
                {
                    leverageScore -= Math.Clamp(margin * 1.8f, -0.14f, 0.14f);
                }
            }
        }

        if (PredicateMargins.Observer is not null)
        {
            ObserveTransitionLeverage(engagement.Leverage, leverageScore, defender.Player.Value);
        }
        EngagementLeverage leverage = TransitionLeverage(engagement.Leverage, leverageScore);
        blockerDisplacement = BoundDisplacement(blockerDisplacement, dt);
        defenderDisplacement = BoundDisplacement(defenderDisplacement, dt);
        return new BlockResult(
            true,
            false,
            leverage,
            ContactStatus.Engaged,
            ContactStatus.Engaged,
            BoundBalanceDelta(blockerBalanceDelta),
            BoundBalanceDelta(defenderBalanceDelta),
            blockerDisplacement,
            defenderDisplacement)
        { Rush = rush, RushSide = rushSide };
    }

    private static BlockResult Disengaged(
        bool shed,
        float blockerBalanceDelta,
        float defenderBalanceDelta,
        Vector3 blockerDisplacement,
        Vector3 defenderDisplacement,
        float dt)
    {
        return new BlockResult(
            false,
            shed,
            EngagementLeverage.Neutral,
            ContactStatus.Open,
            ContactStatus.Open,
            BoundBalanceDelta(blockerBalanceDelta),
            BoundBalanceDelta(defenderBalanceDelta),
            BoundDisplacement(blockerDisplacement, dt),
            BoundDisplacement(defenderDisplacement, dt));
    }

    /// <summary>
    /// Blocker/defender leverage in [-1, 1]. Facing and contact orientation carry the largest weight,
    /// followed by block/shed technique and then strength, so a smaller technician with position can
    /// hold a stronger defender who is poorly aligned.
    /// </summary>
    private static float LeverageScore(in ContactBody blocker, in ContactBody defender, Vector2 normal)
    {
        Vector2 blockerForward = Forward(blocker.HeadingRadians);
        Vector2 defenderForward = Forward(defender.HeadingRadians);
        float blockerPosition = Math.Clamp(Vector2.Dot(blockerForward, normal), -1, 1);
        float defenderPosition = Math.Clamp(Vector2.Dot(defenderForward, -normal), -1, 1);
        float positionEdge = 0.5f * (blockerPosition - defenderPosition);
        float momentumEdge = Math.Clamp(
            (Vector2.Dot(Planar(blocker.VelocityMetersPerSecond), normal) -
             Vector2.Dot(Planar(defender.VelocityMetersPerSecond), normal)) / 6, -1, 1);
        float techniqueEdge =
            0.65f * (blocker.Attributes.BlockTechnique - defender.Attributes.ShedTechnique) +
            0.20f * (blocker.Attributes.ContactStability - defender.Attributes.ContactStability) +
            0.15f * (blocker.Attributes.Balance - defender.Attributes.Balance);
        float strengthEdge = blocker.Attributes.Strength - defender.Attributes.Strength;
        float balanceEdge = Math.Clamp((blocker.Balance - defender.Balance) * 2, -1, 1);
        return Math.Clamp(
            0.32f * positionEdge + 0.16f * momentumEdge + 0.30f * techniqueEdge +
            0.10f * strengthEdge + 0.12f * balanceEdge, -1, 1);
    }

    private static float SustainLeverageScore(
        in ContactBody blocker,
        in ContactBody defender,
        Vector2 normal,
        float blockerAggressiveness)
    {
        float score = LeverageScore(blocker, defender, normal);
        float powerEdge = PowerEdge(blocker, defender);
        if (blockerAggressiveness > 0)
        {
            score += 0.10f * blockerAggressiveness * powerEdge;
        }
        else if (blockerAggressiveness < 0)
        {
            score += 0.08f * -blockerAggressiveness * powerEdge;
        }

        return Math.Clamp(score, -1, 1);
    }

    private static EngagementLeverage InitialLeverage(float score) => score switch
    {
        > LeverageEnterThreshold => EngagementLeverage.BlockerAdvantage,
        < -LeverageEnterThreshold => EngagementLeverage.DefenderAdvantage,
        _ => EngagementLeverage.Neutral
    };

    private static void ObserveTransitionLeverage(EngagementLeverage current, float score, int actor)
    {
        switch (current)
        {
            case EngagementLeverage.BlockerAdvantage:
                PredicateMargins.Observe(MarginSite.BlockTransitionLeverage, actor, score, -LeverageDirectSwitchThreshold);
                PredicateMargins.Observe(MarginSite.BlockTransitionLeverage, actor, score, -LeverageReleaseThreshold);
                break;
            case EngagementLeverage.DefenderAdvantage:
                PredicateMargins.Observe(MarginSite.BlockTransitionLeverage, actor, score, LeverageDirectSwitchThreshold);
                PredicateMargins.Observe(MarginSite.BlockTransitionLeverage, actor, score, LeverageReleaseThreshold);
                break;
            default:
                PredicateMargins.Observe(MarginSite.BlockTransitionLeverage, actor, score,
                    score >= 0f ? LeverageEnterThreshold : -LeverageEnterThreshold);
                break;
        }
    }

    private static EngagementLeverage TransitionLeverage(EngagementLeverage current, float score) => current switch
    {
        EngagementLeverage.BlockerAdvantage when score < -LeverageDirectSwitchThreshold =>
            EngagementLeverage.DefenderAdvantage,
        EngagementLeverage.BlockerAdvantage when score < -LeverageReleaseThreshold =>
            EngagementLeverage.Neutral,
        EngagementLeverage.BlockerAdvantage => EngagementLeverage.BlockerAdvantage,
        EngagementLeverage.DefenderAdvantage when score > LeverageDirectSwitchThreshold =>
            EngagementLeverage.BlockerAdvantage,
        EngagementLeverage.DefenderAdvantage when score > LeverageReleaseThreshold =>
            EngagementLeverage.Neutral,
        EngagementLeverage.DefenderAdvantage => EngagementLeverage.DefenderAdvantage,
        _ when score > LeverageEnterThreshold => EngagementLeverage.BlockerAdvantage,
        _ when score < -LeverageEnterThreshold => EngagementLeverage.DefenderAdvantage,
        _ => EngagementLeverage.Neutral
    };

    private static float DriveSpeed(in ContactBody blocker, in ContactBody defender, float aggressiveness)
    {
        if (aggressiveness <= 0)
        {
            return 0;
        }

        Vector2 blockerForward = Forward(blocker.HeadingRadians);
        Vector2 normal = Planar(defender.PositionMeters) - Planar(blocker.PositionMeters);
        float alignment = normal.LengthSquared() > 0.0001f
            ? MathF.Max(0, Vector2.Dot(blockerForward, Vector2.Normalize(normal)))
            : 0;
        float power = DrivePower(blocker);
        float resistance = DriveResistance(defender);
        float ratio = power / (power + resistance + 0.0001f);
        float efficiency = Math.Clamp(0.35f + 0.65f * ratio, 0.35f, 1);
        float traction = Math.Clamp(blocker.GroundTraction / 1.2f, 0.08f, 1);
        return MaximumDriveSpeedMetersPerSecond * aggressiveness * traction * efficiency * alignment;
    }

    private static float PowerEdge(in ContactBody blocker, in ContactBody defender)
    {
        float power = DrivePower(blocker);
        float resistance = DriveResistance(defender);
        return Math.Clamp((power - resistance) / (power + resistance + 0.0001f), -1, 1);
    }

    private static float DrivePower(in ContactBody body) =>
        0.45f * body.Attributes.Strength +
        0.35f * body.Attributes.BlockTechnique +
        0.20f * body.Attributes.ContactStability;

    private static float DriveResistance(in ContactBody body)
    {
        float traction = Math.Clamp(body.GroundTraction / 1.2f, 0.08f, 1);
        return (0.45f * body.Attributes.Strength +
                0.30f * body.Attributes.ContactStability +
                0.25f * body.Attributes.Balance) *
               (0.75f + 0.25f * traction) *
               (0.80f + 0.20f * body.Balance);
    }

    private static RushTechnique ClassifyRush(float aggressiveness) =>
        aggressiveness <= -0.5f
            ? RushTechnique.Bull
            : aggressiveness >= 0.5f
                ? RushTechnique.Speed
                : RushTechnique.Rip;

    private static float RushMargin(
        in ContactBody blocker,
        in ContactBody defender,
        Vector2 tangent,
        float blockerAggressiveness,
        float aggressiveness,
        EngagementLeverage leverage,
        bool doubleTeamed = false)
    {
        float defenderCondition = 0.85f + 0.15f * defender.Balance;
        float blockerCondition = 0.85f + 0.15f * blocker.Balance;
        float anchor = MathF.Max(0, -blockerAggressiveness);
        float anchorEffort = 0.55f + 0.45f * anchor;
        // Pass protection gets stronger anchor resistance against speed and rip moves while staying
        // contestable in 1-on-1 pass rush battles; run blocking retains leverage without tick-1 sheds.
        float anchorGuard = 0.94f + 0.045f * anchor;
        float margin;
        switch (ClassifyRush(aggressiveness))
        {
            case RushTechnique.Bull:
                {
                    float defenderScore =
                        (0.65f * defender.Attributes.Strength +
                         0.20f * defender.Attributes.ContactStability +
                         0.15f * defender.Attributes.BlockTechnique) * defenderCondition;
                    float blockerScore =
                        (0.55f * blocker.Attributes.Strength +
                         0.25f * blocker.Attributes.BlockTechnique +
                         0.20f * blocker.Attributes.ContactStability) *
                        anchorEffort * blockerCondition;
                    float massEdge = Math.Clamp((defender.MassKilograms - blocker.MassKilograms) / 160, -0.25f, 0.25f);
                    margin = defenderScore + massEdge - blockerScore;
                    break;
                }

            case RushTechnique.Speed:
                {
                    float lateralSpeed = MathF.Abs(
                        Vector2.Dot(Planar(defender.VelocityMetersPerSecond), tangent));
                    float edge = Math.Clamp(lateralSpeed / 6, 0, 1);
                    float defenderScore =
                        (0.45f * defender.Attributes.Anticipation +
                         0.30f * defender.Attributes.MomentumRetention +
                         0.25f * defender.Attributes.ShedTechnique) * (0.85f + 0.15f * edge);
                    float blockerScore =
                        0.45f * blocker.Attributes.Balance +
                        0.30f * blocker.Attributes.ContactStability +
                        0.25f * blocker.Attributes.BlockTechnique;
                    blockerScore *= anchorGuard;
                    float massEdge = Math.Clamp((blocker.MassKilograms - defender.MassKilograms) / 260, -0.14f, 0.14f);
                    margin = defenderScore * defenderCondition + massEdge - blockerScore * blockerCondition;
                    break;
                }

            default:
                {
                    float defenderScore =
                        0.55f * defender.Attributes.ShedTechnique +
                        0.25f * defender.Attributes.Grip +
                        0.20f * defender.Attributes.Anticipation;
                    float blockerScore =
                        0.55f * blocker.Attributes.BlockTechnique +
                        0.30f * blocker.Attributes.Grip +
                        0.15f * blocker.Attributes.Balance;
                    blockerScore *= anchorGuard;
                    margin = defenderScore * defenderCondition - blockerScore * blockerCondition;
                    break;
                }
        }

        float leverageBonus = leverage switch
        {
            EngagementLeverage.DefenderAdvantage => 0.12f,
            EngagementLeverage.BlockerAdvantage => -0.12f,
            _ => 0
        };
        if (doubleTeamed)
        {
            // Coordinated double-team substantially bolsters interior resistance without making sheds impossible.
            leverageBonus -= 0.14f;
        }

        return margin + leverageBonus;
    }

    private static float RushSide(in ContactBody defender, Vector2 tangent)
    {
        float cue = Vector2.Dot(Planar(defender.VelocityMetersPerSecond), tangent);
        if (MathF.Abs(cue) < 0.05f)
        {
            cue = Vector2.Dot(Forward(defender.HeadingRadians), tangent);
        }

        return cue < -0.05f ? -1 : 1;
    }

    private static float ManualRushAdjustment(in ContactBody blocker, in ContactBody defender,
        RushTechnique technique, Vector2 direction, Vector2 normal, Vector2 tangent,
        float side, float engagementSeconds)
    {
        // The first instant of the block belongs to its impact. A settled engagement has a
        // counter window, then the blocker can re-anchor unless the rusher has made an angle.
        float timing = engagementSeconds switch
        {
            < 0.10f => -0.28f,
            <= 0.42f => 0.045f,
            _ => -0.025f
        };
        if (technique == RushTechnique.Bull)
        {
            float drive = Vector2.Dot(direction, -normal);
            float closing = Vector2.Dot(Planar(defender.VelocityMetersPerSecond), -normal);
            return timing + 0.18f * drive + Math.Clamp(closing * 0.035f, -0.09f, 0.09f) - 0.10f;
        }

        float angle = side * Vector2.Dot(direction, tangent);
        float blockerMirror = side * Vector2.Dot(Planar(blocker.VelocityMetersPerSecond), tangent);
        float redirect = side * Vector2.Dot(Planar(defender.VelocityMetersPerSecond), tangent);
        float lane = Math.Clamp((redirect - blockerMirror) * 0.055f, -0.20f, 0.20f);
        return timing + lane + 0.13f * angle - (technique == RushTechnique.Speed ? 0.10f : 0.055f);
    }

    private static void ApplyShedDisplacement(
        RushTechnique technique,
        float side,
        float scale,
        Vector3 normal,
        Vector3 tangent,
        ref Vector3 blockerDisplacement,
        ref Vector3 defenderDisplacement)
    {
        switch (technique)
        {
            case RushTechnique.Bull:
                blockerDisplacement += -normal * scale;
                defenderDisplacement += -normal * (0.55f * scale);
                break;
            case RushTechnique.Speed:
                defenderDisplacement += tangent * (side * scale) - normal * (0.15f * scale);
                blockerDisplacement += tangent * (side * 0.30f * scale);
                break;
            default:
                defenderDisplacement += tangent * (side * 0.55f * scale) - normal * (0.35f * scale);
                blockerDisplacement += tangent * (side * 0.20f * scale);
                break;
        }
    }

    private static void ApplyRushPressure(
        RushTechnique technique,
        float side,
        float scale,
        Vector3 normal,
        Vector3 tangent,
        ref Vector3 blockerDisplacement,
        ref Vector3 defenderDisplacement)
    {
        switch (technique)
        {
            case RushTechnique.Bull:
                blockerDisplacement += -normal * scale;
                defenderDisplacement += -normal * (0.25f * scale);
                break;
            case RushTechnique.Speed:
                defenderDisplacement += tangent * (side * scale) - normal * (0.10f * scale);
                blockerDisplacement += tangent * (side * 0.45f * scale);
                break;
            default:
                defenderDisplacement += tangent * (side * 0.35f * scale) - normal * (0.15f * scale);
                blockerDisplacement += tangent * (side * 0.15f * scale);
                break;
        }
    }

    private static Vector3 BoundDisplacement(Vector3 displacement, float dt)
    {
        float limit = MathF.Min(
            MaximumDisplacementMetersPerTick, MaximumEngagementSpeedMetersPerSecond * dt);
        float lengthSquared = displacement.LengthSquared();
        if (!float.IsFinite(lengthSquared))
        {
            return Vector3.Zero;
        }

        if (lengthSquared <= limit * limit)
        {
            return displacement;
        }

        return displacement * (limit / MathF.Sqrt(lengthSquared));
    }

    private static float BoundBalanceDelta(float delta) =>
        float.IsFinite(delta) ? Math.Clamp(delta, -MaximumBalanceDeltaPerTick, MaximumBalanceDeltaPerTick) : 0;

    private static Vector2 Forward(double headingRadians)
    {
        var forward = new Vector2((float)SimMath.Cos(headingRadians), (float)SimMath.Sin(headingRadians));
        float length = forward.Length();
        return length > 0.0001f ? forward / length : Vector2.UnitX;
    }

    private static Vector3 Forward3(double headingRadians)
    {
        Vector2 forward = Forward(headingRadians);
        return new Vector3(forward.X, forward.Y, 0);
    }

    private static Vector2 Perpendicular(Vector2 normal) => new(-normal.Y, normal.X);

    private static Vector2 Planar(Vector3 value) => new(value.X, value.Y);

    private static void ValidateTick(float dt, string parameterName)
    {
        if (!float.IsFinite(dt) || dt < MinimumTickSeconds || dt > MaximumTickSeconds)
        {
            throw new ArgumentException(
                "A blocking step needs a finite positive tick length within the supported range.",
                parameterName);
        }
    }

    private static void ValidatePair(in ContactBody blocker, in ContactBody defender, string parameterName)
    {
        if (blocker.Slot == defender.Slot || blocker.Player == defender.Player)
        {
            throw new ArgumentException("A blocking pair needs two distinct bodies.", parameterName);
        }
    }

    private static void ValidateBody(in ContactBody body, string parameterName)
    {
        if (body.Slot < 0 || body.Player.Value <= 0)
        {
            throw new ArgumentException("A contact body needs a nonnegative slot and a positive player ID.",
                parameterName);
        }

        if (!IsBounded(body.PositionMeters, MaximumPositionMeters) ||
            !IsBounded(body.VelocityMetersPerSecond, MaximumSpeedMetersPerSecond) ||
            !double.IsFinite(body.HeadingRadians))
        {
            throw new ArgumentException("A blocking body needs a finite bounded pose and velocity.", parameterName);
        }

        if (!float.IsFinite(body.MassKilograms) || body.MassKilograms is <= 0 or > 500 ||
            !float.IsFinite(body.CollisionRadiusMeters) || body.CollisionRadiusMeters is <= 0 or > 1 ||
            !float.IsFinite(body.GroundTraction) || body.GroundTraction is <= 0 or > 5 ||
            !float.IsFinite(body.HeightMeters) || body.HeightMeters is <= 0 or > 3)
        {
            throw new ArgumentException("A blocking body needs finite positive physical properties.", parameterName);
        }

        if (body.Attributes is null)
        {
            throw new ArgumentException("A blocking body needs contact attributes.", parameterName);
        }

        if (!Enum.IsDefined(body.Status) || !float.IsFinite(body.Balance) || body.Balance is < 0 or > 1)
        {
            throw new ArgumentException("A blocking body needs a defined status and bounded balance.", parameterName);
        }

        ValidateAttributes(body.Attributes, parameterName);
    }

    private static void ValidateAttributes(ContactAttributes attributes, string parameterName)
    {
        if (!IsUnit(attributes.Strength) || !IsUnit(attributes.TackleTechnique) ||
            !IsUnit(attributes.BlockTechnique) || !IsUnit(attributes.ShedTechnique) ||
            !IsUnit(attributes.Balance) || !IsUnit(attributes.ContactStability) ||
            !IsUnit(attributes.Grip) || !IsUnit(attributes.Anticipation) ||
            !IsUnit(attributes.BallSecurity) || !IsUnit(attributes.MomentumRetention) ||
            !float.IsFinite(attributes.TackleReachMeters) ||
            attributes.TackleReachMeters is < 0.6f or > 1.6f ||
            !float.IsFinite(attributes.CollisionRadiusMeters) ||
            attributes.CollisionRadiusMeters is < 0.2f or > 0.6f)
        {
            throw new ArgumentException("Contact attributes must use bounded normalized values.", parameterName);
        }
    }

    private static void ValidateBlockIntent(ContactIntent intent, PlayerId defender, string parameterName)
    {
        if (!Enum.IsDefined(intent.Kind) || intent.Kind != ContactActionKind.Block)
        {
            throw new ArgumentException("A blocking engagement needs an explicit Block intent.", parameterName);
        }

        if (intent.Target is null || intent.Target.Value != defender)
        {
            throw new ArgumentException("A Block intent must target the engaged defender.", parameterName);
        }

        ValidateEffort(intent.Aggressiveness, parameterName);
    }

    private static void ValidateSustainIntent(
        ContactIntent intent,
        ContactActionKind allowed,
        PlayerId? target,
        string parameterName)
    {
        if (!Enum.IsDefined(intent.Kind))
        {
            throw new ArgumentException("The contact intent uses an unknown action kind.", parameterName);
        }

        if (intent.Kind == ContactActionKind.None)
        {
            if (intent.Target is not null || intent.Aggressiveness != 0)
            {
                throw new ArgumentException("A None intent must not carry a target or effort.", parameterName);
            }

            return;
        }

        if (intent.Kind != allowed)
        {
            throw new ArgumentException(
                $"The {allowed} engagement cannot consume a {intent.Kind} intent here.", parameterName);
        }

        if (intent.Target != target)
        {
            throw new ArgumentException("The intent target does not match the engagement.", parameterName);
        }

        ValidateEffort(intent.Aggressiveness, parameterName);
    }

    private static void ValidateEffort(float aggressiveness, string parameterName)
    {
        if (!float.IsFinite(aggressiveness) || aggressiveness is < -1 or > 1)
        {
            throw new ArgumentException("Contact effort must be finite and in [-1, 1].", parameterName);
        }
    }

    private static void ValidateEngagement(
        EngagementState engagement,
        in ContactBody blocker,
        in ContactBody defender,
        string parameterName)
    {
        if (engagement.BlockerSlot != blocker.Slot ||
            engagement.DefenderSlot != defender.Slot ||
            engagement.BlockerSlot == engagement.DefenderSlot ||
            engagement.StartedTick.Value < 0 ||
            !Enum.IsDefined(engagement.Leverage))
        {
            throw new ArgumentException("The engagement state does not describe this blocker/defender pair.",
                parameterName);
        }
    }

    private static void ValidateManifold(
        ContactManifold manifold,
        in ContactBody blocker,
        in ContactBody defender,
        string parameterName)
    {
        bool matchesPair =
            (manifold.FirstSlot == blocker.Slot && manifold.SecondSlot == defender.Slot) ||
            (manifold.FirstSlot == defender.Slot && manifold.SecondSlot == blocker.Slot);
        if (!matchesPair || manifold.FirstSlot == manifold.SecondSlot)
        {
            throw new ArgumentException("The manifold does not describe this blocking pair.", parameterName);
        }

        if (!float.IsFinite(manifold.Fraction) || manifold.Fraction is < 0 or > 1 ||
            !float.IsFinite(manifold.Normal.X) || !float.IsFinite(manifold.Normal.Y))
        {
            throw new ArgumentException("The manifold fraction and normal must be finite and bounded.",
                parameterName);
        }

        float normalLength = manifold.Normal.Length();
        if (!float.IsFinite(normalLength) || normalLength is < 0.99f or > 1.01f)
        {
            throw new ArgumentException("The manifold normal must be a unit planar vector.", parameterName);
        }

        if (!float.IsFinite(manifold.OverlapMeters) || manifold.OverlapMeters < 0 ||
            !float.IsFinite(manifold.ClosingSpeedMetersPerSecond) ||
            manifold.ClosingSpeedMetersPerSecond < 0)
        {
            throw new ArgumentException("The manifold overlap and closing speed must be finite and nonnegative.",
                parameterName);
        }
    }

    private static bool IsUnit(float value) => float.IsFinite(value) && value is >= 0 and <= 1;

    private static bool IsBounded(Vector3 value, float maximumMagnitude) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) &&
        MathF.Abs(value.X) <= maximumMagnitude &&
        MathF.Abs(value.Y) <= maximumMagnitude &&
        MathF.Abs(value.Z) <= maximumMagnitude;
}

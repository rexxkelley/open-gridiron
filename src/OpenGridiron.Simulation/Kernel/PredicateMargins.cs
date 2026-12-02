// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;

namespace OpenGridiron.Simulation.Kernel;

internal enum MarginSite
{
    InputSpeedEpsilon,
    VelocitySpeedEpsilon,
    PlantStartCosine,
    PlantFullCosine,
    PlantPivotSpeed,
    TurnLimit,
    SprintAlignment,
    ReversePivotSpeed,
    ReverseAlignment,
    ReversalToRestSpeed,
    CatchReach,
    CatchLowestHeight,
    CatchHighestHeight,
    CatchAlignment,
    CatchRelativeSpeed,
    CatchDeferFraction,
    CatchDeferDistance,
    CatchDeferClosing,
    CatchCandidateFraction,
    CatchCandidateFractionTieClamped,
    CatchExecutionRoll,
    CatchCandidateDistance,
    SimultaneousCatchWindow,
    ContestedCatchRoll,
    TackleReach,
    TackleApproachAngle,
    TackleFacingCosine,
    TackleAttemptRoll,
    TackleBreakRoll,
    WrapReach,
    ContactManifoldFraction,
    ContactFractionTieOverlap,
    ContactStartsOverlapping,
    ContactSweepApproaching,
    ContactSweepDiscriminant,
    ContactSweepHitBound,
    BlockEngagementReach,
    BlockEngageLeverage,
    ShedRushMargin,
    BlockRushBalance,
    BlockRushPressure,
    BlockRushPushback,
    BlockTransitionLeverage,
    FumbleContactIntensity,
    FumbleThrowHitIntensity,
    FumbleStripRoll,
    FumbleRecoveryReach,
    FumbleRecoveryRoll,
    OffenseWindowSeparation,
    OffenseWindowRouteRelease,
    OffenseWindowPassRange,
    OffenseWindowBulletSeparation,
    OffenseWindowAnticipationGap,
    OffenseWindowAnticipationSpeed,
    OffenseWindowScore,
    OffenseWindowRank,
    OffenseScrambleThrowSeparation,
    OffenseRpoRunScore,
    OffenseCheckdownSeparation
}

internal readonly record struct PredicateMargin(
    long Tick,
    MarginSite Site,
    int Actor,
    double Value,
    double Threshold,
    double Scale = 0.0);

internal static class PredicateMargins
{
    // A runner installs this observer only around a synchronous diagnostic tick.
    [ThreadStatic]
    internal static Action<PredicateMargin>? Observer;

    [ThreadStatic]
    internal static long Tick;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void ObserveContactFractions(float value, float threshold)
    {
        if (Observer is { } observer)
        {
            bool clampedOverlapTie = value == 0f && threshold == 0f;
            MarginSite site = clampedOverlapTie
                ? MarginSite.ContactFractionTieOverlap
                : MarginSite.ContactManifoldFraction;
            // Tick fractions live on the unit [0, 1] interval; use scale 1.0 so (0, eps) is not floored.
            observer(new PredicateMargin(Tick, site, -1, value, threshold, threshold == 0f ? 1.0 : 0.0));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void ObserveCatchCandidateFractions(float value, float threshold, int actor)
    {
        if (Observer is { } observer)
        {
            bool clampedTie = (value == 0f && threshold == 0f) || (value == 1f && threshold == 1f);
            MarginSite site = clampedTie
                ? MarginSite.CatchCandidateFractionTieClamped
                : MarginSite.CatchCandidateFraction;
            observer(new PredicateMargin(Tick, site, actor, value, threshold, threshold == 0f ? 1.0 : 0.0));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Observe(MarginSite site, int actor, double value, double threshold) =>
        Observer?.Invoke(new PredicateMargin(Tick, site, actor, value, threshold));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void ObserveScaled(MarginSite site, int actor, double value, double threshold, double scale) =>
        Observer?.Invoke(new PredicateMargin(Tick, site, actor, value, threshold, scale));
}

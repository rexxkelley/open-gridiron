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
    CatchReach,
    CatchAlignment,
    CatchRelativeSpeed,
    TackleReach,
    WrapReach,
    ContactManifoldFraction,
    ContactFractionTieOverlap,
    ContactStartsOverlapping,
    ShedRushMargin
}

internal readonly record struct PredicateMargin(long Tick, MarginSite Site, int Actor, double Value, double Threshold);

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
            MarginSite site = value == 0f && threshold == 0f
                ? MarginSite.ContactFractionTieOverlap : MarginSite.ContactManifoldFraction;
            observer(new PredicateMargin(Tick, site, -1, value, threshold));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void Observe(MarginSite site, int actor, double value, double threshold) =>
        Observer?.Invoke(new PredicateMargin(Tick, site, actor, value, threshold));
}

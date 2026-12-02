// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Contact;

/// <summary>Swept-disc detection, first-touch fractions and canonical ordering.</summary>
public sealed class ContactGeometryTests
{
    [Fact]
    public void SweptFraction_ReportsFirstTouchBeforeTheEndPosesOverlap()
    {
        ContactBody firstStart = ContactScenario.Body(0, -0.25f, 0, 9.5f, 0, radius: 0.2f);
        ContactBody secondStart = ContactScenario.Body(1, 0.25f, 0, -9.5f, 0, radius: 0.2f);
        ContactBody first = ContactScenario.EndBody(0, -0.25f, 0, 9.5f, 0, radius: 0.2f);
        ContactBody second = ContactScenario.EndBody(1, 0.25f, 0, -9.5f, 0, radius: 0.2f);

        float fraction = ContactGeometry.SweptFraction(firstStart, secondStart, ContactScenario.StepSeconds);

        Assert.InRange(fraction, 0.31f, 0.32f);
        Assert.True(ContactScenario.Distance(first, second) < 0.4f,
            "The proposed end poses should already overlap for this high-speed pair.");
        Assert.True(fraction > 0f, "A swept pair that first touches during the tick must not report zero.");

        (ContactManifold[] candidates, int count) = ContactScenario.Detect(first, second);
        Assert.Equal(1, count);
        ContactManifold manifold = candidates[0];
        Assert.InRange(manifold.Fraction, 0.31f, 0.32f);
        Assert.True(manifold.Normal.X > 0.999f, $"Expected the normal to point from first to second, found {manifold.Normal}.");
        Assert.InRange(manifold.ClosingSpeedMetersPerSecond, 18.99f, 19.01f);
        Assert.InRange(manifold.OverlapMeters, 0.21f, 0.22f);
    }

    [Fact]
    public void SweptFraction_ReturnsZeroForStartOverlapAndNoContactForSeparatingPairs()
    {
        ContactBody overlappingFirst = ContactScenario.Body(0, -0.2f, 0);
        ContactBody overlappingSecond = ContactScenario.Body(1, 0.2f, 0);
        Assert.Equal(0f, ContactGeometry.SweptFraction(
            overlappingFirst, overlappingSecond, ContactScenario.StepSeconds));

        ContactBody separatingFirst = ContactScenario.Body(0, -1f, 0, -1f, 0);
        ContactBody separatingSecond = ContactScenario.Body(1, 1f, 0, 1f, 0);
        Assert.Equal(ContactGeometry.NoContactFraction, ContactGeometry.SweptFraction(
            separatingFirst, separatingSecond, ContactScenario.StepSeconds));

        ContactBody parallelFirst = ContactScenario.Body(0, -1f, 0, 0, 1f);
        ContactBody parallelSecond = ContactScenario.Body(1, 1f, 0, 0, 1f);
        Assert.Equal(ContactGeometry.NoContactFraction, ContactGeometry.SweptFraction(
            parallelFirst, parallelSecond, ContactScenario.StepSeconds));
    }

    [Fact]
    public void Detect_EmitsOneManifoldPerPairInCanonicalOrder()
    {
        ContactBody[] bodies =
        [
            ContactScenario.Body(0, 0, 0),
            ContactScenario.Body(1, 0.1f, 0),
            ContactScenario.Body(2, -0.2f, 0),
            ContactScenario.EndBody(3, 0.85f, 0, -9.5f, 0)
        ];

        (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);

        Assert.Equal(5, count);
        (int First, int Second)[] pairs = candidates[..count]
            .Select(static manifold => (manifold.FirstSlot, manifold.SecondSlot))
            .ToArray();
        Assert.Equal([(0, 1), (0, 2), (1, 2), (1, 3), (0, 3)], pairs);
        Assert.Equal(pairs.Length, pairs.Distinct().Count());
        for (int index = 1; index < count; index++)
        {
            ContactManifold previous = candidates[index - 1];
            ContactManifold current = candidates[index];
            bool ordered = previous.Fraction < current.Fraction ||
                (previous.Fraction == current.Fraction &&
                    (previous.FirstSlot < current.FirstSlot ||
                        (previous.FirstSlot == current.FirstSlot && previous.SecondSlot < current.SecondSlot)));
            Assert.True(ordered, $"Manifold {index} is out of canonical order.");
        }
    }

    [Fact]
    public void Detect_CoincidentCentersUseADeterministicUnitNormal()
    {
        ContactBody first = ContactScenario.Body(0, 0, 0);
        ContactBody second = ContactScenario.Body(1, 0, 0);

        (ContactManifold[] firstCandidates, int firstCount) = ContactScenario.Detect(first, second);
        (ContactManifold[] secondCandidates, int secondCount) = ContactScenario.Detect(first, second);

        Assert.Equal(1, firstCount);
        Assert.Equal(secondCount, firstCount);
        ContactManifold manifold = firstCandidates[0];
        Assert.Equal(0f, manifold.Fraction);
        Assert.True(float.IsFinite(manifold.Normal.X) && float.IsFinite(manifold.Normal.Y));
        ContactScenario.AssertClose(1f, manifold.Normal.Length(), 1e-6f);
        Assert.InRange(manifold.OverlapMeters, 0.6999f, 0.7001f);
        Assert.Equal(manifold, secondCandidates[0]);
    }

    [Fact]
    public void Detect_OutsidePracticeBoundsStillReportsBoundedGeometry()
    {
        var halfExtents = new Vector2(10f, 10f);
        ContactBody outside = ContactScenario.Body(0, 10.2f, 0);
        ContactBody inside = ContactScenario.Body(1, 9.9f, 0);

        (ContactManifold[] candidates, int count) = ContactScenario.Detect(halfExtents, outside, inside);

        Assert.Equal(1, count);
        ContactManifold manifold = candidates[0];
        Assert.True(float.IsFinite(manifold.Normal.X) && float.IsFinite(manifold.Normal.Y));
        Assert.True(manifold.Normal.X < -0.999f,
            $"The clamped first center lies farther right than the second, found {manifold.Normal}.");
        Assert.InRange(manifold.OverlapMeters, 0.59f, 0.61f);
    }

    [Fact]
    public void Detect_ReturnsZeroWhenNoPairTouches()
    {
        (ContactManifold[] singleCandidates, int singleCount) = ContactScenario.Detect(
            ContactScenario.Body(0, 0, 0));
        Assert.Empty(singleCandidates);
        Assert.Equal(0, singleCount);

        (ContactManifold[] separateCandidates, int separateCount) = ContactScenario.Detect(
            ContactScenario.Body(0, -1f, 0),
            ContactScenario.Body(1, 1f, 0));
        Assert.NotEmpty(separateCandidates);
        Assert.Equal(0, separateCount);
    }

    [Fact]
    public void Detect_UsesSlotOrderRatherThanInputArrayOrder()
    {
        ContactBody lower = ContactScenario.Body(0, -0.2f, 0);
        ContactBody higher = ContactScenario.Body(1, 0.2f, 0);

        (ContactManifold[] candidates, int count) = ContactScenario.Detect(higher, lower);

        Assert.Equal(1, count);
        Assert.Equal(0, candidates[0].FirstSlot);
        Assert.Equal(1, candidates[0].SecondSlot);
        Assert.True(candidates[0].Normal.X > 0.999f);
    }

    [Fact]
    public void DetectAndSweep_RejectInvalidInputs()
    {
        ContactBody valid = ContactScenario.Body(0, 0, 0);
        ContactBody nanPosition = valid with { PositionMeters = new Vector3(float.NaN, 0, 0) };
        ContactBody infiniteVelocity = valid with { VelocityMetersPerSecond = new Vector3(float.PositiveInfinity, 0, 0) };
        ContactBody tinyRadius = ContactScenario.Body(1, 0.1f, 0, radius: 0.1f);
        var candidates = new ContactManifold[1];

        Assert.ThrowsAny<ArgumentException>(() => ContactGeometry.Detect([nanPosition], candidates, ContactScenario.HalfExtents));
        Assert.ThrowsAny<ArgumentException>(() => ContactGeometry.Detect([infiniteVelocity], candidates, ContactScenario.HalfExtents));
        Assert.ThrowsAny<ArgumentException>(() =>
            ContactGeometry.Detect([valid, tinyRadius], new ContactManifold[1], ContactScenario.HalfExtents));
        Assert.ThrowsAny<ArgumentException>(() => ContactGeometry.Detect(
            [valid, valid with { Player = new PlayerId(2) }],
            new ContactManifold[1],
            ContactScenario.HalfExtents));
        Assert.ThrowsAny<ArgumentException>(() => ContactGeometry.Detect(
            [valid, ContactScenario.Body(1, 0.1f, 0)],
            [],
            ContactScenario.HalfExtents));
        Assert.ThrowsAny<ArgumentException>(() => ContactGeometry.Detect([valid], candidates, Vector2.Zero));
        Assert.ThrowsAny<ArgumentException>(() => ContactGeometry.SweptFraction(valid, valid, 0));
        Assert.ThrowsAny<ArgumentException>(() => ContactGeometry.SweptFraction(valid, valid, float.NaN));
        Assert.ThrowsAny<ArgumentException>(() => ContactGeometry.SweptFraction(nanPosition, valid, ContactScenario.StepSeconds));
    }

    [Fact]
    public void OverlapPredicateIsNotEvaluatedAtTheSolversRestingSeparation()
    {
        // D-064: a body steering into a stationary one at 0.1 m/s comes to rest inside the radius sum because
        // the solver corrects 80% of the end-pose overlap per tick. Neither the pressing ticks nor the released
        // resting pair may sit within 10x the D-038 relative margin (1e-4) of the overlap threshold.
        const float press = 0.1f;
        float first = -0.36f;
        float second = 0.35f;
        var observed = new List<PredicateMargin>();
        int restingCount;
        Action<PredicateMargin>? previous = PredicateMargins.Observer;
        PredicateMargins.Observer = observed.Add;
        try
        {
            for (int tick = 0; tick < 120; tick++)
            {
                ContactBody[] bodies = [
                    ContactScenario.EndBody(0, first, 0, press, 0),
                    ContactScenario.EndBody(1, second, 0, 0, 0)];
                (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);
                ContactBody[] resolved = ContactScenario.Apply(bodies,
                    ContactScenario.Solve(bodies, candidates.AsSpan(0, count)));
                first = resolved[0].PositionMeters.X;
                second = resolved[1].PositionMeters.X;
            }

            (_, restingCount) = ContactScenario.Detect(
                ContactScenario.Body(0, first, 0), ContactScenario.Body(1, second, 0));
        }
        finally
        {
            PredicateMargins.Observer = previous;
        }

        foreach (PredicateMargin margin in observed.Where(static m => m.Site == MarginSite.ContactStartsOverlapping))
        {
            double relative = Math.Abs(margin.Value - margin.Threshold) / margin.Threshold;
            Assert.True(relative >= 1e-3, $"Overlap margin {relative:R} at distance {margin.Value:R} vs {margin.Threshold:R}.");
        }

        Assert.Contains(observed, static m => m.Site == MarginSite.ContactStartsOverlapping);
        Assert.InRange(0.7f - (second - first), 1e-5f, ContactGeometry.ContactSlopMeters);
        Assert.Equal(0, restingCount);
    }

    [Fact]
    public void ContactSlopSeparatesTouchingFromInterpenetratingPairs()
    {
        const float radius = 0.7f;
        float slop = ContactGeometry.ContactSlopMeters;
        float touching = radius - 0.5f * slop;
        float deep = radius - 2f * slop;

        Assert.Equal(ContactGeometry.NoContactFraction, ContactGeometry.SweptFraction(
            ContactScenario.Body(0, 0, 0), ContactScenario.Body(1, touching, 0), ContactScenario.StepSeconds));
        Assert.Equal(ContactGeometry.NoContactFraction, ContactGeometry.SweptFraction(
            ContactScenario.Body(0, 0, 0, -0.2f, 0), ContactScenario.Body(1, touching, 0), ContactScenario.StepSeconds));
        Assert.Equal(0f, ContactGeometry.SweptFraction(
            ContactScenario.Body(0, 0, 0, 0.2f, 0), ContactScenario.Body(1, touching, 0), ContactScenario.StepSeconds));
        Assert.Equal(0f, ContactGeometry.SweptFraction(
            ContactScenario.Body(0, 0, 0), ContactScenario.Body(1, deep, 0), ContactScenario.StepSeconds));
        Assert.Equal(0f, ContactGeometry.SweptFraction(
            ContactScenario.Body(0, 0, 0, -0.2f, 0), ContactScenario.Body(1, deep, 0), ContactScenario.StepSeconds));

        // From 1 mm outside: a 3.3 mm sweep ends inside the slop band and waits for the band rule next tick, while
        // an 8.3 mm sweep reaches the slop depth and reports its first touch of the radius sum.
        float outside = radius + 0.001f;
        Assert.Equal(ContactGeometry.NoContactFraction, ContactGeometry.SweptFraction(
            ContactScenario.Body(0, 0, 0, 0.2f, 0), ContactScenario.Body(1, outside, 0), ContactScenario.StepSeconds));
        Assert.InRange(ContactGeometry.SweptFraction(
            ContactScenario.Body(0, 0, 0, 0.5f, 0), ContactScenario.Body(1, outside, 0), ContactScenario.StepSeconds),
            0.11f, 0.13f);
    }
}

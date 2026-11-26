// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactScenarios;

/// <summary>
/// Independent solver-level scenarios. They execute today over the frozen <see cref="ContactBody"/> and
/// <see cref="ContactManifold"/> vocabulary and audit the documented geometry, ordering, correction and energy
/// policy with a local reference model. Production detection and impulse resolution remain M3-02.
/// </summary>
public sealed class ContactSolverScenarios
{
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(15)]
    [InlineData(16)]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    [InlineData(21)]
    [InlineData(22)]
    public void ChainScenario_ProducesCanonicalUniqueManifolds(int bodyCount)
    {
        ContactBody[] bodies = ContactScenario.ChainBodies(bodyCount);
        var manifolds = new List<ContactManifold>();
        for (int first = 0; first < bodies.Length; first++)
        {
            for (int second = first + 1; second < bodies.Length; second++)
            {
                float radius = bodies[first].CollisionRadiusMeters + bodies[second].CollisionRadiusMeters;
                float distance = ContactScenario.PlanarDistance(
                    bodies[first].PositionMeters, bodies[second].PositionMeters);
                if (distance < radius)
                {
                    manifolds.Add(ContactScenario.Manifold(
                        bodies[first], bodies[second], fraction: 0f, overlapMeters: radius - distance));
                }
            }
        }

        ContactManifold[] canonical = ContactScenario.CanonicalManifolds(manifolds);
        Assert.Equal(bodyCount - 1, manifolds.Count);
        Assert.Equal(manifolds.Count, canonical.Length);
        Assert.Equal(canonical, ContactScenario.CanonicalManifolds(manifolds));
        Assert.Equal(canonical, ContactScenario.CanonicalManifolds(manifolds.AsEnumerable().Reverse()));

        for (int index = 0; index < canonical.Length; index++)
        {
            ContactManifold manifold = canonical[index];
            Assert.Equal(index, manifold.FirstSlot);
            Assert.Equal(index + 1, manifold.SecondSlot);
            Assert.Equal(0f, manifold.Fraction);
            Assert.True(manifold.OverlapMeters > 0);
            Assert.True(manifold.ClosingSpeedMetersPerSecond >= 0);
            Assert.InRange(manifold.Normal.Length(), 0.999f, 1.001f);
            Assert.True(float.IsFinite(manifold.Normal.X) && float.IsFinite(manifold.Normal.Y));
            Vector3 expectedDirection = bodies[index + 1].PositionMeters - bodies[index].PositionMeters;
            Assert.InRange(Vector2.Dot(manifold.Normal, Vector2.Normalize(
                ContactScenario.Planar(expectedDirection))), 0.999f, 1.001f);
        }
    }

    [Fact]
    public void HeadOnSweepFractionIsBoundedAndDecreasesWithClosingSpeed()
    {
        ContactAttributes firstProfile = ContactProfiles.RunningBack;
        ContactAttributes secondProfile = ContactProfiles.Linebacker;
        float radius = firstProfile.CollisionRadiusMeters + secondProfile.CollisionRadiusMeters;
        float halfGap = (radius / 2f) + 0.005f;
        float previous = 1f;
        foreach (float speed in new[] { 0.5f, 1f, 2f, 4f, 8f })
        {
            ContactBody first = ContactScenario.Body(
                1, firstProfile, new Vector3(-halfGap, 0f, 0f),
                ContactScenario.PlanarVelocity(speed), massKilograms: 95f);
            ContactBody second = ContactScenario.Body(
                2, secondProfile, new Vector3(halfGap, 0f, 0f),
                ContactScenario.PlanarVelocity(-speed), massKilograms: 105f);

            float fraction = ContactScenario.ReferenceSweptFraction(first, second);
            Assert.True(float.IsFinite(fraction), $"Expected contact at closing speed {speed} m/s.");
            Assert.InRange(fraction, 0f, 1f);
            Assert.True(fraction < previous,
                $"Sweep fraction {fraction} must fall as closing speed rises above {speed} m/s.");
            previous = fraction;

            Vector3 firstAtTouch = first.PositionMeters +
                (first.VelocityMetersPerSecond * ContactScenario.StepSeconds * fraction);
            Vector3 secondAtTouch = second.PositionMeters +
                (second.VelocityMetersPerSecond * ContactScenario.StepSeconds * fraction);
            Assert.InRange(
                ContactScenario.PlanarDistance(firstAtTouch, secondAtTouch), radius - 1e-3f, radius + 1e-3f);
        }
    }

    [Fact]
    public void ReferenceSweepCatchesHighSpeedCrossingThatEndpointSamplingWouldMiss()
    {
        ContactAttributes firstProfile = ContactProfiles.RunningBack;
        ContactAttributes secondProfile = ContactProfiles.Linebacker;
        float radius = firstProfile.CollisionRadiusMeters + secondProfile.CollisionRadiusMeters;
        ContactBody first = ContactScenario.Body(
            1, firstProfile, new Vector3(-1f, 0f, 0f), ContactScenario.PlanarVelocity(100f));
        ContactBody second = ContactScenario.Body(
            2, secondProfile, new Vector3(1f, 0f, 0f), ContactScenario.PlanarVelocity(-100f));

        float fraction = ContactScenario.ReferenceSweptFraction(first, second);
        Assert.True(float.IsFinite(fraction), "A swept planar disc must not tunnel through a high-speed crossing.");
        Assert.InRange(fraction, 0.36f, 0.39f);

        Vector3 firstAtTouch = first.PositionMeters +
            (first.VelocityMetersPerSecond * ContactScenario.StepSeconds * fraction);
        Vector3 secondAtTouch = second.PositionMeters +
            (second.VelocityMetersPerSecond * ContactScenario.StepSeconds * fraction);
        Assert.InRange(
            ContactScenario.PlanarDistance(firstAtTouch, secondAtTouch), radius - 1e-3f, radius + 1e-3f);

        Vector3 firstAfterTick = first.PositionMeters +
            (first.VelocityMetersPerSecond * ContactScenario.StepSeconds);
        Vector3 secondAfterTick = second.PositionMeters +
            (second.VelocityMetersPerSecond * ContactScenario.StepSeconds);
        Assert.True(ContactScenario.PlanarDistance(firstAfterTick, secondAfterTick) > radius,
            "The endpoint pose is already separated; only the swept primitive catches this crossing.");
    }

    [Fact]
    public void PreExistingOverlapUsesFractionZeroRegardlessOfVelocity()
    {
        ContactBody first = ContactScenario.Body(
            1, ContactProfiles.RunningBack, Vector3.Zero, Vector3.Zero);
        foreach (Vector3 velocity in new[]
        {
            Vector3.Zero,
            ContactScenario.PlanarVelocity(8f),
            ContactScenario.PlanarVelocity(-8f),
            ContactScenario.PlanarVelocity(0f, 8f)
        })
        {
            ContactBody second = ContactScenario.Body(
                2, ContactProfiles.Linebacker, new Vector3(0.2f, 0f, 0f), velocity);
            Assert.Equal(0f, ContactScenario.ReferenceSweptFraction(first, second));
        }
    }

    [Fact]
    public void StationarySeparatedBodiesHaveNoSweptContact()
    {
        ContactBody first = ContactScenario.Body(
            1, ContactProfiles.RunningBack, Vector3.Zero, Vector3.Zero);
        ContactBody second = ContactScenario.Body(
            2, ContactProfiles.Linebacker, new Vector3(2f, 0f, 0f), Vector3.Zero);
        Assert.True(float.IsNaN(ContactScenario.ReferenceSweptFraction(first, second)));
    }

    [Fact]
    public void SweptFractionIsSymmetricForSwappedBodies()
    {
        ContactBody first = ContactScenario.Body(
            1, ContactProfiles.RunningBack, new Vector3(-0.385f, 0.03f, 0f),
            ContactScenario.PlanarVelocity(3f, 0.4f));
        ContactBody second = ContactScenario.Body(
            2, ContactProfiles.Linebacker, new Vector3(0.375f, -0.01f, 0f),
            ContactScenario.PlanarVelocity(-2f, 0.1f));
        float forward = ContactScenario.ReferenceSweptFraction(first, second);
        float reversed = ContactScenario.ReferenceSweptFraction(second, first);
        Assert.True(float.IsFinite(forward));
        Assert.Equal(forward, reversed, 5);
    }

    [Fact]
    public void DensePileFixtureRemainsGroundedFiniteAndBounded()
    {
        ContactBody[] bodies = ContactScenario.DensePile();
        Assert.Equal(22, bodies.Length);
        int overlappingPairs = 0;
        for (int first = 0; first < bodies.Length; first++)
        {
            ContactBody body = bodies[first];
            Assert.Equal(first, body.Slot);
            Assert.Equal(first + 1, body.Player.Value);
            Assert.Equal(0f, body.PositionMeters.Z);
            Assert.Equal(0f, body.VelocityMetersPerSecond.Z);
            Assert.InRange(body.Balance, 0f, 1f);
            Assert.True(body.MassKilograms > 0);
            Assert.True(body.CollisionRadiusMeters > 0);
            Assert.True(Math.Abs(body.PositionMeters.X) <= 3f);
            Assert.True(Math.Abs(body.PositionMeters.Y) <= 3f);

            for (int second = first + 1; second < bodies.Length; second++)
            {
                float radius = body.CollisionRadiusMeters + bodies[second].CollisionRadiusMeters;
                if (ContactScenario.PlanarDistance(body.PositionMeters, bodies[second].PositionMeters) < radius)
                {
                    overlappingPairs++;
                }
            }
        }

        Assert.True(overlappingPairs >= 30, $"Expected a dense pile, found only {overlappingPairs} overlapping pairs.");
    }

    [Fact]
    public void ReferencePositionRelaxationKeepsDensePileBoundedAndReducesPenetration()
    {
        ContactBody[] bodies = ContactScenario.DensePile();
        var positions = bodies.Select(static body => body.PositionMeters).ToArray();
        float initialPenetration = TotalPenetration(bodies, positions, out float initialMaximum);
        Assert.True(initialPenetration > 0);

        for (int tick = 0; tick < 180; tick++)
        {
            ContactBody[] current = CurrentBodies(bodies, positions);
            List<ContactManifold> manifolds = OverlapManifolds(current);
            ContactManifold[] canonical = ContactScenario.CanonicalManifolds(manifolds);
            var corrections = new Vector3[positions.Length];
            foreach (ContactManifold manifold in canonical)
            {
                ContactBody first = current[manifold.FirstSlot];
                ContactBody second = current[manifold.SecondSlot];
                float inverseFirst = 1f / first.MassKilograms;
                float inverseSecond = 1f / second.MassKilograms;
                float inverseTotal = inverseFirst + inverseSecond;
                float correction = manifold.OverlapMeters * ContactTuning.Reference.PositionCorrectionPercent;
                Vector3 normal = new(manifold.Normal, 0f);
                corrections[manifold.FirstSlot] -= normal * (correction * (inverseFirst / inverseTotal));
                corrections[manifold.SecondSlot] += normal * (correction * (inverseSecond / inverseTotal));
            }

            for (int index = 0; index < positions.Length; index++)
            {
                Vector3 correction = corrections[index];
                float magnitude = correction.Length();
                if (magnitude > ContactTuning.Reference.MaximumPositionCorrectionMeters)
                {
                    correction *= ContactTuning.Reference.MaximumPositionCorrectionMeters / magnitude;
                }

                Assert.True(correction.Length() <= ContactTuning.Reference.MaximumPositionCorrectionMeters + 1e-4f,
                    $"Reference correction {correction.Length()} m exceeds the per-body per-tick budget.");
                positions[index] += correction;
                Assert.True(float.IsFinite(positions[index].X) && float.IsFinite(positions[index].Y));
                Assert.Equal(0f, positions[index].Z);
            }
        }

        float finalPenetration = TotalPenetration(bodies, positions, out float finalMaximum);
        Assert.True(finalMaximum <= initialMaximum + 1e-2f,
            $"Maximum overlap grew from {initialMaximum} to {finalMaximum}.");
        Assert.True(finalPenetration <= initialPenetration + 0.05f,
            $"Total overlap grew from {initialPenetration} to {finalPenetration}.");
        Assert.True(finalPenetration < initialPenetration,
            $"Reference relaxation did not reduce total overlap ({initialPenetration} -> {finalPenetration}).");
        foreach (Vector3 position in positions)
        {
            Assert.True(Math.Abs(position.X) <= 3f && Math.Abs(position.Y) <= 3f);
        }
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.05f)]
    [InlineData(0.3f)]
    public void ReferenceInelasticImpulseNeverIncreasesPlanarKineticEnergy(float restitution)
    {
        var random = new SplitMix64(0x0C0A7UL + (ulong)(restitution * 1_000));
        for (int sample = 0; sample < 256; sample++)
        {
            float angle = (float)(random.NextUnitInterval() * Math.Tau);
            var normal = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            ContactBody first = ContactScenario.Body(
                1,
                ContactProfiles.RunningBack,
                Vector3.Zero,
                RandomVelocity(ref random),
                massKilograms: 70f + (float)(random.NextUnitInterval() * 70));
            ContactBody second = ContactScenario.Body(
                2,
                ContactProfiles.Linebacker,
                new Vector3(normal.X, normal.Y, 0f),
                RandomVelocity(ref random),
                massKilograms: 70f + (float)(random.NextUnitInterval() * 70));
            ContactManifold manifold = ContactScenario.Manifold(0, 1, 0.5f, normal, 0.02f, 3f);

            ReferenceImpulse result = ContactScenario.ReferenceInelasticImpulse(
                first, second, manifold, restitution);
            Assert.True(float.IsFinite(result.KineticEnergyAfter));
            Assert.True(float.IsFinite(result.FirstVelocityMetersPerSecond.X) &&
                float.IsFinite(result.FirstVelocityMetersPerSecond.Y) &&
                float.IsFinite(result.SecondVelocityMetersPerSecond.X) &&
                float.IsFinite(result.SecondVelocityMetersPerSecond.Y));
            Assert.True(result.KineticEnergyAfter <= result.KineticEnergyBefore + 1e-3f,
                $"Energy grew from {result.KineticEnergyBefore} to {result.KineticEnergyAfter}.");

            Vector3 normal3 = new(normal, 0f);
            float relativeNormal = Vector3.Dot(
                result.SecondVelocityMetersPerSecond - result.FirstVelocityMetersPerSecond, normal3);
            Assert.True(relativeNormal >= -1e-3f, "An inelastic impulse must not leave the pair approaching.");
            Vector3 momentumBefore = (first.VelocityMetersPerSecond * first.MassKilograms) +
                (second.VelocityMetersPerSecond * second.MassKilograms);
            Vector3 momentumAfter = (result.FirstVelocityMetersPerSecond * first.MassKilograms) +
                (result.SecondVelocityMetersPerSecond * second.MassKilograms);
            Assert.InRange((momentumAfter - momentumBefore).Length(), 0f, 1e-3f);
        }
    }

    [Fact]
    public void CanonicalReferenceImpulsesNeverIncreaseDensePileTotalEnergy()
    {
        ContactBody[] bodies = ContactScenario.DensePile();
        var random = new SplitMix64(0xE11E27UL);
        for (int index = 0; index < bodies.Length; index++)
        {
            bodies[index] = bodies[index] with { VelocityMetersPerSecond = RandomVelocity(ref random) };
        }

        ContactManifold[] manifolds = ContactScenario.CanonicalManifolds(OverlapManifolds(bodies));
        Assert.NotEmpty(manifolds);
        float energy = bodies.Sum(static body => ContactScenario.PlanarKineticEnergy(body));
        float initialEnergy = energy;
        foreach (ContactManifold manifold in manifolds)
        {
            ContactBody first = bodies[manifold.FirstSlot];
            ContactBody second = bodies[manifold.SecondSlot];
            ReferenceImpulse result = ContactScenario.ReferenceInelasticImpulse(first, second, manifold);
            bodies[manifold.FirstSlot] = first with { VelocityMetersPerSecond = result.FirstVelocityMetersPerSecond };
            bodies[manifold.SecondSlot] = second with { VelocityMetersPerSecond = result.SecondVelocityMetersPerSecond };
            float updated = bodies.Sum(static body => ContactScenario.PlanarKineticEnergy(body));
            Assert.True(updated <= energy + 1e-3f,
                $"Total planar energy grew from {energy} to {updated} while resolving manifold " +
                $"{manifold.FirstSlot}/{manifold.SecondSlot}.");
            energy = updated;
        }

        Assert.True(energy <= initialEnergy + 1e-3f);
        Assert.True(manifolds.Length >= 30);
    }

    [Fact]
    public void ReferenceTuningMatchesDocumentedBounds()
    {
        ContactTuning.Reference.Validate();
        Assert.InRange(ContactTuning.Reference.PositionCorrectionPercent, float.Epsilon, 1f);
        Assert.InRange(ContactTuning.Reference.MaximumPositionCorrectionMeters, float.Epsilon, 0.5f);
        Assert.InRange(ContactTuning.Reference.PlayerRestitution, 0f, 0.3f);
        Assert.InRange(ContactTuning.Reference.SolverIterations, 1, 16);

        Assert.Throws<ArgumentOutOfRangeException>(() => new ContactTuning(PositionCorrectionPercent: 0f).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ContactTuning(MaximumPositionCorrectionMeters: 0.6f).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ContactTuning(PlayerRestitution: 0.5f).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new ContactTuning(SolverIterations: 17).Validate());
    }

    private static Vector3 RandomVelocity(ref SplitMix64 random) => new(
        (float)((random.NextUnitInterval() * 16) - 8),
        (float)((random.NextUnitInterval() * 16) - 8),
        0f);

    private static ContactBody[] CurrentBodies(ContactBody[] bodies, Vector3[] positions)
    {
        var current = new ContactBody[bodies.Length];
        for (int index = 0; index < bodies.Length; index++)
        {
            current[index] = bodies[index] with { PositionMeters = positions[index] };
        }

        return current;
    }

    private static List<ContactManifold> OverlapManifolds(ContactBody[] bodies)
    {
        var manifolds = new List<ContactManifold>();
        for (int first = 0; first < bodies.Length; first++)
        {
            for (int second = first + 1; second < bodies.Length; second++)
            {
                float radius = bodies[first].CollisionRadiusMeters + bodies[second].CollisionRadiusMeters;
                float distance = ContactScenario.PlanarDistance(
                    bodies[first].PositionMeters, bodies[second].PositionMeters);
                if (distance < radius)
                {
                    manifolds.Add(ContactScenario.Manifold(
                        bodies[first], bodies[second], 0f, overlapMeters: radius - distance));
                }
            }
        }

        return manifolds;
    }

    private static float TotalPenetration(ContactBody[] bodies, Vector3[] positions, out float maximum)
    {
        float total = 0;
        maximum = 0;
        for (int first = 0; first < bodies.Length; first++)
        {
            for (int second = first + 1; second < bodies.Length; second++)
            {
                float radius = bodies[first].CollisionRadiusMeters + bodies[second].CollisionRadiusMeters;
                float distance = ContactScenario.PlanarDistance(positions[first], positions[second]);
                float overlap = radius - distance;
                if (overlap > 0)
                {
                    total += overlap;
                    maximum = MathF.Max(maximum, overlap);
                }
            }
        }

        return total;
    }
}

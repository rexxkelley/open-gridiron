// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using Xunit;

namespace OpenGridiron.Tests.Contact;

/// <summary>Passive impulse, correction, balance and stability scenarios for the M3 contact solver.</summary>
public sealed class ContactSolverTests
{
    [Fact]
    public void EqualMassHeadOn_UsesTheRestitutionTargetAndConservesMomentum()
    {
        const float speed = 2f;
        const float mass = 90f;
        const float restitution = 0.05f;
        ContactBody[] bodies =
        [
            ContactScenario.Body(0, -0.3f, 0, speed, 0, mass),
            ContactScenario.Body(1, 0.3f, 0, -speed, 0, mass)
        ];

        (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);
        Assert.Equal(1, count);
        Assert.Equal(0f, candidates[0].Fraction);
        Assert.True(candidates[0].Normal.X > 0.999f);

        ContactAdjustment[] adjustments = ContactScenario.Solve(bodies, candidates.AsSpan(0, count));
        float impulse = (1 + restitution) * (2 * speed) / (2 / mass);
        ContactScenario.AssertClose(-impulse / mass, adjustments[0].VelocityAdjustmentMetersPerSecond.X);
        ContactScenario.AssertClose(impulse / mass, adjustments[1].VelocityAdjustmentMetersPerSecond.X);

        ContactBody[] applied = ContactScenario.Apply(bodies, adjustments);
        ContactScenario.AssertClose(0f, ContactScenario.Momentum(applied).X, 1e-4f);
        Assert.True(ContactScenario.KineticEnergy(applied) < ContactScenario.KineticEnergy(bodies),
            "An inelastic head-on solve must dissipate kinetic energy.");
        Assert.True(ContactScenario.Speed(applied[0]) < speed);
        Assert.True(ContactScenario.Speed(applied[1]) < speed);
        Assert.All(adjustments, ContactScenario.AssertFinite);
    }

    [Fact]
    public void UnequalMass_ChangesTheLighterBodyMoreAndPreservesMomentum()
    {
        const float speed = 2f;
        const float restitution = 0.05f;
        ContactBody[] bodies =
        [
            ContactScenario.Body(0, -0.3f, 0, speed, 0, mass: 45f),
            ContactScenario.Body(1, 0.3f, 0, -speed, 0, mass: 160f)
        ];

        (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);
        ContactAdjustment[] adjustments = ContactScenario.Solve(bodies, candidates.AsSpan(0, count));

        float impulse = (1 + restitution) * (2 * speed) / (1f / 45f + 1f / 160f);
        ContactScenario.AssertClose(-impulse / 45f, adjustments[0].VelocityAdjustmentMetersPerSecond.X);
        ContactScenario.AssertClose(impulse / 160f, adjustments[1].VelocityAdjustmentMetersPerSecond.X);
        Assert.True(
            MathF.Abs(adjustments[0].VelocityAdjustmentMetersPerSecond.X) >
                3f * MathF.Abs(adjustments[1].VelocityAdjustmentMetersPerSecond.X),
            "The 45 kg body should receive over three times the velocity change of the 160 kg body.");

        ContactBody[] applied = ContactScenario.Apply(bodies, adjustments);
        Vector2 before = ContactScenario.Momentum(bodies);
        Vector2 after = ContactScenario.Momentum(applied);
        ContactScenario.AssertClose(before.X, after.X, 1e-3f);
        Assert.True(adjustments[0].BalanceDelta < adjustments[1].BalanceDelta,
            "The lighter body should lose more balance from the same impulse.");
    }

    [Fact]
    public void GlancingContact_LeavesTangentialVelocityUntouched()
    {
        ContactBody[] bodies =
        [
            ContactScenario.Body(0, 0, 0, 1f, 0),
            ContactScenario.Body(1, 0.4f, 0.4f)
        ];

        (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);
        Assert.Equal(1, count);
        Vector2 normal = candidates[0].Normal;
        var tangent = new Vector2(-normal.Y, normal.X);
        float firstTangentBefore = Vector2.Dot(ContactScenario.PlanarVelocity(bodies[0]), tangent);
        float secondTangentBefore = Vector2.Dot(ContactScenario.PlanarVelocity(bodies[1]), tangent);

        ContactAdjustment[] adjustments = ContactScenario.Solve(bodies, candidates.AsSpan(0, count));
        ContactBody[] applied = ContactScenario.Apply(bodies, adjustments);
        ContactScenario.AssertClose(firstTangentBefore,
            Vector2.Dot(ContactScenario.PlanarVelocity(applied[0]), tangent), 1e-5f);
        ContactScenario.AssertClose(secondTangentBefore,
            Vector2.Dot(ContactScenario.PlanarVelocity(applied[1]), tangent), 1e-5f);

        float closingBefore = Vector2.Dot(
            ContactScenario.PlanarVelocity(bodies[0]) - ContactScenario.PlanarVelocity(bodies[1]), normal);
        float closingAfter = Vector2.Dot(
            ContactScenario.PlanarVelocity(applied[0]) - ContactScenario.PlanarVelocity(applied[1]), normal);
        ContactScenario.AssertClose(-0.05f * closingBefore, closingAfter, 1e-4f);
    }

    [Fact]
    public void StationaryContact_SharesImpulseWithoutCreatingSpeed()
    {
        ContactBody[] bodies =
        [
            ContactScenario.Body(0, -0.3f, 0, 2f, 0),
            ContactScenario.Body(1, 0.3f, 0)
        ];

        (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);
        ContactAdjustment[] adjustments = ContactScenario.Solve(bodies, candidates.AsSpan(0, count));
        ContactBody[] applied = ContactScenario.Apply(bodies, adjustments);

        Assert.True(ContactScenario.Speed(applied[0]) < 2f);
        Assert.True(ContactScenario.Speed(applied[1]) > 0);
        ContactScenario.AssertClose(180f, ContactScenario.Momentum(applied).X, 1e-3f);
        Assert.True(ContactScenario.KineticEnergy(applied) < ContactScenario.KineticEnergy(bodies),
            "Stopping a moving body against a stationary one must dissipate energy.");
        Assert.All(adjustments, ContactScenario.AssertFinite);
    }

    [Fact]
    public void HighSpeedHeadOn_IsDetectedAndEachCorrectionStaysBounded()
    {
        ContactBody[] bodies =
        [
            ContactScenario.EndBody(0, -0.25f, 0, 9.5f, 0, radius: 0.2f),
            ContactScenario.EndBody(1, 0.25f, 0, -9.5f, 0, radius: 0.2f)
        ];

        (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);
        Assert.Equal(1, count);
        Assert.InRange(candidates[0].Fraction, 0.31f, 0.32f);
        Assert.InRange(candidates[0].ClosingSpeedMetersPerSecond, 18.99f, 19.01f);

        ContactAdjustment[] adjustments = ContactScenario.Solve(bodies, candidates.AsSpan(0, count));
        const float maximumVelocityChange = 4f;
        foreach (ContactAdjustment adjustment in adjustments)
        {
            ContactScenario.AssertFinite(adjustment);
            Assert.True(adjustment.VelocityAdjustmentMetersPerSecond.Length() <= maximumVelocityChange + 1e-4f,
                $"A contact adjustment exceeded the traction budget: {adjustment.VelocityAdjustmentMetersPerSecond}.");
            Assert.True(adjustment.PositionCorrectionMeters.Length() <=
                ContactTuning.Reference.MaximumPositionCorrectionMeters + 1e-5f);
        }

        ContactBody[] applied = ContactScenario.Apply(bodies, adjustments);
        Assert.True(ContactScenario.Speed(applied[0]) <= 9.5f + 1e-4f);
        Assert.True(ContactScenario.Speed(applied[1]) <= 9.5f + 1e-4f);
        Assert.True(ContactScenario.KineticEnergy(applied) < ContactScenario.KineticEnergy(bodies));
    }

    [Fact]
    public void OverlappingSpawns_ReportPositiveOverlapAndApplyBoundedSeparation()
    {
        ContactBody[] bodies =
        [
            ContactScenario.Body(0, -0.2f, 0),
            ContactScenario.Body(1, 0.2f, 0)
        ];

        (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);
        Assert.Equal(1, count);
        Assert.Equal(0f, candidates[0].Fraction);
        Assert.InRange(candidates[0].OverlapMeters, 0.2999f, 0.3001f);

        ContactAdjustment[] adjustments = ContactScenario.Solve(bodies, candidates.AsSpan(0, count));
        ContactScenario.AssertClose(0f, adjustments[0].VelocityAdjustmentMetersPerSecond.Length());
        ContactScenario.AssertClose(0f, adjustments[1].VelocityAdjustmentMetersPerSecond.Length());
        ContactScenario.AssertClose(-0.12f, adjustments[0].PositionCorrectionMeters.X, 1e-5f);
        ContactScenario.AssertClose(0.12f, adjustments[1].PositionCorrectionMeters.X, 1e-5f);
        Assert.Equal(0f, adjustments[0].BalanceDelta);
        Assert.Equal(0f, adjustments[1].BalanceDelta);
    }

    [Fact]
    public void NearlyCoincidentCenters_ResolveToFiniteBoundedAdjustments()
    {
        ContactBody[] bodies =
        [
            ContactScenario.Body(0, 0, 0),
            ContactScenario.Body(1, 0.000001f, 0)
        ];

        (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);
        Assert.Equal(1, count);
        Assert.True(candidates[0].Normal.X > 0.999f);

        ContactAdjustment[] adjustments = ContactScenario.Solve(bodies, candidates.AsSpan(0, count));
        Assert.All(adjustments, ContactScenario.AssertFinite);
        Assert.All(adjustments, adjustment => Assert.True(
            adjustment.PositionCorrectionMeters.Length() <=
                ContactTuning.Reference.MaximumPositionCorrectionMeters + 1e-5f));
        Assert.True(adjustments[0].PositionCorrectionMeters.X < 0);
        Assert.True(adjustments[1].PositionCorrectionMeters.X > 0);
    }

    [Fact]
    public void SeparatingOverlap_KeepsOutwardVelocityAndStillCorrectsPosition()
    {
        ContactBody[] bodies =
        [
            ContactScenario.Body(0, -0.2f, 0, -1f, 0),
            ContactScenario.Body(1, 0.2f, 0, 1f, 0)
        ];

        (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);
        Assert.Equal(1, count);
        Assert.Equal(0f, candidates[0].Fraction);
        Assert.True(candidates[0].OverlapMeters > 0f);
        Assert.Equal(0f, candidates[0].ClosingSpeedMetersPerSecond);

        ContactAdjustment[] adjustments = ContactScenario.Solve(bodies, candidates.AsSpan(0, count));
        Assert.Equal(Vector3.Zero, adjustments[0].VelocityAdjustmentMetersPerSecond);
        Assert.Equal(Vector3.Zero, adjustments[1].VelocityAdjustmentMetersPerSecond);
        Assert.True(adjustments[0].PositionCorrectionMeters.X < 0);
        Assert.True(adjustments[1].PositionCorrectionMeters.X > 0);
    }

    [Fact]
    public void DensePile_ResolvesEveryBodyWithoutEnergyGain()
    {
        ContactBody[] bodies =
        [
            ContactScenario.Body(0, 0, 0, 0.2f, -0.1f),
            ContactScenario.Body(1, 0.25f, 0.1f, -0.5f, 0.2f),
            ContactScenario.Body(2, -0.2f, 0.3f, 0.4f, -0.5f),
            ContactScenario.Body(3, 0.28f, -0.18f, -0.3f, 0.4f),
            ContactScenario.Body(4, -0.35f, -0.25f, 0.6f, 0.3f)
        ];

        (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);
        Assert.Equal(10, count);
        ContactAdjustment[] adjustments = ContactScenario.Solve(bodies, candidates.AsSpan(0, count));

        for (int index = 0; index < adjustments.Length; index++)
        {
            ContactScenario.AssertFinite(adjustments[index]);
            Assert.True(adjustments[index].PositionCorrectionMeters.Length() <=
                ContactTuning.Reference.MaximumPositionCorrectionMeters + 1e-5f);
            Assert.True(adjustments[index].VelocityAdjustmentMetersPerSecond != Vector3.Zero ||
                adjustments[index].PositionCorrectionMeters != Vector3.Zero,
                $"Body {index} received no passive contact resolution.");
        }

        ContactBody[] applied = ContactScenario.Apply(bodies, adjustments);
        double before = ContactScenario.KineticEnergy(bodies);
        double after = ContactScenario.KineticEnergy(applied);
        Assert.True(after <= before + 1e-9, $"Dense contact gained energy: {before} -> {after}.");
        Vector2 momentumBefore = ContactScenario.Momentum(bodies);
        Vector2 momentumAfter = ContactScenario.Momentum(applied);
        ContactScenario.AssertClose(momentumBefore.X, momentumAfter.X, 1e-3f);
        ContactScenario.AssertClose(momentumBefore.Y, momentumAfter.Y, 1e-3f);
    }

    [Fact]
    public void RepeatedLowVelocityContact_ConvergesWithoutOscillationGrowth()
    {
        ContactBody[] bodies =
        [
            ContactScenario.Body(0, -0.34f, 0, 0.2f, 0),
            ContactScenario.Body(1, 0.34f, 0, -0.2f, 0)
        ];
        var separations = new float[60];
        var speeds = new float[60];

        for (int tick = 0; tick < separations.Length; tick++)
        {
            (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);
            ContactAdjustment[] adjustments = ContactScenario.Solve(bodies, candidates.AsSpan(0, count));
            ContactBody[] applied = ContactScenario.Apply(bodies, adjustments);
            separations[tick] = ContactScenario.Distance(applied[0], applied[1]);
            speeds[tick] = MathF.Max(ContactScenario.Speed(applied[0]), ContactScenario.Speed(applied[1]));

            bodies =
            [
                applied[0] with
                {
                    PositionMeters = applied[0].PositionMeters + new Vector3(0.2f, 0, 0) * ContactScenario.StepSeconds,
                    VelocityMetersPerSecond = new Vector3(0.2f, 0, 0)
                },
                applied[1] with
                {
                    PositionMeters = applied[1].PositionMeters + new Vector3(-0.2f, 0, 0) * ContactScenario.StepSeconds,
                    VelocityMetersPerSecond = new Vector3(-0.2f, 0, 0)
                }
            ];
        }

        Assert.InRange(separations[^1], 0.68f, 0.7001f);
        Assert.All(speeds, speed => Assert.True(speed <= 0.25f,
            $"Repeated low-velocity contact produced artificial speed {speed} m/s."));
        Assert.All(separations, separation => Assert.True(separation <= 0.7001f,
            $"The pair penetrated its resting separation: {separation} m."));
        for (int tick = 1; tick < separations.Length; tick++)
        {
            Assert.True(separations[tick] >= separations[tick - 1] - 1e-5f,
                $"Separations converged non-monotonically at tick {tick}.");
        }

        float lastRange = separations[^1] - separations[^10];
        Assert.True(lastRange <= 1e-3f, $"The last ten ticks still oscillated by {lastRange} m.");
    }

    [Fact]
    public void AnalyticalTwoBodyMomentum_MatchesTheClippedTractionImpulse()
    {
        ContactBody[] bodies =
        [
            ContactScenario.Body(0, -0.3f, 0, 2f, 0, mass: 45f, traction: 0.2f),
            ContactScenario.Body(1, 0.3f, 0, -2f, 0, mass: 160f, traction: 0.2f)
        ];

        (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);
        ContactAdjustment[] adjustments = ContactScenario.Solve(bodies, candidates.AsSpan(0, count));

        // The unconstrained inelastic impulse exceeds the 45 kg body's traction budget, so the solver
        // applies the budget instead. Expected values assume exact float arithmetic; the documented 1e-4
        // tolerance covers normalization and accumulated float rounding.
        float budget = 45f * 0.2f * 240f * ContactScenario.StepSeconds;
        ContactScenario.AssertClose(1.2f, 2f + adjustments[0].VelocityAdjustmentMetersPerSecond.X);
        ContactScenario.AssertClose(-1.775f, -2f + adjustments[1].VelocityAdjustmentMetersPerSecond.X);
        ContactScenario.AssertClose(-budget / 45f, adjustments[0].VelocityAdjustmentMetersPerSecond.X);
        ContactScenario.AssertClose(budget / 160f, adjustments[1].VelocityAdjustmentMetersPerSecond.X);

        ContactBody[] applied = ContactScenario.Apply(bodies, adjustments);
        ContactScenario.AssertClose(-230f, ContactScenario.Momentum(applied).X, 1e-3f);
        Assert.True(MathF.Abs(adjustments[0].VelocityAdjustmentMetersPerSecond.X) < 1.5f,
            "Traction dissipation should clip the lighter body's impulse below the unconstrained solve.");
    }

    [Fact]
    public void Solver_IsDeterministicAcrossIndependentInvocationsAndDoesNotMutateInputs()
    {
        ContactBody[] bodies =
        [
            ContactScenario.Body(0, 0, 0, 0.2f, -0.1f),
            ContactScenario.Body(1, 0.25f, 0.1f, -0.5f, 0.2f),
            ContactScenario.Body(2, -0.2f, 0.3f, 0.4f, -0.5f),
            ContactScenario.Body(3, 0.28f, -0.18f, -0.3f, 0.4f),
            ContactScenario.Body(4, -0.35f, -0.25f, 0.6f, 0.3f)
        ];
        ContactBody[] snapshot = bodies.ToArray();
        (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);

        ContactAdjustment[] first = ContactScenario.Solve(bodies, candidates.AsSpan(0, count));
        ContactAdjustment[] second = ContactScenario.Solve(bodies, candidates.AsSpan(0, count));

        Assert.Equal(first, second);
        for (int index = 0; index < bodies.Length; index++)
        {
            Assert.Equal(snapshot[index], bodies[index]);
        }
    }

    [Fact]
    public void Solver_LeavesSlotsWithoutContactAtZero()
    {
        ContactBody[] bodies =
        [
            ContactScenario.Body(0, -0.2f, 0),
            ContactScenario.Body(1, 0.2f, 0),
            ContactScenario.Body(2, 5f, 0)
        ];
        (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);
        Assert.Equal(1, count);

        var solver = new ContactSolver(ContactTuning.Reference);
        var adjustments = new ContactAdjustment[5];
        solver.Solve(bodies, candidates.AsSpan(0, count), adjustments, ContactScenario.StepSeconds);

        for (int slot = 2; slot < adjustments.Length; slot++)
        {
            Assert.Equal(new ContactAdjustment(slot, Vector3.Zero, Vector3.Zero, 0), adjustments[slot]);
        }
    }

    [Fact]
    public void Solver_SupportsSparseAscendingSlotsAndFillsOnlySuppliedEntries()
    {
        ContactBody[] bodies =
        [
            ContactScenario.Body(0, -0.2f, 0),
            ContactScenario.Body(2, 0.2f, 0)
        ];
        (ContactManifold[] candidates, int count) = ContactScenario.Detect(bodies);
        Assert.Equal(1, count);
        Assert.Equal((0, 2), (candidates[0].FirstSlot, candidates[0].SecondSlot));

        var solver = new ContactSolver(ContactTuning.Reference);
        var adjustments = new ContactAdjustment[4];
        solver.Solve(bodies, candidates.AsSpan(0, count), adjustments, ContactScenario.StepSeconds);

        Assert.Equal(new ContactAdjustment(1, Vector3.Zero, Vector3.Zero, 0), adjustments[1]);
        Assert.Equal(new ContactAdjustment(3, Vector3.Zero, Vector3.Zero, 0), adjustments[3]);
        Assert.True(adjustments[0].PositionCorrectionMeters.X < 0);
        Assert.True(adjustments[2].PositionCorrectionMeters.X > 0);
    }

    [Fact]
    public void Solver_UsesSlotIdentitiesRatherThanInputArrayOrder()
    {
        ContactBody lower = ContactScenario.Body(0, -0.2f, 0);
        ContactBody higher = ContactScenario.Body(1, 0.2f, 0);
        ContactBody[] ordered = [lower, higher];
        (ContactManifold[] candidates, int count) = ContactScenario.Detect(ordered);

        ContactAdjustment[] orderedAdjustments = ContactScenario.Solve(ordered, candidates.AsSpan(0, count));
        ContactBody[] reversed = [higher, lower];
        ContactAdjustment[] reversedAdjustments = ContactScenario.Solve(reversed, candidates.AsSpan(0, count));

        Assert.Equal(orderedAdjustments, reversedAdjustments);
    }

    [Fact]
    public void Solver_RejectsInvalidInputs()
    {
        ContactBody valid = ContactScenario.Body(0, 0, 0);
        ContactBody other = ContactScenario.Body(1, 0.4f, 0);
        ContactBody nanBody = valid with { VelocityMetersPerSecond = new Vector3(float.NaN, 0, 0) };
        var validManifold = new ContactManifold(0, 1, 0f, Vector2.UnitX, 0.1f, 1f);
        var solver = new ContactSolver(ContactTuning.Reference);
        var adjustments = new ContactAdjustment[2];

        Assert.ThrowsAny<ArgumentException>(() =>
            solver.Solve([nanBody, other], [validManifold], adjustments, ContactScenario.StepSeconds));
        Assert.ThrowsAny<ArgumentException>(() =>
            solver.Solve([valid, other], [validManifold], new ContactAdjustment[1], ContactScenario.StepSeconds));
        Assert.ThrowsAny<ArgumentException>(() =>
            solver.Solve([valid, other], [validManifold], adjustments, 0));
        Assert.ThrowsAny<ArgumentException>(() =>
            solver.Solve([valid, other], [validManifold], adjustments, float.NaN));
        Assert.ThrowsAny<ArgumentException>(() =>
            solver.Solve([valid, other with { Slot = 0 }], [validManifold], adjustments,
                ContactScenario.StepSeconds));

        ContactManifold[] invalidManifolds =
        [
            validManifold with { Fraction = float.NaN },
            validManifold with { Fraction = 1.1f },
            validManifold with { Normal = Vector2.Zero },
            validManifold with { Normal = new Vector2(float.NaN, 0) },
            validManifold with { OverlapMeters = -0.1f },
            validManifold with { OverlapMeters = float.PositiveInfinity },
            validManifold with { ClosingSpeedMetersPerSecond = -1f },
            validManifold with { SecondSlot = 2 }
        ];
        foreach (ContactManifold invalid in invalidManifolds)
        {
            Assert.ThrowsAny<ArgumentException>(() =>
                solver.Solve([valid, other], [invalid], adjustments, ContactScenario.StepSeconds));
        }

        ContactManifold later = validManifold with { FirstSlot = 1, SecondSlot = 2, Fraction = 0.2f };
        ContactManifold earlier = validManifold with { Fraction = 0.9f };
        ContactBody third = ContactScenario.Body(2, 0.8f, 0);
        Assert.ThrowsAny<ArgumentException>(() =>
            solver.Solve([valid, other, third], [earlier, later], new ContactAdjustment[3],
                ContactScenario.StepSeconds));
        Assert.ThrowsAny<ArgumentException>(() => solver.Solve(
            [valid, other],
            new ContactManifold[ContactValidation.MaximumManifoldCandidates + 1],
            adjustments,
            ContactScenario.StepSeconds));
    }

    [Fact]
    public void Tuning_AcceptsTheReferenceAndRejectsOutOfRangeValues()
    {
        _ = new ContactSolver(ContactTuning.Reference);
        Assert.Throws<ArgumentNullException>(() => new ContactSolver(null!));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() =>
            new ContactSolver(new ContactTuning(PositionCorrectionPercent: 0)));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() =>
            new ContactSolver(new ContactTuning(MaximumPositionCorrectionMeters: 0.6f)));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() =>
            new ContactSolver(new ContactTuning(PlayerRestitution: -0.1f)));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() =>
            new ContactSolver(new ContactTuning(SolverIterations: 0)));
        Assert.ThrowsAny<ArgumentOutOfRangeException>(() =>
            new ContactSolver(new ContactTuning(SolverIterations: 17)));
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingThrow;

public sealed class QuarterbackDispersionTests
{
    [Fact]
    public void SameSeedProducesTheSameRelease()
    {
        ThrowPlan first = QuarterbackFixture.Plan(QuarterbackFixture.ChestTarget, seed: 1234);
        ThrowPlan second = QuarterbackFixture.Plan(QuarterbackFixture.ChestTarget, seed: 1234);
        ThrowPlan other = QuarterbackFixture.Plan(QuarterbackFixture.ChestTarget, seed: 4321);

        Assert.Equal(first.Aim, second.Aim);
        Assert.Equal(first.Velocity, second.Velocity);
        Assert.Equal(first.Landing, second.Landing);
        Assert.NotEqual(first.Velocity, other.Velocity);
    }

    [Fact]
    public void AccuracyAndMechanicsReduceAngularDispersion()
    {
        Vector3 target = new(25, 0, 1.35f);
        QuarterbackAttributes poor = QuarterbackFixture.FullConfidence() with { Accuracy = 0, Mechanics = 0 };
        QuarterbackAttributes accurate = QuarterbackFixture.FullConfidence();

        float poorMean = MeanAngularError(target, poor);
        float accurateMean = MeanAngularError(target, accurate);

        Assert.True(poorMean > accurateMean * 4,
            $"Poor execution averaged {poorMean:F4} rad, accurate execution {accurateMean:F4} rad.");
    }

    [Fact]
    public void MovingAccuracyAndFootworkReduceMovementDispersion()
    {
        Vector3 target = new(25, 0, 1.35f);
        PlayerSnapshot moving = QuarterbackFixture.Player(velocity: new Vector3(7, 1, 0));
        QuarterbackAttributes poor = QuarterbackFixture.FullConfidence() with { MovingAccuracy = 0, Footwork = 0 };
        QuarterbackAttributes sound = QuarterbackFixture.FullConfidence();

        float poorMean = MeanAngularError(target, poor, moving);
        float soundMean = MeanAngularError(target, sound, moving);

        Assert.True(poorMean > soundMean * 2,
            $"Poor moving mechanics averaged {poorMean:F4} rad, sound mechanics {soundMean:F4} rad.");
    }

    [Fact]
    public void OrientationSensitivityAddsDispersionOnCrossBodyThrows()
    {
        Vector3 target = new(0, 20, 1.35f);
        QuarterbackAttributes insensitive = QuarterbackFixture.FullConfidence(orientationSensitivity: 0);
        QuarterbackAttributes sensitive = QuarterbackFixture.FullConfidence(orientationSensitivity: 1);

        float insensitiveMean = MeanAngularError(target, insensitive);
        float sensitiveMean = MeanAngularError(target, sensitive);

        Assert.True(sensitiveMean > insensitiveMean * 2,
            $"Cross-body sensitivity averaged {sensitiveMean:F4} rad, insensitive {insensitiveMean:F4} rad.");
    }

    [Fact]
    public void DispersionConsumesASeededBoundedStream()
    {
        var random = new SplitMix64(77);
        for (int i = 0; i < 16; i++)
        {
            ThrowPlan plan = Quarterback.Plan(
                QuarterbackFixture.Player(),
                QuarterbackFixture.ReleasePoint,
                null,
                QuarterbackFixture.ChestTarget,
                default,
                PassStyle.Touch,
                0,
                QuarterbackFixture.FullConfidence(),
                FootballProperties.Reference,
                QuarterbackFixture.Bounds,
                QuarterbackFixture.StepSeconds,
                ref random);
            float speed = plan.Velocity.Length();
            Assert.True(float.IsFinite(speed) && speed is > 0 and < 31);
        }

        var replayed = new SplitMix64(77);
        for (int i = 0; i < 16; i++)
        {
            ThrowPlan plan = Quarterback.Plan(
                QuarterbackFixture.Player(),
                QuarterbackFixture.ReleasePoint,
                null,
                QuarterbackFixture.ChestTarget,
                default,
                PassStyle.Touch,
                0,
                QuarterbackFixture.FullConfidence(),
                FootballProperties.Reference,
                QuarterbackFixture.Bounds,
                QuarterbackFixture.StepSeconds,
                ref replayed);
            float speed = plan.Velocity.Length();
            Assert.True(float.IsFinite(speed) && speed is > 0 and < 31);
        }

        Assert.Equal(random.State, replayed.State);
    }

    [Fact]
    public void PassStyleChangesReleaseDispersion()
    {
        Vector3 target = new(25, 0, 1.35f);
        QuarterbackAttributes ordinary = QuarterbackFixture.FullConfidence() with { Accuracy = 0.3f, Mechanics = 0.3f };

        float bulletMean = MeanAngularError(target, ordinary, style: PassStyle.Bullet);
        float lobMean = MeanAngularError(target, ordinary, style: PassStyle.Lob);

        Assert.True(lobMean > bulletMean * 1.10f,
            $"Lob dispersion {lobMean:F4} rad was not meaningfully above bullet {bulletMean:F4} rad.");
    }

    private static float MeanAngularError(
        Vector3 target,
        QuarterbackAttributes skill,
        PlayerSnapshot? quarterback = null,
        PassStyle style = PassStyle.Touch)
    {
        float total = 0;
        const int samples = 64;
        for (ulong seed = 1; seed <= samples; seed++)
        {
            ThrowPlan plan = QuarterbackFixture.Plan(
                target, style: style, skill: skill, quarterback: quarterback, seed: seed);
            Vector2 aimed = new(plan.Aim.X - QuarterbackFixture.ReleasePoint.X, plan.Aim.Y - QuarterbackFixture.ReleasePoint.Y);
            Vector2 actual = new(plan.Velocity.X, plan.Velocity.Y);
            Assert.True(aimed.LengthSquared() > 0 && actual.LengthSquared() > 0);
            aimed = Vector2.Normalize(aimed);
            actual = Vector2.Normalize(actual);
            total += MathF.Acos(Math.Clamp(Vector2.Dot(aimed, actual), -1, 1));
        }

        return total / samples;
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingThrow;

public sealed class QuarterbackValidationTests
{
    [Fact]
    public void PreparationTicksShortenWithReleaseSkillAndTrackTheTickRate()
    {
        var quick = new QuarterbackAttributes(ReleaseSpeed: 0.95f);
        var slow = new QuarterbackAttributes(ReleaseSpeed: 0.05f);

        int quickSixty = Quarterback.PreparationTicks(quick, 60);
        int slowSixty = Quarterback.PreparationTicks(slow, 60);
        int quickOneTwenty = Quarterback.PreparationTicks(quick, 120);

        Assert.True(quickSixty >= 1);
        Assert.True(slowSixty > quickSixty);
        Assert.Equal(quickSixty * 2, quickOneTwenty);
        Assert.InRange(Quarterback.PreparationTicks(QuarterbackAttributes.Reference, 60), 10, 30);
    }

    [Fact]
    public void ExtremeFinitePlacementIsClampedToFourMeters()
    {
        ThrowPlan plan = QuarterbackFixture.Plan(
            QuarterbackFixture.ChestTarget, placement: new Vector2(float.MaxValue, 0));

        Assert.True(IsFinite(plan.Aim));
        Assert.Equal(QuarterbackFixture.ChestTarget.X + 4f, plan.Aim.X, 2);
        Assert.True(IsFinite(plan.Velocity));
        Assert.True(IsFinite(plan.Landing));
    }

    [Fact]
    public void UnreachableDistanceUsesABoundedClosestApproximation()
    {
        QuarterbackAttributes capped = QuarterbackFixture.FullConfidence(maximumSpeed: 20);
        Vector3 target = new(120, 0, 1.35f);

        ThrowPlan plan = QuarterbackFixture.Plan(target, PassStyle.Touch, skill: capped);

        Assert.False(plan.Reachable);
        Assert.Equal(target, plan.Aim);
        Assert.True(IsFinite(plan.Velocity));
        Assert.True(plan.Velocity.Length() <= 20.05f);
        Assert.True(IsFinite(plan.Landing));
        Assert.True(plan.Landing.X > 5, $"The approximation only reached x={plan.Landing.X}.");
        Assert.True(MathF.Abs(plan.Landing.X) <= QuarterbackFixture.Bounds.X);
        Assert.True(MathF.Abs(plan.Landing.Y) <= QuarterbackFixture.Bounds.Y);
    }

    [Fact]
    public void ExtremeTargetsRemainFiniteAndPredictable()
    {
        Vector3 target = new(1e30f, -1e30f, 1.35f);

        ThrowPlan plan = QuarterbackFixture.Plan(target, PassStyle.Bullet);

        Assert.False(plan.Reachable);
        Assert.True(IsFinite(plan.Aim));
        Assert.True(IsFinite(plan.Velocity));
        Assert.True(plan.Velocity.Length() <= QuarterbackAttributes.Reference.MaximumThrowMetersPerSecond * 1.01f);
        Assert.True(IsFinite(plan.Landing));
        Assert.True(MathF.Abs(plan.Landing.X) <= QuarterbackFixture.Bounds.X + 0.01f);
        Assert.True(MathF.Abs(plan.Landing.Y) <= QuarterbackFixture.Bounds.Y + 0.01f);
    }

    [Fact]
    public void TargetsOutsidePracticeBoundsAreNotReachable()
    {
        Vector3 target = new(QuarterbackFixture.Bounds.X + 10, 0, 1.35f);

        ThrowPlan plan = QuarterbackFixture.Plan(target, PassStyle.Touch);

        Assert.False(plan.Reachable);
        Assert.True(IsFinite(plan.Velocity));
        Assert.True(plan.Velocity.Length() <= QuarterbackAttributes.Reference.MaximumThrowMetersPerSecond * 1.01f);
    }

    [Fact]
    public void TargetsBelowTheGroundAreNotReachable()
    {
        Vector3 target = new(12, 0, -1);

        ThrowPlan plan = QuarterbackFixture.Plan(target, PassStyle.Touch);

        Assert.False(plan.Reachable);
        Assert.True(IsFinite(plan.Velocity));
    }

    [Theory]
    [MemberData(nameof(InvalidPlans))]
    public void InvalidLaunchGeometryIsRejected(InvalidPlan invalid)
    {
        var random = new SplitMix64(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => Quarterback.Plan(
            invalid.Quarterback ?? QuarterbackFixture.Player(),
            invalid.Origin ?? QuarterbackFixture.ReleasePoint,
            null,
            invalid.Target ?? QuarterbackFixture.ChestTarget,
            invalid.Placement ?? default,
            invalid.Style ?? PassStyle.Touch,
            invalid.Preference ?? 0,
            invalid.Skill ?? QuarterbackAttributes.Reference,
            invalid.Ball ?? FootballProperties.Reference,
            invalid.Bounds ?? QuarterbackFixture.Bounds,
            invalid.Dt ?? QuarterbackFixture.StepSeconds,
            ref random));
    }

    [Fact]
    public void InvalidTickRateIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Quarterback.PreparationTicks(QuarterbackAttributes.Reference, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Quarterback.PreparationTicks(QuarterbackAttributes.Reference, 1001));
    }

    [Fact]
    public void InvalidBallOrSkillProfilesAreRejected()
    {
        var random = new SplitMix64(1);
        Assert.Throws<ArgumentOutOfRangeException>(() => Quarterback.Plan(
            QuarterbackFixture.Player(), QuarterbackFixture.ReleasePoint, null, QuarterbackFixture.ChestTarget,
            default, PassStyle.Touch, 0, new QuarterbackAttributes(Accuracy: 2), FootballProperties.Reference,
            QuarterbackFixture.Bounds, QuarterbackFixture.StepSeconds, ref random));
        Assert.Throws<ArgumentOutOfRangeException>(() => Quarterback.Plan(
            QuarterbackFixture.Player(), QuarterbackFixture.ReleasePoint, null, QuarterbackFixture.ChestTarget,
            default, PassStyle.Touch, 0, QuarterbackAttributes.Reference, new FootballProperties(MassKilograms: 0),
            QuarterbackFixture.Bounds, QuarterbackFixture.StepSeconds, ref random));
    }

    public static TheoryData<InvalidPlan> InvalidPlans => new()
    {
        new InvalidPlan { Target = new Vector3(float.NaN, 0, 1) },
        new InvalidPlan { Origin = new Vector3(0, float.PositiveInfinity, 1) },
        new InvalidPlan { Placement = new Vector2(float.NaN, 0) },
        new InvalidPlan { Preference = float.NaN },
        new InvalidPlan { Dt = 0 },
        new InvalidPlan { Dt = float.NaN },
        new InvalidPlan { Bounds = new Vector2(-1, 20) },
        new InvalidPlan { Bounds = new Vector2(float.NaN, 20) },
        new InvalidPlan { Style = (PassStyle)99 }
    };

    public sealed class InvalidPlan
    {
        public Vector3? Target { get; init; }
        public Vector3? Origin { get; init; }
        public Vector2? Placement { get; init; }
        public float? Preference { get; init; }
        public float? Dt { get; init; }
        public Vector2? Bounds { get; init; }
        public PassStyle? Style { get; init; }
        public PlayerSnapshot? Quarterback { get; init; }
        public QuarterbackAttributes? Skill { get; init; }
        public FootballProperties? Ball { get; init; }
    }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

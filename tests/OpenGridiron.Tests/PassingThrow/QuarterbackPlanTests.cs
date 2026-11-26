// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingThrow;

public sealed class QuarterbackPlanTests
{
    [Theory]
    [InlineData(PassStyle.Bullet, 5f)]
    [InlineData(PassStyle.Bullet, 20f)]
    [InlineData(PassStyle.Bullet, 40f)]
    [InlineData(PassStyle.Touch, 5f)]
    [InlineData(PassStyle.Touch, 20f)]
    [InlineData(PassStyle.Touch, 40f)]
    [InlineData(PassStyle.Lob, 5f)]
    [InlineData(PassStyle.Lob, 20f)]
    [InlineData(PassStyle.Lob, 40f)]
    public void ReferenceSkill_ReachesUnobstructedChestTargets(PassStyle style, float distance)
    {
        Vector3 target = new(distance, 0, 1.35f);

        ThrowPlan plan = QuarterbackFixture.Plan(target, style);

        Assert.True(plan.Reachable, $"{style} from {distance} m should be reachable.");
        Assert.True(float.IsFinite(plan.Velocity.X) && float.IsFinite(plan.Velocity.Y) && float.IsFinite(plan.Velocity.Z));
        Assert.True(plan.Velocity.Length() <= QuarterbackAttributes.Reference.MaximumThrowMetersPerSecond * 1.01f);
        Assert.True(
            QuarterbackFixture.ClosestApproach(QuarterbackFixture.ReleasePoint, plan, target) < 0.75f,
            $"{style} from {distance} m missed by too much.");
    }

    [Theory]
    [InlineData(5f)]
    [InlineData(25f)]
    [InlineData(40f)]
    public void StylesSeparateByReleaseSpeedAndArc(float distance)
    {
        Vector3 target = new(distance, 0, 1.35f);
        QuarterbackAttributes skill = QuarterbackFixture.FullConfidence();

        ThrowPlan bullet = QuarterbackFixture.Plan(target, PassStyle.Bullet, skill: skill);
        ThrowPlan touch = QuarterbackFixture.Plan(target, PassStyle.Touch, skill: skill);
        ThrowPlan lob = QuarterbackFixture.Plan(target, PassStyle.Lob, skill: skill);

        Assert.True(bullet.Reachable && touch.Reachable && lob.Reachable);
        Assert.True(bullet.Velocity.Length() > touch.Velocity.Length() + 0.5f,
            $"Bullet speed {bullet.Velocity.Length()} was not meaningfully above touch {touch.Velocity.Length()}.");
        Assert.True(touch.Velocity.Length() > lob.Velocity.Length() + 0.5f,
            $"Touch speed {touch.Velocity.Length()} was not meaningfully above lob {lob.Velocity.Length()}.");
        Assert.True(QuarterbackFixture.ElevationRadians(bullet.Velocity) + 0.05f
            < QuarterbackFixture.ElevationRadians(touch.Velocity));
        Assert.True(QuarterbackFixture.ElevationRadians(touch.Velocity) + 0.05f
            < QuarterbackFixture.ElevationRadians(lob.Velocity));
    }

    [Fact]
    public void LiveReceiverIsLedByCommittedVelocity()
    {
        Vector3 target = new(15, 2, 1.35f);
        PlayerSnapshot receiver = QuarterbackFixture.Player(
            id: 3, position: target, velocity: new Vector3(5, 1, 0));

        ThrowPlan stationary = QuarterbackFixture.Plan(target);
        ThrowPlan moving = QuarterbackFixture.Plan(target, receiver: receiver);

        Assert.Equal(target, stationary.Aim);
        Assert.True(moving.Aim.X > target.X + 0.5f, "A receiver running toward +X must be led downfield.");
        Assert.True(moving.Aim.Y > target.Y + 0.1f, "Lead must use the receiver's actual lateral velocity.");
        Assert.True(moving.Aim.X < target.X + 20f, "Lead must stay bounded by the ball's flight time.");
    }

    [Fact]
    public void AnticipationSkillChangesTheLead()
    {
        Vector3 target = new(18, 0, 1.35f);
        PlayerSnapshot receiver = QuarterbackFixture.Player(
            id: 3, position: target, velocity: new Vector3(6, 0, 0));

        ThrowPlan low = QuarterbackFixture.Plan(
            target, receiver: receiver, skill: QuarterbackFixture.FullConfidence() with { Anticipation = 0.2f });
        ThrowPlan high = QuarterbackFixture.Plan(
            target, receiver: receiver, skill: QuarterbackFixture.FullConfidence() with { Anticipation = 1 });

        Assert.True(high.Aim.X > low.Aim.X + 0.25f,
            $"High anticipation led to {high.Aim.X} m, low anticipation to {low.Aim.X} m.");
    }

    [Fact]
    public void PlacementMovesTheAimAndIsBounded()
    {
        ThrowPlan offset = QuarterbackFixture.Plan(QuarterbackFixture.ChestTarget, placement: new Vector2(1.5f, -0.75f));
        Assert.Equal(QuarterbackFixture.ChestTarget.X + 1.5f, offset.Aim.X, 3);
        Assert.Equal(QuarterbackFixture.ChestTarget.Y - 0.75f, offset.Aim.Y, 3);

        ThrowPlan bounded = QuarterbackFixture.Plan(QuarterbackFixture.ChestTarget, placement: new Vector2(100, 0));
        Assert.Equal(QuarterbackFixture.ChestTarget.X + 4f, bounded.Aim.X, 3);
    }

    [Fact]
    public void VelocityPreferenceMovesWithinTheStyle()
    {
        Vector3 target = new(22, 0, 1.35f);
        QuarterbackAttributes skill = QuarterbackFixture.FullConfidence();
        ThrowPlan fast = QuarterbackFixture.Plan(target, PassStyle.Touch, preference: 1, skill: skill);
        ThrowPlan soft = QuarterbackFixture.Plan(target, PassStyle.Touch, preference: -1, skill: skill);

        Assert.True(fast.Velocity.Length() > soft.Velocity.Length() + 0.25f);
        Assert.True(QuarterbackFixture.ElevationRadians(fast.Velocity) < QuarterbackFixture.ElevationRadians(soft.Velocity));
    }

    [Fact]
    public void MovingQuarterbackLosesReleaseSpeed()
    {
        Vector3 target = new(25, 0, 1.35f);
        PlayerSnapshot still = QuarterbackFixture.Player();
        PlayerSnapshot moving = QuarterbackFixture.Player(velocity: new Vector3(8, 0, 0));
        QuarterbackAttributes skill = QuarterbackFixture.FullConfidence(movingStrength: 0.2f);

        ThrowPlan stillPlan = QuarterbackFixture.Plan(target, PassStyle.Bullet, quarterback: still, skill: skill);
        ThrowPlan movingPlan = QuarterbackFixture.Plan(target, PassStyle.Bullet, quarterback: moving, skill: skill);

        Assert.True(stillPlan.Reachable && movingPlan.Reachable);
        Assert.True(movingPlan.Velocity.Length() < stillPlan.Velocity.Length() - 0.5f,
            $"Moving release {movingPlan.Velocity.Length()} was not below still release {stillPlan.Velocity.Length()}.");
    }

    [Fact]
    public void OffAxisOrientationReducesTheAvailableReleaseSpeed()
    {
        Vector3 target = new(0, 20, 1.35f);
        QuarterbackAttributes insensitive = QuarterbackFixture.FullConfidence(orientationSensitivity: 0);
        QuarterbackAttributes sensitive = QuarterbackFixture.FullConfidence(orientationSensitivity: 1);

        ThrowPlan square = QuarterbackFixture.Plan(target, PassStyle.Bullet, skill: insensitive);
        ThrowPlan turned = QuarterbackFixture.Plan(target, PassStyle.Bullet, skill: sensitive);

        Assert.True(square.Reachable && turned.Reachable);
        Assert.True(turned.Velocity.Length() < square.Velocity.Length() - 0.25f);
    }

    [Fact]
    public void UnreachableRequestStillLeadsALiveReceiver()
    {
        Vector3 target = new(120, 0, 1.35f);
        PlayerSnapshot receiver = QuarterbackFixture.Player(
            id: 3, position: target, velocity: new Vector3(6, 0, 0));
        QuarterbackAttributes capped = QuarterbackFixture.FullConfidence(maximumSpeed: 20);

        ThrowPlan plan = QuarterbackFixture.Plan(target, receiver: receiver, skill: capped);

        Assert.False(plan.Reachable);
        Assert.True(plan.Aim.X > target.X + 0.5f);
        Assert.True(plan.Velocity.X > 0);
        Assert.True(plan.Velocity.Length() <= 20.05f);
    }

    [Fact]
    public void BackwardTargetsProduceAFiniteBoundedRelease()
    {
        Vector3 target = new(-12, 0, 1.35f);

        ThrowPlan plan = QuarterbackFixture.Plan(target, PassStyle.Touch);

        Assert.True(plan.Reachable);
        Assert.True(plan.Velocity.X < 0);
        Assert.True(plan.Velocity.Length() <= QuarterbackAttributes.Reference.MaximumThrowMetersPerSecond * 1.01f);
        Assert.True(QuarterbackFixture.ClosestApproach(QuarterbackFixture.ReleasePoint, plan, target) < 0.75f);
    }

    [Fact]
    public void NullReceiverUsesTheManualTargetWithoutLead()
    {
        ThrowPlan plan = QuarterbackFixture.Plan(QuarterbackFixture.ChestTarget);
        Assert.Equal(QuarterbackFixture.ChestTarget, plan.Aim);
    }

    [Fact]
    public void LandingMatchesTheActualFlightPrediction()
    {
        ThrowPlan plan = QuarterbackFixture.Plan(QuarterbackFixture.ChestTarget);
        Vector3 predicted = FootballPhysics.PredictLanding(
            QuarterbackFixture.ReleasePoint, plan.Velocity, FootballProperties.Reference,
            QuarterbackFixture.Bounds, QuarterbackFixture.StepSeconds);

        Assert.Equal(predicted.X, plan.Landing.X, 3);
        Assert.Equal(predicted.Y, plan.Landing.Y, 3);
        Assert.Equal(predicted.Z, plan.Landing.Z, 3);
    }
}

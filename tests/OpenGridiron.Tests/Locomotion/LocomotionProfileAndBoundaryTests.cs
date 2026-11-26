// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Locomotion;

/// <summary>Profile differentiation, physical-limit attribution, initialization and practice bounds.</summary>
public sealed class LocomotionProfileAndBoundaryTests
{
    [Fact]
    public void Profiles_AreValidAndDifferentiateTheRoster()
    {
        PlayerPhysicalProperties[] profiles =
        [
            LocomotionProfiles.WideReceiver,
            LocomotionProfiles.RunningBack,
            LocomotionProfiles.Quarterback,
            LocomotionProfiles.Linebacker,
            LocomotionProfiles.OffensiveLineman
        ];

        Assert.All(profiles, profile =>
        {
            Assert.True(float.IsFinite(profile.MassKilograms) && profile.MassKilograms > 0);
            Assert.True(float.IsFinite(profile.MaxSpeedMetersPerSecond) && profile.MaxSpeedMetersPerSecond > 0);
            Assert.True(float.IsFinite(profile.MaxSprintSpeedMetersPerSecond));
            Assert.True(profile.MaxSprintSpeedMetersPerSecond >= profile.MaxSpeedMetersPerSecond);
            Assert.True(float.IsFinite(profile.AccelerationMetersPerSecondSquared) &&
                profile.AccelerationMetersPerSecondSquared > 0);
            Assert.True(float.IsFinite(profile.BrakingMetersPerSecondSquared) &&
                profile.BrakingMetersPerSecondSquared > 0);
            Assert.True(float.IsFinite(profile.TurnRateRadiansPerSecond) && profile.TurnRateRadiansPerSecond > 0);
            Assert.True(float.IsFinite(profile.HeightMeters));
            Assert.InRange(profile.HeightMeters, 1.5f, 2.2f);
            Assert.True(float.IsFinite(profile.GroundTraction) && profile.GroundTraction > 0);
        });

        Assert.True(profiles.Select(static profile => profile.MaxSprintSpeedMetersPerSecond).Distinct().Count() >= 2);
        Assert.True(profiles.Select(static profile => profile.AccelerationMetersPerSecondSquared).Distinct().Count() >= 2);
    }

    [Fact]
    public void Profiles_ProduceDifferentFieldResultsForTheSameInput()
    {
        PlayerPhysicalProperties receiver = LocomotionProfiles.WideReceiver;
        PlayerPhysicalProperties lineman = LocomotionProfiles.OffensiveLineman;
        Assert.True(receiver.MaxSprintSpeedMetersPerSecond > lineman.MaxSprintSpeedMetersPerSecond,
            "The receiver profile should have a higher sprint cap than the lineman profile.");

        using MatchRunner wr = LocomotionScenario.Runner(receiver);
        using MatchRunner ol = LocomotionScenario.Runner(lineman);
        PlayerSnapshot receiverRun = LocomotionScenario.Run(wr, 300, 1f, 0f, sprint: true);
        PlayerSnapshot linemanRun = LocomotionScenario.Run(ol, 300, 1f, 0f, sprint: true);

        Assert.True(receiverRun.PositionMeters.X > linemanRun.PositionMeters.X + 1f,
            "The faster profile should cover more ground under the same sprint input.");
        Assert.True(LocomotionScenario.Speed(receiverRun) >
            LocomotionScenario.Speed(linemanRun) + 0.5f);
    }

    [Fact]
    public void AccelerationBudget_AttributesTheTimeToReachTheCap()
    {
        PlayerPhysicalProperties quick = LocomotionScenario.Physical(acceleration: 10f);
        PlayerPhysicalProperties slow = LocomotionScenario.Physical(acceleration: 3f);
        using MatchRunner quickRunner = LocomotionScenario.Runner(quick);
        using MatchRunner slowRunner = LocomotionScenario.Runner(slow);

        int quickTicks = TicksToSpeed(quickRunner, quick.MaxSpeedMetersPerSecond * 0.9f);
        int slowTicks = TicksToSpeed(slowRunner, slow.MaxSpeedMetersPerSecond * 0.9f);

        Assert.True(quickTicks < slowTicks,
            $"Acceleration 10 reached 90% in {quickTicks} ticks, acceleration 3 in {slowTicks}.");
        Assert.True(quickTicks < int.MaxValue && slowTicks < int.MaxValue);
    }

    [Fact]
    public void BrakingBudget_AttributesTheStoppingDistance()
    {
        PlayerPhysicalProperties hard = LocomotionScenario.Physical(braking: 10f);
        PlayerPhysicalProperties soft = LocomotionScenario.Physical(braking: 4f);
        using MatchRunner hardRunner = LocomotionScenario.Runner(hard);
        using MatchRunner softRunner = LocomotionScenario.Runner(soft);

        PlayerSnapshot hardCruise = LocomotionScenario.Run(hardRunner, 400, 1f, 0f, sprint: true);
        PlayerSnapshot softCruise = LocomotionScenario.Run(softRunner, 400, 1f, 0f, sprint: true);
        LocomotionScenario.AssertClose(
            LocomotionScenario.Speed(hardCruise), LocomotionScenario.Speed(softCruise), 1e-3);

        double hardDistance = LocomotionScenario.StopDistance(hardRunner, hardCruise);
        double softDistance = LocomotionScenario.StopDistance(softRunner, softCruise);

        Assert.True(hardDistance < softDistance * 0.6,
            $"Braking 10 stopped in {hardDistance} m, braking 4 in {softDistance} m.");
        Assert.True(hardDistance > 1f);
    }

    [Fact]
    public void TurnRateBudget_AttributesTheCutTime()
    {
        PlayerPhysicalProperties agile = LocomotionScenario.Physical(turnRate: 8f);
        PlayerPhysicalProperties stiff = LocomotionScenario.Physical(turnRate: 2f);
        using MatchRunner agileRunner = LocomotionScenario.Runner(agile);
        using MatchRunner stiffRunner = LocomotionScenario.Runner(stiff);

        int agileTicks = TicksToHeading(agileRunner, Math.PI / 2);
        int stiffTicks = TicksToHeading(stiffRunner, Math.PI / 2);

        Assert.True(agileTicks < stiffTicks,
            $"Turn rate 8 reached 90 degrees in {agileTicks} ticks, turn rate 2 in {stiffTicks}.");
        Assert.True(agileTicks < int.MaxValue && stiffTicks < int.MaxValue);
    }

    [Fact]
    public void MassAndHeight_DoNotScaleStraightLineAcceleration()
    {
        PlayerPhysicalProperties light = LocomotionScenario.Physical(
            acceleration: 5f, mass: 75f, heightMeters: 1.75f);
        PlayerPhysicalProperties heavy = LocomotionScenario.Physical(
            acceleration: 5f, mass: 125f, heightMeters: 2.0f);
        using MatchRunner first = LocomotionScenario.Runner(light);
        using MatchRunner second = LocomotionScenario.Runner(heavy);

        for (int tick = 1; tick <= 120; tick++)
        {
            PlayerSnapshot a = LocomotionScenario.Commit(first, 1f, 0f);
            PlayerSnapshot b = LocomotionScenario.Commit(second, 1f, 0f);
            Assert.Equal(b.PositionMeters, a.PositionMeters);
            Assert.Equal(b.VelocityMetersPerSecond, a.VelocityMetersPerSecond);
            Assert.Equal(b.HeadingRadians, a.HeadingRadians);
        }
    }

    [Fact]
    public void GroundTraction_ScalesTheVelocityChangeBudget()
    {
        PlayerPhysicalProperties lowTraction = LocomotionScenario.Physical(groundTraction: 0.5f);
        PlayerPhysicalProperties highTraction = LocomotionScenario.Physical(groundTraction: 1f);
        using MatchRunner low = LocomotionScenario.Runner(lowTraction);
        using MatchRunner high = LocomotionScenario.Runner(highTraction);

        PlayerSnapshot lowFirst = LocomotionScenario.Commit(low, 1f, 0f);
        PlayerSnapshot highFirst = LocomotionScenario.Commit(high, 1f, 0f);
        Assert.True(LocomotionScenario.Speed(lowFirst) < LocomotionScenario.Speed(highFirst) * 0.6f);

        PlayerSnapshot lowRun = LocomotionScenario.Run(low, 120, 1f, 0f);
        PlayerSnapshot highRun = LocomotionScenario.Run(high, 120, 1f, 0f);
        Assert.True(LocomotionScenario.Speed(lowRun) < LocomotionScenario.Speed(highRun));
    }

    [Fact]
    public void PracticeBoundary_RemovesOutwardVelocityAndPreservesTangentialTravel()
    {
        SimulationConfiguration configuration = LocomotionScenario.Configuration(5f);
        double boundX = configuration.Field.EndLineXMeters + configuration.PracticeRunoffMeters;
        using MatchRunner runner = LocomotionScenario.Runner(
            configuration: configuration,
            position: new Vector3((float)boundX - 0.02f, 0, 0));

        PlayerSnapshot player = LocomotionScenario.Run(runner, 180, 1f, 1f, sprint: true);

        LocomotionScenario.AssertInsidePracticeBounds(player, configuration);
        Assert.True(player.VelocityMetersPerSecond.X <= 1e-4f,
            $"Outward X velocity survived at the practice boundary: {player.VelocityMetersPerSecond.X}.");
        Assert.True(player.VelocityMetersPerSecond.Y > 0.5f,
            "Tangential +Y travel should be preserved at the end-line boundary.");
        Assert.True(player.PositionMeters.Y > 1f);
    }

    [Fact]
    public void SidelineBoundary_RemovesOutwardVelocityAndPreservesTangentialTravel()
    {
        SimulationConfiguration configuration = LocomotionScenario.Configuration(5f);
        double boundY = configuration.Field.SidelineYMeters + configuration.PracticeRunoffMeters;
        using MatchRunner runner = LocomotionScenario.Runner(
            configuration: configuration,
            position: new Vector3(0, (float)boundY - 0.02f, 0));

        PlayerSnapshot player = LocomotionScenario.Run(runner, 180, 1f, 1f, sprint: true, keepFacing: true);

        LocomotionScenario.AssertInsidePracticeBounds(player, configuration);
        Assert.True(player.VelocityMetersPerSecond.Y <= 1e-4f,
            $"Outward Y velocity survived at the sideline boundary: {player.VelocityMetersPerSecond.Y}.");
        Assert.True(player.VelocityMetersPerSecond.X > 0.5f,
            "Tangential +X travel should be preserved at the sideline boundary.");
        Assert.True(player.PositionMeters.X > 1f);
    }

    [Fact]
    public void Initialization_AcceptsTheExactPracticeBoundary()
    {
        SimulationConfiguration configuration = LocomotionScenario.Configuration(5f);
        float boundX = new FieldLayout(configuration.Field)
            .PracticeHalfExtents(configuration.PracticeRunoffMeters).X;

        using MatchRunner runner = LocomotionScenario.Runner(
            configuration: configuration,
            position: new Vector3(boundX, 0, 0));

        Assert.Equal(boundX, Assert.Single(runner.Snapshot.Players).PositionMeters.X);
    }

    [Fact]
    public void Initialization_RejectsOutsideBoundsNonGroundAndOverspeed()
    {
        SimulationConfiguration noRunoff = LocomotionScenario.Configuration(0f);
        float outside = (float)(noRunoff.Field.EndLineXMeters + 25);

        Assert.ThrowsAny<ArgumentException>(() => LocomotionScenario.Runner(
            configuration: noRunoff, position: new Vector3(outside, 0, 0)));
        Assert.ThrowsAny<ArgumentException>(() => LocomotionScenario.Runner(
            position: new Vector3(0, 0, 0.25f)));
        Assert.ThrowsAny<ArgumentException>(() => LocomotionScenario.Runner(
            velocity: new Vector3(
                LocomotionProfiles.WideReceiver.MaxSprintSpeedMetersPerSecond + 2f, 0, 0)));
    }

    private static int TicksToSpeed(MatchRunner runner, float target)
    {
        for (int tick = 1; tick <= 600; tick++)
        {
            PlayerSnapshot player = LocomotionScenario.Commit(runner, 1f, 0f);
            if (LocomotionScenario.Speed(player) >= target)
            {
                return tick;
            }
        }

        return int.MaxValue;
    }

    private static int TicksToHeading(MatchRunner runner, double target)
    {
        for (int tick = 1; tick <= 400; tick++)
        {
            PlayerSnapshot player = LocomotionScenario.Commit(runner, 0f, 1f);
            if (LocomotionScenario.HeadingError(player.HeadingRadians, target) <= 0.05)
            {
                return tick;
            }
        }

        return int.MaxValue;
    }
}

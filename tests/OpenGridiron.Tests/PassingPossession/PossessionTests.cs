// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingPossession;

/// <summary>M2-03 authoritative ball placement, snap transfer and held-ball behavior.</summary>
public sealed class PossessionTests
{
    private const float HeightMeters = 1.85f;
    private const float TickSeconds = 1f / 60;
    private const float CenterX = -8;
    private const float UnderCenterQuarterbackX = -8.75f;
    private const float ShotgunQuarterbackX = -12.6f;

    [Fact]
    public void Ready_PlacesFootballOneAtTheCentersGroundSpotWithoutAnOwner()
    {
        PlayerSnapshot center = Center();
        BallSnapshot ball = Possession.Ready(center, FootballProperties.Reference);

        Assert.Equal(new FootballId(1), ball.Id);
        Assert.Equal(BallPhase.Ready, ball.Phase);
        Assert.Null(ball.Owner);
        Assert.Equal(
            new Vector3(CenterX, 0, FootballProperties.Reference.RadiusMeters),
            ball.PositionMeters);
        Assert.True(ball.PositionMeters.Z < 0.2f, "A ready snap spot belongs near the ground.");
        Assert.Equal(Vector3.Zero, ball.VelocityMetersPerSecond);
        Assert.Equal(Quaternion.Identity, ball.Orientation);
        Assert.Equal(Vector3.Zero, ball.AngularVelocityRadiansPerSecond);
    }

    [Fact]
    public void Hand_FollowsAuthoritativePositionHeadingAndHeight()
    {
        PlayerSnapshot facingPositiveX = Player(1, UnderCenterQuarterbackX, 0);
        Vector3 hand = Possession.Hand(facingPositiveX, HeightMeters);
        Assert.Equal(UnderCenterQuarterbackX + 0.20f, hand.X, 4);
        Assert.Equal(-0.16f, hand.Y, 4);
        Assert.Equal(1.073f, hand.Z, 3);

        PlayerSnapshot facingPositiveY = Player(1, 3, 4, Math.PI / 2, new Vector3(1, 0, 0));
        Vector3 turnedHand = Possession.Hand(facingPositiveY, 2);
        Assert.Equal(3.16f, turnedHand.X, 4);
        Assert.Equal(4.20f, turnedHand.Y, 4);
        Assert.Equal(1.16f, turnedHand.Z, 4);
    }

    [Theory]
    [InlineData(BallPhase.Possessed)]
    [InlineData(BallPhase.Preparing)]
    public void Attach_HoldsTheBallAtTheOwnersHand(BallPhase phase)
    {
        PlayerSnapshot quarterback = Player(
            1, UnderCenterQuarterbackX, 0, headingRadians: 0.35,
            velocity: new Vector3(0.5f, 0.1f, 0));
        BallSnapshot ready = Possession.Ready(Center(), FootballProperties.Reference);

        BallSnapshot held = Possession.Attach(ready, quarterback, HeightMeters, phase);

        Assert.Equal(phase, held.Phase);
        Assert.Equal(quarterback.PlayerId, held.Owner);
        Assert.Equal(Possession.Hand(quarterback, HeightMeters), held.PositionMeters);
        Assert.Equal(quarterback.VelocityMetersPerSecond, held.VelocityMetersPerSecond);
        Assert.Equal(1f, held.Orientation.Length(), 5);
        Assert.Equal(Vector3.Zero, held.AngularVelocityRadiansPerSecond);
    }

    [Fact]
    public void SnapTicks_AreOrderedBoundedAndScaleWithTheFixedRate()
    {
        int underCenter = Possession.SnapTicks(SnapStyle.UnderCenter, 60);
        int shotgun = Possession.SnapTicks(SnapStyle.Shotgun, 60);

        Assert.Equal(18, underCenter);
        Assert.Equal(39, shotgun);
        Assert.True(underCenter < shotgun);
        Assert.Equal(underCenter * 2, Possession.SnapTicks(SnapStyle.UnderCenter, 120));
        Assert.Equal(shotgun * 2, Possession.SnapTicks(SnapStyle.Shotgun, 120));
        Assert.Equal(1, Possession.SnapTicks(SnapStyle.UnderCenter, 1));
    }

    [Fact]
    public void UnderCenterSnap_StartsNearGroundAndReachesTheStationaryQuarterback()
    {
        PlayerSnapshot quarterback = Player(1, UnderCenterQuarterbackX, 0);
        BallSnapshot ready = Possession.Ready(Center(), FootballProperties.Reference);
        int ticks = Possession.SnapTicks(SnapStyle.UnderCenter, 60);
        BallSnapshot ball = Possession.BeginSnap(ready, quarterback, HeightMeters, ticks * TickSeconds);

        Assert.Equal(BallPhase.Snapping, ball.Phase);
        Assert.Null(ball.Owner);
        Assert.Equal(ready.PositionMeters, ball.PositionMeters);
        Assert.True(ball.VelocityMetersPerSecond.X < 0, "Under-center ball travel is backward toward the quarterback.");
        Assert.True(ball.VelocityMetersPerSecond.Z > 0, "The snap rises from the ground to the hand.");
        Assert.InRange(ball.VelocityMetersPerSecond.Length(), 0.1f, Possession.MaximumSnapSpeedMetersPerSecond);
        Assert.Equal(1f, ball.Orientation.Length(), 5);

        for (int tick = 1; tick <= ticks; tick++)
        {
            ball = Possession.StepSnap(ball, quarterback, HeightMeters, tick == ticks, TickSeconds);
            if (tick == 1)
            {
                Assert.True(ball.PositionMeters.X < ready.PositionMeters.X);
                Assert.True(ball.PositionMeters.Z > ready.PositionMeters.Z);
            }

            if (tick < ticks)
            {
                Assert.Equal(BallPhase.Snapping, ball.Phase);
                Assert.Null(ball.Owner);
            }
        }

        Assert.Equal(BallPhase.Possessed, ball.Phase);
        Assert.Equal(quarterback.PlayerId, ball.Owner);
        Assert.Equal(Possession.Hand(quarterback, HeightMeters), ball.PositionMeters);
    }

    [Fact]
    public void ShotgunSnap_CrossesTheFormationDepthAndReachesTheStationaryQuarterback()
    {
        PlayerSnapshot quarterback = Player(1, ShotgunQuarterbackX, 0);
        BallSnapshot ready = Possession.Ready(Center(), FootballProperties.Reference);
        int ticks = Possession.SnapTicks(SnapStyle.Shotgun, 60);
        BallSnapshot ball = Possession.BeginSnap(ready, quarterback, HeightMeters, ticks * TickSeconds);

        Assert.Equal(BallPhase.Snapping, ball.Phase);
        Assert.True(ball.VelocityMetersPerSecond.X < 0);
        Assert.InRange(ball.VelocityMetersPerSecond.Length(), 4f, Possession.MaximumSnapSpeedMetersPerSecond);

        ball = AdvanceSnap(ball, quarterback, ticks);

        Assert.Equal(BallPhase.Possessed, ball.Phase);
        Assert.Equal(quarterback.PlayerId, ball.Owner);
        Assert.Equal(Possession.Hand(quarterback, HeightMeters), ball.PositionMeters);
    }

    [Fact]
    public void Reception_AllowsSmallQuarterbackMovementWithinTolerance()
    {
        PlayerSnapshot quarterback = Player(1, UnderCenterQuarterbackX, 0);
        BallSnapshot ready = Possession.Ready(Center(), FootballProperties.Reference);
        int ticks = Possession.SnapTicks(SnapStyle.UnderCenter, 60);
        BallSnapshot snapping = Possession.BeginSnap(
            ready, quarterback, HeightMeters, ticks * TickSeconds);
        PlayerSnapshot moved = Player(1, UnderCenterQuarterbackX + 0.3f, 0);

        BallSnapshot ball = AdvanceSnap(snapping, moved, ticks);

        Assert.Equal(BallPhase.Possessed, ball.Phase);
        Assert.Equal(moved.PlayerId, ball.Owner);
        Assert.Equal(Possession.Hand(moved, HeightMeters), ball.PositionMeters);
    }

    [Fact]
    public void Reception_IsLaunchLockedAndMissesWhenTheQuarterbackMovesBeyondTolerance()
    {
        PlayerSnapshot quarterback = Player(1, UnderCenterQuarterbackX, 0);
        BallSnapshot ready = Possession.Ready(Center(), FootballProperties.Reference);
        int ticks = Possession.SnapTicks(SnapStyle.UnderCenter, 60);
        BallSnapshot snapping = Possession.BeginSnap(
            ready, quarterback, HeightMeters, ticks * TickSeconds);
        Vector3 launchTarget = Possession.Hand(quarterback, HeightMeters);
        PlayerSnapshot moved = Player(1, UnderCenterQuarterbackX + 1.2f, 0);

        BallSnapshot ball = AdvanceSnap(snapping, moved, ticks);

        Assert.Equal(BallPhase.Loose, ball.Phase);
        Assert.Null(ball.Owner);
        Assert.Equal(snapping.VelocityMetersPerSecond, ball.VelocityMetersPerSecond);
        Assert.True(
            Vector3.Distance(ball.PositionMeters, launchTarget) < 0.001f,
            "The snap must keep the launch-time target instead of following the moving quarterback.");
        Assert.True(
            Vector3.Distance(ball.PositionMeters, Possession.Hand(moved, HeightMeters)) >
            Possession.SnapCatchToleranceMeters);
        Assert.True(IsFinite(ball.PositionMeters));
        Assert.True(IsFinite(ball.VelocityMetersPerSecond));
    }

    [Fact]
    public void Release_CommitsAThrowFromThePostMoveHand()
    {
        PlayerSnapshot quarterback = Player(
            1, UnderCenterQuarterbackX, 0, headingRadians: 0.35,
            velocity: new Vector3(0.5f, 0.1f, 0));
        BallSnapshot held = Possession.Attach(
            Possession.Ready(Center(), FootballProperties.Reference),
            quarterback, HeightMeters, BallPhase.Preparing);
        var velocity = new Vector3(18, -1, 3);
        var spin = new Vector3(0, 0, 49);

        BallSnapshot released = Possession.Release(held, quarterback, HeightMeters, velocity, spin);

        Assert.Equal(BallPhase.InFlight, released.Phase);
        Assert.Null(released.Owner);
        Assert.Equal(Possession.Hand(quarterback, HeightMeters), released.PositionMeters);
        Assert.Equal(velocity, released.VelocityMetersPerSecond);
        Assert.Equal(spin, released.AngularVelocityRadiansPerSecond);
        Assert.Equal(1f, released.Orientation.Length(), 5);
        Vector3 longAxis = Vector3.Transform(Vector3.UnitX, released.Orientation);
        Assert.True(Vector3.Dot(Vector3.Normalize(velocity), longAxis) > 0.999f);
    }

    [Fact]
    public void ReadyAndHand_RejectInvalidArguments()
    {
        PlayerSnapshot center = Center();

        Assert.Throws<ArgumentNullException>(() => Possession.Ready(null!, FootballProperties.Reference));
        Assert.Throws<ArgumentNullException>(() => Possession.Ready(center, null!));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Possession.Ready(center, new FootballProperties(MassKilograms: 0.1f)));
        Assert.Throws<ArgumentNullException>(() => Possession.Hand(null!, HeightMeters));
        Assert.Throws<ArgumentOutOfRangeException>(() => Possession.Hand(center, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => Possession.Hand(center, 0.99f));
        Assert.Throws<ArgumentOutOfRangeException>(() => Possession.Hand(center, 2.51f));
    }

    [Fact]
    public void Snap_RejectsInvalidStyleRateDurationAndPhase()
    {
        PlayerSnapshot quarterback = Player(1, UnderCenterQuarterbackX, 0);
        BallSnapshot ready = Possession.Ready(Center(), FootballProperties.Reference);

        Assert.Throws<ArgumentOutOfRangeException>(() => Possession.SnapTicks((SnapStyle)99, 60));
        Assert.Throws<ArgumentOutOfRangeException>(() => Possession.SnapTicks(SnapStyle.Shotgun, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Possession.SnapTicks(SnapStyle.Shotgun, 1001));
        Assert.Throws<ArgumentNullException>(
            () => Possession.BeginSnap(ready, null!, HeightMeters, 0.3f));
        Assert.Throws<ArgumentException>(
            () => Possession.BeginSnap(ready with { Phase = BallPhase.Possessed }, quarterback, HeightMeters, 0.3f));
        Assert.Throws<ArgumentException>(
            () => Possession.BeginSnap(ready with { Owner = quarterback.PlayerId }, quarterback, HeightMeters, 0.3f));
        Assert.Throws<ArgumentOutOfRangeException>(() => Possession.BeginSnap(ready, quarterback, HeightMeters, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => Possession.BeginSnap(ready, quarterback, HeightMeters, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => Possession.BeginSnap(ready, quarterback, HeightMeters, 3));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Possession.BeginSnap(
                ready with { PositionMeters = new Vector3(30, 0, 0) },
                quarterback, HeightMeters, 0.05f));

        BallSnapshot snapping = Possession.BeginSnap(ready, quarterback, HeightMeters, 0.3f);
        Assert.Throws<ArgumentNullException>(
            () => Possession.StepSnap(snapping, null!, HeightMeters, false, TickSeconds));
        Assert.Throws<ArgumentException>(
            () => Possession.StepSnap(ready, quarterback, HeightMeters, false, TickSeconds));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Possession.StepSnap(snapping, quarterback, HeightMeters, false, 0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Possession.StepSnap(snapping, quarterback, HeightMeters, false, float.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Possession.StepSnap(snapping, quarterback, HeightMeters, false, 1));
    }

    [Fact]
    public void AttachAndRelease_RejectInvalidArguments()
    {
        PlayerSnapshot center = Center();
        PlayerSnapshot quarterback = Player(1, UnderCenterQuarterbackX, 0);
        PlayerSnapshot other = Player(3, UnderCenterQuarterbackX, 2);
        BallSnapshot ready = Possession.Ready(center, FootballProperties.Reference);
        BallSnapshot held = Possession.Attach(ready, quarterback, HeightMeters, BallPhase.Possessed);

        Assert.Throws<ArgumentNullException>(
            () => Possession.Attach(ready, null!, HeightMeters, BallPhase.Possessed));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Possession.Attach(ready, quarterback, HeightMeters, BallPhase.Snapping));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Possession.Attach(ready, quarterback, 0.5f, BallPhase.Possessed));
        Assert.Throws<ArgumentException>(
            () => Possession.Release(ready, quarterback, HeightMeters, new Vector3(10, 0, 4), Vector3.Zero));
        Assert.Throws<ArgumentException>(
            () => Possession.Release(held, other, HeightMeters, new Vector3(10, 0, 4), Vector3.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Possession.Release(held, quarterback, HeightMeters, new Vector3(float.NaN, 0, 0), Vector3.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Possession.Release(held, quarterback, HeightMeters, Vector3.Zero, Vector3.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Possession.Release(held, quarterback, HeightMeters, new Vector3(46, 0, 0), Vector3.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Possession.Release(
                held, quarterback, HeightMeters, new Vector3(10, 0, 0), new Vector3(float.NaN, 0, 0)));
    }

    private static BallSnapshot AdvanceSnap(BallSnapshot snapping, PlayerSnapshot quarterback, int ticks)
    {
        BallSnapshot ball = snapping;
        for (int tick = 1; tick <= ticks; tick++)
        {
            ball = Possession.StepSnap(ball, quarterback, HeightMeters, tick == ticks, TickSeconds);
        }

        return ball;
    }

    private static PlayerSnapshot Center() => Player(2, CenterX, 0);

    private static PlayerSnapshot Player(
        int id, float x, float y, double headingRadians = 0, Vector3? velocity = null) =>
        new(
            new EntityId(id),
            new PlayerId(id),
            new TeamId(1),
            new Vector3(x, y, 0),
            velocity ?? Vector3.Zero,
            headingRadians);

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

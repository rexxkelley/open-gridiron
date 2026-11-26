// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using Xunit;

namespace OpenGridiron.Tests.ContactTackling;

/// <summary>Pure opportunity reads: geometry, angle, orientation, balance, timing and expressed intent.</summary>
public sealed class TackleEligibilityTests
{
    [Fact]
    public void FrontalContactWithinReach_WithTackleIntent_IsEligible()
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(0f, 4f);
        TackleEligibility eligibility = Tackling.Check(
            in tackler, in carrier, ContactIntent.Tackle(), manifoldThisTick: true, TackleFixture.Dt);

        Assert.True(eligibility.Eligible);
        Assert.Equal(TackleReason.None, eligibility.Reason);
        Assert.InRange(eligibility.ClosingSpeedMetersPerSecond, 3.99f, 4.01f);
        Assert.InRange(eligibility.ApproachAngleRadians, 0f, 0.001f);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(45f)]
    [InlineData(90f)]
    [InlineData(135f)]
    public void ApproachAngle_IsMeasuredFromTheCarrierFacing(float degrees)
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(degrees, 2f);
        TackleEligibility eligibility = Tackling.Check(
            in tackler, in carrier, ContactIntent.Tackle(), manifoldThisTick: true, TackleFixture.Dt);

        Assert.True(eligibility.Eligible);
        Assert.InRange(
            eligibility.ApproachAngleRadians,
            degrees * MathF.PI / 180f - 0.001f,
            degrees * MathF.PI / 180f + 0.001f);
    }

    [Fact]
    public void JustOutsideReach_WithoutClosure_IsRejectedAsOutsideReach()
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(0f, 0f, distance: 1.9f);
        TackleEligibility eligibility = Tackling.Check(
            in tackler, in carrier, ContactIntent.Tackle(), manifoldThisTick: false, TackleFixture.Dt);

        Assert.False(eligibility.Eligible);
        Assert.Equal(TackleReason.OutsideReach, eligibility.Reason);
    }

    [Fact]
    public void SeparatingCarrierBeyondReach_IsRejectedAsOutrun()
    {
        var bearing = new Vector2(MathF.Cos(150f * MathF.PI / 180f), MathF.Sin(150f * MathF.PI / 180f));
        ContactBody carrier = TackleFixture.Body(
            TackleFixture.CarrierSlot, Vector3.Zero, new Vector3(9.5f, 0f, 0f), 0d,
            ContactProfiles.RunningBack, mass: 96f, traction: 1.08f, height: 1.78f);
        ContactBody tackler = TackleFixture.Body(
            TackleFixture.TacklerSlot,
            new Vector3(bearing.X * 2.2f, bearing.Y * 2.2f, 0f),
            new Vector3(8f, 0f, 0f),
            Math.Atan2(-bearing.Y, -bearing.X),
            ContactProfiles.Linebacker,
            mass: 111f,
            traction: 1.04f,
            height: 1.88f);

        TackleEligibility eligibility = Tackling.Check(
            in tackler, in carrier, ContactIntent.Tackle(), manifoldThisTick: false, TackleFixture.Dt);

        Assert.False(eligibility.Eligible);
        Assert.Equal(TackleReason.Outrun, eligibility.Reason);
    }

    [Fact]
    public void ChasingDirectlyFromBehind_IsRejectedAsPoorAngle()
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(180f, 1f);
        TackleEligibility eligibility = Tackling.Check(
            in tackler, in carrier, ContactIntent.Tackle(), manifoldThisTick: true, TackleFixture.Dt);

        Assert.False(eligibility.Eligible);
        Assert.Equal(TackleReason.PoorAngle, eligibility.Reason);
        Assert.InRange(eligibility.ApproachAngleRadians, MathF.PI - 0.001f, MathF.PI);
    }

    [Fact]
    public void TacklerFacingAway_IsNotEligible()
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(0f, 2f);
        ContactBody facingAway = tackler with { HeadingRadians = 0d };
        TackleEligibility eligibility = Tackling.Check(
            in facingAway, in carrier, ContactIntent.Tackle(), manifoldThisTick: true, TackleFixture.Dt);

        Assert.False(eligibility.Eligible);
        Assert.Equal(TackleReason.PoorAngle, eligibility.Reason);
    }

    [Theory]
    [InlineData(ContactStatus.Stumbled, 0.85f)]
    [InlineData(ContactStatus.Open, 0.20f)]
    public void StumbledOrLowBalanceTackler_IsNotEligible(ContactStatus status, float balance)
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(0f, 3f);
        ContactBody defender = tackler with { Status = status, Balance = balance };
        TackleEligibility eligibility = Tackling.Check(
            in defender, in carrier, ContactIntent.Tackle(), manifoldThisTick: true, TackleFixture.Dt);

        Assert.False(eligibility.Eligible);
        Assert.Equal(TackleReason.DefenderImbalance, eligibility.Reason);
    }

    [Fact]
    public void PassiveCollision_WithoutTackleIntent_IsNotAnAutomaticTackle()
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(0f, 3f);
        TackleEligibility none = Tackling.Check(
            in tackler, in carrier, default, manifoldThisTick: true, TackleFixture.Dt);
        TackleEligibility block = Tackling.Check(
            in tackler, in carrier, ContactIntent.Block(new PlayerId(9)), manifoldThisTick: true,
            TackleFixture.Dt);

        Assert.False(none.Eligible);
        Assert.Equal(TackleReason.None, none.Reason);
        Assert.False(block.Eligible);
        Assert.Equal(TackleReason.None, block.Reason);
    }

    [Fact]
    public void DownedCarrier_IsRejected()
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(
            0f, 2f, carrierStatus: ContactStatus.Downed);
        TackleEligibility eligibility = Tackling.Check(
            in tackler, in carrier, ContactIntent.Tackle(), manifoldThisTick: true, TackleFixture.Dt);

        Assert.False(eligibility.Eligible);
        Assert.Equal(TackleReason.CarrierDowned, eligibility.Reason);
    }

    [Fact]
    public void CarrierBelowDownThresholdWithoutAWrap_StaysLiveAndCanRecover()
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(0f, 1f);
        ContactBody stumbled = carrier with { Status = ContactStatus.Stumbled, Balance = 0.20f };
        TackleEligibility whileStumbled = Tackling.Check(
            in tackler, in stumbled, ContactIntent.Tackle(), manifoldThisTick: true, TackleFixture.Dt);
        ContactBody recovered = stumbled with { Status = ContactStatus.Open, Balance = 0.90f };
        TackleEligibility afterRecovery = Tackling.Check(
            in tackler, in recovered, ContactIntent.Tackle(), manifoldThisTick: true, TackleFixture.Dt);

        Assert.True(whileStumbled.Eligible);
        Assert.True(afterRecovery.Eligible);
        Assert.Equal(ContactStatus.Stumbled, stumbled.Status);
        Assert.NotEqual(ContactStatus.Downed, stumbled.Status);
    }
}

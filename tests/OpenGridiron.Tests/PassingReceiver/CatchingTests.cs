// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingReceiver;

/// <summary>Relative ball/receiver sweep, bounded catch envelope and seeded catch execution.</summary>
public sealed class CatchingTests
{
    private static readonly CatchAttributes Skill = CatchAttributes.Reference;

    [Fact]
    public void Check_StationaryReceiverCatchesABallAcrossTheChest()
    {
        var receiver = PassingReceiverScenario.PlayerAt(Vector3.Zero);
        CatchOpportunity opportunity = Catching.Check(
            new Vector3(-0.1f, 0f, 1.25f),
            new Vector3(0.3f, 0f, 1.25f),
            new Vector3(20f, 0f, 0f),
            receiver,
            receiver,
            PassingReceiverScenario.Physical,
            Skill);

        Assert.True(opportunity.Eligible);
        Assert.Equal(CatchReason.None, opportunity.Reason);
        Assert.Equal(CatchKind.Standing, opportunity.Kind);
        Assert.InRange(opportunity.Fraction, 0.2f, 0.3f);
        Assert.InRange(opportunity.Quality, 0.8f, 1f);
        // Distance is measured from the committed ground pose, so a chest-height ball is 1.25 m away.
        Assert.InRange(opportunity.Distance, 1.24f, 1.26f);
        PassingReceiverScenario.AssertFiniteOpportunity(opportunity);
    }

    [Fact]
    public void Check_RisingDiagonalPassUsesTheReachEnvelopeAboveTheFeet()
    {
        var receiver = PassingReceiverScenario.PlayerAt(Vector3.Zero);
        CatchOpportunity opportunity = Catching.Check(
            new Vector3(-1.6f, 0, 0.25f), new Vector3(0.12f, 0, 1.9f),
            new Vector3(11, 0, 11), receiver, receiver, PassingReceiverScenario.Physical, Skill);

        Assert.True(opportunity.Eligible);
        Assert.InRange(opportunity.Fraction, 0.92f, 0.94f);
    }

    [Fact]
    public void Check_RelativeSweepUsesTheMovingReceiverNotTheTickStartPose()
    {
        var previous = PassingReceiverScenario.PlayerAt(Vector3.Zero);
        var current = PassingReceiverScenario.PlayerAt(
            new Vector3(0.12f, 0f, 0f), 0, new Vector3(7.2f, 0f, 0f));

        CatchOpportunity moving = Catching.Check(
            new Vector3(1.05f, 0f, 1.2f),
            new Vector3(0.95f, 0f, 1.2f),
            new Vector3(-6f, 0f, 0f),
            previous,
            current,
            PassingReceiverScenario.Physical,
            Skill);
        Assert.True(moving.Eligible,
            $"The receiver moves into the swept envelope; got {moving.Reason} at {moving.Distance} m.");
        Assert.InRange(moving.Fraction, 0.9f, 1f);

        CatchOpportunity stationary = Catching.Check(
            new Vector3(1.05f, 0f, 1.2f),
            new Vector3(0.95f, 0f, 1.2f),
            new Vector3(-6f, 0f, 0f),
            previous,
            previous,
            PassingReceiverScenario.Physical,
            Skill);
        Assert.False(stationary.Eligible);
        Assert.Equal(CatchReason.OutsideReach, stationary.Reason);
    }

    [Fact]
    public void Check_ReportsHeightReachAlignmentAndSpeedFailures()
    {
        var standing = PassingReceiverScenario.PlayerAt(Vector3.Zero);
        var facingAway = PassingReceiverScenario.PlayerAt(Vector3.Zero, Math.PI * 0.999);

        AssertIneligible(Catching.Check(
            new Vector3(0.2f, 0f, 3.3f), new Vector3(0.25f, 0f, 3.3f), new Vector3(5f, 0f, 0f),
            standing, standing, PassingReceiverScenario.Physical, Skill), CatchReason.AboveReach);
        AssertIneligible(Catching.Check(
            new Vector3(0.2f, 0f, 0.05f), new Vector3(0.25f, 0f, 0.05f), new Vector3(5f, 0f, 0f),
            standing, standing, PassingReceiverScenario.Physical, Skill), CatchReason.BelowReach);
        AssertIneligible(Catching.Check(
            new Vector3(2f, 0f, 1.2f), new Vector3(2.1f, 0f, 1.2f), new Vector3(5f, 0f, 0f),
            standing, standing, PassingReceiverScenario.Physical, Skill), CatchReason.OutsideReach);
        AssertIneligible(Catching.Check(
            new Vector3(0.5f, 0f, 1.2f), new Vector3(0.55f, 0f, 1.2f), new Vector3(5f, 0f, 0f),
            facingAway, facingAway, PassingReceiverScenario.Physical, Skill), CatchReason.PoorAlignment);
        AssertIneligible(Catching.Check(
            new Vector3(0.4f, 0f, 1.2f), new Vector3(0.45f, 0f, 1.2f), new Vector3(40f, 0f, 0f),
            standing, standing, PassingReceiverScenario.Physical, Skill), CatchReason.TooFast);
    }

    [Fact]
    public void Check_ClassifiesStandingRunningHighLowAndOverShoulder()
    {
        var previous = PassingReceiverScenario.PlayerAt(Vector3.Zero);
        var running = PassingReceiverScenario.PlayerAt(
            new Vector3(0.083333f, 0f, 0f), 0, new Vector3(5f, 0f, 0f));

        CatchOpportunity standingChest = Catching.Check(
            new Vector3(0.1f, 0f, 1.2f), new Vector3(0.15f, 0f, 1.2f), new Vector3(5f, 0f, 0f),
            previous, previous, PassingReceiverScenario.Physical, Skill);
        Assert.Equal(CatchKind.Standing, standingChest.Kind);

        CatchOpportunity runningChest = Catching.Check(
            new Vector3(0.4f, 0f, 1.2f), new Vector3(0.45f, 0f, 1.2f), new Vector3(5f, 0f, 0f),
            previous, running, PassingReceiverScenario.Physical, Skill);
        Assert.Equal(CatchKind.Running, runningChest.Kind);

        CatchOpportunity high = Catching.Check(
            new Vector3(0.2f, 0f, 2f), new Vector3(0.25f, 0f, 2f), new Vector3(5f, 0f, 0f),
            previous, previous, PassingReceiverScenario.Physical, Skill);
        Assert.Equal(CatchKind.High, high.Kind);

        CatchOpportunity low = Catching.Check(
            new Vector3(0.2f, 0f, 0.3f), new Vector3(0.25f, 0f, 0.3f), new Vector3(5f, 0f, 0f),
            previous, previous, PassingReceiverScenario.Physical, Skill);
        Assert.Equal(CatchKind.Low, low.Kind);

        CatchOpportunity overShoulder = Catching.Check(
            new Vector3(0.4f, 0f, 2f), new Vector3(0.45f, 0f, 2f), new Vector3(5f, 0f, 0f),
            previous, running, PassingReceiverScenario.Physical, Skill);
        Assert.Equal(CatchKind.OverShoulder, overShoulder.Kind);
    }

    [Fact]
    public void Check_AllowsACatchAtTheBodyEvenWhenFacingAway()
    {
        var facingAway = PassingReceiverScenario.PlayerAt(Vector3.Zero, Math.PI * 0.999);
        CatchOpportunity opportunity = Catching.Check(
            new Vector3(0.1f, 0f, 1.2f), new Vector3(0.15f, 0f, 1.2f), new Vector3(5f, 0f, 0f),
            facingAway, facingAway, PassingReceiverScenario.Physical, Skill);

        Assert.True(opportunity.Eligible);
        Assert.Equal(CatchReason.None, opportunity.Reason);
    }

    [Fact]
    public void Check_CloserToTheBodyProducesHigherQuality()
    {
        var receiver = PassingReceiverScenario.PlayerAt(Vector3.Zero);
        CatchOpportunity centered = Catching.Check(
            new Vector3(-0.1f, 0f, 1.2f), new Vector3(0.1f, 0f, 1.2f), new Vector3(2f, 0f, 0f),
            receiver, receiver, PassingReceiverScenario.Physical, Skill);
        CatchOpportunity edge = Catching.Check(
            new Vector3(0.82f, 0f, 1.2f), new Vector3(0.9f, 0f, 1.2f), new Vector3(2f, 0f, 0f),
            receiver, receiver, PassingReceiverScenario.Physical, Skill);

        Assert.True(centered.Eligible);
        Assert.True(edge.Eligible);
        Assert.True(centered.Quality > edge.Quality + 0.2f,
            $"Center quality {centered.Quality} should clearly exceed edge quality {edge.Quality}.");
    }

    [Fact]
    public void Check_NonfiniteBallDataReturnsFiniteNoOpportunity()
    {
        var receiver = PassingReceiverScenario.PlayerAt(Vector3.Zero);
        CatchOpportunity opportunity = Catching.Check(
            new Vector3(float.NaN, 0f, 1f),
            new Vector3(float.PositiveInfinity, 0f, 1f),
            new Vector3(5f, 0f, 0f),
            receiver,
            receiver,
            PassingReceiverScenario.Physical,
            Skill);

        Assert.False(opportunity.Eligible);
        Assert.Equal(CatchReason.NoOpportunity, opportunity.Reason);
        Assert.Equal(CatchKind.None, opportunity.Kind);
        PassingReceiverScenario.AssertFiniteOpportunity(opportunity);

        CatchOpportunity huge = Catching.Check(
            new Vector3(1e30f, 0f, 1f),
            new Vector3(-1e30f, 0f, 1f),
            new Vector3(1e30f, 0f, 0f),
            receiver,
            receiver,
            PassingReceiverScenario.Physical,
            Skill);
        Assert.False(huge.Eligible);
        Assert.Equal(CatchReason.NoOpportunity, huge.Reason);
        PassingReceiverScenario.AssertFiniteOpportunity(huge);
    }

    [Fact]
    public void Resolve_IneligibleOpportunityReturnsFalseWithoutConsumingRandomness()
    {
        var receiver = PassingReceiverScenario.PlayerAt(Vector3.Zero);
        CatchOpportunity missed = Catching.Check(
            new Vector3(2f, 0f, 1.2f), new Vector3(2.1f, 0f, 1.2f), new Vector3(5f, 0f, 0f),
            receiver, receiver, PassingReceiverScenario.Physical, Skill);
        Assert.False(missed.Eligible);

        var random = new SplitMix64(123);
        ulong initialState = random.State;
        bool caught = Catching.Resolve(missed, Skill, ref random);

        Assert.False(caught);
        Assert.Equal(initialState, random.State);
    }

    [Fact]
    public void Resolve_EligibleOpportunityIsSeededAndConsumesExactlyOneDraw()
    {
        CatchOpportunity opportunity = CenterOpportunity();
        Assert.True(opportunity.Eligible);

        var first = new SplitMix64(777);
        var second = new SplitMix64(777);
        bool firstCatch = Catching.Resolve(opportunity, Skill, ref first);
        bool secondCatch = Catching.Resolve(opportunity, Skill, ref second);

        Assert.Equal(firstCatch, secondCatch);
        Assert.Equal(SplitMix64.StateAfter(777, 1), first.State);
        Assert.Equal(first.State, second.State);
    }

    [Fact]
    public void Resolve_ConsumesADrawForCertainSuccessAndCertainFailure()
    {
        CatchOpportunity opportunity = CenterOpportunity();
        var certain = new CatchAttributes(Hands: 1f, ReachMeters: 0.92f, Tracking: 1f);
        var butterfingers = new CatchAttributes(Hands: 0f, ReachMeters: 0.92f, Tracking: 1f);

        var successStream = new SplitMix64(99);
        bool caught = Catching.Resolve(opportunity, certain, ref successStream);
        Assert.True(caught);
        Assert.Equal(SplitMix64.StateAfter(99, 1), successStream.State);

        var failureStream = new SplitMix64(99);
        bool dropped = Catching.Resolve(opportunity, butterfingers, ref failureStream);
        Assert.False(dropped);
        Assert.Equal(SplitMix64.StateAfter(99, 1), failureStream.State);
    }

    [Fact]
    public void Resolve_BetterHandsCatchMoreOfTheSameOpportunities()
    {
        CatchOpportunity opportunity = EdgeOpportunity();
        Assert.True(opportunity.Eligible);
        var goodHands = new CatchAttributes(Hands: 0.95f, ReachMeters: 0.92f, Tracking: 0.84f);
        var poorHands = new CatchAttributes(Hands: 0.15f, ReachMeters: 0.92f, Tracking: 0.84f);
        int goodCatches = 0;
        int poorCatches = 0;
        for (ulong seed = 0; seed < 400; seed++)
        {
            var good = new SplitMix64(seed);
            var poor = new SplitMix64(seed);
            if (Catching.Resolve(opportunity, goodHands, ref good))
            {
                goodCatches++;
            }

            if (Catching.Resolve(opportunity, poorHands, ref poor))
            {
                poorCatches++;
            }
        }

        Assert.True(goodCatches > poorCatches + 100,
            $"Good hands caught {goodCatches} and poor hands caught {poorCatches} of 400.");
    }

    private static CatchOpportunity CenterOpportunity()
    {
        var receiver = PassingReceiverScenario.PlayerAt(Vector3.Zero);
        return Catching.Check(
            new Vector3(-0.1f, 0f, 1.2f), new Vector3(0.1f, 0f, 1.2f), new Vector3(5f, 0f, 0f),
            receiver, receiver, PassingReceiverScenario.Physical, Skill);
    }

    private static CatchOpportunity EdgeOpportunity()
    {
        var receiver = PassingReceiverScenario.PlayerAt(Vector3.Zero);
        return Catching.Check(
            new Vector3(0.82f, 0f, 1.2f), new Vector3(0.9f, 0f, 1.2f), new Vector3(2f, 0f, 0f),
            receiver, receiver, PassingReceiverScenario.Physical, Skill);
    }

    private static void AssertIneligible(CatchOpportunity opportunity, CatchReason expected)
    {
        Assert.False(opportunity.Eligible);
        Assert.Equal(expected, opportunity.Reason);
        Assert.Equal(CatchKind.None, opportunity.Kind);
        PassingReceiverScenario.AssertFiniteOpportunity(opportunity);
    }
}

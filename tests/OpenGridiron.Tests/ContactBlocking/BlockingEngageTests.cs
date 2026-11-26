// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactBlocking;

/// <summary>Initial blocking engagement, leverage from both sides' geometry and deterministic output.</summary>
public sealed class BlockingEngageTests
{
    [Fact]
    public void Engage_AlignedBlockerCreatesBlockerLeverageAndEngagedStatuses()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, new Vector2(4, 0), 0,
            BlockingTestHarness.Attributes(
                strength: 0.90f, blockTechnique: 0.90f, shedTechnique: 0.50f,
                contactStability: 0.90f, balance: 0.85f),
            massKilograms: 145, groundTraction: 0.94f, balance: 1, collisionRadius: 0.44f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(
                strength: 0.88f, blockTechnique: 0.45f, shedTechnique: 0.84f,
                contactStability: 0.82f, balance: 0.76f),
            massKilograms: 145, groundTraction: 1.04f, balance: 1, collisionRadius: 0.43f);
        ContactManifold manifold = BlockingTestHarness.Manifold(
            blocker, defender, closingSpeed: 2.5f, overlapMeters: 0.03f);
        SplitMix64 random = new(17);

        BlockResult result = BlockingTestHarness.Engage(
            blocker, defender, ContactIntent.Block(defender.Player), manifold, ref random);

        Assert.True(result.Engaged);
        Assert.False(result.Shed);
        Assert.Equal(EngagementLeverage.BlockerAdvantage, result.Leverage);
        Assert.Equal(ContactStatus.Engaged, result.BlockerStatus);
        Assert.Equal(ContactStatus.Engaged, result.DefenderStatus);
        Assert.True(result.DefenderDisplacementMeters.X > 0);
        Assert.True(result.BlockerBalanceDelta <= 0);
        Assert.True(result.DefenderBalanceDelta <= 0);
    }

    [Fact]
    public void Engage_ReverseManifoldOrientationProducesTheSameEngagement()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, new Vector2(1, 0), 0,
            BlockingTestHarness.Attributes(blockTechnique: 0.80f, contactStability: 0.80f),
            collisionRadius: 0.44f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(shedTechnique: 0.70f, contactStability: 0.75f),
            collisionRadius: 0.43f);
        ContactManifold forward = BlockingTestHarness.Manifold(
            blocker, defender, closingSpeed: 1.5f);
        ContactManifold reversed = BlockingTestHarness.Manifold(
            defender, blocker, normal: -forward.Normal, closingSpeed: 1.5f);
        SplitMix64 firstRandom = new(3);
        SplitMix64 secondRandom = new(3);

        BlockResult first = BlockingTestHarness.Engage(
            blocker, defender, ContactIntent.Block(defender.Player), forward, ref firstRandom);
        BlockResult second = BlockingTestHarness.Engage(
            blocker, defender, ContactIntent.Block(defender.Player), reversed, ref secondRandom);

        Assert.Equal(first, second);
    }

    [Fact]
    public void Engage_DefenderChargingIntoAPoorlyBalancedBlockerWinsLeverage()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 0.50f, blockTechnique: 0.20f, shedTechnique: 0.40f,
                contactStability: 0.50f, balance: 0.70f),
            massKilograms: 90, balance: 0.50f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), new Vector2(-6, 0), Math.PI,
            BlockingTestHarness.Attributes(
                strength: 0.95f, blockTechnique: 0.50f, shedTechnique: 0.90f,
                contactStability: 0.90f, balance: 0.80f),
            massKilograms: 130, balance: 1);
        ContactManifold manifold = BlockingTestHarness.Manifold(
            blocker, defender, closingSpeed: 6, overlapMeters: 0.05f);
        SplitMix64 random = new(4);

        BlockResult result = BlockingTestHarness.Engage(
            blocker, defender, ContactIntent.Block(defender.Player), manifold, ref random);

        Assert.True(result.Engaged);
        Assert.Equal(EngagementLeverage.DefenderAdvantage, result.Leverage);
        Assert.True(result.BlockerDisplacementMeters.X < 0);
    }

    [Fact]
    public void Engage_PoorlyAlignedBlockerEngagesAtADisadvantage()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, Math.PI, BlockingTestHarness.Attributes());
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI, BlockingTestHarness.Attributes());
        SplitMix64 random = new(5);

        BlockResult result = BlockingTestHarness.Engage(
            blocker, defender, ContactIntent.Block(defender.Player),
            BlockingTestHarness.Manifold(blocker, defender), ref random);

        Assert.True(result.Engaged);
        Assert.Equal(EngagementLeverage.DefenderAdvantage, result.Leverage);
    }

    [Fact]
    public void Engage_UnbalancedBlockerEngagesAtADisadvantage()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0, BlockingTestHarness.Attributes(),
            balance: 0.10f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI, BlockingTestHarness.Attributes(),
            balance: 0.95f);
        SplitMix64 random = new(6);

        BlockResult result = BlockingTestHarness.Engage(
            blocker, defender, ContactIntent.Block(defender.Player),
            BlockingTestHarness.Manifold(blocker, defender), ref random);

        Assert.True(result.Engaged);
        Assert.Equal(EngagementLeverage.DefenderAdvantage, result.Leverage);
    }

    [Fact]
    public void Engage_SmallerTechnicianWithPositionHoldsLeverageAgainstAStrongerDefender()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 0.55f, blockTechnique: 0.95f, shedTechnique: 0.50f,
                contactStability: 0.90f, balance: 0.90f),
            massKilograms: 85, groundTraction: 1.05f, balance: 0.95f, collisionRadius: 0.34f);
        // The stronger defender is facing away from the contact and arrives with poor balance.
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 1.00f, blockTechnique: 0.40f, shedTechnique: 0.30f,
                contactStability: 0.50f, balance: 0.50f),
            massKilograms: 150, groundTraction: 1.10f, balance: 0.55f, collisionRadius: 0.43f);
        SplitMix64 random = new(7);

        BlockResult result = BlockingTestHarness.Engage(
            blocker, defender, ContactIntent.Block(defender.Player),
            BlockingTestHarness.Manifold(blocker, defender), ref random);

        Assert.True(result.Engaged);
        Assert.Equal(EngagementLeverage.BlockerAdvantage, result.Leverage);
    }

    [Fact]
    public void Engage_TechniqueNotStrengthDecidesATechnicallySuperiorAlignedBlocker()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 0.55f, blockTechnique: 0.99f, contactStability: 0.95f, balance: 0.95f),
            massKilograms: 88, balance: 0.95f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(
                strength: 0.95f, shedTechnique: 0.20f, contactStability: 0.65f, balance: 0.70f),
            massKilograms: 140, balance: 0.80f);
        SplitMix64 random = new(8);

        BlockResult result = BlockingTestHarness.Engage(
            blocker, defender, ContactIntent.Block(defender.Player),
            BlockingTestHarness.Manifold(blocker, defender), ref random);

        Assert.True(result.Engaged);
        Assert.Equal(EngagementLeverage.BlockerAdvantage, result.Leverage);
    }

    [Fact]
    public void Engage_DriveMovesThePairForwardWhileAnchorHoldsItSet()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 0.90f, blockTechnique: 0.90f, contactStability: 0.90f),
            massKilograms: 135, groundTraction: 1.10f, balance: 0.95f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(
                strength: 0.70f, shedTechnique: 0.60f, contactStability: 0.70f, balance: 0.70f),
            massKilograms: 110, groundTraction: 1, balance: 0.80f);
        ContactManifold manifold = BlockingTestHarness.Manifold(blocker, defender);
        SplitMix64 random = new(9);

        BlockResult drive = BlockingTestHarness.Engage(
            blocker, defender, ContactIntent.Block(defender.Player, 1), manifold, ref random);
        BlockResult anchor = BlockingTestHarness.Engage(
            blocker, defender, ContactIntent.Block(defender.Player, -1), manifold, ref random);

        Assert.True(drive.Engaged);
        Assert.True(anchor.Engaged);
        Assert.True(drive.BlockerDisplacementMeters.X > 0);
        Assert.True(drive.DefenderDisplacementMeters.X > 0);
        Assert.Equal(Vector3.Zero, anchor.BlockerDisplacementMeters);
        Assert.Equal(Vector3.Zero, anchor.DefenderDisplacementMeters);
    }

    [Fact]
    public void Engage_IsDeterministicAndConsumesNoDrawsForDifferentStreamSeeds()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, new Vector2(1, 0), 0, BlockingTestHarness.Attributes(
                strength: 0.85f, blockTechnique: 0.80f, contactStability: 0.85f),
            massKilograms: 125, collisionRadius: 0.42f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), new Vector2(-1, 0), Math.PI, BlockingTestHarness.Attributes(
                strength: 0.85f, shedTechnique: 0.80f, contactStability: 0.82f),
            massKilograms: 125, collisionRadius: 0.42f);
        ContactManifold manifold = BlockingTestHarness.Manifold(
            blocker, defender, closingSpeed: 2, overlapMeters: 0.02f);
        ContactIntent intent = ContactIntent.Block(defender.Player, 0.4f);
        SplitMix64 firstRandom = new(11);
        SplitMix64 secondRandom = new(999_999);
        ulong firstInitial = firstRandom.State;
        ulong secondInitial = secondRandom.State;

        BlockResult first = BlockingTestHarness.Engage(blocker, defender, intent, manifold, ref firstRandom);
        BlockResult second = BlockingTestHarness.Engage(blocker, defender, intent, manifold, ref secondRandom);

        Assert.Equal(first, second);
        Assert.Equal(firstInitial, firstRandom.State);
        Assert.Equal(secondInitial, secondRandom.State);
    }
}

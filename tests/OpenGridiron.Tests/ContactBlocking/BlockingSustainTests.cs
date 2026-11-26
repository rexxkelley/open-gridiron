// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactBlocking;

/// <summary>Sustained engagements: maintain, drive, anchor, lateral redirect and geometry loss.</summary>
public sealed class BlockingSustainTests
{
    [Fact]
    public void Sustain_MaintainsAnEngagementAcrossSustainedTicks()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 0.80f, blockTechnique: 0.80f, contactStability: 0.82f),
            massKilograms: 120, collisionRadius: 0.42f, balance: 0.92f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(
                strength: 0.80f, shedTechnique: 0.72f, contactStability: 0.80f),
            massKilograms: 120, collisionRadius: 0.42f, balance: 0.92f);
        ContactManifold manifold = BlockingTestHarness.Manifold(blocker, defender);
        SplitMix64 random = new(21);

        BlockResult opened = BlockingTestHarness.Engage(
            blocker, defender, ContactIntent.Block(defender.Player, 0.3f), manifold, ref random);
        Assert.True(opened.Engaged);
        EngagementState engagement = BlockingTestHarness.Engagement(blocker, defender, opened.Leverage);

        for (int tick = 0; tick < 20; tick++)
        {
            BlockResult result = BlockingTestHarness.Sustain(
                blocker, defender, engagement, ContactIntent.Block(defender.Player, 0.3f),
                default, ref random);

            Assert.True(result.Engaged);
            Assert.False(result.Shed);
            Assert.Equal(ContactStatus.Engaged, result.BlockerStatus);
            Assert.Equal(ContactStatus.Engaged, result.DefenderStatus);

            blocker = blocker with
            {
                PositionMeters = blocker.PositionMeters + result.BlockerDisplacementMeters
            };
            defender = defender with
            {
                PositionMeters = defender.PositionMeters + result.DefenderDisplacementMeters
            };
            engagement = BlockingTestHarness.Engagement(blocker, defender, result.Leverage);
        }

        Assert.True(Vector3.Distance(blocker.PositionMeters, defender.PositionMeters) < 1.35f);
    }

    [Fact]
    public void Sustain_DriveDisplacementIsTractionLimitedAndBounded()
    {
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(
                strength: 0.70f, shedTechnique: 0.60f, contactStability: 0.70f, balance: 0.70f),
            massKilograms: 110, groundTraction: 1, balance: 0.80f);
        ContactBody lowTraction = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 0.90f, blockTechnique: 0.90f, contactStability: 0.90f),
            massKilograms: 130, groundTraction: 0.40f, balance: 0.95f);
        ContactBody highTraction = lowTraction with { GroundTraction = 1.20f };
        EngagementState lowEngagement = BlockingTestHarness.Engagement(lowTraction, defender,
            EngagementLeverage.Neutral);
        EngagementState highEngagement = BlockingTestHarness.Engagement(highTraction, defender,
            EngagementLeverage.Neutral);
        SplitMix64 random = new(22);

        BlockResult low = BlockingTestHarness.Sustain(
            lowTraction, defender, lowEngagement, ContactIntent.Block(defender.Player, 1),
            default, ref random);
        BlockResult high = BlockingTestHarness.Sustain(
            highTraction, defender, highEngagement, ContactIntent.Block(defender.Player, 1),
            default, ref random);

        Assert.True(low.Engaged);
        Assert.True(high.Engaged);
        Assert.True(low.BlockerDisplacementMeters.X > 0);
        Assert.True(high.BlockerDisplacementMeters.X > 0);
        Assert.True(high.BlockerDisplacementMeters.Length() > low.BlockerDisplacementMeters.Length());
        Assert.True(high.DefenderDisplacementMeters.Length() > low.DefenderDisplacementMeters.Length());
    }

    [Fact]
    public void Sustain_DriveCannotExceedThePerTickBoundAtALargeStep()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 0.95f, blockTechnique: 0.95f, contactStability: 0.95f),
            massKilograms: 140, groundTraction: 2, balance: 1);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(
                strength: 0.50f, shedTechnique: 0.40f, contactStability: 0.50f, balance: 0.50f),
            massKilograms: 90, balance: 0.60f);
        EngagementState engagement = BlockingTestHarness.Engagement(blocker, defender);
        SplitMix64 random = new(23);

        BlockResult result = BlockingTestHarness.Sustain(
            blocker, defender, engagement, ContactIntent.Block(defender.Player, 1),
            default, ref random, dt: 0.25f);

        Assert.True(result.Engaged);
        Assert.True(result.BlockerDisplacementMeters.Length() <=
            Blocking.MaximumDisplacementMetersPerTick + 0.00001f);
        Assert.True(result.DefenderDisplacementMeters.Length() <=
            Blocking.MaximumDisplacementMetersPerTick + 0.00001f);
    }

    [Fact]
    public void Sustain_StrongerDefenderAnchorsAgainstADrive()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 0.85f, blockTechnique: 0.85f, contactStability: 0.85f),
            massKilograms: 125, groundTraction: 1.10f, balance: 0.90f);
        ContactBody weakDefender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(
                strength: 0.30f, shedTechnique: 0.30f, contactStability: 0.30f, balance: 0.30f),
            massKilograms: 80, groundTraction: 0.50f, balance: 0.50f);
        ContactBody strongDefender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(
                strength: 1.00f, shedTechnique: 0.90f, contactStability: 1.00f, balance: 1.00f),
            massKilograms: 145, groundTraction: 1.50f, balance: 1);
        EngagementState weakEngagement = BlockingTestHarness.Engagement(blocker, weakDefender);
        EngagementState strongEngagement = BlockingTestHarness.Engagement(blocker, strongDefender);
        SplitMix64 random = new(24);

        BlockResult weak = BlockingTestHarness.Sustain(
            blocker, weakDefender, weakEngagement, ContactIntent.Block(weakDefender.Player, 1),
            default, ref random);
        BlockResult strong = BlockingTestHarness.Sustain(
            blocker, strongDefender, strongEngagement, ContactIntent.Block(strongDefender.Player, 1),
            default, ref random);

        Assert.True(weak.BlockerDisplacementMeters.Length() > strong.BlockerDisplacementMeters.Length());
        Assert.True(strong.BlockerDisplacementMeters.X > 0);
    }

    [Fact]
    public void Sustain_AnchorIntentKeepsThePairSetAgainstForwardDrive()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 0.90f, blockTechnique: 0.90f, contactStability: 0.90f),
            massKilograms: 135, groundTraction: 1.10f, balance: 0.95f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI, BlockingTestHarness.Attributes(),
            massKilograms: 110, balance: 0.85f);
        EngagementState engagement = BlockingTestHarness.Engagement(blocker, defender);
        SplitMix64 random = new(25);

        BlockResult anchor = BlockingTestHarness.Sustain(
            blocker, defender, engagement, ContactIntent.Block(defender.Player, -1),
            default, ref random);
        BlockResult drive = BlockingTestHarness.Sustain(
            blocker, defender, engagement, ContactIntent.Block(defender.Player, 1),
            default, ref random);

        Assert.True(anchor.Engaged);
        Assert.True(drive.Engaged);
        Assert.Equal(Vector3.Zero, anchor.BlockerDisplacementMeters);
        Assert.Equal(Vector3.Zero, anchor.DefenderDisplacementMeters);
        Assert.True(drive.DefenderDisplacementMeters.Length() > 0);
    }

    [Fact]
    public void Sustain_LateralCueMovesBothBodiesWithoutLockingThePair()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, new Vector2(0, 2), 0,
            BlockingTestHarness.Attributes(
                strength: 0.80f, blockTechnique: 0.80f, contactStability: 0.80f),
            massKilograms: 115, balance: 0.90f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI, BlockingTestHarness.Attributes(),
            massKilograms: 115, balance: 0.85f);
        EngagementState engagement = BlockingTestHarness.Engagement(blocker, defender);
        SplitMix64 random = new(26);

        BlockResult result = BlockingTestHarness.Sustain(
            blocker, defender, engagement, ContactIntent.Block(defender.Player, 0.4f),
            default, ref random);

        Assert.True(result.Engaged);
        Assert.True(result.BlockerDisplacementMeters.Length() > 0);
        Assert.True(result.DefenderDisplacementMeters.Length() > 0);
        Assert.True(result.BlockerDisplacementMeters.Y > 0);
        Assert.True(result.DefenderDisplacementMeters.Y > result.BlockerDisplacementMeters.Y);
        Assert.NotEqual(result.BlockerDisplacementMeters, result.DefenderDisplacementMeters);
    }

    [Fact]
    public void Sustain_DisengagesWhenTheDefenderSeparatesBeyondReach()
    {
        ContactBody inside = BlockingTestHarness.Body(
            1, 2, new Vector2(1.34f, 0), Vector2.Zero, Math.PI, BlockingTestHarness.Attributes());
        ContactBody outside = inside with { PositionMeters = new Vector3(1.36f, 0, 0) };
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0, BlockingTestHarness.Attributes());
        SplitMix64 random = new(27);

        BlockResult maintained = BlockingTestHarness.Sustain(
            blocker, inside, BlockingTestHarness.Engagement(blocker, inside),
            ContactIntent.Block(inside.Player), default, ref random);
        BlockResult escaped = BlockingTestHarness.Sustain(
            blocker, outside, BlockingTestHarness.Engagement(blocker, outside),
            ContactIntent.Block(outside.Player), default, ref random);

        Assert.True(maintained.Engaged);
        Assert.False(escaped.Engaged);
        Assert.False(escaped.Shed);
        Assert.Equal(ContactStatus.Open, escaped.BlockerStatus);
        Assert.Equal(ContactStatus.Open, escaped.DefenderStatus);
        Assert.Equal(EngagementLeverage.Neutral, escaped.Leverage);
        Assert.Equal(Vector3.Zero, escaped.BlockerDisplacementMeters);
        Assert.Equal(Vector3.Zero, escaped.DefenderDisplacementMeters);
    }

    [Fact]
    public void Sustain_TwoBlockersEngagingOneDefenderResolveIndependentlyAndStayBounded()
    {
        ContactBody first = BlockingTestHarness.Body(
            0, 1, new Vector2(0, -0.3f), Vector2.Zero, 0.2914568,
            BlockingTestHarness.Attributes(strength: 0.82f, blockTechnique: 0.82f),
            massKilograms: 125, collisionRadius: 0.42f);
        ContactBody second = BlockingTestHarness.Body(
            1, 2, new Vector2(0, 0.3f), Vector2.Zero, -0.2914568,
            BlockingTestHarness.Attributes(strength: 0.82f, blockTechnique: 0.82f),
            massKilograms: 125, collisionRadius: 0.42f);
        ContactBody defender = BlockingTestHarness.Body(
            2, 3, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(strength: 0.90f, shedTechnique: 0.75f),
            massKilograms: 140, collisionRadius: 0.43f, balance: 0.9f);
        ContactManifold firstManifold = BlockingTestHarness.Manifold(first, defender);
        ContactManifold secondManifold = BlockingTestHarness.Manifold(second, defender);
        SplitMix64 pairRandom = new(28);
        SplitMix64 soloRandom = new(28);

        BlockResult firstResult = BlockingTestHarness.Engage(
            first, defender, ContactIntent.Block(defender.Player, 0.6f), firstManifold, ref pairRandom);
        BlockResult secondResult = BlockingTestHarness.Engage(
            second, defender, ContactIntent.Block(defender.Player, 0.6f), secondManifold, ref pairRandom);
        BlockResult solo = BlockingTestHarness.Engage(
            first, defender, ContactIntent.Block(defender.Player, 0.6f), firstManifold, ref soloRandom);

        Assert.True(firstResult.Engaged);
        Assert.True(secondResult.Engaged);
        Assert.Equal(firstResult, solo);
        float pairLimit = 2 * MathF.Min(
            Blocking.MaximumDisplacementMetersPerTick,
            Blocking.MaximumEngagementSpeedMetersPerSecond * BlockingTestHarness.TickSeconds);
        Assert.True((firstResult.DefenderDisplacementMeters + secondResult.DefenderDisplacementMeters).Length()
            <= pairLimit + 0.00001f);
    }

    [Fact]
    public void Sustain_LeverageTransitionsFromDefenderToBlockerAdvantageUnderDrive()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, new Vector2(1, 0), 0,
            BlockingTestHarness.Attributes(
                strength: 0.90f, blockTechnique: 0.95f, shedTechnique: 0.50f,
                contactStability: 0.95f, balance: 0.95f),
            massKilograms: 135, groundTraction: 1.10f, balance: 0.95f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(
                strength: 0.50f, blockTechnique: 0.40f, shedTechnique: 0.30f,
                contactStability: 0.50f, balance: 0.60f),
            massKilograms: 90, balance: 0.70f);
        EngagementState engagement = BlockingTestHarness.Engagement(
            blocker, defender, EngagementLeverage.DefenderAdvantage);
        SplitMix64 random = new(30);

        BlockResult result = BlockingTestHarness.Sustain(
            blocker, defender, engagement, ContactIntent.Block(defender.Player, 1),
            default, ref random);

        Assert.True(result.Engaged);
        Assert.Equal(EngagementLeverage.BlockerAdvantage, result.Leverage);
    }

    [Fact]
    public void Sustain_IsDeterministicAndConsumesNoDrawsForDifferentStreamSeeds()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, new Vector2(0.5f, 0), 0,
            BlockingTestHarness.Attributes(
                strength: 0.90f, blockTechnique: 0.90f, contactStability: 0.90f),
            massKilograms: 140, groundTraction: 1.10f, balance: 0.95f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), new Vector2(0, 2.5f), Math.PI,
            BlockingTestHarness.Attributes(
                strength: 0.55f, shedTechnique: 0.35f, contactStability: 0.55f),
            massKilograms: 90, balance: 0.65f);
        EngagementState engagement = BlockingTestHarness.Engagement(
            blocker, defender, EngagementLeverage.BlockerAdvantage);
        ContactIntent blockerIntent = ContactIntent.Block(defender.Player, -1);
        ContactIntent defenderIntent = ContactIntent.Shed(-1);
        SplitMix64 firstRandom = new(29);
        SplitMix64 secondRandom = new(1_000_003);
        ulong firstInitial = firstRandom.State;
        ulong secondInitial = secondRandom.State;

        BlockResult first = BlockingTestHarness.Sustain(
            blocker, defender, engagement, blockerIntent, defenderIntent, ref firstRandom);
        BlockResult second = BlockingTestHarness.Sustain(
            blocker, defender, engagement, blockerIntent, defenderIntent, ref secondRandom);

        Assert.Equal(first, second);
        Assert.Equal(firstInitial, firstRandom.State);
        Assert.Equal(secondInitial, secondRandom.State);
    }
}

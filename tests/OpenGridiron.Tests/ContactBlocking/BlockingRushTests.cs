// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactBlocking;

/// <summary>Deterministic rush techniques and shed outcomes driven by defender aggressiveness.</summary>
public sealed class BlockingRushTests
{
    [Fact]
    public void Sustain_BullRushShedsWhenItBeatsTheBlockersAnchor()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 0.45f, blockTechnique: 0.30f, shedTechnique: 0.40f,
                contactStability: 0.50f, balance: 0.60f, grip: 0.40f),
            massKilograms: 80, groundTraction: 0.70f, balance: 0.80f, collisionRadius: 0.34f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(
                strength: 1.00f, blockTechnique: 0.50f, shedTechnique: 0.50f,
                contactStability: 0.90f, balance: 0.90f, grip: 0.80f),
            massKilograms: 150, balance: 0.95f, collisionRadius: 0.43f);
        EngagementState engagement = BlockingTestHarness.Engagement(blocker, defender);
        SplitMix64 random = new(31);

        BlockResult result = BlockingTestHarness.Sustain(
            blocker, defender, engagement, ContactIntent.Block(defender.Player, 0.9f),
            ContactIntent.Shed(-1), ref random);

        Assert.True(result.Shed);
        Assert.False(result.Engaged);
        Assert.Equal(ContactStatus.Open, result.BlockerStatus);
        Assert.Equal(ContactStatus.Open, result.DefenderStatus);
        Assert.Equal(EngagementLeverage.Neutral, result.Leverage);
        Assert.True(result.BlockerDisplacementMeters.X < 0);
        Assert.True(result.BlockerDisplacementMeters.Length() > 0);
    }

    [Fact]
    public void Sustain_BullRushIsStoppedWhenTheBlockerIsAnchoring()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 0.90f, blockTechnique: 0.90f, contactStability: 0.90f, balance: 0.90f),
            massKilograms: 140, groundTraction: 0.95f, balance: 0.95f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(
                strength: 0.85f, blockTechnique: 0.60f, shedTechnique: 0.50f,
                contactStability: 0.80f, balance: 0.80f),
            massKilograms: 110, balance: 0.90f);
        ContactIntent bullRush = ContactIntent.Shed(-1);
        SplitMix64 random = new(32);

        BlockResult anchored = BlockingTestHarness.Sustain(
            blocker, defender, BlockingTestHarness.Engagement(blocker, defender),
            ContactIntent.Block(defender.Player, -1), bullRush, ref random);
        BlockResult driving = BlockingTestHarness.Sustain(
            blocker, defender, BlockingTestHarness.Engagement(blocker, defender),
            ContactIntent.Block(defender.Player, 1), bullRush, ref random);

        Assert.False(anchored.Shed);
        Assert.True(anchored.Engaged);
        Assert.Equal(ContactStatus.Engaged, anchored.BlockerStatus);
        Assert.Equal(EngagementLeverage.BlockerAdvantage, anchored.Leverage);
        Assert.True(driving.Shed);
        Assert.False(driving.Engaged);
    }

    [Fact]
    public void Sustain_SpeedRushShedsToTheEdgeAgainstLowLateralAgility()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 0.60f, blockTechnique: 0.30f, shedTechnique: 0.40f,
                contactStability: 0.40f, balance: 0.35f, grip: 0.40f),
            massKilograms: 135, groundTraction: 0.90f, balance: 0.80f, collisionRadius: 0.44f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), new Vector2(0, 3), Math.PI,
            BlockingTestHarness.Attributes(
                strength: 0.60f, shedTechnique: 0.85f, contactStability: 0.70f, balance: 0.90f,
                grip: 0.70f, anticipation: 0.95f, momentumRetention: 0.95f),
            massKilograms: 80, balance: 0.90f, collisionRadius: 0.34f);
        EngagementState engagement = BlockingTestHarness.Engagement(blocker, defender);
        SplitMix64 random = new(33);

        BlockResult result = BlockingTestHarness.Sustain(
            blocker, defender, engagement, ContactIntent.Block(defender.Player),
            ContactIntent.Shed(1), ref random);

        Assert.True(result.Shed);
        Assert.False(result.Engaged);
        Assert.Equal(ContactStatus.Open, result.BlockerStatus);
        Assert.Equal(ContactStatus.Open, result.DefenderStatus);
        Assert.True(result.DefenderDisplacementMeters.Y > 0.01f);
        Assert.True(result.BlockerDisplacementMeters.Y > 0);
        Assert.True(result.DefenderDisplacementMeters.Y > result.BlockerDisplacementMeters.Y);
    }

    [Fact]
    public void Sustain_DefaultRipShedsOnASuperiorTechniqueContest()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 0.70f, blockTechnique: 0.35f, shedTechnique: 0.40f,
                contactStability: 0.50f, balance: 0.50f, grip: 0.40f),
            massKilograms: 110, balance: 0.80f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(
                strength: 0.75f, shedTechnique: 0.95f, contactStability: 0.70f, balance: 0.90f,
                grip: 0.90f, anticipation: 0.90f),
            massKilograms: 100, balance: 0.90f);
        EngagementState engagement = BlockingTestHarness.Engagement(blocker, defender);
        SplitMix64 random = new(34);

        BlockResult result = BlockingTestHarness.Sustain(
            blocker, defender, engagement, ContactIntent.Block(defender.Player),
            ContactIntent.Shed(), ref random);

        Assert.True(result.Shed);
        Assert.False(result.Engaged);
        Assert.Equal(ContactStatus.Open, result.BlockerStatus);
        Assert.Equal(ContactStatus.Open, result.DefenderStatus);
        Assert.True(MathF.Abs(result.DefenderDisplacementMeters.Y) > 0);
        Assert.True(result.DefenderDisplacementMeters.X < 0);
    }

    [Fact]
    public void Sustain_AWeakShedAttemptKeepsTheEngagement()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0,
            BlockingTestHarness.Attributes(
                strength: 0.95f, blockTechnique: 0.95f, contactStability: 0.95f, balance: 0.95f),
            massKilograms: 150, groundTraction: 1.10f, balance: 0.98f);
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI,
            BlockingTestHarness.Attributes(
                strength: 0.50f, shedTechnique: 0.30f, contactStability: 0.50f, balance: 0.70f,
                grip: 0.50f, anticipation: 0.30f),
            massKilograms: 80, balance: 0.80f);
        EngagementState engagement = BlockingTestHarness.Engagement(blocker, defender);
        SplitMix64 random = new(35);

        BlockResult result = BlockingTestHarness.Sustain(
            blocker, defender, engagement, ContactIntent.Block(defender.Player, -1),
            ContactIntent.Shed(-1), ref random);

        Assert.False(result.Shed);
        Assert.True(result.Engaged);
        Assert.Equal(ContactStatus.Engaged, result.BlockerStatus);
        Assert.Equal(ContactStatus.Engaged, result.DefenderStatus);
        Assert.Equal(EngagementLeverage.BlockerAdvantage, result.Leverage);
    }
}

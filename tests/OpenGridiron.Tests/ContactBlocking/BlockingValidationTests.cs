// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactBlocking;

/// <summary>Invalid blocking intents, states and numerical inputs fail without consuming draws.</summary>
public sealed class BlockingValidationTests
{
    [Fact]
    public void Engage_RejectsNonBlockIntents()
    {
        (ContactBody blocker, ContactBody defender, ContactManifold manifold) = ValidPair();
        SplitMix64 random = new(41);

        AssertThrowsWithoutDraw(() => Blocking.Engage(
            blocker, defender, default, manifold, BlockingTestHarness.TickSeconds, ref random), ref random);
        AssertThrowsWithoutDraw(() => Blocking.Engage(
            blocker, defender, ContactIntent.Tackle(), manifold, BlockingTestHarness.TickSeconds, ref random),
            ref random);
        AssertThrowsWithoutDraw(() => Blocking.Engage(
            blocker, defender, ContactIntent.Shed(), manifold, BlockingTestHarness.TickSeconds, ref random),
            ref random);
    }

    [Fact]
    public void Engage_RejectsABlockTargetThatIsNotTheDefender()
    {
        (ContactBody blocker, ContactBody defender, ContactManifold manifold) = ValidPair();
        SplitMix64 random = new(42);

        AssertThrowsWithoutDraw(() => Blocking.Engage(
            blocker, defender, ContactIntent.Block(new PlayerId(99)), manifold,
            BlockingTestHarness.TickSeconds, ref random), ref random);
    }

    [Fact]
    public void Engage_RejectsMismatchedManifoldSlots()
    {
        (ContactBody blocker, ContactBody defender, _) = ValidPair();
        var wrongSlots = new ContactManifold(
            blocker.Slot, defender.Slot + 1, 0, Vector2.UnitX, 0, 0);
        var duplicateSlots = new ContactManifold(
            blocker.Slot, blocker.Slot, 0, Vector2.UnitX, 0, 0);
        SplitMix64 random = new(43);

        AssertThrowsWithoutDraw(() => Blocking.Engage(
            blocker, defender, ContactIntent.Block(defender.Player), wrongSlots,
            BlockingTestHarness.TickSeconds, ref random), ref random);
        AssertThrowsWithoutDraw(() => Blocking.Engage(
            blocker, defender, ContactIntent.Block(defender.Player), duplicateSlots,
            BlockingTestHarness.TickSeconds, ref random), ref random);
    }

    [Fact]
    public void Engage_RejectsNonFiniteAndOutOfRangeBodies()
    {
        (ContactBody blocker, ContactBody defender, ContactManifold manifold) = ValidPair();
        ContactIntent intent = ContactIntent.Block(defender.Player);
        ContactBody nonFinitePosition = blocker with { PositionMeters = new Vector3(float.NaN, 0, 0) };
        ContactBody nonFiniteVelocity = blocker with { VelocityMetersPerSecond = new Vector3(0, float.PositiveInfinity, 0) };
        ContactBody nonFiniteHeading = blocker with { HeadingRadians = double.NaN };
        ContactBody zeroMass = blocker with { MassKilograms = 0 };
        ContactBody invalidBalance = blocker with { Balance = 1.5f };
        ContactBody undefinedStatus = blocker with { Status = (ContactStatus)99 };
        ContactBody nullAttributes = blocker with { Attributes = null! };
        SplitMix64 random = new(44);

        foreach (ContactBody body in new[]
                 {
                     nonFinitePosition, nonFiniteVelocity, nonFiniteHeading, zeroMass, invalidBalance,
                     undefinedStatus, nullAttributes
                 })
        {
            AssertThrowsWithoutDraw(() => Blocking.Engage(
                body, defender, intent, manifold, BlockingTestHarness.TickSeconds, ref random), ref random);
        }
    }

    [Fact]
    public void Engage_RejectsDownedBodies()
    {
        (ContactBody blocker, ContactBody defender, ContactManifold manifold) = ValidPair();
        SplitMix64 random = new(45);
        ContactBody downedBlocker = blocker with { Status = ContactStatus.Downed };
        ContactBody downedDefender = defender with { Status = ContactStatus.Downed };

        AssertThrowsWithoutDraw(() => Blocking.Engage(
            downedBlocker, defender, ContactIntent.Block(defender.Player), manifold,
            BlockingTestHarness.TickSeconds, ref random), ref random);
        AssertThrowsWithoutDraw(() => Blocking.Engage(
            blocker, downedDefender, ContactIntent.Block(downedDefender.Player), manifold,
            BlockingTestHarness.TickSeconds, ref random), ref random);
    }

    [Fact]
    public void Engage_RejectsInvalidTickAndEffort()
    {
        (ContactBody blocker, ContactBody defender, ContactManifold manifold) = ValidPair();
        SplitMix64 random = new(46);

        foreach (float dt in new[] { 0f, -1f / 60, float.NaN, 0.251f })
        {
            AssertThrowsWithoutDraw(() => Blocking.Engage(
                blocker, defender, ContactIntent.Block(defender.Player), manifold, dt, ref random),
                ref random);
        }

        foreach (float effort in new[] { -1.01f, 1.01f, float.NaN })
        {
            AssertThrowsWithoutDraw(() => Blocking.Engage(
                blocker, defender, ContactIntent.Block(defender.Player, effort), manifold,
                BlockingTestHarness.TickSeconds, ref random), ref random);
        }
    }

    [Fact]
    public void Engage_RejectsMalformedManifolds()
    {
        (ContactBody blocker, ContactBody defender, ContactManifold valid) = ValidPair();
        ContactIntent intent = ContactIntent.Block(defender.Player);
        SplitMix64 random = new(47);
        var zeroNormal = valid with { Normal = Vector2.Zero };
        var nonUnitNormal = valid with { Normal = new Vector2(2, 0) };
        var nonFiniteNormal = valid with { Normal = new Vector2(float.NaN, 0) };
        var badFraction = valid with { Fraction = 1.1f };
        var negativeOverlap = valid with { OverlapMeters = -0.1f };
        var negativeClosing = valid with { ClosingSpeedMetersPerSecond = -0.1f };
        var nonFiniteClosing = valid with { ClosingSpeedMetersPerSecond = float.NaN };

        foreach (ContactManifold manifold in new[]
                 {
                     zeroNormal, nonUnitNormal, nonFiniteNormal, badFraction, negativeOverlap,
                     negativeClosing, nonFiniteClosing
                 })
        {
            AssertThrowsWithoutDraw(() => Blocking.Engage(
                blocker, defender, intent, manifold, BlockingTestHarness.TickSeconds, ref random),
                ref random);
        }
    }

    [Fact]
    public void Sustain_RejectsMismatchedEngagementStates()
    {
        (ContactBody blocker, ContactBody defender, _) = ValidPair();
        SplitMix64 random = new(48);
        var wrongSlots = new EngagementState(
            7, defender.Slot, new SimulationTick(0), EngagementLeverage.Neutral);
        var undefinedLeverage = new EngagementState(
            blocker.Slot, defender.Slot, new SimulationTick(0), (EngagementLeverage)99);

        AssertThrowsWithoutDraw(() => Blocking.Sustain(
            blocker, defender, wrongSlots, ContactIntent.Block(defender.Player), default,
            BlockingTestHarness.TickSeconds, ref random), ref random);
        AssertThrowsWithoutDraw(() => Blocking.Sustain(
            blocker, defender, undefinedLeverage, ContactIntent.Block(defender.Player), default,
            BlockingTestHarness.TickSeconds, ref random), ref random);
    }

    [Fact]
    public void Sustain_RejectsInvalidBlockerAndDefenderIntents()
    {
        (ContactBody blocker, ContactBody defender, _) = ValidPair();
        EngagementState engagement = BlockingTestHarness.Engagement(blocker, defender);
        SplitMix64 random = new(49);

        AssertThrowsWithoutDraw(() => Blocking.Sustain(
            blocker, defender, engagement, ContactIntent.Shed(), default,
            BlockingTestHarness.TickSeconds, ref random), ref random);
        AssertThrowsWithoutDraw(() => Blocking.Sustain(
            blocker, defender, engagement, ContactIntent.Block(new PlayerId(99)), default,
            BlockingTestHarness.TickSeconds, ref random), ref random);
        AssertThrowsWithoutDraw(() => Blocking.Sustain(
            blocker, defender, engagement, ContactIntent.Block(defender.Player),
            ContactIntent.Block(defender.Player), BlockingTestHarness.TickSeconds, ref random), ref random);
        AssertThrowsWithoutDraw(() => Blocking.Sustain(
            blocker, defender, engagement, ContactIntent.Block(defender.Player),
            new ContactIntent(ContactActionKind.Shed, defender.Player), BlockingTestHarness.TickSeconds,
            ref random), ref random);
        AssertThrowsWithoutDraw(() => Blocking.Sustain(
            blocker, defender, engagement, new ContactIntent(ContactActionKind.None, null, 0.5f), default,
            BlockingTestHarness.TickSeconds, ref random), ref random);
        AssertThrowsWithoutDraw(() => Blocking.Sustain(
            blocker, defender, engagement, ContactIntent.Block(defender.Player),
            new ContactIntent((ContactActionKind)99), BlockingTestHarness.TickSeconds, ref random), ref random);
    }

    [Fact]
    public void Sustain_RejectsInvalidTicksAndBodies()
    {
        (ContactBody blocker, ContactBody defender, _) = ValidPair();
        EngagementState engagement = BlockingTestHarness.Engagement(blocker, defender);
        SplitMix64 random = new(50);
        ContactBody nonFinite = defender with { PositionMeters = new Vector3(float.PositiveInfinity, 0, 0) };
        ContactBody invalidAttributes = defender with
        {
            Attributes = ContactAttributes.Reference with { Strength = 1.5f }
        };

        foreach (float dt in new[] { 0f, float.NaN, 0.251f })
        {
            AssertThrowsWithoutDraw(() => Blocking.Sustain(
                blocker, defender, engagement, ContactIntent.Block(defender.Player), default, dt, ref random),
                ref random);
        }

        AssertThrowsWithoutDraw(() => Blocking.Sustain(
            blocker, nonFinite, engagement, ContactIntent.Block(defender.Player), default,
            BlockingTestHarness.TickSeconds, ref random), ref random);
        AssertThrowsWithoutDraw(() => Blocking.Sustain(
            blocker, invalidAttributes, engagement, ContactIntent.Block(defender.Player), default,
            BlockingTestHarness.TickSeconds, ref random), ref random);
    }

    private static (ContactBody Blocker, ContactBody Defender, ContactManifold Manifold) ValidPair()
    {
        ContactBody blocker = BlockingTestHarness.Body(
            0, 1, Vector2.Zero, Vector2.Zero, 0, BlockingTestHarness.Attributes());
        ContactBody defender = BlockingTestHarness.Body(
            1, 2, new Vector2(1, 0), Vector2.Zero, Math.PI, BlockingTestHarness.Attributes());
        return (blocker, defender, BlockingTestHarness.Manifold(blocker, defender));
    }

    private static void AssertThrowsWithoutDraw(Action action, ref SplitMix64 random)
    {
        ulong before = random.State;
        Assert.Throws<ArgumentException>(action);
        Assert.Equal(before, random.State);
    }
}

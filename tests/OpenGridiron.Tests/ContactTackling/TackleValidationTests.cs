// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactTackling;

/// <summary>Rejects malformed external bodies, intents and manifolds before any outcome is committed.</summary>
public sealed class TackleValidationTests
{
    [Fact]
    public void Check_RejectsNonFiniteAndOutOfRangeBodies()
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(0f, 4f);
        AssertCheckThrows(tackler with { PositionMeters = new Vector3(float.NaN, 0f, 0f) }, carrier);
        AssertCheckThrows(tackler with { VelocityMetersPerSecond = new Vector3(0f, float.PositiveInfinity, 0f) },
            carrier);
        AssertCheckThrows(tackler with { HeadingRadians = double.NaN }, carrier);
        AssertCheckThrows(tackler with { MassKilograms = 0f }, carrier);
        AssertCheckThrows(tackler with { CollisionRadiusMeters = -0.1f }, carrier);
        AssertCheckThrows(tackler with { GroundTraction = float.NaN }, carrier);
        AssertCheckThrows(tackler with { HeightMeters = 0f }, carrier);
        AssertCheckThrows(tackler with { Balance = 1.2f }, carrier);
        AssertCheckThrows(tackler with { Status = (ContactStatus)99 }, carrier);
        AssertCheckThrows(carrier with { PositionMeters = new Vector3(0f, 0f, float.NaN) }, tackler);
        AssertCheckThrows(tackler, tackler);
    }

    [Fact]
    public void Check_RejectsMalformedIntentsAndStep()
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(0f, 4f);
        AssertCheckThrows(tackler, carrier, new ContactIntent((ContactActionKind)99));
        AssertCheckThrows(tackler, carrier, ContactIntent.Tackle(float.NaN));
        AssertCheckThrows(tackler, carrier, ContactIntent.Tackle(1.01f));
        AssertCheckThrows(tackler, carrier, new ContactIntent(ContactActionKind.Tackle, new PlayerId(4), 0f));
        AssertCheckThrows(tackler, carrier, new ContactIntent(ContactActionKind.Block));
        AssertCheckThrows(tackler, carrier, new ContactIntent(ContactActionKind.None) { Aggressiveness = 0.1f });
        AssertCheckThrows(tackler, carrier, dt: 0f);
        AssertCheckThrows(tackler, carrier, dt: float.NaN);
        AssertCheckThrows(tackler, carrier, dt: 0.5f);
    }

    [Fact]
    public void Attempt_RejectsManifoldsThatDoNotDescribeThePair()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(0f, 4f);
        AssertAttemptThrows(tackler, carrier, manifold with { FirstSlot = 8 });
        AssertAttemptThrows(tackler, carrier, manifold with { SecondSlot = 9 });
        AssertAttemptThrows(tackler, carrier, manifold with { Fraction = -0.1f });
        AssertAttemptThrows(tackler, carrier, manifold with { Fraction = 1.1f });
        AssertAttemptThrows(tackler, carrier, manifold with { Fraction = float.NaN });
        AssertAttemptThrows(tackler, carrier, manifold with { Normal = Vector2.Zero });
        AssertAttemptThrows(tackler, carrier, manifold with { Normal = new Vector2(float.NaN, 0f) });
        AssertAttemptThrows(tackler, carrier, manifold with { OverlapMeters = -0.01f });
        AssertAttemptThrows(tackler, carrier, manifold with { ClosingSpeedMetersPerSecond = -1f });
        AssertAttemptThrows(tackler, carrier, manifold with { ClosingSpeedMetersPerSecond = float.NaN });
    }

    [Fact]
    public void Attempt_RejectsMismatchedBodiesAndWraps()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(0f, 4f);
        AssertAttemptThrows(tackler, tackler, manifold);
        AssertAttemptThrows(tackler, carrier, manifold, TackleFixture.Wrap(tacklerSlot: 0, carrierSlot: 0) with
        {
            GripTension = 0.5f
        });
        AssertAttemptThrows(tackler, carrier, manifold,
            TackleFixture.Wrap(tacklerSlot: TackleFixture.FirstTacklerSlot, carrierSlot: 77, grip: 0.5f));
        AssertAttemptThrows(tackler, carrier, manifold,
            new WrapState(-1, 1, new SimulationTick(3), 0.5f));
        AssertAttemptThrows(tackler, carrier, manifold,
            new WrapState(2, 2, new SimulationTick(3), 0.5f));
        AssertAttemptThrows(tackler, carrier, manifold,
            new WrapState(4, 1, new SimulationTick(3), float.NaN));
        AssertAttemptThrows(tackler, carrier, manifold,
            new WrapState(4, 1, new SimulationTick(3), 1.5f));
    }

    [Fact]
    public void Sustain_RejectsMismatchedWraps()
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(0f, 4f);
        var random = new SplitMix64(1);
        Assert.ThrowsAny<ArgumentException>(() => Tackling.Sustain(
            in tackler, in carrier, TackleFixture.Wrap(tacklerSlot: 8, carrierSlot: 9), TackleFixture.Dt,
            ref random));
        var negativeRandom = new SplitMix64(1);
        Assert.ThrowsAny<ArgumentException>(() => Tackling.Sustain(
            in tackler, in carrier, new WrapState(-1, 1, new SimulationTick(3), 0.5f), TackleFixture.Dt,
            ref negativeRandom));
        var gripRandom = new SplitMix64(1);
        Assert.ThrowsAny<ArgumentException>(() => Tackling.Sustain(
            in tackler, in carrier, TackleFixture.Wrap(grip: float.NaN), TackleFixture.Dt, ref gripRandom));
        var bodyRandom = new SplitMix64(1);
        ContactBody invalidCarrier = carrier with { Balance = float.NaN };
        Assert.ThrowsAny<ArgumentException>(() => Tackling.Sustain(
            in tackler, in invalidCarrier, TackleFixture.Wrap(), TackleFixture.Dt, ref bodyRandom));
        Assert.Equal(new SplitMix64(1).State, random.State);
        Assert.Equal(new SplitMix64(1).State, negativeRandom.State);
        Assert.Equal(new SplitMix64(1).State, gripRandom.State);
        Assert.Equal(new SplitMix64(1).State, bodyRandom.State);
    }

    [Fact]
    public void EstablishWrap_RejectsMalformedInputs()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(0f, 4f);
        ContactManifold mismatched = manifold with { FirstSlot = 9 };
        ContactBody invalidCarrier = carrier with { Balance = -0.1f };
        Assert.ThrowsAny<ArgumentException>(() => Tackling.EstablishWrap(
            in tackler, in carrier, in mismatched, new SimulationTick(3)));
        Assert.ThrowsAny<ArgumentException>(() => Tackling.EstablishWrap(
            in tackler, in invalidCarrier, in manifold, new SimulationTick(3)));
    }

    private static void AssertCheckThrows(
        in ContactBody tackler,
        in ContactBody carrier,
        ContactIntent? intent = null,
        float dt = TackleFixture.Dt)
    {
        ContactBody checkedTackler = tackler;
        ContactBody checkedCarrier = carrier;
        ContactIntent checkIntent = intent ?? ContactIntent.Tackle();
        Assert.ThrowsAny<ArgumentException>(() => Tackling.Check(
            in checkedTackler, in checkedCarrier, checkIntent, manifoldThisTick: true, dt));
    }

    private static void AssertAttemptThrows(
        in ContactBody tackler,
        in ContactBody carrier,
        in ContactManifold manifold,
        WrapState wrap = default)
    {
        ContactBody checkedTackler = tackler;
        ContactBody checkedCarrier = carrier;
        ContactManifold checkedManifold = manifold;
        WrapState checkedWrap = wrap;
        var random = new SplitMix64(1);
        Assert.ThrowsAny<ArgumentException>(() => Tackling.Attempt(
            in checkedTackler, in checkedCarrier, ContactIntent.Tackle(), in checkedManifold, in checkedWrap,
            TackleFixture.Dt, ref random));
        Assert.Equal(new SplitMix64(1).State, random.State);
    }
}

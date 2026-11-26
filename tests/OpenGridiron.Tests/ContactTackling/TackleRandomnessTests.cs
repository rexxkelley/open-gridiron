// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactTackling;

/// <summary>One draw per executed transition, zero on no-ops and byte-stable seeded playback.</summary>
public sealed class TackleRandomnessTests
{
    [Fact]
    public void ExecutedAttempt_ConsumesExactlyOneDraw()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(0f, 4f);
        var random = new SplitMix64(123);
        ulong initial = random.State;

        TackleResult result = Tackling.Attempt(
            in tackler, in carrier, ContactIntent.Tackle(), in manifold, default, TackleFixture.Dt, ref random);

        Assert.NotEqual(TackleOutcome.None, result.Outcome);
        Assert.Equal(initial + 0x9E3779B97F4A7C15UL, random.State);
        Assert.Equal(SplitMix64.StateAfter(123, 1), random.State);
    }

    [Fact]
    public void AttemptNoOps_ConsumeNoDraws()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(0f, 4f);
        ContactBody downedCarrier = carrier with { Status = ContactStatus.Downed };
        ContactBody stumbledTackler = tackler with { Status = ContactStatus.Stumbled };
        WrapState ownWrap = TackleFixture.Wrap();

        AssertNoDraw(in tackler, in carrier, in manifold, default, (ulong)1,
            new ContactIntent(ContactActionKind.None));
        AssertNoDraw(in tackler, in downedCarrier, in manifold, default, (ulong)2);
        AssertNoDraw(in stumbledTackler, in carrier, in manifold, default, (ulong)3);
        AssertNoDraw(in tackler, in carrier, in manifold, ownWrap, (ulong)4);
        AssertNoDraw(in tackler, in carrier, in manifold, default, (ulong)5, ContactIntent.ProtectBall());
    }

    [Fact]
    public void ExecutedSustain_ConsumesExactlyOneDraw()
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(0f, 2f);
        WrapState wrap = TackleFixture.Wrap(grip: 0.80f);
        var random = new SplitMix64(222);

        TackleResult result = Tackling.Sustain(in tackler, in carrier, in wrap, TackleFixture.Dt, ref random);

        Assert.NotEqual(TackleOutcome.None, result.Outcome);
        Assert.Equal(SplitMix64.StateAfter(222, 1), random.State);
    }

    [Fact]
    public void SustainedNoOps_ConsumeNoDraws()
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(0f, 2f);
        ContactBody downedCarrier = carrier with { Status = ContactStatus.Downed };
        ContactBody downedTackler = tackler with { Status = ContactStatus.Downed };
        WrapState zeroGrip = TackleFixture.Wrap(grip: 0f);

        var carrierRandom = new SplitMix64(31);
        TackleResult carrierResult = Tackling.Sustain(
            in tackler, in downedCarrier, in zeroGrip, TackleFixture.Dt, ref carrierRandom);
        var tacklerRandom = new SplitMix64(32);
        TackleResult tacklerResult = Tackling.Sustain(
            in downedTackler, in carrier, in zeroGrip, TackleFixture.Dt, ref tacklerRandom);
        var gripRandom = new SplitMix64(33);
        TackleResult gripResult = Tackling.Sustain(
            in tackler, in carrier, in zeroGrip, TackleFixture.Dt, ref gripRandom);

        Assert.Equal(TackleReason.CarrierDowned, carrierResult.Reason);
        Assert.Equal(TackleReason.DefenderImbalance, tacklerResult.Reason);
        Assert.Equal(TackleReason.WeakGrip, gripResult.Reason);
        Assert.Equal(new SplitMix64(31).State, carrierRandom.State);
        Assert.Equal(new SplitMix64(32).State, tacklerRandom.State);
        Assert.Equal(new SplitMix64(33).State, gripRandom.State);
    }

    [Fact]
    public void IdenticalAttemptInputs_ProduceIdenticalResults()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(90f, 6f);
        var first = new SplitMix64(9876);
        var second = new SplitMix64(9876);

        TackleResult firstResult = Tackling.Attempt(
            in tackler, in carrier, ContactIntent.Tackle(0.7f), in manifold, default, TackleFixture.Dt,
            ref first);
        TackleResult secondResult = Tackling.Attempt(
            in tackler, in carrier, ContactIntent.Tackle(0.7f), in manifold, default, TackleFixture.Dt,
            ref second);

        Assert.Equal(firstResult, secondResult);
        Assert.Equal(first.State, second.State);
    }

    [Fact]
    public void IdenticalSustainInputs_ProduceIdenticalResults()
    {
        (ContactBody tackler, ContactBody carrier, _) = TackleFixture.Pair(90f, 6f);
        WrapState wrap = TackleFixture.Wrap(grip: 0.70f);
        var first = new SplitMix64(555);
        var second = new SplitMix64(555);

        TackleResult firstResult = Tackling.Sustain(in tackler, in carrier, in wrap, TackleFixture.Dt, ref first);
        TackleResult secondResult = Tackling.Sustain(in tackler, in carrier, in wrap, TackleFixture.Dt, ref second);

        Assert.Equal(firstResult, secondResult);
        Assert.Equal(first.State, second.State);
    }

    private static void AssertNoDraw(
        in ContactBody tackler,
        in ContactBody carrier,
        in ContactManifold manifold,
        in WrapState wrap,
        ulong seed,
        ContactIntent? intent = null)
    {
        var random = new SplitMix64(seed);
        TackleResult result = Tackling.Attempt(
            in tackler, in carrier, intent ?? ContactIntent.Tackle(), in manifold, in wrap, TackleFixture.Dt,
            ref random);
        Assert.Equal(TackleOutcome.None, result.Outcome);
        Assert.Equal(new SplitMix64(seed).State, random.State);
    }
}

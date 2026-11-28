// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactTackling;

/// <summary>Established wraps: drag, grip decay, break and completion on the documented down threshold.</summary>
public sealed class TackleSustainTests
{
    [Fact]
    public void StumblingSlowCarrier_IsCompletedOverSeveralSustainedTicks()
    {
        ContactBody carrier = TackleFixture.Body(
            TackleFixture.CarrierSlot, Vector3.Zero, new Vector3(1.8f, 0f, 0f), 0d,
            ContactProfiles.RunningBack, ContactStatus.Stumbled, 0.60f, 96f, 1.08f, 1.78f);
        ContactBody tackler = TackleFixture.Body(
            TackleFixture.TacklerSlot, new Vector3(0.6f, 0f, 0f), new Vector3(-1f, 0f, 0f), Math.PI,
            ContactProfiles.Linebacker, ContactStatus.Wrapping, 0.85f, 111f, 1.04f, 1.88f);
        WrapState wrap = TackleFixture.Wrap(grip: 0.80f);
        var random = new SplitMix64(77);
        ulong expectedState = random.State;

        int completedAt = -1;
        for (int tick = 1; tick <= 15 && completedAt < 0; tick++)
        {
            TackleResult result = Tackling.Sustain(in tackler, in carrier, in wrap, TackleFixture.Dt, ref random);
            expectedState = SplitMix64.StateAfter(expectedState, 1);
            Assert.Equal(expectedState, random.State);
            Assert.InRange(result.CarrierDisplacementMeters.Length(), 0f,
                Tackling.MaximumCarrierDisplacementMeters);
            Assert.InRange(result.TacklerDisplacementMeters.Length(), 0f,
                Tackling.MaximumTacklerDisplacementMeters);

            carrier = TackleFixture.WithBalance(carrier,
                Math.Clamp(carrier.Balance + result.CarrierBalanceDelta, 0f, 1f));
            if (result.Outcome == TackleOutcome.Completed)
            {
                completedAt = tick;
                Assert.Equal(ContactStatus.Downed, result.CarrierStatus);
                Assert.Equal(ContactStatus.Wrapping, result.TacklerStatus);
                Assert.False(result.WrapEstablished);
                Assert.True(carrier.Balance <= Tackling.DownCarrierBalanceThreshold);
                Assert.True(PlanarSpeed(carrier) <= Tackling.DownCarrierSpeedMetersPerSecond);
                break;
            }

            Assert.Equal(TackleOutcome.DraggingCarrier, result.Outcome);
            Assert.True(result.WrapEstablished);
            Assert.Equal(ContactStatus.Wrapped, result.CarrierStatus);
            wrap = Tackling.AdvanceWrap(in tackler, in carrier, in wrap, in result, TackleFixture.Dt);
            Assert.True(wrap.GripTension <= TackleFixture.Wrap(grip: 0.80f).GripTension);
        }

        Assert.InRange(completedAt, 2, 15);
    }

    [Fact]
    public void SprintingHealthyCarrier_IsDraggedButNeverDowned()
    {
        ContactBody carrier = TackleFixture.Body(
            TackleFixture.CarrierSlot, Vector3.Zero, new Vector3(8.5f, 0f, 0f), 0d,
            ContactProfiles.RunningBack, ContactStatus.Open, 0.95f, 96f, 1.08f, 1.78f);
        ContactBody tackler = TackleFixture.Body(
            TackleFixture.TacklerSlot, new Vector3(0.6f, 0f, 0f), new Vector3(-1f, 0f, 0f), Math.PI,
            ContactProfiles.Linebacker, ContactStatus.Wrapping, 0.85f, 111f, 1.04f, 1.88f);
        WrapState wrap = TackleFixture.Wrap(grip: 0.80f);
        var random = new SplitMix64(81);

        for (int tick = 1; tick <= 12; tick++)
        {
            TackleResult result = Tackling.Sustain(in tackler, in carrier, in wrap, TackleFixture.Dt, ref random);
            Assert.NotEqual(TackleOutcome.Completed, result.Outcome);
            Assert.NotEqual(ContactStatus.Downed, result.CarrierStatus);
            Assert.Equal(TackleOutcome.DraggingCarrier, result.Outcome);
            carrier = TackleFixture.WithBalance(carrier,
                Math.Clamp(carrier.Balance + result.CarrierBalanceDelta, 0f, 1f));
            wrap = Tackling.AdvanceWrap(in tackler, in carrier, in wrap, in result, TackleFixture.Dt);
            Assert.True(wrap.GripTension is >= 0f and <= 1f);
        }

        Assert.True(carrier.Balance < Tackling.DownCarrierBalanceThreshold,
            "The dragging scenario did not drive balance under the down threshold.");
    }

    [Fact]
    public void StrongCarrier_CanBreakAnEstablishedWeakWrap()
    {
        ContactBody carrier = TackleFixture.Body(
            TackleFixture.CarrierSlot, Vector3.Zero, new Vector3(9f, 0f, 0f), 0d,
            TackleFixture.StrongCarrier, ContactStatus.Wrapped, 0.92f, 115f, 1.08f, 1.78f);
        ContactBody tackler = TackleFixture.Body(
            TackleFixture.TacklerSlot, new Vector3(0.6f, 0f, 0f), new Vector3(-1f, 0f, 0f), Math.PI,
            TackleFixture.WeakTackler, ContactStatus.Wrapping, 0.45f, 80f, 1.04f, 1.88f);
        WrapState wrap = TackleFixture.Wrap(grip: 0.15f);

        bool broken = false;
        for (int seed = 1; seed <= 20 && !broken; seed++)
        {
            var random = new SplitMix64((ulong)seed);
            TackleResult result = Tackling.Sustain(
                in tackler, in carrier, in wrap, TackleFixture.Dt, ref random);
            if (result.Outcome != TackleOutcome.BrokenByCarrier)
            {
                continue;
            }

            broken = true;
            Assert.Equal(TackleReason.CarrierStrength, result.Reason);
            Assert.Equal(ContactStatus.Stumbled, result.TacklerStatus);
            Assert.NotEqual(ContactStatus.Downed, result.CarrierStatus);
            Assert.False(result.WrapEstablished);
            Assert.True(result.TacklerBalanceDelta < 0f);
            Assert.InRange(result.CarrierDisplacementMeters.Length(), 0f,
                Tackling.MaximumCarrierDisplacementMeters);
            Assert.InRange(result.TacklerDisplacementMeters.Length(), 0f,
                Tackling.MaximumTacklerDisplacementMeters);
            Assert.Equal(SplitMix64.StateAfter((ulong)seed, 1), random.State);
        }

        Assert.True(broken, "No seeded sustain broke a weak established wrap.");
    }

    [Fact]
    public void OpenFieldRunnerPullsThroughFlankWrapsMoreOftenThanSquareWraps()
    {
        var (square, carrier, _) = TackleFixture.Pair(0f, 4f, tacklerStatus: ContactStatus.Wrapping,
            carrierStatus: ContactStatus.Wrapped, carrierAttributes: TackleFixture.StrongCarrier,
            carrierSpeedOverride: 7.8f, carrierMass: 112f);
        ContactBody flank = square with { PositionMeters = new Vector3(-0.56f, 0.70f, 0f) };
        WrapState wrap = TackleFixture.Wrap(grip: 0.60f);
        int squareBreaks = 0;
        int flankBreaks = 0;
        for (ulong seed = 1; seed <= 128; seed++)
        {
            var squareRandom = new SplitMix64(seed);
            var flankRandom = new SplitMix64(seed);
            TackleResult squareResult = Tackling.Sustain(square, carrier, wrap, TackleFixture.Dt,
                ref squareRandom, openFieldMode: true);
            TackleResult flankResult = Tackling.Sustain(flank, carrier, wrap, TackleFixture.Dt,
                ref flankRandom, openFieldMode: true);
            Assert.Equal(squareRandom.State, flankRandom.State);
            squareBreaks += squareResult.Outcome == TackleOutcome.BrokenByCarrier ? 1 : 0;
            if (flankResult.Outcome == TackleOutcome.BrokenByCarrier)
            {
                flankBreaks++;
                Assert.Equal(ContactStatus.Open, flankResult.CarrierStatus);
                Assert.Equal(ContactStatus.Stumbled, flankResult.TacklerStatus);
                Assert.False(flankResult.WrapEstablished);
                Assert.True(flankResult.CarrierDisplacementMeters.X > 0f);
                Assert.InRange(flank.Balance + flankResult.TacklerBalanceDelta, 0f, 0.481f);
            }
        }

        Assert.True(flankBreaks > squareBreaks,
            $"Matched seeds should favor breaking the flank wrap, flank={flankBreaks}, square={squareBreaks}.");
        Assert.InRange(flankBreaks, 1, 127);
    }

    [Fact]
    public void EstablishWrap_SeedsGripAndAdvanceWrap_DecaysIt()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(0f, 4f);
        ContactBody weakTackler = tackler with { Attributes = TackleFixture.WeakTackler, Balance = 0.70f };
        WrapState strongWrap = Tackling.EstablishWrap(
            in tackler, in carrier, in manifold, new SimulationTick(12));
        WrapState weakWrap = Tackling.EstablishWrap(
            in weakTackler, in carrier, in manifold, new SimulationTick(12));

        Assert.Equal(new SimulationTick(12), strongWrap.StartedTick);
        Assert.Equal(tackler.Slot, strongWrap.TacklerSlot);
        Assert.Equal(carrier.Slot, strongWrap.CarrierSlot);
        Assert.InRange(strongWrap.GripTension, 0.05f, 1f);
        Assert.True(strongWrap.GripTension > weakWrap.GripTension,
            "The stronger grip profile did not seed a stronger wrap.");

        var random = new SplitMix64(13);
        TackleResult dragged = Tackling.Sustain(
            in tackler, in carrier, in strongWrap, TackleFixture.Dt, ref random);
        Assert.Equal(TackleOutcome.DraggingCarrier, dragged.Outcome);
        Assert.True(dragged.WrapEstablished);
        Assert.True(dragged.CarrierDisplacementMeters.X > 0f,
            "Carrier momentum did not direct the drag forward.");
        Assert.True(dragged.TacklerDisplacementMeters.X > 0f,
            "The dragging tackler was not carried with the carrier.");
        Assert.True(dragged.CarrierDisplacementMeters.Length() <=
            PlanarSpeed(carrier) * TackleFixture.Dt + 0.0001f);
        Assert.InRange(dragged.TacklerDisplacementMeters.Length(), 0f,
            Tackling.MaximumTacklerDisplacementMeters);

        WrapState advanced = Tackling.AdvanceWrap(
            in tackler, in carrier, in strongWrap, in dragged, TackleFixture.Dt);
        Assert.True(advanced.GripTension < strongWrap.GripTension);
        Assert.Equal(strongWrap.StartedTick, advanced.StartedTick);
        TackleResult releasedResult = dragged with { WrapEstablished = false };
        WrapState released = Tackling.AdvanceWrap(
            in tackler, in carrier, in strongWrap, in releasedResult, TackleFixture.Dt);
        Assert.Equal(default, released);

        WrapState weakGripWrap = TackleFixture.Wrap(grip: 0.20f);
        float strongGripBleed = Tackling.DraggingCarrierSpeedBleedMetersPerSecond(
            in carrier, in strongWrap, TackleFixture.Dt);
        float weakGripBleed = Tackling.DraggingCarrierSpeedBleedMetersPerSecond(
            in carrier, in weakGripWrap, TackleFixture.Dt);
        ContactBody strongCarrier = carrier with { Attributes = TackleFixture.StrongCarrier };
        float strongCarrierBleed = Tackling.DraggingCarrierSpeedBleedMetersPerSecond(
            in strongCarrier, in strongWrap, TackleFixture.Dt);
        Assert.InRange(strongGripBleed, 0f, Tackling.MaximumCarrierSpeedBleedMetersPerSecond);
        Assert.True(strongGripBleed > weakGripBleed);
        Assert.True(strongCarrierBleed < strongGripBleed);
        WrapState releasedWrap = TackleFixture.Wrap(grip: 0f);
        Assert.Equal(0f, Tackling.DraggingCarrierSpeedBleedMetersPerSecond(
            in carrier, in releasedWrap, TackleFixture.Dt));
    }

    [Fact]
    public void DownedCarrier_EndsTheWrapWithoutFurtherOutcome()
    {
        ContactBody carrier = TackleFixture.Body(
            TackleFixture.CarrierSlot, Vector3.Zero, new Vector3(0.5f, 0f, 0f), 0d,
            ContactProfiles.RunningBack, ContactStatus.Downed, 0.10f, 96f, 1.08f, 1.78f);
        ContactBody tackler = TackleFixture.Body(
            TackleFixture.TacklerSlot, new Vector3(0.6f, 0f, 0f), Vector3.Zero, Math.PI,
            ContactProfiles.Linebacker, ContactStatus.Wrapping, 0.85f, 111f, 1.04f, 1.88f);
        WrapState wrap = TackleFixture.Wrap(grip: 0.80f);
        var random = new SplitMix64(91);

        TackleResult result = Tackling.Sustain(in tackler, in carrier, in wrap, TackleFixture.Dt, ref random);

        Assert.Equal(TackleOutcome.None, result.Outcome);
        Assert.Equal(TackleReason.CarrierDowned, result.Reason);
        Assert.False(result.WrapEstablished);
        Assert.Equal(new SplitMix64(91).State, random.State);
    }

    private static float PlanarSpeed(in ContactBody body) =>
        new Vector2(body.VelocityMetersPerSecond.X, body.VelocityMetersPerSecond.Y).Length();
}

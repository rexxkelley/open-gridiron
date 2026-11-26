// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactTackling;

/// <summary>Seeded execution outcomes: wrap, drag, break, finish, glance, stumble and assist.</summary>
public sealed class TackleOutcomeTests
{
    [Fact]
    public void StationaryCarrier_AtReferenceSkill_WrapsReliably()
    {
        ContactBody carrier = TackleFixture.Body(
            TackleFixture.CarrierSlot, Vector3.Zero, Vector3.Zero, 0d, ContactProfiles.RunningBack,
            ContactStatus.Open, 0.85f, 96f, 1.08f, 1.78f);
        ContactBody tackler = TackleFixture.Body(
            TackleFixture.TacklerSlot, new Vector3(0.8f, 0f, 0f), new Vector3(-1f, 0f, 0f), Math.PI,
            ContactProfiles.Linebacker, ContactStatus.Open, 0.85f, 111f, 1.04f, 1.88f);
        ContactManifold manifold = TackleFixture.Manifold(tackler, carrier, 1f, 0.05f, 0.4f);

        for (int seed = 1; seed <= 20; seed++)
        {
            var random = new SplitMix64((ulong)seed);
            TackleResult result = Tackling.Attempt(
                in tackler, in carrier, ContactIntent.Tackle(), in manifold, default, TackleFixture.Dt,
                ref random);

            Assert.Equal(TackleOutcome.Wrapped, result.Outcome);
            Assert.Equal(ContactStatus.Wrapping, result.TacklerStatus);
            Assert.Equal(ContactStatus.Wrapped, result.CarrierStatus);
            Assert.True(result.WrapEstablished);
            Assert.NotEqual(ContactStatus.Downed, result.CarrierStatus);
            Assert.Equal(SplitMix64.StateAfter((ulong)seed, 1), random.State);
        }
    }

    [Fact]
    public void HighSpeedFrontalTackle_EstablishesOrCompletesMostAttempts()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(0f, 9f);
        int completed = 0;
        int established = 0;
        for (int seed = 1; seed <= 20; seed++)
        {
            var random = new SplitMix64((ulong)seed);
            TackleResult result = Tackling.Attempt(
                in tackler, in carrier, ContactIntent.Tackle(), in manifold, default, TackleFixture.Dt,
                ref random);
            AssertValidResult(result, in tackler, in carrier);
            if (result.Outcome == TackleOutcome.Completed)
            {
                completed++;
            }

            if (result.Outcome is TackleOutcome.Wrapped or TackleOutcome.DraggingCarrier)
            {
                established++;
            }
        }

        Assert.True(completed + established >= 15,
            $"A high-speed frontal tackle only established {completed + established} of 20 results.");
        Assert.True(completed > 0, "A high-speed frontal tackle never completed a carrier.");
    }

    [Fact]
    public void StrongDefenderAgainstWeakCarrier_CompletesAndDownsCarrier()
    {
        ContactBody carrier = TackleFixture.Body(
            TackleFixture.CarrierSlot, Vector3.Zero, Vector3.Zero, 0d, ContactProfiles.Quarterback,
            ContactStatus.Open, 0.70f, 101f, 1.00f, 1.91f);
        ContactBody tackler = TackleFixture.Body(
            TackleFixture.TacklerSlot, new Vector3(0.8f, 0f, 0f), new Vector3(-2f, 0f, 0f), Math.PI,
            ContactProfiles.Linebacker, ContactStatus.Open, 0.85f, 111f, 1.04f, 1.88f);
        ContactManifold manifold = TackleFixture.Manifold(tackler, carrier, 2f, 0.05f, 0.4f);
        var random = new SplitMix64(17);

        TackleResult result = Tackling.Attempt(
            in tackler, in carrier, ContactIntent.Tackle(), in manifold, default, TackleFixture.Dt,
            ref random);

        Assert.Equal(TackleOutcome.Completed, result.Outcome);
        Assert.Equal(ContactStatus.Downed, result.CarrierStatus);
        Assert.Equal(ContactStatus.Wrapping, result.TacklerStatus);
        Assert.False(result.WrapEstablished);
        Assert.Equal(SplitMix64.StateAfter(17, 1), random.State);
    }

    [Fact]
    public void StrongCarrierAgainstWeakDefender_IsBrokenOrDragged_NeverInstantlyDowned()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(
            0f,
            6f,
            distance: 0.9f,
            tacklerAttributes: TackleFixture.WeakTackler,
            carrierAttributes: TackleFixture.StrongCarrier,
            tacklerBalance: 0.5f,
            carrierBalance: 0.92f,
            carrierSpeedOverride: 4f,
            tacklerMass: 80f,
            carrierMass: 115f);

        int broken = 0;
        for (int seed = 1; seed <= 40; seed++)
        {
            var random = new SplitMix64((ulong)seed);
            TackleResult result = Tackling.Attempt(
                in tackler, in carrier, ContactIntent.Tackle(), in manifold, default, TackleFixture.Dt,
                ref random);

            Assert.NotEqual(TackleOutcome.Completed, result.Outcome);
            Assert.NotEqual(ContactStatus.Downed, result.CarrierStatus);
            if (result.Outcome == TackleOutcome.BrokenByCarrier)
            {
                broken++;
                Assert.Equal(ContactStatus.Stumbled, result.TacklerStatus);
                Assert.Equal(TackleReason.CarrierStrength, result.Reason);
            }
        }

        Assert.True(broken > 0, "A strong carrier never broke a weak defender's attempt.");
    }

    [Fact]
    public void ReachEdgeAtHighSpeed_ProducesMissedExecution()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(
            0f,
            12f,
            distance: 1.6f,
            tacklerAttributes: TackleFixture.WeakTackler,
            tacklerBalance: 0.70f);
        int missed = 0;
        for (int seed = 1; seed <= 40; seed++)
        {
            var random = new SplitMix64((ulong)seed);
            TackleResult result = Tackling.Attempt(
                in tackler, in carrier, ContactIntent.Tackle(), in manifold, default, TackleFixture.Dt,
                ref random);
            if (result.Outcome == TackleOutcome.Missed)
            {
                missed++;
                Assert.Equal(TackleReason.OutsideReach, result.Reason);
                Assert.False(result.WrapEstablished);
            }
        }

        Assert.True(missed > 0, "No reach-edge, high-speed attempt missed.");
    }

    [Fact]
    public void RearQuarterChase_GlancesOrStops_ButNeverCompletes()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(
            135f, 2f);
        int glancing = 0;
        for (int seed = 1; seed <= 40; seed++)
        {
            var random = new SplitMix64((ulong)seed);
            TackleResult result = Tackling.Attempt(
                in tackler, in carrier, ContactIntent.Tackle(), in manifold, default, TackleFixture.Dt,
                ref random);
            Assert.NotEqual(TackleOutcome.Completed, result.Outcome);
            Assert.NotEqual(ContactStatus.Downed, result.CarrierStatus);
            if (result.Outcome == TackleOutcome.Glancing)
            {
                glancing++;
                Assert.Equal(TackleReason.PoorAngle, result.Reason);
                Assert.True(result.CarrierBalanceDelta < 0f,
                    "A glancing tackle did not disturb the carrier.");
                Assert.True(result.TacklerBalanceDelta < 0f,
                    "A glancing tackle did not cost the tackler balance.");
                Assert.True(result.CarrierBalanceDelta >= -0.05f);
                Assert.True(result.TacklerBalanceDelta >= -0.05f);
            }
        }

        Assert.True(glancing > 0, "No rear-quarter chase produced a glancing contact.");
    }

    [Fact]
    public void ManifoldPairOrder_DoesNotChangeThePhysicalOutcome()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold forward) = TackleFixture.Pair(45f, 4f);
        ContactManifold reversed = TackleFixture.Manifold(carrier, tackler, 4f, 0.04f, 0.45f);
        var first = new SplitMix64(31);
        var second = new SplitMix64(31);

        TackleResult forwardResult = Tackling.Attempt(
            in tackler, in carrier, ContactIntent.Tackle(), in forward, default, TackleFixture.Dt, ref first);
        TackleResult reversedResult = Tackling.Attempt(
            in tackler, in carrier, ContactIntent.Tackle(), in reversed, default, TackleFixture.Dt, ref second);

        Assert.Equal(forwardResult, reversedResult);
        Assert.Equal(first.State, second.State);
    }

    [Fact]
    public void StationaryTackler_IsNeverSuckedTowardTheCarrier()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(
            0f, 4f, distance: 0.9f);
        Assert.True(tackler.VelocityMetersPerSecond.Length() < 0.001f);
        var random = new SplitMix64(5);

        TackleResult result = Tackling.Attempt(
            in tackler, in carrier, ContactIntent.Tackle(), in manifold, default, TackleFixture.Dt, ref random);

        Assert.Equal(Vector3.Zero, result.TacklerDisplacementMeters);
    }

    [Fact]
    public void AggressiveAndConservativeStyles_ChangeExecutionAndForce()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(
            135f, 4f);
        int aggressiveEstablished = 0;
        int conservativeEstablished = 0;
        for (int seed = 1; seed <= 30; seed++)
        {
            var aggressiveRandom = new SplitMix64((ulong)seed);
            TackleResult aggressive = Tackling.Attempt(
                in tackler, in carrier, ContactIntent.Tackle(1f), in manifold, default, TackleFixture.Dt,
                ref aggressiveRandom);
            var conservativeRandom = new SplitMix64((ulong)seed);
            TackleResult conservative = Tackling.Attempt(
                in tackler, in carrier, ContactIntent.Tackle(-1f), in manifold, default, TackleFixture.Dt,
                ref conservativeRandom);
            if (aggressive.Outcome is TackleOutcome.Wrapped or TackleOutcome.DraggingCarrier or
                TackleOutcome.Completed)
            {
                aggressiveEstablished++;
            }

            if (conservative.Outcome is TackleOutcome.Wrapped or TackleOutcome.DraggingCarrier or
                TackleOutcome.Completed)
            {
                conservativeEstablished++;
            }
        }

        Assert.True(conservativeEstablished >= aggressiveEstablished,
            $"Conservative {conservativeEstablished} should not be less reliable than aggressive " +
            $"{aggressiveEstablished} on a poor angle.");
    }

    [Fact]
    public void GangTackle_AssistUsesCombinedGripFacts()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(0f, 6f);
        WrapState strongFirstWrap = TackleFixture.Wrap(
            TackleFixture.FirstTacklerSlot, TackleFixture.CarrierSlot, 0.90f);
        WrapState weakFirstWrap = TackleFixture.Wrap(
            TackleFixture.FirstTacklerSlot, TackleFixture.CarrierSlot, 0.10f);
        var strongRandom = new SplitMix64(4);
        var weakRandom = new SplitMix64(4);

        TackleResult strongAssist = Tackling.Attempt(
            in tackler, in carrier, ContactIntent.Tackle(), in manifold, in strongFirstWrap, TackleFixture.Dt,
            ref strongRandom);
        TackleResult weakAssist = Tackling.Attempt(
            in tackler, in carrier, ContactIntent.Tackle(), in manifold, in weakFirstWrap, TackleFixture.Dt,
            ref weakRandom);

        Assert.Equal(TackleOutcome.Assisted, strongAssist.Outcome);
        Assert.Equal(ContactStatus.Downed, strongAssist.CarrierStatus);
        Assert.Equal(ContactStatus.Wrapping, strongAssist.TacklerStatus);
        Assert.False(strongAssist.WrapEstablished);
        Assert.Equal(TackleOutcome.Assisted, weakAssist.Outcome);
        Assert.True(strongAssist.CarrierBalanceDelta < weakAssist.CarrierBalanceDelta,
            "The established grip did not increase the assist's balance damage.");
        Assert.Equal(SplitMix64.StateAfter(4, 1), strongRandom.State);
        Assert.Equal(SplitMix64.StateAfter(4, 1), weakRandom.State);
    }

    [Fact]
    public void ExistingOwnWrap_IsA_NoOp()
    {
        (ContactBody tackler, ContactBody carrier, ContactManifold manifold) = TackleFixture.Pair(0f, 3f);
        WrapState ownWrap = TackleFixture.Wrap();
        var random = new SplitMix64(9);

        TackleResult result = Tackling.Attempt(
            in tackler, in carrier, ContactIntent.Tackle(), in manifold, in ownWrap, TackleFixture.Dt,
            ref random);

        Assert.Equal(TackleOutcome.None, result.Outcome);
        Assert.Equal(TackleReason.WrapHeld, result.Reason);
        Assert.True(result.WrapEstablished);
        Assert.Equal(new SplitMix64(9).State, random.State);
    }

    private static void AssertValidResult(
        TackleResult result,
        in ContactBody tackler,
        in ContactBody carrier)
    {
        Assert.True(Enum.IsDefined(result.Outcome));
        Assert.True(Enum.IsDefined(result.Reason));
        Assert.True(Enum.IsDefined(result.TacklerStatus));
        Assert.True(Enum.IsDefined(result.CarrierStatus));
        Assert.True(float.IsFinite(result.TacklerBalanceDelta));
        Assert.True(float.IsFinite(result.CarrierBalanceDelta));
        Assert.InRange(result.TacklerBalanceDelta, -tackler.Balance, 1f - tackler.Balance);
        Assert.InRange(result.CarrierBalanceDelta, -carrier.Balance, 1f - carrier.Balance);
        Assert.True(float.IsFinite(result.CarrierDisplacementMeters.X));
        Assert.True(float.IsFinite(result.CarrierDisplacementMeters.Y));
        Assert.Equal(0f, result.CarrierDisplacementMeters.Z);
        Assert.InRange(result.CarrierDisplacementMeters.Length(), 0f, Tackling.MaximumCarrierDisplacementMeters);
        Assert.InRange(result.TacklerDisplacementMeters.Length(), 0f, Tackling.MaximumTacklerDisplacementMeters);
        if (result.Outcome == TackleOutcome.Completed || result.Outcome == TackleOutcome.Assisted)
        {
            Assert.Equal(ContactStatus.Downed, result.CarrierStatus);
        }
        else
        {
            Assert.NotEqual(ContactStatus.Downed, result.CarrierStatus);
        }
    }
}

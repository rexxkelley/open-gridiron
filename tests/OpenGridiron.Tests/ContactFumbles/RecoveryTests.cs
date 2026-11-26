// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactFumbles;

/// <summary>M3-06 deterministic loose-ball recovery arbitration, eligibility and draw accounting.</summary>
public sealed class RecoveryTests
{
    private const float Dt = FumbleCases.TickSeconds;

    [Fact]
    public void Recovery_OutsideReachIsIneligibleAndConsumesNoDraw()
    {
        RecoveryCandidate[] candidates =
        [
            FumbleCases.Candidate(1, 0f, 2f)
        ];
        ContactAttributes[] skills = [FumbleCases.EliteRecoverySkills];
        var random = new SplitMix64(1);

        RecoveryResolution resolution = Fumbles.Recovery(candidates, skills, Dt, ref random);

        Assert.False(resolution.Recovered);
        Assert.Equal(-1, resolution.WinnerSlot);
        Assert.Equal(1UL, random.State);
    }

    [Fact]
    public void Recovery_LowBalanceIsIneligibleAndConsumesNoDraw()
    {
        RecoveryCandidate[] candidates =
        [
            FumbleCases.Candidate(1, 0f, 0.5f, balance: Fumbles.MinimumRecoveryBalance - 0.01f)
        ];
        ContactAttributes[] skills = [FumbleCases.EliteRecoverySkills];
        var random = new SplitMix64(1);

        RecoveryResolution resolution = Fumbles.Recovery(candidates, skills, Dt, ref random);

        Assert.False(resolution.Recovered);
        Assert.Equal(1UL, random.State);
    }

    [Fact]
    public void Recovery_DownedCandidateIsExcludedWithoutADraw()
    {
        RecoveryCandidate[] candidates =
        [
            FumbleCases.Candidate(1, 0f, 0f, ContactStatus.Downed)
        ];
        ContactAttributes[] skills = [FumbleCases.EliteRecoverySkills];
        var random = new SplitMix64(1);

        RecoveryResolution resolution = Fumbles.Recovery(candidates, skills, Dt, ref random);

        Assert.False(resolution.Recovered);
        Assert.Equal(1UL, random.State);
    }

    [Fact]
    public void Recovery_DownedCandidateDoesNotConsumeTheHealthyCandidatesDraw()
    {
        RecoveryCandidate[] candidates =
        [
            FumbleCases.Candidate(5, 0.1f, 0f, ContactStatus.Downed, slot: 0),
            FumbleCases.Candidate(3, 0.2f, 0f, slot: 1)
        ];
        ContactAttributes[] skills =
        [
            FumbleCases.EliteRecoverySkills,
            FumbleCases.EliteRecoverySkills
        ];
        var random = new SplitMix64(1);

        RecoveryResolution resolution = Fumbles.Recovery(candidates, skills, Dt, ref random);

        Assert.True(resolution.Recovered);
        Assert.Equal(1, resolution.WinnerSlot);
        Assert.Equal(new PlayerId(3), resolution.Recoverer);
        Assert.Equal(SplitMix64.StateAfter(1, 1), random.State);
    }

    [Fact]
    public void Recovery_EarliestFractionWinsAndCallerOrderIsIgnored()
    {
        RecoveryCandidate early = FumbleCases.Candidate(5, 0.1f, 0f, slot: 0);
        RecoveryCandidate late = FumbleCases.Candidate(3, 0.4f, 0f, slot: 1);
        RecoveryCandidate[] callerOrder = [late, early];
        RecoveryCandidate[] sortedOrder = [early, late];
        ContactAttributes[] skills =
        [
            FumbleCases.EliteRecoverySkills,
            FumbleCases.EliteRecoverySkills
        ];
        var callerRandom = new SplitMix64(1);
        var sortedRandom = new SplitMix64(1);

        RecoveryResolution fromCallerOrder = Fumbles.Recovery(callerOrder, skills, Dt, ref callerRandom);
        RecoveryResolution fromSortedOrder = Fumbles.Recovery(sortedOrder, skills, Dt, ref sortedRandom);

        Assert.True(fromCallerOrder.Recovered);
        Assert.Equal(new PlayerId(5), fromCallerOrder.Recoverer);
        Assert.Equal(fromCallerOrder, fromSortedOrder);
        Assert.Equal(SplitMix64.StateAfter(1, 1), callerRandom.State);
        Assert.Equal(callerRandom.State, sortedRandom.State);
    }

    [Fact]
    public void Recovery_EqualFractionsBreakByAscendingPlayerId()
    {
        RecoveryCandidate[] callerOrder =
        [
            FumbleCases.Candidate(9, 0.2f, 0f, slot: 0),
            FumbleCases.Candidate(4, 0.2f, 0f, slot: 1)
        ];
        RecoveryCandidate[] sortedOrder = [callerOrder[1], callerOrder[0]];
        ContactAttributes[] skills =
        [
            FumbleCases.EliteRecoverySkills,
            FumbleCases.EliteRecoverySkills
        ];
        var callerRandom = new SplitMix64(2);
        var sortedRandom = new SplitMix64(2);

        RecoveryResolution fromCallerOrder = Fumbles.Recovery(callerOrder, skills, Dt, ref callerRandom);
        RecoveryResolution fromSortedOrder = Fumbles.Recovery(sortedOrder, skills, Dt, ref sortedRandom);

        Assert.True(fromCallerOrder.Recovered);
        Assert.Equal(1, fromCallerOrder.WinnerSlot);
        Assert.Equal(new PlayerId(4), fromCallerOrder.Recoverer);
        Assert.Equal(fromCallerOrder, fromSortedOrder);
        Assert.Equal(SplitMix64.StateAfter(2, 1), callerRandom.State);
    }

    [Fact]
    public void Recovery_FailedAttemptLeavesTheBallLooseAndConsumesOneDraw()
    {
        RecoveryCandidate[] candidates =
        [
            FumbleCases.Candidate(1, 1f, 0.85f, balance: Fumbles.MinimumRecoveryBalance)
        ];
        ContactAttributes[] skills = [FumbleCases.PoorRecoverySkills];
        var random = new SplitMix64(1);

        RecoveryResolution resolution = Fumbles.Recovery(candidates, skills, Dt, ref random);

        Assert.False(resolution.Recovered);
        Assert.Equal(-1, resolution.WinnerSlot);
        Assert.Equal(default, resolution.Recoverer);
        Assert.Equal(SplitMix64.StateAfter(1, 1), random.State);
    }

    [Fact]
    public void Recovery_FirstSuccessIsExclusiveAndLaterCandidatesAreNotEvaluated()
    {
        RecoveryCandidate[] candidates =
        [
            FumbleCases.Candidate(5, 0.1f, 0.85f, balance: Fumbles.MinimumRecoveryBalance, slot: 0),
            FumbleCases.Candidate(6, 0.2f, 0f, slot: 1),
            FumbleCases.Candidate(7, 0.3f, 0f, slot: 2)
        ];
        ContactAttributes[] skills =
        [
            FumbleCases.PoorRecoverySkills,
            FumbleCases.EliteRecoverySkills,
            FumbleCases.EliteRecoverySkills
        ];
        var random = new SplitMix64(1);

        RecoveryResolution resolution = Fumbles.Recovery(candidates, skills, Dt, ref random);

        Assert.True(resolution.Recovered);
        Assert.Equal(1, resolution.WinnerSlot);
        Assert.Equal(new PlayerId(6), resolution.Recoverer);
        Assert.Equal(SplitMix64.StateAfter(1, 2), random.State);
    }

    [Fact]
    public void Recovery_AllEvaluatedCandidatesFailConsumesOneDrawEach()
    {
        RecoveryCandidate[] candidates =
        [
            FumbleCases.Candidate(1, 0.1f, 0.85f, balance: Fumbles.MinimumRecoveryBalance, slot: 0),
            FumbleCases.Candidate(2, 0.2f, 0.85f, balance: Fumbles.MinimumRecoveryBalance, slot: 1),
            FumbleCases.Candidate(3, 0.3f, 0.85f, balance: Fumbles.MinimumRecoveryBalance, slot: 2)
        ];
        ContactAttributes[] skills =
        [
            FumbleCases.PoorRecoverySkills,
            FumbleCases.PoorRecoverySkills,
            FumbleCases.PoorRecoverySkills
        ];
        var random = new SplitMix64(1);

        RecoveryResolution resolution = Fumbles.Recovery(candidates, skills, Dt, ref random);

        Assert.False(resolution.Recovered);
        Assert.Equal(SplitMix64.StateAfter(1, 3), random.State);
    }

    [Fact]
    public void Recovery_AnticipationExtendsTheEffectiveReachEnvelope()
    {
        RecoveryCandidate[] candidates =
        [
            FumbleCases.Candidate(1, 0f, 0.9f)
        ];
        ContactAttributes[] noAnticipation =
        [
            ContactProfiles.RunningBack with
            {
                Anticipation = 0f,
                ContactStability = 1f,
                TackleReachMeters = 1f
            }
        ];
        ContactAttributes[] fullAnticipation =
        [
            ContactProfiles.RunningBack with
            {
                Anticipation = 1f,
                ContactStability = 1f,
                TackleReachMeters = 1f
            }
        ];
        var filteredRandom = new SplitMix64(1);
        var evaluatedRandom = new SplitMix64(1);

        RecoveryResolution filtered = Fumbles.Recovery(candidates, noAnticipation, Dt, ref filteredRandom);
        RecoveryResolution evaluated = Fumbles.Recovery(candidates, fullAnticipation, Dt, ref evaluatedRandom);

        Assert.False(filtered.Recovered);
        Assert.Equal(1UL, filteredRandom.State);
        Assert.Equal(SplitMix64.StateAfter(1, 1), evaluatedRandom.State);
    }

    [Fact]
    public void Recovery_NoCandidatesConsumesNoDraw()
    {
        var random = new SplitMix64(1);

        RecoveryResolution resolution = Fumbles.Recovery(
            ReadOnlySpan<RecoveryCandidate>.Empty,
            ReadOnlySpan<ContactAttributes>.Empty,
            Dt,
            ref random);

        Assert.False(resolution.Recovered);
        Assert.Equal(1UL, random.State);
    }

    [Fact]
    public void Recovery_IsDeterministicForTheSameSeedAndInputs()
    {
        RecoveryCandidate[] candidates =
        [
            FumbleCases.Candidate(4, 0.1f, 0.2f, balance: 0.6f, slot: 0),
            FumbleCases.Candidate(2, 0.3f, 0.5f, balance: 0.9f, slot: 1),
            FumbleCases.Candidate(8, 0.3f, 0.1f, balance: 0.8f, slot: 2)
        ];
        ContactAttributes[] skills =
        [
            ContactProfiles.WideReceiver,
            ContactProfiles.RunningBack,
            FumbleCases.EliteRecoverySkills
        ];
        var firstRandom = new SplitMix64(7);
        var secondRandom = new SplitMix64(7);

        RecoveryResolution first = Fumbles.Recovery(candidates, skills, Dt, ref firstRandom);
        RecoveryResolution second = Fumbles.Recovery(candidates, skills, Dt, ref secondRandom);

        Assert.Equal(first, second);
        Assert.Equal(firstRandom.State, secondRandom.State);
    }

    [Fact]
    public void Recovery_ResolutionCanOnlyNameOneCandidate()
    {
        RecoveryCandidate[] candidates =
        [
            FumbleCases.Candidate(1, 0f, 0f, slot: 0),
            FumbleCases.Candidate(2, 0f, 0f, slot: 1),
            FumbleCases.Candidate(3, 0f, 0f, slot: 2)
        ];
        ContactAttributes[] skills =
        [
            FumbleCases.EliteRecoverySkills,
            FumbleCases.EliteRecoverySkills,
            FumbleCases.EliteRecoverySkills
        ];
        var random = new SplitMix64(1);

        RecoveryResolution resolution = Fumbles.Recovery(candidates, skills, Dt, ref random);

        Assert.True(resolution.Recovered);
        Assert.Equal(0, resolution.WinnerSlot);
        Assert.Equal(new PlayerId(1), resolution.Recoverer);
        Assert.Equal(SplitMix64.StateAfter(1, 1), random.State);
        Assert.Single(candidates, candidate => candidate.Slot == resolution.WinnerSlot);
    }

    [Fact]
    public void Recovery_RejectsInvalidInputs()
    {
        RecoveryCandidate[] candidates = [FumbleCases.Candidate(1, 0f, 0f)];
        ContactAttributes[] skills = [FumbleCases.EliteRecoverySkills];
        ContactAttributes[] pairSkills =
        [
            FumbleCases.EliteRecoverySkills,
            FumbleCases.EliteRecoverySkills
        ];
        var random = new SplitMix64(1);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => Fumbles.Recovery(candidates, skills, -Dt, ref random));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Fumbles.Recovery(candidates, skills, 0f, ref random));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Fumbles.Recovery(candidates, skills, float.NaN, ref random));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Fumbles.Recovery(
                candidates, skills, Fumbles.MaximumRecoveryStepSeconds + 0.01f, ref random));
        Assert.Throws<ArgumentException>(
            () => Fumbles.Recovery(candidates, ReadOnlySpan<ContactAttributes>.Empty, Dt, ref random));

        RecoveryCandidate[] unknownStatus =
        [
            FumbleCases.Candidate(1, 0f, 0f, (ContactStatus)99)
        ];
        Assert.Throws<ArgumentException>(
            () => Fumbles.Recovery(unknownStatus, skills, Dt, ref random));

        RecoveryCandidate[] badFraction = [FumbleCases.Candidate(1, float.NaN, 0f)];
        Assert.Throws<ArgumentException>(
            () => Fumbles.Recovery(badFraction, skills, Dt, ref random));

        RecoveryCandidate[] negativeReach = [FumbleCases.Candidate(1, 0f, -0.1f)];
        Assert.Throws<ArgumentException>(
            () => Fumbles.Recovery(negativeReach, skills, Dt, ref random));

        RecoveryCandidate[] badBalance = [FumbleCases.Candidate(1, 0f, 0f, balance: 1.1f)];
        Assert.Throws<ArgumentException>(
            () => Fumbles.Recovery(badBalance, skills, Dt, ref random));

        RecoveryCandidate[] duplicatePlayers =
        [
            FumbleCases.Candidate(1, 0f, 0f, slot: 0),
            FumbleCases.Candidate(1, 0.2f, 0f, slot: 1)
        ];
        Assert.Throws<ArgumentException>(
            () => Fumbles.Recovery(duplicatePlayers, pairSkills, Dt, ref random));

        RecoveryCandidate[] duplicateSlots =
        [
            FumbleCases.Candidate(1, 0f, 0f, slot: 0),
            FumbleCases.Candidate(2, 0.2f, 0f, slot: 0)
        ];
        Assert.Throws<ArgumentException>(
            () => Fumbles.Recovery(duplicateSlots, pairSkills, Dt, ref random));

        ContactAttributes[] invalidSkills =
        [
            ContactProfiles.RunningBack with { Strength = 2f }
        ];
        Assert.Throws<ArgumentOutOfRangeException>(
            () => Fumbles.Recovery(candidates, invalidSkills, Dt, ref random));

        ContactAttributes[] nullSkills = [null!];
        Assert.Throws<ArgumentException>(
            () => Fumbles.Recovery(candidates, nullSkills, Dt, ref random));
    }
}

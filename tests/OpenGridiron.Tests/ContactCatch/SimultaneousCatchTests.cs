// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.ContactCatch;

/// <summary>
/// D-044 fix 5 &amp; D-058(e): a full-field simultaneous catch partitions a single uniform draw across the
/// independent joint outcomes of the scaled receiver and defender chances. Ties go to the offense, both clean
/// and simultaneous catches remain distinct, and the interception rate is monotonic (non-increasing as receiver
/// proximity, timing, or quality advantage grows).
/// </summary>
public sealed class SimultaneousCatchTests
{
    private static readonly Vector3 BallVelocity = new(12f, 0f, 0f);

    // Sure hands at quality 1 give a raw chance of 0.98: a contested receiver gets half (0.49) and a defender
    // 1.25x capped at 0.72.
    private const float ReceiverChance = 0.98f * 0.50f;
    private const float DefenderChance = 0.72f;
    private const float SimultaneousCutoff = ReceiverChance * DefenderChance;
    private const float InterceptionStart = 1f - DefenderChance * (1f - ReceiverChance);

    [Fact]
    public void DefenderFirstAtTheSameFractionUsesTheScaledReceiverChanceAndOneDraw()
    {
        int simultaneous = 0;
        int cleanCatches = 0;
        int interceptions = 0;
        for (ulong seed = 0; seed < 200; seed++)
        {
            // The defender is nearer the ball, so he sorts first at the shared fraction.
            ContestResolution resolution = Resolve(seed, defenderDistance: 0.1f, receiverDistance: 0.3f,
                out double roll, out ulong state);

            Assert.Equal(SplitMix64.StateAfter(seed, 1), state);
            if (roll < SimultaneousCutoff)
            {
                simultaneous++;
                Assert.True(resolution.Simultaneous, $"seed {seed} roll {roll}");
                Assert.Equal(ContestOutcome.ContestedCatch, resolution.Outcome);
                Assert.Equal(new PlayerId(3), resolution.Winner);
            }
            else if (roll < ReceiverChance)
            {
                cleanCatches++;
                Assert.False(resolution.Simultaneous, $"seed {seed} roll {roll}");
                Assert.Equal(ContestOutcome.ContestedCatch, resolution.Outcome);
                Assert.Equal(new PlayerId(3), resolution.Winner);
            }
            else if (roll >= InterceptionStart)
            {
                interceptions++;
                Assert.False(resolution.Simultaneous, $"seed {seed} roll {roll}");
                Assert.Equal(ContestOutcome.Interception, resolution.Outcome);
                Assert.Equal(new PlayerId(14), resolution.Winner);
            }
        }

        Assert.True(simultaneous > 0 && cleanCatches > 0 && interceptions > 0);
    }

    [Fact]
    public void ReceiverFirstAtTheSameFractionSeparatesSimultaneousFromCleanCatchAndUsesOneDraw()
    {
        int simultaneous = 0;
        int cleanCatches = 0;
        int interceptions = 0;
        for (ulong seed = 0; seed < 200; seed++)
        {
            ContestResolution recFirst = Resolve(seed, defenderDistance: 0.3f, receiverDistance: 0.1f,
                out double roll, out ulong state);
            ContestResolution defFirst = Resolve(seed, defenderDistance: 0.1f, receiverDistance: 0.3f,
                out _, out _);

            Assert.Equal(SplitMix64.StateAfter(seed, 1), state);
            Assert.Equal(defFirst.Outcome, recFirst.Outcome);
            Assert.Equal(defFirst.Winner, recFirst.Winner);
            Assert.Equal(defFirst.Simultaneous, recFirst.Simultaneous);

            if (roll < SimultaneousCutoff)
            {
                simultaneous++;
                Assert.True(recFirst.Simultaneous, $"seed {seed} roll {roll}");
                Assert.Equal(new PlayerId(3), recFirst.Winner);
            }
            else if (roll < ReceiverChance)
            {
                cleanCatches++;
                Assert.False(recFirst.Simultaneous, $"seed {seed} roll {roll}");
                Assert.Equal(new PlayerId(3), recFirst.Winner);
            }
            else if (roll >= InterceptionStart)
            {
                interceptions++;
                Assert.False(recFirst.Simultaneous, $"seed {seed} roll {roll}");
                Assert.Equal(ContestOutcome.Interception, recFirst.Outcome);
            }
        }

        Assert.True(simultaneous > 0 && cleanCatches > 0 && interceptions > 0);
    }

    [Fact]
    public void InterceptionRateIsNonIncreasingAsReceiverAdvantageGrows()
    {
        // D-058(e): sweeping from defender-closer to receiver-closer across the shared-fraction tie must never
        // raise the interception rate, and raising the receiver's quality must never raise the interception rate.
        (float ReceiverDistance, float DefenderDistance, float ReceiverQuality, float DefenderQuality)[] distanceSweep =
        [
            (0.45f, 0.05f, 0.70f, 1.00f),
            (0.30f, 0.10f, 0.80f, 0.95f),
            (0.20f, 0.20f, 0.90f, 0.90f),
            (0.10f, 0.30f, 0.95f, 0.80f),
            (0.05f, 0.45f, 1.00f, 0.70f),
        ];

        const int seeds = 1000;
        int previousInterceptions = int.MaxValue;
        foreach ((float rDist, float dDist, float rQual, float dQual) in distanceSweep)
        {
            int interceptions = 0;
            for (ulong seed = 0; seed < seeds; seed++)
            {
                ContestResolution resolution = Resolve(seed, dDist, rDist, out _, out _,
                    receiverQuality: rQual, defenderQuality: dQual);
                if (resolution.Outcome == ContestOutcome.Interception)
                {
                    interceptions++;
                }
            }

            Assert.True(interceptions <= previousInterceptions,
                $"INT count increased from {previousInterceptions} to {interceptions} as receiver advantage grew (rDist={rDist}, dDist={dDist}, rQual={rQual}, dQual={dQual})");
            previousInterceptions = interceptions;
        }

        // Pure proximity sweep at identical quality (reproduces NF-3's 23.0% -> 36.7% inversion):
        int defCloserInts = 0;
        int tieInts = 0;
        int recCloserInts = 0;
        for (ulong seed = 0; seed < seeds; seed++)
        {
            if (Resolve(seed, defenderDistance: 0.1f, receiverDistance: 0.3f, out _, out _).Outcome == ContestOutcome.Interception)
            {
                defCloserInts++;
            }

            if (Resolve(seed, defenderDistance: 0.2f, receiverDistance: 0.2f, out _, out _).Outcome == ContestOutcome.Interception)
            {
                tieInts++;
            }

            if (Resolve(seed, defenderDistance: 0.3f, receiverDistance: 0.1f, out _, out _).Outcome == ContestOutcome.Interception)
            {
                recCloserInts++;
            }
        }

        Assert.True(recCloserInts <= tieInts && tieInts <= defCloserInts,
            $"closer receiver must never raise INT count (receiver-closer={recCloserInts}, tie={tieInts}, defender-closer={defCloserInts})");

        // Timing sweep: defender strictly earlier -> simultaneous -> receiver strictly earlier.
        int defEarlierInts = 0;
        int simultaneousInts = 0;
        int recEarlierInts = 0;
        for (ulong seed = 0; seed < seeds; seed++)
        {
            if (Resolve(seed, 0.2f, 0.2f, out _, out _, receiverFraction: 0.52f, defenderFraction: 0.48f).Outcome == ContestOutcome.Interception)
            {
                defEarlierInts++;
            }

            if (Resolve(seed, 0.2f, 0.2f, out _, out _, receiverFraction: 0.50f, defenderFraction: 0.50f).Outcome == ContestOutcome.Interception)
            {
                simultaneousInts++;
            }

            if (Resolve(seed, 0.2f, 0.2f, out _, out _, receiverFraction: 0.48f, defenderFraction: 0.52f).Outcome == ContestOutcome.Interception)
            {
                recEarlierInts++;
            }
        }

        Assert.True(defEarlierInts >= simultaneousInts,
            $"simultaneous arrival must not have higher INT rate than defender-first (defEarlier={defEarlierInts}, simultaneous={simultaneousInts})");
        Assert.True(Math.Abs(simultaneousInts - recEarlierInts) <= 45,
            $"simultaneous and receiver-earlier INT rates should match up to sampling variance (simultaneous={simultaneousInts}, recEarlier={recEarlierInts})");
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public void MovingAnyReceiverCloserCannotIncreaseSimultaneousInterceptions(bool includeWeakReceiver, int movingSlot)
    {
        ContactBody receiver = ContestScenario.Receiver(0, new PlayerId(3), Vector3.Zero, BallVelocity);
        ContactBody weakReceiver = ContestScenario.Receiver(1, new PlayerId(4), Vector3.Zero, BallVelocity);
        ContactBody defender = ContestScenario.Defender(2, new PlayerId(14), Vector3.Zero);
        ContactBody[] participants = [receiver, weakReceiver, defender];
        CatchAttributes[] skills = [ContestScenario.SureHands, new(Hands: 0.2f, Tracking: 1f), ContestScenario.SureHands];
        CatchCandidate[] candidates =
        [
            new(0, receiver.Player, Opportunity(0.10f), Defender: false),
            new(1, weakReceiver.Player, Opportunity(0.30f), Defender: false),
            new(2, defender.Player, Opportunity(0.20f), Defender: true)
        ];
        BallSnapshot ball = ContestScenario.Ball(Vector3.Zero, BallVelocity);
        int far = CountInterceptions(0.30f);
        int near = CountInterceptions(0.05f);
        Assert.True(near <= far, $"Receiver {movingSlot} moving closer increased interceptions from {far} to {near}.");

        int CountInterceptions(float distance)
        {
            CatchCandidate[] contest = (CatchCandidate[])candidates.Clone();
            contest[movingSlot] = contest[movingSlot] with { Opportunity = Opportunity(distance) };
            if (!includeWeakReceiver)
            {
                contest = [contest[0], contest[2]];
            }

            int interceptions = 0;
            for (ulong seed = 0; seed < 1000; seed++)
            {
                var random = new SplitMix64(seed);
                ContestResolution result = ContestedCatching.Resolve(contest, participants, skills, ball,
                    [false, false, false], ref random, simultaneousCatchToOffense: true, fullFieldContest: true);
                if (result.Outcome == ContestOutcome.Interception)
                {
                    interceptions++;
                }
            }

            return interceptions;
        }
    }

    private static ContestResolution Resolve(ulong seed, float defenderDistance, float receiverDistance,
        out double roll, out ulong state, float receiverQuality = 1f, float defenderQuality = 1f,
        float receiverFraction = 0.5f, float defenderFraction = 0.5f)
    {
        ContactBody receiver = ContestScenario.Receiver(0, new PlayerId(3), Vector3.Zero, BallVelocity);
        ContactBody defender = ContestScenario.Defender(1, new PlayerId(14), new Vector3(0.2f, 0f, 0f));
        ContactBody[] participants = [receiver, defender];
        CatchAttributes[] skills = [ContestScenario.SureHands, ContestScenario.SureHands];
        CatchCandidate[] candidates =
        [
            new(0, receiver.Player, Opportunity(receiverDistance, receiverQuality, receiverFraction), Defender: false),
            new(1, defender.Player, Opportunity(defenderDistance, defenderQuality, defenderFraction), Defender: true)
        ];

        roll = new SplitMix64(seed).NextUnitInterval();
        var random = new SplitMix64(seed);
        ContestResolution resolution = ContestedCatching.Resolve(candidates, participants, skills,
            ContestScenario.Ball(Vector3.Zero, BallVelocity), [false, false], ref random,
            simultaneousCatchToOffense: true, fullFieldContest: true);
        state = random.State;
        return resolution;
    }

    private static CatchOpportunity Opportunity(float distance, float quality = 1f, float fraction = 0.5f) =>
        new(true, fraction, quality, CatchKind.Standing, CatchReason.None, distance);
}

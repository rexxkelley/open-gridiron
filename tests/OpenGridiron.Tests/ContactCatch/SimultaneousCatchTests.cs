// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.ContactCatch;

/// <summary>
/// D-044 fix 5: a full-field simultaneous catch scores the opposing candidate with the same scaled chance the
/// main path uses and with the same single draw, so a contest still consumes exactly one draw per candidate.
/// Candidates are ordered by (fraction, distance, player id); both orders are pinned here.
/// </summary>
public sealed class SimultaneousCatchTests
{
    private static readonly Vector3 BallVelocity = new(12f, 0f, 0f);

    // Sure hands at quality 1 give a raw chance of 0.98: a contested receiver gets half (0.49) and a defender
    // 1.25x capped at 0.72.
    private const float ReceiverChance = 0.98f * 0.50f;
    private const float DefenderChance = 0.72f;

    [Fact]
    public void DefenderFirstAtTheSameFractionUsesTheScaledReceiverChanceAndOneDraw()
    {
        int simultaneous = 0;
        int interceptions = 0;
        for (ulong seed = 0; seed < 200; seed++)
        {
            // The defender is nearer the ball, so he sorts first at the shared fraction.
            ContestResolution resolution = Resolve(seed, defenderDistance: 0.1f, receiverDistance: 0.3f,
                out double roll, out ulong state);

            if (roll < ReceiverChance)
            {
                simultaneous++;
                Assert.True(resolution.Simultaneous, $"seed {seed} roll {roll}");
                Assert.Equal(ContestOutcome.ContestedCatch, resolution.Outcome);
                Assert.Equal(new PlayerId(3), resolution.Winner);
                Assert.Equal(SplitMix64.StateAfter(seed, 1), state);
            }
            else if (roll < DefenderChance)
            {
                interceptions++;
                Assert.False(resolution.Simultaneous, $"seed {seed} roll {roll}");
                Assert.Equal(ContestOutcome.Interception, resolution.Outcome);
                Assert.Equal(new PlayerId(14), resolution.Winner);
                Assert.Equal(SplitMix64.StateAfter(seed, 1), state);
            }
        }

        Assert.True(simultaneous > 0 && interceptions > 0);
    }

    [Fact]
    public void ReceiverFirstAtTheSameFractionIsSimultaneousWheneverHeCatches()
    {
        for (ulong seed = 0; seed < 200; seed++)
        {
            ContestResolution resolution = Resolve(seed, defenderDistance: 0.3f, receiverDistance: 0.1f,
                out double roll, out ulong state);
            if (roll < ReceiverChance)
            {
                // The defender's scaled chance (0.72) exceeds the receiver's, so the shared roll catches for both.
                Assert.True(resolution.Simultaneous, $"seed {seed} roll {roll}");
                Assert.Equal(new PlayerId(3), resolution.Winner);
                Assert.Equal(SplitMix64.StateAfter(seed, 1), state);
            }
            else
            {
                Assert.False(resolution.Simultaneous, $"seed {seed} roll {roll}");
            }
        }
    }

    private static ContestResolution Resolve(ulong seed, float defenderDistance, float receiverDistance,
        out double roll, out ulong state)
    {
        ContactBody receiver = ContestScenario.Receiver(0, new PlayerId(3), Vector3.Zero, BallVelocity);
        ContactBody defender = ContestScenario.Defender(1, new PlayerId(14), new Vector3(0.2f, 0f, 0f));
        ContactBody[] participants = [receiver, defender];
        CatchAttributes[] skills = [ContestScenario.SureHands, ContestScenario.SureHands];
        CatchCandidate[] candidates =
        [
            new(0, receiver.Player, Opportunity(receiverDistance), Defender: false),
            new(1, defender.Player, Opportunity(defenderDistance), Defender: true)
        ];

        roll = new SplitMix64(seed).NextUnitInterval();
        var random = new SplitMix64(seed);
        ContestResolution resolution = ContestedCatching.Resolve(candidates, participants, skills,
            ContestScenario.Ball(Vector3.Zero, BallVelocity), [false, false], ref random,
            simultaneousCatchToOffense: true, fullFieldContest: true);
        state = random.State;
        return resolution;
    }

    private static CatchOpportunity Opportunity(float distance) =>
        new(true, 0.5f, 1f, CatchKind.Standing, CatchReason.None, distance);
}

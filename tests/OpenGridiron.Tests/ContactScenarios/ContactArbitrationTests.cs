// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactScenarios;

/// <summary>
/// Proofs over the frozen M3 arbitration and ordering policy. Every test uses frozen records directly; none
/// calls a production contact subsystem. Seeded draws use the pinned <see cref="SplitMix64"/> stream.
/// </summary>
public sealed class ContactArbitrationTests
{
    [Fact]
    public void ManifoldOrderUsesFractionThenFirstThenSecondSlot()
    {
        ContactManifold[] manifolds =
        [
            Manifold(0.4f, 4, 5),
            Manifold(0.1f, 3, 7),
            Manifold(0.1f, 2, 9),
            Manifold(0.1f, 3, 4),
            Manifold(0.25f, 1, 2)
        ];

        ContactManifold[] ordered = ContactScenario.CanonicalManifolds(manifolds);
        (float Fraction, int First, int Second)[] expected =
        [
            (0.1f, 2, 9),
            (0.1f, 3, 4),
            (0.1f, 3, 7),
            (0.25f, 1, 2),
            (0.4f, 4, 5)
        ];
        Assert.Equal(expected.Length, ordered.Length);
        for (int index = 0; index < ordered.Length; index++)
        {
            Assert.Equal(expected[index].Fraction, ordered[index].Fraction);
            Assert.Equal(expected[index].First, ordered[index].FirstSlot);
            Assert.Equal(expected[index].Second, ordered[index].SecondSlot);
        }
    }

    [Fact]
    public void ManifoldOrderIgnoresNormalOverlapAndClosingSpeed()
    {
        ContactManifold first = new(1, 2, 0.5f, Vector2.UnitX, 0.01f, 1f);
        ContactManifold second = new(1, 2, 0.5f, Vector2.UnitY, 0.09f, 7f);
        ContactManifold third = new(1, 2, 0.5f, -Vector2.UnitX, 0.04f, 3f);
        Assert.Equal(0, ContactScenario.CompareManifolds(first, second));
        Assert.Equal(0, ContactScenario.CompareManifolds(second, third));
        Assert.NotEqual(first, second);

        ContactManifold[] ordered = ContactScenario.CanonicalManifolds([first, second, third]);
        Assert.Equal(3, ordered.Length);
        Assert.Contains(first, ordered);
        Assert.Contains(second, ordered);
        Assert.Contains(third, ordered);
    }

    [Fact]
    public void ManifoldOrderIsIndependentOfCollectionOrderAndRepeatedWithSameSeed()
    {
        ContactManifold[] manifolds =
        [
            Manifold(0.3f, 5, 6),
            Manifold(0f, 1, 2),
            Manifold(0.3f, 5, 7),
            Manifold(0.1f, 2, 3),
            Manifold(0.3f, 4, 9),
            Manifold(0.1f, 2, 4),
            Manifold(0.6f, 8, 9),
            Manifold(0.1f, 1, 9),
            Manifold(0.3f, 4, 8),
            Manifold(0.6f, 7, 8),
            Manifold(0.9f, 3, 6),
            Manifold(0.6f, 8, 10)
        ];
        ContactManifold[] expected = ContactScenario.CanonicalManifolds(manifolds);
        Assert.Equal<ContactManifold>(expected, ContactScenario.CanonicalManifolds(manifolds.Reverse()));

        for (int repetition = 0; repetition < 50; repetition++)
        {
            var random = new SplitMix64(0x51A7UL);
            ContactManifold[] shuffled = manifolds.ToArray();
            Shuffle(shuffled, ref random);
            Assert.Equal<ContactManifold>(expected, ContactScenario.CanonicalManifolds(shuffled));
        }
    }

    [Fact]
    public void ContestCandidatesOrderByFractionThenDistanceThenPlayerId()
    {
        CatchCandidate[] candidates =
        [
            ContactScenario.CatchCandidate(9, playerId: 5, fraction: 0.2f, distance: 0.6f, defender: true),
            ContactScenario.CatchCandidate(1, playerId: 4, fraction: 0.2f, distance: 0.5f, defender: false),
            ContactScenario.CatchCandidate(7, playerId: 3, fraction: 0.2f, distance: 0.5f, defender: true),
            ContactScenario.CatchCandidate(4, playerId: 2, fraction: 0.1f, distance: 0.9f, defender: false)
        ];

        CatchCandidate[] ordered = ContactScenario.CanonicalCatchCandidates(candidates);
        int[] expectedPlayers = [2, 3, 4, 5];
        Assert.Equal(expectedPlayers.Length, ordered.Length);
        for (int index = 0; index < ordered.Length; index++)
        {
            Assert.Equal(expectedPlayers[index], ordered[index].Player.Value);
        }

        Assert.Equal(0, ContactScenario.CompareCatchCandidates(
            ContactScenario.CatchCandidate(1, 8, 0.4f, 0.4f, defender: false, quality: 0.1f),
            ContactScenario.CatchCandidate(99, 8, 0.4f, 0.4f, defender: true, quality: 0.9f)));
    }

    [Fact]
    public void ContestOrderDoesNotPreferATeamOrEligibilityFlag()
    {
        CatchCandidate defender = ContactScenario.CatchCandidate(1, playerId: 2, 0.5f, 0.3f, defender: true);
        CatchCandidate receiver = ContactScenario.CatchCandidate(2, playerId: 3, 0.5f, 0.3f, defender: false);
        Assert.True(ContactScenario.CompareCatchCandidates(defender, receiver) < 0,
            "Equal fraction and distance must resolve by player ID with no team priority.");
        Assert.True(ContactScenario.CompareCatchCandidates(receiver, defender) > 0);
    }

    [Fact]
    public void ContestArbitrationConsumesOneDrawPerEvaluatedCandidateAndStopsAtFirstSuccess()
    {
        CatchCandidate[] candidates =
        [
            ContactScenario.CatchCandidate(0, playerId: 5, fraction: 0.1f, distance: 0.3f, defender: true),
            ContactScenario.CatchCandidate(1, playerId: 3, fraction: 0.2f, distance: 0.3f, defender: false),
            ContactScenario.CatchCandidate(2, playerId: 2, fraction: 0.3f, distance: 0.3f, defender: false)
        ];
        var success = new Dictionary<int, double> { [5] = 0, [3] = 0, [2] = 1 };
        const ulong seed = 0x00C0A7UL;
        var random = new SplitMix64(seed);
        ContestResolution resolution = ResolveContest(candidates, ref random, candidate => success[candidate.Player.Value],
            deflectors: null, out int evaluated);

        Assert.Equal(3, evaluated);
        Assert.Equal(2, resolution.Winner.Value);
        Assert.Equal(ContestOutcome.ContestedCatch, resolution.Outcome);
        Assert.Equal(SplitMix64.StateAfter(seed, 3), random.State);
        Assert.Single(candidates, candidate => candidate.Player == resolution.Winner);
    }

    [Fact]
    public void ContestArbitrationIsDeterministicForRepeatedEvaluationWithSameSeed()
    {
        CatchCandidate[] candidates =
        [
            ContactScenario.CatchCandidate(0, playerId: 2, fraction: 0.1f, distance: 0.2f, defender: true),
            ContactScenario.CatchCandidate(1, playerId: 3, fraction: 0.1f, distance: 0.2f, defender: false),
            ContactScenario.CatchCandidate(2, playerId: 4, fraction: 0.2f, distance: 0.4f, defender: false),
            ContactScenario.CatchCandidate(3, playerId: 5, fraction: 0.3f, distance: 0.6f, defender: true)
        ];
        const ulong seed = 0xB16B00B5UL;
        var random = new SplitMix64(seed);
        ContestResolution expected = ResolveContest(candidates, ref random, static _ => 0.5, null, out int expectedDraws);

        for (int repetition = 0; repetition < 100; repetition++)
        {
            var repeated = new SplitMix64(seed);
            ContestResolution actual = ResolveContest(candidates, ref repeated, static _ => 0.5, null, out int draws);
            Assert.Equal(expected, actual);
            Assert.Equal(expectedDraws, draws);
            Assert.Equal(random.State, repeated.State);
        }
    }

    [Fact]
    public void ContestArbitrationCommitsAtMostOneWinner()
    {
        CatchCandidate[] allSucceed =
        [
            ContactScenario.CatchCandidate(0, playerId: 4, fraction: 0.2f, distance: 0.2f, defender: true),
            ContactScenario.CatchCandidate(1, playerId: 2, fraction: 0.1f, distance: 0.2f, defender: false)
        ];
        var random = new SplitMix64(7);
        ContestResolution winner = ResolveContest(allSucceed, ref random, static _ => 1, null, out int evaluated);
        Assert.Equal(2, winner.Winner.Value);
        Assert.Equal(1, evaluated);
        Assert.Equal(SplitMix64.StateAfter(7, 1), random.State);

        CatchCandidate[] allFail =
        [
            ContactScenario.CatchCandidate(0, playerId: 2, fraction: 0.1f, distance: 0.2f, defender: false),
            ContactScenario.CatchCandidate(1, playerId: 3, fraction: 0.2f, distance: 0.2f, defender: true)
        ];
        random = new SplitMix64(7);
        ContestResolution dropped = ResolveContest(allFail, ref random, static _ => 0, null, out evaluated);
        Assert.Equal(ContestOutcome.DroppedContest, dropped.Outcome);
        Assert.Equal(0, dropped.Winner.Value);
        Assert.Null(dropped.Deflector);
        Assert.Equal(2, evaluated);
    }

    [Fact]
    public void DeflectionStopsLaterContestCandidatesWithoutDeclaringAWinner()
    {
        CatchCandidate[] candidates =
        [
            ContactScenario.CatchCandidate(0, playerId: 2, fraction: 0.1f, distance: 0.2f, defender: true),
            ContactScenario.CatchCandidate(1, playerId: 3, fraction: 0.2f, distance: 0.2f, defender: false),
            ContactScenario.CatchCandidate(2, playerId: 4, fraction: 0.3f, distance: 0.2f, defender: false)
        ];
        var random = new SplitMix64(0xDEF1EC7UL);
        ContestResolution resolution = ResolveContest(
            candidates, ref random, static _ => 0, deflectors: new HashSet<int> { 2 }, out int evaluated);

        Assert.Equal(ContestOutcome.PassDeflected, resolution.Outcome);
        Assert.Equal(0, resolution.Winner.Value);
        Assert.Equal(2, resolution.Deflector?.Value);
        Assert.Equal(1, evaluated);
        Assert.Equal(SplitMix64.StateAfter(0xDEF1EC7UL, 1), random.State);
    }

    [Fact]
    public void RecoveryOrderUsesFractionThenPlayerId()
    {
        RecoveryCandidate[] candidates =
        [
            ContactScenario.RecoveryCandidate(9, playerId: 6, fraction: 0.3f),
            ContactScenario.RecoveryCandidate(0, playerId: 2, fraction: 0.3f, reachMeters: 0.3f),
            ContactScenario.RecoveryCandidate(4, playerId: 5, fraction: 0.1f),
            ContactScenario.RecoveryCandidate(7, playerId: 3, fraction: 0.3f, status: ContactStatus.Stumbled, balance: 0.2f)
        ];

        RecoveryCandidate[] ordered = ContactScenario.CanonicalRecoveryCandidates(candidates);
        int[] expectedPlayers = [5, 2, 3, 6];
        for (int index = 0; index < ordered.Length; index++)
        {
            Assert.Equal(expectedPlayers[index], ordered[index].Player.Value);
        }

        Assert.Equal(0, ContactScenario.CompareRecoveryCandidates(
            ContactScenario.RecoveryCandidate(1, 7, 0.4f, 0.2f, ContactStatus.Open, 1f),
            ContactScenario.RecoveryCandidate(99, 7, 0.4f, 1.2f, ContactStatus.Downed, 0f)));
    }

    [Fact]
    public void RecoveryArbitrationCommitsExactlyOneRecovererAndIsSeedDeterministic()
    {
        RecoveryCandidate[] candidates =
        [
            ContactScenario.RecoveryCandidate(3, 7, 0.4f),
            ContactScenario.RecoveryCandidate(0, 2, 0.2f),
            ContactScenario.RecoveryCandidate(1, 3, 0.3f)
        ];
        const ulong seed = 0x9EC0AEUL;
        var random = new SplitMix64(0x9EC0AEUL);
        RecoveryResolution expected = ResolveRecovery(candidates, ref random, 0.5, out int expectedDraws);
        Assert.Equal(SplitMix64.StateAfter(0x9EC0AEUL, (ulong)expectedDraws), random.State);
        Assert.Equal(2, ContactScenario.CanonicalRecoveryCandidates(candidates)[0].Player.Value);

        for (int repetition = 0; repetition < 100; repetition++)
        {
            var repeated = new SplitMix64(0x9EC0AEUL);
            RecoveryResolution actual = ResolveRecovery(candidates, ref repeated, 0.5, out int draws);
            Assert.Equal(expected, actual);
            Assert.Equal(expectedDraws, draws);
            Assert.Equal(random.State, repeated.State);
        }

        var allSucceed = new SplitMix64(seed);
        RecoveryResolution first = ResolveRecovery(candidates, ref allSucceed, 1, out int firstDraws);
        Assert.True(first.Recovered);
        Assert.Equal(1, firstDraws);
        Assert.Equal(0, first.WinnerSlot);
        Assert.Equal(2, first.Recoverer.Value);

        var allFail = new SplitMix64(seed);
        RecoveryResolution none = ResolveRecovery(candidates, ref allFail, 0, out int failedDraws);
        Assert.False(none.Recovered);
        Assert.Equal(-1, none.WinnerSlot);
        Assert.Equal(0, none.Recoverer.Value);
        Assert.Equal(3, failedDraws);
    }

    [Fact]
    public void FrozenNoneResolversCannotMasqueradeAsPossession()
    {
        ContestResolution contest = ContestResolution.None;
        Assert.Equal(ContestOutcome.None, contest.Outcome);
        Assert.Equal(0, contest.Winner.Value);
        Assert.Null(contest.Deflector);
        Assert.Equal(Vector3.Zero, contest.DeflectionVelocityMetersPerSecond);

        RecoveryResolution recovery = RecoveryResolution.None;
        Assert.False(recovery.Recovered);
        Assert.Equal(-1, recovery.WinnerSlot);
        Assert.Equal(0, recovery.Recoverer.Value);
    }

    [Fact]
    public void SinglePossessionProjectionRejectsDuplicatesAndUnsortedPairs()
    {
        MatchSnapshot roster = Roster(1, 2, 3);
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(
            roster.MatchId,
            new SimulationTick(1),
            roster.Players,
            contact: new ContactSnapshot(
                [
                    new PlayerContactSnapshot(new PlayerId(1), ContactStatus.Open, 1f),
                    new PlayerContactSnapshot(new PlayerId(1), ContactStatus.Engaged, 0.8f)
                ],
                [])));

        Assert.Throws<ArgumentException>(() => new MatchSnapshot(
            roster.MatchId,
            new SimulationTick(1),
            roster.Players,
            contact: new ContactSnapshot(
                [
                    new PlayerContactSnapshot(new PlayerId(2), ContactStatus.Open, 1f),
                    new PlayerContactSnapshot(new PlayerId(1), ContactStatus.Open, 1f)
                ],
                [])));

        EngagementSnapshot engagement = new(new PlayerId(1), new PlayerId(2), EngagementLeverage.Neutral, new SimulationTick(0));
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(
            roster.MatchId,
            new SimulationTick(1),
            roster.Players,
            contact: new ContactSnapshot(
                [new PlayerContactSnapshot(new PlayerId(1), ContactStatus.Engaged, 1f)],
                [engagement, engagement])));

        Assert.Throws<ArgumentException>(() => new MatchSnapshot(
            roster.MatchId,
            new SimulationTick(1),
            roster.Players,
            contact: new ContactSnapshot(
                [new PlayerContactSnapshot(new PlayerId(1), ContactStatus.Engaged, 1f)],
                [
                    new EngagementSnapshot(new PlayerId(2), new PlayerId(3), EngagementLeverage.Neutral, new SimulationTick(0)),
                    new EngagementSnapshot(new PlayerId(1), new PlayerId(2), EngagementLeverage.Neutral, new SimulationTick(0))
                ])));

        Assert.Throws<ArgumentException>(() => new MatchSnapshot(
            roster.MatchId,
            new SimulationTick(1),
            roster.Players,
            contact: new ContactSnapshot(
                [new PlayerContactSnapshot(new PlayerId(9), ContactStatus.Open, 1f)],
                [])));
    }

    [Fact]
    public void DownedPlayerRequiresAnEndedContactRep()
    {
        MatchSnapshot roster = Roster(1, 2);
        ContactDiagnostics live = Diagnostics(ContactRepState.Live);
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(
            roster.MatchId,
            new SimulationTick(1),
            roster.Players,
            contact: new ContactSnapshot(
                [new PlayerContactSnapshot(new PlayerId(1), ContactStatus.Downed, 0f)],
                [])
            {
                Diagnostics = live
            }));

        var ended = new ContactSnapshot(
            [new PlayerContactSnapshot(new PlayerId(1), ContactStatus.Downed, 0f)],
            [])
        {
            Diagnostics = Diagnostics(ContactRepState.Ended)
        };
        var snapshot = new MatchSnapshot(roster.MatchId, new SimulationTick(1), roster.Players, contact: ended);
        Assert.NotNull(snapshot.Contact);
        Assert.Equal(ContactRepState.Ended, snapshot.Contact.Diagnostics?.RepState);
    }

    private static ContactManifold Manifold(float fraction, int firstSlot, int secondSlot) =>
        ContactScenario.Manifold(firstSlot, secondSlot, fraction, Vector2.UnitX);

    private static void Shuffle<T>(T[] values, ref SplitMix64 random)
    {
        for (int index = values.Length - 1; index > 0; index--)
        {
            int swap = (int)(random.Next() % (ulong)(index + 1));
            (values[index], values[swap]) = (values[swap], values[index]);
        }
    }

    private static ContestResolution ResolveContest(
        CatchCandidate[] candidates, ref SplitMix64 random, Func<CatchCandidate, double> successProbability,
        HashSet<int>? deflectors, out int evaluated)
    {
        evaluated = 0;
        foreach (CatchCandidate candidate in ContactScenario.CanonicalCatchCandidates(candidates))
        {
            double draw = random.NextUnitInterval();
            evaluated++;
            if (draw < successProbability(candidate))
            {
                return new ContestResolution(
                    candidate.Defender ? ContestOutcome.Interception : ContestOutcome.ContestedCatch,
                    candidate.Player,
                    null,
                    Vector3.Zero,
                    CatchReason.None);
            }

            if (candidate.Defender && deflectors is not null && deflectors.Contains(candidate.Player.Value))
            {
                return new ContestResolution(
                    ContestOutcome.PassDeflected,
                    default,
                    candidate.Player,
                    Vector3.Zero,
                    CatchReason.None);
            }
        }

        return new ContestResolution(
            ContestOutcome.DroppedContest, default, null, Vector3.Zero, CatchReason.None);
    }

    private static RecoveryResolution ResolveRecovery(
        RecoveryCandidate[] candidates, ref SplitMix64 random, double successProbability, out int evaluated)
    {
        evaluated = 0;
        foreach (RecoveryCandidate candidate in ContactScenario.CanonicalRecoveryCandidates(candidates))
        {
            double draw = random.NextUnitInterval();
            evaluated++;
            if (draw < successProbability)
            {
                return new RecoveryResolution(true, candidate.Slot, candidate.Player);
            }
        }

        return RecoveryResolution.None;
    }

    private static MatchSnapshot Roster(params int[] playerIds)
    {
        PlayerSnapshot[] players = playerIds
            .Select(id => new PlayerSnapshot(
                new EntityId(id),
                new PlayerId(id),
                new TeamId(1),
                new Vector3(id, 0f, 0f),
                Vector3.Zero,
                0d))
            .ToArray();
        return new MatchSnapshot(new MatchId(1), new SimulationTick(1), players);
    }

    private static ContactDiagnostics Diagnostics(ContactRepState state) => new(
        state,
        null,
        TackleOutcome.None,
        TackleReason.None,
        0f,
        null,
        FumbleReason.None,
        null,
        null,
        ContestOutcome.None);
}

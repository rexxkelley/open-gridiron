// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using OpenGridiron.Tests.Rules;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>
/// Issue #17 (OGR-FILM-17): formation-aware audibles, one legal hot route per eligible receiver and one
/// protection slide per snap. The authority rejects late or incompatible requests without changing the called
/// play, personnel, committed route projection or blocking assignments.
/// </summary>
public sealed class AudibleHotRouteProtectionTests
{
    [Fact]
    public void RunToQuickPassAudibleIsAcceptedWithoutChangingPersonnel()
    {
        using var fixture = new Fixture();
        TeamSide offense = fixture.Match.Snapshot.Possession;
        TeamSide defense = ScrimmageScenarios.Other(offense);
        Assert.Equal(TeamSide.Home, offense);

        fixture.EnterPreSnap("shotgun-inside-zone", "cover1-blitz");
        ImmutableArray<int> beforeLineup = fixture.OffenseLineup();
        ImmutableArray<PositionRole> beforeRoles = fixture.OffenseRoles();
        string beforeHash = fixture.Match.Snapshot.StateHash;

        ExhibitionCommit audible = fixture.Submit(offense, ExhibitionCommandKind.Audible, "shotgun-slants");
        Assert.Equal(ExhibitionPhase.PreSnap, audible.After.Phase);
        Assert.Equal("shotgun-slants", audible.After.SelectedOffensePlayId);
        Assert.Contains(audible.Events, static e =>
            e.Kind == ExhibitionEventKind.PlaySelected && e.Team == TeamSide.Home);
        Assert.NotEqual(beforeHash, audible.After.StateHash);
        Assert.True(beforeLineup.SequenceEqual(fixture.OffenseLineup()),
            $"Audible changed personnel: {string.Join(',', beforeLineup)} -> {string.Join(',', fixture.OffenseLineup())}.");
        Assert.True(beforeRoles.SequenceEqual(fixture.OffenseRoles()),
            $"Audible changed slot roles: {string.Join(',', beforeRoles)} -> {string.Join(',', fixture.OffenseRoles())}.");

        // The published audible list is the formation-compatible subset, so the caller cannot offer a
        // personnel-changing quick call.
        ImmutableArray<string> audibles = fixture.Match.GetAudibleOffensePlayIds();
        Assert.Contains("shotgun-verticals", audibles);
        Assert.Contains("two-minute-out", audibles);
        Assert.DoesNotContain("goal-line-power", audibles);
        Assert.DoesNotContain("singleback-curl-flat", audibles);
        Assert.DoesNotContain("qb-spike", audibles);
        Assert.DoesNotContain("shotgun-slants", audibles);
    }

    [Fact]
    public void IncompatibleAndLateAudiblesAreRejectedWithoutChangingCallOrPersonnel()
    {
        using var fixture = new Fixture();
        TeamSide offense = fixture.Match.Snapshot.Possession;
        fixture.EnterPreSnap("shotgun-slants", "cover3");
        ImmutableArray<int> lineup = fixture.OffenseLineup();
        string preSnapHash = fixture.Match.Snapshot.StateHash;

        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.Audible, "shotgun-slants"));
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.Audible, "goal-line-power"));
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.Audible, "singleback-curl-flat"));
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.Audible, "qb-spike"));
        Assert.Equal(preSnapHash, fixture.Match.Snapshot.StateHash);
        Assert.Equal("shotgun-slants", fixture.Match.Snapshot.SelectedOffensePlayId);
        AssertLineup(lineup, fixture);

        fixture.Submit(offense, ExhibitionCommandKind.Snap);
        Assert.Equal(ExhibitionPhase.LivePlay, fixture.Match.Snapshot.Phase);
        string liveHash = fixture.Match.Snapshot.StateHash;
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.Audible, "shotgun-verticals"));
        Assert.Equal(liveHash, fixture.Match.Snapshot.StateHash);
        Assert.Equal("shotgun-slants", fixture.Match.Snapshot.SelectedOffensePlayId);
        AssertLineup(lineup, fixture);
    }

    [Fact]
    public void HotRouteIsAcceptedForOneEligibleReceiverAndUpdatesTheCommittedAssignment()
    {
        using var fixture = new Fixture();
        TeamSide offense = fixture.Match.Snapshot.Possession;
        fixture.EnterPreSnap("shotgun-slants", "cover3");
        ImmutableArray<int> lineup = fixture.OffenseLineup();
        string beforeHash = fixture.Match.Snapshot.StateHash;

        // Ineligible center, check-release back and an undefined route are rejected before any adjustment.
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.HotRoute, hotRouteSlot: 6,
            hotRouteRoute: RouteKind.Slant));
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.HotRoute, hotRouteSlot: 1,
            hotRouteRoute: RouteKind.Flat));
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.HotRoute, hotRouteSlot: 3,
            hotRouteRoute: (RouteKind)99));
        Assert.Equal(beforeHash, fixture.Match.Snapshot.StateHash);

        Assert.Contains(fixture.Match.GetHotRouteOptions(), static option => option.Slot == 3);

        // Slot 3 is an eligible receiver with an authored Dig; the accepted Post replaces its committed route.
        ExhibitionCommit hotRoute = fixture.Submit(offense, ExhibitionCommandKind.HotRoute,
            hotRouteSlot: 3, hotRouteRoute: RouteKind.Post);
        Assert.Equal(ExhibitionPhase.PreSnap, hotRoute.After.Phase);
        Assert.True(hotRoute.After.HotRoute.HasValue, "The accepted hot route must be committed.");
        HotRouteState committed = hotRoute.After.HotRoute.Value;
        Assert.Equal(3, committed.Slot);
        Assert.Equal(RouteKind.Post, committed.Route);
        Assert.True(committed.DepthMeters > 0f);
        Assert.Contains(hotRoute.Events, static e => e.Kind == ExhibitionEventKind.HotRouteChanged);
        AssertLineup(lineup, fixture);
        PlayerAssignmentSnapshot row = hotRoute.After.ActivePlaySnapshot!.Intelligence!.Players
            .Single(static assignment => assignment.Player == new PlayerId(4));
        Assert.Equal(AssignmentKind.PassRoute, row.Kind);
        Assert.Equal(RouteKind.Post, row.Route);
        Assert.Equal(committed.DepthMeters, row.DepthMeters);

        // One hot route per snap: a second request is rejected without touching the committed state.
        string afterHotRoute = fixture.Match.Snapshot.StateHash;
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.HotRoute,
            hotRouteSlot: 2, hotRouteRoute: RouteKind.Slant));
        Assert.Equal(afterHotRoute, fixture.Match.Snapshot.StateHash);
        Assert.Equal(committed, fixture.Match.Snapshot.HotRoute);

        fixture.Submit(offense, ExhibitionCommandKind.Snap);
        string liveHash = fixture.Match.Snapshot.StateHash;
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.HotRoute,
            hotRouteSlot: 5, hotRouteRoute: RouteKind.Curl));
        Assert.Equal(liveHash, fixture.Match.Snapshot.StateHash);
        AssertLineup(lineup, fixture);
    }

    [Fact]
    public void HotRouteDirectionIsRejectedWhenTheMirroredRouteLeavesTheField()
    {
        PlayDefinition offense = RulesFixture.Offense;
        PlayDefinition adjusted = offense with
        {
            Slots = offense.Slots.Select(slot => slot.Slot == 3
                ? slot with { AlignmentMeters = new Vector2(0f, 22f) }
                : slot).ToArray()
        };

        Assert.False(HotRouteRules.TryCreate(adjusted, 3, RouteKind.Corner, out _, out string reason));
        Assert.Contains("field", reason, StringComparison.OrdinalIgnoreCase);
        Assert.True(HotRouteRules.TryCreate(adjusted, 3, RouteKind.Post, out _, out _));
        Assert.True(HotRouteRules.TryCreate(adjusted, 3, RouteKind.Streak, out HotRouteState streak, out _));
        Assert.Equal(RouteKind.Streak, streak.Route);
    }

    [Fact]
    public void ProtectionSlideIsAcceptedAgainstPressureAndOnlyOncePerSnap()
    {
        using var fixture = new Fixture();
        TeamSide offense = fixture.Match.Snapshot.Possession;
        fixture.EnterPreSnap("shotgun-slants", "cover1-blitz");
        ImmutableArray<int> lineup = fixture.OffenseLineup();
        Assert.Equal(ProtectionSlide.None, fixture.Match.Snapshot.ProtectionSlide);
        MatchId alignmentId = fixture.Match.Snapshot.ActivePlaySnapshot!.MatchId;

        // None is not a slide request and no second direction is legal after the first accepted call.
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.ProtectionSlide,
            protectionSlide: ProtectionSlide.None));

        ExhibitionCommit slide = fixture.Submit(offense, ExhibitionCommandKind.ProtectionSlide,
            protectionSlide: ProtectionSlide.Left);
        Assert.Equal(ExhibitionPhase.PreSnap, slide.After.Phase);
        Assert.Equal(ProtectionSlide.Left, slide.After.ProtectionSlide);
        Assert.Contains(slide.Events, static e => e.Kind == ExhibitionEventKind.ProtectionSlideChanged);
        Assert.NotEqual(alignmentId, slide.After.ActivePlaySnapshot!.MatchId);
        AssertLineup(lineup, fixture);

        string afterSlide = fixture.Match.Snapshot.StateHash;
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.ProtectionSlide,
            protectionSlide: ProtectionSlide.Right));
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.ProtectionSlide,
            protectionSlide: ProtectionSlide.Center));
        Assert.Equal(afterSlide, fixture.Match.Snapshot.StateHash);
        Assert.Equal(ProtectionSlide.Left, fixture.Match.Snapshot.ProtectionSlide);

        fixture.Submit(offense, ExhibitionCommandKind.Snap);
        string liveHash = fixture.Match.Snapshot.StateHash;
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.ProtectionSlide,
            protectionSlide: ProtectionSlide.Right));
        Assert.Equal(liveHash, fixture.Match.Snapshot.StateHash);
        AssertLineup(lineup, fixture);
    }

    [Fact]
    public void AudibleThatDropsSlideDoesNotRestoreItsAllowance()
    {
        using var fixture = new Fixture();
        TeamSide offense = fixture.Match.Snapshot.Possession;
        fixture.EnterPreSnap("shotgun-slants", "cover1-blitz");
        Assert.True(fixture.Match.CanSetProtectionSlide());
        fixture.Submit(offense, ExhibitionCommandKind.ProtectionSlide, protectionSlide: ProtectionSlide.Left);
        fixture.Submit(offense, ExhibitionCommandKind.Audible, "shotgun-inside-zone");
        fixture.Submit(offense, ExhibitionCommandKind.Audible, "shotgun-verticals");
        Assert.Equal(ProtectionSlide.None, fixture.Match.Snapshot.ProtectionSlide);
        Assert.False(fixture.Match.CanSetProtectionSlide());
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.ProtectionSlide,
            protectionSlide: ProtectionSlide.Right));
    }

    [Fact]
    public void DefenderRepositionComposesWithMotionHotRouteAndSlideDeterministically()
    {
        static ImmutableArray<string> Run()
        {
            using var fixture = new Fixture();
            TeamSide offense = fixture.Match.Snapshot.Possession;
            TeamSide defense = ScrimmageScenarios.Other(offense);
            fixture.EnterPreSnap("shotgun-slants", "cover1-blitz");
            var hashes = ImmutableArray.CreateBuilder<string>();

            int playClock = fixture.Match.Snapshot.PlayClock.RemainingTicks;
            fixture.Submit(offense, ExhibitionCommandKind.ManualMotion, motionSlot: 3,
                motionAlignment: new Vector2(-1f, 10f));
            Assert.InRange(playClock - fixture.Match.Snapshot.PlayClock.RemainingTicks, 0, 1);
            hashes.Add(fixture.Match.Snapshot.StateHash);

            playClock = fixture.Match.Snapshot.PlayClock.RemainingTicks;
            fixture.Submit(offense, ExhibitionCommandKind.HotRoute, hotRouteSlot: 2,
                hotRouteRoute: RouteKind.Post);
            Assert.InRange(playClock - fixture.Match.Snapshot.PlayClock.RemainingTicks, 0, 1);
            hashes.Add(fixture.Match.Snapshot.StateHash);

            playClock = fixture.Match.Snapshot.PlayClock.RemainingTicks;
            fixture.Submit(offense, ExhibitionCommandKind.ProtectionSlide,
                protectionSlide: ProtectionSlide.Left);
            Assert.InRange(playClock - fixture.Match.Snapshot.PlayClock.RemainingTicks, 0, 1);
            hashes.Add(fixture.Match.Snapshot.StateHash);

            playClock = fixture.Match.Snapshot.PlayClock.RemainingTicks;
            fixture.Submit(defense, ExhibitionCommandKind.RepositionDefender, defenderPlayerId: 16,
                defenderAlignment: new Vector2(5.2f, -4f));
            Assert.InRange(playClock - fixture.Match.Snapshot.PlayClock.RemainingTicks, 0, 1);
            ExhibitionSnapshot composed = fixture.Match.Snapshot;
            hashes.Add(composed.StateHash);

            Assert.Equal(new HotRouteState(2, RouteKind.Post, 18f), composed.HotRoute);
            Assert.Equal(ProtectionSlide.Left, composed.ProtectionSlide);
            Vector2 receiver = PlayLocalAlignment(composed, new PlayerId(4));
            Assert.Equal(-1f, receiver.X, 3);
            Assert.Equal(10f, receiver.Y, 3);
            Vector2 defender = PlayLocalAlignment(composed, new PlayerId(16));
            Assert.Equal(5.2f, defender.X, 3);
            Assert.Equal(-4f, defender.Y, 3);

            fixture.Submit(offense, ExhibitionCommandKind.Snap);
            for (int tick = 0; tick < 30 && fixture.Match.Snapshot.Phase == ExhibitionPhase.LivePlay; tick++)
            {
                hashes.Add(fixture.Match.Snapshot.StateHash);
                fixture.Match.AdvanceOneTick();
            }

            return hashes.ToImmutable();
        }

        ImmutableArray<string> first = Run();
        ImmutableArray<string> second = Run();
        Assert.Equal(first.Length, second.Length);
        for (int i = 0; i < first.Length; i++)
        {
            Assert.True(string.Equals(first[i], second[i], StringComparison.Ordinal),
                $"Composed pre-snap twin diverged at index {i}: '{first[i]}' vs '{second[i]}'.");
        }
    }

    private static Vector2 PlayLocalAlignment(ExhibitionSnapshot snapshot, PlayerId player)
    {
        PlayerSnapshot pose = snapshot.ActivePlaySnapshot!.Players.Single(candidate => candidate.PlayerId == player);
        float los = ScrimmageSpots.WorldX(snapshot.DownDistance.LineOfScrimmageYardsFromOwnGoal,
            snapshot.DownDistance.AttackSign);
        return new Vector2((pose.PositionMeters.X - los) * snapshot.DownDistance.AttackSign,
            pose.PositionMeters.Y * snapshot.DownDistance.AttackSign);
    }

    [Fact]
    public void SeededTwinRunsWithHotRouteAndSlideCommitIdenticalHashes()
    {
        static ImmutableArray<string> Run()
        {
            using var fixture = new Fixture();
            TeamSide offense = fixture.Match.Snapshot.Possession;
            fixture.EnterPreSnap("shotgun-slants", "cover1-blitz");
            fixture.Submit(offense, ExhibitionCommandKind.HotRoute, hotRouteSlot: 3, hotRouteRoute: RouteKind.Post);
            fixture.Submit(offense, ExhibitionCommandKind.ProtectionSlide, protectionSlide: ProtectionSlide.Left);
            fixture.Submit(offense, ExhibitionCommandKind.Snap);
            var hashes = ImmutableArray.CreateBuilder<string>();
            hashes.Add(fixture.Match.Snapshot.HotRoute?.ToString() ?? string.Empty);
            hashes.Add(fixture.Match.Snapshot.ProtectionSlide.ToString());
            for (int tick = 0; tick < 90 && fixture.Match.Snapshot.Phase == ExhibitionPhase.LivePlay; tick++)
            {
                hashes.Add(fixture.Match.Snapshot.StateHash);
                fixture.Match.AdvanceOneTick();
            }

            return hashes.ToImmutable();
        }

        ImmutableArray<string> first = Run();
        ImmutableArray<string> second = Run();
        Assert.Equal(first.Length, second.Length);
        for (int i = 0; i < first.Length; i++)
        {
            Assert.True(string.Equals(first[i], second[i], StringComparison.Ordinal),
                $"Twin run diverged at index {i}: '{first[i]}' vs '{second[i]}'.");
        }
        Assert.Contains(ProtectionSlide.Left.ToString(), first);
        Assert.Contains(first, static value => value.Contains("Post", StringComparison.Ordinal));
    }

    private static void AssertLineup(ImmutableArray<int> expected, Fixture fixture)
    {
        ImmutableArray<int> actual = fixture.OffenseLineup();
        Assert.True(expected.SequenceEqual(actual),
            $"Personnel changed: {string.Join(',', expected)} -> {string.Join(',', actual)}.");
    }

    private static class ScrimmageScenarios
    {
        internal static TeamSide Other(TeamSide team) => team == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
    }

    private sealed class Fixture : IDisposable
    {
        private const int MaximumAdvanceTicks = 4_000;
        private readonly ExhibitionSessionBundle _bundle;
        private readonly long[] _sequences = new long[2];

        internal Fixture()
        {
            var config = new ExhibitionConfig(
                "cascadia-timber", "harbor-sentinels",
                ControlMode.Human, ControlMode.Human,
                RulesetCatalog.Pro2025,
                Seed: 1717,
                QuarterLengthSeconds: 360,
                OvertimeEnabled: false);
            _bundle = ExhibitionFactory.Create(config);
            Match = _bundle.Match;

            // The away team wins the toss and kicks so the human home offense receives the opening kickoff.
            for (int i = 0; i < MaximumAdvanceTicks; i++)
            {
                ExhibitionSnapshot snap = Match.Snapshot;
                if (snap.Phase == ExhibitionPhase.CoinToss)
                {
                    Submit(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                        tossChoice: CoinTossChoice.Kick);
                }
                else if (snap.DownDistance.IsKickoff &&
                         snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap)
                {
                    Submit(snap.KickingTeam ?? snap.Possession, ExhibitionCommandKind.KickIntent,
                        kick: new KickIntent(KickKind.Kickoff, 0.9f, 0f, 0.76f));
                }
                else
                {
                    Match.AdvanceOneTick();
                }

                snap = Match.Snapshot;
                if (snap.Phase == ExhibitionPhase.PlaySelection && !snap.DownDistance.IsKickoff)
                {
                    Assert.Equal(TeamSide.Home, snap.Possession);
                    return;
                }
            }

            throw new InvalidOperationException(
                $"The opening kickoff did not reach a home scrimmage selection (phase={Match.Snapshot.Phase}).");
        }

        internal ExhibitionMatch Match { get; }

        internal ImmutableArray<int> OffenseLineup() =>
            [.. Match.ActiveOffenseLineup.Select(static player => player.PlayerId.Value).Order()];

        internal ImmutableArray<PositionRole> OffenseRoles() =>
            [.. Match.ActiveOffenseLineup.Select(static player => player.PrimaryRole).Order()];

        internal bool TrySubmit(
            TeamSide team,
            ExhibitionCommandKind kind,
            string? playId = null,
            KickIntent? kick = null,
            CoinTossChoice? tossChoice = null,
            int? hotRouteSlot = null,
            RouteKind? hotRouteRoute = null,
            ProtectionSlide? protectionSlide = null,
            int? motionSlot = null,
            Vector2? motionAlignment = null,
            int? defenderPlayerId = null,
            Vector2? defenderAlignment = null)
        {
            ExhibitionSnapshot snap = Match.Snapshot;
            long sequence = _sequences[(int)team] + 1;
            var command = new ExhibitionCommand(
                ContractVersion.Current, snap.MatchId, sequence, new SimulationTick(snap.GameTick.Value + 1),
                team, kind, playId,
                kind == ExhibitionCommandKind.ChooseCoinToss ? CoinTossCall.Heads : null,
                tossChoice, kick)
            {
                HotRouteSlot = hotRouteSlot,
                HotRouteRoute = hotRouteRoute,
                ProtectionSlide = protectionSlide,
                MotionSlot = motionSlot,
                MotionAlignmentMeters = motionAlignment,
                DefenderPlayerId = defenderPlayerId,
                DefenderAlignmentMeters = defenderAlignment
            };
            if (!Match.Submit(team, command))
            {
                return false;
            }

            _sequences[(int)team] = sequence;
            return true;
        }

        internal ExhibitionCommit Submit(
            TeamSide team,
            ExhibitionCommandKind kind,
            string? playId = null,
            KickIntent? kick = null,
            CoinTossChoice? tossChoice = null,
            int? hotRouteSlot = null,
            RouteKind? hotRouteRoute = null,
            ProtectionSlide? protectionSlide = null,
            int? motionSlot = null,
            Vector2? motionAlignment = null,
            int? defenderPlayerId = null,
            Vector2? defenderAlignment = null)
        {
            Assert.True(TrySubmit(team, kind, playId, kick, tossChoice, hotRouteSlot, hotRouteRoute, protectionSlide,
                    motionSlot, motionAlignment, defenderPlayerId, defenderAlignment),
                $"{kind} was rejected in {Match.Snapshot.Phase}.");
            return Match.AdvanceOneTick();
        }

        internal void EnterPreSnap(string offensePlayId, string defensePlayId)
        {
            Assert.Equal(ExhibitionPhase.PlaySelection, Match.Snapshot.Phase);
            TeamSide offense = Match.Snapshot.Possession;
            Submit(offense, ExhibitionCommandKind.SelectOffensePlay, offensePlayId);
            Submit(ScrimmageScenarios.Other(offense), ExhibitionCommandKind.SelectDefensePlay, defensePlayId);
            for (int i = 0; i < 20 && Match.Snapshot.Phase != ExhibitionPhase.PreSnap; i++)
            {
                Match.AdvanceOneTick();
            }

            Assert.Equal(ExhibitionPhase.PreSnap, Match.Snapshot.Phase);
            Assert.Equal(offensePlayId, Match.Snapshot.SelectedOffensePlayId);
            Assert.Equal(defensePlayId, Match.Snapshot.SelectedDefensePlayId);
        }

        public void Dispose() => _bundle.Dispose();
    }
}

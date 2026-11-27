// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Simulation.Teams;
using OpenGridiron.Tests.Rules;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>
/// Deterministic acceptance tests for Issue #19 (OGR-FILM-19):
/// legal no-huddle / hurry-up play flow, personnel preservation, quick-call/audible flow,
/// running game clock, legal exits on incompletion/timeout/2MW/change of possession, and human/AI parity.
/// </summary>
public sealed class HurryUpPlayFlowTests
{
    private const int Hz = ExhibitionMatch.TickRateHz;
    private const int WarningTicks = 120 * Hz;

    [Fact]
    public void RepeatedInBoundsHurryUpPlays_PreservePersonnelKeepClockRunningAndSupportLegalAudibles()
    {
        using var fixture = new RealPlaybookScenario(homeControl: ControlMode.Ai, awayControl: ControlMode.Human);

        // Play 1 (normal huddle): 11-personnel shotgun-slants vs nickel cover3, ended in bounds.
        fixture.SelectHumanOffenseAndEnterPreSnap("shotgun-slants");
        Assert.False(fixture.Match.Snapshot.HurryUpActive);
        ImmutableArray<int> initialOffenseIds = [.. fixture.Match.ActiveOffenseLineup.Select(static p => p.PlayerId.Value).Order()];
        ImmutableArray<int> initialDefenseIds = [.. fixture.Match.ActiveDefenseLineup.Select(static p => p.PlayerId.Value).Order()];
        Assert.Equal(11, initialOffenseIds.Length);
        Assert.Equal(11, initialDefenseIds.Length);
        MatchId play1MatchId = fixture.Match.Snapshot.ActivePlaySnapshot!.MatchId;

        fixture.SnapAndRunInBounds();
        ExhibitionCommit ruling1 = fixture.Match.AdvanceOneTick();
        Assert.Equal(ExhibitionPhase.BetweenPlays, ruling1.After.Phase);
        Assert.True(ruling1.After.GameClock.Running);
        Assert.True(fixture.Match.CanRequestHurryUp);

        // Play 2: Repeat-call hurry-up (PlayId: null) returns directly to PreSnap with running clock & locked personnel.
        int clockBeforeHurryUp = fixture.Match.Snapshot.GameClock.RemainingTicks;
        ExhibitionCommit hurry2 = fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.RequestHurryUp);
        Assert.Equal(ExhibitionPhase.PreSnap, hurry2.After.Phase);
        Assert.True(hurry2.After.HurryUpActive);
        Assert.True(hurry2.After.GameClock.Running);
        Assert.Equal("shotgun-slants", hurry2.After.SelectedOffensePlayId);
        Assert.Contains(hurry2.Events, static e => e.Kind == ExhibitionEventKind.HurryUpStarted);
        Assert.Equal(initialOffenseIds, fixture.Match.ActiveOffenseLineup.Select(static p => p.PlayerId.Value).Order());
        Assert.Equal(initialDefenseIds, fixture.Match.ActiveDefenseLineup.Select(static p => p.PlayerId.Value).Order());

        // Advance a few PreSnap ticks to prove the game clock ticks live in hurry-up.
        fixture.Match.AdvanceOneTick();
        fixture.Match.AdvanceOneTick();
        Assert.True(fixture.Match.Snapshot.GameClock.RemainingTicks < clockBeforeHurryUp);

        // Illegal audible to incompatible 22-personnel play ("goal-line-power") MUST be rejected!
        string hashBeforeIllegalAudible = fixture.Match.Snapshot.StateHash;
        Assert.False(fixture.TrySubmit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.Audible, "goal-line-power"));
        Assert.Equal(hashBeforeIllegalAudible, fixture.Match.Snapshot.StateHash);
        Assert.Equal("shotgun-slants", fixture.Match.Snapshot.SelectedOffensePlayId);

        // Legal audible to compatible 11-personnel play ("two-minute-out") MUST succeed without substitutions!
        ExhibitionCommit audible = fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.Audible, "two-minute-out");
        Assert.Equal(ExhibitionPhase.PreSnap, audible.After.Phase);
        Assert.True(audible.After.HurryUpActive);
        Assert.True(audible.After.GameClock.Running);
        Assert.Equal("two-minute-out", audible.After.SelectedOffensePlayId);
        Assert.Equal(initialOffenseIds, fixture.Match.ActiveOffenseLineup.Select(static p => p.PlayerId.Value).Order());
        Assert.Equal(initialDefenseIds, fixture.Match.ActiveDefenseLineup.Select(static p => p.PlayerId.Value).Order());

        // Snap Play 2 and verify stale live-play command referencing Play 1's MatchId is rejected.
        fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.Snap);
        Assert.Equal(ExhibitionPhase.LivePlay, fixture.Match.Snapshot.Phase);
        var staleCommand = new CommandEnvelope(ContractVersion.Current, play1MatchId, PlayDrill.Controller,
            9999, new SimulationTick(2), PlayDrill.QuarterbackId, new MoveIntent(1, 0, true));
        CommandReceipt staleReceipt = fixture.Match.SubmitPlayer(fixture.Match.Snapshot.Possession, staleCommand);
        Assert.False(staleReceipt.IsScheduled);

        // Finish Play 2 in bounds and quick-call Play 3 directly into "shotgun-inside-zone" (11 personnel).
        fixture.FinishLivePlayInBounds();
        ExhibitionCommit ruling2 = fixture.Match.AdvanceOneTick();
        Assert.Equal(ExhibitionPhase.BetweenPlays, ruling2.After.Phase);
        Assert.True(ruling2.After.GameClock.Running);

        // Quick-call incompatible personnel ("goal-line-power") MUST be rejected!
        Assert.False(fixture.TrySubmit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.RequestHurryUp, "goal-line-power"));

        // Quick-call compatible 11-personnel ("shotgun-inside-zone") succeeds with same 22 players!
        ExhibitionCommit hurry3 = fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.RequestHurryUp, "shotgun-inside-zone");
        Assert.Equal(ExhibitionPhase.PreSnap, hurry3.After.Phase);
        Assert.True(hurry3.After.HurryUpActive);
        Assert.True(hurry3.After.GameClock.Running);
        Assert.Equal("shotgun-inside-zone", hurry3.After.SelectedOffensePlayId);
        Assert.Equal(initialOffenseIds, fixture.Match.ActiveOffenseLineup.Select(static p => p.PlayerId.Value).Order());
        Assert.Equal(initialDefenseIds, fixture.Match.ActiveDefenseLineup.Select(static p => p.PlayerId.Value).Order());
    }

    [Fact]
    public void Incompletion_ExitsHurryUpStopsClockAndAllowsFreshPersonnelInHuddle()
    {
        using var fixture = new RealPlaybookScenario(homeControl: ControlMode.Ai, awayControl: ControlMode.Human);

        // Establish an in-bounds play, then enter hurry-up and audible to qb-spike (legal universal clock play -> incompletion).
        fixture.SelectHumanOffenseAndEnterPreSnap("shotgun-slants");
        fixture.SnapAndRunInBounds();
        fixture.Match.AdvanceOneTick(); // CommitRuling -> BetweenPlays

        ExhibitionCommit hurry = fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.RequestHurryUp, "qb-spike");
        Assert.True(hurry.After.HurryUpActive);
        Assert.Equal("qb-spike", hurry.After.SelectedOffensePlayId);

        fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.Snap);
        ExhibitionCommit whistle = fixture.ToWhistle();
        Assert.Equal(ExhibitionPhase.DeadBall, whistle.After.Phase);
        Assert.False(whistle.After.GameClock.Running);
        // RequestHurryUp MUST be rejected in DeadBall after an incompletion!
        Assert.False(fixture.TrySubmit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.RequestHurryUp));

        ExhibitionCommit ruling = fixture.Match.AdvanceOneTick();
        Assert.Equal(ExhibitionPhase.BetweenPlays, ruling.After.Phase);
        Assert.Equal(PlayOutcomeKind.IncompletePass, ruling.Play!.Ruling.OutcomeKind);
        Assert.False(ruling.After.GameClock.Running);
        Assert.False(ruling.After.HurryUpActive);
        Assert.False(fixture.Match.CanRequestHurryUp);
        Assert.False(fixture.TrySubmit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.RequestHurryUp));

        // Advances cleanly to PlaySelection with clock stopped until snap and allows switching to 22 personnel.
        ExhibitionCommit ready = fixture.Match.AdvanceOneTick();
        Assert.Equal(ExhibitionPhase.PlaySelection, ready.After.Phase);
        Assert.False(ready.After.GameClock.Running);
        Assert.False(ready.After.HurryUpActive);
        Assert.True(fixture.TrySubmit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.SelectOffensePlay, "goal-line-power"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TimeoutDuringHurryUpPreSnap_ExitsHurryUpStopsClockAndBreaksToPlaySelection(bool offenseCallsTimeout)
    {
        using var fixture = new RealPlaybookScenario(homeControl: ControlMode.Human, awayControl: ControlMode.Human);
        TeamSide offense = fixture.Match.Snapshot.Possession;
        TeamSide defense = ScrimmageSpots.Other(offense);

        fixture.SelectBothPlaysAndEnterPreSnap("shotgun-slants", "cover3");
        fixture.SnapAndRunInBounds();
        fixture.Match.AdvanceOneTick(); // BetweenPlays

        ExhibitionCommit hurry = fixture.Submit(offense, ExhibitionCommandKind.RequestHurryUp);
        Assert.Equal(ExhibitionPhase.PreSnap, hurry.After.Phase);
        Assert.True(hurry.After.HurryUpActive);
        Assert.True(hurry.After.GameClock.Running);

        TeamSide caller = offenseCallsTimeout ? offense : defense;
        int timeoutsBefore = caller == TeamSide.Home
            ? fixture.Match.Snapshot.Score.HomeTimeouts
            : fixture.Match.Snapshot.Score.AwayTimeouts;

        ExhibitionCommit timeout = fixture.Submit(caller, ExhibitionCommandKind.CallTimeout);
        Assert.Contains(timeout.Events, e => e.Kind == ExhibitionEventKind.TimeoutCalled && e.Team == caller);
        Assert.Equal(ExhibitionPhase.PlaySelection, timeout.After.Phase);
        Assert.False(timeout.After.HurryUpActive);
        Assert.False(timeout.After.GameClock.Running);
        Assert.Equal(25, timeout.After.PlayClock.ResetSeconds);
        Assert.False(fixture.Match.CanRequestHurryUp);
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.RequestHurryUp));

        int timeoutsAfter = caller == TeamSide.Home
            ? timeout.After.Score.HomeTimeouts
            : timeout.After.Score.AwayTimeouts;
        Assert.Equal(timeoutsBefore - 1, timeoutsAfter);
    }

    [Fact]
    public void TwoMinuteWarning_DuringHurryUpPreSnap_StopsAtTwoMinutesAndExitsHurryUp()
    {
        using var fixture = new BoundaryHurryUpScenario(quarter: 4);
        fixture.Snap("qb-kneel");
        fixture.ToWhistle();
        fixture.Match.AdvanceOneTick(); // BetweenPlays (running clock)

        ExhibitionCommit hurry = fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.RequestHurryUp);
        Assert.Equal(ExhibitionPhase.PreSnap, hurry.After.Phase);
        Assert.True(hurry.After.HurryUpActive);
        Assert.True(hurry.After.GameClock.Running);

        fixture.Progression.SetNextRunningTick(WarningTicks + 1);
        fixture.Match.AdvanceOneTick(); // Now at WarningTicks + 1 in PreSnap

        ExhibitionCommit crossing = fixture.Match.AdvanceOneTick();
        Assert.Contains(crossing.Events, static e => e.Kind == ExhibitionEventKind.TwoMinuteWarning);
        Assert.Equal(WarningTicks, crossing.After.GameClock.RemainingTicks);
        Assert.False(crossing.After.GameClock.Running);
        Assert.True(crossing.After.GameClock.TwoMinuteWarningTriggered);
        Assert.Equal(25, crossing.After.PlayClock.ResetSeconds);
        Assert.False(crossing.After.HurryUpActive);
        Assert.Equal(ExhibitionPhase.PlaySelection, crossing.After.Phase);
        Assert.False(fixture.TrySubmit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.RequestHurryUp));
    }

    [Fact]
    public void TwoMinuteWarning_DuringHurryUpLivePlay_ExitsHurryUpAtWhistleWithNoStaleRequest()
    {
        using var fixture = new BoundaryHurryUpScenario(quarter: 2);
        fixture.Snap("qb-kneel");
        fixture.ToWhistle();
        fixture.Match.AdvanceOneTick(); // BetweenPlays

        fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.RequestHurryUp);
        fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.Snap);
        fixture.Progression.SetNextRunningTick(WarningTicks + 1);

        ExhibitionCommit whistle = fixture.ToWhistle();
        Assert.Equal(ExhibitionPhase.DeadBall, whistle.After.Phase);
        Assert.Contains(whistle.Events, static e => e.Kind == ExhibitionEventKind.TwoMinuteWarning);
        Assert.False(whistle.After.GameClock.Running);
        Assert.False(fixture.TrySubmit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.RequestHurryUp));

        ExhibitionCommit ruling = fixture.Match.AdvanceOneTick();
        Assert.Equal(ExhibitionPhase.BetweenPlays, ruling.After.Phase);
        Assert.False(ruling.After.HurryUpActive);
        Assert.False(ruling.After.GameClock.Running);
        Assert.Equal(25, ruling.After.PlayClock.ResetSeconds);
        Assert.False(fixture.TrySubmit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.RequestHurryUp));
    }

    [Fact]
    public void ChangeOfPossession_ExitsHurryUpStopsClockAndRejectsStaleRequests()
    {
        using var fixture = new BoundaryHurryUpScenario(quarter: 4);
        fixture.AdministerWarning();
        TeamSide originalOffense = fixture.Match.Snapshot.Possession;

        // Run plays in-bounds via hurry-up until 4th down, then lose downs on 4th down.
        fixture.Snap("qb-kneel");
        fixture.ToWhistle();
        fixture.Match.AdvanceOneTick(); // BetweenPlays

        while (true)
        {
            int currentDown = fixture.Match.Snapshot.DownDistance.Down;
            ExhibitionCommit hurry = fixture.Submit(originalOffense, ExhibitionCommandKind.RequestHurryUp);
            Assert.True(hurry.After.HurryUpActive);
            fixture.Submit(originalOffense, ExhibitionCommandKind.Snap);
            fixture.ToWhistle();
            ExhibitionCommit ruling = fixture.Match.AdvanceOneTick();
            if (currentDown < 4)
            {
                Assert.Equal(originalOffense, ruling.After.Possession);
                Assert.True(ruling.After.GameClock.Running);
            }
            else
            {
                Assert.Contains(ruling.Events, static e => e.Kind == ExhibitionEventKind.TurnoverOnDowns);
                Assert.Equal(ScrimmageSpots.Other(originalOffense), ruling.After.Possession);
                Assert.False(ruling.After.GameClock.Running);
                Assert.False(ruling.After.HurryUpActive);
                Assert.Equal(25, ruling.After.PlayClock.ResetSeconds);
                Assert.False(fixture.Match.CanRequestHurryUp);
                Assert.False(fixture.TrySubmit(originalOffense, ExhibitionCommandKind.RequestHurryUp));
                Assert.False(fixture.TrySubmit(ruling.After.Possession, ExhibitionCommandKind.RequestHurryUp));
                break;
            }
        }
    }

    [Fact]
    public void AiOffenseUsesSharedAuthoritativeHurryUpTransitionAndReplaysDeterministically()
    {
        ExhibitionSnapshot RunAndAssert(out int hurryUpEvents, out ImmutableArray<string> hashes)
        {
            var config = new ExhibitionConfig(
                "sunbelt-zephyrs", "ironworks-forge",
                ControlMode.Ai, ControlMode.Ai,
                RulesetCatalog.Pro2025,
                Seed: 40419,
                QuarterLengthSeconds: 180,
                OvertimeEnabled: false);
            using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config);
            var seenHashes = ImmutableArray.CreateBuilder<string>();
            hurryUpEvents = 0;
            ImmutableArray<int> previousOffense = [];
            ImmutableArray<int> previousDefense = [];

            for (int i = 0; i < 120_000 && bundle.Match.Snapshot.Phase != ExhibitionPhase.Final; i++)
            {
                ExhibitionCommit commit = bundle.Match.AdvanceOneTick();
                if (i % 100 == 0)
                {
                    seenHashes.Add(commit.After.StateHash);
                }

                if (commit.Before.Phase == ExhibitionPhase.LivePlay && commit.After.Phase == ExhibitionPhase.DeadBall)
                {
                    previousOffense = [.. bundle.Match.ActiveOffenseLineup.Select(static p => p.PlayerId.Value).Order()];
                    previousDefense = [.. bundle.Match.ActiveDefenseLineup.Select(static p => p.PlayerId.Value).Order()];
                }

                if (commit.Events.Any(static e => e.Kind == ExhibitionEventKind.HurryUpStarted))
                {
                    hurryUpEvents++;
                    Assert.True(commit.After.HurryUpActive);
                    Assert.Equal(ExhibitionPhase.PreSnap, commit.After.Phase);
                    Assert.True(commit.After.GameClock.Running);
                    Assert.Equal(previousOffense, bundle.Match.ActiveOffenseLineup.Select(static p => p.PlayerId.Value).Order());
                    Assert.Equal(previousDefense, bundle.Match.ActiveDefenseLineup.Select(static p => p.PlayerId.Value).Order());
                }
            }

            Assert.Equal(ExhibitionPhase.Final, bundle.Match.Snapshot.Phase);
            hashes = seenHashes.ToImmutable();
            return bundle.Match.Snapshot;
        }

        ExhibitionSnapshot first = RunAndAssert(out int hurryUpCountA, out ImmutableArray<string> hashesA);
        ExhibitionSnapshot second = RunAndAssert(out int hurryUpCountB, out ImmutableArray<string> hashesB);

        Assert.Equal(first.StateHash, second.StateHash);
        Assert.Equal(hurryUpCountA, hurryUpCountB);
        Assert.Equal(hashesA.AsEnumerable(), hashesB.AsEnumerable());
        Assert.True(hurryUpCountA > 0, "Expected AI trailing offense to invoke authoritative hurry-up at least once in a full game.");
    }

    private sealed class RealPlaybookScenario : IDisposable
    {
        private readonly ExhibitionSessionBundle _bundle;
        private readonly long[] _sequences = new long[2];
        private long _playerSeq;

        internal RealPlaybookScenario(ControlMode homeControl, ControlMode awayControl)
        {
            var config = new ExhibitionConfig(
                "cascadia-timber", "harbor-sentinels",
                homeControl, awayControl,
                RulesetCatalog.Pro2025,
                Seed: 1919,
                QuarterLengthSeconds: 360,
                OvertimeEnabled: false);
            _bundle = ExhibitionFactory.Create(config);
            Match = _bundle.Match;

            // Advance through Setup -> CoinToss -> Kickoff -> first PlaySelection.
            for (int i = 0; i < 3000 && (Match.Snapshot.Phase != ExhibitionPhase.PlaySelection || Match.Snapshot.DownDistance.IsKickoff); i++)
            {
                ExhibitionSnapshot snap = Match.Snapshot;
                if (snap.Phase == ExhibitionPhase.CoinToss && awayControl == ControlMode.Human)
                {
                    Submit(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss);
                }
                else if (snap.DownDistance.IsKickoff && snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap &&
                    ((snap.KickingTeam == TeamSide.Home && homeControl == ControlMode.Human) ||
                     (snap.KickingTeam == TeamSide.Away && awayControl == ControlMode.Human)))
                {
                    Submit(snap.KickingTeam!.Value, ExhibitionCommandKind.KickIntent,
                        kick: new KickIntent(KickKind.Kickoff, 0.9f, 0f, 0.76f));
                }
                else
                {
                    Match.AdvanceOneTick();
                }
            }

            Assert.Equal(ExhibitionPhase.PlaySelection, Match.Snapshot.Phase);
            Assert.False(Match.Snapshot.DownDistance.IsKickoff);
            if (awayControl == ControlMode.Human && homeControl == ControlMode.Ai)
            {
                Assert.Equal(TeamSide.Away, Match.Snapshot.Possession);
            }
        }

        internal ExhibitionMatch Match { get; }

        internal bool TrySubmit(TeamSide team, ExhibitionCommandKind kind, string? playId = null, KickIntent? kick = null)
        {
            ExhibitionSnapshot snap = Match.Snapshot;
            bool toss = kind == ExhibitionCommandKind.ChooseCoinToss;
            long seq = _sequences[(int)team] + 1;
            var cmd = new ExhibitionCommand(ContractVersion.Current, snap.MatchId, seq,
                new SimulationTick(snap.GameTick.Value + 1), team, kind, playId,
                toss ? CoinTossCall.Heads : null, toss ? CoinTossChoice.Receive : null, kick);
            if (!Match.Submit(team, cmd))
            {
                return false;
            }

            _sequences[(int)team] = seq;
            return true;
        }

        internal ExhibitionCommit Submit(TeamSide team, ExhibitionCommandKind kind, string? playId = null, KickIntent? kick = null)
        {
            Assert.True(TrySubmit(team, kind, playId, kick), $"{kind} rejected in {Match.Snapshot.Phase}.");
            return Match.AdvanceOneTick();
        }

        internal void SelectHumanOffenseAndEnterPreSnap(string offensePlayId)
        {
            Submit(Match.Snapshot.Possession, ExhibitionCommandKind.SelectOffensePlay, offensePlayId);
            for (int i = 0; i < 10 && Match.Snapshot.Phase != ExhibitionPhase.PreSnap; i++)
            {
                Match.AdvanceOneTick();
            }

            Assert.Equal(ExhibitionPhase.PreSnap, Match.Snapshot.Phase);
        }

        internal void SelectBothPlaysAndEnterPreSnap(string offensePlayId, string defensePlayId)
        {
            TeamSide offense = Match.Snapshot.Possession;
            Submit(offense, ExhibitionCommandKind.SelectOffensePlay, offensePlayId);
            Submit(ScrimmageSpots.Other(offense), ExhibitionCommandKind.SelectDefensePlay, defensePlayId);
            Assert.Equal(ExhibitionPhase.PreSnap, Match.Snapshot.Phase);
        }

        internal void SnapAndRunInBounds()
        {
            Submit(Match.Snapshot.Possession, ExhibitionCommandKind.Snap);
            FinishLivePlayInBounds();
        }

        internal void FinishLivePlayInBounds()
        {
            Assert.Equal(ExhibitionPhase.LivePlay, Match.Snapshot.Phase);
            int sign = Match.Snapshot.DownDistance.AttackSign;
            TeamSide offense = Match.Snapshot.Possession;
            for (int i = 0; i < 1600 && Match.Snapshot.Phase == ExhibitionPhase.LivePlay; i++)
            {
                MatchSnapshot live = Match.Snapshot.ActivePlaySnapshot!;
                if ((offense == TeamSide.Home && Match.Snapshot.Config.HomeControl == ControlMode.Human) ||
                    (offense == TeamSide.Away && Match.Snapshot.Config.AwayControl == ControlMode.Human))
                {
                    PlayerId carrier = live.Passing?.Ball.Owner ?? PlayDrill.QuarterbackId;
                    if (carrier.Value <= 11)
                    {
                        var env = new CommandEnvelope(ContractVersion.Current, live.MatchId, PlayDrill.Controller,
                            ++_playerSeq, new SimulationTick(live.Tick.Value + 1), carrier,
                            new MoveIntent(sign, 0f, true));
                        Match.SubmitPlayer(offense, env);
                    }
                }

                Match.AdvanceOneTick();
            }

            Assert.Equal(ExhibitionPhase.DeadBall, Match.Snapshot.Phase);
        }

        internal ExhibitionCommit ToWhistle()
        {
            for (int i = 0; i < 1600; i++)
            {
                ExhibitionCommit commit = Match.AdvanceOneTick();
                if (commit.After.Phase == ExhibitionPhase.DeadBall)
                {
                    return commit;
                }
            }

            throw new InvalidOperationException("Live play did not reach whistle.");
        }

        public void Dispose() => _bundle.Dispose();
    }

    private sealed class BoundaryHurryUpScenario : IDisposable
    {
        private readonly long[] _sequences = new long[2];

        internal BoundaryHurryUpScenario(int quarter)
        {
            PlayDefinition offense = RulesFixture.Offense;
            PlayDefinition defense = RulesFixture.Defense;
            PlayDefinition kneel = offense with { Id = "qb-kneel" };
            PlayDefinition spike = offense with { Id = "qb-spike" };

            Progression = new BoundaryProgression(quarter);
            var config = new ExhibitionConfig("home", "away", ControlMode.Human, ControlMode.Human,
                RulesetCatalog.Pro2025, Seed: 19, QuarterLengthSeconds: 360, OvertimeEnabled: false);
            Match = new ExhibitionMatch(config, [offense, kneel, spike], [defense],
                progression: Progression, specialTeams: new FixedKickoff());
            Match.AdvanceOneTick();
            Submit(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss);
            EnterScrimmage();
            while (Match.Snapshot.GameClock.Quarter < quarter)
            {
                Snap("qb-spike");
                ToWhistle();
                Match.AdvanceOneTick();
                Match.AdvanceOneTick();
                EnterScrimmage();
            }
        }

        internal ExhibitionMatch Match { get; }
        internal BoundaryProgression Progression { get; }

        private void EnterScrimmage()
        {
            Match.AdvanceOneTick();
            if (Match.Snapshot.DownDistance.IsKickoff)
            {
                Submit(Match.Snapshot.KickingTeam!.Value, ExhibitionCommandKind.KickIntent,
                    kick: new KickIntent(KickKind.Kickoff, 0.9f, 0, 0.7f));
                for (int i = 0; i < 3 * Hz && Match.Snapshot.Phase == ExhibitionPhase.LivePlay; i++)
                {
                    Match.AdvanceOneTick();
                }

                Match.AdvanceOneTick();
                Match.AdvanceOneTick();
            }

            Assert.Equal(ExhibitionPhase.PlaySelection, Match.Snapshot.Phase);
        }

        internal bool TrySubmit(TeamSide team, ExhibitionCommandKind kind, string? play = null, KickIntent? kick = null)
        {
            ExhibitionSnapshot before = Match.Snapshot;
            bool toss = kind == ExhibitionCommandKind.ChooseCoinToss;
            long seq = _sequences[(int)team] + 1;
            var cmd = new ExhibitionCommand(ContractVersion.Current, before.MatchId, seq,
                new SimulationTick(before.GameTick.Value + 1), team, kind, play,
                toss ? CoinTossCall.Heads : null, toss ? CoinTossChoice.Receive : null, kick);
            if (!Match.Submit(team, cmd))
            {
                return false;
            }

            _sequences[(int)team] = seq;
            return true;
        }

        internal ExhibitionCommit Submit(TeamSide team, ExhibitionCommandKind kind, string? play = null, KickIntent? kick = null)
        {
            Assert.True(TrySubmit(team, kind, play, kick), $"{kind} rejected in {Match.Snapshot.Phase}.");
            return Match.AdvanceOneTick();
        }

        internal ExhibitionCommit Snap(string offense = "qb-kneel")
        {
            TeamSide team = Match.Snapshot.Possession;
            Submit(team, ExhibitionCommandKind.SelectOffensePlay, offense);
            Submit(ScrimmageSpots.Other(team), ExhibitionCommandKind.SelectDefensePlay, RulesFixture.Defense.Id);
            return Submit(team, ExhibitionCommandKind.Snap);
        }

        internal ExhibitionCommit ToWhistle()
        {
            for (int i = 0; i < 1600; i++)
            {
                ExhibitionCommit commit = Match.AdvanceOneTick();
                if (commit.After.Phase == ExhibitionPhase.DeadBall)
                {
                    return commit;
                }
            }

            throw new InvalidOperationException("Play did not reach whistle.");
        }

        internal void AdministerWarning()
        {
            Snap("qb-spike");
            Progression.SetNextRunningTick(WarningTicks + 1);
            ToWhistle();
            Match.AdvanceOneTick();
            Match.AdvanceOneTick();
        }

        public void Dispose() => Match.Dispose();
    }

    private sealed class BoundaryProgression(int quarter) : IGameProgression
    {
        private readonly BaselineGameProgression _baseline = new();
        private int? _next;

        internal void SetNextRunningTick(int ticks) => _next = ticks;

        public GameClockState TickClock(GameClockState clock)
        {
            if (clock.Running && clock.Quarter < quarter)
            {
                return clock with { RemainingTicks = 0, Running = false };
            }

            if (clock.Running && _next is int ticks)
            {
                _next = null;
                return clock with { RemainingTicks = ticks, Running = ticks > 0 };
            }

            return _baseline.TickClock(clock);
        }

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign) =>
            _baseline.StartSeries(yardsFromOwnGoal, attackSign);

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _baseline.NextDown(previous, ruling);
    }

    private sealed class FixedKickoff : ISpecialTeamsResolver
    {
        public KickOutcomeSnapshot Resolve(KickResolutionContext context) => new(context.Intent.Kind,
            30, 0.7f, 8, 2, Vector3.Zero, null, null, KickResultKind.Touchback35, 0,
            ScrimmageSpots.WorldX(35, -context.KickingAttackSign));
    }
}

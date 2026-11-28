// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Stats;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Simulation.Teams;
using Xunit;

namespace OpenGridiron.Tests.Stats;

/// <summary>Issues #8 and #10: per-call usage, previous-down matchup and defensive pre-call information.</summary>
public sealed class PlayCallLogTests
{
    [Fact]
    public void FullAiGameCallUsageReconcilesWithTheBoxScoreAndPreviousCallMatchesTheRuling()
    {
        var config = new ExhibitionConfig(
            HomeTeamId: "ironworks-forge",
            AwayTeamId: "cascadia-timber",
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 808,
            QuarterLengthSeconds: 180,
            OvertimeEnabled: false);
        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config);
        ExhibitionMatch match = bundle.Match;
        ExhibitionStatsRecorder stats = bundle.Stats;

        ExecutedPlayCall? expected = null;
        int scrimmageRulings = 0;
        int kickRulings = 0;
        for (int tick = 0; tick < 200_000 && match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
        {
            ExhibitionCommit commit = match.AdvanceOneTick();
            // The recorder skips dead-ball fouls before a snap (no history and no play), since neither call ran.
            if (commit.Play is { } play && commit.Before.GameTick != commit.After.GameTick &&
                (!play.History.IsDefaultOrEmpty || play.Ruling.OutcomeKind != PlayOutcomeKind.NoPlay))
            {
                ExecutedPlayCall? last = stats.GetLastExecutedCall();
                Assert.NotNull(last);
                Assert.Equal(play.Offense, last.Offense);
                Assert.Equal(play.Ruling.OutcomeKind, last.Outcome);
                if (play.Kick is null)
                {
                    // The executed call is the authority's selection on the ruling tick, never the next huddle's.
                    Assert.Equal(commit.Before.SelectedOffensePlayId, last.OffensePlayId);
                    Assert.Equal(commit.Before.SelectedDefensePlayId, last.DefensePlayId);
                    scrimmageRulings++;
                }
                else
                {
                    Assert.Equal(play.Kick.Kind, last.Kick);
                    Assert.Null(last.OffensePlayId);
                    Assert.Null(last.DefensePlayId);
                    kickRulings++;
                }

                expected = last;
            }

            // Between rulings the previous matchup is stable; selecting the next calls never changes it.
            Assert.Equal(expected, stats.GetLastExecutedCall());
        }

        Assert.Equal(ExhibitionPhase.Final, match.Snapshot.Phase);
        Assert.True(scrimmageRulings > 20, $"Only {scrimmageRulings} scrimmage rulings.");
        Assert.True(kickRulings > 0);

        ExhibitionBoxScore box = stats.BuildBoxScore();
        foreach (TeamSide team in new[] { TeamSide.Home, TeamSide.Away })
        {
            TeamGameStats teamStats = team == TeamSide.Home ? box.Home : box.Away;
            TeamSide opponent = team == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
            ImmutableArray<PlayCallUsage> offense = stats.GetPlayCallUsage(team, offense: true);
            ImmutableArray<PlayCallUsage> opponentDefense = stats.GetPlayCallUsage(opponent, offense: false);

            Assert.NotEmpty(offense);
            Assert.Equal(teamStats.Plays, offense.Sum(static u => u.OfficialPlays));
            Assert.Equal(teamStats.TotalYards, offense.Sum(static u => u.TotalYards), 0.05);
            Assert.Equal(teamStats.Plays, opponentDefense.Sum(static u => u.OfficialPlays));
            Assert.Equal(teamStats.TotalYards, opponentDefense.Sum(static u => u.TotalYards), 0.05);
            foreach (PlayCallUsage usage in offense.Concat(opponentDefense))
            {
                Assert.Equal(usage.Calls, usage.OfficialPlays + usage.NoPlays);
                Assert.True(match.OffensePlaybook.ContainsKey(usage.PlayId) || match.DefensePlaybook.ContainsKey(usage.PlayId));
            }

            // Stable order: most calls first, ordinal ID tie break.
            for (int i = 1; i < offense.Length; i++)
            {
                Assert.True(offense[i - 1].Calls > offense[i].Calls ||
                    offense[i - 1].Calls == offense[i].Calls &&
                    string.CompareOrdinal(offense[i - 1].PlayId, offense[i].PlayId) < 0);
            }
        }

        // The printed match report shows the same play totals that the call usage reconciles to.
        int homeCalls = stats.GetPlayCallUsage(TeamSide.Home, offense: true).Sum(static u => u.OfficialPlays);
        int awayCalls = stats.GetPlayCallUsage(TeamSide.Away, offense: true).Sum(static u => u.OfficialPlays);
        string report = GameReportExporter.FormatSummaryText(box, match.Snapshot, bundle.HomeTeam, bundle.AwayTeam);
        string playsRow = report.Split('\n').Select(static line => line.TrimEnd('\r'))
            .Single(static line => line.StartsWith("Plays ", StringComparison.Ordinal));
        string[] cells = playsRow.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(homeCalls.ToString(System.Globalization.CultureInfo.InvariantCulture), cells[^2]);
        Assert.Equal(awayCalls.ToString(System.Globalization.CultureInfo.InvariantCulture), cells[^1]);
    }

    [Fact]
    public void PreviousMatchupUsesTheAudibledCallThatActuallyRan()
    {
        using var scenario = new HumanOffenseScenario();
        TeamSide offense = scenario.Match.Snapshot.Possession;
        scenario.Submit(offense, ExhibitionCommandKind.SelectOffensePlay, "shotgun-slants");
        scenario.AdvanceUntil(ExhibitionPhase.PreSnap);
        ExecutedPlayCall? opening = scenario.Stats.GetLastExecutedCall();
        Assert.True(opening is null || opening.Kick is not null, "Only the opening kick may precede the first snap.");

        scenario.Submit(offense, ExhibitionCommandKind.Audible, "shotgun-inside-zone");
        Assert.Equal("shotgun-inside-zone", scenario.Match.Snapshot.SelectedOffensePlayId);
        string? defenseCall = scenario.Match.Snapshot.SelectedDefensePlayId;
        Assert.NotNull(defenseCall);

        scenario.Submit(offense, ExhibitionCommandKind.Snap);
        ExecutedPlayCall last = scenario.RunToRuling();

        Assert.Equal("shotgun-inside-zone", last.OffensePlayId);
        Assert.Equal(defenseCall, last.DefensePlayId);
        Assert.Equal(offense, last.Offense);

        PlayCallUsage usage = Assert.Single(scenario.Stats.GetPlayCallUsage(offense, offense: true));
        Assert.Equal("shotgun-inside-zone", usage.PlayId);
        Assert.Equal(1, usage.Calls);
        Assert.DoesNotContain(scenario.Stats.GetPlayCallUsage(offense, offense: true),
            static u => u.PlayId == "shotgun-slants");
    }

    [Fact]
    public void DefensivePublicInfoShowsPersonnelButNeverTheOffensiveCall()
    {
        using var scenario = new HumanOffenseScenario();
        IReadOnlyDictionary<string, PlayDefinition> book = scenario.Match.OffensePlaybook;

        DefensiveCallPublicInfo huddling = PlayCallerPublicInfo.ForDefense(scenario.Match.Snapshot, book);
        Assert.Equal(DefensiveCallContext.OffenseHuddling, huddling.Context);
        Assert.Null(huddling.Personnel);

        TeamSide offense = scenario.Match.Snapshot.Possession;
        scenario.Submit(offense, ExhibitionCommandKind.SelectOffensePlay, "shotgun-slants");
        ExhibitionSnapshot selected = scenario.Match.Snapshot;
        Assert.Equal("shotgun-slants", selected.SelectedOffensePlayId);

        DefensiveCallPublicInfo info = PlayCallerPublicInfo.ForDefense(selected, book);
        Assert.Equal(DefensiveCallContext.PersonnelOnField, info.Context);
        Assert.Equal(PersonnelGrouping.FromPlay(book["shotgun-slants"]), info.Personnel);
        PersonnelGrouping personnel = info.Personnel ?? throw new InvalidOperationException("Personnel missing.");
        Assert.Equal(5, personnel.RunningBacks + personnel.TightEnds + personnel.Receivers);

        // The projection exposes no identity of the live call: neither its ID nor its display name.
        string rendered = info.ToString();
        Assert.DoesNotContain("shotgun-slants", rendered, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(book["shotgun-slants"].Name, rendered, StringComparison.OrdinalIgnoreCase);
        Assert.All(typeof(DefensiveCallPublicInfo).GetProperties(),
            static property => Assert.NotEqual(typeof(string), property.PropertyType));

        // Two calls that share personnel are indistinguishable to the defense.
        PlayDefinition sameGroup = book.Values.First(play =>
            play.Id != "shotgun-slants" && PersonnelGrouping.FromPlay(play) == info.Personnel);
        DefensiveCallPublicInfo other = PlayCallerPublicInfo.ForDefense(selected with { SelectedOffensePlayId = sameGroup.Id }, book);
        Assert.Equal(info, other);

        DefensiveCallPublicInfo kickoff = PlayCallerPublicInfo.ForDefense(
            selected with { DownDistance = selected.DownDistance with { IsKickoff = true } }, book);
        Assert.Equal(DefensiveCallContext.Kickoff, kickoff.Context);
        Assert.Null(kickoff.Personnel);
    }

    [Theory]
    [InlineData("goal-line-power")]
    [InlineData("qb-kneel")]
    [InlineData("shotgun-slants")]
    public void DefensivePublicInfoCoversGoalLineKneelAndOrdinaryPersonnel(string offenseCall)
    {
        using var scenario = new HumanOffenseScenario();
        IReadOnlyDictionary<string, PlayDefinition> book = scenario.Match.OffensePlaybook;
        PlayDefinition call = book[offenseCall];
        ExhibitionSnapshot snapshot = scenario.Match.Snapshot with { SelectedOffensePlayId = offenseCall };

        DefensiveCallPublicInfo info = PlayCallerPublicInfo.ForDefense(snapshot, book);
        Assert.Equal(DefensiveCallContext.PersonnelOnField, info.Context);
        Assert.Equal(PersonnelGrouping.FromPlay(call), info.Personnel);
        Assert.DoesNotContain(offenseCall, info.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(call.Name, info.ToString(), StringComparison.OrdinalIgnoreCase);

        // On a try, the defense knows the phase and personnel; on a kickoff (including onside) only the phase.
        DefensiveCallPublicInfo tryInfo = PlayCallerPublicInfo.ForDefense(
            snapshot with { DownDistance = snapshot.DownDistance with { IsTryAttempt = true } }, book);
        Assert.Equal(DefensiveCallContext.TryAttempt, tryInfo.Context);
        Assert.Equal(info.Personnel, tryInfo.Personnel);
        DefensiveCallPublicInfo kickoff = PlayCallerPublicInfo.ForDefense(
            snapshot with { DownDistance = snapshot.DownDistance with { IsKickoff = true } }, book);
        Assert.Equal(new DefensiveCallPublicInfo(DefensiveCallContext.Kickoff, null), kickoff);
    }

    [Fact]
    public void GoalLinePersonnelDiffersFromOrdinaryPersonnel()
    {
        using var scenario = new HumanOffenseScenario();
        PersonnelGrouping ordinary = PersonnelGrouping.FromPlay(scenario.Match.OffensePlaybook["shotgun-slants"]);
        PersonnelGrouping goalLine = PersonnelGrouping.FromPlay(scenario.Match.OffensePlaybook["goal-line-power"]);
        Assert.Equal("11", ordinary.Code);
        Assert.NotEqual(ordinary, goalLine);
        Assert.True(goalLine.Receivers < ordinary.Receivers);
    }

    [Fact]
    public void KeyPlayersRankBallCarrierFirstAndReportCondition()
    {
        using var scenario = new HumanOffenseScenario();
        TeamSide offense = scenario.Match.Snapshot.Possession;
        PlayDefinition run = scenario.Match.OffensePlaybook["shotgun-inside-zone"];
        DepthChartResolution? lineup = scenario.Match.PreviewLineup(offense, run, isOffense: true);
        Assert.NotNull(lineup);

        ImmutableArray<KeyPlayerCondition> key = PlayCallerPublicInfo.KeyPlayers(
            lineup, scenario.Match.GetTeamCondition(offense));
        Assert.Equal(3, key.Length);
        Assert.Contains(run.Assignments, a => a.Slot == key[0].Slot && a.Kind == AssignmentKind.Carry);
        Assert.Contains(key, static k => k.Role == PositionRole.Quarterback);
        Assert.Equal(key.Length, key.Select(static k => k.Slot).Distinct().Count());
        Assert.All(key, static k => Assert.InRange(k.Stamina, 0f, 1f));
        Assert.True(key.SequenceEqual(PlayCallerPublicInfo.KeyPlayers(lineup, scenario.Match.GetTeamCondition(offense))));

        PlayDefinition defense = scenario.Match.DefensePlaybook.Values.First(static p =>
            p.Assignments.Any(static a => a.Kind == AssignmentKind.Rush));
        DepthChartResolution? defenseLineup = scenario.Match.PreviewLineup(
            ScrimmageSpots.Other(offense), defense, isOffense: false);
        Assert.NotNull(defenseLineup);
        Assert.Equal(3, PlayCallerPublicInfo.KeyPlayers(defenseLineup, null).Length);
    }

    private sealed class HumanOffenseScenario : IDisposable
    {
        private readonly ExhibitionSessionBundle _bundle;
        private readonly long[] _sequences = new long[2];

        internal HumanOffenseScenario()
        {
            var config = new ExhibitionConfig(
                "cascadia-timber", "harbor-sentinels",
                ControlMode.Ai, ControlMode.Human,
                RulesetCatalog.Pro2025,
                Seed: 1919,
                QuarterLengthSeconds: 360,
                OvertimeEnabled: false);
            _bundle = ExhibitionFactory.Create(config);
            for (int i = 0; i < 3000 &&
                 (Match.Snapshot.Phase != ExhibitionPhase.PlaySelection || Match.Snapshot.DownDistance.IsKickoff); i++)
            {
                ExhibitionSnapshot snap = Match.Snapshot;
                if (snap.Phase == ExhibitionPhase.CoinToss)
                {
                    Submit(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss);
                }
                else if (snap.DownDistance.IsKickoff && snap.KickingTeam == TeamSide.Away &&
                    snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap)
                {
                    Submit(TeamSide.Away, ExhibitionCommandKind.KickIntent,
                        kick: new KickIntent(KickKind.Kickoff, 0.9f, 0f, 0.76f));
                }
                else
                {
                    Match.AdvanceOneTick();
                }
            }

            Assert.Equal(ExhibitionPhase.PlaySelection, Match.Snapshot.Phase);
            Assert.Equal(TeamSide.Away, Match.Snapshot.Possession);
        }

        internal ExhibitionMatch Match => _bundle.Match;

        internal ExhibitionStatsRecorder Stats => _bundle.Stats;

        internal ExhibitionCommit Submit(TeamSide team, ExhibitionCommandKind kind, string? playId = null, KickIntent? kick = null)
        {
            ExhibitionSnapshot snap = Match.Snapshot;
            bool toss = kind == ExhibitionCommandKind.ChooseCoinToss;
            long seq = _sequences[(int)team] + 1;
            var command = new ExhibitionCommand(ContractVersion.Current, snap.MatchId, seq,
                new SimulationTick(snap.GameTick.Value + 1), team, kind, playId,
                toss ? CoinTossCall.Heads : null, toss ? CoinTossChoice.Receive : null, kick);
            Assert.True(Match.Submit(team, command), $"{kind} rejected in {snap.Phase}.");
            _sequences[(int)team] = seq;
            return Match.AdvanceOneTick();
        }

        internal void AdvanceUntil(ExhibitionPhase phase)
        {
            for (int i = 0; i < 600 && Match.Snapshot.Phase != phase; i++)
            {
                Match.AdvanceOneTick();
            }

            Assert.Equal(phase, Match.Snapshot.Phase);
        }

        internal ExecutedPlayCall RunToRuling()
        {
            for (int i = 0; i < 4000; i++)
            {
                ExhibitionCommit commit = Match.AdvanceOneTick();
                if (commit.Play is not null && Stats.GetLastExecutedCall() is { } last)
                {
                    return last;
                }
            }

            throw new InvalidOperationException("The snapped play never reached a ruling.");
        }

        public void Dispose() => _bundle.Dispose();
    }
}

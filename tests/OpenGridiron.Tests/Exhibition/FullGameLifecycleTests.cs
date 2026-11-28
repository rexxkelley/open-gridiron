// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Stats;
using OpenGridiron.Tests.Rules;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>
/// End-to-end exhibition lifecycle evidence: every scoring method, clock and down transitions, penalties,
/// special teams, overtime, admission rejection, rematch cleanup and exact replay.
/// </summary>
public sealed class FullGameLifecycleTests
{
    private const int MaximumTicks = 120_000;

    [Fact]
    public void RegulationGameReconcilesScoreClockDownsPhasesAndBoxScore()
    {
        // Seeded coverage game: it must contain a turnover, first down, penalty and two-minute warning.
        // Live place kicks (#42) changed the seed-20260201 game into one without a turnover.
        var config = new ExhibitionConfig("ironworks-forge", "cascadia-timber", ControlMode.Ai,
            ControlMode.Ai, RulesetCatalog.Pro2025, Seed: 20260202, QuarterLengthSeconds: 300,
            OvertimeEnabled: false);
        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config);
        ExhibitionMatch match = bundle.Match;
        bool sawClockStopped = false;
        bool sawPossessionChange = false;
        bool sawFirstDown = false;
        bool sawPenalty = false;
        bool sawWarningFlag = false;
        int? thirdQuarterHomeTimeouts = null;
        bool sawSecondHalfKickoff = false;
        bool submittedShortKick = false;
        var quarters = new HashSet<int>();
        var possessions = new HashSet<TeamSide>();
        for (int tick = 0; tick < MaximumTicks && match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
        {
            ExhibitionSnapshot before = match.Snapshot;
            if (!submittedShortKick && before.DownDistance.IsKickoff && before.KickingTeam is { } kicking &&
                before.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap)
            {
                // Exercise enforcement even when the coach's normal kicks all reach the landing zone.
                Assert.True(match.Submit(kicking, new ExhibitionCommand(1, before.MatchId, 1,
                    new SimulationTick(before.GameTick.Value + 1), kicking, ExhibitionCommandKind.KickIntent,
                    Kick: new KickIntent(KickKind.Kickoff, 0.45f, 0, 0.55f))));
                submittedShortKick = true;
            }

            ExhibitionCommit commit = match.AdvanceOneTick();
            ExhibitionSnapshot after = commit.After;
            Assert.InRange(after.DownDistance.Down, 1, 4);
            Assert.InRange(after.GameClock.RemainingTicks, 0, after.GameClock.QuarterLengthTicks);
            Assert.True(after.Score.HomeScore >= 0 && after.Score.AwayScore >= 0);
            quarters.Add(after.GameClock.Quarter);
            possessions.Add(after.Possession);
            sawClockStopped |= commit.Before.GameClock.Running && !after.GameClock.Running &&
                after.Phase is ExhibitionPhase.BetweenPlays or ExhibitionPhase.DeadBall;
            sawPossessionChange |= commit.Events.Any(static fact =>
                fact.Kind is ExhibitionEventKind.Turnover or ExhibitionEventKind.TurnoverOnDowns or
                    ExhibitionEventKind.Touchback);
            sawFirstDown |= commit.Events.Any(static fact => fact.Kind == ExhibitionEventKind.FirstDown);
            sawPenalty |= commit.Events.Any(static fact =>
                fact.Kind is ExhibitionEventKind.PenaltyEnforced or ExhibitionEventKind.PenaltyDeclined);
            sawWarningFlag |= after.GameClock.TwoMinuteWarningTriggered;
            if (after.GameClock.Quarter == 3 && thirdQuarterHomeTimeouts is null)
            {
                thirdQuarterHomeTimeouts = after.Score.HomeTimeouts;
            }

            sawSecondHalfKickoff |= after.GameClock.Quarter == 3 &&
                commit.Play is { StartingSituation.IsKickoff: true } &&
                commit.Play.Ruling.OutcomeKind != PlayOutcomeKind.NoPlay;
        }

        ExhibitionSnapshot final = match.Snapshot;
        Assert.Equal(ExhibitionPhase.Final, final.Phase);
        Assert.Equal(4, quarters.Count);
        Assert.Equal(2, possessions.Count);
        Assert.True(sawClockStopped, "No clock-stopping ruling was observed.");
        Assert.True(sawPossessionChange, "No possession change was observed.");
        Assert.True(sawFirstDown, "No first down was observed.");
        Assert.True(sawPenalty, "No accepted or declined penalty was observed.");
        Assert.True(sawWarningFlag, "No quarter reached the two-minute warning boundary.");
        Assert.Equal(3, thirdQuarterHomeTimeouts);
        Assert.True(sawSecondHalfKickoff, "The second half did not start with a kickoff.");
        Assert.Equal(4, match.Events.Count(static fact => fact.Kind == ExhibitionEventKind.QuarterEnded));
        Assert.Single(match.Events, static fact => fact.Kind == ExhibitionEventKind.Halftime);
        Assert.Single(match.Events, static fact => fact.Kind == ExhibitionEventKind.GameFinal);
        Assert.True(final.PlayNumber > 40);

        foreach (TeamSide team in new[] { TeamSide.Home, TeamSide.Away })
        {
            int score = team == TeamSide.Home ? final.Score.HomeScore : final.Score.AwayScore;
            int eventPoints = match.Events
                .Where(fact => fact.Kind == ExhibitionEventKind.PlayRuled && fact.Ruling?.ScoringTeam == team)
                .Sum(static fact => fact.Ruling!.PointsAwarded);
            int quarterPoints = (team == TeamSide.Home ? final.Score.HomeQuarterScores : final.Score.AwayQuarterScores)
                .Sum();
            Assert.Equal(score, eventPoints);
            Assert.Equal(score, quarterPoints);
        }

        ExhibitionBoxScore box = bundle.Stats.BuildBoxScore();
        Assert.Equal(final.Score.HomeScore, box.Score.HomeScore);
        Assert.Equal(final.Score.AwayScore, box.Score.AwayScore);
        Assert.Equal(final.Score.HomeScore + final.Score.AwayScore, box.ScoringPlays.Sum(static play => play.Points));
        Assert.True(box.Home.Plays > 20 && box.Away.Plays > 20);
        Assert.Equal(box.Home.NetPassingYards + box.Home.RushingYards, box.Home.TotalYards, precision: 2);
        Assert.Equal(box.Away.NetPassingYards + box.Away.RushingYards, box.Away.TotalYards, precision: 2);
        Assert.Contains(box.Drives, static drive => drive.Plays > 0);
        Assert.All(box.Drives, static drive =>
        {
            Assert.True(drive.Plays >= 0);
            Assert.True(drive.TimeOfPossessionTicks >= 0);
            Assert.True(float.IsFinite(drive.Yards));
        });
    }

    [Fact]
    public void KickoffReturnTouchdownAndExtraPointAreScoredAndLogged()
    {
        var coach = new ScriptedCoach("shotgun-slants", "cover3") { TryOption = TryOption.ExtraPoint };
        using var match = new ExhibitionMatch(Config(), [RulesFixture.Offense], [RulesFixture.Defense],
            coach: coach, specialTeams: new ScoringKicks(kickoffTouchdown: true));
        RunUntil(match, static snapshot => snapshot.Phase == ExhibitionPhase.Final ||
            (snapshot.Score.HomeScore + snapshot.Score.AwayScore >= 7 &&
                snapshot.LastRuling?.ScoringKind == ScoringKind.ExtraPoint), MaximumTicks);
        Assert.Contains(match.Events, static fact => fact.Kind == ExhibitionEventKind.Touchdown);
        Assert.Contains(match.Events, static fact => fact.Kind == ExhibitionEventKind.ExtraPointGood);
        Assert.Equal(7, match.Snapshot.Score.HomeScore + match.Snapshot.Score.AwayScore);
        Assert.Equal(7, match.Events.Where(static fact => fact.Kind == ExhibitionEventKind.PlayRuled)
            .Sum(static fact => fact.Ruling!.PointsAwarded));
    }

    [Fact]
    public void ScrimmageTouchdownAndTwoPointConversionAreScored()
    {
        var coach = new ScriptedCoach("shotgun-qb-draw", "cover3-deep");
        using var match = new ExhibitionMatch(Config(),
            [LoadPlay("shotgun-qb-draw.offense.json")], [DeepDefense()],
            progression: new FixedStartProgression(95), coach: coach);
        RunUntil(match, static snapshot => snapshot.LastRuling?.ScoringKind == ScoringKind.TwoPoint ||
            snapshot.Phase == ExhibitionPhase.Final, MaximumTicks);
        Assert.Contains(match.Events, static fact => fact.Kind == ExhibitionEventKind.Touchdown);
        Assert.Contains(match.Events, static fact => fact.Kind == ExhibitionEventKind.TwoPointGood);
        // Every point on the board is a committed touchdown or two-point conversion; the seeded drive may need
        // more than one try before the first conversion succeeds.
        int touchdowns = match.Events.Count(static fact => fact.Kind == ExhibitionEventKind.Touchdown);
        int conversions = match.Events.Count(static fact => fact.Kind == ExhibitionEventKind.TwoPointGood);
        Assert.Equal(1, conversions);
        Assert.Equal(6 * touchdowns + 2 * conversions, match.Snapshot.Score.HomeScore + match.Snapshot.Score.AwayScore);
    }

    [Fact]
    public void FieldGoalAndPuntSpecialTeamsOutcomesAreResolved()
    {
        var coach = new ScriptedCoach("shotgun-slants", "cover3") { Kick = KickKind.FieldGoal };
        using var match = new ExhibitionMatch(Config(), [RulesFixture.Offense], [RulesFixture.Defense],
            coach: coach, specialTeams: new ScoringKicks(kickoffTouchdown: false));
        RunUntil(match, static snapshot => snapshot.Phase == ExhibitionPhase.Final ||
            snapshot.Score.HomeScore + snapshot.Score.AwayScore >= 3, MaximumTicks);
        Assert.Contains(match.Events, static fact => fact.Kind == ExhibitionEventKind.FieldGoalGood);
        Assert.Equal(3, match.Snapshot.Score.HomeScore + match.Snapshot.Score.AwayScore);

        var puntCoach = new ScriptedCoach("shotgun-slants", "cover3") { Kick = KickKind.Punt };
        using var puntMatch = new ExhibitionMatch(Config(), [RulesFixture.Offense], [RulesFixture.Defense],
            coach: puntCoach, specialTeams: new ScoringKicks(kickoffTouchdown: false));
        ExhibitionPlayCommit? punt = null;
        for (int tick = 0; tick < MaximumTicks && punt is null; tick++)
        {
            ExhibitionCommit commit = puntMatch.AdvanceOneTick();
            if (commit.Play?.Kick?.Kind == KickKind.Punt)
            {
                punt = commit.Play;
            }
        }

        Assert.NotNull(punt);
        Assert.Equal(KickResultKind.Downed, punt!.Kick!.ResultKind);
    }

    [Fact]
    public void SafetyAwardsTwoPointsToTheDefenseAndFreeKicks()
    {
        PlayDefinition safetyDefense = RulesFixture.Defense with
        {
            Slots = [.. RulesFixture.Defense.Slots.Select(slot =>
                slot with { AlignmentMeters = new Vector2(18, -18 + slot.Slot) })]
        };
        var config = new ExhibitionConfig("home", "away", ControlMode.Human, ControlMode.Human,
            RulesetCatalog.Pro2025, Seed: 5, QuarterLengthSeconds: 120, OvertimeEnabled: false);
        using var match = new ExhibitionMatch(config, [RulesFixture.Offense], [safetyDefense],
            progression: new FixedStartProgression(5));
        AdvanceTo(match, static snapshot => snapshot.Phase == ExhibitionPhase.CoinToss);
        Assert.True(match.Submit(TeamSide.Away, Command(match.Snapshot, TeamSide.Away, 1,
            ExhibitionCommandKind.ChooseCoinToss) with
        {
            TossCall = CoinTossCall.Heads,
            TossChoice = CoinTossChoice.Kick
        }));
        AdvanceTo(match, static snapshot => snapshot.Phase == ExhibitionPhase.PlaySelection &&
            !snapshot.DownDistance.IsKickoff);
        TeamSide offense = match.Snapshot.Possession;
        TeamSide defense = Other(offense);
        Assert.True(match.Submit(offense, Command(match.Snapshot, offense, 1, ExhibitionCommandKind.SelectOffensePlay)
            with
        { PlayId = RulesFixture.Offense.Id }));
        match.AdvanceOneTick();
        Assert.True(match.Submit(defense, Command(match.Snapshot, defense, 2, ExhibitionCommandKind.SelectDefensePlay)
            with
        { PlayId = RulesFixture.Defense.Id }));
        match.AdvanceOneTick();
        Assert.True(match.Submit(offense, Command(match.Snapshot, offense, 2, ExhibitionCommandKind.Snap)));
        match.AdvanceOneTick();
        int direction = match.Snapshot.DownDistance.AttackSign;
        long sequence = 1;
        for (int tick = 0; tick < 2000 && match.Snapshot.Phase == ExhibitionPhase.LivePlay; tick++)
        {
            MatchSnapshot play = Assert.IsType<MatchSnapshot>(match.Snapshot.ActivePlaySnapshot);
            var envelope = new CommandEnvelope(ContractVersion.Current, play.MatchId, PlayDrill.Controller,
                sequence++, new SimulationTick(play.Tick.Value + 1), PlayDrill.QuarterbackId,
                new MoveIntent(-direction, 0, true));
            Assert.True(match.SubmitPlayer(offense, envelope).IsScheduled);
            match.AdvanceOneTick();
        }

        RunUntil(match, static snapshot => snapshot.LastRuling?.ScoringKind == ScoringKind.Safety ||
            snapshot.Phase == ExhibitionPhase.Final, 5000);
        Assert.Contains(match.Events, static fact => fact.Kind == ExhibitionEventKind.Safety);
        int safetyPoints = defense == TeamSide.Home
            ? match.Snapshot.Score.HomeScore
            : match.Snapshot.Score.AwayScore;
        Assert.Equal(2, safetyPoints);
    }

    [Fact]
    public void DownAndDistanceProgressesAndTurnoverOnDownsFlipsPossession()
    {
        PlayDefinition spike = RulesFixture.Offense with { Id = "qb-spike" };
        var coach = new ScriptedCoach("qb-spike", "cover3");
        using var match = new ExhibitionMatch(Config(), [spike], [RulesFixture.Defense],
            progression: new FixedStartProgression(50), coach: coach);
        var downs = new List<int>();
        bool turnoverChangedPossession = false;
        for (int tick = 0; tick < MaximumTicks; tick++)
        {
            int before = match.Snapshot.DownDistance.Down;
            ExhibitionCommit commit = match.AdvanceOneTick();
            if (commit.After.DownDistance.Down != before && !commit.After.DownDistance.IsKickoff)
            {
                downs.Add(commit.After.DownDistance.Down);
            }

            if (commit.Events.Any(static fact => fact.Kind == ExhibitionEventKind.TurnoverOnDowns))
            {
                turnoverChangedPossession = commit.After.Possession != commit.Before.Possession;
                break;
            }
        }

        Assert.Contains(2, downs);
        Assert.Contains(3, downs);
        Assert.Contains(4, downs);
        Assert.Contains(match.Events, static fact => fact.Kind == ExhibitionEventKind.TurnoverOnDowns);
        Assert.True(turnoverChangedPossession);
        Assert.Equal(1, match.Snapshot.DownDistance.Down);
    }

    [Fact]
    public void PenaltyAcceptEnforcesAndDeclinePreservesThePreviousSpot()
    {
        using ExhibitionMatch accepted = CreateDelayMatch(out ExhibitionSnapshot before);
        TeamSide deciding = Other(accepted.Snapshot.PendingPenalties[0].OffendingTeam);
        long decidingSequence = deciding == TeamSide.Away ? 2 : 1;
        Assert.True(accepted.Submit(deciding, Command(accepted.Snapshot, deciding, decidingSequence,
            ExhibitionCommandKind.AcceptPenalty)));
        ExhibitionSnapshot enforced = accepted.AdvanceOneTick().After;
        Assert.Contains(accepted.Events, static fact => fact.Kind == ExhibitionEventKind.PenaltyEnforced);
        Assert.Equal(1, enforced.DownDistance.Down);
        Assert.NotEqual(before.DownDistance.LineOfScrimmageYardsFromOwnGoal,
            enforced.DownDistance.LineOfScrimmageYardsFromOwnGoal);

        using ExhibitionMatch declined = CreateDelayMatch(out ExhibitionSnapshot declinedBefore);
        TeamSide decliner = Other(declined.Snapshot.PendingPenalties[0].OffendingTeam);
        long declinerSequence = decliner == TeamSide.Away ? 2 : 1;
        Assert.True(declined.Submit(decliner, Command(declined.Snapshot, decliner, declinerSequence,
            ExhibitionCommandKind.DeclinePenalty)));
        ExhibitionSnapshot preserved = declined.AdvanceOneTick().After;
        Assert.Contains(declined.Events, static fact => fact.Kind == ExhibitionEventKind.PenaltyDeclined);
        Assert.Equal(1, preserved.DownDistance.Down);
        Assert.Equal(declinedBefore.DownDistance.LineOfScrimmageYardsFromOwnGoal,
            preserved.DownDistance.LineOfScrimmageYardsFromOwnGoal, precision: 3);
    }

    [Fact]
    public void InvalidCommandsAreRejectedWithoutMutatingState()
    {
        var config = new ExhibitionConfig("home", "away", ControlMode.Human, ControlMode.Human,
            RulesetCatalog.Pro2025, Seed: 11, QuarterLengthSeconds: 120, OvertimeEnabled: false);
        using var match = new ExhibitionMatch(config, [RulesFixture.Offense], [RulesFixture.Defense]);
        string initial = match.Snapshot.StateHash;
        Assert.False(match.Submit(TeamSide.Home, Command(match.Snapshot, TeamSide.Home, 1,
            ExhibitionCommandKind.Snap)));
        Assert.Equal(initial, match.Snapshot.StateHash);

        AdvanceTo(match, static snapshot => snapshot.Phase == ExhibitionPhase.CoinToss);
        ExhibitionCommand toss = Command(match.Snapshot, TeamSide.Away, 1, ExhibitionCommandKind.ChooseCoinToss) with
        {
            TossCall = CoinTossCall.Heads,
            TossChoice = CoinTossChoice.Defer
        };
        Assert.False(match.Submit(TeamSide.Home, toss));
        Assert.False(match.Submit(TeamSide.Away, toss with { IntendedTick = new SimulationTick(match.Snapshot.GameTick.Value + 2) }));
        Assert.True(match.Submit(TeamSide.Away, toss));
        Assert.False(match.Submit(TeamSide.Away, toss));
        match.AdvanceOneTick();

        AdvanceTo(match, static snapshot => snapshot.Phase == ExhibitionPhase.PlaySelection &&
            !snapshot.DownDistance.IsKickoff);
        TeamSide offense = match.Snapshot.Possession;
        TeamSide defense = Other(offense);
        string beforeRejected = match.Snapshot.StateHash;
        Assert.False(match.Submit(defense, Command(match.Snapshot, defense, 2,
            ExhibitionCommandKind.SelectOffensePlay) with
        { PlayId = RulesFixture.Offense.Id }));
        Assert.False(match.Submit(offense, Command(match.Snapshot, offense, 1, ExhibitionCommandKind.Snap)));
        Assert.False(match.Submit(offense, Command(match.Snapshot, offense, 0,
            ExhibitionCommandKind.SelectOffensePlay) with
        { PlayId = RulesFixture.Offense.Id }));
        Assert.Equal(beforeRejected, match.Snapshot.StateHash);
        Assert.True(match.Submit(offense, Command(match.Snapshot, offense, 2,
            ExhibitionCommandKind.SelectOffensePlay) with
        { PlayId = RulesFixture.Offense.Id }));
        match.AdvanceOneTick();
        Assert.True(match.Submit(defense, Command(match.Snapshot, defense, 2,
            ExhibitionCommandKind.SelectDefensePlay) with
        { PlayId = RulesFixture.Defense.Id }));
        AdvanceTo(match, static snapshot => snapshot.Phase == ExhibitionPhase.PreSnap);
        Assert.False(match.Submit(defense, Command(match.Snapshot, defense, 3, ExhibitionCommandKind.Snap)));
        Assert.True(match.Submit(offense, Command(match.Snapshot, offense, 3, ExhibitionCommandKind.Snap)));
    }

    [Fact]
    public void RematchResetsScoreClockEventsAndStatistics()
    {
        var config = new ExhibitionConfig("ironworks-forge", "cascadia-timber", ControlMode.Ai,
            ControlMode.Ai, RulesetCatalog.Pro2025, Seed: 31337, QuarterLengthSeconds: 120,
            OvertimeEnabled: false);
        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config);
        RunUntil(bundle.Match, static snapshot => snapshot.Phase == ExhibitionPhase.Final, MaximumTicks);
        ExhibitionBoxScore finalBox = bundle.Stats.BuildBoxScore();
        Assert.True(finalBox.Home.Plays + finalBox.Away.Plays > 0);

        ExhibitionSnapshot final = bundle.Match.Snapshot;
        int nextMatchId = final.MatchId.Value + 1;
        Assert.True(bundle.Match.Submit(TeamSide.Home, Command(final, TeamSide.Home, 1,
            ExhibitionCommandKind.Rematch)));
        ExhibitionSnapshot reset = bundle.Match.AdvanceOneTick().After;
        Assert.Equal(ExhibitionPhase.Setup, reset.Phase);
        Assert.Equal(nextMatchId, reset.MatchId.Value);
        Assert.Equal(0, reset.Score.HomeScore + reset.Score.AwayScore);
        Assert.Equal(0, reset.PlayNumber);
        Assert.Equal(1, reset.GameClock.Quarter);
        Assert.Empty(bundle.Match.Events);

        bundle.Match.AdvanceOneTick();
        ExhibitionBoxScore fresh = bundle.Stats.BuildBoxScore();
        Assert.Equal(0, fresh.Score.HomeScore + fresh.Score.AwayScore);
        Assert.Equal(0, fresh.Home.Plays + fresh.Away.Plays);
        Assert.Empty(fresh.ScoringPlays);
        Assert.Empty(fresh.Drives);
    }

    [Fact]
    public void OvertimeBothTeamsPossessAndADecisiveScoreWins()
    {
        var coach = new ScriptedCoach("qb-kneel", "cover3") { OvertimeFieldGoals = true };
        using var match = new ExhibitionMatch(Config(overtime: true), [LoadPlay("qb-kneel.offense.json")],
            [RulesFixture.Defense], progression: new RegulationExpiryOvertimeProgression(), coach: coach,
            specialTeams: new OvertimeKicks(alwaysGood: true));
        RunUntil(match, static snapshot => snapshot.Phase == ExhibitionPhase.Overtime, MaximumTicks);
        var overtimePossessions = new HashSet<TeamSide>();
        for (int tick = 0; tick < MaximumTicks && match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
        {
            ExhibitionCommit commit = match.AdvanceOneTick();
            if (commit.After.GameClock.IsOvertime)
            {
                overtimePossessions.Add(commit.After.Possession);
            }
        }

        Assert.Equal(ExhibitionPhase.Final, match.Snapshot.Phase);
        Assert.Equal(2, overtimePossessions.Count);
        Assert.NotNull(match.Snapshot.Winner);
        Assert.False(match.Snapshot.IsTie);
        Assert.Contains(match.Events, static fact => fact.Kind == ExhibitionEventKind.OvertimeStarted);
    }

    [Fact]
    public void OvertimeExpirationCanEndTiedAfterBothTeamsPossess()
    {
        RulesetDefinition rules = RulesetCatalog.Pro2025 with
        {
            Id = "test-overtime-tie",
            OvertimePeriodLengthSeconds = 60
        };
        var config = new ExhibitionConfig("home", "away", ControlMode.Ai, ControlMode.Ai,
            rules, Seed: 78, QuarterLengthSeconds: 120, OvertimeEnabled: true);
        PlayDefinition kneel = RulesFixture.Offense with { Id = "qb-kneel" };
        var coach = new ScriptedCoach("qb-kneel", "cover3");
        using var match = new ExhibitionMatch(config, [kneel], [RulesFixture.Defense],
            progression: new RegulationExpiryOvertimeProgression(), coach: coach);
        var overtimePossessions = new HashSet<TeamSide>();
        for (int tick = 0; tick < MaximumTicks && match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
        {
            ExhibitionCommit commit = match.AdvanceOneTick();
            if (commit.After.GameClock.IsOvertime)
            {
                overtimePossessions.Add(commit.After.Possession);
            }
        }

        Assert.Equal(ExhibitionPhase.Final, match.Snapshot.Phase);
        Assert.True(match.Snapshot.IsTie);
        Assert.Equal(2, overtimePossessions.Count);
        Assert.Contains(match.Events, static fact => fact.Kind == ExhibitionEventKind.OvertimeStarted);
        Assert.Single(match.Events, static fact => fact.Kind == ExhibitionEventKind.GameFinal);
    }

    [Fact]
    public void LongerRegulationGameReachesOneWarningPerHalf()
    {
        var config = new ExhibitionConfig("home", "away", ControlMode.Ai, ControlMode.Ai,
            RulesetCatalog.Pro2025, Seed: 707, QuarterLengthSeconds: 180, OvertimeEnabled: false);
        using var match = new ExhibitionMatch(config, [RulesFixture.Offense], [RulesFixture.Defense]);
        RunUntil(match, static snapshot => snapshot.Phase == ExhibitionPhase.Final, MaximumTicks);
        Assert.Equal(2, match.Events.Count(static fact => fact.Kind == ExhibitionEventKind.TwoMinuteWarning));
        Assert.Equal(4, match.Events.Count(static fact => fact.Kind == ExhibitionEventKind.QuarterEnded));
        Assert.True(match.Snapshot.GameClock.TwoMinuteWarningTriggered);
    }

    [Fact]
    public void TiedRegulationEndsTiedWhenOvertimeIsDisabled()
    {
        var coach = new ScriptedCoach("qb-kneel", "cover3") { OvertimeFieldGoals = true };
        using var match = new ExhibitionMatch(Config(), [LoadPlay("qb-kneel.offense.json")],
            [RulesFixture.Defense], progression: new RegulationExpiryProgression(), coach: coach,
            specialTeams: new OvertimeKicks(alwaysGood: true));
        RunUntil(match, static snapshot => snapshot.Phase == ExhibitionPhase.Final, MaximumTicks);
        Assert.True(match.Snapshot.IsTie);
        Assert.Null(match.Snapshot.Winner);
        Assert.Equal(match.Snapshot.Score.HomeScore, match.Snapshot.Score.AwayScore);
        Assert.DoesNotContain(match.Events, static fact => fact.Kind == ExhibitionEventKind.OvertimeStarted);
    }

    [Fact]
    public void ExactReplayMatchesEveryTickEventAndFinalBoxScore()
    {
        var config = new ExhibitionConfig("sunbelt-zephyrs", "harbor-sentinels", ControlMode.Ai,
            ControlMode.Ai, RulesetCatalog.Pro2025, Seed: 424242, QuarterLengthSeconds: 120,
            OvertimeEnabled: true);
        using ExhibitionSessionBundle first = ExhibitionFactory.Create(config);
        using ExhibitionSessionBundle second = ExhibitionFactory.Create(config);
        for (int tick = 0; tick < MaximumTicks && first.Match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
        {
            ExhibitionCommit a = first.Match.AdvanceOneTick();
            ExhibitionCommit b = second.Match.AdvanceOneTick();
            Assert.Equal(a.After.StateHash, b.After.StateHash);
            Assert.Equal(EventKeys(a.Events), EventKeys(b.Events));
        }

        ExhibitionSnapshot firstFinal = first.Match.Snapshot;
        ExhibitionSnapshot secondFinal = second.Match.Snapshot;
        Assert.Equal(ExhibitionPhase.Final, firstFinal.Phase);
        Assert.Equal(firstFinal.StateHash, secondFinal.StateHash);
        Assert.Equal(firstFinal.Score.HomeScore, secondFinal.Score.HomeScore);
        Assert.Equal(firstFinal.Score.AwayScore, secondFinal.Score.AwayScore);
        Assert.Equal(EventKeys(first.Match.Events), EventKeys(second.Match.Events));
        string firstJson = GameReportExporter.ExportJson(first.Stats.BuildBoxScore(), firstFinal,
            first.HomeTeam, first.AwayTeam);
        string secondJson = GameReportExporter.ExportJson(second.Stats.BuildBoxScore(), secondFinal,
            second.HomeTeam, second.AwayTeam);
        Assert.Equal(firstJson, secondJson);
    }

    private static ExhibitionConfig Config(bool overtime = false) =>
        new("home", "away", ControlMode.Ai, ControlMode.Ai, RulesetCatalog.Pro2025, Seed: 77,
            QuarterLengthSeconds: 120, OvertimeEnabled: overtime);

    private static TeamSide Other(TeamSide team) => team == TeamSide.Home ? TeamSide.Away : TeamSide.Home;

    private static ExhibitionCommand Command(ExhibitionSnapshot snapshot, TeamSide team, long sequence,
        ExhibitionCommandKind kind) =>
        new(1, snapshot.MatchId, sequence, new SimulationTick(snapshot.GameTick.Value + 1), team, kind);

    private static IEnumerable<(long Tick, int Ordinal, ExhibitionEventKind Kind, TeamSide? Team, string? Detail,
        PlayOutcomeKind? Outcome, ScoringKind? Scoring, int Points, PenaltyKind? Penalty, TeamSide? PenaltyTeam,
        float PenaltyYards)> EventKeys(IEnumerable<ExhibitionEvent> events) => events.Select(static fact =>
        (
            fact.Tick.Value,
            fact.Ordinal,
            fact.Kind,
            fact.Team,
            fact.Detail,
            fact.Ruling?.OutcomeKind,
            fact.Ruling?.ScoringKind,
            fact.Ruling?.PointsAwarded ?? 0,
            fact.Penalty?.Kind,
            fact.Penalty?.OffendingTeam,
            fact.Penalty?.Yardage ?? 0
        ));

    private static void RunUntil(ExhibitionMatch match, Func<ExhibitionSnapshot, bool> ready, int maximumTicks)
    {
        for (int tick = 0; tick < maximumTicks && !ready(match.Snapshot); tick++)
        {
            match.AdvanceOneTick();
        }

        Assert.True(ready(match.Snapshot),
            $"Expected condition was not reached; phase={match.Snapshot.Phase} " +
            $"quarter={match.Snapshot.GameClock.Quarter} tick={match.Snapshot.GameTick.Value}.");
    }

    private static void AdvanceTo(ExhibitionMatch match, Func<ExhibitionSnapshot, bool> ready)
    {
        for (int tick = 0; tick < 20_000 && !ready(match.Snapshot); tick++)
        {
            match.AdvanceOneTick();
        }

        Assert.True(ready(match.Snapshot), $"Expected phase was not reached; current phase={match.Snapshot.Phase}.");
    }

    private static ExhibitionMatch CreateDelayMatch(out ExhibitionSnapshot before)
    {
        RulesetDefinition rules = RulesetCatalog.Pro2025 with
        {
            Id = "test-delay-decline",
            StandardPlayClockSeconds = 3,
            AdministrativePlayClockSeconds = 2
        };
        var config = new ExhibitionConfig("home", "away", ControlMode.Human, ControlMode.Human,
            rules, Seed: 19, QuarterLengthSeconds: 120, OvertimeEnabled: false);
        var match = new ExhibitionMatch(config, [RulesFixture.Offense], [RulesFixture.Defense]);
        AdvanceTo(match, static snapshot => snapshot.Phase == ExhibitionPhase.CoinToss);
        Assert.True(match.Submit(TeamSide.Away, Command(match.Snapshot, TeamSide.Away, 1,
            ExhibitionCommandKind.ChooseCoinToss) with
        {
            TossCall = CoinTossCall.Heads,
            TossChoice = CoinTossChoice.Defer
        }));
        AdvanceTo(match, static snapshot => snapshot.Phase == ExhibitionPhase.PenaltyEnforcement);
        before = match.Snapshot;
        return match;
    }

    private static PlayDefinition LoadPlay(string name)
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string path = Path.Combine(directory.FullName, "content", "base", "plays", name);
            if (File.Exists(path))
            {
                return PlaybookLoader.LoadFile(path);
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("Base play fixture was not found.", name);
    }

    private static PlayDefinition DeepDefense()
    {
        PlayDefinition defense = RulesFixture.Defense;
        return defense with
        {
            Id = "cover3-deep",
            Slots = [.. defense.Slots.Select(slot =>
                slot with { AlignmentMeters = new Vector2(slot.AlignmentMeters.X + 25, slot.AlignmentMeters.Y) })]
        };
    }

    private sealed class FixedStartProgression(float startYards) : IGameProgression
    {
        private readonly ExhibitionGameProgression _baseline = new(RulesetCatalog.Pro2025);

        public GameClockState TickClock(GameClockState clock) => _baseline.TickClock(clock);

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign) =>
            _baseline.StartSeries(startYards, attackSign);

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _baseline.NextDown(previous, ruling);
    }

    private sealed class RegulationExpiryProgression : IGameProgression
    {
        private readonly ExhibitionGameProgression _baseline = new(RulesetCatalog.Pro2025);

        public GameClockState TickClock(GameClockState clock) => clock with { RemainingTicks = 0, Running = false };

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign) =>
            _baseline.StartSeries(yardsFromOwnGoal, attackSign);

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _baseline.NextDown(previous, ruling);
    }

    private sealed class RegulationExpiryOvertimeProgression : IGameProgression
    {
        private readonly ExhibitionGameProgression _baseline = new(RulesetCatalog.Pro2025);

        public GameClockState TickClock(GameClockState clock) =>
            clock.IsOvertime ? _baseline.TickClock(clock) : clock with { RemainingTicks = 0, Running = false };

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign) =>
            _baseline.StartSeries(yardsFromOwnGoal, attackSign);

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _baseline.NextDown(previous, ruling);
    }

    private sealed class ScriptedCoach(string offenseId, string defenseId) : ISituationalAiCoach
    {
        public TryOption TryOption { get; init; } = TryOption.TwoPoint;
        public KickKind? Kick { get; init; }
        public bool OvertimeFieldGoals { get; init; }

        public string SelectPlay(ExhibitionSnapshot snapshot, TeamSide team, bool isOffense,
            ImmutableArray<string> choices, ulong seed) => isOffense ? offenseId : defenseId;

        public KickIntent? SelectKick(ExhibitionSnapshot snapshot, TeamSide team, ulong seed)
        {
            if (snapshot.DownDistance.IsKickoff)
            {
                return new KickIntent(KickKind.Kickoff, 1, 0, MathF.PI / 4);
            }

            if (OvertimeFieldGoals && snapshot.GameClock.IsOvertime)
            {
                return new KickIntent(KickKind.FieldGoal, 1, 0, MathF.PI / 4);
            }

            return Kick is { } kind ? new KickIntent(kind, 1, 0, MathF.PI / 4) : null;
        }

        public TryOption SelectTry(ExhibitionSnapshot snapshot, TeamSide team, ulong seed) => TryOption;
    }

    private sealed class ScoringKicks(bool kickoffTouchdown) : ISpecialTeamsResolver
    {
        public KickOutcomeSnapshot Resolve(KickResolutionContext context)
        {
            KickKind kind = context.Intent.Kind;
            return kind switch
            {
                KickKind.FieldGoal => new KickOutcomeSnapshot(kind, 30, 0.6f, 8, 2f, Vector3.Zero, null, null,
                    KickResultKind.Good, 0, 0),
                KickKind.ExtraPoint => new KickOutcomeSnapshot(kind, 30, 0.6f, 8, 2f, Vector3.Zero, null, null,
                    KickResultKind.Good, 0, 0),
                KickKind.Punt => new KickOutcomeSnapshot(kind, 30, 0.6f, 8, 2f, Vector3.Zero, null, null,
                    KickResultKind.Downed, 0, ScrimmageSpots.WorldX(50, -context.KickingAttackSign)),
                _ => kickoffTouchdown
                    ? ReturnedTouchdown(context)
                    : new KickOutcomeSnapshot(kind, 30, 0.6f, 8, 2f, Vector3.Zero, null, null,
                        KickResultKind.Touchback35, 0, ScrimmageSpots.WorldX(35, -context.KickingAttackSign))
            };
        }

        private static KickOutcomeSnapshot ReturnedTouchdown(KickResolutionContext context) =>
            new(context.Intent.Kind, 30, 0.6f, 8, 2f, Vector3.Zero, null, null, KickResultKind.Returned, 100,
                -context.KickingAttackSign * (float)(FieldDimensions.Reference.GoalLineXMeters + 1));
    }

    private sealed class OvertimeKicks(bool alwaysGood) : ISpecialTeamsResolver
    {
        public KickOutcomeSnapshot Resolve(KickResolutionContext context)
        {
            KickKind kind = context.Intent.Kind;
            if (kind == KickKind.Kickoff)
            {
                return new KickOutcomeSnapshot(kind, 30, 0.6f, 8, 2f, Vector3.Zero, null, null,
                    KickResultKind.Touchback35, 0, ScrimmageSpots.WorldX(35, -context.KickingAttackSign));
            }

            return new KickOutcomeSnapshot(kind, 30, 0.6f, 8, 2f, Vector3.Zero, null, null,
                alwaysGood ? KickResultKind.Good : KickResultKind.MissedWideLeft, 0, 0);
        }
    }
}

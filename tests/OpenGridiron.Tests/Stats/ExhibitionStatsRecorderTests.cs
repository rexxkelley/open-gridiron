// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Stats;
using OpenGridiron.Simulation.Teams;
using OpenGridiron.Tests.Rules;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Stats;

public sealed class ExhibitionStatsRecorderTests(ITestOutputHelper output)
{
    private static readonly MatchId Match = new(7);

    [Fact]
    public void ScrimmagePassingRushingDefenseAndTurnoversAreCredited()
    {
        var recorder = new ExhibitionStatsRecorder();
        var events = new List<ExhibitionCommit>();

        events.Add(BuildCommit(TeamSide.Home, Down(3, 25),
            Ruling(PlayOutcomeKind.CompletedPass, yards: 12, firstDown: true, completion: true),
            [Fact(SimulationEventKind.PassReleased, 1), Fact(SimulationEventKind.CatchCompleted, 3),
                Fact(SimulationEventKind.CarrierDowned, 3)],
            target: new PlayerId(3), lastTackler: new PlayerId(15), ballOwner: new PlayerId(3),
            playNumber: 1, driveNumber: 1, ticksBefore: 60000, ticksAfter: 59940));

        events.Add(BuildCommit(TeamSide.Home, Down(1, 37),
            Ruling(PlayOutcomeKind.IncompletePass),
            [Fact(SimulationEventKind.PassReleased, 1)],
            target: new PlayerId(3), playNumber: 2, driveNumber: 1, ticksBefore: 59940, ticksAfter: 59880));

        events.Add(BuildCommit(TeamSide.Home, Down(2, 37),
            Ruling(PlayOutcomeKind.Interception, possessionChanged: true, nextPossession: TeamSide.Away),
            [Fact(SimulationEventKind.PassReleased, 1), Fact(SimulationEventKind.Interception, 15)],
            target: new PlayerId(3), afterPossession: TeamSide.Away, ballOwner: new PlayerId(15),
            playNumber: 3, driveNumber: 1, ticksBefore: 59880, ticksAfter: 59820));

        events.Add(BuildCommit(TeamSide.Home, Down(1, 37),
            Ruling(PlayOutcomeKind.Run, yards: 6),
            [Fact(SimulationEventKind.HandoffCompleted, 2), Fact(SimulationEventKind.CarrierDowned, 2)],
            lastTackler: new PlayerId(13), ballOwner: new PlayerId(2),
            playNumber: 4, driveNumber: 1, ticksBefore: 59820, ticksAfter: 59760));

        events.Add(BuildCommit(TeamSide.Home, Down(3, 43),
            Ruling(PlayOutcomeKind.Run, yards: -3),
            [Fact(SimulationEventKind.HandoffCompleted, 2), Fact(SimulationEventKind.CarrierDowned, 2)],
            lastTackler: new PlayerId(14), ballOwner: new PlayerId(2),
            playNumber: 5, driveNumber: 1, ticksBefore: 59760, ticksAfter: 59700));

        events.Add(BuildCommit(TeamSide.Home, Down(2, 46),
            Ruling(PlayOutcomeKind.Run, yards: -7),
            [Fact(SimulationEventKind.QuarterbackSacked, 1), Fact(SimulationEventKind.CarrierDowned, 1)],
            lastTackler: new PlayerId(16), ballOwner: new PlayerId(1),
            playNumber: 6, driveNumber: 1, ticksBefore: 59700, ticksAfter: 59640));

        events.Add(BuildCommit(TeamSide.Home, Down(2, 53),
            Ruling(PlayOutcomeKind.IncompletePass),
            [Fact(SimulationEventKind.PassReleased, 1), Fact(SimulationEventKind.PassDefended, 16)],
            target: new PlayerId(3), playNumber: 7, driveNumber: 1, ticksBefore: 59640, ticksAfter: 59580));

        events.Add(BuildCommit(TeamSide.Home, Down(4, 53),
            Ruling(PlayOutcomeKind.Fumble, yards: 4, possessionChanged: true, nextPossession: TeamSide.Away),
            [Fact(SimulationEventKind.HandoffCompleted, 2), Fact(SimulationEventKind.FumbleForced, 2),
                Fact(SimulationEventKind.BallRecovered, 17)],
            lastTackler: new PlayerId(15), lastRecoverer: new PlayerId(17), ballOwner: new PlayerId(2),
            afterPossession: TeamSide.Away,
            playNumber: 8, driveNumber: 1, ticksBefore: 59580, ticksAfter: 59520));

        foreach (ExhibitionCommit commit in events)
        {
            recorder.Record(commit);
        }

        ExhibitionBoxScore box = recorder.BuildBoxScore();
        Assert.Equal(0, box.Score.HomeScore);
        Assert.Equal(0, box.Score.AwayScore);
        Assert.Equal(4, box.Home.PassAttempts);
        Assert.Equal(1, box.Home.PassCompletions);
        Assert.Equal(5f, box.Home.NetPassingYards);
        Assert.Equal(7f, box.Home.RushingYards);
        Assert.Equal(12f, box.Home.TotalYards);
        Assert.Equal(box.Home.TotalYards, box.Home.NetPassingYards + box.Home.RushingYards);
        Assert.Equal(1, box.Home.InterceptionsThrown);
        Assert.Equal(1, box.Home.FumblesLost);
        Assert.Equal(2, box.Home.Turnovers);
        Assert.Equal(1, box.Home.FirstDowns);
        Assert.Equal(2, box.Home.ThirdDownAttempts);
        Assert.Equal(1, box.Home.ThirdDownConversions);
        Assert.Equal(1, box.Home.FourthDownAttempts);
        Assert.Equal(0, box.Home.FourthDownConversions);
        Assert.Equal(8, box.Home.Plays);
        Assert.Equal(480, box.Home.TimeOfPossessionTicks);
        Assert.Equal(0, box.Home.Sacks);
        Assert.Equal(1, box.Away.Sacks);
        Assert.Equal(0, box.Home.Penalties);
        Assert.Equal(0f, box.Home.PenaltyYards);

        PlayerGameStats quarterback = Player(box, TeamSide.Home, 1);
        Assert.Equal(4, quarterback.PassAttempts);
        Assert.Equal(1, quarterback.PassCompletions);
        Assert.Equal(12f, quarterback.PassingYards);
        Assert.Equal(1, quarterback.InterceptionsThrown);
        Assert.Equal(1, quarterback.SacksTaken);
        Assert.Equal(7f, quarterback.SackYardsLost);

        PlayerGameStats receiver = Player(box, TeamSide.Home, 3);
        Assert.Equal(4, receiver.Targets);
        Assert.Equal(1, receiver.Receptions);
        Assert.Equal(12f, receiver.ReceivingYards);

        PlayerGameStats runner = Player(box, TeamSide.Home, 2);
        Assert.Equal(3, runner.RushAttempts);
        Assert.Equal(7f, runner.RushingYards);
        Assert.Equal(1, runner.Fumbles);
        Assert.Equal(1, runner.FumblesLost);

        Assert.Equal(1, Player(box, TeamSide.Away, 15).Interceptions);
        Assert.Equal(1, Player(box, TeamSide.Away, 15).ForcedFumbles);
        Assert.Equal(1, Player(box, TeamSide.Away, 15).Tackles);
        PlayerGameStats sacker = Player(box, TeamSide.Away, 16);
        Assert.Equal(1f, sacker.Sacks);
        Assert.Equal(1, sacker.Tackles);
        Assert.Equal(1, sacker.TacklesForLoss);
        Assert.Equal(1, sacker.PassDeflections);
        Assert.Equal(1, Player(box, TeamSide.Away, 13).Tackles);
        Assert.Equal(1, Player(box, TeamSide.Away, 14).TacklesForLoss);
        Assert.Equal(1, Player(box, TeamSide.Away, 17).FumbleRecoveries);

        Assert.Equal(box.Players.OrderBy(static player => player.Team)
            .ThenBy(static player => player.Player.Value), box.Players);
    }

    [Fact]
    public void AcceptedPenaltiesNullifyPlayStatsWhileDeclinedAndOffsettingPenaltiesDoNot()
    {
        var recorder = new ExhibitionStatsRecorder();
        var falseStart = new PenaltyFlag(new SimulationTick(1), PenaltyKind.FalseStart, TeamSide.Home,
            new PlayerId(9), 5, false, false, true, PenaltyEnforcementSpot.PreviousSpot, 0, "False start");
        var offside = new PenaltyFlag(new SimulationTick(1), PenaltyKind.Offside, TeamSide.Away,
            new PlayerId(13), 5, false, false, false, PenaltyEnforcementSpot.PreviousSpot, 0, "Offside");

        recorder.Record(BuildCommit(TeamSide.Home, Down(1, 25),
            Ruling(PlayOutcomeKind.NoPlay, completion: true, penalties: [falseStart]),
            [Fact(SimulationEventKind.PassReleased, 1), Fact(SimulationEventKind.CatchCompleted, 3)],
            gameEvents: [PenaltyEvent(ExhibitionEventKind.PenaltyEnforced, "Accept", falseStart)],
            target: new PlayerId(3), playNumber: 1, driveNumber: 1));

        recorder.Record(BuildCommit(TeamSide.Home, Down(1, 25),
            Ruling(PlayOutcomeKind.CompletedPass, yards: 10, completion: true, penalties: [offside]),
            [Fact(SimulationEventKind.PassReleased, 1), Fact(SimulationEventKind.CatchCompleted, 3)],
            gameEvents: [PenaltyEvent(ExhibitionEventKind.PenaltyDeclined, null, offside)],
            target: new PlayerId(3), playNumber: 2, driveNumber: 1));

        var offsetHome = falseStart with { OffendingTeam = TeamSide.Home };
        var offsetAway = offside with { OffendingTeam = TeamSide.Away };
        recorder.Record(BuildCommit(TeamSide.Home, Down(2, 25),
            Ruling(PlayOutcomeKind.NoPlay, completion: true, penalties: [offsetHome, offsetAway]),
            [Fact(SimulationEventKind.PassReleased, 1), Fact(SimulationEventKind.CatchCompleted, 3)],
            gameEvents:
            [
                PenaltyEvent(ExhibitionEventKind.PenaltyEnforced, "Offsetting", offsetHome),
                PenaltyEvent(ExhibitionEventKind.PenaltyEnforced, "Offsetting", offsetAway)
            ],
            target: new PlayerId(3), playNumber: 3, driveNumber: 1));

        ExhibitionBoxScore box = recorder.BuildBoxScore();
        Assert.Equal(1, box.Home.PassAttempts);
        Assert.Equal(1, box.Home.PassCompletions);
        Assert.Equal(10f, box.Home.NetPassingYards);
        Assert.Equal(1, box.Home.Plays);
        Assert.Equal(1, box.Home.Penalties);
        Assert.Equal(5f, box.Home.PenaltyYards);
        Assert.Equal(1, Player(box, TeamSide.Home, 9).Penalties);
        Assert.Equal(0, box.Away.Penalties);
        Assert.Empty(box.ScoringPlays);
    }

    [Fact]
    public void TryPlaysAndKicksAreSeparatedFromScrimmageStatsAndScoring()
    {
        var recorder = new ExhibitionStatsRecorder();
        ScoreState score = Score(0, 0);

        score = Score(2, 0);
        recorder.Record(BuildCommit(TeamSide.Home, Down(1, 98, tryAttempt: true),
            Ruling(PlayOutcomeKind.Try, scoring: ScoringKind.TwoPoint, scoringTeam: TeamSide.Home,
                points: 2, completion: true),
            [Fact(SimulationEventKind.PassReleased, 1), Fact(SimulationEventKind.CatchCompleted, 3)],
            target: new PlayerId(3), afterScore: score, playNumber: 1, driveNumber: 1));

        score = Score(3, 0);
        recorder.Record(BuildCommit(TeamSide.Home, Down(1, 85, tryAttempt: true),
            Ruling(PlayOutcomeKind.Try, scoring: ScoringKind.ExtraPoint, scoringTeam: TeamSide.Home, points: 1),
            [],
            kick: Kick(KickKind.ExtraPoint, KickResultKind.Good, finalSpot: WorldX(85, 1)),
            afterScore: score, playNumber: 2, driveNumber: 1));

        recorder.Record(BuildCommit(TeamSide.Home, Down(1, 35, kickoff: true),
            Ruling(PlayOutcomeKind.Kick),
            [],
            kick: Kick(KickKind.Kickoff, KickResultKind.Returned, returnYards: 25),
            kickingTeam: TeamSide.Away, playNumber: 3, driveNumber: 1));

        recorder.Record(BuildCommit(TeamSide.Home, Down(1, 40),
            Ruling(PlayOutcomeKind.Kick),
            [],
            kick: Kick(KickKind.Punt, KickResultKind.Returned, returnYards: 8,
                landingSpot: WorldX(85, 1), finalSpot: WorldX(77, 1)),
            playNumber: 4, driveNumber: 1));

        score = Score(6, 0);
        recorder.Record(BuildCommit(TeamSide.Home, Down(4, 70),
            Ruling(PlayOutcomeKind.Kick, scoring: ScoringKind.FieldGoal, scoringTeam: TeamSide.Home, points: 3),
            [],
            kick: Kick(KickKind.FieldGoal, KickResultKind.Good, finalSpot: WorldX(100, 1)),
            afterScore: score, playNumber: 5, driveNumber: 1));

        recorder.Record(BuildCommit(TeamSide.Away, Down(1, 35, kickoff: true),
            Ruling(PlayOutcomeKind.Touchback),
            [],
            kick: Kick(KickKind.Kickoff, KickResultKind.Touchback35, finalSpot: WorldX(20, -1)),
            kickingTeam: TeamSide.Home, afterScore: score, playNumber: 6, driveNumber: 2));

        score = Score(12, 0);
        recorder.Record(BuildCommit(TeamSide.Home, Down(1, 35, kickoff: true),
            Ruling(PlayOutcomeKind.Touchdown, scoring: ScoringKind.Touchdown,
                scoringTeam: TeamSide.Home, points: 6),
            [],
            kick: Kick(KickKind.Kickoff, KickResultKind.Returned, returnYards: 95, finalSpot: WorldX(100, -1)),
            kickingTeam: TeamSide.Away, afterScore: score, playNumber: 7, driveNumber: 2));

        ExhibitionBoxScore box = recorder.BuildBoxScore();
        Assert.Equal(0, box.Home.PassAttempts);
        Assert.Equal(0, box.Home.RushAttempts);
        Assert.Equal(0, box.Home.FourthDownAttempts);
        Assert.Equal(0f, box.Home.NetPassingYards);
        Assert.Equal(0f, box.Home.RushingYards);
        Assert.Equal(1, box.Home.ExtraPointAttempts);
        Assert.Equal(1, box.Home.ExtraPointsMade);
        Assert.Equal(1, box.Home.FieldGoalAttempts);
        Assert.Equal(1, box.Home.FieldGoalsMade);
        Assert.Equal(1, box.Home.Punts);
        Assert.Equal(45f, box.Home.PuntYards);
        Assert.Equal(120f, box.Home.ReturnYards);
        Assert.Equal(8f, box.Away.ReturnYards);
        TeamSpecialTeamsStats homeTeams = recorder.GetSpecialTeams(TeamSide.Home);
        Assert.Equal(1, homeTeams.Kickoffs);
        Assert.Equal(1, homeTeams.KickoffTouchbacks);
        Assert.Equal(2, homeTeams.KickoffReturns);
        Assert.Equal(120f, homeTeams.KickoffReturnYards);
        Assert.Equal(1, homeTeams.Punts);
        Assert.Equal(45f, homeTeams.PuntYards);
        Assert.Equal(1, homeTeams.PuntsInsideTwenty);
        Assert.Equal(1, homeTeams.FieldGoalAttempts);
        Assert.Equal(1, homeTeams.FieldGoalsMade);
        Assert.Equal(40f, homeTeams.LongestFieldGoalYards);
        Assert.Equal(1, homeTeams.ExtraPointAttempts);
        Assert.Equal(1, homeTeams.ExtraPointsMade);
        Assert.Equal(1, homeTeams.ReturnTouchdowns);
        TeamSpecialTeamsStats awayTeams = recorder.GetSpecialTeams(TeamSide.Away);
        Assert.Equal(2, awayTeams.Kickoffs);
        Assert.Equal(0, awayTeams.KickoffTouchbacks);
        Assert.Equal(0, awayTeams.KickoffReturns);
        Assert.Equal(1, awayTeams.PuntReturns);
        Assert.Equal(8f, awayTeams.PuntReturnYards);
        Assert.Equal(4, box.ScoringPlays.Length);
        Assert.Equal(12, box.ScoringPlays.Sum(static play => play.Points));
        Assert.Equal(12, box.Score.HomeScore);
        Assert.Equal(0, box.Score.AwayScore);
    }

    [Fact]
    public void DuplicateCommitsNeverDoubleCountStatsDrivesOrScoring()
    {
        var recorder = new ExhibitionStatsRecorder();
        ScoreState afterScore = Score(6, 0);
        ExhibitionCommit touchdown = BuildCommit(TeamSide.Home, Down(1, 40),
            Ruling(PlayOutcomeKind.Touchdown, yards: 60, scoring: ScoringKind.Touchdown,
                scoringTeam: TeamSide.Home, points: 6, completion: true),
            [Fact(SimulationEventKind.PassReleased, 1), Fact(SimulationEventKind.CatchCompleted, 3),
                Fact(SimulationEventKind.Touchdown, 3)],
            target: new PlayerId(3), afterScore: afterScore, playNumber: 1, driveNumber: 1);

        recorder.Record(touchdown);
        ExhibitionBoxScore first = recorder.BuildBoxScore();
        recorder.Record(touchdown);
        recorder.Record(touchdown);
        ExhibitionBoxScore duplicate = recorder.BuildBoxScore();

        Assert.Equal(first.Home, duplicate.Home);
        Assert.Equal(first.Away, duplicate.Away);
        Assert.Equal(first.Players.Length, duplicate.Players.Length);
        Assert.Equal(first.ScoringPlays.Length, duplicate.ScoringPlays.Length);
        Assert.Equal(first.Drives.Length, duplicate.Drives.Length);
        Assert.Equal(1, duplicate.Home.PassAttempts);
        Assert.Equal(60f, duplicate.Home.NetPassingYards);
        Assert.Equal(0, duplicate.Home.FirstDowns);
        Assert.Equal(6, duplicate.Score.HomeScore);

        ExhibitionCommit tick = BuildCommit(TeamSide.Home, Down(1, 40),
            Ruling(PlayOutcomeKind.Run),
            [], playNumber: 2, driveNumber: 2, ticksBefore: 59000, ticksAfter: 58940);
        recorder.Record(tick);
        long top = recorder.BuildBoxScore().Home.TimeOfPossessionTicks;
        recorder.Record(tick);
        Assert.Equal(top, recorder.BuildBoxScore().Home.TimeOfPossessionTicks);
    }

    [Fact]
    public void DrivesCloseOnScorePossessionChangePuntAndGameFinal()
    {
        var recorder = new ExhibitionStatsRecorder();
        ScoreState score = Score(0, 0);

        recorder.Record(BuildCommit(TeamSide.Home, Down(1, 25),
            Ruling(PlayOutcomeKind.Run, yards: 5),
            [Fact(SimulationEventKind.HandoffCompleted, 2), Fact(SimulationEventKind.CarrierDowned, 2)],
            playNumber: 1, driveNumber: 1, ticksBefore: 60000, ticksAfter: 59940));

        score = Score(6, 0);
        recorder.Record(BuildCommit(TeamSide.Home, Down(2, 30),
            Ruling(PlayOutcomeKind.Touchdown, yards: 70, scoring: ScoringKind.Touchdown,
                scoringTeam: TeamSide.Home, points: 6, completion: true),
            [Fact(SimulationEventKind.PassReleased, 1), Fact(SimulationEventKind.CatchCompleted, 3),
                Fact(SimulationEventKind.Touchdown, 3)],
            target: new PlayerId(3), afterScore: score, playNumber: 2, driveNumber: 1));

        score = Score(7, 0);
        recorder.Record(BuildCommit(TeamSide.Home, Down(1, 85, tryAttempt: true),
            Ruling(PlayOutcomeKind.Try, scoring: ScoringKind.ExtraPoint, scoringTeam: TeamSide.Home, points: 1),
            [],
            kick: Kick(KickKind.ExtraPoint, KickResultKind.Good, finalSpot: WorldX(100, 1)),
            afterScore: score, playNumber: 3, driveNumber: 1));

        recorder.Record(BuildCommit(TeamSide.Home, Down(1, 35, kickoff: true),
            Ruling(PlayOutcomeKind.Touchback),
            [],
            kick: Kick(KickKind.Kickoff, KickResultKind.Touchback35, finalSpot: WorldX(20, -1)),
            kickingTeam: TeamSide.Home, afterPossession: TeamSide.Away, afterScore: score, playNumber: 4, driveNumber: 2));

        recorder.Record(BuildCommit(TeamSide.Away, Down(1, 20),
            Ruling(PlayOutcomeKind.Run, yards: 3),
            [Fact(SimulationEventKind.HandoffCompleted, 2), Fact(SimulationEventKind.CarrierDowned, 2)],
            afterScore: score, playNumber: 5, driveNumber: 2, ticksBefore: 58000, ticksAfter: 57940));

        recorder.Record(BuildCommit(TeamSide.Away, Down(4, 23),
            Ruling(PlayOutcomeKind.Kick),
            [],
            kick: Kick(KickKind.Punt, KickResultKind.Downed, finalSpot: WorldX(60, 1)),
            afterScore: score, playNumber: 6, driveNumber: 2));

        recorder.Record(BuildCommit(TeamSide.Away, Down(1, 60),
            Ruling(PlayOutcomeKind.Run, yards: 2),
            [Fact(SimulationEventKind.HandoffCompleted, 2), Fact(SimulationEventKind.CarrierDowned, 2)],
            gameEvents: [new ExhibitionEvent(new SimulationTick(1), 0, ExhibitionEventKind.GameFinal)],
            afterScore: score, playNumber: 7, driveNumber: 3));

        ExhibitionBoxScore box = recorder.BuildBoxScore();
        Assert.Equal(3, box.Drives.Length);
        DriveSummary touchdownDrive = box.Drives[0];
        Assert.Equal(TeamSide.Home, touchdownDrive.Team);
        Assert.Equal(1, touchdownDrive.DriveNumber);
        Assert.Equal(1, touchdownDrive.StartQuarter);
        Assert.Equal(60000, touchdownDrive.StartRemainingTicks);
        Assert.Equal(25f, touchdownDrive.StartYardLine);
        Assert.Equal(2, touchdownDrive.Plays);
        Assert.Equal(75f, touchdownDrive.Yards);
        Assert.Equal(6, touchdownDrive.Points);
        Assert.Equal(PlayOutcomeKind.Touchdown, touchdownDrive.Result);
        Assert.Equal(120, touchdownDrive.TimeOfPossessionTicks);

        DriveSummary puntDrive = box.Drives[1];
        Assert.Equal(TeamSide.Away, puntDrive.Team);
        Assert.Equal(2, puntDrive.DriveNumber);
        Assert.Equal(20f, puntDrive.StartYardLine);
        Assert.Equal(2, puntDrive.Plays);
        Assert.Equal(3f, puntDrive.Yards);
        Assert.Equal(PlayOutcomeKind.Kick, puntDrive.Result);
        Assert.Equal(0, puntDrive.Points);

        DriveSummary finalDrive = box.Drives[2];
        Assert.Equal(TeamSide.Away, finalDrive.Team);
        Assert.Equal(3, finalDrive.DriveNumber);
        Assert.Equal(1, finalDrive.Plays);
        Assert.Equal(2f, finalDrive.Yards);
        Assert.Equal(2, box.ScoringPlays.Length);
        Assert.Equal(7, box.ScoringPlays.Sum(static play => play.Points));
        Assert.Equal(7, box.Score.HomeScore);
        Assert.Equal(0, box.Score.AwayScore);
        Assert.Equal(1, Player(box, TeamSide.Home, 1).PassingTouchdowns);
        Assert.Equal(1, Player(box, TeamSide.Home, 3).ReceivingTouchdowns);
    }

    [Fact]
    public void RushingTouchdownCreditsRunnerAndScore()
    {
        var recorder = new ExhibitionStatsRecorder();
        ScoreState after = Score(6, 0);
        recorder.Record(BuildCommit(TeamSide.Home, Down(1, 92),
            Ruling(PlayOutcomeKind.Touchdown, yards: 8, scoring: ScoringKind.Touchdown,
                scoringTeam: TeamSide.Home, points: 6),
            [Fact(SimulationEventKind.HandoffCompleted, 2), Fact(SimulationEventKind.Touchdown, 2)],
            afterScore: after, playNumber: 1, driveNumber: 1));

        ExhibitionBoxScore box = recorder.BuildBoxScore();
        PlayerGameStats runner = Player(box, TeamSide.Home, 2);
        Assert.Equal(1, runner.RushAttempts);
        Assert.Equal(8f, runner.RushingYards);
        Assert.Equal(1, runner.RushingTouchdowns);
        Assert.Equal(8f, box.Home.RushingYards);
        Assert.Equal(6, box.Score.HomeScore);
        Assert.Single(box.ScoringPlays);
    }

    [Fact]
    public void DefensiveScoreEndsTheOffenseDriveWithTheTurnover()
    {
        var recorder = new ExhibitionStatsRecorder();
        recorder.Record(BuildCommit(TeamSide.Home, Down(1, 30),
            Ruling(PlayOutcomeKind.Run, yards: 5),
            [Fact(SimulationEventKind.HandoffCompleted, 2), Fact(SimulationEventKind.CarrierDowned, 2)],
            playNumber: 1, driveNumber: 1, ticksBefore: 60000, ticksAfter: 59940));

        ScoreState after = Score(0, 6);
        recorder.Record(BuildCommit(TeamSide.Home, Down(2, 35),
            Ruling(PlayOutcomeKind.Touchdown, scoring: ScoringKind.Touchdown, scoringTeam: TeamSide.Away,
                points: 6, possessionChanged: true, nextPossession: TeamSide.Away),
            [Fact(SimulationEventKind.PassReleased, 1), Fact(SimulationEventKind.Interception, 15)],
            target: new PlayerId(3), afterScore: after, afterPossession: TeamSide.Away,
            playNumber: 2, driveNumber: 1));

        ExhibitionBoxScore box = recorder.BuildBoxScore();
        DriveSummary drive = Assert.Single(box.Drives);
        Assert.Equal(PlayOutcomeKind.Interception, drive.Result);
        Assert.Equal(5f, drive.Yards);
        Assert.Equal(0, drive.Points);
        Assert.Equal(0f, box.Home.NetPassingYards);
        Assert.Equal(1, box.Home.InterceptionsThrown);
        Assert.Single(box.ScoringPlays);
        Assert.Equal(TeamSide.Away, box.ScoringPlays[0].Team);
        Assert.Equal(6, box.Score.AwayScore);
    }

    [Fact]
    public void FumbleReturnTouchdownStillCreditsTheRushToTheFumbler()
    {
        var recorder = new ExhibitionStatsRecorder();
        recorder.Record(BuildCommit(TeamSide.Home, Down(1, 40),
            Ruling(PlayOutcomeKind.Touchdown, yards: 4, scoring: ScoringKind.Touchdown,
                scoringTeam: TeamSide.Away, points: 6, possessionChanged: true,
                nextPossession: TeamSide.Away),
            [Fact(SimulationEventKind.HandoffCompleted, 2), Fact(SimulationEventKind.FumbleForced, 2),
                Fact(SimulationEventKind.BallRecovered, 17), Fact(SimulationEventKind.Touchdown, 17)],
            lastTackler: new PlayerId(15), lastRecoverer: new PlayerId(17), ballOwner: new PlayerId(2),
            afterScore: Score(0, 6), afterPossession: TeamSide.Away,
            playNumber: 1, driveNumber: 1));

        ExhibitionBoxScore box = recorder.BuildBoxScore();
        PlayerGameStats runner = Player(box, TeamSide.Home, 2);
        Assert.Equal(1, runner.RushAttempts);
        Assert.Equal(4f, runner.RushingYards, 2);
        Assert.Equal(1, runner.Fumbles);
        Assert.Equal(1, runner.FumblesLost);
        Assert.Equal(0, runner.RushingTouchdowns);
        DriveSummary drive = Assert.Single(box.Drives);
        Assert.Equal(PlayOutcomeKind.Fumble, drive.Result);
        Assert.Equal(0, drive.Points);
        Assert.Equal(1, box.Home.RushAttempts);
        Assert.Equal(4f, box.Home.RushingYards, 2);
    }

    [Fact]
    public void CompleteLiveExhibitionReconcilesScoreTotalsAndYardage()
    {
        var recorder = new ExhibitionStatsRecorder();
        var config = new ExhibitionConfig("home", "away", ControlMode.Ai, ControlMode.Ai,
            RulesetCatalog.Pro2025, Seed: 88, QuarterLengthSeconds: 120, OvertimeEnabled: false);
        using var match = new ExhibitionMatch(config, [RulesFixture.Offense], [RulesFixture.Defense],
            stats: recorder);

        for (int i = 0; i < 150000 && match.Snapshot.Phase != ExhibitionPhase.Final; i++)
        {
            match.AdvanceOneTick();
        }

        Assert.Equal(ExhibitionPhase.Final, match.Snapshot.Phase);
        ExhibitionBoxScore box = recorder.BuildBoxScore();
        output.WriteLine(GameReportExporter.FormatSummaryText(box, match.Snapshot));
        output.WriteLine(FormattableString.Invariant(
            $"Special teams: home {recorder.GetSpecialTeams(TeamSide.Home)} away {recorder.GetSpecialTeams(TeamSide.Away)}"));
        Assert.Equal(match.Snapshot.Score.HomeScore, box.Score.HomeScore);
        Assert.Equal(match.Snapshot.Score.AwayScore, box.Score.AwayScore);
        Assert.Equal(match.Snapshot.Score.HomeQuarterScores, box.Score.HomeQuarterScores);
        Assert.Equal(match.Snapshot.Score.AwayQuarterScores, box.Score.AwayQuarterScores);
        Assert.Equal(match.Snapshot.Score.HomeScore + match.Snapshot.Score.AwayScore,
            box.ScoringPlays.Sum(static play => play.Points));
        Assert.True(box.Home.Plays + box.Away.Plays > 0);
        Assert.True(box.Home.PassAttempts + box.Away.PassAttempts > 0);
        Assert.True(box.Home.Plays > 0);
        Assert.True(box.Away.Plays > 0);
        Assert.Equal(box.Home.NetPassingYards + box.Home.RushingYards, box.Home.TotalYards);
        Assert.Equal(box.Away.NetPassingYards + box.Away.RushingYards, box.Away.TotalYards);
        Assert.True(box.Home.TimeOfPossessionTicks > 0);
        Assert.True(box.Away.TimeOfPossessionTicks > 0);
        Assert.NotEmpty(box.Drives);
        Assert.Equal(box.Players.OrderBy(static player => player.Team)
            .ThenBy(static player => player.Player.Value), box.Players);
        foreach (PlayerGameStats player in box.Players)
        {
            Assert.NotEqual(0, player.Player.Value);
        }
    }

    [Fact]
    public void PlayCallLogCountsFirstAndRepeatedUseNullifiedDownsAndKicks()
    {
        var recorder = new ExhibitionStatsRecorder();
        Assert.Null(recorder.GetLastExecutedCall());
        Assert.Empty(recorder.GetPlayCallUsage(TeamSide.Home, offense: true));

        var holding = new PenaltyFlag(new SimulationTick(1), PenaltyKind.FalseStart, TeamSide.Home,
            new PlayerId(9), 10, false, false, true, PenaltyEnforcementSpot.PreviousSpot, 0, "Holding");

        // First use: a 12-yard completion.
        recorder.Record(Called(BuildCommit(TeamSide.Home, Down(1, 25),
            Ruling(PlayOutcomeKind.CompletedPass, yards: 12, firstDown: true, completion: true),
            [Fact(SimulationEventKind.PassReleased, 1), Fact(SimulationEventKind.CatchCompleted, 3),
                Fact(SimulationEventKind.CarrierDowned, 3)],
            target: new PlayerId(3), lastTackler: new PlayerId(15), ballOwner: new PlayerId(3), playNumber: 1),
            "shotgun-slants", "cover3"));
        PlayCallUsage first = Assert.Single(recorder.GetPlayCallUsage(TeamSide.Home, offense: true));
        Assert.Equal(new PlayCallUsage("shotgun-slants", 1, 1, 0, 12f), first);
        Assert.Equal(12f, first.AverageYards);

        // Repeated use nullified by an accepted penalty after the snap: a call, but no official play or yards.
        recorder.Record(Called(BuildCommit(TeamSide.Home, Down(1, 37),
            Ruling(PlayOutcomeKind.NoPlay, completion: true, penalties: [holding]),
            [Fact(SimulationEventKind.PassReleased, 1), Fact(SimulationEventKind.CatchCompleted, 3)],
            gameEvents: [PenaltyEvent(ExhibitionEventKind.PenaltyEnforced, "Accept", holding)],
            target: new PlayerId(3), playNumber: 2), "shotgun-slants", "cover3"));
        ExecutedPlayCall nullified = recorder.GetLastExecutedCall()!;
        Assert.True(nullified.NoPlay);
        Assert.False(nullified.OfficialScrimmagePlay);
        Assert.Equal("shotgun-slants", nullified.OffensePlayId);

        // A dead-ball foul before the snap ran neither call: no usage and the previous matchup is unchanged.
        ExhibitionCommit preSnap = Called(BuildCommit(TeamSide.Home, Down(1, 27),
            Ruling(PlayOutcomeKind.NoPlay, penalties: [holding]), [],
            gameEvents: [PenaltyEvent(ExhibitionEventKind.PenaltyEnforced, "Accept", holding)], playNumber: 3),
            "shotgun-slants", "cover3");
        recorder.Record(preSnap with { Play = preSnap.Play! with { History = [] } });
        Assert.Same(nullified, recorder.GetLastExecutedCall());

        // Third use: a 4-yard run.
        recorder.Record(Called(BuildCommit(TeamSide.Home, Down(1, 27),
            Ruling(PlayOutcomeKind.Run, yards: 4),
            [Fact(SimulationEventKind.HandoffCompleted, 2), Fact(SimulationEventKind.CarrierDowned, 2)],
            lastTackler: new PlayerId(13), ballOwner: new PlayerId(2), playNumber: 4), "shotgun-slants", "cover3"));
        PlayCallUsage repeated = Assert.Single(recorder.GetPlayCallUsage(TeamSide.Home, offense: true));
        Assert.Equal(new PlayCallUsage("shotgun-slants", 3, 2, 1, 16f), repeated);
        Assert.Equal(8f, repeated.AverageYards);
        Assert.Equal(new PlayCallUsage("cover3", 3, 2, 1, 16f),
            Assert.Single(recorder.GetPlayCallUsage(TeamSide.Away, offense: false)));

        // Field goal and onside kick update the previous matchup with the kick, never with stale scrimmage IDs.
        recorder.Record(Called(BuildCommit(TeamSide.Home, Down(4, 70),
            Ruling(PlayOutcomeKind.Kick, scoring: ScoringKind.FieldGoal, scoringTeam: TeamSide.Home, points: 3),
            [], kick: Kick(KickKind.FieldGoal, KickResultKind.Good, finalSpot: WorldX(100, 1)), playNumber: 5),
            "shotgun-slants", "cover3"));
        ExecutedPlayCall fieldGoal = recorder.GetLastExecutedCall()!;
        Assert.Equal(KickKind.FieldGoal, fieldGoal.Kick);
        Assert.Null(fieldGoal.OffensePlayId);
        Assert.Null(fieldGoal.DefensePlayId);

        recorder.Record(BuildCommit(TeamSide.Away, Down(1, 35, kickoff: true),
            Ruling(PlayOutcomeKind.Kick), [],
            kick: Kick(KickKind.OnsideKick, KickResultKind.Returned, finalSpot: WorldX(45, -1)),
            kickingTeam: TeamSide.Home, playNumber: 6));
        Assert.Equal(KickKind.OnsideKick, recorder.GetLastExecutedCall()!.Kick);

        // Kicks never count as call usage, and usage reconciles with the box score.
        ExhibitionBoxScore box = recorder.BuildBoxScore();
        Assert.Equal(2, box.Home.Plays);
        Assert.Equal(16f, box.Home.TotalYards);
        PlayCallUsage final = Assert.Single(recorder.GetPlayCallUsage(TeamSide.Home, offense: true));
        Assert.Equal(box.Home.Plays, final.OfficialPlays);
        Assert.Equal(box.Home.TotalYards, final.TotalYards);

        recorder.Reset();
        Assert.Null(recorder.GetLastExecutedCall());
        Assert.Empty(recorder.GetPlayCallUsage(TeamSide.Home, offense: true));
    }

    [Fact]
    public void ScrimmageLineupsCreditRosterIdentitiesAcrossSlots()
    {
        TeamCatalog catalog = TeamCatalog.LoadDirectory(
            Path.Combine(ExhibitionFactory.FindDefaultContentBaseDirectory(), "teams"));
        ImmutableArray<RosterPlayerDefinition> homeRoster = catalog.Get("ironworks-forge").Roster;
        ImmutableArray<RosterPlayerDefinition> awayRoster = catalog.Get("cascadia-timber").Roster;
        ImmutableArray<RosterPlayerDefinition> offenseA = [.. homeRoster.Take(11)];
        // The same receiver moves from slot 3 to slot 4 on the next snap; the receiver keeps one line.
        ImmutableArray<RosterPlayerDefinition> offenseB =
            [offenseA[0], offenseA[1], offenseA[3], offenseA[2], .. offenseA.Skip(4)];
        ImmutableArray<RosterPlayerDefinition> defense = [.. awayRoster.Take(11)];
        RosterPlayerDefinition receiver = offenseA[2];
        RosterPlayerDefinition tackler = defense[3];

        var recorder = new ExhibitionStatsRecorder();
        ExhibitionCommit first = BuildCommit(TeamSide.Home, Down(1, 25),
            Ruling(PlayOutcomeKind.CompletedPass, yards: 8, completion: true),
            [Fact(SimulationEventKind.PassReleased, 1), Fact(SimulationEventKind.CatchCompleted, 3),
                Fact(SimulationEventKind.CarrierDowned, 3)],
            target: new PlayerId(3), lastTackler: new PlayerId(15), ballOwner: new PlayerId(3),
            playNumber: 1, ticksBefore: 60000, ticksAfter: 59940);
        ExhibitionCommit second = BuildCommit(TeamSide.Home, Down(2, 33),
            Ruling(PlayOutcomeKind.CompletedPass, yards: 5, completion: true),
            [Fact(SimulationEventKind.PassReleased, 1), Fact(SimulationEventKind.CatchCompleted, 4),
                Fact(SimulationEventKind.CarrierDowned, 4)],
            target: new PlayerId(4), lastTackler: new PlayerId(15), ballOwner: new PlayerId(4),
            playNumber: 2, ticksBefore: 59940, ticksAfter: 59880);
        recorder.Record(first with { Play = first.Play! with { OffenseLineup = offenseA, DefenseLineup = defense } });
        recorder.Record(second with { Play = second.Play! with { OffenseLineup = offenseB, DefenseLineup = defense } });

        ExhibitionBoxScore box = recorder.BuildBoxScore();
        PlayerGameStats passer = Player(box, TeamSide.Home, offenseA[0].PlayerId.Value);
        Assert.Equal(2, passer.PassCompletions);
        PlayerGameStats catcher = Player(box, TeamSide.Home, receiver.PlayerId.Value);
        Assert.Equal(2, catcher.Receptions);
        Assert.Equal(13f, catcher.ReceivingYards, 3);
        Assert.Equal(2, Player(box, TeamSide.Away, tackler.PlayerId.Value).Tackles);
        Assert.DoesNotContain(box.Players, static stats => stats.Player.Value <= 22);
    }

    private static ExhibitionCommit Called(ExhibitionCommit commit, string offensePlayId, string defensePlayId) =>
        commit with
        {
            Before = commit.Before with { SelectedOffensePlayId = offensePlayId, SelectedDefensePlayId = defensePlayId }
        };

    private static PlayerGameStats Player(ExhibitionBoxScore box, TeamSide team, int player) =>
        Assert.Single(box.Players, stats => stats.Team == team && stats.Player.Value == player);

    private static ExhibitionCommit BuildCommit(
        TeamSide offense,
        DownDistanceState start,
        PlayRuling ruling,
        ImmutableArray<SimulationEvent> events,
        KickOutcomeSnapshot? kick = null,
        ImmutableArray<ExhibitionEvent> gameEvents = default,
        TeamSide? afterPossession = null,
        TeamSide? kickingTeam = null,
        PlayerId? target = null,
        PlayerId? lastTackler = null,
        PlayerId? lastRecoverer = null,
        PlayerId? ballOwner = null,
        int playNumber = 1,
        int driveNumber = 1,
        int ticksBefore = 60000,
        int ticksAfter = 59940,
        ScoreState? beforeScore = null,
        ScoreState? afterScore = null)
    {
        TeamSide next = afterPossession ?? offense;
        ScoreState before = beforeScore ?? Score(0, 0);
        TeamSide scoreSide = ruling.ScoringTeam ?? offense;
        ScoreState after = afterScore ?? (ruling.PointsAwarded > 0
            ? AddPoints(before, scoreSide, ruling.PointsAwarded)
            : before);
        ExhibitionSnapshot beforeSnapshot = Snapshot(offense, before, playNumber - 1, driveNumber,
            ticksBefore, kickingTeam);
        ExhibitionSnapshot afterSnapshot = Snapshot(next, after, playNumber,
            next == offense ? driveNumber : driveNumber + 1, ticksAfter, null);
        ImmutableArray<MatchSnapshot> history = start.IsKickoff
            ? []
            : [Frame(1, target, lastTackler, lastRecoverer, ballOwner,
                WorldX(start.LineOfScrimmageYardsFromOwnGoal + ruling.YardsGained, start.AttackSign))];
        var play = new ExhibitionPlayCommit(offense, start, ruling, history, events, kick);
        return new ExhibitionCommit(beforeSnapshot, afterSnapshot,
            gameEvents.IsDefault ? [] : gameEvents, play);
    }

    private static ScoreState AddPoints(ScoreState score, TeamSide side, int points)
    {
        int[] home = [.. score.HomeQuarterScores];
        int[] away = [.. score.AwayQuarterScores];
        if (side == TeamSide.Home)
        {
            home[0] += points;
        }
        else
        {
            away[0] += points;
        }

        return score with
        {
            HomeScore = side == TeamSide.Home ? score.HomeScore + points : score.HomeScore,
            AwayScore = side == TeamSide.Away ? score.AwayScore + points : score.AwayScore,
            HomeQuarterScores = [.. home],
            AwayQuarterScores = [.. away]
        };
    }

    private static ExhibitionSnapshot Snapshot(TeamSide possession, ScoreState score, int playNumber,
        int driveNumber, int remainingTicks, TeamSide? kickingTeam) =>
        new(Match, new SimulationTick(playNumber + 1), ExhibitionPhase.BetweenPlays, Config(), possession,
            kickingTeam, score, new GameClockState(1, false, 0, remainingTicks, false, false, 900 * 60),
            new PlayClockState(40 * 60, false, 40), Down(1, 25), null, null, null, [], null, playNumber,
            driveNumber, null, false, string.Empty);

    private static ExhibitionConfig Config() =>
        new("home", "away", ControlMode.Ai, ControlMode.Ai, RulesetCatalog.Pro2025, Seed: 1,
            QuarterLengthSeconds: 120, OvertimeEnabled: false);

    private static DownDistanceState Down(int down, float lineOfScrimmage, bool tryAttempt = false,
        bool kickoff = false) =>
        new(down, 10, lineOfScrimmage, lineOfScrimmage + 10, false, 1, tryAttempt, kickoff);

    private static PlayRuling Ruling(
        PlayOutcomeKind outcome,
        float yards = 0,
        bool firstDown = false,
        bool possessionChanged = false,
        TeamSide? nextPossession = null,
        ScoringKind scoring = ScoringKind.None,
        TeamSide? scoringTeam = null,
        int points = 0,
        ImmutableArray<PenaltyFlag> penalties = default,
        bool completion = false) =>
        new(outcome, scoring, scoringTeam, points, DeadBallReason.DownByContact, new Vector3(0, 0, 0), 0,
            yards, possessionChanged, nextPossession ?? TeamSide.Home, firstDown, false, false, false, 40,
            false, penalties.IsDefault ? [] : penalties, outcome.ToString(), Completion: completion);

    private static SimulationEvent Fact(SimulationEventKind kind, int player, long tick = 1,
        int ordinal = 0) => new(new SimulationTick(tick), ordinal, kind, new PlayerId(player));

    private static ExhibitionEvent PenaltyEvent(ExhibitionEventKind kind, string? detail, PenaltyFlag flag) =>
        new(new SimulationTick(1), 0, kind, flag.OffendingTeam, detail, null, flag);

    private static MatchSnapshot Frame(long tick, PlayerId? target, PlayerId? lastTackler,
        PlayerId? lastRecoverer, PlayerId? owner, float worldX)
    {
        PlayerSnapshot[] players = [.. Enumerable.Range(1, 22).Select(id => new PlayerSnapshot(
            new EntityId(id), new PlayerId(id), new TeamId(id <= 11 ? 1 : 2),
            new Vector3(worldX, 0, 0), Vector3.Zero, 0))];
        var passing = new PassingSnapshot(
            new BallSnapshot(new FootballId(1), owner.HasValue ? BallPhase.Possessed : BallPhase.Dead,
                owner, Vector3.Zero, Vector3.Zero, Quaternion.Identity, Vector3.Zero),
            new SimulationTick(tick),
            new PassDiagnostics(target, PassStyle.Touch, Vector3.Zero, Vector3.Zero, new Vector3(10, 0, 0),
                new Vector3(10, 0, 0), 1, 10, 0, PassOutcome.None, CatchReason.None, CatchKind.None));
        var contact = new ContactSnapshot(
            [.. players.Select(player => new PlayerContactSnapshot(player.PlayerId, ContactStatus.Open, 1))], [])
        {
            Diagnostics = new ContactDiagnostics(ContactRepState.Live, lastTackler, TackleOutcome.Completed,
                TackleReason.None, 0, null, FumbleReason.None, lastRecoverer, null, ContestOutcome.None)
        };
        return new MatchSnapshot(Match, new SimulationTick(tick), players, passing, contact);
    }

    private static KickOutcomeSnapshot Kick(KickKind kind, KickResultKind result, float returnYards = 0,
        float finalSpot = 0, float? landingSpot = null) =>
        new(kind, 25, 0.6f, 8, 2, new Vector3(landingSpot ?? finalSpot, 0, 0), null, null, result,
            returnYards, finalSpot);

    private static ScoreState Score(int home, int away) =>
        new(home, away, [home, 0, 0, 0], [away, 0, 0, 0], 3, 3);

    private static float WorldX(float yardsFromOwnGoal, int attackSign) =>
        (yardsFromOwnGoal - 50f) * (float)FootballUnits.MetersPerYard * attackSign;
}

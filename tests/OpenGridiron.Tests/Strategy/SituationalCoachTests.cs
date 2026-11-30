// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Simulation.Teams;
using Xunit;

namespace OpenGridiron.Tests.Strategy;

public sealed class SituationalCoachTests
{
    private static readonly string[] AllTeamIds =
    [
        "cascadia-timber",
        "harbor-sentinels",
        "ironworks-forge",
        "sunbelt-zephyrs"
    ];

    private static readonly string[] NewOffensePlayIds =
    [
        "goal-line-power",
        "goal-line-fade",
        "redzone-spacing",
        "two-minute-out"
    ];

    private static readonly string[] NewDefensePlayIds =
    [
        "cover4-prevent",
        "goal-line-bear"
    ];

    [Fact]
    public void FourthDownDecisions_PuntFieldGoalAndGoForItMatchSituations()
    {
        CoachFixture fixture = CoachFixture.Create("cascadia-timber", "harbor-sentinels");

        // Own 25, 4th-and-8 in Q1 tied -> Punt.
        ExhibitionSnapshot puntSpot = fixture.CreateSnapshot(
            quarter: 1, remainingSeconds: 600, down: 4, yardsToGain: 8f, ownYards: 25f,
            homeScore: 7, awayScore: 7, possession: TeamSide.Home, phase: ExhibitionPhase.PreSnap);
        GameSituationAssessment puntAssessment = GameSituationEvaluator.Evaluate(
            puntSpot, TeamSide.Home, fixture.HomeTeam.Tendencies, fixture.HomeKicker);
        KickIntent? puntKick = fixture.Coach.SelectKick(puntSpot, TeamSide.Home, seed: 101);

        Assert.Equal(FourthDownDecision.Punt, puntAssessment.FourthDownDecision);
        Assert.NotNull(puntKick);
        Assert.Equal(KickKind.Punt, puntKick.Value.Kind);
        Assert.True(puntKick.Value.IsValid());

        // Opp 22 (own 78, 39-yard FG), 4th-and-6 in Q2 tied -> FieldGoal.
        ExhibitionSnapshot fgSpot = fixture.CreateSnapshot(
            quarter: 2, remainingSeconds: 420, down: 4, yardsToGain: 6f, ownYards: 78f,
            homeScore: 10, awayScore: 10, possession: TeamSide.Home, phase: ExhibitionPhase.PreSnap);
        GameSituationAssessment fgAssessment = GameSituationEvaluator.Evaluate(
            fgSpot, TeamSide.Home, fixture.HomeTeam.Tendencies, fixture.HomeKicker);
        KickIntent? fgKick = fixture.Coach.SelectKick(fgSpot, TeamSide.Home, seed: 202);

        Assert.Equal(FourthDownDecision.FieldGoal, fgAssessment.FourthDownDecision);
        Assert.NotNull(fgKick);
        Assert.Equal(KickKind.FieldGoal, fgKick.Value.Kind);
        Assert.True(fgKick.Value.IsValid());

        // Trailing by 4 with 45s left in Q4 on 4th-and-4 (even in FG range) -> Go for it!
        ExhibitionSnapshot goSpot = fixture.CreateSnapshot(
            quarter: 4, remainingSeconds: 45, down: 4, yardsToGain: 4f, ownYards: 74f,
            homeScore: 17, awayScore: 21, possession: TeamSide.Home, phase: ExhibitionPhase.PreSnap);
        GameSituationAssessment goAssessment = GameSituationEvaluator.Evaluate(
            goSpot, TeamSide.Home, fixture.HomeTeam.Tendencies, fixture.HomeKicker);
        KickIntent? goKick = fixture.Coach.SelectKick(goSpot, TeamSide.Home, seed: 303);

        Assert.Equal(FourthDownDecision.Go, goAssessment.FourthDownDecision);
        Assert.Null(goKick);
    }

    [Fact]
    public void VictoryFormation_CallsQbKneelOnlyWhenLeadingLateWithClockControl()
    {
        CoachFixture fixture = CoachFixture.Create("cascadia-timber", "harbor-sentinels");

        // Leading by 4 in Q4, 70s left, clock running, 2nd down, opponent has 0 timeouts (2 kneels * 40s = 80s >= 70s).
        ExhibitionSnapshot kneelSpot = fixture.CreateSnapshot(
            quarter: 4, remainingSeconds: 70, down: 2, yardsToGain: 8f, ownYards: 42f,
            homeScore: 24, awayScore: 20, possession: TeamSide.Home, clockRunning: true,
            homeTimeouts: 1, awayTimeouts: 0);

        GameSituationAssessment assessment = GameSituationEvaluator.Evaluate(
            kneelSpot, TeamSide.Home, fixture.HomeTeam.Tendencies, fixture.HomeKicker);
        Assert.True(assessment.ShouldKneel);
        Assert.Equal(SituationalMode.VictoryKneel, assessment.Mode);

        string call = fixture.Coach.SelectPlay(
            kneelSpot, TeamSide.Home, isOffense: true, fixture.OffenseIds, seed: 55);
        Assert.Equal("qb-kneel", call);

        // Opponent still has 2 timeouts -> cannot kneel out 70s on 2nd down.
        ExhibitionSnapshot oppHasTimeouts = fixture.CreateSnapshot(
            quarter: 4, remainingSeconds: 70, down: 2, yardsToGain: 8f, ownYards: 42f,
            homeScore: 24, awayScore: 20, possession: TeamSide.Home, clockRunning: true,
            homeTimeouts: 1, awayTimeouts: 2);
        Assert.False(GameSituationEvaluator.Evaluate(
            oppHasTimeouts, TeamSide.Home, fixture.HomeTeam.Tendencies, fixture.HomeKicker).ShouldKneel);
    }

    [Fact]
    public void TwoMinuteClockSpike_CallsQbSpikeOnlyWithRunningClockAndZeroTimeouts()
    {
        CoachFixture fixture = CoachFixture.Create("sunbelt-zephyrs", "ironworks-forge");

        // Trailing by 3 in Q4, 24s left, clock running, 0 timeouts, 1st down.
        ExhibitionSnapshot spikeSpot = fixture.CreateSnapshot(
            quarter: 4, remainingSeconds: 24, down: 1, yardsToGain: 10f, ownYards: 68f,
            homeScore: 17, awayScore: 20, possession: TeamSide.Home, clockRunning: true,
            homeTimeouts: 0, awayTimeouts: 2);

        GameSituationAssessment assessment = GameSituationEvaluator.Evaluate(
            spikeSpot, TeamSide.Home, fixture.HomeTeam.Tendencies, fixture.HomeKicker);
        Assert.True(assessment.ShouldSpike);
        Assert.Equal(SituationalMode.ClockSpike, assessment.Mode);

        string call = fixture.Coach.SelectPlay(
            spikeSpot, TeamSide.Home, isOffense: true, fixture.OffenseIds, seed: 77);
        Assert.Equal("qb-spike", call);

        // On 4th down, NEVER spike!
        ExhibitionSnapshot fourthDown = fixture.CreateSnapshot(
            quarter: 4, remainingSeconds: 24, down: 4, yardsToGain: 5f, ownYards: 68f,
            homeScore: 17, awayScore: 20, possession: TeamSide.Home, clockRunning: true,
            homeTimeouts: 0, awayTimeouts: 2);
        string fourthCall = fixture.Coach.SelectPlay(
            fourthDown, TeamSide.Home, isOffense: true, fixture.OffenseIds, seed: 77);
        Assert.NotEqual("qb-spike", fourthCall);
        Assert.NotEqual("qb-kneel", fourthCall);
    }

    [Fact]
    public void NormalSituations_NeverCallKneelOrSpike()
    {
        CoachFixture fixture = CoachFixture.Create("ironworks-forge", "sunbelt-zephyrs");

        ExhibitionSnapshot[] scenarios =
        [
            fixture.CreateSnapshot(quarter: 1, remainingSeconds: 700, down: 1, yardsToGain: 10f, ownYards: 25f, homeScore: 0, awayScore: 0, possession: TeamSide.Home, clockRunning: true),
            fixture.CreateSnapshot(quarter: 2, remainingSeconds: 400, down: 3, yardsToGain: 7f, ownYards: 55f, homeScore: 14, awayScore: 7, possession: TeamSide.Home, clockRunning: true),
            fixture.CreateSnapshot(quarter: 3, remainingSeconds: 180, down: 2, yardsToGain: 3f, ownYards: 92f, homeScore: 10, awayScore: 17, possession: TeamSide.Home, clockRunning: true),
            fixture.CreateSnapshot(quarter: 4, remainingSeconds: 95, down: 1, yardsToGain: 10f, ownYards: 35f, homeScore: 14, awayScore: 21, possession: TeamSide.Home, clockRunning: false, homeTimeouts: 0),
            fixture.CreateSnapshot(quarter: 4, remainingSeconds: 300, down: 1, yardsToGain: 10f, ownYards: 40f, homeScore: 24, awayScore: 17, possession: TeamSide.Home, clockRunning: true, awayTimeouts: 3)
        ];

        foreach (ExhibitionSnapshot snapshot in scenarios)
        {
            for (ulong seed = 1; seed <= 60; seed++)
            {
                string play = fixture.Coach.SelectPlay(snapshot, TeamSide.Home, isOffense: true, fixture.OffenseIds, seed);
                Assert.NotEqual("qb-kneel", play);
                Assert.NotEqual("qb-spike", play);
            }
        }
    }

    [Theory]
    [InlineData(4, 180, 20, 22, TryOption.TwoPoint)]   // Down 2 late in Q4 -> 2PT to tie
    [InlineData(4, 240, 17, 22, TryOption.TwoPoint)]   // Down 5 in Q4 -> 2PT for FG tie
    [InlineData(4, 300, 10, 20, TryOption.TwoPoint)]   // Down 10 in Q4 -> 2PT for 1-score game
    [InlineData(4, 300, 10, 21, TryOption.TwoPoint)]   // Down 11 in Q4 -> 2PT
    [InlineData(4, 300, 10, 22, TryOption.TwoPoint)]   // Down 12 in Q4 -> 2PT
    [InlineData(4, 300, 10, 25, TryOption.TwoPoint)]   // Down 15 in Q4 -> 2PT
    [InlineData(4, 200, 21, 20, TryOption.TwoPoint)]   // Up 1 in Q4 -> 2PT to go up 3
    [InlineData(4, 200, 24, 20, TryOption.TwoPoint)]   // Up 4 in Q4 -> 2PT to go up 6
    [InlineData(4, 200, 25, 20, TryOption.TwoPoint)]   // Up 5 in Q4 -> 2PT to go up 7
    [InlineData(4, 200, 32, 20, TryOption.TwoPoint)]   // Up 12 in Q4 -> 2PT to go up 14
    [InlineData(1, 600, 6, 0, TryOption.ExtraPoint)]   // Standard Q1 TD -> XP
    [InlineData(1, 500, 6, 7, TryOption.ExtraPoint)]   // Standard Q1 TD trailing by 1 -> XP
    [InlineData(2, 300, 13, 15, TryOption.ExtraPoint)] // First-half down 2 -> XP (don't chase early)
    [InlineData(4, 200, 20, 20, TryOption.ExtraPoint)] // Tied after TD in Q4 -> XP to take lead
    [InlineData(4, 200, 26, 20, TryOption.ExtraPoint)] // Up 6 in Q4 -> XP to go up 7
    public void TryDecisionChart_SelectsExtraPointOrTwoPointCorrectly(
        int quarter, int remainingSeconds, int homeScoreAfterTd, int awayScore, TryOption expected)
    {
        CoachFixture fixture = CoachFixture.Create("cascadia-timber", "harbor-sentinels");
        ExhibitionSnapshot trySnapshot = fixture.CreateSnapshot(
            quarter: quarter,
            remainingSeconds: remainingSeconds,
            down: 1,
            yardsToGain: 2f,
            ownYards: 98f,
            homeScore: homeScoreAfterTd,
            awayScore: awayScore,
            possession: TeamSide.Home,
            isTryAttempt: true);

        TryOption actual = fixture.Coach.SelectTry(trySnapshot, TeamSide.Home, seed: 42);
        Assert.Equal(expected, actual);

        KickIntent? tryKick = fixture.Coach.SelectKick(trySnapshot, TeamSide.Home, seed: 42);
        if (expected == TryOption.ExtraPoint)
        {
            Assert.NotNull(tryKick);
            Assert.Equal(KickKind.ExtraPoint, tryKick.Value.Kind);
            Assert.True(tryKick.Value.IsValid());
        }
        else
        {
            Assert.Null(tryKick);
        }
    }

    [Fact]
    public void Kickoffs_AttemptOnsideKickWhenTrailingLateAndDynamicLandingZoneOtherwise()
    {
        CoachFixture fixture = CoachFixture.Create("ironworks-forge", "sunbelt-zephyrs");

        // Trailing by 5 in Q4 with 120s left -> OnsideKick.
        ExhibitionSnapshot lateTrailing = fixture.CreateSnapshot(
            quarter: 4, remainingSeconds: 120, down: 1, yardsToGain: 10f, ownYards: 35f,
            homeScore: 17, awayScore: 22, possession: TeamSide.Away, kickingTeam: TeamSide.Home,
            isKickoff: true, phase: ExhibitionPhase.PreSnap);
        KickIntent? onside = fixture.Coach.SelectKick(lateTrailing, TeamSide.Home, seed: 11);
        Assert.NotNull(onside);
        Assert.Equal(KickKind.OnsideKick, onside.Value.Kind);
        Assert.True(onside.Value.IsValid());

        // Trailing by 10 in Q4 with 260s left (down by >8 with <=300s) -> OnsideKick.
        ExhibitionSnapshot multiScoreTrailing = fixture.CreateSnapshot(
            quarter: 4, remainingSeconds: 260, down: 1, yardsToGain: 10f, ownYards: 35f,
            homeScore: 10, awayScore: 20, possession: TeamSide.Away, kickingTeam: TeamSide.Home,
            isKickoff: true, phase: ExhibitionPhase.PreSnap);
        KickIntent? multiScoreOnside = fixture.Coach.SelectKick(multiScoreTrailing, TeamSide.Home, seed: 12);
        Assert.NotNull(multiScoreOnside);
        Assert.Equal(KickKind.OnsideKick, multiScoreOnside.Value.Kind);

        // Standard Q1 kickoff -> dynamic Kickoff landing inside 0-20 landing zone cleanly (no penalties).
        ExhibitionSnapshot normalKickoff = fixture.CreateSnapshot(
            quarter: 1, remainingSeconds: 900, down: 1, yardsToGain: 10f, ownYards: 35f,
            homeScore: 0, awayScore: 0, possession: TeamSide.Away, kickingTeam: TeamSide.Home,
            isKickoff: true, phase: ExhibitionPhase.PreSnap);
        var resolver = new SpecialTeamsResolver(
            RulesetCatalog.Pro2025,
            side => side == TeamSide.Home ? fixture.HomeKicker : fixture.AwayKicker,
            side => side == TeamSide.Home ? fixture.HomePunter : fixture.AwayPunter);

        int cleanLandingZoneKicks = 0;
        for (ulong seed = 1; seed <= 25; seed++)
        {
            KickIntent? kickoff = fixture.Coach.SelectKick(normalKickoff, TeamSide.Home, seed);
            Assert.NotNull(kickoff);
            Assert.Equal(KickKind.Kickoff, kickoff.Value.Kind);
            Assert.True(kickoff.Value.IsValid());

            KickOutcomeSnapshot outcome = resolver.Resolve(
                new KickResolutionContext(normalKickoff, TeamSide.Home, 1, kickoff.Value, seed));
            Assert.NotEqual(KickResultKind.OutOfBounds, outcome.ResultKind);
            if (outcome.ResultKind is KickResultKind.Returned or KickResultKind.Touchback20 or KickResultKind.Downed)
            {
                cleanLandingZoneKicks++;
            }
        }

        Assert.True(cleanLandingZoneKicks >= 18, $"Expected dynamic kickoffs to land in landing zone; got {cleanLandingZoneKicks}/25.");
    }

    [Fact]
    public void TimeoutManagement_CallsTimeoutsOnDefenseLateAndOffenseInTwoMinuteDrill()
    {
        CoachFixture fixture = CoachFixture.Create("cascadia-timber", "harbor-sentinels");

        // Defense (Away) trailing by 4 in Q4 with 110s left and clock running -> calls timeout.
        ExhibitionSnapshot defenseTrailing = fixture.CreateSnapshot(
            quarter: 4, remainingSeconds: 110, down: 2, yardsToGain: 6f, ownYards: 48f,
            homeScore: 21, awayScore: 17, possession: TeamSide.Home, clockRunning: true,
            homeTimeouts: 2, awayTimeouts: 2, phase: ExhibitionPhase.PlaySelection);
        Assert.True(fixture.Coach.ShouldCallTimeout(defenseTrailing, TeamSide.Away));
        Assert.False(fixture.Coach.ShouldCallTimeout(defenseTrailing, TeamSide.Home));

        // Offense (Home) trailing by 3 in Q4 with 48s left, clock running, 2nd down -> calls timeout.
        ExhibitionSnapshot offenseTwoMin = fixture.CreateSnapshot(
            quarter: 4, remainingSeconds: 48, down: 2, yardsToGain: 7f, ownYards: 62f,
            homeScore: 17, awayScore: 20, possession: TeamSide.Home, clockRunning: true,
            homeTimeouts: 2, awayTimeouts: 2, phase: ExhibitionPhase.PreSnap);
        Assert.True(fixture.Coach.ShouldCallTimeout(offenseTwoMin, TeamSide.Home));

        // Clock already stopped -> never waste a timeout.
        ExhibitionSnapshot clockStopped = offenseTwoMin with
        {
            GameClock = offenseTwoMin.GameClock with { Running = false }
        };
        Assert.False(fixture.Coach.ShouldCallTimeout(clockStopped, TeamSide.Home));

        // Zero timeouts -> cannot call timeout.
        ExhibitionSnapshot noTimeouts = offenseTwoMin with
        {
            Score = offenseTwoMin.Score with { HomeTimeouts = 0 }
        };
        Assert.False(fixture.Coach.ShouldCallTimeout(noTimeouts, TeamSide.Home));
    }

    [Fact]
    public void CoachingTendencies_ProduceDistinctDistributionsForIronworksForgeVsSunbeltZephyrs()
    {
        CoachFixture fixture = CoachFixture.Create("ironworks-forge", "sunbelt-zephyrs");

        ExhibitionSnapshot homeOffenseSnap = fixture.CreateSnapshot(
            quarter: 2, remainingSeconds: 540, down: 1, yardsToGain: 10f, ownYards: 40f,
            homeScore: 7, awayScore: 7, possession: TeamSide.Home);
        ExhibitionSnapshot awayOffenseSnap = fixture.CreateSnapshot(
            quarter: 2, remainingSeconds: 540, down: 1, yardsToGain: 10f, ownYards: 40f,
            homeScore: 7, awayScore: 7, possession: TeamSide.Away);

        const int samples = 300;
        int forgePasses = 0;
        int zephyrsPasses = 0;
        int forgeDeepPasses = 0;
        int zephyrsDeepPasses = 0;
        int forgeBlitzes = 0;
        int zephyrsBlitzes = 0;

        for (ulong seed = 1; seed <= samples; seed++)
        {
            string forgeOff = fixture.Coach.SelectPlay(homeOffenseSnap, TeamSide.Home, isOffense: true, fixture.OffenseIds, seed);
            string zephyrsOff = fixture.Coach.SelectPlay(awayOffenseSnap, TeamSide.Away, isOffense: true, fixture.OffenseIds, seed);

            PlayDefinition forgePlay = fixture.OffensePlaybook[forgeOff];
            PlayDefinition zephyrsPlay = fixture.OffensePlaybook[zephyrsOff];
            if (forgePlay.Kind == PlayKind.Pass)
            {
                forgePasses++;
                if (IsDeepConcept(forgePlay))
                {
                    forgeDeepPasses++;
                }
            }

            if (zephyrsPlay.Kind == PlayKind.Pass)
            {
                zephyrsPasses++;
                if (IsDeepConcept(zephyrsPlay))
                {
                    zephyrsDeepPasses++;
                }
            }

            string forgeDef = fixture.Coach.SelectPlay(awayOffenseSnap, TeamSide.Home, isOffense: false, fixture.DefenseIds, seed);
            string zephyrsDef = fixture.Coach.SelectPlay(homeOffenseSnap, TeamSide.Away, isOffense: false, fixture.DefenseIds, seed);
            if (IsBlitzPlay(fixture.DefensePlaybook[forgeDef]))
            {
                forgeBlitzes++;
            }

            if (IsBlitzPlay(fixture.DefensePlaybook[zephyrsDef]))
            {
                zephyrsBlitzes++;
            }
        }

        double forgePassRate = (double)forgePasses / samples;
        double zephyrsPassRate = (double)zephyrsPasses / samples;
        Assert.True(
            zephyrsPassRate > forgePassRate + 0.20,
            $"Expected Sunbelt Zephyrs pass rate ({zephyrsPassRate:P1}) to substantially exceed Ironworks Forge ({forgePassRate:P1}).");
        Assert.True(
            zephyrsDeepPasses > forgeDeepPasses + 20,
            $"Expected Sunbelt Zephyrs deep shots ({zephyrsDeepPasses}) to exceed Ironworks Forge ({forgeDeepPasses}).");
        Assert.True(
            forgeBlitzes > zephyrsBlitzes + 20,
            $"Expected Ironworks Forge blitzes ({forgeBlitzes}) to exceed Sunbelt Zephyrs ({zephyrsBlitzes}).");
    }

    [Fact]
    public void OpponentAdaptation_ShiftsDefenseAfterObservingHeavyRunVsHeavyPassCommits()
    {
        CoachFixture runFixture = CoachFixture.Create("cascadia-timber", "ironworks-forge");
        CoachFixture passFixture = CoachFixture.Create("cascadia-timber", "sunbelt-zephyrs");

        // Feed 10 committed heavy-run plays by Away (Ironworks Forge).
        for (int i = 1; i <= 10; i++)
        {
            ExhibitionCommit commit = runFixture.CreateCommittedPlay(
                playNumber: i,
                offense: TeamSide.Away,
                offensePlayId: i % 2 == 0 ? "goal-line-power" : "shotgun-inside-zone",
                defensePlayId: "cover2",
                down: i % 2 == 0 ? 1 : 2,
                ownYards: i >= 8 ? 84f : 42f,
                outcome: PlayOutcomeKind.Run,
                yardsGained: 5.5f,
                completion: false);
            runFixture.Coach.ObserveCommit(commit);
        }

        // Feed 10 committed heavy deep-pass plays by Away (Sunbelt Zephyrs).
        for (int i = 1; i <= 10; i++)
        {
            ExhibitionCommit commit = passFixture.CreateCommittedPlay(
                playNumber: i,
                offense: TeamSide.Away,
                offensePlayId: "shotgun-verticals",
                defensePlayId: "cover2",
                down: i % 2 == 0 ? 1 : 2,
                ownYards: i >= 8 ? 84f : 42f,
                outcome: PlayOutcomeKind.CompletedPass,
                yardsGained: 19.0f,
                completion: true);
            passFixture.Coach.ObserveCommit(commit);
        }

        OpponentTendencyProfile runProfile = runFixture.Tracker.GetProfile(TeamSide.Away);
        OpponentTendencyProfile passProfile = passFixture.Tracker.GetProfile(TeamSide.Away);

        Assert.Equal(10, runProfile.ObservedOffensePlays);
        Assert.True(runProfile.ObservedRunRate > 0.95f);
        Assert.True(runProfile.AverageFirstDownYards > 5.0f);
        Assert.True(runProfile.ObservedRedZoneRunRate > 0.95f);

        Assert.Equal(10, passProfile.ObservedOffensePlays);
        Assert.True(passProfile.ObservedPassRate > 0.95f);
        Assert.True(passProfile.ObservedDeepPassRate > 0.95f);
        Assert.True(passProfile.ObservedRedZonePassRate > 0.95f);

        // Evaluate Home defense on an identical neutral 1st-and-10 snapshot against both observed opponents.
        ExhibitionSnapshot neutral = runFixture.CreateSnapshot(
            quarter: 2, remainingSeconds: 480, down: 1, yardsToGain: 10f, ownYards: 45f,
            homeScore: 10, awayScore: 10, possession: TeamSide.Away);

        const int samples = 300;
        int heavyBoxVsRun = 0;
        int heavyBoxVsPass = 0;
        int deepShellVsRun = 0;
        int deepShellVsPass = 0;

        for (ulong seed = 1; seed <= samples; seed++)
        {
            string callVsRun = runFixture.Coach.SelectPlay(neutral, TeamSide.Home, isOffense: false, runFixture.DefenseIds, seed);
            string callVsPass = passFixture.Coach.SelectPlay(neutral, TeamSide.Home, isOffense: false, passFixture.DefenseIds, seed);

            PlayDefinition defenseVsRun = runFixture.DefensePlaybook[callVsRun];
            PlayDefinition defenseVsPass = passFixture.DefensePlaybook[callVsPass];
            if (IsManCoverage(defenseVsRun))
            {
                heavyBoxVsRun++;
            }

            if (IsManCoverage(defenseVsPass))
            {
                heavyBoxVsPass++;
            }

            if (IsDeepZoneCoverage(defenseVsRun))
            {
                deepShellVsRun++;
            }

            if (IsDeepZoneCoverage(defenseVsPass))
            {
                deepShellVsPass++;
            }
        }

        Assert.True(
            heavyBoxVsRun > heavyBoxVsPass + 60,
            $"Expected tightened run defense vs heavy run ({heavyBoxVsRun}) > vs heavy pass ({heavyBoxVsPass}).");
        Assert.True(
            deepShellVsPass > deepShellVsRun + 60,
            $"Expected deeper shell vs Air Raid ({deepShellVsPass}) > vs heavy run ({deepShellVsRun}).");
    }

    [Fact]
    public void OpponentAdaptation_AppliesBoundedRecencyDecay()
    {
        CoachFixture fixture = CoachFixture.Create("cascadia-timber", "harbor-sentinels");

        // First 8 plays are all runs.
        for (int i = 1; i <= 8; i++)
        {
            fixture.Tracker.ObserveCommit(fixture.CreateCommittedPlay(
                playNumber: i, offense: TeamSide.Away, offensePlayId: "shotgun-inside-zone",
                defensePlayId: "cover2", down: 1, ownYards: 35f,
                outcome: PlayOutcomeKind.Run, yardsGained: 4f, completion: false));
        }

        float initialPassRate = fixture.Tracker.GetProfile(TeamSide.Away).ObservedPassRate;
        Assert.Equal(0f, initialPassRate, 4);

        // Next 10 plays are all passes -> recency decay should weight recent passes much higher than older runs.
        for (int i = 9; i <= 18; i++)
        {
            fixture.Tracker.ObserveCommit(fixture.CreateCommittedPlay(
                playNumber: i, offense: TeamSide.Away, offensePlayId: "shotgun-slants",
                defensePlayId: "cover3", down: 1, ownYards: 40f,
                outcome: PlayOutcomeKind.CompletedPass, yardsGained: 9f, completion: true));
        }

        float shiftedPassRate = fixture.Tracker.GetProfile(TeamSide.Away).ObservedPassRate;
        Assert.True(shiftedPassRate > 0.72f, $"Expected decayed pass rate > 0.72 after 10 straight passes; got {shiftedPassRate:F3}.");
        Assert.True(shiftedPassRate < 1.0f);
    }

    [Fact]
    public void SituationalPlayCalls_FavorSituationalConceptsInTwoMinuteGoalLineAndPrevent()
    {
        CoachFixture fixture = CoachFixture.Create("cascadia-timber", "harbor-sentinels");

        // Two-minute drill favors two-minute-out.
        ExhibitionSnapshot twoMin = fixture.CreateSnapshot(
            quarter: 4, remainingSeconds: 75, down: 1, yardsToGain: 10f, ownYards: 42f,
            homeScore: 14, awayScore: 20, possession: TeamSide.Home, clockRunning: true);

        int sidelineOutCalls = 0;
        for (ulong seed = 1; seed <= 120; seed++)
        {
            if (fixture.Coach.SelectPlay(twoMin, TeamSide.Home, isOffense: true, fixture.OffenseIds, seed) == "two-minute-out")
            {
                sidelineOutCalls++;
            }
        }

        Assert.True(sidelineOutCalls >= 35, $"Expected heavy two-minute-out usage in 2-minute drill; got {sidelineOutCalls}/120.");

        // Prevent defense when leading late in Q4 with opponent outside red zone.
        ExhibitionSnapshot preventSpot = fixture.CreateSnapshot(
            quarter: 4, remainingSeconds: 38, down: 2, yardsToGain: 10f, ownYards: 45f,
            homeScore: 24, awayScore: 17, possession: TeamSide.Away, clockRunning: true);

        int preventCalls = 0;
        for (ulong seed = 1; seed <= 120; seed++)
        {
            if (fixture.Coach.SelectPlay(preventSpot, TeamSide.Home, isOffense: false, fixture.DefenseIds, seed) == "cover4-prevent")
            {
                preventCalls++;
            }
        }

        Assert.True(preventCalls >= 55, $"Expected heavy cover4-prevent usage late with lead; got {preventCalls}/120.");

        // Goal-line defense favors goal-line-bear.
        ExhibitionSnapshot goalLineSpot = fixture.CreateSnapshot(
            quarter: 3, remainingSeconds: 400, down: 2, yardsToGain: 2f, ownYards: 98f,
            homeScore: 14, awayScore: 14, possession: TeamSide.Away);

        int bearCalls = 0;
        for (ulong seed = 1; seed <= 120; seed++)
        {
            if (fixture.Coach.SelectPlay(goalLineSpot, TeamSide.Home, isOffense: false, fixture.DefenseIds, seed) == "goal-line-bear")
            {
                bearCalls++;
            }
        }

        Assert.True(bearCalls >= 45, $"Expected heavy goal-line-bear usage on goal line; got {bearCalls}/120.");
    }

    [Fact]
    public void FairnessAndDeterminism_NeverPeeksUnrevealedOpponentSelectionAndIsSeedDeterministic()
    {
        CoachFixture first = CoachFixture.Create("ironworks-forge", "sunbelt-zephyrs");
        CoachFixture second = CoachFixture.Create("ironworks-forge", "sunbelt-zephyrs");

        ExhibitionSnapshot baseSnap = first.CreateSnapshot(
            quarter: 2, remainingSeconds: 320, down: 2, yardsToGain: 6f, ownYards: 52f,
            homeScore: 10, awayScore: 14, possession: TeamSide.Home);

        // Mutate unrevealed opponent selection on the snapshot: coach MUST ignore it completely!
        ExhibitionSnapshot revealedRun = baseSnap with { SelectedOffensePlayId = "goal-line-power" };
        ExhibitionSnapshot revealedDeep = baseSnap with { SelectedOffensePlayId = "shotgun-verticals" };
        ExhibitionSnapshot revealedBlitz = baseSnap with { SelectedDefensePlayId = "cover1-blitz" };
        ExhibitionSnapshot revealedPrevent = baseSnap with { SelectedDefensePlayId = "cover4-prevent" };

        for (ulong seed = 1; seed <= 100; seed++)
        {
            // Defense must produce the exact same call regardless of snapshot.SelectedOffensePlayId.
            string defBase = first.Coach.SelectPlay(baseSnap, TeamSide.Away, isOffense: false, first.DefenseIds, seed);
            string defRun = first.Coach.SelectPlay(revealedRun, TeamSide.Away, isOffense: false, first.DefenseIds, seed);
            string defDeep = first.Coach.SelectPlay(revealedDeep, TeamSide.Away, isOffense: false, first.DefenseIds, seed);
            string defSecond = second.Coach.SelectPlay(baseSnap, TeamSide.Away, isOffense: false, second.DefenseIds, seed);

            Assert.Equal(defBase, defRun);
            Assert.Equal(defBase, defDeep);
            Assert.Equal(defBase, defSecond);

            // Offense must produce the exact same call regardless of snapshot.SelectedDefensePlayId.
            string offBase = first.Coach.SelectPlay(baseSnap, TeamSide.Home, isOffense: true, first.OffenseIds, seed);
            string offBlitz = first.Coach.SelectPlay(revealedBlitz, TeamSide.Home, isOffense: true, first.OffenseIds, seed);
            string offPrevent = first.Coach.SelectPlay(revealedPrevent, TeamSide.Home, isOffense: true, first.OffenseIds, seed);
            string offSecond = second.Coach.SelectPlay(baseSnap, TeamSide.Home, isOffense: true, second.OffenseIds, seed);

            Assert.Equal(offBase, offBlitz);
            Assert.Equal(offBase, offPrevent);
            Assert.Equal(offBase, offSecond);
        }
    }

    [Fact]
    public void AllFourCoachesCallTheNewPlayActionPassesFromTheSharedExhibitionPlaybook()
    {
        string[] playActionIds =
        [
            "shotgun-pa-glance", "pistol-pa-crossers", "i-form-pa-shot", "singleback-pa-boot", "singleback-pa-sail"
        ];

        for (int i = 0; i < AllTeamIds.Length; i++)
        {
            string team = AllTeamIds[i];
            CoachFixture fixture = CoachFixture.Create(team, AllTeamIds[(i + 1) % AllTeamIds.Length]);
            ExhibitionSnapshot situation = fixture.CreateSnapshot(
                quarter: 2, remainingSeconds: 320, down: 1, yardsToGain: 10f, ownYards: 45f,
                homeScore: 7, awayScore: 7, possession: TeamSide.Home);
            var calls = new HashSet<string>(StringComparer.Ordinal);
            for (ulong seed = 1; seed <= 512; seed++)
            {
                calls.Add(fixture.Coach.SelectPlay(situation, TeamSide.Home, isOffense: true, fixture.OffenseIds, seed));
            }

            foreach (string id in playActionIds)
            {
                Assert.True(calls.Contains(id), $"Expected {team} to select {id} in the seeded sweep.");
            }
        }
    }

    [Fact]
    public void AllSixNewSituationalPlaybooks_ValidateResolveAcrossAllFourTeamsAndHaveLegalAlignment()
    {
        string contentBase = ExhibitionFactory.FindDefaultContentBaseDirectory();
        string playsDir = Path.Combine(contentBase, "plays");
        TeamCatalog teams = TeamCatalog.LoadDirectory(Path.Combine(contentBase, "teams"));
        Assert.Equal(AllTeamIds.Length, teams.Count);

        var loadedOffense = new List<PlayDefinition>();
        foreach (string id in NewOffensePlayIds)
        {
            string path = Path.Combine(playsDir, id + ".offense.json");
            Assert.True(File.Exists(path), $"Expected new offense play file '{path}'.");
            PlayDefinition play = PlaybookLoader.LoadOffenseFile(path);
            Assert.Equal(id, play.Id);
            Assert.Equal(PlayDefinition.CurrentSchemaVersion, play.SchemaVersion);
            Assert.Equal(11, play.Slots.Count);
            Assert.Equal(11, play.Assignments.Count);
            loadedOffense.Add(play);
        }

        var loadedDefense = new List<PlayDefinition>();
        foreach (string id in NewDefensePlayIds)
        {
            string path = Path.Combine(playsDir, id + ".defense.json");
            Assert.True(File.Exists(path), $"Expected new defense play file '{path}'.");
            PlayDefinition play = PlaybookLoader.LoadFile(path);
            Assert.Equal(id, play.Id);
            Assert.Equal(PlayDefinition.CurrentSchemaVersion, play.SchemaVersion);
            Assert.Equal(11, play.Slots.Count);
            Assert.Equal(11, play.Assignments.Count);
            loadedDefense.Add(play);
        }

        // Verify DepthChartResolver.ResolveMatchup AND AlignmentValidator across all 4 teams and all new play pairs.
        foreach (string offenseTeamId in AllTeamIds)
        {
            TeamDefinition offenseTeam = teams.Get(offenseTeamId);
            foreach (string defenseTeamId in AllTeamIds)
            {
                TeamDefinition defenseTeam = teams.Get(defenseTeamId);
                foreach (PlayDefinition offense in loadedOffense)
                {
                    foreach (PlayDefinition defense in loadedDefense)
                    {
                        DepthChartMatchup matchup = DepthChartResolver.ResolveMatchup(
                            offenseTeam, offense, defenseTeam, defense);
                        Assert.Equal(22, matchup.AbilityOverrides.Length);
                        Assert.Equal(11, matchup.Offense.Lineup.Length);
                        Assert.Equal(11, matchup.Defense.Lineup.Length);

                        var options = new PlayOptions(
                            offense,
                            defense,
                            defense.Shell ?? CoverageShell.Man,
                            Seed: 42,
                            ScriptedQuarterback: true,
                            AbilityOverrides: matchup.AbilityOverrides,
                            LineOfScrimmageXMeters: 0f,
                            AttackSign: 1,
                            FullField: true);
                        options.Validate();

                        using var runner = PlayDrill.Create(options, new MatchId(1));
                        ImmutableArray<PenaltyFlag> alignmentFlags = AlignmentValidator.Inspect(
                            runner.Snapshot, offense, 0f, 1, TeamSide.Home, new SimulationTick(1));
                        Assert.Empty(alignmentFlags);
                    }
                }
            }
        }
    }

    [Fact]
    public void SituationalCoach_DrivesFullDeterministicExhibitionMatchToFinal()
    {
        string contentBase = ExhibitionFactory.FindDefaultContentBaseDirectory();
        TeamCatalog catalog = TeamCatalog.LoadDirectory(Path.Combine(contentBase, "teams"));
        TeamDefinition home = catalog.Get("ironworks-forge");
        TeamDefinition away = catalog.Get("sunbelt-zephyrs");
        (ImmutableArray<PlayDefinition> offense, ImmutableArray<PlayDefinition> defense) =
            ExhibitionFactory.LoadScrimmagePlaybooks(Path.Combine(contentBase, "plays"));

        var offenseMap = offense.ToDictionary(static p => p.Id, StringComparer.Ordinal);
        var defenseMap = defense.ToDictionary(static p => p.Id, StringComparer.Ordinal);

        var trackerA = new OpponentAdaptationTracker(offenseMap, defenseMap);
        var coachA = new SituationalCoach(home, away, offense, defense, trackerA);
        var trackerB = new OpponentAdaptationTracker(offenseMap, defenseMap);
        var coachB = new SituationalCoach(home, away, offense, defense, trackerB);

        var config = new ExhibitionConfig(
            HomeTeamId: home.Id,
            AwayTeamId: away.Id,
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 2026,
            QuarterLengthSeconds: 180,
            OvertimeEnabled: true);

        using ExhibitionSessionBundle bundleA = ExhibitionFactory.Create(config, coach: coachA, contentBaseDirectory: contentBase);
        using ExhibitionSessionBundle bundleB = ExhibitionFactory.Create(config, coach: coachB, contentBaseDirectory: contentBase);

        const int maxTicks = 120_000;
        for (int tick = 0; tick < maxTicks && bundleA.Match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
        {
            ExhibitionCommit commitA = bundleA.Match.AdvanceOneTick();
            ExhibitionCommit commitB = bundleB.Match.AdvanceOneTick();
            coachA.ObserveCommit(commitA);
            coachB.ObserveCommit(commitB);
            Assert.Equal(commitA.After.StateHash, commitB.After.StateHash);
        }

        Assert.Equal(ExhibitionPhase.Final, bundleA.Match.Snapshot.Phase);
        Assert.Equal(bundleA.Match.Snapshot.StateHash, bundleB.Match.Snapshot.StateHash);
        Assert.True(
            trackerA.GetProfile(TeamSide.Home).ObservedOffensePlays +
            trackerA.GetProfile(TeamSide.Away).ObservedOffensePlays > 10);
    }

    [Fact]
    public void SituationFlags_IdentifyEndOfHalfAndLateLead()
    {
        CoachFixture fixture = CoachFixture.Create("cascadia-timber", "harbor-sentinels");

        ExhibitionSnapshot endOfHalf = fixture.CreateSnapshot(
            quarter: 2, remainingSeconds: 92, down: 1, yardsToGain: 10f, ownYards: 42f,
            homeScore: 14, awayScore: 7, possession: TeamSide.Home, clockRunning: true);
        ExhibitionSnapshot notEndOfHalf = fixture.CreateSnapshot(
            quarter: 2, remainingSeconds: 400, down: 1, yardsToGain: 10f, ownYards: 42f,
            homeScore: 14, awayScore: 7, possession: TeamSide.Home, clockRunning: true);
        ExhibitionSnapshot lateLead = fixture.CreateSnapshot(
            quarter: 4, remainingSeconds: 240, down: 2, yardsToGain: 6f, ownYards: 40f,
            homeScore: 24, awayScore: 17, possession: TeamSide.Home, clockRunning: true);
        ExhibitionSnapshot lateTrail = fixture.CreateSnapshot(
            quarter: 4, remainingSeconds: 240, down: 2, yardsToGain: 6f, ownYards: 40f,
            homeScore: 17, awayScore: 24, possession: TeamSide.Home, clockRunning: true);
        ExhibitionSnapshot defenseLead = fixture.CreateSnapshot(
            quarter: 4, remainingSeconds: 48, down: 2, yardsToGain: 10f, ownYards: 45f,
            homeScore: 24, awayScore: 17, possession: TeamSide.Away, clockRunning: true);

        Assert.True(GameSituationEvaluator.Evaluate(
            endOfHalf, TeamSide.Home, fixture.HomeTeam.Tendencies, fixture.HomeKicker).IsEndOfHalf);
        Assert.False(GameSituationEvaluator.Evaluate(
            notEndOfHalf, TeamSide.Home, fixture.HomeTeam.Tendencies, fixture.HomeKicker).IsEndOfHalf);
        Assert.True(GameSituationEvaluator.Evaluate(
            lateLead, TeamSide.Home, fixture.HomeTeam.Tendencies, fixture.HomeKicker).IsProtectingLead);
        Assert.False(GameSituationEvaluator.Evaluate(
            lateTrail, TeamSide.Home, fixture.HomeTeam.Tendencies, fixture.HomeKicker).IsProtectingLead);
        Assert.False(GameSituationEvaluator.Evaluate(
            defenseLead, TeamSide.Home, fixture.HomeTeam.Tendencies, fixture.HomeKicker).IsProtectingLead);
    }

    private static bool IsDeepConcept(PlayDefinition play) =>
        play.Assignments.Any(static a => a.Kind == AssignmentKind.PassRoute && a.DepthMeters >= 18f);

    private static bool IsBlitzPlay(PlayDefinition play) =>
        play.Assignments.Count(static a => a.Kind == AssignmentKind.Rush) >= 5;

    private static bool IsManCoverage(PlayDefinition play) =>
        play.Shell == CoverageShell.Man || play.Assignments.Count(static a => a.Kind == AssignmentKind.ManCover) >= 4;

    private static bool IsDeepZoneCoverage(PlayDefinition play) =>
        !IsBlitzPlay(play) &&
        play.Assignments.Count(static a => a.Kind == AssignmentKind.ZoneCover && a.DepthMeters >= 15f) >= 2;

    internal sealed class CoachFixture
    {
        public required TeamDefinition HomeTeam { get; init; }
        public required TeamDefinition AwayTeam { get; init; }
        public required KickerAttributes HomeKicker { get; init; }
        public required KickerAttributes AwayKicker { get; init; }
        public required KickerAttributes HomePunter { get; init; }
        public required KickerAttributes AwayPunter { get; init; }
        public required Dictionary<string, PlayDefinition> OffensePlaybook { get; init; }
        public required Dictionary<string, PlayDefinition> DefensePlaybook { get; init; }
        public required ImmutableArray<string> OffenseIds { get; init; }
        public required ImmutableArray<string> DefenseIds { get; init; }
        public required OpponentAdaptationTracker Tracker { get; init; }
        public required SituationalCoach Coach { get; init; }
        public required ExhibitionConfig Config { get; init; }

        public static CoachFixture Create(string homeTeamId, string awayTeamId)
        {
            string contentBase = ExhibitionFactory.FindDefaultContentBaseDirectory();
            TeamCatalog catalog = TeamCatalog.LoadDirectory(Path.Combine(contentBase, "teams"));
            TeamDefinition home = catalog.Get(homeTeamId);
            TeamDefinition away = catalog.Get(awayTeamId);
            (ImmutableArray<PlayDefinition> offense, ImmutableArray<PlayDefinition> defense) =
                ExhibitionFactory.LoadScrimmagePlaybooks(Path.Combine(contentBase, "plays"));

            var offenseMap = offense.ToDictionary(static p => p.Id, StringComparer.Ordinal);
            var defenseMap = defense.ToDictionary(static p => p.Id, StringComparer.Ordinal);
            var tracker = new OpponentAdaptationTracker(offenseMap, defenseMap);
            var teams = new Dictionary<TeamSide, TeamDefinition>
            {
                [TeamSide.Home] = home,
                [TeamSide.Away] = away
            };
            var coach = new SituationalCoach(teams, offenseMap, defenseMap, tracker);
            var config = new ExhibitionConfig(
                home.Id, away.Id, ControlMode.Ai, ControlMode.Ai, RulesetCatalog.Pro2025, Seed: 42);

            return new CoachFixture
            {
                HomeTeam = home,
                AwayTeam = away,
                HomeKicker = DepthChartResolver.SelectKickerPlayer(home).Kicker!,
                AwayKicker = DepthChartResolver.SelectKickerPlayer(away).Kicker!,
                HomePunter = DepthChartResolver.SelectPunterPlayer(home).Kicker!,
                AwayPunter = DepthChartResolver.SelectPunterPlayer(away).Kicker!,
                OffensePlaybook = offenseMap,
                DefensePlaybook = defenseMap,
                OffenseIds = [.. offenseMap.Keys.Order(StringComparer.Ordinal)],
                DefenseIds = [.. defenseMap.Keys.Order(StringComparer.Ordinal)],
                Tracker = tracker,
                Coach = coach,
                Config = config
            };
        }

        public ExhibitionSnapshot CreateSnapshot(
            int quarter,
            int remainingSeconds,
            int down,
            float yardsToGain,
            float ownYards,
            int homeScore,
            int awayScore,
            TeamSide possession,
            bool clockRunning = false,
            int homeTimeouts = 3,
            int awayTimeouts = 3,
            bool isOvertime = false,
            bool isTryAttempt = false,
            bool isKickoff = false,
            TeamSide? kickingTeam = null,
            ExhibitionPhase phase = ExhibitionPhase.PlaySelection,
            int playNumber = 12,
            int driveNumber = 3)
        {
            int quarterTicks = Config.Ruleset.QuarterLengthSeconds * ExhibitionMatch.TickRateHz;
            var clock = new GameClockState(
                quarter,
                isOvertime,
                isOvertime ? 1 : 0,
                remainingSeconds * ExhibitionMatch.TickRateHz,
                clockRunning,
                remainingSeconds <= 120,
                quarterTicks);
            var playClock = new PlayClockState(25 * ExhibitionMatch.TickRateHz, true, 40);
            float lineToGain = MathF.Min(100f, ownYards + yardsToGain);
            var downState = new DownDistanceState(
                down, yardsToGain, ownYards, lineToGain, lineToGain >= 100f, 1, isTryAttempt, isKickoff);
            var score = new ScoreState(
                homeScore, awayScore, [0, 0, 0, 0], [0, 0, 0, 0], homeTimeouts, awayTimeouts);

            return new ExhibitionSnapshot(
                new MatchId(1),
                new SimulationTick(100 + playNumber),
                phase,
                Config,
                possession,
                kickingTeam,
                score,
                clock,
                playClock,
                downState,
                ActivePlaySnapshot: null,
                SelectedOffensePlayId: null,
                SelectedDefensePlayId: null,
                PendingPenalties: [],
                LastRuling: null,
                PlayNumber: playNumber,
                DriveNumber: driveNumber,
                Winner: null,
                IsTie: false,
                StateHash: "fixture-hash");
        }

        public ExhibitionCommit CreateCommittedPlay(
            int playNumber,
            TeamSide offense,
            string offensePlayId,
            string defensePlayId,
            int down,
            float ownYards,
            PlayOutcomeKind outcome,
            float yardsGained,
            bool completion)
        {
            ExhibitionSnapshot before = CreateSnapshot(
                quarter: 1,
                remainingSeconds: 800 - playNumber * 20,
                down: down,
                yardsToGain: 10f,
                ownYards: ownYards,
                homeScore: 0,
                awayScore: 0,
                possession: offense,
                phase: ExhibitionPhase.DeadBall,
                playNumber: playNumber) with
            {
                SelectedOffensePlayId = offensePlayId,
                SelectedDefensePlayId = defensePlayId
            };

            ExhibitionSnapshot after = before with
            {
                GameTick = new SimulationTick(before.GameTick.Value + 1),
                Phase = ExhibitionPhase.BetweenPlays
            };

            var ruling = new PlayRuling(
                outcome,
                ScoringKind.None,
                null,
                0,
                DeadBallReason.DownByContact,
                new Vector3(0f, 0f, 0f),
                0f,
                yardsGained,
                PossessionChanged: false,
                NextPossessionTeam: offense,
                FirstDownEarned: yardsGained >= 10f,
                ClockStops: outcome == PlayOutcomeKind.IncompletePass,
                ClockRestartsOnReady: false,
                ClockRestartsOnSnap: outcome == PlayOutcomeKind.IncompletePass,
                PlayClockResetSeconds: 40,
                UntimedDown: false,
                Penalties: [],
                Summary: "Committed test play.",
                ReplayDown: false,
                Completion: completion);

            var playCommit = new ExhibitionPlayCommit(
                offense,
                before.DownDistance,
                ruling,
                History: [],
                SimulationEvents: [],
                Kick: null);

            return new ExhibitionCommit(before, after, [], playCommit);
        }
    }
}

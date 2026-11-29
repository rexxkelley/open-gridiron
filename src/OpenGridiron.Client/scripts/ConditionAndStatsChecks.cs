// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Stats;
using OpenGridiron.Simulation.Teams;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Deterministic headless client checks for Issue #51 (authoritative fatigue, wear, recovery,
/// substitution reasons across Play Caller + HUD + Field Actors) and Issue #54 (scorebug possession
/// &amp; timeout pips, committed result cues for loss/sack/incompletion/turnover/2MW/timeout/scoring-drive,
/// MatchStats parity, 1 cue per play, and zero stale notifications across plays/timeouts/rematches).
/// Wired into <c>--exhibition-check</c>.
/// </summary>
internal static class ConditionAndStatsChecks
{
    private const float StepDt = 1f / 60f;

    public static void Run(Node3D host, ExhibitionSnapshot baseSnapshot)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(baseSnapshot);

        CheckAuthoritativeConditionAndSubstitutions(host, baseSnapshot.Config);
        CheckPlayResultCuesScorebugStatsAndZeroStale(host, baseSnapshot);
        CheckLivePlaceKickOutcomeCues(baseSnapshot);

        GD.Print("OPENGRIDIRON_CONDITION_AND_STATS_CHECKS_OK fatigue_sync=True sub_reasons=True result_cues=True stats_parity=True zero_stale=True");
    }

    private static void CheckAuthoritativeConditionAndSubstitutions(Node3D host, ExhibitionConfig baseConfig)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        ExhibitionConfig config = baseConfig with
        {
            HomeTeamId = catalog.Teams[1].Id,
            AwayTeamId = catalog.Teams[0].Id,
            HomeControl = ControlMode.Human,
            AwayControl = ControlMode.Human,
            Seed = 51,
            QuarterLengthSeconds = 180,
            OvertimeEnabled = false
        };

        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            // Advance coin toss & kickoff to first scrimmage PlaySelection.
            StepUntil(controller, static s => s.Phase == ExhibitionPhase.CoinToss, 20);
            Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive), "CoinToss failed.");
            StepThroughKickoff(controller);

            TeamSide offSide = controller.Match.Snapshot.Possession;
            TeamSide defSide = offSide == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
            Require(controller.TrySubmitGameCommand(offSide, ExhibitionCommandKind.SelectOffensePlay,
                playId: "shotgun-verticals"), "SelectOffensePlay failed.");
            controller.AdvanceOneAuthoritativeTick();
            Require(controller.TrySubmitGameCommand(defSide, ExhibitionCommandKind.SelectDefensePlay,
                playId: "cover3"), "SelectDefensePlay failed.");
            StepUntil(controller, static s => s.Phase == ExhibitionPhase.PreSnap, 40);
            controller.PresentActivePlay(StepDt);

            // 1. Verify initial authoritative stamina/wear parity across Match, HUD Identity Pill, and Field Actor!
            ActorRosterIdentity qbBefore = controller.ActiveRosterIdentitiesForCheck[new PlayerId(1)];
            PlayerConditionSnapshot authBefore = controller.Match.GetPlayerCondition(offSide, qbBefore.RosterPlayer.PlayerId);
            ContactActor qbActor = controller.ActivePlayActorsForCheck[new PlayerId(1)];
            Require(MathF.Abs(qbActor.Stamina - authBefore.Stamina) < 0.0005f,
                "On-field ContactActor stamina must match ExhibitionMatch authoritative stamina.");
            Require(Math.Abs(controller.Hud.IdentityStaminaValue - Math.Round(authBefore.Stamina * 100f)) <= 1.0,
                "HUD ActivePlayerIdentityPill stamina must match ExhibitionMatch authoritative stamina.");

            // Snap and run a live play so players exert energy & accumulate wear!
            Require(controller.TrySubmitGameCommand(offSide, ExhibitionCommandKind.Snap), "Snap failed.");
            StepUntil(controller, static s => s.Phase == ExhibitionPhase.LivePlay, 20);
            for (int t = 0; t < 180 && controller.Match.Snapshot.Phase == ExhibitionPhase.LivePlay; t++)
            {
                controller.AdvanceOneAuthoritativeTick();
                controller.PresentActivePlay(StepDt);
                if (controller.Match.Snapshot.Phase == ExhibitionPhase.LivePlay)
                {
                    PlayerConditionSnapshot liveAuth = controller.Match.GetPlayerCondition(offSide, qbBefore.RosterPlayer.PlayerId);
                    ContactActor liveActor = controller.ActivePlayActorsForCheck[new PlayerId(1)];
                    Require(MathF.Abs(liveActor.Stamina - liveAuth.Stamina) < 0.002f,
                        $"Live play ContactActor stamina ({liveActor.Stamina:F4}) must equal authoritative ({liveAuth.Stamina:F4}).");
                }
            }

            StepUntil(controller, static s => s.Phase == ExhibitionPhase.BetweenPlays || s.Phase == ExhibitionPhase.PlaySelection || s.Phase == ExhibitionPhase.PenaltyEnforcement, 400);
            if (controller.Match.Snapshot.Phase == ExhibitionPhase.PenaltyEnforcement && !controller.Match.Snapshot.PendingPenalties.IsDefaultOrEmpty)
            {
                TeamSide deciding = controller.Match.Snapshot.PendingPenalties[0].OffendingTeam == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
                controller.TrySubmitGameCommand(deciding, ExhibitionCommandKind.DeclinePenalty);
            }

            StepUntil(controller, static s => s.Phase == ExhibitionPhase.PlaySelection, 120);
            PlayerConditionSnapshot afterPlayAuth = controller.Match.GetPlayerCondition(offSide, qbBefore.RosterPlayer.PlayerId);
            Require(afterPlayAuth.Wear > 0f, "Live play must record authoritative cumulative wear > 0.");
            offSide = controller.Match.Snapshot.Possession;

            // 2. Verify PlayCaller ConditionStatusText & InspectorConditionText reflect exact authoritative TeamConditionSummary!
            TeamConditionSummary offCond = controller.Match.GetTeamCondition(offSide);
            int expectedAvgPct = Math.Clamp((int)MathF.Round(offCond.AverageStamina * 100f), 0, 100);
            Require(controller.PlayCaller.IsPlayCallerVisible &&
                    controller.PlayCaller.ConditionStatusText.Contains($"{expectedAvgPct}% AVG", StringComparison.Ordinal),
                $"PlayCaller ConditionStatusText ('{controller.PlayCaller.ConditionStatusText}') must match authoritative {expectedAvgPct}% AVG.");
            Require(controller.PlayCaller.InspectorConditionText.Contains("Lineup:", StringComparison.Ordinal),
                "PlayCaller Inspector must show authoritative lineup condition.");

            // 3. Call Timeout and verify authoritative recovery propagates immediately to PlayCaller!
            PlayerId trackedQbId = offCond.RosterConditions
                .OrderByDescending(static c => c.Fatigue)
                .First().PlayerId;
            float fatigueBeforeTimeout = controller.Match.GetPlayerCondition(offSide, trackedQbId).Fatigue;
            Require(controller.TrySubmitGameCommand(offSide, ExhibitionCommandKind.CallTimeout), "CallTimeout failed.");
            controller.AdvanceOneAuthoritativeTick();
            float fatigueAfterTimeout = controller.Match.GetPlayerCondition(offSide, trackedQbId).Fatigue;
            Require(fatigueAfterTimeout <= fatigueBeforeTimeout,
                "Timeout must recover or maintain authoritative fatigue at wear floor.");
            string expectedPips = "■ ■ □";
            string actualPips = offSide == TeamSide.Home ? controller.Hud.HomeTimeoutsText : controller.Hud.AwayTimeoutsText;
            Require(actualPips == expectedPips,
                $"After 1 timeout in regulation, scorebug must show '{expectedPips}', got '{actualPips}'.");

            // 4. Verify legal depth-chart substitution + reason synchronization across PlayCaller, Field Actor, and HUD!
            TeamDefinition awayTeam = controller.AwayTeam;
            PlayDefinition slants = controller.Match.OffensePlaybook["shotgun-slants"];
            RosterPlayerDefinition starterWr = awayTeam.Roster
                .Where(static p => p.PrimaryRole == PositionRole.Receiver)
                .OrderBy(static p => p.DepthOrder)
                .First();
            RosterPlayerDefinition backupWr = awayTeam.Roster
                .Where(static p => p.PrimaryRole == PositionRole.Receiver)
                .OrderBy(static p => p.DepthOrder)
                .Skip(3)
                .First();

            var subFatigue = new FatigueTracker();
            subFatigue.SetWear(starterWr.PlayerId, 0.22f);
            subFatigue.SetFatigue(starterWr.PlayerId, 0.86f);
            DepthChartResolution resolvedSub = DepthChartResolver.ResolveOffense(awayTeam, slants, subFatigue);
            Require(resolvedSub.Substitutions.Length >= 1 &&
                    resolvedSub.Substitutions[0].Reason == DepthChartSubstitutionReason.CumulativeWear,
                "Fatigued/worn starter WR must trigger CumulativeWear substitution.");

            var subSummary = new TeamConditionSummary(
                TeamSide.Away, 0.88f, 0.14f, 0.24f, 1, 1, 0,
                starterWr, subFatigue.GetCondition(starterWr.PlayerId),
                resolvedSub.Substitutions,
                [.. awayTeam.Roster.Select(p => subFatigue.GetCondition(p.PlayerId))]);
            controller.PlayCaller.ShowPlaySelection(
                controller.Match.Snapshot,
                TeamSide.Away,
                isOffense: true,
                awayTeam,
                controller.Match.OffensePlaybook,
                controller.Match.DefensePlaybook,
                showTryChoice: false,
                condition: subSummary,
                lineupPreview: p => DepthChartResolver.ResolveOffense(awayTeam, p, subFatigue));
            Require(controller.PlayCaller.ConditionStatusText.Contains("SUB", StringComparison.Ordinal) &&
                    controller.PlayCaller.ConditionStatusText.Contains($"#{starterWr.JerseyNumber}", StringComparison.Ordinal),
                $"PlayCaller condition header must surface active substitution reason/player, got '{controller.PlayCaller.ConditionStatusText}'.");
            Require(controller.PlayCaller.InspectorConditionText.Contains("Sub:", StringComparison.Ordinal) &&
                    controller.PlayCaller.InspectorConditionText.Contains("wear", StringComparison.OrdinalIgnoreCase),
                $"PlayCaller inspector must explain substitution reason, got '{controller.PlayCaller.InspectorConditionText}'.");

            Dictionary<PlayerId, ActorRosterIdentity> subIdentities = RosterIdentityResolver.ResolveScrimmage(
                awayTeam, controller.HomeTeam, slants, controller.Match.DefensePlaybook["cover2"], subFatigue, null);
            ActorRosterIdentity promotedIdentity = subIdentities.Values.First(id => id.Substitution is not null);
            Require(promotedIdentity.RosterPlayer.PlayerId != starterWr.PlayerId &&
                    promotedIdentity.FormatOverheadText(true, false, true).Contains("SUB", StringComparison.Ordinal) &&
                    promotedIdentity.FormatConditionDetail().Contains($"SUB for #{starterWr.JerseyNumber}", StringComparison.Ordinal),
                "On-field and HUD identity projections must match PlayCaller substitution status.");
            _ = backupWr;
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    /// <summary>
    /// Review regression: live place kicks share the kickoff outcome projector. A good field goal or try must credit
    /// the kicking team, and a punt that is downed must read as a punt, never as a downed kickoff.
    /// </summary>
    private static void CheckLivePlaceKickOutcomeCues(ExhibitionSnapshot baseSnapshot)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        TeamDefinition home = catalog.Teams[1];
        TeamDefinition away = catalog.Teams[0];
        ExhibitionSnapshot before = baseSnapshot with { Possession = TeamSide.Home, KickingTeam = null };
        KickOutcomeSnapshot Outcome(KickKind kind, KickResultKind result) =>
            new(kind, 24f, 0.56f, 9f, 2.6f, System.Numerics.Vector3.Zero, 0f, 4f, result, 0f, 0f);
        ExhibitionResultCue Cue(KickKind kind, KickResultKind result) =>
            ExhibitionResultCueProjector.ProjectKickoffOutcomeCue(before, before, Outcome(kind, result),
                ImmutableArray<ExhibitionEvent>.Empty, home, away);

        ExhibitionResultCue fieldGoal = Cue(KickKind.FieldGoal, KickResultKind.Good);
        Require(fieldGoal.Title == "FIELD GOAL GOOD!" && fieldGoal.Category == ResultCueCategory.FieldGoalGood &&
                fieldGoal.Detail.Contains("+3", StringComparison.Ordinal) &&
                fieldGoal.Detail.Contains(home.Name, StringComparison.Ordinal),
            $"A good live field goal must credit the kicking team, got '{fieldGoal.Title}' / '{fieldGoal.Detail}'.");
        ExhibitionResultCue pat = Cue(KickKind.ExtraPoint, KickResultKind.Good);
        Require(pat.Title == "EXTRA POINT GOOD" && pat.Detail.Contains("+1", StringComparison.Ordinal),
            $"A good live try must read EXTRA POINT GOOD +1, got '{pat.Title}' / '{pat.Detail}'.");
        ExhibitionResultCue wide = Cue(KickKind.FieldGoal, KickResultKind.MissedWideRight);
        Require(wide.Title == "NO GOOD · WIDE RIGHT" && wide.Detail.StartsWith(away.Abbreviation, StringComparison.Ordinal),
            $"A missed field goal must give the defense the ball, got '{wide.Title}' / '{wide.Detail}'.");
        Require(Cue(KickKind.Punt, KickResultKind.Downed).Title == "PUNT DOWNED",
            "A downed live punt must read PUNT DOWNED.");
        Require(Cue(KickKind.Kickoff, KickResultKind.Downed).Title == "KICK DOWNED",
            "A downed kickoff keeps its kickoff wording.");
    }

    private static void CheckPlayResultCuesScorebugStatsAndZeroStale(Node3D host, ExhibitionSnapshot baseSnapshot)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        TeamDefinition home = catalog.Teams[1];
        TeamDefinition away = catalog.Teams[0];

        // 1. Direct projection verification for all #54 result categories + scoring-drive summary + overtime 2-pip scorebug.
        var hud = new ExhibitionHud();
        host.AddChild(hud);
        try
        {
            // Possession arrow & OT 2-pip timeouts on scorebug
            ExhibitionSnapshot awayBallReg = baseSnapshot with
            {
                Possession = TeamSide.Away,
                Score = new ScoreState(14, 10, [7, 7, 0, 0], [3, 7, 0, 0], 2, 1),
                GameClock = new GameClockState(4, false, 0, 3600, true, true, 7200)
            };
            hud.UpdateScoreboard(awayBallReg, home, away);
            Require(hud.AwayPossessionText == "▶" && hud.HomePossessionText == " ",
                "Scorebug must display ▶ next to Away when Away possesses.");
            Require(hud.AwayTimeoutsText == "■ □ □" && hud.HomeTimeoutsText == "■ ■ □",
                $"Scorebug timeout pips mismatch: Away='{hud.AwayTimeoutsText}', Home='{hud.HomeTimeoutsText}'.");

            ExhibitionSnapshot homeBallOt = awayBallReg with
            {
                Possession = TeamSide.Home,
                Score = new ScoreState(17, 17, [7, 7, 0, 3, 0], [3, 7, 7, 0, 0], 2, 1),
                GameClock = new GameClockState(5, true, 1, 36000, false, false, 36000)
            };
            hud.UpdateScoreboard(homeBallOt, home, away);
            Require(hud.HomePossessionText == "▶" && hud.AwayPossessionText == " ",
                "Scorebug must move ▶ to Home when possession flips.");
            Require(hud.HomeTimeoutsText == "■ ■" && hud.AwayTimeoutsText == "■ □",
                $"Overtime scorebug must show 2 timeout pips, got Home='{hud.HomeTimeoutsText}', Away='{hud.AwayTimeoutsText}'.");

            // Test every required result cue via ExhibitionResultCueProjector!
            var recorder = new ExhibitionStatsRecorder();
            var down1 = new DownDistanceState(1, 10f, 25f, 35f, false, 1, false, false);
            var down2 = new DownDistanceState(2, 13f, 22f, 35f, false, 1, false, false);
            var down3 = new DownDistanceState(3, 20f, 15f, 35f, false, 1, false, false);
            var down4 = new DownDistanceState(4, 20f, 15f, 35f, false, 1, false, false);

            // a) Loss of yards (run -3)
            ExhibitionCommit lossCommit = SyntheticPlayCommit(baseSnapshot, TeamSide.Home, playNum: 1, driveNum: 1,
                down1, down2, new PlayRuling(PlayOutcomeKind.Run, ScoringKind.None, null, 0,
                    DeadBallReason.DownByContact, new FieldPoint(-28, 0, 0), -28, -3f, false, TeamSide.Home,
                    false, false, false, false, 40, false, [], "Run"),
                [new SimulationEvent(new SimulationTick(10), 0, SimulationEventKind.HandoffCompleted, new PlayerId(2)),
                 new SimulationEvent(new SimulationTick(40), 1, SimulationEventKind.CarrierDowned, new PlayerId(2))]);
            recorder.Record(lossCommit);
            ExhibitionResultCue lossCue = ExhibitionResultCueProjector.ProjectPlayCue(lossCommit, recorder.BuildBoxScore(), home, away)!;
            Require(lossCue.Category == ResultCueCategory.LossOfYards && lossCue.Title == "LOSS OF YARDS",
                $"Negative run must produce LOSS OF YARDS cue, got '{lossCue.Title}'.");

            // b) Sack (-7)
            ExhibitionCommit sackCommit = SyntheticPlayCommit(baseSnapshot, TeamSide.Home, playNum: 2, driveNum: 1,
                down2, down3, new PlayRuling(PlayOutcomeKind.Run, ScoringKind.None, null, 0,
                    DeadBallReason.DownByContact, new FieldPoint(-35, 0, 0), -35, -7f, false, TeamSide.Home,
                    false, false, false, false, 40, false, [], "Sack"),
                [new SimulationEvent(new SimulationTick(50), 0, SimulationEventKind.QuarterbackSacked, new PlayerId(1)),
                 new SimulationEvent(new SimulationTick(50), 1, SimulationEventKind.CarrierDowned, new PlayerId(1))]);
            recorder.Record(sackCommit);
            ExhibitionResultCue sackCue = ExhibitionResultCueProjector.ProjectPlayCue(sackCommit, recorder.BuildBoxScore(), home, away)!;
            Require(sackCue.Category == ResultCueCategory.Sack && sackCue.Title == "SACK!",
                $"QB sack must produce SACK! cue, got '{sackCue.Title}'.");

            // c) Incompletion
            ExhibitionCommit incCommit = SyntheticPlayCommit(baseSnapshot, TeamSide.Home, playNum: 3, driveNum: 1,
                down3, down4, new PlayRuling(PlayOutcomeKind.IncompletePass, ScoringKind.None, null, 0,
                    DeadBallReason.IncompletePass, new FieldPoint(-35, 0, 0), -35, 0f, false, TeamSide.Home,
                    false, true, false, true, 40, false, [], "IncompletePass"),
                [new SimulationEvent(new SimulationTick(60), 0, SimulationEventKind.PassReleased, new PlayerId(1))]);
            recorder.Record(incCommit);
            ExhibitionResultCue incCue = ExhibitionResultCueProjector.ProjectPlayCue(incCommit, recorder.BuildBoxScore(), home, away)!;
            Require(incCue.Category == ResultCueCategory.IncompletePass && incCue.Title == "INCOMPLETE PASS",
                $"Incompletion must produce INCOMPLETE PASS cue, got '{incCue.Title}'.");

            // d) Turnover (Interception)
            ExhibitionCommit intCommit = SyntheticPlayCommit(baseSnapshot, TeamSide.Home, playNum: 4, driveNum: 1,
                down4, new DownDistanceState(1, 10f, 65f, 75f, false, -1, false, false),
                new PlayRuling(PlayOutcomeKind.Interception, ScoringKind.None, null, 0,
                    DeadBallReason.DownByContact, new FieldPoint(15, 0, 0), 15, 20f, true, TeamSide.Away,
                    false, true, false, true, 25, false, [], "Interception"),
                [new SimulationEvent(new SimulationTick(70), 0, SimulationEventKind.PassReleased, new PlayerId(1)),
                 new SimulationEvent(new SimulationTick(90), 1, SimulationEventKind.Interception, new PlayerId(15))],
                afterPossession: TeamSide.Away);
            recorder.Record(intCommit);
            ExhibitionResultCue intCue = ExhibitionResultCueProjector.ProjectPlayCue(intCommit, recorder.BuildBoxScore(), home, away)!;
            Require(intCue.Category == ResultCueCategory.Interception && intCue.Title == "INTERCEPTION!" &&
                    intCue.Detail.Contains(away.Abbreviation, StringComparison.Ordinal),
                $"Interception must produce INTERCEPTION! cue with new possessor, got '{intCue.Title}'.");

            // e) Scoring drive summary on Touchdown (drive #2: 2 plays, 65 yds, 1:00)
            ExhibitionCommit tdSetup = SyntheticPlayCommit(baseSnapshot, TeamSide.Away, playNum: 5, driveNum: 2,
                new DownDistanceState(1, 10f, 35f, 45f, false, -1, false, false),
                new DownDistanceState(1, 10f, 65f, 75f, false, -1, false, false),
                new PlayRuling(PlayOutcomeKind.CompletedPass, ScoringKind.None, null, 0,
                    DeadBallReason.DownByContact, new FieldPoint(-15, 0, 0), -15, 30f, false, TeamSide.Away,
                    true, false, false, false, 40, false, [], "CompletedPass", Completion: true),
                [new SimulationEvent(new SimulationTick(100), 0, SimulationEventKind.PassReleased, new PlayerId(1)),
                 new SimulationEvent(new SimulationTick(120), 1, SimulationEventKind.CatchCompleted, new PlayerId(3))],
                ticksBefore: 6000, ticksAfter: 4200, afterPossession: TeamSide.Away);
            recorder.Record(tdSetup);

            ExhibitionCommit tdCommit = SyntheticPlayCommit(baseSnapshot, TeamSide.Away, playNum: 6, driveNum: 2,
                new DownDistanceState(1, 10f, 65f, 75f, false, -1, false, false),
                new DownDistanceState(1, 2f, 98f, 100f, true, -1, true, false),
                new PlayRuling(PlayOutcomeKind.Touchdown, ScoringKind.Touchdown, TeamSide.Away, 6,
                    DeadBallReason.GoalLine, new FieldPoint(-45.72f, 0, 0), -45.72f, 35f, false, TeamSide.Away,
                    false, true, false, false, 25, false, [], "Touchdown", Completion: true),
                [new SimulationEvent(new SimulationTick(130), 0, SimulationEventKind.PassReleased, new PlayerId(1)),
                 new SimulationEvent(new SimulationTick(150), 1, SimulationEventKind.CatchCompleted, new PlayerId(3)),
                 new SimulationEvent(new SimulationTick(160), 2, SimulationEventKind.Touchdown, new PlayerId(3))],
                ticksBefore: 4200, ticksAfter: 2400, afterPossession: TeamSide.Away);
            recorder.Record(tdCommit);
            ExhibitionBoxScore boxAfterTd = recorder.BuildBoxScore();
            ExhibitionResultCue tdCue = ExhibitionResultCueProjector.ProjectPlayCue(tdCommit, boxAfterTd, home, away)!;
            Require(tdCue.Category == ResultCueCategory.Touchdown &&
                    tdCue.Detail.Contains("2 plays, 65 yds, 1:00", StringComparison.Ordinal),
                $"Scoring TD banner must include exact scoring-drive summary ('2 plays, 65 yds, 1:00'), got '{tdCue.Detail}'.");

            // f) Field Goal Good with scoring-drive summary (drive #3: 1 play, 12 yds, 0:20)
            ExhibitionCommit fgCommit = SyntheticPlayCommit(baseSnapshot, TeamSide.Home, playNum: 7, driveNum: 3,
                new DownDistanceState(4, 5f, 75f, 80f, false, 1, false, false),
                new DownDistanceState(1, 10f, 35f, 45f, false, 1, false, true),
                new PlayRuling(PlayOutcomeKind.Kick, ScoringKind.FieldGoal, TeamSide.Home, 3,
                    DeadBallReason.KickEnded, new FieldPoint(45.72f, 0, 0), 45.72f, 0f, true, TeamSide.Away,
                    false, true, false, true, 25, false, [], "Good"),
                [],
                kick: new KickOutcomeSnapshot(KickKind.FieldGoal, 30f, 0.7f, 20f, 2.8f,
                    new FieldPoint(55f, 0, 0), 0.2f, 5.5f, KickResultKind.Good, 0f, 45.72f),
                ticksBefore: 2400, ticksAfter: 1200);
            recorder.Record(fgCommit);
            ExhibitionBoxScore boxAfterFg = recorder.BuildBoxScore();
            ExhibitionResultCue fgCue = ExhibitionResultCueProjector.ProjectPlayCue(fgCommit, boxAfterFg, home, away)!;
            Require(fgCue.Category == ResultCueCategory.FieldGoalGood &&
                    fgCue.Title.Contains("42 YD FIELD GOAL GOOD", StringComparison.Ordinal) &&
                    fgCue.Detail.Contains("1 play, 0 yds, 0:20", StringComparison.Ordinal),
                $"Field Goal Good banner must include distance & drive summary, got '{fgCue.Title}' / '{fgCue.Detail}'.");

            // g) Safety
            ExhibitionCommit safetyCommit = SyntheticPlayCommit(baseSnapshot, TeamSide.Away, playNum: 8, driveNum: 4,
                new DownDistanceState(2, 12f, 3f, 15f, false, -1, false, false),
                new DownDistanceState(1, 10f, 20f, 30f, false, -1, false, true),
                new PlayRuling(PlayOutcomeKind.Safety, ScoringKind.Safety, TeamSide.Home, 2,
                    DeadBallReason.Safety, new FieldPoint(45.72f, 0, 0), 45.72f, -3f, true, TeamSide.Home,
                    false, true, false, true, 25, false, [], "Safety"),
                [new SimulationEvent(new SimulationTick(220), 0, SimulationEventKind.QuarterbackSacked, new PlayerId(1)),
                 new SimulationEvent(new SimulationTick(220), 1, SimulationEventKind.CarrierDowned, new PlayerId(1))],
                afterPossession: TeamSide.Home);
            recorder.Record(safetyCommit);
            ExhibitionResultCue safetyCue = ExhibitionResultCueProjector.ProjectPlayCue(safetyCommit, recorder.BuildBoxScore(), home, away)!;
            Require(safetyCue.Category == ResultCueCategory.Safety && safetyCue.Title == "SAFETY!",
                $"Safety play must produce SAFETY! cue, got '{safetyCue.Title}'.");

            // h) Two-Minute Warning & Timeout non-play cues
            var twoMinCommit = new ExhibitionCommit(
                baseSnapshot,
                baseSnapshot with { GameClock = baseSnapshot.GameClock with { TwoMinuteWarningTriggered = true, Running = false } },
                [new ExhibitionEvent(new SimulationTick(200), 0, ExhibitionEventKind.TwoMinuteWarning)],
                null);
            ExhibitionResultCue twoMinCue = ExhibitionResultCueProjector.ProjectEventCue(twoMinCommit, home, away)!;
            Require(twoMinCue.Category == ResultCueCategory.TwoMinuteWarning && twoMinCue.Title == "TWO-MINUTE WARNING",
                "Two-minute warning event must produce TWO-MINUTE WARNING cue.");

            var timeoutCommit = new ExhibitionCommit(
                baseSnapshot,
                baseSnapshot with { Score = baseSnapshot.Score with { HomeTimeouts = 2 } },
                [new ExhibitionEvent(new SimulationTick(210), 0, ExhibitionEventKind.TimeoutCalled, TeamSide.Home)],
                null);
            ExhibitionResultCue timeoutCue = ExhibitionResultCueProjector.ProjectEventCue(timeoutCommit, home, away)!;
            Require(timeoutCue.Category == ResultCueCategory.Timeout && timeoutCue.Title == "TIMEOUT",
                "Timeout event must produce TIMEOUT cue.");

            // i) MatchStats strip parity with ExhibitionBoxScore
            hud.UpdateMatchStats(tdCommit.After, boxAfterTd, recorder.GetActiveDrive(), home, away);
            Require(hud.IsMatchStatsVisible &&
                    hud.MatchStatsText.Contains($"{away.Abbreviation} 65y", StringComparison.Ordinal) &&
                    hud.MatchStatsText.Contains($"{home.Abbreviation} -10y", StringComparison.Ordinal),
                $"HUD MatchStatsText must agree with BoxScore totals, got '{hud.MatchStatsText}'.");
        }
        finally
        {
            host.RemoveChild(hud);
            hud.QueueFree();
        }

        // 2. End-to-end live AI exhibition run + Rematch: verify 1 cue per play, 2MW, Stats parity, and zero stale banners!
        ExhibitionConfig gameConfig = baseSnapshot.Config with
        {
            HomeTeamId = home.Id,
            AwayTeamId = away.Id,
            HomeControl = ControlMode.Ai,
            AwayControl = ControlMode.Ai,
            Seed = 707,
            QuarterLengthSeconds = 180,
            OvertimeEnabled = false
        };
        var controller = new ExhibitionController(gameConfig, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            bool sawTwoMinuteWarning = false;
            bool sawNonScoringPlayCue = false;
            bool sawStatsOnHud = false;

            for (int tick = 0; tick < 80_000 && controller.Match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
            {
                if (controller.Match.Snapshot.Phase == ExhibitionPhase.Halftime)
                {
                    controller.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.AdvancePhase);
                }

                ExhibitionCommit commit = controller.AdvanceOneAuthoritativeTick();
                if (commit.After.Phase == ExhibitionPhase.LivePlay && !commit.After.DownDistance.IsKickoff)
                {
                    Require(!controller.Hud.BannerVisible,
                        $"Stale result banner '{controller.Hud.BannerTitleText}' must remain hidden during LivePlay (before={commit.Before.Phase}, after={commit.After.Phase}).");
                }

                if (commit.Events.Any(static e => e.Kind == ExhibitionEventKind.TwoMinuteWarning))
                {
                    sawTwoMinuteWarning = controller.Hud.BannerVisible &&
                        controller.Hud.BannerTitleText == "TWO-MINUTE WARNING";
                }

                if (controller.Hud.IsMatchStatsVisible && controller.Stats.BuildBoxScore().Home.Plays > 0)
                {
                    sawStatsOnHud = true;
                }

                if (commit.Play is not null &&
                    commit.Play.Ruling.ScoringKind == ScoringKind.None &&
                    controller.Hud.BannerVisible)
                {
                    sawNonScoringPlayCue = true;
                }
            }

            Require(controller.Match.Snapshot.Phase == ExhibitionPhase.Final, "AI game must reach Final.");
            Require(sawTwoMinuteWarning, "180s regulation game must surface TWO-MINUTE WARNING cue.");
            Require(sawNonScoringPlayCue, "Non-scoring scrimmage plays must surface committed result cues.");
            Require(sawStatsOnHud, "HUD MatchStatsPill must display live team/drive totals during gameplay.");

            // Strictly 1 result cue per completed play in the match!
            IReadOnlyList<ExhibitionResultCue> cues = controller.ResultCueHistoryForCheck;
            int expectedPlays = controller.Match.Events.Count(static e => e.Kind == ExhibitionEventKind.PlayRuled);
            Require(cues.Count == expectedPlays,
                $"Expected exactly 1 result cue per ruled play ({expectedPlays}), recorded {cues.Count}.");
            var uniquePlays = cues.Select(static c => (c.MatchId, c.PlayNumber)).ToHashSet();
            Require(uniquePlays.Count == cues.Count,
                "Duplicate result cues were emitted for the same (MatchId, PlayNumber).");

            // Rematch must clear all transient banners, cue history, and match stats with zero stale notifications!
            int oldMatchId = controller.Match.Snapshot.MatchId.Value;
            controller.Hud.ShowBanner("STALE TEST", "Should clear on rematch", Colors.Red, 5.0);
            Require(controller.Hud.BannerVisible, "Test banner must be visible before rematch.");
            controller.PerformRematchForCheck();
            Require(!controller.Hud.BannerVisible &&
                    controller.Hud.LastDisplayedCue is null &&
                    controller.ResultCueHistoryForCheck.Count == 0 &&
                    controller.Match.Snapshot.MatchId.Value == oldMatchId + 1 &&
                    controller.Match.Snapshot.Score.HomeScore == 0 &&
                    controller.Match.Snapshot.Score.AwayScore == 0,
                "Rematch must clear all transient banners and stats with zero stale notifications.");
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    private static ExhibitionCommit SyntheticPlayCommit(
        ExhibitionSnapshot baseSnapshot,
        TeamSide offense,
        int playNum,
        int driveNum,
        DownDistanceState downBefore,
        DownDistanceState downAfter,
        PlayRuling ruling,
        ImmutableArray<SimulationEvent> simEvents,
        int ticksBefore = 18000,
        int ticksAfter = 17700,
        TeamSide? afterPossession = null,
        KickOutcomeSnapshot? kick = null)
    {
        ExhibitionSnapshot before = baseSnapshot with
        {
            PlayNumber = playNum - 1,
            DriveNumber = driveNum,
            Possession = offense,
            DownDistance = downBefore,
            GameClock = new GameClockState(2, false, 0, ticksBefore, true, false, 18000)
        };
        ExhibitionSnapshot after = before with
        {
            PlayNumber = playNum,
            Possession = afterPossession ?? offense,
            DownDistance = downAfter,
            LastRuling = ruling,
            LastKick = kick,
            GameClock = new GameClockState(2, false, 0, ticksAfter, !ruling.ClockStops, false, 18000)
        };
        var playCommit = new ExhibitionPlayCommit(offense, downBefore, ruling, [], simEvents, kick);
        return new ExhibitionCommit(before, after,
            [new ExhibitionEvent(new SimulationTick(playNum * 100), 0, ExhibitionEventKind.PlayRuled, offense, Ruling: ruling)],
            playCommit);
    }

    private static void StepThroughKickoff(ExhibitionController controller)
    {
        for (int tick = 0; tick < 30 * ExhibitionMatch.TickRateHz; tick++)
        {
            ExhibitionSnapshot snap = controller.Match.Snapshot;
            if (snap.DownDistance.IsKickoff && snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap)
            {
                TeamSide kicking = snap.KickingTeam ?? TeamSide.Home;
                controller.TrySubmitGameCommand(kicking, ExhibitionCommandKind.KickIntent,
                    kick: ExhibitionKickMeter.BuildIntent(KickKind.Kickoff, 0.92f, 0f, 0f));
            }
            else if (!snap.DownDistance.IsKickoff && snap.Phase == ExhibitionPhase.PlaySelection)
            {
                return;
            }

            controller.AdvanceOneAuthoritativeTick();
        }

        throw new InvalidOperationException("Timed out stepping through kickoff.");
    }

    private static void StepUntil(ExhibitionController controller, Func<ExhibitionSnapshot, bool> predicate, int maxTicks)
    {
        for (int i = 0; i < maxTicks; i++)
        {
            if (predicate(controller.Match.Snapshot))
            {
                return;
            }

            controller.AdvanceOneAuthoritativeTick();
        }

        throw new InvalidOperationException($"Timed out waiting in ConditionAndStatsChecks (phase={controller.Match.Snapshot.Phase}).");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

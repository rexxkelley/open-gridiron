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
/// Headless Godot verification routine invoked by <c>--exhibition-check</c>.
/// Verifies Main Menu + Team Catalog + 3D Goalposts + Exhibition launch + Coin Toss + Kickoff +
/// Play Selection + Pre-Snap + Live Play Snap + Kicking Meter + Scoreboard HUD + Box Score Export + Rematch.
/// </summary>
internal static class ExhibitionChecks
{
    public static void Run(Node3D host)
    {
        ArgumentNullException.ThrowIfNull(host);

        // 1. Verify Team Catalog & ExhibitionMenuUi + SVG logo loading.
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        Require(catalog.Count >= 4, $"Expected at least 4 default teams, found {catalog.Count}.");

        var menu = new ExhibitionMenuUi(catalog.Teams, GameplayFeelConfig.Default);
        host.AddChild(menu);
        foreach (TeamDefinition team in catalog.Teams)
        {
            Texture2D logo = menu.GetTeamLogo(team);
            Require(logo is not null && logo.GetWidth() > 0 && logo.GetHeight() > 0,
                $"Logo failed to load for team '{team.Id}'.");
        }

        ExhibitionConfig selectedConfig = menu.BuildSelectedConfig(seed: 42);
        selectedConfig.Validate();
        Require(selectedConfig.HomeDifficulty == AiDifficulty.Pro && selectedConfig.AwayDifficulty == AiDifficulty.Pro,
            "The setup screen must default to the Pro reference difficulty.");
        menu.CycleDifficulty();
        menu.CycleDifficulty();
        ExhibitionConfig legendConfig = menu.BuildSelectedConfig(seed: 42);
        legendConfig.Validate();
        Require(legendConfig.HomeDifficulty == AiDifficulty.Legend && legendConfig.AwayDifficulty == AiDifficulty.Legend,
            $"Cycling the difficulty twice from Pro must select Legend, found {legendConfig.HomeDifficulty}.");
        menu.CycleDifficulty();
        Require(menu.SelectedDifficulty == AiDifficulty.Rookie, "The difficulty selector must wrap from Legend to Rookie.");
        host.RemoveChild(menu);
        menu.QueueFree();

        // 2. Verify 3D Goalposts at both end lines on PracticeField.
        Node3D field = PracticeField.Create(FieldDimensions.Reference,
            SimulationConfiguration.DefaultPracticeRunoffMeters, practicePresentation: true);
        host.AddChild(field);
        Node3D? negPost = field.GetNodeOrNull<Node3D>("GoalpostNegative");
        Node3D? posPost = field.GetNodeOrNull<Node3D>("GoalpostPositive");
        Require(negPost is not null && posPost is not null, "Both GoalpostNegative and GoalpostPositive must exist.");
        Require(MathF.Abs(negPost!.Position.X + (float)FieldDimensions.Reference.EndLineXMeters) < 0.01f,
            "GoalpostNegative must sit at -EndLineXMeters.");
        Require(MathF.Abs(posPost!.Position.X - (float)FieldDimensions.Reference.EndLineXMeters) < 0.01f,
            "GoalpostPositive must sit at +EndLineXMeters.");
        Require(posPost.GetNodeOrNull<MeshInstance3D>("Crossbar") is not null &&
                posPost.GetNodeOrNull<MeshInstance3D>("UprightLeft") is not null &&
                posPost.GetNodeOrNull<MeshInstance3D>("UprightRight") is not null &&
                posPost.GetNodeOrNull<MeshInstance3D>("GooseneckBase") is not null,
            "Goalpost must contain Crossbar, UprightLeft, UprightRight, and GooseneckBase.");
        host.RemoveChild(field);
        field.QueueFree();

        // 3. Launch Human-vs-AI ExhibitionController (Away = Human so we exercise Coin Toss + Kickoff + Play Calling + Live Snap + Kick Meter).
        var humanConfig = new ExhibitionConfig(
            HomeTeamId: catalog.Teams[1].Id,
            AwayTeamId: catalog.Teams[0].Id,
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Human,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 42,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: true);

        var controller = new ExhibitionController(humanConfig, GameplayFeelConfig.Default);
        host.AddChild(controller);

        try
        {
            // Advance Setup -> CoinToss
            StepUntil(controller, static s => s.Phase == ExhibitionPhase.CoinToss, 20, "CoinToss");
            Require(controller.Hud.IsCoinTossVisible, "Coin Toss UI must be visible when Away is Human.");

            // Submit Coin Toss (Heads, Receive)
            Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive), "ChooseCoinToss must be admitted.");

            // Advance through Kickoff (handle either Human or AI kicking team cleanly)
            bool sawPlaySelection = false;
            bool resolvedKickoff = false;
            for (int tick = 0; tick < 30 * ExhibitionMatch.TickRateHz; tick++)
            {
                ExhibitionSnapshot snap = controller.Match.Snapshot;
                if (snap.DownDistance.IsKickoff && snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap)
                {
                    TeamSide kicking = snap.KickingTeam ?? TeamSide.Home;
                    if (kicking == TeamSide.Away)
                    {
                        KickIntent kick = ExhibitionKickMeter.BuildIntent(KickKind.Kickoff, 0.94f, 0f, 0f);
                        Require(kick.IsValid(), "KickMeter Kickoff intent must be valid.");
                        controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.KickIntent, kick: kick);
                        resolvedKickoff = true;
                    }
                }
                else if (!snap.DownDistance.IsKickoff && snap.Phase == ExhibitionPhase.PlaySelection)
                {
                    sawPlaySelection = true;
                    resolvedKickoff = true;
                    break;
                }

                controller.AdvanceOneAuthoritativeTick();
            }

            Require(resolvedKickoff && sawPlaySelection, "Exhibition must resolve opening kickoff and enter PlaySelection.");

            // Select Play (Offense or Defense depending on who won the toss)
            ExhibitionSnapshot selSnap = controller.Match.Snapshot;
            if (selSnap.Possession == TeamSide.Away)
            {
                Require(controller.PlayCaller.IsPlayCallerVisible, "Offense PlayCaller must be visible for Human offense.");
                Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.SelectOffensePlay,
                    playId: "shotgun-slants"), "SelectOffensePlay must be admitted.");
            }
            else
            {
                Require(controller.PlayCaller.IsPlayCallerVisible, "Defense PlayCaller must be visible for Human defense.");
                Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.SelectDefensePlay,
                    playId: "cover2"), "SelectDefensePlay must be admitted.");
            }

            StepUntil(controller, static s => s.Phase == ExhibitionPhase.PreSnap, 40, "PreSnap");
            Require(controller.Match.Snapshot.ActivePlaySnapshot is not null, "ActivePlaySnapshot must exist in PreSnap.");
            VerifyPresentationMath(host, controller.Match.Snapshot);
            KickAimChecks.Run(host, controller);

            // Snap & run LivePlay to completion
            if (controller.Match.Snapshot.Possession == TeamSide.Away)
            {
                // The #23 step reserves Enter/A only while a defensive target is pending. With none, the same
                // key must still snap the human offense exactly as before.
                controller.HandleUnhandledInputForCheck(new InputEventKey
                {
                    PhysicalKeycode = Key.Enter,
                    Pressed = true
                });
                Require(controller.Match.Snapshot.Phase == ExhibitionPhase.PreSnap,
                    "The snap key is queued for the next authoritative tick.");
                controller.AdvanceOneAuthoritativeTick();
                Require(controller.Match.Snapshot.Phase == ExhibitionPhase.LivePlay,
                    "Enter with no pending defensive step must still snap the human offense.");
            }

            StepUntil(controller, static s => s.Phase == ExhibitionPhase.LivePlay, 180, "LivePlay");
            if (controller.Match.Snapshot.Possession == TeamSide.Away)
            {
                Require(controller.IsHumanOffenseForCheck && controller.IsShotgunPlayForCheck,
                    "The human shotgun offense must own the live play.");
                Require(controller.ReceiverTargetCountForCheck > 0,
                    "Shotgun offenses must publish selectable receiver icons.");
                Require(controller.CanHumanThrowForCheck,
                    "The human quarterback must be able to throw while he holds the shotgun snap.");
                controller.HandleLivePlayInputForCheck(new InputEventKey
                {
                    PhysicalKeycode = Key.Key1,
                    Pressed = true
                });
                controller.HandleLivePlayInputForCheck(new InputEventKey
                {
                    PhysicalKeycode = Key.Key1,
                    Pressed = false
                });
                bool released = false;
                for (int tick = 0; tick < 90 && !released; tick++)
                {
                    controller.AdvanceOneAuthoritativeTick();
                    MatchSnapshot? live = controller.Match.Snapshot.ActivePlaySnapshot;
                    released = live?.Passing is { } passing &&
                        (passing.Ball.Phase == BallPhase.InFlight || passing.Diagnostics.Outcome != PassOutcome.None);
                    if (controller.Match.Snapshot.Phase != ExhibitionPhase.LivePlay)
                    {
                        break;
                    }
                }

                Require(released, "A human pass key on a shotgun play must release a pass.");
            }

            StepUntil(controller, static s => s.Phase != ExhibitionPhase.LivePlay, 600, "PostLivePlay");
            Require(controller.Match.Snapshot.PlayNumber >= 2, "At least kickoff + 1 scrimmage play must be completed.");

            // Verify KickMeter FieldGoal intent builder
            KickIntent fgIntent = ExhibitionKickMeter.BuildIntent(KickKind.FieldGoal, 0.92f, 0.02f, -0.01f);
            Require(fgIntent.IsValid() && fgIntent.Kind == KickKind.FieldGoal, "KickMeter FieldGoal intent must be valid.");

            // Verify Scoreboard HUD text & Box Score Export
            Require(!string.IsNullOrWhiteSpace(controller.Hud.ScoreboardSummary), "Scoreboard summary must be populated.");
            ExhibitionBoxScore boxScore = controller.Stats.BuildBoxScore();
            string json = GameReportExporter.ExportJson(boxScore, controller.Match.Snapshot,
                controller.HomeTeam, controller.AwayTeam);
            string summary = GameReportExporter.FormatSummaryText(boxScore, controller.Match.Snapshot,
                controller.HomeTeam, controller.AwayTeam);
            Require(json.Contains("\"schemaVersion\": 1", StringComparison.Ordinal), "ExportJson must contain schemaVersion 1.");
            Require(summary.Contains("OpenGridiron Exhibition Box Score", StringComparison.Ordinal),
                "FormatSummaryText must contain header.");

            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_EXHIBITION_HUMAN_FLOW_OK plays={controller.Match.Snapshot.PlayNumber} " +
                $"hud=\"{controller.Hud.ScoreboardSummary}\""));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }

        // 4. Verify complete AI-vs-AI match reaching Final + Postgame UI + Rematch cleanly!
        var aiConfig = new ExhibitionConfig(
            HomeTeamId: catalog.Teams[1].Id,
            AwayTeamId: catalog.Teams[0].Id,
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            // This matchup seed produces a paired finish and a live break under Coverage v2.
            Seed: 14,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: false);

        var aiController = new ExhibitionController(aiConfig, GameplayFeelConfig.Default);
        host.AddChild(aiController);
        try
        {
            const int maxTicks = 50000;
            int ticks = 0;
            bool sawTackleFinish = false;
            bool sawLiveBreak = false;
            int brokenTackles = 0;
            while (aiController.Match.Snapshot.Phase != ExhibitionPhase.Final && ticks < maxTicks)
            {
                if (aiController.Match.Snapshot.Phase == ExhibitionPhase.Halftime)
                {
                    aiController.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.AdvancePhase);
                }

                ExhibitionCommit commit = aiController.AdvanceOneAuthoritativeTick();
                brokenTackles += commit.Play?.SimulationEvents.Count(
                    static fact => fact.Kind == SimulationEventKind.TackleBroken) ?? 0;
                SimulationEvent? liveBreak = aiController.LastStepEventsForCheck
                    .FirstOrDefault(static fact => fact.Kind == SimulationEventKind.TackleBroken);
                MatchSnapshot? play = commit.After.ActivePlaySnapshot;
                if (!sawLiveBreak && liveBreak is not null && commit.After.Phase == ExhibitionPhase.LivePlay &&
                    play is
                    {
                        Passing.Ball.Owner: { } runner, Contact.Diagnostics:
                        {
                            LastTackler: { } beaten,
                            LastTackleOutcome: TackleOutcome.BrokenByCarrier
                        }
                    } &&
                    play.Contact.Players.Any(player => player.Player == beaten && player.Status == ContactStatus.Stumbled))
                {
                    Require(runner == liveBreak.PlayerId,
                        $"The live break at tick {commit.After.GameTick.Value} must leave the carrier " +
                        $"P{liveBreak.PlayerId.Value} owning the ball.");
                    var world = aiController.GetNode<Node3D>("ExhibitionPlayWorld");
                    Dictionary<PlayerId, ContactActor> actors = ContactActor.FindInScene(world);
                    ContactActor brokenRunner = actors[runner];
                    ContactActor beatenTackler = actors[beaten];
                    Require(brokenRunner.Hands is not null && beatenTackler.Hands is not null, MissingRigMessage);
                    // A hit that is broken on the tick it lands is seen landing first; the reactions wait for the bump.
                    bool landing = aiController.LastStepEventsForCheck.Any(fact =>
                        fact.Kind == SimulationEventKind.TackleAttempted && fact.PlayerId == beaten);
                    string[] escape = [], beatenBy = [];
                    bool moved = false;
                    for (int frame = 0; frame <= (landing ? 24 : 0) && !moved; frame++)
                    {
                        if (frame > 0)
                        {
                            aiController.PresentActivePlay(1.0 / 60.0);
                        }

                        escape = [brokenRunner.PlayingClip ?? "none", brokenRunner.LayerClip ?? "none"];
                        beatenBy = [beatenTackler.PlayingClip ?? "none", beatenTackler.LayerClip ?? "none"];
                        moved = escape.Any(static clip => ContactAnimationPlan.IsEscape(clip) || ContactAnimationPlan.IsCarrierMove(clip)) &&
                            beatenBy.Any(ContactAnimationPlan.IsBeatenTackler);
                    }

                    Require(moved, $"A live break at tick {commit.After.GameTick.Value} must move both players " +
                        $"{(landing ? "as soon as the hit has landed" : "on the contact tick")}; got P{runner.Value} {string.Join('+', escape)} and P{beaten.Value} {string.Join('+', beatenBy)}.");
                    sawLiveBreak = true;
                }

                if (!sawTackleFinish && commit.Before.Phase == ExhibitionPhase.LivePlay &&
                    commit.After.Phase == ExhibitionPhase.DeadBall &&
                    play?.Passing is not null &&
                    play?.Contact is
                    {
                        Diagnostics:
                        {
                            LastTackler: { } tackler,
                            LastTackleOutcome: TackleOutcome.Completed or TackleOutcome.Assisted
                        }
                    } contact &&
                    contact.Players.FirstOrDefault(static player => player.Status == ContactStatus.Downed) is
                    { Player.Value: > 0 } downed)
                {
                    var world = aiController.GetNode<Node3D>("ExhibitionPlayWorld");
                    Dictionary<PlayerId, ContactActor> actors = ContactActor.FindInScene(world);
                    ContactActor defender = actors[tackler];
                    ContactActor carrier = actors[downed.Player];
                    Require(carrier.InPhysicsTackle && defender.InPhysicsTackle,
                        "The tackle participants must enter the active physics tackle simulation on the whistle tick.");
                    aiController.PresentActivePlay(0);
                    Vector3 defenderRoot = defender.Root.Position;
                    Vector3 carrierRoot = carrier.Root.Position;
                    float initialDefenderHips = HipHeight(defender);
                    float initialCarrierHips = HipHeight(carrier);
                    // A man twisted down takes longer over it than one who is driven back.
                    for (int frame = 0; frame < 90; frame++)
                    {
                        aiController.PresentActivePlay(1.0 / 60.0);
                    }

                    Require(defender.ContactVisualTransform != Transform3D.Identity &&
                        carrier.ContactVisualTransform != Transform3D.Identity &&
                        defender.Root.Position == defenderRoot && carrier.Root.Position == carrierRoot,
                        "The physics-driven tackle keeps both authoritative roots stationary while carrying momentum.");
                    Require(HipHeight(defender) < initialDefenderHips - 0.30f &&
                        HipHeight(carrier) < initialCarrierHips - 0.30f,
                        $"Both articulated rigs drop cleanly from contact onto the turf (P{tackler.Value} {initialDefenderHips:F2}>{HipHeight(defender):F2} " +
                        $"{defender.PlayingClip}, P{downed.Player.Value} {initialCarrierHips:F2}>{HipHeight(carrier):F2} {carrier.PlayingClip}, tick {ticks}).");
                    sawTackleFinish = true;
                }

                ticks++;
            }

            ExhibitionSnapshot finalSnap = aiController.Match.Snapshot;
            Require(finalSnap.Phase == ExhibitionPhase.Final,
                $"AI-vs-AI match did not reach Final within {maxTicks} ticks (stopped at {finalSnap.Phase} Q{finalSnap.GameClock.Quarter}).");
            Require(aiController.Hud.IsPostgameVisible, "Postgame Box Score modal must be visible at Final.");
            PostgameSummaryView postgame = aiController.Hud.PostgameForCheck;
            int periods = Math.Max(4, Math.Max(finalSnap.Score.HomeQuarterScores.Length, finalSnap.Score.AwayQuarterScores.Length));
            Require(postgame.ResultTextForCheck.StartsWith("FINAL", StringComparison.Ordinal) &&
                postgame.StatRowCountForCheck == 10 && postgame.LineScoreColumnsForCheck == periods + 2,
                $"The postgame summary must show the result, line score and ten team stats " +
                $"({postgame.ResultTextForCheck}, rows={postgame.StatRowCountForCheck}, cols={postgame.LineScoreColumnsForCheck}).");
            string leaders = postgame.LeadersTextForCheck;
            Require(leaders.Contains("YDS", StringComparison.Ordinal) &&
                (finalSnap.Score.HomeScore + finalSnap.Score.AwayScore == 0 || !leaders.Contains("No scoring", StringComparison.Ordinal)),
                $"The postgame summary must list game leaders and the scoring summary ({leaders}).");
            Require(sawTackleFinish && sawLiveBreak,
                $"The seeded exhibition must show a paired tackle finish and a live break " +
                $"(paired_finish={sawTackleFinish}, live_break={sawLiveBreak}, broken={brokenTackles}).");
            GD.Print($"OPENGRIDIRON_EXHIBITION_TACKLE_PRESENTATION_OK paired_finish={sawTackleFinish} live_break={sawLiveBreak} broken={brokenTackles}");

            MatchId previousMatchId = finalSnap.MatchId;
            Require(aiController.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.Rematch),
                "Rematch command must be admitted at Final.");
            aiController.AdvanceOneAuthoritativeTick();
            ExhibitionSnapshot rematchSnap = aiController.Match.Snapshot;
            Require(rematchSnap.MatchId.Value == previousMatchId.Value + 1, "Rematch must increment MatchId.");
            Require(rematchSnap.Score.HomeScore == 0 && rematchSnap.Score.AwayScore == 0,
                "Rematch must reset scores to 0-0.");

            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_EXHIBITION_FINAL_OK ticks={ticks} final={finalSnap.Score.AwayScore}-{finalSnap.Score.HomeScore} rematchMatchId={rematchSnap.MatchId.Value}"));
        }
        finally
        {
            host.RemoveChild(aiController);
            aiController.QueueFree();
        }

        CheckCelebrationAndTurnoverTriggers(host, catalog);
        AfterPlayChecks.Run(host);
        PreSnapTransitionChecks.Run(host);
        HomeFieldPressureChecks.Run(host);
        StadiumChecks.Run(host);
        PlayAudioChecks.Run(host);

        GD.Print("OPENGRIDIRON_EXHIBITION_OK");
    }

    /// <summary>
    /// Verifies GF-16 celebration & turnover trigger hooks on <see cref="ExhibitionController"/> (scrimmage
    /// touchdown, interception, and fumble recovery commits) and GF-17 officials sync attachment.
    /// </summary>
    private static void CheckCelebrationAndTurnoverTriggers(Node3D host, TeamCatalog catalog)
    {
        var config = new ExhibitionConfig(
            HomeTeamId: catalog.Teams[1].Id,
            AwayTeamId: catalog.Teams[0].Id,
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 78,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            StepUntil(controller, static s => s.Phase == ExhibitionPhase.PreSnap && !s.DownDistance.IsKickoff &&
                s.ActivePlaySnapshot is not null, 1200, "CelebrationTriggerPreSnap");
            controller.PresentActivePlay(1.0 / 60.0);
            Require(controller.OfficialsForCheck.CrewCount == 5 && controller.OfficialsForCheck.Visible,
                "GF-17 officials crew must be attached and visible during active scrimmage pre-snap.");

            ExhibitionSnapshot snap = controller.Match.Snapshot;
            IReadOnlyDictionary<PlayerId, ContactActor> actors = controller.ActivePlayActorsForCheck;
            Require(actors.Count == 22, $"Expected 22 active play actors, found {actors.Count}.");
            int offenseSlots = controller.ActivePlayOptionsForCheck?.Offense.Slots.Count ?? 11;
            TeamSide offense = snap.Possession;
            TeamSide defense = offense == TeamSide.Home ? TeamSide.Away : TeamSide.Home;

            static ExhibitionCommit BuildCommit(
                ExhibitionSnapshot s,
                TeamSide off,
                PlayRuling ruling,
                params SimulationEvent[] events)
            {
                var playCommit = new ExhibitionPlayCommit(
                    off,
                    s.DownDistance,
                    ruling,
                    ImmutableArray<MatchSnapshot>.Empty,
                    [.. events],
                    Kick: null);
                return new ExhibitionCommit(s, s, ImmutableArray<ExhibitionEvent>.Empty, playCommit);
            }

            // 1. Scrimmage touchdown commit: scorer gets CelebrateScore, teammates CelebrateTeam, defense Dejected.
            var scorer = new PlayerId(2);
            var tdRuling = new PlayRuling(
                PlayOutcomeKind.Touchdown,
                ScoringKind.Touchdown,
                offense,
                6,
                DeadBallReason.GoalLine,
                new FieldPoint(48f, 0f, 0f),
                48f,
                25f,
                PossessionChanged: false,
                NextPossessionTeam: offense,
                FirstDownEarned: false,
                ClockStops: true,
                ClockRestartsOnReady: false,
                ClockRestartsOnSnap: true,
                PlayClockResetSeconds: 40,
                UntimedDown: false,
                Penalties: ImmutableArray<PenaltyFlag>.Empty,
                Summary: "Touchdown");
            ExhibitionCommit tdCommit = BuildCommit(snap, offense, tdRuling,
                new SimulationEvent(snap.GameTick, 0, SimulationEventKind.Touchdown, scorer));
            int tdReacting = controller.PresentCommitReactionsForCheck(tdCommit);
            Require(tdReacting == 22, $"Touchdown commit must queue reactions for all 22 actors (got {tdReacting}).");
            Require(actors[scorer].PendingReaction == ContactAnimationPlan.CelebrateScore,
                $"Touchdown scorer P{scorer.Value} must queue CelebrateScore (got {actors[scorer].PendingReaction ?? "none"}).");
            foreach ((PlayerId id, ContactActor actor) in actors)
            {
                if (id == scorer)
                {
                    continue;
                }

                string expected = id.Value <= offenseSlots
                    ? ContactAnimationPlan.CelebrateTeam
                    : ContactAnimationPlan.Dejected;
                Require(actor.PendingReaction == expected,
                    $"Touchdown commit must queue {expected} for P{id.Value} (got {actor.PendingReaction ?? "none"}).");
            }

            // 2. Scrimmage interception commit: interceptor gets CelebrateTurnover, defense CelebrateTeam, offense Dejected.
            foreach (ContactActor actor in actors.Values)
            {
                actor.ReleaseHeldState(cancelReaction: true);
            }

            var interceptor = new PlayerId(offenseSlots + 3);
            var intRuling = new PlayRuling(
                PlayOutcomeKind.Interception,
                ScoringKind.None,
                ScoringTeam: null,
                PointsAwarded: 0,
                DeadBallReason.DownByContact,
                new FieldPoint(10f, 2f, 0f),
                10f,
                0f,
                PossessionChanged: true,
                NextPossessionTeam: defense,
                FirstDownEarned: false,
                ClockStops: true,
                ClockRestartsOnReady: false,
                ClockRestartsOnSnap: true,
                PlayClockResetSeconds: 40,
                UntimedDown: false,
                Penalties: ImmutableArray<PenaltyFlag>.Empty,
                Summary: "Interception");
            ExhibitionCommit intCommit = BuildCommit(snap, offense, intRuling,
                new SimulationEvent(snap.GameTick, 0, SimulationEventKind.Interception, interceptor));
            int intReacting = controller.PresentCommitReactionsForCheck(intCommit);
            Require(intReacting == 22, $"Interception commit must queue reactions for all 22 actors (got {intReacting}).");
            Require(actors[interceptor].PendingReaction == ContactAnimationPlan.CelebrateTurnover,
                $"Interceptor P{interceptor.Value} must queue CelebrateTurnover (got {actors[interceptor].PendingReaction ?? "none"}).");
            foreach ((PlayerId id, ContactActor actor) in actors)
            {
                if (id == interceptor)
                {
                    continue;
                }

                string expected = id.Value > offenseSlots
                    ? ContactAnimationPlan.CelebrateTeam
                    : ContactAnimationPlan.Dejected;
                Require(actor.PendingReaction == expected,
                    $"Interception commit must queue {expected} for P{id.Value} (got {actor.PendingReaction ?? "none"}).");
            }

            // 3. Scrimmage fumble recovery commit: recoverer gets CelebrateTurnover, defense CelebrateTeam, offense Dejected.
            foreach (ContactActor actor in actors.Values)
            {
                actor.ReleaseHeldState(cancelReaction: true);
            }

            var recoverer = new PlayerId(offenseSlots + 5);
            var fumbleRuling = new PlayRuling(
                PlayOutcomeKind.Fumble,
                ScoringKind.None,
                ScoringTeam: null,
                PointsAwarded: 0,
                DeadBallReason.DownByContact,
                new FieldPoint(5f, -3f, 0f),
                5f,
                0f,
                PossessionChanged: true,
                NextPossessionTeam: defense,
                FirstDownEarned: false,
                ClockStops: true,
                ClockRestartsOnReady: false,
                ClockRestartsOnSnap: true,
                PlayClockResetSeconds: 40,
                UntimedDown: false,
                Penalties: ImmutableArray<PenaltyFlag>.Empty,
                Summary: "Fumble recovered by defense");
            ExhibitionCommit fumbleCommit = BuildCommit(snap, offense, fumbleRuling,
                new SimulationEvent(snap.GameTick, 0, SimulationEventKind.BallRecovered, recoverer));
            int fumbleReacting = controller.PresentCommitReactionsForCheck(fumbleCommit);
            Require(fumbleReacting == 22, $"Fumble recovery commit must queue reactions for all 22 actors (got {fumbleReacting}).");
            Require(actors[recoverer].PendingReaction == ContactAnimationPlan.CelebrateTurnover,
                $"Fumble recoverer P{recoverer.Value} must queue CelebrateTurnover (got {actors[recoverer].PendingReaction ?? "none"}).");
            foreach ((PlayerId id, ContactActor actor) in actors)
            {
                if (id == recoverer)
                {
                    continue;
                }

                string expected = id.Value > offenseSlots
                    ? ContactAnimationPlan.CelebrateTeam
                    : ContactAnimationPlan.Dejected;
                Require(actor.PendingReaction == expected,
                    $"Fumble recovery commit must queue {expected} for P{id.Value} (got {actor.PendingReaction ?? "none"}).");
            }

            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_CELEBRATION_TRIGGERS_OK td={tdReacting} int={intReacting} fumble={fumbleReacting} officials={controller.OfficialsForCheck.CrewCount}"));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    private const string MissingRigMessage =
        "The tackle presentation check needs the articulated player rig, but the actor fell back to capsules. " +
        "The GLB assets are imported into the gitignored .godot/ cache: run " +
        "`Godot --headless --path src/OpenGridiron.Client --import` once (e.g. in a fresh worktree) and rerun.";

    private static float HipHeight(ContactActor actor)
    {
        if (actor.Hands is not { } hands)
        {
            throw new InvalidOperationException(MissingRigMessage);
        }

        Skeleton3D skeleton = hands.Skeleton;
        return skeleton.ToGlobal(skeleton.GetBoneGlobalPose(skeleton.FindBone("Pelvis")).Origin).Y - actor.Root.Position.Y;
    }

    private static void StepUntil(ExhibitionController controller, Func<ExhibitionSnapshot, bool> predicate,
        int maxTicks, string label)
    {
        for (int i = 0; i < maxTicks; i++)
        {
            if (predicate(controller.Match.Snapshot))
            {
                return;
            }

            controller.AdvanceOneAuthoritativeTick();
        }

        throw new InvalidOperationException(
            $"Timed out waiting for '{label}' after {maxTicks} ticks (current phase: {controller.Match.Snapshot.Phase}).");
    }

    private static void VerifyPresentationMath(Node3D host, ExhibitionSnapshot snapshot)
    {
        MatchSnapshot formation = snapshot.ActivePlaySnapshot!;
        DownDistanceState down = snapshot.DownDistance;
        MatchSnapshot huddle = ExhibitionHuddleTransition.Gather(formation, down, rolesSwapped: false);
        Require(huddle.Players.Count == 22 && huddle.Players.All(static p => p.VelocityMetersPerSecond == FieldPoint.Zero),
            "The huddle must have 22 settled actors.");
        PlayerSnapshot quarterback = huddle.Players[0];
        float line = ExhibitionHuddleTransition.LineX(down);
        Require(MathF.Abs((quarterback.PositionMeters.X - line) * down.AttackSign + 5.1f) < 0.01f &&
            Math.Cos(quarterback.HeadingRadians) * down.AttackSign < -0.99,
            "The quarterback must face the offensive huddle from the front of the ring.");
        MatchSnapshot swapped = ExhibitionHuddleTransition.Gather(formation, down, rolesSwapped: true);
        MatchSnapshot remapped = ExhibitionHuddleTransition.WithFormationRoster(swapped, formation, rolesSwapped: true);
        Require(remapped.Players.SequenceEqual(huddle.Players), "A possession flip must preserve team-linked actor poses.");
        var transition = new ExhibitionHuddleTransition(huddle, formation, 1.1f, Transform3D.Identity, breaking: true);
        Require(transition.Sample().Players.Select(static p => p.PositionMeters)
            .SequenceEqual(huddle.Players.Select(static p => p.PositionMeters)), "Break must start at huddle poses.");
        bool jogged = false;
        for (int frame = 0; frame < 360 && !transition.Complete; frame++)
        {
            transition.Advance(1.0 / 60);
            IReadOnlyList<PlayerSnapshot> poses = transition.Sample().Players;
            Require(poses.All(static p => p.VelocityMetersPerSecond.Length() <= 9.5f),
                "Formation travel must stay within the huddle speed cap.");
            jogged |= poses.Any(static p => p.VelocityMetersPerSecond.Length() > 1);
        }

        Require(jogged, "Break must provide locomotion velocities.");
        Require(transition.Complete && transition.Sample().Players.SequenceEqual(formation.Players) && formation.Tick.Value == 0,
            "Break must land exactly on the committed, unmodified tick-zero formation.");

        foreach (int direction in new[] { -1, 1 })
        {
            FieldPoint origin = ExhibitionKickPresentation.Origin(KickKind.FieldGoal, 28 * direction, direction);
            var outcome = new KickOutcomeSnapshot(KickKind.FieldGoal, 30, 0.64f, 16, 3.2f,
                new FieldPoint(90 * direction, 3, 0.12f), -0.3f, 12, KickResultKind.Good, 0, 54.864f * direction);
            var path = new KickTrajectory(origin, direction, outcome);
            FieldPoint crossing = path.Sample(path.CrossingFraction * path.HangTime);
            FieldPoint expected = new(direction * (float)FieldDimensions.Reference.EndLineXMeters, -0.3f, 12);
            Require(path.Sample(0) == origin && path.Sample(path.HangTime) == outcome.LandingSpotMeters &&
                MathF.Abs(path.Sample(path.ApexFraction * path.HangTime).Z - outcome.MaxHeightMeters) < 0.001f &&
                FieldPoint.Distance(crossing, expected) < 0.001f, "Kick flight must hit all published landmarks in either direction.");
        }

        var view = new ExhibitionKickPresentation(host, snapshot.Possession, Colors.Blue, Colors.Red);
        try
        {
            ExhibitionSnapshot openingKickoff = snapshot with
            {
                ActivePlaySnapshot = null,
                KickingTeam = snapshot.Possession,
                DownDistance = down with { IsKickoff = true, AttackSign = -down.AttackSign }
            };
            view.Preview(openingKickoff, KickKind.Kickoff);
            float tee = (snapshot.Config.Ruleset.KickoffSpotYards - 50) *
                (float)FootballUnits.MetersPerYard * down.AttackSign;
            MatchSnapshot kickoffPoses = view.CapturePoses();
            Require(view.Showing && kickoffPoses.Players.Count == 22 &&
                (tee - kickoffPoses.Players[0].PositionMeters.X) * down.AttackSign > 4 &&
                (kickoffPoses.Players[21].PositionMeters.X - tee) * down.AttackSign > 35,
                "Opening kickoff must show the kicker behind the tee and a deep returner without a scrimmage view.");

            view.Preview(snapshot, KickKind.Punt);
            Require(view.Showing && !view.Playing && !view.OutcomeVisible && view.CapturePoses().Players.Count == 22,
                "Kick preview must stand up its own 22-player formation before a kick.");
            var punt = new KickOutcomeSnapshot(KickKind.Punt, 29, 0.72f, 19, 3.8f,
                new FieldPoint(35, 2, 1.25f), null, null, KickResultKind.Returned, 11, 25);
            view.Start(snapshot, punt);
            view.Advance(ExhibitionKickPresentation.StrikeSeconds + punt.HangTimeSeconds);
            Require(view.Playing && !view.OutcomeVisible, "A return must defer the outcome past the catch.");
            view.Advance(1.55);
            Require(view.OutcomeVisible && !view.Complete && view.CapturePoses().Players[21].PositionMeters.X == punt.FinalSpotXMeters,
                "The return must end at the authoritative spot before the outcome hold ends.");
            view.Advance(1);
            Require(view.Complete, "The kick sequence must clear after its outcome hold.");

            // A static field-goal preview holds every specialist in stance, then the snap and hold play.
            view.Preview(snapshot, KickKind.FieldGoal);
            Require(view.GetActorForCheck(0).PlayingClip == ContactAnimationPlan.KickerReady &&
                view.GetActorForCheck(1).PlayingClip == ContactAnimationPlan.HolderKneel &&
                view.GetActorForCheck(5).PlayingClip == ContactAnimationPlan.SnapperStance &&
                view.GetActorForCheck(3).PlayingClip == ContactAnimationPlan.OffensiveLineStance &&
                view.GetActorForCheck(12).PlayingClip == ContactAnimationPlan.DefensiveLineStance,
                "A field-goal preview shows the kicker, kneeling holder, snapper and both lines in their stances.");
            int sign = down.AttackSign;
            var fieldGoal = new KickOutcomeSnapshot(KickKind.FieldGoal, 30, 0.64f, 16, 3.2f,
                new FieldPoint(90 * sign, 3, 0.12f), -0.3f, 12, KickResultKind.Good, 0, 54.864f * sign);
            view.Start(snapshot, fieldGoal);
            view.Advance(0.3);
            Require(view.GetActorForCheck(5).LastStartedClip == ContactAnimationPlan.LongSnap &&
                view.GetActorForCheck(5).SpecialStance is null &&
                view.GetActorForCheck(1).LastStartedClip == ContactAnimationPlan.HolderPlace,
                "The snapper whips the ball back and the holder catches and spots it.");
            view.Preview(snapshot, KickKind.Punt);
            Require(view.GetActorForCheck(0).PlayingClip == ContactAnimationPlan.PunterReady &&
                view.GetActorForCheck(1).SpecialStance is null,
                "A punt preview shows the punter's target hands and no holder.");
        }
        finally
        {
            view.Free();
        }

        GD.Print("OPENGRIDIRON_EXHIBITION_PRESENTATION_OK huddle=22 kickFlight=bidirectional return=committedSpot");
        PlayCameraChecks.Run();
        PlayCameraChecks.RunExhibitionFlow(host);
        KickCameraChecks.Run(host, snapshot);
        FieldIdentityChecks.Run(host, snapshot);
        PlayCallerChecks.Run(host);
        RepositionControlChecks.Run(host);
        ConditionAndStatsChecks.Run(host, snapshot);
        LiveKickChecks.Run(host);
        SpecialTeamsChecks.Run(host);
        ReturnCallChecks.Run(host);
        PlayAssignmentArtChecks.Run(host);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

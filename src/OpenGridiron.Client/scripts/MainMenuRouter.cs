// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// Main scene entry router for OpenGridiron. Preserves 100% backwards compatibility with all M0-M5 CLI
/// flags by immediately routing them to <c>Practice.tscn</c> or <c>BootstrapSmoke.tscn</c>, routes
/// <c>--exhibition</c> and <c>--exhibition-check</c> into Exhibition mode, and launches the interactive
/// Main Menu over a live 3D stadium backdrop when started with no flags.
/// </summary>
public sealed partial class MainMenuRouter : Node3D
{
    private static readonly string[] LegacyPracticeFlags =
    [
        "--m1-check",
        "--passing",
        "--passing-check",
        "--contact",
        "--contact-check",
        "--play",
        "--play-check",
        "--practice-check",
        "--content",
        "--offense",
        "--defense",
        "--offense-pool",
        "--defense-pool",
        "--shell",
        "--plays",
        "--auto-qb",
        "--require-rig"
    ];

    private Node3D? _backdrop;
    private Camera3D? _backdropCamera;
    private double _orbitAngle;
    private ExhibitionMenuUi? _menuUi;
    private ExhibitionController? _exhibition;
    private GameplayFeelConfig _feel = GameplayFeelConfig.Default;

    public override void _Ready()
    {
        SetProcess(false);
        string[] args = OS.GetCmdlineUserArgs();

        if (args.Contains("--smoke-exit", StringComparer.Ordinal) ||
            args.Contains("--smoke", StringComparer.Ordinal))
        {
            CallDeferred(nameof(LaunchBootstrapSmoke));
            return;
        }

        if (HasLegacyPracticeFlag(args))
        {
            CallDeferred(nameof(LaunchPracticeScene));
            return;
        }

        if (args.Contains("--exhibition-check", StringComparer.Ordinal))
        {
            CallDeferred(nameof(RunExhibitionChecks));
            return;
        }

        if (args.Contains("--officials-check", StringComparer.Ordinal))
        {
            CallDeferred(nameof(RunOfficialsChecks));
            return;
        }

        if (args.Contains("--after-play-check", StringComparer.Ordinal))
        {
            CallDeferred(nameof(RunAfterPlayChecks));
            return;
        }

        if (args.Contains("--tackle-check", StringComparer.Ordinal))
        {
            CallDeferred(nameof(RunTackleChecks));
            return;
        }

        if (args.Contains("--limb-check", StringComparer.Ordinal))
        {
            CallDeferred(nameof(RunLimbChecks));
            return;
        }

        if (args.Contains("--presnap-check", StringComparer.Ordinal))
        {
            CallDeferred(nameof(RunPreSnapChecks));
            return;
        }

        if (args.Contains("--play-caller-scroll-check", StringComparer.Ordinal))
        {
            CallDeferred(nameof(RunPlayCallerScrollCheck));
            return;
        }

        if (args.Contains("--special-teams-check", StringComparer.Ordinal))
        {
            CallDeferred(nameof(RunSpecialTeamsChecks));
            return;
        }

        if (args.Contains("--locomotion-review", StringComparer.Ordinal))
        {
            CallDeferred(nameof(LaunchLocomotionReview));
            return;
        }

        if (args.Contains("--animation-review", StringComparer.Ordinal))
        {
            CallDeferred(nameof(LaunchAnimationReview));
            return;
        }

        if (args.Contains("--tackle-lab", StringComparer.Ordinal))
        {
            CallDeferred(nameof(LaunchTackleLab));
            return;
        }

        string? finalReviewDir = ReadOption(args, "--review-final-capture");
        if (!string.IsNullOrWhiteSpace(finalReviewDir))
        {
            CallDeferred(nameof(RunReviewFinalCapture), finalReviewDir, ReadOption(args, "--group") ?? "1");
            return;
        }

        string? movieDir = ReadOption(args, "--review-movie");
        if (!string.IsNullOrWhiteSpace(movieDir))
        {
            CallDeferred(nameof(RunReviewMovieCapture), movieDir, ReadOption(args, "--review-frames") ?? "7200");
            return;
        }

        string? graphicsDir = ReadOption(args, "--graphics-review");
        if (!string.IsNullOrWhiteSpace(graphicsDir))
        {
            CallDeferred(nameof(RunGraphicsReviewCapture), graphicsDir);
            return;
        }

        string? reviewDir = ReadOption(args, "--presentation-review-capture");
        if (!string.IsNullOrWhiteSpace(reviewDir))
        {
            CallDeferred(nameof(RunPresentationReviewCapture), reviewDir);
            return;
        }

        string? captureDir = ReadOption(args, "--exhibition-capture");
        if (!string.IsNullOrWhiteSpace(captureDir))
        {
            CallDeferred(nameof(RunExhibitionVisualCapture), captureDir);
            return;
        }

        if (args.Contains("--exhibition", StringComparer.Ordinal))
        {
            LaunchExhibitionFromArgs(args);
            return;
        }

        OpenInteractiveMainMenu();
    }

    public override void _Process(double delta)
    {
        if (_backdropCamera is null || _backdrop is null || !_backdrop.Visible || !double.IsFinite(delta))
        {
            return;
        }

        _orbitAngle += delta * 0.08;
        float radius = 48f;
        float x = MathF.Sin((float)_orbitAngle) * radius;
        float z = MathF.Cos((float)_orbitAngle) * radius;
        _backdropCamera.Position = new Vector3(x, 26f, z);
        _backdropCamera.LookAt(new Vector3(0f, 1.5f, 0f), Vector3.Up);
    }

    private void OpenInteractiveMainMenu()
    {
        BuildBackdrop();
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        _menuUi = new ExhibitionMenuUi(catalog.Teams, _feel);
        _menuUi.StartExhibitionRequested += StartExhibition;
        _menuUi.StartPracticeRequested += LaunchPracticeScene;
        _menuUi.FeelConfigChanged += updated =>
        {
            _feel = updated;
            _exhibition?.ApplyFeelConfig(updated);
        };
        _menuUi.QuitRequested += () => GetTree().Quit(0);
        AddChild(_menuUi);
        _menuUi.ShowMainMenu();
        SetProcess(true);
    }

    private void StartExhibition(ExhibitionConfig config, GameplayFeelConfig feel)
    {
        _feel = feel;
        if (_menuUi is not null)
        {
            _menuUi.Visible = false;
        }

        if (_backdrop is not null)
        {
            _backdrop.Visible = false;
        }

        if (_exhibition is not null)
        {
            RemoveChild(_exhibition);
            _exhibition.QueueFree();
        }

        SetProcess(false);
        _exhibition = new ExhibitionController(config, _feel);
        _exhibition.ReturnToMainMenuRequested += ReturnToMainMenu;
        _exhibition.OpenSettingsRequested += () => _menuUi?.ShowSettingsModal(standalone: true);
        AddChild(_exhibition);
    }

    private void ReturnToMainMenu()
    {
        if (_exhibition is not null)
        {
            RemoveChild(_exhibition);
            _exhibition.QueueFree();
            _exhibition = null;
        }

        if (_backdrop is null)
        {
            BuildBackdrop();
        }
        else
        {
            _backdrop.Visible = true;
            if (_backdropCamera is not null)
            {
                _backdropCamera.Current = true;
            }
        }

        if (_menuUi is null)
        {
            OpenInteractiveMainMenu();
        }
        else
        {
            _menuUi.ShowMainMenu();
            SetProcess(true);
        }
    }

    private void BuildBackdrop()
    {
        if (_backdrop is not null)
        {
            return;
        }

        _backdrop = new Node3D { Name = "MenuStadiumBackdrop" };
        AddChild(_backdrop);
        _backdrop.AddChild(PracticeField.Create(
            FieldDimensions.Reference,
            SimulationConfiguration.DefaultPracticeRunoffMeters,
            practicePresentation: true));
        _backdrop.AddChild(StadiumPresentation.CreateEnvironment());
        StadiumPresentation.AddFloodlights(_backdrop);
        _backdrop.AddChild(StadiumPresentation.CreateStadium(new Color("#1f6fb2"), new Color("#b23a2a")));
        _backdropCamera = new Camera3D
        {
            Name = "MenuOrbitCamera",
            Current = true,
            Far = 2000f
        };
        _backdrop.AddChild(_backdropCamera);
        _backdropCamera.LookAtFromPosition(new Vector3(0f, 26f, 48f), new Vector3(0f, 1.5f, 0f), Vector3.Up);
    }

    private void LaunchExhibitionFromArgs(string[] args)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        string homeId = ReadOption(args, "--home") ?? catalog.Teams[1].Id;
        string awayId = ReadOption(args, "--away") ?? catalog.Teams[0].Id;
        ControlMode homeControl = ParseControl(ReadOption(args, "--home-control"), ControlMode.Human);
        ControlMode awayControl = ParseControl(ReadOption(args, "--away-control"), ControlMode.Ai);
        int quarterSeconds = int.TryParse(ReadOption(args, "--quarter-seconds"), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out int parsedQuarter)
            ? Math.Clamp(parsedQuarter, 120, 900)
            : 300;
        ulong seed = ulong.TryParse(ReadOption(args, "--seed"), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out ulong parsedSeed)
            ? parsedSeed
            : 42;

        RulesetDefinition rules;
        try
        {
            rules = RulesetCatalog.ForScrimmage(FieldLayout.ParseScrimmageFormat(ReadOption(args, "--format") ?? "pro"));
        }
        catch (ArgumentException error)
        {
            GD.PushError(error.Message);
            GetTree().Quit(2);
            return;
        }
        var config = new ExhibitionConfig(homeId, awayId, homeControl, awayControl, rules, seed, quarterSeconds,
            OvertimeEnabled: true);
        StartExhibition(config, _feel);
    }

    private void LaunchBootstrapSmoke()
    {
        Error error = GetTree().ChangeSceneToFile("res://scenes/BootstrapSmoke.tscn");
        if (error != Error.Ok)
        {
            GD.PushError($"Could not open bootstrap smoke scene ({error}).");
            GetTree().Quit(1);
        }
    }

    private void LaunchLocomotionReview()
    {
        GetTree().Root.AddChild(new LocomotionReview { Name = "LocomotionReview" });
        QueueFree();
    }

    private void LaunchAnimationReview()
    {
        GetTree().Root.AddChild(new AnimationReview { Name = "AnimationReview" });
        QueueFree();
    }

    private void LaunchTackleLab()
    {
        GetTree().Root.AddChild(new TackleLab { Name = "TackleLab" });
        QueueFree();
    }

    private void LaunchPracticeScene()
    {
        Error error = GetTree().ChangeSceneToFile("res://scenes/Practice.tscn");
        if (error != Error.Ok)
        {
            GD.PushError($"Could not open practice scene ({error}).");
            GetTree().Quit(1);
        }
    }

    private async void RunExhibitionVisualCapture(string outputDir)
    {
        try
        {
            Directory.CreateDirectory(outputDir);
            OpenInteractiveMainMenu();
            await WaitFramesAsync(6);
            SaveViewportPng(Path.Combine(outputDir, "01_main_menu.png"));

            _menuUi!.ShowSetupScreen();
            await WaitFramesAsync(4);
            SaveViewportPng(Path.Combine(outputDir, "02_exhibition_setup.png"));

            // Start Human-Away vs AI-Home match to capture Coin Toss, Play Caller, Live Play, Kick Meter.
            TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
            var humanConfig = new ExhibitionConfig(
                HomeTeamId: catalog.Teams[1].Id,
                AwayTeamId: catalog.Teams[0].Id,
                HomeControl: ControlMode.Ai,
                AwayControl: ControlMode.Human,
                Ruleset: RulesetCatalog.Pro2025,
                Seed: 42,
                QuarterLengthSeconds: 120,
                OvertimeEnabled: false);
            StartExhibition(humanConfig, _feel);
            _exhibition!.SetProcess(false);

            for (int i = 0; i < 20 && _exhibition.Match.Snapshot.Phase != ExhibitionPhase.CoinToss; i++)
            {
                _exhibition.AdvanceOneAuthoritativeTick();
            }

            await WaitFramesAsync(4);
            SaveViewportPng(Path.Combine(outputDir, "03_coin_toss.png"));

            _exhibition.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive);
            // The opening kickoff (walk-up, kick, return and spot) runs well past 400 ticks; wait for the first down.
            for (int i = 0; i < 6000; i++)
            {
                ExhibitionSnapshot snap = _exhibition.Match.Snapshot;
                if (snap.DownDistance.IsKickoff && snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap &&
                    (snap.KickingTeam ?? TeamSide.Home) == TeamSide.Away)
                {
                    KickIntent kick = ExhibitionKickMeter.BuildIntent(KickKind.Kickoff, 0.94f, 0f, 0f);
                    _exhibition.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.KickIntent, kick: kick);
                }
                else if (!snap.DownDistance.IsKickoff && snap.Phase == ExhibitionPhase.PlaySelection)
                {
                    break;
                }

                _exhibition.AdvanceOneAuthoritativeTick();
            }

            await WaitFramesAsync(4);
            SaveViewportPng(Path.Combine(outputDir, "04_play_caller.png"));

            // Select a play and advance to PreSnap + LivePlay to show 3D players, routes, goalposts, and scorebug.
            if (_exhibition.Match.Snapshot.Possession == TeamSide.Away)
            {
                _exhibition.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.SelectOffensePlay,
                    playId: "shotgun-slants");
            }
            else
            {
                _exhibition.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.SelectDefensePlay,
                    playId: "cover2");
            }

            for (int i = 0; i < 60 && _exhibition.Match.Snapshot.Phase != ExhibitionPhase.PreSnap; i++)
            {
                _exhibition.AdvanceOneAuthoritativeTick();
            }

            if (_exhibition.Match.Snapshot.Possession == TeamSide.Away)
            {
                _exhibition.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.Snap);
            }

            for (int i = 0; i < 180 && _exhibition.Match.Snapshot.Phase != ExhibitionPhase.LivePlay; i++)
            {
                _exhibition.AdvanceOneAuthoritativeTick();
            }

            for (int i = 0; i < 48 && _exhibition.Match.Snapshot.Phase == ExhibitionPhase.LivePlay; i++)
            {
                _exhibition.AdvanceOneAuthoritativeTick();
                _exhibition.PresentActivePlay(1.0 / 60.0);
            }

            await WaitFramesAsync(4);
            SaveViewportPng(Path.Combine(outputDir, "05_live_scrimmage.png"));

            // #8/#10: after a snapped (audibled) scrimmage down, the next caller shows both executed calls.
            bool audibled = false;
            for (int i = 0; i < 8000; i++)
            {
                ExhibitionSnapshot snap = _exhibition.Match.Snapshot;
                bool awayOffense = snap.Possession == TeamSide.Away && !snap.DownDistance.IsKickoff;
                if (snap.Phase == ExhibitionPhase.PlaySelection && awayOffense &&
                    _exhibition.Stats.GetLastExecutedCall() is { Kick: null })
                {
                    break;
                }

                if (snap.Phase == ExhibitionPhase.PlaySelection && awayOffense && snap.SelectedOffensePlayId is null)
                {
                    _exhibition.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.SelectOffensePlay,
                        playId: "shotgun-slants");
                }
                else if (snap.Phase == ExhibitionPhase.PreSnap && awayOffense && !audibled)
                {
                    _exhibition.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.Audible,
                        playId: "shotgun-inside-zone");
                    audibled = true;
                }
                else if (snap.Phase == ExhibitionPhase.PlaySelection && snap.Possession == TeamSide.Home &&
                         !snap.DownDistance.IsKickoff && snap.SelectedDefensePlayId is null)
                {
                    _exhibition.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.SelectDefensePlay,
                        playId: "cover2");
                }
                else if (snap.Phase == ExhibitionPhase.PreSnap && awayOffense)
                {
                    _exhibition.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.Snap);
                }

                _exhibition.AdvanceOneAuthoritativeTick();
            }

            _exhibition.PlayCaller.SelectCategoryForCheck(PlayCallerCategory.Formation);
            await WaitFramesAsync(4);
            SaveViewportPng(Path.Combine(outputDir, "04b_play_caller_last_play.png"));

            // Display the #38 kick meter over the stadium for visual inspection.
            ExhibitionSnapshot liveSnap = _exhibition.Match.Snapshot;
            ExhibitionSnapshot kickSnap = liveSnap with
            {
                Phase = ExhibitionPhase.PreSnap,
                Possession = TeamSide.Away,
                KickingTeam = TeamSide.Away,
                DownDistance = liveSnap.DownDistance with
                {
                    Down = 4,
                    IsKickoff = false,
                    IsTryAttempt = false,
                    LineOfScrimmageYardsFromOwnGoal = 72
                }
            };
            _exhibition.PlayCaller.HideAll();
            _exhibition.Hud.HideBanner();
            _exhibition.Hud.UpdateScoreboard(kickSnap, _exhibition.HomeTeam, _exhibition.AwayTeam);
            _exhibition.KickMeter.Open(kickSnap, KickKind.FieldGoal, "45 YD FIELD GOAL",
                new Color(_exhibition.AwayTeam.PrimaryColorHex));
            _exhibition.KickMeter.SetPowerForCheck(0.92f);
            _exhibition.PresentActivePlay(1.0 / 60.0);
            if (_exhibition.KickPresentationForCheck is { } meterView)
            {
                meterView.Preview(kickSnap, KickKind.FieldGoal);
                if (_exhibition.KickMeter.PreviewForCheck is { } meterPreview)
                {
                    meterView.ShowAimGuide(meterPreview, _exhibition.KickMeter.AimOnTargetForCheck);
                }
            }

            await WaitFramesAsync(4);
            SaveViewportPng(Path.Combine(outputDir, "06_kick_meter.png"));
            _exhibition.KickMeter.Close();

            // #10: a human defense sees only the offense's personnel before calling.
            var defenseConfig = new ExhibitionConfig(
                HomeTeamId: catalog.Teams[1].Id,
                AwayTeamId: catalog.Teams[0].Id,
                HomeControl: ControlMode.Human,
                AwayControl: ControlMode.Ai,
                Ruleset: RulesetCatalog.Pro2025,
                Seed: 42,
                QuarterLengthSeconds: 120,
                OvertimeEnabled: false);
            StartExhibition(defenseConfig, _feel);
            _exhibition!.SetProcess(false);
            for (int i = 0; i < 6000; i++)
            {
                ExhibitionSnapshot snap = _exhibition.Match.Snapshot;
                if (snap.DownDistance.IsKickoff && snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap &&
                    snap.KickingTeam == TeamSide.Home)
                {
                    KickIntent kick = ExhibitionKickMeter.BuildIntent(KickKind.Kickoff, 0.94f, 0f, 0f);
                    _exhibition.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.KickIntent, kick: kick);
                }
                else if (snap.Phase == ExhibitionPhase.PlaySelection && !snap.DownDistance.IsKickoff)
                {
                    if (snap.Possession == TeamSide.Away && snap.SelectedOffensePlayId is not null)
                    {
                        break;
                    }

                    if (snap.Possession == TeamSide.Home && snap.SelectedOffensePlayId is null)
                    {
                        _exhibition.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.SelectOffensePlay,
                            playId: "shotgun-inside-zone");
                    }
                    else if (snap.Possession == TeamSide.Home)
                    {
                        _exhibition.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.Snap);
                    }
                }
                else if (snap.Phase == ExhibitionPhase.PreSnap && snap.Possession == TeamSide.Home)
                {
                    _exhibition.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.Snap);
                }

                _exhibition.AdvanceOneAuthoritativeTick();
            }

            await WaitFramesAsync(4);
            SaveViewportPng(Path.Combine(outputDir, "04c_defense_caller_personnel.png"));

            // Run a short AI-vs-AI match to Final and capture the Postgame Box Score modal.
            var aiConfig = new ExhibitionConfig(
                HomeTeamId: catalog.Teams[1].Id,
                AwayTeamId: catalog.Teams[0].Id,
                HomeControl: ControlMode.Ai,
                AwayControl: ControlMode.Ai,
                Ruleset: RulesetCatalog.Pro2025,
                Seed: 77,
                QuarterLengthSeconds: 120,
                OvertimeEnabled: false);
            StartExhibition(aiConfig, _feel);
            _exhibition!.SetProcess(false);
            for (int i = 0; i < 40000 && _exhibition.Match.Snapshot.Phase != ExhibitionPhase.Final; i++)
            {
                if (_exhibition.Match.Snapshot.Phase == ExhibitionPhase.Halftime)
                {
                    _exhibition.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.AdvancePhase);
                }

                _exhibition.AdvanceOneAuthoritativeTick();
            }

            // The summary counts the scores up and grows its stat bars; capture the settled card.
            await ToSignal(GetTree().CreateTimer(1.4), SceneTreeTimer.SignalName.Timeout);
            await WaitFramesAsync(2);
            SaveViewportPng(Path.Combine(outputDir, "07_postgame_boxscore.png"));

            GD.Print($"OPENGRIDIRON_EXHIBITION_CAPTURE_OK dir={outputDir}");
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private async void RunPresentationReviewCapture(string outputDir)
    {
        try
        {
            Directory.CreateDirectory(outputDir);
            TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
            var config = new ExhibitionConfig(catalog.Teams[0].Id, catalog.Teams[1].Id,
                ControlMode.Human, ControlMode.Human, RulesetCatalog.Pro2025, 42, 900, false);
            ExhibitionController Start(CoinTossChoice choice = CoinTossChoice.Receive)
            {
                StartExhibition(config, GameplayFeelConfig.Default);
                ExhibitionController controller = _exhibition!;
                controller.SetProcess(false);
                PlayCallerChecks.AdvanceToFirstScrimmagePlaySelection(controller, choice);
                return controller;
            }

            async Task Save(string name)
            {
                // Long enough for the 0.18 s panel fades to settle before the still is taken.
                await WaitFramesAsync(12);
                SaveViewportPng(Path.Combine(outputDir, name + ".png"));
            }

            ExhibitionController controller = Start();
            void AdvanceLive(int ticks)
            {
                for (int i = 0; i < ticks; i++)
                {
                    controller.AdvanceOneAuthoritativeTick();
                }
                controller.PresentActivePlay(0.5);
            }

            ExhibitionPlayCallerUi caller = controller.PlayCaller;
            controller.Hud.ResetTransientState();
            TeamDefinition home = controller.HomeTeam;
            var offense = controller.Match.OffensePlaybook;
            var defense = controller.Match.DefensePlaybook;
            ExhibitionSnapshot Situation(int q, int seconds, int down, float gain, float spot, int hs, int aws,
                TeamSide possession = TeamSide.Home, bool isTry = false) =>
                PlayCallerChecks.CreateSituationSnapshot(controller, q, seconds, down, gain, spot, hs, aws,
                    possession, isTry: isTry);

            async Task Suggestions(string name, ExhibitionSnapshot snap, bool isOffense = true, bool isTry = false)
            {
                controller.Hud.UpdateScoreboard(snap, controller.HomeTeam, controller.AwayTeam);
                caller.ShowPlaySelection(snap, TeamSide.Home, isOffense, home, offense, defense, isTry);
                await Save(name);
            }

            // Panel fades run 0.18 s: capture the caller a few frames into its fade-in, then into its fade-out.
            ExhibitionSnapshot fadeIn = Situation(3, 480, 3, 1, 38, 10, 10);
            controller.Hud.UpdateScoreboard(fadeIn, controller.HomeTeam, controller.AwayTeam);
            caller.HideAll();
            await WaitFramesAsync(12);
            caller.ShowPlaySelection(fadeIn, TeamSide.Home, true, home, offense, defense, false);
            await WaitFramesAsync(3);
            SaveViewportPng(Path.Combine(outputDir, "00_caller_fade_in_mid.png"));
            await WaitFramesAsync(12);
            caller.HideAll();
            await WaitFramesAsync(3);
            SaveViewportPng(Path.Combine(outputDir, "00b_caller_fade_out_mid.png"));
            await WaitFramesAsync(12);

            await Suggestions("01_short_yardage", Situation(3, 480, 3, 1, 38, 10, 10));
            ExhibitionSnapshot fourth = Situation(1, 600, 4, 8, 25, 7, 7);
            controller.Hud.UpdateScoreboard(fourth, controller.HomeTeam, controller.AwayTeam);
            caller.ShowPlaySelection(fourth, TeamSide.Home, isOffense: true, home,
                controller.Match.OffensePlaybook, controller.Match.DefensePlaybook, showTryChoice: false,
                specialTeamsKicks: [KickKind.Punt]);
            await Save("02_fourth_down_punt");
            await Suggestions("03_fourth_down_go", fourth);
            ExhibitionSnapshot fieldGoal = Situation(2, 420, 4, 6, 78, 10, 10);
            controller.Hud.UpdateScoreboard(fieldGoal, controller.HomeTeam, controller.AwayTeam);
            caller.ShowPlaySelection(fieldGoal, TeamSide.Home, isOffense: true, home,
                controller.Match.OffensePlaybook, controller.Match.DefensePlaybook, showTryChoice: false,
                specialTeamsKicks: [KickKind.Punt, KickKind.FieldGoal]);
            await Save("04_fourth_down_field_goal");
            await Suggestions("05_end_of_half", Situation(2, 32, 1, 10, 42, 17, 10));
            await Suggestions("06_late_lead", Situation(4, 200, 2, 6, 40, 24, 17));
            await Suggestions("07_prevent", Situation(4, 48, 2, 10, 45, 24, 17, TeamSide.Away), isOffense: false);
            await Suggestions("08_try_chart", Situation(4, 120, 1, 2, 98, 20, 22, isTry: true), isTry: true);
            await Suggestions("09_end_of_half_in_range", Situation(2, 3, 2, 5, 78, 10, 10));

            TeamSide attack = default;
            TeamSide defend = default;
            void CallPlays(string offenseId, string defenseId, CoinTossChoice choice = CoinTossChoice.Receive)
            {
                controller = Start(choice);
                attack = controller.Match.Snapshot.Possession;
                defend = attack == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
                Submit(attack, ExhibitionCommandKind.SelectOffensePlay, offenseId);
                Submit(defend, ExhibitionCommandKind.SelectDefensePlay, defenseId);
                if (controller.Match.Snapshot.Phase != ExhibitionPhase.PreSnap)
                {
                    throw new InvalidOperationException("The review fixture did not reach pre-snap.");
                }
            }

            void Submit(TeamSide side, ExhibitionCommandKind kind, string? play = null,
                DefensiveStrengthCall? strength = null)
            {
                if (!controller.TrySubmitGameCommand(side, kind, playId: play, strengthCall: strength))
                {
                    throw new InvalidOperationException($"Review command {kind} was rejected.");
                }

                controller.AdvanceOneAuthoritativeTick();
                controller.Hud.HideBanner();
                controller.PresentActivePlay(0.5);
            }

            CallPlays("shotgun-slants", "base-43-cover2");
            controller._Input(new InputEventKey { Pressed = true, PhysicalKeycode = Key.W });
            controller.PresentActivePlay(0.5);
            await Save("10_balanced_keyboard");
            controller._Input(new InputEventJoypadMotion { Axis = JoyAxis.LeftX, AxisValue = 0.8f });
            controller.PresentActivePlay(0.5);
            await Save("10b_balanced_gamepad");
            CallPlays("empty-choice", "base-43-cover2");
            if (controller.ReceiverTargetCountForCheck != 5)
            {
                throw new InvalidOperationException("The review fixture must have five eligible receivers.");
            }

            await Save("10c_five_keyboard_bindings");
            controller._Input(new InputEventJoypadMotion { Axis = JoyAxis.LeftX, AxisValue = 0.8f });
            controller.PresentActivePlay(0.5);
            await Save("10d_five_gamepad_bindings");
            TeamSide originalAttack = attack;
            CallPlays("shotgun-slants", "base-43-cover2", CoinTossChoice.Kick);
            if (attack == originalAttack)
            {
                throw new InvalidOperationException("The review fixture must attack in the opposite direction.");
            }

            await Save("10e_opposite_attack");
            CallPlays("shotgun-slants", "goal-line-bear");
            await Save("11_overloaded");
            CallPlays("shotgun-slants", "dime-cross-pressure");
            await Save("12_dime");
            Submit(defend, ExhibitionCommandKind.SetDefensiveStrength, strength: DefensiveStrengthCall.Flip);
            await Save("13_dime_strength_flip");
            Submit(attack, ExhibitionCommandKind.Audible, "shotgun-verticals");
            await Save("14_pass_audible");
            CallPlays("shotgun-jet-motion", "dime-cross-pressure");
            await Save("15_authored_motion");
            Submit(attack, ExhibitionCommandKind.Audible, "shotgun-outside-zone");
            await Save("16_run_audible");
            Submit(attack, ExhibitionCommandKind.Snap);
            await Save("17_snap");
            for (int i = 0; i < 1800 && controller.Match.Snapshot.Phase == ExhibitionPhase.LivePlay; i++)
            {
                controller.AdvanceOneAuthoritativeTick();
            }

            if (controller.Match.Snapshot.Phase != ExhibitionPhase.DeadBall)
            {
                throw new InvalidOperationException("The review fixture did not reach dead ball.");
            }

            controller.PresentActivePlay(0);
            await Save("18_dead_ball");
            CallPlays("shotgun-bubble-rpo", "dime-cross-pressure");
            await Save("19_run_pass_option");
            Submit(attack, ExhibitionCommandKind.Snap);
            AdvanceLive(24);
            if (controller.Match.Snapshot.ActivePlaySnapshot?.Passing?.Ball.Owner?.Value != 1)
            {
                throw new InvalidOperationException("The RPO gave the ball away without a give input.");
            }
            await Save("20_rpo_keep");

            CallPlays("shotgun-bubble-rpo", "dime-cross-pressure");
            Submit(attack, ExhibitionCommandKind.Snap);
            controller._UnhandledInput(new InputEventKey { Pressed = true, PhysicalKeycode = Key.Space });
            AdvanceLive(24);
            if (controller.Match.Snapshot.ActivePlaySnapshot?.Passing?.Ball.Owner?.Value != 2)
            {
                throw new InvalidOperationException("The RPO give input did not transfer ownership to the back.");
            }
            await Save("20b_rpo_give");

            CallPlays("shotgun-bubble-rpo", "dime-cross-pressure");
            Submit(attack, ExhibitionCommandKind.Snap);
            AdvanceLive(8);
            controller._UnhandledInput(new InputEventKey { Pressed = true, PhysicalKeycode = Key.Key5 });
            controller._UnhandledInput(new InputEventKey { Pressed = false, PhysicalKeycode = Key.Key5 });
            BallPhase? phase = null;
            for (int i = 0; i < 45 && phase != BallPhase.InFlight; i++)
            {
                controller.AdvanceOneAuthoritativeTick();
                phase = controller.Match.Snapshot.ActivePlaySnapshot?.Passing?.Ball.Phase;
            }
            if (phase != BallPhase.InFlight)
            {
                throw new InvalidOperationException($"The RPO throw input did not release in 45 ticks (ball {phase}).");
            }
            controller.PresentActivePlay(0.5);
            await Save("20c_rpo_throw");

            foreach (string concept in new[] { "singleback-play-action", "pistol-boot-flood" })
            {
                CallPlays(concept, "dime-cross-pressure");
                await Save(concept + "-pre");
                Submit(attack, ExhibitionCommandKind.Snap);
                AdvanceLive(35);
                await Save(concept + "-live");
            }

            CallPlays("shotgun-inside-zone", "dime-cross-pressure");
            await Save("21_run_before_audible");
            controller._Input(new InputEventJoypadButton { Pressed = true, ButtonIndex = JoyButton.Y });
            await Save("22_gamepad_audible_focus");
            controller._Input(new InputEventJoypadButton { Pressed = true, ButtonIndex = JoyButton.A });
            controller.AdvanceOneAuthoritativeTick();
            controller.Hud.HideBanner();
            controller.PresentActivePlay(0.5);
            await Save("23_quick_pass_after_audible");
            string before = controller.Match.Snapshot.StateHash;
            if (controller.Match.Snapshot.SelectedOffensePlayId != "shotgun-slants" ||
                controller.TrySubmitGameCommand(attack, ExhibitionCommandKind.Audible, playId: "goal-line-power") ||
                controller.Match.Snapshot.StateHash != before)
            {
                throw new InvalidOperationException("The incompatible audible changed the committed quick pass.");
            }
            await Save("24_incompatible_audible_rejected");

            if (!controller.PlayCaller.ActivateHotRouteControlForCheck())
            {
                throw new InvalidOperationException("The review fixture could not select a hot route.");
            }
            controller.AdvanceOneAuthoritativeTick();
            controller.Hud.HideBanner();
            controller.PresentActivePlay(0.5);
            await Save("25_committed_hot_route");
            if (!controller.PlayCaller.ActivateProtectionSlideControlForCheck(ProtectionSlide.Left))
            {
                throw new InvalidOperationException("The review fixture could not select the protection slide.");
            }
            controller.AdvanceOneAuthoritativeTick();
            controller.Hud.HideBanner();
            controller.PresentActivePlay(0.5);
            await Save("26_committed_slide_left");
            Submit(attack, ExhibitionCommandKind.Snap);
            before = controller.Match.Snapshot.StateHash;
            if (controller.TrySubmitGameCommand(attack, ExhibitionCommandKind.Audible, playId: "shotgun-verticals") ||
                controller.Match.Snapshot.StateHash != before)
            {
                throw new InvalidOperationException("The late audible changed live play.");
            }
            await Save("27_late_audible_rejected");

            CallPlays("shotgun-jet-motion", "dime-cross-pressure");
            Submit(defend, ExhibitionCommandKind.SetDefensiveStrength, strength: DefensiveStrengthCall.Flip);
            await Save("28_jet_motion_strength_flip");
            Submit(attack, ExhibitionCommandKind.Snap);
            await Save("29_jet_motion_at_snap");
            CallPlays("shotgun-slants", "dime-cross-pressure");
            Submit(attack, ExhibitionCommandKind.Audible, "shotgun-jet-motion");
            await Save("30_audible_into_jet_motion");

            CallPlays("shotgun-inside-zone", "dime-cross-pressure");
            controller._Input(new InputEventKey { Pressed = true, PhysicalKeycode = Key.F });
            controller._Input(new InputEventKey { Pressed = true, PhysicalKeycode = Key.Left });
            await Save("31_keyboard_motion_focus");
            controller._Input(new InputEventKey { Pressed = true, PhysicalKeycode = Key.Enter });
            if (!controller.AdvanceOneAuthoritativeTick().Events.Any(
                static item => item.Kind == ExhibitionEventKind.ManualMotion))
            {
                throw new InvalidOperationException("The manual motion control did not reach the authority.");
            }
            controller.PresentActivePlay(0.5);
            await Save("32_committed_manual_motion");
            GD.Print($"OPENGRIDIRON_PRESENTATION_REVIEW_CAPTURE_OK dir={outputDir}");
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private async Task WaitFramesAsync(int count)
    {
        for (int i = 0; i < count; i++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }

    private void SaveViewportPng(string path)
    {
        Image image = GetViewport().GetTexture().GetImage();
        Error err = image.SavePng(path);
        if (err != Error.Ok)
        {
            throw new IOException($"Failed to save screenshot '{path}' ({err}).");
        }
    }

    private void RunExhibitionChecks()
    {
        try
        {
            ExhibitionChecks.Run(this);
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private async void RunPlayCallerScrollCheck()
    {
        try
        {
            TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
            var config = new ExhibitionConfig(catalog.Teams[0].Id, catalog.Teams[1].Id,
                ControlMode.Human, ControlMode.Human, RulesetCatalog.Pro2025, 42, 900, false);
            StartExhibition(config, GameplayFeelConfig.Default);
            ExhibitionController controller = _exhibition!;
            controller.SetProcess(false);
            PlayCallerChecks.AdvanceToFirstScrimmagePlaySelection(controller);
            await PlayCallerScrollChecks.RunAsync(controller.PlayCaller, GetViewport(), WaitFramesAsync);
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void RunSpecialTeamsChecks()
    {
        try
        {
            SpecialTeamsChecks.Run(this);
            GD.Print("OPENGRIDIRON_SPECIAL_TEAMS_OK");
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void RunOfficialsChecks()
    {
        try
        {
            StadiumChecks.RunOfficials(this);
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            GD.PushError($"OPENGRIDIRON_OFFICIALS_CHECK_FAIL {ex}");
            GetTree().Quit(1);
        }
    }

    private void RunPreSnapChecks()
    {
        try
        {
            PreSnapTransitionChecks.Run(this);
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void RunTackleChecks()
    {
        try
        {
            TackleChecks.Run(this);
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void RunLimbChecks()
    {
        try
        {
            LimbAnatomyChecks.Run(this);
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void RunAfterPlayChecks()
    {
        try
        {
            AfterPlayChecks.Run(this);
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static bool HasLegacyPracticeFlag(string[] args)
    {
        foreach (string flag in LegacyPracticeFlags)
        {
            if (args.Contains(flag, StringComparer.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ReadOption(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static ControlMode ParseControl(string? value, ControlMode fallback) =>
        value?.Equals("human", StringComparison.OrdinalIgnoreCase) == true ? ControlMode.Human
        : value?.Equals("ai", StringComparison.OrdinalIgnoreCase) == true ? ControlMode.Ai
        : fallback;
}

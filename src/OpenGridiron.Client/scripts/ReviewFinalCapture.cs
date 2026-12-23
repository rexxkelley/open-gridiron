// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Stats;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// Review capture (<c>--review-final-capture &lt;dir&gt; --group &lt;1-10&gt;</c>). Every frame is reached through the
/// authority: commands go through <see cref="ExhibitionController.TrySubmitGameCommand"/>, caller cards and the
/// kick meter are activated through their production handlers, and live kicks run on the controller's own
/// fixed-tick loop. Nothing here synthesizes a snapshot, so the frames show what a player would see.
/// </summary>
public sealed partial class MainMenuRouter
{
    private string _reviewDir = string.Empty;
    private readonly List<string> _reviewLog = [];

    private async void RunReviewFinalCapture(string outputDir, string group)
    {
        try
        {
            _reviewDir = outputDir;
            Directory.CreateDirectory(outputDir);
            switch (group)
            {
                case "1":
                    await CaptureGroupOne();
                    break;
                case "2":
                    await CaptureGroupTwo();
                    break;
                case "3":
                    await CaptureGroupThree();
                    break;
                case "4":
                    await CaptureGroupFour();
                    break;
                case "5":
                    _closeUps = true;
                    await PlayFullGame("cu", ControlMode.Ai, ControlMode.Human, 61);
                    break;
                case "6":
                    await CaptureSpecialTeams();
                    break;
                case "7":
                    await CaptureBallCarriers();
                    break;
                case "8":
                    await CapturePuntReturnToSnap();
                    break;
                case "9":
                    await CaptureKickoffReturn();
                    break;
                case "10":
                    await CaptureReactions();
                    break;
                default:
                    throw new ArgumentException($"Unknown review group '{group}'.");
            }

            File.WriteAllLines(Path.Combine(outputDir, "capture-log.txt"), _reviewLog);
            GD.Print($"OPENGRIDIRON_REVIEW_FINAL_CAPTURE_OK group={group} frames={_reviewLog.Count} dir={outputDir}");
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            File.WriteAllLines(Path.Combine(outputDir, "capture-log.txt"), _reviewLog.Append("FAILED: " + error));
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private ExhibitionController StartReview(ControlMode home, ControlMode away, ulong seed,
        DownDistanceState? forced = null, int quarterSeconds = 300)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        var config = new ExhibitionConfig(catalog.Teams[1].Id, catalog.Teams[0].Id, home, away,
            RulesetCatalog.Pro2025, seed, quarterSeconds, OvertimeEnabled: false);
        if (_exhibition is not null)
        {
            RemoveChild(_exhibition);
            _exhibition.QueueFree();
        }

        _exhibition = new ExhibitionController(config, _feel,
            forced is { } situation ? new ReviewForcedSeries(config.Ruleset, situation) : null);
        AddChild(_exhibition);
        _exhibition.SetProcess(false);
        return _exhibition;
    }

    private async Task Shot(string name, ExhibitionController controller, string note = "")
    {
        await WaitFramesAsync(5);
        SaveViewportPng(Path.Combine(_reviewDir, name + ".png"));
        ExhibitionSnapshot s = controller.Match.Snapshot;
        _reviewLog.Add(string.Create(CultureInfo.InvariantCulture,
            $"{name}: phase={s.Phase} poss={s.Possession} kick={s.KickingTeam} down={s.DownDistance.Down}&" +
            $"{s.DownDistance.YardsToGain:0.#} los={s.DownDistance.LineOfScrimmageYardsFromOwnGoal:0.#} " +
            $"ko={s.DownDistance.IsKickoff} try={s.DownDistance.IsTryAttempt} off={s.SelectedOffensePlayId} " +
            $"def={s.SelectedDefensePlayId} ret={s.ReturnCall} score={s.Score.HomeScore}-{s.Score.AwayScore} " +
            $"to={s.Score.HomeTimeouts}/{s.Score.AwayTimeouts} live={s.KickLive?.Phase} last={s.LastKick?.ResultKind} tick={s.GameTick.Value} " +
            $"presenting={controller.IsPresentingKickForCheck} liveView={controller.KickPresentationForCheck?.Live} {note}"));
    }

    private async Task RunLive(ExhibitionController controller, double seconds)
    {
        controller.SetProcess(true);
        double end = Time.GetTicksMsec() / 1000.0 + seconds;
        while (Time.GetTicksMsec() / 1000.0 < end)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }

        controller.SetProcess(false);
    }

    private static void Step(ExhibitionController controller, Func<ExhibitionSnapshot, bool> done, int max, string what,
        Action<ExhibitionSnapshot>? act = null)
    {
        for (int i = 0; i < max; i++)
        {
            ExhibitionSnapshot snap = controller.Match.Snapshot;
            if (done(snap))
            {
                return;
            }

            act?.Invoke(snap);
            controller.AdvanceOneAuthoritativeTick();
            // Fast-forwarded ticks render no frames; age HUD banners by the same game time so captures do not show
            // notifications a real player would have seen expire.
            controller.Hud.AdvanceNotificationsForCheck(1.0 / ExhibitionMatch.TickRateHz);
        }

        ExhibitionSnapshot last = controller.Match.Snapshot;
        throw new InvalidOperationException(
            $"Review step '{what}' did not finish (phase={last.Phase}, poss={last.Possession}, down={last.DownDistance.Down}).");
    }

    /// <summary>
    /// Geometric audit: any two visible HUD, caller or meter surfaces whose screen rects intersect. Two-pixel slack
    /// absorbs shadows and rounding.
    /// </summary>
    private static IEnumerable<string> OverlappingSurfaces(ExhibitionController controller)
    {
        var surfaces = controller.Hud.VisibleSurfacesForCheck()
            .Concat(controller.PlayCaller.VisibleSurfacesForCheck())
            .ToList();
        if (controller.KickMeter.IsActive && controller.KickMeter.Visible)
        {
            surfaces.Add(("kick-meter", controller.KickMeter.PanelRectForCheck));
        }

        for (int i = 0; i < surfaces.Count; i++)
        {
            for (int j = i + 1; j < surfaces.Count; j++)
            {
                Rect2 a = surfaces[i].Rect.Grow(-2f);
                Rect2 b = surfaces[j].Rect.Grow(-2f);
                if (a.Intersects(b))
                {
                    yield return $"overlap {surfaces[i].Name}{surfaces[i].Rect}/{surfaces[j].Name}{surfaces[j].Rect}";
                }
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void ResolveToss(ExhibitionController controller, CoinTossChoice choice)
    {
        Step(controller, static s => s.Phase == ExhibitionPhase.CoinToss, 20, "coin toss");
        Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
            tossCall: CoinTossCall.Heads, tossChoice: choice), "coin toss rejected");
        controller.AdvanceOneAuthoritativeTick();
    }

    /// <summary>Kicks the opening kickoff (whoever kicks) and waits for the forced first series.</summary>
    private static void KickOffToFirstSeries(ExhibitionController controller)
    {
        Step(controller, static s => !s.DownDistance.IsKickoff && s.Phase == ExhibitionPhase.PlaySelection, 3000,
            "first series", snap =>
            {
                if (snap.DownDistance.IsKickoff && snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap)
                {
                    controller.TrySubmitGameCommand(snap.KickingTeam ?? snap.Possession, ExhibitionCommandKind.KickIntent,
                        kick: ExhibitionKickMeter.BuildIntent(KickKind.Kickoff, 0.94f, 0f, 0f));
                }
            });
    }

    private static bool Activate(ExhibitionPlayCallerUi caller, string key) =>
        caller.FocusCardByKeyForCheck(key) && caller.ActivateFocusedCardForCheck();

    private static TeamSide Other(TeamSide side) => side == TeamSide.Home ? TeamSide.Away : TeamSide.Home;

    /// <summary>
    /// Calls a return through whichever control the receiver is shown: the pre-snap return strip, or the merged
    /// special-teams caller's return cards (the kick-return sheet a human receiver now gets before the kick).
    /// </summary>
    private static bool ActivateReturnCall(ExhibitionController c, ReturnVariant variant) =>
        c.PlayCaller.ActivateReturnCallControlForCheck(variant) ||
        c.PlayCaller.FocusCardByKeyForCheck("return-" + variant.ToString().ToLowerInvariant()) &&
        c.PlayCaller.ActivateFocusedCardForCheck();

    private async Task CaptureGroupOne()
    {
        // 1. Opening coin toss, human visitor kicks: kickoff call, meter, live kickoff.
        ExhibitionController c = StartReview(ControlMode.Ai, ControlMode.Human, 42);
        Step(c, static s => s.Phase == ExhibitionPhase.CoinToss, 20, "coin toss");
        c.PresentActivePlay(0);
        await Shot("01_coin_toss", c);
        Require(c.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
            tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Kick), "coin toss rejected");
        Step(c, s => s.DownDistance.IsKickoff && s.Phase == ExhibitionPhase.PlaySelection &&
            s.KickingTeam == TeamSide.Away || s.DownDistance.IsKickoff && s.Phase == ExhibitionPhase.PreSnap, 400,
            "human kickoff");
        c.PresentActivePlay(0);
        await Shot("02_kickoff_call", c, $"callerVisible={c.PlayCaller.IsPlayCallerVisible}");
        if (!c.KickMeter.IsActive)
        {
            Require(Activate(c.PlayCaller, "kickoff-standard"), "standard kickoff card did not activate");
        }

        Require(c.KickMeter.IsActive, "kickoff meter did not open");
        c.KickMeter.SetPowerForCheck(0.78f);
        c.PresentActivePlay(0);
        await Shot("03_kickoff_meter_power", c);
        c.KickMeter.SetAimForCheck(0.22f);
        c.PresentActivePlay(0);
        await Shot("03b_kickoff_meter_aim_left", c);
        c.KickMeter.SetAimForCheck(0f);
        c.KickMeter.SetPowerForCheck(0.95f);
        c.KickMeter.ConfirmForCheck();
        c.KickMeter.SetAccuracyForCheck(0.04f);
        c.PresentActivePlay(0);
        await Shot("03c_kickoff_meter_timing", c);
        c.KickMeter.ConfirmForCheck();
        await RunLive(c, 1.3);
        await Shot("04_kickoff_flight", c);
        await RunLive(c, 2.6);
        await Shot("04b_kickoff_return", c);

        // 2. Human receives against an AI kicker: return strip must be reachable and executed.
        c = StartReview(ControlMode.Ai, ControlMode.Human, 43);
        ResolveToss(c, CoinTossChoice.Receive);
        Step(c, static s => s.DownDistance.IsKickoff && s.Phase == ExhibitionPhase.PreSnap, 400, "AI kickoff presnap");
        c.PresentActivePlay(0);
        await Shot("05_kickoff_return_strip", c, $"strip={c.PlayCaller.IsReturnSelectionVisible}");
        Require(ActivateReturnCall(c, ReturnVariant.Left), "kickoff return call control failed");
        c.AdvanceOneAuthoritativeTick();
        c.PresentActivePlay(0);
        await Shot("05b_kickoff_return_called_left", c);

        // 3. Fourth down punt, human vs human: decision, return strip, meter, fair catch, live punt.
        var punt = new DownDistanceState(4, 6, 30, 36, false, 0, false, false);
        c = StartReview(ControlMode.Human, ControlMode.Human, 44, punt);
        ResolveToss(c, CoinTossChoice.Receive);
        KickOffToFirstSeries(c);
        c.PresentActivePlay(0);
        await Shot("06_fourth_down_punt_decision", c, $"strip={c.PlayCaller.IsReturnSelectionVisible}");
        Require(Activate(c.PlayCaller, "fourth-punt"), "punt card did not activate");
        c.AdvanceOneAuthoritativeTick();
        c.PresentActivePlay(0);
        c.AdvanceOneAuthoritativeTick();
        c.PresentActivePlay(0);
        await Shot("07_punt_receiving_view", c,
            $"caller={c.PlayCaller.IsPlayCallerVisible} def={c.Match.Snapshot.SelectedDefensePlayId} strip={c.PlayCaller.IsReturnSelectionVisible}");
        Require(c.Match.Snapshot.SelectedDefensePlayId is not null || c.Match.Snapshot.Phase == ExhibitionPhase.PreSnap,
            "the client must queue the neutral punt-receiving call");

        Step(c, static s => s.Phase == ExhibitionPhase.PreSnap, 120, "punt presnap");
        c.PresentActivePlay(0);
        await Shot("08_punt_meter_with_return_strip", c, $"meter={c.KickMeter.IsActive} strip={c.PlayCaller.IsReturnSelectionVisible}");
        Require(ActivateReturnCall(c, ReturnVariant.FairCatch), "fair catch control failed");
        c.AdvanceOneAuthoritativeTick();
        c.PresentActivePlay(0);
        await Shot("08b_punt_fair_catch_called", c, $"meter={c.KickMeter.IsActive}");
        if (!c.KickMeter.IsActive)
        {
            c.PresentActivePlay(0);
        }

        Require(c.KickMeter.IsActive, "punt meter is not open after the fair-catch call");
        c.KickMeter.SetPowerForCheck(0.9f);
        c.KickMeter.ConfirmForCheck();
        c.KickMeter.SetAccuracyForCheck(0f);
        c.KickMeter.ConfirmForCheck();
        await RunLive(c, 1.6);
        await Shot("09_punt_flight", c);
        await RunLive(c, 3.0);
        await Shot("09b_punt_fair_catch_result", c);

        // 4. Field goal: fourth-down decision, meter, aim guide, live kick.
        var fieldGoal = new DownDistanceState(4, 4, 75, 79, false, 0, false, false);
        c = StartReview(ControlMode.Human, ControlMode.Human, 45, fieldGoal);
        ResolveToss(c, CoinTossChoice.Receive);
        KickOffToFirstSeries(c);
        c.PresentActivePlay(0);
        await Shot("10_fourth_down_fg_decision", c);
        Require(Activate(c.PlayCaller, "fourth-field-goal"), "field goal card did not activate");
        c.AdvanceOneAuthoritativeTick();
        c.AdvanceOneAuthoritativeTick();
        c.PresentActivePlay(0);
        await Shot("10b_fg_defense_caller", c,
            $"header={c.PlayCaller.CallerHeaderForCheck} strip={c.PlayCaller.IsReturnSelectionVisible}");
        Require(Activate(c.PlayCaller, "try-defense-safe"), "field goal safe card did not activate");
        c.AdvanceOneAuthoritativeTick();

        Step(c, static s => s.Phase == ExhibitionPhase.PreSnap, 120, "field goal presnap");
        c.PresentActivePlay(0);
        Require(c.KickMeter.IsActive, "field goal meter is not open");
        c.KickMeter.SetPowerForCheck(0.86f);
        c.PresentActivePlay(0);
        await Shot("11_fg_meter", c);
        c.KickMeter.SetAimForCheck(-0.12f);
        c.PresentActivePlay(0);
        await Shot("11b_fg_meter_aim_right", c);
        c.KickMeter.SetAimForCheck(0f);
        c.KickMeter.SetPowerForCheck(0.95f);
        c.KickMeter.ConfirmForCheck();
        c.KickMeter.SetAccuracyForCheck(0.02f);
        c.KickMeter.ConfirmForCheck();
        await RunLive(c, 1.2);
        await Shot("12_fg_strike", c);
        await RunLive(c, 1.6);
        await Shot("12b_fg_flight", c);
        await RunLive(c, 2.0);
        await Shot("12c_fg_result", c);

        // 5. Kicked try: try choice, PAT block/safe caller, meter, live try.
        var tryAttempt = new DownDistanceState(1, 2, 98, 100, false, 0, true, false);
        c = StartReview(ControlMode.Human, ControlMode.Human, 46, tryAttempt);
        ResolveToss(c, CoinTossChoice.Receive);
        KickOffToFirstSeries(c);
        c.PresentActivePlay(0);
        await Shot("13_try_choice", c);
        Require(Activate(c.PlayCaller, "try-pat"), "PAT card did not activate");
        c.AdvanceOneAuthoritativeTick();
        c.PresentActivePlay(0);
        await Shot("14_pat_defense_block_safe", c, $"caller={c.PlayCaller.IsPlayCallerVisible}");
        bool blockActivated = Activate(c.PlayCaller, "try-defense-block");
        c.AdvanceOneAuthoritativeTick();
        c.PresentActivePlay(0);
        await Shot("15_pat_meter", c, $"block={blockActivated} meter={c.KickMeter.IsActive}");
        if (c.KickMeter.IsActive)
        {
            c.KickMeter.SetPowerForCheck(0.9f);
            c.KickMeter.ConfirmForCheck();
            c.KickMeter.SetAccuracyForCheck(0f);
            c.KickMeter.ConfirmForCheck();
            await RunLive(c, 1.5);
            await Shot("16_pat_live", c);
            await RunLive(c, 2.0);
            await Shot("16b_pat_result", c);
        }

        // 6. Safety -> trailing free kick: onside call, onside alignment, first touch.
        var backedUp = new DownDistanceState(1, 10, 1, 11, false, 0, false, false);
        c = StartReview(ControlMode.Human, ControlMode.Human, 47, backedUp);
        ResolveToss(c, CoinTossChoice.Receive);
        KickOffToFirstSeries(c);
        TeamSide offense = c.Match.Snapshot.Possession;
        Require(c.TrySubmitGameCommand(offense, ExhibitionCommandKind.SelectOffensePlay, playId: "shotgun-verticals"),
            "backed-up play rejected");
        c.AdvanceOneAuthoritativeTick();
        Require(c.TrySubmitGameCommand(Other(offense), ExhibitionCommandKind.SelectDefensePlay, playId: "cover1-blitz"),
            "backed-up defense rejected");
        Step(c, static s => s.Phase == ExhibitionPhase.PreSnap, 120, "backed-up presnap");
        Require(c.TrySubmitGameCommand(offense, ExhibitionCommandKind.Snap), "backed-up snap rejected");
        Step(c, static s => s.DownDistance.IsKickoff && s.Phase == ExhibitionPhase.PlaySelection, 6000,
            "safety free kick", snap =>
            {
                if (snap.Phase == ExhibitionPhase.PenaltyEnforcement && !snap.PendingPenalties.IsDefaultOrEmpty)
                {
                    c.TrySubmitGameCommand(Other(snap.PendingPenalties[0].OffendingTeam), ExhibitionCommandKind.AcceptPenalty);
                }
                else if (snap.Phase is ExhibitionPhase.BetweenPlays or ExhibitionPhase.DeadBall)
                {
                    c.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.AdvancePhase);
                }
                else if (snap.Phase == ExhibitionPhase.PlaySelection && !snap.DownDistance.IsKickoff)
                {
                    throw new InvalidOperationException(
                        $"The backed-up play did not produce a safety (score {snap.Score.HomeScore}-{snap.Score.AwayScore}).");
                }
            });
        c.PresentActivePlay(0);
        await Shot("17_onside_call_after_safety", c);
        Require(Activate(c.PlayCaller, "kickoff-onside"), "onside card did not activate for the trailing kicker");
        Require(c.KickMeter.IsActive && c.KickMeter.ActiveKind == KickKind.OnsideKick, "onside meter did not open");
        c.KickMeter.SetPowerForCheck(0.7f);
        c.PresentActivePlay(0);
        await Shot("18_onside_meter", c);
        c.KickMeter.ConfirmForCheck();
        c.KickMeter.SetAccuracyForCheck(0f);
        c.KickMeter.ConfirmForCheck();
        await RunLive(c, 0.35);
        await Shot("19_onside_alignment_strike", c);
        await RunLive(c, 1.1);
        await Shot("19b_onside_bounce", c);
        await RunLive(c, 2.4);
        await Shot("19c_onside_result", c);

        // 7. Victory formation kneel.
        var kneel = new DownDistanceState(1, 10, 40, 50, false, 0, false, false);
        c = StartReview(ControlMode.Human, ControlMode.Ai, 48, kneel);
        ResolveToss(c, CoinTossChoice.Kick);
        KickOffToFirstSeries(c);
        Require(c.Match.Snapshot.Possession == TeamSide.Home, "kneel fixture needs the human home offense");
        Require(c.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.SelectOffensePlay, playId: "qb-kneel"),
            "qb-kneel rejected");
        Step(c, static s => s.Phase == ExhibitionPhase.PreSnap && s.SelectedDefensePlayId is not null, 240, "kneel presnap");
        c.PresentActivePlay(0.5);
        await Shot("20_victory_formation", c);
        Require(c.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.Snap), "kneel snap rejected");
        await RunLive(c, 0.45);
        await Shot("21_kneel_down", c);
        await RunLive(c, 0.8);
        await Shot("21b_kneel_whistle", c);
    }

    private async Task CaptureGroupTwo()
    {
        ExhibitionPlayCallerUi.ResetSharedPreferencesForCheck();

        // 1. Human (visitor) offense vs AI: suggestions, Packages, favorite toggle, Favorites tab.
        ExhibitionController c = StartReview(ControlMode.Ai, ControlMode.Human, 52);
        ResolveToss(c, CoinTossChoice.Receive);
        KickOffToFirstSeries(c);
        c.PresentActivePlay(0);
        await Shot("01_offense_caller_suggestions", c,
            $"timeout={c.PlayCaller.IsTimeoutControlVisibleForCheck}");
        c.PlayCaller.SelectCategoryForCheck(PlayCallerCategory.Package);
        await Shot("02_offense_packages", c);
        Require(c.PlayCaller.FocusCardByKeyForCheck("shotgun-slants"), "shotgun-slants must be in Packages/All");
        c.PlayCaller.HandleInputForCheck(new InputEventKey { PhysicalKeycode = Key.F, Pressed = true });
        await Shot("03_favorite_toggled", c);
        c.PlayCaller.SelectCategoryForCheck(PlayCallerCategory.Favorites);
        await Shot("04_favorites_tab", c);

        // 2. Flip: select the play, flip pre-snap, then compare art with the executed routes after the snap.
        Require(Activate(c.PlayCaller, "shotgun-slants"), "shotgun-slants did not activate from Favorites");
        Step(c, static s => s.Phase == ExhibitionPhase.PreSnap, 240, "scrimmage presnap");
        c.PresentActivePlay(0);
        await Shot("05_presnap_unflipped", c, $"timeout={c.PlayCaller.IsPreSnapTimeoutControlVisibleForCheck}");
        Require(c.PlayCaller.ActivateFlipControlForCheck(), "flip control did not activate");
        c.AdvanceOneAuthoritativeTick();
        c.PresentActivePlay(0);
        await Shot("06_presnap_flipped", c, $"flip={c.Match.Snapshot.OffenseFlip is not null}");
        Require(c.TrySubmitGameCommand(c.Match.Snapshot.Possession, ExhibitionCommandKind.Snap), "snap rejected");
        await RunLive(c, 1.1);
        await Shot("07_flipped_routes_live", c);
        Step(c, static s => s.Phase == ExhibitionPhase.PlaySelection && !s.DownDistance.IsKickoff, 1200,
            "next play selection");
        c.PresentActivePlay(0);
        await Shot("08_next_caller_after_flip", c, $"flip={c.Match.Snapshot.OffenseFlip is not null}");

        // 3. Timeout from the caller: count drops, banner, caller state after.
        int before = c.Match.Snapshot.Score.AwayTimeouts;
        c.PlayCaller.HandleInputForCheck(new InputEventKey { PhysicalKeycode = Key.T, Pressed = true });
        c.AdvanceOneAuthoritativeTick();
        c.PresentActivePlay(0);
        await Shot("09_timeout_called", c, $"timeouts {before}->{c.Match.Snapshot.Score.AwayTimeouts}");

        // 4. Rematch: a fresh controller and caller still show the favorite.
        c = StartReview(ControlMode.Ai, ControlMode.Human, 53);
        ResolveToss(c, CoinTossChoice.Receive);
        KickOffToFirstSeries(c);
        c.PresentActivePlay(0);
        c.PlayCaller.SelectCategoryForCheck(PlayCallerCategory.Favorites);
        await Shot("10_favorites_after_rematch", c);

        // 5. Defense caller (human defense vs AI offense): Packages and timeout.
        c = StartReview(ControlMode.Ai, ControlMode.Human, 54);
        ResolveToss(c, CoinTossChoice.Kick);
        KickOffToFirstSeries(c);
        Step(c, static s => s.SelectedOffensePlayId is not null || s.Phase != ExhibitionPhase.PlaySelection, 600,
            "AI offense call");
        c.PresentActivePlay(0);
        await Shot("11_defense_caller", c, $"timeout={c.PlayCaller.IsTimeoutControlVisibleForCheck}");
        c.PlayCaller.SelectCategoryForCheck(PlayCallerCategory.Package);
        await Shot("12_defense_packages", c);
    }

    private bool _closeUps;

    /// <summary>
    /// Group 5: player close-ups at the first scrimmage pre-snap. A temporary camera frames individual rigs from
    /// the front, back and three-quarter so model, uniform and printed-number detail can be reviewed.
    /// </summary>
    private async Task CaptureCloseUps(ExhibitionController c)
    {
        Camera3D? previous = GetViewport().GetCamera3D();
        var camera = new Camera3D { Name = "ReviewCloseUpCamera", Fov = 34f, Near = 0.05f, Far = 400f };
        c.AddChild(camera);
        camera.MakeCurrent();
        var hud = c.FindChildren("*", "CanvasLayer", owned: false).OfType<CanvasLayer>().ToList();
        foreach (CanvasLayer layer in hud)
        {
            layer.Visible = false;
        }

        List<Node3D> rigs = c.FindChildren("*", "Skeleton3D", owned: false).OfType<Skeleton3D>()
            .Select(static skeleton => (Node3D)skeleton.GetParent())
            .Where(static node => node.IsVisibleInTree())
            .OrderBy(static node => node.GlobalPosition.X).ThenBy(static node => node.GlobalPosition.Z).ToList();
        Vector3 center = rigs.Aggregate(Vector3.Zero, static (sum, node) => sum + node.GlobalPosition) /
                         Math.Max(1, rigs.Count);
        // Nearest rigs to the line of scrimmage (linemen) and the deepest (backs) give mixed builds.
        var picks = rigs.OrderBy(node => node.GlobalPosition.DistanceTo(center)).Take(3)
            .Concat(rigs.OrderByDescending(node => node.GlobalPosition.DistanceTo(center)).Take(1)).ToList();
        int index = 0;
        foreach (Node3D rig in picks)
        {
            Vector3 position = rig.GlobalPosition;
            Vector3 facing = rig.GlobalBasis.Z.Normalized();
            Vector3 side = facing.Cross(Vector3.Up).Normalized();
            foreach ((string view, Vector3 offset) in new[]
                     {
                         ("front", facing * 3.0f), ("back", -facing * 3.0f),
                         ("three-quarter", (facing + side).Normalized() * 3.0f)
                     })
            {
                camera.LookAtFromPosition(position + offset + Vector3.Up * 1.45f, position + Vector3.Up * 1.05f,
                    Vector3.Up);
                await WaitFramesAsync(3);
                SaveViewportPng(Path.Combine(_reviewDir, $"closeup_{index:00}_{rig.Name}_{view}.png"));
                _reviewLog.Add($"closeup_{index:00}_{rig.Name}_{view}");
            }

            index++;
        }

        foreach (CanvasLayer layer in hud)
        {
            layer.Visible = true;
        }

        previous?.MakeCurrent();
        camera.QueueFree();
    }

    /// <summary>
    /// Group 6: special-teams close-ups from an AI-vs-AI game on the production live-kick path, played in real time so
    /// the rigs animate as a player sees them (dead time runs fast-forward). For the first kickoff, punt and place kick
    /// it pauses the game and frames the kicker from his kicking side at the backswing, the strike and the
    /// follow-through, the holder with the ball down, and the returner settling under the ball.
    /// </summary>
    private async Task CaptureSpecialTeams()
    {
        ExhibitionController c = StartReview(ControlMode.Ai, ControlMode.Ai, 42, quarterSeconds: 300);
        var camera = new Camera3D { Name = "ReviewSpecialTeamsCamera", Fov = 38f, Near = 0.05f, Far = 400f };
        c.AddChild(camera);
        var done = new HashSet<string>(StringComparer.Ordinal);
        string[] wanted = ["Kickoff", "Punt", "Place"];
        c.SetProcess(true);
        try
        {
            for (int frame = 0; frame < 400_000 && !wanted.All(done.Contains); frame++)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                ExhibitionSnapshot snap = c.Match.Snapshot;
                if (snap.Phase == ExhibitionPhase.Final)
                {
                    break;
                }

                if (snap.KickLive is not { Kind: { } kind } live)
                {
                    Engine.TimeScale = 6;
                    continue;
                }

                Engine.TimeScale = 1;
                string group = kind is KickKind.FieldGoal or KickKind.ExtraPoint ? "Place" : kind.ToString();
                if (done.Contains(group))
                {
                    continue;
                }

                int strike = OpenGridiron.Simulation.Kicking.LiveKickPlay.ScheduledStrikeTick(kind, skilled: true);
                int ticks = live.ElapsedTicks;
                int dir = c.KickPresentationForCheck?.KickDirection ?? 1;
                var aim = new Vector3(dir, 0, 0);
                Vector3 right = aim.Cross(Vector3.Up).Normalized();
                string key = group.ToLowerInvariant();
                ContactActor? kicker = live.Operation is { } plan ? c.ActivePlayActorsForCheck.GetValueOrDefault(plan.Kicker) : null;
                if (ticks % 20 == 0 && ticks <= 440 && done.Add($"{group}-game-{ticks}"))
                {
                    // As the player sees it, menus and all: the frame that is already up.
                    SaveViewportPng(Path.Combine(_reviewDir, $"game_{key}_{ticks:000}.png"));
                }

                foreach ((int at, string beat) in new[] { (strike - 8, "backswing"), (strike, "strike"), (strike + 8, "follow") })
                {
                    if (kicker is not null && ticks >= at && done.Add($"{group}-{beat}"))
                    {
                        Vector3 position = kicker.Root.GlobalPosition;
                        c.SetPausedForCheck(true);
                        await Frame(c, camera, $"st_{key}_{beat}_side", position + right * 3.4f + Vector3.Up * 0.9f,
                            position + Vector3.Up * 0.65f + aim * 0.3f, $"tick={ticks}");
                        await Frame(c, camera, $"st_{key}_{beat}_front",
                            position + aim * 3.2f - right * 2.2f + Vector3.Up * 1.1f, position + Vector3.Up * 0.7f, $"tick={ticks}");
                        c.SetPausedForCheck(false);
                    }
                }

                if (group == "Place" && ticks >= 60 && done.Add("Place-hold"))
                {
                    Vector3 ball = c.KickPresentationForCheck!.BallPositionForCheck;
                    c.SetPausedForCheck(true);
                    await Frame(c, camera, "st_place_hold_left", ball - right * 2.0f + Vector3.Up * 0.7f - aim * 0.4f,
                        ball + Vector3.Up * 0.25f, $"tick={ticks}");
                    await Frame(c, camera, "st_place_hold_front", ball + aim * 2.4f + Vector3.Up * 0.8f,
                        ball + Vector3.Up * 0.3f, $"tick={ticks}");
                    c.SetPausedForCheck(false);
                }

                if (group != "Place" && live.Ball.InFlight && live.Ball.Carrier is null && live.Ball.PositionMeters.Z < 3.0f &&
                    live.Ball.VelocityMetersPerSecond.Z < 0 && live.ControlledPlayer is { } returnerEntity &&
                    live.Players.Players.FirstOrDefault(player => player.EntityId == returnerEntity) is { } returner &&
                    c.ActivePlayActorsForCheck.TryGetValue(returner.PlayerId, out ContactActor? catcher) &&
                    done.Add(group + "-returner"))
                {
                    Vector3 position = catcher.Root.GlobalPosition;
                    Vector3 toBall = (PracticeField.Point(live.Ball.PositionMeters) - position) with { Y = 0 };
                    float facing = new Vector3(MathF.Cos((float)returner.HeadingRadians), 0,
                        -MathF.Sin((float)returner.HeadingRadians)).Dot(toBall.Normalized());
                    string note = string.Create(CultureInfo.InvariantCulture, $"tick={ticks} facingDotBall={facing:F2}");
                    c.SetPausedForCheck(true);
                    await Frame(c, camera, $"st_{key}_returner_side", position + right * 4.5f + Vector3.Up * 1.2f,
                        position + Vector3.Up * 1.0f, note);
                    await Frame(c, camera, $"st_{key}_returner_behind", position + aim * 4.0f + Vector3.Up * 1.6f,
                        position + Vector3.Up * 1.0f, note);
                    c.SetPausedForCheck(false);
                }

                if (done.Contains($"{group}-follow") && (group == "Place" || done.Contains(group + "-returner")))
                {
                    done.Add(group);
                }
            }
        }
        finally
        {
            Engine.TimeScale = 1;
            c.SetProcess(false);
            camera.QueueFree();
        }

        Require(wanted.All(done.Contains), $"Special-teams capture saw only: {string.Join(",", done)}");
    }

    private async Task Frame(ExhibitionController c, Camera3D camera, string name, Vector3 from, Vector3 to,
        string note = "")
    {
        Camera3D? previous = GetViewport().GetCamera3D();
        var hud = c.FindChildren("*", "CanvasLayer", owned: false).OfType<CanvasLayer>().Where(static l => l.Visible).ToList();
        foreach (CanvasLayer layer in hud)
        {
            layer.Visible = false;
        }

        camera.LookAtFromPosition(from, to, Vector3.Up);
        camera.MakeCurrent();
        await WaitFramesAsync(3);
        SaveViewportPng(Path.Combine(_reviewDir, name + ".png"));
        _reviewLog.Add($"{name} {note}");
        foreach (CanvasLayer layer in hud)
        {
            layer.Visible = true;
        }

        previous?.MakeCurrent();
    }

    private async Task CaptureGroupThree()
    {
        await PlayFullGame("hva", ControlMode.Ai, ControlMode.Human, 61);
        await PlayFullGame("hvh", ControlMode.Human, ControlMode.Human, 62);
    }

    /// <summary>
    /// Drives a short full game through the production UI (caller cards, kick meter, pre-snap snap, penalty and
    /// halftime commands), captures the first frame of every situation, and audits every UI state change for
    /// overlays that are stacked or visible outside their phase.
    /// </summary>
    private async Task PlayFullGame(string tag, ControlMode home, ControlMode away, ulong seed)
    {
        ExhibitionController c = StartReview(home, away, seed, quarterSeconds: 120);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string lastState = string.Empty;
        int lastActionTick = -1000;
        int audits = 0;
        int shots = 0;
        (int Home, int Away) score = (0, 0);
        bool HumanSide(TeamSide side) => (side == TeamSide.Home ? home : away) == ControlMode.Human;

        for (int tick = 0; tick < 240_000; tick++)
        {
            ExhibitionSnapshot s = c.Match.Snapshot;
            ExhibitionPlayCallerUi ui = c.PlayCaller;
            string kind = s.DownDistance.IsKickoff ? "kickoff" : s.DownDistance.IsTryAttempt ? "try"
                : s.DownDistance.Down == 4 ? "fourth" : "scrimmage";
            string side = HumanSide(s.Possession) && HumanSide(Other(s.Possession)) ? "both"
                : HumanSide(s.Possession) ? "humanOffense" : "humanDefense";
            string overlays = string.Create(CultureInfo.InvariantCulture,
                $"caller={ui.IsPlayCallerVisible} presnap={ui.IsPreSnapBarVisible} strip={ui.IsReturnSelectionVisible} " +
                $"meter={c.KickMeter.IsActive} pen={c.Hud.IsPenaltyPromptVisible} half={c.Hud.IsHalftimeVisible} " +
                $"post={c.Hud.IsPostgameVisible} toss={c.Hud.IsCoinTossVisible} banner={c.Hud.BannerVisible} " +
                $"ticker={c.Hud.IsMatchStatsVisible} prev={ui.IsPreviousMatchupVisible}");
            string state = $"{s.Phase}|{kind}|{s.Possession}|{overlays}";
            if (state != lastState)
            {
                lastState = state;
                var problems = new List<string>();
                if (ui.IsPlayCallerVisible && s.Phase != ExhibitionPhase.PlaySelection) problems.Add("caller outside PlaySelection");
                if (ui.IsPreSnapBarVisible && s.Phase != ExhibitionPhase.PreSnap) problems.Add("presnap bar outside PreSnap");
                if (ui.IsPlayCallerVisible && ui.IsPreSnapBarVisible) problems.Add("caller and presnap bar together");
                if (ui.IsReturnSelectionVisible && s.Phase is not (ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap))
                    problems.Add("return strip outside a kick window");
                if (c.KickMeter.IsActive && s.Phase is not (ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap))
                    problems.Add("kick meter outside selection/presnap");
                int modals = new[] { ui.IsPlayCallerVisible, c.KickMeter.IsActive, c.Hud.IsPenaltyPromptVisible,
                    c.Hud.IsHalftimeVisible, c.Hud.IsPostgameVisible, c.Hud.IsCoinTossVisible }.Count(static v => v);
                if (modals > 1) problems.Add($"{modals} modal surfaces stacked");
                // Measure after a layout pass; rects read in the same tick as a visibility change are stale.
                await WaitFramesAsync(2);
                problems.AddRange(OverlappingSurfaces(c));
                if (problems.Count > 0 && audits < 12)
                {
                    audits++;
                    await Shot($"{tag}_audit_{audits:00}", c, "AUDIT: " + string.Join("; ", problems) + " | " + overlays);
                }

                string category = $"{s.Phase}|{kind}|{side}";
                if (seen.Add(category) && shots < 40)
                {
                    shots++;
                    c.PresentActivePlay(0);
                    await Shot($"{tag}_{shots:00}_{s.Phase}_{kind}_{side}".ToLowerInvariant(), c, overlays);
                    if (_closeUps && s.Phase == ExhibitionPhase.PreSnap && kind == "scrimmage")
                    {
                        await CaptureCloseUps(c);
                        return;
                    }
                }
            }

            if ((s.Score.HomeScore, s.Score.AwayScore) != score)
            {
                score = (s.Score.HomeScore, s.Score.AwayScore);
                c.PresentActivePlay(0);
                await Shot($"{tag}_score_{score.Home}-{score.Away}", c);
            }

            if (s.Phase == ExhibitionPhase.Final)
            {
                c.PresentActivePlay(0);
                await Shot($"{tag}_final_postgame", c, overlays);
                c.PerformRematchForCheck();
                for (int i = 0; i < 30; i++)
                {
                    c.AdvanceOneAuthoritativeTick();
                    c.Hud.AdvanceNotificationsForCheck(1.0 / ExhibitionMatch.TickRateHz);
                }

                ExhibitionSnapshot r = c.Match.Snapshot;
                c.PresentActivePlay(0);
                await Shot($"{tag}_rematch_reset", c, string.Create(CultureInfo.InvariantCulture,
                    $"post={c.Hud.IsPostgameVisible} caller={ui.IsPlayCallerVisible} meter={c.KickMeter.IsActive} " +
                    $"strip={ui.IsReturnSelectionVisible} score={r.Score.HomeScore}-{r.Score.AwayScore} " +
                    $"to={r.Score.HomeTimeouts}/{r.Score.AwayTimeouts} q={r.GameClock.Quarter}"));
                return;
            }

            // Human actions at a human-like cadence (every half second of game time).
            int now = (int)s.GameTick.Value;
            if (now - lastActionTick >= 30)
            {
                bool acted = true;
                if (s.Phase is ExhibitionPhase.CoinToss or ExhibitionPhase.OvertimeCoinToss && HumanSide(TeamSide.Away))
                {
                    c.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                        tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive);
                }
                else if (s.Phase == ExhibitionPhase.Halftime)
                {
                    c.TrySubmitGameCommand(HumanSide(TeamSide.Home) ? TeamSide.Home : TeamSide.Away,
                        ExhibitionCommandKind.AdvancePhase);
                }
                else if (s.Phase == ExhibitionPhase.PenaltyEnforcement && !s.PendingPenalties.IsDefaultOrEmpty &&
                         HumanSide(Other(s.PendingPenalties[0].OffendingTeam)))
                {
                    c.TrySubmitGameCommand(Other(s.PendingPenalties[0].OffendingTeam), ExhibitionCommandKind.AcceptPenalty);
                }
                else if (c.KickMeter.IsActive)
                {
                    c.KickMeter.SetPowerForCheck(0.9f);
                    c.KickMeter.ConfirmForCheck();
                    c.KickMeter.SetAccuracyForCheck(0f);
                    c.KickMeter.ConfirmForCheck();
                }
                else if (ui.IsPlayCallerVisible)
                {
                    ui.ActivateFocusedCardForCheck();
                }
                else if (ui.IsPreSnapBarVisible && s.Phase == ExhibitionPhase.PreSnap && HumanSide(s.Possession) &&
                         !s.DownDistance.IsKickoff)
                {
                    c.TrySubmitGameCommand(s.Possession, ExhibitionCommandKind.Snap);
                }
                else
                {
                    acted = false;
                }

                if (acted)
                {
                    lastActionTick = now;
                }
            }

            c.AdvanceOneAuthoritativeTick();
            c.Hud.AdvanceNotificationsForCheck(1.0 / ExhibitionMatch.TickRateHz);
        }

        throw new InvalidOperationException($"{tag}: the full game did not reach Final.");
    }

    /// <summary>Fixed review fixture: teams, seed and quarter length never change so every capture is comparable.</summary>
    internal const ulong ReviewMovieSeed = 42;

    /// <summary>
    /// Movie Maker review (<c>--review-movie &lt;dir&gt; [--review-frames N]</c>, default 7200 frames = 4 minutes at
    /// 30 fps). Runs the production exhibition AI vs AI on the fixed fixture, lets the controller's own
    /// <c>_Process</c> loop play it, then writes <c>capture-log.txt</c> (final snapshot, box score, result cues and a
    /// SHA-256 over them). Under <c>--fixed-fps</c> every frame has the same delta, so two runs match exactly.
    /// </summary>
    private async void RunReviewMovieCapture(string outputDir, string frames)
    {
        try
        {
            if (!int.TryParse(frames, NumberStyles.Integer, CultureInfo.InvariantCulture, out int target) ||
                target is < 1 or > 1_000_000)
            {
                throw new ArgumentException($"--review-frames must be 1..1000000, got '{frames}'.");
            }

            Directory.CreateDirectory(outputDir);
            TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
            TeamDefinition home = catalog.Teams[1];
            TeamDefinition away = catalog.Teams[0];
            var config = new ExhibitionConfig(home.Id, away.Id, ControlMode.Ai, ControlMode.Ai,
                RulesetCatalog.Pro2025, ReviewMovieSeed, 300, OvertimeEnabled: false);
            StartExhibition(config, GameplayFeelConfig.Default);
            ExhibitionController controller = _exhibition!;

            for (int frame = 0; frame < target; frame++)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            }

            ExhibitionSnapshot s = controller.Match.Snapshot;
            var body = new StringBuilder();
            body.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"fixture home={home.Id} away={away.Id} seed={ReviewMovieSeed} quarter=300 frames={target}"));
            body.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"final phase={s.Phase} play={s.PlayNumber} tick={s.GameTick.Value} score={s.Score.HomeScore}-{s.Score.AwayScore}"));
            body.AppendLine(GameReportExporter.FormatSummaryText(controller.Stats.BuildBoxScore(), s, home, away));
            foreach (ExhibitionResultCue cue in controller.ResultCueHistoryForCheck)
            {
                body.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"cue play={cue.PlayNumber} {cue.Category} | {cue.Title} | {cue.Detail}"));
            }

            string text = body.ToString();
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
            File.WriteAllText(Path.Combine(outputDir, "capture-log.txt"),
                text + "sha256=" + hash + System.Environment.NewLine + DescribeLookSettings());
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_REVIEW_MOVIE_OK frames={target} play={s.PlayNumber} score={s.Score.HomeScore}-{s.Score.AwayScore} sha256={hash}"));
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    /// <summary>Reads the live environment so a capture proves which M7 grade and quality settings were active.</summary>
    private string DescribeLookSettings()
    {
        var look = new StringBuilder();
        Viewport viewport = GetViewport();
        look.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"look movie_feature={OS.HasFeature("movie")} renderer={RenderingServer.GetCurrentRenderingMethod()} " +
            $"driver={RenderingServer.GetCurrentRenderingDriverName()} size={viewport.GetVisibleRect().Size} " +
            $"msaa3d={viewport.Msaa3D} screen_space_aa={viewport.ScreenSpaceAA}"));
        foreach (Node node in GetTree().Root.FindChildren("*", "WorldEnvironment", owned: false))
        {
            if (node is WorldEnvironment { Environment: { } env })
            {
                look.AppendLine(string.Create(CultureInfo.InvariantCulture,
                    $"look env={node.Name} tonemap={env.TonemapMode} exposure={env.TonemapExposure:0.##} " +
                    $"ssao={env.SsaoEnabled} ssil={env.SsilEnabled} glow={env.GlowEnabled} " +
                    $"adjust={env.AdjustmentEnabled} sat={env.AdjustmentSaturation:0.##} contrast={env.AdjustmentContrast:0.##}"));
            }
        }

        if (viewport.FindWorld3D()?.Environment is { } active)
        {
            look.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"look effective_world_env tonemap={active.TonemapMode} ssao={active.SsaoEnabled} ssil={active.SsilEnabled} glow={active.GlowEnabled} adjust={active.AdjustmentEnabled}"));
        }

        foreach (Node node in GetTree().Root.FindChildren(StadiumPresentation.VignetteName, "CanvasLayer", owned: false))
        {
            look.AppendLine(string.Create(CultureInfo.InvariantCulture, $"look vignette={node.Name} visible={((CanvasLayer)node).Visible}"));
        }

        return look.ToString();
    }

    /// <summary>
    /// Group 8: the seeded AI punt from the after-play check (fourth and 10 at the 30), played in real time and shot on
    /// the game camera every fifth of a second from the return's whistle to the next snap, written as frames and a
    /// contact sheet: the pile gets up, both units jog to their huddles, the ball goes to the spot and the camera glides.
    /// </summary>
    private async Task CapturePuntReturnToSnap()
    {
        ExhibitionController c = StartReview(ControlMode.Ai, ControlMode.Ai, 42,
            new DownDistanceState(4, 10, 30, 40, false, 0, false, false));
        Step(c, static s => s.DownDistance.Down == 4 && !s.DownDistance.IsKickoff && s.Phase == ExhibitionPhase.PlaySelection,
            20_000, "forced punt down");
        var shots = new List<Image>();
        bool whistled = false;
        c.SetProcess(true);
        try
        {
            for (int frame = 0; frame < 20_000; frame++)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                ExhibitionSnapshot s = c.Match.Snapshot;
                whistled |= s.KickLive?.Outcome is not null;
                if (!whistled)
                {
                    continue;
                }

                bool snapped = s.Phase == ExhibitionPhase.LivePlay && s.KickLive is null && s.ActivePlaySnapshot is not null;
                if (frame % 12 == 0 || snapped)
                {
                    Image image = GetViewport().GetTexture().GetImage();
                    string name = $"pr_{shots.Count:00}";
                    image.SavePng(Path.Combine(_reviewDir, name + ".png"));
                    shots.Add(image);
                    _reviewLog.Add(string.Create(CultureInfo.InvariantCulture,
                        $"{name}: phase={s.Phase} afterPlay={c.AfterPlayForCheck is not null} gather={c.IsHuddleGatherForCheck} " +
                        $"grounded={c.ActivePlayActorsForCheck.Values.Count(static a => a.OnGround)} ball={c.BallVisualPositionForCheck}"));
                }

                if (snapped)
                {
                    break;
                }
            }
        }
        finally
        {
            c.SetProcess(false);
        }

        Require(whistled && shots.Count > 4, $"The punt return must be captured through the next snap ({shots.Count} frames).");
        LocomotionReview.SaveSheet(shots, Path.Combine(_reviewDir, "pr_sheet.png"));
    }

    /// <summary>Ruleset progression, except the first drive after the opening kickoff starts at the forced down.</summary>
    internal sealed class ReviewForcedSeries(RulesetDefinition rules, DownDistanceState forced) : IGameProgression
    {
        private readonly ExhibitionGameProgression _baseline = new(rules, ExhibitionMatch.TickRateHz);
        private int _calls;

        public GameClockState TickClock(GameClockState clock) => _baseline.TickClock(clock);

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign)
        {
            DownDistanceState series = _baseline.StartSeries(yardsFromOwnGoal, attackSign);
            return ++_calls == 3 ? forced with { AttackSign = attackSign } : series;
        }

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _baseline.NextDown(previous, ruling);
    }

    /// <summary>Group 9: follow the opening kickoff returner from the descending kick through the whistle.</summary>
    private async Task CaptureKickoffReturn()
    {
        ExhibitionController controller = StartReview(ControlMode.Ai, ControlMode.Ai, 42);
        var camera = new Camera3D
        {
            Name = "ReviewReturnerCamera", Fov = 32, Near = 0.05f, Far = 400f,
            PhysicsInterpolationMode = PhysicsInterpolationModeEnum.Off
        };
        controller.AddChild(camera);
        bool front = OS.GetCmdlineUserArgs().Contains("front", StringComparer.Ordinal);
        var shots = new List<Image>();
        ContactActor? returner = null;
        int lastTick = -1;
        bool fielded = false;
        int? whistleFrame = null;
        controller.SetProcess(true);
        try
        {
            for (int frame = 0; frame < 3600 && (whistleFrame is null || frame <= whistleFrame + 30); frame++)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                ExhibitionSnapshot snapshot = controller.Match.Snapshot;
                KickLiveSnapshot? kick = snapshot.KickLive;
                if (whistleFrame is null && kick?.Kind != KickKind.Kickoff)
                {
                    continue;
                }

                returner ??= controller.ActivePlayActorsForCheck.Values.SingleOrDefault(actor => actor.RoleLabel == "KR");
                if (returner is null || !GodotObject.IsInstanceValid(returner.Root) || !returner.Root.IsInsideTree())
                {
                    continue;
                }

                int tick = kick?.ElapsedTicks ?? lastTick;
                bool justFielded = !fielded && kick?.Ball.Carrier is not null;
                bool whistle = whistleFrame is null && kick?.Outcome is not null;
                if (whistleFrame is { } whistleAt)
                {
                    if ((frame - whistleAt) % 6 != 0)
                    {
                        continue;
                    }
                }
                else if (!whistle && !justFielded &&
                    (!fielded && !(kick!.Ball.VelocityMetersPerSecond.Z < 0 && kick.Ball.PositionMeters.Z < 5f) ||
                     lastTick >= 0 && tick - lastTick < 6))
                {
                    continue;
                }

                fielded |= justFielded;
                lastTick = tick;
                if (whistle)
                {
                    whistleFrame = frame;
                }
                else if (justFielded)
                {
                    Require(LocomotionPlayback.IsLocomotion(returner.PlayingClip),
                        $"Upright fielding must preserve locomotion playback, got {returner.PlayingClip}.");
                }

                // The live kick sets its broadcast camera during processing; override it only for this draw.
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePreDraw);
                Basis facing = returner.Root.GlobalBasis.Orthonormalized();
                Vector3 root = returner.Root.GlobalPosition;
                Vector3 eye = root - facing.X * (front ? 0.9f : 4.1f) + facing.Z * (front ? 4.2f : 1.05f) +
                    Vector3.Up * 1.45f;
                Camera3D? previous = GetViewport().GetCamera3D();
                camera.LookAtFromPosition(eye, root + Vector3.Up * 0.98f, Vector3.Up);
                camera.ResetPhysicsInterpolation();
                camera.MakeCurrent();
                if (shots.Count == 0)
                {
                    // Let the renderer pick up the new camera's first transform before reading its viewport.
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePreDraw);
                    camera.MakeCurrent();
                }

                // Finish the current frame with the same controller and skeleton updates as ordinary gameplay.
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                string stage = whistle ? "whistle" : whistleFrame.HasValue ? "finish" :
                    justFielded ? "fielded" : fielded ? "return" : "approach";
                Image image = GetViewport().GetTexture().GetImage();
                image.SavePng(Path.Combine(_reviewDir, $"{shots.Count:00}_{stage}_{tick:000}.png"));
                shots.Add(image);
                _reviewLog.Add($"{stage} tick={tick} clip={returner.PlayingClip} phase={kick?.Phase.ToString() ?? snapshot.Phase.ToString()}");
                previous?.MakeCurrent();
            }
        }
        finally
        {
            controller.SetProcess(false);
            camera.QueueFree();
        }

        Require(fielded && whistleFrame.HasValue && shots.Count >= 5, "The kickoff capture must show fielding, carry and whistle.");
        LocomotionReview.SaveSheet(shots, Path.Combine(_reviewDir, "kickoff_sheet.png"));
    }

    /// <summary>
    /// Group 7: ball carriers from an AI-vs-AI game in real time (dead time fast-forwards). For the first two live
    /// kick returns and the first two scrimmage carries it frames the carrier from his carrying side every 0.1 s
    /// for a second and writes a contact sheet of each, and checks the drawn football stays in front of him at
    /// chest height instead of at the authority's body-centre carry point.
    /// </summary>
    private async Task CaptureBallCarriers()
    {
        ExhibitionController c = StartReview(ControlMode.Ai, ControlMode.Ai, 42, quarterSeconds: 300);
        var camera = new Camera3D { Name = "ReviewCarrierCamera", Fov = 34f, Near = 0.05f, Far = 400f };
        c.AddChild(camera);
        var sheets = new Dictionary<string, List<Image>>(StringComparer.Ordinal);
        int returns = 0;
        int runs = 0;
        string? active = null;
        ContactActor? lastCarrier = null;
        Vector3 lastRoot = Vector3.Zero;
        c.SetProcess(true);
        try
        {
            for (int frame = 0; frame < 400_000 && (returns < 2 || runs < 2 || active is not null); frame++)
            {
                await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (c.Match.Snapshot.Phase == ExhibitionPhase.Final)
                {
                    break;
                }

                if (c.BallCarrierForCheck is not { } carrier || c.Match.Snapshot.Phase != ExhibitionPhase.LivePlay)
                {
                    // The carry ended (tackle, score, out of bounds) before ten frames: keep what it showed.
                    if (active is not null && sheets[active].Count > 0)
                    {
                        LocomotionReview.SaveSheet(sheets[active], Path.Combine(_reviewDir, active + "_sheet.png"));
                    }

                    Engine.TimeScale = 6;
                    lastCarrier = null;
                    active = null;
                    continue;
                }

                Engine.TimeScale = 1;
                ContactActor actor = carrier.Actor;
                Vector3 root = actor.Root.GlobalPosition;
                float speed = lastCarrier == actor ? new Vector2(root.X - lastRoot.X, root.Z - lastRoot.Z).Length() * 60 : 0;
                lastCarrier = actor;
                lastRoot = root;
                // The legs can jog while the hands are still presenting the exchange to the back.
                bool running = LocomotionPlayback.IsLocomotion(actor.PlayingClip) &&
                    actor.Hands?.HandoffPoseActive != true;
                if (active is null && running && speed is > 4f and < 12f && (carrier.KickReturn ? returns < 2 : runs < 2))
                {
                    active = carrier.KickReturn ? $"return_{++returns}" : $"run_{++runs}";
                    sheets[active] = [];
                }

                if (active is null || frame % 6 != 0)
                {
                    continue;
                }

                List<Image> shots = sheets[active];
                Basis facing = actor.Root.GlobalBasis.Orthonormalized();
                Vector3 relative = carrier.Ball - root;
                float ahead = relative.Dot(facing.Z);
                float height = relative.Y / actor.Height;
                _reviewLog.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{active}_{shots.Count:00}: player={actor.PlayerId.Value} clip={actor.PlayingClip} speed={speed:F1} ball_ahead_m={ahead:F3} ball_side_m={relative.Dot(facing.X):F3} ball_height_share={height:F2}"));
                // From the carrying (right) side, slightly ahead, at chest height.
                Vector3 eye = root - facing.X * 3.4f + facing.Z * 1.2f + Vector3.Up * 1.5f;
                c.SetProcess(false);
                Camera3D? previous = GetViewport().GetCamera3D();
                camera.LookAtFromPosition(eye, root + Vector3.Up * 1.0f, Vector3.Up);
                camera.MakeCurrent();
                await WaitFramesAsync(2);
                Image image = GetViewport().GetTexture().GetImage();
                image.SavePng(Path.Combine(_reviewDir, $"{active}_{shots.Count:00}.png"));
                shots.Add(image);
                previous?.MakeCurrent();
                // Keep the frame even if the pose fails.
                Require(!running || ahead > 0.05f && height is > 0.45f and < 0.75f,
                    $"{active}: the carried ball must be tucked in front of the carrier at chest height " +
                    $"(ahead {ahead:F3} m, height share {height:F2}, clip {actor.PlayingClip}).");
                c.SetProcess(true);
                if (shots.Count >= 10)
                {
                    LocomotionReview.SaveSheet(shots, Path.Combine(_reviewDir, active + "_sheet.png"));
                    active = null;
                }
            }
        }
        finally
        {
            Engine.TimeScale = 1;
            c.SetProcess(false);
            camera.QueueFree();
        }

        Require(returns >= 1 && runs >= 1, $"Carrier capture saw only {returns} returns and {runs} runs.");
    }
}

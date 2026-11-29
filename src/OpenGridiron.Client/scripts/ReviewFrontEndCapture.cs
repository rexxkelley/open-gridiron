// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Review capture group 4 (<c>--review-final-capture &lt;dir&gt; --group 4</c>): front-end and modal screens for
/// the broadcast UI pass. Menus come from the production <see cref="ExhibitionMenuUi"/>; in-game modals are opened
/// on a live controller with its real snapshot and box score. The penalty prompt uses a display-only flag (the
/// prompt never submits it), so no authoritative state is synthesized.
/// </summary>
public sealed partial class MainMenuRouter
{
    private async Task CaptureGroupFour()
    {
        OpenInteractiveMainMenu();
        await WaitFramesAsync(8);
        SaveViewportPng(Path.Combine(_reviewDir, "fe_01_main_menu.png"));
        _reviewLog.Add("fe_01_main_menu");

        _menuUi!.ShowSetupScreen();
        await WaitFramesAsync(5);
        SaveViewportPng(Path.Combine(_reviewDir, "fe_02_setup.png"));
        _reviewLog.Add("fe_02_setup");

        _menuUi.ShowSettingsModal();
        await WaitFramesAsync(5);
        SaveViewportPng(Path.Combine(_reviewDir, "fe_03_settings.png"));
        _reviewLog.Add("fe_03_settings");
        _menuUi.Visible = false;
        _menuUi.QueueFree();
        _menuUi = null;
        if (_backdrop is not null)
        {
            _backdrop.Visible = false;
        }

        ExhibitionController c = StartReview(ControlMode.Ai, ControlMode.Human, 77, quarterSeconds: 120);
        Step(c, static s => s.Phase == ExhibitionPhase.CoinToss, 40, "coin toss");
        await Shot("fe_04_coin_toss", c);

        ResolveToss(c, CoinTossChoice.Receive);
        Step(c, static s => s.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap, 2000, "kickoff caller");
        c.Hud.ShowPauseMenu(true);
        await Shot("fe_05_pause", c);
        c.Hud.ShowPauseMenu(false);

        var flag = new PenaltyFlag(c.Match.Snapshot.GameTick, PenaltyKind.FalseStart, TeamSide.Away, null, 5f,
            AutomaticFirstDown: false, LossOfDown: false, DeadBallFoul: true, PenaltyEnforcementSpot.PreviousSpot, 0f,
            "Movement before the snap");
        c.Hud.ShowPenaltyPrompt(flag, c.AwayTeam, c.HomeTeam, humanDecides: true);
        await Shot("fe_06_penalty_prompt", c, "display-only flag");
        c.Hud.HidePenaltyPrompt();

        c.Hud.ShowHalftime(c.Match.Snapshot, c.Stats.BuildBoxScore(), c.HomeTeam, c.AwayTeam);
        await Shot("fe_07_halftime", c);
        c.Hud.HideHalftime();

        c.Hud.ShowPostgame(c.Match.Snapshot, c.Stats.BuildBoxScore(), c.HomeTeam, c.AwayTeam,
            ExhibitionMenuUi.LoadTeamLogoTexture(c.HomeTeam), ExhibitionMenuUi.LoadTeamLogoTexture(c.AwayTeam));
        await Shot("fe_08_postgame", c);
        c.Hud.HidePostgame();

        c.Hud.ShowBanner("TOUCHDOWN", "CAS · 12 yd pass · 7-0", UiTheme.Gold, 5);
        await Shot("fe_09_banner", c);
    }
}

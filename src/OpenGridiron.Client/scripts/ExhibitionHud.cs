// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Text;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Stats;

namespace OpenGridiron.Client;

/// <summary>
/// Modern broadcast scoreboard HUD, Coin Toss modal, Penalty Flag Accept/Decline prompt,
/// Scoring/Big-Play banners, Pause Menu, Halftime Summary, and Postgame Box Score screen.
/// </summary>
public sealed partial class ExhibitionHud : CanvasLayer
{
    // Broadcast top scorebug widgets
    private readonly PanelContainer _scorebugPanel;
    private readonly ColorRect _awayAccentBar;
    private readonly Label _awayAbbrLabel;
    private readonly Label _awayScoreLabel;
    private readonly Label _awayTimeoutsLabel;
    private readonly Label _awayPossDot;
    private readonly ColorRect _homeAccentBar;
    private readonly Label _homeAbbrLabel;
    private readonly Label _homeScoreLabel;
    private readonly Label _homeTimeoutsLabel;
    private readonly Label _homePossDot;
    private readonly Label _quarterClockLabel;
    private readonly Label _playClockLabel;
    private readonly Label _downDistanceLabel;

    // Event / scoring banner
    private readonly PanelContainer _bannerPanel;
    private readonly StyleBoxFlat _bannerStyle;
    private readonly Label _bannerTitle;
    private readonly Label _bannerDetail;
    private double _bannerTimer;

    // Coin toss modal
    private readonly Control _coinTossRoot;
    private readonly Label _coinTossTitle;
    private readonly Button _headsBtn;
    private readonly Button _tailsBtn;
    private readonly Button _receiveBtn;
    private readonly Button _deferBtn;
    private readonly Button _kickBtn;
    private CoinTossCall _selectedCall = CoinTossCall.Heads;

    // Penalty enforcement prompt
    private readonly PanelContainer _penaltyPanel;
    private readonly Label _penaltyTitle;
    private readonly Label _penaltyDetail;
    private readonly HBoxContainer _penaltyButtonsRow;
    private readonly Button _acceptPenaltyBtn;
    private readonly Button _declinePenaltyBtn;
    private PlayRuling? _lastDisplayedDpiRuling;

    // Pause menu (dedicated topmost CanvasLayer so it always renders cleanly above the play caller)
    private readonly CanvasLayer _pauseLayer;
    private readonly Control _pauseRoot;
    private readonly Button _resumeBtn;

    // Halftime summary
    private readonly Control _halftimeRoot;
    private readonly Label _halftimeScoreLabel;
    private readonly RichTextLabel _halftimeStatsLabel;
    private readonly Button _halftimeContinueBtn;

    // Postgame box score
    private readonly Control _postgameRoot;
    private readonly Label _postgameTitleLabel;
    private readonly TextureRect _postgameAwayLogo;
    private readonly TextureRect _postgameHomeLogo;
    private readonly Label _postgameScoreLabel;
    private readonly RichTextLabel _postgameReportText;
    private readonly Label _exportStatusLabel;
    private readonly Button _rematchBtn;

    public ExhibitionHud()
    {
        Name = "ExhibitionHud";
        Layer = 15;

        // 1. Top Broadcast Scorebug Bar
        _scorebugPanel = new PanelContainer
        {
            Name = "ScorebugBar",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            AnchorTop = 0,
            AnchorBottom = 0,
            OffsetLeft = -410,
            OffsetRight = 410,
            OffsetTop = 12,
            OffsetBottom = 64,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        var bugStyle = ExhibitionMenuUi.CreatePanelStyle(new Color("#2f4a5c"));
        bugStyle.ContentMarginLeft = 14;
        bugStyle.ContentMarginRight = 14;
        bugStyle.ContentMarginTop = 6;
        bugStyle.ContentMarginBottom = 6;
        _scorebugPanel.AddThemeStyleboxOverride("panel", bugStyle);
        AddChild(_scorebugPanel);

        var bugRow = new HBoxContainer();
        bugRow.AddThemeConstantOverride("separation", 12);
        _scorebugPanel.AddChild(bugRow);

        (_awayAccentBar, _awayPossDot, _awayAbbrLabel, _awayScoreLabel, _awayTimeoutsLabel) = BuildTeamBugSlot(bugRow, "AWY");
        bugRow.AddChild(new VSeparator());
        (_homeAccentBar, _homePossDot, _homeAbbrLabel, _homeScoreLabel, _homeTimeoutsLabel) = BuildTeamBugSlot(bugRow, "HME");
        bugRow.AddChild(new VSeparator());

        _quarterClockLabel = new Label
        {
            Text = "Q1  05:00",
            CustomMinimumSize = new Vector2(104, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _quarterClockLabel.AddThemeFontSizeOverride("font_size", 17);
        _quarterClockLabel.AddThemeColorOverride("font_color", new Color("#f3f8fc"));
        bugRow.AddChild(_quarterClockLabel);

        _playClockLabel = new Label
        {
            Text = ":40",
            CustomMinimumSize = new Vector2(44, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _playClockLabel.AddThemeFontSizeOverride("font_size", 17);
        _playClockLabel.AddThemeColorOverride("font_color", new Color("#ffd36e"));
        bugRow.AddChild(_playClockLabel);

        bugRow.AddChild(new VSeparator());

        _downDistanceLabel = new Label
        {
            Text = "1ST & 10 · OWN 25",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _downDistanceLabel.AddThemeFontSizeOverride("font_size", 15);
        _downDistanceLabel.AddThemeColorOverride("font_color", new Color("#dce9f2"));
        bugRow.AddChild(_downDistanceLabel);

        // 2. Scoring / Big-Play Banner (just below scorebug)
        _bannerStyle = ExhibitionMenuUi.CreatePanelStyle(new Color("#ffd36e"));
        _bannerStyle.ContentMarginLeft = 22;
        _bannerStyle.ContentMarginRight = 22;
        _bannerStyle.ContentMarginTop = 8;
        _bannerStyle.ContentMarginBottom = 8;

        _bannerPanel = new PanelContainer
        {
            Name = "BroadcastBanner",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            OffsetLeft = -240,
            OffsetRight = 240,
            OffsetTop = 74,
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _bannerPanel.AddThemeStyleboxOverride("panel", _bannerStyle);
        AddChild(_bannerPanel);

        var bannerVbox = new VBoxContainer();
        bannerVbox.AddThemeConstantOverride("separation", 2);
        _bannerPanel.AddChild(bannerVbox);

        _bannerTitle = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _bannerTitle.AddThemeFontSizeOverride("font_size", 22);
        _bannerTitle.AddThemeColorOverride("font_color", new Color("#ffffff"));
        bannerVbox.AddChild(_bannerTitle);

        _bannerDetail = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        _bannerDetail.AddThemeFontSizeOverride("font_size", 13);
        _bannerDetail.AddThemeColorOverride("font_color", new Color("#dce9f2"));
        bannerVbox.AddChild(_bannerDetail);

        // 3. Coin Toss Modal
        (_coinTossRoot, _coinTossTitle, _headsBtn, _tailsBtn, _receiveBtn, _deferBtn, _kickBtn) = BuildCoinTossModal();

        // 4. Penalty Flag Banner & Accept/Decline Prompt
        (_penaltyPanel, _penaltyTitle, _penaltyDetail, _penaltyButtonsRow, _acceptPenaltyBtn, _declinePenaltyBtn) =
            BuildPenaltyPanel();

        // 5. Pause Menu (on dedicated higher CanvasLayer above PlayCaller=18 and KickMeter=25)
        (_pauseLayer, _pauseRoot, _resumeBtn) = BuildPauseMenu();

        // 6. Halftime Summary
        (_halftimeRoot, _halftimeScoreLabel, _halftimeStatsLabel, _halftimeContinueBtn) = BuildHalftimeModal();

        // 7. Postgame Box Score
        (_postgameRoot, _postgameTitleLabel, _postgameAwayLogo, _postgameHomeLogo, _postgameScoreLabel,
            _postgameReportText, _exportStatusLabel, _rematchBtn) = BuildPostgameModal();
    }

    public event Action<CoinTossCall, CoinTossChoice>? CoinTossSubmitted;
    public event Action<bool>? PenaltyDecisionSubmitted;
    public event Action? AdvancePhaseRequested;
    public event Action? ResumeRequested;
    public event Action? SettingsRequested;
    public event Action? RematchRequested;
    public event Action? MainMenuRequested;
    public event Action? ExportReportRequested;

    public bool IsPauseMenuVisible => _pauseLayer.Visible && _pauseRoot.Visible;
    public int PauseOverlayLayerIndex => _pauseLayer.Layer;
    internal Button ResumeButtonForCheck => _resumeBtn;
    public bool IsCoinTossVisible => _coinTossRoot.Visible;
    public bool IsPenaltyPromptVisible => _penaltyPanel.Visible && _penaltyButtonsRow.Visible;
    public bool IsHalftimeVisible => _halftimeRoot.Visible;
    public bool IsPostgameVisible => _postgameRoot.Visible;
    public string ScoreboardSummary =>
        $"{_awayAbbrLabel.Text} {_awayScoreLabel.Text} - {_homeAbbrLabel.Text} {_homeScoreLabel.Text} | {_quarterClockLabel.Text} | {_downDistanceLabel.Text}";

    public override void _Process(double delta)
    {
        if (_bannerTimer > 0 && double.IsFinite(delta) && delta > 0)
        {
            _bannerTimer -= delta;
            if (_bannerTimer <= 0)
            {
                _bannerPanel.Visible = false;
            }
        }
    }

    public void UpdateScoreboard(ExhibitionSnapshot snapshot, TeamDefinition home, TeamDefinition away)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        _awayAccentBar.Color = new Color(away.PrimaryColorHex);
        _awayAbbrLabel.Text = away.Abbreviation;
        _awayScoreLabel.Text = snapshot.Score.AwayScore.ToString(CultureInfo.InvariantCulture);
        _awayTimeoutsLabel.Text = FormatTimeoutPips(snapshot.Score.AwayTimeouts);
        _awayPossDot.Text = snapshot.Possession == TeamSide.Away ? "●" : " ";

        _homeAccentBar.Color = new Color(home.PrimaryColorHex);
        _homeAbbrLabel.Text = home.Abbreviation;
        _homeScoreLabel.Text = snapshot.Score.HomeScore.ToString(CultureInfo.InvariantCulture);
        _homeTimeoutsLabel.Text = FormatTimeoutPips(snapshot.Score.HomeTimeouts);
        _homePossDot.Text = snapshot.Possession == TeamSide.Home ? "●" : " ";

        string quarterLabel = snapshot.GameClock.IsOvertime
            ? string.Create(CultureInfo.InvariantCulture, $"OT{snapshot.GameClock.OvertimePeriod}")
            : string.Create(CultureInfo.InvariantCulture, $"Q{snapshot.GameClock.Quarter}");
        int clockSecs = Math.Max(0, (snapshot.GameClock.RemainingTicks + 59) / 60);
        _quarterClockLabel.Text = string.Create(CultureInfo.InvariantCulture,
            $"{quarterLabel}  {clockSecs / 60:00}:{clockSecs % 60:00}");

        int playSecs = Math.Max(0, (snapshot.PlayClock.RemainingTicks + 59) / 60);
        _playClockLabel.Text = snapshot.PlayClock.Running || playSecs > 0
            ? string.Create(CultureInfo.InvariantCulture, $":{playSecs:00}")
            : "--";
        _playClockLabel.AddThemeColorOverride("font_color",
            playSecs <= 5 && snapshot.PlayClock.Running ? new Color("#ff5f5f")
            : playSecs <= 10 && snapshot.PlayClock.Running ? new Color("#ffae42")
            : new Color("#ffd36e"));

        _downDistanceLabel.Text = snapshot.Phase == ExhibitionPhase.Final
            ? "FINAL"
            : snapshot.Phase == ExhibitionPhase.Halftime
                ? "HALFTIME"
                : ExhibitionPlayCallerUi.FormatSituation(snapshot);

        if (snapshot is { Phase: ExhibitionPhase.BetweenPlays, LastRuling: { OutcomeKind: PlayOutcomeKind.NoPlay } ruling } &&
            !ReferenceEquals(_lastDisplayedDpiRuling, ruling) &&
            ruling.Penalties.FirstOrDefault(static flag =>
                flag.Kind == PenaltyKind.DefensivePassInterference && flag.Yardage > 0) is { } dpi)
        {
            _lastDisplayedDpiRuling = ruling;
            ShowBanner("DPI ACCEPTED", string.Create(CultureInfo.InvariantCulture, $"{dpi.Yardage:0.##} yds enforced"),
                new Color("#ffd36e"));
        }
    }

    public void ShowBanner(string title, string detail, Color accent, double durationSeconds = 2.2)
    {
        _bannerStyle.BorderColor = accent;
        _bannerTitle.Text = title;
        _bannerDetail.Text = detail;
        _bannerDetail.Visible = !string.IsNullOrWhiteSpace(detail);
        _bannerPanel.Visible = true;
        _bannerTimer = durationSeconds;
    }

    public void HideBanner()
    {
        _bannerPanel.Visible = false;
        _bannerTimer = 0;
    }

    public void ShowCoinToss(TeamDefinition awayTeam, bool isOvertime)
    {
        ArgumentNullException.ThrowIfNull(awayTeam);
        _coinTossTitle.Text = isOvertime
            ? $"{awayTeam.City} {awayTeam.Name} · OVERTIME COIN TOSS"
            : $"{awayTeam.City} {awayTeam.Name} · OPENING COIN TOSS";
        _deferBtn.Disabled = isOvertime;
        _selectedCall = CoinTossCall.Heads;
        UpdateCoinTossCallHighlight();
        _coinTossRoot.Visible = true;
        if (IsInsideTree())
        {
            _receiveBtn.GrabFocus();
        }
    }

    public void HideCoinToss() => _coinTossRoot.Visible = false;

    public void ShowPenaltyPrompt(PenaltyFlag flag, TeamDefinition offendingTeam, TeamDefinition decidingTeam, bool humanDecides)
    {
        ArgumentNullException.ThrowIfNull(flag);
        ArgumentNullException.ThrowIfNull(offendingTeam);
        ArgumentNullException.ThrowIfNull(decidingTeam);

        _penaltyTitle.Text = $"FLAG ON THE PLAY · {flag.Kind} ({offendingTeam.Abbreviation})";
        string distance = flag.Kind == PenaltyKind.DefensivePassInterference
            ? "Spot foul"
            : flag.Yardage.ToString("0", CultureInfo.InvariantCulture) + " yds";
        _penaltyDetail.Text = $"{distance} · {flag.Reason}";
        _penaltyButtonsRow.Visible = humanDecides;
        _penaltyPanel.Visible = true;
        if (humanDecides && IsInsideTree())
        {
            _acceptPenaltyBtn.GrabFocus();
        }
    }

    public void HidePenaltyPrompt() => _penaltyPanel.Visible = false;

    public void ShowPauseMenu(bool show)
    {
        _pauseLayer.Visible = show;
        _pauseRoot.Visible = show;
        if (show && IsInsideTree())
        {
            _resumeBtn.GrabFocus();
        }
        else if (!show && IsInsideTree())
        {
            Control? focused = GetViewport()?.GuiGetFocusOwner();
            if (focused is not null && _pauseRoot.IsAncestorOf(focused))
            {
                focused.ReleaseFocus();
            }
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!IsPauseMenuVisible || !@event.IsPressed() || @event.IsEcho())
        {
            return;
        }

        if (@event is InputEventJoypadButton { ButtonIndex: JoyButton.B })
        {
            GetViewport()?.SetInputAsHandled();
            ResumeRequested?.Invoke();
        }
    }

    public void ShowHalftime(ExhibitionSnapshot snapshot, ExhibitionBoxScore boxScore,
        TeamDefinition home, TeamDefinition away)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(boxScore);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        _halftimeScoreLabel.Text = string.Create(CultureInfo.InvariantCulture,
            $"{away.City} {away.Name}  {snapshot.Score.AwayScore}   —   {snapshot.Score.HomeScore}  {home.City} {home.Name}");
        var sb = new StringBuilder();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{"Stat",-22} {away.Abbreviation,8} {home.Abbreviation,8}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{"Total Yards",-22} {boxScore.Away.TotalYards,8:0} {boxScore.Home.TotalYards,8:0}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{"Passing Yards",-22} {boxScore.Away.NetPassingYards,8:0} {boxScore.Home.NetPassingYards,8:0}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{"Rushing Yards",-22} {boxScore.Away.RushingYards,8:0} {boxScore.Home.RushingYards,8:0}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{"First Downs",-22} {boxScore.Away.FirstDowns,8} {boxScore.Home.FirstDowns,8}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{"Turnovers",-22} {boxScore.Away.Turnovers,8} {boxScore.Home.Turnovers,8}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"{"Penalties",-22} {boxScore.Away.Penalties,8} {boxScore.Home.Penalties,8}"));
        _halftimeStatsLabel.Text = sb.ToString();
        _halftimeRoot.Visible = true;
        if (IsInsideTree())
        {
            _halftimeContinueBtn.GrabFocus();
        }
    }

    public void HideHalftime() => _halftimeRoot.Visible = false;

    public void ShowPostgame(ExhibitionSnapshot snapshot, ExhibitionBoxScore boxScore,
        TeamDefinition home, TeamDefinition away, Texture2D? homeLogo, Texture2D? awayLogo)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(boxScore);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        string winnerText = snapshot.IsTie
            ? "FINAL · TIE GAME"
            : snapshot.Winner == TeamSide.Home
                ? $"FINAL · {home.City.ToUpperInvariant()} {home.Name.ToUpperInvariant()} WIN"
                : $"FINAL · {away.City.ToUpperInvariant()} {away.Name.ToUpperInvariant()} WIN";
        _postgameTitleLabel.Text = winnerText;
        _postgameAwayLogo.Texture = awayLogo;
        _postgameHomeLogo.Texture = homeLogo;
        _postgameScoreLabel.Text = string.Create(CultureInfo.InvariantCulture,
            $"{away.Abbreviation} {snapshot.Score.AwayScore}   —   {snapshot.Score.HomeScore} {home.Abbreviation}");
        _postgameReportText.Text = GameReportExporter.FormatSummaryText(boxScore, snapshot, home, away);
        _exportStatusLabel.Text = string.Empty;
        _postgameRoot.Visible = true;
        if (IsInsideTree())
        {
            _rematchBtn.GrabFocus();
        }
    }

    public void HidePostgame() => _postgameRoot.Visible = false;

    public void SetExportStatus(string message) => _exportStatusLabel.Text = message;

    private static (ColorRect Accent, Label PossDot, Label Abbr, Label Score, Label Timeouts)
        BuildTeamBugSlot(HBoxContainer parent, string abbr)
    {
        var box = new HBoxContainer();
        box.AddThemeConstantOverride("separation", 6);
        parent.AddChild(box);

        var accent = new ColorRect { CustomMinimumSize = new Vector2(6, 32), Color = new Color("#4ebaff") };
        box.AddChild(accent);

        var possDot = new Label { Text = " ", VerticalAlignment = VerticalAlignment.Center };
        possDot.AddThemeFontSizeOverride("font_size", 14);
        possDot.AddThemeColorOverride("font_color", new Color("#ffd36e"));
        box.AddChild(possDot);

        var nameAndTo = new VBoxContainer();
        nameAndTo.AddThemeConstantOverride("separation", 0);
        box.AddChild(nameAndTo);

        var abbrLabel = new Label { Text = abbr };
        abbrLabel.AddThemeFontSizeOverride("font_size", 16);
        abbrLabel.AddThemeColorOverride("font_color", new Color("#f3f8fc"));
        nameAndTo.AddChild(abbrLabel);

        var toLabel = new Label { Text = "▪ ▪ ▪" };
        toLabel.AddThemeFontSizeOverride("font_size", 10);
        toLabel.AddThemeColorOverride("font_color", new Color("#ffd36e"));
        nameAndTo.AddChild(toLabel);

        var scoreLabel = new Label
        {
            Text = "0",
            CustomMinimumSize = new Vector2(36, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        scoreLabel.AddThemeFontSizeOverride("font_size", 24);
        scoreLabel.AddThemeColorOverride("font_color", new Color("#ffffff"));
        box.AddChild(scoreLabel);

        return (accent, possDot, abbrLabel, scoreLabel, toLabel);
    }

    private (Control Root, Label Title, Button Heads, Button Tails, Button Receive, Button Defer, Button Kick)
        BuildCoinTossModal()
    {
        var center = new CenterContainer
        {
            Name = "CoinTossModal",
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 1,
            Visible = false
        };
        AddChild(center);

        var card = new PanelContainer { CustomMinimumSize = new Vector2(480, 0) };
        card.AddThemeStyleboxOverride("panel", ExhibitionMenuUi.CreatePanelStyle(new Color("#ffd36e")));
        center.AddChild(card);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 12);
        card.AddChild(vbox);

        var title = new Label { Text = "OPENING COIN TOSS", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 20);
        title.AddThemeColorOverride("font_color", new Color("#ffd36e"));
        vbox.AddChild(title);

        var callLabel = new Label { Text = "1. Call the Coin:", HorizontalAlignment = HorizontalAlignment.Center };
        callLabel.AddThemeFontSizeOverride("font_size", 14);
        vbox.AddChild(callLabel);

        var callRow = new HBoxContainer();
        callRow.AddThemeConstantOverride("separation", 10);
        vbox.AddChild(callRow);

        Button heads = ExhibitionMenuUi.CreateMenuButton("HEADS", primary: true);
        heads.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        heads.Pressed += () =>
        {
            _selectedCall = CoinTossCall.Heads;
            UpdateCoinTossCallHighlight();
        };
        callRow.AddChild(heads);

        Button tails = ExhibitionMenuUi.CreateMenuButton("TAILS");
        tails.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        tails.Pressed += () =>
        {
            _selectedCall = CoinTossCall.Tails;
            UpdateCoinTossCallHighlight();
        };
        callRow.AddChild(tails);

        var choiceLabel = new Label { Text = "2. If You Win, Choose:", HorizontalAlignment = HorizontalAlignment.Center };
        choiceLabel.AddThemeFontSizeOverride("font_size", 14);
        vbox.AddChild(choiceLabel);

        var choiceRow = new HBoxContainer();
        choiceRow.AddThemeConstantOverride("separation", 10);
        vbox.AddChild(choiceRow);

        Button receive = ExhibitionMenuUi.CreateMenuButton("RECEIVE", primary: true);
        receive.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        receive.Pressed += () => CoinTossSubmitted?.Invoke(_selectedCall, CoinTossChoice.Receive);
        choiceRow.AddChild(receive);

        Button defer = ExhibitionMenuUi.CreateMenuButton("DEFER");
        defer.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        defer.Pressed += () => CoinTossSubmitted?.Invoke(_selectedCall, CoinTossChoice.Defer);
        choiceRow.AddChild(defer);

        Button kick = ExhibitionMenuUi.CreateMenuButton("KICK");
        kick.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        kick.Pressed += () => CoinTossSubmitted?.Invoke(_selectedCall, CoinTossChoice.Kick);
        choiceRow.AddChild(kick);

        return (center, title, heads, tails, receive, defer, kick);
    }

    private void UpdateCoinTossCallHighlight()
    {
        _headsBtn.Text = _selectedCall == CoinTossCall.Heads ? "[ HEADS ]" : "HEADS";
        _tailsBtn.Text = _selectedCall == CoinTossCall.Tails ? "[ TAILS ]" : "TAILS";
    }

    private (PanelContainer Panel, Label Title, Label Detail, HBoxContainer ButtonsRow, Button AcceptBtn, Button DeclineBtn)
        BuildPenaltyPanel()
    {
        var panel = new PanelContainer
        {
            Name = "PenaltyFlagBanner",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            AnchorTop = 0,
            AnchorBottom = 0,
            OffsetLeft = -270,
            OffsetRight = 270,
            OffsetTop = 148,
            Visible = false
        };
        var style = ExhibitionMenuUi.CreatePanelStyle(new Color("#ffd000"));
        style.BgColor = new Color("#2b2308f0");
        panel.AddThemeStyleboxOverride("panel", style);
        AddChild(panel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 8);
        panel.AddChild(vbox);

        var title = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 18);
        title.AddThemeColorOverride("font_color", new Color("#ffd93d"));
        vbox.AddChild(title);

        var detail = new Label { HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        detail.AddThemeFontSizeOverride("font_size", 13);
        detail.AddThemeColorOverride("font_color", new Color("#f7f1d0"));
        vbox.AddChild(detail);

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        vbox.AddChild(row);

        Button accept = ExhibitionMenuUi.CreateMenuButton("ACCEPT PENALTY", primary: true);
        accept.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        accept.Pressed += () => PenaltyDecisionSubmitted?.Invoke(true);
        row.AddChild(accept);

        Button decline = ExhibitionMenuUi.CreateMenuButton("DECLINE PENALTY");
        decline.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        decline.Pressed += () => PenaltyDecisionSubmitted?.Invoke(false);
        row.AddChild(decline);

        return (panel, title, detail, row, accept, decline);
    }

    private (CanvasLayer Layer, Control Root, Button ResumeBtn) BuildPauseMenu()
    {
        var pauseLayer = new CanvasLayer
        {
            Name = "PauseOverlayLayer",
            Layer = 30,
            Visible = false
        };
        AddChild(pauseLayer);

        var overlayRoot = new Control
        {
            Name = "PauseMenu",
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 1,
            MouseFilter = Control.MouseFilterEnum.Stop,
            Visible = false
        };
        pauseLayer.AddChild(overlayRoot);

        // Full-screen translucent dimmer blocks pointer clicks and cleanly separates pause menu from field/HUD.
        overlayRoot.AddChild(new ColorRect
        {
            Name = "PauseBackdrop",
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 1,
            Color = new Color("#050a10cc"),
            MouseFilter = Control.MouseFilterEnum.Stop
        });

        var center = new CenterContainer
        {
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 1,
            MouseFilter = Control.MouseFilterEnum.Stop
        };
        overlayRoot.AddChild(center);

        var card = new PanelContainer { CustomMinimumSize = new Vector2(380, 0) };
        card.AddThemeStyleboxOverride("panel", ExhibitionMenuUi.CreatePanelStyle(new Color("#4ebaff")));
        center.AddChild(card);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 12);
        card.AddChild(vbox);

        var title = new Label { Text = "GAME PAUSED", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 24);
        vbox.AddChild(title);

        Button resume = ExhibitionMenuUi.CreateMenuButton("Resume", primary: true);
        resume.Name = "PauseBtn_Resume";
        resume.Pressed += () =>
        {
            if (IsInsideTree())
            {
                GetViewport()?.SetInputAsHandled();
            }

            ResumeRequested?.Invoke();
        };
        vbox.AddChild(resume);

        Button settings = ExhibitionMenuUi.CreateMenuButton("Audio & Feel Settings");
        settings.Name = "PauseBtn_Settings";
        settings.Pressed += () => SettingsRequested?.Invoke();
        vbox.AddChild(settings);

        Button rematch = ExhibitionMenuUi.CreateMenuButton("Restart Exhibition");
        rematch.Name = "PauseBtn_Rematch";
        rematch.Pressed += () => RematchRequested?.Invoke();
        vbox.AddChild(rematch);

        Button menu = ExhibitionMenuUi.CreateMenuButton("Exit to Main Menu");
        menu.Name = "PauseBtn_MainMenu";
        menu.Pressed += () => MainMenuRequested?.Invoke();
        vbox.AddChild(menu);

        // Trap keyboard/gamepad focus cleanly inside the Pause Menu so it never escapes to underlying UI.
        Button[] pauseButtons = [resume, settings, rematch, menu];
        for (int i = 0; i < pauseButtons.Length; i++)
        {
            Button btn = pauseButtons[i];
            Button prev = pauseButtons[(i - 1 + pauseButtons.Length) % pauseButtons.Length];
            Button next = pauseButtons[(i + 1) % pauseButtons.Length];
            btn.FocusNeighborTop = new NodePath("../" + prev.Name);
            btn.FocusNeighborBottom = new NodePath("../" + next.Name);
            btn.FocusNeighborLeft = new NodePath(".");
            btn.FocusNeighborRight = new NodePath(".");
        }

        return (pauseLayer, overlayRoot, resume);
    }

    private (Control Root, Label ScoreLabel, RichTextLabel StatsLabel, Button ContinueBtn) BuildHalftimeModal()
    {
        var center = new CenterContainer
        {
            Name = "HalftimeModal",
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 1,
            Visible = false
        };
        AddChild(center);

        var card = new PanelContainer { CustomMinimumSize = new Vector2(560, 0) };
        card.AddThemeStyleboxOverride("panel", ExhibitionMenuUi.CreatePanelStyle(new Color("#ffd36e")));
        center.AddChild(card);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 12);
        card.AddChild(vbox);

        var title = new Label { Text = "HALFTIME SUMMARY", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 24);
        title.AddThemeColorOverride("font_color", new Color("#ffd36e"));
        vbox.AddChild(title);

        var score = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        score.AddThemeFontSizeOverride("font_size", 20);
        vbox.AddChild(score);

        var monoFont = new SystemFont
        {
            FontNames = ["Consolas", "Cascadia Mono", "DejaVu Sans Mono", "Courier New", "monospace"]
        };
        var stats = new RichTextLabel
        {
            CustomMinimumSize = new Vector2(0, 180),
            FitContent = true,
            ScrollActive = false
        };
        stats.AddThemeFontOverride("normal_font", monoFont);
        stats.AddThemeFontSizeOverride("normal_font_size", 14);
        vbox.AddChild(stats);

        Button cont = ExhibitionMenuUi.CreateMenuButton("Start 2nd Half", primary: true);
        cont.Pressed += () => AdvancePhaseRequested?.Invoke();
        vbox.AddChild(cont);

        return (center, score, stats, cont);
    }

    private (Control Root, Label Title, TextureRect AwayLogo, TextureRect HomeLogo, Label Score,
        RichTextLabel Report, Label ExportStatus, Button RematchBtn) BuildPostgameModal()
    {
        var center = new CenterContainer
        {
            Name = "PostgameModal",
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 1,
            Visible = false
        };
        AddChild(center);

        var card = new PanelContainer { CustomMinimumSize = new Vector2(760, 560) };
        card.AddThemeStyleboxOverride("panel", ExhibitionMenuUi.CreatePanelStyle(new Color("#4ebaff")));
        center.AddChild(card);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 10);
        card.AddChild(vbox);

        var title = new Label { Text = "FINAL", HorizontalAlignment = HorizontalAlignment.Center };
        title.AddThemeFontSizeOverride("font_size", 24);
        title.AddThemeColorOverride("font_color", new Color("#ffd36e"));
        vbox.AddChild(title);

        var scoreRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        scoreRow.AddThemeConstantOverride("separation", 16);
        vbox.AddChild(scoreRow);

        var awayLogo = new TextureRect
        {
            CustomMinimumSize = new Vector2(56, 56),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
        };
        scoreRow.AddChild(awayLogo);

        var score = new Label { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        score.AddThemeFontSizeOverride("font_size", 28);
        scoreRow.AddChild(score);

        var homeLogo = new TextureRect
        {
            CustomMinimumSize = new Vector2(56, 56),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
        };
        scoreRow.AddChild(homeLogo);

        var reportFont = new SystemFont
        {
            FontNames = ["Consolas", "Cascadia Mono", "DejaVu Sans Mono", "Courier New", "monospace"]
        };
        var report = new RichTextLabel
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 320),
            SelectionEnabled = true
        };
        report.AddThemeFontOverride("normal_font", reportFont);
        report.AddThemeFontSizeOverride("normal_font_size", 12);
        vbox.AddChild(report);

        var exportStatus = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        exportStatus.AddThemeFontSizeOverride("font_size", 12);
        exportStatus.AddThemeColorOverride("font_color", new Color("#8fe3a1"));
        vbox.AddChild(exportStatus);

        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 12);
        vbox.AddChild(actions);

        Button exportBtn = ExhibitionMenuUi.CreateMenuButton("Export Box Score JSON");
        exportBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        exportBtn.Pressed += () => ExportReportRequested?.Invoke();
        actions.AddChild(exportBtn);

        Button rematch = ExhibitionMenuUi.CreateMenuButton("Rematch", primary: true);
        rematch.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        rematch.Pressed += () => RematchRequested?.Invoke();
        actions.AddChild(rematch);

        Button menu = ExhibitionMenuUi.CreateMenuButton("Main Menu");
        menu.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        menu.Pressed += () => MainMenuRequested?.Invoke();
        actions.AddChild(menu);

        return (center, title, awayLogo, homeLogo, score, report, exportStatus, rematch);
    }

    private static string FormatTimeoutPips(int remaining) => remaining switch
    {
        <= 0 => "▫ ▫ ▫",
        1 => "▪ ▫ ▫",
        2 => "▪ ▪ ▫",
        _ => "▪ ▪ ▪"
    };
}

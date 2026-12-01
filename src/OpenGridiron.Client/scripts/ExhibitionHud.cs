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
    private readonly PanelContainer _playClockPanel;
    private readonly StyleBoxFlat _playClockStyle;
    private readonly Label _playClockLabel;
    private readonly PanelContainer _downDistanceStripPanel;
    private readonly StyleBoxFlat _downDistanceStripStyle;
    private readonly Label _downDistanceLabel;
    private string _currentDownDistanceText = "1ST & 10 · OWN 25";
    private double _firstDownFlashTimer;
    private double _firstDownFlashElapsed;
    private Color _firstDownFlashColor = UiTheme.Positive;

    // Compact bottom-left active player / ball-carrier / stamina / wear pill
    private readonly PanelContainer _identityPanel;
    private readonly StyleBoxFlat _identityStyle;
    private readonly Label _identityControlledLabel;
    private readonly Label _identityCarrierLabel;
    private readonly ProgressBar _identityStaminaBar;
    private readonly StyleBoxFlat _identityStaminaFill;
    private readonly Label _identityStaminaLabel;
    private readonly Label _identityConditionLabel;
    private PlayClockVisualState _lastPlayClockState = PlayClockVisualState.Inactive;

    // Compact top-left drive & situational match stats pill (GF-02: hidden by default behind GameplayFeelConfig)
    private readonly PanelContainer _matchStatsPanel;
    private readonly Label _matchStatsLabel;
    private GameplayFeelConfig _feel = GameplayFeelConfig.Default;
    private string _latestMatchStatsText = string.Empty;
    private bool _matchStatsWanted;
    private bool _matchStatsSuppressed;
    private ExhibitionBoxScore? _latestBoxScore;
    private TeamDefinition? _latestHomeTeam;
    private TeamDefinition? _latestAwayTeam;

    // Compact top-right scoring-drive card (GF-04: TD/FG crest, plays, yards, time of possession)
    private readonly PanelContainer _scoringDrivePanel;
    private readonly StyleBoxFlat _scoringDriveStyle;
    private readonly TextureRect _scoringDriveCrest;
    private readonly Label _scoringDriveTitleLabel;
    private readonly Label _scoringDriveTeamLabel;
    private readonly Label _scoringDrivePlaysValue;
    private readonly Label _scoringDrivePlaysUnit;
    private readonly Label _scoringDriveYardsValue;
    private readonly Label _scoringDriveTopValue;
    private readonly Dictionary<string, Texture2D> _teamCrestCache = new(StringComparer.Ordinal);
    private ScoringDriveCardData? _activeScoringDriveCard;
    private double _scoringDriveTimer;
    private double _scoringDriveElapsed;
    private (TeamSide Scorer, int DriveNumber, ResultCueCategory Category, double DurationSeconds)? _pendingScoringDrive;

    // Original text-only home-field pressure cue for the visiting offense (OGR-FILM-24)
    private readonly HomeFieldPressureCue _homeFieldPressureCue;

    // Event / scoring banner
    private readonly PanelContainer _bannerPanel;
    private readonly StyleBoxFlat _bannerStyle;
    private readonly Label _bannerTitle;
    private readonly Label _bannerDetail;
    private double _bannerTimer;
    private double _bannerDuration;
    private double _bannerElapsed;
    private bool _bannerIsResultCue;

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

        // 1. Top broadcast scorebug: team-color blocks, scores and game clock on the main row; timeouts,
        // down & distance and the play clock on a darker sub-row.
        UiTheme.EnsureInstalled();
        _scorebugPanel = new PanelContainer
        {
            Name = "ScorebugBar",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            AnchorTop = 0,
            AnchorBottom = 0,
            OffsetLeft = -280,
            OffsetRight = 280,
            OffsetTop = 12,
            OffsetBottom = 66,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        var bugStyle = UiTheme.Tile(new Color("#080c13f2"), UiTheme.Hairline, borderWidth: 0, margin: 0);
        bugStyle.ShadowColor = new Color(0, 0, 0, 0.45f);
        bugStyle.ShadowSize = 12;
        _scorebugPanel.AddThemeStyleboxOverride("panel", bugStyle);
        AddChild(_scorebugPanel);

        var bugStack = new VBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        bugStack.AddThemeConstantOverride("separation", 0);
        _scorebugPanel.AddChild(bugStack);

        var bugRow = new HBoxContainer
        {
            CustomMinimumSize = new Vector2(0, 36),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        bugRow.AddThemeConstantOverride("separation", 0);
        bugStack.AddChild(bugRow);

        (_awayAccentBar, _awayPossDot, _awayAbbrLabel, _awayScoreLabel) = BuildTeamBugSlot(bugRow, "AWY", mirrored: false);

        _quarterClockLabel = new Label
        {
            Name = "GameClockLabel",
            Text = "Q1  05:00",
            CustomMinimumSize = new Vector2(132, 0),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        UiTheme.Style(_quarterClockLabel, UiTheme.Display, 19, UiTheme.TextPrimary);
        bugRow.AddChild(_quarterClockLabel);

        (_homeAccentBar, _homePossDot, _homeAbbrLabel, _homeScoreLabel) = BuildTeamBugSlot(bugRow, "HME", mirrored: true);

        var subPanel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        var subStyle = UiTheme.Tile(new Color("#ffffff0d"), UiTheme.Hairline, borderWidth: 0, margin: 0);
        subStyle.ContentMarginLeft = 10;
        subStyle.ContentMarginRight = 10;
        subStyle.ContentMarginTop = 1;
        subStyle.ContentMarginBottom = 1;
        subPanel.AddThemeStyleboxOverride("panel", subStyle);
        bugStack.AddChild(subPanel);

        var subRow = new HBoxContainer
        {
            CustomMinimumSize = new Vector2(0, 18),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        subRow.AddThemeConstantOverride("separation", 10);
        subPanel.AddChild(subRow);

        _awayTimeoutsLabel = UiTheme.Text("▪ ▪ ▪", UiTheme.Label, 9, UiTheme.Gold);
        _awayTimeoutsLabel.Name = "AwayTimeoutPips";
        _awayTimeoutsLabel.CustomMinimumSize = new Vector2(64, 0);
        _awayTimeoutsLabel.VerticalAlignment = VerticalAlignment.Center;
        subRow.AddChild(_awayTimeoutsLabel);

        _downDistanceStripStyle = UiTheme.Chip(new Color("#00000000"));
        _downDistanceStripStyle.ContentMarginLeft = 8;
        _downDistanceStripStyle.ContentMarginRight = 8;
        _downDistanceStripStyle.ContentMarginTop = 0;
        _downDistanceStripStyle.ContentMarginBottom = 0;
        _downDistanceStripPanel = new PanelContainer
        {
            Name = "DownDistanceStrip",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _downDistanceStripPanel.AddThemeStyleboxOverride("panel", _downDistanceStripStyle);
        subRow.AddChild(_downDistanceStripPanel);

        _downDistanceLabel = new Label
        {
            Name = "DownDistanceLabel",
            Text = _currentDownDistanceText,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        UiTheme.Style(_downDistanceLabel, UiTheme.Label, 11, UiTheme.TextPrimary);
        _downDistanceStripPanel.AddChild(_downDistanceLabel);

        _playClockStyle = UiTheme.Chip(new Color("#00000000"));
        _playClockStyle.ContentMarginLeft = 6;
        _playClockStyle.ContentMarginRight = 6;
        _playClockPanel = new PanelContainer
        {
            Name = "PlayClockPill",
            CustomMinimumSize = new Vector2(44, 0),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _playClockPanel.AddThemeStyleboxOverride("panel", _playClockStyle);
        subRow.AddChild(_playClockPanel);

        _playClockLabel = new Label
        {
            Text = "--",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        UiTheme.Style(_playClockLabel, UiTheme.Display, 12, UiTheme.Gold);
        _playClockPanel.AddChild(_playClockLabel);

        _homeTimeoutsLabel = UiTheme.Text("▪ ▪ ▪", UiTheme.Label, 9, UiTheme.Gold);
        _homeTimeoutsLabel.Name = "HomeTimeoutPips";
        _homeTimeoutsLabel.CustomMinimumSize = new Vector2(64, 0);
        _homeTimeoutsLabel.HorizontalAlignment = HorizontalAlignment.Right;
        _homeTimeoutsLabel.VerticalAlignment = VerticalAlignment.Center;
        subRow.AddChild(_homeTimeoutsLabel);

        // 1b. Bottom-left player card: controlled player, ball carrier, stamina meter and condition.
        _identityStyle = UiTheme.SidePanel(UiTheme.Offense, accentWidth: 4);
        _identityStyle.ContentMarginLeft = 12;
        _identityStyle.ContentMarginRight = 14;
        _identityStyle.ContentMarginTop = 8;
        _identityStyle.ContentMarginBottom = 8;
        _identityPanel = new PanelContainer
        {
            Name = "ActivePlayerIdentityPill",
            AnchorLeft = 0f,
            AnchorRight = 0f,
            AnchorTop = 1f,
            AnchorBottom = 1f,
            OffsetLeft = 16,
            OffsetRight = 352,
            OffsetTop = -98,
            OffsetBottom = -14,
            GrowVertical = Control.GrowDirection.Begin,
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _identityPanel.AddThemeStyleboxOverride("panel", _identityStyle);
        AddChild(_identityPanel);

        var idVbox = new VBoxContainer();
        idVbox.AddThemeConstantOverride("separation", 4);
        _identityPanel.AddChild(idVbox);

        _identityControlledLabel = new Label
        {
            Name = "ControlledIdentityLabel",
            Text = string.Empty,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        UiTheme.Style(_identityControlledLabel, UiTheme.Heading, 15, UiTheme.TextPrimary);
        idVbox.AddChild(_identityControlledLabel);

        _identityCarrierLabel = new Label
        {
            Name = "CarrierIdentityLabel",
            Text = string.Empty,
            Visible = false,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        UiTheme.Style(_identityCarrierLabel, UiTheme.Heading, 12, UiTheme.Gold);
        idVbox.AddChild(_identityCarrierLabel);

        var staminaRow = new HBoxContainer();
        staminaRow.AddThemeConstantOverride("separation", 8);
        idVbox.AddChild(staminaRow);

        staminaRow.AddChild(UiTheme.Text("STAMINA", UiTheme.Label, 9, UiTheme.TextMuted));

        _identityStaminaBar = new ProgressBar
        {
            Name = "IdentityStaminaBar",
            MinValue = 0,
            MaxValue = 100,
            Value = 100,
            ShowPercentage = false,
            CustomMinimumSize = new Vector2(140, 5),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _identityStaminaFill = UiTheme.Fill(UiTheme.Positive, radius: 1);
        _identityStaminaBar.AddThemeStyleboxOverride("fill", _identityStaminaFill);
        staminaRow.AddChild(_identityStaminaBar);

        _identityStaminaLabel = new Label
        {
            Name = "IdentityStaminaLabel",
            Text = "100%",
            CustomMinimumSize = new Vector2(36, 0),
            HorizontalAlignment = HorizontalAlignment.Right
        };
        UiTheme.Style(_identityStaminaLabel, UiTheme.Display, 12, UiTheme.Positive);
        staminaRow.AddChild(_identityStaminaLabel);

        _identityConditionLabel = new Label
        {
            Name = "IdentityConditionLabel",
            Text = "FRESH · 0% wear",
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        UiTheme.Style(_identityConditionLabel, UiTheme.Label, 10, UiTheme.TextSecondary, uppercase: true);
        idVbox.AddChild(_identityConditionLabel);

        // 1c. Top-left drive ticker (clear of the top-center scorebug and banner).
        StyleBoxFlat statsStyle = UiTheme.SidePanel(UiTheme.HairlineStrong, accentWidth: 2);
        statsStyle.ContentMarginTop = 5;
        statsStyle.ContentMarginBottom = 5;
        statsStyle.ContentMarginLeft = 10;
        _matchStatsPanel = new PanelContainer
        {
            Name = "MatchStatsPill",
            AnchorLeft = 0f,
            AnchorRight = 0f,
            AnchorTop = 0f,
            AnchorBottom = 0f,
            OffsetLeft = 16,
            OffsetRight = 344,
            OffsetTop = 12,
            OffsetBottom = 40,
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _matchStatsPanel.AddThemeStyleboxOverride("panel", statsStyle);
        AddChild(_matchStatsPanel);

        _matchStatsLabel = new Label
        {
            Name = "MatchStatsLabel",
            Text = string.Empty,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            CustomMinimumSize = new Vector2(300, 0),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        UiTheme.Style(_matchStatsLabel, UiTheme.Label, 10, UiTheme.TextSecondary);
        _matchStatsLabel.AddThemeConstantOverride("line_spacing", 1);
        _matchStatsPanel.AddChild(_matchStatsLabel);

        _homeFieldPressureCue = new HomeFieldPressureCue(this);

        // 1d. Top-right scoring-drive card (GF-04): compact TD/FG drive summary with team crest, plays, yards, TOP.
        // Positioned in the top-right gutter (clear of top-center scorebug/banner and bottom extra-point setup).
        (_scoringDrivePanel, _scoringDriveStyle, _scoringDriveCrest, _scoringDriveTitleLabel, _scoringDriveTeamLabel,
            _scoringDrivePlaysValue, _scoringDrivePlaysUnit, _scoringDriveYardsValue, _scoringDriveTopValue) =
            BuildScoringDriveCard();

        // 2. Result / big-play banner: compact broadcast ribbon cleanly below the scorebug.
        _bannerStyle = UiTheme.Panel(UiTheme.Gold, accentWidth: 4, background: new Color("#0a101be6"));
        _bannerStyle.ContentMarginLeft = 22;
        _bannerStyle.ContentMarginRight = 22;
        _bannerStyle.ContentMarginTop = 5;
        _bannerStyle.ContentMarginBottom = 6;

        _bannerPanel = new PanelContainer
        {
            Name = "BroadcastBanner",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            OffsetLeft = -210,
            OffsetRight = 210,
            OffsetTop = 74,
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _bannerPanel.AddThemeStyleboxOverride("panel", _bannerStyle);
        AddChild(_bannerPanel);

        var bannerVbox = new VBoxContainer();
        bannerVbox.AddThemeConstantOverride("separation", 1);
        _bannerPanel.AddChild(bannerVbox);

        _bannerTitle = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        UiTheme.Style(_bannerTitle, UiTheme.Display, 22, UiTheme.TextPrimary, uppercase: true);
        bannerVbox.AddChild(_bannerTitle);

        _bannerDetail = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        UiTheme.Style(_bannerDetail, UiTheme.Label, 11, UiTheme.TextSecondary, uppercase: true);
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
    internal string PlayClockText => _playClockLabel.Text;
    internal PlayClockVisualState PlayClockStateForCheck => _lastPlayClockState;
    internal string DownDistanceText => _downDistanceLabel.Text;
    internal string AwayPossessionText => _awayPossDot.Text;
    internal string HomePossessionText => _homePossDot.Text;
    internal string AwayTimeoutsText => _awayTimeoutsLabel.Text;
    internal string HomeTimeoutsText => _homeTimeoutsLabel.Text;
    internal bool IsIdentityCueVisible => _identityPanel.Visible;
    internal string ControlledIdentityText => _identityControlledLabel.Text;
    internal string CarrierIdentityText => _identityCarrierLabel.Text;
    internal double IdentityStaminaValue => _identityStaminaBar.Value;
    internal string IdentityConditionText => _identityConditionLabel.Text;
    internal bool IsMatchStatsVisible => _matchStatsPanel.Visible;
    internal string MatchStatsText => _matchStatsLabel.Text;
    internal bool ShowDeveloperHudEnabled => _feel.ShowDeveloperHud;
    internal bool IsHomeFieldPressureCueVisible => _homeFieldPressureCue.Visible;
    internal string HomeFieldPressureCueText => _homeFieldPressureCue.Text;
    internal bool IsFirstDownFlashVisible => _firstDownFlashTimer > 0;
    internal double FirstDownFlashRemainingSeconds => _firstDownFlashTimer;
    internal bool IsScoringDriveCardVisible => _scoringDrivePanel.Visible;
    internal ScoringDriveCardData? ActiveScoringDriveCard => _activeScoringDriveCard;
    internal bool HasScoringDriveCrestTexture =>
        _scoringDriveCrest.Texture is { } texture && texture.GetWidth() > 0 && texture.GetHeight() > 0;
    internal string ScoringDriveHeadlineText => _scoringDriveTitleLabel.Text;
    internal string ScoringDriveTeamText => _scoringDriveTeamLabel.Text;
    internal string ScoringDrivePlaysText => _scoringDrivePlaysValue.Text;
    internal string ScoringDrivePlaysUnitText => _scoringDrivePlaysUnit.Text;
    internal string ScoringDriveYardsText => _scoringDriveYardsValue.Text;
    internal string ScoringDriveTopText => _scoringDriveTopValue.Text;
    internal Rect2 ScoringDriveRectForCheck => _scoringDrivePanel.GetGlobalRect();
    internal bool BannerVisible => _bannerPanel.Visible;
    internal string BannerTitleText => _bannerTitle.Text;
    internal string BannerDetailText => _bannerDetail.Text;
    internal ExhibitionResultCue? LastDisplayedCue { get; private set; }

    /// <summary>Applies presentation HUD preferences from <see cref="GameplayFeelConfig"/> (GF-02).</summary>
    public void ApplyFeelConfig(GameplayFeelConfig feel)
    {
        ArgumentNullException.ThrowIfNull(feel);
        _feel = feel;
        RefreshMatchStatsPanel();
    }

    public override void _Process(double delta)
    {
        AdvanceNotifications(delta);
    }

    /// <summary>Clears a notification whose timer already expired. Safe to call from phase transitions.</summary>
    public void ClearExpiredNotifications()
    {
        if (_bannerTimer <= 0 && _bannerPanel.Visible)
        {
            HideBannerCore();
        }

        if (_firstDownFlashTimer <= 0 && _downDistanceStripStyle.BgColor.A > 0f)
        {
            HideFirstDownFlash();
        }

        if (_scoringDriveTimer <= 0 && _scoringDrivePanel.Visible)
        {
            HideScoringDriveCard();
        }
    }

    internal void AdvanceNotificationsForCheck(double delta) => AdvanceNotifications(delta);

    internal Rect2 ScorebugRectForCheck => _scorebugPanel.GetGlobalRect();

    /// <summary>Visible HUD surfaces and their screen rects, for the review overlap audit.</summary>
    internal IEnumerable<(string Name, Rect2 Rect)> VisibleSurfacesForCheck()
    {
        foreach ((string name, Control control) in new (string, Control)[]
                 {
                     ("scorebug", _scorebugPanel), ("banner", _bannerPanel), ("ticker", _matchStatsPanel),
                     ("scoring-drive", _scoringDrivePanel), ("player-card", _identityPanel),
                     ("pressure-cue", _homeFieldPressureCue.Panel)
                 })
        {
            if (control.IsVisibleInTree())
            {
                yield return (name, control.GetGlobalRect());
            }
        }
    }

    /// <summary>
    /// The caller sheet carries the same drive line as the top-left ticker, so the ticker steps aside while the sheet
    /// is up and its slot goes to the caller's previous-play card. Opening the caller sheet also dismisses any
    /// lingering scoring-drive card before extra-point / next-play selection.
    /// </summary>
    public void SetMatchStatsSuppressed(bool suppressed)
    {
        _matchStatsSuppressed = suppressed;
        RefreshMatchStatsPanel();
        if (suppressed)
        {
            HideScoringDriveCard();
        }
    }

    private void AdvanceNotifications(double delta)
    {
        if (!double.IsFinite(delta) || delta <= 0)
        {
            return;
        }

        if (_bannerTimer > 0)
        {
            _bannerElapsed += delta;
            _bannerTimer -= delta;
            if (_bannerTimer <= 0)
            {
                HideBannerCore();
            }
            else
            {
                float fadeIn = (float)Math.Clamp(_bannerElapsed / 0.14, 0.0, 1.0);
                float fadeOut = (float)Math.Clamp(_bannerTimer / 0.28, 0.0, 1.0);
                float alpha = MathF.Min(fadeIn, fadeOut);
                _bannerPanel.Modulate = new Color(1f, 1f, 1f, alpha);
            }
        }

        if (_firstDownFlashTimer > 0)
        {
            _firstDownFlashElapsed += delta;
            _firstDownFlashTimer -= delta;
            if (_firstDownFlashTimer <= 0)
            {
                HideFirstDownFlash();
            }
            else
            {
                float fadeIn = (float)Math.Clamp(_firstDownFlashElapsed / 0.08, 0.0, 1.0);
                float fadeOut = (float)Math.Clamp(_firstDownFlashTimer / 0.25, 0.0, 1.0);
                float strength = MathF.Min(fadeIn, fadeOut);
                _downDistanceStripStyle.BgColor = new Color(
                    _firstDownFlashColor.R, _firstDownFlashColor.G, _firstDownFlashColor.B, 0.92f * strength);
                Color labelColor = strength >= 0.35f
                    ? UiTheme.ContrastOn(_firstDownFlashColor)
                    : UiTheme.TextPrimary;
                _downDistanceLabel.AddThemeColorOverride("font_color", labelColor);
            }
        }

        if (_scoringDriveTimer > 0)
        {
            _scoringDriveElapsed += delta;
            _scoringDriveTimer -= delta;
            if (_scoringDriveTimer <= 0)
            {
                HideScoringDriveCard();
            }
            else
            {
                float fadeIn = (float)Math.Clamp(_scoringDriveElapsed / 0.14, 0.0, 1.0);
                float fadeOut = (float)Math.Clamp(_scoringDriveTimer / 0.28, 0.0, 1.0);
                float alpha = MathF.Min(fadeIn, fadeOut);
                _scoringDrivePanel.Modulate = new Color(1f, 1f, 1f, alpha);
            }
        }
    }

    public void UpdateScoreboard(ExhibitionSnapshot snapshot, TeamDefinition home, TeamDefinition away)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        int maxTimeouts = snapshot.GameClock.IsOvertime
            ? snapshot.Config.Ruleset.OvertimeTimeouts
            : snapshot.Config.Ruleset.TimeoutsPerHalf;
        bool awayHasBall = snapshot.Possession == TeamSide.Away;
        bool homeHasBall = snapshot.Possession == TeamSide.Home;

        _awayAccentBar.Color = new Color(away.PrimaryColorHex);
        _awayAbbrLabel.Text = away.Abbreviation;
        _awayAbbrLabel.AddThemeColorOverride("font_color", UiTheme.ContrastOn(_awayAccentBar.Color.Darkened(0.22f)));
        _awayScoreLabel.Text = snapshot.Score.AwayScore.ToString(CultureInfo.InvariantCulture);
        _awayTimeoutsLabel.Text = FormatTimeoutPips(snapshot.Score.AwayTimeouts, maxTimeouts);
        _awayTimeoutsLabel.AddThemeColorOverride("font_color",
            snapshot.Score.AwayTimeouts > 0 ? UiTheme.Gold : UiTheme.TextMuted);
        _awayPossDot.Text = awayHasBall ? "▶" : " ";
        _awayScoreLabel.AddThemeColorOverride("font_color", awayHasBall ? UiTheme.TextPrimary : UiTheme.TextSecondary);

        _homeAccentBar.Color = new Color(home.PrimaryColorHex);
        _homeAbbrLabel.Text = home.Abbreviation;
        _homeAbbrLabel.AddThemeColorOverride("font_color", UiTheme.ContrastOn(_homeAccentBar.Color.Darkened(0.22f)));
        _homeScoreLabel.Text = snapshot.Score.HomeScore.ToString(CultureInfo.InvariantCulture);
        _homeTimeoutsLabel.Text = FormatTimeoutPips(snapshot.Score.HomeTimeouts, maxTimeouts);
        _homeTimeoutsLabel.AddThemeColorOverride("font_color",
            snapshot.Score.HomeTimeouts > 0 ? UiTheme.Gold : UiTheme.TextMuted);
        _homePossDot.Text = homeHasBall ? "▶" : " ";
        _homeScoreLabel.AddThemeColorOverride("font_color", homeHasBall ? UiTheme.TextPrimary : UiTheme.TextSecondary);

        string quarterLabel = snapshot.GameClock.IsOvertime
            ? string.Create(CultureInfo.InvariantCulture, $"OT{snapshot.GameClock.OvertimePeriod}")
            : string.Create(CultureInfo.InvariantCulture, $"Q{snapshot.GameClock.Quarter}");
        int clockSecs = Math.Max(0, (snapshot.GameClock.RemainingTicks + 59) / 60);
        _quarterClockLabel.Text = string.Create(CultureInfo.InvariantCulture,
            $"{quarterLabel}  {clockSecs / 60:00}:{clockSecs % 60:00}");

        PlayClockCue playClock = SituationDisplayFormatter.FormatPlayClock(snapshot.PlayClock, snapshot.Phase);
        _lastPlayClockState = playClock.State;
        _playClockLabel.Text = playClock.Text;
        (Color clockFg, Color clockBg) = playClock.State switch
        {
            PlayClockVisualState.ActiveUrgent => (UiTheme.TextPrimary, UiTheme.Danger),
            PlayClockVisualState.ActiveWarning => (UiTheme.TextOnLight, UiTheme.Warning),
            PlayClockVisualState.ActiveNormal => (UiTheme.Gold, new Color("#00000000")),
            PlayClockVisualState.StoppedHolding => (UiTheme.TextSecondary, new Color("#00000000")),
            _ => (UiTheme.TextMuted, new Color("#00000000"))
        };
        _playClockLabel.AddThemeColorOverride("font_color", clockFg);
        _playClockStyle.BgColor = clockBg;

        _currentDownDistanceText = snapshot.Phase == ExhibitionPhase.Final
            ? "FINAL"
            : snapshot.Phase == ExhibitionPhase.Halftime
                ? "HALFTIME"
                : SituationDisplayFormatter.FormatDownDistance(snapshot);
        if (_firstDownFlashTimer <= 0)
        {
            _downDistanceLabel.Text = _currentDownDistanceText;
        }

        // GF-04: ensure the scoring-drive card clears before extra-point setup, pre-snap, live play, or modals.
        bool dismissScoringCard =
            (snapshot.Phase == ExhibitionPhase.PlaySelection && snapshot.DownDistance.IsTryAttempt) ||
            (snapshot.Phase is ExhibitionPhase.PreSnap or ExhibitionPhase.LivePlay && snapshot.KickLive?.Outcome is null) ||
            snapshot.Phase is ExhibitionPhase.Halftime or ExhibitionPhase.Final or ExhibitionPhase.CoinToss or
                ExhibitionPhase.OvertimeCoinToss;
        if (dismissScoringCard)
        {
            HideScoringDriveCard();
        }

        _homeFieldPressureCue.Sync(snapshot);
    }

    internal void UpdateMatchStats(
        ExhibitionSnapshot snapshot,
        ExhibitionBoxScore boxScore,
        DriveSummary? activeDrive,
        TeamDefinition home,
        TeamDefinition away)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(boxScore);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);

        _latestBoxScore = boxScore;
        _latestHomeTeam = home;
        _latestAwayTeam = away;

        bool show = snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap or
            ExhibitionPhase.LivePlay or ExhibitionPhase.DeadBall or ExhibitionPhase.BetweenPlays or
            ExhibitionPhase.PenaltyEnforcement or ExhibitionPhase.QuarterBreak;
        _matchStatsWanted = show;
        _latestMatchStatsText = show
            ? ExhibitionResultCueProjector.FormatMatchStatsStrip(
                snapshot, boxScore, activeDrive, home, away, showDeveloperReadouts: true)
            : string.Empty;
        RefreshMatchStatsPanel();

        if (_pendingScoringDrive is { } pending &&
            ExhibitionResultCueProjector.FindScoringDriveCard(
                boxScore, pending.Scorer, pending.DriveNumber, pending.Category, home, away) is { } resolvedCard)
        {
            _pendingScoringDrive = null;
            ShowScoringDriveCard(resolvedCard, pending.DurationSeconds);
        }
    }

    private void RefreshMatchStatsPanel()
    {
        bool visible = _matchStatsWanted && !_matchStatsSuppressed && _feel.ShowDeveloperHud;
        _matchStatsPanel.Visible = visible;
        _matchStatsLabel.Text = visible ? _latestMatchStatsText : string.Empty;
    }

    internal void UpdatePlayerIdentity(
        ActorRosterIdentity? controlled,
        ActorRosterIdentity? carrier,
        bool controllingDefense,
        bool visible,
        string leverage = "")
    {
        if (!visible || (controlled is null && carrier is null))
        {
            _identityPanel.Visible = false;
            return;
        }

        _identityPanel.Visible = true;
        _identityStyle.BorderColor = controllingDefense ? UiTheme.Defense : UiTheme.Offense;
        bool samePlayer = controlled is not null && carrier is not null &&
            controlled.SlotPlayerId == carrier.SlotPlayerId;

        if (controlled is not null)
        {
            _identityControlledLabel.Text = controlled.FormatHudBadge(isControlled: true, isBallCarrier: samePlayer);
            _identityControlledLabel.Visible = true;
        }
        else
        {
            _identityControlledLabel.Visible = false;
        }

        if (carrier is not null && !samePlayer)
        {
            _identityCarrierLabel.Text = carrier.FormatHudBadge(isControlled: false, isBallCarrier: true);
            _identityCarrierLabel.Visible = true;
        }
        else
        {
            _identityCarrierLabel.Visible = false;
        }

        ActorRosterIdentity primary = (controlled ?? carrier)!;
        float stamina = Math.Clamp(primary.Stamina, 0f, 1f);
        int pct = Math.Clamp((int)MathF.Round(stamina * 100f), 0, 100);
        _identityStaminaBar.Value = pct;
        _identityStaminaLabel.Text = string.Create(CultureInfo.InvariantCulture, $"{pct}%");
        Color staminaColor = pct <= 28 ? UiTheme.Danger : pct <= 60 ? UiTheme.Gold : UiTheme.Positive;
        _identityStaminaLabel.AddThemeColorOverride("font_color", staminaColor);
        _identityStaminaFill.BgColor = staminaColor;
        string condition = primary.FormatConditionDetail();
        _identityConditionLabel.Text = leverage.Length > 0 ? $"{condition}  ·  {leverage}" : condition;
        _identityConditionLabel.AddThemeColorOverride("font_color",
            primary.Substitution is not null || pct <= 28 ? UiTheme.Gold : UiTheme.TextSecondary);
    }

    internal void ShowResultCue(ExhibitionResultCue cue)
    {
        ArgumentNullException.ThrowIfNull(cue);
        LastDisplayedCue = cue;

        switch (ExhibitionResultCueProjector.PresentationFor(cue.Category))
        {
            case ResultCuePresentation.CenterBanner:
                HideFirstDownFlash();
                HideScoringDriveCard();
                ShowBanner(cue.Title, cue.Detail, cue.AccentColor, cue.DurationSeconds, isResultCue: true);
                break;
            case ResultCuePresentation.ScorebugStripFlash:
                HideBannerCore();
                HideScoringDriveCard();
                ShowFirstDownFlash(cue);
                break;
            default:
                if (cue.IsPlayResult)
                {
                    HideBannerCore();
                    HideFirstDownFlash();
                    HideScoringDriveCard();
                }

                break;
        }

        if (cue.Category is ResultCueCategory.Touchdown or ResultCueCategory.FieldGoalGood)
        {
            if (cue.ScoringDrive is { } card)
            {
                ShowScoringDriveCard(card, cue.DurationSeconds);
            }
            else if (cue.Category == ResultCueCategory.FieldGoalGood &&
                     cue.ScoringTeam is { } scorer &&
                     cue.DriveNumber is { } driveNumber)
            {
                if (_latestBoxScore is not null && _latestHomeTeam is not null && _latestAwayTeam is not null &&
                    ExhibitionResultCueProjector.FindScoringDriveCard(
                        _latestBoxScore, scorer, driveNumber, cue.Category, _latestHomeTeam, _latestAwayTeam) is { } resolved)
                {
                    ShowScoringDriveCard(resolved, cue.DurationSeconds);
                }
                else
                {
                    _pendingScoringDrive = (scorer, driveNumber, cue.Category, cue.DurationSeconds);
                }
            }
        }
    }

    private void ShowFirstDownFlash(ExhibitionResultCue cue)
    {
        double duration = double.IsFinite(cue.DurationSeconds) && cue.DurationSeconds > 0
            ? Math.Min(cue.DurationSeconds, ExhibitionResultCueProjector.FirstDownFlashMaxDurationSeconds)
            : ExhibitionResultCueProjector.FirstDownFlashMaxDurationSeconds;
        _firstDownFlashColor = cue.AccentColor;
        _firstDownFlashTimer = duration;
        _firstDownFlashElapsed = 0;
        _downDistanceStripStyle.BgColor = new Color(
            _firstDownFlashColor.R, _firstDownFlashColor.G, _firstDownFlashColor.B, 0.92f);
        _downDistanceLabel.AddThemeColorOverride("font_color", UiTheme.ContrastOn(_firstDownFlashColor));
        _downDistanceLabel.Text = "FIRST DOWN!";
    }

    private void HideFirstDownFlash()
    {
        _firstDownFlashTimer = 0;
        _firstDownFlashElapsed = 0;
        _downDistanceStripStyle.BgColor = new Color("#00000000");
        _downDistanceLabel.AddThemeColorOverride("font_color", UiTheme.TextPrimary);
        _downDistanceLabel.Text = _currentDownDistanceText;
    }

    private void ShowScoringDriveCard(ScoringDriveCardData card, double durationSeconds)
    {
        _activeScoringDriveCard = card;
        _pendingScoringDrive = null;
        Color accent = new(card.Team.PrimaryColorHex);
        _scoringDriveStyle.BorderColor = accent;
        _scoringDriveCrest.Texture = GetOrLoadTeamCrest(card.Team);
        _scoringDriveTitleLabel.Text = card.Headline;
        _scoringDriveTitleLabel.AddThemeColorOverride("font_color", UiTheme.Gold);
        _scoringDriveTeamLabel.Text = card.Team.Abbreviation;
        _scoringDrivePlaysValue.Text = card.PlaysText;
        _scoringDrivePlaysUnit.Text = card.PlaysUnitText;
        _scoringDriveYardsValue.Text = card.YardsText;
        _scoringDriveTopValue.Text = card.TimeOfPossessionText;
        _scoringDrivePanel.Modulate = Colors.White;
        _scoringDrivePanel.Visible = true;
        _scoringDriveTimer = double.IsFinite(durationSeconds) && durationSeconds > 0 ? durationSeconds : 2.6;
        _scoringDriveElapsed = 0;
    }

    internal void HideScoringDriveCard()
    {
        _scoringDrivePanel.Visible = false;
        _scoringDrivePanel.Modulate = Colors.White;
        _scoringDriveTimer = 0;
        _scoringDriveElapsed = 0;
        _activeScoringDriveCard = null;
        _pendingScoringDrive = null;
    }

    private Texture2D GetOrLoadTeamCrest(TeamDefinition team)
    {
        if (_teamCrestCache.TryGetValue(team.Id, out Texture2D? cached))
        {
            return cached;
        }

        Texture2D loaded = ExhibitionMenuUi.LoadTeamLogoTexture(team);
        _teamCrestCache[team.Id] = loaded;
        return loaded;
    }

    public void ShowBanner(string title, string detail, Color accent, double durationSeconds = 2.2,
        bool isResultCue = false)
    {
        _bannerStyle.BorderColor = accent;
        _bannerTitle.Text = title;
        _bannerDetail.Text = detail;
        _bannerDetail.Visible = !string.IsNullOrWhiteSpace(detail);
        _bannerPanel.Visible = true;
        _bannerPanel.Modulate = Colors.White;
        _bannerTimer = durationSeconds;
        _bannerDuration = durationSeconds;
        _bannerElapsed = 0;
        _bannerIsResultCue = isResultCue;
    }

    /// <summary>
    /// Smoothly dismisses a lingering play-result banner when the next play reaches its set pre-snap alignment,
    /// without disturbing active pre-snap adjustment cues (audibles, hot routes, defender steps).
    /// </summary>
    public void DismissStaleResultBanner()
    {
        if (_bannerPanel.Visible && _bannerIsResultCue && _bannerTimer > 0.25)
        {
            _bannerTimer = 0.25;
        }

        if (_scoringDrivePanel.Visible)
        {
            HideScoringDriveCard();
        }
    }

    public void HideBanner()
    {
        HideBannerCore();
        HideFirstDownFlash();
        HideScoringDriveCard();
    }

    private void HideBannerCore()
    {
        _bannerPanel.Visible = false;
        _bannerPanel.Modulate = Colors.White;
        _bannerTimer = 0;
        _bannerDuration = 0;
        _bannerElapsed = 0;
        _bannerIsResultCue = false;
        _bannerTitle.Text = string.Empty;
        _bannerDetail.Text = string.Empty;
    }

    public void ResetTransientState()
    {
        HideBanner();
        HideCoinToss();
        HidePenaltyPrompt();
        HideHalftime();
        HidePostgame();
        LastDisplayedCue = null;
        _identityPanel.Visible = false;
        _latestMatchStatsText = string.Empty;
        _latestBoxScore = null;
        _latestHomeTeam = null;
        _latestAwayTeam = null;
        _matchStatsWanted = false;
        RefreshMatchStatsPanel();
        _homeFieldPressureCue.Hide();
    }

    public void ShowCoinToss(TeamDefinition awayTeam, bool isOvertime)
    {
        ArgumentNullException.ThrowIfNull(awayTeam);
        HideBanner();
        HidePenaltyPrompt();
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
        _halftimeStatsLabel.Text = FormatStatTable(away.Abbreviation, home.Abbreviation,
        [
            ("TOTAL YARDS", Whole(boxScore.Away.TotalYards), Whole(boxScore.Home.TotalYards)),
            ("PASSING YARDS", Whole(boxScore.Away.NetPassingYards), Whole(boxScore.Home.NetPassingYards)),
            ("RUSHING YARDS", Whole(boxScore.Away.RushingYards), Whole(boxScore.Home.RushingYards)),
            ("FIRST DOWNS", boxScore.Away.FirstDowns.ToString(CultureInfo.InvariantCulture),
                boxScore.Home.FirstDowns.ToString(CultureInfo.InvariantCulture)),
            ("TURNOVERS", boxScore.Away.Turnovers.ToString(CultureInfo.InvariantCulture),
                boxScore.Home.Turnovers.ToString(CultureInfo.InvariantCulture)),
            ("PENALTIES", boxScore.Away.Penalties.ToString(CultureInfo.InvariantCulture),
                boxScore.Home.Penalties.ToString(CultureInfo.InvariantCulture))
        ]);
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

    private (PanelContainer Panel, StyleBoxFlat Style, TextureRect Crest, Label Title, Label TeamAbbr,
        Label PlaysValue, Label PlaysUnit, Label YardsValue, Label TopValue) BuildScoringDriveCard()
    {
        StyleBoxFlat style = UiTheme.Panel(UiTheme.Gold, accentWidth: 4, background: new Color("#0a101be8"));
        style.ContentMarginLeft = 12;
        style.ContentMarginRight = 14;
        style.ContentMarginTop = 8;
        style.ContentMarginBottom = 8;

        var panel = new PanelContainer
        {
            Name = "ScoringDriveCard",
            AnchorLeft = 1f,
            AnchorRight = 1f,
            AnchorTop = 0f,
            AnchorBottom = 0f,
            OffsetLeft = -316,
            OffsetRight = -16,
            OffsetTop = 12,
            OffsetBottom = 96,
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        panel.AddThemeStyleboxOverride("panel", style);
        AddChild(panel);

        var row = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", 12);
        panel.AddChild(row);

        var crest = new TextureRect
        {
            Name = "ScoringDriveCrest",
            CustomMinimumSize = new Vector2(44, 44),
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        row.AddChild(crest);

        var body = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        body.AddThemeConstantOverride("separation", 4);
        row.AddChild(body);

        var header = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        header.AddThemeConstantOverride("separation", 6);
        body.AddChild(header);

        Label title = UiTheme.Text("SCORING DRIVE", UiTheme.Label, 10, UiTheme.Gold, uppercase: true);
        title.Name = "ScoringDriveTitle";
        title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        header.AddChild(title);

        Label teamAbbr = UiTheme.Text(string.Empty, UiTheme.Heading, 11, UiTheme.TextSecondary, uppercase: true);
        teamAbbr.Name = "ScoringDriveTeamAbbr";
        teamAbbr.HorizontalAlignment = HorizontalAlignment.Right;
        header.AddChild(teamAbbr);

        var metrics = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        metrics.AddThemeConstantOverride("separation", 14);
        body.AddChild(metrics);

        (Label playsValue, Label playsUnit) = AddDriveMetricColumn(metrics, "ScoringDrivePlays", "0", "PLAYS");
        (Label yardsValue, _) = AddDriveMetricColumn(metrics, "ScoringDriveYards", "0", "YARDS");
        (Label topValue, _) = AddDriveMetricColumn(metrics, "ScoringDriveTop", "0:00", "TIME");

        return (panel, style, crest, title, teamAbbr, playsValue, playsUnit, yardsValue, topValue);
    }

    private static (Label Value, Label Unit) AddDriveMetricColumn(
        HBoxContainer parent, string namePrefix, string initialValue, string unitText)
    {
        var col = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        col.AddThemeConstantOverride("separation", 0);
        parent.AddChild(col);

        Label value = UiTheme.Text(initialValue, UiTheme.Display, 18, UiTheme.TextPrimary);
        value.Name = $"{namePrefix}Value";
        col.AddChild(value);

        Label unit = UiTheme.Text(unitText, UiTheme.Label, 9, UiTheme.TextMuted, uppercase: true);
        unit.Name = $"{namePrefix}Unit";
        col.AddChild(unit);

        return (value, unit);
    }

    private static (ColorRect Accent, Label PossDot, Label Abbr, Label Score)
        BuildTeamBugSlot(HBoxContainer parent, string abbr, bool mirrored)
    {
        // Team-color block carrying the abbreviation and possession marker.
        var block = new Control
        {
            CustomMinimumSize = new Vector2(92, 36),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        var accent = new ColorRect
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            Color = new Color("#4ebaff"),
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        block.AddChild(accent);
        // Soft inner shade keeps bright team colors from overpowering the bug.
        block.AddChild(new ColorRect
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            Color = new Color(0, 0, 0, 0.22f),
            MouseFilter = Control.MouseFilterEnum.Ignore
        });

        var inner = new HBoxContainer
        {
            AnchorRight = 1,
            AnchorBottom = 1,
            OffsetLeft = 8,
            OffsetRight = -8,
            Alignment = mirrored ? BoxContainer.AlignmentMode.End : BoxContainer.AlignmentMode.Begin,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        inner.AddThemeConstantOverride("separation", 4);
        block.AddChild(inner);

        Label possDot = UiTheme.Text(" ", UiTheme.Heading, 11, UiTheme.Gold);
        possDot.VerticalAlignment = VerticalAlignment.Center;
        possDot.CustomMinimumSize = new Vector2(10, 0);
        Label abbrLabel = UiTheme.Text(abbr, UiTheme.Heading, 17, UiTheme.TextPrimary);
        abbrLabel.VerticalAlignment = VerticalAlignment.Center;
        if (mirrored)
        {
            inner.AddChild(abbrLabel);
            inner.AddChild(possDot);
        }
        else
        {
            inner.AddChild(possDot);
            inner.AddChild(abbrLabel);
        }

        Label scoreLabel = UiTheme.Text("0", UiTheme.Display, 26, UiTheme.TextPrimary);
        scoreLabel.CustomMinimumSize = new Vector2(58, 0);
        scoreLabel.HorizontalAlignment = HorizontalAlignment.Center;
        scoreLabel.VerticalAlignment = VerticalAlignment.Center;

        if (mirrored)
        {
            parent.AddChild(scoreLabel);
            parent.AddChild(block);
        }
        else
        {
            parent.AddChild(block);
            parent.AddChild(scoreLabel);
        }

        return (accent, possDot, abbrLabel, scoreLabel);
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

        var card = new PanelContainer { CustomMinimumSize = new Vector2(520, 0) };
        card.AddThemeStyleboxOverride("panel", ExhibitionMenuUi.CreatePanelStyle(UiTheme.Gold));
        center.AddChild(card);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 12);
        card.AddChild(vbox);

        vbox.AddChild(ModalKicker("PREGAME"));
        var title = new Label { Text = "OPENING COIN TOSS", HorizontalAlignment = HorizontalAlignment.Center };
        UiTheme.Style(title, UiTheme.Display, 24, UiTheme.TextPrimary, uppercase: true);
        vbox.AddChild(title);

        var callLabel = new Label { Text = "1 · Call the coin", HorizontalAlignment = HorizontalAlignment.Center };
        UiTheme.Style(callLabel, UiTheme.Label, 11, UiTheme.TextSecondary, uppercase: true);
        vbox.AddChild(callLabel);

        var callRow = new HBoxContainer();
        callRow.AddThemeConstantOverride("separation", 10);
        vbox.AddChild(callRow);

        Button heads = ExhibitionMenuUi.CreateMenuButton("HEADS");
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

        var choiceLabel = new Label { Text = "2 · If you win, choose", HorizontalAlignment = HorizontalAlignment.Center };
        UiTheme.Style(choiceLabel, UiTheme.Label, 11, UiTheme.TextSecondary, uppercase: true);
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
        _headsBtn.Text = _selectedCall == CoinTossCall.Heads ? "● HEADS" : "HEADS";
        _tailsBtn.Text = _selectedCall == CoinTossCall.Tails ? "● TAILS" : "TAILS";
        ApplySelectedChoiceStyle(_headsBtn, _selectedCall == CoinTossCall.Heads);
        ApplySelectedChoiceStyle(_tailsBtn, _selectedCall == CoinTossCall.Tails);
    }

    /// <summary>Selected choice reads as a white broadcast selector with ink text.</summary>
    private static void ApplySelectedChoiceStyle(Button button, bool selected)
    {
        if (selected)
        {
            button.AddThemeStyleboxOverride("normal", UiTheme.ButtonFill(UiTheme.TextPrimary));
            button.AddThemeStyleboxOverride("hover", UiTheme.ButtonFill(UiTheme.TextPrimary));
            button.AddThemeColorOverride("font_color", UiTheme.TextOnLight);
            button.AddThemeColorOverride("font_hover_color", UiTheme.TextOnLight);
            button.AddThemeColorOverride("font_focus_color", UiTheme.TextOnLight);
        }
        else
        {
            button.RemoveThemeStyleboxOverride("normal");
            button.RemoveThemeStyleboxOverride("hover");
            button.RemoveThemeColorOverride("font_color");
            button.RemoveThemeColorOverride("font_hover_color");
            button.RemoveThemeColorOverride("font_focus_color");
        }
    }

    /// <summary>Small tracked caps line above a modal title.</summary>
    private static Label ModalKicker(string text)
    {
        Label kicker = UiTheme.Text(text, UiTheme.Label, 10, UiTheme.Accent, uppercase: true);
        kicker.HorizontalAlignment = HorizontalAlignment.Center;
        return kicker;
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
        StyleBoxFlat style = ExhibitionMenuUi.CreatePanelStyle(new Color("#ffd400"));
        style.BorderWidthTop = 5;
        style.ContentMarginTop = 14;
        style.ContentMarginBottom = 14;
        panel.AddThemeStyleboxOverride("panel", style);
        AddChild(panel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 8);
        panel.AddChild(vbox);

        var title = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        UiTheme.Style(title, UiTheme.Display, 20, new Color("#ffd400"), uppercase: true);
        vbox.AddChild(title);

        var detail = new Label { HorizontalAlignment = HorizontalAlignment.Center, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        UiTheme.Style(detail, UiTheme.Body, 13, UiTheme.TextPrimary);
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
            Color = new Color(UiTheme.Ink, 0.82f),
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

        var card = new PanelContainer { CustomMinimumSize = new Vector2(400, 0) };
        card.AddThemeStyleboxOverride("panel", ExhibitionMenuUi.CreatePanelStyle(UiTheme.Accent));
        center.AddChild(card);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 12);
        card.AddChild(vbox);

        vbox.AddChild(ModalKicker("EXHIBITION"));
        var title = new Label { Text = "GAME PAUSED", HorizontalAlignment = HorizontalAlignment.Center };
        UiTheme.Style(title, UiTheme.Display, 30, UiTheme.TextPrimary, uppercase: true);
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

        var card = new PanelContainer { CustomMinimumSize = new Vector2(600, 0) };
        card.AddThemeStyleboxOverride("panel", ExhibitionMenuUi.CreateModalStyle(UiTheme.Gold));
        center.AddChild(card);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 12);
        card.AddChild(vbox);

        vbox.AddChild(ModalKicker("END OF 2ND QUARTER"));
        var title = new Label { Text = "HALFTIME SUMMARY", HorizontalAlignment = HorizontalAlignment.Center };
        UiTheme.Style(title, UiTheme.Display, 30, UiTheme.TextPrimary, uppercase: true);
        vbox.AddChild(title);

        var score = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        UiTheme.Style(score, UiTheme.Heading, 18, UiTheme.TextPrimary, uppercase: true);
        vbox.AddChild(score);

        var stats = new RichTextLabel
        {
            Name = "HalftimeStatTable",
            CustomMinimumSize = new Vector2(0, 200),
            FitContent = true,
            ScrollActive = false,
            BbcodeEnabled = true
        };
        stats.AddThemeFontOverride("normal_font", UiTheme.Body);
        stats.AddThemeFontOverride("bold_font", UiTheme.Display);
        stats.AddThemeFontSizeOverride("normal_font_size", 14);
        stats.AddThemeFontSizeOverride("bold_font_size", 18);
        stats.AddThemeConstantOverride("table_h_separation", 18);
        stats.AddThemeConstantOverride("table_v_separation", 6);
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

        var card = new PanelContainer { CustomMinimumSize = new Vector2(820, 580) };
        card.AddThemeStyleboxOverride("panel", ExhibitionMenuUi.CreateModalStyle(UiTheme.Accent));
        center.AddChild(card);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 10);
        card.AddChild(vbox);

        vbox.AddChild(ModalKicker("POSTGAME · BOX SCORE"));
        var title = new Label { Text = "FINAL", HorizontalAlignment = HorizontalAlignment.Center };
        UiTheme.Style(title, UiTheme.Display, 26, UiTheme.TextPrimary, uppercase: true);
        vbox.AddChild(title);

        var scoreRow = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        scoreRow.AddThemeConstantOverride("separation", 16);
        vbox.AddChild(scoreRow);

        var awayLogo = new TextureRect
        {
            CustomMinimumSize = new Vector2(72, 72),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered
        };
        scoreRow.AddChild(awayLogo);

        var score = new Label { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        UiTheme.Style(score, UiTheme.Display, 40, UiTheme.TextPrimary);
        scoreRow.AddChild(score);

        var homeLogo = new TextureRect
        {
            CustomMinimumSize = new Vector2(72, 72),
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
        report.AddThemeFontSizeOverride("normal_font_size", 13);
        report.AddThemeColorOverride("default_color", UiTheme.TextSecondary);
        var reportStyle = UiTheme.Tile(new Color("#ffffff08"), UiTheme.Hairline, borderWidth: 1, margin: 12);
        report.AddThemeStyleboxOverride("normal", reportStyle);
        vbox.AddChild(report);

        var exportStatus = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        UiTheme.Style(exportStatus, UiTheme.Label, 11, UiTheme.Positive, uppercase: true);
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

    private static string Whole(float yards) =>
        MathF.Round(yards).ToString("0", CultureInfo.InvariantCulture);

    /// <summary>Three-column BBCode stat table: label, away value, home value; header row in team abbreviations.</summary>
    internal static string FormatStatTable(string awayAbbr, string homeAbbr, IReadOnlyList<(string Label, string Away, string Home)> rows)
    {
        string muted = UiTheme.TextMuted.ToHtml(false);
        string secondary = UiTheme.TextSecondary.ToHtml(false);
        var sb = new StringBuilder();
        sb.Append("[table=3]");
        sb.Append(CultureInfo.InvariantCulture, $"[cell expand=3][color=#{muted}]STAT[/color][/cell]");
        sb.Append(CultureInfo.InvariantCulture, $"[cell expand=1][right][b]{awayAbbr}[/b][/right][/cell]");
        sb.Append(CultureInfo.InvariantCulture, $"[cell expand=1][right][b]{homeAbbr}[/b][/right][/cell]");
        foreach ((string label, string away, string home) in rows)
        {
            sb.Append(CultureInfo.InvariantCulture, $"[cell][color=#{secondary}]{label}[/color][/cell]");
            sb.Append(CultureInfo.InvariantCulture, $"[cell][right]{away}[/right][/cell]");
            sb.Append(CultureInfo.InvariantCulture, $"[cell][right]{home}[/right][/cell]");
        }

        sb.Append("[/table]");
        return sb.ToString();
    }

    private static string FormatTimeoutPips(int remaining, int maxTimeouts = 3)
    {
        int total = Math.Clamp(Math.Max(maxTimeouts, remaining), 1, 10);
        int active = Math.Clamp(remaining, 0, total);
        var sb = new StringBuilder(total * 2);
        for (int i = 0; i < total; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append(i < active ? '■' : '□');
        }

        return sb.ToString();
    }
}

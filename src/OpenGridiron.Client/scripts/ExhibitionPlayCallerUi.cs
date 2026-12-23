// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Stats;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// Controller-first Offense, Defense, and Special Teams play-calling overlay featuring procedural
/// 2D play diagrams generated directly from committed <see cref="PlayDefinition"/> data,
/// visible category tabs (Suggestions, Formation, Concept, Favorites, Recent) on both sides of
/// the ball, sub-filter pills, a live focused-play inspector, and a compact pre-snap bar.
/// </summary>
public sealed partial class ExhibitionPlayCallerUi : CanvasLayer
{
    private readonly PlayCallerCatalog _catalog = new();

    private readonly PanelContainer _callerPanel;
    private readonly StyleBoxFlat _callerStyle;
    private readonly Label _callerHeader;
    private readonly Label _situationLabel;
    private readonly Label _statsSummaryLabel;
    private readonly Label _conditionLabel;
    private readonly HBoxContainer _tabsRow;
    private readonly HBoxContainer _subFiltersRow;
    private readonly ScrollContainer _gridScroll;
    private readonly GridContainer _playGrid;
    private readonly Label _emptyStateLabel;
    private readonly HBoxContainer _footerRow;
    private readonly Label _hintLabel;
    private readonly HBoxContainer _legendRow;
    private readonly VBoxContainer _inspectorFacts;
    private readonly PanelContainer _driveChip;
    private readonly PanelContainer _conditionChip;
    private readonly StyleBoxFlat _conditionChipStyle;
    private IReadOnlyList<KeyPlayerCondition> _inspectorKeyPlayers = [];
    private readonly Button _timeoutButton;
    private readonly Button _lastSecondKickButton;

    // Right-hand focused-play inspector
    private readonly PanelContainer _inspectorPanel;
    private readonly PlayDiagramControl _inspectorDiagram;
    private readonly Label _inspectorTitle;
    private readonly Label _inspectorFormation;
    private readonly Label _inspectorBadge;
    private readonly StyleBoxFlat _inspectorBadgeStyle;
    private readonly Label _inspectorCoachReason;
    private readonly Label _inspectorConditionLabel;
    private readonly Label _inspectorSummary;
    private readonly Button _inspectorFavoriteButton;
    private readonly Label _inspectorUsageLabel;

    // Previous-down matchup strip and the defense's legal pre-call information (#8, #10)
    private readonly PanelContainer _matchupPanel;
    private bool _matchupWanted;
    private readonly Label _matchupHeader;
    private readonly Label _matchupResult;
    private readonly PlayDiagramControl _matchupOffenseDiagram;
    private readonly PlayDiagramControl _matchupDefenseDiagram;
    private readonly Label _matchupOffenseLabel;
    private readonly Label _matchupDefenseLabel;
    private readonly Label _opponentInfoLabel;

    // Compact pre-snap audible & snap bar
    private readonly PanelContainer _preSnapPanel;
    private readonly StyleBoxFlat _preSnapStyle;
    private readonly Label _preSnapTitle;
    private readonly Label _preSnapPlayLabel;
    private readonly Label _preSnapHintLabel;
    private readonly Label _preSnapConditionLabel;
    private readonly Label _preSnapRepositionLabel;
    private readonly HFlowContainer _audibleRow;
    private readonly Button _preSnapFlipButton;
    private readonly HFlowContainer _adjustmentRow;
    private readonly Button _preSnapTimeoutButton;
    private PlayDefinition? _tryBlock;
    private PlayDefinition? _trySafe;
    private bool _placeKickDefenseIsFieldGoal;
    private string? _placeKickBlockCallId;
    private string? _placeKickSafeCallId;
    private readonly Button _preSnapSnapButton;
    private Button? _preSnapStrengthButton;
    private Button? _preSnapDefenderButton;
    private readonly Dictionary<string, Button> _audibleButtonsByPlay = new(StringComparer.Ordinal);
    private readonly List<Button> _hotRouteButtons = [];
    private readonly Dictionary<ProtectionSlide, Button> _slideButtons = [];
    private readonly List<Button> _repositionButtons = [];

    // #37 receiving-team return strip. It sits beside the kicking team's caller so both sides can call in hotseat.
    private readonly PanelContainer _returnPanel;
    private const float ReturnPanelBottomOffset = 146f;
    private const float CallerSheetTopOffset = -500f;
    private const float CompactSheetTopOffset = -330f;
    private const float KickChoiceSheetTopOffset = -270f;
    private const float TallPlayCardHeight = 170f;
    private const float PlayGridMinimumHeight = 224f;
    private const float InspectorContentHeight = 252f;
    internal const float ReturnPanelBottomOffsetForCheck = ReturnPanelBottomOffset;
    private readonly Label _returnTitle;
    private readonly Dictionary<ReturnVariant, Button> _returnButtons = [];
    private ReturnVariant? _committedReturn;

    private readonly Dictionary<string, Button> _cardButtonsByKey = new(StringComparer.Ordinal);
    private readonly List<PlayCallerCardItem> _currentCards = [];
    private readonly List<string> _visibleCategoryLabels = [];
    private readonly List<string> _visibleSubFilterLabels = [];

    private PlayCallerCategory _offenseCategory = PlayCallerCategory.Suggestions;
    private PlayCallerCategory _defenseCategory = PlayCallerCategory.Suggestions;
    private string _offenseFormationFilter = PlayCallerCatalog.AllFilter;
    private string _offenseConceptFilter = PlayCallerCatalog.AllFilter;
    private string _offensePackageFilter = PlayCallerCatalog.AllFilter;
    private string _defenseFormationFilter = PlayCallerCatalog.AllFilter;
    private string _defenseConceptFilter = PlayCallerCatalog.AllFilter;
    private string _defensePackageFilter = PlayCallerCatalog.AllFilter;

    private bool _showingOffense;
    private bool _showingTryChoice;
    private bool _showingKickoff;
    private bool _showingTryDefense;
    private bool _showingReturnOnly;
    private bool _returnOnlyKickoff;
    private IReadOnlyList<KickKind> _pinnedKicks = [];
    private IReadOnlyList<ReturnVariant> _pinnedReturns = [];
    private bool _canOnside;
    private ExhibitionSnapshot? _snapshot;
    private IReadOnlyDictionary<string, PlayDefinition>? _offenseBook;
    private IReadOnlyDictionary<string, PlayDefinition>? _defenseBook;
    private TeamSide _callingTeam;
    private TeamDefinition? _callingTeamDef;
    private TeamConditionSummary? _teamCondition;
    private Func<PlayDefinition, DepthChartResolution?>? _lineupPreview;
    private string _statsSummary = string.Empty;
    private IPlayCallerInsightSource? _insightSource;
    private TeamDefinition? _homeTeam;
    private TeamDefinition? _awayTeam;
    private PreviousMatchupView? _previousMatchup;
    private PlayCallerCardItem? _focusedCard;
    private bool _leftTriggerHeld;
    private bool _rightTriggerHeld;

    // Pause exclusivity & exact focus restore state
    private bool _isSuspendedForPause;
    private string? _savedFocusCardKey;
    private Control? _savedFocusControl;
    private Button? _manualMotionButton;

    public ExhibitionPlayCallerUi()
    {
        Name = "ExhibitionPlayCallerUi";
        Layer = 18;

        UiTheme.EnsureInstalled();
        // Bottom sheet: deep glass with the calling team's color as a heavy top rule.
        _callerStyle = UiTheme.Panel(UiTheme.Accent, accentWidth: 4, background: new Color("#070b11f0"));
        _callerStyle.ContentMarginLeft = 18;
        _callerStyle.ContentMarginRight = 18;
        _callerStyle.ContentMarginTop = 12;
        _callerStyle.ContentMarginBottom = 10;

        _callerPanel = new PanelContainer
        {
            Name = "PlayCallerPanel",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            AnchorTop = 1f,
            AnchorBottom = 1f,
            OffsetLeft = -600,
            OffsetRight = 600,
            OffsetTop = -500,
            OffsetBottom = -10,
            GrowVertical = Control.GrowDirection.Begin,
            Visible = false
        };
        _callerPanel.AddThemeStyleboxOverride("panel", _callerStyle);
        _callerPanel.VisibilityChanged += () =>
        {
            SyncMatchupVisibility();
            CallerSheetVisibilityChanged?.Invoke(_callerPanel.Visible);
        };
        AddChild(_callerPanel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 6);
        _callerPanel.AddChild(vbox);

        // Header row
        var topRow = new HBoxContainer();
        topRow.AddThemeConstantOverride("separation", 12);
        vbox.AddChild(topRow);

        _callerHeader = new Label
        {
            Text = "OFFENSE PLAY CALLER",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            VerticalAlignment = VerticalAlignment.Center
        };
        UiTheme.Style(_callerHeader, UiTheme.Display, 22, UiTheme.TextPrimary, uppercase: true);
        topRow.AddChild(_callerHeader);

        // Slanted broadcast situation tag.
        var situationTag = new PanelContainer
        {
            Name = "SituationTag",
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        situationTag.AddThemeStyleboxOverride("panel", UiTheme.Slanted(UiTheme.TextPrimary, skew: 0.25f, marginX: 16, marginY: 3));
        topRow.AddChild(situationTag);
        _situationLabel = new Label
        {
            Text = "1ST & 10 · OWN 25",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        UiTheme.Style(_situationLabel, UiTheme.Display, 15, UiTheme.TextOnLight, uppercase: true);
        situationTag.AddChild(_situationLabel);

        _lastSecondKickButton = ExhibitionMenuUi.CreateMenuButton(string.Empty);
        _lastSecondKickButton.AddThemeFontSizeOverride("font_size", 13);
        _lastSecondKickButton.Visible = false;
        _lastSecondKickButton.Pressed += () =>
        {
            if (!_isSuspendedForPause)
            {
                SpecialTeamsKickRequested?.Invoke(KickKind.FieldGoal);
            }
        };
        topRow.AddChild(_lastSecondKickButton);

        _timeoutButton = ExhibitionMenuUi.CreateMenuButton("Timeout (T)");
        _timeoutButton.CustomMinimumSize = new Vector2(124, 30);
        _timeoutButton.AddThemeFontSizeOverride("font_size", 13);
        _timeoutButton.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        _timeoutButton.Pressed += () =>
        {
            if (!_isSuspendedForPause)
            {
                TimeoutRequested?.Invoke(_callingTeam);
            }
        };
        topRow.AddChild(_timeoutButton);

        // Drive and unit-condition chips (read-only): the running drive on the left, lineup freshness on the right.
        var infoRow = new HBoxContainer { Name = "CallerInfoStrip" };
        infoRow.AddThemeConstantOverride("separation", 8);
        vbox.AddChild(infoRow);

        _driveChip = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _driveChip.AddThemeStyleboxOverride("panel", InfoChipStyle(new Color(1f, 1f, 1f, 0.05f)));
        infoRow.AddChild(_driveChip);
        _statsSummaryLabel = new Label
        {
            Name = "CallerStatsSummaryLabel",
            Text = string.Empty
        };
        UiTheme.Style(_statsSummaryLabel, UiTheme.Label, 10, UiTheme.TextSecondary, uppercase: true);
        _driveChip.AddChild(_statsSummaryLabel);
        infoRow.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

        _conditionChipStyle = InfoChipStyle(new Color(UiTheme.Positive, 0.1f));
        _conditionChip = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        _conditionChip.AddThemeStyleboxOverride("panel", _conditionChipStyle);
        infoRow.AddChild(_conditionChip);
        _conditionLabel = new Label
        {
            Name = "CallerConditionLabel",
            Text = "UNIT COND: 100% AVG",
            HorizontalAlignment = HorizontalAlignment.Right
        };
        UiTheme.Style(_conditionLabel, UiTheme.Label, 10, UiTheme.Positive, uppercase: true);
        _conditionChip.AddChild(_conditionLabel);

        _opponentInfoLabel = new Label
        {
            Name = "CallerOpponentInfoLabel",
            Text = string.Empty,
            Visible = false,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        UiTheme.Style(_opponentInfoLabel, UiTheme.Label, 11, UiTheme.Warning, uppercase: true);
        vbox.AddChild(_opponentInfoLabel);

        // Previous down: both executed calls side by side with the official result (read-only).
        // Previous down: a floating "previous play" card in the top-left band, shown only with the caller.
        _matchupPanel = new PanelContainer
        {
            Name = "PreviousMatchupStrip",
            AnchorLeft = 0f,
            AnchorRight = 0f,
            AnchorTop = 0f,
            AnchorBottom = 0f,
            OffsetLeft = 16,
            OffsetRight = 360,
            OffsetTop = 12,
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        StyleBoxFlat matchupStyle = UiTheme.SidePanel(UiTheme.HairlineStrong, accentWidth: 2);
        matchupStyle.ContentMarginTop = 6;
        matchupStyle.ContentMarginBottom = 6;
        _matchupPanel.AddThemeStyleboxOverride("panel", matchupStyle);
        AddChild(_matchupPanel);

        var matchupStack = new VBoxContainer();
        matchupStack.AddThemeConstantOverride("separation", 4);
        _matchupPanel.AddChild(matchupStack);
        matchupStack.AddChild(UiTheme.Text("PREVIOUS PLAY", UiTheme.Label, 9, UiTheme.TextMuted));

        var matchupRow = new HBoxContainer();
        matchupRow.AddThemeConstantOverride("separation", 8);

        var matchupText = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        matchupText.AddThemeConstantOverride("separation", 1);
        matchupStack.AddChild(matchupText);
        matchupStack.AddChild(matchupRow);

        _matchupHeader = new Label
        {
            Name = "PreviousMatchupHeader",
            Text = string.Empty,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        UiTheme.Style(_matchupHeader, UiTheme.Heading, 12, UiTheme.TextPrimary, uppercase: true);
        matchupText.AddChild(_matchupHeader);

        _matchupResult = new Label
        {
            Name = "PreviousMatchupResult",
            Text = string.Empty,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        UiTheme.Style(_matchupResult, UiTheme.Body, 11, UiTheme.TextSecondary);
        matchupText.AddChild(_matchupResult);

        (_matchupOffenseDiagram, _matchupOffenseLabel) = AddMatchupSide(matchupRow, "PreviousOffense");
        (_matchupDefenseDiagram, _matchupDefenseLabel) = AddMatchupSide(matchupRow, "PreviousDefense");

        // Top-level Category Tabs row (visible on BOTH offense and defense)
        _tabsRow = new HBoxContainer { Name = "CategoryTabsRow" };
        _tabsRow.AddThemeConstantOverride("separation", 0);
        vbox.AddChild(_tabsRow);

        // Secondary Sub-Filter pill row (visible on Formation and Concept tabs)
        _subFiltersRow = new HBoxContainer { Name = "SubFiltersRow", Visible = false };
        _subFiltersRow.AddThemeConstantOverride("separation", 4);
        vbox.AddChild(_subFiltersRow);

        // Main Split: Play Cards Grid (left) + Live Focused Play Inspector (right)
        var bodyRow = new HBoxContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        bodyRow.AddThemeConstantOverride("separation", 12);
        vbox.AddChild(bodyRow);

        var gridColumn = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        gridColumn.AddThemeConstantOverride("separation", 4);
        bodyRow.AddChild(gridColumn);

        _emptyStateLabel = new Label
        {
            Text = "No plays in this view yet. Press F / Y on any play to star a favorite.",
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false
        };
        UiTheme.Style(_emptyStateLabel, UiTheme.Heading, 14, UiTheme.TextSecondary);
        gridColumn.AddChild(_emptyStateLabel);

        _gridScroll = new ScrollContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, PlayGridMinimumHeight),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        gridColumn.AddChild(_gridScroll);

        _playGrid = new GridContainer
        {
            Name = "PlayCardGrid",
            Columns = 3,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        _playGrid.AddThemeConstantOverride("h_separation", 8);
        _playGrid.AddThemeConstantOverride("v_separation", 8);
        _gridScroll.AddChild(_playGrid);

        // Focused Play Preview Inspector (right sidebar)
        _inspectorPanel = new PanelContainer
        {
            Name = "FocusedPlayInspector",
            CustomMinimumSize = new Vector2(300, 0),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        StyleBoxFlat inspectorStyle = UiTheme.Tile(new Color("#ffffff08"), UiTheme.Hairline, borderWidth: 1, margin: 10);
        _inspectorPanel.AddThemeStyleboxOverride("panel", inspectorStyle);
        bodyRow.AddChild(_inspectorPanel);

        // The inspector's text changes length with every focused play. Inside a fixed-height scroll it can no
        // longer resize the body row, which used to shift the play grid up and down while browsing.
        var inspOuter = new VBoxContainer();
        inspOuter.AddThemeConstantOverride("separation", 5);
        _inspectorPanel.AddChild(inspOuter);
        var inspScroll = new ScrollContainer
        {
            Name = "InspectorScroll",
            CustomMinimumSize = new Vector2(0, InspectorContentHeight),
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever
        };
        inspOuter.AddChild(inspScroll);
        var inspBox = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        inspBox.AddThemeConstantOverride("separation", 5);
        inspScroll.AddChild(inspBox);

        _inspectorDiagram = new PlayDiagramControl
        {
            Name = "InspectorDiagram",
            CustomMinimumSize = new Vector2(276, 86),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        inspBox.AddChild(_inspectorDiagram);

        _inspectorTitle = new Label
        {
            Text = "Select a Play",
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            CustomMinimumSize = new Vector2(1, 0)
        };
        UiTheme.Style(_inspectorTitle, UiTheme.Display, 18, UiTheme.TextPrimary, uppercase: true);
        inspBox.AddChild(_inspectorTitle);

        var badgeRow = new HBoxContainer();
        badgeRow.AddThemeConstantOverride("separation", 6);
        inspBox.AddChild(badgeRow);

        _inspectorFormation = new Label
        {
            Text = string.Empty,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        UiTheme.Style(_inspectorFormation, UiTheme.Label, 10, UiTheme.TextSecondary, uppercase: true);
        badgeRow.AddChild(_inspectorFormation);

        _inspectorBadgeStyle = CreatePillStyle(UiTheme.Info, UiTheme.Info);
        var badgeWrap = new PanelContainer();
        badgeWrap.AddThemeStyleboxOverride("panel", _inspectorBadgeStyle);
        badgeRow.AddChild(badgeWrap);

        _inspectorBadge = new Label
        {
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        UiTheme.Style(_inspectorBadge, UiTheme.Label, 9, UiTheme.TextOnLight, uppercase: true);
        badgeWrap.AddChild(_inspectorBadge);

        _inspectorCoachReason = new Label
        {
            Text = string.Empty,
            Visible = false
        };
        UiTheme.Style(_inspectorCoachReason, UiTheme.Label, 10, UiTheme.Accent, uppercase: true);
        inspBox.AddChild(_inspectorCoachReason);

        // The raw condition/usage/assignment lines stay as text (checks and tooltips read them); the inspector
        // draws them as route chips, key-player stamina chips and compact fact rows instead of colon prose.
        _inspectorFacts = new VBoxContainer { Name = "InspectorFacts", SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        _inspectorFacts.AddThemeConstantOverride("separation", 6);
        inspBox.AddChild(_inspectorFacts);
        var rawText = new VBoxContainer { Name = "InspectorRawText", Visible = false };
        inspBox.AddChild(rawText);

        _inspectorConditionLabel = new Label
        {
            Name = "InspectorConditionLabel",
            Text = string.Empty,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false
        };
        UiTheme.Style(_inspectorConditionLabel, UiTheme.Body, 11, UiTheme.Positive);
        rawText.AddChild(_inspectorConditionLabel);

        _inspectorUsageLabel = new Label
        {
            Name = "InspectorUsageLabel",
            Text = string.Empty,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false
        };
        UiTheme.Style(_inspectorUsageLabel, UiTheme.Body, 11, UiTheme.TextSecondary);
        rawText.AddChild(_inspectorUsageLabel);

        _inspectorSummary = new Label
        {
            Text = string.Empty,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        UiTheme.Style(_inspectorSummary, UiTheme.Body, 11, UiTheme.TextSecondary);
        rawText.AddChild(_inspectorSummary);

        _inspectorFavoriteButton = ExhibitionMenuUi.CreateMenuButton("☆ Favorite (F / Y)");
        _inspectorFavoriteButton.CustomMinimumSize = new Vector2(0, 28);
        _inspectorFavoriteButton.AddThemeFontSizeOverride("font_size", 12);
        _inspectorFavoriteButton.FocusMode = Control.FocusModeEnum.None; // Toggled via F/Y or click so grid navigation stays crisp.
        _inspectorFavoriteButton.Pressed += ToggleFocusedFavorite;
        inspOuter.AddChild(_inspectorFavoriteButton);

        // Footer Row
        _footerRow = new HBoxContainer();
        _footerRow.AddThemeConstantOverride("separation", 10);
        vbox.AddChild(new HSeparator());
        vbox.AddChild(_footerRow);

        _hintLabel = new Label
        {
            Text = "D-Pad/Arrows: Browse  |  Enter/A: Call  |  Q/E or LB/RB: Category  |  Z/C or LT/RT: Filter  |  F/Y: Favorite  |  R/R3: Flip pre-snap",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        UiTheme.Style(_hintLabel, UiTheme.Label, 10, UiTheme.TextSecondary, uppercase: true);
        _hintLabel.Visible = false;
        _footerRow.AddChild(_hintLabel);
        _legendRow = new HBoxContainer { Name = "ControlLegend", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _legendRow.AddThemeConstantOverride("separation", 14);
        _footerRow.AddChild(_legendRow);
        SetHint(_hintLabel.Text);

        // Compact pre-snap card (bottom right): play and adjustments on top, audible chips that wrap instead of
        // stretching the card, then flip, timeout and snap, and a one-line control hint.
        _preSnapStyle = new StyleBoxFlat
        {
            BgColor = new Color("#070b11e6"),
            BorderColor = UiTheme.Accent,
            BorderWidthLeft = 3,
            CornerRadiusTopLeft = 10,
            CornerRadiusTopRight = 10,
            CornerRadiusBottomLeft = 10,
            CornerRadiusBottomRight = 10,
            ContentMarginLeft = 14,
            ContentMarginRight = 12,
            ContentMarginTop = 9,
            ContentMarginBottom = 9,
            ShadowColor = new Color(0, 0, 0, 0.35f),
            ShadowSize = 10,
            AntiAliasing = true
        };

        _preSnapPanel = new PanelContainer
        {
            Name = "PreSnapBar",
            AnchorLeft = 1f,
            AnchorRight = 1f,
            AnchorTop = 1f,
            AnchorBottom = 1f,
            OffsetLeft = -16 - PreSnapPanelDesignWidth,
            OffsetRight = -16,
            OffsetTop = -120,
            OffsetBottom = -14,
            GrowHorizontal = Control.GrowDirection.Begin,
            GrowVertical = Control.GrowDirection.Begin,
            Visible = false
        };
        _preSnapPanel.AddThemeStyleboxOverride("panel", _preSnapStyle);
        AddChild(_preSnapPanel);

        var preVbox = new VBoxContainer();
        preVbox.AddThemeConstantOverride("separation", 5);
        _preSnapPanel.AddChild(preVbox);

        _preSnapTitle = new Label
        {
            Text = "PRE-SNAP",
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        UiTheme.Style(_preSnapTitle, UiTheme.Label, 9, UiTheme.TextSecondary, uppercase: true);
        preVbox.AddChild(_preSnapTitle);

        _preSnapPlayLabel = new Label
        {
            Name = "PreSnapPlayLabel",
            Text = string.Empty,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        UiTheme.Style(_preSnapPlayLabel, UiTheme.Heading, 15, UiTheme.TextPrimary);
        preVbox.AddChild(_preSnapPlayLabel);

        _preSnapConditionLabel = new Label
        {
            Name = "PreSnapConditionLabel",
            Text = string.Empty,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            Visible = false
        };
        UiTheme.Style(_preSnapConditionLabel, UiTheme.Label, 9, UiTheme.Gold, uppercase: true);
        preVbox.AddChild(_preSnapConditionLabel);

        // Persistent #23 hint: the controller fills it from the committed snapshot and pending step each tick.
        _preSnapRepositionLabel = new Label
        {
            Name = "PreSnapRepositionLabel",
            Text = string.Empty,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Visible = false
        };
        UiTheme.Style(_preSnapRepositionLabel, UiTheme.Body, 11, UiTheme.Info);
        preVbox.AddChild(_preSnapRepositionLabel);

        _audibleRow = new HFlowContainer { Name = "PreSnapAudibleRow", SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _audibleRow.AddThemeConstantOverride("h_separation", 5);
        _audibleRow.AddThemeConstantOverride("v_separation", 5);
        preVbox.AddChild(_audibleRow);

        _adjustmentRow = new HFlowContainer
        {
            Name = "PreSnapAdjustmentRow",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Visible = false
        };
        _adjustmentRow.AddThemeConstantOverride("h_separation", 5);
        _adjustmentRow.AddThemeConstantOverride("v_separation", 5);
        preVbox.AddChild(_adjustmentRow);

        var preRow = new HBoxContainer();
        preRow.AddThemeConstantOverride("separation", 6);
        preVbox.AddChild(preRow);

        _preSnapFlipButton = PreSnapChip("FLIP (R/R3)");
        _preSnapFlipButton.Name = "PreSnapFlipButton";
        _preSnapFlipButton.Pressed += () =>
        {
            if (!_isSuspendedForPause && !_preSnapFlipButton.Disabled)
            {
                FlipRequested?.Invoke();
            }
        };
        preRow.AddChild(_preSnapFlipButton);

        _preSnapTimeoutButton = PreSnapChip("TO (T)");
        _preSnapTimeoutButton.Pressed += () =>
        {
            if (!_isSuspendedForPause)
            {
                TimeoutRequested?.Invoke(_callingTeam);
            }
        };
        preRow.AddChild(_preSnapTimeoutButton);
        preRow.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore });

        _preSnapSnapButton = PreSnapChip("SNAP (Enter/A)", primary: true);
        _preSnapSnapButton.CustomMinimumSize = new Vector2(132, 28);
        _preSnapSnapButton.Pressed += () =>
        {
            if (!_isSuspendedForPause)
            {
                SnapRequested?.Invoke();
            }
        };
        preRow.AddChild(_preSnapSnapButton);

        _preSnapHintLabel = new Label
        {
            Name = "PreSnapHintLabel",
            Text = string.Empty,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        UiTheme.Style(_preSnapHintLabel, UiTheme.Label, 9, UiTheme.TextMuted, uppercase: true);
        preVbox.AddChild(_preSnapHintLabel);

        // #37 return strip, anchored top-right so it never covers the kicking team's caller or kick meter.
        StyleBoxFlat returnStyle = UiTheme.Panel(UiTheme.Gold, accentWidth: 3, background: UiTheme.SurfaceSolid);
        returnStyle.ContentMarginLeft = 12;
        returnStyle.ContentMarginRight = 12;
        returnStyle.ContentMarginTop = 6;
        returnStyle.ContentMarginBottom = 6;
        _returnPanel = new PanelContainer
        {
            Name = "ReturnCallPanel",
            AnchorLeft = 1f,
            AnchorRight = 1f,
            AnchorTop = 0f,
            AnchorBottom = 0f,
            OffsetLeft = -348,
            OffsetRight = -16,
            OffsetTop = 74,
            // Must end above the play caller panel (top edge at 720 - 556 = 164 base units) so the strip never
            // hides the caller header or its Timeout control.
            OffsetBottom = ReturnPanelBottomOffset,
            Visible = false
        };
        _returnPanel.AddThemeStyleboxOverride("panel", returnStyle);
        AddChild(_returnPanel);

        var returnBox = new VBoxContainer();
        returnBox.AddThemeConstantOverride("separation", 4);
        _returnPanel.AddChild(returnBox);

        _returnTitle = new Label
        {
            Name = "ReturnCallTitle",
            Text = "RETURN",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        UiTheme.Style(_returnTitle, UiTheme.Heading, 13, UiTheme.Gold, uppercase: true);
        returnBox.AddChild(_returnTitle);

        var returnRow = new HBoxContainer();
        returnRow.AddThemeConstantOverride("separation", 5);
        returnBox.AddChild(returnRow);
        foreach (ReturnVariant variant in new[]
                 {
                     ReturnVariant.Middle, ReturnVariant.Left, ReturnVariant.Right, ReturnVariant.FairCatch
                 })
        {
            Button button = ExhibitionMenuUi.CreateMenuButton(ReturnCallLabel(variant));
            button.Name = "ReturnCall" + variant;
            button.CustomMinimumSize = new Vector2(0, 30);
            button.AddThemeFontSizeOverride("font_size", 11);
            ReturnVariant captured = variant;
            button.Pressed += () =>
            {
                if (!_isSuspendedForPause)
                {
                    ReturnCallRequested?.Invoke(captured);
                }
            };
            returnRow.AddChild(button);
            _returnButtons[variant] = button;
        }
    }

    public event Action<string>? OffensePlaySelected;
    public event Action<string>? DefensePlaySelected;
    public event Action<string>? AudibleRequested;
    public event Action<HotRouteState>? HotRouteRequested;
    public event Action<ProtectionSlide>? ProtectionSlideRequested;
    public event Action<PlayMotion>? ManualMotionRequested;
    public event Action<ReturnVariant>? ReturnCallRequested;
    public event Action<KickKind>? SpecialTeamsKickRequested;
    public event Action<TryOption>? TryOptionSelected;
    /// <summary>A return-call card (kick return, punt return or fair catch) was chosen in the caller sheet.</summary>
    public event Action<ReturnVariant>? ReturnPlaySelected;
    public event Action<DefensiveStrengthCall>? DefensiveStrengthRequested;
    public event Action? DefenderSwitchRequested;
    public event Action? FlipRequested;
    public event Action<DefenderStepDirection>? DefenderStepRequested;
    public event Action? DefenderStepConfirmRequested;
    /// <summary>Raised with the team whose caller is displayed, so the charged timeout matches the shown count.</summary>
    public event Action<TeamSide>? TimeoutRequested;
    public event Action? SnapRequested;
    /// <summary>Raised when the caller sheet shows or hides, so the HUD can yield the top-left slot.</summary>
    public event Action<bool>? CallerSheetVisibilityChanged;

    public bool IsPlayCallerVisible => _callerPanel.Visible;
    public bool IsPreSnapBarVisible => _preSnapPanel.Visible;
    public bool IsSuspendedForPause => _isSuspendedForPause;
    public bool IsEffectivelyVisible => Visible && (_callerPanel.Visible || _preSnapPanel.Visible);
    /// <summary>Caller sheet is on screen and not fading out; focus decisions use this instead of raw Visible.</summary>
    private bool CallerSheetShown => _callerPanel.Visible && !UiPanelFade.IsFadingOut(_callerPanel);
    /// <summary>Pre-snap bar is on screen and not fading out; its keys and focus follow this, not raw Visible.</summary>
    private bool PreSnapShown => _preSnapPanel.Visible && !UiPanelFade.IsFadingOut(_preSnapPanel);
    /// <summary>Return strip is on screen and not fading out; controls follow this, not raw Visible.</summary>
    private bool ReturnShown => _returnPanel.Visible && !UiPanelFade.IsFadingOut(_returnPanel);
    public PlayCallerCatalog Catalog => _catalog;
    public PlayCallerCategory ActiveCategory => _showingOffense ? _offenseCategory : _defenseCategory;
    public string ActiveSubFilter => GetCurrentSubFilter();
    public IReadOnlyList<PlayCallerCardItem> VisibleCards => _currentCards;
    public PlayCallerCardItem? FocusedCard => _focusedCard;
    public PlayDiagramModel? InspectorDiagramModel => _inspectorDiagram.Model;
    public bool AreCategoryTabsVisible => _tabsRow.Visible;
    public IReadOnlyList<string> VisibleCategoryLabels => _visibleCategoryLabels;
    public IReadOnlyList<string> VisibleSubFilterLabels => _visibleSubFilterLabels;
    internal string ConditionStatusText => _conditionLabel.Text;
    internal string StatsSummaryText => _statsSummaryLabel.Text;
    internal string InspectorConditionText => _inspectorConditionLabel.Text;
    internal string PreSnapConditionText => _preSnapConditionLabel.Text;
    internal string PreSnapTitleForCheck => $"{_preSnapTitle.Text} · {_preSnapPlayLabel.Text} · {_preSnapHintLabel.Text}";
    internal string InspectorUsageText => _inspectorUsageLabel.Text;
    internal string OpponentInfoText => _opponentInfoLabel.Visible ? _opponentInfoLabel.Text : string.Empty;
    internal bool IsPreviousMatchupVisible => _matchupPanel.Visible;

    /// <summary>Visible caller-layer surfaces and their screen rects, for the review overlap audit.</summary>
    internal IEnumerable<(string Name, Rect2 Rect)> VisibleSurfacesForCheck()
    {
        foreach ((string name, Control control) in new (string, Control)[]
                 {
                     ("caller", _callerPanel), ("presnap", _preSnapPanel), ("previous-play", _matchupPanel),
                     ("return-strip", _returnPanel)
                 })
        {
            if (control.IsVisibleInTree())
            {
                yield return (name, control.GetGlobalRect());
            }
        }
    }
    internal PreviousMatchupView? PreviousMatchup => _previousMatchup;
    internal PlayDiagramModel? PreviousOffenseDiagramModel => _matchupOffenseDiagram.Model;
    internal PlayDiagramModel? PreviousDefenseDiagramModel => _matchupDefenseDiagram.Model;

    /// <summary>
    /// Connects committed play-call stats for usage, formation totals and the previous-down matchup. The caller
    /// only reads the source; without one those sections stay hidden.
    /// </summary>
    public void SetInsightSource(IPlayCallerInsightSource? source, TeamDefinition home, TeamDefinition away)
    {
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);
        _insightSource = source;
        _homeTeam = home;
        _awayTeam = away;
    }

    /// <summary>
    /// Suspends visual display and all input/focus handling while the Pause Menu is active,
    /// and cleanly restores exact prior visibility and focused play selection upon resume.
    /// </summary>
    public void SetPausedSuspension(bool suspended)
    {
        if (_isSuspendedForPause == suspended)
        {
            return;
        }

        if (suspended)
        {
            CaptureFocusBeforePause();
            ReleaseMenuFocus();
            SettleActiveFades();
            _isSuspendedForPause = true;
            Visible = false;
            return;
        }

        _isSuspendedForPause = false;
        Visible = true;
        RestoreFocusAfterPause();
    }

    public void ShowPlaySelection(
        ExhibitionSnapshot snapshot,
        TeamSide callingTeam,
        bool isOffense,
        TeamDefinition team,
        IReadOnlyDictionary<string, PlayDefinition> offenseBook,
        IReadOnlyDictionary<string, PlayDefinition> defenseBook,
        bool showTryChoice,
        TeamConditionSummary? condition = null,
        Func<PlayDefinition, DepthChartResolution?>? lineupPreview = null,
        string? statsSummary = null,
        IReadOnlyList<KickKind>? specialTeamsKicks = null,
        IReadOnlyList<ReturnVariant>? returnCalls = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(team);
        ArgumentNullException.ThrowIfNull(offenseBook);
        ArgumentNullException.ThrowIfNull(defenseBook);

        string? focusKey = CallerSheetShown && _snapshot?.PlayNumber == snapshot.PlayNumber &&
            _snapshot.DownDistance == snapshot.DownDistance && _showingOffense == isOffense &&
            !_showingReturnOnly && _showingTryChoice == showTryChoice
            ? GetCurrentFocusedCardKey()
            : null;
        bool kickHadFocus = _lastSecondKickButton.HasFocus();
        _snapshot = snapshot;
        _callingTeam = callingTeam;
        _callingTeamDef = team;
        _teamCondition = condition;
        _lineupPreview = lineupPreview;
        _statsSummary = statsSummary ?? string.Empty;
        _showingOffense = isOffense;
        _showingTryChoice = showTryChoice;
        _showingKickoff = false;
        _showingTryDefense = false;
        _showingReturnOnly = false;
        _pinnedKicks = isOffense && !showTryChoice ? specialTeamsKicks ?? [] : [];
        _pinnedReturns = !isOffense ? returnCalls ?? [] : [];
        _offenseBook = offenseBook;
        _defenseBook = defenseBook;

        UiPanelFade.Hide(_preSnapPanel);
        UiPanelFade.Show(_callerPanel);
        Visible = !_isSuspendedForPause;
        _callerStyle.BorderColor = new Color(team.PrimaryColorHex);
        _callerHeader.Text = showTryChoice
            ? $"{team.Abbreviation} · PAT / 2-POINT CONVERSION"
            : $"{team.Abbreviation} · {(isOffense ? "OFFENSE" : "DEFENSE")}";
        _situationLabel.Text = FormatSituation(snapshot);
        ApplyCallerInfoStrip();
        ApplyMatchupAndOpponentInfo();

        int timeouts = callingTeam == TeamSide.Home ? snapshot.Score.HomeTimeouts : snapshot.Score.AwayTimeouts;
        _timeoutButton.Visible = ExhibitionTimeouts.IsAvailable(snapshot, callingTeam);
        _timeoutButton.Text = string.Create(CultureInfo.InvariantCulture, $"Timeout ({timeouts})");

        PlayCallerCardItem? lastSecondKick = isOffense && !showTryChoice && callingTeam == snapshot.Possession
            ? PlayCallerCatalog.RecommendLastSecondFieldGoal(snapshot, team)
            : null;
        // A pinned field-goal card already offers the kick; the shortcut button would duplicate it.
        if (_pinnedKicks.Contains(KickKind.FieldGoal))
        {
            lastSecondKick = null;
        }

        bool kickWasVisible = _lastSecondKickButton.Visible;
        _lastSecondKickButton.Visible = lastSecondKick is not null;
        if (lastSecondKick is not null)
        {
            _lastSecondKickButton.Text = lastSecondKick.CoachReason?.Replace(
                "LAST-SECOND FG", lastSecondKick.Title, StringComparison.Ordinal) ?? lastSecondKick.Title;
            _lastSecondKickButton.TooltipText = lastSecondKick.CoachReason ?? string.Empty;
        }

        RebuildTabsAndGrid(preferFocusKey: focusKey);
        if (!_isSuspendedForPause && lastSecondKick is not null && (kickHadFocus || !kickWasVisible))
        {
            _lastSecondKickButton.GrabFocus();
        }
    }

    public void ShowKickoffSelection(
        ExhibitionSnapshot snapshot,
        TeamSide kickingTeam,
        TeamDefinition team,
        bool canOnside,
        TeamConditionSummary? condition = null,
        string? statsSummary = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(team);

        _snapshot = snapshot;
        _callingTeam = kickingTeam;
        _callingTeamDef = team;
        _teamCondition = condition;
        _lineupPreview = null;
        _statsSummary = statsSummary ?? string.Empty;
        _showingOffense = true;
        _showingTryChoice = false;
        _showingKickoff = true;
        _showingTryDefense = false;
        _showingReturnOnly = false;
        _canOnside = canOnside;

        UiPanelFade.Hide(_preSnapPanel);
        UiPanelFade.Show(_callerPanel);
        Visible = !_isSuspendedForPause;
        _callerStyle.BorderColor = new Color(team.PrimaryColorHex);
        _callerHeader.Text = "SELECT KICK";
        _situationLabel.Text = FormatSituation(snapshot);
        _timeoutButton.Visible = false;
        _lastSecondKickButton.Visible = false;
        ApplyCallerInfoStrip();
        ApplyMatchupAndOpponentInfo();

        RebuildTabsAndGrid();
    }

    /// <summary>
    /// Phase-specific PAT block/return caller. It offers only the authored place-kick looks the authority
    /// accepts for a kicked try, so the displayed call and the aligned unit cannot diverge.
    /// </summary>
    public void ShowTryDefenseSelection(
        ExhibitionSnapshot snapshot,
        TeamSide defenseTeam,
        TeamDefinition team,
        PlayDefinition block,
        PlayDefinition safe,
        TeamConditionSummary? condition = null,
        string? statsSummary = null,
        string? fieldGoalBlockCallId = null,
        string? fieldGoalSafeCallId = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(team);

        _snapshot = snapshot;
        _tryBlock = block;
        _trySafe = safe;
        // A scrimmage field goal has no place-kick defense command: the authority maps the selected scrimmage call
        // by rusher count (five or more = block unit). The caller still shows the place-kick art and submits a
        // representative scrimmage call that maps to the same look.
        _placeKickDefenseIsFieldGoal = fieldGoalBlockCallId is not null && fieldGoalSafeCallId is not null;
        _placeKickBlockCallId = _placeKickDefenseIsFieldGoal ? fieldGoalBlockCallId : block.Id;
        _placeKickSafeCallId = _placeKickDefenseIsFieldGoal ? fieldGoalSafeCallId : safe.Id;
        _callingTeam = defenseTeam;
        _callingTeamDef = team;
        _teamCondition = condition;
        _lineupPreview = null;
        _statsSummary = statsSummary ?? string.Empty;
        _showingOffense = false;
        _showingTryChoice = false;
        _showingKickoff = false;
        _showingTryDefense = true;
        _showingReturnOnly = false;

        UiPanelFade.Hide(_preSnapPanel);
        UiPanelFade.Show(_callerPanel);
        Visible = !_isSuspendedForPause;
        _callerStyle.BorderColor = new Color(team.PrimaryColorHex);
        _callerHeader.Text = _placeKickDefenseIsFieldGoal
            ? $"{team.Abbreviation} · FIELD GOAL DEFENSE"
            : $"{team.Abbreviation} · PAT DEFENSE CALL";
        _situationLabel.Text = FormatSituation(snapshot);
        _timeoutButton.Visible = false;
        _lastSecondKickButton.Visible = false;
        ApplyCallerInfoStrip();
        ApplyMatchupAndOpponentInfo();
        RebuildTabsAndGrid();
    }

    /// <summary>
    /// Receiving-team return call as plays in the caller sheet: Middle, Left and Right (and Fair Catch on a punt).
    /// Used when the receiving human has nothing else to call: a kickoff, or a punt the AI has already lined up.
    /// The card only dispatches the typed return command; the authority validates and executes it.
    /// </summary>
    public void ShowReturnCallSelection(
        ExhibitionSnapshot snapshot,
        TeamSide receivingTeam,
        TeamDefinition team,
        bool kickoff,
        TeamConditionSummary? condition = null,
        string? statsSummary = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(team);

        string? focusKey = CallerSheetShown && _showingReturnOnly && _snapshot?.PlayNumber == snapshot.PlayNumber
            ? GetCurrentFocusedCardKey()
            : null;
        _snapshot = snapshot;
        _callingTeam = receivingTeam;
        _callingTeamDef = team;
        _teamCondition = condition;
        _lineupPreview = null;
        _statsSummary = statsSummary ?? string.Empty;
        _showingOffense = false;
        _showingTryChoice = false;
        _showingKickoff = false;
        _showingTryDefense = false;
        _showingReturnOnly = true;
        _returnOnlyKickoff = kickoff;
        _pinnedKicks = [];
        _pinnedReturns = [];

        UiPanelFade.Hide(_preSnapPanel);
        UiPanelFade.Show(_callerPanel);
        Visible = !_isSuspendedForPause;
        _callerStyle.BorderColor = new Color(team.PrimaryColorHex);
        _callerHeader.Text = $"{team.Abbreviation} · {(kickoff ? "KICK RETURN" : "PUNT RETURN")}";
        _situationLabel.Text = FormatSituation(snapshot);
        _timeoutButton.Visible = false;
        _lastSecondKickButton.Visible = false;
        ApplyCallerInfoStrip();
        ApplyMatchupAndOpponentInfo();
        RebuildTabsAndGrid(preferFocusKey: focusKey);
    }

    internal static PlayCallerCardItem ReturnCallCard(ReturnVariant variant, bool kickoff)
    {
        string unit = kickoff ? "Kick Return" : "Punt Return";
        (string title, string detail) = variant switch
        {
            ReturnVariant.Left => ($"{unit} Left", "Set the wall to the left sideline"),
            ReturnVariant.Right => ($"{unit} Right", "Set the wall to the right sideline"),
            ReturnVariant.FairCatch => ("Fair Catch", "Signal for the catch; no return, no hit"),
            _ => ($"{unit} Middle", "Wedge up the middle of the field")
        };
        return new PlayCallerCardItem(
            Key: "return-" + variant.ToString().ToLowerInvariant(),
            ActionKind: PlayCardActionKind.ReturnCall,
            Title: title,
            FormationLabel: kickoff ? "Kick Return Unit" : "Punt Return Unit",
            ConceptBadge: "SPECIAL TEAMS",
            DetailSummary: detail,
            CoachReason: null,
            Play: null,
            Metadata: null,
            KickKind: kickoff ? KickKind.Kickoff : KickKind.Punt,
            ReturnCall: variant);
    }

    /// <summary>
    /// Situational cards that sit in front of the regular play grid in every category: punt and field goal on
    /// fourth down, the extra point on a try (any scrimmage play below it goes for two), and the return calls for a
    /// receiving defense on fourth down. <paramref name="advisedKey"/> names the coach's pick when it is one of them.
    /// </summary>
    private List<PlayCallerCardItem> BuildPinnedCards(out string? advisedKey)
    {
        advisedKey = null;
        var pinned = new List<PlayCallerCardItem>();
        if (_snapshot is null || _callingTeamDef is null)
        {
            return pinned;
        }

        if (_showingOffense && _showingTryChoice)
        {
            PlayCallerDecisionAdvice advice = PlayCallerCatalog.RecommendTry(_snapshot, _callingTeamDef);
            bool patAdvised = advice.RecommendedKey == "try-pat";
            pinned.Add(new PlayCallerCardItem(
                Key: "try-pat",
                ActionKind: PlayCardActionKind.TryOption,
                Title: "Extra Point (1 PT)",
                FormationLabel: "PAT Unit · 15-yd Line",
                ConceptBadge: "SPECIAL TEAMS",
                DetailSummary: patAdvised ? advice.Detail : "Kick the extra point, or call any play to go for two",
                CoachReason: advice.CoachReason is { Length: > 0 } reason
                    ? patAdvised ? reason : "COACH: GO FOR TWO · " + reason
                    : null,
                Play: null,
                Metadata: null,
                TryOption: TryOption.ExtraPoint));
            advisedKey = patAdvised ? "try-pat" : null;
        }
        else if (_showingOffense && _pinnedKicks.Count > 0)
        {
            PlayCallerDecisionAdvice advice = PlayCallerCatalog.RecommendFourthDown(
                _snapshot, _callingTeamDef, _pinnedKicks.Contains(KickKind.FieldGoal));
            if (_pinnedKicks.Contains(KickKind.Punt))
            {
                bool advised = advice.RecommendedKey == "fourth-punt";
                pinned.Add(new PlayCallerCardItem(
                    Key: "fourth-punt",
                    ActionKind: PlayCardActionKind.SpecialTeamsKick,
                    Title: "Punt",
                    FormationLabel: "Punt Unit",
                    ConceptBadge: "SPECIAL TEAMS",
                    DetailSummary: advised ? advice.Detail : "Flip the field with the punt team",
                    CoachReason: advised ? advice.CoachReason : null,
                    Play: null,
                    Metadata: null,
                    KickKind: KickKind.Punt));
            }

            if (_pinnedKicks.Contains(KickKind.FieldGoal))
            {
                bool advised = advice.RecommendedKey == "fourth-field-goal";
                int fgYards = EstimateFieldGoalYards(_snapshot.DownDistance);
                pinned.Add(new PlayCallerCardItem(
                    Key: "fourth-field-goal",
                    ActionKind: PlayCardActionKind.SpecialTeamsKick,
                    Title: string.Create(CultureInfo.InvariantCulture, $"Field Goal ({fgYards} yd)"),
                    FormationLabel: "Place Kick",
                    ConceptBadge: "SPECIAL TEAMS",
                    DetailSummary: advised ? advice.Detail : "Kick for three from the current spot",
                    CoachReason: advised ? advice.CoachReason : null,
                    Play: null,
                    Metadata: null,
                    KickKind: KickKind.FieldGoal));
            }

            advisedKey = pinned.Any(card => card.Key == advice.RecommendedKey) ? advice.RecommendedKey : null;
        }
        else if (!_showingOffense && _pinnedReturns.Count > 0)
        {
            pinned.AddRange(_pinnedReturns.Select(static call => ReturnCallCard(call, kickoff: false)));
        }

        return pinned;
    }

    /// <summary>
    /// #37 receiving-team return strip. A kickoff offers Middle/Left/Right; a punt adds Fair Catch.
    /// The strip only dispatches a typed command; the authority validates and executes the call.
    /// </summary>
    public void ShowReturnSelection(
        ExhibitionSnapshot snapshot,
        TeamDefinition team,
        bool kickoff,
        ReturnVariant? committed,
        bool takeFocus = false)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(team);

        bool wasVisible = _returnPanel.Visible && !UiPanelFade.IsFadingOut(_returnPanel);
        _snapshot = snapshot;
        _committedReturn = committed;
        _returnTitle.Text = kickoff ? "KICKOFF RETURN" : "PUNT RETURN";
        foreach ((ReturnVariant variant, Button button) in _returnButtons)
        {
            bool offered = !kickoff || variant != ReturnVariant.FairCatch;
            button.Visible = offered;
            button.Disabled = committed is not null || !offered;
            button.Text = committed == variant
                ? $"✓ {ReturnCallLabel(variant)}"
                : ReturnCallLabel(variant);
        }

        if (_isSuspendedForPause)
        {
            UiPanelFade.Snap(_returnPanel, visible: false);
        }
        else
        {
            UiPanelFade.Show(_returnPanel);
        }

        // Keyboard / gamepad receivers drive the strip with focus when nothing else on screen owns input (no caller
        // cards, no kick meter). Focus is taken once per appearance so it never fights the caller.
        if (_returnPanel.Visible && takeFocus && committed is null && !CallerSheetShown &&
            (!wasVisible || GetViewport()?.GuiGetFocusOwner() is null))
        {
            _returnButtons[ReturnVariant.Middle].GrabFocus();
        }
    }

    public void HideReturnSelection()
    {
        UiPanelFade.Hide(_returnPanel);
        _committedReturn = null;
    }

    public void ShowPreSnapBar(
        ExhibitionSnapshot snapshot,
        bool humanOffense,
        TeamDefinition callingTeam,
        IReadOnlyDictionary<string, PlayDefinition> offenseBook,
        TeamConditionSummary? condition = null,
        IReadOnlyList<string>? audiblePlayIds = null,
        IReadOnlyList<HotRouteState>? hotRouteOptions = null,
        bool canSlide = false,
        PlayMotion? motion = null,
        IReadOnlyList<RosterPlayerDefinition>? lineup = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(callingTeam);
        ArgumentNullException.ThrowIfNull(offenseBook);

        _snapshot = snapshot;
        _callingTeam = humanOffense || snapshot.DownDistance.IsKickoff
            ? snapshot.Possession
            : snapshot.Possession == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        _teamCondition = condition;
        _showingTryDefense = false;
        _showingReturnOnly = false;
        UiPanelFade.Hide(_callerPanel);
        SyncMatchupVisibility();
        UiPanelFade.Show(_preSnapPanel);
        Visible = !_isSuspendedForPause;
        Control? focus = GetViewport().GuiGetFocusOwner();
        bool keepAdjustmentFocus = focus is not null && AdjustmentButtons().Contains(focus);
        StringName? focusName = keepAdjustmentFocus ? focus!.Name : null;
        ReleaseMenuFocus();
        _preSnapStyle.BorderColor = new Color(callingTeam.PrimaryColorHex);
        UpdatePreSnapConditionLabel(condition);

        _preSnapStrengthButton = null;
        _preSnapDefenderButton = null;
        _audibleButtonsByPlay.Clear();
        _hotRouteButtons.Clear();
        _slideButtons.Clear();
        _manualMotionButton = null;
        _repositionButtons.Clear();
        ClearChildren(_audibleRow);
        ClearChildren(_adjustmentRow);
        _adjustmentRow.Visible = false;
        _preSnapPanel.AnchorLeft = 1f;
        _preSnapPanel.AnchorRight = 1f;
        _preSnapPanel.OffsetLeft = -16 - PreSnapPanelDesignWidth;
        _preSnapPanel.OffsetRight = -16;
        _preSnapPanel.OffsetTop = -84;
        if (humanOffense && !snapshot.DownDistance.IsKickoff)
        {
            bool flipped = snapshot.OffenseFlip is { } flip &&
                string.Equals(flip.PlayId, snapshot.SelectedOffensePlayId, StringComparison.Ordinal);
            string adjustment = snapshot.ProtectionSlide switch
            {
                ProtectionSlide.Left => " · SLIDE L",
                ProtectionSlide.Right => " · SLIDE R",
                ProtectionSlide.Center => " · SLIDE C",
                _ => string.Empty
            };
            if (snapshot.HotRoute is { } hotRoute)
            {
                adjustment += $" · HOT {ReceiverLabel(hotRoute.Slot, lineup)} {hotRoute.Route}";
            }

            if (flipped)
            {
                adjustment += " · FLIPPED";
            }

            string playName = offenseBook.TryGetValue(snapshot.SelectedOffensePlayId ?? string.Empty, out PlayDefinition? play)
                ? play.Name : FormatPlayLabel(snapshot.SelectedOffensePlayId);
            string controls = keepAdjustmentFocus
                ? "Arrows/D-pad: Move · Enter/A: Apply · F/Y: Exit"
                : "Hold Z/LT: Art · F/Y: Adjust";
            if (play is not null && BallExchange.IsOption(play))
            {
                adjustment += play.Concept == PlayConcept.SpeedOption ? " · Space/A after snap: Pitch" : " · Space/A after snap: Give";
            }
            _preSnapTitle.Text = $"{callingTeam.Abbreviation} PRE-SNAP{adjustment}";
            _preSnapPlayLabel.Text = playName;
            _preSnapHintLabel.Text = controls;
            IEnumerable<string> quickAudibles = audiblePlayIds ?? [];
            bool audibleLabelAdded = false;
            foreach (string playId in quickAudibles.Take(4))
            {
                if (!offenseBook.ContainsKey(playId) ||
                    string.Equals(playId, snapshot.SelectedOffensePlayId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!audibleLabelAdded)
                {
                    // One row label instead of an "Audible:" prefix per chip; the chips wrap inside the card.
                    var audibleLabel = new Label
                    {
                        Text = "AUDIBLE",
                        VerticalAlignment = VerticalAlignment.Center,
                        CustomMinimumSize = new Vector2(0, 26)
                    };
                    UiTheme.Style(audibleLabel, UiTheme.Label, 9, UiTheme.TextMuted);
                    _audibleRow.AddChild(audibleLabel);
                    audibleLabelAdded = true;
                }

                string captured = playId;
                Button btn = PreSnapChip(ShortPlayName(playId));
                btn.TooltipText = "Audible to " + ShortPlayName(playId);
                btn.Name = "PreSnapAudible" + playId;
                btn.Pressed += () =>
                {
                    if (!_isSuspendedForPause)
                    {
                        AudibleRequested?.Invoke(captured);
                    }
                };
                _audibleRow.AddChild(btn);
                _audibleButtonsByPlay[playId] = btn;
            }

            AddPreSnapAdjustmentControls(hotRouteOptions, canSlide, motion, lineup);
            if (keepAdjustmentFocus)
            {
                Button[] buttons = AdjustmentButtons();
                (buttons.FirstOrDefault(btn => btn.Name == focusName) ?? buttons.FirstOrDefault())?.GrabFocus();
            }
        }
        else
        {
            _preSnapTitle.Text = $"{callingTeam.Abbreviation} DEFENSE";
            _preSnapPlayLabel.Text = "Ready · adjust or wait for the snap";
            _preSnapHintLabel.Text = "Hold Z / LT: Play Art";

            if (!snapshot.DownDistance.IsKickoff && !snapshot.DownDistance.IsTryAttempt)
            {
                if (snapshot.DefensiveStrength is { Eligible: true } strength)
                {
                    DefensiveStrengthCall next = DefensiveStrengthCue.NextCall(strength);
                    Button strengthBtn = PreSnapChip($"Strength: {next}");
                    strengthBtn.Name = "PreSnapStrengthButton";
                    strengthBtn.Pressed += () =>
                    {
                        if (!_isSuspendedForPause && _snapshot?.DefensiveStrength is { Eligible: true } current)
                        {
                            DefensiveStrengthRequested?.Invoke(DefensiveStrengthCue.NextCall(current));
                        }
                    };
                    _audibleRow.AddChild(strengthBtn);
                    _preSnapStrengthButton = strengthBtn;
                }

                Button defenderBtn = PreSnapChip("Defender: Next");
                defenderBtn.Name = "PreSnapDefenderButton";
                defenderBtn.Pressed += () =>
                {
                    if (!_isSuspendedForPause)
                    {
                        DefenderSwitchRequested?.Invoke();
                    }
                };
                _audibleRow.AddChild(defenderBtn);
                _preSnapDefenderButton = defenderBtn;
                AddPreSnapDefenderStepControls();
            }
        }

        bool canFlip = humanOffense && !snapshot.DownDistance.IsKickoff && !snapshot.DownDistance.IsTryAttempt &&
            snapshot.SelectedOffensePlayId is not null;
        bool alreadyFlipped = snapshot.OffenseFlip is { } currentFlip &&
            string.Equals(currentFlip.PlayId, snapshot.SelectedOffensePlayId, StringComparison.Ordinal);
        _preSnapFlipButton.Visible = canFlip;
        _preSnapFlipButton.Disabled = alreadyFlipped;
        _preSnapFlipButton.Text = alreadyFlipped ? "FLIPPED" : "FLIP (R/R3)";
        _preSnapTimeoutButton.Visible = ExhibitionTimeouts.IsAvailable(snapshot, _callingTeam);
        _preSnapSnapButton.Visible = humanOffense;
        _preSnapPanel.OffsetBottom = -14;
        FitPreSnapPanelWidth();
    }

    /// <summary>
    /// The bar is re-anchored on every rebuild, but a container only grows when its minimum size changes. A rebuild
    /// that keeps the same content width (for example FLIP → FLIPPED) would otherwise leave the reset width in place
    /// and push SNAP past the panel edge, so the width is sized from the content explicitly.
    /// </summary>
    private void FitPreSnapPanelWidth()
    {
        float width = MathF.Max(PreSnapPanelDesignWidth, _preSnapPanel.GetCombinedMinimumSize().X);
        _preSnapPanel.OffsetLeft = _preSnapPanel.OffsetRight - width;
    }

    private const float PreSnapPanelDesignWidth = 440f;

    /// <summary>A full playbook sheet (tabs, filters, favorites), not a fixed special-teams choice.</summary>
    private bool ShowingPlaybook => !_showingKickoff && !_showingTryDefense && !_showingReturnOnly;

    /// <summary>Rounded pill button for the pre-snap card: small type, low height, quiet until hovered or focused.</summary>
    private static Button PreSnapChip(string text, bool primary = false)
    {
        Button button = ExhibitionMenuUi.CreateMenuButton(text, primary);
        button.CustomMinimumSize = new Vector2(0, 26);
        button.AddThemeFontSizeOverride("font_size", 11);
        StyleBoxFlat Pill(Color background, Color border, bool drawCenter = true)
        {
            var box = new StyleBoxFlat
            {
                BgColor = background,
                DrawCenter = drawCenter,
                BorderColor = border,
                CornerRadiusTopLeft = 13,
                CornerRadiusTopRight = 13,
                CornerRadiusBottomLeft = 13,
                CornerRadiusBottomRight = 13,
                ContentMarginLeft = 11,
                ContentMarginRight = 11,
                ContentMarginTop = 3,
                ContentMarginBottom = 3,
                AntiAliasing = true
            };
            box.SetBorderWidthAll(1);
            return box;
        }

        if (primary)
        {
            button.AddThemeStyleboxOverride("normal", Pill(UiTheme.Accent, UiTheme.Accent));
            button.AddThemeStyleboxOverride("hover", Pill(UiTheme.Accent.Lightened(0.12f), UiTheme.Accent.Lightened(0.12f)));
            button.AddThemeStyleboxOverride("pressed", Pill(UiTheme.Accent.Darkened(0.15f), UiTheme.Accent.Darkened(0.15f)));
            button.AddThemeStyleboxOverride("disabled", Pill(UiTheme.AccentDeep.Darkened(0.4f), UiTheme.AccentDeep.Darkened(0.4f)));
        }
        else
        {
            button.AddThemeStyleboxOverride("normal", Pill(new Color(1, 1, 1, 0.06f), UiTheme.Hairline));
            button.AddThemeStyleboxOverride("hover", Pill(new Color(1, 1, 1, 0.13f), UiTheme.HairlineStrong));
            button.AddThemeStyleboxOverride("pressed", Pill(new Color(UiTheme.Accent, 0.22f), UiTheme.Accent));
            button.AddThemeStyleboxOverride("disabled", Pill(new Color(1, 1, 1, 0.025f), new Color(1, 1, 1, 0.06f)));
            button.AddThemeColorOverride("font_color", UiTheme.TextPrimary);
            button.AddThemeColorOverride("font_disabled_color", UiTheme.TextMuted);
        }

        StyleBoxFlat focus = Pill(Colors.Transparent, UiTheme.TextPrimary, drawCenter: false);
        focus.SetBorderWidthAll(2);
        button.AddThemeStyleboxOverride("focus", focus);
        return button;
    }
    internal float PreSnapPanelWidthForCheck => _preSnapPanel.OffsetRight - _preSnapPanel.OffsetLeft;
    internal float PreSnapContentWidthForCheck => _preSnapPanel.GetCombinedMinimumSize().X;
    internal const float PreSnapPanelDesignWidthForCheck = PreSnapPanelDesignWidth;

    private static string ReceiverLabel(int slot, IReadOnlyList<RosterPlayerDefinition>? lineup) =>
        lineup is not null && slot >= 0 && slot < lineup.Count
            ? FormattableString.Invariant($"#{lineup[slot].JerseyNumber}")
            : FormattableString.Invariant($"P{slot + 1}");

    private void AddPreSnapAdjustmentControls(
        IReadOnlyList<HotRouteState>? hotRouteOptions, bool canSlide, PlayMotion? motion,
        IReadOnlyList<RosterPlayerDefinition>? lineup)
    {
        if (hotRouteOptions is { Count: > 0 })
        {
            foreach (HotRouteState option in hotRouteOptions.Take(4))
            {
                Button btn = PreSnapChip($"Hot {ReceiverLabel(option.Slot, lineup)} {option.Route}");
                btn.Name = FormattableString.Invariant($"PreSnapHotRoute{option.Slot}");
                HotRouteState captured = option;
                btn.Pressed += () =>
                {
                    if (!_isSuspendedForPause)
                    {
                        HotRouteRequested?.Invoke(captured);
                    }
                };
                _adjustmentRow.AddChild(btn);
                _hotRouteButtons.Add(btn);
            }
        }

        if (canSlide)
        {
            foreach (ProtectionSlide slide in new[] { ProtectionSlide.Left, ProtectionSlide.Right, ProtectionSlide.Center })
            {
                string label = slide switch
                {
                    ProtectionSlide.Left => "Slide L",
                    ProtectionSlide.Right => "Slide R",
                    _ => "Slide C"
                };
                Button btn = PreSnapChip(label);
                btn.Name = "PreSnapSlide" + slide;
                ProtectionSlide captured = slide;
                btn.Pressed += () =>
                {
                    if (!_isSuspendedForPause)
                    {
                        ProtectionSlideRequested?.Invoke(captured);
                    }
                };
                _adjustmentRow.AddChild(btn);
                _slideButtons[slide] = btn;
            }
        }

        if (motion is not null)
        {
            Button button = PreSnapChip($"Motion {ReceiverLabel(motion.Slot, lineup)}");
            button.Name = "PreSnapManualMotion";
            button.Pressed += () =>
            {
                if (!_isSuspendedForPause)
                {
                    ManualMotionRequested?.Invoke(motion);
                }
            };
            _adjustmentRow.AddChild(button);
            _manualMotionButton = button;
        }

        _adjustmentRow.Visible = _adjustmentRow.GetChildCount() > 0;
    }

    private Button[] AdjustmentButtons() =>
        [.. _audibleButtonsByPlay.Values, .. _hotRouteButtons, .. _slideButtons.Values,
            .. _manualMotionButton is { } motion ? new[] { motion } : []];

    internal bool HandleOffenseAdjustmentInput(InputEvent input)
    {
        if (_isSuspendedForPause || UiPanelFade.IsFadingOut(_preSnapPanel) || !_preSnapSnapButton.IsVisibleInTree() ||
            !input.IsPressed() || input.IsEcho())
        {
            return false;
        }

        Button[] buttons = AdjustmentButtons();
        int index = Array.IndexOf(buttons, GetViewport().GuiGetFocusOwner());
        if (input is InputEventKey { PhysicalKeycode: Key.F } or InputEventJoypadButton { ButtonIndex: JoyButton.Y } &&
            buttons.Length > 0)
        {
            if (index >= 0)
            {
                buttons[index].ReleaseFocus();
            }
            else
            {
                buttons[0].GrabFocus();
            }

            const string closed = "Hold Z/LT: Art · F/Y: Adjust";
            const string open = "Arrows/D-pad: Move · Enter/A: Apply · F/Y: Exit";
            _preSnapHintLabel.Text = _preSnapHintLabel.Text.Replace(index >= 0 ? open : closed,
                index >= 0 ? closed : open, StringComparison.Ordinal);
            return true;
        }

        if (index < 0)
        {
            return false;
        }

        switch (input)
        {
            case InputEventKey { PhysicalKeycode: Key.Left or Key.Up }:
            case InputEventJoypadButton { ButtonIndex: JoyButton.DpadLeft or JoyButton.DpadUp }:
                buttons[(index + buttons.Length - 1) % buttons.Length].GrabFocus();
                return true;
            case InputEventKey { PhysicalKeycode: Key.Right or Key.Down }:
            case InputEventJoypadButton { ButtonIndex: JoyButton.DpadRight or JoyButton.DpadDown }:
                buttons[(index + 1) % buttons.Length].GrabFocus();
                return true;
            case InputEventKey { PhysicalKeycode: Key.Enter }:
            case InputEventJoypadButton { ButtonIndex: JoyButton.A }:
                buttons[index].EmitSignal(BaseButton.SignalName.Pressed);
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Mouse/touch affordances for the #23 defensive step. Focus is disabled so the gamepad stick and D-pad keep
    /// their existing pre-snap meaning; keyboard and gamepad users nudge through the controller bindings instead.
    /// </summary>
    private void AddPreSnapDefenderStepControls()
    {
        (DefenderStepDirection Direction, string Label)[] steps =
        [
            (DefenderStepDirection.Press, "Step ↑"),
            (DefenderStepDirection.Drop, "Step ↓"),
            (DefenderStepDirection.Left, "Step ←"),
            (DefenderStepDirection.Right, "Step →")
        ];
        foreach ((DefenderStepDirection direction, string label) in steps)
        {
            Button stepBtn = PreSnapChip(label);
            stepBtn.Name = "PreSnapStep" + direction;
            stepBtn.FocusMode = Control.FocusModeEnum.None;
            DefenderStepDirection captured = direction;
            stepBtn.Pressed += () =>
            {
                if (!_isSuspendedForPause)
                {
                    DefenderStepRequested?.Invoke(captured);
                }
            };
            _audibleRow.AddChild(stepBtn);
            _repositionButtons.Add(stepBtn);
        }

        Button confirmBtn = PreSnapChip("Commit", primary: true);
        confirmBtn.Name = "PreSnapStepConfirm";
        confirmBtn.FocusMode = Control.FocusModeEnum.None;
        confirmBtn.Pressed += () =>
        {
            if (!_isSuspendedForPause)
            {
                DefenderStepConfirmRequested?.Invoke();
            }
        };
        _audibleRow.AddChild(confirmBtn);
        _repositionButtons.Add(confirmBtn);
    }

    /// <summary>Filled by the controller from the committed snapshot and the pending step; never authoritative.</summary>
    public void SetDefenderRepositionHint(string text, bool visible)
    {
        string hint = text ?? string.Empty;
        _preSnapRepositionLabel.Text = hint;
        _preSnapRepositionLabel.Visible = visible && !string.IsNullOrWhiteSpace(hint);
    }

    public void HideAll()
    {
        UiPanelFade.Hide(_callerPanel);
        SyncMatchupVisibility();
        UiPanelFade.Hide(_preSnapPanel);
        HideReturnSelection();
        _savedFocusCardKey = null;
        _savedFocusControl = null;
        ReleaseMenuFocus();
    }

    internal void HandleInputForCheck(InputEvent @event) => _UnhandledInput(@event);

    /// <summary>Completes running caller-layer fades so checks read settled visibility without frames.</summary>
    internal void SettleFadesForCheck() => SettleActiveFades();

    private void SettleActiveFades()
    {
        UiPanelFade.Settle(_callerPanel);
        UiPanelFade.Settle(_matchupPanel);
        UiPanelFade.Settle(_preSnapPanel);
        UiPanelFade.Settle(_returnPanel);
    }

    internal bool IsReturnSelectionVisible => _returnPanel.Visible;
    internal ReturnVariant? SelectedReturnCallForCheck => _committedReturn;
    internal IReadOnlyList<string> ReturnCallLabelsForCheck =>
        ReturnShown
            ? [.. _returnButtons.Where(static pair => pair.Value.IsVisibleInTree()).Select(static pair => pair.Value.Text)]
            : [];

    internal bool HasReturnCallControlForCheck(ReturnVariant variant) =>
        ReturnShown && _returnButtons.TryGetValue(variant, out Button? button) && button.IsVisibleInTree();

    internal bool ActivateReturnCallControlForCheck(ReturnVariant variant) =>
        ReturnShown && _returnButtons.TryGetValue(variant, out Button? button) && !button.Disabled &&
        PressPreSnapControlForCheck(button);

    internal bool HasStrengthControlForCheck => PreSnapShown && _preSnapStrengthButton is { } button && button.IsVisibleInTree();
    internal bool HasPreSnapTimeoutForCheck => PreSnapShown && _preSnapTimeoutButton.IsVisibleInTree();
    internal bool HasDefenderSwitchControlForCheck => PreSnapShown && _preSnapDefenderButton is { } button && button.IsVisibleInTree();
    internal bool HasFlipControlForCheck => PreSnapShown && _preSnapFlipButton.IsVisibleInTree() && !_preSnapFlipButton.Disabled;
    internal bool HasDefenderStepControlForCheck => PreSnapShown && _repositionButtons.Any(static button => button.IsVisibleInTree());
    internal bool HasDefenderRepositionHintForCheck =>
        _preSnapRepositionLabel.Visible && !string.IsNullOrWhiteSpace(_preSnapRepositionLabel.Text);
    internal string DefenderRepositionHintForCheck => _preSnapRepositionLabel.Text;
    internal string StrengthControlTextForCheck => _preSnapStrengthButton?.Text ?? string.Empty;
    internal string DefenderSwitchControlTextForCheck => _preSnapDefenderButton?.Text ?? string.Empty;
    internal string FlipControlTextForCheck => _preSnapFlipButton.Text;
    internal bool IsTimeoutControlVisibleForCheck => _timeoutButton.Visible;
    internal string CallerHeaderForCheck => _callerHeader.Text;
    internal string CallerHintForCheck => _hintLabel.Text;
    internal bool IsPreSnapTimeoutControlVisibleForCheck => _preSnapTimeoutButton.Visible;

    internal bool ActivateStrengthControlForCheck() => PressPreSnapControlForCheck(_preSnapStrengthButton);

    internal bool ActivateDefenderSwitchControlForCheck() => PressPreSnapControlForCheck(_preSnapDefenderButton);

    internal bool ActivateFlipControlForCheck() =>
        _preSnapFlipButton.Visible && !_preSnapFlipButton.Disabled && PressPreSnapControlForCheck(_preSnapFlipButton);

    internal static void ResetSharedPreferencesForCheck() => PlayCallerPreferences.Shared.Reset();

    internal bool HasAudibleControlForCheck(string playId) =>
        PreSnapShown && _audibleButtonsByPlay.TryGetValue(playId, out Button? button) && button.IsVisibleInTree();

    internal bool ActivateAudibleControlForCheck(string playId) =>
        PreSnapShown && _audibleButtonsByPlay.TryGetValue(playId, out Button? button) && PressPreSnapControlForCheck(button);

    internal bool HasHotRouteControlForCheck => PreSnapShown && _hotRouteButtons.Any(static button => button.IsVisibleInTree());

    internal string HotRouteControlTextForCheck =>
        PreSnapShown ? _hotRouteButtons.FirstOrDefault(static button => button.IsVisibleInTree())?.Text ?? string.Empty : string.Empty;

    internal bool ActivateHotRouteControlForCheck() =>
        PreSnapShown && PressPreSnapControlForCheck(_hotRouteButtons.FirstOrDefault(static button => button.IsVisibleInTree()));

    internal bool HasProtectionSlideControlForCheck(ProtectionSlide slide) =>
        PreSnapShown && _slideButtons.TryGetValue(slide, out Button? button) && button.IsVisibleInTree();

    internal bool ActivateProtectionSlideControlForCheck(ProtectionSlide slide) =>
        PreSnapShown && _slideButtons.TryGetValue(slide, out Button? button) && PressPreSnapControlForCheck(button);

    private bool PressPreSnapControlForCheck(Button? button)
    {
        if (_isSuspendedForPause || button is not { } target || !target.IsVisibleInTree() ||
            (UiPanelFade.IsFadingOut(_preSnapPanel) && _preSnapPanel.IsAncestorOf(target)) ||
            (UiPanelFade.IsFadingOut(_returnPanel) && _returnPanel.IsAncestorOf(target)))
        {
            return false;
        }

        target.EmitSignal(BaseButton.SignalName.Pressed);
        return true;
    }

    internal ScrollContainer GridScrollForCheck => _gridScroll;

    internal Button? CardButtonForCheck(string key) => _cardButtonsByKey.GetValueOrDefault(key);

    internal void SelectCategoryForCheck(PlayCallerCategory category)
    {
        SetActiveCategory(category);
        RebuildTabsAndGrid();
    }

    internal void SelectSubFilterForCheck(string filter)
    {
        SetCurrentSubFilter(filter);
        RebuildTabsAndGrid();
    }

    internal bool FocusCardByKeyForCheck(string key)
    {
        if (!_cardButtonsByKey.TryGetValue(key, out Button? button))
        {
            return false;
        }

        if (!_isSuspendedForPause && IsInsideTree())
        {
            button.GrabFocus();
        }

        PlayCallerCardItem? item = _currentCards.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.Ordinal));
        if (item is not null)
        {
            UpdateInspector(item);
        }

        return true;
    }

    internal bool ActivateFocusedCardForCheck()
    {
        if (_isSuspendedForPause || _focusedCard is null)
        {
            return false;
        }

        ActivateCard(_focusedCard);
        return true;
    }

    internal string? GetCurrentFocusedCardKey()
    {
        if (!IsInsideTree())
        {
            return _focusedCard?.Key;
        }

        Control? owner = GetViewport()?.GuiGetFocusOwner();
        if (owner is null)
        {
            return null;
        }

        foreach (KeyValuePair<string, Button> pair in _cardButtonsByKey)
        {
            if (ReferenceEquals(pair.Value, owner))
            {
                return pair.Key;
            }
        }

        return null;
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_isSuspendedForPause || !Visible)
        {
            return;
        }

        // Gamepad LT / RT analog triggers for sub-filter cycling (edge-triggered).
        if (CallerSheetShown && ShowingPlaybook &&
            @event is InputEventJoypadMotion motion &&
            motion.Axis is JoyAxis.TriggerLeft or JoyAxis.TriggerRight)
        {
            bool pressedNow = motion.AxisValue >= 0.65f;
            if (motion.Axis == JoyAxis.TriggerLeft)
            {
                if (pressedNow && !_leftTriggerHeld && CycleSubFilter(-1))
                {
                    GetViewport()?.SetInputAsHandled();
                }

                _leftTriggerHeld = pressedNow;
            }
            else
            {
                if (pressedNow && !_rightTriggerHeld && CycleSubFilter(1))
                {
                    GetViewport()?.SetInputAsHandled();
                }

                _rightTriggerHeld = pressedNow;
            }

            return;
        }

        if (!@event.IsPressed() || @event.IsEcho())
        {
            return;
        }

        if (CallerSheetShown && _lastSecondKickButton.HasFocus() &&
            @event is InputEventJoypadButton { ButtonIndex: JoyButton.A })
        {
            _lastSecondKickButton.EmitSignal(BaseButton.SignalName.Pressed);
            GetViewport()?.SetInputAsHandled();
            return;
        }

        // The project's ui_accept map does not include gamepad A, so the focused card is activated
        // explicitly. Only the card that actually owns viewport focus is accepted.
        if (CallerSheetShown &&
            @event is InputEventJoypadButton { ButtonIndex: JoyButton.A } &&
            GetCurrentFocusedCardKey() is { } focusedKey)
        {
            PlayCallerCardItem? focused = _currentCards.FirstOrDefault(
                card => string.Equals(card.Key, focusedKey, StringComparison.Ordinal));
            if (focused is not null)
            {
                ActivateCard(focused);
                GetViewport()?.SetInputAsHandled();
                return;
            }
        }

        if (CallerSheetShown && ShowingPlaybook)
        {
            bool prevCategory = @event is InputEventKey { PhysicalKeycode: Key.Q } ||
                @event is InputEventJoypadButton { ButtonIndex: JoyButton.LeftShoulder };
            bool nextCategory = @event is InputEventKey { PhysicalKeycode: Key.E } ||
                @event is InputEventJoypadButton { ButtonIndex: JoyButton.RightShoulder };
            if (prevCategory || nextCategory)
            {
                PlayCallerCategory[] categories = Enum.GetValues<PlayCallerCategory>();
                int index = Array.IndexOf(categories, ActiveCategory);
                int next = (index + (nextCategory ? 1 : -1) + categories.Length) % categories.Length;
                SetActiveCategory(categories[next]);
                RebuildTabsAndGrid();
                GetViewport()?.SetInputAsHandled();
                return;
            }

            bool prevFilter = @event is InputEventKey { PhysicalKeycode: Key.Z or Key.Bracketleft };
            bool nextFilter = @event is InputEventKey { PhysicalKeycode: Key.C or Key.Bracketright };
            if ((prevFilter || nextFilter) && CycleSubFilter(nextFilter ? 1 : -1))
            {
                GetViewport()?.SetInputAsHandled();
                return;
            }

            bool toggleFavorite = @event is InputEventKey { PhysicalKeycode: Key.F } ||
                @event is InputEventJoypadButton { ButtonIndex: JoyButton.Y };
            if (toggleFavorite && !_showingTryDefense && _focusedCard?.Play is not null)
            {
                ToggleFocusedFavorite();
                GetViewport()?.SetInputAsHandled();
                return;
            }
        }

        if (PreSnapShown && PlayFlipControls.IsFlipInput(@event) &&
            _preSnapFlipButton.Visible && !_preSnapFlipButton.Disabled)
        {
            FlipRequested?.Invoke();
            GetViewport()?.SetInputAsHandled();
            return;
        }

        if (@event is InputEventKey { PhysicalKeycode: Key.T } &&
            ((CallerSheetShown && _timeoutButton.IsVisibleInTree()) ||
             (PreSnapShown && _preSnapTimeoutButton.IsVisibleInTree())))
        {
            TimeoutRequested?.Invoke(_callingTeam);
            GetViewport()?.SetInputAsHandled();
        }
    }

    private bool CycleSubFilter(int delta)
    {
        if (_visibleSubFilterLabels.Count <= 1)
        {
            return false;
        }

        string current = GetCurrentSubFilter();
        int idx = _visibleSubFilterLabels.IndexOf(current);
        if (idx < 0)
        {
            idx = 0;
        }

        int next = (idx + delta + _visibleSubFilterLabels.Count) % _visibleSubFilterLabels.Count;
        SetCurrentSubFilter(_visibleSubFilterLabels[next]);
        RebuildTabsAndGrid();
        return true;
    }

    private void ToggleFocusedFavorite()
    {
        if (_isSuspendedForPause || _focusedCard?.Play is not { } play)
        {
            return;
        }

        string focusedKey = _focusedCard.Key;
        _catalog.ToggleFavorite(_showingOffense, play.Id);
        RebuildTabsAndGrid(preferFocusKey: focusedKey);
    }

    private void RebuildTabsAndGrid(string? preferFocusKey = null)
    {
        ClearChildren(_tabsRow);
        ClearChildren(_subFiltersRow);
        ClearChildren(_playGrid);
        _cardButtonsByKey.Clear();
        _currentCards.Clear();
        _visibleCategoryLabels.Clear();
        _visibleSubFilterLabels.Clear();
        _emptyStateLabel.Visible = false;
        _gridScroll.Visible = true;
        bool kickChoice = _showingKickoff || _showingTryDefense || _showingReturnOnly;
        _inspectorPanel.Visible = !kickChoice;
        _gridScroll.CustomMinimumSize = new Vector2(0, kickChoice ? TallPlayCardHeight : PlayGridMinimumHeight);

        Color accent = _callingTeamDef is not null ? new Color(_callingTeamDef.PrimaryColorHex) : new Color("#4ebaff");
        Button? focusTarget = null;

        if (_showingKickoff)
        {
            _tabsRow.Visible = false;
            _subFiltersRow.Visible = false;
            _playGrid.Columns = 2;
            SetHint("←/→ or D-pad: Select  |  Enter/A: Confirm");

            var stdItem = new PlayCallerCardItem(
                Key: "kickoff-standard",
                ActionKind: PlayCardActionKind.SpecialTeamsKick,
                Title: "Standard Kickoff",
                FormationLabel: "Kickoff Coverage",
                ConceptBadge: "SPECIAL TEAMS",
                DetailSummary: string.Empty,
                CoachReason: null,
                Play: null,
                Metadata: null,
                KickKind: KickKind.Kickoff);
            var onsideItem = new PlayCallerCardItem(
                Key: "kickoff-onside",
                ActionKind: PlayCardActionKind.SpecialTeamsKick,
                Title: _canOnside ? "Onside Kick" : "Onside Kick (Must Trail)",
                FormationLabel: "Hands Team",
                ConceptBadge: "SPECIAL TEAMS",
                DetailSummary: string.Empty,
                CoachReason: null,
                Play: null,
                Metadata: null,
                KickKind: KickKind.OnsideKick);

            _currentCards.Add(stdItem);
            _currentCards.Add(onsideItem);

            Button stdBtn = CreatePlayCardButton(stdItem, accent, disabled: false, tallCard: true);
            Button onsideBtn = CreatePlayCardButton(onsideItem, accent, disabled: !_canOnside, tallCard: true);
            _playGrid.AddChild(stdBtn);
            _playGrid.AddChild(onsideBtn);
            _cardButtonsByKey[stdItem.Key] = stdBtn;
            _cardButtonsByKey[onsideItem.Key] = onsideBtn;
            focusTarget = stdBtn;
            UpdateInspector(stdItem);
        }
        else if (_showingTryDefense)
        {
            _tabsRow.Visible = false;
            _subFiltersRow.Visible = false;
            _playGrid.Columns = 2;
            SetHint("←/→ or D-pad: Select  |  Enter/A: Confirm");

            PlayDefinition block = _tryBlock!;
            PlayDefinition safe = _trySafe!;
            var blockItem = new PlayCallerCardItem(
                Key: "try-defense-block",
                ActionKind: PlayCardActionKind.SpecialTeamsDefense,
                Title: "Field Goal Block",
                FormationLabel: PlaceKickDefenseSummary(block, "Block Unit"),
                ConceptBadge: "SPECIAL TEAMS",
                DetailSummary: "Load the gap and pressure the kick",
                CoachReason: "PRESSURE",
                Play: block,
                Metadata: null,
                SpecialTeamsPlayId: _placeKickBlockCallId ?? block.Id);
            var safeItem = new PlayCallerCardItem(
                Key: "try-defense-safe",
                ActionKind: PlayCardActionKind.SpecialTeamsDefense,
                Title: "Place Kick Safe",
                FormationLabel: PlaceKickDefenseSummary(safe, "Safe Unit"),
                ConceptBadge: "SPECIAL TEAMS",
                DetailSummary: "Contain the edges and protect against the fake",
                CoachReason: null,
                Play: safe,
                Metadata: null,
                SpecialTeamsPlayId: _placeKickSafeCallId ?? safe.Id);

            _currentCards.Add(blockItem);
            _currentCards.Add(safeItem);

            Button blockBtn = CreatePlayCardButton(blockItem, accent, disabled: false, tallCard: true);
            Button safeBtn = CreatePlayCardButton(safeItem, accent, disabled: false, tallCard: true);
            _playGrid.AddChild(blockBtn);
            _playGrid.AddChild(safeBtn);
            _cardButtonsByKey[blockItem.Key] = blockBtn;
            _cardButtonsByKey[safeItem.Key] = safeBtn;
            focusTarget = blockBtn;
            UpdateInspector(blockItem);
        }
        else if (_showingReturnOnly)
        {
            _tabsRow.Visible = false;
            _subFiltersRow.Visible = false;
            ReturnVariant[] calls = _returnOnlyKickoff
                ? [ReturnVariant.Middle, ReturnVariant.Left, ReturnVariant.Right]
                : [ReturnVariant.Middle, ReturnVariant.Left, ReturnVariant.Right, ReturnVariant.FairCatch];
            _playGrid.Columns = calls.Length;
            SetHint("←/→ or D-pad: Select  |  Enter/A: Call the return");
            foreach (ReturnVariant call in calls)
            {
                PlayCallerCardItem item = ReturnCallCard(call, _returnOnlyKickoff);
                _currentCards.Add(item);
                Button button = CreatePlayCardButton(item, accent, disabled: false, tallCard: true);
                _playGrid.AddChild(button);
                _cardButtonsByKey[item.Key] = button;
            }

            PlayCallerCardItem focused = _currentCards.Find(card =>
                string.Equals(card.Key, preferFocusKey, StringComparison.Ordinal)) ?? _currentCards[0];
            focusTarget = _cardButtonsByKey[focused.Key];
            UpdateInspector(focused);
        }
        else if (_snapshot is not null && _callingTeamDef is not null)
        {
            IReadOnlyDictionary<string, PlayDefinition>? playbook = _showingOffense ? _offenseBook : _defenseBook;
            if (playbook is not null)
            {
                _tabsRow.Visible = true;
                _playGrid.Columns = 3;
                // Only the offense can flip (the authority rejects a defensive flip), so the defense hint omits it.
                SetHint(
                    "D-Pad/Arrows: Browse  |  Enter/A: Call  |  Q/E or LB/RB: Category  |  Z/C or LT/RT: Filter  |  F/Y: Favorite" +
                    (_showingOffense ? "  |  R/R3: Flip pre-snap" : string.Empty));

                // Bumper hint left
                _tabsRow.AddChild(CreateKeyGlyph("Q/LB"));

                foreach (PlayCallerCategory category in Enum.GetValues<PlayCallerCategory>())
                {
                    PlayCallerCategory captured = category;
                    int countHint = category switch
                    {
                        PlayCallerCategory.Favorites => (_showingOffense ? _catalog.OffenseFavorites : _catalog.DefenseFavorites).Count,
                        PlayCallerCategory.Recent => (_showingOffense ? _catalog.OffenseRecent : _catalog.DefenseRecent).Count,
                        _ => -1
                    };
                    string label = PlayCallerCatalog.CategoryLabel(category, countHint);
                    _visibleCategoryLabels.Add(label);
                    Button tabBtn = CreateTabButton(label, category == ActiveCategory);
                    tabBtn.FocusMode = Control.FocusModeEnum.None; // Cycled with Q/E or LB/RB or mouse click so D-pad stays in grid.
                    tabBtn.Pressed += () =>
                    {
                        if (_isSuspendedForPause)
                        {
                            return;
                        }

                        SetActiveCategory(captured);
                        RebuildTabsAndGrid();
                    };
                    _tabsRow.AddChild(tabBtn);
                }

                _tabsRow.AddChild(CreateKeyGlyph("E/RB"));

                // Sub-filters row for Formation & Concept tabs
                bool includeSt = _showingOffense && !_snapshot.DownDistance.IsTryAttempt && !_snapshot.DownDistance.IsKickoff;
                IReadOnlyList<string> subFilters = PlayCallerCatalog.GetSubFilters(_showingOffense, ActiveCategory, playbook, includeSt);
                if (subFilters.Count > 0)
                {
                    _subFiltersRow.Visible = true;
                    string activeFilter = GetCurrentSubFilter();
                    if (!subFilters.Contains(activeFilter, StringComparer.Ordinal))
                    {
                        activeFilter = subFilters[0];
                        SetCurrentSubFilter(activeFilter);
                    }

                    _subFiltersRow.AddChild(CreateKeyGlyph("Z/C"));

                    foreach (string filter in subFilters)
                    {
                        string captured = filter;
                        _visibleSubFilterLabels.Add(filter);
                        bool selected = string.Equals(filter, activeFilter, StringComparison.Ordinal);
                        string pillText = ActiveCategory switch
                        {
                            PlayCallerCategory.Formation => PlayCallerInsights.FormationPillLabel(filter,
                                PlayCallerInsights.CountPlaysInFormation(playbook, _showingOffense, filter)),
                            PlayCallerCategory.Package => PlayCallerCatalog.PersonnelPackageLabel(filter, _showingOffense),
                            _ => filter
                        };
                        Button pill = CreateFilterChip(pillText, selected);
                        pill.FocusMode = Control.FocusModeEnum.None;
                        pill.Pressed += () =>
                        {
                            if (_isSuspendedForPause)
                            {
                                return;
                            }

                            SetCurrentSubFilter(captured);
                            RebuildTabsAndGrid();
                        };
                        _subFiltersRow.AddChild(pill);
                    }
                }
                else
                {
                    _subFiltersRow.Visible = false;
                }

                List<PlayCallerCardItem> pinned = BuildPinnedCards(out string? advisedKey);
                IEnumerable<PlayCallerCardItem> cards = _catalog.BuildCards(
                    _snapshot, _callingTeam, _callingTeamDef, _showingOffense, ActiveCategory, GetCurrentSubFilter(), playbook);
                if (pinned.Any(static card => card.ActionKind == PlayCardActionKind.SpecialTeamsKick))
                {
                    // The pinned punt / field goal replace the catalog's generic special-teams cards.
                    cards = cards.Where(static card => card.ActionKind != PlayCardActionKind.SpecialTeamsKick);
                }

                foreach (PlayCallerCardItem card in pinned.Concat(cards))
                {
                    _currentCards.Add(card);
                    Button cardBtn = CreatePlayCardButton(card, accent, disabled: false, tallCard: false);
                    _playGrid.AddChild(cardBtn);
                    _cardButtonsByKey[card.Key] = cardBtn;
                }

                if (_currentCards.Count == 0)
                {
                    _gridScroll.Visible = false;
                    _emptyStateLabel.Visible = true;
                    _emptyStateLabel.Text = ActiveCategory == PlayCallerCategory.Favorites
                        ? "No favorite plays yet.\nBrowse Suggestions, Formation, or Concept and press F (or Gamepad Y) to star plays."
                        : "No recent calls yet.\nPlays you call during this game will appear here for quick repeat access.";
                    UpdateInspector(null);
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(preferFocusKey) &&
                        _cardButtonsByKey.TryGetValue(preferFocusKey, out Button? preferredBtn))
                    {
                        focusTarget = preferredBtn;
                        PlayCallerCardItem? preferredItem = _currentCards.FirstOrDefault(
                            c => string.Equals(c.Key, preferFocusKey, StringComparison.Ordinal));
                        UpdateInspector(preferredItem ?? _currentCards[0]);
                    }
                    else
                    {
                        // The coach's pick if it is a pinned card; otherwise the first regular play, so a pinned
                        // punt never steals the default focus from the play list.
                        PlayCallerCardItem first = _currentCards.Find(card =>
                                string.Equals(card.Key, advisedKey, StringComparison.Ordinal)) ??
                            _currentCards.Skip(pinned.Count).FirstOrDefault() ?? _currentCards[0];
                        focusTarget = _cardButtonsByKey[first.Key];
                        UpdateInspector(first);
                    }
                }
            }
        }

        WireGridFocusNeighbors();
        // Two-card special-teams and try choices use a compact sheet; full play books use the tall one. The panel
        // grows upward if its content ever needs more room.
        _callerPanel.OffsetTop = _tabsRow.Visible ? CallerSheetTopOffset
            : kickChoice ? KickChoiceSheetTopOffset
            : CompactSheetTopOffset;

        if (!_isSuspendedForPause && focusTarget is not null && IsInsideTree())
        {
            focusTarget.GrabFocus();
        }
    }

    private Button CreatePlayCardButton(PlayCallerCardItem item, Color accent, bool disabled, bool tallCard)
    {
        var btn = new Button
        {
            Name = "Card_" + item.Key,
            FocusMode = Control.FocusModeEnum.All,
            Disabled = disabled,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, tallCard ? TallPlayCardHeight : 122),
            ClipText = true
        };

        // Broadcast play card: dark tile, white focus frame, no chrome when idle.
        btn.AddThemeStyleboxOverride("normal", CreateCardStyle(new Color("#ffffff0a"), new Color("#ffffff12"), 1));
        btn.AddThemeStyleboxOverride("hover", CreateCardStyle(new Color("#ffffff14"), new Color("#ffffff40"), 1));
        btn.AddThemeStyleboxOverride("focus", CreateCardStyle(new Color("#ffffff00"), UiTheme.TextPrimary, 2));
        btn.AddThemeStyleboxOverride("pressed", CreateCardStyle(new Color("#ffffff1f"), UiTheme.Accent, 2));
        btn.AddThemeStyleboxOverride("disabled", CreateCardStyle(new Color("#ffffff05"), new Color("#ffffff0a"), 1));

        var cardVbox = new VBoxContainer
        {
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 1,
            OffsetLeft = 6,
            OffsetRight = -6,
            OffsetTop = 5,
            OffsetBottom = -5,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        cardVbox.AddThemeConstantOverride("separation", 3);
        btn.AddChild(cardVbox);

        // Title + star row
        var titleRow = new HBoxContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        titleRow.AddThemeConstantOverride("separation", 4);
        cardVbox.AddChild(titleRow);

        var titleLabel = new Label
        {
            Text = item.Title,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        UiTheme.Style(titleLabel, UiTheme.Heading, 13, disabled ? UiTheme.TextMuted : UiTheme.TextPrimary, uppercase: true);
        titleRow.AddChild(titleLabel);

        bool isFav = !_showingTryDefense && item.Play is not null && _catalog.IsFavorite(_showingOffense, item.Play.Id);
        if (isFav)
        {
            var starLabel = new Label
            {
                Text = "★",
                MouseFilter = Control.MouseFilterEnum.Ignore
            };
            UiTheme.Style(starLabel, UiTheme.Heading, 12, UiTheme.Gold);
            titleRow.AddChild(starLabel);
        }

        // Procedural Play Diagram
        PlayDiagramModel diagramModel = BuildDiagramForCard(item);
        var diagram = new PlayDiagramControl
        {
            CustomMinimumSize = new Vector2(0, tallCard ? 108 : 74),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsVertical = Control.SizeFlags.ExpandFill
        };
        diagram.SetModel(diagramModel, accent, largeMode: tallCard);
        cardVbox.AddChild(diagram);
        // Diagram leads the card; the name and metadata sit beneath it.
        cardVbox.MoveChild(diagram, 0);

        // Bottom metadata row: Formation + Concept/Shell Badge
        var metaRow = new HBoxContainer
        {
            Visible = !_showingKickoff && !_showingTryDefense && !_showingReturnOnly,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        metaRow.AddThemeConstantOverride("separation", 4);
        cardVbox.AddChild(metaRow);

        var formLabel = new Label
        {
            Text = item.FormationLabel,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        UiTheme.Style(formLabel, UiTheme.Label, 9, UiTheme.TextMuted, uppercase: true);
        metaRow.AddChild(formLabel);

        (Color badgeBg, Color badgeBorder) = BadgeColorsFor(item);
        var badgePanel = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        badgePanel.AddThemeStyleboxOverride("panel", CreatePillStyle(badgeBg, badgeBorder));
        metaRow.AddChild(badgePanel);

        var badgeLabel = new Label
        {
            Text = item.ConceptBadge,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        UiTheme.Style(badgeLabel, UiTheme.Label, 8, UiTheme.TextOnLight, uppercase: true);
        badgePanel.AddChild(badgeLabel);

        PlayCallerCardItem captured = item;
        btn.FocusEntered += () =>
        {
            diagram.SetHighlighted(true);
            UpdateInspector(captured);
            if (_gridScroll.Visible && IsInsideTree())
            {
                _gridScroll.EnsureControlVisible(btn);
            }
        };
        btn.FocusExited += () => diagram.SetHighlighted(false);
        btn.MouseEntered += () => UpdateInspector(captured);
        btn.Pressed += () =>
        {
            if (!_isSuspendedForPause)
            {
                ActivateCard(captured);
            }
        };

        return btn;
    }

    private void WireGridFocusNeighbors()
    {
        int count = _currentCards.Count;
        if (count == 0)
        {
            return;
        }

        int cols = Math.Max(1, _playGrid.Columns);
        var buttons = new List<Button>(count);
        foreach (PlayCallerCardItem card in _currentCards)
        {
            if (_cardButtonsByKey.TryGetValue(card.Key, out Button? button))
            {
                buttons.Add(button);
            }
        }

        for (int i = 0; i < buttons.Count; i++)
        {
            Button btn = buttons[i];
            int row = i / cols;
            int col = i % cols;
            int rowStart = row * cols;
            int rowEnd = Math.Min(buttons.Count - 1, rowStart + cols - 1);

            Button left = i > rowStart ? buttons[i - 1] : buttons[rowEnd];
            Button right = i < rowEnd ? buttons[i + 1] : buttons[rowStart];
            int upIdx = i - cols;
            int downIdx = i + cols;
            Button up = upIdx >= 0 ? buttons[upIdx] : btn;
            Button down = downIdx < buttons.Count ? buttons[downIdx] : btn;

            btn.FocusNeighborLeft = new NodePath("../" + left.Name);
            btn.FocusNeighborRight = new NodePath("../" + right.Name);
            btn.FocusNeighborTop = up == btn ? new NodePath(".") : new NodePath("../" + up.Name);
            btn.FocusNeighborBottom = down == btn ? new NodePath(".") : new NodePath("../" + down.Name);
        }
    }

    private void ActivateCard(PlayCallerCardItem item)
    {
        switch (item.ActionKind)
        {
            case PlayCardActionKind.OffensePlay when item.Play is not null:
                _catalog.RecordRecent(isOffense: true, item.Play.Id);
                OffensePlaySelected?.Invoke(item.Play.Id);
                break;
            case PlayCardActionKind.DefensePlay when item.Play is not null:
                _catalog.RecordRecent(isOffense: false, item.Play.Id);
                DefensePlaySelected?.Invoke(item.Play.Id);
                break;
            case PlayCardActionKind.SpecialTeamsKick when item.KickKind is { } kickKind:
                SpecialTeamsKickRequested?.Invoke(kickKind);
                break;
            case PlayCardActionKind.SpecialTeamsDefense when item.SpecialTeamsPlayId is { } specialTeamsPlayId:
                DefensePlaySelected?.Invoke(specialTeamsPlayId);
                break;
            case PlayCardActionKind.TryOption when item.TryOption is { } tryOption:
                TryOptionSelected?.Invoke(tryOption);
                break;
            case PlayCardActionKind.ReturnCall when item.ReturnCall is { } returnCall:
                ReturnPlaySelected?.Invoke(returnCall);
                break;
        }
    }

    private void UpdateInspector(PlayCallerCardItem? item)
    {
        _focusedCard = item;
        Color accent = _callingTeamDef is not null ? new Color(_callingTeamDef.PrimaryColorHex) : new Color("#4ebaff");

        if (item is null)
        {
            _inspectorDiagram.SetModel(null, accent, largeMode: true);
            _inspectorTitle.Text = "No Play Selected";
            _inspectorFormation.Text = string.Empty;
            _inspectorBadge.Text = "--";
            _inspectorCoachReason.Visible = false;
            _inspectorConditionLabel.Visible = false;
            _inspectorConditionLabel.Text = string.Empty;
            _inspectorSummary.Text = string.Empty;
            _inspectorUsageLabel.Visible = false;
            _inspectorUsageLabel.Text = string.Empty;
            _inspectorKeyPlayers = [];
            _inspectorFavoriteButton.Visible = false;
            RebuildInspectorFacts();
            return;
        }

        _inspectorDiagram.SetModel(BuildDiagramForCard(item), accent, largeMode: true);
        _inspectorTitle.Text = item.Title;
        _inspectorFormation.Text = item.FormationLabel;
        _inspectorBadge.Text = item.ConceptBadge;
        (Color bg, Color border) = BadgeColorsFor(item);
        _inspectorBadgeStyle.BgColor = bg;
        _inspectorBadgeStyle.BorderColor = border;

        _inspectorCoachReason.Visible = !string.IsNullOrWhiteSpace(item.CoachReason);
        _inspectorCoachReason.Text = item.CoachReason is { Length: > 0 } ? $"★ {item.CoachReason}" : string.Empty;
        UpdateInspectorCondition(item);
        UpdateInspectorUsage(item);
        _inspectorSummary.Text = item.DetailSummary;
        RebuildInspectorFacts();

        bool canFavorite = !_showingTryDefense && item.Play is not null;
        _inspectorFavoriteButton.Visible = canFavorite;
        if (canFavorite && item.Play is not null)
        {
            bool fav = _catalog.IsFavorite(_showingOffense, item.Play.Id);
            _inspectorFavoriteButton.Text = fav ? "★ Favorited (F / Y)" : "☆ Add Favorite (F / Y)";
        }
    }

    private static string PlaceKickDefenseSummary(PlayDefinition play, string unit) =>
        FormattableString.Invariant($"{unit} · {play.Assignments.Count(static a => a.Kind == AssignmentKind.Rush)} Rushers");

    private static PlayDiagramModel BuildDiagramForCard(PlayCallerCardItem item)
    {
        if (item.Play is not null)
        {
            return PlayDiagramModel.Build(item.Play, item.ActionKind == PlayCardActionKind.OffensePlay);
        }

        if (item.KickKind is { } kickKind)
        {
            return PlayDiagramModel.BuildSpecialTeams(kickKind);
        }

        if (item.TryOption is { } tryOption)
        {
            return PlayDiagramModel.BuildTryOption(tryOption);
        }

        return PlayDiagramModel.BuildTryOption(TryOption.TwoPoint) with { Strokes = [] };
    }

    private static (Color Bg, Color Border) BadgeColorsFor(PlayCallerCardItem item)
    {
        Color chip = BadgeChipColor(item);
        return (chip, chip);
    }

    /// <summary>Solid type-chip color: run, pass, clock, special teams and each coverage family read at a glance.</summary>
    private static Color BadgeChipColor(PlayCallerCardItem item)
    {
        if (item.ActionKind is PlayCardActionKind.SpecialTeamsKick or PlayCardActionKind.SpecialTeamsDefense or
            PlayCardActionKind.TryOption)
        {
            return new Color("#5ee08b");
        }

        if (item.Metadata is { } m)
        {
            if (m.IsOffense)
            {
                if (m.IsClockPlay)
                {
                    return new Color("#c3ccd8");
                }

                return m.ConceptGroup == "Run" ? new Color("#ff9f43") : new Color("#59a8ff");
            }

            if (m.IsPrevent)
            {
                return new Color("#7fb2ff");
            }

            if (m.IsBlitz)
            {
                return new Color("#ff5468");
            }

            if (m.IsMatchCoverage)
            {
                return new Color("#c79bff");
            }

            if (m.IsManCoverage)
            {
                return new Color("#ff7fc4");
            }

            return new Color("#26e0bd");
        }

        return new Color("#59a8ff");
    }

    private static (PlayDiagramControl Diagram, Label Label) AddMatchupSide(HBoxContainer row, string name)
    {
        var column = new VBoxContainer { Name = name };
        column.AddThemeConstantOverride("separation", 1);
        row.AddChild(column);
        var diagram = new PlayDiagramControl
        {
            Name = name + "Diagram",
            CustomMinimumSize = new Vector2(150, 44)
        };
        column.AddChild(diagram);
        var label = new Label
        {
            Name = name + "Label",
            Text = string.Empty,
            HorizontalAlignment = HorizontalAlignment.Center,
            CustomMinimumSize = new Vector2(150, 0),
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
        };
        UiTheme.Style(label, UiTheme.Label, 9, UiTheme.TextSecondary, uppercase: true);
        column.AddChild(label);
        return (diagram, label);
    }

    /// <summary>The floating previous-play card lives outside the caller sheet, so it follows the sheet's visibility.</summary>
    private void SyncMatchupVisibility()
    {
        bool show = _matchupWanted && CallerSheetShown;
        if (show)
        {
            UiPanelFade.Show(_matchupPanel);
        }
        else
        {
            UiPanelFade.Hide(_matchupPanel);
        }
    }

    private void ApplyMatchupAndOpponentInfo()
    {
        if (_showingKickoff || _showingTryDefense)
        {
            _opponentInfoLabel.Visible = false;
            _previousMatchup = null;
            _matchupWanted = false;
            SyncMatchupVisibility();
            return;
        }

        // The defense sees only public pre-call information; the projection carries no play identity.
        if (!_showingOffense && _snapshot is not null && _offenseBook is not null)
        {
            DefensiveCallPublicInfo info = PlayCallerPublicInfo.ForDefense(_snapshot, _offenseBook);
            _opponentInfoLabel.Text = PlayCallerInsights.FormatDefensivePublicInfo(info);
            _opponentInfoLabel.Visible = true;
        }
        else
        {
            _opponentInfoLabel.Text = string.Empty;
            _opponentInfoLabel.Visible = false;
        }

        _previousMatchup = null;
        if (_insightSource is not null && _homeTeam is not null && _awayTeam is not null &&
            _offenseBook is not null && _defenseBook is not null)
        {
            _previousMatchup = PlayCallerInsights.BuildPreviousMatchup(
                _insightSource.GetLastExecutedCall(), _offenseBook, _defenseBook, _homeTeam, _awayTeam);
        }

        if (_previousMatchup is not { } view)
        {
            _matchupWanted = false;
            SyncMatchupVisibility();
            _matchupOffenseDiagram.SetModel(null, new Color("#4ebaff"));
            _matchupDefenseDiagram.SetModel(null, new Color("#4ebaff"));
            return;
        }

        _matchupWanted = true;
        SyncMatchupVisibility();
        _matchupHeader.Text = view.Header;
        _matchupResult.Text = view.Result;
        _matchupOffenseDiagram.SetModel(view.Offense.Diagram, new Color("#58bfff"));
        _matchupDefenseDiagram.SetModel(view.Defense.Diagram, new Color("#ff6b81"));
        _matchupOffenseLabel.Text = view.Offense.Title;
        _matchupOffenseLabel.TooltipText = view.Offense.Detail;
        _matchupDefenseLabel.Text = view.Defense.Title;
        _matchupDefenseLabel.TooltipText = view.Defense.Detail;
    }

    private void UpdateInspectorUsage(PlayCallerCardItem item)
    {
        var lines = new List<string>(3);
        _inspectorKeyPlayers = [];
        if (item.Play is { } play && item.Metadata is { } meta && _insightSource is not null)
        {
            ImmutableArray<PlayCallUsage> usage = _insightSource.GetPlayCallUsage(_callingTeam, _showingOffense);
            PlayCallUsage? callUsage = usage.FirstOrDefault(u => string.Equals(u.PlayId, play.Id, StringComparison.Ordinal));
            lines.Add("Usage: " + PlayCallerInsights.FormatCallUsage(callUsage, _showingOffense));
            IReadOnlyDictionary<string, PlayDefinition>? book = _showingOffense ? _offenseBook : _defenseBook;
            if (book is not null)
            {
                FormationUsage? formation = PlayCallerInsights.SummarizeFormations(book, _showingOffense, usage)
                    .FirstOrDefault(f => string.Equals(f.FormationGroup, meta.FormationGroup, StringComparison.Ordinal));
                string formationLine = PlayCallerInsights.FormatFormationUsage(formation, _showingOffense);
                if (formationLine.Length > 0)
                {
                    lines.Add(formationLine);
                }
            }
        }

        if (item.Play is { } keyPlay && _lineupPreview?.Invoke(keyPlay) is { } resolved)
        {
            IReadOnlyList<KeyPlayerCondition> keyPlayers = PlayCallerPublicInfo.KeyPlayers(resolved, _teamCondition);
            _inspectorKeyPlayers = keyPlayers;
            string key = PlayCallerInsights.FormatKeyPlayers(keyPlayers);
            if (key.Length > 0)
            {
                lines.Add(key);
            }
        }

        _inspectorUsageLabel.Text = string.Join("\n", lines);
        _inspectorUsageLabel.Visible = lines.Count > 0;
    }

    private void ApplyCallerInfoStrip()
    {
        _statsSummaryLabel.Text = DriveChipText(_statsSummary);
        _conditionLabel.Visible = !_showingKickoff && !_showingTryDefense;
        _conditionChip.Visible = _conditionLabel.Visible;
        _statsSummaryLabel.Visible = _conditionLabel.Visible && _statsSummaryLabel.Text.Length > 0;
        _driveChip.Visible = _statsSummaryLabel.Visible;
        if (!_conditionLabel.Visible)
        {
            return;
        }

        if (_teamCondition is not { } cond)
        {
            _conditionLabel.Text = "UNIT COND: 100% AVG · ALL STARTERS ACTIVE";
            _conditionLabel.AddThemeColorOverride("font_color", new Color("#9be8a6"));
            return;
        }

        int avgPct = Math.Clamp((int)MathF.Round(cond.AverageStamina * 100f), 0, 100);
        int wearPct = Math.Clamp((int)MathF.Round(cond.HighestWear * 100f), 0, 100);
        string subPart = cond.ActiveSubstitutions.Length > 0
            ? string.Create(CultureInfo.InvariantCulture,
                $" · {cond.ActiveSubstitutions.Length} SUB ({FormatShortSub(cond.ActiveSubstitutions[0])})")
            : cond.FatiguedCount > 0
                ? string.Create(CultureInfo.InvariantCulture, $" · {cond.FatiguedCount} FATIGUED")
                : " · ALL STARTERS";
        string lowPart = cond.LowestStaminaPlayer is { } low
            ? string.Create(CultureInfo.InvariantCulture,
                $" · LOW #{low.JerseyNumber} {Math.Clamp((int)MathF.Round(cond.LowestStamina * 100f), 0, 100)}%")
            : string.Empty;
        _conditionLabel.Text = string.Create(CultureInfo.InvariantCulture,
            $"COND: {avgPct}% AVG{lowPart} · {wearPct}% WEAR{subPart}");
        Color color = cond.ActiveSubstitutions.Length > 0 || cond.LowestStamina <= 0.35f
            ? new Color("#ff8f8f")
            : cond.LowestStamina <= 0.65f || wearPct >= 8
                ? new Color("#ffd36e")
                : new Color("#9be8a6");
        _conditionLabel.AddThemeColorOverride("font_color", color);
        _conditionChipStyle.BgColor = new Color(color, 0.1f);
        _conditionChipStyle.BorderColor = new Color(color, 0.35f);
    }

    private void UpdateInspectorCondition(PlayCallerCardItem item)
    {
        if (item.Play is { } play && _lineupPreview?.Invoke(play) is { } resolved && _teamCondition is { } teamCond)
        {
            Dictionary<int, PlayerConditionSnapshot> byId = teamCond.RosterConditions
                .ToDictionary(static c => c.PlayerId.Value);
            float sum = 0f;
            float min = 1f;
            RosterPlayerDefinition? minPlayer = null;
            float maxWear = 0f;
            foreach (RosterPlayerDefinition p in resolved.Lineup)
            {
                PlayerConditionSnapshot c = byId.TryGetValue(p.PlayerId.Value, out PlayerConditionSnapshot found)
                    ? found
                    : new PlayerConditionSnapshot(p.PlayerId, 1f, 0f, 0f, 1f, false, null, PlayerConditionBand.Fresh);
                sum += c.Stamina;
                if (minPlayer is null || c.Stamina < min)
                {
                    min = c.Stamina;
                    minPlayer = p;
                }

                if (c.Wear > maxWear)
                {
                    maxWear = c.Wear;
                }
            }

            int avgPct = resolved.Lineup.Length > 0
                ? Math.Clamp((int)MathF.Round((sum / resolved.Lineup.Length) * 100f), 0, 100)
                : 100;
            int minPct = Math.Clamp((int)MathF.Round(min * 100f), 0, 100);
            int wearPct = Math.Clamp((int)MathF.Round(maxWear * 100f), 0, 100);
            string baseLine = minPlayer is not null
                ? string.Create(CultureInfo.InvariantCulture,
                    $"Lineup: {avgPct}% avg · Low #{minPlayer.JerseyNumber} {minPct}% · Wear {wearPct}%")
                : string.Create(CultureInfo.InvariantCulture, $"Lineup: {avgPct}% avg · Wear {wearPct}%");
            if (resolved.Substitutions.Length > 0)
            {
                DepthChartSubstitution primarySub = resolved.Substitutions[0];
                _inspectorConditionLabel.Text = string.Create(CultureInfo.InvariantCulture,
                    $"{baseLine}\nSub: {primarySub.Summary}");
                _inspectorConditionLabel.AddThemeColorOverride("font_color", new Color("#ffd36e"));
            }
            else
            {
                _inspectorConditionLabel.Text = baseLine;
                _inspectorConditionLabel.AddThemeColorOverride("font_color",
                    minPct <= 35 ? new Color("#ff8f8f") : minPct <= 65 ? new Color("#ffd36e") : new Color("#9be8a6"));
            }

            _inspectorConditionLabel.Visible = true;
            return;
        }

        if (_teamCondition is { } cond)
        {
            int avgPct = Math.Clamp((int)MathF.Round(cond.AverageStamina * 100f), 0, 100);
            int wearPct = Math.Clamp((int)MathF.Round(cond.HighestWear * 100f), 0, 100);
            _inspectorConditionLabel.Text = string.Create(CultureInfo.InvariantCulture,
                $"Unit Condition: {avgPct}% avg · Max wear {wearPct}%");
            _inspectorConditionLabel.AddThemeColorOverride("font_color", new Color("#9be8a6"));
            _inspectorConditionLabel.Visible = true;
            return;
        }

        _inspectorConditionLabel.Visible = false;
        _inspectorConditionLabel.Text = string.Empty;
    }

    private void UpdatePreSnapConditionLabel(TeamConditionSummary? condition)
    {
        if (condition is null)
        {
            _preSnapConditionLabel.Visible = false;
            _preSnapConditionLabel.Text = string.Empty;
            return;
        }

        if (condition.ActiveSubstitutions.Length > 0)
        {
            _preSnapConditionLabel.Text = "ROTATION: " + condition.ActiveSubstitutions[0].Summary;
            _preSnapConditionLabel.AddThemeColorOverride("font_color", new Color("#ffd36e"));
            _preSnapConditionLabel.Visible = true;
            return;
        }

        if (condition.LowestStamina <= 0.65f || condition.HighestWear >= 0.08f)
        {
            int avgPct = Math.Clamp((int)MathF.Round(condition.AverageStamina * 100f), 0, 100);
            int lowPct = Math.Clamp((int)MathF.Round(condition.LowestStamina * 100f), 0, 100);
            int wearPct = Math.Clamp((int)MathF.Round(condition.HighestWear * 100f), 0, 100);
            string who = condition.LowestStaminaPlayer is { } p
                ? string.Create(CultureInfo.InvariantCulture, $"#{p.JerseyNumber} {lowPct}%")
                : string.Create(CultureInfo.InvariantCulture, $"{lowPct}%");
            _preSnapConditionLabel.Text = string.Create(CultureInfo.InvariantCulture,
                $"CONDITION: {avgPct}% avg · Low {who} · {wearPct}% wear");
            _preSnapConditionLabel.AddThemeColorOverride("font_color",
                lowPct <= 35 ? new Color("#ff8f8f") : new Color("#ffd36e"));
            _preSnapConditionLabel.Visible = true;
            return;
        }

        _preSnapConditionLabel.Visible = false;
        _preSnapConditionLabel.Text = string.Empty;
    }

    private static string FormatShortSub(DepthChartSubstitution sub)
    {
        string reason = sub.Reason switch
        {
            DepthChartSubstitutionReason.InjuryUnavailable => "Injury",
            DepthChartSubstitutionReason.CumulativeWear => "Wear",
            DepthChartSubstitutionReason.FatigueRotation => "Fatigue",
            _ => "Depth"
        };
        return string.Create(CultureInfo.InvariantCulture,
            $"#{sub.ActivePlayer.JerseyNumber} for #{sub.Starter.JerseyNumber} · {reason}");
    }

    private void CaptureFocusBeforePause()
    {
        _savedFocusCardKey = null;
        _savedFocusControl = null;

        if (!IsInsideTree())
        {
            return;
        }

        Control? owner = GetViewport()?.GuiGetFocusOwner();
        if (owner is null)
        {
            return;
        }

        foreach (KeyValuePair<string, Button> pair in _cardButtonsByKey)
        {
            if (ReferenceEquals(pair.Value, owner))
            {
                _savedFocusCardKey = pair.Key;
                return;
            }
        }

        if (_callerPanel.IsAncestorOf(owner) || _preSnapPanel.IsAncestorOf(owner) || _returnPanel.IsAncestorOf(owner))
        {
            _savedFocusControl = owner;
        }
    }

    private void RestoreFocusAfterPause()
    {
        if (!IsInsideTree())
        {
            return;
        }

        if (CallerSheetShown)
        {
            if (!string.IsNullOrWhiteSpace(_savedFocusCardKey) &&
                _cardButtonsByKey.TryGetValue(_savedFocusCardKey, out Button? savedCard) &&
                IsInstanceValid(savedCard) && savedCard.IsVisibleInTree() && !savedCard.Disabled)
            {
                savedCard.GrabFocus();
            }
            else if (_savedFocusControl is not null && IsInstanceValid(_savedFocusControl) &&
                     _callerPanel.IsAncestorOf(_savedFocusControl) && _savedFocusControl.IsVisibleInTree())
            {
                _savedFocusControl.GrabFocus();
            }
            else if (_currentCards.Count > 0 &&
                     _cardButtonsByKey.TryGetValue(_currentCards[0].Key, out Button? firstBtn) &&
                     IsInstanceValid(firstBtn) && firstBtn.IsVisibleInTree() && !firstBtn.Disabled)
            {
                firstBtn.GrabFocus();
            }
        }
        else if (PreSnapShown)
        {
            if (_savedFocusControl is not null && IsInstanceValid(_savedFocusControl) &&
                _preSnapPanel.IsAncestorOf(_savedFocusControl) && _savedFocusControl.IsVisibleInTree())
            {
                _savedFocusControl.GrabFocus();
            }
        }
        else if (_returnPanel.Visible && !UiPanelFade.IsFadingOut(_returnPanel))
        {
            if (_savedFocusControl is not null && IsInstanceValid(_savedFocusControl) &&
                _returnPanel.IsAncestorOf(_savedFocusControl) && _savedFocusControl.IsVisibleInTree())
            {
                _savedFocusControl.GrabFocus();
            }
        }

        _savedFocusCardKey = null;
        _savedFocusControl = null;
    }

    private void ReleaseMenuFocus()
    {
        if (!IsInsideTree())
        {
            return;
        }

        Control? focused = GetViewport()?.GuiGetFocusOwner();
        if (focused is not null &&
            (_callerPanel.IsAncestorOf(focused) || _preSnapPanel.IsAncestorOf(focused) || _returnPanel.IsAncestorOf(focused)))
        {
            focused.ReleaseFocus();
        }
    }

    private void SetActiveCategory(PlayCallerCategory category)
    {
        if (_showingOffense)
        {
            _offenseCategory = category;
        }
        else
        {
            _defenseCategory = category;
        }
    }

    private string GetCurrentSubFilter() => (_showingOffense, ActiveCategory) switch
    {
        (true, PlayCallerCategory.Formation) => _offenseFormationFilter,
        (true, PlayCallerCategory.PlayType) => _offenseConceptFilter,
        (true, PlayCallerCategory.Package) => _offensePackageFilter,
        (false, PlayCallerCategory.Formation) => _defenseFormationFilter,
        (false, PlayCallerCategory.PlayType) => _defenseConceptFilter,
        (false, PlayCallerCategory.Package) => _defensePackageFilter,
        _ => PlayCallerCatalog.AllFilter
    };

    private void SetCurrentSubFilter(string filter)
    {
        switch ((_showingOffense, ActiveCategory))
        {
            case (true, PlayCallerCategory.Formation):
                _offenseFormationFilter = filter;
                break;
            case (true, PlayCallerCategory.PlayType):
                _offenseConceptFilter = filter;
                break;
            case (true, PlayCallerCategory.Package):
                _offensePackageFilter = filter;
                break;
            case (false, PlayCallerCategory.Formation):
                _defenseFormationFilter = filter;
                break;
            case (false, PlayCallerCategory.PlayType):
                _defenseConceptFilter = filter;
                break;
            case (false, PlayCallerCategory.Package):
                _defensePackageFilter = filter;
                break;
        }
    }

    internal static string FormatDefenseBadge(PlayDefinition play)
    {
        ArgumentNullException.ThrowIfNull(play);
        return PlayCallerCatalog.Classify(play, isOffense: false).ConceptBadge;
    }

    internal static int EstimateFieldGoalYards(DownDistanceState down) =>
        (int)MathF.Round((100f - down.LineOfScrimmageYardsFromOwnGoal) + 17f);

    internal static string FormatSituation(ExhibitionSnapshot snapshot)
    {
        DownDistanceState d = snapshot.DownDistance;
        if (d.IsKickoff)
        {
            return "KICKOFF";
        }

        if (d.IsTryAttempt)
        {
            return "POINT AFTER TOUCHDOWN";
        }

        string ordinal = d.Down switch
        {
            1 => "1ST",
            2 => "2ND",
            3 => "3RD",
            _ => "4TH"
        };
        string dist = d.IsGoalToGo ? "GOAL" : MathF.Max(1f, MathF.Round(d.YardsToGain)).ToString("0", CultureInfo.InvariantCulture);
        int los = (int)MathF.Round(d.LineOfScrimmageYardsFromOwnGoal);
        string spot = los == 50 ? "50"
            : los < 50 ? string.Create(CultureInfo.InvariantCulture, $"OWN {los}")
            : string.Create(CultureInfo.InvariantCulture, $"OPP {100 - los}");
        return $"{ordinal} & {dist} · {spot}";
    }

    private static string FormatPlayLabel(string? playId)
    {
        if (string.IsNullOrWhiteSpace(playId))
        {
            return "Selected Play";
        }

        string[] parts = playId.Split('-', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            parts[i] = part.Equals("qb", StringComparison.OrdinalIgnoreCase)
                ? "QB"
                : char.ToUpperInvariant(part[0]) + part[1..];
        }

        return string.Join(' ', parts);
    }

    private static string ShortPlayName(string playId) => playId switch
    {
        "shotgun-slants" => "Slants",
        "shotgun-inside-zone" => "Inside Zone",
        "shotgun-outside-zone" => "Outside Zone",
        "shotgun-verticals" => "Verticals",
        "qb-spike" => "QB Spike",
        _ => FormatPlayLabel(playId)
    };

    internal static string ReturnCallLabel(ReturnVariant variant) => variant switch
    {
        ReturnVariant.FairCatch => "FAIR CATCH",
        _ => variant.ToString().ToUpperInvariant()
    };

    /// <summary>Sets the footer's controls: the plain text stays for checks, the legend draws key glyphs.</summary>
    private void SetHint(string hint)
    {
        _hintLabel.Text = hint;
        ClearChildren(_legendRow);
        foreach (string part in hint.Split("  |  ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = part.IndexOf(": ", StringComparison.Ordinal);
            var pair = new HBoxContainer();
            pair.AddThemeConstantOverride("separation", 6);
            if (colon > 0)
            {
                pair.AddChild(CreateKeyGlyph(part[..colon]));
                pair.AddChild(UiTheme.Text(part[(colon + 2)..], UiTheme.Label, 10, UiTheme.TextSecondary, uppercase: true));
            }
            else
            {
                pair.AddChild(UiTheme.Text(part, UiTheme.Label, 10, UiTheme.TextSecondary, uppercase: true));
            }

            _legendRow.AddChild(pair);
        }
    }

    /// <summary>"DRIVE #3 (CAS): 4 plays, 27 yds, 2:05  |  QB ..." becomes "DRIVE 3 · 4 PLAYS · 27 YDS · 2:05".</summary>
    private static string DriveChipText(string summary)
    {
        if (string.IsNullOrWhiteSpace(summary))
        {
            return string.Empty;
        }

        string drive = summary.Split("  |  ", 2)[0].Trim();
        if (drive.StartsWith("KICKOFF", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        int colon = drive.IndexOf(": ", StringComparison.Ordinal);
        if (colon < 0)
        {
            return drive;
        }

        string head = drive[..colon];
        string body = drive[(colon + 2)..];
        if (body.StartsWith("0 plays", StringComparison.Ordinal))
        {
            return "NEW DRIVE";
        }

        int paren = head.IndexOf(" (", StringComparison.Ordinal);
        string name = (paren > 0 ? head[..paren] : head).Replace("#", string.Empty, StringComparison.Ordinal);
        return $"{name} · {body.Replace(", ", " · ", StringComparison.Ordinal)}";
    }

    /// <summary>Redraws the inspector's detail block from the focused play's text and key-player conditions.</summary>
    private void RebuildInspectorFacts()
    {
        ClearChildren(_inspectorFacts);
        string summary = _inspectorSummary.Text;
        const string routesPrefix = "Routes: ";
        if (summary.StartsWith(routesPrefix, StringComparison.Ordinal))
        {
            var chips = new HFlowContainer();
            chips.AddThemeConstantOverride("h_separation", 4);
            chips.AddThemeConstantOverride("v_separation", 4);
            foreach (string part in summary[routesPrefix.Length..].Split(" · ", StringSplitOptions.TrimEntries))
            {
                chips.AddChild(part.EndsWith(" in pro", StringComparison.Ordinal)
                    ? FactChip(part.Replace(" in pro", " IN PROTECTION", StringComparison.Ordinal), quiet: true)
                    : FactChip(part, quiet: false));
            }

            _inspectorFacts.AddChild(chips);
        }
        else if (summary.Length > 0)
        {
            Label line = UiTheme.Text(summary, UiTheme.Body, 12, UiTheme.TextSecondary);
            line.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            _inspectorFacts.AddChild(line);
        }

        if (_inspectorKeyPlayers.Count > 0)
        {
            var players = new HBoxContainer();
            players.AddThemeConstantOverride("separation", 4);
            foreach (KeyPlayerCondition player in _inspectorKeyPlayers.Take(4))
            {
                players.AddChild(KeyPlayerChip(player));
            }

            _inspectorFacts.AddChild(players);
        }

        Color conditionColor = _inspectorConditionLabel.GetThemeColor("font_color");
        IEnumerable<string> lines = _inspectorConditionLabel.Text.Split('\n')
            .Concat(_inspectorUsageLabel.Text.Split('\n'));
        foreach (string raw in lines)
        {
            if (raw.Length == 0 || raw.StartsWith("Key: ", StringComparison.Ordinal))
            {
                continue;
            }

            int colon = raw.IndexOf(": ", StringComparison.Ordinal);
            string key = colon > 0 ? raw[..colon] : string.Empty;
            string value = (colon > 0 ? raw[(colon + 2)..] : raw)
                .Replace(" plays in book", " in book", StringComparison.Ordinal)
                .Replace(" play in book", " in book", StringComparison.Ordinal);
            Color color = key switch
            {
                "Lineup" or "Unit Condition" => conditionColor,
                "Sub" => UiTheme.Warning,
                _ => UiTheme.TextSecondary
            };
            _inspectorFacts.AddChild(FactRow(key == "Unit Condition" ? "Unit" : key, value, color));
        }
    }

    private static HBoxContainer FactRow(string key, string value, Color color)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        Label head = UiTheme.Text(key, UiTheme.Label, 9, UiTheme.TextMuted, uppercase: true);
        head.CustomMinimumSize = new Vector2(62, 0);
        row.AddChild(head);
        Label body = UiTheme.Text(value, UiTheme.Body, 11, color);
        body.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        body.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        row.AddChild(body);
        return row;
    }

    private static PanelContainer FactChip(string text, bool quiet)
    {
        var chip = new PanelContainer { MouseFilter = Control.MouseFilterEnum.Ignore };
        StyleBoxFlat style = UiTheme.Fill(quiet ? new Color(0, 0, 0, 0) : new Color(1f, 1f, 1f, 0.07f), radius: 5);
        style.BorderColor = new Color(1f, 1f, 1f, quiet ? 0.1f : 0.06f);
        style.SetBorderWidthAll(1);
        style.ContentMarginLeft = 7;
        style.ContentMarginRight = 7;
        style.ContentMarginTop = 1;
        style.ContentMarginBottom = 1;
        chip.AddThemeStyleboxOverride("panel", style);
        chip.AddChild(UiTheme.Text(text, UiTheme.Label, 9, quiet ? UiTheme.TextMuted : UiTheme.TextPrimary, uppercase: true));
        return chip;
    }

    /// <summary>"#7 QB" over a thin stamina bar in green, amber or red; an unavailable player reads OUT.</summary>
    private static PanelContainer KeyPlayerChip(KeyPlayerCondition player)
    {
        float stamina = Math.Clamp(player.Stamina, 0f, 1f);
        Color band = player.Unavailable || stamina <= 0.35f ? UiTheme.Danger
            : stamina <= 0.65f ? UiTheme.Warning
            : UiTheme.Positive;
        var chip = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, MouseFilter = Control.MouseFilterEnum.Ignore };
        StyleBoxFlat style = UiTheme.Fill(new Color(1f, 1f, 1f, 0.05f), radius: 6);
        style.ContentMarginLeft = 7;
        style.ContentMarginRight = 7;
        style.ContentMarginTop = 3;
        style.ContentMarginBottom = 5;
        chip.AddThemeStyleboxOverride("panel", style);
        var stack = new VBoxContainer();
        stack.AddThemeConstantOverride("separation", 3);
        chip.AddChild(stack);
        var top = new HBoxContainer();
        top.AddThemeConstantOverride("separation", 4);
        top.AddChild(UiTheme.Text(string.Create(CultureInfo.InvariantCulture, $"#{player.Player.JerseyNumber}"),
            UiTheme.Heading, 13, UiTheme.TextPrimary));
        Label role = UiTheme.Text(player.Unavailable ? "OUT" : PlayCallerInsights.RoleAbbreviation(player.Role),
            UiTheme.Label, 9, player.Unavailable ? UiTheme.Danger : UiTheme.TextMuted, uppercase: true);
        role.VerticalAlignment = VerticalAlignment.Center;
        top.AddChild(role);
        stack.AddChild(top);
        var bar = new HBoxContainer { CustomMinimumSize = new Vector2(0, 3) };
        bar.AddThemeConstantOverride("separation", 0);
        bar.AddChild(new ColorRect
        {
            Color = band,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = MathF.Max(0.001f, stamina),
            CustomMinimumSize = new Vector2(0, 3)
        });
        bar.AddChild(new ColorRect
        {
            Color = new Color(1f, 1f, 1f, 0.1f),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = MathF.Max(0.001f, 1f - stamina),
            CustomMinimumSize = new Vector2(0, 3)
        });
        stack.AddChild(bar);
        chip.TooltipText = string.Create(CultureInfo.InvariantCulture, $"{player.Player.Name} · {stamina * 100f:0}%");
        return chip;
    }

    private static StyleBoxFlat CreateCardStyle(Color bg, Color border, int borderWidth) =>
        UiTheme.Tile(bg, border, borderWidth, margin: 0);

    private static StyleBoxFlat CreatePillStyle(Color bg, Color border)
    {
        StyleBoxFlat chip = UiTheme.Chip(bg);
        chip.BorderColor = border;
        return chip;
    }

    /// <summary>
    /// Underline tab: every tab sits on one hairline baseline and the active category lifts out of it with an accent
    /// rule and a faint wash, instead of a solid block.
    /// </summary>
    private static Button CreateTabButton(string label, bool active)
    {
        var tab = new Button
        {
            Text = label,
            CustomMinimumSize = new Vector2(0, 30),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        tab.AddThemeFontOverride("font", UiTheme.Heading);
        tab.AddThemeFontSizeOverride("font_size", 13);
        tab.AddThemeStyleboxOverride("normal", TabStyle(active ? new Color(UiTheme.Accent, 0.08f) : new Color(0, 0, 0, 0), active));
        tab.AddThemeStyleboxOverride("hover", TabStyle(active ? new Color(UiTheme.Accent, 0.12f) : new Color(1f, 1f, 1f, 0.05f), active));
        tab.AddThemeStyleboxOverride("pressed", TabStyle(new Color(UiTheme.Accent, 0.14f), true));
        tab.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        Color text = active ? UiTheme.TextPrimary : UiTheme.TextMuted;
        tab.AddThemeColorOverride("font_color", text);
        tab.AddThemeColorOverride("font_hover_color", UiTheme.TextPrimary);
        tab.AddThemeColorOverride("font_pressed_color", UiTheme.TextPrimary);
        return tab;
    }

    private static StyleBoxFlat TabStyle(Color fill, bool active) => new()
    {
        BgColor = fill,
        BorderColor = active ? UiTheme.Accent : UiTheme.Hairline,
        BorderWidthBottom = active ? 3 : 1,
        CornerRadiusTopLeft = 6,
        CornerRadiusTopRight = 6,
        ContentMarginLeft = 8,
        ContentMarginRight = 8,
        ContentMarginTop = 4,
        ContentMarginBottom = active ? 3 : 5
    };

    private static StyleBoxFlat InfoChipStyle(Color fill)
    {
        StyleBoxFlat style = UiTheme.Fill(fill, radius: 10);
        style.BorderColor = new Color(1f, 1f, 1f, 0.08f);
        style.SetBorderWidthAll(1);
        style.ContentMarginLeft = 10;
        style.ContentMarginRight = 10;
        style.ContentMarginTop = 2;
        style.ContentMarginBottom = 2;
        return style;
    }

    /// <summary>Secondary filter chip under the tabs.</summary>
    private static Button CreateFilterChip(string label, bool selected)
    {
        var chip = new Button { Text = label, CustomMinimumSize = new Vector2(0, 22) };
        chip.AddThemeFontOverride("font", UiTheme.Label);
        chip.AddThemeFontSizeOverride("font_size", 10);
        // Rounded pills: the selected filter is an accent-tinted capsule, the rest are quiet glass.
        StyleBoxFlat normal = UiTheme.Fill(selected ? new Color(UiTheme.Accent, 0.16f) : new Color(1f, 1f, 1f, 0.04f), radius: 11);
        normal.ContentMarginTop = 3;
        normal.ContentMarginBottom = 3;
        normal.ContentMarginLeft = 11;
        normal.ContentMarginRight = 11;
        normal.BorderColor = selected ? new Color(UiTheme.Accent, 0.8f) : new Color(1f, 1f, 1f, 0.08f);
        normal.SetBorderWidthAll(1);

        StyleBoxFlat hover = (StyleBoxFlat)normal.Duplicate();
        hover.BgColor = selected ? new Color(UiTheme.Accent, 0.22f) : new Color(1f, 1f, 1f, 0.09f);
        chip.AddThemeStyleboxOverride("focus", new StyleBoxEmpty());
        chip.AddThemeStyleboxOverride("normal", normal);
        chip.AddThemeStyleboxOverride("hover", hover);
        chip.AddThemeColorOverride("font_color", selected ? UiTheme.TextPrimary : UiTheme.TextSecondary);
        return chip;
    }

    /// <summary>Controller/key glyph chip (e.g. "Q/LB") used beside tab rows and in legends.</summary>
    internal static Control CreateKeyGlyph(string keys)
    {
        var glyph = new PanelContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        StyleBoxFlat style = UiTheme.Tile(new Color("#00000000"), UiTheme.HairlineStrong, borderWidth: 1, margin: 0);
        style.ContentMarginLeft = 5;
        style.ContentMarginRight = 5;
        style.ContentMarginTop = 1;
        style.ContentMarginBottom = 1;
        style.CornerRadiusTopLeft = 3;
        style.CornerRadiusTopRight = 3;
        style.CornerRadiusBottomLeft = 3;
        style.CornerRadiusBottomRight = 3;
        glyph.AddThemeStyleboxOverride("panel", style);
        glyph.AddChild(UiTheme.Text(keys, UiTheme.Label, 9, UiTheme.TextSecondary));
        return glyph;
    }

    private static void ClearChildren(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }
}

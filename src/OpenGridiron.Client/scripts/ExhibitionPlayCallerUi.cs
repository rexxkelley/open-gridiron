// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Offense and Defense play-calling panel grouped by concept (Pass / Run / Clock / Special Teams / Try),
/// plus a compact pre-snap Audible, Timeout, and Snap bar. Fully navigable with keyboard and gamepad.
/// </summary>
public sealed partial class ExhibitionPlayCallerUi : CanvasLayer
{
    private enum OffenseTab
    {
        All,
        Pass,
        Run,
        Clock,
        SpecialTeams
    }

    private readonly PanelContainer _callerPanel;
    private readonly StyleBoxFlat _callerStyle;
    private readonly Label _callerHeader;
    private readonly Label _situationLabel;
    private readonly HBoxContainer _tabsRow;
    private readonly GridContainer _playGrid;
    private readonly HBoxContainer _footerRow;
    private readonly Button _timeoutButton;

    private readonly PanelContainer _preSnapPanel;
    private readonly StyleBoxFlat _preSnapStyle;
    private readonly Label _preSnapTitle;
    private readonly HBoxContainer _audibleRow;
    private readonly Button _preSnapTimeoutButton;
    private readonly Button _preSnapSnapButton;

    private OffenseTab _activeTab = OffenseTab.All;
    private bool _showingOffense;
    private bool _showingTryChoice;
    private bool _showingKickoff;
    private bool _canOnside;
    private ExhibitionSnapshot? _snapshot;
    private IReadOnlyDictionary<string, PlayDefinition>? _offenseBook;
    private IReadOnlyDictionary<string, PlayDefinition>? _defenseBook;
    private TeamSide _callingTeam;
    private TeamDefinition? _callingTeamDef;

    public ExhibitionPlayCallerUi()
    {
        Name = "ExhibitionPlayCallerUi";
        Layer = 18;

        // Play Selection overlay panel (bottom-center so field stays visible above).
        _callerStyle = ExhibitionMenuUi.CreatePanelStyle(new Color("#4ebaff"));
        _callerStyle.ContentMarginLeft = 18;
        _callerStyle.ContentMarginRight = 18;
        _callerStyle.ContentMarginTop = 14;
        _callerStyle.ContentMarginBottom = 14;

        _callerPanel = new PanelContainer
        {
            Name = "PlayCallerPanel",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            AnchorTop = 1f,
            AnchorBottom = 1f,
            OffsetLeft = -420,
            OffsetRight = 420,
            OffsetTop = -310,
            OffsetBottom = -18,
            Visible = false
        };
        _callerPanel.AddThemeStyleboxOverride("panel", _callerStyle);
        AddChild(_callerPanel);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 8);
        _callerPanel.AddChild(vbox);

        var topRow = new HBoxContainer();
        vbox.AddChild(topRow);

        _callerHeader = new Label
        {
            Text = "OFFENSE PLAY CALLER",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        _callerHeader.AddThemeFontSizeOverride("font_size", 18);
        _callerHeader.AddThemeColorOverride("font_color", new Color("#f3f8fc"));
        topRow.AddChild(_callerHeader);

        _situationLabel = new Label
        {
            Text = "1ST & 10 · OWN 25",
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _situationLabel.AddThemeFontSizeOverride("font_size", 14);
        _situationLabel.AddThemeColorOverride("font_color", new Color("#ffd36e"));
        topRow.AddChild(_situationLabel);

        _tabsRow = new HBoxContainer();
        _tabsRow.AddThemeConstantOverride("separation", 6);
        vbox.AddChild(_tabsRow);

        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(0, 148)
        };
        vbox.AddChild(scroll);

        _playGrid = new GridContainer
        {
            Columns = 3,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        _playGrid.AddThemeConstantOverride("h_separation", 8);
        _playGrid.AddThemeConstantOverride("v_separation", 8);
        scroll.AddChild(_playGrid);

        _footerRow = new HBoxContainer();
        _footerRow.AddThemeConstantOverride("separation", 10);
        vbox.AddChild(_footerRow);

        var hintLabel = new Label
        {
            Text = "Arrows / D-Pad: Browse   |   Enter / A: Call Play   |   Q/E or LB/RB: Category",
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        hintLabel.AddThemeFontSizeOverride("font_size", 12);
        hintLabel.AddThemeColorOverride("font_color", new Color("#9bb6c9"));
        _footerRow.AddChild(hintLabel);

        _timeoutButton = ExhibitionMenuUi.CreateMenuButton("Timeout (T)");
        _timeoutButton.CustomMinimumSize = new Vector2(140, 34);
        _timeoutButton.Pressed += () => TimeoutRequested?.Invoke();
        _footerRow.AddChild(_timeoutButton);

        // Compact Pre-Snap Audible & Action bar (bottom-center, thin strip).
        _preSnapStyle = ExhibitionMenuUi.CreatePanelStyle(new Color("#4ebaff"));
        _preSnapStyle.ContentMarginLeft = 14;
        _preSnapStyle.ContentMarginRight = 14;
        _preSnapStyle.ContentMarginTop = 8;
        _preSnapStyle.ContentMarginBottom = 8;

        _preSnapPanel = new PanelContainer
        {
            Name = "PreSnapBar",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            AnchorTop = 1f,
            AnchorBottom = 1f,
            OffsetLeft = -410,
            OffsetRight = 410,
            OffsetTop = -84,
            OffsetBottom = -14,
            Visible = false
        };
        _preSnapPanel.AddThemeStyleboxOverride("panel", _preSnapStyle);
        AddChild(_preSnapPanel);

        var preVbox = new VBoxContainer();
        preVbox.AddThemeConstantOverride("separation", 6);
        _preSnapPanel.AddChild(preVbox);

        _preSnapTitle = new Label
        {
            Text = "PRE-SNAP · AUDIBLES & SNAP",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        _preSnapTitle.AddThemeFontSizeOverride("font_size", 12);
        _preSnapTitle.AddThemeColorOverride("font_color", new Color("#a8c2d4"));
        preVbox.AddChild(_preSnapTitle);

        var preRow = new HBoxContainer();
        preRow.AddThemeConstantOverride("separation", 8);
        preVbox.AddChild(preRow);

        _audibleRow = new HBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        _audibleRow.AddThemeConstantOverride("separation", 6);
        preRow.AddChild(_audibleRow);

        _preSnapTimeoutButton = ExhibitionMenuUi.CreateMenuButton("TO (T)");
        _preSnapTimeoutButton.CustomMinimumSize = new Vector2(82, 32);
        _preSnapTimeoutButton.Pressed += () => TimeoutRequested?.Invoke();
        preRow.AddChild(_preSnapTimeoutButton);

        _preSnapSnapButton = ExhibitionMenuUi.CreateMenuButton("SNAP (Enter/A)", primary: true);
        _preSnapSnapButton.CustomMinimumSize = new Vector2(150, 32);
        _preSnapSnapButton.Pressed += () => SnapRequested?.Invoke();
        preRow.AddChild(_preSnapSnapButton);
    }

    public event Action<string>? OffensePlaySelected;
    public event Action<string>? DefensePlaySelected;
    public event Action<string>? AudibleRequested;
    public event Action<KickKind>? SpecialTeamsKickRequested;
    public event Action<TryOption>? TryOptionSelected;
    public event Action? TimeoutRequested;
    public event Action? SnapRequested;

    public bool IsPlayCallerVisible => _callerPanel.Visible;
    public bool IsPreSnapBarVisible => _preSnapPanel.Visible;

    public void ShowPlaySelection(
        ExhibitionSnapshot snapshot,
        TeamSide callingTeam,
        bool isOffense,
        TeamDefinition team,
        IReadOnlyDictionary<string, PlayDefinition> offenseBook,
        IReadOnlyDictionary<string, PlayDefinition> defenseBook,
        bool showTryChoice)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(team);
        ArgumentNullException.ThrowIfNull(offenseBook);
        ArgumentNullException.ThrowIfNull(defenseBook);

        _snapshot = snapshot;
        _callingTeam = callingTeam;
        _callingTeamDef = team;
        _showingOffense = isOffense;
        _showingTryChoice = showTryChoice;
        _showingKickoff = false;
        _offenseBook = offenseBook;
        _defenseBook = defenseBook;

        _preSnapPanel.Visible = false;
        _callerPanel.Visible = true;
        _callerStyle.BorderColor = new Color(team.PrimaryColorHex);
        _callerHeader.Text = showTryChoice
            ? $"{team.Abbreviation} · PAT / 2-POINT CONVERSION"
            : $"{team.Abbreviation} · {(isOffense ? "OFFENSE PLAY CALLER" : "DEFENSE PLAY CALLER")}";
        _situationLabel.Text = FormatSituation(snapshot);

        int timeouts = callingTeam == TeamSide.Home ? snapshot.Score.HomeTimeouts : snapshot.Score.AwayTimeouts;
        _timeoutButton.Visible = !snapshot.DownDistance.IsKickoff && !snapshot.DownDistance.IsTryAttempt && timeouts > 0;
        _timeoutButton.Text = string.Create(CultureInfo.InvariantCulture, $"Timeout ({timeouts})");

        RebuildTabsAndGrid();
    }

    public void ShowKickoffSelection(ExhibitionSnapshot snapshot, TeamSide kickingTeam, TeamDefinition team, bool canOnside)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(team);

        _snapshot = snapshot;
        _callingTeam = kickingTeam;
        _callingTeamDef = team;
        _showingOffense = true;
        _showingTryChoice = false;
        _showingKickoff = true;
        _canOnside = canOnside;

        _preSnapPanel.Visible = false;
        _callerPanel.Visible = true;
        _callerStyle.BorderColor = new Color(team.PrimaryColorHex);
        _callerHeader.Text = $"{team.Abbreviation} · KICKOFF CALL";
        _situationLabel.Text = FormatSituation(snapshot);
        _timeoutButton.Visible = false;

        RebuildTabsAndGrid();
    }

    public void ShowPreSnapBar(ExhibitionSnapshot snapshot, bool humanOffense, TeamDefinition callingTeam,
        IReadOnlyDictionary<string, PlayDefinition> offenseBook)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(callingTeam);
        ArgumentNullException.ThrowIfNull(offenseBook);

        _snapshot = snapshot;
        _callerPanel.Visible = false;
        _preSnapPanel.Visible = true;
        ReleaseMenuFocus();
        _preSnapStyle.BorderColor = new Color(callingTeam.PrimaryColorHex);

        ClearChildren(_audibleRow);
        if (humanOffense && !snapshot.DownDistance.IsKickoff)
        {
            _preSnapTitle.Text = $"{callingTeam.Abbreviation} PRE-SNAP · {FormatPlayLabel(snapshot.SelectedOffensePlayId)} · Hold Z / LT: Play Art";
            string[] quickAudibles = ["shotgun-slants", "shotgun-inside-zone", "shotgun-verticals", "qb-spike"];
            foreach (string playId in quickAudibles)
            {
                if (!offenseBook.ContainsKey(playId) ||
                    string.Equals(playId, snapshot.SelectedOffensePlayId, StringComparison.Ordinal))
                {
                    continue;
                }

                string captured = playId;
                Button btn = ExhibitionMenuUi.CreateMenuButton("Audible: " + ShortPlayName(playId));
                btn.CustomMinimumSize = new Vector2(0, 32);
                btn.AddThemeFontSizeOverride("font_size", 12);
                btn.Pressed += () => AudibleRequested?.Invoke(captured);
                _audibleRow.AddChild(btn);
            }

            if (!snapshot.DownDistance.IsTryAttempt)
            {
                int fgYards = EstimateFieldGoalYards(snapshot.DownDistance);
                if (fgYards <= 64)
                {
                    Button fgBtn = ExhibitionMenuUi.CreateMenuButton(
                        string.Create(CultureInfo.InvariantCulture, $"FG ({fgYards}yd)"));
                    fgBtn.CustomMinimumSize = new Vector2(0, 32);
                    fgBtn.AddThemeFontSizeOverride("font_size", 12);
                    fgBtn.Pressed += () => SpecialTeamsKickRequested?.Invoke(KickKind.FieldGoal);
                    _audibleRow.AddChild(fgBtn);
                }

                Button puntBtn = ExhibitionMenuUi.CreateMenuButton("Punt");
                puntBtn.CustomMinimumSize = new Vector2(0, 32);
                puntBtn.AddThemeFontSizeOverride("font_size", 12);
                puntBtn.Pressed += () => SpecialTeamsKickRequested?.Invoke(KickKind.Punt);
                _audibleRow.AddChild(puntBtn);
            }
        }
        else
        {
            _preSnapTitle.Text = $"{callingTeam.Abbreviation} DEFENSE READY · WAIT FOR SNAP · Hold Z / LT: Play Art";
        }

        int timeouts = _callingTeam == TeamSide.Home ? snapshot.Score.HomeTimeouts : snapshot.Score.AwayTimeouts;
        _preSnapTimeoutButton.Visible = !snapshot.DownDistance.IsKickoff && !snapshot.DownDistance.IsTryAttempt && timeouts > 0;
        _preSnapSnapButton.Visible = humanOffense;
    }

    public void HideAll()
    {
        _callerPanel.Visible = false;
        _preSnapPanel.Visible = false;
        ReleaseMenuFocus();
    }

    private void ReleaseMenuFocus()
    {
        if (!IsInsideTree())
        {
            return;
        }

        Control? focused = GetViewport()?.GuiGetFocusOwner();
        if (focused is not null && (_callerPanel.IsAncestorOf(focused) || _preSnapPanel.IsAncestorOf(focused)))
        {
            focused.ReleaseFocus();
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!@event.IsPressed() || @event.IsEcho())
        {
            return;
        }

        if (_callerPanel.Visible && _showingOffense && !_showingTryChoice && !_showingKickoff)
        {
            bool prevTab = @event is InputEventKey { PhysicalKeycode: Key.Q } ||
                @event is InputEventJoypadButton { ButtonIndex: JoyButton.LeftShoulder };
            bool nextTab = @event is InputEventKey { PhysicalKeycode: Key.E } ||
                @event is InputEventJoypadButton { ButtonIndex: JoyButton.RightShoulder };
            if (prevTab || nextTab)
            {
                int count = Enum.GetValues<OffenseTab>().Length;
                _activeTab = (OffenseTab)(((int)_activeTab + (nextTab ? 1 : -1) + count) % count);
                RebuildTabsAndGrid();
                GetViewport().SetInputAsHandled();
                return;
            }
        }

        if ((_callerPanel.Visible || _preSnapPanel.Visible) &&
            @event is InputEventKey { PhysicalKeycode: Key.T } &&
            (_timeoutButton.Visible || _preSnapTimeoutButton.Visible))
        {
            TimeoutRequested?.Invoke();
            GetViewport().SetInputAsHandled();
        }
    }

    private void RebuildTabsAndGrid()
    {
        ClearChildren(_tabsRow);
        ClearChildren(_playGrid);

        Button? firstFocus = null;

        if (_showingKickoff)
        {
            _tabsRow.Visible = false;
            _playGrid.Columns = 2;
            Button standardBtn = ExhibitionMenuUi.CreateMenuButton("Standard Kickoff\nDeep boot to landing zone", primary: true);
            standardBtn.CustomMinimumSize = new Vector2(0, 66);
            standardBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            standardBtn.Pressed += () => SpecialTeamsKickRequested?.Invoke(KickKind.Kickoff);
            _playGrid.AddChild(standardBtn);
            firstFocus = standardBtn;

            Button onsideBtn = ExhibitionMenuUi.CreateMenuButton(_canOnside
                ? "Onside Kick\nAttempt short recovery (Trailing)"
                : "Onside Kick (Unavailable - Must Trail)");
            onsideBtn.CustomMinimumSize = new Vector2(0, 66);
            onsideBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            onsideBtn.Disabled = !_canOnside;
            onsideBtn.Pressed += () => SpecialTeamsKickRequested?.Invoke(KickKind.OnsideKick);
            _playGrid.AddChild(onsideBtn);
        }
        else if (_showingTryChoice)
        {
            _tabsRow.Visible = false;
            _playGrid.Columns = 2;
            Button patBtn = ExhibitionMenuUi.CreateMenuButton("Extra Point (1 PT)\nKick from 15-yd line", primary: true);
            patBtn.CustomMinimumSize = new Vector2(0, 72);
            patBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            patBtn.Pressed += () => TryOptionSelected?.Invoke(TryOption.ExtraPoint);
            _playGrid.AddChild(patBtn);
            firstFocus = patBtn;

            Button twoPtBtn = ExhibitionMenuUi.CreateMenuButton("2-Point Conversion (2 PTS)\nScrimmage play from 2-yd line");
            twoPtBtn.CustomMinimumSize = new Vector2(0, 72);
            twoPtBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            twoPtBtn.Pressed += () => TryOptionSelected?.Invoke(TryOption.TwoPoint);
            _playGrid.AddChild(twoPtBtn);
        }
        else if (_showingOffense && _offenseBook is not null)
        {
            _tabsRow.Visible = true;
            _playGrid.Columns = 3;
            foreach (OffenseTab tab in Enum.GetValues<OffenseTab>())
            {
                OffenseTab captured = tab;
                string label = tab switch
                {
                    OffenseTab.SpecialTeams => "Special Teams",
                    _ => tab.ToString()
                };
                Button tabBtn = ExhibitionMenuUi.CreateMenuButton(label, primary: tab == _activeTab);
                tabBtn.CustomMinimumSize = new Vector2(0, 30);
                tabBtn.AddThemeFontSizeOverride("font_size", 13);
                tabBtn.Pressed += () =>
                {
                    _activeTab = captured;
                    RebuildTabsAndGrid();
                };
                _tabsRow.AddChild(tabBtn);
            }

            if (_activeTab is OffenseTab.All or OffenseTab.Pass or OffenseTab.Run or OffenseTab.Clock)
            {
                foreach (PlayDefinition play in _offenseBook.Values)
                {
                    if (!MatchesOffenseTab(play, _activeTab))
                    {
                        continue;
                    }

                    string playId = play.Id;
                    string tag = IsClockPlay(playId) ? "CLOCK" : play.Kind == PlayKind.Pass ? "PASS" : "RUN";
                    Button btn = ExhibitionMenuUi.CreateMenuButton($"{FormatPlayLabel(playId)}\n[{tag}]");
                    btn.CustomMinimumSize = new Vector2(0, 56);
                    btn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                    btn.AddThemeFontSizeOverride("font_size", 13);
                    btn.Pressed += () => OffensePlaySelected?.Invoke(playId);
                    _playGrid.AddChild(btn);
                    firstFocus ??= btn;
                }
            }

            if (_activeTab is OffenseTab.All or OffenseTab.SpecialTeams &&
                _snapshot is { DownDistance.IsTryAttempt: false })
            {
                int fgYards = EstimateFieldGoalYards(_snapshot.DownDistance);
                Button fgBtn = ExhibitionMenuUi.CreateMenuButton(
                    string.Create(CultureInfo.InvariantCulture, $"Field Goal ({fgYards} YD)\n[SPECIAL TEAMS]"));
                fgBtn.CustomMinimumSize = new Vector2(0, 56);
                fgBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                fgBtn.AddThemeFontSizeOverride("font_size", 13);
                fgBtn.Pressed += () => SpecialTeamsKickRequested?.Invoke(KickKind.FieldGoal);
                _playGrid.AddChild(fgBtn);
                firstFocus ??= fgBtn;

                Button puntBtn = ExhibitionMenuUi.CreateMenuButton("Punt\n[SPECIAL TEAMS]");
                puntBtn.CustomMinimumSize = new Vector2(0, 56);
                puntBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                puntBtn.AddThemeFontSizeOverride("font_size", 13);
                puntBtn.Pressed += () => SpecialTeamsKickRequested?.Invoke(KickKind.Punt);
                _playGrid.AddChild(puntBtn);
                firstFocus ??= puntBtn;
            }
        }
        else if (!_showingOffense && _defenseBook is not null)
        {
            _tabsRow.Visible = false;
            _playGrid.Columns = 3;
            foreach (PlayDefinition play in _defenseBook.Values)
            {
                string playId = play.Id;
                string badge = FormatDefenseBadge(play);
                Button btn = ExhibitionMenuUi.CreateMenuButton($"{FormatPlayLabel(playId)}\n[{badge}]");
                btn.CustomMinimumSize = new Vector2(0, 58);
                btn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                btn.AddThemeFontSizeOverride("font_size", 13);
                btn.Pressed += () => DefensePlaySelected?.Invoke(playId);
                _playGrid.AddChild(btn);
                firstFocus ??= btn;
            }
        }

        if (firstFocus is not null && IsInsideTree())
        {
            firstFocus.GrabFocus();
        }
    }

    private static bool MatchesOffenseTab(PlayDefinition play, OffenseTab tab)
    {
        bool clock = IsClockPlay(play.Id);
        return tab switch
        {
            OffenseTab.All => true,
            OffenseTab.Pass => play.Kind == PlayKind.Pass && !clock,
            OffenseTab.Run => play.Kind == PlayKind.Run && !clock,
            OffenseTab.Clock => clock,
            _ => false
        };
    }

    private static bool IsClockPlay(string playId) =>
        string.Equals(playId, "qb-spike", StringComparison.Ordinal) ||
        string.Equals(playId, "qb-kneel", StringComparison.Ordinal);

    internal static string FormatDefenseBadge(PlayDefinition play)
    {
        ArgumentNullException.ThrowIfNull(play);
        if (play.Id.Contains("prevent", StringComparison.OrdinalIgnoreCase))
        {
            return "PREVENT";
        }

        if (play.Id.Contains("quarters", StringComparison.OrdinalIgnoreCase))
        {
            return "COVER 4";
        }

        if (play.Id.Contains("palms", StringComparison.OrdinalIgnoreCase))
        {
            return "PALMS";
        }

        if (play.Id.Contains("split-field", StringComparison.OrdinalIgnoreCase))
        {
            return "SPLIT FIELD";
        }

        if (play.Id.Contains("match", StringComparison.OrdinalIgnoreCase))
        {
            return "MATCH";
        }

        if (play.Id.Contains("robber", StringComparison.OrdinalIgnoreCase))
        {
            return "ROBBER";
        }

        if (play.Shell.HasValue)
        {
            return play.Shell.Value switch
            {
                CoverageShell.Cover2 => "COVER 2",
                CoverageShell.Cover3 => "COVER 3",
                CoverageShell.Man => "MAN",
                _ => play.Shell.Value.ToString().ToUpperInvariant()
            };
        }

        if (play.Id.Contains("pressure", StringComparison.OrdinalIgnoreCase) ||
            play.Id.Contains("blitz", StringComparison.OrdinalIgnoreCase))
        {
            return "PRESSURE";
        }

        int zoneCount = play.Assignments.Count(static a => a.Kind == AssignmentKind.ZoneCover);
        int manCount = play.Assignments.Count(static a => a.Kind == AssignmentKind.ManCover);
        return zoneCount >= manCount ? "ZONE" : "MAN";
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
        "shotgun-verticals" => "Verticals",
        "qb-spike" => "QB Spike",
        _ => FormatPlayLabel(playId)
    };

    private static void ClearChildren(Node parent)
    {
        foreach (Node child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// Stylized-realism Main Menu, Exhibition Setup (Home/Away teams with SVG logos & coaching identity,
/// Human/AI controls, quarter length, overtime), and Controls/Audio/Feel Settings modal.
/// Fully navigable with keyboard and gamepad.
/// </summary>
public sealed partial class ExhibitionMenuUi : CanvasLayer
{
    private static readonly int[] QuarterLengthChoicesSeconds = [120, 180, 300, 600, 900];

    private readonly ImmutableArray<TeamDefinition> _teams;
    private readonly Dictionary<string, Texture2D> _logoCache = new(StringComparer.Ordinal);
    private GameplayFeelConfig _feel = GameplayFeelConfig.Default;

    private int _awayTeamIndex;
    private int _homeTeamIndex = 1;
    private ControlMode _awayControl = ControlMode.Ai;
    private ControlMode _homeControl = ControlMode.Human;
    private int _quarterLengthIndex = 2; // 5 min default

    /// <summary>Difficulty choices in menu order; each applies to whichever team the computer controls.</summary>
    private static readonly AiDifficulty[] DifficultyChoices =
        [AiDifficulty.Rookie, AiDifficulty.Pro, AiDifficulty.AllPro, AiDifficulty.Legend];

    private int _difficultyIndex = 1; // Pro: the reference level
    private Button? _difficultyButton;
    private bool _overtimeEnabled = true;

    private readonly Control _mainPanel;
    private readonly Control _setupPanel;
    private readonly Control _settingsPanel;

    private readonly Button _playExhibitionButton;
    private readonly Button _kickoffButton;
    private readonly Button _settingsCloseButton;
    private Control? _standaloneReturnFocus;

    // Away card widgets
    private readonly PanelContainer _awayCard;
    private readonly StyleBoxFlat _awayCardStyle;
    private readonly TextureRect _awayLogo;
    private readonly Label _awayNameLabel;
    private readonly Label _awayIdentityLabel;
    private readonly Button _awayControlButton;

    // Home card widgets
    private readonly PanelContainer _homeCard;
    private readonly StyleBoxFlat _homeCardStyle;
    private readonly TextureRect _homeLogo;
    private readonly Label _homeNameLabel;
    private readonly Label _homeIdentityLabel;
    private readonly Button _homeControlButton;

    private TeamCardDetail? _awayDetail;
    private TeamCardDetail? _homeDetail;

    private readonly Button _quarterLengthButton;
    private readonly Button _overtimeButton;

    // Settings widgets
    private readonly HSlider _masterSlider;
    private readonly HSlider _sfxSlider;
    private readonly CheckButton _muteToggle;
    private readonly CheckButton _hapticsToggle;
    private readonly CheckButton _shakeToggle;
    private readonly CheckButton _routesToggle;
    private readonly CheckButton _badgesToggle;
    private readonly CheckButton _reticleToggle;
    private readonly CheckButton _blockMatchupToggle;

    public ExhibitionMenuUi() : this(TeamCatalog.LoadDefaultTeams().Teams, GameplayFeelConfig.Default)
    {
    }

    public ExhibitionMenuUi(ImmutableArray<TeamDefinition> teams, GameplayFeelConfig feel)
    {
        Name = "ExhibitionMenuUi";
        Layer = 35;
        _teams = teams.Length >= 2 ? teams : TeamCatalog.LoadDefaultTeams().Teams;
        _feel = feel ?? GameplayFeelConfig.Default;
        _awayTeamIndex = 0;
        _homeTeamIndex = Math.Min(1, _teams.Length - 1);

        var root = new Control
        {
            Name = "MenuRoot",
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 1
        };
        AddChild(root);

        // Subtle dark gradient backdrop over the live 3D field.
        root.AddChild(new ColorRect
        {
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 1,
            Color = new Color(UiTheme.Ink, 0.4f),
            MouseFilter = Control.MouseFilterEnum.Ignore
        });

        (_mainPanel, _playExhibitionButton) = BuildMainMenu(root);
        (_setupPanel, _awayCard, _awayCardStyle, _awayLogo, _awayNameLabel, _awayIdentityLabel, _awayControlButton,
            _homeCard, _homeCardStyle, _homeLogo, _homeNameLabel, _homeIdentityLabel, _homeControlButton,
            _quarterLengthButton, _overtimeButton, _kickoffButton) = BuildSetupScreen(root);
        (_settingsPanel, _masterSlider, _sfxSlider, _muteToggle, _hapticsToggle, _shakeToggle,
            _routesToggle, _badgesToggle, _reticleToggle, _blockMatchupToggle, _settingsCloseButton) =
            BuildSettingsModal(root);

        RefreshTeamCards();
        RefreshMatchSettings();
        SyncSettingsControls();
        ShowMainMenu();
    }

    public event Action<ExhibitionConfig, GameplayFeelConfig>? StartExhibitionRequested;
    public event Action? StartPracticeRequested;
    public event Action<GameplayFeelConfig>? FeelConfigChanged;
    public event Action? QuitRequested;

    public ImmutableArray<TeamDefinition> Teams => _teams;
    public GameplayFeelConfig FeelConfig => _feel;

    public ExhibitionConfig BuildSelectedConfig(ulong seed = 42)
    {
        TeamDefinition home = _teams[_homeTeamIndex];
        TeamDefinition away = _teams[_awayTeamIndex];
        return new ExhibitionConfig(
            HomeTeamId: home.Id,
            AwayTeamId: away.Id,
            HomeControl: _homeControl,
            AwayControl: _awayControl,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: seed,
            QuarterLengthSeconds: QuarterLengthChoicesSeconds[_quarterLengthIndex],
            OvertimeEnabled: _overtimeEnabled)
        {
            HomeDifficulty = SelectedDifficulty,
            AwayDifficulty = SelectedDifficulty
        };
    }

    /// <summary>The difficulty chosen on the setup screen.</summary>
    public AiDifficulty SelectedDifficulty => DifficultyChoices[_difficultyIndex];

    /// <summary>Advances the difficulty selector, as one press of its button does.</summary>
    public void CycleDifficulty()
    {
        _difficultyIndex = (_difficultyIndex + 1) % DifficultyChoices.Length;
        RefreshMatchSettings();
    }

    internal static string DifficultyLabel(AiDifficulty difficulty) => difficulty switch
    {
        AiDifficulty.Rookie => "Rookie",
        AiDifficulty.AllPro => "All-Pro",
        AiDifficulty.Legend => "Legend",
        _ => "Pro"
    };

    public void ShowMainMenu()
    {
        Visible = true;
        _mainPanel.Visible = true;
        _setupPanel.Visible = false;
        _settingsPanel.Visible = false;
        if (IsInsideTree())
        {
            _playExhibitionButton.GrabFocus();
        }
    }

    public void ShowSetupScreen()
    {
        Visible = true;
        _mainPanel.Visible = false;
        _setupPanel.Visible = true;
        _settingsPanel.Visible = false;
        if (IsInsideTree())
        {
            _kickoffButton.GrabFocus();
        }
    }

    public void ShowSettingsModal(bool standalone = false)
    {
        if (standalone && IsInsideTree())
        {
            _standaloneReturnFocus = GetViewport()?.GuiGetFocusOwner();
        }
        else if (!standalone)
        {
            _standaloneReturnFocus = null;
        }

        Visible = true;
        if (standalone)
        {
            _mainPanel.Visible = false;
            _setupPanel.Visible = false;
        }

        _settingsPanel.Visible = true;
        SyncSettingsControls();
        if (IsInsideTree())
        {
            _settingsCloseButton.GrabFocus();
        }
    }

    public override void _Ready()
    {
        if (_mainPanel.Visible)
        {
            _playExhibitionButton.GrabFocus();
        }
    }

    public override void _Input(InputEvent @event)
    {
        if (!Visible || !@event.IsPressed() || @event.IsEcho())
        {
            return;
        }

        bool back = @event.IsActionPressed("ui_cancel") ||
            @event is InputEventKey { PhysicalKeycode: Key.Escape } ||
            @event is InputEventJoypadButton { ButtonIndex: JoyButton.B };
        if (!back)
        {
            return;
        }

        if (_settingsPanel.Visible)
        {
            CloseSettings();
            GetViewport()?.SetInputAsHandled();
        }
        else if (_setupPanel.Visible)
        {
            ShowMainMenu();
            GetViewport()?.SetInputAsHandled();
        }
    }

    public Texture2D GetTeamLogo(TeamDefinition team)
    {
        ArgumentNullException.ThrowIfNull(team);
        if (_logoCache.TryGetValue(team.Id, out Texture2D? cached))
        {
            return cached;
        }

        Texture2D texture = LoadTeamLogoTexture(team);
        _logoCache[team.Id] = texture;
        return texture;
    }

    public static Texture2D LoadTeamLogoTexture(TeamDefinition team)
    {
        ArgumentNullException.ThrowIfNull(team);
        return LoadTeamLogoImage(team, 2.0f) is { } image
            ? ImageTexture.CreateFromImage(image)
            : CreateFallbackEmblem(team);
    }

    /// <summary>Rasterizes the team's SVG emblem at <paramref name="scale"/> × 256 px, or null if unavailable.</summary>
    public static Image? LoadTeamLogoImage(TeamDefinition team, float scale)
    {
        ArgumentNullException.ThrowIfNull(team);
        string? resolvedPath = ResolveLogoFilePath(team.LogoAssetPath);
        if (resolvedPath is null)
        {
            return null;
        }

        try
        {
            byte[] bytes = File.ReadAllBytes(resolvedPath);
            var image = new Image();
            return image.LoadSvgFromBuffer(bytes, scale) == Error.Ok && !image.IsEmpty() ? image : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // Callers fall back to a geometric emblem or no decal.
            return null;
        }
    }

    private static string? ResolveLogoFilePath(string relativeAssetPath)
    {
        string normalized = relativeAssetPath.Replace('/', Path.DirectorySeparatorChar);
        string cwdCandidate = Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), normalized));
        if (File.Exists(cwdCandidate))
        {
            return cwdCandidate;
        }

        string projectRoot = ProjectSettings.GlobalizePath("res://");
        if (!string.IsNullOrWhiteSpace(projectRoot))
        {
            string repoCandidate = Path.GetFullPath(Path.Combine(projectRoot, "..", "..", normalized));
            if (File.Exists(repoCandidate))
            {
                return repoCandidate;
            }

            string fileName = Path.GetFileName(normalized);
            string stagedCandidate = ProjectSettings.GlobalizePath("res://assets/logos/" + fileName);
            if (File.Exists(stagedCandidate))
            {
                return stagedCandidate;
            }
        }

        return null;
    }

    private static ImageTexture CreateFallbackEmblem(TeamDefinition team)
    {
        const int size = 96;
        var image = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        Color primary = new(team.PrimaryColorHex);
        Color secondary = new(team.SecondaryColorHex);
        Color accent = new(team.AccentColorHex);
        float center = size * 0.5f;
        float outerR = size * 0.46f;
        float innerR = size * 0.36f;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = x - center;
                float dy = y - center;
                float dist = MathF.Sqrt(dx * dx + dy * dy);
                if (dist > outerR)
                {
                    image.SetPixel(x, y, Colors.Transparent);
                }
                else if (dist > innerR)
                {
                    image.SetPixel(x, y, accent);
                }
                else
                {
                    bool stripe = MathF.Abs(dx + dy * 0.55f) < 9f;
                    image.SetPixel(x, y, stripe ? secondary : primary);
                }
            }
        }

        return ImageTexture.CreateFromImage(image);
    }

    private (Control Panel, Button PlayButton) BuildMainMenu(Control parent)
    {
        UiTheme.EnsureInstalled();
        // Front-end layout: left-docked hero wordmark and menu over a fading ink gradient, live field on the right.
        var screen = new Control
        {
            Name = "MainMenuCenter",
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 1
        };
        parent.AddChild(screen);

        var fade = new Gradient();
        fade.SetColor(0, new Color(UiTheme.Ink, 0.97f));
        fade.SetColor(1, new Color(UiTheme.Ink, 0f));
        fade.AddPoint(0.45f, new Color(UiTheme.Ink, 0.85f));
        screen.AddChild(new TextureRect
        {
            Name = "MainMenuFade",
            AnchorLeft = 0,
            AnchorRight = 0.75f,
            AnchorTop = 0,
            AnchorBottom = 1,
            Texture = new GradientTexture2D { Gradient = fade, Width = 256, Height = 4 },
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            MouseFilter = Control.MouseFilterEnum.Ignore
        });

        var column = new VBoxContainer
        {
            Name = "MainMenuColumn",
            AnchorLeft = 0,
            AnchorRight = 0,
            AnchorTop = 0.5f,
            AnchorBottom = 0.5f,
            OffsetLeft = 80,
            OffsetRight = 560,
            OffsetTop = -250,
            OffsetBottom = 250,
            Alignment = BoxContainer.AlignmentMode.Center
        };
        column.AddThemeConstantOverride("separation", 8);
        screen.AddChild(column);

        column.AddChild(UiTheme.Text("11v11 · AUTHORITATIVE SIMULATION", UiTheme.Label, 12, UiTheme.Accent));

        var wordmark = new HBoxContainer();
        wordmark.AddThemeConstantOverride("separation", 0);
        column.AddChild(wordmark);
        wordmark.AddChild(UiTheme.Text("OPEN", UiTheme.Display, 64, UiTheme.TextPrimary));
        wordmark.AddChild(UiTheme.Text("GRIDIRON", UiTheme.Display, 64, UiTheme.Accent));

        column.AddChild(new ColorRect
        {
            CustomMinimumSize = new Vector2(96, 4),
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin,
            Color = UiTheme.TextPrimary,
            MouseFilter = Control.MouseFilterEnum.Ignore
        });
        column.AddChild(new Control { CustomMinimumSize = new Vector2(0, 18) });

        Label description = UiTheme.Text(string.Empty, UiTheme.Body, 14, UiTheme.TextSecondary);
        description.Name = "MainMenuDescription";
        description.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        description.CustomMinimumSize = new Vector2(420, 40);

        Button exhibitionBtn = AddFrontEndItem(column, description, "Exhibition Match",
            "Four quarters, coin toss to final whistle. Human or AI on either sideline.", primary: true);
        exhibitionBtn.Pressed += ShowSetupScreen;

        Button practiceBtn = AddFrontEndItem(column, description, "11v11 Practice Mode",
            "Run plays against a live defense with no clock and no score.");
        practiceBtn.Pressed += () => StartPracticeRequested?.Invoke();

        Button settingsBtn = AddFrontEndItem(column, description, "Controls, Audio & Feel",
            "Volume, haptics, camera shake and on-field overlays.");
        settingsBtn.Pressed += () => ShowSettingsModal();

        Button quitBtn = AddFrontEndItem(column, description, "Quit", "Exit to desktop.");
        quitBtn.Pressed += () => QuitRequested?.Invoke();

        column.AddChild(new Control { CustomMinimumSize = new Vector2(0, 10) });
        column.AddChild(description);
        description.Text = "Four quarters, coin toss to final whistle. Human or AI on either sideline.";

        var footer = new HBoxContainer
        {
            Name = "MainMenuLegend",
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 1,
            AnchorBottom = 1,
            OffsetLeft = 80,
            OffsetTop = -44,
            OffsetBottom = -20
        };
        footer.AddThemeConstantOverride("separation", 8);
        screen.AddChild(footer);
        AddLegendItem(footer, "ENTER/A", "SELECT");
        AddLegendItem(footer, "ESC/B", "BACK");
        footer.AddChild(UiTheme.Text("KEYBOARD & GAMEPAD SUPPORTED", UiTheme.Label, 10, UiTheme.TextMuted));

        return (screen, exhibitionBtn);
    }

    /// <summary>Large left-aligned front-end item; focusing it updates the shared description line.</summary>
    private static Button AddFrontEndItem(VBoxContainer column, Label description, string text, string blurb,
        bool primary = false)
    {
        var button = new Button
        {
            Text = text.ToUpperInvariant(),
            Alignment = HorizontalAlignment.Left,
            FocusMode = Control.FocusModeEnum.All,
            CustomMinimumSize = new Vector2(420, 50),
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkBegin
        };
        button.AddThemeFontOverride("font", UiTheme.Display);
        button.AddThemeFontSizeOverride("font_size", 22);
        StyleBoxFlat idle = UiTheme.ButtonFill(new Color("#00000000"));
        idle.ContentMarginLeft = 18;
        StyleBoxFlat hot = UiTheme.ButtonFill(UiTheme.TextPrimary);
        hot.ContentMarginLeft = 18;
        hot.BorderColor = UiTheme.Accent;
        hot.BorderWidthLeft = 6;
        StyleBoxFlat hover = UiTheme.ButtonFill(new Color("#ffffff1a"));
        hover.ContentMarginLeft = 18;
        button.AddThemeStyleboxOverride("normal", idle);
        button.AddThemeStyleboxOverride("hover", hover);
        button.AddThemeStyleboxOverride("pressed", hot);
        button.AddThemeStyleboxOverride("focus", hot);
        button.AddThemeColorOverride("font_color", primary ? UiTheme.TextPrimary : UiTheme.TextSecondary);
        button.AddThemeColorOverride("font_hover_color", UiTheme.TextPrimary);
        button.AddThemeColorOverride("font_focus_color", UiTheme.TextOnLight);
        button.AddThemeColorOverride("font_pressed_color", UiTheme.TextOnLight);
        button.FocusEntered += () => description.Text = blurb;
        button.MouseEntered += () => description.Text = blurb;
        column.AddChild(button);
        return button;
    }

    /// <summary>Key glyph plus caption for screen legends.</summary>
    internal static void AddLegendItem(HBoxContainer row, string keys, string caption)
    {
        row.AddChild(ExhibitionPlayCallerUi.CreateKeyGlyph(keys));
        Label label = UiTheme.Text(caption, UiTheme.Label, 10, UiTheme.TextSecondary);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(label);
        row.AddChild(new Control { CustomMinimumSize = new Vector2(10, 0) });
    }

    private (Control Panel, PanelContainer AwayCard, StyleBoxFlat AwayStyle, TextureRect AwayLogo, Label AwayName,
        Label AwayIdentity, Button AwayControlBtn, PanelContainer HomeCard, StyleBoxFlat HomeStyle, TextureRect HomeLogo,
        Label HomeName, Label HomeIdentity, Button HomeControlBtn, Button QuarterBtn, Button OtBtn, Button KickoffBtn)
        BuildSetupScreen(Control parent)
    {
        var center = new CenterContainer
        {
            Name = "ExhibitionSetupCenter",
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 1,
            Visible = false
        };
        parent.AddChild(center);

        var outer = new PanelContainer { CustomMinimumSize = new Vector2(920, 0) };
        outer.AddThemeStyleboxOverride("panel", CreatePanelStyle(UiTheme.Accent));
        center.AddChild(outer);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 14);
        outer.AddChild(vbox);

        Label kicker = UiTheme.Text("EXHIBITION", UiTheme.Label, 11, UiTheme.Accent);
        kicker.HorizontalAlignment = HorizontalAlignment.Center;
        vbox.AddChild(kicker);
        var header = new Label
        {
            Text = "EXHIBITION MATCH SETUP",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        UiTheme.Style(header, UiTheme.Display, 32, UiTheme.TextPrimary);
        vbox.AddChild(header);

        var teamsRow = new HBoxContainer();
        teamsRow.AddThemeConstantOverride("separation", 14);
        vbox.AddChild(teamsRow);

        (PanelContainer awayCard, StyleBoxFlat awayStyle, TextureRect awayLogo, Label awayName, Label awayIdentity,
            Button awayControl) = BuildTeamCard("AWAY TEAM", isHome: false);
        teamsRow.AddChild(awayCard);

        Label versus = UiTheme.Text("VS", UiTheme.Display, 28, UiTheme.TextMuted);
        versus.VerticalAlignment = VerticalAlignment.Center;
        teamsRow.AddChild(versus);

        (PanelContainer homeCard, StyleBoxFlat homeStyle, TextureRect homeLogo, Label homeName, Label homeIdentity,
            Button homeControl) = BuildTeamCard("HOME TEAM", isHome: true);
        teamsRow.AddChild(homeCard);

        // Match options row
        var optionsRow = new HBoxContainer();
        optionsRow.AddThemeConstantOverride("separation", 12);
        vbox.AddChild(optionsRow);

        Button quarterBtn = CreateMenuButton("Quarter Length: 5 min");
        quarterBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        quarterBtn.Pressed += () =>
        {
            _quarterLengthIndex = (_quarterLengthIndex + 1) % QuarterLengthChoicesSeconds.Length;
            RefreshMatchSettings();
        };
        optionsRow.AddChild(quarterBtn);

        Button otBtn = CreateMenuButton("Overtime: ON");
        otBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        otBtn.Pressed += () =>
        {
            _overtimeEnabled = !_overtimeEnabled;
            RefreshMatchSettings();
        };
        optionsRow.AddChild(otBtn);

        // Difficulty changes how the computer-controlled team reads, calls and executes, never its players' bodies.
        Button difficultyBtn = CreateMenuButton("Difficulty: Pro");
        difficultyBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        difficultyBtn.TooltipText =
            "How well the computer-controlled team reads coverages, calls plays and executes technique. " +
            "Speed, strength, size and other physical ratings never change.";
        difficultyBtn.Pressed += CycleDifficulty;
        optionsRow.AddChild(difficultyBtn);
        _difficultyButton = difficultyBtn;

        Button settingsBtn = CreateMenuButton("Audio & Feel");
        settingsBtn.Pressed += () => ShowSettingsModal();
        optionsRow.AddChild(settingsBtn);

        // Action row
        var actionsRow = new HBoxContainer();
        actionsRow.AddThemeConstantOverride("separation", 14);
        vbox.AddChild(actionsRow);

        Button backBtn = CreateMenuButton("Back");
        backBtn.CustomMinimumSize = new Vector2(160, 44);
        backBtn.Pressed += ShowMainMenu;
        actionsRow.AddChild(backBtn);

        Button kickoffBtn = CreateMenuButton("KICKOFF!", primary: true);
        kickoffBtn.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        kickoffBtn.CustomMinimumSize = new Vector2(0, 44);
        kickoffBtn.Pressed += () => StartExhibitionRequested?.Invoke(BuildSelectedConfig(), _feel);
        actionsRow.AddChild(kickoffBtn);

        return (center, awayCard, awayStyle, awayLogo, awayName, awayIdentity, awayControl,
            homeCard, homeStyle, homeLogo, homeName, homeIdentity, homeControl, quarterBtn, otBtn, kickoffBtn);
    }

    private (PanelContainer Card, StyleBoxFlat Style, TextureRect Logo, Label Name, Label Identity, Button ControlBtn)
        BuildTeamCard(string sideTitle, bool isHome)
    {
        StyleBoxFlat style = UiTheme.Panel(UiTheme.HairlineStrong, accentWidth: 6, background: UiTheme.SurfaceRaised);
        style.ContentMarginLeft = 16;
        style.ContentMarginRight = 16;
        style.ContentMarginTop = 14;
        style.ContentMarginBottom = 14;
        var card = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(380, 0)
        };
        card.AddThemeStyleboxOverride("panel", style);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 10);
        card.AddChild(vbox);

        var sideLabel = new Label
        {
            Text = sideTitle,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        UiTheme.Style(sideLabel, UiTheme.Label, 11, UiTheme.TextSecondary);
        vbox.AddChild(sideLabel);

        var selectorRow = new HBoxContainer();
        selectorRow.AddThemeConstantOverride("separation", 10);
        vbox.AddChild(selectorRow);

        Button prevBtn = CreateMenuButton("◀");
        prevBtn.CustomMinimumSize = new Vector2(44, 44);
        prevBtn.Pressed += () => CycleTeam(isHome, -1);
        selectorRow.AddChild(prevBtn);

        var logo = new TextureRect
        {
            CustomMinimumSize = new Vector2(84, 84),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter
        };
        selectorRow.AddChild(logo);

        // City over a large team name, with the abbreviation as a team-colored chip (no wrapped "NAME (ABR)").
        var nameStack = new VBoxContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Alignment = BoxContainer.AlignmentMode.Center
        };
        nameStack.AddThemeConstantOverride("separation", 0);
        selectorRow.AddChild(nameStack);
        Label cityLabel = UiTheme.Text(string.Empty, UiTheme.Label, 13, UiTheme.TextSecondary, uppercase: true);
        cityLabel.HorizontalAlignment = HorizontalAlignment.Center;
        nameStack.AddChild(cityLabel);
        var nameLabel = new Label
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            ClipText = true,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            CustomMinimumSize = new Vector2(120, 0)
        };
        UiTheme.Style(nameLabel, UiTheme.Display, 32, UiTheme.TextPrimary, uppercase: true);
        nameStack.AddChild(nameLabel);
        var abbrChip = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter };
        StyleBoxFlat abbrStyle = UiTheme.Fill(UiTheme.Accent, radius: 4, height: 2, width: 14);
        abbrChip.AddThemeStyleboxOverride("panel", abbrStyle);
        Label abbrLabel = UiTheme.Text(string.Empty, UiTheme.Label, 11, UiTheme.TextOnLight, uppercase: true);
        abbrChip.AddChild(abbrLabel);
        nameStack.AddChild(abbrChip);

        Button nextBtn = CreateMenuButton("▶");
        nextBtn.CustomMinimumSize = new Vector2(44, 44);
        nextBtn.Pressed += () => CycleTeam(isHome, 1);
        selectorRow.AddChild(nextBtn);

        // Coaching identity: the style as a chip, then pass, blitz and tempo as meters in the team color.
        var identityRow = new HBoxContainer();
        identityRow.AddThemeConstantOverride("separation", 14);
        vbox.AddChild(identityRow);
        var styleChip = new PanelContainer { SizeFlagsVertical = Control.SizeFlags.ShrinkCenter };
        StyleBoxFlat styleChipStyle = UiTheme.Fill(new Color(1f, 1f, 1f, 0.06f), radius: 11, height: 6, width: 22);
        styleChipStyle.BorderColor = UiTheme.HairlineStrong;
        styleChipStyle.SetBorderWidthAll(1);
        styleChip.AddThemeStyleboxOverride("panel", styleChipStyle);
        var identityLabel = new Label { HorizontalAlignment = HorizontalAlignment.Center };
        UiTheme.Style(identityLabel, UiTheme.Label, 10, UiTheme.TextPrimary, uppercase: true);
        styleChip.AddChild(identityLabel);
        identityRow.AddChild(styleChip);
        var meters = new (ColorRect Fill, ColorRect Track, Label Value)[3];
        string[] meterNames = ["PASS", "BLITZ", "TEMPO"];
        for (int i = 0; i < meters.Length; i++)
        {
            var meter = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            meter.AddThemeConstantOverride("separation", 3);
            var heading = new HBoxContainer();
            Label name = UiTheme.Text(meterNames[i], UiTheme.Label, 9, UiTheme.TextMuted, uppercase: true);
            name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            heading.AddChild(name);
            Label value = UiTheme.Text(string.Empty, UiTheme.Heading, 12, UiTheme.TextPrimary);
            heading.AddChild(value);
            meter.AddChild(heading);
            var bar = new HBoxContainer { CustomMinimumSize = new Vector2(0, 4) };
            bar.AddThemeConstantOverride("separation", 0);
            var fill = new ColorRect { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(0, 4) };
            var rest = new ColorRect
            {
                Color = new Color(1f, 1f, 1f, 0.1f),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                CustomMinimumSize = new Vector2(0, 4)
            };
            bar.AddChild(fill);
            bar.AddChild(rest);
            meter.AddChild(bar);
            identityRow.AddChild(meter);
            meters[i] = (fill, rest, value);
        }

        var detail = new TeamCardDetail(cityLabel, abbrLabel, abbrStyle, meters);
        if (isHome)
        {
            _homeDetail = detail;
        }
        else
        {
            _awayDetail = detail;
        }

        Button controlBtn = CreateMenuButton(isHome ? "Control: HUMAN" : "Control: AI");
        controlBtn.Pressed += () =>
        {
            if (isHome)
            {
                _homeControl = _homeControl == ControlMode.Human ? ControlMode.Ai : ControlMode.Human;
            }
            else
            {
                _awayControl = _awayControl == ControlMode.Human ? ControlMode.Ai : ControlMode.Human;
            }

            RefreshTeamCards();
        };
        vbox.AddChild(controlBtn);

        return (card, style, logo, nameLabel, identityLabel, controlBtn);
    }

    private (Control Panel, HSlider Master, HSlider Sfx, CheckButton Mute, CheckButton Haptics,
        CheckButton Shake, CheckButton Routes, CheckButton Badges, CheckButton Reticle, CheckButton BlockMatchup,
        Button CloseBtn)
        BuildSettingsModal(Control parent)
    {
        var center = new CenterContainer
        {
            Name = "SettingsModalCenter",
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 1,
            Visible = false
        };
        parent.AddChild(center);

        var card = new PanelContainer { CustomMinimumSize = new Vector2(580, 0) };
        card.AddThemeStyleboxOverride("panel", CreateModalStyle(UiTheme.Accent));
        center.AddChild(card);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 10);
        card.AddChild(vbox);

        var title = new Label
        {
            Text = "CONTROLS, AUDIO & GAMEPLAY FEEL",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        UiTheme.Style(title, UiTheme.Display, 24, UiTheme.TextPrimary);
        vbox.AddChild(title);

        HSlider master = AddSliderRow(vbox, "Master Volume");
        master.ValueChanged += value => UpdateFeel(_feel with { MasterVolume = (float)value });

        HSlider sfx = AddSliderRow(vbox, "SFX Volume");
        sfx.ValueChanged += value => UpdateFeel(_feel with { SfxVolume = (float)value });

        CheckButton mute = AddToggleRow(vbox, "Mute Audio");
        mute.Toggled += pressed => UpdateFeel(_feel with { Muted = pressed });

        CheckButton haptics = AddToggleRow(vbox, "Gamepad Haptics");
        haptics.Toggled += pressed => UpdateFeel(_feel with { HapticsEnabled = pressed });

        CheckButton shake = AddToggleRow(vbox, "Impact Camera Shake");
        shake.Toggled += pressed => UpdateFeel(_feel with { CameraShakeEnabled = pressed });

        CheckButton routes = AddToggleRow(vbox, "Pre-Snap Route Preview");
        routes.Toggled += pressed => UpdateFeel(_feel with { ShowPreSnapRoutes = pressed });

        CheckButton badges = AddToggleRow(vbox, "Receiver Icon Badges");
        badges.Toggled += pressed => UpdateFeel(_feel with { ShowReceiverBadges = pressed });

        CheckButton reticle = AddToggleRow(vbox, "Ball Landing Reticle");
        reticle.Toggled += pressed => UpdateFeel(_feel with { ShowBallLandingReticle = pressed });

        CheckButton blockMatchup = AddToggleRow(vbox, "Block Matchup Marker");
        blockMatchup.Toggled += pressed => UpdateFeel(_feel with { ShowBlockMatchupMarker = pressed });

        HSlider pads = AddSliderRow(vbox, "Shoulder Pad Size");
        pads.SetValueNoSignal(_feel.PlayerShoulderPads);
        pads.ValueChanged += value => UpdateFeel(_feel with { PlayerShoulderPads = (float)value });

        HSlider variety = AddSliderRow(vbox, "Body Build Variety");
        variety.SetValueNoSignal(_feel.PlayerBuildVariety);
        variety.ValueChanged += value => UpdateFeel(_feel with { PlayerBuildVariety = (float)value });

        vbox.AddChild(new HSeparator());

        var controlsInfo = new Label
        {
            Text =
                "Move: WASD / Left Stick   |   Sprint: Shift / RT / LB   |   Protect Ball: X / RB\n" +
                "Snap / Throw / Tackle: Enter or Space / A   |   Play Art Pullback: Hold Z / LT   |   Target: 1-5 or Q/E   |   Pause: Esc / Start",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        UiTheme.Style(controlsInfo, UiTheme.Body, 11, UiTheme.TextSecondary);
        vbox.AddChild(controlsInfo);

        Button closeBtn = CreateMenuButton("Done", primary: true);
        closeBtn.Pressed += CloseSettings;
        vbox.AddChild(closeBtn);

        return (center, master, sfx, mute, haptics, shake, routes, badges, reticle, blockMatchup, closeBtn);
    }

    private void CloseSettings()
    {
        _settingsPanel.Visible = false;
        if (_setupPanel.Visible)
        {
            _kickoffButton.GrabFocus();
        }
        else if (_mainPanel.Visible)
        {
            _playExhibitionButton.GrabFocus();
        }
        else
        {
            Visible = false;
            if (_standaloneReturnFocus is not null && IsInstanceValid(_standaloneReturnFocus) &&
                _standaloneReturnFocus.IsVisibleInTree())
            {
                _standaloneReturnFocus.GrabFocus();
            }

            _standaloneReturnFocus = null;
        }
    }

    private void CycleTeam(bool isHome, int delta)
    {
        int count = _teams.Length;
        if (count < 2)
        {
            return;
        }

        int current = isHome ? _homeTeamIndex : _awayTeamIndex;
        int other = isHome ? _awayTeamIndex : _homeTeamIndex;
        int next = (current + delta + count) % count;
        if (next == other)
        {
            next = (next + delta + count) % count;
        }

        if (isHome)
        {
            _homeTeamIndex = next;
        }
        else
        {
            _awayTeamIndex = next;
        }

        RefreshTeamCards();
    }

    private void RefreshTeamCards()
    {
        TeamDefinition away = _teams[_awayTeamIndex];
        TeamDefinition home = _teams[_homeTeamIndex];

        RefreshTeamCard(away, _awayCardStyle, _awayLogo, _awayNameLabel, _awayIdentityLabel, _awayDetail);
        _awayControlButton.Text = _awayControl == ControlMode.Human ? "Control: HUMAN" : "Control: AI";
        RefreshTeamCard(home, _homeCardStyle, _homeLogo, _homeNameLabel, _homeIdentityLabel, _homeDetail);
        _homeControlButton.Text = _homeControl == ControlMode.Human ? "Control: HUMAN" : "Control: AI";
    }

    private void RefreshTeamCard(TeamDefinition team, StyleBoxFlat style, TextureRect logo, Label name, Label identity,
        TeamCardDetail? detail)
    {
        Color color = Color.HtmlIsValid(team.PrimaryColorHex) ? new Color(team.PrimaryColorHex) : UiTheme.Accent;
        // Dark team colors are lifted so the chip, meters and wash stay visible on the dark card.
        Color lifted = color.Luminance < 0.3f ? color.Lightened(0.32f) : color;
        style.BorderColor = color;
        style.BgColor = UiTheme.SurfaceRaised.Lerp(new Color(lifted, 1f), 0.12f);
        logo.Texture = GetTeamLogo(team);
        name.Text = team.Name;
        identity.Text = CoachingStyle(team.Tendencies);
        if (detail is null)
        {
            return;
        }

        detail.City.Text = team.City;
        detail.Abbreviation.Text = team.Abbreviation;
        detail.AbbreviationStyle.BgColor = lifted;
        detail.Abbreviation.AddThemeColorOverride("font_color", UiTheme.ContrastOn(lifted));
        float[] values = [team.Tendencies.PassRate, team.Tendencies.BlitzRate, team.Tendencies.Tempo];
        for (int i = 0; i < detail.Meters.Length; i++)
        {
            float v = Math.Clamp(values[i], 0f, 1f);
            (ColorRect fill, ColorRect rest, Label value) = detail.Meters[i];
            fill.Color = lifted;
            fill.SizeFlagsStretchRatio = MathF.Max(0.001f, v);
            rest.SizeFlagsStretchRatio = MathF.Max(0.001f, 1f - v);
            value.Text = string.Create(CultureInfo.InvariantCulture, $"{v * 100f:0}%");
        }
    }

    private sealed record TeamCardDetail(Label City, Label Abbreviation, StyleBoxFlat AbbreviationStyle,
        (ColorRect Fill, ColorRect Track, Label Value)[] Meters);

    private void RefreshMatchSettings()
    {
        int minutes = QuarterLengthChoicesSeconds[_quarterLengthIndex] / 60;
        _quarterLengthButton.Text = string.Create(CultureInfo.InvariantCulture, $"Quarter Length: {minutes} min");
        _overtimeButton.Text = _overtimeEnabled ? "Overtime: ON" : "Overtime: OFF";
        if (_difficultyButton is not null)
        {
            _difficultyButton.Text = "Difficulty: " + DifficultyLabel(SelectedDifficulty);
        }
    }

    private void SyncSettingsControls()
    {
        _masterSlider.SetValueNoSignal(_feel.MasterVolume);
        _sfxSlider.SetValueNoSignal(_feel.SfxVolume);
        _muteToggle.SetPressedNoSignal(_feel.Muted);
        _hapticsToggle.SetPressedNoSignal(_feel.HapticsEnabled);
        _shakeToggle.SetPressedNoSignal(_feel.CameraShakeEnabled);
        _routesToggle.SetPressedNoSignal(_feel.ShowPreSnapRoutes);
        _badgesToggle.SetPressedNoSignal(_feel.ShowReceiverBadges);
        _reticleToggle.SetPressedNoSignal(_feel.ShowBallLandingReticle);
        _blockMatchupToggle.SetPressedNoSignal(_feel.ShowBlockMatchupMarker);
    }

    private void UpdateFeel(GameplayFeelConfig updated)
    {
        _feel = updated.Validate();
        FeelConfigChanged?.Invoke(_feel);
    }

    private static string CoachingStyle(CoachingTendencies t) =>
        t.PassRate >= 0.60f ? "Air Raid"
            : t.PassRate <= 0.45f ? "Power Run"
            : t.BlitzRate >= 0.34f ? "Pressure Defense"
            : "Pro-Style Balanced";

    private static HSlider AddSliderRow(VBoxContainer parent, string labelText)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        var label = new Label { Text = labelText, CustomMinimumSize = new Vector2(180, 0) };
        UiTheme.Style(label, UiTheme.Heading, 14, UiTheme.TextPrimary, uppercase: true);
        row.AddChild(label);

        var slider = new HSlider
        {
            MinValue = 0,
            MaxValue = 1,
            Step = 0.05,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            FocusMode = Control.FocusModeEnum.All
        };
        row.AddChild(slider);
        parent.AddChild(row);
        return slider;
    }

    private static CheckButton AddToggleRow(VBoxContainer parent, string labelText)
    {
        var toggle = new CheckButton
        {
            Text = labelText.ToUpperInvariant(),
            FocusMode = Control.FocusModeEnum.All
        };
        toggle.AddThemeFontSizeOverride("font_size", 14);
        toggle.AddThemeFontOverride("font", UiTheme.Heading);
        parent.AddChild(toggle);
        return toggle;
    }

    internal static StyleBoxFlat CreatePanelStyle(Color borderColor)
    {
        UiTheme.EnsureInstalled();
        StyleBoxFlat style = UiTheme.Panel(borderColor, accentWidth: 3, background: UiTheme.SurfaceSolid);
        style.ContentMarginLeft = 22;
        style.ContentMarginRight = 22;
        style.ContentMarginTop = 18;
        style.ContentMarginBottom = 18;
        return style;
    }

    /// <summary>Panel style for a modal card; its wide soft shadow dims everything behind the card.</summary>
    internal static StyleBoxFlat CreateModalStyle(Color accent)
    {
        StyleBoxFlat style = CreatePanelStyle(accent);
        style.ShadowColor = new Color(UiTheme.Ink, 0.72f);
        style.ShadowSize = 1400;
        return style;
    }

    internal static Button CreateMenuButton(string text, bool primary = false)
    {
        UiTheme.EnsureInstalled();
        var button = new Button
        {
            Text = text,
            FocusMode = Control.FocusModeEnum.All,
            CustomMinimumSize = new Vector2(0, 40)
        };
        button.AddThemeFontOverride("font", UiTheme.Heading);
        button.AddThemeFontSizeOverride("font_size", 16);
        if (primary)
        {
            // Primary actions read as the signal color; text flips to ink for contrast.
            button.AddThemeStyleboxOverride("normal", UiTheme.ButtonFill(UiTheme.Accent));
            button.AddThemeStyleboxOverride("hover", UiTheme.ButtonFill(UiTheme.Accent.Lightened(0.12f)));
            button.AddThemeStyleboxOverride("pressed", UiTheme.ButtonFill(UiTheme.Accent.Darkened(0.15f)));
            button.AddThemeStyleboxOverride("disabled", UiTheme.ButtonFill(UiTheme.AccentDeep.Darkened(0.4f)));
            button.AddThemeColorOverride("font_color", UiTheme.TextOnLight);
            button.AddThemeColorOverride("font_hover_color", UiTheme.TextOnLight);
            button.AddThemeColorOverride("font_focus_color", UiTheme.TextOnLight);
            button.AddThemeColorOverride("font_pressed_color", UiTheme.TextOnLight);
            button.AddThemeColorOverride("font_hover_pressed_color", UiTheme.TextOnLight);
        }

        button.AddThemeStyleboxOverride("focus", UiTheme.FocusRing());
        return button;
    }
}

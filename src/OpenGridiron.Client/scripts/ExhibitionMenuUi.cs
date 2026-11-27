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
            Color = new Color("#09111999"),
            MouseFilter = Control.MouseFilterEnum.Ignore
        });

        (_mainPanel, _playExhibitionButton) = BuildMainMenu(root);
        (_setupPanel, _awayCard, _awayCardStyle, _awayLogo, _awayNameLabel, _awayIdentityLabel, _awayControlButton,
            _homeCard, _homeCardStyle, _homeLogo, _homeNameLabel, _homeIdentityLabel, _homeControlButton,
            _quarterLengthButton, _overtimeButton, _kickoffButton) = BuildSetupScreen(root);
        (_settingsPanel, _masterSlider, _sfxSlider, _muteToggle, _hapticsToggle, _shakeToggle,
            _routesToggle, _badgesToggle, _reticleToggle, _settingsCloseButton) = BuildSettingsModal(root);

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
            OvertimeEnabled: _overtimeEnabled);
    }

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
        string? resolvedPath = ResolveLogoFilePath(team.LogoAssetPath);
        if (resolvedPath is not null)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(resolvedPath);
                var image = new Image();
                if (image.LoadSvgFromBuffer(bytes, 2.0f) == Error.Ok && !image.IsEmpty())
                {
                    return ImageTexture.CreateFromImage(image);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                // Fall back to geometric team emblem below.
            }
        }

        return CreateFallbackEmblem(team);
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
        var center = new CenterContainer
        {
            Name = "MainMenuCenter",
            AnchorLeft = 0,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 1
        };
        parent.AddChild(center);

        var card = new PanelContainer { CustomMinimumSize = new Vector2(460, 0) };
        card.AddThemeStyleboxOverride("panel", CreatePanelStyle(new Color("#4ebaff")));
        center.AddChild(card);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 14);
        card.AddChild(vbox);

        var title = new Label
        {
            Text = "OPENGRIDIRON",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        title.AddThemeFontSizeOverride("font_size", 36);
        title.AddThemeColorOverride("font_color", new Color("#f3f8fc"));
        vbox.AddChild(title);

        var subtitle = new Label
        {
            Text = "AUTHORITATIVE 11v11 FOOTBALL SIMULATION",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        subtitle.AddThemeFontSizeOverride("font_size", 13);
        subtitle.AddThemeColorOverride("font_color", new Color("#7ec8f2"));
        vbox.AddChild(subtitle);

        vbox.AddChild(new HSeparator());

        Button exhibitionBtn = CreateMenuButton("Exhibition Match", primary: true);
        exhibitionBtn.Pressed += ShowSetupScreen;
        vbox.AddChild(exhibitionBtn);

        Button practiceBtn = CreateMenuButton("11v11 Practice Mode");
        practiceBtn.Pressed += () => StartPracticeRequested?.Invoke();
        vbox.AddChild(practiceBtn);

        Button settingsBtn = CreateMenuButton("Controls, Audio & Feel");
        settingsBtn.Pressed += () => ShowSettingsModal();
        vbox.AddChild(settingsBtn);

        Button quitBtn = CreateMenuButton("Quit");
        quitBtn.Pressed += () => QuitRequested?.Invoke();
        vbox.AddChild(quitBtn);

        var footer = new Label
        {
            Text = "Keyboard & Gamepad Supported   ·   Enter/A Select   ·   Esc/B Back",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        footer.AddThemeFontSizeOverride("font_size", 11);
        footer.AddThemeColorOverride("font_color", new Color("#8ba7ba"));
        vbox.AddChild(footer);

        return (center, exhibitionBtn);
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

        var outer = new PanelContainer { CustomMinimumSize = new Vector2(880, 0) };
        outer.AddThemeStyleboxOverride("panel", CreatePanelStyle(new Color("#4ebaff")));
        center.AddChild(outer);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 14);
        outer.AddChild(vbox);

        var header = new Label
        {
            Text = "EXHIBITION MATCH SETUP",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        header.AddThemeFontSizeOverride("font_size", 24);
        header.AddThemeColorOverride("font_color", new Color("#f3f8fc"));
        vbox.AddChild(header);

        var teamsRow = new HBoxContainer();
        teamsRow.AddThemeConstantOverride("separation", 18);
        vbox.AddChild(teamsRow);

        (PanelContainer awayCard, StyleBoxFlat awayStyle, TextureRect awayLogo, Label awayName, Label awayIdentity,
            Button awayControl) = BuildTeamCard("AWAY TEAM", isHome: false);
        teamsRow.AddChild(awayCard);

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
        StyleBoxFlat style = CreatePanelStyle(new Color("#3f5a66"));
        style.BgColor = new Color("#12202ce8");
        var card = new PanelContainer
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            CustomMinimumSize = new Vector2(390, 0)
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
        sideLabel.AddThemeFontSizeOverride("font_size", 13);
        sideLabel.AddThemeColorOverride("font_color", new Color("#8fb4cc"));
        vbox.AddChild(sideLabel);

        var selectorRow = new HBoxContainer();
        selectorRow.AddThemeConstantOverride("separation", 10);
        vbox.AddChild(selectorRow);

        Button prevBtn = CreateMenuButton("<");
        prevBtn.CustomMinimumSize = new Vector2(44, 44);
        prevBtn.Pressed += () => CycleTeam(isHome, -1);
        selectorRow.AddChild(prevBtn);

        var logo = new TextureRect
        {
            CustomMinimumSize = new Vector2(76, 76),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter
        };
        selectorRow.AddChild(logo);

        var nameLabel = new Label
        {
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        };
        nameLabel.AddThemeFontSizeOverride("font_size", 19);
        nameLabel.AddThemeColorOverride("font_color", new Color("#f3f8fc"));
        selectorRow.AddChild(nameLabel);

        Button nextBtn = CreateMenuButton(">");
        nextBtn.CustomMinimumSize = new Vector2(44, 44);
        nextBtn.Pressed += () => CycleTeam(isHome, 1);
        selectorRow.AddChild(nextBtn);

        var identityLabel = new Label
        {
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        identityLabel.AddThemeFontSizeOverride("font_size", 12);
        identityLabel.AddThemeColorOverride("font_color", new Color("#bfd4e3"));
        vbox.AddChild(identityLabel);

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
        CheckButton Shake, CheckButton Routes, CheckButton Badges, CheckButton Reticle, Button CloseBtn)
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

        var card = new PanelContainer { CustomMinimumSize = new Vector2(540, 0) };
        card.AddThemeStyleboxOverride("panel", CreatePanelStyle(new Color("#ffd36e")));
        center.AddChild(card);

        var vbox = new VBoxContainer();
        vbox.AddThemeConstantOverride("separation", 10);
        card.AddChild(vbox);

        var title = new Label
        {
            Text = "CONTROLS, AUDIO & GAMEPLAY FEEL",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        title.AddThemeFontSizeOverride("font_size", 20);
        title.AddThemeColorOverride("font_color", new Color("#f3f8fc"));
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

        vbox.AddChild(new HSeparator());

        var controlsInfo = new Label
        {
            Text =
                "Move: WASD / Left Stick   |   Sprint: Shift / RT / LB   |   Protect Ball: X / RB\n" +
                "Snap / Throw / Tackle: Enter or Space / A   |   Play Art Pullback: Hold Z / LT   |   Target: 1-5 or Q/E   |   Pause: Esc / Start",
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        controlsInfo.AddThemeFontSizeOverride("font_size", 11);
        controlsInfo.AddThemeColorOverride("font_color", new Color("#a8c2d4"));
        vbox.AddChild(controlsInfo);

        Button closeBtn = CreateMenuButton("Done", primary: true);
        closeBtn.Pressed += CloseSettings;
        vbox.AddChild(closeBtn);

        return (center, master, sfx, mute, haptics, shake, routes, badges, reticle, closeBtn);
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

        _awayCardStyle.BorderColor = new Color(away.PrimaryColorHex);
        _awayLogo.Texture = GetTeamLogo(away);
        _awayNameLabel.Text = $"{away.City}\n{away.Name} ({away.Abbreviation})";
        _awayIdentityLabel.Text = FormatCoachingIdentity(away);
        _awayControlButton.Text = _awayControl == ControlMode.Human ? "Control: HUMAN" : "Control: AI";

        _homeCardStyle.BorderColor = new Color(home.PrimaryColorHex);
        _homeLogo.Texture = GetTeamLogo(home);
        _homeNameLabel.Text = $"{home.City}\n{home.Name} ({home.Abbreviation})";
        _homeIdentityLabel.Text = FormatCoachingIdentity(home);
        _homeControlButton.Text = _homeControl == ControlMode.Human ? "Control: HUMAN" : "Control: AI";
    }

    private void RefreshMatchSettings()
    {
        int minutes = QuarterLengthChoicesSeconds[_quarterLengthIndex] / 60;
        _quarterLengthButton.Text = string.Create(CultureInfo.InvariantCulture, $"Quarter Length: {minutes} min");
        _overtimeButton.Text = _overtimeEnabled ? "Overtime: ON" : "Overtime: OFF";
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
    }

    private void UpdateFeel(GameplayFeelConfig updated)
    {
        _feel = updated.Validate();
        FeelConfigChanged?.Invoke(_feel);
    }

    private static string FormatCoachingIdentity(TeamDefinition team)
    {
        CoachingTendencies t = team.Tendencies;
        string style = t.PassRate >= 0.60f ? "Air Raid"
            : t.PassRate <= 0.45f ? "Power Run"
            : t.BlitzRate >= 0.34f ? "Pressure Defense"
            : "Pro-Style Balanced";
        return string.Create(CultureInfo.InvariantCulture,
            $"{style}  ·  Pass {t.PassRate * 100f:0}%  ·  Blitz {t.BlitzRate * 100f:0}%  ·  Tempo {t.Tempo * 100f:0}%");
    }

    private static HSlider AddSliderRow(VBoxContainer parent, string labelText)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        var label = new Label { Text = labelText, CustomMinimumSize = new Vector2(180, 0) };
        label.AddThemeFontSizeOverride("font_size", 14);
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
            Text = labelText,
            FocusMode = Control.FocusModeEnum.All
        };
        toggle.AddThemeFontSizeOverride("font_size", 14);
        parent.AddChild(toggle);
        return toggle;
    }

    internal static StyleBoxFlat CreatePanelStyle(Color borderColor) => new()
    {
        BgColor = new Color("#0e1821e8"),
        BorderColor = borderColor,
        BorderWidthLeft = 2,
        BorderWidthRight = 2,
        BorderWidthTop = 2,
        BorderWidthBottom = 2,
        CornerRadiusTopLeft = 10,
        CornerRadiusTopRight = 10,
        CornerRadiusBottomLeft = 10,
        CornerRadiusBottomRight = 10,
        ContentMarginLeft = 24,
        ContentMarginRight = 24,
        ContentMarginTop = 20,
        ContentMarginBottom = 20
    };

    internal static Button CreateMenuButton(string text, bool primary = false)
    {
        var button = new Button
        {
            Text = text,
            FocusMode = Control.FocusModeEnum.All,
            CustomMinimumSize = new Vector2(0, 40)
        };
        button.AddThemeFontSizeOverride("font_size", 16);
        Color baseBg = primary ? new Color("#1d5f8a") : new Color("#162634");
        Color hoverBg = primary ? new Color("#2677ac") : new Color("#1f3548");
        Color border = primary ? new Color("#64c8ff") : new Color("#385266");
        button.AddThemeStyleboxOverride("normal", ButtonStyle(baseBg, border));
        button.AddThemeStyleboxOverride("hover", ButtonStyle(hoverBg, new Color("#7ed4ff")));
        button.AddThemeStyleboxOverride("focus", ButtonStyle(hoverBg, new Color("#ffd36e"), borderWidth: 2));
        button.AddThemeStyleboxOverride("pressed", ButtonStyle(new Color("#144261"), new Color("#ffd36e")));
        return button;
    }

    private static StyleBoxFlat ButtonStyle(Color bg, Color border, int borderWidth = 1) => new()
    {
        BgColor = bg,
        BorderColor = border,
        BorderWidthLeft = borderWidth,
        BorderWidthRight = borderWidth,
        BorderWidthTop = borderWidth,
        BorderWidthBottom = borderWidth,
        CornerRadiusTopLeft = 6,
        CornerRadiusTopRight = 6,
        CornerRadiusBottomLeft = 6,
        CornerRadiusBottomRight = 6,
        ContentMarginLeft = 14,
        ContentMarginRight = 14,
        ContentMarginTop = 8,
        ContentMarginBottom = 8
    };
}

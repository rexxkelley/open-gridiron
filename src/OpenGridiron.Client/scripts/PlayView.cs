// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Client;

/// <summary>
/// M4/M5 interactive 11v11 presentation. Composes the zero-allocation M3 contact view for actors, ball,
/// contact clips, and context-aware camera, then adds pre-snap turf route previews, glowing controlled-player
/// ring and defensive tackle-range cues, overhead receiver icon badges, procedural event-driven audio and
/// haptics, broadcast HUD with color-coded outcome banner, and the optional All-22 film overlay.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached nodes through the scene tree and reference-counts mesh resources.")]
internal sealed class PlayView
{
    private const int MaximumReceiverBadges = 5;
    private const float ShotgunSnapVisualSeconds = 0.35f;
    private const float FootballRestHeightMeters = 0.11f;
    private static readonly Color OffenseAccent = new("#4ebaff");
    private static readonly Color DefenseAccent = new("#ff9059");
    private static readonly Color TackleNearColor = new("#ffdf5d");
    private static readonly Color TackleReadyColor = new("#ff4d4d");
    private static readonly Color TargetGold = new("#ffd36e");
    private static readonly Color LobColor = new("#7be3ff");
    private static readonly Color TouchColor = new("#ffd36e");
    private static readonly Color BulletColor = new("#ff6f61");

    private readonly ContactView _world;
    private readonly PlayAudio _audio;
    private readonly PlayRoutePreview _routePreview;
    private readonly PlayDefensePreview _defensePreview;
    private readonly PlayProtectionPreview _protectionPreview;
    private readonly double _stepSeconds;
    private PlayOptions _options;
    private DefensiveStrengthState? _defensiveStrength;
    private ContactOptions _syntheticContact;
    private GameplayFeelConfig _feel = GameplayFeelConfig.Default;
    private IReadOnlyDictionary<PlayerId, PlayVisual> _visuals;
    private readonly Dictionary<PlayerId, PracticeMotion> _liveMotions = [];
    private readonly Dictionary<PlayerId, Label3D> _assignmentLabels = [];
    private readonly Label3D _quarterbackLabel;
    private readonly Label3D _passProfileCue;
    private readonly List<(PlayerId Player, Label3D Label)> _receiverBadges = [];
    private readonly Dictionary<Label3D, MeshInstance3D> _receiverBadgePlates = [];
    private readonly Node3D _controlledIndicator;
    private readonly StaminaRing _controlledStamina = new("ControlledStamina");
    private readonly StandardMaterial3D _controlledRingMaterial;
    private readonly StandardMaterial3D _controlledChevronMaterial;
    private readonly MeshInstance3D _targetRing;
    private readonly StandardMaterial3D _targetRingMaterial;
    private readonly Node3D _catchPointMarker;
    private readonly StandardMaterial3D _catchPointMaterial;
    private readonly MeshInstance3D _passLeadOverlay;
    private readonly ImmediateMesh _passLeadMesh = new();
    private readonly StandardMaterial3D _passLeadMaterial;
    private System.Numerics.Vector2 _aimingPassLead;
    private readonly PanelContainer _statusPanel;
    private readonly StyleBoxFlat _statusStyle;
    private readonly Label _status;
    private readonly PanelContainer _bannerPanel;
    private readonly StyleBoxFlat _bannerStyle;
    private readonly Label _banner;
    private readonly Label _page;
    private readonly PanelContainer _sessionPanel;
    private readonly Label _session;
    private readonly PanelContainer _helpPanel;
    private readonly Label _help;
    private readonly MeshInstance3D _filmOverlay;
    private readonly ImmediateMesh _filmMesh = new();
    private readonly Material _leverageBlocker = PracticeField.Material(new Color("#6fd0ff"));
    private readonly Material _leverageDefender = PracticeField.Material(new Color("#ff8d7a"));
    private readonly Material _leverageNeutral = PracticeField.Material(new Color("#d0d7de"));
    private readonly List<string> _playLog = [];
    private readonly List<PlayerId> _eligibleOrder = [];
    private MatchSnapshot _current;
    private PlayFrameState? _frame;
    private PlayDebug _debug;
    private PlayerId _focus = PlayDrill.QuarterbackId;
    private bool _controllingDefense;
    private bool _hasHumanControl = true;
    private bool _inspectingPlayArt;
    private PracticeMotion _focusMotion;
    private double _elapsedSeconds;
    private double _midPlayBannerTimer;
    private string _midPlayBannerText = string.Empty;
    private Color _midPlayBannerBorder = TargetGold;
    private Color _midPlayBannerBg = new("#2b210ee6");
    private bool _assignmentLabelsDirty = true;
    private bool _identityLabelsVisible = true;
    private bool _filmMeshDirty = true;
    private long _filmMeshTick = -1;
    private string _lastStatusText = string.Empty;
    private string _lastHelpText = string.Empty;
    private string _lastSessionText = string.Empty;
    private string _lastPageText = string.Empty;
    private string _lastBannerText = string.Empty;
    private PlayRepResult? _lastBannerResult;
    private bool _lastDefenseAccent;
    private PlayPhase _lastBannerPhase = PlayPhase.PreSnap;
    private long _lastHudTick = -1;
    private bool _lastHudPaused;
    private string _lastHudMessage = string.Empty;
    private PlayFrameState? _lastHudFrame;

    public PlayView(Node3D scene, MatchSnapshot initial, SimulationConfiguration configuration, PlaySetup setup,
        PlayOptions options, Color homeUniform, Color awayUniform)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(initial);
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(options);
        _current = initial;
        _options = options;
        _debug = setup.Debug;
        _stepSeconds = configuration.StepSeconds;
        _syntheticContact = new ContactOptions(ContactDrillKind.CarrierContact, Seed: options.Seed);
        _visuals = PlayVisuals.Build(options);
        var profiles = _visuals.ToDictionary(
            static pair => pair.Key,
            static pair => new ContactPresentationProfile(pair.Value.RoleLabel,
                pair.Value.Physical.HeightMeters, pair.Value.CollisionRadiusMeters, pair.Value.Physical.MassKilograms));
        _world = new ContactView(scene, initial, configuration, _syntheticContact, ContactDebug.Off,
            Array.Empty<ContactBinding>(), homeUniform, awayUniform, profiles, manageHud: false,
            tackling: setup.FeelConfig?.Tackling);
        _world.SetPlayAction(options.Offense);
        _world.SelectDriven(_focus);
        _audio = new PlayAudio(scene);
        _world.TackleImpacted = _audio.OnTackleImpact;
        _routePreview = new PlayRoutePreview(scene);
        _defensePreview = new PlayDefensePreview(scene);
        _protectionPreview = new PlayProtectionPreview(scene);
        _defensiveStrength = DefensiveStrength.Resolve(options);

        // Glowing controlled-player ground ring + directional facing chevron.
        _controlledRingMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(OffenseAccent, 0.88f)
        };
        _controlledChevronMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            AlbedoColor = new Color(OffenseAccent, 0.95f)
        };
        _controlledIndicator = new Node3D { Name = "ControlledIndicator", Visible = false };
        _controlledIndicator.AddChild(new MeshInstance3D
        {
            Name = "ControlledRing",
            Mesh = new TorusMesh { InnerRadius = 0.56f, OuterRadius = 0.68f, Rings = 28, RingSegments = 8 },
            Scale = new Vector3(1f, 0.22f, 1f),
            MaterialOverride = _controlledRingMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        _controlledIndicator.AddChild(new MeshInstance3D
        {
            Name = "ControlledChevron",
            Mesh = BuildFacingChevronMesh(),
            MaterialOverride = _controlledChevronMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        _controlledIndicator.AddChild(_controlledStamina.Root);
        scene.AddChild(_controlledIndicator);

        _targetRingMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(TargetGold, 0.90f)
        };
        _targetRing = new MeshInstance3D
        {
            Name = "ReceiverTarget",
            Mesh = new TorusMesh { InnerRadius = 0.62f, OuterRadius = 0.77f, Rings = 24, RingSegments = 8 },
            Scale = new Vector3(1f, 0.22f, 1f),
            MaterialOverride = _targetRingMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        scene.AddChild(_targetRing);

        // Projected catch-point reticle (aiming pass lead & in-flight aim point) + directional lead vector line.
        _catchPointMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(TouchColor, 0.90f)
        };
        _catchPointMarker = new Node3D { Name = "ProjectedCatchPoint", Visible = false };
        _catchPointMarker.AddChild(new MeshInstance3D
        {
            Name = "CatchPointRing",
            Mesh = new TorusMesh { InnerRadius = 0.42f, OuterRadius = 0.56f, Rings = 28, RingSegments = 8 },
            Scale = new Vector3(1f, 0.22f, 1f),
            MaterialOverride = _catchPointMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        _catchPointMarker.AddChild(new MeshInstance3D
        {
            Name = "CatchPointCenter",
            Mesh = new CylinderMesh { TopRadius = 0.14f, BottomRadius = 0.14f, Height = 0.02f, RadialSegments = 16, Rings = 1 },
            MaterialOverride = _catchPointMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        scene.AddChild(_catchPointMarker);

        _passLeadMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(TouchColor, 0.78f)
        };
        _passLeadOverlay = new MeshInstance3D
        {
            Name = "PassLeadLine",
            Mesh = _passLeadMesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        scene.AddChild(_passLeadOverlay);

        _passProfileCue = new Label3D
        {
            Font = UiTheme.Heading,
            Name = "PassProfileCue",
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            PixelSize = 0.011f,
            FontSize = 36,
            OutlineSize = 9,
            Modulate = TouchColor,
            Visible = false
        };
        scene.AddChild(_passProfileCue);

        foreach (ContactActor actor in _world.Actors.Values)
        {
            var label = new Label3D
            {
                Font = UiTheme.Heading,
                Name = $"AssignmentP{actor.PlayerId.Value}",
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                PixelSize = 0.010f,
                FontSize = 32,
                OutlineSize = 7,
                Modulate = actor.PlayerId.Value <= _options.Offense.Slots.Count
                    ? new Color("#ffe28a")
                    : new Color("#8fd8ff"),
                Position = new Vector3(0, actor.Height + 1.00f, 0),
                Visible = false
            };
            actor.Root.AddChild(label);
            _assignmentLabels.Add(actor.PlayerId, label);
        }

        _quarterbackLabel = new Label3D
        {
            Font = UiTheme.Heading,
            Name = "QuarterbackRead",
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            PixelSize = 0.011f,
            FontSize = 34,
            OutlineSize = 8,
            Modulate = new Color("#fff396"),
            Visible = false
        };
        if (_world.Actors.TryGetValue(PlayDrill.QuarterbackId, out ContactActor? quarterback))
        {
            _quarterbackLabel.Position = new Vector3(0, quarterback.Height + 1.42f, 0);
            quarterback.Root.AddChild(_quarterbackLabel);
        }
        else
        {
            scene.AddChild(_quarterbackLabel);
        }

        _filmOverlay = new MeshInstance3D { Name = "PlayFilmOverlay", Mesh = _filmMesh, Visible = false };
        scene.AddChild(_filmOverlay);

        var hud = new CanvasLayer { Name = "PlayHud" };
        scene.AddChild(hud);

        // Top-left broadcast scorebug-style status bar.
        UiTheme.EnsureInstalled();
        _statusStyle = UiTheme.SidePanel(OffenseAccent, accentWidth: 4);
        _statusStyle.ContentMarginLeft = 14;
        _statusStyle.ContentMarginRight = 16;
        _statusStyle.ContentMarginTop = 9;
        _statusStyle.ContentMarginBottom = 9;
        _statusPanel = new PanelContainer
        {
            Name = "PlayStatusPanel",
            OffsetLeft = 20,
            OffsetTop = 16,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _statusPanel.AddThemeStyleboxOverride("panel", _statusStyle);
        hud.AddChild(_statusPanel);
        _status = new Label { Name = "PlayStatus", Text = string.Empty };
        UiTheme.Style(_status, UiTheme.Heading, 16, UiTheme.TextPrimary);
        _status.AddThemeColorOverride("font_outline_color", new Color("#0c141a"));
        _status.AddThemeConstantOverride("outline_size", 4);
        _statusPanel.AddChild(_status);

        // Centered color-coded outcome / impact banner.
        _bannerStyle = UiTheme.Panel(new Color("#2ea043"), accentWidth: 4, background: UiTheme.SurfaceSolid);
        _bannerStyle.ContentMarginLeft = 26;
        _bannerStyle.ContentMarginRight = 26;
        _bannerStyle.ContentMarginTop = 8;
        _bannerStyle.ContentMarginBottom = 9;
        _bannerPanel = new PanelContainer
        {
            Name = "OutcomeBanner",
            AnchorLeft = 0.5f,
            AnchorRight = 0.5f,
            OffsetLeft = -190,
            OffsetRight = 190,
            OffsetTop = 18,
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _bannerPanel.AddThemeStyleboxOverride("panel", _bannerStyle);
        hud.AddChild(_bannerPanel);
        _banner = new Label
        {
            Name = "OutcomeBannerLabel",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        UiTheme.Style(_banner, UiTheme.Display, 26, UiTheme.TextPrimary, uppercase: true);
        _banner.AddThemeColorOverride("font_outline_color", new Color("#0a1218"));
        _banner.AddThemeConstantOverride("outline_size", 5);
        _bannerPanel.AddChild(_banner);

        _page = AddLabel(hud, "PlayPage", new Vector2(22, 120), 14);

        // Compact top-right pre-snap / result panel sitting cleanly in the open deep-sideline corner so neither the right CB nor right WR is occluded.
        _sessionPanel = new PanelContainer
        {
            Name = "PlaySessionPanel",
            AnchorLeft = 1,
            AnchorRight = 1,
            AnchorTop = 0,
            AnchorBottom = 0,
            OffsetLeft = -274,
            OffsetRight = -16,
            OffsetTop = 14,
            OffsetBottom = 40,
            GrowVertical = Control.GrowDirection.End,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _sessionPanel.AddThemeStyleboxOverride("panel", UiTheme.SidePanel(UiTheme.HairlineStrong, accentWidth: 2));
        hud.AddChild(_sessionPanel);
        _session = new Label { Name = "PlaySession" };
        UiTheme.Style(_session, UiTheme.Label, 10, UiTheme.TextSecondary);
        _session.AddThemeConstantOverride("line_spacing", -2);
        _session.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _sessionPanel.AddChild(_session);

        // Sleek bottom-left controls strip pill.
        _helpPanel = new PanelContainer
        {
            Name = "PlayHelpPanel",
            AnchorTop = 1,
            AnchorBottom = 1,
            OffsetLeft = 20,
            OffsetTop = -44,
            OffsetBottom = -12,
            MouseFilter = Control.MouseFilterEnum.Ignore
        };
        _helpPanel.AddThemeStyleboxOverride("panel", UiTheme.Tile(UiTheme.Surface, UiTheme.Hairline, borderWidth: 1, margin: 8));
        hud.AddChild(_helpPanel);
        _help = new Label { Name = "PlayHelp", Text = string.Empty };
        UiTheme.Style(_help, UiTheme.Label, 11, UiTheme.TextSecondary, uppercase: true);
        _helpPanel.AddChild(_help);

        RebuildReceiverBadges(initial);
        Reset(initial);
    }

    public Basis CameraBasis => _world.CameraBasis;
    internal CameraInputFrame CameraInputFrame => _world.CameraInputFrame;
    internal Camera3D Camera => _world.Camera;
    public int ActorCount => _world.Actors.Count;
    public int AssignmentLabelCount => _assignmentLabels.Count;
    public bool HasAssignmentLabels => _assignmentLabels.Count == _world.Actors.Count && _assignmentLabels.Count == 22;
    public bool LabelsVisible => _assignmentLabels.Values.All(label => label.Visible) && _quarterbackLabel.Visible;
    public bool FilmVisible => _debug is PlayDebug.Film or PlayDebug.All;

    /// <summary>Set for clock plays (kneel, spike), which have no receiver target: hides badges and the target ring.</summary>
    public bool SuppressPassPrompts { get; set; }

    /// <summary>Players on their marks during a break take their stance before the rest arrive (null clears).</summary>
    public void SetPlayersOnMarks(IReadOnlySet<PlayerId>? players) => _world.SetPlayersOnMarks(players);
    public bool FilmOverlayVisible => _filmOverlay.Visible;
    public bool PageVisible => _page.Visible;
    public string StatusText => _status.Text;
    public string PageText => _page.Text;
    public IReadOnlyList<string> PlayLog => _playLog;
    public string QuarterbackReadText => _quarterbackLabel.Text;
    public PlayerId FocusPlayer => _focus;
    internal bool ControlledRingVisible => _controlledIndicator.Visible;
    internal float ControlledStaminaShown => _controlledStamina.Shown;
    public ContactCameraMode CameraMode => _world.CameraMode;
    internal float PlayArtPullbackBlend => _world.PlayCameraRig.PullbackBlend;
    internal bool PassTrackingActive => _world.PlayCameraRig.PassTrackingActive;
    internal int CameraEffectiveDirectionSign => _world.PlayCameraRig.EffectiveDirectionSign;
    internal bool TurnoverSwingActive => _world.PlayCameraRig.TurnoverSwingActive;
    internal int TurnoverTransitionCount => _world.PlayCameraRig.TurnoverTransitionCount;
    public PlayDebug DebugMode => _debug;
    public int ContactRigCount => _world.ContactRigCount;
    public int UnboundClipCount => _world.UnboundClipCount;
    public bool HasBallAsset => _world.HasBallAsset;
    public Vector3 BallVisualPosition => _world.Ball.Root.GlobalPosition;

    public bool BallVisible => _world.Ball.Visible;

    public bool BallHeld => _world.Ball.Held;

    /// <summary>Draws the between-play ball free at a world point (presentation only).</summary>
    public void PlaceDeadBall(Vector3 position) => _world.Ball.PlaceDead(position);
    internal PlayerHands? HandsForCheck(PlayerId player) => _world.Actors.GetValueOrDefault(player)?.Hands;
    public bool ShotgunSnapFlightActive => _world.Ball.SnapFlightActive;
    public int VisibleReceiverBadgeCount => _receiverBadges.Count(static badge => badge.Label.Visible);
    public bool CatchPointCueVisible => _catchPointMarker.Visible;
    public Vector3 CatchPointCuePosition => _catchPointMarker.Position;
    public bool PassProfileCueVisible => _passProfileCue.Visible;
    public string PassProfileCueText => _passProfileCue.Text;
    public string SessionText => _session.Text;
    public PlayFrameState? Frame => _frame;

    public void SetAimingPassLead(System.Numerics.Vector2 leadMeters) => _aimingPassLead = leadMeters;

    public string AssignmentLabelText(PlayerId player) =>
        _assignmentLabels.TryGetValue(player, out Label3D? label) ? label.Text : string.Empty;

    internal bool OffenseRoutePreviewVisible => _routePreview.Visible;
    internal bool DefenseArtVisible => _defensePreview.Visible;
    internal int DefenseArtZoneCount => _defensePreview.ZoneCount;
    internal int DefenseArtManCount => _defensePreview.ManCount;
    internal int DefenseArtPressureCount => _defensePreview.PressureCount;
    internal string DefenseArtBannerText => _defensePreview.BannerText;
    internal string DefenseArtCoverageFamily => _defensePreview.CoverageFamily;
    internal string DefenseArtCoverageKey => _defensePreview.CoverageKey;
    internal IReadOnlyList<DefenseZoneArt> DefenseArtZones => _defensePreview.Zones;
    internal IReadOnlyList<DefenseManArt> DefenseArtMan => _defensePreview.Man;
    internal bool OffenseAssignmentArtVisible => _routePreview.Visible;
    internal IReadOnlyList<OffenseArtRow> OffenseArtRows => _routePreview.Rows;
    internal int OffenseArtLabelCount => _routePreview.VisibleLabelCount;
    internal int OffenseArtIconCount => _routePreview.IconCount;
    internal int OffenseArtBranchCount => _routePreview.BranchCount;
    internal int OffenseArtMotionTraceCount => _routePreview.MotionCount;
    internal int DefenseArtLabelCount => _defensePreview.VisibleLabelCount;
    internal bool ProtectionArtVisible => _protectionPreview.Visible;
    internal bool ProtectionBannerVisible => _protectionPreview.BannerVisible;
    internal bool ProtectionMikeLabelVisible => _protectionPreview.MikeLabelVisible;
    internal bool ProtectionMikeRingVisible => _protectionPreview.MikeRingVisible;
    internal string ProtectionBannerText => _protectionPreview.BannerText;
    internal string ProtectionMikeLabelText => _protectionPreview.MikeLabelText;
    internal PlayerId? ProtectionMike => _protectionPreview.Mike;
    internal int ProtectionBoxTotal => _protectionPreview.BoxTotal;
    internal int ProtectionBoxLeft => _protectionPreview.BoxLeft;
    internal int ProtectionBoxRight => _protectionPreview.BoxRight;
    internal int ProtectionBoxMiddle => _protectionPreview.BoxMiddle;
    internal int ProtectionProtectors => _protectionPreview.Protectors;
    internal int ProtectionRunBlockers => _protectionPreview.RunBlockers;
    internal int ProtectionRunBlockersRunSide => _protectionPreview.RunBlockersRunSide;
    internal string ProtectionRunSide => _protectionPreview.RunSide;
    internal string ProtectionFront => _protectionPreview.Front;
    internal IReadOnlyDictionary<PlayerId, ContactActor> ActorsForCheck => _world.Actors;
    internal bool? GamepadReceiverPrompts { get; set; }

    internal IReadOnlyList<PlayerId> ReceiverBadgePlayers =>
        [.. _receiverBadges.Select(static badge => badge.Player)];

    internal string ReceiverBadgeText(PlayerId player)
    {
        foreach ((PlayerId badgePlayer, Label3D label) in _receiverBadges)
        {
            if (badgePlayer == player)
            {
                return label.Text;
            }
        }

        return string.Empty;
    }

    /// <summary>
    /// Binds the authoritative strength state published with an exhibition play. Practice derives it from
    /// <see cref="_options"/>; exhibition passes the committed state so a pre-snap flip updates the art immediately.
    /// </summary>
    public void SetDefensiveStrength(DefensiveStrengthState? strength)
    {
        if (Equals(_defensiveStrength, strength))
        {
            return;
        }

        _defensiveStrength = strength;
        UpdatePlayArtVisibility();
    }

    public void ApplyFeelConfig(GameplayFeelConfig feel)
    {
        ArgumentNullException.ThrowIfNull(feel);
        _feel = feel;
        _audio.ApplySettings(new PlayAudioSettings(
            feel.MasterVolume, feel.SfxVolume, feel.Muted, feel.HapticsEnabled, feel.HapticsIntensity));
        _world.SetBallLandingReticleVisible(feel.ShowBallLandingReticle);
        UpdatePlayArtVisibility();
    }

    public void SetHumanControl(bool hasHumanControl)
    {
        if (_hasHumanControl == hasHumanControl)
        {
            return;
        }

        _hasHumanControl = hasHumanControl;
        UpdatePlayArtVisibility();
    }

    /// <summary>
    /// Shows or hides every floating identity label (player names, receiver badges, pass cue). Cutaway cameras
    /// hide them because the labels render large and blurred above the stands. Presentation only.
    /// </summary>
    public void SetIdentityLabelsVisible(bool visible)
    {
        _identityLabelsVisible = visible;
        foreach (ContactActor actor in _world.Actors.Values)
        {
            actor.SetIdentitySuppressed(!visible);
        }
    }

    internal bool IdentityLabelsVisible => _identityLabelsVisible;

    public void SetPlayArtInspect(bool inspecting)
    {
        if (_inspectingPlayArt == inspecting)
        {
            return;
        }

        _inspectingPlayArt = inspecting;
        UpdatePlayArtVisibility();
    }

    /// <summary>
    /// Shows the human's own unit pre-snap: offensive routes while controlling the offense, defensive zone/man/
    /// pressure art while controlling the defense. The opponent's hidden assignments are never drawn.
    /// </summary>
    private void UpdatePlayArtVisibility()
    {
        bool preSnap = (_frame?.Phase ?? PlayPhase.PreSnap) == PlayPhase.PreSnap;
        bool show = preSnap && _hasHumanControl && (_feel.ShowPreSnapRoutes || _inspectingPlayArt);
        bool showRoutes = show && !_controllingDefense && _current.Intelligence is not null;
        bool showDefense = show && _controllingDefense && _current.Intelligence is not null &&
            _defensiveStrength is not null;

        if (showRoutes)
        {
            _routePreview.Rebuild(_options, _frame?.SelectedTarget, _current, _inspectingPlayArt);
            _protectionPreview.Rebuild(_options, _current, ActorIdentity, _inspectingPlayArt);
        }

        _routePreview.SetVisible(showRoutes);
        _protectionPreview.SetVisible(showRoutes);

        if (showDefense)
        {
            _defensePreview.Rebuild(_options, _defensiveStrength, _current, _inspectingPlayArt);
        }

        _defensePreview.SetVisible(showDefense);
    }

    private ActorRosterIdentity? ActorIdentity(PlayerId player) =>
        _world.Actors.TryGetValue(player, out ContactActor? actor) ? actor.RosterIdentity : null;

    public void OnSnapAudio() => _audio.OnSnap();

    public void OnUiSound(PlayUiSound kind) => _audio.OnUiClick(kind);

    public void OnThirdDownCrowdBuild(bool active, float intensity = 0.75f) =>
        _audio.OnThirdDownCrowdBuild(active, intensity);

    /// <summary>Updates manual control focus and smoothly glides the camera without jarring teleports.</summary>
    public void SetManualControl(PlayerId controlledPlayer, bool controllingDefense, bool smoothCamera = true)
    {
        bool changed = _focus != controlledPlayer || _controllingDefense != controllingDefense;
        _focus = controlledPlayer;
        _controllingDefense = controllingDefense;
        _world.SelectDriven(_focus);
        if (changed && _world.CameraMode == ContactCameraMode.Follow)
        {
            _world.FollowCamera(snap: !smoothCamera);
        }

        if (changed)
        {
            UpdatePlayArtVisibility();
        }
    }

    /// <summary>M5 selection changes swap the playbook pair before tick zero is rebuilt.</summary>
    public void SetOptions(PlayOptions options, MatchSnapshot? alignment = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _world.SetPlayAction(options.Offense);
        _syntheticContact = new ContactOptions(ContactDrillKind.CarrierContact, Seed: options.Seed);
        _visuals = PlayVisuals.Build(options);
        _defensiveStrength = DefensiveStrength.Resolve(options);
        RebuildReceiverBadges(alignment);
        _assignmentLabelsDirty = true;
        UpdatePlayArtVisibility();
        if (FilmVisible)
        {
            UpdateAssignmentLabels();
        }
    }

    public void SetFrame(PlayFrameState? frame)
    {
        if (ReferenceEquals(_frame, frame) || (_frame is not null && _frame == frame))
        {
            return;
        }

        _frame = frame;
        string panel = frame is null ? string.Empty : PlayHudText.Panel(frame);
        if (_lastSessionText != panel)
        {
            _lastSessionText = panel;
            _session.Text = panel;
        }

        bool showPanel = panel.Length > 0;
        if (_sessionPanel.Visible != showPanel)
        {
            _sessionPanel.Visible = showPanel;
        }

        if ((_feel.ShowPreSnapRoutes || _inspectingPlayArt) && frame?.Phase == PlayPhase.PreSnap)
        {
            UpdatePlayArtVisibility();
        }
        else
        {
            _routePreview.SetVisible(false);
            _defensePreview.SetVisible(false);
            _protectionPreview.SetVisible(false);
        }
    }

    /// <summary>After the whistle the after-play choreography, not committed contact facts, drives the actors.</summary>
    public void ReleaseContactForAfterPlay() => _world.ReleaseContactForAfterPlay();

    /// <summary>Starts a downed player's after-the-whistle rise (presentation only).</summary>
    public void BeginGetUp(PlayerId player, float playbackScale) => _world.BeginGetUp(player, playbackScale);

    /// <param name="keepStandingAnimation">Standing actors keep their current animation, so an after-play walk can
    /// flow into the huddle jog without a pose pop; downed actors are still reset upright.</param>
    public void Reset(MatchSnapshot initial, bool keepStandingAnimation = false)
    {
        _current = initial;
        _world.Reset(initial, _syntheticContact, Array.Empty<ContactBinding>(), keepStandingAnimation);
        _focus = PlayDrill.QuarterbackId;
        _controllingDefense = false;
        _inspectingPlayArt = false;
        _focusMotion = default;
        _midPlayBannerTimer = 0;
        _midPlayBannerText = string.Empty;
        _aimingPassLead = default;
        _catchPointMarker.Visible = false;
        _passLeadMesh.ClearSurfaces();
        _passLeadOverlay.Visible = false;
        _passProfileCue.Visible = false;
        _world.SelectDriven(_focus);
        _playLog.Clear();
        _filmMesh.ClearSurfaces();
        _filmOverlay.Visible = false;
        _filmMeshDirty = true;
        _filmMeshTick = -1;
        _assignmentLabelsDirty = true;
        _lastHudTick = -1;
        _audio.StopAll();
        _audio.ResetPlayState();
        if (FilmVisible)
        {
            UpdateAssignmentLabels();
        }

        _routePreview.Rebuild(_options, _frame?.SelectedTarget, _current, _inspectingPlayArt);
        UpdatePlayArtVisibility();
        UpdateFilmState();
    }

    public void BindLiveKick(MatchSnapshot players)
    {
        ArgumentNullException.ThrowIfNull(players);
        if (players.Players.Count != _world.Actors.Count)
        {
            throw new InvalidOperationException("The live kick roster must preserve the presentation actor count.");
        }

        _current = players;
        _world.Reset(players, _syntheticContact, Array.Empty<ContactBinding>());
        _world.Ball.Reset();
        _world.SelectDriven(_focus);
        _focusMotion = default;
        _aimingPassLead = default;
        _catchPointMarker.Visible = false;
        _passLeadMesh.ClearSurfaces();
        _passLeadOverlay.Visible = false;
        _passProfileCue.Visible = false;
        _routePreview.SetVisible(false);
        _defensePreview.SetVisible(false);
        _protectionPreview.SetVisible(false);
        _lastHudTick = -1;
        _assignmentLabelsDirty = true;
        _filmMeshDirty = true;
    }

    /// <summary>
    /// Commits one authoritative live kick tick into the existing 22 presentation actors. This adapts
    /// poses, locomotion and committed contact; it creates no runner and decides no catch, tackle or possession fact.
    /// The passing ball is hidden because the special-teams view owns the committed kick ball.
    /// </summary>
    public void CommitLiveKick(KickLiveSnapshot current, KickLiveSnapshot previous)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(previous);
        _current = current.Players;
        _world.Ball.Reset();
        _liveMotions.Clear();
        IReadOnlyList<PlayerSnapshot> currentPlayers = current.Players.Players;
        IReadOnlyList<PlayerSnapshot> previousPlayers = previous.Players.Players;
        PlayerId? carrier = null;
        for (int index = 0; index < currentPlayers.Count; index++)
        {
            PlayerSnapshot pose = currentPlayers[index];
            if (pose.EntityId == current.Ball.Carrier)
            {
                carrier = pose.PlayerId;
            }
            PlayerSnapshot from = index < previousPlayers.Count && previousPlayers[index].PlayerId == pose.PlayerId
                ? previousPlayers[index]
                : pose;
            PlayerPhysicalProperties physical = _visuals.TryGetValue(pose.PlayerId, out PlayVisual? visual)
                ? visual.Physical
                : LocomotionProfiles.WideReceiver;
            _liveMotions[pose.PlayerId] = PracticeMotion.From(from, pose, _stepSeconds, physical);
        }

        _world.ApplyPoses(previous.Players, current.Players, 1f);
        _world.CommitLive(previous.Players, current.Players, carrier, _liveMotions);
        if (carrier is { } receiver && current.Phase == KickLivePhase.Return && previous.Ball.Carrier is null &&
            previous.Ball.PositionMeters.Z < 0.55f)
        {
            // A scoop still needs the low full-body pose. A kick caught higher up uses the two-hand gather while
            // the current moving or standing leg pose continues.
            _world.Actors.GetValueOrDefault(receiver)?.PlayCatch(previous.Ball.PositionMeters.Z, CatchKind.Low);
        }

        UpdateMotion(_liveMotions, paused: false, snap: false);
        _routePreview.SetVisible(false);
        _defensePreview.SetVisible(false);
        _protectionPreview.SetVisible(false);
        _assignmentLabelsDirty = true;
        _filmMeshDirty = true;
    }

    public void Commit(StepResult result, MatchSnapshot previous,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions)
    {
        _world.Commit(result, previous, motions, _frame?.ProtectBallHeld == true ? _focus : null);
        _audio.OnCommit(result, previous, _focus);
        foreach (SimulationEvent fact in result.Events)
        {
            AddLogEvent(fact);
            if (fact.Kind == SimulationEventKind.TackleBroken)
            {
                _midPlayBannerText = "BROKEN TACKLE!";
                _midPlayBannerBorder = TargetGold;
                _midPlayBannerBg = new Color("#2b210ee6");
                _midPlayBannerTimer = 1.15;
            }
            else if (fact.Kind == SimulationEventKind.FumbleForced)
            {
                _midPlayBannerText = "FUMBLE!";
                _midPlayBannerBorder = new Color("#ff6b6b");
                _midPlayBannerBg = new Color("#2c1215e6");
                _midPlayBannerTimer = 1.15;
            }
        }

        _current = result.Snapshot;
        if (motions.TryGetValue(_focus, out PracticeMotion motion))
        {
            _focusMotion = motion;
        }

        _assignmentLabelsDirty = true;
        _filmMeshDirty = true;
        if (FilmVisible)
        {
            UpdateAssignmentLabels();
        }
    }

    public void Present(MatchSnapshot previous, MatchSnapshot current, float alpha,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions, bool paused, CommandRejection rejection,
        string message, PlayerId? protectPlayer = null, bool hasHumanControl = true)
    {
        _current = current;
        _hasHumanControl = hasHumanControl;
        _world.SetDebug(ContactDebugFor(_debug));
        bool playingDefense = _controllingDefense;
        PlayerId drivenActor = _focus;
        if (!playingDefense && _options.ScriptedQuarterback && _focus == PlayDrill.QuarterbackId && current.Passing is { } passing)
        {
            drivenActor = passing.Ball.Owner ?? (passing.Ball.Phase == BallPhase.InFlight
                ? passing.Diagnostics.Target : null) ?? _focus;
        }

        UpdateShotgunSnapVisual(current, alpha);
        PlayerId? identityTarget = _feel.ShowReceiverBadges && !FilmVisible
            ? null
            : _frame?.SelectedTarget;
        bool showMatchup = _feel.ShowBlockMatchupMarker && hasHumanControl &&
            (playingDefense || !_options.ScriptedQuarterback) && (_frame?.Phase ?? PlayPhase.Live) == PlayPhase.Live;
        _world.Present(previous, current, alpha, motions, paused, drivenActor, identityTarget, protectPlayer,
            rejection, message, default, showMatchup);

        UpdatePlayArtVisibility();

        UpdateCameraContext(current, playingDefense);
        UpdateIndicators(current, playingDefense);
        UpdateFilmState();
        UpdateHud(current, paused, message);
    }

    public void SettleStances() => _world.SettleStances();

    public void UpdateMotion(IReadOnlyDictionary<PlayerId, PracticeMotion> motions, bool paused, bool snap)
    {
        _world.UpdateMotion(motions, paused, snap);
        if (motions.TryGetValue(_focus, out PracticeMotion motion))
        {
            _focusMotion = motion;
        }
    }

    public void SetPaused(bool paused) => _world.SetPaused(paused);

    public void TrackCamera(double seconds, float distance, float pitchDegrees, bool paused)
    {
        double clamped = double.IsFinite(seconds) && seconds > 0 ? Math.Min(seconds, 0.1) : 0;
        if (!paused)
        {
            _elapsedSeconds += clamped;
            if (_midPlayBannerTimer > 0)
            {
                _midPlayBannerTimer = Math.Max(0, _midPlayBannerTimer - clamped);
            }
        }

        bool live = (_frame?.Phase ?? PlayPhase.Live) == PlayPhase.Live;
        _audio.UpdateFootsteps(clamped, _focusMotion, live, paused);
        _world.TrackCamera(seconds, distance, pitchDegrees, paused);
    }

    public void CycleCamera() => _world.CycleCamera();

    public void ToggleModel() => _world.ToggleModel();

    public void SetDebug(PlayDebug debug)
    {
        if (_debug == debug)
        {
            return;
        }

        _debug = debug;
        _filmMeshDirty = true;
        _lastHudTick = -1;
        if (FilmVisible)
        {
            UpdateAssignmentLabels();
        }
    }

    public void CycleDebug() => SetDebug(PlayOptionsParser.NextDebug(_debug));

    /// <summary>
    /// Tab focus cycle for scripted film mode (QB -> carrier -> defender) and legacy callers.
    /// </summary>
    public PlayerId FocusNext()
    {
        int offenseCount = _options.Offense.Slots.Count;
        if (!_options.ScriptedQuarterback)
        {
            _focus = _focus.Value > offenseCount ? PlayDrill.QuarterbackId : NearestDefender(offenseCount);
            _controllingDefense = _focus.Value > offenseCount;
            _world.SelectDriven(_focus);
            _world.FollowCamera(snap: false);
            return _focus;
        }

        var candidates = new List<PlayerId> { PlayDrill.QuarterbackId };
        PlayerId? owner = _current.Passing?.Ball.Owner;
        if (owner is { } carrier && carrier != PlayDrill.QuarterbackId && carrier.Value <= offenseCount)
        {
            candidates.Add(carrier);
        }

        PlayerId defender = owner is { } defensiveOwner && defensiveOwner.Value > offenseCount
            ? defensiveOwner
            : new PlayerId(offenseCount + 1);
        if (!candidates.Contains(defender))
        {
            candidates.Add(defender);
        }

        int index = candidates.FindIndex(player => player == _focus);
        _focus = candidates[(index + 1) % candidates.Count];
        _world.SelectDriven(_focus);
        return _focus;
    }

    public string FocusLabel => PlayHudText.Focus(_focus, _options);

    /// <summary>
    /// Presentation-only shotgun snap. At PreSnap the ball waits on the center's snap spot; for the first
    /// <see cref="ShotgunSnapVisualSeconds"/> of Live it travels back to the quarterback's hands. The
    /// authoritative snapshots stay untouched, so replay hashes and possession facts are unchanged.
    /// </summary>
    private void UpdateShotgunSnapVisual(MatchSnapshot current, float alpha)
    {
        PlayPhase phase = _frame?.Phase ?? PlayPhase.Result;
        if (!_options.Offense.Shotgun || phase is not (PlayPhase.PreSnap or PlayPhase.Live) ||
            !TryGetShotgunSnapPoints(current, out Vector3 snapSpot, out Vector3 quarterbackHand))
        {
            _world.Ball.ClearSnapFlight();
            return;
        }

        if (phase == PlayPhase.PreSnap)
        {
            _world.Ball.SetSnapFlight(snapSpot, snapSpot, 0);
            return;
        }

        float elapsedSeconds = (Math.Max(0, current.Tick.Value) - 1 + Mathf.Clamp(alpha, 0, 1)) *
            (float)_stepSeconds;
        float progress = Mathf.Clamp(elapsedSeconds / ShotgunSnapVisualSeconds, 0, 1);
        if (progress >= 1)
        {
            _world.Ball.ClearSnapFlight();
            return;
        }

        _world.Ball.SetSnapFlight(snapSpot, quarterbackHand, progress);
    }

    private bool TryGetShotgunSnapPoints(MatchSnapshot current, out Vector3 snapSpot, out Vector3 quarterbackHand)
    {
        snapSpot = default;
        quarterbackHand = default;
        PlaySlot? centerSlot = _options.Offense.Slots.FirstOrDefault(
            static slot => slot.Role == PositionRole.Center);
        if (centerSlot is null ||
            !_world.Actors.TryGetValue(new PlayerId(centerSlot.Slot + 1), out ContactActor? center) ||
            !_world.Actors.TryGetValue(PlayDrill.QuarterbackId, out ContactActor? quarterback))
        {
            return false;
        }

        snapSpot = new Vector3(center.Root.Position.X, FootballRestHeightMeters, center.Root.Position.Z);
        if (quarterback.Hands is { } hands)
        {
            quarterbackHand = hands.HeldBallPose().Origin;
            return true;
        }

        for (int index = 0; index < current.Players.Count; index++)
        {
            if (current.Players[index].PlayerId == PlayDrill.QuarterbackId)
            {
                quarterbackHand = AuthoredHand(current.Players[index], quarterback.Height);
                return true;
            }
        }

        return false;
    }

    // Mirrors Possession.Hand in the simulation: slightly forward/right and at 58% of body height.
    private static Vector3 AuthoredHand(PlayerSnapshot player, float heightMeters)
    {
        float heading = (float)player.HeadingRadians;
        var forward = new System.Numerics.Vector3(MathF.Cos(heading), MathF.Sin(heading), 0);
        var right = new System.Numerics.Vector3(forward.Y, -forward.X, 0);
        System.Numerics.Vector3 hand = player.PositionMeters +
            forward * 0.20f + right * 0.16f + new System.Numerics.Vector3(0, 0, heightMeters * 0.58f);
        return PracticeField.Point(hand);
    }

    internal void UpdateCameraContext(MatchSnapshot current, bool playingDefense, bool? preSnap = null)
    {
        PassingSnapshot? passing = current.Passing;
        BallSnapshot? ball = passing?.Ball;
        Vector3 ballPos = _world.Ball.Visible
            ? _world.Ball.Root.Position
            : ball is { } b ? PracticeField.Point(b.PositionMeters) : Vector3.Zero;
        PlayerId? passTargetId = passing?.Diagnostics.Target ?? _frame?.SelectedTarget;
        Vector3? passTargetPos = passTargetId is { } tid && _world.Actors.TryGetValue(tid, out ContactActor? targetActor)
            ? targetActor.Root.Position
            : null;
        Vector3? passLandingPos = passing is { } p &&
            (p.Ball.Phase == BallPhase.InFlight || p.Diagnostics.Outcome != PassOutcome.None) &&
            PassingVisualMath.IsFinite(p.Diagnostics.PredictedLandingMeters)
            ? PracticeField.Point(p.Diagnostics.PredictedLandingMeters)
            : null;
        PlayPhase phase = _frame?.Phase ?? (current.Tick.Value == 0 ? PlayPhase.PreSnap : PlayPhase.Live);
        bool isPreSnap = preSnap ?? phase == PlayPhase.PreSnap;
        bool isDeadBall = !isPreSnap && (phase is PlayPhase.Result or PlayPhase.Summary ||
            current.Contact?.Diagnostics?.RepState == ContactRepState.Ended ||
            ball is { Phase: BallPhase.Dead or BallPhase.Grounded });
        bool ballOwnerIsDefense = ball?.Owner is { } ballOwner && IsDefensePlayer(current, ballOwner);
        _world.SetPlayCameraContext(new PlayCameraContext(
            IsPreSnap: isPreSnap,
            PlayingDefense: playingDefense,
            ControlledPlayer: _focus,
            BallOwner: ball?.Owner,
            BallPhase: ball?.Phase ?? BallPhase.Possessed,
            BallPosition: ballPos,
            PassTargetPosition: passTargetPos,
            PreSnapDistance: _feel.PreSnapDistanceMeters,
            PreSnapPitch: _feel.PreSnapPitchDegrees,
            SmoothingHz: _feel.CameraSmoothingHz,
            ShakeEnabled: _feel.CameraShakeEnabled,
            ShakeIntensity: _feel.CameraShakeIntensity,
            LineOfScrimmageX: _options.LineOfScrimmageXMeters,
            AttackSign: _options.AttackSign,
            IsDeadBall: isDeadBall,
            InspectingPlayArt: isPreSnap && _inspectingPlayArt,
            PassOutcome: passing?.Diagnostics.Outcome ?? PassOutcome.None,
            PassLandingPosition: passLandingPos,
            PlayArtPullbackDistance: _feel.PlayArtPullbackDistanceMeters,
            PlayArtPullbackPitch: _feel.PlayArtPullbackPitchDegrees,
            BallOwnerIsDefense: ballOwnerIsDefense));
    }

    private bool IsDefensePlayer(MatchSnapshot snapshot, PlayerId playerId)
    {
        int index = playerId.Value - 1;
        if (index >= 0 && index < snapshot.Players.Count && snapshot.Players[index].PlayerId == playerId)
        {
            return snapshot.Players[index].TeamId.Value == 2;
        }

        for (int i = 0; i < snapshot.Players.Count; i++)
        {
            if (snapshot.Players[i].PlayerId == playerId)
            {
                return snapshot.Players[i].TeamId.Value == 2;
            }
        }

        return playerId.Value > _options.Offense.Slots.Count;
    }

    private void UpdateIndicators(MatchSnapshot current, bool playingDefense)
    {
        PlayPhase phase = _frame?.Phase ?? (current.Contact?.Diagnostics?.RepState == ContactRepState.Ended
            ? PlayPhase.Result
            : PlayPhase.Live);
        BallSnapshot? ball = current.Passing?.Ball;

        // 1. Controlled-player ground ring + directional chevron + defensive tackle-range cue.
        if (_world.Actors.TryGetValue(_focus, out ContactActor? focusActor))
        {
            _controlledIndicator.Position = focusActor.Root.Position + Vector3.Up * 0.036f;
            _controlledIndicator.Rotation = focusActor.Root.Rotation;
            Color ringColor = playingDefense ? DefenseAccent : OffenseAccent;
            float ringScale = 1f;
            if (playingDefense && phase == PlayPhase.Live &&
                ball is { Phase: BallPhase.Possessed or BallPhase.Preparing, Owner: { } owner } &&
                owner.Value <= _options.Offense.Slots.Count &&
                _world.Actors.TryGetValue(owner, out ContactActor? carrierActor))
            {
                Vector3 delta = carrierActor.Root.Position - focusActor.Root.Position;
                float planarDist = Mathf.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
                float tackleReach = focusActor.CollisionRadius + carrierActor.CollisionRadius + 1.05f;
                if (planarDist <= tackleReach * 1.08f)
                {
                    ringColor = TackleReadyColor;
                    ringScale = 1.12f;
                }
                else if (planarDist <= tackleReach * 1.85f)
                {
                    ringColor = TackleNearColor;
                    ringScale = 1.05f;
                }
            }

            float pulse = 0.84f + 0.12f * Mathf.Sin((float)_elapsedSeconds * 5.5f);
            _controlledRingMaterial.AlbedoColor = new Color(ringColor, pulse);
            _controlledChevronMaterial.AlbedoColor = new Color(ringColor, 0.96f);
            _controlledIndicator.Scale = Vector3.One * ringScale;
            _controlledStamina.SetStamina(focusActor.Stamina);
            _controlledIndicator.Visible = true;
        }
        else
        {
            _controlledIndicator.Visible = false;
        }

        ForwardPassState passEligibility = ForwardPassEligibility.Evaluate(_options, current);
        bool canPassLive = phase == PlayPhase.Live && passEligibility.CanThrowForwardPass;
        bool preSnapEligible = phase == PlayPhase.PreSnap && _eligibleOrder.Count > 0;
        bool showPassPrompts = _hasHumanControl && !playingDefense && !SuppressPassPrompts && (preSnapEligible || canPassLive);

        // Determine active throw profile color (for aiming/charging/preparing/in-flight cues).
        PassStyle activeStyle = ResolveActivePassStyle(current);
        Color styleColor = ProfileColor(activeStyle);
        bool chargingThrow = canPassLive && _frame is { ThrowChargeFraction: > 0.01f };

        // 2. Selected receiver ground ring (only while forward-pass eligible or pre-snap).
        if (showPassPrompts && _frame?.SelectedTarget is { } target && _world.Actors.TryGetValue(target, out ContactActor? receiver))
        {
            float pulseScale = 1.0f + 0.05f * Mathf.Sin((float)_elapsedSeconds * 6.0f);
            _targetRing.Position = receiver.Root.Position + Vector3.Up * 0.055f;
            _targetRing.Scale = new Vector3(pulseScale, 0.22f, pulseScale);
            _targetRingMaterial.AlbedoColor = new Color(chargingThrow ? styleColor : TargetGold, 0.90f);
            _targetRing.Visible = true;
        }
        else
        {
            _targetRing.Visible = false;
        }

        // 3. Authoritative receiver icon badges: driven directly by ForwardPassEligibility.
        // Clears immediately when QB crosses LOS (in either direction), throws, hands off, or becomes a runner.
        bool showBadges = _identityLabelsVisible && _feel.ShowReceiverBadges && !FilmVisible && showPassPrompts;
        bool gamepadConnected = GamepadReceiverPrompts ?? PracticeInput.IsJoypadConnected;
        PlayerId? selected = _frame?.SelectedTarget;
        for (int index = 0; index < _receiverBadges.Count; index++)
        {
            (PlayerId player, Label3D badge) = _receiverBadges[index];
            if (badge.Visible != showBadges)
            {
                badge.Visible = showBadges;
            }

            string binding = PlayControls.ReceiverBadgeLabel(index, gamepadConnected);
            string labelText = phase == PlayPhase.PreSnap
                ? PlayOffenseArt.BadgeText(_options, player, binding, ActorIdentity(player))
                : binding;
            if (badge.Text != labelText)
            {
                badge.Text = labelText;
            }

            if (showBadges)
            {
                bool isSelected = selected == player;
                badge.Modulate = isSelected ? (chargingThrow ? styleColor : TargetGold) : new Color("#e8f4ff");
                badge.FontSize = phase == PlayPhase.PreSnap
                    ? isSelected ? 38 : 34
                    : isSelected ? 44 : 38;
                ContactActor actor = _world.Actors[player];
                bool nearMiddle = MathF.Abs(actor.Root.Position.Z) < 6f;
                bool fakeBack = player.Value == 2 &&
                    _options.Offense.Concept is PlayConcept.PlayAction or PlayConcept.Bootleg;
                float clearance = phase == PlayPhase.PreSnap && nearMiddle && !fakeBack ? 2f : 1.18f;
                badge.Position = Vector3.Up * (actor.Height + clearance);
                if (_receiverBadgePlates.TryGetValue(badge, out MeshInstance3D? plate))
                {
                    BillboardPlate.FitBadge(plate, badge, isSelected ? badge.Modulate : new Color(1f, 1f, 1f, 0.45f));
                }
            }
        }

        // 4. Projected catch-point cue while aiming (with directional pass lead) and in flight.
        UpdateCatchPointAndProfileCues(current, phase, passEligibility, activeStyle, styleColor, playingDefense);
    }

    private void UpdateCatchPointAndProfileCues(
        MatchSnapshot current,
        PlayPhase phase,
        ForwardPassState passEligibility,
        PassStyle activeStyle,
        Color styleColor,
        bool playingDefense)
    {
        BallSnapshot? ball = current.Passing?.Ball;
        bool showCatchCue = false;
        Vector3 cueWorld = Vector3.Zero;
        Vector3? leadOriginWorld = null;
        Color cueColor = styleColor;

        if (_feel.ShowBallLandingReticle && phase == PlayPhase.Live && ball is { Phase: BallPhase.InFlight } &&
            current.Passing is { Diagnostics: var diag })
        {
            System.Numerics.Vector3 anchor = diag.AimMeters != default && PassingVisualMath.IsFinite(diag.AimMeters)
                ? diag.AimMeters
                : diag.PredictedLandingMeters;
            if (PassingVisualMath.IsFinite(anchor))
            {
                Vector3 pt = PracticeField.Point(anchor);
                cueWorld = new Vector3(pt.X, 0.048f, pt.Z);
                cueColor = ProfileColor(diag.Style);
                showCatchCue = true;
            }
        }
        else if (_feel.ShowBallLandingReticle && !playingDefense && phase == PlayPhase.Live &&
                 passEligibility.CanThrowForwardPass && _frame?.SelectedTarget is { } target)
        {
            bool hasLead = _aimingPassLead.LengthSquared() > 0.01f;
            bool charging = _frame.ThrowChargeFraction > 0.01f;
            if ((hasLead || charging) &&
                ForwardPassEligibility.ProjectCatchPoint(_options, current, target, activeStyle, _aimingPassLead) is { } projected)
            {
                Vector3 pt = PracticeField.Point(projected);
                cueWorld = new Vector3(pt.X, 0.048f, pt.Z);
                showCatchCue = true;
                if (_world.Actors.TryGetValue(target, out ContactActor? recActor))
                {
                    leadOriginWorld = new Vector3(recActor.Root.Position.X, 0.055f, recActor.Root.Position.Z);
                }
            }
        }

        if (showCatchCue)
        {
            float pulse = 0.94f + 0.08f * Mathf.Sin((float)_elapsedSeconds * 7.5f);
            _catchPointMarker.Position = cueWorld;
            _catchPointMarker.Scale = new Vector3(pulse, 1f, pulse);
            _catchPointMaterial.AlbedoColor = new Color(cueColor, 0.90f);
            _catchPointMarker.Visible = true;
        }
        else
        {
            _catchPointMarker.Visible = false;
        }

        _passLeadMesh.ClearSurfaces();
        if (showCatchCue && leadOriginWorld is { } origin && origin.DistanceSquaredTo(cueWorld) > 0.09f)
        {
            _passLeadMaterial.AlbedoColor = new Color(cueColor, 0.80f);
            _passLeadMesh.SurfaceBegin(Mesh.PrimitiveType.Lines, _passLeadMaterial);
            _passLeadMesh.SurfaceAddVertex(origin);
            _passLeadMesh.SurfaceAddVertex(new Vector3(cueWorld.X, 0.055f, cueWorld.Z));
            _passLeadMesh.SurfaceEnd();
            _passLeadOverlay.Visible = true;
        }
        else
        {
            _passLeadOverlay.Visible = false;
        }

        // 5. Readable 3D throw timing/profile cue above QB while charging or releasing (works in Practice & Exhibition).
        bool showProfileCue = false;
        string cueText = string.Empty;
        Color textColor = styleColor;
        if (_hasHumanControl && !playingDefense && !FilmVisible && phase == PlayPhase.Live &&
            _world.Actors.TryGetValue(PlayDrill.QuarterbackId, out ContactActor? qbActor))
        {
            if (passEligibility.CanThrowForwardPass && _frame is { ThrowChargeFraction: > 0.01f } chargingFrame)
            {
                int filled = Math.Clamp((int)MathF.Round(chargingFrame.ThrowChargeFraction * 5f), 1, 5);
                string meter = new string('|', filled) + new string('.', 5 - filled);
                string name = activeStyle switch
                {
                    PassStyle.Bullet => "BULLET",
                    PassStyle.Lob => "LOB",
                    _ => "TOUCH"
                };
                cueText = $"{name} [{meter}]";
                showProfileCue = true;
            }
            else if (ball is { Phase: BallPhase.Preparing } && current.Passing is { Diagnostics: var prepDiag })
            {
                textColor = ProfileColor(prepDiag.Style);
                cueText = prepDiag.Target is null
                    ? "THROWAWAY"
                    : prepDiag.Style switch
                    {
                        PassStyle.Bullet => "BULLET",
                        PassStyle.Lob => "LOB",
                        _ => "TOUCH"
                    };
                showProfileCue = true;
            }

            if (showProfileCue)
            {
                _passProfileCue.Position = qbActor.Root.Position + Vector3.Up * (qbActor.Height + 1.18f);
                _passProfileCue.Text = cueText;
                _passProfileCue.Modulate = textColor;
            }
        }

        showProfileCue &= _identityLabelsVisible;
        if (_passProfileCue.Visible != showProfileCue)
        {
            _passProfileCue.Visible = showProfileCue;
        }
    }

    private PassStyle ResolveActivePassStyle(MatchSnapshot current)
    {
        if (_frame is { ThrowChargeFraction: > 0.01f } charging)
        {
            return charging.ThrowChargeFraction >= 0.95f ? PassStyle.Bullet
                : charging.ThrowChargeFraction >= 0.50f ? PassStyle.Touch
                : PassStyle.Lob;
        }

        if (current.Passing?.Ball.Phase is BallPhase.Preparing or BallPhase.InFlight)
        {
            return current.Passing.Diagnostics.Style;
        }

        return _frame?.PassStyleLabel switch
        {
            "Bullet" => PassStyle.Bullet,
            "Lob" => PassStyle.Lob,
            _ => PassStyle.Touch
        };
    }

    private static Color ProfileColor(PassStyle style) => style switch
    {
        PassStyle.Lob => LobColor,
        PassStyle.Bullet => BulletColor,
        _ => TouchColor
    };

    private void RebuildReceiverBadges(MatchSnapshot? alignment)
    {
        for (int i = 0; i < _receiverBadges.Count; i++)
        {
            _receiverBadges[i].Label.QueueFree();
        }

        _receiverBadges.Clear();
        _receiverBadgePlates.Clear();
        _eligibleOrder.Clear();
        foreach (PlayerId eligible in PlayRouteGeometry.EligibleReceivers(_options, alignment))
        {
            _eligibleOrder.Add(eligible);
        }

        int count = Math.Min(_eligibleOrder.Count, MaximumReceiverBadges);
        bool gamepadConnected = GamepadReceiverPrompts ?? PracticeInput.IsJoypadConnected;
        for (int index = 0; index < count; index++)
        {
            PlayerId player = _eligibleOrder[index];
            if (!_world.Actors.TryGetValue(player, out ContactActor? actor))
            {
                continue;
            }

            var badge = new Label3D
            {
                Font = UiTheme.Heading,
                Name = $"ReceiverBadge{index + 1}",
                Text = PlayControls.ReceiverBadgeLabel(index, gamepadConnected),
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                NoDepthTest = true,
                RenderPriority = 2,
                PixelSize = 0.0105f,
                FontSize = 38,
                OutlineSize = 3,
                Modulate = new Color("#e8f4ff"),
                Position = new Vector3(0, actor.Height + 1.18f, 0),
                Visible = false
            };
            // A ringed button badge behind the binding, like a controller prompt, instead of a bare outlined digit.
            MeshInstance3D plate = BillboardPlate.Create("ReceiverBadgePlate");
            badge.AddChild(plate);
            _receiverBadgePlates[badge] = plate;
            actor.Root.AddChild(badge);
            _receiverBadges.Add((player, badge));
        }
    }

    private PlayerId NearestDefender(int offenseCount)
    {
        var ball = _current.Passing?.Ball.PositionMeters ?? default;
        PlayerId closest = new(offenseCount + 1);
        float bestDistance = float.PositiveInfinity;
        foreach (PlayerSnapshot player in _current.Players)
        {
            if (player.PlayerId.Value <= offenseCount)
            {
                continue;
            }

            float distance = System.Numerics.Vector3.DistanceSquared(player.PositionMeters, ball);
            if (distance < bestDistance)
            {
                closest = player.PlayerId;
                bestDistance = distance;
            }
        }

        return closest;
    }

    private static ContactDebug ContactDebugFor(PlayDebug debug) => debug switch
    {
        PlayDebug.Contact or PlayDebug.All => ContactDebug.Contact,
        PlayDebug.Log => ContactDebug.Log,
        _ => ContactDebug.Off
    };

    private void AddLogEvent(SimulationEvent fact)
    {
        string? label = fact.Kind switch
        {
            SimulationEventKind.PassReleased => "release",
            SimulationEventKind.CatchOpportunity or SimulationEventKind.PassDefended => "contest",
            SimulationEventKind.CatchCompleted or SimulationEventKind.CatchFailed => "catch",
            SimulationEventKind.Interception => "interception",
            SimulationEventKind.QuarterbackSacked => "sack",
            SimulationEventKind.HandoffCompleted => "handoff",
            SimulationEventKind.CarrierDowned => "down",
            SimulationEventKind.PracticeRepEnded => "rep end",
            SimulationEventKind.FumbleForced => "fumble",
            SimulationEventKind.BallRecovered => "recover",
            SimulationEventKind.BallOut => "out",
            _ => null
        };
        if (label is null)
        {
            return;
        }

        _playLog.Add(FormattableString.Invariant($"T{fact.Tick.Value,4}  {label,-11} P{fact.PlayerId.Value}"));
        if (_playLog.Count > 10)
        {
            _playLog.RemoveAt(0);
        }
    }

    private void UpdateAssignmentLabels()
    {
        if (!_assignmentLabelsDirty)
        {
            return;
        }

        _assignmentLabelsDirty = false;
        if (_current.Intelligence is not { } intelligence)
        {
            foreach (Label3D label in _assignmentLabels.Values)
            {
                label.Text = string.Empty;
            }

            _quarterbackLabel.Text = string.Empty;
            return;
        }

        foreach (PlayerAssignmentSnapshot assignment in intelligence.Players)
        {
            if (!_assignmentLabels.TryGetValue(assignment.Player, out Label3D? label))
            {
                continue;
            }

            string role = _visuals.TryGetValue(assignment.Player, out PlayVisual? visual) ? visual.RoleLabel : "P";
            string detail = assignment.Kind switch
            {
                AssignmentKind.PassRoute => $"{assignment.Kind} {assignment.Route}",
                AssignmentKind.CheckRelease => $"{assignment.Kind} {assignment.Route}",
                AssignmentKind.ManCover when assignment.TargetSlot >= 0 =>
                    $"ManCover P{assignment.TargetSlot + 1}",
                AssignmentKind.ZoneCover => "ZoneCover",
                _ => assignment.Kind.ToString()
            };
            label.Text = $"P{assignment.Player.Value} {role}\n{detail}";
        }

        PlayerId? target = _current.Passing?.Diagnostics.Target;
        string targetText = target is { } selected ? $"P{selected.Value}" : "-";
        string human = _frame?.HumanThrowTarget is { } humanTarget
            ? FormattableString.Invariant($" (human release -> P{humanTarget.Value})")
            : string.Empty;
        _quarterbackLabel.Text = $"QB {intelligence.BallDecision} -> {targetText}{human}";
    }

    private void UpdateFilmState()
    {
        bool film = FilmVisible;
        foreach (Label3D label in _assignmentLabels.Values)
        {
            if (label.Visible != film)
            {
                label.Visible = film;
            }
        }

        if (_quarterbackLabel.Visible != film)
        {
            _quarterbackLabel.Visible = film;
        }

        if (!film || _debug == PlayDebug.All)
        {
            if (_filmOverlay.Visible)
            {
                _filmMesh.ClearSurfaces();
                _filmOverlay.Visible = false;
            }

            return;
        }

        if (!_filmMeshDirty && _filmMeshTick == _current.Tick.Value)
        {
            return;
        }

        _filmMeshDirty = false;
        _filmMeshTick = _current.Tick.Value;
        _filmMesh.ClearSurfaces();
        foreach (EngagementSnapshot engagement in _current.Contact?.Engagements ?? Array.Empty<EngagementSnapshot>())
        {
            if (!_world.Actors.TryGetValue(engagement.Blocker, out ContactActor? blocker) ||
                !_world.Actors.TryGetValue(engagement.Defender, out ContactActor? defender))
            {
                continue;
            }

            Material material = engagement.Leverage switch
            {
                EngagementLeverage.BlockerAdvantage => _leverageBlocker,
                EngagementLeverage.DefenderAdvantage => _leverageDefender,
                _ => _leverageNeutral
            };
            Vector3 from = blocker.Root.Position + Vector3.Up * 1.15f;
            Vector3 to = defender.Root.Position + Vector3.Up * 1.15f;
            _filmMesh.SurfaceBegin(Mesh.PrimitiveType.Lines, material);
            AddLine(from, to);
            Vector3 midpoint = (from + to) * 0.5f;
            Vector3 direction = engagement.Leverage switch
            {
                EngagementLeverage.BlockerAdvantage => (from - to).Normalized(),
                EngagementLeverage.DefenderAdvantage => (to - from).Normalized(),
                _ => Vector3.Zero
            };
            if (direction == Vector3.Zero)
            {
                AddLine(midpoint + new Vector3(0, -0.18f, 0), midpoint + new Vector3(0, 0.18f, 0));
            }
            else
            {
                Vector3 side = direction.Cross(Vector3.Up).Normalized() * 0.14f;
                Vector3 tip = midpoint + direction * 0.35f;
                AddLine(midpoint, tip);
                AddLine(tip, tip - direction * 0.22f + side);
                AddLine(tip, tip - direction * 0.22f - side);
            }

            _filmMesh.SurfaceEnd();
        }

        _filmOverlay.Visible = _filmMesh.GetSurfaceCount() > 0;
    }

    private void UpdateHud(MatchSnapshot current, bool paused, string message)
    {
        PlayPhase phase = _frame?.Phase ?? (current.Contact?.Diagnostics?.RepState == ContactRepState.Ended
            ? PlayPhase.Result
            : PlayPhase.Live);
        UpdateOutcomeBanner(phase);

        if (_lastHudTick == current.Tick.Value && _lastHudPaused == paused &&
            ReferenceEquals(_lastHudFrame, _frame) && _lastHudMessage == message)
        {
            return;
        }

        _lastHudTick = current.Tick.Value;
        _lastHudPaused = paused;
        _lastHudFrame = _frame;
        _lastHudMessage = message;

        DecisionTrace decision = current.Intelligence?.BallDecision ?? DecisionTrace.None;
        PlayerId? target = current.Passing?.Diagnostics.Target;
        string targetText = target is { } selected ? $"P{selected.Value}" : "-";
        string ballPhase = current.Passing?.Ball.Phase.ToString() ?? "-";
        string owner = current.Passing?.Ball.Owner is { } ballOwner ? $" P{ballOwner.Value}" : string.Empty;
        int playNumber = (_frame?.Session?.PlayIndex ?? 0) + 1;
        int limit = _frame?.Session?.MaxPlays ?? 0;
        string bound = limit > 0 ? FormattableString.Invariant($"/{limit}") : string.Empty;
        string phaseText = paused ? "PAUSED" : phase switch
        {
            PlayPhase.PreSnap => "PRE-SNAP",
            PlayPhase.Result or PlayPhase.Summary => "FINAL",
            _ => "LIVE"
        };
        CoverageShell activeShell = _options.Defense.Shell ?? _options.Shell;
        string styleTag = _options.Offense.Kind == PlayKind.Pass && !_options.ScriptedQuarterback
            ? $"  ·  {_frame?.PassStyleLabel ?? "Auto"}"
            : string.Empty;
        string chargeTag = _frame is { ThrowChargeFraction: > 0.01f } charging
            ? charging.ThrowChargeFraction >= 0.95f ? " [BULLET]"
            : charging.ThrowChargeFraction >= 0.50f ? " [TOUCH]"
            : " [LOB]"
            : string.Empty;
        string muteTag = _frame?.Muted == true ? "  ·  MUTED" : string.Empty;
        string nextTarget = _frame?.SelectedTarget is { } selectedTarget ? $"  ·  Target P{selectedTarget.Value}" : string.Empty;
        string qb = _options.ScriptedQuarterback ? $"QB AI {decision}" : "QB Manual";
        bool playingDefense = _controllingDefense;
        bool runningAfterCatch = current.Passing?.Ball.Owner is { Value: > 1 } runner &&
            runner.Value <= _options.Offense.Slots.Count && !playingDefense;
        string protectTag = _frame?.ProtectBallHeld == true ? "  ·  PROTECT" : string.Empty;
        if (!playingDefense && phase == PlayPhase.Live && current.Passing?.Ball.Owner is { } moveCarrier)
        {
            protectTag += CarrierMoveInput.HudTag(current, moveCarrier);
        }
        string control = playingDefense
            ? $"Defense P{_focus.Value} ({qb})"
            : runningAfterCatch
                ? $"Ball carrier P{current.Passing!.Ball.Owner!.Value.Value} ({qb})"
                : qb;
        if (playingDefense && phase == PlayPhase.Live &&
            DefensivePlayInput.RushLeverage(current, _focus) is { Length: > 0 } leverage)
        {
            control += $"  ·  {leverage}";
        }
        string yardsTag = phase is PlayPhase.Result or PlayPhase.Summary && _frame?.Result is { } finalResult
            ? $"  ·  {finalResult.FormattedYards}"
            : phase == PlayPhase.Live && current.Passing is { } passSnap
                ? FormattableString.Invariant($"  ·  {passSnap.Ball.PositionMeters.X / (float)FootballUnits.MetersPerYard:+0.0;-0.0;0.0} YDS")
                : string.Empty;

        if (_lastDefenseAccent != playingDefense)
        {
            _lastDefenseAccent = playingDefense;
            _statusStyle.BorderColor = playingDefense ? DefenseAccent : OffenseAccent;
        }

        string statusText = FormattableString.Invariant(
            $"Play drill  {playNumber}{bound}  ·  {phaseText}  ·  {activeShell}{styleTag}{chargeTag}{muteTag}\n{_options.Offense.Name}  vs  {_options.Defense.Name}\n{control}  ·  Ball {ballPhase}{owner}{nextTarget}{protectTag}{yardsTag}");
        if (_lastStatusText != statusText)
        {
            _lastStatusText = statusText;
            _status.Text = statusText;
        }

        bool qbRunner = !playingDefense &&
            ForwardPassEligibility.Evaluate(_options, current).IsQuarterbackRunner;
        string helpText = phase switch
        {
            PlayPhase.PreSnap =>
                "Enter/A Snap   Z/LT Play Art   [ ] Offense   Shift+[ ] Defense   1-5/Q/E Target   F Style   O Side   M Mute",
            PlayPhase.Live when playingDefense =>
                "Tab/D-pad Up Switch   Space/A Shed, Intercept, or Tackle   G/LB Wrap   H/RB Power",
            PlayPhase.Live when runningAfterCatch || qbRunner =>
                "WASD/Stick Run   Shift/RT Sprint   Space/X/RB Protect Ball   O Side",
            PlayPhase.Live when current.Passing?.Ball.Phase == BallPhase.InFlight =>
                "Tab Switch   C/X Camera   V/Y Film",
            PlayPhase.Live =>
                "WASD Move/Lead   1-5/A-B-X-Y-RB Throw (Tap Lob/Hold Bullet)   T/R3 Throwaway   I/J/K/L Lead   F Style",
            _ => "Enter/R Next play   Backspace Replay same   C/X Camera   V/Y Film   M Mute"
        };
        if (_lastHelpText != helpText)
        {
            _lastHelpText = helpText;
            _help.Text = helpText;
        }

        bool showPage = _debug != PlayDebug.Off;
        if (_page.Visible != showPage)
        {
            _page.Visible = showPage;
        }

        if (showPage)
        {
            string pageText = BuildPage(current, decision, targetText) + "\n" + message;
            if (_lastPageText != pageText)
            {
                _lastPageText = pageText;
                _page.Text = pageText;
            }
        }
    }

    private void UpdateOutcomeBanner(PlayPhase phase)
    {
        if (phase is PlayPhase.Result or PlayPhase.Summary && _frame?.Result is { } result)
        {
            if (ReferenceEquals(_lastBannerResult, result) && _lastBannerPhase == phase && _bannerPanel.Visible)
            {
                return;
            }

            string headline = result.IsTouchdownOrEndZone
                ? FormattableString.Invariant($"END ZONE!  {result.FormattedYards}")
                : result.Chip switch
                {
                    "CATCH" => FormattableString.Invariant($"COMPLETE  {result.FormattedYards}"),
                    "SACK" => FormattableString.Invariant($"SACK  {result.FormattedYards}"),
                    "INTERCEPTION" => "INTERCEPTION!",
                    "TURNOVER" => "TURNOVER!",
                    "INCOMPLETE" => "INCOMPLETE",
                    _ => FormattableString.Invariant($"{result.Chip}  {result.FormattedYards}")
                };
            _lastBannerResult = result;
            _lastBannerText = headline;
            _lastBannerPhase = phase;
            _banner.Text = headline;
            (Color border, Color bg) = result.IsTouchdownOrEndZone
                ? (TargetGold, new Color("#2b210ee8"))
                : result.Chip switch
                {
                    "CATCH" => (new Color("#2ea043"), new Color("#102a1be8")),
                    "SACK" or "INTERCEPTION" or "TURNOVER" => (new Color("#da3633"), new Color("#2c1215e8")),
                    "BROKEN TACKLE" => (TargetGold, new Color("#2b210ee8")),
                    _ => (new Color("#58a6ff"), new Color("#13202ee8"))
                };
            _bannerStyle.BorderColor = border;
            _bannerStyle.BgColor = bg;
            _bannerPanel.Visible = true;
            return;
        }

        _lastBannerResult = null;

        if (phase == PlayPhase.Live && _midPlayBannerTimer > 0 && _midPlayBannerText.Length > 0)
        {
            if (_lastBannerText != _midPlayBannerText || !_bannerPanel.Visible)
            {
                _lastBannerText = _midPlayBannerText;
                _banner.Text = _midPlayBannerText;
                _bannerStyle.BorderColor = _midPlayBannerBorder;
                _bannerStyle.BgColor = _midPlayBannerBg;
                _bannerPanel.Visible = true;
            }

            return;
        }

        if (_bannerPanel.Visible)
        {
            _bannerPanel.Visible = false;
            _lastBannerText = string.Empty;
        }
    }

    private string BuildPage(MatchSnapshot current, DecisionTrace decision, string targetText)
    {
        var lines = new List<string>();
        if (_debug is PlayDebug.Film or PlayDebug.All)
        {
            CoverageShell activeShell = _options.Defense.Shell ?? _options.Shell;
            lines.Add(FormattableString.Invariant(
                $"Film overlay  ·  {_options.Offense.Id} vs {_options.Defense.Id}  ·  {activeShell}"));
            lines.Add($"Assignment projections: {current.Intelligence?.Players.Count ?? 0} rows (kind/route above each player)");
            lines.Add($"QB P{PlayDrill.QuarterbackId.Value} read: {decision} -> {targetText}");
            if (current.Intelligence is { BallHandler.Value: > 0 } intelligence)
            {
                lines.Add($"Committed ball handler: P{intelligence.BallHandler.Value}");
            }

            IReadOnlyList<EngagementSnapshot> engagements =
                current.Contact?.Engagements ?? Array.Empty<EngagementSnapshot>();
            lines.Add("Coverage leverage from committed contact:");
            if (engagements.Count == 0)
            {
                lines.Add("  none");
            }
            else
            {
                foreach (EngagementSnapshot engagement in engagements)
                {
                    lines.Add($"  P{engagement.Blocker.Value}->P{engagement.Defender.Value} {engagement.Leverage}");
                }
            }

            lines.Add("Play log (ordered events):");
            if (_playLog.Count == 0)
            {
                lines.Add("  —");
            }
            else
            {
                lines.AddRange(_playLog.Select(static line => "  " + line));
            }
        }

        if ((_debug is PlayDebug.Contact or PlayDebug.All) && current.Contact is { } contact)
        {
            lines.Add("Committed contact projection:");
            int open = contact.Players.Count(static player => player.Status == ContactStatus.Open);
            lines.Add($"  {contact.Players.Count} players  ·  open {open}");
            foreach (PlayerContactSnapshot player in contact.Players)
            {
                bool relevant = player.Status != ContactStatus.Open ||
                    current.Passing?.Ball.Owner == player.Player;
                if (relevant)
                {
                    lines.Add(FormattableString.Invariant(
                        $"  P{player.Player.Value,-2} {player.Status,-9} balance {player.Balance:F2}"));
                }
            }

            ContactDiagnostics? diagnostics = contact.Diagnostics;
            if (diagnostics is { } facts)
            {
                string tackler = facts.LastTackler is { } lastTackler ? $"P{lastTackler.Value}" : "none";
                lines.Add(FormattableString.Invariant(
                    $"  Last tackle {tackler} {facts.LastTackleOutcome} ({facts.LastTackleReason})"));
                lines.Add($"  Contest {facts.LastContestOutcome}  ·  Fumble {facts.LastFumbleReason}  ·  " +
                    $"Recoverer {(facts.LastRecoverer is { } recoverer ? $"P{recoverer.Value}" : "none")}");
            }
        }

        if (_debug is PlayDebug.Log or PlayDebug.All)
        {
            lines.Add("Contact event log (committed order):");
            lines.AddRange(_world.InteractionLog.Count == 0
                ? ["  —"]
                : _world.InteractionLog.Select(static line => "  " + line));
        }

        return string.Join("\n", lines);
    }

    private void AddLine(Vector3 from, Vector3 to)
    {
        _filmMesh.SurfaceAddVertex(from);
        _filmMesh.SurfaceAddVertex(to);
    }

    private static ArrayMesh BuildFacingChevronMesh()
    {
        // Local +Z is the model forward axis in Godot (see FieldCoordinates.ToGodotModelYawRadians).
        var mesh = new ArrayMesh();
        var vertices = new Vector3[]
        {
            new(-0.20f, 0.01f, 0.72f),
            new(0.20f, 0.01f, 0.72f),
            new(0.0f, 0.01f, 1.04f)
        };
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    private static Label AddLabel(CanvasLayer hud, string name, Vector2 position, int fontSize)
    {
        var label = new Label
        {
            Name = name,
            Position = position,
            Text = string.Empty
        };
        label.AddThemeFontSizeOverride("font_size", fontSize);
        label.AddThemeColorOverride("font_outline_color", new Color("#101b21"));
        label.AddThemeConstantOverride("outline_size", 6);
        hud.AddChild(label);
        return label;
    }
}

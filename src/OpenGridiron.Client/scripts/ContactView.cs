// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>Presentation-only identity for one committed participant.</summary>
internal sealed record ContactPresentationProfile(string Role, float HeightMeters, float RadiusMeters);

/// <summary>
/// M3 presentation: committed contact/ball snapshots in, actors, model clips and debug projections out.
/// The view never recomputes eligibility, leverage or outcomes.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached nodes through the scene tree and reference-counts mesh resources.")]
internal sealed class ContactView
{
    private static readonly Color MatchupWinning = new("#abf3bb");
    private static readonly Color MatchupLosing = new("#ffae89");
    private static readonly Color MatchupEven = new("#e5edf5");

    private readonly Dictionary<PlayerId, ContactActor> _actors = [];
    private readonly PlayerContactSnapshot[] _contacts;
    private readonly EngagementSnapshot?[] _engagements;
    private readonly Dictionary<PlayerId, int>? _rosterIndices;
    private readonly ContactActor?[] _rosterActors;
    private readonly Vector3[] _debugPositions;
    private readonly Camera3D _camera;
    private readonly Label _status;
    private readonly Label _debug;
    private readonly Label _help;
    private readonly MeshInstance3D _overlay;
    private readonly ImmediateMesh _lines = new();
    private readonly Material _circleOpen = PracticeField.Material(new Color("#b9f6ca"));
    private readonly Material _circleContact = PracticeField.Material(new Color("#ffd166"));
    private readonly Material _circleStumble = PracticeField.Material(new Color("#ff9d5c"));
    private readonly Material _circleDowned = PracticeField.Material(new Color("#ff6b6b"));
    private readonly Material _engagementNeutral = PracticeField.Material(new Color("#d0d7de"));
    private readonly Material _engagementBlocker = PracticeField.Material(new Color("#6fd0ff"));
    private readonly Material _engagementDefender = PracticeField.Material(new Color("#ff8d7a"));
    private readonly Material _targetMaterial = PracticeField.Material(new Color("#ed8df5"));
    private readonly Label3D _tackleHint;
    private readonly MeshInstance3D _matchupRing;
    private readonly StandardMaterial3D _matchupMaterial;
    private readonly Label3D _matchupLeverage;
    private readonly PassingBallVisual _ball;
    private readonly TackleTurfSpray _turfSpray;
    private readonly Vector2 _halfExtents;
    private readonly bool _manageHud;
    private readonly bool _playMode;
    private IReadOnlySet<PlayerId>? _setOnMarks;
    private readonly int _tickRate;
    private readonly HashSet<PlayerId> _offensiveLine = [];
    private readonly HashSet<PlayerId> _defensiveLine = [];
    private readonly HashSet<PlayerId> _quarterbacks = [];
    private readonly HashSet<PlayerId> _runningBacks = [];
    private readonly List<string> _log = [];
    private MatchSnapshot _previous;
    private MatchSnapshot _current;
    private ContactOptions _options;
    private IReadOnlyList<ContactBinding> _bindings = Array.Empty<ContactBinding>();
    private ContactDebug _debugMode;
    private ContactCameraMode _cameraMode = ContactCameraMode.Follow;
    private PlayerId? _drivenPlayer;
    private PlayerId? _explicitTarget;
    private PlayerId? _protectPlayer;
    private (PlayerId Tackler, PlayerId Carrier)? _confirmedTackle;
    private TackleFollowThrough? _tackleFinish;
    private (PlayerId Giver, PlayerId Receiver, float RemainingSeconds, float DurationSeconds)? _handoffFollowThrough;
    private PlayerId? _lastReleasedOwner;
    private bool _handoffCompletedThisRep;
    private PlayerId? _playActionBack;
    private bool _fakeMeshEngaged;
    private bool _fakeMeshComplete;
    private const float FakeMeshEngageMeters = 1.3f;
    private const float FakeMeshReleaseMeters = 1.75f;
    private bool _repEnded;
    private PlayCameraContext? _playCameraContext;
    private readonly PlayCameraRig _playCameraRig = new();
    private readonly Vector3[] _formationSubjects;
    private readonly Vector3[] _allSubjects;
    private Vector3 _cameraFocus;
    private Vector3 _cameraOffset;
    private Vector3 _cameraLookAhead;
    private Basis _unshakenCameraBasis = Basis.Identity;
    private CameraInputFrame _cameraInputFrame = new(Basis.Identity, Basis.Identity, Basis.Identity, false, 0f);
    private bool _cameraStepAdvance;
    private float _poseAlpha = 1;
    private float _shakeTrauma;
    private float _shakeTime;
    private bool _lastPaused;
    private bool _debugMeshDirty = true;
    private long _debugTick;
    private Vector3 _debugRight;
    private bool _hudDirty = true;
    private (long Tick, bool Paused, PlayerId? Driver, PlayerId? Target, CommandRejection Rejection,
        string Message, ContactIntent Intent) _lastHud;
    private bool _snapCamera = true;
    private bool _snapBall = true;
    private bool _capsuleMode;
    private bool _showBallLandingReticle = true;
    private int _shownMatchupAdvantage = int.MinValue;

    public ContactView(Node3D scene, MatchSnapshot initial, SimulationConfiguration configuration,
        ContactOptions options, ContactDebug debug, IReadOnlyList<ContactBinding> bindings, Color homeUniform,
        Color awayUniform, IReadOnlyDictionary<PlayerId, ContactPresentationProfile>? profiles = null,
        bool manageHud = true, bool allowRig = true)
    {
        int rosterSize = initial.Players.Count;
        if (initial.Players.Where((player, index) => player.PlayerId.Value != index + 1).Any())
        {
            _rosterIndices = initial.Players.Select((player, index) => (player.PlayerId, index))
                .ToDictionary(static entry => entry.PlayerId, static entry => entry.index);
        }

        _contacts = new PlayerContactSnapshot[rosterSize];
        _engagements = new EngagementSnapshot?[rosterSize];
        _rosterActors = new ContactActor?[rosterSize];
        _debugPositions = new Vector3[rosterSize];
        _formationSubjects = new Vector3[Math.Max(1, rosterSize)];
        _allSubjects = new Vector3[Math.Max(1, rosterSize)];
        _previous = initial;
        _current = initial;
        _options = options;
        _bindings = bindings;
        _debugMode = debug;
        _manageHud = manageHud;
        _playMode = profiles is not null;
        _tickRate = configuration.TickRateHz;
        _drivenPlayer = bindings.Count > 0 ? bindings[0].Player : null;
        var layout = new FieldLayout(configuration.Field);
        System.Numerics.Vector2 bounds = layout.PracticeHalfExtents(configuration.PracticeRunoffMeters);
        _halfExtents = new Vector2(bounds.X, bounds.Y);

        _camera = new Camera3D { Name = "ContactCamera", Current = true, Far = 2000 };
        scene.AddChild(_camera);
        if (!StadiumPresentation.HasBroadcastEnvironment(scene))
        {
            scene.AddChild(new WorldEnvironment
            {
                Environment = new Godot.Environment
                {
                    AmbientLightSource = Godot.Environment.AmbientSource.Color,
                    AmbientLightColor = new Color("#cedff0"),
                    AmbientLightEnergy = 0.6f
                }
            });
        }

        if (!StadiumPresentation.HasBroadcastFloodlights(scene))
        {
            scene.AddChild(new DirectionalLight3D
            {
                RotationDegrees = new Vector3(-52, -32, 0),
                LightEnergy = 1.2f,
                ShadowEnabled = _playMode,
                DirectionalShadowMaxDistance = 90
            });
        }

        foreach (PlayerSnapshot pose in initial.Players)
        {
            ContactPresentationProfile? presentation = profiles is not null &&
                profiles.TryGetValue(pose.PlayerId, out ContactPresentationProfile? resolved)
                ? resolved
                : null;
            float height = presentation?.HeightMeters ??
                ContactRoles.PhysicalFor(options, pose.PlayerId).HeightMeters;
            float radius = presentation?.RadiusMeters ?? ContactRoles.CollisionRadius(options, pose.PlayerId);
            string role = presentation?.Role ?? ContactRoles.RoleFor(options, pose.PlayerId);
            if (presentation is not null && role is "C" or "G" or "T")
            {
                _offensiveLine.Add(pose.PlayerId);
            }
            else if (presentation is not null && role is "DE" or "DT")
            {
                _defensiveLine.Add(pose.PlayerId);
            }
            else if (role == "QB")
            {
                _quarterbacks.Add(pose.PlayerId);
            }
            else if (role is "RB" or "FB")
            {
                _runningBacks.Add(pose.PlayerId);
            }

            var actor = new ContactActor(scene, pose,
                pose.TeamId.Value == 1 ? homeUniform : awayUniform, allowRig, height, radius, role);
            _actors.Add(pose.PlayerId, actor);
            int index = RosterIndex(pose.PlayerId);
            if (index >= 0)
            {
                _rosterActors[index] = actor;
            }
        }

        _ball = new PassingBallVisual(scene);
        _turfSpray = new TackleTurfSpray(scene);
        _overlay = new MeshInstance3D { Name = "ContactDebug", Mesh = _lines, Visible = false };
        scene.AddChild(_overlay);
        _tackleHint = new Label3D
        {
            Name = "ContactTackleHint",
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            PixelSize = 0.016f,
            FontSize = 30,
            OutlineSize = 8,
            Modulate = new Color("#ffd166"),
            Visible = false
        };
        scene.AddChild(_tackleHint);
        _matchupMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
        };
        _matchupRing = new MeshInstance3D
        {
            Name = "BlockMatchupRing",
            Mesh = new TorusMesh { InnerRadius = 0.49f, OuterRadius = 0.57f, Rings = 20, RingSegments = 6 },
            Scale = new Vector3(1, 0.22f, 1),
            MaterialOverride = _matchupMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        _matchupLeverage = new Label3D
        {
            Name = "BlockMatchupLeverage",
            Font = UiTheme.Heading,
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            PixelSize = 0.010f,
            FontSize = 30,
            OutlineSize = 8,
            Visible = false
        };
        scene.AddChild(_matchupRing);
        scene.AddChild(_matchupLeverage);

        var hud = new CanvasLayer { Name = "ContactHud" };
        scene.AddChild(hud);
        _status = AddLabel(hud, "Status", new Vector2(26, 18), 20);
        _debug = AddLabel(hud, "ContactDebugText", new Vector2(26, 124), 14);
        _help = AddLabel(hud, "ContactHelp", new Vector2(26, -118), 14);
        _help.AnchorTop = 1;
        _help.AnchorBottom = 1;
        _help.OffsetTop = -118;
        _help.Text =
            "E Tackle   Q Block   F Shed   X Protect ball   G Recover   Tab Switch controller   Z Target   Space Pass (contested)\n" +
            "R Reset   C Camera   V Debug page   B Model   P Pause   . Step   WASD/left stick Move   Shift/LB Sprint   Ctrl/L3 Hold facing\n" +
            "Pad: Y Tackle   A Primary (pass in contested)   D-pad ← Protect   → Shed   ↓ Recover   ↑ Switch   Start Pause   Back Reset";
        if (!_manageHud)
        {
            _status.Visible = false;
            _debug.Visible = false;
            _help.Visible = false;
            _tackleHint.Visible = false;
        }

        Reset(initial, options, bindings);
    }

    public IReadOnlyDictionary<PlayerId, ContactActor> Actors => _actors;
    public PassingBallVisual Ball => _ball;
    public Basis CameraBasis => _unshakenCameraBasis;
    internal CameraInputFrame CameraInputFrame => _cameraInputFrame;
    internal Camera3D Camera => _camera;
    internal PlayCameraRig PlayCameraRig => _playCameraRig;
    public ContactCameraMode CameraMode => _cameraMode;
    public ContactDebug DebugMode => _debugMode;
    public PlayerId? DrivenPlayer => _drivenPlayer;
    public PlayerId? ExplicitTarget => _explicitTarget;
    public bool HasContactAsset => _actors.Values.Any(actor => actor.RigSource == "M3");
    public int ContactRigCount => _actors.Values.Count(actor => actor.RigSource == "M3");
    public int CapsuleCount => _actors.Values.Count(actor => actor.RigSource != "M3");
    public int UnboundClipCount => _actors.Values.Sum(actor => actor.UnboundClips.Count);
    public bool HasBallAsset => _ball.HasAsset;
    public IReadOnlyList<string> InteractionLog => _log;
    public string StatusText => _status.Text;
    public string DebugText => _debug.Text;
    public bool OverlayVisible => _overlay.Visible;
    public bool RepEnded => _repEnded;

    public void SetPlayAction(PlayDefinition offense)
    {
        PlayAssignment? fake = offense.Kind == PlayKind.Pass &&
            offense.Concept is PlayConcept.PlayAction or PlayConcept.Bootleg
            ? offense.Assignments.FirstOrDefault(static a => a.Kind == AssignmentKind.Carry && a.Slot > 0)
            : null;
        _playActionBack = fake is null ? null : new PlayerId(fake.Slot + 1);
    }

    /// <param name="keepStandingAnimation">Standing actors keep their current animation (an after-play walk flowing
    /// into the huddle jog) and only drop held states; actors still on the ground are reset upright.</param>
    public void Reset(MatchSnapshot initial, ContactOptions options, IReadOnlyList<ContactBinding> bindings,
        bool keepStandingAnimation = false)
    {
        if (_actors.Count != initial.Players.Count)
        {
            throw new InvalidOperationException("Interactive reset must preserve the authoritative player count.");
        }

        _previous = initial;
        _current = initial;
        _options = options;
        _bindings = bindings;
        _log.Clear();
        _repEnded = initial.Contact?.Diagnostics?.RepState == ContactRepState.Ended;
        _protectPlayer = null;
        _confirmedTackle = null;
        _gaveUp = null;
        _tackleFinish = null;
        _handoffFollowThrough = null;
        _lastReleasedOwner = null;
        _handoffCompletedThisRep = false;
        _fakeMeshEngaged = false;
        _fakeMeshComplete = false;
        _snapBall = true;
        _snapCamera = true;
        _playCameraContext = null;
        _playCameraRig.Reset();
        _cameraInputFrame = new CameraInputFrame(Basis.Identity, Basis.Identity, Basis.Identity, false, 0f);
        _shakeTrauma = 0;
        _shakeTime = 0;
        _debugMeshDirty = true;
        _hudDirty = true;
        _lines.ClearSurfaces();
        _overlay.Visible = false;
        _tackleHint.Visible = false;
        HideMatchupMarker();
        _ball.Reset();
        _turfSpray.Reset();
        foreach (ContactActor actor in _actors.Values)
        {
            if (keepStandingAnimation && !actor.OnGround)
            {
                actor.ReleaseHeldState(cancelReaction: true);
            }
            else
            {
                actor.Reset();
            }

            actor.SetPaused(false);
        }

        _lastPaused = false;
        ApplyPoses(initial, initial, 1);
        IndexContactStates();
        ApplyContactStates(null);
        UpdateDebugVisibility();
        UpdateSelectionLabels();
    }

    /// <summary>
    /// After the whistle the committed contact facts stop driving hands, holds and the protect cue; the after-play
    /// choreography owns the presentation until the next committed snapshot resets the view. Downed actors keep
    /// their pose until <see cref="BeginGetUp"/>.
    /// </summary>
    public void ReleaseContactForAfterPlay()
    {
        _confirmedTackle = null;
        _protectPlayer = null;
        _gaveUp = null;
        _handoffFollowThrough = null;
        Array.Clear(_contacts);
        Array.Clear(_engagements);
        HideMatchupMarker();
        foreach (ContactActor actor in _actors.Values)
        {
            actor.SetEngagementPose(0f, 0f);
            actor.ReleaseHeldState();
        }

        _hudDirty = true;
    }

    /// <summary>
    /// Starts a downed player's rise. If the presentation tackle still holds him it stops simulating, and the other
    /// bodies in it keep their settled poses until their own rise.
    /// </summary>
    public void BeginGetUp(PlayerId player, float playbackScale)
    {
        if (ActorFor(player) is not { } actor)
        {
            return;
        }

        if (_tackleFinish is { } finish && finish.Involves(actor))
        {
            _tackleFinish = null;
        }

        actor.BeginGetUp(playbackScale);
    }

    public void Commit(StepResult result, MatchSnapshot previous,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions, PlayerId? protectPlayer)
    {
        _previous = previous;
        _current = result.Snapshot;
        _cameraStepAdvance = true;
        _protectPlayer = ActiveProtector(protectPlayer, _current);
        _hudDirty = true;
        _snapBall = previous.Tick.Value + 1 != result.Snapshot.Tick.Value;
        IndexContactStates();
        ObserveTackle(result.Events);
        _lastReleasedOwner = previous.Passing?.Ball.Owner;
        SimulationEvent? preceding = null;
        foreach (SimulationEvent simulationEvent in result.Events)
        {
            if (simulationEvent.Kind == SimulationEventKind.PossessionReleased)
            {
                _lastReleasedOwner = simulationEvent.PlayerId;
            }

            ProcessEvent(simulationEvent, result.Snapshot, preceding);
            preceding = simulationEvent;
        }

        _repEnded = _current.Contact?.Diagnostics?.RepState == ContactRepState.Ended;
        AnticipateCatch();
        ApplyContactStates(motions);
        foreach ((PlayerId id, PracticeMotion motion) in motions)
        {
            if (_actors.TryGetValue(id, out ContactActor? actor))
            {
                actor.UpdateMotion(motion, snap: false);
            }
        }
    }

    public void Present(MatchSnapshot previous, MatchSnapshot current, float alpha,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions, bool paused, PlayerId? drivenPlayer,
        PlayerId? explicitTarget, PlayerId? protectPlayer, CommandRejection rejection, string message,
        ContactIntent lastContact, bool showMatchup = true)
    {
        _previous = previous;
        _current = current;
        if (_drivenPlayer != drivenPlayer || _explicitTarget != explicitTarget)
        {
            _debugMeshDirty |= _explicitTarget != explicitTarget;
            _drivenPlayer = drivenPlayer;
            _explicitTarget = explicitTarget;
            UpdateSelectionLabels();
        }

        PlayerId? effectiveProtector = ActiveProtector(protectPlayer, current);
        if (_protectPlayer != effectiveProtector)
        {
            PlayerId? oldProtector = _protectPlayer;
            _protectPlayer = effectiveProtector;
            ApplyContactState(oldProtector, motions);
            ApplyContactState(effectiveProtector, motions);
            _hudDirty = true;
        }

        _repEnded = current.Contact?.Diagnostics?.RepState == ContactRepState.Ended;
        ApplyPoses(previous, current, alpha);
        SetPaused(paused);

        if (_snapBall)
        {
            _ball.SetSnap();
        }

        (PlayerId Giver, PlayerId Receiver, float Intensity)? activeHandoff = PresentHandoffHands();
        ContactActor? owner = current.Passing?.Ball.Owner is { } ownerId ? ActorFor(ownerId) : null;
        _ball.Update(previous.Passing, current.Passing, current.Tick, alpha, 1.0 / _tickRate,
            owner?.Hands, owner?.PlayingClip, owner?.Height ?? 0, _showBallLandingReticle);
        PresentContactPoses();
        if (showMatchup && !_repEnded)
        {
            PresentMatchupMarker(drivenPlayer);
        }
        else
        {
            HideMatchupMarker();
        }

        PresentBodyPolish(activeHandoff);
        foreach (ContactActor actor in _actors.Values)
        {
            actor.PlaceNameTag();
        }

        _snapBall = false;
        var hud = (current.Tick.Value, paused, drivenPlayer, explicitTarget, rejection, message, lastContact);
        if (_manageHud && (_hudDirty || _lastHud != hud))
        {
            UpdateHud(current, paused, drivenPlayer, explicitTarget, rejection, message, lastContact);
            _lastHud = hud;
            _hudDirty = false;
        }

        DrawDebug(current);
        if (_tackleHint.Visible && current.Contact?.Diagnostics?.LastTackler is { } tackler &&
            ActorFor(tackler) is { } hintActor)
        {
            _tackleHint.Position = hintActor.Root.Position + Vector3.Up * (hintActor.Height + 0.95f);
        }
    }

    /// <summary>Starts every actor's chosen stance loop where no motion update will (see <see cref="ContactActor.SettleIntoState"/>).</summary>
    public void SettleStances()
    {
        foreach (ContactActor actor in _actors.Values)
        {
            actor.SettleIntoState();
        }
    }

    public void UpdateMotion(IReadOnlyDictionary<PlayerId, PracticeMotion> motions, bool paused, bool snap)
    {
        foreach ((PlayerId id, PracticeMotion motion) in motions)
        {
            if (_actors.TryGetValue(id, out ContactActor? actor))
            {
                // Reset has already reset the rig and queued the initial contact state at tick zero.
                actor.UpdateMotion(motion, snap && _current.Tick.Value != 0);
            }
        }

        SetPaused(paused);
    }

    public void SetPaused(bool paused)
    {
        if (_lastPaused == paused)
        {
            return;
        }

        _lastPaused = paused;
        foreach (ContactActor actor in _actors.Values)
        {
            actor.SetPaused(paused);
        }
    }

    public void SelectDriven(PlayerId? player)
    {
        if (_drivenPlayer != player)
        {
            _drivenPlayer = player;
            UpdateSelectionLabels();
        }
    }

    public void SetExplicitTarget(PlayerId? target)
    {
        if (_explicitTarget != target)
        {
            _explicitTarget = target;
            _debugMeshDirty = true;
            UpdateSelectionLabels();
        }
    }

    public void CycleCamera()
    {
        _cameraMode = ContactControls.NextCamera(_cameraMode);
        _snapCamera = true;
        _hudDirty = true;
    }

    public void FollowCamera(bool snap = true)
    {
        _cameraMode = ContactCameraMode.Follow;
        _snapCamera = snap;
        _hudDirty = true;
    }

    public void CycleDebug() => SetDebug(ContactOptionsParser.NextDebug(_debugMode));

    public void SetDebug(ContactDebug debug)
    {
        if (_debugMode == debug)
        {
            return;
        }

        _debugMode = debug;
        _debugMeshDirty = true;
        _hudDirty = true;
        UpdateDebugVisibility();
    }

    public void ToggleModel()
    {
        _capsuleMode = !_capsuleMode;
        _hudDirty = true;
        foreach (ContactActor actor in _actors.Values)
        {
            bool shouldShowRig = !_capsuleMode && actor.HasRig;
            if (actor.ShowingRig != shouldShowRig)
            {
                actor.ToggleModel();
            }
        }
    }

    public void ApplyPoses(MatchSnapshot previous, MatchSnapshot current, float alpha)
    {
        _poseAlpha = alpha;
        for (int index = 0; index < current.Players.Count; index++)
        {
            PlayerSnapshot to = current.Players[index];
            PlayerSnapshot from = PoseFor(previous, to.PlayerId) ?? to;
            if (ActorFor(to.PlayerId) is { } actor)
            {
                actor.UpdatePose(from, to, alpha);
            }
        }
    }

    /// <summary>
    /// Presents committed kick movement and contact. The kick view owns the ball and camera separately.
    /// </summary>
    public void CommitLive(MatchSnapshot previous, MatchSnapshot current, PlayerId? carrier,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions)
    {
        _previous = previous;
        _current = current;
        _repEnded = current.Contact?.Diagnostics?.RepState == ContactRepState.Ended;
        IndexContactStates();
        ApplyContactStates(motions, carrier);
        if (carrier is { } runner && current.Contact?.Diagnostics is { LastTackler: { } tackler } contact)
        {
            if (contact.LastTackleOutcome == TackleOutcome.Completed)
            {
                StartPhysicsTackleFinish(runner, current);
            }
            else if (contact.LastTackleOutcome == TackleOutcome.BrokenByCarrier)
            {
                ActorFor(runner)?.PlayBrokenTackle();
                ActorFor(tackler)?.PlayTackleRecoil();
                ApplyTackleImpulse(tackler, runner, broken: true);
            }
        }

        PresentContactPoses();
        HideMatchupMarker();
        _cameraStepAdvance = true;
        _hudDirty = true;
    }

    public void SetBallLandingReticleVisible(bool visible) => _showBallLandingReticle = visible;

    public void SetPlayCameraContext(PlayCameraContext context)
    {
        _playCameraContext = context;
        if (!context.ShakeEnabled)
        {
            _shakeTrauma = 0;
        }
    }

    public void AddCameraShake(float trauma)
    {
        if (_playCameraContext is { ShakeEnabled: true } && !_lastPaused && float.IsFinite(trauma))
        {
            _shakeTrauma = Mathf.Max(_shakeTrauma, Mathf.Clamp(trauma, 0, 1));
        }
    }

    public void TrackCamera(double seconds, float distance, float pitchDegrees, bool paused)
    {
        float elapsed = (float)Math.Clamp(seconds, 0, 0.1);
        if (!paused)
        {
            _tackleFinish?.Advance(elapsed);
            _turfSpray.Advance(elapsed);
            if (_handoffFollowThrough is { } follow)
            {
                float remaining = follow.RemainingSeconds - elapsed;
                _handoffFollowThrough = remaining > 0f
                    ? follow with { RemainingSeconds = remaining }
                    : null;
            }

            for (int index = 0; index < _rosterActors.Length; index++)
            {
                _rosterActors[index]?.AdvanceAnimation(elapsed);
            }
        }
        else
        {
            _shakeTrauma = 0;
        }

        bool stepAdvance = _cameraStepAdvance;
        _cameraStepAdvance = false;

        if (_cameraMode == ContactCameraMode.Overhead)
        {
            Vector2 viewport = _camera.GetViewport().GetVisibleRect().Size;
            _camera.Projection = Camera3D.ProjectionType.Orthogonal;
            _camera.Size = Math.Max(_halfExtents.Y, _halfExtents.X * viewport.Y / Math.Max(1, viewport.X)) * 2.12f;
            _camera.Position = new Vector3(0, Math.Max(85, _halfExtents.Length()), 0);
            _camera.LookAt(Vector3.Zero, Vector3.Forward);
            _unshakenCameraBasis = _camera.Basis;
            _cameraInputFrame = new CameraInputFrame(_unshakenCameraBasis, _unshakenCameraBasis, _unshakenCameraBasis, false, 0f);
            _snapCamera = false;
            return;
        }

        distance = float.IsFinite(distance) ? Mathf.Clamp(distance, 6, 25) : 11.5f;
        pitchDegrees = float.IsFinite(pitchDegrees) ? Mathf.Clamp(pitchDegrees, 20, 75) : 39;
        if (_cameraMode != ContactCameraMode.Ball && (_playCameraContext ?? DefaultPlayCameraContext()) is { } context)
        {
            int formationCount = 0;
            int allCount = 0;
            int offenseLimit = Math.Min(11, _current.Players.Count);
            for (int i = 0; i < _current.Players.Count; i++)
            {
                PlayerSnapshot player = _current.Players[i];
                if (ActorFor(player.PlayerId) is not { } actor)
                {
                    continue;
                }

                Vector3 head = actor.Root.Position + Vector3.Up * actor.Height;
                if (allCount < _allSubjects.Length)
                {
                    _allSubjects[allCount++] = head;
                }

                bool includeInStandardFormation = player.PlayerId.Value <= offenseLimit ||
                    (context.PlayingDefense && player.PlayerId == context.ControlledPlayer);
                if (includeInStandardFormation && formationCount < _formationSubjects.Length)
                {
                    _formationSubjects[formationCount++] = head;
                }
            }

            Vector3 controlledFocus = FollowFocus(context.ControlledPlayer, paused);
            Vector3? ballOwnerFocus = context.BallOwner is { } owner ? FollowFocus(owner, paused) : null;
            bool stepWhilePaused = paused && stepAdvance;
            float rigElapsed = stepWhilePaused ? 1f / Math.Max(1, _tickRate) : elapsed;
            bool rigPaused = paused && !stepWhilePaused;
            PlayCameraPose pose = _playCameraRig.Step(
                context,
                controlledFocus,
                ballOwnerFocus,
                _formationSubjects.AsSpan(0, formationCount),
                _allSubjects.AsSpan(0, allCount),
                distance,
                pitchDegrees,
                CameraAspect(),
                rigElapsed,
                snap: _snapCamera,
                paused: rigPaused);

            _cameraFocus = pose.LookTarget;
            _cameraOffset = pose.Position - pose.LookTarget;
            _cameraLookAhead = Vector3.Zero;
            _unshakenCameraBasis = pose.UnshakenBasis;
            _cameraInputFrame = _playCameraRig.CurrentInputFrame;
            Vector3 playShake = paused ? Vector3.Zero : CameraShake(elapsed);
            _camera.Projection = Camera3D.ProjectionType.Perspective;
            _camera.Fov = pose.FovDegrees;
            _camera.Position = pose.Position + playShake;
            _camera.LookAt(pose.LookTarget, Vector3.Up);
            _snapCamera = false;
            return;
        }

        int attackSign = (_playCameraContext?.AttackSign ?? 1) < 0 ? -1 : 1;
        Vector3 target;
        Vector3 lookAhead = new(5.5f * attackSign, 0.4f, 0);
        float fov = 52;
        float smoothingHz = 8;
        if (_cameraMode == ContactCameraMode.Ball && _ball.Visible)
        {
            target = _ball.Root.Position + Vector3.Up * 0.55f;
            fov = 58;
        }
        else
        {
            target = FollowFocus(_drivenPlayer, paused);
        }

        float pitch = Mathf.DegToRad(pitchDegrees);
        Vector3 offset = new(-Mathf.Cos(pitch) * distance * attackSign, Mathf.Sin(pitch) * distance, 0);
        if (!paused || _snapCamera || stepAdvance)
        {
            float smoothing = _snapCamera || stepAdvance ? 1 : 1 - Mathf.Exp(-smoothingHz * elapsed);
            _cameraFocus = _cameraFocus.Lerp(target, smoothing);
            _cameraOffset = _cameraOffset.Lerp(offset, 1);
            _cameraLookAhead = _cameraLookAhead.Lerp(lookAhead, 1);
        }

        Vector3 unshakenPosition = _cameraFocus + _cameraOffset;
        Vector3 lookTarget = _cameraFocus + _cameraLookAhead;
        _unshakenCameraBasis = new Transform3D(Basis.Identity, unshakenPosition).LookingAt(lookTarget, Vector3.Up).Basis;
        _cameraInputFrame = new CameraInputFrame(_unshakenCameraBasis, _unshakenCameraBasis, _unshakenCameraBasis, false, 0f);
        Vector3 shake = paused ? Vector3.Zero : CameraShake(elapsed);
        _camera.Projection = Camera3D.ProjectionType.Perspective;
        _camera.Fov = fov;
        _camera.Position = unshakenPosition + shake;
        _camera.LookAt(lookTarget, Vector3.Up);
        _snapCamera = false;
    }

    private PlayCameraContext? DefaultPlayCameraContext()
    {
        if (!_playMode || _current.Passing is not { } passing)
        {
            return null;
        }

        PlayerId controlled = _drivenPlayer ?? new PlayerId(1);
        Vector3? target = passing.Diagnostics.Target is { } passTarget && ActorFor(passTarget) is { } receiver
            ? receiver.Root.Position
            : null;
        Vector3? landing = passing.Ball.Phase == BallPhase.InFlight &&
            PassingVisualMath.IsFinite(passing.Diagnostics.PredictedLandingMeters)
            ? PracticeField.Point(passing.Diagnostics.PredictedLandingMeters)
            : null;
        return new PlayCameraContext(
            IsPreSnap: _current.Tick.Value == 0,
            PlayingDefense: PoseFor(_current, controlled)?.TeamId.Value == 2,
            ControlledPlayer: controlled,
            BallOwner: passing.Ball.Owner,
            BallPhase: passing.Ball.Phase,
            BallPosition: _ball.Root.Position,
            PassTargetPosition: target,
            PreSnapDistance: GameplayFeelConfig.Default.PreSnapDistanceMeters,
            PreSnapPitch: GameplayFeelConfig.Default.PreSnapPitchDegrees,
            SmoothingHz: GameplayFeelConfig.Default.CameraSmoothingHz,
            ShakeEnabled: false,
            ShakeIntensity: 0,
            IsDeadBall: _repEnded || passing.Ball.Phase is BallPhase.Dead or BallPhase.Grounded,
            PassOutcome: passing.Diagnostics.Outcome,
            PassLandingPosition: landing,
            BallOwnerIsDefense: passing.Ball.Owner is { } ballOwner && PoseFor(_current, ballOwner)?.TeamId.Value == 2);
    }

    private float CameraAspect()
    {
        Vector2 viewport = _camera.GetViewport().GetVisibleRect().Size;
        return Mathf.Max(1, viewport.X) / Mathf.Max(1, viewport.Y);
    }

    private Vector3 FollowFocus(PlayerId? player, bool paused)
    {
        if (player is not { } id || ActorFor(id) is not { } actor)
        {
            return Vector3.Zero;
        }

        Vector3 focus = actor.Root.Position + Vector3.Up * 1.1f;
        if (!paused && PoseFor(_current, id) is { } pose)
        {
            System.Numerics.Vector3 velocity = System.Numerics.Vector3.Lerp(
                PoseFor(_previous, id)?.VelocityMetersPerSecond ?? pose.VelocityMetersPerSecond,
                pose.VelocityMetersPerSecond, _poseAlpha);
            focus += (PracticeField.Point(velocity) * 0.14f).LimitLength(1.4f);
        }

        return focus;
    }

    private Vector3 CameraShake(float seconds)
    {
        if (_shakeTrauma <= 0 || _playCameraContext is not { ShakeEnabled: true } context)
        {
            return Vector3.Zero;
        }

        _shakeTime += seconds;
        _shakeTrauma = Mathf.Max(0, _shakeTrauma - seconds * 2.6f);
        float intensity = float.IsFinite(context.ShakeIntensity) ? Mathf.Clamp(context.ShakeIntensity, 0, 2) : 0;
        float amplitude = 0.13f * _shakeTrauma * _shakeTrauma * intensity;
        return new Vector3(0, Mathf.Sin(_shakeTime * 83), Mathf.Sin(_shakeTime * 107)) * amplitude;
    }

    private void UpdateSelectionLabels()
    {
        foreach ((PlayerId id, ContactActor actor) in _actors)
        {
            actor.SetSelected(id == _drivenPlayer);
            actor.ShowIdentity(!_playMode || id == _drivenPlayer || id == _explicitTarget);
        }
    }

    private void ProcessEvent(SimulationEvent simulationEvent, MatchSnapshot snapshot, SimulationEvent? preceding)
    {
        if (ContactAnimationPlan.IsContactEvent(simulationEvent.Kind) ||
            simulationEvent.Kind is SimulationEventKind.QuarterbackSacked or SimulationEventKind.HandoffCompleted)
        {
            _log.Add(FormattableString.Invariant(
                $"T{simulationEvent.Tick.Value,4}  {simulationEvent.Kind,-18} P{simulationEvent.PlayerId.Value}"));
            if (_log.Count > 8)
            {
                _log.RemoveAt(0);
            }
        }

        switch (simulationEvent.Kind)
        {
            case SimulationEventKind.PassPreparing:
                if (_actors.TryGetValue(simulationEvent.PlayerId, out ContactActor? preparing) &&
                    snapshot.Passing is { ScheduledTransitionTick: { } release } passing)
                {
                    preparing.PrepareThrow((float)(release.Value - simulationEvent.Tick.Value) / _tickRate,
                        passing.Diagnostics.Style, PassAnimationPlan.MovingClip(snapshot, simulationEvent.PlayerId));
                }

                break;
            case SimulationEventKind.PassReleased:
                if (_actors.TryGetValue(simulationEvent.PlayerId, out ContactActor? thrower))
                {
                    thrower.ReleaseThrow(snapshot.Passing?.Diagnostics.Style ?? PassStyle.Touch,
                        PassAnimationPlan.MovingClip(snapshot, simulationEvent.PlayerId));
                }

                break;
            case SimulationEventKind.TackleAttempted:
                if (_actors.TryGetValue(simulationEvent.PlayerId, out ContactActor? tackler))
                {
                    PlayerId? tackleCarrier = snapshot.Passing?.Ball.Owner ?? _lastReleasedOwner;
                    bool dive = ContactAnimationPlan.UseDiveTackle(snapshot, simulationEvent.PlayerId,
                        tackleCarrier);
                    ContactDiagnostics? diagnostics = snapshot.Contact?.Diagnostics;
                    bool hasAttempt = diagnostics?.LastTackler == simulationEvent.PlayerId;
                    bool missed = hasAttempt && diagnostics?.LastTackleOutcome == TackleOutcome.Missed;
                    bool power = hasAttempt && diagnostics?.LastClosingSpeedMetersPerSecond >= 4f;
                    tackler.PlayTackle(dive, protectFullClip: !missed, missed: missed, power: power);
                    if (tackleCarrier is { } target && !missed && _confirmedTackle == (tackler.PlayerId, target))
                    {
                        ApplyTackleImpulse(tackler.PlayerId, target, broken: false);
                    }
                }

                break;
            case SimulationEventKind.TackleMissed:
                if (ActorFor(simulationEvent.PlayerId) is { } missedTackler &&
                    missedTackler.Clips.Contains(ContactAnimationPlan.TackleMiss) &&
                    missedTackler.PlayingClip != ContactAnimationPlan.TackleMiss)
                {
                    missedTackler.PlayTackle(dive: false, missed: true);
                }

                break;
            case SimulationEventKind.TackleBroken:
                if (_actors.TryGetValue(simulationEvent.PlayerId, out ContactActor? carrier))
                {
                    bool completedPowerMove = snapshot.Contact?.CarrierMove is
                    {
                        Outcome: CarrierMoveOutcome.Broke,
                        Move: ContactActionKind.StiffArm or ContactActionKind.Truck,
                        Carrier: var moveCarrier
                    } && moveCarrier == carrier.PlayerId;
                    carrier.PlayBrokenTackle(completedPowerMove);
                    PlayerId? brokenTackler = preceding is { Kind: SimulationEventKind.TackleAttempted } attempt
                        ? attempt.PlayerId
                        : snapshot.Contact?.Diagnostics is { LastTackleOutcome: TackleOutcome.BrokenByCarrier } broken
                            ? broken.LastTackler
                            : _previous.Contact?.Diagnostics?.LastTackler;
                    if (brokenTackler is { } beat && beat != carrier.PlayerId &&
                        ActorFor(beat) is { } beaten)
                    {
                        beaten.PlayTackleRecoil();
                        ApplyTackleImpulse(beat, carrier.PlayerId, broken: true);
                    }

                    AddCameraShake(0.25f);
                }

                break;
            case SimulationEventKind.CarrierMoveStarted:
                if (ActorFor(simulationEvent.PlayerId) is { } mover &&
                    snapshot.Contact?.CarrierMove is { } started && started.Carrier == simulationEvent.PlayerId &&
                    started.StartedTick == simulationEvent.Tick)
                {
                    mover.PlayCarrierMove(started.Move, started.Side, CutDirection(simulationEvent.PlayerId, started.Side));
                }

                break;
            case SimulationEventKind.CarrierMoveFailed:
                ActorFor(simulationEvent.PlayerId)?.PlayTackleRecoil();
                break;
            case SimulationEventKind.CarrierGaveUp:
                // A dive or slide has no tackler. Let the authored landing finish at the committed spot.
                _gaveUp = (simulationEvent.Tick, simulationEvent.PlayerId);
                ActorFor(simulationEvent.PlayerId)?.PlayCarrierGiveUp(snapshot.Contact?.CarrierMove?.Move ??
                    ContactActionKind.None);
                break;
            case SimulationEventKind.CarrierDowned when _gaveUp == (simulationEvent.Tick, simulationEvent.PlayerId):
                break;
            case SimulationEventKind.CarrierDowned:
            case SimulationEventKind.QuarterbackSacked:
                StartPhysicsTackleFinish(simulationEvent.PlayerId, snapshot);

                float closingSpeed = snapshot.Contact?.Diagnostics?.LastClosingSpeedMetersPerSecond ?? 0;
                if (simulationEvent.Kind == SimulationEventKind.QuarterbackSacked)
                {
                    AddCameraShake(0.75f);
                }
                else if (closingSpeed >= 4)
                {
                    AddCameraShake(Mathf.Clamp(closingSpeed * 0.07f, 0.3f, 0.65f));
                }

                break;
            case SimulationEventKind.HandoffCompleted:
                {
                    ContactActor? receiver = ActorFor(simulationEvent.PlayerId);
                    ContactActor? giver = _lastReleasedOwner is { } giverId && giverId != simulationEvent.PlayerId
                        ? ActorFor(giverId)
                        : null;
                    Vector3? handoffPoint = _ball.Visible
                        ? _ball.Root.GlobalPosition
                        : giver is not null && receiver is not null
                            ? (giver.Root.GlobalPosition + Vector3.Up * (giver.Height * 0.56f))
                                .Lerp(receiver.Root.GlobalPosition + Vector3.Up * (receiver.Height * 0.54f), 0.5f)
                            : null;
                    receiver?.PlayHandoffTuck(handoffPoint);
                    if (giver is not null)
                    {
                        giver.PlayHandoffGive();
                        _handoffFollowThrough = (giver.PlayerId, simulationEvent.PlayerId, 0.40f, 0.40f);
                    }

                    _handoffCompletedThisRep = true;
                    break;
                }
            case SimulationEventKind.ContactEngaged:
                ActorFor(simulationEvent.PlayerId)?.PlayBlockEngage();
                int blocker = RosterIndex(simulationEvent.PlayerId);
                if (blocker >= 0 && _engagements[blocker] is { } pair && pair.Blocker == simulationEvent.PlayerId)
                {
                    ActorFor(pair.Defender)?.PlayBullRush();
                }

                break;
            case SimulationEventKind.BlockShed:
                PresentBlockShed(simulationEvent.PlayerId);
                break;
            case SimulationEventKind.CatchCompleted:
            case SimulationEventKind.Interception:
            case SimulationEventKind.PassDefended:
                if (_actors.TryGetValue(simulationEvent.PlayerId, out ContactActor? contestActor) &&
                    ContactAnimationPlan.ContestClip(simulationEvent.Kind) is { } contestClip)
                {
                    if (contestClip == ContactAnimationPlan.CatchElevated)
                    {
                        if (_playMode && _previous.Passing is { } pass)
                        {
                            contestActor.PlayCatch(pass.Ball.PositionMeters.Z,
                                _current.Passing?.Diagnostics.CatchKind ?? CatchKind.None);
                        }
                        else
                        {
                            contestActor.PlayCatchElevated();
                        }
                    }
                    else
                    {
                        contestActor.PlayPassBreakup();
                    }
                }

                break;
            default:
                break;
        }
    }

    /// <summary>
    /// Starts the target's reach while a committed pass is still in the air, timed to its estimated arrival (once
    /// per flight). The catch, drop or breakup events that follow keep deciding what the receiver does with it.
    /// </summary>
    private void AnticipateCatch()
    {
        if (_current.Passing is not { Ball.Phase: BallPhase.InFlight, Diagnostics.Target: { } target } passing ||
            _anticipatedCatch == (passing.PhaseStartedTick.Value, target) ||
            ActorFor(target) is not { } receiver || PoseFor(_current, target) is not { } pose)
        {
            return;
        }

        if (ContactAnimationPlan.CatchArrival(passing.Ball, pose, receiver.Height) is { } arrival &&
            receiver.AnticipateCatch(arrival.Seconds, arrival.BallHeight))
        {
            _anticipatedCatch = (passing.PhaseStartedTick.Value, target);
        }
    }

    private static PlayerId? ActiveProtector(PlayerId? player, MatchSnapshot snapshot) =>
        snapshot.Passing?.Ball.Owner == player ? player : null;

    private int RosterIndex(PlayerId player) =>
        _rosterIndices?.GetValueOrDefault(player, -1) ??
        (player.Value > 0 && player.Value <= _rosterActors.Length ? player.Value - 1 : -1);

    private ContactActor? ActorFor(PlayerId player)
    {
        int index = RosterIndex(player);
        return index >= 0 ? _rosterActors[index] : _actors.GetValueOrDefault(player);
    }

    private PlayerSnapshot? PoseFor(MatchSnapshot snapshot, PlayerId player)
    {
        int index = RosterIndex(player);
        return index >= 0 && index < snapshot.Players.Count && snapshot.Players[index].PlayerId == player
            ? snapshot.Players[index]
            : null;
    }

    private void IndexContactStates()
    {
        Array.Clear(_contacts);
        Array.Clear(_engagements);
        if (_current.Contact is not { } state)
        {
            return;
        }

        for (int i = 0; i < state.Players.Count; i++)
        {
            PlayerContactSnapshot contact = state.Players[i];
            int index = RosterIndex(contact.Player);
            if (index >= 0)
            {
                _contacts[index] = contact;
            }
        }

        for (int i = 0; i < state.Engagements.Count; i++)
        {
            EngagementSnapshot engagement = state.Engagements[i];
            int blocker = RosterIndex(engagement.Blocker);
            int defender = RosterIndex(engagement.Defender);
            if (blocker >= 0)
            {
                _engagements[blocker] ??= engagement;
            }

            if (defender >= 0)
            {
                _engagements[defender] ??= engagement;
            }
        }
    }

    private void ObserveTackle(IReadOnlyList<SimulationEvent> events)
    {
        if (_current.Contact?.Diagnostics is not { LastTackler: { } tackler } contact)
        {
            _confirmedTackle = null;
            return;
        }

        if (contact.LastTackleOutcome is TackleOutcome.Wrapped or TackleOutcome.DraggingCarrier &&
            _current.Passing?.Ball.Owner is { } carrier && ContactStatusFor(tackler) == ContactStatus.Wrapping &&
            ContactStatusFor(carrier) == ContactStatus.Wrapped)
        {
            _confirmedTackle = (tackler, carrier);
            return;
        }

        if (contact.LastTackleOutcome is TackleOutcome.Completed or TackleOutcome.Assisted)
        {
            foreach (SimulationEvent ev in events)
            {
                if (ev.Kind is SimulationEventKind.CarrierDowned or SimulationEventKind.QuarterbackSacked &&
                    ev.PlayerId != tackler)
                {
                    _confirmedTackle = (tackler, ev.PlayerId);
                    return;
                }
            }

            if (_confirmedTackle is { } prior && ContactStatusFor(prior.Carrier) == ContactStatus.Downed)
            {
                return;
            }
        }

        if (_confirmedTackle is { } active && _current.Passing?.Ball.Owner == active.Carrier &&
            ContactStatusFor(active.Tackler) == ContactStatus.Wrapping &&
            ContactStatusFor(active.Carrier) == ContactStatus.Wrapped)
        {
            return;
        }

        _confirmedTackle = null;
    }

    private ContactStatus ContactStatusFor(PlayerId player)
    {
        int index = RosterIndex(player);
        return index >= 0 ? _contacts[index].Status : ContactStatus.Open;
    }

    private void StartPhysicsTackleFinish(PlayerId carrierId, MatchSnapshot snapshot)
    {
        if (_tackleFinish is not null || ActorFor(carrierId) is not { } downedRunner ||
            PoseFor(_current, carrierId) is not { } hitRunner)
        {
            ActorFor(carrierId)?.PlayTakedownFall();
            return;
        }

        PlayerId? primaryTacklerId = _confirmedTackle is { } pair && pair.Carrier == carrierId
            ? pair.Tackler
            : snapshot.Contact?.Diagnostics?.LastTackler is { } diagTackler && diagTackler != carrierId
                ? diagTackler
                : null;

        // If diagnostics didn't name a tackler, find the closest opposing wrapping/contacting defender within 1.8m.
        if (primaryTacklerId is null)
        {
            float bestDistSq = 1.8f * 1.8f;
            for (int i = 0; i < _current.Players.Count; i++)
            {
                PlayerSnapshot candidate = _current.Players[i];
                if (candidate.PlayerId == carrierId || candidate.TeamId == hitRunner.TeamId)
                {
                    continue;
                }

                float dx = candidate.PositionMeters.X - hitRunner.PositionMeters.X;
                float dy = candidate.PositionMeters.Y - hitRunner.PositionMeters.Y;
                float dSq = dx * dx + dy * dy;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    primaryTacklerId = candidate.PlayerId;
                }
            }
        }

        ContactActor? primaryActor = primaryTacklerId is { } tid ? ActorFor(tid) : null;
        PlayerSnapshot? hitDefender = primaryTacklerId is { } tid2 ? PoseFor(_current, tid2) : null;
        PlayerSnapshot? incomingDefender = primaryTacklerId is { } tid3
            ? PoseFor(_previous, tid3) ?? hitDefender
            : null;
        PlayerSnapshot incomingRunner = PoseFor(_previous, carrierId) ?? hitRunner;

        // Gather any assisting/nearby tacklers (gang tackles!) so all colliding bodies participate physically.
        List<(ContactActor Actor, PlayerSnapshot Hit, PlayerSnapshot Incoming)>? extras = null;
        for (int i = 0; i < _current.Players.Count; i++)
        {
            PlayerSnapshot candidate = _current.Players[i];
            if (candidate.PlayerId == carrierId || candidate.PlayerId == primaryTacklerId ||
                candidate.TeamId == hitRunner.TeamId)
            {
                continue;
            }

            float dx = candidate.PositionMeters.X - hitRunner.PositionMeters.X;
            float dy = candidate.PositionMeters.Y - hitRunner.PositionMeters.Y;
            bool wrapping = ContactStatusFor(candidate.PlayerId) == ContactStatus.Wrapping;
            if ((wrapping || dx * dx + dy * dy < 1.35f * 1.35f) && ActorFor(candidate.PlayerId) is { } extraActor)
            {
                extras ??= new List<(ContactActor, PlayerSnapshot, PlayerSnapshot)>(2);
                extras.Add((extraActor, candidate, PoseFor(_previous, candidate.PlayerId) ?? candidate));
                if (extras.Count >= 2)
                {
                    break;
                }
            }
        }

        _tackleFinish = new TackleFollowThrough(
            primaryActor, downedRunner, hitDefender, hitRunner, incomingDefender, incomingRunner, extras,
            onTurfImpact: _turfSpray.EmitBurst);
    }

    private (SimulationTick Tick, PlayerId Player)? _gaveUp;
    private (long FlightTick, PlayerId Target)? _anticipatedCatch;

    /// <summary>World-space cut direction for a carrier move: the side of travel, or forward when no side applies.</summary>
    private Vector3 CutDirection(PlayerId carrier, float side)
    {
        if (PoseFor(_current, carrier) is not { } runner)
        {
            return Vector3.Zero;
        }

        System.Numerics.Vector3 velocity = runner.VelocityMetersPerSecond;
        var travel = new System.Numerics.Vector2(velocity.X, velocity.Y);
        if (travel.LengthSquared() < 0.01f)
        {
            travel = new System.Numerics.Vector2(MathF.Cos((float)runner.HeadingRadians), MathF.Sin((float)runner.HeadingRadians));
        }

        travel = System.Numerics.Vector2.Normalize(travel);
        System.Numerics.Vector2 cut = side == 0 ? travel : new System.Numerics.Vector2(travel.Y, -travel.X) * side;
        Vector3 world = PracticeField.Point(new System.Numerics.Vector3(cut, 0));
        world.Y = 0;
        return world.Normalized();
    }

    private void ApplyTackleImpulse(PlayerId tackler, PlayerId carrier, bool broken)
    {
        if (PoseFor(_current, tackler) is not { } defender || PoseFor(_current, carrier) is not { } runner)
        {
            return;
        }

        Vector3 across = PracticeField.Point(runner.PositionMeters - defender.PositionMeters);
        across.Y = 0f;
        across = across.Normalized();
        Vector3 runnerVelocity = PracticeField.Point(
            (PoseFor(_previous, carrier) ?? runner).VelocityMetersPerSecond);
        Vector3 defenderVelocity = PracticeField.Point(
            (PoseFor(_previous, tackler) ?? defender).VelocityMetersPerSecond);
        runnerVelocity.Y = defenderVelocity.Y = 0f;
        float closing = Mathf.Max(0f, (defenderVelocity - runnerVelocity).Dot(across));
        float reported = _current.Contact?.Diagnostics?.LastClosingSpeedMetersPerSecond ?? 0f;
        float speed = Mathf.Max(closing, reported);
        Vector3 momentum = runnerVelocity + defenderVelocity * 0.65f;
        Vector3 drive = momentum + across * 2.5f;
        ActorFor(carrier)?.ApplyContactImpulse(broken ? runnerVelocity + across * 1.7f : drive, speed);
        ActorFor(tackler)?.ApplyContactImpulse(broken ? runnerVelocity * 0.3f - across * 4f : drive, speed);
    }

    private (PlayerId Giver, PlayerId Receiver, float Intensity)? PresentHandoffHands()
    {
        (PlayerId Giver, PlayerId Receiver, float Intensity)? active = ResolveActiveHandoff();
        for (int index = 0; index < _rosterActors.Length; index++)
        {
            if (_rosterActors[index] is not { Hands: { } hands } actor)
            {
                continue;
            }

            if (active is { } handoff && handoff.Giver == actor.PlayerId)
            {
                hands.SetHandoffGive(ActorFor(handoff.Receiver), handoff.Intensity);
            }
            else if (active is { } receive && receive.Receiver == actor.PlayerId && !_handoffCompletedThisRep)
            {
                hands.SetHandoffReceive(ActorFor(receive.Giver), receive.Intensity);
            }
            else
            {
                hands.ClearHandoff();
            }
        }

        return active;
    }

    private (PlayerId Giver, PlayerId Receiver, float Intensity)? ResolveActiveHandoff()
    {
        if (_handoffFollowThrough is { RemainingSeconds: > 0f } follow)
        {
            float normalized = Mathf.Clamp(follow.RemainingSeconds / MathF.Max(0.01f, follow.DurationSeconds), 0f, 1f);
            return (follow.Giver, follow.Receiver, Mathf.SmoothStep(0f, 1f, normalized));
        }

        if (!_playMode || _repEnded || _handoffCompletedThisRep || _current.Tick.Value <= 0 ||
            _current.Passing?.Ball is not { Owner: { } owner } ball ||
            !_quarterbacks.Contains(owner) || ContactStatusFor(owner) == ContactStatus.Downed)
        {
            return null;
        }

        PlayerId? receiverId = _playActionBack ?? FindPreHandoffReceiver(owner);
        if (receiverId is not { } targetId || ContactStatusFor(targetId) == ContactStatus.Downed ||
            ActorFor(owner) is not { } qbActor || ActorFor(targetId) is not { } rbActor)
        {
            return null;
        }

        Vector3 delta = rbActor.Root.GlobalPosition - qbActor.Root.GlobalPosition;
        delta.Y = 0f;
        float distance = delta.Length();
        if (_playActionBack.HasValue)
        {
            if (_fakeMeshComplete || PoseFor(_current, owner) is not { } quarterback ||
                PoseFor(_current, targetId) is not { } back)
            {
                return null;
            }

            var offset = back.PositionMeters - quarterback.PositionMeters;
            float meshDistance = MathF.Sqrt(offset.X * offset.X + offset.Y * offset.Y);
            if (_fakeMeshEngaged &&
                (meshDistance >= FakeMeshReleaseMeters || ball.Phase == BallPhase.Preparing))
            {
                _fakeMeshComplete = true;
                rbActor.PlayHandoffTuck(qbActor.Root.GlobalPosition.Lerp(rbActor.Root.GlobalPosition, 0.5f) +
                    Vector3.Up * (rbActor.Height * 0.54f), isFake: true);
                return null;
            }

            _fakeMeshEngaged |= ball.Phase == BallPhase.Possessed && meshDistance <= FakeMeshEngageMeters;
        }

        if (ball.Phase != BallPhase.Possessed || distance > 2.25f)
        {
            return null;
        }

        float intensity = Mathf.Lerp(0.30f, 1f, 1f - Mathf.SmoothStep(1.05f, 2.25f, distance));
        return (owner, targetId, intensity);
    }

    private PlayerId? FindPreHandoffReceiver(PlayerId qbId)
    {
        if (_current.Intelligence is not { } intelligence)
        {
            return null;
        }

        bool isHandoffDecision = intelligence.BallDecision == DecisionTrace.Handoff;
        PlayerId? carryBack = null;
        TeamId? qbTeam = PoseFor(_current, qbId)?.TeamId;
        for (int i = 0; i < intelligence.Players.Count; i++)
        {
            PlayerAssignmentSnapshot row = intelligence.Players[i];
            if (row.Player == qbId && row.Decision == DecisionTrace.Handoff)
            {
                isHandoffDecision = true;
            }
            else if (row.Player != qbId && row.Kind == AssignmentKind.Carry &&
                     PoseFor(_current, row.Player)?.TeamId == qbTeam)
            {
                carryBack = row.Player;
            }
        }

        if (carryBack is not null)
        {
            return carryBack;
        }

        if (!isHandoffDecision || ActorFor(qbId) is not { } qbActor)
        {
            return null;
        }

        PlayerId? nearest = null;
        float nearestDistSq = float.PositiveInfinity;
        foreach (PlayerId backId in _runningBacks)
        {
            if (backId == qbId || PoseFor(_current, backId)?.TeamId != qbTeam || ActorFor(backId) is not { } backActor)
            {
                continue;
            }

            float distSq = qbActor.Root.GlobalPosition.DistanceSquaredTo(backActor.Root.GlobalPosition);
            if (distSq < nearestDistSq)
            {
                nearestDistSq = distSq;
                nearest = backId;
            }
        }

        return nearest;
    }

    private void PresentBlockShed(PlayerId defender)
    {
        if (ActorFor(defender) is not { } shedder)
        {
            return;
        }

        // The event names the shedder. Recover the released blocker from the prior commit only
        // when exactly one of the shedder's previous matchups ended.
        PlayerId? released = null;
        IReadOnlyList<EngagementSnapshot> active = _current.Contact?.Engagements ?? Array.Empty<EngagementSnapshot>();
        foreach (EngagementSnapshot pair in _previous.Contact?.Engagements ?? Array.Empty<EngagementSnapshot>())
        {
            if (pair.Defender != defender ||
                active.Any(retained => retained.Blocker == pair.Blocker && retained.Defender == defender))
            {
                continue;
            }

            if (released is not null)
            {
                released = null;
                break;
            }

            released = pair.Blocker;
        }

        if (released is { } blocker && PoseFor(_previous, blocker) is { } priorBlocker &&
            PoseFor(_previous, defender) is { } priorDefender)
        {
            Vector3 towardDefender = PracticeField.Point(priorDefender.PositionMeters - priorBlocker.PositionMeters);
            shedder.PlayBlockShed(towardDefender);
            int blockerIndex = RosterIndex(blocker);
            if (blockerIndex >= 0 && _engagements[blockerIndex] is null &&
                ContactStatusFor(blocker) is ContactStatus.Open or ContactStatus.Stumbled)
            {
                ActorFor(blocker)?.PlayBeatenBlock(towardDefender);
            }
        }
        else
        {
            shedder.PlayBlockShed();
        }
    }

    private void PresentMatchupMarker(PlayerId? drivenPlayer)
    {
        int index = drivenPlayer is { } id ? RosterIndex(id) : -1;
        if (index < 0 || _contacts[index].Status != ContactStatus.Engaged ||
            _rosterActors[index] is not { } controlled || _engagements[index] is not { } pair ||
            ActorFor(controlled.PlayerId == pair.Blocker ? pair.Defender : pair.Blocker) is not { } opponent)
        {
            HideMatchupMarker();
            return;
        }

        int advantage = MatchupAdvantage(pair, controlled.PlayerId);
        if (advantage != _shownMatchupAdvantage)
        {
            (string text, Color color) = advantage switch
            {
                > 0 => ("WINNING", MatchupWinning),
                < 0 => ("LOSING", MatchupLosing),
                _ => ("EVEN", MatchupEven)
            };
            _matchupMaterial.AlbedoColor = color;
            _matchupLeverage.Text = text;
            _matchupLeverage.Modulate = color;
            _shownMatchupAdvantage = advantage;
        }

        Vector3 ground = opponent.Root.Position;
        ground.Y = 0.044f;
        _matchupRing.Position = ground;
        _matchupRing.Visible = true;
        Vector3 side = Vector3.Up.Cross(ground - controlled.Root.Position).Normalized();
        _matchupLeverage.Position = ground + side * 0.82f + Vector3.Up * 0.21f;
        _matchupLeverage.Visible = true;
    }

    private void HideMatchupMarker()
    {
        _matchupRing.Visible = false;
        _matchupLeverage.Visible = false;
    }

    private static int MatchupAdvantage(EngagementSnapshot pair, PlayerId player) => pair.Leverage switch
    {
        EngagementLeverage.BlockerAdvantage => player == pair.Blocker ? 1 : -1,
        EngagementLeverage.DefenderAdvantage => player == pair.Defender ? 1 : -1,
        _ => 0
    };

    private void PresentContactPoses()
    {
        PlayerId? carrierId = _current.Passing?.Ball.Owner;
        for (int index = 0; index < _rosterActors.Length; index++)
        {
            if (_rosterActors[index] is not { } actor)
            {
                continue;
            }

            actor.SetEngagementPose(0f, 0f);
            PlayerHands? hands = actor.Hands;
            if (actor.InPhysicsTackle)
            {
                hands?.SetContact(null, ContactGrip.None);
                continue;
            }

            if (actor.InPairedFinish)
            {
                if (_tackleFinish is { } finish && finish.Defender == actor)
                {
                    actor.SetVisualYawTarget(VisualYawOffsetToward(actor, finish.Runner.Root.GlobalPosition, 0.60f));
                    hands?.SetContact(finish.Gripping ? finish.Runner : null,
                        finish.Gripping ? ContactGrip.Wrap : ContactGrip.None);
                }
                else
                {
                    hands?.SetContact(null, ContactGrip.None);
                }

                continue;
            }

            ContactStatus status = ContactStatusFor(actor.PlayerId);
            bool isConfirmedTackler = _confirmedTackle is { } tackle && tackle.Tackler == actor.PlayerId &&
                (ContactAnimationPlan.IsTackleContact(actor.PlayingClip) ||
                 status == ContactStatus.Wrapping);
            ContactActor? tackleTarget = isConfirmedTackler
                ? ActorFor(_confirmedTackle!.Value.Carrier)
                : status == ContactStatus.Wrapping && carrierId is { } liveCarrier && liveCarrier != actor.PlayerId
                    ? ActorFor(liveCarrier)
                    : null;

            if (tackleTarget is not null)
            {
                // Square the tackler's visual rig toward the carrier during wrap/dive without mutating Root.
                actor.SetVisualYawTarget(VisualYawOffsetToward(actor, tackleTarget.Root.GlobalPosition, 0.60f));
                if (hands is not null)
                {
                    ContactGrip grip = actor.PlayingClip == ContactAnimationPlan.TackleDive
                        ? ContactGrip.Dive
                        : ContactGrip.Wrap;
                    hands.SetContact(tackleTarget, grip, fitTacklePose: ContactAnimationPlan.IsTackleContact(actor.PlayingClip));
                }

                continue;
            }

            actor.SetVisualYawTarget(0f);
            if (_repEnded || status != ContactStatus.Engaged || _engagements[index] is not { } pair ||
                ActorFor(pair.Blocker == actor.PlayerId ? pair.Defender : pair.Blocker) is not { } opponent)
            {
                hands?.SetContact(null, ContactGrip.None);
                continue;
            }

            float lean = MatchupAdvantage(pair, actor.PlayerId) switch
            {
                > 0 => 0.13f,
                < 0 => 0.025f,
                _ => 0.075f
            };
            float yaw = VisualYawOffsetToward(actor, opponent.Root.GlobalPosition, 0.80f);
            actor.SetEngagementPose(yaw, lean);
            bool blocking = actor.PlayingClip is ContactAnimationPlan.BlockEngage or ContactAnimationPlan.BlockDrive or
                ContactAnimationPlan.BullRush or ContactAnimationPlan.BullRushDrive;
            hands?.SetContact(blocking ? opponent : null, blocking ? ContactGrip.Block : ContactGrip.None);
        }
    }

    private void PresentBodyPolish((PlayerId Giver, PlayerId Receiver, float Intensity)? activeHandoff)
    {
        PlayerId? ballOwner = _current.Passing?.Ball.Owner;
        Vector3? ballWorld = _ball.Visible ? _ball.Root.GlobalPosition : null;
        for (int index = 0; index < _rosterActors.Length; index++)
        {
            if (_rosterActors[index] is not { BodyPolish: { } polish } actor)
            {
                continue;
            }

            if (actor.InPairedFinish)
            {
                polish.SetUpperBodyFocus(null, 0f, 0f, 0f);
                polish.SetHeadLookTarget(null, 0f);
                continue;
            }

            // 1. Handoff giver (QB): pivot upper body and lean into the RB's midsection, eyes on RB.
            if (activeHandoff is { } handoff && handoff.Giver == actor.PlayerId &&
                ActorFor(handoff.Receiver) is { } rbActor)
            {
                Vector3 rbBelly = rbActor.Root.GlobalPosition + Vector3.Up * (rbActor.Height * 0.56f);
                polish.SetUpperBodyFocus(rbBelly, Mathf.DegToRad(38f), Mathf.DegToRad(14f), handoff.Intensity);
                polish.SetHeadLookTarget(rbActor.Root.GlobalPosition + Vector3.Up * (rbActor.Height * 0.72f),
                    handoff.Intensity);
                continue;
            }

            // 2. Pre-handoff receiver (RB): glance toward QB/ball before exchange.
            if (activeHandoff is { } receive && receive.Receiver == actor.PlayerId && !_handoffCompletedThisRep &&
                ActorFor(receive.Giver) is { } qbActor)
            {
                polish.SetUpperBodyFocus(null, 0f, 0f, 0f);
                polish.SetHeadLookTarget(qbActor.Root.GlobalPosition + Vector3.Up * (qbActor.Height * 0.65f),
                    0.75f * receive.Intensity);
                continue;
            }

            // 3. Active tackler wrap: square shoulders and keep eyes on the carrier.
            if (_confirmedTackle is { } tackle && tackle.Tackler == actor.PlayerId &&
                (ContactAnimationPlan.IsWrap(actor.PlayingClip) ||
                 ContactStatusFor(actor.PlayerId) == ContactStatus.Wrapping) &&
                ActorFor(tackle.Carrier) is { } carrierActor)
            {
                Vector3 carrierTorso = carrierActor.Root.GlobalPosition + Vector3.Up * (carrierActor.Height * 0.60f);
                polish.SetUpperBodyFocus(carrierTorso, Mathf.DegToRad(26f), Mathf.DegToRad(6f), 0.85f);
                polish.SetHeadLookTarget(carrierTorso, 0.90f);
                continue;
            }

            polish.SetUpperBodyFocus(null, 0f, 0f, 0f);

            // 4. General athletic awareness: ball carrier scans movement lane; others track the football.
            if (ballOwner == actor.PlayerId)
            {
                PlayerSnapshot? pose = PoseFor(_current, actor.PlayerId);
                Vector3 vel = pose is not null ? PracticeField.Point(pose.VelocityMetersPerSecond) : Vector3.Zero;
                Vector3 aheadDir = vel.LengthSquared() > 0.25f
                    ? vel.Normalized()
                    : actor.Root.GlobalBasis.Z.Normalized();
                Vector3 laneLook = actor.Root.GlobalPosition + aheadDir * 6f + Vector3.Up * (actor.Height * 0.82f);
                polish.SetHeadLookTarget(laneLook, 0.55f);
            }
            else if (ballWorld is { } ballPoint)
            {
                polish.SetHeadLookTarget(ballPoint, 0.68f);
            }
            else
            {
                polish.SetHeadLookTarget(null, 0f);
            }
        }
    }

    private static float VisualYawOffsetToward(ContactActor actor, Vector3 worldTarget, float maxRadians)
    {
        Vector3 toTarget = worldTarget - actor.Root.GlobalPosition;
        toTarget.Y = 0f;
        if (toTarget.LengthSquared() < 0.01f)
        {
            return 0f;
        }

        Vector3 local = actor.Root.GlobalBasis.Inverse() * toTarget;
        return Mathf.Clamp(Mathf.Atan2(local.X, local.Z), -maxRadians, maxRadians);
    }

    private void ApplyContactStates(IReadOnlyDictionary<PlayerId, PracticeMotion>? motions, PlayerId? carrier = null)
    {
        foreach (ContactActor actor in _actors.Values)
        {
            ApplyContactState(actor.PlayerId, motions, carrier);
        }
    }

    private void ApplyContactState(PlayerId? player, IReadOnlyDictionary<PlayerId, PracticeMotion>? motions,
        PlayerId? carrier = null)
    {
        if (player is not { } id || ActorFor(id) is not { } actor)
        {
            return;
        }

        int index = RosterIndex(id);
        PlayerContactSnapshot contact = index >= 0 && _contacts[index].Player == id
            ? _contacts[index]
            : new PlayerContactSnapshot(id, ContactStatus.Open, 1);
        EngagementSnapshot? engagement = !_repEnded && index >= 0 ? _engagements[index] : null;
        bool isCarrier = (carrier ?? _current.Passing?.Ball.Owner) == id;
        bool protect = _protectPlayer == id && isCarrier;
        float speed = motions is not null && motions.TryGetValue(id, out PracticeMotion motion)
            ? motion.Speed
            : PracticeField.Point(PoseFor(_current, id)?.VelocityMetersPerSecond ?? default).Length();
        bool linedUp = _playMode && (_current.Tick.Value == 0 || _setOnMarks?.Contains(id) == true);
        bool isOl = (linedUp && _offensiveLine.Contains(id)) || ContactRoles.IsLineBattleBlocker(_options, id);
        bool isDl = (linedUp && _defensiveLine.Contains(id)) || ContactRoles.IsLineBattleRusher(_options, id);
        actor.ApplyState(contact, protect, isCarrier, engagement, isOl, isDl, speed,
            preSnapReady: linedUp && !isOl && !isDl);
    }

    /// <summary>
    /// Players already standing on their formation marks while the rest of the unit is still breaking: they take their
    /// stance now instead of waiting for the whole unit (null clears it). Presentation only.
    /// </summary>
    public void SetPlayersOnMarks(IReadOnlySet<PlayerId>? players) => _setOnMarks = players;

    private bool ContactDebugVisible => _debugMode is ContactDebug.Contact or ContactDebug.All;

    private void UpdateDebugVisibility()
    {
        foreach (ContactActor actor in _actors.Values)
        {
            actor.SetDebugVisible(ContactDebugVisible);
        }

        if (!ContactDebugVisible)
        {
            _overlay.Visible = false;
        }
    }

    private void UpdateHud(MatchSnapshot current, bool paused, PlayerId? drivenPlayer, PlayerId? explicitTarget,
        CommandRejection rejection, string message, ContactIntent lastContact)
    {
        if (!_manageHud)
        {
            _status.Visible = false;
            _debug.Visible = false;
            _help.Visible = false;
            _tackleHint.Visible = false;
            return;
        }

        ContactBinding? binding = _bindings.FirstOrDefault(candidate => candidate.Player == drivenPlayer);
        string role = binding is null ? "–" : $"{binding.Label} · C{binding.Controller.Value}";
        string target = explicitTarget is { } selected ? $"P{selected.Value}" : "nearest";
        string owner = current.Passing is null
            ? "—"
            : current.Passing.Ball.Owner is { } ballOwner ? $"P{ballOwner.Value}" : "loose";
        ContactRepState rep = current.Contact?.Diagnostics?.RepState ?? ContactRepState.Live;
        string model = _actors.Values.Any(actor => actor.ShowingRig)
            ? $"Rig {ContactRigCount}/{_actors.Count}"
            : "Capsule fallback";
        string admission = rejection == CommandRejection.None ? string.Empty : $"  ·  Input rejected ({rejection})";
        string last = lastContact.Kind == ContactActionKind.None ? string.Empty : $"  ·  Sent {lastContact.Kind}";
        string protect = _protectPlayer is { } protector ? $"Protect P{protector.Value}" : "No protect";
        _status.Text = FormattableString.Invariant($"""
            Contact drill  ·  {ContactOptionsParser.Name(_options.Drill)}  ·  seed {_options.Seed}  ·  Tick {current.Tick.Value}  ·  {rep}
            Driving {role}  ·  Target {target}  ·  Ball {owner}  ·  {protect}  ·  {(paused ? "Paused" : "Running")}  ·  {_cameraMode} camera  ·  {_debugMode} debug  ·  {model}
            {message}{admission}{last}{(rep == ContactRepState.Ended ? "  ·  R rebuilds the rep" : string.Empty)}
            """);

        bool contactPage = _debugMode is ContactDebug.Contact or ContactDebug.All;
        bool logPage = _debugMode is ContactDebug.Log or ContactDebug.All;
        _debug.Visible = contactPage || logPage;
        if (!contactPage && !logPage)
        {
            _debug.Text = string.Empty;
        }
        else
        {
            var lines = new List<string>();
            if (contactPage && current.Contact is { } contact)
            {
                lines.Add("Committed contact projection:");
                int open = contact.Players.Count(player => player.Status == ContactStatus.Open);
                lines.Add($"  {contact.Players.Count} players · open {open} · ground rings use the contact profile radius");
                foreach (PlayerContactSnapshot player in contact.Players)
                {
                    bool relevant = player.Status != ContactStatus.Open ||
                        current.Passing?.Ball.Owner == player.Player;
                    if (!relevant)
                    {
                        continue;
                    }

                    float radius = ContactRoles.CollisionRadius(_options, player.Player);
                    lines.Add(FormattableString.Invariant(
                        $"  P{player.Player.Value,-2} {player.Status,-9} balance {player.Balance:F2}  r {radius:F2} m"));
                }

                lines.Add(FormattableString.Invariant(
                    $"Radii  QB {ContactRoles.QuarterbackRadius:F2}  RB {ContactRoles.RunningBackRadius:F2}  WR {ContactRoles.WideReceiverRadius:F2}  LB {ContactRoles.LinebackerRadius:F2}  OL {ContactRoles.OffensiveLinemanRadius:F2}  DL {ContactRoles.DefensiveLinemanRadius:F2}"));
                lines.Add(contact.Engagements.Count == 0
                    ? "Engagements: none"
                    : $"Engagements: {string.Join(", ", contact.Engagements.Select(engagement =>
                        $"P{engagement.Blocker.Value}->P{engagement.Defender.Value} {engagement.Leverage} t{engagement.StartedTick.Value}"))}");
                ContactDiagnostics? diagnostics = contact.Diagnostics;
                if (diagnostics is { } facts)
                {
                    string tackler = facts.LastTackler is { } lastTackler ? $"P{lastTackler.Value}" : "none";
                    lines.Add(FormattableString.Invariant(
                        $"Last tackle: {tackler} {facts.LastTackleOutcome} ({facts.LastTackleReason})  closing {facts.LastClosingSpeedMetersPerSecond:F1} m/s"));
                    lines.Add(
                        $"Contest: {facts.LastContestOutcome}  winner {(facts.LastContestWinner is { } winner ? $"P{winner.Value}" : "none")}  ·  " +
                        $"Fumble: {facts.LastFumbleReason} by {(facts.LastFumbleCarrier is { } fumbler ? $"P{fumbler.Value}" : "none")}  ·  " +
                        $"Recoverer {(facts.LastRecoverer is { } recoverer ? $"P{recoverer.Value}" : "none")}");
                }
            }

            if (logPage)
            {
                lines.Add("Interaction log (committed event order):");
                lines.AddRange(_log.Count == 0 ? ["  —"] : _log.Select(line => $"  {line}"));
            }

            _debug.Text = string.Join("\n", lines);
        }

        ContactDiagnostics? tackle = current.Contact?.Diagnostics;
        if (contactPage && tackle is { LastTackler: { } hintTackler } hint &&
            _actors.TryGetValue(hintTackler, out ContactActor? hintActor))
        {
            _tackleHint.Position = hintActor.Root.Position + Vector3.Up * (hintActor.Height + 0.95f);
            _tackleHint.Text = FormattableString.Invariant(
                $"Last tackle {hint.LastTackleOutcome} ({hint.LastTackleReason}) · {hint.LastClosingSpeedMetersPerSecond:F1} m/s");
            _tackleHint.Visible = true;
        }
        else
        {
            _tackleHint.Visible = false;
        }
    }

    private void DrawDebug(MatchSnapshot current)
    {
        if (!ContactDebugVisible)
        {
            return;
        }

        bool dirty = _debugMeshDirty || _debugTick != current.Tick.Value;
        Vector3 right = _camera.Basis.X;
        bool updateBars = dirty || right != _debugRight;
        _debugRight = right;
        for (int i = 0; i < _rosterActors.Length; i++)
        {
            if (_rosterActors[i] is not { } actor)
            {
                continue;
            }

            Vector3 position = actor.Root.Position;
            bool moved = position != _debugPositions[i];
            dirty |= moved;
            _debugPositions[i] = position;
            if (updateBars || moved)
            {
                actor.UpdateDebugBar(position + Vector3.Up * (actor.Height + 0.30f), right);
            }
        }

        if (!dirty)
        {
            return;
        }

        _debugTick = current.Tick.Value;
        _debugMeshDirty = false;
        _lines.ClearSurfaces();

        foreach (ContactActor actor in _actors.Values)
        {
            Material material = StatusMaterial(actor);
            _lines.SurfaceBegin(Mesh.PrimitiveType.Lines, material);
            DrawCircle(actor.Root.Position + Vector3.Up * 0.025f, actor.CollisionRadius);
            _lines.SurfaceEnd();
        }

        IReadOnlyList<EngagementSnapshot>? engagements = current.Contact?.Engagements;
        for (int i = 0; engagements is not null && i < engagements.Count; i++)
        {
            EngagementSnapshot engagement = engagements[i];
            if (ActorFor(engagement.Blocker) is not { } blocker || ActorFor(engagement.Defender) is not { } defender)
            {
                continue;
            }

            Material material = engagement.Leverage switch
            {
                EngagementLeverage.BlockerAdvantage => _engagementBlocker,
                EngagementLeverage.DefenderAdvantage => _engagementDefender,
                _ => _engagementNeutral
            };
            Vector3 from = blocker.Root.Position + Vector3.Up * 1.15f;
            Vector3 to = defender.Root.Position + Vector3.Up * 1.15f;
            _lines.SurfaceBegin(Mesh.PrimitiveType.Lines, material);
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

            _lines.SurfaceEnd();
        }

        if (_explicitTarget is { } target && _actors.TryGetValue(target, out ContactActor? targetActor))
        {
            _lines.SurfaceBegin(Mesh.PrimitiveType.Lines, _targetMaterial);
            DrawCircle(targetActor.Root.Position + Vector3.Up * 0.04f, 0.72f);
            _lines.SurfaceEnd();
        }

        _overlay.Visible = _lines.GetSurfaceCount() > 0;
    }

    private Material StatusMaterial(ContactActor actor)
    {
        int index = RosterIndex(actor.PlayerId);
        ContactStatus status = index >= 0 ? _contacts[index].Status : ContactStatus.Open;
        return status switch
        {
            ContactStatus.Downed => _circleDowned,
            ContactStatus.Stumbled => _circleStumble,
            ContactStatus.Wrapped or ContactStatus.Wrapping or ContactStatus.Engaged => _circleContact,
            _ => _circleOpen
        };
    }

    private void DrawCircle(Vector3 center, float radius)
    {
        const int segments = 30;
        Vector3 previous = center + new Vector3(radius, 0, 0);
        for (int index = 1; index <= segments; index++)
        {
            float angle = Mathf.Tau * index / segments;
            Vector3 next = center + new Vector3(Mathf.Cos(angle) * radius, 0, Mathf.Sin(angle) * radius);
            AddLine(previous, next);
            previous = next;
        }
    }

    private void AddLine(Vector3 from, Vector3 to)
    {
        _lines.SurfaceAddVertex(from);
        _lines.SurfaceAddVertex(to);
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

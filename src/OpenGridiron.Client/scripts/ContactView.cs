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
    private readonly Dictionary<PlayerId, ContactActor> _actors = [];
    private readonly Camera3D _camera;
    private readonly Label _status;
    private readonly Label _debug;
    private readonly Label _help;
    private readonly MeshInstance3D _overlay;
    private readonly ImmediateMesh _lines = new();
    private readonly Material _circleOpen = PracticeField.Material(new Color("#b9f6ca"));
    private readonly Material _circleEngaged = PracticeField.Material(new Color("#6fd0ff"));
    private readonly Material _circleContact = PracticeField.Material(new Color("#ffd166"));
    private readonly Material _circleStumble = PracticeField.Material(new Color("#ff9d5c"));
    private readonly Material _circleDowned = PracticeField.Material(new Color("#ff6b6b"));
    private readonly Material _engagementNeutral = PracticeField.Material(new Color("#d0d7de"));
    private readonly Material _engagementBlocker = PracticeField.Material(new Color("#6fd0ff"));
    private readonly Material _engagementDefender = PracticeField.Material(new Color("#ff8d7a"));
    private readonly Material _targetMaterial = PracticeField.Material(new Color("#ed8df5"));
    private readonly Label3D _tackleHint;
    private readonly PassingBallVisual _ball;
    private readonly Vector2 _halfExtents;
    private readonly bool _manageHud;
    private readonly bool _playMode;
    private readonly int _tickRate;
    private readonly HashSet<PlayerId> _offensiveLine = [];
    private readonly HashSet<PlayerId> _defensiveLine = [];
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
    private bool _repEnded;
    private Vector3 _cameraFocus;
    private bool _snapCamera = true;
    private bool _snapBall = true;
    private bool _capsuleMode;

    public ContactView(Node3D scene, MatchSnapshot initial, SimulationConfiguration configuration,
        ContactOptions options, ContactDebug debug, IReadOnlyList<ContactBinding> bindings, Color homeUniform,
        Color awayUniform, IReadOnlyDictionary<PlayerId, ContactPresentationProfile>? profiles = null,
        bool manageHud = true)
    {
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
        scene.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color("#cedff0"),
                AmbientLightEnergy = 0.6f
            }
        });
        scene.AddChild(new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-52, -32, 0),
            LightEnergy = 1.2f,
            ShadowEnabled = _playMode,
            DirectionalShadowMaxDistance = 90
        });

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

            var actor = new ContactActor(scene, pose,
                pose.TeamId.Value == 1 ? homeUniform : awayUniform, allowRig: true, height, radius, role);
            _actors.Add(pose.PlayerId, actor);
        }

        _ball = new PassingBallVisual(scene);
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
    public Basis CameraBasis => _camera.Basis;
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

    public void Reset(MatchSnapshot initial, ContactOptions options, IReadOnlyList<ContactBinding> bindings)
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
        _snapBall = true;
        _snapCamera = true;
        _lines.ClearSurfaces();
        _overlay.Visible = false;
        _tackleHint.Visible = false;
        _ball.Reset();
        foreach (ContactActor actor in _actors.Values)
        {
            actor.Reset();
            actor.SetPaused(false);
        }

        ApplyPoses(initial, initial, 1);
        UpdateSelectionLabels();
    }

    public void Commit(StepResult result, MatchSnapshot previous,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions, PlayerId? protectPlayer)
    {
        _previous = previous;
        _current = result.Snapshot;
        _protectPlayer = protectPlayer;
        _snapBall = previous.Tick.Value + 1 != result.Snapshot.Tick.Value;
        foreach ((PlayerId id, PracticeMotion motion) in motions)
        {
            if (_actors.TryGetValue(id, out ContactActor? actor))
            {
                actor.UpdateMotion(motion, snap: false);
            }
        }

        foreach (SimulationEvent simulationEvent in result.Events)
        {
            ProcessEvent(simulationEvent, result.Snapshot);
        }

        _repEnded = _current.Contact?.Diagnostics?.RepState == ContactRepState.Ended;
        if (_protectPlayer is { } protect && _current.Passing?.Ball.Owner != protect)
        {
            _protectPlayer = null;
        }
    }

    public void Present(MatchSnapshot previous, MatchSnapshot current, float alpha,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions, bool paused, PlayerId? drivenPlayer,
        PlayerId? explicitTarget, PlayerId? protectPlayer, CommandRejection rejection, string message,
        ContactIntent lastContact)
    {
        _previous = previous;
        _current = current;
        if (_drivenPlayer != drivenPlayer || _explicitTarget != explicitTarget)
        {
            _drivenPlayer = drivenPlayer;
            _explicitTarget = explicitTarget;
            UpdateSelectionLabels();
        }
        _protectPlayer = protectPlayer is { } protect && current.Passing?.Ball.Owner == protect ? protect : null;
        _repEnded = current.Contact?.Diagnostics?.RepState == ContactRepState.Ended;
        ApplyPoses(previous, current, alpha);
        ApplyContactStates(motions);
        foreach ((PlayerId id, PracticeMotion motion) in motions)
        {
            if (_actors.TryGetValue(id, out ContactActor? actor))
            {
                actor.UpdateMotion(motion, snap: false);
                actor.SetPaused(paused);
            }
        }

        if (_snapBall)
        {
            _ball.SetSnap();
        }

        _ball.Update(previous.Passing?.Ball, current.Passing?.Ball, alpha);
        _snapBall = false;
        UpdateHud(current, paused, drivenPlayer, explicitTarget, rejection, message, lastContact);
        DrawDebug(current);
    }

    public void UpdateMotion(IReadOnlyDictionary<PlayerId, PracticeMotion> motions, bool paused, bool snap)
    {
        foreach ((PlayerId id, PracticeMotion motion) in motions)
        {
            if (_actors.TryGetValue(id, out ContactActor? actor))
            {
                actor.UpdateMotion(motion, snap);
                actor.SetPaused(paused);
            }
        }
    }

    public void SetPaused(bool paused)
    {
        foreach (ContactActor actor in _actors.Values)
        {
            actor.SetPaused(paused);
        }
    }

    public void SelectDriven(PlayerId? player)
    {
        _drivenPlayer = player;
        UpdateSelectionLabels();
    }

    public void SetExplicitTarget(PlayerId? target)
    {
        _explicitTarget = target;
        UpdateSelectionLabels();
    }

    public void CycleCamera()
    {
        _cameraMode = ContactControls.NextCamera(_cameraMode);
        _snapCamera = true;
    }

    public void FollowCamera()
    {
        _cameraMode = ContactCameraMode.Follow;
        _snapCamera = true;
    }

    public void CycleDebug() => _debugMode = ContactOptionsParser.NextDebug(_debugMode);

    public void SetDebug(ContactDebug debug) => _debugMode = debug;

    public void ToggleModel()
    {
        _capsuleMode = !_capsuleMode;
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
        for (int index = 0; index < current.Players.Count; index++)
        {
            PlayerSnapshot to = current.Players[index];
            PlayerSnapshot from = index < previous.Players.Count ? previous.Players[index] : to;
            if (_actors.TryGetValue(to.PlayerId, out ContactActor? actor))
            {
                actor.UpdatePose(from, to, alpha);
            }
        }
    }

    public void TrackCamera(double seconds, float distance, float pitchDegrees, bool paused)
    {
        if (_cameraMode == ContactCameraMode.Overhead)
        {
            Vector2 viewport = _camera.GetViewport().GetVisibleRect().Size;
            _camera.Projection = Camera3D.ProjectionType.Orthogonal;
            _camera.Size = Math.Max(_halfExtents.Y, _halfExtents.X * viewport.Y / Math.Max(1, viewport.X)) * 2.12f;
            _camera.Position = new Vector3(0, Math.Max(85, _halfExtents.Length()), 0);
            _camera.LookAt(Vector3.Zero, Vector3.Forward);
            _snapCamera = false;
            return;
        }

        distance = float.IsFinite(distance) ? Mathf.Clamp(distance, 6, 25) : 11.5f;
        pitchDegrees = float.IsFinite(pitchDegrees) ? Mathf.Clamp(pitchDegrees, 20, 75) : 39;
        float pitch = Mathf.DegToRad(pitchDegrees);
        Vector3 target = _cameraMode == ContactCameraMode.Ball && _ball.Visible
            ? _ball.Root.Position + Vector3.Up * 0.55f
            : FollowFocus(paused);
        float horizon = Mathf.Cos(pitch) * distance;
        Vector3 offset = new(-horizon, Mathf.Sin(pitch) * distance, 0);
        float smoothing = _snapCamera ? 1 : 1 - Mathf.Exp(-8 * (float)Math.Clamp(seconds, 0, 0.1));
        _cameraFocus = _snapCamera ? target : _cameraFocus.Lerp(target, smoothing);
        _camera.Projection = Camera3D.ProjectionType.Perspective;
        _camera.Fov = _cameraMode == ContactCameraMode.Ball ? 58 : 52;
        _camera.Position = _cameraFocus + offset;
        _camera.LookAt(_cameraFocus + new Vector3(5.5f, 0.4f, 0), Vector3.Up);
        _snapCamera = false;
    }

    private Vector3 FollowFocus(bool paused)
    {
        Vector3 focus = _drivenPlayer is { } driven && _actors.TryGetValue(driven, out ContactActor? actor)
            ? actor.Root.Position + Vector3.Up * 1.1f
            : Vector3.Zero;
        if (!paused && _current.Players.Count > 0 && _drivenPlayer is { } player)
        {
            PlayerSnapshot? pose = _current.Players.FirstOrDefault(candidate => candidate.PlayerId == player);
            if (pose is not null)
            {
                focus += (PracticeField.Point(pose.VelocityMetersPerSecond) * 0.14f).LimitLength(1.4f);
            }
        }

        return focus;
    }

    private void UpdateSelectionLabels()
    {
        foreach ((PlayerId id, ContactActor actor) in _actors)
        {
            actor.SetSelected(id == _drivenPlayer);
            actor.ShowIdentity(!_playMode || id == _drivenPlayer || id == _explicitTarget);
        }
    }

    private void ProcessEvent(SimulationEvent simulationEvent, MatchSnapshot snapshot)
    {
        if (ContactAnimationPlan.IsContactEvent(simulationEvent.Kind))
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
                    snapshot.Passing?.ScheduledTransitionTick is { } release)
                {
                    preparing.PrepareThrow((float)(release.Value - simulationEvent.Tick.Value) / _tickRate);
                }

                break;
            case SimulationEventKind.PassReleased:
                if (_actors.TryGetValue(simulationEvent.PlayerId, out ContactActor? thrower))
                {
                    thrower.ReleaseThrow();
                }

                break;
            case SimulationEventKind.TackleAttempted:
                if (_actors.TryGetValue(simulationEvent.PlayerId, out ContactActor? tackler))
                {
                    tackler.PlayTackle(ContactAnimationPlan.UseDiveTackle(snapshot, simulationEvent.PlayerId,
                        snapshot.Passing?.Ball.Owner));
                }

                break;
            case SimulationEventKind.TackleBroken:
                if (_actors.TryGetValue(simulationEvent.PlayerId, out ContactActor? carrier))
                {
                    carrier.PlayBrokenTackle();
                }

                break;
            case SimulationEventKind.ContactEngaged:
                {
                    if (_actors.TryGetValue(simulationEvent.PlayerId, out ContactActor? blocker))
                    {
                        blocker.PlayBlockEngage();
                    }

                    EngagementSnapshot? engagement = FindEngagement(snapshot, simulationEvent.PlayerId);
                    if (engagement is { } active &&
                        _actors.TryGetValue(active.Defender, out ContactActor? defender))
                    {
                        defender.PlayBullRush();
                    }

                    break;
                }
            case SimulationEventKind.BlockShed:
                if (_actors.TryGetValue(simulationEvent.PlayerId, out ContactActor? shedder))
                {
                    shedder.PlayBlockShed();
                }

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
                            contestActor.PlayCatch(pass.Ball.PositionMeters.Z);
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

    private void ApplyContactStates(IReadOnlyDictionary<PlayerId, PracticeMotion> motions)
    {
        var contacts = new Dictionary<PlayerId, PlayerContactSnapshot>();
        foreach (PlayerContactSnapshot contact in _current.Contact?.Players ?? Array.Empty<PlayerContactSnapshot>())
        {
            contacts[contact.Player] = contact;
        }

        PlayerId? carrier = _current.Passing?.Ball.Owner;
        foreach ((PlayerId id, ContactActor actor) in _actors)
        {
            PlayerContactSnapshot contact = contacts.TryGetValue(id, out PlayerContactSnapshot value)
                ? value
                : new PlayerContactSnapshot(id, ContactStatus.Open, 1);
            EngagementSnapshot? engagement = FindEngagement(_current, id);
            bool protect = _protectPlayer == id && carrier == id;
            float speed = motions.TryGetValue(id, out PracticeMotion motion) ? motion.Speed : 0;
            bool linedUp = _playMode && _current.Tick.Value == 0;
            actor.ApplyState(contact, protect, carrier == id, engagement,
                linedUp && _offensiveLine.Contains(id) || ContactRoles.IsLineBattleBlocker(_options, id),
                linedUp && _defensiveLine.Contains(id) || ContactRoles.IsLineBattleRusher(_options, id), speed);
            bool debugVisible = _debugMode is ContactDebug.Contact or ContactDebug.All;
            actor.SetDebugVisible(debugVisible);
            if (debugVisible)
            {
                actor.UpdateDebugBar(actor.Root.Position + Vector3.Up * (actor.Height + 0.30f), _camera.Basis.X);
            }
        }
    }

    private static EngagementSnapshot? FindEngagement(MatchSnapshot snapshot, PlayerId player)
    {
        foreach (EngagementSnapshot engagement in snapshot.Contact?.Engagements ?? Array.Empty<EngagementSnapshot>())
        {
            if (engagement.Blocker == player || engagement.Defender == player)
            {
                return engagement;
            }
        }

        return null;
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
        _lines.ClearSurfaces();
        if (_debugMode == ContactDebug.Off)
        {
            _overlay.Visible = false;
            return;
        }

        if (_debugMode is ContactDebug.Log)
        {
            _overlay.Visible = false;
            return;
        }

        foreach (ContactActor actor in _actors.Values)
        {
            Material material = StatusMaterial(actor);
            _lines.SurfaceBegin(Mesh.PrimitiveType.Lines, material);
            DrawCircle(actor.Root.Position + Vector3.Up * 0.025f, actor.CollisionRadius);
            _lines.SurfaceEnd();
        }

        foreach (EngagementSnapshot engagement in current.Contact?.Engagements ?? Array.Empty<EngagementSnapshot>())
        {
            if (!_actors.TryGetValue(engagement.Blocker, out ContactActor? blocker) ||
                !_actors.TryGetValue(engagement.Defender, out ContactActor? defender))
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
        PlayerContactSnapshot? contact = _current.Contact?.Players
            .FirstOrDefault(candidate => candidate.Player == actor.PlayerId);
        return contact?.Status switch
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

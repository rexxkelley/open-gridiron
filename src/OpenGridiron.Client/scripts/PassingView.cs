// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Passing;
using NumericsVector2 = System.Numerics.Vector2;
using NumericsVector3 = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// M2 presentation: authority snapshots in, ball/actors/debug overlays out.
/// It never selects a catch, changes possession or advances the simulation on its own.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached nodes through the scene tree and reference-counts mesh resources.")]
internal sealed class PassingView
{
    private readonly Dictionary<PlayerId, PassingActor> _actors = [];
    private readonly Dictionary<PlayerId, RouteKind> _routes = [];
    private readonly Dictionary<PlayerId, IReadOnlyList<NumericsVector2>> _routePoints = [];
    private readonly Dictionary<PlayerId, NumericsVector3> _routeAnchors = [];
    private readonly Camera3D _camera;
    private readonly Label _status;
    private readonly Label _debug;
    private readonly Label _help;
    private readonly MeshInstance3D _overlay;
    private readonly ImmediateMesh _lines = new();
    private readonly Material _routeMaterial = PracticeField.Material(new Color("#6fd0ff"));
    private readonly Material _selectedRouteMaterial = PracticeField.Material(new Color("#ffd966"));
    private readonly Material _trailMaterial = PracticeField.Material(new Color("#fff0a6"));
    private readonly Material _predictionMaterial = PracticeField.Material(new Color("#ff9d5c"));
    private readonly Material _reachMaterial = PracticeField.Material(new Color("#9be8a6"));
    private readonly Label3D _predictionLabel;
    private readonly Node3D _catchPointMarker;
    private readonly StandardMaterial3D _catchPointMaterial;
    private readonly PassingBallVisual _ball;
    private readonly Vector2 _halfExtents;
    private readonly List<BallSnapshot> _trail = [];
    private readonly double _stepSeconds;
    private MatchSnapshot _previous;
    private MatchSnapshot _current;
    private PassingOptions _options;
    private CatchAttributes _catch;
    private PlayerId? _selectedReceiver;
    private PassingCameraMode _cameraMode = PassingCameraMode.Follow;
    private PassingDebug _debugMode;
    private Vector3 _cameraFocus;
    private bool _snapCamera = true;
    private bool _snapBall = true;
    private bool _capsuleMode;

    public PassingView(Node3D scene, MatchSnapshot initial, SimulationConfiguration configuration,
        PassingOptions options, PassingDebug debug, Color homeUniform, Color awayUniform)
    {
        _previous = initial;
        _current = initial;
        _options = options;
        _catch = options.Receiver ?? CatchAttributes.Reference;
        _debugMode = debug;
        var layout = new FieldLayout(configuration.Field);
        NumericsVector2 bounds = layout.PracticeHalfExtents(configuration.PracticeRunoffMeters);
        _halfExtents = new Vector2(bounds.X, bounds.Y);
        _stepSeconds = configuration.StepSeconds;

        _camera = new Camera3D { Name = "PassingCamera", Current = true, Far = 2000 };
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
        scene.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-55, -30, 0), LightEnergy = 1.2f });

        foreach (PlayerSnapshot pose in initial.Players)
        {
            var actor = new PassingActor(scene, pose, pose.TeamId.Value == 1 ? homeUniform : awayUniform,
                pose.PlayerId.Value <= 7);
            _actors.Add(pose.PlayerId, actor);
        }

        _ball = new PassingBallVisual(scene);
        _overlay = new MeshInstance3D { Name = "PassingDebug", Mesh = _lines, Visible = false };
        scene.AddChild(_overlay);
        _predictionLabel = new Label3D
        {
            Name = "PassPredictionLabel",
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            PixelSize = 0.018f,
            FontSize = 32,
            OutlineSize = 8,
            Modulate = new Color("#ffb27a"),
            Visible = false
        };
        scene.AddChild(_predictionLabel);

        _catchPointMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color("#ffd36e") with { A = 0.88f }
        };
        _catchPointMarker = new Node3D { Name = "PassingCatchPoint", Visible = false };
        _catchPointMarker.AddChild(new MeshInstance3D
        {
            Name = "CatchPointRing",
            Mesh = new TorusMesh { InnerRadius = 0.40f, OuterRadius = 0.54f, Rings = 24, RingSegments = 8 },
            Scale = new Vector3(1f, 0.22f, 1f),
            MaterialOverride = _catchPointMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        scene.AddChild(_catchPointMarker);

        var hud = new CanvasLayer { Name = "PassingHud" };
        scene.AddChild(hud);
        _status = AddLabel(hud, "Status", new Vector2(26, 20), 20);
        _debug = AddLabel(hud, "PassingDebugText", new Vector2(26, 128), 15);
        _help = AddLabel(hud, "PassingHelp", new Vector2(26, -92), 15);
        _help.AnchorTop = 1;
        _help.AnchorBottom = 1;
        _help.OffsetTop = -92;
        _help.Text =
            "Space/A Snap or throw     1–5 Receiver     Q/E Receiver     F/Y Style     I/J/K/L Placement     N Reset placement\n" +
            "T/D-pad up Route     G/D-pad down Snap style     R/Back Reset     C/X Camera     V/R3 Debug     B Model     P Pause     . Step\n" +
            "WASD/left stick Move     Shift/LB Sprint     Ctrl/L3 Hold facing     right stick Placement";
        BuildRoutes(initial);
        SelectReceiver(FirstReceiver());
        Reset(initial, options);
        UpdateSelectionLabels();
    }

    public IReadOnlyDictionary<PlayerId, PassingActor> Actors => _actors;
    public PassingBallVisual Ball => _ball;
    public Basis CameraBasis => _camera.Basis;
    public PassingCameraMode CameraMode => _cameraMode;
    public PassingDebug DebugMode => _debugMode;
    public PlayerId? SelectedReceiver => _selectedReceiver;
    public bool HasAnyRig => _actors.Values.Any(actor => actor.HasRig);
    public int M2RigCount => _actors.Values.Count(actor => actor.RigSource == "M2");
    public int M1RigCount => _actors.Values.Count(actor => actor.RigSource == "M1");
    public int UnboundClipCount => _actors.Values.Sum(actor => actor.UnboundClips.Count);
    public bool HasBallAsset => _ball.HasAsset;

    public void Reset(MatchSnapshot initial, PassingOptions options)
    {
        if (_actors.Count != initial.Players.Count)
        {
            throw new InvalidOperationException("Interactive reset must preserve the authoritative player count.");
        }

        _previous = initial;
        _current = initial;
        _options = options;
        _catch = options.Receiver ?? CatchAttributes.Reference;
        BuildRoutes(initial);
        _trail.Clear();
        _ball.Reset();
        _snapBall = true;
        _snapCamera = true;
        foreach (PassingActor actor in _actors.Values)
        {
            actor.Reset();
        }

        SetSelectedReceiver(FirstReceiver());
        ApplyPoses(initial, initial, 1);
        UpdateSelectionLabels();
    }

    public void Commit(StepResult result, MatchSnapshot previous, IReadOnlyDictionary<PlayerId, PracticeMotion> motions)
    {
        _previous = previous;
        _current = result.Snapshot;
        _snapBall = previous.Tick.Value + 1 != result.Snapshot.Tick.Value;
        foreach ((PlayerId id, PracticeMotion motion) in motions)
        {
            if (_actors.TryGetValue(id, out PassingActor? actor))
            {
                actor.UpdateMotion(motion, snap: false);
            }
        }

        foreach (SimulationEvent simulationEvent in result.Events)
        {
            if (_actors.TryGetValue(simulationEvent.PlayerId, out PassingActor? actor))
            {
                actor.OnEvent(simulationEvent, result.Snapshot.Passing, result.Snapshot.Tick, _stepSeconds);
            }
        }

        if (result.Snapshot.Passing is { } passing)
        {
            if (_trail.Count > 0 &&
                _trail[^1].PositionMeters is var last &&
                (last - passing.Ball.PositionMeters).Length() > 4)
            {
                _trail.Clear();
            }

            _trail.Add(passing.Ball);
            if (_trail.Count > 120)
            {
                _trail.RemoveAt(0);
            }
        }
    }

    public void Present(MatchSnapshot previous, MatchSnapshot current, float alpha,
        IReadOnlyDictionary<PlayerId, PracticeMotion> motions, bool paused, PassStyle style,
        NumericsVector2 placement, CommandRejection rejection, string message)
    {
        _previous = previous;
        _current = current;
        ApplyPoses(previous, current, alpha);
        foreach ((PlayerId id, PracticeMotion motion) in motions)
        {
            if (_actors.TryGetValue(id, out PassingActor? actor))
            {
                actor.UpdateMotion(motion, snap: false);
                actor.SetPaused(paused);
            }
        }

        if (_snapBall)
        {
            _ball.SetSnap();
        }

        PassingActor? owner = current.Passing?.Ball.Owner is { } ownerId ? _actors.GetValueOrDefault(ownerId) : null;
        _ball.Update(previous.Passing, current.Passing, current.Tick, alpha, _stepSeconds,
            owner?.Hands, owner?.PlayingClip, owner?.Height ?? 0);
        _snapBall = false;
        UpdateCatchPointCue(current, style, placement);
        UpdateHud(current, paused, style, placement, rejection, message);
        DrawDebug(current);
    }

    public bool CatchPointCueVisible => _catchPointMarker.Visible;

    private void UpdateCatchPointCue(MatchSnapshot current, PassStyle style, NumericsVector2 placement)
    {
        if (current.Passing is not { } passing)
        {
            _catchPointMarker.Visible = false;
            return;
        }

        Color styleColor = style switch
        {
            PassStyle.Lob => new Color("#7be3ff"),
            PassStyle.Bullet => new Color("#ff6f61"),
            _ => new Color("#ffd36e")
        };

        if (passing.Ball.Phase == BallPhase.InFlight)
        {
            NumericsVector3 anchor = passing.Diagnostics.AimMeters != default &&
                PassingVisualMath.IsFinite(passing.Diagnostics.AimMeters)
                ? passing.Diagnostics.AimMeters
                : passing.Diagnostics.PredictedLandingMeters;
            if (PassingVisualMath.IsFinite(anchor))
            {
                Vector3 pt = PracticeField.Point(anchor);
                _catchPointMarker.Position = new Vector3(pt.X, 0.048f, pt.Z);
                _catchPointMaterial.AlbedoColor = (passing.Diagnostics.Style switch
                {
                    PassStyle.Lob => new Color("#7be3ff"),
                    PassStyle.Bullet => new Color("#ff6f61"),
                    _ => new Color("#ffd36e")
                }) with
                { A = 0.90f };
                _catchPointMarker.Visible = true;
                return;
            }
        }
        else if (passing.Ball.Phase == BallPhase.Possessed && _selectedReceiver is { } recId)
        {
            PlayerSnapshot? receiver = current.Players.FirstOrDefault(p => p.PlayerId == recId);
            PlayerSnapshot? qb = current.Players.Count > 0 ? current.Players[0] : null;
            if (receiver is not null && qb is not null)
            {
                float nominalSpeed = style switch { PassStyle.Bullet => 24f, PassStyle.Lob => 11f, _ => 17f };
                float dist = NumericsVector2.Distance(
                    new(qb.PositionMeters.X, qb.PositionMeters.Y),
                    new(receiver.PositionMeters.X, receiver.PositionMeters.Y));
                float horizon = Math.Clamp(dist / nominalSpeed, 0.15f, 1.5f);
                NumericsVector3 projected = receiver.PositionMeters +
                    new NumericsVector3(placement.X, placement.Y, 0f) +
                    new NumericsVector3(receiver.VelocityMetersPerSecond.X * horizon * 0.8f,
                        receiver.VelocityMetersPerSecond.Y * horizon * 0.8f, 0f);
                Vector3 pt = PracticeField.Point(projected);
                _catchPointMarker.Position = new Vector3(pt.X, 0.048f, pt.Z);
                _catchPointMaterial.AlbedoColor = styleColor with { A = 0.84f };
                _catchPointMarker.Visible = true;
                return;
            }
        }

        _catchPointMarker.Visible = false;
    }

    public void UpdateMotion(IReadOnlyDictionary<PlayerId, PracticeMotion> motions, bool paused, bool snap)
    {
        foreach ((PlayerId id, PracticeMotion motion) in motions)
        {
            if (_actors.TryGetValue(id, out PassingActor? actor))
            {
                actor.UpdateMotion(motion, snap);
                actor.SetPaused(paused);
            }
        }
    }

    public void SetSelectedReceiver(PlayerId receiver)
    {
        if (!_actors.ContainsKey(receiver))
        {
            return;
        }

        _selectedReceiver = receiver;
        UpdateSelectionLabels();
    }

    public void SetPaused(bool paused)
    {
        foreach (PassingActor actor in _actors.Values)
        {
            actor.SetPaused(paused);
        }
    }

    public void SelectReceiver(PlayerId receiver) => SetSelectedReceiver(receiver);

    public void CycleCamera()
    {
        _cameraMode = PassingControls.NextCamera(_cameraMode);
        _snapCamera = true;
    }

    public void CycleDebug() => _debugMode = PassingControls.NextDebug(_debugMode);

    public void SetDebug(PassingDebug debug) => _debugMode = debug;

    public void ToggleModel()
    {
        _capsuleMode = !_capsuleMode;
        foreach (PassingActor actor in _actors.Values)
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
            if (_actors.TryGetValue(to.PlayerId, out PassingActor? actor))
            {
                actor.UpdatePose(from, to, alpha);
            }
        }
    }

    public void TrackCamera(double seconds, float distance, float pitchDegrees, bool paused)
    {
        if (!paused)
        {
            foreach (PassingActor actor in _actors.Values)
            {
                actor.AdvanceLean(seconds);
            }
        }

        if (_cameraMode == PassingCameraMode.Overhead)
        {
            Vector2 viewport = _camera.GetViewport().GetVisibleRect().Size;
            _camera.Projection = Camera3D.ProjectionType.Orthogonal;
            _camera.Size = Math.Max(_halfExtents.Y, _halfExtents.X * viewport.Y / viewport.X) * 2.12f;
            _camera.Position = new Vector3(0, Math.Max(85, _halfExtents.Length()), 0);
            _camera.LookAt(Vector3.Zero, Vector3.Forward);
            _snapCamera = false;
            return;
        }

        distance = float.IsFinite(distance) ? Mathf.Clamp(distance, 6, 25) : 11.5f;
        pitchDegrees = float.IsFinite(pitchDegrees) ? Mathf.Clamp(pitchDegrees, 20, 75) : 39;
        float pitch = Mathf.DegToRad(pitchDegrees);
        Vector3 target = _cameraMode == PassingCameraMode.Ball && _ball.Visible
            ? _ball.Root.Position + Vector3.Up * 0.55f
            : FollowFocus(paused);
        float horizon = Mathf.Cos(pitch) * distance;
        Vector3 offset = new(-horizon, Mathf.Sin(pitch) * distance, 0);
        float smoothing = _snapCamera ? 1 : 1 - Mathf.Exp(-8 * (float)Math.Clamp(seconds, 0, 0.1));
        _cameraFocus = _snapCamera ? target : _cameraFocus.Lerp(target, smoothing);
        _camera.Projection = Camera3D.ProjectionType.Perspective;
        _camera.Fov = _cameraMode == PassingCameraMode.Ball ? 58 : 52;
        _camera.Position = _cameraFocus + offset;
        _camera.LookAt(_cameraFocus + new Vector3(5.5f, 0.4f, 0), Vector3.Up);
        _snapCamera = false;
    }

    private Vector3 FollowFocus(bool paused)
    {
        Vector3 focus = _actors.TryGetValue(new PlayerId(1), out PassingActor? quarterback)
            ? quarterback.Root.Position + Vector3.Up * 1.1f
            : Vector3.Zero;
        if (!paused && _current.Players.Count > 0)
        {
            Vector3 velocity = PracticeField.Point(_current.Players[0].VelocityMetersPerSecond);
            focus += (velocity * 0.14f).LimitLength(1.4f);
        }

        return focus;
    }

    private void BuildRoutes(MatchSnapshot initial)
    {
        _routes.Clear();
        _routePoints.Clear();
        _routeAnchors.Clear();
        foreach (PlayerId receiver in PassingControls.Receivers(_options.PlayerCount))
        {
            PlayerSnapshot? pose = initial.Players.FirstOrDefault(player => player.PlayerId == receiver);
            if (pose is null)
            {
                continue;
            }

            RouteKind route = PassingDrill.RouteFor(_options, receiver);
            _routes.Add(receiver, route);
            _routeAnchors.Add(receiver, pose.PositionMeters);
            _routePoints.Add(receiver, PassingDrill.RouteWaypoints(route, pose.PositionMeters.Y));
        }
    }

    private PlayerId FirstReceiver()
    {
        foreach (PlayerId receiver in PassingControls.Receivers(_options.PlayerCount))
        {
            if (_actors.ContainsKey(receiver))
            {
                return receiver;
            }
        }

        return _actors.Keys.OrderBy(player => player.Value).FirstOrDefault(new PlayerId(1));
    }

    private void UpdateSelectionLabels()
    {
        foreach ((PlayerId id, PassingActor actor) in _actors)
        {
            actor.SetSelected(id == _selectedReceiver,
                _routes.TryGetValue(id, out RouteKind route) ? PassingOptionsParser.Name(route) : null);
        }
    }

    private void UpdateHud(MatchSnapshot current, bool paused, PassStyle style, NumericsVector2 placement,
        CommandRejection rejection, string message)
    {
        PassingSnapshot? passing = current.Passing;
        string phase = passing is null ? "no passing state" : passing.Ball.Phase.ToString();
        string owner = passing?.Ball.Owner is { } ballOwner ? $"P{ballOwner.Value}" : "none";
        string transition = passing?.ScheduledTransitionTick is { } scheduled
            ? scheduled.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : "none";
        string receiver = _selectedReceiver is { } selected ? $"P{selected.Value}" : "–";
        string route = _selectedReceiver is { } routeReceiver && _routes.TryGetValue(routeReceiver, out RouteKind kind)
            ? PassingOptionsParser.Name(kind)
            : "–";
        string admission = rejection == CommandRejection.None ? string.Empty : $"  ·  Input rejected ({rejection})";
        string model = _actors.Values.Any(actor => actor.ShowingRig) ? "Rig" : "Capsule fallback";
        _status.Text = FormattableString.Invariant($"""
            Passing drill  ·  {PassingOptionsParser.Name(_options.Snap)}  ·  Tick {current.Tick.Value}  ·  {phase}  ·  Ball owner {owner}
            Receiver {receiver} {route}  ·  {PassingOptionsParser.Name(style)}  ·  Placement ({placement.X:+0.0;-0.0;0.0}, {placement.Y:+0.0;-0.0;0.0}) m  ·  {message}{admission}
            {(paused ? "Paused" : "Running")}  ·  {_cameraMode} camera  ·  {_debugMode} debug  ·  {model}
            """);
        _debug.Visible = _debugMode != PassingDebug.Off;
        if (_debugMode != PassingDebug.Off && passing is { } facts)
        {
            PassDiagnostics diagnostics = facts.Diagnostics;
            BallSnapshot ball = facts.Ball;
            _debug.Text = FormattableString.Invariant($"""
                Ball {PhaseName(ball.Phase)}  pos ({ball.PositionMeters.X:F1}, {ball.PositionMeters.Y:F1}, {ball.PositionMeters.Z:F1})  speed {ball.VelocityMetersPerSecond.Length():F1} m/s  spin {ball.AngularVelocityRadiansPerSecond.Length():F1} rad/s  transition {transition}
                Aim ({diagnostics.AimMeters.X:F1}, {diagnostics.AimMeters.Y:F1})  landing ({diagnostics.PredictedLandingMeters.X:F1}, {diagnostics.PredictedLandingMeters.Y:F1})  flight {diagnostics.FlightSeconds:F2}s  closest {diagnostics.ClosestApproachMeters:F2} m
                Outcome {diagnostics.Outcome}  reason {diagnostics.Reason}  catch {diagnostics.CatchKind}  target {(diagnostics.Target is { } target ? $"P{target.Value}" : "none")}
                Rigs M2 {M2RigCount} / M1 {M1RigCount}  ·  ball {_ball.Source}  ·  trail {_trail.Count}  ·  routes {string.Join(", ", _routes.Select(pair => $"P{pair.Key.Value}:{pair.Value}"))}
                """);
        }

        if (_debugMode == PassingDebug.Off)
        {
            _debug.Text = string.Empty;
        }

        _predictionLabel.Visible = _debugMode is PassingDebug.Ball or PassingDebug.All && passing is not null &&
            diagnosticsVisible(passing.Diagnostics) && ballVisible(current);
    }

    private static bool diagnosticsVisible(PassDiagnostics diagnostics) =>
        diagnostics.FlightSeconds > 0 && PassingVisualMath.IsFinite(diagnostics.PredictedLandingMeters) &&
        PassingVisualMath.IsFinite(diagnostics.ReleasePositionMeters);

    private static bool ballVisible(MatchSnapshot current) => current.Passing is not null;

    private void DrawDebug(MatchSnapshot current)
    {
        _lines.ClearSurfaces();
        if (_debugMode == PassingDebug.Off)
        {
            _overlay.Visible = false;
            _predictionLabel.Visible = false;
            return;
        }

        if (_debugMode is PassingDebug.Route or PassingDebug.All)
        {
            DrawRoutes();
        }

        if (_debugMode is PassingDebug.Ball or PassingDebug.All)
        {
            DrawTrail();
            DrawPrediction(current);
        }

        if (_debugMode is PassingDebug.Reach or PassingDebug.All)
        {
            DrawReach();
        }

        _overlay.Visible = _lines.GetSurfaceCount() > 0;
    }

    private void DrawRoutes()
    {
        foreach ((PlayerId receiver, IReadOnlyList<NumericsVector2> points) in _routePoints)
        {
            if (points.Count == 0 || !_routeAnchors.TryGetValue(receiver, out NumericsVector3 anchor))
            {
                continue;
            }

            Material material = receiver == _selectedReceiver ? _selectedRouteMaterial : _routeMaterial;
            _lines.SurfaceBegin(Mesh.PrimitiveType.Lines, material);
            NumericsVector3 previous = anchor with { Z = 0.04f };
            Vector3 previousPoint = PracticeField.Point(previous);
            foreach (NumericsVector2 waypoint in points)
            {
                NumericsVector3 next = anchor + new NumericsVector3(waypoint.X, waypoint.Y, 0.04f);
                Vector3 nextPoint = PracticeField.Point(next);
                AddLine(previousPoint, nextPoint);
                previousPoint = nextPoint;
            }

            _lines.SurfaceEnd();
        }
    }

    private void DrawTrail()
    {
        if (_trail.Count < 2)
        {
            return;
        }

        _lines.SurfaceBegin(Mesh.PrimitiveType.Lines, _trailMaterial);
        for (int index = 1; index < _trail.Count; index++)
        {
            if (PassingVisualMath.IsFinite(_trail[index - 1].PositionMeters) &&
                PassingVisualMath.IsFinite(_trail[index].PositionMeters))
            {
                AddLine(PracticeField.Point(_trail[index - 1].PositionMeters),
                    PracticeField.Point(_trail[index].PositionMeters));
            }
        }

        _lines.SurfaceEnd();
    }

    private void DrawPrediction(MatchSnapshot current)
    {
        if (current.Passing is not { } passing)
        {
            return;
        }

        PassDiagnostics diagnostics = passing.Diagnostics;
        if (!diagnosticsVisible(diagnostics))
        {
            _predictionLabel.Visible = false;
            return;
        }

        Vector3 release = PracticeField.Point(diagnostics.ReleasePositionMeters);
        Vector3 landing = PracticeField.Point(diagnostics.PredictedLandingMeters);
        _lines.SurfaceBegin(Mesh.PrimitiveType.Lines, _predictionMaterial);
        AddLine(release, landing);
        AddLine(landing + new Vector3(-1, 0, 0), landing + new Vector3(1, 0, 0));
        AddLine(landing + new Vector3(0, 0, -1), landing + new Vector3(0, 0, 1));
        AddLine(release + Vector3.Up * 0.15f, release + Vector3.Down * 0.15f);
        _lines.SurfaceEnd();
        _predictionLabel.Position = landing + Vector3.Up * 0.55f;
        _predictionLabel.Text = FormattableString.Invariant(
            $"Prediction {diagnostics.FlightSeconds:F2}s · {diagnostics.Outcome}");
        _predictionLabel.Visible = true;
    }

    private void DrawReach()
    {
        _lines.SurfaceBegin(Mesh.PrimitiveType.Lines, _reachMaterial);
        foreach (PlayerId receiver in PassingControls.Receivers(_options.PlayerCount))
        {
            if (!_actors.TryGetValue(receiver, out PassingActor? actor))
            {
                continue;
            }

            Vector3 center = actor.Root.Position;
            foreach (float height in new[] { 0.8f, 1.4f, 2.0f })
            {
                DrawCircle(center + Vector3.Up * height, _catch.ReachMeters);
            }

            AddLine(center + Vector3.Up * 0.5f, center + Vector3.Up * 2.2f);
        }

        _lines.SurfaceEnd();
    }

    private void DrawCircle(Vector3 center, float radius)
    {
        const int segments = 28;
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

    private static string PhaseName(BallPhase phase) => phase.ToString();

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

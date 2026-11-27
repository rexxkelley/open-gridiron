// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached nodes through the scene tree and reference-counts mesh resources.")]
internal sealed class PracticeView
{
    private readonly Dictionary<PlayerId, Node3D> _players = [];
    private readonly Camera3D _camera;
    private readonly Label _status;
    private readonly Label _debug;
    private readonly Node3D _controlledCapsule;
    private readonly MeshInstance3D _vectors;
    private readonly ImmediateMesh _vectorMesh = new();
    private readonly Material _headingMaterial = PracticeField.Material(Colors.Gold);
    private readonly Material _velocityMaterial = PracticeField.Material(Colors.Aqua);
    private readonly Material _desiredMaterial = PracticeField.Material(new Color("#ed8df5"));
    private readonly PracticeRig? _rig;
    private readonly Vector2 _halfExtents;
    private bool _overview;
    private bool _showVectors;
    private bool _capsule;
    private bool _snapCamera = true;
    private Vector3 _cameraFocus;
    private Vector3 _targetFocus;
    private Vector3 _focusVelocity;

    public PracticeView(Node3D scene, MatchSnapshot initial, SimulationConfiguration configuration, bool locomotion,
        Color homeUniform, Color awayUniform)
    {
        var bounds = new FieldLayout(configuration.Field).PracticeHalfExtents(configuration.PracticeRunoffMeters);
        _halfExtents = new Vector2(bounds.X, bounds.Y);
        _overview = !locomotion;
        _camera = new Camera3D { Name = "FieldCamera", Current = true, Far = 2000 };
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

        var home = new CapsuleMesh { Radius = 0.36f, Height = 1.85f, Material = PracticeField.Material(PracticeField.HomeColor) };
        var away = (CapsuleMesh)home.Duplicate();
        away.Material = PracticeField.Material(PracticeField.AwayColor);
        var front = new BoxMesh { Size = new Vector3(0.22f, 0.15f, 0.24f), Material = PracticeField.Material(Colors.White) };
        foreach (PlayerSnapshot pose in initial.Players)
        {
            var root = new Node3D { Name = $"Player{pose.PlayerId.Value}" };
            scene.AddChild(root);
            _players.Add(pose.PlayerId, root);
            var capsule = new Node3D { Name = "Capsule" };
            root.AddChild(capsule);
            capsule.AddChild(new MeshInstance3D
            {
                Mesh = pose.TeamId.Value == 1 ? home : away,
                Position = new Vector3(0, 0.925f, 0)
            });
            capsule.AddChild(new MeshInstance3D { Mesh = front, Position = new Vector3(0, 1.35f, 0.36f) });
            bool controlled = pose.PlayerId == PracticeDrill.Player;
            if (controlled)
            {
                _rig = locomotion ? PracticeRig.Attach(root, pose.TeamId.Value == 1 ? homeUniform : awayUniform) : null;
                if (locomotion)
                {
                    root.AddChild(new MeshInstance3D
                    {
                        Name = "GroundShadow",
                        Position = Vector3.Up * 0.007f,
                        Mesh = new CylinderMesh
                        {
                            TopRadius = 0.34f,
                            BottomRadius = 0.34f,
                            Height = 0.004f,
                            Material = new StandardMaterial3D
                            {
                                AlbedoColor = new Color(0.01f, 0.02f, 0.02f, 0.40f),
                                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
                            }
                        },
                        Scale = new Vector3(1, 1, 0.72f)
                    });
                }
            }

            root.AddChild(new Label3D
            {
                Text = controlled ? "▼ 1" : $"{pose.PlayerId.Value}",
                Position = new Vector3(0, 2.32f, 0),
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                PixelSize = controlled ? 0.012f : 0.010f,
                FontSize = 44,
                OutlineSize = 9,
                Modulate = controlled ? new Color("#fff396") : Colors.White
            });
        }

        _controlledCapsule = _players[PracticeDrill.Player].GetNode<Node3D>("Capsule");
        UpdateModelVisibility();
        _vectors = new MeshInstance3D { Mesh = _vectorMesh, Visible = false };
        scene.AddChild(_vectors);

        var hud = new CanvasLayer { Name = "Hud" };
        scene.AddChild(hud);
        _status = new Label { Name = "Status", Position = new Vector2(26, 22) };
        _status.AddThemeFontSizeOverride("font_size", 21);
        hud.AddChild(_status);
        _debug = new Label { Name = "MovementDebug", Position = new Vector2(26, 83), Visible = false };
        _debug.AddThemeFontSizeOverride("font_size", 16);
        hud.AddChild(_debug);
        var help = new Label
        {
            OffsetLeft = 26,
            OffsetTop = -83,
            AnchorTop = 1,
            AnchorBottom = 1,
            Text = "WASD / Arrows · Move     Shift · Sprint     Ctrl · Hold facing     P · Pause     . · Step     R · Reset\n" +
                "C · Camera     V · Movement debug     B · Model     1–5 · Profile     0 · Authored profile\n" +
                "Stick · Move     LB · Sprint     L3 · Hold facing     Start · Pause     RB · Step     Back · Reset     X · Camera     Y · Profile"
        };
        hud.AddChild(help);
        foreach (var label in new[] { _status, _debug, help })
        {
            label.AddThemeColorOverride("font_outline_color", new Color("#101b21"));
            label.AddThemeConstantOverride("outline_size", 7);
        }
    }

    public Basis CameraBasis => _camera.Basis;
    public IReadOnlyDictionary<PlayerId, Node3D> Players => _players;
    public bool HasRig => _rig is not null;
    public bool ShowingRig => _rig?.Visible == true;

    public void ToggleCamera()
    {
        _overview = !_overview;
        _snapCamera = true;
    }
    public void ToggleVectors() => _showVectors = !_showVectors;

    public void ToggleModel()
    {
        _capsule = !_capsule;
        UpdateModelVisibility();
    }

    private void UpdateModelVisibility()
    {
        _controlledCapsule.Visible = _capsule || _rig is null;
        if (_rig is not null)
        {
            _rig.Visible = !_capsule;
        }
    }

    public void UpdateMotion(PracticeMotion motion, bool paused, bool snap)
    {
        _rig?.Update(motion, snap);
        _rig?.SetPaused(paused);
    }

    public void SetPaused(bool paused) => _rig?.SetPaused(paused);

    public void SetAthleteHeight(float heightMeters)
    {
        _rig?.SetHeight(heightMeters);
        _snapCamera = true;
    }

    public void Present(MatchSnapshot previous, MatchSnapshot current, float alpha, PracticeMotion motion,
        PlayerPhysicalProperties physical, string profile, bool paused, MoveIntent desired, CommandRejection rejection)
    {
        ApplyPoses(previous, current, alpha);
        _targetFocus = _players[PracticeDrill.Player].Position;
        PlayerSnapshot controlled = current.Players[0];
        _focusVelocity = PracticeField.Point(controlled.VelocityMetersPerSecond);
        DrawVectors(_targetFocus, controlled, desired);
        string admission = rejection == CommandRejection.None ? "" : $"  ·  Input rejected ({rejection})";
        string facing = desired.KeepFacing ? "  ·  Facing locked" : "";
        string model = ShowingRig ? "Rig" : HasRig ? "Capsule" : "Capsule fallback";
        _status.Text = FormattableString.Invariant(
            $"{profile}  ·  {motion.Speed:F2} m/s  ·  {_rig?.Playing ?? motion.SelectGait()}{facing}\n{(paused ? "Paused" : "Running")}  ·  Tick {current.Tick.Value}  ·  {model}{admission}");
        _debug.Visible = _showVectors;
        if (_showVectors)
        {
            var velocity = controlled.VelocityMetersPerSecond;
            string desiredDirection = Direction(desired.Longitudinal, desired.Lateral);
            string velocityDirection = Direction(velocity.X, velocity.Y);
            string animation = ShowingRig ? _rig!.Playing ?? "Idle" : "–";
            string simulation = profile == "M0 parity practice" ? "M0 fixture" : "Simulation";
            _debug.Text = FormattableString.Invariant($"""
                {simulation}  ·  Run / sprint cap {physical.MaxSpeedMetersPerSecond:F1} / {physical.MaxSprintSpeedMetersPerSecond:F1} m/s  ·  Δspeed/dt {motion.SpeedChangePerSecond:+0.00;-0.00;0.00} m/s²
                Facing {controlled.HeadingRadians * 180 / Math.PI:F0}°  ·  Desired {desiredDirection}  ·  Velocity {velocityDirection}  ·  Clip {animation}
                Gold  Facing     Magenta  Desired     Cyan  Velocity
                """);
        }
    }

    public void TrackCamera(double seconds, float distance, float pitchDegrees, bool paused)
    {
        if (!paused)
        {
            _rig?.AdvanceLean(seconds);
        }

        if (_overview)
        {
            Vector2 viewport = _camera.GetViewport().GetVisibleRect().Size;
            _camera.Projection = Camera3D.ProjectionType.Orthogonal;
            _camera.Size = Math.Max(_halfExtents.Y, _halfExtents.X * viewport.Y / viewport.X) * 2.12f;
            _camera.Position = new Vector3(0, Math.Max(85, _halfExtents.Length()), 0);
            _camera.LookAt(Vector3.Zero, Vector3.Forward);
        }
        else
        {
            distance = float.IsFinite(distance) ? Mathf.Clamp(distance, 6, 25) : 11.5f;
            pitchDegrees = float.IsFinite(pitchDegrees) ? Mathf.Clamp(pitchDegrees, 20, 75) : 39;
            Vector3 lead = paused ? Vector3.Zero : (_focusVelocity * 0.16f).LimitLength(1.5f);
            Vector3 target = _targetFocus + lead + Vector3.Up * 0.9f;
            _cameraFocus = _snapCamera
                ? target
                : _cameraFocus.Lerp(target, 1 - Mathf.Exp(-8 * (float)Math.Clamp(seconds, 0, 0.1)));

            float pitch = Mathf.DegToRad(pitchDegrees);
            _camera.Projection = Camera3D.ProjectionType.Perspective;
            _camera.Fov = 52;
            _camera.Position = _cameraFocus + new Vector3(0, Mathf.Sin(pitch), Mathf.Cos(pitch)) * distance;
            _camera.LookAt(_cameraFocus, Vector3.Up);
        }

        _snapCamera = false;
    }

    public void ApplyPoses(MatchSnapshot previous, MatchSnapshot current, float alpha)
    {
        for (int i = 0; i < current.Players.Count; i++)
        {
            PlayerSnapshot from = previous.Players[i];
            PlayerSnapshot to = current.Players[i];
            Node3D player = _players[to.PlayerId];
            player.Position = PracticeField.Point(from.PositionMeters).Lerp(PracticeField.Point(to.PositionMeters), alpha);
            player.Rotation = new Vector3(0, InterpolateYaw(from.HeadingRadians, to.HeadingRadians, alpha), 0);
        }
    }

    internal static float InterpolateYaw(double from, double to, float alpha) =>
        (float)FieldCoordinates.ToGodotModelYawRadians(from + FieldCoordinates.NormalizeHeadingRadians(to - from) * alpha);

    private static string Direction(float x, float y) => x * x + y * y < 0.0001f
        ? "–"
        : FormattableString.Invariant($"{MathF.Atan2(y, x) * 180 / MathF.PI:F0}°");

    private void DrawVectors(Vector3 focus, PlayerSnapshot controlled, MoveIntent desired)
    {
        _vectors.Visible = _showVectors;
        if (!_showVectors)
        {
            return;
        }

        Vector3 origin = focus + new Vector3(0, 0.18f, 0);
        float yaw = (float)FieldCoordinates.ToGodotModelYawRadians(controlled.HeadingRadians);
        Vector3 forward = new Vector3(Mathf.Sin(yaw), 0, Mathf.Cos(yaw)) * 2.4f;
        Vector3 velocity = PracticeField.Point(controlled.VelocityMetersPerSecond) * 0.65f;
        Vector3 requested = PracticeField.Point(desired.Longitudinal, desired.Lateral).LimitLength(1) * 3.3f;
        _vectorMesh.ClearSurfaces();
        AddArrow(origin, forward, _headingMaterial);
        AddArrow(origin + Vector3.Up * 0.25f, requested, _desiredMaterial);
        AddArrow(origin + Vector3.Up * 0.13f, velocity, _velocityMaterial);
    }

    private void AddArrow(Vector3 origin, Vector3 vector, Material material)
    {
        if (vector.LengthSquared() < 0.01f)
        {
            return;
        }

        Vector3 tip = origin + vector;
        Vector3 stem = vector.Normalized() * Math.Min(0.4f, vector.Length() * 0.4f);
        Vector3 wing = stem.Cross(Vector3.Up) * 0.5f;
        _vectorMesh.SurfaceBegin(Mesh.PrimitiveType.Lines, material);
        _vectorMesh.SurfaceAddVertex(origin);
        _vectorMesh.SurfaceAddVertex(tip);
        _vectorMesh.SurfaceAddVertex(tip);
        _vectorMesh.SurfaceAddVertex(tip - stem + wing);
        _vectorMesh.SurfaceAddVertex(tip);
        _vectorMesh.SurfaceAddVertex(tip - stem - wing);
        _vectorMesh.SurfaceEnd();
    }
}

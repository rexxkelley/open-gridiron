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
    private readonly Node3D _controlledCapsule;
    private readonly MeshInstance3D _vectors;
    private readonly ImmediateMesh _vectorMesh = new();
    private readonly Material _headingMaterial = PracticeField.Material(Colors.Gold);
    private readonly Material _velocityMaterial = PracticeField.Material(Colors.Aqua);
    private readonly PracticeRig? _rig;
    private readonly Vector2 _halfExtents;
    private bool _overview;
    private bool _showVectors;
    private bool _capsule;

    public PracticeView(Node3D scene, MatchSnapshot initial, SimulationConfiguration configuration, bool locomotion)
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
                _rig = locomotion ? PracticeRig.Attach(root) : null;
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
        var help = new Label
        {
            OffsetLeft = 26,
            OffsetTop = -83,
            AnchorTop = 1,
            AnchorBottom = 1,
            Text = "WASD / Arrows · Move     Shift · Sprint     Ctrl · Hold facing     P · Pause     . · Step     R · Reset\n" +
                "C · Camera     V · Vectors     B · Model     1–5 · Profile     0 · Authored profile\n" +
                "Stick · Move     LB · Sprint     L3 · Hold facing     Start · Pause     RB · Step     Back · Reset     X · Camera     Y · Profile"
        };
        hud.AddChild(help);
        foreach (var label in new[] { _status, help })
        {
            label.AddThemeColorOverride("font_outline_color", new Color("#101b21"));
            label.AddThemeConstantOverride("outline_size", 7);
        }
    }

    public Basis CameraBasis => _camera.Basis;
    public IReadOnlyDictionary<PlayerId, Node3D> Players => _players;
    public bool HasRig => _rig is not null;
    public bool ShowingRig => _rig?.Visible == true;

    public void ToggleCamera() => _overview = !_overview;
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

    public void Present(MatchSnapshot previous, MatchSnapshot current, float alpha, PracticeMotion motion,
        string profile, bool paused, bool keepFacing, CommandRejection rejection)
    {
        ApplyPoses(previous, current, alpha);
        Vector3 focus = _players[PracticeDrill.Player].Position;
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
            _camera.Projection = Camera3D.ProjectionType.Perspective;
            _camera.Fov = 52;
            _camera.Position = focus + new Vector3(0, 9.5f, 11.5f);
            _camera.LookAt(focus + new Vector3(0, 0.85f, -1.25f), Vector3.Up);
        }

        PlayerSnapshot controlled = current.Players[0];
        DrawVectors(focus, controlled);
        string admission = rejection == CommandRejection.None ? "" : $"  ·  Input rejected ({rejection})";
        string facing = keepFacing ? "  ·  Facing locked" : "";
        string model = ShowingRig ? "Rig" : HasRig ? "Capsule" : "Capsule fallback";
        _status.Text = FormattableString.Invariant(
            $"{profile}  ·  {motion.Speed:F2} m/s  ·  {motion.Transition ?? motion.Gait}{facing}\n{(paused ? "Paused" : "Running")}  ·  Tick {current.Tick.Value}  ·  {model}{admission}");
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

    private void DrawVectors(Vector3 focus, PlayerSnapshot controlled)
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
        _vectorMesh.ClearSurfaces();
        AddArrow(origin, forward, _headingMaterial);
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

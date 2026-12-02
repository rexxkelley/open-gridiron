// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using NumericsVector3 = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Scene-owned pre-snap defensive play art. It renders the committed zone extents, man matchups, pressure paths
/// and coverage key resolved by <see cref="PlayDefenseArt"/>. The caller only enables it while the human controls
/// the defense, so the opponent's hidden assignments are never exposed.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached node tree and reference-counts its mesh, materials and labels.")]
internal sealed class PlayDefensePreview
{
    private const float TurfHeight = 0.052f;
    private const float ZoneLabelHeight = 2.2f;
    private const float ManLabelHeight = 1.45f;
    private const float PressureLabelHeight = 1.05f;
    private const int MaximumLabels = 24;
    private readonly ImmediateMesh _mesh = new();
    private readonly MeshInstance3D _meshNode;
    private readonly Node3D _root;
    private readonly Label _banner;
    private readonly List<Label3D> _labels = [];
    private readonly Material _deepFill = ZoneMaterial("#7c8cff", 0.16f);
    private readonly Material _deepLine = ZoneMaterial("#9aa7ff", 0.72f);
    private readonly Material _flatFill = ZoneMaterial("#ffb454", 0.16f);
    private readonly Material _flatLine = ZoneMaterial("#ffc97a", 0.72f);
    private readonly Material _hookFill = ZoneMaterial("#4fd7a8", 0.16f);
    private readonly Material _hookLine = ZoneMaterial("#7de8c4", 0.72f);
    private readonly Material _robberFill = ZoneMaterial("#e07bff", 0.16f);
    private readonly Material _robberLine = ZoneMaterial("#eea4ff", 0.74f);
    private readonly Material _manLine = OverlayMaterial("#ffd36e");
    private readonly Material _rushLine = ZoneMaterial("#e4bb78", 0.72f);
    private readonly Material _containLine = ZoneMaterial("#ffc86b", 0.82f);
    private readonly Dictionary<DefenseZoneFamily, Color> _zoneColors = new()
    {
        [DefenseZoneFamily.Deep] = new Color("#9aa7ff"),
        [DefenseZoneFamily.Flat] = new Color("#ffc97a"),
        [DefenseZoneFamily.Hook] = new Color("#7de8c4"),
        [DefenseZoneFamily.Robber] = new Color("#eea4ff")
    };
    private PlayOptions? _options;
    private DefensiveStrengthState? _strength;
    private MatchSnapshot? _snapshot;
    private DefenseArtDiagram _diagram = DefenseArtDiagram.Empty;
    private bool _inspecting;

    public PlayDefensePreview(Node3D scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _root = new Node3D { Name = "PlayDefensePreview", Visible = false };
        scene.AddChild(_root);
        _meshNode = new MeshInstance3D
        {
            Name = "DefenseArtMesh",
            Mesh = _mesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _root.AddChild(_meshNode);

        var hud = new CanvasLayer { Name = "DefenseArtHud", Layer = 1 };
        _root.AddChild(hud);
        _banner = new Label
        {
            AnchorLeft = 1f,
            AnchorRight = 1f,
            AnchorTop = 1f,
            AnchorBottom = 1f,
            OffsetLeft = -450,
            OffsetRight = -20,
            OffsetTop = -205,
            HorizontalAlignment = HorizontalAlignment.Right,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Visible = false
        };
        _banner.AddThemeFontSizeOverride("font_size", 16);
        _banner.AddThemeConstantOverride("outline_size", 7);
        _banner.AddThemeColorOverride("font_outline_color", new Color("#0a131e"));
        hud.AddChild(_banner);
    }

    public bool Visible => _root.Visible;
    public int ZoneCount => _diagram.Zones.Count;
    public int ManCount => _diagram.Man.Count;
    public int PressureCount => _diagram.Pressure.Count;
    /// <summary>GF-10: the coverage name by default; the full structure, pressure and key in inspect mode.</summary>
    public string BannerText => _inspecting ? _diagram.Banner : _diagram.Family;
    public int VisibleLabelCount => _root.Visible ? _labels.Count(static label => label.Visible) : 0;
    public string CoverageFamily => _diagram.Family;
    public string CoverageKey => _diagram.Key;
    public IReadOnlyList<DefenseZoneArt> Zones => _diagram.Zones;
    public IReadOnlyList<DefenseManArt> Man => _diagram.Man;
    public IReadOnlyList<DefensePressureArt> Pressure => _diagram.Pressure;

    public void SetVisible(bool visible)
    {
        _root.Visible = visible;
        _banner.Visible = visible && BannerText.Length > 0;
    }

    public void Rebuild(PlayOptions options, DefensiveStrengthState? strength, MatchSnapshot? snapshot,
        bool inspecting = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (ReferenceEquals(_options, options) && Equals(_strength, strength) && ReferenceEquals(_snapshot, snapshot) &&
            _inspecting == inspecting)
        {
            return;
        }

        _inspecting = inspecting;
        _options = options;
        _strength = strength;
        _snapshot = snapshot;
        _mesh.ClearSurfaces();
        _diagram = strength is { } state
            ? PlayDefenseArt.Build(options, state, snapshot)
            : DefenseArtDiagram.Empty;

        PlayRouteGeometry.Frame frame = PlayRouteGeometry.For(options);
        DrawZones(frame);
        DrawManAndPressure();
        _banner.Text = BannerText;
        _banner.Visible = _root.Visible && BannerText.Length > 0;
        DrawLabels(frame);
    }

    private void DrawZones(PlayRouteGeometry.Frame frame)
    {
        foreach (DefenseZoneArt zone in _diagram.Zones)
        {
            Material fill = FillFor(zone.Family);
            Material line = LineFor(zone.Family);
            Vector3 nearLeft = World(frame, zone.MinXMeters, zone.MinYMeters, TurfHeight);
            Vector3 nearRight = World(frame, zone.MinXMeters, zone.MaxYMeters, TurfHeight);
            Vector3 farRight = World(frame, zone.MaxXMeters, zone.MaxYMeters, TurfHeight);
            Vector3 farLeft = World(frame, zone.MaxXMeters, zone.MinYMeters, TurfHeight);
            _mesh.SurfaceBegin(Mesh.PrimitiveType.Triangles, fill);
            _mesh.SurfaceAddVertex(nearLeft);
            _mesh.SurfaceAddVertex(nearRight);
            _mesh.SurfaceAddVertex(farRight);
            _mesh.SurfaceAddVertex(nearLeft);
            _mesh.SurfaceAddVertex(farRight);
            _mesh.SurfaceAddVertex(farLeft);
            _mesh.SurfaceEnd();

            Vector3 offset = Vector3.Up * 0.006f;
            _mesh.SurfaceBegin(Mesh.PrimitiveType.Lines, line);
            AddLine(nearLeft + offset, nearRight + offset);
            AddLine(nearRight + offset, farRight + offset);
            AddLine(farRight + offset, farLeft + offset);
            AddLine(farLeft + offset, nearLeft + offset);
            _mesh.SurfaceEnd();
        }
    }

    private void DrawManAndPressure()
    {
        foreach (DefenseManArt matchup in _diagram.Man)
        {
            Vector3 defender = WorldPoint(matchup.DefenderMeters, 0.95f);
            Vector3 target = WorldPoint(matchup.TargetMeters, 1.05f);
            DrawRibbon(defender, target, 0.055f, _manLine);
        }

        foreach (DefensePressureArt path in _diagram.Pressure)
        {
            Vector3 start = WorldPoint(path.StartMeters, TurfHeight + 0.015f);
            Vector3 end = WorldPoint(path.EndMeters, TurfHeight + 0.015f);
            if (start.DistanceSquaredTo(end) < 0.01f)
            {
                continue;
            }

            // Show the approach and its direction without stacking full-length ribbons in the backfield.
            Vector3 tip = start.MoveToward(end, 2.15f);
            DrawArrow(start, tip, 0.075f, path.Label == "CONTAIN" ? _containLine : _rushLine);
        }
    }

    private void DrawLabels(PlayRouteGeometry.Frame frame)
    {
        int index = 0;
        if (!_inspecting)
        {
            // GF-10: zones, man lines and pressure arrows carry the call on their own; text is inspect-only.
            foreach (Label3D hidden in _labels)
            {
                hidden.Visible = false;
            }

            return;
        }

        foreach (DefenseZoneArt zone in _diagram.Zones)
        {
            System.Numerics.Vector2 center = zone.CenterMeters;
            Label3D label = LabelAt(index++);
            label.Text = zone.Label;
            bool longName = zone.Name.Length > 9;
            float labelHeight = ZoneLabelHeight +
                (zone.Name.EndsWith(" LC", StringComparison.Ordinal) ? 0.8f : 0f);
            label.Position = World(frame, zone.AssignmentDepthMeters, center.Y, labelHeight);
            label.FontSize = longName ? 34 : 40;
            label.PixelSize = zone.Family == DefenseZoneFamily.Deep ? 0.019f : longName ? 0.0135f : 0.0155f;
            label.Modulate = _zoneColors[zone.Family];
            label.Visible = true;
        }

        foreach (DefenseManArt matchup in _diagram.Man)
        {
            System.Numerics.Vector2 midpoint =
                (matchup.DefenderMeters + matchup.TargetMeters) * 0.5f;
            Label3D label = LabelAt(index++);
            label.Text = matchup.Label;
            label.Position = WorldPoint(midpoint, ManLabelHeight);
            label.FontSize = 30;
            label.PixelSize = 0.0135f;
            label.Modulate = new Color("#ffd36e");
            label.Visible = true;
        }

        foreach (DefensePressureArt path in _diagram.Pressure)
        {
            if (path.Label == "RUSH")
            {
                // The converging arrows already identify the rush; the banner publishes the pressure count.
                continue;
            }

            System.Numerics.Vector2 midpoint = System.Numerics.Vector2.Lerp(path.StartMeters, path.EndMeters, 0.22f);
            Label3D label = LabelAt(index++);
            label.Text = path.Label;
            label.Position = WorldPoint(midpoint, PressureLabelHeight);
            label.FontSize = 28;
            label.PixelSize = 0.012f;
            label.Modulate = new Color("#ffc86b");
            label.Visible = true;
        }

        for (int unused = index; unused < _labels.Count; unused++)
        {
            _labels[unused].Visible = false;
        }
    }

    private void DrawArrow(Vector3 start, Vector3 end, float width, Material material)
    {
        Vector3 direction = (end - start).Normalized();
        Vector3 side = direction.Cross(Vector3.Up).Normalized() * width;
        Vector3 tip = end;
        Vector3 basePoint = tip - direction * Mathf.Min(width * 5f, (end - start).Length() * 0.55f);
        _mesh.SurfaceBegin(Mesh.PrimitiveType.Triangles, material);
        _mesh.SurfaceAddVertex(start - side);
        _mesh.SurfaceAddVertex(start + side);
        _mesh.SurfaceAddVertex(basePoint + side);
        _mesh.SurfaceAddVertex(start - side);
        _mesh.SurfaceAddVertex(basePoint + side);
        _mesh.SurfaceAddVertex(basePoint - side);
        _mesh.SurfaceAddVertex(basePoint - side * 2.6f);
        _mesh.SurfaceAddVertex(basePoint + side * 2.6f);
        _mesh.SurfaceAddVertex(tip);
        _mesh.SurfaceEnd();
    }

    private void DrawRibbon(Vector3 from, Vector3 to, float halfWidth, Material material)
    {
        Vector3 direction = (to - from).Normalized();
        Vector3 side = direction.Cross(Vector3.Up).Normalized() * halfWidth;
        _mesh.SurfaceBegin(Mesh.PrimitiveType.Triangles, material);
        _mesh.SurfaceAddVertex(from - side);
        _mesh.SurfaceAddVertex(from + side);
        _mesh.SurfaceAddVertex(to + side);
        _mesh.SurfaceAddVertex(from - side);
        _mesh.SurfaceAddVertex(to + side);
        _mesh.SurfaceAddVertex(to - side);
        _mesh.SurfaceEnd();
    }

    private Label3D LabelAt(int index)
    {
        while (_labels.Count <= index && _labels.Count < MaximumLabels)
        {
            var label = new Label3D
            {
                Font = UiTheme.Heading,
                Name = $"DefenseArtLabel{_labels.Count}",
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                NoDepthTest = true,
                OutlineSize = 9,
                OutlineModulate = new Color(0.035f, 0.06f, 0.09f, 0.96f),
                Visible = false
            };
            _root.AddChild(label);
            _labels.Add(label);
        }

        if (index < _labels.Count)
        {
            return _labels[index];
        }

        return _labels[^1];
    }

    private static Vector3 World(PlayRouteGeometry.Frame frame, float depth, float lateral, float height)
    {
        NumericsVector3 world = frame.ToWorld(new NumericsVector3(depth, lateral, 0f));
        Vector3 mapped = PracticeField.Point(world);
        return mapped + Vector3.Up * height;
    }

    private static Vector3 WorldPoint(System.Numerics.Vector2 planar, float height) =>
        PracticeField.Point(new NumericsVector3(planar.X, planar.Y, height));

    private void AddLine(Vector3 from, Vector3 to)
    {
        _mesh.SurfaceAddVertex(from);
        _mesh.SurfaceAddVertex(to);
    }

    private Material FillFor(DefenseZoneFamily family) => family switch
    {
        DefenseZoneFamily.Deep => _deepFill,
        DefenseZoneFamily.Flat => _flatFill,
        DefenseZoneFamily.Hook => _hookFill,
        _ => _robberFill
    };

    private Material LineFor(DefenseZoneFamily family) => family switch
    {
        DefenseZoneFamily.Deep => _deepLine,
        DefenseZoneFamily.Flat => _flatLine,
        DefenseZoneFamily.Hook => _hookLine,
        _ => _robberLine
    };

    private static StandardMaterial3D ZoneMaterial(string color, float alpha) => new()
    {
        AlbedoColor = new Color(color, alpha),
        CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        VertexColorUseAsAlbedo = false
    };

    private static StandardMaterial3D OverlayMaterial(string color) => new()
    {
        AlbedoColor = new Color(color, 0.92f),
        CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        NoDepthTest = true
    };
}

// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using NumericsVector3 = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Scene-owned pre-snap offensive assignment art. Routes and run lanes come from the same committed geometry as
/// the play; block, protection, motion and branch markers are presentation-only projections from
/// <see cref="PlayOffenseArt"/>. No defensive row is read and nothing writes simulation state.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached node and reference-counts its mesh, materials and labels.")]
internal sealed class PlayRoutePreview
{
    private const float TurfHeight = 0.045f;
    private const float GlyphHeight = 0.058f;
    private const float LabelHeight = 1.32f;
    private const int MaximumLabels = 16;
    private readonly ImmediateMesh _mesh = new();
    private readonly Node3D _root;
    private readonly MeshInstance3D _meshNode;
    private readonly List<Label3D> _labels = [];
    private readonly Material _primary = MakeMaterial("#ffd36e");
    private readonly Material _route = MakeMaterial("#5ecbff");
    private readonly Material _checkRelease = MakeMaterial("#8fd8ff");
    private readonly Material _run = MakeMaterial("#ffab4c");
    private readonly Material _handoff = MakeMaterial("#c39460");
    private readonly Material _glyph = MakeMaterial("#d8e6ff");
    private readonly Material _motion = MakeMaterial("#ffd36e", noDepthTest: true);
    private PlayOptions? _options;
    private MatchSnapshot? _snapshot;
    private PlayerId? _selectedTarget;
    private float _lineOfScrimmageXMeters;
    private float _ballSpotYMeters;
    private int _attackSign;
    private IReadOnlyList<OffenseArtRow> _rows = [];
    private int _branchCount;
    private int _motionCount;
    private int _iconCount;
    private bool _inspecting;

    public PlayRoutePreview(Node3D scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _root = new Node3D { Name = "PlayRoutePreview", Visible = false };
        scene.AddChild(_root);
        _meshNode = new MeshInstance3D
        {
            Name = "PlayRouteMesh",
            Mesh = _mesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _root.AddChild(_meshNode);
    }

    public bool Visible => _root.Visible;
    public IReadOnlyList<OffenseArtRow> Rows => _rows;
    public int BranchCount => _branchCount;
    public int MotionCount => _motionCount;
    /// <summary>Ground icons (run lane cap, option read diamond, motion trace) drawn for the current play.</summary>
    public int IconCount => _root.Visible ? _iconCount : 0;
    public int VisibleLabelCount => _root.Visible ? _labels.Count(static label => label.Visible) : 0;

    public void SetVisible(bool visible)
    {
        if (_root.Visible != visible)
        {
            _root.Visible = visible;
        }
    }

    /// <param name="inspecting">GF-10: the default art is lines and icons only; inspect mode adds the text labels.</param>
    public void Rebuild(PlayOptions options, PlayerId? selectedTarget, MatchSnapshot? snapshot = null,
        bool inspecting = false)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (ReferenceEquals(_options, options) && _selectedTarget == selectedTarget && _inspecting == inspecting &&
            ReferenceEquals(_snapshot, snapshot) && _lineOfScrimmageXMeters == options.LineOfScrimmageXMeters &&
            _attackSign == options.AttackSign && _ballSpotYMeters == options.BallSpotYMeters)
        {
            return;
        }

        _mesh.ClearSurfaces();
        _iconCount = 0;
        _inspecting = inspecting;
        _rows = PlayOffenseArt.Build(options, snapshot, selectedTarget);
        _branchCount = _rows.Count(static row => row.Branch);
        _motionCount = _rows.Count(static row => PlayOffenseArt.IsMotionRow(row));

        PlayRouteGeometry.Frame frame = PlayRouteGeometry.For(options);
        PlayDefinition offense = options.Offense;
        int usedLabels = 0;
        if (offense.Kind == PlayKind.Run)
        {
            usedLabels = DrawRun(options, offense, snapshot, usedLabels);
        }
        if (offense.Kind == PlayKind.Pass || offense.Concept == PlayConcept.RunPassOption)
        {
            foreach (OffenseArtRow row in _rows)
            {
                if (row.Slot == 0 || row.Kind is not (AssignmentKind.PassRoute or AssignmentKind.CheckRelease) ||
                    PlayRouteGeometry.FindSlot(offense, row.Slot) is not { } slot)
                {
                    continue;
                }

                PlayAssignment? assignment = offense.Assignments.FirstOrDefault(
                    candidate => candidate.Slot == row.Slot);
                if (assignment is null)
                {
                    continue;
                }

                Vector3[] path = PlayRouteGeometry.RouteWorldPoints(options, slot, assignment, snapshot);
                if (path.Length < 2)
                {
                    continue;
                }

                Material material = row.Family switch
                {
                    OffenseArtFamily.Primary => _primary,
                    OffenseArtFamily.Checkdown => _checkRelease,
                    _ => _route
                };
                float width = row.Family switch
                {
                    OffenseArtFamily.Primary => 0.13f,
                    OffenseArtFamily.Checkdown => 0.08f,
                    _ => 0.09f
                };
                DrawRoute(path, material, width);
                DrawRouteMarker(path[^1], row.Family);
                if (PlayOffenseArt.IsOptionRead(offense, row.Slot))
                {
                    DrawReadDiamond(path[^1]);
                    usedLabels = AddLabel(usedLabels, "RPO READ", path[^1], new Color("#ffd36e"));
                }

                if (row.Branch && row.Kind == AssignmentKind.PassRoute)
                {
                    DrawBranchMarker(path);
                }
            }
        }

        foreach (OffenseArtRow row in _rows)
        {
            switch (row.Kind)
            {
                case AssignmentKind.PassProtect:
                    DrawProtectionGlyph(PracticeField.Point(row.AnchorMeters), frame);
                    break;
                case AssignmentKind.RunBlock:
                    DrawRunBlockGlyph(PracticeField.Point(row.AnchorMeters), frame);
                    break;
            }

            if (PlayOffenseArt.IsMotionRow(row))
            {
                DrawMotionTrace(row);
                _iconCount++;
                usedLabels = AddLabel(usedLabels, "⇢ MOTION",
                    PracticeField.Point(row.AuthoredMeters).Lerp(PracticeField.Point(row.AnchorMeters), 0.25f),
                    new Color("#ffd36e"));
            }
        }

        HideUnusedLabels(usedLabels);
        _options = options;
        _snapshot = snapshot;
        _selectedTarget = selectedTarget;
        _lineOfScrimmageXMeters = options.LineOfScrimmageXMeters;
        _attackSign = options.AttackSign;
        _ballSpotYMeters = options.BallSpotYMeters;
    }

    private int DrawRun(PlayOptions options, PlayDefinition offense, MatchSnapshot? snapshot, int usedLabels)
    {
        if (!PlayRouteGeometry.TryRunPreview(options, offense, snapshot, out Vector3 start, out Vector3 landmark,
                out Vector3 end, out Vector3? handoffStart, out Vector3? handoffEnd))
        {
            return usedLabels;
        }

        start += Vector3.Up * TurfHeight;
        landmark += Vector3.Up * TurfHeight;
        end += Vector3.Up * TurfHeight;
        if (handoffStart is { } lineStart && handoffEnd is { } lineEnd)
        {
            lineStart += Vector3.Up * TurfHeight;
            lineEnd += Vector3.Up * TurfHeight;
            if (lineStart.DistanceSquaredTo(lineEnd) > 0.0001f)
            {
                DrawRibbon([lineStart, lineEnd], 0.065f, _handoff, arrow: false);
            }
        }

        Vector3[] lane = [start, landmark, end];
        Vector3[] path = start.DistanceSquaredTo(landmark) > 0.0001f ? lane : [landmark, end];
        if (path.Length >= 2)
        {
            DrawRibbon(path, 0.14f, _run);
        }

        bool give = offense.Concept is PlayConcept.RunPassOption or PlayConcept.ReadOption;
        DrawRunCap(end, path[^1] - path[^2], give);
        return AddLabel(usedLabels, give ? "▶ GIVE" : BallExchange.Pitches(offense) ? "▶ PITCH" : "▶ RUN", end, new Color("#ffab4c"));
    }

    private void DrawRoute(Vector3[] path, Material material, float width)
    {
        var lifted = new Vector3[path.Length];
        for (int index = 0; index < path.Length; index++)
        {
            lifted[index] = path[index] + Vector3.Up * TurfHeight;
        }

        DrawRibbon(lifted, width, material);
    }

    private void DrawRibbon(ReadOnlySpan<Vector3> path, float width, Material material, bool arrow = true)
    {
        if (path.Length < 2)
        {
            return;
        }

        float halfWidth = width * 0.5f;
        Vector3 finalSegment = path[^1] - path[^2];
        Vector3 tip = path[^1];
        Vector3 arrowBase = tip - finalSegment.Normalized() * Mathf.Min(width * 5, finalSegment.Length() * 0.65f);
        _mesh.SurfaceBegin(Mesh.PrimitiveType.TriangleStrip, material);
        for (int i = 0; i < path.Length; i++)
        {
            Vector3 before = Side(path[Math.Max(1, i)] - path[Math.Max(0, i - 1)]);
            Vector3 after = Side(path[Math.Min(i + 1, path.Length - 1)] - path[Math.Min(i, path.Length - 2)]);
            Vector3 miter = (before + after).Normalized();
            float miterLength = halfWidth / Mathf.Max(0.5f, miter.Dot(before));
            Vector3 point = arrow && i == path.Length - 1 ? arrowBase : path[i];
            _mesh.SurfaceAddVertex(point - miter * miterLength);
            _mesh.SurfaceAddVertex(point + miter * miterLength);
        }

        _mesh.SurfaceEnd();
        if (arrow)
        {
            Vector3 wings = Side(finalSegment) * (width * 2);
            _mesh.SurfaceBegin(Mesh.PrimitiveType.Triangles, material);
            _mesh.SurfaceAddVertex(arrowBase - wings);
            _mesh.SurfaceAddVertex(arrowBase + wings);
            _mesh.SurfaceAddVertex(tip);
            _mesh.SurfaceEnd();
        }
    }

    private void DrawRouteMarker(Vector3 endpoint, OffenseArtFamily family)
    {
        Vector3 center = endpoint + Vector3.Up * (TurfHeight + 0.012f);
        switch (family)
        {
            case OffenseArtFamily.Primary:
                _mesh.SurfaceBegin(Mesh.PrimitiveType.Triangles, _primary);
                _mesh.SurfaceAddVertex(center + new Vector3(0f, 0f, -0.30f));
                _mesh.SurfaceAddVertex(center + new Vector3(0.22f, 0f, 0f));
                _mesh.SurfaceAddVertex(center + new Vector3(0f, 0f, 0.30f));
                _mesh.SurfaceAddVertex(center + new Vector3(0f, 0f, -0.30f));
                _mesh.SurfaceAddVertex(center + new Vector3(0f, 0f, 0.30f));
                _mesh.SurfaceAddVertex(center + new Vector3(-0.22f, 0f, 0f));
                _mesh.SurfaceEnd();
                break;
            case OffenseArtFamily.Secondary:
                DrawGroundRing(center, 0.23f, _route);
                break;
            case OffenseArtFamily.Checkdown:
                _mesh.SurfaceBegin(Mesh.PrimitiveType.Lines, _checkRelease);
                AddLine(center + new Vector3(0f, 0f, -0.34f), center + new Vector3(0f, 0f, -0.16f));
                AddLine(center + new Vector3(0f, 0f, -0.16f), center + new Vector3(0.25f, 0f, 0.05f));
                AddLine(center + new Vector3(0f, 0f, -0.16f), center + new Vector3(-0.25f, 0f, 0.05f));
                _mesh.SurfaceEnd();
                break;
        }
    }

    /// <summary>Open diamond around a route end: the quarterback's option read, replacing the "RPO READ" text.</summary>
    private void DrawReadDiamond(Vector3 endpoint)
    {
        Vector3 center = endpoint + Vector3.Up * (TurfHeight + 0.016f);
        const float reach = 0.52f;
        _mesh.SurfaceBegin(Mesh.PrimitiveType.Lines, _primary);
        AddLine(center + new Vector3(reach, 0f, 0f), center + new Vector3(0f, 0f, reach));
        AddLine(center + new Vector3(0f, 0f, reach), center + new Vector3(-reach, 0f, 0f));
        AddLine(center + new Vector3(-reach, 0f, 0f), center + new Vector3(0f, 0f, -reach));
        AddLine(center + new Vector3(0f, 0f, -reach), center + new Vector3(reach, 0f, 0f));
        _mesh.SurfaceEnd();
        _iconCount++;
    }

    /// <summary>Double chevron behind the run arrow (a ring for an option give): replaces "RUN"/"GIVE" text.</summary>
    private void DrawRunCap(Vector3 end, Vector3 direction, bool give)
    {
        Vector3 center = end + Vector3.Up * (TurfHeight + 0.014f);
        if (give)
        {
            DrawGroundRing(center, 0.34f, _handoff);
        }
        else if (direction.LengthSquared() > 0.0001f)
        {
            Vector3 forward = direction.Normalized();
            Vector3 side = forward.Cross(Vector3.Up).Normalized();
            _mesh.SurfaceBegin(Mesh.PrimitiveType.Lines, _run);
            foreach (float back in (ReadOnlySpan<float>)[0.55f, 0.95f])
            {
                Vector3 tip = center - forward * back;
                AddLine(tip, tip - forward * 0.22f + side * 0.3f);
                AddLine(tip, tip - forward * 0.22f - side * 0.3f);
            }

            _mesh.SurfaceEnd();
        }

        _iconCount++;
    }

    private void DrawBranchMarker(Vector3[] path)
    {
        int index = -1;
        float bestTurn = 0f;
        for (int candidate = 1; candidate < path.Length - 1; candidate++)
        {
            Vector3 incoming = (path[candidate] - path[candidate - 1]).Normalized();
            Vector3 outgoing = (path[candidate + 1] - path[candidate]).Normalized();
            float turn = 1f - incoming.Dot(outgoing);
            if (turn > bestTurn)
            {
                bestTurn = turn;
                index = candidate;
            }
        }

        if (index < 0 || bestTurn < 0.08f)
        {
            return;
        }

        Vector3 center = path[index] + Vector3.Up * (TurfHeight + 0.014f);
        Vector3 forward = (path[index + 1] - path[index]).Normalized();
        Vector3 side = forward.Cross(Vector3.Up).Normalized();
        _mesh.SurfaceBegin(Mesh.PrimitiveType.Lines, _glyph);
        AddLine(center - forward * 0.10f, center + forward * 0.14f + side * 0.18f);
        AddLine(center - forward * 0.10f, center + forward * 0.14f - side * 0.18f);
        _mesh.SurfaceEnd();
    }

    private void DrawProtectionGlyph(Vector3 anchor, PlayRouteGeometry.Frame frame)
    {
        Vector3 forward = Direction(frame, new NumericsVector3(1f, 0f, 0f));
        Vector3 lateral = Direction(frame, new NumericsVector3(0f, 1f, 0f));
        Vector3 basePoint = anchor + Vector3.Up * GlyphHeight - forward * 0.85f;
        Vector3 left = basePoint + lateral * 0.3f;
        Vector3 right = basePoint - lateral * 0.3f;
        DrawRibbon([left + forward * 0.38f, left, right, right + forward * 0.38f],
            0.075f, _glyph, arrow: false);
    }

    private void DrawRunBlockGlyph(Vector3 anchor, PlayRouteGeometry.Frame frame)
    {
        Vector3 forward = Direction(frame, new NumericsVector3(1f, 0f, 0f));
        Vector3 lateral = Direction(frame, new NumericsVector3(0f, 1f, 0f));
        Vector3 basePoint = anchor + Vector3.Up * GlyphHeight - forward * 0.85f;
        DrawRibbon([basePoint + lateral * 0.3f, basePoint + forward * 0.38f, basePoint - lateral * 0.3f],
            0.075f, _glyph, arrow: false);
    }

    private void DrawMotionTrace(in OffenseArtRow row)
    {
        Vector3 from = PracticeField.Point(row.AuthoredMeters) + Vector3.Up * (GlyphHeight + 0.004f);
        Vector3 to = PracticeField.Point(row.AnchorMeters) + Vector3.Up * (GlyphHeight + 0.004f);
        _mesh.SurfaceBegin(Mesh.PrimitiveType.Lines, _motion);
        for (int dash = 0; dash < 4; dash++)
        {
            float start = dash / 4f;
            float end = (dash + 0.58f) / 4f;
            AddLine(from.Lerp(to, start), from.Lerp(to, end));
        }

        Vector3 cross = from + Vector3.Up * 0.006f;
        AddLine(cross + new Vector3(-0.16f, 0f, -0.16f), cross + new Vector3(0.16f, 0f, 0.16f));
        AddLine(cross + new Vector3(-0.16f, 0f, 0.16f), cross + new Vector3(0.16f, 0f, -0.16f));
        _mesh.SurfaceEnd();
    }

    private void DrawGroundRing(Vector3 center, float radius, Material material)
    {
        const int segments = 12;
        _mesh.SurfaceBegin(Mesh.PrimitiveType.Lines, material);
        for (int index = 0; index < segments; index++)
        {
            float from = Mathf.Tau * index / segments;
            float to = Mathf.Tau * (index + 1) / segments;
            AddLine(center + new Vector3(Mathf.Cos(from), 0f, Mathf.Sin(from)) * radius,
                center + new Vector3(Mathf.Cos(to), 0f, Mathf.Sin(to)) * radius);
        }

        _mesh.SurfaceEnd();
    }

    private int AddLabel(int index, string text, Vector3 position, Color color)
    {
        if (!_inspecting)
        {
            return index;
        }

        Label3D label = LabelAt(index);
        label.Text = text;
        label.Position = position + Vector3.Up * LabelHeight;
        label.FontSize = 30;
        label.PixelSize = 0.0125f;
        label.Modulate = color;
        label.Visible = true;
        return index + 1;
    }

    private void HideUnusedLabels(int used)
    {
        for (int index = used; index < _labels.Count; index++)
        {
            _labels[index].Visible = false;
        }
    }

    private Label3D LabelAt(int index)
    {
        while (_labels.Count <= index && _labels.Count < MaximumLabels)
        {
            var label = new Label3D
            {
                Font = UiTheme.Heading,
                Name = $"OffenseArtLabel{_labels.Count}",
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                NoDepthTest = true,
                OutlineSize = 8,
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

    private void AddLine(Vector3 from, Vector3 to)
    {
        _mesh.SurfaceAddVertex(from);
        _mesh.SurfaceAddVertex(to);
    }

    private static Vector3 Direction(PlayRouteGeometry.Frame frame, NumericsVector3 offset) =>
        PracticeField.Point(frame.Offset(offset));

    private static Vector3 Side(Vector3 segment) => segment.Cross(Vector3.Up).Normalized();

    private static StandardMaterial3D MakeMaterial(string color, bool noDepthTest = false) => new()
    {
        AlbedoColor = new Color(color),
        CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        NoDepthTest = noDepthTest
    };
}

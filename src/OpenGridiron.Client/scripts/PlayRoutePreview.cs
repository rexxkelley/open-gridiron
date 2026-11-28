// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>Scene-owned preview of authored offensive assignments at the practice line of scrimmage.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached node and reference-counts its mesh and materials.")]
internal sealed class PlayRoutePreview
{
    private const float TurfHeight = 0.045f;
    private readonly ImmediateMesh _mesh = new();
    private readonly MeshInstance3D _node;
    private readonly Material _primary = MakeMaterial("#ffd36e");
    private readonly Material _route = MakeMaterial("#5ecbff");
    private readonly Material _checkRelease = MakeMaterial("#8fd8ff");
    private readonly Material _run = MakeMaterial("#ffab4c");
    private readonly Material _handoff = MakeMaterial("#c39460");
    private PlayOptions? _options;
    private MatchSnapshot? _snapshot;
    private PlayerId? _selectedTarget;
    private float _lineOfScrimmageXMeters;
    private int _attackSign;

    public PlayRoutePreview(Node3D scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        _node = new MeshInstance3D
        {
            Name = "PlayRoutePreview",
            Mesh = _mesh,
            Visible = false,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        scene.AddChild(_node);
    }

    public bool Visible => _node.Visible;

    public void SetVisible(bool visible)
    {
        if (_node.Visible != visible)
        {
            _node.Visible = visible;
        }
    }

    public void Rebuild(PlayOptions options, PlayerId? selectedTarget, MatchSnapshot? snapshot = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (ReferenceEquals(_options, options) && _selectedTarget == selectedTarget &&
            ReferenceEquals(_snapshot, snapshot) && _lineOfScrimmageXMeters == options.LineOfScrimmageXMeters &&
            _attackSign == options.AttackSign)
        {
            return;
        }

        _mesh.ClearSurfaces();
        PlayDefinition offense = options.Offense;
        if (offense.Kind == PlayKind.Run)
        {
            DrawRun(options, offense, snapshot);
        }
        else
        {
            foreach (PlayAssignment assignment in offense.Assignments)
            {
                if (assignment.Slot == 0 || assignment.Kind is not (AssignmentKind.PassRoute or AssignmentKind.CheckRelease) ||
                    PlayRouteGeometry.FindSlot(offense, assignment.Slot) is not { } slot)
                {
                    continue;
                }

                bool primary = selectedTarget == new PlayerId(slot.Slot + 1);
                bool checkRelease = assignment.Kind == AssignmentKind.CheckRelease;
                DrawRoute(options, slot, assignment, snapshot,
                    primary ? _primary : checkRelease ? _checkRelease : _route,
                    primary ? 0.13f : checkRelease ? 0.08f : 0.09f);
            }
        }

        _options = options;
        _snapshot = snapshot;
        _selectedTarget = selectedTarget;
        _lineOfScrimmageXMeters = options.LineOfScrimmageXMeters;
        _attackSign = options.AttackSign;
    }

    private void DrawRoute(PlayOptions options, PlaySlot slot, PlayAssignment assignment, MatchSnapshot? snapshot,
        Material material, float width)
    {
        Vector3[] path = PlayRouteGeometry.RouteWorldPoints(options, slot, assignment, snapshot);
        if (path.Length == 0)
        {
            return;
        }

        Span<Vector3> lifted = stackalloc Vector3[path.Length];
        for (int index = 0; index < path.Length; index++)
        {
            lifted[index] = path[index] + Vector3.Up * TurfHeight;
        }

        DrawRibbon(lifted, width, material);
    }

    private void DrawRun(PlayOptions options, PlayDefinition offense, MatchSnapshot? snapshot)
    {
        if (!PlayRouteGeometry.TryRunPreview(options, offense, snapshot, out Vector3 start, out Vector3 landmark,
                out Vector3 end, out Vector3? handoffStart, out Vector3? handoffEnd))
        {
            return;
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
                DrawRibbon(stackalloc Vector3[] { lineStart, lineEnd }, 0.065f, _handoff, arrow: false);
            }
        }

        Span<Vector3> lane = stackalloc Vector3[] { start, landmark, end };
        DrawRibbon(start.DistanceSquaredTo(landmark) > 0.0001f ? lane : lane[1..], 0.14f, _run);
    }

    private void DrawRibbon(ReadOnlySpan<Vector3> path, float width, Material material, bool arrow = true)
    {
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

    private static Vector3 Side(Vector3 segment) => segment.Cross(Vector3.Up).Normalized();

    private static StandardMaterial3D MakeMaterial(string color) => new StandardMaterial3D
    {
        AlbedoColor = new Color(color),
        CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
    };
}

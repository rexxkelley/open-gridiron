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
    private PlayerId? _selectedTarget;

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

    public void SetVisible(bool visible)
    {
        if (_node.Visible != visible)
        {
            _node.Visible = visible;
        }
    }

    public void Rebuild(PlayOptions options, PlayerId? selectedTarget)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (_options == options && _selectedTarget == selectedTarget)
        {
            return;
        }

        _mesh.ClearSurfaces();
        PlayDefinition offense = options.Offense;
        if (offense.Kind == PlayKind.Run)
        {
            DrawRun(offense);
        }
        else
        {
            foreach (PlayAssignment assignment in offense.Assignments)
            {
                if (assignment.Slot == 0 || assignment.Kind is not (AssignmentKind.PassRoute or AssignmentKind.CheckRelease) ||
                    FindSlot(offense, assignment.Slot) is not { } slot)
                {
                    continue;
                }

                bool primary = selectedTarget == new PlayerId(slot.Slot + 1);
                bool checkRelease = assignment.Kind == AssignmentKind.CheckRelease;
                DrawRoute(slot, assignment, primary ? _primary : checkRelease ? _checkRelease : _route,
                    primary ? 0.13f : checkRelease ? 0.08f : 0.09f);
            }
        }

        _options = options;
        _selectedTarget = selectedTarget;
    }

    private void DrawRoute(PlaySlot slot, PlayAssignment assignment, Material material, float width)
    {
        ReadOnlySpan<Vector2> waypoints = Waypoints(assignment.Route);
        if (waypoints.IsEmpty)
        {
            return;
        }

        float canonicalDepth = 0;
        foreach (Vector2 waypoint in waypoints)
        {
            canonicalDepth = Mathf.Max(canonicalDepth, waypoint.X);
        }

        // Mirrors ReceiverRoutes.ScaledWaypoints. The simulation's helper is internal to its assembly.
        float depth = assignment.DepthMeters;
        float scaleX = depth > 1.5f && canonicalDepth > 0.5f
            ? Mathf.Clamp(depth / canonicalDepth, 0.55f, 2.25f)
            : 1f;
        float scaleY = assignment.Route is RouteKind.Post or RouteKind.Corner or RouteKind.Slant or RouteKind.Drag
            ? Mathf.Clamp(0.65f + 0.35f * scaleX, 0.8f, 1.55f)
            : 1f;
        float lateralSign = slot.AlignmentMeters.Y < 0 ? -1 : 1;
        Span<Vector3> path = stackalloc Vector3[waypoints.Length];
        for (int i = 0; i < waypoints.Length; i++)
        {
            path[i] = PracticeField.Point(slot.AlignmentMeters.X + waypoints[i].X * scaleX,
                slot.AlignmentMeters.Y + waypoints[i].Y * scaleY * lateralSign, TurfHeight);
        }

        DrawRibbon(path, width, material);
    }

    private void DrawRun(PlayDefinition offense)
    {
        PlayAssignment? backCarry = FindCarry(offense, 1);
        PlayAssignment? carry = backCarry ?? FindCarry(offense, 0);
        if (carry is null || FindSlot(offense, carry.Slot) is not { } carrier)
        {
            return;
        }

        Vector3 start = AlignmentPoint(carrier);
        if (backCarry is not null && FindSlot(offense, 0) is { } quarterback &&
            AlignmentPoint(quarterback).DistanceSquaredTo(start) > 0.0001f)
        {
            DrawRibbon(stackalloc Vector3[] { AlignmentPoint(quarterback), start }, 0.065f, _handoff, arrow: false);
        }

        float laneY = carry.ZoneCenter == System.Numerics.Vector2.Zero
            ? carrier.AlignmentMeters.Y
            : carry.ZoneCenter.Y;
        Vector3 landmark = PracticeField.Point(carry.ZoneCenter.X, laneY, TurfHeight);
        Vector3 end = PracticeField.Point(Mathf.Max(carry.DepthMeters, carry.ZoneCenter.X + 0.75f), laneY, TurfHeight);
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

    private static Vector3 AlignmentPoint(PlaySlot slot) =>
        PracticeField.Point(slot.AlignmentMeters.X, slot.AlignmentMeters.Y, TurfHeight);

    private static PlaySlot? FindSlot(PlayDefinition play, int slot) =>
        play.Slots.FirstOrDefault(candidate => candidate.Slot == slot);

    private static PlayAssignment? FindCarry(PlayDefinition play, int slot) =>
        play.Assignments.FirstOrDefault(candidate => candidate.Slot == slot && candidate.Kind == AssignmentKind.Carry);

    private static StandardMaterial3D MakeMaterial(string color) => new StandardMaterial3D
    {
        AlbedoColor = new Color(color),
        CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
    };

    // Canonical offsets mirror ReceiverRoutes.Waypoints. Keep longitudinal and lateral units in meters.
    private static Vector2[] Waypoints(RouteKind route) => route switch
    {
        RouteKind.Slant => [new(0f, 0f), new(1.2f, -0.45f), new(3.2f, -1.65f), new(5.2f, -3f)],
        RouteKind.Streak => [new(0f, 0f), new(4.6f, 0f), new(9.1f, 0f), new(13.7f, 0f)],
        RouteKind.Curl => [new(0f, 0f), new(4.6f, 0.15f), new(9.1f, 0.1f), new(7.8f, -0.5f)],
        RouteKind.Out => [new(0f, 0f), new(4.6f, 0.15f), new(4.6f, 2.1f), new(4.6f, 3.7f)],
        RouteKind.Dig => [new(0f, 0f), new(4.6f, 0.15f), new(9.1f, 0.1f), new(9.1f, -1.9f), new(9.1f, -3.7f)],
        RouteKind.Post => [new(0f, 0f), new(4.6f, 0.1f), new(9.1f, 0f), new(11.7f, -2f), new(14.4f, -4.1f)],
        RouteKind.Corner => [new(0f, 0f), new(4.6f, -0.1f), new(9.1f, 0f), new(11.7f, 2f), new(14.4f, 4.1f)],
        RouteKind.Flat => [new(0f, 0f), new(0.8f, 0.2f), new(0.8f, 1.8f), new(0.8f, 3.4f)],
        RouteKind.Drag => [new(0f, 0f), new(0.9f, -0.2f), new(3.2f, -2f), new(5.8f, -4f), new(8f, -5.4f)],
        _ => []
    };
}

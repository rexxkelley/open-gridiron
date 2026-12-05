// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Stamina gauge drawn on the ground as part of the controlled player's ring: a thin arc hugging the outside of the
/// ring, centred behind the player (toward the camera) and leaving a gap in front for the facing chevron. A full arc
/// is fresh; it shrinks from both ends toward the back as stamina drops and turns gold, then red. Presentation only:
/// it shows the stamina the actor was given and never writes it.
/// </summary>
internal sealed partial class StaminaRing : Node3D
{
    internal const float InnerRadius = 0.70f;
    internal const float OuterRadius = 0.765f;
    private const float SpanDegrees = 296f;
    private const int Segments = 56;

    private readonly MeshInstance3D _fill;
    private readonly StandardMaterial3D _fillMaterial;
    private int _shownPercent = -1;

    public StaminaRing() : this("StaminaRing")
    {
    }

    public StaminaRing(string name)
    {
        Name = name;
        Position = new Vector3(0f, 0.004f, 0f);
        AddChild(new MeshInstance3D
        {
            Name = "StaminaTrack",
            Mesh = BuildArc(1f),
            MaterialOverride = Material(new Color(0.02f, 0.03f, 0.05f, 0.5f)),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        _fillMaterial = Material(new Color(UiTheme.Positive, 0.95f));
        _fill = new MeshInstance3D
        {
            Name = "StaminaFill",
            Position = new Vector3(0f, 0.002f, 0f),
            MaterialOverride = _fillMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(_fill);
        SetStamina(1f);
    }

    public Node3D Root => this;

    /// <summary>Stamina the gauge currently shows, 0..1, rounded to whole percent.</summary>
    public float Shown => _shownPercent / 100f;

    public Color FillColor => _fillMaterial.AlbedoColor;

    public void SetStamina(float stamina)
    {
        int percent = float.IsFinite(stamina) ? Mathf.Clamp(Mathf.RoundToInt(stamina * 100f), 0, 100) : 100;
        if (percent == _shownPercent)
        {
            return;
        }

        _shownPercent = percent;
        _fill.Mesh = percent > 0 ? BuildArc(percent / 100f) : null;
        _fillMaterial.AlbedoColor = new Color(ColorFor(percent), 0.95f);
    }

    /// <summary>Same bands the player card used: red at 28% and below, gold at 60% and below.</summary>
    internal static Color ColorFor(int percent) =>
        percent <= 28 ? UiTheme.Danger : percent <= 60 ? UiTheme.Gold : UiTheme.Positive;

    private static StandardMaterial3D Material(Color color) => new()
    {
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
        Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        CullMode = BaseMaterial3D.CullModeEnum.Disabled,
        AlbedoColor = color
    };

    /// <summary>Flat annulus sector in local XZ, centred on local −Z (behind the player; +Z is forward).</summary>
    private static ArrayMesh BuildArc(float fraction)
    {
        float span = Mathf.DegToRad(SpanDegrees) * Mathf.Clamp(fraction, 0f, 1f);
        int segments = Mathf.Max(2, Mathf.CeilToInt(Segments * fraction));
        var vertices = new Vector3[(segments + 1) * 2];
        var normals = new Vector3[vertices.Length];
        var indices = new int[segments * 6];
        for (int s = 0; s <= segments; s++)
        {
            // Angle 0 points to −Z; sweep symmetrically either side of it.
            float angle = -span * 0.5f + span * s / segments;
            float sin = Mathf.Sin(angle);
            float cos = Mathf.Cos(angle);
            vertices[s * 2] = new Vector3(sin * InnerRadius, 0f, -cos * InnerRadius);
            vertices[s * 2 + 1] = new Vector3(sin * OuterRadius, 0f, -cos * OuterRadius);
            normals[s * 2] = Vector3.Up;
            normals[s * 2 + 1] = Vector3.Up;
        }

        for (int s = 0; s < segments; s++)
        {
            int i = s * 2;
            int o = s * 6;
            indices[o] = i;
            indices[o + 1] = i + 1;
            indices[o + 2] = i + 2;
            indices[o + 3] = i + 1;
            indices[o + 4] = i + 3;
            indices[o + 5] = i + 2;
        }

        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        arrays[(int)Mesh.ArrayType.Normal] = normals;
        arrays[(int)Mesh.ArrayType.Index] = indices;
        var mesh = new ArrayMesh();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }
}

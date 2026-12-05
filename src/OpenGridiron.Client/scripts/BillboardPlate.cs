// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// A camera-facing backing plate for floating 3D labels: either a broadcast name tag (rounded dark plate with a
/// coloured bottom rule) or a button badge (dark disc or capsule with a coloured ring). One shared material; size,
/// colour and style are per-instance shader parameters, so a plate costs one quad and no extra material.
/// Parent it to the <see cref="Label3D"/> it backs so hiding the label hides the plate. Presentation only.
/// </summary>
internal static class BillboardPlate
{
    private static readonly QuadMesh Quad = new() { Size = Vector2.One };
    private static readonly ShaderMaterial Material = new()
    {
        // Labels that use a plate render at priority 2 so their glyphs always land on top of it.
        RenderPriority = 1,
        Shader = new Shader
        {
            Code = """
                shader_type spatial;
                render_mode unshaded, cull_disabled, depth_test_disabled, blend_mix, shadows_disabled;

                instance uniform vec2 plate_size = vec2(1.0, 0.25);
                instance uniform vec4 plate_accent : source_color = vec4(1.0);
                instance uniform float plate_style = 0.0;

                void vertex() {
                    VERTEX.xy *= plate_size;
                    MODELVIEW_MATRIX = VIEW_MATRIX * mat4(INV_VIEW_MATRIX[0], INV_VIEW_MATRIX[1], INV_VIEW_MATRIX[2],
                        MODEL_MATRIX[3]);
                }

                void fragment() {
                    bool badge = plate_style > 0.5;
                    vec2 p = (UV - 0.5) * plate_size;
                    float r = badge ? min(plate_size.x, plate_size.y) * 0.5 : min(plate_size.y * 0.32, 0.05);
                    vec2 q = abs(p) - (plate_size * 0.5 - vec2(r));
                    float d = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
                    float edge = max(fwidth(d), 1e-5);
                    float inside = 1.0 - smoothstep(-edge, edge, d);
                    float accent = badge
                        ? smoothstep(-plate_size.y * 0.11 - edge, -plate_size.y * 0.11 + edge, d)
                        : step(0.88, UV.y);
                    ALBEDO = mix(vec3(0.025, 0.04, 0.065), plate_accent.rgb, accent);
                    ALPHA = inside * mix(badge ? 0.82 : 0.74, 0.95 * plate_accent.a, accent);
                }
                """
        }
    };

    public static MeshInstance3D Create(string name) => new()
    {
        Name = name,
        Mesh = Quad,
        MaterialOverride = Material,
        CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
        ExtraCullMargin = 2f
    };

    /// <summary>Name tag sized to <paramref name="label"/>'s current text, with an accent rule along the bottom.</summary>
    public static void FitTag(MeshInstance3D plate, Label3D label, Color accent)
    {
        Vector2 text = TextSize(label);
        plate.SetInstanceShaderParameter("plate_size", new Vector2(text.X + text.Y * 0.9f, text.Y * 1.18f));
        plate.SetInstanceShaderParameter("plate_accent", accent);
        plate.SetInstanceShaderParameter("plate_style", 0f);
    }

    /// <summary>Button badge: a disc for one glyph, a capsule for longer bindings, ringed in <paramref name="ring"/>.</summary>
    public static void FitBadge(MeshInstance3D plate, Label3D label, Color ring)
    {
        Vector2 text = TextSize(label);
        float height = text.Y * 1.3f;
        plate.SetInstanceShaderParameter("plate_size", new Vector2(MathF.Max(height, text.X + text.Y * 0.7f), height));
        plate.SetInstanceShaderParameter("plate_accent", ring);
        plate.SetInstanceShaderParameter("plate_style", 1f);
    }

    private static Vector2 TextSize(Label3D label)
    {
        Font font = label.Font ?? ThemeDB.FallbackFont;
        string text = label.Uppercase ? label.Text.ToUpperInvariant() : label.Text;
        float width = text.Length == 0 ? 0f
            : font.GetStringSize(text, HorizontalAlignment.Left, -1, label.FontSize).X * label.PixelSize;
        return new Vector2(width, label.FontSize * label.PixelSize);
    }
}

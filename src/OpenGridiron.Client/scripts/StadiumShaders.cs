// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>Procedural, original shaders for the broadcast look: turf, painted field marks, crowd and LED boards.</summary>
internal static partial class StadiumPresentation
{
    private static Shader? _paintShader;

    /// <summary>
    /// Lit field paint: matte, slightly translucent latex over grass, so blade grain and the mowing pattern read
    /// through the line the way they do on a real painted field.
    /// </summary>
    public static ShaderMaterial PaintMaterial(Color paint)
    {
        _paintShader ??= new Shader { Code = PaintShaderCode.Replace("GRASS_NOISE", GrassNoise) };
        var material = new ShaderMaterial { Shader = _paintShader };
        material.SetShaderParameter("paint", paint);
        return material;
    }

    // Shared value noise and filtered blade grain used by the turf and paint shaders.
    private const string GrassNoise = """
        float hash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
        float noise(vec2 p) {
            vec2 i = floor(p); vec2 f = fract(p);
            vec2 u = f * f * (3.0 - 2.0 * f);
            return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), u.x),
                       mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), u.x), u.y);
        }
        // An octave fades to its mean once a pixel covers more than about half a cell, so distant turf
        // settles to a calm average instead of shimmering into moire.
        float octave(vec2 p, float freq, float footprint) {
            float keep = clamp(1.0 - footprint * freq * 1.6, 0.0, 1.0);
            if (keep <= 0.0) {
                return 0.5;
            }
            return mix(0.5, noise(p * freq), keep);
        }
        // World-space gradient of a screen-varying height over the ground plane, from pixel derivatives, so
        // relief costs no extra noise evaluations.
        vec2 ground_gradient(float h, vec2 p) {
            vec2 dpx = dFdx(p);
            vec2 dpy = dFdy(p);
            float det = dpx.x * dpy.y - dpx.y * dpy.x;
            if (abs(det) < 1e-10) {
                return vec2(0.0);
            }
            vec2 dh = vec2(dFdx(h), dFdy(h));
            return vec2(dh.x * dpy.y - dh.y * dpx.y, dh.y * dpx.x - dh.x * dpy.x) / det;
        }
        """;

    private const string TurfShaderCode = """
        shader_type spatial;
        render_mode diffuse_burley, specular_schlick_ggx;

        uniform vec3 grass : source_color = vec3(0.18, 0.4, 0.24);
        // Mowing bands along the field length; 0 uses a single lean (see lean).
        uniform float stripe_meters = 0.0;
        // Blade lean for single-direction pieces: +1 / -1 along the field length, 0 for none.
        uniform float lean = 0.0;
        // How strongly blade lean brightens or darkens the turf with the view direction.
        uniform float sheen = 0.36;
        // Wear between the hashes (bare, sun-bleached grass), 0..1.
        uniform float wear = 1.0;

        varying vec3 world_pos;

        GRASS_NOISE

        void vertex() { world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz; }

        void fragment() {
            vec2 p = world_pos.xz;
            // Geometric mean of the pixel's ground extent: grazing views keep detail across the view direction.
            float footprint = sqrt(length(dFdx(p)) * length(dFdy(p)));
            // Rotated domains so the value-noise lattice never lines up into blocks.
            mat2 r1 = mat2(vec2(0.8, 0.6), vec2(-0.6, 0.8));
            mat2 r2 = mat2(vec2(0.28, 0.96), vec2(-0.96, 0.28));
            float patches = noise(r1 * p * 0.11) * 0.6 + noise(r2 * p * 0.37) * 0.4;
            float clumps = octave(r2 * p, 1.7, footprint);
            float tufts = octave(r1 * p, 6.5, footprint);
            float grain = octave(r2 * p * vec2(1.0, 0.7), 14.0, footprint);
            float blades = octave(p * vec2(1.0, 0.6), 31.0, footprint);
            float fine = octave(p, 83.0, footprint);

            // Blades of one mowing pass lean the same way: looking with the lean shows the lit blade sides (light
            // band), looking against it shows shaded thatch (dark band). The pattern flips with the camera.
            float dir = lean;
            if (stripe_meters > 0.0) {
                dir = mod(floor(world_pos.x / stripe_meters), 2.0) < 1.0 ? 1.0 : -1.0;
            }
            vec3 to_eye = CAMERA_POSITION_WORLD - world_pos;
            float along = to_eye.x / max(length(to_eye.xz), 0.001);
            float grazing = 1.0 - clamp(normalize(to_eye).y, 0.0, 1.0);
            float band = dir * along * mix(0.55, 1.0, grazing);

            vec3 col = grass;
            col *= 0.92 + 0.1 * patches;
            col *= 0.94 + 0.1 * clumps;
            col *= 0.86 + 0.28 * tufts;
            col *= 0.88 + 0.24 * grain;
            col *= 0.84 + 0.3 * blades;
            col *= 0.9 + 0.18 * fine;
            col *= 1.0 + sheen * band;
            // Cut height and clipping density differ slightly between passes, so bands read faintly from any angle.
            col *= 1.0 + 0.065 * dir;
            // Yellower tips and darker, bluer thatch.
            col = mix(col, col * vec3(1.18, 1.1, 0.72), smoothstep(0.55, 0.9, blades) * 0.35);
            // Rubber infill flecks between blades, only where they can resolve.
            float fleck = step(0.93, hash(floor(p * 140.0))) * clamp(1.0 - footprint * 120.0, 0.0, 1.0);
            col = mix(col, vec3(0.03, 0.035, 0.03), fleck * 0.6);
            // Traffic wear in the middle of the field: bleached, thinner grass between the hashes.
            float lane = (1.0 - smoothstep(4.0, 9.0, abs(world_pos.z))) * smoothstep(-44.0, -30.0, -abs(world_pos.x));
            float worn = lane * wear * (0.55 + 0.45 * (noise(p * 0.45) * 0.6 + noise(p * 2.7) * 0.4));
            col = mix(col, col * vec3(1.2, 1.1, 0.8) + vec3(0.02, 0.016, 0.0), worn * 0.3);

            ALBEDO = col;
            ROUGHNESS = 0.86 - 0.08 * blades;
            SPECULAR = 0.32;
            // Blade relief (plane tangent = +X, binormal = +Z); about 1.5 cm of height variation.
            vec2 g = ground_gradient((blades * 0.6 + grain * 0.4) * 0.015, p);
            NORMAL_MAP = normalize(vec3(0.5 - g.x * 0.5, 0.5 - g.y * 0.5, 1.0));
            NORMAL_MAP_DEPTH = 1.0;
            // Blade sides catch light at grazing angles.
            BACKLIGHT = grass * 0.18;
        }
        """;

    private const string PaintShaderCode = """
        shader_type spatial;
        render_mode diffuse_burley, specular_schlick_ggx;

        uniform vec3 paint : source_color = vec3(0.9);
        varying vec3 world_pos;

        GRASS_NOISE

        void vertex() { world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz; }

        void fragment() {
            vec2 p = world_pos.xz;
            // Geometric mean of the pixel's ground extent: grazing views keep detail across the view direction.
            float footprint = sqrt(length(dFdx(p)) * length(dFdy(p)));
            float blades = octave(p * vec2(1.0, 0.6), 31.0, footprint);
            float fine = octave(p, 83.0, footprint);
            float scuff = smoothstep(0.62, 0.9, noise(p * 4.1) * 0.5 + noise(p * 13.0) * 0.5);
            // Paint coats the blades: grain shows as shading, and scuffs let green show through.
            vec3 col = paint * (0.84 + 0.16 * blades) * (0.94 + 0.06 * fine);
            col = mix(col, vec3(0.22, 0.36, 0.16), scuff * 0.12);
            ALBEDO = col;
            ROUGHNESS = 0.82;
            SPECULAR = 0.3;
            vec2 g = ground_gradient(blades * 0.012, p);
            NORMAL_MAP = normalize(vec3(0.5 - g.x * 0.5, 0.5 - g.y * 0.5, 1.0));
            NORMAL_MAP_DEPTH = 0.5;
        }
        """;
}

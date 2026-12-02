// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Procedural broadcast presentation: night-game environment and floodlights, a grass turf shader, a two-tier
/// stadium bowl with an instanced crowd, and physically based polish for player uniforms. Everything is original,
/// generated in code (no external assets), and purely visual: nothing here reads or writes simulation state, and
/// the crowd layout uses its own fixed local seed, never a simulation random stream.
/// </summary>
internal static partial class StadiumPresentation
{
    private static Shader? _turfShader;

    private static Shader? _skyShader;

    internal const string BroadcastEnvironmentGroup = "opengridiron_broadcast_environment";
    internal const string BroadcastFloodlightGroup = "opengridiron_broadcast_floodlights";

    /// <summary>
    /// Night game under the lights: a sky lit from below by the stadium glow, AgX tonemapping, screen-space AO and
    /// indirect light (green bounce from the turf onto the players), restrained bloom and light haze.
    /// </summary>
    public static WorldEnvironment CreateEnvironment(string name = "BroadcastEnvironment")
    {
        _skyShader ??= new Shader { Code = SkyShaderCode };
        var environment = new WorldEnvironment
        {
            Name = name,
            // A broadcast lens holds the field sharp and lets the far stands go soft.
            CameraAttributes = new CameraAttributesPractical
            {
                DofBlurFarEnabled = true,
                DofBlurFarDistance = 85f,
                DofBlurFarTransition = 70f,
                DofBlurAmount = 0.05f
            },
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Sky,
                Sky = new Sky
                {
                    SkyMaterial = new ShaderMaterial { Shader = _skyShader },
                    RadianceSize = Sky.RadianceSizeEnum.Size256,
                    ProcessMode = Sky.ProcessModeEnum.Quality
                },
                // Ambient is the soft light bounced off the bowl; the sky's bright floodlight band is kept for
                // reflections only, so it does not flatten the whole scene.
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color("#7f8a99"),
                AmbientLightEnergy = 0.46f,
                ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
                TonemapMode = Godot.Environment.ToneMapper.Agx,
                TonemapExposure = 0.95f,
                TonemapWhite = 6f,
                SsaoEnabled = true,
                SsaoRadius = 0.9f,
                SsaoIntensity = 1.75f,
                SsaoPower = 1.4f,
                SsaoDetail = 0.6f,
                SsaoLightAffect = 0.15f,
                SsilEnabled = true,
                SsilRadius = 3.5f,
                SsilIntensity = 0.95f,
                GlowEnabled = true,
                GlowIntensity = 0.5f,
                GlowStrength = 0.9f,
                GlowBloom = 0.02f,
                GlowHdrThreshold = 1.6f,
                GlowBlendMode = Godot.Environment.GlowBlendModeEnum.Softlight,
                FogEnabled = true,
                FogMode = Godot.Environment.FogModeEnum.Exponential,
                FogLightColor = new Color("#2a3445"),
                FogLightEnergy = 1f,
                FogDensity = 0.0011f,
                FogSkyAffect = 0f,
                FogAerialPerspective = 0.25f,
                AdjustmentEnabled = true,
                AdjustmentSaturation = 1.08f,
                AdjustmentContrast = 1.12f
            }
        };
        environment.AddToGroup(BroadcastEnvironmentGroup);
        environment.AddChild(Vignette());
        return environment;
    }

    public static bool HasBroadcastEnvironment(Node scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return HasAncestorChildInGroup(scene, BroadcastEnvironmentGroup);
    }

    public static bool HasBroadcastFloodlights(Node scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        return HasAncestorChildInGroup(scene, BroadcastFloodlightGroup);
    }

    private static bool HasAncestorChildInGroup(Node scene, string group)
    {
        for (Node? ancestor = scene; ancestor is not null; ancestor = ancestor.GetParent())
        {
            foreach (Node child in ancestor.GetChildren())
            {
                if (child.IsInGroup(group))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal const string VignetteName = "BroadcastVignette";

    /// <summary>
    /// A gentle lens falloff toward the corners, drawn over the 3D view and under every interface layer. It never
    /// takes input.
    /// </summary>
    private static CanvasLayer Vignette()
    {
        var layer = new CanvasLayer { Name = VignetteName, Layer = -1 };
        var shade = new ColorRect
        {
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Material = new ShaderMaterial
            {
                Shader = new Shader
                {
                    Code = """
                        shader_type canvas_item;
                        render_mode blend_mul;
                        void fragment() {
                            vec2 q = (UV - 0.5) * vec2(1.0, 0.78);
                            float falloff = smoothstep(0.28, 0.75, length(q));
                            COLOR = vec4(vec3(1.0 - 0.26 * falloff), 1.0);
                        }
                        """
                }
            }
        };
        shade.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        layer.AddChild(shade);
        return layer;
    }

    /// <summary>
    /// Stadium lighting: a high shadowed key with a soft penumbra (wide light source) and three unshadowed fills
    /// from the other light banks, so players read from every side with short, soft shadows beneath them.
    /// </summary>
    public static void AddFloodlights(Node parent)
    {
        var key = new DirectionalLight3D
        {
            Name = "FloodlightKey",
            RotationDegrees = new Vector3(-62, -32, 0),
            LightColor = new Color("#fff3e3"),
            LightEnergy = 1.62f,
            LightAngularDistance = 2.2f,
            ShadowEnabled = true,
            ShadowBlur = 1.2f,
            ShadowNormalBias = 1.2f,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel4Splits,
            // Tighter cascades keep player self-shadows (helmet on chest, arms on jersey) from stair-stepping.
            DirectionalShadowMaxDistance = 110f,
            DirectionalShadowSplit1 = 0.06f,
            DirectionalShadowSplit2 = 0.18f,
            DirectionalShadowSplit3 = 0.45f,
            DirectionalShadowBlendSplits = true
        };
        key.AddToGroup(BroadcastFloodlightGroup);
        parent.AddChild(key);
        (Vector3 Rotation, float Energy, string Color)[] fills =
        [
            (new Vector3(-50, 150, 0), 0.38f, "#eef3ff"),
            (new Vector3(-44, 62, 0), 0.24f, "#fff6ea"),
            (new Vector3(-44, -118, 0), 0.22f, "#f1f5ff")
        ];
        for (int i = 0; i < fills.Length; i++)
        {
            parent.AddChild(new DirectionalLight3D
            {
                Name = i == 0 ? "FloodlightFill" : $"FloodlightFill{i + 1}",
                RotationDegrees = fills[i].Rotation,
                LightColor = new Color(fills[i].Color),
                LightEnergy = fills[i].Energy,
                LightSpecular = 0.6f
            });
        }
    }

    private const string SkyShaderCode = """
        shader_type sky;

        // Night sky lit from below: dark zenith, a warm haze of stadium light toward the rim, and a bright band
        // where the floodlight banks sit, which glossy helmets and facemasks pick up as reflections.
        void sky() {
            float up = EYEDIR.y;
            vec3 zenith = vec3(0.006, 0.01, 0.022);
            vec3 haze = vec3(0.13, 0.12, 0.11);
            vec3 col = mix(haze, zenith, smoothstep(0.0, 0.55, up));
            if (AT_CUBEMAP_PASS) {
                float ring = exp(-pow((up - 0.32) / 0.07, 2.0));
                col += vec3(1.0, 0.95, 0.86) * ring * 2.2;
                float crowd = smoothstep(0.3, 0.0, up) * smoothstep(-0.35, 0.0, up);
                col += vec3(0.16, 0.15, 0.14) * crowd;
            }
            if (up < 0.0) {
                col = mix(col, vec3(0.05, 0.08, 0.04), smoothstep(0.0, -0.25, up));
            }
            COLOR = col;
        }
        """;

    /// <summary>
    /// Lit grass. <paramref name="stripeMeters"/> &gt; 0 mows alternating bands along the field length; otherwise
    /// <paramref name="lean"/> sets one blade direction (+1/-1) whose shade changes with the view, as real mowing does.
    /// </summary>
    public static ShaderMaterial TurfMaterial(Color grass, float stripeMeters = 0f, float lean = 0f, float wear = 1f)
    {
        _turfShader ??= new Shader { Code = TurfShaderCode.Replace("GRASS_NOISE", GrassNoise) };
        var material = new ShaderMaterial { Shader = _turfShader };
        material.SetShaderParameter("grass", grass);
        material.SetShaderParameter("stripe_meters", stripeMeters);
        material.SetShaderParameter("lean", lean);
        material.SetShaderParameter("wear", wear);
        return material;
    }

    /// <summary>
    /// Physically based polish for the uniform materials on an imported player model. Team-tinted overrides are
    /// edited in place (they are already per-player duplicates); shared materials get one cached polished copy.
    /// </summary>
    public static void PolishPlayer(Node3D model)
    {
        foreach (Node child in model.FindChildren("*", "MeshInstance3D", owned: false))
        {
            var mesh = (MeshInstance3D)child;
            mesh.CastShadow = GeometryInstance3D.ShadowCastingSetting.On;
            for (int index = 0; index < mesh.GetSurfaceOverrideMaterialCount(); index++)
            {
                if (mesh.GetActiveMaterial(index) is not StandardMaterial3D material)
                {
                    continue;
                }

                if (mesh.GetSurfaceOverrideMaterial(index) is StandardMaterial3D owned)
                {
                    Polish(owned);
                }
                else if (PolishedShared(material) is { } shared)
                {
                    mesh.SetSurfaceOverrideMaterial(index, shared);
                }
            }
        }
    }

    /// <summary>
    /// Finds where jersey numerals sit on an imported player: the chest bone rest transform in model space and
    /// the front and back jersey surface depth at chest height, measured from the Jersey surface vertices so the
    /// print lies on the fabric rather than in front of the whole-model bounds.
    /// </summary>
    public static bool TryGetChestMount(Node3D model, out Skeleton3D skeleton, out int chestBone,
        out Transform3D chestInModel, out float frontZ, out float backZ, out float chestY, float build = 0f,
        float pads = 0f)
    {
        frontZ = 0.22f;
        backZ = -0.22f;
        chestY = 1.24f;
        chestInModel = Transform3D.Identity;
        chestBone = -1;
        skeleton = model.FindChildren("*", "Skeleton3D", owned: false).OfType<Skeleton3D>().FirstOrDefault()!;
        if (skeleton is null || (chestBone = skeleton.FindBone("Chest")) < 0)
        {
            return false;
        }

        Transform3D skelToModel = Transform3D.Identity;
        Node? cursor = skeleton;
        while (cursor is Node3D n3 && cursor != model)
        {
            skelToModel = n3.Transform * skelToModel;
            cursor = cursor.GetParent();
        }

        chestInModel = skelToModel * skeleton.GetBoneGlobalRest(chestBone);
        chestY = chestInModel.Origin.Y + 0.04f;
        foreach (Node child in model.FindChildren("*", "MeshInstance3D", owned: false))
        {
            var mesh = (MeshInstance3D)child;
            if (mesh.Mesh is null)
            {
                continue;
            }

            Transform3D meshToModel = Transform3D.Identity;
            for (Node? node = mesh; node is Node3D n && node != model; node = node.GetParent())
            {
                meshToModel = n.Transform * meshToModel;
            }

            for (int index = 0; index < mesh.Mesh.GetSurfaceCount(); index++)
            {
                if (mesh.GetActiveMaterial(index) is not StandardMaterial3D { ResourceName: "Jersey" })
                {
                    continue;
                }

                var vertices = (Vector3[])mesh.Mesh.SurfaceGetArrays(index)[(int)Mesh.ArrayType.Vertex];
                // Include the active build blend shapes so the print rides on the reshaped jersey.
                Vector3[] shaped = (Vector3[])vertices.Clone();
                if (mesh.Mesh is ArrayMesh blended)
                {
                    Godot.Collections.Array<Godot.Collections.Array> shapes = blended.SurfaceGetBlendShapeArrays(index);
                    for (int shape = 0; shape < shapes.Count && shape < blended.GetBlendShapeCount(); shape++)
                    {
                        string name = blended.GetBlendShapeName(shape);
                        float weight = name == "Heavy" ? Mathf.Max(0f, build)
                            : name == "Lean" ? Mathf.Max(0f, -build)
                            : name == "Pads" ? pads : 0f;
                        if (weight <= 0f)
                        {
                            continue;
                        }

                        var target = (Vector3[])shapes[shape][(int)Mesh.ArrayType.Vertex];
                        bool relative = blended.BlendShapeMode == Mesh.BlendShapeMode.Relative &&
                                        target.Length > 0 && (target[0] - vertices[0]).Length() > target[0].Length();
                        for (int i = 0; i < shaped.Length && i < target.Length; i++)
                        {
                            shaped[i] += (relative ? target[i] : target[i] - vertices[i]) * weight;
                        }
                    }
                }

                float front = float.MinValue;
                float back = float.MaxValue;
                foreach (Vector3 local in shaped)
                {
                    Vector3 v = meshToModel * local;
                    // Sample the whole printed area (about 30 cm tall) so no part of the numeral sinks into the fabric.
                    if (MathF.Abs(v.Y - chestY) < 0.15f && MathF.Abs(v.X) < 0.11f)
                    {
                        front = MathF.Max(front, v.Z);
                        back = MathF.Min(back, v.Z);
                    }
                }

                if (front > back)
                {
                    // A few millimeters proud of the fabric so the print never z-fights the jersey.
                    frontZ = front + 0.006f;
                    backZ = back - 0.006f;
                    return true;
                }
            }
        }

        return true;
    }

    /// <summary>Current player-look settings, mirrored from <see cref="GameplayFeelConfig"/>.</summary>
    public static float ShoulderPads { get; set; }
    public static float BuildVariety { get; set; } = 1f;

    public static void ApplyLook(GameplayFeelConfig feel)
    {
        ShoulderPads = Mathf.Clamp(feel.PlayerShoulderPads, 0f, 1f);
        BuildVariety = Mathf.Clamp(feel.PlayerBuildVariety, 0f, 1f);
    }

    /// <summary>Roster size (collision radius) to a build in [-1, 1]: lean receivers to heavy linemen.</summary>
    public static float BuildFromRadius(float radiusMeters) =>
        Mathf.Clamp((radiusMeters - 0.36f) / 0.12f, -1f, 1f) * BuildVariety;

    /// <summary>Sets the Heavy, Lean and Pads blend shapes authored on the shared player mesh.</summary>
    public static void ApplyBuild(Node3D model, float build, float pads)
    {
        foreach (Node child in model.FindChildren("*", "MeshInstance3D", owned: false))
        {
            var mesh = (MeshInstance3D)child;
            SetShape(mesh, "Heavy", Mathf.Max(0f, build));
            SetShape(mesh, "Lean", Mathf.Max(0f, -build));
            SetShape(mesh, "Pads", pads);
        }
    }

    private static void SetShape(MeshInstance3D mesh, string name, float value)
    {
        int index = mesh.FindBlendShapeByName(name);
        if (index >= 0)
        {
            mesh.SetBlendShapeValue(index, value);
        }
    }

    private static Shader? _jerseyPrintShader;

    /// <summary>
    /// Replaces an imported player's Jersey surfaces with a fabric shader that prints the roster number into the
    /// jersey itself, using the authored print coordinates (TEXCOORD_1). The numerals skin, fold, shade and
    /// stretch with the cloth instead of floating over it. Returns null when the model has no print layer.
    /// </summary>
    public static ShaderMaterial? PrintJersey(Node3D model, Color jersey, int number)
    {
        ShaderMaterial? print = null;
        foreach (Node child in model.FindChildren("*", "MeshInstance3D", owned: false))
        {
            var mesh = (MeshInstance3D)child;
            if (mesh.Mesh is not ArrayMesh arrays)
            {
                continue;
            }

            for (int index = 0; index < mesh.GetSurfaceOverrideMaterialCount(); index++)
            {
                if (mesh.GetActiveMaterial(index) is not StandardMaterial3D { ResourceName: "Jersey" } fabric ||
                    (arrays.SurfaceGetFormat(index) & Mesh.ArrayFormat.FormatTexUV2) == 0)
                {
                    continue;
                }

                print ??= CreateJerseyPrint(fabric, jersey, number);
                mesh.SetSurfaceOverrideMaterial(index, print);
            }
        }

        return print;
    }

    public static void SetPrintedNumber(ShaderMaterial print, int number) =>
        print.SetShaderParameter("number", Math.Clamp(number, 0, 99));

    private static ShaderMaterial CreateJerseyPrint(StandardMaterial3D fabric, Color jersey, int number)
    {
        _jerseyPrintShader ??= new Shader { Code = JerseyPrintShaderCode };
        bool lightJersey = jersey.Luminance > 0.55f;
        var print = new ShaderMaterial { Shader = _jerseyPrintShader, ResourceName = "Jersey" };
        print.SetShaderParameter("jersey", jersey);
        print.SetShaderParameter("ink", lightJersey ? new Color("#141a22") : new Color("#f4f6f2"));
        print.SetShaderParameter("edge", lightJersey ? jersey.Darkened(0.2f) : jersey.Darkened(0.55f));
        print.SetShaderParameter("textile", fabric.NormalTexture);
        print.SetShaderParameter("textile_strength", fabric.NormalEnabled ? fabric.NormalScale : 0f);
        print.SetShaderParameter("uv_scale", new Vector2(fabric.Uv1Scale.X, fabric.Uv1Scale.Y));
        SetPrintedNumber(print, number);
        return print;
    }

    private const string JerseyPrintShaderCode = """
        shader_type spatial;
        render_mode cull_disabled, diffuse_burley, specular_schlick_ggx;

        uniform vec3 jersey : source_color = vec3(0.1, 0.4, 0.4);
        uniform vec3 ink : source_color = vec3(0.96);
        uniform vec3 edge : source_color = vec3(0.05);
        uniform int number = 0;
        uniform sampler2D textile : hint_normal;
        uniform float textile_strength = 0.36;
        uniform vec2 uv_scale = vec2(1.0);
        // Print layout in rest-pose model meters (Y up): numeral centre heights and heights.
        uniform float front_center = 1.375;
        uniform float front_height = 0.18;
        uniform float back_center = 1.385;
        uniform float back_height = 0.24;

        const float STROKE = 0.16;  // bar thickness, in digit heights
        const float WIDTH = 0.56;   // digit width, in digit heights
        const float GAP = 0.1;      // space between two digits
        const float OUTLINE = 0.045;

        float box(vec2 p, vec2 c, vec2 h) {
            vec2 d = abs(p - c) - h;
            return length(max(d, 0.0)) + min(max(d.x, d.y), 0.0);
        }

        // Athletic block numerals built from seven bars (a b c d e f g).
        float digit(vec2 p, int n) {
            float t = STROKE * 0.5;
            float w = WIDTH * 0.5;
            if (n == 1) {
                return min(box(p, vec2(0.04, 0.0), vec2(t, 0.5)), box(p, vec2(-0.06, 0.5 - t), vec2(0.1, t)));
            }
            int bits[10] = int[](63, 6, 91, 79, 102, 109, 125, 7, 127, 111);
            int m = bits[clamp(n, 0, 9)];
            float d = 1e5;
            if ((m & 1) != 0) d = min(d, box(p, vec2(0.0, 0.5 - t), vec2(w, t)));
            if ((m & 2) != 0) d = min(d, box(p, vec2(w - t, 0.25), vec2(t, 0.25 + t)));
            if ((m & 4) != 0) d = min(d, box(p, vec2(w - t, -0.25), vec2(t, 0.25 + t)));
            if ((m & 8) != 0) d = min(d, box(p, vec2(0.0, -0.5 + t), vec2(w, t)));
            if ((m & 16) != 0) d = min(d, box(p, vec2(-w + t, -0.25), vec2(t, 0.25 + t)));
            if ((m & 32) != 0) d = min(d, box(p, vec2(-w + t, 0.25), vec2(t, 0.25 + t)));
            if ((m & 64) != 0) d = min(d, box(p, vec2(0.0, 0.0), vec2(w, t)));
            return d;
        }

        float numeral(vec2 p, int value) {
            if (value >= 10) {
                float shift = (WIDTH + GAP) * 0.5;
                return min(digit(p + vec2(shift, 0.0), value / 10), digit(p - vec2(shift, 0.0), value % 10));
            }
            return digit(p, value);
        }

        void fragment() {
            vec2 print_uv = UV2;
            bool back = print_uv.x > 5.0;
            float x = back ? print_uv.x - 10.0 : print_uv.x;
            float y = 1.0 - print_uv.y;  // glTF stores V flipped
            float h = back ? back_height : front_height;
            // Viewer-facing reading direction: model +X reads right on the front and left on the back.
            vec2 p = vec2(back ? -x : x, y - (back ? back_center : front_center)) / h;
            float d = (abs(x) < 0.3 && abs(p.y) < 0.8) ? numeral(p, number) : 1e5;
            // Clamp the AA width: d jumps to 1e5 outside the print box, and an unclamped fwidth there smears a
            // half-strength ink line around the box (thin white dashes across the chest, back and sides).
            float aa = clamp(fwidth(d), 1e-4, 0.08);
            float fill = 1.0 - smoothstep(-aa, aa, d);
            float rim = 1.0 - smoothstep(OUTLINE - aa, OUTLINE + aa, d);
            vec3 color = mix(jersey, edge, rim);
            color = mix(color, ink, fill);
            ALBEDO = color;
            ROUGHNESS = mix(0.8, 0.55, rim);
            SPECULAR = 0.4;
            RIM = 0.12;
            RIM_TINT = 0.85;
            vec3 weave = texture(textile, UV * uv_scale).rgb;
            NORMAL_MAP = mix(weave, vec3(0.5, 0.5, 1.0), rim * 0.7);
            NORMAL_MAP_DEPTH = textile_strength;
        }
        """;

    private static FontVariation? _jerseyFont;

    /// <summary>
    /// Styles a jersey numeral as screen-printed fabric: heavy block digits lit with the uniform, colored to
    /// contrast with the team jersey and edged in a darker or lighter trim of that jersey color.
    /// </summary>
    public static void StyleJerseyNumber(Label3D label, Color jersey)
    {
        _jerseyFont ??= new FontVariation { BaseFont = ThemeDB.FallbackFont, VariationEmbolden = 1.2f };
        bool lightJersey = jersey.Luminance > 0.55f;
        label.Font = _jerseyFont;
        label.Shaded = true;
        label.Modulate = lightJersey ? new Color("#141a22") : new Color("#f4f6f2");
        label.OutlineModulate = lightJersey ? jersey.Darkened(0.15f) : jersey.Darkened(0.55f);
        label.OutlineSize = 9;
        label.TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic;
    }

    private static readonly Dictionary<ulong, StandardMaterial3D> SharedPolish = new();

    private static StandardMaterial3D? PolishedShared(StandardMaterial3D source)
    {
        ulong key = source.GetInstanceId();
        if (!SharedPolish.TryGetValue(key, out StandardMaterial3D? polished))
        {
            polished = (StandardMaterial3D)source.Duplicate();
            Polish(polished);
            SharedPolish[key] = polished;
        }

        return polished;
    }

    private static void Polish(StandardMaterial3D m)
    {
        switch (m.ResourceName)
        {
            case "Helmet":
                // Lacquered shell: glossy clearcoat over a lightly metallic base.
                m.Roughness = 0.18f;
                m.Metallic = 0.3f;
                m.ClearcoatEnabled = true;
                m.Clearcoat = 1f;
                m.ClearcoatRoughness = 0.06f;
                break;
            case "Facemask":
                m.Metallic = 0.8f;
                m.Roughness = 0.3f;
                break;
            case "Jersey":
                // Mesh fabric: matte with a faint grazing-angle sheen. Rim light on light colors pushes silhouettes
                // past the glow threshold and blooms into a white halo, so it stays subtle and tinted.
                m.Roughness = 0.8f;
                m.RimEnabled = true;
                m.Rim = 0.12f;
                m.RimTint = 0.85f;
                break;
            case "JerseyTrim":
            case "Markings":
                m.Roughness = 0.8f;
                break;
            case "Pants":
                // Satin stretch fabric; no rim (white pants would bloom at the silhouette).
                m.Roughness = 0.6f;
                break;
            case "Skin":
                m.Roughness = 0.52f;
                m.SubsurfScatterEnabled = true;
                m.SubsurfScatterStrength = 0.3f;
                m.RimEnabled = true;
                m.Rim = 0.15f;
                m.RimTint = 0.8f;
                break;
            case "Graphite":
                m.Roughness = 0.45f;
                break;
        }
    }
}

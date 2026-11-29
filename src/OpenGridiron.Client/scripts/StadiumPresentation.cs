// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Procedural broadcast presentation: night-game environment and floodlights, a grass turf shader, a two-tier
/// stadium bowl with an instanced crowd, and physically based polish for player uniforms. Everything is original,
/// generated in code (no external assets), and purely visual: nothing here reads or writes simulation state, and
/// the crowd layout uses its own fixed local seed, never a simulation random stream.
/// </summary>
internal static class StadiumPresentation
{
    // Bowl footprint (meters, Godot X = field length, Z = field width).
    private const float BowlHalfLength = 70f;
    private const float BowlHalfWidth = 38f;
    private const float BowlCornerRadius = 20f;
    private const float SegmentSpacing = 3.2f;
    private const float RowDepth = 0.85f;
    private const float RowRise = 0.44f;
    private const int LowerRows = 26;
    private const int UpperRows = 22;
    private const int SeatsPerSegment = 5;

    private static Shader? _turfShader;

    /// <summary>Night-game environment: sky, filmic tonemap, AO, bloom on the lights, light atmospheric fog.</summary>
    public static WorldEnvironment CreateEnvironment(string name = "BroadcastEnvironment")
    {
        var sky = new ProceduralSkyMaterial
        {
            SkyTopColor = new Color("#04070e"),
            SkyHorizonColor = new Color("#1d2c42"),
            SkyCurve = 0.12f,
            GroundBottomColor = new Color("#040506"),
            GroundHorizonColor = new Color("#151b24"),
            SunAngleMax = 1f,
            SunCurve = 0.02f
        };
        return new WorldEnvironment
        {
            Name = name,
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Sky,
                Sky = new Sky { SkyMaterial = sky },
                AmbientLightSource = Godot.Environment.AmbientSource.Sky,
                AmbientLightEnergy = 0.55f,
                ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,
                TonemapMode = Godot.Environment.ToneMapper.Filmic,
                TonemapExposure = 1.0f,
                SsaoEnabled = true,
                SsaoRadius = 1.1f,
                SsaoIntensity = 1.5f,
                GlowEnabled = true,
                GlowIntensity = 0.65f,
                GlowBloom = 0.06f,
                GlowHdrThreshold = 1.15f,
                FogEnabled = true,
                FogLightColor = new Color("#1c2738"),
                FogDensity = 0.0018f,
                FogAerialPerspective = 0.35f,
                AdjustmentEnabled = true,
                AdjustmentSaturation = 0.98f,
                AdjustmentContrast = 1.1f
            }
        };
    }

    /// <summary>Two high floodlight banks: a shadowed key and a softer opposite fill.</summary>
    public static void AddFloodlights(Node parent)
    {
        parent.AddChild(new DirectionalLight3D
        {
            Name = "FloodlightKey",
            RotationDegrees = new Vector3(-58, -28, 0),
            LightColor = new Color("#fff4e6"),
            LightEnergy = 1.2f,
            ShadowEnabled = true,
            ShadowBlur = 1.6f,
            ShadowNormalBias = 1.4f,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel4Splits,
            // Tighter cascades keep player self-shadows (helmet on chest, arms on jersey) from stair-stepping.
            DirectionalShadowMaxDistance = 100f,
            DirectionalShadowSplit1 = 0.06f,
            DirectionalShadowSplit2 = 0.18f,
            DirectionalShadowSplit3 = 0.45f,
            DirectionalShadowBlendSplits = true
        });
        parent.AddChild(new DirectionalLight3D
        {
            Name = "FloodlightFill",
            RotationDegrees = new Vector3(-48, 152, 0),
            LightColor = new Color("#e6efff"),
            LightEnergy = 0.55f
        });
    }

    /// <summary>Lit grass material; <paramref name="stripeMeters"/> &gt; 0 adds mowing stripes along the field length.</summary>
    public static ShaderMaterial TurfMaterial(Color grass, float stripeMeters = 0f)
    {
        _turfShader ??= new Shader { Code = TurfShaderCode };
        var material = new ShaderMaterial { Shader = _turfShader };
        material.SetShaderParameter("grass", grass);
        material.SetShaderParameter("stripe_meters", stripeMeters);
        return material;
    }

    /// <summary>Builds the stadium bowl around a reference field. Team colors drive the crowd, wall pads and LEDs.</summary>
    public static Node3D CreateStadium(Color homeColor, Color awayColor)
    {
        var root = new Node3D { Name = "Stadium" };
        var rng = new Random(20_271);
        List<(Vector3 Point, Vector3 Normal)> path = PerimeterPath();

        // Ground plane beyond the runoff.
        root.AddChild(new MeshInstance3D
        {
            Name = "StadiumApron",
            Position = new Vector3(0, -0.06f, 0),
            Mesh = new PlaneMesh
            {
                Size = new Vector2(BowlHalfLength * 2f + 40f, BowlHalfWidth * 2f + 40f),
                Material = Lit(new Color("#0b1410"), roughness: 0.95f)
            }
        });

        // Padded perimeter wall in the home color with a white cap.
        AddRing(root, "WallPads", path, inset: -1.2f, height: 1.25f, baseY: 0f, depth: 0.45f,
            Lit(homeColor.Darkened(0.2f), roughness: 0.55f));
        AddRing(root, "WallCap", path, inset: -1.2f, height: 0.08f, baseY: 1.25f, depth: 0.5f,
            Lit(new Color("#e8ecef"), roughness: 0.4f));

        // Lower bowl, suite band with LED ribbon and glass, upper bowl, roof floodlights.
        float lowerStart = 2.2f;
        AddTier(root, "LowerBowl", path, lowerStart, 1.6f, LowerRows, homeColor, awayColor, rng);
        float suiteDistance = lowerStart + LowerRows * RowDepth + 0.6f;
        float suiteBase = 1.6f + LowerRows * RowRise;
        AddRing(root, "LedRibbon", path, inset: suiteDistance, height: 1.1f, baseY: suiteBase, depth: 0.15f,
            Emissive(homeColor.Lightened(0.15f), 2.4f));
        AddRing(root, "SuiteGlass", path, inset: suiteDistance + 0.8f, height: 3.6f, baseY: suiteBase + 1.1f,
            depth: 0.2f, Glass());
        float upperStart = suiteDistance + 3.5f;
        float upperBase = suiteBase + 5.2f;
        AddTier(root, "UpperBowl", path, upperStart, upperBase, UpperRows, homeColor, awayColor, rng);
        float rimDistance = upperStart + UpperRows * RowDepth + 1f;
        float rimHeight = upperBase + UpperRows * RowRise + 2f;
        AddRing(root, "RoofFascia", path, inset: rimDistance, height: 2.4f, baseY: rimHeight, depth: 0.4f,
            Lit(new Color("#1a1f27"), roughness: 0.6f));
        AddFloodlightPanels(root, path, rimDistance - 0.4f, rimHeight + 0.6f);
        return root;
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

    // ---- Geometry helpers ----------------------------------------------------------------------------------

    /// <summary>Evenly spaced samples around a rounded rectangle with outward normals.</summary>
    private static List<(Vector3 Point, Vector3 Normal)> PerimeterPath()
    {
        float a = BowlHalfLength - BowlCornerRadius;
        float b = BowlHalfWidth - BowlCornerRadius;
        float straightX = 2f * a;
        float straightZ = 2f * b;
        float arc = Mathf.Pi * 0.5f * BowlCornerRadius;
        float perimeter = 2f * (straightX + straightZ) + 4f * arc;
        int count = (int)MathF.Round(perimeter / SegmentSpacing);
        var samples = new List<(Vector3, Vector3)>(count);
        for (int i = 0; i < count; i++)
        {
            float s = (i + 0.5f) * perimeter / count;
            samples.Add(SampleRoundedRect(s, a, b, straightX, straightZ, arc));
        }

        return samples;
    }

    private static (Vector3, Vector3) SampleRoundedRect(float s, float a, float b, float sx, float sz, float arc)
    {
        float r = BowlCornerRadius;
        // Walk: +Z side (x from -a to a), corner, +X side, corner, -Z side, corner, -X side, corner.
        (float len, Func<float, (Vector3, Vector3)> at)[] parts =
        [
            (sx, t => (new Vector3(-a + t, 0, b + r), Vector3.Back)),
            (arc, t => Corner(new Vector3(a, 0, b), Mathf.Pi * 0.5f - t / r)),
            (sz, t => (new Vector3(a + r, 0, b - t), Vector3.Right)),
            (arc, t => Corner(new Vector3(a, 0, -b), -t / r)),
            (sx, t => (new Vector3(a - t, 0, -b - r), Vector3.Forward)),
            (arc, t => Corner(new Vector3(-a, 0, -b), -Mathf.Pi * 0.5f - t / r)),
            (sz, t => (new Vector3(-a - r, 0, -b + t), Vector3.Left)),
            (arc, t => Corner(new Vector3(-a, 0, b), Mathf.Pi - t / r))
        ];
        foreach ((float len, Func<float, (Vector3, Vector3)> at) in parts)
        {
            if (s <= len)
            {
                return at(s);
            }

            s -= len;
        }

        return parts[^1].at(parts[^1].len);
    }

    private static (Vector3, Vector3) Corner(Vector3 center, float angle)
    {
        var normal = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
        return (center + normal * BowlCornerRadius, normal);
    }

    /// <summary>Basis whose X follows the ring tangent, Y is up and Z points outward.</summary>
    private static Basis RingBasis(Vector3 normal)
    {
        Vector3 tangent = Vector3.Up.Cross(normal).Normalized();
        return new Basis(tangent, Vector3.Up, normal);
    }

    private static void AddRing(Node3D root, string name, List<(Vector3 Point, Vector3 Normal)> path, float inset,
        float height, float baseY, float depth, Material material)
    {
        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new BoxMesh { Size = new Vector3(SegmentSpacing + 0.15f, height, depth), Material = material },
            InstanceCount = path.Count
        };
        for (int i = 0; i < path.Count; i++)
        {
            (Vector3 p, Vector3 n) = path[i];
            mm.SetInstanceTransform(i, new Transform3D(RingBasis(n), p + n * inset + Vector3.Up * (baseY + height * 0.5f)));
        }

        root.AddChild(new MultiMeshInstance3D { Name = name, Multimesh = mm });
    }

    private static void AddTier(Node3D root, string name, List<(Vector3 Point, Vector3 Normal)> path, float startDistance,
        float startHeight, int rows, Color home, Color away, Random rng)
    {
        // Stepped concrete: one slab per row per segment.
        var steps = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new BoxMesh
            {
                Size = new Vector3(SegmentSpacing + 0.1f, RowRise, RowDepth),
                Material = Lit(new Color("#1a1d22"), roughness: 0.9f)
            },
            InstanceCount = path.Count * rows
        };

        // Crowd: one figure per seat, colored by allegiance; some seats empty.
        var crowdMesh = new BoxMesh
        {
            Size = new Vector3(0.5f, 0.78f, 0.34f),
            Material = new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 0.85f }
        };
        var crowd = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = crowdMesh,
            InstanceCount = path.Count * rows * SeatsPerSegment
        };

        Color[] neutrals = [new("#20242c"), new("#3b3f47"), new("#d9d6cf"), new("#58402f"), new("#1b2a44")];
        int seat = 0;
        for (int i = 0; i < path.Count; i++)
        {
            (Vector3 p, Vector3 n) = path[i];
            Basis basis = RingBasis(n);
            // Away fans cluster behind one end zone; the rest of the bowl leans home.
            float awayShare = p.X > BowlHalfLength * 0.55f ? 0.6f : 0.12f;
            for (int r = 0; r < rows; r++)
            {
                float distance = startDistance + r * RowDepth;
                float height = startHeight + r * RowRise;
                Vector3 rowCenter = p + n * distance;
                steps.SetInstanceTransform(i * rows + r,
                    new Transform3D(basis, rowCenter + Vector3.Up * (height - RowRise * 0.5f)));
                for (int k = 0; k < SeatsPerSegment; k++)
                {
                    float lateral = (k - (SeatsPerSegment - 1) * 0.5f) * (SegmentSpacing / SeatsPerSegment);
                    double roll = rng.NextDouble();
                    bool empty = roll < 0.04;
                    float scaleY = empty ? 0.01f : 0.85f + (float)rng.NextDouble() * 0.35f;
                    Vector3 pos = rowCenter + basis.X * (lateral + ((float)rng.NextDouble() - 0.5f) * 0.12f) +
                                  Vector3.Up * (height + 0.39f * scaleY);
                    Basis lean = basis.Rotated(Vector3.Up, ((float)rng.NextDouble() - 0.5f) * 0.5f)
                        .Scaled(new Vector3(1f, scaleY, 1f));
                    crowd.SetInstanceTransform(seat, new Transform3D(lean, pos));
                    double pick = rng.NextDouble();
                    Color shirt = pick < awayShare ? away
                        : pick < awayShare + 0.55 ? home
                        : neutrals[rng.Next(neutrals.Length)];
                    float shade = 0.7f + (float)rng.NextDouble() * 0.45f;
                    crowd.SetInstanceColor(seat, new Color(shirt.R * shade, shirt.G * shade, shirt.B * shade));
                    seat++;
                }
            }
        }

        root.AddChild(new MultiMeshInstance3D { Name = name + "Steps", Multimesh = steps });
        root.AddChild(new MultiMeshInstance3D
        {
            Name = name + "Crowd",
            Multimesh = crowd,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
    }

    private static void AddFloodlightPanels(Node3D root, List<(Vector3 Point, Vector3 Normal)> path, float distance,
        float height)
    {
        var lights = new List<Transform3D>();
        for (int i = 0; i < path.Count; i += 3)
        {
            (Vector3 p, Vector3 n) = path[i];
            // Tilt the panels toward the field.
            Basis basis = RingBasis(n).Rotated(RingBasis(n).X, 0.5f);
            lights.Add(new Transform3D(basis, p + n * distance + Vector3.Up * height));
        }

        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new BoxMesh { Size = new Vector3(2.4f, 1.1f, 0.2f), Material = Emissive(new Color("#fff6e2"), 9f) },
            InstanceCount = lights.Count
        };
        for (int i = 0; i < lights.Count; i++)
        {
            mm.SetInstanceTransform(i, lights[i]);
        }

        root.AddChild(new MultiMeshInstance3D
        {
            Name = "RoofFloodlights",
            Multimesh = mm,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
    }

    private static StandardMaterial3D Lit(Color color, float roughness) => new()
    {
        AlbedoColor = color,
        Roughness = roughness
    };

    private static StandardMaterial3D Emissive(Color color, float energy) => new()
    {
        AlbedoColor = color,
        EmissionEnabled = true,
        Emission = color,
        EmissionEnergyMultiplier = energy
    };

    private static StandardMaterial3D Glass() => new()
    {
        AlbedoColor = new Color("#0d1724"),
        Metallic = 0.6f,
        Roughness = 0.08f,
        EmissionEnabled = true,
        Emission = new Color("#ffcf8a"),
        EmissionEnergyMultiplier = 0.35f
    };

    private const string TurfShaderCode = """
        shader_type spatial;
        render_mode diffuse_burley, specular_schlick_ggx;

        uniform vec3 grass : source_color = vec3(0.18, 0.4, 0.24);
        uniform float stripe_meters = 0.0;

        varying vec3 world_pos;

        float hash(vec2 p) { return fract(sin(dot(p, vec2(127.1, 311.7))) * 43758.5453); }
        float noise(vec2 p) {
            vec2 i = floor(p); vec2 f = fract(p);
            vec2 u = f * f * (3.0 - 2.0 * f);
            return mix(mix(hash(i), hash(i + vec2(1.0, 0.0)), u.x),
                       mix(hash(i + vec2(0.0, 1.0)), hash(i + vec2(1.0, 1.0)), u.x), u.y);
        }

        void vertex() { world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz; }

        void fragment() {
            vec2 p = world_pos.xz;
            // Large patches, mid clumps and fine blade grain.
            float n = noise(p * 0.15) * 0.45 + noise(p * 1.9) * 0.3 + noise(p * 23.0) * 0.25;
            vec3 col = grass * (0.58 + 0.3 * n);
            col = mix(vec3(dot(col, vec3(0.3, 0.59, 0.11))), col, 0.78);
            float stripe = 0.0;
            if (stripe_meters > 0.0) {
                stripe = step(0.5, fract(world_pos.x / (stripe_meters * 2.0)));
                col *= mix(0.92, 1.07, stripe);
            }
            // Slight yellowing in the worn patches.
            col = mix(col, col * vec3(1.12, 1.05, 0.8), smoothstep(0.62, 0.9, noise(p * 0.4)) * 0.35);
            ALBEDO = col;
            ROUGHNESS = 0.9 - 0.08 * stripe;
            SPECULAR = 0.3;
            // Micro normal from blade grain.
            float dx = noise(p * 23.0 + vec2(0.05, 0.0)) - noise(p * 23.0);
            float dz = noise(p * 23.0 + vec2(0.0, 0.05)) - noise(p * 23.0);
            NORMAL_MAP = normalize(vec3(0.5 - dx * 2.5, 0.5 - dz * 2.5, 1.0));
            NORMAL_MAP_DEPTH = 0.6;
        }
        """;
}

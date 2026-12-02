// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// The stadium bowl: continuous stepped seating swept around a rounded-rectangle footprint, LED ribbon boards,
/// a suite level, a roof canopy with floodlight banks and an instanced, shader-drawn crowd. All geometry is
/// generated here (no external assets) and is purely visual; the crowd layout uses its own fixed local seed.
/// </summary>
internal static partial class StadiumPresentation
{
    // Bowl footprint (meters, Godot X = field length, Z = field width). Offsets are measured outward from it.
    private const float BowlHalfLength = 70f;
    private const float BowlHalfWidth = 38f;
    private const float BowlCornerRadius = 20f;
    private const float RowDepth = 0.85f;
    private const float RowRise = 0.44f;
    private const int LowerRows = 26;
    private const int UpperRows = 22;
    private const float SeatPitch = 0.56f;
    private const float AislePeriod = 15.5f;
    private const float AisleWidth = 1.3f;

    private static Shader? _crowdShader;
    private static Shader? _ledShader;
    private static Shader? _ribbonShader;
    private static Shader? _seatingShader;
    private static Shader? _haloShader;

    private readonly record struct RingPoint(Vector3 Position, Vector3 Normal, float U);

    private static (float LowerStart, float LowerBase, float LowerTop, float SuiteDistance, float SuiteBase,
        float UpperStart, float UpperBase) BowlTierGeometry()
    {
        const float lowerStart = 2.2f;
        const float lowerBase = 1.6f;
        float lowerTop = lowerBase + LowerRows * RowRise;
        float suiteDistance = lowerStart + LowerRows * RowDepth + 0.3f;
        // Clear the heads of fans standing in the top row of the lower bowl so field cameras never clip the ribbon.
        float suiteBase = lowerTop + 0.65f;
        float upperStart = suiteDistance + 0.4f;
        float upperBase = suiteBase + 5.4f;
        return (lowerStart, lowerBase, lowerTop, suiteDistance, suiteBase, upperStart, upperBase);
    }

    /// <summary>Builds the stadium bowl around a reference field. Team colors drive the crowd, seats and boards.</summary>
    public static Node3D CreateStadium(Color homeColor, Color awayColor)
    {
        var root = new Node3D { Name = "Stadium" };
        (float lowerStart, float lowerBase, float lowerTop, float suiteDistance, float suiteBase,
            float upperStart, float upperBase) = BowlTierGeometry();
        (CrowdTierData lowerCrowd, CrowdTierData upperCrowd) = BuildCrowdTiersForCheck(homeColor, awayColor);

        // Synthetic turf from the runoff to the wall.
        root.AddChild(new MeshInstance3D
        {
            Name = "StadiumApron",
            Position = new Vector3(0, -0.06f, 0),
            Mesh = new PlaneMesh
            {
                Size = new Vector2(BowlHalfLength * 2f + 40f, BowlHalfWidth * 2f + 40f),
                Material = TurfMaterial(new Color("#22421f"), lean: 1f, wear: 0f)
            }
        });

        Material concrete = Lit(new Color("#3a3d42"), 0.92f);
        Material darkSteel = Lit(new Color("#060709"), 0.85f);

        // Field-level wall: LED boards facing the field, a white cap and a walkway up to the first row.
        Extrude(root, "WallPads", [(-1.2f, 0f), (-1.2f, 1.25f)], LedBoard(homeColor, awayColor, 1.25f, 1.3f));
        Extrude(root, "WallCap", [(-1.2f, 1.25f), (-0.6f, 1.25f), (-0.6f, 1.05f), (2.2f, 1.05f), (2.2f, 1.6f)],
            Lit(new Color("#d8dbd8"), 0.5f));

        Extrude(root, "LowerBowl", Steps(lowerStart, lowerBase, LowerRows), Seating(homeColor));
        AddCrowd(root, "LowerBowlCrowd", lowerCrowd, homeColor, awayColor);

        // Suite level: bulkhead parapet, LED ribbon fascia, recessed lit glass, soffit.
        Extrude(root, "LedRibbonCurb",
            [(suiteDistance - 0.3f, lowerTop), (suiteDistance - 0.3f, suiteBase), (suiteDistance, suiteBase)],
            concrete);
        Extrude(root, "LedRibbon", [(suiteDistance, suiteBase), (suiteDistance, suiteBase + 1.1f)],
            RibbonBoard(homeColor, awayColor, 1.1f, 2.0f));
        Extrude(root, "SuiteDeck", [(suiteDistance, suiteBase + 1.1f), (suiteDistance + 1.4f, suiteBase + 1.1f)],
            concrete);
        Extrude(root, "SuiteGlass", [(suiteDistance + 1.4f, suiteBase + 1.1f), (suiteDistance + 1.6f, suiteBase + 4.4f)],
            Glass());
        Extrude(root, "SuiteSoffit", [(suiteDistance + 1.6f, suiteBase + 4.4f), (suiteDistance - 0.2f, suiteBase + 4.6f),
            (suiteDistance - 0.2f, suiteBase + 5.4f)], darkSteel);

        Extrude(root, "UpperBowl", Steps(upperStart, upperBase, UpperRows), Seating(homeColor));
        AddCrowd(root, "UpperBowlCrowd", upperCrowd, homeColor, awayColor);

        // Back wall and a cantilevered roof canopy carrying the floodlight banks along its leading edge.
        float rimDistance = upperStart + UpperRows * RowDepth;
        float rimHeight = upperBase + UpperRows * RowRise;
        Extrude(root, "RoofFascia", [(rimDistance, rimHeight), (rimDistance, rimHeight + 6.5f),
            (rimDistance - 16f, rimHeight + 9.5f), (rimDistance - 16f, rimHeight + 11f), (rimDistance + 1f, rimHeight + 8f),
            (rimDistance + 1f, 0f)], darkSteel);
        AddFloodlightPanels(root, rimDistance - 15.6f, rimHeight + 9.2f);

        // Video boards hang over both end zones just under the canopy's leading edge, below the lamps and about
        // two meters above the upper-deck fans. Each mount faces the field; VideoBoards builds the screens.
        float boardOffset = BowlHalfLength + rimDistance - 15.2f;
        foreach (float end in new[] { -1f, 1f })
        {
            root.AddChild(new Marker3D
            {
                Name = end < 0 ? "VideoBoardMountWest" : "VideoBoardMountEast",
                Transform = new Transform3D(new Basis(Vector3.Up, -end * Mathf.Pi * 0.5f),
                    new Vector3(end * boardOffset, rimHeight + 1.3f, 0))
            });
        }

        return root;
    }

    /// <summary>Samples the footprint offset outward by <paramref name="offset"/> meters, with base-ring arc length U.</summary>
    private static RingPoint[] Ring(float offset)
    {
        float radius = BowlCornerRadius + offset;
        float a = BowlHalfLength - BowlCornerRadius;
        float b = BowlHalfWidth - BowlCornerRadius;
        var points = new List<RingPoint>(160);
        float u = 0;

        void Straight(Vector3 from, Vector3 to, Vector3 normal, int count)
        {
            float length = from.DistanceTo(to);
            for (int i = 0; i < count; i++)
            {
                float t = (float)i / count;
                points.Add(new RingPoint(from.Lerp(to, t) + normal * radius, normal, u + t * length));
            }

            u += length;
        }

        void Corner(Vector3 center, float start, int count)
        {
            float arc = BowlCornerRadius * Mathf.Pi * 0.5f;
            for (int i = 0; i < count; i++)
            {
                float angle = start - Mathf.Pi * 0.5f * i / count;
                var normal = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
                points.Add(new RingPoint(center + normal * radius, normal, u + arc * i / count));
            }

            u += arc;
        }

        Straight(new Vector3(-a, 0, b), new Vector3(a, 0, b), Vector3.Back, 48);
        Corner(new Vector3(a, 0, b), Mathf.Pi * 0.5f, 16);
        Straight(new Vector3(a, 0, b), new Vector3(a, 0, -b), Vector3.Right, 16);
        Corner(new Vector3(a, 0, -b), 0f, 16);
        Straight(new Vector3(a, 0, -b), new Vector3(-a, 0, -b), Vector3.Forward, 48);
        Corner(new Vector3(-a, 0, -b), -Mathf.Pi * 0.5f, 16);
        Straight(new Vector3(-a, 0, -b), new Vector3(-a, 0, b), Vector3.Left, 16);
        Corner(new Vector3(-a, 0, b), Mathf.Pi, 16);
        return [.. points];
    }

    private static float RingLength => 4f * (BowlHalfLength - BowlCornerRadius) +
        4f * (BowlHalfWidth - BowlCornerRadius) + Mathf.Pi * 2f * BowlCornerRadius;

    private static bool IsAisle(float u) => ((u % AislePeriod) + AislePeriod) % AislePeriod < AisleWidth;

    private static (float D, float H)[] Steps(float start, float baseHeight, int rows)
    {
        var profile = new List<(float, float)> { (start, baseHeight) };
        for (int r = 0; r < rows; r++)
        {
            float d = start + (r + 1) * RowDepth;
            float h = baseHeight + r * RowRise;
            profile.Add((d, h));
            profile.Add((d, h + RowRise));
        }

        return [.. profile];
    }

    /// <summary>
    /// Sweeps a cross-section of (outward offset, height) points around the bowl. Each profile segment gets a
    /// flat normal facing the field or the sky; UV is (base-ring arc length, distance along the profile).
    /// </summary>
    private static void Extrude(Node3D root, string name, (float D, float H)[] profile, Material material)
    {
        RingPoint[][] rings = [.. profile.Select(p => Ring(p.D))];
        int count = rings[0].Length;
        var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        float v = 0;
        for (int k = 0; k + 1 < profile.Length; k++)
        {
            (float d0, float h0) = profile[k];
            (float d1, float h1) = profile[k + 1];
            float segment = new Vector2(d1 - d0, h1 - h0).Length();
            if (segment < 0.0001f)
            {
                continue;
            }

            // Profile normal: the segment direction turned toward the field and up.
            float outward = -(h1 - h0) / segment;
            float up = (d1 - d0) / segment;
            for (int i = 0; i < count; i++)
            {
                int j = (i + 1) % count;
                float ui = rings[k][i].U;
                float uj = j == 0 ? RingLength : rings[k][j].U;
                Vector3 ni = (rings[k][i].Normal * outward + Vector3.Up * up).Normalized();
                Vector3 nj = (rings[k][j].Normal * outward + Vector3.Up * up).Normalized();
                Vector3 a = rings[k][i].Position + Vector3.Up * h0;
                Vector3 b = rings[k][j].Position + Vector3.Up * h0;
                Vector3 c = rings[k + 1][j].Position + Vector3.Up * h1;
                Vector3 d = rings[k + 1][i].Position + Vector3.Up * h1;
                void Vertex(Vector3 p, Vector3 n, float u, float vv)
                {
                    tool.SetNormal(n);
                    tool.SetUV(new Vector2(u, vv));
                    tool.AddVertex(p);
                }

                Vertex(a, ni, ui, v);
                Vertex(c, nj, uj, v + segment);
                Vertex(b, nj, uj, v);
                Vertex(a, ni, ui, v);
                Vertex(d, ni, ui, v + segment);
                Vertex(c, nj, uj, v + segment);
            }

            v += segment;
        }

        tool.SetMaterial(material);
        root.AddChild(new MeshInstance3D { Name = name, Mesh = tool.Commit() });
    }

    internal sealed record CrowdTierData(List<Transform3D> Transforms, List<Color> Shirts, List<Color> Traits);

    internal static (CrowdTierData Lower, CrowdTierData Upper) BuildCrowdTiersForCheck(Color homeColor, Color awayColor)
    {
        var rng = new Random(20_271);
        (float lowerStart, float lowerBase, _, _, _, float upperStart, float upperBase) = BowlTierGeometry();
        CrowdTierData lower = BuildCrowdTier(lowerStart, lowerBase, LowerRows, homeColor, awayColor, rng);
        CrowdTierData upper = BuildCrowdTier(upperStart, upperBase, UpperRows, homeColor, awayColor, rng);
        return (lower, upper);
    }

    private static CrowdTierData BuildCrowdTier(float start, float baseHeight, int rows, Color home, Color away,
        Random rng)
    {
        var transforms = new List<Transform3D>(rows * 900);
        var shirts = new List<Color>(rows * 900);
        var traits = new List<Color>(rows * 900);
        Color[] neutrals =
        [
            new("#16181c"), new("#1d2026"), new("#262a33"), new("#2f3440"), new("#b8b4ab"),
            new("#555a62"), new("#c9c5ba"), new("#0f1012"), new("#d8dcd6")
        ];
        for (int r = 0; r < rows; r++)
        {
            float d = start + r * RowDepth + RowDepth * 0.55f;
            float h = baseHeight + r * RowRise;
            RingPoint[] ring = Ring(d);
            float carry = (float)rng.NextDouble() * SeatPitch;
            for (int i = 0; i < ring.Length; i++)
            {
                RingPoint p0 = ring[i];
                RingPoint p1 = ring[(i + 1) % ring.Length];
                float u1 = i + 1 == ring.Length ? RingLength : p1.U;
                float length = p0.Position.DistanceTo(p1.Position);
                for (float s = carry; s < length; s += SeatPitch)
                {
                    float t = s / length;
                    float u = Mathf.Lerp(p0.U, u1, t);
                    if (IsAisle(u) || rng.NextDouble() < 0.05)
                    {
                        continue;
                    }

                    Vector3 normal = p0.Normal.Lerp(p1.Normal, t).Normalized();
                    Vector3 position = p0.Position.Lerp(p1.Position, t);
                    // Away fans cluster behind one end zone; the rest of the bowl leans strongly home (>=65% home share).
                    bool awaySection = position.X > BowlHalfLength * 0.55f;
                    float awayShare = awaySection ? 0.28f : 0.04f;
                    float homeShare = awaySection ? 0.54f : 0.76f;
                    double pick = rng.NextDouble();
                    Color shirt = pick < awayShare ? away
                        : pick < awayShare + homeShare ? home
                        : neutrals[rng.Next(neutrals.Length)];
                    float shade = 0.66f + (float)rng.NextDouble() * 0.34f;
                    bool seated = rng.NextDouble() < 0.18;
                    float height = (seated ? 0.78f : 1f) * (0.92f + (float)rng.NextDouble() * 0.14f);
                    Vector3 facing = -normal;
                    var basis = new Basis(Vector3.Up.Cross(facing).Normalized(), Vector3.Up, facing)
                        .Rotated(Vector3.Up, ((float)rng.NextDouble() - 0.5f) * 0.6f)
                        .Scaled(new Vector3(0.94f + (float)rng.NextDouble() * 0.16f, height, 1f));
                    transforms.Add(new Transform3D(basis, position + Vector3.Up * (h + 0.5f * height) +
                        Vector3.Up.Cross(facing).Normalized() * ((float)rng.NextDouble() - 0.5f) * 0.08f));
                    // Skin tone, hair or cap, pose (arms up when high), animation phase.
                    var trait = new Color((float)rng.NextDouble(), (float)rng.NextDouble(),
                        (float)rng.NextDouble(), (float)rng.NextDouble());
                    // Allegiance in alpha (1 home, 0 away): shirts say it; neutral shirts follow their section.
                    bool homeFan = shirt == home || (shirt != away && trait.A * 13.7f % 1f >= awayShare + 0.03f);
                    shirts.Add(new Color(shirt.R * shade, shirt.G * shade, shirt.B * shade, homeFan ? 1f : 0f));
                    traits.Add(trait);
                }

                carry = SeatPitch - ((length - carry) % SeatPitch);
                if (carry >= SeatPitch)
                {
                    carry -= SeatPitch;
                }
            }
        }

        return new CrowdTierData(transforms, shirts, traits);
    }

    private static void AddCrowd(Node3D root, string name, CrowdTierData tier, Color home, Color away)
    {
        _crowdShader ??= new Shader { Code = CrowdShaderCode };
        var material = new ShaderMaterial { Shader = _crowdShader };
        material.SetShaderParameter("cap_color", home);
        material.SetShaderParameter("away_cap_color", away);
        material.SetShaderParameter("home_trim", Colors.White);
        material.SetShaderParameter("away_trim", Colors.White);
        var mesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            UseCustomData = true,
            Mesh = new QuadMesh { Size = new Vector2(0.66f, 1f), Material = material },
            InstanceCount = tier.Transforms.Count
        };
        for (int i = 0; i < tier.Transforms.Count; i++)
        {
            mesh.SetInstanceTransform(i, tier.Transforms[i]);
            mesh.SetInstanceColor(i, tier.Shirts[i]);
            mesh.SetInstanceCustomData(i, tier.Traits[i]);
        }

        root.AddChild(new MultiMeshInstance3D
        {
            Name = name,
            Multimesh = mesh,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
    }

    /// <summary>
    /// Sets how hard each team's fans are cheering, 0 (normal) to 1 (a score): arms up, jumping, waving, and
    /// an optional brief rally-card flash on scores. The exhibition's video boards drive this. Presentation only.
    /// </summary>
    public static void CheerCrowd(Node3D stadium, float home, float away, float homeSign = 0f, float awaySign = 0f)
    {
        foreach (string name in new[] { "LowerBowlCrowd", "UpperBowlCrowd" })
        {
            if (stadium.GetNodeOrNull<MultiMeshInstance3D>(name)?.Multimesh?.Mesh?.SurfaceGetMaterial(0)
                is ShaderMaterial crowd)
            {
                crowd.SetShaderParameter("home_cheer", Mathf.Clamp(home, 0f, 1f));
                crowd.SetShaderParameter("away_cheer", Mathf.Clamp(away, 0f, 1f));
                crowd.SetShaderParameter("home_sign", Mathf.Clamp(homeSign, 0f, 1f));
                crowd.SetShaderParameter("away_sign", Mathf.Clamp(awaySign, 0f, 1f));
            }
        }
    }

    public static void SetCrowdTrimColors(Node3D stadium, Color homeTrim, Color awayTrim)
    {
        foreach (string name in new[] { "LowerBowlCrowd", "UpperBowlCrowd" })
        {
            if (stadium.GetNodeOrNull<MultiMeshInstance3D>(name)?.Multimesh?.Mesh?.SurfaceGetMaterial(0)
                is ShaderMaterial crowd)
            {
                crowd.SetShaderParameter("home_trim", homeTrim);
                crowd.SetShaderParameter("away_trim", awayTrim);
            }
        }
    }

    /// <summary>Binds the live event-message texture rendered by <see cref="VideoBoards"/> onto the suite LED ribbon.</summary>
    public static void BindRibbonTexture(Node3D stadium, Texture2D? texture)
    {
        if (stadium.GetNodeOrNull<MeshInstance3D>("LedRibbon")?.Mesh?.SurfaceGetMaterial(0) is ShaderMaterial ribbon &&
            texture is not null)
        {
            ribbon.SetShaderParameter("message_tex", texture);
        }
    }

    /// <summary>
    /// Updates the stadium's suite-level LED ribbon board and field-level chevron wall accent from committed
    /// match events or situational prompts (such as 3rd-down home DEFENSE). Presentation only.
    /// </summary>
    public static void SetRibbonBoardState(Node3D stadium, bool active, Color primaryColor, Color accentColor,
        float scrollSpeed = 2.4f)
    {
        if (stadium.GetNodeOrNull<MeshInstance3D>("LedRibbon")?.Mesh?.SurfaceGetMaterial(0) is ShaderMaterial ribbon)
        {
            ribbon.SetShaderParameter("message_active", active ? 1f : 0f);
            ribbon.SetShaderParameter("accent_color", accentColor);
            ribbon.SetShaderParameter("scroll_speed", scrollSpeed);
        }

        if (stadium.GetNodeOrNull<MeshInstance3D>("WallPads")?.Mesh?.SurfaceGetMaterial(0) is ShaderMaterial wall)
        {
            wall.SetShaderParameter("event_color", primaryColor);
            wall.SetShaderParameter("event_mix", active ? 0.55f : 0f);
        }
    }

    private static void AddFloodlightPanels(Node3D root, float distance, float height)
    {
        RingPoint[] ring = Ring(distance);
        var lights = new List<Transform3D>();
        for (int i = 0; i < ring.Length; i += 2)
        {
            RingPoint p = ring[i];
            Vector3 facing = -p.Normal;
            // Aim the lamp faces down toward the field.
            var basis = new Basis(Vector3.Up.Cross(facing).Normalized(), Vector3.Up, facing);
            basis = basis.Rotated(basis.X, -0.75f);
            lights.Add(new Transform3D(basis, p.Position + Vector3.Up * height));
        }

        var mm = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new BoxMesh { Size = new Vector3(2.6f, 0.9f, 0.18f), Material = Emissive(new Color("#fff6e2"), 12f) },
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

        // Each lamp blooms in the lens: a camera-facing halo with a faint horizontal streak.
        _haloShader ??= new Shader { Code = HaloShaderCode };
        var halos = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new QuadMesh { Size = Vector2.One, Material = new ShaderMaterial { Shader = _haloShader } },
            InstanceCount = lights.Count
        };
        for (int i = 0; i < lights.Count; i++)
        {
            halos.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(Vector3.One * 12f), lights[i].Origin));
        }

        root.AddChild(new MultiMeshInstance3D
        {
            Name = "FloodlightHalos",
            Multimesh = halos,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
    }

    private static ShaderMaterial Seating(Color home)
    {
        _seatingShader ??= new Shader { Code = SeatingShaderCode };
        var material = new ShaderMaterial { Shader = _seatingShader };
        material.SetShaderParameter("seat", home.Darkened(0.35f));
        material.SetShaderParameter("aisle_period", AislePeriod);
        material.SetShaderParameter("aisle_width", AisleWidth);
        material.SetShaderParameter("seat_pitch", SeatPitch);
        return material;
    }

    private static ShaderMaterial LedBoard(Color home, Color away, float height, float energy)
    {
        _ledShader ??= new Shader { Code = LedShaderCode };
        var material = new ShaderMaterial { Shader = _ledShader };
        material.SetShaderParameter("home", home);
        material.SetShaderParameter("away", away);
        material.SetShaderParameter("board_height", height);
        material.SetShaderParameter("energy", energy);
        material.SetShaderParameter("event_color", home);
        material.SetShaderParameter("event_mix", 0f);
        return material;
    }

    private static ShaderMaterial RibbonBoard(Color home, Color away, float height, float energy)
    {
        _ribbonShader ??= new Shader { Code = RibbonShaderCode };
        var material = new ShaderMaterial { Shader = _ribbonShader };
        material.SetShaderParameter("home", home);
        material.SetShaderParameter("away", away);
        material.SetShaderParameter("accent_color", home);
        material.SetShaderParameter("board_height", height);
        material.SetShaderParameter("energy", energy);
        material.SetShaderParameter("message_active", 0f);
        return material;
    }

    private static StandardMaterial3D Lit(Color color, float roughness) => new()
    {
        AlbedoColor = color,
        Roughness = roughness,
        CullMode = BaseMaterial3D.CullModeEnum.Disabled
    };

    private static StandardMaterial3D Emissive(Color color, float energy) => new()
    {
        AlbedoColor = color,
        EmissionEnabled = true,
        Emission = color,
        EmissionEnergyMultiplier = energy
    };

    private static Shader? _suiteShader;

    /// <summary>Suite windows: dark reflective glass with mullions and warm, uneven interior light.</summary>
    private static ShaderMaterial Glass()
    {
        _suiteShader ??= new Shader { Code = SuiteShaderCode };
        return new ShaderMaterial { Shader = _suiteShader };
    }

    private const string SeatingShaderCode = """
        shader_type spatial;
        render_mode cull_disabled, diffuse_burley;

        uniform vec3 seat : source_color = vec3(0.1, 0.2, 0.4);
        uniform float aisle_period = 15.5;
        uniform float aisle_width = 1.3;
        uniform float seat_pitch = 0.56;
        varying vec3 world_normal;

        void vertex() { world_normal = (MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz; }

        void fragment() {
            float u = UV.x;
            bool aisle = mod(u, aisle_period) < aisle_width;
            bool tread = world_normal.y > 0.5;
            vec3 concrete = vec3(0.26, 0.27, 0.28);
            vec3 col = concrete;
            if (tread && !aisle) {
                // Rows of moulded seats: back rests toward the riser, gaps between seats.
                float across = fract(u / seat_pitch);
                float gap = smoothstep(0.0, 0.08, across) * smoothstep(1.0, 0.92, across);
                col = mix(concrete * 0.6, seat, gap);
            } else if (!tread) {
                col = concrete * 0.72;
            }
            if (aisle) {
                col *= 1.15;
            }
            ALBEDO = col;
            ROUGHNESS = tread && !aisle ? 0.45 : 0.9;
        }
        """;

    private const string LedShaderCode = """
        shader_type spatial;
        render_mode cull_disabled;

        uniform vec3 home : source_color = vec3(0.2, 0.4, 0.8);
        uniform vec3 away : source_color = vec3(0.8, 0.3, 0.2);
        uniform vec3 event_color : source_color = vec3(0.2, 0.4, 0.8);
        uniform float event_mix : hint_range(0.0, 1.0) = 0.0;
        uniform float board_height = 1.2;
        uniform float energy = 1.5;

        // Animated team-color graphics in panels; no text or third-party marks.
        void fragment() {
            float u = UV.x - TIME * (2.5 + event_mix * 1.4);
            float v = clamp(UV.y / board_height, 0.0, 1.0);
            float panel = floor(u / 24.0);
            float local = fract(u / 24.0);
            bool alt = mod(panel, 3.0) == 1.0;
            vec3 base = mix(alt ? away : home, event_color, event_mix);
            vec3 col = base * mix(0.35, 1.0, v);
            // Chevron sweep and a bright rule along the top.
            float chevron = fract(local * 12.0 + abs(v - 0.5) * 1.6 - TIME * (0.6 + event_mix * 0.7));
            col = mix(col, mix(base, vec3(1.0), 0.6), smoothstep(0.82, 0.9, chevron) * 0.7);
            col = mix(col, vec3(0.95), smoothstep(0.88, 0.93, v));
            // Panel seams and the LED pixel grid where it can resolve.
            col *= smoothstep(0.0, 0.004, local) * smoothstep(1.0, 0.996, local);
            vec2 cell = fract(vec2(UV.x, UV.y) * 45.0) - 0.5;
            float footprint = length(fwidth(UV)) * 45.0;
            float dots = mix(smoothstep(0.5, 0.25, length(cell)), 0.6, clamp(footprint, 0.0, 1.0));
            ALBEDO = vec3(0.02);
            ROUGHNESS = 0.3;
            EMISSION = col * energy * (1.0 + 0.18 * event_mix) * (0.55 + 0.45 * dots);
        }
        """;

    private const string RibbonShaderCode = """
        shader_type spatial;
        render_mode cull_disabled;

        uniform vec3 home : source_color = vec3(0.2, 0.4, 0.8);
        uniform vec3 away : source_color = vec3(0.8, 0.3, 0.2);
        uniform vec3 accent_color : source_color = vec3(0.95);
        uniform sampler2D message_tex : source_color, filter_linear, repeat_disable;
        uniform float message_active = 0.0;
        uniform float panel_meters = 17.6;
        uniform float scroll_speed = 2.4;
        uniform float board_height = 1.1;
        uniform float energy = 2.0;

        // Suite fascia ribbon: animated chevron panels when idle, and crisp event-driven messages when active.
        void fragment() {
            float v = clamp(UV.y / board_height, 0.0, 1.0);
            vec3 col;
            if (message_active > 0.5) {
                float u = UV.x - TIME * scroll_speed;
                float local_u = fract(u / panel_meters);
                // Ring() winds counter-clockwise around the bowl so UV.x runs right-to-left from the field,
                // while UV.y runs bottom-to-top; flip both so the 2D SubViewport texture reads left-to-right upright.
                // Derive footprint on continuous UV before fract() so panel wrap seams never spike derivatives.
                vec2 tex_uv = vec2(1.0 - local_u, 1.0 - v);
                vec2 dx = clamp(dFdx(vec2(-u / panel_meters, -v)), vec2(-0.02), vec2(0.02));
                vec2 dy = clamp(dFdy(vec2(-u / panel_meters, -v)), vec2(-0.02), vec2(0.02));
                vec3 msg = texture(message_tex, clamp(tex_uv + dx * 0.375 + dy * 0.125, vec2(0.0), vec2(1.0))).rgb;
                msg += texture(message_tex, clamp(tex_uv - dx * 0.375 - dy * 0.125, vec2(0.0), vec2(1.0))).rgb;
                msg += texture(message_tex, clamp(tex_uv + dx * 0.125 - dy * 0.375, vec2(0.0), vec2(1.0))).rgb;
                msg += texture(message_tex, clamp(tex_uv - dx * 0.125 + dy * 0.375, vec2(0.0), vec2(1.0))).rgb;
                col = msg * 0.25;
                float sweep = exp(-pow((fract(u / panel_meters - TIME * 0.15) - 0.5) * 10.0, 2.0));
                col += accent_color * sweep * 0.12;
                col *= smoothstep(0.0, 0.005, local_u) * smoothstep(1.0, 0.995, local_u);
            } else {
                float u = UV.x - TIME * 2.5;
                float panel = floor(u / 24.0);
                float local = fract(u / 24.0);
                bool alt = mod(panel, 3.0) == 1.0;
                vec3 base = alt ? away : home;
                col = base * mix(0.35, 1.0, v);
                float chevron = fract(local * 12.0 + abs(v - 0.5) * 1.6 - TIME * 0.6);
                col = mix(col, mix(base, vec3(1.0), 0.6), smoothstep(0.82, 0.9, chevron) * 0.7);
                col = mix(col, vec3(0.95), smoothstep(0.88, 0.93, v));
                col *= smoothstep(0.0, 0.004, local) * smoothstep(1.0, 0.996, local);
            }
            vec2 cell = fract(vec2(UV.x, UV.y) * 45.0) - 0.5;
            float footprint = length(fwidth(UV)) * 45.0;
            float dots = mix(smoothstep(0.5, 0.25, length(cell)), 0.6, clamp(footprint, 0.0, 1.0));
            ALBEDO = vec3(0.02);
            ROUGHNESS = 0.3;
            EMISSION = col * energy * (0.55 + 0.45 * dots);
        }
        """;

    private const string SuiteShaderCode = """
        shader_type spatial;
        render_mode cull_disabled;

        float hash(float n) { return fract(sin(n * 91.7) * 43758.5453); }

        void fragment() {
            float bay = floor(UV.x / 3.2);
            float x = fract(UV.x / 3.2);
            float y = UV.y / 3.3;
            float mullion = smoothstep(0.0, 0.02, x) * smoothstep(1.0, 0.98, x) * smoothstep(0.0, 0.04, y) *
                smoothstep(1.0, 0.94, y);
            // Each suite is lit differently; a few are dark.
            float lit = hash(bay) > 0.25 ? 0.2 + 0.5 * hash(bay + 3.1) : 0.02;
            vec3 interior = mix(vec3(1.0, 0.74, 0.46), vec3(0.8, 0.86, 1.0), hash(bay + 7.0)) * lit;
            // Light falls off toward the back of the suite and under the ceiling.
            interior *= mix(0.35, 1.0, smoothstep(0.95, 0.4, y));
            // People and furniture silhouettes break up the light near the bottom of the glass.
            float clutter = step(0.55, hash(floor(UV.x * 3.0) + bay)) * (1.0 - smoothstep(0.25, 0.45, y));
            ALBEDO = vec3(0.01, 0.015, 0.02);
            METALLIC = 0.4;
            ROUGHNESS = 0.06;
            EMISSION = interior * mullion * (1.0 - clutter * 0.8) * 0.32;
        }
        """;

    private const string HaloShaderCode = """
        shader_type spatial;
        render_mode unshaded, blend_add, depth_draw_never, cull_disabled, shadows_disabled, fog_disabled;

        uniform vec3 tint : source_color = vec3(1.0, 0.94, 0.82);
        uniform float strength = 0.5;

        void vertex() {
            // Billboard at the instance position and size, pulled a few meters toward the camera so the canopy
            // around the lamp does not cut the halo off.
            float size = length(MODEL_MATRIX[0].xyz);
            MODELVIEW_MATRIX = VIEW_MATRIX * mat4(INV_VIEW_MATRIX[0] * size, INV_VIEW_MATRIX[1] * size,
                INV_VIEW_MATRIX[2] * size, MODEL_MATRIX[3]);
            vec3 center = MODELVIEW_MATRIX[3].xyz;
            MODELVIEW_MATRIX[3].xyz = center - normalize(center) * min(4.0, length(center) * 0.5);
        }

        void fragment() {
            vec2 q = UV - 0.5;
            float r2 = dot(q, q) * 4.0;
            float halo = exp(-r2 * 34.0) * 0.7 + exp(-r2 * 6.0) * 0.22;
            float streak = exp(-abs(q.y) * 90.0) * (1.0 - smoothstep(0.0, 0.5, abs(q.x))) * 0.18;
            ALBEDO = tint * (halo + streak) * strength;
        }
        """;

    private const string CrowdShaderCode = """
        shader_type spatial;
        render_mode cull_disabled, diffuse_burley, specular_disabled;

        uniform vec3 cap_color : source_color = vec3(0.2, 0.3, 0.6);
        uniform vec3 away_cap_color : source_color = vec3(0.6, 0.2, 0.2);
        uniform vec3 home_trim : source_color = vec3(0.95);
        uniform vec3 away_trim : source_color = vec3(0.95);
        uniform float excitement : hint_range(0.0, 1.0) = 0.45;
        // Per-team cheering and brief score rally-card flash, 0..1; fans pick theirs from allegiance in COLOR.a.
        uniform float home_cheer : hint_range(0.0, 1.0) = 0.0;
        uniform float away_cheer : hint_range(0.0, 1.0) = 0.0;
        uniform float home_sign : hint_range(0.0, 1.0) = 0.0;
        uniform float away_sign : hint_range(0.0, 1.0) = 0.0;

        varying vec4 traits;
        varying vec3 shirt;
        varying float home_fan;
        varying float raise;
        varying float cheer;
        varying float sign_active;
        varying float sign_wave;

        void vertex() {
            traits = INSTANCE_CUSTOM;
            shirt = COLOR.rgb;
            home_fan = COLOR.a;
            cheer = home_fan > 0.5 ? home_cheer : away_cheer;
            float sign_level = home_fan > 0.5 ? home_sign : away_sign;
            vec3 seat_pos = (MODEL_MATRIX * vec4(0.0, 0.0, 0.0, 1.0)).xyz;
            float bowl_angle = atan(seat_pos.z, seat_pos.x);
            float wave = 0.5 + 0.5 * sin(bowl_angle * 4.0 - TIME * 5.2 + traits.w * 0.8);
            sign_wave = wave;
            float card_holder = step(0.50, fract(traits.x * 13.7 + traits.y * 29.3));
            sign_active = card_holder * step(0.25, sign_level * mix(0.45, 1.0, wave));
            float phase = traits.w * 6.2832;
            float rate = 2.2 + traits.w * 1.6;
            // Some fans bounce; excitement raises arms across more of the crowd, and a cheer makes them jump.
            VERTEX.y += sin(TIME * rate + phase) * 0.025 * (0.3 + excitement);
            VERTEX.y += max(sin(TIME * rate * 2.4 + phase), 0.0) * 0.16 * cheer * step(0.25, traits.z);
            VERTEX.y += max(sin(bowl_angle * 4.0 - TIME * 5.2), 0.0) * 0.08 * sign_level;
            raise = max(step(1.0 - excitement * 0.5 - cheer * 0.72, traits.z), sign_active);
        }

        float capsule(vec2 p, vec2 a, vec2 b, float r) {
            vec2 pa = p - a, ba = b - a;
            float h = clamp(dot(pa, ba) / dot(ba, ba), 0.0, 1.0);
            return length(pa - ba * h) - r;
        }

        float rbox(vec2 p, vec2 c, vec2 h, float r) {
            vec2 d = abs(p - c) - h + r;
            return length(max(d, 0.0)) + min(max(d.x, d.y), 0.0) - r;
        }

        void fragment() {
            // Quad space in meters: x across (0.66 m), y up (1 m) from the waist of a standing adult.
            vec2 p = vec2((UV.x - 0.5) * 0.66, (1.0 - UV.y));
            float sway = sin(TIME * 1.3 + traits.w * 20.0) * 0.02;
            vec2 head_c = vec2(sway, 0.84);
            float head = length((p - head_c) * vec2(1.0, 0.86)) - 0.095;
            float neck = rbox(p, vec2(sway * 0.5, 0.71), vec2(0.04, 0.05), 0.02);
            float torso = rbox(p, vec2(0.0, 0.33), vec2(0.18, 0.34), 0.08);
            float arms;
            if (raise > 0.5) {
                float wave = sin(TIME * (3.0 + cheer * 6.0) + traits.w * 9.0) * (0.04 + cheer * 0.05);
                arms = min(capsule(p, vec2(-0.15, 0.6), vec2(-0.25 + wave, 0.98), 0.045),
                           capsule(p, vec2(0.15, 0.6), vec2(0.25 - wave, 0.98), 0.045));
            } else {
                arms = min(capsule(p, vec2(-0.17, 0.6), vec2(-0.22, 0.24), 0.05),
                           capsule(p, vec2(0.17, 0.6), vec2(0.22, 0.24), 0.05));
            }
            float body = min(torso, min(neck, arms));
            float d = min(head, body);
            float card_d = 1e5;
            vec2 card_sp = vec2(0.0);
            if (sign_active > 0.5) {
                float tilt = sin(TIME * 7.5 + traits.w * 12.0) * 0.16;
                vec2 sc = vec2(sin(TIME * 5.5 + traits.w * 9.0) * 0.03, 0.83 + 0.04 * sign_wave);
                vec2 sp = p - sc;
                float ct = cos(tilt), st = sin(tilt);
                card_sp = vec2(ct * sp.x - st * sp.y, st * sp.x + ct * sp.y);
                card_d = rbox(card_sp, vec2(0.0), vec2(0.24, 0.16), 0.025);
                d = min(d, card_d);
            }
            float aa = max(fwidth(d), 1e-4);
            ALPHA = 1.0 - smoothstep(-aa, aa, d);
            ALPHA_SCISSOR_THRESHOLD = 0.5;

            if (sign_active > 0.5 && card_d < 0.005) {
                vec3 team_card = home_fan > 0.5 ? cap_color : away_cap_color;
                vec3 trim_card = home_fan > 0.5 ? home_trim : away_trim;
                bool border = card_d > -0.028;
                bool chevron_bar = abs(card_sp.y + abs(card_sp.x) * 0.28 - 0.015) < 0.036;
                vec3 card_col = border ? vec3(0.95) : chevron_bar ? mix(trim_card, vec3(0.96), 0.35) : team_card;
                ALBEDO = card_col;
                ROUGHNESS = 0.55;
                EMISSION = card_col * 0.32;
                BACKLIGHT = vec3(0.0);
            } else {
                // Skin from deep brown to fair; hair dark to blond, or a team cap.
                vec3 skin = mix(vec3(0.20, 0.11, 0.07), vec3(0.80, 0.60, 0.48), traits.x);
                vec3 hair = mix(vec3(0.03, 0.025, 0.02), vec3(0.45, 0.33, 0.18), fract(traits.y * 7.0) * fract(traits.y * 7.0));
                bool cap = traits.y > 0.72;
                vec3 col = shirt;
                if (head < 0.0 || (neck < 0.0 && torso > 0.0)) {
                    col = skin;
                    float top = p.y - head_c.y;
                    if (head < 0.0 && top > (cap ? 0.015 : 0.03)) {
                        col = cap ? (home_fan > 0.5 ? cap_color : away_cap_color) * 0.8 : hair;
                    }
                } else if (arms < 0.0 && torso > 0.0) {
                    // Short sleeves: the forearms show skin.
                    bool forearm = raise > 0.5 ? p.y > 0.76 : p.y < 0.42;
                    col = forearm ? skin : shirt * 0.9;
                }
                // Round the figure: darker at the silhouette and lower down where the row ahead occludes light.
                float edge = clamp(-d / 0.06, 0.0, 1.0);
                float occlusion = mix(0.45, 1.0, smoothstep(0.05, 0.6, p.y));
                ALBEDO = col * mix(0.6, 1.0, edge) * occlusion * 0.8;
                ROUGHNESS = 0.9;
                EMISSION = vec3(0.0);
                BACKLIGHT = col * 0.15;
            }
        }
        """;
}

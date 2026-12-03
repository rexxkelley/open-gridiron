// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

internal static class PracticeField
{
    internal static readonly Color HomeColor = new("#4ebaff");
    internal static readonly Color AwayColor = new("#ff9059");
    // Natural grass under lights, the runoff a little darker and unmown, and slightly warm latex field paint.
    private static readonly Color Grass = new("#2b5a29");
    private static readonly Color RunoffGrass = new("#244a25");
    private static readonly Color PaintWhite = new("#eceee6");

    public static Vector3 Point(double x, double lateral = 0, double height = 0) =>
        Point(new System.Numerics.Vector3((float)x, (float)lateral, (float)height));

    public static Vector3 Point(System.Numerics.Vector3 point)
    {
        var mapped = FieldCoordinates.ToGodot(point);
        return new Vector3(mapped.X, mapped.Y, mapped.Z);
    }

    public static Node3D Create(FieldDimensions field, double runoffMeters, bool practicePresentation = false,
        Color? homeEndZoneColor = null, Color? awayEndZoneColor = null, RulesetDefinition? ruleset = null,
        FieldBranding? branding = null)
    {
        var root = new Node3D { Name = "Field" };
        FieldLayout layout = ruleset is { FieldFormat: not ScrimmageFieldFormat.Professional }
            ? FieldLayout.ForScrimmage(ruleset.FieldFormat)
            : new FieldLayout(field);
        double goal = field.GoalLineXMeters;
        double end = field.EndLineXMeters;
        double side = field.SidelineYMeters;
        double width = field.WidthMeters;
        double depth = field.EndZoneDepthMeters;
        const double yard = FootballUnits.MetersPerYard;
        const double stripe = FieldLayout.YardLineWidthMeters;
        const double hashLength = FieldLayout.HashMarkLengthMeters;

        if (runoffMeters > 0)
        {
            var bounds = layout.PracticeHalfExtents(runoffMeters);
            AddPlane(root, "Runoff", Point(0, height: -0.025), bounds.X * 2, bounds.Y * 2,
                StadiumPresentation.TurfMaterial(RunoffGrass, lean: 1f, wear: 0f));
        }
        if (practicePresentation)
        {
            const int bandCount = 20;
            double bandWidth = goal * 2 / bandCount;
            var darkBands = new List<Vector3>(bandCount / 2);
            var lightBands = new List<Vector3>(bandCount / 2);
            for (int i = 0; i < bandCount; i++)
            {
                (i % 2 == 0 ? darkBands : lightBands).Add(Point(-goal + (i + 0.5) * bandWidth));
            }

            // Alternate mowing passes: the same grass leaning opposite ways, so the bands swap with the view.
            AddMarks(root, "TurfDark", darkBands, bandWidth, width, StadiumPresentation.TurfMaterial(Grass, lean: -1f));
            AddMarks(root, "TurfLight", lightBands, bandWidth, width, StadiumPresentation.TurfMaterial(Grass, lean: 1f));
            var midfield = new Color("#9bcdcc");
            AddPlane(root, "PracticeLine", Point(0, height: 0.019), 0.11, width, midfield);
        }
        else
        {
            AddPlane(root, "Turf", Point(0), goal * 2, width,
                StadiumPresentation.TurfMaterial(Grass, stripeMeters: (float)(5 * yard)));
        }
        AddPlane(root, "HomeEndZone", Point(-goal - depth / 2), depth, width,
            StadiumPresentation.TurfMaterial(homeEndZoneColor ?? new Color("#244f69"), lean: 1f, wear: 0f));
        AddPlane(root, "AwayEndZone", Point(goal + depth / 2), depth, width,
            StadiumPresentation.TurfMaterial(awayEndZoneColor ?? new Color("#724936"), lean: -1f, wear: 0f));

        var paint = StadiumPresentation.PaintMaterial(PaintWhite);
        foreach (int sign in new[] { -1, 1 })
        {
            string suffix = sign < 0 ? "Negative" : "Positive";
            AddPlane(root, "GoalLine" + suffix, Point(sign * goal, height: 0.015), stripe * 2, width, paint);
            AddPlane(root, "EndLine" + suffix, Point(sign * end, height: 0.015), stripe * 2, width, paint);
            AddPlane(root, "Sideline" + suffix, Point(0, sign * side, 0.017), end * 2, stripe * 2, paint);
        }

        var yards = new List<Vector3>();
        var hashes = new List<Vector3>();
        for (int i = 1; i * yard < field.GoalLineDistanceMeters - 0.0001; i++)
        {
            double x = layout.YardLineXMeters(i, 1);
            if (i % 5 == 0)
            {
                yards.Add(Point(x, height: 0.015));
            }
            else if (layout.HashMarkCenterYMeters is { } hashCenter)
            {
                hashes.Add(Point(x, hashCenter, 0.015));
                hashes.Add(Point(x, -hashCenter, 0.015));
            }
        }

        AddMarks(root, "YardLines", yards, stripe, width, paint);
        AddMarks(root, "HashMarks", hashes, stripe, hashLength, paint);
        if (field == FieldDimensions.Reference)
        {
            AddYardNumbers(root, layout, side);
            AddBoundaryDetails(root, goal, end, side);
            if (branding is { } brand)
            {
                AddBranding(root, brand, goal, depth, layout.YardLineXMeters(50, 1));
            }

            AddGoalposts(root, end, ruleset ?? new RulesetDefinition());
        }

        return root;
    }

    private static void AddGoalposts(Node3D root, double endLineX, RulesetDefinition ruleset)
    {
        const float postRadius = 0.055f;
        const float gooseneckRadius = 0.075f;
        const float stanchionOffsetMeters = 1.80f;
        const float uprightHeightMeters = 35f * (float)FootballUnits.MetersPerFoot;
        float halfClearWidth = ruleset.WidthMeters * 0.5f;
        float postLateral = halfClearWidth + postRadius;
        float crossbarTop = ruleset.CrossbarHeightMeters;
        float crossbarCenterY = crossbarTop - postRadius;

        var yellowMat = new StandardMaterial3D
        {
            AlbedoColor = new Color("#f7cc1c"),
            Metallic = 0.25f,
            Roughness = 0.35f
        };
        var padMat = new StandardMaterial3D
        {
            AlbedoColor = new Color("#142230"),
            Roughness = 0.85f
        };
        var ribbonMat = new StandardMaterial3D
        {
            AlbedoColor = new Color("#e63946"),
            Roughness = 0.7f
        };

        foreach (int sign in new[] { -1, 1 })
        {
            string suffix = sign < 0 ? "Negative" : "Positive";
            var postRoot = new Node3D
            {
                Name = "Goalpost" + suffix,
                Position = Point(sign * endLineX, 0, 0)
            };

            // Horizontal crossbar along lateral (Godot Z) axis at endline plane.
            postRoot.AddChild(new MeshInstance3D
            {
                Name = "Crossbar",
                Position = new Vector3(0, crossbarCenterY, 0),
                RotationDegrees = new Vector3(90f, 0, 0),
                Mesh = new CylinderMesh
                {
                    TopRadius = postRadius,
                    BottomRadius = postRadius,
                    Height = postLateral * 2f + postRadius * 2f,
                    RadialSegments = 16,
                    Material = yellowMat
                }
            });

            // Left and right uprights rising 35 ft above the crossbar.
            foreach (int lateralSign in new[] { -1, 1 })
            {
                string sideName = lateralSign < 0 ? "Right" : "Left";
                postRoot.AddChild(new MeshInstance3D
                {
                    Name = "Upright" + sideName,
                    Position = new Vector3(0, crossbarCenterY + uprightHeightMeters * 0.5f, lateralSign * postLateral),
                    Mesh = new CylinderMesh
                    {
                        TopRadius = postRadius,
                        BottomRadius = postRadius,
                        Height = uprightHeightMeters,
                        RadialSegments = 16,
                        Material = yellowMat
                    }
                });

                // Top wind ribbon for visual depth cues.
                postRoot.AddChild(new MeshInstance3D
                {
                    Name = "Ribbon" + sideName,
                    Position = new Vector3(sign * 0.22f, crossbarCenterY + uprightHeightMeters - 0.12f,
                        lateralSign * postLateral),
                    Mesh = new BoxMesh
                    {
                        Size = new Vector3(0.45f, 0.08f, 0.03f),
                        Material = ribbonMat
                    }
                });
            }

            // Gooseneck stanchion grounded behind the end line so the crossbar overhangs cleanly.
            float baseX = sign * stanchionOffsetMeters;
            postRoot.AddChild(new MeshInstance3D
            {
                Name = "GooseneckBase",
                Position = new Vector3(baseX, crossbarCenterY * 0.5f, 0),
                Mesh = new CylinderMesh
                {
                    TopRadius = gooseneckRadius,
                    BottomRadius = gooseneckRadius * 1.15f,
                    Height = crossbarCenterY,
                    RadialSegments = 16,
                    Material = yellowMat
                }
            });

            // Safety pad sleeve around lower stanchion.
            postRoot.AddChild(new MeshInstance3D
            {
                Name = "GooseneckPad",
                Position = new Vector3(baseX, 0.95f, 0),
                Mesh = new CylinderMesh
                {
                    TopRadius = gooseneckRadius * 2.1f,
                    BottomRadius = gooseneckRadius * 2.1f,
                    Height = 1.90f,
                    RadialSegments = 16,
                    Material = padMat
                }
            });

            // Horizontal gooseneck arm connecting base behind endline forward to crossbar center.
            postRoot.AddChild(new MeshInstance3D
            {
                Name = "GooseneckArm",
                Position = new Vector3(baseX * 0.5f, crossbarCenterY, 0),
                RotationDegrees = new Vector3(0, 0, 90f),
                Mesh = new CylinderMesh
                {
                    TopRadius = gooseneckRadius,
                    BottomRadius = gooseneckRadius,
                    Height = stanchionOffsetMeters + postRadius,
                    RadialSegments = 16,
                    Material = yellowMat
                }
            });

            root.AddChild(postRoot);
        }
    }

    private static void AddYardNumbers(Node3D root, FieldLayout layout, double sideline)
    {
        var arrows = new List<Transform3D>();
        // The number baselines face the nearest sideline with their feet 12 yards inbounds.
        double lateral = sideline - 12 * FootballUnits.MetersPerYard - FootballUnits.MetersPerYard;
        for (int yards = 10; yards < 100; yards += 10)
        {
            foreach (int sign in new[] { -1, 1 })
            {
                root.AddChild(new Label3D
                {
                    Text = Math.Min(yards, 100 - yards).ToString(CultureInfo.InvariantCulture),
                    Position = Point(layout.YardLineXMeters(yards, 1), sign * lateral, 0.017),
                    RotationDegrees = new Vector3(-90, sign > 0 ? 180 : 0, 0),
                    PixelSize = 0.023f,
                    FontSize = 96,
                    OutlineSize = 0,
                    Font = YardNumberFont,
                    Modulate = new Color("#e6e9e1"),
                    Shaded = true,
                    AlphaCut = Label3D.AlphaCutMode.OpaquePrepass,
                    TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
                    DoubleSided = false
                });
                if (yards != 50)
                {
                    // Direction arrows on the goal side of each number, near its top (toward the field center).
                    float x = (float)layout.YardLineXMeters(yards, 1);
                    float toward = MathF.Sign(x);
                    Vector3 number = Point(x, sign * lateral, 0.018);
                    var at = new Vector3(x + toward * 1.95f, number.Y, number.Z + sign * 0.62f);
                    arrows.Add(new Transform3D(toward > 0 ? Basis.Identity : new Basis(Vector3.Up, Mathf.Pi), at));
                }
            }
        }

        var mesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = ArrowMesh(StadiumPresentation.PaintMaterial(PaintWhite)),
            InstanceCount = arrows.Count
        };
        for (int i = 0; i < arrows.Count; i++)
        {
            mesh.SetInstanceTransform(i, arrows[i]);
        }

        root.AddChild(new MultiMeshInstance3D { Name = "YardArrows", Multimesh = mesh });
    }

    /// <summary>Painted end-zone wordmarks and a midfield disc, from the teams' own names and colors.</summary>
    internal readonly record struct FieldBranding(string HomeWordmark, string AwayWordmark, Color HomeTrim,
        Color AwayTrim, string MidfieldMark, Color MidfieldColor, Texture2D? MidfieldLogo = null);

    private static void AddBranding(Node3D root, FieldBranding brand, double goal, double depth, double midfieldX)
    {
        foreach (int sign in new[] { -1, 1 })
        {
            string wordmark = sign < 0 ? brand.HomeWordmark : brand.AwayWordmark;
            if (string.IsNullOrWhiteSpace(wordmark))
            {
                continue;
            }

            // Letters run across the end zone, reading upright from the field of play.
            root.AddChild(new Label3D
            {
                Name = sign < 0 ? "HomeEndZoneWordmark" : "AwayEndZoneWordmark",
                Text = wordmark.ToUpperInvariant(),
                Position = Point(sign * (goal + depth / 2), height: 0.016),
                RotationDegrees = new Vector3(-90, sign < 0 ? 90 : -90, 0),
                Font = YardNumberFont,
                FontSize = 192,
                PixelSize = 0.027f,
                OutlineSize = 22,
                OutlineModulate = sign < 0 ? brand.HomeTrim : brand.AwayTrim,
                Modulate = new Color("#f1f2ec"),
                Shaded = true,
                AlphaCut = Label3D.AlphaCutMode.OpaquePrepass,
                TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
                DoubleSided = false
            });
        }

        Vector3 center = Point(midfieldX, height: 0.012);
        if (brand.MidfieldLogo is { } logo)
        {
            // The home emblem painted at midfield, reading upright from the main (+Z) sideline.
            root.AddChild(new MeshInstance3D
            {
                Name = "MidfieldLogo",
                Position = center,
                Mesh = new PlaneMesh { Size = new Vector2(9.4f, 9.4f), Material = StadiumPresentation.PaintedLogo(logo) }
            });
            return;
        }

        root.AddChild(new MeshInstance3D
        {
            Name = "MidfieldRing",
            Position = center,
            Mesh = new CylinderMesh
            {
                TopRadius = 4.4f,
                BottomRadius = 4.4f,
                Height = 0.002f,
                RadialSegments = 96,
                Rings = 1,
                Material = StadiumPresentation.PaintMaterial(new Color("#eceee6"))
            }
        });
        root.AddChild(new MeshInstance3D
        {
            Name = "MidfieldDisc",
            Position = center + Vector3.Up * 0.002f,
            Mesh = new CylinderMesh
            {
                TopRadius = 4.05f,
                BottomRadius = 4.05f,
                Height = 0.002f,
                RadialSegments = 96,
                Rings = 1,
                Material = StadiumPresentation.PaintMaterial(brand.MidfieldColor)
            }
        });
        root.AddChild(new Label3D
        {
            Name = "MidfieldMark",
            Text = brand.MidfieldMark.ToUpperInvariant(),
            Position = center + Vector3.Up * 0.006f,
            RotationDegrees = new Vector3(-90, 0, 0),
            Font = YardNumberFont,
            FontSize = 160,
            PixelSize = 0.024f,
            OutlineSize = 0,
            Modulate = new Color("#f1f2ec"),
            Shaded = true,
            AlphaCut = Label3D.AlphaCutMode.OpaquePrepass,
            TextureFilter = BaseMaterial3D.TextureFilterEnum.LinearWithMipmapsAnisotropic,
            DoubleSided = false
        });
    }

    /// <summary>
    /// Regulation trim outside the field of play: the six-foot white border along the sidelines and end lines,
    /// the yellow coaching-box line between the 32-yard lines, and orange pylons at the end-zone corners.
    /// </summary>
    private static void AddBoundaryDetails(Node3D root, double goal, double end, double side)
    {
        const double border = 6 * FootballUnits.MetersPerFoot;
        var paint = StadiumPresentation.PaintMaterial(PaintWhite);
        double outerLength = (end + border) * 2;
        foreach (int sign in new[] { -1, 1 })
        {
            string suffix = sign < 0 ? "Negative" : "Positive";
            AddPlane(root, "SidelineBorder" + suffix, Point(0, sign * (side + border / 2), 0.016), outerLength, border,
                paint);
            AddPlane(root, "EndLineBorder" + suffix, Point(sign * (end + border / 2), height: 0.016), border, side * 2,
                paint);
            double coachingLine = side + border * 2;
            double coachingHalf = (50 - 32) * FootballUnits.MetersPerYard;
            AddPlane(root, "CoachingBoxLine" + suffix, Point(0, sign * coachingLine, 0.016), coachingHalf * 2, 0.1,
                StadiumPresentation.PaintMaterial(new Color("#f2c418")));
        }

        var pylon = new StandardMaterial3D { AlbedoColor = new Color("#ff5f12"), Roughness = 0.62f };
        var pylons = new List<Vector3>();
        foreach (int x in new[] { -1, 1 })
        {
            foreach (int y in new[] { -1, 1 })
            {
                pylons.Add(Point(x * goal, y * (side + 0.05), 0.23));
                pylons.Add(Point(x * end, y * (side + 0.05), 0.23));
            }
        }

        var mesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new BoxMesh { Size = new Vector3(0.1f, 0.46f, 0.1f), Material = pylon },
            InstanceCount = pylons.Count
        };
        for (int i = 0; i < pylons.Count; i++)
        {
            mesh.SetInstanceTransform(i, new Transform3D(Basis.Identity, pylons[i]));
        }

        root.AddChild(new MultiMeshInstance3D { Name = "Pylons", Multimesh = mesh });
    }

    /// <summary>Flat painted triangle pointing along +X, about 0.9 m long.</summary>
    private static ArrayMesh ArrowMesh(Material paint)
    {
        var tool = new SurfaceTool();
        tool.Begin(Mesh.PrimitiveType.Triangles);
        tool.SetNormal(Vector3.Up);
        tool.AddVertex(new Vector3(0.45f, 0, 0));
        tool.AddVertex(new Vector3(-0.45f, 0, 0.3f));
        tool.AddVertex(new Vector3(-0.45f, 0, -0.3f));
        tool.SetMaterial(paint);
        return tool.Commit();
    }

    private static FontVariation? _yardNumberFont;

    // Tall, heavy painted numerals.
    private static FontVariation YardNumberFont => _yardNumberFont ??= new FontVariation
    {
        BaseFont = ThemeDB.FallbackFont,
        VariationEmbolden = 0.9f,
        VariationTransform = new Transform2D(new Vector2(0.92f, 0), new Vector2(0, 1.12f), Vector2.Zero)
    };

    internal static StandardMaterial3D Material(Color color) => new()
    {
        AlbedoColor = color,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
    };

    private static void AddPlane(Node3D root, string name, Vector3 position, double length, double width, Color color) =>
        AddPlane(root, name, position, length, width, Material(color));

    private static void AddPlane(Node3D root, string name, Vector3 position, double length, double width,
        Material material)
    {
        root.AddChild(new MeshInstance3D
        {
            Name = name,
            Position = position,
            Mesh = new PlaneMesh { Size = new Vector2((float)length, (float)width), Material = material }
        });
    }

    private static void AddMarks(Node3D root, string name, List<Vector3> positions, double length, double width,
        Material paint)
    {
        var mesh = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new PlaneMesh { Size = new Vector2((float)length, (float)width), Material = paint },
            InstanceCount = positions.Count
        };
        for (int i = 0; i < positions.Count; i++)
        {
            mesh.SetInstanceTransform(i, new Transform3D(Basis.Identity, positions[i]));
        }

        root.AddChild(new MultiMeshInstance3D { Name = name, Multimesh = mesh });
    }
}

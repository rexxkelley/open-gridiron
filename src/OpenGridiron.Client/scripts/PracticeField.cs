// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

internal static class PracticeField
{
    internal static readonly Color HomeColor = new("#4ebaff");
    internal static readonly Color AwayColor = new("#ff9059");

    public static Vector3 Point(double x, double lateral = 0, double height = 0) =>
        Point(new System.Numerics.Vector3((float)x, (float)lateral, (float)height));

    public static Vector3 Point(System.Numerics.Vector3 point)
    {
        var mapped = FieldCoordinates.ToGodot(point);
        return new Vector3(mapped.X, mapped.Y, mapped.Z);
    }

    public static Node3D Create(FieldDimensions field, double runoffMeters, bool practicePresentation = false)
    {
        var root = new Node3D { Name = "Field" };
        var layout = new FieldLayout(field);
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
            AddPlane(root, "Runoff", Point(0, height: -0.025), bounds.X * 2, bounds.Y * 2, new Color("#2b4840"));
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

            AddMarks(root, "TurfDark", darkBands, bandWidth, width, TurfMaterial(new Color("#2f6842")));
            AddMarks(root, "TurfLight", lightBands, bandWidth, width, TurfMaterial(new Color("#376f49")));
            var midfield = new Color("#9bcdcc");
            AddPlane(root, "PracticeLine", Point(0, height: 0.019), 0.11, width, midfield);
        }
        else
        {
            AddPlane(root, "Turf", Point(0), goal * 2, width, new Color("#24634b"));
        }
        AddPlane(root, "HomeEndZone", Point(-goal - depth / 2), depth, width, new Color("#244f69"));
        AddPlane(root, "AwayEndZone", Point(goal + depth / 2), depth, width, new Color("#724936"));

        var paint = Material(new Color("#e1ebe3"));
        foreach (int sign in new[] { -1, 1 })
        {
            string suffix = sign < 0 ? "Negative" : "Positive";
            AddPlane(root, "GoalLine" + suffix, Point(sign * goal, height: 0.015), stripe * 2, width, paint.AlbedoColor);
            AddPlane(root, "EndLine" + suffix, Point(sign * end, height: 0.015), stripe * 2, width, paint.AlbedoColor);
            AddPlane(root, "Sideline" + suffix, Point(0, sign * side, 0.017), end * 2, stripe * 2, paint.AlbedoColor);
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
        }

        return root;
    }

    private static void AddYardNumbers(Node3D root, FieldLayout layout, double sideline)
    {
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
                    Modulate = new Color("#c9dacd"),
                    DoubleSided = false
                });
            }
        }
    }

    internal static StandardMaterial3D Material(Color color) => new()
    {
        AlbedoColor = color,
        ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
    };

    private static StandardMaterial3D TurfMaterial(Color color) => new()
    {
        AlbedoColor = color,
        Roughness = 1,
        MetallicSpecular = 0
    };

    private static void AddPlane(Node3D root, string name, Vector3 position, double length, double width, Color color)
    {
        root.AddChild(new MeshInstance3D
        {
            Name = name,
            Position = position,
            Mesh = new PlaneMesh { Size = new Vector2((float)length, (float)width), Material = Material(color) }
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

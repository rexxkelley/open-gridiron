// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>Authoritative ball pose with a canonical GLB or an original procedural fallback.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the ball nodes through the scene tree and reference-counts mesh resources.")]
internal sealed class PassingBallVisual
{
    private readonly Node3D _root;
    private readonly Node3D _correction;
    private bool _snap = true;

    public PassingBallVisual(Node3D scene)
    {
        _root = new Node3D { Name = "Football" };
        scene.AddChild(_root);
        _correction = new Node3D { Name = "LongAxisCorrection", Quaternion = PassingVisualMath.BallCorrection };
        _root.AddChild(_correction);
        HasAsset = TryAttachAsset();
        if (!HasAsset)
        {
            AttachFallback();
        }

        _root.Visible = false;
    }

    public Node3D Root => _root;
    public bool HasAsset { get; }
    public string Source => HasAsset ? "football.glb" : "procedural";
    public bool Visible => _root.Visible;

    public void Reset()
    {
        _root.Visible = false;
        _snap = true;
    }

    public void SetSnap() => _snap = true;

    public void Update(BallSnapshot? previous, BallSnapshot? current, float alpha)
    {
        if (current is not { } ball || !PassingVisualMath.IsFinite(ball.PositionMeters) ||
            !PassingVisualMath.IsFinite(ball.Orientation))
        {
            _root.Visible = false;
            return;
        }

        Vector3 position = PracticeField.Point(ball.PositionMeters);
        Vector3 from = previous is { } prior && PassingVisualMath.IsFinite(prior.PositionMeters)
            ? PracticeField.Point(prior.PositionMeters)
            : position;
        bool teleport = _snap || previous is null || from.DistanceSquaredTo(position) > 9;
        _root.Position = teleport ? position : PassingVisualMath.InterpolatePosition(from, position, alpha);
        _root.Quaternion = teleport
            ? PassingVisualMath.ToGodot(ball.Orientation)
            : PassingVisualMath.InterpolateOrientation(PassingVisualMath.ToGodot(previous!.Value.Orientation),
                PassingVisualMath.ToGodot(ball.Orientation), alpha);
        _root.Visible = true;
        _snap = false;
    }

    private bool TryAttachAsset()
    {
        const string path = "res://assets/m2/football.glb";
        if (!ResourceLoader.Exists(path) || GD.Load<PackedScene>(path) is not { } scene)
        {
            return false;
        }

        Node model = scene.Instantiate();
        if (model is not Node3D ball)
        {
            model.Free();
            return false;
        }

        _correction.AddChild(ball);
        return true;
    }

    private void AttachFallback()
    {
        var material = new StandardMaterial3D
        {
            AlbedoColor = new Color("#6b3f24"),
            Roughness = 0.62f,
            Metallic = 0.02f
        };
        _correction.AddChild(new MeshInstance3D
        {
            Name = "ProceduralFootball",
            Mesh = new SphereMesh
            {
                Radius = 0.5f,
                Height = 1,
                RadialSegments = 20,
                Rings = 10,
                Material = material
            },
            Scale = new Vector3(0.172f, 0.172f, 0.28f)
        });
        _correction.AddChild(new MeshInstance3D
        {
            Name = "Laces",
            Position = new Vector3(0, 0.086f, 0),
            Mesh = new BoxMesh
            {
                Size = new Vector3(0.018f, 0.008f, 0.095f),
                Material = new StandardMaterial3D
                {
                    AlbedoColor = new Color("#eee7d5"),
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded
                }
            }
        });
    }
}

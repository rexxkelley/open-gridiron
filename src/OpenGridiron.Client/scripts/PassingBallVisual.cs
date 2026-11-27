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
    private readonly MeshInstance3D _groundShadow;
    private readonly StandardMaterial3D _shadowMaterial;
    private readonly MeshInstance3D _landingReticle;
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

        _shadowMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            DepthDrawMode = BaseMaterial3D.DepthDrawModeEnum.Disabled,
            AlbedoColor = new Color(0.03f, 0.05f, 0.04f, 0.36f)
        };
        _groundShadow = new MeshInstance3D
        {
            Name = "BallGroundShadow",
            Mesh = new CylinderMesh
            {
                TopRadius = 0.22f,
                BottomRadius = 0.22f,
                Height = 0.004f,
                RadialSegments = 20,
                Rings = 1,
                Material = _shadowMaterial
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        scene.AddChild(_groundShadow);

        _landingReticle = new MeshInstance3D
        {
            Name = "BallLandingReticle",
            Mesh = new TorusMesh
            {
                InnerRadius = 0.50f,
                OuterRadius = 0.64f,
                Rings = 28,
                RingSegments = 8
            },
            Scale = new Vector3(1.0f, 0.2f, 1.0f),
            MaterialOverride = new StandardMaterial3D
            {
                ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
                AlbedoColor = new Color(1.0f, 0.84f, 0.28f, 0.88f)
            },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off,
            Visible = false
        };
        scene.AddChild(_landingReticle);

        _root.Visible = false;
    }

    public Node3D Root => _root;
    public bool HasAsset { get; }
    public string Source => HasAsset ? "football.glb" : "procedural";
    public bool Visible => _root.Visible;

    public void Reset()
    {
        _root.Visible = false;
        _groundShadow.Visible = false;
        _landingReticle.Visible = false;
        _snap = true;
    }

    public void SetSnap() => _snap = true;

    public void Update(BallSnapshot? previous, BallSnapshot? current, float alpha,
        System.Numerics.Vector3? predictedLandingMeters = null, bool showLandingReticle = true)
    {
        if (current is not { } ball || !PassingVisualMath.IsFinite(ball.PositionMeters) ||
            !PassingVisualMath.IsFinite(ball.Orientation))
        {
            _root.Visible = false;
            _groundShadow.Visible = false;
            _landingReticle.Visible = false;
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

        float height = _root.Position.Y;
        if (height > 0.08f)
        {
            float t = Mathf.Clamp((height - 0.08f) / 14.0f, 0f, 1f);
            float scale = Mathf.Lerp(1.0f, 2.2f, t);
            _groundShadow.Position = new Vector3(_root.Position.X, 0.024f, _root.Position.Z);
            _groundShadow.Scale = new Vector3(scale, 1.0f, scale);
            _shadowMaterial.AlbedoColor = new Color(0.03f, 0.05f, 0.04f, Mathf.Lerp(0.36f, 0.10f, t));
            _groundShadow.Visible = true;
        }
        else
        {
            _groundShadow.Visible = false;
        }

        if (showLandingReticle && ball.Phase == BallPhase.InFlight &&
            predictedLandingMeters is { } landing && PassingVisualMath.IsFinite(landing))
        {
            Vector3 landingPoint = PracticeField.Point(landing);
            _landingReticle.Position = new Vector3(landingPoint.X, 0.038f, landingPoint.Z);
            _landingReticle.Visible = true;
        }
        else
        {
            _landingReticle.Visible = false;
        }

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

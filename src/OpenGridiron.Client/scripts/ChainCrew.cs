// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// GF-12: the sideline chain crew. A box holder stands at the line of scrimmage and a pole holder at each
/// line-to-gain pylon; between plays they walk to the new targets. Purely visual and advisory: targets come
/// from <see cref="FieldScrimmageMarkers"/> (committed snapshots) and nothing here touches the simulation.
/// The figures are original capsule stand-ins (hi-vis vest, neutral head) so no imported rig is needed.
/// </summary>
internal sealed partial class ChainCrew : Node3D
{
    /// <summary>Walking speed between plays, metres per second (brisk, so a 10-yard shift settles in about a second).</summary>
    public const float WalkSpeed = 8f;

    private const float BoxHolderOffset = 0.85f;
    private const float PoleHolderOffset = 0.80f;
    private static readonly Color VestColor = new("#ff9e1f");
    private static readonly Color TrouserColor = new("#27323f");
    private static readonly Color SkinColor = new("#d4a47c");

    private readonly Figure _boxHolder;
    private readonly Figure _poleNear;
    private readonly Figure _poleFar;
    private readonly MeshInstance3D _chain;
    private readonly float _sidelineMeters;

    public ChainCrew(float sidelineMeters)
    {
        Name = "ChainCrew";
        _sidelineMeters = sidelineMeters;
        // Holders stand just outside the down box and pylon poles, facing the field.
        _boxHolder = AddFigure("BoxHolder", sideSign: 1f);
        _poleNear = AddFigure("PoleHolderNear", sideSign: 1f);
        _poleFar = AddFigure("PoleHolderFar", sideSign: -1f);
        _chain = new MeshInstance3D
        {
            Name = "Chain",
            Visible = false,
            Mesh = new BoxMesh { Size = Vector3.One, Material = PracticeField.Material(new Color("#cfd6dc")) },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        AddChild(_chain);
    }

    public bool BoxHolderVisible => _boxHolder.Root.Visible;
    public bool PoleHoldersVisible => _poleNear.Root.Visible && _poleFar.Root.Visible;
    public bool ChainVisible => _chain.Visible;
    public Vector3 BoxHolderPosition => _boxHolder.Root.Position;
    public Vector3 PoleNearPosition => _poleNear.Root.Position;
    public Vector3 PoleFarPosition => _poleFar.Root.Position;
    public float BoxTargetX => _boxHolder.TargetX;
    public float PoleTargetX => _poleNear.TargetX;
    public bool Settled => _boxHolder.Settled && _poleNear.Settled && _poleFar.Settled;

    /// <summary>
    /// Re-targets the crew. A figure that was hidden snaps to its target when it appears so nobody walks in from a
    /// stale spot. <paramref name="losX"/> and <paramref name="ltgX"/> are world X of the line of scrimmage and
    /// line to gain; <paramref name="attackSign"/> places the holders just behind each line.
    /// </summary>
    public void SetTargets(bool showBox, float losX, bool showPoles, float ltgX, int attackSign)
    {
        float behind = attackSign < 0 ? 0.55f : -0.55f;
        _boxHolder.Retarget(showBox, losX + behind);
        _poleNear.Retarget(showPoles, ltgX + behind);
        _poleFar.Retarget(showPoles, ltgX + behind);

        // The chain runs between the box and the near pylon, at hand height, only while both are on the field.
        bool chain = showBox && showPoles;
        _chain.Visible = chain;
        if (chain)
        {
            float length = MathF.Max(0.1f, MathF.Abs(ltgX - losX));
            _chain.Scale = new Vector3(length, 0.025f, 0.025f);
            _chain.Position = new Vector3((ltgX + losX) * 0.5f, 1.0f, _sidelineMeters + 1.25f);
        }
    }

    public override void _Process(double delta) => Step(delta);

    /// <summary>Advances the walk. Exposed so deterministic checks can settle the crew without a frame loop.</summary>
    public void Step(double deltaSeconds)
    {
        float step = WalkSpeed * (float)Math.Max(0.0, deltaSeconds);
        _boxHolder.Walk(step);
        _poleNear.Walk(step);
        _poleFar.Walk(step);
    }

    /// <summary>Jumps every visible figure to its target (checks and scene resets).</summary>
    public void SnapToTargets()
    {
        _boxHolder.Walk(float.MaxValue);
        _poleNear.Walk(float.MaxValue);
        _poleFar.Walk(float.MaxValue);
    }

    private Figure AddFigure(string name, float sideSign)
    {
        float zFromSideline = name == "BoxHolder" ? 1.55f + BoxHolderOffset : 0.98f + PoleHolderOffset;
        var root = new Node3D
        {
            Name = name,
            Visible = false,
            Position = new Vector3(0f, 0f, sideSign * (_sidelineMeters + zFromSideline)),
            // Local +Z faces the field: yaw 0 looks toward +Z, so the +Z sideline side turns around.
            Rotation = new Vector3(0f, sideSign > 0 ? Mathf.Pi : 0f, 0f)
        };
        root.AddChild(Part(new CapsuleMesh { Radius = 0.21f, Height = 1.64f }, TrouserColor, 0.82f));
        root.AddChild(Part(new CylinderMesh { TopRadius = 0.235f, BottomRadius = 0.255f, Height = 0.56f, RadialSegments = 14 },
            VestColor, 1.20f));
        root.AddChild(Part(new SphereMesh { Radius = 0.12f, Height = 0.24f }, SkinColor, 1.74f));
        AddChild(root);
        return new Figure(root);
    }

    private static MeshInstance3D Part(Mesh mesh, Color color, float y)
    {
        mesh.SurfaceSetMaterial(0, PracticeField.Material(color));
        return new MeshInstance3D
        {
            Mesh = mesh,
            Position = new Vector3(0f, y, 0f),
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
    }

    private sealed class Figure(Node3D root)
    {
        public Node3D Root { get; } = root;
        public float TargetX { get; private set; }
        public bool Settled => !Root.Visible || MathF.Abs(Root.Position.X - TargetX) < 0.001f;

        public void Retarget(bool show, float targetX)
        {
            TargetX = targetX;
            if (show && !Root.Visible)
            {
                Root.Position = new Vector3(targetX, Root.Position.Y, Root.Position.Z);
            }

            Root.Visible = show;
        }

        public void Walk(float maxStep)
        {
            if (!Root.Visible)
            {
                return;
            }

            Vector3 p = Root.Position;
            float dx = TargetX - p.X;
            float move = MathF.Abs(dx) <= maxStep ? dx : MathF.Sign(dx) * maxStep;
            Root.Position = new Vector3(p.X + move, p.Y, p.Z);
        }
    }
}

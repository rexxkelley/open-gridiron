// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>How a position carries himself on the move. Lengths are metres on the reference rig, angles radians.</summary>
/// <param name="Crouch">How much lower than the common gait his hips ride.</param>
/// <param name="Pitch">Extra forward carriage of the shoulders.</param>
/// <param name="Width">Extra distance of each foot from the middle.</param>
/// <param name="Stride">Length of his stride for the speed; the cadence makes up the difference.</param>
/// <param name="Lean">How readily he leans on his edges.</param>
internal readonly record struct StrideStyle(float Crouch, float Pitch, float Width, float Stride, float Lean)
{
    public static readonly StrideStyle Neutral = new(0f, 0f, 0f, 1f, 1f);

    public static StrideStyle For(string? role) => role switch
    {
        "C" or "G" or "T" or "OL" => new(0.030f, 0.05f, 0.050f, 0.88f, 0.75f),
        "DE" or "DT" or "DL" => new(0.040f, 0.10f, 0.040f, 0.92f, 0.85f),
        "LB" => new(0.040f, 0.07f, 0.025f, 0.96f, 1f),
        "CB" or "S" => new(0.025f, 0.03f, 0.010f, 1.02f, 1.1f),
        "WR" => new(0.005f, 0.01f, 0f, 1.06f, 1.1f),
        "TE" or "FB" => new(0.020f, 0.04f, 0.015f, 0.98f, 0.95f),
        "RB" or "KR" or "PR" => new(0.035f, 0.08f, 0.015f, 0.95f, 1.1f),
        "QB" => new(-0.010f, -0.02f, 0f, 1f, 0.9f),
        _ => Neutral
    };
}

/// <summary>
/// Puts the runner's weight into his stride. The faster the committed velocity is changing, the further his feet have to
/// be from under him: behind him as he drives off, ahead of him as he brakes, outside him as he turns. His hips drop to
/// reach them and his trunk leans the way he is being pushed. It also fits the length of the stride to the ground that is
/// really covered. It draws only; the root, the speed and the heading are the simulation's.
/// </summary>
internal sealed partial class StrideModifier : SkeletonModifier3D
{
    private static readonly string[] Needed = ["Pelvis", "Chest", "Thigh.L", "Shin.L", "Foot.L", "Thigh.R", "Shin.R", "Foot.R"];
    private const float Gravity = 9.81f;
    private const float HipHeight = 0.95f;
    private const float AttackPerSecond = 17f;
    private const float ReleasePerSecond = 8f;
    private const float DriveLean = 0.44f;
    private const float BrakeLean = 0.30f;
    private const float EdgeLean = 0.47f;
    private const float MaximumDrop = 0.22f;

    private Skeleton3D _skeleton = null!;
    private AnimationPlayer _player = null!;
    private TwoBonePose _left;
    private TwoBonePose _right;
    private int _pelvis;
    private int _pelvisParent;
    private int _chest;
    private int _chestParent;
    private int _hipL;
    private int _hipR;
    private Basis _restL;
    private Basis _restR;
    private float _legLength;
    private StrideStyle _style = StrideStyle.Neutral;
    private Vector2 _target;
    private Vector2 _drive;
    private float _strideTarget = 1f;
    private float _stride = 1f;
    private float _yawTarget;
    private float _yaw;
    private float _axis;
    private bool _wanted;
    private float _weight;
    private float _drop;
    // Where each foot is set down from where the gait puts it. It is chosen in the air and kept while the foot is down,
    // in world axes, so a body turning over a planted foot does not drag it round.
    private Vector3 _aimL;
    private Vector3 _aimR;

    public static StrideModifier? Attach(Node3D model, AnimationPlayer player)
    {
        if (model.FindChildren("*", "Skeleton3D", owned: false).FirstOrDefault() is not Skeleton3D skeleton ||
            Needed.Any(bone => skeleton.FindBone(bone) < 0))
        {
            return null;
        }

        int pelvis = skeleton.FindBone("Pelvis"), chest = skeleton.FindBone("Chest");
        var stride = new StrideModifier
        {
            Name = "Stride",
            Active = false,
            _skeleton = skeleton,
            _player = player,
            _pelvis = pelvis,
            _pelvisParent = skeleton.GetBoneParent(pelvis),
            _chest = chest,
            _chestParent = skeleton.GetBoneParent(chest),
            _hipL = skeleton.FindBone("Thigh.L"),
            _hipR = skeleton.FindBone("Thigh.R"),
            _left = new TwoBonePose(skeleton, skeleton.FindBone("Thigh.L"), skeleton.FindBone("Shin.L"), skeleton.FindBone("Foot.L")),
            _right = new TwoBonePose(skeleton, skeleton.FindBone("Thigh.R"), skeleton.FindBone("Shin.R"), skeleton.FindBone("Foot.R")),
            _restL = skeleton.GetBoneGlobalRest(skeleton.FindBone("Foot.L")).Basis.Inverse(),
            _restR = skeleton.GetBoneGlobalRest(skeleton.FindBone("Foot.R")).Basis.Inverse(),
            _legLength = skeleton.GetBoneRest(skeleton.FindBone("Shin.L")).Origin.Length() +
                skeleton.GetBoneRest(skeleton.FindBone("Foot.L")).Origin.Length()
        };
        skeleton.AddChild(stride);
        // Over the gait and whatever the arms are doing, under the polish and the planted feet.
        skeleton.MoveChild(stride, skeleton.GetChildren().TakeWhile(static c => c is GaitBlendModifier or ActionLayerModifier).Count());
        return stride;
    }

    public void SetStyle(StrideStyle style) => _style = style;

    /// <summary>The lean as drawn: x to his left, y ahead, in m/s².</summary>
    public Vector2 Drive => _drive;

    /// <param name="drive">Change of velocity in his own frame: x to his left, y ahead, in m/s².</param>
    /// <param name="stride">Length of the drawn stride relative to the one the clips take.</param>
    /// <param name="travel">Direction the legs run in, from his facing.</param>
    /// <param name="slide">He is sliding sideways, so the length of his steps is measured across him.</param>
    public void Set(Vector2 drive, float stride, float travel, bool slide = false)
    {
        _axis = slide ? Mathf.Pi * 0.5f : 0f;
        _wanted = true;
        _target = drive;
        _strideTarget = float.IsFinite(stride) ? Mathf.Clamp(stride, 0.15f, 1.35f) : 1f;
        _yawTarget = travel;
        Active = true;
    }

    /// <summary>Something else has the body.</summary>
    public void Release(bool immediate = false)
    {
        _wanted = false;
        _target = Vector2.Zero;
        if (immediate)
        {
            _weight = _drop = _yaw = 0f;
            _drive = Vector2.Zero;
            _aimL = _aimR = Vector3.Zero;
            _stride = _strideTarget = 1f;
            Active = false;
        }
    }

    public void ContinueFrom(StrideModifier previous)
    {
        (_wanted, _target, _drive, _weight, _drop) = (previous._wanted, previous._target, previous._drive, previous._weight, previous._drop);
        (_stride, _strideTarget, _yaw, _yawTarget, _axis) =
            (previous._stride, previous._strideTarget, previous._yaw, previous._yawTarget, previous._axis);
        (_aimL, _aimR) = (previous._aimL, previous._aimR);
        Active = previous.Active;
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        if (!_player.Active || !IsVisibleInTree())
        {
            return;
        }

        float dt = (float)Math.Clamp(delta, 0.0, 0.05);
        _weight = Mathf.MoveToward(_weight, _wanted ? 1f : 0f, dt * (_wanted ? 9f : 12f));
        if (_weight <= 0f && !_wanted)
        {
            Release(immediate: true);
            return;
        }

        float rate = _target.LengthSquared() > _drive.LengthSquared() ? AttackPerSecond : ReleasePerSecond;
        _drive = _drive.Lerp(_target, 1f - Mathf.Exp(-rate * dt));
        _stride = Mathf.Lerp(_stride, _strideTarget, 1f - Mathf.Exp(-18f * dt));
        _yaw = Mathf.LerpAngle(_yaw, _yawTarget, 1f - Mathf.Exp(-9f * dt));

        // The angle at which a body stays up while it is being accelerated this hard, less what the joints soak up.
        float side = MathF.Sign(_drive.X) * MathF.Min(EdgeLean, MathF.Atan(MathF.Abs(_drive.X) * 0.62f * _style.Lean / Gravity));
        float ahead = _drive.Y >= 0f
            ? MathF.Min(DriveLean, MathF.Atan(_drive.Y * 0.72f / Gravity))
            : -MathF.Min(BrakeLean, MathF.Atan(-_drive.Y * 0.40f / Gravity));
        float load = MathF.Abs(side) / EdgeLean, braking = MathF.Max(0f, -ahead) / BrakeLean, driving = MathF.Max(0f, ahead) / DriveLean;
        (side, ahead) = (side * _weight, ahead * _weight);

        // The whole model leans about its feet, so the skeleton's own axes are not the ground's. Everything below is measured
        // on the turf: x to his left, y up, z the way he faces.
        Basis world = _skeleton.GlobalBasis.Orthonormalized();
        Vector3 facing = (world.Z with { Y = 0f }).Normalized();
        Basis turf = world.Transposed() * new Basis(Vector3.Up.Cross(facing), Vector3.Up, facing);
        Basis onto = turf.Transposed();
        Vector3 hips = onto * _skeleton.GetBoneGlobalPose(_pelvis).Origin;
        var ground = new Transform3D(onto, Vector3.Zero);
        Transform3D footL = ground * _skeleton.GetBoneGlobalPose(_left.End), footR = ground * _skeleton.GetBoneGlobalPose(_right.End);
        Vector3 travel = new(MathF.Sin(_yaw), 0f, MathF.Cos(_yaw));
        Vector3 along = new(MathF.Sin(_yaw + _axis), 0f, MathF.Cos(_yaw + _axis));
        float length = Mathf.Lerp(1f, _stride, _weight);
        var under = new Vector3(-MathF.Tan(side) * HipHeight * 0.74f, 0f, -MathF.Tan(ahead) * HipHeight * (ahead > 0f ? 0.60f : 0.95f));
        Vector3 left = Place(footL, _restL, ref _aimL, under, left: true, side, hips, along, length, facing, dt);
        Vector3 right = Place(footR, _restR, ref _aimR, under, left: false, side, hips, along, length, facing, dt);

        // His trunk goes with the push; braking, the hips sit back and the shoulders carry on over the feet.
        Turn(_pelvis, _pelvisParent, ahead > 0f ? ahead * 0.42f : ahead * 0.35f, -side * 0.50f);
        Turn(_chest, _chestParent, (ahead > 0f ? ahead * 0.38f : -ahead * 0.55f) + _style.Pitch * _weight, -side * 0.22f);

        float wanted = (_style.Crouch + 0.03f * driving + 0.08f * braking + 0.10f * load * load) * _weight;
        Vector3 hipL = onto * _skeleton.GetBoneGlobalPose(_hipL).Origin, hipR = onto * _skeleton.GetBoneGlobalPose(_hipR).Origin;
        float reach = _legLength * 0.985f;
        // The hips go down only for a foot on the ground; one in the air trails on a bent knee.
        float needed = MathF.Max(Shortfall(hipL, left, reach), Shortfall(hipR, right, reach));
        _drop = Mathf.Lerp(_drop, Mathf.Clamp(MathF.Max(wanted, needed), -0.02f, MaximumDrop), 1f - Mathf.Exp(-20f * dt));
        Basis parent = _skeleton.GetBoneGlobalPose(_pelvisParent).Basis;
        _skeleton.SetBonePosePosition(_pelvis, _skeleton.GetBonePosePosition(_pelvis) + parent.Inverse() * (turf.Y * -_drop));
        left.Y -= _drop * ActionLayerModifier.Airborne(left.Y);
        right.Y -= _drop * ActionLayerModifier.Airborne(right.Y);
        Solve(_left, footL, left, _restL, travel, 1f, reach, turf);
        Solve(_right, footR, right, _restR, travel, -1f, reach, turf);
    }

    private Vector3 Place(Transform3D foot, Basis rest, ref Vector3 aim, Vector3 under, bool left, float side, Vector3 hips,
        Vector3 travel, float length, Vector3 facing, float dt)
    {
        Vector3 at = foot.Origin;
        Basis sole = foot.Basis * rest;
        float height = at.Y + MathF.Min((sole * new Vector3(0f, -0.110f, -0.012f)).Y, (sole * new Vector3(0f, -0.110f, 0.180f)).Y);
        float along = (at - hips).Dot(travel);
        at += travel * (along * (length - 1f));
        // Leaning to his left the right leg is the one that props him; the other only follows under him.
        bool outside = side > 0f != left;
        var heading = new Basis(Vector3.Up.Cross(facing), Vector3.Up, facing);
        var wanted = new Vector3(under.X * (outside ? 1f : 0.45f), 0f, under.Z);
        if (height > 0.02f)
        {
            aim = aim.Lerp(heading * wanted, 1f - Mathf.Exp(-19f * dt));
        }

        return at + heading.Transposed() * aim * _weight + Vector3.Right * ((left ? _style.Width : -_style.Width) * _weight);
    }

    private static float Shortfall(Vector3 hip, Vector3 ankle, float reach)
    {
        // An ankle more than a hand above the turf is swinging.
        float grounded = 1f - Mathf.SmoothStep(0.16f, 0.30f, ankle.Y);
        float across = new Vector2(hip.X - ankle.X, hip.Z - ankle.Z).Length();
        return MathF.Max(0f, hip.Y - ankle.Y - MathF.Sqrt(MathF.Max(0.09f, reach * reach - across * across))) * grounded;
    }

    private void Solve(in TwoBonePose leg, Transform3D animated, Vector3 ankle, Basis rest, Vector3 travel, float sign, float reach,
        Basis turf)
    {
        Vector3 hip = turf.Transposed() * _skeleton.GetBoneGlobalPose(sign > 0f ? _hipL : _hipR).Origin;
        Basis sole = animated.Basis;
        float over = hip.DistanceTo(ankle) - reach;
        if (over > 0f && (ankle - hip).Dot(travel) < 0f)
        {
            // Out behind him past the length of his leg: the heel comes up and he is pushing off his toes.
            Vector3 ahead = ((sole * rest).Z with { Y = 0f }).Normalized();
            float roll = MathF.Min(over / 0.13f, 0.75f);
            Vector3 toe = ankle + sole * rest * new Vector3(0f, -0.110f, 0.180f);
            var lift = new Basis(Vector3.Up.Cross(ahead).Normalized(), roll);
            ankle = toe + lift * (ankle - toe);
            sole = lift * sole;
        }

        // Knees go where the leg is running, a touch outside the hips.
        Vector3 pole = travel + Vector3.Right * (sign * 0.10f) + Vector3.Up * 0.12f;
        leg.Solve(_skeleton, new Transform3D(turf * sole, _skeleton.GetBoneGlobalPose(leg.End).Origin), turf * ankle,
            preserveEndOrientation: true, pole: turf * pole);
    }

    private void Turn(int bone, int parentBone, float pitch, float roll)
    {
        Basis parent = _skeleton.GetBoneGlobalPose(parentBone).Basis;
        Basis turned = Basis.FromEuler(new Vector3(pitch, 0f, roll), EulerOrder.Yxz) * _skeleton.GetBoneGlobalPose(bone).Basis;
        _skeleton.SetBonePoseRotation(bone, (parent.Inverse() * turned).GetRotationQuaternion());
    }
}

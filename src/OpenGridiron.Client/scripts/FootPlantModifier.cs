// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>Stabilizes planted cleats after the gait mixer has evaluated the pose.</summary>
internal sealed partial class FootPlantModifier : SkeletonModifier3D
{
    private const float MaximumCorrectionMeters = 0.15f;
    private const float EdgePhase = 0.055f;
    private AnimationPlayer _player = null!;
    private Node3D _playerRoot = null!;
    private Leg _left;
    private Leg _right;
    private float _stanceFraction;

    private struct Leg(Skeleton3D skeleton, int thigh, int shin, int foot)
    {
        public readonly int Thigh = thigh;
        public readonly int Shin = shin;
        public readonly int Foot = foot;
        public readonly float ThighLength = skeleton.GetBoneRest(shin).Origin.Length();
        public readonly float ShinLength = skeleton.GetBoneRest(foot).Origin.Length();
        public readonly Basis RestFoot = skeleton.GetBoneGlobalRest(foot).Basis.Inverse();
        public Vector3? Anchor;
        public float PreviousPhase;
    }

    public static FootPlantModifier? Attach(Node3D model, AnimationPlayer player)
    {
        if (model.FindChildren("*", "Skeleton3D", owned: false).FirstOrDefault() is not Skeleton3D skeleton)
        {
            return null;
        }

        int leftThigh = skeleton.FindBone("Thigh.L");
        int leftShin = skeleton.FindBone("Shin.L");
        int leftFoot = skeleton.FindBone("Foot.L");
        int rightThigh = skeleton.FindBone("Thigh.R");
        int rightShin = skeleton.FindBone("Shin.R");
        int rightFoot = skeleton.FindBone("Foot.R");
        if (leftThigh < 0 || leftShin < 0 || leftFoot < 0 || rightThigh < 0 || rightShin < 0 || rightFoot < 0)
        {
            return null;
        }

        var modifier = new FootPlantModifier
        {
            Name = "FootPlant",
            Active = false,
            _player = player,
            _playerRoot = model.GetParent<Node3D>(),
            _left = new Leg(skeleton, leftThigh, leftShin, leftFoot),
            _right = new Leg(skeleton, rightThigh, rightShin, rightFoot)
        };
        skeleton.AddChild(modifier);
        return modifier;
    }

    public void SetGait(string gait)
    {
        float stanceFraction = gait switch
        {
            "Walk" => 0.60f,
            "Jog" => 0.40f,
            "Run" => 0.30f,
            "Sprint" => 0.22f,
            "StrafeLeft" or "StrafeRight" or "Backpedal" => 0.55f,
            _ => 0f
        };
        if (_stanceFraction == stanceFraction)
        {
            return;
        }

        _stanceFraction = stanceFraction;
        Active = stanceFraction > 0;
        if (!Active)
        {
            ResetAnchors();
        }
    }

    public void ResetAnchors()
    {
        _left.Anchor = null;
        _right.Anchor = null;
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        if (!_player.Active || !_player.IsPlaying() || !IsVisibleInTree() || GetSkeleton() is not { } skeleton)
        {
            ResetAnchors();
            return;
        }

        float phase = (float)(_player.CurrentAnimationPosition / _player.CurrentAnimationLength);
        Transform3D world = skeleton.GlobalTransform;
        Transform3D local = world.AffineInverse();
        float floor = _playerRoot.GlobalPosition.Y;
        Plant(skeleton, world, local, floor, ref _left, phase % 1f);
        Plant(skeleton, world, local, floor, ref _right, (phase + 0.5f) % 1f);
    }

    private void Plant(Skeleton3D skeleton, Transform3D world, Transform3D local, float floor,
        ref Leg leg, float phase)
    {
        if (phase < leg.PreviousPhase || phase >= _stanceFraction)
        {
            leg.Anchor = null;
        }

        leg.PreviousPhase = phase;
        if (phase >= _stanceFraction)
        {
            return;
        }

        Transform3D animatedFoot = skeleton.GetBoneGlobalPose(leg.Foot);
        Transform3D worldFoot = world * animatedFoot;
        Vector3 ankle = worldFoot.Origin;
        if (leg.Anchor is not { } anchor || ankle.DistanceSquaredTo(anchor) > 0.36f)
        {
            anchor = ankle;
            leg.Anchor = anchor;
        }

        // Approximate the sole with the heel and forefoot studs in the reference rig's rest space.
        Basis sole = worldFoot.Basis * leg.RestFoot;
        float heel = (sole * new Vector3(0, -0.110f, -0.012f)).Y;
        float toe = (sole * new Vector3(0, -0.110f, 0.180f)).Y;
        Vector3 correction = new(anchor.X - ankle.X, floor - ankle.Y - Mathf.Min(heel, toe), anchor.Z - ankle.Z);
        float fade = Mathf.SmoothStep(0, EdgePhase, Mathf.Min(phase, _stanceFraction - phase));
        Vector3 offset = correction.LimitLength(MaximumCorrectionMeters) * fade;
        if (offset.LengthSquared() < 0.000001f)
        {
            return;
        }

        SolveLeg(skeleton, leg, animatedFoot, local * (ankle + offset));
    }

    private static void SolveLeg(Skeleton3D skeleton, Leg leg, Transform3D foot, Vector3 target)
    {
        Transform3D thigh = skeleton.GetBoneGlobalPose(leg.Thigh);
        Transform3D shin = skeleton.GetBoneGlobalPose(leg.Shin);
        Vector3 reach = target - thigh.Origin;
        float length = Mathf.Clamp(reach.Length(), Mathf.Abs(leg.ThighLength - leg.ShinLength) + 0.001f,
            leg.ThighLength + leg.ShinLength - 0.001f);
        Vector3 direction = reach.Normalized();
        Vector3 thighVector = shin.Origin - thigh.Origin;
        Vector3 bend = thighVector - direction * thighVector.Dot(direction);
        if (bend.LengthSquared() < 0.000001f)
        {
            return;
        }

        float along = (leg.ThighLength * leg.ThighLength - leg.ShinLength * leg.ShinLength + length * length) /
            (2 * length);
        float height = Mathf.Sqrt(Mathf.Max(0, leg.ThighLength * leg.ThighLength - along * along));
        Vector3 knee = thigh.Origin + direction * along + bend.Normalized() * height;
        Vector3 ankle = thigh.Origin + direction * length;
        var thighTurn = new Quaternion(thighVector.Normalized(), (knee - thigh.Origin).Normalized());
        var shinTurn = new Quaternion((foot.Origin - shin.Origin).Normalized(), (ankle - knee).Normalized());

        SetGlobalRotation(skeleton, leg.Thigh, new Basis(thighTurn) * thigh.Basis);
        SetGlobalRotation(skeleton, leg.Shin, new Basis(shinTurn) * shin.Basis);
        SetGlobalRotation(skeleton, leg.Foot, foot.Basis);
    }

    private static void SetGlobalRotation(Skeleton3D skeleton, int bone, Basis rotation)
    {
        Basis parent = skeleton.GetBoneGlobalPose(skeleton.GetBoneParent(bone)).Basis;
        skeleton.SetBonePoseRotation(bone, (parent.Inverse() * rotation).GetRotationQuaternion());
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>Changes a visual limb's bone rotations while preserving its authored segment lengths.</summary>
internal readonly struct TwoBonePose(Skeleton3D skeleton, int root, int joint, int end)
{
    private readonly int _root = root;
    private readonly int _joint = joint;
    public int End { get; } = end;
    public int Joint => _joint;
    private readonly float _upperLength = skeleton.GetBoneRest(joint).Origin.Length();
    private readonly float _lowerLength = skeleton.GetBoneRest(end).Origin.Length();

    /// <param name="pole">Optional skeleton-space direction the middle joint bends toward; by default the solve
    /// keeps the animated bend plane.</param>
    /// <param name="endpoint">Optional skeleton-space point rigidly attached to the lower segment, such as a
    /// fingertip on a glove skinned to the forearm. The lower segment turns this point toward the target.</param>
    public void Solve(Skeleton3D skeleton, Transform3D endPose, Vector3 target, bool preserveEndOrientation,
        Vector3? pole = null, Vector3? endpoint = null)
    {
        Transform3D upper = skeleton.GetBoneGlobalPose(_root);
        Transform3D lower = skeleton.GetBoneGlobalPose(_joint);
        Vector3 reach = target - upper.Origin;
        if (reach.LengthSquared() < 0.000001f)
        {
            return;
        }

        Vector3 lowerVector = (endpoint ?? endPose.Origin) - lower.Origin;
        float lowerLength = endpoint.HasValue ? lowerVector.Length() : _lowerLength;
        float length = Mathf.Clamp(reach.Length(), Mathf.Abs(_upperLength - lowerLength) + 0.001f,
            _upperLength + lowerLength - 0.001f);
        Vector3 direction = reach.Normalized();
        Vector3 upperVector = lower.Origin - upper.Origin;
        Vector3 bend = upperVector - direction * upperVector.Dot(direction);
        if (pole is { } hint && (hint - direction * hint.Dot(direction)) is var poleBend &&
            poleBend.LengthSquared() > 0.000001f)
        {
            bend = poleBend;
        }

        if (bend.LengthSquared() < 0.000001f)
        {
            return;
        }

        float along = (_upperLength * _upperLength - lowerLength * lowerLength + length * length) / (2 * length);
        float height = Mathf.Sqrt(Mathf.Max(0, _upperLength * _upperLength - along * along));
        Vector3 hinge = upper.Origin + direction * along + bend.Normalized() * height;
        Vector3 end = upper.Origin + direction * length;
        var upperTurn = new Quaternion(upperVector.Normalized(), (hinge - upper.Origin).Normalized());
        var lowerTurn = new Quaternion(lowerVector.Normalized(), (end - hinge).Normalized());

        SetGlobalRotation(skeleton, _root, new Basis(upperTurn) * upper.Basis);
        SetGlobalRotation(skeleton, _joint, new Basis(lowerTurn) * lower.Basis);
        if (preserveEndOrientation)
        {
            SetGlobalRotation(skeleton, End, endPose.Basis);
        }
    }

    private static void SetGlobalRotation(Skeleton3D skeleton, int bone, Basis rotation)
    {
        Basis parent = skeleton.GetBoneGlobalPose(skeleton.GetBoneParent(bone)).Basis;
        skeleton.SetBonePoseRotation(bone, (parent.Inverse() * rotation).GetRotationQuaternion());
    }
}

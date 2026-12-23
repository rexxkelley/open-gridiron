// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>Changes a visual limb's bone rotations while preserving its authored segment lengths.</summary>
/// <remarks>
/// Elbows and knees are hinges. The solve turns both bones so the upper bone's hinge axis, measured from the bent
/// rest pose, lands on the solved bend plane: the forearm always flexes in front of the upper arm and the shin
/// behind the thigh, whichever way a pole points the joint, and the forearm keeps its twist relative to the upper
/// arm. Turning each bone by its own shortest arc instead lets the two disagree, which reads as a joint bent
/// backward or sideways.
/// </remarks>
internal readonly struct TwoBonePose
{
    private readonly int _root;
    private readonly int _parent;
    private readonly int _joint;
    private readonly float _upperLength;
    private readonly float _lowerLength;
    private readonly Vector3 _hingeInRoot;

    public TwoBonePose(Skeleton3D skeleton, int root, int joint, int end)
    {
        _root = root;
        _parent = skeleton.GetBoneParent(root);
        _joint = joint;
        End = end;
        _upperLength = skeleton.GetBoneRest(joint).Origin.Length();
        _lowerLength = skeleton.GetBoneRest(end).Origin.Length();
        Transform3D rootRest = skeleton.GetBoneGlobalRest(root);
        Vector3 jointRest = skeleton.GetBoneGlobalRest(joint).Origin;
        Vector3 hinge = (jointRest - rootRest.Origin).Cross(skeleton.GetBoneGlobalRest(end).Origin - jointRest);
        _hingeInRoot = hinge.LengthSquared() > 1e-10f ? (rootRest.Basis.Inverse() * hinge).Normalized() : Vector3.Zero;
    }

    public int End { get; }
    public int Joint => _joint;

    /// <summary>The upper bone's hinge axis in skeleton space for its current pose; zero for a straight rest limb.</summary>
    public Vector3 Hinge(Skeleton3D skeleton) =>
        _hingeInRoot == Vector3.Zero ? Vector3.Zero : (skeleton.GetBoneGlobalPose(_root).Basis * _hingeInRoot).Normalized();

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
        Vector3 hingeAxis = _hingeInRoot == Vector3.Zero ? Vector3.Zero : (upper.Basis * _hingeInRoot).Normalized();
        Vector3 bend = upperVector - direction * upperVector.Dot(direction);
        if (pole is { } hint && (hint - direction * hint.Dot(direction)) is var poleBend &&
            poleBend.LengthSquared() > 0.000001f)
        {
            bend = poleBend;
        }
        else if (bend.LengthSquared() < 0.000001f && hingeAxis != Vector3.Zero)
        {
            // A straight limb along the reach: bend the way its own hinge flexes.
            bend = direction.Cross(hingeAxis);
        }

        if (bend.LengthSquared() < 0.000001f)
        {
            return;
        }

        bend = bend.Normalized();
        float along = (_upperLength * _upperLength - lowerLength * lowerLength + length * length) / (2 * length);
        float height = Mathf.Sqrt(Mathf.Max(0, _upperLength * _upperLength - along * along));
        Vector3 hinge = upper.Origin + direction * along + bend * height;
        Vector3 end = upper.Origin + direction * length;
        Vector3 solvedHinge = bend.Cross(direction);

        Basis upperBasis = Turn(upperVector, hinge - upper.Origin, hingeAxis, solvedHinge) * upper.Basis;
        Basis lowerBasis = Turn(lowerVector, end - hinge, hingeAxis, solvedHinge) * lower.Basis;
        // Each child's local rotation comes from the parent rotation just set, not a re-read global pose, so the solve
        // also holds where the skeleton has not refreshed its global poses yet.
        SetLocalRotation(skeleton, _root, skeleton.GetBoneGlobalPose(_parent).Basis, upperBasis);
        SetLocalRotation(skeleton, _joint, upperBasis, lowerBasis);
        if (preserveEndOrientation)
        {
            SetLocalRotation(skeleton, End, lowerBasis, endPose.Basis);
        }
    }

    /// <summary>
    /// The rotation taking <paramref name="from"/> to <paramref name="to"/> that also carries the limb's current
    /// hinge axis onto the solved one. Without a usable hinge it is the shortest arc.
    /// </summary>
    internal static Basis Turn(Vector3 from, Vector3 to, Vector3 hingeFrom, Vector3 hingeTo)
    {
        if (Frame(from, hingeFrom) is { } source && Frame(to, hingeTo) is { } target)
        {
            return target * source.Transposed();
        }

        return new Basis(new Quaternion(from.Normalized(), to.Normalized()));
    }

    private static Basis? Frame(Vector3 axis, Vector3 reference)
    {
        if (axis.LengthSquared() < 1e-10f)
        {
            return null;
        }

        axis = axis.Normalized();
        Vector3 normal = reference - axis * reference.Dot(axis);
        if (normal.LengthSquared() < 1e-6f)
        {
            return null;
        }

        normal = normal.Normalized();
        return new Basis(axis, normal, axis.Cross(normal));
    }

    private static void SetLocalRotation(Skeleton3D skeleton, int bone, Basis parent, Basis rotation) =>
        skeleton.SetBonePoseRotation(bone, (parent.Inverse() * rotation).GetRotationQuaternion());
}

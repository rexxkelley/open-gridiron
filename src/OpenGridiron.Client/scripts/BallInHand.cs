// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <param name="TwoHands">1 with both hands on the ball, 0 in the throwing hand alone.</param>
/// <param name="Loose">Metres it has got away from them, upward.</param>
internal readonly record struct BallHold(float TwoHands, bool Left, float Loose);

/// <summary>
/// Where a football sits in the hands an authored clip has drawn. The rig has no fingers, so a hold is read from the
/// forearms: the ball rests on the pads of the palms, its long axis along the fingers.
/// </summary>
internal static class BallInHand
{
    private const float PalmReach = 0.055f;
    private const float PadDepth = 0.078f;
    private const float FingerLift = 0.035f;

    /// <param name="twoHands">1 with both hands on the ball, 0 in the lead hand alone.</param>
    public static Transform3D Pose(Skeleton3D skeleton, int rightSocket, int leftSocket, float twoHands, bool leftHanded)
    {
        (Vector3 palm, Vector3 finger, Vector3 pad) right = Hand(skeleton, rightSocket, 1f);
        (Vector3 palm, Vector3 finger, Vector3 pad) left = Hand(skeleton, leftSocket, -1f);
        (Vector3 palm, Vector3 finger, Vector3 pad) lead = leftHanded ? left : right;
        Vector3 one = lead.palm + lead.pad * PadDepth + lead.finger * FingerLift;
        Vector3 both = right.palm.Lerp(left.palm, 0.5f) + (right.finger + left.finger) * (0.5f * FingerLift);
        Vector3 axis = lead.finger.Lerp((right.finger + left.finger) * 0.5f, twoHands);
        axis = axis.LengthSquared() > 1e-6f ? axis.Normalized() : Vector3.Up;
        Vector3 side = Vector3.Up.Cross(axis);
        side = side.LengthSquared() > 1e-4f ? side.Normalized() : Vector3.Right;
        var local = new Transform3D(new Basis(side, axis.Cross(side), axis), one.Lerp(both, twoHands));
        Transform3D world = skeleton.GlobalTransform * local;
        return new Transform3D(world.Basis.Orthonormalized(), world.Origin);
    }

    /// <summary>How far a bobbled ball is above the hands that are after it.</summary>
    public static float Loose(string? clip, float seconds) =>
        ClipMarkers.Find(clip, "Pop") is { } pop && ClipMarkers.Find(clip, "Caught") is { } caught && seconds > pop && seconds < caught
            ? 0.17f * MathF.Sin((seconds - pop) / (caught - pop) * MathF.PI)
            : 0f;

    /// <summary>Palm centre, finger direction and the way the palm faces, in skeleton space.</summary>
    public static (Vector3 Palm, Vector3 Finger, Vector3 Pad) Hand(Skeleton3D skeleton, int socket, float side)
    {
        Transform3D wrist = skeleton.GetBoneGlobalPose(socket);
        Basis turned = wrist.Basis * skeleton.GetBoneGlobalRest(socket).Basis.Inverse();
        Vector3 finger = wrist.Basis.Y.Normalized();
        Vector3 pad = turned * new Vector3(side, -0.24f, 0f);
        pad = (pad - finger * pad.Dot(finger)).Normalized();
        return (wrist * new Vector3(0f, PalmReach, 0f), finger, pad);
    }

    /// <summary>How much of the off hand is still on the ball at <paramref name="seconds"/> into a throw.</summary>
    public static float TwoHands(string? clip, float seconds) => ClipMarkers.Find(clip, "Separate") is { } apart
        ? 1f - Mathf.SmoothStep(apart - 0.03f, apart + 0.045f, seconds) *
            (1f - (ClipMarkers.Find(clip, "Regrip") is { } regrip ? Mathf.SmoothStep(regrip - 0.05f, regrip, seconds) : 0f))
        : 1f;
}

// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using NumericsQuaternion = System.Numerics.Quaternion;
using NumericsVector3 = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Presentation-only conversions from the authoritative ball frame to the Godot model frame.
/// ADR-019 maps simulation (x,y,z) to Godot (x,z,-y); the GLB long axis is local +Z while the
/// authoritative identity long axis is local +X.
/// </summary>
internal static class PassingVisualMath
{
    private static readonly Godot.Quaternion BasisChange = new(Vector3.Right, -Mathf.Pi / 2);
    private static readonly Godot.Quaternion LongAxisCorrection = new(Vector3.Up, Mathf.Pi / 2);

    public static Godot.Quaternion BallCorrection => LongAxisCorrection;

    /// <summary>Applies the proper ADR-019 basis change to a simulation orientation.</summary>
    public static Godot.Quaternion ToGodot(NumericsQuaternion orientation)
    {
        if (!IsFinite(orientation))
        {
            return Godot.Quaternion.Identity;
        }

        var godot = new Godot.Quaternion(orientation.X, orientation.Y, orientation.Z, orientation.W);
        if (godot.LengthSquared() < 0.000001f)
        {
            return Godot.Quaternion.Identity;
        }

        return (BasisChange * godot.Normalized() * BasisChange.Inverse()).Normalized();
    }

    /// <summary>World-space model orientation including the GLB local +Z to simulation +X correction.</summary>
    public static Godot.Quaternion BallModelRotation(NumericsQuaternion orientation) =>
        ToGodot(orientation) * LongAxisCorrection;

    /// <summary>Direction of the model's local +Z long axis after the full presentation conversion.</summary>
    public static Vector3 BallLongAxis(NumericsQuaternion orientation) =>
        (BallModelRotation(orientation) * Vector3.Back).Normalized();

    public static Vector3 InterpolatePosition(Vector3 from, Vector3 to, float alpha)
    {
        alpha = float.IsFinite(alpha) ? Mathf.Clamp(alpha, 0, 1) : 1;
        return IsFinite(from) ? from.Lerp(to, alpha) : to;
    }

    public static Godot.Quaternion InterpolateOrientation(Godot.Quaternion from, Godot.Quaternion to, float alpha)
    {
        alpha = float.IsFinite(alpha) ? Mathf.Clamp(alpha, 0, 1) : 1;
        if (from.LengthSquared() < 0.000001f)
        {
            return to.Normalized();
        }

        return from.Normalized().Slerp(to.Normalized(), alpha).Normalized();
    }

    public static bool IsFinite(NumericsQuaternion value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) && float.IsFinite(value.W);

    public static bool IsFinite(NumericsVector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

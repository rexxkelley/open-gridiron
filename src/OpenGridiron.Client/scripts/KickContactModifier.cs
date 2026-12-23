// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Brings the instep of an authored kick the last few centimetres to the ball that is really there: athletes are not all
/// one size, and a hold is not always on its spot. Only at the strike and in the frames after it, only the kicking leg, and
/// never further than <see cref="ReachMeters"/>. The ball's flight is already decided; nothing here is read back.
/// </summary>
internal sealed partial class KickContactModifier : SkeletonModifier3D
{
    private const float ReachMeters = 0.16f;

    /// <summary>From the ankle along the foot to where the laces are tied.</summary>
    private const float InstepMeters = 0.10f;
    private const float FadeTicks = 7f;

    private TwoBonePose _leg;
    private int _foot;
    private Vector3 _correction;

    /// <summary>Where the instep has to be, in the world, on the strike; null when he is not kicking.</summary>
    public Vector3? Target { get; set; }

    /// <summary>Ticks since the strike; negative before it.</summary>
    public float Age { get; set; } = float.MinValue;

    /// <summary>Metres the clip alone left between instep and ball, and what is left after this.</summary>
    internal (float Authored, float Drawn) Gap { get; private set; } = (float.NaN, float.NaN);

    /// <summary>How far into his clip he was when that was measured.</summary>
    internal float Moment { get; private set; }

    internal Func<float>? ClipSeconds { get; set; }

    /// <summary>Which way the clip missed by, in his own frame: to his left, up, ahead.</summary>
    internal Vector3 Missed { get; private set; }

    public static KickContactModifier? Attach(Node3D actor, bool left)
    {
        if (actor.FindChildren("*", "Skeleton3D", owned: false).FirstOrDefault() is not Skeleton3D skeleton)
        {
            return null;
        }

        string side = left ? "L" : "R";
        int foot = skeleton.FindBone("Foot." + side);
        var modifier = new KickContactModifier
        {
            Name = "KickContact",
            _foot = foot,
            _leg = new TwoBonePose(skeleton, skeleton.FindBone("Thigh." + side), skeleton.FindBone("Shin." + side), foot)
        };
        skeleton.AddChild(modifier);
        return modifier;
    }

    /// <summary>The instep of the kicking foot as it is drawn, in the world.</summary>
    internal Vector3 Instep()
    {
        Skeleton3D skeleton = GetSkeleton();
        return skeleton.GlobalTransform * At(skeleton.GetBoneGlobalPose(_foot));
    }

    private static Vector3 At(Transform3D foot) => foot.Origin + foot.Basis.Y.Normalized() * InstepMeters;

    public override void _ProcessModificationWithDelta(double delta)
    {
        if (GetSkeleton() is not { } skeleton || Target is not { } target || Age is < -0.5f or > FadeTicks)
        {
            return;
        }

        Transform3D world = skeleton.GlobalTransform, foot = skeleton.GetBoneGlobalPose(_foot);
        if (Age < 0.5f)
        {
            Vector3 away = target - world * At(foot);
            _correction = away.LimitLength(ReachMeters);
            Gap = (away.Length(), (away - _correction).Length());
            Moment = ClipSeconds?.Invoke() ?? float.NaN;
            Missed = world.Basis.Orthonormalized().Inverse() * away;
        }

        Vector3 moved = world.Basis.Inverse() * (_correction * (1f - Mathf.SmoothStep(0f, FadeTicks, Age)));
        _leg.Solve(skeleton, foot, foot.Origin + moved, preserveEndOrientation: true);
    }
}

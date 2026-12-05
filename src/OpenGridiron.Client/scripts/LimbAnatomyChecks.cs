// SPDX-License-Identifier: GPL-3.0-only

using System.Diagnostics;
using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Elbow and knee hinge checks on the production rig, run by <c>--limb-check</c> and the after-play suite. Every clip
/// the contact rig plays, including the borrowed locomotion and passing clips and the turnover celebration built at
/// load, is sampled from its tracks: no elbow or knee may bend backward, leave its hinge plane by more than the M1
/// locomotion baseline, or point further from its zero-roll direction than the shoulder or hip turns. The two-bone solve is then driven with poles on every axis, including ones that
/// point the elbow or knee the wrong way: it must reach the target, bend each joint forward in its own hinge plane and
/// keep an animated forearm twist.
/// </summary>
internal static class LimbAnatomyChecks
{
    private const float SampleSeconds = 1f / 30f;
    // The same limits as content/assets/source/check_limb_anatomy.py.
    private const float ElbowMinimumFlexDegrees = -4f;
    private const float KneeMinimumFlexDegrees = -3f;
    private const float ElbowMaximumSideDegrees = 50f;
    private const float KneeMaximumSideDegrees = 26f;
    private const float ElbowMaximumRollDegrees = 120f;
    private const float KneeMaximumRollDegrees = 50f;

    private readonly record struct Limb(string Name, int Root, int Joint, int End, int Frame, bool Knee, float Side);

    public static void Run(Node3D host)
    {
        ArgumentNullException.ThrowIfNull(host);
        var actor = new ContactActor(host, new PlayerSnapshot(new EntityId(711), new PlayerId(16), new TeamId(1),
            new FieldPoint(0, 0, 0), FieldPoint.Zero, 0), new Color("#0f766e"), allowRig: true, 1.88f, 0.38f, "WR");
        try
        {
            Require(actor.HasRig, "The limb check requires the real contact rig.");
            Skeleton3D skeleton = actor.Root.FindChildren("*", "Skeleton3D", owned: false).OfType<Skeleton3D>().Single();
            AnimationPlayer player = actor.Root.FindChildren("*", "AnimationPlayer", owned: false)
                .OfType<AnimationPlayer>().Single();
            Limb[] limbs = [.. Limbs(skeleton)];
            int solves = CheckSolver(skeleton, player, limbs);
            double solveMicroseconds = TimeSolve(skeleton, limbs);
            (int clips, int samples, string worst) = CheckClips(skeleton, player, limbs);
            skeleton.ResetBonePoses();
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_LIMB_ANATOMY_OK clips={clips} samples={samples} solves={solves} {worst} " +
                $"solve_us={solveMicroseconds:F2}"));
        }
        finally
        {
            host.RemoveChild(actor.Root);
            actor.Root.QueueFree();
        }
    }

    private static IEnumerable<Limb> Limbs(Skeleton3D skeleton)
    {
        foreach (string side in new[] { "L", "R" })
        {
            yield return Find(skeleton, $"Elbow.{side}", $"UpperArm.{side}", $"Forearm.{side}", $"HandSocket.{side}",
                "Chest", false, side == "L" ? 1f : -1f);
            yield return Find(skeleton, $"Knee.{side}", $"Thigh.{side}", $"Shin.{side}", $"Foot.{side}", "Pelvis", true,
                side == "L" ? 1f : -1f);
        }
    }

    private static Limb Find(Skeleton3D skeleton, string name, string root, string joint, string end, string frame,
        bool knee, float side)
    {
        var limb = new Limb(name, skeleton.FindBone(root), skeleton.FindBone(joint), skeleton.FindBone(end),
            skeleton.FindBone(frame), knee, side);
        Require(limb.Root >= 0 && limb.Joint >= 0 && limb.End >= 0 && limb.Frame >= 0,
            $"The rig must have the {name} bones.");
        return limb;
    }

    private static (int Clips, int Samples, string Worst) CheckClips(Skeleton3D skeleton, AnimationPlayer player,
        Limb[] limbs)
    {
        int clips = 0;
        int samples = 0;
        float worstElbowFlex = float.MaxValue;
        float worstKneeFlex = float.MaxValue;
        float worstElbowSide = 0;
        float worstKneeSide = 0;
        float worstElbowRoll = 0;
        float worstKneeRoll = 0;
        foreach (string name in player.GetAnimationList())
        {
            Animation animation = player.GetAnimation(name);
            clips++;
            for (float time = 0; time <= (float)animation.Length + 1e-4f; time += SampleSeconds)
            {
                Pose(skeleton, animation, time);
                samples++;
                foreach (Limb limb in limbs)
                {
                    (float flex, float side, _) = Measure(skeleton, limb);
                    float roll = Roll(skeleton, limb);
                    string where = string.Create(CultureInfo.InvariantCulture, $"{name} {limb.Name} at {time:F2} s");
                    Require(flex >= (limb.Knee ? KneeMinimumFlexDegrees : ElbowMinimumFlexDegrees),
                        $"{where} bends backward ({flex:F1} degrees).");
                    Require(MathF.Abs(side) <= (limb.Knee ? KneeMaximumSideDegrees : ElbowMaximumSideDegrees),
                        $"{where} bends {side:F1} degrees out of its hinge plane.");
                    Require(MathF.Abs(roll) <= (limb.Knee ? KneeMaximumRollDegrees : ElbowMaximumRollDegrees),
                        $"{where} points {roll:F1} degrees from its zero-roll direction.");
                    if (limb.Knee)
                    {
                        worstKneeFlex = MathF.Min(worstKneeFlex, flex);
                        worstKneeSide = MathF.Max(worstKneeSide, MathF.Abs(side));
                        worstKneeRoll = MathF.Max(worstKneeRoll, MathF.Abs(roll));
                    }
                    else
                    {
                        worstElbowFlex = MathF.Min(worstElbowFlex, flex);
                        worstElbowSide = MathF.Max(worstElbowSide, MathF.Abs(side));
                        worstElbowRoll = MathF.Max(worstElbowRoll, MathF.Abs(roll));
                    }
                }
            }
        }

        Require(clips >= 69 && player.GetAnimationList().Any(name => name.EndsWith(ContactAnimationPlan.CelebrateTurnover,
            StringComparison.Ordinal)), $"The rig must carry every clip and the built turnover celebration ({clips}).");
        return (clips, samples, string.Create(CultureInfo.InvariantCulture,
            $"min_elbow_flex={worstElbowFlex:F1} min_knee_flex={worstKneeFlex:F1} " +
            $"max_elbow_side={worstElbowSide:F1} max_knee_side={worstKneeSide:F1} " +
            $"max_elbow_roll={worstElbowRoll:F1} max_knee_roll={worstKneeRoll:F1}"));
    }

    /// <summary>Sets the skeleton to a clip's sampled bone tracks, from the rest pose.</summary>
    private static void Pose(Skeleton3D skeleton, Animation animation, float time)
    {
        skeleton.ResetBonePoses();
        for (int track = 0; track < animation.GetTrackCount(); track++)
        {
            int bone = skeleton.FindBone(animation.TrackGetPath(track).GetConcatenatedSubNames());
            if (bone < 0)
            {
                continue;
            }

            switch (animation.TrackGetType(track))
            {
                case Animation.TrackType.Rotation3D:
                    skeleton.SetBonePoseRotation(bone, animation.RotationTrackInterpolate(track, time));
                    break;
                case Animation.TrackType.Position3D:
                    skeleton.SetBonePosePosition(bone, animation.PositionTrackInterpolate(track, time));
                    break;
            }
        }
    }

    /// <summary>
    /// The signed hinge angle (negative bends backward), the lower segment's angle out of the upper bone's hinge plane
    /// and the lower bone's roll about its own axis away from that hinge, in degrees. The hinge axis is measured from
    /// the bent rest pose and carried by each bone's own rotation.
    /// </summary>
    private static (float Flex, float Side, float Twist) Measure(Skeleton3D skeleton, Limb limb)
    {
        Transform3D rootRest = skeleton.GetBoneGlobalRest(limb.Root);
        Transform3D jointRest = skeleton.GetBoneGlobalRest(limb.Joint);
        Vector3 restHinge = (jointRest.Origin - rootRest.Origin).Cross(
            skeleton.GetBoneGlobalRest(limb.End).Origin - jointRest.Origin).Normalized();
        Transform3D root = skeleton.GetBoneGlobalPose(limb.Root);
        Transform3D joint = skeleton.GetBoneGlobalPose(limb.Joint);
        Vector3 hinge = (root.Basis * (rootRest.Basis.Inverse() * restHinge)).Normalized();
        Vector3 lowerHinge = (joint.Basis * (jointRest.Basis.Inverse() * restHinge)).Normalized();
        Vector3 upper = (joint.Origin - root.Origin).Normalized();
        Vector3 lower = (skeleton.GetBoneGlobalPose(limb.End).Origin - joint.Origin).Normalized();
        float flex = SignedAngle(upper, lower, hinge);
        float side = Mathf.RadToDeg(MathF.Asin(Math.Clamp(lower.Dot(hinge), -1f, 1f)));
        return (flex, side, SignedAngle(hinge, lowerHinge, lower));
    }

    /// <summary>
    /// Which way the elbow or knee points about the shoulder-to-wrist or hip-to-ankle axis, in degrees from the bend
    /// with no shoulder or hip roll, as <c>content/assets/source/action_limbs.py</c> measures it. Zero roll is the
    /// rest bend carried in the chest or pelvis frame by the shortest swing to this axis; the arm swings from the
    /// scapular plane, out to the side and a little forward, because the rest A-pose axis is nearly opposite an arm
    /// raised overhead.
    /// </summary>
    private static float Roll(Skeleton3D skeleton, Limb limb)
    {
        Transform3D rootRest = skeleton.GetBoneGlobalRest(limb.Root);
        Vector3 jointRest = skeleton.GetBoneGlobalRest(limb.Joint).Origin;
        Vector3 endRest = skeleton.GetBoneGlobalRest(limb.End).Origin;
        Vector3 axis = (endRest - rootRest.Origin).Normalized();
        Vector3 bend = jointRest - rootRest.Origin;
        bend = (bend - axis * bend.Dot(axis)).Normalized();
        if (!limb.Knee)
        {
            var reference = new Vector3(0.92f * limb.Side, 0, 0.39f).Normalized();
            bend = new Quaternion(axis, reference) * bend;
            axis = reference;
        }

        Basis turn = skeleton.GetBoneGlobalPose(limb.Frame).Basis.Orthonormalized() *
            skeleton.GetBoneGlobalRest(limb.Frame).Basis.Orthonormalized().Inverse();
        Vector3 direction = (skeleton.GetBoneGlobalPose(limb.End).Origin -
            skeleton.GetBoneGlobalPose(limb.Root).Origin).Normalized();
        Vector3 neutral = turn * (new Quaternion(axis, (turn.Inverse() * direction).Normalized()) * bend);
        Vector3 restHinge = (jointRest - rootRest.Origin).Cross(endRest - jointRest).Normalized();
        Vector3 hinge = skeleton.GetBoneGlobalPose(limb.Root).Basis * (rootRest.Basis.Inverse() * restHinge);
        return SignedAngle(neutral, direction.Cross(hinge.Normalized()), direction);
    }

    private static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis)
    {
        from -= axis * from.Dot(axis);
        to -= axis * to.Dot(axis);
        return from.LengthSquared() < 1e-10f || to.LengthSquared() < 1e-10f
            ? 0f
            : Mathf.RadToDeg(MathF.Atan2(axis.Dot(from.Cross(to)), from.Dot(to)));
    }

    /// <summary>
    /// Drives every limb from the rest pose to reachable targets with poles on all six axes, then a twisted throwing
    /// forearm to a new target with a pole that moves its bend plane.
    /// </summary>
    private static int CheckSolver(Skeleton3D skeleton, AnimationPlayer player, Limb[] limbs)
    {
        Vector3[] poles = [Vector3.Left, Vector3.Right, Vector3.Up, Vector3.Down, Vector3.Forward, Vector3.Back];
        int solves = 0;
        foreach (Limb limb in limbs)
        {
            float outward = limb.Name.EndsWith(".L", StringComparison.Ordinal) ? 1f : -1f;
            Vector3[] reaches = limb.Knee
                ? [new(0, -0.80f, 0.12f), new(0, -0.45f, 0.55f), new(0.05f * outward, -0.62f, -0.40f)]
                : [new(0.05f * outward, -0.10f, 0.40f), new(0.12f * outward, 0.42f, 0.05f), new(0.45f * outward, 0, 0),
                    new(-0.20f * outward, -0.12f, 0.30f), new(0.05f * outward, -0.30f, 0.15f)];
            var pose = new TwoBonePose(skeleton, limb.Root, limb.Joint, limb.End);
            foreach (Vector3 reach in reaches)
            {
                foreach (Vector3 pole in poles)
                {
                    skeleton.ResetBonePoses();
                    Vector3 target = skeleton.GetBoneGlobalPose(limb.Root).Origin + reach;
                    pose.Solve(skeleton, skeleton.GetBoneGlobalPose(limb.End), target, preserveEndOrientation: false,
                        pole);
                    RequireSolved(skeleton, limb, target, $"{limb.Name} reach {reach} pole {pole}", twist: 0);
                    solves++;
                }
            }
        }

        // An animated forearm twist survives a pole that moves the bend plane.
        string throwClip = player.GetAnimationList().First(name => name.EndsWith("Throw", StringComparison.Ordinal));
        Animation animation = player.GetAnimation(throwClip);
        foreach (Limb limb in limbs.Where(limb => !limb.Knee))
        {
            Pose(skeleton, animation, (float)animation.Length * 0.4f);
            float twist = Measure(skeleton, limb).Twist;
            Transform3D shoulder = skeleton.GetBoneGlobalPose(limb.Root);
            Vector3 target = shoulder.Origin + new Vector3(0, 0.05f, 0.42f);
            new TwoBonePose(skeleton, limb.Root, limb.Joint, limb.End).Solve(skeleton,
                skeleton.GetBoneGlobalPose(limb.End), target, preserveEndOrientation: false, Vector3.Down);
            RequireSolved(skeleton, limb, target, $"{limb.Name} from {throwClip}", twist);
            solves++;
        }

        return solves;
    }

    /// <summary>Mean cost of one pole-driven solve, including the skeleton's pose refresh, in microseconds.</summary>
    private static double TimeSolve(Skeleton3D skeleton, Limb[] limbs)
    {
        const int Rounds = 2000;
        skeleton.ResetBonePoses();
        TwoBonePose[] poses = [.. limbs.Select(limb => new TwoBonePose(skeleton, limb.Root, limb.Joint, limb.End))];
        Vector3[] targets = [.. limbs.Select(limb => skeleton.GetBoneGlobalPose(limb.Root).Origin +
            (limb.Knee ? new Vector3(0, -0.8f, 0.12f) : new Vector3(0.05f * limb.Side, -0.1f, 0.4f)))];
        var watch = Stopwatch.StartNew();
        for (int round = 0; round < Rounds; round++)
        {
            for (int index = 0; index < limbs.Length; index++)
            {
                poses[index].Solve(skeleton, skeleton.GetBoneGlobalPose(limbs[index].End), targets[index],
                    preserveEndOrientation: false, round % 2 == 0 ? Vector3.Forward : Vector3.Down);
            }
        }

        return watch.Elapsed.TotalMicroseconds / (Rounds * limbs.Length);
    }

    private static void RequireSolved(Skeleton3D skeleton, Limb limb, Vector3 target, string what, float twist)
    {
        (float flex, float side, float solvedTwist) = Measure(skeleton, limb);
        float miss = skeleton.GetBoneGlobalPose(limb.End).Origin.DistanceTo(target);
        Require(miss < 0.002f, $"{what} misses its target by {miss:F4} m.");
        Require(flex > -0.5f, $"{what} bends backward ({flex:F1} degrees).");
        Require(MathF.Abs(side) < 0.5f, $"{what} leaves its hinge plane by {side:F1} degrees.");
        Require(MathF.Abs(Mathf.Wrap(solvedTwist - twist, -180f, 180f)) < 0.5f,
            $"{what} changes the lower bone's twist from {twist:F1} to {solvedTwist:F1} degrees.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.CompilerServices;
using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Presentation-only, phase-locked blend of the forward gait loops (Walk, Jog, Run, Sprint).
/// Every loop starts with the left foot at touchdown, so sampling all of them at one normalized phase keeps
/// the feet in step while stride length and cadence change smoothly with ground speed. The modifier also
/// turns the hips and legs toward the actual travel direction when it differs from the facing ("orientation
/// warping"), keeping the shoulders on the facing so cleats do not skate sideways through a turn.
/// It runs first in the modifier stack and never writes simulation state or the actor root.
/// </summary>
internal sealed partial class GaitBlendModifier : SkeletonModifier3D
{
    public static readonly string[] ForwardGaits = ["Walk", "Jog", "Run", "Sprint"];
    private const int SamplesPerCycle = 96;
    private const float MaximumWarpRadians = 1.2f;
    private const float ChestKeepsFacing = 0.62f;
    private const float MaximumChestTwistRadians = 0.46f;
    // Crossing over he keeps looking at the play; through a turn the shoulders come round with the hips.
    private const float CrossoverChestTwistRadians = 0.80f;
    private static readonly ConditionalWeakTable<Animation, Cycle> Cycles = new();

    private AnimationPlayer _player = null!;
    private Node3D _model = null!;
    private readonly Cycle?[] _cycles = new Cycle?[ForwardGaits.Length];
    private readonly float[] _weights = new float[ForwardGaits.Length];
    private int[] _bones = [];
    private int _pelvis;
    private int _chest;
    private float _phase;
    private float _cadence;
    private bool _phaseFromPlayer;
    private float _targetInfluence;
    private float _weight;
    private float _fadeSeconds = 0.15f;
    private float _targetWarp;
    private float _targetTwist = MaximumChestTwistRadians;
    private float _twist = MaximumChestTwistRadians;
    private float _warp;
    private Basis _legLean = Basis.Identity;

    /// <summary>Cyclic gait poses sampled once per clip and shared by every actor that plays it.</summary>
    private sealed class Cycle
    {
        public required string[] BoneNames { get; init; }
        public required Quaternion[][] Rotations { get; init; }
        public required Vector3[]?[] Positions { get; init; }
    }

    public float WarpRadians => _warp;

    public static GaitBlendModifier? Attach(Node3D model, AnimationPlayer player,
        IReadOnlyDictionary<string, StringName> clips)
    {
        if (model.FindChildren("*", "Skeleton3D", owned: false).FirstOrDefault() is not Skeleton3D skeleton)
        {
            return null;
        }

        int pelvis = skeleton.FindBone("Pelvis");
        int chest = skeleton.FindBone("Chest");
        if (pelvis < 0 || chest < 0)
        {
            return null;
        }

        var modifier = new GaitBlendModifier
        {
            Name = "GaitBlend",
            Active = true,
            _player = player,
            _model = model,
            _pelvis = pelvis,
            _chest = chest
        };
        for (int i = 0; i < ForwardGaits.Length; i++)
        {
            if (!clips.TryGetValue(ForwardGaits[i], out StringName? name) || !player.HasAnimation(name))
            {
                modifier.Free();
                return null;
            }

            modifier._cycles[i] = Cycles.GetValue(player.GetAnimation(name), Bake);
        }

        string[] names = modifier._cycles[0]!.BoneNames;
        if (modifier._cycles.Any(cycle => !cycle!.BoneNames.SequenceEqual(names)))
        {
            modifier.Free();
            return null;
        }

        modifier._bones = [.. names.Select(skeleton.FindBone)];
        skeleton.AddChild(modifier);
        // Run first so body polish, foot planting and hand alignment refine the blended gait.
        skeleton.MoveChild(modifier, 0);
        return modifier;
    }

    /// <summary>
    /// Fills blend weights over <see cref="ForwardGaits"/> for a ground speed and returns the stride cadence in
    /// cycles per second. Cadence is interpolated linearly between the authored gaits; the weights then mix the
    /// authored strides to exactly the length that covers the ground speed at that cadence, so planted feet
    /// keep pace with the ground and cadence never jumps or falls as speed rises.
    /// </summary>
    public static float Blend(float speed, ReadOnlySpan<float> nominalSpeeds, ReadOnlySpan<float> strides,
        Span<float> weights)
    {
        weights.Clear();
        int last = nominalSpeeds.Length - 1;
        if (speed <= nominalSpeeds[0] || speed >= nominalSpeeds[last])
        {
            int only = speed <= nominalSpeeds[0] ? 0 : last;
            weights[only] = 1;
            return speed / strides[only];
        }

        int low = 0;
        while (speed >= nominalSpeeds[low + 1])
        {
            low++;
        }

        int high = low + 1;
        float t = (speed - nominalSpeeds[low]) / (nominalSpeeds[high] - nominalSpeeds[low]);
        float cadence = Mathf.Lerp(nominalSpeeds[low] / strides[low], nominalSpeeds[high] / strides[high], t);
        float mix = Mathf.Clamp((speed / cadence - strides[low]) / (strides[high] - strides[low]), 0, 1);
        weights[low] = 1 - mix;
        weights[high] = mix;
        return cadence;
    }

    /// <summary>Sets the blend, the stride cadence in cycles per second and whether the gait loop is playing.</summary>
    public void SetBlend(ReadOnlySpan<float> weights, float cadence, bool forward, float fadeSeconds)
    {
        weights.CopyTo(_weights);
        _cadence = float.IsFinite(cadence) ? MathF.Max(0, cadence) : 0;
        _targetInfluence = forward ? 1 : 0;
        _fadeSeconds = MathF.Max(0.01f, fadeSeconds);
        _phaseFromPlayer = forward;
    }

    /// <summary>Angle from facing to travel, positive toward model-left; the legs follow it within limits.</summary>
    /// <param name="holdsFacing">0..1: he means to keep facing where he does while he runs across.</param>
    public void SetTravelOffset(float radians, float holdsFacing = 0f)
    {
        _targetWarp = float.IsFinite(radians) ? Mathf.Clamp(radians, -MaximumWarpRadians, MaximumWarpRadians) : 0;
        _targetTwist = Mathf.Lerp(MaximumChestTwistRadians, CrossoverChestTwistRadians, Mathf.Clamp(holdsFacing, 0f, 1f));
    }

    /// <summary>
    /// Model-space rotation that undoes the cosmetic body lean (applied to the whole model about its ground origin).
    /// The legs take it so they stay upright under the hips; the chest keeps the lean.
    /// </summary>
    public void SetLegLean(Basis unlean) => _legLean = unlean.Orthonormalized();

    /// <summary>Copies another modifier's blend, phase and fade state onto this identical rig.</summary>
    public void ContinueFrom(GaitBlendModifier previous)
    {
        previous._weights.CopyTo(_weights, 0);
        _phase = previous._phase;
        _cadence = previous._cadence;
        _phaseFromPlayer = previous._phaseFromPlayer;
        _targetInfluence = previous._targetInfluence;
        _fadeSeconds = previous._fadeSeconds;
        _targetWarp = previous._targetWarp;
        _warp = previous._warp;
        _legLean = previous._legLean;
        _weight = previous._weight;
    }

    public void Release(bool immediate)
    {
        _targetInfluence = 0;
        _targetWarp = 0;
        _phaseFromPlayer = false;
        if (immediate)
        {
            _weight = 0;
            _warp = 0;
        }
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        float dt = (float)Math.Clamp(delta, 0.0, 0.1);
        float step = dt / _fadeSeconds;
        // The fade is applied here: a skeleton does not see an influence that changes while its modifier runs, and drew
        // the whole gait on the first frame out of a stance.
        _weight = Mathf.MoveToward(_weight, _targetInfluence, step);
        _warp = Mathf.Lerp(_warp, _targetWarp, 1 - Mathf.Exp(-9f * dt));
        _twist = Mathf.Lerp(_twist, _targetTwist, 1 - Mathf.Exp(-7f * dt));
        if (_weight <= 0.0001f || !_player.Active || GetSkeleton() is not { } skeleton)
        {
            return;
        }

        if (_phaseFromPlayer && _player.IsPlaying() && _player.CurrentAnimationLength > 0)
        {
            _phase = (float)(_player.CurrentAnimationPosition / _player.CurrentAnimationLength);
        }
        else
        {
            // Keep stepping in time while a contact or stance clip takes over the body.
            _phase = (_phase + _cadence * dt) % 1f;
        }

        float sample = _phase * SamplesPerCycle;
        int index = (int)sample % SamplesPerCycle;
        int next = (index + 1) % SamplesPerCycle;
        float fraction = sample - MathF.Floor(sample);
        float shown = Mathf.SmoothStep(0f, 1f, _weight);
        for (int track = 0; track < _bones.Length; track++)
        {
            int bone = _bones[track];
            if (bone < 0)
            {
                continue;
            }

            Quaternion? rotation = null;
            Vector3? position = null;
            for (int gait = 0; gait < _cycles.Length; gait++)
            {
                float weight = _weights[gait];
                if (weight <= 0.0001f)
                {
                    continue;
                }

                Cycle cycle = _cycles[gait]!;
                Quaternion q = cycle.Rotations[track][index].Slerp(cycle.Rotations[track][next], fraction);
                if (rotation is not { } sum)
                {
                    rotation = q * weight;
                }
                else
                {
                    rotation = sum + (sum.Dot(q) < 0 ? -q : q) * weight;
                }

                if (cycle.Positions[track] is { } positions)
                {
                    position = (position ?? Vector3.Zero) +
                        positions[index].Lerp(positions[next], fraction) * weight;
                }
            }

            if (rotation is { } blended && blended.LengthSquared() > 0.000001f)
            {
                skeleton.SetBonePoseRotation(bone, shown >= 1f ? blended.Normalized()
                    : skeleton.GetBonePoseRotation(bone).Slerp(blended.Normalized(), shown));
            }

            if (position is { } offset)
            {
                skeleton.SetBonePosePosition(bone, shown >= 1f ? offset : skeleton.GetBonePosePosition(bone).Lerp(offset, shown));
            }
        }

        ApplyWarp(skeleton, _warp * shown);
        UnleanLegs(skeleton, shown >= 1f ? _legLean : Basis.Identity.Slerp(_legLean, shown));
    }

    private void UnleanLegs(Skeleton3D skeleton, Basis legLean)
    {
        if (legLean.IsEqualApprox(Basis.Identity))
        {
            return;
        }

        // Model space to skeleton space; the lean pivots about the model origin on the ground.
        Transform3D toSkeleton = (_model.GlobalTransform.AffineInverse() * skeleton.GlobalTransform).AffineInverse();
        Basis axes = toSkeleton.Basis.Orthonormalized();
        Basis unlean = axes * legLean * axes.Inverse();
        Vector3 ground = toSkeleton.Origin;
        Transform3D chest = skeleton.GetBoneGlobalPose(_chest);
        Transform3D pelvis = skeleton.GetBoneGlobalPose(_pelvis);
        int parent = skeleton.GetBoneParent(_pelvis);
        Transform3D parentPose = parent >= 0 ? skeleton.GetBoneGlobalPose(parent) : Transform3D.Identity;
        Transform3D local = parentPose.AffineInverse() *
            new Transform3D(unlean * pelvis.Basis, ground + unlean * (pelvis.Origin - ground));
        skeleton.SetBonePosePosition(_pelvis, local.Origin);
        skeleton.SetBonePoseRotation(_pelvis, local.Basis.GetRotationQuaternion());
        // Give the lean back to the torso above the waist.
        Basis waist = skeleton.GetBoneGlobalPose(_pelvis).Basis;
        skeleton.SetBonePoseRotation(_chest, (waist.Inverse() * chest.Basis).GetRotationQuaternion());
    }

    private void ApplyWarp(Skeleton3D skeleton, float warp)
    {
        if (MathF.Abs(warp) < 0.001f)
        {
            return;
        }

        Basis turn = new(Vector3.Up, warp);
        Basis chestBefore = skeleton.GetBoneGlobalPose(_chest).Basis;
        Rotate(skeleton, _pelvis, turn);
        // Counter-turn the chest so the shoulders stay close to the authoritative facing, up to a natural
        // hip-to-shoulder twist; past that the whole body turns toward the travel.
        float twist = MathF.Sign(warp) * MathF.Min(MathF.Abs(warp) * ChestKeepsFacing, _twist);
        Basis chestTarget = new Basis(Vector3.Up, warp - twist) * chestBefore;
        Basis chestParent = skeleton.GetBoneGlobalPose(skeleton.GetBoneParent(_chest)).Basis;
        skeleton.SetBonePoseRotation(_chest, (chestParent.Inverse() * chestTarget).GetRotationQuaternion());
    }

    private static void Rotate(Skeleton3D skeleton, int bone, Basis delta)
    {
        int parent = skeleton.GetBoneParent(bone);
        Basis global = skeleton.GetBoneGlobalPose(bone).Basis;
        Basis parentGlobal = parent >= 0 ? skeleton.GetBoneGlobalPose(parent).Basis : Basis.Identity;
        skeleton.SetBonePoseRotation(bone, (parentGlobal.Inverse() * (delta * global)).GetRotationQuaternion());
    }

    private static Cycle Bake(Animation animation)
    {
        var rotationTracks = new List<(string Bone, int Track)>();
        var positionTracks = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int track = 0; track < animation.GetTrackCount(); track++)
        {
            string bone = animation.TrackGetPath(track).GetConcatenatedSubNames();
            if (bone.Length == 0)
            {
                continue;
            }

            switch (animation.TrackGetType(track))
            {
                case Animation.TrackType.Rotation3D:
                    rotationTracks.Add((bone, track));
                    break;
                case Animation.TrackType.Position3D:
                    positionTracks[bone] = track;
                    break;
            }
        }

        rotationTracks.Sort((a, b) => string.CompareOrdinal(a.Bone, b.Bone));
        float length = (float)animation.Length;
        var rotations = new Quaternion[rotationTracks.Count][];
        var positions = new Vector3[]?[rotationTracks.Count];
        for (int i = 0; i < rotationTracks.Count; i++)
        {
            (string bone, int track) = rotationTracks[i];
            rotations[i] = new Quaternion[SamplesPerCycle];
            bool moves = positionTracks.TryGetValue(bone, out int positionTrack);
            positions[i] = moves ? new Vector3[SamplesPerCycle] : null;
            for (int sample = 0; sample < SamplesPerCycle; sample++)
            {
                double time = length * sample / SamplesPerCycle;
                Quaternion q = animation.RotationTrackInterpolate(track, time).Normalized();
                // Keep neighbouring samples in one hemisphere so interpolation takes the short way.
                if (sample > 0 && rotations[i][sample - 1].Dot(q) < 0)
                {
                    q = -q;
                }

                rotations[i][sample] = q;
                if (moves)
                {
                    positions[i]![sample] = animation.PositionTrackInterpolate(positionTrack, time);
                }
            }
        }

        return new Cycle
        {
            BoneNames = [.. rotationTracks.Select(entry => entry.Bone)],
            Rotations = rotations,
            Positions = positions
        };
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.CompilerServices;
using Godot;

namespace OpenGridiron.Client;

/// <summary>How much of a layered clip each part of the body takes, 0..1.</summary>
internal readonly record struct LayerMask(float Hips, float Torso, float Head, float LeftArm, float RightArm)
{
    public static readonly LayerMask Upper = new(1f, 1f, 1f, 1f, 1f);
    public static readonly LayerMask Arms = new(0f, 0.35f, 0.5f, 1f, 1f);

    public LayerMask WithoutArm(bool left) => left ? this with { LeftArm = 0f } : this with { RightArm = 0f };
}

/// <summary>
/// Plays a clip's hips, back, head and arms over whatever the legs are already doing, so a runner reaches, fights with
/// his hands or lowers a shoulder without breaking stride. The hips move and the knees give under them; the feet stay
/// where the stride put them. Runs right after the gait blend, before polish, foot planting and hands.
/// </summary>
internal sealed partial class ActionLayerModifier : SkeletonModifier3D
{
    private const float SamplesPerSecond = 60f;
    // Where the hips stand in the default athletic pose; a clip's own hips are measured from here.
    private static readonly string[] Bones =
        ["Pelvis", "Chest", "Head", "UpperArm.L", "Forearm.L", "HandSocket.L", "UpperArm.R", "Forearm.R", "HandSocket.R"];
    private static readonly ConditionalWeakTable<Animation, Track> Tracks = new();

    private Skeleton3D _skeleton = null!;
    private AnimationPlayer _player = null!;
    private readonly int[] _bones = new int[Bones.Length];
    private int _pelvisParent;
    private TwoBonePose _left;
    private TwoBonePose _right;
    private Track? _track;
    private float _time;
    private float _speed = 1f;
    private float _in = 0.1f;
    private float _out = 0.16f;
    private float _end;
    private float _weight;
    private bool _loop;
    private bool _stride;
    private bool _leaving;
    private LayerMask _mask;
    private readonly Quaternion[] _from = new Quaternion[Bones.Length];
    private Vector3 _fromHips;
    private float _carry;
    private float _carrySeconds;

    /// <summary>One clip sampled once and shared by every player: hips and chest and head in skeleton space, arms local.</summary>
    private sealed class Track
    {
        public required Quaternion[][] Rotations;
        public required Vector3[] Hips;
        public required float Length;

        public (int Index, int Next, float Mix) At(float seconds)
        {
            float at = Mathf.Clamp(seconds, 0f, Length) * SamplesPerSecond;
            int index = Math.Min((int)at, Hips.Length - 1);
            return (index, Math.Min(index + 1, Hips.Length - 1), at - index);
        }
    }

    public string? Playing { get; private set; }

    public float Time => _time;

    public float Weight => _weight;

    public static ActionLayerModifier? Attach(Node3D model, AnimationPlayer player)
    {
        if (model.FindChildren("*", "Skeleton3D", owned: false).FirstOrDefault() is not Skeleton3D skeleton ||
            Bones.Concat(["Thigh.L", "Shin.L", "Foot.L", "Thigh.R", "Shin.R", "Foot.R"]).Any(bone => skeleton.FindBone(bone) < 0))
        {
            return null;
        }

        var layer = new ActionLayerModifier
        {
            Name = "ActionLayer",
            Active = false,
            _skeleton = skeleton,
            _player = player,
            _pelvisParent = skeleton.GetBoneParent(skeleton.FindBone("Pelvis")),
            _left = new TwoBonePose(skeleton, skeleton.FindBone("Thigh.L"), skeleton.FindBone("Shin.L"), skeleton.FindBone("Foot.L")),
            _right = new TwoBonePose(skeleton, skeleton.FindBone("Thigh.R"), skeleton.FindBone("Shin.R"), skeleton.FindBone("Foot.R"))
        };
        for (int i = 0; i < Bones.Length; i++)
        {
            layer._bones[i] = skeleton.FindBone(Bones[i]);
        }

        skeleton.AddChild(layer);
        skeleton.MoveChild(layer, skeleton.GetChildren().OfType<GaitBlendModifier>().Any() ? 1 : 0);
        return layer;
    }

    /// <param name="end">Clip time at which it starts to leave; the whole clip by default.</param>
    /// <param name="stride">A loop that keeps the phase of the gait under it instead of its own time.</param>
    public void Play(string clip, Animation animation, LayerMask mask, float seekSeconds = 0f, float blendIn = 0.1f,
        float blendOut = 0.16f, float speed = 1f, float? end = null, bool stride = false)
    {
        Track track = Tracks.GetValue(animation, Bake);
        if (_track is not null && _weight > 0.02f)
        {
            // Out of one action into the next from the pose it is in, not from its start.
            Sample(_track, _time, _from, out _fromHips);
            _carry = 1f;
            _carrySeconds = MathF.Max(0.05f, blendIn);
        }

        _track = track;
        _mask = mask;
        _time = seekSeconds;
        _speed = float.IsFinite(speed) && speed > 0f ? speed : 1f;
        _in = MathF.Max(0.01f, blendIn);
        _out = MathF.Max(0.01f, blendOut);
        _stride = stride;
        _loop = animation.LoopMode != Animation.LoopModeEnum.None;
        _end = MathF.Min(end ?? track.Length, track.Length);
        _leaving = false;
        Playing = clip;
        Active = true;
        ClipTelemetry.Started(clip);
    }

    public void SetSpeed(float speed) => _speed = float.IsFinite(speed) && speed > 0f ? speed : _speed;

    /// <summary>What the clip has been leading up to is here: gets to it within a few frames, from the pose it is in.</summary>
    public void JumpTo(float seconds)
    {
        if (_track is { } track && _time < seconds - 0.04f)
        {
            Sample(track, _time, _from, out _fromHips);
            (_carry, _carrySeconds, _time) = (1f, 0.06f, seconds);
        }
    }

    /// <summary>Eases the action away and leaves the legs' own clip.</summary>
    public void Stop(float seconds = 0.14f)
    {
        if (!_leaving)
        {
            _leaving = true;
            _out = MathF.Max(0.01f, seconds);
        }
    }

    public void Clear()
    {
        _weight = 0f;
        _carry = 0f;
        _track = null;
        Playing = null;
        Active = false;
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        if (_track is not { } track || !_player.Active || !IsVisibleInTree())
        {
            return;
        }

        float dt = (float)Math.Clamp(delta, 0.0, 0.1);
        _time += dt * _speed;
        if (_stride && _player.IsPlaying())
        {
            // Written as one cycle of the gait: each arm stays with the leg across from it.
            _time = (float)(_player.CurrentAnimationPosition / Math.Max(_player.CurrentAnimationLength, 0.01)) % 1f * track.Length;
        }
        else if (_loop && _time >= track.Length)
        {
            _time -= track.Length;
        }

        // Hurried to meet a man it may slow down again, so a fast clock does not make it leave sooner.
        _leaving |= !_loop && _time >= _end - _out * MathF.Min(_speed, 1f);
        _weight = Mathf.MoveToward(_weight, _leaving ? 0f : 1f, dt / (_leaving ? _out : _in));
        _carry = MathF.Max(0f, _carry - dt / MathF.Max(0.01f, _carrySeconds));
        if (_leaving && _weight <= 0f)
        {
            Clear();
            return;
        }

        Span<Quaternion> pose = stackalloc Quaternion[Bones.Length];
        Sample(track, _time, pose, out Vector3 hips);
        if (_carry > 0f)
        {
            float old = Mathf.SmoothStep(0f, 1f, _carry);
            for (int i = 0; i < pose.Length; i++)
            {
                pose[i] = pose[i].Slerp(_from[i], old);
            }

            hips = hips.Lerp(_fromHips, old);
        }

        Apply(pose, hips, Mathf.SmoothStep(0f, 1f, _weight));
    }

    private void Apply(ReadOnlySpan<Quaternion> pose, Vector3 hips, float weight)
    {
        Transform3D footL = _skeleton.GetBoneGlobalPose(_left.End);
        Transform3D footR = _skeleton.GetBoneGlobalPose(_right.End);
        Quaternion chest = _skeleton.GetBoneGlobalPose(_bones[1]).Basis.GetRotationQuaternion();
        Quaternion head = _skeleton.GetBoneGlobalPose(_bones[2]).Basis.GetRotationQuaternion();
        float hipWeight = weight * _mask.Hips;
        if (hipWeight > 0.001f)
        {
            Transform3D pelvis = _skeleton.GetBoneGlobalPose(_bones[0]);
            Quaternion rest = _skeleton.GetBoneGlobalRest(_bones[0]).Basis.GetRotationQuaternion();
            // The clip's hips are added to the stride's, so the bob and swing of the run stay under the action.
            Quaternion turn = Quaternion.Identity.Slerp(pose[0] * rest.Inverse(), hipWeight * 0.75f);
            Transform3D parent = _skeleton.GetBoneGlobalPose(_pelvisParent);
            Vector3 moved = hips * hipWeight;
            _skeleton.SetBonePosePosition(_bones[0], parent.AffineInverse() * (pelvis.Origin + moved));
            _skeleton.SetBonePoseRotation(_bones[0],
                (parent.Basis.GetRotationQuaternion().Inverse() * (turn * pelvis.Basis.GetRotationQuaternion())).Normalized());
            _left.Solve(_skeleton, _skeleton.GetBoneGlobalPose(_left.End) with { Basis = footL.Basis }, footL.Origin + moved * Airborne(footL.Origin.Y),
                preserveEndOrientation: true);
            _right.Solve(_skeleton, _skeleton.GetBoneGlobalPose(_right.End) with { Basis = footR.Basis }, footR.Origin + moved * Airborne(footR.Origin.Y),
                preserveEndOrientation: true);
        }

        SetGlobal(_bones[1], chest.Slerp(pose[1], weight * _mask.Torso));
        SetGlobal(_bones[2], head.Slerp(pose[2], weight * _mask.Head));
        for (int i = 3; i < Bones.Length; i++)
        {
            float arm = weight * (i < 6 ? _mask.LeftArm : _mask.RightArm);
            if (arm > 0.001f)
            {
                _skeleton.SetBonePoseRotation(_bones[i], _skeleton.GetBonePoseRotation(_bones[i]).Slerp(pose[i], arm));
            }
        }
    }

    /// <summary>
    /// How much a foot goes with the hips when they sink or shift: not at all with its weight on the turf, all the way
    /// once it swings. Left where it was, it would pull the thigh up level behind him.
    /// </summary>
    internal static float Airborne(float ankleHeight) => Mathf.SmoothStep(0.17f, 0.36f, ankleHeight);

    private void SetGlobal(int bone, Quaternion rotation)
    {
        Quaternion parent = _skeleton.GetBoneGlobalPose(_skeleton.GetBoneParent(bone)).Basis.GetRotationQuaternion();
        _skeleton.SetBonePoseRotation(bone, (parent.Inverse() * rotation).Normalized());
    }

    private static void Sample(Track track, float seconds, Span<Quaternion> pose, out Vector3 hips)
    {
        (int index, int next, float mix) = track.At(seconds);
        for (int i = 0; i < pose.Length; i++)
        {
            pose[i] = track.Rotations[i][index].Slerp(track.Rotations[i][next], mix);
        }

        hips = track.Hips[index].Lerp(track.Hips[next], mix);
    }

    private static Track Bake(Animation animation)
    {
        float length = (float)animation.Length;
        int count = Math.Max(2, (int)MathF.Round(length * SamplesPerSecond) + 1);
        var rotations = new Quaternion[Bones.Length][];
        var hips = new Vector3[count];
        for (int bone = 0; bone < Bones.Length; bone++)
        {
            rotations[bone] = new Quaternion[count];
            Array.Fill(rotations[bone], Quaternion.Identity);
        }

        for (int track = 0; track < animation.GetTrackCount(); track++)
        {
            int bone = Array.IndexOf(Bones, animation.TrackGetPath(track).GetConcatenatedSubNames());
            if (bone < 0)
            {
                continue;
            }

            Animation.TrackType type = animation.TrackGetType(track);
            for (int i = 0; i < count; i++)
            {
                double at = Math.Min(length, i / SamplesPerSecond);
                if (type == Animation.TrackType.Rotation3D)
                {
                    Quaternion q = animation.RotationTrackInterpolate(track, at).Normalized();
                    rotations[bone][i] = i > 0 && rotations[bone][i - 1].Dot(q) < 0f ? -q : q;
                }
                else if (type == Animation.TrackType.Position3D && bone == 0)
                {
                    hips[i] = animation.PositionTrackInterpolate(track, at) - StandingHips;
                }
            }
        }

        // Head and chest hang off the hips; keep them where the clip faces them whatever the stride does below.
        for (int i = 0; i < count; i++)
        {
            rotations[1][i] = (rotations[0][i] * rotations[1][i]).Normalized();
            rotations[2][i] = (rotations[1][i] * rotations[2][i]).Normalized();
        }

        return new Track { Rotations = rotations, Hips = hips, Length = length };
    }

    // Pelvis rest height less the default pose's 107 mm of athletic flex (content/assets/source/m3/poses.py).
    private static readonly Vector3 StandingHips = new(0.012f, 1.021f - 0.107f, 0f);
}

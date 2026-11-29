// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>Stabilizes planted cleats after the gait mixer has evaluated the pose.</summary>
internal sealed partial class FootPlantModifier : SkeletonModifier3D
{
    private const float MaximumCorrectionMeters = 0.15f;
    private const float EdgePhase = 0.055f;
    private const float TransitionBlendDurationSeconds = 0.12f;
    private AnimationPlayer _player = null!;
    private Node3D _playerRoot = null!;
    private Leg _left;
    private Leg _right;
    private float _stanceFraction;
    private float _yawRate;
    private float _transitionElapsed = TransitionBlendDurationSeconds;

    private struct Leg(Skeleton3D skeleton, int thigh, int shin, int foot)
    {
        public readonly TwoBonePose Chain = new(skeleton, thigh, shin, foot);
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
            "Walk" => 0.58f,
            "Jog" => 0.36f,
            "Run" => 0.28f,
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

    /// <summary>Stance share of the phase-locked forward gait blend.</summary>
    public void SetStanceFraction(float stanceFraction)
    {
        if (float.IsFinite(stanceFraction) && stanceFraction > 0)
        {
            _stanceFraction = Mathf.Clamp(stanceFraction, 0.1f, 0.7f);
            Active = true;
        }
    }

    public void SetMotion(float yawRateRadiansPerSecond) =>
        _yawRate = float.IsFinite(yawRateRadiansPerSecond) ? MathF.Abs(yawRateRadiansPerSecond) : 0f;

    public void NotifyGaitTransition(string? from, string to, bool snap)
    {
        if (snap)
        {
            _transitionElapsed = TransitionBlendDurationSeconds;
            ResetAnchors();
            return;
        }

        if (from is not null && from != to && from != "Idle" && to != "Idle")
        {
            // Ease horizontal lock briefly across gait crossfades so cuts do not pop or drag planted feet.
            _transitionElapsed = 0f;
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

        float dt = (float)Math.Clamp(delta, 0.0, 0.1);
        if (_transitionElapsed < TransitionBlendDurationSeconds)
        {
            _transitionElapsed = MathF.Min(TransitionBlendDurationSeconds, _transitionElapsed + dt);
        }

        float transitionBlend = Mathf.SmoothStep(0f, TransitionBlendDurationSeconds, _transitionElapsed);
        // Relax horizontal foot pinning during sharp pivots/cuts while keeping vertical floor contact intact.
        float turnBlend = 1f - Mathf.SmoothStep(3.2f, 7.5f, _yawRate);
        float horizontalWeight = transitionBlend * turnBlend;

        float phase = (float)(_player.CurrentAnimationPosition / _player.CurrentAnimationLength);
        Transform3D world = skeleton.GlobalTransform;
        Transform3D local = world.AffineInverse();
        float floor = _playerRoot.GlobalPosition.Y;
        Plant(skeleton, world, local, floor, horizontalWeight, dt, ref _left, phase % 1f);
        Plant(skeleton, world, local, floor, horizontalWeight, dt, ref _right, (phase + 0.5f) % 1f);
    }

    private void Plant(Skeleton3D skeleton, Transform3D world, Transform3D local, float floor,
        float horizontalWeight, float dt, ref Leg leg, float phase)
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

        Transform3D animatedFoot = skeleton.GetBoneGlobalPose(leg.Chain.End);
        Transform3D worldFoot = world * animatedFoot;
        Vector3 ankle = worldFoot.Origin;
        if (leg.Anchor is not { } anchor)
        {
            anchor = ankle;
            leg.Anchor = anchor;
        }
        else
        {
            float horizSq = (anchor.X - ankle.X) * (anchor.X - ankle.X) +
                            (anchor.Z - ankle.Z) * (anchor.Z - ankle.Z);
            if (horizSq > 0.36f)
            {
                anchor = ankle;
                leg.Anchor = anchor;
            }
            else if (horizSq > 0.0324f || horizontalWeight < 0.7f)
            {
                // Softly yield the anchor on large drift or sharp cuts instead of snapping later.
                float relax = 1f - Mathf.Exp(-14f * MathF.Max(dt, 0.016f));
                anchor = anchor.Lerp(ankle, relax * (1f - horizontalWeight * 0.65f));
                leg.Anchor = anchor;
            }
        }

        // Approximate the sole with the heel and forefoot studs in the reference rig's rest space.
        Basis sole = worldFoot.Basis * leg.RestFoot;
        float heel = (sole * new Vector3(0, -0.110f, -0.012f)).Y;
        float toe = (sole * new Vector3(0, -0.110f, 0.180f)).Y;
        Vector3 correction = new(
            (anchor.X - ankle.X) * horizontalWeight,
            floor - ankle.Y - Mathf.Min(heel, toe),
            (anchor.Z - ankle.Z) * horizontalWeight);
        float fade = Mathf.SmoothStep(0, EdgePhase, Mathf.Min(phase, _stanceFraction - phase));
        Vector3 offset = correction.LimitLength(MaximumCorrectionMeters) * fade;
        if (offset.LengthSquared() < 0.000001f)
        {
            return;
        }

        leg.Chain.Solve(skeleton, animatedFoot, local * (ankle + offset), preserveEndOrientation: true);
    }
}

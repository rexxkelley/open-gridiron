// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Presentation-only upper-body procedural polish on the shared PracticeHumanoid skeleton.
/// Runs before FootPlantModifier and PlayerHands so feet stay planted and palms stay aligned to the ball/partner.
/// Never writes to simulation state or mutates the authoritative actor root transform.
/// </summary>
internal sealed partial class BodyPolishModifier : SkeletonModifier3D
{
    private const float MaxSpineTwistRadians = 0.28f; // ~16 deg
    private const float MaxHeadYawRadians = 0.60f;    // ~34 deg
    private const float MaxHeadPitchRadians = 0.26f;  // ~15 deg

    private Skeleton3D _skeleton = null!;
    private AnimationPlayer _player = null!;
    private Node3D _actor = null!;
    private int _pelvis;
    private int _pelvisParent;
    private int _chest;
    private int _chestParent;
    private int _head;
    private int _headParent;
    private float _phaseOffset;
    private float _clockSeconds;

    // Motion inputs from committed snapshots.
    private float _speed;
    private float _yawRate;
    private float _lateralShare;
    private float _forwardShare = 1f;
    private string? _clip;

    // Optional world-space focus targets (presentation-only).
    private Vector3? _headLookTarget;
    private float _headLookWeight;
    private Vector3? _upperBodyTarget;
    private float _upperBodyYawLimit;
    private float _upperBodyForwardPitch;
    private float _upperBodyWeight;

    // Smoothly damped runtime state.
    private float _spineYaw;
    private float _spinePitch;
    private float _spineRoll;
    private float _headYaw;
    private float _headPitch;
    private float _idleBreathBlend;
    private float _polishBlend = 1f;

    // Getting ready to be hit, or to hit: hips down, chest over the knees, hands up in front.
    private float _braceTarget;
    private bool _braceHands;
    private float _brace;
    private TwoBonePose? _legL, _legR, _armL, _armR;

    public static float PhaseOffsetFor(int playerId)
    {
        if (playerId <= 0)
        {
            return 0f;
        }

        float raw = (playerId * 0.6180339887f) % 1.0f;
        return raw < 0f ? raw + 1.0f : raw;
    }

    public static BodyPolishModifier? Attach(Node3D model, AnimationPlayer player, int playerId)
    {
        if (model.FindChildren("*", "Skeleton3D", owned: false).FirstOrDefault() is not Skeleton3D skeleton)
        {
            return null;
        }

        int pelvis = skeleton.FindBone("Pelvis");
        int chest = skeleton.FindBone("Chest");
        int head = skeleton.FindBone("Head");
        if (pelvis < 0 || chest < 0 || head < 0)
        {
            return null;
        }

        int pelvisParent = skeleton.GetBoneParent(pelvis);
        int chestParent = skeleton.GetBoneParent(chest);
        int headParent = skeleton.GetBoneParent(head);
        if (pelvisParent < 0 || chestParent < 0 || headParent < 0)
        {
            return null;
        }

        var modifier = new BodyPolishModifier
        {
            Name = "BodyPolish",
            Active = true,
            _skeleton = skeleton,
            _player = player,
            _actor = model.GetParent<Node3D>(),
            _pelvis = pelvis,
            _pelvisParent = pelvisParent,
            _chest = chest,
            _chestParent = chestParent,
            _head = head,
            _headParent = headParent,
            _phaseOffset = PhaseOffsetFor(playerId),
            _clockSeconds = PhaseOffsetFor(playerId) * 11.3f
        };
        modifier._legL = Chain("Thigh.L", "Shin.L", "Foot.L");
        modifier._legR = Chain("Thigh.R", "Shin.R", "Foot.R");
        modifier._armL = Chain("UpperArm.L", "Forearm.L", "HandSocket.L");
        modifier._armR = Chain("UpperArm.R", "Forearm.R", "HandSocket.R");
        skeleton.AddChild(modifier);
        // Run before FootPlantModifier and PlayerHands so downstream IK resolves against our polished torso pose.
        skeleton.MoveChild(modifier, 0);
        return modifier;

        TwoBonePose? Chain(string root, string joint, string end) =>
            (skeleton.FindBone(root), skeleton.FindBone(joint), skeleton.FindBone(end)) is var (a, b, c) &&
            a >= 0 && b >= 0 && c >= 0 ? new TwoBonePose(skeleton, a, b, c) : null;
    }

    /// <summary>
    /// Contact is coming. <paramref name="weight"/> rises to 1 as it arrives; a tackler also brings his hands up, while
    /// a runner's are left to the ball.
    /// </summary>
    public void SetBrace(float weight, bool hands)
    {
        _braceTarget = float.IsFinite(weight) ? Mathf.Clamp(weight, 0f, 1f) : 0f;
        _braceHands = hands;
    }

    internal float Brace => _brace;

    public void UpdateMotion(PracticeMotion motion, string? clip)
    {
        _speed = motion.Speed;
        _yawRate = motion.YawRateRadiansPerSecond;
        _lateralShare = motion.LateralShare;
        _forwardShare = motion.ForwardShare;
        _clip = clip;
    }

    public void SetClip(string? clip) => _clip = clip;

    public void SetHeadLookTarget(Vector3? worldTarget, float weight = 1f)
    {
        _headLookTarget = worldTarget;
        _headLookWeight = worldTarget.HasValue ? Mathf.Clamp(weight, 0f, 1f) : 0f;
    }

    public void SetUpperBodyFocus(Vector3? worldTarget, float yawLimitRadians, float forwardPitchRadians, float weight)
    {
        _upperBodyTarget = worldTarget;
        _upperBodyYawLimit = MathF.Max(0f, yawLimitRadians);
        _upperBodyForwardPitch = forwardPitchRadians;
        _upperBodyWeight = worldTarget.HasValue ? Mathf.Clamp(weight, 0f, 1f) : 0f;
    }

    public void ClearFocus()
    {
        _headLookTarget = null;
        _headLookWeight = 0f;
        _upperBodyTarget = null;
        _upperBodyYawLimit = 0f;
        _upperBodyForwardPitch = 0f;
        _upperBodyWeight = 0f;
        _braceTarget = 0f;
    }

    public void Reset()
    {
        _speed = 0f;
        _yawRate = 0f;
        _lateralShare = 0f;
        _forwardShare = 1f;
        _clip = "Idle";
        _spineYaw = 0f;
        _spinePitch = 0f;
        _spineRoll = 0f;
        _headYaw = 0f;
        _headPitch = 0f;
        _idleBreathBlend = 0f;
        _polishBlend = 1f;
        _brace = 0f;
        _clockSeconds = _phaseOffset * 11.3f;
        ClearFocus();
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        if (!_player.Active || !IsVisibleInTree())
        {
            return;
        }

        float dt = (float)Math.Clamp(delta, 0.0, 0.1);
        _clockSeconds += dt;

        bool suppressed = IsSuppressedClip(_clip);
        float targetPolish = suppressed ? 0f : 1f;
        float smoothFast = dt > 0f ? 1f - Mathf.Exp(-12f * dt) : 1f;
        float smoothMed = dt > 0f ? 1f - Mathf.Exp(-9f * dt) : 1f;
        float smoothSlow = dt > 0f ? 1f - Mathf.Exp(-6f * dt) : 1f;
        _polishBlend = Mathf.Lerp(_polishBlend, targetPolish, smoothFast);
        _brace = Mathf.Lerp(_brace, IsLocomotionClip(_clip) ? _braceTarget : 0f, 1f - Mathf.Exp(-16f * dt));

        if (_polishBlend < 0.005f && _upperBodyWeight < 0.005f)
        {
            _spineYaw = Mathf.Lerp(_spineYaw, 0f, smoothFast);
            _spinePitch = Mathf.Lerp(_spinePitch, 0f, smoothFast);
            _spineRoll = Mathf.Lerp(_spineRoll, 0f, smoothFast);
            _headYaw = Mathf.Lerp(_headYaw, 0f, smoothFast);
            _headPitch = Mathf.Lerp(_headPitch, 0f, smoothFast);
            return;
        }

        // 1. Spine counter-twist / hip-shoulder lead during turns and lateral cuts.
        float locomotionGate = _speed > 0.35f && IsLocomotionClip(_clip) ? Mathf.Clamp((_speed - 0.35f) / 1.5f, 0f, 1f) : 0f;
        float turnLead = Mathf.Clamp(_yawRate * 0.072f, -MaxSpineTwistRadians, MaxSpineTwistRadians) * locomotionGate;
        // Forward gaits turn the hips toward travel in GaitBlendModifier; shuffles twist the chest instead.
        bool forwardGait = LocomotionPlayback.IsForwardGait(_clip);
        float cutTwist = forwardGait ? 0f : Mathf.Clamp(_lateralShare * 0.17f, -0.17f, 0.17f) * locomotionGate;
        float targetSpineYaw = Mathf.Clamp(turnLead + cutTwist, -MaxSpineTwistRadians, MaxSpineTwistRadians);
        float targetSpinePitch = 0f;
        float targetSpineRoll = Mathf.Clamp(-_yawRate * 0.030f, -0.10f, 0.10f) * locomotionGate;

        // 1b. Trench push-pull organic struggle during sustained blocking engagements.
        if (_clip is ContactAnimationPlan.BlockDrive or ContactAnimationPlan.BullRushDrive)
        {
            float surgeA = Mathf.Sin(_clockSeconds * 6.8f + _phaseOffset * Mathf.Tau);
            float surgeB = Mathf.Cos(_clockSeconds * 4.3f + _phaseOffset * Mathf.Tau * 1.9f);
            targetSpinePitch += Mathf.DegToRad(3.6f) * surgeA;
            targetSpineYaw += Mathf.DegToRad(5.5f) * surgeB;
            targetSpineRoll += Mathf.DegToRad(3.2f) * surgeA * surgeB;
        }

        // 2. Optional upper-body focus (handoff pivot/lean or tackle-wrap square-up).
        if (_upperBodyTarget is { } upperTarget && _upperBodyWeight > 0.005f)
        {
            Vector3 localDir = _skeleton.ToLocal(upperTarget) - _skeleton.GetBoneGlobalPose(_chest).Origin;
            float horiz = MathF.Sqrt(localDir.X * localDir.X + localDir.Z * localDir.Z);
            if (horiz > 0.05f)
            {
                float desiredYaw = Mathf.Clamp(Mathf.Atan2(localDir.X, localDir.Z),
                    -_upperBodyYawLimit, _upperBodyYawLimit);
                targetSpineYaw = Mathf.Lerp(targetSpineYaw, desiredYaw, _upperBodyWeight);
                targetSpinePitch = Mathf.Lerp(targetSpinePitch, _upperBodyForwardPitch, _upperBodyWeight);
            }
        }

        targetSpinePitch += Mathf.DegToRad(_braceHands ? 15f : 9f) * _brace;

        // 3. Subtle breathing & athletic weight-shift in idle/stance poses (per-player phase offset).
        bool idleOrStance = _speed < 0.4f && IsIdleOrStanceClip(_clip);
        _idleBreathBlend = Mathf.Lerp(_idleBreathBlend, idleOrStance && !suppressed ? 1f : 0f, smoothSlow);
        float breathPitch = 0f;
        float weightRoll = 0f;
        float pelvisBob = 0f;
        if (_idleBreathBlend > 0.01f)
        {
            float breathWave = Mathf.Sin(_clockSeconds * Mathf.Tau * 0.31f + _phaseOffset * Mathf.Tau);
            float shiftWave = Mathf.Sin(_clockSeconds * Mathf.Tau * 0.21f + _phaseOffset * Mathf.Tau * 1.7f);
            breathPitch = Mathf.DegToRad(1.15f) * breathWave * _idleBreathBlend;
            weightRoll = Mathf.DegToRad(1.05f) * shiftWave * _idleBreathBlend;
            pelvisBob = 0.0035f * breathWave * _idleBreathBlend;
        }

        _spineYaw = Mathf.Lerp(_spineYaw, targetSpineYaw * _polishBlend, smoothMed);
        _spinePitch = Mathf.Lerp(_spinePitch, (targetSpinePitch + breathPitch) * _polishBlend, smoothMed);
        _spineRoll = Mathf.Lerp(_spineRoll, (targetSpineRoll + weightRoll) * _polishBlend, smoothMed);

        // 4. Subtle head look-at toward ball / partner / movement direction.
        float targetHeadYaw = 0f;
        float targetHeadPitch = 0f;
        if (forwardGait && _speed > 0.6f)
        {
            // Look into the turn: the eyes lead toward where the body is going before the shoulders arrive.
            float travel = Mathf.Atan2(_lateralShare, MathF.Max(_forwardShare, 0.05f));
            float lead = Mathf.Clamp(travel * 0.45f + _yawRate * 0.085f, -0.42f, 0.42f);
            targetHeadYaw = lead * locomotionGate * _polishBlend;
        }

        if (_headLookTarget is { } lookPoint && _headLookWeight > 0.005f && !suppressed)
        {
            Vector3 headOrigin = _skeleton.GetBoneGlobalPose(_head).Origin;
            Vector3 localLook = _skeleton.ToLocal(lookPoint) - headOrigin;
            float horiz = MathF.Sqrt(localLook.X * localLook.X + localLook.Z * localLook.Z);
            if (horiz > 0.15f)
            {
                float rawYaw = Mathf.Atan2(localLook.X, localLook.Z);
                // Fade out smoothly if the target is far behind the player so heads never snap across 180 deg.
                float frontFade = 1f - Mathf.SmoothStep(1.25f, 2.05f, MathF.Abs(rawYaw));
                float netYaw = Mathf.Clamp(rawYaw - _spineYaw * 0.65f, -MaxHeadYawRadians, MaxHeadYawRadians);
                float netPitch = Mathf.Clamp(-Mathf.Atan2(localLook.Y, horiz) * 0.7f,
                    -MaxHeadPitchRadians, MaxHeadPitchRadians);
                float w = _headLookWeight * frontFade * _polishBlend;
                targetHeadYaw = Mathf.Lerp(targetHeadYaw, netYaw, w);
                targetHeadPitch = netPitch * w;
            }
        }

        _headYaw = Mathf.Lerp(_headYaw, targetHeadYaw, smoothMed);
        _headPitch = Mathf.Lerp(_headPitch, targetHeadPitch, smoothMed);

        if (_brace > 0.01f)
        {
            SinkHips((_braceHands ? 0.12f : 0.07f) * _brace);
        }

        // Apply subtle pelvis micro-settle for breathing/weight-shift.
        if (MathF.Abs(pelvisBob) > 0.0001f)
        {
            Basis pelvisParent = _skeleton.GetBoneGlobalPose(_pelvisParent).Basis;
            Vector3 localBob = pelvisParent.Inverse() * new Vector3(0f, pelvisBob, 0f);
            _skeleton.SetBonePosePosition(_pelvis, _skeleton.GetBonePosePosition(_pelvis) + localBob);
        }

        // Apply additive skeleton-space rotation to Chest.
        if (MathF.Abs(_spineYaw) > 0.0005f || MathF.Abs(_spinePitch) > 0.0005f || MathF.Abs(_spineRoll) > 0.0005f)
        {
            ApplyAdditiveSkeletonRotation(_chest, _chestParent, _spinePitch, _spineYaw, _spineRoll);
        }

        if (_brace > 0.01f && _braceHands && _armL is { } armL && _armR is { } armR)
        {
            RaiseHand(armL, 1f);
            RaiseHand(armR, -1f);
        }

        // Apply additive skeleton-space rotation to Head.
        if (MathF.Abs(_headYaw) > 0.0005f || MathF.Abs(_headPitch) > 0.0005f)
        {
            ApplyAdditiveSkeletonRotation(_head, _headParent, _headPitch, _headYaw, 0f);
        }
    }

    /// <summary>Lowers the pelvis and bends the knees under it, so the feet stay where the stride put them.</summary>
    private void SinkHips(float meters)
    {
        if (_legL is not { } left || _legR is not { } right)
        {
            return;
        }

        Transform3D footL = _skeleton.GetBoneGlobalPose(left.End);
        Transform3D footR = _skeleton.GetBoneGlobalPose(right.End);
        Basis parent = _skeleton.GetBoneGlobalPose(_pelvisParent).Basis;
        _skeleton.SetBonePosePosition(_pelvis, _skeleton.GetBonePosePosition(_pelvis) +
            parent.Inverse() * new Vector3(0f, -meters, 0f));
        left.Solve(_skeleton, footL, footL.Origin, preserveEndOrientation: true);
        right.Solve(_skeleton, footR, footR.Origin, preserveEndOrientation: true);
    }

    private void RaiseHand(in TwoBonePose arm, float side)
    {
        Transform3D hand = _skeleton.GetBoneGlobalPose(arm.End);
        Transform3D chest = _skeleton.GetBoneGlobalPose(_chest);
        Basis square = chest.Basis * _skeleton.GetBoneGlobalRest(_chest).Basis.Inverse();
        Vector3 ready = chest.Origin + square * new Vector3(0.24f * side, 0.10f, 0.40f);
        arm.Solve(_skeleton, hand, hand.Origin.Lerp(ready, _brace), preserveEndOrientation: false,
            pole: square * new Vector3(0.55f * side, -0.80f, -0.10f));
    }

    private void ApplyAdditiveSkeletonRotation(int bone, int parentBone, float pitchX, float yawY, float rollZ)
    {
        Basis boneGlobal = _skeleton.GetBoneGlobalPose(bone).Basis;
        Basis delta = Basis.FromEuler(new Vector3(pitchX, yawY, rollZ), EulerOrder.Yxz);
        Basis parentGlobal = _skeleton.GetBoneGlobalPose(parentBone).Basis;
        Quaternion local = (parentGlobal.Inverse() * (delta * boneGlobal)).GetRotationQuaternion();
        _skeleton.SetBonePoseRotation(bone, local);
    }

    private static bool IsSuppressedClip(string? clip) => PassAnimationPlan.IsThrow(clip) ||
        ContactAnimationPlan.IsGetUp(clip) || ContactAnimationPlan.IsMiss(clip) || ContactAnimationPlan.IsStumble(clip) ||
        ContactAnimationPlan.IsEscape(clip) || clip is
        ContactAnimationPlan.FallForward or
        ContactAnimationPlan.Grounded or
        ContactAnimationPlan.TackleDive or
        ContactAnimationPlan.CatchElevated or
        ContactAnimationPlan.PassBreakup or
        ContactAnimationPlan.CelebrateScore or
        ContactAnimationPlan.CelebrateTeam or
        ContactAnimationPlan.Dejected or
        ContactAnimationPlan.SnapperStance or
        ContactAnimationPlan.LongSnap or
        ContactAnimationPlan.HolderPlace or
        "CatchHigh" or "CatchLow";

    private static bool IsLocomotionClip(string? clip) =>
        clip is null || LocomotionPlayback.IsGait(clip) || clip == ContactAnimationPlan.CarryProtect;

    private static bool IsIdleOrStanceClip(string? clip) => clip is
        null or "Idle" or "PreSnap" or
        ContactAnimationPlan.OffensiveLineStance or
        ContactAnimationPlan.DefensiveLineStance;
}

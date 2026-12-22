// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// World-space 18-landmark anatomical snapshot produced by <see cref="TackleFollowThrough"/> for one participant.
/// All coordinates are in Godot world space (+Y up, Y=0 turf).
/// </summary>
internal readonly struct TackleBodyPose
{
    public const int LandmarkCount = 18;

    public readonly Vector3 Pelvis;
    public readonly Vector3 HipL;
    public readonly Vector3 HipR;
    public readonly Vector3 Chest;
    public readonly Vector3 ShoulderL;
    public readonly Vector3 ShoulderR;
    public readonly Vector3 Head;
    public readonly Vector3 KneeL;
    public readonly Vector3 KneeR;
    public readonly Vector3 AnkleL;
    public readonly Vector3 AnkleR;
    public readonly Vector3 ToeL;
    public readonly Vector3 ToeR;
    public readonly Vector3 ElbowL;
    public readonly Vector3 ElbowR;
    public readonly Vector3 WristL;
    public readonly Vector3 WristR;
    public readonly Vector3 TorsoForward;

    /// <summary>The joint between the pelvis and the rib cage, where the back bends.</summary>
    public readonly Vector3 Spine;

    public TackleBodyPose(
        Vector3 pelvis, Vector3 hipL, Vector3 hipR,
        Vector3 chest, Vector3 shoulderL, Vector3 shoulderR, Vector3 head,
        Vector3 kneeL, Vector3 kneeR, Vector3 ankleL, Vector3 ankleR, Vector3 toeL, Vector3 toeR,
        Vector3 elbowL, Vector3 elbowR, Vector3 wristL, Vector3 wristR,
        Vector3 torsoForward, Vector3? spine = null)
    {
        Pelvis = pelvis;
        HipL = hipL;
        HipR = hipR;
        Chest = chest;
        ShoulderL = shoulderL;
        ShoulderR = shoulderR;
        Head = head;
        KneeL = kneeL;
        KneeR = kneeR;
        AnkleL = ankleL;
        AnkleR = ankleR;
        ToeL = toeL;
        ToeR = toeR;
        ElbowL = elbowL;
        ElbowR = elbowR;
        WristL = wristL;
        WristR = wristR;
        TorsoForward = torsoForward;
        Spine = spine ?? pelvis.Lerp(chest, 0.34f);
    }

    /// <summary>Landmarks in solver order (see <see cref="TackleFollowThrough"/>).</summary>
    public static TackleBodyPose From(Vector3[] p, Vector3 torsoForward) => new(p[0], p[1], p[2], p[3], p[4], p[5], p[6], p[7],
        p[8], p[9], p[10], p[11], p[12], p[13], p[14], p[15], p[16], torsoForward, p[17]);

    public void CopyTo(Vector3[] p)
    {
        (p[0], p[1], p[2], p[3], p[4], p[5]) = (Pelvis, HipL, HipR, Chest, ShoulderL, ShoulderR);
        (p[6], p[7], p[8], p[9], p[10], p[11]) = (Head, KneeL, KneeR, AnkleL, AnkleR, ToeL);
        (p[12], p[13], p[14], p[15], p[16], p[17]) = (ToeR, ElbowL, ElbowR, WristL, WristR, Spine);
    }

    public bool IsFinite() => Pelvis.IsFinite() && Chest.IsFinite() && Head.IsFinite() && KneeL.IsFinite() &&
        KneeR.IsFinite() && AnkleL.IsFinite() && AnkleR.IsFinite() && WristL.IsFinite() && WristR.IsFinite() && Spine.IsFinite();
}

/// <summary>
/// Presentation-only <see cref="SkeletonModifier3D"/> that maps a physically simulated 18-landmark articulated
/// tackle rig onto the shared PracticeHumanoid <see cref="Skeleton3D"/>. Never writes to authoritative simulation state.
/// </summary>
internal sealed partial class TackleRagdollModifier : SkeletonModifier3D
{
    private Skeleton3D _skeleton = null!;
    private readonly Dictionary<int, (Quaternion RestRotation, JointLimit Limit)> _jointLimits = new();

    private int _root;
    private int _pelvis;
    private int _chest;
    private int _head;
    private int _helmetSocket;
    private int _thighL;
    private int _shinL;
    private int _footL;
    private int _thighR;
    private int _shinR;
    private int _footR;
    private int _upperArmL;
    private int _forearmL;
    private int _handSocketL;
    private int _upperArmR;
    private int _forearmR;
    private int _handSocketR;

    // Rest global bases and authored bone-axis frames in skeleton-local space.
    private Basis _pelvisRestBasis;
    private Basis _pelvisRestFrameInv;
    private Basis _chestRestBasis;
    private Basis _chestRestFrameInv;
    private Basis _headRestBasis;
    private Basis _headRestFrameInv;

    private Basis _thighLRestBasis;
    private Basis _thighLRestFrameInv;
    private Basis _shinLRestBasis;
    private Basis _shinLRestFrameInv;
    private Basis _footLRestBasis;
    private Basis _footLRestFrameInv;

    private Basis _thighRRestBasis;
    private Basis _thighRRestFrameInv;
    private Basis _shinRRestBasis;
    private Basis _shinRRestFrameInv;
    private Basis _footRRestBasis;
    private Basis _footRRestFrameInv;

    private Basis _upperArmLRestBasis;
    private Basis _upperArmLRestFrameInv;
    private Basis _forearmLRestBasis;
    private Basis _forearmLRestFrameInv;

    private Basis _upperArmRRestBasis;
    private Basis _upperArmRRestFrameInv;
    private Basis _forearmRRestBasis;
    private Basis _forearmRRestFrameInv;

    // Authored bone rest origins in parent bone space so limb lengths stay 100% rigid.
    private Vector3 _chestRestLocalPos;
    private Vector3 _headRestLocalPos;
    private Vector3 _thighLRestLocalPos;
    private Vector3 _shinLRestLocalPos;
    private Vector3 _footLRestLocalPos;
    private Vector3 _thighRRestLocalPos;
    private Vector3 _shinRRestLocalPos;
    private Vector3 _footRRestLocalPos;
    private Vector3 _upperArmLRestLocalPos;
    private Vector3 _forearmLRestLocalPos;
    private Vector3 _upperArmRRestLocalPos;
    private Vector3 _forearmRRestLocalPos;

    // Foot toe offset in Foot bone rest space.
    private Vector3 _footLToeLocal;
    private Vector3 _footRToeLocal;
    // Head center offset in Head bone rest space.
    private Vector3 _headCenterLocal;
    private Vector3 _kneeFacingL, _kneeFacingR, _elbowFacingL, _elbowFacingR;

    // No joint turns faster than an athlete can turn it, whatever the solver asks for from one frame to the next.
    private const float MaximumJointRadiansPerSecond = 20f;
    private const float HipShare = 0.7f;
    private const float MaximumHurry = 1.6f;
    private Quaternion? _turnedHips;
    private Quaternion _turningHips;
    private Dictionary<int, Quaternion> _turned = new(16);
    private Dictionary<int, Quaternion> _turning = new(16);
    private float _turnStep = float.PositiveInfinity;

    private bool _hasPose;
    private TackleBodyPose _pose;
    private float _blendWeight = 1f;
    private float _jointWeight = 1f;
    private readonly Vector3[] _clipMarks = new Vector3[TackleBodyPose.LandmarkCount];
    private readonly Vector3[] _heldMarks = new Vector3[TackleBodyPose.LandmarkCount];
    private bool _tracking;
    private TackleBodyPose _drawn;
    private TackleBodyPose _drawnBefore;
    private float _drawnSeconds;
    private int _drawnCount;
    private Node3D? _ride;
    private Transform3D _rideInverse;

    public Skeleton3D Skeleton => _skeleton;
    public bool IsRagdollActive => Active && _hasPose;

    public static TackleRagdollModifier? Attach(Node3D model)
    {
        if (model.FindChildren("*", "Skeleton3D", owned: false).FirstOrDefault() is not Skeleton3D skeleton)
        {
            return null;
        }

        int root = skeleton.FindBone("Root");
        int pelvis = skeleton.FindBone("Pelvis");
        int chest = skeleton.FindBone("Chest");
        int head = skeleton.FindBone("Head");
        int helmet = skeleton.FindBone("HelmetSocket");
        int thighL = skeleton.FindBone("Thigh.L");
        int shinL = skeleton.FindBone("Shin.L");
        int footL = skeleton.FindBone("Foot.L");
        int thighR = skeleton.FindBone("Thigh.R");
        int shinR = skeleton.FindBone("Shin.R");
        int footR = skeleton.FindBone("Foot.R");
        int upperArmL = skeleton.FindBone("UpperArm.L");
        int forearmL = skeleton.FindBone("Forearm.L");
        int handL = skeleton.FindBone("HandSocket.L");
        int upperArmR = skeleton.FindBone("UpperArm.R");
        int forearmR = skeleton.FindBone("Forearm.R");
        int handR = skeleton.FindBone("HandSocket.R");

        if (root < 0 || pelvis < 0 || chest < 0 || head < 0 ||
            thighL < 0 || shinL < 0 || footL < 0 ||
            thighR < 0 || shinR < 0 || footR < 0 ||
            upperArmL < 0 || forearmL < 0 || handL < 0 ||
            upperArmR < 0 || forearmR < 0 || handR < 0)
        {
            return null;
        }

        var modifier = new TackleRagdollModifier
        {
            Name = "TackleRagdoll",
            Active = false,
            _skeleton = skeleton,
            _root = root,
            _pelvis = pelvis,
            _chest = chest,
            _head = head,
            _helmetSocket = helmet,
            _thighL = thighL,
            _shinL = shinL,
            _footL = footL,
            _thighR = thighR,
            _shinR = shinR,
            _footR = footR,
            _upperArmL = upperArmL,
            _forearmL = forearmL,
            _handSocketL = handL,
            _upperArmR = upperArmR,
            _forearmR = forearmR,
            _handSocketR = handR
        };
        modifier.CacheRestFrames();
        skeleton.AddChild(modifier);
        // Must execute LAST on the skeleton so it overrides locomotion, foot-plant, and arm IK during a tackle.
        skeleton.MoveChild(modifier, skeleton.GetChildCount() - 1);
        return modifier;
    }

    private void CacheRestFrames()
    {
        foreach (JointLimit entry in AnatomicalJointLimits.Table)
        {
            int bone = _skeleton.FindBone(entry.Bone);
            Quaternion rest = _skeleton.GetBoneRest(bone).Basis.GetRotationQuaternion();
            _jointLimits.Add(bone, (rest, AnatomicalJointLimits.Resolve(entry, rest)));
        }

        Transform3D pelvisR = _skeleton.GetBoneGlobalRest(_pelvis);
        Transform3D chestR = _skeleton.GetBoneGlobalRest(_chest);
        Transform3D headR = _skeleton.GetBoneGlobalRest(_head);
        Transform3D thighLR = _skeleton.GetBoneGlobalRest(_thighL);
        Transform3D shinLR = _skeleton.GetBoneGlobalRest(_shinL);
        Transform3D footLR = _skeleton.GetBoneGlobalRest(_footL);
        Transform3D thighRR = _skeleton.GetBoneGlobalRest(_thighR);
        Transform3D shinRR = _skeleton.GetBoneGlobalRest(_shinR);
        Transform3D footRR = _skeleton.GetBoneGlobalRest(_footR);
        Transform3D upperLR = _skeleton.GetBoneGlobalRest(_upperArmL);
        Transform3D foreLR = _skeleton.GetBoneGlobalRest(_forearmL);
        Transform3D handLR = _skeleton.GetBoneGlobalRest(_handSocketL);
        Transform3D upperRR = _skeleton.GetBoneGlobalRest(_upperArmR);
        Transform3D foreRR = _skeleton.GetBoneGlobalRest(_forearmR);
        Transform3D handRR = _skeleton.GetBoneGlobalRest(_handSocketR);

        Vector3 headTip = _helmetSocket >= 0
            ? _skeleton.GetBoneGlobalRest(_helmetSocket).Origin
            : headR.Origin + new Vector3(0f, 0.30f, 0f);
        _headCenterLocal = headR.AffineInverse() * headR.Origin.Lerp(headTip, 0.65f);

        // Rest foot toe lies ~0.18m forward (+Z) and slightly down from ankle in skeleton space.
        Vector3 toeLRest = footLR.Origin + new Vector3(0f, -0.055f, 0.175f);
        Vector3 toeRRest = footRR.Origin + new Vector3(0f, -0.055f, 0.175f);
        _footLToeLocal = footLR.AffineInverse() * toeLRest;
        _footRToeLocal = footRR.AffineInverse() * toeRRest;

        Vector3 spineUp = (chestR.Origin - pelvisR.Origin).Normalized();
        Vector3 hipLeft = (thighLR.Origin - thighRR.Origin).Normalized();
        Vector3 shoulderLeft = (upperLR.Origin - upperRR.Origin).Normalized();
        Vector3 restForward = hipLeft.Cross(spineUp).Normalized();
        if (restForward.Z < 0f)
        {
            restForward = -restForward;
        }

        _pelvisRestBasis = pelvisR.Basis.Orthonormalized();
        _pelvisRestFrameInv = MakeFrame(spineUp, hipLeft, restForward).Transposed();

        _chestRestBasis = chestR.Basis.Orthonormalized();
        _chestRestFrameInv = MakeFrame((headR.Origin - chestR.Origin).Normalized(), shoulderLeft, restForward).Transposed();

        _headRestBasis = headR.Basis.Orthonormalized();
        _headRestFrameInv = MakeFrame((headTip - headR.Origin).Normalized(), shoulderLeft, restForward).Transposed();

        // A hinge faces square to its own axis, which on this rig is each bone's local X, not quite the trunk's side.
        Vector3 kneeL = -thighLR.Basis.Z.Normalized();
        Vector3 kneeR = -thighRR.Basis.Z.Normalized();
        Vector3 elbowL = -upperLR.Basis.Z.Normalized();
        Vector3 elbowR = -upperRR.Basis.Z.Normalized();
        _kneeFacingL = pelvisR.Basis.Inverse() * kneeL;
        _kneeFacingR = pelvisR.Basis.Inverse() * kneeR;
        _elbowFacingL = chestR.Basis.Inverse() * elbowL;
        _elbowFacingR = chestR.Basis.Inverse() * elbowR;
        CacheLimbRest(thighLR, shinLR.Origin, kneeL, out _thighLRestBasis, out _thighLRestFrameInv);
        CacheLimbRest(shinLR, footLR.Origin, kneeL, out _shinLRestBasis, out _shinLRestFrameInv);
        CacheLimbRest(footLR, toeLRest, Vector3.Up, out _footLRestBasis, out _footLRestFrameInv);

        CacheLimbRest(thighRR, shinRR.Origin, kneeR, out _thighRRestBasis, out _thighRRestFrameInv);
        CacheLimbRest(shinRR, footRR.Origin, kneeR, out _shinRRestBasis, out _shinRRestFrameInv);
        CacheLimbRest(footRR, toeRRest, Vector3.Up, out _footRRestBasis, out _footRRestFrameInv);

        CacheLimbRest(upperLR, foreLR.Origin, elbowL, out _upperArmLRestBasis, out _upperArmLRestFrameInv);
        CacheLimbRest(foreLR, handLR.Origin, elbowL, out _forearmLRestBasis, out _forearmLRestFrameInv);

        CacheLimbRest(upperRR, foreRR.Origin, elbowR, out _upperArmRRestBasis, out _upperArmRRestFrameInv);
        CacheLimbRest(foreRR, handRR.Origin, elbowR, out _forearmRRestBasis, out _forearmRRestFrameInv);

        _chestRestLocalPos = _skeleton.GetBoneRest(_chest).Origin;
        _headRestLocalPos = _skeleton.GetBoneRest(_head).Origin;
        _thighLRestLocalPos = _skeleton.GetBoneRest(_thighL).Origin;
        _shinLRestLocalPos = _skeleton.GetBoneRest(_shinL).Origin;
        _footLRestLocalPos = _skeleton.GetBoneRest(_footL).Origin;
        _thighRRestLocalPos = _skeleton.GetBoneRest(_thighR).Origin;
        _shinRRestLocalPos = _skeleton.GetBoneRest(_shinR).Origin;
        _footRRestLocalPos = _skeleton.GetBoneRest(_footR).Origin;
        _upperArmLRestLocalPos = _skeleton.GetBoneRest(_upperArmL).Origin;
        _forearmLRestLocalPos = _skeleton.GetBoneRest(_forearmL).Origin;
        _upperArmRRestLocalPos = _skeleton.GetBoneRest(_upperArmR).Origin;
        _forearmRRestLocalPos = _skeleton.GetBoneRest(_forearmR).Origin;
    }

    private static void CacheLimbRest(Transform3D boneRest, Vector3 childOrigin, Vector3 refDir,
        out Basis restBasis, out Basis restFrameInv)
    {
        Vector3 primary = (childOrigin - boneRest.Origin).Normalized();
        restBasis = boneRest.Basis.Orthonormalized();
        restFrameInv = MakeLimbFrame(primary, refDir).Transposed();
    }

    /// <summary>The body as physics holds it. Outside a skeleton update the bones themselves show the clip underneath.</summary>
    public TackleBodyPose HeldPose => _pose;

    /// <summary>Captures the exact current animated world-space landmarks so ragdoll begins with zero pop.</summary>
    public TackleBodyPose CaptureLivePose()
    {
        Transform3D skelGlobal = _skeleton.GlobalTransform;
        Transform3D pelvisG = skelGlobal * _skeleton.GetBoneGlobalPose(_pelvis);
        Transform3D chestG = skelGlobal * _skeleton.GetBoneGlobalPose(_chest);
        Transform3D headG = skelGlobal * _skeleton.GetBoneGlobalPose(_head);
        Transform3D thighLG = skelGlobal * _skeleton.GetBoneGlobalPose(_thighL);
        Transform3D shinLG = skelGlobal * _skeleton.GetBoneGlobalPose(_shinL);
        Transform3D footLG = skelGlobal * _skeleton.GetBoneGlobalPose(_footL);
        Transform3D thighRG = skelGlobal * _skeleton.GetBoneGlobalPose(_thighR);
        Transform3D shinRG = skelGlobal * _skeleton.GetBoneGlobalPose(_shinR);
        Transform3D footRG = skelGlobal * _skeleton.GetBoneGlobalPose(_footR);
        Transform3D upperLG = skelGlobal * _skeleton.GetBoneGlobalPose(_upperArmL);
        Transform3D foreLG = skelGlobal * _skeleton.GetBoneGlobalPose(_forearmL);
        Transform3D handLG = skelGlobal * _skeleton.GetBoneGlobalPose(_handSocketL);
        Transform3D upperRG = skelGlobal * _skeleton.GetBoneGlobalPose(_upperArmR);
        Transform3D foreRG = skelGlobal * _skeleton.GetBoneGlobalPose(_forearmR);
        Transform3D handRG = skelGlobal * _skeleton.GetBoneGlobalPose(_handSocketR);

        Vector3 headCenter = headG * _headCenterLocal;
        Vector3 toeL = footLG * _footLToeLocal;
        Vector3 toeR = footRG * _footRToeLocal;

        // Torso forward in world space from shoulder-left cross spine-up.
        Vector3 spineUp = (headG.Origin - chestG.Origin).Normalized();
        Vector3 shoulderLeft = (upperLG.Origin - upperRG.Origin).Normalized();
        Vector3 torsoFwd = SafeNorm(shoulderLeft.Cross(spineUp), skelGlobal.Basis.Z.Normalized());

        // Chest landmark at neck base (head bone origin) gives the true full spine span from Pelvis -> Neck.
        return new TackleBodyPose(
            pelvis: pelvisG.Origin,
            hipL: thighLG.Origin,
            hipR: thighRG.Origin,
            chest: headG.Origin,
            shoulderL: upperLG.Origin,
            shoulderR: upperRG.Origin,
            head: headCenter,
            kneeL: shinLG.Origin,
            kneeR: shinRG.Origin,
            ankleL: footLG.Origin,
            ankleR: footRG.Origin,
            toeL: toeL,
            toeR: toeR,
            elbowL: foreLG.Origin,
            elbowR: foreRG.Origin,
            wristL: handLG.Origin,
            wristR: handRG.Origin,
            torsoForward: torsoFwd,
            spine: chestG.Origin);
    }

    public void SetRagdollPose(in TackleBodyPose pose, float blendWeight = 1f)
    {
        _pose = pose;
        _blendWeight = Mathf.Clamp(blendWeight, 0f, 1f);
        _hasPose = true;
        if (!Active)
        {
            Active = true;
        }
    }

    /// <summary>
    /// Remembers the last two poses as they were really drawn, after every other modifier. A player near the ball is
    /// tracked so that a tackle starts from what is on screen, with each limb already moving at its own speed.
    /// </summary>
    public bool Tracking
    {
        get => _tracking;
        set
        {
            if (_tracking != value)
            {
                _tracking = value;
                _drawnCount = 0;
                Active = value || _hasPose;
            }
        }
    }

    /// <summary>The last drawn pose and, when two are known, the one before it and the seconds between them.</summary>
    public bool TryDrawnPose(out TackleBodyPose pose, out TackleBodyPose before, out float seconds)
    {
        pose = _drawn;
        before = _drawnBefore;
        seconds = _drawnCount > 1 ? _drawnSeconds : 0f;
        return _drawnCount > 0;
    }

    /// <summary>Carries the held pose along with <paramref name="node"/> while it fades, so a runner who broke free
    /// does not leave his body behind.</summary>
    public void RideWith(Node3D? node)
    {
        _ride = node;
        _rideInverse = node?.GlobalTransform.AffineInverse() ?? Transform3D.Identity;
    }

    public void ApplyPoseNow()
    {
        if (!_hasPose || !Active)
        {
            return;
        }

        // A look ahead for whoever reads the bones before the skeleton updates; only a drawn frame counts as a turn.
        ApplyToSkeleton();
    }

    /// <summary>
    /// Crossfades the held physics pose over the animated pose (1 = physics, 0 = animation) without changing it,
    /// so a downed body can rise into an authored clip.
    /// </summary>
    public void SetBlendWeight(float blendWeight) => _blendWeight = Mathf.Clamp(blendWeight, 0f, 1f);

    public void Deactivate()
    {
        _hasPose = false;
        _turned.Clear();
        _turnedHips = null;
        _blendWeight = 0f;
        _ride = null;
        _drawnCount = 0;
        Active = _tracking;
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        if (!Active || !IsVisibleInTree())
        {
            return;
        }

        if (_hasPose)
        {
            _turnStep = MaximumJointRadiansPerSecond * (float)delta;
            ApplyToSkeleton();
            (_turned, _turning) = (_turning, _turned);
            _turnedHips = _turningHips;
        }

        if (_tracking && delta > 0)
        {
            _drawnBefore = _drawn;
            _drawn = CaptureLivePose();
            _drawnSeconds = (float)delta;
            _drawnCount = Math.Min(2, _drawnCount + 1);
        }
    }

    private void ApplyToSkeleton()
    {
        Transform3D invSkel = _skeleton.GlobalTransform.AffineInverse();
        if (_ride is { } ride && GodotObject.IsInstanceValid(ride))
        {
            invSkel *= ride.GlobalTransform * _rideInverse;
        }

        // Fading out, the body moves in a straight line from where it lay to where the clip has it. Turning each joint
        // part of the way instead would swing a leg through the ground between two poses that are both above it.
        TackleBodyPose pose = _pose;
        _jointWeight = 1f;
        if (_blendWeight < 0.999f)
        {
            CaptureLivePose().CopyTo(_clipMarks);
            pose.CopyTo(_heldMarks);
            Transform3D skeleton = _skeleton.GlobalTransform;
            Transform3D carried = skeleton * invSkel;
            for (int i = 0; i < _clipMarks.Length; i++)
            {
                _clipMarks[i] = _clipMarks[i].Lerp(carried * _heldMarks[i], _blendWeight);
            }

            pose = TackleBodyPose.From(_clipMarks, pose.TorsoForward);
            invSkel = skeleton.AffineInverse();
            _jointWeight = MathF.Min(1f, _blendWeight * 2.5f);
        }

        Vector3 pelvis = invSkel * pose.Pelvis;
        Vector3 hipL = invSkel * pose.HipL;
        Vector3 hipR = invSkel * pose.HipR;
        Vector3 neck = invSkel * pose.Chest;
        Vector3 shoulderL = invSkel * pose.ShoulderL;
        Vector3 shoulderR = invSkel * pose.ShoulderR;
        Vector3 headCenter = invSkel * pose.Head;
        Vector3 kneeL = invSkel * pose.KneeL;
        Vector3 kneeR = invSkel * pose.KneeR;
        Vector3 ankleL = invSkel * pose.AnkleL;
        Vector3 ankleR = invSkel * pose.AnkleR;
        Vector3 toeL = invSkel * pose.ToeL;
        Vector3 toeR = invSkel * pose.ToeR;
        Vector3 elbowL = invSkel * pose.ElbowL;
        Vector3 elbowR = invSkel * pose.ElbowR;
        Vector3 wristL = invSkel * pose.WristL;
        Vector3 wristR = invSkel * pose.WristR;

        Vector3 chestMid = invSkel * pose.Spine;
        Vector3 pelvisUp = SafeNorm(chestMid - pelvis, SafeNorm(neck - pelvis, Vector3.Up));
        Vector3 hipLeft = SafeNorm(hipL - hipR, Vector3.Right);
        // Left and up decide forward. The landmarks know their sides, so a body turned right round is never mirrored.
        Vector3 pelvisFwd = SafeNorm(hipLeft.Cross(pelvisUp), Vector3.Back);

        Vector3 shoulderLeft = SafeNorm(shoulderL - shoulderR, hipLeft);
        Vector3 chestUp = SafeNorm(neck - chestMid, pelvisUp);
        Vector3 chestFwd = SafeNorm(shoulderLeft.Cross(chestUp), pelvisFwd);

        // 1. Root stays stationary at origin; Pelvis carries simulated translation + orientation.
        Transform3D rootGlobal = _skeleton.GetBoneGlobalPose(_root);
        Vector3 pelvisLocalPos = rootGlobal.AffineInverse() * pelvis;
        _skeleton.SetBonePosePosition(_pelvis, pelvisLocalPos);

        Basis pelvisGlobal = MakeFrame(pelvisUp, hipLeft, pelvisFwd) * _pelvisRestFrameInv * _pelvisRestBasis;
        // The hips turn in the world, not against the root: the root may be moved under a body that lies still.
        Quaternion frame = _skeleton.GlobalBasis.GetRotationQuaternion();
        Quaternion hips = (frame * pelvisGlobal.GetRotationQuaternion()).Normalized();
        if (_turnedHips is { } before && before.AngleTo(hips) is var turn && turn > _turnStep * HipShare)
        {
            hips = before.Slerp(hips, _turnStep * HipShare / turn).Normalized();
            pelvisGlobal = new Basis(frame.Inverse() * hips);
        }

        _turningHips = hips;
        SetGlobalRotation(_pelvis, _root, pelvisGlobal);

        // 2. Chest (upper spine & shoulder pads).
        _skeleton.SetBonePosePosition(_chest, _chestRestLocalPos);
        Basis chestGlobal = MakeFrame(chestUp, shoulderLeft, chestFwd) * _chestRestFrameInv * _chestRestBasis;
        SetGlobalRotation(_chest, _pelvis, chestGlobal, _turnStep);

        // 3. Head / Helmet.
        _skeleton.SetBonePosePosition(_head, _headRestLocalPos);
        Vector3 headUp = SafeNorm(headCenter - neck, chestUp);
        Basis headGlobal = MakeFrame(headUp, shoulderLeft, chestFwd) * _headRestFrameInv * _headRestBasis;
        SetGlobalRotation(_head, _chest, headGlobal, _turnStep);

        // 4. Legs (twist-free knee-plane alignment).
        ApplyLeg(_thighL, _shinL, _footL, _thighLRestLocalPos, _shinLRestLocalPos, _footLRestLocalPos,
            hipL, kneeL, ankleL, toeL, pelvisFwd,
            _thighLRestBasis, _thighLRestFrameInv, _shinLRestBasis, _shinLRestFrameInv,
            _footLRestBasis, _footLRestFrameInv);
        ApplyLeg(_thighR, _shinR, _footR, _thighRRestLocalPos, _shinRRestLocalPos, _footRRestLocalPos,
            hipR, kneeR, ankleR, toeR, pelvisFwd,
            _thighRRestBasis, _thighRRestFrameInv, _shinRRestBasis, _shinRRestFrameInv,
            _footRRestBasis, _footRRestFrameInv);

        // 5. Arms (twist-free elbow-plane alignment).
        ApplyArm(_upperArmL, _forearmL, _upperArmLRestLocalPos, _forearmLRestLocalPos,
            shoulderL, elbowL, wristL,
            _upperArmLRestBasis, _upperArmLRestFrameInv, _forearmLRestBasis, _forearmLRestFrameInv);
        ApplyArm(_upperArmR, _forearmR, _upperArmRRestLocalPos, _forearmRRestLocalPos,
            shoulderR, elbowR, wristR,
            _upperArmRRestBasis, _upperArmRRestFrameInv, _forearmRRestBasis, _forearmRRestFrameInv);
        _skeleton.SetBonePoseRotation(_handSocketL, LimitRotation(_handSocketL, _skeleton.GetBonePoseRotation(_handSocketL)));
        _skeleton.SetBonePoseRotation(_handSocketR, LimitRotation(_handSocketR, _skeleton.GetBonePoseRotation(_handSocketR)));
    }

    private void ApplyLeg(int thigh, int shin, int foot,
        Vector3 thighRestPos, Vector3 shinRestPos, Vector3 footRestPos,
        Vector3 hip, Vector3 knee, Vector3 ankle, Vector3 toe, Vector3 pelvisFwd,
        Basis thighRestBasis, Basis thighRestFrameInv,
        Basis shinRestBasis, Basis shinRestFrameInv,
        Basis footRestBasis, Basis footRestFrameInv)
    {
        _skeleton.SetBonePosePosition(thigh, thighRestPos);
        _skeleton.SetBonePosePosition(shin, shinRestPos);
        _skeleton.SetBonePosePosition(foot, footRestPos);

        Vector3 thighDir = SafeNorm(knee - hip, Vector3.Down);
        Vector3 shinDir = SafeNorm(ankle - knee, thighDir);
        Vector3 footDir = SafeNorm(toe - ankle, pelvisFwd);

        // The knee cap faces where the hip's swing carries it, and opposite the shin's bend once there is a real bend. A
        // nearly straight leg says nothing about its own roll, so it must not be allowed to spin the thigh.
        Vector3 shinPerp = shinDir - thighDir * shinDir.Dot(thighDir);
        Vector3 kneecap = _skeleton.GetBoneGlobalPose(_pelvis).Basis * (thigh == _thighL ? _kneeFacingL : _kneeFacingR);
        Vector3 kneeForward = Bend(-shinPerp, Carried(thigh, _pelvis, thighDir, kneecap));

        SetLimb(thigh, _pelvis, thighDir, thighRestFrameInv * thighRestBasis, shin, shinDir, shinRestFrameInv * shinRestBasis,
            kneeForward, kneecap, foot);

        Vector3 footUp = SafeNorm(-shinDir, Vector3.Up);
        Basis footGlobal = MakeLimbFrame(footDir, footUp) * footRestFrameInv * footRestBasis;
        SetGlobalRotation(foot, shin, footGlobal, _turnStep);
    }

    private void ApplyArm(int upper, int forearm, Vector3 upperRestPos, Vector3 forearmRestPos,
        Vector3 shoulder, Vector3 elbow, Vector3 wrist,
        Basis upperRestBasis, Basis upperRestFrameInv,
        Basis forearmRestBasis, Basis forearmRestFrameInv)
    {
        _skeleton.SetBonePosePosition(upper, upperRestPos);
        _skeleton.SetBonePosePosition(forearm, forearmRestPos);

        Vector3 upperDir = SafeNorm(elbow - shoulder, Vector3.Down);
        Vector3 foreDir = SafeNorm(wrist - elbow, upperDir);

        Vector3 forePerp = foreDir - upperDir * foreDir.Dot(upperDir);
        Vector3 bends = _skeleton.GetBoneGlobalPose(_chest).Basis * (upper == _upperArmL ? _elbowFacingL : _elbowFacingR);
        Vector3 armRef = Bend(forePerp, Carried(upper, _chest, upperDir, bends));

        SetLimb(upper, _chest, upperDir, upperRestFrameInv * upperRestBasis, forearm, foreDir,
            forearmRestFrameInv * forearmRestBasis, armRef, bends, forearm == _forearmL ? _handSocketL : _handSocketR);
    }

    /// <summary>
    /// Sets both bones of a limb inside their joint ranges, turning no faster than a joint can. A limb that would trail
    /// into the turf that way catches up with the solver as quickly as it takes to stay out of it; only where the range
    /// itself leaves its end under the ground is it laid out along the turf in front of the joint.
    /// </summary>
    private void SetLimb(int upper, int parent, Vector3 upperDirection, Basis upperRest, int lower, Vector3 lowerDirection,
        Basis lowerRest, Vector3 facing, Vector3 forward, int end)
    {
        const int attempts = 6;
        float hurry = _turnStep * MaximumHurry;
        float solved = Try(upperDirection, lowerDirection, facing, float.PositiveInfinity);
        if (solved > -0.05f)
        {
            // Where the solver has it is as high as it needs to be; a frame or two late reads better than a jump.
            float enough = MathF.Min(0.02f, solved - 0.01f);
            for (int attempt = 0; attempt <= attempts; attempt++)
            {
                if (Try(upperDirection, lowerDirection, facing, Mathf.Lerp(_turnStep, hurry, attempt / (float)attempts)) >= enough)
                {
                    return;
                }
            }

            return;
        }

        // The joint's own rest direction lies flat when the trunk does; when the trunk sits up, forward does.
        Vector3 up = (_skeleton.GlobalBasis.Inverse() * Vector3.Up).Normalized();
        Vector3 rest = (_skeleton.GetBoneGlobalPose(parent).Basis * _skeleton.GetBoneRest(upper).Basis).Y.Normalized();
        Vector3 flat = rest + forward;
        flat = SafeNorm(flat - up * flat.Dot(up), forward);
        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            float share = attempt / (float)attempts;
            Vector3 along = SafeNorm(upperDirection.Lerp(flat, share), flat);
            if (Try(along, SafeNorm(lowerDirection.Lerp(flat, share), flat),
                    SafeNorm(facing.Lerp(Carried(upper, parent, along, forward), share), forward), hurry) >= 0.02f)
            {
                return;
            }
        }

        // Poses the limb and says how high its lower joint and its end are above the turf.
        float Try(Vector3 along, Vector3 tipward, Vector3 hinge, float reach)
        {
            SetGlobalRotation(upper, parent, MakeLimbFrame(along, hinge) * upperRest, reach);
            // The two bones share the hinge's axis; past a right angle the facing alone would turn the lower one over.
            Vector3 axis = along.Cross(hinge);
            SetGlobalRotation(lower, upper, MakeLimbFrame(tipward, SafeNorm(axis.Cross(tipward), hinge)) * lowerRest, reach);
            Transform3D world = _skeleton.GlobalTransform;
            return MathF.Min((world * _skeleton.GetBoneGlobalPose(lower).Origin).Y,
                (world * _skeleton.GetBoneGlobalPose(end).Origin).Y);
        }
    }

    /// <summary>Where a limb's hinge faces when the joint only swings it from rest, with no roll of its own.</summary>
    private Vector3 Carried(int bone, int parent, Vector3 direction, Vector3 forward)
    {
        Vector3 rest = (_skeleton.GetBoneGlobalPose(parent).Basis * _skeleton.GetBoneRest(bone).Basis).Y.Normalized();
        return AnatomicalJointLimits.Carry(rest, direction, forward);
    }

    /// <summary>
    /// A hinge's facing: <paramref name="rest"/> while the joint is straight, easing to its measured bend, and never
    /// flipping for a bend that points the wrong way round.
    /// </summary>
    private static Vector3 Bend(Vector3 measured, Vector3 rest)
    {
        float sine = measured.Length();
        if (sine < 1e-4f)
        {
            return rest;
        }

        Vector3 direction = measured / sine;
        float weight = Mathf.SmoothStep(0.08f, 0.42f, sine) * Mathf.SmoothStep(-0.55f, 0.05f, direction.Dot(rest));
        return SafeNorm(rest * (1f - weight) + direction * weight, rest);
    }

    private void SetGlobalRotation(int bone, int parentBone, Basis desiredGlobal, float step = float.PositiveInfinity)
    {
        Basis parentGlobal = _skeleton.GetBoneGlobalPose(parentBone).Basis;
        Quaternion wanted = (parentGlobal.Inverse() * desiredGlobal).Orthonormalized().GetRotationQuaternion();
        Quaternion local = LimitRotation(bone, wanted);
        if (parentBone != _root && _turned.TryGetValue(bone, out Quaternion last) && last.AngleTo(local) is var angle &&
            angle > step)
        {
            local = LimitRotation(bone, last.Slerp(local, step / angle).Normalized());
        }

        _turning[bone] = local;
        if (_jointWeight < 0.999f)
        {
            Quaternion current = _skeleton.GetBonePoseRotation(bone).Normalized();
            // Godot Slerp chooses the shortest arc. Clamp the result since that arc can leave the swing cone, but by
            // less and less: a clip may sit a man up further than a limp body is allowed to fold.
            local = current.Slerp(local, _jointWeight).Normalized();
            local = local.Slerp(LimitRotation(bone, local), _jointWeight).Normalized();
        }

        _skeleton.SetBonePoseRotation(bone, local);
    }

    private Quaternion LimitRotation(int bone, Quaternion local) =>
        _jointLimits.TryGetValue(bone, out var joint)
            ? AnatomicalJointLimits.Clamp(joint.Limit, joint.RestRotation, local)
            : local;

    private static Basis MakeFrame(Vector3 up, Vector3 leftHint, Vector3 forwardHint)
    {
        Vector3 y = SafeNorm(up, Vector3.Up);
        Vector3 x = leftHint - y * leftHint.Dot(y);
        if (x.LengthSquared() < 0.0001f)
        {
            x = y.Cross(forwardHint);
        }

        x = SafeNorm(x, Vector3.Right);
        Vector3 z = SafeNorm(x.Cross(y), Vector3.Back);
        if (z.Dot(forwardHint) < 0f)
        {
            z = -z;
            x = y.Cross(z).Normalized();
        }
        else
        {
            x = y.Cross(z).Normalized();
        }

        return new Basis(x, y, z).Orthonormalized();
    }

    private static Basis MakeLimbFrame(Vector3 primary, Vector3 refDir)
    {
        Vector3 y = SafeNorm(primary, Vector3.Down);
        Vector3 z = refDir - y * refDir.Dot(y);
        if (z.LengthSquared() < 0.0001f)
        {
            Vector3 fallback = Mathf.Abs(y.Y) < 0.9f ? Vector3.Up : Vector3.Back;
            z = fallback - y * fallback.Dot(y);
        }

        z = SafeNorm(z, Vector3.Back);
        Vector3 x = SafeNorm(y.Cross(z), Vector3.Right);
        z = SafeNorm(x.Cross(y), Vector3.Back);
        return new Basis(x, y, z).Orthonormalized();
    }

    private static Vector3 SafeNorm(Vector3 v, Vector3 fallback)
    {
        float lenSq = v.LengthSquared();
        return lenSq > 1e-8f && float.IsFinite(lenSq) ? v / Mathf.Sqrt(lenSq) : fallback;
    }
}

/// <summary>
/// Rest-relative anatomical range of one PracticeHumanoid bone, in degrees. On this rig every limb/spine bone's local
/// +Y runs along the bone and local +X is the lateral hinge axis (skeleton +X = the player's left, +Z = forward), so
/// swing about X is flexion/extension and swing about Z is ab/adduction or side bend. <see cref="HingeSign"/> marks a
/// one-axis hinge (knee/elbow): the sign of an X rotation that flexes it; its range is anatomical 0..max flexion.
/// </summary>
internal readonly record struct JointLimit(string Bone, float XPos, float XNeg, float ZPos, float ZNeg, float Twist,
    float HingeSign = 0f);

/// <summary>Anatomical joint ranges for the ragdoll/blend output, enforced as swing–twist about the rest pose.</summary>
internal static class AnatomicalJointLimits
{
    public const float HingeMaxFlexDegrees = 150f;

    // +X on the thighs, shins and arms swings the bone tip backward; +Z swings it toward skeleton -X (the player's
    // right), so the .L/.R ab/adduction columns mirror. Spine/neck: +X bends forward, +Z bends toward the right side.
    public static readonly JointLimit[] Table =
    [
        new("Chest", XPos: 45, XNeg: 25, ZPos: 30, ZNeg: 30, Twist: 35),
        new("Head", XPos: 50, XNeg: 40, ZPos: 35, ZNeg: 35, Twist: 60),
        new("Thigh.L", XPos: 30, XNeg: 125, ZPos: 25, ZNeg: 50, Twist: 35),
        new("Thigh.R", XPos: 30, XNeg: 125, ZPos: 50, ZNeg: 25, Twist: 35),
        new("Shin.L", 0, 0, 0, 0, Twist: 0, HingeSign: 1f),
        new("Shin.R", 0, 0, 0, 0, Twist: 0, HingeSign: 1f),
        new("Foot.L", XPos: 45, XNeg: 25, ZPos: 20, ZNeg: 20, Twist: 25),
        new("Foot.R", XPos: 45, XNeg: 25, ZPos: 20, ZNeg: 20, Twist: 25),
        new("UpperArm.L", XPos: 50, XNeg: 150, ZPos: 35, ZNeg: 140, Twist: 80),
        new("UpperArm.R", XPos: 50, XNeg: 150, ZPos: 140, ZNeg: 35, Twist: 80),
        new("Forearm.L", 0, 0, 0, 0, Twist: 0, HingeSign: -1f),
        new("Forearm.R", 0, 0, 0, 0, Twist: 0, HingeSign: -1f),
        new("HandSocket.L", XPos: 70, XNeg: 70, ZPos: 25, ZNeg: 25, Twist: 80),
        new("HandSocket.R", XPos: 70, XNeg: 70, ZPos: 25, ZNeg: 25, Twist: 80)
    ];

    public static readonly JointLimit Chest = Table[0], ThighL = Table[2], ThighR = Table[3], ArmL = Table[8], ArmR = Table[9];

    // Where the two ball joints of each side rest, in the frame of the trunk they hang from (left, up, forward).
    public static readonly Basis ThighRestL = new(new Vector3(0.9929f, 0.0868f, 0.0808f), new Vector3(0.0809f, -0.9939f, 0.0747f),
        new Vector3(0.0868f, -0.0676f, -0.9939f));
    public static readonly Basis ThighRestR = new(new Vector3(0.9929f, -0.0868f, -0.0808f), new Vector3(-0.0809f, -0.9939f, 0.0747f),
        new Vector3(-0.0868f, -0.0676f, -0.9939f));
    public static readonly Basis ArmRestL = new(new Vector3(0.8081f, 0.4003f, 0.4320f), new Vector3(0.4320f, -0.9015f, 0.0272f),
        new Vector3(0.4003f, 0.1646f, -0.9015f));
    public static readonly Basis ArmRestR = new(new Vector3(0.8081f, -0.4003f, -0.4320f), new Vector3(-0.4320f, -0.9015f, 0.0272f),
        new Vector3(-0.4003f, 0.1646f, -0.9015f));

    /// <summary>The nearest direction to <paramref name="direction"/> inside a ball joint's swing range.</summary>
    /// <param name="bone">The bone's rest orientation, turned with its parent.</param>
    /// <returns>False when the direction was already inside.</returns>
    public static bool ClampDirection(in JointLimit limit, in Basis bone, Vector3 direction, out Vector3 clamped)
    {
        clamped = direction;
        var local = new Vector3(direction.Dot(bone.X), direction.Dot(bone.Y), direction.Dot(bone.Z));
        float sine = Mathf.Sqrt(local.X * local.X + local.Z * local.Z);
        if (sine < 1e-5f)
        {
            return false;
        }

        float angle = Mathf.Atan2(sine, local.Y);
        float x = local.Z / sine;
        float z = -local.X / sine;
        float ratio = SwingRatio(limit, x * angle, z * angle);
        if (ratio <= 1f)
        {
            return false;
        }

        (float sin, float cos) = Mathf.SinCos(angle / ratio);
        clamped = bone.Y * cos + (bone.Z * x - bone.X * z) * sin;
        return true;
    }

    /// <summary>Turns <paramref name="forward"/> with the shortest swing from <paramref name="rest"/> to a direction.</summary>
    public static Vector3 Carry(Vector3 rest, Vector3 direction, Vector3 forward)
    {
        forward -= rest * forward.Dot(rest);
        float cosine = rest.Dot(direction);
        Vector3 axis = rest.Cross(direction);
        // Rodrigues with the unnormalized axis; past ~175 degrees no joint gets there and the answer is undefined.
        Vector3 turned = forward * cosine + axis.Cross(forward) + axis * (axis.Dot(forward) / MathF.Max(0.004f, 1f + cosine));
        return turned.Normalized();
    }

    /// <summary>Turns a hinge's anatomical 0..max flexion into rest-relative X bounds (the rig rests slightly bent).</summary>
    public static JointLimit Resolve(in JointLimit limit, Quaternion restLocal)
    {
        if (limit.HingeSign == 0f)
        {
            return limit;
        }

        float restFlex = Mathf.RadToDeg(limit.HingeSign * 2f * Mathf.Atan2(restLocal.X, restLocal.W));
        float flexMore = HingeMaxFlexDegrees - restFlex;
        return limit.HingeSign > 0f
            ? limit with { XPos = flexMore, XNeg = restFlex }
            : limit with { XPos = restFlex, XNeg = flexMore };
    }

    /// <summary>Splits a rest-relative rotation into a swing vector (radians about local X/Z) and a twist about +Y.</summary>
    public static void Decompose(Quaternion rel, out float swingX, out float swingZ, out float twist)
    {
        // Shortest arc: q and -q are the same rotation; pick the one whose angles stay within ±180°.
        if (rel.W < 0f)
        {
            rel = -rel;
        }

        float n = Mathf.Sqrt(rel.Y * rel.Y + rel.W * rel.W);
        Quaternion t = n > 1e-6f ? new Quaternion(0f, rel.Y / n, 0f, rel.W / n) : Quaternion.Identity;
        twist = 2f * Mathf.Atan2(t.Y, t.W);
        Quaternion s = rel * t.Inverse();
        if (s.W < 0f)
        {
            s = -s;
        }

        float sinHalf = Mathf.Sqrt(s.X * s.X + s.Z * s.Z);
        float angle = 2f * Mathf.Atan2(sinHalf, s.W);
        swingX = sinHalf > 1e-7f ? s.X / sinHalf * angle : 0f;
        swingZ = sinHalf > 1e-7f ? s.Z / sinHalf * angle : 0f;
    }

    /// <summary>How far a swing/twist lies outside its range: 1 = on the boundary (elliptical per quadrant).</summary>
    public static float SwingRatio(in JointLimit limit, float swingX, float swingZ)
    {
        float lx = Mathf.DegToRad(swingX >= 0f ? limit.XPos : limit.XNeg);
        float lz = Mathf.DegToRad(swingZ >= 0f ? limit.ZPos : limit.ZNeg);
        float nx = lx > 1e-4f ? swingX / lx : (Mathf.Abs(swingX) > 1e-4f ? float.PositiveInfinity : 0f);
        float nz = lz > 1e-4f ? swingZ / lz : (Mathf.Abs(swingZ) > 1e-4f ? float.PositiveInfinity : 0f);
        return Mathf.Sqrt(nx * nx + nz * nz);
    }

    /// <summary>Clamps a bone's local rotation into its rest-relative swing cone and twist range.</summary>
    public static Quaternion Clamp(in JointLimit limit, Quaternion restLocal, Quaternion local)
    {
        Quaternion rel = (restLocal.Inverse() * local).Normalized();
        Decompose(rel, out float x, out float z, out float twist);
        float lx = Mathf.DegToRad(x >= 0f ? limit.XPos : limit.XNeg);
        float lz = Mathf.DegToRad(z >= 0f ? limit.ZPos : limit.ZNeg);
        if (lx <= 1e-4f)
        {
            x = 0f;
        }

        if (lz <= 1e-4f)
        {
            z = 0f;
        }

        float k = (lx > 1e-4f ? x * x / (lx * lx) : 0f) + (lz > 1e-4f ? z * z / (lz * lz) : 0f);
        if (k > 1f)
        {
            float scale = 1f / Mathf.Sqrt(k);
            x *= scale;
            z *= scale;
        }

        float maxTwist = Mathf.DegToRad(limit.Twist);
        twist = Mathf.Clamp(twist, -maxTwist, maxTwist);
        float angle = Mathf.Sqrt(x * x + z * z);
        Quaternion swing = angle > 1e-7f ? new Quaternion(new Vector3(x / angle, 0f, z / angle), angle) : Quaternion.Identity;
        Quaternion twistQ = Mathf.Abs(twist) > 1e-7f ? new Quaternion(Vector3.Up, twist) : Quaternion.Identity;
        return (restLocal * swing * twistQ).Normalized();
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// World-space 17-landmark anatomical snapshot produced by <see cref="TackleFollowThrough"/> for one participant.
/// All coordinates are in Godot world space (+Y up, Y=0 turf).
/// </summary>
internal readonly struct TackleBodyPose
{
    public const int LandmarkCount = 17;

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

    public TackleBodyPose(
        Vector3 pelvis, Vector3 hipL, Vector3 hipR,
        Vector3 chest, Vector3 shoulderL, Vector3 shoulderR, Vector3 head,
        Vector3 kneeL, Vector3 kneeR, Vector3 ankleL, Vector3 ankleR, Vector3 toeL, Vector3 toeR,
        Vector3 elbowL, Vector3 elbowR, Vector3 wristL, Vector3 wristR,
        Vector3 torsoForward)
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
    }

    public Vector3 PelvisUp => (Chest - Pelvis).Normalized();
}

/// <summary>
/// Presentation-only <see cref="SkeletonModifier3D"/> that maps a physically simulated 17-landmark articulated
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

    private bool _hasPose;
    private TackleBodyPose _pose;
    private float _blendWeight = 1f;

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

        CacheLimbRest(thighLR, shinLR.Origin, restForward, out _thighLRestBasis, out _thighLRestFrameInv);
        CacheLimbRest(shinLR, footLR.Origin, restForward, out _shinLRestBasis, out _shinLRestFrameInv);
        CacheLimbRest(footLR, toeLRest, Vector3.Up, out _footLRestBasis, out _footLRestFrameInv);

        CacheLimbRest(thighRR, shinRR.Origin, restForward, out _thighRRestBasis, out _thighRRestFrameInv);
        CacheLimbRest(shinRR, footRR.Origin, restForward, out _shinRRestBasis, out _shinRRestFrameInv);
        CacheLimbRest(footRR, toeRRest, Vector3.Up, out _footRRestBasis, out _footRRestFrameInv);

        CacheLimbRest(upperLR, foreLR.Origin, restForward, out _upperArmLRestBasis, out _upperArmLRestFrameInv);
        CacheLimbRest(foreLR, handLR.Origin, restForward, out _forearmLRestBasis, out _forearmLRestFrameInv);

        CacheLimbRest(upperRR, foreRR.Origin, restForward, out _upperArmRRestBasis, out _upperArmRRestFrameInv);
        CacheLimbRest(foreRR, handRR.Origin, restForward, out _forearmRRestBasis, out _forearmRRestFrameInv);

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
        Vector3 torsoFwd = shoulderLeft.Cross(spineUp);
        if (torsoFwd.LengthSquared() < 0.0001f)
        {
            torsoFwd = skelGlobal.Basis.Z.Normalized();
        }
        else
        {
            torsoFwd = torsoFwd.Normalized();
            if (torsoFwd.Dot(skelGlobal.Basis.Z) < 0f && spineUp.Y > 0.25f)
            {
                torsoFwd = -torsoFwd;
            }
        }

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
            torsoForward: torsoFwd);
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

    public void ApplyPoseNow()
    {
        if (!_hasPose || !Active)
        {
            return;
        }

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
        _blendWeight = 0f;
        Active = false;
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        if (!_hasPose || !Active || !IsVisibleInTree())
        {
            return;
        }

        ApplyToSkeleton();
    }

    private void ApplyToSkeleton()
    {
        Transform3D invSkel = _skeleton.GlobalTransform.AffineInverse();
        Vector3 pelvis = invSkel * _pose.Pelvis;
        Vector3 hipL = invSkel * _pose.HipL;
        Vector3 hipR = invSkel * _pose.HipR;
        Vector3 neck = invSkel * _pose.Chest;
        Vector3 shoulderL = invSkel * _pose.ShoulderL;
        Vector3 shoulderR = invSkel * _pose.ShoulderR;
        Vector3 headCenter = invSkel * _pose.Head;
        Vector3 kneeL = invSkel * _pose.KneeL;
        Vector3 kneeR = invSkel * _pose.KneeR;
        Vector3 ankleL = invSkel * _pose.AnkleL;
        Vector3 ankleR = invSkel * _pose.AnkleR;
        Vector3 toeL = invSkel * _pose.ToeL;
        Vector3 toeR = invSkel * _pose.ToeR;
        Vector3 elbowL = invSkel * _pose.ElbowL;
        Vector3 elbowR = invSkel * _pose.ElbowR;
        Vector3 wristL = invSkel * _pose.WristL;
        Vector3 wristR = invSkel * _pose.WristR;

        Vector3 chestMid = pelvis.Lerp(neck, 0.34f);
        Vector3 pelvisUp = SafeNorm(neck - pelvis, Vector3.Up);
        Vector3 hipLeft = SafeNorm(hipL - hipR, Vector3.Right);
        Vector3 pelvisFwd = SafeNorm(hipLeft.Cross(pelvisUp), Vector3.Back);
        if (pelvisFwd.Dot((invSkel.Basis * _pose.TorsoForward).Normalized()) < -0.5f)
        {
            pelvisFwd = -pelvisFwd;
        }

        Vector3 shoulderLeft = SafeNorm(shoulderL - shoulderR, hipLeft);
        Vector3 chestUp = SafeNorm(neck - chestMid, pelvisUp);
        Vector3 chestFwd = SafeNorm(shoulderLeft.Cross(chestUp), pelvisFwd);
        if (chestFwd.Dot(pelvisFwd) < 0f)
        {
            chestFwd = -chestFwd;
        }

        // 1. Root stays stationary at origin; Pelvis carries simulated translation + orientation.
        Transform3D rootGlobal = _skeleton.GetBoneGlobalPose(_root);
        Vector3 pelvisLocalPos = rootGlobal.AffineInverse() * pelvis;
        if (_blendWeight < 0.999f)
        {
            pelvisLocalPos = _skeleton.GetBonePosePosition(_pelvis).Lerp(pelvisLocalPos, _blendWeight);
        }

        _skeleton.SetBonePosePosition(_pelvis, pelvisLocalPos);

        Basis pelvisGlobal = MakeFrame(pelvisUp, hipLeft, pelvisFwd) * _pelvisRestFrameInv * _pelvisRestBasis;
        SetGlobalRotation(_pelvis, _root, pelvisGlobal);

        // 2. Chest (upper spine & shoulder pads).
        _skeleton.SetBonePosePosition(_chest, _chestRestLocalPos);
        Basis chestGlobal = MakeFrame(chestUp, shoulderLeft, chestFwd) * _chestRestFrameInv * _chestRestBasis;
        SetGlobalRotation(_chest, _pelvis, chestGlobal);

        // 3. Head / Helmet.
        _skeleton.SetBonePosePosition(_head, _headRestLocalPos);
        Vector3 headUp = SafeNorm(headCenter - neck, chestUp);
        Basis headGlobal = MakeFrame(headUp, shoulderLeft, chestFwd) * _headRestFrameInv * _headRestBasis;
        SetGlobalRotation(_head, _chest, headGlobal);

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
            shoulderL, elbowL, wristL, chestFwd, shoulderLeft,
            _upperArmLRestBasis, _upperArmLRestFrameInv, _forearmLRestBasis, _forearmLRestFrameInv);
        ApplyArm(_upperArmR, _forearmR, _upperArmRRestLocalPos, _forearmRRestLocalPos,
            shoulderR, elbowR, wristR, chestFwd, -shoulderLeft,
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

        // Knee bends backward -> knee cap points opposite to shin's bend component from thigh.
        Vector3 shinPerp = shinDir - thighDir * shinDir.Dot(thighDir);
        Vector3 kneeForward = shinPerp.LengthSquared() > 0.015f
            ? (-shinPerp).Normalized()
            : SafeNorm(pelvisFwd - thighDir * pelvisFwd.Dot(thighDir), pelvisFwd);

        Basis thighGlobal = MakeLimbFrame(thighDir, kneeForward) * thighRestFrameInv * thighRestBasis;
        SetGlobalRotation(thigh, _pelvis, thighGlobal);

        Vector3 shinRef = shinPerp.LengthSquared() > 0.015f
            ? (-shinPerp).Normalized()
            : kneeForward;
        Basis shinGlobal = MakeLimbFrame(shinDir, shinRef) * shinRestFrameInv * shinRestBasis;
        SetGlobalRotation(shin, thigh, shinGlobal);

        Vector3 footUp = SafeNorm(-shinDir, Vector3.Up);
        Basis footGlobal = MakeLimbFrame(footDir, footUp) * footRestFrameInv * footRestBasis;
        SetGlobalRotation(foot, shin, footGlobal);
    }

    private void ApplyArm(int upper, int forearm, Vector3 upperRestPos, Vector3 forearmRestPos,
        Vector3 shoulder, Vector3 elbow, Vector3 wrist, Vector3 chestFwd, Vector3 sideOut,
        Basis upperRestBasis, Basis upperRestFrameInv,
        Basis forearmRestBasis, Basis forearmRestFrameInv)
    {
        _skeleton.SetBonePosePosition(upper, upperRestPos);
        _skeleton.SetBonePosePosition(forearm, forearmRestPos);

        Vector3 upperDir = SafeNorm(elbow - shoulder, Vector3.Down);
        Vector3 foreDir = SafeNorm(wrist - elbow, upperDir);

        Vector3 forePerp = foreDir - upperDir * foreDir.Dot(upperDir);
        Vector3 armRef = forePerp.LengthSquared() > 0.015f
            ? forePerp.Normalized()
            : SafeNorm(chestFwd + sideOut * 0.25f, chestFwd);

        Basis upperGlobal = MakeLimbFrame(upperDir, armRef) * upperRestFrameInv * upperRestBasis;
        SetGlobalRotation(upper, _chest, upperGlobal);

        Basis foreGlobal = MakeLimbFrame(foreDir, armRef) * forearmRestFrameInv * forearmRestBasis;
        SetGlobalRotation(forearm, upper, foreGlobal);
    }

    private void SetGlobalRotation(int bone, int parentBone, Basis desiredGlobal)
    {
        Basis parentGlobal = _skeleton.GetBoneGlobalPose(parentBone).Basis;
        Quaternion local = LimitRotation(bone, (parentGlobal.Inverse() * desiredGlobal)
            .Orthonormalized().GetRotationQuaternion());
        if (_blendWeight < 0.999f)
        {
            Quaternion current = _skeleton.GetBonePoseRotation(bone).Normalized();
            // Godot Slerp chooses the shortest arc. Clamp the result since that arc can leave the swing cone.
            local = LimitRotation(bone, current.Slerp(local, _blendWeight).Normalized());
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

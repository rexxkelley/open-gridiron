// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// How the owner's hands hold the ball. <see cref="Pocket"/> is the passer's two-hand hold at the chest while he
/// drops, sets and shuffles; it eases to and from the one-hand <see cref="Carry"/> tuck. <see cref="Cover"/> keeps
/// the tuck and brings the free hand over the nose of the ball when the carrier is wrapped or protecting it.
/// </summary>
/// <remarks>In <see cref="Held"/> the clip has already put the hands where they belong and the ball goes in them.</remarks>
internal enum BallGrip { None, Carry, AuthoredTuck, CarrierAction, TwoHands, Throw, Pocket, Cover, Held }
internal enum ContactGrip { None, Block, Wrap, Dive }

/// <summary>Where a lineman's hand is trying to be on the man in front of him.</summary>
internal enum HandSpot { Chest, Shoulder, Ribs, UpperArm, Forearm }

/// <summary>Cosmetic arm alignment on the shared PracticeHumanoid rig.</summary>
internal sealed partial class PlayerHands : SkeletonModifier3D
{
    private static readonly Vector3 PalmOffset = new(0, 0.055f, 0);
    // Fingertip on the holder's left glove, measured from the wrist in the imported rig's rest pose.
    private static readonly Vector3 HoldFingerOffset = new(-0.057f, 0.155f, 0.039f);
    private const float HoldReachTopMeters = 0.42f;
    private const float HoldCatchMeters = 0.52f;
    private const float HandoffTuckDurationSeconds = 0.28f;
    private Skeleton3D _skeleton = null!;
    private AnimationPlayer _player = null!;
    private Node3D _actor = null!;
    private TwoBonePose _right;
    private TwoBonePose _left;
    private int _chest;
    private int _pelvis;
    private BallGrip _ballGrip;
    private Vector3? _ballTarget;
    private float _ballWeight;
    private float _twoHandMix;
    private ContactActor? _partner;
    private ContactGrip _contactGrip;
    private float _contactWeight;
    private bool _contactRequested;
    private bool _fitTacklePose;
    private BlockHand _blockLeft;
    private BlockHand _blockRight;
    private bool _reaching;

    /// <summary>One hand in a block: the spot it wants, how firmly, and where it has got to.</summary>
    private struct BlockHand
    {
        public HandSpot Spot;
        public float Wanted;
        public float Weight;
        public Vector3 Offset;
    }
    private ContactActor? _handoffPartner;
    private bool _handoffIsGiver;
    private float _handoffTargetWeight;
    private float _handoffWeight;
    private Vector3? _handoffTuckOrigin;
    private float _handoffTuckElapsed;
    private bool _fakeHandoffTuck;
    private bool _alignmentActive;
    private Vector3? _spotHoldTip;
    private float _pocketWeight;
    // The hold eases to and from the tuck over a quarter second and hands over to the windup in about 0.12 s.
    private const float PocketBlendPerSecond = 4f;
    private const float PocketReleasePerSecond = 8f;
    // Ball centre in front of the right pec, relative to the chest joint, in rest skeleton axes.
    private static readonly Vector3 PocketOffset = new(-0.075f, 0.19f, 0.25f);
    // High-and-tight carry, relative to the chest joint in rest skeleton axes (+X left, +Y up, +Z forward): the
    // hand over the nose of the ball in front of the pec, the elbow tight and low so the back tip sits in its crook
    // and the forearm runs along the outside of the ball against the ribs. Mirrored for the left arm.
    private static readonly Vector3 TuckPalmOffset = new(-0.17f, 0.105f, 0.33f);
    private static readonly Vector3 TuckElbowPole = new(-0.50f, -0.62f, -0.45f);
    // Torso centre line at the height of the tucked ball; the ball rests on the inside of the forearm toward it.
    private static readonly Vector3 TuckTorsoOffset = new(0f, 0.09f, 0.03f);
    private const float TuckBallInset = 0.06f;
    private const float TuckBlendPerSecond = 6f;
    private const float HeldBlendPerSecond = 9f;
    private float _tuckWeight;
    private float _coverWeight;

    public Skeleton3D Skeleton => _skeleton;
    public bool LeftTuck { get; set; }

    /// <summary>Seconds the free hand takes to come across to the ball, and the ball to settle in the other arm.</summary>
    private const float SwitchReachSeconds = 0.17f;
    internal const float SwitchSettleSeconds = 0.20f;
    private float? _switch;

    /// <summary>Seconds since the ball changed arms; negative while the other hand is still coming for it.</summary>
    internal float? Switching => _switch;

    /// <summary>Puts the ball in the other arm: the free hand covers it, takes it, and brings it to its own side.</summary>
    internal void SwitchArms() => _switch ??= -SwitchReachSeconds;

    private void AdvanceSwitch(float dt)
    {
        if (_switch is not { } at)
        {
            return;
        }

        float next = at + dt;
        if (at < 0f && next >= 0f)
        {
            LeftTuck = !LeftTuck;
        }

        _switch = next < SwitchSettleSeconds ? next : null;
    }
    public bool InPhysicsTackle { get; set; }
    /// <summary>A hit is about to land on this runner: the free hand comes across to the ball.</summary>
    public bool Bracing { get; set; }

    /// <summary>The quarterback carries a possessed ball in the two-hand pocket hold at walking speeds.</summary>
    public bool Passer { get; set; }

    /// <summary>The ball as the clip being played has it, or null for a hold worked out here.</summary>
    internal BallHold? Authored { get; set; }

    private float _heldWeight;
    private BallHold _hold;

    internal float PocketWeight => _pocketWeight;
    internal float TuckWeight => _tuckWeight;
    internal float HandoffTargetWeight => _handoffTargetWeight;
    internal bool HandoffPoseActive => _handoffWeight > 0.01f || _handoffTuckOrigin.HasValue;
    internal bool FakeHandoffTuckActive => _fakeHandoffTuck && _handoffTuckOrigin.HasValue;

    public static PlayerHands? Attach(Node3D model, AnimationPlayer player)
    {
        if (model.FindChildren("*", "Skeleton3D", owned: false).FirstOrDefault() is not Skeleton3D skeleton)
        {
            return null;
        }

        int upperRight = skeleton.FindBone("UpperArm.R");
        int lowerRight = skeleton.FindBone("Forearm.R");
        int handRight = skeleton.FindBone("HandSocket.R");
        int upperLeft = skeleton.FindBone("UpperArm.L");
        int lowerLeft = skeleton.FindBone("Forearm.L");
        int handLeft = skeleton.FindBone("HandSocket.L");
        int chest = skeleton.FindBone("Chest");
        int pelvis = skeleton.FindBone("Pelvis");
        if (upperRight < 0 || lowerRight < 0 || handRight < 0 ||
            upperLeft < 0 || lowerLeft < 0 || handLeft < 0 || chest < 0 || pelvis < 0)
        {
            return null;
        }

        var hands = new PlayerHands
        {
            Name = "PlayerHands",
            Active = false,
            _skeleton = skeleton,
            _player = player,
            _actor = model.GetParent<Node3D>(),
            _right = new TwoBonePose(skeleton, upperRight, lowerRight, handRight),
            _left = new TwoBonePose(skeleton, upperLeft, lowerLeft, handLeft),
            _chest = chest,
            _pelvis = pelvis
        };
        skeleton.AddChild(hands);
        return hands;
    }

    public double ClipSeconds => _player.IsPlaying() ? _player.CurrentAnimationPosition : 0;

    public void SetBallGrip(BallGrip grip, Vector3? target = null, float weight = 1, float twoHandMix = 1)
    {
        _ballGrip = grip;
        _ballTarget = target;
        _ballWeight = weight;
        _twoHandMix = twoHandMix;
        RefreshActive();
    }

    public void SetContact(ContactActor? partner, ContactGrip grip, bool fitTacklePose = false)
    {
        _contactRequested = partner is not null && grip != ContactGrip.None;
        if (_contactRequested)
        {
            if (partner != _partner || grip != _contactGrip)
            {
                _contactWeight = 0;
            }

            _partner = partner;
            _contactGrip = grip;
            _fitTacklePose = fitTacklePose;
        }

        RefreshActive();
    }

    /// <summary>
    /// Puts each hand on its own spot of the blocked man, or takes it off (weight zero) for the clip to use. The hands
    /// travel between spots rather than jump, and give up a spot that is out of reach.
    /// </summary>
    /// <param name="reaching">He has the whole arm to give it, as a runner does and a blocker does not.</param>
    public void SetBlockHands(ContactActor? partner, HandSpot left, float leftWeight, HandSpot right, float rightWeight,
        bool reaching = false)
    {
        _reaching = reaching;
        SetContact(partner, partner is null ? ContactGrip.None : ContactGrip.Block);
        (_blockLeft.Spot, _blockLeft.Wanted) = (left, partner is null ? 0f : leftWeight);
        (_blockRight.Spot, _blockRight.Wanted) = (right, partner is null ? 0f : rightWeight);
    }

    private Vector3? _catchSpot;
    private Vector3 _catchTravel;
    private float _catchLeft;
    private float _catchRight;

    /// <summary>
    /// Closes each palm on a ball that is about to be at <paramref name="spot"/>, travelling along
    /// <paramref name="travel"/>; weight zero leaves that arm to the clip.
    /// </summary>
    public void SetCatch(Vector3? spot, Vector3 travel, float leftWeight, float rightWeight)
    {
        if (spot is null && _catchSpot is null)
        {
            return;
        }

        _catchSpot = leftWeight > 0f || rightWeight > 0f ? spot : null;
        (_catchTravel, _catchLeft, _catchRight) = (travel, leftWeight, rightWeight);
        RefreshActive();
    }

    internal Vector3? CatchSpotForCheck => _catchSpot;

    private void AlignCatch(Vector3 ball)
    {
        // Across the shoulders as they are turned now, square to the ball's path: thumbs together on the point.
        Vector3 across = (_skeleton.GlobalBasis * (_skeleton.GetBoneGlobalPose(_chest).Basis *
            _skeleton.GetBoneGlobalRest(_chest).Basis.Inverse())).X.Normalized();
        across -= _catchTravel * across.Dot(_catchTravel);
        across = across.LengthSquared() > 0.05f ? across.Normalized() : _actor.GlobalBasis.X.Normalized();
        bool both = _catchLeft > 0f && _catchRight > 0f;
        float apart = both ? 0.075f : 0.02f;
        Vector3 behind = _catchTravel * 0.045f;
        AlignPalm(_right, ball - across * apart + behind, 0.42f, _catchRight, refine: true);
        AlignPalm(_left, ball + across * apart + behind, 0.42f, _catchLeft, refine: true);
    }

    internal (float Left, float Right) BlockHandWeights => (_blockLeft.Weight, _blockRight.Weight);

    public void SetHandoffGive(ContactActor? partner, float weight)
    {
        float clamped = partner is not null ? Mathf.Clamp(weight, 0f, 1f) : 0f;
        if (clamped > 0.001f)
        {
            _handoffPartner = partner;
            _handoffIsGiver = true;
            _handoffTargetWeight = clamped;
        }
        else if (_handoffIsGiver)
        {
            _handoffTargetWeight = 0f;
        }

        RefreshActive();
    }

    public void SetHandoffReceive(ContactActor? giver, float weight)
    {
        float clamped = giver is not null ? Mathf.Clamp(weight, 0f, 1f) : 0f;
        if (clamped > 0.001f)
        {
            _handoffPartner = giver;
            _handoffIsGiver = false;
            _handoffTargetWeight = clamped;
        }
        else if (!_handoffIsGiver)
        {
            _handoffTargetWeight = 0f;
        }

        RefreshActive();
    }

    public void ClearHandoff()
    {
        _handoffTargetWeight = 0f;
        RefreshActive();
    }

    public void StartHandoffTuck(Vector3? handoffPoint, bool isFake)
    {
        _handoffTargetWeight = 0f;
        _handoffWeight = 0f;
        _handoffPartner = null;
        _handoffTuckOrigin = handoffPoint;
        _handoffTuckElapsed = 0f;
        _fakeHandoffTuck = isFake;
        RefreshActive();
    }

    public void ResetAlignment()
    {
        LeftTuck = false;
        InPhysicsTackle = false;
        _catchSpot = null;
        _ballGrip = BallGrip.None;
        _switch = null;
        _ballTarget = null;
        _partner = null;
        _contactRequested = false;
        _contactGrip = ContactGrip.None;
        _contactWeight = 0;
        _blockLeft = default;
        _blockRight = default;
        _handoffPartner = null;
        _handoffIsGiver = false;
        _handoffTargetWeight = 0f;
        _handoffWeight = 0f;
        _handoffTuckOrigin = null;
        _handoffTuckElapsed = 0f;
        _fakeHandoffTuck = false;
        _pocketWeight = 0f;
        _tuckWeight = 0f;
        _coverWeight = 0f;
        _heldWeight = 0f;
        Authored = null;
        RefreshActive();
    }

    private void RefreshActive()
    {
        bool active = _ballGrip != BallGrip.None || _contactRequested || _contactWeight > 0 ||
            _handoffTargetWeight > 0 || _handoffWeight > 0 || _handoffTuckOrigin.HasValue || _spotHoldTip.HasValue ||
            _catchSpot.HasValue;
        if (_alignmentActive != active)
        {
            _alignmentActive = active;
            Active = active;
        }
    }

    private Vector3? _mesh;
    private float _meshWeight;

    /// <summary>
    /// Where the other man's arms are waiting for the ball this one is holding out. The clip has it nearly there; the
    /// hands, and the ball in them, go the rest of the way.
    /// </summary>
    public void SetMesh(Vector3? pocket, float weight) => (_mesh, _meshWeight) = (pocket, Mathf.Clamp(weight, 0f, 1f));

    /// <summary>Takes up at most an arm's slack: a pair further apart than that has not met.</summary>
    private void AlignMesh(Vector3 pocket)
    {
        Vector3 ball = _skeleton.IsInsideTree() ? BallInHand.Pose(_skeleton, _right.End, _left.End, _hold.TwoHands, _hold.Left).Origin : pocket;
        Vector3 shift = (pocket - ball).LimitLength(0.24f) * _meshWeight;
        bool left = _hold.Left;
        AlignPalm(left ? _left : _right, Palm(!left) + shift, 0.5f, 1f, refine: true);
        if (_hold.TwoHands > 0.05f)
        {
            AlignPalm(left ? _right : _left, Palm(left) + shift, 0.5f, _hold.TwoHands, refine: true);
        }
    }

    /// <summary>The world-space top of the spotted ball, while the holder is in his kneeling pose.</summary>
    /// <param name="right">His right hand is the one on it.</param>
    public void SetSpotHold(Vector3? tip, bool right = false)
    {
        _spotHoldRight = right;
        if (_spotHoldTip != tip)
        {
            _spotHoldTip = tip;
            RefreshActive();
        }
    }

    private bool _spotHoldRight;

    private Vector3 SpotFinger => _spotHoldRight ? HoldFingerOffset * new Vector3(-1f, 1f, 1f) : HoldFingerOffset;

    internal Vector3 HoldFingertip => _skeleton.ToGlobal(_skeleton.GetBoneGlobalPose((_spotHoldRight ? _right : _left).End) * SpotFinger);

    public Vector3 Palm(bool right) =>
        _skeleton.ToGlobal(_skeleton.GetBoneGlobalPose(right ? _right.End : _left.End) * PalmOffset);

    private Vector3 TuckOffset() =>
        _actor.GlobalBasis.X.Normalized() * 0.042f + Vector3.Up * 0.028f;

    /// <summary>Where the pocket hold carries the ball centre, following the animated chest.</summary>
    public Vector3 PocketBall()
    {
        Transform3D chest = _skeleton.GetBoneGlobalPose(_chest);
        Basis turn = chest.Basis * _skeleton.GetBoneGlobalRest(_chest).Basis.Inverse();
        return _skeleton.ToGlobal(chest.Origin + turn * PocketOffset);
    }

    /// <summary>A rest-relative offset from the chest joint, turned with the animated chest, in world space.</summary>
    private Vector3 ChestPoint(Vector3 restOffset)
    {
        Transform3D chest = _skeleton.GetBoneGlobalPose(_chest);
        Basis turn = chest.Basis * _skeleton.GetBoneGlobalRest(_chest).Basis.Inverse();
        return _skeleton.ToGlobal(chest.Origin + turn * restOffset);
    }

    private static Vector3 Mirror(Vector3 rest) => new(-rest.X, rest.Y, rest.Z);

    /// <summary>The carrying palm's goal in the high-and-tight tuck (the right arm unless the ball is tucked left).</summary>
    public Vector3 CarryPalm() => CarryPalm(!LeftTuck);

    public Vector3 CarryPalm(bool right) => ChestPoint(right ? TuckPalmOffset : Mirror(TuckPalmOffset));

    /// <summary>Skeleton-space bend direction that keeps the carrying elbow low, back and tight to the body.</summary>
    private Vector3 TuckPole(bool right)
    {
        Transform3D chest = _skeleton.GetBoneGlobalPose(_chest);
        Basis turn = chest.Basis * _skeleton.GetBoneGlobalRest(_chest).Basis.Inverse();
        return turn * (right ? TuckElbowPole : Mirror(TuckElbowPole));
    }

    /// <summary>
    /// The tucked ball locked to the carrying forearm: its long axis along the forearm, nose at the wrist under the
    /// hand, back tip in the crook of the elbow, and set in from the forearm toward the torso.
    /// </summary>
    public Vector3 TuckBall(out Vector3 axis) => TuckBall(!LeftTuck, out axis);

    private Vector3 TuckBall(bool right, out Vector3 axis)
    {
        TwoBonePose arm = right ? _right : _left;
        Vector3 elbow = _skeleton.ToGlobal(_skeleton.GetBoneGlobalPose(arm.Joint).Origin);
        Vector3 wrist = _skeleton.ToGlobal(_skeleton.GetBoneGlobalPose(arm.End).Origin);
        Vector3 along = wrist - elbow;
        axis = along.LengthSquared() > 1e-6f ? along.Normalized() : _actor.GlobalBasis.Z.Normalized();
        Vector3 middle = (elbow + wrist) * 0.5f;
        Vector3 toward = ChestPoint(TuckTorsoOffset) - middle;
        toward -= axis * toward.Dot(axis);
        Vector3 inward = toward.LengthSquared() > 1e-6f
            ? toward.Normalized()
            : _actor.GlobalBasis.X.Normalized() * (right ? 1f : -1f);
        return middle + inward * TuckBallInset + axis * 0.015f;
    }

    public Transform3D HeldBallPose()
    {
        _hold = Authored ?? _hold;
        if (InPhysicsTackle || _heldWeight <= 0.001f && _ballGrip != BallGrip.Held)
        {
            return WorkedBallPose();
        }

        Transform3D held = BallInHand.Pose(_skeleton, _right.End, _left.End, _hold.TwoHands, _hold.Left);
        held.Origin += Vector3.Up * _hold.Loose;
        if (_heldWeight >= 0.999f)
        {
            return held;
        }

        Transform3D other = WorkedBallPose();
        float share = Mathf.SmoothStep(0f, 1f, _heldWeight);
        return new Transform3D(new Basis(other.Basis.GetRotationQuaternion().Slerp(held.Basis.GetRotationQuaternion(), share)),
            other.Origin.Lerp(held.Origin, share));
    }

    private Transform3D WorkedBallPose()
    {
        Vector3 position = Palm(right: !LeftTuck);
        if (InPhysicsTackle || _ballGrip == BallGrip.CarrierAction)
        {
            Transform3D foreWorld = _skeleton.GlobalTransform * _skeleton.GetBoneGlobalPose(LeftTuck ? _left.End : _right.End);
            Transform3D chestWorld = _skeleton.GlobalTransform * _skeleton.GetBoneGlobalPose(_chest);
            Vector3 foreAxis = foreWorld.Basis.Y.LengthSquared() > 0.01f
                ? foreWorld.Basis.Y.Normalized()
                : chestWorld.Basis.Z.Normalized();
            Vector3 inward = (chestWorld.Origin - position).Normalized();
            position += inward * 0.055f;
            Vector3 refUp = Mathf.Abs(foreAxis.Dot(Vector3.Up)) > 0.94f ? chestWorld.Basis.X.Normalized() : Vector3.Up;
            Vector3 sideVec = refUp.Cross(foreAxis).Normalized();
            if (sideVec.LengthSquared() < 0.0001f)
            {
                sideVec = chestWorld.Basis.X.Normalized();
            }

            return new Transform3D(new Basis(sideVec, foreAxis.Cross(sideVec), foreAxis).Orthonormalized(), position);
        }

        Vector3 axis = _actor.GlobalBasis.Z.Normalized();
        if (_handoffIsGiver && _handoffWeight > 0.01f)
        {
            Vector3 midpoint = position.Lerp(Palm(right: false), 0.5f);
            position = (position + TuckOffset()).Lerp(midpoint, _handoffWeight);
        }
        else if (_handoffTuckOrigin.HasValue)
        {
            float t = Mathf.Clamp(_handoffTuckElapsed / HandoffTuckDurationSeconds, 0f, 1f);
            float twoHand = 1f - Mathf.SmoothStep(0.35f, 0.95f, t);
            Vector3 midpoint = position.Lerp(Palm(right: false), 0.5f);
            position = (position + TuckOffset()).Lerp(midpoint, twoHand);
            if (_tuckWeight > 0.001f)
            {
                // By the time the exchange is over the ball is where a runner carries it, whatever his arms do next.
                float home = Mathf.SmoothStep(0f, 1f, _tuckWeight) * (1f - twoHand);
                position = position.Lerp(TuckBall(out Vector3 along), home);
                axis = axis.Lerp(along, home).Normalized();
            }
        }
        else if (_ballGrip == BallGrip.TwoHands)
        {
            Vector3 midpoint = position.Lerp(Palm(right: false), 0.5f);
            position = (position + TuckOffset()).Lerp(midpoint, _twoHandMix);
        }
        else if (_ballGrip == BallGrip.Throw)
        {
            Transform3D wrist = _skeleton.GlobalTransform * _skeleton.GetBoneGlobalPose(_right.End);
            axis = wrist.Basis.Y.Normalized().Lerp(axis, 0.35f).Normalized();
            position += Vector3.Up * 0.04f;
            if (_pocketWeight > 0.001f)
            {
                position = position.Lerp(Palm(right: true).Lerp(Palm(right: false), 0.5f), _pocketWeight);
            }
        }
        else
        {
            position += LeftTuck ? -TuckOffset() + Vector3.Up * 0.056f : TuckOffset();
            if (_tuckWeight > 0.001f)
            {
                float tuck = Mathf.SmoothStep(0f, 1f, _tuckWeight);
                Vector3 tucked = TuckBall(out Vector3 tuckAxis);
                position = position.Lerp(tucked, tuck);
                axis = axis.Lerp(tuckAxis, tuck).Normalized();
            }

            if (_pocketWeight > 0.001f && !LeftTuck)
            {
                position = position.Lerp(Palm(right: true).Lerp(Palm(right: false), 0.5f), _pocketWeight);
            }
        }

        Vector3 up = Mathf.Abs(axis.Dot(Vector3.Up)) > 0.96f ? _actor.GlobalBasis.Z.Normalized() : Vector3.Up;
        Vector3 side = up.Cross(axis).Normalized();
        if (side.LengthSquared() < 0.0001f)
        {
            side = _actor.GlobalBasis.X.Normalized();
        }

        return new Transform3D(new Basis(side, axis.Cross(side), axis).Orthonormalized(), position);
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        if (!IsVisibleInTree() || InPhysicsTackle)
        {
            return;
        }

        float dt = (float)Math.Clamp(delta, 0.0, 0.1);
        AdvanceSwitch(_player.Active ? dt : 0f);
        float pocketTarget = _ballGrip == BallGrip.Pocket ? 1f : 0f;
        float pocketRate = _ballGrip == BallGrip.Throw ? PocketReleasePerSecond : PocketBlendPerSecond;
        _pocketWeight = !_player.Active ? _pocketWeight
            : _ballGrip is BallGrip.Pocket or BallGrip.Carry or BallGrip.Throw
                ? Mathf.MoveToward(_pocketWeight, pocketTarget, pocketRate * dt)
                : Mathf.MoveToward(_pocketWeight, 0f, PocketReleasePerSecond * dt);
        if (_player.Active)
        {
            // The forearm tuck owns the running carry; it eases in from authored tucks, catches and handoffs.
            float tuckTarget = _ballGrip is BallGrip.Carry or BallGrip.Pocket or BallGrip.Cover &&
                (!_handoffTuckOrigin.HasValue || _handoffTuckElapsed > HandoffTuckDurationSeconds * 0.4f) ? 1f : 0f;
            _tuckWeight = Mathf.MoveToward(_tuckWeight, tuckTarget, TuckBlendPerSecond * dt);
            _coverWeight = Mathf.MoveToward(_coverWeight, _ballGrip == BallGrip.Cover ? 1f : 0f,
                TuckBlendPerSecond * dt);
            _heldWeight = Mathf.MoveToward(_heldWeight, _ballGrip == BallGrip.Held ? 1f : 0f, HeldBlendPerSecond * dt);
        }

        float handoffRate = _player.Active ? 1f - Mathf.Exp(-18f * dt) : 0f;
        _handoffWeight = Mathf.Lerp(_handoffWeight, _handoffTargetWeight, handoffRate);
        if (_handoffTargetWeight <= 0f && _handoffWeight < 0.015f)
        {
            _handoffWeight = 0f;
            _handoffPartner = null;
        }

        if (_handoffTuckOrigin.HasValue && _player.Active)
        {
            _handoffTuckElapsed += dt;
            if (_handoffTuckElapsed >= HandoffTuckDurationSeconds)
            {
                _handoffTuckOrigin = null;
            }
        }

        if (_handoffTuckOrigin is { } tuckOrigin &&
            (_ballGrip is BallGrip.AuthoredTuck or BallGrip.Carry || _fakeHandoffTuck && _ballGrip == BallGrip.None))
        {
            AlignHandoffTuck(tuckOrigin);
            RefreshActive();
            return;
        }

        if (_handoffPartner is { } handoffPartner && _handoffWeight > 0.01f &&
            GodotObject.IsInstanceValid(handoffPartner.Root))
        {
            if (_handoffIsGiver)
            {
                // The passer's pocket hold is the base the exchange reaches out from.
                AlignPocket(fromPalm: true, 1f);
                AlignHandoffGive(handoffPartner, _handoffWeight);
            }
            else if (_ballGrip == BallGrip.None)
            {
                AlignHandoffReceive(handoffPartner, _handoffWeight);
            }

            RefreshActive();
            return;
        }

        if (_mesh is { } pocket && _ballGrip == BallGrip.Held && _meshWeight > 0.01f)
        {
            AlignMesh(pocket);
            return;
        }

        if (_ballGrip != BallGrip.None)
        {
            AlignBallHands();
            if (_contactGrip == ContactGrip.Block && (_contactRequested || _contactWeight > 0.015f) && _partner is { } held)
            {
                // The arm without the ball in it is his to use on somebody.
                _contactWeight = Mathf.Lerp(_contactWeight, _contactRequested ? 1 : 0, _player.Active ? 1 - Mathf.Exp(-24 * dt) : 0);
                AlignBlockHands(held, dt);
            }

            return;
        }

        if (_spotHoldTip is { } tip)
        {
            AlignSpotHold(tip);
            return;
        }

        if (_catchSpot is { } ball)
        {
            AlignCatch(ball);
            return;
        }

        float weight = _player.Active ? 1 - Mathf.Exp(-24 * dt) : 0;
        _contactWeight = Mathf.Lerp(_contactWeight, _contactRequested ? 1 : 0, weight);
        if (!_contactRequested && _contactWeight < 0.015f)
        {
            _contactWeight = 0;
            _partner = null;
            RefreshActive();
            return;
        }

        if (_partner is { } man && _contactGrip == ContactGrip.Block)
        {
            AlignBlockHands(man, dt);
            return;
        }

        if (_partner is { } partner && ContactTargets(partner, _contactGrip) is { } targets)
        {
            float phaseGate = _contactGrip switch
            {
                ContactGrip.Dive => Mathf.SmoothStep(0.16f, 0.34f, (float)ClipSeconds),
                ContactGrip.Wrap => Mathf.SmoothStep(0.04f, 0.16f, (float)ClipSeconds),
                _ => 1f
            };
            float contactWeight = targets.Weight * _contactWeight * phaseGate;
            if (contactWeight > 0.005f)
            {
                if (_fitTacklePose)
                {
                    FitTacklePose(targets.Right.Lerp(targets.Left, 0.5f), contactWeight);
                }

                AlignPalm(_right, targets.Right, 0.42f, contactWeight);
                AlignPalm(_left, targets.Left, 0.42f, contactWeight);
            }
        }
    }

    private void AlignBlockHands(ContactActor man, float dt)
    {
        Vector3 toward = (_actor.GlobalPosition - man.BodyPosition) with { Y = 0f };
        if (toward.LengthSquared() < 0.01f || !_player.Active)
        {
            return;
        }

        toward = toward.Normalized();
        Align(ref _blockLeft, _left, 1f);
        Align(ref _blockRight, _right, -1f);

        void Align(ref BlockHand hand, TwoBonePose arm, float side)
        {
            Vector3 middle = man.BodyPosition + Vector3.Up * man.Height * 0.66f;
            Vector3 spot = man.Hands?.BlockSpot(hand.Spot, side, toward) ??
                middle + toward * man.CollisionRadius * 0.6f - Vector3.Up.Cross(toward) * (side * 0.12f);
            Vector3 offset = spot - middle;
            hand.Offset = hand.Weight < 0.02f ? offset : hand.Offset.Lerp(offset, 1f - Mathf.Exp(-15f * dt));
            Vector3 goal = middle + hand.Offset;
            float reach = goal.DistanceTo(_skeleton.ToGlobal(_skeleton.GetBoneGlobalPose(_skeleton.GetBoneParent(arm.Joint)).Origin));
            float scale = _skeleton.GlobalBasis.Y.Length();
            float slack = _reaching ? 0.14f : 0f;
            float wanted = hand.Wanted * _contactWeight * (1f - Mathf.SmoothStep(0.64f + slack, 0.86f + slack, reach / scale));
            hand.Weight = Mathf.MoveToward(hand.Weight, wanted, (wanted > hand.Weight ? _reaching ? 16f : 8f : 11f) * dt);
            if (hand.Weight > 0.005f)
            {
                AlignPalm(arm, goal, 0.75f, Mathf.SmoothStep(0f, 1f, hand.Weight), refine: true);
            }
        }
    }

    /// <summary>A spot on this body for a man standing toward <paramref name="toward"/>; side is his left (+1) or right hand.</summary>
    internal Vector3 BlockSpot(HandSpot spot, float side, Vector3 toward)
    {
        Transform3D chest = _skeleton.GlobalTransform * _skeleton.GetBoneGlobalPose(_chest);
        float scale = _skeleton.GlobalBasis.Y.Length();
        // His left hand is on the right of a man facing him.
        Vector3 across = -Vector3.Up.Cross(toward) * side;
        if (spot is HandSpot.UpperArm or HandSpot.Forearm)
        {
            Vector3 leftElbow = _skeleton.ToGlobal(_skeleton.GetBoneGlobalPose(_left.Joint).Origin);
            Vector3 rightElbow = _skeleton.ToGlobal(_skeleton.GetBoneGlobalPose(_right.Joint).Origin);
            bool left = (leftElbow - rightElbow).Dot(across) > 0f;
            TwoBonePose arm = left ? _left : _right;
            Vector3 elbow = left ? leftElbow : rightElbow;
            Vector3 end = spot == HandSpot.Forearm
                ? _skeleton.ToGlobal(_skeleton.GetBoneGlobalPose(arm.End).Origin)
                : _skeleton.ToGlobal(_skeleton.GetBoneGlobalPose(_skeleton.GetBoneParent(arm.Joint)).Origin);
            return elbow.Lerp(end, spot == HandSpot.Forearm ? 0.55f : 0.4f) + toward * 0.05f;
        }

        Vector3 up = (chest.Basis * _skeleton.GetBoneGlobalRest(_chest).Basis.Inverse()).Y.Normalized();
        (float width, float height, float depth) = spot switch
        {
            HandSpot.Shoulder => (0.235f, 0.33f, 0.115f),
            HandSpot.Ribs => (0.185f, 0.06f, 0.135f),
            _ => (0.095f, 0.21f, 0.185f)
        };
        return chest.Origin + (up * height + across * width + toward * depth) * scale;
    }

    private void AlignHandoffGive(ContactActor receiver, float weight)
    {
        Vector3 chestWorld = _skeleton.ToGlobal(_skeleton.GetBoneGlobalPose(_chest).Origin);
        Vector3 receiverBelly = receiver.Root.GlobalPosition + Vector3.Up * (receiver.Height * 0.54f);
        Vector3 toReceiver = receiverBelly - chestWorld;
        Vector3 planar = new(toReceiver.X, 0f, toReceiver.Z);
        float planarDist = planar.Length();
        Vector3 direction = planarDist > 0.05f ? planar / planarDist : _actor.GlobalBasis.Z.Normalized();
        // Pull back slightly to the receiver's near belly plane and clamp reach to natural arm extension.
        float targetReach = Mathf.Clamp(planarDist - receiver.CollisionRadius * 0.45f, 0.28f, 0.58f);
        Vector3 exchangeCenter = chestWorld + direction * targetReach;
        exchangeCenter.Y = Mathf.Lerp(chestWorld.Y - 0.16f, receiverBelly.Y, 0.65f);
        Vector3 side = Vector3.Up.Cross(direction).Normalized();
        if (side.LengthSquared() < 0.0001f)
        {
            side = _actor.GlobalBasis.X.Normalized();
        }

        Vector3 rightGoal = exchangeCenter - side * 0.072f;
        Vector3 leftGoal = exchangeCenter + side * 0.072f;
        AlignPalm(_right, rightGoal, 0.48f, weight, refine: true);
        AlignPalm(_left, leftGoal, 0.48f, weight, refine: true);
    }

    private void AlignHandoffReceive(ContactActor giver, float weight)
    {
        Transform3D chest = _skeleton.GetBoneGlobalPose(_chest);
        Vector3 chestWorld = _skeleton.ToGlobal(chest.Origin);
        Vector3 forward = _actor.GlobalBasis.Z.Normalized();
        Vector3 toGiver = giver.Root.GlobalPosition - _actor.GlobalPosition;
        toGiver.Y = 0f;
        if (toGiver.LengthSquared() > 0.01f)
        {
            forward = forward.Lerp(toGiver.Normalized(), 0.35f).Normalized();
        }

        Vector3 side = Vector3.Up.Cross(forward).Normalized();
        if (side.LengthSquared() < 0.0001f)
        {
            side = _actor.GlobalBasis.X.Normalized();
        }

        // Open receiving pocket at the RB's midsection (one arm slightly above, one below, ready to clamp).
        Vector3 pocket = chestWorld + forward * 0.30f - Vector3.Up * 0.16f;
        AlignPalm(_right, pocket - side * 0.11f - Vector3.Up * 0.045f, 0.38f, weight * 0.85f);
        AlignPalm(_left, pocket + side * 0.11f + Vector3.Up * 0.045f, 0.38f, weight * 0.85f);
    }

    private void AlignHandoffTuck(Vector3 origin)
    {
        float settle = Mathf.SmoothStep(0f, 1f, Mathf.Clamp(_handoffTuckElapsed / HandoffTuckDurationSeconds, 0f, 1f));
        Vector3 tucked = CarryPalm();
        // Clamp origin near the RB's midsection so fast movement cannot over-extend the arms.
        Vector3 clampedOrigin = tucked + (origin - tucked).LimitLength(0.45f);
        Vector3 ballGoal = clampedOrigin.Lerp(tucked, settle);
        Vector3 side = _actor.GlobalBasis.X.Normalized();
        float spread = Mathf.Lerp(0.080f, 0.040f, settle);
        float leftWeight = 1f - Mathf.SmoothStep(0.55f, 1.0f, settle);
        AlignPalm(_right, ballGoal - side * spread, 0.44f, 1f, refine: true);
        AlignPalm(_left, ballGoal + side * spread, 0.44f, leftWeight, refine: true);
    }

    /// <summary>Where a tackler's hands go on <paramref name="partner"/>; a blocker's have spots of their own.</summary>
    public (Vector3 Right, Vector3 Left, float Weight)? ContactTargets(ContactActor partner, ContactGrip grip)
    {
        Vector3 difference = _actor.GlobalPosition - partner.Root.GlobalPosition;
        difference.Y = 0;
        float distance = difference.Length();
        const float maxDistance = 2.05f;
        if (distance < 0.12f || distance > maxDistance)
        {
            return null;
        }

        Vector3 towardAttacker = difference / distance;
        Vector3 side = Vector3.Up.Cross(towardAttacker);
        Vector3 center = partner.Hands?.ContactCenter(grip) ??
            partner.Root.GlobalPosition + Vector3.Up * partner.Height * 0.48f;
        float depth = partner.CollisionRadius * 0.27f;
        float width = partner.CollisionRadius * 0.76f;
        Vector3 near = center + towardAttacker * depth;
        float facing = _actor.GlobalBasis.Z.Normalized().Dot(-towardAttacker);
        float weight = (1 - Mathf.SmoothStep(1.35f, maxDistance, distance)) * Mathf.SmoothStep(-0.15f, 0.65f, facing);
        return (near + side * width, near - side * width, weight);
    }

    private Vector3 ContactCenter(ContactGrip grip)
    {
        Transform3D body = _skeleton.GetBoneGlobalPose(_pelvis);
        float height = grip == ContactGrip.Dive ? -0.45f : 0.10f;
        Vector3 center = _skeleton.ToGlobal(body.Origin + Vector3.Up * height);
        center.Y = Mathf.Max(center.Y, _actor.GlobalPosition.Y + 0.16f);
        return center;
    }

    private void FitTacklePose(Vector3 target, float weight)
    {
        // Fit the wrap or airborne tackle to the partner while keeping the actor transform authoritative.
        Vector3 center = Palm(right: true).Lerp(Palm(right: false), 0.5f);
        Vector3 distance = target - center;
        distance.Y = 0;
        float limit = _contactGrip == ContactGrip.Dive ? 0.32f : 0.14f;
        Vector3 offset = distance.LimitLength(limit) * weight;
        Basis pelvisParent = _skeleton.GetBoneGlobalPose(_skeleton.GetBoneParent(_pelvis)).Basis;
        Vector3 local = (_skeleton.GlobalBasis * pelvisParent).Inverse() * offset;
        _skeleton.SetBonePosePosition(_pelvis, _skeleton.GetBonePosePosition(_pelvis) + local);
    }

    private void AlignBallHands()
    {
        bool throwing = _ballGrip == BallGrip.Throw;
        if (_ballGrip is BallGrip.Carry or BallGrip.Pocket or BallGrip.Throw &&
            AlignPocket(fromPalm: throwing, throwing ? 1f : _ballWeight) && !throwing)
        {
            return;
        }

        if (_ballGrip is BallGrip.Carry or BallGrip.Pocket or BallGrip.Cover or BallGrip.AuthoredTuck or
            BallGrip.CarrierAction or BallGrip.Held)
        {
            // Full weight once settled; authored tucks and carrier moves only see the tuck fading out.
            AlignTuck(_ballGrip is BallGrip.Carry or BallGrip.Pocket or BallGrip.Cover ? _ballWeight : 1f);
            float cover = Mathf.SmoothStep(0f, 1f, _coverWeight);
            if (cover > 0.001f && _tuckWeight > 0.5f)
            {
                // The free hand closes over the nose of the tucked ball from above and in front.
                Vector3 nose = TuckBall(out Vector3 axis) + axis * 0.10f + Vector3.Up * 0.05f;
                AlignPalm(LeftTuck ? _right : _left, nose, 0.6f, cover, refine: true);
            }
        }
        else if (_ballTarget is { } target && _ballGrip == BallGrip.TwoHands)
        {
            Vector3 separation = _actor.GlobalBasis.X.Normalized() * 0.070f;
            AlignPalm(_right, target - separation, 0.36f, _ballWeight, refine: true);
            AlignPalm(_left, target + separation, 0.36f, _ballWeight * _twoHandMix, refine: true);

            if (_twoHandMix > 0.9f && _ballWeight > 0.8f)
            {
                Vector3 right = Palm(right: true);
                Vector3 left = Palm(right: false);
                Vector3 residual = (target - right.Lerp(left, 0.5f)).LimitLength(0.06f);
                if (residual.LengthSquared() > 0.0004f)
                {
                    // Let the reachable hand absorb part of the residual when its partner is near full extension.
                    AlignPalm(_right, right + residual, 0.06f, _ballWeight, refine: true);
                    AlignPalm(_left, left + residual, 0.06f, _ballWeight, refine: true);
                }
            }
        }
        else if (_ballTarget is { } release && _ballGrip == BallGrip.Throw)
        {
            AlignPalm(_right, release - Vector3.Up * 0.04f, 0.34f, _ballWeight, refine: true);
        }
    }

    /// <summary>
    /// Both palms close on the sides of the pocket ball, the throwing hand slightly under and behind it. When the
    /// hold is fading under a windup or an exchange, the right hand starts from its animated palm instead of the
    /// tuck, so the hands ease away rather than drop. Returns false when the hold has no weight.
    /// </summary>
    private bool AlignPocket(bool fromPalm, float weight)
    {
        float pocket = Mathf.SmoothStep(0f, 1f, _pocketWeight);
        if (pocket <= 0.001f)
        {
            return false;
        }

        Vector3 ball = PocketBall();
        Vector3 side = _actor.GlobalBasis.X.Normalized() * 0.072f;
        Vector3 rightGoal = ball - side - Vector3.Up * 0.02f;
        Vector3 from = fromPalm ? Palm(right: true) : CarryPalm(right: true);
        AlignPalm(_right, from.Lerp(rightGoal, pocket), 0.63f, weight, refine: true, pole: TuckPole(right: true));
        AlignPalm(_left, ball + side, 0.6f, weight * pocket, refine: true);
        return true;
    }

    private void AlignTuck(float weight)
    {
        float tuck = Mathf.SmoothStep(0f, 1f, _tuckWeight) * weight;
        if (tuck <= 0.001f)
        {
            return;
        }

        bool right = !LeftTuck;
        AlignPalm(right ? _right : _left, CarryPalm(right), 0.63f, tuck, refine: true, pole: TuckPole(right));
    }

    private void AlignSpotHold(Vector3 tip)
    {
        // Preserve the authored snap catch as the hands rise, then drive the near glove to the ball's tip.
        TwoBonePose arm = _spotHoldRight ? _right : _left;
        float height = Palm(_spotHoldRight).Y - _actor.GlobalPosition.Y;
        float weight = 1f - Mathf.SmoothStep(HoldReachTopMeters, HoldCatchMeters, height);
        if (weight <= 0)
        {
            return;
        }

        Transform3D wrist = _skeleton.GetBoneGlobalPose(arm.End);
        Vector3 finger = wrist * SpotFinger;
        Vector3 target = finger + (_skeleton.ToLocal(tip) - finger).LimitLength(0.35f) * weight;
        // The glove mesh is skinned to the forearm, so solve to the fingertip rather than the wrist socket.
        arm.Solve(_skeleton, wrist, target, preserveEndOrientation: false, endpoint: finger);
    }

    private void AlignPalm(TwoBonePose arm, Vector3 goal, float maxOffset, float weight, bool refine = false,
        Vector3? pole = null)
    {
        if (weight <= 0)
        {
            return;
        }

        Transform3D wrist = _skeleton.GetBoneGlobalPose(arm.End);
        Vector3 palm = _skeleton.ToGlobal(wrist * PalmOffset);
        Vector3 corrected = palm + (goal - palm).LimitLength(maxOffset) * weight;
        Vector3 target = _skeleton.ToLocal(corrected);
        arm.Solve(_skeleton, wrist, target - wrist.Basis * PalmOffset, preserveEndOrientation: false, pole);
        if (refine)
        {
            // The first solve also changes palm-pad orientation. Re-evaluate that offset at the new wrist.
            wrist = _skeleton.GetBoneGlobalPose(arm.End);
            if ((wrist * PalmOffset).DistanceSquaredTo(target) > 0.000064f)
            {
                arm.Solve(_skeleton, wrist, target - wrist.Basis * PalmOffset, preserveEndOrientation: false, pole);
            }
        }
    }
}

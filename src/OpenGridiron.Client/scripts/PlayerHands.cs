// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

internal enum BallGrip { None, Carry, AuthoredTuck, TwoHands, Throw }
internal enum ContactGrip { None, Block, Wrap, Dive }

/// <summary>Cosmetic arm alignment on the shared PracticeHumanoid rig.</summary>
internal sealed partial class PlayerHands : SkeletonModifier3D
{
    private static readonly Vector3 PalmOffset = new(0, 0.055f, 0);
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
    private bool _alignmentActive;

    public Skeleton3D Skeleton => _skeleton;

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

    public void ResetAlignment()
    {
        _ballGrip = BallGrip.None;
        _ballTarget = null;
        _partner = null;
        _contactRequested = false;
        _contactGrip = ContactGrip.None;
        _contactWeight = 0;
        RefreshActive();
    }

    private void RefreshActive()
    {
        bool active = _ballGrip != BallGrip.None || _contactRequested || _contactWeight > 0;
        if (_alignmentActive != active)
        {
            _alignmentActive = active;
            Active = active;
        }
    }

    public Vector3 Palm(bool right) =>
        _skeleton.ToGlobal(_skeleton.GetBoneGlobalPose(right ? _right.End : _left.End) * PalmOffset);

    private Vector3 TuckOffset() =>
        _actor.GlobalBasis.X.Normalized() * 0.042f + Vector3.Up * 0.028f;

    public Vector3 CarryPalm()
    {
        Transform3D chest = _skeleton.GetBoneGlobalPose(_chest);
        return _skeleton.ToGlobal(chest.Origin + new Vector3(-0.245f, -0.055f, 0.23f));
    }

    public Transform3D HeldBallPose()
    {
        Vector3 position = Palm(right: true);
        Vector3 axis = _actor.GlobalBasis.Z.Normalized();
        if (_ballGrip == BallGrip.TwoHands)
        {
            Vector3 midpoint = position.Lerp(Palm(right: false), 0.5f);
            position = (position + TuckOffset()).Lerp(midpoint, _twoHandMix);
        }
        else if (_ballGrip == BallGrip.Throw)
        {
            Transform3D wrist = _skeleton.GlobalTransform * _skeleton.GetBoneGlobalPose(_right.End);
            axis = wrist.Basis.Y.Normalized().Lerp(axis, 0.35f).Normalized();
            position += Vector3.Up * 0.04f;
        }
        else
        {
            position += TuckOffset();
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
        if (!IsVisibleInTree())
        {
            return;
        }

        if (_ballGrip != BallGrip.None)
        {
            AlignBallHands();
            return;
        }

        float weight = _player.Active ? 1 - Mathf.Exp(-24 * (float)Math.Clamp(delta, 0, 0.1)) : 0;
        _contactWeight = Mathf.Lerp(_contactWeight, _contactRequested ? 1 : 0, weight);
        if (!_contactRequested && _contactWeight < 0.015f)
        {
            _contactWeight = 0;
            _partner = null;
            RefreshActive();
            return;
        }

        if (_partner is { } partner && ContactTargets(partner, _contactGrip) is { } targets)
        {
            float contactWeight = targets.Weight * _contactWeight;
            if (_fitTacklePose)
            {
                FitTacklePose(targets.Right.Lerp(targets.Left, 0.5f), contactWeight);
            }

            AlignPalm(_right, targets.Right, 0.42f, contactWeight);
            AlignPalm(_left, targets.Left, 0.42f, contactWeight);
        }
    }

    public (Vector3 Right, Vector3 Left, float Weight)? ContactTargets(ContactActor partner, ContactGrip grip)
    {
        Vector3 difference = _actor.GlobalPosition - partner.Root.GlobalPosition;
        difference.Y = 0;
        float distance = difference.Length();
        if (distance < 0.12f || distance > 1.65f)
        {
            return null;
        }

        Vector3 towardAttacker = difference / distance;
        Vector3 side = Vector3.Up.Cross(towardAttacker);
        bool blocking = grip == ContactGrip.Block;
        Vector3 center = partner.Hands?.ContactCenter(grip) ??
            partner.Root.GlobalPosition + Vector3.Up * partner.Height * (blocking ? 0.66f : 0.48f);
        float depth = partner.CollisionRadius * (blocking ? 0.61f : 0.27f);
        float width = partner.CollisionRadius * (blocking ? 0.48f : 0.76f);
        Vector3 near = center + towardAttacker * depth;
        float facing = _actor.GlobalBasis.Z.Normalized().Dot(-towardAttacker);
        float weight = (1 - Mathf.SmoothStep(1.12f, 1.65f, distance)) * Mathf.SmoothStep(-0.15f, 0.65f, facing);
        return (near + side * width, near - side * width, weight);
    }

    private Vector3 ContactCenter(ContactGrip grip)
    {
        int joint = grip == ContactGrip.Block ? _chest : _pelvis;
        Transform3D body = _skeleton.GetBoneGlobalPose(joint);
        float height = grip switch
        {
            ContactGrip.Block => 0.07f,
            ContactGrip.Dive => -0.45f,
            _ => 0.10f
        };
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
        if (_ballGrip == BallGrip.Carry)
        {
            AlignPalm(_right, CarryPalm(), 0.63f, _ballWeight);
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

    private void AlignPalm(TwoBonePose arm, Vector3 goal, float maxOffset, float weight, bool refine = false)
    {
        if (weight <= 0)
        {
            return;
        }

        Transform3D wrist = _skeleton.GetBoneGlobalPose(arm.End);
        Vector3 palm = _skeleton.ToGlobal(wrist * PalmOffset);
        Vector3 corrected = palm + (goal - palm).LimitLength(maxOffset) * weight;
        Vector3 target = _skeleton.ToLocal(corrected);
        arm.Solve(_skeleton, wrist, target - wrist.Basis * PalmOffset, preserveEndOrientation: false);
        if (refine)
        {
            // The first solve also changes palm-pad orientation. Re-evaluate that offset at the new wrist.
            wrist = _skeleton.GetBoneGlobalPose(arm.End);
            if ((wrist * PalmOffset).DistanceSquaredTo(target) > 0.000064f)
            {
                arm.Solve(_skeleton, wrist, target - wrist.Basis * PalmOffset, preserveEndOrientation: false);
            }
        }
    }
}

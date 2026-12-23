// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// How an athlete who is not running keeps his feet: a blocker's base, a kick slide, a rusher's drive, a defender
/// breaking down. Distances are metres on the reference rig, times seconds.
/// </summary>
/// <param name="Width">Between the ankles.</param>
/// <param name="Stagger">How far the left foot stands ahead of the right; negative puts the right one ahead.</param>
/// <param name="Behind">How far the base trails the body: a man driving forward leans past his feet.</param>
/// <param name="StepSeconds">Time in the air for one step.</param>
/// <param name="Lift">Height of a step.</param>
/// <param name="ChopSeconds">Rest between steps when nothing forces one; zero stands still.</param>
/// <param name="Slack">How far a planted foot may be out of place before it steps.</param>
/// <param name="ToeOut">Turn-out of each foot, radians.</param>
/// <param name="HipDrop">Extra sink of the hips.</param>
/// <param name="Yaw">The way the base is turned from the way the skeleton faces, radians to his left: a passer stands side on.</param>
internal readonly record struct FootworkStyle(
    float Width, float Stagger, float Behind, float StepSeconds, float Lift, float ChopSeconds, float Slack,
    float ToeOut = 0.18f, float HipDrop = 0f, float Yaw = 0f)
{
    /// <summary>Side on to the line with the weight on the balls of the feet, never quite still.</summary>
    public static FootworkStyle Passer(bool left) =>
        new(0.47f, left ? -0.058f : 0.058f, 0f, 0.17f, 0.045f, 0.30f, 0.11f, 0.10f, 0f, left ? 1.117f : -1.117f);

    /// <summary>Under a kick: a wide, easy base, small quick corrections, never quite still.</summary>
    public static readonly FootworkStyle Fielder = new(0.46f, 0.08f, 0f, 0.17f, 0.05f, 0.34f, 0.10f, 0.16f, 0.02f);

    /// <summary>Square to the snap, going back with it.</summary>
    public static readonly FootworkStyle Gather = new(0.42f, -0.12f, 0f, 0.18f, 0.045f, 0f, 0.12f, 0.12f);

    /// <summary>Short, powerful steps under a man moving another man.</summary>
    public static readonly FootworkStyle Drive = new(0.40f, 0.10f, 0.20f, 0.17f, 0.085f, 0.05f, 0.09f, 0.22f, 0.02f);

    /// <summary>A wide, patient base that gives ground without crossing.</summary>
    public static readonly FootworkStyle PassSet = new(0.56f, 0.14f, 0.02f, 0.19f, 0.055f, 0.20f, 0.11f, 0.26f, 0.03f);

    /// <summary>Taking a bull rush: base widened behind him, feet replaced only when they have to be.</summary>
    public static readonly FootworkStyle Anchor = new(0.62f, 0.22f, 0.24f, 0.15f, 0.045f, 0.30f, 0.12f, 0.30f, 0.09f);

    /// <summary>Working for hand position on the balls of the feet.</summary>
    public static readonly FootworkStyle Fight = new(0.44f, 0.18f, 0.10f, 0.18f, 0.075f, 0.12f, 0.10f, 0.20f, 0.02f);

    /// <summary>Going over backward: quick, short steps that never quite get back under him.</summary>
    public static readonly FootworkStyle Reel = new(0.42f, 0.08f, -0.17f, 0.15f, 0.06f, 0f, 0.13f, 0.20f);

    /// <summary>Two or three quick ones on the spot, with the weight really going over each.</summary>
    public static readonly FootworkStyle FootFire = new(0.40f, 0.12f, 0.02f, 0.105f, 0.075f, 0.01f, 0.06f, 0.12f, 0.03f);

    /// <summary>Short slides in front of a receiver, never crossing.</summary>
    public static readonly FootworkStyle Shuffle = new(0.52f, 0.04f, 0f, 0.13f, 0.045f, 0.22f, 0.10f, 0.14f, 0.03f);

    /// <summary>Breaking down in front of a man in space.</summary>
    public static readonly FootworkStyle Mirror = new(0.50f, 0.06f, 0f, 0.16f, 0.050f, 0.10f, 0.12f, 0.16f, 0.04f);
}

/// <summary>
/// Steps an athlete's feet under a body that something else is moving. Each foot is planted at a fixed spot on the
/// turf until the body has left it behind, then lifts and lands where the body is going, so a man who is pushed,
/// turned or stalemated takes the short corrective steps he would really take and never skates. It draws only: the
/// committed root, position and heading are read, never written.
/// </summary>
internal sealed partial class FootworkModifier : SkeletonModifier3D
{
    private static readonly string[] Needed = ["Thigh.L", "Shin.L", "Foot.L", "Thigh.R", "Shin.R", "Foot.R", "Pelvis"];
    private const float AnkleHeight = 0.110f;
    private const float ToeAhead = 0.180f;
    private const float FadeInPerSecond = 14f;
    private const float FadeOutPerSecond = 8f;
    private const float MaximumLead = 0.34f;
    private const float MinimumFeetApart = 0.17f;

    private Skeleton3D _skeleton = null!;
    private AnimationPlayer _player = null!;
    private Node3D _actor = null!;
    private Foot _left = null!;
    private Foot _right = null!;
    private int _pelvis;
    private int _pelvisParent;
    private float _legLength;
    private FootworkStyle _style;
    private bool _wanted;
    private float _weight;
    private Vector3? _lastBase;
    private Vector3 _velocity;
    private float _rest;
    private bool _leftLast;
    private float _drop;
    private Vector2 _sway;

    private sealed class Foot(Skeleton3D skeleton, string side, float sign)
    {
        public readonly TwoBonePose Chain = new(skeleton, skeleton.FindBone($"Thigh.{side}"),
            skeleton.FindBone($"Shin.{side}"), skeleton.FindBone($"Foot.{side}"));
        public readonly int Hip = skeleton.FindBone($"Thigh.{side}");
        public readonly Basis Rest = skeleton.GetBoneGlobalRest(skeleton.FindBone($"Foot.{side}")).Basis;
        public readonly float Sign = sign;
        public Vector3 Spot;
        public float Yaw;
        public Vector3 From;
        public float FromYaw;
        public float FromHeight;
        public float Swing = 1f;
        public float SwingSeconds = 0.2f;
        public bool Planted => Swing >= 1f;
    }

    public static FootworkModifier? Attach(Node3D model, AnimationPlayer player)
    {
        if (model.FindChildren("*", "Skeleton3D", owned: false).FirstOrDefault() is not Skeleton3D skeleton ||
            Needed.Any(bone => skeleton.FindBone(bone) < 0))
        {
            return null;
        }

        int pelvis = skeleton.FindBone("Pelvis");
        var modifier = new FootworkModifier
        {
            Name = "Footwork",
            Active = false,
            _skeleton = skeleton,
            _player = player,
            _actor = model.GetParent<Node3D>(),
            _left = new Foot(skeleton, "L", 1f),
            _right = new Foot(skeleton, "R", -1f),
            _pelvis = pelvis,
            _pelvisParent = skeleton.GetBoneParent(pelvis),
            _legLength = skeleton.GetBoneRest(skeleton.FindBone("Shin.L")).Origin.Length() +
                skeleton.GetBoneRest(skeleton.FindBone("Foot.L")).Origin.Length()
        };
        skeleton.AddChild(modifier);
        return modifier;
    }

    /// <summary>The feet are being placed here rather than by the clip.</summary>
    public bool Stepping => _wanted;

    public float Weight => _weight;

    /// <summary>Takes over the legs, or keeps them with a new style. Null hands them back to the clip.</summary>
    public void Set(FootworkStyle? style)
    {
        if (style is { } next)
        {
            _style = next;
            if (!_wanted)
            {
                _wanted = true;
                _lastBase = null;
                _rest = 0f;
                _fresh = _weight < 0.05f;
            }

            Active = true;
        }
        else
        {
            _wanted = false;
        }
    }

    private bool _fresh;

    /// <summary>Drops the feet at once, for a body something else has taken over completely.</summary>
    public void Clear()
    {
        _wanted = false;
        _weight = 0f;
        _drop = 0f;
        _sway = Vector2.Zero;
        _lastBase = null;
        Active = false;
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        if (!_player.Active || !IsVisibleInTree())
        {
            return;
        }

        float dt = (float)Math.Clamp(delta, 0.0, 0.05);
        _weight = Mathf.MoveToward(_weight, _wanted ? 1f : 0f, (_wanted ? FadeInPerSecond : FadeOutPerSecond) * dt);
        if (_weight <= 0f && !_wanted)
        {
            Clear();
            return;
        }

        Transform3D world = _skeleton.GlobalTransform;
        Transform3D local = world.AffineInverse();
        float scale = world.Basis.Y.Length();
        float floor = _actor.GlobalPosition.Y;
        Vector3 ahead = Level(world.Basis.Z).Rotated(Vector3.Up, _style.Yaw);
        var side = new Vector3(ahead.Z, 0f, -ahead.X);
        float yaw = Mathf.Atan2(ahead.X, ahead.Z);
        Vector3 root = Level2(world.Origin, floor);
        if (_lastBase is { } last && dt > 1e-5f)
        {
            Vector3 speed = (root - last) / dt;
            // A handoff or a re-spotted body is not a stride.
            _velocity = speed.LengthSquared() < 64f ? _velocity.Lerp(speed, 1f - Mathf.Exp(-14f * dt)) : Vector3.Zero;
        }
        else
        {
            _velocity = Vector3.Zero;
        }

        _lastBase = root;
        if (_fresh)
        {
            _fresh = false;
            Adopt(_left, world, floor, yaw);
            Adopt(_right, world, floor, yaw);
        }

        Step(_left, _right, Home(_left, root, ahead, side, scale), yaw, ahead, side, scale, dt);
        Step(_right, _left, Home(_right, root, ahead, side, scale), yaw, ahead, side, scale, dt);
        _rest = _left.Planted && _right.Planted ? _rest + dt : 0f;

        // The hips settle over whichever foot is down and drop only as far as the longer leg needs.
        Transform3D pelvis = _skeleton.GetBoneGlobalPose(_pelvis);
        float lean = (_left.Planted ? 1f : 0f) - (_right.Planted ? 1f : 0f);
        _sway = _sway.Lerp(new Vector2(lean * 0.022f, _left.Planted && _right.Planted ? 0f : 0.012f), 1f - Mathf.Exp(-12f * dt));
        (Transform3D foot, Vector3 ankle) left = Drawn(_left, local, floor, scale);
        (Transform3D foot, Vector3 ankle) right = Drawn(_right, local, floor, scale);
        float needed = MathF.Max(Shortfall(_left, left.ankle), Shortfall(_right, right.ankle)) + _style.HipDrop;
        _drop = Mathf.Lerp(_drop, MathF.Min(needed, 0.32f), 1f - Mathf.Exp(-(needed > _drop ? 22f : 9f) * dt));
        Vector3 shift = new Vector3(_sway.X, _sway.Y - _drop, 0f) * _weight;
        Transform3D animatedL = _skeleton.GetBoneGlobalPose(_left.Chain.End);
        Transform3D animatedR = _skeleton.GetBoneGlobalPose(_right.Chain.End);
        Basis parent = _skeleton.GetBoneGlobalPose(_pelvisParent).Basis;
        _skeleton.SetBonePosePosition(_pelvis, _skeleton.GetBonePosePosition(_pelvis) + parent.Inverse() * shift);
        Solve(_left, animatedL, left.foot, left.ankle, pelvis.Basis);
        Solve(_right, animatedR, right.foot, right.ankle, pelvis.Basis);
    }

    /// <summary>Where the foot is now, so taking over the legs moves nothing.</summary>
    private void Adopt(Foot foot, Transform3D world, float floor, float yaw)
    {
        Vector3 ankle = world * _skeleton.GetBoneGlobalPose(foot.Chain.End).Origin;
        foot.Spot = Level2(ankle, floor);
        Vector3 toe = world.Basis * (_skeleton.GetBoneGlobalPose(foot.Chain.End).Basis * foot.Rest.Inverse()).Z;
        foot.Yaw = new Vector2(toe.X, toe.Z).LengthSquared() > 0.05f ? Mathf.Atan2(toe.X, toe.Z) : yaw;
        float height = ankle.Y - floor - AnkleHeight * world.Basis.Y.Length();
        foot.From = foot.Spot;
        foot.FromYaw = foot.Yaw;
        foot.FromHeight = MathF.Max(0f, height);
        // One already in the air finishes its step; one on the turf stays where it is.
        foot.Swing = height > 0.05f ? 0.35f : 1f;
        foot.SwingSeconds = _style.StepSeconds;
    }

    private Vector3 Home(Foot foot, Vector3 root, Vector3 ahead, Vector3 side, float scale)
    {
        Vector3 lead = (_velocity * (_style.StepSeconds * 0.9f + 0.05f)).LimitLength(MaximumLead);
        return root + lead + side * (foot.Sign * _style.Width * 0.5f * scale) +
            ahead * ((foot.Sign * _style.Stagger * 0.5f - _style.Behind) * scale);
    }

    private void Step(Foot foot, Foot other, Vector3 home, float yaw, Vector3 ahead, Vector3 side, float scale, float dt)
    {
        float turned = yaw - foot.Sign * -_style.ToeOut;
        if (foot.Planted)
        {
            float speed = _velocity.Length();
            float miss = foot.Spot.DistanceTo(home) / (_style.Slack * scale);
            miss = MathF.Max(miss, MathF.Abs(Mathf.AngleDifference(foot.Yaw, turned)) / 0.42f);
            float otherMiss = other.Spot.DistanceTo(Home(other, _lastBase!.Value, ahead, side, scale)) / (_style.Slack * scale);
            bool turnToGo = other.Planted ? miss >= otherMiss || _leftLast != (foot == _left) && miss > 0.6f * otherMiss
                : speed > 1.1f && other.Swing > 0.62f;
            bool restless = _style.ChopSeconds > 0f && _rest > _style.ChopSeconds && _leftLast != (foot == _left) &&
                other.Planted;
            // A foot far out of place goes even out of turn.
            if (!((miss >= 1f && turnToGo) || restless || (miss > 2.6f && other.Swing > 0.5f)))
            {
                return;
            }

            _leftLast = foot == _left;
            foot.From = foot.Spot;
            foot.FromYaw = foot.Yaw;
            foot.FromHeight = 0f;
            foot.Swing = 0f;
            foot.SwingSeconds = _style.StepSeconds * Mathf.Lerp(1f, 0.74f, Mathf.Clamp(speed / 2.4f, 0f, 1f));
        }

        // Never land across the other foot.
        float apart = (home - other.Spot).Dot(side) * foot.Sign;
        float least = MinimumFeetApart * scale;
        if (apart < least)
        {
            home += side * (foot.Sign * (least - apart));
        }

        foot.Swing = MathF.Min(1f, foot.Swing + dt / MathF.Max(0.05f, foot.SwingSeconds));
        float t = foot.Swing;
        float travel = t * t * (3f - 2f * t);
        foot.Spot = foot.From.Lerp(home, travel);
        foot.Yaw = Mathf.LerpAngle(foot.FromYaw, turned, travel);
        if (t >= 1f)
        {
            foot.From = foot.Spot;
        }
    }

    /// <summary>The foot bone and ankle, in skeleton space, for where this foot is in its step.</summary>
    private (Transform3D Foot, Vector3 Ankle) Drawn(Foot foot, Transform3D local, float floor, float scale)
    {
        float t = foot.Swing;
        float lift = foot.Planted ? 0f : MathF.Sin(t * Mathf.Pi) * _style.Lift * scale + foot.FromHeight * (1f - t) * (1f - t);
        // Rolls off the toes, lands flat; a planted foot the hips have passed comes up on its toes too.
        Vector3 toe = new(Mathf.Sin(foot.Yaw), 0f, Mathf.Cos(foot.Yaw));
        float passed = (_lastBase!.Value - foot.Spot).Dot(toe) / scale;
        float roll = foot.Planted
            ? Mathf.SmoothStep(0.16f, 0.46f, passed) * 0.62f
            : Mathf.Sin(MathF.Min(1f, t * 1.6f) * Mathf.Pi) * 0.42f;
        var sole = new Basis(Vector3.Up, foot.Yaw) * new Basis(Vector3.Right, roll);
        Vector3 ball = foot.Spot + toe * (ToeAhead * scale) + Vector3.Up * lift;
        Vector3 ankle = ball + sole * (new Vector3(0f, AnkleHeight, -ToeAhead) * scale);
        ankle.Y = MathF.Max(ankle.Y, floor + AnkleHeight * scale);
        Basis turn = local.Basis.Orthonormalized();
        return (new Transform3D(turn * sole * foot.Rest, Vector3.Zero), local * ankle);
    }

    private float Shortfall(Foot foot, Vector3 ankle)
    {
        Vector3 hip = _skeleton.GetBoneGlobalPose(foot.Hip).Origin;
        Vector3 across = (hip - ankle) with { Y = 0f };
        float reach = _legLength * 0.975f;
        float upright = MathF.Sqrt(MathF.Max(0.04f, reach * reach - across.LengthSquared()));
        return MathF.Max(0f, hip.Y - ankle.Y - upright);
    }

    private void Solve(Foot foot, Transform3D animated, Transform3D drawn, Vector3 ankle, Basis pelvis)
    {
        Vector3 target = animated.Origin.Lerp(ankle, _weight);
        Quaternion pose = animated.Basis.GetRotationQuaternion().Slerp(drawn.Basis.GetRotationQuaternion(), _weight);
        // Knees go over the toes and a little outside them.
        Vector3 toe = (new Basis(pose) * foot.Rest.Inverse()).Z;
        Vector3 pole = (toe with { Y = 0f }).Normalized() + Vector3.Right.Rotated(Vector3.Up, _style.Yaw) * (foot.Sign * 0.16f);
        foot.Chain.Solve(_skeleton, new Transform3D(new Basis(pose), _skeleton.GetBoneGlobalPose(foot.Chain.End).Origin),
            target, preserveEndOrientation: true, pole: pole);
    }

    private static Vector3 Level(Vector3 direction)
    {
        direction.Y = 0f;
        return direction.LengthSquared() > 1e-8f ? direction.Normalized() : Vector3.Back;
    }

    private static Vector3 Level2(Vector3 point, float floor) => new(point.X, floor, point.Z);
}

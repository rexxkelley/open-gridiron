// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>Stabilizes planted cleats after the gait mixer has evaluated the pose.</summary>
internal sealed partial class FootPlantModifier : SkeletonModifier3D
{
    private const float MaximumCorrectionMeters = 0.25f;
    // The held Brake and Idle plants keep their cleats while the hips unwind from the travel and the facing spins over
    // them, which sweeps a foot further than a stride's correction; the next step releases it.
    private const float PlantCorrectionMeters = 0.45f;
    private static readonly Vector3 HeelStud = new(0, -0.110f, -0.012f);
    internal static readonly Vector3 ToeStud = new(0, -0.110f, 0.180f);
    // A sole within a centimetre of the turf takes weight and stays planted until it lifts four.
    private const float ContactHeightMeters = 0.01f;
    private const float ReleaseHeightMeters = 0.04f;
    // Outside its stance window a cleat clears the turf by at least this much, even where a short, slow step skims.
    private const float SwingClearanceMeters = 0.015f;
    // Share of a stride either side of the authored stance in which a touching sole may still plant.
    private const float ContactSlackPhase = 0.12f;
    private const float ReleaseRatePerSecond = 24f;
    private const float StepRatePerSecond = 15f;
    private const float StepLiftMeters = 0.055f;
    private const float StepDoneMeters = 0.06f;
    private AnimationPlayer _player = null!;
    private Node3D _playerRoot = null!;
    private Leg _left;
    private Leg _right;
    private float _stanceFraction;
    private float _reach = MaximumCorrectionMeters;

    private struct Leg(Skeleton3D skeleton, int thigh, int shin, int foot)
    {
        public readonly TwoBonePose Chain = new(skeleton, thigh, shin, foot);
        public readonly Basis RestFoot = skeleton.GetBoneGlobalRest(foot).Basis.Inverse();
        public Vector3? Anchor;
        public Vector3 Offset;
        public bool HeelDown;
        /// <summary>Left too far behind to hold, it has come up and is being put down again where he needs it.</summary>
        public bool Stepping;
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
            // The authored plant and the standing idle are not cyclic: whichever sole is on the turf holds it, so a
            // plant settling into a stand does not slide its feet back under the hips.
            "Brake" or "Idle" => 1f,
            _ => 0f
        };
        // Leaving the gaits, the planted corrections ease away before the modifier switches off.
        _stanceFraction = stanceFraction;
        _reach = gait is "Brake" or "Idle" ? PlantCorrectionMeters : MaximumCorrectionMeters;
        Active |= stanceFraction > 0;
    }

    /// <summary>The left cleat is held further from where the pose draws it than the right.</summary>
    public bool LeftFootDisplaced => _left.Offset.LengthSquared() > _right.Offset.LengthSquared();

    /// <summary>The pose stands the left foot behind the right one.</summary>
    public bool LeftFootBack => GetSkeleton() is { } skeleton &&
        skeleton.GetBoneGlobalPose(_left.Chain.End).Origin.Z < skeleton.GetBoneGlobalPose(_right.Chain.End).Origin.Z;

    /// <summary>The left cleat is pinned to the turf.</summary>
    public bool LeftFootPlanted => _left.Anchor.HasValue;

    /// <summary>A one-shot or contact clip takes over the legs at once.</summary>
    public void Release()
    {
        _stanceFraction = 0;
        Active = false;
        Clear();
    }

    /// <summary>Stance share of the phase-locked forward gait blend.</summary>
    /// <param name="load">How hard he is changing direction, 0..1: a foot he is pushing off holds further from its stride.</param>
    public void SetStanceFraction(float stanceFraction, float load = 0f)
    {
        if (float.IsFinite(stanceFraction) && stanceFraction > 0)
        {
            _reach = Mathf.Lerp(MaximumCorrectionMeters, PlantCorrectionMeters, load);
            _stanceFraction = Mathf.Clamp(stanceFraction, 0.1f, 0.7f);
            Active = true;
        }
    }

    /// <summary>
    /// A snap starts the feet fresh. Crossfades keep the anchors: a planted cleat stays put while the clips trade
    /// the pose above it, and gives way only at the leg's reach.
    /// </summary>
    public void NotifyGaitTransition(bool snap)
    {
        if (snap)
        {
            Clear();
        }
    }

    private void Clear()
    {
        _left.Anchor = null;
        _right.Anchor = null;
        _left.Offset = Vector3.Zero;
        _right.Offset = Vector3.Zero;
        _left.Stepping = _right.Stepping = false;
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        if (!_player.Active || !_player.IsPlaying() || !IsVisibleInTree() || GetSkeleton() is not { } skeleton)
        {
            Clear();
            return;
        }

        float dt = (float)Math.Clamp(delta, 0.0, 0.1);
        float phase = (float)(_player.CurrentAnimationPosition / _player.CurrentAnimationLength);
        Transform3D world = skeleton.GlobalTransform;
        Transform3D local = world.AffineInverse();
        float floor = _playerRoot.GlobalPosition.Y;
        Plant(skeleton, world, local, floor, dt, ref _left, phase % 1f);
        Plant(skeleton, world, local, floor, dt, ref _right, (phase + 0.5f) % 1f);
        if (_stanceFraction <= 0 && _left.Offset.LengthSquared() < 1e-6f && _right.Offset.LengthSquared() < 1e-6f)
        {
            Active = false;
            Clear();
        }
    }

    private void Plant(Skeleton3D skeleton, Transform3D world, Transform3D local, float floor, float dt, ref Leg leg,
        float phase)
    {
        Transform3D animatedFoot = skeleton.GetBoneGlobalPose(leg.Chain.End);
        Transform3D worldFoot = world * animatedFoot;
        Vector3 ankle = worldFoot.Origin;
        // Approximate the sole with the heel and forefoot studs in the reference rig's rest space; the lower one
        // carries the weight, so the plant pins that stud and the foot rolls from heel to toe about it.
        Basis sole = worldFoot.Basis * leg.RestFoot;
        Vector3 heel = sole * HeelStud;
        Vector3 toe = sole * ToeStud;
        bool heelDown = heel.Y <= toe.Y;
        Vector3 stud = ankle + (heelDown ? heel : toe);
        float height = stud.Y - floor;
        // The gait phase says when a foot may bear weight; the animated sole says when it actually reaches the turf,
        // which a lean or a cut can move a little either side of the authored window.
        bool mayBear = _stanceFraction > 0 &&
            (phase < _stanceFraction + ContactSlackPhase || phase > 1f - ContactSlackPhase);
        bool contact = mayBear && height <= (leg.Anchor.HasValue ? ReleaseHeightMeters : ContactHeightMeters);
        Vector3 offset;
        if (contact && !leg.Stepping && leg.Anchor is { } held)
        {
            // Past the leg's reach a cleat is picked up and set down again, not dragged over the turf.
            float strain = new Vector2(held.X - stud.X, held.Z - stud.Z).Length();
            leg.Stepping = strain > MathF.Max(_reach, MathF.Min(leg.Offset.Length(), PlantCorrectionMeters)) + 0.004f;
        }

        if (leg.Stepping)
        {
            leg.Anchor = null;
            offset = (leg.Offset with { Y = 0f }) * Mathf.Exp(-StepRatePerSecond * dt);
            float left = offset.Length();
            leg.Stepping = contact && left > StepDoneMeters;
            offset.Y = MathF.Max(0f, floor - stud.Y) + StepLiftMeters * Mathf.SmoothStep(0f, 0.16f, left);
        }
        else if (contact)
        {
            Vector3 drawn = stud + leg.Offset;
            if (leg.Anchor is not { } anchor || leg.HeelDown != heelDown)
            {
                // Touchdown, or the roll onto the other stud: pin it where it is drawn now so nothing pops.
                anchor = new Vector3(drawn.X, floor, drawn.Z);
                leg.HeelDown = heelDown;
            }

            // Stepping out of a held plant, a cleat still on the turf keeps what it holds until it lifts.
            float reach = MathF.Max(_reach, MathF.Min(leg.Offset.Length(), PlantCorrectionMeters));
            offset = new Vector3(anchor.X - stud.X, floor - stud.Y, anchor.Z - stud.Z).LimitLength(reach);
            // The anchor stays where the cleat is drawn: past the leg's reach it gives way instead of being dragged
            // back later.
            leg.Anchor = new Vector3(stud.X + offset.X, floor, stud.Z + offset.Z);
        }
        else
        {
            leg.Anchor = null;
            // Lifting off, the correction eases away; a swinging foot never dips through or scuffs the turf.
            offset = leg.Offset * Mathf.Exp(-ReleaseRatePerSecond * dt);
            offset.Y = MathF.Max(offset.Y, floor + (mayBear ? 0 : SwingClearanceMeters) - stud.Y);
            offset = offset.LimitLength(PlantCorrectionMeters);
        }

        leg.Offset = offset;
        if (offset.LengthSquared() < 0.000001f)
        {
            return;
        }

        // Aim the knee over the toes. Projecting the animated knee against a displaced ankle can flip the bend
        // plane as the old plant falls behind the hip in a turn, even when the cleat is still pointing forward.
        Vector3 kneeForward = sole.Z with { Y = 0 };
        leg.Chain.Solve(skeleton, animatedFoot, local * (ankle + offset), preserveEndOrientation: true,
            pole: local.Basis * kneeForward);
    }
}

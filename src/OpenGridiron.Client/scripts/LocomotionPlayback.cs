// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>Gait playback and cosmetic body lean for the shared PracticeHumanoid clips.</summary>
internal sealed class LocomotionPlayback
{
    // Authored ground speeds of the in-place loops (content/assets/source/m1/locomotion.py).
    private static readonly Dictionary<string, float> NominalSpeeds = new(StringComparer.Ordinal)
    {
        ["Idle"] = 0,
        ["Walk"] = 1.5f,
        ["Jog"] = 3.4f,
        ["Run"] = 4.8f,
        ["Sprint"] = 6.8f,
        ["StrafeLeft"] = 1.30f,
        ["StrafeRight"] = 1.30f,
        ["Backpedal"] = 2.7f
    };

    private static readonly float[] ForwardStance = [0.58f, 0.36f, 0.28f, 0.22f];
    // Cycles (two steps) per second. A near-stationary turn still needs steps around the body.
    private const float SpinCadence = 0.55f;
    private const float MaximumCadence = 2.6f;
    // Normalized phase at which the left foot is under the hips in the slow forward gaits (mid-stance of the walk).
    private const double LeftMidStancePhase = 0.27;
    private readonly Node3D model;
    private readonly AnimationPlayer player;
    private readonly IReadOnlyDictionary<string, StringName> clips;
    private readonly FootPlantModifier? _feet;
    private readonly GaitBlendModifier? _blend;
    private readonly StrideModifier? _stride;
    private readonly float[] _forwardSpeeds = new float[GaitBlendModifier.ForwardGaits.Length];
    private readonly float[] _forwardStrides = new float[GaitBlendModifier.ForwardGaits.Length];
    private readonly float[] _weights = new float[GaitBlendModifier.ForwardGaits.Length];
    private readonly Vector3 _restRotation;
    private readonly float _idlePhaseOffset;
    // Committed ticks arrive at the default 60 Hz; a cut keeps reading as a cut for about a third of a second.
    private const float CarveDecayPerTick = 1f / (0.35f * SimulationConfiguration.DefaultTickRateHz);
    private const string BrakeClip = "Brake";
    // Ground the authored plant covers with its feet set: the stopping distance left when it may start.
    private const float PlantReachMeters = 0.45f;
    // What a skill athlete drives off with, and how much faster than his ground speed he then runs the cycle.
    private const float FullDrive = 6f;
    private const float EffortSpeed = 2.4f;
    private double _fadeSeconds = 0.15;
    private float _carving;
    private bool _braking;
    private float _effort;
    private StrideStyle _style = StrideStyle.Neutral;
    private Vector2 _targetLean;
    private Vector2 _lean;
    private float _targetVisualYaw;
    private float _visualYaw;

    public LocomotionPlayback(Node3D model, AnimationPlayer player, IReadOnlyDictionary<string, StringName> clips,
        int playerId = 0)
    {
        this.model = model;
        this.player = player;
        this.clips = clips;
        _feet = FootPlantModifier.Attach(model, player);
        _blend = GaitBlendModifier.Attach(model, player, clips);
        _stride = StrideModifier.Attach(model, player);
        _restRotation = model.Rotation;
        _idlePhaseOffset = BodyPolishModifier.PhaseOffsetFor(playerId);
        for (int i = 0; i < GaitBlendModifier.ForwardGaits.Length; i++)
        {
            string gait = GaitBlendModifier.ForwardGaits[i];
            _forwardSpeeds[i] = NominalSpeeds[gait];
            // One loop covers two steps; at its authored speed it travels this far.
            _forwardStrides[i] = clips.TryGetValue(gait, out StringName? name) && player.HasAnimation(name)
                ? NominalSpeeds[gait] * (float)player.GetAnimation(name).Length
                : 0f;
        }
    }

    public static IEnumerable<string> Gaits => NominalSpeeds.Keys;

    public static bool IsForwardGait(string? clip) => clip is "Walk" or "Jog" or "Run" or "Sprint";

    /// <summary>The phase-locked forward gait blend, when the rig carries all four forward loops.</summary>
    public GaitBlendModifier? Blend => _blend;

    public static bool IsGait(string clip) => NominalSpeeds.ContainsKey(clip);

    /// <summary>A gait loop or one of the authored plant and cut transitions between them.</summary>
    public static bool IsLocomotion(string? clip) => clip is null || IsGait(clip) || clip is BrakeClip or "CutLeft" or "CutRight";

    public static double CrossfadeSeconds(string? from, string to)
    {
        if (from is null)
        {
            return 0.16;
        }

        if (!IsGait(from))
        {
            // Coming out of stance or contact into movement. A hand-down stance rises through its get-off
            // instead of popping upright.
            return ContactAnimationPlan.IsLineStance(from) || from is ContactAnimationPlan.TightEndStance ? 0.3 : 0.18;
        }

        if (from == "Idle" || to == "Idle")
        {
            return 0.20;
        }

        if (to is "Sprint" or "StrafeLeft" or "StrafeRight" ||
            (from == "Sprint" && to == "Run") ||
            (from is "StrafeLeft" or "StrafeRight" && to != from))
        {
            return 0.10;
        }

        return 0.15;
    }

    public string? Play(PracticeMotion motion, string? current, bool snap)
    {
        _targetLean = motion.Lean;
        // The facing swings back and forth through a weave; remember the turn so the runner does not drop into
        // a shuffle each time the facing reverses.
        _carving = snap ? motion.Carving : MathF.Max(motion.Carving, _carving - CarveDecayPerTick);
        if (!snap && IsForwardGait(current) && Reversing(motion))
        {
            // Slowing into a reversal the facing spins past the travel; the runner keeps stepping forward into the
            // plant rather than breaking into a shuffle.
            _carving = 1;
        }

        string gait = motion.SelectGait(snap ? null : current, _carving);
        if (!snap && clips.TryGetValue(BrakeClip, out StringName? brake) && Brake(motion, current, brake))
        {
            return BrakeClip;
        }

        if (!clips.ContainsKey(gait))
        {
            gait = motion.Speed < 2.5f ? "Walk" : "Jog";
        }

        if (!clips.TryGetValue(gait, out StringName? animation))
        {
            gait = "Idle";
            if (!clips.TryGetValue(gait, out animation))
            {
                return current;
            }
        }

        bool wasPlaying = player.IsPlaying();
        float nominalSpeed = NominalSpeeds[gait];
        if (gait != current || !wasPlaying)
        {
            // The moving loops begin with the same foot in stance, even though their lengths differ.
            bool matchPhase = !snap && wasPlaying && nominalSpeed > 0 && current is not null &&
                NominalSpeeds.TryGetValue(current, out float outgoingSpeed) && outgoingSpeed > 0;
            double phase = matchPhase ? player.CurrentAnimationPosition / player.CurrentAnimationLength : 0;
            bool start = !snap && wasPlaying && IsForwardGait(gait) && current == "Idle";
            if (start)
            {
                // Stepping off from a stand: the foot that stands closest to where the gait draws it stays planted
                // at mid-stance and the other takes the first step, instead of the cycle opening on a heel strike
                // half a stride ahead of a planted foot.
                phase = LeftMidStancePhase + (_feet?.LeftFootDisplaced == true ? 0.5 : 0);
            }

            double blend = snap ? 0 : CrossfadeSeconds(current, gait);
            _fadeSeconds = Math.Max(blend, 0.05);
            player.Play(animation, blend);
            ClipTelemetry.Started(gait);
            _feet?.NotifyGaitTransition(snap);
            _feet?.SetGait(gait);
            if (matchPhase || start)
            {
                player.Seek(phase * player.CurrentAnimationLength, update: false);
            }
            else if (gait == "Idle" && _idlePhaseOffset > 0f)
            {
                player.Seek(_idlePhaseOffset * player.CurrentAnimationLength, update: false);
            }
        }

        // Speeds are compared on the authored rig; a taller athlete covers more ground per stride.
        float rigSpeed = motion.Speed / MathF.Max(model.Scale.Z, 0.01f);
        bool forward = _blend is not null && IsForwardGait(gait) && _forwardStrides.All(stride => stride > 0);
        if (forward)
        {
            // Blend neighbouring gaits by speed and step at the cadence that makes the blended stride match the
            // ground speed, including walking away from a stop. Only a fast turn needs a minimum cadence.
            // Driving off, he runs harder than he is moving yet: quick short steps with the knees and arms of a sprint.
            float effort = Mathf.Clamp(motion.Drive.Y / FullDrive, 0f, 1f) * (1f - Mathf.SmoothStep(5.5f, 7.5f, rigSpeed));
            _effort = Mathf.Lerp(_effort, effort, effort > _effort ? 0.35f : 0.08f);
            float cadence = Mathf.Clamp(
                GaitBlendModifier.Blend(rigSpeed + EffortSpeed * _effort, _forwardSpeeds, _forwardStrides, _weights) / _style.Stride,
                MathF.Abs(motion.YawRateRadiansPerSecond) > 2f ? SpinCadence : 0f, MaximumCadence);
            // Braking and turning are done in shorter steps, with the outside foot down for the turn.
            cadence = MathF.Min(MaximumCadence, cadence * (1f + 0.16f * Mathf.Clamp(-motion.Drive.Y / 9f, 0f, 1f)) * Steer(motion, rigSpeed));
            float stance = 0, stride = 0;
            for (int i = 0; i < _weights.Length; i++)
            {
                stance += _weights[i] * ForwardStance[i];
                stride += _weights[i] * _forwardStrides[i];
            }

            _stride?.Set(motion.Drive, cadence > 0.05f && stride > 0f ? rigSpeed / (cadence * stride) : 1f, TravelOffset(motion));

            player.SpeedScale = cadence * (float)player.CurrentAnimationLength;
            _blend!.SetBlend(_weights, cadence, forward: true, (float)_fadeSeconds);
            _blend.SetTravelOffset(TravelOffset(motion), 1f - _carving);
            _feet?.SetStanceFraction(stance, Mathf.SmoothStep(5f, 12f, motion.Drive.Length()));
        }
        else
        {
            // Faster is partly quicker feet and partly longer steps; feet alone would blur.
            float scale = nominalSpeed > 0 ? rigSpeed / nominalSpeed : 1;
            bool slide = gait is "StrafeLeft" or "StrafeRight";
            float quicker = Mathf.Clamp(_stride is null ? scale : MathF.Pow(MathF.Max(scale, 0.01f), 0.6f), 0.3f, _stride is null && slide ? 3f : 1.8f);
            player.SpeedScale = quicker;
            _blend?.SetBlend(_weights, player.SpeedScale / (float)Math.Max(player.CurrentAnimationLength, 0.01),
                forward: false, (float)_fadeSeconds);
            _blend?.SetTravelOffset(0);
            _effort = 0f;
            if (gait == "Idle")
            {
                _stride?.Release();
            }
            else
            {
                _stride?.Set(motion.Drive, scale / quicker, 0f, slide);
            }
        }

        return gait;
    }

    /// <summary>
    /// A hard turn is made off the outside foot, so the cycle hurries until that foot is down and lingers on it.
    /// </summary>
    private float Steer(PracticeMotion motion, float rigSpeed)
    {
        float turn = motion.Drive.X;
        if (MathF.Abs(turn) < 8f || rigSpeed < 2f || !player.IsPlaying())
        {
            return 1f;
        }

        // The left foot comes down at the start of the cycle, the right half way through.
        float phase = (float)(player.CurrentAnimationPosition / Math.Max(player.CurrentAnimationLength, 0.01));
        float outside = turn > 0f ? (phase + 0.5f) % 1f : phase;
        float hard = Mathf.SmoothStep(8f, 16f, MathF.Abs(turn));
        return outside is < 0.30f or > 0.94f ? Mathf.Lerp(1f, 0.78f, hard) : Mathf.Lerp(1f, 1.45f, hard);
    }

    /// <summary>
    /// Plants into the authored Brake clip when a running athlete reverses: the sim brakes straight along the
    /// old travel while the facing spins toward the new direction. Returns false once gait selection resumes.
    /// </summary>
    private bool Brake(PracticeMotion motion, string? current, StringName animation)
    {
        float rigSpeed = motion.Speed / MathF.Max(model.Scale.Z, 0.01f);
        if (_braking && current == BrakeClip)
        {
            double progress = player.IsPlaying()
                ? player.CurrentAnimationPosition / Math.Max(player.CurrentAnimationLength, 0.01)
                : 1;
            // Hold the plant until the feet are set and the athlete has stopped shedding speed, then hand straight
            // back to the stepping gait. The in-place clip has no steps, so a plant held while the athlete keeps
            // moving skates both feet until the next acceleration.
            bool planted = progress >= 0.45;
            bool stopping = player.IsPlaying() && motion.SpeedChangePerSecond < -1f && rigSpeed > 0.15f;
            if (!planted || stopping)
            {
                return true;
            }

            _braking = false;
            return false;
        }

        _braking = false;
        if (!IsForwardGait(current) || !Reversing(motion))
        {
            return false;
        }

        // The plant is in place: start it only once the rest of the stop fits under the set feet. Until then the
        // gait keeps stepping while it slows, and a cut that keeps its speed steps through without planting.
        float stoppingDistance = rigSpeed * rigSpeed / (2 * -motion.SpeedChangePerSecond);
        // The authored plant steps into the stop with the left foot, half a stride ahead; a left cleat still on the
        // turf would be dragged through that step, so keep stepping until it lifts.
        if (stoppingDistance > PlantReachMeters || _feet?.LeftFootPlanted == true)
        {
            return false;
        }

        _braking = true;
        _fadeSeconds = 0.12;
        player.Play(animation, 0.12);
        ClipTelemetry.Started(BrakeClip);
        // Stretch the plant over the time the sim takes to stop at this deceleration.
        player.SpeedScale = Mathf.Clamp(
            (float)player.CurrentAnimationLength * -motion.SpeedChangePerSecond / rigSpeed, 0.7f, 1.4f);
        _feet?.SetGait(BrakeClip);
        _blend?.SetBlend(_weights, 0, forward: false, 0.12f);
        _blend?.SetTravelOffset(0);
        _stride?.Release();
        return true;
    }

    /// <summary>
    /// Braking while the facing spins away from a travel that stays straight. Slowing through a cut or out of a
    /// sprint also sheds speed, but there the travel turns with the facing.
    /// </summary>
    private static bool Reversing(PracticeMotion motion) =>
        // Collisions and boundaries produce velocity spikes outside the athlete's braking range; ignore them.
        motion.SpeedChangePerSecond < -3.5f &&
        motion.SpeedChangePerSecond > -motion.PlantLimitMetersPerSecondSquared - 0.5f &&
        MathF.Abs(motion.YawRateRadiansPerSecond) > 4f && motion.AlignmentRateRadiansPerSecond < -3.5f;

    /// <summary>Angle from the facing to the direction of travel, positive toward the athlete's left.</summary>
    private static float TravelOffset(PracticeMotion motion)
    {
        if (motion.Speed < 0.6f || !float.IsFinite(motion.ForwardShare) || !float.IsFinite(motion.LateralShare))
        {
            return 0;
        }

        // Fade the warp in with speed so a player shuffling at walking pace does not twist at the hips.
        float weight = Mathf.SmoothStep(0.6f, 1.6f, motion.Speed);
        return Mathf.Atan2(motion.LateralShare, MathF.Max(motion.ForwardShare, 0.05f)) * weight;
    }

    public void SetVisualYawTarget(float radians) =>
        _targetVisualYaw = float.IsFinite(radians) ? Mathf.Clamp(radians, -0.65f, 0.65f) : 0f;

    public bool LeftFootBack => _feet?.LeftFootBack == true;

    /// <summary>The way this position carries himself.</summary>
    public void SetStyle(StrideStyle style)
    {
        _style = style;
        _stride?.SetStyle(style);
    }

    public void ClearMotion()
    {
        _blend?.Release(immediate: false);
        _stride?.Release();
        _effort = 0f;
        _targetLean = Vector2.Zero;
        _feet?.Release();
    }

    /// <summary>Takes over another playback's lean, turn and blend for the same clip (a rebuilt actor).</summary>
    public void ContinueFrom(LocomotionPlayback previous, string clip)
    {
        _fadeSeconds = previous._fadeSeconds;
        _carving = previous._carving;
        _braking = false;
        _targetLean = previous._targetLean;
        _lean = previous._lean;
        _targetVisualYaw = previous._targetVisualYaw;
        _visualYaw = previous._visualYaw;
        model.Rotation = _restRotation + new Vector3(_lean.X, _visualYaw, _lean.Y);
        _feet?.SetGait(clip);
        if (_blend is not null && previous._blend is not null)
        {
            _blend.ContinueFrom(previous._blend);
        }

        if (_stride is not null && previous._stride is not null)
        {
            _stride.ContinueFrom(previous._stride);
        }
    }

    public void ResetMotion()
    {
        ClearMotion();
        _blend?.Release(immediate: true);
        _stride?.Release(immediate: true);
        _carving = 0;
        _braking = false;
        _lean = Vector2.Zero;
        _targetVisualYaw = 0f;
        _visualYaw = 0f;
        model.Rotation = _restRotation;
        _blend?.SetLegLean(Basis.Identity);
    }

    public void AdvanceLean(double seconds)
    {
        if ((_lean == _targetLean && _visualYaw == _targetVisualYaw) || seconds <= 0)
        {
            return;
        }

        float dt = (float)Math.Min(seconds, 0.1);
        float leanRate = _targetLean.LengthSquared() < _lean.LengthSquared() ? 12.0f : 11.0f;
        float weight = 1 - Mathf.Exp(-leanRate * dt);
        _lean = _lean.Lerp(_targetLean, weight);
        if (_lean.IsEqualApprox(_targetLean))
        {
            _lean = _targetLean;
        }

        float yawWeight = 1 - Mathf.Exp(-14.0f * dt);
        _visualYaw = Mathf.Lerp(_visualYaw, _targetVisualYaw, yawWeight);
        if (MathF.Abs(_visualYaw - _targetVisualYaw) < 0.0005f)
        {
            _visualYaw = _targetVisualYaw;
        }

        model.Rotation = _restRotation + new Vector3(_lean.X, _visualYaw, _lean.Y);
        // The lean pivots the whole model at the ground, which would push the front foot through the turf so it
        // lands early and skates; the gait keeps the legs upright and leans the torso instead.
        _blend?.SetLegLean(Basis.FromEuler(model.Rotation).Inverse() *
            Basis.FromEuler(_restRotation + new Vector3(0, _visualYaw, 0)));
    }
}

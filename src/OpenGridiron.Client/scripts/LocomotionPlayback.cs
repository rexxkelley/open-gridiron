// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>Gait playback and cosmetic body lean for the shared PracticeHumanoid clips.</summary>
internal sealed class LocomotionPlayback(Node3D model, AnimationPlayer player,
    IReadOnlyDictionary<string, StringName> clips, int playerId = 0)
{
    private static readonly Dictionary<string, float> NominalSpeeds = new(StringComparer.Ordinal)
    {
        ["Idle"] = 0,
        ["Walk"] = 1.6f,
        ["Jog"] = 3.4f,
        ["Run"] = 4.8f,
        ["Sprint"] = 6.8f,
        ["StrafeLeft"] = 1.65f,
        ["StrafeRight"] = 1.65f,
        ["Backpedal"] = 2.7f
    };

    private readonly FootPlantModifier? _feet = FootPlantModifier.Attach(model, player);
    private readonly Vector3 _restRotation = model.Rotation;
    private readonly float _idlePhaseOffset = BodyPolishModifier.PhaseOffsetFor(playerId);
    private Vector2 _targetLean;
    private Vector2 _lean;
    private float _targetVisualYaw;
    private float _visualYaw;

    public static IEnumerable<string> Gaits => NominalSpeeds.Keys;

    public static bool IsGait(string clip) => NominalSpeeds.ContainsKey(clip);

    public static double CrossfadeSeconds(string? from, string to)
    {
        if (from is null)
        {
            return 0.16;
        }

        if (!IsGait(from))
        {
            // Coming out of stance or contact into movement.
            return 0.18;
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
        _feet?.SetMotion(motion.YawRateRadiansPerSecond);
        string gait = motion.SelectGait(snap ? null : current);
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
            double blend = snap ? 0 : CrossfadeSeconds(current, gait);
            player.Play(animation, blend);
            _feet?.NotifyGaitTransition(current, gait, snap);
            _feet?.SetGait(gait);
            if (matchPhase)
            {
                player.Seek(phase * player.CurrentAnimationLength, update: false);
            }
            else if (gait == "Idle" && _idlePhaseOffset > 0f)
            {
                player.Seek(_idlePhaseOffset * player.CurrentAnimationLength, update: false);
            }
        }

        float scale = nominalSpeed > 0 ? motion.Speed / (nominalSpeed * model.Scale.Z) : 1;
        float maximum = gait is "StrafeLeft" or "StrafeRight" ? 2.4f : 1.8f;
        player.SpeedScale = Mathf.Clamp(scale, 0.3f, maximum);
        return gait;
    }

    public void SetVisualYawTarget(float radians) =>
        _targetVisualYaw = float.IsFinite(radians) ? Mathf.Clamp(radians, -0.65f, 0.65f) : 0f;

    public void ClearMotion()
    {
        _targetLean = Vector2.Zero;
        _feet?.SetMotion(0f);
        _feet?.SetGait("Idle");
    }

    public void ResetMotion()
    {
        ClearMotion();
        _lean = Vector2.Zero;
        _targetVisualYaw = 0f;
        _visualYaw = 0f;
        model.Rotation = _restRotation;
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
    }
}

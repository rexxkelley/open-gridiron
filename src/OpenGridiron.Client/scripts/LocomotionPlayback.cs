// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>Gait playback and cosmetic body lean for the shared PracticeHumanoid clips.</summary>
internal sealed class LocomotionPlayback(Node3D model, AnimationPlayer player,
    IReadOnlyDictionary<string, StringName> clips)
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
    private Vector2 _targetLean;
    private Vector2 _lean;

    public static IEnumerable<string> Gaits => NominalSpeeds.Keys;

    public static bool IsGait(string clip) => NominalSpeeds.ContainsKey(clip);

    public string? Play(PracticeMotion motion, string? current, bool snap)
    {
        _targetLean = motion.Lean;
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
            player.Play(animation, snap ? 0 : 0.14);
            _feet?.SetGait(gait);
            if (matchPhase)
            {
                player.Seek(phase * player.CurrentAnimationLength, update: false);
            }
        }

        float scale = nominalSpeed > 0 ? motion.Speed / (nominalSpeed * model.Scale.Z) : 1;
        float maximum = gait is "StrafeLeft" or "StrafeRight" ? 2.4f : 1.8f;
        player.SpeedScale = Mathf.Clamp(scale, 0.3f, maximum);
        return gait;
    }

    public void ClearMotion()
    {
        _targetLean = Vector2.Zero;
        _feet?.SetGait("Idle");
    }

    public void ResetMotion()
    {
        ClearMotion();
        _lean = Vector2.Zero;
        model.Rotation = _restRotation;
    }

    public void AdvanceLean(double seconds)
    {
        if (_lean == _targetLean || seconds <= 0)
        {
            return;
        }

        float weight = 1 - Mathf.Exp(-18 * (float)Math.Min(seconds, 0.1));
        _lean = _lean.Lerp(_targetLean, weight);
        if (_lean.IsEqualApprox(_targetLean))
        {
            _lean = _targetLean;
        }

        model.Rotation = _restRotation + new Vector3(_lean.X, 0, _lean.Y);
    }
}

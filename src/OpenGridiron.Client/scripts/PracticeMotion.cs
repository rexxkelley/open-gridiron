// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

internal readonly record struct PracticeMotion(float Speed, string Gait, string? Transition)
{
    public static PracticeMotion From(PlayerSnapshot previous, PlayerSnapshot current, double stepSeconds)
    {
        Vector3 velocity = PracticeField.Point(current.VelocityMetersPerSecond);
        float speed = velocity.Length();
        if (speed < 0.15f)
        {
            return new(speed, "Idle", null);
        }

        float yaw = (float)FieldCoordinates.ToGodotModelYawRadians(current.HeadingRadians);
        var facing = new Vector3(Mathf.Sin(yaw), 0, Mathf.Cos(yaw));
        var left = new Vector3(facing.Z, 0, -facing.X);
        float forwardSpeed = velocity.Dot(facing);
        float lateralSpeed = velocity.Dot(left);
        string gait = forwardSpeed < -0.5f * speed ? "Backpedal" :
            Mathf.Abs(lateralSpeed) > Mathf.Abs(forwardSpeed) ? (lateralSpeed > 0 ? "StrafeLeft" : "StrafeRight") :
            speed < 2.5f ? "Walk" : speed < 4.6f ? "Jog" : speed < 7.15f ? "Run" : "Sprint";

        Vector3 previousVelocity = PracticeField.Point(previous.VelocityMetersPerSecond);
        float previousSpeed = previousVelocity.Length();
        float braking = (previousSpeed - speed) / (float)stepSeconds;
        float lateralAcceleration = previousSpeed < 2f ? 0f :
            previousVelocity.Normalized().Cross(velocity - previousVelocity).Y / (float)stepSeconds;
        string? transition = previousSpeed > 2f && braking > 3.5f ? "Brake" :
            Mathf.Abs(lateralAcceleration) > 5.5f ? (lateralAcceleration > 0 ? "CutLeft" : "CutRight") : null;
        return new(speed, gait, transition);
    }
}

internal sealed class PracticeRig
{
    private static readonly string[] RequiredClips = ["Idle", "Walk", "Jog", "Sprint"];
    private static readonly Dictionary<string, float> Speeds = new(StringComparer.Ordinal)
    {
        ["Idle"] = 0, ["Walk"] = 1.6f, ["Jog"] = 3.4f, ["Run"] = 5.8f, ["Sprint"] = 8.5f,
        ["StrafeLeft"] = 3f, ["StrafeRight"] = 3f, ["Backpedal"] = 2.7f,
        ["Brake"] = 4f, ["CutLeft"] = 4.5f, ["CutRight"] = 4.5f
    };

    private readonly Node3D _model;
    private readonly AnimationPlayer _player;
    private readonly Dictionary<string, StringName> _clips;
    private string? _transition;
    private string? _playing;

    private PracticeRig(Node3D model, AnimationPlayer player, Dictionary<string, StringName> clips)
    {
        _model = model;
        _player = player;
        _clips = clips;
    }

    public bool Visible { get => _model.Visible; set => _model.Visible = value; }

    public static PracticeRig? Attach(Node3D parent)
    {
        const string path = "res://assets/m1/player.glb";
        if (!ResourceLoader.Exists(path) || GD.Load<PackedScene>(path) is not { } scene)
        {
            return null;
        }

        Node model = scene.Instantiate();
        if (model is not Node3D rig || model.FindChildren("*", "Skeleton3D", owned: false).Count == 0 ||
            model.FindChildren("*", "AnimationPlayer", owned: false).FirstOrDefault() is not AnimationPlayer player)
        {
            model.Free();
            return null;
        }

        var clips = new Dictionary<string, StringName>(StringComparer.Ordinal);
        foreach (string name in player.GetAnimationList())
        {
            string clip = name[(name.LastIndexOf('/') + 1)..];
            if (Speeds.ContainsKey(clip))
            {
                player.GetAnimation(name).LoopMode = IsTransition(clip) ? Animation.LoopModeEnum.None : Animation.LoopModeEnum.Linear;
                clips.TryAdd(clip, name);
            }
        }

        if (RequiredClips.Any(clip => !clips.ContainsKey(clip)))
        {
            model.Free();
            return null;
        }

        parent.AddChild(rig);
        return new PracticeRig(rig, player, clips);
    }

    public void Update(PracticeMotion motion, bool snap)
    {
        if (snap)
        {
            _player.Stop();
            _transition = null;
            _playing = null;
        }

        bool newTransition = motion.Transition != _transition;
        _transition = motion.Transition;
        if (newTransition && motion.Transition is { } action && _clips.ContainsKey(action))
        {
            Play(action, motion.Speed, 0.08);
            return;
        }

        if (motion.Gait != "Idle" && _playing is { } current && IsTransition(current) && _player.IsPlaying())
        {
            return;
        }

        string gait = _clips.ContainsKey(motion.Gait) ? motion.Gait : motion.Speed < 2.5f ? "Walk" : "Jog";
        Play(gait, motion.Speed, snap ? 0 : 0.14);
    }

    public void SetPaused(bool paused) => _player.Active = !paused;

    private void Play(string clip, float speed, double blend)
    {
        if (_playing != clip || !_player.IsPlaying())
        {
            _player.Play(_clips[clip], blend);
            _playing = clip;
        }

        _player.SpeedScale = Speeds[clip] > 0 ? Mathf.Clamp(speed / Speeds[clip], 0.45f, 1.8f) : 1f;
    }

    private static bool IsTransition(string clip) => clip is "Brake" or "CutLeft" or "CutRight";
}

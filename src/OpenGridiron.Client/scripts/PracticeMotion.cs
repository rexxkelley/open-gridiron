// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

internal readonly record struct PracticeMotion(float Speed, float SpeedChangePerSecond, float ForwardShare,
    float LateralShare, float SprintThreshold, Vector2 Lean, float YawRateRadiansPerSecond = 0f,
    float AlignmentRateRadiansPerSecond = 0f,
    // Synthetic motion falls back to the planted-cut budget of a typical skill athlete.
    float PlantLimitMetersPerSecondSquared = 24f,
    // Change of velocity in his own frame: x to his left, y ahead. Zero for a spike no athlete could make.
    Vector2 Drive = default)
{

    /// <summary>Whether the athlete is turning through a cut rather than holding a facing while shuffling.</summary>
    public float Carving => Mathf.SmoothStep(0.4f, 1.4f,
            MathF.Max(MathF.Abs(YawRateRadiansPerSecond), AlignmentRateRadiansPerSecond)) *
        Mathf.SmoothStep(2.6f, 4.2f, Speed);

    public static PracticeMotion From(PlayerSnapshot previous, PlayerSnapshot current, double stepSeconds,
        PlayerPhysicalProperties physical)
    {
        float deltaHeading = (float)FieldCoordinates.NormalizeHeadingRadians(
            current.HeadingRadians - previous.HeadingRadians);
        float yawRate = stepSeconds > 0 ? deltaHeading / (float)stepSeconds : 0f;

        Vector3 velocity = PracticeField.Point(current.VelocityMetersPerSecond);
        float speed = velocity.Length();
        Vector3 previousVelocity = PracticeField.Point(previous.VelocityMetersPerSecond);
        float speedChange = (speed - previousVelocity.Length()) / (float)stepSeconds;
        // The authority can shed speed faster in a planted cut than in a straight-line stop; anything beyond the
        // athlete's plant budget is a collision or boundary spike.
        float plantLimit = LocomotionProfiles.MaximumPlantAcceleration(physical);
        if (speed < 0.15f)
        {
            return new(speed, speedChange, 0, 0, 0, Vector2.Zero, yawRate, 0f, plantLimit);
        }

        float yaw = (float)FieldCoordinates.ToGodotModelYawRadians(current.HeadingRadians);
        var facing = new Vector3(Mathf.Sin(yaw), 0, Mathf.Cos(yaw));
        var left = new Vector3(facing.Z, 0, -facing.X);
        float forwardShare = velocity.Dot(facing) / speed;
        float lateralShare = velocity.Dot(left) / speed;
        float sprintThreshold = Mathf.Lerp(physical.MaxSpeedMetersPerSecond, physical.MaxSprintSpeedMetersPerSecond, 0.25f);

        Vector3 acceleration = (velocity - previousVelocity) / (float)stepSeconds;
        float thrust = MathF.Max(0.1f, physical.AccelerationMetersPerSecondSquared * physical.GroundTraction);
        float brake = MathF.Max(0.1f, physical.BrakingMetersPerSecondSquared * physical.GroundTraction);
        // Ignore abrupt velocity spikes from boundaries and collisions; they have their own presentation.
        Vector2 lean = Vector2.Zero;
        Vector2 drive = Vector2.Zero;
        float accelerationLimit = plantLimit + 0.05f;
        if (acceleration.LengthSquared() <= accelerationLimit * accelerationLimit)
        {
            float weight = Mathf.Clamp((speed - 0.15f) / 1.5f, 0, 1);
            // Braking leans backward; forward acceleration and forward sprinting pitch the torso forward.
            float brakePitch = 5.0f * Mathf.Clamp(speedChange / brake, -1, 0) * forwardShare;
            float forwardDrive = Mathf.SmoothStep(0.35f, 0.85f, forwardShare);
            float accelPitch = 5.5f * Mathf.Clamp(speedChange / thrust, 0, 1) * forwardDrive;
            // Steady-state forward run/sprint lean applies only when running predominantly forward, not lateral strafing.
            float forwardAlignment = Mathf.SmoothStep(0.68f, 0.92f, forwardShare);
            float speedFactor = Mathf.SmoothStep(2.0f, MathF.Max(sprintThreshold, 5.5f), speed);
            float sprintPitch = 6.5f * speedFactor * forwardAlignment;
            float pitch = Mathf.Clamp(brakePitch + accelPitch + sprintPitch, -6.0f, 10.5f);
            float roll = -11.0f * Mathf.Clamp(acceleration.Dot(left) / thrust, -1, 1);
            lean = new Vector2(Mathf.DegToRad(pitch), Mathf.DegToRad(roll)) * weight;
            drive = new Vector2(acceleration.Dot(left), acceleration.Dot(facing));
        }

        return new(speed, speedChange, forwardShare, lateralShare, sprintThreshold, lean, yawRate,
            AlignmentRate(previous, current, stepSeconds), plantLimit, drive);
    }

    /// <summary>
    /// How fast the facing and the direction of travel converge, in radians per second. Through a cut the sim
    /// turns the facing first and the velocity follows, so the gap closes; a held shuffle keeps it steady.
    /// </summary>
    private static float AlignmentRate(PlayerSnapshot previous, PlayerSnapshot current, double stepSeconds)
    {
        const float minimumSpeed = 1f;
        System.Numerics.Vector3 before = previous.VelocityMetersPerSecond;
        System.Numerics.Vector3 after = current.VelocityMetersPerSecond;
        if (stepSeconds <= 0 || before.Length() < minimumSpeed || after.Length() < minimumSpeed)
        {
            return 0f;
        }

        double gapBefore = FieldCoordinates.NormalizeHeadingRadians(Math.Atan2(before.Y, before.X) - previous.HeadingRadians);
        double gapAfter = FieldCoordinates.NormalizeHeadingRadians(Math.Atan2(after.Y, after.X) - current.HeadingRadians);
        float rate = (float)((Math.Abs(gapBefore) - Math.Abs(gapAfter)) / stepSeconds);
        return float.IsFinite(rate) ? rate : 0f;
    }

    /// <param name="current">The gait already playing, for hysteresis.</param>
    /// <param name="carving">Recent turning, 0 to 1; defaults to this tick's <see cref="Carving"/>.</param>
    public string SelectGait(string? current = null, float? carving = null)
    {
        if (Speed < 0.15f)
        {
            return "Idle";
        }

        if (Speed < 0.6f && MathF.Abs(YawRateRadiansPerSecond) > 2f && current is not ("StrafeLeft" or "StrafeRight" or "Backpedal"))
        {
            // Spinning to a new facing from a near stop steps around; it is not a shuffle or a backpedal.
            return "Walk";
        }

        float reverseThreshold = current == "Backpedal" ? -0.40f : -0.50f;
        if (ForwardShare < reverseThreshold)
        {
            return "Backpedal";
        }

        string strafe = LateralShare > 0 ? "StrafeLeft" : "StrafeRight";
        float strafeMargin = current == strafe ? -0.12f : 0.12f;
        if (current != strafe)
        {
            // While the heading is still swinging through a turn at speed, travel briefly leads the facing.
            // A runner carves through that with the hips (GaitBlendModifier) rather than breaking into a shuffle;
            // a deliberate shuffle holds its facing and still selects the strafe.
            // Past a jog nobody shuffles: he crosses over and runs, hips the way he is going and shoulders still square.
            float implausibleShuffle = Mathf.SmoothStep(2.4f, 3.1f, Speed);
            strafeMargin += 0.9f * MathF.Max(carving ?? Carving, implausibleShuffle);
        }

        if (Mathf.Abs(LateralShare) > Mathf.Abs(ForwardShare) + strafeMargin)
        {
            return strafe;
        }

        const float speedMargin = 0.25f;
        if (Speed > SprintThreshold - (current == "Sprint" ? speedMargin : 0))
        {
            return "Sprint";
        }

        float jogThreshold = current switch
        {
            "Walk" => 2.5f + speedMargin,
            "Jog" => 2.5f - speedMargin,
            _ => 2.5f
        };
        float runThreshold = current switch
        {
            "Jog" => 4.6f + speedMargin,
            "Run" => 4.6f - speedMargin,
            _ => 4.6f
        };
        return Speed < jogThreshold ? "Walk" : Speed < runThreshold ? "Jog" : "Run";
    }
}

internal sealed class PracticeRig
{
    private static readonly string[] RequiredClips = ["Idle", "Walk", "Jog", "Sprint", "Brake"];
    private readonly Node3D _model;
    private readonly AnimationPlayer _player;
    private readonly LocomotionPlayback _locomotion;
    private string? _playing;

    private PracticeRig(Node3D model, AnimationPlayer player, Dictionary<string, StringName> clips)
    {
        _model = model;
        _player = player;
        _locomotion = new LocomotionPlayback(model, player, clips);
    }

    public bool Visible { get => _model.Visible; set => _model.Visible = value; }
    internal Node3D Model => _model;
    public string? Playing => _playing;

    public void SetHeight(float heightMeters) => _model.Scale = Vector3.One * (heightMeters / 1.914f);

    public static PracticeRig? Attach(Node3D parent, Color? teamColor)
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
            if (LocomotionPlayback.IsGait(clip) || IsTransition(clip))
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

        if (teamColor is { } color)
        {
            TintUniform(rig, color);
        }
        parent.AddChild(rig);
        return new PracticeRig(rig, player, clips);
    }

    private static void TintUniform(Node3D model, Color teamColor)
    {
        foreach (Node child in model.FindChildren("*", "MeshInstance3D", owned: false))
        {
            var mesh = (MeshInstance3D)child;
            for (int i = 0; i < mesh.GetSurfaceOverrideMaterialCount(); i++)
            {
                if (mesh.GetActiveMaterial(i) is StandardMaterial3D material &&
                    material.ResourceName is "Jersey" or "Helmet")
                {
                    var tinted = (StandardMaterial3D)material.Duplicate();
                    tinted.AlbedoColor = teamColor;
                    mesh.SetSurfaceOverrideMaterial(i, tinted);
                }
            }
        }

        StadiumPresentation.PolishPlayer(model);
    }

    public void Update(PracticeMotion motion, bool snap)
    {
        if (snap)
        {
            _player.Stop();
            _locomotion.ResetMotion();
            _playing = null;
        }

        _playing = _locomotion.Play(motion, _playing, snap);
    }

    public void SetPaused(bool paused) => _player.Active = !paused;

    public void AdvanceLean(double seconds) => _locomotion.AdvanceLean(seconds);

    internal void UseManualPlayback() =>
        _player.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;

    internal void AdvanceAnimation(double seconds, bool applyGaitBlend)
    {
        // During a signal the animation player still drives the legs, while the official poses the arms.
        if (_locomotion.Blend is { } blend)
        {
            blend.Active = applyGaitBlend;
        }

        _player.Advance(seconds);
        AdvanceLean(seconds);
    }

    private static bool IsTransition(string clip) => clip is "Brake" or "CutLeft" or "CutRight";
}

// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

/// <summary>
/// Locomotion review (<c>-- --locomotion-review</c>): a wide receiver follows a fixed stick script through the
/// authoritative practice locomotion, presented by the exhibition <see cref="ContactActor"/> rig and a close
/// chase camera. Record it with Godot's movie maker, for example
/// <c>--write-movie out.avi --fixed-fps 60 -- --locomotion-review</c>; the scene quits when the script ends.
/// Presentation only: the script submits typed move intents and the view consumes committed snapshots.
/// </summary>
internal sealed partial class LocomotionReview : Node3D
{
    private readonly record struct Segment(string Label, double Seconds, float Magnitude, float DirectionDegrees,
        bool Sprint, float WeaveDegrees = 0, double WeaveSeconds = 0);

    // Directions are field-relative degrees from the +X axis (downfield).
    private static readonly Segment[] Script =
    [
        new("Stand", 1.0, 0, 0, false),
        new("Walk", 2.6, 0.24f, 0, false),
        new("Jog", 2.4, 0.5f, 0, false),
        new("Run", 2.4, 1, 0, false),
        new("Sprint", 2.4, 1, 0, true),
        new("Cut left 90", 2.0, 1, 90, false),
        new("Weave", 4.0, 1, 90, false, 55, 2.0),
        new("Plant and reverse", 2.4, 1, -90, false),
        new("Jog to a stop", 1.6, 0.45f, -90, false),
        new("Stop", 1.4, 0, 0, false),
        new("Walk turn", 3.0, 0.22f, 180, false, 70, 3.0),
        new("Stand", 1.0, 0, 0, false),
    ];

    private MatchRunner _runner = null!;
    private PracticeDriver _driver = null!;
    private PracticeController _controller = null!;
    private ContactActor _actor = null!;
    private Camera3D _camera = null!;
    private Label _caption = null!;
    private MatchSnapshot _previous = null!;
    private MatchSnapshot _current = null!;
    private PlayerPhysicalProperties _physical = null!;
    private double _elapsed;
    private Vector3 _cameraFocus;
    private float _cameraYaw;

    public override void _Ready()
    {
        _runner = PracticeDrill.CreateLocomotion(null, 1);
        _driver = new PracticeDriver(_runner);
        _controller = new PracticeController(_runner);
        _physical = PracticeDrill.PhysicalProfile(null, 1);
        _previous = _current = _runner.Snapshot;
        AddChild(PracticeField.Create(_runner.Configuration.Field, _runner.Configuration.PracticeRunoffMeters,
            practicePresentation: true));
        AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color,
                BackgroundColor = new Color("#1d2731"),
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color("#cedff0"),
                AmbientLightEnergy = 0.6f
            }
        });
        AddChild(new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-52, -32, 0),
            LightEnergy = 1.2f,
            ShadowEnabled = true,
            DirectionalShadowMaxDistance = 40
        });
        PlayerSnapshot athlete = _current.Players[0];
        _actor = new ContactActor(this, athlete, new Color("#1f5f8b"), allowRig: true, _physical.HeightMeters,
            0.32f, "WR");
        _actor.UpdatePose(athlete, athlete, 1);
        _actor.UpdateMotion(PracticeMotion.From(athlete, athlete, _runner.Configuration.StepSeconds, _physical),
            snap: true);
        _camera = new Camera3D { Current = true, Fov = 38, Far = 400 };
        AddChild(_camera);
        _cameraFocus = _actor.Root.GlobalPosition;
        var layer = new CanvasLayer();
        AddChild(layer);
        _caption = new Label { Position = new Vector2(24, 18) };
        _caption.AddThemeFontSizeOverride("font_size", 26);
        layer.AddChild(_caption);
        GD.Print("OPENGRIDIRON_LOCOMOTION_REVIEW_START seconds=" +
            Script.Sum(segment => segment.Seconds).ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
    }

    public override void _Process(double delta)
    {
        double step = Math.Min(delta, 0.1);
        _elapsed += step;
        (Segment segment, double local) = SegmentAt(_elapsed);
        if (segment.Label.Length == 0)
        {
            GD.Print("OPENGRIDIRON_LOCOMOTION_REVIEW_DONE");
            GetTree().Quit(0);
            return;
        }

        MoveIntent intent = IntentFor(segment, local);
        _driver.AdvanceFrame(step, () => _controller.Submit(intent), Commit);
        PlayerSnapshot from = _previous.Players[0];
        PlayerSnapshot to = _current.Players[0];
        _actor.UpdatePose(from, to, _driver.PoseAlpha);
        _actor.AdvanceAnimation(step);
        float speed = new Vector2(to.VelocityMetersPerSecond.X, to.VelocityMetersPerSecond.Y).Length();
        _caption.Text = FormattableString.Invariant($"{segment.Label}   {speed:F1} m/s   {_actor.PlayingClip}");
        TrackCamera((float)step);
    }

    private void Commit(StepResult result)
    {
        _previous = _current;
        _current = result.Snapshot;
        PracticeMotion motion = PracticeMotion.From(_previous.Players[0], _current.Players[0],
            _runner.Configuration.StepSeconds, _physical);
        string? before = _actor.PlayingClip;
        _actor.UpdateMotion(motion, snap: false);
        if (_actor.PlayingClip != before)
        {
            GD.Print(FormattableString.Invariant(
                $"OPENGRIDIRON_LOCOMOTION_GAIT t={_elapsed:F2} clip={_actor.PlayingClip} speed={motion.Speed:F2} ") +
                FormattableString.Invariant(
                $"yaw_rate={motion.YawRateRadiansPerSecond:F2} align_rate={motion.AlignmentRateRadiansPerSecond:F2} ") +
                FormattableString.Invariant(
                $"accel={motion.SpeedChangePerSecond:F1} forward={motion.ForwardShare:F2} lateral={motion.LateralShare:F2}"));
        }
    }

    private static (Segment Segment, double Local) SegmentAt(double seconds)
    {
        foreach (Segment segment in Script)
        {
            if (seconds < segment.Seconds)
            {
                return (segment, seconds);
            }

            seconds -= segment.Seconds;
        }

        return (new Segment("", 0, 0, 0, false), 0);
    }

    private static MoveIntent IntentFor(Segment segment, double local)
    {
        if (segment.Magnitude <= 0)
        {
            return new MoveIntent(0, 0, false);
        }

        double weave = segment.WeaveSeconds > 0
            ? segment.WeaveDegrees * Math.Sin(Math.Tau * local / segment.WeaveSeconds)
            : 0;
        double radians = (segment.DirectionDegrees + weave) * Math.PI / 180;
        return new MoveIntent((float)Math.Cos(radians) * segment.Magnitude,
            (float)Math.Sin(radians) * segment.Magnitude, segment.Sprint);
    }

    private void TrackCamera(float delta)
    {
        // A low, close chase from the athlete's side that swings slowly so turns stay readable.
        Vector3 target = _actor.Root.GlobalPosition;
        float follow = 1 - Mathf.Exp(-4f * delta);
        _cameraFocus = _cameraFocus.Lerp(target, follow);
        float facing = _actor.Root.GlobalRotation.Y;
        _cameraYaw = Mathf.LerpAngle(_cameraYaw, facing - 1.15f, 1 - Mathf.Exp(-0.9f * delta));
        var offset = new Vector3(Mathf.Sin(_cameraYaw), 0, Mathf.Cos(_cameraYaw)) * 5.2f;
        _camera.GlobalPosition = _cameraFocus + offset + Vector3.Up * 1.25f;
        _camera.LookAt(_cameraFocus + Vector3.Up * 0.9f, Vector3.Up);
    }
}

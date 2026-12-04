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
/// <para>
/// <c>-- --locomotion-review --carry-check [--capture &lt;dir&gt;]</c> runs a ball-carrier script (sprint, 90 and
/// 135 degree cuts, a weave, a reversal and a start from a standstill) with a possessed football in the carrier's
/// hands and measures, after every final skeleton pose: the ball against the carrying forearm and in front of the
/// torso, and the planted foot (its lowest heel or toe point) for skating and for touchdowns that alternate feet. It prints
/// <c>OPENGRIDIRON_CARRY_CHECK_OK</c> or fails with exit code 1. With <c>--capture</c> (not headless) it also saves
/// frames through each cut and a contact sheet of them.
/// </para>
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

    private const string StartFromStop = "Start from stop";

    // Ball-carrier footwork scenarios for --carry-check.
    private static readonly Segment[] CarrierScript =
    [
        new("Stand", 0.6, 0, 0, false),
        new("Build up", 2.4, 1, 0, true),
        new("Cut left 90", 1.6, 1, 90, true),
        new("Cut right 90 and ease off", 1.6, 0.8f, 0, false),
        new("Cut back 135", 1.6, 1, -135, true),
        new("Weave", 2.0, 1, -135, true, 50, 1.0),
        new("Reverse 180", 2.0, 1, 45, true),
        new("Stop", 2.0, 0, 0, false),
        new(StartFromStop, 1.6, 0.09f, 45, false),
        new("Stop", 1.0, 0, 0, false),
    ];

    // Carry and plant thresholds: the ball centre sits about 6 cm in from the forearm and in front of the chest; a
    // planted heel or toe may creep, not skate (in total over one contact, and frame to frame); while the
    // athlete moves through a cut the feet keep alternating. The 180-degree reversal into the Brake plant and the start
    // from a standstill are held to the same limits.
    private const float MaximumBallToForearmMeters = 0.10f;
    private const float MaximumBallToPalmMeters = 0.20f;
    private const float MinimumBallAheadOfChestMeters = 0.02f;
    private const float ContactHeightMeters = 0.01f;
    private const float MaximumContactSkidMeters = 0.10f;
    private const float MaximumPlantedSlideP90MetersPerSecond = 0.5f;
    private const float MaximumStartSlideMetersPerSecond = 0.3f;
    private const double MaximumTouchdownGapSeconds = 0.5;
    private const float SteppingSpeedMetersPerSecond = 2.5f;

    private Segment[] _script = Script;
    private bool _carryCheck;
    private string? _captureDir;
    private const double CheckStepSeconds = 1.0 / 60;
    private PassingBallVisual? _ball;
    private AnimationPlayer? _animation;
    private Skeleton3D? _skeleton;
    private readonly List<string> _failures = [];
    private readonly List<(int Window, float Speed)> _cutSlides = [];
    private readonly List<(double Time, int Foot)> _touchdowns = [];
    private readonly List<(string Label, double Start, double End)> _cutWindows = [];
    private readonly List<Image> _frames = [];
    private readonly Vector3[] _heels = new Vector3[2];
    private readonly Vector3[] _toes = new Vector3[2];
    private readonly bool[] _planted = new bool[2];
    private readonly float[] _contactSkid = new float[2];
    private int _contactWindow = -1;
    private float[] _worstContactSkid = [];
    private float _worstStartSlide;
    private int _startSlideSamples;
    private double _nextCapture;
    private double _lastMeasured;
    private float _speed;
    private double[] _movingSinceStep = [];
    private double[] _worstStepGap = [];
    private int _lastStepFoot = -1;
    private int _carrySamples;
    private float _worstForearm;
    private float _worstPalm;
    private float _worstAhead = float.MaxValue;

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
        string[] args = OS.GetCmdlineUserArgs();
        _carryCheck = args.Contains("--carry-check");
        int capture = Array.IndexOf(args, "--capture");
        _captureDir = capture >= 0 && capture + 1 < args.Length ? args[capture + 1] : null;
        if (_carryCheck)
        {
            _script = CarrierScript;
            _movingSinceStep = new double[_script.Length];
            _worstStepGap = new double[_script.Length];
            _ball = new PassingBallVisual(this);
            _skeleton = _actor.Hands?.Skeleton ?? throw new InvalidOperationException("The carry check needs the rig.");
            // The check steps its own clock: one fixed 60 Hz step per rendered frame, whatever the frame timing,
            // so the animation, the modifiers and the measurements repeat exactly run to run.
            _animation = (AnimationPlayer)_actor.Root.FindChildren("*", "AnimationPlayer", owned: false).Single();
            _animation.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
            _skeleton.ModifierCallbackModeProcess = Skeleton3D.ModifierCallbackModeProcessEnum.Manual;
            double start = 0;
            foreach (Segment segment in _script)
            {
                if (segment.Label.StartsWith("Cut", StringComparison.Ordinal) || segment.Label == "Weave" ||
                    segment.Label.StartsWith("Reverse", StringComparison.Ordinal) || segment.Label == StartFromStop)
                {
                    _cutWindows.Add((segment.Label, start, start + segment.Seconds));
                }

                start += segment.Seconds;
            }

            _worstContactSkid = new float[_cutWindows.Count];
        }
        GD.Print("OPENGRIDIRON_LOCOMOTION_REVIEW_START seconds=" +
            _script.Sum(segment => segment.Seconds).ToString("F1", System.Globalization.CultureInfo.InvariantCulture));
    }

    public override void _Process(double delta)
    {
        double step = _carryCheck ? CheckStepSeconds : Math.Min(delta, 0.1);
        _elapsed += step;
        (Segment segment, double local) = SegmentAt(_elapsed);
        if (segment.Label.Length == 0)
        {
            GD.Print("OPENGRIDIRON_LOCOMOTION_REVIEW_DONE");
            GetTree().Quit(_carryCheck ? FinishCarryCheck() : 0);
            SetProcess(false);
            return;
        }

        MoveIntent intent = IntentFor(segment, local);
        _driver.AdvanceFrame(step, () => _controller.Submit(intent), Commit);
        PlayerSnapshot from = _previous.Players[0];
        PlayerSnapshot to = _current.Players[0];
        _actor.UpdatePose(from, to, _driver.PoseAlpha);
        _actor.AdvanceAnimation(step);
        _speed = new Vector2(to.VelocityMetersPerSecond.X, to.VelocityMetersPerSecond.Y).Length();
        if (_ball is not null)
        {
            HoldBall(to, step);
            _animation!.Advance(step);
            _skeleton!.Advance(step);
        }

        _caption.Text = FormattableString.Invariant($"{segment.Label}   {_speed:F1} m/s   {_actor.PlayingClip}");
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

    private (Segment Segment, double Local) SegmentAt(double seconds)
    {
        foreach (Segment segment in _script)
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
        // The carry check frames every cut, so its camera stays locked on the carrier.
        float follow = _carryCheck ? 1 : 1 - Mathf.Exp(-4f * delta);
        _cameraFocus = _cameraFocus.Lerp(target, follow);
        float facing = _actor.Root.GlobalRotation.Y;
        _cameraYaw = Mathf.LerpAngle(_cameraYaw, facing - 1.15f, 1 - Mathf.Exp(-0.9f * delta));
        var offset = new Vector3(Mathf.Sin(_cameraYaw), 0, Mathf.Cos(_cameraYaw)) * 5.2f;
        _camera.GlobalPosition = _cameraFocus + offset + Vector3.Up * 1.25f;
        _camera.LookAt(_cameraFocus + Vector3.Up * 0.9f, Vector3.Up);
    }

    /// <summary>The carrier possesses the ball; the football presents it through the production grip.</summary>
    private void HoldBall(PlayerSnapshot carrier, double step)
    {
        Vector3 proxy = _actor.Root.GlobalPosition + Vector3.Up;
        var held = new PassingSnapshot(new BallSnapshot(new FootballId(1), BallPhase.Possessed, carrier.PlayerId,
                new System.Numerics.Vector3(proxy.X, -proxy.Z, proxy.Y), System.Numerics.Vector3.Zero,
                System.Numerics.Quaternion.Identity, System.Numerics.Vector3.Zero), new SimulationTick(1), default);
        bool first = !_ball!.Visible;
        _ball.Update(held, held, new SimulationTick(1), 1, step, _actor.Hands, _actor.PlayingClip, _actor.Height);
        if (first)
        {
            // Connected after the football binds to the hands, so each measurement sees the ball already moved.
            _skeleton!.SkeletonUpdated += MeasureCarry;
        }
    }

    private void MeasureCarry()
    {
        if (_actor.Hands is not { } hands || _skeleton is not { } skeleton || _elapsed < 1.0)
        {
            return;
        }

        float dt = (float)(_elapsed - _lastMeasured);
        _lastMeasured = _elapsed;
        if (dt <= 0)
        {
            return;
        }

        _carrySamples++;
        Vector3 ball = _ball!.Root.GlobalPosition;
        Vector3 elbow = skeleton.ToGlobal(skeleton.GetBoneGlobalPose(skeleton.FindBone("Forearm.R")).Origin);
        Vector3 wrist = skeleton.ToGlobal(skeleton.GetBoneGlobalPose(skeleton.FindBone("HandSocket.R")).Origin);
        Vector3 along = wrist - elbow;
        float t = Mathf.Clamp((ball - elbow).Dot(along) / along.LengthSquared(), 0, 1);
        int chestBone = skeleton.FindBone("Chest");
        Transform3D chest = skeleton.GetBoneGlobalPose(chestBone);
        Basis turn = chest.Basis * skeleton.GetBoneGlobalRest(chestBone).Basis.Inverse();
        Vector3 forward = (skeleton.GlobalBasis * turn * Vector3.Back).Normalized();
        float ahead = (ball - skeleton.ToGlobal(chest.Origin)).Dot(forward);
        _worstForearm = MathF.Max(_worstForearm, ball.DistanceTo(elbow + along * t));
        _worstPalm = MathF.Max(_worstPalm, ball.DistanceTo(hands.Palm(right: true)));
        _worstAhead = MathF.Min(_worstAhead, ahead);
        int window = _cutWindows.FindIndex(cut => _elapsed >= cut.Start && _elapsed < cut.End);
        bool inCut = window >= 0;
        if (window != _contactWindow)
        {
            // Count the part of a plant inside each window, including a foot already down at the start.
            Array.Clear(_contactSkid);
            _contactWindow = window;
        }

        bool lowSpeedStart = inCut && _cutWindows[window].Label == StartFromStop && _speed is > 0.15f and <= 1f;
        float floor = _actor.Root.GlobalPosition.Y;
        string[] feet = ["Foot.L", "Foot.R"];
        for (int foot = 0; foot < 2; foot++)
        {
            int bone = skeleton.FindBone(feet[foot]);
            Transform3D pose = skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(bone);
            Basis sole = pose.Basis * skeleton.GetBoneGlobalRest(bone).Basis.Inverse();
            // Heel and forefoot studs of the reference rig, as FootPlantModifier models the sole.
            Vector3 heel = pose.Origin + sole * new Vector3(0, -0.110f, -0.012f);
            Vector3 toe = pose.Origin + sole * new Vector3(0, -0.110f, 0.180f);
            Vector3 low = heel.Y <= toe.Y ? heel : toe;
            bool planted = low.Y - floor <= ContactHeightMeters;
            if (planted && _planted[foot] && inCut)
            {
                // The same stud's horizontal travel since the last frame, so a heel-to-toe roll is not a skate.
                Vector3 before = heel.Y <= toe.Y ? _heels[foot] : _toes[foot];
                float travel = new Vector2(low.X - before.X, low.Z - before.Z).Length();
                float slide = travel / dt;
                _cutSlides.Add((window, slide));
                _contactSkid[foot] += travel;
                _worstContactSkid[window] = MathF.Max(_worstContactSkid[window], _contactSkid[foot]);

                if (lowSpeedStart)
                {
                    _worstStartSlide = MathF.Max(_worstStartSlide, slide);
                    _startSlideSamples++;
                }
            }

            if (planted && !_planted[foot])
            {
                _contactSkid[foot] = 0;
                _touchdowns.Add((_elapsed, foot));
                if (inCut && foot != _lastStepFoot)
                {
                    _movingSinceStep[window] = 0;
                }

                _lastStepFoot = foot;
            }

            _planted[foot] = planted;
            _heels[foot] = heel;
            _toes[foot] = toe;
        }

        if (inCut && _speed >= SteppingSpeedMetersPerSecond)
        {
            // Time spent running since the other foot last landed. Standing in a stop does not count, and neither
            // does a walk, whose authored steps are naturally slower than half a second.
            _movingSinceStep[window] += dt;
            _worstStepGap[window] = Math.Max(_worstStepGap[window], _movingSinceStep[window]);
        }

        if (_captureDir is not null && inCut && _elapsed >= _nextCapture && DisplayServer.GetName() != "headless")
        {
            _nextCapture = _elapsed + 0.1;
            CallDeferred(nameof(CaptureFrame));
        }
    }

    private void CaptureFrame()
    {
        Image image = GetViewport().GetTexture().GetImage();
        string name = FormattableString.Invariant($"carry_{_frames.Count:00}_t{_elapsed:00.00}.png");
        Directory.CreateDirectory(_captureDir!);
        image.SavePng(Path.Combine(_captureDir!, name));
        _frames.Add(image);
    }

    private int FinishCarryCheck()
    {
        if (_carrySamples == 0)
        {
            _failures.Add("No carry samples were measured.");
        }

        if (_worstForearm > MaximumBallToForearmMeters)
        {
            _failures.Add(FormattableString.Invariant($"Ball left the carrying forearm: {_worstForearm:F3} m."));
        }

        if (_worstPalm > MaximumBallToPalmMeters)
        {
            _failures.Add(FormattableString.Invariant($"Ball left the carrying hand: {_worstPalm:F3} m."));
        }

        if (_worstAhead < MinimumBallAheadOfChestMeters)
        {
            _failures.Add(FormattableString.Invariant($"Ball went behind the torso plane: {_worstAhead:F3} m."));
        }

        float maxSlide = 0;
        float p90 = 0;
        double worstGap = 0;
        for (int window = 0; window < _cutWindows.Count; window++)
        {
            (string label, double start, double end) = _cutWindows[window];
            float[] slides = [.. _cutSlides.Where(slide => slide.Window == window).Select(slide => slide.Speed).Order()];
            float windowMax = _worstContactSkid[window];
            float windowP90 = slides.Length > 0 ? slides[(int)(slides.Length * 0.9)] : float.NaN;
            var steps = _touchdowns.Where(step => step.Time >= start && step.Time < end).ToList();
            int alternations = steps.Where((step, i) => i == 0 || step.Foot != steps[i - 1].Foot).Count();
            double gap = _worstStepGap[window];
            GD.Print(FormattableString.Invariant(
                $"OPENGRIDIRON_CARRY_CUT label=\"{label}\" planted_frames={slides.Length} contact_skid_max_m={windowMax:F3} slide_p90_mps={windowP90:F2} alternating_steps={alternations} moving_step_gap_s={gap:F2}"));
            if (slides.Length == 0 || !(windowMax <= MaximumContactSkidMeters) ||
                !(windowP90 <= MaximumPlantedSlideP90MetersPerSecond))
            {
                _failures.Add(FormattableString.Invariant(
                    $"Planted feet skate through \"{label}\": worst contact skid {windowMax:F3} m, p90 {windowP90:F2} m/s."));
            }

            if (gap > MaximumTouchdownGapSeconds)
            {
                _failures.Add(FormattableString.Invariant(
                    $"Feet stopped alternating through \"{label}\": longest gap between steps {gap:F2} s."));
            }

            maxSlide = MathF.Max(maxSlide, windowMax);
            p90 = MathF.Max(p90, windowP90);
            worstGap = Math.Max(worstGap, gap);
        }

        GD.Print(FormattableString.Invariant(
            $"OPENGRIDIRON_CARRY_START low_speed_planted_frames={_startSlideSamples} slide_max_mps={_worstStartSlide:F2}"));
        if (_startSlideSamples == 0 || _worstStartSlide > MaximumStartSlideMetersPerSecond)
        {
            _failures.Add(FormattableString.Invariant(
                $"Start from stop had {_startSlideSamples} planted samples below 1 m/s, with peak slide {_worstStartSlide:F2} m/s."));
        }

        if (_frames.Count > 0)
        {
            SaveSheet(_frames, Path.Combine(_captureDir!, "carry_sheet.png"));
        }

        string summary = FormattableString.Invariant(
            $"samples={_carrySamples} ball_forearm_m={_worstForearm:F3} ball_palm_m={_worstPalm:F3} ball_ahead_min_m={_worstAhead:F3} cut_contact_skid_max_m={maxSlide:F3} cut_slide_p90_mps={p90:F2} step_gap_s={worstGap:F2} frames={_frames.Count}");
        if (_failures.Count > 0)
        {
            foreach (string failure in _failures)
            {
                GD.PushError("OPENGRIDIRON_CARRY_CHECK_FAIL " + failure);
            }

            GD.Print("OPENGRIDIRON_CARRY_CHECK_FAIL " + summary);
            return 1;
        }

        GD.Print("OPENGRIDIRON_CARRY_CHECK_OK " + summary);
        return 0;
    }

    /// <summary>Contact sheet of captured frames, six across.</summary>
    internal static void SaveSheet(IReadOnlyList<Image> frames, string path)
    {
        const int columns = 6;
        const int width = 480;
        int height = frames[0].GetHeight() * width / frames[0].GetWidth();
        int rows = (frames.Count + columns - 1) / columns;
        Image sheet = Image.CreateEmpty(columns * width, rows * height, false, Image.Format.Rgb8);
        for (int i = 0; i < frames.Count; i++)
        {
            Image frame = (Image)frames[i].Duplicate();
            frame.Convert(Image.Format.Rgb8);
            frame.Resize(width, height);
            sheet.BlitRect(frame, new Rect2I(0, 0, width, height), new Vector2I(i % columns * width, i / columns * height));
        }

        sheet.SavePng(path);
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Close-up animation review (<c>-- --animation-review [--review-angle alt]</c>). One athlete, moved by the
/// authoritative practice locomotion, runs a fixed script through every presentation action with the same
/// <see cref="ContactActor"/> calls, ball visual and event timing the exhibition views derive from committed
/// events. Each beat holds a fixed camera offset from the athlete. Record it with Movie Maker
/// (<c>--write-movie out.avi --fixed-fps 30 --resolution 1280x720</c>); every beat and ball event prints its movie
/// frame so strips can be cut with ffmpeg. Presentation only: no clip or pose feeds back into the runner.
/// </summary>
internal sealed partial class AnimationReview : Node3D
{
    private enum BallState { None, Held, Preparing, InFlight }

    private sealed record Beat(string Label, double Seconds, float CameraYaw, float AlternateYaw, string Role,
        Func<double, MoveIntent>? Move = null, Action? Start = null, Action<double>? Tick = null,
        bool NewSection = false);

    private const float Gravity = 9.80665f;
    private const float QuarterbackHeight = 1.91f;

    private MatchRunner _runner = null!;
    private PracticeDriver _driver = null!;
    private PracticeController _controller = null!;
    private PlayerPhysicalProperties _physical = null!;
    private MatchSnapshot _previous = null!;
    private MatchSnapshot _current = null!;
    private ContactActor _actor = null!;
    private ContactActor _partner = null!;
    private PassingBallVisual _ball = null!;
    private ExhibitionKickLeg? _kickLeg;
    private Camera3D _camera = null!;
    private Label _caption = null!;
    private List<Beat> _script = null!;
    private bool _alternate;
    private int _beat = -1;
    private double _beatElapsed;
    private long _beatStartTick;
    private int _frame;
    private Vector3 _cameraFocus;
    private Vector3 _cameraForward = Vector3.Back;

    // Synthetic committed facts for the current tick (the drill runner carries no ball or contact model).
    private BallState _ballState;
    private bool _partnerOwnsBall;
    private PassStyle _style;
    private string? _movingClip;
    private long _phaseTick;
    private long _releaseTick;
    private NVector3 _launchOrigin;
    private NVector3 _launchVelocity;
    private PassingSnapshot? _passPrevious;
    private PassingSnapshot? _passCurrent;
    private PlayerSnapshot? _partnerPose;
    private ContactStatus _mainStatus = ContactStatus.Open;
    private ContactStatus _partnerStatus = ContactStatus.Open;
    private EngagementSnapshot? _engagement;
    private bool _preSnap;
    private bool _tackling;
    private long _strikeTick = -1;
    private Action<long>? _arrival;
    private bool _anticipated;
    private TackleFollowThrough? _finish;

    public override void _Ready()
    {
        _alternate = OS.GetCmdlineUserArgs().Contains("alt", StringComparer.Ordinal);
        _physical = PracticeDrill.PhysicalProfile(null, 3);
        CreateRunner();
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
                AmbientLightEnergy = 0.65f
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
            0.32f, "QB");
        _actor.UpdatePose(athlete, athlete, 1);
        _actor.UpdateMotion(PracticeMotion.From(athlete, athlete, _runner.Configuration.StepSeconds, _physical),
            snap: true);
        _actor.ShowIdentity(false);
        _partner = new ContactActor(this, _current.Players[1], new Color("#b23a2a"), allowRig: true, 1.88f, 0.34f,
            "RB");
        _partner.ShowIdentity(false);
        _partner.Root.Visible = false;
        _ball = new PassingBallVisual(this);
        _camera = new Camera3D { Current = true, Fov = 38, Far = 400 };
        AddChild(_camera);
        _cameraFocus = _actor.Root.GlobalPosition;
        var layer = new CanvasLayer();
        AddChild(layer);
        _caption = new Label { Position = new Vector2(20, 14) };
        _caption.AddThemeFontSizeOverride("font_size", 22);
        _caption.AddThemeColorOverride("font_outline_color", Colors.Black);
        _caption.AddThemeConstantOverride("outline_size", 6);
        layer.AddChild(_caption);
        string[] args = OS.GetCmdlineUserArgs();
        int stillsAt = Array.IndexOf(args, "--clip-stills");
        if (stillsAt >= 0 && stillsAt + 1 < args.Length)
        {
            SetProcess(false);
            CaptureClipStills(args[stillsAt + 1]);
            return;
        }

        _script = BuildScript();
        int beatsAt = Array.IndexOf(args, "--beats");
        if (beatsAt >= 0 && beatsAt + 1 < args.Length && args[beatsAt + 1].Split('-') is [var from, var to] &&
            int.TryParse(from, out int first) && int.TryParse(to, out int last) && first >= 1 && last >= first)
        {
            // A contiguous slice for quick iteration; the first beat starts a fresh section.
            _script = _script.Skip(first - 1).Take(last - first + 1).ToList();
            _script[0] = _script[0] with { NewSection = true };
        }

        GD.Print(FormattableString.Invariant(
            $"OPENGRIDIRON_ANIM_REVIEW_START beats={_script.Count} seconds={_script.Sum(beat => beat.Seconds):F1} angle={(_alternate ? "alt" : "primary")} rig={_actor.RigSource}"));
    }

    // Sample the imported tracks on the dressed game rig. The scripted review plays the gameplay-driven layers.
    private async void CaptureClipStills(string outputDir)
    {
        try
        {
            Directory.CreateDirectory(outputDir);
            var player = (AnimationPlayer)_actor.Root.FindChildren("*", "AnimationPlayer", owned: false).Single();
            var skeleton = (Skeleton3D)_actor.Root.FindChildren("*", "Skeleton3D", owned: false).Single();
            foreach (SkeletonModifier3D modifier in skeleton.GetChildren().OfType<SkeletonModifier3D>())
            {
                modifier.Active = false;
            }

            player.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
            Basis facing = _actor.Root.GlobalBasis.Orthonormalized();
            Vector3 root = _actor.Root.GlobalPosition;
            Vector3 eye = _alternate ? -facing.X * 3.6f + facing.Z * 0.9f : facing.X * 1.45f + facing.Z * 3.5f;
            _camera.LookAtFromPosition(root + eye + Vector3.Up * 1.45f, root + Vector3.Up * 1.05f, Vector3.Up);
            string[] names = [.. player.GetAnimationList().Where(name => name != "RESET").Order(StringComparer.Ordinal)];
            foreach (string name in names)
            {
                string clip = name[(name.LastIndexOf('/') + 1)..];
                double duration = player.GetAnimation(name).Length;
                var shots = new List<Image>(5);
                player.Play(name);
                for (int sample = 0; sample <= 4; sample++)
                {
                    double seconds = duration * sample / 4;
                    player.Seek(seconds, update: true);
                    _caption.Text = FormattableString.Invariant($"{clip}   {seconds:F3} / {duration:F3} s");
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    Image shot = GetViewport().GetTexture().GetImage();
                    shot.SavePng(Path.Combine(outputDir, $"{clip}_{sample}.png"));
                    shots.Add(shot);
                }

                LocomotionReview.SaveSheet(shots, Path.Combine(outputDir, clip + "_sheet.png"));
            }

            GD.Print($"OPENGRIDIRON_CLIP_STILLS_OK clips={names.Length} samples={5 * names.Length} dir={outputDir}");
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    /// <summary>A fresh authoritative runner puts the athlete back at the drill spot for the next section.</summary>
    private void CreateRunner()
    {
        _runner?.Dispose();
        _runner = PracticeDrill.CreateLocomotion(null, 3);
        _driver = new PracticeDriver(_runner);
        _controller = new PracticeController(_runner);
        _previous = _current = _runner.Snapshot;
    }

    public override void _Process(double delta)
    {
        double step = Math.Min(delta, 0.1);
        if (_beat < 0 || _beatElapsed >= _script[_beat].Seconds)
        {
            if (_beat + 1 >= _script.Count)
            {
                GD.Print(FormattableString.Invariant($"OPENGRIDIRON_ANIM_REVIEW_DONE frame={_frame}"));
                GetTree().Quit(0);
                return;
            }

            StartBeat(_beat + 1);
        }

        Beat beat = _script[_beat];
        MoveIntent intent = beat.Move?.Invoke(_beatElapsed) ?? new MoveIntent(0, 0, false);
        _driver.AdvanceFrame(step, () => _controller.Submit(intent), Commit);
        _beatElapsed += step;

        float alpha = _driver.PoseAlpha;
        _actor.UpdatePose(_previous.Players[0], _current.Players[0], alpha);
        if (_partnerPose is { } partner)
        {
            _partner.UpdatePose(partner, partner, 1);
        }

        ContactActor? owner = _ballState == BallState.None || _ballState == BallState.InFlight
            ? null
            : _partnerOwnsBall ? _partner : _actor;
        _ball.Update(_passPrevious, _passCurrent, _current.Tick, alpha, _runner.Configuration.StepSeconds,
            owner?.Hands, owner?.PlayingClip, owner?.Height ?? 0);
        PresentContactPoses();
        if (_kickLeg is not null && _strikeTick >= 0)
        {
            _kickLeg.Phase = Math.Clamp((_current.Tick.Value - _strikeTick + 15f + alpha) / 34f, 0f, 1f);
            _kickLeg.Swing = 1;
            _kickLeg.PlaceBody = true;
        }

        _finish?.Advance((float)step);
        _actor.AdvanceAnimation(step);
        _partner.AdvanceAnimation(step);
        TrackCamera((float)step);
        PlayerSnapshot now = _current.Players[0];
        float speed = new Vector2(now.VelocityMetersPerSecond.X, now.VelocityMetersPerSecond.Y).Length();
        _caption.Text = FormattableString.Invariant(
            $"{_beat + 1}/{_script.Count}  {beat.Label}\n{_actor.PlayingClip ?? "-"}   {speed:F1} m/s   frame {_frame}");
        _frame++;
    }

    private void StartBeat(int index)
    {
        _beat = index;
        _beatElapsed = 0;
        _beatStartTick = _current.Tick.Value;
        Beat beat = _script[index];
        if (beat.NewSection)
        {
            CreateRunner();
            _beatStartTick = _current.Tick.Value;
            HidePartner();
            _finish = null;
            _ballState = BallState.None;
            _mainStatus = ContactStatus.Open;
            _preSnap = false;
            _actor.Reset();
            _actor.UpdatePose(_current.Players[0], _current.Players[0], 1);
            _actor.UpdateMotion(PracticeMotion.From(_current.Players[0], _current.Players[0],
                _runner.Configuration.StepSeconds, _physical), snap: true);
            _cameraFocus = _actor.Root.GlobalPosition;
        }

        if (_actor.RoleLabel != beat.Role)
        {
            _actor.SetJerseyNumber(_actor.JerseyNumber, roleLabel: beat.Role);
        }

        Vector3 facing = _actor.Root.GlobalBasis.Z;
        float yaw = Mathf.DegToRad(_alternate ? beat.AlternateYaw : beat.CameraYaw);
        Vector3 right = facing.Cross(Vector3.Up);
        _cameraForward = (facing * Mathf.Cos(yaw) + right * Mathf.Sin(yaw)).Normalized();
        beat.Start?.Invoke();
        GD.Print(FormattableString.Invariant(
            $"OPENGRIDIRON_ANIM_REVIEW_BEAT index={index + 1} frame={_frame} seconds={beat.Seconds:F2} label=\"{beat.Label}\""));
    }

    private void Commit(StepResult result)
    {
        _previous = _current;
        _current = result.Snapshot;
        PracticeMotion motion = PracticeMotion.From(_previous.Players[0], _current.Players[0],
            _runner.Configuration.StepSeconds, _physical);
        if (_beat >= 0)
        {
            _script[_beat].Tick?.Invoke((_current.Tick.Value - _beatStartTick) * _runner.Configuration.StepSeconds);
        }

        AdvanceBall();
        if (_ballState == BallState.InFlight && !_anticipated && _passCurrent is { } flight &&
            ContactAnimationPlan.CatchArrival(flight.Ball, _current.Players[0], _actor.Height) is { } arrival &&
            _arrival is not null)
        {
            // Same estimate and call as ContactView.AnticipateCatch for the committed target.
            _anticipated = _actor.AnticipateCatch(arrival.Seconds, arrival.BallHeight);
            if (_anticipated)
            {
                GD.Print(FormattableString.Invariant(
                    $"OPENGRIDIRON_ANIM_REVIEW_EVENT frame={_frame} tick={_current.Tick.Value} event=reach clip={_actor.PlayingClip} eta={arrival.Seconds:F3} height={arrival.BallHeight:F2}"));
            }
        }

        bool mainCarries = _ballState is BallState.Held or BallState.Preparing && !_partnerOwnsBall;
        bool line = _actor.RoleLabel is "T" or "G" or "C";
        bool rush = _actor.RoleLabel is "DE" or "DT";
        _actor.ApplyState(new PlayerContactSnapshot(_actor.PlayerId, _mainStatus, _mainStatus == ContactStatus.Downed ? 0 : 1),
            false, mainCarries, _engagement, _preSnap && line, _preSnap && rush, motion.Speed,
            preSnapReady: _preSnap && !line && !rush);
        _actor.UpdateMotion(motion, snap: false);
        if (_partnerPose is not null)
        {
            _partner.ApplyState(new PlayerContactSnapshot(_partner.PlayerId, _partnerStatus,
                    _partnerStatus == ContactStatus.Downed ? 0 : _partnerStatus == ContactStatus.Wrapped ? 0.45f : 1),
                false, _partnerOwnsBall, _engagement, false, false, 0);
            _partner.UpdateMotion(default, snap: false);
        }
    }

    private void AdvanceBall()
    {
        long tick = _current.Tick.Value;
        PlayerSnapshot qb = _current.Players[0];
        if (_ballState == BallState.Preparing && tick >= _releaseTick)
        {
            // PassReleased: the authoritative origin is the carry point raised by a quarter of the height.
            _launchOrigin = Hand(qb, QuarterbackHeight) + NVector3.UnitZ * (0.24f * QuarterbackHeight);
            float heading = MathF.Atan2(_launchVelocity.Y, _launchVelocity.X);
            _ballState = BallState.InFlight;
            _phaseTick = tick;
            _actor.ReleaseThrow(_style, MovingClip());
            Vector3 palm = _actor.Hands?.Palm(right: true) ?? Vector3.Zero;
            GD.Print(FormattableString.Invariant(
                $"OPENGRIDIRON_ANIM_REVIEW_EVENT frame={_frame} tick={tick} event=release clip={_actor.PlayingClip} heading={heading:F2} palm_to_origin_cm={palm.DistanceTo(PracticeField.Point(_launchOrigin)) * 100:F1}"));
        }

        _passPrevious = _passCurrent;
        _passCurrent = _ballState switch
        {
            BallState.None => null,
            BallState.InFlight => FlightSnapshot(tick),
            _ => HeldSnapshot()
        };
        if (_ballState == BallState.InFlight && _passCurrent is null)
        {
            _ballState = BallState.None;
        }
    }

    private PassingSnapshot HeldSnapshot()
    {
        PlayerSnapshot owner = _partnerOwnsBall && _partnerPose is { } partner ? partner : _current.Players[0];
        float height = _partnerOwnsBall ? _partner.Height : QuarterbackHeight;
        var ball = new BallSnapshot(new FootballId(1),
            _ballState == BallState.Preparing ? BallPhase.Preparing : BallPhase.Possessed, owner.PlayerId,
            Hand(owner, height), owner.VelocityMetersPerSecond,
            NQuaternion.CreateFromAxisAngle(NVector3.UnitZ, (float)owner.HeadingRadians), NVector3.Zero);
        return new PassingSnapshot(ball, new SimulationTick(_phaseTick), Diagnostics())
        {
            ScheduledTransitionTick = _ballState == BallState.Preparing ? new SimulationTick(_releaseTick) : null
        };
    }

    private PassingSnapshot? FlightSnapshot(long tick)
    {
        float t = (tick - _phaseTick) * (float)_runner.Configuration.StepSeconds;
        NVector3 position = _launchOrigin + _launchVelocity * t - NVector3.UnitZ * (0.5f * Gravity * t * t);
        if (_arrival is { } arrival && t > 0)
        {
            arrival(tick);
            if (_ballState != BallState.InFlight)
            {
                return _ballState == BallState.None ? null : HeldSnapshot();
            }
        }

        if (position.Z < 0.05f || t > 2.4f)
        {
            return null;
        }

        NVector3 velocity = _launchVelocity - NVector3.UnitZ * (Gravity * t);
        float heading = MathF.Atan2(velocity.Y, velocity.X);
        float pitch = MathF.Atan2(velocity.Z, new System.Numerics.Vector2(velocity.X, velocity.Y).Length());
        NQuaternion orientation = NQuaternion.CreateFromAxisAngle(NVector3.UnitZ, heading) *
            NQuaternion.CreateFromAxisAngle(NVector3.UnitY, -pitch);
        var ball = new BallSnapshot(new FootballId(1), BallPhase.InFlight, null, position, velocity, orientation,
            NVector3.Zero);
        return new PassingSnapshot(ball, new SimulationTick(_phaseTick), Diagnostics());
    }

    private PassDiagnostics Diagnostics() => new(null, _style, default, _launchOrigin, _launchVelocity, default, 0, 0, 0,
        PassOutcome.None, CatchReason.None, CatchKind.None);

    /// <summary>Same carry point as the simulation's Possession.Hand: 0.20 m ahead, 0.16 m right, 58% of height.</summary>
    private static NVector3 Hand(PlayerSnapshot player, float height)
    {
        float heading = (float)player.HeadingRadians;
        var forward = new NVector3(MathF.Cos(heading), MathF.Sin(heading), 0);
        var right = new NVector3(forward.Y, -forward.X, 0);
        return player.PositionMeters + forward * 0.20f + right * 0.16f + new NVector3(0, 0, height * 0.58f);
    }

    private string? MovingClip()
    {
        PlayerSnapshot qb = _current.Players[0];
        var travel = new Vector2(qb.VelocityMetersPerSecond.X, qb.VelocityMetersPerSecond.Y);
        return PassAnimationPlan.MovingClip(travel, new Vector2(1, 0));
    }

    private void GiveBall(bool partner = false)
    {
        _ballState = BallState.Held;
        _partnerOwnsBall = partner;
        _phaseTick = _current.Tick.Value;
        _arrival = null;
    }

    /// <summary>PassPreparing: the release tick is scheduled and the windup is stretched to meet it.</summary>
    private void Throw(PassStyle style, double prepSeconds)
    {
        long tick = _current.Tick.Value;
        int prepTicks = Math.Max(1, (int)Math.Ceiling(prepSeconds * _runner.Configuration.TickRateHz));
        _style = style;
        _ballState = BallState.Preparing;
        _phaseTick = tick;
        _releaseTick = tick + prepTicks;
        _movingClip = MovingClip();
        (float forward, float up) = style switch
        {
            PassStyle.Bullet => (21f, 2.6f),
            PassStyle.Lob => (13f, 8.5f),
            _ => (16f, 5f)
        };
        _launchVelocity = new NVector3(forward, 0, up);
        _actor.PrepareThrow(prepTicks / (float)_runner.Configuration.TickRateHz, style, _movingClip);
        GD.Print(FormattableString.Invariant(
            $"OPENGRIDIRON_ANIM_REVIEW_EVENT frame={_frame} tick={tick} event=prepare clip={_actor.PlayingClip} release_tick={_releaseTick} moving={_movingClip ?? "-"}"));
    }

    /// <summary>A pass toward the athlete that arrives at <paramref name="height"/> after the flight time.</summary>
    private void PassTo(float flightSeconds, float height, NVector3 fromOffset, CatchKind kind)
    {
        PlayerSnapshot receiver = _current.Players[0];
        NVector3 arrival = receiver.PositionMeters + receiver.VelocityMetersPerSecond * flightSeconds +
            new NVector3(0, 0, height);
        _launchOrigin = arrival + fromOffset;
        _launchVelocity = (arrival - _launchOrigin + NVector3.UnitZ * (0.5f * Gravity * flightSeconds * flightSeconds)) /
            flightSeconds;
        _style = PassStyle.Touch;
        _ballState = BallState.InFlight;
        _partnerOwnsBall = false;
        _anticipated = false;
        _phaseTick = _current.Tick.Value;
        long arrivalTick = _phaseTick + (long)Math.Round(flightSeconds * _runner.Configuration.TickRateHz);
        _arrival = tick =>
        {
            if (tick < arrivalTick)
            {
                return;
            }

            // CatchCompleted: the view plays the catch from the previous ball sample's height.
            float ballHeight = _passCurrent?.Ball.PositionMeters.Z ?? height;
            GiveBall();
            _actor.PlayCatch(ballHeight, kind);
            GD.Print(FormattableString.Invariant(
                $"OPENGRIDIRON_ANIM_REVIEW_EVENT frame={_frame} tick={tick} event=catch clip={_actor.PlayingClip} height={ballHeight:F2}"));
        };
    }

    private void PlacePartner(float ahead, string role, bool facingMain = true, float lateral = 0)
    {
        PlayerSnapshot main = _current.Players[0];
        float heading = (float)main.HeadingRadians;
        var forward = new NVector3(MathF.Cos(heading), MathF.Sin(heading), 0);
        var left = new NVector3(-forward.Y, forward.X, 0);
        double partnerHeading = FieldCoordinates.NormalizeHeadingRadians(facingMain ? heading + Math.PI : heading);
        if (partnerHeading >= Math.PI)
        {
            partnerHeading -= 2 * Math.PI;
        }

        _partnerPose = new PlayerSnapshot(new EntityId(2), new PlayerId(2), new TeamId(2),
            main.PositionMeters with { Z = 0 } + forward * ahead + left * lateral, NVector3.Zero, partnerHeading);
        _partner.SetJerseyNumber(_partner.JerseyNumber, roleLabel: role);
        _partner.Reset();
        _partner.Root.Visible = true;
        _partner.UpdatePose(_partnerPose, _partnerPose, 1);
        _partnerStatus = ContactStatus.Open;
    }

    private void HidePartner()
    {
        _partnerPose = null;
        _partner.Root.Visible = false;
        _engagement = null;
        _tackling = false;
        if (_partnerOwnsBall)
        {
            _ballState = BallState.None;
            _partnerOwnsBall = false;
        }
    }

    private void Engage(bool mainBlocks, EngagementLeverage leverage)
    {
        _engagement = new EngagementSnapshot(mainBlocks ? _actor.PlayerId : _partner.PlayerId,
            mainBlocks ? _partner.PlayerId : _actor.PlayerId, leverage, _current.Tick);
        _mainStatus = _partnerStatus = ContactStatus.Engaged;
        (mainBlocks ? _actor : _partner).PlayBlockEngage();
        (mainBlocks ? _partner : _actor).PlayBullRush();
    }

    private void Shed(bool mainSheds)
    {
        _engagement = null;
        _mainStatus = _partnerStatus = ContactStatus.Open;
        ContactActor shedder = mainSheds ? _actor : _partner;
        ContactActor beaten = mainSheds ? _partner : _actor;
        Vector3 toward = shedder.Root.GlobalPosition - beaten.Root.GlobalPosition;
        shedder.PlayBlockShed(toward);
        beaten.PlayBeatenBlock(toward);
    }

    private void PresentContactPoses()
    {
        _actor.SetEngagementPose(0, 0);
        _partner.SetEngagementPose(0, 0);
        if (_partnerPose is null)
        {
            _actor.Hands?.SetContact(null, ContactGrip.None);
            return;
        }

        if (_tackling)
        {
            Vector3 local = _actor.Root.GlobalBasis.Inverse() * (_partner.Root.GlobalPosition - _actor.Root.GlobalPosition);
            _actor.SetVisualYawTarget(Mathf.Clamp(Mathf.Atan2(local.X, local.Z), -0.6f, 0.6f));
            bool dive = _actor.PlayingClip == ContactAnimationPlan.TackleDive;
            _actor.Hands?.SetContact(_partner, dive ? ContactGrip.Dive : ContactGrip.Wrap,
                fitTacklePose: ContactAnimationPlan.IsTackleContact(_actor.PlayingClip));
            return;
        }

        _actor.SetVisualYawTarget(0);
        foreach ((ContactActor self, ContactActor other) in new[] { (_actor, _partner), (_partner, _actor) })
        {
            if (_engagement is not { } pair)
            {
                self.Hands?.SetContact(null, ContactGrip.None);
                continue;
            }

            bool blocker = pair.Blocker == self.PlayerId;
            int advantage = pair.Leverage switch
            {
                EngagementLeverage.BlockerAdvantage => blocker ? 1 : -1,
                EngagementLeverage.DefenderAdvantage => blocker ? -1 : 1,
                _ => 0
            };
            Vector3 local = self.Root.GlobalBasis.Inverse() * (other.Root.GlobalPosition - self.Root.GlobalPosition);
            self.SetEngagementPose(Mathf.Clamp(Mathf.Atan2(local.X, local.Z), -0.8f, 0.8f),
                advantage > 0 ? 0.13f : advantage < 0 ? 0.025f : 0.075f);
            bool blocking = self.PlayingClip is ContactAnimationPlan.BlockEngage or ContactAnimationPlan.BlockDrive or
                ContactAnimationPlan.BullRush or ContactAnimationPlan.BullRushDrive;
            self.Hands?.SetContact(blocking ? other : null, blocking ? ContactGrip.Block : ContactGrip.None);
        }
    }

    private void TrackCamera(float delta)
    {
        Vector3 target = _actor.Root.GlobalPosition;
        if (_partnerPose is not null && _partner.Root.Visible)
        {
            target = target.Lerp(_partner.Root.GlobalPosition, 0.5f);
        }

        _cameraFocus = _cameraFocus.Lerp(target, 1 - Mathf.Exp(-14f * delta));
        _camera.GlobalPosition = _cameraFocus + _cameraForward * 4.8f + Vector3.Up * 1.3f;
        _camera.LookAt(_cameraFocus + Vector3.Up * 0.95f, Vector3.Up);
    }

    private static MoveIntent Toward(float longitudinal, float lateral, bool sprint = false, bool keepFacing = false) =>
        new(longitudinal, lateral, sprint, keepFacing);

    private List<Beat> BuildScript()
    {
        // Camera yaw is measured from the athlete's facing toward his right: 0 front, 90 right side, 180 behind.
        var beats = new List<Beat>
        {
            new("Idle", 0.8, 40, 140, "QB", NewSection: true),
            new("QB pre-snap stance", 1.2, 40, 140, "QB", Start: () => _preSnap = true),
            new("Snap and drop (backpedal)", 1.4, 90, 140, "QB",
                Move: t => Toward(-1, 0, keepFacing: true),
                Start: () => { _preSnap = false; GiveBall(); }),
            new("Set feet in the pocket", 0.7, 90, 140, "QB"),
            new("Throw: touch, 0.30 s windup", 1.7, 60, 150, "QB", Start: () => Throw(PassStyle.Touch, 0.30)),
            new("Throw: bullet, 0.20 s windup", 1.5, 60, 150, "QB",
                Start: () => { GiveBall(); Throw(PassStyle.Bullet, 0.20); }),
            new("Throw: lob, 0.45 s windup", 1.9, 60, 150, "QB",
                Start: () => { GiveBall(); Throw(PassStyle.Lob, 0.45); }),
            new("Throw: fastest release, 0.16 s windup", 1.5, 60, 150, "QB",
                Start: () => { GiveBall(); Throw(PassStyle.Touch, 0.16); }),
            new("Climb the pocket and throw", 1.9, 80, 150, "QB",
                Move: t => Toward(t < 0.9 ? 0.22f : 0, 0),
                Start: () => GiveBall(),
                Tick: t => { if (_ballState == BallState.Held && t >= 0.5) { Throw(PassStyle.Touch, 0.30); } }),
            new("Rollout right, throw on the run", 2.3, 30, 120, "QB",
                Move: t => Toward(0.15f, -1),
                Start: () => GiveBall(),
                Tick: t => { if (_ballState == BallState.Held && t >= 1.1) { Throw(PassStyle.Touch, 0.30); } }),
            new("Rollout left, throw on the run", 2.3, -30, -120, "QB",
                Move: t => Toward(0.15f, 1),
                Start: () => GiveBall(),
                Tick: t => { if (_ballState == BallState.Held && t >= 1.1) { Throw(PassStyle.Touch, 0.30); } }),
            new("Scramble: pocket to tuck and run", 2.2, 60, 120, "QB",
                Move: t => Toward(t < 0.4 ? 0 : 1, 0, sprint: t > 1.0),
                Start: () => GiveBall()),
            new("Handoff: take and tuck", 1.5, 90, 30, "RB", NewSection: true,
                Move: t => Toward(t < 0.2 ? 0.3f : 0.7f, 0),
                Tick: t =>
                {
                    if (_ballState == BallState.None && t >= 0.35)
                    {
                        GiveBall();
                        Vector3 point = _actor.Root.GlobalPosition + _actor.Root.GlobalBasis.Z * 0.35f + Vector3.Up * 1.05f;
                        _actor.PlayHandoffTuck(point);
                    }
                }),
            new("Carry: run", 1.0, 90, 30, "RB", Move: _ => Toward(1, 0)),
            new("Carry: sprint", 1.2, 90, 30, "RB", Move: _ => Toward(1, 0, sprint: true)),
            new("Carrier: juke right", 1.0, 30, 90, "RB", Move: _ => Toward(1, 0),
                Start: () => _actor.PlayCarrierMove(ContactActionKind.Juke, 1, Vector3.Zero)),
            new("Carrier: spin left", 1.0, 30, 90, "RB", Move: _ => Toward(1, 0),
                Start: () => _actor.PlayCarrierMove(ContactActionKind.Spin, -1, Vector3.Zero)),
            new("Carrier: stiff arm", 1.0, 30, 90, "RB", Move: _ => Toward(1, 0),
                Start: () => _actor.PlayCarrierMove(ContactActionKind.StiffArm, 0, Vector3.Zero)),
            new("Carrier: truck", 1.0, 30, 90, "RB", Move: _ => Toward(1, 0),
                Start: () => _actor.PlayCarrierMove(ContactActionKind.Truck, 0, Vector3.Zero)),
            new("Carrier: dive, then down", 1.8, 90, 30, "RB",
                Move: t => Toward(t < 0.3 ? 1 : 0, 0),
                Start: () => _actor.PlayCarrierMove(ContactActionKind.Dive, 0, Vector3.Zero),
                Tick: t =>
                {
                    if (_mainStatus != ContactStatus.Downed && t >= 0.4)
                    {
                        _mainStatus = ContactStatus.Downed;
                        _actor.PlayCarrierGiveUp(ContactActionKind.Dive);
                    }
                }),
            new("Get up", 1.8, 90, 30, "RB",
                Start: () => { _mainStatus = ContactStatus.Open; _ballState = BallState.None; _actor.BeginGetUp(); }),
            new("Catch in stride", 2.4, 30, 150, "WR", NewSection: true, Move: _ => Toward(1, 0),
                Tick: t => { if (_ballState == BallState.None && t >= 1.0) { PassTo(0.8f, 1.30f, new NVector3(-14, 5, 0), CatchKind.Running); } }),
            new("Catch high", 1.9, 30, 150, "WR", NewSection: true, Move: t => Toward(t < 0.6 ? 0.35f : 0, 0),
                Tick: t => { if (_ballState == BallState.None && t >= 0.4) { PassTo(0.9f, 2.35f, new NVector3(-15, 3, 0), CatchKind.High); } }),
            new("Catch low", 1.9, 30, 150, "WR", NewSection: true, Move: t => Toward(t < 0.6 ? 0.35f : 0, 0),
                Tick: t => { if (_ballState == BallState.None && t >= 0.4) { PassTo(0.8f, 0.45f, new NVector3(-13, 3, 0), CatchKind.Low); } }),
            new("Return: field the kick, tuck and run", 2.6, 30, 90, "KR", NewSection: true,
                Move: t => Toward(t < 1.0 ? 0 : 1, 0, sprint: t > 1.5),
                Tick: t => { if (_ballState == BallState.None && t >= 0.1) { PassTo(0.8f, 1.35f, new NVector3(12, 2, 14), CatchKind.None); } }),
            new("Tackle: wrap, physics finish", 2.2, 90, -90, "LB", NewSection: true, Move: t => Toward(t < 0.35 ? 0.4f : 0, 0),
                Start: () => { PlacePartner(2.6f, "RB"); GiveBall(partner: true); },
                Tick: t =>
                {
                    if (!_tackling && t >= 0.25)
                    {
                        _tackling = true;
                        _actor.PlayTackle(dive: false, protectFullClip: true);
                    }

                    if (_partnerStatus == ContactStatus.Open && t >= 0.4)
                    {
                        _partnerStatus = ContactStatus.Wrapped;
                    }

                    if (_partnerStatus == ContactStatus.Wrapped && t >= 0.7 && _partnerPose is { } carrier)
                    {
                        // CarrierDowned: the exhibition view hands both bodies to the physics follow-through.
                        _partnerStatus = ContactStatus.Downed;
                        _finish = new TackleFollowThrough(_actor, _partner, _current.Players[0], carrier,
                            _previous.Players[0], carrier);
                    }
                }),
            new("Tackle: carrier gets up", 1.9, 90, -90, "LB",
                Start: () =>
                {
                    _finish = null;
                    _tackling = false;
                    if (_partnerPose is { } carrier)
                    {
                        // After the whistle the choreography stands the root under the resting body first.
                        (Vector3 offset, _) = _partner.RestingBody();
                        NVector3 field = FieldCoordinates.FromGodot(new NVector3(offset.X, offset.Y, offset.Z));
                        _partnerPose = new PlayerSnapshot(carrier.EntityId, carrier.PlayerId, carrier.TeamId,
                            carrier.PositionMeters + field with { Z = 0 }, NVector3.Zero, carrier.HeadingRadians);
                    }

                    _partnerStatus = ContactStatus.Open;
                    _ballState = BallState.None;
                    _partnerOwnsBall = false;
                    _partner.BeginGetUp();
                }),
            new("Tackle: dive", 2.2, 90, 20, "LB", NewSection: true, Move: t => Toward(t < 0.3 ? 0.6f : 0, 0),
                Start: () => { PlacePartner(3.2f, "RB", facingMain: false); GiveBall(partner: true); },
                Tick: t =>
                {
                    if (!_tackling && t >= 0.2)
                    {
                        _tackling = true;
                        _actor.PlayTackle(dive: true, protectFullClip: true);
                    }
                }),
            new("Tackle: miss", 1.6, 90, 20, "LB", NewSection: true, Move: t => Toward(t < 0.3 ? 0.5f : 0, 0),
                Start: () => { PlacePartner(2.4f, "RB", lateral: 0.9f); GiveBall(partner: true); },
                Tick: t => { if (!_tackling && t >= 0.2) { _tackling = true; _actor.PlayTackle(dive: false, missed: true); } }),
            new("Block: engage and drive", 2.0, 90, 40, "T", NewSection: true,
                Start: () => { PlacePartner(1.15f, "DE"); Engage(mainBlocks: true, EngagementLeverage.BlockerAdvantage); }),
            new("Block: beaten by shed", 1.5, 90, 40, "T", Start: () => Shed(mainSheds: false)),
            new("Rush: bull rush", 2.0, 90, 40, "DE", NewSection: true,
                Start: () => { PlacePartner(1.15f, "T"); Engage(mainBlocks: false, EngagementLeverage.DefenderAdvantage); }),
            new("Rush: shed the block", 1.5, 90, 40, "DE", Start: () => Shed(mainSheds: true)),
            new("Kick: set, approach and strike", 2.2, 90, 150, "K", NewSection: true,
                Move: t => Toward(t is > 0.55 and < 1.0 ? 0.35f : 0, 0),
                Start: () =>
                {
                    _actor.SetSpecialStance(ContactAnimationPlan.KickerReady);
                    _kickLeg ??= ExhibitionKickLeg.Attach(_actor.Root);
                    _strikeTick = -1;
                },
                Tick: t =>
                {
                    if (t >= 0.55)
                    {
                        _actor.SetSpecialStance(null);
                    }

                    if (_strikeTick < 0 && t >= 0.75)
                    {
                        // Like the live kick, the strike tick is scheduled ahead so the backswing plays first.
                        _strikeTick = _current.Tick.Value + 15;
                    }
                }),
            new("Celebrate: scorer", 2.4, 20, -40, "WR", NewSection: true,
                Start: () =>
                {
                    _strikeTick = -1;
                    if (_kickLeg is not null)
                    {
                        _kickLeg.Swing = 0;
                        _kickLeg.Phase = 0;
                    }

                    _actor.PlayAfterPlayReaction(AfterPlayReaction.CelebrateScore, 0);
                }),
            new("Celebrate: teammate", 1.9, 20, -40, "WR",
                Start: () => _actor.PlayAfterPlayReaction(AfterPlayReaction.CelebrateTeam, 0)),
            new("Celebrate: takeaway", 2.0, 20, -40, "CB",
                Start: () => _actor.PlayAfterPlayReaction(AfterPlayReaction.CelebrateTurnover, 0)),
            new("Dejected", 1.8, 20, -40, "CB",
                Start: () => _actor.PlayAfterPlayReaction(AfterPlayReaction.Dejected, 1.6f)),
        };
        bool first = true;
        foreach (string role in new[] { "WR", "RB", "TE", "LB", "CB", "S", "T", "DE" })
        {
            beats.Add(new Beat($"Stance: {role}", 1.0, 45, 90, role, NewSection: first,
                Start: () => { _actor.ReleaseHeldState(true); _preSnap = true; }));
            first = false;
        }

        beats.Add(new Beat("Break stance and run", 1.4, 45, 90, "DE", Move: t => Toward(t < 0.15 ? 0 : 1, 0),
            Start: () => _preSnap = true, Tick: t => _preSnap = t < 0.15));
        return beats;
    }
}

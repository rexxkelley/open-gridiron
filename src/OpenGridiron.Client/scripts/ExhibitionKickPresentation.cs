// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "The Godot scene tree owns the attached presentation nodes.")]
internal sealed class ExhibitionKickPresentation
{
    internal const float StrikeSeconds = 0.65f;
    private const float OutcomeSeconds = 0.85f;
    private const float Yard = (float)FootballUnits.MetersPerYard;
    private readonly Node3D _root;
    private readonly Camera3D _camera;
    private readonly ContactActor[] _actors = new ContactActor[22];
    private readonly PlayerSnapshot[] _poses = new PlayerSnapshot[22];
    private readonly PassingBallVisual _ball;
    private readonly ExhibitionKickLeg? _leg;
    private KickKind _kind;
    private KickOutcomeSnapshot? _kick;
    private KickTrajectory _trajectory;
    private float _line;
    private int _direction;
    private float _elapsed;
    private bool _catchPlayed;

    public ExhibitionKickPresentation(Node3D scene, TeamSide team, Color kicking, Color receiving)
    {
        Team = team;
        _root = new Node3D { Name = "ExhibitionSpecialTeams" };
        scene.AddChild(_root);
        for (int i = 0; i < _actors.Length; i++)
        {
            PlayerSnapshot pose = Pose(i, default, default, i < 11 ? 1 : -1);
            var actor = new ContactActor(_root, pose, i < 11 ? kicking : receiving,
                allowRig: true, 1.86f, 0.31f, "Special teams");
            actor.ShowIdentity(false);
            _actors[i] = actor;
            _poses[i] = pose;
        }

        _leg = ExhibitionKickLeg.Attach(_actors[0].Root);
        _ball = new PassingBallVisual(_root);
        _camera = new Camera3D { Name = "SpecialTeamsCamera", Fov = 52, Far = 400 };
        _root.AddChild(_camera);
    }

    public TeamSide Team { get; }
    public bool Playing => _kick is not null;
    public bool Showing => _root.Visible;
    public bool OutcomeVisible => Playing && _elapsed >= ResolutionSeconds;
    public bool Complete => OutcomeVisible && _elapsed >= ResolutionSeconds + OutcomeSeconds;
    private float ResolutionSeconds => StrikeSeconds + _trajectory.HangTime + ReturnSeconds + RecoverySeconds;
    private float ReturnSeconds => _kick is { ResultKind: KickResultKind.Returned } kick
        ? Math.Clamp(MathF.Abs(kick.FinalSpotXMeters - kick.LandingSpotMeters.X) / 7, 0.45f, 4f)
        : 0;
    private float RecoverySeconds => _kick is { ResultKind: KickResultKind.OnsideRecoveredKicking or
        KickResultKind.OnsideRecoveredReceiving } kick
        ? Math.Clamp(MathF.Abs(kick.FinalSpotXMeters - kick.LandingSpotMeters.X) / 8, 0.30f, 1.6f) : 0;

    public void Preview(ExhibitionSnapshot snapshot, KickKind kind)
    {
        int direction = snapshot.DownDistance.IsKickoff ? -snapshot.DownDistance.AttackSign : snapshot.DownDistance.AttackSign;
        float line = IsTee(kind) ? (snapshot.Config.Ruleset.KickoffSpotYards - 50) * Yard * direction
            : ExhibitionHuddleTransition.LineX(snapshot.DownDistance);
        if (Showing && !Playing && _kind == kind && _direction == direction && _line == line)
        {
            return;
        }

        _root.Show();
        _camera.MakeCurrent();
        _kind = kind;
        _line = line;
        _direction = direction;
        _elapsed = 0;
        _kick = null;
        _catchPlayed = false;
        foreach (ContactActor actor in _actors)
        {
            actor.Reset();
            actor.SetPaused(false);
        }

        Render(0, snap: true);
    }

    public void Start(ExhibitionSnapshot before, KickOutcomeSnapshot kick)
    {
        Preview(before, kick.Kind);
        _kick = kick;
        _trajectory = new KickTrajectory(Origin(_kind, _line, _direction), _direction, kick);
    }

    public void Advance(double seconds)
    {
        _elapsed += (float)seconds;
        Render((float)seconds, snap: false);
    }

    public void SetPaused(bool paused)
    {
        foreach (ContactActor actor in _actors)
        {
            actor.SetPaused(paused);
        }
    }

    public MatchSnapshot CapturePoses() => new(new MatchId(1), new SimulationTick(1), _poses);

    public void PresentHuddle(MatchSnapshot poses, double seconds)
    {
        _ball.Root.Hide();
        if (_leg is not null)
        {
            _leg.Swing = 0;
        }

        for (int i = 0; i < _actors.Length; i++)
        {
            PlayerSnapshot pose = poses.Players[i];
            PracticeMotion motion = PracticeMotion.From(_poses[i], pose, Math.Max(0.001, seconds),
                LocomotionProfiles.WideReceiver);
            UpdateActor(i, pose, motion, seconds, snap: false, lineStance: false);
        }
    }

    public void Hide()
    {
        _root.Hide();
        _kick = null;
        SetPaused(true);
    }

    public void Free()
    {
        Hide();
        _root.QueueFree();
    }

    private void Render(float delta, bool snap)
    {
        bool tee = IsTee(_kind);
        bool punt = _kind == KickKind.Punt;
        bool placement = !tee && !punt;
        float approach = ExhibitionHuddleTransition.Ease(Math.Clamp(_elapsed / StrikeSeconds, 0, 1));
        float strikeTime = Math.Clamp((_elapsed - 0.48f) / 0.44f, 0, 1);
        float swing = MathF.Sin(strikeTime * MathF.PI);
        float flightSeconds = Math.Max(0, _elapsed - StrikeSeconds);
        FieldPoint origin = Origin(_kind, _line, _direction);
        FieldPoint ball = origin;
        if (Playing && _elapsed >= StrikeSeconds)
        {
            ball = _trajectory.Sample(flightSeconds);
            if (RecoverySeconds > 0 && flightSeconds >= _trajectory.HangTime && _kick is { } onside)
            {
                float roll = Math.Clamp((flightSeconds - _trajectory.HangTime) / RecoverySeconds, 0, 1);
                ball.X = Mathf.Lerp(ball.X, onside.FinalSpotXMeters, roll);
                ball.Z += 0.16f * MathF.Abs(MathF.Sin(roll * MathF.Tau)) * (1 - roll);
            }
        }
        else if (!tee)
        {
            float snapProgress = Math.Clamp((_elapsed - 0.08f) / 0.38f, 0, 1);
            FieldPoint feed = origin + FieldPoint.UnitZ * (punt ? 0.55f : 0.48f);
            ball = FieldPoint.Lerp(new FieldPoint(_line, 0, 0.21f), feed, snapProgress);
            ball.Z += MathF.Sin(snapProgress * MathF.PI) * 0.37f;
            ball = FieldPoint.Lerp(ball, origin, Math.Clamp((_elapsed - 0.46f) / (StrikeSeconds - 0.46f), 0, 1));
        }

        float fieldEnd = (float)FieldDimensions.Reference.EndLineXMeters - 1;
        float returnProgress = ReturnSeconds > 0
            ? Math.Clamp((flightSeconds - _trajectory.HangTime) / ReturnSeconds, 0, 1) : 0;
        for (int i = 0; i < _actors.Length; i++)
        {
            FieldPoint point = Formation(i, origin, tee, punt, placement, approach);
            if (placement && i >= 2)
            {
                // The rush meets the protection at the line as the holder sets the snap.
                point.X += _direction * (i < 11 ? 0.30f : -0.72f) * approach;
            }

            if (_kick is { } kick && _elapsed > StrikeSeconds && i != 0 && !placement)
            {
                FieldPoint landing = kick.LandingSpotMeters with
                {
                    X = Math.Clamp(kick.LandingSpotMeters.X, -fieldEnd, fieldEnd),
                    Y = Math.Clamp(kick.LandingSpotMeters.Y, -23, 23),
                    Z = 0
                };
                if (i == 21 && kick.ResultKind is KickResultKind.Returned or KickResultKind.FairCatch)
                {
                    point = FieldPoint.Lerp(point, landing, Math.Clamp(flightSeconds / _trajectory.HangTime, 0, 1));
                    point.X += (kick.FinalSpotXMeters - landing.X) * returnProgress;
                    if (flightSeconds >= _trajectory.HangTime)
                    {
                        if (!_catchPlayed)
                        {
                            _actors[i].PlayCatch(Math.Max(0.5f, kick.LandingSpotMeters.Z));
                            _catchPlayed = true;
                        }

                        if (ReturnSeconds > 0)
                        {
                            ball = point + new FieldPoint(-_direction * 0.28f, 0.20f, 1.18f);
                        }
                    }
                }
                else
                {
                    float lane = (i % 11 - 5) * 1.5f;
                    float targetX = RecoverySeconds > 0 ? ball.X : landing.X + (kick.FinalSpotXMeters - landing.X) * returnProgress;
                    var target = new FieldPoint(Math.Clamp(targetX,
                        -fieldEnd, fieldEnd), Math.Clamp(landing.Y + lane, -23, 23), 0);
                    float distance = FieldPoint.Distance(point, target);
                    float speed = i < 11 ? 8.5f : 4.5f;
                    point = FieldPoint.Lerp(point, target, Math.Clamp(flightSeconds * speed / Math.Max(1, distance), 0, 1));
                }
            }

            PlayerSnapshot previous = _poses[i];
            FieldPoint velocity = delta > 0 ? (point - previous.PositionMeters) / delta : default;
            int facing = i < 11 ? _direction : -_direction;
            PlayerSnapshot current = Pose(i, point, velocity, facing);
            PracticeMotion motion = PracticeMotion.From(previous, current, Math.Max(delta, 0.001f), LocomotionProfiles.WideReceiver);
            UpdateActor(i, current, motion, delta, snap, !tee && motion.Speed < 0.4f);
        }

        if (_leg is not null)
        {
            _leg.Swing = swing;
        }

        // A weight shift and follow-through also read on the capsule fallback.
        _actors[0].Root.RotateObjectLocal(Vector3.Right, -0.24f * swing);
        _ball.Root.Visible = true;
        _ball.Root.Position = PracticeField.Point(ball);
        _ball.Root.Rotation = _elapsed < StrikeSeconds || returnProgress > 0
            ? new Vector3(0, 0, tee ? Mathf.Pi / 2 * (1 - approach) : 0)
            : new Vector3(flightSeconds * (punt ? 19 : 4), 0, flightSeconds * (punt ? 0 : 19));

        Vector3 focus = PracticeField.Point(origin) + Vector3.Up * 1.05f + Vector3.Right * (_direction * 3);
        Vector3 offset = new(-_direction * 10, 4.0f, 3.2f);
        if (flightSeconds > 0)
        {
            float tracking = Mathf.SmoothStep(0, 0.65f, flightSeconds);
            focus = focus.Lerp(PracticeField.Point(ball) + Vector3.Up * 0.12f, tracking);
            offset = offset.Lerp(new Vector3(-_direction * 8, 2.8f, 3.2f), tracking);
            // Keep the goalpost and the ball in the same shot as a place kick arrives.
            if (placement)
            {
                offset.Y -= Math.Min(ball.Z * 0.40f, 8f);
            }
            else
            {
                offset.Y += 2.5f * tracking;
            }
        }

        // Camera placement follows the shot, while its aim always keeps the ball in frame.
        Vector3 cameraPoint = focus + offset;
        cameraPoint.Y = Math.Max(cameraPoint.Y, 2f);
        if (!snap)
        {
            cameraPoint = _camera.GlobalPosition.Lerp(cameraPoint, 1 - Mathf.Exp(-9 * delta));
        }

        _camera.LookAtFromPosition(cameraPoint, focus, Vector3.Up);
    }

    private void UpdateActor(int i, PlayerSnapshot pose, PracticeMotion motion, double delta, bool snap, bool lineStance)
    {
        ContactActor actor = _actors[i];
        actor.UpdatePose(pose, pose, 1);
        actor.UpdateMotion(motion, snap);
        actor.ApplyState(new PlayerContactSnapshot(actor.PlayerId, ContactStatus.Open, 1),
            false, false, null, lineStance && i is >= 2 and < 9, lineStance && i is >= 11 and < 18, motion.Speed);
        actor.AdvanceAnimation(delta);
        _poses[i] = pose;
    }

    private FieldPoint Formation(int i, FieldPoint origin, bool tee, bool punt, bool placement, float approach)
    {
        (float depth, float lateral) = i switch
        {
            0 when tee => (-4.6f * (1 - approach), -1.25f * (1 - approach)),
            0 when punt => (-14 * Yard - 1.5f * (1 - approach), 0),
            0 => (-7 * Yard - 2.25f * (1 - approach), -1.65f * (1 - approach)),
            1 when placement => (-7 * Yard, 0.65f),
            < 11 when tee => (-0.75f, (i - 5.5f) * 3.1f),
            1 when punt => (-4.7f, 0),
            9 or 10 when punt => (-0.7f, (i == 9 ? -1 : 1) * 16),
            < 11 => (i >= 9 ? -1.8f : -0.35f, (i - 5) * 0.90f),
            21 when _kind == KickKind.OnsideKick => (15, 0),
            21 when !placement => (Math.Min(52, (float)FieldDimensions.Reference.GoalLineXMeters - _direction * _line - 4), 0),
            < 20 when placement => (0.9f, (i - 15) * 0.89f),
            >= 20 when placement => (2.4f, (i == 20 ? -1 : 1) * 5.6f),
            _ when _kind == KickKind.OnsideKick => (9.6f + (i % 2), (i - 15.5f) * 3.0f),
            _ when tee => (23 + (i % 3) * 2.1f, (i - 15.5f) * 3.5f),
            _ => (1.25f + (i % 2), (i - 15.5f) * 1.45f)
        };
        if (i == 0 && _elapsed >= StrikeSeconds)
        {
            depth = (origin.X - _line) * _direction - 0.42f;
            lateral = -0.24f;
        }
        else if (i == 0)
        {
            depth -= 0.42f;
            lateral -= 0.24f;
        }

        return new FieldPoint(_line + _direction * depth, _direction * lateral, 0);
    }

    internal static bool IsTee(KickKind kind) => kind is KickKind.Kickoff or KickKind.OnsideKick;

    internal static FieldPoint Origin(KickKind kind, float line, int direction)
    {
        (float depth, float height) = kind switch
        {
            KickKind.Kickoff => (0, 0.24f),
            KickKind.OnsideKick => (0, 0.20f),
            KickKind.Punt => (14 * Yard, 0.94f),
            _ => (7 * Yard, 0.16f)
        };
        float end = (float)FieldDimensions.Reference.EndLineXMeters - 0.01f;
        return new FieldPoint(Math.Clamp(line - direction * depth, -end, end), 0, height);
    }

    private static PlayerSnapshot Pose(int i, FieldPoint position, FieldPoint velocity, int direction)
    {
        double heading = velocity.LengthSquared() > 0.16f
            ? Math.Atan2(velocity.Y, velocity.X) : direction > 0 ? 0 : -Math.PI;
        return new PlayerSnapshot(new EntityId(i + 1), new PlayerId(i + 1), new TeamId(i < 11 ? 1 : 2),
            position, velocity, FieldCoordinates.NormalizeHeadingRadians(heading));
    }
}

/// <summary>Reconstructs the display arc from the committed launch, apex, crossing and landing landmarks.</summary>
internal readonly struct KickTrajectory
{
    private readonly FieldPoint _origin;
    private readonly FieldPoint _landing;
    private readonly FieldPoint? _crossing;
    private readonly float _apex;
    private readonly float _apexFraction;
    private readonly float _launchRise;
    private readonly float _launchRun;

    public KickTrajectory(FieldPoint origin, int direction, KickOutcomeSnapshot kick)
    {
        _origin = origin;
        _landing = kick.LandingSpotMeters;
        HangTime = Math.Max(0.001f, kick.HangTimeSeconds);
        _launchRun = MathF.Cos(kick.LaunchAngleRadians) * kick.LaunchSpeedMetersPerSecond * HangTime;
        _launchRise = MathF.Sin(kick.LaunchAngleRadians) * kick.LaunchSpeedMetersPerSecond * HangTime;
        _apex = kick.MaxHeightMeters;
        _crossing = kick.GoalpostCrossingYMeters is { } y && kick.GoalpostCrossingZMeters is { } z
            ? new FieldPoint(direction * (float)FieldDimensions.Reference.EndLineXMeters, y, z) : null;
        CrossingFraction = _crossing is { } point
            ? Math.Clamp(MathF.Abs(point.X - origin.X) / Math.Max(0.001f, Math.Max(MathF.Abs(_landing.X - origin.X), _launchRun)),
                0.01f, 0.99f) : 1;
        _apexFraction = Math.Clamp(2 * (_apex - origin.Z) / Math.Max(0.001f, _launchRise), 0.01f, 0.99f);
        if (_crossing is { } crossing && MathF.Abs(crossing.Z - _apex) < 0.001f)
        {
            _apexFraction = CrossingFraction;
        }
        else if (_crossing.HasValue && MathF.Abs(CrossingFraction - _apexFraction) < 0.01f)
        {
            _apexFraction = CrossingFraction - 0.005f;
        }
    }

    public float HangTime { get; }
    public float CrossingFraction { get; }
    public float ApexFraction => _apexFraction;

    public FieldPoint Sample(float seconds)
    {
        float t = Math.Clamp(seconds / HangTime, 0, 1);
        if (t <= 0) return _origin;
        if (t >= 1) return _landing;

        FieldPoint next = _crossing ?? _landing;
        bool pastCrossing = t >= CrossingFraction;
        float first = Math.Clamp(t / CrossingFraction, 0, 1);
        float run = FieldPoint.Distance(_origin with { Z = 0 }, next with { Z = 0 });
        float lead = Math.Clamp(_launchRun * CrossingFraction / Math.Max(0.001f, run), 0, 3);
        float firstTravel = first + (lead - 1) * first * (1 - first) * (1 - first);
        FieldPoint point = pastCrossing
            ? FieldPoint.Lerp(next, _landing, (t - CrossingFraction) / (1 - CrossingFraction))
            : FieldPoint.Lerp(_origin, next, firstTravel);
        point.Z = HeightAt(t);
        return point;
    }

    private float HeightAt(float t)
    {
        if (_crossing is { } crossing && CrossingFraction < _apexFraction)
        {
            if (t <= CrossingFraction)
            {
                return Rise(crossing.Z, CrossingFraction, t);
            }

            if (t <= _apexFraction)
            {
                float fraction = (t - CrossingFraction) / (_apexFraction - CrossingFraction);
                return Mathf.Lerp(crossing.Z, _apex, 1 - (1 - fraction) * (1 - fraction));
            }
        }
        else
        {
            if (t <= _apexFraction)
            {
                return Rise(_apex, _apexFraction, t);
            }

            if (_crossing is { } passed)
            {
                return t <= CrossingFraction
                    ? Descend(_apex, passed.Z, (t - _apexFraction) / (CrossingFraction - _apexFraction))
                    : Mathf.Lerp(passed.Z, _landing.Z, (t - CrossingFraction) / (1 - CrossingFraction));
            }
        }

        return Descend(_apex, _landing.Z, (t - _apexFraction) / (1 - _apexFraction));
    }

    private float Rise(float endHeight, float endFraction, float t)
    {
        float f = t / endFraction;
        float slope = Math.Clamp(_launchRise * endFraction / Math.Max(0.001f, endHeight - _origin.Z), 0, 3);
        return Mathf.Lerp(_origin.Z, endHeight, ExhibitionHuddleTransition.Ease(f) + slope * f * (1 - f) * (1 - f));
    }

    private static float Descend(float from, float to, float t) => Mathf.Lerp(from, to, t * t);
}

internal sealed partial class ExhibitionKickLeg : SkeletonModifier3D
{
    private int _thigh;
    private int _shin;
    public float Swing { get; set; }

    public static ExhibitionKickLeg? Attach(Node3D actor)
    {
        if (actor.FindChildren("*", "Skeleton3D", owned: false).FirstOrDefault() is not Skeleton3D skeleton)
        {
            return null;
        }

        int thigh = skeleton.FindBone("Thigh.R");
        int shin = skeleton.FindBone("Shin.R");
        if (thigh < 0 || shin < 0)
        {
            return null;
        }

        var pose = new ExhibitionKickLeg { _thigh = thigh, _shin = shin };
        skeleton.AddChild(pose);
        return pose;
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        Skeleton3D skeleton = GetSkeleton();
        if (Swing <= 0 || skeleton is null)
        {
            return;
        }

        Bend(skeleton, _thigh, -1.32f * Swing);
        Bend(skeleton, _shin, 0.45f * Swing);
    }

    private static void Bend(Skeleton3D skeleton, int bone, float angle)
    {
        Vector3 axis = skeleton.GetBoneGlobalPose(bone).Basis.Inverse() * Vector3.Right;
        skeleton.SetBonePoseRotation(bone,
            skeleton.GetBonePoseRotation(bone) * new Quaternion(axis.Normalized(), angle));
    }
}

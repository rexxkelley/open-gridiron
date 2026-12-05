// SPDX-License-Identifier: GPL-3.0-only

using Godot;

namespace OpenGridiron.Client;

/// <summary>What the spotting official's arms are doing for <see cref="Officials"/>.</summary>
internal enum SpotterPose
{
    None,
    Receive,
    Carry,
    Place
}

/// <summary>
/// Presentation-only dead-ball relay between plays: the umpire jogs to the ball, the ball carrier tosses it to him
/// (or he picks a loose ball up), he carries it to the spot and sets it down. Once the play-call screen opens nobody
/// waits for that: he appears at the spot with the ball and sets it (<see cref="AppearAtSpot"/>). It runs on its own
/// clock in Godot world space and never reads the huddle or break timelines, so the ball and the players move
/// independently. Nothing here
/// writes gameplay state; the authoritative spot only arrives through <see cref="SetSpot"/>.
/// </summary>
internal sealed class BallSpotRelay
{
    public const float ApproachSpeed = 5.2f;
    public const float CarrySpeed = 4.6f;
    public const float Acceleration = 5.5f;
    public const float Deceleration = 4.5f;
    public const float TossRangeMeters = 2.6f;
    public const float MaxApproachSeconds = 3.2f;
    public const float PickUpSeconds = 0.5f;
    public const float PlaceSeconds = 0.45f;
    public const float SetBackMeters = 0.5f;
    public const float CarryHeightMeters = 1.0f;
    private const float TossStandOffMeters = 1.9f;
    private const float PickUpReachMeters = 0.45f;
    private const float MaxTossSpeed = 12f;

    private Vector3 _official;
    private Vector3 _velocity;
    private float _yaw;
    private Vector3 _ball;
    private Vector3 _tossFrom;
    private float _tossSeconds;
    private float _tossLift;
    private float _stageSeconds;
    private float _delay;
    private Vector3 _spot;

    /// <param name="spot">Ground point under the spotted ball (Y is replaced by the ball's resting height).</param>
    /// <param name="held">True while a player holds the ball; it is then tossed to the official.</param>
    /// <param name="delaySeconds">The official reacts to the whistle before he moves in.</param>
    public BallSpotRelay(Vector3 ballShown, Vector3 spot, bool held, float delaySeconds, float ballRadius)
    {
        BallRadius = ballRadius;
        _ball = ballShown;
        _spot = new Vector3(spot.X, ballRadius, spot.Z);
        Held = held;
        _delay = MathF.Max(0f, delaySeconds);
        Stage = RelayStage.Waiting;
    }

    public enum RelayStage
    {
        Waiting,
        Approach,
        Toss,
        PickUp,
        Carry,
        Place,
        Done
    }

    public RelayStage Stage { get; private set; }
    public float BallRadius { get; }

    /// <summary>A player still has the ball in his hands; the presentation draws it there.</summary>
    public bool Held { get; private set; }

    /// <summary>The relay draws the ball (in flight, in the official's hands or set at the spot).</summary>
    public bool OwnsBall => Stage is RelayStage.Toss or RelayStage.PickUp
        or RelayStage.Carry or RelayStage.Place or RelayStage.Done;

    /// <summary>The relay drives the official's position and arms.</summary>
    public bool ControlsOfficial => Stage is not (RelayStage.Waiting or RelayStage.Done);

    public bool Done => Stage == RelayStage.Done;

    /// <summary>The official skipped the walk-in and appeared at the spot (<see cref="AppearAtSpot"/>).</summary>
    public bool Appeared { get; private set; }


    public Vector3 OfficialPosition => _official;
    public float OfficialYaw => _yaw;
    public float OfficialSpeed => new Vector2(_velocity.X, _velocity.Z).Length();
    public Vector3 BallPosition => _ball;
    public Vector3 Spot => _spot;

    public SpotterPose Pose => Stage switch
    {
        RelayStage.Toss => SpotterPose.Receive,
        RelayStage.PickUp or RelayStage.Carry => SpotterPose.Carry,
        RelayStage.Place => SpotterPose.Place,
        _ => SpotterPose.None
    };

    /// <summary>The ruled spot can arrive (or move, after an enforced penalty) while the relay is under way.</summary>
    public void SetSpot(Vector3 spot)
    {
        if (Stage != RelayStage.Done && IsFinite(spot))
        {
            _spot = new Vector3(spot.X, BallRadius, spot.Z);
        }
    }

    /// <summary>
    /// The play-call screen is up: nobody waits for the official to jog in. He appears a step from the spot with the
    /// ball in his hands, on the side he was standing, and sets it down (<see cref="PlaceSeconds"/>).
    /// </summary>
    /// <param name="officialNow">Where the official stands now; it only picks the side he sets the ball from.</param>
    public void AppearAtSpot(Vector3 officialNow)
    {
        if (Stage is RelayStage.Place or RelayStage.Done)
        {
            return;
        }

        Appeared = true;
        Held = false;
        _official = IsFinite(officialNow) ? Flat(officialNow) : Flat(_spot) + new Vector3(0f, 0f, 1f);
        _official = SetPoint();
        _velocity = Vector3.Zero;
        Vector3 toSpot = Flat(_spot) - _official;
        _yaw = MathF.Atan2(toSpot.X, toSpot.Z);
        _ball = CarryPoint();
        _tossFrom = _ball;
        Enter(RelayStage.Place);
    }

    /// <summary>The scene is cut (skip, changed ends): the ball is simply set at the spot.</summary>
    public void Complete()
    {
        Held = false;
        _ball = _spot;
        _velocity = Vector3.Zero;
        Stage = RelayStage.Done;
    }

    /// <param name="ballShown">Where the presentation drew the ball last frame while the relay did not own it (a
    /// carrier's hand, or a dead ball still rolling).</param>
    /// <param name="ballResting">False while a loose dead ball is still bouncing.</param>
    /// <param name="officialNow">The official's current position; it seeds the approach so he never jumps.</param>
    public void Advance(float seconds, Vector3 ballShown, bool ballResting, Vector3 officialNow, float officialYaw)
    {
        float dt = float.IsFinite(seconds) ? Math.Clamp(seconds, 0f, 0.1f) : 0f;
        if (!OwnsBall && IsFinite(ballShown))
        {
            _ball = ballShown;
        }

        _stageSeconds += dt;
        switch (Stage)
        {
            case RelayStage.Waiting:
                _official = Flat(officialNow);
                _yaw = officialYaw;
                _delay -= dt;
                if (_delay <= 0f && (Held || ballResting))
                {
                    Enter(RelayStage.Approach);
                }

                break;
            case RelayStage.Approach:
                AdvanceApproach(dt, ballResting);
                break;
            case RelayStage.Toss:
                Steer(dt, _official, 0f, ApproachSpeed);
                Face(_tossFrom, dt);
                {
                    float t = Math.Clamp(_stageSeconds / _tossSeconds, 0f, 1f);
                    Vector3 hands = CarryPoint();
                    float lift = _tossLift * 4f * t * (1f - t);
                    _ball = _tossFrom.Lerp(hands, t) + Vector3.Up * lift;
                    if (t >= 1f)
                    {
                        Enter(RelayStage.Carry);
                    }
                }

                break;
            case RelayStage.PickUp:
                Steer(dt, _official, 0f, ApproachSpeed);
                {
                    float t = Ease(Math.Clamp(_stageSeconds / PickUpSeconds, 0f, 1f));
                    _ball = _tossFrom.Lerp(CarryPoint(), t);
                    if (t >= 1f)
                    {
                        Enter(RelayStage.Carry);
                    }
                }

                break;
            case RelayStage.Carry:
                {
                    Vector3 setPoint = SetPoint();
                    Steer(dt, setPoint, 0f, CarrySpeed);
                    if (OfficialSpeed > 0.6f)
                    {
                        FaceAlong(_velocity, dt);
                    }
                    else
                    {
                        Face(_spot, dt);
                    }

                    _ball = CarryPoint();
                    if (Flat(_official).DistanceTo(setPoint) < 0.06f && OfficialSpeed < 0.25f)
                    {
                        _tossFrom = _ball;
                        Enter(RelayStage.Place);
                    }
                }

                break;
            case RelayStage.Place:
                {
                    Steer(dt, _official, 0f, CarrySpeed);
                    Face(_spot, dt);
                    float t = Ease(Math.Clamp(_stageSeconds / PlaceSeconds, 0f, 1f));
                    _ball = _tossFrom.Lerp(_spot, t);
                    if (t >= 1f)
                    {
                        _ball = _spot;
                        Enter(RelayStage.Done);
                    }
                }

                break;
            case RelayStage.Done:
                _ball = _spot;
                break;
        }
    }

    private void AdvanceApproach(float dt, bool ballResting)
    {
        Vector3 target = Flat(_ball);
        const float speed = ApproachSpeed;
        if (Held)
        {
            Steer(dt, target, TossStandOffMeters, speed);
            if (OfficialSpeed > 0.6f)
            {
                FaceAlong(_velocity, dt);
            }
            else
            {
                Face(_ball, dt);
            }

            float range = Flat(_official).DistanceTo(target);
            if (range <= TossRangeMeters && _stageSeconds >= 0.25f || _stageSeconds >= MaxApproachSeconds)
            {
                BeginToss();
            }

            return;
        }

        if (!ballResting)
        {
            // Hold short of a ball still bouncing.
            Steer(dt, _official, 0f, speed);
            return;
        }

        Steer(dt, target, PickUpReachMeters, speed);
        FaceAlong(target - _official, dt);
        if (Flat(_official).DistanceTo(target) <= PickUpReachMeters + 0.12f && OfficialSpeed < 0.8f)
        {
            _tossFrom = _ball;
            Enter(RelayStage.PickUp);
        }
    }

    private void BeginToss()
    {
        Held = false;
        _tossFrom = _ball;
        float distance = _tossFrom.DistanceTo(CarryPoint());
        // A short flip carries quickly; a longer one (he gave up closing in) is a lob at no more than about 12 m/s.
        _tossSeconds = Math.Clamp(MathF.Max(0.38f + 0.055f * distance, distance / MaxTossSpeed), 0.4f, 2.2f);
        _tossLift = MathF.Max(MathF.Min(1.0f, 0.12f * distance + 0.25f),
            MathF.Min(2.0f, 0.5f * 9.81f * _tossSeconds * _tossSeconds / 8f));
        Enter(RelayStage.Toss);
    }

    private void Enter(RelayStage stage)
    {
        Stage = stage;
        _stageSeconds = 0f;
    }

    /// <summary>He stops just short of the spot, on the side he came from, so he sets the ball down in front of him.</summary>
    private Vector3 SetPoint()
    {
        Vector3 away = Flat(_official) - Flat(_spot);
        float length = away.Length();
        Vector3 direction = length > 0.05f ? away / length : new Vector3(0f, 0f, 1f);
        return Flat(_spot) + direction * SetBackMeters;
    }

    /// <summary>The ball rides in front of his right hip while he carries it.</summary>
    public Vector3 CarryPoint() => CarryPoint(_official, _yaw);

    public static Vector3 CarryPoint(Vector3 official, float yaw)
    {
        var forward = new Vector3(MathF.Sin(yaw), 0f, MathF.Cos(yaw));
        var right = new Vector3(-MathF.Cos(yaw), 0f, MathF.Sin(yaw));
        return Flat(official) + forward * 0.34f + right * 0.18f + Vector3.Up * CarryHeightMeters;
    }

    /// <summary>Arrive at <paramref name="target"/> (stopping <paramref name="standOff"/> short) without a speed pop.</summary>
    private void Steer(float dt, Vector3 target, float standOff, float maxSpeed)
    {
        if (dt <= 0f)
        {
            return;
        }

        Vector3 to = Flat(target) - Flat(_official);
        float distance = to.Length();
        float remaining = MathF.Max(0f, distance - standOff);
        float desiredSpeed = MathF.Min(maxSpeed, MathF.Sqrt(2f * Deceleration * remaining));
        Vector3 desired = distance > 0.001f && remaining > 0.001f ? to / distance * desiredSpeed : Vector3.Zero;
        _velocity = _velocity.MoveToward(desired, Acceleration * dt);
        Vector3 step = _velocity * dt;
        // Never overshoot the stop point inside one frame.
        if (remaining > 0f && step.Length() > remaining)
        {
            step = step.Normalized() * remaining;
            _velocity = step / dt;
        }

        _official = Flat(_official + step);
    }

    private void Face(Vector3 point, float dt) => FaceAlong(point - _official, dt);

    private void FaceAlong(Vector3 direction, float dt)
    {
        if (direction.X * direction.X + direction.Z * direction.Z < 0.0004f)
        {
            return;
        }

        float target = MathF.Atan2(direction.X, direction.Z);
        _yaw = Mathf.LerpAngle(_yaw, target, 1f - MathF.Exp(-9f * dt));
    }

    private static Vector3 Flat(Vector3 v) => new(v.X, 0f, v.Z);

    private static float Ease(float t) => t * t * (3f - 2f * t);

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

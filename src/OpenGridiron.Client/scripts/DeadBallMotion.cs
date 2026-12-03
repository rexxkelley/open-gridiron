// SPDX-License-Identifier: GPL-3.0-only

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>Cosmetic flight and turf contact for a ball the rules have already declared dead.</summary>
internal sealed class DeadBallMotion
{
    private const int StepsPerSecond = 120;
    private const float StepSeconds = 1f / StepsPerSecond;
    private const int MaxSteps = 6 * StepsPerSecond;
    private const float MinBounceSpeed = 0.65f;
    private const float TurfSpeedRetention = 0.60f;
    private const float RollDampingPerSecond = 1.25f;
    private static readonly FootballProperties Football = FootballProperties.Reference;
    private readonly List<BallSnapshot> _samples;

    public DeadBallMotion(BallSnapshot atWhistle, bool startsAtImpact = false)
    {
        BallSnapshot ball = atWhistle with { Phase = BallPhase.Loose, Owner = null };
        if (startsAtImpact)
        {
            ball = Bounce(ball);
            FirstGroundSeconds = 0f;
        }

        _samples = [ball];
        for (int step = 0; step < MaxSteps && ball.VelocityMetersPerSecond != Vector3.Zero; step++)
        {
            ball = Step(ball, out bool landed);
            _samples.Add(ball);
            if (FirstGroundSeconds is null && landed)
            {
                FirstGroundSeconds = (step + 1) * StepSeconds;
            }
        }

        _samples[^1] = ball with
        {
            Phase = BallPhase.Dead,
            VelocityMetersPerSecond = Vector3.Zero,
            AngularVelocityRadiansPerSecond = Vector3.Zero
        };
    }

    public float? FirstGroundSeconds { get; }

    public float DurationSeconds => (_samples.Count - 1) * StepSeconds;

    public BallSnapshot Sample(float seconds)
    {
        float frame = Math.Clamp(seconds * StepsPerSecond, 0, _samples.Count - 1);
        int index = (int)frame;
        BallSnapshot sample = _samples[index];
        if (index == _samples.Count - 1)
        {
            return sample;
        }

        BallSnapshot to = _samples[index + 1];
        float alpha = frame - index;
        return sample with
        {
            PositionMeters = Vector3.Lerp(sample.PositionMeters, to.PositionMeters, alpha),
            VelocityMetersPerSecond = Vector3.Lerp(sample.VelocityMetersPerSecond, to.VelocityMetersPerSecond, alpha),
            Orientation = Quaternion.Slerp(sample.Orientation, to.Orientation, alpha)
        };
    }

    private static BallSnapshot Step(BallSnapshot ball, out bool landed)
    {
        landed = false;
        Vector3 position = ball.PositionMeters;
        Vector3 velocity = ball.VelocityMetersPerSecond;
        if (position.Z <= Football.RadiusMeters && velocity.Z <= 0f)
        {
            velocity.Z = 0f;
            float speed = velocity.Length();
            float deceleration = Football.GroundFriction * Football.GravityMetersPerSecondSquared +
                RollDampingPerSecond * speed;
            float nextSpeed = MathF.Max(0, speed - deceleration * StepSeconds);
            Vector3 next = speed > 0 ? velocity * (nextSpeed / speed) : Vector3.Zero;
            Vector3 spin = Vector3.Cross(Vector3.UnitZ, next) / Football.RadiusMeters;
            return ball with
            {
                PositionMeters = position + (velocity + next) * (0.5f * StepSeconds),
                VelocityMetersPerSecond = next,
                Orientation = Rotate(ball.Orientation, spin, StepSeconds),
                AngularVelocityRadiansPerSecond = spin
            };
        }

        Vector3 acceleration = -Vector3.UnitZ * Football.GravityMetersPerSecondSquared -
            velocity * (Football.QuadraticDrag * velocity.Length());
        Vector3 nextPosition = position + (velocity + 0.5f * acceleration * StepSeconds) * StepSeconds;
        if (nextPosition.Z <= Football.RadiusMeters)
        {
            landed = true;
            float fraction = Math.Clamp((position.Z - Football.RadiusMeters) / (position.Z - nextPosition.Z), 0, 1);
            float impactSeconds = fraction * StepSeconds;
            BallSnapshot bounced = Bounce(ball with
            {
                PositionMeters = Vector3.Lerp(position, nextPosition, fraction),
                VelocityMetersPerSecond = velocity + acceleration * impactSeconds,
                Orientation = Rotate(ball.Orientation, ball.AngularVelocityRadiansPerSecond, impactSeconds)
            });
            float left = StepSeconds - impactSeconds;
            return bounced with
            {
                PositionMeters = bounced.PositionMeters + bounced.VelocityMetersPerSecond * left,
                Orientation = Rotate(bounced.Orientation, bounced.AngularVelocityRadiansPerSecond, left)
            };
        }

        return ball with
        {
            PositionMeters = nextPosition,
            VelocityMetersPerSecond = velocity + acceleration * StepSeconds,
            Orientation = Rotate(ball.Orientation, ball.AngularVelocityRadiansPerSecond, StepSeconds)
        };
    }

    private static BallSnapshot Bounce(BallSnapshot ball)
    {
        Vector3 velocity = ball.VelocityMetersPerSecond;
        float bounce = -velocity.Z * Football.Restitution;
        Vector3 reflected = new(velocity.X * TurfSpeedRetention, velocity.Y * TurfSpeedRetention,
            bounce >= MinBounceSpeed ? bounce : 0);
        Vector3 tumble = Vector3.Cross(Vector3.UnitZ, reflected) * 1.5f;
        return ball with
        {
            PositionMeters = ball.PositionMeters with { Z = Football.RadiusMeters },
            VelocityMetersPerSecond = reflected,
            AngularVelocityRadiansPerSecond = ball.AngularVelocityRadiansPerSecond * 0.45f + tumble
        };
    }

    private static Quaternion Rotate(Quaternion orientation, Vector3 spin, float seconds)
    {
        float speed = spin.Length();
        return speed <= 0.001f ? orientation : Quaternion.Normalize(
            Quaternion.CreateFromAxisAngle(spin / speed, speed * seconds) * orientation);
    }
}

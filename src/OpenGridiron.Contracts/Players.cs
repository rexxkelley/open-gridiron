// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

/// <summary>Match-start physical inputs for the movement slice, expressed in SI units.</summary>
public sealed record PlayerPhysicalProperties
{
    public const float DefaultHeightMeters = 1.85f;
    public const float DefaultGroundTraction = 1;

    public PlayerPhysicalProperties(
        float massKilograms, float maxSpeedMetersPerSecond, float maxSprintSpeedMetersPerSecond,
        float accelerationMetersPerSecondSquared, float brakingMetersPerSecondSquared, float turnRateRadiansPerSecond)
        : this(massKilograms, maxSpeedMetersPerSecond, maxSprintSpeedMetersPerSecond,
            accelerationMetersPerSecondSquared, brakingMetersPerSecondSquared, turnRateRadiansPerSecond,
            DefaultHeightMeters, DefaultGroundTraction)
    {
    }

    [JsonConstructor]
    public PlayerPhysicalProperties(
        float massKilograms,
        float maxSpeedMetersPerSecond,
        float maxSprintSpeedMetersPerSecond,
        float accelerationMetersPerSecondSquared,
        float brakingMetersPerSecondSquared,
        float turnRateRadiansPerSecond,
        float heightMeters = DefaultHeightMeters,
        float groundTraction = DefaultGroundTraction)
    {
        RequirePositiveFinite(massKilograms, nameof(massKilograms));
        RequirePositiveFinite(maxSpeedMetersPerSecond, nameof(maxSpeedMetersPerSecond));
        RequirePositiveFinite(maxSprintSpeedMetersPerSecond, nameof(maxSprintSpeedMetersPerSecond));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSprintSpeedMetersPerSecond, maxSpeedMetersPerSecond);
        RequirePositiveFinite(accelerationMetersPerSecondSquared, nameof(accelerationMetersPerSecondSquared));
        RequirePositiveFinite(brakingMetersPerSecondSquared, nameof(brakingMetersPerSecondSquared));
        RequirePositiveFinite(turnRateRadiansPerSecond, nameof(turnRateRadiansPerSecond));
        if (!float.IsFinite(heightMeters) || heightMeters is < 1 or > 2.5f)
        {
            throw new ArgumentOutOfRangeException(nameof(heightMeters));
        }

        if (!float.IsFinite(groundTraction) || groundTraction is < 0.2f or > 2)
        {
            throw new ArgumentOutOfRangeException(nameof(groundTraction));
        }

        MassKilograms = massKilograms;
        MaxSpeedMetersPerSecond = maxSpeedMetersPerSecond;
        MaxSprintSpeedMetersPerSecond = maxSprintSpeedMetersPerSecond;
        AccelerationMetersPerSecondSquared = accelerationMetersPerSecondSquared;
        BrakingMetersPerSecondSquared = brakingMetersPerSecondSquared;
        TurnRateRadiansPerSecond = turnRateRadiansPerSecond;
        HeightMeters = heightMeters;
        GroundTraction = groundTraction;
    }

    public float MassKilograms { get; }
    public float MaxSpeedMetersPerSecond { get; }
    public float MaxSprintSpeedMetersPerSecond { get; }
    public float AccelerationMetersPerSecondSquared { get; }
    public float BrakingMetersPerSecondSquared { get; }
    public float TurnRateRadiansPerSecond { get; }
    public float HeightMeters { get; }
    public float GroundTraction { get; }

    private static void RequirePositiveFinite(float value, string parameterName)
    {
        if (!float.IsFinite(value) || value <= 0)
        {
            throw new ArgumentOutOfRangeException(parameterName);
        }
    }
}

/// <summary>Immutable projection of a player's committed position, velocity and facing.</summary>
public sealed record PlayerSnapshot
{
    public PlayerSnapshot(
        EntityId entityId,
        PlayerId playerId,
        TeamId teamId,
        Vector3 positionMeters,
        Vector3 velocityMetersPerSecond,
        double headingRadians)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(entityId.Value, nameof(entityId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(playerId.Value, nameof(playerId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(teamId.Value, nameof(teamId));
        if (!IsFinite(positionMeters))
        {
            throw new ArgumentOutOfRangeException(nameof(positionMeters));
        }

        if (!IsFinite(velocityMetersPerSecond))
        {
            throw new ArgumentOutOfRangeException(nameof(velocityMetersPerSecond));
        }

        if (!double.IsFinite(headingRadians) || headingRadians < -Math.PI || headingRadians >= Math.PI)
        {
            throw new ArgumentOutOfRangeException(nameof(headingRadians));
        }

        EntityId = entityId;
        PlayerId = playerId;
        TeamId = teamId;
        PositionMeters = positionMeters;
        VelocityMetersPerSecond = velocityMetersPerSecond;
        HeadingRadians = headingRadians == 0 ? 0 : headingRadians;
    }

    public EntityId EntityId { get; }
    public PlayerId PlayerId { get; }
    public TeamId TeamId { get; }
    public Vector3 PositionMeters { get; }
    public Vector3 VelocityMetersPerSecond { get; }
    public double HeadingRadians { get; }

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

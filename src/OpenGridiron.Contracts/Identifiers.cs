// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

/// <summary>Positive, host-assigned identity of a match within its session.</summary>
public readonly record struct MatchId
{
    [JsonConstructor]
    public MatchId(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        Value = value;
    }

    public int Value { get; }
}

/// <summary>Positive, match-local identity of a simulation entity.</summary>
public readonly record struct EntityId
{
    [JsonConstructor]
    public EntityId(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        Value = value;
    }

    public int Value { get; }
}

/// <summary>Positive, match-local identity of a participant.</summary>
public readonly record struct PlayerId
{
    [JsonConstructor]
    public PlayerId(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        Value = value;
    }

    public int Value { get; }
}

/// <summary>Positive, match-local identity of a team.</summary>
public readonly record struct TeamId
{
    [JsonConstructor]
    public TeamId(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        Value = value;
    }

    public int Value { get; }
}

/// <summary>Positive, match-local identity of an authority-registered input source.</summary>
public readonly record struct ControllerId
{
    [JsonConstructor]
    public ControllerId(int value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        Value = value;
    }

    public int Value { get; }
}

/// <summary>Count of committed steps. Zero identifies the initialized state.</summary>
public readonly record struct SimulationTick
{
    [JsonConstructor]
    public SimulationTick(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        Value = value;
    }

    public long Value { get; }
}

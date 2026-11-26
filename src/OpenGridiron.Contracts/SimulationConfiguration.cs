// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

public static class ContractVersion
{
    public const int Current = 1;
}

/// <summary>Validated, immutable match settings shared by both the driver and its consumers.</summary>
public sealed record SimulationConfiguration
{
    public const int CurrentSchemaVersion = 1;
    public const int DefaultTickRateHz = 60;
    public const int MaximumTickRateHz = 240;

    public SimulationConfiguration(int schemaVersion, int tickRateHz, FieldDimensions field)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(schemaVersion, CurrentSchemaVersion);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickRateHz);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(tickRateHz, MaximumTickRateHz);
        ArgumentNullException.ThrowIfNull(field);

        SchemaVersion = schemaVersion;
        TickRateHz = tickRateHz;
        Field = field;
    }

    public static SimulationConfiguration Default { get; } =
        new(CurrentSchemaVersion, DefaultTickRateHz, FieldDimensions.Reference);

    public int SchemaVersion { get; }
    public int TickRateHz { get; }
    public FieldDimensions Field { get; }

    [JsonIgnore]
    public double StepSeconds => 1.0 / TickRateHz;

    public double ElapsedSeconds(SimulationTick tick) => tick.Value / (double)TickRateHz;
}

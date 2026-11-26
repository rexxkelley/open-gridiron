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
    public const double DefaultPracticeRunoffMeters = 5;
    public const double MaximumPracticeRunoffMeters = 20;

    public SimulationConfiguration(int schemaVersion, int tickRateHz, FieldDimensions field)
        : this(schemaVersion, tickRateHz, field, 0)
    {
    }

    [JsonConstructor]
    public SimulationConfiguration(int schemaVersion, int tickRateHz, FieldDimensions field,
        double practiceRunoffMeters = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(schemaVersion, CurrentSchemaVersion);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickRateHz);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(tickRateHz, MaximumTickRateHz);
        ArgumentNullException.ThrowIfNull(field);
        if (!double.IsFinite(practiceRunoffMeters) || practiceRunoffMeters is < 0 or > MaximumPracticeRunoffMeters)
        {
            throw new ArgumentOutOfRangeException(nameof(practiceRunoffMeters));
        }

        SchemaVersion = schemaVersion;
        TickRateHz = tickRateHz;
        Field = field;
        PracticeRunoffMeters = practiceRunoffMeters == 0 ? 0 : practiceRunoffMeters;
    }

    public static SimulationConfiguration Default { get; } =
        new(CurrentSchemaVersion, DefaultTickRateHz, FieldDimensions.Reference);

    public int SchemaVersion { get; }
    public int TickRateHz { get; }
    public FieldDimensions Field { get; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double PracticeRunoffMeters { get; }

    [JsonIgnore]
    public double StepSeconds => 1.0 / TickRateHz;

    public double ElapsedSeconds(SimulationTick tick) => tick.Value / (double)TickRateHz;
}

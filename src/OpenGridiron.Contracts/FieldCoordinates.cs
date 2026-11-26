// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

public static class FootballUnits
{
    public const double MetersPerYard = 0.9144;
    public const double MetersPerFoot = 0.3048;
    public const double MetersPerInch = 0.0254;
    public const double KilogramsPerPound = 0.45359237;
    public const double MetersPerSecondPerMilePerHour = 0.44704;
}

/// <summary>Engine-neutral coordinate math shared by tools and presentation adapters.</summary>
public static class FieldCoordinates
{
    /// <summary>Transforms a simulation point or free vector into Godot world axes.</summary>
    public static Vector3 ToGodot(Vector3 simulation) => new(simulation.X, simulation.Z, -simulation.Y);

    /// <summary>Transforms a Godot world point or free vector into simulation axes.</summary>
    public static Vector3 FromGodot(Vector3 godot) => new(godot.X, -godot.Z, godot.Y);

    public static double NormalizeHeadingRadians(double radians)
    {
        if (!double.IsFinite(radians))
        {
            throw new ArgumentOutOfRangeException(nameof(radians));
        }

        double heading = radians % Math.Tau;
        if (heading >= Math.PI)
        {
            return heading - Math.Tau;
        }

        if (heading < -Math.PI)
        {
            return heading + Math.Tau;
        }

        return heading == 0 ? 0 : heading;
    }

    /// <summary>Returns Godot Y-axis yaw for an imported model whose local front is +Z.</summary>
    public static double ToGodotModelYawRadians(double headingRadians) =>
        NormalizeHeadingRadians(NormalizeHeadingRadians(headingRadians) + Math.PI / 2);
}

/// <summary>Symmetric field dimensions in meters, independent of the rendered mesh.</summary>
public sealed record FieldDimensions
{
    public FieldDimensions(double goalLineDistanceMeters, double endZoneDepthMeters, double widthMeters)
    {
        float goalLineAtPosePrecision = (float)(goalLineDistanceMeters / 2);
        if (!float.IsFinite(goalLineAtPosePrecision) || goalLineAtPosePrecision <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(goalLineDistanceMeters));
        }

        float endLineAtPosePrecision = (float)(goalLineDistanceMeters / 2 + endZoneDepthMeters);
        if (!float.IsFinite(endLineAtPosePrecision) || endLineAtPosePrecision <= goalLineAtPosePrecision)
        {
            throw new ArgumentOutOfRangeException(nameof(endZoneDepthMeters));
        }

        float sidelineAtPosePrecision = (float)(widthMeters / 2);
        if (!float.IsFinite(sidelineAtPosePrecision) || sidelineAtPosePrecision <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(widthMeters));
        }

        GoalLineDistanceMeters = goalLineDistanceMeters;
        EndZoneDepthMeters = endZoneDepthMeters;
        WidthMeters = widthMeters;
    }

    public static FieldDimensions Reference { get; } = new(
        100 * FootballUnits.MetersPerYard,
        10 * FootballUnits.MetersPerYard,
        (160.0 / 3) * FootballUnits.MetersPerYard);

    public double GoalLineDistanceMeters { get; }
    public double EndZoneDepthMeters { get; }
    public double WidthMeters { get; }

    [JsonIgnore]
    public double GoalLineXMeters => GoalLineDistanceMeters / 2;

    [JsonIgnore]
    public double EndLineXMeters => GoalLineXMeters + EndZoneDepthMeters;

    [JsonIgnore]
    public double SidelineYMeters => WidthMeters / 2;
}

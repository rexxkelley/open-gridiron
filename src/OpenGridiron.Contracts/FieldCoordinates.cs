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

/// <summary>Ground-plane regions enclosed by the reference field geometry.</summary>
public enum FieldRegion
{
    /// <summary>Between the goal lines and sidelines.</summary>
    FieldOfPlay,

    /// <summary>Beyond the negative goal line, through the negative end line and between the sidelines.</summary>
    NegativeEndZone,

    /// <summary>Beyond the positive goal line, through the positive end line and between the sidelines.</summary>
    PositiveEndZone,

    /// <summary>Inside the practice bounds but outside the field of play and end zones.</summary>
    Runoff,

    /// <summary>Beyond the practice bounds.</summary>
    Outside
}

/// <summary>Hash geometry profiles for eleven-player scrimmage.</summary>
public enum ScrimmageFieldFormat { Professional, College, HighSchool }

/// <summary>Immutable field geometry derived from authoritative dimensions.</summary>
public sealed class FieldLayout
{
    /// <summary>Painted width of an ordinary yard line.</summary>
    public const double YardLineWidthMeters = 4 * FootballUnits.MetersPerInch;

    /// <summary>Painted length of an inbounds hash mark.</summary>
    public const double HashMarkLengthMeters = 2 * FootballUnits.MetersPerFoot;

    private const double HashMarkInboundEdgeFromSidelineMeters =
        70 * FootballUnits.MetersPerFoot + 9 * FootballUnits.MetersPerInch;

    public FieldLayout(FieldDimensions field)
        : this(field, HashMarkInboundEdgeFromSidelineMeters)
    {
    }

    private FieldLayout(FieldDimensions field, double hashInsetMeters)
    {
        ArgumentNullException.ThrowIfNull(field);

        Field = field;
        HashInsetFromSidelineMeters = hashInsetMeters;
        double hashMarkInboundEdge = field.SidelineYMeters - hashInsetMeters;
        HashMarkCenterYMeters = hashMarkInboundEdge >= 0
            ? hashMarkInboundEdge + HashMarkLengthMeters / 2
            : null;
    }

    /// <summary>Authoritative symmetric dimensions used by this layout.</summary>
    public FieldDimensions Field { get; }
    public double HashInsetFromSidelineMeters { get; }

    /// <summary>
    /// Positive lateral center of a hash mark, or <see langword="null"/> when the field is too
    /// narrow for a complete mark between the sideline and the center line.
    /// </summary>
    public double? HashMarkCenterYMeters { get; }

    /// <summary>Reference-field layout shared by scrimmage spotting.</summary>
    public static FieldLayout Reference { get; } = new(FieldDimensions.Reference);

    private static FieldLayout College { get; } = new(FieldDimensions.Reference, 60 * FootballUnits.MetersPerFoot);
    private static FieldLayout HighSchool { get; } =
        new(FieldDimensions.Reference, 53 * FootballUnits.MetersPerFoot + 4 * FootballUnits.MetersPerInch);

    public static FieldLayout ForScrimmage(ScrimmageFieldFormat format) => format switch
    {
        ScrimmageFieldFormat.Professional => Reference,
        ScrimmageFieldFormat.College => College,
        ScrimmageFieldFormat.HighSchool => HighSchool,
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    };

    public static ScrimmageFieldFormat ParseScrimmageFormat(string format) => format switch
    {
        "pro" => ScrimmageFieldFormat.Professional,
        "college" => ScrimmageFieldFormat.College,
        "high-school" => ScrimmageFieldFormat.HighSchool,
        _ => throw new ArgumentException("Scrimmage format must be pro, college, or high-school.", nameof(format))
    };

    /// <summary>
    /// Lateral distance of a hash mark's inbound edge from the center line: a dead ball outside it is spotted on it.
    /// Zero when the field has no hash marks, which keeps every spot at the center.
    /// </summary>
    public float BallSpotHashYMeters => HashMarkCenterYMeters is { } center ? (float)(center - HashMarkLengthMeters / 2) : 0f;

    /// <summary>
    /// World ball Y for a named spot (<c>left</c>, <c>middle</c> or <c>right</c>) as seen by an offense attacking
    /// <paramref name="attackSign"/>.
    /// </summary>
    public float HashSpotYMeters(string spot, int attackSign = 1)
    {
        ValidateAttackSign(attackSign);
        return attackSign * spot switch
        {
            "left" => BallSpotHashYMeters,
            "middle" or "center" => 0f,
            "right" => -BallSpotHashYMeters,
            _ => throw new ArgumentException("A hash spot must be left, middle or right.", nameof(spot))
        };
    }

    /// <summary>Longitudinal position in yards from the starting goal line toward the goal being attacked.</summary>
    public double YardLineXMeters(double yardsFromGoalLine, int attackSign)
    {
        ValidateAttackSign(attackSign);
        ValidateYardsFromGoalLine(yardsFromGoalLine);

        double meters = yardsFromGoalLine * FootballUnits.MetersPerYard;
        return attackSign * Math.Min(meters - Field.GoalLineXMeters, Field.GoalLineXMeters);
    }

    /// <summary>Yards from the starting goal line toward the goal being attacked.</summary>
    public double YardsFromGoalLine(double xMeters, int attackSign)
    {
        ValidateAttackSign(attackSign);
        if (!double.IsFinite(xMeters) || Math.Abs(xMeters) > Field.GoalLineXMeters)
        {
            throw new ArgumentOutOfRangeException(nameof(xMeters));
        }

        return (attackSign * xMeters + Field.GoalLineXMeters) / FootballUnits.MetersPerYard;
    }

    /// <summary>
    /// Classifies a ground point. Region edges are inclusive and carry no officiating meaning;
    /// boundary and goal-line rulings remain with the rules layer.
    /// </summary>
    public FieldRegion Classify(double xMeters, double yMeters, double practiceRunoffMeters)
    {
        ValidateFinite(xMeters, nameof(xMeters));
        ValidateFinite(yMeters, nameof(yMeters));
        ValidatePracticeRunoff(practiceRunoffMeters);

        double absoluteX = Math.Abs(xMeters);
        double absoluteY = Math.Abs(yMeters);
        if (absoluteY <= Field.SidelineYMeters)
        {
            if (absoluteX <= Field.GoalLineXMeters)
            {
                return FieldRegion.FieldOfPlay;
            }

            if (absoluteX <= Field.EndLineXMeters)
            {
                return xMeters < 0 ? FieldRegion.NegativeEndZone : FieldRegion.PositiveEndZone;
            }
        }

        return absoluteX <= Field.EndLineXMeters + practiceRunoffMeters
            && absoluteY <= Field.SidelineYMeters + practiceRunoffMeters
                ? FieldRegion.Runoff
                : FieldRegion.Outside;
    }

    /// <summary>Half extents of the rectangular practice area including the runoff.</summary>
    public Vector2 PracticeHalfExtents(double practiceRunoffMeters)
    {
        ValidatePracticeRunoff(practiceRunoffMeters);
        return new Vector2(
            RoundInside(Field.EndLineXMeters + practiceRunoffMeters),
            RoundInside(Field.SidelineYMeters + practiceRunoffMeters));
    }

    // A committed float pose on the limit must still be inside the double-precision geometry.
    private static float RoundInside(double extent)
    {
        float rounded = (float)extent;
        return rounded > extent ? MathF.BitDecrement(rounded) : rounded;
    }

    private void ValidateYardsFromGoalLine(double yardsFromGoalLine)
    {
        double goalLineYards = Field.GoalLineDistanceMeters / FootballUnits.MetersPerYard;
        if (!double.IsFinite(yardsFromGoalLine) || yardsFromGoalLine < 0 || yardsFromGoalLine > goalLineYards)
        {
            throw new ArgumentOutOfRangeException(nameof(yardsFromGoalLine));
        }
    }

    private static void ValidateAttackSign(int attackSign)
    {
        if (attackSign is not (-1 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(attackSign));
        }
    }

    private static void ValidateFinite(double value, string parameterName)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(parameterName);
        }
    }

    private static void ValidatePracticeRunoff(double practiceRunoffMeters)
    {
        if (!double.IsFinite(practiceRunoffMeters)
            || practiceRunoffMeters < 0
            || practiceRunoffMeters > SimulationConfiguration.MaximumPracticeRunoffMeters)
        {
            throw new ArgumentOutOfRangeException(nameof(practiceRunoffMeters));
        }
    }
}

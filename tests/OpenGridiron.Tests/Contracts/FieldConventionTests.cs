// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using Xunit;

namespace OpenGridiron.Tests.Contracts;

public sealed class FieldConventionTests
{
    [Fact]
    public void ReferenceField_UsesExactFootballConversions()
    {
        FieldDimensions field = FieldDimensions.Reference;
        Assert.Equal(45.72, field.GoalLineXMeters, 10);
        Assert.Equal(54.864, field.EndLineXMeters, 10);
        Assert.Equal(24.384, field.SidelineYMeters, 10);
        Assert.Equal(53 + 1.0 / 3, field.WidthMeters / FootballUnits.MetersPerYard, 10);
        Assert.Equal(3 * FootballUnits.MetersPerFoot, FootballUnits.MetersPerYard, 10);
        Assert.Equal(12 * FootballUnits.MetersPerInch, FootballUnits.MetersPerFoot, 10);
        Assert.Equal(90.718474, 200 * FootballUnits.KilogramsPerPound, 10);
        Assert.Equal(8.9408, 20 * FootballUnits.MetersPerSecondPerMilePerHour, 10);
    }

    [Fact]
    public void WorldMapping_PreservesHandednessAndFieldDirections()
    {
        Vector3 longitudinal = FieldCoordinates.ToGodot(Vector3.UnitX);
        Vector3 lateral = FieldCoordinates.ToGodot(Vector3.UnitY);
        Vector3 up = FieldCoordinates.ToGodot(Vector3.UnitZ);
        Assert.Equal(Vector3.UnitX, longitudinal);
        Assert.Equal(-Vector3.UnitZ, lateral);
        Assert.Equal(Vector3.UnitY, up);
        Assert.Equal(up, Vector3.Cross(longitudinal, lateral));
        Assert.Equal(Vector3.Zero, FieldCoordinates.ToGodot(Vector3.Zero));

        FieldDimensions field = FieldDimensions.Reference;
        var positiveEndCorner = new Vector3((float)field.EndLineXMeters, (float)field.SidelineYMeters, 0);
        Assert.Equal(new Vector3(54.864f, 0, -24.384f), FieldCoordinates.ToGodot(positiveEndCorner));
        Assert.Equal(-positiveEndCorner, FieldCoordinates.FromGodot(FieldCoordinates.ToGodot(-positiveEndCorner)));
        Assert.Equal((float)field.GoalLineXMeters, FieldCoordinates.ToGodot(new((float)field.GoalLineXMeters, 0, 0)).X);
    }

    [Fact]
    public void BlenderReferenceMarkers_MapToGodotModelAxes()
    {
        Assert.Equal(Vector3.UnitZ, FieldCoordinates.ToGodot(-Vector3.UnitY));
        Assert.Equal(Vector3.UnitY, FieldCoordinates.ToGodot(Vector3.UnitZ));
        Assert.Equal(Vector3.UnitX, FieldCoordinates.ToGodot(Vector3.UnitX));
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(Math.PI / 2, 0, -1)]
    [InlineData(-Math.PI / 2, 0, 1)]
    [InlineData(-Math.PI, -1, 0)]
    public void ImportedModelFront_RotatesToMappedSimulationHeading(double heading, float x, float z)
    {
        double yaw = FieldCoordinates.ToGodotModelYawRadians(heading);
        Vector3 front = Vector3.Transform(Vector3.UnitZ, Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)yaw));
        Assert.InRange(Vector3.Distance(front, new Vector3(x, 0, z)), 0, 1e-6f);
    }

    [Fact]
    public void HeadingWrapping_UsesHalfOpenRangeAndCanonicalZero()
    {
        Assert.Equal(-Math.PI, FieldCoordinates.NormalizeHeadingRadians(Math.PI));
        Assert.Equal(Math.PI / 2, FieldCoordinates.NormalizeHeadingRadians(-3 * Math.PI / 2));
        Assert.Equal(0, BitConverter.DoubleToInt64Bits(FieldCoordinates.NormalizeHeadingRadians(-Math.Tau)));
        Assert.Throws<ArgumentOutOfRangeException>(() => FieldCoordinates.NormalizeHeadingRadians(double.PositiveInfinity));
    }

    [Fact]
    public void FieldDimensions_RejectInvalidGeometry()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FieldDimensions(0, 9, 49));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FieldDimensions(91, -9, 49));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FieldDimensions(91, 9, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FieldDimensions(double.MaxValue, double.MaxValue, 49));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FieldDimensions(91, double.Epsilon, 49));
    }
}

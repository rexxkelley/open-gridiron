// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using Xunit;

namespace OpenGridiron.Tests.Contracts;

public sealed class M1FieldGeometryTests
{
    private static readonly FieldLayout ReferenceLayout = new(FieldDimensions.Reference);

    [Fact]
    public void Layout_UsesNflMarkingDimensions()
    {
        Assert.Equal(0.1016, FieldLayout.YardLineWidthMeters, 12);
        Assert.Equal(0.6096, FieldLayout.HashMarkLengthMeters, 12);
        Assert.Equal(4 * FootballUnits.MetersPerInch, FieldLayout.YardLineWidthMeters, 12);
        Assert.Equal(2 * FootballUnits.MetersPerFoot, FieldLayout.HashMarkLengthMeters, 12);
    }

    [Fact]
    public void ReferenceHashCenter_MeasuresInboundFromSideline()
    {
        double inboundEdge = 70 * FootballUnits.MetersPerFoot + 9 * FootballUnits.MetersPerInch;
        double expectedCenter = FieldDimensions.Reference.SidelineYMeters - inboundEdge
            + FieldLayout.HashMarkLengthMeters / 2;

        Assert.NotNull(ReferenceLayout.HashMarkCenterYMeters);
        Assert.Equal(expectedCenter, ReferenceLayout.HashMarkCenterYMeters.Value, 12);
        Assert.Equal(2.8194, ReferenceLayout.HashMarkCenterYMeters.Value
            - FieldLayout.HashMarkLengthMeters / 2, 12);
        Assert.Equal(3.1242, ReferenceLayout.HashMarkCenterYMeters.Value, 12);
        Assert.True(ReferenceLayout.HashMarkCenterYMeters.Value
            + FieldLayout.HashMarkLengthMeters / 2 < FieldDimensions.Reference.SidelineYMeters);
    }

    [Fact]
    public void NarrowField_OmitsHashMarksThatCannotFitInsideTheSideline()
    {
        var narrow = new FieldLayout(new FieldDimensions(91.44, 9.144, 43));
        var wideEnough = new FieldLayout(new FieldDimensions(91.44, 9.144, 44));

        Assert.Null(narrow.HashMarkCenterYMeters);
        Assert.Equal(0.7402, wideEnough.HashMarkCenterYMeters!.Value, 12);
    }

    [Theory]
    [InlineData(0, 1, -45.72)]
    [InlineData(1, 1, -44.8056)]
    [InlineData(25, 1, -22.86)]
    [InlineData(50, 1, 0)]
    [InlineData(75, 1, 22.86)]
    [InlineData(100, 1, 45.72)]
    [InlineData(0, -1, 45.72)]
    [InlineData(25, -1, 22.86)]
    [InlineData(50, -1, 0)]
    [InlineData(100, -1, -45.72)]
    public void YardLine_ConvertsFromAttackedGoalLine(double yards, int attackSign, double expectedX)
    {
        Assert.Equal(expectedX, ReferenceLayout.YardLineXMeters(yards, attackSign), 12);
    }

    [Fact]
    public void YardLine_UsesSuppliedFieldDimensions()
    {
        var layout = new FieldLayout(new FieldDimensions(90, 9, 48));

        Assert.Equal(-45, layout.YardLineXMeters(0, 1), 12);
        Assert.Equal(0, layout.YardLineXMeters(90 / FootballUnits.MetersPerYard / 2, 1), 12);
        Assert.Equal(45, layout.YardLineXMeters(90 / FootballUnits.MetersPerYard, 1), 12);
        Assert.Equal(45, layout.YardLineXMeters(0, -1), 12);
        Assert.Equal(-45, layout.YardLineXMeters(90 / FootballUnits.MetersPerYard, -1), 12);
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 5)]
    [InlineData(1, 33.5)]
    [InlineData(1, 50)]
    [InlineData(1, 100)]
    [InlineData(-1, 0)]
    [InlineData(-1, 5)]
    [InlineData(-1, 33.5)]
    [InlineData(-1, 50)]
    [InlineData(-1, 100)]
    public void YardLine_RoundTripsForBothAttackDirections(int attackSign, double yards)
    {
        double x = ReferenceLayout.YardLineXMeters(yards, attackSign);
        Assert.Equal(yards, ReferenceLayout.YardsFromGoalLine(x, attackSign), 10);
    }

    [Fact]
    public void FiveYardLines_RoundTripAcrossTheFieldOfPlay()
    {
        for (int yards = 5; yards < 100; yards += 5)
        {
            double x = ReferenceLayout.YardLineXMeters(yards, 1);
            Assert.Equal(yards, ReferenceLayout.YardsFromGoalLine(x, 1), 10);
            Assert.Equal(-x, ReferenceLayout.YardLineXMeters(yards, -1), 12);
        }
    }

    [Fact]
    public void YardLine_RejectsValuesOutsideTheFieldOfPlay()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceLayout.YardLineXMeters(-0.001, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceLayout.YardLineXMeters(100.001, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceLayout.YardLineXMeters(double.NaN, 1));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ReferenceLayout.YardLineXMeters(double.PositiveInfinity, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceLayout.YardsFromGoalLine(-45.721, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceLayout.YardsFromGoalLine(45.721, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceLayout.YardsFromGoalLine(double.NaN, 1));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ReferenceLayout.YardsFromGoalLine(double.NegativeInfinity, 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(-2)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void YardLine_RejectsInvalidAttackSign(int attackSign)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceLayout.YardLineXMeters(50, attackSign));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceLayout.YardsFromGoalLine(0, attackSign));
    }

    [Theory]
    [InlineData(0, 0, FieldRegion.FieldOfPlay)]
    [InlineData(45.72, 24.384, FieldRegion.FieldOfPlay)]
    [InlineData(-45.72, -24.384, FieldRegion.FieldOfPlay)]
    [InlineData(-45.721, 0, FieldRegion.NegativeEndZone)]
    [InlineData(-50, 10, FieldRegion.NegativeEndZone)]
    [InlineData(-54.864, 0, FieldRegion.NegativeEndZone)]
    [InlineData(45.721, 0, FieldRegion.PositiveEndZone)]
    [InlineData(50, -10, FieldRegion.PositiveEndZone)]
    [InlineData(54.864, 0, FieldRegion.PositiveEndZone)]
    [InlineData(0, 24.385, FieldRegion.Runoff)]
    [InlineData(50, 24.385, FieldRegion.Runoff)]
    [InlineData(54.865, 0, FieldRegion.Runoff)]
    [InlineData(59.864, 0, FieldRegion.Runoff)]
    [InlineData(59.864, 29.384, FieldRegion.Runoff)]
    [InlineData(59.865, 0, FieldRegion.Outside)]
    [InlineData(0, 29.385, FieldRegion.Outside)]
    [InlineData(-60, -30, FieldRegion.Outside)]
    public void Classify_AssignsInclusiveGroundRegions(double x, double y, FieldRegion expected)
    {
        Assert.Equal(expected, ReferenceLayout.Classify(x, y, 5));
    }

    [Theory]
    [InlineData(45.72, 0, FieldRegion.FieldOfPlay)]
    [InlineData(45.721, 0, FieldRegion.PositiveEndZone)]
    [InlineData(54.864, 0, FieldRegion.PositiveEndZone)]
    [InlineData(54.865, 0, FieldRegion.Outside)]
    [InlineData(0, 24.384, FieldRegion.FieldOfPlay)]
    [InlineData(0, 24.385, FieldRegion.Outside)]
    public void Classify_WithNoRunoff_EndsAtEndLineAndSideline(double x, double y, FieldRegion expected)
    {
        Assert.Equal(expected, ReferenceLayout.Classify(x, y, 0));
    }

    [Fact]
    public void Classify_RejectsInvalidArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceLayout.Classify(double.NaN, 0, 5));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ReferenceLayout.Classify(0, double.PositiveInfinity, 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceLayout.Classify(0, 0, -0.001));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceLayout.Classify(0, 0, 20.001));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceLayout.Classify(0, 0, double.NaN));
    }

    [Fact]
    public void PracticeHalfExtents_WrapEndLinesAndSidelines()
    {
        Vector2 extents = ReferenceLayout.PracticeHalfExtents(5);

        Assert.Equal(59.864, extents.X, 4);
        Assert.Equal(29.384, extents.Y, 4);
        Assert.Equal(ReferenceLayout.Field.EndLineXMeters, ReferenceLayout.PracticeHalfExtents(0).X, 4);
        Assert.Equal(ReferenceLayout.Field.SidelineYMeters, ReferenceLayout.PracticeHalfExtents(0).Y, 4);
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceLayout.PracticeHalfExtents(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => ReferenceLayout.PracticeHalfExtents(21));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ReferenceLayout.PracticeHalfExtents(double.PositiveInfinity));
    }

    [Fact]
    public void PracticeHalfExtents_RepresentableEdgeClassifiesInside()
    {
        Vector2 edge = ReferenceLayout.PracticeHalfExtents(5);
        Assert.Equal(FieldRegion.Runoff, ReferenceLayout.Classify(edge.X, edge.Y, 5));
    }

    [Fact]
    public void Layout_RejectsNullDimensionsAndExposesItsField()
    {
        Assert.Throws<ArgumentNullException>(() => new FieldLayout(null!));
        Assert.Same(FieldDimensions.Reference, ReferenceLayout.Field);
    }
}

// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlaybook;

/// <summary>
/// Football-authenticity invariants for the Phase 2 fixtures. These tests pin the authored coverage families
/// and route-level structure that the calibration sweep depends on; they do not execute the simulation.
/// </summary>
public sealed class AuthenticPlaybookTests
{
    private const string Cover1File = "cover1.defense.json";
    private const string Cover2File = "cover2.defense.json";
    private const string Cover3File = "cover3.defense.json";
    private const string Cover1BlitzFile = "cover1-blitz.defense.json";
    private const string Cover3BlitzFile = "cover3-blitz.defense.json";

    private static readonly int[] EligibleCoverageTargets = [1, 2, 3, 4, 5];
    private static readonly int[] DeepThirdSlots = [6, 7, 9];
    private static readonly int[] UnderneathZoneSlots = [5, 8, 10];

    [Theory]
    [InlineData(Cover1File, CoverageShell.Man)]
    [InlineData(Cover2File, CoverageShell.Cover2)]
    [InlineData(Cover3File, CoverageShell.Cover3)]
    [InlineData(Cover1BlitzFile, CoverageShell.Man)]
    [InlineData(Cover3BlitzFile, CoverageShell.Cover3)]
    public void DefenseFixture_DeclaresItsCoverageShell(string fileName, CoverageShell expected)
    {
        PlayDefinition defense = PlaybookTestSupport.Load(fileName);

        Assert.True(defense.Shell.HasValue, $"{fileName} must declare a coverage shell.");
        Assert.Equal(expected, defense.Shell.Value);
    }

    [Theory]
    [InlineData(Cover1File)]
    [InlineData(Cover2File)]
    [InlineData(Cover3File)]
    [InlineData(Cover1BlitzFile)]
    [InlineData(Cover3BlitzFile)]
    public void DefenseFixture_HasAnElevenPersonNflStyleFrontAndSecondary(string fileName)
    {
        PlayDefinition defense = PlaybookTestSupport.Load(fileName);

        Assert.Equal(11, defense.Slots.Count);
        Assert.Equal(4, defense.Slots.Count(static slot =>
            slot.Role is PositionRole.End or PositionRole.DefensiveTackle));
        Assert.Equal(2, defense.Slots.Count(static slot => slot.Role == PositionRole.Linebacker));
        Assert.Equal(3, defense.Slots.Count(static slot => slot.Role == PositionRole.Cornerback));
        Assert.Equal(2, defense.Slots.Count(static slot => slot.Role == PositionRole.Safety));
    }

    [Fact]
    public void Cover1_IsManFreeWithFiveUnderneathAndOneRobber()
    {
        PlayDefinition defense = PlaybookTestSupport.Load(Cover1File);

        Assert.Equal(4, Count(defense, AssignmentKind.Rush));
        Assert.Equal(5, Count(defense, AssignmentKind.ManCover));
        Assert.Equal(2, Count(defense, AssignmentKind.ZoneCover));
        Assert.Equal(EligibleCoverageTargets, ManTargets(defense));

        AssertAlignment(defense, 0, PositionRole.End, 1, -3.4f);
        AssertAlignment(defense, 1, PositionRole.DefensiveTackle, 1, -1.1f);
        AssertAlignment(defense, 2, PositionRole.DefensiveTackle, 1, 1.1f);
        AssertAlignment(defense, 3, PositionRole.End, 1, 3.4f);
        AssertAlignment(defense, 6, PositionRole.Cornerback, 5.5f, -18);
        AssertAlignment(defense, 7, PositionRole.Cornerback, 5.5f, 18);
        AssertAlignment(defense, 8, PositionRole.Cornerback, 5, 8);
        AssertAlignment(defense, 9, PositionRole.Safety, 14, 0);
        AssertAlignment(defense, 10, PositionRole.Safety, 7.5f, -2.5f);

        PlayAssignment freeSafety = Assignment(defense, 9);
        Assert.Equal(AssignmentKind.ZoneCover, freeSafety.Kind);
        AssertPoint(18, 0, freeSafety.ZoneCenter);
        Assert.Equal(18f, freeSafety.DepthMeters);

        PlayAssignment robber = Assignment(defense, 10);
        Assert.Equal(AssignmentKind.ZoneCover, robber.Kind);
        AssertPoint(6, 0, robber.ZoneCenter);
        Assert.Equal(6f, robber.DepthMeters);
        Assert.DoesNotContain(
            defense.Slots.Where(static slot => slot.Role == PositionRole.Cornerback),
            static slot => slot.AlignmentMeters.Y == 0);
    }

    [Fact]
    public void Cover2_IsTwoDeepTwoFlatZone()
    {
        PlayDefinition defense = PlaybookTestSupport.Load(Cover2File);

        Assert.Equal(4, Count(defense, AssignmentKind.Rush));
        Assert.Equal(0, Count(defense, AssignmentKind.ManCover));
        Assert.Equal(7, Count(defense, AssignmentKind.ZoneCover));

        AssertAlignment(defense, 4, PositionRole.Linebacker, 4.2f, -3.5f);
        AssertAlignment(defense, 5, PositionRole.Linebacker, 4.2f, 2.5f);
        AssertAlignment(defense, 6, PositionRole.Cornerback, 5, -17);
        AssertAlignment(defense, 7, PositionRole.Cornerback, 5, 17);
        AssertAlignment(defense, 8, PositionRole.Cornerback, 5, 8);
        AssertAlignment(defense, 9, PositionRole.Safety, 14, -9);
        AssertAlignment(defense, 10, PositionRole.Safety, 14, 9);

        AssertZone(defense, 4, 6, -5, 6);
        AssertZone(defense, 5, 7, 0, 7);
        AssertZone(defense, 6, 4, -15, 4);
        AssertZone(defense, 7, 4, 15, 4);
        AssertZone(defense, 8, 6, 7, 6);
        AssertZone(defense, 9, 18, -10, 18);
        AssertZone(defense, 10, 18, 10, 18);
    }

    [Fact]
    public void Cover3_IsSkyZoneWithOneMiddleSafetyAndNoZeroDepthCorner()
    {
        PlayDefinition defense = PlaybookTestSupport.Load(Cover3File);

        Assert.Equal(4, Count(defense, AssignmentKind.Rush));
        Assert.Equal(0, Count(defense, AssignmentKind.ManCover));
        Assert.Equal(7, Count(defense, AssignmentKind.ZoneCover));

        AssertAlignment(defense, 4, PositionRole.Linebacker, 4.2f, -3);
        AssertAlignment(defense, 5, PositionRole.Linebacker, 4.2f, 3);
        AssertAlignment(defense, 6, PositionRole.Cornerback, 6.5f, -17.5f);
        AssertAlignment(defense, 7, PositionRole.Cornerback, 6.5f, 17.5f);
        AssertAlignment(defense, 8, PositionRole.Cornerback, 5.5f, -9);
        AssertAlignment(defense, 9, PositionRole.Safety, 14, 0);
        AssertAlignment(defense, 10, PositionRole.Safety, 7, 8);

        AssertZone(defense, 4, 6, -4, 6);
        AssertZone(defense, 5, 6, 4, 6);
        AssertZone(defense, 6, 16, -15, 16);
        AssertZone(defense, 7, 16, 15, 16);
        AssertZone(defense, 8, 5, -11, 5);
        AssertZone(defense, 9, 18, 0, 18);
        AssertZone(defense, 10, 5, 10, 5);

        // Exactly one safety plays the deep middle, and no corner is stacked over the center.
        Assert.Single(defense.Assignments, static assignment =>
            assignment.Kind == AssignmentKind.ZoneCover &&
            MathF.Abs(assignment.ZoneCenter.Y) <= 4 &&
            assignment.DepthMeters >= 10);
        Assert.DoesNotContain(
            defense.Slots.Where(static slot => slot.Role == PositionRole.Cornerback),
            static slot => slot.AlignmentMeters.Y == 0);
    }

    [Fact]
    public void Cover1Blitz_IsFiveManPressureWithManFreeBehindIt()
    {
        PlayDefinition defense = PlaybookTestSupport.Load(Cover1BlitzFile);

        Assert.Equal(5, Count(defense, AssignmentKind.Rush));
        Assert.Equal(5, Count(defense, AssignmentKind.ManCover));
        Assert.Equal(1, Count(defense, AssignmentKind.ZoneCover));
        Assert.Equal(EligibleCoverageTargets, ManTargets(defense));

        AssertAlignment(defense, 4, PositionRole.Linebacker, 3.5f, -2.5f);
        Assert.Equal(AssignmentKind.Rush, Assignment(defense, 4).Kind);
        AssertZone(defense, 9, 18, 0, 18);
        Assert.Equal(14f, Slot(defense, 9).AlignmentMeters.X);
        Assert.Equal(0f, Slot(defense, 9).AlignmentMeters.Y);
    }

    [Fact]
    public void Cover3Blitz_IsFiveManFireZoneWithThreeDeepAndThreeUnderneath()
    {
        PlayDefinition defense = PlaybookTestSupport.Load(Cover3BlitzFile);

        Assert.Equal(5, Count(defense, AssignmentKind.Rush));
        Assert.Equal(0, Count(defense, AssignmentKind.ManCover));
        Assert.Equal(6, Count(defense, AssignmentKind.ZoneCover));
        Assert.Equal(AssignmentKind.Rush, Assignment(defense, 4).Kind);
        AssertAlignment(defense, 4, PositionRole.Linebacker, 3.5f, -2.5f);

        PlayAssignment[] deep = [.. defense.Assignments.Where(static assignment =>
            assignment.Kind == AssignmentKind.ZoneCover && assignment.DepthMeters >= 15)];
        PlayAssignment[] underneath = [.. defense.Assignments.Where(static assignment =>
            assignment.Kind == AssignmentKind.ZoneCover && assignment.DepthMeters <= 7)];
        Assert.Equal(3, deep.Length);
        Assert.Equal(DeepThirdSlots, deep.Select(static assignment => assignment.Slot).Order());
        Assert.Equal(3, underneath.Length);
        Assert.Equal(UnderneathZoneSlots, underneath.Select(static assignment => assignment.Slot).Order());
        AssertZone(defense, 9, 18, 0, 18);
    }

    [Theory]
    [InlineData("shotgun-slants.offense.json")]
    [InlineData("shotgun-levels.offense.json")]
    [InlineData("shotgun-mesh.offense.json")]
    [InlineData("shotgun-verticals.offense.json")]
    [InlineData("shotgun-qb-draw.offense.json")]
    [InlineData("shotgun-qb-sweep.offense.json")]
    [InlineData("shotgun-inside-zone.offense.json")]
    [InlineData("shotgun-outside-zone.offense.json")]
    public void OffenseFixture_KeepsAShotgunElevenPersonnelShape(string fileName)
    {
        PlayDefinition offense = PlaybookTestSupport.Load(fileName);

        Assert.True(offense.Shotgun);
        Assert.Equal(11, offense.Slots.Count);
        Assert.Equal(11, offense.Assignments.Count);
        Assert.Equal(5, offense.Slots.Count(static slot =>
            slot.Role is PositionRole.Center or PositionRole.Guard or PositionRole.Tackle));
    }

    [Fact]
    public void Slants_IsAQuickGameWithDistinctRouteLevels()
    {
        PlayDefinition offense = PlaybookTestSupport.Load("shotgun-slants.offense.json");

        AssertRoute(offense, 2, RouteKind.Slant, 5);
        AssertRoute(offense, 3, RouteKind.Dig, 12);
        AssertRoute(offense, 4, RouteKind.Streak, 16);
        AssertRoute(offense, 5, RouteKind.Curl, 8);
        AssertCheckReleaseFlat(offense, 1);
        AssertPassProtection(offense);
    }

    [Fact]
    public void Levels_IsAThreeLevelInCuttingConcept()
    {
        PlayDefinition offense = PlaybookTestSupport.Load("shotgun-levels.offense.json");

        AssertRoute(offense, 2, RouteKind.Dig, 10);
        AssertRoute(offense, 3, RouteKind.Dig, 16);
        AssertRoute(offense, 4, RouteKind.Drag, 5);
        AssertRoute(offense, 5, RouteKind.Curl, 7);
        AssertCheckReleaseFlat(offense, 1);
        AssertPassProtection(offense);
    }

    [Fact]
    public void Verticals_IsAFourVerticalDeepStretch()
    {
        PlayDefinition offense = PlaybookTestSupport.Load("shotgun-verticals.offense.json");

        AssertRoute(offense, 2, RouteKind.Streak, 22);
        AssertRoute(offense, 3, RouteKind.Post, 20);
        AssertRoute(offense, 4, RouteKind.Corner, 16);
        AssertRoute(offense, 5, RouteKind.Out, 10);
        AssertCheckReleaseFlat(offense, 1);
        AssertPassProtection(offense);
    }

    [Fact]
    public void Mesh_IsTwoShallowCrossersBehindAVerticalStem()
    {
        PlayDefinition offense = PlaybookTestSupport.Load("shotgun-mesh.offense.json");

        Assert.Equal(PlayKind.Pass, offense.Kind);
        AssertRoute(offense, 2, RouteKind.Corner, 15);
        AssertRoute(offense, 3, RouteKind.Post, 18);
        AssertRoute(offense, 4, RouteKind.Drag, 5);
        AssertRoute(offense, 5, RouteKind.Drag, 6);
        PlaySlot tightEnd = offense.Slots.Single(static slot => slot.Slot == 4);
        PlaySlot slotReceiver = offense.Slots.Single(static slot => slot.Slot == 5);
        Assert.True(tightEnd.AlignmentMeters.Y * slotReceiver.AlignmentMeters.Y < 0,
            "Mesh shallow drags must start on opposite sides of the formation so they cross.");
        AssertCheckReleaseFlat(offense, 1);
        AssertPassProtection(offense);
    }

    [Fact]
    public void QbDraw_IsADesignedCarryToTheAuthoredLane()
    {
        PlayDefinition offense = PlaybookTestSupport.Load("shotgun-qb-draw.offense.json");

        Assert.Equal(PlayKind.Run, offense.Kind);
        AssertAlignment(offense, 0, PositionRole.Quarterback, -5.5f, 0);
        PlayAssignment carry = Assignment(offense, 0);
        Assert.Equal(AssignmentKind.Carry, carry.Kind);
        AssertPoint(1, 0.5f, carry.ZoneCenter);
        Assert.All(
            offense.Assignments.Where(static assignment => assignment.Slot != 0),
            static assignment => Assert.Equal(AssignmentKind.RunBlock, assignment.Kind));
    }

    [Fact]
    public void QbSweep_AlignsUnderCenterShotgunAndSweepsTheAuthoredLane()
    {
        PlayDefinition offense = PlaybookTestSupport.Load("shotgun-qb-sweep.offense.json");

        Assert.Equal(PlayKind.Run, offense.Kind);
        AssertAlignment(offense, 0, PositionRole.Quarterback, -5.5f, 0);
        PlayAssignment carry = Assignment(offense, 0);
        Assert.Equal(AssignmentKind.Carry, carry.Kind);
        AssertPoint(0.5f, 7.5f, carry.ZoneCenter);
        Assert.All(
            offense.Assignments.Where(static assignment => assignment.Slot != 0),
            static assignment => Assert.Equal(AssignmentKind.RunBlock, assignment.Kind));
    }

    [Fact]
    public void InsideZone_UsesTheQuarterbackToRunningBackHandoffConvention()
    {
        PlayDefinition offense = PlaybookTestSupport.Load("shotgun-inside-zone.offense.json");

        Assert.Equal(PlayKind.Run, offense.Kind);
        AssertAlignment(offense, 1, PositionRole.RunningBack, -5.5f, -2.4f);
        AssertHandoffCarryPair(offense, laneX: 1, laneY: 1, quarterbackDepth: 8, runningBackDepth: 12);
    }

    [Fact]
    public void OutsideZone_AttacksTheEdgeWithTheSameHandoffConvention()
    {
        PlayDefinition offense = PlaybookTestSupport.Load("shotgun-outside-zone.offense.json");

        Assert.Equal(PlayKind.Run, offense.Kind);
        AssertAlignment(offense, 1, PositionRole.RunningBack, -5.5f, -2.4f);
        AssertHandoffCarryPair(offense, laneX: 0.5f, laneY: 7.5f, quarterbackDepth: 8, runningBackDepth: 14);
    }

    private static void AssertHandoffCarryPair(
        PlayDefinition offense, float laneX, float laneY, float quarterbackDepth, float runningBackDepth)
    {
        PlayAssignment quarterback = Assignment(offense, 0);
        Assert.Equal(AssignmentKind.Carry, quarterback.Kind);
        Assert.Equal(1, quarterback.TargetSlot);
        AssertPoint(laneX, laneY, quarterback.ZoneCenter);
        Assert.Equal(quarterbackDepth, quarterback.DepthMeters);

        PlayAssignment runningBack = Assignment(offense, 1);
        Assert.Equal(AssignmentKind.Carry, runningBack.Kind);
        AssertPoint(laneX, laneY, runningBack.ZoneCenter);
        Assert.Equal(runningBackDepth, runningBack.DepthMeters);

        Assert.Equal(2, offense.Assignments.Count(static assignment => assignment.Kind == AssignmentKind.Carry));
        Assert.All(
            offense.Assignments.Where(static assignment =>
                assignment.Slot > 1),
            static assignment => Assert.Equal(AssignmentKind.RunBlock, assignment.Kind));
    }

    private static void AssertPassProtection(PlayDefinition offense)
    {
        int[] lineSlots = [6, 7, 8, 9, 10];
        foreach (int slot in lineSlots)
        {
            Assert.Equal(AssignmentKind.PassProtect, Assignment(offense, slot).Kind);
        }
    }

    private static void AssertCheckReleaseFlat(PlayDefinition offense, int slot)
    {
        PlayAssignment assignment = Assignment(offense, slot);
        Assert.Equal(AssignmentKind.CheckRelease, assignment.Kind);
        Assert.Equal(RouteKind.Flat, assignment.Route);
        Assert.Equal(2f, assignment.DepthMeters);
    }

    private static void AssertRoute(PlayDefinition offense, int slot, RouteKind route, float depth)
    {
        PlayAssignment assignment = Assignment(offense, slot);
        Assert.Equal(AssignmentKind.PassRoute, assignment.Kind);
        Assert.Equal(route, assignment.Route);
        Assert.Equal(depth, assignment.DepthMeters);
    }

    private static void AssertZone(PlayDefinition defense, int slot, float x, float y, float depth)
    {
        PlayAssignment assignment = Assignment(defense, slot);
        Assert.Equal(AssignmentKind.ZoneCover, assignment.Kind);
        AssertPoint(x, y, assignment.ZoneCenter);
        Assert.Equal(depth, assignment.DepthMeters);
    }

    private static void AssertAlignment(
        PlayDefinition definition, int slot, PositionRole role, float x, float y)
    {
        PlaySlot playSlot = Slot(definition, slot);
        Assert.Equal(role, playSlot.Role);
        Assert.Equal(x, playSlot.AlignmentMeters.X);
        Assert.Equal(y, playSlot.AlignmentMeters.Y);
    }

    private static void AssertPoint(float x, float y, System.Numerics.Vector2 point)
    {
        Assert.Equal(x, point.X);
        Assert.Equal(y, point.Y);
    }

    private static int Count(PlayDefinition definition, AssignmentKind kind) =>
        definition.Assignments.Count(assignment => assignment.Kind == kind);

    private static int[] ManTargets(PlayDefinition defense) =>
        [.. defense.Assignments
            .Where(static assignment => assignment.Kind == AssignmentKind.ManCover)
            .Select(static assignment => assignment.TargetSlot)
            .Order()];

    private static PlayAssignment Assignment(PlayDefinition definition, int slot) =>
        definition.Assignments.Single(assignment => assignment.Slot == slot);

    private static PlaySlot Slot(PlayDefinition definition, int slot) =>
        definition.Slots.Single(candidate => candidate.Slot == slot);
}

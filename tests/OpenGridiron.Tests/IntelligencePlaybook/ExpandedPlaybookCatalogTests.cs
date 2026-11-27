// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.IntelligenceScenarios;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlaybook;

public sealed class ExpandedPlaybookCatalogTests
{
    public static TheoryData<string, bool> CatalogFiles
    {
        get
        {
            var files = new TheoryData<string, bool>();
            foreach (string path in Directory.GetFiles(PlaybookTestSupport.PlaysDirectory, "*.json").Order(StringComparer.Ordinal))
            {
                files.Add(Path.GetFileName(path), path.EndsWith(".offense.json", StringComparison.Ordinal));
            }

            return files;
        }
    }

    [Theory]
    [MemberData(nameof(CatalogFiles))]
    public void EveryDocumentLoadsWithElevenUniqueSlotsAlignmentsAndAssignments(string fileName, bool isOffense)
    {
        string path = Path.Combine(PlaybookTestSupport.PlaysDirectory, fileName);
        PlayDefinition definition = isOffense ? PlaybookLoader.LoadOffenseFile(path) : PlaybookLoader.LoadFile(path);

        Assert.Equal(definition.Id + (isOffense ? ".offense.json" : ".defense.json"), fileName);
        Assert.Equal(Enumerable.Range(0, 11), definition.Slots.Select(static s => s.Slot).Order());
        Assert.Equal(Enumerable.Range(0, 11), definition.Assignments.Select(static a => a.Slot).Order());
        Assert.Equal(11, definition.Slots.Select(static s => s.AlignmentMeters).Distinct().Count());
    }

    [Fact]
    public void ExhibitionScrimmageCatalogIsLegalAndMirroredInEitherDirection()
    {
        var (offense, defense) = ExhibitionFactory.LoadScrimmagePlaybooks(PlaybookTestSupport.PlaysDirectory);
        Assert.Equal(offense.Length + defense.Length,
            offense.Concat(defense).Select(static p => p.Id).Distinct(StringComparer.Ordinal).Count());

        foreach (PlayDefinition play in offense)
        {
            Assert.Equal(PositionRole.Quarterback, play.Slots.Single(static s => s.Slot == 0).Role);
            Assert.Equal(5, play.Slots.Count(static s => AlignmentValidator.IsLineman(s.Role)));
            Assert.DoesNotContain(play.Slots, static s => AlignmentValidator.IsLineman(s.Role) && s.Eligible);
            foreach (PlayAssignment assignment in play.Assignments)
            {
                Assert.Contains(assignment.Kind, new[]
                {
                    AssignmentKind.Carry, AssignmentKind.RunBlock, AssignmentKind.PassProtect,
                    AssignmentKind.PassRoute, AssignmentKind.CheckRelease
                });
                if (assignment.Kind is AssignmentKind.PassRoute or AssignmentKind.CheckRelease && assignment.Slot != 0)
                {
                    Assert.True(play.Slots.Single(s => s.Slot == assignment.Slot).Eligible, play.Id);
                }
            }

            AssertMirroredSnap(play, defense[0]);
        }

        foreach (PlayDefinition play in defense)
        {
            Assert.All(play.Slots, static s =>
            {
                Assert.False(s.Eligible);
                Assert.Contains(s.Role, new[]
                {
                    PositionRole.End, PositionRole.DefensiveTackle, PositionRole.Linebacker,
                    PositionRole.Cornerback, PositionRole.Safety
                });
            });
            foreach (PlayAssignment assignment in play.Assignments)
            {
                Assert.Contains(assignment.Kind, new[]
                {
                    AssignmentKind.Rush, AssignmentKind.ManCover, AssignmentKind.ZoneCover,
                    AssignmentKind.Contain, AssignmentKind.Pursue
                });
                if (assignment.Kind == AssignmentKind.ManCover)
                {
                    Assert.InRange(assignment.TargetSlot, 1, 5);
                }
            }

            AssertMirroredSnap(offense[0], play);
        }
    }

    [Theory]
    [InlineData("singleback-dive", false, -0.95f, 1, 0, 2, 2)]
    [InlineData("i-form-iso", false, -0.95f, 1, 1, 2, 1)]
    [InlineData("strong-i-power", false, -0.95f, 1, 1, 2, 1)]
    [InlineData("weak-i-counter", false, -0.95f, 1, 1, 2, 1)]
    [InlineData("pistol-sweep", true, -3.6f, 1, 0, 3, 1)]
    [InlineData("shotgun-rb-screen", true, -5.2f, 1, 0, 3, 1)]
    [InlineData("goal-line-qb-sneak", false, -0.95f, 1, 1, 1, 2)]
    [InlineData("empty-choice", true, -5.15f, 0, 0, 5, 0)]
    public void OffensiveFormationsHaveExpectedPersonnel(string id, bool shotgun, float quarterbackDepth,
        int backs, int fullbacks, int receivers, int tightEnds)
    {
        PlayDefinition play = PlayScenario.LoadOffense(id);
        Assert.Equal(shotgun, play.Shotgun);
        Assert.Equal(new Vector2(quarterbackDepth, 0f), play.Slots[0].AlignmentMeters);
        Assert.Equal(backs, CountRole(play, PositionRole.RunningBack));
        Assert.Equal(fullbacks, CountRole(play, PositionRole.Fullback));
        Assert.Equal(receivers, CountRole(play, PositionRole.Receiver));
        Assert.Equal(tightEnds, CountRole(play, PositionRole.TightEnd));
        Assert.Equal(5, play.Slots.Count(s => AlignmentValidator.IsEligibleReceiver(play, s)));

        if (fullbacks > 0 && id.Contains("-i-", StringComparison.Ordinal))
        {
            float offset = play.Slots.Single(static s => s.Role == PositionRole.Fullback).AlignmentMeters.Y;
            Assert.Equal(id.StartsWith("strong", StringComparison.Ordinal) ? 1 : -1, MathF.Sign(offset));
        }
    }

    [Theory]
    [InlineData("base-34-seam-match", 3, 4, 2, 2, 4, CoverageShell.Cover3)]
    [InlineData("base-43-cover2", 4, 3, 2, 2, 4, CoverageShell.Cover2)]
    [InlineData("nickel-robber-bracket", 4, 2, 3, 2, 4, CoverageShell.Man)]
    [InlineData("nickel-split-field", 4, 2, 3, 2, 4, null)]
    [InlineData("dime-quarters", 4, 1, 4, 2, 4, null)]
    [InlineData("dime-palms-look", 4, 1, 4, 2, 4, CoverageShell.Cover2)]
    [InlineData("dime-cross-pressure", 4, 1, 4, 2, 5, CoverageShell.Man)]
    [InlineData("goal-line-bear", 5, 3, 2, 1, 6, CoverageShell.Man)]
    [InlineData("cover4-prevent", 3, 2, 3, 3, 3, null)]
    public void DefensePersonnelRushCountAndLegacyShellMatchTheCall(string id,
        int linemen, int linebackers, int cornerbacks, int safeties, int rushers, CoverageShell? shell)
    {
        PlayDefinition play = PlayScenario.LoadDefense(id);
        Assert.Equal(linemen, CountRole(play, PositionRole.End) + CountRole(play, PositionRole.DefensiveTackle));
        Assert.Equal(linebackers, CountRole(play, PositionRole.Linebacker));
        Assert.Equal(cornerbacks, CountRole(play, PositionRole.Cornerback));
        Assert.Equal(safeties, CountRole(play, PositionRole.Safety));
        Assert.Equal(rushers, play.Assignments.Count(static a => a.Kind == AssignmentKind.Rush));
        Assert.Equal(shell, play.Shell);
    }

    private static int CountRole(PlayDefinition play, PositionRole role) => play.Slots.Count(s => s.Role == role);

    private static void AssertMirroredSnap(PlayDefinition offense, PlayDefinition defense)
    {
        const float los = 9f;
        using MatchRunner forward = PlayDrill.Create(new PlayOptions(offense, defense,
            LineOfScrimmageXMeters: los, AttackSign: 1, FullField: true));
        using MatchRunner reverse = PlayDrill.Create(new PlayOptions(offense, defense,
            LineOfScrimmageXMeters: -los, AttackSign: -1, FullField: true));
        Assert.Empty(AlignmentValidator.Inspect(forward.Snapshot, offense, los, 1, TeamSide.Home, new SimulationTick(1)));
        Assert.Empty(AlignmentValidator.Inspect(reverse.Snapshot, offense, -los, -1, TeamSide.Away, new SimulationTick(1)));

        foreach (PlaySlot slot in offense.Slots.Concat(defense.Slots))
        {
            Assert.True(MathF.Abs(slot.AlignmentMeters.Y) < FieldDimensions.Reference.SidelineYMeters);
        }

        for (int i = 0; i < 22; i++)
        {
            Vector3 first = forward.Snapshot.Players[i].PositionMeters;
            Vector3 mirrored = reverse.Snapshot.Players[i].PositionMeters;
            Assert.Equal(-first.X, mirrored.X, 4);
            Assert.Equal(-first.Y, mirrored.Y, 4);
            Assert.Equal(first.Z, mirrored.Z);
        }
    }
}

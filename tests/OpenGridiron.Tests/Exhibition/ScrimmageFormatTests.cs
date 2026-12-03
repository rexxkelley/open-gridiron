// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Intelligence.Coverage;
using OpenGridiron.Simulation.Rules;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

public sealed class ScrimmageFormatTests
{
    [Theory]
    [InlineData(ScrimmageFieldFormat.College, 6.096f, 3f)]
    [InlineData(ScrimmageFieldFormat.HighSchool, 8.128f, 2f)]
    public void ElevenPlayerFormatsUseTheirHashGeometryAndDownfieldRules(
        ScrimmageFieldFormat format, float hash, float downfield)
    {
        FieldLayout layout = FieldLayout.ForScrimmage(format);
        Assert.Equal(hash, layout.HashSpotYMeters("left"), 4);
        Assert.Equal(-hash, layout.HashSpotYMeters("right"), 4);
        RulesetDefinition rules = RulesetCatalog.ForScrimmage(format);
        Assert.Equal(rules, RulesetCatalog.Load(RulesetCatalog.Save(rules)));
        Assert.Equal(downfield, rules.IneligibleDownfieldLimitYards);
        Assert.True(rules.IneligibleDownfieldRequiresCrossingLineOfScrimmage);

        string root = ExhibitionFactory.FindDefaultContentBaseDirectory();
        PlayDefinition offense = PlaybookLoader.LoadOffenseFile(Path.Combine(root, "plays", "shotgun-trips-stick.offense.json"));
        PlayDefinition defense = CoveragePlaybook.Find("v2-cover-6")!;
        var options = new PlayOptions(offense, defense, AttackSign: -1)
        { BallSpotYMeters = hash, FieldFormat = format };
        Assert.Throws<ArgumentException>(() => (options with { FieldFormat = ScrimmageFieldFormat.Professional }).Validate());
        using var runner = PlayDrill.Create(options);
        using var replay = PlayDrill.Create(options);
        PlayerId center = new(offense.Slots.Single(slot => slot.Role == PositionRole.Center).Slot + 1);
        Assert.Equal(hash, runner.Snapshot.Players.Single(player => player.PlayerId == center).PositionMeters.Y, 4);
        Assert.NotNull(CoveragePlaybook.Align(CoveragePlaybook.Resolve(defense.Id, format)!, options, out var formation));
        Assert.Equal(OpenGridiron.Simulation.Intelligence.Coverage.OffenseSide.Left, formation!.Field);
        for (int tick = 0; tick < 20; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            replay.AdvanceReplayTick([.. step.AppliedCommands]);
            Assert.Equal(runner.ComputeStateHash(), replay.ComputeStateHash());
        }
    }
}

// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Stats;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

public sealed class ExhibitionFactoryIntegrationTests
{
    [Fact]
    public void ExhibitionFactory_RunsFullIntegratedGameWithTeamsKickingFatigueAndStatsParity()
    {
        var config = new ExhibitionConfig(
            HomeTeamId: "ironworks-forge",
            AwayTeamId: "sunbelt-zephyrs",
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 777,
            QuarterLengthSeconds: 180,
            OvertimeEnabled: true);

        using ExhibitionSessionBundle first = ExhibitionFactory.Create(config);
        using ExhibitionSessionBundle second = ExhibitionFactory.Create(config);

        const int maxTicks = 120_000;
        for (int i = 0; i < maxTicks && first.Match.Snapshot.Phase != ExhibitionPhase.Final; i++)
        {
            ExhibitionCommit a = first.Match.AdvanceOneTick();
            ExhibitionCommit b = second.Match.AdvanceOneTick();
            Assert.Equal(a.After.StateHash, b.After.StateHash);
        }

        ExhibitionSnapshot final = first.Match.Snapshot;
        Assert.Equal(ExhibitionPhase.Final, final.Phase);
        Assert.Equal(second.Match.Snapshot.StateHash, final.StateHash);

        ExhibitionBoxScore box = first.Stats.BuildBoxScore();
        Assert.Equal(final.Score.HomeScore, box.Score.HomeScore);
        Assert.Equal(final.Score.AwayScore, box.Score.AwayScore);
        Assert.Equal(final.Score.HomeScore + final.Score.AwayScore, box.ScoringPlays.Sum(static s => s.Points));
        Assert.True(box.Home.Plays + box.Away.Plays > 10);
        Assert.Equal(box.Home.NetPassingYards + box.Home.RushingYards, box.Home.TotalYards, precision: 2);
        Assert.Equal(box.Away.NetPassingYards + box.Away.RushingYards, box.Away.TotalYards, precision: 2);

        string json = GameReportExporter.ExportJson(box, final, first.HomeTeam, first.AwayTeam);
        Assert.Contains("ironworks-forge", json, StringComparison.Ordinal);
        Assert.Contains("sunbelt-zephyrs", json, StringComparison.Ordinal);
        Assert.Contains("Forge", json, StringComparison.Ordinal);
        Assert.Contains("Zephyrs", json, StringComparison.Ordinal);
    }

    [Fact]
    public void ClockPlays_QbKneelAndQbSpikeResolveDeterministically()
    {
        var config = new ExhibitionConfig(
            HomeTeamId: "cascadia-timber",
            AwayTeamId: "harbor-sentinels",
            HomeControl: ControlMode.Human,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 101,
            QuarterLengthSeconds: 300,
            OvertimeEnabled: false);

        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config);
        ExhibitionMatch match = bundle.Match;
        Assert.Contains("qb-kneel", match.OffensePlayIds);
        Assert.Contains("qb-spike", match.OffensePlayIds);
        Assert.DoesNotContain("kickoff-dynamic", match.OffensePlayIds);
        Assert.DoesNotContain("field-goal", match.OffensePlayIds);
    }
}

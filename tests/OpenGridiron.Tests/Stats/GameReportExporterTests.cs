// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Stats;
using Xunit;

namespace OpenGridiron.Tests.Stats;

public sealed class GameReportExporterTests
{
    private static readonly MatchId Match = new(12);

    [Fact]
    public void JsonExportUsesStableSchemaOrderingAndNames()
    {
        ExhibitionBoxScore box = Box();
        ExhibitionSnapshot snapshot = Snapshot();
        TeamDefinition home = Team("home", "Gridiron", "Home", "HOM", new PlayerId(1), "A. Rivera", 12);
        TeamDefinition away = Team("away", "Gridiron", "Away", "AWY", new PlayerId(1), "M. Chen", 7);

        string first = GameReportExporter.ExportJson(box, snapshot, home, away);
        string second = GameReportExporter.ExportJson(box, snapshot, home, away);
        Assert.Equal(first, second);

        using JsonDocument document = JsonDocument.Parse(first);
        JsonElement root = document.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(12, root.GetProperty("matchId").GetInt32());
        Assert.Equal("final", root.GetProperty("status").GetProperty("phase").GetString());
        Assert.Equal(10, root.GetProperty("teams").GetProperty("home").GetProperty("score").GetInt32());
        Assert.Equal(7, root.GetProperty("teams").GetProperty("away").GetProperty("score").GetInt32());
        Assert.Equal(7, root.GetProperty("teams").GetProperty("home").GetProperty("quarterScores")[0].GetInt32());
        Assert.Equal(380f, root.GetProperty("teams").GetProperty("home").GetProperty("stats")
            .GetProperty("totalYards").GetSingle());
        Assert.Equal("A. Rivera", root.GetProperty("teams").GetProperty("home").GetProperty("players")[0]
            .GetProperty("name").GetString());
        Assert.Equal("touchdown", root.GetProperty("scoringPlays")[0].GetProperty("kind").GetString());
        Assert.Equal(2, root.GetProperty("drives").GetArrayLength());
        Assert.Equal("kick", root.GetProperty("drives")[1].GetProperty("result").GetString());
    }

    [Fact]
    public void FormattedSummaryContainsEveryReportSection()
    {
        ExhibitionBoxScore box = Box();
        TeamDefinition home = Team("home", "Gridiron", "Home", "HOM", new PlayerId(1), "A. Rivera", 12);
        TeamDefinition away = Team("away", "Gridiron", "Away", "AWY", new PlayerId(1), "M. Chen", 7);

        string text = GameReportExporter.FormatSummaryText(box, Snapshot(), home, away);

        Assert.Contains("OpenGridiron Exhibition Box Score", text, StringComparison.Ordinal);
        Assert.Contains("Gridiron Away 7 at Gridiron Home 10", text, StringComparison.Ordinal);
        Assert.Contains("Score by quarter", text, StringComparison.Ordinal);
        Assert.Contains("Team statistics", text, StringComparison.Ordinal);
        Assert.Contains("Top passers", text, StringComparison.Ordinal);
        Assert.Contains("A. Rivera", text, StringComparison.Ordinal);
        Assert.Contains("Top rushers", text, StringComparison.Ordinal);
        Assert.Contains("Top receivers", text, StringComparison.Ordinal);
        Assert.Contains("Top defenders", text, StringComparison.Ordinal);
        Assert.Contains("Scoring summary", text, StringComparison.Ordinal);
        Assert.Contains("Drive summary", text, StringComparison.Ordinal);
        Assert.Contains("Touchdown", text, StringComparison.Ordinal);
        Assert.Contains("Q1", text, StringComparison.Ordinal);
        Assert.Contains("own 25", text, StringComparison.Ordinal);
    }

    [Fact]
    public void FormattedSummaryReportsWholeYardsWhileJsonKeepsPrecision()
    {
        ExhibitionBoxScore box = Box();
        box = box with
        {
            Home = box.Home with { TotalYards = 450.4f, NetPassingYards = -130.6f },
            Players = box.Players.SetItem(0, box.Players[0] with { PassingYards = 275.5f })
        };
        TeamDefinition home = Team("home", "Gridiron", "Home", "HOM", new PlayerId(1), "A. Rivera", 12);
        TeamDefinition away = Team("away", "Gridiron", "Away", "AWY", new PlayerId(1), "M. Chen", 7);

        string text = GameReportExporter.FormatSummaryText(box, Snapshot(), home, away);

        Assert.Contains("450", text, StringComparison.Ordinal);
        Assert.Contains("-131", text, StringComparison.Ordinal);
        Assert.Contains("276 yds", text, StringComparison.Ordinal);
        Assert.DoesNotContain("450.4", text, StringComparison.Ordinal);
        Assert.DoesNotContain("275.5", text, StringComparison.Ordinal);

        using JsonDocument document = JsonDocument.Parse(GameReportExporter.ExportJson(box, Snapshot(), home, away));
        Assert.Equal(450.4f, document.RootElement.GetProperty("teams").GetProperty("home").GetProperty("stats")
            .GetProperty("totalYards").GetSingle());
    }

    [Fact]
    public void EmptyReportIsStillWellFormed()
    {
        var empty = new ExhibitionBoxScore(Match,
            new ScoreState(0, 0, [0, 0, 0, 0], [0, 0, 0, 0], 0, 0),
            new TeamGameStats(TeamSide.Home), new TeamGameStats(TeamSide.Away), [], [], []);

        string json = GameReportExporter.ExportJson(empty);
        using JsonDocument document = JsonDocument.Parse(json);
        Assert.Equal(0, document.RootElement.GetProperty("scoringPlays").GetArrayLength());
        string text = GameReportExporter.FormatSummaryText(empty);
        Assert.Contains("None.", text, StringComparison.Ordinal);
    }

    private static ExhibitionBoxScore Box()
    {
        ImmutableArray<PlayerGameStats> players =
        [
            new PlayerGameStats(TeamSide.Home, new PlayerId(1), PassAttempts: 34, PassCompletions: 22,
                PassingYards: 250, PassingTouchdowns: 2, InterceptionsThrown: 1, SacksTaken: 2,
                SackYardsLost: 10),
            new PlayerGameStats(TeamSide.Home, new PlayerId(2), RushAttempts: 20, RushingYards: 110,
                RushingTouchdowns: 1),
            new PlayerGameStats(TeamSide.Home, new PlayerId(3), Targets: 10, Receptions: 7,
                ReceivingYards: 120, ReceivingTouchdowns: 1),
            new PlayerGameStats(TeamSide.Home, new PlayerId(14), Tackles: 8, TacklesForLoss: 2, Sacks: 1.5f,
                PassDeflections: 1, Interceptions: 1, ForcedFumbles: 1, FumbleRecoveries: 1),
            new PlayerGameStats(TeamSide.Away, new PlayerId(1), PassAttempts: 30, PassCompletions: 18,
                PassingYards: 190, PassingTouchdowns: 1, InterceptionsThrown: 1, SacksTaken: 1,
                SackYardsLost: 4),
            new PlayerGameStats(TeamSide.Away, new PlayerId(2), RushAttempts: 18, RushingYards: 90,
                RushingTouchdowns: 1),
            new PlayerGameStats(TeamSide.Away, new PlayerId(3), Targets: 8, Receptions: 4, ReceivingYards: 70),
            new PlayerGameStats(TeamSide.Away, new PlayerId(15), Tackles: 6, TacklesForLoss: 1, Sacks: 1,
                Interceptions: 1)
        ];
        ImmutableArray<ScoringPlaySummary> scoring =
        [
            new ScoringPlaySummary(1, 1, 36600, TeamSide.Home, ScoringKind.Touchdown, 6, 6, 0, "Touchdown"),
            new ScoringPlaySummary(2, 1, 36000, TeamSide.Home, ScoringKind.ExtraPoint, 1, 7, 0, "Good"),
            new ScoringPlaySummary(3, 2, 30000, TeamSide.Home, ScoringKind.FieldGoal, 3, 10, 0, "Good"),
            new ScoringPlaySummary(4, 2, 3000, TeamSide.Away, ScoringKind.Touchdown, 6, 10, 6, "Touchdown"),
            new ScoringPlaySummary(5, 2, 2400, TeamSide.Away, ScoringKind.ExtraPoint, 1, 10, 7, "Good")
        ];
        ImmutableArray<DriveSummary> drives =
        [
            new DriveSummary(1, TeamSide.Home, 1, 36000, 25, 8, 75, 240 * 60, PlayOutcomeKind.Touchdown, 6),
            new DriveSummary(2, TeamSide.Home, 2, 30000, 40, 6, 45, 180 * 60, PlayOutcomeKind.Kick, 3)
        ];
        return new ExhibitionBoxScore(Match, Score(10, 7),
            new TeamGameStats(TeamSide.Home, FirstDowns: 22, ThirdDownAttempts: 12, ThirdDownConversions: 6,
                FourthDownAttempts: 2, FourthDownConversions: 1, TotalYards: 380, NetPassingYards: 260,
                RushingYards: 120, Turnovers: 1, Penalties: 6, PenaltyYards: 45,
                TimeOfPossessionTicks: 1900 * 60, Plays: 64, PassAttempts: 34, PassCompletions: 22,
                RushAttempts: 20, InterceptionsThrown: 1, FumblesLost: 0, Sacks: 2, FieldGoalAttempts: 2,
                FieldGoalsMade: 2, ExtraPointAttempts: 2, ExtraPointsMade: 2, Punts: 2, PuntYards: 90,
                ReturnYards: 40),
            new TeamGameStats(TeamSide.Away, FirstDowns: 18, ThirdDownAttempts: 10, ThirdDownConversions: 4,
                FourthDownAttempts: 1, FourthDownConversions: 0, TotalYards: 290, NetPassingYards: 186,
                RushingYards: 104, Turnovers: 1, Penalties: 4, PenaltyYards: 30,
                TimeOfPossessionTicks: 1500 * 60, Plays: 58, PassAttempts: 30, PassCompletions: 18,
                RushAttempts: 18, InterceptionsThrown: 1, FumblesLost: 0, Sacks: 1, FieldGoalAttempts: 1,
                FieldGoalsMade: 0, ExtraPointAttempts: 1, ExtraPointsMade: 1, Punts: 3, PuntYards: 120,
                ReturnYards: 20),
            players, scoring, drives);
    }

    private static ExhibitionSnapshot Snapshot() => new(
        Match, new SimulationTick(12345), ExhibitionPhase.Final, Config(), TeamSide.Home, null, Score(10, 7),
        new GameClockState(4, false, 0, 0, false, false, 900 * 60), default, Down(), null, null, null, [], null,
        64, 10, TeamSide.Home, false, "hash");

    private static ExhibitionConfig Config() =>
        new("home", "away", ControlMode.Ai, ControlMode.Ai, RulesetCatalog.Pro2025, Seed: 1,
            QuarterLengthSeconds: 900, OvertimeEnabled: false);

    private static DownDistanceState Down() =>
        new(1, 10, 25, 35, false, 1, false, false);

    private static ScoreState Score(int home, int away) =>
        new(home, away, [7, 3, 0, 0], [0, 7, 0, 0], 2, 2);

    private static TeamDefinition Team(string id, string city, string name, string abbreviation,
        PlayerId player, string playerName, int jersey) => new(
        id, 1, city, name, abbreviation, "#112233", "#445566", "#778899", $"teams/{id}.png",
        new CoachingTendencies(),
        [
            new RosterPlayerDefinition(player, playerName, jersey, PositionRole.Quarterback, "pocket-passer",
                new PlayerPhysicalProperties(100, 6, 7, 5, 6, 7), new ContactAttributes(),
                new CatchAttributes(), new QuarterbackAttributes(), new PlayerIntelligenceProfile(), 1)
        ]);
}

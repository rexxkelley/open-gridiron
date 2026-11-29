// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Stats;

/// <summary>Stable JSON and human-readable text projections of one exhibition box score.</summary>
public static class GameReportExporter
{
    public const int SchemaVersion = 1;

    private const int NameWidth = 28;
    private const int ValueWidth = 9;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>Serializes a box score and optional live snapshot with schema version 1 and stable field order.</summary>
    public static string ExportJson(ExhibitionBoxScore boxScore, ExhibitionSnapshot? snapshot = null,
        TeamDefinition? home = null, TeamDefinition? away = null)
    {
        ArgumentNullException.ThrowIfNull(boxScore);
        var document = new ReportDocument(
            SchemaVersion,
            boxScore.MatchId.Value,
            Status(snapshot),
            Score(boxScore.Score),
            new ReportTeams(
                TeamReport(TeamSide.Home, boxScore.Home, home, snapshot, boxScore),
                TeamReport(TeamSide.Away, boxScore.Away, away, snapshot, boxScore)),
            [.. boxScore.ScoringPlays.Select(static play => new ReportScoringPlay(play.PlayNumber,
                play.Quarter, play.RemainingTicks, play.Team, play.Kind, play.Points, play.HomeScore,
                play.AwayScore, play.Description))],
            [.. boxScore.Drives.Select(static drive => new ReportDrive(drive.DriveNumber, drive.Team,
                drive.StartQuarter, drive.StartRemainingTicks, drive.StartYardLine, drive.Plays, drive.Yards,
                drive.TimeOfPossessionTicks, drive.Result, drive.Points))]);
        return JsonSerializer.Serialize(document, SerializerOptions);
    }

    /// <summary>Produces a deterministic, postgame-style summary for the command line or a presentation panel.</summary>
    public static string FormatSummaryText(ExhibitionBoxScore boxScore, ExhibitionSnapshot? snapshot = null,
        TeamDefinition? home = null, TeamDefinition? away = null)
    {
        ArgumentNullException.ThrowIfNull(boxScore);
        var text = new StringBuilder();
        string homeName = TeamName(home, TeamSide.Home);
        string awayName = TeamName(away, TeamSide.Away);
        string homeAbbreviation = Abbreviation(home, TeamSide.Home);
        string awayAbbreviation = Abbreviation(away, TeamSide.Away);

        Line(text, "OpenGridiron Exhibition Box Score");
        Line(text, snapshot is null
            ? $"Match {boxScore.MatchId.Value}"
            : $"Match {boxScore.MatchId.Value} - {snapshot.Phase}");
        Line(text, FormattableString.Invariant($"{awayName} {boxScore.Score.AwayScore} at {homeName} {boxScore.Score.HomeScore}"));
        Line(text);

        ScoreByQuarter(text, boxScore.Score, homeAbbreviation, awayAbbreviation);
        Line(text);
        TeamComparison(text, boxScore, homeAbbreviation, awayAbbreviation);
        Line(text);
        Leaders(text, boxScore, home, away);
        Line(text);
        ScoringSummary(text, boxScore, home, away);
        Line(text);
        DriveSummary(text, boxScore, home, away);
        return text.ToString().TrimEnd();
    }

    private static ReportStatus? Status(ExhibitionSnapshot? snapshot) => snapshot is null
        ? null
        : new ReportStatus(snapshot.Phase, snapshot.GameTick.Value, snapshot.GameClock.Quarter,
            snapshot.GameClock.IsOvertime, snapshot.GameClock.RemainingTicks, snapshot.Possession,
            snapshot.Winner, snapshot.IsTie);

    private static ReportScore Score(ScoreState score) => new(score.HomeScore, score.AwayScore,
        Quarters(score.HomeQuarterScores), Quarters(score.AwayQuarterScores), score.HomeTimeouts,
        score.AwayTimeouts);

    private static int[] Quarters(ImmutableArray<int> scores) => scores.IsDefault ? [] : [.. scores];

    private static ReportTeam TeamReport(TeamSide side, TeamGameStats stats, TeamDefinition? definition,
        ExhibitionSnapshot? snapshot, ExhibitionBoxScore boxScore)
    {
        string id = definition?.Id ??
            (side == TeamSide.Home ? snapshot?.Config.HomeTeamId : snapshot?.Config.AwayTeamId) ??
            (side == TeamSide.Home ? "home" : "away");
        Dictionary<int, RosterPlayerDefinition> roster = Roster(definition);
        int[] quarterScores = Quarters(side == TeamSide.Home
            ? boxScore.Score.HomeQuarterScores
            : boxScore.Score.AwayQuarterScores);
        return new ReportTeam(
            id,
            definition?.City,
            definition?.Name,
            definition?.Abbreviation ?? (side == TeamSide.Home ? "HOME" : "AWAY"),
            side,
            side == TeamSide.Home ? boxScore.Score.HomeScore : boxScore.Score.AwayScore,
            quarterScores,
            stats,
            [.. boxScore.Players
                .Where(player => player.Team == side)
                .Select(player => CreatePlayerReport(player, roster))]);
    }

    private static ReportPlayer CreatePlayerReport(PlayerGameStats player,
        Dictionary<int, RosterPlayerDefinition> roster)
    {
        roster.TryGetValue(player.Player.Value, out RosterPlayerDefinition? definition);
        return new ReportPlayer(player.Player.Value, definition?.Name, definition?.JerseyNumber,
            definition?.PrimaryRole.ToString(), player.Team, player);
    }

    private static Dictionary<int, RosterPlayerDefinition> Roster(TeamDefinition? definition)
    {
        if (definition is null || definition.Roster.IsDefaultOrEmpty)
        {
            return [];
        }

        var roster = new Dictionary<int, RosterPlayerDefinition>();
        foreach (RosterPlayerDefinition player in definition.Roster)
        {
            roster.TryAdd(player.PlayerId.Value, player);
        }

        return roster;
    }

    private static void ScoreByQuarter(StringBuilder text, ScoreState score, string home, string away)
    {
        Line(text, "Score by quarter");
        int[] homeQuarters = Quarters(score.HomeQuarterScores);
        int[] awayQuarters = Quarters(score.AwayQuarterScores);
        int quarters = Math.Max(4, Math.Max(homeQuarters.Length, awayQuarters.Length));
        var header = new StringBuilder("Team");
        header.Append(' ', Math.Max(1, NameWidth - 4));
        for (int quarter = 1; quarter <= quarters; quarter++)
        {
            header.Append(quarter.ToString(CultureInfo.InvariantCulture).PadLeft(ValueWidth));
        }

        header.Append("Final".PadLeft(ValueWidth + 2));
        Line(text, header.ToString());
        Line(text, QuarterRow(home, homeQuarters, quarters, score.HomeScore));
        Line(text, QuarterRow(away, awayQuarters, quarters, score.AwayScore));
    }

    private static string QuarterRow(string team, int[] quarters, int count, int total)
    {
        var row = new StringBuilder(team);
        row.Append(' ', Math.Max(1, NameWidth - team.Length));
        for (int quarter = 0; quarter < count; quarter++)
        {
            int points = quarter < quarters.Length ? quarters[quarter] : 0;
            row.Append(points.ToString(CultureInfo.InvariantCulture).PadLeft(ValueWidth));
        }

        row.Append(total.ToString(CultureInfo.InvariantCulture).PadLeft(ValueWidth + 2));
        return row.ToString();
    }

    private static void TeamComparison(StringBuilder text, ExhibitionBoxScore boxScore, string home, string away)
    {
        TeamGameStats homeStats = boxScore.Home;
        TeamGameStats awayStats = boxScore.Away;
        Line(text, "Team statistics");
        var header = new StringBuilder();
        header.Append(' ', NameWidth);
        header.Append(home.PadLeft(ValueWidth));
        header.Append(away.PadLeft(ValueWidth));
        Line(text, header.ToString());
        Row(text, "First downs", homeStats.FirstDowns, awayStats.FirstDowns);
        Row(text, "Total yards", homeStats.TotalYards, awayStats.TotalYards);
        Row(text, "Net passing yards", homeStats.NetPassingYards, awayStats.NetPassingYards);
        Row(text, "Rushing yards", homeStats.RushingYards, awayStats.RushingYards);
        Row(text, "Turnovers", homeStats.Turnovers, awayStats.Turnovers);
        Row(text, "Penalties-yards", $"{homeStats.Penalties}-{homeStats.PenaltyYards.ToString("0", CultureInfo.InvariantCulture)}",
            $"{awayStats.Penalties}-{awayStats.PenaltyYards.ToString("0", CultureInfo.InvariantCulture)}");
        Row(text, "Third down", $"{homeStats.ThirdDownConversions}/{homeStats.ThirdDownAttempts}",
            $"{awayStats.ThirdDownConversions}/{awayStats.ThirdDownAttempts}");
        Row(text, "Fourth down", $"{homeStats.FourthDownConversions}/{homeStats.FourthDownAttempts}",
            $"{awayStats.FourthDownConversions}/{awayStats.FourthDownAttempts}");
        Row(text, "Time of possession", FormatTop(homeStats.TimeOfPossessionTicks),
            FormatTop(awayStats.TimeOfPossessionTicks));
        Row(text, "Plays", homeStats.Plays, awayStats.Plays);
    }

    private static void Leaders(StringBuilder text, ExhibitionBoxScore boxScore, TeamDefinition? home,
        TeamDefinition? away)
    {
        Dictionary<int, RosterPlayerDefinition> homeRoster = Roster(home);
        Dictionary<int, RosterPlayerDefinition> awayRoster = Roster(away);
        Line(text, "Top passers");
        bool any = false;
        foreach (PlayerGameStats player in boxScore.Players
            .Where(static player => player.PassAttempts > 0)
            .OrderByDescending(static player => player.PassingYards)
            .ThenBy(static player => player.Player.Value)
            .Take(3))
        {
            any = true;
            Line(text, $"  {PlayerLabel(player, homeRoster, awayRoster)}: " +
                $"{player.PassCompletions}/{player.PassAttempts}, " +
                $"{Yards(player.PassingYards)} yds, {player.PassingTouchdowns} TD, " +
                $"{player.InterceptionsThrown} INT");
        }

        if (!any)
        {
            Line(text, "  None.");
        }

        Line(text, "Top rushers");
        any = false;
        foreach (PlayerGameStats player in boxScore.Players
            .Where(static player => player.RushAttempts > 0)
            .OrderByDescending(static player => player.RushingYards)
            .ThenBy(static player => player.Player.Value)
            .Take(3))
        {
            any = true;
            Line(text, $"  {PlayerLabel(player, homeRoster, awayRoster)}: " +
                $"{player.RushAttempts} att, {Yards(player.RushingYards)} yds, " +
                $"{player.RushingTouchdowns} TD");
        }

        if (!any)
        {
            Line(text, "  None.");
        }

        Line(text, "Top receivers");
        any = false;
        foreach (PlayerGameStats player in boxScore.Players
            .Where(static player => player.Targets > 0 || player.Receptions > 0)
            .OrderByDescending(static player => player.ReceivingYards)
            .ThenBy(static player => player.Player.Value)
            .Take(3))
        {
            any = true;
            Line(text, $"  {PlayerLabel(player, homeRoster, awayRoster)}: " +
                $"{player.Receptions} rec, {Yards(player.ReceivingYards)} yds, " +
                $"{player.ReceivingTouchdowns} TD ({player.Targets} tgt)");
        }

        if (!any)
        {
            Line(text, "  None.");
        }

        Line(text, "Top defenders");
        any = false;
        foreach (PlayerGameStats player in boxScore.Players
            .Where(static player => player.Tackles > 0 || player.Sacks > 0 || player.Interceptions > 0 ||
                player.PassDeflections > 0 || player.ForcedFumbles > 0)
            .OrderByDescending(static player => player.Tackles)
            .ThenByDescending(static player => player.Sacks)
            .ThenByDescending(static player => player.Interceptions)
            .ThenBy(static player => player.Player.Value)
            .Take(4))
        {
            any = true;
            Line(text, $"  {PlayerLabel(player, homeRoster, awayRoster)}: " +
                $"{player.Tackles} tkl, {player.Sacks.ToString("0.#", CultureInfo.InvariantCulture)} sack, " +
                $"{player.TacklesForLoss} TFL, {player.PassDeflections} PD, " +
                $"{player.Interceptions} INT, {player.ForcedFumbles} FF, {player.FumbleRecoveries} FR");
        }

        if (!any)
        {
            Line(text, "  None.");
        }
    }

    private static void ScoringSummary(StringBuilder text, ExhibitionBoxScore boxScore, TeamDefinition? home,
        TeamDefinition? away)
    {
        Line(text, "Scoring summary");
        if (boxScore.ScoringPlays.IsDefaultOrEmpty)
        {
            Line(text, "  None.");
            return;
        }

        string homeAbbreviation = Abbreviation(home, TeamSide.Home);
        string awayAbbreviation = Abbreviation(away, TeamSide.Away);
        foreach (ScoringPlaySummary play in boxScore.ScoringPlays)
        {
            string team = play.Team == TeamSide.Home ? homeAbbreviation : awayAbbreviation;
            Line(text, $"  Q{play.Quarter} {FormatClock(play.RemainingTicks)}  {team,-4} " +
                $"{play.Kind,-16} {play.Points,2}  ({play.HomeScore}-{play.AwayScore})  {play.Description}");
        }
    }

    private static void DriveSummary(StringBuilder text, ExhibitionBoxScore boxScore, TeamDefinition? home,
        TeamDefinition? away)
    {
        Line(text, "Drive summary");
        if (boxScore.Drives.IsDefaultOrEmpty)
        {
            Line(text, "  None.");
            return;
        }

        string homeAbbreviation = Abbreviation(home, TeamSide.Home);
        string awayAbbreviation = Abbreviation(away, TeamSide.Away);
        foreach (DriveSummary drive in boxScore.Drives)
        {
            string team = drive.Team == TeamSide.Home ? homeAbbreviation : awayAbbreviation;
            string plays = drive.Plays == 1 ? "play" : "plays";
            Line(text, $"  {drive.DriveNumber,2}. {team,-4} Q{drive.StartQuarter} " +
                $"{FormatClock(drive.StartRemainingTicks)} from own {Yards(drive.StartYardLine)} | " +
                $"{drive.Plays} {plays}, {Yards(drive.Yards)} yds, {FormatTop(drive.TimeOfPossessionTicks)} | " +
                $"{drive.Result}, {drive.Points} pts");
        }
    }

    private static void Row(StringBuilder text, string label, int home, int away) =>
        Row(text, label, home.ToString(CultureInfo.InvariantCulture), away.ToString(CultureInfo.InvariantCulture));

    private static void Row(StringBuilder text, string label, float home, float away) =>
        Row(text, label, Yards(home), Yards(away));

    private static void Row(StringBuilder text, string label, string home, string away)
    {
        var row = new StringBuilder(label);
        row.Append(' ', Math.Max(1, NameWidth - label.Length));
        row.Append(home.PadLeft(ValueWidth));
        row.Append(away.PadLeft(ValueWidth));
        Line(text, row.ToString());
    }

    private static string PlayerLabel(PlayerGameStats player, Dictionary<int, RosterPlayerDefinition> home,
        Dictionary<int, RosterPlayerDefinition> away)
    {
        Dictionary<int, RosterPlayerDefinition> roster = player.Team == TeamSide.Home ? home : away;
        string team = player.Team == TeamSide.Home ? "HOME" : "AWAY";
        if (roster.TryGetValue(player.Player.Value, out RosterPlayerDefinition? definition))
        {
            return $"#{definition.JerseyNumber} {definition.Name} ({team})";
        }

        return $"Player {player.Player.Value} ({team})";
    }

    private static string TeamName(TeamDefinition? definition, TeamSide side) =>
        definition is null
            ? side == TeamSide.Home ? "Home" : "Away"
            : string.IsNullOrWhiteSpace(definition.City) ? definition.Name : $"{definition.City} {definition.Name}";

    private static string Abbreviation(TeamDefinition? definition, TeamSide side) =>
        definition?.Abbreviation ?? (side == TeamSide.Home ? "HOME" : "AWAY");

    // Box scores report whole yards; the recorder keeps fractional yards internally (and in the JSON export).
    private static string Yards(float yards) =>
        MathF.Round(yards, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    private static string FormatClock(int ticks)
    {
        int seconds = Math.Max(0, ticks) / 60;
        return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
    }

    private static string FormatTop(long ticks)
    {
        long seconds = Math.Max(0, ticks) / 60;
        return string.Create(CultureInfo.InvariantCulture, $"{seconds / 60}:{seconds % 60:00}");
    }

    private static void Line(StringBuilder text, string value = "") => text.AppendLine(value);

    private sealed record ReportDocument(
        int SchemaVersion,
        int MatchId,
        ReportStatus? Status,
        ReportScore Score,
        ReportTeams Teams,
        IReadOnlyList<ReportScoringPlay> ScoringPlays,
        IReadOnlyList<ReportDrive> Drives);

    private sealed record ReportTeams(ReportTeam Home, ReportTeam Away);

    private sealed record ReportStatus(
        ExhibitionPhase Phase,
        long GameTick,
        int Quarter,
        bool IsOvertime,
        int RemainingTicks,
        TeamSide Possession,
        TeamSide? Winner,
        bool IsTie);

    private sealed record ReportScore(
        int Home,
        int Away,
        int[] HomeQuarterScores,
        int[] AwayQuarterScores,
        int HomeTimeouts,
        int AwayTimeouts);

    private sealed record ReportTeam(
        string Id,
        string? City,
        string? Name,
        string Abbreviation,
        TeamSide Side,
        int Score,
        int[] QuarterScores,
        TeamGameStats Stats,
        IReadOnlyList<ReportPlayer> Players);

    private sealed record ReportPlayer(
        int PlayerId,
        string? Name,
        int? JerseyNumber,
        string? Position,
        TeamSide Team,
        PlayerGameStats Stats);

    private sealed record ReportScoringPlay(
        int PlayNumber,
        int Quarter,
        int RemainingTicks,
        TeamSide Team,
        ScoringKind Kind,
        int Points,
        int HomeScore,
        int AwayScore,
        string Description);

    private sealed record ReportDrive(
        int DriveNumber,
        TeamSide Team,
        int StartQuarter,
        int StartRemainingTicks,
        float StartYardLine,
        int Plays,
        float Yards,
        long TimeOfPossessionTicks,
        PlayOutcomeKind Result,
        int Points);
}

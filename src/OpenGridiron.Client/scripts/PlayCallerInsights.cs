// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using System.Globalization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Stats;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>Read-only data the caller needs from committed match stats; supplied once by the controller.</summary>
public interface IPlayCallerInsightSource
{
    ExecutedPlayCall? GetLastExecutedCall();

    ImmutableArray<PlayCallUsage> GetPlayCallUsage(TeamSide team, bool offense);
}

/// <summary>Adapts the authoritative stats recorder to <see cref="IPlayCallerInsightSource"/>.</summary>
public sealed class StatsRecorderInsightSource(ExhibitionStatsRecorder stats) : IPlayCallerInsightSource
{
    private readonly ExhibitionStatsRecorder _stats = stats ?? throw new ArgumentNullException(nameof(stats));

    public ExecutedPlayCall? GetLastExecutedCall() => _stats.GetLastExecutedCall();

    public ImmutableArray<PlayCallUsage> GetPlayCallUsage(TeamSide team, bool offense) =>
        _stats.GetPlayCallUsage(team, offense);
}

/// <summary>Aggregate usage of one formation group for one team and side.</summary>
public sealed record FormationUsage(
    string FormationGroup, int PlaysInBook, int Calls, int OfficialPlays, float TotalYards, float ShareOfCalls)
{
    public float AverageYards => OfficialPlays > 0 ? TotalYards / OfficialPlays : 0f;
}

/// <summary>One side of the previous down, resolved for display.</summary>
public sealed record ExecutedSideView(string Title, string Detail, PlayDiagramModel Diagram);

/// <summary>The previous down's two executed calls and the official result.</summary>
public sealed record PreviousMatchupView(string Header, string Result, ExecutedSideView Offense, ExecutedSideView Defense);

/// <summary>
/// Pure formatting for the caller's usage, personnel, key-player and previous-matchup information. All inputs
/// are committed, public projections; nothing here can read the opponent's live call.
/// </summary>
public static class PlayCallerInsights
{
    /// <summary>Number of plays in <paramref name="playbook"/> that classify into <paramref name="formationGroup"/>.</summary>
    public static int CountPlaysInFormation(
        IReadOnlyDictionary<string, PlayDefinition> playbook, bool isOffense, string formationGroup)
    {
        ArgumentNullException.ThrowIfNull(playbook);
        if (string.Equals(formationGroup, PlayCallerCatalog.AllFilter, StringComparison.Ordinal))
        {
            return playbook.Count;
        }

        return playbook.Values.Count(play =>
            string.Equals(PlayCallerCatalog.Classify(play, isOffense).FormationGroup, formationGroup, StringComparison.Ordinal));
    }

    /// <summary>Sums per-call usage into formation groups, in the playbook's formation order.</summary>
    public static IReadOnlyList<FormationUsage> SummarizeFormations(
        IReadOnlyDictionary<string, PlayDefinition> playbook, bool isOffense, IEnumerable<PlayCallUsage> usage)
    {
        ArgumentNullException.ThrowIfNull(playbook);
        ArgumentNullException.ThrowIfNull(usage);
        Dictionary<string, PlayCallUsage> byId = usage.ToDictionary(static u => u.PlayId, StringComparer.Ordinal);
        var result = new List<FormationUsage>();
        foreach (string group in PlayCallerCatalog.GetSubFilters(isOffense, PlayCallerCategory.Formation, playbook, false))
        {
            if (string.Equals(group, PlayCallerCatalog.AllFilter, StringComparison.Ordinal))
            {
                continue;
            }

            int plays = 0;
            int calls = 0;
            int official = 0;
            float yards = 0f;
            foreach (PlayDefinition play in playbook.Values.OrderBy(static p => p.Id, StringComparer.Ordinal))
            {
                if (!string.Equals(PlayCallerCatalog.Classify(play, isOffense).FormationGroup, group, StringComparison.Ordinal))
                {
                    continue;
                }

                plays++;
                if (byId.TryGetValue(play.Id, out PlayCallUsage? u))
                {
                    calls += u.Calls;
                    official += u.OfficialPlays;
                    yards += u.TotalYards;
                }
            }

            result.Add(new FormationUsage(group, plays, calls, official, yards, 0f));
        }

        int totalCalls = result.Sum(static f => f.Calls);
        return totalCalls == 0
            ? result
            : [.. result.Select(f => f with { ShareOfCalls = (float)f.Calls / totalCalls })];
    }

    /// <summary>Filter pill text: the formation group with its play count (the "All" pill is unchanged).</summary>
    public static string FormationPillLabel(string formationGroup, int playsInBook) =>
        string.Equals(formationGroup, PlayCallerCatalog.AllFilter, StringComparison.Ordinal)
            ? formationGroup
            : string.Create(CultureInfo.InvariantCulture, $"{formationGroup} ({playsInBook})");

    /// <summary>One line describing how this call has been used, with official yards per play.</summary>
    public static string FormatCallUsage(PlayCallUsage? usage, bool isOffense)
    {
        if (usage is null || usage.Calls == 0)
        {
            return "Not called yet this game";
        }

        string times = usage.Calls == 1 ? "1 call" : string.Create(CultureInfo.InvariantCulture, $"{usage.Calls} calls");
        string avg = usage.OfficialPlays > 0
            ? string.Create(CultureInfo.InvariantCulture,
                $"{usage.AverageYards:0.0} yds/play {(isOffense ? "gained" : "allowed")}")
            : "no official snaps";
        string noPlays = usage.NoPlays > 0
            ? string.Create(CultureInfo.InvariantCulture, $" · {usage.NoPlays} nullified")
            : string.Empty;
        return $"{times} · {avg}{noPlays}";
    }

    /// <summary>One line describing the focused play's formation usage.</summary>
    public static string FormatFormationUsage(FormationUsage? formation, bool isOffense)
    {
        if (formation is null)
        {
            return string.Empty;
        }

        string avg = formation.OfficialPlays > 0
            ? string.Create(CultureInfo.InvariantCulture,
                $" · {formation.AverageYards:0.0} yds/play {(isOffense ? "gained" : "allowed")}")
            : string.Empty;
        return string.Create(CultureInfo.InvariantCulture,
            $"{formation.FormationGroup}: {formation.PlaysInBook} {(formation.PlaysInBook == 1 ? "play" : "plays")} in book · {formation.Calls} called ({formation.ShareOfCalls * 100f:0}% of calls){avg}");
    }

    /// <summary>Defensive pre-call line built only from <see cref="DefensiveCallPublicInfo"/>.</summary>
    public static string FormatDefensivePublicInfo(DefensiveCallPublicInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        string personnel = info.Personnel is { } p
            ? string.Create(CultureInfo.InvariantCulture,
                $"{p.Code} PERSONNEL · {p.RunningBacks} RB · {p.TightEnds} TE · {p.Receivers} WR")
            : string.Empty;
        return info.Context switch
        {
            DefensiveCallContext.Kickoff => "OPPONENT: KICKOFF RETURN UNIT",
            DefensiveCallContext.TryAttempt => personnel.Length > 0
                ? $"OPPONENT: TRY ATTEMPT · {personnel}"
                : "OPPONENT: TRY ATTEMPT · UNIT IN HUDDLE",
            DefensiveCallContext.PersonnelOnField => $"OPPONENT ON FIELD: {personnel}",
            _ => "OPPONENT: OFFENSE IN HUDDLE · PERSONNEL NOT YET SHOWN"
        };
    }

    /// <summary>Key players for the previewed lineup, for example "QB #7 96% · RB #22 81% (Tired)".</summary>
    public static string FormatKeyPlayers(IReadOnlyList<KeyPlayerCondition> players)
    {
        ArgumentNullException.ThrowIfNull(players);
        if (players.Count == 0)
        {
            return string.Empty;
        }

        return "Key: " + string.Join(" · ", players.Select(static p =>
        {
            int pct = Math.Clamp((int)MathF.Round(p.Stamina * 100f), 0, 100);
            string flag = p.Unavailable ? " OUT"
                : p.Band is PlayerConditionBand.Fresh or PlayerConditionBand.Active ? string.Empty
                : string.Create(CultureInfo.InvariantCulture, $" ({p.Band})");
            return string.Create(CultureInfo.InvariantCulture,
                $"{RoleAbbreviation(p.Role)} #{p.Player.JerseyNumber} {pct}%{flag}");
        }));
    }

    /// <summary>
    /// Resolves the previous down for display. Plays come from the authoritative executed IDs, so an audible
    /// shows the play that actually ran. Kicks show the kicking unit on both sides.
    /// </summary>
    public static PreviousMatchupView? BuildPreviousMatchup(
        ExecutedPlayCall? call,
        IReadOnlyDictionary<string, PlayDefinition> offenseBook,
        IReadOnlyDictionary<string, PlayDefinition> defenseBook,
        TeamDefinition home,
        TeamDefinition away)
    {
        ArgumentNullException.ThrowIfNull(offenseBook);
        ArgumentNullException.ThrowIfNull(defenseBook);
        ArgumentNullException.ThrowIfNull(home);
        ArgumentNullException.ThrowIfNull(away);
        if (call is null)
        {
            return null;
        }

        TeamDefinition offenseTeam = call.Offense == TeamSide.Home ? home : away;
        TeamDefinition defenseTeam = call.Offense == TeamSide.Home ? away : home;
        string header = string.Create(CultureInfo.InvariantCulture,
            $"LAST PLAY · {offenseTeam.Abbreviation} {FormatSituation(call.StartingSituation)}");
        string summary = Humanize(call.Summary);
        string result = call.NoPlay
            ? "NO PLAY (penalty) · " + summary
            : call.OfficialScrimmagePlay
                ? string.Create(CultureInfo.InvariantCulture, $"{call.OffensiveYards:+0;-0;0} yds · {summary}")
                : summary;

        if (call.Kick is { } kick)
        {
            string kickName = KickName(kick);
            PlayDiagramModel diagram = PlayDiagramModel.BuildSpecialTeams(kick);
            return new PreviousMatchupView(header, result,
                new ExecutedSideView($"{offenseTeam.Abbreviation} {kickName}", "Special teams", diagram),
                new ExecutedSideView($"{defenseTeam.Abbreviation} {kickName} Return", "Special teams", diagram));
        }

        return new PreviousMatchupView(header, result,
            ResolveSide(offenseTeam, call.OffensePlayId, offenseBook, isOffense: true),
            ResolveSide(defenseTeam, call.DefensePlayId, defenseBook, isOffense: false));
    }

    private static ExecutedSideView ResolveSide(
        TeamDefinition team, string? playId, IReadOnlyDictionary<string, PlayDefinition> book, bool isOffense)
    {
        if (playId is not null && book.TryGetValue(playId, out PlayDefinition? play))
        {
            PlayMetadata meta = PlayCallerCatalog.Classify(play, isOffense);
            return new ExecutedSideView($"{team.Abbreviation} {meta.DisplayName}",
                $"{meta.FormationLabel} · {meta.ConceptBadge}", PlayDiagramModel.Build(play, isOffense));
        }

        return new ExecutedSideView($"{team.Abbreviation} —", "Call unavailable",
            PlayDiagramModel.BuildSpecialTeams(KickKind.FieldGoal));
    }

    /// <summary>Spaces out compact ruling tokens such as "Touchback35" so they read as words.</summary>
    internal static string Humanize(string summary)
    {
        if (string.IsNullOrEmpty(summary) || summary.Contains(' ', StringComparison.Ordinal))
        {
            return summary;
        }

        var text = new System.Text.StringBuilder(summary.Length + 8);
        for (int i = 0; i < summary.Length; i++)
        {
            char c = summary[i];
            if (i > 0 && (char.IsUpper(c) || char.IsDigit(c) && !char.IsDigit(summary[i - 1])))
            {
                text.Append(' ');
            }

            text.Append(c);
        }

        return text.ToString();
    }

    private static string FormatSituation(DownDistanceState down)
    {
        if (down.IsKickoff)
        {
            return "KICKOFF";
        }

        if (down.IsTryAttempt)
        {
            return "TRY";
        }

        string ordinal = down.Down switch { 1 => "1ST", 2 => "2ND", 3 => "3RD", _ => "4TH" };
        return string.Create(CultureInfo.InvariantCulture, $"{ordinal} & {Math.Max(1, (int)MathF.Round(down.YardsToGain))}");
    }

    private static string KickName(KickKind kind) => kind switch
    {
        KickKind.Kickoff => "Kickoff",
        KickKind.OnsideKick => "Onside Kick",
        KickKind.Punt => "Punt",
        KickKind.FieldGoal => "Field Goal",
        KickKind.ExtraPoint => "Extra Point",
        _ => kind.ToString()
    };

    internal static string RoleAbbreviation(PositionRole role) => role switch
    {
        PositionRole.Quarterback => "QB",
        PositionRole.RunningBack => "RB",
        PositionRole.Fullback => "FB",
        PositionRole.Receiver => "WR",
        PositionRole.TightEnd => "TE",
        PositionRole.Center => "C",
        PositionRole.Guard => "G",
        PositionRole.Tackle => "T",
        PositionRole.End => "DE",
        PositionRole.DefensiveTackle => "DT",
        PositionRole.Linebacker => "LB",
        PositionRole.Cornerback => "CB",
        PositionRole.Safety => "S",
        _ => role.ToString()
    };
}

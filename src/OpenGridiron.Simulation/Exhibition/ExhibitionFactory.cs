// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Intelligence.Coverage;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Stats;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Simulation.Exhibition;

/// <summary>Complete wired exhibition session combining match authority, team identities, and live statistics.</summary>
public sealed record ExhibitionSessionBundle(
    ExhibitionMatch Match,
    ExhibitionStatsRecorder Stats,
    TeamDefinition HomeTeam,
    TeamDefinition AwayTeam) : IDisposable
{
    public void Dispose() => Match.Dispose();
}

/// <summary>
/// Authoritative builder that assembles a complete exhibition match from checked-in fictional teams,
/// playbooks, progression/clock policy, ballistic kicking resolver, fatigue/depth charts, and event-driven statistics.
/// </summary>
public static class ExhibitionFactory
{
    private static readonly HashSet<string> KickFormationIds = new(StringComparer.Ordinal)
    {
        "kickoff-dynamic",
        "kickoff-return",
        "punt-standard",
        "punt-return",
        "field-goal",
        "field-goal-block",
        "field-goal-safe"
    };

    public static ExhibitionSessionBundle Create(
        ExhibitionConfig config,
        ISituationalAiCoach? coach = null,
        string? contentBaseDirectory = null,
        MatchId? matchId = null,
        bool useSituationalCoach = true,
        IGameProgression? progression = null,
        bool includeCoverageV2 = false)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();

        string baseDir = contentBaseDirectory is { Length: > 0 }
            ? Path.GetFullPath(contentBaseDirectory)
            : FindDefaultContentBaseDirectory();
        string teamsDir = Path.Combine(baseDir, "teams");
        string playsDir = Path.Combine(baseDir, "plays");

        TeamCatalog catalog = TeamCatalog.LoadDirectory(teamsDir);
        TeamDefinition homeTeam = catalog.Get(config.HomeTeamId);
        TeamDefinition awayTeam = catalog.Get(config.AwayTeamId);

        (ImmutableArray<PlayDefinition> offense, ImmutableArray<PlayDefinition> defense) =
            LoadScrimmagePlaybooks(playsDir);

        KickerAttributes homeKicker = DepthChartResolver.SelectKickerPlayer(homeTeam).Kicker!;
        KickerAttributes awayKicker = DepthChartResolver.SelectKickerPlayer(awayTeam).Kicker!;
        KickerAttributes homePunter = DepthChartResolver.SelectPunterPlayer(homeTeam).Kicker!;
        KickerAttributes awayPunter = DepthChartResolver.SelectPunterPlayer(awayTeam).Kicker!;

        progression ??= new ExhibitionGameProgression(config.Ruleset, ExhibitionMatch.TickRateHz);
        ImmutableArray<PlayDefinition> specialPlays = SpecialTeamsPlaybooks.Load(playsDir);
        PlayDefinition placeKickBlock = specialPlays.Single(static play => play.Id == "field-goal-block");
        PlayDefinition placeKickSafe = specialPlays.Single(static play => play.Id == "field-goal-safe");
        var specialTeams = new SpecialTeamsResolver(
            config.Ruleset,
            team => team == TeamSide.Home ? homeKicker : awayKicker,
            team => team == TeamSide.Home ? homePunter : awayPunter,
            placeKickBlock,
            placeKickSafe);
        var stats = new ExhibitionStatsRecorder();

        ISituationalAiCoach? effectiveCoach = coach;
        if (effectiveCoach is null && useSituationalCoach)
        {
            var teamsMap = new Dictionary<TeamSide, TeamDefinition>
            {
                [TeamSide.Home] = homeTeam,
                [TeamSide.Away] = awayTeam
            };
            var offenseMap = offense.ToDictionary(static p => p.Id, StringComparer.Ordinal);
            var defenseMap = defense.ToDictionary(static p => p.Id, StringComparer.Ordinal);
            effectiveCoach = new SituationalCoach(teamsMap, offenseMap, defenseMap, new OpponentAdaptationTracker());
        }

        var match = new ExhibitionMatch(
            config,
            offense,
            includeCoverageV2 ? AddCoverageCalls(defense) : defense,
            matchId: matchId,
            progression: progression,
            specialTeams: specialTeams,
            coach: effectiveCoach,
            stats: stats,
            homeTeam: homeTeam,
            awayTeam: awayTeam,
            kickDefense: specialPlays.Where(static play =>
                play.Id is "field-goal-block" or "field-goal-safe"));

        return new ExhibitionSessionBundle(match, stats, homeTeam, awayTeam);
    }

    public static (ImmutableArray<PlayDefinition> Offense, ImmutableArray<PlayDefinition> Defense) LoadScrimmagePlaybooks(
        string playsDirectory, bool includeCoverageV2 = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playsDirectory);
        var offense = ImmutableArray.CreateBuilder<PlayDefinition>();
        var defense = ImmutableArray.CreateBuilder<PlayDefinition>();

        foreach (string path in Directory.GetFiles(playsDirectory, "*.offense.json").OrderBy(static p => p, StringComparer.Ordinal))
        {
            PlayDefinition play = PlaybookLoader.LoadOffenseFile(path);
            if (!KickFormationIds.Contains(play.Id))
            {
                offense.Add(play);
            }
        }

        foreach (string path in Directory.GetFiles(playsDirectory, "*.defense.json").OrderBy(static p => p, StringComparer.Ordinal))
        {
            PlayDefinition play = PlaybookLoader.LoadFile(path);
            if (!KickFormationIds.Contains(play.Id))
            {
                defense.Add(play);
            }
        }

        ImmutableArray<PlayDefinition> defenseBook = defense.ToImmutable();
        return (offense.ToImmutable(), includeCoverageV2 ? AddCoverageCalls(defenseBook) : defenseBook);
    }

    private static ImmutableArray<PlayDefinition> AddCoverageCalls(ImmutableArray<PlayDefinition> defenseBook)
    {
        ImmutableArray<PlayDefinition> coverage = CoveragePlaybook.Calls;
        if (coverage.Any(call => defenseBook.Any(legacy => legacy.Id == call.Id)))
            throw new ArgumentException("A defense playbook duplicates a built-in Coverage v2 call.");
        return defenseBook.AddRange(coverage);
    }

    public static string FindDefaultContentBaseDirectory()
    {
        string?[] roots = [AppContext.BaseDirectory, Directory.GetCurrentDirectory()];
        foreach (string? start in roots)
        {
            if (string.IsNullOrWhiteSpace(start))
            {
                continue;
            }

            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                string candidate = Path.Combine(directory.FullName, "content", "base");
                if (Directory.Exists(Path.Combine(candidate, "teams")) &&
                    Directory.Exists(Path.Combine(candidate, "plays")))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        throw new DirectoryNotFoundException("Could not locate 'content/base' containing teams and plays.");
    }
}

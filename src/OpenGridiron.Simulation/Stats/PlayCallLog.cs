// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;

namespace OpenGridiron.Simulation.Stats;

/// <summary>
/// One committed down as the officials ruled it, with the calls the authority actually executed. The play IDs
/// come from the pre-ruling snapshot of the ruling tick, so they reflect accepted audibles rather than the
/// first selection. The record exists only after the ruling, so it never exposes a live opposing call.
/// </summary>
public sealed record ExecutedPlayCall(
    int PlayNumber,
    TeamSide Offense,
    int Quarter,
    DownDistanceState StartingSituation,
    string? OffensePlayId,
    string? DefensePlayId,
    KickKind? Kick,
    PlayOutcomeKind Outcome,
    bool NoPlay,
    bool OfficialScrimmagePlay,
    float OffensiveYards,
    string Summary);

/// <summary>
/// Usage of one play call by one team. <see cref="Calls"/> counts every snapped scrimmage down that ran
/// the call, including downs nullified by an accepted penalty (<see cref="NoPlays"/>). <see cref="OfficialPlays"/>
/// and <see cref="TotalYards"/> follow box-score rules: nullified downs, kicks and tries are excluded and
/// penalty yardage is never added, so the team totals reconcile with <see cref="TeamGameStats.Plays"/> and
/// <see cref="TeamGameStats.TotalYards"/> (for a defensive call, the opponent's).
/// </summary>
public sealed record PlayCallUsage(string PlayId, int Calls, int OfficialPlays, int NoPlays, float TotalYards)
{
    public float AverageYards => OfficialPlays > 0 ? TotalYards / OfficialPlays : 0f;
}

/// <summary>Deterministic per-match aggregation of executed calls. Not thread-safe; the recorder owns the lock.</summary>
internal sealed class PlayCallLog
{
    private readonly Dictionary<(TeamSide Team, bool Offense, string PlayId), Accumulator> _usage = [];
    private ExecutedPlayCall? _last;

    public ExecutedPlayCall? Last => _last;

    public void Clear()
    {
        _usage.Clear();
        _last = null;
    }

    /// <summary>
    /// Records one ruled down. <paramref name="officialScrimmagePlay"/> and <paramref name="offensiveYards"/> are
    /// supplied by the recorder so that the call log and box score share one definition.
    /// </summary>
    public void Record(ExhibitionCommit commit, ExhibitionPlayCommit play, bool officialScrimmagePlay, float offensiveYards)
    {
        DownDistanceState start = play.StartingSituation;
        bool noPlay = play.Ruling.OutcomeKind == PlayOutcomeKind.NoPlay;
        bool snapped = !play.History.IsDefaultOrEmpty;
        string? offenseId = play.Kick is null ? commit.Before.SelectedOffensePlayId : null;
        string? defenseId = play.Kick is null ? commit.Before.SelectedDefensePlayId : null;

        if (!snapped && noPlay)
        {
            // A dead-ball foul before the snap never ran either call; it stays out of the log and the matchup.
            return;
        }

        _last = new ExecutedPlayCall(
            commit.Before.PlayNumber,
            play.Offense,
            commit.Before.GameClock.Quarter,
            start,
            offenseId,
            defenseId,
            play.Kick?.Kind,
            play.Ruling.OutcomeKind,
            noPlay,
            officialScrimmagePlay,
            officialScrimmagePlay ? offensiveYards : 0f,
            play.Ruling.Summary);

        bool scrimmageDown = !start.IsKickoff && !start.IsTryAttempt && play.Kick is null;
        if (!scrimmageDown)
        {
            return;
        }

        TeamSide defense = play.Offense == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        Add(play.Offense, true, offenseId, noPlay, officialScrimmagePlay, offensiveYards);
        Add(defense, false, defenseId, noPlay, officialScrimmagePlay, offensiveYards);
    }

    /// <summary>Usage for one team and side, ordered by most calls, then play ID for a stable tie break.</summary>
    public ImmutableArray<PlayCallUsage> Usage(TeamSide team, bool offense) =>
    [
        .. _usage
            .Where(pair => pair.Key.Team == team && pair.Key.Offense == offense)
            .Select(static pair => pair.Value.ToRecord(pair.Key.PlayId))
            .OrderByDescending(static usage => usage.Calls)
            .ThenBy(static usage => usage.PlayId, StringComparer.Ordinal)
    ];

    private void Add(TeamSide team, bool offense, string? playId, bool noPlay, bool official, float yards)
    {
        if (string.IsNullOrWhiteSpace(playId))
        {
            return;
        }

        if (!_usage.TryGetValue((team, offense, playId), out Accumulator? accumulator))
        {
            accumulator = new Accumulator();
            _usage.Add((team, offense, playId), accumulator);
        }

        accumulator.Calls++;
        if (noPlay)
        {
            accumulator.NoPlays++;
        }

        if (official)
        {
            accumulator.OfficialPlays++;
            accumulator.Yards += yards;
        }
    }

    private sealed class Accumulator
    {
        public int Calls { get; set; }
        public int OfficialPlays { get; set; }
        public int NoPlays { get; set; }
        public float Yards { get; set; }

        public PlayCallUsage ToRecord(string playId) => new(playId, Calls, OfficialPlays, NoPlays, Yards);
    }
}

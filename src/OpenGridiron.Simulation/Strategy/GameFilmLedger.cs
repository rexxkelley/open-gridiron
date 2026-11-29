// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Strategy;

/// <summary>
/// In-game film for both teams, built only from committed post-whistle plays: which offensive families each
/// team calls and how often they succeed, and which coverages each defense shows and how often the offense
/// beats them. Both coaches read the same public film; nothing here sees an unrevealed call. Weights decay by
/// play so recent football counts most.
/// </summary>
/// <remarks>
/// Success follows the standard football-analytics definition: at least 40% of the distance on first down,
/// 60% on second, and the line to gain on third or fourth. A touchdown always succeeds and a turnover never does.
/// </remarks>
internal sealed class GameFilmLedger
{
    internal const float Decay = 0.9f;
    private static readonly int FamilyCount = Enum.GetValues<OffenseFamily>().Length;
    private static readonly int CoverageCount = Enum.GetValues<CoverageFamily>().Length;

    private readonly HashSet<(int Match, long Tick, int Play)> _seen = [];
    private readonly Film _home = new(FamilyCount, CoverageCount);
    private readonly Film _away = new(FamilyCount, CoverageCount);
    private MatchId? _match;

    /// <summary>
    /// Records one committed tick. <paramref name="offense"/> and <paramref name="defense"/> classify revealed
    /// call IDs and return null for calls that are not scrimmage football (kneels and spikes).
    /// </summary>
    public void Observe(
        ExhibitionCommit commit,
        Func<string, (OffenseConcepts Concepts, OffenseFamily Family)?> offense,
        Func<string, CoverageLook?> defense)
    {
        ArgumentNullException.ThrowIfNull(commit);
        ExhibitionSnapshot after = commit.After;
        if (_match is { } match && match != after.MatchId)
        {
            Reset();
        }

        _match = after.MatchId;
        if (commit.Play is not { } play || !_seen.Add((after.MatchId.Value, after.GameTick.Value, after.PlayNumber)))
        {
            return;
        }

        DownDistanceState start = play.StartingSituation;
        if (start.IsKickoff || start.IsTryAttempt || play.Kick is not null ||
            play.Ruling.OutcomeKind == PlayOutcomeKind.NoPlay)
        {
            return;
        }

        bool success = Succeeded(play, start);
        if (commit.Before.SelectedOffensePlayId is { } offenseId &&
            offense(offenseId) is { } call)
        {
            Of(play.Offense).RecordOffense(call.Family, success);
        }

        if (commit.Before.SelectedDefensePlayId is { } defenseId && defense(defenseId) is { } look)
        {
            Of(ScrimmageSpots.Other(play.Offense)).RecordDefense(look, success);
        }
    }

    /// <summary>The film for one team's offense and defense.</summary>
    public TeamFilm For(TeamSide team) => Of(team).View();

    public void Reset()
    {
        _seen.Clear();
        _home.Clear();
        _away.Clear();
        _match = null;
    }

    internal static bool Succeeded(ExhibitionPlayCommit play, DownDistanceState start)
    {
        PlayRuling ruling = play.Ruling;
        if (ruling.ScoringKind == ScoringKind.Touchdown && ruling.ScoringTeam == play.Offense)
        {
            return true;
        }

        if (ruling.PossessionChanged && ruling.NextPossessionTeam != play.Offense &&
            ruling.OutcomeKind is PlayOutcomeKind.Interception or PlayOutcomeKind.Fumble)
        {
            return false;
        }

        if (ruling.OutcomeKind == PlayOutcomeKind.Safety)
        {
            return false;
        }

        float share = start.Down switch { 1 => 0.4f, 2 => 0.6f, _ => 1f };
        return ruling.FirstDownEarned || ruling.YardsGained >= share * start.YardsToGain;
    }

    private Film Of(TeamSide team) => team == TeamSide.Home ? _home : _away;

    private sealed class Film(int families, int coverages)
    {
        private readonly float[] _calls = new float[families];
        private readonly float[] _successes = new float[families];
        private readonly float[] _coverageCalls = new float[coverages];
        private readonly float[] _coverageBeaten = new float[coverages];
        private int _offensePlays;
        private float _offenseWeight;
        private int _defensePlays;
        private float _defenseWeight;
        private float _man;
        private float _twoHigh;
        private float _zero;
        private float _blitz;
        private float _sim;
        private float _heavy;
        private float _prevent;

        public void RecordOffense(OffenseFamily family, bool success)
        {
            for (int i = 0; i < _calls.Length; i++)
            {
                _calls[i] *= Decay;
                _successes[i] *= Decay;
            }

            _calls[(int)family] += 1f;
            _successes[(int)family] += success ? 1f : 0f;
            _offenseWeight = _offenseWeight * Decay + 1f;
            _offensePlays++;
        }

        public void RecordDefense(CoverageLook look, bool offenseSucceeded)
        {
            for (int i = 0; i < _coverageCalls.Length; i++)
            {
                _coverageCalls[i] *= Decay;
                _coverageBeaten[i] *= Decay;
            }

            int family = (int)CallConcepts.FamilyOf(look);
            _coverageCalls[family] += 1f;
            _coverageBeaten[family] += offenseSucceeded ? 1f : 0f;
            _defenseWeight = _defenseWeight * Decay + 1f;
            _man = _man * Decay + (look.Man ? 1f : 0f);
            _twoHigh = _twoHigh * Decay + (look.Shell == ShellLook.TwoHigh ? 1f : 0f);
            _zero = _zero * Decay + (look.Shell == ShellLook.Zero ? 1f : 0f);
            _prevent = _prevent * Decay + (look.Shell == ShellLook.Prevent ? 1f : 0f);
            _blitz = _blitz * Decay + (look.Blitz ? 1f : 0f);
            _sim = _sim * Decay + (look.SimPressure ? 1f : 0f);
            _heavy = _heavy * Decay + (look.HeavyBox ? 1f : 0f);
            _defensePlays++;
        }

        public TeamFilm View() => new(
            _offensePlays, _offenseWeight, [.. _calls], [.. _successes], _defensePlays,
            Rate(_man), Rate(_twoHigh), Rate(_zero), Rate(_blitz), Rate(_sim), Rate(_heavy), Rate(_prevent))
        {
            CoverageCalls = [.. _coverageCalls],
            CoverageBeaten = [.. _coverageBeaten]
        };

        public void Clear()
        {
            Array.Clear(_calls);
            Array.Clear(_successes);
            Array.Clear(_coverageCalls);
            Array.Clear(_coverageBeaten);
            _offensePlays = 0;
            _offenseWeight = 0f;
            _defensePlays = 0;
            _defenseWeight = 0f;
            _man = _twoHigh = _zero = _blitz = _sim = _heavy = _prevent = 0f;
        }

        private float Rate(float weight) => _defenseWeight > 0f ? weight / _defenseWeight : 0f;
    }
}

/// <summary>An immutable view of one team's game film.</summary>
internal sealed record TeamFilm(
    int OffensePlays, float OffenseWeight, float[] FamilyCalls, float[] FamilySuccesses, int DefensePlays,
    float ManRate, float TwoHighRate, float ZeroRate, float BlitzRate, float SimPressureRate, float HeavyBoxRate,
    float PreventRate)
{
    /// <summary>Plays of film after which a coach trusts it fully.</summary>
    internal const float FullConfidencePlays = 8f;

    /// <summary>Decayed calls of each <see cref="CoverageFamily"/> by this defense.</summary>
    public float[] CoverageCalls { get; init; } = new float[Enum.GetValues<CoverageFamily>().Length];

    /// <summary>Decayed snaps on which the offense succeeded against each <see cref="CoverageFamily"/>.</summary>
    public float[] CoverageBeaten { get; init; } = new float[Enum.GetValues<CoverageFamily>().Length];

    public float OffenseConfidence => Math.Clamp(OffensePlays / FullConfidencePlays, 0f, 1f);
    public float DefenseConfidence => Math.Clamp(DefensePlays / FullConfidencePlays, 0f, 1f);

    /// <summary>Decayed share of calls in <paramref name="family"/>, or <paramref name="prior"/> with no film.</summary>
    public float Share(OffenseFamily family, float prior) =>
        OffenseWeight > 0f ? FamilyCalls[(int)family] / OffenseWeight : prior;

    /// <summary>Success rate shrunk toward a league prior with three plays of pseudo-count.</summary>
    public float SuccessRate(OffenseFamily family, float prior = 0.45f) =>
        (FamilySuccesses[(int)family] + 3f * prior) / (FamilyCalls[(int)family] + 3f);

    public float SuccessRate(ReadOnlySpan<OffenseFamily> families, float prior = 0.45f)
    {
        float calls = 0f;
        float successes = 0f;
        foreach (OffenseFamily family in families)
        {
            calls += FamilyCalls[(int)family];
            successes += FamilySuccesses[(int)family];
        }

        return (successes + 3f * prior) / (calls + 3f);
    }

    /// <summary>
    /// How often offenses have succeeded against this defense's <paramref name="family"/> calls, shrunk toward a
    /// league prior with three plays of pseudo-count.
    /// </summary>
    public float BeatenRate(CoverageFamily family, float prior = 0.42f) =>
        (CoverageBeaten[(int)family] + 3f * prior) / (CoverageCalls[(int)family] + 3f);
}

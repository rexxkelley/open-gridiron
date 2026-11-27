// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Strategy;

/// <summary>
/// Observed public tendencies for one team, built strictly from committed post-whistle play facts
/// with bounded exponential recency decay.
/// </summary>
public sealed record OpponentTendencyProfile(
    TeamSide Team,
    int ObservedOffensePlays,
    int ObservedDefensePlays,
    int ObservedFirstDownPlays,
    int ObservedRedZonePlays,
    float ObservedPassRate,
    float ObservedRunRate,
    float AverageFirstDownYards,
    float ObservedBlitzRate,
    float ObservedDeepPassRate,
    float ObservedRedZonePassRate,
    float ObservedRedZoneRunRate,
    float OffenseConfidence,
    float DefenseConfidence);

/// <summary>
/// Tracks opponent offensive and defensive tendencies strictly from committed <see cref="ExhibitionCommit"/>
/// instances (public, post-whistle facts only). Uses bounded exponential recency decay so coaches adapt
/// smoothly to what the opponent is actually calling without ever inspecting unrevealed selections or private input.
/// </summary>
public sealed class OpponentAdaptationTracker
{
    public const float DefaultRecencyDecay = 0.88f;
    private const float DeepThrowThresholdMeters = 15f * ScrimmageSpots.Yard;
    private const float DeepPassYardsThreshold = 15f;
    private const float DeepRouteDepthThresholdMeters = 16f;
    private const float RedZoneLineYards = 80f;
    private const float FullConfidenceSampleCount = 6f;

    private readonly float _decay;
    private readonly IReadOnlyDictionary<string, PlayDefinition>? _offensePlaybook;
    private readonly IReadOnlyDictionary<string, PlayDefinition>? _defensePlaybook;
    private readonly HashSet<(int MatchId, long Tick, int PlayNumber)> _seenCommits = [];
    private readonly TeamObservation _home = new();
    private readonly TeamObservation _away = new();

    private MatchId? _matchId;

    public OpponentAdaptationTracker(
        IReadOnlyDictionary<string, PlayDefinition>? offensePlaybook = null,
        IReadOnlyDictionary<string, PlayDefinition>? defensePlaybook = null,
        float recencyDecay = DefaultRecencyDecay)
    {
        if (!(recencyDecay is > 0f and <= 1f))
        {
            throw new ArgumentOutOfRangeException(
                nameof(recencyDecay), "Recency decay must be strictly greater than zero and at most one.");
        }

        _decay = recencyDecay;
        _offensePlaybook = offensePlaybook;
        _defensePlaybook = defensePlaybook;
    }

    /// <summary>
    /// Observes one committed exhibition tick. Only committed scrimmage plays (post-whistle) are recorded;
    /// duplicate deliveries for the same match tick and play number are ignored.
    /// </summary>
    public void ObserveCommit(ExhibitionCommit commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        ExhibitionSnapshot after = commit.After;

        if (_matchId.HasValue && _matchId.Value != after.MatchId)
        {
            Reset();
        }

        _matchId = after.MatchId;
        if (commit.Play is not { } play)
        {
            return;
        }

        if (!_seenCommits.Add((after.MatchId.Value, after.GameTick.Value, after.PlayNumber)))
        {
            return;
        }

        DownDistanceState start = play.StartingSituation;
        if (start.IsKickoff || start.IsTryAttempt || play.Kick is not null ||
            play.Ruling.OutcomeKind == PlayOutcomeKind.NoPlay)
        {
            return;
        }

        string? offensePlayId = commit.Before.SelectedOffensePlayId;
        string? defensePlayId = commit.Before.SelectedDefensePlayId;

        if (IsClockAdministrationPlay(offensePlayId, _offensePlaybook))
        {
            return;
        }

        TeamSide offense = play.Offense;
        TeamSide defense = ScrimmageSpots.Other(offense);
        TeamObservation offenseObs = Observation(offense);
        TeamObservation defenseObs = Observation(defense);

        if (!string.IsNullOrWhiteSpace(offensePlayId))
        {
            offenseObs.LastOffensePlayId = offensePlayId;
        }

        if (!string.IsNullOrWhiteSpace(defensePlayId))
        {
            defenseObs.LastDefensePlayId = defensePlayId;
        }

        bool isPass = ClassifyPassPlay(play, offensePlayId, _offensePlaybook);
        bool isDeepPass = isPass && ClassifyDeepPass(play, offensePlayId, _offensePlaybook);

        offenseObs.OffensePlays++;
        offenseObs.OffenseWeight = offenseObs.OffenseWeight * _decay + 1f;
        offenseObs.PassWeight = offenseObs.PassWeight * _decay + (isPass ? 1f : 0f);

        if (isPass)
        {
            offenseObs.PassAttemptsWeight = offenseObs.PassAttemptsWeight * _decay + 1f;
            offenseObs.DeepPassWeight = offenseObs.DeepPassWeight * _decay + (isDeepPass ? 1f : 0f);
        }

        if (start.Down == 1)
        {
            offenseObs.FirstDownPlays++;
            offenseObs.FirstDownWeight = offenseObs.FirstDownWeight * _decay + 1f;
            offenseObs.FirstDownYardsSum = offenseObs.FirstDownYardsSum * _decay + play.Ruling.YardsGained;
        }

        if (start.LineOfScrimmageYardsFromOwnGoal >= RedZoneLineYards)
        {
            offenseObs.RedZonePlays++;
            offenseObs.RedZoneWeight = offenseObs.RedZoneWeight * _decay + 1f;
            offenseObs.RedZonePassWeight = offenseObs.RedZonePassWeight * _decay + (isPass ? 1f : 0f);
        }

        bool isBlitz = ClassifyBlitz(play, defensePlayId, _defensePlaybook);
        defenseObs.DefensePlays++;
        defenseObs.DefenseWeight = defenseObs.DefenseWeight * _decay + 1f;
        defenseObs.BlitzWeight = defenseObs.BlitzWeight * _decay + (isBlitz ? 1f : 0f);
    }

    /// <summary>Returns the current decayed public tendency profile for the requested team.</summary>
    public OpponentTendencyProfile GetProfile(TeamSide team)
    {
        if (!Enum.IsDefined(team))
        {
            throw new ArgumentOutOfRangeException(nameof(team));
        }

        TeamObservation obs = Observation(team);
        float passRate = obs.OffenseWeight > 0f ? Math.Clamp(obs.PassWeight / obs.OffenseWeight, 0f, 1f) : 0.5f;
        float runRate = 1f - passRate;
        float avgFirstDown = obs.FirstDownWeight > 0f ? obs.FirstDownYardsSum / obs.FirstDownWeight : 0f;
        float blitzRate = obs.DefenseWeight > 0f ? Math.Clamp(obs.BlitzWeight / obs.DefenseWeight, 0f, 1f) : 0.25f;
        float deepPassRate = obs.PassAttemptsWeight > 0f
            ? Math.Clamp(obs.DeepPassWeight / obs.PassAttemptsWeight, 0f, 1f)
            : 0.2f;
        float redZonePassRate = obs.RedZoneWeight > 0f
            ? Math.Clamp(obs.RedZonePassWeight / obs.RedZoneWeight, 0f, 1f)
            : passRate;
        float redZoneRunRate = 1f - redZonePassRate;
        float offenseConfidence = Math.Clamp(obs.OffensePlays / FullConfidenceSampleCount, 0f, 1f);
        float defenseConfidence = Math.Clamp(obs.DefensePlays / FullConfidenceSampleCount, 0f, 1f);

        return new OpponentTendencyProfile(
            team,
            obs.OffensePlays,
            obs.DefensePlays,
            obs.FirstDownPlays,
            obs.RedZonePlays,
            passRate,
            runRate,
            avgFirstDown,
            blitzRate,
            deepPassRate,
            redZonePassRate,
            redZoneRunRate,
            offenseConfidence,
            defenseConfidence);
    }

    /// <summary>Returns the last committed offensive play ID called by the team, if any.</summary>
    public string? GetLastOffensePlayId(TeamSide team) =>
        Enum.IsDefined(team) ? Observation(team).LastOffensePlayId : throw new ArgumentOutOfRangeException(nameof(team));

    /// <summary>Returns the last committed defensive play ID called by the team, if any.</summary>
    public string? GetLastDefensePlayId(TeamSide team) =>
        Enum.IsDefined(team) ? Observation(team).LastDefensePlayId : throw new ArgumentOutOfRangeException(nameof(team));

    /// <summary>Clears all observed history for a new match.</summary>
    public void Reset()
    {
        _seenCommits.Clear();
        _home.Clear();
        _away.Clear();
        _matchId = null;
    }

    private TeamObservation Observation(TeamSide team) => team == TeamSide.Home ? _home : _away;

    private static bool IsClockAdministrationPlay(
        string? playId, IReadOnlyDictionary<string, PlayDefinition>? offensePlaybook)
    {
        if (string.IsNullOrWhiteSpace(playId))
        {
            return false;
        }

        if (string.Equals(playId, "qb-kneel", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(playId, "qb-spike", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (offensePlaybook is not null && offensePlaybook.TryGetValue(playId, out PlayDefinition? def))
        {
            bool isKneel = def.Kind == PlayKind.Run &&
                def.Assignments.Any(static a => a.Slot == 0 && a.Kind == AssignmentKind.Carry && a.DepthMeters < 0f);
            bool isSpike = def.Kind == PlayKind.Pass &&
                !def.Assignments.Any(static a => a.Kind is AssignmentKind.PassRoute or AssignmentKind.CheckRelease);
            return isKneel || isSpike;
        }

        return false;
    }

    private static bool ClassifyPassPlay(
        ExhibitionPlayCommit play,
        string? offensePlayId,
        IReadOnlyDictionary<string, PlayDefinition>? offensePlaybook)
    {
        PlayOutcomeKind outcome = play.Ruling.OutcomeKind;
        if (outcome is PlayOutcomeKind.CompletedPass or PlayOutcomeKind.IncompletePass or PlayOutcomeKind.Interception ||
            play.Ruling.Completion)
        {
            return true;
        }

        if (!play.SimulationEvents.IsDefaultOrEmpty)
        {
            foreach (SimulationEvent ev in play.SimulationEvents)
            {
                if (ev.Kind is SimulationEventKind.PassReleased or SimulationEventKind.QuarterbackSacked)
                {
                    return true;
                }

                if (ev.Kind == SimulationEventKind.HandoffCompleted)
                {
                    return false;
                }
            }
        }

        if (outcome == PlayOutcomeKind.Run)
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(offensePlayId) &&
            offensePlaybook is not null &&
            offensePlaybook.TryGetValue(offensePlayId, out PlayDefinition? def))
        {
            return def.Kind == PlayKind.Pass;
        }

        return false;
    }

    private static bool ClassifyDeepPass(
        ExhibitionPlayCommit play,
        string? offensePlayId,
        IReadOnlyDictionary<string, PlayDefinition>? offensePlaybook)
    {
        if (!play.History.IsDefaultOrEmpty)
        {
            for (int index = play.History.Length - 1; index >= 0; index--)
            {
                if (play.History[index].Passing?.Diagnostics is { ThrowDistanceMeters: > 0f } diag)
                {
                    return diag.ThrowDistanceMeters >= DeepThrowThresholdMeters;
                }
            }
        }

        if (play.Ruling.Completion && play.Ruling.YardsGained >= DeepPassYardsThreshold)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(offensePlayId) &&
            offensePlaybook is not null &&
            offensePlaybook.TryGetValue(offensePlayId, out PlayDefinition? def))
        {
            float maxDepth = 0f;
            foreach (PlayAssignment assignment in def.Assignments)
            {
                if (assignment.Kind == AssignmentKind.PassRoute && assignment.DepthMeters > maxDepth)
                {
                    maxDepth = assignment.DepthMeters;
                }
            }

            return maxDepth >= DeepRouteDepthThresholdMeters;
        }

        return false;
    }

    private static bool ClassifyBlitz(
        ExhibitionPlayCommit play,
        string? defensePlayId,
        IReadOnlyDictionary<string, PlayDefinition>? defensePlaybook)
    {
        if (!play.History.IsDefaultOrEmpty)
        {
            MatchSnapshot first = play.History[0];
            if (first.Intelligence is { } intel)
            {
                int rushers = 0;
                foreach (PlayerAssignmentSnapshot assignment in intel.Players)
                {
                    if (assignment.Player.Value > 11 && assignment.Kind == AssignmentKind.Rush)
                    {
                        rushers++;
                    }
                }

                if (rushers > 0)
                {
                    return rushers >= 5;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(defensePlayId))
        {
            if (defensePlaybook is not null && defensePlaybook.TryGetValue(defensePlayId, out PlayDefinition? def))
            {
                int rushers = 0;
                foreach (PlayAssignment assignment in def.Assignments)
                {
                    if (assignment.Kind == AssignmentKind.Rush)
                    {
                        rushers++;
                    }
                }

                return rushers >= 5;
            }

            return defensePlayId.Contains("blitz", StringComparison.OrdinalIgnoreCase) ||
                defensePlayId.Contains("bear", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private sealed class TeamObservation
    {
        public int OffensePlays { get; set; }
        public int DefensePlays { get; set; }
        public int FirstDownPlays { get; set; }
        public int RedZonePlays { get; set; }
        public float OffenseWeight { get; set; }
        public float PassWeight { get; set; }
        public float PassAttemptsWeight { get; set; }
        public float DeepPassWeight { get; set; }
        public float FirstDownWeight { get; set; }
        public float FirstDownYardsSum { get; set; }
        public float RedZoneWeight { get; set; }
        public float RedZonePassWeight { get; set; }
        public float DefenseWeight { get; set; }
        public float BlitzWeight { get; set; }
        public string? LastOffensePlayId { get; set; }
        public string? LastDefensePlayId { get; set; }

        public void Clear()
        {
            OffensePlays = 0;
            DefensePlays = 0;
            FirstDownPlays = 0;
            RedZonePlays = 0;
            OffenseWeight = 0f;
            PassWeight = 0f;
            PassAttemptsWeight = 0f;
            DeepPassWeight = 0f;
            FirstDownWeight = 0f;
            FirstDownYardsSum = 0f;
            RedZoneWeight = 0f;
            RedZonePassWeight = 0f;
            DefenseWeight = 0f;
            BlitzWeight = 0f;
            LastOffensePlayId = null;
            LastDefensePlayId = null;
        }
    }
}

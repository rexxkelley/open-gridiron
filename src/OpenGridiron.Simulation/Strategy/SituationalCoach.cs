// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Simulation.Strategy;

/// <summary>
/// Situational coaching AI implementing <see cref="ISituationalAiCoach"/>. Combines public game-state
/// evaluation, team coaching tendencies, kicker/punter attributes, structural playbook classification,
/// and committed-history opponent adaptation. Completely deterministic given <c>(snapshot, team, choices, seed)</c>
/// and never inspects private inputs or unrevealed opponent play calls.
/// </summary>
public sealed partial class SituationalCoach : ISituationalAiCoach
{
    private readonly TeamDefinition _homeTeam;
    private readonly TeamDefinition _awayTeam;
    private readonly KickerAttributes _homeKicker;
    private readonly KickerAttributes _awayKicker;
    private readonly KickerAttributes _homePunter;
    private readonly KickerAttributes _awayPunter;
    private readonly Dictionary<string, OffensePlayProfile> _offenseProfiles;
    private readonly Dictionary<string, DefensePlayProfile> _defenseProfiles;
    private readonly OpponentAdaptationTracker? _adaptationTracker;
    private readonly TeamStrengthProfile _homeStrength;
    private readonly TeamStrengthProfile _awayStrength;
    private readonly GameFilmLedger _film = new();
    private readonly bool _recordDecisionTraces;
    private readonly List<SituationalDecisionTrace> _decisionTraces = [];

    public SituationalCoach(
        IReadOnlyDictionary<TeamSide, TeamDefinition> teams,
        IReadOnlyDictionary<string, PlayDefinition> offensePlaybook,
        IReadOnlyDictionary<string, PlayDefinition> defensePlaybook,
        OpponentAdaptationTracker? adaptationTracker = null,
        bool recordDecisionTraces = false)
    {
        ArgumentNullException.ThrowIfNull(teams);
        ArgumentNullException.ThrowIfNull(offensePlaybook);
        ArgumentNullException.ThrowIfNull(defensePlaybook);

        if (!teams.TryGetValue(TeamSide.Home, out TeamDefinition? home) || home is null)
        {
            throw new ArgumentException("Teams dictionary must contain a Home team definition.", nameof(teams));
        }

        if (!teams.TryGetValue(TeamSide.Away, out TeamDefinition? away) || away is null)
        {
            throw new ArgumentException("Teams dictionary must contain an Away team definition.", nameof(teams));
        }

        home.Validate();
        away.Validate();

        _homeTeam = home;
        _awayTeam = away;
        _homeKicker = DepthChartResolver.SelectKickerPlayer(home).Kicker ?? KickerAttributes.Reference;
        _awayKicker = DepthChartResolver.SelectKickerPlayer(away).Kicker ?? KickerAttributes.Reference;
        _homePunter = DepthChartResolver.SelectPunterPlayer(home).Kicker ?? KickerAttributes.PunterReference;
        _awayPunter = DepthChartResolver.SelectPunterPlayer(away).Kicker ?? KickerAttributes.PunterReference;
        _homeStrength = TeamStrengthProfile.FromTeam(home);
        _awayStrength = TeamStrengthProfile.FromTeam(away);

        _offenseProfiles = new Dictionary<string, OffensePlayProfile>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, PlayDefinition> entry in offensePlaybook)
        {
            ArgumentNullException.ThrowIfNull(entry.Value);
            _offenseProfiles[entry.Key] = ClassifyOffensePlay(entry.Key, entry.Value);
        }

        _defenseProfiles = new Dictionary<string, DefensePlayProfile>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, PlayDefinition> entry in defensePlaybook)
        {
            ArgumentNullException.ThrowIfNull(entry.Value);
            _defenseProfiles[entry.Key] = ClassifyDefensePlay(entry.Key, entry.Value);
        }

        _adaptationTracker = adaptationTracker;
        _recordDecisionTraces = recordDecisionTraces;
    }

    public SituationalCoach(
        TeamDefinition homeTeam,
        TeamDefinition awayTeam,
        IEnumerable<PlayDefinition> offensePlaybook,
        IEnumerable<PlayDefinition> defensePlaybook,
        OpponentAdaptationTracker? adaptationTracker = null,
        bool recordDecisionTraces = false)
        : this(
            new Dictionary<TeamSide, TeamDefinition>
            {
                [TeamSide.Home] = homeTeam ?? throw new ArgumentNullException(nameof(homeTeam)),
                [TeamSide.Away] = awayTeam ?? throw new ArgumentNullException(nameof(awayTeam))
            },
            BuildPlayDictionary(offensePlaybook, nameof(offensePlaybook)),
            BuildPlayDictionary(defensePlaybook, nameof(defensePlaybook)),
            adaptationTracker,
            recordDecisionTraces)
    {
    }

    /// <summary>Optional opponent adaptation tracker wired to this coach.</summary>
    public OpponentAdaptationTracker? AdaptationTracker => _adaptationTracker;

    /// <summary>Ordered deterministic traces captured when trace recording is enabled.</summary>
    public IReadOnlyList<SituationalDecisionTrace> DecisionTraces => _decisionTraces;

    /// <summary>Clears recorded decision traces.</summary>
    public void ClearDecisionTraces() => _decisionTraces.Clear();

    /// <summary>Evaluates the current public situation for <paramref name="team"/>.</summary>
    public GameSituationAssessment EvaluateSituation(ExhibitionSnapshot snapshot, TeamSide team)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!Enum.IsDefined(team))
        {
            throw new ArgumentOutOfRangeException(nameof(team));
        }

        return GameSituationEvaluator.Evaluate(snapshot, team, TeamOf(team).Tendencies, KickerOf(team));
    }

    /// <summary>Forwards one committed tick to the attached adaptation tracker, if present.</summary>
    public void ObserveCommit(ExhibitionCommit commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        _adaptationTracker?.ObserveCommit(commit);
        _film.Observe(commit, FilmOffenseCall, FilmDefenseLook);
    }

    /// <inheritdoc />
    public string SelectPlay(
        ExhibitionSnapshot snapshot,
        TeamSide team,
        bool isOffense,
        ImmutableArray<string> choices,
        ulong seed)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!Enum.IsDefined(team))
        {
            throw new ArgumentOutOfRangeException(nameof(team));
        }

        if (choices.IsDefaultOrEmpty)
        {
            throw new ArgumentException("At least one legal play choice is required.", nameof(choices));
        }

        if (choices.Length == 1)
        {
            return choices[0];
        }

        TeamDefinition teamDef = TeamOf(team);
        KickerAttributes kicker = KickerOf(team);
        GameSituationAssessment situation = GameSituationEvaluator.Evaluate(snapshot, team, teamDef.Tendencies, kicker);

        string selected = isOffense
            ? SelectOffensePlay(snapshot, team, teamDef.Tendencies, situation, choices, seed)
            : SelectDefensePlay(snapshot, team, teamDef.Tendencies, situation, choices, seed);
        if (_recordDecisionTraces)
        {
            string reason = isOffense
                ? (situation.ClockPlayReason != "none" ? situation.ClockPlayReason : situation.TempoReason)
                : (situation.IsPreventDefenseSituation ? "prevent-shell" : situation.FieldZone.ToString());
            RecordTrace(snapshot, situation, isOffense ? "PlayOffense" : "PlayDefense", selected, reason);
        }

        return selected;
    }

    /// <inheritdoc />
    public KickIntent? SelectKick(ExhibitionSnapshot snapshot, TeamSide team, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!Enum.IsDefined(team))
        {
            throw new ArgumentOutOfRangeException(nameof(team));
        }

        TeamDefinition teamDef = TeamOf(team);
        KickerAttributes kicker = KickerOf(team);
        KickerAttributes punter = PunterOf(team);
        GameSituationAssessment situation = GameSituationEvaluator.Evaluate(snapshot, team, teamDef.Tendencies, kicker);
        var rng = new SplitMix64(seed);

        DownDistanceState down = snapshot.DownDistance;
        if (down.IsKickoff)
        {
            TeamSide kickingTeam = snapshot.KickingTeam ?? snapshot.Possession;
            if (kickingTeam != team)
            {
                return null;
            }

            if (situation.ShouldAttemptOnsideKick)
            {
                float aimSign = (rng.Next(DrawSite.SituationalCoach, -1) & 1) == 0 ? 1f : -1f;
                var onside = new KickIntent(KickKind.OnsideKick, 0.96f, aimSign * 0.11f, 0.16f);
                RecordTrace(snapshot, situation, "Kickoff", "OnsideKick", "late-trailing-onside");
                return onside;
            }

            return LiveKickPlay.PlanDynamicKickoff(kicker, snapshot.Config.Ruleset, ref rng);
        }

        if (snapshot.Possession != team)
        {
            return null;
        }

        if (down.IsTryAttempt)
        {
            TryOption tryChoice = SelectTry(snapshot, team, seed);
            return tryChoice == TryOption.ExtraPoint
                ? new KickIntent(KickKind.ExtraPoint, 0.88f, 0f, 0.68f)
                : null;
        }

        // Last-play field goal before half or game expires even on 1st-3rd down.
        bool isLastPlayHalfOrGame = (situation.Quarter == 2 || situation.Quarter >= 4 || situation.IsOvertime) &&
            situation.QuarterSecondsRemaining <= 5f &&
            (situation.Quarter == 2 || situation.ScoreDifferential is >= -3 and <= 0) &&
            situation.EstimatedFieldGoalDistanceYards <= situation.MaxFieldGoalRangeYards + 2f;

        if (down.Down < 4 && !isLastPlayHalfOrGame)
        {
            return null;
        }

        if (isLastPlayHalfOrGame || situation.FourthDownDecision == FourthDownDecision.FieldGoal)
        {
            string fgReason = isLastPlayHalfOrGame ? "last-play-field-goal" : situation.FourthDownReason;
            RecordTrace(snapshot, situation, "FourthDown", "FieldGoal", fgReason);
            return BuildFieldGoalIntent(situation.EstimatedFieldGoalDistanceYards);
        }

        if (situation.FourthDownDecision == FourthDownDecision.Punt)
        {
            RecordTrace(snapshot, situation, "FourthDown", "Punt", situation.FourthDownReason);
            return BuildPuntIntent(situation.YardsFromOwnGoal, punter, ref rng);
        }

        // Go for it on 4th down.
        RecordTrace(snapshot, situation, "FourthDown", "Go", situation.FourthDownReason);
        return null;
    }

    /// <inheritdoc />
    public TryOption SelectTry(ExhibitionSnapshot snapshot, TeamSide team, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!Enum.IsDefined(team))
        {
            throw new ArgumentOutOfRangeException(nameof(team));
        }

        TeamDefinition teamDef = TeamOf(team);
        KickerAttributes kicker = KickerOf(team);
        GameSituationAssessment situation = GameSituationEvaluator.Evaluate(snapshot, team, teamDef.Tendencies, kicker);
        RecordTrace(snapshot, situation, "Try", situation.TryDecision.ToString(), "try-chart");
        return situation.TryDecision;
    }

    /// <summary>Clean deterministic timeout decision hook for exhibition hosts.</summary>
    public bool ShouldCallTimeout(ExhibitionSnapshot snapshot, TeamSide team)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!Enum.IsDefined(team))
        {
            throw new ArgumentOutOfRangeException(nameof(team));
        }

        TeamDefinition teamDef = TeamOf(team);
        KickerAttributes kicker = KickerOf(team);
        GameSituationAssessment situation = GameSituationEvaluator.Evaluate(snapshot, team, teamDef.Tendencies, kicker);
        RecordTrace(snapshot, situation, "Timeout", situation.ShouldCallTimeout ? "CallTimeout" : "Hold",
            situation.TimeoutReason);
        return situation.ShouldCallTimeout;
    }

    /// <summary>Clean deterministic hurry-up / no-huddle tempo decision hook for exhibition hosts.</summary>
    public bool ShouldUseHurryUp(ExhibitionSnapshot snapshot, TeamSide team)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!Enum.IsDefined(team))
        {
            throw new ArgumentOutOfRangeException(nameof(team));
        }

        TeamDefinition teamDef = TeamOf(team);
        KickerAttributes kicker = KickerOf(team);
        GameSituationAssessment situation = GameSituationEvaluator.Evaluate(snapshot, team, teamDef.Tendencies, kicker);
        RecordTrace(snapshot, situation, "Tempo", situation.ShouldUseHurryUp ? "HurryUp" : "Huddle",
            situation.TempoReason);
        return situation.ShouldUseHurryUp;
    }

    private void RecordTrace(
        ExhibitionSnapshot snapshot,
        GameSituationAssessment situation,
        string category,
        string decision,
        string reason)
    {
        if (!_recordDecisionTraces)
        {
            return;
        }

        _decisionTraces.Add(new SituationalDecisionTrace(
            snapshot.GameTick,
            situation.Team,
            situation.IsOffense,
            category,
            decision,
            reason,
            situation.Mode,
            situation.ScoreDifferential,
            situation.Quarter,
            situation.QuarterSecondsRemaining,
            situation.Down,
            situation.YardsToGain,
            situation.YardsFromOwnGoal,
            situation.TeamTimeouts,
            situation.OpponentTimeouts,
            snapshot.GameClock.Running));
    }

    private string SelectOffensePlay(
        ExhibitionSnapshot snapshot,
        TeamSide team,
        CoachingTendencies tendencies,
        GameSituationAssessment situation,
        ImmutableArray<string> choices,
        ulong seed)
    {
        List<OffensePlayProfile> profiles = new(choices.Length);
        for (int i = 0; i < choices.Length; i++)
        {
            profiles.Add(GetOffenseProfile(choices[i]));
        }

        // Strict clock-management overrides.
        if (situation.ShouldKneel)
        {
            OffensePlayProfile? kneel = profiles.FirstOrDefault(static p => p.IsKneel);
            if (kneel is not null)
            {
                return kneel.Id;
            }
        }

        if (situation.ShouldSpike)
        {
            OffensePlayProfile? spike = profiles.FirstOrDefault(static p => p.IsSpike);
            if (spike is not null)
            {
                return spike.Id;
            }
        }

        // Never call qb-kneel or qb-spike outside genuine clock situations.
        List<OffensePlayProfile> eligible = profiles
            .Where(static p => !p.IsKneel && !p.IsSpike)
            .ToList();
        if (eligible.Count == 0)
        {
            eligible = profiles;
        }

        TeamSide opponent = ScrimmageSpots.Other(team);
        OpponentTendencyProfile? oppProfile = _adaptationTracker?.GetProfile(opponent);
        string? lastCall = _adaptationTracker?.GetLastOffensePlayId(team);

        AiDifficultyProfile difficulty = AiDifficultyProfile.For(snapshot.Config, team);
        oppProfile = Scouted(oppProfile, difficulty);
        OffenseCallContext context = BuildOffenseContext(team, situation, difficulty);
        float targetPassProb = ComputeTargetPassProbability(snapshot, tendencies, situation, oppProfile);
        targetPassProb = AdjustPassProbability(targetPassProb, snapshot, situation, context, difficulty);

        var passCandidates = new List<(string Id, float Weight)>();
        var runCandidates = new List<(string Id, float Weight)>();

        foreach (OffensePlayProfile play in eligible)
        {
            float fit = OffenseCallFactor(play, context, difficulty);
            if (play.Kind == PlayKind.Pass)
            {
                float weight = ScorePassPlay(play, tendencies, situation, oppProfile, lastCall) * fit;
                passCandidates.Add((play.Id, weight));
            }
            else
            {
                float weight = ScoreRunPlay(play, tendencies, situation, oppProfile, lastCall) * fit;
                runCandidates.Add((play.Id, weight));
            }
        }

        var combined = new List<(string Id, float Weight)>(eligible.Count);
        if (passCandidates.Count > 0 && runCandidates.Count > 0)
        {
            AppendNormalizedGroup(combined, passCandidates, targetPassProb);
            AppendNormalizedGroup(combined, runCandidates, 1f - targetPassProb);
        }
        else if (passCandidates.Count > 0)
        {
            AppendNormalizedGroup(combined, passCandidates, 1f);
        }
        else
        {
            AppendNormalizedGroup(combined, runCandidates, 1f);
        }

        combined.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.Id, b.Id));
        return SampleWeighted(combined, seed);
    }

    private string SelectDefensePlay(
        ExhibitionSnapshot snapshot,
        TeamSide team,
        CoachingTendencies tendencies,
        GameSituationAssessment situation,
        ImmutableArray<string> choices,
        ulong seed)
    {
        TeamSide offenseTeam = ScrimmageSpots.Other(team);
        AiDifficultyProfile difficulty = AiDifficultyProfile.For(snapshot.Config, team);
        OpponentTendencyProfile? oppProfile = Scouted(_adaptationTracker?.GetProfile(offenseTeam), difficulty);
        string? lastCall = _adaptationTracker?.GetLastDefensePlayId(team);

        // Estimate opponent's expected pass tendency strictly from public state + committed history.
        float expectedPass = EstimateExpectedOpponentPassRate(snapshot, situation, oppProfile);
        float observedDeepRate = oppProfile is { ObservedOffensePlays: >= 2 }
            ? oppProfile.ObservedDeepPassRate
            : 0.20f;
        DefenseCallContext context = BuildDefenseContext(team, situation, expectedPass, difficulty);

        var candidates = new List<(string Id, float Weight)>(choices.Length);
        var families = choices.Select(GetDefenseProfile)
            .OrderBy(static play => play.Family).ThenBy(static play => play.Id, StringComparer.Ordinal)
            .GroupBy(static play => play.Family);
        foreach (var family in families)
        {
            // Give the normal zone family the weight of two shells (two-high and three-deep).
            // Additional formations within any family split that weight among its calls.
            int count = family.Count();
            float perCall = (family.Key == DefenseCallFamily.Zone ? Math.Min(2, count) : 1f) / count;
            foreach (DefensePlayProfile play in family)
            {
                float weight = ScoreDefensePlay(
                    play, tendencies, situation, expectedPass, observedDeepRate, lastCall) *
                    DefenseCallFactor(play, context, difficulty);
                candidates.Add((play.Id, weight * perCall));
            }
        }

        return SampleWeighted(candidates, seed);
    }

    private static float ComputeTargetPassProbability(
        ExhibitionSnapshot snapshot,
        CoachingTendencies tendencies,
        GameSituationAssessment situation,
        OpponentTendencyProfile? opponentProfile)
    {
        float prob = tendencies.PassRate;

        // Down & distance adjustment.
        prob += (situation.Down, situation.DistanceBucket) switch
        {
            (1, _) => -0.04f,
            (2, DistanceBucket.Short) => -0.10f,
            (2, DistanceBucket.Medium) => 0.02f,
            (2, DistanceBucket.Long) => 0.16f,
            (3, DistanceBucket.Short) => -0.12f,
            (3, DistanceBucket.Medium) => 0.18f,
            (3, DistanceBucket.Long) => 0.34f,
            (4, DistanceBucket.Short) => -0.08f,
            (4, DistanceBucket.Medium) => 0.22f,
            (4, DistanceBucket.Long) => 0.34f,
            _ => 0f
        };

        // Field zone adjustment.
        if (situation.IsBackedUp && situation.Down < 3)
        {
            prob -= 0.12f;
        }
        else if (situation.IsGoalLine && situation.DistanceBucket == DistanceBucket.Short)
        {
            prob -= 0.12f;
        }
        else if (situation.IsRedZone)
        {
            prob -= 0.02f;
        }

        // Situational tempo & clock-control adjustments.
        switch (situation.Mode)
        {
            case SituationalMode.Desperation:
                prob += 0.42f;
                break;
            case SituationalMode.TwoMinuteDrill:
                prob += 0.36f;
                break;
            case SituationalMode.HurryUp:
                prob += 0.20f;
                break;
            case SituationalMode.FourMinuteClockControl:
                prob -= 0.30f;
                break;
        }

        // Broader second-half score context.
        if (situation.Quarter >= 3 || situation.IsOvertime)
        {
            if (situation.ScoreDifferential >= 14)
            {
                prob -= 0.14f;
            }
            else if (situation.ScoreDifferential <= -10)
            {
                prob += 0.16f;
            }
        }

        // Two-point conversion balances team identity with short-yardage execution.
        if (snapshot.DownDistance.IsTryAttempt)
        {
            prob = 0.45f + (tendencies.PassRate - 0.50f) * 0.70f;
        }

        // Adapt slightly when opponent blitzes relentlessly (quick passing attacks heavy blitzes).
        if (opponentProfile is { ObservedDefensePlays: >= 3 } && opponentProfile.ObservedBlitzRate > 0.45f)
        {
            prob += 0.05f * opponentProfile.DefenseConfidence;
        }

        return Math.Clamp(prob, 0.06f, 0.94f);
    }

    private static float ScorePassPlay(
        OffensePlayProfile play,
        CoachingTendencies tendencies,
        GameSituationAssessment situation,
        OpponentTendencyProfile? opponentProfile,
        string? lastCall)
    {
        float score = 1.0f;
        float yardsToGainMeters = situation.YardsToGain * ScrimmageSpots.Yard;

        // Team deep-shot and aggression identity.
        if (play.IsDeepPass)
        {
            score *= 0.40f + 2.40f * tendencies.DeepShotRate + 0.50f * tendencies.Aggression;
        }
        else if (play.IsQuickPass)
        {
            score *= 1.15f - 0.35f * tendencies.DeepShotRate;
        }

        // Two-minute drill & desperation strongly prioritize sideline out concepts to stop the clock.
        if (situation.Mode is SituationalMode.TwoMinuteDrill or SituationalMode.Desperation)
        {
            if (play.OutRouteCount >= 2)
            {
                score *= 3.50f + 1.10f * play.OutRouteCount;
                if (play.MaxOutDepthMeters >= yardsToGainMeters)
                {
                    score *= 1.6f;
                }
            }
            else if (play.SidelineRouteCount > 0)
            {
                score *= 1.10f + 0.35f * play.SidelineRouteCount;
            }

            // Long-developing concepts are poor clock-stopping calls, and nobody believes a run is coming.
            if (situation.Mode == SituationalMode.TwoMinuteDrill &&
                (play.MaxRouteDepthMeters >= 18f || play.Family == OffenseFamily.PlayAction))
            {
                score *= 0.25f;
            }

            if (situation.Mode == SituationalMode.Desperation && play.IsDeepPass)
            {
                score *= 1.80f;
            }
        }

        // Goal-line & red-zone compression: avoid deep stems that run out of the back of the end zone.
        if (situation.IsGoalLine)
        {
            if (play.IsRedZonePass)
            {
                score *= 3.20f;
            }
            else if (play.IsQuickPass)
            {
                score *= 1.40f;
            }

            if (play.MaxRouteDepthMeters >= 15f)
            {
                score *= 0.18f;
            }
        }
        else if (situation.IsRedZone)
        {
            if (play.IsRedZonePass)
            {
                score *= 2.40f;
            }
            else if (play.IsQuickPass)
            {
                score *= 1.35f;
            }

            if (play.MaxRouteDepthMeters >= 20f)
            {
                score *= 0.30f;
            }
        }
        else if (situation.FieldZone is FieldZone.OwnTerritory or FieldZone.Midfield)
        {
            // Keep goal-line-specific plays mostly for red zone / goal line.
            if (play.IsGoalLineSpecific)
            {
                score *= 0.20f;
            }
        }

        // Down-and-distance stick awareness.
        if (situation.Down >= 3)
        {
            if (situation.DistanceBucket == DistanceBucket.Long)
            {
                score *= play.MaxRouteDepthMeters >= yardsToGainMeters ? 1.85f : 0.45f;
            }
            else if (situation.DistanceBucket == DistanceBucket.Short)
            {
                score *= play.IsQuickPass ? 1.75f : 0.65f;
            }
        }

        // Opponent blitz adaptation: punish heavy blitzes with quick/hot concepts.
        if (opponentProfile is { ObservedDefensePlays: >= 3 })
        {
            float blitzExcess = opponentProfile.ObservedBlitzRate - 0.30f;
            if (blitzExcess > 0f)
            {
                float scale = blitzExcess * opponentProfile.DefenseConfidence;
                if (play.IsQuickPass)
                {
                    score *= 1f + 1.5f * scale;
                }
                else if (play.IsDeepPass)
                {
                    score *= MathF.Max(0.40f, 1f - 1.2f * scale);
                }
            }
        }

        // Play variety: avoid calling the identical play back-to-back unless on the goal line.
        if (!situation.IsGoalLine &&
            string.Equals(play.Id, lastCall, StringComparison.Ordinal))
        {
            score *= 0.30f;
        }

        return MathF.Max(0.01f, score);
    }

    private static float ScoreRunPlay(
        OffensePlayProfile play,
        CoachingTendencies tendencies,
        GameSituationAssessment situation,
        OpponentTendencyProfile? opponentProfile,
        string? lastCall)
    {
        float score = play.IsMisdirection ? 0.40f : 1.0f;

        if (situation.IsGoalLine || (situation.DistanceBucket == DistanceBucket.Short && situation.Down >= 3))
        {
            if (play.IsGoalLineRun)
            {
                score *= 3.40f;
            }
            else if (play.IsInsideRun)
            {
                score *= 1.80f;
            }
            else if (play.IsOutsideRun)
            {
                score *= 0.45f;
            }
        }
        else if (situation.IsBackedUp)
        {
            if (play.IsInsideRun || play.IsGoalLineRun)
            {
                score *= 2.00f;
            }
            else if (play.IsOutsideRun)
            {
                score *= 0.45f;
            }
        }
        else if (situation.Mode == SituationalMode.FourMinuteClockControl)
        {
            // Stay between the tackles to keep the clock moving.
            if (play.IsInsideRun || play.IsGoalLineRun)
            {
                score *= 2.10f;
            }
            else if (play.IsOutsideRun)
            {
                score *= 0.55f;
            }
        }
        else
        {
            // Open field: keep goal-line power occasional unless power-oriented team.
            if (play.IsGoalLineRun)
            {
                score *= tendencies.PassRate <= 0.45f ? 0.90f : 0.35f;
            }

            if (play.IsOutsideRun)
            {
                score *= 0.85f + 0.60f * tendencies.Aggression;
            }

            if (play.IsQbRun)
            {
                score *= 0.55f + 0.70f * tendencies.Aggression;
            }
        }

        // Against heavy blitzing fronts, outside runs and quick draws gain leverage.
        if (opponentProfile is { ObservedDefensePlays: >= 3 } &&
            opponentProfile.ObservedBlitzRate > 0.40f &&
            play.IsOutsideRun)
        {
            score *= 1f + 0.8f * opponentProfile.DefenseConfidence;
        }

        if (!situation.IsGoalLine &&
            string.Equals(play.Id, lastCall, StringComparison.Ordinal))
        {
            score *= 0.30f;
        }

        return MathF.Max(0.01f, score);
    }

    private static float EstimateExpectedOpponentPassRate(
        ExhibitionSnapshot snapshot,
        GameSituationAssessment defenseSituation,
        OpponentTendencyProfile? offenseProfile)
    {
        // Public situational baseline for what the offense is likely to do.
        float expected = (defenseSituation.Down, defenseSituation.DistanceBucket) switch
        {
            (1, _) => 0.50f,
            (2, DistanceBucket.Short) => 0.40f,
            (2, DistanceBucket.Medium) => 0.55f,
            (2, DistanceBucket.Long) => 0.70f,
            (3, DistanceBucket.Short) => 0.36f,
            (3, DistanceBucket.Medium) => 0.72f,
            (3, DistanceBucket.Long) => 0.88f,
            (4, DistanceBucket.Short) => 0.42f,
            (4, _) => 0.82f,
            _ => 0.52f
        };

        if (defenseSituation.IsGoalLine && defenseSituation.DistanceBucket == DistanceBucket.Short)
        {
            expected -= 0.14f;
        }

        // If defense is leading late in half/game, offense is likely passing.
        bool isLateHalfOrGame = defenseSituation.Quarter == 2 || defenseSituation.Quarter >= 4 || defenseSituation.IsOvertime;
        if (isLateHalfOrGame && defenseSituation.ScoreDifferential > 0 && defenseSituation.QuarterSecondsRemaining <= 120f)
        {
            expected += 0.28f;
        }

        // If defense is trailing late in Q4, offense is likely running clock.
        if ((defenseSituation.Quarter >= 4 || defenseSituation.IsOvertime) &&
            defenseSituation.ScoreDifferential < 0 &&
            defenseSituation.QuarterSecondsRemaining <= 240f)
        {
            expected -= 0.25f;
        }

        if (snapshot.DownDistance.IsTryAttempt)
        {
            expected = 0.50f;
        }

        // Blend with committed-history observation of this opponent.
        if (offenseProfile is { ObservedOffensePlays: > 0 })
        {
            float observedRate = defenseSituation.IsRedZone && offenseProfile.ObservedRedZonePlays >= 2
                ? offenseProfile.ObservedRedZonePassRate
                : offenseProfile.ObservedPassRate;
            float blend = 0.62f * offenseProfile.OffenseConfidence;
            expected = expected * (1f - blend) + observedRate * blend;
        }

        return Math.Clamp(expected, 0.08f, 0.96f);
    }

    private static float ScoreDefensePlay(
        DefensePlayProfile play,
        CoachingTendencies tendencies,
        GameSituationAssessment situation,
        float expectedOpponentPassRate,
        float observedDeepPassRate,
        string? lastCall)
    {
        float score = 1.0f;

        // Prevent shell override in late-game deep-pass / Hail Mary / 3rd-and-very-long situations.
        if (situation.IsPreventDefenseSituation)
        {
            if (play.IsPrevent)
            {
                score *= 7.50f;
            }
            else if (play.IsZoneCoverage && !play.IsBlitz)
            {
                score *= 2.20f;
            }
            else if (play.IsHeavyBox)
            {
                score *= 0.04f;
            }
            else if (play.IsBlitz)
            {
                score *= 0.15f;
            }
        }
        else if (situation.IsGoalLine || (situation.Down >= 3 && situation.DistanceBucket == DistanceBucket.Short))
        {
            // Goal line & short yardage: pack the box and play tight man.
            if (play.IsHeavyBox)
            {
                score *= 5.20f;
            }
            else if (play.IsManCoverage)
            {
                score *= 1.85f;
            }
            else if (play.IsPrevent)
            {
                score *= 0.03f;
            }
        }
        else
        {
            // Standard downs: match coverage shell and box count to expected pass vs run rate.
            float runThreat = 1f - expectedOpponentPassRate;

            if (play.IsHeavyBox)
            {
                // Tighten run defense strongly against heavy run teams, avoid heavy box vs Air Raid.
                score *= expectedOpponentPassRate < 0.42f
                    ? 1.50f + 5.50f * (0.42f - expectedOpponentPassRate)
                    : 0.12f;
            }
            else if (play.IsPrevent)
            {
                // Deploy deeper shell against high-pass / deep-shot offenses.
                bool deepAirThreat = expectedOpponentPassRate >= 0.68f ||
                    (expectedOpponentPassRate >= 0.58f && observedDeepPassRate >= 0.35f);
                score *= deepAirThreat
                    ? 1.20f + 4.50f * MathF.Max(0f, expectedOpponentPassRate - 0.58f) + 2.00f * MathF.Max(0f, observedDeepPassRate - 0.30f)
                    : 0.08f;
            }
            else if (play.IsZoneCoverage)
            {
                score *= 0.70f + 1.60f * expectedOpponentPassRate + 0.80f * observedDeepPassRate;
            }
            else if (play.IsManCoverage)
            {
                score *= 0.80f + 1.20f * runThreat;
            }

            // Blitz tendency from coaching profile.
            if (play.IsBlitz && !play.IsHeavyBox)
            {
                const float referenceBlitzRate = 0.30f;
                float blitzRate = Math.Clamp(tendencies.BlitzRate, 0.05f, 0.95f);
                float blitzFactor = (blitzRate / (1f - blitzRate)) /
                    (referenceBlitzRate / (1f - referenceBlitzRate));
                blitzFactor *= 1f + 0.35f * (tendencies.Aggression - 0.5f);
                if (situation.Down == 3 && situation.DistanceBucket != DistanceBucket.Short)
                {
                    blitzFactor *= 1.25f;
                }

                score *= blitzFactor;
            }
        }

        // Play variety unless locked into goal-line or prevent mode.
        if (!situation.IsGoalLine &&
            !situation.IsPreventDefenseSituation &&
            string.Equals(play.Id, lastCall, StringComparison.Ordinal))
        {
            score *= 0.40f;
        }

        return MathF.Max(0.01f, score);
    }

    private static KickIntent BuildFieldGoalIntent(float estimatedDistanceYards)
    {
        float power = estimatedDistanceYards < 34f ? 0.90f : 1.0f;
        float elevation = estimatedDistanceYards > 50f ? 0.62f : 0.70f;
        return new KickIntent(KickKind.FieldGoal, power, 0f, elevation);
    }

    private static KickIntent BuildPuntIntent(float losYards, KickerAttributes punter, ref SplitMix64 rng)
    {
        float yardsToGoal = MathF.Max(1f, 100f - losYards);
        float maxSpeed = 20f + 14f * punter.LegStrength;

        float power;
        float elevation;
        if (losYards < 48f)
        {
            // Deep field-flip punt with strong hang time.
            power = Math.Clamp(31.2f / maxSpeed, 0.86f, 0.98f);
            elevation = 0.98f;
        }
        else
        {
            // Pin-deep pooch punt targeting the opponent 8-12 yard line to avoid touchbacks.
            float desiredTravel = Math.Clamp(yardsToGoal - 11f, 24f, 46f);
            float ratio = (desiredTravel - 24f) / 22f;
            float desiredSpeed = 23.5f + ratio * 7.2f;
            power = Math.Clamp(desiredSpeed / maxSpeed, 0.70f, 0.94f);
            elevation = 1.04f;
        }

        float aim = (float)((rng.NextUnitInterval(DrawSite.SituationalCoach, -1) - 0.5) * 0.14);
        return new KickIntent(KickKind.Punt, power, aim, elevation);
    }

    private static void AppendNormalizedGroup(
        List<(string Id, float Weight)> destination,
        List<(string Id, float Weight)> group,
        float groupProbabilityMass)
    {
        float sum = 0f;
        for (int i = 0; i < group.Count; i++)
        {
            sum += group[i].Weight;
        }

        float scale = sum > 0f ? groupProbabilityMass / sum : groupProbabilityMass / group.Count;
        for (int i = 0; i < group.Count; i++)
        {
            float normalized = sum > 0f ? group[i].Weight * scale : scale;
            destination.Add((group[i].Id, normalized));
        }
    }

    private static string SampleWeighted(List<(string Id, float Weight)> candidates, ulong seed)
    {
        double total = 0;
        for (int i = 0; i < candidates.Count; i++)
        {
            total += Math.Max(0.0, candidates[i].Weight);
        }

        var rng = new SplitMix64(seed);
        if (total <= 0)
        {
            return candidates[(int)(rng.Next(DrawSite.SituationalCoach, -1) % (ulong)candidates.Count)].Id;
        }

        double draw = rng.NextUnitInterval(DrawSite.SituationalCoach, -1) * total;
        double cumulative = 0;
        for (int i = 0; i < candidates.Count; i++)
        {
            cumulative += Math.Max(0.0, candidates[i].Weight);
            if (draw < cumulative)
            {
                return candidates[i].Id;
            }
        }

        return candidates[^1].Id;
    }

    private TeamDefinition TeamOf(TeamSide team) => team == TeamSide.Home ? _homeTeam : _awayTeam;
    private KickerAttributes KickerOf(TeamSide team) => team == TeamSide.Home ? _homeKicker : _awayKicker;
    private KickerAttributes PunterOf(TeamSide team) => team == TeamSide.Home ? _homePunter : _awayPunter;

    private OffensePlayProfile GetOffenseProfile(string playId)
    {
        if (_offenseProfiles.TryGetValue(playId, out OffensePlayProfile? profile))
        {
            return profile;
        }

        // Graceful fallback if choices includes an ID not in the pre-classified dictionary.
        bool isKneel = string.Equals(playId, "qb-kneel", StringComparison.OrdinalIgnoreCase);
        bool isSpike = string.Equals(playId, "qb-spike", StringComparison.OrdinalIgnoreCase);
        bool isRun = isKneel ||
            playId.Contains("zone", StringComparison.OrdinalIgnoreCase) ||
            playId.Contains("draw", StringComparison.OrdinalIgnoreCase) ||
            playId.Contains("sweep", StringComparison.OrdinalIgnoreCase) ||
            playId.Contains("power", StringComparison.OrdinalIgnoreCase);
        return new OffensePlayProfile(
            playId,
            isRun ? PlayKind.Run : PlayKind.Pass,
            isKneel,
            isSpike,
            playId.Contains("goal-line", StringComparison.OrdinalIgnoreCase) && isRun,
            isRun && !playId.Contains("outside", StringComparison.OrdinalIgnoreCase) && !playId.Contains("sweep", StringComparison.OrdinalIgnoreCase),
            isRun && (playId.Contains("outside", StringComparison.OrdinalIgnoreCase) || playId.Contains("sweep", StringComparison.OrdinalIgnoreCase)),
            playId.Contains("qb-", StringComparison.OrdinalIgnoreCase) && isRun && !isKneel,
            MaxRouteDepthMeters: 12f,
            AverageRouteDepthMeters: 9f,
            IsQuickPass: !isRun && !isSpike,
            IsDeepPass: playId.Contains("vertical", StringComparison.OrdinalIgnoreCase),
            SidelineRouteCount: playId.Contains("out", StringComparison.OrdinalIgnoreCase) ? 3 : 0,
            OutRouteCount: playId.Contains("out", StringComparison.OrdinalIgnoreCase) ? 3 : 0,
            MaxOutDepthMeters: 0f,
            IsMisdirection: false,
            IsRedZonePass: playId.Contains("redzone", StringComparison.OrdinalIgnoreCase) || playId.Contains("goal-line", StringComparison.OrdinalIgnoreCase),
            IsGoalLineSpecific: playId.Contains("goal-line", StringComparison.OrdinalIgnoreCase),
            Concepts: isRun ? OffenseConcepts.InsideRun : OffenseConcepts.QuickGame,
            Family: isRun ? OffenseFamily.InsideRun : OffenseFamily.QuickPass);
    }

    private DefensePlayProfile GetDefenseProfile(string playId)
    {
        if (_defenseProfiles.TryGetValue(playId, out DefensePlayProfile? profile))
        {
            return profile;
        }

        bool isPrevent = playId.Contains("prevent", StringComparison.OrdinalIgnoreCase) ||
            playId.Contains("cover4", StringComparison.OrdinalIgnoreCase);
        bool isHeavyBox = playId.Contains("goal-line", StringComparison.OrdinalIgnoreCase) ||
            playId.Contains("bear", StringComparison.OrdinalIgnoreCase);
        bool isBlitz = isHeavyBox || playId.Contains("blitz", StringComparison.OrdinalIgnoreCase);
        bool isZone = playId.Contains("cover2", StringComparison.OrdinalIgnoreCase) ||
            playId.Contains("cover3", StringComparison.OrdinalIgnoreCase) || isPrevent;
        return new DefensePlayProfile(
            playId,
            isZone,
            isHeavyBox ? 6 : isBlitz ? 5 : isPrevent ? 3 : 4,
            isBlitz,
            isHeavyBox,
            isPrevent ? 4 : 2,
            isPrevent ? 25f : 18f,
            isPrevent,
            !isZone,
            new CoverageLook(isPrevent ? ShellLook.Prevent : isZone ? ShellLook.TwoHigh : ShellLook.SingleHigh,
                !isZone, isBlitz, SimPressure: false, isHeavyBox));
    }

    private static OffensePlayProfile ClassifyOffensePlay(string key, PlayDefinition play)
    {
        bool isKneel = string.Equals(play.Id, "qb-kneel", StringComparison.OrdinalIgnoreCase) ||
            (play.Kind == PlayKind.Run &&
             play.Assignments.Any(static a => a.Slot == 0 && a.Kind == AssignmentKind.Carry && a.DepthMeters < 0f));

        bool hasRoutes = play.Assignments.Any(static a => a.Kind is AssignmentKind.PassRoute or AssignmentKind.CheckRelease);
        bool isSpike = string.Equals(play.Id, "qb-spike", StringComparison.OrdinalIgnoreCase) ||
            (play.Kind == PlayKind.Pass && !hasRoutes);

        int tightEndOrFullbackCount = play.Slots.Count(static s =>
            s.Role is PositionRole.TightEnd or PositionRole.Fullback);

        float maxRouteDepth = 0f;
        float routeDepthSum = 0f;
        int routeCount = 0;
        int sidelineRouteCount = 0;
        int outRouteCount = 0;
        float maxOutDepth = 0f;

        foreach (PlayAssignment assignment in play.Assignments)
        {
            if (assignment.Kind == AssignmentKind.PassRoute && assignment.DepthMeters > 0f)
            {
                routeCount++;
                routeDepthSum += assignment.DepthMeters;
                if (assignment.DepthMeters > maxRouteDepth)
                {
                    maxRouteDepth = assignment.DepthMeters;
                }

                if (assignment.Route == RouteKind.Out)
                {
                    sidelineRouteCount++;
                    outRouteCount++;
                    maxOutDepth = MathF.Max(maxOutDepth, assignment.DepthMeters);
                }
                else if (assignment.Route == RouteKind.Corner)
                {
                    sidelineRouteCount++;
                }
            }
        }

        float avgRouteDepth = routeCount > 0 ? routeDepthSum / routeCount : 0f;

        int handoffSlot = OffenseCoordination.HandoffSlot(play);
        PlayAssignment? carryAssignment = play.Assignments
            .FirstOrDefault(a => a.Kind == AssignmentKind.Carry && a.Slot == handoffSlot)
            ?? play.Assignments.FirstOrDefault(static a => a.Kind == AssignmentKind.Carry);

        bool isRun = play.Kind == PlayKind.Run;
        bool isGoalLineSpecific = play.Id.Contains("goal-line", StringComparison.OrdinalIgnoreCase);
        bool isGoalLineRun = isRun && !isKneel && (isGoalLineSpecific || tightEndOrFullbackCount >= 3);
        // Perimeter runs only. Power and counter hit off tackle and remain short-yardage calls.
        bool isOutsideRun = isRun && !isKneel && carryAssignment is not null &&
            MathF.Abs(carryAssignment.ZoneCenter.Y) > 5f;
        bool isInsideRun = isRun && !isKneel && !isOutsideRun;
        bool isQbRun = isRun && !isKneel &&
            handoffSlot < 0;

        bool isPass = play.Kind == PlayKind.Pass && !isSpike;
        bool isDeepPass = isPass && (maxRouteDepth >= 18f || avgRouteDepth >= 14f);
        bool isQuickPass = isPass && !isDeepPass && avgRouteDepth <= 10.5f;
        bool isRedZonePass = isPass &&
            (isGoalLineSpecific ||
             play.Id.Contains("redzone", StringComparison.OrdinalIgnoreCase) ||
             (maxRouteDepth <= 12f && avgRouteDepth <= 9f));

        (OffenseConcepts concepts, OffenseFamily family) = CallConcepts.ClassifyOffense(play);
        return new OffensePlayProfile(
            key,
            play.Kind,
            isKneel,
            isSpike,
            isGoalLineRun,
            isInsideRun,
            isOutsideRun,
            isQbRun,
            maxRouteDepth,
            avgRouteDepth,
            isQuickPass,
            isDeepPass,
            sidelineRouteCount,
            outRouteCount,
            maxOutDepth,
            handoffSlot > 1,
            isRedZonePass,
            isGoalLineSpecific,
            concepts,
            family);
    }

    private static DefensePlayProfile ClassifyDefensePlay(string key, PlayDefinition play)
    {
        int rushers = 0;
        int manDefenders = 0;
        int deepDefenders = 0;
        float maxZoneDepth = 0f;

        foreach (PlayAssignment assignment in play.Assignments)
        {
            switch (assignment.Kind)
            {
                case AssignmentKind.Rush:
                    rushers++;
                    break;
                case AssignmentKind.ManCover:
                    manDefenders++;
                    break;
                case AssignmentKind.ZoneCover:
                    if (assignment.DepthMeters > maxZoneDepth)
                    {
                        maxZoneDepth = assignment.DepthMeters;
                    }

                    if (assignment.DepthMeters >= 15f)
                    {
                        deepDefenders++;
                    }

                    break;
            }
        }

        int frontSevenCount = play.Slots.Count(static s =>
            s.Role is PositionRole.End or PositionRole.DefensiveTackle or PositionRole.Linebacker);

        bool isBlitz = rushers >= 5;
        // Heavy run fronts are defined by personnel. A six-man nickel pressure is still a pressure call.
        bool isHeavyBox = frontSevenCount >= 8 ||
            play.Id.Contains("goal-line", StringComparison.OrdinalIgnoreCase) ||
            play.Id.Contains("bear", StringComparison.OrdinalIgnoreCase);
        bool isPrevent = rushers <= 3 ||
            (deepDefenders >= 4 && maxZoneDepth >= 19f) ||
            play.Id.Contains("prevent", StringComparison.OrdinalIgnoreCase);
        bool isMan = play.Shell == CoverageShell.Man || manDefenders >= 4;
        bool isZone = play.Shell is CoverageShell.Cover2 or CoverageShell.Cover3 ||
            (!play.Shell.HasValue && !isMan);

        return new DefensePlayProfile(
            key,
            isZone,
            rushers,
            isBlitz,
            isHeavyBox,
            deepDefenders,
            maxZoneDepth,
            isPrevent,
            isMan,
            CallConcepts.ClassifyDefense(play));
    }

    private static Dictionary<string, PlayDefinition> BuildPlayDictionary(
        IEnumerable<PlayDefinition> plays, string paramName)
    {
        ArgumentNullException.ThrowIfNull(plays, paramName);
        var map = new Dictionary<string, PlayDefinition>(StringComparer.Ordinal);
        foreach (PlayDefinition play in plays)
        {
            ArgumentNullException.ThrowIfNull(play);
            map[play.Id] = play;
        }

        return map;
    }

    private sealed record OffensePlayProfile(
        string Id,
        PlayKind Kind,
        bool IsKneel,
        bool IsSpike,
        bool IsGoalLineRun,
        bool IsInsideRun,
        bool IsOutsideRun,
        bool IsQbRun,
        float MaxRouteDepthMeters,
        float AverageRouteDepthMeters,
        bool IsQuickPass,
        bool IsDeepPass,
        int SidelineRouteCount,
        int OutRouteCount,
        float MaxOutDepthMeters,
        bool IsMisdirection,
        bool IsRedZonePass,
        bool IsGoalLineSpecific,
        OffenseConcepts Concepts,
        OffenseFamily Family);

    private sealed record DefensePlayProfile(
        string Id,
        bool IsZoneCoverage,
        int Rushers,
        bool IsBlitz,
        bool IsHeavyBox,
        int DeepDefenders,
        float MaxZoneDepthMeters,
        bool IsPrevent,
        bool IsManCoverage,
        CoverageLook Look)
    {
        public DefenseCallFamily Family => IsPrevent ? DefenseCallFamily.Prevent :
            IsHeavyBox ? DefenseCallFamily.HeavyBox :
            IsBlitz ? (IsZoneCoverage ? DefenseCallFamily.ZonePressure : DefenseCallFamily.ManPressure) :
            IsZoneCoverage ? DefenseCallFamily.Zone : DefenseCallFamily.Man;
    }

    private enum DefenseCallFamily
    {
        Prevent, HeavyBox, ZonePressure, ManPressure, Zone, Man
    }
}

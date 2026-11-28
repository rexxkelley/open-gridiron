// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics.CodeAnalysis;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;

namespace OpenGridiron.Simulation.Strategy;

/// <summary>Down-and-distance yardage classification.</summary>
public enum DistanceBucket
{
    [SuppressMessage("Naming", "CA1720", Justification = "Short is a standard football down-and-distance term.")]
    Short,
    Medium,
    [SuppressMessage("Naming", "CA1720", Justification = "Long is a standard football down-and-distance term.")]
    Long
}

/// <summary>Field-position zones measured from the offense's own goal line.</summary>
public enum FieldZone
{
    BackedUp,
    OwnTerritory,
    Midfield,
    OpponentTerritory,
    RedZone,
    GoalLine
}

/// <summary>High-level situational operating mode for play-calling and tempo.</summary>
public enum SituationalMode
{
    OpeningScript,
    Standard,
    TwoMinuteDrill,
    HurryUp,
    FourMinuteClockControl,
    VictoryKneel,
    ClockSpike,
    Desperation
}

/// <summary>Strategic 4th-down decision.</summary>
public enum FourthDownDecision
{
    Go,
    FieldGoal,
    Punt
}

/// <summary>Pure situational evaluation derived solely from public match state, coaching profile, and kicker ability.</summary>
public sealed record GameSituationAssessment(
    TeamSide Team,
    bool IsOffense,
    int ScoreDifferential,
    int Quarter,
    bool IsOvertime,
    float QuarterSecondsRemaining,
    float GameSecondsRemaining,
    int TeamTimeouts,
    int OpponentTimeouts,
    int Down,
    float YardsToGain,
    float YardsFromOwnGoal,
    float YardsToOpponentGoal,
    DistanceBucket DistanceBucket,
    FieldZone FieldZone,
    SituationalMode Mode,
    bool IsOpeningScript,
    bool IsRedZone,
    bool IsGoalLine,
    bool IsBackedUp,
    bool IsTwoMinuteOffense,
    bool IsHurryUp,
    bool ShouldKneel,
    bool ShouldSpike,
    bool IsPreventDefenseSituation,
    float EstimatedFieldGoalDistanceYards,
    float MaxFieldGoalRangeYards,
    float EstimatedFieldGoalMakeProbability,
    FourthDownDecision FourthDownDecision,
    TryOption TryDecision,
    bool ShouldAttemptOnsideKick,
    bool ShouldCallTimeout)
{
    /// <summary>True when offense should use legal no-huddle / hurry-up tempo on the next snap.</summary>
    public bool ShouldUseHurryUp { get; init; }

    /// <summary>Deterministic reason label explaining the 4th-down decision.</summary>
    public string FourthDownReason { get; init; } = string.Empty;

    /// <summary>Deterministic reason label explaining the timeout decision.</summary>
    public string TimeoutReason { get; init; } = string.Empty;

    /// <summary>Deterministic reason label explaining the tempo / hurry-up decision.</summary>
    public string TempoReason { get; init; } = string.Empty;

    /// <summary>Deterministic reason label explaining any clock-play override (kneel/spike).</summary>
    public string ClockPlayReason { get; init; } = string.Empty;

    /// <summary>True in the final two minutes of the second quarter, before halftime.</summary>
    public bool IsEndOfHalf { get; init; }

    /// <summary>True when the offense is protecting a lead in the fourth quarter or overtime.</summary>
    public bool IsProtectingLead { get; init; }
}

/// <summary>Structured, deterministic trace of one situational coaching decision.</summary>
public sealed record SituationalDecisionTrace(
    SimulationTick Tick,
    TeamSide Team,
    bool IsOffense,
    string Category,
    string Decision,
    string Reason,
    SituationalMode Mode,
    int ScoreDifferential,
    int Quarter,
    float QuarterSecondsRemaining,
    int Down,
    float YardsToGain,
    float YardsFromOwnGoal,
    int TeamTimeouts,
    int OpponentTimeouts,
    bool ClockRunning);

/// <summary>
/// Pure situational football evaluator. Computes down-and-distance buckets, field zones, clock-management
/// triggers (kneel, spike, two-minute, hurry-up, timeouts), 4th-down expected-value decisions, 2-point
/// conversion chart calls, and onside-kick triggers using only public snapshot facts.
/// </summary>
public static class GameSituationEvaluator
{
    private const float TicksPerSecond = ExhibitionMatch.TickRateHz;
    private const float FieldGoalAdditionalYards = 17f; // 10-yard end zone + 7-yard hold depth.
    private const float KickoffOpponentExpectedPoints = 0.80f;

    /// <summary>Evaluates the full football situation for <paramref name="team"/> from public state.</summary>
    public static GameSituationAssessment Evaluate(
        ExhibitionSnapshot snapshot,
        TeamSide team,
        CoachingTendencies tendencies,
        KickerAttributes? kicker = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(tendencies);
        if (!Enum.IsDefined(team))
        {
            throw new ArgumentOutOfRangeException(nameof(team));
        }

        tendencies.Validate();
        KickerAttributes activeKicker = kicker ?? KickerAttributes.Reference;
        activeKicker.Validate();

        bool isOffense = snapshot.Possession == team;
        int teamScore = team == TeamSide.Home ? snapshot.Score.HomeScore : snapshot.Score.AwayScore;
        int oppScore = team == TeamSide.Home ? snapshot.Score.AwayScore : snapshot.Score.HomeScore;
        int scoreDiff = teamScore - oppScore;

        int teamTimeouts = team == TeamSide.Home ? snapshot.Score.HomeTimeouts : snapshot.Score.AwayTimeouts;
        int oppTimeouts = team == TeamSide.Home ? snapshot.Score.AwayTimeouts : snapshot.Score.HomeTimeouts;

        GameClockState clock = snapshot.GameClock;
        float quarterSeconds = clock.RemainingTicks / TicksPerSecond;
        float quarterLengthSeconds = clock.QuarterLengthTicks > 0
            ? clock.QuarterLengthTicks / TicksPerSecond
            : snapshot.Config.Ruleset.QuarterLengthSeconds;
        float gameSeconds = clock.IsOvertime
            ? quarterSeconds
            : MathF.Max(0, 4 - clock.Quarter) * quarterLengthSeconds + quarterSeconds;

        DownDistanceState down = snapshot.DownDistance;
        float los = Math.Clamp(down.LineOfScrimmageYardsFromOwnGoal, 0f, 100f);
        float yardsToGoal = MathF.Max(0f, 100f - los);

        DistanceBucket distanceBucket = ClassifyDistance(down.YardsToGain);
        FieldZone fieldZone = ClassifyFieldZone(los);
        bool isBackedUp = los <= 10f;
        bool isRedZone = los >= 80f;
        bool isGoalLine = los >= 95f;

        bool isOpeningScript = isOffense &&
            !down.IsKickoff &&
            !down.IsTryAttempt &&
            clock.Quarter == 1 &&
            !clock.IsOvertime &&
            snapshot.PlayNumber < 8 &&
            snapshot.DriveNumber <= 2 &&
            Math.Abs(scoreDiff) <= 7;

        bool isLateHalfOrGame = clock.Quarter == 2 || clock.Quarter >= 4 || clock.IsOvertime;
        bool isQ4OrOt = clock.Quarter >= 4 || clock.IsOvertime;
        bool isQ2 = clock.Quarter == 2 && !clock.IsOvertime;
        bool isEndOfHalf = isQ2 && quarterSeconds <= 120f;
        bool isTwoMinuteOffense = isOffense &&
            !down.IsKickoff &&
            !down.IsTryAttempt &&
            isLateHalfOrGame &&
            quarterSeconds <= 120f &&
            (scoreDiff <= 0 || (isQ2 && los >= 38f && quarterSeconds <= 90f && (teamTimeouts >= 1 || tendencies.Aggression >= 0.50f)));

        bool isDesperation = isOffense &&
            !down.IsKickoff &&
            !down.IsTryAttempt &&
            isQ4OrOt &&
            scoreDiff < 0 &&
            (quarterSeconds <= 60f || (scoreDiff <= -9 && quarterSeconds <= 180f));

        int timeoutDeficit = Math.Max(0, 3 - teamTimeouts);
        bool isLateTrailingHurryUp = isOffense &&
            !down.IsKickoff &&
            !down.IsTryAttempt &&
            ((isQ4OrOt && scoreDiff is >= -8 and < 0 && quarterSeconds <= 180f + timeoutDeficit * 15f) ||
             (isQ4OrOt && scoreDiff <= -9 && quarterSeconds <= 420f) ||
             (clock.Quarter >= 3 && scoreDiff <= -15) ||
             (clock.Quarter >= 3 && scoreDiff < 0 && tendencies.Tempo >= 0.72f));

        bool isHurryUp = isOffense &&
            !down.IsKickoff &&
            !down.IsTryAttempt &&
            !(isQ4OrOt && scoreDiff > 0) &&
            (isTwoMinuteOffense || isDesperation || isLateTrailingHurryUp);

        bool isFourMinuteClockControl = isOffense &&
            !down.IsKickoff &&
            !down.IsTryAttempt &&
            isQ4OrOt &&
            scoreDiff > 0 &&
            quarterSeconds <= 300f;

        bool shouldKneel = EvaluateKneel(snapshot, isOffense, scoreDiff, oppTimeouts, quarterSeconds, los);
        bool shouldSpike = !shouldKneel &&
            EvaluateSpike(snapshot, isOffense, scoreDiff, teamTimeouts, quarterSeconds, los);
        string clockPlayReason = shouldKneel ? "victory-kneel-clinch"
            : shouldSpike ? "two-minute-spike-zero-timeouts"
            : "none";

        bool isPreventDefense = !isOffense &&
            !down.IsKickoff &&
            !down.IsTryAttempt &&
            EvaluatePreventDefense(snapshot, scoreDiff, quarterSeconds, los);

        SituationalMode mode = shouldKneel ? SituationalMode.VictoryKneel
            : shouldSpike ? SituationalMode.ClockSpike
            : isDesperation ? SituationalMode.Desperation
            : isTwoMinuteOffense ? SituationalMode.TwoMinuteDrill
            : isHurryUp ? SituationalMode.HurryUp
            : isFourMinuteClockControl ? SituationalMode.FourMinuteClockControl
            : isOpeningScript ? SituationalMode.OpeningScript
            : SituationalMode.Standard;

        float fgDistance = yardsToGoal + FieldGoalAdditionalYards;
        float maxFgRange = EstimateMaxFieldGoalRangeYards(activeKicker);
        float fgMakeProb = EstimateFieldGoalMakeProbability(fgDistance, activeKicker);

        (FourthDownDecision fourthDown, string fourthDownReason) = EvaluateFourthDown(
            snapshot, scoreDiff, teamTimeouts, oppTimeouts, quarterSeconds, los, down.YardsToGain,
            tendencies, activeKicker, fgDistance, maxFgRange, fgMakeProb);

        TryOption tryDecision = EvaluateTryOption(snapshot, scoreDiff, quarterSeconds, tendencies);
        bool shouldOnside = EvaluateOnsideKick(snapshot, team, scoreDiff, quarterSeconds);
        (bool shouldTimeout, string timeoutReason) = EvaluateTimeout(
            snapshot, team, isOffense, scoreDiff, teamTimeouts, quarterSeconds, los,
            fgDistance, maxFgRange, shouldKneel);

        bool fourthDownWantsKick = down.Down == 4 && fourthDown != FourthDownDecision.Go;
        bool shouldUseHurryUp = isOffense &&
            !down.IsKickoff &&
            !down.IsTryAttempt &&
            clock.Running &&
            clock.RemainingTicks > 0 &&
            !shouldKneel &&
            !shouldTimeout &&
            !fourthDownWantsKick &&
            (shouldSpike || isHurryUp);

        string tempoReason = shouldKneel ? "victory-kneel"
            : shouldUseHurryUp && shouldSpike ? "clock-spike-hurry-up"
            : shouldUseHurryUp && isDesperation ? "desperation-hurry-up"
            : shouldUseHurryUp && isTwoMinuteOffense ? "two-minute-drill-hurry-up"
            : shouldUseHurryUp ? "trailing-late-hurry-up"
            : isFourMinuteClockControl ? "four-minute-clock-control"
            : !clock.Running && isHurryUp ? "clock-stopped-huddle-allowed"
            : "standard";

        return new GameSituationAssessment(
            team,
            isOffense,
            scoreDiff,
            clock.Quarter,
            clock.IsOvertime,
            quarterSeconds,
            gameSeconds,
            teamTimeouts,
            oppTimeouts,
            down.Down,
            down.YardsToGain,
            los,
            yardsToGoal,
            distanceBucket,
            fieldZone,
            mode,
            isOpeningScript,
            isRedZone,
            isGoalLine,
            isBackedUp,
            isTwoMinuteOffense,
            isHurryUp,
            shouldKneel,
            shouldSpike,
            isPreventDefense,
            fgDistance,
            maxFgRange,
            fgMakeProb,
            fourthDown,
            tryDecision,
            shouldOnside,
            shouldTimeout)
        {
            ShouldUseHurryUp = shouldUseHurryUp,
            FourthDownReason = fourthDownReason,
            TimeoutReason = timeoutReason,
            TempoReason = tempoReason,
            ClockPlayReason = clockPlayReason,
            IsEndOfHalf = isEndOfHalf,
            IsProtectingLead = isFourMinuteClockControl
        };
    }

    /// <summary>Determines whether <paramref name="team"/> should call a timeout in the current state.</summary>
    public static bool ShouldCallTimeout(
        ExhibitionSnapshot snapshot,
        TeamSide team,
        CoachingTendencies? tendencies = null,
        KickerAttributes? kicker = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!Enum.IsDefined(team))
        {
            throw new ArgumentOutOfRangeException(nameof(team));
        }

        CoachingTendencies activeTendencies = tendencies ?? new CoachingTendencies();
        KickerAttributes activeKicker = kicker ?? KickerAttributes.Reference;
        return Evaluate(snapshot, team, activeTendencies, activeKicker).ShouldCallTimeout;
    }

    /// <summary>Determines whether <paramref name="team"/> should use no-huddle / hurry-up tempo.</summary>
    public static bool ShouldUseHurryUp(
        ExhibitionSnapshot snapshot,
        TeamSide team,
        CoachingTendencies? tendencies = null,
        KickerAttributes? kicker = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!Enum.IsDefined(team))
        {
            throw new ArgumentOutOfRangeException(nameof(team));
        }

        CoachingTendencies activeTendencies = tendencies ?? new CoachingTendencies();
        KickerAttributes activeKicker = kicker ?? KickerAttributes.Reference;
        return Evaluate(snapshot, team, activeTendencies, activeKicker).ShouldUseHurryUp;
    }

    /// <summary>Classifies yards-to-gain into short (&lt;= 2.5), medium (2.5–6.5), or long (&gt; 6.5).</summary>
    public static DistanceBucket ClassifyDistance(float yardsToGain) =>
        yardsToGain <= 2.5f ? DistanceBucket.Short
        : yardsToGain <= 6.5f ? DistanceBucket.Medium
        : DistanceBucket.Long;

    /// <summary>Classifies field position from the offense's own goal line.</summary>
    public static FieldZone ClassifyFieldZone(float yardsFromOwnGoal) =>
        yardsFromOwnGoal <= 10f ? FieldZone.BackedUp
        : yardsFromOwnGoal < 45f ? FieldZone.OwnTerritory
        : yardsFromOwnGoal < 60f ? FieldZone.Midfield
        : yardsFromOwnGoal < 80f ? FieldZone.OpponentTerritory
        : yardsFromOwnGoal < 95f ? FieldZone.RedZone
        : FieldZone.GoalLine;

    /// <summary>Estimates the realistic maximum field-goal distance (in yards) for a kicker.</summary>
    public static float EstimateMaxFieldGoalRangeYards(KickerAttributes kicker)
    {
        ArgumentNullException.ThrowIfNull(kicker);
        kicker.Validate();
        return 34f + 30f * kicker.LegStrength;
    }

    /// <summary>Estimates make probability for a field goal of <paramref name="distanceYards"/>.</summary>
    public static float EstimateFieldGoalMakeProbability(float distanceYards, KickerAttributes kicker)
    {
        ArgumentNullException.ThrowIfNull(kicker);
        kicker.Validate();

        float maxRange = EstimateMaxFieldGoalRangeYards(kicker);
        if (distanceYards > maxRange + 5f)
        {
            return 0f;
        }

        // Smooth distance decay calibrated to KickingPhysicsTests reference curve.
        float baseProb = distanceYards <= 25f
            ? 0.97f
            : distanceYards <= 45f
                ? 0.97f - (distanceYards - 25f) * 0.0085f
                : distanceYards <= 55f
                    ? 0.80f - (distanceYards - 45f) * 0.014f
                    : 0.66f - (distanceYards - 55f) * 0.045f;

        float accuracyAdjust = (kicker.Accuracy - 0.83f) * 0.45f + (kicker.Consistency - 0.81f) * 0.20f;
        float legAdjust = distanceYards > 42f ? (kicker.LegStrength - 0.78f) * 0.75f : 0f;

        if (distanceYards > maxRange)
        {
            float overRangePenalty = (distanceYards - maxRange) * 0.14f;
            return Math.Clamp(baseProb + accuracyAdjust + legAdjust - overRangePenalty, 0f, 0.99f);
        }

        return Math.Clamp(baseProb + accuracyAdjust + legAdjust, 0.02f, 0.99f);
    }

    private static bool EvaluateKneel(
        ExhibitionSnapshot snapshot,
        bool isOffense,
        int scoreDiff,
        int opponentTimeouts,
        float quarterSeconds,
        float los)
    {
        DownDistanceState down = snapshot.DownDistance;
        GameClockState clock = snapshot.GameClock;
        if (!isOffense || down.IsKickoff || down.IsTryAttempt || scoreDiff <= 0 || down.Down >= 4)
        {
            return false;
        }

        if (clock.Quarter < 4 && !clock.IsOvertime)
        {
            return false;
        }

        int kneelsAvailable = Math.Max(0, 4 - down.Down);
        if (los < MathF.Max(3f, 2f + kneelsAvailable * 1.75f))
        {
            return false;
        }

        int twoMinSeconds = snapshot.Config.Ruleset.TwoMinuteWarningSeconds;
        int twoMinTicks = twoMinSeconds * ExhibitionMatch.TickRateHz;
        bool warningPending = !clock.TwoMinuteWarningTriggered &&
            clock.QuarterLengthTicks > twoMinTicks &&
            quarterSeconds > twoMinSeconds;
        if (warningPending)
        {
            return false;
        }

        int burnableKneels = Math.Max(0, kneelsAvailable - opponentTimeouts);
        if (burnableKneels <= 0)
        {
            return false;
        }

        int playClockSeconds = Math.Max(1, snapshot.Config.Ruleset.StandardPlayClockSeconds);
        int safeSecondsPerKneel = clock.Running ? playClockSeconds : Math.Max(1, playClockSeconds - 2);
        return quarterSeconds <= burnableKneels * safeSecondsPerKneel;
    }

    private static bool EvaluateSpike(
        ExhibitionSnapshot snapshot,
        bool isOffense,
        int scoreDiff,
        int teamTimeouts,
        float quarterSeconds,
        float los)
    {
        DownDistanceState down = snapshot.DownDistance;
        GameClockState clock = snapshot.GameClock;
        if (!isOffense || down.IsKickoff || down.IsTryAttempt)
        {
            return false;
        }

        bool isQ2 = clock.Quarter == 2 && !clock.IsOvertime;
        bool isQ4OrOt = clock.Quarter >= 4 || clock.IsOvertime;
        if (!isQ2 && !isQ4OrOt)
        {
            return false;
        }

        bool validScoreForSpike = scoreDiff <= 0 || (isQ2 && los >= 50f && quarterSeconds <= 22f);
        return validScoreForSpike &&
            clock.Running &&
            teamTimeouts == 0 &&
            down.Down < 4 &&
            quarterSeconds is > 2f and <= 35f;
    }

    private static bool EvaluatePreventDefense(
        ExhibitionSnapshot snapshot,
        int defenseScoreDiff,
        float quarterSeconds,
        float offenseLos)
    {
        GameClockState clock = snapshot.GameClock;
        DownDistanceState down = snapshot.DownDistance;
        bool isLateHalfOrGame = clock.Quarter == 2 || clock.Quarter >= 4 || clock.IsOvertime;

        if (isLateHalfOrGame && defenseScoreDiff > 0 && quarterSeconds <= 90f && offenseLos < 78f)
        {
            return true;
        }

        if (down.Down >= 3 && down.YardsToGain >= 12f && offenseLos < 80f)
        {
            return true;
        }

        return false;
    }

    private static (FourthDownDecision Decision, string Reason) EvaluateFourthDown(
        ExhibitionSnapshot snapshot,
        int scoreDiff,
        int teamTimeouts,
        int oppTimeouts,
        float quarterSeconds,
        float los,
        float yardsToGain,
        CoachingTendencies tendencies,
        KickerAttributes kicker,
        float fgDistance,
        float maxFgRange,
        float fgMakeProb)
    {
        GameClockState clock = snapshot.GameClock;
        bool isQ4OrOt = clock.Quarter >= 4 || clock.IsOvertime;
        int timeoutDeficit = Math.Max(0, 3 - teamTimeouts);

        // Late-game trailing overrides weighted by score margin and remaining timeouts.
        if (isQ4OrOt && scoreDiff < 0)
        {
            if (scoreDiff is >= -3 and <= -1 && quarterSeconds <= 150f + timeoutDeficit * 20f)
            {
                if (fgDistance <= maxFgRange + 2f)
                {
                    return (FourthDownDecision.FieldGoal, "late-trailing-fg-ties-or-leads");
                }

                if (los < 30f && yardsToGain > 7f && teamTimeouts >= 2 && quarterSeconds > 150f)
                {
                    return (FourthDownDecision.Punt, "late-trailing-punt-with-timeouts");
                }

                return (FourthDownDecision.Go, "late-trailing-go-out-of-fg-range");
            }

            if (scoreDiff is >= -8 and <= -4 && quarterSeconds <= 180f + timeoutDeficit * 25f)
            {
                if (los < 30f && yardsToGain > 8f && teamTimeouts >= 2 && quarterSeconds > 180f)
                {
                    return (FourthDownDecision.Punt, "late-trailing-punt-with-timeouts");
                }

                // A field goal neither ties nor takes the lead; must go for it.
                return (FourthDownDecision.Go, "late-trailing-go-need-td");
            }

            if (scoreDiff is >= -11 and <= -9 && quarterSeconds <= 300f)
            {
                float minTimeForSecondPossession = 75f + Math.Max(0, 2 - teamTimeouts) * 18f;
                if (quarterSeconds >= minTimeForSecondPossession && fgDistance <= maxFgRange - 1f)
                {
                    return (FourthDownDecision.FieldGoal, "late-trailing-two-score-fg");
                }

                if (quarterSeconds <= 240f)
                {
                    return (FourthDownDecision.Go, "late-trailing-two-score-go");
                }
            }

            if (scoreDiff <= -12 && (quarterSeconds <= 300f || (scoreDiff <= -15 && quarterSeconds <= 360f)))
            {
                return (FourthDownDecision.Go, "late-trailing-multi-score-go");
            }
        }

        // Walk-off tied game in final seconds of Q4/OT.
        if (isQ4OrOt && scoreDiff == 0 && quarterSeconds <= 45f)
        {
            if (fgDistance <= maxFgRange + 2f)
            {
                return (FourthDownDecision.FieldGoal, "late-tied-walkoff-fg");
            }

            if (los >= 55f && yardsToGain <= 4f)
            {
                return (FourthDownDecision.Go, "late-tied-walkoff-go");
            }
        }

        // End of first half (Q2): take points or Hail Mary rather than punting.
        if (clock.Quarter == 2 && !clock.IsOvertime)
        {
            if (quarterSeconds <= 20f)
            {
                if (fgDistance <= maxFgRange + 2f)
                {
                    return (FourthDownDecision.FieldGoal, "half-ending-fg");
                }

                if (los >= 48f)
                {
                    return (FourthDownDecision.Go, "half-ending-hail-mary-go");
                }
            }
            else if (quarterSeconds <= 45f && fgDistance <= maxFgRange + 1f && fgMakeProb >= 0.45f)
            {
                return (FourthDownDecision.FieldGoal, "half-ending-fg");
            }
        }

        // Standard expected-points model across Go, FieldGoal, and Punt.
        float pConvert = EstimateFourthDownConversionProbability(yardsToGain, los);
        float convertedSpot = MathF.Min(100f, los + MathF.Max(yardsToGain, 2f));
        float successEp = convertedSpot >= 100f
            ? 6.95f - KickoffOpponentExpectedPoints
            : ExpectedPointsAtSpot(convertedSpot);
        float failEp = -ExpectedPointsAtSpot(100f - los);
        float aggressionBias = (tendencies.FourthDownAggression - 0.35f) * 1.15f;
        bool sealWinGo = isQ4OrOt && scoreDiff is >= 1 and <= 8 &&
            quarterSeconds <= 115f && oppTimeouts == 0 && yardsToGain <= 2f && los >= 50f;
        float lateLeadGoAdjust = sealWinGo ? 2.20f : 0f;
        float evGo = pConvert * successEp + (1f - pConvert) * failEp + aggressionBias + lateLeadGoAdjust;

        float evFg = float.NegativeInfinity;
        if (fgDistance <= maxFgRange + 1f && fgMakeProb >= 0.38f)
        {
            float missOpponentSpot = Math.Clamp(100f - MathF.Max(0f, los - 7f), 20f, 99f);
            float fgMakeEp = snapshot.Config.Ruleset.FieldGoalPoints - KickoffOpponentExpectedPoints;
            float fgMissEp = -ExpectedPointsAtSpot(missOpponentSpot);
            float lateLeadFgBonus = isQ4OrOt && scoreDiff is >= 1 and <= 6 && quarterSeconds <= 180f ? 0.65f : 0f;
            evFg = fgMakeProb * fgMakeEp + (1f - fgMakeProb) * fgMissEp + lateLeadFgBonus;
        }

        float evPunt = EstimatePuntExpectedValue(los, snapshot.Config.Ruleset.ScrimmageTouchbackYards);

        if (evFg >= evGo && evFg >= evPunt)
        {
            return (FourthDownDecision.FieldGoal, "ev-fg");
        }

        if (evGo >= evPunt)
        {
            return (FourthDownDecision.Go, sealWinGo ? "late-leading-seal-win-go" : "ev-go");
        }

        return (FourthDownDecision.Punt, "ev-punt");
    }

    private static float EstimateFourthDownConversionProbability(float yardsToGain, float los)
    {
        float baseProb = 0.80f / (1f + 0.22f * MathF.Max(0f, yardsToGain));
        if (los >= 95f)
        {
            baseProb *= 0.88f;
        }

        return Math.Clamp(baseProb, 0.06f, 0.78f);
    }

    private static float EstimatePuntExpectedValue(float los, int touchbackYards)
    {
        float netPuntYards = los < 50f ? 42f : los < 65f ? 36f : 28f;
        float landingOwnYards = los + netPuntYards;
        float opponentStartYards = landingOwnYards >= 98f
            ? touchbackYards
            : Math.Clamp(100f - landingOwnYards, 6f, 80f);
        return -ExpectedPointsAtSpot(opponentStartYards);
    }

    private static float ExpectedPointsAtSpot(float ownYards)
    {
        float y = Math.Clamp(ownYards, 1f, 99f);
        if (y <= 20f)
        {
            return Lerp(-1.2f, 0.6f, (y - 1f) / 19f);
        }

        if (y <= 50f)
        {
            return Lerp(0.6f, 2.0f, (y - 20f) / 30f);
        }

        if (y <= 70f)
        {
            return Lerp(2.0f, 3.5f, (y - 50f) / 20f);
        }

        if (y <= 85f)
        {
            return Lerp(3.5f, 4.7f, (y - 70f) / 15f);
        }

        if (y <= 95f)
        {
            return Lerp(4.7f, 5.6f, (y - 85f) / 10f);
        }

        return Lerp(5.6f, 6.1f, (y - 95f) / 4f);
    }

    private static TryOption EvaluateTryOption(
        ExhibitionSnapshot snapshot,
        int scoreDiffAfterTouchdown,
        float quarterSeconds,
        CoachingTendencies tendencies)
    {
        GameClockState clock = snapshot.GameClock;
        bool isFirstHalf = !clock.IsOvertime && clock.Quarter <= 2;
        if (isFirstHalf)
        {
            return TryOption.ExtraPoint;
        }

        bool isQ4OrOt = clock.IsOvertime || clock.Quarter >= 4;
        bool isLateQ3 = clock.Quarter == 3 && quarterSeconds <= 300f;

        if (isQ4OrOt)
        {
            return scoreDiffAfterTouchdown switch
            {
                -2 or -5 or -10 or -11 or -12 or -15 => TryOption.TwoPoint,
                1 or 4 or 5 or 12 => TryOption.TwoPoint,
                -1 when quarterSeconds <= 45f && tendencies.FourthDownAggression >= 0.65f => TryOption.TwoPoint,
                _ => TryOption.ExtraPoint
            };
        }

        if (isLateQ3)
        {
            return scoreDiffAfterTouchdown switch
            {
                -2 or -5 or -10 or -12 or 1 or 4 or 5 => TryOption.TwoPoint,
                _ => TryOption.ExtraPoint
            };
        }

        return TryOption.ExtraPoint;
    }

    private static bool EvaluateOnsideKick(
        ExhibitionSnapshot snapshot,
        TeamSide team,
        int scoreDiff,
        float quarterSeconds)
    {
        if (scoreDiff >= 0)
        {
            return false;
        }

        if (snapshot.DownDistance.IsKickoff && snapshot.KickingTeam.HasValue && snapshot.KickingTeam.Value != team)
        {
            return false;
        }

        GameClockState clock = snapshot.GameClock;
        if (clock.Quarter == 4 && !clock.IsOvertime)
        {
            return quarterSeconds <= 180f || (scoreDiff < -8 && quarterSeconds <= 300f);
        }

        if (clock.IsOvertime)
        {
            return quarterSeconds <= 120f;
        }

        return false;
    }

    private static (bool ShouldCall, string Reason) EvaluateTimeout(
        ExhibitionSnapshot snapshot,
        TeamSide team,
        bool isOffense,
        int scoreDiff,
        int teamTimeouts,
        float quarterSeconds,
        float los,
        float fgDistance,
        float maxFgRange,
        bool shouldKneel)
    {
        if (teamTimeouts <= 0)
        {
            return (false, "no-timeouts");
        }

        if (snapshot.Phase is not (ExhibitionPhase.BetweenPlays or ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap) ||
            snapshot.DownDistance.IsKickoff ||
            snapshot.DownDistance.IsTryAttempt)
        {
            return (false, "ineligible-phase");
        }

        GameClockState clock = snapshot.GameClock;
        bool isQ4OrOt = clock.Quarter >= 4 || clock.IsOvertime;
        bool isQ2 = clock.Quarter == 2 && !clock.IsOvertime;

        // Avoid delay-of-game penalty in close late-game or end-of-half situations.
        if (isOffense &&
            !shouldKneel &&
            snapshot.PlayClock.Running &&
            snapshot.PlayClock.RemainingTicks is > 0 and <= 90 &&
            (isQ4OrOt || isQ2) &&
            Math.Abs(scoreDiff) <= 14)
        {
            return (true, "offense-avoid-delay-of-game");
        }

        if (!clock.Running || quarterSeconds <= 2f)
        {
            return (false, "clock-stopped");
        }

        // Conserve timeouts just before the two-minute warning, which provides a free stoppage at 2:00.
        int twoMinSeconds = snapshot.Config.Ruleset.TwoMinuteWarningSeconds;
        int twoMinTicks = twoMinSeconds * ExhibitionMatch.TickRateHz;
        if ((isQ2 || isQ4OrOt) &&
            !clock.TwoMinuteWarningTriggered &&
            clock.QuarterLengthTicks > twoMinTicks &&
            quarterSeconds > twoMinSeconds &&
            quarterSeconds <= twoMinSeconds + 35f)
        {
            return (false, "conserve-before-two-minute-warning");
        }

        if (!isOffense)
        {
            // Defense calls timeout late in Q4/OT when trailing within two scores to preserve clock.
            if (isQ4OrOt && scoreDiff < 0 && scoreDiff >= -16)
            {
                float horizon = scoreDiff >= -8
                    ? MathF.Min(210f, 110f + teamTimeouts * 40f)
                    : MathF.Min(270f, 150f + teamTimeouts * 40f);
                return quarterSeconds <= horizon && quarterSeconds > 5f
                    ? (true, "defense-stop-clock-late-trailing")
                    : (false, "defense-conserve-timeout");
            }

            // Defense calls timeout late in Q2 to get the ball back before halftime.
            if (isQ2 &&
                scoreDiff <= 10 &&
                quarterSeconds is >= 18f and <= 110f &&
                (snapshot.DownDistance.Down >= 3 ||
                 (snapshot.DownDistance.Down == 2 && teamTimeouts >= 2 && quarterSeconds <= 75f)))
            {
                return (true, "defense-q2-preserve-possession");
            }

            return (false, "defense-conserve-timeout");
        }

        // Offense in Q2 or Q4/OT: stop clock to set up a field goal before time expires.
        bool canKickLateFg = (isQ2 || (isQ4OrOt && scoreDiff <= 0 && (scoreDiff >= -3 || quarterSeconds <= 10f))) &&
            fgDistance <= maxFgRange + 2f &&
            quarterSeconds <= 18f &&
            (snapshot.DownDistance.Down >= 3 || quarterSeconds <= 10f);
        if (canKickLateFg)
        {
            return (true, "offense-fg-setup");
        }

        // Save the clock on 4th down inside 20s when trailing/tied (or end of Q2).
        if ((isQ2 || (isQ4OrOt && scoreDiff <= 0)) &&
            snapshot.DownDistance.Down == 4 &&
            quarterSeconds <= 20f)
        {
            return (true, "offense-fourth-down-clock-save");
        }

        // Two-minute drill clock expenditure vs hurry-up timeout conservation.
        bool activeTwoMinuteDrive = (isQ4OrOt && scoreDiff <= 0) ||
            (isQ2 && (scoreDiff <= 0 || (scoreDiff <= 7 && los >= 40f)));
        if (activeTwoMinuteDrive && quarterSeconds <= 120f)
        {
            if (quarterSeconds <= 65f && (snapshot.DownDistance.Down >= 2 || quarterSeconds <= 35f))
            {
                return (true, "offense-two-minute-clock-stop");
            }

            return (false, "offense-conserve-timeout-for-hurry-up");
        }

        return (false, "offense-conserve-timeout");
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);
}

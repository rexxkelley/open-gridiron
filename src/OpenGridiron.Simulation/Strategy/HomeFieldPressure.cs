// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;

namespace OpenGridiron.Simulation.Strategy;

/// <summary>
/// Deterministic home-field pressure for one pre-snap scrimmage possession (OGR-FILM-24). Only the
/// visiting offense feels the crowd; a neutral site removes the edge. The model is deliberately
/// bounded: pressure raises a silent-count cost from zero to four tenths of a second, never draws
/// from a random stream, and reads only committed public facts.
/// </summary>
public sealed record HomeFieldPressureAssessment(
    TeamSide Offense,
    bool Applies,
    int Heat,
    int CadenceTicks,
    bool LateGame,
    bool OneScoreGame,
    bool PressureDown,
    bool LongYardage)
{
    /// <summary>The fixed play-clock cost applied to the visiting offense, in seconds.</summary>
    public float CadenceSeconds => CadenceTicks / (float)ExhibitionMatch.TickRateHz;

    /// <summary>Stable, human-readable explanation of the factors that produced this assessment.</summary>
    public string Reason
    {
        get
        {
            if (!Applies)
            {
                return "none";
            }

            var parts = new List<string>(4);
            if (LateGame)
            {
                parts.Add("late");
            }

            if (OneScoreGame)
            {
                parts.Add("one-score");
            }

            if (PressureDown)
            {
                parts.Add("pressure-down");
            }

            if (LongYardage)
            {
                parts.Add("long-yardage");
            }

            return string.Join('-', parts);
        }
    }
}

/// <summary>
/// Pure home-field pressure evaluator shared by the authoritative exhibition and the presentation
/// cue. Only a visiting offense in the second half or overtime pays the cadence cost; a home offense,
/// a neutral site, a kickoff, a try, or a non-pre-snap phase pays nothing.
/// </summary>
public static class HomeFieldPressureEvaluator
{
    /// <summary>Largest pressure tier the model can report.</summary>
    public const int MaxHeat = 3;

    /// <summary>Largest fixed play-clock cost in ticks (0.4 seconds at 60 Hz).</summary>
    public const int MaxCadenceTicks = 24;

    private const int HeatOneCadenceTicks = 6;
    private const int HeatTwoCadenceTicks = 12;
    private const int HeatThreeCadenceTicks = 24;
    private const int OneScoreMargin = 8;
    private const int PressureDown = 3;
    private const float LongYardage = 7f;

    /// <summary>Evaluates the committed snapshot handed to the HUD and to the authority.</summary>
    public static HomeFieldPressureAssessment Evaluate(ExhibitionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Evaluate(snapshot, snapshot.Config.NeutralSite);
    }

    /// <summary>Evaluates a snapshot at an explicit venue setting.</summary>
    public static HomeFieldPressureAssessment Evaluate(ExhibitionSnapshot snapshot, bool neutralSite)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return Evaluate(snapshot.Possession, snapshot.Score, snapshot.GameClock, snapshot.DownDistance,
            snapshot.Phase, neutralSite);
    }

    /// <summary>Evaluates the same formula from individual authoritative facts.</summary>
    public static HomeFieldPressureAssessment Evaluate(
        TeamSide offense,
        ScoreState score,
        GameClockState clock,
        DownDistanceState down,
        ExhibitionPhase phase,
        bool neutralSite = false)
    {
        ArgumentNullException.ThrowIfNull(score);
        if (!Enum.IsDefined(offense))
        {
            throw new ArgumentOutOfRangeException(nameof(offense));
        }

        if (!Enum.IsDefined(phase))
        {
            throw new ArgumentOutOfRangeException(nameof(phase));
        }

        bool lateGame = clock.IsOvertime || clock.Quarter >= 3;
        bool eligible = !neutralSite &&
            offense == TeamSide.Away &&
            phase == ExhibitionPhase.PreSnap &&
            !down.IsKickoff &&
            !down.IsTryAttempt &&
            lateGame;
        if (!eligible)
        {
            return new HomeFieldPressureAssessment(
                offense, Applies: false, Heat: 0, CadenceTicks: 0, LateGame: false,
                OneScoreGame: false, PressureDown: false, LongYardage: false);
        }

        int margin = Math.Abs(score.HomeScore - score.AwayScore);
        bool oneScoreGame = margin <= OneScoreMargin;
        bool pressureDown = down.Down >= PressureDown;
        bool longYardage = pressureDown && down.YardsToGain >= LongYardage;

        int heat = clock.IsOvertime || clock.Quarter >= 4 ? 2 : 1;
        if (oneScoreGame)
        {
            heat++;
        }

        if (pressureDown)
        {
            heat++;
        }

        if (longYardage)
        {
            heat++;
        }

        heat = Math.Min(heat, MaxHeat);
        int cadenceTicks = heat switch
        {
            1 => HeatOneCadenceTicks,
            2 => HeatTwoCadenceTicks,
            _ => HeatThreeCadenceTicks
        };

        return new HomeFieldPressureAssessment(
            offense, Applies: true, heat, cadenceTicks, lateGame, oneScoreGame, pressureDown, longYardage);
    }
}

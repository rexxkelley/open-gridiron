// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Strategy;

/// <summary>
/// The concept, matchup and game-film layers of the situational coach. Each layer is a bounded multiplier on
/// the situational score of a call, raised to the weight the team's <see cref="AiDifficultyProfile"/> gives it,
/// so a harder coach leans on football knowledge more and a rookie coach mostly follows its tendencies. Inputs
/// are public: the situation, both rosters' scouting grades, the opponent's coaching identity and the committed
/// film of this game. No layer sees an unrevealed call.
/// </summary>
public sealed partial class SituationalCoach
{
    private static readonly OffenseFamily[] RunFamilies = [OffenseFamily.InsideRun, OffenseFamily.PerimeterRun];

    private static readonly OffenseFamily[] PassFamilies =
        [OffenseFamily.QuickPass, OffenseFamily.Dropback, OffenseFamily.DeepPass, OffenseFamily.PlayAction];

    private static readonly OffenseFamily[] PassingCalls =
        [OffenseFamily.QuickPass, OffenseFamily.Dropback, OffenseFamily.PlayAction, OffenseFamily.Constraint];

    /// <summary>The scouting grades for one team's roster.</summary>
    public TeamStrengthProfile StrengthOf(TeamSide team) => team == TeamSide.Home ? _homeStrength : _awayStrength;

    private (OffenseConcepts Concepts, OffenseFamily Family)? FilmOffenseCall(string playId)
    {
        OffensePlayProfile profile = GetOffenseProfile(playId);
        return profile.IsKneel || profile.IsSpike ? null : (profile.Concepts, profile.Family);
    }

    private CoverageLook? FilmDefenseLook(string playId) => GetDefenseProfile(playId).Look;

    /// <summary>Scales how far the coach trusts observed tendencies by its difficulty; Pro keeps them as observed.</summary>
    private static OpponentTendencyProfile? Scouted(OpponentTendencyProfile? profile, AiDifficultyProfile difficulty) =>
        profile is null || difficulty.AdaptationWeight == 1f
            ? profile
            : profile with
            {
                OffenseConfidence = Math.Clamp(profile.OffenseConfidence * difficulty.AdaptationWeight, 0f, 1f),
                DefenseConfidence = Math.Clamp(profile.DefenseConfidence * difficulty.AdaptationWeight, 0f, 1f)
            };

    private OffenseCallContext BuildOffenseContext(
        TeamSide team, GameSituationAssessment situation, AiDifficultyProfile difficulty)
    {
        TeamSide defense = ScrimmageSpots.Other(team);
        TeamFilm film = _film.For(team);
        float runShare = film.Share(OffenseFamily.InsideRun, 0.25f) + film.Share(OffenseFamily.PerimeterRun, 0.17f);
        float runSuccess = film.SuccessRate(RunFamilies);
        float established = 0.5f + 0.8f * (runShare - 0.42f) + 0.8f * (runSuccess - 0.45f);
        established = 0.5f + (Math.Clamp(established, 0f, 1f) - 0.5f) * film.OffenseConfidence;
        return new OffenseCallContext(
            ExpectCoverage(team, situation, difficulty),
            StrengthOf(team).OffenseAgainst(StrengthOf(defense)),
            film,
            established);
    }

    private DefenseCallContext BuildDefenseContext(
        TeamSide team, GameSituationAssessment situation, float expectedPass, AiDifficultyProfile difficulty)
    {
        TeamSide offense = ScrimmageSpots.Other(team);
        return new DefenseCallContext(
            ExpectOffense(team, situation, expectedPass, difficulty),
            StrengthOf(offense).OffenseAgainst(StrengthOf(team)),
            _film.For(team),
            IsFinalSnapsWithLead(situation));
    }

    /// <summary>
    /// Protecting a lead with the half or game almost over: the only time a soft prevent shell is worth its
    /// cost. <see cref="GameSituationAssessment.ScoreDifferential"/> is from the defense's point of view.
    /// </summary>
    private static bool IsFinalSnapsWithLead(GameSituationAssessment situation) =>
        situation.ScoreDifferential > 0 && situation.QuarterSecondsRemaining <= 60f &&
        (situation.Quarter == 2 || situation.Quarter >= 4 || situation.IsOvertime);

    /// <summary>
    /// What the offense expects to see: a situational prior (down, distance, field and clock), scaled by the
    /// opponent's known pressure appetite, then blended toward the coverages that defense has shown in this game.
    /// </summary>
    private CoverageExpectation ExpectCoverage(
        TeamSide offense, GameSituationAssessment situation, AiDifficultyProfile difficulty)
    {
        TeamSide defense = ScrimmageSpots.Other(offense);
        float man = 0.35f, twoHigh = 0.42f, zero = 0.04f, blitz = 0.22f, sim = 0.12f, heavy = 0.04f, prevent = 0.02f;
        if (situation.Mode is SituationalMode.TwoMinuteDrill or SituationalMode.Desperation)
        {
            (man, twoHigh, zero, blitz, prevent) = (0.25f, 0.55f, 0.02f, 0.1f, 0.3f);
        }
        else if (situation.IsGoalLine || (situation.Down >= 3 && situation.DistanceBucket == DistanceBucket.Short))
        {
            (man, twoHigh, zero, blitz, heavy) = (0.55f, 0.18f, 0.12f, 0.35f, situation.IsGoalLine ? 0.35f : 0.18f);
        }
        else if (situation.Down >= 3 && situation.DistanceBucket == DistanceBucket.Long)
        {
            (twoHigh, blitz, sim, prevent) = (0.52f, 0.3f, 0.18f, 0.06f);
        }
        else if (situation.IsRedZone)
        {
            (man, twoHigh, blitz) = (0.45f, 0.34f, 0.26f);
        }

        // Scouting report: a pressure defense sends more, relative to a league-average blitz rate.
        float appetite = Math.Clamp(0.6f + 0.4f * TeamOf(defense).Tendencies.BlitzRate / 0.28f, 0.6f, 1.6f);
        blitz = Math.Clamp(blitz * appetite, 0f, 0.9f);
        zero = Math.Clamp(zero * appetite, 0f, 0.5f);

        TeamFilm film = _film.For(defense);
        float blend = Math.Clamp(0.75f * film.DefenseConfidence * difficulty.AdaptationWeight, 0f, 0.85f);
        return new CoverageExpectation(
            Lerp(man, film.ManRate, blend),
            Lerp(twoHigh, film.TwoHighRate, blend),
            Lerp(zero, film.ZeroRate, blend),
            Lerp(blitz, film.BlitzRate, blend),
            Lerp(sim, film.SimPressureRate, blend),
            Lerp(heavy, film.HeavyBoxRate, blend),
            Lerp(prevent, film.PreventRate, blend));
    }

    /// <summary>
    /// What the defense expects: the public pass expectation, a scouting prior from the offense's identity, and
    /// the families and results that offense has put on film in this game.
    /// </summary>
    private OffenseExpectation ExpectOffense(
        TeamSide defense, GameSituationAssessment situation, float expectedPass, AiDifficultyProfile difficulty)
    {
        TeamSide offense = ScrimmageSpots.Other(defense);
        CoachingTendencies scout = TeamOf(offense).Tendencies;
        TeamFilm film = _film.For(offense);
        float confidence = Math.Clamp(film.OffenseConfidence * difficulty.AdaptationWeight, 0f, 1f);
        float blend = 0.7f * confidence;

        float deep = expectedPass * (0.12f + 0.5f * scout.DeepShotRate);
        float quick = expectedPass * 0.42f;
        if (situation.Down >= 3 && situation.DistanceBucket == DistanceBucket.Long)
        {
            deep *= 1.35f;
            quick *= 0.8f;
        }
        else if (situation.DistanceBucket == DistanceBucket.Short || situation.IsRedZone)
        {
            deep *= 0.6f;
            quick *= 1.2f;
        }

        float playAction = 0.1f * (0.6f + scout.Aggression);
        float perimeter = (1f - expectedPass) * 0.35f;
        const float Constraint = 0.09f;
        return new OffenseExpectation(
            expectedPass,
            Lerp(deep, film.Share(OffenseFamily.DeepPass, deep), blend),
            Lerp(quick, film.Share(OffenseFamily.QuickPass, quick), blend),
            Lerp(playAction, film.Share(OffenseFamily.PlayAction, playAction), blend),
            Lerp(perimeter, film.Share(OffenseFamily.PerimeterRun, perimeter), blend),
            Lerp(Constraint, film.Share(OffenseFamily.Constraint, Constraint), blend),
            film.SuccessRate(RunFamilies),
            film.SuccessRate(PassingCalls),
            film.SuccessRate(OffenseFamily.DeepPass, 0.35f),
            confidence);
    }

    /// <summary>
    /// Leans the run/pass mix toward the roster's better unit matchup and toward what has worked in this game.
    /// Clock, goal-line and try situations keep their situational mix.
    /// </summary>
    private static float AdjustPassProbability(
        float probability,
        ExhibitionSnapshot snapshot,
        GameSituationAssessment situation,
        OffenseCallContext context,
        AiDifficultyProfile difficulty)
    {
        if (snapshot.DownDistance.IsTryAttempt || situation.IsGoalLine ||
            situation.Mode is SituationalMode.TwoMinuteDrill or SituationalMode.Desperation or
                SituationalMode.FourMinuteClockControl)
        {
            return probability;
        }

        MatchupEdges edges = context.Edges;
        float shift = difficulty.MatchupWeight *
            Math.Clamp(0.035f * (edges.Pass - edges.Run) + 0.015f * edges.Protection, -0.08f, 0.08f);
        TeamFilm film = context.Film;
        if (film.OffensePlays >= 3)
        {
            float pass = film.SuccessRate(PassFamilies);
            float run = film.SuccessRate(RunFamilies);
            shift += difficulty.ResultsWeight * film.OffenseConfidence * Math.Clamp(0.5f * (pass - run), -0.1f, 0.1f);
        }

        return Math.Clamp(probability + shift, 0.06f, 0.94f);
    }

    private static float OffenseCallFactor(
        OffensePlayProfile play, OffenseCallContext context, AiDifficultyProfile difficulty)
    {
        float factor =
            AiDifficultyProfile.Weighted(
                CallConcepts.OffenseFit(play.Concepts, context.Coverage, context.RunEstablished),
                difficulty.ConceptWeight) *
            AiDifficultyProfile.Weighted(
                CallConcepts.OffenseMatchup(play.Concepts, play.Family, context.Edges), difficulty.MatchupWeight);
        TeamFilm film = context.Film;
        if (film.OffensePlays > 0)
        {
            // Go back to what is working; move off what is not.
            float working = MathF.Exp(Math.Clamp(1.2f * (film.SuccessRate(play.Family) - 0.45f), -0.35f, 0.35f));
            factor *= AiDifficultyProfile.Weighted(working, difficulty.ResultsWeight * film.OffenseConfidence);
        }

        return factor;
    }

    private static float DefenseCallFactor(
        DefensePlayProfile play, DefenseCallContext context, AiDifficultyProfile difficulty)
    {
        float factor =
            AiDifficultyProfile.Weighted(
                CallConcepts.DefenseFit(play.Look, context.Offense, context.Edges.Mobility, context.FinalSnaps),
                difficulty.ConceptWeight) *
            AiDifficultyProfile.Weighted(CallConcepts.DefenseMatchup(play.Look, context.Edges), difficulty.MatchupWeight);
        TeamFilm film = context.Film;
        if (film.DefensePlays > 0)
        {
            // Stay with the coverages that are holding up; move off the ones being beaten.
            float beaten = film.BeatenRate(CallConcepts.FamilyOf(play.Look));
            float holding = MathF.Exp(Math.Clamp(-1.2f * (beaten - 0.42f), -0.35f, 0.35f));
            factor *= AiDifficultyProfile.Weighted(holding, difficulty.ResultsWeight * film.DefenseConfidence);
        }

        return factor;
    }

    private static float Lerp(float from, float to, float t) => from + (to - from) * t;

    private sealed record OffenseCallContext(
        CoverageExpectation Coverage, MatchupEdges Edges, TeamFilm Film, float RunEstablished);

    private sealed record DefenseCallContext(
        OffenseExpectation Offense, MatchupEdges Edges, TeamFilm Film, bool FinalSnaps);
}

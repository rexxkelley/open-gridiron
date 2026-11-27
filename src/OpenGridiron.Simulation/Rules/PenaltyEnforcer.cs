// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Rules;

/// <summary>Pure penalty administration. The caller commits the returned ruling exactly once.</summary>
public static class PenaltyEnforcer
{
    public static PlayRuling Resolve(PlayRuling ruling, PenaltyDecisionKind decision, DownDistanceState down,
        TeamSide offense, GameClockState clock, RulesetDefinition rules)
    {
        ArgumentNullException.ThrowIfNull(ruling);
        ArgumentNullException.ThrowIfNull(rules);
        if (!Enum.IsDefined(decision))
        {
            throw new ArgumentOutOfRangeException(nameof(decision));
        }

        if (ruling.Penalties.IsDefaultOrEmpty || decision == PenaltyDecisionKind.Decline)
        {
            return ruling;
        }

        float previous = ScrimmageSpots.WorldX(down.LineOfScrimmageYardsFromOwnGoal, down.AttackSign);
        bool deadBall = ruling.Penalties.Any(static flag => flag.DeadBallFoul);
        if (decision == PenaltyDecisionKind.Offsetting)
        {
            if (deadBall || !HasOpposingLiveFouls(ruling))
            {
                throw new ArgumentException("Offsetting requires opposing live-ball fouls.", nameof(decision));
            }

            return Administration(ruling, down, offense, rules, previous, false, false,
                HalfExpired(clock), "Live-ball fouls offset. Replay the down.", clock);
        }

        PenaltyFlag flag = ruling.Penalties.First(flag => flag.DeadBallFoul == deadBall);
        bool defensive = flag.OffendingTeam != offense;
        if (flag.Kind is PenaltyKind.KickoffOutOfBounds or PenaltyKind.KickoffShortOfLandingZone)
        {
            float kickSpot = ScrimmageSpots.WorldX(rules.ShortKickoffSpotYards, down.AttackSign);
            return ruling with
            {
                SpotMeters = new Vector3(kickSpot, 0, 0),
                ForwardProgressXMeters = kickSpot,
                ClockStops = true,
                ClockRestartsOnReady = false,
                ClockRestartsOnSnap = true,
                PlayClockResetSeconds = rules.AdministrativePlayClockSeconds,
                Summary = flag.Kind.ToString()
            };
        }

        float spot = flag.EnforcementSpot switch
        {
            PenaltyEnforcementSpot.SpotOfFoul => flag.SpotXMeters,
            PenaltyEnforcementSpot.SucceedingSpot or PenaltyEnforcementSpot.EndOfRun => ruling.SpotMeters.X,
            _ => previous
        };

        if (flag.Kind == PenaltyKind.OffensiveHolding)
        {
            spot = (spot - previous) * down.AttackSign < 0 ? spot : previous;
        }

        float orientedSpot = Math.Clamp(spot * down.AttackSign, -ScrimmageSpots.Goal, ScrimmageSpots.Goal);
        if (!defensive && flag.Kind is (PenaltyKind.OffensiveHolding or PenaltyKind.IllegalForwardPass or
            PenaltyKind.IntentionalGrounding) && orientedSpot <= -ScrimmageSpots.Goal)
        {
            return ruling with
            {
                OutcomeKind = down.IsTryAttempt ? PlayOutcomeKind.Try : PlayOutcomeKind.Safety,
                ScoringKind = down.IsTryAttempt ? ScoringKind.None : ScoringKind.Safety,
                ScoringTeam = down.IsTryAttempt ? null : ScrimmageSpots.Other(offense),
                PointsAwarded = down.IsTryAttempt ? 0 : rules.SafetyPoints,
                DeadBallReason = DeadBallReason.Safety,
                SpotMeters = new Vector3(-ScrimmageSpots.Goal * down.AttackSign, 0, 0),
                ForwardProgressXMeters = -ScrimmageSpots.Goal * down.AttackSign,
                PossessionChanged = !down.IsTryAttempt,
                NextPossessionTeam = down.IsTryAttempt ? offense : ScrimmageSpots.Other(offense),
                FirstDownEarned = false,
                ClockStops = true,
                ClockRestartsOnReady = false,
                ClockRestartsOnSnap = true,
                PlayClockResetSeconds = rules.AdministrativePlayClockSeconds,
                ReplayDown = false,
                Completion = false,
                Summary = flag.Kind + " in the offense's end zone."
            };
        }

        if (flag.Kind == PenaltyKind.DefensivePassInterference)
        {
            float previousOriented = previous * down.AttackSign;
            orientedSpot = orientedSpot >= ScrimmageSpots.Goal
                ? previousOriented >= ScrimmageSpots.Goal - 2 * ScrimmageSpots.Yard
                    ? previousOriented + (ScrimmageSpots.Goal - previousOriented) / 2f
                    : ScrimmageSpots.Goal - ScrimmageSpots.Yard
                : MathF.Max(orientedSpot, previousOriented);
        }
        else
        {
            float direction = defensive ? 1 : -1;
            float halfDistance = MathF.Max(0, (ScrimmageSpots.Goal - direction * orientedSpot) / 2f);
            orientedSpot += direction * MathF.Min(flag.Yardage * ScrimmageSpots.Yard, halfDistance);
        }

        bool firstDown = !down.IsTryAttempt && (flag.AutomaticFirstDown ||
            orientedSpot >= ScrimmageSpots.WorldX(down.LineToGainYardsFromOwnGoal, 1));
        return Administration(ruling, down, offense, rules, orientedSpot * down.AttackSign, firstDown, flag.LossOfDown,
            defensive && !flag.DeadBallFoul && clock.RemainingTicks == 0,
            flag.Kind + " accepted.", clock);
    }

    public static bool HasOpposingLiveFouls(PlayRuling ruling) =>
        ruling.Penalties.Any(static flag => !flag.DeadBallFoul && flag.OffendingTeam == TeamSide.Home) &&
        ruling.Penalties.Any(static flag => !flag.DeadBallFoul && flag.OffendingTeam == TeamSide.Away);

    private static bool HalfExpired(GameClockState clock) =>
        clock.RemainingTicks == 0 && (clock.IsOvertime || clock.Quarter is 2 or 4);

    private static PlayRuling Administration(PlayRuling ruling, DownDistanceState down, TeamSide offense,
        RulesetDefinition rules, float spot, bool firstDown, bool lossOfDown, bool untimed, string summary,
        GameClockState clock)
    {
        bool turnover = !down.IsTryAttempt && lossOfDown && !firstDown && down.Down == 4;
        bool onReady = clock.RemainingTicks > 0 && !down.IsTryAttempt && !turnover &&
            (clock.Running || ruling.ClockRestartsOnReady) && !ruling.ClockRestartsOnSnap;
        float previous = ScrimmageSpots.WorldX(down.LineOfScrimmageYardsFromOwnGoal, down.AttackSign);
        return ruling with
        {
            OutcomeKind = turnover ? PlayOutcomeKind.TurnoverOnDowns : PlayOutcomeKind.NoPlay,
            ScoringKind = ScoringKind.None,
            ScoringTeam = null,
            PointsAwarded = 0,
            DeadBallReason = DeadBallReason.DeadBallPenalty,
            SpotMeters = new Vector3(spot, ruling.SpotMeters.Y, 0),
            ForwardProgressXMeters = spot,
            YardsGained = (spot - previous) * down.AttackSign / ScrimmageSpots.Yard,
            PossessionChanged = turnover,
            NextPossessionTeam = turnover ? ScrimmageSpots.Other(offense) : offense,
            FirstDownEarned = firstDown,
            ClockStops = true,
            ClockRestartsOnReady = onReady,
            ClockRestartsOnSnap = !onReady,
            PlayClockResetSeconds = rules.AdministrativePlayClockSeconds,
            UntimedDown = untimed,
            ReplayDown = !lossOfDown && !firstDown,
            Completion = false,
            Summary = summary
        };
    }
}

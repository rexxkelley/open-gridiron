// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;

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

        if (ruling.Penalties.IsDefaultOrEmpty)
        {
            return ruling;
        }

        bool wouldRunBeforeSnap = !ruling.ClockStops || ruling.ClockRestartsOnReady;
        bool mustRestartOnSnap = RestartsOnSnapAfterFoul(ruling, offense, clock, rules);
        if (decision == PenaltyDecisionKind.Decline)
        {
            return mustRestartOnSnap && wouldRunBeforeSnap
                ? ruling with { ClockStops = true, ClockRestartsOnReady = false, ClockRestartsOnSnap = true }
                : ruling;
        }

        float previous = ScrimmageSpots.WorldX(down.LineOfScrimmageYardsFromOwnGoal, down.AttackSign);
        bool deadBall = ruling.Penalties.Any(static flag => flag.DeadBallFoul);
        bool onReady = wouldRunBeforeSnap && !mustRestartOnSnap &&
            clock.RemainingTicks > 0 && !down.IsTryAttempt && !down.IsKickoff;
        if (decision == PenaltyDecisionKind.Offsetting)
        {
            if (deadBall || !HasOpposingLiveFouls(ruling))
            {
                throw new ArgumentException("Offsetting requires opposing live-ball fouls.", nameof(decision));
            }

            return Administration(ruling, down, offense, rules, previous, false, false,
                HalfExpired(clock), "Live-ball fouls offset. Replay the down.", onReady);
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

        bool untimed = ClockPolicy.IsUntimedDown(clock, offense, flag, accepted: true);
        if (flag.Kind == PenaltyKind.DefensivePassInterference)
        {
            float previousOriented = previous * down.AttackSign;
            float foulOriented = flag.SpotXMeters * down.AttackSign;
            // End-zone interference is placed at the one, or halfway from inside the two.
            float enforcedOriented = foulOriented >= ScrimmageSpots.Goal
                ? previousOriented > ScrimmageSpots.WorldX(98, 1)
                    ? previousOriented + (ScrimmageSpots.Goal - previousOriented) / 2f
                    : ScrimmageSpots.WorldX(99, 1)
                : MathF.Max(foulOriented, previousOriented);
            PlayRuling enforced = Administration(ruling, down, offense, rules, enforcedOriented * down.AttackSign,
                !down.IsTryAttempt, false, untimed, flag.Kind + " accepted.", onReady);
            return enforced with
            {
                Penalties = ruling.Penalties.SetItem(ruling.Penalties.IndexOf(flag),
                    flag with { Yardage = enforced.YardsGained })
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

        float direction = defensive ? 1 : -1;
        float halfDistance = MathF.Max(0, (ScrimmageSpots.Goal - direction * orientedSpot) / 2f);
        orientedSpot += direction * MathF.Min(flag.Yardage * ScrimmageSpots.Yard, halfDistance);

        bool firstDown = !down.IsTryAttempt && (flag.AutomaticFirstDown ||
            orientedSpot >= ScrimmageSpots.WorldX(down.LineToGainYardsFromOwnGoal, 1));
        return Administration(ruling, down, offense, rules, orientedSpot * down.AttackSign, firstDown, flag.LossOfDown,
            untimed, flag.Kind + " accepted.", onReady);
    }

    public static bool HasOpposingLiveFouls(PlayRuling ruling) =>
        ruling.Penalties.Any(static flag => !flag.DeadBallFoul && flag.OffendingTeam == TeamSide.Home) &&
        ruling.Penalties.Any(static flag => !flag.DeadBallFoul && flag.OffendingTeam == TeamSide.Away);

    private static bool HalfExpired(GameClockState clock) =>
        clock.RemainingTicks == 0 && (clock.IsOvertime || clock.Quarter is 2 or 4);

    private static bool RestartsOnSnapAfterFoul(PlayRuling ruling, TeamSide offense, GameClockState clock,
        RulesetDefinition rules) =>
        clock.Quarter == 2 && clock.TwoMinuteWarningTriggered ||
        (clock.IsOvertime || clock.Quarter >= 4) &&
        (ClockPolicy.IsOutOfBoundsStoppageWindow(rules, clock, ExhibitionMatch.TickRateHz) ||
            ruling.Penalties.Any(flag => flag.DeadBallFoul && flag.OffendingTeam == offense));

    private static PlayRuling Administration(PlayRuling ruling, DownDistanceState down, TeamSide offense,
        RulesetDefinition rules, float spot, bool firstDown, bool lossOfDown, bool untimed, string summary,
        bool onReady)
    {
        bool turnover = !down.IsTryAttempt && lossOfDown && !firstDown && down.Down == 4;
        onReady &= !turnover;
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
            ClockRestartsOnSnap = !onReady && !untimed,
            PlayClockResetSeconds = rules.AdministrativePlayClockSeconds,
            UntimedDown = untimed,
            ReplayDown = !lossOfDown && !firstDown,
            Completion = false,
            Summary = summary
        };
    }
}

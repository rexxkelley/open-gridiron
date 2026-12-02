// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;

namespace OpenGridiron.Simulation.Rules;

/// <summary>Deterministic dead-ball arbitration over one committed scrimmage play.</summary>
public static class PlayOfficiating
{
    public static PlayRuling Rule(IReadOnlyList<MatchSnapshot> history, IReadOnlyList<SimulationEvent> events,
        RulesetDefinition rules, DownDistanceState down, TeamSide offense, GameClockState clock,
        ImmutableArray<PenaltyFlag> penalties = default)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(rules);
        if (history.Count == 0 || down.AttackSign is not (1 or -1) || down.Down is < 1 or > 4 ||
            !Enum.IsDefined(offense) || !float.IsFinite(down.LineOfScrimmageYardsFromOwnGoal) ||
            !float.IsFinite(down.LineToGainYardsFromOwnGoal))
        {
            throw new ArgumentException("Officiating requires committed history and a valid scrimmage situation.");
        }

        MatchSnapshot last = history[^1];
        PassingSnapshot pass = last.Passing ?? throw new ArgumentException("Play history must include the football.", nameof(history));
        SimulationEvent? release = null;
        SimulationEvent? caught = null;
        SimulationEvent? recovery = null;
        SimulationEvent? downed = null;
        SimulationEvent? outOfBounds = null;
        SimulationEvent? touchdown = null;
        SimulationEvent? fumble = null;
        bool simultaneous = false;
        foreach (SimulationEvent fact in events)
        {
            switch (fact.Kind)
            {
                case SimulationEventKind.PassReleased: release = fact; break;
                case SimulationEventKind.CatchCompleted:
                case SimulationEventKind.Interception: caught = fact; break;
                case SimulationEventKind.SimultaneousCatch: caught = fact; simultaneous = true; break;
                case SimulationEventKind.FumbleForced: fumble = fact; break;
                case SimulationEventKind.BallRecovered: recovery = fact; break;
                case SimulationEventKind.CarrierDowned: downed = fact; break;
                case SimulationEventKind.BallOut: outOfBounds = fact; break;
                case SimulationEventKind.Touchdown: touchdown = fact; break;
            }
        }

        float los = ScrimmageSpots.WorldX(down.LineOfScrimmageYardsFromOwnGoal, down.AttackSign);
        bool forward = release is not null && pass.Diagnostics.ReleaseVelocityMetersPerSecond.X * down.AttackSign > 0;
        bool incomplete = forward && caught is null &&
            (pass.Diagnostics.Outcome is PassOutcome.Incomplete or PassOutcome.Dropped or PassOutcome.OutOfBounds ||
             pass.Ball.Owner is null && fumble is null);
        SimulationEvent? acquisition = recovery ?? caught;
        PlayerId? terminalPlayer = touchdown?.PlayerId ?? downed?.PlayerId ?? pass.Ball.Owner;
        PlayerSnapshot? runner = terminalPlayer is { } player ? Find(last, player) : null;
        PlayerId? lastOwner = fumble?.PlayerId ?? acquisition?.PlayerId;
        PlayerSnapshot? possessionPlayer = runner ?? (lastOwner is { } holder ? Find(last, holder) : null);
        TeamSide possessor = possessionPlayer is null ? offense : ScrimmageSpots.TeamOf(possessionPlayer, offense);
        if (simultaneous && recovery is null && fumble is null)
        {
            possessor = offense;
        }

        int direction = down.AttackSign * (possessor == offense ? 1 : -1);
        bool possessionChanged = !incomplete && possessor != offense;
        Vector3 spot = runner?.PositionMeters ?? pass.Ball.PositionMeters;
        if (outOfBounds is not null && runner is not null && history.Count > 1 &&
            Find(history[^2], runner.PlayerId) is { } prior)
        {
            spot = BoundarySpot(prior.PositionMeters, runner.PositionMeters);
        }

        if (outOfBounds is not null && runner is null && fumble is not null &&
            MathF.Abs(spot.X) < ScrimmageSpots.Goal)
        {
            MatchSnapshot? atFumble = history.FirstOrDefault(frame => frame.Tick == fumble.Tick);
            if (atFumble is not null && Find(atFumble, fumble.PlayerId) is { } fumbler)
            {
                if (fumbler.PositionMeters.X * direction < spot.X * direction)
                {
                    spot.X = fumbler.PositionMeters.X;
                }
            }
        }

        DeadBallReason reason = downed is not null ? DeadBallReason.DownByContact
            : outOfBounds is not null ? DeadBallReason.OutOfBounds
            : runner is null ? DeadBallReason.LooseBallDead : DeadBallReason.SimulationLimit;
        PlayOutcomeKind outcome = fumble is not null || recovery is not null ? PlayOutcomeKind.Fumble
            : forward && caught is not null ? possessionChanged ? PlayOutcomeKind.Interception : PlayOutcomeKind.CompletedPass
            : release is not null ? PlayOutcomeKind.BackwardPass : PlayOutcomeKind.Run;
        bool completion = forward && caught is not null &&
            (simultaneous || Find(last, caught.PlayerId)?.TeamId.Value == 1);

        if (downed is not null && runner is not null)
        {
            spot = ForwardProgress(history, runner.PlayerId, direction, spot);
        }

        ScoringKind scoring = ScoringKind.None;
        TeamSide? scoringTeam = null;
        int points = 0;
        if (incomplete)
        {
            outcome = PlayOutcomeKind.IncompletePass;
            reason = DeadBallReason.IncompletePass;
            spot = new Vector3(los, history[0].Passing?.Ball.PositionMeters.Y ?? 0f, 0);
            possessor = offense;
        }
        else if (touchdown is not null ||
            (runner is not null && reason != DeadBallReason.OutOfBounds && spot.X * direction >= ScrimmageSpots.Goal &&
             MathF.Abs(spot.Y) < ScrimmageSpots.Sideline))
        {
            outcome = PlayOutcomeKind.Touchdown;
            reason = DeadBallReason.GoalLine;
            scoring = ScoringKind.Touchdown;
            scoringTeam = possessor;
            points = rules.TouchdownPoints;
            spot.X = ScrimmageSpots.Goal * direction;
        }
        else if (spot.X * direction <= -ScrimmageSpots.Goal &&
            (reason is DeadBallReason.DownByContact or DeadBallReason.OutOfBounds or DeadBallReason.LooseBallDead))
        {
            bool acquiredInEndZone = acquisition is not null && possessionChanged &&
                StayedInEndZoneSincePossession(history, acquisition, direction);
            if (acquiredInEndZone)
            {
                outcome = PlayOutcomeKind.Touchback;
                reason = DeadBallReason.Touchback;
                spot = new Vector3(ScrimmageSpots.WorldX(rules.ScrimmageTouchbackYards, direction), 0, 0);
            }
            else
            {
                outcome = PlayOutcomeKind.Safety;
                reason = DeadBallReason.Safety;
                scoring = ScoringKind.Safety;
                scoringTeam = ScrimmageSpots.Other(possessor);
                points = rules.SafetyPoints;
                possessor = scoringTeam.Value;
                possessionChanged = possessor != offense;
                spot.X = -ScrimmageSpots.Goal * direction;
            }
        }
        else if (runner is null && spot.X * direction >= ScrimmageSpots.Goal &&
            (outOfBounds is not null || fumble is not null || release is not null))
        {
            // The possessor is the impetus team (it last held or fumbled the ball). Dead behind its opponent's
            // goal line is a touchback for the opponent, whichever side snapped it; behind its own goal line is
            // the safety above.
            outcome = PlayOutcomeKind.Touchback;
            reason = DeadBallReason.Touchback;
            possessor = ScrimmageSpots.Other(possessor);
            possessionChanged = possessor != offense;
            spot = new Vector3(ScrimmageSpots.WorldX(rules.ScrimmageTouchbackYards, -direction), 0, 0);
        }

        if (down.IsTryAttempt)
        {
            outcome = PlayOutcomeKind.Try;
            scoring = scoring == ScoringKind.Touchdown
                ? possessor == offense ? ScoringKind.TwoPoint : ScoringKind.DefensiveTwoPoint
                : ScoringKind.None;
            points = scoring switch
            {
                ScoringKind.TwoPoint => rules.TwoPointPoints,
                ScoringKind.DefensiveTwoPoint => rules.DefensiveTwoPointPoints,
                _ => 0
            };
            scoringTeam = scoring == ScoringKind.None ? null : possessor;
        }

        spot = new Vector3(Math.Clamp(spot.X, -ScrimmageSpots.Goal, ScrimmageSpots.Goal),
            Math.Clamp(spot.Y, -ScrimmageSpots.Sideline, ScrimmageSpots.Sideline), 0);
        bool touchback = outcome == PlayOutcomeKind.Touchback;
        // A touchback starts a new series before down progression (D-058a), so it is never a first-down measurement
        // or a turnover on downs.
        bool firstDown = !down.IsTryAttempt && !touchback && !possessionChanged && scoring == ScoringKind.None &&
            !incomplete && ScrimmageSpots.OwnYards(spot.X, down.AttackSign) >= down.LineToGainYardsFromOwnGoal - 0.0001f;
        if (!down.IsTryAttempt && !touchback && !firstDown && !possessionChanged && scoring == ScoringKind.None && down.Down == 4)
        {
            outcome = PlayOutcomeKind.TurnoverOnDowns;
            possessor = ScrimmageSpots.Other(offense);
            possessionChanged = true;
        }

        bool clockStops = possessionChanged || down.IsTryAttempt || scoring != ScoringKind.None || incomplete ||
            outOfBounds is not null || clock.RemainingTicks == 0;
        bool onReady = outOfBounds is not null && !incomplete && !possessionChanged && !down.IsTryAttempt &&
            scoring == ScoringKind.None && clock.RemainingTicks > 0 &&
            !ClockPolicy.IsOutOfBoundsStoppageWindow(rules, clock, ExhibitionMatch.TickRateHz);
        string summary = simultaneous && scoring == ScoringKind.None && !possessionChanged
            ? "Simultaneous catch awarded to the offense." : outcome.ToString();
        return new PlayRuling(outcome, scoring, scoringTeam, points, reason, spot, spot.X,
            (spot.X - los) * down.AttackSign / ScrimmageSpots.Yard, possessionChanged, possessor, firstDown,
            clockStops, onReady, clockStops && !onReady,
            possessionChanged ? rules.AdministrativePlayClockSeconds : rules.StandardPlayClockSeconds, false,
            penalties.IsDefault ? [] : penalties, summary, Completion: completion);
    }

    internal static PlayRuling NoPlay(DownDistanceState down, TeamSide offense, RulesetDefinition rules,
        PenaltyFlag flag, bool clockWasRunning)
    {
        float los = ScrimmageSpots.WorldX(down.LineOfScrimmageYardsFromOwnGoal, down.AttackSign);
        return new PlayRuling(PlayOutcomeKind.NoPlay, ScoringKind.None, null, 0, DeadBallReason.DeadBallPenalty,
            new Vector3(los, 0, 0), los, 0, false, offense, false, true, clockWasRunning, !clockWasRunning,
            rules.AdministrativePlayClockSeconds, false, [flag], flag.Reason, ReplayDown: true);
    }

    private static Vector3 ForwardProgress(IReadOnlyList<MatchSnapshot> history, PlayerId carrier, int direction,
        Vector3 spot)
    {
        Vector3 best = spot;
        for (int index = history.Count - 2; index >= 0; index--)
        {
            MatchSnapshot frame = history[index];
            if (frame.Passing?.Ball.Owner != carrier || Find(frame, carrier) is not { } player)
            {
                break;
            }

            Vector3 position = player.PositionMeters;
            if (position.X * direction > best.X * direction && MathF.Abs(position.Y) < ScrimmageSpots.Sideline)
            {
                best = position;
            }

            if (frame.Contact?.Players.Any(contact =>
                contact.Player == carrier && contact.Status is ContactStatus.Wrapped or ContactStatus.Stumbled) != true)
            {
                // Include the last free step before contact. Earlier voluntary retreat cannot be recovered.
                break;
            }
        }

        return best;
    }

    private static bool StayedInEndZoneSincePossession(IReadOnlyList<MatchSnapshot> history, SimulationEvent taken,
        int direction)
    {
        bool seen = false;
        foreach (MatchSnapshot frame in history)
        {
            if (frame.Tick.Value < taken.Tick.Value)
            {
                continue;
            }

            if (Find(frame, taken.PlayerId) is not { } player || player.PositionMeters.X * direction > -ScrimmageSpots.Goal)
            {
                return false;
            }

            seen = true;
        }

        return seen;
    }

    private static Vector3 BoundarySpot(Vector3 prior, Vector3 current)
    {
        float fraction = 1;
        if (MathF.Abs(prior.Y) < ScrimmageSpots.Sideline && MathF.Abs(current.Y) >= ScrimmageSpots.Sideline)
        {
            fraction = (MathF.CopySign(ScrimmageSpots.Sideline, current.Y) - prior.Y) / (current.Y - prior.Y);
        }

        float end = (float)FieldDimensions.Reference.EndLineXMeters;
        if (MathF.Abs(prior.X) < end && MathF.Abs(current.X) >= end)
        {
            fraction = MathF.Min(fraction, (MathF.CopySign(end, current.X) - prior.X) / (current.X - prior.X));
        }

        return Vector3.Lerp(prior, current, fraction);
    }

    private static PlayerSnapshot? Find(MatchSnapshot frame, PlayerId id) =>
        id.Value is > 0 && id.Value <= frame.Players.Count && frame.Players[id.Value - 1].PlayerId == id
            ? frame.Players[id.Value - 1]
            : frame.Players.FirstOrDefault(player => player.PlayerId == id);
}

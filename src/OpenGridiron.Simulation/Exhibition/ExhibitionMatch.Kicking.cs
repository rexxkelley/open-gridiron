// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Exhibition;

public sealed partial class ExhibitionMatch
{
    private bool CanKick(TeamSide team, KickKind kind)
    {
        if (_down.IsKickoff && _phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap)
        {
            return team == _kickingTeam && (kind == KickKind.Kickoff ||
                kind == KickKind.OnsideKick && _specialTeams is not null && IsTrailing(team));
        }

        if (_specialTeams is null || team != _possession)
        {
            return false;
        }

        return _down.IsTryAttempt
            ? _tryOption == TryOption.ExtraPoint && kind == KickKind.ExtraPoint &&
              _phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap
            : _phase == ExhibitionPhase.PreSnap && kind is KickKind.Punt or KickKind.FieldGoal;
    }

    private bool IsTrailing(TeamSide team) =>
        team == TeamSide.Home ? _score.HomeScore < _score.AwayScore : _score.AwayScore < _score.HomeScore;

    private void ResolveKick(KickIntent intent)
    {
        TeamSide kicking = _kickingTeam ?? _possession;
        int kickingDirection = Direction(kicking);
        ulong seed = _kickRandom.Next();
        KickOutcomeSnapshot kick = _specialTeams is not null
            ? _specialTeams.Resolve(new KickResolutionContext(Snapshot, kicking, kickingDirection, intent, seed))
            : new KickOutcomeSnapshot(KickKind.Kickoff, 0, 0, 0, 0, default, null, null,
                KickResultKind.Touchback35, 0, ScrimmageSpots.WorldX(_config.Ruleset.FlyTouchbackYards, -kickingDirection));
        ValidateKick(kick, intent.Kind);

        // Non-try kicks consume realistic physical flight + return game clock when clock is eligible,
        // preventing stalled kick-only periods in overtime or regulation.
        if (kick.Kind != KickKind.ExtraPoint && _gameClock.RemainingTicks > 0 &&
            (!_down.IsKickoff || kick.ResultKind is KickResultKind.Returned or KickResultKind.OnsideRecoveredKicking or KickResultKind.OnsideRecoveredReceiving))
        {
            float returnSeconds = kick.ResultKind == KickResultKind.Returned
                ? MathF.Max(1.8f, MathF.Abs(kick.ReturnYards) / 7.5f)
                : 0.8f;
            int elapsedTicks = Math.Clamp((int)MathF.Round((kick.HangTimeSeconds + returnSeconds) * TickRateHz), 30, 900);
            bool warningWasTriggered = _gameClock.TwoMinuteWarningTriggered;
            int warningTicks = _config.Ruleset.TwoMinuteWarningSeconds * TickRateHz;
            bool eligibleWarning = !warningWasTriggered &&
                (_gameClock.Quarter == 2 || _gameClock.Quarter >= 4) &&
                _gameClock.QuarterLengthTicks > warningTicks &&
                _gameClock.RemainingTicks > warningTicks;
            int remaining = Math.Max(0, _gameClock.RemainingTicks - elapsedTicks);
            _gameClock = _gameClock with { RemainingTicks = remaining, Running = false };
            if (eligibleWarning && remaining <= warningTicks)
            {
                _warningAtWhistle = CheckWarning();
            }
        }

        ClearPlay();
        _playNumber++;
        _pendingKick = kick;
        SetPendingRuling(RuleKick(kick, kicking, kickingDirection));
    }

    private PlayRuling RuleKick(KickOutcomeSnapshot kick, TeamSide kicking, int direction)
    {
        RulesetDefinition rules = _config.Ruleset;
        float x = kick.FinalSpotXMeters;
        bool good = kick.ResultKind == KickResultKind.Good;
        ScoringKind scoring = (kick.Kind, good) switch
        {
            (KickKind.FieldGoal, true) => ScoringKind.FieldGoal,
            (KickKind.ExtraPoint, true) => ScoringKind.ExtraPoint,
            _ => ScoringKind.None
        };
        int points = scoring switch
        {
            ScoringKind.FieldGoal => rules.FieldGoalPoints,
            ScoringKind.ExtraPoint => rules.ExtraPointPoints,
            _ => 0
        };
        TeamSide receiver = ScrimmageSpots.Other(kicking);
        TeamSide next = good || kick.Kind == KickKind.ExtraPoint || kick.ResultKind == KickResultKind.OnsideRecoveredKicking
            ? kicking : receiver;
        bool touchback = kick.ResultKind is KickResultKind.Touchback20 or KickResultKind.Touchback35;
        if (touchback)
        {
            int yards = kick.ResultKind == KickResultKind.Touchback35 ? rules.FlyTouchbackYards :
                kick.Kind == KickKind.Punt ? rules.ScrimmageTouchbackYards : rules.BouncedTouchbackYards;
            x = ScrimmageSpots.WorldX(yards, -direction);
        }

        if (kick.ResultKind == KickResultKind.Returned && x * -direction >= ScrimmageSpots.Goal)
        {
            scoring = ScoringKind.Touchdown;
            points = rules.TouchdownPoints;
        }

        ImmutableArray<PenaltyFlag> flags = [];
        if (_down.IsKickoff && kick.ResultKind is KickResultKind.OutOfBounds or KickResultKind.ShortOfLandingZone)
        {
            PenaltyKind kind = kick.ResultKind == KickResultKind.OutOfBounds
                ? PenaltyKind.KickoffOutOfBounds : PenaltyKind.KickoffShortOfLandingZone;
            flags = [new PenaltyFlag(new SimulationTick(_tick), kind, kicking, null, 0, false, false, false,
                PenaltyEnforcementSpot.SucceedingSpot, x, "Kick left the field or came up short of the landing zone.")];
        }

        PlayOutcomeKind outcome = kick.Kind == KickKind.ExtraPoint ? PlayOutcomeKind.Try :
            scoring == ScoringKind.Touchdown ? PlayOutcomeKind.Touchdown :
            touchback ? PlayOutcomeKind.Touchback : PlayOutcomeKind.Kick;
        TeamSide? scorer = points == 0 ? null : scoring == ScoringKind.Touchdown ? receiver : kicking;
        return new PlayRuling(outcome, scoring, scorer, points,
            touchback ? DeadBallReason.Touchback : scoring == ScoringKind.Touchdown ? DeadBallReason.GoalLine : DeadBallReason.KickEnded,
            new Vector3(x, 0, 0), x, 0, next != _possession, next, false, true, false, true,
            rules.StandardPlayClockSeconds, false, flags, kick.ResultKind.ToString());
    }

    private static void ValidateKick(KickOutcomeSnapshot kick, KickKind kind)
    {
        ArgumentNullException.ThrowIfNull(kick);
        bool valid = kind switch
        {
            KickKind.FieldGoal or KickKind.ExtraPoint => kick.ResultKind is KickResultKind.Good or
                KickResultKind.MissedWideLeft or KickResultKind.MissedWideRight or KickResultKind.Short or KickResultKind.Blocked,
            KickKind.OnsideKick => kick.ResultKind is KickResultKind.OnsideRecoveredKicking or
                KickResultKind.OnsideRecoveredReceiving or KickResultKind.OutOfBounds,
            KickKind.Punt => kick.ResultKind is KickResultKind.Blocked or KickResultKind.Downed or
                KickResultKind.Returned or KickResultKind.FairCatch or KickResultKind.OutOfBounds or KickResultKind.Touchback20,
            _ => kick.ResultKind is KickResultKind.Returned or KickResultKind.Downed or KickResultKind.FairCatch or
                KickResultKind.Touchback20 or KickResultKind.Touchback35 or KickResultKind.OutOfBounds or KickResultKind.ShortOfLandingZone
        };
        if (!valid || kick.Kind != kind || !Finite(kick.LandingSpotMeters) ||
            !(kick.LaunchSpeedMetersPerSecond is >= 0 and <= 150 && kick.LaunchAngleRadians is >= 0 and <= MathF.PI / 2 &&
              kick.HangTimeSeconds is >= 0 and <= 30 && kick.MaxHeightMeters is >= 0 and <= 200 &&
              kick.ReturnYards is >= -120 and <= 120) ||
            !float.IsFinite(kick.FinalSpotXMeters) || MathF.Abs(kick.FinalSpotXMeters) > FieldDimensions.Reference.EndLineXMeters + 0.001 ||
            kick.GoalpostCrossingYMeters is { } y && !float.IsFinite(y) ||
            kick.GoalpostCrossingZMeters is { } z && !float.IsFinite(z))
        {
            throw new InvalidOperationException("Special teams returned an invalid kick outcome.");
        }
    }

    private static bool Finite(Vector3 point) =>
        float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z);
}

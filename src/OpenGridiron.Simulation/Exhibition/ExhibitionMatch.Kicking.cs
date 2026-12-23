// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Exhibition;

public sealed partial class ExhibitionMatch
{
    private KickoffSequence? _activeKickoff;
    private KickoffFrame? _kickoffFrame;
    private LiveKickPlay? _liveKickPlay;
    private KickKind _liveKickKind;
    private readonly long[] _liveKickSequences = new long[2];

    // The defense's call survives the switch to a kicked try, whose alignment replaces the scrimmage play.
    private string? _tryDefenseSelection;

    /// <summary>The committed visual state during a kickoff, including its whistle tick.</summary>
    public KickoffFrame? CurrentKickoff => Volatile.Read(ref _kickoffFrame);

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

    /// <summary>A defensive call during a kicked try only selects the place-kick look.</summary>
    private bool CanSelectTryDefense() => (_down.IsTryAttempt && _tryOption == TryOption.ExtraPoint &&
        _phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap) ||
        (_plannedAiKick is { Kind: KickKind.FieldGoal } && _phase == ExhibitionPhase.PreSnap);

    /// <summary>
    /// Admits one receiving-team return direction before a kick. A kickoff accepts Middle/Left/Right during
    /// selection or the pre-snap window; a scrimmage return is accepted in the fourth-down selection window or
    /// in PreSnap. Fair catch is a punt-only rule, and the live-kick producer must exist.
    /// </summary>
    private bool CanCallReturn(ExhibitionCommand command)
    {
        if (command.ReturnCall is not { } call || !Enum.IsDefined(call) || _returnCall is not null ||
            _specialTeams is null)
        {
            return false;
        }

        TeamSide receiver;
        if (_down.IsKickoff)
        {
            if (_phase is not (ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap) ||
                call == ReturnVariant.FairCatch)
            {
                return false;
            }

            receiver = ScrimmageSpots.Other(_kickingTeam ?? _possession);
        }
        else
        {
            // The fourth-down decision is the presentation's punt window; PreSnap stays permissive because
            // the authority already lets the possession team punt from any scrimmage down.
            if (_down.IsTryAttempt ||
                _phase is not (ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap) ||
                _phase == ExhibitionPhase.PlaySelection && _down.Down != 4)
            {
                return false;
            }

            receiver = ScrimmageSpots.Other(_possession);
        }

        return command.Team == receiver && Control(command.Team) == ControlMode.Human;
    }

    private bool IsTrailing(TeamSide team) =>
        team == TeamSide.Home ? _score.HomeScore < _score.AwayScore : _score.AwayScore < _score.HomeScore;

    private void ResolveKick(KickIntent intent)
    {
        TeamSide kicking = _kickingTeam ?? _possession;
        int kickingDirection = Direction(kicking);
        if (TryStartLiveKick(intent, kicking, kickingDirection))
        {
            return;
        }

        ulong seed = _kickRandom.Next(DrawSite.ExhibitionKicking, -1);
        var context = new KickResolutionContext(Snapshot, kicking, kickingDirection, intent, seed);
        KickoffSequence? kickoff = intent.Kind == KickKind.Kickoff && _specialTeams is SpecialTeamsResolver resolver
            ? resolver.PlanKickoff(context, _tick)
            : null;
        KickOutcomeSnapshot kick = _specialTeams is not null
            ? kickoff?.Outcome ?? _specialTeams.Resolve(context)
            : new KickOutcomeSnapshot(KickKind.Kickoff, 0, 0, 0, 0, default, null, null,
                KickResultKind.Touchback35, 0, ScrimmageSpots.WorldX(_config.Ruleset.FlyTouchbackYards, -kickingDirection));
        ValidateKick(kick, intent.Kind);

        if (intent.Kind == KickKind.Kickoff && _specialTeams is not null)
        {
            var tee = new Vector3(ScrimmageSpots.WorldX(_config.Ruleset.KickoffSpotYards, kickingDirection), 0, 0.24f);
            kickoff ??= KickoffSequence.FromOutcome(_tick, kick, tee);
            if (kickoff.EndTicks > 0)
            {
                ClearPlay();
                _playNumber++;
                _activeKickoff = kickoff;
                _phase = ExhibitionPhase.LivePlay;
                _gameClock = _gameClock with { Running = false };
                _playClock = _playClock with { RemainingTicks = 0, Running = false };
                AdvanceKickoff(kickoff);
                return;
            }
        }

        // Keep the existing aggregate clock treatment for scrimmage kicks and onside recoveries.
        if (kick.Kind is not (KickKind.ExtraPoint or KickKind.Kickoff) && _gameClock.RemainingTicks > 0 &&
            (!_down.IsKickoff || kick.ResultKind is KickResultKind.OnsideRecoveredKicking or KickResultKind.OnsideRecoveredReceiving))
        {
            float returnSeconds = kick.ResultKind == KickResultKind.Returned
                ? MathF.Max(1.8f, MathF.Abs(kick.ReturnYards) / 7.5f)
                : 0.8f;
            int elapsedTicks = Math.Clamp((int)MathF.Round((kick.HangTimeSeconds + returnSeconds) * TickRateHz), 30, 900);
            int remaining = Math.Max(0, _gameClock.RemainingTicks - elapsedTicks);
            _warningAtWhistle = _clockPolicy.CrossedTwoMinuteWarning(_gameClock, remaining);
            _gameClock = _gameClock with { RemainingTicks = remaining, Running = false };
        }

        ClearPlay();
        _playNumber++;
        _pendingKick = kick;
        SetPendingRuling(RuleKick(kick, kicking, kickingDirection));
    }

    private bool TryStartLiveKick(KickIntent intent, TeamSide kicking, int direction)
    {
        if (BuildLiveKickStart(intent, kicking, direction, seed: 0) is not { } aligned)
        {
            return false;
        }

        _tryDefenseSelection = null;
        KickLiveStart start = aligned with { Seed = _kickRandom.Next(DrawSite.ExhibitionKicking, -1) };
        ClearPlay();
        _playNumber++;
        _liveKickPlay = new LiveKickPlay(start);
        _liveKickKind = intent.Kind;
        _phase = ExhibitionPhase.LivePlay;
        _gameClock = _gameClock with { Running = false };
        _playClock = _playClock with { RemainingTicks = 0, Running = false };
        _liveKickSequences[0] = 0;
        _liveKickSequences[1] = 0;
        SelectLiveKickControl(kicking, ScrimmageSpots.Other(kicking));
        return true;
    }

    /// <summary>
    /// The live kick inputs for the current situation, shared by the kick itself and the read-only alignment
    /// preview. Returns null when no live kick can run.
    /// </summary>
    private KickLiveStart? BuildLiveKickStart(KickIntent intent, TeamSide kicking, int direction, ulong seed)
    {
        if (_homeTeam is null || _awayTeam is null || _specialTeams is not SpecialTeamsResolver resolver ||
            intent.Kind is not (KickKind.Kickoff or KickKind.OnsideKick or KickKind.Punt or
                KickKind.FieldGoal or KickKind.ExtraPoint))
        {
            return null;
        }

        TeamSide receiving = ScrimmageSpots.Other(kicking);
        TeamDefinition kickingTeam = kicking == TeamSide.Home ? _homeTeam : _awayTeam;
        TeamDefinition receivingTeam = receiving == TeamSide.Home ? _homeTeam : _awayTeam;
        float lineOfScrimmageX = ScrimmageSpots.WorldX(_down.LineOfScrimmageYardsFromOwnGoal, direction);
        float endLine = (float)FieldDimensions.Reference.EndLineXMeters;
        float kickSpotX = intent.Kind switch
        {
            KickKind.Punt => Math.Clamp(lineOfScrimmageX - direction * 14 * ScrimmageSpots.Yard, -endLine + 0.5f, endLine - 0.5f),
            KickKind.FieldGoal or KickKind.ExtraPoint => Math.Clamp(
                lineOfScrimmageX - direction * 7 * ScrimmageSpots.Yard, -endLine + 0.01f, endLine - 0.01f),
            _ => ScrimmageSpots.WorldX(_config.Ruleset.KickoffSpotYards, direction)
        };
        string? selectedDefense = _defenseId ?? _tryDefenseSelection;
        bool kickLookSelected = selectedDefense is not null && _kickDefense.ContainsKey(selectedDefense);
        PlayDefinition? defenseCall = null;
        if (selectedDefense is not null)
        {
            _defense.TryGetValue(selectedDefense, out defenseCall);
            if (defenseCall is null)
            {
                _kickDefense.TryGetValue(selectedDefense, out defenseCall);
            }
        }

        PlayDefinition? liveLook = kickLookSelected ? defenseCall : resolver.PlaceKickDefense(defenseCall);
        ReturnVariant? returnCall = intent.Kind is KickKind.Kickoff or KickKind.Punt ? _returnCall : null;
        return new KickLiveStart(_matchId, intent.Kind, kicking, kickingTeam, receivingTeam,
            direction, kickSpotX, lineOfScrimmageX, intent, _config.Ruleset, seed, _tick,
            liveLook, returnCall) { SkilledMovement = true };
    }

    /// <summary>
    /// Read-only pre-snap alignment for a kick of <paramref name="kind"/> from the current spot: the tick-zero
    /// players a live kick would line up with, minus its seeded stance jitter. It consumes no random state and
    /// changes nothing, so presentation can show the unit in place before the kick instead of popping into it.
    /// Null when no live kick would run.
    /// </summary>
    public KickLiveSnapshot? PreviewLiveKickAlignment(KickKind kind)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            TeamSide kicking = _kickingTeam ?? _possession;
            var intent = new KickIntent(kind, 0.8f, 0f, MathF.PI / 4);
            if (BuildLiveKickStart(intent, kicking, Direction(kicking), seed: 0) is not { } start)
            {
                return null;
            }

            // The return call does not move the setup alignment and is validated per kind, so it is left out.
            start = start with { ReturnCall = null, StartTick = 0 };
            if (_alignmentPreview is { } cached && cached.Start == start)
            {
                return cached.Snapshot;
            }

            using var preview = new LiveKickPlay(start);
            _alignmentPreview = (start, preview.Snapshot);
            return preview.Snapshot;
        }
    }

    private (KickLiveStart Start, KickLiveSnapshot Snapshot)? _alignmentPreview;

    private void SelectLiveKickControl(TeamSide kicking, TeamSide receiving)
    {
        if (_liveKickPlay is null || Control(receiving) == ControlMode.Human ||
            Control(kicking) != ControlMode.Human)
        {
            return;
        }

        if (_liveKickPlay.DefaultKickingControl is { } protector && _liveKickPlay.SetControlled(protector))
        {
            return;
        }

        var kickingTeamId = new TeamId(kicking == TeamSide.Home ? 1 : 2);
        foreach (PlayerSnapshot player in _liveKickPlay.Snapshot.Players.Players)
        {
            if (player.TeamId == kickingTeamId && _liveKickPlay.SetControlled(player.PlayerId))
            {
                return;
            }
        }
    }

    private void AdvanceLiveKick()
    {
        if (_liveKickPlay is not { } live)
        {
            return;
        }

        live.Advance();
        // Scrimmage kicks start the clock on the snap, a kickoff on the return; a try is untimed.
        if (!_gameClock.Running && _gameClock.RemainingTicks > 0 && _liveKickKind != KickKind.ExtraPoint &&
            (_liveKickKind is KickKind.Punt or KickKind.FieldGoal || live.Snapshot.Phase == KickLivePhase.Return))
        {
            _gameClock = _gameClock with { Running = true };
        }

        if (!live.Complete)
        {
            return;
        }

        KickOutcomeSnapshot outcome = live.Outcome ??
            throw new InvalidOperationException("A completed live kick must publish an outcome.");
        ValidateKick(outcome, _liveKickKind);
        TeamSide kicking = _kickingTeam ?? _possession;
        _pendingKick = outcome;
        SetPendingRuling(RuleKick(outcome, kicking, Direction(kicking), outcome.LandingSpotMeters.X,
            live.KickingTeamRecovered));
    }

    private CommandReceipt SubmitLiveKick(TeamSide authenticatedTeam, in CommandEnvelope command)
    {
        if (_liveKickPlay is not { } live)
        {
            return new CommandReceipt(CommandRejection.DisallowedPhase);
        }

        var teamId = new TeamId(authenticatedTeam == TeamSide.Home ? 1 : 2);
        bool belongs = false;
        foreach (PlayerSnapshot player in live.Snapshot.Players.Players)
        {
            if (player.PlayerId == command.PlayerId && player.TeamId == teamId)
            {
                belongs = true;
                break;
            }
        }

        PlayerControl? binding = belongs ? new PlayerControl(command.PlayerId, command.ControllerId) : null;
        CommandReceipt receipt = CommandValidation.ValidateAdmission(command, _matchId, new SimulationTick(_tick),
            command.ControllerId, _liveKickSequences[(int)authenticatedTeam], binding, out CommandEnvelope admitted);
        if (!receipt.IsScheduled)
        {
            return receipt;
        }

        if (command.IntendedTick.Value != _tick + 1)
        {
            return new CommandReceipt(CommandRejection.WrongExecutionTick);
        }

        if (admitted.Ball != default)
        {
            return new CommandReceipt(CommandRejection.DisallowedPhase);
        }

        _liveKickSequences[(int)authenticatedTeam] = command.Sequence;
        live.Submit(admitted.PlayerId, admitted.Intent, admitted.Contact);
        return new CommandReceipt(CommandRejection.None);
    }

    private void AdvanceKickoff(KickoffSequence kickoff)
    {
        long elapsed = _tick - kickoff.StartTick;
        if (elapsed == kickoff.EndTicks)
        {
            TeamSide kicking = _kickingTeam!.Value;
            _pendingKick = kickoff.Outcome;
            SetPendingRuling(RuleKick(kickoff.Outcome, kicking, Direction(kicking), kickoff.FlightEndMeters.X));
        }
        else if (elapsed == kickoff.FlightTicks)
        {
            // The fielding tick opens the timed interval. The next fixed tick consumes
            // its first unit, and the whistle tick consumes its last.
            _gameClock = _gameClock with { Running = _gameClock.RemainingTicks > 0 };
        }
    }

    private PlayRuling RuleKick(KickOutcomeSnapshot kick, TeamSide kicking, int direction, float? foulX = null,
        bool kickingTeamRecovered = false)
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
        bool touchback = kick.ResultKind is KickResultKind.Touchback20 or KickResultKind.Touchback35;
        if (touchback)
        {
            int yards = kick.ResultKind == KickResultKind.Touchback35 ? rules.FlyTouchbackYards :
                kick.Kind == KickKind.Punt ? rules.ScrimmageTouchbackYards : rules.BouncedTouchbackYards;
            x = ScrimmageSpots.WorldX(yards, -direction);
        }

        bool advanced = kick.ResultKind == KickResultKind.Returned ||
            kick.Kind is KickKind.FieldGoal or KickKind.Punt && kick.ResultKind == KickResultKind.Blocked && kick.ReturnYards != 0;
        if (advanced && x * -direction >= ScrimmageSpots.Goal)
        {
            scoring = ScoringKind.Touchdown;
            points = rules.TouchdownPoints;
        }

        TeamSide next = kickingTeamRecovered || scoring == ScoringKind.Touchdown || good || kick.Kind == KickKind.ExtraPoint ||
            kick.ResultKind == KickResultKind.OnsideRecoveredKicking ? kicking : receiver;

        ImmutableArray<PenaltyFlag> flags = [];
        if (_down.IsKickoff && kick.ResultKind is KickResultKind.OutOfBounds or KickResultKind.ShortOfLandingZone)
        {
            PenaltyKind kind = kick.ResultKind == KickResultKind.OutOfBounds
                ? PenaltyKind.KickoffOutOfBounds : PenaltyKind.KickoffShortOfLandingZone;
            string reason = kind == PenaltyKind.KickoffShortOfLandingZone
                ? "Kick landed short of the landing zone." : "The untouched kick left the field.";
            flags = [new PenaltyFlag(new SimulationTick(_tick), kind, kicking, null, 0, false, false, false,
                PenaltyEnforcementSpot.SucceedingSpot, foulX ?? x, reason)];
        }

        PlayOutcomeKind outcome = kick.Kind == KickKind.ExtraPoint ? PlayOutcomeKind.Try :
            scoring == ScoringKind.Touchdown ? PlayOutcomeKind.Touchdown :
            touchback ? PlayOutcomeKind.Touchback : PlayOutcomeKind.Kick;
        TeamSide? scorer = points == 0 ? null : scoring == ScoringKind.Touchdown ? receiver : kicking;
        return new PlayRuling(outcome, scoring, scorer, points,
            touchback ? DeadBallReason.Touchback : scoring == ScoringKind.Touchdown ? DeadBallReason.GoalLine : DeadBallReason.KickEnded,
            // A punt the receiving side touched and the kicking side fell on is a new series.
            new Vector3(x, 0, 0), x, 0, next != _possession, next, kickingTeamRecovered && kick.Kind == KickKind.Punt, true, false, true,
            next != _possession ? rules.AdministrativePlayClockSeconds : rules.StandardPlayClockSeconds,
            false, flags, kick.ResultKind.ToString());
    }

    private static void ValidateKick(KickOutcomeSnapshot kick, KickKind kind)
    {
        ArgumentNullException.ThrowIfNull(kick);
        bool valid = kind switch
        {
            KickKind.FieldGoal => kick.ResultKind is KickResultKind.Good or KickResultKind.MissedWideLeft or
                KickResultKind.MissedWideRight or KickResultKind.Short or KickResultKind.Blocked or KickResultKind.Returned,
            KickKind.ExtraPoint => kick.ResultKind is KickResultKind.Good or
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

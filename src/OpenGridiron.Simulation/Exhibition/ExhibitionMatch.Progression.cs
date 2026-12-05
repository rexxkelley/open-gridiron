// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Simulation.Exhibition;

public sealed partial class ExhibitionMatch
{
    private bool _warningAtWhistle;
    private long _betweenPlaysUntil;
    private TeamSide? _overtimeOpeningReceiver;

    private void Reset(MatchId matchId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(matchId.Value, nameof(matchId));
        ClearPlay();
        _matchId = matchId;
        _phase = ExhibitionPhase.Setup;
        _possession = TeamSide.Home;
        _secondHalfReceiver = TeamSide.Away;
        _kickingTeam = null;
        _playNumber = 0;
        _driveNumber = 0;
        _preSnapTick = 0;
        _playTickOffset = 0;
        _betweenPlaysUntil = 0;
        _pendingKick = null;
        _lastKick = null;
        _tryDefenseSelection = null;
        _pendingRuling = null;
        _lastRuling = null;
        _offenseId = null;
        _defenseId = null;
        _protectionSlide = ProtectionSlide.None;
        _protectionSlideUsed = false;
        _hotRoute = null;
        _hotRouteUsed = false;
        _manualMotion = null;
        _motionUsedThisSnap = false;
        _offenseFlipped = false;
        _flipUsedForSelectedPlay = false;
        _defenderReposition = null;
        _repositionUsedThisSnap = false;
        _returnCall = null;
        _activeOffenseLineup = [];
        _activeDefenseLineup = [];
        _activeOffenseSubstitutions = [];
        _activeDefenseSubstitutions = [];
        _lastScrimmageOffenseId = null;
        _lastScrimmageDefenseId = null;
        _lastScrimmagePossession = null;
        _lastScrimmageOffenseLineup = [];
        _lastScrimmageDefenseLineup = [];
        _lastScrimmageOffenseSubstitutions = [];
        _lastScrimmageDefenseSubstitutions = [];
        _lastScrimmageOffenseSubstitutions = [];
        _lastScrimmageDefenseSubstitutions = [];
        _lastAcceleratedClockRunoffTicks = 0;
        _skipClockTickThisStep = false;
        ClearHurryUp();
        _tryOption = TryOption.TwoPoint;
        _untimed = false;
        _warningAtWhistle = false;
        _restartOnReady = false;
        _resumeAfterBreak = false;
        _overtimeCompleted = 0;
        _overtimeOpeningReceiver = null;
        _homeFatigue?.Reset();
        _awayFatigue?.Reset();
        Array.Clear(_sequences);
        Volatile.Write(ref _events, []);
        _score = new ScoreState(0, 0, [0, 0, 0, 0], [0, 0, 0, 0],
            _config.Ruleset.TimeoutsPerHalf, _config.Ruleset.TimeoutsPerHalf);
        int length = (_config.QuarterLengthSeconds ?? _config.Ruleset.QuarterLengthSeconds) * TickRateHz;
        _gameClock = new GameClockState(1, false, 0, length, false, false, length);
        _playClock = default;
        _down = _progression.StartSeries(25, 1);

        var seeds = new SplitMix64(_config.Seed);
        _administrationRandom = new SplitMix64(seeds.Next(DrawSite.ExhibitionProgression, -1));
        _playsRandom = new SplitMix64(seeds.Next(DrawSite.ExhibitionProgression, -1));
        _coachRandom = new SplitMix64(seeds.Next(DrawSite.ExhibitionProgression, -1));
        _kickRandom = new SplitMix64(seeds.Next(DrawSite.ExhibitionProgression, -1));
    }

    private void ResolveToss(CoinTossCall call, CoinTossChoice choice)
    {
        bool overtime = _phase == ExhibitionPhase.OvertimeCoinToss;
        CoinTossCall result = (CoinTossCall)(_administrationRandom.Next(DrawSite.ExhibitionProgression, -1) & 1);
        TeamSide winner = result == call ? TeamSide.Away : TeamSide.Home;
        CoinTossChoice decision = winner == TeamSide.Away ? choice : CoinTossChoice.Receive;
        TeamSide receiver = decision == CoinTossChoice.Receive ? winner : ScrimmageSpots.Other(winner);
        if (!overtime)
        {
            _secondHalfReceiver = decision == CoinTossChoice.Kick ? receiver : ScrimmageSpots.Other(receiver);
        }

        SetKickoff(ScrimmageSpots.Other(receiver));
        Emit(ExhibitionEventKind.CoinTossResolved, winner, decision.ToString());
        _phase = overtime ? ExhibitionPhase.Overtime : ExhibitionPhase.Pregame;
        if (overtime)
        {
            _overtimeOpeningReceiver = receiver;
            Emit(ExhibitionEventKind.OvertimeStarted);
        }
    }

    private int Direction(TeamSide team) =>
        (_gameClock.Quarter % 2 == 1 ? 1 : -1) * (team == TeamSide.Home ? 1 : -1);

    private DownDistanceState TryAt(int distance) =>
        new(1, distance, 100 - distance, 100, true, Direction(_possession), true, false);

    private void SetTryOption(TryOption option)
    {
        int oldDistance = _tryOption == TryOption.ExtraPoint ? _config.Ruleset.ExtraPointSpotYards : _config.Ruleset.TwoPointSpotYards;
        _tryDefenseSelection = option == TryOption.ExtraPoint ? _defenseId ?? _tryDefenseSelection : null;
        float adjustment = _down.LineOfScrimmageYardsFromOwnGoal - (100 - oldDistance);
        _tryOption = option;
        _offenseId = null;
        _defenseId = null;
        _offenseFlipped = false;
        _flipUsedForSelectedPlay = false;
        _down = TryAt(option == TryOption.ExtraPoint
            ? _config.Ruleset.ExtraPointSpotYards : _config.Ruleset.TwoPointSpotYards);
        float spot = Math.Clamp(_down.LineOfScrimmageYardsFromOwnGoal + adjustment, 0.001f, 99.999f);
        _down = _down with { LineOfScrimmageYardsFromOwnGoal = spot, YardsToGain = 100 - spot };
    }

    private void SetKickoff(TeamSide kickingTeam)
    {
        _kickingTeam = kickingTeam;
        _possession = ScrimmageSpots.Other(kickingTeam);
        _offenseFlipped = false;
        _flipUsedForSelectedPlay = false;
        _down = _progression.StartSeries(_config.Ruleset.FlyTouchbackYards, Direction(_possession)) with { IsKickoff = true };
        _ballSpotY = 0f;
        _gameClock = _gameClock with { Running = false };
        _restartOnReady = false;
    }

    private void EnterSelection()
    {
        ClearPlay();
        _offenseId = null;
        _defenseId = null;
        _manualMotion = null;
        _motionUsedThisSnap = false;
        _offenseFlipped = false;
        _flipUsedForSelectedPlay = false;
        _hurryUpActive = false;
        _hurryUpOffenseLineup = [];
        _hurryUpDefenseLineup = [];
        _hurryUpOffenseSubstitutions = [];
        _hurryUpDefenseSubstitutions = [];
        _lastAcceleratedClockRunoffTicks = 0;
        _phase = ExhibitionPhase.PlaySelection;
        if (!_playClock.Running)
        {
            _playClock = NewPlayClock(_config.Ruleset.AdministrativePlayClockSeconds);
        }

        if (_restartOnReady && _gameClock.RemainingTicks > 0)
        {
            _gameClock = _gameClock with { Running = true };
        }

        _restartOnReady = false;
    }

    private static PlayClockState NewPlayClock(int seconds) => new(seconds * TickRateHz, true, seconds);

    private int Timeouts(TeamSide team) => team == TeamSide.Home ? _score.HomeTimeouts : _score.AwayTimeouts;

    private void CallTimeout(TeamSide team)
    {
        bool wasBetweenPlays = _phase == ExhibitionPhase.BetweenPlays;
        _score = team == TeamSide.Home
            ? _score with { HomeTimeouts = _score.HomeTimeouts - 1 }
            : _score with { AwayTimeouts = _score.AwayTimeouts - 1 };
        _gameClock = _gameClock with { Running = false };
        _restartOnReady = false;
        _preSnapTick = _tick;
        _playClock = NewPlayClock(_config.Ruleset.AdministrativePlayClockSeconds);
        ClearHurryUp();
        _homeFatigue?.RecoverTimeout();
        _awayFatigue?.RecoverTimeout();
        Emit(ExhibitionEventKind.TimeoutCalled, team);
        // A timeout after the call sends both teams back to the huddle: the called plays are dropped and either side
        // may choose again (an AI side re-selects on the next tick).
        if (_phase == ExhibitionPhase.PreSnap || wasBetweenPlays)
        {
            _plannedAiKick = null;
            _tryDefenseSelection = null;
            EnterSelection();
        }
    }

    private void CommitRuling(PlayRuling ruling)
    {
        TeamSide offense = _possession;
        DownDistanceState start = _down;
        bool hadWarningAtWhistle = _warningAtWhistle;
        if (hadWarningAtWhistle)
        {
            ruling = ruling with
            {
                ClockStops = true,
                ClockRestartsOnReady = false,
                ClockRestartsOnSnap = !ruling.UntimedDown && _gameClock.RemainingTicks > 0,
                PlayClockResetSeconds = _config.Ruleset.AdministrativePlayClockSeconds
            };
        }

        _lastRuling = ruling;
        _lastKick = _pendingKick;
        _playCommit = new ExhibitionPlayCommit(offense, start, ruling,
            [.. _history], [.. _simulationEvents], _pendingKick, _activeOffenseLineup, _activeDefenseLineup);
        Emit(ExhibitionEventKind.PlayRuled, offense, ruling: ruling);
        if (ruling.PointsAwarded > 0 && ruling.ScoringTeam is { } scorer)
        {
            Award(scorer, ruling.PointsAwarded);
        }

        EmitPlayOutcome(ruling, offense);
        _untimed = ruling.UntimedDown;
        _gameClock = _gameClock with
        {
            Running = !ruling.ClockStops && _gameClock.RemainingTicks > 0 && !start.IsTryAttempt
        };
        _restartOnReady = ruling.ClockRestartsOnReady;
        _warningAtWhistle = false;

        if (ruling.ScoringKind == ScoringKind.Touchdown)
        {
            CompleteDrive(offense);
            _kickingTeam = null;
            _possession = ruling.ScoringTeam!.Value;
            _tryOption = TryOption.TwoPoint;
            _down = TryAt(_config.Ruleset.TwoPointSpotYards);
            _gameClock = _gameClock with { Running = false };
        }
        else if (start.IsKickoff && ruling.OutcomeKind != PlayOutcomeKind.NoPlay)
        {
            if (_gameClock.IsOvertime && _pendingKick?.ResultKind == KickResultKind.OnsideRecoveredKicking)
            {
                CompleteDrive(offense);
            }

            _possession = ruling.NextPossessionTeam;
            _kickingTeam = null;
            OpenDriveAt(ruling.SpotMeters.X);
        }
        else if (start.IsTryAttempt && !ruling.ReplayDown)
        {
            SetKickoff(offense);
        }
        else if (start.IsTryAttempt)
        {
            float next = Math.Clamp(ScrimmageSpots.OwnYards(ruling.SpotMeters.X, start.AttackSign), 0.001f, 99.999f);
            _down = start with { LineOfScrimmageYardsFromOwnGoal = next, YardsToGain = 100 - next };
        }
        else if (ruling.ScoringKind is ScoringKind.FieldGoal or ScoringKind.Safety)
        {
            CompleteDrive(offense);
            TeamSide scoringTeam = ruling.ScoringTeam!.Value;
            SetKickoff(ruling.ScoringKind == ScoringKind.Safety ? ScrimmageSpots.Other(scoringTeam) : scoringTeam);
        }
        else if (!start.IsKickoff)
        {
            if (ruling.PossessionChanged)
            {
                CompleteDrive(offense);
                _driveNumber++;
                _possession = ruling.NextPossessionTeam;
            }

            _down = _progression.NextDown(start, ruling);
        }

        _ballSpotY = NextBallSpotY(ruling);

        bool wasScrimmage = !start.IsKickoff && !start.IsTryAttempt && _pendingKick is null;
        string? completedOffenseId = _offenseId;
        string? completedDefenseId = _defenseId;
        ImmutableArray<RosterPlayerDefinition> completedOffenseLineup = _activeOffenseLineup;
        ImmutableArray<RosterPlayerDefinition> completedDefenseLineup = _activeDefenseLineup;
        ImmutableArray<DepthChartSubstitution> completedOffenseSubs = _activeOffenseSubstitutions;
        ImmutableArray<DepthChartSubstitution> completedDefenseSubs = _activeDefenseSubstitutions;
        _pendingRuling = null;
        _pendingKick = null;
        _pendingFlags = [];
        _phase = ExhibitionPhase.BetweenPlays;
        _hurryUpActive = false;
        _hurryUpOffenseLineup = [];
        _hurryUpDefenseLineup = [];
        _hurryUpOffenseSubstitutions = [];
        _hurryUpDefenseSubstitutions = [];
        _hurryUpOffenseSubstitutions = [];
        _hurryUpDefenseSubstitutions = [];
        _lastAcceleratedClockRunoffTicks = 0;

        bool legalInBoundsHurryUp = wasScrimmage &&
            !hadWarningAtWhistle &&
            !_down.IsKickoff &&
            !_down.IsTryAttempt &&
            !_untimed &&
            !ruling.PossessionChanged &&
            ruling.ScoringKind == ScoringKind.None &&
            ruling.PointsAwarded == 0 &&
            ruling.OutcomeKind is not (PlayOutcomeKind.IncompletePass or PlayOutcomeKind.NoPlay or
                PlayOutcomeKind.Touchback or PlayOutcomeKind.TurnoverOnDowns or PlayOutcomeKind.Safety or
                PlayOutcomeKind.Touchdown or PlayOutcomeKind.Try or PlayOutcomeKind.Kick) &&
            ruling.Penalties.IsDefaultOrEmpty &&
            !ruling.ClockStops &&
            _gameClock.Running &&
            _gameClock.RemainingTicks > 0 &&
            completedOffenseId is not null &&
            completedDefenseId is not null &&
            _possession == offense;

        if (legalInBoundsHurryUp)
        {
            _lastScrimmageOffenseId = completedOffenseId;
            _lastScrimmageDefenseId = completedDefenseId;
            _lastScrimmagePossession = offense;
            _lastScrimmageOffenseLineup = completedOffenseLineup;
            _lastScrimmageDefenseLineup = completedDefenseLineup;
            _lastScrimmageOffenseSubstitutions = completedOffenseSubs;
            _lastScrimmageDefenseSubstitutions = completedDefenseSubs;
            _hurryUpEligible = true;
            if (_hurryUpRequested &&
                _hurryUpRequestedPlayId is not null &&
                (!_offense.TryGetValue(_hurryUpRequestedPlayId, out PlayDefinition? requestedPlay) ||
                 !AreOffensePlaysPersonnelCompatible(_offense[completedOffenseId!], requestedPlay)))
            {
                _hurryUpRequested = false;
                _hurryUpRequestedPlayId = null;
            }
        }
        else
        {
            _hurryUpEligible = false;
            _hurryUpRequested = false;
            _hurryUpRequestedPlayId = null;
            if (ruling.PossessionChanged || ruling.ScoringKind != ScoringKind.None || _down.IsKickoff || _down.IsTryAttempt)
            {
                _lastScrimmageOffenseId = null;
                _lastScrimmageDefenseId = null;
                _lastScrimmagePossession = null;
                _lastScrimmageOffenseLineup = [];
                _lastScrimmageDefenseLineup = [];
                _lastScrimmageOffenseSubstitutions = [];
                _lastScrimmageDefenseSubstitutions = [];
            }
        }

        _homeFatigue?.RecoverBetweenPlays();
        _awayFatigue?.RecoverBetweenPlays();
        _playClock = NewPlayClock(ruling.PlayClockResetSeconds);
        bool runningBetweenPlays = _gameClock.Running && !_down.IsTryAttempt && !_down.IsKickoff;
        bool bothAi = _config.HomeControl == ControlMode.Ai && _config.AwayControl == ControlMode.Ai;
        _betweenPlaysUntil = _tick + (runningBetweenPlays && bothAi ? 1 : 1);
    }

    private void EmitPlayOutcome(PlayRuling ruling, TeamSide offense)
    {
        ExhibitionEventKind? outcome = ruling.ScoringKind switch
        {
            ScoringKind.Touchdown => ExhibitionEventKind.Touchdown,
            ScoringKind.Safety => ExhibitionEventKind.Safety,
            ScoringKind.FieldGoal => ExhibitionEventKind.FieldGoalGood,
            ScoringKind.ExtraPoint => ExhibitionEventKind.ExtraPointGood,
            ScoringKind.TwoPoint or ScoringKind.DefensiveTwoPoint => ExhibitionEventKind.TwoPointGood,
            _ => ruling.OutcomeKind switch
            {
                PlayOutcomeKind.Touchback => ExhibitionEventKind.Touchback,
                PlayOutcomeKind.TurnoverOnDowns => ExhibitionEventKind.TurnoverOnDowns,
                PlayOutcomeKind.Try when !ruling.ReplayDown && _tryOption == TryOption.ExtraPoint =>
                    ExhibitionEventKind.ExtraPointMissed,
                PlayOutcomeKind.Try when !ruling.ReplayDown => ExhibitionEventKind.TwoPointFailed,
                PlayOutcomeKind.Kick when _pendingKick?.Kind == KickKind.FieldGoal => ExhibitionEventKind.FieldGoalMissed,
                _ => null
            }
        };
        if (outcome is { } fact)
        {
            Emit(fact, ruling.ScoringTeam ?? ruling.NextPossessionTeam, ruling: ruling);
        }

        if (ruling.PossessionChanged && ruling.OutcomeKind is not (PlayOutcomeKind.Touchback or
            PlayOutcomeKind.TurnoverOnDowns or PlayOutcomeKind.Safety or PlayOutcomeKind.Try) && !_down.IsKickoff &&
            _pendingKick?.Kind != KickKind.Punt)
        {
            Emit(ExhibitionEventKind.Turnover, ruling.NextPossessionTeam, ruling: ruling);
        }

        if (ruling.FirstDownEarned)
        {
            Emit(ExhibitionEventKind.FirstDown, offense, ruling: ruling);
        }
    }

    private void Award(TeamSide team, int points)
    {
        int quarterIndex = _gameClock.Quarter - 1;
        if (team == TeamSide.Home)
        {
            _score = _score with
            {
                HomeScore = _score.HomeScore + points,
                HomeQuarterScores = _score.HomeQuarterScores.SetItem(quarterIndex, _score.HomeQuarterScores[quarterIndex] + points)
            };
        }
        else
        {
            _score = _score with
            {
                AwayScore = _score.AwayScore + points,
                AwayQuarterScores = _score.AwayQuarterScores.SetItem(quarterIndex, _score.AwayQuarterScores[quarterIndex] + points)
            };
        }
    }

    private void AdvanceBetweenPlays(bool force)
    {
        if (OvertimeDecided())
        {
            EndPeriod();
        }
        else if (_gameClock.RemainingTicks == 0 && !_down.IsTryAttempt && !_untimed)
        {
            EndPeriod();
        }
        else if (force || _tick >= _betweenPlaysUntil)
        {
            if (TryCallAiTimeout())
            {
                return;
            }

            if (_hurryUpRequested && CanRunHurryUp(_hurryUpRequestedPlayId))
            {
                EnterHurryUp(_hurryUpRequestedPlayId);
                return;
            }

            if (Control(_possession) == ControlMode.Ai &&
                CanRunHurryUp(requestedPlayId: null) &&
                _coach is not null &&
                _coach.ShouldUseHurryUp(Publish(), _possession))
            {
                EnterHurryUp(requestedOffensePlayId: null);
                return;
            }

            if (!_config.AcceleratedClockFloorSeconds.HasValue && ApplyAiHuddleRunoff())
            {
                return;
            }

            EnterSelection();
        }
    }

    private bool TryCallAiTimeout()
    {
        if (_coach is null || _down.IsTryAttempt || _down.IsKickoff || _gameClock.RemainingTicks <= 0)
        {
            return false;
        }

        bool delayRisk = _phase == ExhibitionPhase.PreSnap && _playClock.Running &&
            _playClock.RemainingTicks is > 0 and <= 90;
        if (!_gameClock.Running && !delayRisk)
        {
            return false;
        }

        ExhibitionSnapshot current = Publish();
        TeamSide defense = ScrimmageSpots.Other(_possession);
        if (Control(defense) == ControlMode.Ai && Timeouts(defense) > 0 && _coach.ShouldCallTimeout(current, defense))
        {
            CallTimeout(defense);
            return true;
        }

        if (Control(_possession) == ControlMode.Ai && Timeouts(_possession) > 0 && _coach.ShouldCallTimeout(current, _possession))
        {
            CallTimeout(_possession);
            return true;
        }

        return false;
    }

    private bool ApplyAiHuddleRunoff()
    {
        bool bothAi = _config.HomeControl == ControlMode.Ai && _config.AwayControl == ControlMode.Ai;
        if (!bothAi || !_gameClock.Running || _down.IsTryAttempt || _down.IsKickoff || _gameClock.RemainingTicks <= 0)
        {
            return false;
        }

        TeamDefinition? offenseTeam = _possession == TeamSide.Home ? _homeTeam : _awayTeam;
        float tempo = offenseTeam?.Tendencies.Tempo ?? 0.50f;
        bool trailingOrTied = _possession == TeamSide.Home
            ? _score.HomeScore <= _score.AwayScore
            : _score.AwayScore <= _score.HomeScore;
        bool lateHurryUp = (_gameClock.Quarter == 2 || _gameClock.Quarter >= 4) &&
            _gameClock.RemainingTicks <= 150 * TickRateHz && trailingOrTied;
        float quarterScale = Math.Clamp(_gameClock.QuarterLengthTicks / (900f * TickRateHz), 0.30f, 1.0f);
        int huddleSeconds = string.Equals(_offenseId, "qb-kneel", StringComparison.Ordinal)
            ? 37
            : lateHurryUp
                ? (int)MathF.Round(11f * quarterScale)
                : (int)MathF.Round((37f - 8f * tempo) * quarterScale);
        int runoffTicks = Math.Clamp(huddleSeconds * TickRateHz, 3 * TickRateHz, 38 * TickRateHz);

        int nextRemaining = Math.Max(0, _gameClock.RemainingTicks - runoffTicks);
        if (_clockPolicy.CrossedTwoMinuteWarning(_gameClock, nextRemaining))
        {
            _gameClock = _gameClock with { RemainingTicks = _clockPolicy.TwoMinuteWarningTicks };
            AdministerTwoMinuteWarning(resetPlayClock: true);
            EnterSelection();
            return true;
        }

        _gameClock = _gameClock with { RemainingTicks = nextRemaining, Running = nextRemaining > 0 };
        if (nextRemaining == 0 && !_untimed)
        {
            EndPeriod();
            return true;
        }

        return false;
    }

    private void ClearHurryUp()
    {
        _hurryUpActive = false;
        _hurryUpEligible = false;
        _hurryUpRequested = false;
        _hurryUpRequestedPlayId = null;
        _hurryUpOffenseLineup = [];
        _hurryUpDefenseLineup = [];
        _hurryUpOffenseSubstitutions = [];
        _hurryUpDefenseSubstitutions = [];
    }

    private bool CanAdmitHurryUpRequest(string? playId) =>
        _phase switch
        {
            ExhibitionPhase.DeadBall => CanRequestHurryUpInDeadBall(playId),
            ExhibitionPhase.BetweenPlays => CanRunHurryUp(playId),
            ExhibitionPhase.PlaySelection => _offenseId is null && CanRunHurryUp(playId),
            _ => false
        };

    private bool CanRequestHurryUpInDeadBall(string? playId)
    {
        if (_pendingRuling is not { } ruling ||
            _down.IsKickoff || _down.IsTryAttempt || _untimed || _warningAtWhistle ||
            ruling.ClockStops || ruling.PossessionChanged ||
            ruling.ScoringKind != ScoringKind.None || ruling.PointsAwarded > 0 ||
            ruling.OutcomeKind is PlayOutcomeKind.IncompletePass or PlayOutcomeKind.NoPlay or
                PlayOutcomeKind.Touchback or PlayOutcomeKind.TurnoverOnDowns or PlayOutcomeKind.Safety or
                PlayOutcomeKind.Touchdown or PlayOutcomeKind.Try or PlayOutcomeKind.Kick ||
            !ruling.Penalties.IsDefaultOrEmpty ||
            !_gameClock.Running || _gameClock.RemainingTicks <= 0 ||
            _offenseId is null || _defenseId is null ||
            !_offense.TryGetValue(_offenseId, out PlayDefinition? currentOffense))
        {
            return false;
        }

        return playId is null ||
            (_offense.TryGetValue(playId, out PlayDefinition? candidate) &&
             AreOffensePlaysPersonnelCompatible(currentOffense, candidate));
    }

    private bool CanRunHurryUp(string? requestedPlayId)
    {
        if (!_hurryUpEligible ||
            _down.IsKickoff || _down.IsTryAttempt || _untimed ||
            !_gameClock.Running || _gameClock.RemainingTicks <= 0 ||
            _lastScrimmagePossession != _possession ||
            _lastScrimmageOffenseId is null || _lastScrimmageDefenseId is null ||
            !_offense.TryGetValue(_lastScrimmageOffenseId, out PlayDefinition? lastOffense) ||
            !_defense.ContainsKey(_lastScrimmageDefenseId))
        {
            return false;
        }

        return requestedPlayId is null ||
            (_offense.TryGetValue(requestedPlayId, out PlayDefinition? candidate) &&
             AreOffensePlaysPersonnelCompatible(lastOffense, candidate));
    }

    private void EnterHurryUp(string? requestedOffensePlayId)
    {
        _hurryUpRequested = false;
        _hurryUpRequestedPlayId = null;
        if (!CanRunHurryUp(requestedOffensePlayId))
        {
            ClearHurryUp();
            EnterSelection();
            return;
        }

        string referenceOffenseId = _lastScrimmageOffenseId!;
        string referenceDefenseId = _lastScrimmageDefenseId!;
        ImmutableArray<string> compatibleOffense = GetCompatibleOffensePlayIds(referenceOffenseId);
        string offenseId = requestedOffensePlayId is not null
            ? requestedOffensePlayId
            : Control(_possession) == ControlMode.Ai && _coach is not null
                ? AiChoice(_possession, true, compatibleOffense)
                : referenceOffenseId;

        TeamSide defense = ScrimmageSpots.Other(_possession);
        ImmutableArray<string> compatibleDefense = GetCompatibleDefensePlayIds(referenceDefenseId);
        string defenseId = Control(defense) == ControlMode.Ai && _coach is not null && compatibleDefense.Length > 1
            ? AiChoice(defense, false, compatibleDefense)
            : referenceDefenseId;

        bool bothAi = _config.HomeControl == ControlMode.Ai && _config.AwayControl == ControlMode.Ai;
        if (bothAi)
        {
            float quarterScale = Math.Clamp(_gameClock.QuarterLengthTicks / (900f * TickRateHz), 0.35f, 1.0f);
            int resetSeconds = string.Equals(offenseId, "qb-spike", StringComparison.Ordinal)
                ? Math.Max(3, (int)MathF.Round(4f * quarterScale))
                : Math.Max(3, (int)MathF.Round(6f * quarterScale));
            int resetTicks = Math.Clamp(resetSeconds * TickRateHz, 3 * TickRateHz, 7 * TickRateHz);
            int nextRemaining = Math.Max(0, _gameClock.RemainingTicks - resetTicks);
            if (_clockPolicy.CrossedTwoMinuteWarning(_gameClock, nextRemaining))
            {
                _gameClock = _gameClock with { RemainingTicks = _clockPolicy.TwoMinuteWarningTicks };
                AdministerTwoMinuteWarning(resetPlayClock: true);
                _skipClockTickThisStep = true;
                EnterSelection();
                return;
            }

            int actualBurn = _gameClock.RemainingTicks - nextRemaining;
            _gameClock = _gameClock with { RemainingTicks = nextRemaining, Running = nextRemaining > 0 };
            _playClock = _playClock with { RemainingTicks = Math.Max(0, _playClock.RemainingTicks - actualBurn) };
            if (nextRemaining == 0 && !_untimed)
            {
                EndPeriod();
                return;
            }
        }

        _hurryUpActive = true;
        _hurryUpEligible = false;
        _hurryUpOffenseLineup = _lastScrimmageOffenseLineup;
        _hurryUpDefenseLineup = _lastScrimmageDefenseLineup;
        _hurryUpOffenseSubstitutions = _lastScrimmageOffenseSubstitutions;
        _hurryUpDefenseSubstitutions = _lastScrimmageDefenseSubstitutions;
        _offenseId = offenseId;
        _defenseId = defenseId;
        _manualMotion = null;
        _motionUsedThisSnap = false;
        _offenseFlipped = false;
        _flipUsedForSelectedPlay = false;
        _lastAcceleratedClockRunoffTicks = 0;

        Emit(ExhibitionEventKind.HurryUpStarted, _possession, offenseId);
        Emit(ExhibitionEventKind.PlaySelected, _possession, offenseId);
        Emit(ExhibitionEventKind.PlaySelected, defense, defenseId);
        PreparePlay(newSnap: true);
    }

    private ImmutableArray<string> GetCompatibleOffensePlayIds(string referencePlayId)
    {
        PlayDefinition reference = _offense[referencePlayId];
        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (string id in _offenseIds)
        {
            if (AreOffensePlaysPersonnelCompatible(reference, _offense[id]))
            {
                builder.Add(id);
            }
        }

        return builder.Count > 0 ? builder.ToImmutable() : [referencePlayId];
    }

    private ImmutableArray<string> GetCompatibleDefensePlayIds(string referencePlayId)
    {
        PlayDefinition reference = _defense[referencePlayId];
        var builder = ImmutableArray.CreateBuilder<string>();
        foreach (string id in _defenseIds)
        {
            if (AreDefensePlaysPersonnelCompatible(reference, _defense[id]))
            {
                builder.Add(id);
            }
        }

        return builder.Count > 0 ? builder.ToImmutable() : [referencePlayId];
    }

    private static bool IsUniversalClockPlay(string playId) =>
        string.Equals(playId, "qb-spike", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(playId, "qb-kneel", StringComparison.OrdinalIgnoreCase);

    private static bool HasSamePersonnel(PlayDefinition first, PlayDefinition second)
    {
        if (first.Slots.Count != second.Slots.Count)
        {
            return false;
        }

        Span<int> counts = stackalloc int[16];
        for (int i = 0; i < first.Slots.Count; i++)
        {
            counts[(int)first.Slots[i].Role]++;
        }

        for (int i = 0; i < second.Slots.Count; i++)
        {
            int role = (int)second.Slots[i].Role;
            if (--counts[role] < 0)
            {
                return false;
            }
        }

        return true;
    }

    private static (ImmutableArray<RosterPlayerDefinition> Lineup, ImmutableArray<SlotAbilityOverride> Overrides)
        BuildLockedLineupOverrides(
            PlayDefinition play,
            ImmutableArray<RosterPlayerDefinition> lockedLineup,
            FatigueTracker? fatigue,
            int slotOffset)
    {
        PlaySlot[] slots = [.. play.Slots.OrderBy(static s => s.Slot)];
        var assigned = new RosterPlayerDefinition?[slots.Length];
        var used = new bool[lockedLineup.Length];

        // First pass: assign on-field players whose primary role matches the slot role.
        for (int s = 0; s < slots.Length; s++)
        {
            PositionRole role = slots[s].Role;
            for (int p = 0; p < lockedLineup.Length; p++)
            {
                if (!used[p] && lockedLineup[p].PrimaryRole == role)
                {
                    assigned[s] = lockedLineup[p];
                    used[p] = true;
                    break;
                }
            }
        }

        // Second pass: assign remaining on-field players deterministically (e.g., WR at TE/FB for qb-spike/qb-kneel).
        for (int s = 0; s < slots.Length; s++)
        {
            if (assigned[s] is not null)
            {
                continue;
            }

            for (int p = 0; p < lockedLineup.Length; p++)
            {
                if (!used[p])
                {
                    assigned[s] = lockedLineup[p];
                    used[p] = true;
                    break;
                }
            }
        }

        var lineup = ImmutableArray.CreateBuilder<RosterPlayerDefinition>(slots.Length);
        var overrides = ImmutableArray.CreateBuilder<SlotAbilityOverride>(slots.Length);
        for (int s = 0; s < slots.Length; s++)
        {
            RosterPlayerDefinition player = assigned[s]!;
            lineup.Add(player);
            PlayerPhysicalProperties physical = fatigue is null
                ? player.Physical
                : fatigue.ApplyPhysical(player.PlayerId, player.Physical);
            ContactAttributes contact = fatigue is null
                ? player.Contact
                : fatigue.ApplyContact(player.PlayerId, player.Contact);
            overrides.Add(new SlotAbilityOverride(
                slotOffset + s,
                physical,
                contact,
                player.Catch,
                player.Quarterback,
                player.Intelligence));
        }

        return (lineup.MoveToImmutable(), overrides.MoveToImmutable());
    }

    private void EndPeriod()
    {
        _resumeAfterBreak = _gameClock.Running || _lastRuling is { ClockStops: false };
        ClearPlay();
        ClearHurryUp();
        _lastScrimmageOffenseId = null;
        _lastScrimmageDefenseId = null;
        _lastScrimmagePossession = null;
        _lastScrimmageOffenseLineup = [];
        _lastScrimmageDefenseLineup = [];
        _lastScrimmageOffenseSubstitutions = [];
        _lastScrimmageDefenseSubstitutions = [];
        _lastAcceleratedClockRunoffTicks = 0;
        _offenseId = null;
        _defenseId = null;
        _manualMotion = null;
        _motionUsedThisSnap = false;
        _offenseFlipped = false;
        _flipUsedForSelectedPlay = false;
        _playClock = default;
        _gameClock = _gameClock with { Running = false };
        Emit(ExhibitionEventKind.QuarterEnded);
        if (_gameClock.IsOvertime)
        {
            if (_score.HomeScore == _score.AwayScore && !_config.Ruleset.OvertimeAllowTies)
            {
                StartOvertimePeriod();
            }
            else
            {
                Finish();
            }
        }
        else if (_gameClock.Quarter == 4)
        {
            if (_score.HomeScore == _score.AwayScore && _config.OvertimeEnabled)
            {
                StartOvertimePeriod();
            }
            else
            {
                Finish();
            }
        }
        else
        {
            _phase = _gameClock.Quarter == 2 ? ExhibitionPhase.Halftime : ExhibitionPhase.QuarterBreak;
            if (_phase == ExhibitionPhase.Halftime)
            {
                Emit(ExhibitionEventKind.Halftime);
            }
        }
    }

    private void StartNextQuarter()
    {
        bool halftime = _phase == ExhibitionPhase.Halftime;
        int next = _gameClock.Quarter + 1;
        _gameClock = _gameClock with
        {
            Quarter = next,
            RemainingTicks = _gameClock.QuarterLengthTicks,
            TwoMinuteWarningTriggered = false,
            Running = !halftime && _resumeAfterBreak
        };
        _resumeAfterBreak = false;
        if (halftime)
        {
            _homeFatigue?.RecoverHalftime();
            _awayFatigue?.RecoverHalftime();
            _score = _score with
            {
                HomeTimeouts = _config.Ruleset.TimeoutsPerHalf,
                AwayTimeouts = _config.Ruleset.TimeoutsPerHalf
            };
            SetKickoff(ScrimmageSpots.Other(_secondHalfReceiver));
        }
        else
        {
            _homeFatigue?.RecoverQuarterBreak();
            _awayFatigue?.RecoverQuarterBreak();
            _down = _down with { AttackSign = Direction(_possession) };
            // Teams change ends with the ball in the same place relative to the offense.
            _ballSpotY = -_ballSpotY;
        }

        EnterSelection();
    }

    private bool _resumeAfterBreak;

    private void StartOvertimePeriod()
    {
        int length = _config.Ruleset.OvertimePeriodLengthSeconds * TickRateHz;
        _gameClock = new GameClockState(_gameClock.Quarter + 1, true, _gameClock.OvertimePeriod + 1,
            length, false, false, length);
        _score = _score with
        {
            HomeQuarterScores = _score.HomeQuarterScores.Add(0),
            AwayQuarterScores = _score.AwayQuarterScores.Add(0),
            HomeTimeouts = _config.Ruleset.OvertimeTimeouts,
            AwayTimeouts = _config.Ruleset.OvertimeTimeouts
        };
        _overtimeCompleted = 0;
        _overtimeOpeningReceiver = null;
        _kickingTeam = null;
        _phase = ExhibitionPhase.OvertimeCoinToss;
    }

    private void CompleteDrive(TeamSide side)
    {
        if (_gameClock.IsOvertime)
        {
            _overtimeCompleted |= 1 << (int)side;
        }
    }

    private bool OvertimeDecided()
    {
        if (!_gameClock.IsOvertime || _score.HomeScore == _score.AwayScore)
        {
            return false;
        }

        bool openingSafety = _overtimeOpeningReceiver is { } receiver &&
            _overtimeCompleted == (1 << (int)receiver) &&
            _lastRuling is { ScoringKind: ScoringKind.Safety } safety &&
            safety.ScoringTeam == ScrimmageSpots.Other(receiver);
        if (_config.Ruleset.OvertimeBothTeamsPossess && _overtimeCompleted != 3 && !openingSafety)
        {
            return false;
        }

        return !_down.IsTryAttempt ||
            (_lastRuling?.ScoringTeam == TeamSide.Home ? _score.HomeScore > _score.AwayScore :
                _score.AwayScore > _score.HomeScore);
    }

    private void Finish()
    {
        _phase = ExhibitionPhase.Final;
        _kickingTeam = null;
        _down = _down with { IsKickoff = false };
        TeamSide? winner = _score.HomeScore == _score.AwayScore ? null :
            _score.HomeScore > _score.AwayScore ? TeamSide.Home : TeamSide.Away;
        Emit(ExhibitionEventKind.GameFinal, winner);
    }

    /// <summary>
    /// Lateral spot after a ruling. Kickoffs, tries and touchbacks start at the center; an incompletion or replayed
    /// down returns to the previous spot; otherwise the dead-ball spot moves to the nearer hash when outside them.
    /// </summary>
    private float NextBallSpotY(PlayRuling ruling) =>
        _down.IsKickoff || _down.IsTryAttempt || ruling.OutcomeKind == PlayOutcomeKind.Touchback ? 0f
        : ruling.ReplayDown || ruling.OutcomeKind is PlayOutcomeKind.IncompletePass or PlayOutcomeKind.NoPlay ? _ballSpotY
        : ScrimmageSpots.LateralSpot(ruling.SpotMeters.Y,
            FieldLayout.ForScrimmage(_config.Ruleset.FieldFormat).BallSpotHashYMeters);

    private void OpenDriveAt(float worldX)
    {
        int direction = Direction(_possession);
        float yards = Math.Clamp(ScrimmageSpots.OwnYards(worldX, direction), 0.001f, 99.999f);
        _down = _progression.StartSeries(yards, direction);
        _driveNumber++;
    }
}

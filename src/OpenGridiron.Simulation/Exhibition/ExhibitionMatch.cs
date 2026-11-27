// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Exhibition;

/// <summary>Single authoritative exhibition writer. Each call to AdvanceOneTick advances the game by 1/60 second.</summary>
public sealed partial class ExhibitionMatch : IDisposable
{
    public const int TickRateHz = 60;
    private const int AiReadyTicks = 2 * TickRateHz;
    private static readonly JsonSerializerOptions HashOptions = new() { IncludeFields = true };

    private readonly object _gate = new();
    private readonly ExhibitionConfig _config;
    private readonly SortedDictionary<string, PlayDefinition> _offense;
    private readonly SortedDictionary<string, PlayDefinition> _defense;
    private readonly ImmutableArray<string> _offenseIds;
    private readonly ImmutableArray<string> _defenseIds;
    private readonly string _catalogHash;
    private readonly IGameProgression _progression;
    private readonly ISpecialTeamsResolver? _specialTeams;
    private readonly ISituationalAiCoach? _coach;
    private readonly IExhibitionStatsRecorder? _stats;
    private readonly List<MatchSnapshot> _history = [];
    private readonly List<SimulationEvent> _simulationEvents = [];
    private readonly List<ExhibitionEvent> _tickEvents = [];
    private readonly long[] _sequences = new long[2];

    private MatchId _matchId;
    private long _tick;
    private long _preSnapTick;
    private long _playTickOffset;
    private int _playIdentity;
    private int _playNumber;
    private int _driveNumber;
    private int _overtimeCompleted;
    private bool _untimed;
    private bool _restartOnReady;
    private bool _advancing;
    private bool _disposed;
    private TeamSide _possession;
    private TeamSide _secondHalfReceiver;
    private TeamSide? _kickingTeam;
    private ExhibitionPhase _phase;
    private GameClockState _gameClock;
    private PlayClockState _playClock;
    private ScoreState _score = new(0, 0, [0, 0, 0, 0], [0, 0, 0, 0], 0, 0);
    private DownDistanceState _down;
    private string? _offenseId;
    private string? _defenseId;
    private TryOption _tryOption;
    private MatchRunner? _runner;
    private string? _playHash;
    private string? _historyHash;
    private PlayRuling? _pendingRuling;
    private PlayRuling? _lastRuling;
    private KickOutcomeSnapshot? _pendingKick;
    private KickOutcomeSnapshot? _lastKick;
    private ExhibitionCommand? _queued;
    private ExhibitionPlayCommit? _playCommit;
    private ExhibitionSnapshot _snapshot;
    private ImmutableList<ExhibitionEvent> _events = [];
    private SplitMix64 _administrationRandom;
    private SplitMix64 _playsRandom;
    private SplitMix64 _coachRandom;
    private SplitMix64 _kickRandom;

    public ExhibitionMatch(ExhibitionConfig config, IEnumerable<PlayDefinition> offense,
        IEnumerable<PlayDefinition> defense, MatchId? matchId = null, IGameProgression? progression = null,
        ISpecialTeamsResolver? specialTeams = null, ISituationalAiCoach? coach = null,
        IExhibitionStatsRecorder? stats = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        RulesetCatalog.Validate(config.Ruleset);
        _config = config;
        _offense = FreezePlaybook(offense, offenseBook: true);
        _defense = FreezePlaybook(defense, offenseBook: false);
        _offenseIds = [.. _offense.Keys];
        _defenseIds = [.. _defense.Keys];
        _catalogHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(
            _offense.Values.Concat(_defense.Values).Select(PlaybookLoader.ComputeDigest)))));
        _progression = progression ?? new BaselineGameProgression();
        _specialTeams = specialTeams;
        _coach = coach;
        _stats = stats;
        Reset(matchId ?? new MatchId(1));
        _snapshot = Publish();
    }

    public ExhibitionSnapshot Snapshot => Volatile.Read(ref _snapshot);
    public ImmutableList<ExhibitionEvent> Events => Volatile.Read(ref _events);
    public ImmutableArray<string> OffensePlayIds => _offenseIds;
    public ImmutableArray<string> DefensePlayIds => _defenseIds;

    /// <summary>Admits at most one game-level command for the next tick, with per-team sequence numbers.</summary>
    public bool Submit(TeamSide authenticatedTeam, ExhibitionCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_advancing || _queued is not null || !command.IsWellFormed() || command.Team != authenticatedTeam ||
                command.MatchId != _matchId || command.IntendedTick.Value != _tick + 1 ||
                command.Sequence <= _sequences[(int)command.Team] || !Allows(command))
            {
                return false;
            }

            _queued = command;
            _sequences[(int)command.Team] = command.Sequence;
            return true;
        }
    }

    /// <summary>Admits a command for the active play using that play's identity and tick, with team and controller ownership.</summary>
    public CommandReceipt SubmitPlayer(TeamSide authenticatedTeam, in CommandEnvelope command)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!Enum.IsDefined(authenticatedTeam) || Control(authenticatedTeam) != ControlMode.Human ||
                command.ControllerId.Value != (authenticatedTeam == _possession ? 1 : 2))
            {
                return new CommandReceipt(CommandRejection.UnauthorizedController);
            }

            return _advancing || _phase != ExhibitionPhase.LivePlay || _runner is null
                ? new CommandReceipt(CommandRejection.DisallowedPhase)
                : _runner.Submit(command.ControllerId, command);
        }
    }

    public ExhibitionCommit AdvanceOneTick()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_advancing)
            {
                throw new InvalidOperationException("An exhibition cannot recursively advance its own tick.");
            }

            _advancing = true;
            try
            {
                ExhibitionSnapshot before = Snapshot;
                _tickEvents.Clear();
                _playCommit = null;
                if (_phase != ExhibitionPhase.Final || _queued is not null)
                {
                    _tick = checked(_tick + 1);
                    ExhibitionCommand? command = _queued;
                    _queued = null;
                    if (command is not null)
                    {
                        Apply(command);
                        if (_phase == before.Phase && command.Kind != ExhibitionCommandKind.CallTimeout)
                        {
                            TickClocks();
                        }
                    }
                    else
                    {
                        TickClocks();
                        if (_phase == before.Phase)
                        {
                            AdvancePhase();
                        }
                    }
                }

                var commit = new ExhibitionCommit(before, Publish(), [.. _tickEvents], _playCommit);
                Volatile.Write(ref _events, _events.AddRange(commit.Events));
                Volatile.Write(ref _snapshot, commit.After);
                if (before.GameTick != commit.After.GameTick)
                {
                    _stats?.Record(commit);
                }

                return commit;
            }
            finally
            {
                _advancing = false;
            }
        }
    }

    private bool Allows(ExhibitionCommand command)
    {
        bool offense = command.Team == _possession;
        return command.Kind switch
        {
            ExhibitionCommandKind.AdvancePhase => _phase is ExhibitionPhase.Setup or ExhibitionPhase.Pregame or
                ExhibitionPhase.DeadBall or ExhibitionPhase.BetweenPlays or ExhibitionPhase.QuarterBreak or
                ExhibitionPhase.Halftime or ExhibitionPhase.Overtime,
            ExhibitionCommandKind.ChooseCoinToss => command.Team == TeamSide.Away &&
                (_phase == ExhibitionPhase.CoinToss ||
                 _phase == ExhibitionPhase.OvertimeCoinToss && command.TossChoice != CoinTossChoice.Defer),
            ExhibitionCommandKind.SelectOffensePlay => offense && CanSelectScrimmage() && _offense.ContainsKey(command.PlayId!),
            ExhibitionCommandKind.SelectDefensePlay => !offense && CanSelectScrimmage() && _defense.ContainsKey(command.PlayId!),
            ExhibitionCommandKind.Audible => offense && _phase == ExhibitionPhase.PreSnap &&
                _runner is not null && _offense.ContainsKey(command.PlayId!),
            ExhibitionCommandKind.CallTimeout => _phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap &&
                !_down.IsKickoff && !_down.IsTryAttempt && Timeouts(command.Team) > 0,
            ExhibitionCommandKind.Snap => _phase == ExhibitionPhase.PreSnap &&
                (offense && _runner is not null || command.Team == _kickingTeam && _down.IsKickoff && _specialTeams is null),
            ExhibitionCommandKind.AcceptPenalty or ExhibitionCommandKind.DeclinePenalty =>
                _phase == ExhibitionPhase.PenaltyEnforcement && TeamDecidingPenalty() == command.Team,
            ExhibitionCommandKind.KickIntent => CanKick(command.Team, command.Kick!.Value.Kind),
            ExhibitionCommandKind.ChooseTryOption => offense && _phase == ExhibitionPhase.PlaySelection &&
                _down.IsTryAttempt && (_specialTeams is not null || command.Try == TryOption.TwoPoint),
            ExhibitionCommandKind.Rematch => _phase == ExhibitionPhase.Final && _matchId.Value < int.MaxValue,
            _ => false
        };
    }

    private bool CanSelectScrimmage() => _phase == ExhibitionPhase.PlaySelection &&
        !_down.IsKickoff && (!_down.IsTryAttempt || _tryOption == TryOption.TwoPoint);

    private void Apply(ExhibitionCommand command)
    {
        switch (command.Kind)
        {
            case ExhibitionCommandKind.AdvancePhase: AdvancePhase(force: true); break;
            case ExhibitionCommandKind.ChooseCoinToss: ResolveToss(command.TossCall!.Value, command.TossChoice!.Value); break;
            case ExhibitionCommandKind.SelectOffensePlay: SelectPlay(command.PlayId!, true); break;
            case ExhibitionCommandKind.SelectDefensePlay: SelectPlay(command.PlayId!, false); break;
            case ExhibitionCommandKind.Audible:
                SelectPlay(command.PlayId!, true);
                break;
            case ExhibitionCommandKind.CallTimeout: CallTimeout(command.Team); break;
            case ExhibitionCommandKind.Snap:
                if (_down.IsKickoff)
                {
                    ResolveKick(new KickIntent(KickKind.Kickoff, 1, 0, MathF.PI / 4));
                }
                else
                {
                    Snap();
                }

                break;
            case ExhibitionCommandKind.AcceptPenalty: AdjudicatePenalty(accept: true); break;
            case ExhibitionCommandKind.DeclinePenalty: AdjudicatePenalty(accept: false); break;
            case ExhibitionCommandKind.KickIntent: ResolveKick(command.Kick!.Value); break;
            case ExhibitionCommandKind.ChooseTryOption:
                SetTryOption(command.Try!.Value);
                break;
            case ExhibitionCommandKind.Rematch: Reset(new MatchId(_matchId.Value + 1)); break;
        }
    }

    private void AdvancePhase(bool force = false)
    {
        switch (_phase)
        {
            case ExhibitionPhase.Setup:
                Emit(ExhibitionEventKind.GameStarted);
                _phase = ExhibitionPhase.CoinToss;
                break;
            case ExhibitionPhase.CoinToss:
            case ExhibitionPhase.OvertimeCoinToss:
                if (Control(TeamSide.Away) == ControlMode.Ai)
                {
                    ResolveToss(CoinTossCall.Heads, CoinTossChoice.Receive);
                }

                break;
            case ExhibitionPhase.Pregame:
            case ExhibitionPhase.Overtime:
                EnterSelection();
                break;
            case ExhibitionPhase.PlaySelection:
                if (_down.IsTryAttempt && _offenseId is null && _tryOption == TryOption.TwoPoint &&
                    Control(_possession) == ControlMode.Ai && _specialTeams is not null &&
                    _coach?.SelectTry(Snapshot, _possession, _coachRandom.Next()) == TryOption.ExtraPoint)
                {
                    SetTryOption(TryOption.ExtraPoint);
                }

                if (_down.IsKickoff || _down.IsTryAttempt && _tryOption == TryOption.ExtraPoint &&
                    Control(_possession) == ControlMode.Ai)
                {
                    _preSnapTick = _tick;
                    _phase = ExhibitionPhase.PreSnap;
                }
                else if (CanSelectScrimmage())
                {
                    SelectAiPlays();
                }

                break;
            case ExhibitionPhase.PreSnap:
                AdvancePreSnap();
                break;
            case ExhibitionPhase.LivePlay:
                AdvancePlay();
                break;
            case ExhibitionPhase.DeadBall:
                if (_pendingRuling!.Penalties.IsEmpty)
                {
                    CommitRuling(_pendingRuling);
                }
                else
                {
                    _phase = ExhibitionPhase.PenaltyEnforcement;
                }

                break;
            case ExhibitionPhase.PenaltyEnforcement:
                if (Control(TeamDecidingPenalty()) == ControlMode.Ai ||
                    PenaltyEnforcer.HasOpposingLiveFouls(_pendingRuling!) &&
                    !_pendingRuling!.Penalties.Any(static flag => flag.DeadBallFoul))
                {
                    AdjudicatePenalty(accept: true);
                }

                break;
            case ExhibitionPhase.BetweenPlays:
                AdvanceBetweenPlays(force);
                break;
            case ExhibitionPhase.QuarterBreak:
            case ExhibitionPhase.Halftime:
                StartNextQuarter();
                break;
        }
    }

    private void TickClocks()
    {
        if (_phase is ExhibitionPhase.LivePlay or ExhibitionPhase.BetweenPlays or
            ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap)
        {
            _gameClock = _progression.TickClock(_gameClock);
            if (_phase != ExhibitionPhase.LivePlay && CheckWarning())
            {
                return;
            }
        }

        if (_phase is not (ExhibitionPhase.BetweenPlays or ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap))
        {
            return;
        }

        if (_gameClock.RemainingTicks == 0 && !_down.IsTryAttempt && !_untimed)
        {
            EndPeriod();
            return;
        }

        if (!_playClock.Running)
        {
            return;
        }

        _playClock = _playClock with { RemainingTicks = Math.Max(0, _playClock.RemainingTicks - 1) };
        if (_down.IsKickoff)
        {
            return;
        }

        float los = ScrimmageSpots.WorldX(_down.LineOfScrimmageYardsFromOwnGoal, _down.AttackSign);
        PenaltyFlag? delay = PenaltyDetector.CheckDelayOfGame(_playClock, new SimulationTick(_tick), _possession, los);
        if (delay is not null)
        {
            SetPendingRuling(PlayOfficiating.NoPlay(_down, _possession, _config.Ruleset, delay));
        }
    }

    private bool CheckWarning()
    {
        if ((_gameClock.Quarter != 2 && _gameClock.Quarter < 4) ||
            _gameClock.TwoMinuteWarningTriggered || _gameClock.RemainingTicks > _config.Ruleset.TwoMinuteWarningSeconds * TickRateHz ||
            _down.IsKickoff || _down.IsTryAttempt)
        {
            return false;
        }

        _gameClock = _gameClock with { Running = false, TwoMinuteWarningTriggered = true };
        _restartOnReady = false;
        if (_phase != ExhibitionPhase.LivePlay)
        {
            _playClock = NewPlayClock(_config.Ruleset.AdministrativePlayClockSeconds);
        }

        Emit(ExhibitionEventKind.TwoMinuteWarning);
        return true;
    }

    private void SelectAiPlays()
    {
        if (_offenseId is null && Control(_possession) == ControlMode.Ai)
        {
            SelectPlay(AiChoice(_possession, true, _offenseIds), true);
        }

        TeamSide defense = ScrimmageSpots.Other(_possession);
        if (_defenseId is null && Control(defense) == ControlMode.Ai)
        {
            SelectPlay(AiChoice(defense, false, _defenseIds), false);
        }
    }

    private string AiChoice(TeamSide team, bool offense, ImmutableArray<string> choices)
    {
        ulong seed = _coachRandom.Next();
        string? id = _coach?.SelectPlay(Snapshot, team, offense, choices, seed);
        return id is not null && choices.Contains(id, StringComparer.Ordinal) ? id : choices[(int)(seed % (ulong)choices.Length)];
    }

    private void SelectPlay(string id, bool offense)
    {
        if (offense)
        {
            _offenseId = id;
        }
        else
        {
            _defenseId = id;
        }

        Emit(ExhibitionEventKind.PlaySelected, offense ? _possession : ScrimmageSpots.Other(_possession), id);
        if (_offenseId is not null && _defenseId is not null)
        {
            PreparePlay();
        }
    }

    private void PreparePlay()
    {
        ClearPlay();
        float los = ScrimmageSpots.WorldX(_down.LineOfScrimmageYardsFromOwnGoal, _down.AttackSign);
        var options = new PlayOptions(_offense[_offenseId!], _defense[_defenseId!], Seed: _playsRandom.Next(),
            ScriptedQuarterback: Control(_possession) == ControlMode.Ai, LineOfScrimmageXMeters: los,
            AttackSign: _down.AttackSign, FullField: true);
        _runner = PlayDrill.Create(options, new MatchId(checked(++_playIdentity)));
        _playHash = _runner.ComputeStateHash();
        _preSnapTick = _tick;
        _phase = ExhibitionPhase.PreSnap;
    }

    private void AdvancePreSnap()
    {
        if (_tick - _preSnapTick < AiReadyTicks && _playClock.RemainingTicks > 1)
        {
            return;
        }

        TeamSide kicking = _kickingTeam ?? _possession;
        if (_specialTeams is not null && Control(kicking) == ControlMode.Ai &&
            _coach?.SelectKick(Snapshot, kicking, _coachRandom.Next()) is { } choice && choice.IsValid() &&
            CanKick(kicking, choice.Kind))
        {
            ResolveKick(choice);
        }
        else if (_down.IsKickoff && (_specialTeams is null || Control(kicking) == ControlMode.Ai))
        {
            ResolveKick(new KickIntent(KickKind.Kickoff, 1, 0, MathF.PI / 4));
        }
        else if (_down.IsTryAttempt && _tryOption == TryOption.ExtraPoint && Control(_possession) == ControlMode.Ai)
        {
            ResolveKick(new KickIntent(KickKind.ExtraPoint, 0.8f, 0, MathF.PI / 4));
        }
        else if (_runner is not null && Control(_possession) == ControlMode.Ai)
        {
            Snap();
        }
    }

    private void Snap()
    {
        MatchSnapshot alignment = _runner!.Snapshot;
        float los = ScrimmageSpots.WorldX(_down.LineOfScrimmageYardsFromOwnGoal, _down.AttackSign);
        _pendingFlags = AlignmentValidator.Inspect(alignment, _offense[_offenseId!], los, _down.AttackSign,
            _possession, new SimulationTick(_tick));
        foreach (PenaltyFlag flag in _pendingFlags)
        {
            Emit(ExhibitionEventKind.PenaltyFlagged, flag.OffendingTeam, penalty: flag);
        }

        _history.Add(alignment);
        _historyHash = _playHash;
        _playTickOffset = _tick;
        _playNumber++;
        _phase = ExhibitionPhase.LivePlay;
        _gameClock = _gameClock with { Running = !_down.IsTryAttempt && _gameClock.RemainingTicks > 0 };
        _playClock = _playClock with { Running = false };
        Emit(ExhibitionEventKind.Snap, _possession);
    }

    private ImmutableArray<PenaltyFlag> _pendingFlags = [];

    private void AdvancePlay()
    {
        StepResult result = _runner!.AdvanceOneTick();
        _history.Add(result.Snapshot);
        _simulationEvents.AddRange(result.Events);
        _playHash = _runner.ComputeStateHash();
        _historyHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(_historyHash + _playHash)));
        if (result.Snapshot.Contact?.Diagnostics?.RepState != ContactRepState.Ended)
        {
            return;
        }

        _warningAtWhistle = CheckWarning();
        ImmutableArray<PenaltyFlag> live = PenaltyDetector.InspectLivePlay(_history, _simulationEvents,
            _offense[_offenseId!], _down, _possession, _playTickOffset);
        SetPendingRuling(PlayOfficiating.Rule(_history, _simulationEvents, _config.Ruleset,
            _down, _possession, _gameClock, _pendingFlags.AddRange(live)), _pendingFlags.Length);
    }

    private void SetPendingRuling(PlayRuling ruling, int previouslyFlagged = 0)
    {
        for (int i = previouslyFlagged; i < ruling.Penalties.Length; i++)
        {
            PenaltyFlag flag = ruling.Penalties[i];
            Emit(ExhibitionEventKind.PenaltyFlagged, flag.OffendingTeam, penalty: flag);
        }

        _pendingRuling = ruling;
        _phase = ExhibitionPhase.DeadBall;
        _playClock = _playClock with { RemainingTicks = Math.Max(0, _playClock.RemainingTicks), Running = false };
        if (ruling.ClockStops || !ruling.Penalties.IsEmpty || _warningAtWhistle)
        {
            _gameClock = _gameClock with { Running = false };
        }
    }

    private TeamSide TeamDecidingPenalty() => ScrimmageSpots.Other(_pendingRuling!.Penalties[0].OffendingTeam);

    private void AdjudicatePenalty(bool accept)
    {
        PlayRuling ruling = _pendingRuling!;
        PenaltyDecisionKind decision = !accept ? PenaltyDecisionKind.Decline :
            PenaltyEnforcer.HasOpposingLiveFouls(ruling) && !ruling.Penalties.Any(static flag => flag.DeadBallFoul)
                ? PenaltyDecisionKind.Offsetting : PenaltyDecisionKind.Accept;
        GameClockState clock = _gameClock with
        {
            Running = !_warningAtWhistle && !ruling.ClockStops && _gameClock.RemainingTicks > 0
        };
        PlayRuling adjudicated = PenaltyEnforcer.Resolve(ruling, decision, _down, _possession, clock, _config.Ruleset);
        if (decision == PenaltyDecisionKind.Decline || decision == PenaltyDecisionKind.Offsetting)
        {
            foreach (PenaltyFlag flag in ruling.Penalties)
            {
                Emit(decision == PenaltyDecisionKind.Decline ? ExhibitionEventKind.PenaltyDeclined :
                    ExhibitionEventKind.PenaltyEnforced, flag.OffendingTeam, decision.ToString(), penalty: flag);
            }
        }
        else
        {
            PenaltyFlag applied = ruling.Penalties.FirstOrDefault(static flag => flag.DeadBallFoul) ?? ruling.Penalties[0];
            Emit(ExhibitionEventKind.PenaltyEnforced, applied.OffendingTeam, decision.ToString(), penalty: applied);
            foreach (PenaltyFlag flag in ruling.Penalties)
            {
                if (flag != applied)
                {
                    Emit(ExhibitionEventKind.PenaltyDeclined, flag.OffendingTeam, penalty: flag);
                }
            }
        }

        CommitRuling(adjudicated);
    }

    private void Emit(ExhibitionEventKind kind, TeamSide? team = null, string? detail = null,
        PlayRuling? ruling = null, PenaltyFlag? penalty = null) =>
        _tickEvents.Add(new ExhibitionEvent(new SimulationTick(_tick), _tickEvents.Count, kind, team, detail, ruling, penalty));

    private void ClearPlay()
    {
        _runner?.Dispose();
        _runner = null;
        _history.Clear();
        _simulationEvents.Clear();
        _pendingFlags = [];
        _playHash = null;
        _historyHash = null;
    }

    private ControlMode Control(TeamSide team) => team == TeamSide.Home ? _config.HomeControl : _config.AwayControl;

    private ExhibitionSnapshot Publish()
    {
        bool final = _phase == ExhibitionPhase.Final;
        TeamSide? winner = !final || _score.HomeScore == _score.AwayScore ? null :
            _score.HomeScore > _score.AwayScore ? TeamSide.Home : TeamSide.Away;
        var snapshot = new ExhibitionSnapshot(_matchId, new SimulationTick(_tick), _phase, _config, _possession,
            _kickingTeam, _score, _gameClock, _playClock, _down, null, _offenseId, _defenseId,
            _pendingRuling?.Penalties ?? _pendingFlags, _lastRuling, _playNumber, _driveNumber, winner,
            final && winner is null, string.Empty) { LastKick = _lastKick };
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 1,
            Snapshot = snapshot,
            _catalogHash,
            _secondHalfReceiver,
            _preSnapTick,
            _playTickOffset,
            _playIdentity,
            _betweenPlaysUntil,
            _playHash,
            _historyHash,
            _sequences,
            _overtimeCompleted,
            _overtimeOpeningReceiver,
            _untimed,
            _warningAtWhistle,
            _restartOnReady,
            _resumeAfterBreak,
            _pendingRuling,
            _pendingKick,
            _tryOption,
            Administration = _administrationRandom.State,
            Plays = _playsRandom.State,
            Coach = _coachRandom.State,
            Kicks = _kickRandom.State
        }, HashOptions);
        return snapshot with { StateHash = Convert.ToHexStringLower(SHA256.HashData(bytes)), ActivePlaySnapshot = _runner?.Snapshot };
    }

    private static SortedDictionary<string, PlayDefinition> FreezePlaybook(IEnumerable<PlayDefinition> definitions, bool offenseBook)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var plays = new SortedDictionary<string, PlayDefinition>(StringComparer.Ordinal);
        foreach (PlayDefinition definition in definitions)
        {
            ArgumentNullException.ThrowIfNull(definition);
            definition.Validate();
            if (definition.Id.Length > 80 || !char.IsAsciiLetterOrDigit(definition.Id[0]) ||
                !definition.Id.All(static c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') ||
                definition.Slots.Count != 11 || !definition.Slots.Select(static slot => slot.Slot).Order().SequenceEqual(Enumerable.Range(0, 11)) ||
                offenseBook && definition.Slots.Single(static slot => slot.Slot == 0).Role != PositionRole.Quarterback ||
                definition.Assignments.Any(static assignment => assignment.TargetSlot >= 11))
            {
                throw new ArgumentException("Exhibition requires valid named 11-slot plays with local targets.", nameof(definitions));
            }

            var frozen = definition with
            {
                Slots = [.. definition.Slots.OrderBy(static slot => slot.Slot)],
                Assignments = [.. definition.Assignments.OrderBy(static assignment => assignment.Slot)]
            };
            if (!plays.TryAdd(frozen.Id, frozen) || plays.Count > 256)
            {
                throw new ArgumentException("Exhibition play IDs must be unique and the playbook bounded.", nameof(definitions));
            }
        }

        if (plays.Count == 0)
        {
            throw new ArgumentException("Exhibition requires at least one play per side.", nameof(definitions));
        }

        return plays;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_advancing)
            {
                throw new InvalidOperationException("An exhibition cannot be disposed from one of its tick callbacks.");
            }

            ClearPlay();
            _disposed = true;
        }
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Simulation.Exhibition;

/// <summary>Single authoritative exhibition writer. Each call to AdvanceOneTick advances the game by 1/60 second.</summary>
public sealed partial class ExhibitionMatch : IDisposable
{
    public const int TickRateHz = 60;
    private const int AiReadyTicks = 2 * TickRateHz;
    private const int AiHurryUpReadyTicks = 1 * TickRateHz;
    /// <summary>
    /// Longest an AI kicking team holds a kickoff while a human receiving team has not yet called its return (#37).
    /// A committed call drops back to the normal ready interval.
    /// </summary>
    private const int AiKickoffReturnCallWindowTicks = 5 * TickRateHz;
    private const int AiKneelSnapPlayClockTicks = 2 * TickRateHz;
    /// <summary>Snap-to-knee interval after which a secured victory-formation kneel is dead by rule.</summary>
    private const int KneelDownTicks = TickRateHz / 2;
    private static readonly string[] QuickAudiblePreference =
    [
        "shotgun-slants", "shotgun-inside-zone", "shotgun-outside-zone", "two-minute-out", "shotgun-verticals"
    ];
    private static readonly JsonSerializerOptions HashOptions = new() { IncludeFields = true };

    private readonly object _gate = new();
    private readonly ExhibitionConfig _config;
    private readonly SortedDictionary<string, PlayDefinition> _offense;
    private readonly SortedDictionary<string, PlayDefinition> _defense;
    private readonly SortedDictionary<string, PlayDefinition> _kickDefense;
    private readonly ImmutableArray<string> _offenseIds;
    private readonly ImmutableArray<string> _defenseIds;
    private readonly ImmutableArray<string> _aiDefenseIds;
    private readonly string _catalogHash;
    private readonly IGameProgression _progression;
    private readonly ClockPolicy _clockPolicy;
    private readonly ISpecialTeamsResolver? _specialTeams;
    private readonly ISituationalAiCoach? _coach;
    private readonly IExhibitionStatsRecorder? _stats;
    private readonly TeamDefinition? _homeTeam;
    private readonly TeamDefinition? _awayTeam;
    private readonly FatigueTracker? _homeFatigue;
    private readonly FatigueTracker? _awayFatigue;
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
    private float _ballSpotY;
    private string? _offenseId;
    private string? _defenseId;
    private PlayMotion? _manualMotion;
    private bool _motionUsedThisSnap;
    private bool _offenseFlipped;
    private bool _flipUsedForSelectedPlay;
    private DefenderAlignmentOverride? _defenderReposition;
    private bool _repositionUsedThisSnap;
    private ulong? _alignmentSeed;
    private DefensiveStrengthCall _strengthCall;
    private DefensiveStrengthState? _defensiveStrength;
    private ProtectionSlide _protectionSlide;
    private bool _protectionSlideUsed;
    private HotRouteState? _hotRoute;
    private bool _hotRouteUsed;
    private PlayDefinition? _preparedOffensePlay;
    private TryOption _tryOption;
    private KickIntent? _plannedAiKick;
    private ReturnVariant? _returnCall;
    private MatchRunner? _runner;
    private ImmutableArray<RosterPlayerDefinition> _activeOffenseLineup = [];
    private ImmutableArray<RosterPlayerDefinition> _activeDefenseLineup = [];
    private ImmutableArray<DepthChartSubstitution> _activeOffenseSubstitutions = [];
    private ImmutableArray<DepthChartSubstitution> _activeDefenseSubstitutions = [];
    private ImmutableArray<RosterPlayerDefinition> _lastScrimmageOffenseLineup = [];
    private ImmutableArray<RosterPlayerDefinition> _lastScrimmageDefenseLineup = [];
    private ImmutableArray<DepthChartSubstitution> _lastScrimmageOffenseSubstitutions = [];
    private ImmutableArray<DepthChartSubstitution> _lastScrimmageDefenseSubstitutions = [];
    private ImmutableArray<RosterPlayerDefinition> _hurryUpOffenseLineup = [];
    private ImmutableArray<RosterPlayerDefinition> _hurryUpDefenseLineup = [];
    private ImmutableArray<DepthChartSubstitution> _hurryUpOffenseSubstitutions = [];
    private ImmutableArray<DepthChartSubstitution> _hurryUpDefenseSubstitutions = [];
    private string? _lastScrimmageOffenseId;
    private string? _lastScrimmageDefenseId;
    private TeamSide? _lastScrimmagePossession;
    private bool _hurryUpActive;
    private bool _hurryUpEligible;
    private bool _hurryUpRequested;
    private string? _hurryUpRequestedPlayId;
    private int _lastAcceleratedClockRunoffTicks;
    private bool _skipClockTickThisStep;
    private string? _playHash;
    private string? _historyHash;
    private PlayRuling? _pendingRuling;
    private PlayRuling? _lastRuling;
    private KickOutcomeSnapshot? _pendingKick;
    private KickOutcomeSnapshot? _lastKick;
    private ExhibitionCommand? _queued;
    private ExhibitionPlayCommit? _playCommit;
    private StepResult? _playStep;
    private ExhibitionSnapshot _snapshot;
    private ImmutableList<ExhibitionEvent> _events = [];
    private SplitMix64 _administrationRandom;
    private SplitMix64 _playsRandom;
    private SplitMix64 _coachRandom;
    private SplitMix64 _kickRandom;

    public ExhibitionMatch(ExhibitionConfig config, IEnumerable<PlayDefinition> offense,
        IEnumerable<PlayDefinition> defense, MatchId? matchId = null, IGameProgression? progression = null,
        ISpecialTeamsResolver? specialTeams = null, ISituationalAiCoach? coach = null,
        IExhibitionStatsRecorder? stats = null, TeamDefinition? homeTeam = null, TeamDefinition? awayTeam = null,
        IEnumerable<PlayDefinition>? kickDefense = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        config.Validate();
        RulesetCatalog.Validate(config.Ruleset);
        homeTeam?.Validate();
        awayTeam?.Validate();
        _config = config;
        _homeTeam = homeTeam;
        _awayTeam = awayTeam;
        if (homeTeam is not null && awayTeam is not null)
        {
            _homeFatigue = new FatigueTracker();
            _awayFatigue = new FatigueTracker();
        }

        _offense = FreezePlaybook(offense, offenseBook: true);
        _defense = FreezePlaybook(defense, offenseBook: false);
        _kickDefense = new SortedDictionary<string, PlayDefinition>(StringComparer.Ordinal);
        if (kickDefense is not null)
        {
            foreach (PlayDefinition play in kickDefense)
            {
                ArgumentNullException.ThrowIfNull(play);
                play.Validate();
                PlayDefinition frozen = play with
                {
                    Slots = play.Slots.ToImmutableArray(),
                    Assignments = play.Assignments.ToImmutableArray()
                };
                if (!_kickDefense.TryAdd(frozen.Id, frozen))
                {
                    throw new ArgumentException("Kick-defense play IDs must be unique.", nameof(kickDefense));
                }
            }
        }
        _offenseIds = [.. _offense.Keys];
        _defenseIds = [.. _defense.Keys];
        _aiDefenseIds = [.. _defenseIds.Where(id => Intelligence.Coverage.CoveragePlaybook.Find(id) is null)];
        if (_aiDefenseIds.IsEmpty) _aiDefenseIds = _defenseIds;
        _catalogHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(
            _offense.Values.Concat(_defense.Values).Select(PlaybookLoader.ComputeDigest)))));
        _progression = progression ?? new BaselineGameProgression();
        _clockPolicy = new ClockPolicy(config.Ruleset, TickRateHz);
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
    public IReadOnlyDictionary<string, PlayDefinition> OffensePlaybook => _offense;
    public IReadOnlyDictionary<string, PlayDefinition> DefensePlaybook => _defense;

    /// <summary>Gets the frozen place-kick defense used to validate a kicked try selection.</summary>
    public PlayDefinition GetPlaceKickDefense(string id) => _kickDefense[id];
    public TeamDefinition? HomeTeam => _homeTeam;
    public TeamDefinition? AwayTeam => _awayTeam;
    public ImmutableArray<RosterPlayerDefinition> ActiveOffenseLineup => _activeOffenseLineup;
    public ImmutableArray<RosterPlayerDefinition> ActiveDefenseLineup => _activeDefenseLineup;
    public ImmutableArray<DepthChartSubstitution> ActiveOffenseSubstitutions => _activeOffenseSubstitutions;
    public ImmutableArray<DepthChartSubstitution> ActiveDefenseSubstitutions => _activeDefenseSubstitutions;

    /// <summary>Returns the authoritative condition snapshot (stamina, fatigue, wear, availability) for one player.</summary>
    public PlayerConditionSnapshot GetPlayerCondition(TeamSide team, PlayerId rosterPlayerId)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            FatigueTracker? tracker = team == TeamSide.Home ? _homeFatigue : _awayFatigue;
            return tracker is not null
                ? tracker.GetCondition(rosterPlayerId, DepthChartOptions.DefaultSubstitutionThreshold)
                : new PlayerConditionSnapshot(rosterPlayerId, 1f, 0f, 0f, 1f, false, null, PlayerConditionBand.Fresh);
        }
    }

    /// <summary>Returns an authoritative unit and roster condition summary for one team.</summary>
    public TeamConditionSummary GetTeamCondition(TeamSide team)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            TeamDefinition? teamDef = team == TeamSide.Home ? _homeTeam : _awayTeam;
            FatigueTracker? tracker = team == TeamSide.Home ? _homeFatigue : _awayFatigue;
            if (teamDef is null || tracker is null)
            {
                return new TeamConditionSummary(team, 1f, 1f, 0f, 0, 0, 0, null, null, [], []);
            }

            bool isOffense = team == _possession;
            ImmutableArray<RosterPlayerDefinition> activeSideLineup = isOffense ? _activeOffenseLineup : _activeDefenseLineup;
            ImmutableArray<DepthChartSubstitution> activeSideSubs = isOffense
                ? _activeOffenseSubstitutions
                : _activeDefenseSubstitutions;
            bool hasLiveSideLineup = !activeSideLineup.IsDefaultOrEmpty &&
                _phase is ExhibitionPhase.PreSnap or ExhibitionPhase.LivePlay or ExhibitionPhase.DeadBall;

            ImmutableArray<RosterPlayerDefinition> unitPlayers;
            ImmutableArray<DepthChartSubstitution> unitSubs;
            if (hasLiveSideLineup)
            {
                unitPlayers = activeSideLineup;
                unitSubs = activeSideSubs;
            }
            else
            {
                string? previewPlayId = isOffense
                    ? (_offenseId ?? _lastScrimmageOffenseId ?? (_offenseIds.Length > 0 ? _offenseIds[0] : null))
                    : (_defenseId ?? _lastScrimmageDefenseId ?? (_defenseIds.Length > 0 ? _defenseIds[0] : null));
                PlayDefinition? previewPlay = previewPlayId is not null
                    ? (isOffense ? _offense.GetValueOrDefault(previewPlayId) : _defense.GetValueOrDefault(previewPlayId))
                    : null;
                if (previewPlay is not null)
                {
                    DepthChartResolution resolved = DepthChartResolver.Resolve(teamDef, previewPlay, isOffense, tracker);
                    unitPlayers = resolved.Lineup;
                    unitSubs = resolved.Substitutions;
                }
                else
                {
                    unitPlayers = [.. teamDef.Roster.Where(static p => p.DepthOrder == 1).Take(11)];
                    unitSubs = [];
                }
            }

            var rosterConditions = ImmutableArray.CreateBuilder<PlayerConditionSnapshot>(teamDef.Roster.Length);
            float highestWear = 0f;
            int fatiguedCount = 0;
            int wornCount = 0;
            int unavailableCount = 0;
            foreach (RosterPlayerDefinition player in teamDef.Roster.OrderBy(static p => p.PlayerId.Value))
            {
                PlayerConditionSnapshot cond = tracker.GetCondition(player.PlayerId, DepthChartOptions.DefaultSubstitutionThreshold);
                rosterConditions.Add(cond);
                if (cond.Wear > highestWear)
                {
                    highestWear = cond.Wear;
                }

                if (cond.Fatigue >= DepthChartOptions.DefaultSubstitutionThreshold)
                {
                    fatiguedCount++;
                }

                if (cond.Wear >= 0.08f)
                {
                    wornCount++;
                }

                if (cond.IsUnavailable)
                {
                    unavailableCount++;
                }
            }

            float sumStamina = 0f;
            float lowestStamina = 1f;
            RosterPlayerDefinition? lowestPlayer = null;
            PlayerConditionSnapshot? lowestCond = null;
            foreach (RosterPlayerDefinition player in unitPlayers)
            {
                PlayerConditionSnapshot cond = tracker.GetCondition(player.PlayerId, DepthChartOptions.DefaultSubstitutionThreshold);
                sumStamina += cond.Stamina;
                if (lowestPlayer is null || cond.Stamina < lowestStamina)
                {
                    lowestStamina = cond.Stamina;
                    lowestPlayer = player;
                    lowestCond = cond;
                }
            }

            float avgStamina = unitPlayers.Length > 0 ? sumStamina / unitPlayers.Length : 1f;
            return new TeamConditionSummary(
                team,
                avgStamina,
                lowestPlayer is not null ? lowestStamina : 1f,
                highestWear,
                fatiguedCount,
                wornCount,
                unavailableCount,
                lowestPlayer,
                lowestCond,
                unitSubs,
                rosterConditions.MoveToImmutable());
        }
    }

    /// <summary>
    /// Resolves a read-only depth-chart preview for <paramref name="play"/> using the match's authoritative fatigue state.
    /// </summary>
    public DepthChartResolution? PreviewLineup(TeamSide team, PlayDefinition play, bool isOffense)
    {
        ArgumentNullException.ThrowIfNull(play);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            TeamDefinition? teamDef = team == TeamSide.Home ? _homeTeam : _awayTeam;
            FatigueTracker? tracker = team == TeamSide.Home ? _homeFatigue : _awayFatigue;
            return teamDef is not null ? DepthChartResolver.Resolve(teamDef, play, isOffense, tracker) : null;
        }
    }
    public bool CanRequestHurryUp
    {
        get
        {
            lock (_gate)
            {
                return !_disposed && CanAdmitHurryUpRequest(playId: null);
            }
        }
    }

    /// <summary>Returns legal no-huddle offense play IDs compatible with the currently on-field personnel.</summary>
    public ImmutableArray<string> GetHurryUpOffensePlayIds()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            string? referenceId = _hurryUpActive ? _offenseId :
                _phase == ExhibitionPhase.DeadBall ? _offenseId : _lastScrimmageOffenseId;
            return referenceId is not null && _offense.ContainsKey(referenceId)
                ? GetCompatibleOffensePlayIds(referenceId)
                : [];
        }
    }

    /// <summary>Returns the compatible offense audibles for the prepared formation, preferred quick calls first.</summary>
    public ImmutableArray<string> GetAudibleOffensePlayIds()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_phase != ExhibitionPhase.PreSnap || _offenseId is null ||
                !_offense.TryGetValue(_offenseId, out PlayDefinition? current))
            {
                return [];
            }

            current = _preparedOffensePlay ?? current;
            var builder = ImmutableArray.CreateBuilder<string>();
            foreach (string preferred in QuickAudiblePreference)
            {
                if (_offense.TryGetValue(preferred, out PlayDefinition? candidate) &&
                    candidate.Id != current.Id && AreOffensePlaysFormationCompatible(current, candidate))
                {
                    builder.Add(preferred);
                }
            }

            foreach (string id in _offenseIds)
            {
                if (id != current.Id && !builder.Contains(id, StringComparer.Ordinal) &&
                    AreOffensePlaysFormationCompatible(current, _offense[id]))
                {
                    builder.Add(id);
                }
            }

            return builder.ToImmutable();
        }
    }

    /// <summary>Returns the legal hot-route options for one eligible receiver on the prepared play.</summary>
    public ImmutableArray<HotRouteState> GetHotRouteOptions()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_phase != ExhibitionPhase.PreSnap || _runner is null || _offenseId is null || _hotRouteUsed ||
                !_offense.TryGetValue(_offenseId, out PlayDefinition? current))
            {
                return [];
            }

            return HotRouteRules.Options(PreSnapMotion.CommitAuthoredMotion(_preparedOffensePlay ?? current));
        }
    }

    /// <summary>Whether the offense can still set its protection for this snap.</summary>
    public bool CanSetProtectionSlide()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return !_protectionSlideUsed && _phase == ExhibitionPhase.PreSnap && _runner is not null &&
                _preparedOffensePlay is { Kind: PlayKind.Pass } offense &&
                offense.Assignments.Any(static assignment => assignment.Kind == AssignmentKind.PassProtect);
        }
    }

    /// <summary>Provides one legal lateral motion for the pre-snap caller.</summary>
    public PlayMotion? GetManualMotionOption()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!CanStartManualMotion() || _preparedOffensePlay is not { Motion: null } offense)
            {
                return null;
            }

            foreach (PlaySlot slot in offense.Slots)
            {
                if (slot.Role != PositionRole.Receiver || !PreSnapMotion.IsMovableSlot(slot))
                {
                    continue;
                }

                float y = slot.AlignmentMeters.Y;
                var motion = new PlayMotion(slot.Slot,
                    new Vector2(MathF.Min(-1f, slot.AlignmentMeters.X), y + (y < 0f ? 4f : -4f)),
                    MotionTiming.AtSnap);
                if (CanApplyManualMotion(offense, motion))
                {
                    return motion;
                }
            }

            return null;
        }
    }

    /// <summary>True when <paramref name="candidate"/> can be called in no-huddle without offensive substitutions.</summary>
    public static bool AreOffensePlaysPersonnelCompatible(PlayDefinition existing, PlayDefinition candidate)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(candidate);
        return HasSamePersonnel(existing, candidate) || IsUniversalClockPlay(candidate.Id);
    }

    /// <summary>
    /// True when an audible to <paramref name="candidate"/> keeps the current formation and personnel: the same
    /// shotgun/under-center family, the same role count and the same role in every slot. This prevents a quick call
    /// from silently substituting a different personnel grouping or flipping a blocker into a receiver.
    /// </summary>
    public static bool AreOffensePlaysFormationCompatible(PlayDefinition existing, PlayDefinition candidate)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(candidate);
        if (existing.Shotgun != candidate.Shotgun || existing.Slots.Count != candidate.Slots.Count ||
            !HasSamePersonnel(existing, candidate))
        {
            return false;
        }

        var candidateRoles = new Dictionary<int, PositionRole>(candidate.Slots.Count);
        foreach (PlaySlot slot in candidate.Slots)
        {
            candidateRoles[slot.Slot] = slot.Role;
        }

        return existing.Slots.All(slot =>
            candidateRoles.TryGetValue(slot.Slot, out PositionRole role) && role == slot.Role);
    }

    /// <summary>True when <paramref name="candidate"/> can be checked to in no-huddle without defensive substitutions.</summary>
    public static bool AreDefensePlaysPersonnelCompatible(PlayDefinition existing, PlayDefinition candidate)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(candidate);
        return HasSamePersonnel(existing, candidate);
    }

    /// <summary>Admits at most one game-level command for the next tick, with per-team sequence numbers.</summary>
    public bool Submit(TeamSide authenticatedTeam, ExhibitionCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_advancing || _queued is not null || !command.IsWellFormed() || command.Team != authenticatedTeam ||
                command.MatchId != _matchId || command.IntendedTick.Value != _tick + 1 ||
                command.Sequence <= _sequences[(int)command.Team] ||
                (command.StrengthCall is not null && command.Kind != ExhibitionCommandKind.SetDefensiveStrength) ||
                !Allows(command))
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

            if (_advancing)
            {
                return new CommandReceipt(CommandRejection.DisallowedPhase);
            }

            if (_liveKickPlay is not null && _phase == ExhibitionPhase.LivePlay)
            {
                return SubmitLiveKick(authenticatedTeam, command);
            }

            return _phase != ExhibitionPhase.LivePlay || _runner is null
                ? new CommandReceipt(CommandRejection.DisallowedPhase)
                : _runner.Submit(command.ControllerId, command);
        }
    }

    public ExhibitionCommit AdvanceOneTick() => AdvanceOneTick(out _);

    /// <summary>Also returns the committed scrimmage step, when this game tick advanced the play.</summary>
    public ExhibitionCommit AdvanceOneTick(out StepResult? playStep)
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
                _playStep = null;
                _skipClockTickThisStep = false;
                if (_phase != ExhibitionPhase.Final || _queued is not null)
                {
                    _tick = checked(_tick + 1);
                    ExhibitionCommand? command = _queued;
                    _queued = null;
                    if (command is not null)
                    {
                        Apply(command);
                        if (_phase == before.Phase && command.Kind != ExhibitionCommandKind.CallTimeout && !_skipClockTickThisStep)
                        {
                            TickClocks();
                        }
                    }
                    else
                    {
                        if (!TickClocks() && _phase == before.Phase)
                        {
                            AdvancePhase();
                        }
                    }
                }

                var commit = new ExhibitionCommit(before, Publish(), [.. _tickEvents], _playCommit);
                if (_liveKickPlay is { Complete: true })
                {
                    _liveKickPlay.Dispose();
                    _liveKickPlay = null;
                }

                Volatile.Write(ref _events, _events.AddRange(commit.Events));
                Volatile.Write(ref _kickoffFrame, _activeKickoff?.Frame(_tick, _pendingRuling));
                Volatile.Write(ref _snapshot, commit.After);
                if (before.GameTick != commit.After.GameTick)
                {
                    _stats?.Record(commit);
                    _coach?.ObserveCommit(commit);
                }

                playStep = _playStep;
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
            ExhibitionCommandKind.SelectDefensePlay => !offense && CanSelectDefense(command.PlayId!),
            ExhibitionCommandKind.Audible => offense && _phase == ExhibitionPhase.PreSnap &&
                _runner is not null && _offenseId is not null && _offense.ContainsKey(_offenseId) &&
                command.PlayId != _offenseId &&
                _offense.ContainsKey(command.PlayId!) &&
                AreOffensePlaysFormationCompatible(_preparedOffensePlay ?? _offense[_offenseId],
                    _offense[command.PlayId!]),
            ExhibitionCommandKind.CallTimeout => ExhibitionTimeouts.IsAvailable(_phase, _down, _score, command.Team),
            ExhibitionCommandKind.Snap => _phase == ExhibitionPhase.PreSnap &&
                (offense && _runner is not null || command.Team == _kickingTeam && _down.IsKickoff && _specialTeams is null),
            ExhibitionCommandKind.AcceptPenalty or ExhibitionCommandKind.DeclinePenalty =>
                _phase == ExhibitionPhase.PenaltyEnforcement && TeamDecidingPenalty() == command.Team,
            ExhibitionCommandKind.KickIntent => CanKick(command.Team, command.Kick!.Value.Kind),
            ExhibitionCommandKind.ChooseTryOption => offense && _phase == ExhibitionPhase.PlaySelection &&
                _down.IsTryAttempt && (_specialTeams is not null || command.Try == TryOption.TwoPoint),
            ExhibitionCommandKind.Rematch => _phase == ExhibitionPhase.Final && _matchId.Value < int.MaxValue,
            ExhibitionCommandKind.RequestHurryUp => offense && CanAdmitHurryUpRequest(command.PlayId),
            ExhibitionCommandKind.SetDefensiveStrength => !offense && _phase == ExhibitionPhase.PreSnap &&
                _runner is not null && command.StrengthCall is { } call && Enum.IsDefined(call) && call != _strengthCall,
            ExhibitionCommandKind.ManualMotion => offense && CanStartManualMotion() &&
                command.MotionSlot is { } motionSlot && command.MotionAlignmentMeters is { } motionAlignment &&
                _preparedOffensePlay is { } calledPlay &&
                CanApplyManualMotion(calledPlay, new PlayMotion(motionSlot, motionAlignment, MotionTiming.AtSnap)),
            ExhibitionCommandKind.FlipOffensePlay => offense && CanFlipOffensePlay(),
            ExhibitionCommandKind.HotRoute => offense && CanAdjustHotRoute(command),
            ExhibitionCommandKind.ProtectionSlide => offense && CanAdjustProtectionSlide(command),
            ExhibitionCommandKind.RepositionDefender => !offense && _phase == ExhibitionPhase.PreSnap &&
                Control(command.Team) == ControlMode.Human && _runner is not null && !_repositionUsedThisSnap &&
                command.DefenderPlayerId is { } defenderId &&
                command.DefenderAlignmentMeters is { } defenderAlignment &&
                _offenseId is not null && _defenseId is not null &&
                PreSnapReposition.TryValidate(CalledOffense(), _defense[_defenseId], _strengthCall,
                    defenderId, defenderAlignment,
                    ScrimmageSpots.WorldX(_down.LineOfScrimmageYardsFromOwnGoal, _down.AttackSign),
                    _down.AttackSign, out _, _ballSpotY),
            ExhibitionCommandKind.ReturnCall => CanCallReturn(command),
            _ => false
        };
    }

    private bool CanFlipOffensePlay() =>
        Control(_possession) == ControlMode.Human && !_flipUsedForSelectedPlay && !_down.IsKickoff && !_down.IsTryAttempt &&
        (_phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap) &&
        (_phase != ExhibitionPhase.PreSnap || _runner is not null) &&
        _offenseId is { } selectedId && _offense.ContainsKey(selectedId) &&
        PlayFlip.TryApply(_preparedOffensePlay ?? _offense[selectedId], out _, out _);

    private bool CanStartManualMotion() =>
        _phase == ExhibitionPhase.PreSnap && Control(_possession) == ControlMode.Human &&
        _runner is not null && !_motionUsedThisSnap;

    private bool CanApplyManualMotion(PlayDefinition offense, PlayMotion motion)
    {
        if (!PreSnapMotion.TryValidate(offense, motion, out _))
        {
            return false;
        }

        PlayDefinition moved = PreSnapMotion.Apply(offense, motion);
        return AlignmentValidator.HasLegalOffensiveLine(moved) &&
            (_hotRoute is not { } hotRoute ||
                HotRouteRules.TryCreate(moved, hotRoute.Slot, hotRoute.Route, out _, out _));
    }

    private bool CanAdjustHotRoute(ExhibitionCommand command)
    {
        if (_phase != ExhibitionPhase.PreSnap || _runner is null || _offenseId is null || _hotRouteUsed ||
            command.HotRouteSlot is not int slot || command.HotRouteRoute is not RouteKind route)
        {
            return false;
        }

        PlayDefinition offense = _preparedOffensePlay ?? _offense[_offenseId];
        return HotRouteRules.TryCreate(PreSnapMotion.CommitAuthoredMotion(offense), slot, route, out _, out _);
    }

    private bool CanAdjustProtectionSlide(ExhibitionCommand command)
    {
        return command.ProtectionSlide is { } slide && slide != ProtectionSlide.None && CanSetProtectionSlide();
    }

    /// <summary>The planned pre-snap AI kick kind, if any.</summary>
    public KickKind? PlannedAiKickKind => _plannedAiKick?.Kind;

    private bool CanSelectScrimmage() => _phase == ExhibitionPhase.PlaySelection &&
        !_down.IsKickoff && (!_down.IsTryAttempt || _tryOption == TryOption.TwoPoint);

    /// <summary>
    /// A defensive call is legal when it belongs to the current phase's book. Scrimmage defenses are legal for
    /// scrimmage plays; a kicked try additionally accepts the authored block and safe looks that the live kick
    /// executes, so the displayed call and the aligned unit always match.
    /// </summary>
    private bool CanSelectDefense(string playId) =>
        (CanSelectScrimmage() && _defense.ContainsKey(playId)) ||
        (CanSelectTryDefense() && (_defense.ContainsKey(playId) || _kickDefense.ContainsKey(playId)));

    private void Apply(ExhibitionCommand command)
    {
        switch (command.Kind)
        {
            case ExhibitionCommandKind.AdvancePhase: AdvancePhase(force: true); break;
            case ExhibitionCommandKind.ChooseCoinToss: ResolveToss(command.TossCall!.Value, command.TossChoice!.Value); break;
            case ExhibitionCommandKind.SelectOffensePlay:
                _hurryUpEligible = false;
                _hurryUpRequested = false;
                _hurryUpRequestedPlayId = null;
                SelectPlay(command.PlayId!, true);
                break;
            case ExhibitionCommandKind.SelectDefensePlay when CanSelectTryDefense():
                _tryDefenseSelection = command.PlayId;
                Emit(ExhibitionEventKind.PlaySelected, ScrimmageSpots.Other(_possession), command.PlayId);
                break;
            case ExhibitionCommandKind.SelectDefensePlay: SelectPlay(command.PlayId!, false); break;
            case ExhibitionCommandKind.Audible:
                SelectPlay(command.PlayId!, true);
                break;
            case ExhibitionCommandKind.HotRoute:
                {
                    int slot = command.HotRouteSlot!.Value;
                    RouteKind route = command.HotRouteRoute!.Value;
                    if (HotRouteRules.TryCreate(PreSnapMotion.CommitAuthoredMotion(
                        _preparedOffensePlay ?? _offense[_offenseId!]), slot, route,
                        out HotRouteState hotRoute, out _))
                    {
                        _hotRoute = hotRoute;
                        _hotRouteUsed = true;
                        PreparePlay();
                        Emit(ExhibitionEventKind.HotRouteChanged, _possession,
                            string.Create(System.Globalization.CultureInfo.InvariantCulture,
                                $"slot {slot} {route} depth {hotRoute.DepthMeters:R}"));
                    }

                    break;
                }

            case ExhibitionCommandKind.ProtectionSlide:
                _protectionSlide = command.ProtectionSlide!.Value;
                _protectionSlideUsed = true;
                PreparePlay();
                Emit(ExhibitionEventKind.ProtectionSlideChanged, _possession, _protectionSlide.ToString());
                break;
            case ExhibitionCommandKind.CallTimeout: CallTimeout(command.Team); break;
            case ExhibitionCommandKind.SetDefensiveStrength:
                // A pre-snap strength override re-aligns the defense like an audible rebuilds the offense.
                _strengthCall = command.StrengthCall!.Value;
                PreparePlay();
                break;
            case ExhibitionCommandKind.ManualMotion:
                // Admission already validated the request; the rebuild commits the destination alignment
                // before any later snap and resets the deterministic set window.
                _manualMotion = new PlayMotion(command.MotionSlot!.Value, command.MotionAlignmentMeters!.Value,
                    MotionTiming.AtSnap);
                _motionUsedThisSnap = true;
                Emit(ExhibitionEventKind.ManualMotion, _possession,
                    string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"slot={command.MotionSlot.Value};x={command.MotionAlignmentMeters.Value.X:R};y={command.MotionAlignmentMeters.Value.Y:R}"));
                PreparePlay();
                break;
            case ExhibitionCommandKind.FlipOffensePlay:
                // Admission validated the call and the mirrored formation. Mirror any manual pre-snap destination
                // with the play so the committed alignment stays a legal mirror of the current call.
                _offenseFlipped = true;
                _flipUsedForSelectedPlay = true;
                _preparedOffensePlay = null;
                if (_manualMotion is { } manualMotion)
                {
                    _manualMotion = manualMotion with
                    {
                        AlignmentMeters = new Vector2(manualMotion.AlignmentMeters.X, -manualMotion.AlignmentMeters.Y)
                    };
                }

                Emit(ExhibitionEventKind.PlayFlipped, _possession, _offenseId);
                if (_runner is not null)
                {
                    PreparePlay();
                }

                break;
            case ExhibitionCommandKind.RepositionDefender:
                // Admission validated the request against the strength-aligned defense. The rebuild commits the
                // one-shot alignment; the override never mutates assignments or the offense.
                _defenderReposition = new DefenderAlignmentOverride(command.DefenderPlayerId!.Value,
                    command.DefenderAlignmentMeters!.Value);
                _repositionUsedThisSnap = true;
                Emit(ExhibitionEventKind.RepositionDefender, command.Team,
                    string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"player={command.DefenderPlayerId.Value};x={command.DefenderAlignmentMeters.Value.X:R};y={command.DefenderAlignmentMeters.Value.Y:R}"));
                PreparePlay();
                break;
            case ExhibitionCommandKind.ReturnCall:
                // Admission validated the receiving team, phase and variant. The call is consumed only by the
                // next kickoff or punt, and a scrimmage snap clears it without affecting the play.
                _returnCall = command.ReturnCall!.Value;
                Emit(ExhibitionEventKind.ReturnCall, command.Team, _returnCall.Value.ToString());
                break;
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
            case ExhibitionCommandKind.RequestHurryUp:
                if (_phase == ExhibitionPhase.DeadBall)
                {
                    _hurryUpRequested = true;
                    _hurryUpRequestedPlayId = command.PlayId;
                }
                else
                {
                    EnterHurryUp(command.PlayId);
                }

                break;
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
                    _coach?.SelectTry(Snapshot, _possession, _coachRandom.Next(DrawSite.ExhibitionMatch, -1)) == TryOption.ExtraPoint)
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
                    // When an AI offense elects to punt or kick a field goal (fourth down or a last-play field goal
                    // on downs 1-3), commit the kick directly into PreSnap so the unit lines up as a kicking team
                    // from the call instead of forming a scrimmage look and switching to special teams at the snap.
                    // A human defense then answers with a return call or a place-kick block/safe look rather than
                    // a scrimmage call.
                    if (!_down.IsTryAttempt && _offenseId is null && _plannedAiKick is null &&
                        Control(_possession) == ControlMode.Ai &&
                        _specialTeams is not null &&
                        _coach?.SelectKick(Snapshot, _possession, _coachRandom.Next(DrawSite.ExhibitionMatch, -1)) is { } planned &&
                        // CanKick admits a punt or field goal only in PreSnap; the planned kick is re-checked there.
                        planned.IsValid() && planned.Kind is KickKind.Punt or KickKind.FieldGoal)
                    {
                        _plannedAiKick = planned;
                        _preSnapTick = _tick;
                        _phase = ExhibitionPhase.PreSnap;
                    }
                    else
                    {
                        SelectAiPlays();
                    }
                }

                break;
            case ExhibitionPhase.PreSnap:
                AdvancePreSnap();
                break;
            case ExhibitionPhase.LivePlay:
                if (_liveKickPlay is not null)
                {
                    AdvanceLiveKick();
                }
                else if (_activeKickoff is { } kickoff)
                {
                    AdvanceKickoff(kickoff);
                }
                else
                {
                    AdvancePlay();
                }

                break;
            case ExhibitionPhase.DeadBall:
                _activeKickoff = null;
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

    private bool TickClocks()
    {
        if (_phase is ExhibitionPhase.LivePlay or ExhibitionPhase.DeadBall or ExhibitionPhase.BetweenPlays or
            ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap)
        {
            GameClockState before = _gameClock;
            _gameClock = _progression.TickClock(before) with { TwoMinuteWarningTriggered = before.TwoMinuteWarningTriggered };
            if (_clockPolicy.CrossedTwoMinuteWarning(before, _gameClock.RemainingTicks))
            {
                if (_phase == ExhibitionPhase.LivePlay)
                {
                    _warningAtWhistle = true;
                }
                else
                {
                    _warningAtWhistle = _phase == ExhibitionPhase.DeadBall;
                    AdministerTwoMinuteWarning(resetPlayClock: !_warningAtWhistle);
                    return true;
                }
            }
        }

        if (_phase is not (ExhibitionPhase.BetweenPlays or ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap))
        {
            return false;
        }

        if (_gameClock.RemainingTicks == 0 && !_down.IsTryAttempt && !_untimed)
        {
            EndPeriod();
            return false;
        }

        if (!_playClock.Running)
        {
            return false;
        }

        _playClock = _playClock with { RemainingTicks = Math.Max(0, _playClock.RemainingTicks - 1) };
        if (_down.IsKickoff)
        {
            return false;
        }

        float los = ScrimmageSpots.WorldX(_down.LineOfScrimmageYardsFromOwnGoal, _down.AttackSign);
        PenaltyFlag? delay = PenaltyDetector.CheckDelayOfGame(_playClock, new SimulationTick(_tick), _possession, los);
        if (delay is not null)
        {
            SetPendingRuling(PlayOfficiating.NoPlay(_down, _possession, _config.Ruleset, delay, _gameClock.Running));
        }

        return false;
    }

    private void AdministerTwoMinuteWarning(bool resetPlayClock)
    {
        bool wasHurryUp = _hurryUpActive;
        _gameClock = ClockPolicy.TriggerTwoMinuteWarning(_gameClock);
        _restartOnReady = false;
        ClearHurryUp();
        if (resetPlayClock)
        {
            _playClock = _clockPolicy.ResetPlayClock(ClockStopReason.TwoMinuteWarning);
        }

        Emit(ExhibitionEventKind.TwoMinuteWarning);
        if (wasHurryUp && _phase == ExhibitionPhase.PreSnap)
        {
            EnterSelection();
        }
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
            SelectPlay(AiChoice(defense, false, _aiDefenseIds), false);
        }
    }

    private string AiChoice(TeamSide team, bool offense, ImmutableArray<string> choices)
    {
        ulong seed = _coachRandom.Next(DrawSite.ExhibitionMatch, -1);
        string? id = _coach?.SelectPlay(Snapshot, team, offense, choices, seed);
        return id is not null && choices.Contains(id, StringComparer.Ordinal) ? id : choices[(int)(seed % (ulong)choices.Length)];
    }

    private void SelectPlay(string id, bool offense)
    {
        if (offense)
        {
            if (_phase == ExhibitionPhase.PreSnap)
            {
                // An audible supersedes adjustments the new call cannot carry.
                PlayDefinition next = _offense[id];
                if (_hotRoute is { } hotRoute &&
                    !HotRouteRules.TryCreate(PreSnapMotion.CommitAuthoredMotion(next),
                        hotRoute.Slot, hotRoute.Route, out _, out _))
                {
                    _hotRoute = null;
                }

                if (_protectionSlide != ProtectionSlide.None &&
                    (next.Kind != PlayKind.Pass ||
                     !next.Assignments.Any(static assignment => assignment.Kind == AssignmentKind.PassProtect)))
                {
                    _protectionSlide = ProtectionSlide.None;
                }
            }

            _offenseId = id;
            // A new call drops the previous alignment; the one-motion-per-snap allowance is not reopened.
            _manualMotion = null;
            _offenseFlipped = false;
            _flipUsedForSelectedPlay = false;
            _preparedOffensePlay = null;
        }
        else
        {
            _defenseId = id;
            _strengthCall = DefensiveStrengthCall.Auto;
        }

        Emit(ExhibitionEventKind.PlaySelected, offense ? _possession : ScrimmageSpots.Other(_possession), id);
        if (_offenseId is not null && _defenseId is not null)
        {
            PreparePlay(newSnap: _phase != ExhibitionPhase.PreSnap);
        }
    }

    /// <summary>
    /// The exact called offense before optional hot-route adjustment: authored call, accepted lateral flip and any
    /// accepted manual motion. The raw playbook entry is never mutated, so rebuilding cannot apply a flip twice.
    /// </summary>
    private PlayDefinition CommittedOffensePlay(string id)
    {
        PlayDefinition offense = _offenseFlipped ? PlayFlip.Apply(_offense[id]) : _offense[id];
        return _manualMotion is { } manualMotion ? PreSnapMotion.Apply(offense, manualMotion) : offense;
    }

    /// <summary>
    /// Cached committed definition for the current prepared play or pending selection. Publishing and live rules
    /// read this on every tick, so the mirror and motion validation must not run in the tick hot path.
    /// </summary>
    private PlayDefinition PreparedOffense(string id) =>
        _preparedOffensePlay ??= CommittedOffensePlay(id);

    /// <summary>
    /// The currently called offense with any accepted manual motion and flip committed. Admission validation and the
    /// play rebuild both use this definition so a requested defensive alignment is validated against the exact
    /// offense the snap will face.
    /// </summary>
    private PlayDefinition CalledOffense() => CommittedOffensePlay(_offenseId!);

    private void PreparePlay(bool newSnap = false)
    {
        if (newSnap)
        {
            _protectionSlide = ProtectionSlide.None;
            _protectionSlideUsed = false;
            _hotRoute = null;
            _hotRouteUsed = false;
        }

        // #23: a reposition is a one-shot adjustment to this rebuild. Any later rebuild starts the defense from its
        // called alignment, so the override never survives an audible, motion, strength call or new defensive call.
        DefenderAlignmentOverride? reposition = _defenderReposition;
        _defenderReposition = null;
        bool enteringFromHuddle = _phase == ExhibitionPhase.PlaySelection && !_hurryUpActive;
        if (enteringFromHuddle && _config.AcceleratedClockFloorSeconds is int floorSeconds)
        {
            AcceleratedClockResult accel = _clockPolicy.ApplyAcceleratedClock(
                _gameClock,
                _playClock,
                floorSeconds,
                isHurryUp: _hurryUpActive,
                isKickoffOrTry: _down.IsKickoff || _down.IsTryAttempt,
                untimedDown: _untimed);
            if (accel.RunoffTicks > 0 || accel.TriggeredTwoMinuteWarning || accel.ReachedPeriodEnd)
            {
                _gameClock = accel.GameClock;
                _playClock = accel.PlayClock;
                _lastAcceleratedClockRunoffTicks = accel.RunoffTicks;
                if (accel.RunoffTicks > 0)
                {
                    Emit(ExhibitionEventKind.AcceleratedClockRunoff, _possession,
                        accel.RunoffTicks.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }

                if (accel.TriggeredTwoMinuteWarning)
                {
                    _restartOnReady = false;
                    ClearHurryUp();
                    _offenseId = null;
                    _defenseId = null;
                    ClearPlay();
                    _skipClockTickThisStep = true;
                    Emit(ExhibitionEventKind.TwoMinuteWarning);
                    return;
                }

                if (accel.ReachedPeriodEnd)
                {
                    EndPeriod();
                    return;
                }
            }
        }

        // A pre-snap return call belongs to the upcoming kick, not the scrimmage rebuild an audible or
        // adjustment performs, so preserve it across this one-shot rebuild.
        ReturnVariant? returnCall = _returnCall;
        ClearPlay();
        _returnCall = returnCall;
        float los = ScrimmageSpots.WorldX(_down.LineOfScrimmageYardsFromOwnGoal, _down.AttackSign);
        // Manual motion and any accepted flip are committed first; hot routes compose on that alignment. Admission
        // already validated the route against the prepared formation, so an accepted adjustment is never dropped.
        PlayDefinition offensePlay = ApplyHotRoute(CalledOffense());
        _preparedOffensePlay = offensePlay;
        PlayDefinition defensePlay = _defense[_defenseId!];
        IReadOnlyList<SlotAbilityOverride>? overrides = null;
        _activeOffenseLineup = [];
        _activeDefenseLineup = [];
        _activeOffenseSubstitutions = [];
        _activeDefenseSubstitutions = [];
        if (_homeTeam is not null && _awayTeam is not null)
        {
            TeamDefinition offenseTeam = _possession == TeamSide.Home ? _homeTeam : _awayTeam;
            TeamDefinition defenseTeam = _possession == TeamSide.Home ? _awayTeam : _homeTeam;
            FatigueTracker? offenseFatigue = _possession == TeamSide.Home ? _homeFatigue : _awayFatigue;
            FatigueTracker? defenseFatigue = _possession == TeamSide.Home ? _awayFatigue : _homeFatigue;
            if (_hurryUpActive && !_hurryUpOffenseLineup.IsDefaultOrEmpty && !_hurryUpDefenseLineup.IsDefaultOrEmpty)
            {
                (ImmutableArray<RosterPlayerDefinition> lockedOffense, ImmutableArray<SlotAbilityOverride> offenseOverrides) =
                    BuildLockedLineupOverrides(offensePlay, _hurryUpOffenseLineup, offenseFatigue, slotOffset: 0);
                (ImmutableArray<RosterPlayerDefinition> lockedDefense, ImmutableArray<SlotAbilityOverride> defenseOverrides) =
                    BuildLockedLineupOverrides(defensePlay, _hurryUpDefenseLineup, defenseFatigue, slotOffset: 11);
                _activeOffenseLineup = lockedOffense;
                _activeDefenseLineup = lockedDefense;
                _activeOffenseSubstitutions = _hurryUpOffenseSubstitutions;
                _activeDefenseSubstitutions = _hurryUpDefenseSubstitutions;
                var combined = ImmutableArray.CreateBuilder<SlotAbilityOverride>(
                    offenseOverrides.Length + defenseOverrides.Length);
                combined.AddRange(offenseOverrides);
                combined.AddRange(defenseOverrides);
                overrides = combined.MoveToImmutable();
            }
            else
            {
                DepthChartResolution offenseLineup = DepthChartResolver.ResolveOffense(offenseTeam, offensePlay, offenseFatigue);
                DepthChartResolution defenseLineup = DepthChartResolver.ResolveDefense(defenseTeam, defensePlay, defenseFatigue);
                _activeOffenseLineup = offenseLineup.Lineup;
                _activeDefenseLineup = defenseLineup.Lineup;
                _activeOffenseSubstitutions = offenseLineup.Substitutions;
                _activeDefenseSubstitutions = defenseLineup.Substitutions;
                var combined = ImmutableArray.CreateBuilder<SlotAbilityOverride>(
                    offenseLineup.AbilityOverrides.Length + defenseLineup.AbilityOverrides.Length);
                combined.AddRange(offenseLineup.AbilityOverrides);
                combined.AddRange(defenseLineup.AbilityOverrides);
                overrides = combined.MoveToImmutable();
            }
        }

        overrides = ApplyDifficulty(overrides);
        var options = new PlayOptions(offensePlay, defensePlay, Seed: _playsRandom.Next(DrawSite.ExhibitionMatch, -1),
            ScriptedQuarterback: Control(_possession) == ControlMode.Ai,
            AbilityOverrides: overrides, LineOfScrimmageXMeters: los,
            AttackSign: _down.AttackSign, FullField: true)
        {
            BallSpotYMeters = _ballSpotY,
            FieldFormat = _config.Ruleset.FieldFormat,
            DefensiveStrengthCall = _strengthCall,
            ProtectionSlide = _protectionSlide,
            DefenderAlignmentOverride = reposition,
            SkilledMovement = true
        };
        options = options with { AlignmentSeed = _alignmentSeed ??= options.Seed };
        _runner = PlayDrill.Create(options, new MatchId(checked(++_playIdentity)));
        _defensiveStrength = DefensiveStrength.Resolve(options);
        _playHash = _runner.ComputeStateHash();
        _preSnapTick = _tick;
        ApplyHomeFieldPressureCadence();
        _phase = ExhibitionPhase.PreSnap;
    }

    /// <summary>
    /// Applies each computer-controlled side's difficulty to its players' decision ratings for this play. Slots
    /// 0..10 belong to the offense and 11..21 to the defense; a human side and the reference level are unchanged.
    /// </summary>
    private IReadOnlyList<SlotAbilityOverride>? ApplyDifficulty(IReadOnlyList<SlotAbilityOverride>? overrides)
    {
        if (overrides is null)
        {
            return null;
        }

        AiDifficultyProfile offense = AiDifficultyProfile.For(_config, _possession);
        AiDifficultyProfile defense = AiDifficultyProfile.For(_config, ScrimmageSpots.Other(_possession));
        if (offense.KeepsRatings && defense.KeepsRatings)
        {
            return overrides;
        }

        var adjusted = new SlotAbilityOverride[overrides.Count];
        for (int i = 0; i < adjusted.Length; i++)
        {
            SlotAbilityOverride entry = overrides[i];
            adjusted[i] = (entry.Slot < 11 ? offense : defense).Apply(entry);
        }

        return adjusted;
    }

    /// <summary>Applies the already-admitted hot-route replacement to the prepared offense definition.</summary>
    private PlayDefinition ApplyHotRoute(PlayDefinition offense)
    {
        return _hotRoute is { } hotRoute &&
            offense.Assignments.Any(assignment =>
                assignment.Slot == hotRoute.Slot && assignment.Kind == AssignmentKind.PassRoute)
            ? offense.WithRoute(hotRoute.Slot, hotRoute.Route, hotRoute.DepthMeters)
            : offense;
    }

    /// <summary>
    /// Charges the visiting offense's fixed silent-count cost once when a scrimmage play enters PreSnap.
    /// Audibles and strength flips rebuild the same pre-snap state and must not charge it again.
    /// </summary>
    private void ApplyHomeFieldPressureCadence()
    {
        if (_phase == ExhibitionPhase.PreSnap)
        {
            return;
        }

        HomeFieldPressureAssessment pressure = HomeFieldPressureEvaluator.Evaluate(
            _possession, _score, _gameClock, _down, ExhibitionPhase.PreSnap, _config.NeutralSite);
        if (pressure.CadenceTicks <= 0)
        {
            return;
        }

        _playClock = _playClock with
        {
            RemainingTicks = Math.Max(0, _playClock.RemainingTicks - pressure.CadenceTicks)
        };
    }

    private void AdvancePreSnap()
    {
        if (TryCallAiTimeout())
        {
            return;
        }

        if (Control(_possession) == ControlMode.Ai &&
            string.Equals(_offenseId, "qb-kneel", StringComparison.Ordinal) &&
            _gameClock.Running && _playClock.Running &&
            _playClock.RemainingTicks > AiKneelSnapPlayClockTicks)
        {
            return;
        }

        TeamSide kicking = _kickingTeam ?? _possession;
        int readyTicks = _hurryUpActive ? AiHurryUpReadyTicks : AiReadyTicks;
        if ((_down.IsKickoff || _plannedAiKick is not null) && _returnCall is null && Control(kicking) == ControlMode.Ai &&
            Control(kicking == TeamSide.Home ? TeamSide.Away : TeamSide.Home) == ControlMode.Human)
        {
            readyTicks = AiKickoffReturnCallWindowTicks;
        }

        if (_tick - _preSnapTick < readyTicks && _playClock.RemainingTicks > 1)
        {
            return;
        }

        if (_plannedAiKick is { } plannedKick && CanKick(kicking, plannedKick.Kind))
        {
            _plannedAiKick = null;
            ResolveKick(plannedKick);
        }
        else if (_specialTeams is not null && Control(kicking) == ControlMode.Ai &&
            _runner is null && (_down.IsKickoff || _down.IsTryAttempt) &&
            _coach?.SelectKick(Snapshot, kicking, _coachRandom.Next(DrawSite.ExhibitionMatch, -1)) is { } choice && choice.IsValid() &&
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
        _pendingFlags = AlignmentValidator.Inspect(alignment,
            PreSnapMotion.CommitAuthoredMotion(PreparedOffense(_offenseId!)), los, _down.AttackSign,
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
        _manualMotion = null;
        _motionUsedThisSnap = false;
        _defenderReposition = null;
        _repositionUsedThisSnap = false;
        _alignmentSeed = null;
        // A return call is only for a kickoff or punt. A scrimmage snap expires it without touching the play.
        _returnCall = null;
        _gameClock = _gameClock with { Running = !_down.IsTryAttempt && _gameClock.RemainingTicks > 0 };
        _playClock = _playClock with { Running = false };
        Emit(ExhibitionEventKind.Snap, _possession);
    }

    private ImmutableArray<PenaltyFlag> _pendingFlags = [];

    private void AdvancePlay()
    {
        MatchSnapshot previousSnap = _runner!.Snapshot;
        StepResult result = _runner.AdvanceOneTick();
        _playStep = result;
        _history.Add(result.Snapshot);
        _simulationEvents.AddRange(result.Events);
        _playHash = _runner.ComputeStateHash();
        _historyHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(_historyHash + _playHash)));
        RecordLiveFatigue(previousSnap, result.Snapshot);

        if (TryResolveClockPlay(result.Snapshot))
        {
            return;
        }

        if (result.Snapshot.Contact?.Diagnostics?.RepState != ContactRepState.Ended)
        {
            return;
        }

        ImmutableArray<PenaltyFlag> live = PenaltyDetector.InspectLivePlay(_history, _simulationEvents,
            PreparedOffense(_offenseId!), _down, _possession, _playTickOffset, _config.Ruleset);
        SetPendingRuling(PlayOfficiating.Rule(_history, _simulationEvents, _config.Ruleset,
            _down, _possession, _gameClock, _pendingFlags.AddRange(live)), _pendingFlags.Length);
    }

    private void RecordLiveFatigue(MatchSnapshot previous, MatchSnapshot current)
    {
        if (_homeFatigue is null || _awayFatigue is null ||
            _activeOffenseLineup.IsDefaultOrEmpty || _activeDefenseLineup.IsDefaultOrEmpty)
        {
            return;
        }

        FatigueTracker offenseFatigue = _possession == TeamSide.Home ? _homeFatigue : _awayFatigue;
        FatigueTracker defenseFatigue = _possession == TeamSide.Home ? _awayFatigue : _homeFatigue;
        int offenseCount = Math.Min(_activeOffenseLineup.Length, current.Players.Count);
        int defenseCount = Math.Min(_activeDefenseLineup.Length, Math.Max(0, current.Players.Count - 11));
        PlayerId? carrier = previous.Passing?.Ball.Owner;
        for (int index = 0; index < offenseCount; index++)
        {
            PlayerId player = current.Players[index].PlayerId;
            AccumulatePlayerFatigue(offenseFatigue, _activeOffenseLineup[index].PlayerId,
                previous.Players[index], current.Players[index], current,
                carrier == player ? _runner!.UsedSprintLastTick(player) : null);
        }

        for (int index = 0; index < defenseCount; index++)
        {
            int slot = 11 + index;
            AccumulatePlayerFatigue(defenseFatigue, _activeDefenseLineup[index].PlayerId,
                previous.Players[slot], current.Players[slot], current);
        }
    }

    private static void AccumulatePlayerFatigue(FatigueTracker tracker, PlayerId rosterId,
        PlayerSnapshot previous, PlayerSnapshot current, MatchSnapshot snapshot, bool? carrierSprint = null)
    {
        float dist = Math.Clamp(Vector3.Distance(previous.PositionMeters, current.PositionMeters), 0f, 5f);
        float speed = Math.Clamp(current.VelocityMetersPerSecond.Length(), 0f, 15f);
        bool sprinting = carrierSprint ?? speed >= 5.5f;
        bool contact = false;
        if (snapshot.Contact is { } contactSnap)
        {
            for (int index = 0; index < contactSnap.Players.Count; index++)
            {
                if (contactSnap.Players[index].Player == current.PlayerId)
                {
                    contact = contactSnap.Players[index].Status != ContactStatus.Open;
                    break;
                }
            }
        }

        tracker.RecordLiveTick(rosterId, dist, speed, sprinting, contact);
    }

    private bool TryResolveClockPlay(MatchSnapshot current)
    {
        if (string.Equals(_offenseId, "qb-spike", StringComparison.Ordinal) && current.Tick.Value >= 18)
        {
            float losX = ScrimmageSpots.WorldX(_down.LineOfScrimmageYardsFromOwnGoal, _down.AttackSign);
            bool turnoverOnDowns = _down.Down >= 4 && !_down.IsTryAttempt;
            TeamSide nextTeam = turnoverOnDowns ? ScrimmageSpots.Other(_possession) : _possession;
            var ruling = new PlayRuling(
                turnoverOnDowns ? PlayOutcomeKind.TurnoverOnDowns : PlayOutcomeKind.IncompletePass,
                ScoringKind.None, null, 0, DeadBallReason.IncompletePass,
                new Vector3(losX, 0f, 0f), losX, 0f, turnoverOnDowns, nextTeam, false,
                ClockStops: true, ClockRestartsOnReady: false, ClockRestartsOnSnap: true,
                PlayClockResetSeconds: turnoverOnDowns
                    ? _config.Ruleset.AdministrativePlayClockSeconds
                    : _config.Ruleset.StandardPlayClockSeconds,
                UntimedDown: false, _pendingFlags, "Quarterback spike stops the clock.");
            SetPendingRuling(ruling, _pendingFlags.Length);
            return true;
        }

        if (_offenseId is { } calledOffenseId &&
            _offense.ContainsKey(calledOffenseId) &&
            OffenseCoordination.IsKneelPlay(PreparedOffense(calledOffenseId)) &&
            current.Tick.Value >= KneelDownTicks &&
            current.Passing?.Ball is { Phase: BallPhase.Possessed, Owner: { } holder } &&
            holder == PlayDrill.QuarterbackId &&
            current.Players.FirstOrDefault(static player => player.PlayerId == PlayDrill.QuarterbackId) is { } quarterback)
        {
            // The ball is dead where the quarterback's knee touches the ground, never ahead of the snap spot
            // and never spotted into the offense's own end zone (victory kneels are called with goal-line guard).
            float losYards = _down.LineOfScrimmageYardsFromOwnGoal;
            float minimumYards = MathF.Min(0.5f, losYards);
            float kneelYards = Math.Clamp(
                ScrimmageSpots.OwnYards(quarterback.PositionMeters.X, _down.AttackSign),
                minimumYards, losYards);
            float spotX = ScrimmageSpots.WorldX(kneelYards, _down.AttackSign);
            float yardsGained = kneelYards - losYards;
            bool turnoverOnDowns = _down.Down >= 4 && !_down.IsTryAttempt;
            TeamSide nextTeam = turnoverOnDowns ? ScrimmageSpots.Other(_possession) : _possession;
            var ruling = new PlayRuling(
                turnoverOnDowns ? PlayOutcomeKind.TurnoverOnDowns : PlayOutcomeKind.Run,
                ScoringKind.None, null, 0, DeadBallReason.DownByContact,
                new Vector3(spotX, 0f, 0f), spotX, yardsGained, turnoverOnDowns, nextTeam, false,
                ClockStops: turnoverOnDowns, ClockRestartsOnReady: false, ClockRestartsOnSnap: turnoverOnDowns,
                PlayClockResetSeconds: turnoverOnDowns
                    ? _config.Ruleset.AdministrativePlayClockSeconds
                    : _config.Ruleset.StandardPlayClockSeconds,
                UntimedDown: false, _pendingFlags, "Quarterback kneel down.");
            SetPendingRuling(ruling, _pendingFlags.Length);
            return true;
        }

        return false;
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
        if (_warningAtWhistle)
        {
            AdministerTwoMinuteWarning(resetPlayClock: false);
        }
        else if (ruling.ClockStops || !ruling.Penalties.IsEmpty)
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
        PlayRuling adjudicated = PenaltyEnforcer.Resolve(ruling, decision, _down, _possession, _gameClock, _config.Ruleset);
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
            PenaltyFlag enforced = adjudicated.Penalties[ruling.Penalties.IndexOf(applied)];
            Emit(ExhibitionEventKind.PenaltyEnforced, enforced.OffendingTeam, decision.ToString(), penalty: enforced);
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
        _liveKickPlay?.Dispose();
        _liveKickPlay = null;
        _liveKickSequences[0] = 0;
        _liveKickSequences[1] = 0;
        _activeKickoff = null;
        _history.Clear();
        _simulationEvents.Clear();
        _pendingFlags = [];
        _playHash = null;
        _historyHash = null;
        _defensiveStrength = null;
        _preparedOffensePlay = null;
        _plannedAiKick = null;
        _returnCall = null;
    }

    private ControlMode Control(TeamSide team) => team == TeamSide.Home ? _config.HomeControl : _config.AwayControl;

    private ExhibitionSnapshot Publish()
    {
        bool final = _phase == ExhibitionPhase.Final;
        TeamSide? winner = !final || _score.HomeScore == _score.AwayScore ? null :
            _score.HomeScore > _score.AwayScore ? TeamSide.Home : TeamSide.Away;
        var snapshot = new ExhibitionSnapshot(_matchId, new SimulationTick(_tick), _phase, _config, _possession,
            _kickingTeam, _score, _gameClock, _playClock, _down, null, _offenseId, _tryDefenseSelection ?? _defenseId,
            _pendingRuling?.Penalties ?? _pendingFlags, _lastRuling, _playNumber, _driveNumber, winner,
            final && winner is null, string.Empty)
        {
            LastKick = _lastKick,
            HurryUpActive = _hurryUpActive,
            AcceleratedClockRunoffTicks = _lastAcceleratedClockRunoffTicks,
            KickLive = _liveKickPlay?.Snapshot,
            DefensiveStrength = _defensiveStrength,
            ProtectionSlide = _protectionSlide,
            BallSpotYMeters = _ballSpotY,
            HotRoute = _hotRoute,
            ReturnCall = _returnCall,
            OffenseFlip = _offenseFlipped && _offenseId is { } flippedId && _offense.ContainsKey(flippedId)
                ? new OffensePlayFlipState(flippedId, PreparedOffense(flippedId))
                : null
        };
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
            _hurryUpActive,
            _hurryUpEligible,
            _hurryUpRequested,
            _hurryUpRequestedPlayId,
            _lastScrimmageOffenseId,
            _lastScrimmageDefenseId,
            _lastScrimmagePossession,
            _lastAcceleratedClockRunoffTicks,
            _strengthCall,
            HurryUpOffensePlayers = _hurryUpOffenseLineup.IsDefaultOrEmpty
                ? Array.Empty<int>()
                : _hurryUpOffenseLineup.Select(static p => p.PlayerId.Value).ToArray(),
            HurryUpDefensePlayers = _hurryUpDefenseLineup.IsDefaultOrEmpty
                ? Array.Empty<int>()
                : _hurryUpDefenseLineup.Select(static p => p.PlayerId.Value).ToArray(),
            _pendingRuling,
            _pendingKick,
            Kickoff = _activeKickoff is { } kickoff
                ? new { kickoff.StartTick, kickoff.FlightTicks, kickoff.ReturnTicks, kickoff.Outcome }
                : null,
            _tryOption,
            _plannedAiKick,
            HomeFatigueState = FatigueHashEntries(_homeTeam, _homeFatigue),
            AwayFatigueState = FatigueHashEntries(_awayTeam, _awayFatigue),
            Administration = _administrationRandom.State,
            Plays = _playsRandom.State,
            Coach = _coachRandom.State,
            Kicks = _kickRandom.State
        }, HashOptions);
        return snapshot with
        {
            StateHash = Convert.ToHexStringLower(SHA256.HashData(bytes)),
            ActivePlaySnapshot = _liveKickPlay?.Snapshot.Players ?? _runner?.Snapshot
        };
    }

    private static Array FatigueHashEntries(TeamDefinition? team, FatigueTracker? tracker)
    {
        if (team is null || tracker is null)
        {
            return Array.Empty<int>();
        }

        return team.Roster
            .OrderBy(static p => p.PlayerId.Value)
            .Select(p => new
            {
                Id = p.PlayerId.Value,
                Fatigue = tracker.GetFatigue(p.PlayerId),
                Wear = tracker.GetWear(p.PlayerId),
                Unavailable = tracker.IsUnavailable(p.PlayerId, out _)
            })
            .ToArray();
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
                !offenseBook && definition.Motion is not null ||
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

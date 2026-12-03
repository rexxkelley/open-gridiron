// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using System.Security.Cryptography;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Simulation.Kernel;

/// <summary>Single-writer authority for an initialized practice drill.</summary>
public sealed class MatchRunner : IMatchRunner, IDisposable
{
    public const string RandomAlgorithmId = "splitmix64-v1";
    public const string BackendId = "m0-04-drill-v1";
    public const string LocomotionBackendId = "m1-locomotion-v1";
    public const string RulesId = "m0-04-movement-v1";
    public const int MaximumBatchTicks = 256;
    internal const int MaximumDrillPlayers = 22;
    private const int LeadTicks = CommandValidation.MaximumInputLeadTicks;

    private readonly PlayerInitialization[] _roster;
    private readonly Dictionary<PlayerId, int> _playerSlots = [];
    private readonly Dictionary<ControllerId, long> _sequences = [];
    private readonly CommandEnvelope?[][] _scheduled = new CommandEnvelope?[LeadTicks][];
    private readonly int[] _entityOrder;
    private readonly MoveIntent[] _intents;
    private readonly ContactIntent[] _contactIntents;
    private readonly bool[] _commanded;
    private readonly bool[] _catchIntents;
    private readonly PlayerSnapshot[] _nextPlayers;
    private readonly RandomStreamState _randomState;
    private readonly bool _locomotion;
    private readonly Vector2 _practiceHalfExtents;
    private readonly PassingRuntime? _passing;
    private readonly ContactRuntime? _contact;
    private PlayRuntime? _play;
    private PlayState? _playState;
    private PlayState? _nextPlay;
    private PassingState? _passingState;
    private PassingState? _nextPassing;
    private ContactState? _contactState;
    private ContactState? _nextContact;
    private MatchSnapshot _snapshot;
    private int _activeOperation;
    private bool _disposed;
    private bool _faulted;
    private RunMode _mode;
    private KernelDiagnostics _diagnostics;

    public MatchRunner(ReplayMetadata metadata, IReadOnlyList<PlayerInitialization> players)
        : this(metadata, players, default, GetInitialStreams(metadata), RunMode.Initialized)
    {
    }

    internal MatchRunner(ReplayMetadata metadata, IReadOnlyList<PlayerInitialization> players, PassingOptions passing)
        : this(metadata, players, default, GetInitialStreams(metadata), RunMode.Initialized, passing)
    {
    }

    internal MatchRunner(ReplayMetadata metadata, IReadOnlyList<PlayerInitialization> players, ContactOptions contact)
        : this(metadata, players, default, GetInitialStreams(metadata), RunMode.Initialized, contact: contact)
    {
    }

    internal MatchRunner(ReplayMetadata metadata, IReadOnlyList<PlayerInitialization> players, PlayOptions play)
        : this(metadata, players, default, GetInitialStreams(metadata), RunMode.Initialized, play: play)
    {
    }

    private MatchRunner(
        ReplayMetadata metadata, IReadOnlyList<PlayerInitialization> players,
        SimulationTick tick, RandomStreamState randomState, RunMode mode, PassingOptions? passing = null,
        ContactOptions? contact = null, PlayOptions? play = null)
    {
        ValidateMetadata(metadata, passing is not null, contact is not null, play is not null);
        ArgumentNullException.ThrowIfNull(players);
        Metadata = metadata;
        _locomotion = metadata.BackendId != BackendId;
        if (_locomotion)
        {
            _practiceHalfExtents = new FieldLayout(Configuration.Field).PracticeHalfExtents(Configuration.PracticeRunoffMeters);
            if (_practiceHalfExtents.X > 1024 || _practiceHalfExtents.Y > 1024)
            {
                throw new ArgumentException("Locomotion practice half extents cannot exceed 1024 meters.", nameof(metadata));
            }
        }
        _randomState = randomState;
        _mode = mode;
        _roster = players.ToArray();
        foreach (PlayerInitialization player in _roster)
        {
            ArgumentNullException.ThrowIfNull(player);
            ArgumentNullException.ThrowIfNull(player.Pose);
            ArgumentNullException.ThrowIfNull(player.PhysicalProperties);
            if (player.ControllerId is { Value: <= 0 })
            {
                throw new ArgumentException("Controller bindings must use positive IDs.", nameof(players));
            }

            if (_locomotion)
            {
                PlayerLocomotion.ValidateInitialPlayer(player, _practiceHalfExtents);
            }
        }

        Array.Sort(_roster, static (left, right) => left.Pose.PlayerId.Value.CompareTo(right.Pose.PlayerId.Value));
        if (passing is not null)
        {
            _passing = new PassingRuntime(passing, _roster, _practiceHalfExtents, Configuration.TickRateHz);
            _passingState = _passing.Initialize();
        }

        if (contact is not null)
        {
            _contact = new ContactRuntime(contact, _roster, _practiceHalfExtents, Configuration.TickRateHz);
            _contactState = _contact.Initialize();
        }

        if (play is not null)
        {
            _play = new PlayRuntime(play, _roster, _practiceHalfExtents, Configuration.TickRateHz);
            _playState = _play.Initialize();
        }

        _snapshot = new MatchSnapshot(metadata.MatchId, tick, Array.ConvertAll(_roster, static player => player.Pose),
            _playState is null ? _passingState?.Projection : ContactRuntime.BallProjection(_playState.Contact),
            _playState?.Contact.Projection ?? _contactState?.Projection,
            _playState is null ? null : _play!.Projection(_playState));
        for (int i = 0; i < _roster.Length; i++)
        {
            _playerSlots.Add(_roster[i].Pose.PlayerId, i);
            if (_roster[i].ControllerId is { } controller)
            {
                _sequences.TryAdd(controller, 0);
            }
        }

        _entityOrder = Enumerable.Range(0, _roster.Length).OrderBy(i => _roster[i].Pose.EntityId.Value).ToArray();
        _intents = new MoveIntent[_roster.Length];
        _contactIntents = new ContactIntent[_roster.Length];
        _commanded = new bool[_roster.Length];
        _catchIntents = _play is not null ? new bool[_roster.Length] : [];
        _nextPlayers = new PlayerSnapshot[_roster.Length];
        int controlledPlayers = _roster.Count(static player => player.ControllerId.HasValue);
        _diagnostics = new KernelDiagnostics
        {
            EntityCount = _roster.Length,
            CommandBufferCapacity = checked(controlledPlayers * LeadTicks),
            SnapshotsPublished = 1
        };

        for (int i = 0; i < _scheduled.Length; i++)
        {
            _scheduled[i] = new CommandEnvelope?[_roster.Length];
        }
    }

    public ReplayMetadata Metadata { get; }
    public SimulationConfiguration Configuration => Metadata.Configuration;
    public MatchSnapshot Snapshot => Volatile.Read(ref _snapshot);

    internal bool UsedSprintLastTick(PlayerId player)
    {
        MoveIntent move = _intents[_playerSlots[player]];
        return move.Sprint && (move.Longitudinal != 0 || move.Lateral != 0);
    }

    /// <summary>Initializes an original synthetic roster with one controller per player and seeded poses.</summary>
    public static MatchRunner CreateDrill(ReplayMetadata metadata, int playerCount = 1)
    {
        ValidateMetadata(metadata);
        ArgumentOutOfRangeException.ThrowIfNegative(playerCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(playerCount, MaximumDrillPlayers);
        var players = new PlayerInitialization[playerCount];
        var physical = metadata.BackendId == LocomotionBackendId
            ? LocomotionProfiles.WideReceiver
            : new PlayerPhysicalProperties(90, 5, 8, 4, 5, 6);
        var random = new SplitMix64(metadata.Seeds.WorldGeneration);
        FieldDimensions field = metadata.Configuration.Field;
        for (int i = 0; i < players.Length; i++)
        {
            int sign = i % 2 == 0 ? 1 : -1;
            int id = i + 1;
            var position = new Vector3(
                (float)(-sign * field.GoalLineXMeters * (0.1 + 0.05 * random.NextUnitInterval(DrawSite.WorldGenerationX, i + 1))),
                (float)(field.SidelineYMeters * ((i / 2 - 5) * 0.15 + 0.04 * random.NextUnitInterval(DrawSite.WorldGenerationY, i + 1))),
                0);
            var pose = new PlayerSnapshot(
                new EntityId(id), new PlayerId(id), new TeamId(i % 2 + 1), position, Vector3.Zero, sign > 0 ? 0 : -Math.PI);
            players[i] = new PlayerInitialization(pose, physical, new ControllerId(id));
        }

        var streams = new RandomStreamState(metadata.Seeds) with { WorldGeneration = random.State };
        return new MatchRunner(metadata, players, default, streams, RunMode.Initialized);
    }

    public CommandReceipt Submit(ControllerId submittingController, in CommandEnvelope command)
    {
        EnterExclusive();
        try
        {
            RequireLiveMode();
            CommandEnvelope submitted = command;
            _sequences.TryGetValue(submittingController, out long lastSequence);
            bool known = _playerSlots.TryGetValue(submitted.PlayerId, out int slot);
            PlayerControl? control = known ? GetControl(slot) : null;
            CommandReceipt receipt = CommandValidation.ValidateAdmission(
                submitted, Metadata.MatchId, _snapshot.Tick, submittingController, lastSequence, control, out CommandEnvelope scheduled);
            if (receipt.IsScheduled && !AllowsAction(scheduled, scheduled.IntendedTick.Value - _snapshot.Tick.Value == 1))
            {
                receipt = new CommandReceipt(CommandRejection.DisallowedPhase);
            }

            if (!receipt.IsScheduled)
            {
                _diagnostics = _diagnostics with
                {
                    RejectedSubmissions = _diagnostics.RejectedSubmissions + 1,
                    LastAdmissionRejection = receipt.Rejection
                };
                return receipt;
            }

            CommandEnvelope?[] bucket = Bucket(scheduled.IntendedTick);
            bool replaced = bucket[slot].HasValue;
            _sequences[submittingController] = scheduled.Sequence;
            bucket[slot] = scheduled;
            _mode = RunMode.Live;
            _diagnostics = _diagnostics with
            {
                ScheduledCommands = _diagnostics.ScheduledCommands + 1,
                PendingCommands = _diagnostics.PendingCommands + (replaced ? 0 : 1),
                SupersededCommands = _diagnostics.SupersededCommands + (replaced ? 1 : 0)
            };
            return receipt;
        }
        finally
        {
            ExitExclusive();
        }
    }

    public StepResult AdvanceOneTick()
    {
        EnterExclusive();
        try
        {
            RequireLiveMode();
            return AdvanceLiveTick(NextTick());
        }
        finally
        {
            ExitExclusive();
        }
    }

    internal DiagnosticState CaptureDiagnosticState()
    {
        EnterExclusive();
        try
        {
            RequireUsable();
            return BuildDiagnosticState();
        }
        finally
        {
            ExitExclusive();
        }
    }

    private DiagnosticState BuildDiagnosticState() => new(
        Snapshot,
        _randomState with
        {
            Outcomes = _playState?.Contact.OutcomeRandomState ?? _contactState?.OutcomeRandomState ??
                _passingState?.OutcomeRandomState ?? _randomState.Outcomes
        },
        _passingState,
        _playState?.Contact ?? _contactState,
        _playState is { Diagnostics.IsDefault: true } play ? play with { Diagnostics = [] } : _playState);

    internal DiagnosticTick AdvanceDiagnosticTick(Action<PredicateMargin>? observeMargin = null,
        Action<DiagnosticRead>? observeRead = null)
    {
        EnterExclusive();
        List<RandomDraw>? previous = SplitMix64.Recorder;
        List<MathCall>? previousMath = SimMath.Recorder;
        MathStage? previousStage = SimMath.CurrentStage;
        DiagnosticBall? previousBall = DiagnosticBall.Current;
        try
        {
            RequireLiveMode();
            var plan = new DiagnosticPlan();
            var draws = new List<RandomDraw>();
            var math = new List<MathCall>();
            var ball = new DiagnosticBall();
            SplitMix64.Recorder = draws;
            SimMath.Recorder = math;
            SimMath.CurrentStage = MathStage.Other;
            DiagnosticBall.Current = ball;
            StepResult step = AdvanceObservedTick(NextTick(), observeMargin, observeRead, plan);
            return new DiagnosticTick(BuildDiagnosticState(), plan.Intents, plan.ProposedPlayers, plan.BallAction,
                step.Events, step.AppliedCommands, [.. draws], [.. math], ball.Stepped, ball.ReleaseMath);
        }
        finally
        {
            SplitMix64.Recorder = previous;
            SimMath.Recorder = previousMath;
            SimMath.CurrentStage = previousStage;
            DiagnosticBall.Current = previousBall;
            ExitExclusive();
        }
    }

    internal StepResult AdvanceDiagnosticObservationTick(Action<PredicateMargin> observeMargin,
        Action<DiagnosticRead> observeRead)
    {
        EnterExclusive();
        try
        {
            RequireLiveMode();
            return AdvanceObservedTick(NextTick(), observeMargin, observeRead);
        }
        finally
        {
            ExitExclusive();
        }
    }

    private StepResult AdvanceObservedTick(SimulationTick tick, Action<PredicateMargin>? observer,
        Action<DiagnosticRead>? observeRead, DiagnosticPlan? plan = null)
    {
        Action<DiagnosticRead>? previousRead = DiagnosticRead.Observer;
        Action<PredicateMargin>? previous = PredicateMargins.Observer;
        long previousTick = PredicateMargins.Tick;
        try
        {
            DiagnosticRead.Observer = observeRead;
            PredicateMargins.Observer = observer;
            PredicateMargins.Tick = tick.Value;
            return AdvanceLiveTick(tick, plan);
        }
        finally
        {
            DiagnosticRead.Observer = previousRead;
            PredicateMargins.Observer = previous;
            PredicateMargins.Tick = previousTick;
        }
    }

    /// <summary>Commits a bounded batch. Each returned result describes one independently committed tick.</summary>
    public IReadOnlyList<StepResult> AdvanceTicks(int tickCount)
    {
        EnterExclusive();
        try
        {
            RequireLiveMode();
            ArgumentOutOfRangeException.ThrowIfNegative(tickCount);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(tickCount, MaximumBatchTicks);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(tickCount, long.MaxValue - _snapshot.Tick.Value);
            var results = new StepResult[tickCount];
            for (int i = 0; i < results.Length; i++)
            {
                results[i] = AdvanceLiveTick(NextTick());
            }

            return Array.AsReadOnly(results);
        }
        finally
        {
            ExitExclusive();
        }
    }

    /// <summary>Commits recorded winners in player order through the same tick path.</summary>
    public StepResult AdvanceReplayTick(ReadOnlySpan<CommandEnvelope> appliedCommands)
    {
        EnterExclusive();
        try
        {
            RequireUsable();
            if (_mode == RunMode.Live)
            {
                throw new InvalidOperationException("Replay requires a fresh runner or a restored checkpoint.");
            }

            SimulationTick tick = NextTick();
            // Freeze the inputs so validation and execution use the same values.
            if (appliedCommands.Length > _roster.Length)
            {
                throw new ArgumentException("Replay has more commands than players.", nameof(appliedCommands));
            }

            CommandEnvelope[] commands = appliedCommands.ToArray();
            int previousPlayerId = 0;
            foreach (CommandEnvelope command in commands)
            {
                bool known = _playerSlots.TryGetValue(command.PlayerId, out int slot);
                CommandRejection rejection = CommandValidation.ValidateExecution(
                    command, Metadata.MatchId, tick, known ? GetControl(slot) : null,
                    movementAllowed: AllowsAction(command, checkPhase: true));
                if (rejection != CommandRejection.None)
                {
                    throw new ArgumentException($"Replay command for player {command.PlayerId.Value}: {rejection}.", nameof(appliedCommands));
                }

                if (command.PlayerId.Value <= previousPlayerId)
                {
                    throw new ArgumentException("Replay winners must be unique and sorted by player ID.", nameof(appliedCommands));
                }

                previousPlayerId = command.PlayerId.Value;
            }

            StepResult result = BuildStep(tick, commands);
            Publish(result, RunMode.Replay);
            return result;
        }
        finally
        {
            ExitExclusive();
        }
    }

    /// <summary>Returns a detached replay checkpoint for the currently committed tick.</summary>
    public byte[] CaptureCheckpoint() => CaptureState(requireRestorable: true);

    private byte[] CaptureState(bool requireRestorable)
    {
        EnterExclusive();
        try
        {
            RequireUsable();
            if (requireRestorable && (_passing is not null || _contact is not null || _play is not null))
            {
                throw new NotSupportedException("Practice replays reconstruct tick zero from their versioned scenario.");
            }

            byte[] bytes = KernelCheckpoint.Encode(Metadata, _snapshot, _roster, _randomState);
            if (_passing is not null)
            {
                bytes = _passing.EncodeForHash(_passingState!, bytes);
            }

            if (_contact is not null)
            {
                bytes = _contact.EncodeForHash(_contactState!, bytes);
            }

            if (_play is not null)
            {
                bytes = _play.EncodeForHash(_playState!, bytes);
            }

            _diagnostics = _diagnostics with { CheckpointsCaptured = _diagnostics.CheckpointsCaptured + 1 };
            return bytes;
        }
        finally
        {
            ExitExclusive();
        }
    }

    /// <summary>Computes the lowercase SHA-256 digest of a canonical checkpoint.</summary>
    public string ComputeStateHash() => Convert.ToHexStringLower(SHA256.HashData(CaptureState(requireRestorable: false)));

    /// <summary>Restores an authority at a committed replay tick with empty ingress state.</summary>
    public static MatchRunner RestoreCheckpoint(ReplayMetadata metadata, ReadOnlySpan<byte> checkpoint)
    {
        ValidateMetadata(metadata);
        var (tick, players, randomState) = KernelCheckpoint.Decode(metadata, checkpoint);
        try
        {
            return new MatchRunner(metadata, players, tick, randomState, RunMode.Replay);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("Kernel checkpoint does not contain a supported player state.", exception);
        }
    }

    public KernelDiagnostics GetDiagnostics()
    {
        EnterExclusive();
        try
        {
            return _diagnostics with
            {
                Tick = _snapshot.Tick,
                ElapsedSeconds = Configuration.ElapsedSeconds(_snapshot.Tick)
            };
        }
        finally
        {
            ExitExclusive();
        }
    }

    public void Dispose()
    {
        EnterExclusive();
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (CommandEnvelope?[] bucket in _scheduled)
            {
                Array.Clear(bucket);
            }

            _diagnostics = _diagnostics with { PendingCommands = 0 };
        }
        finally
        {
            ExitExclusive();
        }
    }

    private StepResult AdvanceLiveTick(SimulationTick tick, DiagnosticPlan? plan = null)
    {
        CommandEnvelope?[] bucket = Bucket(tick);
        List<CommandEnvelope>? winners = null;
        int consumed = 0;
        for (int slot = 0; slot < bucket.Length; slot++)
        {
            if (bucket[slot] is not { } command)
            {
                continue;
            }

            consumed++;
            CommandRejection rejection = CommandValidation.ValidateExecution(
                command, Metadata.MatchId, tick, GetControl(slot), movementAllowed: AllowsAction(command, checkPhase: true));
            if (rejection == CommandRejection.None)
            {
                (winners ??= []).Add(command);
            }
            else
            {
                _diagnostics = _diagnostics with
                {
                    ExecutionRejectedCommands = _diagnostics.ExecutionRejectedCommands + 1,
                    LastExecutionRejection = rejection
                };
            }
        }

        StepResult result = BuildStep(tick, winners is null ? Array.Empty<CommandEnvelope>() : winners, plan);
        if (consumed != 0)
        {
            Array.Clear(bucket);
            _diagnostics = _diagnostics with { PendingCommands = _diagnostics.PendingCommands - consumed };
        }

        Publish(result, RunMode.Live);
        return result;
    }

    private StepResult BuildStep(SimulationTick tick, IReadOnlyList<CommandEnvelope> applied,
        DiagnosticPlan? diagnosticPlan = null)
    {
        Array.Clear(_intents);
        Array.Clear(_contactIntents);
        Array.Clear(_commanded);
        Array.Clear(_catchIntents);
        BallIntent action = default;
        foreach (CommandEnvelope command in applied)
        {
            int slot = _playerSlots[command.PlayerId];
            _intents[slot] = command.Intent;
            _commanded[slot] = true;
            if (_play is not null && command.Ball.Kind == BallActionKind.Catch)
            {
                _catchIntents[slot] = true;
            }
            else if (command.Ball.Kind != BallActionKind.None)
            {
                action = command.Ball;
            }

            if (command.Contact.Kind != ContactActionKind.None)
            {
                _contactIntents[slot] = command.Contact;
            }
        }

        try
        {
            if (diagnosticPlan is not null)
            {
                SimMath.CurrentStage = MathStage.Plan;
            }

            PassingState? staged = _passing?.PlanMovement(_passingState!, _snapshot, action, _intents);
            ContactState? stagedContact =
                _contact?.PlanMovement(_contactState!, _snapshot, _intents, _contactIntents, _commanded);
            BallIntent playAction = action;
            BallIntent policyAction = default;
            PlayState? stagedPlay =
                _play?.Plan(_playState!, _snapshot, tick, _intents, _contactIntents, _commanded,
                    action, out policyAction);
            if (_play is not null && policyAction.Kind != BallActionKind.None)
            {
                // A policy read takes precedence unless the human committed a ball action this tick.
                playAction = action.Kind != BallActionKind.None && _commanded[0] ? action : policyAction;
            }

            if (diagnosticPlan is not null)
            {
                var intents = ImmutableArray.CreateBuilder<DiagnosticIntent>(_roster.Length);
                for (int slot = 0; slot < _roster.Length; slot++)
                {
                    intents.Add(new DiagnosticIntent(slot, _roster[slot].Pose.PlayerId, _intents[slot],
                        _contactIntents[slot], _commanded[slot], _play is not null && _catchIntents[slot]));
                }

                diagnosticPlan.Intents = intents.MoveToImmutable();
                diagnosticPlan.BallAction = playAction;
                SimMath.CurrentStage = MathStage.Locomotion;
            }

            // Validate staged poses through the shared projection constructors before publishing anything.
            float stepSeconds = (float)Configuration.StepSeconds;
            int carrierSlot = _play is not null &&
                _snapshot.Passing?.Ball is { Phase: BallPhase.Possessed, Owner.Value: > 0 and <= 11 } ball
                ? ball.Owner!.Value.Value - 1 : -1;
            bool carrierRested = carrierSlot < 0 || ContactRuntime.HasBurst(_playState!.Contact, carrierSlot);
            if (!carrierRested)
            {
                // An exhausted carrier loses the burst and the sprint gear until stamina recovers.
                _intents[carrierSlot] = _intents[carrierSlot] with { Sprint = false };
            }

            foreach (int slot in _entityOrder)
            {
                _nextPlayers[slot] = _locomotion
                    ? PlayerLocomotion.Advance(_snapshot.Players[slot], _intents[slot],
                        _roster[slot].PhysicalProperties, stepSeconds, _practiceHalfExtents,
                        carrierBurst: slot == carrierSlot && _commanded[slot] && carrierRested)
                    : DrillMovement.Advance(_snapshot.Players[slot], _intents[slot], stepSeconds);
            }

            if (diagnosticPlan is not null)
            {
                diagnosticPlan.ProposedPlayers = [.. _nextPlayers];
                SimMath.CurrentStage = MathStage.Contact;
            }

            if (_play is not null)
            {
                var facts = new List<SimulationEvent>();
                foreach (CommandEnvelope command in applied)
                {
                    if (command.Intent != default ||
                        (command.Ball.Kind == BallActionKind.None && command.Contact.Kind == ContactActionKind.None))
                    {
                        facts.Add(new SimulationEvent(tick, facts.Count, SimulationEventKind.MovementIntentApplied, command.PlayerId));
                    }
                }

                _nextPlay = _play.Advance(stagedPlay!, _snapshot, _nextPlayers, tick, playAction,
                    _contactIntents, facts, new PlayDefenseInputs(_intents, _commanded, _catchIntents));
                var playSnapshot = new MatchSnapshot(Metadata.MatchId, tick, _nextPlayers,
                    ContactRuntime.BallProjection(_nextPlay.Contact), _nextPlay.Contact.Projection,
                    _play.Projection(_nextPlay));
                return new StepResult(playSnapshot, facts, applied);
            }

            if (_contact is not null)
            {
                var facts = new List<SimulationEvent>();
                foreach (CommandEnvelope command in applied)
                {
                    if (command.Intent != default ||
                        (command.Ball.Kind == BallActionKind.None && command.Contact.Kind == ContactActionKind.None))
                    {
                        facts.Add(new SimulationEvent(tick, facts.Count, SimulationEventKind.MovementIntentApplied, command.PlayerId));
                    }
                }

                _nextContact = _contact.Advance(stagedContact!, _snapshot, _nextPlayers, tick, action,
                    _contactIntents, facts);
                var contactSnapshot = new MatchSnapshot(
                    Metadata.MatchId, tick, _nextPlayers, ContactRuntime.BallProjection(_nextContact), _nextContact.Projection);
                return new StepResult(contactSnapshot, facts, applied);
            }

            if (_passing is not null)
            {
                var facts = new List<SimulationEvent>();
                foreach (CommandEnvelope command in applied)
                {
                    if (command.Intent != default || command.Ball.Kind == BallActionKind.None)
                    {
                        facts.Add(new SimulationEvent(tick, facts.Count, SimulationEventKind.MovementIntentApplied, command.PlayerId));
                    }
                }

                _nextPassing = _passing.Advance(staged!, _snapshot, _nextPlayers, tick, action, facts);
                var passingSnapshot = new MatchSnapshot(Metadata.MatchId, tick, _nextPlayers, _nextPassing.Projection);
                return new StepResult(passingSnapshot, facts, applied);
            }

            SimulationEvent[] events = applied.Count == 0 ? [] : new SimulationEvent[applied.Count];
            for (int i = 0; i < events.Length; i++)
            {
                events[i] = new SimulationEvent(tick, i, SimulationEventKind.MovementIntentApplied, applied[i].PlayerId);
            }

            var snapshot = new MatchSnapshot(Metadata.MatchId, tick, _nextPlayers);
            return new StepResult(snapshot, events, applied);
        }
        catch (ArgumentException exception)
        {
            _faulted = true;
            _diagnostics = _diagnostics with { StateValidationFailures = _diagnostics.StateValidationFailures + 1 };
            throw new InvalidOperationException("Staged simulation state failed validation. Retire this runner.", exception);
        }
        finally
        {
            if (diagnosticPlan is not null)
            {
                SimMath.CurrentStage = MathStage.Other;
            }
        }
    }

    private void Publish(StepResult step, RunMode mode)
    {
        _mode = mode;
        _diagnostics = _diagnostics with
        {
            AppliedCommands = _diagnostics.AppliedCommands + step.AppliedCommands.Count,
            MovementSystemExecutions = _diagnostics.MovementSystemExecutions + 1,
            SnapshotsPublished = _diagnostics.SnapshotsPublished + 1,
            ReplayTicks = _diagnostics.ReplayTicks + (mode == RunMode.Replay ? 1 : 0)
        };
        _passingState = _nextPassing;
        _contactState = _nextContact;
        _playState = _nextPlay;
        _play?.CommitCoverage();
        Volatile.Write(ref _snapshot, step.Snapshot);
    }

    private bool AllowsAction(CommandEnvelope command, bool checkPhase) =>
        (!checkPhase || _play is null || _play.Allows(_playState!, command)) &&
        (_locomotion || !command.Intent.KeepFacing) &&
        (command.Ball.Kind == BallActionKind.None ||
            _passing is not null && (!checkPhase || _passing.Allows(_passingState!, command, _snapshot.Players[0])) ||
            _contact is not null && (!checkPhase || _contact.AllowsBall(_contactState!, command)) ||
            _play is not null && (!checkPhase || _play.AllowsBall(_playState!, command))) &&
        (command.Contact.Kind == ContactActionKind.None ||
            _contact is not null && (!checkPhase || _contact.Allows(_contactState!, command)) ||
            _play is not null);

    private PlayerControl GetControl(int slot) => new(_roster[slot].Pose.PlayerId, _roster[slot].ControllerId);

    private CommandEnvelope?[] Bucket(SimulationTick tick) => _scheduled[tick.Value % LeadTicks];

    private SimulationTick NextTick() => new(checked(_snapshot.Tick.Value + 1));

    private void EnterExclusive()
    {
        if (Interlocked.CompareExchange(ref _activeOperation, 1, 0) != 0)
        {
            throw new InvalidOperationException("The match already has an active operation. Serialize calls in the driver.");
        }
    }

    private void ExitExclusive() => Volatile.Write(ref _activeOperation, 0);

    private void RequireLiveMode()
    {
        RequireUsable();
        if (_mode == RunMode.Replay)
        {
            throw new InvalidOperationException("The runner is in replay mode.");
        }
    }

    private void RequireUsable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_faulted)
        {
            throw new InvalidOperationException("The runner faulted during state validation and must be retired.");
        }
    }

    private static RandomStreamState GetInitialStreams(ReplayMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        return new RandomStreamState(metadata.Seeds);
    }

    private static void ValidateMetadata(ReplayMetadata metadata, bool passing = false, bool contact = false,
        bool play = false)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        bool validBackend = play ? metadata.BackendId == PlayDrill.BackendId
            : passing ? metadata.BackendId == PassingDrill.BackendId
            : contact ? metadata.BackendId == ContactDrill.BackendId
            : IsSupportedBackend(metadata.BackendId);
        if (metadata.RulesId != RulesId || !validBackend ||
            metadata.RandomAlgorithmId != RandomAlgorithmId ||
            (metadata.BackendId == BackendId && metadata.Configuration.PracticeRunoffMeters != 0))
        {
            throw new ArgumentException("Replay metadata must identify supported rules, movement backend, configuration and PRNG.",
                nameof(metadata));
        }
    }

    public static bool IsSupportedBackend(string backendId) => backendId is BackendId or LocomotionBackendId;

    private sealed class DiagnosticPlan
    {
        internal ImmutableArray<DiagnosticIntent> Intents { get; set; }
        internal ImmutableArray<PlayerSnapshot> ProposedPlayers { get; set; }
        internal BallIntent BallAction { get; set; }
    }

    private enum RunMode
    {
        Initialized,
        Live,
        Replay
    }
}

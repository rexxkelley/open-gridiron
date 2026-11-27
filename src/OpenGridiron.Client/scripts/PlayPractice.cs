// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using FieldDirection = System.Numerics.Vector2;
using FieldPosition = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Interactive 11v11 practice. Reads committed snapshots to direct the selected side through validated intents.
/// The authority fills in the remaining assignments and resolves every play outcome.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns attached nodes; the authority runner is explicitly disposed on play change and exit.")]
public partial class PlayPractice : Node3D
{
    private static readonly PlayerId RunningBack = new(2);
    private static readonly ControllerId DefenseController = new(2);

    private enum PassStyleMode { Auto, Bullet, Touch, Lob }

    private readonly record struct ThrowButton(int? Joypad, int? IconIndex);
    private readonly record struct ThrowGesture(ThrowButton Button, PlayerId Target, int StartTick);

    private enum CheckMode
    {
        None,
        Play,
        Session
    }

    [Export(PropertyHint.Range, "0,0.95,0.01")]
    public float ControllerDeadzone { get; set; } = GameplayFeelConfig.Default.StickDeadzone;

    [Export(PropertyHint.Range, "0.25,4,0.05")]
    public float StickResponseExponent { get; set; } = GameplayFeelConfig.Default.StickResponseExponent;

    [Export(PropertyHint.Range, "0.05,1,0.01")]
    public float SprintTriggerThreshold { get; set; } = GameplayFeelConfig.Default.SprintTriggerThreshold;

    [Export(PropertyHint.Range, "6,25,0.1")]
    public float CameraDistanceMeters { get; set; } = GameplayFeelConfig.Default.FollowDistanceMeters;

    [Export(PropertyHint.Range, "20,75,0.5")]
    public float CameraPitchDegrees { get; set; } = GameplayFeelConfig.Default.FollowPitchDegrees;

    [Export(PropertyHint.Range, "6,25,0.1")]
    public float PreSnapDistanceMeters { get; set; } = GameplayFeelConfig.Default.PreSnapDistanceMeters;

    [Export(PropertyHint.Range, "20,75,0.5")]
    public float PreSnapPitchDegrees { get; set; } = GameplayFeelConfig.Default.PreSnapPitchDegrees;

    [Export(PropertyHint.File, "*.json")]
    public string FeelConfigPath { get; set; } = string.Empty;

    [Export]
    public Color HomeUniform { get; set; } = new("#3c83c6");

    [Export]
    public Color AwayUniform { get; set; } = new("#c55730");

    private readonly Dictionary<PlayerId, PracticeMotion> _motions = [];
    private readonly List<SimulationEvent> _playEvents = [];
    private Action _submitHeldInput = null!;
    private Action<StepResult> _commit = null!;
    private Func<bool> _stopLive = null!;
    private GameplayFeelConfig _feel = GameplayFeelConfig.Default;
    private IReadOnlyDictionary<PlayerId, PlayVisual> _visuals =
        new Dictionary<PlayerId, PlayVisual>();
    private PlaySetup _setup = null!;
    private PlaySession? _session;
    private PlayOptions _baseOptions = null!;
    private PlayOptions _options = null!;
    private MatchRunner? _authority;
    private PracticeDriver _driver = null!;
    private PlayController _submitter = null!;
    private PlayView _view = null!;
    private MatchSnapshot _previous = null!;
    private MatchSnapshot _current = null!;
    private BallIntent _pendingPass;
    private ThrowGesture? _throwGesture;
    private PlayerId? _humanThrowTarget;
    private PlayerId? _targetOverride;
    private PlayerId? _defaultTarget;
    private ReadOnlyCollection<PlayerId> _receiverTargets = Array.AsReadOnly(Array.Empty<PlayerId>());
    private PassStyleMode _passStyle;
    private bool _spectatorAutoQb;
    private bool _handoffPlay;
    private int _handoffBufferTicks;
    private bool _qbScrambleLatched;
    private bool _protectBallHeld;
    private int _runnerProtectBufferTicks;
    private bool _controllingDefense;
    private PlayerId _controlledDefender;
    private int _defenseInputTicks;
    private PlayRepResult? _displayedResult;
    private PlayFrameState? _cachedFrame;
    private PlayerId _lastFocusPlayer;
    private PlayOptions? _lastFocusOptions;
    private string _lastFocusLabel = string.Empty;
    private PlayPhase _phase = PlayPhase.PreSnap;
    private CheckMode _checkMode;
    private int _ticks;
    private string _message = string.Empty;

    internal PlaySetup Setup => _setup;
    internal PlayOptions Options => _options;
    internal MatchSnapshot Current => _current;
    internal IReadOnlyDictionary<PlayerId, PracticeMotion> Motions => _motions;
    internal PlayView View => _view;
    internal bool Paused => _driver.Paused;
    internal bool Finished => _phase is PlayPhase.Result or PlayPhase.Summary;
    internal PlayPhase Phase => _phase;
    internal PlaySession? Session => _session;
    internal PlayRepResult? Result => _displayedResult;
    internal string Message => _message;
    internal GameplayFeelConfig FeelConfig => _feel;
    internal bool ControllingDefense => _controllingDefense;
    internal PlayerId ControlledPlayer => _spectatorAutoQb ? _view.FocusPlayer :
        _controllingDefense ? _controlledDefender : OffensiveCarrier ?? PlayDrill.QuarterbackId;
    internal IReadOnlyList<PlayerId> ReceiverTargets => _receiverTargets;
    internal string PassStyleLabel => _passStyle switch
    {
        PassStyleMode.Bullet => "Bullet",
        PassStyleMode.Touch => "Touch",
        PassStyleMode.Lob => "Lob",
        _ => "Auto"
    };
    internal bool ProtectBallHeld => _phase == PlayPhase.Live && OffensiveCarrier.HasValue && _protectBallHeld;
    internal float ThrowChargeFraction => _throwGesture is { } gesture
        ? Math.Clamp((_ticks - gesture.StartTick) / (float)(_feel.TouchMaxHoldTicks + 1), 0, 1)
        : 0;

    public override void _Ready()
    {
        SetProcess(false);
        string[] args = OS.GetCmdlineUserArgs();
        if (args.Contains("--m1-check", StringComparer.Ordinal) ||
            args.Contains("--passing", StringComparer.Ordinal) ||
            args.Contains("--passing-check", StringComparer.Ordinal) ||
            args.Contains("--contact", StringComparer.Ordinal) ||
            args.Contains("--contact-check", StringComparer.Ordinal))
        {
            GD.PushError("Play mode cannot be combined with the M0, M1, M2 or M3 drill modes.");
            GetTree().Quit(2);
            return;
        }

        if (args.Contains("--content", StringComparer.Ordinal))
        {
            GD.PushError("Play mode does not use --content; it loads the versioned content/base/plays fixtures.");
            GetTree().Quit(2);
            return;
        }

        if (args.Contains("--play-check", StringComparer.Ordinal) &&
            args.Contains("--practice-check", StringComparer.Ordinal))
        {
            GD.PushError("Choose either --play-check or --practice-check.");
            GetTree().Quit(2);
            return;
        }

        _checkMode = args.Contains("--practice-check", StringComparer.Ordinal) ? CheckMode.Session :
            args.Contains("--play-check", StringComparer.Ordinal) ? CheckMode.Play : CheckMode.None;
        try
        {
            _setup = PlayOptionsParser.Parse(args);
            _spectatorAutoQb = _setup.Options.ScriptedQuarterback;
            _feel = ResolveFeelConfig();
            _submitHeldInput = SubmitHeldInput;
            _commit = Commit;
            _stopLive = () => _phase != PlayPhase.Live;
            _session = _checkMode == CheckMode.Play ? null : new PlaySession(_setup,
                _checkMode == CheckMode.Session ? 3 : null);
            BeginPlay(_session is null ? _setup.Options : _session.Start(), keepResult: false);
        }
        catch (ArgumentException error)
        {
            GD.PushError($"Could not initialize play practice: {error.Message}");
            GetTree().Quit(2);
            return;
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException)
        {
            GD.PushError($"Play authority is unavailable: {error.Message}");
            GetTree().Quit(2);
            return;
        }

        AddChild(PracticeField.Create(Host.Configuration.Field, Host.Configuration.PracticeRunoffMeters,
            practicePresentation: true));
        _view = new PlayView(this, _current, Host.Configuration, _setup, _options, HomeUniform, AwayUniform);
        _view.ApplyFeelConfig(_feel);
        _view.SetOptions(_options);
        _view.UpdateMotion(_motions, _driver.Paused, snap: true);
        ApplyAudioSettings();
        Present();
        if (_checkMode == CheckMode.Play)
        {
            CallDeferred(nameof(RunChecks));
            return;
        }

        if (_checkMode == CheckMode.Session)
        {
            CallDeferred(nameof(RunSessionChecks));
            return;
        }

        SetProcess(true);
    }

    public override void _ExitTree() => _authority?.Dispose();

    private GameplayFeelConfig ResolveFeelConfig()
    {
        if (!ReferenceEquals(_setup.FeelConfig, GameplayFeelConfig.Default))
        {
            return _setup.FeelConfig;
        }

        if (!string.IsNullOrWhiteSpace(FeelConfigPath))
        {
            return GameplayFeelConfig.Load(ProjectSettings.GlobalizePath(FeelConfigPath));
        }

        GameplayFeelConfig feel = _setup.FeelConfig with
        {
            StickDeadzone = ControllerDeadzone,
            StickResponseExponent = StickResponseExponent,
            SprintTriggerThreshold = SprintTriggerThreshold,
            FollowDistanceMeters = CameraDistanceMeters,
            FollowPitchDegrees = CameraPitchDegrees,
            PreSnapDistanceMeters = PreSnapDistanceMeters,
            PreSnapPitchDegrees = PreSnapPitchDegrees
        };
        return feel.Validate();
    }

    private void ApplyAudioSettings() => _view?.ApplyFeelConfig(_feel);

    public override void _Process(double delta)
    {
        if (_phase == PlayPhase.Live)
        {
            _driver.AdvanceFrame(delta, _submitHeldInput, _commit, _stopLive);
        }

        Present(delta);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_checkMode == CheckMode.None && IsProcessing() && HandleInput(@event))
        {
            GetViewport().SetInputAsHandled();
        }
    }

    private bool HandleInput(InputEvent @event)
    {
        int? joypad = @event is InputEventJoypadButton ? @event.Device : null;
        if (PlayControls.IsThrowReleaseEvent(@event, out int? iconIndex))
        {
            return ReleaseThrow(new ThrowButton(joypad, iconIndex));
        }

        if (_phase == PlayPhase.Live && !_controllingDefense && !_spectatorAutoQb && CanThrow())
        {
            if (PlayControls.IsLiveThrowawayEvent(@event))
            {
                QueueThrowaway();
                return true;
            }

            if (joypad.HasValue &&
                PlayControls.TryGetLivePassReceiverButton(@event, out int directIcon, out bool directPressed) &&
                directPressed)
            {
                if (_handoffPlay && directIcon == 0)
                {
                    _handoffBufferTicks = _feel.InputBufferTicks;
                    _message = "Handoff queued";
                }
                else if (directIcon < _receiverTargets.Count)
                {
                    PlayerId directTarget = _receiverTargets[directIcon];
                    _targetOverride = directTarget;
                    QueueThrow(new ThrowButton(joypad, directIcon), directTarget);
                }

                return true;
            }
        }

        if (PlayControls.CommandFor(@event) is not { } command ||
            (_phase != PlayPhase.PreSnap && command is PlayCommand.SelectDefensePrev or PlayCommand.SelectDefenseNext))
        {
            return false;
        }

        if (_phase != PlayPhase.Live || _controllingDefense || _spectatorAutoQb ||
            !OffensiveCarrier.HasValue || @event is not InputEventKey { PhysicalKeycode: Key.X })
        {
            bool throwButton = command == PlayCommand.PassBlockHint || (command == PlayCommand.Snap && joypad.HasValue);
            Apply(command, throwButton ? new ThrowButton(joypad, null) : null);
        }

        return true;
    }

    internal void ApplyForCheck(PlayCommand command) => Apply(command);

    /// <summary>Advances the real interactive loop for the headless session check.</summary>
    internal bool AdvanceForCheck()
    {
        if (_phase != PlayPhase.Live)
        {
            return false;
        }


        _driver.AdvanceFrame(1.0, _submitHeldInput, _commit, _stopLive);
        Present();
        return _phase == PlayPhase.Live;
    }

    internal void PresentForCheck() => Present();

    /// <summary>Presents one committed result through the production view for the headless session check.</summary>
    internal void PresentResultForCheck(PlayOptions options, MatchSnapshot initial, MatchSnapshot final,
        PlayRepResult result, PlaySession session)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(initial);
        ArgumentNullException.ThrowIfNull(final);
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(session);
        _options = options;
        _visuals = PlayVisuals.Build(options);
        _view.SetOptions(options);
        _view.Reset(initial);
        _view.SetFrame(new PlayFrameState(PlayPhase.Result, options, session,
            PlayHudText.Focus(PlayDrill.QuarterbackId, options), null, result));
        _view.Present(initial, final, 1, _motions, paused: false, CommandRejection.None, "check");
    }

    private void BeginPlay(PlayOptions options, bool keepResult)
    {
        ArgumentNullException.ThrowIfNull(options);
        _baseOptions = options;
        if (!_controllingDefense)
        {
            _spectatorAutoQb = options.ScriptedQuarterback;
        }

        PlayOptions effective = !_spectatorAutoQb && _controllingDefense
            ? options with { ScriptedQuarterback = true }
            : options;
        MatchRunner runner;
        try
        {
            runner = PlayDrill.Create(effective);
        }
        catch (ArgumentException error)
        {
            throw new ArgumentException(
                $"Invalid play options for '{effective.Offense.Id}' vs '{effective.Defense.Id}': {error.Message}", error);
        }

        _authority?.Dispose();
        _authority = runner;
        _driver = new PracticeDriver(runner);
        _submitter = new PlayController(runner);
        _options = effective;
        _previous = _current = runner.Snapshot;
        _visuals = PlayVisuals.Build(effective);
        _playEvents.Clear();
        _ticks = 0;
        ClearLiveInput();
        _humanThrowTarget = null;
        _targetOverride = null;
        _qbScrambleLatched = false;
        _handoffPlay = effective.Offense.Kind == PlayKind.Run && effective.Offense.Assignments.Any(
            static assignment => assignment is { Slot: 1, Kind: AssignmentKind.Carry });
        _receiverTargets = Array.AsReadOnly(ForwardPassEligibility.EligibleReceivers(effective).ToArray());
        _defaultTarget = _receiverTargets.FirstOrDefault(target => effective.Offense.Assignments.Any(
            assignment => assignment.Slot == target.Value - 1 && assignment.Kind == AssignmentKind.PassRoute));
        if (_defaultTarget == default(PlayerId) && _receiverTargets.Count > 0)
        {
            _defaultTarget = _receiverTargets[0];
        }
        else if (_defaultTarget == default(PlayerId))
        {
            _defaultTarget = null;
        }
        _phase = PlayPhase.PreSnap;
        if (!keepResult)
        {
            _displayedResult = null;
        }

        _message = string.Empty;
        RefreshMotion(snap: true);
        _view?.SetOptions(effective);
        _view?.Reset(_current);
        _view?.UpdateMotion(_motions, _driver.Paused, snap: true);
        _view?.SetPaused(_driver.Paused);
        if (_controllingDefense)
        {
            _controllingDefense = !_spectatorAutoQb;
            if (_controllingDefense)
            {
                SelectDefender(switching: false);
            }
        }
    }

    private void ResetPlay()
    {
        BeginPlay(_setup.Options, keepResult: false);
        _message = "Replay";
    }

    private void ResetToNextPlay()
    {
        if (_session is null)
        {
            ResetPlay();
            return;
        }

        PlayOptions options;
        if (_phase == PlayPhase.Summary)
        {
            options = _session.Start();
            BeginPlay(options, keepResult: false);
            _message = "New practice session";
        }
        else
        {
            options = _session.NextPlay();
            BeginPlay(options, keepResult: true);
            _message = FormattableString.Invariant(
                $"Next play · {_session.OffensePool[_session.OffenseIndex]} vs {_session.DefensePool[_session.DefenseIndex]}");
        }
    }

    private void SnapPlay()
    {
        if (_phase != PlayPhase.PreSnap)
        {
            return;
        }

        _phase = PlayPhase.Live;
        _playEvents.Clear();
        _ticks = 0;
        ClearLiveInput();
        _humanThrowTarget = null;
        _targetOverride ??= _defaultTarget;
        _displayedResult = null;
        _message = "Snap";
        _view?.OnSnapAudio();
    }

    private void RefreshMotion(bool snap, bool pushToView = true)
    {
        _motions.Clear();
        for (int index = 0; index < _current.Players.Count; index++)
        {
            PlayerSnapshot current = _current.Players[index];
            PlayerSnapshot previous = index < _previous.Players.Count ? _previous.Players[index] : current;
            PlayerPhysicalProperties physical = _visuals.TryGetValue(current.PlayerId, out PlayVisual? visual)
                ? visual.Physical
                : LocomotionProfiles.WideReceiver;
            _motions[current.PlayerId] = RepEnded(_current) ? default :
                PracticeMotion.From(previous, current, Host.Configuration.StepSeconds, physical);
        }

        if (pushToView)
        {
            _view?.UpdateMotion(_motions, _driver.Paused, snap);
        }
    }

    private void Commit(StepResult result)
    {
        _previous = _current;
        _current = result.Snapshot;
        _ticks++;
        _playEvents.AddRange(result.Events);
        RefreshMotion(snap: false, pushToView: false);
        if (!_spectatorAutoQb && !_controllingDefense)
        {
            _view?.SetManualControl(ControlledPlayer, controllingDefense: false, smoothCamera: true);
        }

        _view?.Commit(result, _previous, _motions);
        foreach (SimulationEvent fact in result.Events)
        {
            switch (fact.Kind)
            {
                case SimulationEventKind.PassReleased:
                    _message = FormattableString.Invariant($"Release P{fact.PlayerId.Value}");
                    break;
                case SimulationEventKind.CatchCompleted:
                    _message = FormattableString.Invariant($"Catch P{fact.PlayerId.Value}");
                    break;
                case SimulationEventKind.Interception:
                    _message = FormattableString.Invariant($"Interception P{fact.PlayerId.Value}");
                    break;
                case SimulationEventKind.CarrierDowned:
                    _message = FormattableString.Invariant($"Down P{fact.PlayerId.Value}");
                    break;
                case SimulationEventKind.TackleAttempted or SimulationEventKind.BlockShed or
                     SimulationEventKind.BallRecovered when _controllingDefense && fact.PlayerId == _controlledDefender:
                    _defenseInputTicks = 0;
                    break;
                case SimulationEventKind.HandoffCompleted:
                    _handoffBufferTicks = 0;
                    _message = FormattableString.Invariant($"Handoff P{fact.PlayerId.Value}");
                    break;
                case SimulationEventKind.PracticeRepEnded:
                    _message = FormattableString.Invariant($"Whistle P{fact.PlayerId.Value}");
                    break;
            }
        }

        if (RepEnded(_current) || result.Events.Any(static fact =>
                fact.Kind == SimulationEventKind.PracticeRepEnded))
        {
            bool ended = RepEnded(_current) ||
                _playEvents.Any(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded);
            _phase = PlayPhase.Result;
            ClearLiveInput();
            _displayedResult = PlayRepResult.From(_session?.PlayIndex ?? 0, _options, _current, _playEvents,
                _ticks, ended);
            if (_session is { LimitReached: false })
            {
                _session.CompletePlay(_options, _displayedResult);
            }
            if (_session is { LimitReached: true })
            {
                _phase = PlayPhase.Summary;
            }

            _message = _phase == PlayPhase.Summary
                ? FormattableString.Invariant($"Result {_displayedResult.Chip}; session complete · R starts a new session")
                : FormattableString.Invariant($"Result {_displayedResult.Chip}; R next selected play");
        }
    }

    private void Present(double delta = 0)
    {
        _view.SetPlayArtInspect(_phase == PlayPhase.PreSnap && PracticeInput.IsPlayArtInspectHeld());
        _view.SetAimingPassLead(_phase == PlayPhase.Live && CanThrow()
            ? PracticeInput.ReadPassLead(_view.CameraBasis, _feel)
            : default);
        _view.SetFrame(BuildFrame());
        _view.Present(_previous, _current, _phase == PlayPhase.Live ? _driver.PoseAlpha : 1f, _motions,
            _driver.Paused, CommandRejection.None, _message,
            protectPlayer: ProtectBallHeld ? ControlledPlayer : null);
        bool preSnap = _phase == PlayPhase.PreSnap;
        _view.TrackCamera(delta, preSnap ? _feel.PreSnapDistanceMeters : _feel.FollowDistanceMeters,
            preSnap ? _feel.PreSnapPitchDegrees : _feel.FollowPitchDegrees, _driver.Paused);
    }

    private string CachedFocusLabel(PlayerId player)
    {
        if (_lastFocusPlayer == player && ReferenceEquals(_lastFocusOptions, _options))
        {
            return _lastFocusLabel;
        }

        _lastFocusPlayer = player;
        _lastFocusOptions = _options;
        _lastFocusLabel = PlayHudText.Focus(player, _options);
        return _lastFocusLabel;
    }

    private PlayFrameState BuildFrame()
    {
        PlayerId? selectedTarget = !_controllingDefense && (_phase == PlayPhase.PreSnap || CanThrow())
            ? SelectedTarget()
            : null;
        string focusLabel = _spectatorAutoQb
            ? _view.FocusLabel
            : CachedFocusLabel(ControlledPlayer);
        string passStyleLabel = PassStyleLabel;
        bool protectHeld = ProtectBallHeld;
        float throwCharge = ThrowChargeFraction;
        bool muted = _feel.Muted;
        if (_cachedFrame is { } existing &&
            existing.Phase == _phase &&
            ReferenceEquals(existing.Options, _options) &&
            ReferenceEquals(existing.Session, _session) &&
            existing.FocusLabel == focusLabel &&
            existing.HumanThrowTarget == _humanThrowTarget &&
            ReferenceEquals(existing.Result, _displayedResult) &&
            existing.SelectedTarget == selectedTarget &&
            existing.PassStyleLabel == passStyleLabel &&
            existing.ControllingDefense == _controllingDefense &&
            existing.ProtectBallHeld == protectHeld &&
            MathF.Abs(existing.ThrowChargeFraction - throwCharge) < 0.001f &&
            existing.Muted == muted)
        {
            return existing;
        }

        _cachedFrame = new PlayFrameState(_phase, _options, _session, focusLabel, _humanThrowTarget, _displayedResult)
        {
            SelectedTarget = selectedTarget,
            PassStyleLabel = passStyleLabel,
            ControllingDefense = _controllingDefense,
            ProtectBallHeld = protectHeld,
            ThrowChargeFraction = throwCharge,
            Muted = muted
        };
        return _cachedFrame;
    }

    private PlayerId? OffensiveCarrier => _current.Passing?.Ball is
        { Phase: BallPhase.Possessed or BallPhase.Preparing, Owner: { } owner } &&
        owner.Value <= _options.Offense.Slots.Count ? owner : null;

    private MoveIntent ReadMovement() => PracticeInput.Read(_view.CameraBasis, locomotion: true, _feel);

    private void SubmitHeldInput()
    {
        if (_spectatorAutoQb || _phase != PlayPhase.Live)
        {
            return;
        }

        if (_controllingDefense)
        {
            SubmitDefense();
            return;
        }

        if (OffensiveCarrier is not { } carrier)
        {
            ClearLiveInput();
            return;
        }

        MoveIntent movement = ReadMovement();
        bool quarterback = carrier == PlayDrill.QuarterbackId;
        ForwardPassState passState = ForwardPassEligibility.Evaluate(_options, _current);
        BallIntent ball = default;
        if (quarterback)
        {
            _qbScrambleLatched |= movement.Sprint || !passState.BehindLineOfScrimmage || passState.IsQuarterbackRunner;
            if (_feel.AutoPocketKeepFacing && _options.Offense.Kind == PlayKind.Pass &&
                !_qbScrambleLatched && passState.CanThrowForwardPass)
            {
                movement = movement with { KeepFacing = true };
            }

            if (passState.CanThrowForwardPass)
            {
                ball = ReadQuarterbackAction(movement);
            }
            else
            {
                _throwGesture = null;
                _pendingPass = default;
                _handoffBufferTicks = 0;
            }
        }
        else
        {
            _throwGesture = null;
            _pendingPass = default;
            _handoffBufferTicks = 0;
        }

        bool runnerProtectBuffered = _runnerProtectBufferTicks > 0;
        if (runnerProtectBuffered)
        {
            _runnerProtectBufferTicks--;
        }

        bool runnerMode = !quarterback || passState.IsQuarterbackRunner || _qbScrambleLatched ||
            _options.Offense.Kind == PlayKind.Run;
        _protectBallHeld = runnerMode && (PracticeInput.IsProtectBallHeld() || runnerProtectBuffered);
        ContactIntent contact = _protectBallHeld ? ContactIntent.ProtectBall() : default;
        CommandReceipt receipt = _submitter.Submit(PlayDrill.Controller, carrier, movement, ball, contact);
        if (!receipt.IsScheduled)
        {
            _message = $"Input rejected ({receipt.Rejection})";
        }
        else if (ball.Kind == BallActionKind.Pass)
        {
            _humanThrowTarget = ball.Receiver;
            _message = ball.Receiver is { } receiver
                ? FormattableString.Invariant($"Human {ball.Style} throw to P{receiver.Value}")
                : "Throwaway";
        }
    }

    private BallIntent ReadQuarterbackAction(MoveIntent movement)
    {
        if (_throwGesture is { } gesture && _ticks + 1 - gesture.StartTick > _feel.TouchMaxHoldTicks)
        {
            QueuePass(gesture.Target, PassStyle.Bullet);
        }

        BallIntent pass = _pendingPass;
        _pendingPass = default;
        if (pass.Kind == BallActionKind.Pass)
        {
            _handoffBufferTicks = 0;
            return pass;
        }

        bool manualHandoff = false;
        if (_handoffBufferTicks > 0)
        {
            _handoffBufferTicks--;
            manualHandoff = true;
        }

        // Check the upcoming authority tick. Sprint during the mesh lets the quarterback keep the ball.
        bool autoHandoff = _handoffPlay && _feel.AutoHandoffMesh && !movement.Sprint &&
            _ticks + 1 is >= 6 and <= 24 &&
            FieldPosition.DistanceSquared(Player(PlayDrill.QuarterbackId).PositionMeters,
                Player(RunningBack).PositionMeters) <= 2.6f * 2.6f;
        return _handoffPlay && (manualHandoff || autoHandoff) ? BallIntent.Handoff(RunningBack) : default;
    }

    private void SubmitDefense()
    {
        MoveIntent move = ReadMovement();
        ContactIntent contact = default;
        if (_defenseInputTicks > 0)
        {
            _defenseInputTicks--;
            if (BlockerFor(_controlledDefender) is { } blocker)
            {
                contact = ContactIntent.Shed(ShedEffort(move, _controlledDefender, blocker));
            }
            else if (_current.Passing?.Ball.Phase is BallPhase.Loose or BallPhase.Grounded)
            {
                contact = ContactIntent.Recover();
            }
            else if (OffensiveCarrier.HasValue)
            {
                contact = ContactIntent.Tackle();
            }
        }

        _submitter.Submit(DefenseController, _controlledDefender, move, contact: contact);
    }

    private PlayerId? BlockerFor(PlayerId defender)
    {
        if (_current.Contact is { } contact)
        {
            foreach (EngagementSnapshot engagement in contact.Engagements)
            {
                if (engagement.Defender == defender)
                {
                    return engagement.Blocker;
                }
            }
        }

        return null;
    }

    private float ShedEffort(MoveIntent move, PlayerId defender, PlayerId blocker)
    {
        var direction = new FieldDirection(move.Longitudinal, move.Lateral);
        FieldDirection toBlocker = Planar(Player(blocker).PositionMeters - Player(defender).PositionMeters);
        if (toBlocker.LengthSquared() < 0.0001f)
        {
            return 0;
        }

        FieldDirection forward = FieldDirection.Normalize(toBlocker);
        float toward = FieldDirection.Dot(direction, forward);
        float lateral = MathF.Abs(FieldDirection.Dot(direction, new FieldDirection(-forward.Y, forward.X)));
        return toward >= 0.35f && toward >= lateral ? -0.8f : lateral >= 0.35f ? 0.85f : 0f;
    }

    private void QueuePrimaryAction(ThrowButton? button)
    {
        if (_phase == PlayPhase.Live && _controllingDefense)
        {
            _defenseInputTicks = _feel.InputBufferTicks;
            _message = "Defensive action queued";
        }
        else if (CanThrow() && _handoffPlay)
        {
            _handoffBufferTicks = _feel.InputBufferTicks;
            _message = "Handoff queued";
        }
        else if (_phase == PlayPhase.Live && !_spectatorAutoQb && !_controllingDefense &&
                 !CanThrow() && OffensiveCarrier.HasValue)
        {
            _runnerProtectBufferTicks = _feel.InputBufferTicks;
            _message = "Protect ball queued";
        }
        else
        {
            QueueThrow(button);
        }
    }

    private void QueueThrowaway()
    {
        if (!CanThrow())
        {
            _message = "Quarterback is not eligible to throw away the ball.";
            return;
        }

        if (_pendingPass.Kind != BallActionKind.None)
        {
            return;
        }

        if (ForwardPassEligibility.BuildThrowawayIntent(_options, _current) is { } intent)
        {
            _throwGesture = null;
            _pendingPass = intent;
            _message = "Throwaway queued";
        }
    }

    private void QueueThrow(ThrowButton? button, PlayerId? iconTarget = null)
    {
        if (!CanThrow())
        {
            _message = "The authority owns the ball; only the bound quarterback may throw while he possesses it.";
            return;
        }

        if (_throwGesture.HasValue || _pendingPass.Kind != BallActionKind.None)
        {
            return;
        }

        if ((iconTarget ?? SelectedTarget()) is not { } target)
        {
            _message = "No eligible receiver is published in this play.";
            return;
        }

        if (_passStyle == PassStyleMode.Auto && button is { } source)
        {
            _throwGesture = new ThrowGesture(source, target, _ticks);
            _message = FormattableString.Invariant($"Charging throw to P{target.Value}");
            return;
        }

        PassStyle style = _passStyle switch
        {
            PassStyleMode.Bullet => PassStyle.Bullet,
            PassStyleMode.Touch => PassStyle.Touch,
            _ => PassStyle.Lob
        };
        QueuePass(target, style);
    }

    private bool ReleaseThrow(ThrowButton button)
    {
        if (_throwGesture is not { } gesture || gesture.Button != button)
        {
            return false;
        }

        _throwGesture = null;
        if (CanThrow())
        {
            int held = _ticks - gesture.StartTick;
            QueuePass(gesture.Target, held <= _feel.LobMaxHoldTicks ? PassStyle.Lob : PassStyle.Touch);
        }

        return true;
    }

    private void QueuePass(PlayerId target, PassStyle style)
    {
        _throwGesture = null;
        _pendingPass = new BallIntent(BallActionKind.Pass, target, style,
            PracticeInput.ReadPassLead(_view.CameraBasis, _feel));
        _message = FormattableString.Invariant($"{style} queued to P{target.Value}");
    }

    private void SelectTarget(int index)
    {
        if (index >= _receiverTargets.Count)
        {
            _message = "No receiver assigned to that icon.";
            return;
        }

        PlayerId target = _receiverTargets[index];
        if (_phase == PlayPhase.PreSnap)
        {
            SelectTargetBeforeThrow(index);
        }
        else
        {
            QueueThrow(new ThrowButton(null, index), target);
            if (_throwGesture?.Target == target || _pendingPass.Receiver == target)
            {
                _targetOverride = target;
            }
        }
    }

    private void CycleTarget(int delta)
    {
        if (_phase != PlayPhase.PreSnap && !CanThrow())
        {
            _message = "Choose a target before release.";
            return;
        }

        if (SelectedTarget() is not { } current)
        {
            _message = "No eligible receiver is published in this play.";
            return;
        }

        int index = _receiverTargets.IndexOf(current);
        SelectTargetBeforeThrow((index + delta + _receiverTargets.Count) % _receiverTargets.Count);
    }

    private void SelectTargetBeforeThrow(int index)
    {
        _targetOverride = _receiverTargets[index];
        _message = FormattableString.Invariant($"Throw target P{_targetOverride.Value}");
        _view?.OnUiSound(PlayUiSound.Target);
    }

    private PlayerId? SelectedTarget() => _targetOverride ??
        (_current.Passing?.Diagnostics.Target is { } target && _receiverTargets.Contains(target) ? target :
            _defaultTarget ?? (_receiverTargets.Count > 0 ? _receiverTargets[0] : null));

    private bool CanThrow() => _phase == PlayPhase.Live && !_options.ScriptedQuarterback && !_controllingDefense &&
        ForwardPassEligibility.CanThrowForwardPass(_options, _current);

    private void ClearLiveInput()
    {
        _pendingPass = default;
        _throwGesture = null;
        _handoffBufferTicks = 0;
        _defenseInputTicks = 0;
        _runnerProtectBufferTicks = 0;
        _protectBallHeld = false;
    }

    private PlayerSnapshot Player(PlayerId id) => _current.Players[id.Value - 1];

    private static FieldDirection Planar(FieldPosition position) => new(position.X, position.Y);

    private void ToggleSide()
    {
        if (_spectatorAutoQb)
        {
            _message = "The authority controls both sides in film mode.";
            return;
        }

        if (_controllingDefense)
        {
            ClearLiveInput();
            _controllingDefense = false;
            if (_phase == PlayPhase.PreSnap && _options.ScriptedQuarterback)
            {
                BeginPlay(_baseOptions, keepResult: _displayedResult is not null);
            }
            else
            {
                _view?.SetManualControl(ControlledPlayer, controllingDefense: false, smoothCamera: true);
            }

            _view?.OnUiSound(PlayUiSound.Switch);
            _message = FormattableString.Invariant($"Offense control P{ControlledPlayer.Value}");
        }
        else
        {
            if (_phase == PlayPhase.PreSnap && !_options.ScriptedQuarterback)
            {
                _controllingDefense = true;
                BeginPlay(_baseOptions, keepResult: _displayedResult is not null);
            }
            else
            {
                SelectDefender(switching: false);
            }
        }
    }

    private void SelectDefender(bool switching)
    {
        BallSnapshot? ball = _current.Passing?.Ball;
        FieldDirection target = Planar(ball?.PositionMeters ?? default);
        FieldDirection velocity = Planar(ball?.VelocityMetersPerSecond ?? default);
        FieldDirection projected = target;
        if (switching)
        {
            if (ball?.Owner is { } owner)
            {
                PlayerSnapshot carrier = Player(owner);
                target = Planar(carrier.PositionMeters);
                velocity = Planar(carrier.VelocityMetersPerSecond);
            }

            projected = target + 0.25f * velocity;
        }

        PlayerId best = default;
        float bestScore = float.PositiveInfinity;
        foreach (PlayerSnapshot player in _current.Players)
        {
            PlayerId candidate = player.PlayerId;
            if (candidate.Value <= _options.Offense.Slots.Count || (switching && candidate == _controlledDefender))
            {
                continue;
            }

            FieldDirection position = Planar(player.PositionMeters);
            float score = FieldDirection.Distance(position, projected);
            if (switching)
            {
                if (FieldDirection.Dot(position - target, velocity) < 0)
                {
                    score += 1.75f;
                }

                if (BlockerFor(candidate).HasValue)
                {
                    score += 2.5f;
                }
            }

            if (score < bestScore || (score == bestScore && candidate.Value < best.Value))
            {
                bestScore = score;
                best = candidate;
            }
        }

        if (best == default)
        {
            return;
        }

        ClearLiveInput();
        _controllingDefense = true;
        _controlledDefender = best;
        _view?.SetManualControl(best, controllingDefense: true, smoothCamera: _phase == PlayPhase.Live);
        _view?.OnUiSound(PlayUiSound.Switch);
        _message = FormattableString.Invariant($"Defense control P{best.Value}");
    }

    private void Apply(PlayCommand command, ThrowButton? button = null)
    {
        switch (command)
        {
            case PlayCommand.Reset:
                if (_checkMode == CheckMode.Play)
                {
                    ResetPlay();
                }
                else
                {
                    ResetToNextPlay();
                }

                break;
            case PlayCommand.ReplaySamePlay:
                BeginPlay(_baseOptions, keepResult: false);
                _message = "Replay same play";
                break;
            case PlayCommand.Snap:
                if (_phase == PlayPhase.PreSnap)
                {
                    SnapPlay();
                }
                else if (_phase == PlayPhase.Live)
                {
                    QueuePrimaryAction(button);
                }
                else if (_feel.QuickAdvanceOnPrimary)
                {
                    ResetToNextPlay();
                }
                else
                {
                    _message = "Press R for the next selected play.";
                }

                break;
            case PlayCommand.SelectOffensePrev:
                SelectOffense(-1);
                break;
            case PlayCommand.SelectOffenseNext:
                SelectOffense(1);
                break;
            case PlayCommand.SelectDefensePrev:
                SelectDefense(-1);
                break;
            case PlayCommand.SelectDefenseNext:
                SelectDefense(1);
                break;
            case PlayCommand.TargetPrev:
                CycleTarget(-1);
                break;
            case PlayCommand.TargetNext:
                CycleTarget(1);
                break;
            case >= PlayCommand.SelectTarget1 and <= PlayCommand.SelectTarget5:
                SelectTarget(command - PlayCommand.SelectTarget1);
                break;
            case PlayCommand.CyclePassStyle:
                _passStyle = _passStyle == PassStyleMode.Lob ? PassStyleMode.Auto : _passStyle + 1;
                _view?.OnUiSound(PlayUiSound.Select);
                _message = $"Pass style {PassStyleLabel}";
                break;
            case PlayCommand.Throwaway:
                QueueThrowaway();
                break;
            case PlayCommand.ToggleSide:
                ToggleSide();
                break;
            case PlayCommand.ToggleMute:
                _feel = _feel with { Muted = !_feel.Muted };
                _view?.ApplyFeelConfig(_feel);
                _message = _feel.Muted ? "Sound muted" : "Sound on";
                break;
            case PlayCommand.Camera:
                _view.CycleCamera();
                break;
            case PlayCommand.Debug:
                _view.CycleDebug();
                break;
            case PlayCommand.Model:
                _view.ToggleModel();
                break;
            case PlayCommand.Pause:
                _driver.TogglePause();
                _view.SetPaused(_driver.Paused);
                break;
            case PlayCommand.Step:
                StepWhilePaused();
                break;
            case PlayCommand.FocusNext:
                if (_spectatorAutoQb)
                {
                    PlayerId focus = _view.FocusNext();
                    _message = FormattableString.Invariant(
                        $"Film focus P{focus.Value} ({_view.FocusLabel})");
                }
                else if (!_controllingDefense && _phase == PlayPhase.PreSnap && !_options.ScriptedQuarterback)
                {
                    _controllingDefense = true;
                    BeginPlay(_baseOptions, keepResult: _displayedResult is not null);
                }
                else
                {
                    SelectDefender(switching: _controllingDefense);
                }

                break;

            case PlayCommand.PassBlockHint:
                QueuePrimaryAction(button);
                break;
            default:
                break;
        }
    }

    private void SelectOffense(int delta)
    {
        if (_phase != PlayPhase.PreSnap || _session is null)
        {
            _message = "Offense selection is locked once the ball is snapped.";
            return;
        }

        _session.SelectOffense(delta);
        PlayOptions options = _session.CurrentOptions;
        BeginPlay(options, keepResult: true);
        _view?.OnUiSound(PlayUiSound.Select);
        _message = FormattableString.Invariant($"Offense {options.Offense.Id} · seed {options.Seed}");
    }

    private void SelectDefense(int delta)
    {
        if (_phase != PlayPhase.PreSnap || _session is null)
        {
            _message = "Defense selection is locked once the ball is snapped.";
            return;
        }

        _session.SelectDefense(delta);
        PlayOptions options = _session.CurrentOptions;
        BeginPlay(options, keepResult: true);
        _view?.OnUiSound(PlayUiSound.Select);
        _message = FormattableString.Invariant(
            $"Defense {options.Defense.Id} · {options.Shell} · seed {options.Seed}");
    }

    private void StepWhilePaused()
    {
        if (_checkMode == CheckMode.Play)
        {
            if (Finished)
            {
                _message = "The repetition has ended; R replays it.";
                return;
            }

            if (_driver.StepWhilePaused(_submitHeldInput) is { } playCheckStep)
            {
                Commit(playCheckStep);
            }

            return;
        }

        if (_phase == PlayPhase.PreSnap)
        {
            SnapPlay();
        }

        if (_phase != PlayPhase.Live)
        {
            _message = "The repetition has ended; R starts the next selected play.";
            return;
        }

        if (_driver.StepWhilePaused(_submitHeldInput) is { } step)
        {
            Commit(step);
        }
    }

    private static bool RepEnded(MatchSnapshot snapshot) =>
        snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended;

    private void RunChecks()
    {
        try
        {
            int passes = PlayChecks.Run(this, _view, _setup);
            GD.Print($"OPENGRIDIRON_PLAY_CHECK_OK shells=3 plays=3 assignments=22 passes={passes}");
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void RunSessionChecks()
    {
        try
        {
            PlaySessionChecks.Run(this, _view, _setup);
            CheckManualInput();
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void CheckManualInput()
    {
        _controllingDefense = false;
        _spectatorAutoQb = false;
        GameplayFeelConfig feel = GameplayFeelConfig.Default;
        _feel = feel;
        PlayOptions passing = PlayOptionsParser.Parse(["--play", "--seed", "42"]).Options;
        using var primary = new InputEventJoypadButton { ButtonIndex = JoyButton.A, Pressed = true };
        using var shot = new InputEventKey { PhysicalKeycode = Key.Key2, Pressed = true };

        BeginPlay(passing, keepResult: false);
        SnapPlay();
        double halfTick = Host.Configuration.StepSeconds / 2;
        _driver.AdvanceFrame(halfTick, _submitHeldInput, _commit);
        _driver.TogglePause();
        Require(_driver.PoseAlpha == 0.5f, "Pause must freeze the interpolated pose.");
        StepWhilePaused();
        _driver.TogglePause();
        _driver.AdvanceFrame(halfTick, _submitHeldInput, _commit);
        Require(_ticks == 1 && _driver.PoseAlpha == 1f, "Resume must hold the stepped pose until the next commit.");

        RequirePassAt(0, PassStyle.Lob);
        RequirePassAt(feel.LobMaxHoldTicks, PassStyle.Lob);
        RequirePassAt(feel.LobMaxHoldTicks + 1, PassStyle.Touch);
        RequirePassAt(feel.TouchMaxHoldTicks, PassStyle.Touch);
        RequirePassAt(feel.TouchMaxHoldTicks, PassStyle.Bullet);

        BeginPlay(passing, keepResult: false);
        Apply(PlayCommand.SelectTarget2);
        Require(BuildFrame().SelectedTarget == ReceiverTargets[1], "Pre-snap icon selection must update the target.");
        SnapPlay();
        Apply(PlayCommand.CyclePassStyle);
        Apply(PlayCommand.PassBlockHint);
        Require(Advance().Ball is { Kind: BallActionKind.Pass, Style: PassStyle.Bullet } explicitPass &&
            explicitPass.Receiver == ReceiverTargets[1], "An explicit mode must throw on press to the selected target.");

        BeginPlay(passing, keepResult: false);
        Apply(PlayCommand.FocusNext);
        PlayerId first = ControlledPlayer;
        Apply(PlayCommand.FocusNext);
        PlayerId second = ControlledPlayer;
        Require(ControllingDefense && first.Value > 11 && second.Value > 11 && first != second,
            "Manual focus must switch between distinct defenders.");
        SnapPlay();
        Apply(PlayCommand.PassBlockHint);
        CommandEnvelope defend = Advance();
        Require(defend.ControllerId == DefenseController && defend.PlayerId == second &&
            defend.Contact.Kind == ContactActionKind.Tackle, "Primary action must send a tackle from the switched defender.");
        Apply(PlayCommand.ToggleSide);
        Require(!ControllingDefense && Advance().PlayerId == PlayDrill.QuarterbackId,
            "Switching to offense must return control to the quarterback.");

        PlayOptions handoff = PlayOptionsParser.Parse(
            ["--play", "--offense", "shotgun-inside-zone", "--defense", "cover3-blitz", "--seed", "43"]).Options;
        BeginPlay(handoff, keepResult: false);
        SnapPlay();
        while (ControlledPlayer == PlayDrill.QuarterbackId && _ticks < 24)
        {
            Advance();
        }

        Require(handoff.Shell == CoverageShell.Cover3 && ControlledPlayer == RunningBack &&
            Advance().PlayerId == RunningBack, "The mesh must transfer command input to the running back.");
        Apply(PlayCommand.ReplaySamePlay);
        Require(_options == handoff && _phase == PlayPhase.PreSnap && _current.Tick.Value == 0,
            "Replay must preserve both calls and the seed and restart at tick zero.");

        ResetToNextPlay();
        SnapPlay();
        while (_phase == PlayPhase.Live && _ticks < 1200)
        {
            Advance();
        }

        Require(Finished, "The practice session must reach the result before testing quick advance.");
        primary.Pressed = true;
        Require(HandleInput(primary) && _phase == PlayPhase.PreSnap && _current.Tick.Value == 0,
            "The primary press must advance from a completed play to the next pre-snap.");

        GD.Print("OPENGRIDIRON_MANUAL_INPUT_OK auto_pass_windows=5 explicit_pass=True defenders=2 auto_handoff=True replay=True quick_advance=True pause_continuity=True");

        void RequirePassAt(int held, PassStyle expected)
        {
            BeginPlay(passing, keepResult: false);
            primary.Pressed = true;
            Require(HandleInput(primary) && _phase == PlayPhase.Live, "The primary press must snap the play.");
            primary.Pressed = false;
            Require(!HandleInput(primary), "Releasing the snap button must not initiate a throw.");
            Require(Advance() is { Ball.Kind: BallActionKind.None, Intent.KeepFacing: true },
                "The first tick should have pocket facing and no throw.");

            shot.Pressed = true;
            Require(HandleInput(shot), "Receiver icon press was not handled.");
            for (int tick = 0; tick < held; tick++)
            {
                Require(Advance().Ball.Kind == BallActionKind.None, "Auto fired before the release or Bullet threshold.");
            }

            if (expected != PassStyle.Bullet)
            {
                shot.Pressed = false;
                Require(HandleInput(shot), "Receiver icon release was not handled.");
            }

            Require(Advance().Ball is { Kind: BallActionKind.Pass } pass && pass.Style == expected &&
                pass.Receiver == ReceiverTargets[1], "Wrong pass style or receiver on the trigger tick.");
        }

        CommandEnvelope Advance()
        {
            _submitHeldInput();
            StepResult step = _authority!.AdvanceOneTick();
            _commit(step);
            return step.AppliedCommands.SingleOrDefault();
        }

        static void Require(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
    }

    private IMatchHost Host => _driver.Host;
}

// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

/// <summary>
/// Interactive M4/M5 11v11 practice. Every participant is planned by the authority from the committed
/// assignments; pre-snap selection, snap, result and reset are session bookkeeping only. The bound quarterback
/// may submit movement and a throw through the validated command envelope; no other participant is owned by
/// the client.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns attached nodes; the authority runner is explicitly disposed on play change and exit.")]
public partial class PlayPractice : Node3D
{
    private static readonly PracticeMotion Standing = new(0, 0, "Idle", null);

    private enum CheckMode
    {
        None,
        Play,
        Session
    }

    [Export(PropertyHint.Range, "0,0.95,0.01")]
    public float ControllerDeadzone { get; set; } = PracticeInput.DefaultStickDeadzone;

    [Export(PropertyHint.Range, "6,25,0.1")]
    public float CameraDistanceMeters { get; set; } = 19f;

    [Export(PropertyHint.Range, "20,75,0.5")]
    public float CameraPitchDegrees { get; set; } = 48f;

    [Export]
    public Color HomeUniform { get; set; } = new("#3c83c6");

    [Export]
    public Color AwayUniform { get; set; } = new("#c55730");

    private readonly Dictionary<PlayerId, PracticeMotion> _motions = [];
    private readonly List<SimulationEvent> _playEvents = [];
    private IReadOnlyDictionary<PlayerId, PlayVisual> _visuals =
        new Dictionary<PlayerId, PlayVisual>();
    private PlaySetup _setup = null!;
    private PlaySession? _session;
    private PlayOptions _options = null!;
    private MatchRunner? _authority;
    private PracticeDriver _driver = null!;
    private PlayController _submitter = null!;
    private PlayView _view = null!;
    private MatchSnapshot _previous = null!;
    private MatchSnapshot _current = null!;
    private PlayerId? _pendingThrow;
    private PlayerId? _humanThrowTarget;
    private PlayerId? _targetOverride;
    private int _tackleInputTicks;
    private PlayRepResult? _displayedResult;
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
        _view.SetOptions(_options);
        _view.UpdateMotion(_motions, _driver.Paused, snap: true);
        _view.SetFrame(BuildFrame());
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

    public override void _Process(double delta)
    {
        if (_phase == PlayPhase.Live)
        {
            _driver.AdvanceFrame(delta, SubmitHeldInput, Commit, () => _phase != PlayPhase.Live);
        }

        Present(delta);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_checkMode != CheckMode.None || !IsProcessing() ||
            PlayControls.CommandFor(@event) is not { } command)
        {
            return;
        }

        if (_phase != PlayPhase.PreSnap && command is PlayCommand.SelectDefensePrev or PlayCommand.SelectDefenseNext)
        {
            return;
        }

        Apply(command);
        GetViewport().SetInputAsHandled();
        Present();
    }

    internal void ApplyForCheck(PlayCommand command) => Apply(command);

    /// <summary>Advances the real interactive loop for the headless session check.</summary>
    internal bool AdvanceForCheck()
    {
        if (_phase != PlayPhase.Live)
        {
            return false;
        }


        _driver.AdvanceFrame(1.0, SubmitHeldInput, Commit, () => _phase != PlayPhase.Live);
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
        MatchRunner runner;
        try
        {
            runner = PlayDrill.Create(options);
        }
        catch (ArgumentException error)
        {
            throw new ArgumentException(
                $"Invalid play options for '{options.Offense.Id}' vs '{options.Defense.Id}': {error.Message}", error);
        }

        _authority?.Dispose();
        _authority = runner;
        _driver = new PracticeDriver(runner);
        _submitter = new PlayController(runner);
        _options = options;
        _previous = _current = runner.Snapshot;
        _visuals = PlayVisuals.Build(options);
        _playEvents.Clear();
        _ticks = 0;
        _pendingThrow = null;
        _humanThrowTarget = null;
        _targetOverride = null;
        _tackleInputTicks = 0;
        _phase = PlayPhase.PreSnap;
        if (!keepResult)
        {
            _displayedResult = null;
        }

        _message = string.Empty;
        RefreshMotion(snap: true);
        _view?.SetOptions(options);
        _view?.Reset(_current);
        _view?.UpdateMotion(_motions, _driver.Paused, snap: true);
        _view?.SetPaused(_driver.Paused);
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
        _pendingThrow = null;
        _humanThrowTarget = null;
        _targetOverride ??= DefaultTarget();
        _displayedResult = null;
        _message = "Snap";
    }

    private void RefreshMotion(bool snap)
    {
        _motions.Clear();
        for (int index = 0; index < _current.Players.Count; index++)
        {
            PlayerSnapshot current = _current.Players[index];
            PlayerSnapshot previous = index < _previous.Players.Count ? _previous.Players[index] : current;
            PlayerPhysicalProperties physical = _visuals.TryGetValue(current.PlayerId, out PlayVisual? visual)
                ? visual.Physical
                : LocomotionProfiles.WideReceiver;
            _motions[current.PlayerId] = RepEnded(_current) ? Standing :
                PracticeMotion.From(previous, current, Host.Configuration.StepSeconds, physical);
        }

        _view?.UpdateMotion(_motions, _driver.Paused, snap);
    }

    private void Commit(StepResult result)
    {
        _previous = _current;
        _current = result.Snapshot;
        _ticks++;
        _playEvents.AddRange(result.Events);
        RefreshMotion(snap: false);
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
            _displayedResult = PlayRepResult.From(_session?.PlayIndex ?? 0, _options, _current, _playEvents,
                _ticks, ended);
            _session?.CompletePlay(_options, _displayedResult);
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
        _view.SetFrame(BuildFrame());
        _view.Present(_previous, _current, _phase == PlayPhase.Live ? _driver.PoseAlpha : 1f, _motions,
            _driver.Paused, CommandRejection.None, _message);
        _view.TrackCamera(delta, CameraDistanceMeters, CameraPitchDegrees, _driver.Paused);
    }

    private PlayFrameState BuildFrame() => new(_phase, _options, _session, _view.FocusLabel,
        _humanThrowTarget, _displayedResult)
    {
        SelectedTarget = _view.FocusPlayer.Value <= _options.Offense.Slots.Count &&
                (_phase == PlayPhase.PreSnap || CanThrow()) ? _targetOverride ?? DefaultTarget() : null
    };

    private void SubmitHeldInput()
    {
        if (_session is null || _phase != PlayPhase.Live)
        {
            return;
        }

        BallSnapshot? ball = _current.Passing?.Ball;
        PlayerId focus = _view.FocusPlayer;
        if (!_options.ScriptedQuarterback && focus.Value > _options.Offense.Slots.Count)
        {
            ContactIntent tackle = _tackleInputTicks > 0 && ball is
            { Phase: BallPhase.Possessed or BallPhase.Preparing, Owner.Value: <= 11 }
                ? ContactIntent.Tackle() : default;
            _tackleInputTicks = Math.Max(0, _tackleInputTicks - 1);
            _submitter.Submit(new ControllerId(2), focus, ReadMovement(), contact: tackle);
            return;
        }

        if (!_options.ScriptedQuarterback && ball is { Phase: BallPhase.Possessed, Owner: { } carrier } &&
            carrier != PlayDrill.QuarterbackId && carrier.Value <= _options.Offense.Slots.Count)
        {
            _submitter.Submit(PlayDrill.Controller, carrier, ReadMovement());
            return;
        }

        bool quarterbackHolds = ball is { Phase: BallPhase.Possessed or BallPhase.Preparing, Owner: { } owner } &&
            owner == PlayDrill.QuarterbackId;
        if (!quarterbackHolds)
        {
            _pendingThrow = null;
            return;
        }

        MoveIntent movement = ReadMovement();
        bool throwNow = ball?.Phase == BallPhase.Possessed && _pendingThrow is { };
        if (!throwNow && movement == default)
        {
            return;
        }

        BallIntent ballIntent = throwNow
            ? new BallIntent(BallActionKind.Pass, _pendingThrow, PassStyle.Touch)
            : default;
        CommandReceipt receipt = _submitter.Submit(PlayDrill.Controller, PlayDrill.QuarterbackId, movement,
            ballIntent);
        if (receipt.IsScheduled)
        {
            if (throwNow)
            {
                _humanThrowTarget = _pendingThrow;
                _message = FormattableString.Invariant($"Human throw to P{_pendingThrow?.Value}");
                _pendingThrow = null;
            }
        }
        else
        {
            _pendingThrow = null;
            _message = $"Input rejected ({receipt.Rejection})";
        }
    }

    private MoveIntent ReadMovement()
    {
        float deadzone = float.IsFinite(ControllerDeadzone)
            ? Mathf.Clamp(ControllerDeadzone, 0, 0.95f)
            : PracticeInput.DefaultStickDeadzone;
        return PracticeInput.Read(_view.CameraBasis, locomotion: true, deadzone);
    }

    private void QueueThrow()
    {
        if (_phase != PlayPhase.Live)
        {
            _message = _phase == PlayPhase.PreSnap
                ? "The authority owns the scripted read until the snap; Enter/A snaps."
                : "The repetition has ended; R starts the next selected play.";
            return;
        }

        if (!_options.ScriptedQuarterback && _view.FocusPlayer.Value > _options.Offense.Slots.Count)
        {
            _tackleInputTicks = 12;
            _message = "Tackle queued";
            return;
        }

        if (!CanThrow())
        {
            _message = "The authority owns the ball; only the bound quarterback may throw while he possesses it.";
            return;
        }

        List<PlayerId> candidates = ThrowCandidates();
        if (candidates.Count == 0)
        {
            _message = "No eligible receiver is published in this play.";
            return;
        }

        PlayerId target = _targetOverride is { } selected && candidates.Contains(selected)
            ? selected
            : CommittedTarget(candidates) ?? candidates[0];
        _pendingThrow = target;
        _message = FormattableString.Invariant($"Throw queued to P{target.Value}");
    }

    private void CycleTarget(int delta)
    {
        if (_phase != PlayPhase.PreSnap && !CanThrow())
        {
            _message = "Choose a target before release.";
            return;
        }

        List<PlayerId> candidates = ThrowCandidates();
        if (candidates.Count == 0)
        {
            _message = "No eligible receiver is published in this play.";
            return;
        }

        PlayerId current = _targetOverride is { } selected && candidates.Contains(selected)
            ? selected
            : CommittedTarget(candidates) ?? candidates[0];
        int index = candidates.IndexOf(current);
        _targetOverride = candidates[(index + delta + candidates.Count) % candidates.Count];
        _message = FormattableString.Invariant($"Throw target P{_targetOverride.Value}");
    }

    private PlayerId? CommittedTarget(IReadOnlyList<PlayerId> candidates) =>
        _current.Passing?.Diagnostics.Target is { } target && candidates.Contains(target) ? target : null;

    private bool CanThrow() => _phase == PlayPhase.Live && _current.Passing?.Ball is
    { Phase: BallPhase.Possessed, Owner: { } owner } && owner == PlayDrill.QuarterbackId;

    private PlayerId? DefaultTarget()
    {
        for (int slot = 1; slot < _options.Offense.Slots.Count; slot++)
        {
            if (_options.Offense.Slots[slot].Eligible && _options.Offense.Assignments[slot].Kind == AssignmentKind.PassRoute)
            {
                return new PlayerId(slot + 1);
            }
        }

        return null;
    }

    private List<PlayerId> ThrowCandidates()
    {
        var candidates = new List<PlayerId>();
        for (int slot = 1; slot < _options.Offense.Slots.Count; slot++)
        {
            if (_options.Offense.Slots[slot].Eligible)
            {
                candidates.Add(new PlayerId(slot + 1));
            }
        }

        return candidates;
    }

    private void Apply(PlayCommand command)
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
            case PlayCommand.Snap:
                if (_phase == PlayPhase.PreSnap)
                {
                    SnapPlay();
                }
                else if (_phase == PlayPhase.Live)
                {
                    QueueThrow();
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
                {
                    _pendingThrow = null;
                    _tackleInputTicks = 0;
                    PlayerId focus = _view.FocusNext();
                    _message = FormattableString.Invariant(
                        $"Film focus P{focus.Value} ({_view.FocusLabel})");
                    break;
                }

            case PlayCommand.PassBlockHint:
                QueueThrow();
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

            if (_driver.StepWhilePaused(SubmitHeldInput) is { } playCheckStep)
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

        if (_driver.StepWhilePaused(SubmitHeldInput) is { } step)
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
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private IMatchHost Host => _driver.Host;
}

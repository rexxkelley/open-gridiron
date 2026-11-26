// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

/// <summary>
/// Interactive M4 11v11 play. All 22 participants are planned by the authority from their assignments; the
/// client submits no gameplay commands and presents only the committed snapshots, ordered events and the
/// published intelligence projection.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns attached nodes; the authority runner is explicitly disposed on replay and exit.")]
public partial class PlayPractice : Node3D
{
    [Export(PropertyHint.Range, "6,25,0.1")]
    public float CameraDistanceMeters { get; set; } = 14.5f;

    [Export(PropertyHint.Range, "20,75,0.5")]
    public float CameraPitchDegrees { get; set; } = 42f;

    [Export]
    public Color HomeUniform { get; set; } = new("#36739e");

    [Export]
    public Color AwayUniform { get; set; } = new("#a85a39");

    private readonly Dictionary<PlayerId, PracticeMotion> _motions = [];
    private IReadOnlyDictionary<PlayerId, PlayVisual> _visuals =
        new Dictionary<PlayerId, PlayVisual>();
    private PlaySetup _setup = null!;
    private MatchRunner? _authority;
    private PracticeDriver _driver = null!;
    private PlayView _view = null!;
    private MatchSnapshot _previous = null!;
    private MatchSnapshot _current = null!;
    private string _message = string.Empty;
    private bool _checkMode;
    private bool _finished;

    internal PlaySetup Setup => _setup;
    internal MatchSnapshot Current => _current;
    internal IReadOnlyDictionary<PlayerId, PracticeMotion> Motions => _motions;
    internal PlayView View => _view;
    internal bool Paused => _driver.Paused;
    internal bool Finished => _finished;
    internal string Message => _message;

    public override void _Ready()
    {
        SetProcess(false);
        string[] args = OS.GetCmdlineUserArgs();
        if (args.Contains("--practice-check", StringComparer.Ordinal) ||
            args.Contains("--m1-check", StringComparer.Ordinal) ||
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

        _checkMode = args.Contains("--play-check", StringComparer.Ordinal);
        try
        {
            _setup = PlayOptionsParser.Parse(args);
            ResetPlay();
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

        AddChild(PracticeField.Create(Host.Configuration.Field, Host.Configuration.PracticeRunoffMeters));
        _view = new PlayView(this, _current, Host.Configuration, _setup, HomeUniform, AwayUniform);
        _view.UpdateMotion(_motions, _driver.Paused, snap: true);
        Present();
        if (_checkMode)
        {
            CallDeferred(nameof(RunChecks));
            return;
        }

        SetProcess(true);
    }

    public override void _ExitTree() => _authority?.Dispose();

    public override void _Process(double delta)
    {
        if (!_finished)
        {
            _driver.AdvanceFrame(delta, SubmitHeldInput, Commit);
        }

        Present(delta);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_checkMode || !IsProcessing() || PlayControls.CommandFor(@event) is not { } command)
        {
            return;
        }

        Apply(command);
        GetViewport().SetInputAsHandled();
        Present();
    }

    internal void ApplyForCheck(PlayCommand command) => Apply(command);

    private void ResetPlay()
    {
        MatchRunner runner = PlayDrill.Create(_setup.Options);
        _authority?.Dispose();
        _authority = runner;
        _driver = new PracticeDriver(runner);
        _previous = _current = runner.Snapshot;
        _visuals = PlayVisuals.Build(_setup.Options);
        _message = string.Empty;
        _finished = RepEnded(_current);
        RefreshMotion(snap: true);
        _view?.Reset(_current);
        _view?.UpdateMotion(_motions, _driver.Paused, snap: true);
        _view?.SetPaused(_driver.Paused);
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
            _motions[current.PlayerId] = PracticeMotion.From(previous, current, Host.Configuration.StepSeconds,
                physical);
        }

        _view?.UpdateMotion(_motions, _driver.Paused, snap);
    }

    private void Commit(StepResult result)
    {
        _previous = _current;
        _current = result.Snapshot;
        RefreshMotion(snap: false);
        _view?.Commit(result, _previous, _motions);
        foreach (SimulationEvent fact in result.Events)
        {
            switch (fact.Kind)
            {
                case SimulationEventKind.PassReleased:
                    _message = $"Release P{fact.PlayerId.Value}";
                    break;
                case SimulationEventKind.CatchCompleted:
                    _message = $"Catch P{fact.PlayerId.Value}";
                    break;
                case SimulationEventKind.Interception:
                    _message = $"Interception P{fact.PlayerId.Value}";
                    break;
                case SimulationEventKind.CarrierDowned:
                    _message = $"Down P{fact.PlayerId.Value}";
                    break;
                case SimulationEventKind.PracticeRepEnded:
                    _message = $"Rep ended P{fact.PlayerId.Value}; R replays";
                    break;
            }
        }

        if (RepEnded(_current))
        {
            _finished = true;
        }
    }

    private void Present(double delta = 0)
    {
        _view.Present(_previous, _current, _finished ? 1f : _driver.PoseAlpha, _motions, _driver.Paused,
            CommandRejection.None, _message);
        _view.TrackCamera(delta, CameraDistanceMeters, CameraPitchDegrees, _driver.Paused);
    }

    private static void SubmitHeldInput()
    {
        // The M4 drill is assignment-driven: every participant is planned by the authority each tick.
    }

    private void Apply(PlayCommand command)
    {
        switch (command)
        {
            case PlayCommand.Reset:
                ResetPlay();
                _message = "Replay";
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
                _message = $"Film focus P{_view.FocusNext().Value}";
                break;
            case PlayCommand.PassBlockHint:
                _message = "Pass/block is committed by the authority in play mode";
                break;
            default:
                break;
        }
    }

    private void StepWhilePaused()
    {
        if (_finished)
        {
            _message = "The repetition has ended; R replays it.";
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

    private IMatchHost Host => _driver.Host;
}

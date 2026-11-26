// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using NumericsVector2 = System.Numerics.Vector2;

namespace OpenGridiron.Client;

/// <summary>
/// Interactive M2 passing drill. The QB submits typed snap/pass commands; every visible
/// position, ball pose and outcome comes from PassingDrill's committed snapshots.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns attached nodes; the authority runner is explicitly disposed on reset and exit.")]
public partial class PassingPractice : Node3D
{
    [Export(PropertyHint.Range, "0,0.95,0.01")]
    public float ControllerDeadzone { get; set; } = PracticeInput.DefaultStickDeadzone;

    [Export(PropertyHint.Range, "6,25,0.1")]
    public float CameraDistanceMeters { get; set; } = 11.5f;

    [Export(PropertyHint.Range, "20,75,0.5")]
    public float CameraPitchDegrees { get; set; } = 39f;

    [Export]
    public Color HomeUniform { get; set; } = new("#36739e");

    [Export]
    public Color AwayUniform { get; set; } = new("#a85a39");

    private readonly Dictionary<PlayerId, PracticeMotion> _motions = [];
    private PassingSetup _setup = null!;
    private MatchRunner? _authority;
    private PracticeDriver _driver = null!;
    private PassingController _controller = null!;
    private PassingView _view = null!;
    private MatchSnapshot _previous = null!;
    private MatchSnapshot _current = null!;
    private MoveIntent _heldInput;
    private BallIntent _pendingBall;
    private CommandRejection _rejection;
    private NumericsVector2 _placement;
    private PlayerId _selectedReceiver = new(3);
    private PassStyle _style;
    private string _message = string.Empty;
    private bool _checkMode;
    private bool _requireRig;
    private bool _requireM2;

    internal PassingSetup Setup => _setup;
    internal MatchSnapshot Current => _current;
    internal IReadOnlyDictionary<PlayerId, PracticeMotion> Motions => _motions;
    internal int SelectedReceiver => _selectedReceiver.Value;
    internal PassStyle Style => _style;
    internal NumericsVector2 Placement => _placement;
    internal CommandRejection LastRejection => _rejection;
    internal bool Paused => _driver.Paused;
    internal PassingView View => _view;

    public override void _Ready()
    {
        SetProcess(false);
        string[] args = OS.GetCmdlineUserArgs();
        if (args.Contains("--practice-check", StringComparer.Ordinal) || args.Contains("--m1-check", StringComparer.Ordinal))
        {
            GD.PushError("Passing mode cannot be combined with --practice-check or --m1-check.");
            GetTree().Quit(2);
            return;
        }

        _checkMode = args.Contains("--passing-check", StringComparer.Ordinal);
        _requireRig = args.Contains("--require-rig", StringComparer.Ordinal);
        _requireM2 = args.Contains("--require-m2-assets", StringComparer.Ordinal);
        try
        {
            _setup = PassingOptionsParser.Parse(args);
            _style = _setup.Style;
            _placement = default;
            _selectedReceiver = PassingControls.ReceiverAtSlot(1);
            ResetDrill();
        }
        catch (ArgumentException error)
        {
            GD.PushError($"Could not initialize passing practice: {error.Message}");
            GetTree().Quit(2);
            return;
        }
        catch (Exception error) when (error is InvalidOperationException or NotSupportedException)
        {
            GD.PushError($"Passing authority is unavailable: {error.Message}");
            GetTree().Quit(2);
            return;
        }

        AddChild(PracticeField.Create(Host.Configuration.Field, Host.Configuration.PracticeRunoffMeters));
        _view = new PassingView(this, _current, Host.Configuration, _setup.Options, _setup.Debug,
            HomeUniform, AwayUniform);
        _view.SelectReceiver(_selectedReceiver);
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
        ReadPlacementStick();
        _heldInput = ReadMovement();
        _driver.AdvanceFrame(delta, SubmitHeldInput, Commit);
        Present(delta);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_checkMode || !IsProcessing())
        {
            return;
        }

        if (PassingControls.CommandFor(@event) is not { } command)
        {
            return;
        }

        Apply(command);
        GetViewport().SetInputAsHandled();
        Present();
    }

    internal void ApplyForCheck(PassingCommand command) => Apply(command);

    private void ResetDrill()
    {
        MatchRunner runner = PassingDrill.Create(_setup.Options);
        _authority?.Dispose();
        _authority = runner;
        _driver = new PracticeDriver(runner);
        _controller = new PassingController(runner);
        _previous = _current = runner.Snapshot;
        _pendingBall = default;
        _rejection = CommandRejection.None;
        _message = string.Empty;
        _selectedReceiver = ClampReceiver(_selectedReceiver);
        RefreshMotion(snap: true);
        _view?.Reset(_current, _setup.Options);
        _view?.SelectReceiver(_selectedReceiver);
        _view?.UpdateMotion(_motions, _driver.Paused, snap: true);
    }

    private void RefreshMotion(bool snap)
    {
        _motions.Clear();
        for (int index = 0; index < _current.Players.Count; index++)
        {
            PlayerSnapshot current = _current.Players[index];
            PlayerSnapshot previous = index < _previous.Players.Count ? _previous.Players[index] : current;
            _motions[current.PlayerId] = PracticeMotion.From(previous, current, Host.Configuration.StepSeconds,
                PassingActor.PhysicalFor(current.PlayerId));
        }

        _view?.UpdateMotion(_motions, _driver.Paused, snap);
    }

    private void Commit(StepResult result)
    {
        _previous = _current;
        _current = result.Snapshot;
        RefreshMotion(snap: false);
        _view?.Commit(result, _previous, _motions);
    }

    private void Present(double delta = 0)
    {
        _view.Present(_previous, _current, _driver.PoseAlpha, _motions, _driver.Paused, _style, _placement,
            _rejection, _message);
        _view.TrackCamera(delta, CameraDistanceMeters, CameraPitchDegrees, _driver.Paused);
    }

    private MoveIntent ReadMovement()
    {
        float deadzone = float.IsFinite(ControllerDeadzone)
            ? Mathf.Clamp(ControllerDeadzone, 0, 0.95f)
            : PracticeInput.DefaultStickDeadzone;
        return PracticeInput.Read(_view.CameraBasis, locomotion: true, deadzone);
    }

    private void ReadPlacementStick()
    {
        var devices = Input.GetConnectedJoypads();
        if (devices.Count == 0)
        {
            return;
        }

        int pad = devices[0];
        var stick = new NumericsVector2(Input.GetJoyAxis(pad, JoyAxis.RightX), -Input.GetJoyAxis(pad, JoyAxis.RightY));
        float deadzone = float.IsFinite(ControllerDeadzone)
            ? Mathf.Clamp(ControllerDeadzone, 0, 0.95f)
            : PracticeInput.DefaultStickDeadzone;
        if (stick.Length() > deadzone)
        {
            _placement = PassingControls.PlacementFromStick(stick, deadzone, 2);
        }
    }

    private void SubmitHeldInput()
    {
        if (_heldInput == default && _pendingBall == default)
        {
            return;
        }

        BallActionKind pendingKind = _pendingBall.Kind;
        CommandReceipt receipt = _controller.Submit(_heldInput, _pendingBall);
        _pendingBall = default;
        _rejection = receipt.Rejection;
        _message = receipt.IsScheduled
            ? pendingKind == BallActionKind.None ? string.Empty : $"{pendingKind} submitted"
            : $"Input rejected ({receipt.Rejection})";
    }

    private void Apply(PassingCommand command)
    {
        switch (command)
        {
            case PassingCommand.SnapOrThrow:
                QueueSnapOrPass();
                break;
            case PassingCommand.Receiver1:
            case PassingCommand.Receiver2:
            case PassingCommand.Receiver3:
            case PassingCommand.Receiver4:
            case PassingCommand.Receiver5:
                SelectReceiverSlot(PassingControls.ReceiverSlot(command));
                break;
            case PassingCommand.PreviousReceiver:
                CycleReceiver(-1);
                break;
            case PassingCommand.NextReceiver:
                CycleReceiver(1);
                break;
            case PassingCommand.CycleStyle:
                _style = PassingOptionsParser.NextStyle(_style);
                _message = $"Style {PassingOptionsParser.Name(_style)}";
                break;
            case PassingCommand.PlacementLeft:
                AdjustPlacement(-PassingOptionsParser.PlacementStepMeters, 0);
                break;
            case PassingCommand.PlacementRight:
                AdjustPlacement(PassingOptionsParser.PlacementStepMeters, 0);
                break;
            case PassingCommand.PlacementUp:
                AdjustPlacement(0, PassingOptionsParser.PlacementStepMeters);
                break;
            case PassingCommand.PlacementDown:
                AdjustPlacement(0, -PassingOptionsParser.PlacementStepMeters);
                break;
            case PassingCommand.ResetPlacement:
                _placement = default;
                _message = "Placement reset";
                break;
            case PassingCommand.CycleRoute:
                CycleRoute();
                break;
            case PassingCommand.ToggleSnapStyle:
                ToggleSnapStyle();
                break;
            case PassingCommand.Reset:
                ResetDrill();
                _message = "Reset";
                break;
            case PassingCommand.Camera:
                _view.CycleCamera();
                break;
            case PassingCommand.Debug:
                _view.CycleDebug();
                break;
            case PassingCommand.Model:
                _view.ToggleModel();
                break;
            case PassingCommand.Pause:
                _driver.TogglePause();
                _view.SetPaused(_driver.Paused);
                break;
            case PassingCommand.Step:
                StepWhilePaused();
                break;
            default:
                break;
        }
    }

    private void QueueSnapOrPass()
    {
        if (_pendingBall != default)
        {
            return;
        }

        if (_current.Passing is not { } passing)
        {
            _message = "Passing authority did not publish a ball.";
            return;
        }

        switch (passing.Ball.Phase)
        {
            case BallPhase.Ready:
                _pendingBall = BallIntent.Snap;
                _message = "Snap queued";
                break;
            case BallPhase.Possessed:
            case BallPhase.Preparing:
                if (passing.Ball.Owner != PracticeDrill.Player)
                {
                    _message = "Only the quarterback may throw in this drill.";
                    return;
                }

                _pendingBall = new BallIntent(BallActionKind.Pass, _selectedReceiver, _style, _placement);
                _message = $"Pass queued to P{_selectedReceiver.Value}";
                break;
            default:
                _message = $"Cannot snap or throw during {passing.Ball.Phase}. R resets.";
                break;
        }
    }

    private void StepWhilePaused()
    {
        _heldInput = ReadMovement();
        if (_driver.StepWhilePaused(SubmitHeldInput) is { } step)
        {
            Commit(step);
        }
    }

    private void SelectReceiverSlot(int slot)
    {
        if (slot <= 0)
        {
            return;
        }

        SelectReceiver(PassingControls.ReceiverAtSlot(slot));
    }

    private void SelectReceiver(PlayerId receiver)
    {
        IReadOnlyList<PlayerId> receivers = PassingControls.Receivers(_setup.Options.PlayerCount);
        if (!receivers.Contains(receiver))
        {
            _message = $"Receiver P{receiver.Value} is outside this drill.";
            return;
        }

        _selectedReceiver = receiver;
        _view?.SelectReceiver(receiver);
        _message = $"Receiver P{receiver.Value}";
    }

    private PlayerId CycleReceiver(int direction)
    {
        IReadOnlyList<PlayerId> receivers = PassingControls.Receivers(_setup.Options.PlayerCount);
        if (receivers.Count == 0)
        {
            return _selectedReceiver;
        }

        int index = 0;
        for (int candidate = 0; candidate < receivers.Count; candidate++)
        {
            if (receivers[candidate] == _selectedReceiver)
            {
                index = candidate;
                break;
            }
        }

        index = (index + direction + receivers.Count) % receivers.Count;
        _selectedReceiver = receivers[index];
        _view?.SelectReceiver(_selectedReceiver);
        _message = $"Receiver P{_selectedReceiver.Value}";
        return _selectedReceiver;
    }

    private void AdjustPlacement(float x, float y)
    {
        _placement = PassingControls.AdjustPlacement(_placement, x, y);
        _message = FormattableString.Invariant($"Placement ({_placement.X:+0.0;-0.0;0.0}, {_placement.Y:+0.0;-0.0;0.0}) m");
    }

    private void CycleRoute()
    {
        _setup = _setup with
        {
            Options = _setup.Options with { PrimaryRoute = PassingOptionsParser.NextRoute(_setup.Options.PrimaryRoute) }
        };
        ResetDrill();
        _message = $"Primary route {PassingOptionsParser.Name(_setup.Options.PrimaryRoute)}";
    }

    private void ToggleSnapStyle()
    {
        _setup = _setup with { Options = _setup.Options with { Snap = PassingOptionsParser.Toggle(_setup.Options.Snap) } };
        ResetDrill();
        _message = $"Snap style {PassingOptionsParser.Name(_setup.Options.Snap)}";
    }

    private PlayerId ClampReceiver(PlayerId receiver)
    {
        IReadOnlyList<PlayerId> receivers = PassingControls.Receivers(_setup.Options.PlayerCount);
        return receivers.Count == 0 ? receiver : receivers.Contains(receiver) ? receiver : receivers[0];
    }

    private void RunChecks()
    {
        try
        {
            PassingChecks.Run(this, _view, _setup, _requireRig, _requireM2);
            GD.Print($"OPENGRIDIRON_PASSING_CHECK_OK m2_rigs={_view.M2RigCount} m1_rigs={_view.M1RigCount} " +
                $"ball_asset={_view.HasBallAsset}");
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

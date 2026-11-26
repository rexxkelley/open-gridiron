// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Content;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

public partial class Practice : Node3D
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

    private ResolvedContentPack? _pack;
    private MatchRunner? _authority;
    private PracticeDriver _driver = null!;
    private PracticeController _controller = null!;
    private PracticeView _view = null!;
    private Action _submitInput = null!;
    private Action<StepResult> _onCommit = null!;
    private MoveIntent _heldInput;
    private MoveIntent _appliedMovement;
    private MatchSnapshot _previous = null!;
    private MatchSnapshot _current = null!;
    private PracticeMotion _motion;
    private PlayerPhysicalProperties _physical = null!;
    private bool _locomotion;
    private bool _requireRig;
    private int _profile;
    private CommandRejection _lastRejection = CommandRejection.None;
    private IMatchHost Host => _driver.Host;

    public override void _Ready()
    {
        SetProcess(false);
        string[] args = OS.GetCmdlineUserArgs();
        if (args.Contains("--smoke-exit", StringComparer.Ordinal))
        {
            CallDeferred(nameof(LaunchBootstrapSmoke));
            return;
        }

        if (args.Length == 0 || args.Contains("--play", StringComparer.Ordinal) ||
            args.Contains("--play-check", StringComparer.Ordinal))
        {
            if (args.Contains("--content", StringComparer.Ordinal))
            {
                GD.PushError("Play mode does not use --content; it loads the versioned content/base/plays fixtures.");
                GetTree().Quit(2);
                return;
            }

            AddChild(new PlayPractice());
            return;
        }

        if (args.Contains("--contact", StringComparer.Ordinal) ||
            args.Contains("--contact-check", StringComparer.Ordinal))
        {
            if (args.Contains("--content", StringComparer.Ordinal))
            {
                GD.PushError("Contact mode does not use --content; launch it without an authored movement pack.");
                GetTree().Quit(2);
                return;
            }

            AddChild(new ContactPractice());
            return;
        }

        if (args.Contains("--passing", StringComparer.Ordinal) ||
            args.Contains("--passing-check", StringComparer.Ordinal))
        {
            if (args.Contains("--content", StringComparer.Ordinal))
            {
                GD.PushError("Passing mode does not use --content; launch it without an authored movement pack.");
                GetTree().Quit(2);
                return;
            }

            AddChild(new PassingPractice());
            return;
        }

        if (!TryLoadContent(args))
        {
            GetTree().Quit(2);
            return;
        }

        _locomotion = !args.Contains("--practice-check", StringComparer.Ordinal);
        _requireRig = args.Contains("--require-rig", StringComparer.Ordinal);
        _profile = _pack is null ? 1 : 0;
        try
        {
            ResetDrill();
        }
        catch (ArgumentException error)
        {
            GD.PushError($"Could not initialize practice: {error.Message}");
            GetTree().Quit(2);
            return;
        }

        AddChild(PracticeField.Create(Host.Configuration.Field, Host.Configuration.PracticeRunoffMeters));
        _view = new PracticeView(this, _current, Host.Configuration, _locomotion, HomeUniform, AwayUniform);
        _submitInput = SubmitHeldInput;
        _onCommit = Commit;
        RefreshMotion(snap: true);
        Present();

        if (!_locomotion || args.Contains("--m1-check", StringComparer.Ordinal))
        {
            CallDeferred(nameof(RunChecks));
            return;
        }

        SetProcess(true);
    }

    public override void _ExitTree() => _authority?.Dispose();

    public override void _Process(double delta)
    {
        _heldInput = ReadMovement();
        _driver.AdvanceFrame(delta, _submitInput, _onCommit);
        Present(delta);
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!IsProcessing() || !@event.IsPressed() || @event.IsEcho())
        {
            return;
        }

        switch (@event)
        {
            case InputEventKey { PhysicalKeycode: Key.P }:
            case InputEventJoypadButton { ButtonIndex: JoyButton.Start }:
                _driver.TogglePause();
                _previous = _current;
                _view.SetPaused(_driver.Paused);
                break;
            case InputEventKey { PhysicalKeycode: Key.Period }:
            case InputEventJoypadButton { ButtonIndex: JoyButton.RightShoulder }:
                _heldInput = ReadMovement();
                if (_driver.StepWhilePaused(_submitInput) is { } step)
                {
                    Commit(step);
                }

                break;
            case InputEventKey { PhysicalKeycode: Key.R }:
            case InputEventJoypadButton { ButtonIndex: JoyButton.Back }:
                ResetDrill();
                break;
            case InputEventKey { PhysicalKeycode: Key.C }:
            case InputEventJoypadButton { ButtonIndex: JoyButton.X }:
                _view.ToggleCamera();
                break;
            case InputEventKey { PhysicalKeycode: Key.V }:
                _view.ToggleVectors();
                break;
            case InputEventKey { PhysicalKeycode: Key.B }:
                _view.ToggleModel();
                break;
            case InputEventKey { PhysicalKeycode: >= Key.Key1 and <= Key.Key5 } key when _locomotion:
                ChangeProfile(1 + (int)(key.PhysicalKeycode - Key.Key1));
                break;
            case InputEventKey { PhysicalKeycode: Key.Key0 } when _locomotion && _pack is not null:
                ChangeProfile(0);
                break;
            case InputEventJoypadButton { ButtonIndex: JoyButton.Y } when _locomotion:
                ChangeProfile(_profile == 5 ? (_pack is null ? 1 : 0) : _profile + 1);
                break;
            default:
                return;
        }

        GetViewport().SetInputAsHandled();
        Present();
    }

    private void LaunchBootstrapSmoke()
    {
        Error error = GetTree().ChangeSceneToFile("res://scenes/BootstrapSmoke.tscn");
        if (error != Error.Ok)
        {
            GD.PushError($"Could not open bootstrap smoke scene ({error}).");
            GetTree().Quit(1);
        }
    }

    private bool TryLoadContent(string[] args)
    {
        int index = Array.IndexOf(args, "--content");
        if (index < 0)
        {
            return true;
        }

        if (index + 1 == args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal) ||
            Array.LastIndexOf(args, "--content") != index)
        {
            GD.PushError("--content requires one pack directory.");
            return false;
        }

        ContentLoadResult result = ContentPackLoader.Load(args[index + 1]);
        if (result.Pack is not { } pack)
        {
            GD.PushError(string.Join(System.Environment.NewLine, result.Diagnostics));
            return false;
        }

        if (pack.RulesId != MatchRunner.RulesId || pack.Teams.Count != 2 || pack.Players.Count > PracticeDrill.PlayerCount ||
            !pack.Players.Any(player => player.Pose.PlayerId == PracticeDrill.Player))
        {
            GD.PushError("Practice content must use the current drill rules, two teams and 1 to 22 players including player 1.");
            return false;
        }

        _pack = pack;
        return true;
    }

    private void ResetDrill()
    {
        var runner = _locomotion ? PracticeDrill.CreateLocomotion(_pack, _profile) : PracticeDrill.Create(_pack);
        _authority?.Dispose();
        _authority = runner;
        _driver = new PracticeDriver(runner);
        _controller = new PracticeController(Host);
        _lastRejection = CommandRejection.None;
        _heldInput = default;
        _appliedMovement = default;
        _previous = _current = Host.Snapshot;
        _physical = _locomotion
            ? PracticeDrill.PhysicalProfile(_pack, _profile)
            : LocomotionProfiles.WideReceiver;
        RefreshMotion(snap: true);
    }

    private void Commit(StepResult result)
    {
        _previous = _current;
        _current = result.Snapshot;
        _appliedMovement = result.AppliedCommands.Count != 0 && result.AppliedCommands[0].PlayerId == PracticeDrill.Player
            ? result.AppliedCommands[0].Intent
            : default;
        RefreshMotion(snap: false);
    }

    private void RefreshMotion(bool snap)
    {
        _motion = PracticeMotion.From(_previous.Players[0], _current.Players[0], Host.Configuration.StepSeconds, _physical);
        if (snap)
        {
            _view?.SetAthleteHeight(_physical.HeightMeters);
        }

        _view?.UpdateMotion(_motion, _driver.Paused, snap);
    }

    private MoveIntent ReadMovement()
    {
        float deadzone = float.IsFinite(ControllerDeadzone)
            ? Mathf.Clamp(ControllerDeadzone, 0, 0.95f)
            : PracticeInput.DefaultStickDeadzone;
        return PracticeInput.Read(_view.CameraBasis, _locomotion, deadzone);
    }

    private void SubmitHeldInput()
    {
        if (_heldInput != default)
        {
            _lastRejection = _controller.Submit(_heldInput).Rejection;
        }
    }

    private void Present(double delta = 0)
    {
        string profile = _locomotion ? PracticeDrill.ProfileName(_profile) : "M0 parity practice";
        _view.Present(_previous, _current, _driver.PoseAlpha, _motion, _physical, profile, _driver.Paused,
            _appliedMovement, _lastRejection);
        _view.TrackCamera(delta, CameraDistanceMeters, CameraPitchDegrees, _driver.Paused);
    }

    private void ChangeProfile(int profile)
    {
        _profile = profile;
        ResetDrill();
    }

    private void RunChecks()
    {
        try
        {
            CheckControls();
            if (_locomotion)
            {
                if (_requireRig && !_view.HasRig)
                {
                    throw new InvalidOperationException("The M1 player rig is missing or has no skeleton or required locomotion clips.");
                }

                PracticeChecks.RunLocomotion(_view, _physical, () => PracticeDrill.CreateLocomotion(_pack, _profile));
                GD.Print($"OPENGRIDIRON_M1_CHECK_OK rig_available={_view.HasRig}");
            }
            else
            {
                PracticeChecks.Run(this, _view.Players, snapshot => _view.ApplyPoses(snapshot, snapshot, 1),
                    () => PracticeDrill.Create(_pack));
                GD.Print("OPENGRIDIRON_PRACTICE_CHECK_OK");
            }
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private void CheckControls()
    {
        MatchSnapshot initial = Host.Snapshot;
        SetProcess(true);
        SendKey(Key.P);
        SendKey(Key.Period);
        if (!_driver.Paused || Host.Snapshot.Tick.Value != 1)
        {
            throw new InvalidOperationException("Pause and single-step key bindings failed.");
        }

        SendKey(Key.P);
        if (_driver.Paused)
        {
            throw new InvalidOperationException("Resume key binding failed.");
        }

        SendKey(Key.R);
        if (_driver.Paused || Host.Snapshot.Tick != initial.Tick || !Host.Snapshot.Players.SequenceEqual(initial.Players))
        {
            throw new InvalidOperationException("Reset key binding did not restore the initial roster and tick.");
        }

        if (_locomotion)
        {
            int initialProfile = _profile;
            for (int profile = 1; profile <= 5; profile++)
            {
                SendKey(Key.Key1 + (profile - 1));
                if (_profile != profile || Host.Snapshot.Tick != initial.Tick || !Host.Snapshot.Players.SequenceEqual(initial.Players))
                {
                    throw new InvalidOperationException("Profile selection must reset the authority and preserve spawn poses.");
                }
            }

            ChangeProfile(initialProfile);
        }

        SetProcess(false);
    }

    private void SendKey(Key key)
    {
        using var input = new InputEventKey { PhysicalKeycode = key, Pressed = true };
        _UnhandledInput(input);
    }
}

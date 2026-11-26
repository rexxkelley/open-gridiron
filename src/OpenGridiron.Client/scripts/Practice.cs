// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Content;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

public partial class Practice : Node3D
{
    private ResolvedContentPack? _pack;
    private MatchRunner? _authority;
    private PracticeDriver _driver = null!;
    private PracticeController _controller = null!;
    private readonly Dictionary<PlayerId, Node3D> _players = [];
    private Label _status = null!;
    private Action _submitInput = null!;
    private MoveIntent _heldInput;
    private MatchSnapshot? _shown;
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

        if (!TryLoadContent(args))
        {
            GetTree().Quit(2);
            return;
        }

        ResetDrill();
        AddChild(PracticeField.Create(Host.Configuration.Field));
        BuildPresentation();
        _submitInput = SubmitHeldInput;
        Present();

        if (args.Contains("--practice-check", StringComparer.Ordinal))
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
        _driver.AdvanceFrame(delta, _submitInput);
        if (!ReferenceEquals(_shown, Host.Snapshot))
        {
            Present();
        }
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
                break;
            case InputEventKey { PhysicalKeycode: Key.Period }:
            case InputEventJoypadButton { ButtonIndex: JoyButton.RightShoulder }:
                _heldInput = ReadMovement();
                _driver.StepWhilePaused(_submitInput);
                break;
            case InputEventKey { PhysicalKeycode: Key.R }:
            case InputEventJoypadButton { ButtonIndex: JoyButton.Back }:
                ResetDrill();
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

        if (pack.RulesId != MatchRunner.RulesId || pack.Teams.Count != 2 || pack.Players.Count > PracticeDrill.PlayerCount)
        {
            GD.PushError("Practice content must use the current drill rules, two teams and up to 22 players.");
            return false;
        }

        _pack = pack;
        return true;
    }

    private void ResetDrill()
    {
        var runner = PracticeDrill.Create(_pack);
        _authority?.Dispose();
        _authority = runner;
        _driver = new PracticeDriver(runner);
        _controller = new PracticeController(Host);
        _lastRejection = CommandRejection.None;
    }

    private static MoveIntent ReadMovement()
    {
        var direction = new Vector2(
            Axis(Key.D, Key.Right) - Axis(Key.A, Key.Left),
            Axis(Key.W, Key.Up) - Axis(Key.S, Key.Down));
        bool sprint = Input.IsPhysicalKeyPressed(Key.Shift);
        var devices = Input.GetConnectedJoypads();
        if (devices.Count > 0)
        {
            int pad = devices[0];
            var stick = new Vector2(Input.GetJoyAxis(pad, JoyAxis.LeftX), -Input.GetJoyAxis(pad, JoyAxis.LeftY));
            if (stick.LengthSquared() > 0.2f * 0.2f)
            {
                direction += stick;
            }

            sprint |= Input.IsJoyButtonPressed(pad, JoyButton.LeftShoulder);
        }

        direction = direction.LimitLength();
        return new MoveIntent(direction.X, direction.Y, sprint);
    }

    private static int Axis(Key key, Key arrow) =>
        Input.IsPhysicalKeyPressed(key) || Input.IsPhysicalKeyPressed(arrow) ? 1 : 0;

    private void SubmitHeldInput()
    {
        if (_heldInput != default)
        {
            _lastRejection = _controller.Submit(_heldInput).Rejection;
        }
    }

    private void BuildPresentation()
    {
        var camera = new Camera3D
        {
            Name = "FieldCamera",
            Projection = Camera3D.ProjectionType.Orthogonal,
            KeepAspect = Camera3D.KeepAspectEnum.Width,
            Size = (float)(Host.Configuration.Field.EndLineXMeters * 2 + 12),
            Position = new Vector3(0, 66, 52),
            Current = true
        };
        AddChild(camera);
        camera.LookAt(Vector3.Zero, Vector3.Up);

        var home = new CapsuleMesh
        {
            Radius = 0.36f,
            Height = 1.85f,
            Material = PracticeField.Material(PracticeField.HomeColor)
        };
        var away = (CapsuleMesh)home.Duplicate();
        away.Material = PracticeField.Material(PracticeField.AwayColor);
        var front = new BoxMesh
        {
            Size = new Vector3(0.22f, 0.15f, 0.24f),
            Material = PracticeField.Material(Colors.White)
        };

        foreach (PlayerSnapshot pose in Host.Snapshot.Players)
        {
            var root = new Node3D { Name = $"Player{pose.PlayerId.Value}" };
            AddChild(root);
            _players.Add(pose.PlayerId, root);
            root.AddChild(new MeshInstance3D
            {
                Mesh = pose.TeamId.Value == 1 ? home : away,
                Position = new Vector3(0, 0.925f, 0)
            });
            root.AddChild(new MeshInstance3D { Mesh = front, Position = new Vector3(0, 1.35f, 0.36f) });
            bool controlled = pose.PlayerId == PracticeDrill.Player;
            root.AddChild(new Label3D
            {
                Text = controlled ? $"▶ {pose.PlayerId.Value}" : $"{pose.PlayerId.Value}",
                Position = new Vector3(0, 2.16f, 0),
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                PixelSize = 0.028f,
                FontSize = 42,
                OutlineSize = 9,
                Modulate = controlled ? new Color("#fff396") : Colors.White
            });
        }

        var hud = new CanvasLayer { Name = "Hud" };
        AddChild(hud);
        _status = new Label { Name = "Status", Position = new Vector2(26, 22) };
        _status.AddThemeFontSizeOverride("font_size", 24);
        hud.AddChild(_status);
        var help = new Label
        {
            OffsetLeft = 26,
            OffsetBottom = -22,
            OffsetTop = -76,
            AnchorTop = 1,
            AnchorBottom = 1,
            Text = "WASD / Arrows  Move     Shift  Sprint intent     P  Pause     .  Step     R  Reset\n" +
                "Left stick  Move     LB  Sprint intent     Start  Pause     RB  Step     Back  Reset"
        };
        hud.AddChild(help);
    }

    private void Present()
    {
        MatchSnapshot snapshot = Host.Snapshot;
        ApplyPoses(snapshot);
        string admission = _lastRejection == CommandRejection.None ? "" : $"  •  Input rejected ({_lastRejection})";
        _status.Text = $"Practice  /  {(_driver.Paused ? "Paused" : "Running")}\n" +
            $"Tick {snapshot.Tick.Value}  •  {snapshot.Players.Count} players  •  Control #1{admission}";
        _shown = snapshot;
    }

    private void ApplyPoses(MatchSnapshot snapshot)
    {
        foreach (PlayerSnapshot pose in snapshot.Players)
        {
            Node3D player = _players[pose.PlayerId];
            player.Position = PracticeField.Point(pose.PositionMeters);
            player.Rotation = new Vector3(0, (float)FieldCoordinates.ToGodotModelYawRadians(pose.HeadingRadians), 0);
        }
    }

    private void RunChecks()
    {
        try
        {
            CheckControls();
            PracticeChecks.Run(this, _players, ApplyPoses, () => PracticeDrill.Create(_pack));
            GD.Print("OPENGRIDIRON_PRACTICE_CHECK_OK");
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
        SetProcess(false);
        if (_driver.Paused || Host.Snapshot.Tick != initial.Tick || !Host.Snapshot.Players.SequenceEqual(initial.Players))
        {
            throw new InvalidOperationException("Reset key binding did not restore the initial roster and tick.");
        }
    }

    private void SendKey(Key key)
    {
        using var input = new InputEventKey { PhysicalKeycode = key, Pressed = true };
        _UnhandledInput(input);
    }
}

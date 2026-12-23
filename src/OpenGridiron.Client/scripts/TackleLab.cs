// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using FieldDirection = System.Numerics.Vector2;
using FieldPosition = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Tackle evaluation scene (<c>-- --tackle-lab</c>). Plays committed facts, scripted (<see cref="TackleScenario"/>) or
/// recorded from a real 11v11 play, through the same <see cref="ContactView"/> gameplay uses; nothing here poses a
/// player. Interactive by default. <c>--tackle-capture DIR</c> renders synchronized contact sheets and prints motion
/// metrics instead (<c>--scenario name,name|all</c>, <c>--cams side,front,rear,orbit,broadcast</c>, <c>--times ms,ms</c>,
/// <c>--real-plays N</c> for real plays, <c>--no-images</c> for metrics alone). <c>--overlay</c> draws the solver over
/// either; see <see cref="TackleOverlay"/>.
/// </summary>
internal sealed partial class TackleLab : Node3D
{
    private static readonly string[] CameraNames = ["side", "front", "rear", "orbit", "broadcast"];
    private static readonly int[] DefaultTimes =
        [-200, -100, -33, 17, 50, 83, 117, 150, 200, 250, 317, 400, 500, 650, 850, 1100, 1700, 2300];
    private const float GetUpDelaySeconds = 1.15f;

    private Node3D? _stage;
    private ContactView _view = null!;
    private TackleLabTape _tape = null!;
    private TackleScenario _scenario = TackleScenario.Library[0];
    private readonly Dictionary<PlayerId, PracticeMotion> _motions = [];
    private MatchSnapshot _previous = null!;
    private MatchSnapshot _current = null!;
    private int _step;
    private double _pending;
    private double _elapsed;
    private bool _paused;
    private double _speed = 1;
    private bool _released;
    private readonly HashSet<PlayerId> _risen = [];
    private readonly Dictionary<PlayerId, (FieldPosition Offset, double Heading, FieldDirection Step, double At)> _anchors = [];
    private Camera3D? _camera;
    private int _cameraIndex;
    private float _orbit = 0.7f;
    private Vector3 _focus;
    private Label? _status;
    private TackleLabMetrics? _metrics;

    internal ContactView View => _view;

    public override void _Ready()
    {
        var environment = new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color,
                BackgroundColor = new Color("#27323d"),
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color("#cedff0"),
                AmbientLightEnergy = 0.7f
            }
        };
        AddChild(environment);
        AddChild(new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-52, -32, 0),
            LightEnergy = 1.25f,
            ShadowEnabled = true,
            DirectionalShadowMaxDistance = 40
        });

        string[] args = OS.GetCmdlineUserArgs();
        _overlay = ParseOverlay(Option(args, "--overlay"));
        if (args.Contains("--motion-perf", StringComparer.Ordinal))
        {
            SetProcess(false);
            _ = Perf(args);
            return;
        }

        if (Option(args, "--motion-capture") is { } motionDirectory)
        {
            SetProcess(false);
            CaptureMotion(args, motionDirectory);
            return;
        }

        if (Option(args, "--tackle-capture") is { } directory)
        {
            SetProcess(false);
            Capture(args, directory);
            return;
        }

        if (Option(args, "--scenario") is { } name &&
            TackleScenario.Library.FirstOrDefault(entry => entry.Name == name) is { } chosen)
        {
            _scenario = chosen;
        }

        AddField();
        _camera = new Camera3D { Current = true, Fov = 38, Far = 400 };
        AddChild(_camera);
        BuildPanel();
        Load(TackleLabTape.Script(_scenario));
    }

    public override void _ExitTree() => Engine.TimeScale = 1;

    private static string? Option(string[] args, string name)
    {
        int at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    private void AddField()
    {
        using var reference = ContactDrill.Create(new ContactOptions());
        AddChild(PracticeField.Create(reference.Configuration.Field, reference.Configuration.PracticeRunoffMeters,
            practicePresentation: true));
    }

    /// <summary>Rebuilds the actors for a tape and rewinds it. The same tape always presents the same way.</summary>
    internal void Load(TackleLabTape tape)
    {
        if (_stage is not null)
        {
            RemoveChild(_stage);
            _stage.Free();
        }

        _tape = tape;
        _stage = new Node3D { Name = "Stage" };
        AddChild(_stage);
        _previous = _current = tape.Initial;
        _step = 0;
        // A tape that opens before the snap holds the stances long enough to see them.
        double lead = tape.Initial.Tick.Value == 0 && tape.Scenario is null ? _stanceSeconds : 0;
        _pending = -lead * tape.Configuration.TickRateHz;
        _elapsed = -lead;
        _released = false;
        _risen.Clear();
        _anchors.Clear();
        _motions.Clear();
        _view = new ContactView(_stage, tape.Initial, tape.Configuration,
            new ContactOptions(ContactDrillKind.CarrierContact), ContactDebug.Off, [], new Color("#1f5f8b"),
            new Color("#b23a2a"), tape.Profiles, manageHud: false);
        if (tape.Called is { } play)
        {
            _view.SetPlay(play);
            _view.Actors[PlayDrill.QuarterbackId].LeftHanded = _asked.Lefty;
            _view.Reset(tape.Initial, new ContactOptions(ContactDrillKind.CarrierContact), []);
        }

        _view.Kick = tape.Kicks?[0];
        _view.SelectDriven(null);
        if (tape.Scenario is { } scenario)
        {
            _view.Actors[tape.Carrier].Strength = scenario.CarrierStrength;
            _view.Actors[tape.Tackler].Strength = scenario.DefenderStrength;
            if (scenario.Family is not null || scenario.Height is not null)
            {
                _view.TackleChoice = facts => TackleSelection.Plan(facts) is var plan && scenario.Family is { } family
                    ? plan with { Family = family, Height = scenario.Height ?? TackleSelection.HeightOf(facts, family) }
                    : plan with { Height = scenario.Height ?? plan.Height };
            }
        }

        foreach (ContactActor actor in _view.Actors.Values)
        {
            actor.ShowIdentity(false);
        }

        _view.UpdateMotion(Motions(tape.Initial, tape.Initial), paused: false, snap: true);
        if (lead > 0)
        {
            _view.SettleStances();
        }

        _focus = FocusPoint();
        if (_camera is not null)
        {
            _camera.Current = true;
        }
    }

    private Dictionary<PlayerId, PracticeMotion> Motions(MatchSnapshot from, MatchSnapshot to)
    {
        for (int i = 0; i < to.Players.Count; i++)
        {
            PlayerId id = to.Players[i].PlayerId;
            _motions[id] = PracticeMotion.From(from.Players[i], to.Players[i], _tape.Configuration.StepSeconds,
                _tape.Physical[id]);
        }

        return _motions;
    }

    /// <summary>Tape time in seconds relative to the tackle attempt.</summary>
    internal double RelativeSeconds => _elapsed - (_tape.AttemptStep + 1) * _tape.Configuration.StepSeconds;

    private bool Finished => _step >= _tape.Steps.Count;
    internal int StepsPlayed => _step;

    /// <summary>One frame for a run that only wants to know what is played, without waiting for the engine to draw it.</summary>
    internal void AdvanceUndrawn()
    {
        Advance(1.0 / 60);
        foreach (ContactActor actor in _view.Actors.Values)
        {
            actor.AdvanceClipsUndrawn(1.0 / 60);
        }
    }

    internal void Advance(double seconds)
    {
        _elapsed += seconds;
        _pending += seconds * _tape.Configuration.TickRateHz;
        while (_pending >= 1 - 1e-6 && !Finished)
        {
            _pending = Math.Max(0, _pending - 1);
            StepResult step = _tape.Steps[_step++];
            _previous = _current;
            _current = Anchored(step.Snapshot);
            _view.Kick = _tape.Kicks?[_step];
            Dictionary<PlayerId, PracticeMotion> motions = Motions(_previous, _current);
            if (!_released)
            {
                _view.Commit(step.Snapshot == _current ? step : new StepResult(_current, step.Events, []), _previous,
                    motions, null);
            }
            else
            {
                _view.UpdateMotion(motions, paused: false, snap: false);
            }

            if (_tape.Scenario is { } scenario)
            {
                _view.Actors[_tape.Carrier].BallInLeftArm = scenario.LeftArm;
            }
        }

        // The same hand-over exhibition play makes at the whistle, then the staggered rise.
        if (_tape.DownStep >= 0 && _step > _tape.DownStep + 1)
        {
            if (!_released)
            {
                _released = true;
                _view.ReleaseContactForAfterPlay();
            }

            double sinceDown = _elapsed - (_tape.DownStep + 1) * _tape.Configuration.StepSeconds;
            foreach ((PlayerId id, ContactActor actor) in _view.Actors)
            {
                double at = GetUpDelaySeconds + (id == _tape.Carrier ? 0.33 : 0.08 * (id.Value % 4));
                if (sinceDown >= at && actor.OnGround && _risen.Add(id))
                {
                    (Vector3 offset, Vector3 head) = actor.RestingBody();
                    FieldPosition field = FieldCoordinates.FromGodot(new FieldPosition(offset.X, offset.Y, offset.Z));
                    FieldPosition along = FieldCoordinates.FromGodot(new FieldPosition(head.X, head.Y, head.Z));
                    PlayerSnapshot pose = _current.Players.First(player => player.PlayerId == id);
                    FieldPosition at0 = Spot(id) + field;
                    FieldDirection step = default;
                    foreach ((PlayerId other, var anchor) in _anchors)
                    {
                        FieldPosition there = Spot(other) + anchor.Offset;
                        step += AfterPlayChoreography.StepClear(new FieldDirection(at0.X, at0.Y),
                            new FieldDirection(there.X, there.Y) + anchor.Step);
                    }

                    _anchors[id] = (field with { Z = 0 }, along.X * along.X + along.Y * along.Y > 0.04f
                        ? Math.Atan2(along.Y, along.X)
                        : pose.HeadingRadians, step, _elapsed);
                    _current = _previous = Anchored(_current);
                    _view.ApplyPoses(_previous, _current, 1);
                    _view.BeginGetUp(id, AfterPlayChoreography.GetUpPlaybackScale);
                }
            }
        }

        if (_step == 0 && _pending < 0)
        {
            // As a game does while everybody waits for the snap.
            _view.SettleStances();
        }

        // The game's kick view draws each tick as it is, not on the way to it.
        float alpha = Finished || _tape.Kicks is not null ? 1f : (float)Math.Clamp(_pending, 0, 1);
        _view.Present(_previous, _current, alpha, _motions, paused: false, null, null, null, CommandRejection.None,
            string.Empty, default, showMatchup: false);
        _view.TrackCamera(seconds, 11.5f, 39f, paused: false);
        _focus = _focus.Lerp(FocusPoint(), 1f - Mathf.Exp(-9f * (float)seconds));
        DrawOverlay();
    }

    private MatchSnapshot Anchored(MatchSnapshot snapshot)
    {
        if (_anchors.Count == 0)
        {
            return snapshot;
        }

        PlayerSnapshot[] players = [.. snapshot.Players.Select(player =>
            _anchors.TryGetValue(player.PlayerId, out var anchor)
                ? new PlayerSnapshot(player.EntityId, player.PlayerId, player.TeamId,
                    Spot(player.PlayerId) + anchor.Offset + new FieldPosition(anchor.Step * Mathf.SmoothStep(0f, 1f,
                        Mathf.Clamp((float)(_elapsed - anchor.At) / AfterPlayChoreography.GetUpSeconds, 0f, 1f)), 0),
                    FieldPosition.Zero, FieldCoordinates.NormalizeHeadingRadians(anchor.Heading))
                : player)];
        return new MatchSnapshot(snapshot.MatchId, snapshot.Tick, players, snapshot.Passing, snapshot.Contact,
            snapshot.Intelligence);
    }

    private FieldPosition Spot(PlayerId player) =>
        _tape.Steps[^1].Snapshot.Players.First(p => p.PlayerId == player).PositionMeters;

    private Vector3 FocusPoint()
    {
        ContactActor carrier = _view.Actors[_tape.Carrier];
        ContactActor tackler = _view.Actors[_tape.Tackler];
        Vector3 a = carrier.Root.GlobalPosition + carrier.RestingBody().Offset;
        Vector3 b = tackler.Root.GlobalPosition + tackler.RestingBody().Offset;
        return a.Lerp(b, !_follow && a.DistanceTo(b) < 4f ? 0.45f : 0f) with { Y = 0 };
    }

    private void Aim(Camera3D camera, string name)
    {
        // Views are named from the carrier's direction of travel, +X on the field.
        if (name == "broadcast")
        {
            camera.GlobalTransform = _view.Camera.GlobalTransform;
            camera.Fov = _view.Camera.Fov;
            return;
        }

        Vector3 eye = name switch
        {
            "side" => new Vector3(0.3f, 0.95f, 5.4f),
            "front" => new Vector3(5.2f, 1.2f, 1.1f),
            "rear" => new Vector3(-5.2f, 1.3f, -1.2f),
            "pocket" => new Vector3(-8.6f, 3.6f, 0f),
            "high" => new Vector3(-0.6f, 7.4f, 5.6f),
            _ => new Vector3(Mathf.Cos(_orbit) * 5.2f, 1.9f, Mathf.Sin(_orbit) * 5.2f)
        };
        camera.Fov = 34;
        camera.LookAtFromPosition(_focus + eye, _focus + Vector3.Up * 0.78f, Vector3.Up);
    }

    private async void Capture(string[] args, string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
            AddField();
            if (Option(args, "--clips") is { } library)
            {
                await CaptureClips(library, directory, Option(args, "--names"), Option(args, "--span"));
                GetTree().Quit(0);
                return;
            }

            string[] cams = (Option(args, "--cams") ?? "side,front").Split(',');
            bool images = !args.Contains("--no-images", StringComparer.Ordinal);
            int[] times = Option(args, "--times") is { } list
                ? [.. list.Split(',').Select(value => int.Parse(value, CultureInfo.InvariantCulture))]
                : DefaultTimes;
            string wanted = Option(args, "--scenario") ?? "all";
            var tapes = new List<Func<TackleLabTape?>>();
            if (int.TryParse(Option(args, "--real-plays"), out int plays))
            {
                tapes.AddRange(PlayTapes(plays, int.TryParse(Option(args, "--seed"), out int seed) ? seed : 1000));
            }
            else
            {
                string[] names = wanted.Split(',');
                tapes.AddRange(TackleScenario.Library.Where(s => wanted == "all" || names.Contains(s.Name))
                    .Select(s => (Func<TackleLabTape?>)(() => TackleLabTape.Script(s))));
            }

            var size = new Vector2I(384, 324);
            var viewports = new List<(string Name, SubViewport View, Camera3D Camera, Label Label)>();
            foreach (string cam in images ? cams : [])
            {
                var viewport = new SubViewport
                {
                    Size = size,
                    World3D = GetViewport().World3D,
                    RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
                    Msaa3D = Viewport.Msaa.Msaa4X
                };
                AddChild(viewport);
                var camera = new Camera3D { Current = true, Far = 400 };
                viewport.AddChild(camera);
                var label = new Label { Position = new Vector2(6, 2) };
                label.AddThemeFontSizeOverride("font_size", 15);
                label.AddThemeColorOverride("font_outline_color", Colors.Black);
                label.AddThemeConstantOverride("outline_size", 5);
                viewport.AddChild(label);
                viewports.Add((cam, viewport, camera, label));
            }

            const double frame = 1.0 / 60;
            int captured = 0;
            foreach (Func<TackleLabTape?> make in tapes)
            {
                if (make() is not { } tape)
                {
                    continue;
                }

                Load(tape);
                _metrics = new TackleLabMetrics(_view, tape);
                var shots = viewports.ToDictionary(v => v.Name, _ => new List<Image>());
                int next = 0;
                double end = times[^1] / 1000.0;
                while (RelativeSeconds < end + 0.02 && !(Finished && RelativeSeconds > end))
                {
                    Advance(frame);
                    foreach ((string name, _, Camera3D camera, Label label) in viewports)
                    {
                        Aim(camera, name);
                        label.Text = FormattableString.Invariant(
                            $"{tape.Name}  {RelativeSeconds * 1000:F0} ms\nT {_view.Actors[tape.Tackler].PlayingClip}  C {_view.Actors[tape.Carrier].PlayingClip}");
                        if (_overlay.HasFlag(TackleOverlay.Readout))
                        {
                            label.Text = $"{tape.Name}  {RelativeSeconds * 1000:F0} ms\n{Readout()}";
                            label.AddThemeFontSizeOverride("font_size", 9);
                        }
                    }

                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    _metrics.Sample((float)frame, RelativeSeconds,
                        _current.Passing?.Ball is { Phase: BallPhase.Possessed } ball && ball.Owner == tape.Carrier);
                    if (next < times.Length && RelativeSeconds * 1000 >= times[next] - 8)
                    {
                        foreach ((string name, SubViewport view, _, _) in viewports)
                        {
                            shots[name].Add(view.GetTexture().GetImage());
                        }

                        next++;
                    }

                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                }

                foreach ((string cam, List<Image> frames) in shots)
                {
                    if (frames.Count > 0)
                    {
                        SaveSheet(frames, Path.Combine(directory, $"{tape.Name}_{cam}.png"));
                    }
                }

                captured++;
                GD.Print("OPENGRIDIRON_TACKLE_LAB " + _metrics.Summary());
            }

            GD.Print($"OPENGRIDIRON_TACKLE_LAB_OK scenarios={captured} dir={directory}");
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static IEnumerable<Func<TackleLabTape?>> PlayTapes(int count, int seed)
    {
        string root = PlayOptionsParser.FindPlaysRoot();
        PlayDefinition[] offense = [.. Directory.GetFiles(root, "*.offense.json").Order(StringComparer.Ordinal)
            .Select(PlaybookLoader.LoadFile)];
        PlayDefinition[] defense = [.. Directory.GetFiles(root, "*.defense.json").Order(StringComparer.Ordinal)
            .Select(PlaybookLoader.LoadFile)];
        for (int i = 0, made = 0; made < count && i < count * 6; i++)
        {
            int number = seed + i;
            TackleLabTape? tape = TackleLabTape.Play(offense[number % offense.Length],
                defense[number * 7 % defense.Length], (ulong)number);
            if (tape is not null)
            {
                made++;
                yield return () => tape;
            }
        }
    }

    private static void SaveSheet(List<Image> frames, string path)
    {
        const int columns = 6;
        int width = frames[0].GetWidth();
        int height = frames[0].GetHeight();
        Image sheet = Image.CreateEmpty(columns * width, (frames.Count + columns - 1) / columns * height, false,
            Image.Format.Rgb8);
        for (int i = 0; i < frames.Count; i++)
        {
            frames[i].Convert(Image.Format.Rgb8);
            sheet.BlitRect(frames[i], new Rect2I(0, 0, width, height), new Vector2I(i % columns * width, i / columns * height));
        }

        sheet.SavePng(path);
    }

    public override void _Process(double delta)
    {
        if (_camera is null)
        {
            return;
        }

        // Engine.TimeScale already slows `delta` along with the animation players and skeleton modifiers.
        if (!_paused)
        {
            Advance(Math.Min(delta, 0.05));
            if (Finished && _elapsed > _tape.Steps.Count * _tape.Configuration.StepSeconds + 0.4)
            {
                Load(_tape);
            }
        }

        if (Input.IsKeyPressed(Key.Left) || Input.IsKeyPressed(Key.Right))
        {
            _orbit += (Input.IsKeyPressed(Key.Right) ? 1.4f : -1.4f) / 60f;
            _cameraIndex = 3;
        }

        Aim(_camera, CameraNames[_cameraIndex]);
        if (_status is not null)
        {
            _status.Text = FormattableString.Invariant(
                $"{_tape.Name}   {RelativeSeconds * 1000:F0} ms   {_speed * 100:F0}%{(_paused ? "  paused" : "")}   {CameraNames[_cameraIndex]}\ntackler {_view.Actors[_tape.Tackler].PlayingClip}   carrier {_view.Actors[_tape.Carrier].PlayingClip}");
            if (_overlay.HasFlag(TackleOverlay.Readout))
            {
                _status.Text += "\n" + Readout();
            }

            if (_overlay.HasFlag(TackleOverlay.Duels))
            {
                _status.Text += "\n" + DuelReadout();
            }
        }
    }

    private void SetPlayback(double speed, bool paused)
    {
        _speed = speed;
        _paused = paused;
        Engine.TimeScale = paused ? 0 : speed;
        _view.SetPaused(paused);
    }

    private async void StepFrame()
    {
        SetPlayback(_speed, paused: true);
        _view.SetPaused(false);
        Engine.TimeScale = 1;
        Advance(1.0 / 60);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        Engine.TimeScale = 0;
        _view.SetPaused(true);
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key || _camera is null)
        {
            return;
        }

        switch (key.Keycode)
        {
            case Key.Space: SetPlayback(_speed, !_paused); break;
            case Key.Period: StepFrame(); break;
            case Key.Key1: SetPlayback(1, false); break;
            case Key.Key2: SetPlayback(0.5, false); break;
            case Key.Key3: SetPlayback(0.25, false); break;
            case Key.R: Load(_tape); SetPlayback(_speed, false); break;
            case Key.C: _cameraIndex = (_cameraIndex + 1) % CameraNames.Length; break;
        }
    }

    private void BuildPanel()
    {
        var layer = new CanvasLayer();
        AddChild(layer);
        _status = new Label { Position = new Vector2(20, 14) };
        _status.AddThemeFontSizeOverride("font_size", 18);
        _status.AddThemeColorOverride("font_outline_color", Colors.Black);
        _status.AddThemeConstantOverride("outline_size", 6);
        layer.AddChild(_status);
        var scroll = new ScrollContainer
        {
            AnchorLeft = 1,
            AnchorRight = 1,
            AnchorBottom = 1,
            OffsetLeft = -330,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        layer.AddChild(scroll);
        var box = new VBoxContainer { CustomMinimumSize = new Vector2(310, 0) };
        scroll.AddChild(box);
        var scenarios = new OptionButton();
        foreach (TackleScenario entry in TackleScenario.Library)
        {
            scenarios.AddItem(entry.Name);
        }

        scenarios.Selected = Array.FindIndex(TackleScenario.Library, entry => entry.Name == _scenario.Name);
        scenarios.ItemSelected += index =>
        {
            _scenario = TackleScenario.Library[(int)index];
            box.QueueFree();
            layer.QueueFree();
            BuildPanel();
            Load(TackleLabTape.Script(_scenario));
        };
        box.AddChild(scenarios);

        void Number(string label, float value, float min, float max, float step, Func<TackleScenario, float, TackleScenario> set)
        {
            var row = new HBoxContainer();
            row.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(170, 0) });
            var spin = new SpinBox { MinValue = min, MaxValue = max, Step = step, Value = value };
            spin.ValueChanged += next =>
            {
                _scenario = set(_scenario, (float)next);
                Load(TackleLabTape.Script(_scenario));
            };
            row.AddChild(spin);
            box.AddChild(row);
        }

        TackleScenario s = _scenario;
        Number("Carrier speed m/s", s.CarrierSpeed, 0, 9.5f, 0.1f, (x, v) => x with { CarrierSpeed = v });
        Number("Defender speed m/s", s.DefenderSpeed, 0.5f, 9.8f, 0.1f, (x, v) => x with { DefenderSpeed = v });
        Number("Defender angle", s.BearingDegrees, -180, 180, 5, (x, v) => x with { BearingDegrees = v });
        Number("Carrier cut angle", s.CutDegrees, -90, 90, 5, (x, v) => x with { CutDegrees = v });
        Number("Contact distance m", s.Separation, 0.6f, 1.6f, 0.05f, (x, v) => x with { Separation = v });
        Number("Wrap ticks", s.WrapTicks, 0, 90, 1, (x, v) => x with { WrapTicks = (int)v });
        Number("Carrier height m", s.CarrierHeight, 1.65f, 2.05f, 0.01f, (x, v) => x with { CarrierHeight = v });
        Number("Defender height m", s.DefenderHeight, 1.65f, 2.05f, 0.01f, (x, v) => x with { DefenderHeight = v });
        Number("Carrier mass kg", s.CarrierMass, 70, 160, 1, (x, v) => x with { CarrierMass = v });
        Number("Defender mass kg", s.DefenderMass, 70, 160, 1, (x, v) => x with { DefenderMass = v });
        Number("Carrier strength", s.CarrierStrength, 0, 1, 0.05f, (x, v) => x with { CarrierStrength = v });
        Number("Defender strength", s.DefenderStrength, 0, 1, 0.05f, (x, v) => x with { DefenderStrength = v });
        Number("Carrier balance", s.CarrierBalance, 0.2f, 1, 0.05f, (x, v) => x with { CarrierBalance = v });
        Number("Extra defenders", s.Helpers.Count, 0, 3, 1, (x, v) => x with
        {
            Helpers = [.. new TackleLabHelper[] { new(-85, 0.2f), new(110, 0.3f), new(180, 0.4f) }.Take((int)v)]
        });
        Number("Seed", s.Seed, 1, 9999, 1, (x, v) => x with { Seed = (ulong)v });
        var result = new OptionButton();
        foreach (TackleLabResult value in Enum.GetValues<TackleLabResult>())
        {
            result.AddItem(value.ToString());
        }

        result.Selected = (int)s.Result;
        result.ItemSelected += index =>
        {
            _scenario = _scenario with { Result = (TackleLabResult)(int)index };
            Load(TackleLabTape.Script(_scenario));
        };
        box.AddChild(result);
        void Choice<T>(string label, T? value, Func<TackleScenario, T?, TackleScenario> set) where T : struct, Enum
        {
            var row = new HBoxContainer();
            row.AddChild(new Label { Text = label, CustomMinimumSize = new Vector2(170, 0) });
            var list = new OptionButton();
            list.AddItem("as the game picks");
            foreach (T entry in Enum.GetValues<T>())
            {
                list.AddItem(entry.ToString());
            }

            list.Selected = value is { } now ? Array.IndexOf(Enum.GetValues<T>(), now) + 1 : 0;
            list.ItemSelected += index =>
            {
                _scenario = set(_scenario, index == 0 ? null : Enum.GetValues<T>()[index - 1]);
                Load(TackleLabTape.Script(_scenario));
            };
            row.AddChild(list);
            box.AddChild(row);
        }

        Choice<TackleFamily>("Tackle type", s.Family, (x, v) => x with { Family = v });
        Choice<ContactHeight>("Contact height", s.Height, (x, v) => x with { Height = v });
        var arm = new CheckBox { Text = "Ball in left arm", ButtonPressed = s.LeftArm };
        arm.Toggled += on =>
        {
            _scenario = _scenario with { LeftArm = on };
            Load(TackleLabTape.Script(_scenario));
        };
        box.AddChild(arm);
        foreach (TackleOverlay layer_ in new[]
                 {
                     TackleOverlay.Contact, TackleOverlay.Feet, TackleOverlay.Bodies, TackleOverlay.Motion, TackleOverlay.Readout,
                     TackleOverlay.Duels
                 })
        {
            var show = new CheckBox
            {
                Text = layer_ switch
                {
                    TackleOverlay.Contact => "Show contact spot, hand targets, grips",
                    TackleOverlay.Feet => "Show planted feet",
                    TackleOverlay.Bodies => "Show collision shapes",
                    TackleOverlay.Motion => "Show center of mass, velocity",
                    TackleOverlay.Duels => "Show press, protection and loose-ball duels",
                    _ => "Show phase, clips, weights, outcome"
                },
                ButtonPressed = _overlay.HasFlag(layer_)
            };
            show.Toggled += on =>
            {
                _overlay = on ? _overlay | layer_ : _overlay & ~layer_;
                DrawOverlay();
            };
            box.AddChild(show);
        }

        box.AddChild(new Label
        {
            Text = "Space pause   . step   1/2/3 speed 100/50/25%\nR replay   C camera   arrows orbit",
            AutowrapMode = TextServer.AutowrapMode.WordSmart
        });
    }
}

/// <summary>
/// Frame-to-frame measurements of the final posed skeletons, so a before/after claim about sliding feet, reaching
/// hands or a pose pop is a number instead of an impression.
/// </summary>
internal sealed class TackleLabMetrics
{
    private static readonly string[] LimbNames =
        ["head", "kneeL", "kneeR", "ankleL", "ankleR", "elbowL", "elbowR", "wristL", "wristR", "neck"];

    private sealed class Body
    {
        public required TackleRagdollModifier Ragdoll;
        public TackleBodyPose Pose;
        public bool Fresh;
        public Vector3[]? Last;
        public Vector3[]? LastVelocity;
    }

    private readonly TackleLabTape _tape;
    private readonly ContactView _view;
    private readonly Dictionary<PlayerId, Body> _bodies = [];
    private float _worstPop;
    private string _popAt = "-";
    private float _worstSink;
    private string _sinkAt = "-";
    private float _slideMeters;
    private float _slideSeconds;
    private float _gapSum;
    private int _gapFrames;
    private float _contactGap = float.PositiveInfinity;
    private double _contactAt = double.NaN;
    private double _carrierDropAt = double.NaN;
    private float _worstPenetration;
    private double _penetrationAt;
    private float _deepSeconds;
    private float _restHeight;
    private float _buriedSeconds;
    private float _floatSeconds;
    private float _lateSeconds;
    private Vector3? _lastBall;
    private float _worstBallJump;
    private double _ballJumpAt;
    private float _carrierStandingHip;

    public TackleLabMetrics(ContactView view, TackleLabTape tape)
    {
        _tape = tape;
        _view = view;
        foreach (PlayerId id in new[] { tape.Carrier, tape.Tackler })
        {
            if (view.Actors[id].Hands?.Skeleton is not { } skeleton)
            {
                continue;
            }

            var body = new Body { Ragdoll = skeleton.GetChildren().OfType<TackleRagdollModifier>().Single() };
            // The modified pose only exists while the skeleton updates; it reverts to the clip afterwards.
            skeleton.SkeletonUpdated += () =>
            {
                body.Pose = body.Ragdoll.CaptureLivePose();
                body.Fresh = true;
            };
            _bodies[id] = body;
        }
    }

    /// <param name="held">The carrier has the ball in committed state, so it should move only as he does.</param>
    public void Sample(float dt, double at, bool held)
    {
        foreach ((PlayerId id, Body body) in _bodies)
        {
            if (!body.Fresh)
            {
                continue;
            }

            TackleBodyPose p = body.Pose;
            Vector3[] now = [p.Head, p.KneeL, p.KneeR, p.AnkleL, p.AnkleR, p.ElbowL, p.ElbowR, p.WristL, p.WristR, p.Chest];
            if (body.Last is { } last)
            {
                var velocity = new Vector3[now.Length];
                for (int i = 0; i < now.Length; i++)
                {
                    velocity[i] = (now[i] - last[i]) / dt;
                    if (body.LastVelocity is { } before && at > -0.3)
                    {
                        float jump = velocity[i].DistanceTo(before[i]);
                        if (jump > _worstPop)
                        {
                            _worstPop = jump;
                            _popAt = FormattableString.Invariant(
                                $"{(id == _tape.Carrier ? "C" : "T")}.{LimbNames[i]}@{at * 1000:F0}ms");
                        }
                    }
                }

                // A foot on the turf under a standing player should not travel.
                if (p.Pelvis.Y > 0.62f && at is > -0.3 and < 1.2)
                {
                    foreach (int foot in new[] { 3, 4 })
                    {
                        if (now[foot].Y < 0.125f && last[foot].Y < 0.125f)
                        {
                            _slideMeters += new Vector2(now[foot].X - last[foot].X, now[foot].Z - last[foot].Z).Length();
                            _slideSeconds += dt;
                        }
                    }
                }

                body.LastVelocity = velocity;
            }

            body.Last = now;
            if (at is > 1.2 and < 1.35)
            {
                _restHeight = MathF.Max(_restHeight, MathF.Max(p.Pelvis.Y, p.Spine.Y));
            }

            bool buried = false;
            foreach ((string part, float depth) in new[]
                     {
                         ("pelvis", p.Pelvis.Y - 0.10f), ("chest", p.Chest.Y - 0.07f), ("knee", MathF.Min(p.KneeL.Y, p.KneeR.Y) - 0.04f),
                         ("wrist", MathF.Min(p.WristL.Y, p.WristR.Y) - 0.02f), ("ankle", MathF.Min(p.AnkleL.Y, p.AnkleR.Y) - 0.03f)
                     })
            {
                buried |= depth < -0.12f;
                if (depth < _worstSink)
                {
                    (_worstSink, _sinkAt) = (depth, FormattableString.Invariant(
                        $"{(id == _tape.Carrier ? "C" : "T")}.{part}@{at * 1000:F0}ms"));
                }
            }

            _buriedSeconds += buried ? dt : 0f;
            // Nothing of him near the turf after the landing: he is hanging in the air.
            float lowest = MathF.Min(p.Pelvis.Y, MathF.Min(p.Chest.Y, p.Spine.Y));
            for (int i = 0; i < now.Length; i++)
            {
                lowest = MathF.Min(lowest, now[i].Y);
            }

            // Measured from the fall, so a long fight on their feet does not count.
            _lateSeconds += _view.Tackle is { Finish: not null } && _view.Tackle.FallSeconds is > 0.55f and < 1.1f &&
                MathF.Max(p.Pelvis.Y, p.Spine.Y) > 0.5f ? dt : 0f;
            _floatSeconds += at is > 0.45 and < 2.2 && lowest > 0.24f ? dt : 0f;
        }

        if (_bodies.TryGetValue(_tape.Carrier, out Body? carrier) && _bodies.TryGetValue(_tape.Tackler, out Body? tackler) &&
            carrier.Fresh && tackler.Fresh)
        {
            TackleBodyPose c = carrier.Pose;
            TackleBodyPose t = tackler.Pose;
            float torso = SegmentDistance(c.Pelvis, c.Chest, t.Pelvis, t.Chest) - 0.33f;
            float shoulders = MathF.Min(SegmentDistance(c.Pelvis, c.Chest, t.ShoulderL, t.ShoulderR) - 0.28f, torso);
            if (torso < _worstPenetration)
            {
                (_worstPenetration, _penetrationAt) = (torso, at);
            }

            _deepSeconds += torso < -0.10f ? dt : 0f;
            if (shoulders < 0.05f && double.IsNaN(_contactAt))
            {
                _contactAt = at;
            }

            if (at < -0.05)
            {
                _carrierStandingHip = MathF.Max(_carrierStandingHip, c.Pelvis.Y);
            }
            else if (double.IsNaN(_carrierDropAt) && c.Pelvis.Y < _carrierStandingHip - 0.18f)
            {
                _carrierDropAt = at;
            }

            _contactGap = MathF.Min(_contactGap, shoulders);
            if (at is > 0.08 and < 0.45)
            {
                float hand = MathF.Min(BodyGap(t.WristL, c), BodyGap(t.WristR, c));
                _gapSum += MathF.Max(0f, hand);
                _gapFrames++;
            }
        }

        if (_view.Ball.Visible && held)
        {
            Vector3 ball = _view.Ball.Root.GlobalPosition;
            if (_lastBall is { } before && at > -0.3 && ball.DistanceTo(before) > _worstBallJump)
            {
                (_worstBallJump, _ballJumpAt) = (ball.DistanceTo(before), at);
            }

            _lastBall = ball;
        }
        else
        {
            _lastBall = null;
        }
    }

    public string Summary() => FormattableString.Invariant(
        $"{_tape.Name,-18} contact_ms={_contactAt * 1000,5:F0} carrier_drop_ms={_carrierDropAt * 1000,5:F0} closest_m={_contactGap,6:F2} hand_gap_cm={(_gapFrames > 0 ? _gapSum / _gapFrames * 100 : float.NaN),5:F1} foot_slide_mps={(_slideSeconds > 0.1f ? _slideMeters / _slideSeconds : 0),4:F2} pop_mps={_worstPop,5:F1} ({_popAt}) overlap_m={_worstPenetration,5:F2}@{_penetrationAt * 1000:F0} deep_ms={_deepSeconds * 1000:F0} sink_m={_worstSink,5:F2} ({_sinkAt}) ball_step_m={_worstBallJump:F2}@{_ballJumpAt * 1000:F0} rest_m={_restHeight:F2} buried_ms={_buriedSeconds * 1000:F0} float_ms={_floatSeconds * 1000:F0} late_ms={_lateSeconds * 1000:F0}");

    private static float BodyGap(Vector3 hand, in TackleBodyPose c) => MathF.Min(
        MathF.Min(SegmentDistance(hand, hand, c.Pelvis, c.Chest) - 0.19f, SegmentDistance(hand, hand, c.HipL, c.HipR) - 0.15f),
        MathF.Min(MathF.Min(SegmentDistance(hand, hand, c.HipL, c.KneeL), SegmentDistance(hand, hand, c.HipR, c.KneeR)) - 0.10f,
            MathF.Min(SegmentDistance(hand, hand, c.KneeL, c.AnkleL), SegmentDistance(hand, hand, c.KneeR, c.AnkleR)) - 0.08f));

    private static float SegmentDistance(Vector3 p1, Vector3 q1, Vector3 p2, Vector3 q2)
    {
        Vector3[] points = Geometry3D.GetClosestPointsBetweenSegments(p1, q1 + Vector3.Up * 1e-4f, p2, q2);
        return points[0].DistanceTo(points[1]);
    }
}

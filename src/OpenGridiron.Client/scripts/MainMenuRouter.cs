// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// Main scene entry router for OpenGridiron. Preserves 100% backwards compatibility with all M0-M5 CLI
/// flags by immediately routing them to <c>Practice.tscn</c> or <c>BootstrapSmoke.tscn</c>, routes
/// <c>--exhibition</c> and <c>--exhibition-check</c> into Exhibition mode, and launches the interactive
/// Main Menu over a live 3D stadium backdrop when started with no flags.
/// </summary>
public sealed partial class MainMenuRouter : Node3D
{
    private static readonly string[] LegacyPracticeFlags =
    [
        "--m1-check",
        "--passing",
        "--passing-check",
        "--contact",
        "--contact-check",
        "--play",
        "--play-check",
        "--practice-check",
        "--content",
        "--offense",
        "--defense",
        "--offense-pool",
        "--defense-pool",
        "--shell",
        "--plays",
        "--auto-qb",
        "--require-rig"
    ];

    private Node3D? _backdrop;
    private Camera3D? _backdropCamera;
    private double _orbitAngle;
    private ExhibitionMenuUi? _menuUi;
    private ExhibitionController? _exhibition;
    private GameplayFeelConfig _feel = GameplayFeelConfig.Default;

    public override void _Ready()
    {
        SetProcess(false);
        string[] args = OS.GetCmdlineUserArgs();

        if (args.Contains("--smoke-exit", StringComparer.Ordinal) ||
            args.Contains("--smoke", StringComparer.Ordinal))
        {
            CallDeferred(nameof(LaunchBootstrapSmoke));
            return;
        }

        if (HasLegacyPracticeFlag(args))
        {
            CallDeferred(nameof(LaunchPracticeScene));
            return;
        }

        if (args.Contains("--exhibition-check", StringComparer.Ordinal))
        {
            CallDeferred(nameof(RunExhibitionChecks));
            return;
        }

        if (args.Contains("--exhibition", StringComparer.Ordinal))
        {
            LaunchExhibitionFromArgs(args);
            return;
        }

        OpenInteractiveMainMenu();
    }

    public override void _Process(double delta)
    {
        if (_backdropCamera is null || _backdrop is null || !_backdrop.Visible || !double.IsFinite(delta))
        {
            return;
        }

        _orbitAngle += delta * 0.08;
        float radius = 48f;
        float x = MathF.Sin((float)_orbitAngle) * radius;
        float z = MathF.Cos((float)_orbitAngle) * radius;
        _backdropCamera.Position = new Vector3(x, 26f, z);
        _backdropCamera.LookAt(new Vector3(0f, 1.5f, 0f), Vector3.Up);
    }

    private void OpenInteractiveMainMenu()
    {
        BuildBackdrop();
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        _menuUi = new ExhibitionMenuUi(catalog.Teams, _feel);
        _menuUi.StartExhibitionRequested += StartExhibition;
        _menuUi.StartPracticeRequested += LaunchPracticeScene;
        _menuUi.FeelConfigChanged += updated =>
        {
            _feel = updated;
            _exhibition?.ApplyFeelConfig(updated);
        };
        _menuUi.QuitRequested += () => GetTree().Quit(0);
        AddChild(_menuUi);
        _menuUi.ShowMainMenu();
        SetProcess(true);
    }

    private void StartExhibition(ExhibitionConfig config, GameplayFeelConfig feel)
    {
        _feel = feel;
        if (_menuUi is not null)
        {
            _menuUi.Visible = false;
        }

        if (_backdrop is not null)
        {
            _backdrop.Visible = false;
        }

        if (_exhibition is not null)
        {
            RemoveChild(_exhibition);
            _exhibition.QueueFree();
        }

        SetProcess(false);
        _exhibition = new ExhibitionController(config, _feel);
        _exhibition.ReturnToMainMenuRequested += ReturnToMainMenu;
        _exhibition.OpenSettingsRequested += () => _menuUi?.ShowSettingsModal(standalone: true);
        AddChild(_exhibition);
    }

    private void ReturnToMainMenu()
    {
        if (_exhibition is not null)
        {
            RemoveChild(_exhibition);
            _exhibition.QueueFree();
            _exhibition = null;
        }

        if (_backdrop is null)
        {
            BuildBackdrop();
        }
        else
        {
            _backdrop.Visible = true;
            if (_backdropCamera is not null)
            {
                _backdropCamera.Current = true;
            }
        }

        if (_menuUi is null)
        {
            OpenInteractiveMainMenu();
        }
        else
        {
            _menuUi.ShowMainMenu();
            SetProcess(true);
        }
    }

    private void BuildBackdrop()
    {
        if (_backdrop is not null)
        {
            return;
        }

        _backdrop = new Node3D { Name = "MenuStadiumBackdrop" };
        AddChild(_backdrop);
        _backdrop.AddChild(PracticeField.Create(
            FieldDimensions.Reference,
            SimulationConfiguration.DefaultPracticeRunoffMeters,
            practicePresentation: true));
        _backdrop.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color("#cedff0"),
                AmbientLightEnergy = 0.65f
            }
        });
        _backdrop.AddChild(new DirectionalLight3D
        {
            RotationDegrees = new Vector3(-48, -30, 0),
            LightEnergy = 1.2f
        });
        _backdropCamera = new Camera3D
        {
            Name = "MenuOrbitCamera",
            Current = true,
            Far = 2000f
        };
        _backdrop.AddChild(_backdropCamera);
        _backdropCamera.LookAtFromPosition(new Vector3(0f, 26f, 48f), new Vector3(0f, 1.5f, 0f), Vector3.Up);
    }

    private void LaunchExhibitionFromArgs(string[] args)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        string homeId = ReadOption(args, "--home") ?? catalog.Teams[1].Id;
        string awayId = ReadOption(args, "--away") ?? catalog.Teams[0].Id;
        ControlMode homeControl = ParseControl(ReadOption(args, "--home-control"), ControlMode.Human);
        ControlMode awayControl = ParseControl(ReadOption(args, "--away-control"), ControlMode.Ai);
        int quarterSeconds = int.TryParse(ReadOption(args, "--quarter-seconds"), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out int parsedQuarter)
            ? Math.Clamp(parsedQuarter, 120, 900)
            : 300;
        ulong seed = ulong.TryParse(ReadOption(args, "--seed"), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out ulong parsedSeed)
            ? parsedSeed
            : 42;

        var config = new ExhibitionConfig(homeId, awayId, homeControl, awayControl, RulesetCatalog.Pro2025,
            seed, quarterSeconds, OvertimeEnabled: true);
        StartExhibition(config, _feel);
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

    private void LaunchPracticeScene()
    {
        Error error = GetTree().ChangeSceneToFile("res://scenes/Practice.tscn");
        if (error != Error.Ok)
        {
            GD.PushError($"Could not open practice scene ({error}).");
            GetTree().Quit(1);
        }
    }

    private void RunExhibitionChecks()
    {
        try
        {
            ExhibitionChecks.Run(this);
            GetTree().Quit(0);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            GetTree().Quit(1);
        }
    }

    private static bool HasLegacyPracticeFlag(string[] args)
    {
        foreach (string flag in LegacyPracticeFlags)
        {
            if (args.Contains(flag, StringComparer.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ReadOption(string[] args, string name)
    {
        int index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static ControlMode ParseControl(string? value, ControlMode fallback) =>
        value?.Equals("human", StringComparison.OrdinalIgnoreCase) == true ? ControlMode.Human
        : value?.Equals("ai", StringComparison.OrdinalIgnoreCase) == true ? ControlMode.Ai
        : fallback;
}

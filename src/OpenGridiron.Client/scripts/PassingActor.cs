// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

/// <summary>One visible athlete. The authoritative snapshot owns position, heading and events.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached nodes through the scene tree and reference-counts mesh resources.")]
internal sealed class PassingActor
{
    private readonly Node3D _root;
    private readonly Node3D _capsule;
    private readonly Node3D _capsuleBody;
    private readonly Label3D _label;
    private readonly PassingRig? _rig;
    private readonly float _height;
    private readonly string _identity;
    private const float ReceiveSnapSecureSeconds = 0.56f;
    private const float ThrowReleaseSeconds = 0.60f;
    private const float CatchRunContactSeconds = 0.37f;
    private const float CatchHighContactSeconds = 0.37f;
    private const float CatchLowContactSeconds = 0.53f;
    private bool _capsuleMode;
    private bool _selected;

    public PassingActor(Node3D scene, PlayerSnapshot initial, Color uniform, bool allowRig)
    {
        PlayerId = initial.PlayerId;
        _height = PhysicalFor(initial.PlayerId).HeightMeters;
        _identity = initial.PlayerId.Value switch
        {
            1 => "QB 1",
            2 => "C 2",
            >= 3 and <= 7 => $"R {initial.PlayerId.Value}",
            _ => $"P {initial.PlayerId.Value}"
        };
        _root = new Node3D { Name = $"Player{initial.PlayerId.Value}" };
        scene.AddChild(_root);
        _capsule = new Node3D { Name = "Capsule" };
        _root.AddChild(_capsule);
        _capsuleBody = new Node3D
        {
            Name = "Body",
            Scale = new Vector3(1, _height / 1.85f, 1)
        };
        _capsule.AddChild(_capsuleBody);
        _capsuleBody.AddChild(new MeshInstance3D
        {
            Mesh = new CapsuleMesh { Radius = 0.36f, Height = 1.85f, Material = PracticeField.Material(uniform) },
            Position = new Vector3(0, 0.925f, 0)
        });
        _capsuleBody.AddChild(new MeshInstance3D
        {
            Mesh = new BoxMesh
            {
                Size = new Vector3(0.22f, 0.15f, 0.24f),
                Material = PracticeField.Material(Colors.White)
            },
            Position = new Vector3(0, 1.35f, 0.36f)
        });
        _rig = allowRig && initial.PlayerId.Value is >= 1 and <= 7 ? PassingRig.Attach(_root, uniform) : null;
        _rig?.SetHeight(_height);
        _label = new Label3D
        {
            Text = _identity,
            Position = new Vector3(0, _height + 0.42f, 0),
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            PixelSize = 0.012f,
            FontSize = 42,
            OutlineSize = 8,
            Modulate = Colors.White
        };
        _root.AddChild(_label);
        UpdateModelVisibility();
    }

    public Node3D Root => _root;
    public PlayerId PlayerId { get; }
    public bool HasRig => _rig is not null;
    public bool ShowingRig => _rig?.Visible == true;
    public string RigSource => _rig?.Source ?? "capsule";
    public IReadOnlyCollection<string> Clips => _rig?.Clips ?? Array.Empty<string>();
    public IReadOnlyCollection<string> UnboundClips => _rig?.UnboundClips ?? Array.Empty<string>();
    public bool Selected => _selected;

    public void SetSelected(bool selected, string? route)
    {
        _selected = selected;
        _label.Text = selected ? $"▶ {_identity}" : route is null ? _identity : $"{_identity} · {route}";
        _label.Modulate = selected ? new Color("#fff396") : Colors.White;
    }

    public void UpdatePose(PlayerSnapshot from, PlayerSnapshot to, float alpha)
    {
        Vector3 a = PracticeField.Point(from.PositionMeters);
        Vector3 b = PracticeField.Point(to.PositionMeters);
        _root.Position = a.Lerp(b, alpha);
        _root.Rotation = new Vector3(0, PracticeView.InterpolateYaw(from.HeadingRadians, to.HeadingRadians, alpha), 0);
    }

    public void UpdateMotion(PracticeMotion motion, bool snap) => _rig?.UpdateLocomotion(motion, snap);

    public void SetPaused(bool paused) => _rig?.SetPaused(paused);

    public void Reset()
    {
        _rig?.Reset();
    }

    public void OnEvent(SimulationEvent simulationEvent, PassingSnapshot? passing, SimulationTick tick,
        double stepSeconds)
    {
        if (_rig is null)
        {
            return;
        }

        switch (simulationEvent.Kind)
        {
            case SimulationEventKind.SnapStarted:
                _rig.SetPreSnap(false);
                if (simulationEvent.PlayerId.Value is 1 or 2)
                {
                    _rig.PlayOneShot("ReceiveSnap", SpeedUntil(passing, tick, stepSeconds, ReceiveSnapSecureSeconds));
                }

                break;
            case SimulationEventKind.PossessionAcquired when simulationEvent.PlayerId.Value == 1:
                _rig.PlayOneShot("Dropback");
                break;
            case SimulationEventKind.PassPreparing when simulationEvent.PlayerId.Value == 1:
                _rig.PlayOneShot("Throw", SpeedUntil(passing, tick, stepSeconds, ThrowReleaseSeconds));
                break;
            case SimulationEventKind.PassReleased when simulationEvent.PlayerId.Value == 1:
                _rig.PlayOneShot("Throw", seekSeconds: ThrowReleaseSeconds);
                break;
            case SimulationEventKind.CatchOpportunity:
            case SimulationEventKind.CatchCompleted:
                CatchKind kind = passing?.Diagnostics.CatchKind ?? CatchKind.None;
                _rig.PlayOneShot(kind switch
                {
                    CatchKind.High => "CatchHigh",
                    CatchKind.Low => "CatchLow",
                    _ => "CatchRun"
                },
                    seekSeconds: kind switch
                    {
                        CatchKind.High => CatchHighContactSeconds,
                        CatchKind.Low => CatchLowContactSeconds,
                        _ => CatchRunContactSeconds
                    });
                break;
            case SimulationEventKind.PracticeRepEnded:
                _rig.SetPreSnap(false);
                break;
            default:
                break;
        }
    }

    private static float SpeedUntil(PassingSnapshot? passing, SimulationTick tick, double stepSeconds,
        float contactSeconds)
    {
        if (passing?.ScheduledTransitionTick is not { } transition || transition.Value <= tick.Value ||
            stepSeconds <= 0)
        {
            return 1;
        }

        double seconds = (transition.Value - tick.Value) * stepSeconds;
        return seconds <= 0 ? 1 : (float)(contactSeconds / seconds);
    }

    public void ToggleModel()
    {
        _capsuleMode = !_capsuleMode;
        UpdateModelVisibility();
    }

    private void UpdateModelVisibility()
    {
        _capsule.Visible = _rig is null || _capsuleMode;
        if (_rig is not null)
        {
            _rig.Visible = !_capsuleMode;
        }
    }

    public static PlayerPhysicalProperties PhysicalFor(PlayerId playerId) => playerId.Value switch
    {
        1 => LocomotionProfiles.Quarterback,
        2 => LocomotionProfiles.OffensiveLineman,
        >= 3 and <= 7 => LocomotionProfiles.WideReceiver,
        _ => LocomotionProfiles.Linebacker
    };
}

/// <summary>Optional M2 player-actions rig with the M1 rig as its visual fallback.</summary>
internal sealed class PassingRig
{
    private static readonly string[] GaitClips = ["Idle", "Walk", "Jog", "Run", "Sprint", "StrafeLeft", "StrafeRight", "Backpedal"];
    private static readonly string[] TransitionClips = ["Brake", "CutLeft", "CutRight"];
    private static readonly string[] LoopClips = ["Idle", "Walk", "Jog", "Run", "Sprint", "StrafeLeft", "StrafeRight", "Backpedal", "PreSnap", "Carry"];
    private static readonly string[] RequiredActionClips = ["ReceiveSnap", "Throw", "CatchRun"];
    private static readonly Dictionary<string, float> Speeds = new(StringComparer.Ordinal)
    {
        ["Idle"] = 0,
        ["Walk"] = 1.6f,
        ["Jog"] = 3.4f,
        ["Run"] = 5.8f,
        ["Sprint"] = 8.5f,
        ["StrafeLeft"] = 1.65f,
        ["StrafeRight"] = 1.65f,
        ["Backpedal"] = 2.7f,
        ["Brake"] = 4,
        ["CutLeft"] = 4.5f,
        ["CutRight"] = 4.5f
    };

    private readonly Node3D _model;
    private readonly AnimationPlayer _player;
    private readonly Dictionary<string, StringName> _clips;
    private string? _transition;
    private string? _oneShot;
    private string? _playing;
    private bool _preSnap;
    private bool _paused;

    private PassingRig(Node3D model, AnimationPlayer player, Dictionary<string, StringName> clips, string source,
        bool borrowedLocomotion)
    {
        _model = model;
        _player = player;
        _clips = clips;
        Source = source;
        BorrowedLocomotion = borrowedLocomotion;
    }

    public bool Visible { get => _model.Visible; set => _model.Visible = value; }
    public string Source { get; }
    public bool BorrowedLocomotion { get; }
    public string? Playing => _playing;
    public IReadOnlyCollection<string> Clips => _clips.Keys;
    public IReadOnlyCollection<string> UnboundClips => _clips
        .Where(pair => _player.GetAnimation(pair.Value) is not { } animation || !Binds(animation))
        .Select(pair => pair.Key)
        .ToArray();

    private bool Binds(Animation animation)
    {
        for (int index = 0; index < animation.GetTrackCount(); index++)
        {
            NodePath path = animation.TrackGetPath(index);
            if (_model.GetNodeOrNull(new NodePath(path.GetConcatenatedNames())) is not null)
            {
                return true;
            }
        }

        return false;
    }

    public static PassingRig? Attach(Node3D parent, Color teamColor)
    {
        const string actionsPath = "res://assets/m2/player-actions.glb";
        const string locomotionPath = "res://assets/m1/player.glb";
        if (TryBuild(actionsPath, out Node3D actionsModel, out AnimationPlayer actionsPlayer, out var actionsClips))
        {
            if (RequiredActionClips.All(clip => actionsClips.ContainsKey(clip)))
            {
                bool borrowed = BorrowLocomotion(actionsPlayer, actionsClips);
                if (GaitClips.Any(clip => actionsClips.ContainsKey(clip)))
                {
                    TintUniform(actionsModel, teamColor);
                    parent.AddChild(actionsModel);
                    return new PassingRig(actionsModel, actionsPlayer, actionsClips, "M2", borrowed);
                }
            }

            actionsModel.Free();
        }

        if (TryBuild(locomotionPath, out Node3D locomotionModel, out AnimationPlayer locomotionPlayer,
            out var locomotionClips) && GaitClips.Any(clip => locomotionClips.ContainsKey(clip)))
        {
            TintUniform(locomotionModel, teamColor);
            parent.AddChild(locomotionModel);
            return new PassingRig(locomotionModel, locomotionPlayer, locomotionClips, "M1", borrowedLocomotion: false);
        }

        return null;
    }

    private static bool TryBuild(string path, out Node3D model, out AnimationPlayer player,
        out Dictionary<string, StringName> clips)
    {
        clips = new Dictionary<string, StringName>(StringComparer.Ordinal);
        if (!TryInstantiate(path, out Node3D builtModel, out AnimationPlayer builtPlayer))
        {
            model = null!;
            player = null!;
            return false;
        }

        foreach (string name in builtPlayer.GetAnimationList())
        {
            string clip = ShortName(name);
            Animation? animation = builtPlayer.GetAnimation(name);
            if (animation is null)
            {
                continue;
            }

            animation.LoopMode = LoopClips.Contains(clip) ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
            clips.TryAdd(clip, name);
        }

        model = builtModel;
        player = builtPlayer;
        if (clips.Count != 0)
        {
            return true;
        }

        builtModel.Free();
        model = null!;
        player = null!;
        return false;
    }

    private static bool BorrowLocomotion(AnimationPlayer target, Dictionary<string, StringName> clips)
    {
        if (GaitClips.All(clip => clips.ContainsKey(clip)))
        {
            return false;
        }

        const string path = "res://assets/m1/player.glb";
        if (!TryInstantiate(path, out Node3D sourceModel, out AnimationPlayer sourcePlayer))
        {
            return false;
        }

        bool borrowed = false;
        AnimationLibrary? library = target.GetAnimationLibrary(string.Empty);
        foreach (string name in sourcePlayer.GetAnimationList())
        {
            string clip = ShortName(name);
            if ((!GaitClips.Contains(clip) && !TransitionClips.Contains(clip)) || clips.ContainsKey(clip))
            {
                continue;
            }

            Animation? animation = sourcePlayer.GetAnimation(name);
            if (animation is null)
            {
                continue;
            }

            var copy = (Animation)animation.Duplicate();
            copy.LoopMode = LoopClips.Contains(clip) ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
            if (library is null)
            {
                library = new AnimationLibrary();
                target.AddAnimationLibrary(string.Empty, library);
            }

            library.AddAnimation(clip, copy);
            clips.Add(clip, clip);
            borrowed = true;
        }

        sourceModel.Free();
        return borrowed;
    }

    public void SetHeight(float heightMeters) => _model.Scale = Vector3.One * (heightMeters / 1.914f);

    public void SetPaused(bool paused)
    {
        _paused = paused;
        _player.Active = !paused;
    }

    public void Reset()
    {
        _player.Stop();
        _transition = null;
        _oneShot = null;
        _playing = null;
        _preSnap = true;
        PlayStance();
    }

    public void SetPreSnap(bool preSnap)
    {
        _preSnap = preSnap;
        if (preSnap)
        {
            PlayStance();
        }
    }

    public void UpdateLocomotion(PracticeMotion motion, bool snap)
    {
        if (snap)
        {
            _player.Stop();
            _transition = null;
            _oneShot = null;
            _playing = null;
            PlayStance();
        }

        if (_oneShot is not null)
        {
            if (_paused || _player.IsPlaying())
            {
                return;
            }

            _oneShot = null;
            _playing = null;
        }

        if (_preSnap && motion.Speed < 0.15f)
        {
            PlayStance();
            return;
        }

        bool newTransition = motion.Transition != _transition;
        _transition = motion.Transition;
        if (newTransition && motion.Transition is { } transition && _clips.ContainsKey(transition))
        {
            Play(transition, motion.Speed, 0.08);
            return;
        }

        if (motion.Gait != "Idle" && _playing is { } current && TransitionClips.Contains(current) && _player.IsPlaying())
        {
            return;
        }

        string gait = motion.Gait;
        if (!_clips.ContainsKey(gait))
        {
            gait = motion.Speed < 2.5f ? "Walk" : "Jog";
        }

        if (!_clips.ContainsKey(gait))
        {
            gait = _clips.ContainsKey("Idle") ? "Idle" : string.Empty;
        }

        if (gait.Length != 0)
        {
            Play(gait, motion.Speed, snap ? 0 : 0.14);
        }
    }

    public void PlayOneShot(string clip, float speedScale = 1, float seekSeconds = 0)
    {
        if (!_clips.TryGetValue(clip, out StringName? maybeAnimation) || maybeAnimation is not { } animation ||
            (_oneShot == clip && _player.IsPlaying()))
        {
            return;
        }

        _player.Play(animation, 0.07);
        Animation? played = _player.GetAnimation(animation);
        _player.Seek(Mathf.Clamp(seekSeconds, 0, played?.Length ?? 0), true);
        _player.SpeedScale = Mathf.Clamp(speedScale, 0.25f, 4);
        _oneShot = clip;
        _playing = clip;
    }

    private void PlayStance()
    {
        string stance = _clips.ContainsKey("PreSnap") ? "PreSnap" : "Idle";
        if (_clips.ContainsKey(stance))
        {
            Play(stance, 0, 0);
        }
    }

    private void Play(string clip, float speed, double blend)
    {
        if (!_clips.TryGetValue(clip, out StringName? maybeAnimation) || maybeAnimation is not { } animation)
        {
            return;
        }

        if (_playing != clip || !_player.IsPlaying())
        {
            _player.Play(animation, blend);
            _playing = clip;
        }

        float nominal = Speeds.GetValueOrDefault(clip);
        float scale = nominal > 0 ? speed / (nominal * _model.Scale.X) : 1;
        _player.SpeedScale = TransitionClips.Contains(clip)
            ? Mathf.Clamp(scale, 0.8f, 1.3f)
            : Mathf.Clamp(scale, 0.3f, 1.8f);
    }

    private static bool TryInstantiate(string path, out Node3D model, out AnimationPlayer player)
    {
        model = null!;
        player = null!;
        if (!ResourceLoader.Exists(path) || GD.Load<PackedScene>(path) is not { } scene)
        {
            return false;
        }

        Node instance = scene.Instantiate();
        if (instance is not Node3D root || root.FindChildren("*", "Skeleton3D", owned: false).Count == 0 ||
            root.FindChildren("*", "AnimationPlayer", owned: false).FirstOrDefault() is not AnimationPlayer animation)
        {
            instance.Free();
            return false;
        }

        model = root;
        player = animation;
        return true;
    }

    private static string ShortName(string name)
    {
        int separator = name.LastIndexOfAny(['/', '|']);
        return separator < 0 ? name : name[(separator + 1)..];
    }

    private static void TintUniform(Node3D model, Color teamColor)
    {
        foreach (Node child in model.FindChildren("*", "MeshInstance3D", owned: false))
        {
            var mesh = (MeshInstance3D)child;
            for (int index = 0; index < mesh.GetSurfaceOverrideMaterialCount(); index++)
            {
                if (mesh.GetActiveMaterial(index) is StandardMaterial3D material &&
                    material.ResourceName is "Jersey" or "Helmet")
                {
                    var tinted = (StandardMaterial3D)material.Duplicate();
                    tinted.AlbedoColor = teamColor;
                    mesh.SetSurfaceOverrideMaterial(index, tinted);
                }
            }
        }
    }
}

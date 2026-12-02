// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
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
    private readonly List<Label3D> _frontJerseyLabels = [];
    private readonly List<Label3D> _backJerseyLabels = [];
    private readonly Node3D _selectedIndicator;
    private readonly PassingRig? _rig;
    private readonly float _height;
    private string _identity;
    private int _jerseyNumber;
    private readonly Color _uniform;
    private const float ReceiveSnapSecureSeconds = 0.56f;
    private const float CatchRunContactSeconds = 0.37f;
    private const float CatchHighContactSeconds = 0.37f;
    private const float CatchLowContactSeconds = 0.53f;
    private bool _capsuleMode;
    private bool _selected;

    public PassingActor(Node3D scene, PlayerSnapshot initial, Color uniform, bool allowRig)
    {
        PlayerId = initial.PlayerId;
        _height = PhysicalFor(initial.PlayerId).HeightMeters;
        _jerseyNumber = initial.PlayerId.Value;
        _uniform = uniform;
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
        var capFront = CreateJerseyLabel(new Vector3(0f, 1.12f, 0.375f), facingFront: true, pixelSize: 0.0085f);
        var capBack = CreateJerseyLabel(new Vector3(0f, 1.14f, -0.375f), facingFront: false, pixelSize: 0.0095f);
        _capsuleBody.AddChild(capFront);
        _capsuleBody.AddChild(capBack);
        _frontJerseyLabels.Add(capFront);
        _backJerseyLabels.Add(capBack);

        _rig = allowRig && initial.PlayerId.Value is >= 1 and <= 7 ? PassingRig.Attach(_root, uniform) : null;
        _rig?.SetHeight(_height);
        AttachRigJerseyNumbers();
        foreach (Label3D label in _frontJerseyLabels.Concat(_backJerseyLabels))
        {
            StadiumPresentation.StyleJerseyNumber(label, uniform);
        }

        _selectedIndicator = new Node3D
        {
            Name = "SelectedTargetRing",
            Position = new Vector3(0f, 0.032f, 0f),
            Visible = false
        };
        var ringMat = PracticeField.Material(new Color("#ffd36e"));
        _selectedIndicator.AddChild(new MeshInstance3D
        {
            Name = "Ring",
            Mesh = new TorusMesh { InnerRadius = 0.56f, OuterRadius = 0.68f, Rings = 24, RingSegments = 8 },
            Scale = new Vector3(1f, 0.22f, 1f),
            MaterialOverride = ringMat,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        _root.AddChild(_selectedIndicator);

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
        UpdateJerseyLabelsText();
        UpdateModelVisibility();
    }

    public Node3D Root => _root;
    public PlayerId PlayerId { get; }
    public bool HasRig => _rig is not null;
    public bool ShowingRig => _rig?.Visible == true;
    public float Height => _height;
    public int JerseyNumber => _jerseyNumber;
    public string? PlayingClip => _rig?.Playing;
    public PlayerHands? Hands => _capsuleMode ? null : _rig?.Hands;
    public string RigSource => _rig?.Source ?? "capsule";
    public IReadOnlyCollection<string> Clips => _rig?.Clips ?? Array.Empty<string>();
    public IReadOnlyCollection<string> UnboundClips => _rig?.UnboundClips ?? Array.Empty<string>();
    public bool Selected => _selected;

    public void SetRosterIdentity(string name, int jerseyNumber, string roleLabel)
    {
        _jerseyNumber = Math.Clamp(jerseyNumber, 0, 99);
        _identity = $"#{_jerseyNumber} {ActorRosterIdentity.FormatShortName(name)} · {roleLabel}";
        UpdateJerseyLabelsText();
        SetSelected(_selected, null);
    }

    public void SetSelected(bool selected, string? route)
    {
        _selected = selected;
        _selectedIndicator.Visible = selected;
        _label.Text = selected ? $"▶ {_identity}" : route is null ? _identity : $"{_identity} · {route}";
        _label.Modulate = selected ? new Color("#fff396") : Colors.White;
    }

    private ShaderMaterial? _jerseyPrint;

    private void AttachRigJerseyNumbers()
    {
        if (_rig is not null && StadiumPresentation.PrintJersey(_rig.Model, _uniform, _jerseyNumber) is { } print)
        {
            _jerseyPrint = print;
            return;
        }

        if (_rig is null || !StadiumPresentation.TryGetChestMount(_rig.Model, out Skeleton3D skeleton,
                out int chestBone, out Transform3D chestInModel, out float frontZ, out float backZ, out float chestY,
                0f, StadiumPresentation.ShoulderPads))
        {
            return;
        }

        var attachment = new BoneAttachment3D
        {
            Name = "JerseyNumberAttachment",
            BoneName = skeleton.GetBoneName(chestBone)
        };
        skeleton.AddChild(attachment);
        Transform3D invChest = chestInModel.AffineInverse();
        Label3D front = CreateJerseyLabel(Vector3.Zero, facingFront: true, pixelSize: 0.0072f);
        front.Transform = invChest * new Transform3D(Basis.Identity, new Vector3(0f, chestY, frontZ));
        Label3D back = CreateJerseyLabel(Vector3.Zero, facingFront: false, pixelSize: 0.0082f);
        back.Transform = invChest *
                         new Transform3D(new Basis(Vector3.Up, Mathf.Pi), new Vector3(0f, chestY + 0.02f, backZ));
        attachment.AddChild(front);
        attachment.AddChild(back);
        _frontJerseyLabels.Add(front);
        _backJerseyLabels.Add(back);
    }

    private static Label3D CreateJerseyLabel(Vector3 position, bool facingFront, float pixelSize) => new()
    {
        Name = facingFront ? "JerseyFront" : "JerseyBack",
        Text = "0",
        Position = position,
        RotationDegrees = facingFront ? Vector3.Zero : new Vector3(0f, 180f, 0f),
        PixelSize = pixelSize,
        FontSize = 48,
        OutlineSize = 12,
        OutlineModulate = new Color("#0a1118"),
        Modulate = new Color("#f7fbff"),
        DoubleSided = false
    };

    private void UpdateJerseyLabelsText()
    {
        if (_jerseyPrint is not null)
        {
            StadiumPresentation.SetPrintedNumber(_jerseyPrint, _jerseyNumber);
        }

        string text = _jerseyNumber.ToString(CultureInfo.InvariantCulture);
        foreach (Label3D label in _frontJerseyLabels)
        {
            label.Text = text;
        }

        foreach (Label3D label in _backJerseyLabels)
        {
            label.Text = text;
        }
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

    public void AdvanceLean(double seconds) => _rig?.AdvanceLean(seconds);

    public void Reset()
    {
        _rig?.Reset();
    }

    public void OnEvent(SimulationEvent simulationEvent, MatchSnapshot snapshot, double stepSeconds)
    {
        if (_rig is null)
        {
            return;
        }

        PassingSnapshot? passing = snapshot.Passing;
        SimulationTick tick = snapshot.Tick;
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
                string throwClip = _rig.ThrowClip(passing?.Diagnostics.Style ?? PassStyle.Touch,
                    PassAnimationPlan.MovingClip(snapshot, PlayerId));
                float window = PassAnimationPlan.ReleaseSeconds(throwClip) /
                    SpeedUntil(passing, tick, stepSeconds, PassAnimationPlan.ReleaseSeconds(throwClip));
                (float windupSeek, float windupScale) = PassAnimationPlan.Windup(throwClip, window);
                _rig.PlayOneShot(throwClip, windupScale, windupSeek);
                break;
            case SimulationEventKind.PassReleased when simulationEvent.PlayerId.Value == 1:
                _rig.ReleaseThrow(passing?.Diagnostics.Style ?? PassStyle.Touch,
                    PassAnimationPlan.MovingClip(snapshot, PlayerId));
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
internal static class PassAnimationPlan
{
    public const string Touch = "Throw";
    public const string Bullet = "ThrowBullet";
    public const string Lob = "ThrowLob";
    public const string RunLeft = "ThrowRunLeft";
    public const string RunRight = "ThrowRunRight";

    public static string Clip(PassStyle style) => style switch
    {
        PassStyle.Bullet => Bullet,
        PassStyle.Lob => Lob,
        _ => Touch
    };

    public static bool IsThrow(string? clip) => clip is Touch or Bullet or Lob or RunLeft or RunRight;

    /// <summary>Authored Release marker (content/assets/source/m2/animation.py), in seconds from the clip start.</summary>
    public static float ReleaseSeconds(string? clip) => clip switch
    {
        Bullet => 9f / 30f,
        Lob => 13f / 30f,
        RunLeft or RunRight => 10f / 30f,
        _ => 11f / 30f
    };

    public static float ExitSeconds(string clip) => clip switch
    {
        Bullet => 0.62f,
        Lob => 0.86f,
        RunLeft or RunRight => 0.56f,
        _ => 0.76f
    };

    /// <summary>Fastest the authored windup may play to meet the committed release tick.</summary>
    public const float MaximumWindupScale = 1.8f;

    /// <summary>
    /// Where the windup starts and how fast it plays so its Release marker lands on the committed release tick,
    /// <paramref name="windowSeconds"/> after PassPreparing. A window shorter than the authored windup at the
    /// maximum speed skips the start of the gather instead of jumping at release.
    /// </summary>
    public static (float SeekSeconds, float PlaybackScale) Windup(string clip, float windowSeconds)
    {
        float release = ReleaseSeconds(clip);
        float window = float.IsFinite(windowSeconds) ? Math.Max(windowSeconds, 1f / 60f) : release;
        float seek = Math.Max(0f, release - window * MaximumWindupScale);
        return (seek, Math.Clamp((release - seek) / window, 0.5f, MaximumWindupScale));
    }

    public static string? MovingClip(MatchSnapshot snapshot, PlayerId throwerId)
    {
        PlayerSnapshot? thrower = snapshot.Players.FirstOrDefault(player => player.PlayerId == throwerId);
        if (thrower is null)
        {
            return null;
        }

        var velocity = thrower.VelocityMetersPerSecond;
        Vector2 travel = new(velocity.X, velocity.Y);
        if (travel.LengthSquared() < 2.5f * 2.5f)
        {
            return null;
        }

        Vector2 lane = new((float)Math.Cos(thrower.HeadingRadians), (float)Math.Sin(thrower.HeadingRadians));
        if (snapshot.Passing?.Diagnostics.Target is { } targetId &&
            snapshot.Players.FirstOrDefault(player => player.PlayerId == targetId) is { } target)
        {
            var offset = target.PositionMeters - thrower.PositionMeters;
            Vector2 toTarget = new(offset.X, offset.Y);
            if (toTarget.LengthSquared() > 0.25f)
            {
                lane = toTarget.Normalized();
            }
        }

        return MovingClip(travel, lane);
    }

    /// <summary>The moving delivery for planar travel (m/s) relative to the unit throwing lane, or null.</summary>
    public static string? MovingClip(Vector2 travel, Vector2 lane)
    {
        if (travel.LengthSquared() < 2.5f * 2.5f)
        {
            return null;
        }

        float lateral = lane.Cross(travel);
        if (Math.Abs(lateral) < 1.25f && lane.Dot(travel) < -1.5f)
        {
            return null;
        }

        return lateral < -0.55f ? RunRight : RunLeft;
    }
}

internal sealed class PassingRig
{
    private static readonly string[] TransitionClips = ["Brake", "CutLeft", "CutRight"];
    private static readonly string[] LoopClips = ["Idle", "Walk", "Jog", "Run", "Sprint", "StrafeLeft", "StrafeRight", "Backpedal", "PreSnap", "Carry"];
    private static readonly string[] RequiredActionClips = ["ReceiveSnap", "Throw", "CatchRun"];
    private readonly Node3D _model;
    private readonly AnimationPlayer _player;
    private readonly Dictionary<string, StringName> _clips;
    private readonly LocomotionPlayback _locomotion;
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
        _locomotion = new LocomotionPlayback(model, player, clips);
        Hands = PlayerHands.Attach(model, player);
        Source = source;
        BorrowedLocomotion = borrowedLocomotion;
    }

    public PlayerHands? Hands { get; }
    public bool Visible { get => _model.Visible; set => _model.Visible = value; }
    public Node3D Model => _model;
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
                if (LocomotionPlayback.Gaits.Any(clip => actionsClips.ContainsKey(clip)))
                {
                    TintUniform(actionsModel, teamColor);
                    parent.AddChild(actionsModel);
                    return new PassingRig(actionsModel, actionsPlayer, actionsClips, "M2", borrowed);
                }
            }

            actionsModel.Free();
        }

        if (TryBuild(locomotionPath, out Node3D locomotionModel, out AnimationPlayer locomotionPlayer,
            out var locomotionClips) && LocomotionPlayback.Gaits.Any(clip => locomotionClips.ContainsKey(clip)))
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
        if (LocomotionPlayback.Gaits.All(clip => clips.ContainsKey(clip)))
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
            if ((!LocomotionPlayback.IsGait(clip) && !TransitionClips.Contains(clip)) || clips.ContainsKey(clip))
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

    public void SetHeight(float heightMeters)
    {
        _model.Scale = Vector3.One * (heightMeters / 1.914f);
        StadiumPresentation.ApplyBuild(_model, 0f, StadiumPresentation.ShoulderPads);
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        _player.Active = !paused;
    }

    public void Reset()
    {
        _player.Stop();
        _locomotion.ResetMotion();
        Hands?.ResetAlignment();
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
            _locomotion.ResetMotion();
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

        _playing = _locomotion.Play(motion, _playing, snap);
    }

    public void AdvanceLean(double seconds) => _locomotion.AdvanceLean(seconds);

    public string ThrowClip(PassStyle style, string? movingClip)
    {
        if (movingClip is not null && _clips.ContainsKey(movingClip))
        {
            return movingClip;
        }

        string clip = PassAnimationPlan.Clip(style);
        return _clips.ContainsKey(clip) ? clip : PassAnimationPlan.Touch;
    }

    public void ReleaseThrow(PassStyle style, string? movingClip)
    {
        string clip = _oneShot is { } windup && PassAnimationPlan.IsThrow(windup)
            ? windup
            : ThrowClip(style, movingClip);
        float releaseSeconds = PassAnimationPlan.ReleaseSeconds(clip);
        if (_playing != clip || !_player.IsPlaying())
        {
            PlayOneShot(clip, seekSeconds: releaseSeconds);
            return;
        }

        _player.Seek(releaseSeconds, update: false);
        _player.SpeedScale = 1;
    }

    public void PlayOneShot(string clip, float speedScale = 1, float seekSeconds = 0)
    {
        if (!_clips.TryGetValue(clip, out StringName? maybeAnimation) || maybeAnimation is not { } animation ||
            (_oneShot == clip && _player.IsPlaying()))
        {
            return;
        }

        _locomotion.ClearMotion();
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
        if (_clips.TryGetValue(stance, out StringName? animation))
        {
            if (_playing != stance || !_player.IsPlaying())
            {
                _player.Play(animation, 0);
                _playing = stance;
            }

            _locomotion.ClearMotion();
            _player.SpeedScale = 1;
        }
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

        StadiumPresentation.PolishPlayer(model);
    }
}

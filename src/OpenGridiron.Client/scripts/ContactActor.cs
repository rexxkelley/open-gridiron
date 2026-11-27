// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// One visible contact participant. The committed snapshot owns position, heading, status and balance; the rig
/// follows committed events and never decides a tackle, block, catch or possession.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached nodes through the scene tree and reference-counts mesh resources.")]
internal sealed class ContactActor
{
    private readonly Node3D _root;
    private readonly Node3D _capsule;
    private readonly Node3D _capsuleBody;
    private readonly Label3D _label;
    private readonly Label3D _debugLabel;
    private readonly Node3D _bar;
    private readonly MeshInstance3D _barFill;
    private readonly MeshInstance3D _barBackground;
    private readonly StandardMaterial3D _barFillMaterial;
    private readonly ContactRig? _rig;
    private readonly float _height;
    private readonly string _identity;
    private bool _capsuleMode;
    private bool _externalPaused;
    private bool _selected;
    private bool _debugVisible;
    private bool _downed;
    private bool _stumbleLatch;
    private bool _wasWrapped;
    private ContactStatus _status = ContactStatus.Open;
    private float _balance = 1;
    private ContactStatus _lastDebugStatus = (ContactStatus)(-1);
    private int _lastDebugBalanceRounded = -1;

    public ContactActor(Node3D scene, PlayerSnapshot initial, Color uniform, bool allowRig, float height,
        float collisionRadius, string role)
    {
        PlayerId = initial.PlayerId;
        _height = height;
        CollisionRadius = collisionRadius;
        _identity = $"{role} {initial.PlayerId.Value}";
        _root = new Node3D { Name = $"Player{initial.PlayerId.Value}" };
        scene.AddChild(_root);
        _capsule = new Node3D { Name = "Capsule" };
        _root.AddChild(_capsule);
        _capsuleBody = new Node3D { Name = "Body", Scale = new Vector3(1, _height / 1.85f, 1) };
        _capsule.AddChild(_capsuleBody);
        _capsuleBody.AddChild(new MeshInstance3D
        {
            Mesh = new CapsuleMesh
            {
                Radius = collisionRadius,
                Height = 1.85f,
                Material = PracticeField.Material(uniform)
            },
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
        _rig = allowRig ? ContactRig.Attach(_root, uniform, initial.PlayerId.Value) : null;
        _rig?.SetDimensions(_height, collisionRadius);
        _label = new Label3D
        {
            Text = _identity,
            Position = new Vector3(0, _height + 0.42f, 0),
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            PixelSize = 0.012f,
            FontSize = 40,
            OutlineSize = 8,
            Modulate = Colors.White
        };
        _root.AddChild(_label);
        _debugLabel = new Label3D
        {
            Text = string.Empty,
            Position = new Vector3(0, _height + 0.78f, 0),
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            PixelSize = 0.010f,
            FontSize = 32,
            OutlineSize = 8,
            Modulate = new Color("#d9f5ff"),
            Visible = false
        };
        _root.AddChild(_debugLabel);
        _barFillMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            AlbedoColor = new Color("#9be8a6")
        };
        _bar = new Node3D { Name = "BalanceBar", TopLevel = true, Visible = false };
        scene.AddChild(_bar);
        _barBackground = new MeshInstance3D
        {
            Mesh = new BoxMesh
            {
                Size = new Vector3(0.9f, 0.06f, 0.02f),
                Material = new StandardMaterial3D
                {
                    ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
                    AlbedoColor = new Color(0.04f, 0.06f, 0.07f, 0.85f),
                    Transparency = BaseMaterial3D.TransparencyEnum.Alpha
                }
            }
        };
        _barFill = new MeshInstance3D
        {
            Mesh = new BoxMesh { Size = new Vector3(0.9f, 0.05f, 0.022f), Material = _barFillMaterial },
            Position = new Vector3(0, 0, 0.014f)
        };
        _bar.AddChild(_barBackground);
        _bar.AddChild(_barFill);
        UpdateModelVisibility();
        UpdateBarLayout();
    }

    public Node3D Root => _root;
    public PlayerId PlayerId { get; }
    public float CollisionRadius { get; }
    public float Height => _height;
    public bool HasRig => _rig is not null;
    public bool ShowingRig => _rig?.Visible == true;
    public PlayerHands? Hands => _capsuleMode ? null : _rig?.Hands;
    public BodyPolishModifier? BodyPolish => _capsuleMode ? null : _rig?.BodyPolish;
    public string RigSource => _rig?.Source ?? "capsule";
    public string? PlayingClip => _rig?.Playing;
    public string? LastStartedClip => _rig?.LastStartedClip;
    public IReadOnlyCollection<string> Clips => _rig?.Clips ?? Array.Empty<string>();
    public IReadOnlyCollection<string> UnboundClips => _rig?.UnboundClips ?? Array.Empty<string>();
    public bool Selected => _selected;
    public bool DebugVisible => _debugVisible;

    public void SetSelected(bool selected)
    {
        _selected = selected;
        _label.Text = selected ? $"▶ {_identity}" : _identity;
        _label.Modulate = selected ? new Color("#fff396") : Colors.White;
    }

    public void ShowIdentity(bool visible) => _label.Visible = visible;

    public void UpdatePose(PlayerSnapshot from, PlayerSnapshot to, float alpha)
    {
        Vector3 a = PracticeField.Point(from.PositionMeters);
        Vector3 b = PracticeField.Point(to.PositionMeters);
        _root.Position = a.Lerp(b, alpha);
        _root.Rotation = new Vector3(0, PracticeView.InterpolateYaw(from.HeadingRadians, to.HeadingRadians, alpha), 0);
    }

    public void UpdateMotion(PracticeMotion motion, bool snap) => _rig?.UpdateLocomotion(motion, snap);

    public void SetPaused(bool paused)
    {
        _externalPaused = paused;
        _rig?.SetPaused(paused || _capsuleMode);
    }

    public void Reset()
    {
        _downed = false;
        _stumbleLatch = false;
        _wasWrapped = false;
        _status = ContactStatus.Open;
        _balance = 1;
        _lastDebugStatus = (ContactStatus)(-1);
        _lastDebugBalanceRounded = -1;
        _rig?.Reset();
        UpdateDebugText();
    }

    public void ApplyState(PlayerContactSnapshot contact, bool protect, bool isCarrier,
        EngagementSnapshot? engagement, bool lineBattleBlocker, bool lineBattleRusher, float speed)
    {
        _status = contact.Status;
        _balance = Mathf.Clamp(contact.Balance, 0, 1);
        bool downed = contact.Status == ContactStatus.Downed;
        bool wrapping = contact.Status == ContactStatus.Wrapping;
        bool wrapped = contact.Status == ContactStatus.Wrapped;
        _rig?.SetWrappingSustain(wrapping);
        if (engagement is null && _rig?.ActiveOneShot == ContactAnimationPlan.BlockEngage)
        {
            _rig.CancelOneShot(ContactAnimationPlan.BlockEngage);
        }

        if (downed)
        {
            if (!_downed)
            {
                _downed = true;
                _rig?.PlayOneShot(ContactAnimationPlan.FallForward, 0, 0.08f);
            }

            _rig?.SetState(ContactAnimationPlan.Grounded);
        }
        else
        {
            if (_downed)
            {
                _downed = false;
                _rig?.PlayOneShot(ContactAnimationPlan.GetUp, 0, 0.12f);
            }

            string? state = null;
            float stateSpeed = 1;
            if (isCarrier && (protect || wrapped || wrapping))
            {
                state = ContactAnimationPlan.CarryProtect;
            }
            else if (engagement is { } active)
            {
                if (active.Defender == PlayerId)
                {
                    state = _rig?.HasClip(ContactAnimationPlan.BullRushDrive) == true
                        ? ContactAnimationPlan.BullRushDrive
                        : ContactAnimationPlan.BlockDrive;
                    stateSpeed = active.Leverage switch
                    {
                        EngagementLeverage.DefenderAdvantage => 1,
                        EngagementLeverage.Neutral => 0.92f,
                        _ => 0.85f
                    };
                }
                else if (active.Blocker == PlayerId)
                {
                    state = ContactAnimationPlan.BlockDrive;
                    stateSpeed = active.Leverage switch
                    {
                        EngagementLeverage.BlockerAdvantage => 1,
                        EngagementLeverage.Neutral => 0.92f,
                        _ => 0.85f
                    };
                }
            }
            else if (lineBattleBlocker && speed < 1.2f)
            {
                state = ContactAnimationPlan.OffensiveLineStance;
            }
            else if (lineBattleRusher && speed < 1.2f)
            {
                state = ContactAnimationPlan.DefensiveLineStance;
            }

            _rig?.SetState(state, stateSpeed);
        }

        // Trigger an immediate visible wrap-contact reaction when the carrier is first wrapped.
        if (isCarrier && !downed && wrapped && !_wasWrapped)
        {
            _wasWrapped = true;
            if (_rig?.HasActiveOneShot != true)
            {
                _rig?.PlayOneShot(ContactAnimationPlan.Stumble, ContactAnimationPlan.StumbleImpactSeconds, 0.06f,
                    earlyExitSeconds: 0.38f);
            }
        }
        else if (!wrapped)
        {
            _wasWrapped = false;
        }

        if (isCarrier && !downed && _balance < 0.5f && !_stumbleLatch && _rig?.HasActiveOneShot != true)
        {
            _stumbleLatch = true;
            _rig?.PlayOneShot(ContactAnimationPlan.Stumble, ContactAnimationPlan.StumbleImpactSeconds, 0.08f);
        }

        if (downed || _balance >= 0.6f)
        {
            _stumbleLatch = false;
        }

        UpdateDebugText();
    }

    public void SetVisualYawTarget(float radians) => _rig?.SetVisualYawTarget(radians);

    public void PlayTackle(bool dive, bool protectFullClip = false) =>
        _rig?.PlayOneShot(ContactAnimationPlan.TackleClip(dive),
            ContactAnimationPlan.TackleStartSeconds(dive), 0.08f,
            allowEarlyExit: !protectFullClip);

    public void MarkTackleDiveSettle(bool settleToGrounded) => _rig?.MarkTackleDiveSettle(settleToGrounded);

    public void PlayTakedownFall()
    {
        if (!_downed)
        {
            _downed = true;
            _rig?.PlayOneShot(ContactAnimationPlan.FallForward, 0f, 0.08f);
        }

        _rig?.SetState(ContactAnimationPlan.Grounded);
    }

    public void PlayBrokenTackle() => _rig?.PlayOneShot(ContactAnimationPlan.BrokenTackle,
        ContactAnimationPlan.BrokenTackleBreakSeconds, 0.1f);

    public void PlayBlockEngage() => _rig?.PlayOneShot(ContactAnimationPlan.BlockEngage,
        ContactAnimationPlan.BlockEngageImpactSeconds, 0.1f);

    public void PlayBullRush() => _rig?.PlayOneShot(ContactAnimationPlan.BullRush,
        ContactAnimationPlan.BullRushContactSeconds, 0.1f);

    public void PlayBlockShed() => _rig?.PlayOneShot(ContactAnimationPlan.BlockShed,
        ContactAnimationPlan.BlockShedShedSeconds, 0.08f);

    public void PlayCatchElevated() => _rig?.PlayOneShot(ContactAnimationPlan.CatchElevated,
        ContactAnimationPlan.CatchElevatedCatchSeconds, 0.1f);

    public void PlayCatch(float ballHeight)
    {
        if (ballHeight > _height + 0.15f)
        {
            PlayCatchElevated();
        }
        else if (ballHeight < 0.75f && _rig?.HasClip("CatchLow") == true)
        {
            _rig.PlayOneShot("CatchLow", 0.53f, 0.08, earlyExitSeconds: 0.75f);
        }
        else
        {
            _rig?.PlayOneShot("CatchRun", 0.37f, 0.06);
        }
    }

    public void PlayHandoffTuck(Vector3? handoffPoint = null)
    {
        _rig?.PlayOneShot(ContactAnimationPlan.CarryProtect, 0.04f, 0.10, holdSeconds: 0.34f);
        Hands?.StartHandoffTuck(handoffPoint);
    }

    public void PlayHandoffGive() => _rig?.CancelOneShot("Throw");

    public void AdvanceAnimation(double delta) => _rig?.AdvanceAnimation(delta);

    public void PlaySackFall()
    {
        _downed = true;
        _rig?.PlayOneShot(ContactAnimationPlan.FallForward, 0f, 0.08f);
        _rig?.SetState(ContactAnimationPlan.Grounded);
    }

    public void PrepareThrow(float seconds) => _rig?.PlayOneShot("Throw", blend: 0.06,
        playbackScale: Mathf.Clamp(0.60f / Math.Max(seconds, 0.016f), 0.5f, 3.0f));

    public void ReleaseThrow()
    {
        if (_rig?.TryContinueThrow(releaseSeconds: 0.60f, earlyExitSeconds: 0.86f) == true)
        {
            return;
        }

        _rig?.PlayOneShot("Throw", 0.60f, 0.06, playbackScale: 1.0f, restart: true);
    }

    public void PlayPassBreakup() => _rig?.PlayOneShot(ContactAnimationPlan.PassBreakup,
        ContactAnimationPlan.PassBreakupSwatSeconds, 0.08f);

    public void SetDebugVisible(bool visible)
    {
        if (_debugVisible == visible)
        {
            return;
        }

        _debugVisible = visible;
        _debugLabel.Visible = visible;
        _bar.Visible = visible;
        if (visible)
        {
            _lastDebugStatus = (ContactStatus)(-1);
            _lastDebugBalanceRounded = -1;
            UpdateDebugText();
        }
    }

    public void UpdateDebugBar(Vector3 center, Vector3 right)
    {
        if (!_debugVisible)
        {
            _bar.Visible = false;
            return;
        }

        _bar.Visible = true;
        right = right.LengthSquared() < 0.0001f ? Vector3.Right : right.Normalized();
        Vector3 forward = right.Cross(Vector3.Up).Normalized();
        _bar.GlobalBasis = new Basis(right, Vector3.Up, forward);
        _bar.GlobalPosition = center;
        UpdateDebugText();
    }

    public void ToggleModel()
    {
        _capsuleMode = !_capsuleMode;
        UpdateModelVisibility();
    }

    private void UpdateBarLayout()
    {
        if (!_debugVisible)
        {
            return;
        }

        float width = 0.9f;
        _barFill.Scale = new Vector3(Mathf.Max(0.001f, _balance), 1, 1);
        _barFill.Position = new Vector3(-width / 2 + width / 2 * _balance, 0, 0.014f);
        _barFillMaterial.AlbedoColor = _status switch
        {
            ContactStatus.Downed => new Color("#ff6b6b"),
            ContactStatus.Stumbled => new Color("#ff9d5c"),
            ContactStatus.Wrapped or ContactStatus.Wrapping => new Color("#ffd166"),
            ContactStatus.Engaged => new Color("#6fd0ff"),
            _ => _balance < 0.5f ? new Color("#ff9d5c") : new Color("#9be8a6")
        };
    }

    private void UpdateDebugText()
    {
        if (!_debugVisible)
        {
            return;
        }

        int balanceRounded = Mathf.RoundToInt(_balance * 100f);
        if (_status == _lastDebugStatus && balanceRounded == _lastDebugBalanceRounded)
        {
            return;
        }

        _lastDebugStatus = _status;
        _lastDebugBalanceRounded = balanceRounded;
        _debugLabel.Text = FormattableString.Invariant($"{_status}  {_balance:F2}");
        UpdateBarLayout();
    }

    private void UpdateModelVisibility()
    {
        _capsule.Visible = _rig is null || _capsuleMode;
        if (_rig is not null)
        {
            _rig.Visible = !_capsuleMode;
            _rig.SetPaused(_externalPaused || _capsuleMode);
        }
    }

    public static PlayerPhysicalProperties PhysicalFor(ContactOptions resolved, PlayerId playerId) =>
        ContactRoles.PhysicalFor(resolved, playerId);
}

/// <summary>M3 contact rig with the staged M1 locomotion library borrowed onto the shared PracticeHumanoid rig.</summary>
internal sealed class ContactRig
{
    private const string ContactPath = "res://assets/m3/player-contact.glb";
    private const string LocomotionPath = "res://assets/m1/player.glb";
    private const string PassingPath = "res://assets/m2/player-actions.glb";
    private const string BorrowedLibraryName = "og_borrowed";
    private static readonly string[] TransitionClips = ["Brake", "CutLeft", "CutRight"];
    private static readonly string[] PassingClips = ["Throw", "CatchRun", "CatchHigh", "CatchLow", "PreSnap"];
    private static readonly string[] RequiredGait = ["Idle", "Walk", "Jog"];
    private static readonly string[] LoopClips =
    [
        "Idle", "Walk", "Jog", "Run", "Sprint", "StrafeLeft", "StrafeRight", "Backpedal", "PreSnap",
        ContactAnimationPlan.Grounded, ContactAnimationPlan.OffensiveLineStance,
        ContactAnimationPlan.DefensiveLineStance, ContactAnimationPlan.CarryProtect,
        ContactAnimationPlan.BlockDrive, ContactAnimationPlan.BullRushDrive
    ];
    private static readonly Dictionary<string, float> OneShotEarlyExitSeconds = new(StringComparer.Ordinal)
    {
        ["Throw"] = 0.86f,
        ["CatchRun"] = 0.58f,
        ["CatchLow"] = 0.75f,
        ["CatchHigh"] = 0.75f,
        [ContactAnimationPlan.CatchElevated] = 0.75f,
        [ContactAnimationPlan.BrokenTackle] = 0.683f,
        [ContactAnimationPlan.BlockEngage] = 0.483f,
        [ContactAnimationPlan.BullRush] = 0.65f,
        [ContactAnimationPlan.PassBreakup] = 0.65f,
        [ContactAnimationPlan.TackleWrap] = 0.65f,
        [ContactAnimationPlan.TackleDive] = 0.883f
    };

    private static PackedScene? _cachedContactScene;
    private static bool _contactSceneLoaded;
    private static Dictionary<string, Animation>? _cachedBorrowedClips;
    private static AnimationLibrary? _cachedBorrowedLibrary;
    private static bool _borrowedClipsLoaded;

    private readonly Node3D _model;
    private readonly AnimationPlayer _player;
    private readonly Dictionary<string, StringName> _clips;
    private readonly LocomotionPlayback _locomotion;
    private readonly float _stancePhaseOffset;
    private string? _stateClip;
    private float _stateSpeed = 1;
    private string? _oneShot;
    private float? _oneShotExitSeconds;
    private bool _oneShotAllowEarlyExit = true;
    private bool _wrappingSustain;
    private bool _tackleDiveSettleToGrounded;
    private double _oneShotHoldRemainingSeconds;
    private string? _playing;
    private bool _paused;

    private ContactRig(Node3D model, AnimationPlayer player, Dictionary<string, StringName> clips, string source,
        int playerId)
    {
        _model = model;
        _player = player;
        _clips = clips;
        _stancePhaseOffset = BodyPolishModifier.PhaseOffsetFor(playerId);
        BodyPolish = BodyPolishModifier.Attach(model, player, playerId);
        _locomotion = new LocomotionPlayback(model, player, clips, playerId);
        Hands = PlayerHands.Attach(model, player);
        Source = source;
    }

    public PlayerHands? Hands { get; }
    public BodyPolishModifier? BodyPolish { get; }
    public bool Visible { get => _model.Visible; set => _model.Visible = value; }
    public string Source { get; }
    public string? Playing => _playing;
    public string? LastStartedClip { get; private set; }
    public string? ActiveOneShot => _oneShot;
    public bool HasActiveOneShot => _oneShot is not null;
    public bool HasClip(string clip) => _clips.ContainsKey(clip);
    public IReadOnlyCollection<string> Clips => _clips.Keys;
    public IReadOnlyCollection<string> UnboundClips => _clips
        .Where(pair => _player.GetAnimation(pair.Value) is not { } animation || !Binds(animation))
        .Select(pair => pair.Key)
        .ToArray();

    public static ContactRig? Attach(Node3D parent, Color teamColor, int playerId = 0)
    {
        if (!TryInstantiateContact(out Node3D model, out AnimationPlayer player, out var clips))
        {
            return null;
        }

        if (ContactAnimationPlan.AllClips.Any(clip => !clips.ContainsKey(clip)))
        {
            model.Free();
            return null;
        }

        AttachBorrowedClips(player, clips);
        if (RequiredGait.Any(clip => !clips.ContainsKey(clip)))
        {
            model.Free();
            return null;
        }

        TintUniform(model, teamColor);
        parent.AddChild(model);
        return new ContactRig(model, player, clips, "M3", playerId);
    }

    private static bool TryInstantiateContact(out Node3D model, out AnimationPlayer player,
        out Dictionary<string, StringName> clips)
    {
        clips = new Dictionary<string, StringName>(StringComparer.Ordinal);
        model = null!;
        player = null!;
        if (!_contactSceneLoaded)
        {
            _contactSceneLoaded = true;
            if (ResourceLoader.Exists(ContactPath))
            {
                _cachedContactScene = GD.Load<PackedScene>(ContactPath);
            }
        }

        if (_cachedContactScene is null)
        {
            return false;
        }

        return TryInstantiateScene(_cachedContactScene, out model, out player, clips);
    }

    private static bool TryInstantiateScene(PackedScene scene, out Node3D model, out AnimationPlayer player,
        Dictionary<string, StringName> clips)
    {
        model = null!;
        player = null!;
        Node instance = scene.Instantiate();
        if (instance is not Node3D root || root.FindChildren("*", "Skeleton3D", owned: false).Count == 0 ||
            root.FindChildren("*", "AnimationPlayer", owned: false).FirstOrDefault() is not AnimationPlayer animation)
        {
            instance.Free();
            return false;
        }

        foreach (string name in animation.GetAnimationList())
        {
            string clip = ShortName(name);
            Animation? animationData = animation.GetAnimation(name);
            if (animationData is null)
            {
                continue;
            }

            animationData.LoopMode = LoopClips.Contains(clip) ? Animation.LoopModeEnum.Linear : Animation.LoopModeEnum.None;
            clips.TryAdd(clip, name);
        }

        model = root;
        player = animation;
        return clips.Count != 0;
    }

    private static void AttachBorrowedClips(AnimationPlayer target, Dictionary<string, StringName> clips)
    {
        EnsureBorrowedCache();
        if (_cachedBorrowedClips is null || _cachedBorrowedLibrary is null || _cachedBorrowedClips.Count == 0)
        {
            return;
        }

        if (!target.HasAnimationLibrary(BorrowedLibraryName))
        {
            target.AddAnimationLibrary(BorrowedLibraryName, _cachedBorrowedLibrary);
        }

        foreach (string clip in _cachedBorrowedClips.Keys)
        {
            if (!clips.ContainsKey(clip))
            {
                clips.Add(clip, $"{BorrowedLibraryName}/{clip}");
            }
        }
    }

    private static void EnsureBorrowedCache()
    {
        if (_borrowedClipsLoaded)
        {
            return;
        }

        _borrowedClipsLoaded = true;
        var borrowed = new Dictionary<string, Animation>(StringComparer.Ordinal);
        var library = new AnimationLibrary();
        ExtractDonorClips(LocomotionPath, [.. LocomotionPlayback.Gaits, .. TransitionClips], borrowed, library);
        ExtractDonorClips(PassingPath, PassingClips, borrowed, library);
        _cachedBorrowedClips = borrowed;
        _cachedBorrowedLibrary = library;
    }

    private static void ExtractDonorClips(string sourcePath, string[] requestedClips,
        Dictionary<string, Animation> borrowed, AnimationLibrary library)
    {
        if (!ResourceLoader.Exists(sourcePath) || GD.Load<PackedScene>(sourcePath) is not { } scene)
        {
            return;
        }

        var ignored = new Dictionary<string, StringName>(StringComparer.Ordinal);
        if (!TryInstantiateScene(scene, out Node3D sourceModel, out AnimationPlayer sourcePlayer, ignored))
        {
            return;
        }

        foreach (string name in sourcePlayer.GetAnimationList())
        {
            string clip = ShortName(name);
            if (!requestedClips.Contains(clip) || borrowed.ContainsKey(clip))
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
            library.AddAnimation(clip, copy);
            borrowed.Add(clip, copy);
        }

        sourceModel.Free();
    }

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

    public void SetDimensions(float heightMeters, float radiusMeters)
    {
        float height = heightMeters / 1.914f;
        float build = Mathf.Clamp(0.93f + (radiusMeters - 0.35f) * 1.65f, 0.86f, 1.23f);
        _model.Scale = new Vector3(height * build, height, height);
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        _player.Active = !paused;
    }

    public void Reset()
    {
        _player.Stop();
        _stateClip = null;
        _stateSpeed = 1;
        _oneShot = null;
        _oneShotExitSeconds = null;
        _oneShotAllowEarlyExit = true;
        _wrappingSustain = false;
        _tackleDiveSettleToGrounded = false;
        _oneShotHoldRemainingSeconds = 0;
        _playing = null;
        _locomotion.ResetMotion();
        Hands?.ResetAlignment();
        BodyPolish?.Reset();
        LastStartedClip = null;
        if (_clips.TryGetValue("Idle", out StringName? idle))
        {
            _player.Play(idle, 0);
            if (_stancePhaseOffset > 0f)
            {
                _player.Seek(_stancePhaseOffset * _player.CurrentAnimationLength, update: false);
            }

            _player.SpeedScale = 1;
            _playing = "Idle";
            BodyPolish?.SetClip(_playing);
        }
    }

    public void SetVisualYawTarget(float radians) => _locomotion.SetVisualYawTarget(radians);

    public void SetWrappingSustain(bool wrapping)
    {
        if (_wrappingSustain && !wrapping && _oneShot == ContactAnimationPlan.TackleWrap && _player.IsPlaying())
        {
            _player.SpeedScale = 1f;
        }

        _wrappingSustain = wrapping;
    }

    public void MarkTackleDiveSettle(bool settleToGrounded) => _tackleDiveSettleToGrounded = settleToGrounded;

    public void SetState(string? clip, float speedScale = 1)
    {
        _stateClip = clip is not null && _clips.ContainsKey(clip) ? clip : null;
        _stateSpeed = float.IsFinite(speedScale) ? Mathf.Clamp(speedScale, 0.5f, 1.5f) : 1;
    }

    public void CancelOneShot(string clip)
    {
        if (_oneShot == clip)
        {
            _oneShot = null;
            _oneShotExitSeconds = null;
            _oneShotAllowEarlyExit = true;
            _oneShotHoldRemainingSeconds = 0;
        }
    }

    public void AdvanceAnimation(double delta)
    {
        if (_paused)
        {
            return;
        }

        _locomotion.AdvanceLean(delta);
        if (_oneShot is null)
        {
            return;
        }

        if (_oneShotHoldRemainingSeconds > 0)
        {
            _oneShotHoldRemainingSeconds = Math.Max(0, _oneShotHoldRemainingSeconds - Math.Max(0, delta));
            if (_oneShotHoldRemainingSeconds <= 0)
            {
                _oneShot = null;
                _oneShotExitSeconds = null;
                _oneShotAllowEarlyExit = true;
                _playing = null;
                if (_stateClip is { } heldState)
                {
                    PlayLoop(heldState, 0.16, playbackScale: _stateSpeed);
                }
            }

            return;
        }

        // While actively wrapping/dragging a carrier, hold the wrap squeeze segment instead of dropping to walk/run.
        if (_wrappingSustain && _oneShot == ContactAnimationPlan.TackleWrap &&
            (!_player.IsPlaying() || _player.CurrentAnimationPosition >= 0.62f))
        {
            if (!_player.IsPlaying() && _clips.TryGetValue(ContactAnimationPlan.TackleWrap, out StringName? wrapAnim))
            {
                _player.Play(wrapAnim, 0.08);
            }

            _player.Seek(ContactAnimationPlan.TackleWrapImpactSeconds, update: false);
            _player.SpeedScale = 0.85f;
            return;
        }

        if (!_player.IsPlaying())
        {
            string finished = _oneShot;
            _oneShot = null;
            _oneShotExitSeconds = null;
            _oneShotAllowEarlyExit = true;
            _playing = null;
            if (finished == ContactAnimationPlan.TackleDive && _tackleDiveSettleToGrounded)
            {
                _tackleDiveSettleToGrounded = false;
                _stateClip = ContactAnimationPlan.Grounded;
                PlayLoop(ContactAnimationPlan.Grounded, 0.14, playbackScale: 1f);
                return;
            }

            if (_stateClip is { } state)
            {
                PlayLoop(state, 0.15, playbackScale: _stateSpeed);
            }
        }
    }

    public bool TryContinueThrow(float releaseSeconds, float earlyExitSeconds)
    {
        if (_playing != "Throw" || !_player.IsPlaying())
        {
            return false;
        }

        if (_player.CurrentAnimationPosition < releaseSeconds)
        {
            _player.Seek(releaseSeconds, update: false);
        }

        _player.SpeedScale = 1.0f;
        _oneShot = "Throw";
        _oneShotExitSeconds = earlyExitSeconds;
        _oneShotAllowEarlyExit = true;
        LastStartedClip = "Throw";
        return true;
    }

    public void UpdateLocomotion(PracticeMotion motion, bool snap)
    {
        if (snap)
        {
            Reset();
        }

        if (_oneShot is not null)
        {
            BodyPolish?.UpdateMotion(motion, _playing);
            if (_paused || _oneShotHoldRemainingSeconds > 0)
            {
                return;
            }

            if (_wrappingSustain && _oneShot is ContactAnimationPlan.TackleWrap or ContactAnimationPlan.TackleDive)
            {
                return;
            }

            if (!_player.IsPlaying())
            {
                string finished = _oneShot;
                _oneShot = null;
                _oneShotExitSeconds = null;
                _oneShotAllowEarlyExit = true;
                _playing = null;
                if (finished == ContactAnimationPlan.TackleDive && _tackleDiveSettleToGrounded)
                {
                    _tackleDiveSettleToGrounded = false;
                    _stateClip = ContactAnimationPlan.Grounded;
                    PlayLoop(ContactAnimationPlan.Grounded, 0.14, playbackScale: 1f);
                    return;
                }
            }
            else if (_oneShotAllowEarlyExit &&
                     _oneShotExitSeconds is { } exitSeconds &&
                     _player.CurrentAnimationPosition >= exitSeconds &&
                     (motion.Speed >= 0.35f || _stateClip is not null))
            {
                _oneShot = null;
                _oneShotExitSeconds = null;
                _oneShotAllowEarlyExit = true;
            }
            else
            {
                return;
            }
        }

        if (_stateClip is { } state)
        {
            double stateBlend = state is ContactAnimationPlan.OffensiveLineStance or
                ContactAnimationPlan.DefensiveLineStance or ContactAnimationPlan.CarryProtect
                ? 0.18
                : 0.15;
            PlayLoop(state, stateBlend, playbackScale: _stateSpeed);
            BodyPolish?.UpdateMotion(motion, _playing);
            return;
        }

        _playing = _locomotion.Play(motion, _playing, snap);
        BodyPolish?.UpdateMotion(motion, _playing);
    }

    private void PlayLoop(string clip, double blend, float playbackScale)
    {
        if (!_clips.TryGetValue(clip, out StringName? animation))
        {
            return;
        }

        if (_playing != clip || !_player.IsPlaying())
        {
            _player.Play(animation, blend);
            if (_stancePhaseOffset > 0f && clip is "Idle" or "PreSnap" or
                ContactAnimationPlan.OffensiveLineStance or ContactAnimationPlan.DefensiveLineStance)
            {
                _player.Seek(_stancePhaseOffset * _player.CurrentAnimationLength, update: false);
            }

            _playing = clip;
        }

        _locomotion.ClearMotion();
        _player.SpeedScale = Mathf.Clamp(playbackScale, 0.5f, 1.5f);
        BodyPolish?.SetClip(_playing);
    }

    public void PlayOneShot(string clip, float seekSeconds = 0, double blend = 0.1f,
        float playbackScale = 1, bool restart = false, float? earlyExitSeconds = null, float? holdSeconds = null,
        bool allowEarlyExit = true)
    {
        if (!_clips.TryGetValue(clip, out StringName? maybeAnimation) || maybeAnimation is not { } animation)
        {
            return;
        }

        bool isLoop = LoopClips.Contains(clip);
        if (!isLoop && !restart && _oneShot == clip && _player.IsPlaying())
        {
            if (!allowEarlyExit)
            {
                _oneShotAllowEarlyExit = false;
            }

            return;
        }

        _locomotion.ClearMotion();
        _player.Play(animation, blend);
        Animation? played = _player.GetAnimation(animation);
        _player.Seek(Mathf.Clamp(seekSeconds, 0, played?.Length ?? 0), update: false);
        _player.SpeedScale = playbackScale;
        _playing = clip;
        LastStartedClip = clip;
        BodyPolish?.SetClip(_playing);
        if (isLoop)
        {
            if (holdSeconds is > 0)
            {
                _oneShot = clip;
                _oneShotExitSeconds = null;
                _oneShotAllowEarlyExit = false;
                _oneShotHoldRemainingSeconds = holdSeconds.Value;
            }
            else
            {
                _oneShot = null;
                _oneShotExitSeconds = null;
                _oneShotAllowEarlyExit = true;
                _oneShotHoldRemainingSeconds = 0;
            }
        }
        else
        {
            _oneShot = clip;
            _oneShotHoldRemainingSeconds = 0;
            _oneShotAllowEarlyExit = allowEarlyExit;
            _oneShotExitSeconds = allowEarlyExit
                ? earlyExitSeconds ??
                  (OneShotEarlyExitSeconds.TryGetValue(clip, out float configuredExit) ? configuredExit : null)
                : null;
        }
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
                    tinted.AlbedoColor = material.ResourceName == "Helmet" ? teamColor.Darkened(0.36f) : teamColor;
                    mesh.SetSurfaceOverrideMaterial(index, tinted);
                }
            }
        }
    }
}

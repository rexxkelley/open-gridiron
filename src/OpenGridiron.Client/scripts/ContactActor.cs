// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Runtime.CompilerServices;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// One visible contact participant. The committed snapshot owns position, heading, status and balance; the rig
/// follows committed events and never decides a tackle, block, catch or possession.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached nodes through the scene tree and reference-counts mesh resources.")]
internal sealed class ContactActor
{
    private static readonly ConditionalWeakTable<Node3D, ContactActor> RootRegistry = new();
    private static readonly Color CarrierGold = new("#ffd36e");
    private static readonly Color ControlledCyan = new("#4ebaff");

    private readonly Node3D _root;
    private readonly Node3D _contactPivot;
    private readonly Node3D _capsule;
    private readonly Node3D _capsuleBody;
    private readonly Label3D _label;
    private readonly MeshInstance3D _namePlate;
    private readonly Label3D _debugLabel;
    private readonly Node3D _bar;
    private readonly MeshInstance3D _barFill;
    private readonly MeshInstance3D _barBackground;
    private readonly StandardMaterial3D _barFillMaterial;
    private readonly Node3D _controlledIndicator;
    private readonly StandardMaterial3D _controlledRingMaterial;
    private readonly StandardMaterial3D _controlledChevronMaterial;
    private readonly Node3D _carrierIndicator;
    private readonly StandardMaterial3D _carrierMaterial;
    private readonly List<Label3D> _frontJerseyLabels = [];
    private readonly List<Label3D> _backJerseyLabels = [];
    private readonly ContactRig? _rig;
    private readonly float _height;
    private readonly Color _uniform;
    private string _identity;
    private string _roleLabel;
    private int _jerseyNumber;
    private float _stamina = 1f;
    private ActorRosterIdentity? _rosterIdentity;
    private bool _capsuleMode;
    private bool _externalPaused;
    private bool _selected;
    private bool _identityRequestedVisible = true;
    private bool _identitySuppressed;
    private bool _isBallCarrier;
    private bool _showControlledGroundRing;
    private readonly StaminaRing _controlledStamina = new("ActorControlledStamina");
    private bool _debugVisible;
    private bool _downed;
    private string _downedClip = ContactAnimationPlan.Grounded;
    private bool _finishingTackle;
    private bool _pairedFinish;
    private bool _physicsTackle;
    private bool _tackleContact;
    private float _mass = 98f;
    private Vector3 _impactDirection;
    private float _impactSpeed;
    private float _impactAge = 1f;
    private float _engageYaw;
    private float _engageLean;
    private float _engageYawTarget;
    private float _engageLeanTarget;
    private bool _engagePosed;
    private Vector3 _engageOffset;
    private Vector3 _engageOffsetTarget;
    private float _spinRemaining;
    private float _spinSeconds;
    private float _spinSide;
    private LinePose? _linePose;
    private float _capsuleFall;
    private bool _stumbleLatch;
    private bool _wasWrapped;
    private ContactStatus _status = ContactStatus.Open;
    private float _balance = 1;
    private string? _specialStance;
    private string? _pendingReaction;
    private float _pendingReactionDelay;
    private float _pendingReactionScale = 1;
    private string? _capsuleReactionClip;
    private float _capsuleReactionElapsed;
    private float _capsuleReactionDuration;
    private ContactStatus _lastDebugStatus = (ContactStatus)(-1);
    private int _lastDebugBalanceRounded = -1;

    public ContactActor(Node3D scene, PlayerSnapshot initial, Color uniform, bool allowRig, float height,
        float collisionRadius, string role)
    {
        PlayerId = initial.PlayerId;
        _height = height;
        _uniform = uniform;
        CollisionRadius = collisionRadius;
        _roleLabel = role;
        _jerseyNumber = initial.PlayerId.Value;
        _identity = $"{role} {initial.PlayerId.Value}";
        _root = new Node3D { Name = $"Player{initial.PlayerId.Value}" };
        RootRegistry.AddOrUpdate(_root, this);
        scene.AddChild(_root);
        _contactPivot = new Node3D { Name = "ContactMotion" };
        _root.AddChild(_contactPivot);
        _capsule = new Node3D { Name = "Capsule" };
        _contactPivot.AddChild(_capsule);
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
        AttachCapsuleJerseyNumbers(collisionRadius);
        _rig = allowRig ? ContactRig.Attach(_contactPivot, uniform, initial.PlayerId.Value) : null;
        _rig?.SetStride(_roleLabel);
        ApplyVisualDimensions();
        AttachRigJerseyNumbers();
        if (_rig is not null)
        {
            StadiumPresentation.AttachHelmetLogos(_rig.Model, uniform);
        }

        foreach (Label3D label in _frontJerseyLabels.Concat(_backJerseyLabels))
        {
            StadiumPresentation.StyleJerseyNumber(label, uniform);
        }

        // Distinct non-color-only ground cues:
        // - Controlled player: inner solid ring + forward chevron triangle.
        // - Ball carrier: outer ring + 4 cardinal diamond pips.
        _controlledRingMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(ControlledCyan, 0.88f)
        };
        _controlledChevronMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            CullMode = BaseMaterial3D.CullModeEnum.Disabled,
            AlbedoColor = new Color(ControlledCyan, 0.96f)
        };
        _controlledIndicator = new Node3D
        {
            Name = "ActorControlledRing",
            Position = new Vector3(0f, 0.034f, 0f),
            Visible = false
        };
        _controlledIndicator.AddChild(new MeshInstance3D
        {
            Name = "Ring",
            Mesh = new TorusMesh { InnerRadius = 0.54f, OuterRadius = 0.65f, Rings = 28, RingSegments = 8 },
            Scale = new Vector3(1f, 0.22f, 1f),
            MaterialOverride = _controlledRingMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        _controlledIndicator.AddChild(new MeshInstance3D
        {
            Name = "Chevron",
            Mesh = BuildForwardChevronMesh(),
            MaterialOverride = _controlledChevronMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        _controlledIndicator.AddChild(_controlledStamina.Root);
        _root.AddChild(_controlledIndicator);

        _carrierMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color(CarrierGold, 0.94f)
        };
        _carrierIndicator = new Node3D
        {
            Name = "BallCarrierRing",
            Position = new Vector3(0f, 0.028f, 0f),
            Visible = false
        };
        _carrierIndicator.AddChild(new MeshInstance3D
        {
            Name = "CarrierOuterRing",
            Mesh = new TorusMesh { InnerRadius = 0.78f, OuterRadius = 0.88f, Rings = 32, RingSegments = 8 },
            Scale = new Vector3(1f, 0.22f, 1f),
            MaterialOverride = _carrierMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        });
        var pipMesh = new BoxMesh { Size = new Vector3(0.16f, 0.025f, 0.16f), Material = _carrierMaterial };
        (float x, float z)[] cardinals = [(0f, 0.94f), (0f, -0.94f), (0.94f, 0f), (-0.94f, 0f)];
        for (int p = 0; p < cardinals.Length; p++)
        {
            _carrierIndicator.AddChild(new MeshInstance3D
            {
                Name = $"CarrierDiamond{p}",
                Position = new Vector3(cardinals[p].x, 0.01f, cardinals[p].z),
                RotationDegrees = new Vector3(0f, 45f, 0f),
                Mesh = pipMesh,
                CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
            });
        }

        _root.AddChild(_carrierIndicator);

        // Broadcast name tag: a bold uppercase surname on a rounded dark plate whose bottom rule takes the tag's
        // colour (gold carrier, yellow controlled, amber/red when tired). It draws over bodies so the carrier's name
        // never disappears behind a pile, and the plate is the label's child so hiding the label hides both.
        _label = new Label3D
        {
            Text = _identity,
            Position = new Vector3(0, _height + 0.56f, 0),
            Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
            Font = UiTheme.Heading,
            PixelSize = NameTagPixelSize,
            FontSize = NameTagFontSize,
            Uppercase = true,
            OutlineSize = 4,
            OutlineModulate = new Color(0.02f, 0.03f, 0.05f, 0.85f),
            Modulate = Colors.White,
            NoDepthTest = true,
            RenderPriority = 2
        };
        _namePlate = BillboardPlate.Create("NamePlate");
        _label.AddChild(_namePlate);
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
        UpdateJerseyLabelsText();
        UpdateModelVisibility();
        UpdateBarLayout();
    }

    public static Dictionary<PlayerId, ContactActor> FindInScene(Node3D scene)
    {
        ArgumentNullException.ThrowIfNull(scene);
        var found = new Dictionary<PlayerId, ContactActor>(22);
        foreach (Node child in scene.GetChildren())
        {
            if (child is Node3D node && RootRegistry.TryGetValue(node, out ContactActor? actor))
            {
                found[actor.PlayerId] = actor;
            }
        }

        return found;
    }

    public Node3D Root => _root;

    /// <summary>Where the body is drawn standing: the committed spot plus any offset a block or tackle gives it.</summary>
    internal Vector3 BodyPosition => _contactPivot.GlobalPosition;
    public PlayerId PlayerId { get; }
    public float CollisionRadius { get; }
    public float Height => _height;
    public Vector3 ModelVisualScale => _rig?.Model.Scale ?? Vector3.Zero;
    public Vector3 CapsuleVisualScale => _capsuleBody.Scale;
    public float VisualBuild => _rig?.Build ?? ComputeVisualBodyProfile(_roleLabel, CollisionRadius).Build;
    public bool HasRig => _rig is not null;
    public bool ShowingRig => _rig?.Visible == true;
    public PlayerHands? Hands => _capsuleMode ? null : _rig?.Hands;
    public BodyPolishModifier? BodyPolish => _capsuleMode ? null : _rig?.BodyPolish;
    internal FootworkModifier? Footwork => _capsuleMode ? null : _rig?.Footwork;
    internal ActionLayerModifier? Layer => _capsuleMode ? null : _rig?.Layer;

    /// <summary>Plays the upper half of a clip over whatever his legs are doing.</summary>
    internal bool PlayLayer(string clip, LayerMask mask, float seekSeconds = 0f, float blendIn = 0.1f, float blendOut = 0.16f,
        float speed = 1f, float? end = null, bool stride = false) =>
        !OnGround && !InTackle && _rig?.PlayLayer(clip, mask, seekSeconds, blendIn, blendOut, speed, end, stride) == true;
    public string RigSource => _rig?.Source ?? "capsule";
    public string? PlayingClip => _rig?.Playing;
    internal string? LayerClip => _rig?.Layer?.Playing;
    internal void StopLayer(float seconds) => _rig?.Layer?.Stop(seconds);

    /// <summary>He stands with his left foot behind the right.</summary>
    internal bool LeftFootBack => _rig?.LeftFootBack == true;
    public string? LastStartedClip => _rig?.LastStartedClip;
    internal string? StateClip => _rig?.StateClip;
    internal Color UniformColorForCheck => _uniform;
    internal Transform3D ContactVisualTransform => _contactPivot.Transform;
    public bool InPairedFinish => _pairedFinish;
    public bool InPhysicsTackle => _physicsTackle;

    /// <summary>The body belongs to a <see cref="TackleFollowThrough"/>, live or after the down.</summary>
    public bool InTackle => _physicsTackle || _tackleContact;

    /// <summary>Which arm holds the ball. The simulation has no such fact, so the presentation chooses and keeps it.</summary>
    public bool BallInLeftArm
    {
        get => _rig?.Hands?.LeftTuck ?? _ballInLeftArm;
        set
        {
            _ballInLeftArm = value;
            if (_rig?.Hands is { } hands)
            {
                hands.LeftTuck = value;
            }
        }
    }

    private bool _ballInLeftArm;

    /// <summary>Body mass the presentation tackle weighs momentum with, in kilograms.</summary>
    public float MassKilograms { get => _mass; set => _mass = Mathf.Clamp(float.IsFinite(value) ? value : 98f, 60f, 180f); }

    /// <summary>Remembers the pose as drawn so a tackle can start from it. On for players near the ball.</summary>
    public void SetPoseTracking(bool track)
    {
        if (_rig?.Ragdoll is { } ragdoll)
        {
            ragdoll.Tracking = track && !_capsuleMode;
        }
    }

    /// <summary>His own strength, 0..1, when it is known; otherwise his position group stands in for it.</summary>
    internal float? Strength { get; set; }

    /// <summary>This player as the tackle solver sees him: committed motion, build, and strength.</summary>
    public TackleAthlete Athlete(PlayerSnapshot pose, float balance)
    {
        Vector3 velocity = PracticeField.Point(pose.VelocityMetersPerSecond);
        (float strength, float skill) = TackleSelection.RoleStrength(_roleLabel);
        return new TackleAthlete(TackleSelection.Flat(_root.GlobalPosition), TackleSelection.Flat(velocity),
            TackleSelection.Flat(_root.GlobalBasis.Z).Normalized(), _mass, _height, Strength ?? strength, Mathf.Clamp(balance, 0f, 1f), skill);
    }

    /// <summary>
    /// Hands this body to a tackle that is still being played: the clips keep running but are only sampled, and the
    /// solver's pose is what is drawn. The player is not down, and the committed root still leads.
    /// </summary>
    public void BeginTackleContact(bool leftTuck)
    {
        _tackleContact = true;
        _impactAge = 1f;
        ClearEngagementPose();
        if (_rig?.Hands is { } hands)
        {
            hands.LeftTuck = leftTuck;
            hands.InPhysicsTackle = true;
            hands.SetContact(null, ContactGrip.None);
        }

        _rig?.BeginTackleContact();
    }

    /// <summary>Leaves a live tackle on his feet: the solved pose rides along and melts into his own animation.</summary>
    public void EndTackleContact(float fadeSeconds)
    {
        if (!_tackleContact || _physicsTackle)
        {
            return;
        }

        _tackleContact = false;
        _contactPivot.Transform = Transform3D.Identity;
        _capsule.Transform = Transform3D.Identity;
        if (_rig?.Hands is { } hands)
        {
            hands.InPhysicsTackle = false;
        }

        _rig?.EndTackleContact(_root, fadeSeconds);
    }

    /// <summary>Plays the clip a tackle's muscles follow. Falls back when the asset has no such clip.</summary>
    public void PlayTackleClip(string clip, float seekSeconds, float blendSeconds, float speed, string fallback) =>
        _rig?.PlayTackleClip(clip, seekSeconds, blendSeconds, speed, fallback);

    public void SetTackleClipSpeed(float speed) => _rig?.SetTackleClipSpeed(speed);

    public bool TackleClipFinished(float marginSeconds) => _rig?.TackleClipFinished(marginSeconds) ?? false;

    /// <summary>Advances the followed clip and returns its time and its pose at the committed root, unmodified.</summary>
    public float SampleTackleClip(float seconds, Vector3[] landmarks)
    {
        float time = _rig?.AdvanceTackleClip(seconds) ?? 0f;
        CaptureLiveRagdollPose().CopyTo(landmarks);
        if (_rig?.Ragdoll is not null)
        {
            // The pivot carries the drawn body away from the root; the clip is wanted where the root stands.
            Transform3D home = _root.GlobalTransform * _contactPivot.GlobalTransform.AffineInverse();
            for (int i = 0; i < landmarks.Length; i++)
            {
                landmarks[i] = home * landmarks[i];
            }
        }

        return time;
    }

    /// <summary>
    /// The pose last drawn and how fast each landmark was moving in it, so contact neither snaps the body to its raw
    /// clip nor stops a swinging limb. Returns the direction the torso faces.
    /// </summary>
    public Vector3 CaptureTackleStart(Vector3[] position, Vector3[] velocity, Vector3 rootVelocity)
    {
        if (_rig?.Ragdoll is { } ragdoll && ragdoll.TryDrawnPose(out TackleBodyPose drawn, out TackleBodyPose before,
                out float seconds) && drawn.IsFinite())
        {
            drawn.CopyTo(position);
            if (seconds > 1e-4f && before.IsFinite())
            {
                before.CopyTo(velocity);
                for (int i = 0; i < position.Length; i++)
                {
                    Vector3 limb = (position[i] - velocity[i]) / seconds - rootVelocity;
                    velocity[i] = rootVelocity + limb.LimitLength(9f);
                }

                return drawn.TorsoForward;
            }

            Array.Fill(velocity, rootVelocity);
            return drawn.TorsoForward;
        }

        TackleBodyPose live = CaptureLiveRagdollPose();
        live.CopyTo(position);
        Array.Fill(velocity, rootVelocity);
        return live.TorsoForward;
    }
    public IReadOnlyCollection<string> Clips => _rig?.Clips ?? Array.Empty<string>();
    public IReadOnlyCollection<string> UnboundClips => _rig?.UnboundClips ?? Array.Empty<string>();
    public bool Selected => _selected;
    public bool DebugVisible => _debugVisible;
    public int JerseyNumber => _jerseyNumber;
    public string RoleLabel => _roleLabel;
    public float Stamina => _stamina;
    public bool IsBallCarrier => _isBallCarrier;
    public bool ControlledRingVisible => _controlledIndicator.Visible;
    internal float ControlledStaminaShown => _controlledStamina.Shown;
    public bool CarrierRingVisible => _carrierIndicator.Visible;
    public string IdentityText => _label.Text;
    public bool IdentityVisible => _label.Visible;
    public string FrontJerseyText => _frontJerseyLabels.Count > 0 ? _frontJerseyLabels[0].Text : string.Empty;
    public string BackJerseyText => _backJerseyLabels.Count > 0 ? _backJerseyLabels[0].Text : string.Empty;
    public ActorRosterIdentity? RosterIdentity => _rosterIdentity;

    public void SetRosterIdentity(ActorRosterIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        _rosterIdentity = identity;
        _jerseyNumber = identity.RosterPlayer.JerseyNumber;
        _roleLabel = identity.RoleLabel;
        _rig?.SetStride(_roleLabel);
        _stamina = Math.Clamp(identity.Stamina, 0f, 1f);
        _controlledStamina.SetStamina(_stamina);
        _identity = identity.FormatOverheadText(isControlled: false, isBallCarrier: false);
        ApplyVisualDimensions();
        UpdateJerseyLabelsText();
        RefreshIdentityDisplay();
    }

    public void SetJerseyNumber(int jerseyNumber, string? displayIdentity = null, string? roleLabel = null)
    {
        _jerseyNumber = Math.Clamp(jerseyNumber, 0, 99);
        if (!string.IsNullOrWhiteSpace(roleLabel))
        {
            _roleLabel = roleLabel;
            ApplyVisualDimensions();
        }

        if (!string.IsNullOrWhiteSpace(displayIdentity))
        {
            _identity = displayIdentity;
        }

        UpdateJerseyLabelsText();
        RefreshIdentityDisplay();
    }

    private void ApplyVisualDimensions()
    {
        VisualBodyProfile profile = ComputeVisualBodyProfile(_roleLabel, CollisionRadius);
        _capsuleBody.Scale = new Vector3(profile.WidthScale, _height / 1.85f, profile.DepthScale);
        _rig?.SetDimensions(_height, CollisionRadius, profile);
        if (_rig?.Hands is { } hands)
        {
            hands.Passer = _roleLabel.Trim().Equals("QB", StringComparison.OrdinalIgnoreCase);
        }
    }

    internal readonly record struct VisualBodyProfile(float Build, float WidthScale, float DepthScale, float PadBoost);

    internal static VisualBodyProfile ComputeVisualBodyProfile(string? roleLabel, float radiusMeters)
    {
        float rawBuild;
        float padBoost;
        float baseWidth;
        float baseDepth;
        switch ((roleLabel ?? string.Empty).Trim().ToUpperInvariant())
        {
            case "C" or "G" or "T" or "OL" or "OT" or "OG" or "OC" or "LS" or "BLOCKER":
                rawBuild = 0.96f;
                padBoost = 0.22f;
                baseWidth = 1.11f;
                baseDepth = 1.06f;
                break;
            case "DT" or "NT" or "DE" or "DL" or "RUSHER":
                rawBuild = 0.88f;
                padBoost = 0.19f;
                baseWidth = 1.09f;
                baseDepth = 1.05f;
                break;
            case "LB" or "MLB" or "ILB" or "OLB" or "TE" or "FB":
                rawBuild = 0.44f;
                padBoost = 0.12f;
                baseWidth = 1.05f;
                baseDepth = 1.025f;
                break;
            case "RB" or "HB" or "CARRIER":
                rawBuild = 0.28f;
                padBoost = 0.08f;
                baseWidth = 1.035f;
                baseDepth = 1.02f;
                break;
            case "WR" or "CB" or "S" or "FS" or "SS" or "DB" or "KR" or "PR":
                rawBuild = -0.64f;
                padBoost = 0f;
                baseWidth = 0.955f;
                baseDepth = 0.975f;
                break;
            case "QB" or "K" or "PK" or "P" or "H":
                rawBuild = 0f;
                padBoost = 0f;
                baseWidth = 1f;
                baseDepth = 1f;
                break;
            default:
                float fallback = StadiumPresentation.BuildFromRadius(radiusMeters);
                return new VisualBodyProfile(
                    fallback,
                    1f + 0.09f * fallback,
                    1f + 0.045f * fallback,
                    MathF.Max(0f, fallback) * 0.16f);
        }

        float variety = StadiumPresentation.BuildVariety;
        float build = Mathf.Clamp(rawBuild * variety, -1f, 1f);
        float width = 1f + (baseWidth - 1f) * variety;
        float depth = 1f + (baseDepth - 1f) * variety;
        return new VisualBodyProfile(build, width, depth, padBoost * variety);
    }

    public void SetCueState(bool isControlled, bool showControlledGroundRing, bool isBallCarrier,
        float? stamina = null, Color? controlledAccent = null, float? wear = null,
        PlayerConditionBand? conditionBand = null)
    {
        _selected = isControlled;
        _showControlledGroundRing = showControlledGroundRing;
        _isBallCarrier = isBallCarrier;
        if (stamina is { } s && float.IsFinite(s))
        {
            _stamina = Math.Clamp(s, 0f, 1f);
            if (_rosterIdentity is not null)
            {
                _rosterIdentity = _rosterIdentity with
                {
                    Stamina = _stamina,
                    Wear = wear is { } w && float.IsFinite(w) ? Math.Clamp(w, 0f, 1f) : _rosterIdentity.Wear,
                    ConditionBand = conditionBand ?? _rosterIdentity.ConditionBand
                };
            }
        }

        _controlledIndicator.Visible = isControlled && showControlledGroundRing;
        _controlledStamina.SetStamina(_stamina);
        if (_controlledIndicator.Visible && controlledAccent is { } accent)
        {
            _controlledRingMaterial.AlbedoColor = new Color(accent, 0.88f);
            _controlledChevronMaterial.AlbedoColor = new Color(accent, 0.96f);
        }

        _carrierIndicator.Visible = isBallCarrier;
        RefreshIdentityDisplay();
    }

    public void SetSelected(bool selected)
    {
        _selected = selected;
        _controlledIndicator.Visible = selected && _showControlledGroundRing;
        RefreshIdentityDisplay();
    }

    public void ShowIdentity(bool visible)
    {
        _identityRequestedVisible = visible;
        RefreshIdentityDisplay();
    }

    /// <summary>Presentation-only master switch for the floating name label (cutaway cameras hide it).</summary>
    public void SetIdentitySuppressed(bool suppressed)
    {
        _identitySuppressed = suppressed;
        RefreshIdentityDisplay();
    }

    private void RefreshIdentityDisplay()
    {
        _label.Visible = !_identitySuppressed && (_identityRequestedVisible || _isBallCarrier || _selected);
        // GF-09: name only. Number, star and stamina percentage live in the player card; the carrier ring and the
        // label colour still mark the carrier and the controlled player.
        _label.Text = _rosterIdentity?.LastName ?? _identity;
        _label.Modulate = _isBallCarrier ? CarrierGold
            : _selected ? new Color("#fff396")
            : _stamina <= 0.28f ? new Color("#ff8f8f")
            : _stamina <= 0.55f ? new Color("#ffd39c")
            : Colors.White;
        if (_label.Visible)
        {
            BillboardPlate.FitTag(_namePlate, _label, _isBallCarrier || _selected || _stamina <= 0.55f
                ? _label.Modulate
                : new Color(1f, 1f, 1f, 0.55f));
        }
    }

    private const int NameTagFontSize = 44;
    private const float NameTagPixelSize = 0.005f;

    private void AttachCapsuleJerseyNumbers(float collisionRadius)
    {
        float zFront = collisionRadius + 0.015f;
        Label3D front = CreateJerseyLabel(new Vector3(0f, 1.12f, zFront), facingFront: true, pixelSize: 0.0085f);
        Label3D back = CreateJerseyLabel(new Vector3(0f, 1.14f, -zFront), facingFront: false, pixelSize: 0.0095f);
        _capsuleBody.AddChild(front);
        _capsuleBody.AddChild(back);
        _frontJerseyLabels.Add(front);
        _backJerseyLabels.Add(back);
    }

    private ShaderMaterial? _jerseyPrint;

    private void AttachRigJerseyNumbers()
    {
        // Prefer numerals printed into the jersey fabric; floating labels remain the fallback for older assets.
        if (_rig is not null && StadiumPresentation.PrintJersey(_rig.Model, _uniform, _jerseyNumber) is { } print)
        {
            _jerseyPrint = print;
            return;
        }

        if (_rig is null || !_rig.TryGetChestAttachmentData(out Skeleton3D skeleton, out int chestBone,
                out Transform3D chestInModel, out float frontZ, out float backZ, out float chestY))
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
        var frontInModel = new Transform3D(Basis.Identity, new Vector3(0f, chestY, frontZ));
        var backInModel = new Transform3D(new Basis(Vector3.Up, Mathf.Pi), new Vector3(0f, chestY + 0.02f, backZ));
        Label3D front = CreateJerseyLabel(Vector3.Zero, facingFront: true, pixelSize: 0.0072f);
        front.Transform = invChest * frontInModel;
        Label3D back = CreateJerseyLabel(Vector3.Zero, facingFront: false, pixelSize: 0.0082f);
        back.Transform = invChest * backInModel;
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
        DoubleSided = false,
        NoDepthTest = false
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

    private static ArrayMesh BuildForwardChevronMesh()
    {
        var mesh = new ArrayMesh();
        var vertices = new Vector3[]
        {
            new(-0.20f, 0.01f, 0.70f),
            new(0.20f, 0.01f, 0.70f),
            new(0.0f, 0.01f, 1.02f)
        };
        var arrays = new Godot.Collections.Array();
        arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex] = vertices;
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        return mesh;
    }

    public void UpdatePose(PlayerSnapshot from, PlayerSnapshot to, float alpha)
    {
        Vector3 a = PracticeField.Point(from.PositionMeters);
        Vector3 b = PracticeField.Point(to.PositionMeters);
        _root.Position = a.Lerp(b, alpha) + _handoffOffset;
        _root.Rotation = new Vector3(0, PracticeView.InterpolateYaw(from.HeadingRadians, to.HeadingRadians, alpha), 0);
    }

    public void UpdateMotion(PracticeMotion motion, bool snap) => _rig?.UpdateLocomotion(motion, snap);

    /// <summary>
    /// Starts the held state loop (a stance <see cref="ApplyState"/> chose) when nothing else drives locomotion, such
    /// as a held pre-snap. A rig already playing its state, or busy with a one-shot, is left alone. Presentation only.
    /// </summary>
    public void SettleIntoState()
    {
        if (_rig is { StateClip: { } state, HasActiveOneShot: false } rig && rig.Playing != state)
        {
            rig.UpdateLocomotion(default, snap: false);
        }
    }

    /// <summary>
    /// A rebuilt presentation actor standing where <paramref name="previous"/> stood picks up its gait loop, stride
    /// phase and lean instead of restarting them. Presentation only; a no-op for capsules or busy actors.
    /// </summary>
    public void ContinueAnimationFrom(ContactActor previous)
    {
        if (_rig is not null && previous._rig is not null && !previous.OnGround && !OnGround)
        {
            _rig.ContinueFrom(previous._rig);
        }
    }

    public void SetPaused(bool paused)
    {
        _externalPaused = paused;
        _rig?.SetPaused(paused || _capsuleMode);
    }

    public void Reset()
    {
        _root.Position -= _handoffOffset;
        _handoffOffset = Vector3.Zero;
        _handoffStart = Vector3.Zero;
        _handoffElapsed = 0;
        _handoffDuration = HandoffSeconds;
        _handoffStart = Vector3.Zero;
        _downed = false;
        _laidOut = false;
        _rises = null;
        _finishingTackle = false;
        _pairedFinish = false;
        _physicsTackle = false;
        _tackleContact = false;
        _ballInLeftArm = false;
        _impactAge = 1f;
        ClearEngagementPose();
        _capsuleFall = 0f;
        _contactPivot.Transform = Transform3D.Identity;
        _capsule.Transform = Transform3D.Identity;
        _stumbleLatch = false;
        _wasWrapped = false;
        _downedClip = ContactAnimationPlan.Grounded;
        _status = ContactStatus.Open;
        _balance = 1;
        _specialStance = null;
        _linePose = null;
        _pendingReaction = null;
        ClearCapsuleReaction();
        _lastDebugStatus = (ContactStatus)(-1);
        _lastDebugBalanceRounded = -1;
        _rig?.Reset();
        UpdateDebugText();
    }

    public void ApplyState(PlayerContactSnapshot contact, bool protect, bool isCarrier,
        EngagementSnapshot? engagement, bool lineBattleBlocker, bool lineBattleRusher, float speed,
        bool preSnapReady = false)
    {
        _status = contact.Status;
        _balance = Mathf.Clamp(contact.Balance, 0, 1);
        bool downed = contact.Status == ContactStatus.Downed;
        bool wrapping = contact.Status == ContactStatus.Wrapping;
        bool wrapped = contact.Status == ContactStatus.Wrapped;
        if (_tackleContact && !downed)
        {
            // A live tackle drives the whole body; the states below would only fight it for the clip player.
            _wasWrapped = wrapped;
            UpdateDebugText();
            return;
        }

        if (_laidOut)
        {
            return;
        }

        if (contact.Status == ContactStatus.Floored)
        {
            // The fall and the rise each run their course; no state may be laid over them.
            _wasWrapped = false;
            UpdateDebugText();
            return;
        }

        _rig?.SetWrappingSustain(wrapping && !_finishingTackle);
        if (engagement is null && _rig?.ActiveOneShot == ContactAnimationPlan.BlockEngage)
        {
            _rig.CancelOneShot(ContactAnimationPlan.BlockEngage);
        }

        if (downed)
        {
            if (!_downed && !_physicsTackle)
            {
                _downed = true;
                _rig?.PlayOneShot(ContactAnimationPlan.FallForward, 0, 0.08f);
            }

            if (!_pairedFinish && !_physicsTackle)
            {
                _rig?.SetState(_downedClip);
            }
        }
        else if (!_finishingTackle)
        {
            if (_downed)
            {
                _downed = false;
                _downedClip = ContactAnimationPlan.Grounded;
                _rig?.PlayOneShot(ContactAnimationPlan.GetUp, 0, 0.12f);
            }

            string? state = null;
            float stateSpeed = 1;
            FootworkStyle? feet = null;
            if (isCarrier && (protect || wrapped || wrapping))
            {
                state = ContactAnimationPlan.CarryProtect;
            }
            else if (_linePose is { } line && _rig?.HasClip(line.Clip) == true)
            {
                state = line.Clip;
                stateSpeed = line.Speed;
                feet = line.Feet;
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
                        EngagementLeverage.DefenderAdvantage => 1.08f,
                        EngagementLeverage.Neutral => 0.94f,
                        _ => 0.84f
                    };
                }
                else if (active.Blocker == PlayerId)
                {
                    state = ContactAnimationPlan.BlockDrive;
                    stateSpeed = active.Leverage switch
                    {
                        EngagementLeverage.BlockerAdvantage => 1.08f,
                        EngagementLeverage.Neutral => 0.94f,
                        _ => 0.84f
                    };
                }
            }
            else if (_specialStance is { } special && speed < 0.35f && _rig?.HasClip(special) == true)
            {
                state = special;
            }
            else if (lineBattleBlocker && speed < 1.2f)
            {
                state = LineStance ?? ContactAnimationPlan.OffensiveLineStance;
            }
            else if (lineBattleRusher && speed < 1.2f)
            {
                state = LineStance ?? ContactAnimationPlan.DefensiveLineStance;
            }
            else if (preSnapReady && speed < 0.35f && _rig is { } rig)
            {
                // Each position sets its own stance; the quarterback's depends on where he takes the snap.
                string? stance = LineStance ?? ContactAnimationPlan.PreSnapStance(_roleLabel);
                state = stance is not null && rig.HasClip(stance) ? stance
                    : rig.HasClip("PreSnap") ? "PreSnap"
                    : null;
            }

            _rig?.SetState(state, stateSpeed);
            _rig?.Footwork?.Set(feet);
        }
        else
        {
            _rig?.Footwork?.Set(null);
        }

        if (downed)
        {
            _rig?.Footwork?.Clear();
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

    /// <summary>
    /// Keeps the name tag over the body: at standing height on the feet, and low over the resting body (wherever a
    /// tackle carried it) while the player is on the turf, so a sacked or piled-up carrier's name never floats a
    /// metre above an empty spot. Eased so the tag glides rather than pops. Presentation only.
    /// </summary>
    public void PlaceNameTag()
    {
        if (!_label.Visible)
        {
            return;
        }

        Vector3 target = new(0f, _height + 0.56f, 0f);
        if (OnGround)
        {
            (Vector3 offset, _) = RestingBody();
            Vector3 local = _root.GlobalBasis.Inverse() * offset;
            target = new Vector3(local.X, GroundedNameTagHeight, local.Z);
        }

        _label.Position = _label.Position.Lerp(target, 0.2f);
    }

    private const float RiseHomeSeconds = 1.1f;
    private float _riseSeconds;
    private const float GroundedNameTagHeight = 1.05f;

    public void SetVisualYawTarget(float radians) => _rig?.SetVisualYawTarget(radians);

    /// <summary>
    /// Squares the whole body (rig or capsule) toward a committed engagement opponent and leans it from the feet.
    /// Presentation only: the authoritative root, position and heading are untouched. Zero releases the pose.
    /// </summary>
    /// <param name="apart">World offset that keeps two drawn bodies an arm's length apart where the committed spots
    /// are closer than two torsos can stand.</param>
    /// <param name="apartSpeed">How fast he is moved there, metres a second; a hand in the chest does it quicker than a block.</param>
    public void SetEngagementPose(float yawRadians, float leanRadians, Vector3 apart = default, float apartSpeed = 1.6f)
    {
        _engageOffsetSpeed = apartSpeed;
        _engageYawTarget = float.IsFinite(yawRadians) ? yawRadians : 0f;
        _engageLeanTarget = float.IsFinite(leanRadians) ? leanRadians : 0f;
        _engageOffsetTarget = apart.IsFinite() ? (apart with { Y = 0f }).LimitLength(0.45f) : Vector3.Zero;
    }

    /// <summary>What this player is doing on the line of scrimmage, or null when nothing there concerns him.</summary>
    internal void SetLinePose(LinePose? pose) => _linePose = pose;

    internal LinePose? LinePoseForCheck => _linePose;

    /// <summary>The stance this lineman takes before the snap; null is the three-point stance of his side of the ball.</summary>
    internal string? LineStance { get; set; }

    /// <summary>
    /// Plays an upper-body action over whatever his feet are doing in the block. Returns false when the library lacks
    /// it or another action still has to finish.
    /// </summary>
    internal bool PlayLineAction(string clip, float blendSeconds = 0.07f, float speed = 1f, bool interrupt = false,
        float seekSeconds = 0f)
    {
        if (_rig is not { } rig || !rig.HasClip(clip) || OnGround || InTackle || !interrupt && rig.HasActiveOneShot)
        {
            return false;
        }

        rig.PlayOneShot(clip, seekSeconds, blendSeconds, speed, restart: true, allowEarlyExit: false);
        return true;
    }

    internal bool HasReceivingClips => _rig is { Layer: not null } rig && rig.HasClip("CatchOverShoulder");

    /// <summary>A catch, a spin or a leap: an action that takes his legs as well.</summary>
    internal void PlayBodyClip(string clip, float seekSeconds, float blendSeconds, float speed = 1f)
    {
        if (_rig is { } rig && rig.HasClip(clip) && !OnGround && !InTackle)
        {
            rig.Layer?.Stop(0.08f);
            rig.PlayOneShot(clip, MathF.Max(0f, seekSeconds), blendSeconds, speed, restart: true, allowEarlyExit: false);
        }
    }

    internal bool HasClip(string clip) => _rig?.HasClip(clip) == true;

    /// <summary>Lets go of a one-shot before it is over, for whatever he is doing underneath to take back.</summary>
    internal void EndClip(string clip) => _rig?.CancelOneShot(clip);

    /// <summary>The action has reached the moment it was timed to: from here it runs at its own pace.</summary>
    internal void ContinueClip(string clip, float seconds) => _rig?.TryContinueThrow(clip, MathF.Max(seconds, ClipSeconds), float.MaxValue);

    internal void SeekClip(string clip, float seconds) => _rig?.TryContinueThrow(clip, MathF.Max(0f, seconds), float.MaxValue);

    /// <summary>He throws, and carries, with his left.</summary>
    internal bool LeftHanded { get => _leftHanded ?? _rosterIdentity?.RosterPlayer.LeftHanded ?? false; set => _leftHanded = value; }

    private bool? _leftHanded;

    /// <summary>How the clip he is in has him holding the ball, or null when the clip has nothing to say about it.</summary>
    internal BallHold? Holding
    {
        get
        {
            (string? clip, float at) = ContactAnimationPlan.HoldsBall(LayerClip) ? (LayerClip, Layer!.Time) : (PlayingClip, ClipSeconds);
            return !ContactAnimationPlan.HoldsBall(clip) || ClipMarkers.Find(clip, "Tucked") is { } tucked && at >= tucked && !OnGround
                ? null
                : new BallHold(BallInHand.TwoHands(clip, at), ClipMarkers.Knows(clip) && ClipMarkers.Find(clip, "Exchange") is not null
                    ? ExchangeMotion.LeadsLeft(clip!) : ContactAnimationPlan.PuntsBall(clip!) ? clip!.EndsWith("Left", StringComparison.Ordinal) : LeftHanded,
                    BallInHand.Loose(clip, at));
        }
    }

    /// <summary>Moves his clips on by hand when nothing is being drawn to do it.</summary>
    internal void AdvanceClipsUndrawn(double seconds) => _rig?.AdvanceClipsUndrawn(seconds);

    internal float ClipSeconds => (float)(_rig?.ClipPosition ?? 0);

    // How fast a body takes up a change of speed the simulation makes in one tick.
    private const float InertiaRate = 11f;
    private Vector3 _inertia;
    private Vector3 _inertiaVelocity;
    private float _engageOffsetSpeed = 1.6f;

    /// <summary>
    /// The committed root changed speed at once; the drawn body carries on along its old line and is brought round over a
    /// step. It never strays more than a hand's breadth or two, and always ends up back on the root.
    /// </summary>
    internal void AbsorbImpulse(Vector3 change)
    {
        if (change.IsFinite() && !InTackle && !OnGround)
        {
            _inertiaVelocity = (_inertiaVelocity - (change with { Y = 0f })).LimitLength(5f);
            _engagePosed = true;
        }
    }

    /// <summary>Off his feet by his own choice, diving for the ball or the line: there is nothing left to tackle.</summary>
    internal bool LaidOut => _rig is { } rig && ContactAnimationPlan.EndsOnTheGround(PlayingClip) &&
        rig.ClipPosition > (ContactAnimationPlan.IsDive(PlayingClip) ? 0.07 : 0.2);

    /// <summary>The play died while he was laid out for the ball: he is down like anybody else, and the after-play gets him up.</summary>
    internal void StayDownFromDive()
    {
        if (!_downed && !OnGround && ContactAnimationPlan.EndsOnTheGround(PlayingClip) && _rig is { ClipPosition: > 0.25 } rig)
        {
            _downed = true;
            _laidOut = true;
            _downedClip = ContactAnimationPlan.Grounded;
            rig.SetState(_downedClip);
        }
    }

    /// <summary>
    /// On the turf by his own choice, on the ball or going for a man's legs, with the play still alive round him. He lies in
    /// <paramref name="lies"/> until somebody gets him up.
    /// </summary>
    internal void GoDown(string clip, float seekSeconds, float blendSeconds, string lies, float speed = 1f, string? rises = null)
    {
        if (_rig is not { } rig || !rig.HasClip(clip) || InTackle)
        {
            return;
        }

        rig.Layer?.Stop(0.08f);
        rig.Footwork?.Set(null);
        rig.SetState(lies);
        if (PlayingClip != clip)
        {
            rig.PlayOneShot(clip, seekSeconds, blendSeconds, speed, restart: true, allowEarlyExit: false);
        }

        (_downed, _laidOut, _downedClip, _rises) = (true, true, lies, rises);
    }

    internal bool Lying => _downed && _laidOut;

    // How he gets up from where he put himself; the ordinary rise by default.
    private string? _rises;

    // On the turf of his own accord, or still in the air when the play ended; no tackle ever marked him down.
    private bool _laidOut;

    /// <summary>Turns the drawn body once around while his feet step under it; +1 turns to his left.</summary>
    internal void PlaySpin(float side, float seconds)
    {
        _spinSide = MathF.Sign(side);
        _spinSeconds = _spinRemaining = MathF.Max(0.2f, seconds);
    }

    private float SpinYaw() => _spinRemaining <= 0f ? 0f
        : _spinSide * Mathf.Tau * Mathf.SmoothStep(0f, 1f, 1f - _spinRemaining / _spinSeconds);

    /// <summary>
    /// Getting up in the middle of a play, his root stays where the simulation has it: the body starts the rise where
    /// it lay and is back on the root by the time he is on his feet.
    /// </summary>
    internal void RiseFrom(Vector3 offset, Vector3 facing)
    {
        _engageOffset = offset;
        _engageYaw = facing.LengthSquared() > 0.01f ? TackleSelection.SignedAngle(_root.GlobalBasis.Z, facing) : 0f;
        _engagePosed = true;
        _riseSeconds = RiseHomeSeconds;
    }

    private void ClearEngagementPose()
    {
        _riseSeconds = 0f;
        _engageYaw = _engageLean = _engageYawTarget = _engageLeanTarget = 0f;
        _engageOffset = _engageOffsetTarget = Vector3.Zero;
        _inertia = _inertiaVelocity = Vector3.Zero;
        _spinRemaining = 0f;
        _engagePosed = false;
    }

    /// <summary>A beaten blocker over-extends toward where the defender was and stumbles out of the block.</summary>
    public void PlayBeatenBlock(Vector3 lungeDirection)
    {
        if (_downed || _pairedFinish || _physicsTackle)
        {
            return;
        }

        _rig?.PlayOneShot(ContactAnimationPlan.Stumble, ContactAnimationPlan.StumbleImpactSeconds, 0.08f,
            restart: true, earlyExitSeconds: 0.42f);
        ApplyContactImpulse(lungeDirection, 3.2f);
    }

    public void PlayTackle(bool dive, bool protectFullClip = false, bool missed = false, bool power = false)
    {
        if (_rig is not { } rig)
        {
            return;
        }

        string clip = ContactAnimationPlan.TackleClip(dive, missed, power);
        if (!rig.HasClip(clip))
        {
            clip = ContactAnimationPlan.TackleClip(dive);
        }

        rig.PlayOneShot(clip, clip == ContactAnimationPlan.TackleMiss ? 0 : ContactAnimationPlan.TackleStartSeconds(dive),
            0.08f, restart: clip == ContactAnimationPlan.TackleMiss, allowEarlyExit: !protectFullClip);
    }

    public void PlayTackleFinish()
    {
        if (_finishingTackle)
        {
            return;
        }

        _finishingTackle = true;
        _rig?.SetWrappingSustain(false);
        if (PlayingClip == ContactAnimationPlan.TackleDive)
        {
            _rig?.MarkTackleDiveSettle(true);
            _rig?.SetState(ContactAnimationPlan.Grounded);
        }
        else
        {
            _rig?.PlayOneShot(ContactAnimationPlan.WrapDriveFinish, 0.18f, 0.07f,
                allowEarlyExit: false);
        }
    }

    public void StartPairedFinish(string clip, bool defender)
    {
        _pairedFinish = true;
        _downed = !defender;
        _finishingTackle = defender;
        _impactAge = 1f;
        _rig?.SetWrappingSustain(false);
        _rig?.SetState(null);
        if (_rig?.Hands is { } hands)
        {
            hands.LeftTuck = clip == ContactAnimationPlan.WrapDrivenDownRight;
        }

        _rig?.StartPairedFinish(clip);
    }

    public void SamplePairedFinish(Vector3 offset, float seconds)
    {
        _contactPivot.Position = _root.Basis.Inverse() * offset;
        _contactPivot.Rotation = Vector3.Zero;
        _rig?.SamplePairedFinish(seconds);
    }

    public TackleBodyPose CaptureLiveRagdollPose()
    {
        if (_rig?.Ragdoll is { } ragdoll)
        {
            return ragdoll.CaptureLivePose();
        }

        // Synthetic athletic standing pose for capsule-only fallback so physics still tumbles & slides cleanly.
        Transform3D xform = _root.GlobalTransform;
        float h = _height;
        Vector3 p(float x, float y, float z) => xform * new Vector3(x, y * (h / 1.914f), z);
        return new TackleBodyPose(
            pelvis: p(0f, 0.98f, 0f),
            hipL: p(0.125f, 0.98f, 0f),
            hipR: p(-0.125f, 0.98f, 0f),
            chest: p(0f, 1.56f, 0.04f),
            shoulderL: p(0.25f, 1.48f, 0.02f),
            shoulderR: p(-0.25f, 1.48f, 0.02f),
            head: p(0f, 1.77f, 0.05f),
            kneeL: p(0.14f, 0.55f, 0.04f),
            kneeR: p(-0.14f, 0.55f, -0.02f),
            ankleL: p(0.15f, 0.11f, -0.01f),
            ankleR: p(-0.15f, 0.11f, -0.05f),
            toeL: p(0.15f, 0.055f, 0.16f),
            toeR: p(-0.15f, 0.055f, 0.12f),
            elbowL: p(0.35f, 1.22f, 0.04f),
            elbowR: p(-0.35f, 1.22f, 0.04f),
            wristL: p(0.24f, 1.15f, 0.22f),
            wristR: p(-0.24f, 1.15f, 0.22f),
            torsoForward: xform.Basis.Z.Normalized(),
            spine: p(0f, 1.18f, 0.01f));
    }

    public void StartPhysicsTackle(bool defender, bool leftTuck)
    {
        _physicsTackle = true;
        _pairedFinish = true;
        _downed = !defender;
        _finishingTackle = defender;
        _impactAge = 1f;
        _rig?.SetWrappingSustain(false);
        _rig?.SetState(null);
        if (_rig?.Hands is { } hands)
        {
            hands.LeftTuck = leftTuck;
            hands.InPhysicsTackle = true;
            hands.SetContact(null, ContactGrip.None);
        }

        _rig?.StartPhysicsTackle();
    }

    public void ApplyPhysicsTacklePose(in TackleBodyPose pose)
    {
        _contactPivot.Position = _root.Basis.Inverse() * TackleSelection.Flat(pose.Pelvis - _root.GlobalPosition);
        _contactPivot.Rotation = Vector3.Zero;
        _rig?.ApplyPhysicsTacklePose(pose);

        // Drive capsule fallback smoothly from the simulated pelvis & spine orientation.
        Vector3 up = (pose.Chest - pose.Pelvis);
        if (up.LengthSquared() > 0.001f)
        {
            Vector3 localUp = (_root.Basis.Inverse() * up).Normalized();
            Vector3 localFwd = (_root.Basis.Inverse() * pose.TorsoForward).Normalized();
            Vector3 localX = localUp.Cross(localFwd);
            if (localX.LengthSquared() < 0.001f)
            {
                localX = Vector3.Right;
            }
            else
            {
                localX = localX.Normalized();
            }

            Vector3 orthoFwd = localX.Cross(localUp).Normalized();
            var capsuleBasis = new Basis(localX, localUp, orthoFwd).Orthonormalized();
            Vector3 localPelvis = _contactPivot.GlobalTransform.AffineInverse() * pose.Pelvis;
            Vector3 centerOffset = new(0f, _height * 0.50f, 0f);
            _capsule.Transform = new Transform3D(capsuleBasis, localPelvis - capsuleBasis * centerOffset);
        }
    }

    public void ApplyContactImpulse(Vector3 direction, float speed)
    {
        if (direction.LengthSquared() < 0.001f)
        {
            return;
        }

        _impactDirection = direction.Normalized();
        _impactSpeed = Mathf.Clamp(speed, 0f, 10f);
        _impactAge = 0f;
    }

    public void PlayTakedownFall()
    {
        if (!_downed)
        {
            _downed = true;
            _rig?.PlayOneShot(ContactAnimationPlan.FallForward, 0.10f, 0.07f, playbackScale: 1.16f);
        }

        if (!_pairedFinish)
        {
            _rig?.SetState(ContactAnimationPlan.Grounded);
        }
    }

    public void PlayCarrierMove(ContactActionKind move, float side, Vector3 cutDirection)
    {
        if (_tackleContact)
        {
            // Fighting out of a live wrap: the muscles take up the move, the grip decides how far it gets.
            if (ContactAnimationPlan.CarrierMoveClip(move, side) is { } struggle)
            {
                PlayTackleClip(struggle, 0f, 0.08f, 1f, ContactAnimationPlan.CarryProtect);
            }

            return;
        }

        if (ContactAnimationPlan.CarrierMoveClip(move, side) is { } clip && _rig?.HasClip(clip) == true)
        {
            _rig.PlayOneShot(clip, blend: 0.045, restart: true, allowEarlyExit: false);
            if (!ShowingRig && move is ContactActionKind.Juke or ContactActionKind.Spin)
            {
                ApplyContactImpulse(cutDirection, move == ContactActionKind.Juke ? 3f : 2f);
            }

            return;
        }

        switch (move)
        {
            case ContactActionKind.Juke:
                ApplyContactImpulse(cutDirection, 3f);
                break;
            case ContactActionKind.Spin:
                ApplyContactImpulse(cutDirection, 2f);
                _rig?.PlayOneShot(ContactAnimationPlan.BrokenTackle, 0, 0.05f, playbackScale: 1.25f, restart: true);
                break;
            case ContactActionKind.StiffArm:
                _rig?.PlayOneShot(ContactAnimationPlan.BlockShed, ContactAnimationPlan.BlockShedShedSeconds * 0.5f,
                    0.06f, playbackScale: 1.2f, restart: true);
                break;
            case ContactActionKind.Truck:
                _rig?.PlayOneShot(ContactAnimationPlan.BullRush, 0, 0.06f, playbackScale: 1.2f, restart: true);
                break;
            case ContactActionKind.Dive:
                _rig?.PlayOneShot(ContactAnimationPlan.TackleDive, ContactAnimationPlan.TackleDiveStartSeconds, 0.05f,
                    restart: true, allowEarlyExit: false);
                break;
        }
    }

    public void PlayCarrierGiveUp(ContactActionKind move)
    {
        if (move == ContactActionKind.Slide && _rig?.HasClip(ContactAnimationPlan.CarrierSlideDown) == true &&
            _rig.HasClip(ContactAnimationPlan.CarrierSlide))
        {
            _downedClip = ContactAnimationPlan.CarrierSlideDown;
        }
        else if (move != ContactActionKind.Dive || _rig?.HasClip(ContactAnimationPlan.CarrierDive) != true)
        {
            PlayTakedownFall();
            return;
        }

        // The committed slide/dive already started. Let its landing finish into the downed loop.
        _downed = true;
        _rig?.SetState(_downedClip);
    }

    public void PlayBrokenTackle(bool completedPowerMove = false, string clip = ContactAnimationPlan.BrokenTackle)
    {
        if (completedPowerMove && PlayingClip is ContactAnimationPlan.CarrierStiffArm or ContactAnimationPlan.CarrierTruck)
        {
            return;
        }

        if (clip == ContactAnimationPlan.BrokenTackle || _rig?.HasClip(clip) != true)
        {
            _rig?.PlayOneShot(ContactAnimationPlan.BrokenTackle,
                ContactAnimationPlan.BrokenTackleBreakSeconds, 0.06f, restart: true);
            return;
        }

        _rig.PlayOneShot(clip, 0.06f, 0.08f, restart: true, earlyExitSeconds: 0.42f);
    }

    /// <summary>A tackler left with nothing. A dive starts at its landing when he was already on the turf.</summary>
    public void PlayMiss(string clip, float seekSeconds = 0f)
    {
        if (_rig?.HasClip(clip) != true)
        {
            PlayTackle(dive: false, missed: true);
            return;
        }

        _rig.SetWrappingSustain(false);
        _rig.PlayOneShot(clip, seekSeconds, 0.09f, restart: true, allowEarlyExit: clip != ContactAnimationPlan.MissDive,
            earlyExitSeconds: 0.55f);
    }

    /// <summary>Knocked off stride; severity 0..1 picks a hitch, a stagger or a hand on the turf.</summary>
    public void PlayStumble(float severity, bool left)
    {
        string clip = severity < 0.4f ? ContactAnimationPlan.StumbleMinor
            : severity < 0.75f ? ContactAnimationPlan.Stumble : ContactAnimationPlan.StumbleSevere;
        clip = ContactAnimationPlan.Side(clip, left);
        bool known = _rig?.HasClip(clip) == true;
        _rig?.PlayOneShot(known ? clip : ContactAnimationPlan.Stumble,
            known && clip != ContactAnimationPlan.Stumble ? 0.03f : ContactAnimationPlan.StumbleImpactSeconds, 0.08f,
            restart: true);
    }

    public void PlayTackleRecoil()
    {
        if (_rig is { Playing: ContactAnimationPlan.TackleDive } diver &&
            diver.ClipPosition > ContactAnimationPlan.TackleDiveStartSeconds + 0.12f)
        {
            // Already airborne or down: the dive lands and rises through the get-up instead of snapping upright.
            return;
        }

        _rig?.SetWrappingSustain(false);
        _rig?.PlayOneShot(ContactAnimationPlan.Stumble, ContactAnimationPlan.StumbleImpactSeconds, 0.06f,
            restart: true);
    }

    public void PlayBlockEngage() => _rig?.PlayOneShot(ContactAnimationPlan.BlockEngage,
        ContactAnimationPlan.BlockEngageImpactSeconds, 0.1f);

    public void PlayBullRush() => _rig?.PlayOneShot(ContactAnimationPlan.BullRush,
        ContactAnimationPlan.BullRushContactSeconds, 0.1f);

    public void PlayBlockShed(Vector3 escapeDirection = default)
    {
        _rig?.PlayOneShot(ContactAnimationPlan.BlockShed, ContactAnimationPlan.BlockShedShedSeconds, 0.08f);
        if (!ShowingRig)
        {
            ApplyContactImpulse(escapeDirection, 3f);
        }
    }

    public void PlayCatchElevated() => _rig?.PlayOneShot(ContactAnimationPlan.CatchElevated,
        ContactAnimationPlan.CatchElevatedCatchSeconds, 0.1f);

    public void PlayCatch(float ballHeight, CatchKind kind = CatchKind.None)
    {
        (string clip, float contact) = ContactAnimationPlan.CatchClip(ballHeight, _height, kind,
            _rig?.HasClip("CatchLow") == true);
        if (clip == ContactAnimationPlan.CatchElevated)
        {
            PlayCatchElevated();
        }
        else
        {
            _rig?.PlayOneShot(clip, contact, clip == "CatchLow" ? 0.08 : 0.06,
                earlyExitSeconds: clip == "CatchLow" ? 0.75f : null);
        }
    }

    /// <summary>
    /// Starts the reach for a committed pass before it arrives, so the clip's hands-on-ball marker lands at the
    /// estimated arrival instead of the hands snapping to the ball on the catch tick. The later catch event keeps
    /// the running clip when it agrees. Returns true once the reach has started. Presentation only.
    /// </summary>
    public bool AnticipateCatch(float secondsToArrival, float ballHeight)
    {
        if (_rig is not { } rig || OnGround || !float.IsFinite(secondsToArrival) || secondsToArrival < 0)
        {
            return false;
        }

        (string clip, float contact) = ContactAnimationPlan.CatchClip(ballHeight, _height,
            hasLowClip: rig.HasClip("CatchLow"));
        if (secondsToArrival > contact || !rig.HasClip(clip) ||
            rig.ActiveOneShot is { } active && active != clip && !active.StartsWith("Catch", StringComparison.Ordinal))
        {
            return false;
        }

        if (rig.ActiveOneShot != clip)
        {
            rig.PlayOneShot(clip, contact - secondsToArrival, 0.12,
                earlyExitSeconds: clip == "CatchLow" ? 0.75f : null);
        }

        return true;
    }

    public void PlayHandoffTuck(Vector3? handoffPoint = null, bool isFake = false)
    {
        _rig?.PlayOneShot(ContactAnimationPlan.CarryProtect, 0.04f, 0.10, holdSeconds: 0.34f);
        Hands?.StartHandoffTuck(handoffPoint, isFake);
    }

    public void PlayHandoffGive()
    {
        if (_rig?.ActiveOneShot is { } clip && PassAnimationPlan.IsThrow(clip))
        {
            _rig.CancelOneShot(clip);
        }
    }

    /// <summary>
    /// A presentation stance held while this player stands still (holder, snapper, kicker or punter at the mark),
    /// ahead of the line and pre-snap stances. Null clears it; <see cref="Reset"/> clears it too.
    /// </summary>
    public void SetSpecialStance(string? clip) => _specialStance = clip;

    /// <param name="right">A left-footed kicker's holder has his right hand on it.</param>
    public void SetSpecialHoldTip(Vector3? tip, bool right = false)
    {
        if (_rig is not null)
        {
            (_rig.HoldTip, _rig.HoldRight) = (tip, right);
        }
    }

    public string? SpecialStance => _specialStance;

    /// <summary>Plays a special-teams action such as the hold or the long snap from its start.</summary>
    public void PlaySpecialTeamsAction(string clip, float seekSeconds = 0)
    {
        if (_rig?.HasClip(clip) == true && !_downed && !_physicsTackle)
        {
            _rig.PlayOneShot(clip, seekSeconds, 0.06, allowEarlyExit: clip != ContactAnimationPlan.HolderPlace);
        }
    }

    /// <summary>
    /// Queues this player's dead-ball reaction to a score (see <see cref="ContactAnimationPlan.ScoreReaction"/>).
    /// Players on the ground or in a tackle finish keep their pose. Returns the queued clip, or null.
    /// </summary>
    public string? QueueScoreReaction(bool scorer, bool scoringTeam) =>
        QueueDeadBallReaction(ContactAnimationPlan.ScoreReaction(scorer, scoringTeam), scorer);

    /// <summary>
    /// Queues this player's dead-ball reaction to a takeaway (see <see cref="ContactAnimationPlan.TurnoverReaction"/>).
    /// Players on the ground or in a tackle finish keep their pose. Returns the queued clip, or null.
    /// </summary>
    public string? QueueTurnoverReaction(bool recoverer, bool recoveringTeam) =>
        QueueDeadBallReaction(ContactAnimationPlan.TurnoverReaction(recoverer, recoveringTeam), recoverer);

    private string? QueueDeadBallReaction(string clip, bool leadPlayer)
    {
        if (OnGround || (_rig is not null && !_rig.HasClip(clip)))
        {
            return null;
        }

        (float delay, float scale) = ContactAnimationPlan.ReactionVariation(PlayerId.Value);
        _pendingReaction = clip;
        _pendingReactionDelay = leadPlayer ? 0.05f : 0.1f + delay;
        _pendingReactionScale = leadPlayer ? 1 : scale;
        return clip;
    }

    public string? PendingReaction => _pendingReaction;
    internal string? ActiveCapsuleReaction => _capsuleReactionClip;
    internal Transform3D CapsuleVisualTransform => _capsule.Transform;

    /// <summary>On the turf after the whistle: downed, finishing a tackle, or held by a paired or physics finish.</summary>
    public bool OnGround => _downed || _finishingTackle || _pairedFinish || _physicsTackle ||
        _status == ContactStatus.Downed;

    /// <summary>
    /// Where the body lies relative to the authoritative root (horizontal, world space) and the direction the player
    /// will face as he gets up from it. A presentation tackle can carry a body a little past its committed spot.
    /// </summary>
    public (Vector3 Offset, Vector3 Facing) RestingBody()
    {
        if (_physicsTackle && !_capsuleMode && _rig?.Ragdoll is { IsRagdollActive: true } ragdoll)
        {
            TackleBodyPose pose = ragdoll.HeldPose;
            return (TackleSelection.Flat(pose.Pelvis - _root.GlobalPosition), ContactAnimationPlan.Rise(pose).Facing);
        }

        Vector3 pivot = _root.GlobalBasis * _contactPivot.Position;
        return (new Vector3(pivot.X, 0, pivot.Z), Vector3.Zero);
    }

    /// <summary>The rise that fits how he lies.</summary>
    internal string RiseClip => _physicsTackle && _rig?.Ragdoll is { IsRagdollActive: true } ragdoll
        ? ContactAnimationPlan.Rise(ragdoll.HeldPose).Clip
        : _rises is { } own && HasClip(own) ? own
        : _rig is { } lying && ContactAnimationPlan.IsDive(lying.LastStartedClip) && lying.HasClip("DiveRecovery")
            ? BallInLeftArm ? "DiveRecoveryLeft" : "DiveRecovery"
        : ContactAnimationPlan.GetUp;

    /// <summary>The ball is in his right arm, and not only by habit.</summary>
    internal bool CarriesInRight => _isBallCarrier && !BallInLeftArm;

    // Acted from the hips down as well.
    private static readonly HashSet<string> WholeBodyActs = ["RunnerStoppedShort", "RunnerStoppedShortLeft"];

    /// <summary>
    /// Something small after the whistle, over whatever his legs are doing. A carriage (<paramref name="carried"/>) keeps step
    /// with him for as long as he walks. Returns whether it was played.
    /// </summary>
    internal bool PlayAct(string clip, float holdSeconds, float pace, bool carried)
    {
        if (OnGround || _rig is not { } rig || !rig.HasClip(clip) || carried && rig.Layer?.Playing is not null)
        {
            return false;
        }

        if (WholeBodyActs.Contains(clip))
        {
            // He is on a knee already.
            PlayBodyClip(clip, 12f / 60f, 0.16f, pace);
            return true;
        }

        string bare = clip.EndsWith("Left", StringComparison.Ordinal) ? clip[..^4] : clip;
        if (_isBallCarrier && rig.HasClip(bare) && rig.HasClip(bare + "Left"))
        {
            // The ball may have changed arms since the whistle, as a catch is tucked; he signals with the other one.
            clip = BallInLeftArm ? bare : bare + "Left";
        }

        LayerMask mask = _isBallCarrier ? LayerMask.Upper.WithoutArm(BallInLeftArm) : LayerMask.Upper;
        bool loops = ContactAnimationPlan.SituationLoops.Contains(clip);
        return PlayLayer(clip, mask, 0f, carried ? 0.35f : 0.2f, 0.28f, pace, end: loops && !carried ? holdSeconds : null, stride: carried);
    }

    /// <summary>
    /// After-the-whistle rise. The caller has already moved the root under the resting body; this leaves the
    /// tackle finish, crossfades out of the ragdoll into <see cref="ContactAnimationPlan.GetUp"/> and lets the
    /// capsule fallback tip back upright. Presentation only.
    /// </summary>
    public void BeginGetUp(float playbackScale = 1, string? own = null)
    {
        if (!OnGround)
        {
            return;
        }

        bool physics = _physicsTackle;
        _laidOut = false;
        string rise = own is not null && HasClip(own) ? own : RiseClip;
        _rises = null;
        _downed = false;
        _finishingTackle = false;
        _pairedFinish = false;
        _physicsTackle = false;
        _tackleContact = false;
        _status = ContactStatus.Open;
        _balance = 1;
        _downedClip = ContactAnimationPlan.Grounded;
        _pendingReaction = null;
        ClearCapsuleReaction(resetTransform: !physics);
        _impactAge = 1f;
        ClearEngagementPose();
        _contactPivot.Transform = Transform3D.Identity;
        if (physics)
        {
            // The physics finish posed the capsule directly; ease it back up from lying instead of popping.
            _capsuleFall = 1f;
        }

        if (_rig?.Hands is { } hands)
        {
            hands.InPhysicsTackle = false;
            hands.SetContact(null, ContactGrip.None);
        }

        _rig?.BeginGetUp(rise, physics, playbackScale);
        UpdateDebugText();
    }

    /// <summary>
    /// A standing player leaves held contact loops (block drive, ball protection, wrap squeeze, stances) after the
    /// whistle so his locomotion follows the after-play motion. With <paramref name="cancelReaction"/>, a dead-ball
    /// reaction still playing is released too, for the hand-off into the huddle jog.
    /// </summary>
    public void ReleaseHeldState(bool cancelReaction = false)
    {
        if (OnGround)
        {
            return;
        }

        _specialStance = null;
        _pendingReaction = null;
        if (cancelReaction)
        {
            ClearCapsuleReaction();
        }

        _wasWrapped = false;
        _stumbleLatch = false;
        _linePose = null;
        _rig?.SetWrappingSustain(false);
        _rig?.SetState(null);
        _rig?.Footwork?.Set(null);
        _rig?.Layer?.Stop();
        if (_rig?.ActiveOneShot is { } clip &&
            (cancelReaction || clip is ContactAnimationPlan.BlockEngage or ContactAnimationPlan.CarryProtect))
        {
            _rig.CancelOneShot(clip);
        }
    }

    /// <summary>Plays an after-the-whistle reaction or pile fall cue. Returns the clip, or null.</summary>
    public string? PlayAfterPlayReaction(AfterPlayReaction reaction, float holdSeconds)
    {
        if (reaction == AfterPlayReaction.PileFall)
        {
            if (OnGround)
            {
                return null;
            }

            _specialStance = null;
            _pendingReaction = null;
            _wasWrapped = false;
            _stumbleLatch = false;
            ClearEngagementPose();
            ClearCapsuleReaction(resetTransform: false);
            _rig?.SetWrappingSustain(false);
            _rig?.SetState(null);
            PlayTakedownFall();
            return ContactAnimationPlan.FallForward;
        }

        string? clip = reaction switch
        {
            AfterPlayReaction.CelebrateScore => ContactAnimationPlan.CelebrateScore,
            AfterPlayReaction.CelebrateTeam => ContactAnimationPlan.CelebrateTeam,
            AfterPlayReaction.CelebrateTurnover => ContactAnimationPlan.CelebrateTurnover,
            AfterPlayReaction.Dejected => ContactAnimationPlan.Dejected,
            _ => null
        };
        if (clip is null || OnGround || (_rig is not null && !_rig.HasClip(clip)))
        {
            return null;
        }

        (_, float scale) = ContactAnimationPlan.ReactionVariation(PlayerId.Value);
        if (_rig is not null)
        {
            if (reaction == AfterPlayReaction.Dejected)
            {
                _rig.PlayOneShot(clip, 3f * BodyPolishModifier.PhaseOffsetFor(PlayerId.Value), 0.35,
                    holdSeconds: Math.Max(0.2f, holdSeconds));
            }
            else
            {
                _rig.PlayOneShot(clip, 0, 0.18, reaction == AfterPlayReaction.CelebrateScore ? 1 : scale,
                    restart: true, allowEarlyExit: false);
            }
        }

        float duration = reaction == AfterPlayReaction.Dejected
            ? MathF.Max(0.2f, holdSeconds)
            : ReactionDurationSeconds(clip);
        StartCapsuleReaction(clip, duration);
        return clip;
    }

    private void StartPendingReaction(double delta)
    {
        if (_pendingReaction is not { } reaction)
        {
            return;
        }

        _pendingReactionDelay -= (float)delta;
        if (_pendingReactionDelay > 0)
        {
            return;
        }

        _pendingReaction = null;
        if (OnGround)
        {
            return;
        }

        if (reaction == ContactAnimationPlan.Dejected)
        {
            // A held loop, entered at a per-player breath phase, for as long as the dead-ball reaction is on screen.
            _rig?.PlayOneShot(reaction, 3f * BodyPolishModifier.PhaseOffsetFor(PlayerId.Value), 0.4, holdSeconds: 3.2f);
            StartCapsuleReaction(reaction, 3.2f);
        }
        else
        {
            _rig?.PlayOneShot(reaction, 0, 0.16, _pendingReactionScale, allowEarlyExit: false);
            StartCapsuleReaction(reaction, ReactionDurationSeconds(reaction));
        }
    }

    private static float ReactionDurationSeconds(string clip) => clip switch
    {
        ContactAnimationPlan.CelebrateScore => 2.3f,
        ContactAnimationPlan.CelebrateTurnover => 1.9f,
        ContactAnimationPlan.CelebrateTeam => 1.8f,
        _ => 1.6f
    };

    private void StartCapsuleReaction(string clip, float durationSeconds)
    {
        _capsuleReactionClip = clip;
        _capsuleReactionElapsed = 0f;
        _capsuleReactionDuration = MathF.Max(0.2f, durationSeconds);
    }

    private void ClearCapsuleReaction(bool resetTransform = true)
    {
        _capsuleReactionClip = null;
        _capsuleReactionElapsed = 0f;
        _capsuleReactionDuration = 0f;
        if (resetTransform && !_physicsTackle && _capsuleFall == 0f)
        {
            _capsule.Transform = Transform3D.Identity;
        }
    }

    private void AdvanceCapsuleReaction(float dt)
    {
        if (_capsuleReactionClip is not { } clip)
        {
            return;
        }

        _capsuleReactionElapsed += dt;
        if (_capsuleReactionElapsed >= _capsuleReactionDuration)
        {
            ClearCapsuleReaction();
            return;
        }

        float p = Math.Clamp(_capsuleReactionElapsed / _capsuleReactionDuration, 0f, 1f);
        float envelope = Mathf.Sin(p * Mathf.Pi);
        float y = 0f;
        float pitch = 0f;
        float yaw = 0f;
        float roll = 0f;
        switch (clip)
        {
            case ContactAnimationPlan.CelebrateScore:
                if (p < 0.16f)
                {
                    float g = Mathf.Sin(p / 0.16f * Mathf.Pi * 0.5f);
                    y = -0.09f * g;
                    pitch = 0.22f * g;
                }
                else if (p < 0.50f)
                {
                    float air = Mathf.Sin((p - 0.16f) / 0.34f * Mathf.Pi);
                    y = 0.42f * air;
                    pitch = -0.22f * air;
                }
                else
                {
                    float flex = (p - 0.50f) / 0.50f;
                    pitch = -0.14f * Mathf.Sin(flex * Mathf.Pi);
                    roll = 0.16f * Mathf.Sin(flex * Mathf.Tau * 1.5f);
                }
                break;

            case ContactAnimationPlan.CelebrateTurnover:
                // Chest-thump & proud sweep turn + two emphatic punches: distinct from score leap & team hop.
                if (p < 0.14f)
                {
                    float g = Mathf.Sin(p / 0.14f * Mathf.Pi * 0.5f);
                    y = -0.07f * g;
                    pitch = 0.16f * g;
                }
                else
                {
                    float q = (p - 0.14f) / 0.86f;
                    y = 0.16f * Mathf.Pow(Mathf.Sin(q * Mathf.Pi * 2f), 2f) * envelope;
                    pitch = -0.22f * envelope;
                    yaw = 0.52f * Mathf.Sin(q * Mathf.Tau);
                    roll = 0.14f * Mathf.Cos(q * Mathf.Tau) * envelope;
                }
                break;

            case ContactAnimationPlan.CelebrateTeam:
                y = 0.20f * Mathf.Abs(Mathf.Sin(p * Mathf.Tau)) * envelope;
                pitch = -0.10f * envelope;
                roll = 0.14f * Mathf.Sin(p * Mathf.Tau * 2f) * envelope;
                break;

            case ContactAnimationPlan.Dejected:
                float breath = Mathf.Sin(_capsuleReactionElapsed * 2.1f + PlayerId.Value * 0.7f);
                y = -0.055f + 0.012f * breath;
                pitch = 0.24f + 0.03f * breath;
                yaw = 0.16f * Mathf.Sin(_capsuleReactionElapsed * 1.4f);
                break;
        }

        _capsule.Transform = new Transform3D(Basis.FromEuler(new Vector3(pitch, yaw, roll), EulerOrder.Yxz),
            new Vector3(0f, y, 0f));
    }

    /// <summary>
    /// Presentation-only offset from the committed position that decays to zero, so a player handed from one view
    /// to another (the pre-kick alignment to the live kick) eases the last few centimetres instead of popping.
    /// The authoritative position is untouched.
    /// </summary>
    public void SetHandoffOffset(Vector3 offset)
    {
        Vector3 next = offset.IsFinite() ? offset with { Y = 0 } : Vector3.Zero;
        _root.Position += next - _handoffOffset;
        _handoffOffset = next;
        _handoffStart = next;
        _handoffElapsed = 0;
        // SmoothStep peak slope is 1.5 / duration; scale duration with distance so large gaps never pop.
        _handoffDuration = MathF.Max(HandoffSeconds, 1.5f * next.Length() / HandoffMaxSpeedMetersPerSecond);
    }

    internal Vector3 HandoffOffsetForCheck => _handoffOffset;

    private Vector3 _handoffOffset;
    private Vector3 _handoffStart;
    private float _handoffElapsed;
    private float _handoffDuration = HandoffSeconds;

    /// <summary>Ease-in-out over this long for small gaps: no velocity step at either end.</summary>
    internal const float HandoffSeconds = 0.4f;

    /// <summary>Peak ease speed (m/s) when scaling handoff duration for larger gaps.</summary>
    internal const float HandoffMaxSpeedMetersPerSecond = 8.5f;

    public void AdvanceAnimation(double delta)
    {
        if (!_externalPaused && delta > 0)
        {
            StartPendingReaction(delta);
            if (_handoffOffset != Vector3.Zero)
            {
                Vector3 previous = _handoffOffset;
                _handoffElapsed += (float)delta;
                float duration = MathF.Max(0.01f, _handoffDuration);
                _handoffOffset = _handoffElapsed >= duration
                    ? Vector3.Zero
                    : _handoffStart * (1f - Mathf.SmoothStep(0f, 1f, _handoffElapsed / duration));
                _root.Position += _handoffOffset - previous;
            }
        }

        _rig?.AdvanceAnimation(delta);
        if (_externalPaused || delta <= 0)
        {
            return;
        }

        bool falling = _downed || _finishingTackle;
        float dt = (float)delta;
        bool impacting = _impactAge < 0.78f;
        Transform3D impact = Transform3D.Identity;
        if (impacting)
        {
            _impactAge += dt;
            // Initial velocity of a critically damped spring. Carry momentum into the pose and
            // dissipate it without sliding the authoritative actor root or changing the ball spot.
            float response = _impactAge < 0.78f ? _impactAge * Mathf.Exp(-8f * _impactAge) : 0f;
            Vector3 local = _root.Basis.Inverse() * _impactDirection;
            float tilt = response * (3.2f + 0.70f * _impactSpeed);
            var basis = Basis.FromEuler(new Vector3(local.Z * tilt, 0f, -local.X * tilt));
            Vector3 hips = Vector3.Up * (_height * 0.48f);
            Vector3 offset = local * (response * (1.7f + 0.50f * _impactSpeed));
            impact = new Transform3D(basis, hips - basis * hips + offset);
        }

        // Paired and physics finishes own the pivot; a fall releases the engagement pose.
        if (!_pairedFinish && !InTackle)
        {
            float yawTarget = falling ? 0f : _engageYawTarget;
            float leanTarget = falling ? 0f : _engageLeanTarget;
            Vector3 offsetTarget = falling ? Vector3.Zero : _engageOffsetTarget;
            bool wasPosed = _engagePosed;
            if (wasPosed || yawTarget != 0f || leanTarget != 0f || offsetTarget != Vector3.Zero || _spinRemaining > 0f)
            {
                _riseSeconds = MathF.Max(0f, _riseSeconds - dt);
                float follow = 1f - Mathf.Exp(-(_riseSeconds > 0f ? 3.2f : 12f) * dt);
                _engageYaw = Mathf.LerpAngle(_engageYaw, yawTarget, follow);
                _engageLean = Mathf.Lerp(_engageLean, leanTarget, follow);
                // Never faster than a man can be moved, so a new opponent does not yank him sideways.
                _engageOffset = _engageOffset.MoveToward(_engageOffset.Lerp(offsetTarget, _engageOffsetSpeed > 1.6f ? 0.5f : follow), _engageOffsetSpeed * dt);
                _spinRemaining = MathF.Max(0f, _spinRemaining - dt);
                _inertiaVelocity += (-2f * InertiaRate * _inertiaVelocity - InertiaRate * InertiaRate * _inertia) * dt;
                _inertia += _inertiaVelocity * dt;
                if (_inertia.LengthSquared() + _inertiaVelocity.LengthSquared() < 1e-5f)
                {
                    _inertia = _inertiaVelocity = Vector3.Zero;
                }

                _engagePosed = _inertia != Vector3.Zero || _inertiaVelocity != Vector3.Zero || MathF.Abs(_engageYaw) > 0.002f || MathF.Abs(_engageLean) > 0.002f ||
                    _engageOffset.LengthSquared() > 1e-6f || _spinRemaining > 0f;
            }

            if (_engagePosed || wasPosed || impacting)
            {
                Transform3D engagement = _engagePosed
                    ? new Transform3D(new Basis(Vector3.Up, _engageYaw + SpinYaw()) * new Basis(Vector3.Right, _engageLean),
                        _root.Basis.Inverse() * (_engageOffset + _inertia))
                    : Transform3D.Identity;
                _contactPivot.Transform = impact * engagement;
            }
        }
        else if (impacting && !InTackle)
        {
            _contactPivot.Transform = impact;
        }

        if (falling && _capsuleReactionClip is not null)
        {
            ClearCapsuleReaction(resetTransform: false);
        }

        float target = falling ? 1f : 0f;
        if (!_physicsTackle && _capsuleFall != target)
        {
            _capsuleFall = Mathf.MoveToward(_capsuleFall, target, dt * 2.7f);
            float angle = Mathf.DegToRad(82f) * Mathf.SmoothStep(0f, 1f, _capsuleFall);
            Vector3 local = _root.Basis.Inverse() * _impactDirection;
            Vector3 axis = local.IsZeroApprox() ? Vector3.Right : Vector3.Up.Cross(local).Normalized();
            var basis = new Basis(axis, angle);
            Vector3 center = Vector3.Up * (_height * 0.5f);
            float groundedHeight = CollisionRadius + (_height * 0.5f - CollisionRadius) * Mathf.Cos(angle);
            _capsule.Transform = new Transform3D(basis, Vector3.Up * groundedHeight - basis * center);
        }
        else if (!falling && !_physicsTackle && _capsuleFall == 0f && _capsuleReactionClip is not null)
        {
            AdvanceCapsuleReaction(dt);
        }
    }

    private string ThrowClip(PassStyle style, string? movingClip)
    {
        if (movingClip is not null && _rig?.HasClip(movingClip) == true)
        {
            return movingClip;
        }

        string clip = PassAnimationPlan.Clip(style);
        return _rig?.HasClip(clip) == true ? clip : PassAnimationPlan.Touch;
    }

    public void PrepareThrow(float seconds, PassStyle style = PassStyle.Touch, string? movingClip = null)
    {
        string clip = ThrowClip(style, movingClip);
        (float seek, float scale) = PassAnimationPlan.Windup(clip, seconds);
        _rig?.PlayOneShot(clip, seek, blend: 0.1, playbackScale: scale);
    }

    public void ReleaseThrow(PassStyle style = PassStyle.Touch, string? movingClip = null)
    {
        string clip = _rig?.ActiveOneShot is { } windup && PassAnimationPlan.IsThrow(windup)
            ? windup
            : ThrowClip(style, movingClip);
        float release = PassAnimationPlan.ReleaseSeconds(clip);
        float exit = PassAnimationPlan.ExitSeconds(clip);
        if (_rig?.TryContinueThrow(clip, release, exit) == true)
        {
            return;
        }

        _rig?.PlayOneShot(clip, release, 0.06, restart: true, earlyExitSeconds: exit);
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
    private static readonly string[] PassingClips =
        [PassAnimationPlan.Touch, PassAnimationPlan.Bullet, PassAnimationPlan.Lob,
            PassAnimationPlan.RunLeft, PassAnimationPlan.RunRight,
            "CatchRun", "CatchHigh", "CatchLow", "PreSnap", "ReceiveSnap", "Dropback"];
    private static readonly string[] RequiredGait = ["Idle", "Walk", "Jog"];
    private static readonly string[] LoopClips =
    [
        "Idle", "Walk", "Jog", "Run", "Sprint", "StrafeLeft", "StrafeRight", "Backpedal", "PreSnap",
        ContactAnimationPlan.Grounded, ContactAnimationPlan.OffensiveLineStance,
        ContactAnimationPlan.DefensiveLineStance, ContactAnimationPlan.CarryProtect,
        ContactAnimationPlan.BlockDrive, ContactAnimationPlan.BullRushDrive, ContactAnimationPlan.CarrierSlideDown,
        .. ContactAnimationPlan.StanceLoops, .. ContactAnimationPlan.TackleLoops, .. ContactAnimationPlan.LineLoops,
        .. ContactAnimationPlan.QuarterbackLoops, .. ContactAnimationPlan.KickLoops, .. ContactAnimationPlan.SituationLoops
    ];
    private static readonly Dictionary<string, float> OneShotEarlyExitSeconds = new(StringComparer.Ordinal)
    {
        ["CatchRun"] = 0.58f,
        ["CatchLow"] = 0.75f,
        ["CatchHigh"] = 0.75f,
        [ContactAnimationPlan.CatchElevated] = 0.75f,
        [ContactAnimationPlan.BrokenTackle] = 0.683f,
        [ContactAnimationPlan.BlockEngage] = 0.483f,
        [ContactAnimationPlan.BullRush] = 0.65f,
        [ContactAnimationPlan.PassBreakup] = 0.65f,
        [ContactAnimationPlan.TackleWrap] = 0.65f,
        [ContactAnimationPlan.TackleDrive] = 0.65f,
        [ContactAnimationPlan.TackleDive] = 0.883f
    };

    private static PackedScene? _cachedContactScene;
    private static bool _contactSceneLoaded;
    private static Dictionary<string, Animation>? _cachedBorrowedClips;
    private static AnimationLibrary? _cachedBorrowedLibrary;
    private static bool _borrowedClipsLoaded;

    private readonly Node3D _model;

    public Node3D Model => _model;
    private readonly AnimationPlayer _player;
    private readonly AnimationMixer.AnimationCallbackModeProcess _ordinaryAnimationProcess;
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
        _ordinaryAnimationProcess = player.CallbackModeProcess;
        _clips = clips;
        _stancePhaseOffset = BodyPolishModifier.PhaseOffsetFor(playerId);
        BodyPolish = BodyPolishModifier.Attach(model, player, playerId);
        _locomotion = new LocomotionPlayback(model, player, clips, playerId);
        Footwork = FootworkModifier.Attach(model, player);
        Layer = ActionLayerModifier.Attach(model, player);
        Hands = PlayerHands.Attach(model, player);
        Ragdoll = TackleRagdollModifier.Attach(model);
        Source = source;
    }

    public FootworkModifier? Footwork { get; }
    public ActionLayerModifier? Layer { get; }
    public PlayerHands? Hands { get; }
    public Vector3? HoldTip { get; set; }

    public bool HoldRight { get; set; }
    public BodyPolishModifier? BodyPolish { get; }
    public TackleRagdollModifier? Ragdoll { get; }
    public bool Visible { get => _model.Visible; set => _model.Visible = value; }
    public string Source { get; }
    public string? Playing => _playing;
    public string? LastStartedClip { get; private set; }
    public string? ActiveOneShot => _oneShot;
    public bool HasActiveOneShot => _oneShot is not null;
    public bool HasClip(string clip) => _clips.ContainsKey(clip);
    public IReadOnlyCollection<string> Clips => _clips.Keys;

    /// <summary>Plays the upper half of a clip over the running legs. False when the library has no such clip.</summary>
    public bool PlayLayer(string clip, LayerMask mask, float seekSeconds = 0f, float blendIn = 0.1f, float blendOut = 0.16f,
        float speed = 1f, float? end = null, bool stride = false)
    {
        if (Layer is not { } layer || !_clips.TryGetValue(clip, out StringName? name) || _player.GetAnimation(name) is not { } animation)
        {
            return false;
        }

        layer.Play(clip, animation, mask, seekSeconds, blendIn, blendOut, speed, end, stride);
        return true;
    }

    public bool TryGetChestAttachmentData(
        out Skeleton3D skeleton,
        out int chestBone,
        out Transform3D chestInModel,
        out float frontZ,
        out float backZ,
        out float chestY) =>
        StadiumPresentation.TryGetChestMount(_model, out skeleton, out chestBone, out chestInModel, out frontZ,
            out backZ, out chestY, _build, StadiumPresentation.ShoulderPads);

    private float _build;

    public float Build => _build;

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

        // In the tree before the borrowed clips attach: the turnover celebration is solved on this skeleton, and a
        // skeleton outside the tree does not refresh its global bone poses.
        parent.AddChild(model);
        AttachBorrowedClips(model, player, clips);
        if (RequiredGait.Any(clip => !clips.ContainsKey(clip)))
        {
            parent.RemoveChild(model);
            model.Free();
            return null;
        }

        TintUniform(model, teamColor);
        return new ContactRig(model, player, clips, "M3", playerId);
    }

    private static readonly Dictionary<string, StringName> ContactClips = new(StringComparer.Ordinal);

    private static bool TryInstantiateContact(out Node3D model, out AnimationPlayer player,
        out Dictionary<string, StringName> clips)
    {
        // Every player shares the scene's animations, so the table of their names is built once for all of them.
        clips = ContactClips;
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

        foreach (string name in clips.Count == 0 ? animation.GetAnimationList() : [])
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

    private static void AttachBorrowedClips(Node3D model, AnimationPlayer target, Dictionary<string, StringName> clips)
    {
        EnsureBorrowedCache();
        if (_cachedBorrowedClips is null || _cachedBorrowedLibrary is null)
        {
            return;
        }

        if (!_cachedBorrowedClips.ContainsKey(ContactAnimationPlan.CelebrateTurnover) &&
            BuildTurnoverAnimation(model, target, clips) is { } turnover)
        {
            turnover.LoopMode = Animation.LoopModeEnum.None;
            _cachedBorrowedLibrary.AddAnimation(ContactAnimationPlan.CelebrateTurnover, turnover);
            _cachedBorrowedClips[ContactAnimationPlan.CelebrateTurnover] = turnover;
        }

        if (_cachedBorrowedClips.Count == 0)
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

    private readonly record struct TurnoverKeyframe(
        float Time,
        float PelvisDy,
        float PelvisPitch,
        float PelvisYaw,
        float ChestPitch,
        float ChestYaw,
        float HeadPitch,
        float HeadYaw,
        Vector3 HandLeftDelta,
        Vector3 HandRightDelta);

    private const float TurnoverSampleRate = 30f;

    /// <summary>The turnover pose at <paramref name="time"/>, linear between the surrounding keys.</summary>
    private static TurnoverKeyframe SampleTurnover(TurnoverKeyframe[] keys, float time)
    {
        int next = Array.FindIndex(keys, key => key.Time >= time);
        if (next <= 0)
        {
            return next == 0 ? keys[0] with { Time = time } : keys[^1] with { Time = time };
        }

        TurnoverKeyframe a = keys[next - 1];
        TurnoverKeyframe b = keys[next];
        float w = (time - a.Time) / (b.Time - a.Time);
        return new TurnoverKeyframe(time,
            Mathf.Lerp(a.PelvisDy, b.PelvisDy, w), Mathf.Lerp(a.PelvisPitch, b.PelvisPitch, w),
            Mathf.Lerp(a.PelvisYaw, b.PelvisYaw, w), Mathf.Lerp(a.ChestPitch, b.ChestPitch, w),
            Mathf.Lerp(a.ChestYaw, b.ChestYaw, w), Mathf.Lerp(a.HeadPitch, b.HeadPitch, w),
            Mathf.Lerp(a.HeadYaw, b.HeadYaw, w), a.HandLeftDelta.Lerp(b.HandLeftDelta, w),
            a.HandRightDelta.Lerp(b.HandRightDelta, w));
    }

    private static Animation? BuildTurnoverAnimation(Node3D model, AnimationPlayer player,
        Dictionary<string, StringName> clips)
    {
        StringName? templateName = clips.TryGetValue(ContactAnimationPlan.CelebrateTeam, out StringName? celebrateTeam)
            ? celebrateTeam
            : clips.GetValueOrDefault("Idle");
        // A skeleton outside the tree keeps stale global poses; the next rig built in the tree makes the clip instead.
        if (templateName is null || player.GetAnimation(templateName) is not { } template ||
            model.FindChildren("*", "Skeleton3D", owned: false).OfType<Skeleton3D>().FirstOrDefault() is not { } skeleton ||
            !skeleton.IsInsideTree())
        {
            return null;
        }

        int pelvis = skeleton.FindBone("Pelvis");
        int waist = skeleton.FindBone("Waist");
        int chest = skeleton.FindBone("Chest");
        int neck = skeleton.FindBone("Neck");
        int head = skeleton.FindBone("Head");
        int upperL = skeleton.FindBone("UpperArm.L");
        int foreL = skeleton.FindBone("Forearm.L");
        int handL = skeleton.FindBone("HandSocket.L");
        int upperR = skeleton.FindBone("UpperArm.R");
        int foreR = skeleton.FindBone("Forearm.R");
        int handR = skeleton.FindBone("HandSocket.R");
        int thighL = skeleton.FindBone("Thigh.L");
        int shinL = skeleton.FindBone("Shin.L");
        int footL = skeleton.FindBone("Foot.L");
        int thighR = skeleton.FindBone("Thigh.R");
        int shinR = skeleton.FindBone("Shin.R");
        int footR = skeleton.FindBone("Foot.R");
        if (pelvis < 0 || chest < 0 || head < 0 ||
            upperL < 0 || foreL < 0 || handL < 0 ||
            upperR < 0 || foreR < 0 || handR < 0 ||
            thighL < 0 || shinL < 0 || footL < 0 ||
            thighR < 0 || shinR < 0 || footR < 0)
        {
            return null;
        }

        var anim = (Animation)template.Duplicate();
        anim.Length = 1.90f;
        anim.LoopMode = Animation.LoopModeEnum.None;

        var tracks = new List<(int TrackIndex, Animation.TrackType Type, int BoneIndex, bool IsRoot)>();
        for (int i = 0; i < anim.GetTrackCount(); i++)
        {
            Animation.TrackType type = anim.TrackGetType(i);
            if (type is not (Animation.TrackType.Position3D or Animation.TrackType.Rotation3D))
            {
                continue;
            }

            NodePath path = anim.TrackGetPath(i);
            string boneName = path.GetConcatenatedSubNames().ToString();
            int boneIndex = skeleton.FindBone(boneName);
            if (boneIndex < 0)
            {
                continue;
            }

            while (anim.TrackGetKeyCount(i) > 0)
            {
                anim.TrackRemoveKey(i, 0);
            }

            anim.TrackSetInterpolationType(i, Animation.InterpolationType.Linear);
            tracks.Add((i, type, boneIndex, boneName == "Root"));
        }

        if (tracks.Count == 0)
        {
            anim.Free();
            return null;
        }

        skeleton.ResetBonePoses();
        Transform3D restFootL = skeleton.GetBoneGlobalRest(footL);
        Transform3D restFootR = skeleton.GetBoneGlobalRest(footR);
        Vector3 leftDir = skeleton.GetBoneGlobalRest(upperL).Origin - skeleton.GetBoneGlobalRest(upperR).Origin;
        leftDir.Y = 0;
        leftDir = leftDir.LengthSquared() > 1e-4f ? leftDir.Normalized() : Vector3.Right;
        Vector3 upDir = Vector3.Up;
        Vector3 fwdDir = Vector3.Back;

        int pelvisParent = skeleton.GetBoneParent(pelvis);
        Vector3 pelvisParentUp = pelvisParent >= 0
            ? skeleton.GetBoneGlobalRest(pelvisParent).Basis.Inverse() * upDir
            : upDir;
        Vector3 pelvisRestPos = skeleton.GetBoneRest(pelvis).Origin;
        Basis pelvisRestGlobal = skeleton.GetBoneGlobalRest(pelvis).Basis;
        Basis waistRestGlobal = waist >= 0 ? skeleton.GetBoneGlobalRest(waist).Basis : Basis.Identity;
        Basis chestRestGlobal = skeleton.GetBoneGlobalRest(chest).Basis;
        Basis neckRestGlobal = neck >= 0 ? skeleton.GetBoneGlobalRest(neck).Basis : Basis.Identity;
        Basis headRestGlobal = skeleton.GetBoneGlobalRest(head).Basis;

        var leftArm = new TwoBonePose(skeleton, upperL, foreL, handL);
        var rightArm = new TwoBonePose(skeleton, upperR, foreR, handR);
        var leftLeg = new TwoBonePose(skeleton, thighL, shinL, footL);
        var rightLeg = new TwoBonePose(skeleton, thighR, shinR, footR);

        // Hand deltas are expressed in (leftDir, upDir, fwdDir) relative to each shoulder.
        TurnoverKeyframe[] keyframes =
        [
            new(0.00f, -0.02f, 0.04f, 0.00f, 0.06f, 0.00f, -0.04f, 0.00f,
                new Vector3(0.06f, -0.30f, 0.16f), new Vector3(-0.06f, -0.30f, 0.16f)),
            new(0.14f, -0.14f, 0.10f, 0.00f, 0.24f, 0.00f, -0.10f, 0.00f,
                new Vector3(-0.10f, -0.10f, 0.26f), new Vector3(0.10f, -0.10f, 0.26f)),
            new(0.34f, -0.01f, -0.04f, 0.00f, -0.18f, 0.00f, -0.22f, 0.00f,
                new Vector3(0.44f, 0.40f, 0.16f), new Vector3(-0.44f, 0.40f, 0.16f)),
            new(0.56f, -0.03f, -0.05f, -0.06f, -0.20f, -0.10f, -0.20f, 0.08f,
                new Vector3(0.52f, 0.34f, 0.18f), new Vector3(-0.52f, 0.34f, 0.18f)),
            new(0.80f, -0.07f, 0.00f, -0.18f, -0.12f, -0.26f, -0.14f, 0.22f,
                new Vector3(-0.12f, -0.24f, 0.24f), new Vector3(-0.30f, 0.24f, 0.50f)),
            new(1.12f, -0.10f, 0.04f, -0.10f, 0.08f, -0.10f, -0.08f, 0.10f,
                new Vector3(0.08f, -0.26f, 0.22f), new Vector3(0.14f, -0.08f, 0.26f)),
            new(1.40f, -0.04f, -0.03f, -0.14f, -0.14f, -0.22f, -0.18f, 0.18f,
                new Vector3(0.32f, 0.12f, 0.16f), new Vector3(-0.28f, 0.34f, 0.48f)),
            new(1.66f, -0.05f, 0.02f, -0.04f, 0.02f, -0.04f, -0.06f, 0.04f,
                new Vector3(0.12f, -0.18f, 0.18f), new Vector3(-0.14f, -0.06f, 0.24f)),
            new(1.90f, -0.02f, 0.04f, 0.00f, 0.06f, 0.00f, -0.04f, 0.00f,
                new Vector3(0.06f, -0.30f, 0.16f), new Vector3(-0.06f, -0.30f, 0.16f))
        ];

        Basis WorldDelta(float pitch, float yaw) => new(new Quaternion(upDir, yaw) * new Quaternion(leftDir, pitch));

        void ApplyGlobalDelta(int bone, Basis restGlobal, Basis delta)
        {
            int parent = skeleton.GetBoneParent(bone);
            Basis parentGlobal = parent >= 0 ? skeleton.GetBoneGlobalPose(parent).Basis : Basis.Identity;
            skeleton.SetBonePoseRotation(bone, (parentGlobal.Inverse() * (delta * restGlobal)).GetRotationQuaternion());
        }

        Vector3 ToSkeletonOffset(Vector3 v) => leftDir * v.X + upDir * v.Y + fwdDir * v.Z;

        var previousRotations = new Dictionary<int, Quaternion>();
        // Bake at 30 Hz: a big arm swing interpolated bone by bone between sparse keys bends the elbow out of its
        // hinge plane, so every sample is solved.
        int samples = (int)MathF.Round(keyframes[^1].Time * TurnoverSampleRate);
        for (int sample = 0; sample <= samples; sample++)
        {
            TurnoverKeyframe key = SampleTurnover(keyframes, sample / TurnoverSampleRate);
            skeleton.ResetBonePoses();
            skeleton.SetBonePosePosition(pelvis, pelvisRestPos + pelvisParentUp * key.PelvisDy);
            ApplyGlobalDelta(pelvis, pelvisRestGlobal, WorldDelta(key.PelvisPitch, key.PelvisYaw));
            if (waist >= 0)
            {
                ApplyGlobalDelta(waist, waistRestGlobal, WorldDelta(key.ChestPitch * 0.4f, key.ChestYaw * 0.4f));
            }

            ApplyGlobalDelta(chest, chestRestGlobal, WorldDelta(key.ChestPitch * 0.6f, key.ChestYaw * 0.6f));
            if (neck >= 0)
            {
                ApplyGlobalDelta(neck, neckRestGlobal, WorldDelta(key.HeadPitch * 0.4f, key.HeadYaw * 0.4f));
            }

            ApplyGlobalDelta(head, headRestGlobal, WorldDelta(key.HeadPitch * 0.6f, key.HeadYaw * 0.6f));

            // Feet stay planted at their flat rest placement as the hips move; the knees point forward.
            leftLeg.Solve(skeleton, restFootL with { Origin = skeleton.GetBoneGlobalPose(footL).Origin },
                restFootL.Origin, preserveEndOrientation: true, fwdDir);
            rightLeg.Solve(skeleton, restFootR with { Origin = skeleton.GetBoneGlobalPose(footR).Origin },
                restFootR.Origin, preserveEndOrientation: true, fwdDir);

            Vector3 shoulderL = skeleton.GetBoneGlobalPose(upperL).Origin;
            Vector3 shoulderR = skeleton.GetBoneGlobalPose(upperR).Origin;
            // Elbows point out, down and back through the whole swing; keeping the rest arm's bend plane instead flips
            // the elbow over as the hand sweeps past it.
            leftArm.Solve(skeleton, skeleton.GetBoneGlobalPose(handL), shoulderL + ToSkeletonOffset(key.HandLeftDelta),
                preserveEndOrientation: false, ToSkeletonOffset(new Vector3(0.55f, -0.55f, -0.6f)));
            rightArm.Solve(skeleton, skeleton.GetBoneGlobalPose(handR), shoulderR + ToSkeletonOffset(key.HandRightDelta),
                preserveEndOrientation: false, ToSkeletonOffset(new Vector3(-0.55f, -0.55f, -0.6f)));

            foreach ((int trackIndex, Animation.TrackType type, int boneIndex, bool isRoot) in tracks)
            {
                if (type == Animation.TrackType.Position3D)
                {
                    Vector3 pos = isRoot ? Vector3.Zero : skeleton.GetBonePosePosition(boneIndex);
                    anim.PositionTrackInsertKey(trackIndex, key.Time, pos);
                }
                else
                {
                    Quaternion rot = isRoot ? Quaternion.Identity : skeleton.GetBonePoseRotation(boneIndex).Normalized();
                    if (previousRotations.TryGetValue(trackIndex, out Quaternion prev) && rot.Dot(prev) < 0f)
                    {
                        rot = -rot;
                    }

                    previousRotations[trackIndex] = rot;
                    anim.RotationTrackInsertKey(trackIndex, key.Time, rot);
                }
            }
        }

        skeleton.ResetBonePoses();
        return anim;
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

    public void SetDimensions(float heightMeters, float radiusMeters, ContactActor.VisualBodyProfile? profile = null)
    {
        // Body mass comes from authored blend shapes (lean to lineman) paired with subtle position-group bulk scaling
        // along width/depth so the helmet, hands and feet stay proportional while line vs skill groups read cleanly.
        float height = heightMeters / 1.914f;
        ContactActor.VisualBodyProfile resolved = profile ??
            new ContactActor.VisualBodyProfile(
                StadiumPresentation.BuildFromRadius(radiusMeters),
                1f + 0.035f * StadiumPresentation.BuildFromRadius(radiusMeters),
                1f,
                0f);
        _build = resolved.Build;
        float pads = Mathf.Clamp(StadiumPresentation.ShoulderPads + resolved.PadBoost, 0f, 1.35f);
        StadiumPresentation.ApplyBuild(_model, resolved.Build, pads);
        _model.Scale = new Vector3(height * resolved.WidthScale, height, height * resolved.DepthScale);
    }

    public void SetPaused(bool paused)
    {
        _paused = paused;
        _player.Active = !paused;
    }

    private string? PolishClipName =>
        _playing == ContactAnimationPlan.CelebrateTurnover ? ContactAnimationPlan.CelebrateTeam : _playing;

    public void Reset()
    {
        _player.CallbackModeProcess = _ordinaryAnimationProcess;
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
        Footwork?.Clear();
        Layer?.Clear();
        Hands?.ResetAlignment();
        BodyPolish?.Reset();
        Ragdoll?.Deactivate();
        _ragdollFade = 0;
        InTackleContact = false;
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
            BodyPolish?.SetClip(PolishClipName);
        }
    }

    public void SetVisualYawTarget(float radians) => _locomotion.SetVisualYawTarget(radians);

    public bool LeftFootBack => _locomotion.LeftFootBack;

    public void SetStride(string? role) => _locomotion.SetStyle(StrideStyle.For(role));

    /// <summary>Continues another rig's locomotion loop at its playback position (see ContactActor).</summary>
    public void ContinueFrom(ContactRig previous)
    {
        if (previous._playing is not { } clip || previous._oneShot is not null || previous._stateClip is not null ||
            _oneShot is not null || _stateClip is not null || !LocomotionPlayback.IsGait(clip) ||
            !previous._player.IsPlaying() || !_clips.TryGetValue(clip, out StringName? animation))
        {
            return;
        }

        _player.Play(animation, 0);
        _player.Seek(previous._player.CurrentAnimationPosition, update: true);
        _player.SpeedScale = previous._player.SpeedScale;
        _playing = clip;
        _locomotion.ContinueFrom(previous._locomotion, clip);
        BodyPolish?.SetClip(PolishClipName);
    }

    /// <summary>
    /// Leaves a paired or physics finish into the authored get-up. From a ragdoll the clip starts at its prone push
    /// underneath the held physics pose, which fades out over <see cref="RagdollFadeSeconds"/>.
    /// </summary>
    public void BeginGetUp(string clip, bool fromRagdoll, float playbackScale)
    {
        _player.CallbackModeProcess = _ordinaryAnimationProcess;
        _wrappingSustain = false;
        _tackleDiveSettleToGrounded = false;
        _stateClip = null;
        _oneShotHoldRemainingSeconds = 0;
        PlayOneShot(HasClip(clip) ? clip : ContactAnimationPlan.GetUp, 0, fromRagdoll ? 0 : 0.2, playbackScale, restart: true,
            allowEarlyExit: false);
        InTackleContact = false;
        _ragdollFadeLength = RagdollFadeSeconds;
        _ragdollFade = fromRagdoll && Ragdoll is { IsRagdollActive: true } ? RagdollFadeSeconds : 0;
        if (_ragdollFade <= 0)
        {
            Ragdoll?.Deactivate();
        }
    }

    public const float RagdollFadeSeconds = 0.35f;
    private float _ragdollFade;
    private float _ragdollFadeLength = RagdollFadeSeconds;

    /// <summary>A tackle samples the clips and draws its own pose; nothing else may start or advance them.</summary>
    public bool InTackleContact { get; private set; }

    public void BeginTackleContact()
    {
        _ragdollFade = 0;
        InTackleContact = true;
        Ragdoll?.RideWith(null);
        StartPhysicsTackle();
    }

    public void EndTackleContact(Node3D root, float fadeSeconds)
    {
        InTackleContact = false;
        _player.CallbackModeProcess = _ordinaryAnimationProcess;
        _player.SpeedScale = 1;
        _oneShot = null;
        _playing = null;
        _ragdollFadeLength = Math.Max(0.02f, fadeSeconds);
        _ragdollFade = Ragdoll is { IsRagdollActive: true } ? _ragdollFadeLength : 0;
        Ragdoll?.RideWith(root);
        if (_ragdollFade <= 0)
        {
            Ragdoll?.Deactivate();
        }
    }

    public void AdvanceClipsUndrawn(double seconds)
    {
        if (!InTackleContact)
        {
            _player.Advance(seconds);
        }

        Layer?._ProcessModificationWithDelta(seconds);
    }

    public void PlayTackleClip(string clip, float seekSeconds, float blendSeconds, float speed, string fallback)
    {
        if (!_clips.TryGetValue(clip, out StringName? animation))
        {
            clip = fallback;
            if (!_clips.TryGetValue(clip, out animation))
            {
                return;
            }
        }

        _player.Play(animation, blendSeconds * speed);
        _player.Seek(Mathf.Clamp(seekSeconds, 0, (float)_player.CurrentAnimationLength), update: false);
        _player.SpeedScale = speed;
        _playing = clip;
        _oneShot = null;
        LastStartedClip = clip;
        ClipTelemetry.Started(clip);
    }

    public void SetTackleClipSpeed(float speed) => _player.SpeedScale = speed;

    public bool TackleClipFinished(float marginSeconds) => !_player.IsPlaying() ||
        _playing is { } clip && !LoopClips.Contains(clip) &&
        _player.CurrentAnimationPosition >= _player.CurrentAnimationLength - marginSeconds;

    public float AdvanceTackleClip(float seconds)
    {
        _player.Advance(seconds);
        return _player.IsPlaying() ? (float)_player.CurrentAnimationPosition : float.MaxValue;
    }

    public void StartPhysicsTackle()
    {
        _player.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
        _locomotion.ClearMotion();
        Footwork?.Clear();
        Layer?.Clear();
        BodyPolish?.ClearFocus();
        _oneShot = null;
        _oneShotExitSeconds = null;
        _oneShotHoldRemainingSeconds = 0;
        _stateClip = null;
    }

    public void ApplyPhysicsTacklePose(in TackleBodyPose pose)
    {
        if (Ragdoll is { } ragdoll)
        {
            ragdoll.SetRagdollPose(pose);
            ragdoll.ApplyPoseNow();
        }
    }

    public void StartPairedFinish(string clip)
    {
        _player.CallbackModeProcess = AnimationMixer.AnimationCallbackModeProcess.Manual;
        PlayOneShot(clip, blend: 0, allowEarlyExit: false);
        _player.Advance(0);
    }

    public void SamplePairedFinish(float seconds)
    {
        if (_playing is ContactAnimationPlan.WrapDriveFinish or ContactAnimationPlan.WrapDrivenDown or
            ContactAnimationPlan.WrapDrivenDownRight)
        {
            _player.Seek(Math.Min(seconds, _player.CurrentAnimationLength - 0.001), update: true, updateOnly: true);
        }
    }

    public void SetWrappingSustain(bool wrapping)
    {
        if (_wrappingSustain && !wrapping && ContactAnimationPlan.IsWrap(_oneShot) && _player.IsPlaying())
        {
            _player.SpeedScale = 1f;
        }

        _wrappingSustain = wrapping;
    }

    public void MarkTackleDiveSettle(bool settleToGrounded) => _tackleDiveSettleToGrounded = settleToGrounded;

    public string? StateClip => _stateClip;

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

        Hands?.SetSpotHold(Playing is { } holding && holding.StartsWith("Holder", StringComparison.Ordinal) && holding != "HolderRelease" ? HoldTip : null, HoldRight);
        _locomotion.AdvanceLean(delta);
        if (_ragdollFade > 0 && Ragdoll is { } fading)
        {
            _ragdollFade = (float)Math.Max(0, _ragdollFade - Math.Max(0, delta));
            if (_ragdollFade <= 0)
            {
                fading.Deactivate();
            }
            else
            {
                fading.SetBlendWeight(Mathf.SmoothStep(0f, 1f, _ragdollFade / _ragdollFadeLength));
            }
        }

        if (_oneShot is null || InTackleContact)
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
        if (_wrappingSustain && ContactAnimationPlan.IsWrap(_oneShot) &&
            (!_player.IsPlaying() || _player.CurrentAnimationPosition >= 0.62f))
        {
            if (!_player.IsPlaying() && _clips.TryGetValue(_oneShot, out StringName? wrapAnim))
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
            if (ChainAfter(finished))
            {
                return;
            }

            if (_stateClip is { } state)
            {
                PlayLoop(state, 0.15, playbackScale: _stateSpeed);
            }
        }
    }

    /// <summary>
    /// What follows a finished one-shot that does not end on its feet. A confirmed dive settles into the downed
    /// loop; a dive that landed without a finish rises through the get-up instead of popping to the gait.
    /// </summary>
    private bool ChainAfter(string finished)
    {
        if (ContactAnimationPlan.Afterwards(finished) is { } next && HasClip(next))
        {
            PlayOneShot(next, 0, 0.14, allowEarlyExit: false);
            return true;
        }

        if (finished != ContactAnimationPlan.TackleDive && !ContactAnimationPlan.EndsOnTheGround(finished))
        {
            return false;
        }

        if (_stateClip == ContactAnimationPlan.Grounded)
        {
            // Down where he landed, by the simulation's word or the whistle's.
            PlayLoop(ContactAnimationPlan.Grounded, 0.14, playbackScale: 1f);
            return true;
        }

        if (_tackleDiveSettleToGrounded)
        {
            _tackleDiveSettleToGrounded = false;
            _stateClip = ContactAnimationPlan.Grounded;
            PlayLoop(ContactAnimationPlan.Grounded, 0.14, playbackScale: 1f);
            return true;
        }

        if (!_clips.ContainsKey(ContactAnimationPlan.GetUp))
        {
            return false;
        }

        PlayOneShot(ContactAnimationPlan.GetUp, 0, 0.16, allowEarlyExit: false);
        return true;
    }

    public double ClipPosition => _player.IsPlaying() ? _player.CurrentAnimationPosition : 0;

    public bool TryContinueThrow(string clip, float releaseSeconds, float earlyExitSeconds)
    {
        if (_playing != clip || !_player.IsPlaying())
        {
            return false;
        }

        _player.Seek(releaseSeconds, update: false);
        _player.SpeedScale = 1.0f;
        _oneShot = clip;
        _oneShotExitSeconds = earlyExitSeconds;
        _oneShotAllowEarlyExit = true;
        LastStartedClip = clip;
        return true;
    }

    public void UpdateLocomotion(PracticeMotion motion, bool snap)
    {
        if (snap)
        {
            Reset();
        }

        // A fading tackle pose only covers the clip underneath, which already has to run.
        if (InTackleContact || Ragdoll is { IsRagdollActive: true } && _ragdollFade <= 0)
        {
            return;
        }

        if (_oneShot is not null)
        {
            BodyPolish?.UpdateMotion(motion, PolishClipName);
            if (_paused || _oneShotHoldRemainingSeconds > 0)
            {
                return;
            }

            if (_wrappingSustain && ContactAnimationPlan.IsTackleContact(_oneShot))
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
                if (ChainAfter(finished))
                {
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
            double stateBlend = ContactAnimationPlan.IsLineStance(state) || state is ContactAnimationPlan.CarryProtect
                ? 0.18
                : 0.15;
            PlayLoop(state, stateBlend, playbackScale: _stateSpeed);
            BodyPolish?.UpdateMotion(motion, PolishClipName);
            return;
        }

        _playing = _locomotion.Play(motion, _playing, snap);
        BodyPolish?.UpdateMotion(motion, PolishClipName);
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
            if (_stancePhaseOffset > 0f && (clip is "Idle" or "PreSnap" or
                ContactAnimationPlan.OffensiveLineStance or ContactAnimationPlan.DefensiveLineStance or
                ContactAnimationPlan.BlockDrive or ContactAnimationPlan.BullRushDrive ||
                ContactAnimationPlan.LineLoops.Contains(clip)))
            {
                _player.Seek(_stancePhaseOffset * _player.CurrentAnimationLength, update: false);
            }

            _playing = clip;
            ClipTelemetry.Started(clip);
        }

        _locomotion.ClearMotion();
        _player.SpeedScale = Mathf.Clamp(playbackScale, 0.5f, 1.5f);
        BodyPolish?.SetClip(PolishClipName);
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
        // The mixer advances a crossfade in scaled clip time; scale it so the blend lasts its real-time length.
        float scale = float.IsFinite(playbackScale) && playbackScale > 0 ? playbackScale : 1;
        _player.Play(animation, blend * scale);
        Animation? played = _player.GetAnimation(animation);
        _player.Seek(Mathf.Clamp(seekSeconds, 0, played?.Length ?? 0), update: false);
        _player.SpeedScale = scale;
        _playing = clip;
        LastStartedClip = clip;
        ClipTelemetry.Started(clip);
        BodyPolish?.SetClip(PolishClipName);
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

        StadiumPresentation.PolishPlayer(model);
    }
}

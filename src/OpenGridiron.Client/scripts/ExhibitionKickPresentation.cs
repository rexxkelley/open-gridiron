// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Teams;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

internal readonly record struct KickCameraPose(
    Vector3 Position,
    Vector3 LookTarget,
    Basis Basis,
    float FovDegrees,
    float PitchDegrees);

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "The Godot scene tree owns the attached presentation nodes.")]
internal sealed class ExhibitionKickPresentation
{
    internal const float StrikeSeconds = 0.65f;

    /// <summary>The scripted unit's snapper: the middle of the line, over the ball.</summary>
    private const int SnapperIndex = 5;
    private const float ScriptedSnapSeconds = 0.08f;
    private const float ScriptedCatchSeconds = 0.46f;

    /// <summary>HolderPlace "Catch" marker (frame 21 at 60 FPS).</summary>
    internal const float HolderCatchSeconds = 20f / 60f;

    /// <summary>LongSnap starts a few frames in, so the hands whip back as the ball leaves.</summary>
    internal const float LongSnapLeadSeconds = 0.05f;
    private const float OutcomeSeconds = 0.85f;
    private const float Yard = (float)FootballUnits.MetersPerYard;
    private const float UprightHeightMeters = 35f * (float)FootballUnits.MetersPerFoot;
    private const float PostRadiusMeters = 0.055f;
    private readonly Node3D _root;
    private readonly Camera3D _camera;
    private readonly ContactActor[] _actors = new ContactActor[22];
    private readonly PlayerSnapshot[] _poses = new PlayerSnapshot[22];
    private readonly PassingBallVisual _ball;
    private readonly Node3D _tee;
    private ContactActor? _liveCarrier;
    private PassingSnapshot? _heldBall;
    private readonly ExhibitionKickLeg? _leg;
    private readonly Node3D _landingZoneRoot;
    private readonly MeshInstance3D _landingZoneFill;
    private readonly ShaderMaterial _landingZoneFillMaterial;
    private readonly MeshInstance3D _landingZoneGoalEdge;
    private readonly MeshInstance3D _landingZoneFrontEdge;
    private readonly MultiMeshInstance3D _landingZoneTicks;
    private readonly Node3D _catchCueRoot;
    private readonly MeshInstance3D _catchCueRing;
    private readonly MeshInstance3D _catchCueCrossA;
    private readonly MeshInstance3D _catchCueCrossB;
    private readonly StandardMaterial3D _catchCueMaterial;
    private readonly Node3D _aimGuideRoot;
    private readonly MeshInstance3D _aimGuideLine;
    private readonly MeshInstance3D _aimGuideRing;
    private readonly MeshInstance3D _aimGuidePost;
    private readonly StandardMaterial3D _aimGuideMaterial;
    private readonly CanvasLayer _kickoffFadeLayer;
    private readonly ColorRect _kickoffFadeRect;
    private float _kickoffFadeRemaining;
    private readonly KickoffGroundContactDeduplicator _groundContactDedup = new();
    private RulesetDefinition _ruleset = new();
    private KickoffLandingZoneBounds _landingZoneBounds;
    private KickoffZoneStatus _catchCueStatus = KickoffZoneStatus.InLandingZone;
    private FieldPoint? _committedGroundPoint;
    private TeamDefinition? _kickingTeam;
    private TeamDefinition? _receivingTeam;
    private Func<TeamSide, PlayerId, PlayerConditionSnapshot>? _conditionLookup;
    private ActorRosterIdentity[]? _rosterIdentities;
    private bool _humanKicking;
    private bool _humanReceiving;
    private KickKind _kind;
    private KickOutcomeSnapshot? _kick;
    private KickoffFrame? _kickoff;
    private KickTrajectory _trajectory;
    private float _line;
    private int _direction;
    private float _crossbarHeight = 3.048f;
    private float _goalpostHalfWidth = 2.8194f;

    internal const float GoalpostClearanceMeters = 1.8f;
    // Returner depth, in metres short of the clearance plane, over which the clearance fades out. Deeper catches
    // (toward and into the end zone) keep the camera behind the posts instead.
    internal const float GoalpostNoClearanceShortMeters = 9.3f;
    internal const float GoalpostFullClearanceShortMeters = 14.3f;
    private KickCameraPose _currentCameraPose;
    private float _elapsed;
    private bool _catchPlayed;
    private bool _snapPlayed;
    private bool _holdPlayed;
    private bool _live;
    private KickLiveSnapshot? _liveCurrent;
    private DeadBallMotion? _scoredBallFlight;
    private float _scoredBallSeconds;
    private TeamId _liveReceivingTeam;
    private int _liveLaunchTick;

    public ExhibitionKickPresentation(Node3D scene, TeamSide team, Color kicking, Color receiving)
    {
        Team = team;
        _root = new Node3D { Name = "ExhibitionSpecialTeams" };
        scene.AddChild(_root);
        for (int i = 0; i < _actors.Length; i++)
        {
            PlayerSnapshot pose = Pose(i, default, default, i < 11 ? 1 : -1);
            string defaultRole = i == 0 ? "K" : i == 21 ? "KR" : "ST";
            var actor = new ContactActor(_root, pose, i < 11 ? kicking : receiving,
                allowRig: true, 1.86f, 0.31f, defaultRole);
            actor.SetJerseyNumber(i + 1, $"{defaultRole} #{i + 1}", defaultRole);
            actor.ShowIdentity(i == 0 || i == 21);
            _actors[i] = actor;
            _poses[i] = pose;
        }

        _leg = ExhibitionKickLeg.Attach(_actors[0].Root);
        _ball = new PassingBallVisual(_root);

        // A kicking tee under the kickoff spot holds the ball upright at the authoritative height until the foot
        // arrives.
        _tee = new Node3D { Name = "KickoffTee", Visible = false };
        _root.AddChild(_tee);
        _tee.AddChild(new MeshInstance3D
        {
            Name = "TeeStem",
            Mesh = new CylinderMesh
            {
                TopRadius = 0.011f, BottomRadius = 0.022f, Height = TeeTopMeters, RadialSegments = 10, Rings = 1,
                Material = PracticeField.Material(new Color("#e8610f"))
            },
            Position = new Vector3(0, TeeTopMeters / 2, 0)
        });
        _tee.AddChild(new MeshInstance3D
        {
            Name = "TeeBase",
            Mesh = new CylinderMesh
            {
                TopRadius = 0.034f, BottomRadius = 0.034f, Height = 0.012f, RadialSegments = 14, Rings = 1,
                Material = PracticeField.Material(new Color("#141414"))
            },
            Position = new Vector3(0, 0.006f, 0)
        });

        // Issue #39: Dynamic-kickoff landing zone overlay + advisory projected catch/landing cue.
        _landingZoneRoot = new Node3D { Name = "KickoffLandingZone", Visible = false };
        _root.AddChild(_landingZoneRoot);
        // Broadcast-style overlay rather than a lit tinted slab: faint diagonal hatching across the zone that
        // brightens toward its goal-line and front edges and fades out at the sidelines, unshaded so stadium
        // lighting never turns it into a solid teal block.
        _landingZoneFillMaterial = new ShaderMaterial { Shader = new Shader { Code = LandingZoneFillShader } };
        _landingZoneFillMaterial.SetShaderParameter("zone_size", new Vector2(18.288f, 48.768f));
        _landingZoneFill = new MeshInstance3D
        {
            Name = "LandingZoneFill",
            Position = new Vector3(0f, 0.020f, 0f),
            Mesh = new PlaneMesh { Size = new Vector2(18.288f, 48.768f), Material = _landingZoneFillMaterial },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _landingZoneRoot.AddChild(_landingZoneFill);

        StandardMaterial3D edgeMat = PracticeField.Material(new Color("#5ee2ff") with { A = 0.88f });
        edgeMat.Transparency = BaseMaterial3D.TransparencyEnum.Alpha;
        _landingZoneGoalEdge = new MeshInstance3D
        {
            Name = "LandingZoneGoalEdge",
            Mesh = new PlaneMesh { Size = new Vector2(0.18f, 48.768f), Material = edgeMat },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _landingZoneFrontEdge = new MeshInstance3D
        {
            Name = "LandingZoneFrontEdge",
            Mesh = new PlaneMesh { Size = new Vector2(0.22f, 48.768f), Material = edgeMat },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _landingZoneRoot.AddChild(_landingZoneGoalEdge);
        _landingZoneRoot.AddChild(_landingZoneFrontEdge);

        // Non-color-only chevron/hash ticks along the front edge of the landing zone.
        var tickMulti = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new PlaneMesh { Size = new Vector2(0.55f, 0.18f), Material = edgeMat },
            InstanceCount = 10
        };
        _landingZoneTicks = new MultiMeshInstance3D
        {
            Name = "LandingZoneTicks",
            Multimesh = tickMulti,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _landingZoneRoot.AddChild(_landingZoneTicks);

        _catchCueMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color("#ffd36e", 0.92f)
        };
        _catchCueRoot = new Node3D { Name = "KickoffCatchCue", Visible = false };
        _catchCueRing = new MeshInstance3D
        {
            Name = "CatchCueRing",
            Position = new Vector3(0f, 0.027f, 0f),
            Mesh = new TorusMesh { InnerRadius = 0.68f, OuterRadius = 0.84f, Rings = 28, RingSegments = 8 },
            Scale = new Vector3(1f, 0.22f, 1f),
            MaterialOverride = _catchCueMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _catchCueCrossA = new MeshInstance3D
        {
            Name = "CatchCueCrossA",
            Position = new Vector3(0f, 0.028f, 0f),
            Mesh = new BoxMesh { Size = new Vector3(1.15f, 0.02f, 0.12f), Material = _catchCueMaterial },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _catchCueCrossB = new MeshInstance3D
        {
            Name = "CatchCueCrossB",
            Position = new Vector3(0f, 0.028f, 0f),
            Mesh = new BoxMesh { Size = new Vector3(0.12f, 0.02f, 1.15f), Material = _catchCueMaterial },
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _catchCueRoot.AddChild(_catchCueRing);
        _catchCueRoot.AddChild(_catchCueCrossA);
        _catchCueRoot.AddChild(_catchCueCrossB);
        _root.AddChild(_catchCueRoot);

        // Read-only aim ruler shown while the human kick meter is open. The controller feeds it the
        // resolver's noise-free preview; it never moves the ball or decides a result.
        _aimGuideMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
            AlbedoColor = new Color("#ffd36e")
        };
        _aimGuideRoot = new Node3D { Name = "KickAimGuide", Visible = false };
        var lineMesh = new ImmediateMesh();
        _aimGuideLine = new MeshInstance3D
        {
            Name = "KickAimGuideLine",
            Mesh = lineMesh,
            MaterialOverride = _aimGuideMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _aimGuideRing = new MeshInstance3D
        {
            Name = "KickAimGuideRing",
            Mesh = new TorusMesh { InnerRadius = 0.55f, OuterRadius = 0.76f, Rings = 28, RingSegments = 8 },
            Scale = new Vector3(1f, 0.20f, 1f),
            MaterialOverride = _aimGuideMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _aimGuidePost = new MeshInstance3D
        {
            Name = "KickAimGuidePost",
            Mesh = new BoxMesh { Size = Vector3.One },
            MaterialOverride = _aimGuideMaterial,
            CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
        };
        _aimGuideRoot.AddChild(_aimGuideLine);
        _aimGuideRoot.AddChild(_aimGuideRing);
        _aimGuideRoot.AddChild(_aimGuidePost);
        _root.AddChild(_aimGuideRoot);

        _camera = new Camera3D { Name = "SpecialTeamsCamera", Fov = 52, Far = 400 };
        _root.AddChild(_camera);

        _kickoffFadeLayer = new CanvasLayer { Name = "KickoffBroadcastFade", Layer = 0 };
        _kickoffFadeRect = new ColorRect
        {
            Name = "FadeCurtain",
            Color = new Color(0f, 0f, 0f, 0f),
            Visible = false,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            AnchorLeft = 0f,
            AnchorTop = 0f,
            AnchorRight = 1f,
            AnchorBottom = 1f
        };
        _kickoffFadeLayer.AddChild(_kickoffFadeRect);
        _root.AddChild(_kickoffFadeLayer);
    }

    public TeamSide Team { get; }
    public Camera3D Camera => _camera;
    public KickCameraPose CurrentCameraPose => _currentCameraPose;
    public bool Playing => _live || _kick is not null || _kickoff is not null;
    public bool PlayingKickoff => _kickoff is not null;
    public bool Showing => _root.Visible;
    public bool Live => _live;
    internal KickLiveSnapshot? LiveSnapshotForCheck => _liveCurrent;
    internal KickLiveSnapshot? LastLiveSnapshotForCheck { get; private set; }
    internal Vector3 BallPositionForCheck => _ball.Root.Position;
    internal bool BallVisibleForCheck => _ball.Root.IsVisibleInTree();
    internal bool BallHeldForCheck => _ball.Held;
    internal Vector3 BallWorldForCheck => _ball.Root.GlobalPosition;
    internal bool TeeVisibleForCheck => _tee.Visible;
    internal Vector3 TeeTopForCheck => _tee.GlobalPosition + Vector3.Up * TeeTopMeters;
    /// <summary>The ball's long axis (root +X, tip to tip) in the world, and its lower tip on the tee.</summary>
    internal Vector3 BallLongAxisForCheck => _ball.Root.GlobalBasis.X.Normalized();
    internal Vector3 BallTipForCheck => _ball.Root.GlobalPosition - BallLongAxisForCheck * BallHalfLengthMeters;

    /// <summary>
    /// The live returner's actor in the play world. While he carries the committed ball it is drawn in his
    /// high-and-tight tuck, like any other carrier, instead of at the authority's body-centre carry point.
    /// </summary>
    public void SetLiveCarrier(ContactActor? carrier) => _liveCarrier = carrier;

    internal bool LandingZoneVisibleForCheck => _landingZoneRoot.Visible;
    internal KickoffLandingZoneBounds LandingZoneBoundsForCheck => _landingZoneBounds;
    internal bool CatchCueVisibleForCheck => _catchCueRoot.Visible;
    internal Vector3 CatchCuePositionForCheck => _catchCueRoot.Position;
    internal KickoffZoneStatus CatchCueStatusForCheck => _catchCueStatus;
    internal long? LastGroundContactTickForCheck => _groundContactDedup.LastGroundContactTick;
    internal ContactActor GetActorForCheck(int index) => _actors[index];
    public bool OutcomeVisible => _live
        ? _liveCurrent?.Outcome is not null
        : _kickoff is { } kickoff ? kickoff.Outcome is not null : Playing && _elapsed >= ResolutionSeconds;
    public bool Complete => _live
        ? _liveCurrent?.Phase == KickLivePhase.Dead
        : OutcomeVisible && _elapsed >= (_kickoff is { } kickoff
            ? StrikeSeconds + kickoff.ElapsedTicks / (float)ExhibitionMatch.TickRateHz : ResolutionSeconds) + OutcomeSeconds;
    private float ResolutionSeconds => StrikeSeconds + _trajectory.HangTime + ReturnSeconds + RecoverySeconds;
    private float ReturnSeconds => _kick is { ResultKind: KickResultKind.Returned } kick
        ? Math.Clamp(MathF.Abs(kick.FinalSpotXMeters - kick.LandingSpotMeters.X) / 7, 0.45f, 4f)
        : 0;
    private float RecoverySeconds => _kick is
    {
        ResultKind: KickResultKind.OnsideRecoveredKicking or
        KickResultKind.OnsideRecoveredReceiving
    } kick
        ? Math.Clamp(MathF.Abs(kick.FinalSpotXMeters - kick.LandingSpotMeters.X) / 8, 0.30f, 1.6f) : 0;

    public void SetRosterTeams(TeamDefinition kickingTeam, TeamDefinition receivingTeam,
        bool humanKicking = false, bool humanReceiving = false,
        Func<TeamSide, PlayerId, PlayerConditionSnapshot>? conditionLookup = null)
    {
        ArgumentNullException.ThrowIfNull(kickingTeam);
        ArgumentNullException.ThrowIfNull(receivingTeam);
        bool teamsChanged = !ReferenceEquals(_kickingTeam, kickingTeam) || !ReferenceEquals(_receivingTeam, receivingTeam);
        _kickingTeam = kickingTeam;
        _receivingTeam = receivingTeam;
        _humanKicking = humanKicking;
        _humanReceiving = humanReceiving;
        _conditionLookup = conditionLookup;
        if (teamsChanged || _rosterIdentities is null || conditionLookup is not null)
        {
            ApplyRosterIdentities();
        }
    }

    /// <summary>
    /// Draws the meter's read-only aim line, landing ring and end-line height marker. Presentation
    /// only: it does not alter the ball, formations, camera or the authoritative kick result.
    /// </summary>
    public void ShowAimGuide(KickPreviewSnapshot preview, bool onTarget)
    {
        if (!Showing)
        {
            return;
        }

        bool goalKick = _kind is KickKind.FieldGoal or KickKind.ExtraPoint;
        FieldPoint end = goalKick && preview.EndLineCrossingYMeters is { } crossingY
            ? new FieldPoint(_direction * (float)FieldDimensions.Reference.EndLineXMeters, crossingY, 0.045f)
            : preview.LandingSpotMeters with { Z = 0.045f };
        if (!float.IsFinite(end.X) || !float.IsFinite(end.Y))
        {
            HideAimGuide();
            return;
        }

        _aimGuideRoot.Visible = true;
        _aimGuideMaterial.AlbedoColor = onTarget
            ? new Color("#7ee787e0")
            : new Color("#ff6b6be0");
        FieldPoint origin = Origin(_kind, _line, _direction);
        var mesh = (ImmediateMesh)_aimGuideLine.Mesh;
        mesh.ClearSurfaces();
        mesh.SurfaceBegin(Mesh.PrimitiveType.LineStrip, _aimGuideMaterial);
        mesh.SurfaceAddVertex(PracticeField.Point(origin with { Z = 0.05f }));
        mesh.SurfaceAddVertex(PracticeField.Point(end));
        mesh.SurfaceEnd();
        _aimGuideRing.Position = PracticeField.Point(end);
        float? crossingHeight = goalKick ? preview.EndLineCrossingZMeters : null;
        _aimGuidePost.Visible = crossingHeight.HasValue;
        if (crossingHeight is { } crossingZ)
        {
            float height = Math.Clamp(crossingZ, 0.2f, 24f);
            _aimGuidePost.Position = PracticeField.Point(new FieldPoint(end.X, end.Y, height * 0.5f));
            _aimGuidePost.Scale = new Vector3(0.10f, height, 0.10f);
        }

        AimGuideEndForCheck = end;
    }

    public void HideAimGuide()
    {
        _aimGuideRoot.Visible = false;
        _aimGuidePost.Visible = false;
        AimGuideEndForCheck = null;
    }

    internal bool AimGuideVisibleForCheck => _aimGuideRoot.Visible;
    internal FieldPoint? AimGuideEndForCheck { get; private set; }

    public ActorRosterIdentity? GetActorIdentity(int index) => _rosterIdentities is not null && index >= 0 && index < _rosterIdentities.Length
            ? _rosterIdentities[index]
            : null;

    public (int ControlledIndex, int? CarrierIndex) ActiveParticipantIndices()
    {
        if (_kickoff is { } frame)
        {
            int? carrier = frame.Fielded ? 21 : null;
            int controlled = frame.Fielded ? (_humanReceiving ? 21 : _humanKicking ? 5 : 21) : (_humanReceiving ? 21 : 0);
            return (controlled, carrier);
        }

        if (_kick is { ResultKind: KickResultKind.Returned } && Math.Max(0f, _elapsed - StrikeSeconds) >= _trajectory.HangTime)
        {
            return (21, 21);
        }

        // Before and during flight the controlled ring belongs to the human's own unit: a human receiving an AI kick
        // controls the returner, never the opposing kicker.
        return (_humanReceiving && !_humanKicking ? 21 : 0, null);
    }

    /// <summary>
    /// The authority's read-only pre-snap alignment for a kick kind
    /// (<see cref="ExhibitionMatch.PreviewLiveKickAlignment"/>). With it the waiting unit stands where the live kick
    /// will line it up, so the hand-off to the live play does not pop players into new spots.
    /// </summary>
    public Func<KickKind, KickLiveSnapshot?>? AlignmentSource { get; set; }

    /// <param name="delta">Frame time, used to walk the unit to a changed call's alignment.</param>
    /// <param name="enterFrom">
    /// Optional on-screen poses (huddle or after-play, kicking team first) the unit jogs from on its first show,
    /// so a special-teams call never pops the 22 players onto their kick alignment.
    /// </param>
    public void Preview(ExhibitionSnapshot snapshot, KickKind kind, double delta = 0, MatchSnapshot? enterFrom = null)
    {
        HideAimGuide();
        int direction = snapshot.DownDistance.IsKickoff ? -snapshot.DownDistance.AttackSign : snapshot.DownDistance.AttackSign;
        float line = IsTee(kind) ? (snapshot.Config.Ruleset.KickoffSpotYards - 50) * Yard * direction
            : ExhibitionHuddleTransition.LineX(snapshot.DownDistance);
        float crossbarHeight = snapshot.Config.Ruleset.CrossbarHeightMeters;
        float halfWidth = snapshot.Config.Ruleset.WidthMeters * 0.5f;
        _ruleset = snapshot.Config.Ruleset;
        KickLiveSnapshot? alignment = AlignmentSource?.Invoke(kind);
        bool kindChanged = _kind != kind;
        bool sameSpot = Showing && !Playing && _direction == direction && _line == line &&
            _crossbarHeight == crossbarHeight && _goalpostHalfWidth == halfWidth;
        if (sameSpot && !kindChanged && ReferenceEquals(alignment, _alignment))
        {
            ReclaimCamera();
            UpdateKickoffVisualCues();
            AdvanceKickoffFade((float)Math.Max(0, delta));
            if (_gliding)
            {
                Render((float)Math.Max(0, delta), snap: false);
            }

            return;
        }

        if (sameSpot)
        {
            // A different call at the same spot (punt to field goal, a new block look): the unit walks to its new
            // alignment instead of snapping there.
            _kind = kind;
            ReclaimCamera();
            SetAlignment(alignment);
            _landingZoneBounds = KickoffCueMath.ComputeLandingZone(_ruleset, _direction, FieldDimensions.Reference.WidthMeters);
            ApplyRosterIdentities();
            AdvanceKickoffFade((float)Math.Max(0, delta));
            _gliding = true;
            Render((float)Math.Max(0, delta), snap: false);
            return;
        }

        _root.Show();
        _camera.MakeCurrent();
        _kind = kind;
        _line = line;
        _direction = direction;
        _crossbarHeight = crossbarHeight;
        _goalpostHalfWidth = halfWidth;
        _elapsed = 0;
        _kick = null;
        _kickoff = null;
        _live = false;
        _liveCurrent = null;
        _catchPlayed = false;
        _snapPlayed = false;
        _holdPlayed = false;
        _groundContactDedup.Reset();
        _committedGroundPoint = null;
        _landingZoneBounds = KickoffCueMath.ComputeLandingZone(_ruleset, _direction, FieldDimensions.Reference.WidthMeters);
        SetAlignment(alignment);
        _gliding = false;
        ApplyRosterIdentities();
        foreach (ContactActor actor in _actors)
        {
            actor.Reset();
            actor.SetPaused(false);
            actor.Root.Show();
        }

        Render(0, snap: true);
        if (IsTee(kind))
        {
            // A kickoff establishing shot cuts cleanly to the already-set units behind a brief broadcast fade
            // instead of visibly snapping 22 players onto the opposite side of the field.
            BeginKickoffFade();
        }
        else
        {
            ClearKickoffFade();
        }

        if (enterFrom is { Players.Count: 22 } && !IsTee(kind))
        {
            // Start every player where the viewer last saw him and let the glide walk him onto the alignment.
            for (int i = 0; i < _actors.Length; i++)
            {
                PlayerSnapshot from = enterFrom.Players[i];
                PlayerSnapshot pose = new(_poses[i].EntityId, _poses[i].PlayerId, _poses[i].TeamId,
                    from.PositionMeters with { Z = 0 }, default, from.HeadingRadians);
                UpdateActor(i, pose, default, 0, snap: true, lineStance: false);
            }

            _gliding = true;
        }
    }

    /// <summary>
    /// The pre-kick view owns the screen for as long as it previews. Another camera can take over meanwhile (the play
    /// world rebuilding its own camera for the called formation), and that camera sits unposed at the field origin, so
    /// the aiming view dropped to a turf-level shot. Every preview frame therefore takes the screen back.
    /// </summary>
    internal Camera3D CameraForCheck => _camera;

    private void ReclaimCamera()
    {
        if (!_camera.Current)
        {
            _camera.MakeCurrent();
        }
    }

    /// <summary>Where each committed player stands in the pre-kick view, for the hand-off to the live play.</summary>
    internal Dictionary<PlayerId, Vector3> AlignedActorPositions()
    {
        var positions = new Dictionary<PlayerId, Vector3>();
        if (_alignment is not { } alignment || !Showing || Playing)
        {
            return positions;
        }

        for (int i = 0; i < _actors.Length; i++)
        {
            if (_alignmentSlot[i] >= 0)
            {
                positions[alignment.Players.Players[_alignmentSlot[i]].PlayerId] = _actors[i].Root.Position;
            }
        }

        return positions;
    }

    /// <summary>Active pre-kick stance clip for each committed player, carried into the live kick actors.</summary>
    internal Dictionary<PlayerId, string> AlignedActorStances()
    {
        var stances = new Dictionary<PlayerId, string>();
        if (_alignment is not { } alignment || !Showing || Playing)
        {
            return stances;
        }

        for (int i = 0; i < _actors.Length; i++)
        {
            if (_alignmentSlot[i] >= 0 && (_actors[i].SpecialStance ?? _actors[i].StateClip) is { } stance)
            {
                stances[alignment.Players.Players[_alignmentSlot[i]].PlayerId] = stance;
            }
        }

        return stances;
    }

    internal Dictionary<PlayerId, ContactActor> AlignedActorsForCheck()
    {
        var actors = new Dictionary<PlayerId, ContactActor>();
        if (_alignment is not { } alignment || !Showing)
        {
            return actors;
        }

        for (int i = 0; i < _actors.Length; i++)
        {
            if (_alignmentSlot[i] >= 0)
            {
                actors[alignment.Players.Players[_alignmentSlot[i]].PlayerId] = _actors[i];
            }
        }

        return actors;
    }

    internal const float KickoffFadeSeconds = 0.45f;
    internal bool KickoffFadeActiveForCheck => _kickoffFadeRect.Visible && _kickoffFadeRemaining > 0f;
    internal float KickoffFadeAlphaForCheck => _kickoffFadeRect.Visible ? _kickoffFadeRect.Color.A : 0f;

    private void BeginKickoffFade()
    {
        _kickoffFadeRemaining = KickoffFadeSeconds;
        _kickoffFadeRect.Color = new Color(0f, 0f, 0f, 1f);
        _kickoffFadeRect.Visible = true;
    }

    private void AdvanceKickoffFade(float delta)
    {
        if (_kickoffFadeRemaining <= 0f || delta <= 0f)
        {
            return;
        }

        _kickoffFadeRemaining = MathF.Max(0f, _kickoffFadeRemaining - delta);
        if (_kickoffFadeRemaining <= 0f)
        {
            ClearKickoffFade();
            return;
        }

        float alpha = Mathf.SmoothStep(0f, 1f, _kickoffFadeRemaining / KickoffFadeSeconds);
        _kickoffFadeRect.Color = new Color(0f, 0f, 0f, alpha);
        _kickoffFadeRect.Visible = true;
    }

    private void ClearKickoffFade()
    {
        _kickoffFadeRemaining = 0f;
        _kickoffFadeRect.Color = new Color(0f, 0f, 0f, 0f);
        _kickoffFadeRect.Visible = false;
    }

    internal bool GlidingForCheck => _gliding;

    internal Vector3[] ActorPositionsForCheck() => [.. _actors.Select(static actor => actor.Root.Position)];

    private KickLiveSnapshot? _alignment;
    private readonly int[] _alignmentSlot = new int[22];
    private bool _gliding;

    /// <summary>Unit glide speed bounds, metres per second: finishes typical alignment shifts within ~1.5 s.</summary>
    private const float GlideMinSpeed = 5f;
    private const float GlideMaxSpeed = 9f;

    /// <summary>
    /// Maps the scripted slots onto the committed alignment by role: 0 the kicker or punter, 1 the holder, 5 the
    /// snapper, 21 the deepest receiver; the rest fill in roster order. Slots stay -1 without an alignment.
    /// </summary>
    private void SetAlignment(KickLiveSnapshot? alignment)
    {
        Array.Fill(_alignmentSlot, -1);
        _alignment = alignment is { Players.Players.Count: 22 } ? alignment : null;
        if (_alignment is null)
        {
            return;
        }

        IReadOnlyList<PlayerSnapshot> players = _alignment.Players.Players;
        int kickingTeam = Team == TeamSide.Home ? 1 : 2;
        var used = new bool[players.Count];
        FieldPoint ball = _alignment.Ball.PositionMeters with { Z = 0 };
        FieldPoint mark = Origin(_kind, _line, _direction) with { Z = 0 };
        bool place = _kind is KickKind.FieldGoal or KickKind.ExtraPoint;

        int Take(bool kicking, Func<PlayerSnapshot, float> score)
        {
            int best = -1;
            for (int index = 0; index < players.Count; index++)
            {
                if (used[index] || (players[index].TeamId.Value == kickingTeam) != kicking)
                {
                    continue;
                }

                if (best < 0 || score(players[index]) < score(players[best]))
                {
                    best = index;
                }
            }

            if (best >= 0)
            {
                used[best] = true;
            }

            return best;
        }

        float Depth(PlayerSnapshot player) => player.PositionMeters.X * _direction;
        _alignmentSlot[0] = place
            ? Take(true, Depth)
            : Take(true, player => FieldPoint.DistanceSquared(player.PositionMeters with { Z = 0 }, mark));
        _alignmentSlot[21] = Take(false, player => -Depth(player));
        if (!IsTee(_kind))
        {
            _alignmentSlot[SnapperIndex] = Take(true, player =>
                FieldPoint.DistanceSquared(player.PositionMeters with { Z = 0 }, ball with { X = _line }));
            _alignmentSlot[1] = Take(true, Depth);
        }

        for (int i = 0; i < _alignmentSlot.Length; i++)
        {
            if (_alignmentSlot[i] < 0)
            {
                _alignmentSlot[i] = Take(i < 11, player => player.PlayerId.Value);
            }
        }
    }

    public void Start(ExhibitionSnapshot before, KickOutcomeSnapshot kick)
    {
        HideAimGuide();
        Preview(before, kick.Kind);
        ClearKickoffFade();
        _kick = kick;
        _trajectory = new KickTrajectory(Origin(_kind, _line, _direction), _direction, kick);
        UpdateKickoffVisualCues();
    }

    public void StartKickoff(ExhibitionSnapshot before, KickoffFrame kickoff)
    {
        HideAimGuide();
        Preview(before, KickKind.Kickoff);
        ClearKickoffFade();
        _kickoff = kickoff;
        if (_groundContactDedup.TryConsume(kickoff.FirstGroundContact, out FieldPoint groundPos))
        {
            _committedGroundPoint = groundPos;
        }

        UpdateKickoffVisualCues();
        UpdateKickoffActorCues();
    }

    public double AdvanceKickoffSetup(double seconds)
    {
        double setup = Math.Clamp(StrikeSeconds - _elapsed, 0, seconds);
        if (setup > 0)
        {
            Advance(setup);
        }

        return seconds - setup;
    }

    public void PresentKickoffFrame(KickoffFrame kickoff)
    {
        _kickoff = kickoff;
        if (_groundContactDedup.TryConsume(kickoff.FirstGroundContact, out FieldPoint groundPos))
        {
            _committedGroundPoint = groundPos;
        }

        const float tickSeconds = 1f / ExhibitionMatch.TickRateHz;
        _elapsed = StrikeSeconds + kickoff.ElapsedTicks * tickSeconds;
        Render(tickSeconds, snap: false);
    }

    public void EndKickoff()
    {
        HideAimGuide();
        _liveCarrier = null;
        ReleaseHeldBall();
        _kickoff = null;
        _committedGroundPoint = null;
        _live = false;
        _liveCurrent = null;
        _landingZoneRoot.Visible = false;
        _catchCueRoot.Visible = false;
    }

    /// <summary>
    /// Switches the special-teams view to the authoritative live kick. The scripted 22 actors stop
    /// positioning themselves; only the committed ball, camera and landing cues remain.
    /// </summary>
    public void BeginLive(ExhibitionSnapshot before, KickLiveSnapshot live, KickKind kind)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(live);
        live.Validate();
        Preview(before, kind);
        ClearKickoffFade();
        _liveCarrier = null;
        ReleaseHeldBall();
        _live = true;
        _liveCurrent = live;
        _liveReceivingTeam = new TeamId((before.KickingTeam ?? before.Possession) == TeamSide.Home ? 2 : 1);
        _liveLaunchTick = -1;
        _scoredBallFlight = null;
        _scoredBallSeconds = 0f;
        StrikePoint = null;
        LastLiveSnapshotForCheck = live;
        _kind = kind;
        _kick = null;
        _kickoff = null;
        _committedGroundPoint = null;
        _catchPlayed = false;
        _elapsed = StrikeSeconds + live.ElapsedTicks / (float)ExhibitionMatch.TickRateHz;
        foreach (ContactActor actor in _actors)
        {
            actor.Root.Hide();
        }

        if (_leg is not null)
        {
            _leg.Swing = 0;
            _leg.Phase = 0;
        }

        PresentLive(live, live, 1.0 / ExhibitionMatch.TickRateHz);
    }

    /// <summary>
    /// Presents one committed live kick tick. PlayView owns the 22 player poses; this view only moves
    /// the ball, landing cues and kick camera from <see cref="KickLiveSnapshot.Ball"/>.
    /// </summary>
    public void PresentLive(KickLiveSnapshot current, KickLiveSnapshot previous,
        double delta = 1.0 / ExhibitionMatch.TickRateHz)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(previous);
        _liveCurrent = current;
        LastLiveSnapshotForCheck = current;
        float liveSeconds = Math.Max(0, current.ElapsedTicks) / (float)ExhibitionMatch.TickRateHz;
        _elapsed = StrikeSeconds + liveSeconds;
        if (_scoredBallFlight is null && current.Outcome?.ResultKind == KickResultKind.Good && previous.Ball.InFlight)
        {
            FieldPoint velocity = previous.Ball.VelocityMetersPerSecond;
            var rotation = System.Numerics.Quaternion.CreateFromAxisAngle(FieldPoint.UnitZ, MathF.Atan2(velocity.Y, velocity.X));
            _scoredBallFlight = new DeadBallMotion(new BallSnapshot(new FootballId(1), BallPhase.Loose, null,
                current.Ball.PositionMeters, velocity, rotation, new FieldPoint(0f, -10f * _direction, 0f)));
        }

        BallSnapshot? scoredBall = _scoredBallFlight?.Sample(_scoredBallSeconds);
        FieldPoint ball = scoredBall?.PositionMeters ?? current.Ball.PositionMeters;
        _ball.Root.Visible = true;
        if (_liveLaunchTick < 0 && current.Phase != KickLivePhase.Setup)
        {
            _liveLaunchTick = current.ElapsedTicks;
            _liveLaunchBall = ball;
        }

        if (scoredBall is { } cosmetic)
        {
            _ball.Root.Position = PracticeField.Point(ball);
            _ball.Root.Quaternion = PassingVisualMath.ToGodot(cosmetic.Orientation);
        }
        else
        {
            PresentLiveBall(current, previous);
        }

        UpdateLiveVisualCues(current);

        float aspect = 16f / 9f;
        if (_camera.GetViewport() is { } viewport)
        {
            Vector2 rectSize = viewport.GetVisibleRect().Size;
            if (rectSize.X > 1f && rectSize.Y > 1f)
            {
                aspect = rectSize.X / rectSize.Y;
            }
        }

        float flightSeconds = _liveLaunchTick < 0 ? 0 :
            (current.ElapsedTicks - _liveLaunchTick + 1) / (float)ExhibitionMatch.TickRateHz;
        float hangTime = scoredBall is not null ? current.Outcome!.HangTimeSeconds :
            current.Ball.InFlight ? flightSeconds + TimeToLiveLanding(current.Ball) : flightSeconds;
        FieldPoint? landing = PredictLiveLanding(current.Ball);
        KickResultKind resultKind = current.Outcome?.ResultKind ?? KickResultKind.None;
        // The live view holds the setup framing for the strike beat after launch (SolveCameraPose subtracts it).
        float cameraClock = flightSeconds + _scoredBallSeconds;
        KickCameraPose targetPose = SolveCameraPose(
            _kind,
            _direction,
            Origin(_kind, _line, _direction),
            ball,
            null,
            LiveReturner(current, landing),
            landing,
            resultKind,
            cameraClock,
            hangTime,
            1f,
            _crossbarHeight,
            _goalpostHalfWidth,
            aspect,
            liveReturn: current.Ball.Carrier is not null);
        ApplyCameraPose(targetPose, (float)Math.Max(0, delta), snap: false);
        UpdateInputFrame(ReturnSwingProgress(_kind, resultKind, cameraClock, hangTime));

        // The live play world is created after this view and its follow camera claims the viewport on entering the
        // tree. The special-teams camera is the live kick view and the frame movement input is resolved against,
        // so it must stay the rendered camera for the whole live kick.
        if (Showing && _camera.IsInsideTree() && !_camera.Current)
        {
            _camera.MakeCurrent();
        }
    }

    // Keep a short beat after first turf contact for the bounce without waiting out a long roll.
    public float ScoredBallHoldSeconds => _scoredBallFlight is { } flight
        ? Math.Min(flight.DurationSeconds, (flight.FirstGroundSeconds ?? flight.DurationSeconds) + 0.65f)
        : 0f;

    public void AdvanceScoredBall(double seconds)
    {
        if (_scoredBallFlight is not null && _liveCurrent is { } live)
        {
            _scoredBallSeconds += (float)seconds;
            PresentLive(live, live, seconds);
        }
    }

    public void Advance(double seconds)
    {
        _elapsed += (float)seconds;
        Render((float)seconds, snap: false);
    }

    public void SetPaused(bool paused)
    {
        foreach (ContactActor actor in _actors)
        {
            actor.SetPaused(paused);
        }
    }

    public MatchSnapshot CapturePoses() => _liveCurrent?.Players ??
        new(new MatchId(1), new SimulationTick(1), _poses);

    public void PresentHuddle(MatchSnapshot poses, double seconds)
    {
        _ball.Root.Hide();
        _landingZoneRoot.Visible = false;
        _catchCueRoot.Visible = false;
        if (_leg is not null)
        {
            _leg.Swing = 0;
            _leg.Phase = 0;
        }

        for (int i = 0; i < _actors.Length; i++)
        {
            PlayerSnapshot pose = poses.Players[i];
            PracticeMotion motion = PracticeMotion.From(_poses[i], pose, Math.Max(0.001, seconds),
                LocomotionProfiles.WideReceiver);
            UpdateActor(i, pose, motion, seconds, snap: false, lineStance: false);
        }
    }

    public void Hide()
    {
        _root.Hide();
        HideAimGuide();
        ClearKickoffFade();
        _liveCarrier = null;
        ReleaseHeldBall();
        _kick = null;
        _kickoff = null;
        _live = false;
        _liveCurrent = null;
        _scoredBallFlight = null;
        _committedGroundPoint = null;
        _groundContactDedup.Reset();
        _landingZoneRoot.Visible = false;
        _catchCueRoot.Visible = false;
        SetPaused(true);
    }

    public void Free()
    {
        Hide();
        _root.QueueFree();
    }

    private void Render(float delta, bool snap)
    {
        if (_live)
        {
            if (_liveCurrent is { } live)
            {
                PresentLive(live, live, delta);
            }

            return;
        }

        bool tee = IsTee(_kind);
        bool punt = _kind == KickKind.Punt;
        bool placement = !tee && !punt;
        float approach = ExhibitionHuddleTransition.Ease(Math.Clamp(_elapsed / StrikeSeconds, 0, 1));
        float strikeTime = Math.Clamp((_elapsed - 0.48f) / 0.44f, 0, 1);
        float swing = MathF.Sin(strikeTime * MathF.PI);
        float flightSeconds = Math.Max(0, _elapsed - StrikeSeconds);
        FieldPoint origin = Origin(_kind, _line, _direction);
        FieldPoint ball = origin;
        if (_kickoff is { } kickoff)
        {
            ball = kickoff.BallPositionMeters;
            if (kickoff.Fielded)
            {
                ball += new FieldPoint(-_direction * 0.28f, 0.20f, 1.18f);
            }
        }
        else if (Playing && _elapsed >= StrikeSeconds)
        {
            ball = _trajectory.Sample(flightSeconds);
            if (RecoverySeconds > 0 && flightSeconds >= _trajectory.HangTime && _kick is { } onside)
            {
                float roll = Math.Clamp((flightSeconds - _trajectory.HangTime) / RecoverySeconds, 0, 1);
                ball.X = Mathf.Lerp(ball.X, onside.FinalSpotXMeters, roll);
                ball.Z += 0.16f * MathF.Abs(MathF.Sin(roll * MathF.Tau)) * (1 - roll);
            }
        }
        else if (!tee)
        {
            float snapProgress = Math.Clamp((_elapsed - 0.08f) / 0.38f, 0, 1);
            FieldPoint feed = origin + FieldPoint.UnitZ * (punt ? 0.55f : 0.48f);
            ball = FieldPoint.Lerp(new FieldPoint(_line, 0, 0.21f), feed, snapProgress);
            ball.Z += MathF.Sin(snapProgress * MathF.PI) * 0.37f;
            ball = FieldPoint.Lerp(ball, origin, Math.Clamp((_elapsed - 0.46f) / (StrikeSeconds - 0.46f), 0, 1));
        }

        bool moving = false;
        float fieldEnd = (float)FieldDimensions.Reference.EndLineXMeters - 1;
        float returnProgress = ReturnSeconds > 0
            ? Math.Clamp((flightSeconds - _trajectory.HangTime) / ReturnSeconds, 0, 1) : 0;
        for (int i = 0; i < _actors.Length; i++)
        {
            FieldPoint point = Formation(i, origin, tee, punt, placement, approach);
            if (placement && i >= 2)
            {
                // The rush meets the protection at the line as the holder sets the snap.
                point.X += _direction * (i < 11 ? 0.30f : -0.72f) * approach;
            }

            if (_kickoff is { } frame && i != 0 && frame.ElapsedTicks > 0)
            {
                FieldPoint target = frame.FlightTargetMeters with { Z = 0 };
                if (i == 21)
                {
                    point = frame.Fielded ? frame.BallPositionMeters :
                        FieldPoint.Lerp(point, target, Math.Clamp((float)frame.ElapsedTicks / frame.FlightTicks, 0, 1));
                    if (frame.Fielded && !_catchPlayed)
                    {
                        _actors[i].PlayCatch(Math.Max(0.5f, frame.FlightTargetMeters.Z));
                        _catchPlayed = true;
                    }
                }
                else if (frame.FirstGroundContact is { } ground)
                {
                    float pursuitTime = (frame.Tick.Value - ground.Tick.Value) / (float)ExhibitionMatch.TickRateHz;
                    target = (frame.Fielded ? frame.BallPositionMeters : target) +
                        new FieldPoint(0, (i % 11 - 5) * 1.5f, 0);
                    target.Y = Math.Clamp(target.Y, -23, 23);
                    float distance = FieldPoint.Distance(point, target);
                    float speed = i < 11 ? 8.5f : 4.5f;
                    point = FieldPoint.Lerp(point, target, Math.Clamp(pursuitTime * speed / Math.Max(1, distance), 0, 1));
                }
            }
            else if (_kick is { } kick && _elapsed > StrikeSeconds && i != 0 && !placement)
            {
                FieldPoint landing = kick.LandingSpotMeters with
                {
                    X = Math.Clamp(kick.LandingSpotMeters.X, -fieldEnd, fieldEnd),
                    Y = Math.Clamp(kick.LandingSpotMeters.Y, -23, 23),
                    Z = 0
                };
                if (i == 21 && kick.ResultKind is KickResultKind.Returned or KickResultKind.FairCatch or
                    KickResultKind.Touchback20 or KickResultKind.Touchback35)
                {
                    point = FieldPoint.Lerp(point, landing, Math.Clamp(flightSeconds / _trajectory.HangTime, 0, 1));
                    point.X += (kick.FinalSpotXMeters - landing.X) * returnProgress;
                    if (flightSeconds >= _trajectory.HangTime)
                    {
                        if (!_catchPlayed && kick.ResultKind is KickResultKind.Returned or KickResultKind.FairCatch)
                        {
                            _actors[i].PlayCatch(Math.Max(0.5f, kick.LandingSpotMeters.Z));
                            _catchPlayed = true;
                        }

                        if (ReturnSeconds > 0)
                        {
                            ball = point + new FieldPoint(-_direction * 0.28f, 0.20f, 1.18f);
                        }
                    }
                }
                else
                {
                    float lane = (i % 11 - 5) * 1.5f;
                    float targetX = RecoverySeconds > 0 ? ball.X : landing.X + (kick.FinalSpotXMeters - landing.X) * returnProgress;
                    var target = new FieldPoint(Math.Clamp(targetX,
                        -fieldEnd, fieldEnd), Math.Clamp(landing.Y + lane, -23, 23), 0);
                    float distance = FieldPoint.Distance(point, target);
                    float speed = i < 11 ? 8.5f : 4.5f;
                    point = FieldPoint.Lerp(point, target, Math.Clamp(flightSeconds * speed / Math.Max(1, distance), 0, 1));
                }
            }

            PlayerSnapshot previous = _poses[i];
            bool glide = !Playing && !snap;
            if (glide)
            {
                point = Glide(previous.PositionMeters, point, delta, ref moving);
            }

            FieldPoint velocity = delta > 0 ? (point - previous.PositionMeters) / delta : default;
            int facing = i < 11 ? _direction : -_direction;
            PlayerSnapshot current = Pose(i, point, velocity, facing);
            if (glide)
            {
                // Turn into and out of the walk instead of snapping between travel and set headings.
                double turn = FieldCoordinates.NormalizeHeadingRadians(current.HeadingRadians - previous.HeadingRadians);
                double limit = GlideTurnRadiansPerSecond * delta;
                current = new PlayerSnapshot(current.EntityId, current.PlayerId, current.TeamId, current.PositionMeters,
                    current.VelocityMetersPerSecond,
                    FieldCoordinates.NormalizeHeadingRadians(previous.HeadingRadians + Math.Clamp(turn, -limit, limit)));
                moving |= Math.Abs(turn) > limit;
            }
            PracticeMotion motion = PracticeMotion.From(previous, current, Math.Max(delta, 0.001f), LocomotionProfiles.WideReceiver);
            UpdateActor(i, current, motion, delta, snap, !tee && motion.Speed < 0.4f);
        }

        if (!Playing)
        {
            _gliding = moving;
        }

        if (_leg is not null)
        {
            _leg.Swing = strikeTime is > 0 and < 1 ? 1 : 0;
            _leg.Phase = strikeTime;
            _leg.ContactPhase = (StrikeSeconds - 0.48f) / 0.44f;
            _leg.Ball = PracticeField.Point(origin);
            _leg.Aim = new Vector3(_direction, 0, 0);
            _leg.PlaceBody = !punt;
        }

        if (!_actors[0].ShowingRig)
        {
            // A weight shift back through the strike reads on the capsule fallback; the rig gets the full kick.
            _actors[0].Root.RotateObjectLocal(Vector3.Right, -0.24f * swing);
        }
        _ball.Root.Visible = true;
        _ball.Root.Position = PracticeField.Point(ball);
        bool onTee = tee && _elapsed < StrikeSeconds;
        PlaceTee(origin, visible: onTee);
        if (onTee)
        {
            _ball.Root.Quaternion = HoldRotation(_direction);
        }
        else
        {
            _ball.Root.Rotation = _elapsed < StrikeSeconds || returnProgress > 0 || _kickoff is { Fielded: true }
                ? new Vector3(0, 0, tee ? Mathf.Pi / 2 * (1 - approach) : 0)
                : new Vector3(flightSeconds * (punt ? 19 : 4), 0, flightSeconds * (punt ? 0 : 19));
        }

        float aspect = 16f / 9f;
        if (_camera.GetViewport() is { } viewport)
        {
            Vector2 rectSize = viewport.GetVisibleRect().Size;
            if (rectSize.X > 1f && rectSize.Y > 1f)
            {
                aspect = rectSize.X / rectSize.Y;
            }
        }

        KickCameraPose targetPose = SolveCameraPose(
            _kind,
            _direction,
            origin,
            ball,
            _trajectory.CrossingPoint,
            _poses[21].PositionMeters,
            _kickoff?.FlightTargetMeters ?? _kick?.LandingSpotMeters,
            _kickoff?.Outcome?.ResultKind ?? _kick?.ResultKind ?? KickResultKind.None,
            _elapsed,
            _kickoff is { } frameForCamera ? frameForCamera.FlightTicks / (float)ExhibitionMatch.TickRateHz : _trajectory.HangTime,
            _trajectory.CrossingFraction,
            _crossbarHeight,
            _goalpostHalfWidth,
            aspect);

        if (snap || delta > 0.25f)
        {
            _currentCameraPose = targetPose;
        }
        else
        {
            float alpha = 1f - Mathf.Exp(-14f * Math.Max(delta, 0f));
            Vector3 cameraPoint = _currentCameraPose.Position.Lerp(targetPose.Position, alpha);
            Vector3 lookTarget = _currentCameraPose.LookTarget.Lerp(targetPose.LookTarget, alpha);
            float fov = Mathf.Lerp(_currentCameraPose.FovDegrees, targetPose.FovDegrees, alpha);
            _currentCameraPose = BuildCameraPose(cameraPoint, lookTarget, fov);
        }

        _camera.Fov = _currentCameraPose.FovDegrees;
        _camera.LookAtFromPosition(_currentCameraPose.Position, _currentCameraPose.LookTarget, Vector3.Up);
        UpdateKickoffVisualCues();
        UpdateKickoffActorCues();
    }

    /// <summary>
    /// The frame live-kick movement input resolves against: the rendered special-teams camera, plus the swing state
    /// while a kickoff or punt view turns from behind the kicker to behind the returner, so a held stick keeps its
    /// field direction through the turn instead of rotating with the lens.
    /// </summary>
    internal CameraInputFrame InputFrame => _inputFrame;

    private CameraInputFrame _inputFrame = new(Basis.Identity, Basis.Identity, Basis.Identity, false, 0f);

    private void UpdateInputFrame(float? swingProgress)
    {
        Basis live = _currentCameraPose.Basis;
        _inputFrame = swingProgress is > 0f and < 1f and var progress
            ? new CameraInputFrame(live, HeadingBasis(_direction), HeadingBasis(-_direction), SwingActive: true,
                SwingProgress: progress)
            : new CameraInputFrame(live, live, live, SwingActive: false, SwingProgress: 0f);
    }

    /// <summary>A pitched-down basis looking along field X in <paramref name="sign"/>.</summary>
    internal static Basis HeadingBasis(int sign) =>
        Transform3D.Identity.LookingAt(new Vector3(sign < 0 ? -1f : 1f, -0.35f, 0f), Vector3.Up).Basis;

    /// <summary>
    /// Eased progress of the kickoff or punt camera turning from the kicker's view to the returner's, in [0, 1]. Null
    /// for kinds whose view never reverses: place kicks, onside kicks and blocked punts.
    /// </summary>
    internal static float? ReturnSwingProgress(KickKind kind, KickResultKind resultKind, float elapsedSeconds,
        float hangTimeSeconds)
    {
        if (kind is not (KickKind.Kickoff or KickKind.Punt) ||
            kind == KickKind.Punt && resultKind == KickResultKind.Blocked)
        {
            return null;
        }

        float flightSeconds = Math.Max(0f, elapsedSeconds - StrikeSeconds);
        return ReturnSwingEase(flightSeconds, hangTimeSeconds);
    }

    private static float ReturnSwingEase(float flightSeconds, float hangTimeSeconds)
    {
        float settleTime = Math.Clamp(hangTimeSeconds * 0.62f, 0.70f, 2.0f);
        return ExhibitionHuddleTransition.Ease(Math.Clamp(flightSeconds / settleTime, 0f, 1f));
    }

    private void ApplyCameraPose(KickCameraPose targetPose, float delta, bool snap)
    {
        if (snap || delta > 0.25f)
        {
            _currentCameraPose = targetPose;
        }
        else
        {
            float alpha = 1f - Mathf.Exp(-14f * Math.Max(delta, 0f));
            Vector3 cameraPoint = _currentCameraPose.Position.Lerp(targetPose.Position, alpha);
            Vector3 lookTarget = _currentCameraPose.LookTarget.Lerp(targetPose.LookTarget, alpha);
            float fov = Mathf.Lerp(_currentCameraPose.FovDegrees, targetPose.FovDegrees, alpha);
            _currentCameraPose = BuildCameraPose(cameraPoint, lookTarget, fov);
        }

        _camera.Fov = _currentCameraPose.FovDegrees;
        _camera.LookAtFromPosition(_currentCameraPose.Position, _currentCameraPose.LookTarget, Vector3.Up);
    }

    private static Vector3 LiveBallRotation(KickBallSnapshot ball)
    {
        FieldPoint velocity = ball.VelocityMetersPerSecond;
        if (velocity.X * velocity.X + velocity.Y * velocity.Y < 0.0001f)
        {
            return Vector3.Zero;
        }

        // Keep the long axis level along the committed horizontal travel: a yaw about the vertical axis (simulation
        // +Y is Godot -Z, so the heading maps straight onto Godot yaw). The vertical arc is presentation-only.
        return new Vector3(0, MathF.Atan2(velocity.Y, velocity.X), 0);
    }

    /// <summary>
    /// Top of the kicking tee. The kickoff ball's centre is at 0.24 m; tilted back 12 degrees its tip sits about 0.14 m
    /// below the centre, so a 0.10 m tee holds it at the authoritative height.
    /// </summary>
    internal const float TeeTopMeters = 0.10f;

    /// <summary>The foot knocks the ball off the tee over the first tenth of a second, then it flies level.</summary>
    private const int TeeTipOffTicks = 6;

    /// <summary>
    /// Stands the kicking tee under the ball's lower tip, or takes it off the field once the kick is away. The tip sits
    /// a little toward the goal of the ball's centre, because the ball is tipped back toward the kicker.
    /// </summary>
    private void PlaceTee(FieldPoint spot, bool visible)
    {
        _tee.Visible = visible;
        if (visible)
        {
            FieldPoint tip = spot with { Z = 0 } +
                new FieldPoint(_direction * BallHalfLengthMeters * MathF.Sin(HoldTiltRadians), 0, 0);
            _tee.Position = PracticeField.Point(tip);
        }
    }

    /// <summary>Place-kick hold: point down, top tilted back toward the kicker.</summary>
    internal const float HoldTiltRadians = 12f * MathF.PI / 180f;

    /// <summary>Half the football's length (content/assets/source/m2/build_football.py).</summary>
    private const float BallHalfLengthMeters = 0.14f;
    private static readonly float HeldBallHeightMeters = BallHalfLengthMeters * MathF.Cos(HoldTiltRadians);

    // A punter catches the snap in front of the hands, then drops the ball onto the foot.
    private const float PuntHoldAheadMeters = 0.50f;
    private const float PuntHoldHeightMeters = 1.00f;
    internal const float PuntStrikeAheadMeters = 0.60f;
    internal const float PuntStrikeHeightMeters = 0.70f;
    private const int PuntDropTicks = 12;

    /// <summary>
    /// Flight distance over which the drop's offset from the committed flight closes. The error is under 0.15 m after
    /// about 0.47 m of flight, about one tick. Closing the 0.6 m forward gap that fast steps the drawn ball back up to
    /// about 0.15 m in that first tick; a slower blend avoids the step but leaves about 0.3 m of error in that tick.
    /// </summary>
    private const float PuntBlendMeters = 0.6f;

    /// <summary>World point where the kicking foot meets the ball, for the kicker's strike. Null before setup.</summary>
    internal Vector3? StrikePoint { get; private set; }

    /// <summary>Kicking direction along field X (+1 or -1).</summary>
    internal int KickDirection => _direction;

    /// <summary>
    /// Presents the committed live ball. Two presentation-only touches keep it in the specialists' hands: the punt
    /// is held in front of the punter and dropped onto his foot (the authority launches it from his spot), and the
    /// place-kick hold stands the ball point-down on the spot with the laces out. Both blend back to the committed
    /// position, which the flight follows exactly.
    /// </summary>
    private void PresentLiveBall(KickLiveSnapshot current, KickLiveSnapshot previous)
    {
        KickBallSnapshot snapshot = current.Ball;
        if (snapshot.Carrier is not null && _liveCarrier is { Hands: { } hands } carrier &&
            GodotObject.IsInstanceValid(carrier.Root))
        {
            // Possessed: the production grip follows the carrier's arm through every frame of his clips.
            var held = new PassingSnapshot(new BallSnapshot(new FootballId(1), BallPhase.Possessed, carrier.PlayerId,
                snapshot.PositionMeters, snapshot.VelocityMetersPerSecond, System.Numerics.Quaternion.Identity,
                FieldPoint.Zero), new SimulationTick(Math.Max(1, current.ElapsedTicks)), default);
            // Begin the two-hand gather at the incoming ball without interrupting the player's footwork.
            Vector3? fieldingPoint = _heldBall is null && previous.Ball.Carrier is null &&
                current.Phase == KickLivePhase.Return
                ? PracticeField.Point(previous.Ball.PositionMeters)
                : null;
            _ball.Update(_heldBall ?? held, held, held.PhaseStartedTick, 1, 1.0 / ExhibitionMatch.TickRateHz, hands,
                carrier.PlayingClip, carrier.Height, showLandingReticle: false, fieldingPoint: fieldingPoint);
            _heldBall = held;
            return;
        }

        ReleaseHeldBall();
        FieldPoint ball = snapshot.PositionMeters;
        Quaternion rotation = Quaternion.FromEuler(LiveBallRotation(snapshot));
        int ticks = current.ElapsedTicks;
        PlaceTee(snapshot.PositionMeters, visible: IsTee(_kind) && _liveLaunchTick < 0);
        if (_kind == KickKind.Punt && snapshot.Carrier is null)
        {
            int strike = LiveKickPlay.ScheduledStrikeTick(KickKind.Punt);
            if (current.Phase == KickLivePhase.Setup)
            {
                float hold = Mathf.SmoothStep(12f, 21f, ticks);
                float drop = Math.Clamp((ticks - (strike - PuntDropTicks)) / (float)PuntDropTicks, 0f, 1f);
                float ahead = Mathf.Lerp(PuntHoldAheadMeters, PuntStrikeAheadMeters, drop);
                float height = Mathf.Lerp(PuntHoldHeightMeters, PuntStrikeHeightMeters, drop * drop);
                ball = new FieldPoint(ball.X + _direction * ahead * hold, ball.Y, Mathf.Lerp(ball.Z, height, hold));
                _puntStrike = new FieldPoint(snapshot.PositionMeters.X + _direction * PuntStrikeAheadMeters,
                    snapshot.PositionMeters.Y, PuntStrikeHeightMeters);
                StrikePoint = PracticeField.Point(_puntStrike);
            }
            else if (_liveLaunchTick >= 0 && snapshot.InFlight)
            {
                // The ball leaves the foot where the drop met it. The gap to the committed flight closes over the
                // distance flown, not a fixed number of ticks, so the drawn ball sits within about 0.15 m of the
                // authority once clear of the foot.
                float flown = (ball - _liveLaunchBall).Length();
                float fade = Mathf.Clamp(1f - flown / PuntBlendMeters, 0f, 1f);
                ball += (_puntStrike - _liveLaunchBall) * fade;
            }
        }
        else if (_kind is KickKind.FieldGoal or KickKind.ExtraPoint && current.Phase == KickLivePhase.Setup)
        {
            // Snap in the hands at about 0.55 m, down on the spot at the place-kick height.
            float down = Math.Clamp((0.55f - ball.Z) / 0.38f, 0f, 1f);
            down = Mathf.SmoothStep(0f, 1f, down);
            rotation = rotation.Slerp(HoldRotation(_direction), down);
            ball.Z = Mathf.Lerp(ball.Z, HeldBallHeightMeters, down);
            StrikePoint = PracticeField.Point(ball);
        }
        else if (current.Phase == KickLivePhase.Setup)
        {
            StrikePoint = PracticeField.Point(ball);
            if (IsTee(_kind))
            {
                // Stood upright on the tee, tipped back toward the kicker, until the foot arrives.
                rotation = HoldRotation(_direction);
            }
        }

        if (IsTee(_kind) && _liveLaunchTick >= 0)
        {
            // The foot knocks the ball off the tee: it turns from upright to level along its flight over a tenth of
            // a second.
            float tipOff = Mathf.Clamp((ticks - _liveLaunchTick) / (float)TeeTipOffTicks, 0f, 1f);
            rotation = HoldRotation(_direction).Slerp(rotation, tipOff);
        }

        _ball.Root.Position = PracticeField.Point(ball);
        _ball.Root.Quaternion = rotation;
    }

    /// <summary>Unbinds a carried ball from the returner's hands so the next owner or flight draws it.</summary>
    private void ReleaseHeldBall()
    {
        if (_heldBall is null)
        {
            return;
        }

        _heldBall = null;
        bool visible = _ball.Root.Visible;
        _ball.Reset();
        _ball.Root.Visible = visible;
    }

    /// <summary>
    /// The held ball: long axis (the ball root's +X) point-down with the top tilted back toward the kicker, laces
    /// (root +Y) out toward the goal.
    /// </summary>
    internal static Quaternion HoldRotation(int direction)
    {
        var aim = new Vector3(direction, 0, 0);
        Vector3 along = (Vector3.Up * MathF.Cos(HoldTiltRadians) - aim * MathF.Sin(HoldTiltRadians)).Normalized();
        Vector3 laces = (aim * MathF.Cos(HoldTiltRadians) + Vector3.Up * MathF.Sin(HoldTiltRadians)).Normalized();
        return new Basis(along, laces, along.Cross(laces)).GetRotationQuaternion();
    }

    internal static Vector3 HoldTip(FieldPoint spot, int direction) =>
        PracticeField.Point(spot with { Z = HeldBallHeightMeters }) + HoldRotation(direction) * Vector3.Right * BallHalfLengthMeters;

    private FieldPoint _puntStrike;
    private FieldPoint _liveLaunchBall;

    private static FieldPoint? PredictLiveLanding(KickBallSnapshot ball)
    {
        if (!ball.InFlight)
        {
            return ball.PositionMeters with { Z = 0f };
        }

        float seconds = TimeToLiveLanding(ball);
        FieldPoint position = ball.PositionMeters;
        FieldPoint velocity = ball.VelocityMetersPerSecond;
        return new FieldPoint(position.X + velocity.X * seconds, position.Y + velocity.Y * seconds, 0f);
    }

    private static float TimeToLiveLanding(KickBallSnapshot ball)
    {
        const float gravity = 9.80665f;
        float height = MathF.Max(0.05f, ball.PositionMeters.Z);
        float vertical = ball.VelocityMetersPerSecond.Z;
        float discriminant = vertical * vertical + 2 * gravity * height;
        if (!float.IsFinite(discriminant) || discriminant <= 0f)
        {
            return 0.35f;
        }

        return Math.Clamp((vertical + MathF.Sqrt(discriminant)) / gravity, 0.1f, 8f);
    }

    private FieldPoint? LiveReturner(KickLiveSnapshot live, FieldPoint? landing)
    {
        if (live.Ball.Carrier is { } carrier)
        {
            for (int index = 0; index < live.Players.Players.Count; index++)
            {
                PlayerSnapshot player = live.Players.Players[index];
                if (player.EntityId == carrier)
                {
                    return player.PositionMeters;
                }
            }
        }

        FieldPoint ball = landing ?? live.Ball.PositionMeters;
        FieldPoint? best = null;
        float bestDistance = float.PositiveInfinity;
        foreach (PlayerSnapshot player in live.Players.Players)
        {
            if (player.TeamId != _liveReceivingTeam)
            {
                continue;
            }

            FieldPoint point = player.PositionMeters;
            float dx = point.X - ball.X;
            float dy = point.Y - ball.Y;
            float distance = dx * dx + dy * dy;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = point;
            }
        }

        return best;
    }

    private void UpdateLiveVisualCues(KickLiveSnapshot live)
    {
        if (_kind != KickKind.Kickoff || !Showing || live.Phase != KickLivePhase.Flight || !live.Ball.InFlight)
        {
            _landingZoneRoot.Visible = false;
            _catchCueRoot.Visible = false;
            return;
        }

        if (PredictLiveLanding(live.Ball) is not { } landing ||
            !float.IsFinite(landing.X) || !float.IsFinite(landing.Y))
        {
            _landingZoneRoot.Visible = false;
            _catchCueRoot.Visible = false;
            return;
        }

        ShowLandingCue(landing with { Z = 0f });
    }

    private void ApplyRosterIdentities()
    {
        if (_kickingTeam is null || _receivingTeam is null)
        {
            return;
        }

        _rosterIdentities = RosterIdentityResolver.ResolveSpecialTeams(
            _kickingTeam, _receivingTeam, _kind, conditionLookup: _conditionLookup, kickingSide: Team);
        for (int i = 0; i < _actors.Length && i < _rosterIdentities.Length; i++)
        {
            if (_alignment is { } aligned && _alignmentSlot[i] >= 0)
            {
                // The aligned unit is the committed one: show the exact same roster identity and role label
                // the live kick actors receive in EnsureLiveKickPlayView.
                PlayerSnapshot player = aligned.Players.Players[_alignmentSlot[i]];
                TeamSide side = player.TeamId.Value == 1 ? TeamSide.Home : TeamSide.Away;
                TeamDefinition team = side == Team ? _kickingTeam : _receivingTeam;
                if (team.Roster.FirstOrDefault(roster => roster.PlayerId == player.PlayerId) is { } rosterPlayer)
                {
                    PlayerConditionSnapshot? condition = _conditionLookup?.Invoke(side, rosterPlayer.PlayerId);
                    string role = i == 21 && _kind is KickKind.Kickoff or KickKind.Punt
                        ? _kind == KickKind.Punt ? "PR" : "KR"
                        : PlayVisuals.RoleLabel(rosterPlayer.PrimaryRole);
                    _rosterIdentities[i] = new ActorRosterIdentity(
                        player.PlayerId,
                        rosterPlayer,
                        role,
                        condition?.Stamina ?? 1f,
                        Wear: condition?.Wear ?? 0f,
                        ConditionBand: condition?.Band ?? PlayerConditionBand.Fresh);
                }
            }

            _actors[i].SetRosterIdentity(_rosterIdentities[i]);
        }
    }

    private void UpdateKickoffVisualCues()
    {
        if (_live || _kind != KickKind.Kickoff || !Showing)
        {
            if (!_live)
            {
                _landingZoneRoot.Visible = false;
                _catchCueRoot.Visible = false;
            }

            return;
        }

        bool cleared = _kickoff is { } liveFrame
            ? liveFrame.Fielded || liveFrame.Outcome is not null
            : _kick is { } legacy && Math.Max(0f, _elapsed - StrikeSeconds) >= _trajectory.HangTime;
        if (cleared)
        {
            _landingZoneRoot.Visible = false;
            _catchCueRoot.Visible = false;
            return;
        }

        // Advisory projected catch/landing point (strictly read-only from committed kick state).
        FieldPoint? projectedPoint = _kickoff is { } frame
            ? (frame.ElapsedTicks > 0 || Playing
                ? _committedGroundPoint ?? frame.FirstGroundContact?.PositionMeters ?? frame.FlightTargetMeters
                : null)
            : _kick is { } legacyKick && _elapsed > StrikeSeconds
                ? legacyKick.LandingSpotMeters
                : null;

        if (projectedPoint is not { } point || !float.IsFinite(point.X) || !float.IsFinite(point.Y))
        {
            ShowLandingZone();
            _catchCueRoot.Visible = false;
            return;
        }

        ShowLandingCue(point);
    }

    private void ShowLandingZone()
    {
        // Position and size the legal dynamic-kickoff landing zone overlay.
        _landingZoneRoot.Visible = true;
        if (_landingZoneFill.Mesh is PlaneMesh fillPlane)
        {
            fillPlane.Size = new Vector2(_landingZoneBounds.LengthMeters, _landingZoneBounds.WidthMeters);
            _landingZoneFillMaterial.SetShaderParameter("zone_size", fillPlane.Size);
        }

        _landingZoneFill.Position = new Vector3(_landingZoneBounds.CenterXMeters, 0.020f, 0f);
        _landingZoneGoalEdge.Position = new Vector3(_landingZoneBounds.GoalLineXMeters, 0.0215f, 0f);
        _landingZoneFrontEdge.Position = new Vector3(_landingZoneBounds.ZoneEdgeXMeters, 0.0215f, 0f);
        float tickStep = _landingZoneBounds.WidthMeters / 10f;
        float tickStartZ = -_landingZoneBounds.WidthMeters * 0.5f + tickStep * 0.5f;
        for (int i = 0; i < 10; i++)
        {
            _landingZoneTicks.Multimesh.SetInstanceTransform(i, new Transform3D(Basis.Identity,
                new Vector3(_landingZoneBounds.ZoneEdgeXMeters + _landingZoneBounds.KickingDirection * 0.35f,
                    0.0215f, tickStartZ + i * tickStep)));
        }
    }

    private void ShowLandingCue(FieldPoint point)
    {
        ShowLandingZone();
        _catchCueStatus = KickoffCueMath.ClassifyPoint(point, _landingZoneBounds);
        _catchCueRoot.Position = PracticeField.Point(point with { Z = 0f });
        _catchCueRoot.Visible = true;
        Color cueColor = _catchCueStatus switch
        {
            KickoffZoneStatus.InLandingZone => new Color("#ffd36e"),
            KickoffZoneStatus.EndZone => new Color("#6fd0ff"),
            _ => new Color("#ff5f5f")
        };
        _catchCueMaterial.AlbedoColor = new Color(cueColor, 0.92f);
        // Non-color-only shape cue: '+' crosshair for legal/touchback, rotated 'X' for short/OOB warning.
        bool warningX = _catchCueStatus is KickoffZoneStatus.ShortOfZone or KickoffZoneStatus.OutOfBounds;
        float crossRot = warningX ? Mathf.DegToRad(45f) : 0f;
        _catchCueCrossA.Rotation = new Vector3(0f, crossRot, 0f);
        _catchCueCrossB.Rotation = new Vector3(0f, crossRot, 0f);
    }

    private void UpdateKickoffActorCues()
    {
        if (_live)
        {
            return;
        }

        (int controlledIndex, int? carrierIndex) = ActiveParticipantIndices();
        for (int i = 0; i < _actors.Length; i++)
        {
            bool isControlled = i == controlledIndex;
            bool isCarrier = carrierIndex == i;
            _actors[i].SetCueState(isControlled, showControlledGroundRing: isControlled, isBallCarrier: isCarrier);
            _actors[i].ShowIdentity(i == 0 || i == 21 || isControlled || isCarrier);
        }
    }

    internal static KickCameraPose SolveCameraPose(
        KickKind kind,
        int direction,
        FieldPoint origin,
        FieldPoint ball,
        FieldPoint? crossing,
        FieldPoint? returner,
        FieldPoint? landing,
        KickResultKind resultKind,
        float elapsedSeconds,
        float hangTimeSeconds,
        float crossingFraction,
        float crossbarHeightMeters = 3.048f,
        float goalpostHalfWidthMeters = 2.8194f,
        float aspect = 16f / 9f,
        bool liveReturn = false)
    {
        int dir = direction < 0 ? -1 : 1;
        float clampedAspect = float.IsFinite(aspect) && aspect > 0.25f ? aspect : 16f / 9f;
        float flightSeconds = Math.Max(0f, elapsedSeconds - StrikeSeconds);
        Vector3 originG = PracticeField.Point(origin);
        Vector3 ballG = PracticeField.Point(ball);

        if (kind is KickKind.FieldGoal or KickKind.ExtraPoint)
        {
            return SolvePlaceKickCamera(dir, originG, ballG, crossing, flightSeconds, hangTimeSeconds,
                crossingFraction, crossbarHeightMeters, goalpostHalfWidthMeters, clampedAspect);
        }

        if (kind == KickKind.OnsideKick)
        {
            return SolveOnsideCamera(dir, originG, ballG, flightSeconds);
        }

        return SolveReturnKickCamera(kind, dir, originG, ballG, returner, landing, resultKind,
            flightSeconds, hangTimeSeconds, clampedAspect, liveReturn);
    }

    internal static bool TryProjectToNdc(
        in KickCameraPose pose,
        Vector3 worldPoint,
        float aspect,
        out Vector2 ndc,
        out float depth)
    {
        Vector3 delta = worldPoint - pose.Position;
        Vector3 forward = -pose.Basis.Z;
        Vector3 right = pose.Basis.X;
        Vector3 up = pose.Basis.Y;
        depth = delta.Dot(forward);
        if (depth <= 0.001f)
        {
            ndc = default;
            return false;
        }

        float halfTan = Mathf.Tan(Mathf.DegToRad(pose.FovDegrees * 0.5f));
        float halfHeight = depth * halfTan;
        float halfWidth = halfHeight * MathF.Max(0.25f, aspect);
        ndc = new Vector2(delta.Dot(right) / halfWidth, delta.Dot(up) / halfHeight);
        return true;
    }

    private static KickCameraPose SolvePlaceKickCamera(
        int dir,
        Vector3 originG,
        Vector3 ballG,
        FieldPoint? crossing,
        float flightSeconds,
        float hangTimeSeconds,
        float crossingFraction,
        float crossbarHeightMeters,
        float goalpostHalfWidthMeters,
        float aspect)
    {
        const float placeFov = 54f;
        float postX = dir * (float)FieldDimensions.Reference.EndLineXMeters;
        float postLateral = goalpostHalfWidthMeters + PostRadiusMeters;
        float uprightTopY = crossbarHeightMeters + UprightHeightMeters;

        var crossbarLeft = new Vector3(postX, crossbarHeightMeters, -dir * postLateral);
        var crossbarRight = new Vector3(postX, crossbarHeightMeters, dir * postLateral);
        var uprightLeftTop = new Vector3(postX, uprightTopY, -dir * postLateral);
        var uprightRightTop = new Vector3(postX, uprightTopY, dir * postLateral);
        var endzoneGoalLine = new Vector3(postX - dir * 9.144f, 0f, 0f);

        Vector3 setupFocus = new(postX, crossbarHeightMeters + 0.45f, 0f);
        Vector3 setupPos = new(originG.X - dir * 17.5f, 3.9f, 0f);
        if (flightSeconds <= 0f)
        {
            return BuildCameraPose(setupPos, setupFocus, placeFov);
        }

        Vector3 framedBall = crossing is { } cross && (ballG.X - postX) * dir > 0f
            ? PracticeField.Point(cross)
            : ballG;

        float crossingTime = Math.Max(0.45f, hangTimeSeconds * (crossing.HasValue ? crossingFraction : 1f));
        float u = ExhibitionHuddleTransition.Ease(Math.Clamp(flightSeconds / crossingTime, 0f, 1f));

        float targetZ = Math.Clamp(framedBall.Z * 0.35f, -4.5f, 4.5f);
        float arrivalFocusY = Math.Clamp(Math.Max(5.8f, framedBall.Y * 0.38f + 3.2f), 5.6f, 8.2f);
        Vector3 arrivalFocus = new(postX, arrivalFocusY, targetZ);
        float arrivalCamY = Math.Clamp(arrivalFocusY + 0.75f, 6.4f, 9.0f);
        Vector3 arrivalAimOrigin = new(postX - dir * 28f, arrivalCamY, targetZ * 0.5f);
        Vector3 viewDir = (arrivalFocus - arrivalAimOrigin).Normalized();

        float maxArrivalDist = Math.Max(46f, (postX - originG.X) * dir + 18f);
        float arrivalDist = 23.5f;
        arrivalDist = MathF.Max(arrivalDist, RequiredFramingDistance(arrivalFocus, viewDir, crossbarLeft, placeFov, aspect, 0.84f, 0.84f, 10f));
        arrivalDist = MathF.Max(arrivalDist, RequiredFramingDistance(arrivalFocus, viewDir, crossbarRight, placeFov, aspect, 0.84f, 0.84f, 10f));
        arrivalDist = MathF.Max(arrivalDist, RequiredFramingDistance(arrivalFocus, viewDir, uprightLeftTop, placeFov, aspect, 0.84f, 0.84f, 10f));
        arrivalDist = MathF.Max(arrivalDist, RequiredFramingDistance(arrivalFocus, viewDir, uprightRightTop, placeFov, aspect, 0.84f, 0.84f, 10f));
        arrivalDist = MathF.Max(arrivalDist, RequiredFramingDistance(arrivalFocus, viewDir, endzoneGoalLine, placeFov, aspect, 0.90f, 0.86f, 6f));
        arrivalDist = MathF.Max(arrivalDist, RequiredFramingDistance(arrivalFocus, viewDir, framedBall, placeFov, aspect, 0.84f, 0.84f, 11f));
        arrivalDist = Math.Clamp(arrivalDist, 23.5f, maxArrivalDist);

        Vector3 arrivalPos = arrivalFocus - viewDir * arrivalDist;
        Vector3 focus = setupFocus.Lerp(arrivalFocus, u);
        Vector3 camPos = setupPos.Lerp(arrivalPos, u);

        // Ensure mid-flight camera pull keeps both the soaring ball and goalpost references inside the frustum
        // without pitching upward into black sky.
        Vector3 curDir = (focus - camPos).Normalized();
        float curDist = focus.DistanceTo(camPos);
        float neededDist = curDist;
        neededDist = MathF.Max(neededDist, RequiredFramingDistance(focus, curDir, crossbarLeft, placeFov, aspect, 0.86f, 0.86f, 10f));
        neededDist = MathF.Max(neededDist, RequiredFramingDistance(focus, curDir, crossbarRight, placeFov, aspect, 0.86f, 0.86f, 10f));
        neededDist = MathF.Max(neededDist, RequiredFramingDistance(focus, curDir, uprightLeftTop, placeFov, aspect, 0.86f, 0.86f, 10f));
        neededDist = MathF.Max(neededDist, RequiredFramingDistance(focus, curDir, uprightRightTop, placeFov, aspect, 0.86f, 0.86f, 10f));
        neededDist = MathF.Max(neededDist, RequiredFramingDistance(focus, curDir, endzoneGoalLine, placeFov, aspect, 0.90f, 0.86f, 6f));
        neededDist = MathF.Max(neededDist, RequiredFramingDistance(focus, curDir, framedBall, placeFov, aspect, 0.84f, 0.84f, 9f));
        if (neededDist > curDist)
        {
            camPos = focus - curDir * MathF.Min(neededDist, maxArrivalDist + 8f);
        }

        return BuildCameraPose(camPos, focus, placeFov);
    }

    private static KickCameraPose SolveReturnKickCamera(
        KickKind kind,
        int dir,
        Vector3 originG,
        Vector3 ballG,
        FieldPoint? returner,
        FieldPoint? landing,
        KickResultKind resultKind,
        float flightSeconds,
        float hangTimeSeconds,
        float aspect,
        bool liveReturn)
    {
        const float setupFov = 54f;
        const float returnFov = 56f;
        Vector3 setupPos = kind == KickKind.Kickoff
            ? new Vector3(originG.X - dir * 18.5f, 5.4f, 0f)
            : new Vector3(originG.X - dir * 13.5f, 5.0f, 0f);
        Vector3 setupFocus = new(originG.X + dir * 14.0f, 1.0f, 0f);
        if (kind == KickKind.Punt)
        {
            (setupPos, setupFocus) = ClearKickingGoalpost(setupPos, setupFocus, dir);
        }

        if (flightSeconds <= 0f)
        {
            return BuildCameraPose(setupPos, setupFocus, setupFov);
        }

        if (kind == KickKind.Punt && resultKind == KickResultKind.Blocked)
        {
            float blockTrack = ExhibitionHuddleTransition.Ease(Math.Clamp(flightSeconds / 0.45f, 0f, 1f));
            Vector3 blockFocus = setupFocus.Lerp(new Vector3(ballG.X + dir * 4f, 1.0f, Math.Clamp(ballG.Z * 0.4f, -5f, 5f)), blockTrack);
            Vector3 blockPos = setupPos.Lerp(new Vector3(originG.X - dir * 14.5f, 5.8f, 0f), blockTrack);
            return BuildCameraPose(blockPos, blockFocus, setupFov);
        }

        float fieldEnd = (float)FieldDimensions.Reference.EndLineXMeters - 1f;
        Vector3 landingG = landing is { } land
            ? new Vector3(Math.Clamp(land.X, -fieldEnd, fieldEnd), 0f, Math.Clamp(-land.Y, -23f, 23f))
            : new Vector3(Math.Clamp(originG.X + dir * 45f, -fieldEnd, fieldEnd), 0f, 0f);
        Vector3 returnerG = returner is { } ret
            ? PracticeField.Point(ret) with { Y = 0f }
            : landingG;

        bool inFlight = flightSeconds < hangTimeSeconds;
        Vector3 anchor = inFlight ? returnerG.Lerp(landingG, 0.35f) : returnerG;
        anchor.Y = 0.9f;

        Vector3 returnFocus = new(anchor.X - dir * (liveReturn ? 10f : 13f), 1.0f, anchor.Z * 0.90f);
        // Keep the receiving goalpost behind the settled return camera, including catches near the goal line.
        Vector3 baseReturnPos = new(anchor.X + dir * (liveReturn ? 15f : 17f), liveReturn ? 6.7f : 7.6f, anchor.Z);
        Vector3 returnDir = (returnFocus - baseReturnPos).Normalized();
        float returnDist = returnFocus.DistanceTo(baseReturnPos);

        float u = ReturnSwingEase(flightSeconds, hangTimeSeconds);

        if (inFlight)
        {
            float solvedDist = returnDist;
            solvedDist = MathF.Max(solvedDist, RequiredFramingDistance(returnFocus, returnDir, anchor, returnFov, aspect, 0.86f, 0.86f, 12f));
            solvedDist = MathF.Max(solvedDist, RequiredFramingDistance(returnFocus, returnDir, landingG, returnFov, aspect, 0.86f, 0.86f, 11f));
            if (u >= 0.70f)
            {
                solvedDist = MathF.Max(solvedDist, RequiredFramingDistance(returnFocus, returnDir, ballG, returnFov, aspect, 0.84f, 0.84f, 9f));
            }

            returnDist = MathF.Min(solvedDist, returnDist + 10f);
        }

        Vector3 returnPos = returnFocus - returnDir * returnDist;
        if (liveReturn)
        {
            returnPos.X = MathF.Min(returnPos.X * dir, fieldEnd - 2f) * dir;
        }
        else
        {
            returnPos = ClearReceivingGoalpost(returnPos, returnFocus, dir, returnerG.X * dir);
        }

        float arcSign = landingG.Z >= 0f ? -1f : 1f;
        float arcWeight = MathF.Sin(u * MathF.PI);
        Vector3 camPos = setupPos.Lerp(returnPos, u) + new Vector3(0f, 3.0f * arcWeight, arcSign * 16.5f * arcWeight);
        Vector3 focus = setupFocus.Lerp(returnFocus, u);
        float fov = Mathf.Lerp(setupFov, returnFov, u);
        return BuildCameraPose(camPos, focus, fov);
    }

    /// <summary>
    /// Keeps the settled return camera in front of the receiving end-line goalpost while the returner is in the
    /// field of play, and behind it (rear clearance) for deep end-zone catches. The camera slides along its own sight
    /// line, so its orientation never changes, and the clearance weight eases in over a returner-depth band instead of
    /// switching mid-shot.
    /// </summary>
    /// <summary>
    /// A punt from deep in its own end would put the setup lens behind the kicking team's end line, with the goalpost
    /// splitting the frame. The lens holds just in front of the end line instead, rising and swinging toward the main
    /// (+Z) sideline in proportion to how far back it would have been, so the punter, the snap and the coverage stay
    /// in shot. Punts from the field of play are unchanged.
    /// </summary>
    internal static (Vector3 Position, Vector3 Focus) ClearKickingGoalpost(Vector3 position, Vector3 focus, int dir)
    {
        float limit = (float)FieldDimensions.Reference.EndLineXMeters - KickingEndLineMarginMeters;
        float behind = -position.X * dir - limit;
        if (behind <= 0f)
        {
            return (position, focus);
        }

        float swing = Math.Clamp(behind / 8f, 0f, 1f);
        var held = new Vector3(-dir * limit, position.Y + 4.5f * swing, position.Z + 9f * swing);
        var aim = new Vector3(focus.X - dir * 4f * swing, focus.Y, focus.Z);
        return (held, aim);
    }

    internal const float KickingEndLineMarginMeters = 1.2f;

    internal static Vector3 ClearReceivingGoalpost(Vector3 cameraPos, Vector3 focus, int dir, float returnerDepthMeters)
    {
        float clearX = (float)FieldDimensions.Reference.EndLineXMeters - GoalpostClearanceMeters;
        float overshoot = cameraPos.X * dir - clearX;
        float towardFocus = (cameraPos.X - focus.X) * dir;
        if (overshoot <= 0f || towardFocus <= overshoot)
        {
            return cameraPos;
        }

        float t = Math.Clamp(
            (returnerDepthMeters - (clearX - GoalpostFullClearanceShortMeters)) /
            (GoalpostFullClearanceShortMeters - GoalpostNoClearanceShortMeters), 0f, 1f);
        float weight = 1f - t * t * (3f - 2f * t);
        return cameraPos + (focus - cameraPos) * (weight * overshoot / towardFocus);
    }

    private static KickCameraPose SolveOnsideCamera(int dir, Vector3 originG, Vector3 ballG, float flightSeconds)
    {
        Vector3 setupPos = new(originG.X - dir * 15.0f, 6.2f, 0f);
        Vector3 setupFocus = new(originG.X + dir * 10.0f, 0.8f, 0f);
        if (flightSeconds <= 0f)
        {
            return BuildCameraPose(setupPos, setupFocus, 54f);
        }

        float track = ExhibitionHuddleTransition.Ease(Math.Clamp(flightSeconds / 0.8f, 0f, 1f));
        Vector3 ballFocus = new(ballG.X + dir * 4.0f, 0.8f, Math.Clamp(ballG.Z * 0.4f, -6f, 6f));
        Vector3 trackPos = new(ballG.X - dir * 14.0f, 7.2f, Math.Clamp(ballG.Z * 0.35f, -5f, 5f));
        return BuildCameraPose(setupPos.Lerp(trackPos, track), setupFocus.Lerp(ballFocus, track), 54f);
    }

    private static float RequiredFramingDistance(
        Vector3 lookTarget,
        Vector3 viewDir,
        Vector3 subject,
        float fovDegrees,
        float aspect,
        float horizontalMargin,
        float verticalMargin,
        float minSubjectDepth)
    {
        Vector3 right = viewDir.Cross(Vector3.Up);
        if (right.LengthSquared() < 1e-6f)
        {
            right = Vector3.Right;
        }
        else
        {
            right = right.Normalized();
        }

        Vector3 up = right.Cross(viewDir).Normalized();
        Vector3 delta = subject - lookTarget;
        float depthFromTarget = delta.Dot(viewDir);
        float lateral = MathF.Abs(delta.Dot(right));
        float vertical = MathF.Abs(delta.Dot(up));

        float halfTan = MathF.Tan(Mathf.DegToRad(fovDegrees * 0.5f));
        float verticalSlope = MathF.Max(0.05f, halfTan * MathF.Max(0.1f, verticalMargin));
        float horizontalSlope = MathF.Max(0.05f, halfTan * MathF.Max(0.25f, aspect) * MathF.Max(0.1f, horizontalMargin));
        float neededDepth = MathF.Max(MathF.Max(vertical / verticalSlope, lateral / horizontalSlope), minSubjectDepth);
        return neededDepth - depthFromTarget;
    }

    private const string LandingZoneFillShader = """
        shader_type spatial;
        render_mode unshaded, blend_mix, cull_disabled, shadows_disabled, depth_draw_never;

        uniform vec4 tint : source_color = vec4(0.37, 0.88, 1.0, 1.0);
        uniform vec2 zone_size = vec2(18.288, 48.768);

        void fragment() {
            vec2 m = UV * zone_size;
            float toEdge = min(m.x, zone_size.x - m.x);
            float glow = exp(-toEdge * 0.55);
            float stripe = fract((m.x + m.y) / 1.5);
            float aa = fwidth((m.x + m.y) / 1.5) * 1.5;
            float hatch = smoothstep(0.8 - aa, 0.8 + aa, stripe) * (1.0 - smoothstep(0.97 - aa, 0.97 + aa, stripe));
            float sides = smoothstep(0.0, 2.5, m.y) * smoothstep(0.0, 2.5, zone_size.y - m.y);
            ALBEDO = tint.rgb;
            ALPHA = (0.02 + 0.06 * hatch + 0.2 * glow) * sides;
        }
        """;

    private static KickCameraPose BuildCameraPose(Vector3 position, Vector3 lookTarget, float fovDegrees)
    {
        Basis basis = new Transform3D(Basis.Identity, position).LookingAt(lookTarget, Vector3.Up).Basis;
        Vector3 forward = (lookTarget - position).Normalized();
        float horiz = MathF.Sqrt(forward.X * forward.X + forward.Z * forward.Z);
        float pitchDegrees = Mathf.RadToDeg(MathF.Atan2(forward.Y, MathF.Max(1e-5f, horiz)));
        return new KickCameraPose(position, lookTarget, basis, fovDegrees, pitchDegrees);
    }

    private void UpdateActor(int i, PlayerSnapshot pose, PracticeMotion motion, double delta, bool snap, bool lineStance)
    {
        ContactActor actor = _actors[i];
        actor.UpdatePose(pose, pose, 1);
        actor.UpdateMotion(motion, snap);
        actor.SetSpecialStance(SpecialStance(i));
        if (i == 1 && _kind is KickKind.FieldGoal or KickKind.ExtraPoint)
        {
            actor.SetSpecialHoldTip(HoldTip(Origin(_kind, _line, _direction), _direction));
        }

        if (_kick is not null && !IsTee(_kind))
        {
            // The scripted snap leaves the line at 0.08 s and reaches the holder's hands at 0.46 s; the hold clip
            // catches 0.333 s after it starts.
            if (i == SnapperIndex && !_snapPlayed && _elapsed >= ScriptedSnapSeconds)
            {
                _snapPlayed = true;
                actor.PlaySpecialTeamsAction(ContactAnimationPlan.LongSnap, LongSnapLeadSeconds);
            }
            else if (i == 1 && _kind != KickKind.Punt && !_holdPlayed && _elapsed >= ScriptedCatchSeconds - HolderCatchSeconds)
            {
                _holdPlayed = true;
                actor.PlaySpecialTeamsAction(ContactAnimationPlan.HolderPlace);
            }
        }

        bool readyStance = !lineStance && i != 0 && motion.Speed < 0.25f && _elapsed < StrikeSeconds;
        // A place-kick unit's wings (9, 10) block from the line too; a punt's are the split gunners.
        int lastBlocker = IsTee(_kind) || _kind == KickKind.Punt ? 8 : 10;
        actor.ApplyState(new PlayerContactSnapshot(actor.PlayerId, ContactStatus.Open, 1),
            false, false, null, lineStance && i >= 2 && i <= lastBlocker, lineStance && i is >= 11 and < 18,
            motion.Speed, preSnapReady: readyStance);
        if (snap)
        {
            // A preview renders once and then holds: start the chosen stance now, or the unit stands idle until
            // the kick.
            actor.UpdateMotion(motion, snap: false);
        }

        actor.AdvanceAnimation(delta);
        _poses[i] = pose;
    }

    /// <summary>
    /// Specialists at their marks in the scripted unit: kicker or punter (0), holder (1) and the snapper over the
    /// ball (5) until the snap. Held only while the player stands still.
    /// </summary>
    private string? SpecialStance(int i)
    {
        bool tee = IsTee(_kind);
        bool punt = _kind == KickKind.Punt;
        return i switch
        {
            0 when _elapsed >= StrikeSeconds => null,
            0 => punt ? ContactAnimationPlan.PunterReady : ContactAnimationPlan.KickerReady,
            1 when !tee && !punt => ContactAnimationPlan.HolderKneel,
            SnapperIndex when !tee && (_kick is null || _elapsed < ScriptedSnapSeconds) => ContactAnimationPlan.SnapperStance,
            _ => null
        };
    }

    private FieldPoint Formation(int i, FieldPoint origin, bool tee, bool punt, bool placement, float approach)
    {
        if (!Playing && _alignment is { } aligned && _alignmentSlot[i] >= 0)
        {
            return aligned.Players.Players[_alignmentSlot[i]].PositionMeters with { Z = 0 };
        }

        if (_kind == KickKind.Kickoff && i != 0)
        {
            System.Numerics.Vector2 spot = LiveKickPlay.DynamicKickoffAlignment(i, _line, _direction);
            return new FieldPoint(spot.X, spot.Y, 0);
        }

        (float depth, float lateral) = i switch
        {
            0 when tee => (-4.6f * (1 - approach), -1.25f * (1 - approach)),
            0 when punt => (-14 * Yard - 1.5f * (1 - approach), 0),
            // A place kick lines up as LiveKickPlay does: the right-footed kicker starts back and to the left, and
            // the holder kneels just behind the spot on its right.
            0 => (-7 * Yard - 2.25f * (1 - approach), 1.65f * (1 - approach)),
            1 when placement => (-7 * Yard - 0.15f, -0.70f),
            < 11 when tee => (-0.75f, (i - 5.5f) * 3.1f),
            1 when punt => (-4.7f, 0),
            9 or 10 when punt => (-0.7f, (i == 9 ? -1 : 1) * 16),
            < 11 => (i >= 9 ? -1.8f : -0.35f, (i - 5) * 0.90f),
            21 when _kind == KickKind.OnsideKick => (15, 0),
            21 when !placement => (Math.Min(52, (float)FieldDimensions.Reference.GoalLineXMeters - _direction * _line - 4), 0),
            < 20 when placement => (0.9f, (i - 15) * 0.89f),
            >= 20 when placement => (2.4f, (i == 20 ? -1 : 1) * 5.6f),
            _ when _kind == KickKind.OnsideKick => (9.6f + (i % 2), (i - 15.5f) * 3.0f),
            _ when tee => (23 + (i % 3) * 2.1f, (i - 15.5f) * 3.5f),
            _ => (1.25f + (i % 2), (i - 15.5f) * 1.45f)
        };
        // The kicker's plant: beside the spot on its left for a place kick, as in LiveKickPlay.
        float plant = placement ? 0.40f : -0.24f;
        if (i == 0 && _elapsed >= StrikeSeconds)
        {
            depth = (origin.X - _line) * _direction - 0.42f;
            lateral = plant;
        }
        else if (i == 0)
        {
            depth -= 0.42f;
            lateral += plant;
        }

        return new FieldPoint(_line + _direction * depth, _direction * lateral, 0);
    }

    internal static bool IsTee(KickKind kind) => kind is KickKind.Kickoff or KickKind.OnsideKick;

    private const double GlideTurnRadiansPerSecond = 6.0;

    /// <summary>One frame of the walk to a new alignment: a run across the field, a jog over the last metres.</summary>
    private static FieldPoint Glide(FieldPoint from, FieldPoint to, float delta, ref bool moving)
    {
        FieldPoint offset = to - from;
        float distance = offset.Length();
        if (distance < 0.005f)
        {
            return to;
        }

        float step = Math.Clamp(distance * 6f, GlideMinSpeed, GlideMaxSpeed) * Math.Max(0, delta);
        if (step >= distance)
        {
            return to;
        }

        moving = true;
        return from + offset / distance * step;
    }

    internal static FieldPoint Origin(KickKind kind, float line, int direction)
    {
        (float depth, float height) = kind switch
        {
            KickKind.Kickoff => (0, 0.24f),
            KickKind.OnsideKick => (0, 0.20f),
            KickKind.Punt => (14 * Yard, 0.94f),
            _ => (7 * Yard, 0.16f)
        };
        float end = (float)FieldDimensions.Reference.EndLineXMeters - 0.01f;
        return new FieldPoint(Math.Clamp(line - direction * depth, -end, end), 0, height);
    }

    private static PlayerSnapshot Pose(int i, FieldPoint position, FieldPoint velocity, int direction)
    {
        double heading = velocity.LengthSquared() > 0.16f
            ? Math.Atan2(velocity.Y, velocity.X) : direction > 0 ? 0 : -Math.PI;
        return new PlayerSnapshot(new EntityId(i + 1), new PlayerId(i + 1), new TeamId(i < 11 ? 1 : 2),
            position, velocity, FieldCoordinates.NormalizeHeadingRadians(heading));
    }
}

/// <summary>Reconstructs the display arc from the committed launch, apex, crossing and landing landmarks.</summary>
internal readonly struct KickTrajectory
{
    private readonly FieldPoint _origin;
    private readonly FieldPoint _landing;
    private readonly FieldPoint? _crossing;
    private readonly float _apex;
    private readonly float _apexFraction;
    private readonly float _launchRise;
    private readonly float _launchRun;

    public KickTrajectory(FieldPoint origin, int direction, KickOutcomeSnapshot kick)
    {
        _origin = origin;
        _landing = kick.LandingSpotMeters;
        HangTime = Math.Max(0.001f, kick.HangTimeSeconds);
        _launchRun = MathF.Cos(kick.LaunchAngleRadians) * kick.LaunchSpeedMetersPerSecond * HangTime;
        _launchRise = MathF.Sin(kick.LaunchAngleRadians) * kick.LaunchSpeedMetersPerSecond * HangTime;
        _apex = kick.MaxHeightMeters;
        _crossing = kick.GoalpostCrossingYMeters is { } y && kick.GoalpostCrossingZMeters is { } z
            ? new FieldPoint(direction * (float)FieldDimensions.Reference.EndLineXMeters, y, z) : null;
        CrossingFraction = _crossing is { } point
            ? Math.Clamp(MathF.Abs(point.X - origin.X) / Math.Max(0.001f, Math.Max(MathF.Abs(_landing.X - origin.X), _launchRun)),
                0.01f, 0.99f) : 1;
        _apexFraction = Math.Clamp(2 * (_apex - origin.Z) / Math.Max(0.001f, _launchRise), 0.01f, 0.99f);
        if (_crossing is { } crossing && MathF.Abs(crossing.Z - _apex) < 0.001f)
        {
            _apexFraction = CrossingFraction;
        }
        else if (_crossing.HasValue && MathF.Abs(CrossingFraction - _apexFraction) < 0.01f)
        {
            _apexFraction = CrossingFraction - 0.005f;
        }
    }

    public float HangTime { get; }
    public float CrossingFraction { get; }
    public float ApexFraction => _apexFraction;
    public FieldPoint? CrossingPoint => _crossing;

    public FieldPoint Sample(float seconds)
    {
        float t = Math.Clamp(seconds / HangTime, 0, 1);
        if (t <= 0) return _origin;
        if (t >= 1) return _landing;

        FieldPoint next = _crossing ?? _landing;
        bool pastCrossing = t >= CrossingFraction;
        float first = Math.Clamp(t / CrossingFraction, 0, 1);
        float run = FieldPoint.Distance(_origin with { Z = 0 }, next with { Z = 0 });
        float lead = Math.Clamp(_launchRun * CrossingFraction / Math.Max(0.001f, run), 0, 3);
        float firstTravel = first + (lead - 1) * first * (1 - first) * (1 - first);
        FieldPoint point = pastCrossing
            ? FieldPoint.Lerp(next, _landing, (t - CrossingFraction) / (1 - CrossingFraction))
            : FieldPoint.Lerp(_origin, next, firstTravel);
        point.Z = HeightAt(t);
        return point;
    }

    private float HeightAt(float t)
    {
        if (_crossing is { } crossing && CrossingFraction < _apexFraction)
        {
            if (t <= CrossingFraction)
            {
                return Rise(crossing.Z, CrossingFraction, t);
            }

            if (t <= _apexFraction)
            {
                float fraction = (t - CrossingFraction) / (_apexFraction - CrossingFraction);
                return Mathf.Lerp(crossing.Z, _apex, 1 - (1 - fraction) * (1 - fraction));
            }
        }
        else
        {
            if (t <= _apexFraction)
            {
                return Rise(_apex, _apexFraction, t);
            }

            if (_crossing is { } passed)
            {
                return t <= CrossingFraction
                    ? Descend(_apex, passed.Z, (t - _apexFraction) / (CrossingFraction - _apexFraction))
                    : Mathf.Lerp(passed.Z, _landing.Z, (t - CrossingFraction) / (1 - CrossingFraction));
            }
        }

        return Descend(_apex, _landing.Z, (t - _apexFraction) / (1 - _apexFraction));
    }

    private float Rise(float endHeight, float endFraction, float t)
    {
        float f = t / endFraction;
        float slope = Math.Clamp(_launchRise * endFraction / Math.Max(0.001f, endHeight - _origin.Z), 0, 3);
        return Mathf.Lerp(_origin.Z, endHeight, ExhibitionHuddleTransition.Ease(f) + slope * f * (1 - f) * (1 - f));
    }

    private static float Descend(float from, float to, float t) => Mathf.Lerp(from, to, t * t);
}

/// <summary>
/// Presentation-only kicking motion layered over the kicker's animation. The kicking (right) foot follows a
/// path through the committed ball: cocked behind the hip, through the strike point with the toe pointed, then
/// up and across in the follow-through. The plant (left) foot sets beside the ball, the torso stays upright and
/// leans back slightly at contact, and the arms open for balance. For a tee or place kick the visual body is
/// eased onto its stance beside the ball. Nothing here writes gameplay state; the ball's flight is already
/// committed.
/// </summary>
internal sealed partial class ExhibitionKickLeg : SkeletonModifier3D
{
    /// <summary>Phase of the live strike tick: the window opens 15 ticks before launch and lasts 34.</summary>
    internal const float LiveContactPhase = 15f / 34f;

    /// <summary>Instep strike point measured from the ankle along the pointed foot.</summary>
    internal const float StrikeOffsetMeters = 0.10f;

    private int _root;
    private int _pelvis;
    private int _chest;
    private int _head;
    private int _footR;
    private int _footL;
    private int _upperArmL;
    private int _upperArmR;
    private TwoBonePose _kickLeg;
    private TwoBonePose _plantLeg;

    /// <summary>Overall weight; zero leaves the authored animation untouched.</summary>
    public float Swing { get; set; }

    /// <summary>0..1 through the strike window; contact at <see cref="ContactPhase"/>.</summary>
    public float Phase { get; set; }

    public float ContactPhase { get; set; } = LiveContactPhase;

    /// <summary>World-space ball center at contact. Null derives one from the body (animation review).</summary>
    public Vector3? Ball { get; set; }

    /// <summary>World-space horizontal kick direction. Zero uses the body's facing.</summary>
    public Vector3 Aim { get; set; }

    /// <summary>Ease the body onto its stance beside the ball (tee and place kicks; a punter drops the ball).</summary>
    public bool PlaceBody { get; set; }

    /// <summary>World-space instep point of the kicking foot after the last modification, for checks.</summary>
    internal Vector3 StrikePointForCheck { get; private set; }

    internal Vector3 PlantAnkleForCheck { get; private set; }

    internal Vector3 ChestUpForCheck { get; private set; }

    public static ExhibitionKickLeg? Attach(Node3D actor)
    {
        if (actor.FindChildren("*", "Skeleton3D", owned: false).FirstOrDefault() is not Skeleton3D skeleton)
        {
            return null;
        }

        int thighR = skeleton.FindBone("Thigh.R");
        int shinR = skeleton.FindBone("Shin.R");
        int footR = skeleton.FindBone("Foot.R");
        int thighL = skeleton.FindBone("Thigh.L");
        int shinL = skeleton.FindBone("Shin.L");
        int footL = skeleton.FindBone("Foot.L");
        int pelvis = skeleton.FindBone("Pelvis");
        if (thighR < 0 || shinR < 0 || footR < 0 || thighL < 0 || shinL < 0 || footL < 0 || pelvis < 0)
        {
            return null;
        }

        var pose = new ExhibitionKickLeg
        {
            Name = "KickLeg",
            _root = skeleton.FindBone("Root"),
            _pelvis = pelvis,
            _chest = skeleton.FindBone("Chest"),
            _head = skeleton.FindBone("Head"),
            _footR = footR,
            _footL = footL,
            _upperArmL = skeleton.FindBone("UpperArm.L"),
            _upperArmR = skeleton.FindBone("UpperArm.R"),
            _kickLeg = new TwoBonePose(skeleton, thighR, shinR, footR),
            _plantLeg = new TwoBonePose(skeleton, thighL, shinL, footL)
        };
        skeleton.AddChild(pose);
        return pose;
    }

    public override void _ProcessModificationWithDelta(double delta)
    {
        Skeleton3D skeleton = GetSkeleton();
        float p = Mathf.Clamp(Phase, 0f, 1f);
        float weight = Mathf.Clamp(Swing, 0f, 1f);
        if (skeleton is null || weight <= 0.001f || p <= 0f || p >= 1f)
        {
            return;
        }

        float c = Mathf.Clamp(ContactPhase, 0.2f, 0.8f);
        Transform3D world = skeleton.GlobalTransform;
        Transform3D toSkeleton = world.AffineInverse();
        Vector3 up = Vector3.Up;
        Vector3 facing = (world.Basis * Vector3.Back) with { Y = 0 };
        Vector3 forward = Aim with { Y = 0 };
        if (forward.LengthSquared() < 0.0001f)
        {
            forward = facing;
        }

        forward = forward.LengthSquared() > 0.0001f ? forward.Normalized() : Vector3.Back;
        Vector3 left = up.Cross(forward).Normalized();
        Vector3 rootWorld = world * (_root >= 0 ? skeleton.GetBoneGlobalPose(_root).Origin : Vector3.Zero);
        Vector3 ball = Ball ?? rootWorld + forward * 0.30f - left * 0.15f + up * 0.20f;
        // A punter meets the dropped ball well in front of the hips; a place or tee kicker stands beside it.
        bool punt = !PlaceBody && Ball is not null;
        Vector3 stance = ball - forward * (punt ? 0.62f : 0.28f) + left * (punt ? 0.10f : 0.15f);
        stance.Y = rootWorld.Y;

        // 1. Body onto its stance beside the ball, settling a little into the plant.
        float bodyWeight = PlaceBody ? Smooth(0f, c, p) * (1f - Smooth(c + 0.15f, 1f, p)) : 0f;
        float plantWeight = Smooth(0.05f, 0.25f, p) * (1f - Smooth(0.70f, 0.92f, p));
        Transform3D pelvisPose = skeleton.GetBoneGlobalPose(_pelvis);
        Vector3 shift = (stance - rootWorld) * bodyWeight;
        shift.Y = -0.05f * plantWeight;
        SetGlobalOrigin(skeleton, _pelvis, pelvisPose.Origin + toSkeleton.Basis * (shift * weight));

        // 2. Plant foot beside the ball, flat on the turf.
        float ankleHeight = Mathf.Max(0.05f, (world * skeleton.GetBoneGlobalRest(_footL).Origin).Y - world.Origin.Y);
        // Beside the ball for a place or tee kick; under the hips for a punt, whose ball drops out in front.
        Vector3 plant = punt ? stance + left * 0.14f + forward * 0.05f : ball + left * 0.24f - forward * 0.06f;
        plant.Y = world.Origin.Y + ankleHeight;
        if (plantWeight * weight > 0.001f)
        {
            Vector3 current = world * skeleton.GetBoneGlobalPose(_footL).Origin;
            Vector3 target = current.Lerp(plant, plantWeight * weight);
            Transform3D footPose = skeleton.GetBoneGlobalPose(_footL);
            _plantLeg.Solve(skeleton, footPose, toSkeleton * target, preserveEndOrientation: false,
                toSkeleton.Basis * (forward + up * 0.2f));
            AimBone(skeleton, _footL, toSkeleton.Basis * forward, plantWeight * weight);
        }

        PlantAnkleForCheck = world * skeleton.GetBoneGlobalPose(_footL).Origin;

        // 3. Kicking foot along its path: cocked behind, through the ball toe-pointed, then up and across.
        float kickWeight = Smooth(0f, 0.12f, p) * (1f - Smooth(0.85f, 1f, p)) * weight;
        Vector3 pointed = (forward * 0.55f - up * 0.83f).Normalized();
        Vector3 hips = stance with { Y = world.Origin.Y };
        Vector3 At(float ahead, float across, float height) => hips + forward * ahead + left * across + up * height;
        Vector3 contact = ball - pointed * StrikeOffsetMeters;
        ReadOnlySpan<float> times = [0f, 0.22f, c, c + 0.18f, c + 0.36f, 1f];
        ReadOnlySpan<Vector3> keys =
        [
            At(-0.45f, -0.14f, 0.12f),
            At(-0.45f, -0.12f, 0.55f),
            contact,
            At(punt ? 0.90f : 0.75f, 0.10f, punt ? 1.30f : 0.95f),
            At(punt ? 0.80f : 0.70f, 0.22f, punt ? 1.55f : 1.20f),
            At(0.55f, 0.05f, 0.35f)
        ];
        if (kickWeight > 0.001f)
        {
            Vector3 current = world * skeleton.GetBoneGlobalPose(_footR).Origin;
            Vector3 target = current.Lerp(Path(times, keys, p), kickWeight);
            Transform3D footPose = skeleton.GetBoneGlobalPose(_footR);
            // The knee leads the swing: it points forward and slightly down throughout.
            _kickLeg.Solve(skeleton, footPose, toSkeleton * target, preserveEndOrientation: false,
                toSkeleton.Basis * (forward - up * 0.25f));
            Vector3 toe = p < c ? (forward * 0.35f - up * 0.94f) : pointed;
            AimBone(skeleton, _footR, toSkeleton.Basis * toe.Normalized(), kickWeight);
        }

        Transform3D kickFoot = skeleton.GetBoneGlobalPose(_footR);
        StrikePointForCheck = world * (kickFoot.Origin + kickFoot.Basis.Y.Normalized() * StrikeOffsetMeters);

        // 4. Torso tall and slightly back through contact; eyes down on the ball until it is gone.
        float torsoWeight = Smooth(0.15f, c, p) * (1f - Smooth(0.75f, 1f, p)) * weight;
        if (_chest >= 0 && torsoWeight > 0.001f)
        {
            Vector3 lean = (up * Mathf.Cos(0.21f) - forward * Mathf.Sin(0.21f) + left * 0.08f).Normalized();
            AimBone(skeleton, _chest, toSkeleton.Basis * lean, torsoWeight);
        }

        if (_head >= 0 && torsoWeight > 0.001f)
        {
            float look = p < c + 0.08f ? 0.30f : 0.05f;
            Vector3 gaze = (up * Mathf.Cos(look) + forward * Mathf.Sin(look)).Normalized();
            AimBone(skeleton, _head, toSkeleton.Basis * gaze, torsoWeight);
        }

        if (_chest >= 0)
        {
            ChestUpForCheck = (world.Basis * skeleton.GetBoneGlobalPose(_chest).Basis.Y).Normalized();
        }

        // 5. Arms open for balance: the plant-side arm out and up, the kicking-side arm swings across.
        float armWeight = Smooth(0.10f, 0.35f, p) * (1f - Smooth(0.80f, 1f, p)) * weight;
        if (_upperArmL >= 0 && armWeight > 0.001f)
        {
            AimBone(skeleton, _upperArmL, toSkeleton.Basis * (left * 0.85f + forward * 0.25f - up * 0.10f).Normalized(),
                armWeight * 0.85f);
        }

        if (_upperArmR >= 0 && armWeight > 0.001f)
        {
            Vector3 swingArm = p < c
                ? -left * 0.55f - forward * 0.25f - up * 0.75f
                : left * 0.35f + forward * 0.35f - up * 0.70f;
            AimBone(skeleton, _upperArmR, toSkeleton.Basis * swingArm.Normalized(), armWeight * 0.75f);
        }
    }

    private static float Smooth(float from, float to, float value) => Mathf.SmoothStep(from, to, value);

    /// <summary>Non-uniform Catmull-Rom through the keys: the foot is fastest through the ball.</summary>
    private static Vector3 Path(ReadOnlySpan<float> times, ReadOnlySpan<Vector3> keys, float t)
    {
        int last = times.Length - 1;
        int i = 0;
        while (i < last - 1 && t > times[i + 1])
        {
            i++;
        }

        float h = Mathf.Max(0.0001f, times[i + 1] - times[i]);
        float s = Mathf.Clamp((t - times[i]) / h, 0f, 1f);
        float s2 = s * s;
        float s3 = s2 * s;
        return keys[i] * (2 * s3 - 3 * s2 + 1) + Tangent(times, keys, i) * (h * (s3 - 2 * s2 + s)) +
            keys[i + 1] * (-2 * s3 + 3 * s2) + Tangent(times, keys, i + 1) * (h * (s3 - s2));
    }

    private static Vector3 Tangent(ReadOnlySpan<float> times, ReadOnlySpan<Vector3> keys, int k) =>
        k <= 0 || k >= times.Length - 1
            ? Vector3.Zero
            : (keys[k + 1] - keys[k - 1]) / Mathf.Max(0.0001f, times[k + 1] - times[k - 1]);

    /// <summary>Turns a bone so its +Y (along the bone) points toward a skeleton-space direction.</summary>
    private static void AimBone(Skeleton3D skeleton, int bone, Vector3 direction, float weight)
    {
        Transform3D pose = skeleton.GetBoneGlobalPose(bone);
        Vector3 along = pose.Basis.Y.Normalized();
        if (direction.LengthSquared() < 0.000001f || along.LengthSquared() < 0.000001f)
        {
            return;
        }

        Quaternion turn = new Quaternion(along, direction.Normalized());
        turn = Quaternion.Identity.Slerp(turn, Mathf.Clamp(weight, 0f, 1f));
        Basis rotated = new Basis(turn) * pose.Basis;
        Basis parent = skeleton.GetBoneParent(bone) is var parentBone and >= 0
            ? skeleton.GetBoneGlobalPose(parentBone).Basis
            : Basis.Identity;
        skeleton.SetBonePoseRotation(bone, (parent.Inverse() * rotated).GetRotationQuaternion());
    }

    private static void SetGlobalOrigin(Skeleton3D skeleton, int bone, Vector3 origin)
    {
        int parentBone = skeleton.GetBoneParent(bone);
        Transform3D parent = parentBone >= 0 ? skeleton.GetBoneGlobalPose(parentBone) : Transform3D.Identity;
        skeleton.SetBonePosePosition(bone, parent.AffineInverse() * origin);
    }
}

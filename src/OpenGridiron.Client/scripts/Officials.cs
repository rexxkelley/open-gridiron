// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>Role of each on-field / sideline football official in <see cref="Officials"/>.</summary>
public enum OfficialRole
{
    Referee,
    DownJudge,
    LineJudge,
    SideJudge,
    Umpire
}

/// <summary>Dead-ball and between-play officiating signals driven from committed snapshots.</summary>
public enum OfficialSignal
{
    None,
    Touchdown,
    FirstDown,
    Incomplete,
    /// <summary>Thrower's penalty signal while a flag is pending enforcement.</summary>
    Penalty
}

/// <summary>
/// GF-17: stylized original officiating crew (Referee with white cap, Down Judge, Line Judge, Side Judge,
/// and Umpire with black caps). Driven strictly from committed <see cref="ExhibitionSnapshot"/> and
/// <see cref="MatchSnapshot"/> data: never mutates simulation state, keeps the behind-offense camera-to-carrier
/// sightline clear, drifts smoothly with live play, signals Touchdown / First Down / Incomplete, spots the ball
/// between plays, and supports capsule fallback.
/// </summary>
public sealed partial class Officials : Node3D
{
    private const float Yard = (float)FootballUnits.MetersPerYard;
    private const float MaxMoveSpeedMetersPerSecond = 8.0f;
    private const float RefereeBackfieldDepthMeters = 11.5f;
    private const float RefereeLiveTrailMeters = 10.5f;
    private const float RefereeLateralOffsetMeters = 9.5f;
    private const float RefereeMinCarrierLaneClearance = 6.5f;
    private const float CameraRayMinClearanceMeters = 4.5f;
    private const float SidelineLosOffsetMeters = 1.55f;
    private const float SidelineWingOffsetMeters = 1.65f;
    private const float WingDownfieldMeters = 15.5f;
    private const float ArmLengthMeters = 0.52f;
    private const float ShoulderHeightMeters = 1.42f;
    private const double FlagFlightSeconds = 0.9;
    private const float FlagArcMeters = 1.2f;
    private const float FlagThrowHeightMeters = 1.35f;
    private const float FlagLandedYMeters = 0.01f;

    private static readonly Color BlackCapColor = new("#15181e");
    private static readonly Color WhiteCapColor = new("#f3f5f8");
    private static readonly Color KnickersColor = new("#14171d");
    private static readonly Color FlagGoldColor = new("#ffd426");

    private const string StripedJerseyShaderCode = """
        shader_type spatial;
        uniform float stripe_count = 14.0;
        void fragment() {
            float s = step(0.5, fract(UV.x * stripe_count));
            vec3 black_col = vec3(0.055, 0.060, 0.070);
            vec3 white_col = vec3(0.92, 0.93, 0.94);
            ALBEDO = mix(black_col, white_col, s);
            ROUGHNESS = 0.84;
            SPECULAR = 0.14;
        }
        """;

    private const string RigJerseyShaderCode = """
        shader_type spatial;
        render_mode cull_disabled;
        void fragment() {
            // The skinned M1 jersey already has a print chart in metres for front and back.
            float x = UV2.x > 5.0 ? UV2.x - 10.0 : UV2.x;
            float cycle = x / 0.070;
            float band = fract(cycle);
            float edge = clamp(fwidth(cycle) * 0.5, 0.01, 0.20);
            float stripe = smoothstep(0.25 - edge, 0.25 + edge, band) *
                (1.0 - smoothstep(0.75 - edge, 0.75 + edge, band));
            ALBEDO = mix(vec3(0.028, 0.032, 0.038), vec3(0.85, 0.86, 0.87), stripe);
            ROUGHNESS = 0.85;
        }
        """;

    private static Shader? _stripedShader;
    private static ArrayMesh? _officialMesh;

    private readonly FieldDimensions _dimensions;
    private readonly OfficialFigure[] _crew;
    private readonly MeshInstance3D _thrownFlag;
    private OfficialFigure? _flagThrower;
    private bool _penaltyFlagActive;
    private int _activePenaltyPlayNumber = -1;
    private PenaltyFlag? _activePenaltyFlag;
    private Vector3 _flagStart;
    private Vector3 _flagEnd;
    private double _flagElapsed;
    private bool _initialized;
    private long _lastMatchId = -1;
    private ExhibitionPhase _lastPhase = (ExhibitionPhase)(-1);
    private int _refereeSideSign = 1;
    private PlayRuling? _staleRulingRef;
    private double _signalElapsed;
    private double _walkPhase;
    private (OfficialRole Role, Vector3 Position, float Yaw, SpotterPose Pose)? _spotter;

    public Officials() : this(FieldDimensions.Reference)
    {
    }

    public Officials(FieldDimensions dimensions)
    {
        ArgumentNullException.ThrowIfNull(dimensions);
        Name = "Officials";
        _dimensions = dimensions;

        ShaderMaterial capsuleStripeMat = CreateStripeMaterial(12f);

        _crew =
        [
            CreateOfficial(OfficialRole.Referee, whiteCap: true, capsuleStripeMat),
            CreateOfficial(OfficialRole.DownJudge, whiteCap: false, capsuleStripeMat),
            CreateOfficial(OfficialRole.LineJudge, whiteCap: false, capsuleStripeMat),
            CreateOfficial(OfficialRole.SideJudge, whiteCap: false, capsuleStripeMat),
            CreateOfficial(OfficialRole.Umpire, whiteCap: false, capsuleStripeMat)
        ];

        foreach (OfficialFigure official in _crew)
        {
            AddChild(official.Root);
        }

        _thrownFlag = Part(
            "ThrownPenaltyFlag",
            new BoxMesh { Size = new Vector3(0.22f, 0.02f, 0.22f), Material = PracticeField.Material(FlagGoldColor) },
            Vector3.Zero,
            GeometryInstance3D.ShadowCastingSetting.Off);
        _thrownFlag.TopLevel = true;
        _thrownFlag.Visible = false;
        AddChild(_thrownFlag);
    }

    /// <summary>Whether capsule fallback was explicitly enabled for the crew.</summary>
    public bool UseCapsuleFallback { get; private set; }

    /// <summary>Active signal resolved from the latest committed snapshot.</summary>
    public OfficialSignal ActiveSignal { get; private set; } = OfficialSignal.None;

    internal int CrewCount => _crew.Length;

    /// <summary>The official who spots the ball when none is closer to it (and the default relay official).</summary>
    internal const OfficialRole BallSpotter = OfficialRole.Umpire;

    /// <summary>
    /// The official nearest a dead ball, who collects it and relays it to the spot (on a long return that is rarely
    /// the umpire).
    /// </summary>
    internal OfficialRole RelayOfficialFor(Vector3 ball) => NearestOfficial(ball).Role;

    /// <summary>
    /// Hands one official to the presentation's ball relay for the next <see cref="Sync"/>: he stands where the relay
    /// put him, faces its way and holds his arms for the ball. Cleared each sync; call it every frame it applies.
    /// </summary>
    internal void DriveSpotter(OfficialRole role, Vector3 position, float yaw, SpotterPose pose) =>
        _spotter = (role, new Vector3(position.X, 0f, position.Z), yaw, pose);

    internal float OfficialYaw(OfficialRole role) => GetOfficial(role).Root.Rotation.Y;

    /// <summary>Toggles between skinned referees and simplified capsule stand-ins.</summary>
    public void SetCapsuleFallback(bool useCapsules)
    {
        UseCapsuleFallback = useCapsules;
        foreach (OfficialFigure official in _crew)
        {
            official.SetCapsuleFallback(useCapsules);
        }
    }

    /// <summary>
    /// Synchronizes official positions, facings, and signal arm poses strictly from committed snapshots.
    /// Safe to call with <paramref name="playSnap"/> = null outside active scrimmage plays.
    /// </summary>
    public void Sync(ExhibitionSnapshot snap, MatchSnapshot? playSnap, double delta)
    {
        ArgumentNullException.ThrowIfNull(snap);

        double dt = double.IsFinite(delta) && delta > 0.0 ? Math.Min(delta, 0.25) : 0.0;
        bool visible = snap.Phase is not (
            ExhibitionPhase.Setup or
            ExhibitionPhase.Pregame or
            ExhibitionPhase.CoinToss or
            ExhibitionPhase.OvertimeCoinToss or
            ExhibitionPhase.Halftime or
            ExhibitionPhase.Final);

        Visible = visible;
        if (!visible)
        {
            _initialized = false;
            _lastPhase = snap.Phase;
            ActiveSignal = OfficialSignal.None;
            ClearPenaltyFlag();
            return;
        }

        if (_lastMatchId != snap.MatchId.Value)
        {
            _lastMatchId = snap.MatchId.Value;
            _lastPhase = (ExhibitionPhase)(-1);
            _initialized = false;
            _staleRulingRef = null;
            _signalElapsed = 0;
            _refereeSideSign = 1;
            ClearPenaltyFlag();
        }

        int attackSign = snap.DownDistance.AttackSign < 0 ? -1 : 1;
        float goalLineX = (float)_dimensions.GoalLineXMeters;
        float endLineX = (float)_dimensions.EndLineXMeters;
        float sidelineY = (float)_dimensions.SidelineYMeters;

        float losX = Math.Clamp(
            (snap.DownDistance.LineOfScrimmageYardsFromOwnGoal - 50f) * Yard * attackSign,
            -goalLineX,
            goalLineX);

        ResolveBallAndCarrier(
            snap,
            playSnap,
            losX,
            attackSign,
            out Vector3 ballWorld,
            out Vector3 carrierOrBall,
            out bool carrierIsDefense);

        int playDirSign = snap.Phase == ExhibitionPhase.LivePlay && carrierIsDefense
            ? -attackSign
            : attackSign;

        UpdateActiveSignal(snap, playSnap, attackSign, carrierIsDefense, goalLineX, sidelineY, dt);
        UpdatePenaltyFlag(snap, ballWorld, dt);

        bool preSnapCamera = snap.Phase is ExhibitionPhase.PreSnap or ExhibitionPhase.PlaySelection or ExhibitionPhase.Overtime;
        Vector3 defaultCamPos = EstimateDefaultCameraPosition(preSnapCamera, losX, playDirSign, carrierOrBall);
        Vector3? passLandingCamPos = null;
        Vector3 passLandingTarget = carrierOrBall;
        if (snap.Phase == ExhibitionPhase.LivePlay &&
            playSnap?.Passing is { Ball.Phase: BallPhase.InFlight } inFlight &&
            PassingVisualMath.IsFinite(inFlight.Diagnostics.PredictedLandingMeters))
        {
            passLandingTarget = PracticeField.Point(inFlight.Diagnostics.PredictedLandingMeters);
            passLandingTarget = new Vector3(passLandingTarget.X, 1.0f, passLandingTarget.Z);
            passLandingCamPos = EstimateDefaultCameraPosition(false, losX, playDirSign, passLandingTarget);
        }

        // Keep Referee on the wide side away from the carrier and camera ray with hysteresis to prevent ping-ponging.
        if (carrierOrBall.Z * _refereeSideSign > 3.0f)
        {
            _refereeSideSign = -_refereeSideSign;
        }

        _walkPhase += dt * 7.5;
        bool enteringPreSnap = snap.Phase == ExhibitionPhase.PreSnap && _lastPhase != ExhibitionPhase.PreSnap;
        bool snapImmediate = !_initialized || dt <= 0.0 || enteringPreSnap;

        var spotter = _spotter;
        _spotter = null;
        foreach (OfficialFigure official in _crew)
        {
            if (spotter is { } drive && official.Role == drive.Role)
            {
                Vector3 from = official.Root.Position;
                float fromYaw = official.Root.Rotation.Y;
                bool place = !_initialized || dt <= 0.0;
                official.SpeedMetersPerSecond = place ? 0f : (drive.Position - from).Length() / MathF.Max((float)dt, 0.0001f);
                official.Root.Position = drive.Position;
                official.TargetPosition = drive.Position;
                official.Root.Rotation = new Vector3(0f, drive.Yaw, 0f);
                ApplySpotterPose(official, drive.Pose, dt, place);
                if (dt > 0 || place)
                {
                    official.UpdateRig(from, fromYaw, dt, place);
                }

                continue;
            }

            ComputeTargetPose(
                official.Role,
                snap.Phase,
                snap.DownDistance.IsKickoff,
                losX,
                attackSign,
                playDirSign,
                endLineX,
                sidelineY,
                ballWorld,
                carrierOrBall,
                defaultCamPos,
                out Vector3 targetPos,
                out float targetYaw);

            OfficialSignal roleSignal = SignalForRole(official.Role, ActiveSignal);
            if (ActiveSignal == OfficialSignal.Penalty)
            {
                roleSignal = ReferenceEquals(official, _flagThrower) ? OfficialSignal.Penalty : OfficialSignal.None;
            }
            if (roleSignal == OfficialSignal.FirstDown)
            {
                // Face downfield so the extended arm points unambiguously in the attack direction.
                targetYaw = LookYaw(Vector3.Zero, new Vector3(attackSign, 0f, 0f));
            }
            else if (roleSignal == OfficialSignal.Incomplete && official.Role == OfficialRole.Referee)
            {
                // Face toward the line/camera so the wide horizontal wave reads clearly.
                targetYaw = LookYaw(targetPos, new Vector3(losX, 0f, 0f));
            }

            Vector3 previousPosition = official.Root.Position;
            float previousYaw = official.Root.Rotation.Y;
            if (snapImmediate)
            {
                official.Root.Position = targetPos;
                official.Root.Rotation = new Vector3(0f, targetYaw, 0f);
                official.TargetPosition = targetPos;
                official.SpeedMetersPerSecond = 0f;
            }
            else
            {
                Vector3 current = official.Root.Position;
                Vector3 toTarget = targetPos - current;
                float dist = toTarget.Length();
                float maxStep = MaxMoveSpeedMetersPerSecond * (float)dt;
                Vector3 nextPos = dist <= maxStep || dist < 0.0001f
                    ? targetPos
                    : current + toTarget * (maxStep / dist);

                if (official.Role is OfficialRole.Referee or OfficialRole.Umpire &&
                    snap.Phase is ExhibitionPhase.PreSnap or ExhibitionPhase.LivePlay)
                {
                    float minClearance = official.Role == OfficialRole.Referee ? CameraRayMinClearanceMeters : 3.0f;
                    nextPos = EnforceCameraClearance(
                        nextPos,
                        defaultCamPos,
                        carrierOrBall,
                        minRayClearance: minClearance,
                        maxFieldZ: sidelineY - 1.5f);
                    if (passLandingCamPos is { } passCam)
                    {
                        nextPos = EnforceCameraClearance(
                            nextPos,
                            passCam,
                            passLandingTarget,
                            minRayClearance: minClearance,
                            maxFieldZ: sidelineY - 1.5f);
                    }
                }

                official.SpeedMetersPerSecond = (nextPos - current).Length() / MathF.Max((float)dt, 0.0001f);
                official.Root.Position = nextPos;
                official.TargetPosition = targetPos;

                float currentYaw = official.Root.Rotation.Y;
                float yawAlpha = 1f - MathF.Exp(-10f * (float)dt);
                float nextYaw = Mathf.LerpAngle(currentYaw, targetYaw, yawAlpha);
                official.Root.Rotation = new Vector3(0f, nextYaw, 0f);
            }

            ApplySignalPose(official, roleSignal, dt, snapImmediate);
            if (dt > 0 || !_initialized || enteringPreSnap)
            {
                official.UpdateRig(previousPosition, previousYaw, dt, snapImmediate);
            }
        }

        _initialized = true;
        _lastPhase = snap.Phase;
    }

    internal Vector3 OfficialPosition(OfficialRole role) => GetOfficial(role).Root.Position;

    /// <summary>Appends every visible official's world position (for presentation cameras that avoid them).</summary>
    internal void AppendVisibleOfficialPositions(List<Vector3> into)
    {
        if (!Visible)
        {
            return;
        }

        foreach (OfficialFigure official in _crew)
        {
            if (official.Root.Visible)
            {
                into.Add(official.Root.GlobalPosition);
            }
        }
    }

    internal Vector3 OfficialTargetPosition(OfficialRole role) => GetOfficial(role).TargetPosition;

    internal bool OfficialIsVisible(OfficialRole role) => Visible && GetOfficial(role).Root.Visible;

    internal bool OfficialUsesCapsule(OfficialRole role)
    {
        OfficialFigure figure = GetOfficial(role);
        return figure.CapsuleBody.Visible;
    }

    internal string? OfficialGait(OfficialRole role) => GetOfficial(role).Rig?.Playing;

    internal (Vector3 Left, Vector3 Right) OfficialAnkles(OfficialRole role) =>
        GetOfficial(role).Rig is { } rig
            ? (rig.BonePosition("Foot.L"), rig.BonePosition("Foot.R"))
            : (Vector3.Zero, Vector3.Zero);

    internal OfficialSignal OfficialCurrentSignal(OfficialRole role) => GetOfficial(role).CurrentSignal;

    /// <summary>Penalty flag, for checks: it must land on the turf (Y near 0) at the foul spot.</summary>
    internal Vector3 ThrownFlagPosition => _thrownFlag.Position;
    internal bool ThrownFlagVisible => _thrownFlag.Visible;
    internal OfficialRole? FlagThrowerRole => _flagThrower?.Role;

    internal (Vector3 LeftArmDeg, Vector3 RightArmDeg) OfficialArmRotationsDegrees(OfficialRole role)
    {
        OfficialFigure figure = GetOfficial(role);
        return (figure.LeftShoulder.RotationDegrees, figure.RightShoulder.RotationDegrees);
    }

    internal (Vector3 LeftHandOffsetFromShoulder, Vector3 RightHandOffsetFromShoulder) OfficialHandOffsets(
        OfficialRole role)
    {
        OfficialFigure figure = GetOfficial(role);
        if (!figure.CapsuleBody.Visible && figure.Rig is { } rig)
        {
            return (rig.BonePosition("HandSocket.L") - rig.BonePosition("UpperArm.L"),
                rig.BonePosition("HandSocket.R") - rig.BonePosition("UpperArm.R"));
        }

        Vector3 leftShoulder = figure.LeftShoulder.GlobalPosition;
        Vector3 rightShoulder = figure.RightShoulder.GlobalPosition;
        Vector3 leftHand = figure.LeftHandMarker.GlobalPosition;
        Vector3 rightHand = figure.RightHandMarker.GlobalPosition;
        return (leftHand - leftShoulder, rightHand - rightShoulder);
    }

    /// <summary>
    /// Checks whether any visible official's cylindrical silhouette intersects or comes within
    /// <paramref name="clearanceRadiusMeters"/> of the 3D segment between <paramref name="cameraPosition"/>
    /// and <paramref name="carrierPosition"/>.
    /// </summary>
    internal bool WouldOccludeCameraRay(
        Vector3 cameraPosition,
        Vector3 carrierPosition,
        float clearanceRadiusMeters = 1.25f)
    {
        if (!Visible)
        {
            return false;
        }

        foreach (OfficialFigure official in _crew)
        {
            if (!official.Root.Visible)
            {
                continue;
            }

            Vector3 p = official.Root.Position;
            // Official body occupies vertical span [0, 1.85m] at (p.X, p.Z).
            float dist = DistanceFromVerticalCapsuleToSegment(
                p,
                bottomY: 0f,
                topY: 1.85f,
                cameraPosition,
                carrierPosition);
            if (dist < clearanceRadiusMeters)
            {
                return true;
            }
        }

        return false;
    }

    internal float OfficialCameraRayClearance(OfficialRole role, Vector3 cameraPosition, Vector3 carrierPosition)
    {
        OfficialFigure official = GetOfficial(role);
        return DistanceFromVerticalCapsuleToSegment(
            official.Root.Position,
            bottomY: 0f,
            topY: 1.85f,
            cameraPosition,
            carrierPosition);
    }

    internal static float MinimumCameraRayClearance(
        Officials officials,
        Vector3 cameraPosition,
        Vector3 carrierPosition)
    {
        ArgumentNullException.ThrowIfNull(officials);
        float min = float.PositiveInfinity;
        foreach (OfficialFigure official in officials._crew)
        {
            if (!official.Root.Visible)
            {
                continue;
            }

            float d = DistanceFromVerticalCapsuleToSegment(
                official.Root.Position,
                bottomY: 0f,
                topY: 1.85f,
                cameraPosition,
                carrierPosition);
            if (d < min)
            {
                min = d;
            }
        }

        return min;
    }

    private OfficialFigure GetOfficial(OfficialRole role) => _crew[(int)role];

    private void UpdateActiveSignal(
        ExhibitionSnapshot snap,
        MatchSnapshot? playSnap,
        int attackSign,
        bool carrierIsDefense,
        float goalLineX,
        float sidelineY,
        double dt)
    {
        if (snap.Phase == ExhibitionPhase.PenaltyEnforcement && !snap.PendingPenalties.IsDefaultOrEmpty)
        {
            ActiveSignal = OfficialSignal.Penalty;
            return;
        }

        if (snap.Phase is ExhibitionPhase.PreSnap or ExhibitionPhase.LivePlay)
        {
            _staleRulingRef = snap.LastRuling;
            _signalElapsed = 0;
            ActiveSignal = OfficialSignal.None;
            return;
        }

        if (snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.Overtime)
        {
            _signalElapsed = 0;
            ActiveSignal = OfficialSignal.None;
            return;
        }

        _signalElapsed += dt;

        // If LastRuling was updated for this finished play (or provided directly on a DeadBall/BetweenPlays snapshot),
        // it is the single authoritative source of the ruling signal.
        if (snap.LastRuling is { } ruling && !ReferenceEquals(ruling, _staleRulingRef))
        {
            ActiveSignal = ClassifyRulingSignal(ruling, snap.LastKick);
            return;
        }

        // During DeadBall before CommitRuling commits LastRuling, derive the immediate signal from committed playSnap.
        if (snap.Phase == ExhibitionPhase.DeadBall && playSnap is not null)
        {
            ActiveSignal = ClassifyDeadBallPlaySignal(playSnap, attackSign, carrierIsDefense, goalLineX, sidelineY);
            return;
        }

        ActiveSignal = OfficialSignal.None;
    }

    /// <summary>Throws the gold penalty flag from the nearest official and lands it on the turf at the foul spot.</summary>
    private void UpdatePenaltyFlag(ExhibitionSnapshot snap, Vector3 ballWorld, double dt)
    {
        if (snap.PendingPenalties.IsDefaultOrEmpty)
        {
            ClearPenaltyFlag();
            return;
        }

        PenaltyFlag flag = snap.PendingPenalties[0];
        bool samePenalty = _penaltyFlagActive &&
            _activePenaltyPlayNumber == snap.PlayNumber &&
            _activePenaltyFlag == flag;
        if (!samePenalty)
        {
            _flagThrower?.SetBeltFlagVisible(true);
            float endLineX = (float)_dimensions.EndLineXMeters;
            float spotX = float.IsFinite(flag.SpotXMeters)
                ? Math.Clamp(flag.SpotXMeters, -endLineX, endLineX)
                : ballWorld.X;
            var spot = new Vector3(spotX, FlagLandedYMeters, ballWorld.Z);
            _flagThrower = NearestOfficial(spot);
            _flagThrower.SetBeltFlagVisible(false);
            _penaltyFlagActive = true;
            _activePenaltyPlayNumber = snap.PlayNumber;
            _activePenaltyFlag = flag;
            _flagStart = _flagThrower.Root.Position + new Vector3(0f, FlagThrowHeightMeters, 0f);
            _flagEnd = spot;
            _flagElapsed = 0.0;
            _thrownFlag.Visible = true;
        }

        _flagElapsed = Math.Min(_flagElapsed + dt, FlagFlightSeconds);
        float t = (float)(_flagElapsed / FlagFlightSeconds);
        float tumble = MathF.Sin(MathF.PI * t);
        _thrownFlag.Position = _flagStart.Lerp(_flagEnd, t) + Vector3.Up * (4f * FlagArcMeters * t * (1f - t));
        _thrownFlag.Rotation = new Vector3(0.65f * tumble, MathF.PI * 4f * t, 0.4f * tumble);
    }

    private void ClearPenaltyFlag()
    {
        _flagThrower?.SetBeltFlagVisible(true);
        _penaltyFlagActive = false;
        _activePenaltyPlayNumber = -1;
        _activePenaltyFlag = null;
        _flagThrower = null;
        _thrownFlag.Visible = false;
    }

    private OfficialFigure NearestOfficial(Vector3 spot)
    {
        OfficialFigure nearest = _crew[0];
        float nearestSq = float.PositiveInfinity;
        foreach (OfficialFigure official in _crew)
        {
            float dx = official.Root.Position.X - spot.X;
            float dz = official.Root.Position.Z - spot.Z;
            float distanceSq = dx * dx + dz * dz;
            if (distanceSq < nearestSq)
            {
                nearest = official;
                nearestSq = distanceSq;
            }
        }

        return nearest;
    }

    private static OfficialSignal ClassifyRulingSignal(PlayRuling ruling, KickOutcomeSnapshot? lastKick)
    {
        if (ruling.ScoringKind is ScoringKind.Touchdown or ScoringKind.FieldGoal or
            ScoringKind.ExtraPoint or ScoringKind.TwoPoint or ScoringKind.DefensiveTwoPoint)
        {
            return OfficialSignal.Touchdown;
        }

        if (ruling.OutcomeKind == PlayOutcomeKind.IncompletePass ||
            lastKick is { ResultKind: KickResultKind.MissedWideLeft or KickResultKind.MissedWideRight or KickResultKind.Short } ||
            (ruling.OutcomeKind == PlayOutcomeKind.Try && ruling.ScoringKind == ScoringKind.None))
        {
            return OfficialSignal.Incomplete;
        }

        if (ruling.FirstDownEarned)
        {
            return OfficialSignal.FirstDown;
        }

        return OfficialSignal.None;
    }

    private static OfficialSignal ClassifyDeadBallPlaySignal(
        MatchSnapshot playSnap,
        int attackSign,
        bool carrierIsDefense,
        float goalLineX,
        float sidelineY)
    {
        if (playSnap.Passing is not { } passing)
        {
            return OfficialSignal.None;
        }

        if (passing.Ball.Owner is { } ownerId)
        {
            foreach (PlayerSnapshot player in playSnap.Players)
            {
                if (player.PlayerId == ownerId)
                {
                    int dir = carrierIsDefense ? -attackSign : attackSign;
                    bool inEndZone = player.PositionMeters.X * dir >= goalLineX &&
                        MathF.Abs(player.PositionMeters.Y) <= sidelineY;
                    if (inEndZone)
                    {
                        return OfficialSignal.Touchdown;
                    }

                    break;
                }
            }
        }
        else if (passing.Diagnostics.Outcome is PassOutcome.Incomplete or PassOutcome.Dropped or PassOutcome.OutOfBounds)
        {
            return OfficialSignal.Incomplete;
        }

        return OfficialSignal.None;
    }

    private static OfficialSignal SignalForRole(OfficialRole role, OfficialSignal activeSignal) => activeSignal switch
    {
        OfficialSignal.Touchdown => role is OfficialRole.Referee or OfficialRole.SideJudge or OfficialRole.Umpire
            ? OfficialSignal.Touchdown
            : OfficialSignal.None,
        OfficialSignal.FirstDown => role is OfficialRole.Referee or OfficialRole.DownJudge or OfficialRole.LineJudge
            ? OfficialSignal.FirstDown
            : OfficialSignal.None,
        OfficialSignal.Incomplete => OfficialSignal.Incomplete,
        _ => OfficialSignal.None
    };

    private void ComputeTargetPose(
        OfficialRole role,
        ExhibitionPhase phase,
        bool isKickoff,
        float losX,
        int attackSign,
        int playDirSign,
        float endLineX,
        float sidelineY,
        Vector3 ballWorld,
        Vector3 carrierOrBall,
        Vector3 defaultCamPos,
        out Vector3 targetPos,
        out float targetYaw)
    {
        float maxX = endLineX - 1.5f;
        float losSidelineX = Math.Clamp(losX - 0.35f * attackSign, -maxX, maxX);
        float liveSidelineX = Math.Clamp(ballWorld.X - 2.2f * playDirSign, -maxX, maxX);
        float preSnapWingX = Math.Clamp(losX + WingDownfieldMeters * attackSign, -maxX, maxX);
        float liveWingX = Math.Clamp(ballWorld.X + (WingDownfieldMeters - 1.5f) * playDirSign, -maxX, maxX);

        switch (role)
        {
            case OfficialRole.Referee:
                {
                    float backOffset = phase switch
                    {
                        ExhibitionPhase.LivePlay => RefereeLiveTrailMeters,
                        ExhibitionPhase.BetweenPlays or ExhibitionPhase.QuarterBreak => 9.5f,
                        _ => RefereeBackfieldDepthMeters
                    };
                    float anchorX = phase == ExhibitionPhase.LivePlay ? ballWorld.X : losX;
                    int dir = phase == ExhibitionPhase.LivePlay ? playDirSign : attackSign;
                    float x = Math.Clamp(anchorX - backOffset * dir, -maxX, maxX);

                    float desiredZ = isKickoff
                        ? _refereeSideSign * (sidelineY - 3.0f)
                        : _refereeSideSign * RefereeLateralOffsetMeters;

                    targetPos = new Vector3(x, 0f, desiredZ);
                    targetPos = EnsureLateralCarrierClearance(
                        targetPos,
                        carrierOrBall,
                        _refereeSideSign,
                        RefereeMinCarrierLaneClearance,
                        sidelineY - 2.0f);
                    targetPos = EnforceCameraClearance(
                        targetPos,
                        defaultCamPos,
                        carrierOrBall,
                        CameraRayMinClearanceMeters,
                        sidelineY - 2.0f);
                    Vector3 lookTarget = phase == ExhibitionPhase.LivePlay
                        ? ballWorld
                        : new Vector3(losX, 0f, 0f);
                    targetYaw = LookYaw(targetPos, lookTarget);
                    return;
                }
            case OfficialRole.DownJudge:
                {
                    float x = phase == ExhibitionPhase.LivePlay ? liveSidelineX : losSidelineX;
                    targetPos = new Vector3(x, 0f, sidelineY + SidelineLosOffsetMeters);
                    Vector3 lookTarget = phase == ExhibitionPhase.LivePlay
                        ? ballWorld
                        : new Vector3(losX, 0f, 0f);
                    targetYaw = LookYaw(targetPos, lookTarget);
                    return;
                }
            case OfficialRole.LineJudge:
                {
                    float x = phase == ExhibitionPhase.LivePlay ? liveSidelineX : losSidelineX;
                    targetPos = new Vector3(x, 0f, -(sidelineY + SidelineLosOffsetMeters));
                    Vector3 lookTarget = phase == ExhibitionPhase.LivePlay
                        ? ballWorld
                        : new Vector3(losX, 0f, 0f);
                    targetYaw = LookYaw(targetPos, lookTarget);
                    return;
                }
            case OfficialRole.SideJudge:
                {
                    float x = phase == ExhibitionPhase.LivePlay ? liveWingX : preSnapWingX;
                    targetPos = new Vector3(x, 0f, sidelineY + SidelineWingOffsetMeters);
                    Vector3 lookTarget = phase == ExhibitionPhase.LivePlay
                        ? ballWorld
                        : new Vector3(losX, 0f, 0f);
                    targetYaw = LookYaw(targetPos, lookTarget);
                    return;
                }
            case OfficialRole.Umpire:
                {
                    if (phase is ExhibitionPhase.BetweenPlays or ExhibitionPhase.QuarterBreak or ExhibitionPhase.PenaltyEnforcement)
                    {
                        // Spot the ball at the new line of scrimmage between plays, offset slightly from Z=0 camera center.
                        float spotX = Math.Clamp(losX - 0.45f * attackSign, -maxX, maxX);
                        float spotZ = -_refereeSideSign * 2.2f;
                        targetPos = new Vector3(spotX, 0f, spotZ);
                        targetYaw = LookYaw(targetPos, new Vector3(losX, 0f, 0f));
                        return;
                    }

                    if (phase == ExhibitionPhase.DeadBall)
                    {
                        float spotX = Math.Clamp(ballWorld.X, -maxX, maxX);
                        float spotZ = -_refereeSideSign * 5.0f;
                        targetPos = new Vector3(spotX, 0f, spotZ);
                        targetYaw = LookYaw(targetPos, ballWorld);
                        return;
                    }

                    float wingX = phase == ExhibitionPhase.LivePlay ? liveWingX : preSnapWingX;
                    targetPos = new Vector3(wingX, 0f, -(sidelineY + SidelineWingOffsetMeters));
                    Vector3 lookAt = phase == ExhibitionPhase.LivePlay
                        ? ballWorld
                        : new Vector3(losX, 0f, 0f);
                    targetYaw = LookYaw(targetPos, lookAt);
                    return;
                }
            default:
                targetPos = Vector3.Zero;
                targetYaw = 0f;
                return;
        }
    }

    private static void ResolveBallAndCarrier(
        ExhibitionSnapshot snap,
        MatchSnapshot? playSnap,
        float losX,
        int attackSign,
        out Vector3 ballWorld,
        out Vector3 carrierOrBall,
        out bool carrierIsDefense)
    {
        carrierIsDefense = false;

        if (playSnap?.Passing is { } passing)
        {
            if (passing.Ball.Owner is { } ownerId)
            {
                foreach (PlayerSnapshot player in playSnap.Players)
                {
                    if (player.PlayerId == ownerId)
                    {
                        Vector3 p = PracticeField.Point(player.PositionMeters);
                        if (IsFinite(p))
                        {
                            ballWorld = p;
                            carrierOrBall = new Vector3(p.X, 1.0f, p.Z);
                            carrierIsDefense = player.TeamId.Value == 2;
                            return;
                        }

                        break;
                    }
                }
            }

            Vector3 b = PracticeField.Point(passing.Ball.PositionMeters);
            if (IsFinite(b))
            {
                ballWorld = b;
                carrierOrBall = new Vector3(b.X, Math.Clamp(b.Y, 0.8f, 2.0f), b.Z);
                return;
            }
        }

        if (snap.KickLive is { } kickLive)
        {
            Vector3 kb = PracticeField.Point(kickLive.Ball.PositionMeters);
            if (IsFinite(kb))
            {
                ballWorld = kb;
                carrierOrBall = new Vector3(kb.X, Math.Clamp(kb.Y, 0.8f, 2.0f), kb.Z);
                return;
            }
        }

        ballWorld = new Vector3(losX, 0.2f, 0f);
        carrierOrBall = new Vector3(losX - 3.5f * attackSign, 1.0f, 0f);
    }

    private static Vector3 EstimateDefaultCameraPosition(
        bool isPreSnap,
        float losX,
        int playDirSign,
        Vector3 carrierOrBall)
    {
        float dist = isPreSnap
            ? GameplayFeelConfig.Default.PreSnapDistanceMeters * PlayCameraRig.PreSnapDistanceScale
            : GameplayFeelConfig.Default.FollowDistanceMeters;
        float pitchDeg = isPreSnap
            ? GameplayFeelConfig.Default.PreSnapPitchDegrees
            : GameplayFeelConfig.Default.FollowPitchDegrees;
        float pitch = Mathf.DegToRad(pitchDeg);
        Vector3 aim = isPreSnap
            ? new Vector3(losX + 3.2f * playDirSign, 0.75f, 0f)
            : new Vector3(carrierOrBall.X + 4.4f * playDirSign, carrierOrBall.Y + 0.2f, carrierOrBall.Z);
        float horizontal = MathF.Cos(pitch) * dist;
        return new Vector3(
            aim.X - playDirSign * horizontal,
            aim.Y + MathF.Sin(pitch) * dist,
            aim.Z);
    }

    private static Vector3 EnsureLateralCarrierClearance(
        Vector3 target,
        Vector3 carrierPos,
        int preferredSideSign,
        float minLaneClearance,
        float maxFieldZ)
    {
        float dz = target.Z - carrierPos.Z;
        if (MathF.Abs(dz) >= minLaneClearance)
        {
            return new Vector3(target.X, target.Y, Math.Clamp(target.Z, -maxFieldZ, maxFieldZ));
        }

        int pushSign = MathF.Abs(dz) > 0.1f ? (dz >= 0f ? 1 : -1) : preferredSideSign;
        float candidate = carrierPos.Z + pushSign * minLaneClearance;
        if (MathF.Abs(candidate) > maxFieldZ)
        {
            candidate = carrierPos.Z - pushSign * minLaneClearance;
        }

        return new Vector3(target.X, target.Y, Math.Clamp(candidate, -maxFieldZ, maxFieldZ));
    }

    private static Vector3 EnforceCameraClearance(
        Vector3 target,
        Vector3 camPos,
        Vector3 carrierPos,
        float minRayClearance,
        float maxFieldZ)
    {
        Vector2 seg = new(carrierPos.X - camPos.X, carrierPos.Z - camPos.Z);
        float segLenSq = seg.LengthSquared();
        if (segLenSq < 0.0001f)
        {
            return target;
        }

        Vector2 toTarget = new(target.X - camPos.X, target.Z - camPos.Z);
        float t = Math.Clamp(toTarget.Dot(seg) / segLenSq, 0f, 1f);
        Vector2 closest = new Vector2(camPos.X, camPos.Z) + seg * t;
        float distXZ = new Vector2(target.X - closest.X, target.Z - closest.Y).Length();
        if (distXZ >= minRayClearance)
        {
            return target;
        }

        // Push laterally along Z away from the camera-to-carrier ray so the sightline stays open.
        float dz = target.Z - closest.Y;
        float pushSign = MathF.Abs(dz) > 0.05f ? MathF.Sign(dz) : (closest.Y >= 0f ? -1f : 1f);
        float pushedZ = closest.Y + pushSign * minRayClearance;
        if (MathF.Abs(pushedZ) > maxFieldZ)
        {
            pushedZ = closest.Y - pushSign * minRayClearance;
        }

        return new Vector3(target.X, target.Y, Math.Clamp(pushedZ, -maxFieldZ, maxFieldZ));
    }

    private static float DistanceFromVerticalCapsuleToSegment(
        Vector3 basePos,
        float bottomY,
        float topY,
        Vector3 segA,
        Vector3 segB)
    {
        Vector3 ab = segB - segA;
        float abLenSq = ab.LengthSquared();
        if (abLenSq < 0.0001f)
        {
            float clampedY = Math.Clamp(segA.Y, basePos.Y + bottomY, basePos.Y + topY);
            return segA.DistanceTo(new Vector3(basePos.X, clampedY, basePos.Z));
        }

        // Sample analytical closest approach in XZ and check capsule vertical extent along the segment.
        Vector2 abXZ = new(ab.X, ab.Z);
        float abXZSq = abXZ.LengthSquared();
        float tBest = abXZSq > 0.0001f
            ? Math.Clamp(new Vector2(basePos.X - segA.X, basePos.Z - segA.Z).Dot(abXZ) / abXZSq, 0f, 1f)
            : 0.5f;

        float minDist = float.PositiveInfinity;
        for (int i = -1; i <= 1; i++)
        {
            float t = Math.Clamp(tBest + i * 0.05f, 0f, 1f);
            Vector3 p = segA + ab * t;
            float cy = Math.Clamp(p.Y, basePos.Y + bottomY, basePos.Y + topY);
            float d = p.DistanceTo(new Vector3(basePos.X, cy, basePos.Z));
            if (d < minDist)
            {
                minDist = d;
            }
        }

        return minDist;
    }

    private void ApplySignalPose(OfficialFigure official, OfficialSignal signal, double dt, bool snapImmediate)
    {
        official.CurrentSignal = signal;
        official.HoldArms = false;

        Vector3 leftTargetDeg;
        Vector3 rightTargetDeg;

        switch (signal)
        {
            case OfficialSignal.Touchdown:
                leftTargetDeg = new Vector3(0f, 0f, 172f);
                rightTargetDeg = new Vector3(0f, 0f, -172f);
                break;

            case OfficialSignal.FirstDown:
                leftTargetDeg = new Vector3(0f, 0f, 8f);
                rightTargetDeg = new Vector3(-86f, 0f, -4f);
                break;

            case OfficialSignal.Incomplete:
                {
                    float wave = MathF.Sin((float)_signalElapsed * 8.5f);
                    leftTargetDeg = new Vector3(-22f, 32f * wave, 88f);
                    rightTargetDeg = new Vector3(-22f, -32f * wave, -88f);
                    break;
                }

            case OfficialSignal.Penalty:
                // Thrower's right arm up with the flag in hand; the left arm stays at the side.
                leftTargetDeg = new Vector3(0f, 0f, 7f);
                rightTargetDeg = new Vector3(0f, 0f, -172f);
                break;

            default:
                {
                    float stride = Math.Clamp(official.SpeedMetersPerSecond / 6.0f, 0f, 1f);
                    float swing = stride * 28f * MathF.Sin((float)_walkPhase + (int)official.Role * 1.1f);
                    leftTargetDeg = new Vector3(swing, 0f, 7f);
                    rightTargetDeg = new Vector3(-swing, 0f, -7f);
                    break;
                }
        }

        if (snapImmediate || dt <= 0.0)
        {
            official.SetArmRotationsDegrees(leftTargetDeg, rightTargetDeg);
        }
        else
        {
            float alpha = 1f - MathF.Exp(-18f * (float)dt);
            Vector3 left = official.LeftShoulder.RotationDegrees.Lerp(leftTargetDeg, alpha);
            Vector3 right = official.RightShoulder.RotationDegrees.Lerp(rightTargetDeg, alpha);
            official.SetArmRotationsDegrees(left, right);
        }
    }

    /// <summary>
    /// Ball-relay arms: both hands up to take a toss, the right arm low and forward to carry the ball at the hip, and
    /// reaching further down to set it at the spot. Held poses keep the walk's arm swing off the carrying arm.
    /// </summary>
    private void ApplySpotterPose(OfficialFigure official, SpotterPose pose, double dt, bool snapImmediate)
    {
        official.HoldArms = false;
        if (pose == SpotterPose.None)
        {
            ApplySignalPose(official, OfficialSignal.None, dt, snapImmediate);
            return;
        }

        (Vector3 left, Vector3 right) = pose switch
        {
            SpotterPose.Receive => (new Vector3(-62f, 0f, 14f), new Vector3(-62f, 0f, -14f)),
            SpotterPose.Carry => (new Vector3(0f, 0f, 7f), new Vector3(-40f, 0f, -4f)),
            _ => (new Vector3(-14f, 0f, 7f), new Vector3(-22f, 0f, -4f))
        };
        // Held arms override the walk's arm swing on the rig, like a signal.
        official.CurrentSignal = OfficialSignal.None;
        official.HoldArms = true;
        if (snapImmediate || dt <= 0.0)
        {
            official.SetArmRotationsDegrees(left, right);
            return;
        }

        float alpha = 1f - MathF.Exp(-14f * (float)dt);
        official.SetArmRotationsDegrees(official.LeftShoulder.RotationDegrees.Lerp(left, alpha),
            official.RightShoulder.RotationDegrees.Lerp(right, alpha));
    }

    private static float LookYaw(Vector3 from, Vector3 to)
    {
        float dx = to.X - from.X;
        float dz = to.Z - from.Z;
        if (dx * dx + dz * dz < 0.0001f)
        {
            return 0f;
        }

        return MathF.Atan2(dx, dz);
    }

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static ShaderMaterial CreateStripeMaterial(float stripeCount)
    {
        _stripedShader ??= new Shader { Code = StripedJerseyShaderCode };
        var mat = new ShaderMaterial { Shader = _stripedShader };
        mat.SetShaderParameter("stripe_count", stripeCount);
        return mat;
    }

    private static OfficialFigure CreateOfficial(OfficialRole role, bool whiteCap, ShaderMaterial capsuleStripeMat)
    {
        var root = new Node3D { Name = role.ToString() };
        StandardMaterial3D capMat = PracticeField.Material(whiteCap ? WhiteCapColor : BlackCapColor);
        OfficialRig? rig = OfficialRig.Attach(root, capMat);

        var capsule = new Node3D { Name = "CapsuleBody", Visible = rig is null };
        root.AddChild(capsule);
        capsule.AddChild(Part(
            "CapsuleTorso",
            new CapsuleMesh { Radius = 0.20f, Height = 1.64f, RadialSegments = 12, Material = capsuleStripeMat },
            new Vector3(0f, 0.82f, 0f),
            GeometryInstance3D.ShadowCastingSetting.On));
        capsule.AddChild(Part(
            "CapsuleVisor",
            new BoxMesh { Size = new Vector3(0.18f, 0.09f, 0.18f), Material = capMat },
            new Vector3(0f, 1.56f, 0.16f),
            GeometryInstance3D.ShadowCastingSetting.Off));

        (Node3D leftArm, Node3D leftHand) = BuildCapsuleArm(
            "CapsuleLeftArm", new Vector3(0.245f, ShoulderHeightMeters, 0f), capsuleStripeMat);
        (Node3D rightArm, Node3D rightHand) = BuildCapsuleArm(
            "CapsuleRightArm", new Vector3(-0.245f, ShoulderHeightMeters, 0f), capsuleStripeMat);
        capsule.AddChild(leftArm);
        capsule.AddChild(rightArm);
        return new OfficialFigure(role, root, rig, capsule, leftArm, rightArm, leftHand, rightHand);
    }

    private sealed class OfficialRig(PracticeRig rig, Skeleton3D skeleton, int chest,
        int leftUpper, int leftForearm, int rightUpper, int rightForearm, MeshInstance3D beltFlag)
    {
        private const float SprintSpeed = 6.8f;
        private float _armPoseWeight;
        private Vector3 _leftSignal;
        private Vector3 _rightSignal;

        public string? Playing => rig.Playing;

        public bool Visible { set => rig.Visible = value; }
        public bool BeltFlagVisible { set => beltFlag.Visible = value; }

        public Vector3 BonePosition(string bone) =>
            skeleton.ToGlobal(skeleton.GetBoneGlobalPose(skeleton.FindBone(bone)).Origin);

        public static OfficialRig? Attach(Node3D parent, StandardMaterial3D capMat)
        {
            if (PracticeRig.Attach(parent, teamColor: null) is not { } rig)
            {
                return null;
            }

            Skeleton3D skeleton = rig.Model.FindChildren("*", "Skeleton3D", owned: false)
                .OfType<Skeleton3D>().First();
            int chest = skeleton.FindBone("Chest");
            int leftUpper = skeleton.FindBone("UpperArm.L");
            int leftForearm = skeleton.FindBone("Forearm.L");
            int rightUpper = skeleton.FindBone("UpperArm.R");
            int rightForearm = skeleton.FindBone("Forearm.R");
            int capSocket = skeleton.FindBone("HelmetSocket");
            if (chest < 0 || leftUpper < 0 || leftForearm < 0 || rightUpper < 0 || rightForearm < 0 ||
                capSocket < 0 || skeleton.FindBone("HandSocket.L") < 0 || skeleton.FindBone("HandSocket.R") < 0)
            {
                rig.Model.Free();
                return null;
            }

            if (rig.Model.FindChildren("*", "MeshInstance3D", owned: false).FirstOrDefault()
                    is not MeshInstance3D { Mesh: ArrayMesh playerMesh } mesh)
            {
                rig.Model.Free();
                return null;
            }

            _officialMesh ??= DressRig(playerMesh);
            mesh.Mesh = _officialMesh;
            var cap = new BoneAttachment3D { Name = "RefereeCap", BoneName = "HelmetSocket" };
            skeleton.AddChild(cap);
            var crown = Part("Crown", new SphereMesh
            {
                Radius = 0.110f, Height = 0.113f, RadialSegments = 20, Rings = 10, Material = capMat
            }, new Vector3(0f, -0.024f, 0.053f), GeometryInstance3D.ShadowCastingSetting.On);
            crown.Scale = new Vector3(1f, 1f, 1.12f);
            cap.AddChild(crown);
            var visor = Part("Visor", new CylinderMesh
            {
                TopRadius = 0.086f, BottomRadius = 0.086f, Height = 0.014f, RadialSegments = 20, Material = capMat
            }, new Vector3(0f, -0.061f, 0.169f), GeometryInstance3D.ShadowCastingSetting.On);
            visor.Scale = new Vector3(1f, 1f, 0.83f);
            cap.AddChild(visor);

            var flag = new BoneAttachment3D { Name = "FlagSocket", BoneName = "Pelvis" };
            skeleton.AddChild(flag);
            MeshInstance3D beltFlag = Part("PenaltyFlag", new BoxMesh
            {
                Size = new Vector3(0.029f, 0.082f, 0.046f), Material = PracticeField.Material(FlagGoldColor)
            }, new Vector3(0.155f, 0.12f, 0.067f), GeometryInstance3D.ShadowCastingSetting.Off);
            flag.AddChild(beltFlag);

            rig.SetHeight(1.80f);
            rig.UseManualPlayback();
            return new OfficialRig(rig, skeleton, chest, leftUpper, leftForearm, rightUpper, rightForearm, beltFlag);
        }

        private static ArrayMesh DressRig(ArrayMesh playerMesh)
        {
            var officialMesh = new ArrayMesh { ResourceName = "RefereeUniform" };
            var jersey = new ShaderMaterial { Shader = new Shader { Code = RigJerseyShaderCode } };
            var pants = PracticeField.Material(KnickersColor);
            for (int surface = 0; surface < playerMesh.GetSurfaceCount(); surface++)
            {
                Material material = playerMesh.SurfaceGetMaterial(surface);
                string garment = material.ResourceName.ToString();
                if (garment is "Helmet" or "Facemask" or "Markings")
                {
                    continue;
                }

                Godot.Collections.Array arrays = playerMesh.SurfaceGetArrays(surface);
                if (garment is "Graphite" or "JerseyTrim")
                {
                    RemoveHelmetFittings(arrays, keepEyes: garment == "Graphite");
                }

                officialMesh.AddSurfaceFromArrays(playerMesh.SurfaceGetPrimitiveType(surface), arrays);
                officialMesh.SurfaceSetMaterial(officialMesh.GetSurfaceCount() - 1, garment switch
                {
                    "Jersey" => jersey,
                    "Pants" => pants,
                    _ => material
                });
            }

            return officialMesh;
        }

        private static void RemoveHelmetFittings(Godot.Collections.Array arrays, bool keepEyes)
        {
            // The shared export combines small helmet fittings with these clothing surfaces.
            // Remove their bind-pose triangles before skinning so they stay hidden in every pose.
            var vertices = (Vector3[])arrays[(int)Mesh.ArrayType.Vertex];
            var indices = (int[])arrays[(int)Mesh.ArrayType.Index];
            List<int> clothing = new(indices.Length);
            float garmentTop = keepEyes ? 1.58f : 1.62f;
            for (int i = 0; i < indices.Length; i += 3)
            {
                Vector3 center = (vertices[indices[i]] + vertices[indices[i + 1]] + vertices[indices[i + 2]]) / 3f;
                bool eyeArea = MathF.Abs(center.X) < 0.071f && center.Y < 1.79f && center.Z < 0.182f;
                if (center.Y <= garmentTop || keepEyes && eyeArea)
                {
                    clothing.Add(indices[i]);
                    clothing.Add(indices[i + 1]);
                    clothing.Add(indices[i + 2]);
                }
            }

            arrays[(int)Mesh.ArrayType.Index] = clothing.ToArray();
        }

        public void Update(Vector3 velocity, float yaw, float speedChange, float yawRate, double dt, bool snap,
            bool signaling, Vector3 leftDegrees, Vector3 rightDegrees)
        {
            float speed = velocity.Length();
            Vector3 local = velocity.Rotated(Vector3.Up, -yaw);
            var motion = new PracticeMotion(speed, speedChange, speed > 0 ? local.Z / speed : 0,
                speed > 0 ? local.X / speed : 0, SprintSpeed, Vector2.Zero, yawRate);
            rig.Update(motion, snap);
            bool poseArms = signaling || rig.Playing == "Idle";
            float target = poseArms ? 1f : 0f;
            _armPoseWeight = snap ? target : Mathf.MoveToward(_armPoseWeight, target, (float)dt * 7f);
            if (poseArms)
            {
                _leftSignal = leftDegrees;
                _rightSignal = rightDegrees;
            }

            rig.AdvanceAnimation(dt, applyGaitBlend: _armPoseWeight == 0f);
            if (_armPoseWeight > 0f)
            {
                PoseArm(leftUpper, leftForearm, _leftSignal);
                PoseArm(rightUpper, rightForearm, _rightSignal);
            }
        }

        private void PoseArm(int upper, int forearm, Vector3 degrees)
        {
            Vector3 aim = Basis.FromEuler(degrees * (Mathf.Pi / 180f)) * Vector3.Down;
            AimBone(upper, chest, aim);
            AimBone(forearm, upper, aim);
        }

        private void AimBone(int bone, int parent, Vector3 aim)
        {
            Basis from = skeleton.GetBoneGlobalPose(bone).Basis.Orthonormalized();
            Basis parentPose = skeleton.GetBoneGlobalPose(parent).Basis.Orthonormalized();
            Basis target = new Basis(new Quaternion(from.Y, aim)) * from;
            Quaternion rotation = (parentPose.Inverse() * target).GetRotationQuaternion();
            Quaternion current = skeleton.GetBonePoseRotation(bone).Normalized();
            skeleton.SetBonePoseRotation(bone, current.Slerp(rotation, _armPoseWeight).Normalized());
        }
    }

    private static (Node3D ShoulderPivot, Node3D HandMarker) BuildCapsuleArm(
        string name,
        Vector3 pivotPos,
        ShaderMaterial stripeMat)
    {
        var pivot = new Node3D { Name = name, Position = pivotPos };
        pivot.AddChild(Part(
            "CapsuleArmMesh",
            new CapsuleMesh { Radius = 0.048f, Height = ArmLengthMeters, RadialSegments = 8, Material = stripeMat },
            new Vector3(0f, -ArmLengthMeters * 0.5f, 0f),
            GeometryInstance3D.ShadowCastingSetting.Off));
        var marker = new Node3D { Name = "CapsuleHandMarker", Position = new Vector3(0f, -ArmLengthMeters, 0f) };
        pivot.AddChild(marker);
        return (pivot, marker);
    }

    private static MeshInstance3D Part(
        string name,
        Mesh mesh,
        Vector3 position,
        GeometryInstance3D.ShadowCastingSetting castShadow) =>
        new()
        {
            Name = name,
            Mesh = mesh,
            Position = position,
            CastShadow = castShadow
        };

    private sealed class OfficialFigure(
        OfficialRole role,
        Node3D root,
        OfficialRig? rig,
        Node3D capsuleBody,
        Node3D leftShoulder,
        Node3D rightShoulder,
        Node3D leftHandMarker,
        Node3D rightHandMarker)
    {
        private float _previousSpeed;

        public OfficialRole Role { get; } = role;
        public Node3D Root { get; } = root;
        public OfficialRig? Rig { get; } = rig;
        public Node3D CapsuleBody { get; } = capsuleBody;
        public Node3D LeftShoulder { get; } = leftShoulder;
        public Node3D RightShoulder { get; } = rightShoulder;
        public Node3D LeftHandMarker { get; } = leftHandMarker;
        public Node3D RightHandMarker { get; } = rightHandMarker;
        public Vector3 TargetPosition { get; set; }
        public float SpeedMetersPerSecond { get; set; }
        public OfficialSignal CurrentSignal { get; set; }
        public bool HoldArms { get; set; }

        public void SetCapsuleFallback(bool useCapsules)
        {
            CapsuleBody.Visible = useCapsules || Rig is null;
            if (Rig is { } rig)
            {
                rig.Visible = !useCapsules;
            }
        }

        public void SetBeltFlagVisible(bool visible)
        {
            if (Rig is { } rig)
            {
                rig.BeltFlagVisible = visible;
            }
        }

        public void SetArmRotationsDegrees(Vector3 leftDeg, Vector3 rightDeg)
        {
            LeftShoulder.RotationDegrees = leftDeg;
            RightShoulder.RotationDegrees = rightDeg;
        }

        public void UpdateRig(Vector3 previousPosition, float previousYaw, double dt, bool snap)
        {
            if (Rig is { } rig && !CapsuleBody.Visible)
            {
                Vector3 velocity = snap ? Vector3.Zero : (Root.Position - previousPosition) / (float)dt;
                float speedChange = snap ? 0f : (SpeedMetersPerSecond - _previousSpeed) / (float)dt;
                float yaw = Root.Rotation.Y;
                float yawRate = snap ? 0f : Mathf.Wrap(yaw - previousYaw, -Mathf.Pi, Mathf.Pi) / (float)dt;
                rig.Update(velocity, yaw, speedChange, yawRate, dt, snap, CurrentSignal != OfficialSignal.None || HoldArms,
                    LeftShoulder.RotationDegrees, RightShoulder.RotationDegrees);
            }

            _previousSpeed = SpeedMetersPerSecond;
        }
    }
}

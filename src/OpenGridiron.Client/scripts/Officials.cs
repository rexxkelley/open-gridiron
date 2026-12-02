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
    Incomplete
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
    private const float MaxMoveSpeedMetersPerSecond = 13.0f;
    private const float RefereeBackfieldDepthMeters = 11.5f;
    private const float RefereeLiveTrailMeters = 10.5f;
    private const float RefereeLateralOffsetMeters = 9.5f;
    private const float RefereeMinCarrierLaneClearance = 6.5f;
    private const float CameraRayMinClearanceMeters = 4.5f;
    private const float SidelineLosOffsetMeters = 0.78f;
    private const float SidelineWingOffsetMeters = 0.85f;
    private const float WingDownfieldMeters = 15.5f;
    private const float ArmLengthMeters = 0.52f;
    private const float ShoulderHeightMeters = 1.42f;

    private static readonly Color BlackCapColor = new("#15181e");
    private static readonly Color WhiteCapColor = new("#f3f5f8");
    private static readonly Color KnickersColor = new("#14171d");
    private static readonly Color SockWhiteColor = new("#edf0f4");
    private static readonly Color SkinColor = new("#d2a17b");
    private static readonly Color FlagGoldColor = new("#ffd426");
    private static readonly Color WhistleSilverColor = new("#cfd6dc");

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

    private static Shader? _stripedShader;

    private readonly FieldDimensions _dimensions;
    private readonly OfficialFigure[] _crew;
    private bool _initialized;
    private long _lastMatchId = -1;
    private ExhibitionPhase _lastPhase = (ExhibitionPhase)(-1);
    private int _refereeSideSign = 1;
    private PlayRuling? _staleRulingRef;
    private double _signalElapsed;
    private double _walkPhase;

    public Officials() : this(FieldDimensions.Reference)
    {
    }

    public Officials(FieldDimensions dimensions)
    {
        ArgumentNullException.ThrowIfNull(dimensions);
        Name = "Officials";
        _dimensions = dimensions;

        ShaderMaterial torsoStripeMat = CreateStripeMaterial(14f);
        ShaderMaterial sleeveStripeMat = CreateStripeMaterial(6f);
        ShaderMaterial capsuleStripeMat = CreateStripeMaterial(12f);

        _crew =
        [
            CreateOfficial(OfficialRole.Referee, whiteCap: true, torsoStripeMat, sleeveStripeMat, capsuleStripeMat),
            CreateOfficial(OfficialRole.DownJudge, whiteCap: false, torsoStripeMat, sleeveStripeMat, capsuleStripeMat),
            CreateOfficial(OfficialRole.LineJudge, whiteCap: false, torsoStripeMat, sleeveStripeMat, capsuleStripeMat),
            CreateOfficial(OfficialRole.SideJudge, whiteCap: false, torsoStripeMat, sleeveStripeMat, capsuleStripeMat),
            CreateOfficial(OfficialRole.Umpire, whiteCap: false, torsoStripeMat, sleeveStripeMat, capsuleStripeMat)
        ];

        foreach (OfficialFigure official in _crew)
        {
            AddChild(official.Root);
        }
    }

    /// <summary>Whether the crew is currently displayed in capsule fallback mode.</summary>
    public bool UseCapsuleFallback { get; private set; }

    /// <summary>Active signal resolved from the latest committed snapshot.</summary>
    public OfficialSignal ActiveSignal { get; private set; } = OfficialSignal.None;

    internal int CrewCount => _crew.Length;

    /// <summary>Toggles between procedural stylized referee meshes and simplified capsule stand-ins.</summary>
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

        foreach (OfficialFigure official in _crew)
        {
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
        }

        _initialized = true;
        _lastPhase = snap.Phase;
    }

    internal Vector3 OfficialPosition(OfficialRole role) => GetOfficial(role).Root.Position;

    internal Vector3 OfficialTargetPosition(OfficialRole role) => GetOfficial(role).TargetPosition;

    internal bool OfficialIsVisible(OfficialRole role) => Visible && GetOfficial(role).Root.Visible;

    internal bool OfficialUsesCapsule(OfficialRole role)
    {
        OfficialFigure figure = GetOfficial(role);
        return figure.CapsuleBody.Visible && !figure.StylizedBody.Visible;
    }

    internal OfficialSignal OfficialCurrentSignal(OfficialRole role) => GetOfficial(role).CurrentSignal;

    internal (Vector3 LeftArmDeg, Vector3 RightArmDeg) OfficialArmRotationsDegrees(OfficialRole role)
    {
        OfficialFigure figure = GetOfficial(role);
        return (figure.LeftShoulder.RotationDegrees, figure.RightShoulder.RotationDegrees);
    }

    internal (Vector3 LeftHandOffsetFromShoulder, Vector3 RightHandOffsetFromShoulder) OfficialHandOffsets(
        OfficialRole role)
    {
        OfficialFigure figure = GetOfficial(role);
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

    private static OfficialFigure CreateOfficial(
        OfficialRole role,
        bool whiteCap,
        ShaderMaterial torsoStripeMat,
        ShaderMaterial sleeveStripeMat,
        ShaderMaterial capsuleStripeMat)
    {
        var root = new Node3D { Name = role.ToString() };

        // 1. Stylized procedural referee figure (striped jersey, cap, knickers, articulated signal arms).
        var stylized = new Node3D { Name = "StylizedBody" };
        root.AddChild(stylized);

        StandardMaterial3D knickersMat = PracticeField.Material(KnickersColor);
        StandardMaterial3D sockMat = PracticeField.Material(SockWhiteColor);
        StandardMaterial3D skinMat = PracticeField.Material(SkinColor);
        StandardMaterial3D capMat = PracticeField.Material(whiteCap ? WhiteCapColor : BlackCapColor);
        StandardMaterial3D trimWhiteMat = PracticeField.Material(SockWhiteColor);
        StandardMaterial3D flagMat = PracticeField.Material(FlagGoldColor);
        StandardMaterial3D whistleMat = new()
        {
            AlbedoColor = WhistleSilverColor,
            Metallic = 0.7f,
            Roughness = 0.25f
        };

        // Torso (black-and-white striped jersey) + pelvis/belt.
        stylized.AddChild(Part(
            "Torso",
            new CylinderMesh
            {
                TopRadius = 0.195f,
                BottomRadius = 0.165f,
                Height = 0.56f,
                RadialSegments = 16,
                Material = torsoStripeMat
            },
            new Vector3(0f, 1.22f, 0f),
            GeometryInstance3D.ShadowCastingSetting.On));

        stylized.AddChild(Part(
            "Pelvis",
            new CylinderMesh
            {
                TopRadius = 0.168f,
                BottomRadius = 0.162f,
                Height = 0.22f,
                RadialSegments = 14,
                Material = knickersMat
            },
            new Vector3(0f, 0.87f, 0f),
            GeometryInstance3D.ShadowCastingSetting.On));

        stylized.AddChild(Part(
            "Belt",
            new CylinderMesh
            {
                TopRadius = 0.172f,
                BottomRadius = 0.172f,
                Height = 0.045f,
                RadialSegments = 14,
                Material = PracticeField.Material(BlackCapColor)
            },
            new Vector3(0f, 0.96f, 0f),
            GeometryInstance3D.ShadowCastingSetting.Off));

        stylized.AddChild(Part(
            "Collar",
            new CylinderMesh
            {
                TopRadius = 0.095f,
                BottomRadius = 0.115f,
                Height = 0.06f,
                RadialSegments = 12,
                Material = PracticeField.Material(BlackCapColor)
            },
            new Vector3(0f, 1.50f, 0f),
            GeometryInstance3D.ShadowCastingSetting.Off));

        // Whistle & yellow penalty flag.
        stylized.AddChild(Part(
            "Whistle",
            new BoxMesh { Size = new Vector3(0.035f, 0.035f, 0.045f), Material = whistleMat },
            new Vector3(0f, 1.34f, 0.18f),
            GeometryInstance3D.ShadowCastingSetting.Off));

        stylized.AddChild(Part(
            "PenaltyFlag",
            new BoxMesh { Size = new Vector3(0.035f, 0.14f, 0.055f), Material = flagMat },
            new Vector3(0.175f, 0.91f, 0.04f),
            GeometryInstance3D.ShadowCastingSetting.Off));

        // Legs: knickers + white side stripes + white socks + black shoes.
        foreach (float xSign in new[] { -1f, 1f })
        {
            string side = xSign > 0f ? "Left" : "Right";
            float legX = xSign * 0.095f;
            stylized.AddChild(Part(
                $"{side}Thigh",
                new CylinderMesh
                {
                    TopRadius = 0.074f,
                    BottomRadius = 0.062f,
                    Height = 0.44f,
                    RadialSegments = 10,
                    Material = knickersMat
                },
                new Vector3(legX, 0.62f, 0f),
                GeometryInstance3D.ShadowCastingSetting.On));

            stylized.AddChild(Part(
                $"{side}LegStripe",
                new BoxMesh { Size = new Vector3(0.018f, 0.38f, 0.028f), Material = trimWhiteMat },
                new Vector3(legX + xSign * 0.065f, 0.62f, 0f),
                GeometryInstance3D.ShadowCastingSetting.Off));

            stylized.AddChild(Part(
                $"{side}Sock",
                new CylinderMesh
                {
                    TopRadius = 0.054f,
                    BottomRadius = 0.044f,
                    Height = 0.34f,
                    RadialSegments = 10,
                    Material = sockMat
                },
                new Vector3(legX, 0.25f, 0f),
                GeometryInstance3D.ShadowCastingSetting.On));

            stylized.AddChild(Part(
                $"{side}Shoe",
                new BoxMesh { Size = new Vector3(0.095f, 0.08f, 0.20f), Material = knickersMat },
                new Vector3(legX, 0.045f, 0.035f),
                GeometryInstance3D.ShadowCastingSetting.Off));
        }

        // Head & cap (white cap for Referee, black cap with white piping for others).
        stylized.AddChild(Part(
            "Head",
            new SphereMesh { Radius = 0.112f, Height = 0.224f, RadialSegments = 14, Rings = 8, Material = skinMat },
            new Vector3(0f, 1.63f, 0f),
            GeometryInstance3D.ShadowCastingSetting.On));

        MeshInstance3D capCrown = Part(
            "CapCrown",
            new SphereMesh { Radius = 0.120f, Height = 0.16f, RadialSegments = 14, Rings = 8, Material = capMat },
            new Vector3(0f, 1.70f, -0.008f),
            GeometryInstance3D.ShadowCastingSetting.On);
        capCrown.Scale = new Vector3(1f, 0.85f, 1.06f);
        stylized.AddChild(capCrown);

        stylized.AddChild(Part(
            "CapVisor",
            new BoxMesh { Size = new Vector3(0.15f, 0.025f, 0.12f), Material = capMat },
            new Vector3(0f, 1.69f, 0.115f),
            GeometryInstance3D.ShadowCastingSetting.Off));

        if (!whiteCap)
        {
            stylized.AddChild(Part(
                "CapPiping",
                new BoxMesh { Size = new Vector3(0.145f, 0.015f, 0.02f), Material = trimWhiteMat },
                new Vector3(0f, 1.705f, 0.105f),
                GeometryInstance3D.ShadowCastingSetting.Off));
        }

        // Articulated arms for signals.
        (Node3D leftShoulder, Node3D leftHandMarker) = BuildArticulatedArm(
            "LeftShoulderPivot", new Vector3(0.245f, ShoulderHeightMeters, 0f), sleeveStripeMat, skinMat, trimWhiteMat);
        (Node3D rightShoulder, Node3D rightHandMarker) = BuildArticulatedArm(
            "RightShoulderPivot", new Vector3(-0.245f, ShoulderHeightMeters, 0f), sleeveStripeMat, skinMat, trimWhiteMat);
        stylized.AddChild(leftShoulder);
        stylized.AddChild(rightShoulder);

        // 2. Capsule fallback stand-in (hidden by default; preserves striped identity, cap color & signal arms).
        var capsule = new Node3D { Name = "CapsuleBody", Visible = false };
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

        (Node3D capLeftArm, _) = BuildCapsuleArm(
            "CapsuleLeftArm", new Vector3(0.245f, ShoulderHeightMeters, 0f), capsuleStripeMat);
        (Node3D capRightArm, _) = BuildCapsuleArm(
            "CapsuleRightArm", new Vector3(-0.245f, ShoulderHeightMeters, 0f), capsuleStripeMat);
        capsule.AddChild(capLeftArm);
        capsule.AddChild(capRightArm);

        return new OfficialFigure(
            role,
            root,
            stylized,
            capsule,
            leftShoulder,
            rightShoulder,
            leftHandMarker,
            rightHandMarker,
            capLeftArm,
            capRightArm);
    }

    private static (Node3D ShoulderPivot, Node3D HandMarker) BuildArticulatedArm(
        string name,
        Vector3 pivotPos,
        ShaderMaterial sleeveStripeMat,
        StandardMaterial3D skinMat,
        StandardMaterial3D cuffMat)
    {
        var pivot = new Node3D { Name = name, Position = pivotPos };
        pivot.AddChild(Part(
            "ShoulderCap",
            new SphereMesh { Radius = 0.068f, Height = 0.136f, RadialSegments = 10, Rings = 6, Material = sleeveStripeMat },
            Vector3.Zero,
            GeometryInstance3D.ShadowCastingSetting.On));
        pivot.AddChild(Part(
            "UpperSleeve",
            new CylinderMesh { TopRadius = 0.056f, BottomRadius = 0.048f, Height = 0.22f, RadialSegments = 10, Material = sleeveStripeMat },
            new Vector3(0f, -0.11f, 0f),
            GeometryInstance3D.ShadowCastingSetting.On));
        pivot.AddChild(Part(
            "Forearm",
            new CylinderMesh { TopRadius = 0.044f, BottomRadius = 0.036f, Height = 0.24f, RadialSegments = 10, Material = skinMat },
            new Vector3(0f, -0.34f, 0f),
            GeometryInstance3D.ShadowCastingSetting.On));
        pivot.AddChild(Part(
            "Cuff",
            new CylinderMesh { TopRadius = 0.040f, BottomRadius = 0.040f, Height = 0.045f, RadialSegments = 10, Material = cuffMat },
            new Vector3(0f, -0.45f, 0f),
            GeometryInstance3D.ShadowCastingSetting.Off));
        pivot.AddChild(Part(
            "Hand",
            new SphereMesh { Radius = 0.046f, Height = 0.092f, RadialSegments = 8, Rings = 6, Material = skinMat },
            new Vector3(0f, -ArmLengthMeters, 0f),
            GeometryInstance3D.ShadowCastingSetting.Off));

        var handMarker = new Node3D { Name = "HandMarker", Position = new Vector3(0f, -ArmLengthMeters, 0f) };
        pivot.AddChild(handMarker);
        return (pivot, handMarker);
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
        Node3D stylizedBody,
        Node3D capsuleBody,
        Node3D leftShoulder,
        Node3D rightShoulder,
        Node3D leftHandMarker,
        Node3D rightHandMarker,
        Node3D capsuleLeftArm,
        Node3D capsuleRightArm)
    {
        public OfficialRole Role { get; } = role;
        public Node3D Root { get; } = root;
        public Node3D StylizedBody { get; } = stylizedBody;
        public Node3D CapsuleBody { get; } = capsuleBody;
        public Node3D LeftShoulder { get; } = leftShoulder;
        public Node3D RightShoulder { get; } = rightShoulder;
        public Node3D LeftHandMarker { get; } = leftHandMarker;
        public Node3D RightHandMarker { get; } = rightHandMarker;
        public Node3D CapsuleLeftArm { get; } = capsuleLeftArm;
        public Node3D CapsuleRightArm { get; } = capsuleRightArm;
        public Vector3 TargetPosition { get; set; }
        public float SpeedMetersPerSecond { get; set; }
        public OfficialSignal CurrentSignal { get; set; }

        public void SetCapsuleFallback(bool useCapsules)
        {
            StylizedBody.Visible = !useCapsules;
            CapsuleBody.Visible = useCapsules;
        }

        public void SetArmRotationsDegrees(Vector3 leftDeg, Vector3 rightDeg)
        {
            LeftShoulder.RotationDegrees = leftDeg;
            RightShoulder.RotationDegrees = rightDeg;
            CapsuleLeftArm.RotationDegrees = leftDeg;
            CapsuleRightArm.RotationDegrees = rightDeg;
        }
    }
}

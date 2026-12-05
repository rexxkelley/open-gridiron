// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>Current play facts and camera tuning for <see cref="PlayCameraRig"/>. Positions use Godot axes.</summary>
internal readonly record struct PlayCameraContext(
    bool IsPreSnap,
    bool PlayingDefense,
    PlayerId ControlledPlayer,
    PlayerId? BallOwner,
    BallPhase BallPhase,
    Vector3 BallPosition,
    Vector3? PassTargetPosition,
    float PreSnapDistance,
    float PreSnapPitch,
    float SmoothingHz,
    bool ShakeEnabled,
    float ShakeIntensity,
    float LineOfScrimmageX = 0f,
    int AttackSign = 1,
    bool IsDeadBall = false,
    bool InspectingPlayArt = false,
    PassOutcome PassOutcome = PassOutcome.None,
    Vector3? PassLandingPosition = null,
    float PlayArtPullbackDistance = 7.5f,
    float PlayArtPullbackPitch = 8.5f,
    bool BallOwnerIsDefense = false);

/// <summary>Solved perspective camera pose produced by <see cref="PlayCameraRig"/>.</summary>
internal readonly record struct PlayCameraPose(
    Vector3 Position,
    Vector3 LookTarget,
    Basis UnshakenBasis,
    float FovDegrees,
    float PullbackBlend,
    bool PassTrackingActive,
    int EffectiveDirectionSign = 1,
    bool TurnoverSwingActive = false,
    float TurnoverSwingProgress = 0f);

/// <summary>
/// Pure-math behind-offense gameplay camera rig supporting low readable offense/defense framing,
/// smooth play-art inspection pullback with release/snap ease-in, damped pass-flight tracking
/// through the catch window and dead-ball resolution without premature snap-back to the quarterback,
/// and smooth open-field orbital reorientation behind the new return direction on committed live turnovers.
/// Presentation-only: consumes immutable snapshots/positions and never mutates simulation state.
/// </summary>
internal sealed class PlayCameraRig
{
    internal const float StandardPreSnapFovDegrees = 58f;
    internal const float PlayArtPullbackFovDegrees = 61f;
    // GF-13: live play tightens through FOV (56 -> 48 deg, ~19% taller players) rather than distance, so the
    // settled camera keeps its >=10 m stand-off behind the carrier.
    internal const float LiveFollowFovDegrees = 48f;

    // GF-13: pre-snap starts 15% closer and lets outside receivers sit nearer the frame edge; formation framing
    // still backs the camera out for wide sets.
    internal const float PreSnapDistanceScale = 0.85f;
    internal const float OffensePreSnapHorizontalMargin = 0.88f;
    internal const float PassFlightFovDegrees = 57f;
    internal const float TurnoverConfirmDelaySeconds = 0.08f;
    internal const float TurnoverSwingArcSeconds = 0.72f;
    internal const float TurnoverSwingTotalSeconds = TurnoverConfirmDelaySeconds + TurnoverSwingArcSeconds;

    private const float PullbackEaseHz = 7.5f;
    private const float PassFocusMaxHz = 5.0f;
    private const float PassOffsetMaxHz = 4.2f;
    private const float DeadBallYawDampHz = 16.0f;
    private const float PassNearbyRadiusMeters = 8.5f;
    private const float PassLateralLimitMeters = 21.5f;
    private const float MaxPreSnapDistanceMeters = 30.0f;
    private const float MaxPullbackDistanceMeters = 38.0f;
    private const float MaxDefenseLiveDistanceMeters = 27.0f;
    private const float MaxPassDistanceMeters = 29.5f;

    private Vector3 _aimPoint;
    private Vector3 _offset;
    private float _distance = GameplayFeelConfig.Default.PreSnapDistanceMeters;
    private float _pitch = GameplayFeelConfig.Default.PreSnapPitchDegrees;
    private float _fov = StandardPreSnapFovDegrees;
    private float _pullbackBlend;
    private bool _passTrackingActive;
    private Vector3 _passCatchAnchor;
    private Vector3 _lastLiveAimPoint;
    private bool _hasLiveAimPoint;
    private int _effectiveDirectionSign = 1;
    private bool _committedDefensePossession;
    private int _turnoverTransitionCount;
    private bool _turnoverSwingActive;
    private float _turnoverSwingElapsed;
    private float _swingStartYaw;
    private float _swingTargetYaw;
    private float _orbitYaw;
    private float _orbitYawVelocity;
    private Basis _preSwingBasis = Basis.Identity;
    private CameraInputFrame _currentInputFrame = new(Basis.Identity, Basis.Identity, Basis.Identity, false, 0f);
    private bool _initialized;

    public bool PassTrackingActive => _passTrackingActive;
    public float PullbackBlend => _pullbackBlend;
    public Vector3 PassCatchAnchor => _passCatchAnchor;
    public int EffectiveDirectionSign => _effectiveDirectionSign;
    public bool TurnoverSwingActive => _turnoverSwingActive;
    public float TurnoverSwingProgress => _turnoverSwingActive ? SwingArcProgress() : 0f;
    public int TurnoverTransitionCount => _turnoverTransitionCount;
    public CameraInputFrame CurrentInputFrame => _currentInputFrame;

    public void Reset()
    {
        _pullbackBlend = 0f;
        _passTrackingActive = false;
        _passCatchAnchor = Vector3.Zero;
        _lastLiveAimPoint = Vector3.Zero;
        _hasLiveAimPoint = false;
        _effectiveDirectionSign = 1;
        _committedDefensePossession = false;
        _turnoverTransitionCount = 0;
        _turnoverSwingActive = false;
        _turnoverSwingElapsed = 0f;
        _swingStartYaw = 0f;
        _swingTargetYaw = 0f;
        _orbitYaw = 0f;
        _orbitYawVelocity = 0f;
        _preSwingBasis = Basis.Identity;
        _currentInputFrame = new CameraInputFrame(Basis.Identity, Basis.Identity, Basis.Identity, false, 0f);
        _initialized = false;
    }

    /// <summary>
    /// Advances the behind-offense gameplay camera by <paramref name="elapsedSeconds"/> and returns the
    /// solved unshaken camera pose.
    /// </summary>
    public PlayCameraPose Step(
        in PlayCameraContext context,
        Vector3 controlledFocus,
        Vector3? ballOwnerFocus,
        ReadOnlySpan<Vector3> formationSubjects,
        ReadOnlySpan<Vector3> allSubjects,
        float followDistanceMeters,
        float followPitchDegrees,
        float aspect,
        float elapsedSeconds,
        bool snap,
        bool paused)
    {
        int playAttackSign = context.AttackSign < 0 ? -1 : 1;
        float clampedAspect = float.IsFinite(aspect) && aspect > 0.25f ? aspect : 16f / 9f;
        float dt = float.IsFinite(elapsedSeconds) && elapsedSeconds > 0f ? MathF.Min(elapsedSeconds, 0.1f) : 0f;
        float baseFollowDist = ClampSetting(followDistanceMeters, GameplayFeelConfig.Default.FollowDistanceMeters, 6f, 25f);
        float baseFollowPitch = ClampSetting(followPitchDegrees, GameplayFeelConfig.Default.FollowPitchDegrees, 18f, 75f);
        float smoothingHz = ClampSetting(context.SmoothingHz, GameplayFeelConfig.Default.CameraSmoothingHz, 1f, 30f);

        // Play-art inspection is strictly a pre-snap state; releasing or snapping eases pullback back to 0.
        float targetPullback = context.IsPreSnap && context.InspectingPlayArt ? 1f : 0f;
        if (snap)
        {
            _pullbackBlend = targetPullback;
        }
        else if (!paused && dt > 0f)
        {
            float pullbackAlpha = 1f - MathF.Exp(-PullbackEaseHz * dt);
            _pullbackBlend = Mathf.Lerp(_pullbackBlend, targetPullback, pullbackAlpha);
            if (MathF.Abs(_pullbackBlend - targetPullback) < 0.0005f)
            {
                _pullbackBlend = targetPullback;
            }
        }

        UpdateTurnoverOrientation(context, ballOwnerFocus, playAttackSign, dt, snap, paused);

        int viewSign = _effectiveDirectionSign;
        float swingArc = _turnoverSwingActive ? SwingArcProgress() : 1f;
        Vector3 orbitForward = new(MathF.Cos(_orbitYaw), 0f, MathF.Sin(_orbitYaw));

        Vector3 desiredAim;
        float desiredDistance;
        float desiredPitch;
        float desiredFov;
        float aimHz = smoothingHz;
        float offsetHz = smoothingHz;

        if (context.IsPreSnap)
        {
            SolvePreSnap(
                context,
                controlledFocus,
                formationSubjects,
                allSubjects,
                clampedAspect,
                playAttackSign,
                out desiredAim,
                out desiredDistance,
                out desiredPitch,
                out desiredFov);
        }
        else if (ShouldTrackPassWindow(context))
        {
            SolvePassTracking(
                context,
                ballOwnerFocus,
                allSubjects,
                baseFollowDist,
                baseFollowPitch,
                clampedAspect,
                viewSign,
                dt,
                paused,
                out desiredAim,
                out desiredDistance,
                out desiredPitch,
                out desiredFov);
            aimHz = MathF.Min(smoothingHz, PassFocusMaxHz);
            offsetHz = MathF.Min(smoothingHz, PassOffsetMaxHz);
        }
        else if (context.IsDeadBall && !context.BallOwner.HasValue)
        {
            // Non-pass dead ball without an owner (e.g. out-of-bounds fumble): hold the live resolution spot.
            desiredAim = _hasLiveAimPoint ? _lastLiveAimPoint : ClampBallGroundPoint(context.BallPosition);
            desiredDistance = baseFollowDist + 1.5f;
            desiredPitch = MathF.Min(baseFollowPitch + 1.5f, 34f);
            desiredFov = LiveFollowFovDegrees;
            aimHz = MathF.Min(smoothingHz, PassFocusMaxHz);
            offsetHz = MathF.Min(smoothingHz, PassOffsetMaxHz);
        }
        else
        {
            // Live carrier / pocket / defensive pursuit (clears pass latch once live possession is active).
            if (context.BallOwner.HasValue && !context.IsDeadBall)
            {
                _passTrackingActive = false;
            }

            SolveLiveFollow(
                context,
                controlledFocus,
                ballOwnerFocus,
                baseFollowDist,
                baseFollowPitch,
                clampedAspect,
                viewSign,
                orbitForward,
                _committedDefensePossession,
                _turnoverSwingActive,
                swingArc,
                out desiredAim,
                out desiredDistance,
                out desiredPitch,
                out desiredFov);
            _lastLiveAimPoint = desiredAim;
            _hasLiveAimPoint = true;
        }

        (desiredDistance, desiredPitch) = ClearEndLine(desiredAim, desiredDistance, desiredPitch, _orbitYaw);

        if (!_initialized || snap)
        {
            _aimPoint = desiredAim;
            _distance = desiredDistance;
            _pitch = desiredPitch;
            _offset = OffsetForYaw(_distance, _pitch, _orbitYaw);
            _fov = desiredFov;
            _initialized = true;
        }
        else if (!paused && dt > 0f)
        {
            float aimAlpha = 1f - MathF.Exp(-aimHz * dt);
            float offsetAlpha = 1f - MathF.Exp(-offsetHz * dt);
            _aimPoint = _aimPoint.Lerp(desiredAim, aimAlpha);
            _distance = Mathf.Lerp(_distance, desiredDistance, offsetAlpha);
            _pitch = Mathf.Lerp(_pitch, desiredPitch, offsetAlpha);
            _offset = OffsetForYaw(_distance, _pitch, _orbitYaw);
            _fov = Mathf.Lerp(_fov, desiredFov, offsetAlpha);
        }

        Vector3 position = _aimPoint + _offset;
        Basis basis = LookingAtSafe(position, _aimPoint);
        float exposedSwingProgress = _turnoverSwingActive ? SwingArcProgress() : 0f;
        Vector3 settledOffset = OffsetForYaw(_distance, _pitch, YawForSign(_effectiveDirectionSign));
        Basis settledBasis = _turnoverSwingActive ? LookingAtSafe(_aimPoint + settledOffset, _aimPoint) : basis;
        _currentInputFrame = new CameraInputFrame(
            LiveBasis: basis,
            PreSwingBasis: _turnoverSwingActive ? _preSwingBasis : basis,
            SettledBasis: settledBasis,
            SwingActive: _turnoverSwingActive,
            SwingProgress: exposedSwingProgress);

        return new PlayCameraPose(
            position,
            _aimPoint,
            basis,
            _fov,
            _pullbackBlend,
            _passTrackingActive,
            _effectiveDirectionSign,
            _turnoverSwingActive,
            exposedSwingProgress);
    }

    /// <summary>
    /// Computes the exact perspective distance from <paramref name="aimPoint"/> along the behind-offense
    /// pitch ray required to keep <paramref name="subject"/> within the given normalized viewport margins.
    /// </summary>
    public static float FramingDistance(
        Vector3 aimPoint,
        Vector3 subject,
        float pitchDegrees,
        float fovDegrees,
        float aspect,
        int attackSign = 1,
        float horizontalMargin = 0.92f,
        float verticalMargin = 0.86f)
    {
        int sign = attackSign < 0 ? -1 : 1;
        float pitch = Mathf.DegToRad(Mathf.Clamp(pitchDegrees, 10f, 80f));
        float sine = Mathf.Sin(pitch);
        float cosine = Mathf.Cos(pitch);
        float halfTan = Mathf.Tan(Mathf.DegToRad(Mathf.Clamp(fovDegrees, 20f, 100f) * 0.5f));
        float verticalSlope = MathF.Max(0.05f, halfTan * MathF.Max(0.1f, verticalMargin));
        float horizontalSlope = MathF.Max(0.05f, halfTan * MathF.Max(0.25f, aspect) * MathF.Max(0.1f, horizontalMargin));

        Vector3 delta = subject - aimPoint;
        float along = delta.X * sign;
        float depthFromAim = along * cosine - delta.Y * sine;
        float vertical = along * sine + delta.Y * cosine;
        float lateral = MathF.Abs(delta.Z);

        float neededDepth = MathF.Max(MathF.Abs(vertical) / verticalSlope, lateral / horizontalSlope);
        neededDepth = MathF.Max(neededDepth, 2.5f);
        return neededDepth - depthFromAim;
    }

    /// <summary>Projects a world point into camera NDC <c>[-1, 1]</c> and forward depth for verification tests.</summary>
    public static bool TryProjectToNdc(
        in PlayCameraPose pose,
        Vector3 worldPoint,
        float aspect,
        out Vector2 ndc,
        out float depth)
    {
        Vector3 delta = worldPoint - pose.Position;
        Vector3 forward = -pose.UnshakenBasis.Z;
        Vector3 right = pose.UnshakenBasis.X;
        Vector3 up = pose.UnshakenBasis.Y;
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

    private void SolvePreSnap(
        in PlayCameraContext context,
        Vector3 controlledFocus,
        ReadOnlySpan<Vector3> formationSubjects,
        ReadOnlySpan<Vector3> allSubjects,
        float aspect,
        int sign,
        out Vector3 aimPoint,
        out float distance,
        out float pitch,
        out float fov)
    {
        float baseDistance = ClampSetting(context.PreSnapDistance, GameplayFeelConfig.Default.PreSnapDistanceMeters, 10f, 30f) * PreSnapDistanceScale;
        float basePitch = ClampSetting(context.PreSnapPitch, GameplayFeelConfig.Default.PreSnapPitchDegrees, 18f, 75f);
        float pullbackDistDelta = ClampSetting(context.PlayArtPullbackDistance, GameplayFeelConfig.Default.PlayArtPullbackDistanceMeters, 0f, 18f);
        float pullbackPitchDelta = ClampSetting(context.PlayArtPullbackPitch, GameplayFeelConfig.Default.PlayArtPullbackPitchDegrees, 0f, 25f);

        float ease = SmoothStep01(_pullbackBlend);
        float lateralBias = context.PlayingDefense
            ? Mathf.Clamp(controlledFocus.Z * 0.14f, -2.4f, 2.4f) * (1f - ease)
            : 0f;

        Vector3 standardAim = new(context.LineOfScrimmageX + 3.2f * sign, 0.75f, lateralBias);
        Vector3 pullbackAim = new(context.LineOfScrimmageX + 6.0f * sign, 0.75f, 0f);
        aimPoint = standardAim.Lerp(pullbackAim, ease);

        float standardPitch = basePitch;
        float pullbackPitch = MathF.Min(basePitch + pullbackPitchDelta, 50f);
        pitch = Mathf.Lerp(standardPitch, pullbackPitch, ease);
        fov = Mathf.Lerp(StandardPreSnapFovDegrees, PlayArtPullbackFovDegrees, ease);

        // Standard behind-offense framing fits the line, user, and outside receivers without turning players into ants.
        float standardDistance = baseDistance;
        for (int i = 0; i < formationSubjects.Length; i++)
        {
            standardDistance = MathF.Max(standardDistance,
                FramingDistance(standardAim, formationSubjects[i], standardPitch, StandardPreSnapFovDegrees, aspect, sign,
                    horizontalMargin: context.PlayingDefense ? 0.92f : OffensePreSnapHorizontalMargin, verticalMargin: 0.86f));
        }

        if (context.PlayingDefense)
        {
            standardDistance = MathF.Max(standardDistance,
                FramingDistance(standardAim, controlledFocus, standardPitch, StandardPreSnapFovDegrees, aspect, sign,
                    horizontalMargin: 0.90f, verticalMargin: 0.84f));
        }

        standardDistance = MathF.Min(standardDistance, MaxPreSnapDistanceMeters);

        // Play-art pullback eases out to show all 22 players, wide alignments, and deep route stems cleanly.
        float pullbackDistance = standardDistance + pullbackDistDelta;
        if (ease > 0.001f)
        {
            ReadOnlySpan<Vector3> subjects = allSubjects.Length > 0 ? allSubjects : formationSubjects;
            for (int i = 0; i < subjects.Length; i++)
            {
                pullbackDistance = MathF.Max(pullbackDistance,
                    FramingDistance(pullbackAim, subjects[i], pullbackPitch, PlayArtPullbackFovDegrees, aspect, sign,
                        horizontalMargin: 0.86f, verticalMargin: 0.84f));
            }

            // Include downfield route-inspection room beyond the line of scrimmage.
            Vector3 deepLandmark = new(context.LineOfScrimmageX + 16f * sign, 0.5f, 0f);
            pullbackDistance = MathF.Max(pullbackDistance,
                FramingDistance(pullbackAim, deepLandmark, pullbackPitch, PlayArtPullbackFovDegrees, aspect, sign,
                    horizontalMargin: 0.86f, verticalMargin: 0.82f));
            pullbackDistance = MathF.Min(pullbackDistance, MaxPullbackDistanceMeters);
        }

        distance = Mathf.Lerp(standardDistance, pullbackDistance, ease);
    }

    private bool ShouldTrackPassWindow(in PlayCameraContext context)
    {
        if (context.BallPhase == BallPhase.InFlight)
        {
            return true;
        }

        if (!_passTrackingActive)
        {
            return false;
        }

        // Stay on the catch/resolution window through loose deflections, incompletions, OOB, drops, or immediate dead-ball catches.
        if (!context.BallOwner.HasValue || context.IsDeadBall ||
            context.BallPhase is BallPhase.Dead or BallPhase.Grounded or BallPhase.Loose ||
            context.PassOutcome is PassOutcome.Incomplete or PassOutcome.Dropped or PassOutcome.OutOfBounds)
        {
            return true;
        }

        return false;
    }

    private void SolvePassTracking(
        in PlayCameraContext context,
        Vector3? ballOwnerFocus,
        ReadOnlySpan<Vector3> allSubjects,
        float baseFollowDist,
        float baseFollowPitch,
        float aspect,
        int sign,
        float dt,
        bool paused,
        out Vector3 aimPoint,
        out float distance,
        out float pitch,
        out float fov)
    {
        bool enteringPass = !_passTrackingActive;
        _passTrackingActive = true;

        Vector3 ballPoint = ClampBallGroundPoint(context.BallPosition);
        Vector3 catchPoint = ResolveCatchPoint(context, ballOwnerFocus, ballPoint);

        if (enteringPass)
        {
            _passCatchAnchor = catchPoint;
        }
        else if (context.BallPhase == BallPhase.InFlight)
        {
            // Keep anchor smoothly tracking the authoritative predicted landing / target catch window during flight.
            float anchorAlpha = !paused && dt > 0f ? 1f - MathF.Exp(-8f * dt) : 1f;
            _passCatchAnchor = _passCatchAnchor.Lerp(catchPoint, anchorAlpha);
        }
        else if (context.BallPhase == BallPhase.Loose)
        {
            // Deflected/tipped ball still bouncing: gently follow the loose ball while keeping the area steady.
            float looseAlpha = !paused && dt > 0f ? 1f - MathF.Exp(-5f * dt) : 1f;
            _passCatchAnchor = _passCatchAnchor.Lerp(ballPoint, looseAlpha);
        }
        else if (ballOwnerFocus is { } caughtFocus && context.IsDeadBall)
        {
            // Touchdown / OOB / downed catch: stay locked on the catcher at the catch spot.
            float settleAlpha = !paused && dt > 0f ? 1f - MathF.Exp(-6f * dt) : 1f;
            _passCatchAnchor = _passCatchAnchor.Lerp(caughtFocus, settleAlpha);
        }
        // Otherwise (Incomplete / Dropped / Grounded / Dead with no owner):
        // HOLD _passCatchAnchor right at the catch/landing point — NEVER snap back to the QB!

        Vector3 targetAim;
        if (context.BallPhase == BallPhase.InFlight)
        {
            // Blend ball and catch window so shallow, deep, and sideline throws stay centered through arrival.
            Vector3 clampedBall = new(context.BallPosition.X, MathF.Min(MathF.Max(context.BallPosition.Y, 0.6f), 3.0f), context.BallPosition.Z);
            targetAim = clampedBall.Lerp(_passCatchAnchor, 0.55f);
            targetAim.X += 1.6f * sign;
        }
        else
        {
            targetAim = _passCatchAnchor;
            targetAim.X += 0.8f * sign;
        }

        targetAim.Y = Mathf.Clamp(targetAim.Y, 0.7f, 2.2f);
        targetAim.Z = Mathf.Clamp(targetAim.Z, -PassLateralLimitMeters, PassLateralLimitMeters);

        aimPoint = targetAim;
        fov = PassFlightFovDegrees;

        float throwSpan = context.BallPosition.DistanceTo(_passCatchAnchor);
        pitch = Mathf.Clamp(baseFollowPitch + 2.0f + Mathf.Clamp(throwSpan * 0.08f, 0f, 3.0f), 22f, 34f);
        distance = baseFollowDist + 2.0f;

        // Frame the ball (when airborne/loose), the catch point, and nearby receivers/defenders.
        if (context.BallPhase is BallPhase.InFlight or BallPhase.Loose)
        {
            distance = MathF.Max(distance,
                FramingDistance(aimPoint, context.BallPosition, pitch, fov, aspect, sign,
                    horizontalMargin: 0.82f, verticalMargin: 0.80f));
        }

        distance = MathF.Max(distance,
            FramingDistance(aimPoint, _passCatchAnchor, pitch, fov, aspect, sign,
                horizontalMargin: 0.82f, verticalMargin: 0.80f));

        float nearbyRadiusSq = PassNearbyRadiusMeters * PassNearbyRadiusMeters;
        for (int i = 0; i < allSubjects.Length; i++)
        {
            Vector3 subject = allSubjects[i];
            float dx = subject.X - _passCatchAnchor.X;
            float dz = subject.Z - _passCatchAnchor.Z;
            if (dx * dx + dz * dz <= nearbyRadiusSq)
            {
                distance = MathF.Max(distance,
                    FramingDistance(aimPoint, subject, pitch, fov, aspect, sign,
                        horizontalMargin: 0.84f, verticalMargin: 0.82f));
            }
        }

        distance = MathF.Min(distance, MaxPassDistanceMeters);
        _lastLiveAimPoint = aimPoint;
        _hasLiveAimPoint = true;
    }

    private void UpdateTurnoverOrientation(
        in PlayCameraContext context,
        Vector3? ballOwnerFocus,
        int playAttackSign,
        float dt,
        bool snap,
        bool paused)
    {
        if (context.IsPreSnap)
        {
            _passTrackingActive = false;
            _hasLiveAimPoint = false;
            _committedDefensePossession = false;
            _effectiveDirectionSign = playAttackSign;
            _turnoverTransitionCount = 0;
            _turnoverSwingActive = false;
            _turnoverSwingElapsed = 0f;
            _orbitYaw = YawForSign(playAttackSign);
            _swingStartYaw = _orbitYaw;
            _swingTargetYaw = _orbitYaw;
            _orbitYawVelocity = 0f;
            return;
        }

        if (!_initialized || snap)
        {
            bool initialDefense = context.BallOwner.HasValue &&
                context.BallPhase is BallPhase.Possessed or BallPhase.Preparing &&
                context.BallOwnerIsDefense;
            _committedDefensePossession = initialDefense;
            _effectiveDirectionSign = initialDefense ? -playAttackSign : playAttackSign;
            _turnoverSwingActive = false;
            _turnoverSwingElapsed = 0f;
            _orbitYaw = YawForSign(_effectiveDirectionSign);
            _swingStartYaw = _orbitYaw;
            _swingTargetYaw = _orbitYaw;
            _orbitYawVelocity = 0f;
            return;
        }

        bool livePossessed = !context.IsDeadBall &&
            context.BallOwner.HasValue &&
            context.BallPhase is BallPhase.Possessed or BallPhase.Preparing;

        if (livePossessed && context.BallOwnerIsDefense != _committedDefensePossession)
        {
            _committedDefensePossession = context.BallOwnerIsDefense;
            int newSign = _committedDefensePossession ? -playAttackSign : playAttackSign;
            _effectiveDirectionSign = newSign;
            _turnoverTransitionCount++;
            _passTrackingActive = false;
            _preSwingBasis = LookingAtSafe(_aimPoint + _offset, _aimPoint);
            float normalizedCurrent = NormalizeAngle(_orbitYaw);
            Vector3 pivotFocus = ballOwnerFocus ?? ClampBallGroundPoint(context.BallPosition);
            _swingStartYaw = normalizedCurrent;
            _swingTargetYaw = ChooseOpenFieldTargetYaw(normalizedCurrent, newSign, pivotFocus.Z);
            _orbitYaw = normalizedCurrent;
            _turnoverSwingElapsed = 0f;
            _turnoverSwingActive = true;
            _orbitYawVelocity = 0f;
        }

        if (paused || dt <= 0f)
        {
            return;
        }

        if (context.IsDeadBall)
        {
            // Immediate tackle or whistle during a swing: stop advancing and damp any residual yaw smoothly
            // so the camera never whips 180 degrees or snaps back after the play is dead.
            if (_turnoverSwingActive)
            {
                _turnoverSwingActive = false;
            }

            if (MathF.Abs(_orbitYawVelocity) > 0.001f)
            {
                _orbitYaw = NormalizeAngle(_orbitYaw + _orbitYawVelocity * dt);
                _orbitYawVelocity *= MathF.Exp(-DeadBallYawDampHz * dt);
                if (MathF.Abs(_orbitYawVelocity) < 0.005f)
                {
                    _orbitYawVelocity = 0f;
                }
            }

            return;
        }

        if (_turnoverSwingActive)
        {
            _turnoverSwingElapsed += dt;
            float arcT = SwingArcProgress();
            float eased = SmootherStep01(arcT);
            float previousYaw = _orbitYaw;
            float nextYaw = Mathf.Lerp(_swingStartYaw, _swingTargetYaw, eased);
            _orbitYawVelocity = dt > 0.0001f ? (nextYaw - previousYaw) / dt : 0f;
            _orbitYaw = nextYaw;
            if (arcT >= 1f)
            {
                _orbitYaw = NormalizeAngle(_swingTargetYaw);
                _orbitYawVelocity = 0f;
                _turnoverSwingActive = false;
            }
        }
        else
        {
            _orbitYaw = YawForSign(_effectiveDirectionSign);
            _orbitYawVelocity = 0f;
        }
    }

    private float SwingArcProgress() =>
        Mathf.Clamp((_turnoverSwingElapsed - TurnoverConfirmDelaySeconds) / TurnoverSwingArcSeconds, 0f, 1f);

    private static void SolveLiveFollow(
        in PlayCameraContext context,
        Vector3 controlledFocus,
        Vector3? ballOwnerFocus,
        float baseFollowDist,
        float baseFollowPitch,
        float aspect,
        int sign,
        Vector3 orbitForward,
        bool committedDefensePossession,
        bool turnoverSwingActive,
        float swingArcProgress,
        out Vector3 aimPoint,
        out float distance,
        out float pitch,
        out float fov)
    {
        fov = LiveFollowFovDegrees;

        if (context.PlayingDefense && !committedDefensePossession)
        {
            Vector3 ballFocus = ballOwnerFocus ?? ClampBallGroundPoint(context.BallPosition);
            float separation = controlledFocus.DistanceTo(ballFocus);
            // Weight more heavily toward a downfield ball carrier if the user defender is far behind the play.
            float ballWeight = Mathf.Lerp(0.50f, 0.75f, Mathf.Clamp((separation - 8f) / 16f, 0f, 1f));
            Vector3 midpoint = controlledFocus.Lerp(ballFocus, ballWeight);
            aimPoint = midpoint + orbitForward * 2.2f + new Vector3(0f, 0.1f, 0f);
            pitch = Mathf.Clamp(baseFollowPitch + 1.5f, 20f, 42f);
            distance = baseFollowDist + Mathf.Clamp(separation * 0.35f, 0f, 5.0f);
            distance = MathF.Max(distance,
                FramingDistance(aimPoint, controlledFocus, pitch, fov, aspect, sign,
                    horizontalMargin: 0.86f, verticalMargin: 0.84f));
            distance = MathF.Max(distance,
                FramingDistance(aimPoint, ballFocus, pitch, fov, aspect, sign,
                    horizontalMargin: 0.86f, verticalMargin: 0.84f));
            distance = MathF.Min(distance, MaxDefenseLiveDistanceMeters);
            return;
        }

        Vector3 carrierFocus = ballOwnerFocus ??
            (context.BallPhase == BallPhase.Loose ? ClampBallGroundPoint(context.BallPosition) : controlledFocus);
        bool inPocket = !committedDefensePossession && context.BallOwner is { Value: 1 } &&
            (carrierFocus.X - context.LineOfScrimmageX) * sign < 0.25f;
        float lookAheadMeters = inPocket ? 5.6f : 4.4f;
        if (turnoverSwingActive)
        {
            // Keep the new returner centered during the mid-arc orbital swing, then smoothly extend downfield look-ahead.
            float lookAheadScale = Mathf.Lerp(0.25f, 1.0f, MathF.Abs(MathF.Cos(swingArcProgress * MathF.PI)));
            lookAheadMeters *= lookAheadScale;
        }

        aimPoint = carrierFocus + orbitForward * lookAheadMeters + new Vector3(0f, 0.2f, 0f);
        pitch = inPocket ? baseFollowPitch + 0.5f : baseFollowPitch;
        distance = inPocket ? baseFollowDist + 2.8f : baseFollowDist;
    }

    private static Vector3 ResolveCatchPoint(in PlayCameraContext context, Vector3? ballOwnerFocus, Vector3 fallbackBall)
    {
        if (ballOwnerFocus is { } ownerFocus && context.BallPhase != BallPhase.InFlight)
        {
            return ownerFocus;
        }

        if (context.PassLandingPosition is { } landing && IsFinite(landing))
        {
            Vector3 landed = new(landing.X, 1.1f, landing.Z);
            return context.PassTargetPosition is { } target && IsFinite(target)
                ? landed.Lerp(new Vector3(target.X, 1.1f, target.Z), 0.30f)
                : landed;
        }

        if (context.PassTargetPosition is { } passTarget && IsFinite(passTarget))
        {
            return new Vector3(passTarget.X, 1.1f, passTarget.Z);
        }

        return fallbackBall;
    }

    private static Vector3 ClampBallGroundPoint(Vector3 ballPosition) =>
        new(
            float.IsFinite(ballPosition.X) ? ballPosition.X : 0f,
            float.IsFinite(ballPosition.Y) ? Mathf.Clamp(ballPosition.Y, 0.8f, 2.2f) : 1.0f,
            float.IsFinite(ballPosition.Z) ? ballPosition.Z : 0f);

    /// <summary>
    /// Near a goal line the framing pull-back can carry the lens past the end line, where the goalpost uprights fill
    /// the frame from both sides. The lens then tilts higher over the same aim point at the same distance, so the
    /// framing holds and the posts stay behind it; only past <see cref="MaxEndLineClearPitchDegrees"/> does it also
    /// come closer. Everywhere else the pose is unchanged.
    /// </summary>
    internal static (float Distance, float Pitch) ClearEndLine(Vector3 aim, float distance, float pitchDegrees, float orbitYaw)
    {
        float limit = (float)FieldDimensions.Reference.EndLineXMeters - EndLineClearanceMeters;
        float towardX = -MathF.Cos(orbitYaw);
        if (MathF.Abs(towardX) < 0.05f)
        {
            return (distance, pitchDegrees);
        }

        float pitch = Mathf.DegToRad(Mathf.Clamp(pitchDegrees, 10f, 80f));
        float horizontal = MathF.Cos(pitch) * distance;
        float room = ((towardX > 0f ? limit : -limit) - aim.X) / towardX;
        if (horizontal <= room)
        {
            return (distance, pitchDegrees);
        }

        room = MathF.Max(room, 0.5f);
        float clearPitch = Mathf.RadToDeg(MathF.Acos(Math.Clamp(room / MathF.Max(distance, 0.001f), 0f, 1f)));
        if (clearPitch <= MaxEndLineClearPitchDegrees)
        {
            return (distance, MathF.Max(pitchDegrees, clearPitch));
        }

        return (room / MathF.Cos(Mathf.DegToRad(MaxEndLineClearPitchDegrees)), MaxEndLineClearPitchDegrees);
    }

    internal const float EndLineClearanceMeters = 1.5f;
    internal const float MaxEndLineClearPitchDegrees = 62f;

    private static Vector3 OffsetForYaw(float distance, float pitchDegrees, float orbitYaw)
    {
        float pitch = Mathf.DegToRad(Mathf.Clamp(pitchDegrees, 10f, 80f));
        float horizontal = Mathf.Cos(pitch) * distance;
        return new Vector3(-MathF.Cos(orbitYaw) * horizontal, Mathf.Sin(pitch) * distance, -MathF.Sin(orbitYaw) * horizontal);
    }

    private static Basis LookingAtSafe(Vector3 position, Vector3 target) =>
        position.DistanceSquaredTo(target) > 0.0001f
            ? new Transform3D(Basis.Identity, position).LookingAt(target, Vector3.Up).Basis
            : Basis.Identity;

    private static float YawForSign(int directionSign) => directionSign < 0 ? MathF.PI : 0f;

    private static float ChooseOpenFieldTargetYaw(float normalizedCurrentYaw, int targetSign, float carrierZ)
    {
        float canonicalTarget = YawForSign(targetSign);
        float shortest = NormalizeAngle(canonicalTarget - normalizedCurrentYaw);
        if (MathF.Abs(MathF.Abs(shortest) - MathF.PI) < 0.25f)
        {
            // Swing across open center field rather than outside the nearest sideline.
            float desiredMid = carrierZ >= 0f ? MathF.PI * 0.5f : -MathF.PI * 0.5f;
            float posTarget = normalizedCurrentYaw + MathF.PI;
            float negTarget = normalizedCurrentYaw - MathF.PI;
            float posMidErr = MathF.Abs(NormalizeAngle((normalizedCurrentYaw + posTarget) * 0.5f - desiredMid));
            float negMidErr = MathF.Abs(NormalizeAngle((normalizedCurrentYaw + negTarget) * 0.5f - desiredMid));
            return posMidErr <= negMidErr ? posTarget : negTarget;
        }

        return normalizedCurrentYaw + shortest;
    }

    private static float NormalizeAngle(float radians)
    {
        float wrapped = (radians + MathF.PI) % (2f * MathF.PI);
        if (wrapped <= 0f)
        {
            wrapped += 2f * MathF.PI;
        }

        return wrapped - MathF.PI;
    }

    private static float SmoothStep01(float t)
    {
        float x = Mathf.Clamp(t, 0f, 1f);
        return x * x * (3f - 2f * x);
    }

    private static float SmootherStep01(float t)
    {
        float x = Mathf.Clamp(t, 0f, 1f);
        return x * x * x * (x * (6f * x - 15f) + 10f);
    }

    private static float ClampSetting(float value, float fallback, float minimum, float maximum) =>
        float.IsFinite(value) && value >= minimum ? Mathf.Clamp(value, minimum, maximum) : fallback;

    private static bool IsFinite(Vector3 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

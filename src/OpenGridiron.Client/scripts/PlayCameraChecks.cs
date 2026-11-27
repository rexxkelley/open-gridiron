// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Pure-math verification suite for Issues #1, #2, and #3:
/// behind-offense framing and play-art pullback, stable between-play framing without orbit,
/// and damped pass-flight tracking through the catch window and dead ball.
/// </summary>
internal static class PlayCameraChecks
{
    private const float Aspect16x9 = 16f / 9f;
    private const float StepDt = 1f / 60f;

    public static void Run()
    {
        CheckBehindOffenseFramingAndPullback();
        CheckStableBetweenPlayFraming();
        CheckPassTrackingThroughCatchWindowAndDeadBall();
        GD.Print("OPENGRIDIRON_CAMERA_CHECKS_OK behind_offense=True pullback=True stable_between_play=True pass_tracking=True");
    }

    private static void CheckBehindOffenseFramingAndPullback()
    {
        GameplayFeelConfig feel = GameplayFeelConfig.Default;
        Require(feel.FollowPitchDegrees <= 32f && feel.PreSnapPitchDegrees <= 32f,
            "Default behind-offense gameplay camera pitches must stay low and readable.");

        foreach (int attackSign in new[] { 1, -1 })
        {
            foreach (float los in new[] { -22.86f * attackSign, 0f, 18.288f * attackSign })
            {
                foreach (float wideHalfWidth in new[] { 18.0f, 21.5f })
                {
                    foreach (bool playingDefense in new[] { false, true })
                    {
                        var rig = new PlayCameraRig();
                        Vector3[] formation = BuildFormationSubjects(los, attackSign, wideHalfWidth);
                        Vector3[] all22 = BuildAll22Subjects(los, attackSign, wideHalfWidth);
                        Vector3 userPos = playingDefense
                            ? new Vector3(los + 4.5f * attackSign, 1.1f, 3.0f * attackSign)
                            : new Vector3(los - 5.5f * attackSign, 1.1f, 0f);
                        PlayerId controlled = playingDefense ? new PlayerId(12) : new PlayerId(1);

                        PlayCameraContext preSnap = new(
                            IsPreSnap: true,
                            PlayingDefense: playingDefense,
                            ControlledPlayer: controlled,
                            BallOwner: new PlayerId(1),
                            BallPhase: BallPhase.Possessed,
                            BallPosition: new Vector3(los, 0.11f, 0f),
                            PassTargetPosition: null,
                            PreSnapDistance: feel.PreSnapDistanceMeters,
                            PreSnapPitch: feel.PreSnapPitchDegrees,
                            SmoothingHz: feel.CameraSmoothingHz,
                            ShakeEnabled: false,
                            ShakeIntensity: 0f,
                            LineOfScrimmageX: los,
                            AttackSign: attackSign,
                            IsDeadBall: false,
                            InspectingPlayArt: false,
                            PlayArtPullbackDistance: feel.PlayArtPullbackDistanceMeters,
                            PlayArtPullbackPitch: feel.PlayArtPullbackPitchDegrees);

                        PlayCameraPose basePose = rig.Step(preSnap, userPos, new Vector3(los - 5.5f * attackSign, 1.1f, 0f),
                            formation, all22, feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9,
                            StepDt, snap: true, paused: false);

                        // Camera sits behind offense at a readable lower height (not the legacy ~26m overhead angle).
                        Require((basePose.Position.X - los) * attackSign < -12f,
                            $"Pre-snap camera must sit behind the offense for sign={attackSign}, los={los}.");
                        Require(basePose.Position.Y <= (wideHalfWidth > 19f ? 15.5f : 13.5f),
                            string.Create(CultureInfo.InvariantCulture,
                                $"Pre-snap camera height ({basePose.Position.Y:F2}m) must stay low and readable (width={wideHalfWidth})."));

                        // Line of scrimmage, user player, and both outside receivers must fit inside the viewport.
                        RequireInFrame(basePose, new Vector3(los, 0.8f, 0f), Aspect16x9, 0.96f, 0.92f, "LOS");
                        RequireInFrame(basePose, userPos, Aspect16x9, 0.96f, 0.92f, playingDefense ? "UserDefense" : "UserOffense");
                        RequireInFrame(basePose, new Vector3(los, 1.85f, -wideHalfWidth), Aspect16x9, 0.96f, 0.92f, "WideLeftWR");
                        RequireInFrame(basePose, new Vector3(los, 1.85f, wideHalfWidth), Aspect16x9, 0.96f, 0.92f, "WideRightWR");
                        RequireCameraRelativeControls(basePose.UnshakenBasis, attackSign, "StandardPreSnap");

                        // Ease out while inspecting play art.
                        PlayCameraContext inspect = preSnap with { InspectingPlayArt = true };
                        float previousBlend = basePose.PullbackBlend;
                        PlayCameraPose pulledPose = basePose;
                        for (int frame = 0; frame < 45; frame++)
                        {
                            pulledPose = rig.Step(inspect, userPos, new Vector3(los - 5.5f * attackSign, 1.1f, 0f),
                                formation, all22, feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9,
                                StepDt, snap: false, paused: false);
                            Require(pulledPose.PullbackBlend >= previousBlend - 0.0001f,
                                "Play-art pullback blend must increase monotonically while held.");
                            previousBlend = pulledPose.PullbackBlend;
                        }

                        Require(pulledPose.PullbackBlend > 0.92f, "Play-art pullback must ease near full extension while held.");
                        Require(pulledPose.Position.Y > basePose.Position.Y + 4.0f,
                            "Play-art pullback must visibly pull out and up for assignment inspection.");
                        Require(pulledPose.FovDegrees > basePose.FovDegrees + 1.5f,
                            "Play-art pullback must widen FOV slightly for panoramic readability.");
                        RequireInFrame(pulledPose, new Vector3(los + 19f * attackSign, 1.9f, 0f), Aspect16x9, 0.94f, 0.92f, "PullbackDeepSafety");
                        RequireInFrame(pulledPose, new Vector3(los, 1.85f, -wideHalfWidth), Aspect16x9, 0.92f, 0.92f, "PullbackWideLeft");
                        RequireInFrame(pulledPose, new Vector3(los, 1.85f, wideHalfWidth), Aspect16x9, 0.92f, 0.92f, "PullbackWideRight");
                        RequireCameraRelativeControls(pulledPose.UnshakenBasis, attackSign, "PlayArtPullback");

                        // Ease back in on release.
                        PlayCameraPose releasedPose = pulledPose;
                        for (int frame = 0; frame < 45; frame++)
                        {
                            releasedPose = rig.Step(preSnap, userPos, new Vector3(los - 5.5f * attackSign, 1.1f, 0f),
                                formation, all22, feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9,
                                StepDt, snap: false, paused: false);
                        }

                        Require(releasedPose.PullbackBlend < 0.08f, "Releasing play-art inspect must ease pullback back to zero.");
                        Require(releasedPose.Position.DistanceTo(basePose.Position) < 1.25f,
                            "Releasing play-art inspect must return smoothly to standard pre-snap framing.");
                        RequireCameraRelativeControls(releasedPose.UnshakenBasis, attackSign, "PlayArtReleased");

                        // Pull back again, then SNAP while inspect key is still held: must immediately ease back in!
                        for (int frame = 0; frame < 36; frame++)
                        {
                            rig.Step(inspect, userPos, new Vector3(los - 5.5f * attackSign, 1.1f, 0f),
                                formation, all22, feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9,
                                StepDt, snap: false, paused: false);
                        }

                        Require(rig.PullbackBlend > 0.85f, "Expected pullback active before snap test.");
                        PlayCameraContext snappedLive = inspect with { IsPreSnap = false };
                        PlayCameraPose livePose = pulledPose;
                        for (int frame = 0; frame < 45; frame++)
                        {
                            livePose = rig.Step(snappedLive, userPos, new Vector3(los - 5.5f * attackSign, 1.1f, 0f),
                                formation, all22, feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9,
                                StepDt, snap: false, paused: false);
                        }

                        Require(livePose.PullbackBlend < 0.08f, "Snapping while holding play art must ease pullback back in.");
                        RequireCameraRelativeControls(livePose.UnshakenBasis, attackSign, "PostSnapLive");
                    }
                }
            }
        }
    }

    private static void CheckStableBetweenPlayFraming()
    {
        foreach (int attackSign in new[] { 1, -1 })
        {
            var down = new DownDistanceState(1, 10f, 35f, 45f, IsGoalToGo: false, attackSign, IsTryAttempt: false, IsKickoff: false);
            Transform3D stable = ExhibitionHuddleTransition.CameraAt(down);
            float line = ExhibitionHuddleTransition.LineX(down);

            // Stable behind-offense alignment: zero sideways offset (Z == 0) and positioned behind LOS.
            Require(MathF.Abs(stable.Origin.Z) < 0.001f,
                "Between-play camera must sit centered behind the offense without diagonal orbit offset.");
            Require((stable.Origin.X - line) * attackSign < -15f,
                "Between-play camera must sit behind the offensive huddle.");

            // While browsing the play caller (breaking = false), SampleCamera holds the exact steady shot with zero drift/orbit.
            Transform3D arbitraryPreviousPlayCamera = new Transform3D(Basis.Identity,
                new Vector3(line + 18f * attackSign, 14f, 19f)).LookingAt(new Vector3(line, 1f, 0f), Vector3.Up);
            foreach (float progress in new[] { 0f, 0.25f, 0.5f, 0.75f, 1f })
            {
                Transform3D sampled = ExhibitionHuddleTransition.SampleCamera(
                    arbitraryPreviousPlayCamera, stable, breaking: false, progress);
                Require(sampled.Origin.DistanceTo(stable.Origin) < 0.0001f &&
                    sampled.Basis.GetRotationQuaternion().AngleTo(stable.Basis.GetRotationQuaternion()) < 0.0001f,
                    "Play-call camera must stay completely steady (zero orbit) while choosing a call.");
            }

            // Both huddles project cleanly in the upper/center viewport above the bottom play-caller panel.
            var pose = new PlayCameraPose(stable.Origin, stable.Origin - stable.Basis.Z * 10f, stable.Basis,
                ExhibitionHuddleTransition.BetweenPlayFovDegrees, 0f, false);
            Vector3 offenseHuddle = new(line - attackSign * 6.9f, 0.9f, 0f);
            Vector3 defenseHuddle = new(line + attackSign * 5.0f, 0.9f, 0f);
            Require(PlayCameraRig.TryProjectToNdc(pose, offenseHuddle, Aspect16x9, out Vector2 offNdc, out _),
                "Offense huddle must be in front of the between-play camera.");
            Require(PlayCameraRig.TryProjectToNdc(pose, defenseHuddle, Aspect16x9, out Vector2 defNdc, out _),
                "Defense huddle must be in front of the between-play camera.");
            Require(offNdc.Y >= -0.15f && offNdc.Y <= 0.75f && defNdc.Y >= 0.05f && defNdc.Y <= 0.85f,
                string.Create(CultureInfo.InvariantCulture,
                    $"Both huddles must sit cleanly above the bottom play caller (offNdcY={offNdc.Y:F2}, defNdcY={defNdc.Y:F2})."));

            // Breaking transition moves cleanly along behind-offense axis into set formation without sideways yaw sweep.
            Transform3D setFormation = new Transform3D(Basis.Identity,
                new Vector3(line - attackSign * 17.5f, 10.8f, 0f)).LookingAt(new Vector3(line + attackSign * 3.2f, 0.75f, 0f), Vector3.Up);
            Transform3D startBreak = ExhibitionHuddleTransition.SampleCamera(stable, setFormation, breaking: true, 0f);
            Transform3D midBreak = ExhibitionHuddleTransition.SampleCamera(stable, setFormation, breaking: true, 0.5f);
            Transform3D endBreak = ExhibitionHuddleTransition.SampleCamera(stable, setFormation, breaking: true, 1f);
            Require(startBreak.Origin.DistanceTo(stable.Origin) < 0.001f &&
                endBreak.Origin.DistanceTo(setFormation.Origin) < 0.001f &&
                MathF.Abs(midBreak.Origin.Z) < 0.001f,
                "Break transition must glide cleanly from between-play framing to set formation with zero sideways swing.");
        }

        // Late-clock calls use the faster break duration to preserve snap readiness.
        var normalClock = new PlayClockState(25 * 60, Running: true, ResetSeconds: 40);
        var lateClock = new PlayClockState(4 * 60, Running: true, ResetSeconds: 40);
        Require(ExhibitionHuddleTransition.BreakDurationSeconds(normalClock) == ExhibitionHuddleTransition.StandardBreakSeconds &&
            ExhibitionHuddleTransition.BreakDurationSeconds(lateClock) == ExhibitionHuddleTransition.LateClockBreakSeconds &&
            ExhibitionHuddleTransition.LateClockBreakSeconds < ExhibitionHuddleTransition.StandardBreakSeconds,
            "Late-clock play calls must shorten the huddle break to preserve snap readiness.");
    }

    private static void CheckPassTrackingThroughCatchWindowAndDeadBall()
    {
        GameplayFeelConfig feel = GameplayFeelConfig.Default;

        // Test shallow, deep, sideline, and incomplete passes across both attack directions and both sides of the ball.
        (string Name, float DepthMeters, float LateralMeters, bool Incomplete)[] scenarios =
        [
            ("Shallow", 7f, 4f, false),
            ("Deep", 28f, -5f, false),
            ("Sideline", 16f, 21f, false),
            ("DeepIncomplete", 27f, 14f, true),
            ("SidelineIncomplete", 18f, -21f, true)
        ];

        foreach (int attackSign in new[] { 1, -1 })
        {
            foreach (bool playingDefense in new[] { false, true })
            {
                foreach ((string name, float depthMeters, float lateralMeters, bool incomplete) in scenarios)
                {
                    float los = -10f * attackSign;
                    Vector3 qbPos = new(los - 5.5f * attackSign, 1.1f, 0f);
                    Vector3 defenderPos = new(los + 1.5f * attackSign, 1.1f, -2f * attackSign);
                    Vector3 userPos = playingDefense ? defenderPos : qbPos;
                    PlayerId controlled = playingDefense ? new PlayerId(12) : new PlayerId(1);
                    Vector3 catchPoint = new(los + depthMeters * attackSign, 1.1f, lateralMeters);
                    Vector3 nearbyWr = catchPoint + new Vector3(-0.8f * attackSign, 0.7f, -0.6f);
                    Vector3 nearbyDb = catchPoint + new Vector3(1.2f * attackSign, 0.7f, 0.9f);
                    Vector3[] formation = BuildFormationSubjects(los, attackSign, 18f);
                    Vector3[] nearbySubjects = [qbPos, defenderPos, nearbyWr, nearbyDb];

                    var rig = new PlayCameraRig();
                    // Start in live pocket / pass rush before release.
                    PlayCameraContext pocket = new(
                        IsPreSnap: false,
                        PlayingDefense: playingDefense,
                        ControlledPlayer: controlled,
                        BallOwner: new PlayerId(1),
                        BallPhase: BallPhase.Possessed,
                        BallPosition: qbPos,
                        PassTargetPosition: nearbyWr,
                        PreSnapDistance: feel.PreSnapDistanceMeters,
                        PreSnapPitch: feel.PreSnapPitchDegrees,
                        SmoothingHz: feel.CameraSmoothingHz,
                        ShakeEnabled: false,
                        ShakeIntensity: 0f,
                        LineOfScrimmageX: los,
                        AttackSign: attackSign);
                    rig.Step(pocket, userPos, qbPos, formation, nearbySubjects,
                        feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: true, paused: false);

                    // Fly the ball smoothly over 1.2s (72 ticks) to the catch point.
                    PlayCameraPose flightPose = default;
                    for (int frame = 1; frame <= 72; frame++)
                    {
                        float t = frame / 72f;
                        Vector3 ball = qbPos.Lerp(catchPoint, t);
                        ball.Y = 1.9f + 4.2f * 4f * t * (1f - t);
                        PlayCameraContext inFlight = pocket with
                        {
                            BallOwner = null,
                            BallPhase = BallPhase.InFlight,
                            BallPosition = ball,
                            PassTargetPosition = nearbyWr,
                            PassLandingPosition = catchPoint
                        };
                        flightPose = rig.Step(inFlight, userPos, null, formation, nearbySubjects,
                            feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
                    }

                    Require(rig.PassTrackingActive,
                        $"{name} (def={playingDefense}, sign={attackSign}) must activate pass flight tracking.");
                    RequireInFrame(flightPose, catchPoint, Aspect16x9, 0.92f, 0.90f, $"{name}CatchPoint");
                    RequireInFrame(flightPose, nearbyWr, Aspect16x9, 0.94f, 0.92f, $"{name}Receiver");
                    RequireInFrame(flightPose, nearbyDb, Aspect16x9, 0.94f, 0.92f, $"{name}Defender");

                    if (incomplete)
                    {
                        // Authoritative incompletion -> Grounded / Dead, BallOwner = null, IsDeadBall = true.
                        // Hold for 1.2s dead ball: camera must NEVER cut or pan back toward the QB!
                        PlayCameraContext deadIncomplete = pocket with
                        {
                            BallOwner = null,
                            BallPhase = BallPhase.Grounded,
                            BallPosition = new Vector3(catchPoint.X, 0.11f, catchPoint.Z),
                            PassTargetPosition = nearbyWr,
                            PassLandingPosition = catchPoint,
                            IsDeadBall = true,
                            PassOutcome = PassOutcome.Incomplete
                        };
                        PlayCameraPose deadPose = flightPose;
                        for (int frame = 0; frame < 72; frame++)
                        {
                            deadPose = rig.Step(deadIncomplete, userPos, null, formation, nearbySubjects,
                                feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
                            Require(rig.PassTrackingActive,
                                $"{name} must keep pass-window lock active through dead ball (frame {frame}).");
                        }

                        float distToCatch = new Vector2(deadPose.LookTarget.X - catchPoint.X, deadPose.LookTarget.Z - catchPoint.Z).Length();
                        float distToQb = new Vector2(deadPose.LookTarget.X - qbPos.X, deadPose.LookTarget.Z - qbPos.Z).Length();
                        Require(distToCatch < 3.5f && distToQb > 16f,
                            string.Create(CultureInfo.InvariantCulture,
                                $"{name} incomplete dead ball must stay on catch point (distToCatch={distToCatch:F2}m, distToQb={distToQb:F2}m)."));
                        RequireInFrame(deadPose, catchPoint, Aspect16x9, 0.90f, 0.90f, $"{name}DeadBallCatchPoint");
                        RequireInFrame(deadPose, nearbyWr, Aspect16x9, 0.92f, 0.92f, $"{name}DeadBallReceiver");
                        RequireInFrame(deadPose, nearbyDb, Aspect16x9, 0.92f, 0.92f, $"{name}DeadBallDefender");

                        // Reset on between-play transition clears pass tracking cleanly.
                        rig.Reset();
                        Require(!rig.PassTrackingActive, "Between-play reset must clear pass tracking.");
                    }
                    else
                    {
                        // Completed catch -> live YAC hands off smoothly without snapping back to QB.
                        PlayCameraContext caught = pocket with
                        {
                            BallOwner = new PlayerId(3),
                            BallPhase = BallPhase.Possessed,
                            BallPosition = nearbyWr,
                            PassOutcome = PassOutcome.Caught,
                            IsDeadBall = false
                        };
                        PlayCameraPose yacPose = rig.Step(caught, userPos, nearbyWr, formation, nearbySubjects,
                            feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
                        RequireInFrame(yacPose, nearbyWr, Aspect16x9, 0.94f, 0.92f, $"{name}PostCatch");
                    }
                }
            }
        }
    }

    private static Vector3[] BuildFormationSubjects(float los, int attackSign, float wideHalfWidth) =>
    [
        new(los - 5.5f * attackSign, 1.9f, 0f),              // QB
        new(los - 6.0f * attackSign, 1.8f, 3.0f * attackSign), // RB
        new(los, 1.85f, -wideHalfWidth),                     // Outside WR left
        new(los, 1.85f, wideHalfWidth),                      // Outside WR right
        new(los, 1.95f, -4.5f * attackSign),                 // TE
        new(los - 0.5f * attackSign, 1.85f, -8.0f * attackSign), // Slot WR
        new(los, 1.95f, 0f),                                 // C
        new(los, 1.95f, -3.0f),                              // LT
        new(los, 1.95f, 3.0f)                                // RT
    ];

    private static Vector3[] BuildAll22Subjects(float los, int attackSign, float wideHalfWidth)
    {
        Vector3[] offense = BuildFormationSubjects(los, attackSign, wideHalfWidth);
        Vector3[] defense =
        [
            new(los + 1.0f * attackSign, 1.95f, -3.0f),
            new(los + 1.0f * attackSign, 1.95f, 3.0f),
            new(los + 4.5f * attackSign, 1.9f, 0f),
            new(los + 5.0f * attackSign, 1.85f, -wideHalfWidth),
            new(los + 5.0f * attackSign, 1.85f, wideHalfWidth),
            new(los + 14.0f * attackSign, 1.88f, -6.5f),
            new(los + 19.0f * attackSign, 1.88f, 6.5f)
        ];
        var combined = new Vector3[offense.Length + defense.Length];
        offense.CopyTo(combined, 0);
        defense.CopyTo(combined, offense.Length);
        return combined;
    }

    private static void RequireInFrame(in PlayCameraPose pose, Vector3 worldPoint, float aspect,
        float maxNdcX, float maxNdcY, string label)
    {
        Require(PlayCameraRig.TryProjectToNdc(pose, worldPoint, aspect, out Vector2 ndc, out float depth),
            $"Subject '{label}' must be in front of the camera (depth={depth}).");
        Require(MathF.Abs(ndc.X) <= maxNdcX && MathF.Abs(ndc.Y) <= maxNdcY,
            string.Create(CultureInfo.InvariantCulture,
                $"Subject '{label}' fell outside viewport margin (ndc=({ndc.X:F2}, {ndc.Y:F2}), limit=({maxNdcX:F2}, {maxNdcY:F2}))."));
    }

    private static void RequireCameraRelativeControls(Basis cameraBasis, int attackSign, string stage)
    {
        MoveIntent forward = PracticeInput.CameraRelative(new Vector2(0f, 1f), cameraBasis, sprint: false, keepFacing: false);
        MoveIntent right = PracticeInput.CameraRelative(new Vector2(1f, 0f), cameraBasis, sprint: false, keepFacing: false);
        Require(forward.Longitudinal * attackSign > 0.99f && MathF.Abs(forward.Lateral) < 0.02f,
            string.Create(CultureInfo.InvariantCulture,
                $"Camera-relative forward must push downfield at '{stage}' (sign={attackSign}, move=({forward.Longitudinal:F2}, {forward.Lateral:F2}))."));
        Require(right.Lateral * -attackSign > 0.99f && MathF.Abs(right.Longitudinal) < 0.02f,
            string.Create(CultureInfo.InvariantCulture,
                $"Camera-relative right must push screen-right at '{stage}' (sign={attackSign}, move=({right.Longitudinal:F2}, {right.Lateral:F2}))."));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

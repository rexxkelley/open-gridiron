// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Stats;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// Pure-math verification suite for Issues #1, #2, #3, and #4:
/// behind-offense framing and play-art pullback, stable between-play framing without orbit,
/// damped pass-flight tracking through the catch window and dead ball, and live turnover
/// camera/input reorientation across interceptions, fumble recoveries, immediate tackles, and penalties.
/// </summary>
internal static class PlayCameraChecks
{
    private const float Aspect16x9 = 16f / 9f;
    private const float StepDt = 1f / 60f;

    public static void Run()
    {
        CheckBehindOffenseFramingAndPullback();
        CheckTightenedLiveFraming();
        CheckStableBetweenPlayFraming();
        CheckOverviewGlide();
        CheckPassTrackingThroughCatchWindowAndDeadBall();
        CheckTurnoverInterceptionAndFumbleRecovery();
        CheckTurnoverImmediateTackleAndPenaltyReset();
        CheckTurnoverCameraRelativeInputContinuity();
        CheckCutawayTriggersAndFraming();
        GD.Print("OPENGRIDIRON_CAMERA_CHECKS_OK behind_offense=True pullback=True stable_between_play=True pass_tracking=True turnover_reorientation=True cutaway_framing=True");
    }

    private static void CheckOverviewGlide()
    {
        var down = new DownDistanceState(1, 10, 15, 25, false, -1, false, false);
        Transform3D penalty = ExhibitionHuddleTransition.CameraAt(down, 8f);
        Transform3D stadium = new Transform3D(Basis.Identity, new Vector3(0, 34, 44))
            .LookingAt(Vector3.Zero, Vector3.Up);
        Transform3D shot = new Transform3D(Basis.Identity, new Vector3(-49, 2, -18))
            .LookingAt(new Vector3(-45, 0, -15), Vector3.Up);
        float peak = 0;
        foreach (Transform3D target in new[] { penalty, stadium, penalty, stadium })
        {
            for (int frame = 0; frame < 300 && !shot.IsEqualApprox(target); frame++)
            {
                Transform3D next = ExhibitionController.StepOverviewCamera(shot, target, StepDt);
                float step = shot.Origin.DistanceTo(next.Origin);
                float turn = shot.Basis.GetRotationQuaternion().AngleTo(next.Basis.GetRotationQuaternion());
                Require(step <= 0.601f && turn <= 0.054f, "The overview must glide without a camera cut.");
                peak = Math.Max(peak, step);
                shot = next;
            }

            Require(shot.IsEqualApprox(target), "The overview glide must arrive at its target.");
        }

        GD.Print(string.Create(CultureInfo.InvariantCulture, $"OPENGRIDIRON_OVERVIEW_GLIDE_OK peak_step_m={peak:F3}"));
    }

    /// <summary>GF-15: only scores, turnovers and 20+ yard gains cut away; the lens is low, close and in bounds.</summary>
    private static void CheckCutawayTriggersAndFraming()
    {
        Require(ExhibitionCutawayCamera.IsSignificant(AfterPlayOutcome.Touchdown, false, 0) &&
            ExhibitionCutawayCamera.IsSignificant(AfterPlayOutcome.Safety, false, -3) &&
            ExhibitionCutawayCamera.IsSignificant(AfterPlayOutcome.Tackle, true, 0) &&
            ExhibitionCutawayCamera.IsSignificant(AfterPlayOutcome.OutOfBounds, false, 20f),
            "Scores, turnovers and 20-yard gains must cut away.");
        Require(!ExhibitionCutawayCamera.IsSignificant(AfterPlayOutcome.Tackle, false, 19.9f) &&
            !ExhibitionCutawayCamera.IsSignificant(AfterPlayOutcome.Incomplete, false, 0) &&
            !ExhibitionCutawayCamera.IsSignificant(AfterPlayOutcome.OutOfBounds, false, 6) &&
            !ExhibitionCutawayCamera.IsSignificant(AfterPlayOutcome.Other, false, -4),
            "Routine plays must never cut away.");
        RunEndLineClearance();
        float shot = ExhibitionCutawayCamera.ShotSeconds;
        Require(shot is >= 1f and <= 2f && shot < 1.1f + AfterPlayMinimumHoldForCheck,
            "The cutaway must last 1-2 s and fit inside the shortest whistle-plus-after-play beat.");

        var cutaway = new ExhibitionCutawayCamera();
        try
        {
            Require(!cutaway.TryBegin(AfterPlayOutcome.Tackle, false, 7, new PlayerId(3), 1) && !cutaway.Active &&
                cutaway.Count == 0, "A routine tackle must not arm a cutaway.");
            Require(!cutaway.TryBegin(AfterPlayOutcome.Touchdown, false, 30, null, 1) && !cutaway.Active,
                "A cutaway needs a ball carrier to frame.");
            Require(cutaway.TryBegin(AfterPlayOutcome.Touchdown, false, 30, new PlayerId(3), 1) && cutaway.Active &&
                cutaway.Count == 1 && cutaway.Subject == new PlayerId(3), "A touchdown must arm a cutaway on the scorer.");
            Require(!cutaway.Present(null, 0.1, cutaway.CameraForCheck) && !cutaway.Active && cutaway.Subject is null,
                "A cutaway whose subject is gone (or skipped) must end at once.");
        }
        finally
        {
            cutaway.Free();
        }

        float sideline = (float)FieldDimensions.Reference.SidelineYMeters;
        foreach (int sign in new[] { 1, -1 })
        {
            foreach (float x in new[] { -45f, -10f, 0f, 30f, 52f })
            {
                foreach (float z in new[] { -sideline - 1f, -15f, 0f, 9f, sideline + 1f })
                {
                    var subject = new Vector3(x, 0, z);
                    Transform3D start = ExhibitionCutawayCamera.Frame(subject, sign, 0);
                    Transform3D end = ExhibitionCutawayCamera.Frame(subject, sign, 1);
                    var chest = new Vector3(x, 1.05f, z);
                    foreach (Transform3D frame in new[] { start, end })
                    {
                        Vector3 eye = frame.Origin;
                        float range = new Vector2(eye.X - x, eye.Z - z).Length();
                        Require(eye.Y is > 0.8f and < 2f && range is > 5f and < 8f,
                            $"Cutaway lens must sit low and close (height={eye.Y}, range={range}).");
                        Require(MathF.Abs(eye.Z) <= sideline - 3f || MathF.Abs(eye.Z) < MathF.Abs(z),
                            $"Cutaway lens must stay off the bench (z={eye.Z}, subject z={z}).");
                        Require((eye.X - x) * sign > 0, "Cutaway lens must sit ahead of the carrier to see his front.");
                        Require((-frame.Basis.Z).Dot((chest - eye).Normalized()) > 0.999f, "Cutaway lens must aim at the carrier.");
                    }

                    Require(end.Origin.DistanceTo(chest) < start.Origin.DistanceTo(chest) - 1f, "Cutaway must push in.");

                    // An official standing where the default lens would go, and a pursuer on its sight line, must
                    // turn the lens to another bearing that still obeys every framing rule above.
                    Vector3 defaultEnd = ExhibitionCutawayCamera.Frame(subject, sign, 1).Origin;
                    Vector3 defaultStart = start.Origin;
                    var crowd = new List<Vector3>
                    {
                        new(defaultEnd.X, 0, defaultEnd.Z),
                        new((defaultStart.X + x) * 0.5f, 0, (defaultStart.Z + z) * 0.5f),
                        subject
                    };
                    float bearing = ExhibitionCutawayCamera.ChooseBearing(subject, sign, crowd);
                    foreach (float progress in new[] { 0f, 1f })
                    {
                        Transform3D frame = ExhibitionCutawayCamera.Frame(subject, sign, progress, bearing);
                        Vector3 eye = frame.Origin;
                        float range = new Vector2(eye.X - x, eye.Z - z).Length();
                        Require(ExhibitionCutawayCamera.Clearance(subject, eye, crowd) >= 1.1f,
                            $"Cutaway lens must keep clear of nearby bodies (bearing={bearing}, eye={eye}).");
                        Require(eye.Y is > 0.8f and < 2f && range is > 5f and < 8f && (eye.X - x) * sign > 0 &&
                                (MathF.Abs(eye.Z) <= sideline - 3f || MathF.Abs(eye.Z) < MathF.Abs(z)),
                            $"An avoiding cutaway must keep the framing rules (bearing={bearing}, eye={eye}).");
                    }
                }
            }
        }
    }

    private const float AfterPlayMinimumHoldForCheck = 0.6f;

    /// <summary>
    /// The end-line clearance keeps any pulled-back lens in front of the end line (never among the goalpost uprights)
    /// at the same distance where it can, and leaves poses in the field of play untouched.
    /// </summary>
    internal static void RunEndLineClearance()
    {
        float endLine = (float)FieldDimensions.Reference.EndLineXMeters;
        foreach (int sign in new[] { 1, -1 })
        {
            float yaw = sign > 0 ? 0f : MathF.PI;
            foreach (float aimX in new[] { -50f, -44f, -40f, -36f, -20f, 0f })
            {
                foreach (float distance in new[] { 16f, 22f, 28f })
                {
                    var aim = new Vector3(aimX * sign, 0.75f, 3f);
                    (float d, float p) = PlayCameraRig.ClearEndLine(aim, distance, 27.5f, yaw);
                    float horizontal = MathF.Cos(Mathf.DegToRad(p)) * d;
                    float lensX = aim.X - sign * horizontal;
                    Require(MathF.Abs(lensX) <= endLine - PlayCameraRig.EndLineClearanceMeters + 0.01f,
                        $"A play camera lens must stay in front of the end line (aim {aim.X:F1}, lens {lensX:F2}).");
                    Require(p <= PlayCameraRig.MaxEndLineClearPitchDegrees + 0.01f && p >= 27.5f - 0.01f,
                        $"End-line clearance must only tilt the lens up to its cap (pitch {p:F1}).");
                    if (p < PlayCameraRig.MaxEndLineClearPitchDegrees - 0.01f)
                    {
                        Require(MathF.Abs(d - distance) < 0.001f, "Clearance must keep the framing distance while it can.");
                    }

                    if (aim.X * sign - MathF.Cos(Mathf.DegToRad(27.5f)) * distance > -(endLine - PlayCameraRig.EndLineClearanceMeters))
                    {
                        Require(MathF.Abs(d - distance) < 0.001f && MathF.Abs(p - 27.5f) < 0.001f,
                            "A lens already in front of the end line must be left alone.");
                    }
                }
            }
        }
    }

    /// <summary>
    /// GF-15 in a seeded AI-vs-AI game through the presenting path: cutaways arm on scores, turnovers and long
    /// gains and never on routine plays.
    /// </summary>
    public static void RunExhibitionFlow(Node3D host)
    {
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        var config = new ExhibitionConfig(catalog.Teams[1].Id, catalog.Teams[0].Id, ControlMode.Ai, ControlMode.Ai,
            RulesetCatalog.Pro2025, Seed: 42, QuarterLengthSeconds: 300, OvertimeEnabled: false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            ExhibitionCutawayCamera cutaway = controller.CutawayForCheck;
            int snaps = 0;
            int armed = 0, routine = 0, big = 0;
            (bool Armed, int Score, TeamSide Possession, int Down)? pending = null;
            for (int tick = 0; tick < 90000 && snaps < 80; tick++)
            {
                ExhibitionSnapshot snap = controller.Match.Snapshot;
                if (snap.Phase == ExhibitionPhase.Final)
                {
                    break;
                }

                if (snap.Phase == ExhibitionPhase.Halftime)
                {
                    pending = null;
                    controller.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.AdvancePhase);
                }

                bool scrimmagePreSnap = snap.Phase == ExhibitionPhase.PreSnap && !snap.DownDistance.IsKickoff &&
                    controller.Match.PlannedAiKickKind is null && snap.SelectedOffensePlayId is not null &&
                    controller.Match.OffensePlaybook.ContainsKey(snap.SelectedOffensePlayId);
                bool live = snap.Phase == ExhibitionPhase.LivePlay && !snap.DownDistance.IsKickoff &&
                    snap.KickLive is null && snap.ActivePlaySnapshot is not null;
                ExhibitionCommit commit = live
                    ? controller.AdvanceOneTickPresentingForCheck()
                    : controller.AdvanceOneAuthoritativeTick();
                if (controller.IsPresentingKickForCheck)
                {
                    controller.AdvanceOneAuthoritativeTick();
                    continue;
                }

                if (scrimmagePreSnap && commit.After.Phase == ExhibitionPhase.LivePlay && commit.After.KickLive is null)
                {
                    snaps++;
                }

                if (live && commit.After.Phase == ExhibitionPhase.DeadBall && controller.AfterPlayForCheck is not null)
                {
                    bool isArmed = cutaway.Active && cutaway.Subject is not null;
                    armed += isArmed ? 1 : 0;
                    pending = (isArmed, snap.Score.HomeScore + snap.Score.AwayScore, snap.Possession, snap.DownDistance.Down);
                }
                else if (pending is { } play && commit.After.Phase == ExhibitionPhase.PlaySelection &&
                    controller.Stats.GetLastExecutedCall() is { NoPlay: false, OfficialScrimmagePlay: true } call &&
                    commit.After.PendingPenalties.IsDefaultOrEmpty)
                {
                    pending = null;
                    bool scored = commit.After.Score.HomeScore + commit.After.Score.AwayScore != play.Score;
                    bool turnover = commit.After.Possession != play.Possession && play.Down < 4 && !scored;
                    if (!scored && !turnover && call.OffensiveYards < 15)
                    {
                        routine++;
                        Require(!play.Armed, $"Play {call.PlayNumber}: a routine {call.OffensiveYards:0}-yard play must not cut away.");
                    }
                    else if (scored || turnover || call.OffensiveYards >= 25)
                    {
                        big++;
                        Require(play.Armed, $"Play {call.PlayNumber}: a score, turnover or {call.OffensiveYards:0}-yard gain must cut away.");
                    }
                }
            }

            Require(snaps >= 20, $"The seeded game must reach scrimmage snaps ({snaps}).");
            Require(routine >= 10, $"The seeded game must cover routine plays ({routine}).");

            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_CUTAWAY_FLOW_OK snaps={snaps} cutaways={armed} big={big} routine={routine}"));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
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

    /// <summary>GF-13: a live ball carrier reads at least 15% taller than under the legacy 16.5 m / 56 deg follow framing.</summary>
    private static void CheckTightenedLiveFraming()
    {
        GameplayFeelConfig feel = GameplayFeelConfig.Default;
        const float legacyFov = 56f;
        foreach (int attackSign in new[] { 1, -1 })
        {
            float los = -10f * attackSign;
            Vector3 carrier = new(los + 6f * attackSign, 1.1f, 4f);
            var rig = new PlayCameraRig();
            PlayCameraContext live = new(
                IsPreSnap: false,
                PlayingDefense: false,
                ControlledPlayer: new PlayerId(2),
                BallOwner: new PlayerId(2),
                BallPhase: BallPhase.Possessed,
                BallPosition: carrier,
                PassTargetPosition: null,
                PreSnapDistance: feel.PreSnapDistanceMeters,
                PreSnapPitch: feel.PreSnapPitchDegrees,
                SmoothingHz: feel.CameraSmoothingHz,
                ShakeEnabled: false,
                ShakeIntensity: 0f,
                LineOfScrimmageX: los,
                AttackSign: attackSign);
            PlayCameraPose pose = rig.Step(live, carrier, carrier, ReadOnlySpan<Vector3>.Empty, ReadOnlySpan<Vector3>.Empty,
                feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: true, paused: false);

            float pitch = Mathf.DegToRad(feel.FollowPitchDegrees);
            Vector3 legacyOffset = new(-attackSign * MathF.Cos(pitch) * feel.FollowDistanceMeters,
                MathF.Sin(pitch) * feel.FollowDistanceMeters, 0f);
            Vector3 legacyPosition = pose.LookTarget + legacyOffset;
            Basis legacyBasis = new Transform3D(Basis.Identity, legacyPosition).LookingAt(pose.LookTarget, Vector3.Up).Basis;
            var legacy = new PlayCameraPose(legacyPosition, pose.LookTarget, legacyBasis, legacyFov, 0f, false);

            float tightened = NdcHeight(pose, carrier);
            float before = NdcHeight(legacy, carrier);
            Require(tightened >= before * 1.15f,
                string.Create(CultureInfo.InvariantCulture,
                    $"Live framing must read players >=15% larger (now {tightened:F3}, legacy {before:F3}, sign={attackSign})."));
            RequireInFrame(pose, carrier with { Y = 1.9f }, Aspect16x9, 0.9f, 0.9f, "TightenedCarrierHead");
            RequireCameraRelativeControls(pose.UnshakenBasis, attackSign, "TightenedLive");
        }
    }

    private static float NdcHeight(in PlayCameraPose pose, Vector3 player)
    {
        bool feetVisible = PlayCameraRig.TryProjectToNdc(pose, player with { Y = 0f }, Aspect16x9, out Vector2 feet, out _);
        bool headVisible = PlayCameraRig.TryProjectToNdc(pose, player with { Y = 1.9f }, Aspect16x9, out Vector2 head, out _);
        Require(feetVisible && headVisible, "Player must project in front of the camera.");
        return head.Y - feet.Y;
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

    private static void CheckTurnoverInterceptionAndFumbleRecovery()
    {
        GameplayFeelConfig feel = GameplayFeelConfig.Default;

        foreach (int attackSign in new[] { 1, -1 })
        {
            int returnSign = -attackSign;
            foreach (float lateralStart in new[] { 14.0f, -14.0f })
            {
                foreach (bool playingDefense in new[] { false, true })
                {
                    // 1. Live Interception (including tipped/loose deflection before pick):
                    //    must NOT flip while airborne/loose, then smoothly orbit 180 deg across open center field once picked.
                    float los = -8f * attackSign;
                    Vector3 qbPos = new(los - 5.5f * attackSign, 1.1f, 0f);
                    Vector3 pickSpot = new(los + 18f * attackSign, 1.1f, lateralStart);
                    Vector3[] formation = BuildFormationSubjects(los, attackSign, 18f);
                    Vector3[] subjects = [qbPos, pickSpot];
                    PlayerId interceptor = new(18);
                    PlayerId controlled = playingDefense ? interceptor : new PlayerId(1);

                    var rig = new PlayCameraRig();
                    PlayCameraContext pocket = new(
                        IsPreSnap: false,
                        PlayingDefense: playingDefense,
                        ControlledPlayer: controlled,
                        BallOwner: new PlayerId(1),
                        BallPhase: BallPhase.Possessed,
                        BallPosition: qbPos,
                        PassTargetPosition: pickSpot,
                        PreSnapDistance: feel.PreSnapDistanceMeters,
                        PreSnapPitch: feel.PreSnapPitchDegrees,
                        SmoothingHz: feel.CameraSmoothingHz,
                        ShakeEnabled: false,
                        ShakeIntensity: 0f,
                        LineOfScrimmageX: los,
                        AttackSign: attackSign,
                        BallOwnerIsDefense: false);
                    rig.Step(pocket, playingDefense ? pickSpot : qbPos, qbPos, formation, subjects,
                        feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: true, paused: false);

                    // Fly and tip ball loose: still zero turnover transitions.
                    for (int frame = 1; frame <= 36; frame++)
                    {
                        float t = frame / 36f;
                        Vector3 ball = qbPos.Lerp(pickSpot, t);
                        ball.Y = 1.8f + 3.0f * 4f * t * (1f - t);
                        PlayCameraContext inFlight = pocket with
                        {
                            BallOwner = null,
                            BallPhase = BallPhase.InFlight,
                            BallPosition = ball,
                            PassLandingPosition = pickSpot
                        };
                        rig.Step(inFlight, playingDefense ? pickSpot : qbPos, null, formation, subjects,
                            feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
                    }

                    PlayCameraContext tippedLoose = pocket with
                    {
                        BallOwner = null,
                        BallPhase = BallPhase.Loose,
                        BallPosition = pickSpot + new Vector3(0.5f * attackSign, 1.4f, 0f),
                        BallOwnerIsDefense = false
                    };
                    for (int frame = 0; frame < 10; frame++)
                    {
                        rig.Step(tippedLoose, playingDefense ? pickSpot : qbPos, null, formation, subjects,
                            feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
                    }

                    Require(rig.TurnoverTransitionCount == 0 && rig.EffectiveDirectionSign == attackSign && !rig.TurnoverSwingActive,
                        $"Airborne/tipped pass must not trigger turnover reorientation (sign={attackSign}).");

                    // Committed live interception -> returner runs in returnSign (-attackSign).
                    PlayCameraPose previousPose = default;
                    bool sawMidpointOpenField = false;
                    float maxPerFrameYawRad = 0f;
                    float minHorizontalDist = float.MaxValue;
                    Vector3 returner = pickSpot;
                    for (int frame = 0; frame < 75; frame++)
                    {
                        returner += new Vector3(returnSign * 7.8f * StepDt, 0f, 0f);
                        PlayCameraContext intReturn = pocket with
                        {
                            ControlledPlayer = playingDefense ? interceptor : new PlayerId(1),
                            BallOwner = interceptor,
                            BallPhase = BallPhase.Possessed,
                            BallPosition = returner,
                            PassOutcome = PassOutcome.Caught,
                            IsDeadBall = false,
                            BallOwnerIsDefense = true
                        };
                        PlayCameraPose pose = rig.Step(intReturn, playingDefense ? returner : qbPos, returner,
                            formation, subjects, feel.FollowDistanceMeters, feel.FollowPitchDegrees,
                            Aspect16x9, StepDt, snap: false, paused: false);

                        Vector3 horizontalOffset = new(pose.Position.X - pose.LookTarget.X, 0f, pose.Position.Z - pose.LookTarget.Z);
                        minHorizontalDist = MathF.Min(minHorizontalDist, horizontalOffset.Length());

                        if (frame > 0)
                        {
                            Vector2 prevFwd = new Vector2(-previousPose.UnshakenBasis.Z.X, -previousPose.UnshakenBasis.Z.Z).Normalized();
                            Vector2 currFwd = new Vector2(-pose.UnshakenBasis.Z.X, -pose.UnshakenBasis.Z.Z).Normalized();
                            float yawDelta = MathF.Acos(Mathf.Clamp(prevFwd.Dot(currFwd), -1f, 1f));
                            maxPerFrameYawRad = MathF.Max(maxPerFrameYawRad, yawDelta);
                        }

                        if (pose.TurnoverSwingActive && pose.TurnoverSwingProgress is >= 0.40f and <= 0.60f)
                        {
                            // Camera must orbit through open center field (opposite the carrier's sideline sign).
                            float offsetZ = pose.Position.Z - pose.LookTarget.Z;
                            Require(offsetZ * lateralStart < -6f,
                                string.Create(CultureInfo.InvariantCulture,
                                    $"Turnover swing must orbit across open center field (lateral={lateralStart:F1}, offsetZ={offsetZ:F2})."));
                            sawMidpointOpenField = true;
                        }

                        RequireInFrame(pose, returner, Aspect16x9, 0.94f, 0.92f, $"IntReturnFrame{frame}");
                        previousPose = pose;
                    }

                    Require(rig.TurnoverTransitionCount == 1,
                        $"Interception must trigger exactly one camera transition (got {rig.TurnoverTransitionCount}).");
                    Require(sawMidpointOpenField,
                        "Interception return must smoothly pass through the open-field orbital arc.");
                    Require(!rig.TurnoverSwingActive && rig.EffectiveDirectionSign == returnSign,
                        "Interception camera swing must settle behind the new return direction.");
                    Require(minHorizontalDist > 9f,
                        string.Create(CultureInfo.InvariantCulture,
                            $"Turnover orbit must never collapse overhead (minHoriz={minHorizontalDist:F2}m)."));
                    Require(maxPerFrameYawRad < Mathf.DegToRad(11f),
                        string.Create(CultureInfo.InvariantCulture,
                            $"Turnover swing per-frame yaw must stay smooth (max={Mathf.RadToDeg(maxPerFrameYawRad):F2} deg)."));
                    Require((previousPose.Position.X - returner.X) * returnSign < -10f,
                        "Settled interception camera must sit behind the returner in the new return direction.");
                    RequireCameraRelativeControls(previousPose.UnshakenBasis, returnSign, "SettledInterceptionReturn");
                }
            }

            // 2. Live Fumble Recovery:
            //    a) offense recovers own fumble -> zero transitions
            //    b) defense recovers live fumble -> single smooth transition to -attackSign
            //    c) defense later fumbles and offense recovers live -> second transition back to +attackSign
            float runLos = -4f * attackSign;
            Vector3 runner = new(runLos + 6f * attackSign, 1.1f, -6f);
            Vector3[] runFormation = BuildFormationSubjects(runLos, attackSign, 18f);
            Vector3[] runSubjects = [runner];
            var fumbleRig = new PlayCameraRig();
            PlayCameraContext carry = new(
                IsPreSnap: false,
                PlayingDefense: false,
                ControlledPlayer: new PlayerId(2),
                BallOwner: new PlayerId(2),
                BallPhase: BallPhase.Possessed,
                BallPosition: runner,
                PassTargetPosition: null,
                PreSnapDistance: feel.PreSnapDistanceMeters,
                PreSnapPitch: feel.PreSnapPitchDegrees,
                SmoothingHz: feel.CameraSmoothingHz,
                ShakeEnabled: false,
                ShakeIntensity: 0f,
                LineOfScrimmageX: runLos,
                AttackSign: attackSign,
                BallOwnerIsDefense: false);
            fumbleRig.Step(carry, runner, runner, runFormation, runSubjects,
                feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: true, paused: false);

            // Loose fumble -> offense recovers own fumble: must NOT flip!
            PlayCameraContext looseFumble = carry with { BallOwner = null, BallPhase = BallPhase.Loose, BallOwnerIsDefense = false };
            for (int i = 0; i < 12; i++)
            {
                fumbleRig.Step(looseFumble, runner, null, runFormation, runSubjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
            }

            PlayCameraContext offenseRecover = carry with { BallOwner = new PlayerId(3), BallPhase = BallPhase.Possessed, BallOwnerIsDefense = false };
            for (int i = 0; i < 12; i++)
            {
                fumbleRig.Step(offenseRecover, runner, runner, runFormation, runSubjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
            }

            Require(fumbleRig.TurnoverTransitionCount == 0 && fumbleRig.EffectiveDirectionSign == attackSign,
                "Offense recovering its own fumble must not trigger a turnover camera flip.");

            // Second fumble -> defense recovers live!
            for (int i = 0; i < 10; i++)
            {
                fumbleRig.Step(looseFumble, runner, null, runFormation, runSubjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
            }

            Vector3 defReturner = runner;
            PlayCameraPose settledFumblePose = default;
            for (int frame = 0; frame < 75; frame++)
            {
                defReturner += new Vector3(returnSign * 7.2f * StepDt, 0f, 0f);
                PlayCameraContext defenseRecover = carry with
                {
                    BallOwner = new PlayerId(15),
                    BallPhase = BallPhase.Possessed,
                    BallPosition = defReturner,
                    BallOwnerIsDefense = true
                };
                settledFumblePose = fumbleRig.Step(defenseRecover, runner, defReturner, runFormation, runSubjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
            }

            Require(fumbleRig.TurnoverTransitionCount == 1 && !fumbleRig.TurnoverSwingActive &&
                fumbleRig.EffectiveDirectionSign == returnSign,
                $"Live defensive fumble recovery must transition once behind returnSign={returnSign}.");
            Require((settledFumblePose.Position.X - defReturner.X) * returnSign < -10f,
                "Settled fumble recovery camera must sit behind the defensive returner.");
            RequireCameraRelativeControls(settledFumblePose.UnshakenBasis, returnSign, "SettledFumbleReturn");

            // Double turnover in same live play: defense fumbles and offense recovers live!
            PlayCameraContext doubleLoose = carry with
            {
                BallOwner = null,
                BallPhase = BallPhase.Loose,
                BallPosition = defReturner,
                BallOwnerIsDefense = false
            };
            for (int i = 0; i < 8; i++)
            {
                fumbleRig.Step(doubleLoose, defReturner, null, runFormation, runSubjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
            }

            Require(fumbleRig.TurnoverTransitionCount == 1 && fumbleRig.EffectiveDirectionSign == returnSign,
                "Loose fumble after defensive return must not flip until recovered by offense.");

            Vector3 offReRecoverer = defReturner;
            PlayCameraPose reRecoveredPose = default;
            for (int frame = 0; frame < 75; frame++)
            {
                offReRecoverer += new Vector3(attackSign * 7.2f * StepDt, 0f, 0f);
                PlayCameraContext offReRecover = carry with
                {
                    BallOwner = new PlayerId(4),
                    BallPhase = BallPhase.Possessed,
                    BallPosition = offReRecoverer,
                    BallOwnerIsDefense = false
                };
                reRecoveredPose = fumbleRig.Step(offReRecover, offReRecoverer, offReRecoverer, runFormation, runSubjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
            }

            Require(fumbleRig.TurnoverTransitionCount == 2 && !fumbleRig.TurnoverSwingActive &&
                fumbleRig.EffectiveDirectionSign == attackSign,
                "Double turnover live recovery by offense must smoothly transition back once (total=2).");
            RequireCameraRelativeControls(reRecoveredPose.UnshakenBasis, attackSign, "SettledDoubleTurnover");
        }
    }

    private static void CheckTurnoverImmediateTackleAndPenaltyReset()
    {
        GameplayFeelConfig feel = GameplayFeelConfig.Default;

        foreach (int attackSign in new[] { 1, -1 })
        {
            int returnSign = -attackSign;
            float los = 0f;
            Vector3 qbPos = new(-5.5f * attackSign, 1.1f, 0f);
            Vector3 pickSpot = new(14f * attackSign, 1.1f, 5f);
            Vector3[] formation = BuildFormationSubjects(los, attackSign, 18f);
            Vector3[] subjects = [qbPos, pickSpot];

            // Case A: Same-tick immediate tackle (IsDeadBall == true on turnover tick) -> zero swing, zero whip.
            var sameTickRig = new PlayCameraRig();
            PlayCameraContext baseLive = new(
                IsPreSnap: false,
                PlayingDefense: false,
                ControlledPlayer: new PlayerId(1),
                BallOwner: new PlayerId(1),
                BallPhase: BallPhase.Possessed,
                BallPosition: qbPos,
                PassTargetPosition: pickSpot,
                PreSnapDistance: feel.PreSnapDistanceMeters,
                PreSnapPitch: feel.PreSnapPitchDegrees,
                SmoothingHz: feel.CameraSmoothingHz,
                ShakeEnabled: false,
                ShakeIntensity: 0f,
                LineOfScrimmageX: los,
                AttackSign: attackSign,
                BallOwnerIsDefense: false);
            PlayCameraPose beforePick = sameTickRig.Step(baseLive, qbPos, qbPos, formation, subjects,
                feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: true, paused: false);
            PlayCameraContext deadOnPick = baseLive with
            {
                BallOwner = new PlayerId(18),
                BallPhase = BallPhase.Possessed,
                BallPosition = pickSpot,
                BallOwnerIsDefense = true,
                IsDeadBall = true
            };
            PlayCameraPose afterSameTickDead = beforePick;
            for (int frame = 0; frame < 30; frame++)
            {
                afterSameTickDead = sameTickRig.Step(deadOnPick, qbPos, pickSpot, formation, subjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
            }

            Require(sameTickRig.TurnoverTransitionCount == 0 && !sameTickRig.TurnoverSwingActive,
                "Same-tick dead-ball turnover must not start a camera swing.");
            RequireCameraRelativeControls(afterSameTickDead.UnshakenBasis, attackSign, "SameTickDeadTurnover");

            // Case B: Immediate tackle 4 ticks (~67ms) after live turnover -> stays completely stable, no whip or double-transition.
            var immediateTackleRig = new PlayCameraRig();
            PlayCameraPose preTurnPose = immediateTackleRig.Step(baseLive, qbPos, qbPos, formation, subjects,
                feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: true, paused: false);
            Vector2 initialFwd = new Vector2(-preTurnPose.UnshakenBasis.Z.X, -preTurnPose.UnshakenBasis.Z.Z).Normalized();
            PlayCameraContext livePick = baseLive with
            {
                BallOwner = new PlayerId(18),
                BallPhase = BallPhase.Possessed,
                BallPosition = pickSpot,
                BallOwnerIsDefense = true,
                IsDeadBall = false
            };
            for (int frame = 0; frame < 4; frame++)
            {
                immediateTackleRig.Step(livePick, qbPos, pickSpot, formation, subjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
            }

            PlayCameraContext immediatelyTackled = livePick with { IsDeadBall = true };
            PlayCameraPose deadPose = preTurnPose;
            for (int frame = 0; frame < 45; frame++)
            {
                deadPose = immediateTackleRig.Step(immediatelyTackled, qbPos, pickSpot, formation, subjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
                Require(!immediateTackleRig.TurnoverSwingActive,
                    "Dead ball after immediate tackle must stop the turnover swing immediately.");
            }

            Vector2 finalFwd = new Vector2(-deadPose.UnshakenBasis.Z.X, -deadPose.UnshakenBasis.Z.Z).Normalized();
            float driftDegrees = Mathf.RadToDeg(MathF.Acos(Mathf.Clamp(initialFwd.Dot(finalFwd), -1f, 1f)));
            Require(immediateTackleRig.TurnoverTransitionCount == 1 && driftDegrees < 1.5f,
                string.Create(CultureInfo.InvariantCulture,
                    $"Immediate tackle after turnover must stay stable without whip (transitions={immediateTackleRig.TurnoverTransitionCount}, drift={driftDegrees:F2} deg)."));

            // Case C: Mid-swing tackle (24 ticks / 400ms after turnover) -> coasts smoothly to a stop, no whip or double-transition.
            var midSwingRig = new PlayCameraRig();
            midSwingRig.Step(baseLive, qbPos, qbPos, formation, subjects,
                feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: true, paused: false);
            PlayCameraPose atTackle = default;
            for (int frame = 0; frame < 24; frame++)
            {
                atTackle = midSwingRig.Step(livePick, qbPos, pickSpot, formation, subjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
            }

            PlayCameraPose prevDead = atTackle;
            float maxDeadStepDeg = 0f;
            for (int frame = 0; frame < 45; frame++)
            {
                PlayCameraPose nextDead = midSwingRig.Step(immediatelyTackled, qbPos, pickSpot, formation, subjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
                Vector2 f0 = new Vector2(-prevDead.UnshakenBasis.Z.X, -prevDead.UnshakenBasis.Z.Z).Normalized();
                Vector2 f1 = new Vector2(-nextDead.UnshakenBasis.Z.X, -nextDead.UnshakenBasis.Z.Z).Normalized();
                maxDeadStepDeg = MathF.Max(maxDeadStepDeg, Mathf.RadToDeg(MathF.Acos(Mathf.Clamp(f0.Dot(f1), -1f, 1f))));
                prevDead = nextDead;
            }

            Require(midSwingRig.TurnoverTransitionCount == 1 && !midSwingRig.TurnoverSwingActive && maxDeadStepDeg < 9f,
                string.Create(CultureInfo.InvariantCulture,
                    $"Mid-swing tackle must coast smoothly without whip or double-transition (transitions={midSwingRig.TurnoverTransitionCount}, maxStep={maxDeadStepDeg:F2} deg)."));

            // Case D: Full live turnover return followed by a penalty that later negates the turnover:
            //         camera transitions ONCE during the live return, holds steady during dead-ball / penalty prompt,
            //         and resets cleanly on the between-play transition back to the original offense attackSign!
            var penaltyRig = new PlayCameraRig();
            penaltyRig.Step(baseLive, qbPos, qbPos, formation, subjects,
                feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: true, paused: false);
            Vector3 returner = pickSpot;
            for (int frame = 0; frame < 72; frame++)
            {
                returner += new Vector3(returnSign * 7.0f * StepDt, 0f, 0f);
                penaltyRig.Step(livePick with { BallPosition = returner }, qbPos, returner, formation, subjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
            }

            Require(penaltyRig.TurnoverTransitionCount == 1 && penaltyRig.EffectiveDirectionSign == returnSign,
                "Penalty-negated turnover must transition once during the committed live return.");

            // Hold through DeadBall + PenaltyEnforcement (90 frames / 1.5s): zero jitter, zero extra transitions.
            PlayCameraContext penaltyHold = livePick with { BallPosition = returner, IsDeadBall = true };
            PlayCameraPose holdStart = penaltyRig.Step(penaltyHold, qbPos, returner, formation, subjects,
                feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
            PlayCameraPose holdEnd = holdStart;
            for (int frame = 0; frame < 90; frame++)
            {
                holdEnd = penaltyRig.Step(penaltyHold, qbPos, returner, formation, subjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);
            }

            Require(penaltyRig.TurnoverTransitionCount == 1 && penaltyRig.EffectiveDirectionSign == returnSign,
                "Dead-ball / penalty enforcement must hold without extra transitions.");
            RequireCameraRelativeControls(holdEnd.UnshakenBasis, returnSign, "PenaltyEnforcementHold");

            // Between-play reset after accepted defensive penalty (original offense keeps ball in attackSign).
            penaltyRig.Reset();
            var nextDown = new DownDistanceState(1, 10f, 50f, 60f, IsGoalToGo: false, attackSign, IsTryAttempt: false, IsKickoff: false);
            Transform3D betweenPlayCam = ExhibitionHuddleTransition.CameraAt(nextDown);
            Require((betweenPlayCam.Origin.X - ExhibitionHuddleTransition.LineX(nextDown)) * attackSign < -15f,
                "Post-penalty between-play camera must align cleanly behind the retaining offense.");

            PlayCameraContext nextPreSnap = baseLive with
            {
                IsPreSnap = true,
                BallOwner = new PlayerId(1),
                BallOwnerIsDefense = false,
                BallPhase = BallPhase.Possessed,
                IsDeadBall = false
            };
            PlayCameraPose resetPose = penaltyRig.Step(nextPreSnap, qbPos, qbPos, formation, subjects,
                feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: true, paused: false);
            Require(penaltyRig.TurnoverTransitionCount == 0 && !penaltyRig.TurnoverSwingActive &&
                penaltyRig.EffectiveDirectionSign == attackSign,
                "Between-play reset after penalty-negated turnover must clear turnover state cleanly.");
            RequireCameraRelativeControls(resetPose.UnshakenBasis, attackSign, "PostPenaltyNextPreSnap");
        }
    }

    private static void CheckTurnoverCameraRelativeInputContinuity()
    {
        GameplayFeelConfig feel = GameplayFeelConfig.Default;

        foreach (int attackSign in new[] { 1, -1 })
        {
            int returnSign = -attackSign;
            Vector3 qbPos = new(-5.5f * attackSign, 1.1f, 0f);
            Vector3 pickSpot = new(14f * attackSign, 1.1f, 8f);
            Vector3[] formation = BuildFormationSubjects(0f, attackSign, 18f);
            Vector3[] subjects = [qbPos, pickSpot];

            PlayCameraContext offenseCarry = new(
                IsPreSnap: false,
                PlayingDefense: true,
                ControlledPlayer: new PlayerId(18),
                BallOwner: new PlayerId(1),
                BallPhase: BallPhase.Possessed,
                BallPosition: qbPos,
                PassTargetPosition: pickSpot,
                PreSnapDistance: feel.PreSnapDistanceMeters,
                PreSnapPitch: feel.PreSnapPitchDegrees,
                SmoothingHz: feel.CameraSmoothingHz,
                ShakeEnabled: false,
                ShakeIntensity: 0f,
                LineOfScrimmageX: 0f,
                AttackSign: attackSign,
                BallOwnerIsDefense: false);

            // 1. Continuous stick hold across the entire 180-degree swing: ZERO mid-hold axis inversion or sideline veer!
            foreach (Vector2 heldStick in new[] { new Vector2(0f, 1f), new Vector2(0f, -1f), new Vector2(0.707f, 0.707f) })
            {
                var rig = new PlayCameraRig();
                var stabilizer = new CameraRelativeInputStabilizer();
                rig.Step(offenseCarry, pickSpot, qbPos, formation, subjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: true, paused: false);

                MoveIntent initialMove = stabilizer.Resolve(heldStick, rig.CurrentInputFrame, sprint: true, keepFacing: false);
                var initialVec = new Vector2(initialMove.Longitudinal, initialMove.Lateral).Normalized();

                Vector3 returner = pickSpot;
                for (int frame = 0; frame < 80; frame++)
                {
                    returner += new Vector3(returnSign * 7.5f * StepDt, 0f, 0f);
                    rig.Step(offenseCarry with
                    {
                        BallOwner = new PlayerId(18),
                        BallOwnerIsDefense = true,
                        BallPosition = returner
                    }, returner, returner, formation, subjects,
                        feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);

                    MoveIntent during = stabilizer.Resolve(heldStick, rig.CurrentInputFrame, sprint: true, keepFacing: false);
                    var duringVec = new Vector2(during.Longitudinal, during.Lateral).Normalized();
                    float alignment = initialVec.Dot(duringVec);
                    Require(alignment > 0.995f,
                        string.Create(CultureInfo.InvariantCulture,
                            $"Held stick {heldStick} must never invert or veer mid-hold during swing (frame={frame}, dot={alignment:F3})."));
                }

                // Release to neutral -> latch clears -> fresh stick UP/RIGHT aligns cleanly with NEW returnSign!
                stabilizer.Resolve(Vector2.Zero, rig.CurrentInputFrame, sprint: false, keepFacing: false);
                Require(!stabilizer.IsLatched, "Releasing stick to neutral must release the movement basis latch.");

                MoveIntent postUp = stabilizer.Resolve(new Vector2(0f, 1f), rig.CurrentInputFrame, sprint: false, keepFacing: false);
                MoveIntent postRight = stabilizer.Resolve(new Vector2(1f, 0f), rig.CurrentInputFrame, sprint: false, keepFacing: false);
                Require(postUp.Longitudinal * returnSign > 0.99f && MathF.Abs(postUp.Lateral) < 0.02f,
                    $"After releasing stick post-swing, UP must push downfield in returnSign={returnSign}.");
                Require(postRight.Lateral * -returnSign > 0.99f && MathF.Abs(postRight.Longitudinal) < 0.02f,
                    $"After releasing stick post-swing, RIGHT must push screen-right in returnSign={returnSign}.");
            }

            // 2. Deliberate thumb flip (holding DOWN toward return endzone, then flipping thumb to UP past midpoint):
            //    must re-anchor cleanly onto the new return basis so player keeps running in returnSign without reversing!
            {
                var rig = new PlayCameraRig();
                var stabilizer = new CameraRelativeInputStabilizer();
                rig.Step(offenseCarry, pickSpot, qbPos, formation, subjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: true, paused: false);
                MoveIntent downBefore = stabilizer.Resolve(new Vector2(0f, -1f), rig.CurrentInputFrame, sprint: true, keepFacing: false);
                Require(downBefore.Longitudinal * returnSign > 0.99f,
                    "Pre-turnover DOWN should point in the return direction.");

                Vector3 returner = pickSpot;
                bool verifiedThumbFlip = false;
                for (int frame = 0; frame < 75; frame++)
                {
                    returner += new Vector3(returnSign * 7.5f * StepDt, 0f, 0f);
                    PlayCameraPose pose = rig.Step(offenseCarry with
                    {
                        BallOwner = new PlayerId(18),
                        BallOwnerIsDefense = true,
                        BallPosition = returner
                    }, returner, returner, formation, subjects,
                        feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);

                    Vector2 stick = pose.TurnoverSwingProgress >= 0.55f || !pose.TurnoverSwingActive
                        ? new Vector2(0f, 1f)
                        : new Vector2(0f, -1f);
                    MoveIntent move = stabilizer.Resolve(stick, rig.CurrentInputFrame, sprint: true, keepFacing: false);
                    Require(move.Longitudinal * returnSign > 0.99f && MathF.Abs(move.Lateral) < 0.02f,
                        string.Create(CultureInfo.InvariantCulture,
                            $"Thumb flip from DOWN to UP past swing midpoint must stay aligned with returnSign={returnSign} (frame={frame}, move=({move.Longitudinal:F2}, {move.Lateral:F2}))."));
                    if (stick.Y > 0f)
                    {
                        verifiedThumbFlip = true;
                    }
                }

                Require(verifiedThumbFlip, "Expected thumb-flip transition to execute past midpoint.");
            }

            // 3. Fresh stick UP push from neutral past swing midpoint -> immediately runs straight in returnSign.
            {
                var rig = new PlayCameraRig();
                var stabilizer = new CameraRelativeInputStabilizer();
                rig.Step(offenseCarry, pickSpot, qbPos, formation, subjects,
                    feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: true, paused: false);
                stabilizer.Resolve(Vector2.Zero, rig.CurrentInputFrame, sprint: false, keepFacing: false);

                Vector3 returner = pickSpot;
                for (int frame = 0; frame < 75; frame++)
                {
                    returner += new Vector3(returnSign * 7.5f * StepDt, 0f, 0f);
                    PlayCameraPose pose = rig.Step(offenseCarry with
                    {
                        BallOwner = new PlayerId(18),
                        BallOwnerIsDefense = true,
                        BallPosition = returner
                    }, returner, returner, formation, subjects,
                        feel.FollowDistanceMeters, feel.FollowPitchDegrees, Aspect16x9, StepDt, snap: false, paused: false);

                    if (pose.TurnoverSwingActive && pose.TurnoverSwingProgress >= 0.55f)
                    {
                        MoveIntent freshUp = stabilizer.Resolve(new Vector2(0f, 1f), rig.CurrentInputFrame, sprint: true, keepFacing: false);
                        Require(freshUp.Longitudinal * returnSign > 0.99f && MathF.Abs(freshUp.Lateral) < 0.02f,
                            "Fresh UP push past swing midpoint must run straight downfield in returnSign.");
                    }
                    else if (pose.TurnoverSwingActive)
                    {
                        stabilizer.Resolve(Vector2.Zero, rig.CurrentInputFrame, sprint: false, keepFacing: false);
                    }
                }
            }
        }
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

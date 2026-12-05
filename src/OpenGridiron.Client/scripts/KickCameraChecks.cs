// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Deterministic camera and projection checks for Issues #5 (OGR-FILM-05) and #6 (OGR-FILM-06):
/// kickoff setup and flight-to-return-oriented camera transition on both ends (+1 and -1),
/// and field goal / PAT upright visibility across good, wide-left, wide-right, short, and blocked kicks.
/// </summary>
internal static class KickCameraChecks
{
    private const float Aspect16x9 = 16f / 9f;
    private const float StepDt = 1f / 60f;
    private const float UprightHeightMeters = 35f * (float)FootballUnits.MetersPerFoot;
    private const float PostRadiusMeters = 0.055f;

    public static void Run(Node3D host, ExhibitionSnapshot baseSnapshot)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(baseSnapshot);

        CheckKickoffReturnFramingMath();
        CheckReturnCameraGoalpostClearance();
        CheckDeepPuntSetupClearsGoalpost();
        CheckPlaceKickUprightFramingMath();
        CheckLiveKickPresentationAndNextCameraHandoff(host, baseSnapshot);
        CheckKickoffHudTiming(host, baseSnapshot.Config);
        KickControlChecks.Run(host, baseSnapshot);

        GD.Print("OPENGRIDIRON_KICK_CAMERA_CHECKS_OK kickoff_return=True place_kick_uprights=True next_camera_handoff=True");
    }

    private static void CheckKickoffReturnFramingMath()
    {
        var rules = new RulesetDefinition();
        float yard = (float)FootballUnits.MetersPerYard;
        float endLine = (float)FieldDimensions.Reference.EndLineXMeters;

        (string Name, KickResultKind Result, float LandingX, float LandingY, float HangTime, float FinalX)[] scenarios =
        [
            ("Touchback35", KickResultKind.Touchback35, 50f, 1.5f, 3.85f, -15f),
            ("Touchback20", KickResultKind.Touchback20, 40f, -3.5f, 3.20f, -30f),
            ("PlayableCenterReturn", KickResultKind.Returned, 41f, 0.8f, 3.45f, 14f),
            ("PlayableWideLeftReturn", KickResultKind.Returned, 38f, 15.0f, 3.30f, 20f),
            ("PlayableWideRightReturn", KickResultKind.Returned, 42f, -14.5f, 3.55f, 10f),
            ("FairCatch", KickResultKind.FairCatch, 36f, -4.0f, 3.10f, 36f)
        ];

        foreach (int dir in new[] { 1, -1 })
        {
            float line = (rules.KickoffSpotYards - 50) * yard * dir;
            FieldPoint origin = ExhibitionKickPresentation.Origin(KickKind.Kickoff, line, dir);

            foreach ((string name, KickResultKind result, float landXRel, float landYRel, float hangTime, float finalXRel) in scenarios)
            {
                var landing = new FieldPoint(landXRel * dir, landYRel * dir, 0.12f);
                float finalX = result is KickResultKind.Touchback35 or KickResultKind.Touchback20
                    ? -finalXRel * dir
                    : finalXRel * dir;
                if (result == KickResultKind.Touchback35)
                {
                    finalX = 15f * dir;
                }
                else if (result == KickResultKind.Touchback20)
                {
                    finalX = 30f * dir;
                }

                var outcome = new KickOutcomeSnapshot(
                    KickKind.Kickoff,
                    31f,
                    0.74f,
                    19.5f,
                    hangTime,
                    landing,
                    null,
                    null,
                    result,
                    result == KickResultKind.Returned ? MathF.Abs(finalX - landing.X) / yard : 0f,
                    finalX);
                var trajectory = new KickTrajectory(origin, dir, outcome);

                // 1. Setup pose: centered behind kicker looking downfield in +dir.
                var initialReturner = new FieldPoint(Math.Clamp(line + dir * 52f, -endLine + 2f, endLine - 2f), 0f, 0f);
                KickCameraPose setup = ExhibitionKickPresentation.SolveCameraPose(
                    KickKind.Kickoff, dir, origin, origin, null, initialReturner, landing, result,
                    0f, hangTime, 1f, rules.CrossbarHeightMeters, rules.WidthMeters * 0.5f, Aspect16x9);

                Require((setup.Position.X - origin.X) * dir < -14f,
                    $"Kickoff setup camera must sit behind kicker (dir={dir}, scenario={name}).");
                Require(MathF.Abs(setup.Position.Z) < 0.01f,
                    $"Kickoff setup camera must not be diagonally skewed (z={setup.Position.Z:F2}).");
                RequireCameraOrientation(setup.Basis, dir, $"KickoffSetup_{name}_dir{dir}");
                RequireInFrame(setup, PracticeField.Point(origin), Aspect16x9, 0.90f, 0.85f, $"SetupTee_{name}");
                RequireInFrame(setup, PracticeField.Point(initialReturner), Aspect16x9, 0.90f, 0.90f, $"SetupReturner_{name}");
                for (int c = 1; c < 11; c++)
                {
                    var covSetup = new FieldPoint(line - dir * 0.75f, dir * (c - 5.5f) * 3.1f, 0.9f);
                    RequireInFrame(setup, PracticeField.Point(covSetup), Aspect16x9, 0.94f, 0.92f, $"SetupCov{c}_{name}");
                }

                // 2. Step through flight and return at 60 Hz.
                float returnSeconds = result == KickResultKind.Returned
                    ? Math.Clamp(MathF.Abs(finalX - landing.X) / 7f, 0.45f, 4f)
                    : 0f;
                float totalSeconds = ExhibitionKickPresentation.StrikeSeconds + hangTime + returnSeconds + 0.85f;
                int totalFrames = (int)MathF.Ceiling(totalSeconds / StepDt);
                KickCameraPose prevPose = setup;
                for (int frame = 1; frame <= totalFrames; frame++)
                {
                    float elapsed = frame * StepDt;
                    float flight = Math.Max(0f, elapsed - ExhibitionKickPresentation.StrikeSeconds);
                    float flightT = Math.Clamp(flight / hangTime, 0f, 1f);
                    float returnT = returnSeconds > 0f ? Math.Clamp((flight - hangTime) / returnSeconds, 0f, 1f) : 0f;

                    FieldPoint clampedLanding = landing with
                    {
                        X = Math.Clamp(landing.X, -(endLine - 1f), endLine - 1f),
                        Y = Math.Clamp(landing.Y, -23f, 23f),
                        Z = 0f
                    };
                    FieldPoint curReturner = FieldPoint.Lerp(initialReturner, clampedLanding, flightT);
                    curReturner.X += (finalX - clampedLanding.X) * returnT;
                    FieldPoint curBall = elapsed <= ExhibitionKickPresentation.StrikeSeconds
                        ? origin
                        : returnT > 0f
                            ? curReturner + new FieldPoint(-dir * 0.28f, 0.20f, 1.18f)
                            : trajectory.Sample(flight);

                    KickCameraPose pose = ExhibitionKickPresentation.SolveCameraPose(
                        KickKind.Kickoff, dir, origin, curBall, null, curReturner, landing, result,
                        elapsed, hangTime, 1f, rules.CrossbarHeightMeters, rules.WidthMeters * 0.5f, Aspect16x9);

                    Require(pose.Position.IsFinite() && pose.LookTarget.IsFinite(),
                        $"Kickoff camera pose must stay finite ({name}, frame={frame}).");
                    Require(pose.PitchDegrees is >= -30f and <= 5f,
                        string.Create(CultureInfo.InvariantCulture,
                            $"Kickoff camera pitch out of bounds ({pose.PitchDegrees:F2} deg) for {name} frame={frame}."));
                    Require(pose.Position.DistanceTo(pose.LookTarget) > 8f,
                        $"Kickoff camera must stay safely clear of look target ({name}, frame={frame}).");

                    float forwardStepAngle = (-prevPose.Basis.Z).AngleTo(-pose.Basis.Z);
                    Require(forwardStepAngle < 0.22f,
                        string.Create(CultureInfo.InvariantCulture,
                            $"Kickoff camera transition angle jump too large ({forwardStepAngle:F3} rad) at {name} frame={frame}."));
                    prevPose = pose;

                    // Once transitioned (>= 72% of hang time) through reception and outcome:
                    // camera must be behind returner looking upfield in -dir, framing returner, landing zone, and initial coverage!
                    if (flight >= hangTime * 0.72f)
                    {
                        Vector3 returnerG = PracticeField.Point(curReturner);
                        Vector3 landingG = PracticeField.Point(clampedLanding);
                        Require((pose.Position.X - returnerG.X) * dir > 11f,
                            $"Return camera must sit behind returner in +dir ({name}, dir={dir}, flight={flight:F2}).");
                        Require(MathF.Abs(pose.Position.Z - returnerG.Z) < 2.2f,
                            $"Return camera must align laterally behind returner ({name}, dz={MathF.Abs(pose.Position.Z - returnerG.Z):F2}).");
                        RequireCameraOrientation(pose.Basis, -dir, $"KickoffReturn_{name}_dir{dir}");

                        RequireInFrame(pose, returnerG + Vector3.Up * 0.9f, Aspect16x9, 0.92f, 0.92f, $"Returner_{name}");
                        if (flight < hangTime)
                        {
                            RequireInFrame(pose, landingG + Vector3.Up * 0.5f, Aspect16x9, 0.92f, 0.92f, $"LandingZone_{name}");

                            // Check initial coverage lanes running downfield toward landing zone.
                            for (int laneIdx = -4; laneIdx <= 4; laneIdx += 2)
                            {
                                float covLat = Math.Clamp(clampedLanding.Y + laneIdx * 1.5f, -23f, 23f);
                                float covStartX = line - dir * 0.75f;
                                float covDist = MathF.Abs(clampedLanding.X - covStartX);
                                float covProgress = Math.Clamp(flight * 8.5f / MathF.Max(1f, covDist), 0f, 1f);
                                var covPos = new FieldPoint(
                                    Mathf.Lerp(covStartX, clampedLanding.X, covProgress),
                                    covLat,
                                    0.95f);
                                RequireInFrame(pose, PracticeField.Point(covPos), Aspect16x9, 0.94f, 0.94f, $"Coverage_{name}_{laneIdx}");
                            }
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// The settled kickoff/punt return camera stays in front of the receiving goalpost for returners in the field,
    /// keeps rear clearance for deep catches, and eases between the two without a positional jump or reorientation.
    /// </summary>
    private static void CheckReturnCameraGoalpostClearance()
    {
        var rules = new RulesetDefinition();
        float endLine = (float)FieldDimensions.Reference.EndLineXMeters;
        float clearX = endLine - ExhibitionKickPresentation.GoalpostClearanceMeters;
        const float hangTime = 3.3f;
        const float depthStep = 0.05f;
        float settled = ExhibitionKickPresentation.StrikeSeconds + hangTime + 0.4f;

        foreach (int dir in new[] { 1, -1 })
        {
            float line = (rules.KickoffSpotYards - 50) * (float)FootballUnits.MetersPerYard * dir;
            FieldPoint origin = ExhibitionKickPresentation.Origin(KickKind.Kickoff, line, dir);
            foreach (float lateral in new[] { 0f, 15f, -14.5f })
            {
                Vector3? previous = null;
                for (float depth = 30f; depth <= endLine - 1.5f; depth += depthStep)
                {
                    var returner = new FieldPoint(depth * dir, lateral * dir, 0f);
                    KickCameraPose pose = ExhibitionKickPresentation.SolveCameraPose(
                        KickKind.Kickoff, dir, origin, returner, null, returner, returner, KickResultKind.Returned,
                        settled, hangTime, 1f, rules.CrossbarHeightMeters, rules.WidthMeters * 0.5f, Aspect16x9);
                    string stage = string.Create(CultureInfo.InvariantCulture, $"GoalpostClear_dir{dir}_z{lateral}_d{depth:F2}");
                    float cameraDepth = pose.Position.X * dir;

                    if (depth <= clearX - ExhibitionKickPresentation.GoalpostFullClearanceShortMeters)
                    {
                        Require(cameraDepth <= clearX + 0.01f,
                            string.Create(CultureInfo.InvariantCulture,
                                $"Return camera must stay in front of the receiving goalpost (x={cameraDepth:F2}) at {stage}."));
                    }
                    else if (depth >= clearX - ExhibitionKickPresentation.GoalpostNoClearanceShortMeters)
                    {
                        Require(cameraDepth > endLine + 2f,
                            string.Create(CultureInfo.InvariantCulture,
                                $"Deep-catch return camera must keep rear clearance behind the posts (x={cameraDepth:F2}) at {stage}."));
                    }

                    Require((cameraDepth - depth) > 11f, $"Return camera must sit behind the returner at {stage}.");
                    RequireCameraOrientation(pose.Basis, -dir, stage);
                    if (previous is { } prev)
                    {
                        float jump = prev.DistanceTo(pose.Position);
                        Require(jump < 0.25f,
                            string.Create(CultureInfo.InvariantCulture,
                                $"Goalpost clearance must blend smoothly (camera moved {jump:F3} m for a {depthStep} m returner step) at {stage}."));
                    }

                    previous = pose.Position;
                }
            }
        }
    }

    private static void CheckPlaceKickUprightFramingMath()
    {
        var rules = new RulesetDefinition();
        float endLine = (float)FieldDimensions.Reference.EndLineXMeters;
        float halfWidth = rules.WidthMeters * 0.5f;
        float postLateral = halfWidth + PostRadiusMeters;
        float crossbarHeight = rules.CrossbarHeightMeters;
        float uprightTopY = crossbarHeight + UprightHeightMeters;

        (string Name, KickKind Kind, float LineRel, float Apex, float HangTime, float LandXRel, float LandYRel, float? CrossYRel, float? CrossZ, KickResultKind Result)[] scenarios =
        [
            ("ExtraPointGood", KickKind.ExtraPoint, 32.0f, 15.5f, 3.1f, 84f, 0.2f, 0.2f, 11.2f, KickResultKind.Good),
            ("ExtraPointWideLeft", KickKind.ExtraPoint, 32.0f, 14.8f, 3.0f, 82f, 8.5f, 4.4f, 10.6f, KickResultKind.MissedWideLeft),
            ("ExtraPointWideRight", KickKind.ExtraPoint, 32.0f, 15.0f, 3.0f, 82f, -8.8f, -4.6f, 10.8f, KickResultKind.MissedWideRight),
            ("FieldGoalGood50", KickKind.FieldGoal, 15.5f, 19.5f, 3.6f, 78f, -0.4f, -0.4f, 8.8f, KickResultKind.Good),
            ("FieldGoalHighGood", KickKind.FieldGoal, 25.0f, 24.0f, 4.1f, 86f, 0.1f, 0.1f, 17.5f, KickResultKind.Good),
            ("FieldGoalWideLeft", KickKind.FieldGoal, 18.0f, 17.0f, 3.4f, 76f, 11.0f, 5.8f, 9.4f, KickResultKind.MissedWideLeft),
            ("FieldGoalWideRight", KickKind.FieldGoal, 18.0f, 17.0f, 3.4f, 76f, -11.5f, -6.1f, 9.2f, KickResultKind.MissedWideRight),
            ("FieldGoalShort", KickKind.FieldGoal, 2.0f, 12.2f, 2.75f, 47.5f, 0.8f, null, null, KickResultKind.Short),
            ("FieldGoalBlocked", KickKind.FieldGoal, 20.0f, 2.2f, 0.35f, 24.0f, 0.5f, null, null, KickResultKind.Blocked)
        ];

        foreach (int dir in new[] { 1, -1 })
        {
            float postX = dir * endLine;
            var crossbarLeft = new Vector3(postX, crossbarHeight, -dir * postLateral);
            var crossbarRight = new Vector3(postX, crossbarHeight, dir * postLateral);
            var uprightLeftTop = new Vector3(postX, uprightTopY, -dir * postLateral);
            var uprightRightTop = new Vector3(postX, uprightTopY, dir * postLateral);
            var endzoneGoalLine = new Vector3(postX - dir * 9.144f, 0f, 0f);

            foreach (var s in scenarios)
            {
                float line = s.LineRel * dir;
                FieldPoint origin = ExhibitionKickPresentation.Origin(s.Kind, line, dir);
                var landing = new FieldPoint(s.LandXRel * dir, s.LandYRel * dir, 0.12f);
                float? crossY = s.CrossYRel is { } cy ? cy * dir : null;
                var outcome = new KickOutcomeSnapshot(
                    s.Kind, 29f, 0.62f, s.Apex, s.HangTime, landing, crossY, s.CrossZ, s.Result, 0f,
                    s.Result == KickResultKind.Good ? postX : line);
                var trajectory = new KickTrajectory(origin, dir, outcome);

                float totalSeconds = ExhibitionKickPresentation.StrikeSeconds + s.HangTime + 0.85f;
                int totalFrames = (int)MathF.Ceiling(totalSeconds / StepDt);

                for (int frame = 0; frame <= totalFrames; frame++)
                {
                    float elapsed = frame * StepDt;
                    float flight = Math.Max(0f, elapsed - ExhibitionKickPresentation.StrikeSeconds);
                    FieldPoint ball = elapsed <= ExhibitionKickPresentation.StrikeSeconds
                        ? origin
                        : trajectory.Sample(flight);

                    KickCameraPose pose = ExhibitionKickPresentation.SolveCameraPose(
                        s.Kind, dir, origin, ball, trajectory.CrossingPoint, null, landing, s.Result,
                        elapsed, s.HangTime, trajectory.CrossingFraction, crossbarHeight, halfWidth, Aspect16x9);

                    Require(pose.Position.IsFinite() && pose.LookTarget.IsFinite(),
                        $"Place kick camera pose must stay finite ({s.Name}, dir={dir}, frame={frame}).");

                    // Never pitch upward into black sky void.
                    Require(pose.PitchDegrees is >= -20f and <= 3f,
                        string.Create(CultureInfo.InvariantCulture,
                            $"Place kick camera pitch must stay bounded (got {pose.PitchDegrees:F2} deg) for {s.Name} dir={dir} frame={frame}."));
                    RequireCameraOrientation(pose.Basis, dir, $"PlaceKick_{s.Name}_dir{dir}");

                    // Crossbar, both uprights, and endzone ground must stay inside view frustum through setup, flight, and result!
                    RequireInFrame(pose, crossbarLeft, Aspect16x9, 0.94f, 0.94f, $"{s.Name}_CrossbarLeft");
                    RequireInFrame(pose, crossbarRight, Aspect16x9, 0.94f, 0.94f, $"{s.Name}_CrossbarRight");
                    RequireInFrame(pose, uprightLeftTop, Aspect16x9, 0.94f, 0.94f, $"{s.Name}_UprightLeftTop");
                    RequireInFrame(pose, uprightRightTop, Aspect16x9, 0.94f, 0.94f, $"{s.Name}_UprightRightTop");
                    RequireInFrame(pose, endzoneGoalLine, Aspect16x9, 0.96f, 0.95f, $"{s.Name}_Endzone");

                    // Ball (up to crossing, or landing for short/blocked) must also remain in frame.
                    Vector3 ballG = PracticeField.Point(ball);
                    Vector3 framedBall = trajectory.CrossingPoint is { } cross && (ballG.X - postX) * dir > 0f
                        ? PracticeField.Point(cross)
                        : ballG;
                    RequireInFrame(pose, framedBall, Aspect16x9, 0.94f, 0.94f, $"{s.Name}_Ball");
                }
            }
        }
    }

    private static string KickDirectionLabel(ExhibitionSnapshot snapshot) =>
        (snapshot.DownDistance.IsKickoff ? -snapshot.DownDistance.AttackSign : snapshot.DownDistance.AttackSign) > 0
            ? "+x" : "-x";

    private static void CheckLiveKickPresentationAndNextCameraHandoff(Node3D host, ExhibitionSnapshot baseSnapshot)
    {
        var view = new ExhibitionKickPresentation(host, TeamSide.Home, Colors.Blue, Colors.Red);
        try
        {
            foreach (int dir in new[] { 1, -1 })
            {
                // Live Kickoff node step at 60Hz (touchback & return)
                ExhibitionSnapshot koSnap = baseSnapshot with
                {
                    ActivePlaySnapshot = null,
                    KickingTeam = TeamSide.Home,
                    DownDistance = baseSnapshot.DownDistance with { IsKickoff = true, AttackSign = -dir }
                };
                float koLine = (koSnap.Config.Ruleset.KickoffSpotYards - 50) * (float)FootballUnits.MetersPerYard * dir;
                FieldPoint koOrigin = ExhibitionKickPresentation.Origin(KickKind.Kickoff, koLine, dir);
                var koReturn = new KickOutcomeSnapshot(
                    KickKind.Kickoff, 30f, 0.72f, 18f, 3.3f,
                    new FieldPoint(40f * dir, 5f * dir, 0.12f), null, null, KickResultKind.Returned, 22f, 20f * dir);
                view.Start(koSnap, koReturn);
                RequireCameraOrientation(view.Camera.GlobalTransform.Basis, dir, $"NodeKickoffSetup_dir{dir}");

                float koTotal = ExhibitionKickPresentation.StrikeSeconds + koReturn.HangTimeSeconds + 4.0f;
                int koSteps = (int)MathF.Ceiling(koTotal / StepDt);
                for (int i = 0; i < koSteps && !view.Complete; i++)
                {
                    view.Advance(StepDt);
                }

                Require(view.Complete && view.OutcomeVisible, $"Node kickoff must complete cleanly (dir={dir}).");
                RequireCameraOrientation(view.Camera.GlobalTransform.Basis, -dir, $"NodeKickoffReturn_dir{dir}");

                // Live PAT node step at 60Hz (Wide Left & Good)
                ExhibitionSnapshot patSnap = baseSnapshot with
                {
                    ActivePlaySnapshot = null,
                    DownDistance = baseSnapshot.DownDistance with
                    {
                        IsKickoff = false,
                        IsTryAttempt = true,
                        LineOfScrimmageYardsFromOwnGoal = 85f,
                        AttackSign = dir
                    }
                };
                var patWideLeft = new KickOutcomeSnapshot(
                    KickKind.ExtraPoint, 28f, 0.58f, 15f, 3.0f,
                    new FieldPoint(80f * dir, 7.2f * dir, 0.12f), 4.2f * dir, 10.5f, KickResultKind.MissedWideLeft, 0f,
                    ExhibitionHuddleTransition.LineX(patSnap.DownDistance));
                view.Start(patSnap, patWideLeft);
                int patSteps = (int)MathF.Ceiling((ExhibitionKickPresentation.StrikeSeconds + patWideLeft.HangTimeSeconds + 0.9f) / StepDt);
                for (int i = 0; i < patSteps && !view.Complete; i++)
                {
                    view.Advance(StepDt);
                }

                Require(view.Complete && view.OutcomeVisible, $"Node PAT must complete cleanly (dir={dir}).");
                KickCameraPose pose = view.CurrentCameraPose;
                Require(pose.PitchDegrees is >= -20f and <= 3f,
                    $"Node PAT camera pitch must stay bounded (got {pose.PitchDegrees:F2} deg).");
                float postX = dir * (float)FieldDimensions.Reference.EndLineXMeters;
                float postLat = patSnap.Config.Ruleset.WidthMeters * 0.5f + PostRadiusMeters;
                float crossH = patSnap.Config.Ruleset.CrossbarHeightMeters;
                RequireInFrame(pose, new Vector3(postX, crossH, -dir * postLat), Aspect16x9, 0.94f, 0.94f, "NodePatCrossLeft");
                RequireInFrame(pose, new Vector3(postX, crossH + UprightHeightMeters, dir * postLat), Aspect16x9, 0.94f, 0.94f, "NodePatUpRight");
                RequireInFrame(pose, new Vector3(postX, patWideLeft.GoalpostCrossingZMeters!.Value, -patWideLeft.GoalpostCrossingYMeters!.Value),
                    Aspect16x9, 0.94f, 0.94f, "NodePatCrossingBall");
            }
        }
        finally
        {
            view.Free();
        }

        // Verify ExhibitionController authoritative kick outcome agreement & next-camera initialization.
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        var aiConfig = new ExhibitionConfig(
            HomeTeamId: catalog.Teams[1].Id,
            AwayTeamId: catalog.Teams[0].Id,
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            // A seed whose AI match punts early: AI offenses that keep converting can go a whole half without one.
            Seed: 43,
            QuarterLengthSeconds: 180,
            OvertimeEnabled: false);

        var controller = new ExhibitionController(aiConfig, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            bool sawKickoffResolve = false;
            bool sawPuntResolve = false;
            bool sawPlaceKickResolve = false;
            var liveKickViews = new SortedSet<string>(StringComparer.Ordinal);
            for (int tick = 0; tick < 20000 && !(sawKickoffResolve && sawPuntResolve && sawPlaceKickResolve); tick++)
            {
                ExhibitionCommit commit = controller.AdvanceOneTickPresentingForCheck();
                if (commit.After.KickLive is { ElapsedTicks: 0 })
                {
                    KickKind kind = commit.After.KickLive.Kind ??
                        (commit.After.DownDistance.IsKickoff ? KickKind.Kickoff : KickKind.Punt);
                    Require(controller.IsPresentingKickForCheck, $"Live {kind} presentation must start on setup.");
                    for (int frame = 0; frame < 1600 && controller.IsPresentingKickForCheck; frame++)
                    {
                        controller.StepKickPresentationForCheck(StepDt);
                        ExhibitionKickPresentation liveView = controller.KickPresentationForCheck!;
                        Require(!liveView.Playing || liveView.Live, $"Live {kind} must not fall back to scripted playback.");
                        if (liveView.Live && liveView.Showing && controller.IsPresentingKickForCheck)
                        {
                            // The live play world's follow camera must never take over the special-teams view, and
                            // movement must resolve against the camera actually on screen.
                            Require(host.GetViewport().GetCamera3D() == liveView.Camera,
                                $"The special-teams camera must stay the rendered camera through the live {kind}.");
                            Require(controller.LiveKickInputFrame.LiveBasis.Z.Dot(liveView.Camera.GlobalBasis.Z) > 0.999f,
                                $"Live {kind} movement must resolve against the rendered kick camera.");
                            liveKickViews.Add($"{kind}:{KickDirectionLabel(commit.After)}");
                        }
                    }

                    ExhibitionSnapshot after = controller.Match.Snapshot;
                    Require(!controller.IsPresentingKickForCheck && after.LastKick?.Kind == kind,
                        $"Live {kind} playback must hand off at the committed outcome.");
                    Require(controller.OverviewCameraForCheck.Current,
                        $"Overview camera must become current when the live {kind} finishes.");
                    RequireCameraOrientation(controller.OverviewCameraForCheck.GlobalTransform.Basis,
                        after.DownDistance.AttackSign, $"PostLive{kind}NextCamera");
                    sawKickoffResolve |= kind == KickKind.Kickoff;
                    sawPuntResolve |= kind == KickKind.Punt;
                    sawPlaceKickResolve |= kind is KickKind.FieldGoal or KickKind.ExtraPoint;
                    continue;
                }

                if (controller.Match.CurrentKickoff is { ElapsedTicks: 0 })
                {
                    Require(controller.IsPresentingKickForCheck, "Kickoff presentation must start on release.");
                    for (int frame = 0; frame < 1600 && controller.IsPresentingKickForCheck; frame++)
                    {
                        controller.StepKickPresentationForCheck(StepDt);
                    }

                    ExhibitionSnapshot after = controller.Match.Snapshot;
                    Require(!controller.IsPresentingKickForCheck && (after.LastKick?.Kind == KickKind.Kickoff ||
                        after.Phase == ExhibitionPhase.PenaltyEnforcement),
                        "Kickoff playback must hand off at the committed outcome or penalty election.");
                    Require(controller.OverviewCameraForCheck.Current,
                        "Overview camera must become current when kickoff presentation finishes.");
                    RequireCameraOrientation(controller.OverviewCameraForCheck.GlobalTransform.Basis,
                        after.DownDistance.AttackSign, "PostKickoffNextCamera");
                    sawKickoffResolve = true;
                    continue;
                }

                if (commit.Play?.Kick is { } kick)
                {
                    if (kick.Kind == KickKind.Kickoff)
                    {
                        Require(!controller.IsPresentingKickForCheck, "Kickoff enforcement must not replay the kick.");
                        continue;
                    }

                    Require(controller.IsPresentingKickForCheck,
                        $"Kick presentation must start when {kick.Kind} commits.");
                    Require(commit.After.LastKick == kick,
                        "Published LastKick snapshot must agree with the committed kick outcome.");

                    // Step kick presentation at 60Hz until completion -> triggers FinishKickPresentation & next camera init.
                    for (int frame = 0; frame < 600 && controller.IsPresentingKickForCheck; frame++)
                    {
                        controller.StepKickPresentationForCheck(StepDt);
                    }

                    Require(!controller.IsPresentingKickForCheck,
                        $"Kick presentation for {kick.Kind} must complete cleanly.");

                    if (kick.Kind is KickKind.FieldGoal or KickKind.ExtraPoint && !sawPlaceKickResolve)
                    {
                        sawPlaceKickResolve = true;
                        bool expectedGood = kick.ResultKind == KickResultKind.Good;
                        ExhibitionEventKind expectedKind = kick.Kind == KickKind.FieldGoal
                            ? (expectedGood ? ExhibitionEventKind.FieldGoalGood : ExhibitionEventKind.FieldGoalMissed)
                            : (expectedGood ? ExhibitionEventKind.ExtraPointGood : ExhibitionEventKind.ExtraPointMissed);
                        Require(commit.Events.Any(e => e.Kind == expectedKind),
                            $"Committed events must agree with authoritative {kick.Kind} result ({kick.ResultKind}).");

                        if (commit.After.DownDistance.IsKickoff)
                        {
                            Require(controller.OverviewCameraForCheck.Current,
                                "Overview camera must initialize cleanly during post-FG/PAT transition.");
                            Require(controller.KickPresentationForCheck is null || !controller.KickPresentationForCheck.Showing,
                                "Completed FG/PAT actors must hide before the next kickoff preview.");
                        }
                        else if (commit.After.Phase == ExhibitionPhase.PlaySelection)
                        {
                            Require(controller.OverviewCameraForCheck.Current,
                                "Overview camera must initialize cleanly after a missed FG.");
                            RequireCameraOrientation(controller.OverviewCameraForCheck.GlobalTransform.Basis,
                                commit.After.DownDistance.AttackSign, "PostMissedFgNextCamera");
                        }
                    }
                }
            }

            Require(sawKickoffResolve, "AI verification match must resolve at least one kickoff.");
            Require(sawPuntResolve, "AI verification match must resolve at least one live punt.");
            Require(sawPlaceKickResolve, "AI verification match must resolve at least one live FG/PAT.");
            GD.Print($"OPENGRIDIRON_LIVE_KICK_VIEW_OWNERSHIP_OK views={string.Join(',', liveKickViews)}");
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    private static void CheckKickoffHudTiming(Node3D host, ExhibitionConfig baseConfig)
    {
        KickIntent[] scenarios =
        [
            new(KickKind.Kickoff, 0.50f, 0, MathF.PI / 4),
            new(KickKind.Kickoff, 0.88f, 0, 0.52f),
            new(KickKind.Kickoff, 1f, 0, MathF.PI / 4),
            new(KickKind.Kickoff, 1f, 0.6f, MathF.PI / 4)
        ];
        ExhibitionConfig config = baseConfig with { HomeControl = ControlMode.Human, AwayControl = ControlMode.Human, Seed = 88 };
        foreach (KickIntent intent in scenarios)
        {
            var controller = new ExhibitionController(config);
            host.AddChild(controller);
            try
            {
                controller.AdvanceOneTickPresentingForCheck();
                Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                    tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive), "Kickoff HUD fixture needs a coin toss.");
                controller.AdvanceOneTickPresentingForCheck();
                controller.AdvanceOneTickPresentingForCheck();
                for (int tick = 0; tick < 600 &&
                    controller.Match.Snapshot.Phase is not (ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap); tick++)
                {
                    controller.AdvanceOneTickPresentingForCheck();
                }

                ExhibitionSnapshot set = controller.Match.Snapshot;
                int initial = set.GameClock.RemainingTicks;
                RequireClockLabel(controller, initial);
                var panel = (PanelContainer)controller.Hud.FindChild("PenaltyFlagBanner", owned: false)!;
                Require(controller.TrySubmitGameCommand(set.KickingTeam!.Value, ExhibitionCommandKind.KickIntent,
                    kick: intent), "Kickoff HUD fixture needs an admitted kick.");
                controller.AdvanceOneTickPresentingForCheck();
                Require(controller.IsPresentingKickForCheck, "Kickoff HUD check requires live presentation.");
                ExhibitionKickPresentation view = controller.KickPresentationForCheck!;
                int setupFrames = controller.Match.Snapshot.KickLive is { ElapsedTicks: 0 } ? 1 : 0;
                int? start = null;
                int? whistle = null;
                int flagShows = 0;
                bool wasVisible = false;
                bool sawClockTick = false;
                KickResultKind result = KickResultKind.None;
                for (int i = 0; i < 1600 && controller.IsPresentingKickForCheck; i++)
                {
                    controller.StepKickPresentationForCheck(StepDt);
                    Require(!view.Playing || view.Live,
                        "A committed live kickoff must never restart the scripted kick presentation after the whistle.");
                    if ((controller.Match.Snapshot.KickLive ?? view.LastLiveSnapshotForCheck) is not { } live)
                    {
                        break;
                    }

                    GameClockState clock = controller.Match.Snapshot.GameClock;
                    if (live.ElapsedTicks == 0)
                    {
                        setupFrames++;
                    }

                    bool fielded = live.Phase == KickLivePhase.Return && live.Ball.Carrier is not null;
                    if (fielded)
                    {
                        start ??= live.ElapsedTicks;
                    }
                    else if (live.Outcome is null)
                    {
                        Require(view.BallPositionForCheck.IsEqualApprox(PracticeField.Point(live.Ball.PositionMeters)),
                            "Untouched live kickoff ball must render at the committed flight point.");
                    }

                    Require(clock.RemainingTicks <= initial, "The kickoff HUD clock cannot gain time.");
                    Require(clock.Running == (fielded && live.Outcome is null), "Kickoff clock must run only during the return.");
                    RequireClockLabel(controller, clock.RemainingTicks);
                    sawClockTick |= fielded && clock.RemainingTicks < initial;

                    if (live.Outcome is not { } outcome)
                    {
                        Require(!panel.Visible && !view.OutcomeVisible, "Kickoff flags and results must stay hidden through flight and return.");
                        continue;
                    }

                    result = outcome.ResultKind;
                    whistle ??= live.ElapsedTicks;
                    Require(live.Phase == KickLivePhase.Dead && live.Outcome is not null,
                        "The dead-ball hold must stop gameplay ticks and show the result.");
                    bool penalized = outcome.ResultKind is KickResultKind.OutOfBounds or KickResultKind.ShortOfLandingZone;
                    Require(panel.Visible == penalized, "Only a qualifying kickoff foul should show the flag HUD.");
                    if (penalized)
                    {
                        string expected = ExhibitionResultCueProjector.FormatPenaltyName(
                            outcome.ResultKind == KickResultKind.OutOfBounds
                                ? PenaltyKind.KickoffOutOfBounds : PenaltyKind.KickoffShortOfLandingZone);
                        string title = controller.Hud.PenaltyTitleForCheck;
                        Require(title.Contains(expected, StringComparison.Ordinal),
                            $"The flag HUD must name the committed foul ('{title}', expected '{expected}').");
                    }

                    flagShows += panel.Visible && !wasVisible ? 1 : 0;
                    wasVisible = panel.Visible;
                }

                Require(!controller.IsPresentingKickForCheck && whistle.HasValue && setupFrames >= 1,
                    "Kickoff playback must include setup and reach the whistle and camera handoff.");
                Require(start is not null || !sawClockTick, "The HUD clock may tick only after the return begins.");
                Require(flagShows <= 1, "A kickoff flag must not repeat.");
                RequireClockLabel(controller, controller.Match.Snapshot.GameClock.RemainingTicks);
                GD.Print($"OPENGRIDIRON_KICKOFF_HUD_OK result={result} setup_frames={setupFrames} fielded={start} whistle={whistle} flags={flagShows}");
            }
            finally
            {
                host.RemoveChild(controller);
                controller.QueueFree();
            }
        }
    }

    private static void RequireClockLabel(ExhibitionController controller, int remainingTicks)
    {
        int seconds = (remainingTicks + ExhibitionMatch.TickRateHz - 1) / ExhibitionMatch.TickRateHz;
        string label = FormattableString.Invariant($"Q1  {seconds / 60:00}:{seconds % 60:00}");
        Require(controller.Hud.ScoreboardSummary.Contains(label, StringComparison.Ordinal),
            $"Kickoff scoreboard must display {label}, got {controller.Hud.ScoreboardSummary}.");
    }

    /// <summary>
    /// A punt from deep in its own end keeps the setup lens in front of the kicking end line (never behind its own
    /// goalpost) with the punter and the snap in shot; a punt from the field of play keeps the centred setup lens.
    /// </summary>
    private static void CheckDeepPuntSetupClearsGoalpost()
    {
        var rules = new RulesetDefinition();
        float endLine = (float)FieldDimensions.Reference.EndLineXMeters;
        float goalLine = (float)FieldDimensions.Reference.GoalLineXMeters;
        foreach (int dir in new[] { 1, -1 })
        {
            foreach (float yards in new[] { 2f, 5f, 8f, 11f, 15f, 20f, 25f, 35f })
            {
                float line = dir * (-goalLine + yards * (float)FootballUnits.MetersPerYard);
                FieldPoint origin = ExhibitionKickPresentation.Origin(KickKind.Punt, line, dir);
                var landing = new FieldPoint(line + dir * 40f, 0f, 0.12f);
                KickCameraPose setup = ExhibitionKickPresentation.SolveCameraPose(
                    KickKind.Punt, dir, origin, origin, null, landing, landing, KickResultKind.Returned,
                    0f, 4.2f, 1f, rules.CrossbarHeightMeters, rules.WidthMeters * 0.5f, Aspect16x9);
                string stage = string.Create(CultureInfo.InvariantCulture, $"DeepPunt_dir{dir}_own{yards:F0}");
                Require(-setup.Position.X * dir <= endLine - ExhibitionKickPresentation.KickingEndLineMarginMeters + 0.01f,
                    $"The punt setup lens must stay in front of the kicking end line ({stage}, x={setup.Position.X:F2}).");
                RequireInFrame(setup, PracticeField.Point(origin) with { Y = 0.9f }, Aspect16x9, 0.92f, 0.9f, $"{stage}_Punter");
                RequireInFrame(setup, PracticeField.Point(new FieldPoint(line, 0f, 0.5f)), Aspect16x9, 0.92f, 0.9f,
                    $"{stage}_Snap");
                if (yards >= 25f)
                {
                    Require(MathF.Abs(setup.Position.Z) < 0.01f, $"A punt from the field keeps the centred setup lens ({stage}).");
                }
            }
        }
    }

    private static void RequireInFrame(in KickCameraPose pose, Vector3 worldPoint, float aspect,
        float maxNdcX, float maxNdcY, string label)
    {
        Require(ExhibitionKickPresentation.TryProjectToNdc(pose, worldPoint, aspect, out Vector2 ndc, out float depth),
            $"Subject '{label}' must be in front of the kick camera (depth={depth:F2}).");
        Require(MathF.Abs(ndc.X) <= maxNdcX && MathF.Abs(ndc.Y) <= maxNdcY,
            string.Create(CultureInfo.InvariantCulture,
                $"Subject '{label}' fell outside kick viewport margin (ndc=({ndc.X:F2}, {ndc.Y:F2}), limit=({maxNdcX:F2}, {maxNdcY:F2}))."));
    }

    private static void RequireCameraOrientation(Basis cameraBasis, int expectedDirection, string stage)
    {
        MoveIntent forward = PracticeInput.CameraRelative(new Vector2(0f, 1f), cameraBasis, sprint: false, keepFacing: false);
        MoveIntent right = PracticeInput.CameraRelative(new Vector2(1f, 0f), cameraBasis, sprint: false, keepFacing: false);
        Require(forward.Longitudinal * expectedDirection > 0.98f && MathF.Abs(forward.Lateral) < 0.05f,
            string.Create(CultureInfo.InvariantCulture,
                $"Camera-relative forward must push toward {expectedDirection} at '{stage}' (move=({forward.Longitudinal:F2}, {forward.Lateral:F2}))."));
        Require(right.Lateral * -expectedDirection > 0.98f && MathF.Abs(right.Longitudinal) < 0.05f,
            string.Create(CultureInfo.InvariantCulture,
                $"Camera-relative right must push screen-right at '{stage}' (move=({right.Longitudinal:F2}, {right.Lateral:F2}))."));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

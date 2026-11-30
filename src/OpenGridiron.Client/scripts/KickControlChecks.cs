// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Teams;
using FieldPoint = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Headless evidence that special-teams views and controls agree on screen. For kickoffs, punts, field goals and
/// tries kicked toward either end, with the human on either unit, the live kick camera must stay the rendered
/// camera, sit behind the kicker facing the target, put the aim and stick-right on screen-right, and keep a held
/// stick continuous through the kicker-to-returner camera turn before stick-up means "away from the camera" again.
/// </summary>
internal static class KickControlChecks
{
    private const float StepDt = 1f / ExhibitionMatch.TickRateHz;
    private const float Aspect = 16f / 9f;
    private static readonly KickKind[] Kinds = [KickKind.Kickoff, KickKind.Punt, KickKind.FieldGoal, KickKind.ExtraPoint];

    public static void Run(Node3D host, ExhibitionSnapshot baseSnapshot)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(baseSnapshot);
        CheckCameraFieldAxes();

        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        TeamDefinition home = catalog.Teams[0];
        TeamDefinition away = catalog.Teams[1];
        var resolver = new SpecialTeamsResolver(
            baseSnapshot.Config.Ruleset,
            team => DepthChartResolver.SelectKickerPlayer(team == TeamSide.Home ? home : away).Kicker!,
            team => DepthChartResolver.SelectPunterPlayer(team == TeamSide.Home ? home : away).Kicker!);

        int liveCases = 0;
        foreach (KickKind kind in Kinds)
        {
            foreach (int dir in new[] { 1, -1 })
            {
                ExhibitionSnapshot snapshot = KickSnapshot(baseSnapshot, kind, dir);
                CheckAimOnScreen(host, snapshot, resolver, kind, dir);
                foreach (bool humanKicking in new[] { true, false })
                {
                    CheckLiveViewAndControls(host, snapshot, home, away, kind, dir, humanKicking);
                    liveCases++;
                }
            }
        }

        GD.Print($"OPENGRIDIRON_KICK_CONTROL_CHECKS_OK live_cases={liveCases} aim_cases={Kinds.Length * 2} " +
            "camera_owned=True stick_matches_screen=True held_stick_continuous=True");
    }

    /// <summary>Camera-relative axes must hold for the near-level place-kick camera and for one pitched up.</summary>
    private static void CheckCameraFieldAxes()
    {
        foreach (float pitch in new[] { -0.9f, -0.12f, 0f, 0.15f })
        {
            foreach (int dir in new[] { 1, -1 })
            {
                Basis camera = Transform3D.Identity
                    .LookingAt(new Vector3(dir * MathF.Cos(pitch), MathF.Sin(pitch), 0f), Vector3.Up).Basis;
                MoveIntent up = PracticeInput.CameraRelative(new Vector2(0f, 1f), camera, false, false);
                MoveIntent right = PracticeInput.CameraRelative(new Vector2(1f, 0f), camera, false, false);
                Require(up.Longitudinal * dir > 0.99f && MathF.Abs(up.Lateral) < 0.01f,
                    Invariant($"Stick-up must push away from a camera pitched {pitch:F2} rad (dir={dir}): {up}."));
                Require(right.Lateral * -dir > 0.99f && MathF.Abs(right.Longitudinal) < 0.01f,
                    Invariant($"Stick-right must push screen-right for a camera pitched {pitch:F2} rad (dir={dir}): {right}."));
            }
        }

        // Straight overhead with screen-up toward +X keeps its existing mapping.
        Basis overhead = Transform3D.Identity.LookingAt(Vector3.Down, new Vector3(1f, 0f, 0f)).Basis;
        MoveIntent overheadUp = PracticeInput.CameraRelative(new Vector2(0f, 1f), overhead, false, false);
        Require(overheadUp.Longitudinal > 0.99f, $"An overhead camera must keep stick-up toward screen-up: {overheadUp}.");
    }

    private static void CheckAimOnScreen(Node3D host, ExhibitionSnapshot snapshot, SpecialTeamsResolver resolver,
        KickKind kind, int dir)
    {
        // The meter's stick-right and stick-left nudges, held for half a second.
        float rightAim = ExhibitionKickMeter.NudgeAim(0f, 1f, 0.5f);
        float leftAim = ExhibitionKickMeter.NudgeAim(0f, -1f, 0.5f);
        Require(rightAim < 0f && leftAim > 0f, "Meter aim nudges must move off center in opposite directions.");

        var scene = new Node3D { Name = "KickAimScreenCheck" };
        host.AddChild(scene);
        var view = new ExhibitionKickPresentation(scene, TeamSide.Home, Colors.Blue, Colors.Red);
        try
        {
            view.Preview(snapshot, kind);
            float ndcLeft = AimEndNdcX(view, resolver, snapshot, kind, dir, leftAim);
            float ndcCenter = AimEndNdcX(view, resolver, snapshot, kind, dir, 0f);
            float ndcRight = AimEndNdcX(view, resolver, snapshot, kind, dir, rightAim);
            Require(ndcRight > ndcCenter + 0.02f && ndcCenter > ndcLeft + 0.02f,
                Invariant($"{kind} dir={dir}: stick-right aim must land screen-right of center and stick-left screen-left (ndc left={ndcLeft:F3}, center={ndcCenter:F3}, right={ndcRight:F3})."));
        }
        finally
        {
            view.Free();
            host.RemoveChild(scene);
            scene.QueueFree();
        }
    }

    private static float AimEndNdcX(ExhibitionKickPresentation view, SpecialTeamsResolver resolver,
        ExhibitionSnapshot snapshot, KickKind kind, int dir, float aim)
    {
        var intent = new KickIntent(kind, 0.85f, aim, 0.56f);
        KickPreviewSnapshot preview = resolver.Preview(new KickResolutionContext(snapshot, TeamSide.Home, dir, intent, 0));
        view.ShowAimGuide(preview, onTarget: true);
        FieldPoint end = view.AimGuideEndForCheck ??
            throw new InvalidOperationException($"{kind} dir={dir}: the aim guide did not publish an end point.");
        Vector3 world = PracticeField.Point(end with { Z = 0f });
        Require(ExhibitionKickPresentation.TryProjectToNdc(view.CurrentCameraPose, world, Aspect, out Vector2 ndc, out _),
            $"{kind} dir={dir}: the aim target must be in front of the kick camera.");
        return ndc.X;
    }

    private static void CheckLiveViewAndControls(Node3D host, ExhibitionSnapshot snapshot, TeamDefinition kickingTeam,
        TeamDefinition receivingTeam, KickKind kind, int dir, bool humanKicking)
    {
        string label = $"{kind} dir={dir} user={(humanKicking ? "kicking" : "receiving")}";
        bool returnKick = kind is KickKind.Kickoff or KickKind.Punt;
        LiveScript script = LiveScript.Create(snapshot, kind, dir, humanKicking);

        var scene = new Node3D { Name = "KickControlCheck" };
        host.AddChild(scene);
        Camera3D? previousCamera = host.GetViewport().GetCamera3D();
        var view = new ExhibitionKickPresentation(scene, TeamSide.Home, Colors.Blue, Colors.Red);
        try
        {
            view.SetRosterTeams(kickingTeam, receivingTeam, humanKicking, !humanKicking);
            view.BeginLive(snapshot, script.Frames[0], kind);

            // The live play world is built after the kick view and its follow camera enters the tree as current.
            var competingCamera = new Camera3D { Name = "CompetingFollowCamera", Current = true };
            scene.AddChild(competingCamera);
            Require(host.GetViewport().GetCamera3D() == competingCamera,
                $"{label}: the competing follow camera must claim the viewport for this check to be meaningful.");

            var stabilizer = new CameraRelativeInputStabilizer();
            var stickUp = new Vector2(0f, 1f);
            Vector2? previousHeld = null;
            bool sawSwing = false;
            int releaseFrame = script.Frames.Length - 30;
            for (int i = 1; i < script.Frames.Length; i++)
            {
                KickLiveSnapshot current = script.Frames[i];
                view.PresentLive(current, script.Frames[i - 1], StepDt);
                Require(view.Camera.Current && host.GetViewport().GetCamera3D() == view.Camera,
                    $"{label} tick {i}: the special-teams camera must stay the rendered live kick view.");

                CameraInputFrame frame = view.InputFrame;
                Require(frame.LiveBasis.Z.Dot(view.Camera.GlobalBasis.Z) > 0.999f,
                    $"{label} tick {i}: movement must resolve against the rendered kick camera.");
                sawSwing |= frame.SwingActive;

                if (i == 1)
                {
                    CheckSetupView(view, script, label, dir);
                    CheckStickOnScreen(view, frame.LiveBasis, script.Probe(current), label + " setup");
                }

                Vector2 stick = i < releaseFrame ? stickUp : i == releaseFrame ? Vector2.Zero : stickUp;
                MoveIntent move = stabilizer.Resolve(stick, frame, sprint: false, keepFacing: false);
                if (stick == Vector2.Zero)
                {
                    previousHeld = null;
                    continue;
                }

                var field = new Vector2(move.Longitudinal, move.Lateral);
                if (i < releaseFrame)
                {
                    // A stick held from the snap keeps driving the same field direction through the camera turn.
                    Require(field.X * dir > 0.9f,
                        Invariant($"{label} tick {i}: a held stick-up must keep pushing downfield (move={field})."));
                }

                if (previousHeld is { } before)
                {
                    float jump = MathF.Abs(before.AngleTo(field));
                    Require(jump < 0.15f,
                        Invariant($"{label} tick {i}: a held stick must not jump direction ({jump:F3} rad)."));
                }

                previousHeld = field;
            }

            Require(sawSwing == returnKick,
                $"{label}: only kickoffs and punts may turn the camera toward the returner (swing={sawSwing}).");
            KickCameraPose final = view.CurrentCameraPose;
            int finalFacing = returnKick ? -dir : dir;
            Vector2 forward = FieldForward(final.Basis);
            Require(forward.X * finalFacing > 0.8f,
                Invariant($"{label}: the settled view must face {finalFacing} (forward={forward})."));

            // After release and a fresh press, stick-up is away from the camera now on screen.
            MoveIntent fresh = stabilizer.Resolve(stickUp, view.InputFrame, sprint: false, keepFacing: false);
            var freshField = new Vector2(fresh.Longitudinal, fresh.Lateral);
            Require(freshField.X * finalFacing > 0.8f && freshField.Dot(forward.Normalized()) > 0.95f,
                Invariant($"{label}: a fresh stick-up must push away from the settled camera (move={freshField})."));
            // A place-kick camera follows the ball past the kicker, so probe the framed spot there instead.
            FieldPoint settledProbe = returnKick
                ? script.Probe(script.Frames[^1])
                : new FieldPoint(final.LookTarget.X, -final.LookTarget.Z, 0f);
            CheckStickOnScreen(view, view.InputFrame.LiveBasis, settledProbe, label + " settled");
        }
        finally
        {
            view.Free();
            host.RemoveChild(scene);
            scene.QueueFree();
            previousCamera?.MakeCurrent();
        }
    }

    private static void CheckSetupView(ExhibitionKickPresentation view, LiveScript script, string label, int dir)
    {
        KickCameraPose pose = view.CurrentCameraPose;
        Vector3 origin = PracticeField.Point(script.Origin);
        Require((pose.Position.X - origin.X) * dir < -5f,
            Invariant($"{label}: the setup camera must sit behind the kicker (camera x={pose.Position.X:F1}, kick x={origin.X:F1})."));
        Vector2 forward = FieldForward(pose.Basis);
        Require(forward.X * dir > 0.9f, Invariant($"{label}: the setup camera must look toward the target (forward={forward})."));
        Require(ExhibitionKickPresentation.TryProjectToNdc(pose, PracticeField.Point(script.Target), Aspect, out _, out _),
            $"{label}: the kick target must be in front of the setup camera.");
    }

    /// <summary>Stick-right must move the probe right on screen and stick-up must move it up.</summary>
    private static void CheckStickOnScreen(ExhibitionKickPresentation view, Basis inputBasis, FieldPoint probe, string label)
    {
        KickCameraPose pose = view.CurrentCameraPose;
        Vector2 start = ProjectGround(pose, probe, label);
        MoveIntent right = PracticeInput.CameraRelative(new Vector2(1f, 0f), inputBasis, false, false);
        MoveIntent up = PracticeInput.CameraRelative(new Vector2(0f, 1f), inputBasis, false, false);
        Vector2 rightNdc = ProjectGround(pose, probe + new FieldPoint(right.Longitudinal, right.Lateral, 0f) * 2f, label);
        Vector2 upNdc = ProjectGround(pose, probe + new FieldPoint(up.Longitudinal, up.Lateral, 0f) * 2f, label);
        Vector2 rightDelta = rightNdc - start;
        Vector2 upDelta = upNdc - start;
        Require(rightDelta.X > 0.005f && rightDelta.X > MathF.Abs(rightDelta.Y),
            Invariant($"{label}: stick-right must move the player screen-right (ndc delta={rightDelta})."));
        // Straight away from the camera rises on screen and converges toward the vanishing point, never away from it.
        Require(upDelta.Y > 0.001f && upDelta.X * start.X <= 1e-4f,
            Invariant($"{label}: stick-up must move the player up the screen, away from the camera (ndc start={start}, delta={upDelta})."));
    }

    private static Vector2 ProjectGround(in KickCameraPose pose, FieldPoint point, string label)
    {
        Require(ExhibitionKickPresentation.TryProjectToNdc(pose, PracticeField.Point(point with { Z = 0f }), Aspect,
                out Vector2 ndc, out _),
            $"{label}: the controlled player must be in front of the camera.");
        return ndc;
    }

    private static Vector2 FieldForward(Basis basis)
    {
        Vector3 forward = -basis.Z;
        return new Vector2(forward.X, -forward.Z).Normalized();
    }

    private static ExhibitionSnapshot KickSnapshot(ExhibitionSnapshot baseSnapshot, KickKind kind, int dir)
    {
        DownDistanceState down = kind switch
        {
            KickKind.Kickoff => baseSnapshot.DownDistance with { IsKickoff = true, IsTryAttempt = false, AttackSign = -dir },
            KickKind.Punt => baseSnapshot.DownDistance with
            {
                Down = 4,
                IsKickoff = false,
                IsTryAttempt = false,
                AttackSign = dir,
                LineOfScrimmageYardsFromOwnGoal = 35
            },
            KickKind.FieldGoal => baseSnapshot.DownDistance with
            {
                Down = 4,
                IsKickoff = false,
                IsTryAttempt = false,
                AttackSign = dir,
                LineOfScrimmageYardsFromOwnGoal = 72
            },
            _ => baseSnapshot.DownDistance with
            {
                Down = 0,
                IsKickoff = false,
                IsTryAttempt = true,
                AttackSign = dir,
                LineOfScrimmageYardsFromOwnGoal = 85
            }
        };
        return baseSnapshot with
        {
            Phase = ExhibitionPhase.LivePlay,
            ActivePlaySnapshot = null,
            Possession = kind == KickKind.Kickoff ? TeamSide.Away : TeamSide.Home,
            KickingTeam = TeamSide.Home,
            DownDistance = down
        };
    }

    /// <summary>A synthetic committed live kick: setup, a ballistic flight, then a return (or a dead place kick).</summary>
    private sealed record LiveScript(KickLiveSnapshot[] Frames, FieldPoint Origin, FieldPoint Target, EntityId Controlled)
    {
        public FieldPoint Probe(KickLiveSnapshot frame) =>
            frame.Players.Players.First(player => player.EntityId == Controlled).PositionMeters;

        public static LiveScript Create(ExhibitionSnapshot snapshot, KickKind kind, int dir, bool humanKicking)
        {
            float yard = (float)FootballUnits.MetersPerYard;
            float line = ExhibitionKickPresentation.IsTee(kind)
                ? (snapshot.Config.Ruleset.KickoffSpotYards - 50) * yard * dir
                : ExhibitionHuddleTransition.LineX(snapshot.DownDistance);
            FieldPoint origin = ExhibitionKickPresentation.Origin(kind, line, dir);
            bool returnKick = kind is KickKind.Kickoff or KickKind.Punt;
            float endLine = (float)FieldDimensions.Reference.EndLineXMeters;
            float targetX = returnKick
                ? Math.Clamp(origin.X + dir * (kind == KickKind.Kickoff ? 55f : 40f), -endLine + 3f, endLine - 3f)
                : dir * (endLine + 4f);
            var target = new FieldPoint(targetX, 0f, 0f);
            float hang = kind switch { KickKind.Kickoff => 3.6f, KickKind.Punt => 4.1f, _ => 2.0f };
            const int setupTicks = 12;
            int flightTicks = (int)MathF.Round(hang * ExhibitionMatch.TickRateHz);
            int afterTicks = returnKick ? 150 : 45;

            // Kicking unit: entity 1 kicks, 2-11 cover. Receiving unit: entity 22 returns, the rest block or rush.
            var controlled = new EntityId(humanKicking ? (returnKick ? 6 : 1) : (returnKick ? 22 : 14));
            float vx = (targetX - origin.X) / hang;
            float vz = (0.5f * 9.81f * hang * hang - origin.Z) / hang;
            var frames = new List<KickLiveSnapshot>();
            int total = setupTicks + flightTicks + afterTicks;
            for (int tick = 0; tick <= total; tick++)
            {
                float flight = Math.Clamp((tick - setupTicks) * StepDt, 0f, hang);
                float returned = Math.Max(0f, (tick - setupTicks - flightTicks) * StepDt);
                KickLivePhase phase = tick < setupTicks ? KickLivePhase.Setup
                    : tick < setupTicks + flightTicks ? KickLivePhase.Flight
                    : returnKick ? KickLivePhase.Return : KickLivePhase.Flight;
                FieldPoint returner = target + new FieldPoint(-dir * 6.5f * returned, 0f, 0f);
                var players = new PlayerSnapshot[22];
                for (int index = 0; index < 22; index++)
                {
                    bool kicking = index < 11;
                    FieldPoint position;
                    FieldPoint velocity;
                    if (index == 0)
                    {
                        position = origin with { X = origin.X - dir * 1.2f, Z = 0f };
                        velocity = FieldPoint.Zero;
                    }
                    else if (kicking)
                    {
                        // Coverage runs downfield but stays short of the returner it is chasing.
                        float run = returnKick ? Math.Max(0f, (tick - setupTicks) * StepDt) * 6f : 0f;
                        float chase = Math.Min(run - 0.8f, (returner.X - line) * dir - 5f);
                        position = new FieldPoint(line + dir * chase, (index - 5.5f) * 3.2f, 0f);
                        velocity = new FieldPoint(returnKick && tick >= setupTicks ? dir * 6f : 0f, 0f, 0f);
                    }
                    else if (index == 21 && returnKick)
                    {
                        position = returner;
                        velocity = new FieldPoint(returned > 0f ? -dir * 6.5f : 0f, 0f, 0f);
                    }
                    else
                    {
                        float depth = returnKick ? 12f + (index - 11) * 2.4f : 1.2f;
                        position = new FieldPoint(line + dir * depth, (index - 16f) * 3.0f, 0f);
                        velocity = FieldPoint.Zero;
                    }

                    position.X = Math.Clamp(position.X, -endLine + 0.5f, endLine - 0.5f);
                    players[index] = new PlayerSnapshot(new EntityId(index + 1), new PlayerId(index + 1),
                        new TeamId(kicking ? 1 : 2), position, velocity, headingRadians: dir > 0 ? 0 : -Math.PI);
                }

                bool caught = returnKick && tick >= setupTicks + flightTicks;
                bool inFlight = tick >= setupTicks && !caught && flight < hang;
                FieldPoint ballPosition = tick < setupTicks ? origin
                    : caught ? returner + new FieldPoint(0f, 0.2f, 1.1f)
                    : new FieldPoint(origin.X + vx * flight, 0f,
                        Math.Max(0.1f, origin.Z + vz * flight - 0.5f * 9.81f * flight * flight));
                FieldPoint ballVelocity = inFlight ? new FieldPoint(vx, 0f, vz - 9.81f * flight) : FieldPoint.Zero;
                var ball = new KickBallSnapshot(ballPosition, ballVelocity, inFlight,
                    caught ? new EntityId(22) : null);
                var live = new KickLiveSnapshot(
                    new MatchSnapshot(snapshot.MatchId, new SimulationTick(1000 + tick), players),
                    ball, phase, tick, ControlledPlayer: controlled)
                { Kind = kind };
                live.Validate();
                frames.Add(live);
            }

            return new LiveScript([.. frames], origin, target, controlled);
        }
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using NumericsQuaternion = System.Numerics.Quaternion;
using NumericsVector2 = System.Numerics.Vector2;
using NumericsVector3 = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Headless M2 client check. It drives the real PassingDrill authority, compares replay
/// transcripts and verifies presentation-only mappings; it never invents an outcome.
/// </summary>
internal static class PassingChecks
{
    private const int MaximumSnapTicks = 240;
    private const int MaximumPassTicks = 600;

    public static void Run(PassingPractice practice, PassingView view, PassingSetup setup, bool requireRig,
        bool requireM2)
    {
        CheckInputs();
        CheckVisualMath();
        CheckRoutes(setup.Options);
        CheckCommandRejections(setup.Options);
        Transcript first = Execute(setup.Options);
        Transcript second = Execute(setup.Options);
        CheckTranscript(first, second);
        CheckControls(practice);
        CheckView(practice, view, requireRig, requireM2, first);
        GD.Print(FormattableString.Invariant($"OPENGRIDIRON_PASSING_TICKS snap={first.SnapTick} release={first.ReleaseTick} end={first.EndTick} outcome={first.Outcome} events={first.Events}"));
    }

    private static void CheckInputs()
    {
        Require(PassingControls.ReceiverAtSlot(1) == new PlayerId(3), "Receiver slot 1 maps to player 3.");
        Require(PassingControls.ReceiverAtSlot(5) == new PlayerId(7), "Receiver slot 5 maps to player 7.");
        Require(PassingControls.Receivers(3).Count == 1 && PassingControls.Receivers(5).Count == 3 &&
            PassingControls.Receivers(22).Count == 5, "Receiver count is bounded at five.");
        Require(PassingControls.NextCamera(PassingCameraMode.Follow) == PassingCameraMode.Overhead &&
            PassingControls.NextCamera(PassingCameraMode.Overhead) == PassingCameraMode.Ball &&
            PassingControls.NextCamera(PassingCameraMode.Ball) == PassingCameraMode.Follow, "Camera cycle.");
        Require(PassingControls.NextDebug(PassingDebug.Off) == PassingDebug.Route &&
            PassingControls.NextDebug(PassingDebug.All) == PassingDebug.Off, "Debug cycle.");
        Require(PassingOptionsParser.NextStyle(PassStyle.Touch) == PassStyle.Bullet &&
            PassingOptionsParser.NextStyle(PassStyle.Bullet) == PassStyle.Lob &&
            PassingOptionsParser.NextStyle(PassStyle.Lob) == PassStyle.Touch, "Style cycle.");
        Require(PassingOptionsParser.Toggle(SnapStyle.Shotgun) == SnapStyle.UnderCenter &&
            PassingOptionsParser.Toggle(SnapStyle.UnderCenter) == SnapStyle.Shotgun, "Snap-style toggle.");
        NumericsVector2 clamp = PassingOptionsParser.ClampPlacement(new NumericsVector2(9, 9));
        Require(MathF.Abs(clamp.Length() - PassingOptionsParser.MaximumPlacementMeters) < 0.001f,
            "Placement is bounded to four meters.");
        Require(PassingOptionsParser.ClampPlacement(new NumericsVector2(float.NaN, 0)) == default,
            "Nonfinite placement becomes neutral.");
        Require(PassingControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.Space, Pressed = true }) ==
            PassingCommand.SnapOrThrow, "Keyboard snap/throw.");
        Require(PassingControls.CommandFor(new InputEventJoypadButton { ButtonIndex = JoyButton.A, Pressed = true }) ==
            PassingCommand.SnapOrThrow, "Gamepad snap/throw.");
        Require(PassingControls.CommandFor(new InputEventJoypadButton
        {
            ButtonIndex = JoyButton.DpadRight,
            Pressed = true
        }) == PassingCommand.NextReceiver, "Gamepad receiver cycle.");
        Require(PassingControls.CommandFor(new InputEventJoypadButton
        {
            ButtonIndex = JoyButton.Y,
            Pressed = true
        }) == PassingCommand.CycleStyle, "Gamepad style cycle.");
        Require(PassingControls.CommandFor(new InputEventJoypadButton
        {
            ButtonIndex = JoyButton.RightStick,
            Pressed = true
        }) == PassingCommand.Debug, "Gamepad debug toggle.");
    }

    private static void CheckVisualMath()
    {
        Require(Near(PassingVisualMath.ToGodot(NumericsQuaternion.Identity) * Vector3.Right, Vector3.Right),
            "Identity orientation preserves the simulation +X axis.");
        Require(Near(PassingVisualMath.BallLongAxis(NumericsQuaternion.Identity), Vector3.Right),
            "The GLB +Z long axis becomes simulation +X at identity.");
        var quarter = NumericsQuaternion.CreateFromAxisAngle(NumericsVector3.UnitZ, MathF.PI / 2);
        Require(Near(PassingVisualMath.ToGodot(quarter) * Vector3.Right, Vector3.Forward),
            "ADR-019 maps a simulation +Y long axis to Godot -Z.");
        Require(Near(PassingVisualMath.BallLongAxis(quarter), Vector3.Forward),
            "The model long-axis correction agrees with the ADR-019 rotation.");
        Require(PassingVisualMath.ToGodot(quarter).LengthSquared() is > 0.999f and < 1.001f,
            "The converted quaternion remains normalized.");
        Require(Near(PassingVisualMath.InterpolatePosition(Vector3.Zero, Vector3.One, 0.5f),
            new Vector3(0.5f, 0.5f, 0.5f)), "Ball position interpolation.");
        var godotQuarter = new Godot.Quaternion(quarter.X, quarter.Y, quarter.Z, quarter.W);
        Require(PassingVisualMath.InterpolateOrientation(Godot.Quaternion.Identity, godotQuarter, 0.5f)
            .LengthSquared() is > 0.999f and < 1.001f, "Ball orientation interpolation remains normalized.");
    }

    private static void CheckRoutes(PassingOptions options)
    {
        foreach (RouteKind route in Enum.GetValues<RouteKind>())
        {
            IReadOnlyList<NumericsVector2> points = PassingDrill.RouteWaypoints(route);
            Require(points.Count >= 2, $"{route} publishes a route polyline.");
            foreach (NumericsVector2 point in points)
            {
                Require(float.IsFinite(point.X) && float.IsFinite(point.Y) &&
                    MathF.Abs(point.X) < 80 && MathF.Abs(point.Y) < 40, $"{route} waypoints are finite and field-sized.");
            }

            IReadOnlyList<NumericsVector2> again = PassingDrill.RouteWaypoints(route);
            Require(points.SequenceEqual(again), $"{route} waypoints are stable.");
        }

        var five = options with { PrimaryRoute = RouteKind.Post, PlayerCount = 5 };
        Require(PassingDrill.RouteFor(five, new PlayerId(3)) == RouteKind.Post, "Primary receiver uses the selected route.");
        Require(PassingDrill.RouteFor(five, new PlayerId(4)) == RouteKind.Streak, "Second receiver uses Streak.");
        Require(PassingDrill.RouteFor(five, new PlayerId(5)) == RouteKind.Curl, "Third receiver uses Curl.");
        IReadOnlyList<NumericsVector2> right = PassingDrill.RouteWaypoints(RouteKind.Dig, 6);
        IReadOnlyList<NumericsVector2> left = PassingDrill.RouteWaypoints(RouteKind.Dig, -6);
        Require(right.Count == left.Count &&
            right.Zip(left).All(pair => pair.First.X == pair.Second.X && pair.First.Y == -pair.Second.Y),
            "The lateral route mirror matches the authority intent.");
    }

    private static void CheckCommandRejections(PassingOptions options)
    {
        using var runner = PassingDrill.Create(options);
        MatchSnapshot before = runner.Snapshot;
        CommandReceipt noTarget = runner.Submit(PracticeDrill.Controller, Command(runner, 1, 1,
            new BallIntent(BallActionKind.Pass)));
        Require(noTarget.Rejection == CommandRejection.Malformed, "A pass without a receiver or target is malformed.");
        CommandReceipt oversized = runner.Submit(PracticeDrill.Controller, Command(runner, 1, 1,
            new BallIntent(BallActionKind.Pass, new PlayerId(3), PlacementMeters: new NumericsVector2(5, 0))));
        Require(oversized.Rejection == CommandRejection.Malformed, "Placement beyond four meters is malformed.");
        CommandReceipt nonfinite = runner.Submit(PracticeDrill.Controller, Command(runner, 1, 1,
            new BallIntent(BallActionKind.Pass, new PlayerId(3), TargetMeters: new NumericsVector3(float.NaN, 0, 0))));
        Require(nonfinite.Rejection == CommandRejection.Malformed, "A nonfinite pass target is malformed.");
        Require(ReferenceEquals(before, runner.Snapshot), "Rejected commands do not mutate the committed snapshot.");
    }

    private static Transcript Execute(PassingOptions options)
    {
        using var runner = PassingDrill.Create(options);
        var steps = new List<StepResult>();
        MatchSnapshot initial = runner.Snapshot;
        Require(initial.Tick.Value == 0 && initial.Passing is not null, "Passing drill publishes tick-zero ball state.");
        CheckSnapshot(initial);

        var sequence = 1L;
        Require(runner.Submit(PracticeDrill.Controller,
            Command(runner, sequence, 1, BallIntent.Snap)).IsScheduled, "The snap command is admitted.");
        StepResult snapStep = runner.AdvanceOneTick();
        steps.Add(snapStep);
        int snapTick = (int)snapStep.Snapshot.Tick.Value;
        Require(snapStep.Events.Any(simulationEvent => simulationEvent.Kind == SimulationEventKind.SnapStarted),
            "The snap start is a committed event.");

        while (runner.Snapshot.Passing!.Ball.Phase is BallPhase.Ready or BallPhase.Snapping &&
            steps.Count < MaximumSnapTicks)
        {
            StepResult step = runner.AdvanceOneTick();
            steps.Add(step);
            CheckSnapshot(step.Snapshot);
        }

        Require(runner.Snapshot.Passing!.Ball.Phase == BallPhase.Possessed,
            $"The default snap must reach the QB; got {runner.Snapshot.Passing.Ball.Phase}.");
        Require(runner.Snapshot.Passing.Ball.Owner == PracticeDrill.Player, "The snap owner is the quarterback.");
        RequirePossessionOwner(runner.Snapshot);

        sequence++;
        long passTick = runner.Snapshot.Tick.Value + 1;
        Require(runner.Submit(PracticeDrill.Controller, Command(runner, sequence, passTick,
            new BallIntent(BallActionKind.Pass, new PlayerId(3), PassStyle.Touch))).IsScheduled,
            "The pass command is admitted.");
        StepResult firstPass = runner.AdvanceOneTick();
        steps.Add(firstPass);
        CheckSnapshot(firstPass.Snapshot);
        int releaseTick = firstPass.Events.Any(simulationEvent => simulationEvent.Kind == SimulationEventKind.PassReleased)
            ? (int)firstPass.Snapshot.Tick.Value
            : -1;

        while (runner.Snapshot.Passing!.Diagnostics.Outcome == PassOutcome.None &&
            runner.Snapshot.Tick.Value < passTick + MaximumPassTicks)
        {
            StepResult step = runner.AdvanceOneTick();
            steps.Add(step);
            CheckSnapshot(step.Snapshot);
            if (releaseTick < 0 && step.Events.Any(simulationEvent =>
                simulationEvent.Kind == SimulationEventKind.PassReleased))
            {
                releaseTick = (int)step.Snapshot.Tick.Value;
            }

            if (step.Events.Any(simulationEvent => simulationEvent.Kind == SimulationEventKind.PracticeRepEnded))
            {
                break;
            }
        }

        MatchSnapshot final = runner.Snapshot;
        CheckSnapshot(final);
        PassDiagnostics diagnostics = final.Passing!.Diagnostics;
        Require(releaseTick >= 0, "The pass produced a committed release.");
        Require(diagnostics.Outcome is PassOutcome.Caught or PassOutcome.Dropped or PassOutcome.Incomplete
            or PassOutcome.OutOfBounds, $"The pass produced a committed outcome; got {diagnostics.Outcome}.");
        if (diagnostics.Outcome == PassOutcome.Caught)
        {
            Require(steps.Any(step => step.Events.Any(simulationEvent =>
                simulationEvent.Kind == SimulationEventKind.CatchCompleted)),
                "A caught pass emits a committed catch event.");
            Require(final.Passing.Ball.Owner is null || final.Passing.Ball.Owner is { } owner &&
                owner.Value is >= 3 and <= 7, "A caught pass leaves the ball with an eligible receiver or a dead rep.");
            RequirePossessionOwner(final);
        }
        else
        {
            Require(final.Passing.Ball.Owner is null, "A failed pass has no possession owner.");
        }

        int eventCount = steps.Sum(step => step.Events.Count);
        return new Transcript(initial, steps, runner.ComputeStateHash(), snapTick, releaseTick,
            (int)final.Tick.Value, diagnostics.Outcome, eventCount);
    }

    private static void PresentTranscript(PassingView view, PassingPractice practice, Transcript transcript)
    {
        MatchSnapshot previous = transcript.Initial;
        var motions = new Dictionary<PlayerId, PracticeMotion>();
        foreach (StepResult step in transcript.Steps)
        {
            motions.Clear();
            for (int index = 0; index < step.Snapshot.Players.Count; index++)
            {
                PlayerSnapshot current = step.Snapshot.Players[index];
                PlayerSnapshot prior = index < previous.Players.Count ? previous.Players[index] : current;
                motions[current.PlayerId] = PracticeMotion.From(prior, current, 1.0 / 60.0,
                    PassingActor.PhysicalFor(current.PlayerId));
            }

            view.Commit(step, previous, motions);
            view.Present(previous, step.Snapshot, 1, motions, paused: false, practice.Style, practice.Placement,
                CommandRejection.None, "check");
            Require(view.Ball.Visible == (step.Snapshot.Passing is not null), "The ball visibility follows the snapshot.");
            Require(view.Ball.Root!.Position.IsFinite() && view.Ball.Root.Quaternion.LengthSquared() is > 0.99f and < 1.01f,
                "Every presented ball pose is finite and normalized.");
            previous = step.Snapshot;
        }

        Require(transcript.Steps.Count > 0 && view.Ball.Visible, "The transcript leaves a visible ball representation.");
    }

    private static void CheckTranscript(Transcript first, Transcript second)
    {
        Require(first.Initial.Tick == second.Initial.Tick &&
            first.Initial.Players.SequenceEqual(second.Initial.Players) &&
            Equals(first.Initial.Passing, second.Initial.Passing),
            "The same options initialize the same passing state.");
        Require(first.Steps.Count == second.Steps.Count, "The same inputs produce the same number of committed ticks.");
        for (int index = 0; index < first.Steps.Count; index++)
        {
            StepResult left = first.Steps[index];
            StepResult right = second.Steps[index];
            Require(left.Snapshot.Tick == right.Snapshot.Tick &&
                left.Snapshot.Players.SequenceEqual(right.Snapshot.Players) &&
                Equals(left.Snapshot.Passing, right.Snapshot.Passing) &&
                left.Events.SequenceEqual(right.Events) &&
                left.AppliedCommands.SequenceEqual(right.AppliedCommands),
                $"The same passing inputs diverged at transcript tick {index}.");
        }

        Require(first.Hash == second.Hash, "The same inputs reach the same canonical checkpoint hash.");
        Require(first.Outcome == second.Outcome && first.ReleaseTick == second.ReleaseTick,
            "The same inputs produce the same release and outcome.");
    }

    private static void CheckControls(PassingPractice practice)
    {
        IReadOnlyList<PlayerId> receivers = PassingControls.Receivers(practice.Setup.Options.PlayerCount);
        Require(receivers.Count > 0, "Passing drill exposes at least one receiver.");
        practice.ApplyForCheck(PassingCommand.Receiver1);
        Require(practice.SelectedReceiver == receivers[0].Value, "Receiver button selects the first receiver.");
        if (receivers.Count > 1)
        {
            practice.ApplyForCheck(PassingCommand.Receiver2);
            Require(practice.SelectedReceiver == receivers[1].Value, "Receiver button selects the second receiver.");
            practice.ApplyForCheck(PassingCommand.NextReceiver);
            Require(practice.SelectedReceiver == receivers[(2) % receivers.Count].Value, "Receiver cycle advances.");
        }

        PassStyle style = practice.Style;
        practice.ApplyForCheck(PassingCommand.CycleStyle);
        Require(practice.Style != style, "Style control changes the requested pass style.");
        practice.ApplyForCheck(PassingCommand.ResetPlacement);
        Require(practice.Placement == default, "Placement reset is neutral.");
        practice.ApplyForCheck(PassingCommand.PlacementRight);
        Require(practice.Placement.X > 0, "Placement control changes the requested offset.");
        practice.ApplyForCheck(PassingCommand.ResetPlacement);
        Require(practice.Placement == default, "Placement resets after adjustment.");

        RouteKind route = practice.Setup.Options.PrimaryRoute;
        practice.ApplyForCheck(PassingCommand.CycleRoute);
        Require(practice.Setup.Options.PrimaryRoute != route, "Route control changes the primary route.");
        Require(practice.Current.Tick.Value == 0, "Route changes rebuild tick zero.");
        SnapStyle snap = practice.Setup.Options.Snap;
        practice.ApplyForCheck(PassingCommand.ToggleSnapStyle);
        Require(practice.Setup.Options.Snap != snap, "Snap-style control changes the snap style.");
        Require(practice.Current.Tick.Value == 0, "Snap-style changes rebuild tick zero.");
        practice.ApplyForCheck(PassingCommand.Reset);
        Require(practice.Current.Tick.Value == 0, "Reset rebuilds tick zero.");
    }

    private static void CheckView(PassingPractice practice, PassingView view, bool requireRig, bool requireM2,
        Transcript transcript)
    {
        Require(view.Actors.Count == practice.Setup.Options.PlayerCount, "Every authoritative player has one visual actor.");
        Require(view.Ball.Root is not null, "The ball visual exists.");
        MatchSnapshot current = practice.Current;
        PassingSnapshot passing = current.Passing ??
            throw new InvalidOperationException("Passing snapshot is available to the view.");
        view.Present(current, current, 1, practice.Motions, paused: true, practice.Style, practice.Placement,
            CommandRejection.None, "check");
        Require(view.Ball.Visible, "The ball is visible at tick zero.");
        Node3D ballRoot = view.Ball.Root!;
        Require(Near(ballRoot.Position, PracticeField.Point(passing.Ball.PositionMeters)),
            "The ball uses the authoritative world position.");
        Require(ballRoot.Quaternion.AngleTo(PassingVisualMath.ToGodot(passing.Ball.Orientation)) < 0.001f,
            "The ball uses the ADR-019 orientation.");
        PlayerSnapshot quarterback = current.Players[0];
        Require(Near(view.Actors[quarterback.PlayerId].Root.Position, PracticeField.Point(quarterback.PositionMeters)),
            "The actor root uses the authoritative player position.");
        PresentTranscript(view, practice, transcript);

        PassingCameraMode camera = view.CameraMode;
        view.CycleCamera();
        Require(view.CameraMode != camera, "Camera control changes the presentation camera.");
        view.CycleCamera();
        view.CycleCamera();
        Require(view.CameraMode == camera, "Camera control cycles through all three modes.");
        PassingDebug debug = view.DebugMode;
        view.CycleDebug();
        Require(view.DebugMode != debug, "Debug control changes the overlay group.");
        view.SetDebug(debug);

        PassingActor? rigged = view.Actors.Values.FirstOrDefault(actor => actor.HasRig);
        if (rigged is not null)
        {
            bool showing = rigged.ShowingRig;
            view.ToggleModel();
            Require(rigged.ShowingRig != showing, "Model toggle switches a rig to its capsule fallback.");
            view.ToggleModel();
            Require(rigged.ShowingRig == showing, "Model toggle restores the rig.");
        }

        if (requireRig)
        {
            Require(view.HasAnyRig, "The M2 check requires an imported player rig.");
        }

        Require(view.UnboundClipCount == 0, "All rig animation tracks resolve on the PracticeHumanoid hierarchy.");

        if (requireM2)
        {
            Require(view.M2RigCount > 0, "The M2 check requires the player-actions rig.");
            Require(view.HasBallAsset, "The M2 check requires the canonical football GLB.");
        }

        GD.Print(FormattableString.Invariant($"OPENGRIDIRON_PASSING_VIEW players={view.Actors.Count} m2_rigs={view.M2RigCount} m1_rigs={view.M1RigCount} unbound={view.UnboundClipCount} ball_asset={view.HasBallAsset} outcome={transcript.Outcome}"));
    }

    private static void CheckSnapshot(MatchSnapshot snapshot)
    {
        PassingSnapshot passing = snapshot.Passing ??
            throw new InvalidOperationException("Every passing snapshot contains one football.");
        BallSnapshot ball = passing.Ball;
        Require(ball.Id == new FootballId(1), "Ball identity is the match-local football 1.");
        Require(Enum.IsDefined(ball.Phase), "Ball phase is defined.");
        Require(PassingVisualMath.IsFinite(ball.PositionMeters) && PassingVisualMath.IsFinite(ball.VelocityMetersPerSecond) &&
            PassingVisualMath.IsFinite(ball.AngularVelocityRadiansPerSecond) && PassingVisualMath.IsFinite(ball.Orientation),
            "Ball pose fields are finite.");
        Require(MathF.Abs(ball.Orientation.Length() - 1) < 0.01f, "Ball orientation is a unit quaternion.");
        RequirePossessionOwner(snapshot);
        if (ball.Phase is BallPhase.Snapping or BallPhase.Preparing)
        {
            Require(passing.ScheduledTransitionTick is { } transition && transition.Value > snapshot.Tick.Value,
                "A snapping or preparing ball publishes a future scheduled transition.");
        }
        else
        {
            Require(passing.ScheduledTransitionTick is null,
                "Only a snapping or preparing ball publishes a scheduled transition.");
        }
        PassDiagnostics diagnostics = passing.Diagnostics;
        Require(PassingVisualMath.IsFinite(diagnostics.AimMeters) &&
            PassingVisualMath.IsFinite(diagnostics.ReleasePositionMeters) &&
            PassingVisualMath.IsFinite(diagnostics.ReleaseVelocityMetersPerSecond) &&
            PassingVisualMath.IsFinite(diagnostics.PredictedLandingMeters) &&
            float.IsFinite(diagnostics.FlightSeconds) && float.IsFinite(diagnostics.ThrowDistanceMeters) &&
            float.IsFinite(diagnostics.ClosestApproachMeters), "Pass diagnostics are finite.");
        Require(snapshot.Players.All(player => PassingVisualMath.IsFinite(player.PositionMeters) &&
            PassingVisualMath.IsFinite(player.VelocityMetersPerSecond) && double.IsFinite(player.HeadingRadians)),
            "Player poses are finite.");
    }

    private static void RequirePossessionOwner(MatchSnapshot snapshot)
    {
        BallSnapshot ball = snapshot.Passing!.Ball;
        bool held = ball.Phase is BallPhase.Possessed or BallPhase.Preparing;
        Require(held == ball.Owner is not null, "Only a possessed or preparing ball has an owner.");
        if (ball.Owner is { } owner)
        {
            Require(snapshot.Players.Any(player => player.PlayerId == owner), "The ball owner exists in the roster.");
        }
    }

    private static CommandEnvelope Command(MatchRunner host, long sequence, long tick, BallIntent ball) =>
        new(ContractVersion.Current, host.Snapshot.MatchId, PracticeDrill.Controller, sequence,
            new SimulationTick(tick), PracticeDrill.Player, default, ball);

    private static bool Near(Vector3 actual, Vector3 expected) => actual.DistanceSquaredTo(expected) < 0.0001f;

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed record Transcript(
        MatchSnapshot Initial, IReadOnlyList<StepResult> Steps, string Hash, int SnapTick, int ReleaseTick, int EndTick,
        PassOutcome Outcome, int Events);
}

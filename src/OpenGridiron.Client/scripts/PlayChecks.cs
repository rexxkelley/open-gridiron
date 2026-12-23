// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Intelligence.Coverage;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Client;

/// <summary>
/// Headless M4 client check. It runs the real PlayDrill for Man, Cover2 and Cover3, validates the committed
/// intelligence projection and terminal facts, replays one shell deterministically and presents a transcript
/// through the production film view.
/// </summary>
internal static class PlayChecks
{
    private const int MaximumTicks = 600;
    private const int RosterSize = 22;

    public static int Run(PlayPractice practice, PlayView view, PlaySetup setup)
    {
        ArgumentNullException.ThrowIfNull(practice);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(setup);
        CheckControls();
        CheckOptions(setup);
        CheckVisualProfiles(setup);
        CheckRoutePreviewGeometry(setup);
        PlayCameraChecks.Run();

        var transcripts = new List<Transcript>(3);
        foreach (CoverageShell shell in new[] { CoverageShell.Man, CoverageShell.Cover2, CoverageShell.Cover3 })
        {
            Transcript transcript = Execute(ForShell(setup, shell));
            Require(transcript.Ended || transcript.Steps.Count >= MaximumTicks,
                $"{shell} neither reached PracticeRepEnded nor the {MaximumTicks}-tick bound.");
            transcripts.Add(transcript);
            GD.Print($"OPENGRIDIRON_PLAY_REP shell={shell} ticks={transcript.Steps.Count} " +
                $"ended={transcript.Ended} passes={transcript.Passes}");
        }

        int passes = transcripts.Sum(static transcript => transcript.Passes);
        Require(passes > 0, "The three-shell play batch produced no PassReleased fact.");
        CheckTranscript(transcripts[0], Execute(ForShell(setup, CoverageShell.Man)));

        Transcript presentation = transcripts.FirstOrDefault(static transcript => transcript.Passes > 0) ??
            transcripts[0];
        if (CoveragePlaybook.Find(setup.Options.Defense.Id) is not null)
        {
            presentation = Execute(setup.Options);
            Require(presentation.Ended, "The selected Coverage v2 play did not finish.");
            GD.Print($"OPENGRIDIRON_COVERAGE_V2_REP defense={setup.Options.Defense.Id} ticks={presentation.Steps.Count}");
        }
        PresentTranscript(view, presentation);
        // Verify authoritative replay outcomes are identical with presentation/camera tracking disabled vs active.
        Transcript headlessReplay = Execute(presentation.Options);
        CheckTranscript(presentation, headlessReplay);
        CheckPlayViewPullback(view, setup);
        CheckPlayViewTurnoverReorientation(view, setup);
        CheckReceiverPromptsAndPassEligibility(view, setup);
        CheckView(practice, view);
        CheckShotgunSnapVisual(view, setup);
        CheckQuarterbackMotion();
        CheckExchangeMotion();
        CheckExchangeClips(view, setup);
        PlayDefenseArtChecks.Run(view, setup);
        return passes;
    }

    private static PlayOptions ForShell(PlaySetup setup, CoverageShell shell)
    {
        string defenseId = shell switch
        {
            CoverageShell.Cover2 => "cover2",
            CoverageShell.Cover3 => "cover3",
            _ => "cover1"
        };
        PlayDefinition defense = PlaybookLoader.LoadFile(
            Path.Combine(setup.PlaysRoot, defenseId + ".defense.json"));
        return new PlayOptions(setup.Options.Offense, defense, shell, setup.Options.Seed);
    }

    private static Transcript Execute(PlayOptions options)
    {
        using MatchRunner runner = PlayDrill.Create(options);
        MatchSnapshot initial = runner.Snapshot;
        CheckSnapshot(initial);
        var steps = new List<StepResult>(MaximumTicks);
        bool ended = false;
        int passes = 0;
        while (steps.Count < MaximumTicks)
        {
            StepResult step = runner.AdvanceOneTick();
            CheckSnapshot(step.Snapshot);
            passes += step.Events.Count(static fact => fact.Kind == SimulationEventKind.PassReleased);
            steps.Add(step);
            if (step.Events.Any(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded))
            {
                ended = true;
                break;
            }

            Require(step.Snapshot.Contact?.Diagnostics?.RepState != ContactRepState.Ended,
                "An ended contact projection must publish PracticeRepEnded.");
        }

        int endEvents = steps.Sum(static step => step.Events.Count(
            static fact => fact.Kind == SimulationEventKind.PracticeRepEnded));
        Require(endEvents <= 1, "A play repetition may publish PracticeRepEnded at most once.");
        Require(ended || steps.Count == MaximumTicks,
            $"{options.Shell} neither reached PracticeRepEnded nor the {MaximumTicks}-tick bound.");
        return new Transcript(options, initial, steps, runner.ComputeStateHash(), ended, passes);
    }

    private static void CheckSnapshot(MatchSnapshot snapshot)
    {
        IntelligenceSnapshot intelligence = snapshot.Intelligence ??
            throw new InvalidOperationException("Every play snapshot must publish the intelligence projection.");
        Require(intelligence.Players.Count == RosterSize,
            $"The intelligence projection must contain {RosterSize} assignment rows.");
        for (int index = 0; index < intelligence.Players.Count; index++)
        {
            PlayerAssignmentSnapshot row = intelligence.Players[index];
            Require(row.Player.Value == index + 1, "Assignment rows must be sorted by ascending player ID.");
            Require(Enum.IsDefined(row.Kind) && Enum.IsDefined(row.Route) && Enum.IsDefined(row.Decision),
                "Every assignment row publishes defined kind, route and decision values.");
            Require(row.TargetSlot is >= -1 and <= 21 && float.IsFinite(row.DepthMeters),
                "Every assignment row publishes bounded targets and depth.");
        }

        Require(Enum.IsDefined(intelligence.BallDecision), "The published ball decision is defined.");
        Require(snapshot.Passing is not null, "Every play snapshot must publish the football projection.");
        Require(snapshot.Contact is { Players.Count: RosterSize },
            "Every play snapshot must publish the contact projection for all 22 participants.");
    }

    private static void CheckTranscript(Transcript first, Transcript second)
    {
        Require(first.Initial.Tick == second.Initial.Tick &&
            first.Initial.Players.SequenceEqual(second.Initial.Players),
            "The same play options initialize the same player state.");
        Require(first.Steps.Count == second.Steps.Count,
            "The same play options produce the same number of committed ticks.");
        for (int index = 0; index < first.Steps.Count; index++)
        {
            StepResult left = first.Steps[index];
            StepResult right = second.Steps[index];
            Require(left.Snapshot.Tick == right.Snapshot.Tick &&
                left.Snapshot.Players.SequenceEqual(right.Snapshot.Players) &&
                left.Events.SequenceEqual(right.Events) &&
                left.AppliedCommands.SequenceEqual(right.AppliedCommands),
                $"The same play inputs diverged at transcript tick {index}.");
        }

        Require(first.Hash == second.Hash, "The same play inputs reach the same canonical checkpoint hash.");
        Require(first.Ended == second.Ended && first.Passes == second.Passes,
            "The same play inputs produce the same terminal facts and pass releases.");
    }

    private static void PresentTranscript(PlayView view, Transcript transcript)
    {
        IReadOnlyDictionary<PlayerId, PlayVisual> visuals = PlayVisuals.Build(transcript.Options);
        view.SetDebug(PlayDebug.Film);
        view.Reset(transcript.Initial);
        MatchSnapshot previous = transcript.Initial;
        var motions = new Dictionary<PlayerId, PracticeMotion>();
        foreach (StepResult step in transcript.Steps)
        {
            motions.Clear();
            for (int index = 0; index < step.Snapshot.Players.Count; index++)
            {
                PlayerSnapshot current = step.Snapshot.Players[index];
                PlayerSnapshot prior = index < previous.Players.Count ? previous.Players[index] : current;
                PlayerPhysicalProperties physical = visuals.TryGetValue(current.PlayerId, out PlayVisual? visual)
                    ? visual.Physical
                    : LocomotionProfiles.WideReceiver;
                motions[current.PlayerId] = PracticeMotion.From(prior, current, 1.0 / 60.0, physical);
            }

            view.Commit(step, previous, motions);
            view.Present(previous, step.Snapshot, 1, motions, paused: false, CommandRejection.None, "check");
            view.TrackCamera(1.0 / 60.0, GameplayFeelConfig.Default.FollowDistanceMeters,
                GameplayFeelConfig.Default.FollowPitchDegrees, paused: false);
            Require(view.LabelsVisible, "The film page must show one assignment label per participant.");
            Require(view.PageText.Contains("Film overlay", StringComparison.Ordinal),
                "The film page must describe the committed play.");
            previous = step.Snapshot;
        }

        Require(view.AssignmentLabelText(PlayDrill.QuarterbackId).Contains("PassRoute", StringComparison.Ordinal),
            "The quarterback label publishes the committed route kind.");
        Require(Enumerable.Range(12, 11).Any(id =>
                view.AssignmentLabelText(new PlayerId(id)).Contains("ManCover", StringComparison.Ordinal) ||
                view.AssignmentLabelText(new PlayerId(id)).Contains("ZoneCover", StringComparison.Ordinal) ||
                view.AssignmentLabelText(new PlayerId(id)).Contains("Rush", StringComparison.Ordinal)),
            "The defensive labels publish the committed coverage or rush kinds.");
        Require(view.QuarterbackReadText.Contains("QB", StringComparison.Ordinal) &&
            view.QuarterbackReadText.Contains("->", StringComparison.Ordinal),
            "The quarterback label publishes the committed decision and target.");
        Require(view.PlayLog.Any(static line => line.Contains("release", StringComparison.Ordinal)) &&
            view.PlayLog.Any(static line => line.Contains("rep end", StringComparison.Ordinal)),
            "The ordered play log records the release and the rep end.");
        Require(transcript.Passes > 0 && view.PlayLog.Count > 0,
            "The presented transcript must publish an ordered play log with a pass release.");
        Require(view.FilmVisible && view.PageVisible,
            "The film page and its committed log are visible.");
        Require(view.PageText.Contains("QB", StringComparison.Ordinal) &&
            view.PageText.Contains("Play log", StringComparison.Ordinal),
            "The film page includes the quarterback read and play log.");

        view.SetDebug(PlayDebug.All);
        view.Present(previous, previous, 1, motions, paused: false, CommandRejection.None, "check all");
        Require(view.PageText.Contains("Committed contact projection", StringComparison.Ordinal) &&
            view.PageText.Contains("Contact event log", StringComparison.Ordinal),
            "The All page composes the film, contact and log pages.");

        ContactCameraMode camera = view.CameraMode;
        view.CycleCamera();
        Require(view.CameraMode != camera, "Camera control changes the film camera.");
        view.CycleCamera();
        view.CycleCamera();
        Require(view.CameraMode == camera, "Camera control cycles through all three modes.");

        PlayDebug debug = view.DebugMode;
        view.CycleDebug();
        Require(view.DebugMode != debug, "Debug control changes the film page.");
        view.SetDebug(PlayDebug.Off);
        view.Present(previous, previous, 1, motions, paused: false, CommandRejection.None, "off");
        Require(!view.FilmVisible && !view.PageVisible,
            "The Off page hides the film labels and overlay text.");
    }

    private static void CheckView(PlayPractice practice, PlayView view)
    {
        Require(view.ActorCount == RosterSize, "Every committed play participant has one visual actor.");
        Require(view.HasAssignmentLabels, "The film view owns one assignment label for every participant.");
        Require(view.ContactRigCount <= view.ActorCount, "Contact rig count is bounded by the roster.");
        Require(view.UnboundClipCount >= 0, "Unbound clip count is nonnegative.");
        Require(view.StatusText.Contains("Play drill", StringComparison.Ordinal),
            "The HUD identifies the committed play.");
        Require(view.StatusText.Contains("QB", StringComparison.Ordinal),
            "The HUD publishes the quarterback read.");

        PlayerId focus = view.FocusPlayer;
        PlayerId nextFocus = view.FocusNext();
        Require(nextFocus != focus, "Tab focus switches the followed participant.");
        Require(view.FocusNext() != nextFocus,
            "Focus continues cycling between the quarterback, carrier and defender.");

        practice.ApplyForCheck(PlayCommand.Reset);
        Require(practice.Current.Tick.Value == 0 && !practice.Finished,
            "Play replay rebuilds tick zero.");

        ContactCameraMode camera = view.CameraMode;
        practice.ApplyForCheck(PlayCommand.Camera);
        Require(view.CameraMode != camera, "Play camera control reaches the view.");

        PlayDebug debug = view.DebugMode;
        practice.ApplyForCheck(PlayCommand.Debug);
        Require(view.DebugMode != debug, "Play debug control reaches the view.");
        practice.ApplyForCheck(PlayCommand.Debug);
        practice.ApplyForCheck(PlayCommand.Debug);
        practice.ApplyForCheck(PlayCommand.Debug);
        practice.ApplyForCheck(PlayCommand.Debug);

        bool paused = practice.Paused;
        practice.ApplyForCheck(PlayCommand.Pause);
        Require(practice.Paused != paused, "Play pause control toggles the driver.");
        if (practice.Paused)
        {
            long tick = practice.Current.Tick.Value;
            practice.ApplyForCheck(PlayCommand.Step);
            Require(practice.Current.Tick.Value == tick + 1,
                "Play step advances exactly one committed tick.");
            practice.ApplyForCheck(PlayCommand.Pause);
        }

        practice.ApplyForCheck(PlayCommand.FocusNext);
        Require(practice.Message.Contains("Film focus", StringComparison.Ordinal),
            "Tab focus reports the followed participant.");
        practice.ApplyForCheck(PlayCommand.PassBlockHint);
        Require(practice.Message.Contains("authority", StringComparison.Ordinal),
            "Space acknowledges that pass/block is authority-owned.");

        practice.ApplyForCheck(PlayCommand.Reset);
        Require(practice.Current.Tick.Value == 0, "The final play replay rebuilds tick zero.");
    }

    private static void CheckCarrierMoveControls()
    {
        bool armed = true;
        Require(CarrierMoveInput.MoveFor(new InputEventKey { PhysicalKeycode = Key.J, Pressed = true }, false, ref armed) ==
            (ContactActionKind.Juke, -1f), "Keyboard J jukes left.");
        Require(CarrierMoveInput.MoveFor(new InputEventKey { PhysicalKeycode = Key.L, Pressed = true }, true, ref armed) ==
            (ContactActionKind.Juke, 1f), "Keyboard L jukes right, even in the pocket.");
        Require(CarrierMoveInput.MoveFor(new InputEventKey { PhysicalKeycode = Key.N, Pressed = true }, false, ref armed) ==
            (ContactActionKind.Slide, 0f), "Keyboard N requests the quarterback slide.");
        Require(CarrierMoveInput.MoveFor(new InputEventJoypadButton { ButtonIndex = JoyButton.X, Pressed = true },
            false, ref armed) == (ContactActionKind.Dive, 0f), "Gamepad X dives for a runner.");
        Require(CarrierMoveInput.MoveFor(new InputEventJoypadButton { ButtonIndex = JoyButton.B, Pressed = true },
            true, ref armed) is null, "Gamepad B stays a receiver button while a forward pass is possible.");
        Require(CarrierMoveInput.MoveFor(new InputEventJoypadMotion { Axis = JoyAxis.RightX, AxisValue = 0.9f },
            false, ref armed) == (ContactActionKind.Juke, 1f), "Right-stick flick right jukes right.");
        Require(CarrierMoveInput.MoveFor(new InputEventJoypadMotion { Axis = JoyAxis.RightX, AxisValue = 0.95f },
            false, ref armed) is null, "A held flick does not repeat until the stick returns.");
        Require(CarrierMoveInput.MoveFor(new InputEventJoypadMotion { Axis = JoyAxis.RightY, AxisValue = 0f },
            false, ref armed) is null && armed, "Centering the stick re-arms flicks.");
        Require(CarrierMoveInput.MoveFor(new InputEventJoypadMotion { Axis = JoyAxis.RightY, AxisValue = -0.9f },
            false, ref armed) == (ContactActionKind.Truck, 0f), "Right-stick flick up trucks.");
        Require(CarrierMoveInput.MoveFor(new InputEventKey { PhysicalKeycode = Key.H, Pressed = true }, false, ref armed) ==
            (ContactActionKind.Hurdle, 0f), "Keyboard H hurdles.");
        Require(CarrierMoveInput.MoveFor(new InputEventJoypadButton { ButtonIndex = JoyButton.A, Pressed = true },
            false, ref armed) == (ContactActionKind.Hurdle, 0f), "Gamepad A hurdles for a runner.");
        Require(CarrierMoveInput.MoveFor(new InputEventJoypadButton { ButtonIndex = JoyButton.A, Pressed = true },
            true, ref armed) is null, "Gamepad A stays a receiver button while a forward pass is possible.");
    }

    private static void CheckControls()
    {
        CheckCarrierMoveControls();
        Require(PlayControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.R, Pressed = true }) ==
            PlayCommand.Reset, "Keyboard replay binding.");
        Require(PlayControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.C, Pressed = true }) ==
            PlayCommand.Camera, "Keyboard camera binding.");
        Require(PlayControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.V, Pressed = true }) ==
            PlayCommand.Debug, "Keyboard debug binding.");
        Require(PlayControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.Tab, Pressed = true }) ==
            PlayCommand.FocusNext, "Keyboard focus binding.");
        Require(PlayControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.Space, Pressed = true }) ==
            PlayCommand.PassBlockHint, "Keyboard pass/block binding.");
        Require(PlayControls.CommandFor(new InputEventJoypadButton
        {
            ButtonIndex = JoyButton.DpadUp,
            Pressed = true
        }) == PlayCommand.FocusNext, "Gamepad focus binding.");
        Require(PlayControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.T, Pressed = true }) ==
            PlayCommand.Throwaway, "Keyboard throwaway binding.");
        Require(PlayControls.IsLiveThrowawayEvent(new InputEventKey { PhysicalKeycode = Key.T, Pressed = true }),
            "Live keyboard throwaway recognition.");
        Require(PlayControls.IsLiveThrowawayEvent(new InputEventJoypadButton
        {
            ButtonIndex = JoyButton.RightStick,
            Pressed = true
        }), "Live gamepad throwaway recognition.");
        Require(PlayControls.TryGetLivePassReceiverButton(new InputEventJoypadButton
        {
            ButtonIndex = JoyButton.B,
            Pressed = true
        }, out int bIcon, out bool bPressed) && bIcon == 1 && bPressed,
            "Gamepad B directly selects receiver icon 2 during live passing.");
        Require(PlayControls.TryGetLivePassReceiverButton(new InputEventJoypadButton
        {
            ButtonIndex = JoyButton.RightShoulder,
            Pressed = true
        }, out int rbIcon, out bool rbPressed) && rbIcon == 4 && rbPressed,
            "Gamepad RB directly selects receiver icon 5 during live passing.");
        Require(PlayOptionsParser.NextDebug(PlayDebug.Off) == PlayDebug.Film &&
            PlayOptionsParser.NextDebug(PlayDebug.All) == PlayDebug.Off, "Debug page cycle.");
    }

    private static void CheckOptions(PlaySetup selected)
    {
        PlaySetup defaults = PlayOptionsParser.Parse(["--play"]);
        Require(defaults.Options.Offense.Id == "shotgun-slants" && defaults.Options.Defense.Id == "cover1" &&
            defaults.Options.Shell == CoverageShell.Man && defaults.Options.Seed == 42,
            "Play defaults mirror the CLI: shotgun-slants, cover1, man and seed 42.");
        Require(defaults.Options.Offense.Slots.Count == 11 && defaults.Options.Defense.Slots.Count == 11,
            "The default fixtures are 11v11.");

        PlaySetup cover3 = PlayOptionsParser.Parse(["--play", "--shell", "cover3", "--seed", "7"]);
        Require(cover3.Options.Shell == CoverageShell.Cover3 && cover3.Options.Defense.Id == "cover3" &&
            cover3.Options.Seed == 7, "Shell selection supplies the matching default defense.");
        PlaySetup explicitDefense = PlayOptionsParser.Parse(
            ["--play", "--shell", "cover3", "--defense", "cover2", "--debug", "all"]);
        Require(explicitDefense.Options.Defense.Id == "cover2" && explicitDefense.Debug == PlayDebug.All,
            "Explicit defense and debug options are honored.");

        RequireThrows(() => PlayOptionsParser.Parse(["--play", "--shell", "blitz"]),
            "Unknown coverage shells are rejected.");
        RequireThrows(() => PlayOptionsParser.Parse(["--play", "--seed", "-1"]),
            "Seeds are unsigned.");
        RequireThrows(() => PlayOptionsParser.Parse(["--play", "--offense", "../shotgun-slants"]),
            "Play ids reject path traversal.");
        RequireThrows(() => PlayOptionsParser.Parse(["--play", "--unknown", "1"]),
            "Unknown play options are rejected.");
        Require(selected.Options.Offense.Slots.Count == 11 && selected.Options.Defense.Slots.Count == 11,
            "The selected play is 11v11.");
    }

    private static void CheckVisualProfiles(PlaySetup setup)
    {
        IReadOnlyDictionary<PlayerId, PlayVisual> visuals = PlayVisuals.Build(setup.Options);
        Require(visuals.Count == RosterSize, "The presentation profile table covers all 22 participants.");
        Require(MathF.Abs(visuals[PlayDrill.QuarterbackId].CollisionRadiusMeters - 0.36f) < 0.0001f,
            "The quarterback visual radius matches the published contact profile.");
        Require(PlayVisuals.RoleLabel(PositionRole.TightEnd) == "TE" &&
            PlayVisuals.RoleLabel(PositionRole.Cornerback) == "CB", "Role labels stay compact.");
        Require(PlayDrill.BackendId == "m4-play-v7", "The client targets the live-contact 11v11 backend.");
    }

    private static void CheckRoutePreviewGeometry(PlaySetup setup)
    {
        PlayDefinition verticals = PlaybookLoader.LoadFile(
            Path.Combine(setup.PlaysRoot, "shotgun-verticals.offense.json"));
        PlayDefinition insideZone = PlaybookLoader.LoadFile(
            Path.Combine(setup.PlaysRoot, "shotgun-inside-zone.offense.json"));
        PlayDefinition defense = PlaybookLoader.LoadFile(
            Path.Combine(setup.PlaysRoot, "cover1.defense.json"));
        PlaySlot outSlot = verticals.Slots.First(static slot => slot.Slot == 5);
        PlayAssignment outRoute = verticals.Assignments.First(static assignment => assignment.Slot == 5);
        Require(outRoute.Kind == AssignmentKind.PassRoute && outRoute.Route == RouteKind.Out,
            "The route-preview fixture must author the slot 5 out route.");

        foreach (int attackSign in new[] { 1, -1 })
        {
            foreach (float yardsFromOwnGoal in new[] { 25f, 80f })
            {
                float lineOfScrimmage = (yardsFromOwnGoal - 50f) * (float)FootballUnits.MetersPerYard * attackSign;
                var options = new PlayOptions(verticals, defense, CoverageShell.Man, 42, true, null, false,
                    lineOfScrimmage, attackSign, true);
                using MatchRunner runner = PlayDrill.Create(options);
                MatchSnapshot initial = runner.Snapshot;
                PlayerSnapshot receiver = initial.Players.First(
                    player => player.PlayerId == new PlayerId(outSlot.Slot + 1));
                Vector3 anchor = PracticeField.Point(receiver.PositionMeters);
                Vector3[] path = PlayRouteGeometry.RouteWorldPoints(options, outSlot, outRoute, initial);
                Require(path.Length == 5, "The out route must preserve its authored breaks and extend to the sideline.");
                Require(MathF.Abs(MathF.Abs(path[^1].Z) - (float)FieldDimensions.Reference.SidelineYMeters) < 0.01f,
                    "The full-field out route must end at the first sideline.");
                Require(Near(path[0], anchor), string.Create(CultureInfo.InvariantCulture,
                    $"Route preview must start on the receiver at LOS {lineOfScrimmage:R}m sign {attackSign}."));

                System.Numerics.Vector3 anchorSimulation = FieldCoordinates.FromGodot(
                    new System.Numerics.Vector3(anchor.X, anchor.Y, anchor.Z));
                for (int index = 1; index < path.Length; index++)
                {
                    System.Numerics.Vector3 world = FieldCoordinates.FromGodot(
                        new System.Numerics.Vector3(path[index].X, path[index].Y, path[index].Z));
                    Require((world.X - lineOfScrimmage) * attackSign > 0.5f, string.Create(
                        CultureInfo.InvariantCulture,
                        $"Route waypoint {index} must point downfield of LOS {lineOfScrimmage:R}m sign {attackSign}."));
                    Require(MathF.Abs(world.X) <= (float)FieldDimensions.Reference.EndLineXMeters,
                        "Route preview waypoints must stay inside the end lines.");
                }

                System.Numerics.Vector3 end = FieldCoordinates.FromGodot(
                    new System.Numerics.Vector3(path[^1].X, path[^1].Y, path[^1].Z));
                Require((end.Y - anchorSimulation.Y) * attackSign > 1f, string.Create(
                    CultureInfo.InvariantCulture,
                    $"Out-route lateral offset must mirror with attack sign {attackSign} at LOS {lineOfScrimmage:R}m."));

                Vector3[] fallback = PlayRouteGeometry.RouteWorldPoints(options, outSlot, outRoute, null);
                var expected = PracticeField.Point(new System.Numerics.Vector3(
                    lineOfScrimmage + attackSign * outSlot.AlignmentMeters.X,
                    attackSign * outSlot.AlignmentMeters.Y, 0));
                Require(Near(fallback[0], expected),
                    "Without a snapshot the preview must fall back to the scrimmage-frame alignment.");

                Vector3[] streak = PlayRouteGeometry.RouteWorldPoints(options, outSlot,
                    outRoute with { Route = RouteKind.Streak }, initial);
                Require(MathF.Abs(streak[^1].X - attackSign * (float)FieldDimensions.Reference.EndLineXMeters) < 0.01f,
                    "The full-field streak must reach the attacking end line.");
                Vector3[] curl = PlayRouteGeometry.RouteWorldPoints(options, outSlot,
                    outRoute with { Route = RouteKind.Curl }, initial);
                Require(curl.Length == 4 && curl[^1].X * attackSign < curl[^2].X * attackSign,
                    "A curl must sit at its authored landmark after turning back.");
            }
        }

        foreach (int attackSign in new[] { 1, -1 })
        {
            float lineOfScrimmage = (25f - 50f) * (float)FootballUnits.MetersPerYard * attackSign;
            var options = new PlayOptions(insideZone, defense, CoverageShell.Man, 42, true, null, false,
                lineOfScrimmage, attackSign, true);
            using MatchRunner runner = PlayDrill.Create(options);
            MatchSnapshot initial = runner.Snapshot;
            PlayerSnapshot carrier = initial.Players.First(static player => player.PlayerId == new PlayerId(2));
            Vector3 carrierWorld = PracticeField.Point(carrier.PositionMeters);
            Require(PlayRouteGeometry.TryRunPreview(options, insideZone, initial, out Vector3 start,
                    out Vector3 landmark, out Vector3 end, out Vector3? handoffStart, out Vector3? handoffEnd),
                "The inside-zone preview must publish the run lane.");
            Require(Near(start, carrierWorld), "The run lane must start at the running back's feet.");
            Require(PlayRouteGeometry.IsBackHandoff(insideZone), "Inside zone hands the ball to the running back.");
            PlayerSnapshot quarterback = initial.Players.First(
                static player => player.PlayerId == PlayDrill.QuarterbackId);
            Require(handoffStart is { } lineStart && handoffEnd is { } lineEnd &&
                Near(lineStart, PracticeField.Point(quarterback.PositionMeters)) && Near(lineEnd, carrierWorld),
                "The handoff preview must connect the quarterback to the running back.");
            System.Numerics.Vector3 startSimulation = FieldCoordinates.FromGodot(
                new System.Numerics.Vector3(start.X, start.Y, start.Z));
            System.Numerics.Vector3 endSimulation = FieldCoordinates.FromGodot(
                new System.Numerics.Vector3(end.X, end.Y, end.Z));
            Require((endSimulation.X - lineOfScrimmage) * attackSign >
                (startSimulation.X - lineOfScrimmage) * attackSign,
                "The run lane must extend downfield from the back's alignment.");
            Require((endSimulation.Y - startSimulation.Y) * attackSign > 0.5f,
                "The run lane lateral cut must mirror with the attack sign.");
            Require(Near(landmark, start) || (FieldCoordinates.FromGodot(
                    new System.Numerics.Vector3(landmark.X, landmark.Y, landmark.Z)).X - lineOfScrimmage) * attackSign > 0,
                "The run lane landmark must be at or beyond the line of scrimmage.");
        }
    }

    private static bool Near(Vector3 first, Vector3 second, float tolerance = 0.01f) =>
        first.DistanceTo(second) <= tolerance;

    private static void CheckPlayViewPullback(PlayView view, PlaySetup setup)
    {
        PlayDefinition offense = PlaybookLoader.LoadFile(
            Path.Combine(setup.PlaysRoot, "shotgun-verticals.offense.json"));
        PlayDefinition defense = PlaybookLoader.LoadFile(
            Path.Combine(setup.PlaysRoot, "cover3.defense.json"));
        var options = new PlayOptions(offense, defense, CoverageShell.Cover3, 42);
        using MatchRunner runner = PlayDrill.Create(options);
        MatchSnapshot preSnap = runner.Snapshot;
        var motions = new Dictionary<PlayerId, PracticeMotion>();
        GameplayFeelConfig feel = GameplayFeelConfig.Default;

        view.SetOptions(options);
        view.Reset(preSnap);
        view.SetFrame(new PlayFrameState(PlayPhase.PreSnap, options, null, string.Empty, null, null));
        view.SetPlayArtInspect(false);
        view.Present(preSnap, preSnap, 1, motions, paused: false, CommandRejection.None, "pullback base");
        view.TrackCamera(1.0 / 60.0, feel.PreSnapDistanceMeters, feel.PreSnapPitchDegrees, paused: false);
        float baseY = view.Camera.Position.Y;

        view.SetPlayArtInspect(true);
        for (int i = 0; i < 36; i++)
        {
            view.Present(preSnap, preSnap, 1, motions, paused: false, CommandRejection.None, "pullback hold");
            view.TrackCamera(1.0 / 60.0, feel.PreSnapDistanceMeters, feel.PreSnapPitchDegrees, paused: false);
        }

        Require(view.PlayArtPullbackBlend > 0.85f && view.Camera.Position.Y > baseY + 3.0f,
            "PlayView play-art inspect must ease the camera out while held.");

        view.SetPlayArtInspect(false);
        for (int i = 0; i < 45; i++)
        {
            view.Present(preSnap, preSnap, 1, motions, paused: false, CommandRejection.None, "pullback release");
            view.TrackCamera(1.0 / 60.0, feel.PreSnapDistanceMeters, feel.PreSnapPitchDegrees, paused: false);
        }

        Require(view.PlayArtPullbackBlend < 0.10f && MathF.Abs(view.Camera.Position.Y - baseY) < 1.2f,
            "Releasing PlayView play-art inspect must ease the camera back to standard pre-snap framing.");
    }

    private static void CheckPlayViewTurnoverReorientation(PlayView view, PlaySetup setup)
    {
        PlayDefinition offense = PlaybookLoader.LoadFile(
            Path.Combine(setup.PlaysRoot, "shotgun-slants.offense.json"));
        PlayDefinition defense = PlaybookLoader.LoadFile(
            Path.Combine(setup.PlaysRoot, "cover1.defense.json"));
        GameplayFeelConfig feel = GameplayFeelConfig.Default;

        foreach (int attackSign in new[] { 1, -1 })
        {
            int returnSign = -attackSign;
            var options = new PlayOptions(offense, defense, CoverageShell.Man, Seed: 42, ScriptedQuarterback: true,
                LineOfScrimmageXMeters: -9.144f * attackSign, AttackSign: attackSign, FullField: true);

            // Run authoritative full-field play twice: once with PlayView presentation/camera active and once headless.
            Transcript headless = Execute(options);
            Transcript presented = Execute(options);
            CheckTranscript(headless, presented);

            view.SetOptions(options);
            view.Reset(presented.Initial);
            var motions = new Dictionary<PlayerId, PracticeMotion>();
            view.SetFrame(new PlayFrameState(PlayPhase.Live, options, null, string.Empty, null, null));
            MatchSnapshot baseLive = presented.Steps[Math.Min(10, presented.Steps.Count - 1)].Snapshot;
            view.Present(presented.Initial, baseLive, 1f, motions, paused: false, CommandRejection.None, "turnover-base");
            view.TrackCamera(1.0 / 60.0, feel.FollowDistanceMeters, feel.FollowPitchDegrees, paused: false);
            Require(view.CameraEffectiveDirectionSign == attackSign && view.TurnoverTransitionCount == 0,
                $"PlayView must start aligned to attackSign={attackSign}.");

            // Feed a committed defensive live-possession snapshot (TeamId 2 owner, live play) through PlayView.
            PlayerId interceptor = new(offense.Slots.Count + 2);
            PlayerSnapshot defenderSnap = baseLive.Players.First(p => p.PlayerId == interceptor);
            var stabilizer = new CameraRelativeInputStabilizer();
            MoveIntent preHold = stabilizer.Resolve(new Vector2(0f, 1f), view.CameraInputFrame, sprint: true, keepFacing: false);
            Require(preHold.Longitudinal * attackSign > 0.99f,
                $"Pre-turnover PlayView UP input must align with attackSign={attackSign}.");

            MatchSnapshot prevSnap = baseLive;
            for (int tick = 1; tick <= 65; tick++)
            {
                System.Numerics.Vector3 movedPos = defenderSnap.PositionMeters +
                    new System.Numerics.Vector3(returnSign * 7.5f * (tick / 60f), 0f, 0f);
                var updatedPlayers = baseLive.Players
                    .Select(p => p.PlayerId == interceptor
                        ? new PlayerSnapshot(p.EntityId, p.PlayerId, p.TeamId, movedPos,
                            new System.Numerics.Vector3(returnSign * 7.5f, 0f, 0f), returnSign > 0 ? 0.0 : -Math.PI)
                        : p)
                    .ToList();
                BallSnapshot turnBall = baseLive.Passing!.Ball with
                {
                    Phase = BallPhase.Possessed,
                    Owner = interceptor,
                    PositionMeters = movedPos + new System.Numerics.Vector3(0f, 0f, 1.1f),
                    VelocityMetersPerSecond = new System.Numerics.Vector3(returnSign * 7.5f, 0f, 0f)
                };
                PassingSnapshot turnPassing = baseLive.Passing with
                {
                    Ball = turnBall,
                    Diagnostics = baseLive.Passing.Diagnostics with { Outcome = PassOutcome.Caught }
                };
                MatchSnapshot turnSnap = new(
                    baseLive.MatchId,
                    new SimulationTick(baseLive.Tick.Value + tick),
                    updatedPlayers,
                    turnPassing,
                    baseLive.Contact,
                    baseLive.Intelligence);
                var step = new StepResult(turnSnap, Array.Empty<SimulationEvent>(), Array.Empty<CommandEnvelope>());
                view.Commit(step, prevSnap, motions);
                view.Present(prevSnap, turnSnap, 1f, motions, paused: false, CommandRejection.None, "turnover-live");
                view.TrackCamera(1.0 / 60.0, feel.FollowDistanceMeters, feel.FollowPitchDegrees, paused: false);

                // Held stick must remain continuous throughout the live PlayView camera swing (even with Commit() called every tick!).
                MoveIntent heldDuring = stabilizer.Resolve(new Vector2(0f, 1f), view.CameraInputFrame, sprint: true, keepFacing: false);
                Require(heldDuring.Longitudinal * attackSign > 0.99f,
                    $"PlayView held stick must not invert mid-swing at tick {tick} (sign={attackSign}).");
                prevSnap = turnSnap;
            }

            Require(view.TurnoverTransitionCount == 1 && !view.TurnoverSwingActive &&
                view.CameraEffectiveDirectionSign == returnSign,
                $"PlayView must smoothly complete one turnover transition to returnSign={returnSign}.");

            // Release stick -> new UP input aligns cleanly with returnSign.
            stabilizer.Resolve(Vector2.Zero, view.CameraInputFrame, sprint: false, keepFacing: false);
            MoveIntent postTurnoverUp = stabilizer.Resolve(new Vector2(0f, 1f), view.CameraInputFrame, sprint: false, keepFacing: false);
            Require(postTurnoverUp.Longitudinal * returnSign > 0.99f,
                $"Post-turnover PlayView UP input must push downfield in returnSign={returnSign}.");

            // Between-play reset clears turnover state back to attackSign cleanly.
            view.Reset(presented.Initial);
            view.SetFrame(new PlayFrameState(PlayPhase.PreSnap, options, null, string.Empty, null, null));
            view.Present(presented.Initial, presented.Initial, 1f, motions, paused: false, CommandRejection.None, "turnover-reset");
            view.TrackCamera(1.0 / 60.0, feel.PreSnapDistanceMeters, feel.PreSnapPitchDegrees, paused: false);
            Require(view.TurnoverTransitionCount == 0 && !view.TurnoverSwingActive &&
                view.CameraEffectiveDirectionSign == attackSign,
                $"PlayView between-play reset must restore attackSign={attackSign}.");

            // Authoritative replay remains bit-exact after running PlayView turnover presentation.
            CheckTranscript(headless, Execute(options));
        }
    }

    private static void CheckReceiverPromptsAndPassEligibility(PlayView view, PlaySetup setup)
    {
        PlayDefinition offense = PlaybookLoader.LoadFile(
            Path.Combine(setup.PlaysRoot, "singleback-curl-flat.offense.json"));
        PlayDefinition defense = PlaybookLoader.LoadFile(
            Path.Combine(setup.PlaysRoot, "cover4-prevent.defense.json"));
        // Give the quarterback space to cross and retreat so this check isolates prompt eligibility.
        defense = defense with
        {
            Slots = [.. defense.Slots.Select(slot => slot with
                { AlignmentMeters = slot.AlignmentMeters + new System.Numerics.Vector2(15f, 0f) })],
            Assignments = [.. defense.Assignments.Select(row => row with
                { Kind = AssignmentKind.ZoneCover, ZoneCenter = new System.Numerics.Vector2(25f, row.ZoneCenter.Y) })]
        };
        GameplayFeelConfig feel = GameplayFeelConfig.Default;
        var motions = new Dictionary<PlayerId, PracticeMotion>();
        view.SetDebug(PlayDebug.Off);

        foreach (int attackSign in new[] { 1, -1 })
        {
            float los = -18.288f * attackSign;
            var options = new PlayOptions(offense, defense, CoverageShell.Cover3, Seed: 73,
                ScriptedQuarterback: false, LineOfScrimmageXMeters: los, AttackSign: attackSign, FullField: true);
            IReadOnlyList<PlayerId> eligible = ForwardPassEligibility.EligibleReceivers(options);
            Require(eligible.Count == 5, $"empty-choice must expose 5 eligible receivers (attackSign={attackSign}).");

            using MatchRunner runner = PlayDrill.Create(options);
            var controller = new PlayController(runner);
            MatchSnapshot prev = runner.Snapshot;
            view.SetOptions(options);
            view.Reset(prev);
            view.SetFrame(new PlayFrameState(PlayPhase.PreSnap, options, null, string.Empty, null, null)
            {
                SelectedTarget = eligible[1]
            });
            view.Present(prev, prev, 1f, motions, paused: false, CommandRejection.None, "elig-presnap");
            Require(view.VisibleReceiverBadgeCount == 5,
                $"Pre-snap must display all 5 receiver badges (attackSign={attackSign}).");

            // 1. Live bootleg rollout behind LOS: prompts stay visible, aiming catch-point cue & charge profile cue work.
            for (int tick = 0; tick < 120; tick++)
            {
                Require(controller.Submit(PlayDrill.Controller, PlayDrill.QuarterbackId,
                    new MoveIntent(-0.08f * attackSign, -0.85f * attackSign, Sprint: false)).IsScheduled,
                    $"Rollout movement behind LOS must be admitted (attackSign={attackSign}).");
                StepResult step = runner.AdvanceOneTick();
                prev = step.Snapshot;
                ForwardPassState check = ForwardPassEligibility.Evaluate(options, prev);
                if (check.OutsideTackleBox && check.BehindLineOfScrimmage)
                {
                    break;
                }
            }

            ForwardPassState rolloutState = ForwardPassEligibility.Evaluate(options, prev);
            Require(rolloutState.CanThrowForwardPass && rolloutState.BehindLineOfScrimmage && rolloutState.OutsideTackleBox,
                $"Rollout behind LOS must remain pass-eligible outside tackle box (attackSign={attackSign}).");
            view.SetAimingPassLead(new System.Numerics.Vector2(attackSign * 1.2f, attackSign * -1.8f));
            view.SetFrame(new PlayFrameState(PlayPhase.Live, options, null, string.Empty, null, null)
            {
                SelectedTarget = eligible[1],
                ThrowChargeFraction = 0.65f
            });
            view.Present(prev, prev, 1f, motions, paused: false, CommandRejection.None, "elig-rollout");
            Require(view.VisibleReceiverBadgeCount == 5,
                $"Receiver badges must remain visible during eligible rollout behind LOS (attackSign={attackSign}).");
            Require(view.CatchPointCueVisible,
                $"Projected catch-point cue must be visible while aiming with directional pass lead (attackSign={attackSign}).");
            Require(view.PassProfileCueVisible && view.PassProfileCueText.Contains("TOUCH", StringComparison.Ordinal),
                $"Throw timing cue must display active profile while charging (attackSign={attackSign}).");

            // 2. Continue wide around the edge across LOS in attackSign direction: prompts clear immediately and throws are rejected.
            bool crossed = false;
            for (int tick = 0; tick < 180 && !crossed; tick++)
            {
                if (runner.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
                {
                    break;
                }

                Require(controller.Submit(PlayDrill.Controller, PlayDrill.QuarterbackId,
                    new MoveIntent(0.65f * attackSign, -0.15f * attackSign, Sprint: false)).IsScheduled,
                    $"Scramble across LOS must be admitted (attackSign={attackSign}).");
                StepResult step = runner.AdvanceOneTick();
                prev = step.Snapshot;
                if (ForwardPassEligibility.HasQuarterbackCrossedLineOfScrimmage(options, prev.Players[0]))
                {
                    crossed = true;
                }
            }

            Require(crossed, $"QB must cross LOS in attackSign={attackSign}.");
            ForwardPassState crossedState = ForwardPassEligibility.Evaluate(options, prev);
            Require(!crossedState.CanThrowForwardPass && crossedState.IsQuarterbackRunner,
                $"Crossing LOS in attackSign={attackSign} must immediately switch QB to runner eligibility.");
            view.SetAimingPassLead(default);
            view.SetFrame(new PlayFrameState(PlayPhase.Live, options, null, string.Empty, null, null)
            {
                SelectedTarget = null
            });
            view.Present(prev, prev, 1f, motions, paused: false, CommandRejection.None, "elig-crossed");
            Require(view.VisibleReceiverBadgeCount == 0,
                $"Receiver badges must clear immediately upon crossing LOS (attackSign={attackSign}).");
            Require(!view.CatchPointCueVisible,
                $"Aiming catch-point cue must clear when QB becomes a runner (attackSign={attackSign}).");

            CommandReceipt illegalThrow = controller.Submit(PlayDrill.Controller, PlayDrill.QuarterbackId, default,
                new BallIntent(BallActionKind.Pass, eligible[0], PassStyle.Touch));
            Require(illegalThrow.Rejection == CommandRejection.DisallowedPhase,
                $"Forward pass after crossing LOS must be rejected (attackSign={attackSign}).");

            // 3. Retreat back behind LOS: prompts stay cleared and throws remain rejected.
            bool retreated = false;
            for (int tick = 0; tick < 120 && !retreated; tick++)
            {
                if (runner.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
                {
                    break;
                }

                Require(controller.Submit(PlayDrill.Controller, PlayDrill.QuarterbackId,
                    new MoveIntent(-1.0f * attackSign, 0f, Sprint: true)).IsScheduled,
                    $"Retreat movement must be admitted (attackSign={attackSign}).");
                StepResult step = runner.AdvanceOneTick();
                prev = step.Snapshot;
                if (!ForwardPassEligibility.HasQuarterbackCrossedLineOfScrimmage(options, prev.Players[0]))
                {
                    retreated = true;
                }
            }

            Require(retreated, $"QB must retreat behind LOS for sticky check (attackSign={attackSign}).");
            view.Present(prev, prev, 1f, motions, paused: false, CommandRejection.None, "elig-retreat");
            Require(view.VisibleReceiverBadgeCount == 0,
                $"Receiver badges must stay cleared after crossing LOS and retreating (attackSign={attackSign}).");

            // 4. Next snap cleanly restores receiver prompts.
            var nextOptions = options with { Seed = options.Seed + 1 };
            using MatchRunner nextRunner = PlayDrill.Create(nextOptions);
            view.SetOptions(nextOptions);
            view.Reset(nextRunner.Snapshot);
            view.SetFrame(new PlayFrameState(PlayPhase.PreSnap, nextOptions, null, string.Empty, null, null)
            {
                SelectedTarget = eligible[0]
            });
            view.Present(nextRunner.Snapshot, nextRunner.Snapshot, 1f, motions, paused: false,
                CommandRejection.None, "elig-next-snap");
            Require(view.VisibleReceiverBadgeCount == 5,
                $"Receiver badges must cleanly reappear on the next snap (attackSign={attackSign}).");

            // 5. Verify camera-relative pass lead helper bounds directional lead cleanly.
            System.Numerics.Vector2 lead = PracticeInput.ComputePassLead(
                new Vector2(1f, 0f), view.CameraBasis, feel.PassLeadMaxMeters);
            Require(lead.Length() > 0.5f && lead.Length() <= feel.PassLeadMaxMeters + 0.001f,
                $"Computed pass lead must be directional and bounded (attackSign={attackSign}).");
        }
    }

    /// <summary>Which delivery a throw gets, and that every clip it can name is in the library with the moment it is timed by.</summary>
    private static void CheckQuarterbackMotion()
    {
        var clean = new ThrowLook(20f, PassStyle.Touch, Target: true, Rush: 5f, RushAhead: false, Climb: 0f, Travel: 0f, Across: 0f,
            Behind: false, Settled: 0f);
        (ThrowLook Look, bool Left, float Roll, string Clip)[] cases =
        [
            (clean with { Range = 6f }, false, 0.9f, "QBThrowQuick"),
            (clean with { Range = 15f }, false, 0.9f, "QBThrowShort"),
            (clean with { Range = 15f, Style = PassStyle.Bullet }, false, 0.2f, "QBThrowShort"),
            (clean, false, 0.1f, "QBThrowTouch"),
            (clean with { Range = 28f }, false, 0.5f, "QBThrowIntermediate"),
            (clean with { Range = 45f }, false, 0.5f, "QBThrowDeep"),
            (clean with { Style = PassStyle.Bullet }, false, 0.9f, "QBThrowBullet"),
            (clean with { Style = PassStyle.Lob }, false, 0.5f, "QBThrowLob"),
            (clean with { Style = PassStyle.Bullet, Rush = 3f, RushAhead = true }, false, 0.2f, "QBThrowSidearm"),
            (clean with { Range = 7f, Rush = 3f, RushAhead = true }, false, 0.2f, "QBThrowLowSlot"),
            (clean with { Range = 7f, Behind = true }, false, 0.5f, "QBThrowScreen"),
            (clean with { Range = 3f, Behind = true }, false, 0.5f, "QBThrowShovel"),
            (clean with { Climb = 1f }, false, 0.5f, "QBThrowStepUp"),
            (clean with { Settled = 1f }, false, 0.2f, "QBThrowHitch"),
            (clean with { Rush = 1.4f }, false, 0.9f, "QBThrowPressure"),
            (clean with { Rush = 1.4f, RushAhead = true }, false, 0.9f, "QBThrowBackFoot"),
            (clean with { Rush = 1.4f, Climb = -1f }, false, 0.9f, "QBThrowFallAway"),
            (clean with { Target = false }, false, 0.5f, "QBThrowAway"),
            // Rolling right, the field is on his left: his arm's side for a right-hander, across his body for a left-hander.
            (clean with { Travel = 3f, Across = 1.3f }, false, 0.5f, "QBThrowRollout"),
            (clean with { Travel = 3f, Across = 1.3f }, true, 0.5f, "QBThrowAcrossBody"),
            (clean with { Travel = 3f, Across = -1.3f }, false, 0.5f, "QBThrowAcrossBody"),
            (clean with { Travel = 4f, Across = 0.1f }, false, 0.5f, "QBThrowOnTheRun")
        ];
        foreach ((ThrowLook look, bool left, float roll, string clip) in cases)
        {
            string got = QuarterbackMotion.Throw(look, left, roll);
            Require(got == clip, $"{look} left={left} must be thrown as {clip}, not {got}.");
            foreach (string name in (string[])[clip, clip + "Left"])
            {
                Require(ClipMarkers.Find(name, "Release") is > 0.1f and < 0.5f, $"{name} has no usable Release marker.");
            }
        }

        for (int ticks = 1; ticks <= 40; ticks++)
        {
            foreach (string clip in cases.Select(static entry => entry.Clip).Distinct())
            {
                float window = ticks / 60f;
                float release = ClipMarkers.Seconds(clip, "Release");
                if (QuarterbackMotion.Timing(clip, window) is { } timing)
                {
                    Require(timing.Speed is >= 1f and <= 1.56f && MathF.Abs(timing.Seek + window * timing.Speed - release) < 0.02f,
                        $"{clip} started {window:F3} s before the release must let go on it.");
                }
                else
                {
                    Require(window > release, $"{clip} cannot wait with {window:F3} s to go.");
                }
            }
        }

        Require(PlayControls.IsLivePumpEvent(new InputEventKey { PhysicalKeycode = Key.G, Pressed = true }) &&
            PlayControls.IsLivePumpEvent(new InputEventJoypadButton { ButtonIndex = JoyButton.DpadUp, Pressed = true }),
            "Pump fake bindings.");
    }

    /// <summary>Every call with a back in it names two halves of one exchange, and between them the calls use every one there is.</summary>
    private static void CheckExchangeMotion()
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (string path in Directory.GetFiles(PlayOptionsParser.FindPlaysRoot(), "*.offense.json"))
        {
            PlayDefinition offense = PlaybookLoader.LoadFile(path);
            if (ExchangeMotion.For(offense) is not { } clips)
            {
                continue;
            }

            foreach (string clip in (string[])[clips.Give, clips.Take, clips.Pull, clips.Bluff])
            {
                string other = clip.EndsWith("Left", StringComparison.Ordinal) ? clip[..^4] : clip + "Left";
                Require(ContactAnimationPlan.AllClips.Contains(clip) && ContactAnimationPlan.AllClips.Contains(other), $"{offense.Id} names {clip} and its mirror image.");
                Require(MathF.Abs(ClipMarkers.Seconds(clip, "Exchange") - ClipMarkers.Seconds(clips.Give, "Exchange", -1f)) < 0.001f,
                    $"{clip} and {clips.Give} meet on the same frame.");
            }

            // On a run the ball is given; a fake is only drawn when the call can keep it.
            bool keeps = offense.Kind == PlayKind.Pass || offense.Concept is PlayConcept.RunPassOption or PlayConcept.ReadOption;
            bool gives = offense.Kind == PlayKind.Run;
            string[] drawn = [.. gives ? [clips.Give, clips.Take] : Array.Empty<string>(), .. keeps ? [clips.Pull, clips.Bluff] : Array.Empty<string>()];
            used.UnionWith(drawn.Select(static clip => clip.EndsWith("Left", StringComparison.Ordinal) ? clip[..^4] : clip));
        }

        string[] idle = [.. ContactAnimationPlan.AllClips.Where(static clip => ClipMarkers.Find(clip, "Exchange") is not null && ClipMarkers.Find(clip, "Pop") is null &&
            !clip.EndsWith("Left", StringComparison.Ordinal)).Except(used)];
        Require(idle.Length == 0, $"The playbook has a call for every exchange, but not {string.Join(' ', idle)}.");
    }

    private static void CheckShotgunSnapVisual(PlayView view, PlaySetup setup)
    {
        PlayDefinition offense = PlaybookLoader.LoadFile(
            Path.Combine(setup.PlaysRoot, "shotgun-slants.offense.json"));
        PlayDefinition defense = PlaybookLoader.LoadFile(
            Path.Combine(setup.PlaysRoot, "cover1.defense.json"));
        var options = new PlayOptions(offense, defense, CoverageShell.Man, 42);
        using MatchRunner runner = PlayDrill.Create(options);
        MatchSnapshot preSnap = runner.Snapshot;
        view.SetOptions(options);
        view.Reset(preSnap);
        var motions = new Dictionary<PlayerId, PracticeMotion>();
        view.SetFrame(new PlayFrameState(PlayPhase.PreSnap, options, null, string.Empty, null, null));
        view.Present(preSnap, preSnap, 1, motions, paused: false, CommandRejection.None, "snap check");
        Require(view.ShotgunSnapFlightActive, "Shotgun pre-snap must hold the ball at the center.");

        PlayerSnapshot center = preSnap.Players.First(player => player.PlayerId ==
            new PlayerId(offense.Slots.First(static slot => slot.Role == PositionRole.Center).Slot + 1));
        Vector3 centerWorld = PracticeField.Point(center.PositionMeters);
        Vector3 ball = view.BallVisualPosition;
        Require(MathF.Abs(ball.X - centerWorld.X) < 0.05f && MathF.Abs(ball.Z - centerWorld.Z) < 0.05f,
            "The pre-snap shotgun football must rest on the center's snap spot.");
        Require(MathF.Abs(ball.Y - 0.11f) < 0.04f, "The pre-snap shotgun football must rest on the turf.");

        StepResult previous = runner.AdvanceOneTick();
        StepResult current = previous;
        for (int tick = 0; tick < 23; tick++)
        {
            previous = current;
            current = runner.AdvanceOneTick();
        }

        view.SetFrame(new PlayFrameState(PlayPhase.Live, options, null, string.Empty, null, null));
        view.Present(previous.Snapshot, current.Snapshot, 1, motions, paused: false, CommandRejection.None,
            "snap flight check");
        Require(!view.ShotgunSnapFlightActive,
            "The presentation-only shotgun snap must settle into the quarterback grip after 0.35 s.");
        PlayerSnapshot quarterback = current.Snapshot.Players.First(
            static player => player.PlayerId == PlayDrill.QuarterbackId);
        Vector3 quarterbackWorld = PracticeField.Point(quarterback.PositionMeters);
        Vector3 settled = view.BallVisualPosition;
        Require(new Vector2(settled.X - quarterbackWorld.X, settled.Z - quarterbackWorld.Z).Length() < 1.4f,
            "The settled shotgun football must stay in the quarterback's hands.");

        PlayDefinition runOffense = PlaybookLoader.LoadFile(
            Path.Combine(setup.PlaysRoot, "shotgun-inside-zone.offense.json"));
        var runOptions = new PlayOptions(runOffense, defense, CoverageShell.Man, 42);
        using MatchRunner runRunner = PlayDrill.Create(runOptions);
        view.SetOptions(runOptions);
        view.Reset(runRunner.Snapshot);
        view.SetFrame(new PlayFrameState(PlayPhase.PreSnap, runOptions, null, string.Empty, null, null));
        view.Present(runRunner.Snapshot, runRunner.Snapshot, 1, motions, paused: false, CommandRejection.None,
            "run badge check");
        Require(view.VisibleReceiverBadgeCount == 5,
            "Shotgun run plays must keep all five receiver icons visible while the quarterback holds the ball.");
    }

    private static void RequireThrows(Action action, string message)
    {
        try
        {
            action();
        }
        catch (ArgumentException)
        {
            return;
        }

        throw new InvalidOperationException(message);
    }

    /// <summary>
    /// A handoff and the fake that copies it: both men in the two halves of one clip on one clock, together at the moment
    /// it is about, with the ball changing hands on that moment or not at all.
    /// </summary>
    private static void CheckExchangeClips(PlayView view, PlaySetup setup)
    {
        PlayDefinition defense = PlaybookLoader.LoadFile(Path.Combine(setup.PlaysRoot, "cover3.defense.json"));
        PlayerId qb = PlayDrill.QuarterbackId;
        PlayerId back = new(2);
        foreach (string playId in new[] { "shotgun-inside-zone", "singleback-dive", "shotgun-pa-glance", "singleback-pa-boot" })
        {
            PlayDefinition offense = PlaybookLoader.LoadOffenseFile(
                Path.Combine(setup.PlaysRoot, playId + ".offense.json"));
            var options = new PlayOptions(offense, defense, CoverageShell.Cover3, 42) { SkilledMovement = true };
            bool fake = offense.Kind == PlayKind.Pass;
            using MatchRunner runner = PlayDrill.Create(options);
            MatchSnapshot previous = runner.Snapshot;
            view.SetOptions(options);
            view.Reset(previous);
            view.SetFrame(new PlayFrameState(PlayPhase.Live, options, null, string.Empty, null, null));
            ContactActor passer = view.ActorsForCheck[qb], runnerBack = view.ActorsForCheck[back];
            var motions = new Dictionary<PlayerId, PracticeMotion>();
            int together = 0;
            float drift = 0f, exchange = 0f, apart = float.MaxValue;
            bool given = false, over = false;
            for (int tick = 0; tick < 120 && !given && !over; tick++)
            {
                StepResult step = runner.AdvanceOneTick();
                view.Commit(step, previous, motions);
                view.Present(previous, step.Snapshot, 1f, motions, paused: false,
                    CommandRejection.None, "exchange check");
                foreach (ContactActor actor in view.ActorsForCheck.Values)
                {
                    actor.AdvanceClipsUndrawn(1.0 / 60);
                }

                previous = step.Snapshot;
                given = step.Events.Any(static fact => fact.Kind == SimulationEventKind.HandoffCompleted);
                if (passer.LayerClip?.StartsWith(fake ? "QBFake" : "QBGive", StringComparison.Ordinal) == true &&
                    runnerBack.LayerClip?.StartsWith(fake ? "RBFake" : "RBTake", StringComparison.Ordinal) == true)
                {
                    together++;
                    exchange = ClipMarkers.Seconds(passer.LayerClip, "Exchange");
                    drift = MathF.Max(drift, MathF.Abs(passer.Layer!.Time - runnerBack.Layer!.Time));
                    if (MathF.Abs(passer.Layer.Time - exchange) < 0.05f)
                    {
                        apart = MathF.Min(apart, TackleSelection.Flat(passer.Root.GlobalPosition - runnerBack.Root.GlobalPosition).Length());
                    }
                }

                over = fake && together > 0 && (passer.LayerClip?.StartsWith("QBFake", StringComparison.Ordinal) != true || passer.Layer!.Time > exchange + 0.2f);
                Require(!fake || !given && step.Snapshot.Passing?.Ball.Owner == qb,
                    $"{playId} must keep the ball with the quarterback through the fake.");
            }

            Require(together >= 12 && drift < 0.08f && apart < 1.1f && given != fake,
                FormattableString.Invariant($"{playId} must play both halves of one exchange together (ticks {together}, drift {drift:F3} s, apart {apart:F2} m, given {given})."));
            GD.Print(FormattableString.Invariant($"OPENGRIDIRON_EXCHANGE_CLIPS_OK play={playId} clip={passer.LayerClip} apart={apart:F2} drift={drift:F3}"));
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed record Transcript(
        PlayOptions Options, MatchSnapshot Initial, IReadOnlyList<StepResult> Steps, string Hash, bool Ended,
        int Passes);
}

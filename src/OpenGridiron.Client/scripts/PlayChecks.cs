// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;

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
        PresentTranscript(view, presentation);
        CheckView(practice, view);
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

    private static void CheckControls()
    {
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
        Require(PlayDrill.BackendId == "m4-play-v3", "The client targets the revised 11v11 practice backend.");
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

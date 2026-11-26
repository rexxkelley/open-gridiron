// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

/// <summary>
/// Headless M5 practice-session check. It runs three consecutive plays through the real PlayDrill authority,
/// rotates a pass and a run through the selection, derives the result HUD from committed facts, verifies the
/// quarterback command path and the absent defender binding, and presents the final result through the
/// production PlayView.
/// </summary>
internal static class PlaySessionChecks
{
    private const int MaximumTicks = 700;
    private const int Plays = 3;
    private const int RosterSize = 22;

    public static void Run(PlayPractice practice, PlayView view, PlaySetup setup)
    {
        ArgumentNullException.ThrowIfNull(practice);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(setup);
        CheckControls();
        CheckCommandOwnership(setup.Options);
        CheckInteractivePlay(practice, view);

        var session = new PlaySession(setup, maxPlaysOverride: Plays);
        var results = new List<PlayRepResult>(Plays);
        MatchSnapshot lastInitial = null!;
        MatchSnapshot lastFinal = null!;
        PlayOptions lastOptions = null!;
        int runIndex = FindRunIndex(setup);
        Require(runIndex >= 0, "The practice offense pool must contain at least one run concept.");

        for (int play = 0; play < Plays; play++)
        {
            PlayOptions options = play == 0 ? session.Start() : session.NextPlay();
            int defaultOffense = session.OffenseIndex;
            int defaultDefense = session.DefenseIndex;
            Require(defaultOffense == PlaySession.DefaultIndex(play, session.OffensePool.Count),
                $"The offense selection did not advance to the default index for play {play}.");
            Require(defaultDefense == PlaySession.DefaultIndex(play, session.DefensePool.Count),
                $"The defense selection did not advance to the default index for play {play}.");
            Require(options.Seed == setup.BaseSeed + (ulong)play,
                $"Play {play} did not use the rotating seed.");

            if (play == 1)
            {
                // Cycle the selection to the run concept so the three-play check covers pass and run.
                session.SelectOffense(runIndex - session.OffenseIndex);
                options = session.CurrentOptions;
                Require(options.Offense.Kind == PlayKind.Run,
                    "Cycling the pre-snap offense must select the run concept.");
            }

            Require(options.Offense.Slots.Count == 11 && options.Defense.Slots.Count == 11,
                "Every practice play must remain 11v11.");
            if (play == 0)
            {
                Require(options.Offense.Id == setup.Options.Offense.Id &&
                    options.Defense.Id == setup.Options.Defense.Id &&
                    options.Shell == PlayOptionsParser.ShellFor(options.Defense.Id),
                    "The first practice selection must mirror the parsed play defaults.");
            }

            using MatchRunner runner = PlayDrill.Create(options);
            MatchSnapshot initial = runner.Snapshot;
            CheckInitial(initial, options);
            var events = new List<SimulationEvent>();
            int ticks = 0;
            bool ended = false;
            while (ticks < MaximumTicks)
            {
                StepResult step = runner.AdvanceOneTick();
                ticks++;
                events.AddRange(step.Events);
                if (step.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended ||
                    step.Events.Any(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded))
                {
                    ended = true;
                    break;
                }
            }

            Require(ended || ticks == MaximumTicks,
                $"Play {play} neither reached the whistle nor the {MaximumTicks}-tick bound.");
            MatchSnapshot final = runner.Snapshot;
            PlayRepResult result = PlayRepResult.From(play, options, final, events, ticks, ended);
            CheckResult(result);
            session.CompletePlay(options, result);
            results.Add(result);
            lastInitial = initial;
            lastFinal = final;
            lastOptions = options;
            GD.Print(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"PRACTICE_PLAY n={play} offense={options.Offense.Id} defense={options.Defense.Id} kind={options.Offense.Kind} decision={result.Decision} target={TargetText(result.Target)} outcome={result.Chip} ticks={ticks} ended={ended}"));
        }

        Require(session.PlaysCompleted == Plays, "The session did not complete exactly three plays.");
        Require(session.LimitReached, "The bounded three-play session must reach its summary limit.");
        Require(results.Any(static result => result.Options.Offense.Kind == PlayKind.Pass),
            "The three-play session must include a pass concept.");
        Require(results.Any(static result => result.Options.Offense.Kind == PlayKind.Run),
            "The three-play session must include a run concept.");
        int passPlays = results.Count(static result => result.Options.Offense.Kind == PlayKind.Pass);
        int runPlays = results.Count(static result => result.Options.Offense.Kind == PlayKind.Run);
        string summary = PlayHudText.Summary(session);
        Require(summary.Contains("3/3", StringComparison.Ordinal) &&
            summary.Contains(FormattableString.Invariant($"pass {passPlays}"), StringComparison.Ordinal) &&
            summary.Contains(FormattableString.Invariant($"run {runPlays}"), StringComparison.Ordinal),
            "The session summary reflects the played pass and run concepts.");
        var rotation = new PlaySession(setup, maxPlaysOverride: Plays);
        rotation.Start();
        for (int play = 0; play < Plays; play++)
        {
            rotation.NextPlay();
        }

        Require(rotation.CurrentOptions.Seed == setup.BaseSeed + Plays &&
            rotation.OffenseIndex == PlaySession.DefaultIndex(Plays, rotation.OffensePool.Count),
            "The selection must advance to the next rotating seed after the bounded session.");
        var overlay = new PlaySession(setup);
        PlayOptions overlayOptions = overlay.Start();
        var selectionFrame = new PlayFrameState(PlayPhase.PreSnap, overlayOptions, overlay,
            PlayHudText.Focus(PlayDrill.QuarterbackId, overlayOptions), null, null);
        string selectionText = PlayHudText.Panel(selectionFrame);
        Require(session.OffensePool.All(id => selectionText.Contains(id, StringComparison.Ordinal)) &&
            session.DefensePool.All(id => selectionText.Contains(id, StringComparison.Ordinal)),
            "The pre-snap overlay must list every practice selection.");
        Require(selectionText.Contains("ENTER/A", StringComparison.Ordinal),
            "The pre-snap overlay must advertise the snap binding.");

        PlayRepResult presented = results[^1];
        practice.PresentResultForCheck(lastOptions, lastInitial, lastFinal, presented, session);
        Require(view.Frame?.Phase == PlayPhase.Result, "The production view publishes the result phase.");
        Require(view.SessionText.Contains(presented.Chip, StringComparison.Ordinal),
            "The result HUD publishes the committed outcome chip.");
        Require(view.SessionText.Contains(presented.Decision.ToString(), StringComparison.Ordinal),
            "The result HUD publishes the committed decision trace.");
        if (presented.Target is { } target)
        {
            Require(view.SessionText.Contains(FormattableString.Invariant($"P{target.Value}"),
                    StringComparison.Ordinal),
                "The result HUD publishes the committed target.");
        }

        Require(view.SessionText.Contains(FormattableString.Invariant($"{presented.Ticks} ticks"),
                StringComparison.Ordinal),
            "The result HUD publishes the committed tick count.");
        Require(view.StatusText.Contains("Play drill", StringComparison.Ordinal) &&
            view.StatusText.Contains("QB", StringComparison.Ordinal),
            "The production HUD identifies the practice play and quarterback read.");

        CheckResetFlow(practice);
        CheckResultText(results);
        int endedCount = results.Count(static result => result.Ended);
        GD.Print(FormattableString.Invariant(
            $"OPENGRIDIRON_PRACTICE_SESSION_OK plays={session.PlaysCompleted} ended={endedCount} selection={setup.OffensePool.Count}"));
    }

    private static void CheckControls()
    {
        Require(PlayControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.Enter, Pressed = true }) ==
            PlayCommand.Snap, "Enter snaps the practice play.");
        Require(PlayControls.CommandFor(new InputEventJoypadButton
        {
            ButtonIndex = JoyButton.A,
            Pressed = true
        }) == PlayCommand.Snap, "Gamepad A snaps the practice play.");
        Require(PlayControls.CommandFor(new InputEventKey
        {
            PhysicalKeycode = Key.Bracketright,
            Pressed = true
        }) == PlayCommand.SelectOffenseNext, "Bracket right cycles the offense.");
        Require(PlayControls.CommandFor(new InputEventKey
        {
            PhysicalKeycode = Key.Braceright,
            Pressed = true
        }) == PlayCommand.SelectDefenseNext, "Brace right cycles the defense.");
        Require(PlayControls.CommandFor(new InputEventKey
        {
            PhysicalKeycode = Key.Bracketright,
            ShiftPressed = true,
            Pressed = true
        }) == PlayCommand.SelectDefenseNext, "Shift+bracket right cycles the defense.");
        Require(PlayControls.CommandFor(new InputEventJoypadButton
        {
            ButtonIndex = JoyButton.DpadLeft,
            Pressed = true
        }) == PlayCommand.SelectOffensePrev, "D-pad left cycles the offense.");
        Require(PlayControls.CommandFor(new InputEventJoypadButton
        {
            ButtonIndex = JoyButton.RightShoulder,
            Pressed = true
        }) == PlayCommand.SelectDefenseNext, "Right bumper cycles the defense.");
        Require(PlayControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.E, Pressed = true }) ==
            PlayCommand.TargetNext, "E cycles the human throw target.");
        Require(PlayControls.CommandFor(new InputEventKey { PhysicalKeycode = Key.Space, Pressed = true }) ==
            PlayCommand.PassBlockHint, "Space remains the pass binding.");
    }

    private static void CheckCommandOwnership(PlayOptions options)
    {
        // The bound quarterback accepts movement through the validated envelope.
        using (MatchRunner runner = PlayDrill.Create(options))
        {
            var controller = new PlayController(runner);
            CommandReceipt movement = controller.Submit(PlayDrill.Controller, PlayDrill.QuarterbackId,
                new MoveIntent(0.4f, 0, false));
            Require(movement.IsScheduled, "The bound quarterback accepts a movement command.");
            StepResult step = runner.AdvanceOneTick();
            Require(step.AppliedCommands.Any(static command =>
                    command.PlayerId == PlayDrill.QuarterbackId),
                "The quarterback movement command executes at the intended tick.");
        }

        // The bound quarterback accepts a human pass; it becomes the committed ball action.
        using (MatchRunner runner = PlayDrill.Create(options))
        {
            var controller = new PlayController(runner);
            PlayerId receiver = FirstEligible(options);
            CommandReceipt pass = controller.Submit(PlayDrill.Controller, PlayDrill.QuarterbackId,
                default, new BallIntent(BallActionKind.Pass, receiver, PassStyle.Touch));
            Require(pass.IsScheduled, "The bound quarterback accepts a human pass.");
            StepResult step = runner.AdvanceOneTick();
            Require(step.AppliedCommands.Any(static command =>
                    command.Ball.Kind == BallActionKind.Pass),
                "The human pass executes at the intended tick.");
            bool released = step.Events.Any(static fact => fact.Kind == SimulationEventKind.PassReleased);
            for (int tick = 0; tick < 60 && !released; tick++)
            {
                released = runner.AdvanceOneTick().Events.Any(static fact =>
                    fact.Kind == SimulationEventKind.PassReleased);
            }

            Require(released, "A human pass must reach the committed release.");
        }

        // No defender is bound: submitting as controller 1 must be rejected, not faked.
        using (MatchRunner runner = PlayDrill.Create(options))
        {
            var controller = new PlayController(runner);
            var defender = new PlayerId(options.Offense.Slots.Count + 1);
            CommandReceipt rejected = controller.Submit(PlayDrill.Controller, defender, default);
            Require(rejected.Rejection == CommandRejection.UnauthorizedController,
                "An unbound defender must be rejected rather than driven by controller 1.");
        }
    }

    private static void CheckInteractivePlay(PlayPractice practice, PlayView view)
    {
        Require(practice.Session?.PlayIndex == 0, "The interactive session starts at play zero.");
        practice.ApplyForCheck(PlayCommand.Snap);
        Require(practice.Phase == PlayPhase.Live, "Snap starts the interactive practice play.");
        int guard = 0;
        while (practice.AdvanceForCheck() && guard++ < 500)
        {
            // The production loop advances one committed batch at a time.
        }

        Require(practice.Finished, "The interactive play terminates or reaches its bound.");
        PlayRepResult result = practice.Result ??
            throw new InvalidOperationException("The interactive play publishes no result.");
        Require(practice.Session?.PlaysCompleted == 1,
            "The interactive result increments the practice session count.");
        Require(result.Ticks > 0 && result.Chips.Count > 0,
            "The interactive result carries committed ticks and chips.");
        Require(view.SessionText.Contains(result.Chip, StringComparison.Ordinal) &&
            view.SessionText.Contains(FormattableString.Invariant($"{result.Ticks} ticks"),
                StringComparison.Ordinal),
            "The interactive result HUD publishes the committed outcome and tick count.");
        string chip = result.Chip;
        practice.ApplyForCheck(PlayCommand.Reset);
        practice.PresentForCheck();
        Require(practice.Phase == PlayPhase.PreSnap && practice.Result is not null,
            "Reset retains the previous result until the next snap.");
        Require(view.SessionText.Contains("PRACTICE SELECTION", StringComparison.Ordinal) &&
            view.SessionText.Contains(chip, StringComparison.Ordinal),
            "The next pre-snap overlay keeps the previous result visible.");
        practice.ApplyForCheck(PlayCommand.Snap);
        practice.PresentForCheck();
        Require(practice.Result is null, "The next snap clears the previous result.");
    }

    private static void CheckResetFlow(PlayPractice practice)
    {
        int before = practice.Session?.PlayIndex ?? -1;
        practice.ApplyForCheck(PlayCommand.Reset);
        Require(practice.Current.Tick.Value == 0,
            "Reset constructs the next play at tick zero.");
        Require((practice.Session?.PlayIndex ?? -1) == before + 1,
            "Reset advances to the next selected play.");
        Require(!practice.Finished, "The next pre-snap play is not a finished result.");

        string selection = practice.Options.Offense.Id;
        practice.ApplyForCheck(PlayCommand.SelectOffenseNext);
        Require(practice.Options.Offense.Id != selection && practice.Current.Tick.Value == 0,
            "Pre-snap offense cycling rebuilds the runner for the selected play.");

        practice.ApplyForCheck(PlayCommand.Snap);
        Require(practice.Phase == PlayPhase.Live, "Snap starts the live practice play.");
    }

    private static void CheckResultText(IReadOnlyList<PlayRepResult> results)
    {
        foreach (PlayRepResult result in results)
        {
            Require(result.Chips.Count > 0 && !string.IsNullOrWhiteSpace(result.Chip),
                "Every result publishes at least one committed outcome chip.");
            string text = PlayHudText.Result(result, null);
            Require(text.Contains(result.Chip, StringComparison.Ordinal) &&
                text.Contains(result.Decision.ToString(), StringComparison.Ordinal) &&
                text.Contains(FormattableString.Invariant($"{result.Ticks} ticks"), StringComparison.Ordinal),
                "The result HUD text is derived from the committed decision, outcome and tick count.");
        }
    }

    private static void CheckInitial(MatchSnapshot initial, PlayOptions options)
    {
        Require(initial.Players.Count == RosterSize, "Every practice play initializes 22 players.");
        Require(initial.Intelligence?.Players.Count == RosterSize,
            "Every practice play publishes 22 assignment rows at tick zero.");
        Require(initial.Contact?.Players.Count == RosterSize,
            "Every practice play publishes the contact projection at tick zero.");
        Require(options.Shell == PlayOptionsParser.ShellFor(options.Defense.Id),
            "The coverage shell is derived from the defense fixture id.");
    }

    private static void CheckResult(PlayRepResult result)
    {
        Require(Enum.IsDefined(result.Decision), "The result publishes a defined decision trace.");
        Require(result.Target is null or { Value: > 1 and <= RosterSize },
            "The result target is an eligible roster participant.");
        Require(Enum.IsDefined(result.DecisiveKind ?? SimulationEventKind.PracticeRepEnded),
            "The decisive outcome is a committed event kind.");
        Require(result.Ticks > 0, "A completed rep publishes at least one committed tick.");
        Require(result.Chips.Count > 0, "A completed rep publishes result chips.");
    }

    private static int FindRunIndex(PlaySetup setup)
    {
        for (int index = 0; index < setup.OffensePool.Count; index++)
        {
            if (setup.OffenseDefinitions[setup.OffensePool[index]].Kind == PlayKind.Run)
            {
                return index;
            }
        }

        return -1;
    }

    private static PlayerId FirstEligible(PlayOptions options)
    {
        for (int slot = 1; slot < options.Offense.Slots.Count; slot++)
        {
            if (options.Offense.Slots[slot].Eligible)
            {
                return new PlayerId(slot + 1);
            }
        }

        return new PlayerId(2);
    }

    private static string TargetText(PlayerId? target) =>
        target is { } selected ? FormattableString.Invariant($"P{selected.Value}") : "-";

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

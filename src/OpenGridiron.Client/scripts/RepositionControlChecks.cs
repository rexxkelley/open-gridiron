// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using NumericsVector2 = System.Numerics.Vector2;

namespace OpenGridiron.Client;

/// <summary>
/// Headless #23 verification: selecting a defender, stepping the committed alignment through keyboard and gamepad,
/// a refused offside step leaving the authoritative state untouched, the one-shot rule after an accepted step and
/// the pending target resetting when the defender or prepared play changes and at the snap.
/// </summary>
internal static class RepositionControlChecks
{
    public static void Run(Node3D host)
    {
        ArgumentNullException.ThrowIfNull(host);
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();

        VerifyKeyboardStepAndRebuildReset(host, catalog);
        VerifyRefusedOffsideAndSnapReset(host, catalog);
        VerifyGamepadStep(host, catalog);
        GD.Print("OPENGRIDIRON_EXHIBITION_REPOSITION_OK keyboard=committed gamepad=committed offside=refused reset=defender,play,snap");
    }

    private static void VerifyKeyboardStepAndRebuildReset(Node3D host, TeamCatalog catalog)
    {
        ExhibitionController controller = CreateHumanDefenseController(host, catalog, seed: 211);
        try
        {
            AdvanceToHumanDefensePreSnap(controller);
            ExhibitionPlayCallerUi caller = controller.PlayCaller;
            ExhibitionSnapshot snap = controller.Match.Snapshot;
            Require(caller.IsPreSnapBarVisible, "Human defense PreSnap must show the pre-snap bar.");
            Require(caller.HasDefenderStepControlForCheck,
                "The defense pre-snap bar must expose the #23 step control.");
            Require(caller.HasDefenderRepositionHintForCheck &&
                    caller.DefenderRepositionHintForCheck.Contains("STEP DEFENDER", StringComparison.Ordinal),
                $"The step hint must name the control, got '{caller.DefenderRepositionHintForCheck}'.");

            PlayerId beforeSwitch = controller.ControlledDefenderForCheck;
            controller.HandleUnhandledInputForCheck(KeyPress(Key.Left));
            Require(controller.RepositionPendingForCheck is not null,
                "A Left arrow must arm a pending defender step.");
            controller.HandleUnhandledInputForCheck(KeyPress(Key.Tab));
            Require(controller.ControlledDefenderForCheck != beforeSwitch,
                "Tab must still cycle to a different defender on human defense.");
            PlayerId selectedDefender = controller.ControlledDefenderForCheck;
            Require(controller.RepositionPendingForCheck is null,
                "Switching the selected defender must clear the pending step.");
            Require(DefenderRepositionControl.TryCommittedAlignment(snap, controller.ControlledDefenderForCheck,
                    out NumericsVector2 baseline),
                "The selected defender must publish a committed play-frame alignment.");

            // A prepared-play rebuild (strength call) drops the pending target and the committed override. The
            // UI must read the restored called alignment, not keep the abandoned preview.
            controller.HandleUnhandledInputForCheck(KeyPress(Key.Right));
            Require(controller.RepositionPendingForCheck is not null,
                "The step control must arm before a strength rebuild.");
            DefensiveStrengthState? strengthState = controller.Match.Snapshot.DefensiveStrength;
            Require(strengthState is { Eligible: true },
                "The defensive strength call must be eligible for the rebuild check.");
            DefensiveStrengthCall nextCall = DefensiveStrengthCue.NextCall(strengthState!);
            Require(controller.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.SetDefensiveStrength,
                strengthCall: nextCall), "The strength call must be admitted before the snap.");
            controller.AdvanceOneAuthoritativeTick();
            ExhibitionSnapshot rebuilt = controller.Match.Snapshot;
            Require(rebuilt.Phase == ExhibitionPhase.PreSnap,
                "A strength call must keep the defense in PreSnap.");
            Require(controller.ControlledDefenderForCheck == selectedDefender,
                "A strength rebuild must keep the selected defender.");
            Require(controller.RepositionPendingForCheck is null,
                "A prepared-play rebuild must clear the pending step.");
            NumericsVector2 calledAlignment = ExpectedAlignedAlignment(controller, rebuilt,
                controller.ControlledDefenderForCheck, nextCall);
            Require(DefenderRepositionControl.TryCommittedAlignment(rebuilt, controller.ControlledDefenderForCheck,
                    out NumericsVector2 restored) &&
                NumericsVector2.Distance(restored, calledAlignment) < 0.01f,
                $"A strength call must restore the called alignment (expected {calledAlignment}, got {restored}).");
            Require(caller.DefenderRepositionHintForCheck.Contains("STEP DEFENDER", StringComparison.Ordinal),
                $"The hint must return to the neutral step prompt, got '{caller.DefenderRepositionHintForCheck}'.");

            // An offensive audible rebuilds the prepared play too. The pending preview must clear and the displayed
            // alignment must read the newly called defense, not the abandoned step or the previous strength set.
            var audibles = controller.Match.GetAudibleOffensePlayIds();
            string? audible = audibles.FirstOrDefault(id =>
                !string.Equals(id, rebuilt.SelectedOffensePlayId, StringComparison.Ordinal));
            Require(audible is not null,
                "The prepared AI formation must offer a different legal audible for the rebuild check.");
            controller.HandleUnhandledInputForCheck(KeyPress(Key.Left));
            Require(controller.RepositionPendingForCheck is not null,
                "The step control must arm before an offensive audible.");
            Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.Audible,
                playId: audible), "The offensive audible must be admitted before the snap.");
            controller.AdvanceOneAuthoritativeTick();
            ExhibitionSnapshot afterAudible = controller.Match.Snapshot;
            Require(afterAudible.Phase == ExhibitionPhase.PreSnap &&
                    string.Equals(afterAudible.SelectedOffensePlayId, audible, StringComparison.Ordinal),
                "The audible must rebuild the prepared play in PreSnap.");
            Require(controller.RepositionPendingForCheck is null,
                "An offensive audible must clear the pending defender step.");
            Require(controller.ControlledDefenderForCheck == selectedDefender,
                "An audible must keep the selected defender.");
            DefensiveStrengthCall audibleStrength = afterAudible.DefensiveStrength?.Call ?? DefensiveStrengthCall.Auto;
            NumericsVector2 audibleAlignment = ExpectedAlignedAlignment(controller, afterAudible,
                controller.ControlledDefenderForCheck, audibleStrength);
            Require(DefenderRepositionControl.TryCommittedAlignment(afterAudible,
                    controller.ControlledDefenderForCheck, out NumericsVector2 currentAlignment) &&
                NumericsVector2.Distance(currentAlignment, audibleAlignment) < 0.01f,
                $"An audible must restore the called alignment (expected {audibleAlignment}, got {currentAlignment}).");
            Require(caller.DefenderRepositionHintForCheck.Contains("STEP DEFENDER", StringComparison.Ordinal),
                $"The hint must reset after an audible, got '{caller.DefenderRepositionHintForCheck}'.");

            // Legal keyboard nudge: Right arrow moves toward negative play-frame Y, and the next tick publishes
            // the moved defender in the committed snapshot.
            PlayerId defender = controller.ControlledDefenderForCheck;
            controller.HandleUnhandledInputForCheck(KeyPress(Key.Right));
            NumericsVector2 target = currentAlignment - new NumericsVector2(0, DefenderRepositionControl.StepMeters);
            Require(controller.RepositionPendingForCheck is { } pending &&
                NumericsVector2.Distance(pending, target) < 0.001f,
                $"The pending target must be {target}, got {controller.RepositionPendingForCheck}.");
            Require(caller.DefenderRepositionHintForCheck.Contains("STEP PENDING", StringComparison.Ordinal),
                $"The hint must expose the pending target, got '{caller.DefenderRepositionHintForCheck}'.");

            string beforeHash = afterAudible.StateHash;
            controller.HandleUnhandledInputForCheck(KeyPress(Key.Enter));
            Require(controller.Match.Snapshot.Phase == ExhibitionPhase.PreSnap,
                "Enter with a pending step must commit the step instead of snapping.");
            Require(controller.RepositionPendingForCheck is null,
                "An accepted step must clear the pending target.");
            Require(!controller.IsRepositionUsedThisSnapForCheck,
                "The UI must wait for an authoritative commit before marking a step used.");
            ExhibitionCommit commit = controller.AdvanceOneAuthoritativeTick();
            Require(commit.Events.Any(static e => e.Kind == ExhibitionEventKind.RepositionDefender),
                "The tick after a legal step must publish a RepositionDefender event.");
            Require(commit.After.StateHash != beforeHash,
                "A legal step must change the committed state hash.");
            Require(DefenderRepositionControl.TryCommittedAlignment(commit.After, defender,
                    out NumericsVector2 committed) &&
                NumericsVector2.Distance(committed, target) < 0.01f,
                $"The committed defender must move to {target}, got {committed}.");
            Require(controller.ControlledDefenderForCheck == defender,
                "The adjusted defender must stay selected when the move commits.");
            Require(caller.DefenderRepositionHintForCheck.Contains("STEP USED", StringComparison.Ordinal),
                $"The hint must announce the one-shot rule, got '{caller.DefenderRepositionHintForCheck}'.");

            // The control refuses to arm a second shift and the authority independently rejects a direct retry.
            string afterStepHash = controller.Match.Snapshot.StateHash;
            controller.HandleUnhandledInputForCheck(KeyPress(Key.Left));
            Require(controller.RepositionPendingForCheck is null &&
                    caller.DefenderRepositionHintForCheck.Contains("one adjustment", StringComparison.OrdinalIgnoreCase),
                "A second shift in the same snap must be refused without arming a pending step.");
            Require(!controller.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.RepositionDefender,
                    defenderPlayerId: defender.Value,
                    defenderAlignmentMeters: target + new NumericsVector2(0, DefenderRepositionControl.StepMeters)),
                "The authority must reject a second RepositionDefender in the same snap.");
            Require(controller.Match.Snapshot.StateHash == afterStepHash,
                "A refused second shift must leave the committed state hash unchanged.");

            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_REPOSITION_KEYBOARD_OK defender={defender.Value} target=({target.X:0.00},{target.Y:0.00})"));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    private static void VerifyRefusedOffsideAndSnapReset(Node3D host, TeamCatalog catalog)
    {
        ExhibitionController controller = CreateHumanDefenseController(host, catalog, seed: 227);
        try
        {
            AdvanceToHumanDefensePreSnap(controller);
            ExhibitionPlayCallerUi caller = controller.PlayCaller;
            ExhibitionSnapshot snap = controller.Match.Snapshot;
            PlayerId defender = controller.ControlledDefenderForCheck;
            Require(DefenderRepositionControl.TryCommittedAlignment(snap, defender, out NumericsVector2 baseline),
                "The selected defender must publish a committed alignment.");

            int presses = 0;
            while (controller.RepositionPendingForCheck is not { } pending ||
                   pending.X >= PreSnapReposition.NeutralZoneFrontMeters)
            {
                controller.HandleUnhandledInputForCheck(KeyPress(Key.Up));
                presses++;
                Require(presses < 40, "An offside target must be reachable by bounded Up-arrow steps.");
            }

            string beforeHash = snap.StateHash;
            controller.HandleUnhandledInputForCheck(KeyPress(Key.Enter));
            Require(controller.Match.Snapshot.Phase == ExhibitionPhase.PreSnap,
                "A refused offside step must not snap the ball.");
            Require(controller.RepositionPendingForCheck is null,
                "A refused step must clear the pending target.");
            Require(caller.DefenderRepositionHintForCheck.Contains("neutral zone", StringComparison.OrdinalIgnoreCase),
                $"The refusal must name the neutral zone, got '{caller.DefenderRepositionHintForCheck}'.");
            Require(controller.Match.Snapshot.StateHash == beforeHash,
                "A refused offside step must leave the authoritative state hash unchanged.");
            Require(DefenderRepositionControl.TryCommittedAlignment(controller.Match.Snapshot, defender,
                    out NumericsVector2 afterRefusal) &&
                NumericsVector2.Distance(afterRefusal, baseline) < 0.01f,
                "A refused offside step must leave the displayed alignment unchanged.");

            // Arm a fresh pending target, then let the AI offense snap. The snap must clear the preview and hide
            // the control for the live play.
            controller.HandleUnhandledInputForCheck(KeyPress(Key.Right));
            Require(controller.RepositionPendingForCheck is not null,
                "The control must re-arm after a refused step on the same snap.");
            Require(!controller.Hud.BannerVisible,
                "A fresh pending step must dismiss the previous refusal.");
            for (int tick = 0; tick < 1200 && controller.Match.Snapshot.Phase == ExhibitionPhase.PreSnap; tick++)
            {
                controller.AdvanceOneAuthoritativeTick();
            }

            Require(controller.Match.Snapshot.Phase == ExhibitionPhase.LivePlay,
                $"The AI offense must snap after the pending step (phase {controller.Match.Snapshot.Phase}).");
            Require(controller.RepositionPendingForCheck is null,
                "The snap must clear the pending defender step.");
            Require(!caller.HasDefenderRepositionHintForCheck,
                "The step hint must hide once the ball is live.");
            controller.HandleUnhandledInputForCheck(KeyPress(Key.Right));
            Require(controller.RepositionPendingForCheck is null,
                "A live-play arrow must not arm a defender step (wrong phase).");
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_REPOSITION_OFFSIDE_OK presses={presses} baseline=({baseline.X:0.00},{baseline.Y:0.00})"));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    private static void VerifyGamepadStep(Node3D host, TeamCatalog catalog)
    {
        ExhibitionController controller = CreateHumanDefenseController(host, catalog, seed: 239);
        try
        {
            AdvanceToHumanDefensePreSnap(controller);
            ExhibitionPlayCallerUi caller = controller.PlayCaller;
            ExhibitionSnapshot snap = controller.Match.Snapshot;
            PlayerId beforeSwitch = controller.ControlledDefenderForCheck;
            controller.HandleUnhandledInputForCheck(ButtonPress(JoyButton.DpadUp));
            Require(controller.ControlledDefenderForCheck != beforeSwitch,
                "D-pad Up/FocusNext must still select a different defender.");
            PlayerId defender = controller.ControlledDefenderForCheck;
            Require(DefenderRepositionControl.TryCommittedAlignment(snap, defender, out NumericsVector2 baseline),
                "The gamepad-selected defender must publish a committed alignment.");

            controller.HandleUnhandledInputForCheck(Stick(JoyAxis.RightX, 0.9f));
            controller.HandleUnhandledInputForCheck(Stick(JoyAxis.RightX, 0f));
            NumericsVector2 target = baseline - new NumericsVector2(0, DefenderRepositionControl.StepMeters);
            Require(controller.RepositionPendingForCheck is { } pending &&
                NumericsVector2.Distance(pending, target) < 0.001f,
                $"A right-stick flick must arm {target}, got {controller.RepositionPendingForCheck}.");
            Require(caller.DefenderRepositionHintForCheck.Contains("STEP PENDING", StringComparison.Ordinal),
                "The gamepad step must update the pre-snap hint.");

            controller.HandleUnhandledInputForCheck(ButtonPress(JoyButton.A));
            Require(controller.Match.Snapshot.Phase == ExhibitionPhase.PreSnap,
                "A with a pending step must commit the step instead of snapping.");
            controller.AdvanceOneAuthoritativeTick();
            Require(DefenderRepositionControl.TryCommittedAlignment(controller.Match.Snapshot, defender,
                    out NumericsVector2 committed) &&
                NumericsVector2.Distance(committed, target) < 0.01f,
                $"Gamepad A must commit {target}, got {committed}.");
            Require(controller.IsRepositionUsedThisSnapForCheck,
                "The one-shot marker must survive on the committed play.");
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_REPOSITION_GAMEPAD_OK defender={defender.Value} target=({target.X:0.00},{target.Y:0.00})"));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    private static ExhibitionController CreateHumanDefenseController(Node3D host, TeamCatalog catalog, ulong seed)
    {
        var config = new ExhibitionConfig(
            HomeTeamId: catalog.Teams[1].Id,
            AwayTeamId: catalog.Teams[0].Id,
            HomeControl: ControlMode.Human,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: seed,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        return controller;
    }

    private static NumericsVector2 ExpectedAlignedAlignment(ExhibitionController controller,
        ExhibitionSnapshot snapshot, PlayerId defender, DefensiveStrengthCall call)
    {
        PlayDefinition offense = controller.Match.OffensePlaybook[snapshot.SelectedOffensePlayId!];
        PlayDefinition defense = controller.Match.DefensePlaybook[snapshot.SelectedDefensePlayId!];
        PlayDefinition aligned = DefensiveStrength.AlignedDefense(
            new PlayOptions(offense, defense) { DefensiveStrengthCall = call });
        int index = defender.Value - offense.Slots.Count - 1;
        Require(index >= 0 && index < aligned.Slots.Count,
            $"Player {defender.Value} is not a defensive roster slot.");
        PlaySlot slot = aligned.Slots.OrderBy(static slot => slot.Slot).ElementAt(index);
        return slot.AlignmentMeters;
    }

    private static void AdvanceToHumanDefensePreSnap(ExhibitionController controller)
    {
        StepUntil(controller, static s => s.Phase == ExhibitionPhase.CoinToss, 20, "CoinToss");
        for (int i = 0; i < 3000; i++)
        {
            ExhibitionSnapshot snap = controller.Match.Snapshot;
            if (snap.Phase == ExhibitionPhase.PreSnap && !snap.DownDistance.IsKickoff &&
                snap.Possession == TeamSide.Away && snap.DefensiveStrength is { Eligible: true })
            {
                return;
            }

            TeamSide deciding = snap.PendingPenalties.IsDefaultOrEmpty
                ? TeamSide.Home
                : snap.PendingPenalties[0].OffendingTeam == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
            if (snap.Phase == ExhibitionPhase.PenaltyEnforcement && !snap.PendingPenalties.IsDefaultOrEmpty &&
                deciding == TeamSide.Home)
            {
                controller.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.AcceptPenalty);
            }
            else if (snap.DownDistance.IsKickoff &&
                     snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap &&
                     (snap.KickingTeam ?? snap.Possession) == TeamSide.Home)
            {
                controller.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.KickIntent,
                    kick: ExhibitionKickMeter.BuildIntent(KickKind.Kickoff, 0.90f, 0f, 0.52f));
            }
            else if (!snap.DownDistance.IsKickoff && snap.Phase == ExhibitionPhase.PlaySelection &&
                     snap.Possession == TeamSide.Away && snap.SelectedDefensePlayId is null)
            {
                controller.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.SelectDefensePlay,
                    playId: "cover2");
            }
            else if (!snap.DownDistance.IsKickoff && snap.Phase == ExhibitionPhase.PlaySelection &&
                     snap.Possession == TeamSide.Home && snap.SelectedOffensePlayId is null)
            {
                controller.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.SelectOffensePlay,
                    playId: "shotgun-slants");
            }
            else if (!snap.DownDistance.IsKickoff && snap.Phase == ExhibitionPhase.PreSnap &&
                     snap.Possession == TeamSide.Home)
            {
                controller.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.Snap);
            }

            controller.AdvanceOneAuthoritativeTick();
        }

        throw new InvalidOperationException(
            $"Failed to reach a human-defense PreSnap (phase={controller.Match.Snapshot.Phase}, " +
            $"possession={controller.Match.Snapshot.Possession}).");
    }

    private static void StepUntil(ExhibitionController controller, Func<ExhibitionSnapshot, bool> predicate,
        int maxTicks, string label)
    {
        for (int i = 0; i < maxTicks; i++)
        {
            if (predicate(controller.Match.Snapshot))
            {
                return;
            }

            controller.AdvanceOneAuthoritativeTick();
        }

        throw new InvalidOperationException(
            $"Timed out waiting for '{label}' after {maxTicks} ticks (current phase: {controller.Match.Snapshot.Phase}).");
    }

    private static InputEventKey KeyPress(Key key) => new() { PhysicalKeycode = key, Pressed = true };

    private static InputEventJoypadButton ButtonPress(JoyButton button) =>
        new() { ButtonIndex = button, Pressed = true };

    private static InputEventJoypadMotion Stick(JoyAxis axis, float value) =>
        new() { Axis = axis, AxisValue = value };

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

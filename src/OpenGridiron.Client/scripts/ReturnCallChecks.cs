// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// Headless #37 verification: the receiving human sees the kickoff return strip beside the kicking caller,
/// the displayed call is the one committed and executed by the live kick, a punt adds Fair Catch, and the
/// strip stays out of the ordinary scrimmage caller.
/// </summary>
internal static class ReturnCallChecks
{
    public static void Run(Node3D host)
    {
        ArgumentNullException.ThrowIfNull(host);
        TeamCatalog catalog = TeamCatalog.LoadDefaultTeams();
        var config = new ExhibitionConfig(
            HomeTeamId: catalog.Teams[1].Id,
            AwayTeamId: catalog.Teams[0].Id,
            HomeControl: ControlMode.Human,
            AwayControl: ControlMode.Human,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 42,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            StepUntil(controller, static snapshot => snapshot.Phase == ExhibitionPhase.CoinToss, 30, "CoinToss");
            Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive),
                "The coin toss must be admitted for the human away team.");
            StepUntil(controller, static snapshot => snapshot.DownDistance.IsKickoff &&
                snapshot.KickingTeam is not null &&
                snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap, 600, "KickoffSelection");

            ExhibitionPlayCallerUi caller = controller.PlayCaller;
            ExhibitionSnapshot kickoff = controller.Match.Snapshot;
            TeamSide kicking = kickoff.KickingTeam!.Value;
            TeamSide receiving = kicking == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
            Require(caller.IsReturnSelectionVisible, "The receiving human must see the return strip on a kickoff.");
            Require(caller.HasReturnCallControlForCheck(ReturnVariant.Middle) &&
                    caller.HasReturnCallControlForCheck(ReturnVariant.Left) &&
                    caller.HasReturnCallControlForCheck(ReturnVariant.Right),
                "A kickoff return strip must offer Middle, Left and Right.");
            Require(!caller.HasReturnCallControlForCheck(ReturnVariant.FairCatch),
                "A kickoff must not offer Fair Catch.");

            Require(caller.ActivateReturnCallControlForCheck(ReturnVariant.Left),
                "The Left return control must be pressable.");
            controller.AdvanceOneAuthoritativeTick();
            ExhibitionSnapshot committed = controller.Match.Snapshot;
            Require(committed.ReturnCall == ReturnVariant.Left,
                $"The authority must commit the displayed Left call, got {committed.ReturnCall}.");
            Require(caller.SelectedReturnCallForCheck == ReturnVariant.Left,
                "The strip must display the committed call.");
            Require(!caller.ActivateReturnCallControlForCheck(ReturnVariant.Right),
                "A committed kickoff call must disable the other return controls.");

            ReturnVariant displayed = caller.SelectedReturnCallForCheck!.Value;
            Require(controller.TrySubmitGameCommand(kicking, ExhibitionCommandKind.KickIntent,
                    kick: new KickIntent(KickKind.Kickoff, 0.82f, 0f, MathF.PI / 4)),
                "The kicking team must be able to kick after the return call.");
            controller.AdvanceOneAuthoritativeTick();
            KickLiveSnapshot live = controller.Match.Snapshot.KickLive ??
                throw new InvalidOperationException("The kickoff must become a live kick.");
            Require(live.ReturnCall == displayed,
                $"The executed live kick must carry the displayed call: displayed={displayed} live={live.ReturnCall}.");
            Require(controller.Match.Snapshot.Phase == ExhibitionPhase.LivePlay,
                "The kickoff must be in LivePlay after the kick intent.");

            StepUntil(controller, static snapshot => snapshot.Phase == ExhibitionPhase.PlaySelection ||
                snapshot.Phase == ExhibitionPhase.Final, 1200, "ScrimmageSelection");
            ExhibitionSnapshot scrimmage = controller.Match.Snapshot;
            Require(scrimmage.Phase == ExhibitionPhase.PlaySelection || scrimmage.Phase == ExhibitionPhase.Final,
                "The kickoff must resolve into the next selection phase.");
            if (scrimmage.Phase == ExhibitionPhase.PlaySelection && !scrimmage.DownDistance.IsKickoff)
            {
                caller.SettleFadesForCheck();
                Require(!caller.IsReturnSelectionVisible,
                    "The ordinary scrimmage caller must not show the return strip.");
            }

            VerifyPuntReturnMenu(host, scrimmage, catalog.Teams[0]);
            VerifyKickReturnSheetAgainstAi(host, catalog);
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_RETURN_CALLS_OK kickoff={displayed} displayed=executed puntFairCatch=True scrimmageHidden=True aiKickoffSheet=True"));
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    /// <summary>
    /// Against an AI kicker the receiving human calls the return from the play-caller sheet (Middle, Left, Right),
    /// not from the top-right strip, and the card's call is the one the authority commits.
    /// </summary>
    private static void VerifyKickReturnSheetAgainstAi(Node3D host, TeamCatalog catalog)
    {
        var config = new ExhibitionConfig(
            HomeTeamId: catalog.Teams[1].Id,
            AwayTeamId: catalog.Teams[0].Id,
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Human,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 42,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            StepUntil(controller, static snapshot => snapshot.Phase == ExhibitionPhase.CoinToss, 30, "CoinToss");
            Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive),
                "The coin toss must be admitted for the human away team.");
            ExhibitionPlayCallerUi caller = controller.PlayCaller;
            StepUntil(controller, snapshot => snapshot.DownDistance.IsKickoff &&
                caller.VisibleCards.Any(static card => card.ActionKind == PlayCardActionKind.ReturnCall), 600,
                "KickReturnSheet");
            caller.SettleFadesForCheck();
            Require(caller.IsPlayCallerVisible && !caller.IsReturnSelectionVisible,
                "Against an AI kicker the return calls must be in the caller sheet, with no top-right strip.");
            Require(caller.VisibleCards.Select(static card => card.ReturnCall)
                    .SequenceEqual(new ReturnVariant?[] { ReturnVariant.Middle, ReturnVariant.Left, ReturnVariant.Right }) &&
                    caller.CallerHeaderForCheck.EndsWith("KICK RETURN", StringComparison.Ordinal),
                $"The kick-return sheet must offer Middle, Left and Right (header '{caller.CallerHeaderForCheck}').");
            Require(caller.FocusCardByKeyForCheck("return-right") && caller.ActivateFocusedCardForCheck(),
                "The Kick Return Right card must activate.");
            controller.AdvanceOneAuthoritativeTick();
            Require(controller.Match.Snapshot.ReturnCall == ReturnVariant.Right,
                $"The authority must commit the Right card's call, got {controller.Match.Snapshot.ReturnCall}.");
            caller.SettleFadesForCheck();
            Require(!caller.VisibleCards.Any(static card => card.ActionKind == PlayCardActionKind.ReturnCall) ||
                    !caller.IsPlayCallerVisible,
                "The return sheet must close once the call is committed.");
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    /// <summary>The punt strip is verified against the production UI with a patched fourth-down snapshot.</summary>
    private static void VerifyPuntReturnMenu(Node3D host, ExhibitionSnapshot snapshot, TeamDefinition receivingTeam)
    {
        DownDistanceState fourthDown = snapshot.DownDistance with
        {
            Down = 4,
            IsKickoff = false,
            IsTryAttempt = false
        };
        ExhibitionSnapshot puntLook = snapshot with
        {
            Phase = ExhibitionPhase.PreSnap,
            DownDistance = fourthDown
        };
        var caller = new ExhibitionPlayCallerUi();
        host.AddChild(caller);
        ReturnVariant? pressed = null;
        caller.ReturnCallRequested += variant => pressed = variant;
        try
        {
            caller.ShowReturnSelection(puntLook, receivingTeam, kickoff: false, committed: null);
            Require(caller.IsReturnSelectionVisible, "The fourth-down punt look must show the return strip.");
            Require(caller.HasReturnCallControlForCheck(ReturnVariant.FairCatch),
                "The punt return strip must offer Fair Catch.");
            Require(caller.ReturnCallLabelsForCheck.Contains("FAIR CATCH", StringComparer.Ordinal),
                $"The punt return strip must label Fair Catch, got [{string.Join(", ", caller.ReturnCallLabelsForCheck)}].");
            Require(caller.ActivateReturnCallControlForCheck(ReturnVariant.FairCatch),
                "The Fair Catch return control must be pressable.");
            Require(pressed == ReturnVariant.FairCatch,
                "The Fair Catch control must dispatch the return variant.");
            caller.HideReturnSelection();
            caller.SettleFadesForCheck();
            Require(!caller.IsReturnSelectionVisible, "The return strip must hide when the return window closes.");
        }
        finally
        {
            host.RemoveChild(caller);
            caller.QueueFree();
        }
    }

    private static void StepUntil(ExhibitionController controller, Func<ExhibitionSnapshot, bool> predicate,
        int maximumTicks, string label)
    {
        for (int tick = 0; tick < maximumTicks; tick++)
        {
            if (predicate(controller.Match.Snapshot))
            {
                return;
            }

            controller.AdvanceOneAuthoritativeTick();
        }

        throw new InvalidOperationException(
            $"Timed out waiting for '{label}' after {maximumTicks} ticks (phase {controller.Match.Snapshot.Phase}).");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}

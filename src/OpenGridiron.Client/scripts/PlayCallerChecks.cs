// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// Deterministic headless checks for Issue #7 (controller-first play selection with procedural play
/// diagrams, offense & defense categories/filters, favorites, recents), Issue #37 (phase-specific
/// PAT defense and fourth-down special-teams menus), Issue #55 (pause menu exclusive layering,
/// input blocking, and exact focus restoration across offense, defense, special teams, and pre-snap),
/// and Issues #22/#23 (validated defensive strength and pre-snap defender selection controls).
/// Wired into <c>--exhibition-check</c>.
/// </summary>
internal static class PlayCallerChecks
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
            QuarterLengthSeconds: 300,
            OvertimeEnabled: true);

        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);

        try
        {
            VerifyPlaybookCatalogAndDiagrams(controller);
            VerifyOffenseAndDefenseCategoryBrowsing(controller);
            VerifyPhaseSpecificSpecialTeams(host, controller);
            VerifyPauseExclusivityAndFocusRestore(host, controller, catalog);
            VerifyDefensePreSnapAdjustmentControls(host, catalog);
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }

        GD.Print("OPENGRIDIRON_PLAY_CALLER_AND_PAUSE_OK offense=26 defense=14 diagrams=procedural pauseExclusivity=verified defensePreSnap=verified");
    }

    private static void VerifyPlaybookCatalogAndDiagrams(ExhibitionController controller)
    {
        IReadOnlyDictionary<string, PlayDefinition> offenseBook = controller.Match.OffensePlaybook;
        IReadOnlyDictionary<string, PlayDefinition> defenseBook = controller.Match.DefensePlaybook;

        Require(offenseBook.Count >= 26, $"Expected at least 26 offensive plays, found {offenseBook.Count}.");
        Require(defenseBook.Count >= 14, $"Expected at least 14 defensive plays, found {defenseBook.Count}.");

        var offenseFormations = new HashSet<string>(StringComparer.Ordinal);
        var offenseConcepts = new HashSet<string>(StringComparer.Ordinal);

        foreach (PlayDefinition play in offenseBook.Values)
        {
            PlayMetadata meta = PlayCallerCatalog.Classify(play, isOffense: true);
            Require(!string.IsNullOrWhiteSpace(meta.DisplayName), $"Offense play '{play.Id}' missing display name.");
            Require(!string.IsNullOrWhiteSpace(meta.FormationGroup), $"Offense play '{play.Id}' missing formation group.");
            Require(!string.IsNullOrWhiteSpace(meta.ConceptBadge), $"Offense play '{play.Id}' missing concept badge.");
            Require(!string.IsNullOrWhiteSpace(meta.AssignmentSummary), $"Offense play '{play.Id}' missing summary.");
            offenseFormations.Add(meta.FormationGroup);
            offenseConcepts.Add(meta.ConceptGroup);

            PlayDiagramModel diagram = PlayDiagramModel.Build(play, isOffense: true);
            VerifyDiagramBounds(diagram, play.Id, expectedPlayers: play.Slots.Count);

            if (meta.IsClockPlay)
            {
                Require(meta.ConceptGroup == "Clock", $"Clock play '{play.Id}' must be classified as Clock.");
            }
            else if (play.Kind == PlayKind.Run)
            {
                Require(meta.ConceptGroup == "Run" && meta.ConceptBadge.StartsWith("RUN", StringComparison.Ordinal),
                    $"Run play '{play.Id}' must carry RUN concept badge (got '{meta.ConceptBadge}').");
                Require(diagram.Strokes.Any(static s => s.Kind == DiagramStrokeKind.RunPath && s.HasArrowhead),
                    $"Run play '{play.Id}' diagram must include a RunPath arrow.");
                Require(diagram.Strokes.Any(static s => s.Kind == DiagramStrokeKind.RunBlock && s.HasBlockCap),
                    $"Run play '{play.Id}' diagram must include RunBlock caps.");
            }
            else
            {
                Require(meta.ConceptGroup == "Pass" && meta.ConceptBadge.StartsWith("PASS", StringComparison.Ordinal),
                    $"Pass play '{play.Id}' must carry PASS concept badge (got '{meta.ConceptBadge}').");
                Require(diagram.Strokes.Any(static s =>
                        s.Kind is DiagramStrokeKind.PassRoutePrimary or DiagramStrokeKind.PassRouteSecondary && s.HasArrowhead),
                    $"Pass play '{play.Id}' diagram must include pass route arrows.");
            }
        }

        // Verify backfield handoff diagram includes handoff exchange stroke.
        PlayDiagramModel insideZoneDiagram = PlayDiagramModel.Build(offenseBook["shotgun-inside-zone"], isOffense: true);
        Require(insideZoneDiagram.Strokes.Any(static s => s.Kind == DiagramStrokeKind.HandoffExchange && s.Dashed),
            "RB handoff play diagram must render dashed HandoffExchange stroke.");

        foreach (string expectedFormation in new[] { "Shotgun", "Singleback", "I-Form", "Pistol", "Empty", "Goal Line" })
        {
            Require(offenseFormations.Contains(expectedFormation),
                $"Expected offense formation group '{expectedFormation}' to be represented.");
        }

        foreach (string expectedConcept in new[] { "Pass", "Run", "Clock" })
        {
            Require(offenseConcepts.Contains(expectedConcept),
                $"Expected offense concept group '{expectedConcept}' to be represented.");
        }

        // Verify all 14 defensive plays: formations, shells, blitzes, man, zone, match, prevent.
        var defenseFormations = new HashSet<string>(StringComparer.Ordinal);
        foreach (PlayDefinition play in defenseBook.Values)
        {
            PlayMetadata meta = PlayCallerCatalog.Classify(play, isOffense: false);
            Require(!string.IsNullOrWhiteSpace(meta.FormationGroup), $"Defense play '{play.Id}' missing formation group.");
            Require(!string.IsNullOrWhiteSpace(meta.ConceptBadge), $"Defense play '{play.Id}' missing concept badge.");
            defenseFormations.Add(meta.FormationGroup);

            PlayDiagramModel diagram = PlayDiagramModel.Build(play, isOffense: false);
            VerifyDiagramBounds(diagram, play.Id, expectedPlayers: play.Slots.Count);

            if (meta.IsBlitz)
            {
                Require(diagram.Strokes.Any(static s => s.Kind == DiagramStrokeKind.Blitz && s.HasArrowhead),
                    $"Blitz play '{play.Id}' diagram must include Blitz arrow(s).");
            }

            if (meta.IsManCoverage)
            {
                Require(diagram.Strokes.Any(static s => s.Kind == DiagramStrokeKind.ManLink && s.HasArrowhead),
                    $"Man play '{play.Id}' diagram must include ManLink arrows.");
            }

            if (meta.IsZoneCoverage)
            {
                Require(diagram.Zones.Count > 0 && diagram.Strokes.Any(static s => s.Kind == DiagramStrokeKind.ZoneDropStem),
                    $"Zone play '{play.Id}' diagram must include zone bubbles and drop stems.");
            }

            if (meta.IsPrevent)
            {
                Require(diagram.Zones.Any(static z => z.IsPrevent && z.IsDeep),
                    $"Prevent play '{play.Id}' diagram must mark deep prevent zones.");
            }

            if (meta.IsMatchCoverage)
            {
                Require(diagram.Zones.Any(static z => z.IsMatch),
                    $"Match play '{play.Id}' diagram must mark match zones.");
            }
        }

        foreach (string expectedDefFormation in new[] { "Base", "Nickel", "Dime", "Goal Line", "Prevent" })
        {
            Require(defenseFormations.Contains(expectedDefFormation),
                $"Expected defense formation group '{expectedDefFormation}' to be represented.");
        }

        // Verify special teams & try option schematic diagrams.
        foreach (KickKind kind in Enum.GetValues<KickKind>())
        {
            VerifyDiagramBounds(PlayDiagramModel.BuildSpecialTeams(kind), "st-" + kind, expectedPlayers: 7);
        }

        foreach (TryOption opt in Enum.GetValues<TryOption>())
        {
            VerifyDiagramBounds(PlayDiagramModel.BuildTryOption(opt), "try-" + opt, expectedPlayers: 8);
        }
    }

    private static void VerifyOffenseAndDefenseCategoryBrowsing(ExhibitionController controller)
    {
        AdvanceToFirstScrimmagePlaySelection(controller);

        ExhibitionPlayCallerUi caller = controller.PlayCaller;
        ExhibitionSnapshot snap = controller.Match.Snapshot;
        TeamSide offenseTeam = snap.Possession;
        TeamSide defenseTeam = offenseTeam == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        TeamDefinition offDef = offenseTeam == TeamSide.Home ? controller.HomeTeam : controller.AwayTeam;
        TeamDefinition defDef = defenseTeam == TeamSide.Home ? controller.HomeTeam : controller.AwayTeam;

        // 1. Offense category tabs, keyboard (Q/E, Z/C, F) & gamepad (LB/RB, Y) browsing.
        Require(caller.IsPlayCallerVisible && caller.AreCategoryTabsVisible,
            "Offense play caller must show visible category tabs.");
        Require(caller.VisibleCategoryLabels.Count == 5,
            $"Offense must display all 5 categories, found {caller.VisibleCategoryLabels.Count}.");
        Require(caller.ActiveCategory == PlayCallerCategory.Suggestions && caller.VisibleCards.Count > 0,
            "Offense must start on Suggestions with situational calls.");
        Require(caller.InspectorDiagramModel is not null && caller.FocusedCard is not null,
            "Offense inspector must show procedural diagram for the focused card.");

        // Cycle category via keyboard E: Suggestions -> Formation -> Concept
        caller.HandleInputForCheck(KeyPress(Key.E));
        Require(caller.ActiveCategory == PlayCallerCategory.Formation, "Key E must advance Offense to Formation.");
        Require(caller.VisibleSubFilterLabels.Contains("Shotgun", StringComparer.Ordinal),
            "Offense Formation tab must include Shotgun sub-filter.");

        // Cycle sub-filter via keyboard C: All -> Shotgun, verify all shown cards are Shotgun!
        caller.HandleInputForCheck(KeyPress(Key.C));
        Require(caller.ActiveSubFilter == "Shotgun", $"Expected Shotgun sub-filter after C, got '{caller.ActiveSubFilter}'.");
        Require(caller.VisibleCards.Count >= 5 &&
                caller.VisibleCards.All(static c => c.Metadata?.FormationGroup == "Shotgun"),
            "Every card under Offense Formation > Shotgun must accurately carry Shotgun formation metadata.");
        // #8: formation pills carry the book's play count and the inspector reports usage and key players.
        int shotgunCount = PlayCallerInsights.CountPlaysInFormation(controller.Match.OffensePlaybook, true, "Shotgun");
        Require(shotgunCount == caller.VisibleCards.Count,
            $"Shotgun pill count {shotgunCount} must equal the Shotgun cards shown ({caller.VisibleCards.Count}).");
        Require(caller.InspectorUsageText.Contains("Not called yet", StringComparison.Ordinal) &&
                caller.InspectorUsageText.Contains("Shotgun:", StringComparison.Ordinal) &&
                caller.InspectorUsageText.Contains("Key: ", StringComparison.Ordinal),
            $"Offense inspector must show call usage, formation usage and key players, got '{caller.InspectorUsageText}'.");
        Require(caller.OpponentInfoText.Length == 0, "The offense caller must not show the defensive pre-call line.");

        // Cycle category via gamepad RB: Formation -> Concept (PlayType)
        caller.HandleInputForCheck(JoyPress(JoyButton.RightShoulder));
        Require(caller.ActiveCategory == PlayCallerCategory.PlayType, "Gamepad RB must advance Offense to Concept.");
        caller.SelectSubFilterForCheck("Run");
        Require(caller.VisibleCards.Count >= 8 &&
                caller.VisibleCards.All(static c => c.Metadata is { ConceptGroup: "Run" } && c.ConceptBadge.StartsWith("RUN", StringComparison.Ordinal)),
            "Every card under Offense Concept > Run must be a Run with accurate RUN badge.");
        Require(caller.InspectorDiagramModel!.Strokes.Any(static s => s.Kind == DiagramStrokeKind.RunPath),
            "Focused Run card diagram must update to show a RunPath after switching filters.");

        caller.SelectSubFilterForCheck("Special Teams");
        Require(caller.VisibleCards.Count == 2 &&
                caller.VisibleCards.Any(static c => c.KickKind == KickKind.FieldGoal) &&
                caller.VisibleCards.Any(static c => c.KickKind == KickKind.Punt),
            "Offense Concept > Special Teams must list Field Goal and Punt.");

        // Favorite toggle via keyboard F on Pass play, verify Favorites tab contains it.
        caller.SelectSubFilterForCheck("Pass");
        Require(caller.FocusCardByKeyForCheck("shotgun-slants"), "shotgun-slants must be present in Pass filter.");
        caller.HandleInputForCheck(KeyPress(Key.F));
        Require(caller.Catalog.IsFavorite(isOffense: true, "shotgun-slants"), "Key F must favorite focused offense play.");

        caller.HandleInputForCheck(KeyPress(Key.E)); // Concept -> Favorites
        Require(caller.ActiveCategory == PlayCallerCategory.Favorites, "Key E must advance to Favorites.");
        Require(caller.VisibleCards.Count == 1 && caller.VisibleCards[0].Key == "shotgun-slants",
            "Offense Favorites must show favorited shotgun-slants.");

        // Select shotgun-slants via card activation and verify Recent records it + controller transitions to defense calling!
        Require(caller.ActivateFocusedCardForCheck(), "Activating focused offense card must succeed.");
        Require(caller.Catalog.OffenseRecent.Count == 1 && caller.Catalog.OffenseRecent[0] == "shotgun-slants",
            "Calling shotgun-slants must record it in Offense Recent history.");

        // Advance one tick so the offense play command commits and Human Defense play caller opens!
        controller.AdvanceOneAuthoritativeTick();
        Require(controller.Match.Snapshot.SelectedOffensePlayId == "shotgun-slants",
            "Authoritative match must admit the called offensive play.");

        // #10: before the defensive call only public personnel is shown, never the live offensive call.
        string opponentInfo = caller.OpponentInfoText;
        PlayDefinition liveCall = controller.Match.OffensePlaybook["shotgun-slants"];
        Require(opponentInfo.Contains("PERSONNEL", StringComparison.Ordinal),
            $"Defense caller must show the offense's personnel grouping, got '{opponentInfo}'.");
        Require(!opponentInfo.Contains("slant", StringComparison.OrdinalIgnoreCase) &&
                !opponentInfo.Contains(liveCall.Name, StringComparison.OrdinalIgnoreCase) &&
                !opponentInfo.Contains("Shotgun", StringComparison.OrdinalIgnoreCase),
            $"Defense pre-call info must not leak the live offensive call, got '{opponentInfo}'.");
        Require(caller.PreviousMatchup is null ||
                caller.PreviousMatchup.Offense.Title.Contains("Kick", StringComparison.Ordinal),
            "Before the first scrimmage ruling the previous matchup can only be the opening kick.");

        // 2. Defense category tabs, sub-filters, gamepad navigation, favorites, and diagram verification!
        Require(caller.IsPlayCallerVisible && caller.AreCategoryTabsVisible,
            "Defense play caller MUST show visible category tabs (fixes #7 defense footer mismatch).");
        Require(caller.VisibleCategoryLabels.Count == 5,
            $"Defense must display all 5 categories, found {caller.VisibleCategoryLabels.Count}.");

        // Switch Defense to Formation via gamepad RB and filter by Dime via LT/RT analog trigger!
        caller.HandleInputForCheck(JoyPress(JoyButton.RightShoulder));
        Require(caller.ActiveCategory == PlayCallerCategory.Formation, "Gamepad RB must advance Defense to Formation.");
        Require(caller.VisibleSubFilterLabels.Contains("Nickel", StringComparer.Ordinal) &&
                caller.VisibleSubFilterLabels.Contains("Dime", StringComparer.Ordinal) &&
                caller.VisibleSubFilterLabels.Contains("Prevent", StringComparer.Ordinal),
            "Defense Formation sub-filters must include Nickel, Dime, and Prevent.");

        caller.HandleInputForCheck(new InputEventJoypadMotion { Axis = JoyAxis.TriggerRight, AxisValue = 0.9f });
        caller.HandleInputForCheck(new InputEventJoypadMotion { Axis = JoyAxis.TriggerRight, AxisValue = 0.0f });
        Require(caller.ActiveSubFilter == "Base", $"First RT press on Defense Formation must select Base, got '{caller.ActiveSubFilter}'.");
        Require(caller.VisibleCards.All(static c => c.Metadata?.FormationGroup == "Base"),
            "All Defense Formation > Base cards must belong to Base.");

        // Switch Defense to Concept via keyboard E and check Blitz, Match, Man, Prevent!
        caller.HandleInputForCheck(KeyPress(Key.E));
        Require(caller.ActiveCategory == PlayCallerCategory.PlayType, "Key E must advance Defense to Concept.");

        caller.SelectSubFilterForCheck("Blitz");
        Require(caller.VisibleCards.Count >= 4 && caller.VisibleCards.All(static c => c.Metadata is { IsBlitz: true }),
            "Defense Concept > Blitz must contain only blitz calls.");
        Require(caller.InspectorDiagramModel!.Strokes.Any(static s => s.Kind == DiagramStrokeKind.Blitz),
            "Focused Blitz card diagram must contain Blitz arrows.");

        caller.SelectSubFilterForCheck("Match");
        Require(caller.VisibleCards.Count >= 3 && caller.VisibleCards.All(static c => c.Metadata is { IsMatchCoverage: true }),
            "Defense Concept > Match must contain only match calls.");
        Require(caller.InspectorDiagramModel!.Zones.Any(static z => z.IsMatch),
            "Focused Match card diagram must contain Match zone bubbles.");

        caller.SelectSubFilterForCheck("Prevent");
        Require(caller.VisibleCards.Count >= 1 && caller.VisibleCards.All(static c => c.Metadata is { IsPrevent: true }),
            "Defense Concept > Prevent must contain prevent calls.");
        Require(caller.InspectorDiagramModel!.Zones.Any(static z => z.IsPrevent && z.IsDeep),
            "Focused Prevent card diagram must contain Prevent deep zones.");

        // Toggle Defense favorite with Gamepad Y, verify Favorites & Recent.
        caller.SelectSubFilterForCheck("Man");
        Require(caller.FocusCardByKeyForCheck("cover1-blitz"), "cover1-blitz must appear in Defense Concept > Man.");
        caller.HandleInputForCheck(JoyPress(JoyButton.Y));
        Require(caller.Catalog.IsFavorite(isOffense: false, "cover1-blitz"), "Gamepad Y must favorite focused defense play.");

        caller.SelectCategoryForCheck(PlayCallerCategory.Favorites);
        Require(caller.VisibleCards.Count == 1 && caller.VisibleCards[0].Key == "cover1-blitz",
            "Defense Favorites tab must show favorited cover1-blitz.");

        // Also confirm switching back to Offense Recent works cleanly.
        caller.ShowPlaySelection(snap, offenseTeam, isOffense: true, offDef,
            controller.Match.OffensePlaybook, controller.Match.DefensePlaybook, showTryChoice: false);
        caller.SelectCategoryForCheck(PlayCallerCategory.Recent);
        Require(caller.VisibleCards.Count == 1 && caller.VisibleCards[0].Key == "shotgun-slants",
            "Offense Recent tab must display recently called shotgun-slants.");

        // Restore Defense play caller for subsequent pause checks.
        caller.ShowPlaySelection(controller.Match.Snapshot, defenseTeam, isOffense: false, defDef,
            controller.Match.OffensePlaybook, controller.Match.DefensePlaybook, showTryChoice: false);
    }

    private static void VerifyPhaseSpecificSpecialTeams(Node3D host, ExhibitionController controller)
    {
        ExhibitionSnapshot snap = controller.Match.Snapshot;
        TeamSide offense = snap.Possession;
        TeamSide defense = offense == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        TeamDefinition offenseTeam = offense == TeamSide.Home ? controller.HomeTeam : controller.AwayTeam;
        TeamDefinition defenseTeam = defense == TeamSide.Home ? controller.HomeTeam : controller.AwayTeam;

        // Drive a dedicated caller: pressing these cards on the controller's caller would route the
        // kick requests into the live match and carry it out of scrimmage PlaySelection before the
        // pause checks run. The cards, focus and request payloads are the production UI code.
        var caller = new ExhibitionPlayCallerUi();
        host.AddChild(caller);
        try
        {
            // The PAT defense caller offers exactly the two authored place-kick looks the authority accepts.
            string? selectedLook = null;
            Action<string> lookSpy = id => selectedLook = id;
            caller.DefensePlaySelected += lookSpy;
            try
            {
                caller.ShowTryDefenseSelection(snap, defense, defenseTeam);
                Require(caller.VisibleCards.Count == 2, "PAT defense caller must show exactly two cards.");
                Require(caller.VisibleCards.All(static card => card.ActionKind == PlayCardActionKind.SpecialTeamsDefense),
                    "PAT defense cards must be special-teams looks, not scrimmage defenses.");
                Require(caller.VisibleCards.Select(static card => card.SpecialTeamsPlayId)
                        .SequenceEqual(["field-goal-block", "field-goal-safe"]),
                    "PAT defense caller must show block then safe.");
                Require(caller.FocusCardByKeyForCheck("try-defense-safe"), "Must focus the safe PAT look.");
                Require(caller.ActivateFocusedCardForCheck(), "Activating the safe PAT look must succeed.");
                Require(selectedLook == "field-goal-safe", "The safe PAT card must submit the authoritative safe id.");
            }
            finally
            {
                caller.DefensePlaySelected -= lookSpy;
            }

            // The fourth-down decision menu replaces the old pre-snap Punt button.
            KickKind? requestedKick = null;
            bool goForIt = false;
            Action<KickKind> kickSpy = kind => requestedKick = kind;
            Action goSpy = () => goForIt = true;
            caller.SpecialTeamsKickRequested += kickSpy;
            caller.GoForItRequested += goSpy;
            try
            {
                caller.ShowFourthDownDecision(snap, offense, offenseTeam, fieldGoalAvailable: true);
                Require(caller.VisibleCards.Select(static card => card.Key)
                        .SequenceEqual(["fourth-punt", "fourth-field-goal", "fourth-go"]),
                    "Fourth-down menu must show punt, field goal and go-for-it.");
                Require(caller.FocusCardByKeyForCheck("fourth-field-goal"), "Must focus the field-goal card.");
                Require(caller.ActivateFocusedCardForCheck() && requestedKick == KickKind.FieldGoal,
                    "The field-goal card must request a field-goal kick.");
                requestedKick = null;
                Require(caller.FocusCardByKeyForCheck("fourth-punt") && caller.ActivateFocusedCardForCheck() &&
                        requestedKick == KickKind.Punt,
                    "The punt card must request a punt.");
                Require(caller.FocusCardByKeyForCheck("fourth-go") && caller.ActivateFocusedCardForCheck() && goForIt,
                    "The go-for-it card must return to the scrimmage caller.");

                caller.ShowFourthDownDecision(snap, offense, offenseTeam, fieldGoalAvailable: false);
                Require(caller.VisibleCards.All(static card => card.Key != "fourth-field-goal"),
                    "Out-of-range fourth downs must hide the field-goal card.");
            }
            finally
            {
                caller.SpecialTeamsKickRequested -= kickSpy;
                caller.GoForItRequested -= goSpy;
            }
        }
        finally
        {
            host.RemoveChild(caller);
            caller.QueueFree();
        }
    }

    private static void VerifyPauseExclusivityAndFocusRestore(
        Node3D host, ExhibitionController controller, TeamCatalog catalog)
    {
        ExhibitionPlayCallerUi caller = controller.PlayCaller;
        ExhibitionHud hud = controller.Hud;
        Viewport viewport = host.GetViewport();

        // 0. Layering check: Pause Overlay (30) > Play Caller (18), and ExhibitionMenuUi (35) > Pause Overlay (30).
        Require(hud.PauseOverlayLayerIndex > caller.Layer,
            string.Create(CultureInfo.InvariantCulture,
                $"Pause overlay layer ({hud.PauseOverlayLayerIndex}) must be strictly above PlayCaller layer ({caller.Layer})."));
        var tempMenu = new ExhibitionMenuUi(catalog.Teams, GameplayFeelConfig.Default);
        try
        {
            Require(tempMenu.Layer > hud.PauseOverlayLayerIndex,
                string.Create(CultureInfo.InvariantCulture,
                    $"Settings/Menu layer ({tempMenu.Layer}) must sit above Pause overlay layer ({hud.PauseOverlayLayerIndex})."));
        }
        finally
        {
            tempMenu.QueueFree();
        }

        // 1. Pause during DEFENSE play selection (using Gamepad Start -> resume with Gamepad B).
        caller.SelectCategoryForCheck(PlayCallerCategory.Formation);
        caller.SelectSubFilterForCheck(PlayCallerCatalog.AllFilter);
        Require(caller.VisibleCards.Count >= 3, "Defense Formation > All must have at least 3 plays.");
        string targetDefenseKey = caller.VisibleCards[2].Key;
        Require(caller.FocusCardByKeyForCheck(targetDefenseKey), "Must focus 3rd defense card before pausing.");
        Require(caller.GetCurrentFocusedCardKey() == targetDefenseKey, "Viewport focus must be on 3rd defense card.");

        int defenseCallsBeforePause = 0;
        Action<string> defSpy = _ => defenseCallsBeforePause++;
        caller.DefensePlaySelected += defSpy;
        try
        {
            controller.HandleUnhandledInputForCheck(JoyPress(JoyButton.Start));
            Require(controller.IsPausedForCheck && hud.IsPauseMenuVisible,
                "Gamepad Start during Defense play calling must open Pause Menu.");
            Require(caller.IsSuspendedForPause && !caller.IsEffectivelyVisible,
                "Play caller must be visually & input suspended while paused.");
            Require(ReferenceEquals(viewport.GuiGetFocusOwner(), hud.ResumeButtonForCheck),
                "Pause Menu Resume button must exclusively hold viewport focus while paused.");

            // Attempt inputs while paused — ZERO leaks allowed!
            PlayCallerCategory catBefore = caller.ActiveCategory;
            string filterBefore = caller.ActiveSubFilter;
            caller.HandleInputForCheck(KeyPress(Key.E));
            caller.HandleInputForCheck(JoyPress(JoyButton.RightShoulder));
            caller.HandleInputForCheck(KeyPress(Key.C));
            caller.HandleInputForCheck(KeyPress(Key.F));
            caller.HandleInputForCheck(JoyPress(JoyButton.Y));
            Require(!caller.ActivateFocusedCardForCheck(), "Activating a play card must be blocked while paused.");
            Require(caller.ActiveCategory == catBefore && caller.ActiveSubFilter == filterBefore && defenseCallsBeforePause == 0,
                "Zero play-caller category/filter/select inputs may leak while paused.");

            // Resume via Pause Menu Resume button press and verify exact focus restoration with zero accidental call.
            hud.ResumeButtonForCheck.EmitSignal(BaseButton.SignalName.Pressed);
            Require(!controller.IsPausedForCheck && !hud.IsPauseMenuVisible,
                "Pressing Resume must close Pause Menu.");
            Require(!caller.IsSuspendedForPause && caller.IsEffectivelyVisible,
                "Defense play caller must become visible again on resume.");
            Require(caller.GetCurrentFocusedCardKey() == targetDefenseKey,
                $"Resuming must restore exact prior Defense card focus '{targetDefenseKey}', got '{caller.GetCurrentFocusedCardKey()}'.");
            Require(defenseCallsBeforePause == 0,
                "Resuming from Pause Menu must NOT trigger an accidental defensive play call.");
        }
        finally
        {
            caller.DefensePlaySelected -= defSpy;
        }

        // 2. Pause during OFFENSE play selection (using Escape -> resume with Escape).
        ExhibitionSnapshot snap = controller.Match.Snapshot;
        TeamSide offSide = snap.Possession;
        TeamDefinition offTeam = offSide == TeamSide.Home ? controller.HomeTeam : controller.AwayTeam;
        caller.ShowPlaySelection(snap, offSide, isOffense: true, offTeam,
            controller.Match.OffensePlaybook, controller.Match.DefensePlaybook, showTryChoice: false);
        caller.SelectCategoryForCheck(PlayCallerCategory.PlayType);
        caller.SelectSubFilterForCheck("Pass");
        string targetOffenseKey = caller.VisibleCards[1].Key;
        Require(caller.FocusCardByKeyForCheck(targetOffenseKey), "Must focus 2nd offense Pass card.");

        controller.HandleUnhandledInputForCheck(KeyPress(Key.Escape));
        Require(controller.IsPausedForCheck && hud.IsPauseMenuVisible && caller.IsSuspendedForPause,
            "Escape during Offense play selection must exclusively show Pause Menu.");
        Require(ReferenceEquals(viewport.GuiGetFocusOwner(), hud.ResumeButtonForCheck),
            "Resume button must own focus while paused during Offense call.");
        controller.HandleUnhandledInputForCheck(KeyPress(Key.Escape));
        Require(!controller.IsPausedForCheck && caller.IsEffectivelyVisible &&
                caller.GetCurrentFocusedCardKey() == targetOffenseKey,
            "Unpausing during Offense call must restore exact prior focused play card.");

        // 3. Pause during SPECIAL TEAMS (Kickoff selection AND PAT/2-pt Try choice).
        caller.ShowKickoffSelection(snap, offSide, offTeam, canOnside: true);
        Require(caller.FocusCardByKeyForCheck("kickoff-onside"), "Must focus Onside Kick option.");
        controller.HandleUnhandledInputForCheck(KeyPress(Key.Escape));
        Require(hud.IsPauseMenuVisible && caller.IsSuspendedForPause &&
                ReferenceEquals(viewport.GuiGetFocusOwner(), hud.ResumeButtonForCheck),
            "Pause during Kickoff selection must take exclusive focus and suspend caller.");
        hud.ResumeButtonForCheck.EmitSignal(BaseButton.SignalName.Pressed);
        Require(!hud.IsPauseMenuVisible && caller.IsEffectivelyVisible &&
                caller.GetCurrentFocusedCardKey() == "kickoff-onside",
            "Resuming during Kickoff selection must restore exact prior Kickoff card focus.");

        caller.ShowPlaySelection(snap, offSide, isOffense: true, offTeam,
            controller.Match.OffensePlaybook, controller.Match.DefensePlaybook, showTryChoice: true);
        Require(caller.FocusCardByKeyForCheck("try-2pt"), "Must focus 2-Point Conversion option.");
        controller.HandleUnhandledInputForCheck(KeyPress(Key.Escape));
        Require(hud.IsPauseMenuVisible && caller.IsSuspendedForPause,
            "Pause during Try selection must suspend caller cleanly.");
        hud.ResumeButtonForCheck.EmitSignal(BaseButton.SignalName.Pressed);
        Require(!hud.IsPauseMenuVisible && caller.GetCurrentFocusedCardKey() == "try-2pt",
            "Resuming during Try selection must restore exact prior Try card focus.");

        // 4. Pause during PRE-SNAP: verify Resume never triggers an accidental Snap!
        TeamSide defSide = offSide == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        Require(controller.TrySubmitGameCommand(defSide, ExhibitionCommandKind.SelectDefensePlay, playId: "cover2"),
            "SelectDefensePlay must succeed to advance into PreSnap.");
        StepUntil(controller, static s => s.Phase == ExhibitionPhase.PreSnap, 40, "PreSnap");
        Require(caller.IsPreSnapBarVisible && caller.IsEffectivelyVisible,
            "Pre-snap bar must be visible in PreSnap.");

        controller.HandleUnhandledInputForCheck(KeyPress(Key.Escape));
        Require(controller.IsPausedForCheck && hud.IsPauseMenuVisible && caller.IsSuspendedForPause,
            "Pause during PreSnap must hide/suspend pre-snap bar and focus Pause Menu.");
        // Pressing Enter / Space / A while paused must NOT submit a Snap!
        controller.HandleUnhandledInputForCheck(KeyPress(Key.Enter));
        controller.HandleUnhandledInputForCheck(KeyPress(Key.Space));
        controller.HandleUnhandledInputForCheck(JoyPress(JoyButton.A));
        controller.AdvanceOneAuthoritativeTick();
        Require(controller.Match.Snapshot.Phase == ExhibitionPhase.PreSnap,
            "Snap keys pressed while paused must NOT snap the ball.");

        // Resume via Resume button press and advance a tick — must STILL be in PreSnap (no accidental snap!).
        hud.ResumeButtonForCheck.EmitSignal(BaseButton.SignalName.Pressed);
        controller.AdvanceOneAuthoritativeTick();
        Require(!controller.IsPausedForCheck && caller.IsPreSnapBarVisible && caller.IsEffectivelyVisible,
            "Pre-snap bar must be cleanly restored after resuming.");
        Require(controller.Match.Snapshot.Phase == ExhibitionPhase.PreSnap,
            "Resuming from Pause during PreSnap must NOT trigger an accidental snap.");
    }

    private static void VerifyDefensePreSnapAdjustmentControls(Node3D host, TeamCatalog catalog)
    {
        var config = new ExhibitionConfig(
            HomeTeamId: catalog.Teams[1].Id,
            AwayTeamId: catalog.Teams[0].Id,
            HomeControl: ControlMode.Human,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 101,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: false);

        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            AdvanceToHumanDefensePreSnap(controller);
            ExhibitionPlayCallerUi caller = controller.PlayCaller;
            ExhibitionSnapshot snap = controller.Match.Snapshot;
            Require(snap.Phase == ExhibitionPhase.PreSnap && snap.Possession == TeamSide.Away &&
                    !snap.DownDistance.IsKickoff,
                "Defense-control check must reach a scrimmage PreSnap with the Away AI on offense.");
            Require(snap.DefensiveStrength is { Eligible: true },
                "Human defense PreSnap must publish an eligible defensive strength state.");
            Require(caller.IsPreSnapBarVisible, "Defense PreSnap must show the pre-snap bar.");
            Require(caller.HasStrengthControlForCheck && caller.HasDefenderSwitchControlForCheck,
                "Defense pre-snap bar must expose strength and defender controls.");

            DefensiveStrengthCall expectedCall = DefensiveStrengthCue.NextCall(snap.DefensiveStrength!);
            Require(caller.StrengthControlTextForCheck == $"Strength: {expectedCall}",
                $"Strength control must name the next authoritative call, got '{caller.StrengthControlTextForCheck}'.");
            Require(caller.DefenderSwitchControlTextForCheck == "Defender: Next",
                $"Defender control must read 'Defender: Next', got '{caller.DefenderSwitchControlTextForCheck}'.");

            DefensiveStrengthCall? strengthRequested = null;
            Action<DefensiveStrengthCall> strengthSpy = call => strengthRequested = call;
            caller.DefensiveStrengthRequested += strengthSpy;
            try
            {
                Require(caller.ActivateStrengthControlForCheck(), "Strength control must activate.");
                Require(strengthRequested == expectedCall,
                    $"Strength control must request {expectedCall}, got {strengthRequested}.");
                controller.AdvanceOneAuthoritativeTick();
                snap = controller.Match.Snapshot;
                Require(snap.Phase == ExhibitionPhase.PreSnap && snap.DefensiveStrength?.Call == expectedCall,
                    $"Strength request must commit as {expectedCall}, got {snap.DefensiveStrength?.Call}.");
                Require(caller.StrengthControlTextForCheck ==
                        $"Strength: {DefensiveStrengthCue.NextCall(snap.DefensiveStrength!)}",
                    "Strength control must refresh from the committed authoritative call.");
            }
            finally
            {
                caller.DefensiveStrengthRequested -= strengthSpy;
            }

            int switchesRequested = 0;
            Action switchSpy = () => switchesRequested++;
            caller.DefenderSwitchRequested += switchSpy;
            try
            {
                PlayerId before = controller.ControlledDefenderForCheck;
                Require(caller.ActivateDefenderSwitchControlForCheck(), "Defender control must activate.");
                Require(switchesRequested == 1,
                    $"Defender control must request exactly one switch, got {switchesRequested}.");
                Require(controller.ControlledDefenderForCheck != before,
                    "Defender control must move control to a different authoritative defender.");
                Require(IsDefensivePlayer(snap, controller.ControlledDefenderForCheck),
                    "Defender control must select a player on the defense, not the offense.");
            }
            finally
            {
                caller.DefenderSwitchRequested -= switchSpy;
            }

            PlayerId beforeKey = controller.ControlledDefenderForCheck;
            controller.HandleUnhandledInputForCheck(KeyPress(Key.Tab));
            Require(controller.ControlledDefenderForCheck != beforeKey,
                "Tab/FocusNext must select a different defender before the snap when the defense is human.");
            Require(IsDefensivePlayer(snap, controller.ControlledDefenderForCheck),
                "Tab/FocusNext must select a player on the defense, not the offense.");
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    private static bool IsDefensivePlayer(ExhibitionSnapshot snap, PlayerId id)
    {
        if (snap.ActivePlaySnapshot is not { } play)
        {
            return false;
        }

        PlayerSnapshot? quarterback = play.Players.FirstOrDefault(static p => p.PlayerId == PlayDrill.QuarterbackId);
        PlayerSnapshot? selected = play.Players.FirstOrDefault(p => p.PlayerId == id);
        return quarterback is not null && selected is not null && selected.TeamId != quarterback.TeamId;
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

    private static void AdvanceToFirstScrimmagePlaySelection(ExhibitionController controller)
    {
        StepUntil(controller, static s => s.Phase == ExhibitionPhase.CoinToss, 20, "CoinToss");
        Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
            tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive), "ChooseCoinToss must succeed.");

        for (int i = 0; i < 400; i++)
        {
            ExhibitionSnapshot snap = controller.Match.Snapshot;
            if (snap.DownDistance.IsKickoff && snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap)
            {
                TeamSide kicking = snap.KickingTeam ?? TeamSide.Home;
                KickIntent kick = ExhibitionKickMeter.BuildIntent(KickKind.Kickoff, 0.94f, 0f, 0f);
                controller.TrySubmitGameCommand(kicking, ExhibitionCommandKind.KickIntent, kick: kick);
            }
            else if (!snap.DownDistance.IsKickoff && snap.Phase == ExhibitionPhase.PlaySelection)
            {
                return;
            }

            controller.AdvanceOneAuthoritativeTick();
        }

        throw new InvalidOperationException("Failed to advance exhibition match to scrimmage PlaySelection.");
    }

    private static void VerifyDiagramBounds(PlayDiagramModel model, string playId, int expectedPlayers)
    {
        Require(model.Players.Count >= expectedPlayers,
            $"Diagram '{playId}' expected at least {expectedPlayers} players, found {model.Players.Count}.");
        Require(float.IsFinite(model.LineOfScrimmageY) && model.LineOfScrimmageY is >= 0f and <= 1f,
            $"Diagram '{playId}' LOS must lie in [0, 1].");

        foreach (DiagramPlayerNode p in model.Players)
        {
            Require(IsUnitVector(p.NormalizedPosition), $"Diagram '{playId}' player {p.Slot} out of bounds: {p.NormalizedPosition}.");
        }

        foreach (DiagramStroke s in model.Strokes)
        {
            Require(s.Points.Length >= 2, $"Diagram '{playId}' stroke {s.Kind} must have at least 2 points.");
            foreach (Vector2 pt in s.Points)
            {
                Require(IsUnitVector(pt), $"Diagram '{playId}' stroke {s.Kind} point out of bounds: {pt}.");
            }
        }

        foreach (DiagramZoneBubble z in model.Zones)
        {
            Require(IsUnitVector(z.NormalizedCenter), $"Diagram '{playId}' zone center out of bounds: {z.NormalizedCenter}.");
            Require(z.NormalizedRadii.X > 0f && z.NormalizedRadii.Y > 0f, $"Diagram '{playId}' zone radii must be positive.");
        }
    }

    private static bool IsUnitVector(Vector2 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && v.X is >= 0f and <= 1f && v.Y is >= 0f and <= 1f;

    private static InputEventKey KeyPress(Key key) => new()
    {
        PhysicalKeycode = key,
        Pressed = true
    };

    private static InputEventJoypadButton JoyPress(JoyButton button) => new()
    {
        ButtonIndex = button,
        Pressed = true
    };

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

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("PlayCallerChecks failed: " + message);
        }
    }
}

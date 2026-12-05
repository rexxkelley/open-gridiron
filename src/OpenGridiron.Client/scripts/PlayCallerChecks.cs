// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Client;

/// <summary>
/// Deterministic headless checks for Issue #7 (controller-first play selection with procedural play
/// diagrams, offense & defense categories/filters, favorites, recents), Issue #37 (phase-specific
/// PAT defense and fourth-down special-teams menus), Issue #55 (pause menu exclusive layering,
/// input blocking, and exact focus restoration across offense, defense, special teams, and pre-snap),
/// Issue #9 (situational suggestions, football rationale and gamepad activation),
/// Issues #22/#23 (validated defensive strength and pre-snap defender selection controls),
/// and Issue #11 (personnel packages, persistent favorites, authoritative play flip and timeout access).
/// Wired into <c>--exhibition-check</c>.
/// </summary>
internal static class PlayCallerChecks
{
    private static readonly string[] NewPlayActionIds =
    [
        "shotgun-pa-glance", "pistol-pa-crossers", "i-form-pa-shot", "singleback-pa-boot", "singleback-pa-sail"
    ];

    public static void Run(Node3D host)
    {
        ArgumentNullException.ThrowIfNull(host);
        ExhibitionPlayCallerUi.ResetSharedPreferencesForCheck();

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
            VerifySituationalSuggestions(host, controller);
            VerifyOffenseAndDefenseCategoryBrowsing(host, controller);
            VerifyPhaseSpecificSpecialTeams(host, controller);
            VerifyPauseExclusivityAndFocusRestore(host, controller, catalog);
            VerifyOffensePreSnapAdjustmentControls(controller);
            VerifyDefensePreSnapAdjustmentControls(host, catalog);
            VerifyOffenseFlipAndTimeout(host, catalog);
            VerifyHumanVersusHumanDefenseTimeout(host, catalog);
            VerifyPreSnapTimeoutReopensCaller(host, catalog);
            VerifyHumanVersusHumanFourthDownReceivingCallers(host, catalog);
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }

        GD.Print("OPENGRIDIRON_PLAY_CALLER_AND_PAUSE_OK diagrams=procedural pauseExclusivity=verified suggestions=situation-aware gamepad=verified defensePreSnap=verified packages=grouped favorites=persistent flip=mirrored timeout=authoritative");
    }

    private static void VerifyPlaybookCatalogAndDiagrams(ExhibitionController controller)
    {
        IReadOnlyDictionary<string, PlayDefinition> offenseBook = controller.Match.OffensePlaybook;
        IReadOnlyDictionary<string, PlayDefinition> defenseBook = controller.Match.DefensePlaybook;

        Require(offenseBook.Count >= 49, $"Expected at least 49 offensive plays, found {offenseBook.Count}.");
        Require(defenseBook.Count >= 22, $"Expected at least 22 defensive plays, found {defenseBook.Count}.");

        PlaySetup practice = PlayOptionsParser.Parse([]);
        Require(practice.OffensePool.Count == offenseBook.Count - 2 &&
                practice.OffensePool.Contains("shotgun-jet-sweep", StringComparer.Ordinal) &&
                practice.DefensePool.Count == defenseBook.Count &&
                practice.DefensePool.Contains("nickel-double-mug-sim-two", StringComparer.Ordinal),
            "Interactive practice must expose the expanded scrimmage catalog.");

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
                if (play.Concept == PlayConcept.RunPassOption)
                {
                    Require(meta.ConceptGroup == "RPO" && meta.ConceptBadge == "RPO",
                        $"Option play '{play.Id}' must carry an RPO concept badge.");
                    Require(diagram.Strokes.Any(static s => s.Kind == DiagramStrokeKind.PassRoutePrimary),
                        $"Option play '{play.Id}' must show the pass read.");
                }
                else
                {
                    Require(meta.ConceptGroup is "Run" or "Misdirection" &&
                            meta.ConceptBadge.StartsWith("RUN", StringComparison.Ordinal),
                        $"Run play '{play.Id}' must carry a run or misdirection concept badge.");
                }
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
                if (meta.IsPlayAction)
                {
                    Require(diagram.Strokes.Any(static s => s.Kind == DiagramStrokeKind.HandoffExchange && s.Dashed),
                        $"Play-action pass '{play.Id}' must diagram the fake exchange.");
                }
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

        PlayDiagramModel jet = PlayDiagramModel.Build(offenseBook["shotgun-jet-sweep"], isOffense: true);
        Require(jet.Strokes.Any(static s => s.Kind == DiagramStrokeKind.Motion && s.HasArrowhead) &&
                jet.Strokes.Any(static s => s.Kind == DiagramStrokeKind.HandoffExchange && s.Dashed),
            "Jet sweep must diagram the motion and receiver exchange.");

        foreach (string expectedConcept in new[] { "Pass", "Run", "RPO", "Misdirection", "Clock" })
        {
            Require(offenseConcepts.Contains(expectedConcept),
                $"Expected offense concept group '{expectedConcept}' to be represented.");
        }

        // Verify defensive formations, coverage shells and pressure diagrams.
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

    private static void VerifySituationalSuggestions(Node3D host, ExhibitionController controller)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(controller);

        var catalog = new PlayCallerCatalog();
        TeamDefinition home = controller.HomeTeam;
        IReadOnlyDictionary<string, PlayDefinition> offenseBook = controller.Match.OffensePlaybook;
        IReadOnlyDictionary<string, PlayDefinition> defenseBook = controller.Match.DefensePlaybook;

        // 1. Short yardage: the sneak is the recommendation and carries the actual down and distance.
        ExhibitionSnapshot shortSnap = CreateSituationSnapshot(
            controller, quarter: 3, remainingSeconds: 480, down: 3, yardsToGain: 1f,
            ownYards: 38f, homeScore: 10, awayScore: 10, possession: TeamSide.Home);
        IReadOnlyList<PlayCallerCardItem> shortCards = BuildSuggestions(
            catalog, shortSnap, TeamSide.Home, home, isOffense: true, offenseBook);
        Require(shortCards.Count > 0, "Short-yardage suggestions must not be empty.");
        Require(shortCards[0].Key == "goal-line-qb-sneak",
            $"Short-yardage suggestions must lead with the sneak, got '{shortCards[0].Key}'.");
        Require(shortCards[0].CoachReason is { } shortReason &&
                shortReason.Contains("3RD & 1", StringComparison.Ordinal) &&
                shortReason.Contains("QB SNEAK", StringComparison.Ordinal),
            $"Short-yardage rationale must carry 3RD & 1 and QB SNEAK, got '{shortCards[0].CoachReason}'.");
        RequireAllLegal(shortSnap, shortCards, "short-yardage");
        Require(shortCards.All(static card => card.ActionKind == PlayCardActionKind.OffensePlay),
            "Short-yardage suggestions must be scrimmage plays, not special teams.");

        // 2. Fourth-and-long: the decision screen recommends the punt, and the scrimmage suggestions
        //    after Go For It are conversion plays only. A kick is not a legal scrimmage suggestion.
        ExhibitionSnapshot puntSnap = CreateSituationSnapshot(
            controller, quarter: 1, remainingSeconds: 600, down: 4, yardsToGain: 8f,
            ownYards: 25f, homeScore: 7, awayScore: 7, possession: TeamSide.Home);
        PlayCallerDecisionAdvice puntAdvice = PlayCallerCatalog.RecommendFourthDown(
            puntSnap, home, fieldGoalAvailable: true);
        Require(puntAdvice.RecommendedKey == "fourth-punt",
            $"4th & 8 at the 25 must recommend a punt, got '{puntAdvice.RecommendedKey}'.");
        Require(puntAdvice.CoachReason.Contains("4TH & 8", StringComparison.Ordinal) &&
                puntAdvice.CoachReason.Contains("PIN DEEP", StringComparison.Ordinal),
            $"Punt rationale must carry 4TH & 8 and the field-position reason, got '{puntAdvice.CoachReason}'.");
        IReadOnlyList<PlayCallerCardItem> puntGoCards = BuildSuggestions(
            catalog, puntSnap, TeamSide.Home, home, isOffense: true, offenseBook);
        Require(puntGoCards.Count > 0 &&
                puntGoCards.All(static card => card.ActionKind == PlayCardActionKind.OffensePlay),
            "After Go For It the suggestions must be scrimmage plays; the decision screen owns the kicks.");
        RequireAllLegal(puntSnap, puntGoCards, "fourth-and-long go-for-it");
        Require(!PlayCallerCatalog.IsSuggestionLegal(puntSnap, PlayCallerCatalog.CreatePuntCard(null)),
            "A punt card must not be legal as a scrimmage suggestion in PlaySelection.");

        // 3. Field-goal range: a 39-yard attempt at the opponent 22 is the recommendation.
        ExhibitionSnapshot fgSnap = CreateSituationSnapshot(
            controller, quarter: 2, remainingSeconds: 420, down: 4, yardsToGain: 6f,
            ownYards: 78f, homeScore: 10, awayScore: 10, possession: TeamSide.Home);
        PlayCallerDecisionAdvice fgAdvice = PlayCallerCatalog.RecommendFourthDown(
            fgSnap, home, fieldGoalAvailable: true);
        Require(fgAdvice.RecommendedKey == "fourth-field-goal",
            $"4th & 6 at the opponent 22 must recommend a field goal, got '{fgAdvice.RecommendedKey}'.");
        Require(fgAdvice.CoachReason.Contains("FG 39 YD", StringComparison.Ordinal),
            $"Field-goal rationale must carry the 39-yard distance, got '{fgAdvice.CoachReason}'.");
        Require(fgAdvice.Detail.Contains("make from 39 yd", StringComparison.Ordinal),
            $"Field-goal detail must carry the distance and make estimate, got '{fgAdvice.Detail}'.");
        Require(!PlayCallerCatalog.IsSuggestionLegal(puntSnap, PlayCallerCatalog.CreateFieldGoalCard(puntSnap.DownDistance, null)),
            "A field-goal card must not be legal as a 4th-down scrimmage suggestion in PlaySelection.");

        ExhibitionSnapshot lastSecondFgSnap = CreateSituationSnapshot(
            controller, quarter: 2, remainingSeconds: 3, down: 2, yardsToGain: 5f,
            ownYards: 78f, homeScore: 10, awayScore: 10, possession: TeamSide.Home);
        IReadOnlyList<PlayCallerCardItem> lastSecondFgCards = BuildSuggestions(
            catalog, lastSecondFgSnap, TeamSide.Home, home, isOffense: true, offenseBook);
        Require(lastSecondFgCards.Count > 0 &&
                lastSecondFgCards.All(static card => card.ActionKind == PlayCardActionKind.OffensePlay),
            "Even when a kick could end the half, the scrimmage suggestions grid must contain only scrimmage plays.");
        Require(!PlayCallerCatalog.IsSuggestionLegal(lastSecondFgSnap,
                PlayCallerCatalog.CreateFieldGoalCard(lastSecondFgSnap.DownDistance, null)),
            "An early-down field goal must not enter the scrimmage suggestions grid.");
        Require(PlayCallerCatalog.RecommendLastSecondFieldGoal(lastSecondFgSnap, home)?.CoachReason is { } kickReason &&
                kickReason.Contains("Q2 0:03", StringComparison.Ordinal) &&
                kickReason.Contains("LAST-SECOND FG", StringComparison.Ordinal),
            "The separate kick action must carry the actual clock and rationale.");
        Require(PlayCallerCatalog.RecommendLastSecondFieldGoal(puntSnap, home) is null,
            "The early-down kick action must stay out of the fourth-down decision.");
        RequireAllLegal(lastSecondFgSnap, lastSecondFgCards, "last-second scrimmage suggestions");

        // 4. Fourth-and-long in a late deficit: going for it is correct and the play rationale says why.
        ExhibitionSnapshot goSnap = CreateSituationSnapshot(
            controller, quarter: 4, remainingSeconds: 45, down: 4, yardsToGain: 4f,
            ownYards: 74f, homeScore: 17, awayScore: 21, possession: TeamSide.Home);
        PlayCallerDecisionAdvice goAdvice = PlayCallerCatalog.RecommendFourthDown(
            goSnap, home, fieldGoalAvailable: true);
        Require(goAdvice.RecommendedKey == "fourth-go",
            $"Trailing by 4 with 45s left must recommend going for it, got '{goAdvice.RecommendedKey}'.");
        Require(goAdvice.CoachReason.Contains("4TH & 4", StringComparison.Ordinal) &&
                goAdvice.CoachReason.Contains("NEED TD", StringComparison.Ordinal),
            $"Go-for-it rationale must explain the touchdown need, got '{goAdvice.CoachReason}'.");
        IReadOnlyList<PlayCallerCardItem> goCards = BuildSuggestions(
            catalog, goSnap, TeamSide.Home, home, isOffense: true, offenseBook);
        Require(goCards.Count > 0 && goCards[0].ActionKind == PlayCardActionKind.OffensePlay,
            "Go-for-it suggestions must lead with a scrimmage conversion call.");
        Require(goCards[0].CoachReason is { } goPlayReason &&
                goPlayReason.Contains("4TH & 4", StringComparison.Ordinal) &&
                goPlayReason.Contains("GO", StringComparison.Ordinal),
            $"Go-for-it suggestion rationale must carry the fourth-down conversion, got '{goCards[0].CoachReason}'.");
        RequireAllLegal(goSnap, goCards, "fourth-down go-for-it");

        // 5. End of half: a leading offense is told to run the clock out.
        ExhibitionSnapshot halfSnap = CreateSituationSnapshot(
            controller, quarter: 2, remainingSeconds: 32, down: 1, yardsToGain: 10f,
            ownYards: 42f, homeScore: 17, awayScore: 10, possession: TeamSide.Home);
        Require(GameSituationEvaluator.Evaluate(
                halfSnap, TeamSide.Home, home.Tendencies).IsEndOfHalf,
            "The Q2 0:32 snapshot must evaluate as end of half.");
        IReadOnlyList<PlayCallerCardItem> halfCards = BuildSuggestions(
            catalog, halfSnap, TeamSide.Home, home, isOffense: true, offenseBook);
        Require(halfCards.Count > 0 && halfCards[0].Metadata?.ConceptGroup == "Run",
            "Leading at the end of the half must lead with a run.");
        Require(halfCards[0].CoachReason is { } halfReason &&
                halfReason.Contains("Q2 0:32", StringComparison.Ordinal) &&
                halfReason.Contains("RUN OUT THE HALF", StringComparison.Ordinal),
            $"End-of-half rationale must carry Q2 0:32 and RUN OUT THE HALF, got '{halfCards[0].CoachReason}'.");
        RequireAllLegal(halfSnap, halfCards, "end-of-half clock drain");

        // 6. Protecting a late lead: the offense burns clock and the defense plays prevent coverage.
        ExhibitionSnapshot leadSnap = CreateSituationSnapshot(
            controller, quarter: 4, remainingSeconds: 200, down: 2, yardsToGain: 6f,
            ownYards: 40f, homeScore: 24, awayScore: 17, possession: TeamSide.Home);
        Require(GameSituationEvaluator.Evaluate(
                leadSnap, TeamSide.Home, home.Tendencies).IsProtectingLead,
            "The Q4 3:20 lead snapshot must evaluate as protecting a lead.");
        IReadOnlyList<PlayCallerCardItem> leadCards = BuildSuggestions(
            catalog, leadSnap, TeamSide.Home, home, isOffense: true, offenseBook);
        Require(leadCards.Count > 0 && leadCards[0].Metadata?.ConceptGroup == "Run",
            "Protecting a late lead must lead with a clock-drain run.");
        Require(leadCards[0].CoachReason is { } leadReason &&
                leadReason.Contains("Q4 3:20", StringComparison.Ordinal) &&
                leadReason.Contains("+7", StringComparison.Ordinal) &&
                leadReason.Contains("BURN CLOCK", StringComparison.Ordinal),
            $"Clock-drain rationale must carry Q4 3:20, +7 and BURN CLOCK, got '{leadCards[0].CoachReason}'.");
        RequireAllLegal(leadSnap, leadCards, "late-lead clock drain");

        ExhibitionSnapshot preventSnap = CreateSituationSnapshot(
            controller, quarter: 4, remainingSeconds: 48, down: 2, yardsToGain: 10f,
            ownYards: 45f, homeScore: 24, awayScore: 17, possession: TeamSide.Away);
        IReadOnlyList<PlayCallerCardItem> preventCards = BuildSuggestions(
            catalog, preventSnap, TeamSide.Home, home, isOffense: false, defenseBook);
        Require(preventCards.Count > 0 && preventCards[0].Metadata?.IsPrevent == true,
            "Protecting a late lead on defense must lead with a prevent call.");
        Require(preventCards[0].CoachReason is { } preventReason &&
                preventReason.Contains("Q4 0:48", StringComparison.Ordinal) &&
                preventReason.Contains("+7", StringComparison.Ordinal) &&
                preventReason.Contains("PREVENT DEEP", StringComparison.Ordinal),
            $"Prevent rationale must carry Q4 0:48, +7 and PREVENT DEEP, got '{preventCards[0].CoachReason}'.");
        RequireAllLegal(preventSnap, preventCards, "late-lead prevent");

        // 7. Try chart: the two-point recommendation carries the score/time context.
        ExhibitionSnapshot trySnap = CreateSituationSnapshot(
            controller, quarter: 4, remainingSeconds: 120, down: 1, yardsToGain: 2f,
            ownYards: 98f, homeScore: 20, awayScore: 22, possession: TeamSide.Home,
            clockRunning: false, isTry: true);
        PlayCallerDecisionAdvice tryAdvice = PlayCallerCatalog.RecommendTry(trySnap, home);
        Require(tryAdvice.RecommendedKey == "try-2pt",
            $"Down 2 in Q4 must recommend the two-point try, got '{tryAdvice.RecommendedKey}'.");
        Require(tryAdvice.CoachReason.Contains("Q4 2:00", StringComparison.Ordinal) &&
                tryAdvice.CoachReason.Contains("GO FOR TWO", StringComparison.Ordinal),
            $"Try rationale must carry Q4 2:00 and GO FOR TWO, got '{tryAdvice.CoachReason}'.");

        var menuCaller = new ExhibitionPlayCallerUi();
        host.AddChild(menuCaller);
        try
        {
            // Fourth down is the regular playbook with Punt and Field Goal pinned in front: no go-for-it step.
            KickKind[] fourthKicks = [KickKind.Punt, KickKind.FieldGoal];
            menuCaller.ShowPlaySelection(puntSnap, TeamSide.Home, isOffense: true, home,
                offenseBook, defenseBook, showTryChoice: false, specialTeamsKicks: fourthKicks);
            Require(menuCaller.GetCurrentFocusedCardKey() == "fourth-punt",
                "The punt situation must focus the recommended pinned punt card.");
            Require(menuCaller.VisibleCards.Take(2).Select(static card => card.Key)
                        .SequenceEqual(["fourth-punt", "fourth-field-goal"]) &&
                    menuCaller.VisibleCards.Any(static card => card.ActionKind == PlayCardActionKind.OffensePlay) &&
                    menuCaller.VisibleCards.All(static card => card.Key != "fourth-go"),
                "Fourth down must pin Punt and Field Goal in front of the scrimmage plays, without a go-for-it card.");
            PlayCallerCardItem puntCard = menuCaller.VisibleCards.Single(static card => card.Key == "fourth-punt");
            Require(puntCard.CoachReason == puntAdvice.CoachReason,
                "The fourth-down punt card must display the situational coach pick.");
            Require(puntCard.DetailSummary == puntAdvice.Detail,
                "The fourth-down punt card must display the situational rationale.");

            string scrimmageKey = menuCaller.VisibleCards.First(static card =>
                card.ActionKind == PlayCardActionKind.OffensePlay).Key;
            Require(menuCaller.FocusCardByKeyForCheck(scrimmageKey),
                "The player must be able to move focus from the pinned punt to a scrimmage play.");
            ExhibitionSnapshot tickingPuntSnap = puntSnap with
            {
                GameClock = puntSnap.GameClock with { RemainingTicks = puntSnap.GameClock.RemainingTicks - 60 }
            };
            menuCaller.ShowPlaySelection(tickingPuntSnap, TeamSide.Home, isOffense: true, home,
                offenseBook, defenseBook, showTryChoice: false, specialTeamsKicks: fourthKicks);
            Require(menuCaller.GetCurrentFocusedCardKey() == scrimmageKey,
                "A clock refresh on fourth down must keep the player's current choice.");

            menuCaller.ShowPlaySelection(fgSnap, TeamSide.Home, isOffense: true, home,
                offenseBook, defenseBook, showTryChoice: false, specialTeamsKicks: fourthKicks);
            Require(menuCaller.GetCurrentFocusedCardKey() == "fourth-field-goal",
                "The field-goal situation must focus the recommended kick card.");
            PlayCallerCardItem fgCard = menuCaller.VisibleCards.Single(static card => card.Key == "fourth-field-goal");
            Require(fgCard.CoachReason == fgAdvice.CoachReason,
                "The field-goal card must display the coach pick.");
            Require(fgCard.DetailSummary == fgAdvice.Detail,
                "The field-goal card must display the distance rationale.");

            menuCaller.ShowPlaySelection(goSnap, TeamSide.Home, isOffense: true, home,
                offenseBook, defenseBook, showTryChoice: false, specialTeamsKicks: fourthKicks);
            PlayCallerCardItem? goFocus = menuCaller.VisibleCards.SingleOrDefault(card =>
                card.Key == menuCaller.GetCurrentFocusedCardKey());
            Require(goFocus?.ActionKind == PlayCardActionKind.OffensePlay,
                $"A go-for-it situation must focus a scrimmage play, got '{menuCaller.GetCurrentFocusedCardKey()}'.");
            Require(menuCaller.InspectorDiagramModel?.Strokes.All(static stroke =>
                    stroke.Kind != DiagramStrokeKind.KickTrajectory) == true,
                "A focused scrimmage play must not show a kick trajectory.");
            Require(menuCaller.VisibleCards.Where(static card => card.KickKind is not null)
                    .All(static card => card.CoachReason is null),
                "When the coach says go for it, the pinned kicks must not carry the coach pick.");

            // The try is the playbook with the extra point pinned in front; any scrimmage play goes for two.
            menuCaller.ShowPlaySelection(trySnap, TeamSide.Home, isOffense: true, home,
                offenseBook, defenseBook, showTryChoice: true);
            PlayCallerCardItem patCard = menuCaller.VisibleCards[0];
            Require(patCard.Key == "try-pat" && patCard.TryOption == TryOption.ExtraPoint &&
                    menuCaller.VisibleCards.Skip(1).Any(static card => card.ActionKind == PlayCardActionKind.OffensePlay) &&
                    menuCaller.VisibleCards.All(static card => card.Key != "try-2pt"),
                "The try must pin the extra point in front of the scrimmage plays, without a two-point card.");
            Require(menuCaller.VisibleCards.Single(card => card.Key == menuCaller.GetCurrentFocusedCardKey())
                    .ActionKind == PlayCardActionKind.OffensePlay,
                "When the chart says go for two, the try must focus a scrimmage play.");
            Require(patCard.CoachReason is { } patReason && patReason.Contains(tryAdvice.CoachReason, StringComparison.Ordinal),
                $"The pinned extra point must carry the try chart's go-for-two pick, got '{patCard.CoachReason}'.");
        }
        finally
        {
            host.RemoveChild(menuCaller);
            menuCaller.QueueFree();
        }

        // 8. Gamepad activation: focus the suggested card and press A through the caller input path.
        var suggestionCaller = new ExhibitionPlayCallerUi();
        host.AddChild(suggestionCaller);
        string? gamepadSelection = null;
        Action<string> gamepadSpy = playId => gamepadSelection = playId;
        suggestionCaller.OffensePlaySelected += gamepadSpy;
        try
        {
            KickKind? selectedKick = null;
            suggestionCaller.SpecialTeamsKickRequested += kind => selectedKick = kind;
            suggestionCaller.ShowPlaySelection(lastSecondFgSnap, TeamSide.Home, isOffense: true, home,
                offenseBook, defenseBook, showTryChoice: false);
            suggestionCaller.HandleInputForCheck(JoyPress(JoyButton.A));
            Require(selectedKick == KickKind.FieldGoal &&
                    suggestionCaller.VisibleCards.All(static card => card.ActionKind == PlayCardActionKind.OffensePlay),
                "Gamepad A must activate the separate last-second kick without adding it to the grid.");

            suggestionCaller.ShowPlaySelection(shortSnap, TeamSide.Home, isOffense: true, home,
                offenseBook, defenseBook, showTryChoice: false);
            Require(suggestionCaller.VisibleCards.Count > 0 &&
                    suggestionCaller.VisibleCards[0].Key == "goal-line-qb-sneak",
                "The suggestion caller must open on the short-yardage sneak.");
            Require(suggestionCaller.FocusCardByKeyForCheck("goal-line-qb-sneak"),
                "The suggestion caller must focus the sneak card.");
            suggestionCaller.HandleInputForCheck(JoyPress(JoyButton.A));
            Require(gamepadSelection == "goal-line-qb-sneak",
                $"Gamepad A on the focused suggestion must call it immediately, got '{gamepadSelection ?? "<none>"}'.");
        }
        finally
        {
            suggestionCaller.OffensePlaySelected -= gamepadSpy;
            host.RemoveChild(suggestionCaller);
            suggestionCaller.QueueFree();
        }
    }

    private static void VerifyOffenseAndDefenseCategoryBrowsing(Node3D host, ExhibitionController controller)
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
        Require(caller.VisibleCategoryLabels.Count == 6,
            $"Offense must display all 6 categories, found {caller.VisibleCategoryLabels.Count}.");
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

        caller.SelectSubFilterForCheck("RPO");
        Require(caller.VisibleCards.Count >= 4 &&
                caller.VisibleCards.All(static card => card.Play?.Concept == PlayConcept.RunPassOption),
            "Offense Concept > RPO must expose the authored give, keep and throw calls.");
        caller.SelectSubFilterForCheck("Misdirection");
        Require(caller.VisibleCards.Any(static card => card.Key == "shotgun-jet-sweep") &&
                caller.VisibleCards.Any(static card => card.Key == "singleback-end-around"),
            "Offense Concept > Misdirection must expose the two receiver exchange calls.");
        Require(caller.VisibleSubFilterLabels.Contains(PlayCallerCatalog.PlayActionFilter, StringComparer.Ordinal),
            $"Offense Concept must offer a '{PlayCallerCatalog.PlayActionFilter}' filter.");
        caller.SelectSubFilterForCheck(PlayCallerCatalog.PlayActionFilter);
        Require(caller.VisibleCards.Count >= 6 &&
                caller.VisibleCards.All(static card => card.Metadata is { IsPlayAction: true, ConceptGroup: "Pass" } &&
                    card.Play?.Concept is PlayConcept.PlayAction or PlayConcept.Bootleg) &&
                NewPlayActionIds.All(id => caller.VisibleCards.Any(card => card.Key == id)),
            $"Offense Concept > Play Action must list only the play-action and boot passes, got {caller.VisibleCards.Count}.");

        caller.SelectSubFilterForCheck("Special Teams");
        Require(caller.VisibleCards.Count == 2 &&
                caller.VisibleCards.Any(static c => c.KickKind == KickKind.FieldGoal) &&
                caller.VisibleCards.Any(static c => c.KickKind == KickKind.Punt),
            "Offense Concept > Special Teams must list Field Goal and Punt.");

        // #11: personnel packages are an additive grouping. The package tab keeps every legal call in the
        // grouping regardless of formation/concept, and the other tabs still expose the full playbook.
        caller.SelectCategoryForCheck(PlayCallerCategory.Package);
        Require(caller.VisibleSubFilterLabels.Contains("11", StringComparer.Ordinal),
            $"Package tab must list the 11-personnel grouping, got [{string.Join(", ", caller.VisibleSubFilterLabels)}].");
        caller.SelectSubFilterForCheck("11");
        Require(caller.VisibleCards.Count >= 5, "11 personnel must contain multiple legal calls.");
        Require(caller.VisibleCards.All(static card => card.Play is not null &&
                PlayCallerCatalog.PersonnelPackageCode(card.Play, isOffense: true) == "11"),
            "Every 11-personnel card must carry the 11 package code.");
        Require(caller.VisibleCards.Any(static card => card.Key == "shotgun-slants"),
            "The 11-personnel package must include shotgun-slants.");
        RequireAllLegal(snap, caller.VisibleCards, "Package");
        caller.SelectCategoryForCheck(PlayCallerCategory.Formation);
        caller.SelectSubFilterForCheck("Shotgun");
        Require(caller.VisibleCards.Count >= 5,
            "Formation > Shotgun must still list the full Shotgun group after the package view.");
        caller.SelectCategoryForCheck(PlayCallerCategory.PlayType);
        caller.SelectSubFilterForCheck("Pass");

        // Favorite toggle via keyboard F on Pass play, verify Favorites tab contains it.
        Require(caller.FocusCardByKeyForCheck("shotgun-slants"), "shotgun-slants must be present in Pass filter.");
        caller.HandleInputForCheck(KeyPress(Key.F));
        Require(caller.Catalog.IsFavorite(isOffense: true, "shotgun-slants"), "Key F must favorite focused offense play.");

        // #11: a rebuilt caller (new controller/menu return) resolves favorites from the shared session store.
        var rebuiltCaller = new ExhibitionPlayCallerUi();
        host.AddChild(rebuiltCaller);
        try
        {
            rebuiltCaller.ShowPlaySelection(snap, offenseTeam, isOffense: true, offDef,
                controller.Match.OffensePlaybook, controller.Match.DefensePlaybook, showTryChoice: false);
            Require(rebuiltCaller.Catalog.IsFavorite(isOffense: true, "shotgun-slants"),
                "A rebuilt caller must reopen with the offense favorite saved.");
            Require(!rebuiltCaller.Catalog.IsFavorite(isOffense: false, "shotgun-slants"),
                "Offense favorites must not leak into the defense side.");
            rebuiltCaller.SelectCategoryForCheck(PlayCallerCategory.Favorites);
            Require(rebuiltCaller.VisibleCards.Count == 1 && rebuiltCaller.VisibleCards[0].Key == "shotgun-slants",
                "A rebuilt caller's Favorites tab must show the saved favorite.");
        }
        finally
        {
            host.RemoveChild(rebuiltCaller);
            rebuiltCaller.QueueFree();
        }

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
        Require(caller.VisibleCategoryLabels.Count == 6,
            $"Defense must display all 6 categories, found {caller.VisibleCategoryLabels.Count}.");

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

        caller.SelectSubFilterForCheck("Sim Pressure");
        Require(caller.VisibleCards.Count >= 3 &&
                caller.VisibleCards.All(static c => c.Metadata is { IsBlitz: false, RusherCount: 4 }) &&
                caller.VisibleCards.Any(static c => c.Key == "nickel-double-mug-sim-two"),
            "Defense Concept > Sim Pressure must show the four-rusher exchange calls.");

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

        // The authority accepts the recommended scrimmage call in the committed PlaySelection phase.
        VerifySuggestedPlayAuthorityConsistency(controller, offenseTeam, offDef);

        // Restore Defense play caller for subsequent pause checks.
        caller.ShowPlaySelection(controller.Match.Snapshot, defenseTeam, isOffense: false, defDef,
            controller.Match.OffensePlaybook, controller.Match.DefensePlaybook, showTryChoice: false);
    }

    private static void VerifySuggestedPlayAuthorityConsistency(
        ExhibitionController controller, TeamSide offenseTeam, TeamDefinition offenseTeamDef)
    {
        ExhibitionSnapshot snap = controller.Match.Snapshot;
        Require(snap.Phase == ExhibitionPhase.PlaySelection,
            "Suggestion authority consistency must run in committed PlaySelection.");
        Require(!controller.TrySubmitGameCommand(offenseTeam, ExhibitionCommandKind.KickIntent,
                kick: new KickIntent(KickKind.Punt, 0.85f, 0f, 0.6f)),
            "A punt intent must be rejected in PlaySelection; the fourth-down decision screen owns it.");

        var catalog = new PlayCallerCatalog();
        IReadOnlyList<PlayCallerCardItem> suggestions = catalog.BuildCards(
            snap, offenseTeam, offenseTeamDef, isOffense: true,
            PlayCallerCategory.Suggestions, null, controller.Match.OffensePlaybook);
        PlayCallerCardItem suggestion = suggestions.First(static card =>
            card.ActionKind == PlayCardActionKind.OffensePlay && card.Play is not null);
        Require(PlayCallerCatalog.IsSuggestionLegal(snap, suggestion),
            $"Suggested play '{suggestion.Key}' must be legal in PlaySelection.");
        Require(controller.TrySubmitGameCommand(offenseTeam, ExhibitionCommandKind.SelectOffensePlay,
                playId: suggestion.Play!.Id),
            $"The authority must admit suggested play '{suggestion.Key}' in PlaySelection.");
        controller.AdvanceOneAuthoritativeTick();
        Require(controller.Match.Snapshot.SelectedOffensePlayId == suggestion.Play.Id,
            $"Suggested play '{suggestion.Key}' must commit in the authority.");

        Require(controller.TrySubmitGameCommand(offenseTeam, ExhibitionCommandKind.SelectOffensePlay,
                playId: "shotgun-slants"),
            "The restoration call must be admitted after the suggestion check.");
        controller.AdvanceOneAuthoritativeTick();
        Require(controller.Match.Snapshot.SelectedOffensePlayId == "shotgun-slants",
            "The restoration call must restore the committed offense selection.");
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
                caller.ShowTryDefenseSelection(snap, defense, defenseTeam,
                    controller.Match.GetPlaceKickDefense("field-goal-block"),
                    controller.Match.GetPlaceKickDefense("field-goal-safe"));
                Require(caller.VisibleCards.Count == 2, "PAT defense caller must show exactly two cards.");
                Require(caller.VisibleCards.All(static card => card.ActionKind == PlayCardActionKind.SpecialTeamsDefense),
                    "PAT defense cards must be special-teams looks, not scrimmage defenses.");
                Require(caller.VisibleCards.Select(static card => card.SpecialTeamsPlayId)
                        .SequenceEqual(["field-goal-block", "field-goal-safe"]),
                    "PAT defense caller must show block then safe.");
                foreach (PlayCallerCardItem card in caller.VisibleCards)
                {
                    PlayDefinition play = controller.Match.GetPlaceKickDefense(card.SpecialTeamsPlayId!);
                    int rushers = play.Assignments.Count(static assignment => assignment.Kind == AssignmentKind.Rush);
                    Require(card.Play == play && card.FormationLabel.Contains($"{rushers} Rushers", StringComparison.Ordinal),
                        "Each PAT card must use the authority's formation and rush count.");
                }
                Require(caller.FocusCardByKeyForCheck("try-defense-safe"), "Must focus the safe PAT look.");
                Require(caller.ActivateFocusedCardForCheck(), "Activating the safe PAT look must succeed.");
                Require(selectedLook == "field-goal-safe", "The safe PAT card must submit the authoritative safe id.");
            }
            finally
            {
                caller.DefensePlaySelected -= lookSpy;
            }

            // Fourth down: Punt and Field Goal are pinned cards in the regular playbook (no go-for-it step).
            KickKind? requestedKick = null;
            string? scrimmageCall = null;
            ReturnVariant? returnCall = null;
            Action<KickKind> kickSpy = kind => requestedKick = kind;
            Action<string> playSpy = id => scrimmageCall = id;
            Action<ReturnVariant> returnSpy = call => returnCall = call;
            caller.SpecialTeamsKickRequested += kickSpy;
            caller.OffensePlaySelected += playSpy;
            caller.ReturnPlaySelected += returnSpy;
            try
            {
                caller.ShowPlaySelection(snap, offense, isOffense: true, offenseTeam,
                    controller.Match.OffensePlaybook, controller.Match.DefensePlaybook, showTryChoice: false,
                    specialTeamsKicks: [KickKind.Punt, KickKind.FieldGoal]);
                Require(caller.VisibleCards.Take(2).Select(static card => card.Key)
                        .SequenceEqual(["fourth-punt", "fourth-field-goal"]) &&
                        caller.VisibleCards.Count(static card => card.ActionKind == PlayCardActionKind.SpecialTeamsKick) == 2,
                    "Fourth-down caller must pin punt and field goal once each, ahead of the plays.");
                Require(caller.FocusCardByKeyForCheck("fourth-field-goal"), "Must focus the field-goal card.");
                Require(caller.ActivateFocusedCardForCheck() && requestedKick == KickKind.FieldGoal,
                    "The field-goal card must request a field-goal kick.");
                requestedKick = null;
                Require(caller.FocusCardByKeyForCheck("fourth-punt") && caller.ActivateFocusedCardForCheck() &&
                        requestedKick == KickKind.Punt,
                    "The punt card must request a punt.");
                string playKey = caller.VisibleCards.First(static card => card.ActionKind == PlayCardActionKind.OffensePlay).Key;
                Require(caller.FocusCardByKeyForCheck(playKey) && caller.ActivateFocusedCardForCheck() &&
                        scrimmageCall == playKey,
                    "A scrimmage play on the fourth-down sheet must be callable directly.");

                caller.ShowPlaySelection(snap, offense, isOffense: true, offenseTeam,
                    controller.Match.OffensePlaybook, controller.Match.DefensePlaybook, showTryChoice: false,
                    specialTeamsKicks: [KickKind.Punt]);
                Require(caller.VisibleCards.All(static card => card.Key != "fourth-field-goal"),
                    "Out-of-range fourth downs must not pin the field-goal card.");

                // The receiving defense sees its return calls pinned in front of the defensive playbook.
                caller.ShowPlaySelection(snap, defense, isOffense: false, defenseTeam,
                    controller.Match.OffensePlaybook, controller.Match.DefensePlaybook, showTryChoice: false,
                    returnCalls: [ReturnVariant.Middle, ReturnVariant.Left, ReturnVariant.Right, ReturnVariant.FairCatch]);
                Require(caller.VisibleCards.Take(4).All(static card => card.ActionKind == PlayCardActionKind.ReturnCall) &&
                        caller.VisibleCards.Skip(4).Any(static card => card.ActionKind == PlayCardActionKind.DefensePlay),
                    "Fourth-down defense must pin the four return calls in front of the defensive plays.");
                Require(caller.FocusCardByKeyForCheck("return-left") && caller.ActivateFocusedCardForCheck() &&
                        returnCall == ReturnVariant.Left,
                    "The Punt Return Left card must request a left return.");

                // A kickoff return is its own short sheet: three directions, no fair catch.
                caller.ShowReturnCallSelection(snap, defense, defenseTeam, kickoff: true);
                Require(caller.VisibleCards.Select(static card => card.ReturnCall)
                        .SequenceEqual(new ReturnVariant?[] { ReturnVariant.Middle, ReturnVariant.Left, ReturnVariant.Right }),
                    "The kick-return sheet must offer Middle, Left and Right only.");
            }
            finally
            {
                caller.SpecialTeamsKickRequested -= kickSpy;
                caller.OffensePlaySelected -= playSpy;
                caller.ReturnPlaySelected -= returnSpy;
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
        Require(caller.FocusCardByKeyForCheck("try-pat"), "Must focus the pinned Extra Point option.");
        controller.HandleUnhandledInputForCheck(KeyPress(Key.Escape));
        Require(hud.IsPauseMenuVisible && caller.IsSuspendedForPause,
            "Pause during Try selection must suspend caller cleanly.");
        hud.ResumeButtonForCheck.EmitSignal(BaseButton.SignalName.Pressed);
        Require(!hud.IsPauseMenuVisible && caller.GetCurrentFocusedCardKey() == "try-pat",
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

    private static void VerifyOffensePreSnapAdjustmentControls(ExhibitionController controller)
    {
        ExhibitionSnapshot snap = controller.Match.Snapshot;
        ExhibitionPlayCallerUi caller = controller.PlayCaller;
        TeamSide offense = snap.Possession;
        Require(snap.Phase == ExhibitionPhase.PreSnap && snap.SelectedOffensePlayId == "shotgun-slants",
            $"The offense pre-snap adjustment check must start on shotgun-slants, got {snap.Phase}/{snap.SelectedOffensePlayId}.");
        Require(caller.IsPreSnapBarVisible, "Offense PreSnap must show the pre-snap bar.");
        Require(caller.HasAudibleControlForCheck("shotgun-inside-zone"),
            "The pre-snap bar must offer the formation-compatible run audible.");
        Require(!caller.HasAudibleControlForCheck("goal-line-power"),
            "The pre-snap bar must not offer a personnel-changing audible.");

        // Run call -> quick pass audible through the production button path.
        Require(caller.HandleOffenseAdjustmentInput(new InputEventJoypadButton { Pressed = true, ButtonIndex = JoyButton.Y }) &&
                caller.HandleOffenseAdjustmentInput(new InputEventJoypadButton { Pressed = true, ButtonIndex = JoyButton.A }),
            "Gamepad Y must focus the first audible and A must activate it.");
        controller.AdvanceOneAuthoritativeTick();
        Require(controller.Match.Snapshot.SelectedOffensePlayId == "shotgun-inside-zone",
            "The compatible run audible must commit.");
        Require(caller.HandleOffenseAdjustmentInput(new InputEventKey { Pressed = true, PhysicalKeycode = Key.Enter }),
            "Keyboard Enter must activate the focused quick-pass audible after the caller rebuilds.");
        controller.AdvanceOneAuthoritativeTick();
        snap = controller.Match.Snapshot;
        Require(snap.SelectedOffensePlayId == "shotgun-slants" && snap.Phase == ExhibitionPhase.PreSnap,
            "The run-to-quick-pass audible must commit in PreSnap.");

        // A direct incompatible request is rejected without changing the call, personnel or hash.
        string beforeHash = snap.StateHash;
        int[] beforeLineup = [.. controller.Match.ActiveOffenseLineup.Select(static p => p.PlayerId.Value).Order()];
        Require(!controller.TrySubmitGameCommand(offense, ExhibitionCommandKind.Audible, playId: "goal-line-power"),
            "A personnel-changing audible must be rejected.");
        Require(controller.Match.Snapshot.StateHash == beforeHash &&
                controller.Match.Snapshot.SelectedOffensePlayId == "shotgun-slants" &&
                controller.Match.ActiveOffenseLineup.Select(static p => p.PlayerId.Value).Order().SequenceEqual(beforeLineup),
            "A rejected audible must not change the call, personnel or committed hash.");

        // Hot route: the caller offers one legal option per eligible receiver, and one is accepted per snap.
        IReadOnlyList<HotRouteState> hotRoutes = controller.Match.GetHotRouteOptions();
        Require(hotRoutes.Count > 0 && caller.HasHotRouteControlForCheck,
            "PreSnap must expose at least one legal hot-route control.");
        Require(caller.HotRouteControlTextForCheck.StartsWith("Hot #", StringComparison.Ordinal),
            $"The hot-route control must name its receiver, got '{caller.HotRouteControlTextForCheck}'.");
        HotRouteState requested = hotRoutes[0];
        Require(caller.ActivateHotRouteControlForCheck(), "The hot-route control must activate.");
        controller.AdvanceOneAuthoritativeTick();
        snap = controller.Match.Snapshot;
        Require(snap.HotRoute == requested,
            $"The accepted hot route must commit as {requested}, got {snap.HotRoute}.");
        PlayerAssignmentSnapshot routeRow = snap.ActivePlaySnapshot!.Intelligence!.Players
            .Single(assignment => assignment.Player.Value == requested.Slot + 1);
        Require(routeRow.Kind == AssignmentKind.PassRoute && routeRow.Route == requested.Route,
            "The committed assignment projection must carry the hot route.");
        Require(controller.Match.ActiveOffenseLineup.Select(static p => p.PlayerId.Value).Order()
                .SequenceEqual(beforeLineup),
            "A hot route must not change personnel.");
        Require(!caller.HasHotRouteControlForCheck,
            "Only one hot route is legal per snap; the controls must hide after the accepted call.");
        string afterHotRoute = snap.StateHash;
        Require(!controller.TrySubmitGameCommand(offense, ExhibitionCommandKind.HotRoute,
                hotRouteSlot: requested.Slot, hotRouteRoute: RouteKind.Slant),
            "A second hot route in the same pre-snap must be rejected.");
        Require(controller.Match.Snapshot.StateHash == afterHotRoute,
            "A rejected second hot route must not change the committed hash.");

        // Protection slide against the called pressure look, then the same one-per-snap rule.
        Require(caller.HasProtectionSlideControlForCheck(ProtectionSlide.Left) &&
                caller.HasProtectionSlideControlForCheck(ProtectionSlide.Right) &&
                caller.HasProtectionSlideControlForCheck(ProtectionSlide.Center),
            "PreSnap must expose all three protection-slide directions.");
        Require(caller.ActivateProtectionSlideControlForCheck(ProtectionSlide.Left),
            "The left protection-slide control must activate.");
        controller.AdvanceOneAuthoritativeTick();
        snap = controller.Match.Snapshot;
        Require(snap.ProtectionSlide == ProtectionSlide.Left,
            $"The left protection slide must commit, got {snap.ProtectionSlide}.");
        PlayOptions options = controller.ActivePlayOptionsForCheck ??
            throw new InvalidOperationException("The offense play options must be bound in PreSnap.");
        ProtectionRead read = PlayProtectionArt.Read(options, snap.ActivePlaySnapshot);
        Require(read.Banner.Contains("SLIDE L", StringComparison.Ordinal),
            $"The protection read must publish the accepted slide, got '{read.Banner}'.");
        if (controller.ProtectionBannerForCheck.Length > 0)
        {
            Require(controller.ProtectionBannerForCheck.Contains("SLIDE L", StringComparison.Ordinal),
                "The rendered protection banner must publish the accepted slide.");
        }

        Require(!caller.HasProtectionSlideControlForCheck(ProtectionSlide.Right),
            "Slide controls must hide after the one accepted slide.");
        string afterSlide = snap.StateHash;
        Require(!controller.TrySubmitGameCommand(offense, ExhibitionCommandKind.ProtectionSlide,
                protectionSlide: ProtectionSlide.Right),
            "A second protection slide in the same pre-snap must be rejected.");
        Require(controller.Match.Snapshot.StateHash == afterSlide,
            "A rejected second slide must not change the committed hash.");

        // Late requests after the snap are rejected and leave live play untouched.
        Require(controller.TrySubmitGameCommand(offense, ExhibitionCommandKind.Snap), "The snap must be admitted.");
        controller.AdvanceOneAuthoritativeTick();
        Require(controller.Match.Snapshot.Phase == ExhibitionPhase.LivePlay,
            "The offense must reach LivePlay after the snap.");
        string liveHash = controller.Match.Snapshot.StateHash;
        Require(!controller.TrySubmitGameCommand(offense, ExhibitionCommandKind.HotRoute,
                hotRouteSlot: requested.Slot, hotRouteRoute: RouteKind.Curl),
            "A late hot route must be rejected in LivePlay.");
        Require(!controller.TrySubmitGameCommand(offense, ExhibitionCommandKind.ProtectionSlide,
                protectionSlide: ProtectionSlide.Center),
            "A late protection slide must be rejected in LivePlay.");
        Require(!controller.TrySubmitGameCommand(offense, ExhibitionCommandKind.Audible, playId: "shotgun-verticals"),
            "A late audible must be rejected in LivePlay.");
        Require(controller.Match.Snapshot.StateHash == liveHash,
            "Rejected late adjustments must not change the live committed hash.");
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

            PlayerId cycleStart = controller.ControlledDefenderForCheck;
            var defenders = new HashSet<PlayerId>();
            for (int i = 0; i < 11; i++)
            {
                PlayerId selected = controller.ControlledDefenderForCheck;
                Require(IsDefensivePlayer(snap, selected) && defenders.Add(selected),
                    "The pre-snap cycle must visit each defender once, including linemen, linebackers and backs.");
                controller.HandleUnhandledInputForCheck(KeyPress(Key.Tab));
            }

            Require(controller.ControlledDefenderForCheck == cycleStart, "The defender cycle must wrap.");

            int visitingTimeouts = snap.Score.AwayTimeouts;
            for (int remaining = snap.Score.HomeTimeouts; remaining > 0; remaining--)
            {
                bool hasTimeoutControl = controller.Match.Snapshot.Phase == ExhibitionPhase.PreSnap
                    ? caller.HasPreSnapTimeoutForCheck
                    : caller.IsTimeoutControlVisibleForCheck;
                Require(hasTimeoutControl, "The defense must offer its remaining timeouts.");
                caller.HandleInputForCheck(KeyPress(Key.T));
                ExhibitionCommit timeout = controller.AdvanceOneAuthoritativeTick();
                Require(timeout.After.Score.HomeTimeouts == remaining - 1 &&
                        timeout.After.Score.AwayTimeouts == visitingTimeouts,
                    "The timeout shortcut must spend the calling defense's timeout.");
            }

            Require(!caller.HasPreSnapTimeoutForCheck &&
                    !caller.IsTimeoutControlVisibleForCheck &&
                    !controller.TrySubmitGameCommand(TeamSide.Home, ExhibitionCommandKind.CallTimeout),
                "Both the control and the authority must refuse a timeout when the defense has none left.");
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

    internal static void AdvanceToFirstScrimmagePlaySelection(ExhibitionController controller,
        CoinTossChoice choice = CoinTossChoice.Receive)
    {
        StepUntil(controller, static s => s.Phase == ExhibitionPhase.CoinToss, 20, "CoinToss");
        Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
            tossCall: CoinTossCall.Heads, tossChoice: choice), "ChooseCoinToss must succeed.");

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

    private static void VerifyOffenseFlipAndTimeout(Node3D host, TeamCatalog catalog)
    {
        var config = new ExhibitionConfig(
            HomeTeamId: catalog.Teams[1].Id,
            AwayTeamId: catalog.Teams[0].Id,
            HomeControl: ControlMode.Human,
            AwayControl: ControlMode.Human,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 2026,
            QuarterLengthSeconds: 120,
            OvertimeEnabled: false);

        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            AdvanceToHumanOffensePreSnap(controller);
            ExhibitionPlayCallerUi caller = controller.PlayCaller;
            ExhibitionSnapshot snap = controller.Match.Snapshot;
            Require(snap.Phase == ExhibitionPhase.PreSnap && !snap.DownDistance.IsKickoff &&
                    snap.SelectedOffensePlayId == "shotgun-slants",
                "Flip check must reach a human-offense PreSnap on shotgun-slants.");
            Require(controller.IsHumanOffenseForCheck, "Flip check must have human offense control.");
            Require(caller.IsPreSnapBarVisible, "PreSnap must show the caller bar.");
            Require(caller.HasFlipControlForCheck, "PreSnap must expose an enabled flip control.");
            Require(caller.FlipControlTextForCheck == "FLIP (R/R3)",
                $"Flip control must advertise R/R3, got '{caller.FlipControlTextForCheck}'.");
            Require(PlayFlipControls.IsFlipInput(KeyPress(Key.R)) &&
                    PlayFlipControls.IsFlipInput(JoyPress(JoyButton.RightStick)) &&
                    !PlayFlipControls.IsFlipInput(KeyPress(Key.C)),
                "The flip shortcut must recognize R and R3 only.");
            Require(caller.IsPreSnapTimeoutControlVisibleForCheck,
                "Timeout control must be visible before the snap with timeouts remaining.");
            Require(ExhibitionTimeouts.IsAvailable(snap, snap.Possession),
                "Caller timeout visibility must match authoritative timeout availability.");

            PlayDefinition authored = controller.Match.OffensePlaybook["shotgun-slants"];
            PlayDefinition expected = PlayFlip.Apply(authored);
            int flipRequests = 0;
            Action flipSpy = () => flipRequests++;
            caller.FlipRequested += flipSpy;
            try
            {
                Require(caller.ActivateFlipControlForCheck(), "Flip control must activate before the snap.");
                Require(flipRequests == 1, $"Flip control must request exactly one flip, got {flipRequests}.");
                controller.AdvanceOneAuthoritativeTick();
                snap = controller.Match.Snapshot;
                Require(snap.Phase == ExhibitionPhase.PreSnap && snap.OffenseFlip is not null,
                    "Accepted flip must publish the committed mirrored definition before the snap.");
                Require(snap.SelectedOffensePlayId == "shotgun-slants",
                    "A flip must not change the selected play id.");
                Require(snap.OffenseFlip!.CommittedPlay.Slots.Select(static s => (s.Slot, s.AlignmentMeters))
                        .SequenceEqual(expected.Slots.Select(static s => (s.Slot, s.AlignmentMeters))),
                    "Published flip slots must equal the deterministic mirror.");
                Require(caller.FlipControlTextForCheck == "FLIPPED" && !caller.HasFlipControlForCheck,
                    "After one flip the control must be disabled and read FLIPPED.");
                // Review regression: after the flip rebuild SNAP ran past the bar's right edge (and off-screen).
                Require(caller.PreSnapContentWidthForCheck <= caller.PreSnapPanelWidthForCheck + 0.5f,
                    $"Pre-snap content ({caller.PreSnapContentWidthForCheck:F0}) must fit the bar " +
                    $"({caller.PreSnapPanelWidthForCheck:F0}) after a flip.");
                Require(caller.PreSnapPanelWidthForCheck <= ExhibitionPlayCallerUi.PreSnapPanelDesignWidthForCheck + 0.5f,
                    $"With four audibles the pre-snap bar must stay within its design width, beside the identity card " +
                    $"(width {caller.PreSnapPanelWidthForCheck:F0}).");
                Require(caller.PreSnapTitleForCheck.Contains("FLIPPED", StringComparison.Ordinal),
                    $"PreSnap title must announce the flip, got '{caller.PreSnapTitleForCheck}'.");

                PlayOptions options = controller.ActivePlayOptionsForCheck ??
                    throw new InvalidOperationException("Active play options must be bound after the flip.");
                Require(options.Offense.Slots.Select(static s => (s.Slot, s.AlignmentMeters))
                        .SequenceEqual(expected.Slots.Select(static s => (s.Slot, s.AlignmentMeters))),
                    "Caller/play-view options must use the committed flipped definition.");
                IReadOnlyList<OffenseArtRow> art = PlayOffenseArt.Build(options, snap.ActivePlaySnapshot, null);
                Require(art.Count == expected.Slots.Count, "Play art must draw every committed slot.");
                foreach (OffenseArtRow row in art)
                {
                    PlaySlot slot = expected.Slots[row.Slot];
                    Require(MathF.Abs(row.AuthoredMeters.Y - snap.DownDistance.AttackSign * slot.AlignmentMeters.Y) < 0.01f,
                        $"Art slot {row.Slot} authored Y must match the flipped definition.");
                    Require(MathF.Abs(row.AuthoredMeters.X - (ExhibitionHuddleTransition.LineX(snap.DownDistance) +
                        snap.DownDistance.AttackSign * slot.AlignmentMeters.X)) < 0.01f,
                        $"Art slot {row.Slot} authored X must match the flipped definition.");
                }

                MatchSnapshot active = snap.ActivePlaySnapshot!;
                IntelligenceSnapshot projection = active.Intelligence!;
                PlayAssignment[] assignments = [.. expected.Assignments.OrderBy(static a => a.Slot)];
                for (int i = 0; i < assignments.Length; i++)
                {
                    Require(projection.Players[i].Kind == assignments[i].Kind &&
                            projection.Players[i].Route == assignments[i].Route &&
                            projection.Players[i].TargetSlot == assignments[i].TargetSlot,
                        $"Executed assignment {i} must match the mirrored committed play.");
                }

                caller.HandleInputForCheck(KeyPress(Key.R));
                controller.AdvanceOneAuthoritativeTick();
                Require(flipRequests == 1, "A second R/R3 press must not request another flip.");
                Require(controller.Match.Snapshot.OffenseFlip is not null,
                    "A rejected second flip must leave the committed flip in place.");
            }
            finally
            {
                caller.FlipRequested -= flipSpy;
            }

            var timeoutCaller = new ExhibitionPlayCallerUi();
            host.AddChild(timeoutCaller);
            try
            {
                timeoutCaller.ShowPlaySelection(
                    CreateSituationSnapshot(controller, quarter: 2, remainingSeconds: 300, down: 1, yardsToGain: 10f,
                        ownYards: 25f, homeScore: 0, awayScore: 0, possession: TeamSide.Home, homeTimeouts: 0),
                    TeamSide.Home, isOffense: true,
                    controller.HomeTeam, controller.Match.OffensePlaybook, controller.Match.DefensePlaybook,
                    showTryChoice: false);
                Require(!timeoutCaller.IsTimeoutControlVisibleForCheck,
                    "No-timeout state must hide the caller timeout control.");

                timeoutCaller.ShowPlaySelection(
                    CreateSituationSnapshot(controller, quarter: 4, remainingSeconds: 40, down: 4, yardsToGain: 8f,
                        ownYards: 62f, homeScore: 20, awayScore: 24, possession: TeamSide.Home),
                    TeamSide.Home, isOffense: true,
                    controller.HomeTeam, controller.Match.OffensePlaybook, controller.Match.DefensePlaybook,
                    showTryChoice: false, specialTeamsKicks: [KickKind.Punt, KickKind.FieldGoal]);
                Require(timeoutCaller.IsTimeoutControlVisibleForCheck,
                    "A fourth-down PlaySelection timeout must remain accessible to the caller.");

                timeoutCaller.ShowPlaySelection(
                    CreateSituationSnapshot(controller, quarter: 2, remainingSeconds: 300, down: 1, yardsToGain: 2f,
                        ownYards: 98f, homeScore: 14, awayScore: 14, possession: TeamSide.Home, isTry: true),
                    TeamSide.Home, isOffense: true,
                    controller.HomeTeam, controller.Match.OffensePlaybook, controller.Match.DefensePlaybook,
                    showTryChoice: true);
                Require(!timeoutCaller.IsTimeoutControlVisibleForCheck,
                    "A try must hide the caller timeout control.");
            }
            finally
            {
                host.RemoveChild(timeoutCaller);
                timeoutCaller.QueueFree();
            }
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    /// <summary>
    /// A timeout after the call drops it: the authority returns to PlaySelection, the caller reopens for a new
    /// play, and the unit standing in its formation walks back into the huddle instead of freezing on the line.
    /// </summary>
    private static void VerifyPreSnapTimeoutReopensCaller(Node3D host, TeamCatalog catalog)
    {
        var config = new ExhibitionConfig(catalog.Teams[1].Id, catalog.Teams[0].Id, ControlMode.Human,
            ControlMode.Human, RulesetCatalog.Pro2025, Seed: 2026, QuarterLengthSeconds: 120, OvertimeEnabled: false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            AdvanceToHumanOffensePreSnap(controller);
            ExhibitionSnapshot snap = controller.Match.Snapshot;
            Require(snap.Phase == ExhibitionPhase.PreSnap && controller.PlayCaller.IsPreSnapBarVisible &&
                    controller.PlayCaller.IsPreSnapTimeoutControlVisibleForCheck,
                "The pre-snap bar must offer a timeout after the call.");
            int before = snap.Possession == TeamSide.Home ? snap.Score.HomeTimeouts : snap.Score.AwayTimeouts;
            Require(controller.TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.CallTimeout),
                "A pre-snap timeout must be admitted.");
            ExhibitionSnapshot after = controller.AdvanceOneTickPresentingForCheck().After;
            int remaining = after.Possession == TeamSide.Home ? after.Score.HomeTimeouts : after.Score.AwayTimeouts;
            Require(after.Phase == ExhibitionPhase.PlaySelection && after.SelectedOffensePlayId is null &&
                    after.SelectedDefensePlayId is null && remaining == before - 1,
                $"A pre-snap timeout must return to play selection and charge one timeout (phase {after.Phase}, " +
                $"timeouts {before}->{remaining}).");
            controller.PlayCaller.SettleFadesForCheck();
            Require(controller.PlayCaller.IsPlayCallerVisible && !controller.PlayCaller.IsPreSnapBarVisible,
                "After the timeout the play caller must reopen so the play can be changed.");
            Require(controller.IsHuddleGatherForCheck,
                "After the timeout the unit must walk back to the huddle instead of standing frozen in formation.");
            Require(controller.TrySubmitGameCommand(after.Possession, ExhibitionCommandKind.SelectOffensePlay,
                playId: "shotgun-slants"), "A new offensive call must be admitted after the timeout.");
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    /// <summary>
    /// Human-vs-human review regression: the defense caller shows the defense's timeout count, so its control and
    /// T shortcut must charge the defense, never the possession team.
    /// </summary>
    private static void VerifyHumanVersusHumanDefenseTimeout(Node3D host, TeamCatalog catalog)
    {
        var config = new ExhibitionConfig(catalog.Teams[1].Id, catalog.Teams[0].Id, ControlMode.Human,
            ControlMode.Human, RulesetCatalog.Pro2025, Seed: 2026, QuarterLengthSeconds: 120, OvertimeEnabled: false);
        var controller = new ExhibitionController(config, GameplayFeelConfig.Default);
        host.AddChild(controller);
        try
        {
            AdvanceToFirstScrimmagePlaySelection(controller);
            ExhibitionSnapshot snap = controller.Match.Snapshot;
            TeamSide offense = snap.Possession;
            TeamSide defense = offense == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
            Require(controller.TrySubmitGameCommand(offense, ExhibitionCommandKind.SelectOffensePlay,
                playId: "shotgun-slants"), "The human offense must select a play.");
            controller.AdvanceOneAuthoritativeTick();
            snap = controller.Match.Snapshot;
            Require(snap.Phase == ExhibitionPhase.PlaySelection && snap.SelectedDefensePlayId is null &&
                    controller.PlayCaller.IsPlayCallerVisible && controller.PlayCaller.IsTimeoutControlVisibleForCheck,
                "The human defense caller must be open with its timeout control.");
            Require(!controller.PlayCaller.CallerHintForCheck.Contains("Flip", StringComparison.Ordinal),
                $"The defense caller must not advertise the offense-only flip: '{controller.PlayCaller.CallerHintForCheck}'.");
            int offenseBefore = offense == TeamSide.Home ? snap.Score.HomeTimeouts : snap.Score.AwayTimeouts;
            int defenseBefore = defense == TeamSide.Home ? snap.Score.HomeTimeouts : snap.Score.AwayTimeouts;
            controller.PlayCaller.HandleInputForCheck(KeyPress(Key.T));
            ExhibitionSnapshot after = controller.AdvanceOneAuthoritativeTick().After;
            int offenseAfter = offense == TeamSide.Home ? after.Score.HomeTimeouts : after.Score.AwayTimeouts;
            int defenseAfter = defense == TeamSide.Home ? after.Score.HomeTimeouts : after.Score.AwayTimeouts;
            Require(defenseAfter == defenseBefore - 1 && offenseAfter == offenseBefore,
                $"The defense caller timeout must charge the defense (offense {offenseBefore}->{offenseAfter}, " +
                $"defense {defenseBefore}->{defenseAfter}).");
        }
        finally
        {
            host.RemoveChild(controller);
            controller.QueueFree();
        }
    }

    /// <summary>
    /// #37: in human-vs-human, a punt or field goal chosen by the offense must not hand the receiving team the
    /// scrimmage defense caller (with the offense's placeholder personnel). A field goal shows Block/Safe cards that
    /// submit a scrimmage call mapping to the same place-kick look; a punt queues a neutral call and leaves the
    /// return strip. A committed field goal never shows the punt-return strip.
    /// </summary>
    private static void VerifyHumanVersusHumanFourthDownReceivingCallers(Node3D host, TeamCatalog catalog)
    {
        foreach (KickKind kind in new[] { KickKind.FieldGoal, KickKind.Punt })
        {
            var config = new ExhibitionConfig(catalog.Teams[1].Id, catalog.Teams[0].Id, ControlMode.Human,
                ControlMode.Human, RulesetCatalog.Pro2025, Seed: 2027, QuarterLengthSeconds: 120, OvertimeEnabled: false);
            var forced = new DownDistanceState(4, 4, kind == KickKind.FieldGoal ? 75 : 30,
                kind == KickKind.FieldGoal ? 79 : 34, false, 0, false, false);
            var controller = new ExhibitionController(config, GameplayFeelConfig.Default,
                new FirstDriveForcedSeries(config.Ruleset, forced));
            host.AddChild(controller);
            try
            {
                AdvanceToFirstScrimmagePlaySelection(controller);
                // Present like the game does from the call onward, so the pre-kick view starts at the call.
                controller.EnablePresentationForCheck();
                ExhibitionSnapshot snap = controller.Match.Snapshot;
                Require(snap.DownDistance.Down == 4, $"Expected a forced fourth down, got {snap.DownDistance.Down}.");
                string key = kind == KickKind.FieldGoal ? "fourth-field-goal" : "fourth-punt";
                Require(controller.PlayCaller.FocusCardByKeyForCheck(key) &&
                        controller.PlayCaller.ActivateFocusedCardForCheck(), $"The {key} card must activate.");
                controller.AdvanceOneAuthoritativeTick();
                controller.PresentActivePlay(1.0 / 60.0);
                controller.AdvanceOneAuthoritativeTick();
                controller.PresentActivePlay(1.0 / 60.0);
                snap = controller.Match.Snapshot;
                (string blockCall, string safeCall) = controller.RepresentativePlaceKickDefenseCalls();
                Require(controller.Match.DefensePlaybook[blockCall].Assignments
                        .Count(static a => a.Kind == AssignmentKind.Rush) >= 5 &&
                    controller.Match.DefensePlaybook[safeCall].Assignments
                        .Count(static a => a.Kind == AssignmentKind.Rush) < 5,
                    "Representative place-kick calls must map to the block and safe looks by rusher count.");

                if (kind == KickKind.FieldGoal)
                {
                    Require(snap.Phase == ExhibitionPhase.PlaySelection && snap.SelectedDefensePlayId is null &&
                            controller.PlayCaller.IsPlayCallerVisible &&
                            controller.PlayCaller.CallerHeaderForCheck.EndsWith("FIELD GOAL DEFENSE", StringComparison.Ordinal),
                        $"The receiving team must get the field-goal defense caller (header " +
                        $"'{controller.PlayCaller.CallerHeaderForCheck}').");
                    controller.PlayCaller.SettleFadesForCheck();
                    Require(!controller.PlayCaller.IsReturnSelectionVisible,
                        "A committed field goal must not show the punt-return strip.");
                    Require(controller.PlayCaller.FocusCardByKeyForCheck("try-defense-block") &&
                            controller.PlayCaller.ActivateFocusedCardForCheck(), "The block card must activate.");
                    controller.AdvanceOneAuthoritativeTick();
                    Require(controller.Match.Snapshot.SelectedDefensePlayId == blockCall,
                        $"Field Goal Block must submit '{blockCall}', got '{controller.Match.Snapshot.SelectedDefensePlayId}'.");
                }
                else
                {
                    Require(snap.SelectedDefensePlayId == safeCall,
                        $"A punt must queue the neutral receiving call '{safeCall}', got '{snap.SelectedDefensePlayId}'.");
                    controller.PlayCaller.SettleFadesForCheck();
                    Require(!controller.PlayCaller.IsPlayCallerVisible ||
                            !controller.PlayCaller.CallerHeaderForCheck.Contains("DEFENSE", StringComparison.Ordinal),
                        "The punt-receiving team must not see the scrimmage defense caller.");
                    Require(controller.PlayCaller.IsReturnSelectionVisible,
                        "The punt-receiving team must keep the return strip.");
                }

                // With the kick called and the unit set, the aiming view must be the pre-kick shot: nothing else may
                // keep the screen (the play world's unposed camera once left it on the turf at midfield).
                for (int i = 0; i < 240 && controller.Match.Snapshot.Phase != ExhibitionPhase.PreSnap; i++)
                {
                    controller.AdvanceOneAuthoritativeTick();
                    controller.PresentActivePlay(1.0 / 60.0);
                }

                for (int frame = 0; frame < 20; frame++)
                {
                    controller.PresentActivePlay(1.0 / 60.0);
                }

                Camera3D? shown = controller.GetViewport().GetCamera3D();
                Require(controller.Match.Snapshot.Phase == ExhibitionPhase.PreSnap &&
                        controller.KickPresentationForCheck is { Showing: true } preview &&
                        shown == preview.CameraForCheck && shown.GlobalPosition.Y > 1.5f,
                    $"The {kind} aiming view must be the pre-kick shot (camera {shown?.Name} at {shown?.GlobalPosition}).");
            }
            finally
            {
                host.RemoveChild(controller);
                controller.QueueFree();
            }
        }
    }

    /// <summary>Ruleset progression, except the first drive after the opening kickoff starts at the forced down.</summary>
    private sealed class FirstDriveForcedSeries(RulesetDefinition rules, DownDistanceState forced) : IGameProgression
    {
        private readonly ExhibitionGameProgression _baseline = new(rules, ExhibitionMatch.TickRateHz);
        private int _calls;

        public GameClockState TickClock(GameClockState clock) => _baseline.TickClock(clock);

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign)
        {
            DownDistanceState series = _baseline.StartSeries(yardsFromOwnGoal, attackSign);
            return ++_calls == 3 ? forced with { AttackSign = attackSign } : series;
        }

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _baseline.NextDown(previous, ruling);
    }

    private static void AdvanceToHumanOffensePreSnap(ExhibitionController controller)
    {
        StepUntil(controller, static s => s.Phase == ExhibitionPhase.CoinToss, 20, "CoinToss");
        Require(controller.TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
            tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive), "ChooseCoinToss must succeed.");

        for (int i = 0; i < 3000; i++)
        {
            ExhibitionSnapshot snap = controller.Match.Snapshot;
            if (snap.Phase == ExhibitionPhase.PreSnap && !snap.DownDistance.IsKickoff &&
                snap.SelectedOffensePlayId is not null && snap.SelectedDefensePlayId is not null)
            {
                return;
            }

            if (snap.Phase == ExhibitionPhase.PenaltyEnforcement && !snap.PendingPenalties.IsDefaultOrEmpty)
            {
                TeamSide deciding = snap.PendingPenalties[0].OffendingTeam == TeamSide.Home
                    ? TeamSide.Away : TeamSide.Home;
                controller.TrySubmitGameCommand(deciding, ExhibitionCommandKind.AcceptPenalty);
            }
            else if (snap.DownDistance.IsKickoff &&
                     snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap)
            {
                TeamSide kicking = snap.KickingTeam ?? snap.Possession;
                controller.TrySubmitGameCommand(kicking, ExhibitionCommandKind.KickIntent,
                    kick: ExhibitionKickMeter.BuildIntent(KickKind.Kickoff, 0.94f, 0f, 0f));
            }
            else if (!snap.DownDistance.IsKickoff && snap.Phase == ExhibitionPhase.PlaySelection)
            {
                if (snap.SelectedOffensePlayId is null)
                {
                    controller.TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.SelectOffensePlay,
                        playId: "shotgun-slants");
                }
                else if (snap.SelectedDefensePlayId is null)
                {
                    controller.TrySubmitGameCommand(snap.Possession == TeamSide.Home ? TeamSide.Away : TeamSide.Home,
                        ExhibitionCommandKind.SelectDefensePlay, playId: "cover2");
                }
            }

            controller.AdvanceOneAuthoritativeTick();
        }

        throw new InvalidOperationException(
            $"Failed to reach a human-offense PreSnap (phase={controller.Match.Snapshot.Phase}, " +
            $"possession={controller.Match.Snapshot.Possession}).");
    }


    private static IReadOnlyList<PlayCallerCardItem> BuildSuggestions(
        PlayCallerCatalog catalog,
        ExhibitionSnapshot snapshot,
        TeamSide callingTeam,
        TeamDefinition team,
        bool isOffense,
        IReadOnlyDictionary<string, PlayDefinition> playbook) =>
        catalog.BuildCards(snapshot, callingTeam, team, isOffense, PlayCallerCategory.Suggestions, null, playbook);

    private static void RequireAllLegal(
        ExhibitionSnapshot snapshot, IReadOnlyList<PlayCallerCardItem> cards, string label)
    {
        foreach (PlayCallerCardItem card in cards)
        {
            Require(PlayCallerCatalog.IsSuggestionLegal(snapshot, card),
                $"{label} suggestion '{card.Key}' must be legal for {snapshot.Phase} and down {snapshot.DownDistance.Down}.");
        }
    }

    internal static ExhibitionSnapshot CreateSituationSnapshot(
        ExhibitionController controller,
        int quarter,
        int remainingSeconds,
        int down,
        float yardsToGain,
        float ownYards,
        int homeScore,
        int awayScore,
        TeamSide possession,
        bool clockRunning = true,
        int homeTimeouts = 3,
        int awayTimeouts = 3,
        bool isTry = false)
    {
        ExhibitionConfig config = controller.Match.Snapshot.Config;
        int quarterTicks = config.Ruleset.QuarterLengthSeconds * ExhibitionMatch.TickRateHz;
        var clock = new GameClockState(
            quarter,
            false,
            0,
            remainingSeconds * ExhibitionMatch.TickRateHz,
            clockRunning,
            remainingSeconds <= config.Ruleset.TwoMinuteWarningSeconds,
            quarterTicks);
        var playClock = new PlayClockState(25 * ExhibitionMatch.TickRateHz, true, 40);
        float lineToGain = MathF.Min(100f, ownYards + yardsToGain);
        var downState = new DownDistanceState(
            down, yardsToGain, ownYards, lineToGain, lineToGain >= 100f, 1, isTry, false);
        var score = new ScoreState(
            homeScore, awayScore, [0, 0, 0, 0], [0, 0, 0, 0], homeTimeouts, awayTimeouts);
        return new ExhibitionSnapshot(
            new MatchId(9),
            new SimulationTick(900),
            ExhibitionPhase.PlaySelection,
            config,
            possession,
            null,
            score,
            clock,
            playClock,
            downState,
            null,
            null,
            null,
            [],
            null,
            12,
            3,
            null,
            false,
            "suggestion-check");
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

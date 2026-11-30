// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Simulation.Teams;
using Xunit;
using CoachFixture = OpenGridiron.Tests.Strategy.SituationalCoachTests.CoachFixture;

namespace OpenGridiron.Tests.Strategy;

/// <summary>
/// Adjustable difficulty, concept-aware play calling, roster matchups, in-game film and the quarterback's
/// post-snap safety read. Coach assertions sample hundreds of fixed seeds and compare distributions, never one call.
/// </summary>
public sealed class AiDifficultyAndConceptTests
{
    private const int Samples = 2000;

    [Fact]
    public void Difficulty_ProKeepsRatingsAndOtherLevelsMoveOnlySkillRatings()
    {
        var reference = new PlayerIntelligenceProfile(0.8f, 0.7f, 0.5f, 0.6f, 0.9f);
        Assert.Same(reference, AiDifficultyProfile.Pro.Apply(reference));

        PlayerIntelligenceProfile rookie = AiDifficultyProfile.Rookie.Apply(reference);
        PlayerIntelligenceProfile allPro = AiDifficultyProfile.AllPro.Apply(reference);
        PlayerIntelligenceProfile legend = AiDifficultyProfile.Legend.Apply(reference);
        Assert.True(rookie.Awareness < reference.Awareness && reference.Awareness < allPro.Awareness &&
            allPro.Awareness < legend.Awareness);
        Assert.True(rookie.ReactionSpeed < reference.ReactionSpeed && legend.ReactionSpeed > reference.ReactionSpeed);
        Assert.True(rookie.Vision < reference.Vision && legend.Vision > reference.Vision);
        Assert.True(rookie.RiskTolerance > reference.RiskTolerance && legend.RiskTolerance < reference.RiskTolerance);

        // A proportional shift keeps every player's rank on the roster and stays in bounds.
        PlayerIntelligenceProfile weaker = reference with { Awareness = 0.5f };
        Assert.True(AiDifficultyProfile.Legend.Apply(weaker).Awareness < legend.Awareness);
        Assert.True(AiDifficultyProfile.Rookie.Apply(weaker).Awareness < rookie.Awareness);
        AiDifficultyProfile.Legend.Apply(new PlayerIntelligenceProfile(1, 1, 1, 1, 1)).Validate();
        AiDifficultyProfile.Rookie.Apply(new PlayerIntelligenceProfile(0, 0, 0, 0, 0)).Validate();

        // Execution skills move with the level; the body never does.
        var physical = new PlayerPhysicalProperties(100, 7, 9, 5, 6, 8);
        var entry = new SlotAbilityOverride(3, physical, ContactAttributes.Reference, CatchAttributes.Reference,
            QuarterbackAttributes.Reference, reference);
        SlotAbilityOverride rookieEntry = AiDifficultyProfile.Rookie.Apply(entry);
        SlotAbilityOverride legendEntry = AiDifficultyProfile.Legend.Apply(entry);
        Assert.Equal(3, rookieEntry.Slot);
        Assert.Same(physical, rookieEntry.Physical);
        Assert.Same(physical, legendEntry.Physical);
        Assert.Equal(rookie, rookieEntry.Intelligence);

        ContactAttributes contact = ContactAttributes.Reference;
        Assert.True(rookieEntry.Contact!.TackleTechnique < contact.TackleTechnique &&
            legendEntry.Contact!.TackleTechnique > contact.TackleTechnique);
        Assert.True(rookieEntry.Contact.BlockTechnique < contact.BlockTechnique &&
            rookieEntry.Contact.ShedTechnique < contact.ShedTechnique);
        Assert.Equal(contact with
        {
            TackleTechnique = rookieEntry.Contact.TackleTechnique,
            BlockTechnique = rookieEntry.Contact.BlockTechnique,
            ShedTechnique = rookieEntry.Contact.ShedTechnique,
            Anticipation = rookieEntry.Contact.Anticipation,
            BallSecurity = rookieEntry.Contact.BallSecurity
        }, rookieEntry.Contact);
        Assert.True(rookieEntry.Catch!.Hands < CatchAttributes.Reference.Hands &&
            legendEntry.Catch!.Hands > CatchAttributes.Reference.Hands);
        Assert.Equal(CatchAttributes.Reference.ReachMeters, legendEntry.Catch.ReachMeters);
        Assert.True(rookieEntry.Quarterback!.Accuracy < QuarterbackAttributes.Reference.Accuracy &&
            legendEntry.Quarterback!.Accuracy > QuarterbackAttributes.Reference.Accuracy);
        Assert.Equal(QuarterbackAttributes.Reference.MaximumThrowMetersPerSecond,
            legendEntry.Quarterback.MaximumThrowMetersPerSecond);
        rookieEntry.Validate();
        legendEntry.Validate();

        // An attribute set left to role defaults stays that way, and the reference level changes nothing.
        Assert.Null(AiDifficultyProfile.Legend.Apply(new SlotAbilityOverride(14, Intelligence: reference)).Contact);
        Assert.Same(entry, AiDifficultyProfile.Pro.Apply(entry));
    }

    [Fact]
    public void Difficulty_AppliesOnlyWhileTheComputerControlsTheSide()
    {
        var config = new ExhibitionConfig("home-team", "away-team", ControlMode.Human, ControlMode.Ai,
            RulesetCatalog.Pro2025)
        {
            HomeDifficulty = AiDifficulty.Legend,
            AwayDifficulty = AiDifficulty.Rookie
        };

        Assert.Equal(AiDifficulty.Pro, AiDifficultyProfile.For(config, TeamSide.Home).Level);
        Assert.Equal(AiDifficulty.Rookie, AiDifficultyProfile.For(config, TeamSide.Away).Level);
        Assert.Equal(AiDifficulty.Legend,
            AiDifficultyProfile.For(config with { HomeControl = ControlMode.Ai }, TeamSide.Home).Level);
    }

    [Fact]
    public void Config_ReferenceDifficultyIsOmittedFromSerializationAndInvalidLevelsAreRejected()
    {
        var config = new ExhibitionConfig("home-team", "away-team", ControlMode.Ai, ControlMode.Ai,
            RulesetCatalog.Pro2025);
        config.Validate();
        Assert.DoesNotContain("Difficulty", JsonSerializer.Serialize(config), StringComparison.Ordinal);
        Assert.Equal(JsonSerializer.Serialize(config),
            JsonSerializer.Serialize(config with { HomeDifficulty = AiDifficulty.Pro, AwayDifficulty = AiDifficulty.Pro }));

        ExhibitionConfig harder = config with { HomeDifficulty = AiDifficulty.Rookie, AwayDifficulty = AiDifficulty.Legend };
        harder.Validate();
        string json = JsonSerializer.Serialize(harder);
        Assert.Contains("\"HomeDifficulty\":-1", json, StringComparison.Ordinal);
        Assert.Contains("\"AwayDifficulty\":2", json, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => (config with { AwayDifficulty = (AiDifficulty)7 }).Validate());
    }

    [Theory]
    [InlineData("shotgun-mesh", "ManBeater", OffenseFamily.DeepPass)]
    [InlineData("shotgun-drive", "ManBeater, MiddleOfField", OffenseFamily.DeepPass)]
    [InlineData("shotgun-smash", "ZoneBeater, MiddleOfField", OffenseFamily.QuickPass)]
    [InlineData("shotgun-dagger", "MiddleOfField", OffenseFamily.DeepPass)]
    [InlineData("shotgun-verticals", "Deep, SingleHighBeater", OffenseFamily.DeepPass)]
    [InlineData("pistol-flood", "ZoneBeater, SingleHighBeater", OffenseFamily.Dropback)]
    [InlineData("shotgun-bunch-spot", "ManBeater, ZoneBeater", OffenseFamily.QuickPass)]
    [InlineData("shotgun-slants", "QuickGame", OffenseFamily.QuickPass)]
    [InlineData("shotgun-rb-screen", "Screen", OffenseFamily.Constraint)]
    [InlineData("strong-i-play-action-post", "PlayAction", OffenseFamily.PlayAction)]
    [InlineData("pistol-offset-boot-corner", "PlayAction", OffenseFamily.PlayAction)]
    [InlineData("shotgun-pa-glance", "PlayAction", OffenseFamily.PlayAction)]
    [InlineData("pistol-pa-crossers", "PlayAction", OffenseFamily.PlayAction)]
    [InlineData("i-form-pa-shot", "PlayAction", OffenseFamily.PlayAction)]
    [InlineData("singleback-pa-boot", "PlayAction", OffenseFamily.PlayAction)]
    [InlineData("singleback-pa-sail", "PlayAction", OffenseFamily.PlayAction)]
    [InlineData("pistol-rpo-glance", "RunPassOption", OffenseFamily.Constraint)]
    [InlineData("shotgun-jet-sweep", "Misdirection, PerimeterRun", OffenseFamily.Constraint)]
    [InlineData("singleback-end-around", "Misdirection, PerimeterRun", OffenseFamily.Constraint)]
    [InlineData("pistol-power", "GapRun", OffenseFamily.InsideRun)]
    [InlineData("singleback-duo", "InsideRun", OffenseFamily.InsideRun)]
    [InlineData("shotgun-trips-wide-zone", "PerimeterRun", OffenseFamily.PerimeterRun)]
    [InlineData("shotgun-qb-draw", "InsideRun, QuarterbackRun", OffenseFamily.InsideRun)]
    internal void OffensiveCalls_ClassifyByWhatTheyAreBuiltToBeat(string id, string concepts, OffenseFamily family)
    {
        (OffenseConcepts actual, OffenseFamily actualFamily) = CallConcepts.ClassifyOffense(Playbook.Offense[id]);
        OffenseConcepts expected = Enum.Parse<OffenseConcepts>(concepts);
        Assert.True((actual & expected) == expected, $"{id}: expected {expected}, classified {actual}.");
        Assert.Equal(family, actualFamily);
    }

    [Theory]
    [InlineData("nickel-double-mug-cover0", ShellLook.Zero, true, true, false)]
    [InlineData("cover1", ShellLook.SingleHigh, true, false, false)]
    [InlineData("dime-two-man", ShellLook.TwoHigh, true, false, false)]
    [InlineData("cover2", ShellLook.TwoHigh, false, false, false)]
    [InlineData("cover3", ShellLook.SingleHigh, false, false, false)]
    [InlineData("nickel-three-high-quarters", ShellLook.TwoHigh, false, false, false)]
    [InlineData("nickel-safety-sim-three", ShellLook.SingleHigh, false, false, true)]
    [InlineData("nickel-double-mug-sim-two", ShellLook.TwoHigh, false, false, true)]
    [InlineData("nickel-slot-fire-three", ShellLook.SingleHigh, false, true, false)]
    [InlineData("cover4-prevent", ShellLook.Prevent, false, false, false)]
    internal void DefensiveCalls_ClassifyByShellCoverageAndPressure(
        string id, ShellLook shell, bool man, bool blitz, bool sim)
    {
        CoverageLook look = CallConcepts.ClassifyDefense(Playbook.Defense[id]);
        Assert.Equal(shell, look.Shell);
        Assert.Equal(man, look.Man);
        Assert.Equal(blitz, look.Blitz);
        Assert.Equal(sim, look.SimPressure);
        Assert.True(CallConcepts.ClassifyDefense(Playbook.Defense["goal-line-bear"]).HeavyBox);
    }

    [Fact]
    public void EveryScrimmageCall_HasAConcept()
    {
        foreach (PlayDefinition play in Playbook.Offense.Values)
        {
            if (play.Id is "qb-kneel" or "qb-spike")
            {
                continue;
            }

            (OffenseConcepts concepts, _) = CallConcepts.ClassifyOffense(play);
            Assert.True(concepts != OffenseConcepts.None, $"{play.Id} has no concept.");
        }

        foreach (PlayDefinition play in Playbook.Defense.Values)
        {
            _ = CallConcepts.ClassifyDefense(play);
        }
    }

    [Fact]
    public void ConceptFit_RewardsTheAnswerToTheLook()
    {
        var manPressure = new CoverageExpectation(Man: 0.8f, TwoHigh: 0.2f, Zero: 0.25f, Blitz: 0.55f,
            SimPressure: 0.05f, HeavyBox: 0.05f, Prevent: 0f);
        var twoHighZone = new CoverageExpectation(Man: 0.1f, TwoHigh: 0.8f, Zero: 0f, Blitz: 0.1f,
            SimPressure: 0.1f, HeavyBox: 0f, Prevent: 0.05f);
        var singleHighZone = new CoverageExpectation(Man: 0.1f, TwoHigh: 0.1f, Zero: 0f, Blitz: 0.15f,
            SimPressure: 0.1f, HeavyBox: 0.2f, Prevent: 0f);

        Assert.True(CallConcepts.OffenseFit(OffenseConcepts.ZoneBeater, twoHighZone, 0.5f) >
            CallConcepts.OffenseFit(OffenseConcepts.ZoneBeater, manPressure, 0.5f));
        Assert.True(CallConcepts.OffenseFit(OffenseConcepts.SingleHighBeater, singleHighZone, 0.5f) >
            CallConcepts.OffenseFit(OffenseConcepts.SingleHighBeater, twoHighZone, 0.5f));
        Assert.True(CallConcepts.OffenseFit(OffenseConcepts.Deep, singleHighZone, 0.5f) >
            CallConcepts.OffenseFit(OffenseConcepts.Deep, twoHighZone, 0.5f));
        Assert.True(CallConcepts.OffenseFit(OffenseConcepts.QuickGame, twoHighZone, 0.5f) >
            CallConcepts.OffenseFit(OffenseConcepts.QuickGame, singleHighZone, 0.5f));
        Assert.True(CallConcepts.OffenseFit(OffenseConcepts.Screen, manPressure, 0.5f) > 1f);
        Assert.True(CallConcepts.OffenseFit(OffenseConcepts.InsideRun, manPressure, 0.5f) >
            CallConcepts.OffenseFit(OffenseConcepts.InsideRun, twoHighZone, 0.5f));
        Assert.True(CallConcepts.OffenseFit(OffenseConcepts.PlayAction, singleHighZone, 0.9f) >
            CallConcepts.OffenseFit(OffenseConcepts.PlayAction, singleHighZone, 0.1f));

        // Classified, but carrying no prior: the current engine does not reward these, so only film can.
        Assert.Equal(1f, CallConcepts.OffenseFit(OffenseConcepts.ManBeater, manPressure, 0.5f));
        Assert.Equal(1f, CallConcepts.OffenseFit(OffenseConcepts.MiddleOfField, twoHighZone, 0.5f));
    }

    [Fact]
    public void DefenseFit_PlaysTheLookThatAnswersTheOffense()
    {
        var passing = new OffenseExpectation(Pass: 0.8f, Deep: 0.35f, Quick: 0.3f, PlayAction: 0.08f,
            Perimeter: 0.05f, Constraint: 0.08f, RunSuccess: 0.45f, PassSuccess: 0.45f, DeepSuccess: 0.35f,
            Confidence: 0f);
        OffenseExpectation running = passing with
        {
            Pass = 0.3f,
            Deep = 0.08f,
            Quick = 0.12f,
            Perimeter = 0.25f,
            Constraint = 0.15f
        };
        var man = new CoverageLook(ShellLook.SingleHigh, Man: true, Blitz: false, SimPressure: false, HeavyBox: false);
        var zero = new CoverageLook(ShellLook.Zero, Man: true, Blitz: true, SimPressure: false, HeavyBox: false);
        var twoHigh = new CoverageLook(ShellLook.TwoHigh, Man: false, Blitz: false, SimPressure: false, HeavyBox: false);
        var prevent = new CoverageLook(ShellLook.Prevent, Man: false, Blitz: false, SimPressure: false, HeavyBox: false);

        Assert.True(CallConcepts.DefenseFit(man, passing, 0f, finalSnaps: false) >
            CallConcepts.DefenseFit(man, running, 0f, finalSnaps: false));
        Assert.True(CallConcepts.DefenseFit(zero, running, 0f, finalSnaps: false) < 1f);
        Assert.True(CallConcepts.DefenseFit(twoHigh, passing with { Deep = 0.5f }, 0f, finalSnaps: false) >
            CallConcepts.DefenseFit(twoHigh, passing with { Deep = 0.1f, Quick = 0.6f }, 0f, finalSnaps: false));

        // Prevent gives up the sticks; it is worth its cost only on the last snaps of a half with a lead.
        Assert.True(CallConcepts.DefenseFit(prevent, passing, 0f, finalSnaps: false) < 0.6f);
        Assert.Equal(1f, CallConcepts.DefenseFit(prevent, passing, 0f, finalSnaps: true));
    }

    [Fact]
    public void Offense_AttacksTheCoverageTheDefenseHasShownOnFilm()
    {
        // Zone film on both sides, so only the safety shell differs.
        string[] singleHigh = ["cover3", "base-34-tite-cover-three"];
        string[] twoHigh = ["cover2", "dime-quarters"];
        double deepVsSingle = OffenseShareAfterFilm(singleHigh, AiDifficulty.Pro, Deep);
        double deepVsTwo = OffenseShareAfterFilm(twoHigh, AiDifficulty.Pro, Deep);
        Assert.True(deepVsSingle > deepVsTwo + 0.03,
            $"Deep shots against single-high film ({deepVsSingle:P1}) should exceed those against two-high ({deepVsTwo:P1}).");

        double quickVsTwo = OffenseShareAfterFilm(twoHigh, AiDifficulty.Pro, Quick);
        double quickVsSingle = OffenseShareAfterFilm(singleHigh, AiDifficulty.Pro, Quick);
        Assert.True(quickVsTwo > quickVsSingle + 0.02,
            $"Quick game against two-high film ({quickVsTwo:P1}) should exceed single-high ({quickVsSingle:P1}).");

        // A harder coach reads the film more decisively than a rookie.
        double legendShift = OffenseShareAfterFilm(singleHigh, AiDifficulty.Legend, Deep) -
            OffenseShareAfterFilm(twoHigh, AiDifficulty.Legend, Deep);
        double rookieShift = OffenseShareAfterFilm(singleHigh, AiDifficulty.Rookie, Deep) -
            OffenseShareAfterFilm(twoHigh, AiDifficulty.Rookie, Deep);
        Assert.True(legendShift > rookieShift + 0.02,
            $"Legend's response to the shell ({legendShift:P1}) should exceed a rookie's ({rookieShift:P1}).");
    }

    [Fact]
    public void Offense_GoesBackToWhatIsWorking()
    {
        double runsWorking = RunShareAfterFilm(runYards: 8f, passYards: 0f);
        double passesWorking = RunShareAfterFilm(runYards: 0f, passYards: 14f);
        Assert.True(runsWorking > passesWorking + 0.06,
            $"Run calls after successful runs ({runsWorking:P1}) should exceed those after successful passes ({passesWorking:P1}).");
    }

    [Fact]
    public void Defense_AnswersDeepShotsThatAreWorking()
    {
        CoachFixture runFilm = SituationalCoachTests.CoachFixture.Create("cascadia-timber", "harbor-sentinels");
        CoachFixture deepFilm = SituationalCoachTests.CoachFixture.Create("cascadia-timber", "harbor-sentinels");
        for (int play = 1; play <= 12; play++)
        {
            runFilm.Coach.ObserveCommit(runFilm.CreateCommittedPlay(play, TeamSide.Away,
                play % 2 == 0 ? "shotgun-inside-zone" : "singleback-duo", "cover2", 1, 35f,
                PlayOutcomeKind.Run, 7f, completion: false));
            deepFilm.Coach.ObserveCommit(deepFilm.CreateCommittedPlay(play, TeamSide.Away,
                play % 2 == 0 ? "shotgun-verticals" : "singleback-post-corner", "cover2", 1, 35f,
                PlayOutcomeKind.CompletedPass, 24f, completion: true));
        }

        static bool TwoHigh(CoverageLook look) => look.Shell is ShellLook.TwoHigh;
        double deepTwoHigh = DefenseShare(deepFilm, TwoHigh, AiDifficulty.Pro);
        double runTwoHigh = DefenseShare(runFilm, TwoHigh, AiDifficulty.Pro);
        Assert.True(deepTwoHigh > runTwoHigh + 0.1,
            $"Two-high shells against deep shots that work ({deepTwoHigh:P1}) should exceed those against the run ({runTwoHigh:P1}).");

        // A harder coordinator answers the shots more decisively.
        double legendGap = DefenseShare(deepFilm, TwoHigh, AiDifficulty.Legend) -
            DefenseShare(runFilm, TwoHigh, AiDifficulty.Legend);
        double rookieGap = DefenseShare(deepFilm, TwoHigh, AiDifficulty.Rookie) -
            DefenseShare(runFilm, TwoHigh, AiDifficulty.Rookie);
        Assert.True(legendGap > rookieGap + 0.03,
            $"Legend's two-high answer to deep shots ({legendGap:P1}) should exceed a rookie's ({rookieGap:P1}).");
    }

    [Fact]
    public void Defense_MovesOffACoverageThatIsBeingBeaten()
    {
        CoachFixture beaten = SituationalCoachTests.CoachFixture.Create("cascadia-timber", "harbor-sentinels");
        CoachFixture holding = SituationalCoachTests.CoachFixture.Create("cascadia-timber", "harbor-sentinels");
        for (int play = 1; play <= 12; play++)
        {
            // Cover 3 snaps are beaten and Cover 1 snaps hold in one game; the reverse in the other.
            bool cover3 = play % 2 == 0;
            Observe(beaten, play, cover3, offenseSucceeds: cover3);
            Observe(holding, play, cover3, offenseSucceeds: !cover3);
        }

        static bool SingleHighZone(CoverageLook look) => CallConcepts.FamilyOf(look) == CoverageFamily.SingleHighZone;
        double proBeaten = DefenseShare(beaten, SingleHighZone, AiDifficulty.Pro);
        double proHolding = DefenseShare(holding, SingleHighZone, AiDifficulty.Pro);
        Assert.True(proBeaten < proHolding - 0.03,
            $"Cover 3 calls while it is being beaten ({proBeaten:P1}) should trail those while it holds ({proHolding:P1}).");

        double legendMove = DefenseShare(holding, SingleHighZone, AiDifficulty.Legend) -
            DefenseShare(beaten, SingleHighZone, AiDifficulty.Legend);
        double rookieMove = DefenseShare(holding, SingleHighZone, AiDifficulty.Rookie) -
            DefenseShare(beaten, SingleHighZone, AiDifficulty.Rookie);
        Assert.True(legendMove > rookieMove + 0.02,
            $"Legend's adjustment ({legendMove:P1}) should exceed a rookie's ({rookieMove:P1}).");

        static void Observe(CoachFixture fixture, int play, bool cover3, bool offenseSucceeds) =>
            fixture.Coach.ObserveCommit(fixture.CreateCommittedPlay(play, TeamSide.Away, "shotgun-slants",
                cover3 ? "cover3" : "cover1", 1, 35f,
                offenseSucceeds ? PlayOutcomeKind.CompletedPass : PlayOutcomeKind.IncompletePass,
                offenseSucceeds ? 12f : 0f, completion: offenseSucceeds));
    }

    [Fact]
    public void Defense_SavesPreventForTheFinalSnapsWithALead()
    {
        CoachFixture fixture = SituationalCoachTests.CoachFixture.Create("cascadia-timber", "harbor-sentinels");
        static bool Prevent(CoverageLook look) => look.Shell == ShellLook.Prevent;

        // Third and long in the middle of a game: prevent concedes the sticks, so a sharper coach plays coverage.
        ExhibitionSnapshot thirdAndLong = fixture.CreateSnapshot(quarter: 2, remainingSeconds: 500, down: 3,
            yardsToGain: 15f, ownYards: 40f, homeScore: 7, awayScore: 7, possession: TeamSide.Away);
        double legendThird = DefenseShare(fixture, Prevent, AiDifficulty.Legend, thirdAndLong);
        double rookieThird = DefenseShare(fixture, Prevent, AiDifficulty.Rookie, thirdAndLong);
        Assert.True(legendThird < rookieThird - 0.08,
            $"Legend prevent on third and long ({legendThird:P1}) should trail a rookie's ({rookieThird:P1}).");

        // Protecting a late lead on the last snaps, prevent is the right call at every level.
        ExhibitionSnapshot finalSnaps = fixture.CreateSnapshot(quarter: 4, remainingSeconds: 20, down: 1,
            yardsToGain: 10f, ownYards: 40f, homeScore: 24, awayScore: 20, possession: TeamSide.Away);
        double legendFinal = DefenseShare(fixture, Prevent, AiDifficulty.Legend, finalSnaps);
        Assert.True(legendFinal > 0.3, $"Legend prevent on the final snaps with a lead was only {legendFinal:P1}.");
    }

    [Fact]
    public void TeamStrength_ReadsTheRosters()
    {
        CoachFixture fixture = SituationalCoachTests.CoachFixture.Create("sunbelt-zephyrs", "ironworks-forge");
        TeamStrengthProfile zephyrs = fixture.Coach.StrengthOf(TeamSide.Home);
        TeamStrengthProfile forge = fixture.Coach.StrengthOf(TeamSide.Away);

        // The Zephyrs' arm and receiver speed make them the deep threat; the Forge line is the stronger unit.
        Assert.True(zephyrs.DeepThreat > forge.DeepThreat + 1f);
        Assert.True(forge.PassProtection > zephyrs.PassProtection + 1f);
        Assert.True(zephyrs.OffenseAgainst(forge).Deep > forge.OffenseAgainst(zephyrs).Deep);
        Assert.Equal(zephyrs, TeamStrengthProfile.FromTeam(fixture.HomeTeam));
    }

    [Fact]
    public void Offense_TakesDeepShotsAgainstASlowSecondary()
    {
        CoachFixture baseline = SituationalCoachTests.CoachFixture.Create("sunbelt-zephyrs", "harbor-sentinels");
        double slow = DeepShare(baseline, WithSecondarySpeed(baseline.AwayTeam, -0.6f));
        double fast = DeepShare(baseline, WithSecondarySpeed(baseline.AwayTeam, +0.6f));
        Assert.True(slow > fast + 0.03,
            $"Deep shots against a slow secondary ({slow:P1}) should exceed those against a fast one ({fast:P1}).");
    }

    [Fact]
    public void Difficulty_HarderCoachesCommitToTheirBestCallsAndRookiesSpreadThem()
    {
        CoachFixture fixture = SituationalCoachTests.CoachFixture.Create("cascadia-timber", "harbor-sentinels");
        ExhibitionSnapshot snapshot = fixture.CreateSnapshot(quarter: 2, remainingSeconds: 540, down: 2,
            yardsToGain: 7f, ownYards: 45f, homeScore: 7, awayScore: 7, possession: TeamSide.Home);
        double rookie = CallEntropy(fixture, snapshot, AiDifficulty.Rookie);
        double pro = CallEntropy(fixture, snapshot, AiDifficulty.Pro);
        double legend = CallEntropy(fixture, snapshot, AiDifficulty.Legend);
        Assert.True(rookie > pro && pro > legend, $"Entropy rookie={rookie:F3} pro={pro:F3} legend={legend:F3}.");

        // Calls stay sampled: even a legend is never one-dimensional.
        Assert.True(legend > 2.0, $"Legend entropy {legend:F3} bits is too predictable.");
    }

    [Fact]
    public void Coach_IsDeterministicForTheSameSeedAndDifficulty()
    {
        CoachFixture fixture = SituationalCoachTests.CoachFixture.Create("cascadia-timber", "harbor-sentinels");
        ExhibitionSnapshot snapshot = WithDifficulty(fixture.CreateSnapshot(quarter: 3, remainingSeconds: 400, down: 3,
            yardsToGain: 6f, ownYards: 52f, homeScore: 10, awayScore: 14, possession: TeamSide.Home),
            AiDifficulty.Legend);
        for (ulong seed = 1; seed <= 40; seed++)
        {
            Assert.Equal(
                fixture.Coach.SelectPlay(snapshot, TeamSide.Home, true, fixture.OffenseIds, seed),
                fixture.Coach.SelectPlay(snapshot, TeamSide.Home, true, fixture.OffenseIds, seed));
            Assert.Equal(
                fixture.Coach.SelectPlay(snapshot, TeamSide.Away, false, fixture.DefenseIds, seed),
                fixture.Coach.SelectPlay(snapshot, TeamSide.Away, false, fixture.DefenseIds, seed));
        }
    }

    [Fact]
    public void Quarterback_ReadsTheSafetiesAfterTheSnap()
    {
        Assert.Equal(OffenseCoordination.SafetyRead.Zero, ReadShell(new Vector2(6f, 0f), new Vector2(7f, 14f)));
        Assert.Equal(OffenseCoordination.SafetyRead.MiddleClosed, ReadShell(new Vector2(15f, 1f), new Vector2(7f, 14f)));
        Assert.Equal(OffenseCoordination.SafetyRead.MiddleOpen, ReadShell(new Vector2(14f, -9f), new Vector2(14f, 9f)));

        var insideSlot = new PlaySlot(3, PositionRole.Receiver, new Vector2(-1f, 6f), true);
        var outsideSlot = new PlaySlot(2, PositionRole.Receiver, new Vector2(0f, 16f), true);
        var post = new PlayAssignment(3, AssignmentKind.PassRoute, RouteKind.Post, DepthMeters: 14f);
        var go = new PlayAssignment(2, AssignmentKind.PassRoute, RouteKind.Streak, DepthMeters: 18f);
        var slant = new PlayAssignment(3, AssignmentKind.PassRoute, RouteKind.Slant, DepthMeters: 5f);

        Assert.True(OffenseCoordination.ShellReadBonus(OffenseCoordination.SafetyRead.MiddleOpen, post, insideSlot) >
            OffenseCoordination.ShellReadBonus(OffenseCoordination.SafetyRead.MiddleClosed, post, insideSlot));
        Assert.True(OffenseCoordination.ShellReadBonus(OffenseCoordination.SafetyRead.MiddleClosed, go, outsideSlot) >
            OffenseCoordination.ShellReadBonus(OffenseCoordination.SafetyRead.MiddleOpen, go, outsideSlot));
        Assert.True(OffenseCoordination.ShellReadBonus(OffenseCoordination.SafetyRead.Zero, slant, insideSlot) >= 0.3f);
    }

    [Fact]
    public void Exhibition_ReferenceDifficultyReplaysTheDefaultGameAndOtherLevelsChangeIt()
    {
        var config = new ExhibitionConfig("cascadia-timber", "harbor-sentinels", ControlMode.Ai, ControlMode.Ai,
            RulesetCatalog.Pro2025, Seed: 8_675, QuarterLengthSeconds: 120, OvertimeEnabled: false);
        (string defaultHash, int defaultPlays) = PlayToFinal(config);
        (string proHash, _) = PlayToFinal(config with { HomeDifficulty = AiDifficulty.Pro, AwayDifficulty = AiDifficulty.Pro });
        (string mixedHash, int mixedPlays) = PlayToFinal(
            config with { HomeDifficulty = AiDifficulty.Legend, AwayDifficulty = AiDifficulty.Rookie });
        (string mixedAgain, _) = PlayToFinal(
            config with { HomeDifficulty = AiDifficulty.Legend, AwayDifficulty = AiDifficulty.Rookie });

        Assert.Equal(defaultHash, proHash);
        Assert.NotEqual(defaultHash, mixedHash);
        Assert.Equal(mixedHash, mixedAgain);
        Assert.True(defaultPlays > 20 && mixedPlays > 20);
    }

    private static bool Deep(OffenseConcepts concepts) => (concepts & OffenseConcepts.Deep) != 0;

    private static bool Quick(OffenseConcepts concepts) => (concepts & OffenseConcepts.QuickGame) != 0;

    private static double OffenseShareAfterFilm(
        string[] defenses, AiDifficulty difficulty, Func<OffenseConcepts, bool> counts)
    {
        CoachFixture fixture = SituationalCoachTests.CoachFixture.Create("cascadia-timber", "harbor-sentinels");
        for (int play = 1; play <= 12; play++)
        {
            fixture.Coach.ObserveCommit(fixture.CreateCommittedPlay(play, TeamSide.Home, "shotgun-inside-zone",
                defenses[play % defenses.Length], 1, 35f, PlayOutcomeKind.Run, 4f, completion: false));
        }

        ExhibitionSnapshot snapshot = WithDifficulty(fixture.CreateSnapshot(quarter: 2, remainingSeconds: 500,
            down: 1, yardsToGain: 10f, ownYards: 40f, homeScore: 7, awayScore: 7, possession: TeamSide.Home), difficulty);
        int hits = 0;
        for (ulong seed = 1; seed <= Samples; seed++)
        {
            string call = fixture.Coach.SelectPlay(snapshot, TeamSide.Home, true, fixture.OffenseIds, seed);
            hits += counts(CallConcepts.ClassifyOffense(fixture.OffensePlaybook[call]).Concepts) ? 1 : 0;
        }

        return (double)hits / Samples;
    }

    private static double RunShareAfterFilm(float runYards, float passYards)
    {
        CoachFixture fixture = SituationalCoachTests.CoachFixture.Create("cascadia-timber", "harbor-sentinels");
        for (int play = 1; play <= 12; play++)
        {
            bool run = play % 2 == 0;
            fixture.Coach.ObserveCommit(fixture.CreateCommittedPlay(play, TeamSide.Home,
                run ? "shotgun-inside-zone" : "shotgun-levels", "cover3", 1, 35f,
                run ? PlayOutcomeKind.Run : passYards > 0f ? PlayOutcomeKind.CompletedPass : PlayOutcomeKind.IncompletePass,
                run ? runYards : passYards, completion: !run && passYards > 0f));
        }

        ExhibitionSnapshot snapshot = fixture.CreateSnapshot(quarter: 2, remainingSeconds: 500, down: 1,
            yardsToGain: 10f, ownYards: 40f, homeScore: 7, awayScore: 7, possession: TeamSide.Home);
        int runs = 0;
        for (ulong seed = 1; seed <= Samples; seed++)
        {
            string call = fixture.Coach.SelectPlay(snapshot, TeamSide.Home, true, fixture.OffenseIds, seed);
            runs += fixture.OffensePlaybook[call].Kind == PlayKind.Run ? 1 : 0;
        }

        return (double)runs / Samples;
    }

    private static double DefenseShare(
        CoachFixture fixture, Func<CoverageLook, bool> predicate, AiDifficulty difficulty,
        ExhibitionSnapshot? situation = null)
    {
        ExhibitionSnapshot snapshot = WithDifficulty(situation ?? fixture.CreateSnapshot(quarter: 2,
            remainingSeconds: 500, down: 1, yardsToGain: 10f, ownYards: 40f, homeScore: 7, awayScore: 7,
            possession: TeamSide.Away), difficulty);
        int hits = 0;
        for (ulong seed = 1; seed <= Samples; seed++)
        {
            string call = fixture.Coach.SelectPlay(snapshot, TeamSide.Home, false, fixture.DefenseIds, seed);
            hits += predicate(CallConcepts.ClassifyDefense(fixture.DefensePlaybook[call])) ? 1 : 0;
        }

        return (double)hits / Samples;
    }

    private static double DeepShare(CoachFixture baseline, TeamDefinition opponent)
    {
        var coach = new SituationalCoach(baseline.HomeTeam, opponent, baseline.OffensePlaybook.Values,
            baseline.DefensePlaybook.Values, new OpponentAdaptationTracker());
        ExhibitionSnapshot snapshot = baseline.CreateSnapshot(quarter: 2, remainingSeconds: 500, down: 2,
            yardsToGain: 8f, ownYards: 40f, homeScore: 7, awayScore: 7, possession: TeamSide.Home);
        int deep = 0;
        for (ulong seed = 1; seed <= Samples; seed++)
        {
            string call = coach.SelectPlay(snapshot, TeamSide.Home, true, baseline.OffenseIds, seed);
            deep += (CallConcepts.ClassifyOffense(baseline.OffensePlaybook[call]).Concepts & OffenseConcepts.Deep) != 0 ? 1 : 0;
        }

        return (double)deep / Samples;
    }

    private static TeamDefinition WithSecondarySpeed(TeamDefinition team, float delta) => team with
    {
        Roster = [.. team.Roster.Select(player => player.PrimaryRole is PositionRole.Cornerback or PositionRole.Safety
            ? player with
            {
                Physical = new PlayerPhysicalProperties(
                    player.Physical.MassKilograms,
                    player.Physical.MaxSpeedMetersPerSecond + delta,
                    player.Physical.MaxSprintSpeedMetersPerSecond + delta,
                    player.Physical.AccelerationMetersPerSecondSquared,
                    player.Physical.BrakingMetersPerSecondSquared,
                    player.Physical.TurnRateRadiansPerSecond,
                    player.Physical.HeightMeters,
                    player.Physical.GroundTraction)
            }
            : player)]
    };

    private static double CallEntropy(CoachFixture fixture, ExhibitionSnapshot snapshot, AiDifficulty difficulty)
    {
        ExhibitionSnapshot tuned = WithDifficulty(snapshot, difficulty);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        const int Draws = 1_200;
        for (ulong seed = 1; seed <= Draws; seed++)
        {
            string call = fixture.Coach.SelectPlay(tuned, TeamSide.Home, true, fixture.OffenseIds, seed);
            counts[call] = counts.GetValueOrDefault(call) + 1;
        }

        return -counts.Values.Sum(count => count / (double)Draws * Math.Log2(count / (double)Draws));
    }

    private static ExhibitionSnapshot WithDifficulty(ExhibitionSnapshot snapshot, AiDifficulty difficulty) =>
        snapshot with { Config = snapshot.Config with { HomeDifficulty = difficulty, AwayDifficulty = difficulty } };

    private static OffenseCoordination.SafetyRead ReadShell(params Vector2[] defenders)
    {
        var players = new List<PlayerSnapshot>
        {
            new(new EntityId(1), new PlayerId(1), new TeamId(1), new Vector3(-6f, 0f, 0f), Vector3.Zero, 0)
        };
        for (int i = 0; i < defenders.Length; i++)
        {
            players.Add(new PlayerSnapshot(new EntityId(12 + i), new PlayerId(12 + i), new TeamId(2),
                new Vector3(defenders[i], 0f), Vector3.Zero, 0));
        }

        var snapshot = new MatchSnapshot(new MatchId(1), new SimulationTick(90), players);
        return OffenseCoordination.ReadSafeties(snapshot, players[0]);
    }

    private static (string Hash, int Plays) PlayToFinal(ExhibitionConfig config)
    {
        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config);
        for (int tick = 0; tick < 120_000; tick++)
        {
            if (bundle.Match.AdvanceOneTick().After.Phase == ExhibitionPhase.Final)
            {
                return (bundle.Match.Snapshot.StateHash, bundle.Match.Snapshot.PlayNumber);
            }
        }

        throw new InvalidOperationException("The exhibition did not reach Final.");
    }

    private static class Playbook
    {
        private static readonly Lazy<(ImmutableDictionary<string, PlayDefinition>, ImmutableDictionary<string, PlayDefinition>)> Books =
            new(static () =>
            {
                (ImmutableArray<PlayDefinition> offense, ImmutableArray<PlayDefinition> defense) =
                    ExhibitionFactory.LoadScrimmagePlaybooks(
                        Path.Combine(ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays"));
                return (offense.ToImmutableDictionary(static play => play.Id),
                    defense.ToImmutableDictionary(static play => play.Id));
            });

        public static ImmutableDictionary<string, PlayDefinition> Offense => Books.Value.Item1;
        public static ImmutableDictionary<string, PlayDefinition> Defense => Books.Value.Item2;
    }
}

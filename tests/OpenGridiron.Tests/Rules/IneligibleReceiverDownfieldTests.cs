// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.IntelligenceScenarios;
using Xunit;

namespace OpenGridiron.Tests.Rules;

public sealed class IneligibleReceiverDownfieldTests
{
    private const float YardMeters = (float)FootballUnits.MetersPerYard;

    [Fact]
    public void RulesetCatalogExposesScrimmageDownfieldSettingsAndValidatesBounds()
    {
        RulesetDefinition pro = RulesetCatalog.Pro2025;
        Assert.Equal(1f, pro.IneligibleDownfieldLimitYards);
        Assert.False(pro.IneligibleDownfieldRequiresCrossingLineOfScrimmage);
        Assert.True(pro.IneligibleDownfieldAllowsContinuousBlock);
        Assert.True(pro.IneligibleDownfieldAllowsStopAfterSeparation);
        Assert.False(pro.IneligibleDownfieldExemptsSidelineThrowaway);
        Assert.Equal(5, pro.IneligibleDownfieldPenaltyYards);

        RulesetDefinition college = RulesetCatalog.CollegeScrimmage;
        Assert.Equal(3f, college.IneligibleDownfieldLimitYards);
        Assert.True(college.IneligibleDownfieldRequiresCrossingLineOfScrimmage);
        Assert.False(college.IneligibleDownfieldAllowsContinuousBlock);
        Assert.False(college.IneligibleDownfieldAllowsStopAfterSeparation);
        Assert.True(college.IneligibleDownfieldExemptsSidelineThrowaway);
        Assert.Equal(5, college.IneligibleDownfieldPenaltyYards);

        RulesetDefinition highSchool = RulesetCatalog.HighSchoolScrimmage;
        Assert.Equal(2f, highSchool.IneligibleDownfieldLimitYards);
        Assert.True(highSchool.IneligibleDownfieldRequiresCrossingLineOfScrimmage);
        Assert.False(highSchool.IneligibleDownfieldAllowsContinuousBlock);
        Assert.False(highSchool.IneligibleDownfieldAllowsStopAfterSeparation);
        Assert.False(highSchool.IneligibleDownfieldExemptsSidelineThrowaway);
        Assert.Equal(5, highSchool.IneligibleDownfieldPenaltyYards);

        Assert.Equal(pro, RulesetCatalog.Load(RulesetCatalog.Save(pro)));
        Assert.Equal(college, RulesetCatalog.Load(RulesetCatalog.Save(college)));
        Assert.Equal(highSchool, RulesetCatalog.Load(RulesetCatalog.Save(highSchool)));

        // Legacy ruleset JSON omitting the new additive properties keeps Pro 2025 defaults.
        RulesetDefinition legacy = RulesetCatalog.Load("{\"id\":\"legacy-v1\",\"schemaVersion\":1}"u8);
        Assert.Equal(1f, legacy.IneligibleDownfieldLimitYards);
        Assert.False(legacy.IneligibleDownfieldRequiresCrossingLineOfScrimmage);
        Assert.True(legacy.IneligibleDownfieldAllowsContinuousBlock);
        Assert.True(legacy.IneligibleDownfieldAllowsStopAfterSeparation);
        Assert.Equal(5, legacy.IneligibleDownfieldPenaltyYards);

        Assert.Throws<InvalidDataException>(() =>
            RulesetCatalog.Load("{\"id\":\"bad-neg\",\"ineligibleDownfieldLimitYards\":-0.5}"u8));
        Assert.Throws<InvalidDataException>(() =>
            RulesetCatalog.Load("{\"id\":\"bad-hi\",\"ineligibleDownfieldLimitYards\":10.5}"u8));
        Assert.Throws<InvalidDataException>(() =>
            RulesetCatalog.Load("{\"id\":\"bad-pen\",\"ineligibleDownfieldPenaltyYards\":0}"u8));
        Assert.Throws<InvalidDataException>(() =>
            RulesetCatalog.Load("{\"id\":\"bad-pen2\",\"ineligibleDownfieldPenaltyYards\":16}"u8));
    }

    [Theory]
    [InlineData(1, 50f, 1.25f, true)]
    [InlineData(-1, 50f, 1.25f, true)]
    [InlineData(1, 35f, 1.15f, true)]
    [InlineData(-1, 72f, 1.15f, true)]
    [InlineData(1, 50f, 0.95f, false)]
    [InlineData(-1, 50f, 1.00f, false)]
    public void ProFlagsUnengagedIneligiblePastOneYardInEitherDirection(
        int attackSign, float losYards, float linemanYardsDownfield, bool expectedFlag)
    {
        DownDistanceState down = RulesFixture.Down(yards: losYards, sign: attackSign, target: MathF.Min(100f, losYards + 10f));
        float los = ScrimmageSpots.WorldX(losYards, attackSign);
        PlayDefinition offense = RulesFixture.Offense;

        MatchSnapshot snap = BuildFrame(0, offense, los, attackSign);
        MatchSnapshot release = BuildFrame(30, offense, los, attackSign,
            linemanAdvanceYards: new Dictionary<int, float> { [7] = linemanYardsDownfield },
            pass: ForwardPass(los, attackSign, aimYardsPastLos: 8f, target: new PlayerId(3)));
        MatchSnapshot caught = BuildFrame(45, offense, los, attackSign,
            linemanAdvanceYards: new Dictionary<int, float> { [7] = linemanYardsDownfield + 0.5f },
            ballOwner: new PlayerId(3),
            ballX: los + attackSign * 8f * YardMeters,
            pass: ForwardPass(los, attackSign, aimYardsPastLos: 8f, target: new PlayerId(3), result: PassOutcome.Caught));

        SimulationEvent[] events =
        [
            RulesFixture.Event(30, SimulationEventKind.PassReleased, 1),
            RulesFixture.Event(45, SimulationEventKind.CatchCompleted, 3)
        ];

        ImmutableArray<PenaltyFlag> flags = PenaltyDetector.InspectLivePlay(
            [snap, release, caught], events, offense, down, TeamSide.Home, tickOffset: 100, RulesetCatalog.Pro2025);

        if (expectedFlag)
        {
            PenaltyFlag flag = Assert.Single(flags);
            Assert.Equal(PenaltyKind.IneligibleReceiverDownfield, flag.Kind);
            Assert.Equal(new SimulationTick(130), flag.Tick);
            Assert.Equal(TeamSide.Home, flag.OffendingTeam);
            Assert.Equal(new PlayerId(8), flag.OffendingPlayer);
            Assert.Equal(5f, flag.Yardage);
            Assert.Equal(PenaltyEnforcementSpot.PreviousSpot, flag.EnforcementSpot);
            Assert.Equal(los, flag.SpotXMeters, 3);
            Assert.False(flag.LossOfDown);
            Assert.False(flag.AutomaticFirstDown);
            Assert.False(flag.DeadBallFoul);
        }
        else
        {
            Assert.Empty(flags);
        }
    }

    [Theory]
    [InlineData(ScrimmageFieldFormat.Professional, 1.4f, true)]
    [InlineData(ScrimmageFieldFormat.HighSchool, 1.4f, false)]
    [InlineData(ScrimmageFieldFormat.College, 1.4f, false)]
    [InlineData(ScrimmageFieldFormat.Professional, 2.4f, true)]
    [InlineData(ScrimmageFieldFormat.HighSchool, 2.4f, true)]
    [InlineData(ScrimmageFieldFormat.College, 2.4f, false)]
    [InlineData(ScrimmageFieldFormat.Professional, 3.4f, true)]
    [InlineData(ScrimmageFieldFormat.HighSchool, 3.4f, true)]
    [InlineData(ScrimmageFieldFormat.College, 3.4f, true)]
    public void RulesetDepthLimitDistinguishesProHighSchoolAndCollege(
        ScrimmageFieldFormat format, float linemanYardsDownfield, bool expectedFlag)
    {
        RulesetDefinition rules = RulesetCatalog.ForScrimmage(format);
        DownDistanceState down = RulesFixture.Down();
        PlayDefinition offense = RulesFixture.Offense;

        MatchSnapshot snap = BuildFrame(0, offense, 0f, 1);
        MatchSnapshot release = BuildFrame(28, offense, 0f, 1,
            linemanAdvanceYards: new Dictionary<int, float> { [6] = linemanYardsDownfield },
            pass: ForwardPass(0f, 1, aimYardsPastLos: 7f, target: new PlayerId(3)));
        MatchSnapshot caught = BuildFrame(40, offense, 0f, 1,
            linemanAdvanceYards: new Dictionary<int, float> { [6] = linemanYardsDownfield },
            ballOwner: new PlayerId(3),
            ballX: 7f * YardMeters,
            pass: ForwardPass(0f, 1, aimYardsPastLos: 7f, target: new PlayerId(3), result: PassOutcome.Caught));

        SimulationEvent[] events =
        [
            RulesFixture.Event(28, SimulationEventKind.PassReleased, 1),
            RulesFixture.Event(40, SimulationEventKind.CatchCompleted, 3)
        ];

        ImmutableArray<PenaltyFlag> flags = PenaltyDetector.InspectLivePlay(
            [snap, release, caught], events, offense, down, TeamSide.Home, rules: rules);

        if (expectedFlag)
        {
            PenaltyFlag flag = Assert.Single(flags);
            Assert.Equal(PenaltyKind.IneligibleReceiverDownfield, flag.Kind);
            Assert.Equal(new PlayerId(7), flag.OffendingPlayer);
        }
        else
        {
            Assert.Empty(flags);
        }
    }

    [Theory]
    [InlineData(ScrimmageFieldFormat.Professional, true)]
    [InlineData(ScrimmageFieldFormat.HighSchool, false)]
    [InlineData(ScrimmageFieldFormat.College, false)]
    public void BehindLineForwardPassAppliesInProButIsExemptWhenRulesetRequiresCrossingLos(
        ScrimmageFieldFormat format, bool expectedFlag)
    {
        RulesetDefinition rules = RulesetCatalog.ForScrimmage(format);
        DownDistanceState down = RulesFixture.Down();
        PlayDefinition offense = RulesFixture.Offense;

        MatchSnapshot snap = BuildFrame(0, offense, 0f, 1);
        MatchSnapshot release = BuildFrame(30, offense, 0f, 1,
            linemanAdvanceYards: new Dictionary<int, float> { [9] = 3.5f },
            ballX: -4.5f,
            pass: ForwardPass(0f, 1, aimYardsPastLos: -2f, target: new PlayerId(2)));
        MatchSnapshot inFlight = BuildFrame(35, offense, 0f, 1,
            linemanAdvanceYards: new Dictionary<int, float> { [9] = 3.7f },
            ballX: -3.0f,
            pass: ForwardPass(0f, 1, aimYardsPastLos: -2f, target: new PlayerId(2)));
        MatchSnapshot caughtBehindLine = BuildFrame(40, offense, 0f, 1,
            linemanAdvanceYards: new Dictionary<int, float> { [9] = 3.9f },
            ballOwner: new PlayerId(2),
            ballX: -2.0f,
            pass: ForwardPass(0f, 1, aimYardsPastLos: -2f, target: new PlayerId(2), result: PassOutcome.Caught));

        SimulationEvent[] events =
        [
            RulesFixture.Event(30, SimulationEventKind.PassReleased, 1),
            RulesFixture.Event(40, SimulationEventKind.CatchCompleted, 2)
        ];

        ImmutableArray<PenaltyFlag> flags = PenaltyDetector.InspectLivePlay(
            [snap, release, inFlight, caughtBehindLine], events, offense, down, TeamSide.Home, rules: rules);

        if (expectedFlag)
        {
            PenaltyFlag flag = Assert.Single(flags);
            Assert.Equal(PenaltyKind.IneligibleReceiverDownfield, flag.Kind);
            Assert.Equal(new PlayerId(10), flag.OffendingPlayer);
        }
        else
        {
            Assert.Empty(flags);
        }
    }

    [Fact]
    public void ProExemptsContinuousInitialLegalEngagementButFlagsLateSecondLevelEngagement()
    {
        DownDistanceState down = RulesFixture.Down();
        PlayDefinition offense = RulesFixture.Offense;
        var defenderId = new PlayerId(12);
        var guardId = new PlayerId(8); // slot 7
        var engaged = new EngagementSnapshot(guardId, defenderId, EngagementLeverage.BlockerAdvantage, new SimulationTick(5));

        // Legal continuous block: contact starts at 0.5 yd (<= 1 yd) and continues through release at 2.2 yd.
        MatchSnapshot[] continuousHistory =
        [
            BuildFrame(0, offense, 0f, 1),
            BuildFrame(10, offense, 0f, 1,
                linemanAdvanceYards: new Dictionary<int, float> { [7] = 0.5f },
                engagements: [engaged]),
            BuildFrame(20, offense, 0f, 1,
                linemanAdvanceYards: new Dictionary<int, float> { [7] = 1.4f },
                engagements: [engaged]),
            BuildFrame(30, offense, 0f, 1,
                linemanAdvanceYards: new Dictionary<int, float> { [7] = 2.2f },
                engagements: [engaged],
                pass: ForwardPass(0f, 1, aimYardsPastLos: 8f, target: new PlayerId(3))),
            BuildFrame(40, offense, 0f, 1,
                linemanAdvanceYards: new Dictionary<int, float> { [7] = 2.4f },
                ballOwner: new PlayerId(3),
                ballX: 8f * YardMeters,
                pass: ForwardPass(0f, 1, aimYardsPastLos: 8f, target: new PlayerId(3), result: PassOutcome.Caught))
        ];
        SimulationEvent[] events =
        [
            RulesFixture.Event(30, SimulationEventKind.PassReleased, 1),
            RulesFixture.Event(40, SimulationEventKind.CatchCompleted, 3)
        ];

        Assert.Empty(PenaltyDetector.InspectLivePlay(
            continuousHistory, events, offense, down, TeamSide.Home, rules: RulesetCatalog.Pro2025));

        // High school (2 yd, continuous block disabled) flags the same 2.2 yd drive on a crossing pass.
        PenaltyFlag hsFlag = Assert.Single(PenaltyDetector.InspectLivePlay(
            continuousHistory, events, offense, down, TeamSide.Home, rules: RulesetCatalog.HighSchoolScrimmage));
        Assert.Equal(PenaltyKind.IneligibleReceiverDownfield, hsFlag.Kind);

        // Late engagement initiated beyond 1 yd (unblocked across the 1-yd line, engages LB at 1.6 yd) is NOT exempt in Pro.
        MatchSnapshot[] lateContactHistory =
        [
            BuildFrame(0, offense, 0f, 1),
            BuildFrame(10, offense, 0f, 1,
                linemanAdvanceYards: new Dictionary<int, float> { [7] = 0.8f }),
            BuildFrame(20, offense, 0f, 1,
                linemanAdvanceYards: new Dictionary<int, float> { [7] = 1.6f },
                engagements: [engaged]),
            BuildFrame(30, offense, 0f, 1,
                linemanAdvanceYards: new Dictionary<int, float> { [7] = 2.2f },
                engagements: [engaged],
                pass: ForwardPass(0f, 1, aimYardsPastLos: 8f, target: new PlayerId(3))),
            BuildFrame(40, offense, 0f, 1,
                linemanAdvanceYards: new Dictionary<int, float> { [7] = 2.4f },
                ballOwner: new PlayerId(3),
                ballX: 8f * YardMeters,
                pass: ForwardPass(0f, 1, aimYardsPastLos: 8f, target: new PlayerId(3), result: PassOutcome.Caught))
        ];

        PenaltyFlag proLateFlag = Assert.Single(PenaltyDetector.InspectLivePlay(
            lateContactHistory, events, offense, down, TeamSide.Home, rules: RulesetCatalog.Pro2025));
        Assert.Equal(PenaltyKind.IneligibleReceiverDownfield, proLateFlag.Kind);
        Assert.Equal(guardId, proLateFlag.OffendingPlayer);
    }

    [Theory]
    [InlineData(1.6f, 1.6f, 0f, false)]    // Stopped after separation -> exempt
    [InlineData(1.6f, 1.3f, -1.0f, false)] // Retreated after separation -> exempt
    [InlineData(1.6f, 2.2f, 2.5f, true)]   // Continued advancing downfield after separation -> foul
    public void ProExemptsStoppedOrRetreatingAfterSeparationButFlagsContinuedAdvance(
        float separationYards, float releaseYards, float releaseForwardSpeed, bool expectedFlag)
    {
        DownDistanceState down = RulesFixture.Down();
        PlayDefinition offense = RulesFixture.Offense;
        var guardId = new PlayerId(8);
        var engaged = new EngagementSnapshot(guardId, new PlayerId(12), EngagementLeverage.BlockerAdvantage, new SimulationTick(5));

        MatchSnapshot[] history =
        [
            BuildFrame(0, offense, 0f, 1),
            BuildFrame(10, offense, 0f, 1,
                linemanAdvanceYards: new Dictionary<int, float> { [7] = 0.5f },
                engagements: [engaged]),
            BuildFrame(20, offense, 0f, 1,
                linemanAdvanceYards: new Dictionary<int, float> { [7] = separationYards },
                engagements: [engaged]),
            // Separation happens here (no engagement) at separationYards.
            BuildFrame(24, offense, 0f, 1,
                linemanAdvanceYards: new Dictionary<int, float> { [7] = separationYards }),
            // Pose at pass release.
            BuildFrame(30, offense, 0f, 1,
                linemanAdvanceYards: new Dictionary<int, float> { [7] = releaseYards },
                linemanForwardSpeeds: new Dictionary<int, float> { [7] = releaseForwardSpeed },
                pass: ForwardPass(0f, 1, aimYardsPastLos: 8f, target: new PlayerId(3))),
            BuildFrame(40, offense, 0f, 1,
                linemanAdvanceYards: new Dictionary<int, float> { [7] = releaseYards },
                ballOwner: new PlayerId(3),
                ballX: 8f * YardMeters,
                pass: ForwardPass(0f, 1, aimYardsPastLos: 8f, target: new PlayerId(3), result: PassOutcome.Caught))
        ];
        SimulationEvent[] events =
        [
            RulesFixture.Event(30, SimulationEventKind.PassReleased, 1),
            RulesFixture.Event(40, SimulationEventKind.CatchCompleted, 3)
        ];

        ImmutableArray<PenaltyFlag> flags = PenaltyDetector.InspectLivePlay(
            history, events, offense, down, TeamSide.Home, rules: RulesetCatalog.Pro2025);

        if (expectedFlag)
        {
            PenaltyFlag flag = Assert.Single(flags);
            Assert.Equal(PenaltyKind.IneligibleReceiverDownfield, flag.Kind);
            Assert.Equal(guardId, flag.OffendingPlayer);
        }
        else
        {
            Assert.Empty(flags);
        }
    }

    [Theory]
    [InlineData(ScrimmageFieldFormat.College, false)]
    [InlineData(ScrimmageFieldFormat.Professional, true)]
    [InlineData(ScrimmageFieldFormat.HighSchool, true)]
    public void CollegeExemptsLegalSidelineThrowawayBeyondLos(ScrimmageFieldFormat format, bool expectedFlag)
    {
        RulesetDefinition rules = RulesetCatalog.ForScrimmage(format);
        DownDistanceState down = RulesFixture.Down();
        PlayDefinition offense = RulesFixture.Offense;
        float overSidelineY = ScrimmageSpots.Sideline + 1.5f;
        PassDiagnostics throwaway = new(
            Target: null,
            Style: PassStyle.Bullet,
            AimMeters: new Vector3(4f, overSidelineY, 2f),
            ReleasePositionMeters: new Vector3(-3f, 6f, 2f),
            ReleaseVelocityMetersPerSecond: new Vector3(12f, 20f, 3f),
            PredictedLandingMeters: new Vector3(5f, overSidelineY + 2f, 0f),
            FlightSeconds: 0.9f,
            ThrowDistanceMeters: 22f,
            ClosestApproachMeters: -1f,
            Outcome: PassOutcome.OutOfBounds,
            Reason: CatchReason.None,
            CatchKind: CatchKind.None,
            AimReachable: true);

        MatchSnapshot snap = BuildFrame(0, offense, 0f, 1);
        MatchSnapshot release = BuildFrame(30, offense, 0f, 1,
            linemanAdvanceYards: new Dictionary<int, float> { [7] = 3.5f },
            ballX: -3f,
            pass: throwaway);
        MatchSnapshot outOfBounds = BuildFrame(45, offense, 0f, 1,
            linemanAdvanceYards: new Dictionary<int, float> { [7] = 3.8f },
            ballX: 4.5f,
            ballY: ScrimmageSpots.Sideline + 0.5f,
            phase: BallPhase.Dead,
            pass: throwaway);

        SimulationEvent[] events =
        [
            RulesFixture.Event(30, SimulationEventKind.PassReleased, 1),
            RulesFixture.Event(45, SimulationEventKind.BallOut, 1)
        ];

        ImmutableArray<PenaltyFlag> flags = PenaltyDetector.InspectLivePlay(
            [snap, release, outOfBounds], events, offense, down, TeamSide.Home, rules: rules);

        if (expectedFlag)
        {
            Assert.Equal(PenaltyKind.IneligibleReceiverDownfield, Assert.Single(flags).Kind);
        }
        else
        {
            Assert.Empty(flags);
        }
    }

    [Fact]
    public void BackwardPassRunPlayAndIllegalForwardPassDoNotEmitIneligibleDownfield()
    {
        DownDistanceState down = RulesFixture.Down();
        PlayDefinition offense = RulesFixture.Offense;

        // Backward pass with lineman 4 yd downfield: not a forward pass -> no flag.
        MatchSnapshot snap = BuildFrame(0, offense, 0f, 1);
        MatchSnapshot backwardRelease = BuildFrame(25, offense, 0f, 1,
            linemanAdvanceYards: new Dictionary<int, float> { [7] = 4.0f },
            pass: RulesFixture.Pass(new PlayerId(2), sign: -1));
        Assert.Empty(PenaltyDetector.InspectLivePlay(
            [snap, backwardRelease],
            [RulesFixture.Event(25, SimulationEventKind.PassReleased, 1)],
            offense, down, TeamSide.Home, rules: RulesetCatalog.Pro2025));

        // Run play with lineman 4 yd downfield: no PassReleased -> no flag.
        MatchSnapshot runFrame = BuildFrame(25, offense, 0f, 1,
            linemanAdvanceYards: new Dictionary<int, float> { [7] = 4.0f },
            ballOwner: new PlayerId(2),
            ballX: 2f);
        Assert.Empty(PenaltyDetector.InspectLivePlay(
            [snap, runFrame], [], offense, down, TeamSide.Home, rules: RulesetCatalog.Pro2025));

        // Illegal forward pass (passer > 0.3m beyond LOS) flags IllegalForwardPass only.
        MatchSnapshot illegalPassRelease = BuildFrame(25, offense, 0f, 1,
            passerAdvanceMeters: 0.6f,
            linemanAdvanceYards: new Dictionary<int, float> { [7] = 4.0f },
            pass: ForwardPass(0f, 1, aimYardsPastLos: 8f, target: new PlayerId(3)));
        PenaltyFlag onlyIllegalPass = Assert.Single(PenaltyDetector.InspectLivePlay(
            [snap, illegalPassRelease],
            [RulesFixture.Event(25, SimulationEventKind.PassReleased, 1)],
            offense, down, TeamSide.Home, rules: RulesetCatalog.Pro2025));
        Assert.Equal(PenaltyKind.IllegalForwardPass, onlyIllegalPass.Kind);
    }

    [Fact]
    public void MultipleViolatorsEmitSingleFlagForDeepestLinemanWithAscendingIdTieBreak()
    {
        DownDistanceState down = RulesFixture.Down();
        PlayDefinition offense = RulesFixture.Offense;

        MatchSnapshot snap = BuildFrame(0, offense, 0f, 1);
        MatchSnapshot release = BuildFrame(30, offense, 0f, 1,
            linemanAdvanceYards: new Dictionary<int, float> { [6] = 1.5f, [8] = 2.4f, [9] = 2.4f },
            pass: ForwardPass(0f, 1, aimYardsPastLos: 8f, target: new PlayerId(3)));

        PenaltyFlag flag = Assert.Single(PenaltyDetector.InspectLivePlay(
            [snap, release],
            [RulesFixture.Event(30, SimulationEventKind.PassReleased, 1)],
            offense, down, TeamSide.Home, rules: RulesetCatalog.Pro2025));
        Assert.Equal(PenaltyKind.IneligibleReceiverDownfield, flag.Kind);
        // Slot 8 (PlayerId 9) and Slot 9 (PlayerId 10) tie at 2.4 yd; lower PlayerId wins deterministically.
        Assert.Equal(new PlayerId(9), flag.OffendingPlayer);
    }

    [Fact]
    public void EnforcerAppliesFiveYardsPreviousSpotReplayDownHalfDistanceDeclineAndOffsetting()
    {
        RulesetDefinition rules = RulesetCatalog.Pro2025;
        var progression = new ExhibitionGameProgression(rules);

        // Standard 1st & 10 from own 40 -> accepted 5-yd penalty replays 1st & 15 from own 35 and wipes TD.
        DownDistanceState midfield = progression.StartSeries(40f, 1);
        float los40 = ScrimmageSpots.WorldX(40f, 1);
        var foul = new PenaltyFlag(new SimulationTick(30), PenaltyKind.IneligibleReceiverDownfield,
            TeamSide.Home, new PlayerId(8), 5f, false, false, false,
            PenaltyEnforcementSpot.PreviousSpot, los40, "Ineligible downfield.");
        PlayRuling tdRuling = RulesFixture.Ruling(foul);

        PlayRuling accepted = PenaltyEnforcer.Resolve(tdRuling, PenaltyDecisionKind.Accept,
            midfield, TeamSide.Home, RulesFixture.Clock(), rules);
        DownDistanceState next = progression.NextDown(midfield, accepted);
        Assert.Equal(PlayOutcomeKind.NoPlay, accepted.OutcomeKind);
        Assert.Equal(ScoringKind.None, accepted.ScoringKind);
        Assert.Equal(0, accepted.PointsAwarded);
        Assert.True(accepted.ReplayDown);
        Assert.False(accepted.Completion);
        Assert.Equal(1, next.Down);
        Assert.Equal(35f, next.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Equal(15f, next.YardsToGain, 3);

        // Half-the-distance inside own 10 (own 6 -> own 3).
        DownDistanceState backedUp = progression.StartSeries(6f, -1);
        var backedUpFoul = foul with { SpotXMeters = ScrimmageSpots.WorldX(6f, -1) };
        PlayRuling halfDistance = PenaltyEnforcer.Resolve(RulesFixture.Ruling(backedUpFoul),
            PenaltyDecisionKind.Accept, backedUp, TeamSide.Home, RulesFixture.Clock(), rules);
        Assert.Equal(3f, ScrimmageSpots.OwnYards(halfDistance.SpotMeters.X, -1), 3);
        Assert.True(halfDistance.ReplayDown);

        // Period expiration: accepted offensive foul does not grant an untimed down.
        PlayRuling expired = PenaltyEnforcer.Resolve(tdRuling, PenaltyDecisionKind.Accept,
            midfield, TeamSide.Home, RulesFixture.Clock(quarter: 2, ticks: 0), rules);
        Assert.False(expired.UntimedDown);

        // Declined foul preserves original ruling.
        Assert.Same(tdRuling, PenaltyEnforcer.Resolve(tdRuling, PenaltyDecisionKind.Decline,
            midfield, TeamSide.Home, RulesFixture.Clock(), rules));

        // Offsetting with defensive live-ball offside replays at previous spot.
        var offside = new PenaltyFlag(new SimulationTick(1), PenaltyKind.Offside, TeamSide.Away,
            new PlayerId(12), 5f, false, false, false, PenaltyEnforcementSpot.PreviousSpot, los40, "Offside.");
        PlayRuling offset = PenaltyEnforcer.Resolve(RulesFixture.Ruling(offside, foul),
            PenaltyDecisionKind.Offsetting, midfield, TeamSide.Home, RulesFixture.Clock(), rules);
        Assert.Equal(40f, ScrimmageSpots.OwnYards(offset.SpotMeters.X, 1), 3);
        Assert.True(offset.ReplayDown);
    }

    [Fact]
    public void LiveDelayedHumanRpoThrowFlagsIneligibleLinemanUnderProButNotCollegeWhenUnderThreeYards()
    {
        // Drive an actual 11v11 RPO play (`shotgun-doubles-rpo-slant`) with a human QB holding the ball
        // briefly while run-blocking OL fire off the line, then releasing a forward pass across the LOS.
        PlayDefinition rpo = PlayScenario.LoadOffense("shotgun-doubles-rpo-slant");
        PlayDefinition defense = PlayScenario.LoadDefense("cover2");
        var options = new PlayOptions(rpo, defense, CoverageShell.Cover2, Seed: 42,
            ScriptedQuarterback: false, LineOfScrimmageXMeters: 0f, AttackSign: 1, FullField: true);

        using MatchRunner runner = PlayDrill.Create(options);
        var history = new List<MatchSnapshot> { runner.Snapshot };
        var events = new List<SimulationEvent>();
        bool passRequested = false;
        long sequence = 1;

        for (int tick = 1; tick <= 240; tick++)
        {
            // Wait until an unengaged OL has moved past 1 yard (0.9144 m) while staying inside 3 yards (2.74 m),
            // then command a legal forward pass to the authored RPO slant receiver (slot 5 / PlayerId 6).
            if (!passRequested && tick >= 20 &&
                HasUnengagedLinemanBetween(runner.Snapshot, rpo, 1.10f * YardMeters, 2.70f * YardMeters))
            {
                var passCmd = new CommandEnvelope(ContractVersion.Current, runner.Snapshot.MatchId,
                    PlayDrill.Controller, sequence++, new SimulationTick(tick), PlayDrill.QuarterbackId,
                    default, new BallIntent(BallActionKind.Pass, new PlayerId(6), PassStyle.Bullet));
                Assert.True(runner.Submit(PlayDrill.Controller, passCmd).IsScheduled);
                passRequested = true;
            }

            StepResult step = runner.AdvanceOneTick();
            history.Add(step.Snapshot);
            events.AddRange(step.Events);
            if (step.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        Assert.True(passRequested, "Expected an unengaged RPO lineman to advance into the 1.1..2.7 yd band.");
        Assert.Contains(events, static e => e.Kind == SimulationEventKind.PassReleased);

        DownDistanceState down = RulesFixture.Down();
        ImmutableArray<PenaltyFlag> proFlags = PenaltyDetector.InspectLivePlay(
            history, events, rpo, down, TeamSide.Home, rules: RulesetCatalog.Pro2025);
        PenaltyFlag proFlag = Assert.Single(proFlags, static f => f.Kind == PenaltyKind.IneligibleReceiverDownfield);
        Assert.Equal(5f, proFlag.Yardage);
        Assert.Equal(PenaltyEnforcementSpot.PreviousSpot, proFlag.EnforcementSpot);

        // Under College (3-yard limit), if every unengaged lineman at release was still <= 3 yd, no flag is thrown.
        SimulationEvent releaseEvent = events.First(static e => e.Kind == SimulationEventKind.PassReleased);
        MatchSnapshot releaseFrame = history.First(f => f.Tick == releaseEvent.Tick);
        float maxLinemanAdvanceYards = rpo.Slots
            .Where(static s => AlignmentValidator.IsLineman(s.Role))
            .Max(s => releaseFrame.Players[s.Slot].PositionMeters.X / YardMeters);
        if (maxLinemanAdvanceYards <= 3f)
        {
            ImmutableArray<PenaltyFlag> collegeFlags = PenaltyDetector.InspectLivePlay(
                history, events, rpo, down, TeamSide.Home, rules: RulesetCatalog.CollegeScrimmage);
            Assert.DoesNotContain(collegeFlags, static f => f.Kind == PenaltyKind.IneligibleReceiverDownfield);
        }
    }

    private static bool HasUnengagedLinemanBetween(MatchSnapshot snapshot, PlayDefinition offense, float minMeters, float maxMeters)
    {
        foreach (PlaySlot slot in offense.Slots)
        {
            if (!AlignmentValidator.IsLineman(slot.Role))
            {
                continue;
            }

            PlayerSnapshot player = snapshot.Players[slot.Slot];
            float advance = player.PositionMeters.X;
            if (advance < minMeters || advance > maxMeters)
            {
                continue;
            }

            bool engaged = snapshot.Contact?.Engagements.Any(e =>
                e.Blocker == player.PlayerId || e.Defender == player.PlayerId) == true;
            if (!engaged)
            {
                return true;
            }
        }

        return false;
    }

    private static MatchSnapshot BuildFrame(
        long tick,
        PlayDefinition offense,
        float los,
        int attackSign,
        Dictionary<int, float>? linemanAdvanceYards = null,
        Dictionary<int, float>? linemanForwardSpeeds = null,
        float passerAdvanceMeters = -4.5f,
        PlayerId? ballOwner = null,
        float? ballX = null,
        float ballY = 0f,
        BallPhase phase = BallPhase.InFlight,
        PassDiagnostics pass = default,
        IReadOnlyList<EngagementSnapshot>? engagements = null)
    {
        var players = new List<PlayerSnapshot>(13);
        foreach (PlaySlot slot in offense.Slots.OrderBy(static s => s.Slot))
        {
            float advanceMeters = slot.Slot == 0
                ? passerAdvanceMeters
                : linemanAdvanceYards is not null && linemanAdvanceYards.TryGetValue(slot.Slot, out float yd)
                    ? yd * YardMeters
                    : slot.AlignmentMeters.X;
            float speedX = linemanForwardSpeeds is not null && linemanForwardSpeeds.TryGetValue(slot.Slot, out float vx)
                ? vx * attackSign
                : 0f;
            var pos = new Vector3(los + attackSign * advanceMeters, attackSign * slot.AlignmentMeters.Y, 0f);
            players.Add(new PlayerSnapshot(new EntityId(slot.Slot + 1), new PlayerId(slot.Slot + 1),
                new TeamId(1), pos, new Vector3(speedX, 0f, 0f), attackSign > 0 ? 0 : -Math.PI));
        }

        // Add one defender (PlayerId 12) near LOS for engagement tests.
        players.Add(new PlayerSnapshot(new EntityId(12), new PlayerId(12), new TeamId(2),
            new Vector3(los + attackSign * 1.0f, 0f, 0f), Vector3.Zero, attackSign > 0 ? -Math.PI : 0));

        float bx = ballX ?? (los + attackSign * passerAdvanceMeters);
        return RulesFixture.Frame(tick, players, ballOwner, new Vector3(bx, ballY, 1.5f),
            phase: ballOwner.HasValue ? BallPhase.Possessed : phase, pass: pass, engagements: engagements ?? []);
    }

    private static PassDiagnostics ForwardPass(
        float los, int attackSign, float aimYardsPastLos, PlayerId? target, PassOutcome result = PassOutcome.None) =>
        new(
            target,
            PassStyle.Bullet,
            new Vector3(los + attackSign * aimYardsPastLos * YardMeters, 0f, 1.5f),
            new Vector3(los - attackSign * 4.5f, 0f, 2f),
            new Vector3(18f * attackSign, 0f, 2f),
            new Vector3(los + attackSign * aimYardsPastLos * YardMeters, 0f, 0f),
            0.6f,
            MathF.Abs(aimYardsPastLos * YardMeters + 4.5f),
            0f,
            result,
            CatchReason.None,
            CatchKind.None,
            AimReachable: true);
}

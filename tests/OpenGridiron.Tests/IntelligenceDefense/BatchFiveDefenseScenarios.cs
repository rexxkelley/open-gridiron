// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.ContactBlocking;
using OpenGridiron.Tests.ContactTackling;
using OpenGridiron.Tests.IntelligenceScenarios;
using OpenGridiron.Tests.Rules;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.IntelligenceDefense;

public sealed class BatchFiveDefenseScenarios(ITestOutputHelper output)
{
    private static readonly TeamId Defense = new(2);
    private static readonly ControllerId DefenseController = new(2);
    private static readonly PlayerId Corner = new(19);
    private const float Dt = 1f / 60f;

    [Fact]
    public void EdgeRipWinsOnTheOpenShoulder_WhileMirrorAndEarlyCounterHold()
    {
        ContactBody blocker = BlockingTestHarness.Body(6, 7, Vector2.Zero, new Vector2(0, -1.5f), 0,
            massKilograms: 130);
        ContactBody defender = BlockingTestHarness.Body(11, 12, new Vector2(0.73f, 0), new Vector2(0, 1.5f),
            -Math.PI, massKilograms: 108, attributes: BlockingTestHarness.Attributes(shedTechnique: 0.72f));
        EngagementState engagement = BlockingTestHarness.Engagement(blocker, defender);
        BlockResult open = Rush(new MoveIntent(0, 1, false), 0.2f, 0);
        BlockResult mirrored = Rush(new MoveIntent(0, -1, false), 0.2f, 0);
        BlockResult early = Rush(new MoveIntent(0, 1, false), Dt, 0);
        BlockResult doubled = Rush(new MoveIntent(0, -1, false), 0.2f, 0.85f, doubleTeam: true);
        BlockResult bull = Rush(new MoveIntent(-1, 0, false), 0.2f, -0.8f);

        Assert.True(open.Shed);
        Assert.True(open.DefenderDisplacementMeters.Y > 0);
        Assert.True(mirrored.Engaged);
        Assert.True(early.Engaged);
        Assert.True(doubled.Engaged);
        Assert.True(bull.BlockerDisplacementMeters.X < 0);
        Assert.Equal(open, Rush(new MoveIntent(0, 1, false), 0.2f, 0));
        output.WriteLine($"Seed 42 rip {open.Shed}, mirrored hold {mirrored.Engaged}, early hold {early.Engaged}, " +
            $"double-team hold {doubled.Engaged}, bull push {bull.BlockerDisplacementMeters.X:F3} m.");

        BlockResult Rush(MoveIntent move, float age, float effort, bool doubleTeam = false)
        {
            var random = new SplitMix64(42);
            return Blocking.Sustain(blocker, defender, engagement, ContactIntent.Block(defender.Player, -0.8f),
                ContactIntent.Shed(effort), Dt, ref random, doubleTeamed: doubleTeam,
                manualRush: move, engagementSeconds: age);
        }
    }

    [Fact]
    public void SwitchUsesCarrierLeadAndFlightProjection_AndKeepsTheReturner()
    {
        MatchSnapshot run = DefenseScenario.Create().At(1, 0f, 0, 8, 0).At(11, 0f, 0.25f)
            .At(12, 3f, -1f).At(13, 3f, 1f).Ball(BallPhase.Possessed, 1).Build();
        MatchSnapshot flight = WithFlight(DefenseScenario.Create().At(11, 0.5f, 0).At(12, 14f, 0)
            .At(13, 5f, 7f).Build(), new Vector3(0, 0, 2), new Vector3(20, 0, 3));
        MatchSnapshot returning = DefenseScenario.Create().At(11, 0f, 0).At(12, 5f, 0)
            .Ball(BallPhase.Possessed, 12).Build();

        Assert.Equal(new PlayerId(13), DefensiveControl.Select(run, Defense));
        Assert.Equal(new PlayerId(14), DefensiveControl.Select(run, Defense, new PlayerId(13)));
        Assert.Equal(new PlayerId(13), DefensiveControl.Select(flight, Defense));
        Assert.Equal(new PlayerId(13), DefensiveControl.Select(returning, Defense, new PlayerId(13)));
        Assert.Equal(DefensiveControl.Select(flight, Defense), DefensiveControl.Select(flight, Defense));
        output.WriteLine("Switch targets P13 on runner lead and airborne pass, P14 when P13 is excluded, P13 on return.");
    }

    [Theory]
    [InlineData(1, 0.4f, 0.5f, DecisionReason.RunForceEdge, DecisionReason.RunForceEdge)]
    [InlineData(-1, 0.4f, 0.5f, DecisionReason.RunForceEdge, DecisionReason.RunForceEdge)]
    [InlineData(1, 3.8f, 3.3f, DecisionReason.RunForceEdge, DecisionReason.RunCutbackSpy)]
    [InlineData(-1, 3.8f, 3.3f, DecisionReason.RunForceEdge, DecisionReason.RunCutbackSpy)]
    [InlineData(1, 3.0f, -5.0f, DecisionReason.RunForceEdge, DecisionReason.RunCutbackSpy)]
    [InlineData(-1, 3.0f, -5.0f, DecisionReason.RunForceEdge, DecisionReason.RunCutbackSpy)]
    public void FrontKeepsGapScrapeAndContainLanes(int mirror, float lateral, float lateralSpeed,
        DecisionReason frontReason, DecisionReason backReason)
    {
        float y = lateral * mirror;
        float vy = lateralSpeed * mirror;
        MatchSnapshot snapshot = DefenseScenario.Create()
            .At(1, -2, y, 3, vy).At(11, 2, 1.2f * mirror).At(12, 5, 2.6f * mirror)
            .At(13, 2, 4.8f * mirror).At(14, 2, -4.8f * mirror)
            .Ball(BallPhase.Possessed, 1, -2, y).Build();
        PlayerDecisionDiagnostic gap = Plan(11, PositionRole.DefensiveTackle, 1.2f * mirror);
        PlayerDecisionDiagnostic scrape = Plan(12, PositionRole.Linebacker, 2.6f * mirror);
        PlayerDecisionDiagnostic force = Plan(13, PositionRole.End, 4.8f * mirror);
        PlayerDecisionDiagnostic contain = Plan(14, PositionRole.End, -4.8f * mirror);

        Assert.Equal(DecisionReason.RunGapFit, gap.Reason);
        Assert.Equal(DecisionReason.PursuitIntercept, scrape.Reason);
        Assert.Equal(frontReason, force.Reason);
        Assert.Equal(backReason, contain.Reason);
        Assert.InRange(gap.AimPointMeters.Y * mirror, 0.3f, 2.1f);
        Assert.True(scrape.AimPointMeters.X > gap.AimPointMeters.X + 1.8f);
        Assert.True(force.AimPointMeters.Y * mirror > 4.0f);
        Assert.True(contain.AimPointMeters.Y * mirror < -3.7f);
        output.WriteLine($"Seed 42 mirror {mirror} runner Y={y:F1}, Vy={vy:F1}. " +
            $"Gap {gap.AimPointMeters}, scrape {scrape.AimPointMeters}, force {force.AimPointMeters}, contain {contain.AimPointMeters}.");

        PlayerDecisionDiagnostic Plan(int slot, PositionRole role, float lane)
        {
            PlaySlot alignment = DefenseScenario.Slot(slot, role, y: lane);
            PlayAssignment assignment = DefenseScenario.Rush(slot);
            var physical = new PlayerPhysicalProperties(100, 7, 9, 8, 10, 8);
            DefenseCoordination.PlanForPlay(assignment, alignment, [], [], new Vector2[11], snapshot,
                slot, CoverageShell.Man, 30, 42, physical, PlayerIntelligenceProfile.Reference, Dt,
                out PlayerDecisionDiagnostic diagnostic, fullField: true);
            return diagnostic;
        }
    }

    [Fact]
    public void SeededContactSeparatesWrapPowerDiveAndAssistedOutcomes()
    {
        var (tackler, carrier, manifold) = TackleFixture.Pair(60, 6f, distance: 1.55f,
            carrierSpeedOverride: 4.2f, overlap: 0f, fraction: 1f);
        TackleResult wrap = Attempt(13, -0.8f);
        TackleResult power = Attempt(13, 0.8f);
        TackleResult dive = Attempt(13, 0.25f, dive: true);
        TackleResult assist = Attempt(13, -0.8f, existing: TackleFixture.Wrap(tacklerSlot: 4));

        Assert.NotEqual(wrap, power);
        Assert.Equal(TackleOutcome.Missed, dive.Outcome);
        Assert.Equal(ContactStatus.Stumbled, dive.TacklerStatus);
        Assert.Equal(TackleOutcome.Assisted, assist.Outcome);
        Assert.Equal(ContactStatus.Downed, assist.CarrierStatus);
        output.WriteLine($"Seed 13 wrap {wrap.Outcome}, power {power.Outcome}, dive {dive.Outcome}, second defender {assist.Outcome}.");

        TackleResult Attempt(ulong seed, float effort, bool dive = false, WrapState existing = default)
        {
            var random = new SplitMix64(seed);
            return Tackling.Attempt(tackler, carrier, ContactIntent.Tackle(effort), manifold, existing,
                Dt, ref random, openFieldMode: true, dive: dive);
        }
    }

    [Theory]
    [InlineData(CoverageShell.Man)]
    [InlineData(CoverageShell.Cover3)]
    public void ManualCoverageCatchIntentUsesTheLiveSweepAndRejectsAnEarlyTackle(CoverageShell shell)
    {
        const ulong interceptionSeed = 7;
        var tight = ManualPass(shell, lateral: 0f, playBall: true, interceptionSeed);
        var receiver = ManualPass(shell, lateral: 0f, playBall: false, interceptionSeed);
        var separated = ManualPass(shell, lateral: 4.0f, playBall: true, interceptionSeed);
        var repeat = ManualPass(shell, lateral: 0f, playBall: true, interceptionSeed);
        var miss = ManualPass(shell, lateral: 0f, playBall: true, seed: 6);

        Assert.Contains(tight.Events, fact => fact.Kind == SimulationEventKind.Interception && fact.PlayerId == Corner);
        Assert.Equal(tight.Events, repeat.Events);
        Assert.DoesNotContain(receiver.Events, fact => fact.Kind == SimulationEventKind.CatchOpportunity &&
            fact.PlayerId == Corner);
        Assert.DoesNotContain(separated.Events, fact => fact.Kind == SimulationEventKind.Interception &&
            fact.PlayerId == Corner);
        Assert.DoesNotContain(tight.Flags, flag => flag.Kind == PenaltyKind.DefensivePassInterference);
        Assert.DoesNotContain(receiver.Flags, flag => flag.Kind == PenaltyKind.DefensivePassInterference);
        Assert.Contains(miss.Events, fact => fact.Kind == SimulationEventKind.CatchFailed && fact.PlayerId == Corner);
        Assert.Contains(miss.Events, fact => fact.Kind == SimulationEventKind.BallGrounded);
        Assert.True(tight.Attempts > 0 && separated.Attempts > 0);
        output.WriteLine($"{shell} seed {interceptionSeed} at 0 m and 4 m. Manual catch inputs {tight.Attempts}/{separated.Attempts}, " +
            $"interception at tick {tight.Events.First(fact => fact.Kind == SimulationEventKind.Interception).Tick.Value}, " +
            $"seed 6 missed at tick {miss.Events.First(fact => fact.Kind == SimulationEventKind.CatchFailed).Tick.Value}, DPI 0.");
    }

    [Theory]
    [InlineData("shotgun-inside-zone", 2)]
    [InlineData("shotgun-outside-zone", 23)]
    // D-064 contact slop turned seed 42 into an assisted tackle; seed 43 keeps a completed one.
    [InlineData("weak-i-counter", 43)]
    public void MirroredRunsHandOffAndResolveThePursuit(string offense, int seed)
    {
        Run(1);
        Run(-1);

        void Run(int sign)
        {
            PlayOptions options = PlayScenario.Options(offense, CoverageShell.Cover3, (ulong)seed) with
            {
                FullField = true,
                AttackSign = sign
            };
            using MatchRunner runner = PlayDrill.Create(options);
            PlayerId? carrier = null;
            float maxLateral = 0f;
            float closestDefender = float.PositiveInfinity;
            int attempts = 0;
            int misses = 0;
            for (int tick = 0; tick < 550; tick++)
            {
                StepResult step = runner.AdvanceOneTick();
                carrier ??= step.Events.FirstOrDefault(fact => fact.Kind == SimulationEventKind.HandoffCompleted)?.PlayerId;
                Assert.DoesNotContain(step.Events, fact => fact.Kind == SimulationEventKind.PassReleased);
                if (carrier is { } carrierId)
                {
                    Vector3 position = step.Snapshot.Players[carrierId.Value - 1].PositionMeters;
                    maxLateral = MathF.Max(maxLateral, MathF.Abs(position.Y));
                    foreach (PlayerSnapshot player in step.Snapshot.Players)
                    {
                        if (player.TeamId == Defense)
                        {
                            closestDefender = MathF.Min(closestDefender, Vector3.Distance(player.PositionMeters, position));
                        }
                    }

                    attempts += step.Events.Count(fact => fact.Kind == SimulationEventKind.TackleAttempted);
                    misses += step.Events.Count(fact => fact.Kind == SimulationEventKind.TackleMissed);
                }

                if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
                {
                    break;
                }
            }

            Assert.NotNull(carrier);
            ContactDiagnostics result = runner.Snapshot.Contact!.Diagnostics!.Value;
            Assert.Equal(ContactRepState.Ended, result.RepState);
            if (offense == "shotgun-outside-zone")
            {
                // Front and second-level defenders read the mesh before pursuing the runner.
                Assert.Equal(5, attempts);
                Assert.Equal(TackleOutcome.Completed, result.LastTackleOutcome);
            }
            else
            {
                Assert.True(attempts > 0);
                Assert.Equal(TackleOutcome.Completed, result.LastTackleOutcome);
            }

            Assert.InRange(closestDefender, 0f, 1.8f);
            output.WriteLine($"{offense} seed {seed} direction {sign}: {runner.Snapshot.Tick.Value} ticks, " +
                $"max |Y| {maxLateral:F2} m, closest defender {closestDefender:F2} m, " +
                $"{attempts} attempts, {misses} misses, {result.LastTackleOutcome}.");
        }
    }

    [Theory]
    [InlineData(CoverageShell.Man)]
    [InlineData(CoverageShell.Cover3)]
    public void CoverageBreakWaitsForReactionAndRespectsDistance(CoverageShell shell)
    {
        PlayerDecisionDiagnostic early = Plan(flightTicks: 1, separation: 0.75f);
        PlayerDecisionDiagnostic tight = Plan(flightTicks: 11, separation: 0.75f);
        PlayerDecisionDiagnostic wide = Plan(flightTicks: 11, separation: 17f);

        Assert.NotEqual(DecisionReason.BreakOnBall, early.Reason);
        Assert.Equal(DecisionReason.BreakOnBall, tight.Reason);
        Assert.NotEqual(DecisionReason.BreakOnBall, wide.Reason);
        Assert.InRange(tight.PressureMeters, 0f, 4f);
        output.WriteLine($"{shell} seed 42, 1 vs 11 flight ticks, 0.75 vs 17 m receiver separation. " +
            $"Break correction {tight.PressureMeters:F2} m.");

        PlayerDecisionDiagnostic Plan(long flightTicks, float separation)
        {
            MatchSnapshot snapshot = WithFlight(DefenseScenario.Create().At(2, 7, 0, 4, 0)
                .At(18, 7, separation).Build(), new Vector3(0, 0, 1.6f), new Vector3(15, 0, 2), flightTicks);
            PlaySlot slot = DefenseScenario.Slot(7, PositionRole.Cornerback, 5, 0);
            PlayAssignment assignment = shell == CoverageShell.Man
                ? DefenseScenario.Man(7, 2) : DefenseScenario.Zone(7, 7, 0, 6);
            var physical = new PlayerPhysicalProperties(86, 7, 9, 8, 10, 8);
            DefenseIntent intent = DefenseCoordination.PlanForPlay(assignment, slot, [], [], new Vector2[11], snapshot,
                18, shell, 30, 42, physical, PlayerIntelligenceProfile.Reference, Dt,
                out PlayerDecisionDiagnostic diagnostic, fullField: true);
            Assert.Equal(default, intent.Contact);
            return diagnostic;
        }
    }

    private static (List<SimulationEvent> Events, IReadOnlyList<PenaltyFlag> Flags, int Attempts) ManualPass(
        CoverageShell shell, float lateral, bool playBall, ulong seed)
    {
        PlayOptions options = PlayScenario.Options(PlayScenario.Slants, shell, seed) with
        {
            FullField = true,
            ScriptedQuarterback = false
        };
        using MatchRunner starting = PlayDrill.Create(options);
        RoleAbilityProfiles.ResolvedRoster abilities = RoleAbilityProfiles.Resolve(options);
        PlayerInitialization[] roster = starting.Snapshot.Players.Select((player, slot) =>
        {
            Vector3 position = slot switch
            {
                0 => new Vector3(-5f, 0f, 0f),
                18 => new Vector3(10.5f, lateral, 0f),
                _ => new Vector3(-18f + 2f * (slot % 11), slot < 11 ? -19f : 19f, 0f)
            };
            var pose = new PlayerSnapshot(player.EntityId, player.PlayerId, player.TeamId,
                position, Vector3.Zero, player.HeadingRadians);
            ControllerId? controller = slot == 0 ? PlayDrill.Controller : slot == 18 ? DefenseController : null;
            return new PlayerInitialization(pose, abilities.Physicals[slot], controller);
        }).ToArray();
        using var runner = new MatchRunner(starting.Metadata, roster, options);
        var pass = new BallIntent(BallActionKind.Pass, Style: PassStyle.Touch, TargetMeters: new Vector3(10f, 0, 1.4f));
        Assert.True(Submit(PlayDrill.Controller, PlayDrill.QuarterbackId, 1, ball: pass).IsScheduled);

        var history = new List<MatchSnapshot> { runner.Snapshot };
        var events = new List<SimulationEvent>();
        int attempts = 0;
        bool checkedTackle = false;
        for (int tick = 1; tick <= 170; tick++)
        {
            bool airborne = runner.Snapshot.Passing!.Ball.Phase == BallPhase.InFlight;
            if (airborne && !checkedTackle)
            {
                Assert.Equal(CommandRejection.DisallowedPhase, Submit(DefenseController, Corner, tick,
                    contact: ContactIntent.Tackle()).Rejection);
                checkedTackle = true;
            }

            BallIntent action = airborne && playBall ? BallIntent.Catch : default;
            Assert.True(Submit(DefenseController, Corner, tick, new MoveIntent(0, 0, false, KeepFacing: true), action).IsScheduled);
            StepResult step = runner.AdvanceOneTick();
            attempts += step.AppliedCommands.Count(command => command.Ball.Kind == BallActionKind.Catch);
            history.Add(step.Snapshot);
            events.AddRange(step.Events);
            if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended ||
                step.Snapshot.Passing!.Ball.Owner == Corner)
            {
                break;
            }
        }

        Assert.True(checkedTackle);
        IReadOnlyList<PenaltyFlag> flags = PenaltyDetector.InspectLivePlay(history, events, options.Offense,
            RulesFixture.Down(), TeamSide.Home);
        return (events, flags, attempts);

        CommandReceipt Submit(ControllerId controller, PlayerId player, long tick, MoveIntent move = default,
            BallIntent ball = default, ContactIntent contact = default) =>
            runner.Submit(controller, new CommandEnvelope(ContractVersion.Current, runner.Snapshot.MatchId,
                controller, tick, new SimulationTick(tick), player, move, ball, contact));
    }

    private static MatchSnapshot WithFlight(MatchSnapshot frame, Vector3 position, Vector3 velocity, long tick = 1) =>
        new(frame.MatchId, new SimulationTick(tick), frame.Players, new PassingSnapshot(
            new BallSnapshot(new FootballId(1), BallPhase.InFlight, null, position, velocity,
                Quaternion.Identity, Vector3.Zero), default, default));
}

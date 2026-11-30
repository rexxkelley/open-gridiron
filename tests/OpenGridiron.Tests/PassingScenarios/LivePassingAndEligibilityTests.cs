// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingScenarios;

/// <summary>
/// Authoritative simulation tests for live receiver selection, lob/touch/bullet profiles,
/// bounded directional pass lead, moving throws, rule-aware throwaways, and forward-pass eligibility
/// transitions across rollout, LOS crossing (+1 and -1), retreat, and next snap (#26, #27).
/// </summary>
public sealed class LivePassingAndEligibilityTests
{
    private static readonly string PlaysRoot = FindPlaysRoot();
    private static readonly ControllerId OffenseController = new(1);
    private static readonly PlayerId QuarterbackId = new(1);

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void EveryEligibleReceiver_CanBeSelectedAndTargetedAcrossRepeatedSnaps(int attackSign)
    {
        PlayOptions options = FullFieldOptions("empty-choice", "cover2", CoverageShell.Cover2, attackSign, seed: 101);
        IReadOnlyList<PlayerId> eligible = ForwardPassEligibility.EligibleReceivers(options);
        Assert.Equal(5, eligible.Count);

        var releasedAims = new List<Vector3>(eligible.Count);
        foreach (PlayerId receiver in eligible)
        {
            using MatchRunner runner = PlayDrill.Create(options);
            var commands = new CommandDriver(runner);

            // Let routes step off the line for a few ticks before releasing to this receiver.
            for (int i = 0; i < 18; i++)
            {
                runner.AdvanceOneTick();
            }

            CommandReceipt receipt = commands.Submit(OffenseController, QuarterbackId, default,
                new BallIntent(BallActionKind.Pass, receiver, PassStyle.Touch));
            Assert.True(receipt.IsScheduled,
                $"Eligible receiver P{receiver.Value} (attackSign={attackSign}) was rejected: {receipt.Rejection}.");

            PassDiagnostics? released = AdvanceUntilPassReleased(runner);
            Assert.NotNull(released);
            Assert.Equal(receiver, released!.Value.Target);
            Assert.True(released.Value.ReleaseVelocityMetersPerSecond.Length() > 5f);
            releasedAims.Add(released.Value.AimMeters);
        }

        // Targeting five distinct receivers must produce distinct aim points (no hidden bias to primary route).
        int distinctTargets = releasedAims
            .Select(static aim => (MathF.Round(aim.X, 1), MathF.Round(aim.Y, 1)))
            .Distinct()
            .Count();
        Assert.True(distinctTargets >= 4,
            $"Expected distinct aim points across all 5 receivers, got {distinctTargets}.");
    }

    [Fact]
    public void IneligibleReceivers_LinemenDefendersAndCoveredSlotsAreRejectedByAuthority()
    {
        // On full-field shotgun-slants, slot 6 (Center, P7) is a lineman, P12 is a defender,
        // and slot 4 (TE, P5) is covered on the line of scrimmage by slot 3.
        PlayOptions options = FullFieldOptions("shotgun-slants", "cover1", CoverageShell.Man, attackSign: 1, seed: 42);
        using MatchRunner runner = PlayDrill.Create(options);
        var commands = new CommandDriver(runner);

        PlayerId[] ineligible = [new(7), new(12), new(5), QuarterbackId];
        foreach (PlayerId target in ineligible)
        {
            Assert.False(ForwardPassEligibility.IsEligibleReceiver(options, target));
            CommandReceipt receipt = commands.Submit(OffenseController, QuarterbackId, default,
                new BallIntent(BallActionKind.Pass, target, PassStyle.Touch));
            Assert.False(receipt.IsScheduled, $"Ineligible target P{target.Value} must be rejected.");
            Assert.Equal(CommandRejection.DisallowedPhase, receipt.Rejection);
        }
    }

    [Fact]
    public void ThrowProfiles_LobTouchBulletProduceDistinctArcsSpeedsAndFlightTimes()
    {
        PlayOptions options = FullFieldOptions("empty-choice", "cover3", CoverageShell.Cover3, attackSign: 1, seed: 77);
        PlayerId deepTarget = ForwardPassEligibility.EligibleReceivers(options)[2];

        ThrowMeasurement bullet = MeasureThrow(options, deepTarget, PassStyle.Bullet);
        ThrowMeasurement touch = MeasureThrow(options, deepTarget, PassStyle.Touch);
        ThrowMeasurement lob = MeasureThrow(options, deepTarget, PassStyle.Lob);

        Assert.Equal(PassStyle.Bullet, bullet.Style);
        Assert.Equal(PassStyle.Touch, touch.Style);
        Assert.Equal(PassStyle.Lob, lob.Style);

        // Distinct launch elevation angles: Bullet < Touch < Lob.
        Assert.True(bullet.ElevationRadians + 0.04f < touch.ElevationRadians,
            $"Bullet elevation ({bullet.ElevationRadians:F3} rad) must be flatter than Touch ({touch.ElevationRadians:F3} rad).");
        Assert.True(touch.ElevationRadians + 0.05f < lob.ElevationRadians,
            $"Touch elevation ({touch.ElevationRadians:F3} rad) must be flatter than Lob ({lob.ElevationRadians:F3} rad).");

        // Distinct peak apex heights during flight: Bullet < Touch < Lob.
        Assert.True(bullet.PeakHeightMeters + 0.25f < touch.PeakHeightMeters,
            $"Bullet apex ({bullet.PeakHeightMeters:F2} m) must be lower than Touch ({touch.PeakHeightMeters:F2} m).");
        Assert.True(touch.PeakHeightMeters + 0.50f < lob.PeakHeightMeters,
            $"Touch apex ({touch.PeakHeightMeters:F2} m) must be lower than Lob ({lob.PeakHeightMeters:F2} m).");

        // Distinct flight times: Bullet < Touch < Lob.
        Assert.True(bullet.FlightSeconds + 0.06f < touch.FlightSeconds,
            $"Bullet flight ({bullet.FlightSeconds:F2} s) must be faster than Touch ({touch.FlightSeconds:F2} s).");
        Assert.True(touch.FlightSeconds + 0.12f < lob.FlightSeconds,
            $"Touch flight ({touch.FlightSeconds:F2} s) must be faster than Lob ({lob.FlightSeconds:F2} s).");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void DirectionalPassLead_ShiftsSidelineAimAndRejectsOutOfBoundsLead(int attackSign)
    {
        PlayOptions options = FullFieldOptions("empty-choice", "cover2", CoverageShell.Cover2, attackSign, seed: 55);
        PlayerId target = ForwardPassEligibility.EligibleReceivers(options)[1];
        Vector2 sidelineLead = new(attackSign * 1.4f, attackSign * -2.2f);

        PassDiagnostics neutral = ReleaseWithLead(options, target, default);
        PassDiagnostics led = ReleaseWithLead(options, target, sidelineLead);

        Assert.True((led.AimMeters.X - neutral.AimMeters.X) * attackSign > 0.7f,
            $"Upfield lead did not advance aim in attackSign={attackSign}: neutral={neutral.AimMeters}, led={led.AimMeters}.");
        Assert.True((led.AimMeters.Y - neutral.AimMeters.Y) * attackSign < -1.0f,
            $"Sideline lead did not shift aim laterally in attackSign={attackSign}: neutral={neutral.AimMeters}, led={led.AimMeters}.");

        // Oversized placement beyond the 4 m contract cap is rejected as Malformed.
        using MatchRunner runner = PlayDrill.Create(options);
        var commands = new CommandDriver(runner);
        CommandReceipt malformed = commands.Submit(OffenseController, QuarterbackId, default,
            new BallIntent(BallActionKind.Pass, target, PassStyle.Touch, PlacementMeters: new Vector2(5f, 0f)));
        Assert.Equal(CommandRejection.Malformed, malformed.Rejection);
    }

    [Fact]
    public void MovingThrow_RolloutBehindLosIsAllowedAndCarriesDispersionPenaltyVsPlanted()
    {
        // 1. Live rollout behind LOS stays pass-eligible and releases cleanly on the run.
        PlayOptions options = FullFieldOptions("empty-choice", "cover4-prevent", CoverageShell.Cover3, attackSign: 1, seed: 42);
        PlayerId target = ForwardPassEligibility.EligibleReceivers(options)[1];
        using MatchRunner runner = PlayDrill.Create(options);
        var commands = new CommandDriver(runner);

        for (int i = 0; i < 95; i++)
        {
            CommandReceipt move = commands.Submit(OffenseController, QuarterbackId,
                new MoveIntent(-0.20f, 1.0f, Sprint: true));
            Assert.True(move.IsScheduled);
            runner.AdvanceOneTick();
            if (ForwardPassEligibility.Evaluate(options, runner.Snapshot).OutsideTackleBox &&
                runner.Snapshot.Players[0].VelocityMetersPerSecond.Length() > 4.0f)
            {
                break;
            }
        }

        ForwardPassState rolloutState = ForwardPassEligibility.Evaluate(options, runner.Snapshot);
        Assert.True(rolloutState.CanThrowForwardPass, "Rollout behind LOS must remain forward-pass eligible.");
        Assert.True(rolloutState.OutsideTackleBox, "Sustained lateral rollout must exit the tackle box.");
        Assert.True(runner.Snapshot.Players[0].VelocityMetersPerSecond.Length() > 4.0f,
            "QB should be moving at speed during rollout throw.");

        CommandReceipt movingPass = commands.Submit(OffenseController, QuarterbackId,
            new MoveIntent(0f, 1.0f, Sprint: true),
            new BallIntent(BallActionKind.Pass, target, PassStyle.Bullet));
        Assert.True(movingPass.IsScheduled, $"Moving rollout throw behind LOS was rejected: {movingPass.Rejection}.");
        PassDiagnostics? released = AdvanceUntilPassReleased(runner);
        Assert.NotNull(released);

        // 2. Across seeded samples, moving on the run increases angular dispersion vs planted feet.
        float plantedError = MeanReleaseError(moving: false);
        float movingError = MeanReleaseError(moving: true);
        Assert.True(movingError > plantedError * 1.6f,
            $"Moving throw error ({movingError:F4} rad) must meaningfully exceed planted feet ({plantedError:F4} rad).");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void RuleAwareThrowaway_LegalOutsideTackleBoxPastLos_RejectedInsidePocketOrShortOfLos(int attackSign)
    {
        PlayOptions options = FullFieldOptions("empty-choice", "cover4-prevent", CoverageShell.Cover3, attackSign, seed: 88);

        // 1. Inside the tackle box (pocket) with no eligible receiver in area -> rejected (intentional grounding).
        using (MatchRunner pocketRunner = PlayDrill.Create(options))
        {
            var commands = new CommandDriver(pocketRunner);
            BallIntent pocketThrowaway = ForwardPassEligibility.BuildThrowawayIntent(options, pocketRunner.Snapshot)!.Value;
            ThrowawayLegality legality = ForwardPassEligibility.EvaluateThrowaway(options, pocketRunner.Snapshot, pocketThrowaway);
            Assert.Equal(ThrowawayLegality.IllegalInsideTackleBoxNoReceiver, legality);

            CommandReceipt rejected = commands.Submit(OffenseController, QuarterbackId, default, pocketThrowaway);
            Assert.False(rejected.IsScheduled, "Throwaway inside the tackle box without a nearby receiver must be rejected.");
            Assert.Equal(CommandRejection.DisallowedPhase, rejected.Rejection);
        }

        // 2. Roll out outside the tackle box behind LOS -> short-of-LOS throwaway is rejected, past-LOS throwaway succeeds and sails OOB.
        using (MatchRunner rolloutRunner = PlayDrill.Create(options))
        {
            var commands = new CommandDriver(rolloutRunner);
            for (int tick = 0; tick < 110; tick++)
            {
                // Roll laterally out of the tackle box while staying behind LOS.
                CommandReceipt move = commands.Submit(OffenseController, QuarterbackId,
                    new MoveIntent(-0.20f * attackSign, 1.0f * attackSign, Sprint: true));
                Assert.True(move.IsScheduled);
                rolloutRunner.AdvanceOneTick();
                if (ForwardPassEligibility.Evaluate(options, rolloutRunner.Snapshot).OutsideTackleBox)
                {
                    break;
                }
            }

            ForwardPassState state = ForwardPassEligibility.Evaluate(options, rolloutRunner.Snapshot);
            Assert.True(state.CanThrowForwardPass && state.OutsideTackleBox && state.BehindLineOfScrimmage,
                $"Expected QB outside tackle box behind LOS (attackSign={attackSign}); got {state}.");

            // Short of LOS throwaway -> illegal (must reach LOS).
            float los = options.LineOfScrimmageXMeters;
            var shortTarget = new Vector3(los - attackSign * 4f, attackSign * 24.0f, 1.5f);
            var shortThrowaway = new BallIntent(BallActionKind.Pass, null, PassStyle.Bullet,
                new Vector2(0f, attackSign * 2.0f), shortTarget);
            Assert.Equal(ThrowawayLegality.IllegalShortOfLineOfScrimmage,
                ForwardPassEligibility.EvaluateThrowaway(options, rolloutRunner.Snapshot, shortThrowaway));
            CommandReceipt shortRejected = commands.Submit(OffenseController, QuarterbackId, default, shortThrowaway);
            Assert.Equal(CommandRejection.DisallowedPhase, shortRejected.Rejection);

            // Legal outside-the-tackle-box throwaway past LOS toward sideline -> admitted and sails out of bounds.
            BallIntent legalThrowaway = ForwardPassEligibility.BuildThrowawayIntent(options, rolloutRunner.Snapshot)!.Value;
            Assert.Equal(ThrowawayLegality.LegalOutsideTackleBox,
                ForwardPassEligibility.EvaluateThrowaway(options, rolloutRunner.Snapshot, legalThrowaway));
            CommandReceipt legalReceipt = commands.Submit(OffenseController, QuarterbackId, default, legalThrowaway);
            Assert.True(legalReceipt.IsScheduled, $"Legal pressure throwaway was rejected: {legalReceipt.Rejection}.");

            bool released = false;
            bool outOfBounds = false;
            for (int tick = 0; tick < 240; tick++)
            {
                StepResult step = rolloutRunner.AdvanceOneTick();
                released |= step.Events.Any(static e => e.Kind == SimulationEventKind.PassReleased);
                outOfBounds |= step.Events.Any(static e => e.Kind == SimulationEventKind.BallOut);
                if (step.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
                {
                    break;
                }
            }

            Assert.True(released, "Legal outside-tackle-box throwaway must release.");
            Assert.True(outOfBounds || rolloutRunner.Snapshot.Passing?.Diagnostics.Outcome is PassOutcome.OutOfBounds or PassOutcome.Incomplete,
                $"Throwaway should end out of bounds or incomplete; got {rolloutRunner.Snapshot.Passing?.Diagnostics.Outcome}.");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void ForwardPassEligibility_TransitionsOnLosCrossingInBothDirections_StaysClearedOnRetreat_AndResetsNextSnap(int attackSign)
    {
        // Verticals leave no flat route under the rollout, so no matched flat defender is waiting when the scripted
        // quarterback steps past the line; this test is about eligibility, not pursuit.
        PlayOptions options = FullFieldOptions("shotgun-verticals", "cover4-prevent", CoverageShell.Cover3, attackSign, seed: 63);
        PlayDefinition prevent = options.Defense;
        options = options with
        {
            Defense = prevent with
            {
                Slots = [.. prevent.Slots.Select(slot => slot with
                    { AlignmentMeters = slot.AlignmentMeters + new Vector2(15f, 0f) })],
                Assignments = [.. prevent.Assignments.Select(row => row with
                    { Kind = AssignmentKind.ZoneCover, ZoneCenter = new Vector2(25f, row.ZoneCenter.Y) })]
            }
        };
        PlayerId target = ForwardPassEligibility.EligibleReceivers(options)[0];

        using (MatchRunner runner = PlayDrill.Create(options))
        {
            var commands = new CommandDriver(runner);

            // Initially behind LOS -> pass-eligible.
            ForwardPassState initial = ForwardPassEligibility.Evaluate(options, runner.Snapshot);
            Assert.True(initial.CanThrowForwardPass);
            Assert.False(initial.IsQuarterbackRunner);

            // Bootleg rollout behind LOS (outside the tackle box) -> remains pass-eligible.
            for (int tick = 0; tick < 120; tick++)
            {
                Assert.True(commands.Submit(OffenseController, QuarterbackId,
                    new MoveIntent(-0.08f * attackSign, -0.85f * attackSign, Sprint: false)).IsScheduled);
                runner.AdvanceOneTick();
                ForwardPassState check = ForwardPassEligibility.Evaluate(options, runner.Snapshot);
                if (check.OutsideTackleBox && check.BehindLineOfScrimmage)
                {
                    break;
                }
            }

            ForwardPassState rollout = ForwardPassEligibility.Evaluate(options, runner.Snapshot);
            Assert.True(rollout.CanThrowForwardPass && rollout.OutsideTackleBox && rollout.BehindLineOfScrimmage,
                $"Rollout behind LOS must remain pass-eligible (attackSign={attackSign}); got {rollout}.");

            // Step across the LOS in attackSign direction at controlled speed until QB crosses.
            bool crossed = false;
            for (int tick = 0; tick < 180 && !crossed; tick++)
            {
                if (runner.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
                {
                    break;
                }

                Assert.True(commands.Submit(OffenseController, QuarterbackId,
                    new MoveIntent(0.65f * attackSign, -0.15f * attackSign, Sprint: false)).IsScheduled);
                runner.AdvanceOneTick();
                if (ForwardPassEligibility.HasQuarterbackCrossedLineOfScrimmage(options, runner.Snapshot.Players[0]))
                {
                    crossed = true;
                }
            }

            Assert.True(crossed,
                $"QB never crossed LOS in attackSign={attackSign} (ended={runner.Snapshot.Contact?.Diagnostics?.RepState}, pos={runner.Snapshot.Players[0].PositionMeters}, los={options.LineOfScrimmageXMeters}).");

            // Immediately upon crossing LOS: ineligible to pass, QB is a runner, and pass commands are rejected!
            ForwardPassState afterCross = ForwardPassEligibility.Evaluate(options, runner.Snapshot);
            Assert.False(afterCross.CanThrowForwardPass);
            Assert.True(afterCross.IsQuarterbackRunner);
            Assert.Equal(ForwardPassIneligibilityReason.PastLineOfScrimmage, afterCross.Reason);
            Assert.Equal(DecisionTrace.Scramble, runner.Snapshot.Intelligence?.BallDecision);

            CommandReceipt illegalPass = commands.Submit(OffenseController, QuarterbackId,
                new MoveIntent(1.0f * attackSign, 0f, Sprint: true),
                new BallIntent(BallActionKind.Pass, target, PassStyle.Touch));
            Assert.Equal(CommandRejection.DisallowedPhase, illegalPass.Rejection);

            // Retreat back behind the LOS -> eligibility must remain cleared and passes still rejected!
            bool retreatedBehindLos = false;
            for (int tick = 0; tick < 120 && !retreatedBehindLos; tick++)
            {
                if (runner.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
                {
                    break;
                }

                Assert.True(commands.Submit(OffenseController, QuarterbackId,
                    new MoveIntent(-1.0f * attackSign, 0f, Sprint: true)).IsScheduled);
                runner.AdvanceOneTick();
                if (!ForwardPassEligibility.HasQuarterbackCrossedLineOfScrimmage(options, runner.Snapshot.Players[0]))
                {
                    retreatedBehindLos = true;
                }
            }

            Assert.True(retreatedBehindLos,
                $"QB did not retreat behind LOS in attackSign={attackSign} (ended={runner.Snapshot.Contact?.Diagnostics?.RepState}, pos={runner.Snapshot.Players[0].PositionMeters}, los={options.LineOfScrimmageXMeters}).");
            ForwardPassState retreated = ForwardPassEligibility.Evaluate(options, runner.Snapshot);
            Assert.True(retreated.BehindLineOfScrimmage);
            Assert.False(retreated.CanThrowForwardPass);
            Assert.True(retreated.IsQuarterbackRunner);
            Assert.Equal(ForwardPassIneligibilityReason.PreviouslyCrossedLineOfScrimmage, retreated.Reason);

            CommandReceipt postRetreatPass = commands.Submit(OffenseController, QuarterbackId, default,
                new BallIntent(BallActionKind.Pass, target, PassStyle.Touch));
            Assert.Equal(CommandRejection.DisallowedPhase, postRetreatPass.Rejection);
        }

        // Next snap cleanly restores forward-pass eligibility.
        using (MatchRunner nextSnap = PlayDrill.Create(options with { Seed = options.Seed + 1 }))
        {
            ForwardPassState fresh = ForwardPassEligibility.Evaluate(options with { Seed = options.Seed + 1 }, nextSnap.Snapshot);
            Assert.True(fresh.CanThrowForwardPass);
            Assert.False(fresh.IsQuarterbackRunner);
            Assert.Equal(ForwardPassIneligibilityReason.None, fresh.Reason);
        }
    }

    private static ThrowMeasurement MeasureThrow(PlayOptions options, PlayerId target, PassStyle style)
    {
        using MatchRunner runner = PlayDrill.Create(options);
        var commands = new CommandDriver(runner);
        for (int i = 0; i < 30; i++)
        {
            runner.AdvanceOneTick();
        }

        CommandReceipt receipt = commands.Submit(OffenseController, QuarterbackId, default,
            new BallIntent(BallActionKind.Pass, target, style));
        Assert.True(receipt.IsScheduled, $"Failed to schedule {style} pass: {receipt.Rejection}.");

        bool released = false;
        Vector3 releaseVelocity = default;
        float peakHeight = 0f;
        float flightSeconds = 0f;
        for (int tick = 0; tick < 300; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            PassingSnapshot? passing = step.Snapshot.Passing;
            if (!released && step.Events.Any(static e => e.Kind == SimulationEventKind.PassReleased))
            {
                released = true;
                releaseVelocity = passing!.Diagnostics.ReleaseVelocityMetersPerSecond;
                peakHeight = passing.Ball.PositionMeters.Z;
            }
            else if (released && passing is not null)
            {
                peakHeight = MathF.Max(peakHeight, passing.Ball.PositionMeters.Z);
                if (passing.Ball.Phase != BallPhase.InFlight)
                {
                    flightSeconds = passing.Diagnostics.FlightSeconds;
                    break;
                }
            }
        }

        Assert.True(released, $"{style} pass never released.");
        Assert.True(flightSeconds > 0f, $"{style} pass recorded zero flight time.");
        float horizontal = MathF.Sqrt(releaseVelocity.X * releaseVelocity.X + releaseVelocity.Y * releaseVelocity.Y);
        float elevation = MathF.Atan2(releaseVelocity.Z, horizontal);
        return new ThrowMeasurement(style, releaseVelocity.Length(), elevation, peakHeight, flightSeconds);
    }

    private static PassDiagnostics ReleaseWithLead(PlayOptions options, PlayerId target, Vector2 lead)
    {
        using MatchRunner runner = PlayDrill.Create(options);
        var commands = new CommandDriver(runner);
        for (int i = 0; i < 20; i++)
        {
            runner.AdvanceOneTick();
        }

        CommandReceipt receipt = commands.Submit(OffenseController, QuarterbackId, default,
            new BallIntent(BallActionKind.Pass, target, PassStyle.Touch, lead));
        Assert.True(receipt.IsScheduled, $"Lead pass was rejected: {receipt.Rejection}.");
        PassDiagnostics? released = AdvanceUntilPassReleased(runner);
        Assert.NotNull(released);
        return released!.Value;
    }

    private static PassDiagnostics? AdvanceUntilPassReleased(MatchRunner runner)
    {
        for (int tick = 0; tick < 120; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            if (step.Events.Any(static e => e.Kind == SimulationEventKind.PassReleased))
            {
                return step.Snapshot.Passing!.Diagnostics;
            }

            if (step.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        return null;
    }

    private static float MeanReleaseError(bool moving)
    {
        Vector3 releasePoint = new(0f, 0f, 1.8f);
        Vector3 target = new(24f, 4f, 1.35f);
        var qb = new PlayerSnapshot(
            new EntityId(1), QuarterbackId, new TeamId(1),
            Vector3.Zero,
            moving ? new Vector3(1.5f, 6.5f, 0f) : Vector3.Zero,
            moving ? 1.1f : 0.0);
        var skill = QuarterbackAttributes.Reference;
        var bounds = new Vector2(60f, 36f);
        float total = 0f;
        const int samples = 48;
        for (ulong seed = 1; seed <= samples; seed++)
        {
            var rng = new SplitMix64(seed);
            ThrowPlan plan = Quarterback.Plan(qb, releasePoint, null, target, default, PassStyle.Bullet, 0f,
                skill, FootballProperties.Reference, bounds, 1f / 60f, ref rng);
            Vector2 aimed = Vector2.Normalize(new Vector2(plan.Aim.X - releasePoint.X, plan.Aim.Y - releasePoint.Y));
            Vector2 actual = Vector2.Normalize(new Vector2(plan.Velocity.X, plan.Velocity.Y));
            total += MathF.Acos(Math.Clamp(Vector2.Dot(aimed, actual), -1f, 1f));
        }

        return total / samples;
    }

    private static PlayOptions FullFieldOptions(string offenseId, string defenseId, CoverageShell shell,
        int attackSign, ulong seed)
    {
        PlayDefinition offense = PlaybookLoader.LoadFile(Path.Combine(PlaysRoot, offenseId + ".offense.json"));
        PlayDefinition defense = PlaybookLoader.LoadFile(Path.Combine(PlaysRoot, defenseId + ".defense.json"));
        float los = -18.288f * attackSign; // Own 30-yard line in either attack direction
        return new PlayOptions(offense, defense, shell, seed, ScriptedQuarterback: false,
            LineOfScrimmageXMeters: los, AttackSign: attackSign, FullField: true);
    }

    private static string FindPlaysRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "OpenGridiron.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "content", "base", "plays");
    }

    private readonly record struct ThrowMeasurement(
        PassStyle Style, float SpeedMetersPerSecond, float ElevationRadians, float PeakHeightMeters, float FlightSeconds);

    private sealed class CommandDriver(MatchRunner runner)
    {
        private readonly Dictionary<ControllerId, long> _sequences = [];

        public CommandReceipt Submit(ControllerId controller, PlayerId player, MoveIntent intent,
            BallIntent ball = default, ContactIntent contact = default)
        {
            _sequences.TryGetValue(controller, out long sequence);
            var command = new CommandEnvelope(ContractVersion.Current, runner.Metadata.MatchId, controller,
                checked(sequence + 1), new SimulationTick(checked(runner.Snapshot.Tick.Value + 1)),
                player, intent, ball, contact);
            CommandReceipt receipt = runner.Submit(controller, command);
            if (receipt.IsScheduled)
            {
                _sequences[controller] = command.Sequence;
            }

            return receipt;
        }
    }
}

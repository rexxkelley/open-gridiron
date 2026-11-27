// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlay;

/// <summary>
/// Authoritative gameplay-feel regression tests. Every scenario drives the production <see cref="PlayDrill"/>
/// authority through <see cref="MatchRunner"/> with the same typed commands and fixed-tick path the client uses;
/// no test reads or writes presentation state.
/// </summary>
public sealed class GameplayFeelTests
{
    private static readonly string PlaysRoot = FindPlaysRoot();
    private static readonly ControllerId ControllerOne = new(1);
    private static readonly ControllerId ControllerTwo = new(2);
    private static readonly PlayerId QuarterbackId = new(1);
    private static readonly PlayerId RunningBackId = new(2);

    [Theory]
    [InlineData(PassStyle.Bullet)]
    [InlineData(PassStyle.Touch)]
    [InlineData(PassStyle.Lob)]
    public void ManualQuarterback_PassStylesBulletTouchLobAndDirectionalPlacementAreHonored(PassStyle style)
    {
        var placement = new Vector2(1.5f, -1.2f);
        PassDiagnostics baseline = ReleaseManualPass(style, default);
        PassDiagnostics placed = ReleaseManualPass(style, placement);

        Assert.Equal(style, baseline.Style);
        Assert.Equal(style, placed.Style);
        Assert.NotEqual(default, placed.Target);

        // The requested placement is applied in field axes: right/forward of the nominal landing.
        float aimLongitudinal = placed.AimMeters.X - baseline.AimMeters.X;
        float aimLateral = placed.AimMeters.Y - baseline.AimMeters.Y;
        Assert.True(aimLongitudinal > 0.8f,
            $"Placement did not move the aim downfield: baseline {baseline.AimMeters}, placed {placed.AimMeters}.");
        Assert.True(aimLateral < -0.6f,
            $"Placement did not move the aim laterally: baseline {baseline.AimMeters}, placed {placed.AimMeters}.");

        float landingLongitudinal = placed.PredictedLandingMeters.X - baseline.PredictedLandingMeters.X;
        float landingLateral = placed.PredictedLandingMeters.Y - baseline.PredictedLandingMeters.Y;
        Assert.True(landingLongitudinal > 0.5f,
            $"Placement did not shift the predicted landing downfield: baseline {baseline.PredictedLandingMeters}, placed {placed.PredictedLandingMeters}.");
        Assert.True(landingLateral < -0.3f,
            $"Placement did not shift the predicted landing laterally: baseline {baseline.PredictedLandingMeters}, placed {placed.PredictedLandingMeters}.");
    }

    [Fact]
    public void ManualQuarterback_PocketKeepFacingPreservesDownfieldHeadingWhileSprintFlipsHips()
    {
        PlayOptions options = Options("shotgun-slants", "cover2", CoverageShell.Cover2);
        using MatchRunner runner = PlayDrill.Create(options);
        var commands = new Commands(runner);

        // A back-and-lateral pocket slide with KeepFacing never turns the torso away from +X.
        for (int tick = 0; tick < 8; tick++)
        {
            CommandReceipt receipt = commands.Submit(ControllerOne, QuarterbackId,
                new MoveIntent(-0.5f, 0.45f, Sprint: false, KeepFacing: true));
            Assert.True(receipt.IsScheduled, $"Pocket movement was rejected: {receipt.Rejection}.");
            runner.AdvanceOneTick();
            Assert.Equal(0, runner.Snapshot.Players[0].HeadingRadians, 6);
        }

        // A forward/lateral sprint without the facing lock turns the hips toward the movement direction.
        float movementHeading = MathF.Atan2(0.4f, 0.9f);
        double previousHeading = 0;
        for (int tick = 0; tick < 10; tick++)
        {
            CommandReceipt receipt = commands.Submit(ControllerOne, QuarterbackId,
                new MoveIntent(0.9f, 0.4f, Sprint: true, KeepFacing: false));
            Assert.True(receipt.IsScheduled, $"Sprint movement was rejected: {receipt.Rejection}.");
            runner.AdvanceOneTick();
            double headingNow = runner.Snapshot.Players[0].HeadingRadians;
            Assert.InRange(headingNow - previousHeading, 0, 0.2);
            previousHeading = headingNow;
        }

        double heading = runner.Snapshot.Players[0].HeadingRadians;
        Assert.True(heading > 0.1,
            $"The sprint did not begin turning the quarterback toward the movement direction: {heading} rad.");
        Assert.True(heading <= movementHeading + 0.05,
            $"The quarterback over-rotated past the movement direction: {heading} rad vs {movementHeading} rad.");
        Assert.True(runner.Snapshot.Players[0].VelocityMetersPerSecond.X > 0f,
            "The quarterback should move downfield when sprinting with a forward axis.");
    }

    [Fact]
    public void ManualHandoffPlay_HandoffTransfersPossessionAndAllowsImmediateRunningBackControlWithProtectBall()
    {
        PlayOptions options = Options("shotgun-inside-zone", "cover2", CoverageShell.Cover2);
        using MatchRunner runner = PlayDrill.Create(options);
        var commands = new Commands(runner);
        StepResult handoff = default!;
        bool handed = false;
        for (int tick = 0; tick < 24 && !handed; tick++)
        {
            MatchSnapshot snapshot = runner.Snapshot;
            float separation = Vector3.Distance(snapshot.Players[0].PositionMeters,
                snapshot.Players[1].PositionMeters);
            if (snapshot.Tick.Value >= 8 && separation <= 2.7f)
            {
                CommandReceipt receipt = commands.Submit(ControllerOne, QuarterbackId, default,
                    BallIntent.Handoff(RunningBackId));
                Assert.True(receipt.IsScheduled, $"The handoff was rejected: {receipt.Rejection}.");
                handoff = runner.AdvanceOneTick();
                handed = true;
                break;
            }

            runner.AdvanceOneTick();
        }

        Assert.True(handed, "The running back never reached handoff range by tick 24.");
        Assert.InRange(handoff.Snapshot.Tick.Value, 8, 16);
        Assert.Contains(handoff.Events, static fact => fact.Kind == SimulationEventKind.HandoffCompleted &&
            fact.PlayerId == RunningBackId);
        Assert.Contains(handoff.Events, static fact => fact.Kind == SimulationEventKind.PossessionAcquired &&
            fact.PlayerId == RunningBackId);
        Assert.Equal(RunningBackId, handoff.Snapshot.Passing!.Ball.Owner);

        // The very next tick switches control to the new carrier and admits protect-ball with movement.
        CommandReceipt protect = commands.Submit(ControllerOne, RunningBackId,
            new MoveIntent(0.7f, 0.2f, Sprint: true), default, ContactIntent.ProtectBall());
        Assert.True(protect.IsScheduled, $"The first running-back command was rejected: {protect.Rejection}.");
        StepResult carried = runner.AdvanceOneTick();
        Assert.Contains(carried.AppliedCommands, static command =>
            command.PlayerId.Value == 2 && command.Intent == new MoveIntent(0.7f, 0.2f, true) &&
            command.Contact.Kind == ContactActionKind.ProtectBall);
        Assert.Contains(carried.Events, static fact => fact.Kind == SimulationEventKind.MovementIntentApplied &&
            fact.PlayerId.Value == 2);
        Assert.Equal(RunningBackId, carried.Snapshot.Passing!.Ball.Owner);
    }

    [Fact]
    public void ManualDefense_EngagedDefenderCanSubmitShedAndSwitchCleanlyToAnotherDefender()
    {
        PlayOptions options = Options("shotgun-slants", "cover1", CoverageShell.Man);
        using MatchRunner runner = PlayDrill.Create(options);
        var commands = new Commands(runner);
        EngagementSnapshot engagement = default;
        bool found = false;
        for (int tick = 0; tick < 60 && !found; tick++)
        {
            ContactSnapshot contact = runner.Snapshot.Contact!;
            foreach (EngagementSnapshot candidate in contact.Engagements)
            {
                if (candidate.Defender.Value is >= 12 and <= 15)
                {
                    engagement = candidate;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                runner.AdvanceOneTick();
            }
        }

        Assert.True(found, "No defensive lineman engaged within 60 ticks.");
        PlayerId defender = engagement.Defender;
        Assert.Equal(ContactStatus.Engaged, runner.Snapshot.Contact!.Players[defender.Value - 1].Status);

        CommandReceipt shed = commands.Submit(ControllerTwo, defender, default, default,
            ContactIntent.Shed(0.85f));
        Assert.True(shed.IsScheduled, $"The engaged defender's shed was rejected: {shed.Rejection}.");
        StepResult shedStep = runner.AdvanceOneTick();
        Assert.Contains(shedStep.AppliedCommands, command =>
            command.PlayerId == defender && command.Contact.Kind == ContactActionKind.Shed);

        long rejections = runner.GetDiagnostics().RejectedSubmissions +
            runner.GetDiagnostics().ExecutionRejectedCommands;
        PlayerId replacement = new(16);
        for (int tick = 0; tick < 4; tick++)
        {
            CommandReceipt move = commands.Submit(ControllerTwo, replacement,
                new MoveIntent(0.2f, -0.3f, Sprint: false));
            Assert.True(move.IsScheduled, $"Controller 2 could not drive {replacement.Value}: {move.Rejection}.");
            StepResult step = runner.AdvanceOneTick();
            Assert.Contains(step.AppliedCommands, command => command.PlayerId == replacement);
        }

        Assert.Equal(rejections, runner.GetDiagnostics().RejectedSubmissions +
            runner.GetDiagnostics().ExecutionRejectedCommands);
    }

    [Fact]
    public void ManualDefense_OpenDefenderCanSubmitTackleIntentAndBringDownCarrier()
    {
        TackleRun first = RunTackleScenario();
        TackleRun second = RunTackleScenario();
        Assert.True(first.Downed, $"The carrier was never downed: {first.Detail}.");
        Assert.Equal(new PlayerId(18), first.Tackler);
        Assert.True(first.Attempted, $"The commanded defender never attempted a tackle: {first.Detail}.");
        Assert.True(first.Admitted, $"The tackle intent was rejected: {first.Detail}.");
        Assert.True(first.Applied, $"The admitted tackle never executed: {first.Detail}.");
        Assert.True(first.Tick < 480, $"The tackle run exceeded its bound: {first.Detail}.");
        Assert.Equal(first.Hash, second.Hash);
        Assert.Equal(first.Downed, second.Downed);
        Assert.Equal(first.Tackler, second.Tackler);
    }

    [Fact]
    public void ManualReceiverTakeover_ImmediateControlAfterCatchWithProtectBall()
    {
        for (ulong seed = 1000; seed <= 1025; seed++)
        {
            PlayOptions options = Options("shotgun-slants", "cover3", CoverageShell.Cover3, seed);
            using MatchRunner runner = PlayDrill.Create(options);
            var commands = new Commands(runner);
            PlayerId target = FirstEligible(options);
            CommandReceipt pass = commands.Submit(ControllerOne, QuarterbackId, default,
                new BallIntent(BallActionKind.Pass, target, PassStyle.Touch));
            Assert.True(pass.IsScheduled, $"Seed {seed} rejected the pass: {pass.Rejection}.");
            PlayerId catcher = default;
            bool caught = false;
            for (int tick = 0; tick < 300 && !caught; tick++)
            {
                StepResult step = runner.AdvanceOneTick();
                foreach (SimulationEvent fact in step.Events)
                {
                    if (fact.Kind == SimulationEventKind.CatchCompleted && fact.PlayerId.Value <= 11)
                    {
                        catcher = fact.PlayerId;
                        caught = true;
                        break;
                    }
                }

                if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
                {
                    break;
                }
            }

            if (!caught)
            {
                continue;
            }

            Assert.Equal(target, catcher);
            CommandReceipt takeover = commands.Submit(ControllerOne, catcher,
                new MoveIntent(0.6f, 0.3f, Sprint: true), default, ContactIntent.ProtectBall());
            Assert.True(takeover.IsScheduled,
                $"Seed {seed} rejected immediate receiver control: {takeover.Rejection}.");
            StepResult taken = runner.AdvanceOneTick();
            Assert.Contains(taken.AppliedCommands, command =>
                command.PlayerId == catcher && command.Contact.Kind == ContactActionKind.ProtectBall);
            Assert.Contains(taken.Events, fact => fact.Kind == SimulationEventKind.MovementIntentApplied &&
                fact.PlayerId == catcher);
            Assert.Equal(catcher, taken.Snapshot.Passing!.Ball.Owner);
            return;
        }

        Assert.Fail("No seed in 1000..1025 completed an offensive catch.");
    }

    private static PassDiagnostics ReleaseManualPass(PassStyle style, Vector2 placement)
    {
        PlayOptions options = Options("shotgun-slants", "cover2", CoverageShell.Cover2);
        using MatchRunner runner = PlayDrill.Create(options);
        var commands = new Commands(runner);
        PlayerId target = FirstEligible(options);
        CommandReceipt receipt = commands.Submit(ControllerOne, QuarterbackId, default,
            new BallIntent(BallActionKind.Pass, target, style, placement));
        Assert.True(receipt.IsScheduled, $"The {style} pass was rejected: {receipt.Rejection}.");
        for (int tick = 0; tick < 120; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            if (step.Events.Any(static fact => fact.Kind == SimulationEventKind.PassReleased))
            {
                return runner.Snapshot.Passing!.Diagnostics;
            }

            Assert.NotEqual(ContactRepState.Ended, step.Snapshot.Contact!.Diagnostics!.Value.RepState);
        }

        throw new InvalidOperationException($"The {style} pass never released.");
    }

    private static TackleRun RunTackleScenario()
    {
        PlayOptions options = Options("shotgun-qb-draw", "cover1", CoverageShell.Man);
        using MatchRunner runner = PlayDrill.Create(options);
        var commands = new Commands(runner);
        var defender = new PlayerId(18);
        var waypoint = new Vector2(1f, -10f);
        bool waypointReached = false;
        bool admitted = false;
        bool attempted = false;
        bool downed = false;
        float closest = float.MaxValue;
        bool engaged = false;
        bool applied = false;
        bool commandApplied = true;
        for (int tick = 0; tick < 480 && !downed; tick++)
        {
            MatchSnapshot snapshot = runner.Snapshot;
            PlayerSnapshot tackler = snapshot.Players[defender.Value - 1];
            PlayerSnapshot carrier = snapshot.Players[0];
            Vector2 tacklerPosition = new(tackler.PositionMeters.X, tackler.PositionMeters.Y);
            Vector2 carrierPosition = new(carrier.PositionMeters.X, carrier.PositionMeters.Y);
            float distance = Vector2.Distance(tacklerPosition, carrierPosition);
            closest = MathF.Min(closest, distance);
            bool inEngagement = snapshot.Contact!.Engagements.Any(entry => entry.Defender == defender);
            engaged |= inEngagement;
            Vector2 aim;
            if (waypointReached)
            {
                aim = carrierPosition;
            }
            else
            {
                Vector2 waypointOffset = waypoint - tacklerPosition;
                waypointReached = waypointOffset.Length() <= 1f;
                aim = waypointReached ? carrierPosition : waypoint;
            }

            Vector2 approach = aim - tacklerPosition;
            float approachDistance = approach.Length();
            var move = approachDistance > 0.01f
                ? new MoveIntent(approach.X / approachDistance, approach.Y / approachDistance, Sprint: true)
                : default;
            bool commit = distance <= 2.2f;
            ContactIntent contact = commit ? ContactIntent.Tackle()
                : inEngagement ? ContactIntent.Shed(0.85f)
                : default;
            CommandReceipt receipt = commands.Submit(ControllerTwo, defender, move, default, contact);
            Assert.True(receipt.IsScheduled, $"The defender command was rejected: {receipt.Rejection}.");
            admitted |= commit;
            StepResult step = runner.AdvanceOneTick();
            commandApplied &= step.AppliedCommands.Any(command => command.PlayerId == defender);
            applied |= step.AppliedCommands.Any(command =>
                command.PlayerId == defender && command.Contact.Kind == ContactActionKind.Tackle);
            foreach (SimulationEvent fact in step.Events)
            {
                if (fact.Kind == SimulationEventKind.TackleAttempted && fact.PlayerId == defender)
                {
                    attempted = true;
                }

                if (fact.Kind == SimulationEventKind.CarrierDowned)
                {
                    downed = true;
                }
            }

            if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        string detail = $"tick {runner.Snapshot.Tick.Value}, downed {downed}, attempted {attempted}, " +
            $"closest {closest}, engaged {engaged}, last tackle " +
            $"{runner.Snapshot.Contact?.Diagnostics?.LastTackleOutcome}, tackler " +
            $"{runner.Snapshot.Contact?.Diagnostics?.LastTackler?.Value}, " +
            $"carrier ({runner.Snapshot.Players[0].PositionMeters.X:F2}," +
            $"{runner.Snapshot.Players[0].PositionMeters.Y:F2}), defender " +
            $"({runner.Snapshot.Players[defender.Value - 1].PositionMeters.X:F2}," +
            $"{runner.Snapshot.Players[defender.Value - 1].PositionMeters.Y:F2}), applied {commandApplied}, " +
            $"appliedTackle {applied}, velocity " +
            $"{runner.Snapshot.Players[defender.Value - 1].VelocityMetersPerSecond.Length():F2}";
        return new TackleRun(admitted, applied, attempted, downed,
            runner.Snapshot.Contact?.Diagnostics?.LastTackler, runner.Snapshot.Tick.Value,
            runner.ComputeStateHash(), detail);
    }

    [Fact]
    public void ManualDefense_WithScriptedQuarterback_QuarterbackThrowsWhileController2DrivesDefender()
    {
        PlayOptions options = Options("shotgun-slants", "cover1", CoverageShell.Man, seed: 42,
            scriptedQuarterback: true);
        using MatchRunner runner = PlayDrill.Create(options);
        var commands = new Commands(runner);
        var defenseController = new ControllerId(2);
        var defender = new PlayerId(14);
        int appliedDefenderTicks = 0;
        bool passReleased = false;
        bool repEnded = false;

        for (int tick = 0; tick < 360 && !repEnded; tick++)
        {
            CommandReceipt receipt = commands.Submit(defenseController, defender,
                new MoveIntent(-1f, 0f, Sprint: true));
            Assert.True(receipt.IsScheduled, $"Expected DefenseController command to be admitted: {receipt.Rejection}");
            StepResult step = runner.AdvanceOneTick();
            if (step.AppliedCommands.Any(command =>
                    command.ControllerId == defenseController && command.PlayerId == defender))
            {
                appliedDefenderTicks++;
            }

            foreach (SimulationEvent fact in step.Events)
            {
                if (fact.Kind == SimulationEventKind.PassReleased)
                {
                    passReleased = true;
                }
                else if (fact.Kind == SimulationEventKind.PracticeRepEnded)
                {
                    repEnded = true;
                }
            }
        }

        Assert.True(appliedDefenderTicks > 20, "Controller 2 must actively drive the chosen defender.");
        Assert.True(passReleased, "Scripted opposing quarterback must still read and release a live pass while human drives defense.");
    }

    private static PlayOptions Options(string offenseId, string defenseId, CoverageShell shell,
        ulong seed = 42, bool scriptedQuarterback = false)
    {
        PlayDefinition offense = PlaybookLoader.LoadFile(Path.Combine(PlaysRoot, offenseId + ".offense.json"));
        PlayDefinition defense = PlaybookLoader.LoadFile(Path.Combine(PlaysRoot, defenseId + ".defense.json"));
        return new PlayOptions(offense, defense, shell, seed, scriptedQuarterback);
    }

    private static PlayerId FirstEligible(PlayOptions options)
    {
        foreach (PlaySlot slot in options.Offense.Slots)
        {
            if (slot.Eligible && slot.Slot > 0)
            {
                return new PlayerId(slot.Slot + 1);
            }
        }

        return new PlayerId(2);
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

    private sealed record TackleRun(bool Admitted, bool Applied, bool Attempted, bool Downed, PlayerId? Tackler,
        long Tick, string Hash, string Detail);

    /// <summary>Tick-stamped commands for one runner, mirroring the client's controller sequence bookkeeping.</summary>
    private sealed class Commands(MatchRunner runner)
    {
        private readonly Dictionary<ControllerId, long> _sequences = [];

        public CommandReceipt Submit(ControllerId controller, PlayerId player, MoveIntent intent,
            BallIntent ball = default, ContactIntent contact = default)
        {
            _sequences.TryGetValue(controller, out long sequence);
            var command = new CommandEnvelope(ContractVersion.Current, runner.Metadata.MatchId, controller,
                checked(sequence + 1), new SimulationTick(checked(runner.Snapshot.Tick.Value + 1)), player,
                intent, ball, contact);
            CommandReceipt receipt = runner.Submit(controller, command);
            if (receipt.IsScheduled)
            {
                _sequences[controller] = command.Sequence;
            }

            return receipt;
        }
    }
}

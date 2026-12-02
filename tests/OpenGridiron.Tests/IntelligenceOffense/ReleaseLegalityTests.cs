// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using OpenGridiron.Tests.IntelligenceScenarios;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceOffense;

/// <summary>
/// D-058(b): forward-pass legality is decided when the ball leaves the passer's hand, not only when the windup
/// starts. A passer who crosses the line of scrimmage during the windup keeps the ball (NFL Rule 8-1-1(b): a
/// forward pass is legal only if released with the passer's body behind the line). A windup that ends behind the
/// line still releases.
/// </summary>
public sealed class ReleaseLegalityTests
{
    [Fact]
    public void PasserWhoCrossesTheLineDuringTheWindupKeepsTheBall()
    {
        Rollout result = RollOutAndThrow(throwAtX: -1.2f, keepRunning: true);

        Assert.True(result.Prepared);
        Assert.True(result.QuarterbackXAtDeadline > ForwardPassEligibility.LineOfScrimmageCrossingEpsilonMeters,
            $"the passer must be beyond the line at the deadline (x = {result.QuarterbackXAtDeadline})");
        Assert.False(result.Released, $"forward pass released at x = {result.QuarterbackXAtDeadline}");
        Assert.Equal(new PlayerId(1), result.OwnerAfterDeadline);
    }

    [Fact]
    public void PasserWhoCrossesAndRetreatsDuringTheWindupStillKeepsTheBall()
    {
        // Keep defenders deep so the passer can step across the line during the windup and retreat back behind it
        // before the deadline, directly exercising the crossing latch at release (D-058b).
        PlayDefinition deepDefense = PlayScenario.LoadDefense("cover4-prevent");
        deepDefense = deepDefense with
        {
            Slots = [.. deepDefense.Slots.Select(static slot =>
                slot with { AlignmentMeters = new Vector2(MathF.Min(slot.AlignmentMeters.X + 35f, 44f), slot.AlignmentMeters.Y) })]
        };
        Rollout result = RollOutAndThrow(throwAtX: 0.03f, keepRunning: false, retreatAfterCross: true,
            defenseOverride: deepDefense);

        Assert.True(result.Prepared);
        Assert.True(result.CrossedDuringWindup, "the passer must cross the line during the windup");
        Assert.True(result.QuarterbackXAtDeadline <= ForwardPassEligibility.LineOfScrimmageCrossingEpsilonMeters,
            $"the passer must retreat back behind the line before release (x = {result.QuarterbackXAtDeadline})");
        Assert.False(result.Released, $"forward pass released after crossing latch at x = {result.QuarterbackXAtDeadline}");
        Assert.Equal(new PlayerId(1), result.OwnerAfterDeadline);
    }

    [Fact]
    public void WindupThatEndsBehindTheLineReleases()
    {
        Rollout result = RollOutAndThrow(throwAtX: -4.6f, keepRunning: false);

        Assert.True(result.Prepared);
        Assert.True(result.QuarterbackXAtDeadline < 0f);
        Assert.True(result.Released);
    }

    private readonly record struct Rollout(bool Prepared, bool Released, float QuarterbackXAtDeadline,
        PlayerId? OwnerAfterDeadline, bool CrossedDuringWindup = false);

    // The human-controlled passer rolls toward the right sideline and starts a pass at throwAtX, either running on
    // through the windup, setting his feet, or retreating after stepping over the line.
    private static Rollout RollOutAndThrow(float throwAtX, bool keepRunning, bool retreatAfterCross = false,
        PlayDefinition? defenseOverride = null)
    {
        var options = new PlayOptions(PlayScenario.LoadOffense("shotgun-verticals"),
            defenseOverride ?? PlayScenario.LoadDefense("cover4-prevent"), Seed: 7, LineOfScrimmageXMeters: 0f,
            AttackSign: 1, FullField: true);
        using MatchRunner runner = PlayDrill.Create(options);
        PlayerId receiver = ForwardPassEligibility.EligibleReceivers(options)[0];
        long sequence = 0;
        bool prepared = false;
        bool crossedDuringWindup = false;
        for (int tick = 0; tick < 400; tick++)
        {
            MatchSnapshot snapshot = runner.Snapshot;
            Vector3 qb = snapshot.Players[0].PositionMeters;
            bool holding = snapshot.Passing?.Ball.Owner == new PlayerId(1);
            bool throwNow = !prepared && holding && snapshot.Passing!.Ball.Phase == BallPhase.Possessed &&
                qb.X >= throwAtX;
            Vector2 aim = retreatAfterCross ? new Vector2(1f, 6f) : new Vector2(6f, 16f);
            Vector2 toward = Vector2.Normalize(aim - new Vector2(qb.X, qb.Y));
            MoveIntent move;
            if (prepared && retreatAfterCross)
            {
                move = crossedDuringWindup
                    ? new MoveIntent(-1f, 0f, Sprint: true)
                    : new MoveIntent(0.20f, 0f, Sprint: false);
            }
            else if (retreatAfterCross && qb.X >= -1.6f)
            {
                move = snapshot.Players[0].VelocityMetersPerSecond.X > 0.7f
                    ? default
                    : new MoveIntent(0.20f, 0f, Sprint: false);
            }
            else if (prepared && !keepRunning)
            {
                move = default;
            }
            else
            {
                move = new MoveIntent(toward.X, toward.Y, Sprint: true);
            }

            BallIntent ball = throwNow ? new BallIntent(BallActionKind.Pass, receiver, PassStyle.Bullet) : default;
            var command = new CommandEnvelope(ContractVersion.Current, runner.Metadata.MatchId, new ControllerId(1),
                ++sequence, new SimulationTick(snapshot.Tick.Value + 1), new PlayerId(1), move, ball, default);
            runner.Submit(new ControllerId(1), command);
            StepResult step = runner.AdvanceOneTick();
            prepared |= step.Events.Any(static fact => fact.Kind == SimulationEventKind.PassPreparing);
            if (prepared && step.Snapshot.Players[0].PositionMeters.X >
                ForwardPassEligibility.LineOfScrimmageCrossingEpsilonMeters)
            {
                crossedDuringWindup = true;
            }

            if (step.Events.Any(static fact => fact.Kind == SimulationEventKind.PassReleased))
            {
                return new Rollout(prepared, true, step.Snapshot.Players[0].PositionMeters.X, null,
                    crossedDuringWindup);
            }

            if (prepared && step.Snapshot.Passing?.Ball.Phase != BallPhase.Preparing)
            {
                return new Rollout(true, false, step.Snapshot.Players[0].PositionMeters.X,
                    step.Snapshot.Passing?.Ball.Owner, crossedDuringWindup);
            }

            Assert.False(step.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended,
                $"rep ended at tick {step.Snapshot.Tick.Value}, qb={step.Snapshot.Players[0].PositionMeters}, prepared={prepared}, events={string.Join(",", step.Events.Select(e => e.Kind))}");
        }

        return default;
    }
}

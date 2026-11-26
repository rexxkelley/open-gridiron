// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Kernel;

public sealed class MatchRunnerMovementTests
{
    [Fact]
    public void Movement_AppliesNormalizedUnitVelocityAndIntegratesPosition()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();
        Vector3 start = Assert.Single(match.Snapshot.Players).PositionMeters;
        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 1, intendedTick: 1, longitudinal: 1f, lateral: 0f)).IsScheduled);

        StepResult result = match.AdvanceOneTick();
        PlayerSnapshot player = Assert.Single(result.Snapshot.Players);

        MatchRunnerScenario.AssertClose(1f, player.VelocityMetersPerSecond.X);
        Assert.Equal(0f, player.VelocityMetersPerSecond.Y);
        Assert.Equal(0f, player.VelocityMetersPerSecond.Z);
        MatchRunnerScenario.AssertClose(1f / 60f, player.PositionMeters.X - start.X);
        MatchRunnerScenario.AssertClose(0f, player.PositionMeters.Y - start.Y);
        Assert.Equal(0d, player.HeadingRadians);

        SimulationEvent movement = Assert.Single(result.Events);
        Assert.Equal(SimulationEventKind.MovementIntentApplied, movement.Kind);
        Assert.Equal(1, movement.PlayerId.Value);
        Assert.Equal(0, movement.Ordinal);
        Assert.Equal(1L, movement.Tick.Value);
    }

    [Fact]
    public void Movement_NormalizesDiagonalIntentWithoutSpeedBonus()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();
        Vector3 start = Assert.Single(match.Snapshot.Players).PositionMeters;
        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 1, intendedTick: 1, longitudinal: 1f, lateral: 1f)).IsScheduled);

        StepResult result = match.AdvanceOneTick();
        PlayerSnapshot player = Assert.Single(result.Snapshot.Players);

        float diagonal = 1f / MathF.Sqrt(2f);
        MatchRunnerScenario.AssertClose(diagonal, player.VelocityMetersPerSecond.X);
        MatchRunnerScenario.AssertClose(diagonal, player.VelocityMetersPerSecond.Y);
        MatchRunnerScenario.AssertClose(1f, player.VelocityMetersPerSecond.Length());
        MatchRunnerScenario.AssertClose(diagonal / 60f, player.PositionMeters.X - start.X);
        MatchRunnerScenario.AssertClose(diagonal / 60f, player.PositionMeters.Y - start.Y);
        MatchRunnerScenario.AssertClose(Math.PI / 4, player.HeadingRadians);
    }

    [Fact]
    public void Movement_ClampsOversizedAxesBeforeNormalizing()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();
        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 1, intendedTick: 1, longitudinal: 4f, lateral: -4f)).IsScheduled);

        StepResult result = match.AdvanceOneTick();
        PlayerSnapshot player = Assert.Single(result.Snapshot.Players);
        float diagonal = 1f / MathF.Sqrt(2f);

        MatchRunnerScenario.AssertClose(diagonal, player.VelocityMetersPerSecond.X);
        MatchRunnerScenario.AssertClose(-diagonal, player.VelocityMetersPerSecond.Y);
        MatchRunnerScenario.AssertClose(1f, player.VelocityMetersPerSecond.Length());
    }

    [Fact]
    public void Movement_SprintFlagDoesNotChangeDrillOutcome()
    {
        ReplayMetadata metadata = MatchRunnerScenario.Metadata(seed: 3);

        using MatchRunner walking = MatchRunner.CreateDrill(metadata);
        using MatchRunner sprinting = MatchRunner.CreateDrill(metadata);

        Assert.True(walking.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 1, intendedTick: 1, sprint: false)).IsScheduled);
        Assert.True(sprinting.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 1, intendedTick: 1, sprint: true)).IsScheduled);

        StepResult walkStep = walking.AdvanceOneTick();
        StepResult sprintStep = sprinting.AdvanceOneTick();

        Assert.Equal(walkStep.Snapshot.Players, sprintStep.Snapshot.Players);
        Assert.Equal(walking.ComputeStateHash(), sprinting.ComputeStateHash());
    }

    [Fact]
    public void Movement_AbsentInputImmediatelyStopsAndRetainsHeading()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();
        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(sequence: 1, intendedTick: 1, longitudinal: 0f, lateral: 1f)).IsScheduled);

        StepResult moving = match.AdvanceOneTick();
        PlayerSnapshot moved = Assert.Single(moving.Snapshot.Players);
        MatchRunnerScenario.AssertClose(Math.PI / 2, moved.HeadingRadians);
        Vector3 movedPosition = moved.PositionMeters;

        StepResult idle = match.AdvanceOneTick();
        PlayerSnapshot stopped = Assert.Single(idle.Snapshot.Players);

        Assert.Equal(Vector3.Zero, stopped.VelocityMetersPerSecond);
        Assert.Equal(movedPosition, stopped.PositionMeters);
        MatchRunnerScenario.AssertClose(Math.PI / 2, stopped.HeadingRadians);
        Assert.Empty(idle.Events);
        Assert.Empty(idle.AppliedCommands);
    }

    [Theory]
    [InlineData(1f, 0f, 0d)]
    [InlineData(0f, 1f, Math.PI / 2)]
    [InlineData(-1f, 0f, -Math.PI)]
    [InlineData(0f, -1f, -Math.PI / 2)]
    [InlineData(1f, -1f, -Math.PI / 4)]
    public void Movement_HeadingUsesAtan2Radians(float longitudinal, float lateral, double expected)
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill();
        Assert.True(match.Submit(new ControllerId(1),
            MatchRunnerScenario.Command(
                sequence: 1, intendedTick: 1, longitudinal: longitudinal, lateral: lateral)).IsScheduled);

        StepResult result = match.AdvanceOneTick();
        PlayerSnapshot player = Assert.Single(result.Snapshot.Players);

        MatchRunnerScenario.AssertClose(expected, player.HeadingRadians);
        Assert.InRange(player.HeadingRadians, -Math.PI, Math.PI);
    }

    [Fact]
    public void Movement_KeepsFiniteGroundPlaneStateAcrossManyPlayersAndTicks()
    {
        using MatchRunner match = MatchRunnerScenario.CreateDrill(22);

        for (int tick = 1; tick <= 200; tick++)
        {
            foreach (PlayerSnapshot player in match.Snapshot.Players)
            {
                int playerId = player.PlayerId.Value;
                CommandEnvelope command = MatchRunnerScenario.Command(
                    sequence: tick,
                    intendedTick: tick,
                    player: playerId,
                    controller: playerId,
                    longitudinal: ((tick + playerId) % 3) - 1,
                    lateral: ((tick * playerId) % 3) - 1,
                    sprint: tick % 2 == 0);
                Assert.True(match.Submit(new ControllerId(playerId), command).IsScheduled);
            }

            StepResult result = match.AdvanceOneTick();

            Assert.Equal(22, result.Events.Count);
            foreach (PlayerSnapshot player in result.Snapshot.Players)
            {
                Assert.True(float.IsFinite(player.PositionMeters.X), "Position X must stay finite.");
                Assert.True(float.IsFinite(player.PositionMeters.Y), "Position Y must stay finite.");
                Assert.True(float.IsFinite(player.VelocityMetersPerSecond.X), "Velocity X must stay finite.");
                Assert.True(float.IsFinite(player.VelocityMetersPerSecond.Y), "Velocity Y must stay finite.");
                Assert.Equal(0f, player.PositionMeters.Z);
                Assert.Equal(0f, player.VelocityMetersPerSecond.Z);
                Assert.True(player.VelocityMetersPerSecond.Length() <= 1.0001f, "Drill speed must stay capped at 1 m/s.");
                Assert.InRange(player.HeadingRadians, -Math.PI, Math.PI);
            }
        }

        Assert.Equal(200L, match.Snapshot.Tick.Value);
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Locomotion;

/// <summary>Inputs, runners and assertions shared by the independent M1 movement scenarios.</summary>
internal static class LocomotionScenario
{
    internal const int TickRateHz = 60;
    internal const float StepSeconds = 1f / TickRateHz;

    internal static readonly MatchId Match = new(1);

    internal static ReplayMetadata Metadata(
        ulong seed = 42,
        SimulationConfiguration? configuration = null,
        string? backendId = null) => new(
        ContractVersion.Current,
        Match,
        configuration ?? Configuration(),
        new string('a', 64),
        MatchRunner.RulesId,
        backendId ?? MatchRunner.LocomotionBackendId,
        "m1-test-build",
        "m1-test-environment",
        MatchRunner.RandomAlgorithmId,
        new DeterministicSeeds(seed, seed + 1, seed + 2));

    /// <summary>Practice configuration with an explicit runoff, wide enough to keep scenarios in bounds.</summary>
    internal static SimulationConfiguration Configuration(float practiceRunoffMeters = 20f) =>
        new(
            SimulationConfiguration.CurrentSchemaVersion,
            TickRateHz,
            FieldDimensions.Reference,
            practiceRunoffMeters);

    /// <summary>A valid eight-input athlete used to isolate one physical budget at a time.</summary>
    internal static PlayerPhysicalProperties Physical(
        float maxSpeed = 7f,
        float maxSprintSpeed = 9f,
        float acceleration = 6f,
        float braking = 7f,
        float turnRate = 5f,
        float mass = 90f,
        float heightMeters = 1.85f,
        float groundTraction = 1f) =>
        new(mass, maxSpeed, maxSprintSpeed, acceleration, braking, turnRate, heightMeters, groundTraction);

    internal static MatchRunner Runner(
        PlayerPhysicalProperties? physical = null,
        SimulationConfiguration? configuration = null,
        Vector3? position = null,
        double headingRadians = 0,
        Vector3? velocity = null,
        ulong seed = 42)
    {
        var pose = new PlayerSnapshot(
            new EntityId(1),
            new PlayerId(1),
            new TeamId(1),
            position ?? Vector3.Zero,
            velocity ?? Vector3.Zero,
            headingRadians);
        var player = new PlayerInitialization(
            pose, physical ?? LocomotionProfiles.WideReceiver, new ControllerId(1));
        return new MatchRunner(Metadata(seed, configuration), [player]);
    }

    internal static MatchRunner Roster(
        IReadOnlyList<PlayerInitialization> players,
        SimulationConfiguration? configuration = null,
        ulong seed = 42) =>
        new(Metadata(seed, configuration), players);

    internal static PlayerInitialization Player(
        int id,
        PlayerPhysicalProperties physical,
        float x = 0,
        float y = 0,
        double headingRadians = 0,
        Vector3? velocity = null) => new(
        new PlayerSnapshot(
            new EntityId(id),
            new PlayerId(id),
            new TeamId((id % 2) + 1),
            new Vector3(x, y, 0),
            velocity ?? Vector3.Zero,
            headingRadians),
        physical,
        new ControllerId(id));

    internal static CommandEnvelope Command(
        long tick,
        float longitudinal,
        float lateral,
        bool sprint = false,
        bool keepFacing = false,
        int player = 1) => new(
        ContractVersion.Current,
        Match,
        new ControllerId(player),
        tick,
        new SimulationTick(tick),
        new PlayerId(player),
        new MoveIntent(longitudinal, lateral, sprint, keepFacing));

    internal static PlayerSnapshot Commit(
        MatchRunner runner,
        float longitudinal,
        float lateral,
        bool sprint = false,
        bool keepFacing = false,
        int player = 1)
    {
        long tick = runner.Snapshot.Tick.Value + 1;
        CommandReceipt receipt = runner.Submit(
            new ControllerId(player), Command(tick, longitudinal, lateral, sprint, keepFacing, player));
        Assert.True(receipt.IsScheduled,
            $"Player {player} tick {tick} input was rejected: {receipt.Rejection}.");
        return PlayerOf(runner.AdvanceOneTick(), player);
    }

    internal static PlayerSnapshot CommitIdle(MatchRunner runner, int player = 1) =>
        PlayerOf(runner.AdvanceOneTick(), player);

    internal static PlayerSnapshot Run(
        MatchRunner runner,
        int ticks,
        float longitudinal,
        float lateral,
        bool sprint = false,
        bool keepFacing = false,
        int player = 1)
    {
        PlayerSnapshot current = PlayerOf(runner.Snapshot, player);
        for (int i = 0; i < ticks; i++)
        {
            current = Commit(runner, longitudinal, lateral, sprint, keepFacing, player);
        }

        return current;
    }

    /// <summary>Submits every player's command for the next tick, then advances exactly once.</summary>
    internal static StepResult CommitRoster(
        MatchRunner runner,
        Func<int, PlayerSnapshot, MoveIntent> intent)
    {
        long tick = runner.Snapshot.Tick.Value + 1;
        for (int slot = 0; slot < runner.Snapshot.Players.Count; slot++)
        {
            PlayerSnapshot player = runner.Snapshot.Players[slot];
            int id = player.PlayerId.Value;
            MoveIntent move = intent(id, player);
            CommandReceipt receipt = runner.Submit(
                new ControllerId(id), Command(
                    tick, move.Longitudinal, move.Lateral, move.Sprint, move.KeepFacing, id));
            Assert.True(receipt.IsScheduled, $"Player {id} tick {tick} input was rejected: {receipt.Rejection}.");
        }

        return runner.AdvanceOneTick();
    }

    internal static PlayerSnapshot PlayerOf(StepResult step, int player) =>
        step.Snapshot.Players.Single(candidate => candidate.PlayerId.Value == player);

    internal static PlayerSnapshot PlayerOf(MatchSnapshot snapshot, int player) =>
        snapshot.Players.Single(candidate => candidate.PlayerId.Value == player);

    internal static float Speed(PlayerSnapshot player) =>
        new Vector2(player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y).Length();

    internal static double ShortestHeadingDelta(double from, double to)
    {
        double delta = (to - from) % Math.Tau;
        if (delta > Math.PI)
        {
            delta -= Math.Tau;
        }
        else if (delta < -Math.PI)
        {
            delta += Math.Tau;
        }

        return Math.Abs(delta);
    }

    internal static double HeadingError(double heading, double desired) =>
        ShortestHeadingDelta(heading, desired);

    internal static void AssertClose(double expected, double actual, double tolerance) =>
        Assert.True(
            Math.Abs(expected - actual) <= tolerance,
            $"Expected {expected} but found {actual} within tolerance {tolerance}.");

    internal static void AssertFinitePlayer(PlayerSnapshot player, float maximumSpeed)
    {
        Assert.True(float.IsFinite(player.PositionMeters.X), "Position X must stay finite.");
        Assert.True(float.IsFinite(player.PositionMeters.Y), "Position Y must stay finite.");
        Assert.True(float.IsFinite(player.PositionMeters.Z), "Position Z must stay finite.");
        Assert.True(float.IsFinite(player.VelocityMetersPerSecond.X), "Velocity X must stay finite.");
        Assert.True(float.IsFinite(player.VelocityMetersPerSecond.Y), "Velocity Y must stay finite.");
        Assert.True(float.IsFinite(player.VelocityMetersPerSecond.Z), "Velocity Z must stay finite.");
        Assert.Equal(0f, player.PositionMeters.Z);
        Assert.Equal(0f, player.VelocityMetersPerSecond.Z);
        Assert.InRange(player.HeadingRadians, -Math.PI, Math.PI);
        Assert.True(Speed(player) <= maximumSpeed + 1e-3f,
            $"Speed {Speed(player)} exceeded the sprint cap {maximumSpeed}.");
    }

    internal static void AssertInsidePracticeBounds(
        PlayerSnapshot player, SimulationConfiguration configuration, float tolerance = 1e-3f)
    {
        double boundX = configuration.Field.EndLineXMeters + configuration.PracticeRunoffMeters;
        double boundY = configuration.Field.SidelineYMeters + configuration.PracticeRunoffMeters;
        Assert.True(Math.Abs(player.PositionMeters.X) <= boundX + tolerance,
            $"X {player.PositionMeters.X} is outside practice bound {boundX}.");
        Assert.True(Math.Abs(player.PositionMeters.Y) <= boundY + tolerance,
            $"Y {player.PositionMeters.Y} is outside practice bound {boundY}.");
    }

    internal static double StopDistance(
        MatchRunner runner,
        PlayerSnapshot from,
        double toleranceSeconds = 20)
    {
        Vector3 start = from.PositionMeters;
        int maximumTicks = (int)Math.Ceiling(toleranceSeconds * runner.Configuration.TickRateHz);
        PlayerSnapshot player = from;
        for (int tick = 0; tick < maximumTicks; tick++)
        {
            if (Speed(player) <= 1e-4f)
            {
                break;
            }

            player = CommitIdle(runner, player.PlayerId.Value);
        }

        Assert.True(Speed(player) <= 1e-3f, $"Player still moving at {Speed(player)} m/s.");
        return Vector3.Distance(new Vector3(player.PositionMeters.X, player.PositionMeters.Y, 0),
            new Vector3(start.X, start.Y, 0));
    }
}

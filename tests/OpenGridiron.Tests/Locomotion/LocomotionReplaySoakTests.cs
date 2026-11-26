// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Locomotion;

/// <summary>Deterministic replay, checkpoint restoration and a bounded 22-player soak.</summary>
public sealed class LocomotionReplaySoakTests
{
    [Fact]
    public void Replay_SameInputsProduceIdenticalCommitsAndCheckpoints()
    {
        PlayerInitialization[] roster =
        [
            LocomotionScenario.Player(1, LocomotionProfiles.WideReceiver, -10, 0),
            LocomotionScenario.Player(2, LocomotionProfiles.Linebacker, 0, 10),
            LocomotionScenario.Player(3, LocomotionProfiles.OffensiveLineman, 10, 0)
        ];
        SimulationConfiguration configuration = LocomotionScenario.Configuration(20f);
        using MatchRunner live = LocomotionScenario.Roster(roster, configuration);
        using MatchRunner twin = LocomotionScenario.Roster(roster, configuration);

        Assert.Equal(live.ComputeStateHash(), twin.ComputeStateHash());

        byte[] checkpoint = [];
        MatchRunner? restored = null;
        try
        {
            for (long tick = 1; tick <= 600; tick++)
            {
                foreach (PlayerInitialization player in roster)
                {
                    MoveIntent intent = ScriptedIntent(tick, player.Pose.PlayerId.Value);
                    Submit(live, tick, player.Pose.PlayerId.Value, intent);
                    Submit(twin, tick, player.Pose.PlayerId.Value, intent);
                }

                StepResult expected = live.AdvanceOneTick();
                StepResult actual = twin.AdvanceOneTick();

                Assert.Equal(expected.Snapshot.Players, actual.Snapshot.Players);
                Assert.Equal(expected.Events, actual.Events);
                Assert.Equal(expected.AppliedCommands, actual.AppliedCommands);
                Assert.Equal(live.ComputeStateHash(), twin.ComputeStateHash());

                if (tick == 300)
                {
                    checkpoint = live.CaptureCheckpoint();
                    Assert.Equal(checkpoint, twin.CaptureCheckpoint());
                    restored = MatchRunner.RestoreCheckpoint(live.Metadata, checkpoint);
                    Assert.Equal(checkpoint, restored.CaptureCheckpoint());
                }
                else if (restored is not null)
                {
                    StepResult replay = restored.AdvanceReplayTick(expected.AppliedCommands.ToArray());
                    Assert.Equal(expected.Snapshot.Players, replay.Snapshot.Players);
                    Assert.Equal(expected.Events, replay.Events);
                    Assert.Equal(live.ComputeStateHash(), restored.ComputeStateHash());
                }
            }

            Assert.NotNull(restored);
            Assert.Equal(live.CaptureCheckpoint(), twin.CaptureCheckpoint());
            Assert.Equal(live.CaptureCheckpoint(), restored.CaptureCheckpoint());
        }
        finally
        {
            restored?.Dispose();
        }
    }

    [Fact]
    public void Soak_TwentyTwoPlayersStayFiniteBoundedAndOrdered()
    {
        const int ticks = 3_600;
        SimulationConfiguration configuration = LocomotionScenario.Configuration(20f);
        PlayerInitialization[] roster = BuildRoster();
        float maximumSpeed = roster.Max(static player => player.PhysicalProperties.MaxSprintSpeedMetersPerSecond);
        using MatchRunner runner = LocomotionScenario.Roster(roster, configuration);
        MatchSnapshot initial = runner.Snapshot;
        PlayerSnapshot[] initialPlayers = initial.Players.ToArray();

        for (int tick = 1; tick <= ticks; tick++)
        {
            StepResult step = LocomotionScenario.CommitRoster(
                runner, (id, _) => ScriptedIntent(runner.Snapshot.Tick.Value + 1, id));

            Assert.Equal(22, step.Snapshot.Players.Count);
            foreach (PlayerSnapshot player in step.Snapshot.Players)
            {
                LocomotionScenario.AssertFinitePlayer(player, maximumSpeed);
                LocomotionScenario.AssertInsidePracticeBounds(player, configuration);
            }
        }

        KernelDiagnostics diagnostics = runner.GetDiagnostics();
        Assert.Equal(ticks, (int)diagnostics.Tick.Value);
        Assert.Equal(0, diagnostics.PendingCommands);
        Assert.Equal(0L, diagnostics.StateValidationFailures);
        Assert.Equal(22L * ticks, diagnostics.AppliedCommands);
        Assert.Equal(22 * CommandValidation.MaximumInputLeadTicks, diagnostics.CommandBufferCapacity);
        Assert.Equal(0L, initial.Tick.Value);
        for (int i = 0; i < initialPlayers.Length; i++)
        {
            Assert.Equal(initialPlayers[i].PositionMeters, initial.Players[i].PositionMeters);
            Assert.Equal(initialPlayers[i].VelocityMetersPerSecond, initial.Players[i].VelocityMetersPerSecond);
        }

        for (int tick = 0; tick < 600; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            foreach (PlayerSnapshot player in step.Snapshot.Players)
            {
                LocomotionScenario.AssertFinitePlayer(player, maximumSpeed);
                LocomotionScenario.AssertInsidePracticeBounds(player, configuration);
            }
        }

        foreach (PlayerSnapshot player in runner.Snapshot.Players)
        {
            Assert.True(LocomotionScenario.Speed(player) <= 1e-3f,
                $"Player {player.PlayerId.Value} was still moving after 10 seconds of neutral input.");
        }

        Assert.Equal(ticks + 600L, runner.Snapshot.Tick.Value);
        Assert.Equal(0L, runner.GetDiagnostics().PendingCommands);
    }

    private static MoveIntent ScriptedIntent(long tick, int player)
    {
        float longitudinal = (((tick * 7) + (player * 3)) % 5 - 2) * 0.5f;
        float lateral = (((tick * 3) + (player * 5)) % 5 - 2) * 0.5f;
        bool sprint = (tick + player) % 9 == 0;
        bool keepFacing = (tick + player) % 17 < 5;
        return new MoveIntent(longitudinal, lateral, sprint, keepFacing);
    }

    private static PlayerInitialization[] BuildRoster()
    {
        PlayerPhysicalProperties[] profiles =
        [
            LocomotionProfiles.WideReceiver,
            LocomotionProfiles.RunningBack,
            LocomotionProfiles.Quarterback,
            LocomotionProfiles.Linebacker,
            LocomotionProfiles.OffensiveLineman
        ];
        var roster = new PlayerInitialization[22];
        for (int i = 0; i < roster.Length; i++)
        {
            roster[i] = LocomotionScenario.Player(
                i + 1,
                profiles[i % profiles.Length],
                -20 + (i % 6) * 8,
                -16 + (i / 6) * 6);
        }

        return roster;
    }

    private static void Submit(MatchRunner runner, long tick, int player, MoveIntent intent)
    {
        CommandReceipt receipt = runner.Submit(
            new ControllerId(player),
            new CommandEnvelope(
                ContractVersion.Current,
                LocomotionScenario.Match,
                new ControllerId(player),
                tick,
                new SimulationTick(tick),
                new PlayerId(player),
                intent));
        Assert.True(receipt.IsScheduled, $"Player {player} tick {tick} input was rejected: {receipt.Rejection}.");
    }
}

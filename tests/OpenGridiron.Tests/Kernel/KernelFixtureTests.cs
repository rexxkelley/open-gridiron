// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Kernel;

internal static class KernelFixture
{
    internal static readonly MatchId Match = new(17);

    internal static ReplayMetadata Metadata(ulong worldSeed = 42) => new(
        ContractVersion.Current, Match, SimulationConfiguration.Default, new string('0', 64),
        MatchRunner.RulesId, MatchRunner.BackendId, "m0-04-fixture-build-v1", "m0-04-fixture-environment-v1",
        MatchRunner.RandomAlgorithmId, new DeterministicSeeds(11, 13, worldSeed));

    internal static CommandEnvelope Move(int player, long sequence, long tick, float x, float y) => new(
        ContractVersion.Current, Match, new ControllerId(player), sequence, new SimulationTick(tick), new PlayerId(player),
        new MoveIntent(x, y, false));
}

public sealed class KernelFixtureTests
{
    private const string InitialHash = "e5fd7e9d476add79b794749fc95ee66d64fd43fadb947decbbaddba94f4d8a92";
    private const string FinalHash = "55baa705607ce8969149d8574caf4e46ca6bbc9f5975e23352e8a2a2ffc14a30";
    private const int TickOffset = 36;
    private const int WorldStateOffset = 60;
    private const int FirstControllerOffset = 84;

    [Fact]
    public void Seed42Fixture_CommitsExpectedTicksAndRestoresDeterministicSuffix()
    {
        ReplayMetadata metadata = KernelFixture.Metadata();
        using MatchRunner live = MatchRunner.CreateDrill(metadata);
        using MatchRunner replay = MatchRunner.CreateDrill(metadata);
        Assert.Equal(InitialHash, live.ComputeStateHash());
        Assert.Equal(InitialHash, replay.ComputeStateHash());

        var controller = new ControllerId(1);
        CommandEnvelope tickThree = KernelFixture.Move(1, 1, 3, 0, 1);
        CommandEnvelope replaced = KernelFixture.Move(1, 2, 1, 2, 0);
        CommandEnvelope winner = KernelFixture.Move(1, 3, 1, -2, 0);
        Assert.True(live.Submit(controller, tickThree).IsScheduled);
        Assert.Equal(CommandRejection.UnauthorizedController, live.Submit(new ControllerId(2), replaced).Rejection);
        Assert.True(live.Submit(controller, replaced).IsScheduled);
        Assert.True(live.Submit(controller, winner).IsScheduled);
        Assert.Equal(CommandRejection.NonIncreasingSequence, live.Submit(controller, winner).Rejection);

        StepResult first = live.AdvanceOneTick();
        AssertMove(first, 1, KernelFixture.Move(1, 3, 1, -1, 0));
        byte[] checkpoint = live.CaptureCheckpoint();
        using MatchRunner restored = MatchRunner.RestoreCheckpoint(metadata, checkpoint);
        Assert.Equal(checkpoint, restored.CaptureCheckpoint());
        StepResult idle = live.AdvanceOneTick();
        Assert.Equal(2, idle.Snapshot.Tick.Value);
        Assert.Empty(idle.AppliedCommands);
        Assert.Empty(idle.Events);
        StepResult third = live.AdvanceOneTick();
        AssertMove(third, 3, tickThree);

        foreach (StepResult step in new[] { first, idle, third })
        {
            CommandEnvelope[] commands = step.AppliedCommands.ToArray();
            Assert.Equal(step.Events, replay.AdvanceReplayTick(commands).Events);
            if (step.Snapshot.Tick.Value > 1)
            {
                Assert.Equal(step.Events, restored.AdvanceReplayTick(commands).Events);
            }
        }

        Assert.Equal(FinalHash, live.ComputeStateHash());
        Assert.Equal(FinalHash, replay.ComputeStateHash());
        Assert.Equal(FinalHash, restored.ComputeStateHash());
    }

    [Fact]
    public void SplitMix64_Seed42MatchesKnownWorldDrawsAndUnchangedOtherStreams()
    {
        var random = new SplitMix64(42);
        Assert.Equal(0xbdd732262feb6e95UL, random.Next());
        Assert.Equal(0x28efe333b266f103UL, random.Next());

        using MatchRunner runner = MatchRunner.CreateDrill(KernelFixture.Metadata());
        PlayerSnapshot player = Assert.Single(runner.Snapshot.Players);
        Assert.Equal(0xc0c88d0bU, BitConverter.SingleToUInt32Bits(player.PositionMeters.X));
        Assert.Equal(0xc1910e66U, BitConverter.SingleToUInt32Bits(player.PositionMeters.Y));
        byte[] checkpoint = runner.CaptureCheckpoint();
        Assert.Equal(11UL, BinaryPrimitives.ReadUInt64LittleEndian(checkpoint.AsSpan(44)));
        Assert.Equal(13UL, BinaryPrimitives.ReadUInt64LittleEndian(checkpoint.AsSpan(52)));
        Assert.Equal(0x3c6ef372fe94f854UL, BinaryPrimitives.ReadUInt64LittleEndian(checkpoint.AsSpan(WorldStateOffset)));

        using MatchRunner otherSeed = MatchRunner.CreateDrill(KernelFixture.Metadata(0));
        Assert.NotEqual(player.PositionMeters, Assert.Single(otherSeed.Snapshot.Players).PositionMeters);
    }

    [Fact]
    public void Restore_RejectsBadBytesAndMetadataAndDoesNotAliasInput()
    {
        ReplayMetadata metadata = KernelFixture.Metadata();
        using MatchRunner runner = MatchRunner.CreateDrill(metadata);
        byte[] checkpoint = runner.CaptureCheckpoint();
        using MatchRunner restored = MatchRunner.RestoreCheckpoint(metadata, checkpoint);
        Assert.Throws<InvalidDataException>(() => MatchRunner.RestoreCheckpoint(KernelFixture.Metadata(9), checkpoint));
        Assert.Throws<InvalidDataException>(() => MatchRunner.RestoreCheckpoint(metadata, checkpoint.AsSpan(0, checkpoint.Length - 1)));

        BinaryPrimitives.WriteInt32LittleEndian(checkpoint.AsSpan(FirstControllerOffset), -1);
        Assert.Throws<InvalidDataException>(() => MatchRunner.RestoreCheckpoint(metadata, checkpoint));
        Assert.Equal(InitialHash, runner.ComputeStateHash());
        Assert.Equal(InitialHash, restored.ComputeStateHash());
    }

    [Theory]
    [InlineData(44)]
    [InlineData(52)]
    [InlineData(WorldStateOffset)]
    public void Restore_RejectsCorruptRandomStreamState(int streamOffset)
    {
        ReplayMetadata metadata = KernelFixture.Metadata();
        using MatchRunner runner = MatchRunner.CreateDrill(metadata);
        byte[] checkpoint = runner.CaptureCheckpoint();
        Span<byte> stream = checkpoint.AsSpan(streamOffset);
        BinaryPrimitives.WriteUInt64LittleEndian(stream, BinaryPrimitives.ReadUInt64LittleEndian(stream) + 1);
        Assert.Throws<InvalidDataException>(() => MatchRunner.RestoreCheckpoint(metadata, checkpoint));
    }

    [Fact]
    public void Restore_NextTickOverflowLeavesLastCommitIntact()
    {
        ReplayMetadata metadata = KernelFixture.Metadata();
        using MatchRunner initial = MatchRunner.CreateDrill(metadata);
        byte[] checkpoint = initial.CaptureCheckpoint();
        BinaryPrimitives.WriteInt64LittleEndian(checkpoint.AsSpan(TickOffset), long.MaxValue - 1);
        using MatchRunner restored = MatchRunner.RestoreCheckpoint(metadata, checkpoint);
        MatchSnapshot terminal = restored.AdvanceReplayTick([]).Snapshot;
        Assert.Equal(long.MaxValue, terminal.Tick.Value);
        Assert.Throws<OverflowException>(() => restored.AdvanceReplayTick([]));
        Assert.Same(terminal, restored.Snapshot);
        Assert.Equal(1, restored.GetDiagnostics().ReplayTicks);
    }

    [Fact]
    public void ExplicitRoster_DetachesInputAndOrdersByPlayerWithIndependentEntityIds()
    {
        ReplayMetadata metadata = KernelFixture.Metadata();
        var properties = new PlayerPhysicalProperties(90, 5, 8, 4, 5, 6);
        var firstPose = new PlayerSnapshot(new EntityId(9), new PlayerId(2), new TeamId(1), Vector3.Zero, Vector3.Zero, 0);
        var secondPose = new PlayerSnapshot(new EntityId(3), new PlayerId(8), new TeamId(2), Vector3.One, Vector3.Zero, 0);
        var first = new PlayerInitialization(firstPose, properties, new ControllerId(2));
        var second = new PlayerInitialization(secondPose, properties, null);
        List<PlayerInitialization> reversed = [second, first];
        using var runner = new MatchRunner(metadata, reversed);
        using var equivalent = new MatchRunner(metadata, [first, second]);
        reversed.Clear();

        Assert.Equal(firstPose, runner.Snapshot.Players[0]);
        Assert.Equal(secondPose, runner.Snapshot.Players[1]);
        Assert.Equal(equivalent.ComputeStateHash(), runner.ComputeStateHash());
        Assert.Equal(CommandRejection.UnauthorizedController,
            runner.Submit(new ControllerId(8), KernelFixture.Move(8, 1, 1, 1, 0)).Rejection);
        Assert.True(runner.Submit(new ControllerId(2), KernelFixture.Move(2, 1, 1, 1, 0)).IsScheduled);
        Assert.Equal(new PlayerId(2), Assert.Single(runner.AdvanceOneTick().Events).PlayerId);

        var reusedEntity = new PlayerSnapshot(firstPose.EntityId, secondPose.PlayerId, secondPose.TeamId, Vector3.One, Vector3.Zero, 0);
        Assert.Throws<ArgumentException>(() => new MatchRunner(metadata, [first, first]));
        Assert.Throws<ArgumentException>(() => new MatchRunner(metadata, [first, second with { Pose = reusedEntity }]));
    }

    [Fact]
    public async Task ConcurrentAdvances_OnlyPublishWholeOrderedCommits()
    {
        using MatchRunner runner = MatchRunner.CreateDrill(KernelFixture.Metadata(), 22);
        const int attempts = 32;
        const int ticksPerBatch = 32;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool>[] work = Enumerable.Range(0, attempts).Select(async _ =>
        {
            await start.Task;
            IReadOnlyList<StepResult> batch;
            try
            {
                batch = runner.AdvanceTicks(ticksPerBatch);
            }
            catch (InvalidOperationException exception) when (exception.Message.Contains("active operation", StringComparison.Ordinal))
            {
                return false;
            }

            Assert.Equal(ticksPerBatch, batch.Count);
            long first = batch[0].Snapshot.Tick.Value;
            for (int i = 0; i < batch.Count; i++)
            {
                Assert.Equal(first + i, batch[i].Snapshot.Tick.Value);
                Assert.Equal(22, batch[i].Snapshot.Players.Count);
            }

            return true;
        }).ToArray();
        start.SetResult();
        bool[] results = await Task.WhenAll(work);
        int committedTicks = results.Count(static success => success) * ticksPerBatch;
        Assert.True(committedTicks > 0);
        Assert.Equal(committedTicks, runner.Snapshot.Tick.Value);
        Assert.Equal(committedTicks + 1, runner.GetDiagnostics().SnapshotsPublished);
    }

    [Fact]
    public async Task ExclusiveOperation_RejectsReentryAndCompetingMutation()
    {
        using MatchRunner runner = MatchRunner.CreateDrill(KernelFixture.Metadata());
        MatchSnapshot initial = runner.Snapshot;
        HoldGate(runner);
        try
        {
            Assert.Throws<InvalidOperationException>(() => runner.Submit(new ControllerId(1), KernelFixture.Move(1, 1, 1, 1, 0)));
            await Task.Run(() => Assert.Throws<InvalidOperationException>(runner.AdvanceOneTick));
            Assert.Same(initial, runner.Snapshot);
        }
        finally
        {
            ReleaseGate(runner);
        }

        Assert.Equal(0, runner.GetDiagnostics().ScheduledCommands);
        Assert.Equal(1, runner.AdvanceOneTick().Snapshot.Tick.Value);
    }

    [Fact]
    public void FullBuffer_SupersedesInPlaceAndDrainsAcrossRingWrap()
    {
        const int players = 22;
        const int lead = CommandValidation.MaximumInputLeadTicks;
        using MatchRunner runner = MatchRunner.CreateDrill(KernelFixture.Metadata(), players);
        for (int tick = 1; tick <= lead; tick++)
        {
            for (int player = 1; player <= players; player++)
            {
                Assert.True(runner.Submit(new ControllerId(player), KernelFixture.Move(player, tick, tick, 1, 0)).IsScheduled);
            }
        }

        var controller = new ControllerId(1);
        int capacity = players * lead;
        Assert.Equal(capacity, runner.GetDiagnostics().CommandBufferCapacity);
        Assert.Equal(capacity, runner.GetDiagnostics().PendingCommands);
        Assert.True(runner.Submit(controller, KernelFixture.Move(1, lead + 1, lead, -1, 0)).IsScheduled);
        Assert.Equal(CommandRejection.FutureTick,
            runner.Submit(controller, KernelFixture.Move(1, lead + 2, lead + 1, 0, 1)).Rejection);
        Assert.Equal(capacity, runner.GetDiagnostics().PendingCommands);
        Assert.Equal(players, runner.AdvanceOneTick().AppliedCommands.Count);
        Assert.True(runner.Submit(controller, KernelFixture.Move(1, lead + 2, lead + 1, 0, 1)).IsScheduled);

        IReadOnlyList<StepResult> rest = runner.AdvanceTicks(lead);
        Assert.Equal(lead, rest[^2].Snapshot.Tick.Value);
        Assert.Equal(lead + 1, rest[^2].AppliedCommands[0].Sequence);
        Assert.Equal(lead + 2, Assert.Single(rest[^1].AppliedCommands).Sequence);
        KernelDiagnostics diagnostics = runner.GetDiagnostics();
        Assert.Equal(capacity + 1, diagnostics.AppliedCommands);
        Assert.Equal(1, diagnostics.SupersededCommands);
        Assert.Equal(0, diagnostics.PendingCommands);
    }

    // Hold the guard deterministically without adding a callback to the authoritative loop.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "EnterExclusive")]
    private static extern void HoldGate(MatchRunner runner);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ExitExclusive")]
    private static extern void ReleaseGate(MatchRunner runner);

    private static void AssertMove(StepResult step, long tick, CommandEnvelope command)
    {
        Assert.Equal(tick, step.Snapshot.Tick.Value);
        Assert.Equal(command, Assert.Single(step.AppliedCommands));
        var movement = Assert.Single(step.Events);
        Assert.Equal(step.Snapshot.Tick, movement.Tick);
        Assert.Equal(0, movement.Ordinal);
        Assert.Equal(command.PlayerId, movement.PlayerId);
        Assert.Equal(SimulationEventKind.MovementIntentApplied, movement.Kind);
    }
}

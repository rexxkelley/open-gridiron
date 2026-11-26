// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using Xunit;

namespace OpenGridiron.Tests.Contracts;

public sealed class SnapshotContractTests
{
    private static readonly MatchId Match = new(1);
    private static readonly SimulationTick Tick = new(2);
    private static readonly PlayerSnapshot First = new(new(14), new(1), new(1), new(3, 4, 0), Vector3.UnitX, 0);
    private static readonly PlayerSnapshot Second = new(new(9), new(2), new(2), Vector3.Zero, Vector3.Zero, -Math.PI);
    private static readonly SimulationEvent FirstEvent = new(Tick, 0, SimulationEventKind.MovementIntentApplied, First.PlayerId);
    private static readonly SimulationEvent SecondEvent = new(Tick, 1, SimulationEventKind.MovementIntentApplied, Second.PlayerId);
    private static readonly CommandEnvelope FirstMove = new(
        ContractVersion.Current, Match, new(1), 1, Tick, First.PlayerId, new(1, 0, false));
    private static readonly CommandEnvelope SecondMove = new(
        ContractVersion.Current, Match, new(2), 4, Tick, Second.PlayerId, new(-1, 0, false));

    [Fact]
    public void SnapshotAndStep_DetachSourceCollectionsAndExposeImmutableViews()
    {
        PlayerSnapshot[] source = [First, Second];
        var snapshot = new MatchSnapshot(Match, Tick, source);
        var events = new List<SimulationEvent> { FirstEvent, SecondEvent };
        CommandEnvelope[] applied = [FirstMove, SecondMove];
        var step = new StepResult(snapshot, events, applied);

        source[0] = Second;
        events.Clear();
        applied[0] = default;
        Vector3 position = step.Snapshot.Players[0].PositionMeters;
        position.X = 99;

        Assert.Equal(new Vector3(3, 4, 0), step.Snapshot.Players[0].PositionMeters);
        Assert.Equal(new[] { First, Second }, step.Snapshot.Players);
        Assert.Equal(new[] { FirstEvent, SecondEvent }, step.Events);
        Assert.Equal(new[] { FirstMove, SecondMove }, step.AppliedCommands);
        AssertCannotReplace(step.Snapshot.Players, Second);
        AssertCannotReplace(step.Events, SecondEvent);
        AssertCannotReplace(step.AppliedCommands, SecondMove);
    }

    [Fact]
    public void Snapshot_RequiresValidMatchAndStableUniquePlayerIdentity()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new MatchSnapshot(default, Tick, [First]));
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(Match, Tick, [Second, First]));
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(Match, Tick, [First, First]));
        var duplicateEntity = new PlayerSnapshot(First.EntityId, Second.PlayerId, Second.TeamId, default, default, 0);
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(Match, Tick, [First, duplicateEntity]));
        Assert.Throws<ArgumentException>(() => new MatchSnapshot(Match, Tick, [null!]));
    }

    [Fact]
    public void EventsAndAppliedCommands_RequireConsistentTickAndOrdering()
    {
        var snapshot = new MatchSnapshot(Match, Tick, [First, Second]);
        var initialized = new MatchSnapshot(Match, default, [First, Second]);
        Assert.Empty(new StepResult(snapshot, [], []).Events);
        Assert.Throws<ArgumentOutOfRangeException>(() => new StepResult(initialized, [], []));
        Assert.Throws<ArgumentException>(() => new StepResult(snapshot, [SecondEvent, FirstEvent], [FirstMove, SecondMove]));
        Assert.Throws<ArgumentException>(() => new StepResult(snapshot, [FirstEvent, FirstEvent], [FirstMove]));
        var wrongTick = new SimulationEvent(new SimulationTick(3), 0, SimulationEventKind.MovementIntentApplied, First.PlayerId);
        Assert.Throws<ArgumentException>(() => new StepResult(snapshot, [wrongTick], [FirstMove]));
        Assert.Throws<ArgumentException>(() => new StepResult(snapshot, [FirstEvent], [SecondMove, FirstMove]));
        Assert.Throws<ArgumentException>(() => new StepResult(snapshot, [FirstEvent], [FirstMove with { MatchId = new MatchId(5) }]));
        Assert.Throws<ArgumentException>(() => new StepResult(snapshot, [FirstEvent], [FirstMove with { Intent = new(2, 0, false) }]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimulationEvent(Tick, 0, (SimulationEventKind)0, First.PlayerId));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SimulationEvent(Tick, -1, SimulationEventKind.MovementIntentApplied, First.PlayerId));
    }

    [Fact]
    public void PlayerSnapshot_RejectsDefaultIdentityAndInvalidPose()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerSnapshot(default, new(1), new(1), default, default, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerSnapshot(new(1), default, new(1), default, default, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerSnapshot(new(1), new(1), default, default, default, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerSnapshot(new(1), new(1), new(1), new(float.NaN, 0, 0), default, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerSnapshot(new(1), new(1), new(1), default, new(0, 0, float.PositiveInfinity), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerSnapshot(new(1), new(1), new(1), default, default, Math.PI));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PlayerSnapshot(new(1), new(1), new(1), default, default, double.NaN));
    }

    private static void AssertCannotReplace<T>(IReadOnlyList<T> collection, T replacement)
    {
        if (collection is IList<T> list)
        {
            Assert.Throws<NotSupportedException>(() => list[0] = replacement);
        }
    }
}

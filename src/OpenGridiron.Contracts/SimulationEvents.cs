// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;

namespace OpenGridiron.Contracts;

public enum SimulationEventKind
{
    MovementIntentApplied = 1,
    SnapStarted,
    SnapCompleted,
    PossessionAcquired,
    PossessionReleased,
    PassPreparing,
    PassReleased,
    CatchOpportunity,
    CatchCompleted,
    CatchFailed,
    BallGrounded,
    BallOut,
    PracticeRepEnded,
    ContactEngaged,
    EngagementEnded,
    BlockShed,
    TackleAttempted,
    TackleMissed,
    TackleBroken,
    CarrierDowned,
    FumbleForced,
    BallRecovered,
    PassDefended,
    Interception,
    HandoffCompleted,
    QuarterbackSacked,
    Touchdown,
    Safety,
    SimultaneousCatch,
    CarrierMoveStarted,
    CarrierMoveFailed,
    CarrierGaveUp,
    PumpFaked,
    PitchStarted
}

/// <summary>A committed fact identified within its match by tick and zero-based ordinal.</summary>
public sealed record SimulationEvent
{
    public SimulationEvent(SimulationTick tick, int ordinal, SimulationEventKind kind, PlayerId playerId)
    {
        ArgumentOutOfRangeException.ThrowIfZero(tick.Value, nameof(tick));
        ArgumentOutOfRangeException.ThrowIfNegative(ordinal);
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(playerId.Value, nameof(playerId));
        Tick = tick;
        Ordinal = ordinal;
        Kind = kind;
        PlayerId = playerId;
    }

    public SimulationTick Tick { get; }
    public int Ordinal { get; }
    public SimulationEventKind Kind { get; }
    public PlayerId PlayerId { get; }
}

/// <summary>Consistent snapshot, ordered events and replay inputs for one committed step.</summary>
public sealed class StepResult
{
    public StepResult(
        MatchSnapshot snapshot, IReadOnlyList<SimulationEvent> events, IReadOnlyList<CommandEnvelope> appliedCommands)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(appliedCommands);
        ArgumentOutOfRangeException.ThrowIfZero(snapshot.Tick.Value, nameof(snapshot));

        Snapshot = snapshot;
        Events = events.ToImmutableList();
        AppliedCommands = appliedCommands.ToImmutableList();

        int ordinal = 0;
        foreach (SimulationEvent simulationEvent in Events)
        {
            if (simulationEvent is null || simulationEvent.Tick != snapshot.Tick || simulationEvent.Ordinal != ordinal)
            {
                throw new ArgumentException("Events must match the snapshot tick and have contiguous ordinals.", nameof(events));
            }

            ordinal++;
        }

        int lastPlayerId = 0;
        foreach (CommandEnvelope command in AppliedCommands)
        {
            if (command.IntendedTick != snapshot.Tick || command.PlayerId.Value <= lastPlayerId ||
                CommandValidation.ValidateCanonical(command, snapshot.MatchId) != CommandRejection.None)
            {
                throw new ArgumentException(
                    "Applied commands must be normalized and match the snapshot match and tick, with one entry per player in player ID order.",
                    nameof(appliedCommands));
            }

            lastPlayerId = command.PlayerId.Value;
        }
    }

    public MatchSnapshot Snapshot { get; }
    public IReadOnlyList<SimulationEvent> Events { get; }
    public IReadOnlyList<CommandEnvelope> AppliedCommands { get; }
}

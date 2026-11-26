// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Kernel;

/// <summary>Match-start pose, physical inputs and optional controller binding.</summary>
public sealed record PlayerInitialization(
    PlayerSnapshot Pose, PlayerPhysicalProperties PhysicalProperties, ControllerId? ControllerId);

/// <summary>Point-in-time counters for this runner instance. They are excluded from replay state.</summary>
public readonly record struct KernelDiagnostics(
    SimulationTick Tick,
    double ElapsedSeconds,
    int EntityCount,
    int PendingCommands,
    int CommandBufferCapacity,
    long ScheduledCommands,
    long RejectedSubmissions,
    CommandRejection? LastAdmissionRejection,
    long SupersededCommands,
    long AppliedCommands,
    long ExecutionRejectedCommands,
    CommandRejection? LastExecutionRejection,
    long MovementSystemExecutions,
    long SnapshotsPublished,
    long ReplayTicks,
    long CheckpointsCaptured,
    long StateValidationFailures);

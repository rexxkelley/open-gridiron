// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Simulation.Kernel;

// All substates and snapshot collections are immutable. Planned intents, proposed poses and tapes are
// copied off the tick's scratch storage, so the next tick cannot change a previous capture.
internal sealed record DiagnosticState(
    MatchSnapshot Snapshot, RandomStreamState Random, PassingState? Passing, ContactState? Contact, PlayState? Play);

internal readonly record struct DiagnosticIntent(
    int Slot, PlayerId PlayerId, MoveIntent Move, ContactIntent Contact, bool Commanded, bool Catch);

internal readonly record struct DiagnosticRead(int Tick, PlayerId Target, int ReadNumber)
{
    [ThreadStatic]
    internal static Action<DiagnosticRead>? Observer;
}

internal sealed record DiagnosticTick(
    DiagnosticState State, ImmutableArray<DiagnosticIntent> Intents, ImmutableArray<PlayerSnapshot> ProposedPlayers, BallIntent BallAction,
    IReadOnlyList<SimulationEvent> Events, IReadOnlyList<CommandEnvelope> AppliedCommands,
    ImmutableArray<RandomDraw> Draws, ImmutableArray<MathCall> Math);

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
    ImmutableArray<RandomDraw> Draws, ImmutableArray<MathCall> Math, BallSnapshot? SteppedBall, MathSpan? ReleaseMath);

/// <summary>Half-open <c>[Start, End)</c> indices into a tick's math tape.</summary>
internal readonly record struct MathSpan(int Start, int End);

/// <summary>
/// D-075a ball-stage capture for one diagnostic tick: the free ball exactly as <c>FootballPhysics.Step</c> returned
/// it, before catch, deflection or dead-ball rules can replace it, and the math tape span of a pass release's throw
/// planning. Observation only; null outside diagnostic capture.
/// </summary>
internal sealed class DiagnosticBall
{
    [ThreadStatic]
    internal static DiagnosticBall? Current;

    private int _releaseStart = -1;

    internal BallSnapshot? Stepped { get; private set; }

    internal MathSpan? ReleaseMath { get; private set; }

    internal static void ObserveStep(BallSnapshot stepped)
    {
        if (Current is { } capture)
        {
            capture.Stepped = stepped;
        }
    }

    internal static void BeginRelease()
    {
        if (Current is { } capture && SimMath.Recorder is { } tape)
        {
            capture._releaseStart = tape.Count;
        }
    }

    internal static void EndRelease()
    {
        if (Current is { _releaseStart: >= 0 } capture && SimMath.Recorder is { } tape)
        {
            capture.ReleaseMath = new MathSpan(capture._releaseStart, tape.Count);
        }
    }
}

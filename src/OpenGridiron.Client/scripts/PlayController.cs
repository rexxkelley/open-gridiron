// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Builds typed commands for the play authority's bound controllers. Only the quarterback is bound to
/// controller 1 by <c>PlayDrill</c>; the client submits movement and an optional pass through the validated
/// envelope path and never mutates a snapshot or claims a defender it does not own.
/// </summary>
internal sealed class PlayController(IMatchHost host)
{
    private readonly Dictionary<ControllerId, long> _sequences = [];

    public CommandReceipt Submit(ControllerId controller, PlayerId player, MoveIntent intent,
        BallIntent ball = default)
    {
        MatchSnapshot snapshot = host.Snapshot;
        _sequences.TryGetValue(controller, out long sequence);
        var command = new CommandEnvelope(
            ContractVersion.Current, snapshot.MatchId, controller, checked(sequence + 1),
            new SimulationTick(checked(snapshot.Tick.Value + 1)), player, intent, ball);
        CommandReceipt receipt = host.Submit(controller, command);
        if (receipt.IsScheduled)
        {
            _sequences[controller] = command.Sequence;
        }

        return receipt;
    }
}

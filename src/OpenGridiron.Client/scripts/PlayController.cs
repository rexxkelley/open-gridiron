// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Builds tick-stamped commands for the play authority's bound controllers.
/// </summary>
internal sealed class PlayController(IMatchHost host)
{
    private readonly Dictionary<ControllerId, long> _sequences = [];

    public CommandReceipt Submit(ControllerId controller, PlayerId player, MoveIntent intent,
        BallIntent ball = default, ContactIntent contact = default)
    {
        MatchSnapshot snapshot = host.Snapshot;
        _sequences.TryGetValue(controller, out long sequence);
        var command = new CommandEnvelope(
            ContractVersion.Current, snapshot.MatchId, controller, checked(sequence + 1),
            new SimulationTick(checked(snapshot.Tick.Value + 1)), player, intent, ball, contact);
        CommandReceipt receipt = host.Submit(controller, command);
        if (receipt.IsScheduled)
        {
            _sequences[controller] = command.Sequence;
        }

        return receipt;
    }
}

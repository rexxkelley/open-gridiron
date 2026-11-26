// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>
/// Builds typed contact commands for the bound authority controllers. Movement, an optional ball action and an
/// optional contact action ride one validated CommandEnvelope; the client never mutates a snapshot.
/// </summary>
internal sealed class ContactController(IMatchHost host)
{
    private readonly Dictionary<ControllerId, long> _sequences = [];

    public CommandReceipt Submit(ControllerId controller, PlayerId player, MoveIntent intent,
        ContactIntent contact = default, BallIntent ball = default)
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

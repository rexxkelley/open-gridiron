// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;

namespace OpenGridiron.Client;

/// <summary>Builds typed QB commands; the same tick may carry movement and one ball action.</summary>
internal sealed class PassingController(IMatchHost host)
{
    private long _sequence;

    public CommandReceipt Submit(MoveIntent intent, BallIntent ball = default)
    {
        MatchSnapshot snapshot = host.Snapshot;
        var command = new CommandEnvelope(
            ContractVersion.Current, snapshot.MatchId, PracticeDrill.Controller, checked(_sequence + 1),
            new SimulationTick(checked(snapshot.Tick.Value + 1)), PracticeDrill.Player, intent, ball);
        CommandReceipt receipt = host.Submit(PracticeDrill.Controller, command);
        if (receipt.IsScheduled)
        {
            _sequence = command.Sequence;
        }

        return receipt;
    }
}

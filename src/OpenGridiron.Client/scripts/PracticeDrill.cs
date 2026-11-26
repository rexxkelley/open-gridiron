// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Content;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

internal static class PracticeDrill
{
    public const int PlayerCount = 22;
    public static ControllerId Controller { get; } = new(1);
    public static PlayerId Player { get; } = new(1);

    // Stable fixture metadata. This local drill does not publish replay recordings.
    public static ReplayMetadata Metadata { get; } = new(
        ContractVersion.Current, new MatchId(17), SimulationConfiguration.Default, new string('0', 64),
        MatchRunner.RulesId, MatchRunner.BackendId, "m0-06-practice-fixture-v1",
        "m0-06-parity-fixture", MatchRunner.RandomAlgorithmId, new DeterministicSeeds(11, 13, 42));

    public static MatchRunner Create(ResolvedContentPack? pack = null) => pack is null
        ? MatchRunner.CreateDrill(Metadata, PlayerCount)
        : ContentDrill.Create(pack, Metadata.MatchId, Metadata.Seeds,
            "m0-09-content-fixture-v1", "m0-09-content-parity-v1");
}

internal sealed class PracticeController(IMatchHost host)
{
    private long _sequence;

    public CommandReceipt Submit(MoveIntent intent)
    {
        MatchSnapshot snapshot = host.Snapshot;
        var command = new CommandEnvelope(
            ContractVersion.Current, snapshot.MatchId, PracticeDrill.Controller, checked(_sequence + 1),
            new SimulationTick(checked(snapshot.Tick.Value + 1)), PracticeDrill.Player, intent);
        CommandReceipt receipt = host.Submit(PracticeDrill.Controller, command);
        if (receipt.IsScheduled)
        {
            _sequence = command.Sequence;
        }

        return receipt;
    }
}

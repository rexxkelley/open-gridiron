// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Content;

/// <summary>Composes the current movement drill from a validated pack with one controller per player.</summary>
public static class ContentDrill
{
    public static MatchRunner Create(ResolvedContentPack pack, MatchId matchId, DeterministicSeeds seeds,
        string buildId, string environmentId) =>
        Create(pack, matchId, seeds, buildId, environmentId, MatchRunner.BackendId);

    public static MatchRunner Create(ResolvedContentPack pack, MatchId matchId, DeterministicSeeds seeds,
        string buildId, string environmentId, string backendId = MatchRunner.BackendId, double practiceRunoffMeters = 0)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var configuration = new SimulationConfiguration(pack.Configuration.SchemaVersion, pack.Configuration.TickRateHz,
            pack.Configuration.Field, practiceRunoffMeters);
        var metadata = new ReplayMetadata(
            ContractVersion.Current, matchId, configuration, pack.ContentSha256, pack.RulesId,
            backendId, buildId, environmentId, MatchRunner.RandomAlgorithmId, seeds);
        PlayerInitialization[] roster = pack.Players.Select(static player => new PlayerInitialization(
            player.Pose, player.PhysicalProperties, new ControllerId(player.Pose.PlayerId.Value))).ToArray();
        return new MatchRunner(metadata, roster);
    }
}

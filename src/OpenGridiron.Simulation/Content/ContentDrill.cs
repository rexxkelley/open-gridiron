// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Content;

/// <summary>Composes the current movement drill from a validated pack with one controller per player.</summary>
public static class ContentDrill
{
    public static MatchRunner Create(ResolvedContentPack pack, MatchId matchId, DeterministicSeeds seeds,
        string buildId, string environmentId)
    {
        ArgumentNullException.ThrowIfNull(pack);
        var metadata = new ReplayMetadata(
            ContractVersion.Current, matchId, pack.Configuration, pack.ContentSha256, pack.RulesId,
            MatchRunner.BackendId, buildId, environmentId, MatchRunner.RandomAlgorithmId, seeds);
        PlayerInitialization[] roster = pack.Players.Select(static player => new PlayerInitialization(
            player.Pose, player.PhysicalProperties, new ControllerId(player.Pose.PlayerId.Value))).ToArray();
        return new MatchRunner(metadata, roster);
    }
}

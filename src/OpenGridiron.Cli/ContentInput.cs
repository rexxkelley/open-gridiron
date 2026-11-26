// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Content;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Cli;

internal static class ContentInput
{
    internal const string InitializationKind = "content";

    internal static ResolvedContentPack Load(string path)
    {
        ContentLoadResult result = ContentPackLoader.Load(path);
        if (result.Pack is not { } pack)
        {
            throw new CliMalformedInputException(
                $"Content pack '{path}' failed validation: {string.Join(Environment.NewLine, result.Diagnostics)}");
        }

        if (pack.RulesId != MatchRunner.RulesId)
        {
            throw new CliIncompatibleException(
                $"Content pack rules '{pack.RulesId}' do not match '{MatchRunner.RulesId}'.");
        }

        return pack;
    }

    internal static void RequireSynthetic(string packId, string digest)
    {
        if (packId != ScenarioLoader.DrillContentPackId || digest != ScenarioLoader.DrillContentSha256)
        {
            throw new CliIncompatibleException(
                "Content identity does not match the built-in drill. Use --content with the declared pack.");
        }
    }

    internal static void RequireMatch(ResolvedContentPack pack, string packId, string digest,
        SimulationConfiguration configuration, int playerCount)
    {
        if (pack.PackId != packId || pack.ContentSha256 != digest ||
            pack.Configuration.SchemaVersion != configuration.SchemaVersion ||
            pack.Configuration.TickRateHz != configuration.TickRateHz ||
            pack.Configuration.Field != configuration.Field || pack.Players.Count != playerCount)
        {
            throw new CliIncompatibleException(
                "Content pack ID, gameplay digest, configuration and roster size must match the declared scenario or recording.");
        }
    }
}

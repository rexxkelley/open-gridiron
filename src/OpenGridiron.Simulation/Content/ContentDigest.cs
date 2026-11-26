// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;

namespace OpenGridiron.Simulation.Content;

/// <summary>
/// Builds the canonical gameplay digest. The format is part of the manifest schema contract; changes
/// require a new <see cref="ResolvedContentPack.DigestFormatId"/>.
/// </summary>
internal static class ContentDigest
{
    internal readonly record struct ResourceDigest(string Kind, string Path, string Sha256);

    internal readonly record struct PlayerDigest(
        int PlayerId,
        int EntityId,
        int TeamId,
        string StablePlayerId,
        string Position);

    internal static string Compute(
        string packId,
        int revision,
        string rulesId,
        int tickRateHz,
        IReadOnlyList<ResourceDigest> resources,
        IReadOnlyList<ResolvedTeam> teams,
        IReadOnlyList<PlayerDigest> players)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(teams);
        ArgumentNullException.ThrowIfNull(players);
        var canonical = new StringBuilder();
        Append(canonical, ResolvedContentPack.DigestFormatId);
        Append(canonical, "schema=" + ContentLimits.SupportedSchemaVersion.ToString(CultureInfo.InvariantCulture));
        Append(canonical, "pack=" + packId);
        Append(canonical, "revision=" + revision.ToString(CultureInfo.InvariantCulture));
        Append(canonical, "rules=" + rulesId);
        Append(canonical, "tick=" + tickRateHz.ToString(CultureInfo.InvariantCulture));
        Append(canonical, "units=length:meter;mass:kilogram;angle:radian;time:second");

        foreach (ResourceDigest resource in resources
                     .OrderBy(static item => item.Kind, StringComparer.Ordinal)
                     .ThenBy(static item => item.Path, StringComparer.Ordinal))
        {
            Append(canonical, $"resource={resource.Kind};{resource.Path};{resource.Sha256}");
        }

        foreach (ResolvedTeam team in teams)
        {
            Append(
                canonical,
                "team=" + team.TeamId.ToString(CultureInfo.InvariantCulture) + ";" + team.StableTeamId + ";" + team.DisplayName);
        }

        foreach (PlayerDigest player in players)
        {
            Append(
                canonical,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"player={player.PlayerId};{player.EntityId};{player.TeamId};{player.StablePlayerId};{player.Position}"));
        }

        byte[] hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()));
        return Convert.ToHexStringLower(hash);
    }

    private static void Append(StringBuilder builder, string line) => builder.Append(line).Append('\n');
}

// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Content;

/// <summary>A resolved team from the gameplay manifest.</summary>
public sealed record ResolvedTeam(int TeamId, string StableTeamId, string DisplayName);

/// <summary>
/// A resolved player with stable authored identity, match-local IDs and immutable match-start values.
/// </summary>
public sealed record ResolvedPlayer(
    string StablePlayerId,
    string StableTeamId,
    string DisplayName,
    string Position,
    PlayerSnapshot Pose,
    PlayerPhysicalProperties PhysicalProperties);

/// <summary>
/// Immutable match input projection. The loader publishes this only after every check passed.
/// </summary>
public sealed class ResolvedContentPack
{
    public const string DigestFormatId = "opengridiron-gameplay-v1";
    public const string DigestAlgorithmId = "sha256";

    internal ResolvedContentPack(
        string packId,
        int revision,
        int schemaVersion,
        string rulesId,
        SimulationConfiguration configuration,
        IReadOnlyList<ResolvedTeam> teams,
        IReadOnlyList<ResolvedPlayer> players,
        string contentSha256)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packId);
        ArgumentNullException.ThrowIfNull(rulesId);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(teams);
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(contentSha256);
        PackId = packId;
        Revision = revision;
        SchemaVersion = schemaVersion;
        RulesId = rulesId;
        Configuration = configuration;
        Teams = teams;
        Players = players;
        ContentSha256 = contentSha256;
    }

    public string PackId { get; }
    public int Revision { get; }
    public int SchemaVersion { get; }

    /// <summary>Versioned rules identity to copy into replay metadata.</summary>
    public string RulesId { get; }

    /// <summary>Validated simulation configuration derived from the manifest and field resource.</summary>
    public SimulationConfiguration Configuration { get; }

    public IReadOnlyList<ResolvedTeam> Teams { get; }

    /// <summary>Players ordered by ascending match-local player ID, which follows stable authored ID order.</summary>
    public IReadOnlyList<ResolvedPlayer> Players { get; }

    /// <summary>Deterministic SHA-256 gameplay digest, 64 lowercase hexadecimal characters.</summary>
    public string ContentSha256 { get; }
}

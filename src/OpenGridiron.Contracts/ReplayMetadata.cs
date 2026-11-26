// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Serialization;

namespace OpenGridiron.Contracts;

/// <summary>Explicit seeds for independent streams. The algorithm is pinned by replay metadata.</summary>
[method: JsonConstructor]
public readonly record struct DeterministicSeeds(ulong Outcomes, ulong Intelligence, ulong WorldGeneration);

/// <summary>Compatibility identity for a match replay. Checkpoint state is owned by the kernel.</summary>
public sealed record ReplayMetadata
{
    public ReplayMetadata(
        int contractVersion,
        MatchId matchId,
        SimulationConfiguration configuration,
        string contentSha256,
        string rulesId,
        string backendId,
        string buildId,
        string environmentId,
        string randomAlgorithmId,
        DeterministicSeeds seeds)
    {
        ArgumentOutOfRangeException.ThrowIfNotEqual(contractVersion, Contracts.ContractVersion.Current);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(matchId.Value, nameof(matchId));
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(contentSha256);
        if (contentSha256.Length != 64 || !contentSha256.All(char.IsAsciiHexDigitLower))
        {
            throw new ArgumentException("Expected a lowercase hexadecimal SHA-256 digest.", nameof(contentSha256));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(rulesId);
        ArgumentException.ThrowIfNullOrWhiteSpace(backendId);
        ArgumentException.ThrowIfNullOrWhiteSpace(buildId);
        ArgumentException.ThrowIfNullOrWhiteSpace(environmentId);
        ArgumentException.ThrowIfNullOrWhiteSpace(randomAlgorithmId);

        ContractVersion = contractVersion;
        MatchId = matchId;
        Configuration = configuration;
        ContentSha256 = contentSha256;
        RulesId = rulesId;
        BackendId = backendId;
        BuildId = buildId;
        EnvironmentId = environmentId;
        RandomAlgorithmId = randomAlgorithmId;
        Seeds = seeds;
    }

    public int ContractVersion { get; }
    public MatchId MatchId { get; }
    public SimulationConfiguration Configuration { get; }
    public string ContentSha256 { get; }
    public string RulesId { get; }
    public string BackendId { get; }
    public string BuildId { get; }
    public string EnvironmentId { get; }
    public string RandomAlgorithmId { get; }
    public DeterministicSeeds Seeds { get; }
}

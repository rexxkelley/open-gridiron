// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using System.Text.Json.Nodes;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Content;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Content;

public sealed class ContentIntegrationTests
{
    private static readonly MatchId TestMatch = new(1);

    [Fact]
    public void BasePack_InitializesExistingMatchRunnerWithoutCliOrClient()
    {
        ResolvedContentPack pack = ContentPackTestSupport.LoadBaseOrFail();
        ReplayMetadata metadata = CreateMetadata(pack);
        PlayerInitialization[] players = CreatePlayers(pack);

        using var runner = new MatchRunner(metadata, players);
        Assert.Equal(0, runner.Snapshot.Tick.Value);
        Assert.Equal(pack.Players.Count, runner.Snapshot.Players.Count);
        for (int i = 0; i < pack.Players.Count; i++)
        {
            Assert.Equal(pack.Players[i].Pose.PlayerId, runner.Snapshot.Players[i].PlayerId);
            Assert.Equal(pack.Players[i].Pose.EntityId, runner.Snapshot.Players[i].EntityId);
            Assert.Equal(pack.Players[i].Pose.TeamId, runner.Snapshot.Players[i].TeamId);
            Assert.Equal(pack.Players[i].Pose.PositionMeters, runner.Snapshot.Players[i].PositionMeters);
        }

        using var duplicate = new MatchRunner(metadata, CreatePlayers(pack));
        Assert.Equal(runner.ComputeStateHash(), duplicate.ComputeStateHash());

        var controller = new ControllerId(pack.Players[0].Pose.PlayerId.Value);
        var command = new CommandEnvelope(
            ContractVersion.Current,
            metadata.MatchId,
            controller,
            Sequence: 1,
            new SimulationTick(1),
            pack.Players[0].Pose.PlayerId,
            new MoveIntent(1f, 0f, false));
        Assert.True(runner.Submit(controller, command).IsScheduled);

        StepResult step = runner.AdvanceOneTick();
        CommandEnvelope applied = Assert.Single(step.AppliedCommands);
        Assert.Equal(pack.Players[0].Pose.PlayerId, applied.PlayerId);
        Assert.Equal(1, step.Snapshot.Tick.Value);
        Assert.Equal(pack.Players.Count, step.Snapshot.Players.Count);
        Assert.True(step.Snapshot.Players[0].PositionMeters.X > pack.Players[0].Pose.PositionMeters.X);
    }

    [Fact]
    public void GameplayDigest_ChangesWhenResolvedGameplayValuesChange()
    {
        ResolvedContentPack baseline = ContentPackTestSupport.LoadBaseOrFail();
        using TempPack changedPlayers = ContentPackTestSupport.Create(
            mutatePlayers: static players => players["players"]![0]!["physical"]!["massKilograms"] = 120);
        using TempPack changedRevision = ContentPackTestSupport.Create(
            mutateManifest: static manifest => manifest["revision"] = 2);

        ResolvedContentPack changed = changedPlayers.Load().Pack!;
        ResolvedContentPack revised = changedRevision.Load().Pack!;

        Assert.NotEqual(baseline.ContentSha256, changed.ContentSha256);
        Assert.NotEqual(baseline.ContentSha256, revised.ContentSha256);
        Assert.Equal(baseline.Players[0].StablePlayerId, changed.Players[0].StablePlayerId);
    }

    [Fact]
    public void GameplayDigest_IgnoresResourceDeclarationOrder()
    {
        ResolvedContentPack baseline = ContentPackTestSupport.LoadBaseOrFail();
        using TempPack reordered = ContentPackTestSupport.Create(
            mutateManifest: static manifest =>
            {
                JsonArray resources = manifest["resources"]!.AsArray();
                JsonNode first = resources[0]!.DeepClone();
                resources.RemoveAt(0);
                resources.Add(first);
            });

        ContentLoadResult result = reordered.Load();
        Assert.True(result.IsValid);
        Assert.Equal(baseline.ContentSha256, result.Pack!.ContentSha256);
    }

    [Fact]
    public void SchemaDocuments_AreValidJsonAndDeclareDraft()
    {
        string[] files = Directory.GetFiles(ContentPackTestSupport.SchemaDirectory, "*.json");
        Assert.Equal(3, files.Length);
        foreach (string file in files)
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(file));
            Assert.True(document.RootElement.TryGetProperty("$schema", out JsonElement schema));
            Assert.Contains("json-schema.org", schema.GetString(), StringComparison.Ordinal);
        }
    }

    private static ReplayMetadata CreateMetadata(ResolvedContentPack pack) => new(
        ContractVersion.Current,
        TestMatch,
        pack.Configuration,
        pack.ContentSha256,
        pack.RulesId,
        MatchRunner.BackendId,
        "m0-08-test-build-v1",
        "m0-08-test-environment-v1",
        MatchRunner.RandomAlgorithmId,
        new DeterministicSeeds(11, 13, 17));

    private static PlayerInitialization[] CreatePlayers(ResolvedContentPack pack) =>
        pack.Players
            .Select(static player => new PlayerInitialization(
                player.Pose,
                player.PhysicalProperties,
                new ControllerId(player.Pose.PlayerId.Value)))
            .ToArray();
}

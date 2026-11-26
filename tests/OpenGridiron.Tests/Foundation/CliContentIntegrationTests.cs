// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using OpenGridiron.Cli;
using OpenGridiron.Simulation.Content;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Foundation;

/// <summary>
/// End-to-end M0-09 checks for the planned <c>--content &lt;pack-directory&gt;</c> CLI path.
/// Each test first records or simulates against the real checked-in base pack. The baseline
/// (89acdfb) rejects the option as unknown, so these are expected integration failures until
/// the lead's CLI content composition lands.
/// </summary>
public sealed class CliContentIntegrationTests
{
    [Fact]
    public void Simulate_WithBaseContentAndExistingScenario_UsesPackRosterIdentityAndSeeds()
    {
        ResolvedContentPack pack = FoundationTestSupport.LoadBaseContent();
        using var workspace = new FoundationWorkspace();
        string scenarioPath = workspace.CreateScenario(pack);

        FoundationCliRun run = FoundationTestSupport.RunAsFixture(
            "simulate",
            "--scenario", scenarioPath,
            "--content", FoundationTestSupport.BaseContentDirectory,
            "--json");

        JsonElement result = FoundationTestSupport.AssertSuccess(run);
        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(22, result.GetProperty("playerCount").GetInt32());
        Assert.Equal(FoundationTestSupport.ScenarioPlayerCount, pack.Players.Count);
        Assert.Equal(FoundationTestSupport.ScenarioTicks, result.GetProperty("ticks").GetInt32());
        Assert.Equal(FoundationTestSupport.ScenarioTicks, result.GetProperty("finalTick").GetInt64());
        Assert.Equal(2, result.GetProperty("appliedCommandCount").GetInt32());
        Assert.Equal(2, result.GetProperty("eventCount").GetInt32());
        FoundationTestSupport.AssertSha256(result.GetProperty("tickZeroHash").GetString());
        FoundationTestSupport.AssertSha256(result.GetProperty("finalHash").GetString());

        JsonElement metadata = result.GetProperty("metadata");
        Assert.Equal(pack.ContentSha256, metadata.GetProperty("contentSha256").GetString());
        Assert.Equal(pack.RulesId, metadata.GetProperty("rulesId").GetString());
        Assert.Equal(MatchRunner.RulesId, metadata.GetProperty("rulesId").GetString());
        Assert.Equal(FoundationTestSupport.ScenarioMatchId, metadata.GetProperty("matchId").GetInt32());
        JsonElement seeds = metadata.GetProperty("seeds");
        Assert.Equal(FoundationTestSupport.OutcomesSeed, seeds.GetProperty("outcomes").GetUInt64());
        Assert.Equal(FoundationTestSupport.IntelligenceSeed, seeds.GetProperty("intelligence").GetUInt64());
        Assert.Equal(FoundationTestSupport.WorldGenerationSeed, seeds.GetProperty("worldGeneration").GetUInt64());

        JsonElement configuration = metadata.GetProperty("configuration");
        Assert.Equal(pack.Configuration.SchemaVersion, configuration.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(pack.Configuration.TickRateHz, configuration.GetProperty("tickRateHz").GetInt32());
        JsonElement field = configuration.GetProperty("field");
        Assert.Equal(
            pack.Configuration.Field.GoalLineDistanceMeters,
            field.GetProperty("goalLineDistanceMeters").GetDouble(), 12);
        Assert.Equal(
            pack.Configuration.Field.EndZoneDepthMeters,
            field.GetProperty("endZoneDepthMeters").GetDouble(), 12);
        Assert.Equal(pack.Configuration.Field.WidthMeters, field.GetProperty("widthMeters").GetDouble(), 12);

        JsonElement[] players = FoundationTestSupport.ArrayItems(
            result.GetProperty("finalSnapshot"), "players");
        Assert.Equal(22, players.Length);
        for (int index = 0; index < players.Length; index++)
        {
            AssertOrderedIdentity(players[index], pack.Players[index], index + 1);
        }

        Assert.True(
            players[0].GetProperty("positionMeters").GetProperty("x").GetDouble()
            > pack.Players[0].Pose.PositionMeters.X,
            "The scheduled +X input should move content player 1.");
    }

    [Fact]
    public void Record_WithBaseContent_PreservesScheduleEventsOwnershipAndReplayHash()
    {
        ResolvedContentPack pack = FoundationTestSupport.LoadBaseContent();
        using var workspace = new FoundationWorkspace();
        string scenarioPath = workspace.CreateScenario(pack);
        string recordingPath = workspace.PathFor("content.recording.json");

        FoundationCliRun run = FoundationTestSupport.RunAsFixture(
            "record",
            "--scenario", scenarioPath,
            "--content", FoundationTestSupport.BaseContentDirectory,
            "--output", recordingPath,
            "--json");

        JsonElement result = FoundationTestSupport.AssertSuccess(run);
        Assert.Equal(pack.ContentSha256, result.GetProperty("metadata").GetProperty("contentSha256").GetString());

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(recordingPath));
        JsonElement root = document.RootElement;
        Assert.Equal("opengridiron.replay", root.GetProperty("format").GetString());
        Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());

        JsonElement metadata = root.GetProperty("metadata");
        Assert.Equal(pack.ContentSha256, metadata.GetProperty("contentSha256").GetString());
        Assert.Equal(pack.RulesId, metadata.GetProperty("rulesId").GetString());
        Assert.Equal(MatchRunner.RulesId, metadata.GetProperty("rulesId").GetString());
        Assert.Equal(FoundationTestSupport.ScenarioMatchId, metadata.GetProperty("matchId").GetInt32());
        Assert.Equal(
            FoundationTestSupport.OutcomesSeed,
            metadata.GetProperty("seeds").GetProperty("outcomes").GetUInt64());

        JsonElement initialization = root.GetProperty("initialization");
        Assert.Equal(pack.PackId, initialization.GetProperty("contentPackId").GetString());
        Assert.Equal(22, initialization.GetProperty("playerCount").GetInt32());

        JsonElement initialSnapshot = root.GetProperty("initialSnapshot");
        Assert.Equal(0, initialSnapshot.GetProperty("tick").GetInt64());
        Assert.Equal(FoundationTestSupport.ScenarioMatchId, initialSnapshot.GetProperty("matchId").GetInt32());
        JsonElement[] initialPlayers = FoundationTestSupport.ArrayItems(initialSnapshot, "players");
        Assert.Equal(22, initialPlayers.Length);
        for (int index = 0; index < initialPlayers.Length; index++)
        {
            JsonElement player = initialPlayers[index];
            ResolvedPlayer expected = pack.Players[index];
            AssertOrderedIdentity(player, expected, index + 1);
            Assert.Equal(expected.Pose.PositionMeters.X, player.GetProperty("positionMeters").GetProperty("x").GetDouble(), 6);
            Assert.Equal(expected.Pose.PositionMeters.Y, player.GetProperty("positionMeters").GetProperty("y").GetDouble(), 6);
            Assert.Equal(0.0, player.GetProperty("positionMeters").GetProperty("z").GetDouble(), 6);
            Assert.Equal(0.0, player.GetProperty("velocityMetersPerSecond").GetProperty("x").GetDouble(), 6);
            Assert.Equal(0.0, player.GetProperty("velocityMetersPerSecond").GetProperty("y").GetDouble(), 6);
            Assert.Equal(0.0, player.GetProperty("velocityMetersPerSecond").GetProperty("z").GetDouble(), 6);
            Assert.Equal(expected.Pose.HeadingRadians, player.GetProperty("headingRadians").GetDouble(), 12);
        }

        JsonElement[] ticks = FoundationTestSupport.ArrayItems(root, "ticks");
        Assert.Equal(3, ticks.Length);
        for (int index = 0; index < ticks.Length; index++)
        {
            JsonElement tick = ticks[index];
            Assert.Equal(index + 1, tick.GetProperty("tick").GetInt64());
            FoundationTestSupport.AssertSha256(tick.GetProperty("hash").GetString());
            AssertAppliedOwnership(tick);
        }

        AssertTickOne(ticks[0]);
        Assert.Empty(FoundationTestSupport.ArrayItems(ticks[1], "appliedCommands"));
        Assert.Empty(FoundationTestSupport.ArrayItems(ticks[1], "events"));
        AssertTickThree(ticks[2]);

        Assert.Equal(ticks[^1].GetProperty("hash").GetString(), root.GetProperty("finalHash").GetString());
        Assert.Equal(
            result.GetProperty("finalHash").GetString(),
            root.GetProperty("finalHash").GetString());
        Assert.Equal(3, root.GetProperty("finalSnapshot").GetProperty("tick").GetInt64());
        Assert.Equal(22, FoundationTestSupport.ArrayItems(root.GetProperty("finalSnapshot"), "players").Length);
    }

    [Fact]
    public void Record_WithTwoContentPlayersAtOneTick_AppliesCommandsInPlayerOrder()
    {
        ResolvedContentPack pack = FoundationTestSupport.LoadBaseContent();
        using var workspace = new FoundationWorkspace();
        string scenarioPath = workspace.CreateScenario(
            pack,
            static scenario =>
            {
                var secondPlayerInput = new System.Text.Json.Nodes.JsonObject
                {
                    ["tick"] = 1,
                    ["player"] = 2,
                    ["controller"] = 2,
                    ["sequence"] = 1,
                    ["longitudinal"] = -1.0,
                    ["lateral"] = 0.0,
                    ["sprint"] = false
                };
                // Deliberately out of JSON order; the loader must sort by tick then player.
                scenario["inputs"]!.AsArray().Insert(0, secondPlayerInput);
            });
        string recordingPath = workspace.PathFor("ordered.recording.json");

        FoundationCliRun run = FoundationTestSupport.RunAsFixture(
            "record",
            "--scenario", scenarioPath,
            "--content", FoundationTestSupport.BaseContentDirectory,
            "--output", recordingPath,
            "--json");
        JsonElement result = FoundationTestSupport.AssertSuccess(run);
        Assert.Equal(3, result.GetProperty("appliedCommandCount").GetInt32());
        Assert.Equal(3, result.GetProperty("eventCount").GetInt32());

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(recordingPath));
        JsonElement[] ticks = FoundationTestSupport.ArrayItems(document.RootElement, "ticks");
        Assert.Equal(3, ticks.Length);

        JsonElement[] firstTickCommands = FoundationTestSupport.ArrayItems(ticks[0], "appliedCommands");
        Assert.Equal(2, firstTickCommands.Length);
        Assert.Equal([1, 2], firstTickCommands.Select(static command => command.GetProperty("playerId").GetInt32()));
        Assert.Equal([1, 2], firstTickCommands.Select(static command => command.GetProperty("controllerId").GetInt32()));
        Assert.Equal([1L, 1L], firstTickCommands.Select(static command => command.GetProperty("sequence").GetInt64()));

        JsonElement[] firstTickEvents = FoundationTestSupport.ArrayItems(ticks[0], "events");
        Assert.Equal(2, firstTickEvents.Length);
        Assert.Equal([1, 2], firstTickEvents.Select(static simulationEvent => simulationEvent.GetProperty("playerId").GetInt32()));
        Assert.Equal([0, 1], firstTickEvents.Select(static simulationEvent => simulationEvent.GetProperty("ordinal").GetInt32()));

        JsonElement lastCommand = Assert.Single(FoundationTestSupport.ArrayItems(ticks[2], "appliedCommands"));
        Assert.Equal(1, lastCommand.GetProperty("playerId").GetInt32());
        Assert.Equal(2, lastCommand.GetProperty("sequence").GetInt64());
        Assert.Equal(3, lastCommand.GetProperty("intendedTick").GetInt64());
    }

    [Fact]
    public void ContentRecording_VerifiesOfflineAfterTheInstalledPackIsRemoved()
    {
        using TempContentPack installedPack = TempContentPack.Create(
            mutatePlayers: static players => players["players"]![0]!["physical"]!["massKilograms"] = 120.0);
        using var workspace = new FoundationWorkspace();
        string scenarioPath = workspace.CreateScenario(installedPack.Pack);
        string recordingPath = workspace.PathFor("offline.recording.json");

        FoundationCliRun record = FoundationTestSupport.RunAsFixture(
            "record",
            "--scenario", scenarioPath,
            "--content", installedPack.Directory,
            "--output", recordingPath,
            "--json");
        _ = FoundationTestSupport.AssertSuccess(record);

        string finalHash;
        using (JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(recordingPath)))
        {
            finalHash = document.RootElement.GetProperty("finalHash").GetString()!;
        }

        installedPack.Dispose();
        Assert.False(Directory.Exists(installedPack.Directory), "The generated pack should be gone for the offline check.");

        FoundationCliRun verify = FoundationTestSupport.RunAsFixture(
            "verify", recordingPath,
            "--expected-hash", finalHash,
            "--json");

        JsonElement verified = FoundationTestSupport.AssertSuccess(verify);
        Assert.True(verified.GetProperty("verified").GetBoolean());
        Assert.Equal(finalHash, verified.GetProperty("finalHash").GetString());
        Assert.Equal(3, verified.GetProperty("ticksVerified").GetInt32());
        Assert.Equal(22, FoundationTestSupport.ArrayItems(verified.GetProperty("finalSnapshot"), "players").Length);
    }

    [Theory]
    [InlineData("verify")]
    [InlineData("replay")]
    public void ContentRecording_AcceptsMatchingInstalledPackForVerifyAndReplay(string command)
    {
        ResolvedContentPack pack = FoundationTestSupport.LoadBaseContent();
        using var workspace = new FoundationWorkspace();
        string scenarioPath = workspace.CreateScenario(pack);
        string recordingPath = workspace.PathFor($"{command}.recording.json");

        FoundationCliRun record = FoundationTestSupport.RunAsFixture(
            "record",
            "--scenario", scenarioPath,
            "--content", FoundationTestSupport.BaseContentDirectory,
            "--output", recordingPath,
            "--json");
        JsonElement recorded = FoundationTestSupport.AssertSuccess(record);
        string finalHash = recorded.GetProperty("finalHash").GetString()!;

        FoundationCliRun run = FoundationTestSupport.RunAsFixture(
            command, recordingPath,
            "--content", FoundationTestSupport.BaseContentDirectory,
            "--expected-hash", finalHash,
            "--json");

        JsonElement result = FoundationTestSupport.AssertSuccess(run);
        Assert.True(result.GetProperty("verified").GetBoolean());
        Assert.Equal(finalHash, result.GetProperty("finalHash").GetString());
        Assert.Equal(pack.ContentSha256, result.GetProperty("metadata").GetProperty("contentSha256").GetString());
    }

    [Fact]
    public void Record_WithNonReferenceContentConfiguration_RecordsPackConfiguration()
    {
        using TempContentPack installedPack = TempContentPack.Create(
            mutateManifest: static manifest => manifest["tickRateHz"] = 50,
            mutateField: static field => field["widthMeters"] = 45.0);
        using var workspace = new FoundationWorkspace();
        string scenarioPath = workspace.CreateScenario(installedPack.Pack);
        string recordingPath = workspace.PathFor("configured.recording.json");

        FoundationCliRun record = FoundationTestSupport.RunAsFixture(
            "record",
            "--scenario", scenarioPath,
            "--content", installedPack.Directory,
            "--output", recordingPath,
            "--json");
        JsonElement recorded = FoundationTestSupport.AssertSuccess(record);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(recordingPath));
        JsonElement metadata = document.RootElement.GetProperty("metadata");
        Assert.Equal(installedPack.Pack.ContentSha256, metadata.GetProperty("contentSha256").GetString());
        Assert.Equal(50, metadata.GetProperty("configuration").GetProperty("tickRateHz").GetInt32());
        JsonElement field = metadata.GetProperty("configuration").GetProperty("field");
        Assert.Equal(45.0, field.GetProperty("widthMeters").GetDouble(), 12);
        Assert.Equal(
            installedPack.Pack.Configuration.Field.GoalLineDistanceMeters,
            field.GetProperty("goalLineDistanceMeters").GetDouble(), 12);
        Assert.Equal(
            installedPack.Pack.Configuration.Field.EndZoneDepthMeters,
            field.GetProperty("endZoneDepthMeters").GetDouble(), 12);
        JsonElement seeds = metadata.GetProperty("seeds");
        Assert.Equal(FoundationTestSupport.OutcomesSeed, seeds.GetProperty("outcomes").GetUInt64());
        Assert.Equal(FoundationTestSupport.IntelligenceSeed, seeds.GetProperty("intelligence").GetUInt64());
        Assert.Equal(FoundationTestSupport.WorldGenerationSeed, seeds.GetProperty("worldGeneration").GetUInt64());

        string finalHash = recorded.GetProperty("finalHash").GetString()!;
        FoundationCliRun verify = FoundationTestSupport.RunAsFixture(
            "verify", recordingPath,
            "--expected-hash", finalHash,
            "--json");
        JsonElement verified = FoundationTestSupport.AssertSuccess(verify);
        Assert.True(verified.GetProperty("verified").GetBoolean());
        Assert.Equal(finalHash, verified.GetProperty("finalHash").GetString());
    }

    private static void AssertOrderedIdentity(JsonElement player, ResolvedPlayer expected, int expectedId)
    {
        Assert.Equal(expectedId, player.GetProperty("playerId").GetInt32());
        Assert.Equal(expectedId, player.GetProperty("entityId").GetInt32());
        Assert.Equal(expected.Pose.TeamId.Value, player.GetProperty("teamId").GetInt32());
    }

    private static void AssertAppliedOwnership(JsonElement tick)
    {
        int[] playerIds = FoundationTestSupport.ArrayItems(tick, "appliedCommands")
            .Select(static command => command.GetProperty("playerId").GetInt32())
            .ToArray();
        Assert.Equal(playerIds.OrderBy(static id => id), playerIds);
        foreach (JsonElement command in FoundationTestSupport.ArrayItems(tick, "appliedCommands"))
        {
            Assert.Equal(
                command.GetProperty("playerId").GetInt32(),
                command.GetProperty("controllerId").GetInt32());
            Assert.Equal(1, command.GetProperty("playerId").GetInt32());
        }
    }

    private static void AssertTickOne(JsonElement tick)
    {
        JsonElement command = Assert.Single(FoundationTestSupport.ArrayItems(tick, "appliedCommands"));
        Assert.Equal(1, command.GetProperty("controllerId").GetInt32());
        Assert.Equal(1, command.GetProperty("playerId").GetInt32());
        Assert.Equal(1, command.GetProperty("sequence").GetInt64());
        Assert.Equal(1, command.GetProperty("intendedTick").GetInt64());
        Assert.Equal(1.0, command.GetProperty("intent").GetProperty("longitudinal").GetDouble(), 6);
        Assert.Equal(0.0, command.GetProperty("intent").GetProperty("lateral").GetDouble(), 6);
        Assert.False(command.GetProperty("intent").GetProperty("sprint").GetBoolean());

        JsonElement simulationEvent = Assert.Single(FoundationTestSupport.ArrayItems(tick, "events"));
        Assert.Equal(1, simulationEvent.GetProperty("tick").GetInt64());
        Assert.Equal(0, simulationEvent.GetProperty("ordinal").GetInt32());
        Assert.Equal("MovementIntentApplied", simulationEvent.GetProperty("kind").GetString());
        Assert.Equal(1, simulationEvent.GetProperty("playerId").GetInt32());
    }

    private static void AssertTickThree(JsonElement tick)
    {
        JsonElement command = Assert.Single(FoundationTestSupport.ArrayItems(tick, "appliedCommands"));
        Assert.Equal(1, command.GetProperty("controllerId").GetInt32());
        Assert.Equal(1, command.GetProperty("playerId").GetInt32());
        Assert.Equal(2, command.GetProperty("sequence").GetInt64());
        Assert.Equal(3, command.GetProperty("intendedTick").GetInt64());
        Assert.Equal(0.0, command.GetProperty("intent").GetProperty("longitudinal").GetDouble(), 6);
        Assert.Equal(1.0, command.GetProperty("intent").GetProperty("lateral").GetDouble(), 6);
        Assert.False(command.GetProperty("intent").GetProperty("sprint").GetBoolean());

        JsonElement simulationEvent = Assert.Single(FoundationTestSupport.ArrayItems(tick, "events"));
        Assert.Equal(3, simulationEvent.GetProperty("tick").GetInt64());
        Assert.Equal(0, simulationEvent.GetProperty("ordinal").GetInt32());
        Assert.Equal("MovementIntentApplied", simulationEvent.GetProperty("kind").GetString());
        Assert.Equal(1, simulationEvent.GetProperty("playerId").GetInt32());
    }
}

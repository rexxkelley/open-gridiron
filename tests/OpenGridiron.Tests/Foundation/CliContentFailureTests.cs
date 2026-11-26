// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using OpenGridiron.Simulation.Content;
using Xunit;

namespace OpenGridiron.Tests.Foundation;

/// <summary>
/// Negative M0-09 checks for the planned content selector path: the scenario selects an
/// installed pack by pack ID, gameplay digest and field/tick configuration, and the pack's
/// rules and roster must agree with the scenario and the running kernel. Every test asserts
/// that the baseline "Unknown option '--content'" failure is not mistaken for a content result.
/// </summary>
public sealed class CliContentFailureTests
{
    [Fact]
    public void Simulate_ScenarioDigestMismatch_IsRejected()
    {
        ResolvedContentPack pack = FoundationTestSupport.LoadBaseContent();
        using var workspace = new FoundationWorkspace();
        string scenarioPath = workspace.CreateScenario(
            pack, static scenario => scenario["contentSha256"] = new string('0', 64));

        FoundationCliRun run = FoundationTestSupport.RunAsFixture(
            "simulate",
            "--scenario", scenarioPath,
            "--content", FoundationTestSupport.BaseContentDirectory,
            "--json");

        FoundationTestSupport.AssertRejectedContentRun(run, "digest", "sha256", "content");
    }

    [Fact]
    public void Simulate_ScenarioPackIdMismatch_IsRejected()
    {
        ResolvedContentPack pack = FoundationTestSupport.LoadBaseContent();
        using var workspace = new FoundationWorkspace();
        string scenarioPath = workspace.CreateScenario(
            pack, static scenario => scenario["contentPackId"] = "og.base.other");

        FoundationCliRun run = FoundationTestSupport.RunAsFixture(
            "simulate",
            "--scenario", scenarioPath,
            "--content", FoundationTestSupport.BaseContentDirectory,
            "--json");

        FoundationTestSupport.AssertRejectedContentRun(run, "pack", "contentPackId", "content");
    }

    [Fact]
    public void Simulate_ScenarioFieldConfigurationMismatch_IsRejected()
    {
        using TempContentPack changedPack = TempContentPack.Create(
            mutateField: static field => field["widthMeters"] = 45.0);
        using var workspace = new FoundationWorkspace();
        string scenarioPath = workspace.CreateScenario(changedPack.Pack, matchConfiguration: false);

        FoundationCliRun run = FoundationTestSupport.RunAsFixture(
            "simulate",
            "--scenario", scenarioPath,
            "--content", changedPack.Directory,
            "--json");

        FoundationTestSupport.AssertRejectedContentRun(run, "field", "configuration", "width");
    }

    [Fact]
    public void Simulate_ContentRosterSmallerThanScenario_IsRejected()
    {
        using TempContentPack shortenedPack = TempContentPack.Create(
            mutatePlayers: static players => players["players"]!.AsArray().RemoveAt(21));
        using var workspace = new FoundationWorkspace();
        string scenarioPath = workspace.CreateScenario(shortenedPack.Pack);

        FoundationCliRun run = FoundationTestSupport.RunAsFixture(
            "simulate",
            "--scenario", scenarioPath,
            "--content", shortenedPack.Directory,
            "--json");

        FoundationTestSupport.AssertRejectedContentRun(run, "player", "roster", "count");
    }

    [Fact]
    public void Simulate_ContentRulesDifferentFromKernel_IsRejected()
    {
        using TempContentPack foreignRulesPack = TempContentPack.Create(
            mutateManifest: static manifest => manifest["rulesId"] = "m0-04-movement-v2");
        using var workspace = new FoundationWorkspace();
        string scenarioPath = workspace.CreateScenario(foreignRulesPack.Pack);

        FoundationCliRun run = FoundationTestSupport.RunAsFixture(
            "simulate",
            "--scenario", scenarioPath,
            "--content", foreignRulesPack.Directory,
            "--json");

        FoundationTestSupport.AssertRejectedContentRun(run, "rules", "content");
    }

    [Fact]
    public void Verify_ChangedInstalledPack_IsRejected()
    {
        ResolvedContentPack pack = FoundationTestSupport.LoadBaseContent();
        using var workspace = new FoundationWorkspace();
        string scenarioPath = workspace.CreateScenario(pack);
        string recordingPath = workspace.PathFor("changed-content.recording.json");

        FoundationCliRun record = FoundationTestSupport.RunAsFixture(
            "record",
            "--scenario", scenarioPath,
            "--content", FoundationTestSupport.BaseContentDirectory,
            "--output", recordingPath,
            "--json");
        JsonElement recorded = FoundationTestSupport.AssertSuccess(record);
        string finalHash = recorded.GetProperty("finalHash").GetString()!;

        using TempContentPack changedPack = TempContentPack.Create(
            mutatePlayers: static players => players["players"]![0]!["physical"]!["massKilograms"] = 120.0);
        Assert.NotEqual(pack.ContentSha256, changedPack.Pack.ContentSha256);

        FoundationCliRun verify = FoundationTestSupport.RunAsFixture(
            "verify", recordingPath,
            "--content", changedPack.Directory,
            "--expected-hash", finalHash,
            "--json");

        FoundationTestSupport.AssertRejectedContentRun(verify, "content", "digest", "pack");
    }
}

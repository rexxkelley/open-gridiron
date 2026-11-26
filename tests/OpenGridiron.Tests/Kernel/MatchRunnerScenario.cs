// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Kernel;

/// <summary>Shared inputs and assertions for the M0-04 kernel acceptance tests.</summary>
internal static class MatchRunnerScenario
{
    internal static readonly MatchId DefaultMatch = new(1);

    internal static ReplayMetadata Metadata(
        ulong seed = 42,
        SimulationConfiguration? configuration = null,
        MatchId? matchId = null) => new(
        ContractVersion.Current,
        matchId ?? DefaultMatch,
        configuration ?? SimulationConfiguration.Default,
        new string('a', 64),
        MatchRunner.RulesId,
        MatchRunner.BackendId,
        "test-build",
        "test-environment",
        MatchRunner.RandomAlgorithmId,
        new DeterministicSeeds(seed, seed + 1, seed + 2));

    internal static MatchRunner CreateDrill(
        int playerCount = 1,
        ulong seed = 42,
        SimulationConfiguration? configuration = null) =>
        MatchRunner.CreateDrill(Metadata(seed, configuration), playerCount);

    internal static MatchRunner SharedControllerMatch(ulong seed = 42) => new(
        Metadata(seed),
        [NewPlayer(1, new ControllerId(1)), NewPlayer(2, new ControllerId(1))]);

    internal static PlayerInitialization NewPlayer(
        int id,
        ControllerId? controller,
        float x = 0f,
        float y = 0f) => new(
        new PlayerSnapshot(
            new EntityId(id),
            new PlayerId(id),
            new TeamId(1),
            new Vector3(x, y, 0f),
            Vector3.Zero,
            0d),
        new PlayerPhysicalProperties(100f, 8f, 9f, 4f, 6f, 3f),
        controller);

    internal static CommandEnvelope Command(
        long sequence = 1,
        long intendedTick = 1,
        int player = 1,
        int controller = 1,
        float longitudinal = 1f,
        float lateral = 0f,
        bool sprint = false,
        int schemaVersion = ContractVersion.Current,
        MatchId? matchId = null) => new(
        schemaVersion,
        matchId ?? DefaultMatch,
        new ControllerId(controller),
        sequence,
        new SimulationTick(intendedTick),
        new PlayerId(player),
        new MoveIntent(longitudinal, lateral, sprint));

    internal static void AssertRejected(CommandReceipt receipt, CommandRejection expected)
    {
        Assert.False(receipt.IsScheduled);
        Assert.Equal(expected, receipt.Rejection);
    }

    internal static void AssertClose(float expected, float actual, float tolerance = 1e-5f) =>
        Assert.True(
            MathF.Abs(expected - actual) <= tolerance,
            $"Expected {expected} but found {actual} within tolerance {tolerance}.");

    internal static void AssertClose(double expected, double actual, double tolerance = 1e-9) =>
        Assert.True(
            Math.Abs(expected - actual) <= tolerance,
            $"Expected {expected} but found {actual} within tolerance {tolerance}.");
}

// SPDX-License-Identifier: GPL-3.0-only

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Content;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

internal static class PracticeDrill
{
    public const int PlayerCount = 22;
    private const double RunoffMeters = SimulationConfiguration.DefaultPracticeRunoffMeters;
    public static ControllerId Controller { get; } = new(1);
    public static PlayerId Player { get; } = new(1);

    // Stable fixture metadata. This local drill does not publish replay recordings.
    public static ReplayMetadata Metadata { get; } = new(
        ContractVersion.Current, new MatchId(17), SimulationConfiguration.Default, new string('0', 64),
        MatchRunner.RulesId, MatchRunner.BackendId, "m0-06-practice-fixture-v1",
        "m0-06-parity-fixture", MatchRunner.RandomAlgorithmId, new DeterministicSeeds(11, 13, 42));

    public static MatchRunner Create(ResolvedContentPack? pack = null) => pack is null
        ? MatchRunner.CreateDrill(Metadata, PlayerCount)
        : ContentDrill.Create(pack, Metadata.MatchId, Metadata.Seeds,
            "m0-09-content-fixture-v1", "m0-09-content-parity-v1");

    public static string ProfileName(int profile) => profile switch
    {
        0 => "Authored roster",
        1 => "Wide receiver",
        2 => "Running back",
        3 => "Quarterback",
        4 => "Linebacker",
        5 => "Offensive lineman",
        _ => throw new ArgumentOutOfRangeException(nameof(profile))
    };

    public static PlayerPhysicalProperties PhysicalProfile(ResolvedContentPack? pack, int profile) => profile switch
    {
        0 when pack is not null => pack.Players[0].PhysicalProperties,
        1 => LocomotionProfiles.WideReceiver,
        2 => LocomotionProfiles.RunningBack,
        3 => LocomotionProfiles.Quarterback,
        4 => LocomotionProfiles.Linebacker,
        5 => LocomotionProfiles.OffensiveLineman,
        _ => throw new ArgumentOutOfRangeException(nameof(profile))
    };

    public static MatchRunner CreateLocomotion(ResolvedContentPack? pack, int profile)
    {
        const string environment = "m1-client-practice-v1";
        if (pack is not null && profile == 0)
        {
            return ContentDrill.Create(pack, Metadata.MatchId, Metadata.Seeds, "m1-authored-practice-v1",
                environment, MatchRunner.LocomotionBackendId, RunoffMeters);
        }

        SimulationConfiguration basis = pack?.Configuration ?? Metadata.Configuration;
        var metadata = new ReplayMetadata(ContractVersion.Current, Metadata.MatchId,
            new SimulationConfiguration(basis.SchemaVersion, basis.TickRateHz, basis.Field, RunoffMeters),
            pack?.ContentSha256 ?? Metadata.ContentSha256, pack?.RulesId ?? Metadata.RulesId, MatchRunner.LocomotionBackendId,
            $"m1-practice-profile-{profile}-v1", environment, Metadata.RandomAlgorithmId, Metadata.Seeds);
        if (pack is null && profile == 1)
        {
            return MatchRunner.CreateDrill(metadata, PlayerCount);
        }

        PlayerPhysicalProperties physical = PhysicalProfile(pack, profile);
        using var synthetic = pack is null ? MatchRunner.CreateDrill(metadata, PlayerCount) : null;
        PlayerInitialization[] roster = pack is null
            ? synthetic!.Snapshot.Players.Select(pose => Initialize(pose, LocomotionProfiles.WideReceiver)).ToArray()
            : pack.Players.Select(player => Initialize(player.Pose, player.PhysicalProperties)).ToArray();
        return new MatchRunner(metadata, roster);

        PlayerInitialization Initialize(PlayerSnapshot pose, PlayerPhysicalProperties original) =>
            new(pose, pose.PlayerId == Player ? physical : original, new ControllerId(pose.PlayerId.Value));
    }
}

internal sealed class PracticeController(IMatchHost host)
{
    private long _sequence;

    public CommandReceipt Submit(MoveIntent intent)
    {
        MatchSnapshot snapshot = host.Snapshot;
        var command = new CommandEnvelope(
            ContractVersion.Current, snapshot.MatchId, PracticeDrill.Controller, checked(_sequence + 1),
            new SimulationTick(checked(snapshot.Tick.Value + 1)), PracticeDrill.Player, intent);
        CommandReceipt receipt = host.Submit(PracticeDrill.Controller, command);
        if (receipt.IsScheduled)
        {
            _sequence = command.Sequence;
        }

        return receipt;
    }
}

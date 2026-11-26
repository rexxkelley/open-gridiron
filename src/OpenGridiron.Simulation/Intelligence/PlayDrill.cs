// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>Constructs one 11v11 assignment-driven play repetition for the client and headless drivers.</summary>
public static class PlayDrill
{
    public const string BackendId = "m4-play-v2";
    public static PlayerId QuarterbackId { get; } = new(1);
    public static ControllerId Controller { get; } = new(1);

    public static MatchRunner Create(PlayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        var configuration = new SimulationConfiguration(1, 60, FieldDimensions.Reference,
            SimulationConfiguration.DefaultPracticeRunoffMeters);
        var metadata = new ReplayMetadata(ContractVersion.Current, new MatchId(41), configuration,
            ContentDigest(options), MatchRunner.RulesId, BackendId, "m4-play-practice",
            "m4-practice-local", MatchRunner.RandomAlgorithmId,
            new DeterministicSeeds(options.Seed, options.Seed ^ 0xA8539FUL, options.Seed ^ 0x1AEC2BUL));
        PlayerInitialization[] roster = BuildRoster(options);
        return new MatchRunner(metadata, roster, options);
    }

    /// <summary>Deterministic content identity for the joined play pair and coverage shell.</summary>
    public static string ContentDigest(PlayOptions options)
    {
        string offense = PlaybookLoader.ComputeDigest(options.Offense);
        string defense = PlaybookLoader.ComputeDigest(options.Defense);
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Concat(offense, defense, options.Shell.ToString())));
        return Convert.ToHexStringLower(bytes);
    }

    private static PlayerInitialization[] BuildRoster(PlayOptions options)
    {
        var roster = new PlayerInitialization[options.Offense.Slots.Count + options.Defense.Slots.Count];
        for (int slot = 0; slot < roster.Length; slot++)
        {
            bool offense = slot < options.Offense.Slots.Count;
            PlayDefinition definition = offense ? options.Offense : options.Defense;
            int local = offense ? slot : slot - options.Offense.Slots.Count;
            PlaySlot source = definition.Slots[local];
            Vector3 position = new(source.AlignmentMeters.X, source.AlignmentMeters.Y, 0);
            double heading = offense ? 0 : -Math.PI;
            ControllerId? controller = offense
                ? local == 0 || !options.ScriptedQuarterback && source.Eligible ? Controller : null
                : !options.ScriptedQuarterback ? new ControllerId(2) : null;
            roster[slot] = new PlayerInitialization(
                new PlayerSnapshot(new EntityId(slot + 1), new PlayerId(slot + 1),
                    new TeamId(offense ? 1 : 2), position, Vector3.Zero, heading),
                PhysicalFor(source.Role, offense),
                controller);
        }

        return roster;
    }

    private static PlayerPhysicalProperties PhysicalFor(PositionRole role, bool offense) => role switch
    {
        PositionRole.Quarterback => LocomotionProfiles.Quarterback,
        PositionRole.RunningBack or PositionRole.Fullback => LocomotionProfiles.RunningBack,
        PositionRole.Receiver or PositionRole.TightEnd when offense => LocomotionProfiles.WideReceiver,
        PositionRole.Cornerback or PositionRole.Safety => LocomotionProfiles.WideReceiver,
        PositionRole.Linebacker => LocomotionProfiles.Linebacker,
        PositionRole.End or PositionRole.DefensiveTackle => LocomotionProfiles.OffensiveLineman,
        PositionRole.Center or PositionRole.Guard or PositionRole.Tackle => LocomotionProfiles.OffensiveLineman,
        _ => LocomotionProfiles.WideReceiver
    };
}

// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Passing;

/// <summary>Constructs the same offline passing repetition for the local client and headless drivers.</summary>
public static class PassingDrill
{
    public const string BackendId = "m2-passing-v1";
    public static PlayerId QuarterbackId { get; } = new(1);
    public static ControllerId Controller { get; } = new(1);

    public static MatchRunner Create(PassingOptions? options = null)
    {
        options ??= new PassingOptions();
        if (!Enum.IsDefined(options.Snap) || !Enum.IsDefined(options.PrimaryRoute) ||
            options.PlayerCount is < 3 or > MatchRunner.MaximumDrillPlayers ||
            !(options.SnapTimingMultiplier is >= 0.65f and <= 1.8f))
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }

        float depth = options.SnapDepthMeters ?? (options.Snap == SnapStyle.Shotgun ? 4.6f : 0.75f);
        bool validDepth = options.Snap == SnapStyle.Shotgun ? depth is >= 2.5f and <= 7 : depth is >= 0.55f and <= 1.3f;
        if (!validDepth)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Snap depth is outside the selected alignment's range.");
        }

        options = options with
        {
            Football = options.Football ?? FootballProperties.Reference,
            Quarterback = options.Quarterback ?? QuarterbackAttributes.Reference,
            Receiver = options.Receiver ?? CatchAttributes.Reference,
            SnapDepthMeters = depth
        };
        options.Football.Validate();
        options.Quarterback.Validate();
        options.Receiver.Validate();

        var configuration = new SimulationConfiguration(1, 60, FieldDimensions.Reference,
            SimulationConfiguration.DefaultPracticeRunoffMeters);
        var metadata = new ReplayMetadata(ContractVersion.Current, new MatchId(23), configuration,
            new string('2', 64), MatchRunner.RulesId, BackendId, "m2-passing-practice",
            "m2-practice-local", MatchRunner.RandomAlgorithmId,
            new DeterministicSeeds(options.Seed, options.Seed ^ 0xA8539FUL, options.Seed ^ 0x1AEC2BUL));
        var roster = new PlayerInitialization[options.PlayerCount];
        roster[0] = Player(1, -8f - depth, 0,
            LocomotionProfiles.Quarterback, Controller);
        roster[1] = Player(2, -8f, 0, LocomotionProfiles.OffensiveLineman, null);
        for (int i = 2; i < roster.Length; i++)
        {
            float lateral = i switch
            {
                2 => -6,
                3 => 7,
                4 => -14,
                5 => 15,
                6 => 3,
                _ => -19 + (i - 7) * 2.7f
            };
            roster[i] = Player(i + 1, -8.3f - 0.4f * (i % 3), lateral,
                i % 3 == 1 ? LocomotionProfiles.RunningBack : LocomotionProfiles.WideReceiver, null);
        }

        return new MatchRunner(metadata, roster, options);
    }

    public static RouteKind RouteFor(PassingOptions options, PlayerId receiver)
    {
        ArgumentNullException.ThrowIfNull(options);
        return receiver.Value switch
        {
            3 => options.PrimaryRoute,
            4 => RouteKind.Streak,
            5 => RouteKind.Curl,
            6 => RouteKind.Out,
            7 => RouteKind.Drag,
            _ => throw new ArgumentOutOfRangeException(nameof(receiver))
        };
    }

    public static IReadOnlyList<Vector2> RouteWaypoints(RouteKind route) =>
        Array.AsReadOnly(ReceiverRoutes.Waypoints(route).ToArray());

    public static IReadOnlyList<Vector2> RouteWaypoints(RouteKind route, float receiverLateralMeters)
    {
        Vector2[] offsets = ReceiverRoutes.Waypoints(route).ToArray();
        if (receiverLateralMeters < 0)
        {
            for (int i = 0; i < offsets.Length; i++)
            {
                offsets[i].Y = -offsets[i].Y;
            }
        }

        return Array.AsReadOnly(offsets);
    }

    private static PlayerInitialization Player(int id, float x, float y,
        PlayerPhysicalProperties physical, ControllerId? controller) =>
        new(new PlayerSnapshot(new EntityId(id), new PlayerId(id), new TeamId(1), new Vector3(x, y, 0),
            Vector3.Zero, 0), physical, controller);
}

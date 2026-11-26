// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceOffense;

/// <summary>Deterministic 22-player fixtures for the assignment-driven offense policy tests.</summary>
internal static class OffensePolicyScenario
{
    internal const int TickRateHz = 60;
    internal const float StepSeconds = 1f / TickRateHz;
    internal static readonly Vector2 FieldHalfExtents = new(60f, 40f);
    internal static readonly Vector2 QuarterbackAlignment = new(-5f, 0f);

    /// <summary>Default offensive definition used by the quarterback read tests.</summary>
    internal static PlayDefinition OffenseDefinition(PositionRole quarterbackRole = PositionRole.Quarterback)
    {
        PlaySlot[] slots =
        [
            new(0, quarterbackRole, QuarterbackAlignment, false),
            new(1, PositionRole.RunningBack, new Vector2(-5f, -4f), true),
            new(2, PositionRole.Receiver, new Vector2(0f, 12f), true),
            new(3, PositionRole.Receiver, new Vector2(0f, -12f), true),
            new(4, PositionRole.TightEnd, new Vector2(0f, 6f), true),
            new(5, PositionRole.Center, new Vector2(0f, 0f), false),
            new(6, PositionRole.Guard, new Vector2(0f, 1.5f), false),
            new(7, PositionRole.Guard, new Vector2(0f, -1.5f), false),
            new(8, PositionRole.Tackle, new Vector2(0f, 3f), false),
            new(9, PositionRole.Tackle, new Vector2(0f, -3f), false),
            new(10, PositionRole.Receiver, new Vector2(0f, -6f), true)
        ];
        PlayAssignment[] assignments =
        [
            new(0, AssignmentKind.PassRoute, RouteKind.Slant),
            new(1, AssignmentKind.CheckRelease),
            new(2, AssignmentKind.PassRoute, RouteKind.Streak),
            new(3, AssignmentKind.PassRoute, RouteKind.Slant),
            new(4, AssignmentKind.PassRoute, RouteKind.Out),
            new(5, AssignmentKind.PassProtect),
            new(6, AssignmentKind.PassProtect),
            new(7, AssignmentKind.PassProtect),
            new(8, AssignmentKind.PassProtect),
            new(9, AssignmentKind.PassProtect),
            new(10, AssignmentKind.PassRoute, RouteKind.Curl)
        ];
        return new PlayDefinition(
            "offense-test", PlayDefinition.CurrentSchemaVersion, "Offense test", true, slots, assignments);
    }

    /// <summary>Valid defensive definition. The zone metadata offset lets a test change defensive assignments.</summary>
    internal static PlayDefinition DefenseDefinition(float zoneOffset = 0f)
    {
        PositionRole[] roles =
        [
            PositionRole.DefensiveTackle, PositionRole.DefensiveTackle, PositionRole.DefensiveTackle,
            PositionRole.DefensiveTackle, PositionRole.Linebacker, PositionRole.Linebacker,
            PositionRole.Linebacker, PositionRole.Cornerback, PositionRole.Cornerback,
            PositionRole.Safety, PositionRole.Safety
        ];
        var slots = new PlaySlot[11];
        var assignments = new PlayAssignment[11];
        for (int index = 0; index < 11; index++)
        {
            int slot = 11 + index;
            slots[index] = new PlaySlot(
                slot, roles[index], new Vector2(1f, index - 5f), false);
            assignments[index] = new PlayAssignment(
                slot, AssignmentKind.ZoneCover, ZoneCenter: new Vector2(5f + zoneOffset, index - 5f));
        }

        return new PlayDefinition(
            "defense-test", PlayDefinition.CurrentSchemaVersion, "Defense test", false, slots, assignments);
    }

    internal static PlayOptions Options(PlayDefinition? offense = null, PlayDefinition? defense = null)
    {
        var options = new PlayOptions(offense ?? OffenseDefinition(), defense ?? DefenseDefinition());
        options.Validate();
        return options;
    }

    /// <summary>
    /// Builds a sorted 22-player snapshot. Offense slots 0-10 are team 1, defense slots 11-21 are team 2.
    /// By default each defender aligns three meters downfield of the matching offensive alignment.
    /// </summary>
    internal static MatchSnapshot Snapshot(
        IReadOnlyDictionary<int, Vector3>? offense = null,
        IReadOnlyDictionary<int, Vector3>? defense = null,
        long tick = 0,
        PassingSnapshot? passing = null,
        int playerCount = 22)
    {
        var players = new List<PlayerSnapshot>(playerCount);
        for (int slot = 0; slot < playerCount; slot++)
        {
            Vector3 position = slot < 11
                ? Override(offense, slot, OffensePosition(slot))
                : Override(defense, slot, DefensePosition(slot));
            players.Add(new PlayerSnapshot(
                new EntityId(slot + 1), new PlayerId(slot + 1),
                new TeamId(slot < 11 ? 1 : 2), position, Vector3.Zero, 0));
        }

        return new MatchSnapshot(new MatchId(1), new SimulationTick(tick), players, passing);
    }

    internal static Vector3 OffensePosition(int slot) => slot switch
    {
        0 => new Vector3(-5f, 0f, 0f),
        1 => new Vector3(-5f, -4f, 0f),
        2 => new Vector3(0f, 12f, 0f),
        3 => new Vector3(0f, -12f, 0f),
        4 => new Vector3(0f, 6f, 0f),
        5 => new Vector3(0f, 0f, 0f),
        6 => new Vector3(0f, 1.5f, 0f),
        7 => new Vector3(0f, -1.5f, 0f),
        8 => new Vector3(0f, 3f, 0f),
        9 => new Vector3(0f, -3f, 0f),
        10 => new Vector3(0f, -6f, 0f),
        _ => throw new ArgumentOutOfRangeException(nameof(slot))
    };

    internal static Vector3 DefensePosition(int slot) =>
        OffensePosition(slot - 11) + new Vector3(3f, 0f, 0f);

    internal static PassingSnapshot InFlight(long phaseStartedTick)
    {
        var ball = new BallSnapshot(
            new FootballId(1), BallPhase.InFlight, null, new Vector3(0f, 0f, 1f),
            Vector3.Zero, Quaternion.Identity, Vector3.Zero);
        return new PassingSnapshot(ball, new SimulationTick(phaseStartedTick), default);
    }

    internal static PlaySlot RouteSlot(int slot) => new(
        slot,
        slot switch
        {
            1 => PositionRole.RunningBack,
            4 => PositionRole.TightEnd,
            _ => PositionRole.Receiver
        },
        slot switch
        {
            1 => new Vector2(-5f, -4f),
            2 => new Vector2(0f, 12f),
            3 => new Vector2(0f, -12f),
            4 => new Vector2(0f, 6f),
            10 => new Vector2(0f, -6f),
            _ => throw new ArgumentOutOfRangeException(nameof(slot))
        },
        true);

    internal static void AssertBounded(in PlayIntent intent)
    {
        Assert.True(float.IsFinite(intent.Move.Longitudinal), "The longitudinal axis must be finite.");
        Assert.True(float.IsFinite(intent.Move.Lateral), "The lateral axis must be finite.");
        Assert.InRange(intent.Move.Longitudinal, -1f, 1f);
        Assert.InRange(intent.Move.Lateral, -1f, 1f);
        if (intent.Move.Sprint)
        {
            Assert.True(intent.Move.Longitudinal > 0f, "Sprint is only allowed while moving forward.");
        }

        if (intent.Contact.Kind == ContactActionKind.Block)
        {
            Assert.True(intent.Contact.Target is { Value: > 0 }, "A block requires a positive target player.");
        }

        if (intent.Ball.Kind == BallActionKind.Pass)
        {
            Assert.True(intent.Ball.Receiver is { Value: > 0 }, "A pass requires a positive receiver.");
            Assert.Equal(PassStyle.Touch, intent.Ball.Style);
        }
    }

    private static Vector3 Override(
        IReadOnlyDictionary<int, Vector3>? overrides, int slot, Vector3 fallback) =>
        overrides is not null && overrides.TryGetValue(slot, out Vector3 position) ? position : fallback;
}

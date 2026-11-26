// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceDefense;

/// <summary>
/// Builds a sorted 22-player committed snapshot plus the defensive assignment geometry the policy reads.
/// Unset players sit far off the play so only the scenario's named participants influence distances.
/// </summary>
internal sealed class DefenseScenario
{
    internal const int Tick = 1;
    internal const int OffenseTeam = 1;
    internal const int DefenseTeam = 2;

    private readonly Dictionary<int, PlayerSnapshot> _players = [];
    private BallSnapshot? _ball;
    private bool _includeIntelligence;
    private RouteKind _intelligenceRoute = RouteKind.Streak;

    internal static DefenseScenario Create() => new();

    internal DefenseScenario At(int rosterSlot, float x, float y, float velocityX = 0, float velocityY = 0)
    {
        _players[rosterSlot] = Player(
            rosterSlot, new Vector2(x, y), new Vector2(velocityX, velocityY));
        return this;
    }

    internal DefenseScenario Ball(BallPhase phase, int ownerSlot = -1, float x = 0, float y = 0)
    {
        PlayerId? owner = ownerSlot >= 0 ? new PlayerId(ownerSlot + 1) : null;
        _ball = new BallSnapshot(
            new FootballId(1), phase, owner, new Vector3(x, y, 0), Vector3.Zero,
            Quaternion.Identity, Vector3.Zero);
        return this;
    }

    /// <summary>Adds a published intelligence projection the policy must not consult.</summary>
    internal DefenseScenario WithIntelligence(RouteKind route = RouteKind.Streak)
    {
        _includeIntelligence = true;
        _intelligenceRoute = route;
        return this;
    }

    internal MatchSnapshot Build()
    {
        var roster = new List<PlayerSnapshot>(22);
        for (int slot = 0; slot < 22; slot++)
        {
            roster.Add(_players.TryGetValue(slot, out PlayerSnapshot? player)
                ? player
                : Player(slot, new Vector2(500f + slot * 2f, 500f)));
        }

        PassingSnapshot? passing = _ball is { } ball
            ? new PassingSnapshot(ball, new SimulationTick(0), default)
            : null;
        IntelligenceSnapshot? intelligence = _includeIntelligence ? BuildIntelligence(roster) : null;
        return new MatchSnapshot(
            new MatchId(1), new SimulationTick(Tick), roster, passing, null, intelligence);
    }

    internal static DefenseIntent Plan(DefenseScenario scenario, PlayAssignment assignment, PlaySlot slot,
        int playerSlot, CoverageShell shell = CoverageShell.Man, int tick = Tick) =>
        DefensePolicy.Plan(assignment, slot, scenario.Build(), playerSlot, shell, tick);

    internal static PlayerSnapshot Player(int rosterSlot, Vector2 position, Vector2 velocity = default) =>
        new(
            new EntityId(rosterSlot + 1),
            new PlayerId(rosterSlot + 1),
            new TeamId(rosterSlot < 11 ? OffenseTeam : DefenseTeam),
            new Vector3(position, 0),
            new Vector3(velocity, 0),
            0);

    internal static PlaySlot Slot(int rosterSlot, PositionRole role, float x = 0, float y = 0) =>
        new(rosterSlot, role, new Vector2(x, y), Eligible: false);

    internal static PlayAssignment Man(int rosterSlot, int targetSlot) =>
        new(rosterSlot, AssignmentKind.ManCover, TargetSlot: targetSlot);

    internal static PlayAssignment Zone(int rosterSlot, float x, float y, float depth = 0) =>
        new(rosterSlot, AssignmentKind.ZoneCover, ZoneCenter: new Vector2(x, y), DepthMeters: depth);

    internal static PlayAssignment Rush(int rosterSlot) => new(rosterSlot, AssignmentKind.Rush);

    internal static PlayAssignment Pursue(int rosterSlot) => new(rosterSlot, AssignmentKind.Pursue);

    internal static PlayAssignment Contain(int rosterSlot, float x, float y) =>
        new(rosterSlot, AssignmentKind.Contain, ZoneCenter: new Vector2(x, y));

    internal static float Magnitude(in DefenseIntent intent) =>
        new Vector2(intent.Move.Longitudinal, intent.Move.Lateral).Length();

    internal static void AssertCanonical(in DefenseIntent intent)
    {
        Assert.True(float.IsFinite(intent.Move.Longitudinal), "Longitudinal intent must be finite.");
        Assert.True(float.IsFinite(intent.Move.Lateral), "Lateral intent must be finite.");
        Assert.InRange(intent.Move.Longitudinal, -1f, 1f);
        Assert.InRange(intent.Move.Lateral, -1f, 1f);
        switch (intent.Contact.Kind)
        {
            case ContactActionKind.None:
                Assert.Equal(default(ContactIntent), intent.Contact);
                break;
            case ContactActionKind.Tackle:
                Assert.Null(intent.Contact.Target);
                Assert.InRange(intent.Contact.Aggressiveness, -1f, 1f);
                break;
            case ContactActionKind.Recover:
                Assert.Null(intent.Contact.Target);
                Assert.Equal(0f, intent.Contact.Aggressiveness);
                break;
            default:
                Assert.Fail($"DefensePolicy emitted an unexpected contact kind {intent.Contact.Kind}.");
                break;
        }
    }

    private IntelligenceSnapshot BuildIntelligence(List<PlayerSnapshot> roster)
    {
        var rows = new List<PlayerAssignmentSnapshot>(roster.Count);
        foreach (PlayerSnapshot player in roster)
        {
            rows.Add(new PlayerAssignmentSnapshot(
                player.PlayerId, AssignmentKind.PassRoute, TargetSlot: -1, _intelligenceRoute,
                DecisionTrace.Throw, DepthMeters: 12f));
        }

        return new IntelligenceSnapshot(rows, new PlayerId(1), DecisionTrace.Throw);
    }
}

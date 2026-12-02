// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Tests.Rules;
using Xunit;

namespace OpenGridiron.Tests.ContactIntegration;

/// <summary>
/// D-044 fix 6: a ball sweep cut short at a boundary is compared with the receiver's motion over the same
/// interval, not the whole tick, and the in-bounds pose comes from that time.
/// </summary>
public sealed class CatchSweepIntervalTests
{
    private const int Receiver = 3;
    private static readonly Vector2 Field = new((float)FieldDimensions.Reference.EndLineXMeters,
        (float)FieldDimensions.Reference.SidelineYMeters);

    [Fact]
    public void ReceiverWhoReachesTheBallOnlyAfterItWentOutCannotCatchIt()
    {
        // The ball crosses the sideline about a quarter into the tick. The receiver closes 1.2 m during the tick,
        // so he is within reach of the boundary point only at the end of the tick, after the ball is dead.
        float sideline = Field.Y;
        var ballStart = new Vector3(10f, sideline - 0.09f, 1.4f);
        var ballVelocity = new Vector3(0f, 20f, 0f);
        Vector3 boundaryPoint = new(10f, sideline, 1.4f);
        var before = new Vector3(10f, sideline - 1.8f, 0f);
        var after = new Vector3(10f, sideline - 0.6f, 0f);
        Assert.True(Vector2.Distance(new(before.X, before.Y), new(boundaryPoint.X, boundaryPoint.Y)) > 1.2f);

        List<SimulationEvent> events = Step(ballStart, ballVelocity, before, after);

        Assert.DoesNotContain(events, static fact => fact.Kind is SimulationEventKind.CatchOpportunity or
            SimulationEventKind.CatchCompleted);
        Assert.Contains(events, static fact => fact.Kind == SimulationEventKind.BallOut);
    }

    [Fact]
    public void TheSameReceiverCatchesABallThatStaysInBoundsForTheWholeTick()
    {
        // Control for the geometry above: with no boundary cut, the end-of-tick pose is the right one to use.
        float sideline = Field.Y;
        var ballVelocity = new Vector3(0f, 20f, 0f);
        var ballStart = new Vector3(10f, sideline - 1.0f, 1.4f);
        List<SimulationEvent> events = Step(ballStart, ballVelocity,
            new Vector3(10f, sideline - 1.8f, 0f), new Vector3(10f, sideline - 0.6f, 0f));

        Assert.Contains(events, static fact => fact.Kind == SimulationEventKind.CatchOpportunity);
    }

    private static List<SimulationEvent> Step(Vector3 ballStart, Vector3 ballVelocity, Vector3 before, Vector3 after)
    {
        PlayerInitialization[] roster = [.. Enumerable.Range(1, 22).Select(id =>
        {
            Vector3 position = id == Receiver ? before : new Vector3(-30f + 2f * id, id < 12 ? -12f : 12f, 0f);
            Vector3 velocity = id == Receiver ? new Vector3(0f, 9f, 0f) : Vector3.Zero;
            return new PlayerInitialization(new PlayerSnapshot(new EntityId(id), new PlayerId(id),
                new TeamId(id < 12 ? 1 : 2), position, velocity, Math.PI / 2), new PlayerPhysicalProperties(
                100, 6, 8, 5, 6, 7), null);
        })];
        var runtime = new ContactRuntime(ContactDrill.Resolve(new ContactOptions(ContactDrillKind.CarrierContact,
            Seed: 5)), roster, Field, 60, playOffense: RulesFixture.Offense, fieldBounds: Field,
            catchSkills: [.. roster.Select(static _ => CatchAttributes.Reference with { Hands = 1f })],
            scrimmage: new ScrimmageFrame(0, 1));
        ContactState initial = runtime.Initialize();
        ContactState state = initial with
        {
            Ball = initial.Ball with
            {
                Phase = BallPhase.InFlight,
                Owner = null,
                PositionMeters = ballStart,
                VelocityMetersPerSecond = ballVelocity
            },
            PhaseStartedTick = new SimulationTick(1),
            ReleasedTick = 1,
            PassDiag = RulesFixture.Pass(new PlayerId(Receiver)) with
            {
                ReleasePositionMeters = ballStart - ballVelocity * 0.2f,
                ReleaseVelocityMetersPerSecond = ballVelocity
            }
        };

        PlayerSnapshot[] previousPlayers = [.. roster.Select(static player => player.Pose)];
        PlayerSnapshot[] players = [.. previousPlayers];
        PlayerSnapshot from = previousPlayers[Receiver - 1];
        players[Receiver - 1] = new PlayerSnapshot(from.EntityId, from.PlayerId, from.TeamId, after,
            from.VelocityMetersPerSecond, from.HeadingRadians);
        var previous = new MatchSnapshot(new MatchId(1), new SimulationTick(1), previousPlayers,
            new PassingSnapshot(state.Ball, state.PhaseStartedTick, state.PassDiag), state.Projection);
        var events = new List<SimulationEvent>();
        runtime.Advance(state, previous, players, new SimulationTick(2), default,
            new ContactIntent[roster.Length], events);
        return events;
    }
}

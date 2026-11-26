// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingScenarios;

/// <summary>Authored routes, constrained receiver movement, default mapping and roster sizes.</summary>
public sealed class PassingRouteTests
{
    [Fact]
    public void AllNineRoutes_HaveBoundedDistinctWaypoints()
    {
        RouteKind[] routes = Enum.GetValues<RouteKind>();
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        foreach (RouteKind route in routes)
        {
            IReadOnlyList<Vector2> points = PassingDrill.RouteWaypoints(route);
            Assert.True(points.Count >= 2, $"Route {route} needs at least two waypoints.");
            float pathLength = 0;
            for (int i = 0; i < points.Count; i++)
            {
                Assert.True(float.IsFinite(points[i].X) && float.IsFinite(points[i].Y),
                    $"Route {route} waypoint {i} is not finite.");
                Assert.InRange(points[i].X, -60f, 60f);
                Assert.InRange(points[i].Y, -60f, 60f);
                if (i > 0)
                {
                    pathLength += Vector2.Distance(points[i - 1], points[i]);
                }
            }

            Assert.True(pathLength >= 2f, $"Route {route} spans only {pathLength} m.");
            string signature = string.Join("|", points.Select(point =>
                $"{point.X:F3},{point.Y:F3}"));
            Assert.True(signatures.Add(signature), $"Route {route} repeats another route's polyline.");
        }

        Assert.Equal(routes.Length, signatures.Count);
    }

    [Fact]
    public void DefaultRouteAssignment_FollowsTheFrozenContract()
    {
        PassingOptions options = PassingScenario.Options(primaryRoute: RouteKind.Post, playerCount: 7);
        Assert.Equal(RouteKind.Post, PassingDrill.RouteFor(options, PassingScenario.PrimaryReceiver));
        Assert.Equal(RouteKind.Streak, PassingDrill.RouteFor(options, PassingScenario.SecondReceiver));
        Assert.Equal(RouteKind.Curl, PassingDrill.RouteFor(options, PassingScenario.ThirdReceiver));

        for (int id = 6; id <= 7; id++)
        {
            RouteKind route = PassingDrill.RouteFor(options, new PlayerId(id));
            Assert.True(Enum.IsDefined(route), $"Eligible receiver {id} received undefined route {route}.");
        }
    }

    [Fact]
    public void DefaultFivePlayerDrill_RunsDistinctConstrainedRoutes()
    {
        PassingOptions options = PassingScenario.Options(seed: 61);
        PassingObservation observation = PassingScenario.RunHold(options, 150);
        Assert.Equal(PassOutcome.None, observation.Outcome);

        var bounds = new SimulationConfiguration(
            SimulationConfiguration.CurrentSchemaVersion,
            PassingScenario.TickRateHz,
            FieldDimensions.Reference,
            20);
        var finalPositions = new List<Vector2>();
        foreach (PlayerId receiver in new[]
        {
            PassingScenario.PrimaryReceiver,
            PassingScenario.SecondReceiver,
            PassingScenario.ThirdReceiver
        })
        {
            IReadOnlyList<Vector2> positions = PassingScenario.Positions(observation, receiver);
            Assert.True(positions.Count >= 100);
            int onset = PassingScenario.MovementOnset(positions);
            Assert.InRange(onset, 1, positions.Count - 6);

            Vector2 delta = positions[onset + 4] - positions[onset];
            Assert.True(delta.Length() > 0.1f, $"Receiver {receiver.Value} did not move after onset.");
            IReadOnlyList<Vector2> waypoints = PassingDrill.RouteWaypoints(
                PassingDrill.RouteFor(options, receiver));
            Vector2 segment = FirstUsableSegment(waypoints);
            Assert.True(Vector2.Dot(delta, segment) > 0,
                $"Receiver {receiver.Value} moved {delta} against the first route segment {segment}.");

            float path = 0;
            for (int i = 1; i < positions.Count; i++)
            {
                path += Vector2.Distance(positions[i - 1], positions[i]);
            }

            Assert.True(path > 1f, $"Receiver {receiver.Value} traveled only {path} m.");
            foreach (StepResult step in observation.Steps)
            {
                PlayerSnapshot player = PassingScenario.Player(step.Snapshot, receiver);
                PassingScenario.AssertPlayerFinite(player);
                PassingScenario.AssertInsidePracticeBounds(player, bounds);
            }

            finalPositions.Add(positions[^1]);
        }

        Assert.DoesNotContain(finalPositions[0], new[] { finalPositions[1], finalPositions[2] });
        Assert.NotEqual(finalPositions[1], finalPositions[2]);
    }

    [Theory]
    [InlineData(RouteKind.Slant)]
    [InlineData(RouteKind.Streak)]
    [InlineData(RouteKind.Curl)]
    [InlineData(RouteKind.Out)]
    [InlineData(RouteKind.Dig)]
    [InlineData(RouteKind.Post)]
    [InlineData(RouteKind.Corner)]
    [InlineData(RouteKind.Flat)]
    [InlineData(RouteKind.Drag)]
    public void EachPrimaryRoute_MovesTheSingleReceiverAndResolvesTheRep(RouteKind route)
    {
        PassingOptions options = PassingScenario.Options(
            primaryRoute: route, seed: 62, playerCount: 3);
        var pass = new BallIntent(BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch);
        PassingObservation observation = PassingScenario.RunRep(options, pass, holdTicks: 20);

        Assert.Equal(route, PassingDrill.RouteFor(options, PassingScenario.PrimaryReceiver));
        PassingScenario.AssertTerminal(observation);

        IReadOnlyList<Vector2> positions = PassingScenario.Positions(
            observation, PassingScenario.PrimaryReceiver);
        float path = 0;
        for (int i = 1; i < positions.Count; i++)
        {
            path += Vector2.Distance(positions[i - 1], positions[i]);
        }

        Assert.True(path > 0.3f, $"Route {route} receiver traveled only {path} m.");
        var bounds = new SimulationConfiguration(
            SimulationConfiguration.CurrentSchemaVersion,
            PassingScenario.TickRateHz,
            FieldDimensions.Reference,
            20);
        foreach (StepResult step in observation.Steps)
        {
            PlayerSnapshot receiver = PassingScenario.Player(step.Snapshot, PassingScenario.PrimaryReceiver);
            PassingScenario.AssertPlayerFinite(receiver);
            PassingScenario.AssertInsidePracticeBounds(receiver, bounds);
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(22)]
    public void PlayerCounts_BuildAnAuthoritativeRoster(int playerCount)
    {
        PassingOptions options = PassingScenario.Options(seed: 63, playerCount: playerCount);
        using MatchRunner runner = PassingScenario.Create(options);

        Assert.Equal(playerCount, runner.Snapshot.Players.Count);
        for (int index = 0; index < playerCount; index++)
        {
            PlayerSnapshot player = runner.Snapshot.Players[index];
            Assert.Equal(index + 1, player.PlayerId.Value);
            PassingScenario.AssertPlayerFinite(player);
        }

        PassingScenario.AssertReady(runner.Snapshot);
        if (playerCount == 22)
        {
            runner.AdvanceOneTick();
            PassingScenario.AssertReady(runner.Snapshot);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(23)]
    public void PlayerCountOutsideTheFrozenRange_IsRejected(int playerCount)
    {
        PassingOptions options = PassingScenario.Options(playerCount: playerCount);
        Assert.ThrowsAny<ArgumentException>(() => PassingScenario.Create(options));
    }

    [Fact]
    public void TwentyTwoPlayerDrill_ResolvesAPassWithFiveEligibleReceivers()
    {
        PassingOptions options = PassingScenario.Options(seed: 64, playerCount: 22);
        var pass = new BallIntent(BallActionKind.Pass, PassingScenario.SecondReceiver, PassStyle.Touch);
        PassingObservation observation = PassingScenario.RunRep(options, pass, holdTicks: 10);

        Assert.Equal(22, observation.Final.Players.Count);
        PassingScenario.AssertTerminal(observation);
        foreach (PlayerSnapshot player in observation.Final.Players)
        {
            PassingScenario.AssertPlayerFinite(player);
        }

        for (int id = 3; id <= 7; id++)
        {
            Assert.True(Enum.IsDefined(PassingDrill.RouteFor(options, new PlayerId(id))));
        }

        for (int id = 6; id <= 7; id++)
        {
            IReadOnlyList<Vector2> positions = PassingScenario.Positions(observation, new PlayerId(id));
            Assert.True(positions[^1] != positions[0], $"Eligible receiver {id} never moved.");
        }
    }

    private static Vector2 FirstUsableSegment(IReadOnlyList<Vector2> waypoints)
    {
        for (int i = 1; i < waypoints.Count; i++)
        {
            Vector2 segment = waypoints[i] - waypoints[i - 1];
            if (segment.Length() >= 0.5f)
            {
                return segment;
            }
        }

        return waypoints[^1] - waypoints[0];
    }
}

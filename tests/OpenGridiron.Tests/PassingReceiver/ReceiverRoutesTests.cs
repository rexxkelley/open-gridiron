// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingReceiver;

/// <summary>Authored polylines, cursor progression, mirroring and M1-bounded route/chase guidance.</summary>
public sealed class ReceiverRoutesTests
{
    private static readonly Vector3 LeftAnchor = new(0f, 5f, 0f);

    [Fact]
    public void Waypoints_AuthorNineDistinctBoundedPolylines()
    {
        var signatures = new HashSet<string>(StringComparer.Ordinal);
        RouteKind[] routes = Enum.GetValues<RouteKind>();
        Assert.Equal(9, routes.Length);

        foreach (RouteKind route in routes)
        {
            ReadOnlySpan<Vector2> points = ReceiverRoutes.Waypoints(route);
            Assert.True(points.Length >= 2, $"{route} must contain at least the anchor and one waypoint.");
            Assert.Equal(Vector2.Zero, points[0]);

            float length = 0f;
            for (int i = 0; i < points.Length; i++)
            {
                Vector2 point = points[i];
                Assert.True(float.IsFinite(point.X) && float.IsFinite(point.Y),
                    $"{route} point {i} must be finite.");
                Assert.InRange(MathF.Abs(point.X), 0f, 20f);
                Assert.InRange(MathF.Abs(point.Y), 0f, 20f);
                if (i > 0)
                {
                    float segment = Vector2.Distance(points[i - 1], point);
                    Assert.True(segment > 0.1f, $"{route} has a duplicate or degenerate segment at {i}.");
                    length += segment;
                }
            }

            Assert.InRange(length, 2f, 20f);
            string signature = string.Join(";", points.ToArray().Select(
                static point => $"{point.X:R},{point.Y:R}"));
            Assert.True(signatures.Add(signature), $"{route} duplicates another authored route.");
        }

        Assert.Equal(9, signatures.Count);
        Assert.Throws<ArgumentOutOfRangeException>(() => ReceiverRoutes.Waypoints((RouteKind)999));
    }

    [Fact]
    public void Plan_AdvancesCursorOnlyAfterTheWaypointIsReached()
    {
        ReadOnlySpan<Vector2> points = ReceiverRoutes.Waypoints(RouteKind.Slant);
        Vector2 next = points[1];
        var atWaypoint = PassingReceiverScenario.PlayerAt(
            new Vector3(LeftAnchor.X + next.X, LeftAnchor.Y + next.Y, 0f));
        RouteStep reached = ReceiverRoutes.Plan(
            RouteKind.Slant, LeftAnchor, atWaypoint, 1, PassingReceiverScenario.Physical, null);
        Assert.Equal(2, reached.Index);
        PassingReceiverScenario.AssertFiniteIntent(reached.Intent);

        var atAnchor = PassingReceiverScenario.PlayerAt(LeftAnchor);
        RouteStep waiting = ReceiverRoutes.Plan(
            RouteKind.Slant, LeftAnchor, atAnchor, 1, PassingReceiverScenario.Physical, null);
        Assert.Equal(1, waiting.Index);
        PassingReceiverScenario.AssertFiniteIntent(waiting.Intent);

        RouteStep clamped = ReceiverRoutes.Plan(
            RouteKind.Slant, LeftAnchor, atWaypoint, 500, PassingReceiverScenario.Physical, null);
        Assert.Equal(points.Length - 1, clamped.Index);
    }

    [Fact]
    public void PlanAndPredict_MirrorInsideAndOutsideOffsetsForTheFormationSide()
    {
        var left = PassingReceiverScenario.PlayerAt(LeftAnchor);
        var rightAnchor = new Vector3(0f, -5f, 0f);
        var right = PassingReceiverScenario.PlayerAt(rightAnchor);

        Vector3 leftSlant = ReceiverRoutes.Predict(
            RouteKind.Slant, LeftAnchor, left, 0, 1f, PassingReceiverScenario.Physical);
        Vector3 rightSlant = ReceiverRoutes.Predict(
            RouteKind.Slant, rightAnchor, right, 0, 1f, PassingReceiverScenario.Physical);
        Assert.True(leftSlant.Y < LeftAnchor.Y, "A left-side slant must work toward the middle.");
        Assert.True(rightSlant.Y > rightAnchor.Y, "A right-side slant must work toward the middle.");

        Vector3 leftOut = ReceiverRoutes.Predict(
            RouteKind.Out, LeftAnchor, left, 0, 2f, PassingReceiverScenario.Physical);
        Vector3 rightOut = ReceiverRoutes.Predict(
            RouteKind.Out, rightAnchor, right, 0, 2f, PassingReceiverScenario.Physical);
        Assert.True(leftOut.Y > LeftAnchor.Y + 0.5f, "A left-side out must work toward the left sideline.");
        Assert.True(rightOut.Y < rightAnchor.Y - 0.5f, "A right-side out must work toward the right sideline.");
    }

    [Fact]
    public void Plan_WithInterceptSteersTowardItAndKeepsTheRouteCursor()
    {
        var player = PassingReceiverScenario.PlayerAt(LeftAnchor);
        var intercept = new Vector3(4f, 1f, 0f);
        RouteStep step = ReceiverRoutes.Plan(
            RouteKind.Streak, LeftAnchor, player, 2, PassingReceiverScenario.Physical, intercept);

        Assert.Equal(2, step.Index);
        PassingReceiverScenario.AssertFiniteIntent(step.Intent);
        Assert.True(step.Intent.Longitudinal > 0f, "The receiver should run toward intercept +X.");
        Assert.True(step.Intent.Lateral < 0f, "The receiver should run toward intercept -Y.");

        var next = PassingReceiverScenario.Move(player, step.Intent);
        Assert.True(next.PositionMeters.X > player.PositionMeters.X);
        Assert.True(next.PositionMeters.Y < player.PositionMeters.Y);
        Assert.InRange(
            Vector3.Distance(player.PositionMeters, next.PositionMeters),
            0f,
            PassingReceiverScenario.Physical.MaxSprintSpeedMetersPerSecond *
            PassingReceiverScenario.StepSeconds + 0.002f);
    }

    [Fact]
    public void Plan_OutRouteCutsAndStopsWithinM1BrakingAndSpeedBudgets()
    {
        Vector2[] points = ReceiverRoutes.Waypoints(RouteKind.Out).ToArray();
        var player = PassingReceiverScenario.PlayerAt(LeftAnchor);
        int cursor = 0;
        bool measuredCut = false;
        float previousSpeed = PassingReceiverScenario.PlanarSpeed(player);

        for (int tick = 0; tick < 1200; tick++)
        {
            RouteStep step = ReceiverRoutes.Plan(
                RouteKind.Out, LeftAnchor, player, cursor, PassingReceiverScenario.Physical, null);
            PassingReceiverScenario.AssertFiniteIntent(step.Intent);

            if (cursor < 2 && step.Index >= 2)
            {
                float cutSpeed = PassingReceiverScenario.PlanarSpeed(player);
                Assert.True(cutSpeed <= 5.6f,
                    $"The 90 degree break should be approached at a cut speed, not {cutSpeed} m/s.");
                measuredCut = true;
            }

            PlayerSnapshot next = PassingReceiverScenario.Move(player, step.Intent);
            float speed = PassingReceiverScenario.PlanarSpeed(next);
            // A planted cut may shed speed faster than a straight-line stop, but never beyond the plant budget.
            Assert.True(previousSpeed - speed <=
                LocomotionProfiles.MaximumPlantAcceleration(PassingReceiverScenario.Physical) *
                PassingReceiverScenario.StepSeconds + 0.002f,
                $"Deceleration exceeded the planted-cut budget at tick {tick}.");
            Assert.True(Vector3.Distance(player.PositionMeters, next.PositionMeters) <=
                PassingReceiverScenario.Physical.MaxSprintSpeedMetersPerSecond *
                PassingReceiverScenario.StepSeconds + 0.002f,
                "Route guidance must not teleport the receiver between ticks.");

            player = next;
            cursor = step.Index;
            previousSpeed = speed;
            if (cursor == points.Length - 1 && speed <= 0.02f)
            {
                break;
            }
        }

        Assert.True(measuredCut, "The route never reached the out break.");
        Assert.Equal(points.Length - 1, cursor);
        Assert.InRange(PassingReceiverScenario.PlanarSpeed(player), 0f, 0.05f);
        var last = new Vector2(LeftAnchor.X + points[^1].X, LeftAnchor.Y + points[^1].Y);
        Assert.True(Vector2.Distance(new Vector2(player.PositionMeters.X, player.PositionMeters.Y), last) <= 1f,
            "The receiver should settle within a ready radius of the final waypoint.");

        Vector3 settled = player.PositionMeters;
        for (int tick = 0; tick < 60; tick++)
        {
            RouteStep hold = ReceiverRoutes.Plan(
                RouteKind.Out, LeftAnchor, player, cursor, PassingReceiverScenario.Physical, null);
            Assert.Equal(cursor, hold.Index);
            player = PassingReceiverScenario.Move(player, hold.Intent);
            Assert.InRange(
                Vector3.Distance(settled, player.PositionMeters),
                0f,
                PassingReceiverScenario.Physical.MaxSprintSpeedMetersPerSecond *
                PassingReceiverScenario.StepSeconds + 0.002f);
        }

        Assert.InRange(PassingReceiverScenario.PlanarSpeed(player), 0f, 0.05f);
    }

    [Fact]
    public void Predict_IsFiniteTimeBoundedAndSettlesNearTheFinalWaypoint()
    {
        var anchor = LeftAnchor;
        var player = PassingReceiverScenario.PlayerAt(anchor);
        foreach (RouteKind route in Enum.GetValues<RouteKind>())
        {
            Vector2[] points = ReceiverRoutes.Waypoints(route).ToArray();
            Vector3 atZero = ReceiverRoutes.Predict(
                route, anchor, player, 0, 0f, PassingReceiverScenario.Physical);
            Assert.Equal(player.PositionMeters, atZero);

            Vector3 near = ReceiverRoutes.Predict(
                route, anchor, player, 0, 0.5f, PassingReceiverScenario.Physical);
            Vector3 far = ReceiverRoutes.Predict(
                route, anchor, player, 0, 2f, PassingReceiverScenario.Physical);
            Vector3 settled = ReceiverRoutes.Predict(
                route, anchor, player, 0, 10f, PassingReceiverScenario.Physical);
            foreach (Vector3 point in new[] { near, far, settled })
            {
                Assert.True(float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z),
                    $"{route} prediction must be finite.");
                Assert.Equal(0f, point.Z);
            }

            float acceleration = PassingReceiverScenario.Physical.AccelerationMetersPerSecondSquared;
            float maximumSpeed = PassingReceiverScenario.Physical.MaxSprintSpeedMetersPerSecond;
            Assert.True(Vector3.Distance(anchor, near) <= maximumSpeed * 0.5f + 0.5f * acceleration * 0.25f + 0.2f,
                $"{route} prediction exceeded the acceleration bound.");
            Assert.True(Vector3.Distance(anchor, far) <= maximumSpeed * 2f + 0.2f,
                $"{route} prediction exceeded the sprint bound.");

            var final = new Vector3(anchor.X + points[^1].X, anchor.Y + points[^1].Y, 0f);
            Assert.True(Vector3.Distance(final, settled) <= 1f,
                $"{route} should settle near its final waypoint; got {settled}.");
        }
    }

    [Fact]
    public void Plan_DoesNotMutateTheCommittedPlayerSnapshot()
    {
        var player = PassingReceiverScenario.PlayerAt(new Vector3(1f, 5f, 0f), 0.2, new Vector3(3f, 1f, 0f));
        Vector3 position = player.PositionMeters;
        Vector3 velocity = player.VelocityMetersPerSecond;
        double heading = player.HeadingRadians;

        _ = ReceiverRoutes.Plan(
            RouteKind.Curl, LeftAnchor, player, 1, PassingReceiverScenario.Physical, new Vector3(2f, 4f, 0f));

        Assert.Equal(position, player.PositionMeters);
        Assert.Equal(velocity, player.VelocityMetersPerSecond);
        Assert.Equal(heading, player.HeadingRadians);
    }
}

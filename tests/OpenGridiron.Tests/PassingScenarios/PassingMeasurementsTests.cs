// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Numerics;
using OpenGridiron.Contracts;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.PassingScenarios;

/// <summary>Deterministic calibration facts for snap timing, flight, trajectories and skill distributions.</summary>
public sealed class PassingMeasurementsTests(ITestOutputHelper output)
{
    private const int SeedsPerProfile = 20;

    [Fact]
    public void RecordSnapPreparationAndFlightMetrics()
    {
        output.WriteLine("Snap style | Pass style | Snap ticks | Prep ticks | Flight ticks | Speed m/s | " +
            "Flight s | Distance m | Closest m | Outcome");
        foreach (SnapStyle snap in Enum.GetValues<SnapStyle>())
        {
            foreach (PassStyle style in Enum.GetValues<PassStyle>())
            {
                PassingOptions options = PassingScenario.Options(snap: snap, seed: 300);
                var pass = new BallIntent(
                    BallActionKind.Pass, PassingScenario.PrimaryReceiver, style);
                PassingObservation observation = PassingScenario.RunRep(options, pass, holdTicks: 5);
                PassingScenario.AssertTerminal(observation);

                PassDiagnostics diagnostics = observation.Final.Passing!.Diagnostics;
                int preparationTicks = observation.ReleaseTick - observation.PassRequestTick;
                int flightTicks = observation.OutcomeTick - observation.ReleaseTick;
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{snap} | {style} | {observation.SnapTicks} | {preparationTicks} | {flightTicks} | " +
                    $"{diagnostics.ReleaseVelocityMetersPerSecond.Length():F3} | {diagnostics.FlightSeconds:F3} | " +
                    $"{diagnostics.ThrowDistanceMeters:F3} | {diagnostics.ClosestApproachMeters:F3} | " +
                    $"{diagnostics.Outcome}"));

                Assert.InRange(observation.SnapTicks, 1, PassingScenario.MaximumSnapTicks);
                Assert.InRange(preparationTicks, 0, 120);
                Assert.InRange(flightTicks, 0, 600);
                Assert.True(observation.ReleaseTick > 0);
                float speed = diagnostics.ReleaseVelocityMetersPerSecond.Length();
                Assert.InRange(speed, 0.5f, 42.5f);
                Assert.InRange(diagnostics.FlightSeconds, 0.01f, 20f);
                Assert.InRange(diagnostics.ThrowDistanceMeters, 0.1f, 150f);
            }
        }
    }

    [Fact]
    public void RecordOutcomeDistributionAcrossTrajectoriesAndHands()
    {
        var handsProfiles = new (string Name, CatchAttributes Attributes)[]
        {
            ("low", new CatchAttributes(Hands: 0.05f, ReachMeters: 0.8f, Tracking: 0.4f)),
            ("reference", CatchAttributes.Reference),
            ("high", new CatchAttributes(Hands: 0.99f, ReachMeters: 1.05f, Tracking: 0.99f))
        };

        output.WriteLine("Pass style | Hands | Caught | Dropped | Incomplete | Out | Catch rate");
        foreach (PassStyle style in Enum.GetValues<PassStyle>())
        {
            foreach ((string name, CatchAttributes attributes) in handsProfiles)
            {
                int caught = 0;
                int dropped = 0;
                int incomplete = 0;
                int outside = 0;
                for (int seed = 1; seed <= SeedsPerProfile; seed++)
                {
                    PassingOptions options = PassingScenario.Options(
                        seed: (ulong)(400 + seed), receiver: attributes);
                    var pass = new BallIntent(
                        BallActionKind.Pass, PassingScenario.PrimaryReceiver, style);
                    PassingObservation observation = PassingScenario.RunRep(options, pass, holdTicks: 8);
                    switch (observation.Outcome)
                    {
                        case PassOutcome.Caught:
                            caught++;
                            break;
                        case PassOutcome.Dropped:
                            dropped++;
                            break;
                        case PassOutcome.Incomplete:
                            incomplete++;
                            break;
                        case PassOutcome.OutOfBounds:
                            outside++;
                            break;
                        default:
                            Assert.Fail($"Unexpected outcome {observation.Outcome} for {style}/{name}.");
                            break;
                    }
                }

                int total = caught + dropped + incomplete + outside;
                Assert.Equal(SeedsPerProfile, total);
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{style} | {name} | {caught} | {dropped} | {incomplete} | {outside} | " +
                    $"{caught / (double)total:P1}"));
            }
        }
    }

    [Fact]
    public void RecordMovingAndImpossibleThrowCalibration()
    {
        var pass = new BallIntent(
            BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch);
        PassingOptions stationary = PassingScenario.Options(seed: 500);
        PassingObservation still = PassingScenario.RunRep(stationary, pass, holdTicks: 8);
        var move = new MoveIntent(0.6f, 0.6f, true);
        PassingObservation moving = PassingScenario.RunRep(
            stationary, pass, holdTicks: 30, holdMove: move, prepareMove: move);
        var impossible = new BallIntent(
            BallActionKind.Pass,
            PassingScenario.PrimaryReceiver,
            PassStyle.Bullet,
            TargetMeters: new Vector3(-54f, 24f, 3.9f));
        PassingObservation bounded = PassingScenario.RunRep(stationary, impossible, holdTicks: 8);

        foreach (PassingObservation observation in new[] { still, moving, bounded })
        {
            PassingScenario.AssertTerminal(observation);
        }

        PlayerSnapshot initial = PassingScenario.Player(still.Initial, PassingScenario.Quarterback);
        PlayerSnapshot released = PassingScenario.Player(
            moving.ReleaseSnapshot!, PassingScenario.Quarterback);
        float displacement = PassingScenario.PlanarDistance(initial.PositionMeters, released.PositionMeters);
        float offset = PassingScenario.PlanarDistance(
            moving.Final.Passing!.Diagnostics.ReleasePositionMeters, released.PositionMeters);

        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Stationary outcome {still.Outcome}; moving outcome {moving.Outcome}; " +
            $"moving QB displacement {displacement:F3} m; release offset {offset:F3} m."));
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Impossible target outcome {bounded.Outcome}; release speed " +
            $"{bounded.Final.Passing!.Diagnostics.ReleaseVelocityMetersPerSecond.Length():F3} m/s; " +
            $"flight {bounded.Final.Passing.Diagnostics.FlightSeconds:F3} s."));

        Assert.True(displacement > 0.4f, "Moving calibration did not move the quarterback.");
        Assert.InRange(offset, 0f, 1.5f);
        Assert.NotEqual(PassOutcome.Caught, bounded.Outcome);
    }
}

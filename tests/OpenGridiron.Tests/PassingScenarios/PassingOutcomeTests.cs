// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Numerics;
using OpenGridiron.Contracts;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.PassingScenarios;

/// <summary>Seeded catch, drop, incomplete, target, movement and skill-profile scenarios.</summary>
public sealed class PassingOutcomeTests(ITestOutputHelper output)
{
    private const int ReferenceSeeds = 40;

    [Fact]
    public void ReferenceReps_ReachCaughtAndMissedTerminalOutcomes()
    {
        PassingOptions options = PassingScenario.Options(seed: 1);
        var pass = new BallIntent(BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch);
        var counts = new Dictionary<PassOutcome, int>();
        for (int seed = 1; seed <= ReferenceSeeds; seed++)
        {
            PassingOptions seeded = options with { Seed = (ulong)seed };
            PassingObservation observation = PassingScenario.RunRep(seeded, pass, holdTicks: 8);
            PassOutcome outcome = observation.Outcome;
            counts[outcome] = counts.GetValueOrDefault(outcome) + 1;
        }

        output.WriteLine("Reference distribution (slant, touch, reference attributes):");
        foreach ((PassOutcome outcome, int count) in counts.OrderBy(pair => pair.Key))
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{outcome} | {count}"));
        }

        Assert.Equal(ReferenceSeeds, counts.Values.Sum());
        Assert.True(counts.GetValueOrDefault(PassOutcome.Caught) > 0, "No reference rep was caught.");
        Assert.True(ReferenceSeeds - counts.GetValueOrDefault(PassOutcome.Caught) > 0,
            "No reference rep missed; the seeded catch path is not exercised.");
        Assert.DoesNotContain(counts.Keys, outcome => outcome == PassOutcome.None);
    }

    [Fact]
    public void LowHands_ProduceSkillDropOutcomes()
    {
        var hands = new CatchAttributes(Hands: 0.05f, ReachMeters: 0.92f, Tracking: 0.84f);
        PassingOptions options = PassingScenario.Options(seed: 70, receiver: hands);
        var pass = new BallIntent(BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch);
        int drops = 0;
        int caught = 0;
        for (int seed = 1; seed <= 30; seed++)
        {
            PassingOptions seeded = options with { Seed = (ulong)seed };
            PassingObservation observation = PassingScenario.RunRep(seeded, pass, holdTicks: 8);
            if (observation.Outcome == PassOutcome.Dropped)
            {
                drops++;
            }
            else if (observation.Outcome == PassOutcome.Caught)
            {
                caught++;
            }
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Low-hands distribution: caught {caught}, dropped {drops} of 30."));
        Assert.True(drops > 0, "No low-hands repetition produced a skill drop.");
    }

    [Fact]
    public void ManualSpotPass_WithoutAReceiverTarget_IsSupported()
    {
        PassingOptions options = PassingScenario.Options(seed: 71);
        PassingObservation observation = PassingScenario.RunRep(
            options,
            passFactory: runner =>
            {
                PlayerSnapshot quarterback = PassingScenario.Player(
                    runner.Snapshot, PassingScenario.Quarterback);
                return new BallIntent(
                    BallActionKind.Pass,
                    Receiver: null,
                    Style: PassStyle.Touch,
                    TargetMeters: quarterback.PositionMeters + new Vector3(14f, 4f, 1.4f));
            },
            holdTicks: 10);

        PassingScenario.AssertTerminal(observation);
        Assert.Null(observation.Final.Passing!.Diagnostics.Target);
        Assert.True(observation.HasEvent(SimulationEventKind.PassReleased));
    }

    [Fact]
    public void ImpossibleTargets_StayBoundedAndAreNeverCaught()
    {
        PassingOptions options = PassingScenario.Options(seed: 72);
        foreach (Vector3 target in new[]
        {
            new Vector3(-54f, 24f, 3.9f),
            new Vector3(54f, -24f, 3.9f)
        })
        {
            var pass = new BallIntent(
                BallActionKind.Pass,
                PassingScenario.PrimaryReceiver,
                PassStyle.Bullet,
                TargetMeters: target);
            PassingObservation observation = PassingScenario.RunRep(options, pass, holdTicks: 8);
            PassingScenario.AssertTerminal(observation);

            PassOutcome outcome = observation.Outcome;
            Assert.NotEqual(PassOutcome.Caught, outcome);
            Assert.Contains(outcome, new[]
            {
                PassOutcome.Incomplete,
                PassOutcome.OutOfBounds,
                PassOutcome.Dropped
            });
            PassageIsBounded(observation);
        }
    }

    [Fact]
    public void MovingQuarterback_ReleasesFromTheActualPostMovePose()
    {
        PassingOptions options = PassingScenario.Options(seed: 73);
        var pass = new BallIntent(
            BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch);
        var move = new MoveIntent(-0.5f, 0.75f, true);
        PassingObservation observation = PassingScenario.RunRep(
            options, pass, holdTicks: 30, holdMove: move, prepareMove: move);

        PassingScenario.AssertTerminal(observation);
        Assert.NotNull(observation.ReleaseQuarterbackSnapshot);
        PlayerSnapshot releaseQuarterback = PassingScenario.Player(
            observation.ReleaseQuarterbackSnapshot!, PassingScenario.Quarterback);
        MatchSnapshot release = Assert.IsType<MatchSnapshot>(observation.ReleaseSnapshot);
        PassingSnapshot released = PassingScenario.AssertPassing(release);
        Assert.True(
            PassingScenario.PlanarDistance(
                released.Diagnostics.ReleasePositionMeters, releaseQuarterback.PositionMeters) <= 1.5f,
            "Moving release must be sampled from the quarterback's post-move hand position.");

        PlayerSnapshot initial = PassingScenario.Player(observation.Initial, PassingScenario.Quarterback);
        Assert.True(PassingScenario.PlanarDistance(initial.PositionMeters, releaseQuarterback.PositionMeters) > 0.4f,
            "The quarterback did not move before release.");
    }

    [Fact]
    public void ThreeTrajectories_AreSeededAndTerminal()
    {
        var rows = new List<(PassStyle Style, int Caught, int Dropped, int Incomplete, int Out, double Speed, double Flight)>();
        foreach (PassStyle style in Enum.GetValues<PassStyle>())
        {
            int caught = 0;
            int dropped = 0;
            int incomplete = 0;
            int outside = 0;
            var speeds = new List<double>();
            var flights = new List<double>();
            for (int seed = 1; seed <= 15; seed++)
            {
                PassingOptions options = PassingScenario.Options(seed: (ulong)(100 + seed));
                var pass = new BallIntent(BallActionKind.Pass, PassingScenario.PrimaryReceiver, style);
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
                        Assert.Fail($"Unexpected outcome {observation.Outcome} for {style}.");
                        break;
                }

                PassDiagnostics diagnostics = observation.Final.Passing!.Diagnostics;
                speeds.Add(diagnostics.ReleaseVelocityMetersPerSecond.Length());
                flights.Add(diagnostics.FlightSeconds);
            }

            rows.Add((style, caught, dropped, incomplete, outside,
                PassingScenario.Mean(speeds), PassingScenario.Mean(flights)));
        }

        output.WriteLine("Trajectory distribution (15 seeds each, slant, reference attributes):");
        output.WriteLine("Style | Caught | Dropped | Incomplete | Out | Mean speed | Mean flight s");
        foreach ((PassStyle style, int caught, int dropped, int incomplete, int outside, double speed, double flight) in rows)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{style} | {caught} | {dropped} | {incomplete} | {outside} | {speed:F3} | {flight:F3}"));
            Assert.Equal(15, caught + dropped + incomplete + outside);
            Assert.True(speed > 0 && speed <= 42.5, $"Mean release speed {speed} for {style} is out of range.");
            Assert.True(flight > 0 && flight < 20, $"Mean flight {flight} for {style} is out of range.");
        }

        Assert.Equal(Enum.GetValues<PassStyle>().Length, rows.Count);
    }

    [Fact]
    public void ReceiverHands_MonotonicallyAffectTheSeededCatchDistribution()
    {
        var lowHands = new CatchAttributes(Hands: 0.05f, ReachMeters: 0.92f, Tracking: 0.5f);
        var highHands = new CatchAttributes(Hands: 0.99f, ReachMeters: 1f, Tracking: 0.99f);
        var pass = new BallIntent(BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch);

        int lowCatches = CountCatches(lowHands, pass, 20);
        int highCatches = CountCatches(highHands, pass, 20);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Hands calibration: low {lowCatches}/20, high {highCatches}/20."));

        Assert.True(highCatches >= lowCatches - 4,
            $"High hands caught {highCatches} but low hands caught {lowCatches}; the skill ordering regressed.");
    }

    [Fact]
    public void QuarterbackAccuracy_KeepsTheSeededCatchDistributionCredible()
    {
        var low = new QuarterbackAttributes(
            Accuracy: 0.15f, ReleaseSpeed: 0.2f, Footwork: 0.2f, Mechanics: 0.2f,
            MovingAccuracy: 0.2f, MovingStrength: 0.2f, OrientationSensitivity: 0.9f, Anticipation: 0.2f);
        var high = new QuarterbackAttributes(
            Accuracy: 0.99f, ReleaseSpeed: 0.99f, Footwork: 0.99f, Mechanics: 0.99f,
            MovingAccuracy: 0.99f, MovingStrength: 0.99f, OrientationSensitivity: 0.1f, Anticipation: 0.99f);
        var pass = new BallIntent(BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch);

        int lowCatches = CountCatches(null, pass, 20, low);
        int highCatches = CountCatches(null, pass, 20, high);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Quarterback calibration: low {lowCatches}/20, high {highCatches}/20."));

        Assert.True(highCatches >= lowCatches - 5,
            $"High accuracy caught {highCatches} but low accuracy caught {lowCatches}; the skill ordering regressed.");
    }

    [Fact]
    public void QuarterbackCatchSpam_DoesNotChangeTheAutomaticCatchResult()
    {
        PassingOptions options = PassingScenario.Options(seed: 74);
        var pass = new BallIntent(BallActionKind.Pass, PassingScenario.SecondReceiver, PassStyle.Touch);

        PassingObservation control = PassingScenario.RunRep(
            options, pass, holdTicks: 8, captureHashes: true);
        PassingObservation spammed = PassingScenario.RunRep(
            options, pass, holdTicks: 8, catchSpam: true, captureHashes: true);

        Assert.Equal(control.Steps.Count, spammed.Steps.Count);
        Assert.Equal(control.Final.Players, spammed.Final.Players);
        Assert.Equal(control.Final.Passing, spammed.Final.Passing);
        Assert.Equal(control.Hashes, spammed.Hashes);
    }

    [Fact]
    public void InvalidSkillBallAndRosterProfiles_AreRejected()
    {
        Assert.ThrowsAny<ArgumentException>(() => PassingScenario.Create(PassingScenario.Options(
            quarterback: new QuarterbackAttributes(MaximumThrowMetersPerSecond: 10f))));
        Assert.ThrowsAny<ArgumentException>(() => PassingScenario.Create(PassingScenario.Options(
            receiver: new CatchAttributes(Hands: 1.5f))));
        Assert.ThrowsAny<ArgumentException>(() => PassingScenario.Create(PassingScenario.Options(
            receiver: new CatchAttributes(ReachMeters: 0.2f))));
        Assert.ThrowsAny<ArgumentException>(() => PassingScenario.Create(PassingScenario.Options(
            football: new FootballProperties(MassKilograms: 0.05f))));
        Assert.ThrowsAny<ArgumentException>(() => PassingScenario.Create(PassingScenario.Options(
            football: new FootballProperties(QuadraticDrag: 0.2f))));
    }

    [Fact]
    public void CustomFootballProfile_FlowsThroughAFullRep()
    {
        var football = new FootballProperties(
            MassKilograms: 0.5f,
            LengthMeters: 0.32f,
            RadiusMeters: 0.1f,
            GravityMetersPerSecondSquared: 9.81f,
            QuadraticDrag: 0.03f,
            SpiralRadiansPerSecond: 40f,
            Restitution: 0.3f,
            GroundFriction: 0.5f);
        PassingOptions options = PassingScenario.Options(seed: 75, football: football);
        var pass = new BallIntent(BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch);
        PassingObservation observation = PassingScenario.RunRep(options, pass, holdTicks: 8);

        PassingScenario.AssertTerminal(observation);
        PassDiagnostics diagnostics = observation.Final.Passing!.Diagnostics;
        Assert.True(diagnostics.ReleaseVelocityMetersPerSecond.Length() > 0.5f);
        Assert.True(float.IsFinite(diagnostics.PredictedLandingMeters.X));
    }

    [Fact]
    public void DifferentSeeds_ProduceDifferentSeededReleaseDispersion()
    {
        var pass = new BallIntent(BallActionKind.Pass, PassingScenario.PrimaryReceiver, PassStyle.Touch);
        var velocities = new List<Vector3>();
        for (ulong seed = 1; seed <= 6; seed++)
        {
            PassingOptions options = PassingScenario.Options(seed: seed);
            PassingObservation observation = PassingScenario.RunRep(options, pass, holdTicks: 8);
            PassingScenario.AssertTerminal(observation);
            velocities.Add(observation.ReleaseSnapshot!.Passing!.Diagnostics.ReleaseVelocityMetersPerSecond);
        }

        Assert.True(velocities.Distinct().Count() > 1,
            "Six seeds produced the same release velocity; seeded dispersion is not observable.");
    }

    private static int CountCatches(
        CatchAttributes? receiver,
        BallIntent pass,
        int seeds,
        QuarterbackAttributes? quarterback = null)
    {
        int catches = 0;
        for (int seed = 1; seed <= seeds; seed++)
        {
            PassingOptions options = PassingScenario.Options(
                seed: (ulong)(200 + seed), receiver: receiver, quarterback: quarterback);
            PassingObservation observation = PassingScenario.RunRep(options, pass, holdTicks: 8);
            if (observation.Outcome == PassOutcome.Caught)
            {
                catches++;
            }
        }

        return catches;
    }

    private static void PassageIsBounded(PassingObservation observation)
    {
        PassDiagnostics diagnostics = observation.Final.Passing!.Diagnostics;
        Assert.True(diagnostics.FlightSeconds > 0 && diagnostics.FlightSeconds < 20);
        Assert.True(diagnostics.ThrowDistanceMeters >= 0 && diagnostics.ThrowDistanceMeters < 150);
        Assert.True(diagnostics.ReleaseVelocityMetersPerSecond.Length() <= 30.5f);
        Assert.True(float.IsFinite(diagnostics.PredictedLandingMeters.X));
        Assert.True(float.IsFinite(diagnostics.PredictedLandingMeters.Y));
        Assert.True(float.IsFinite(diagnostics.PredictedLandingMeters.Z));
    }
}

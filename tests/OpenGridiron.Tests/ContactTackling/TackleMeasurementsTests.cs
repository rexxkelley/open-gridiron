// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.ContactTackling;

/// <summary>
/// Seeded calibration table for Linebacker versus RunningBack across approach angle and closing speed.
/// The assertions are structural and loosely monotonic only; exact rates are evidence, not a contract.
/// </summary>
public sealed class TackleMeasurementsTests(ITestOutputHelper output)
{
    private static readonly float[] ApproachAnglesDegrees = [0f, 45f, 90f, 135f];
    private static readonly float[] ClosingSpeeds = [2f, 4f, 6f, 9f];
    private const int SeedsPerCell = 20;

    [Fact]
    public void RecordTackleOutcomeDistributionByApproachAngleAndClosingSpeed()
    {
        var successes = new Dictionary<(float Angle, float Speed), int>();
        var finishes = new Dictionary<(float Angle, float Speed), int>();
        output.WriteLine(
            "Angle deg | Closing m/s | Wrapped | Dragging | Completed | Broken | Stumbled | Glancing | " +
            "Missed | Established | Finished");

        for (int angleIndex = 0; angleIndex < ApproachAnglesDegrees.Length; angleIndex++)
        {
            float angle = ApproachAnglesDegrees[angleIndex];
            for (int speedIndex = 0; speedIndex < ClosingSpeeds.Length; speedIndex++)
            {
                float speed = ClosingSpeeds[speedIndex];
                var counts = new Dictionary<TackleOutcome, int>();
                int successesInCell = 0;
                int finishesInCell = 0;
                int seedBase = 20_000 + (angleIndex * ClosingSpeeds.Length + speedIndex) * SeedsPerCell;
                for (int seedOffset = 1; seedOffset <= SeedsPerCell; seedOffset++)
                {
                    int seed = seedBase + seedOffset;
                    (ContactBody tackler, ContactBody carrier, ContactManifold manifold) =
                        TackleFixture.Pair(angle, speed);
                    TackleEligibility eligibility = Tackling.Check(
                        in tackler, in carrier, ContactIntent.Tackle(), manifoldThisTick: true,
                        TackleFixture.Dt);
                    Assert.True(eligibility.Eligible,
                        $"Calibration cell {angle} deg / {speed} m/s was unexpectedly ineligible " +
                        $"(Reason {eligibility.Reason}).");

                    var random = new SplitMix64((ulong)seed);
                    TackleResult result = Tackling.Attempt(
                        in tackler, in carrier, ContactIntent.Tackle(), in manifold, default,
                        TackleFixture.Dt, ref random);
                    Assert.NotEqual(TackleOutcome.None, result.Outcome);
                    Assert.Equal(SplitMix64.StateAfter((ulong)seed, 1), random.State);
                    Assert.InRange(result.CarrierDisplacementMeters.Length(), 0f,
                        Tackling.MaximumCarrierDisplacementMeters);
                    Assert.InRange(result.TacklerDisplacementMeters.Length(), 0f,
                        Tackling.MaximumTacklerDisplacementMeters);
                    Assert.True(float.IsFinite(result.CarrierBalanceDelta));
                    Assert.True(float.IsFinite(result.TacklerBalanceDelta));
                    Assert.Equal(0f, result.CarrierDisplacementMeters.Z);
                    if (result.Outcome is TackleOutcome.Completed or TackleOutcome.Assisted)
                    {
                        Assert.Equal(ContactStatus.Downed, result.CarrierStatus);
                    }
                    else
                    {
                        Assert.NotEqual(ContactStatus.Downed, result.CarrierStatus);
                    }

                    counts[result.Outcome] = counts.GetValueOrDefault(result.Outcome) + 1;
                    if (result.Outcome is TackleOutcome.Wrapped or TackleOutcome.DraggingCarrier or
                        TackleOutcome.Completed or TackleOutcome.Assisted)
                    {
                        successesInCell++;
                    }

                    if (result.Outcome is TackleOutcome.Completed or TackleOutcome.Assisted)
                    {
                        finishesInCell++;
                    }
                }

                successes[(angle, speed)] = successesInCell;
                finishes[(angle, speed)] = finishesInCell;
                Assert.Equal(SeedsPerCell, counts.Values.Sum());
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{angle:F0} | {speed:F0} | {Count(counts, TackleOutcome.Wrapped)} | " +
                    $"{Count(counts, TackleOutcome.DraggingCarrier)} | " +
                    $"{Count(counts, TackleOutcome.Completed)} | " +
                    $"{Count(counts, TackleOutcome.BrokenByCarrier)} | " +
                    $"{Count(counts, TackleOutcome.CarrierStumbled)} | " +
                    $"{Count(counts, TackleOutcome.Glancing)} | " +
                    $"{Count(counts, TackleOutcome.Missed)} | " +
                    $"{successesInCell}/{SeedsPerCell} | {finishesInCell}/{SeedsPerCell}"));
            }
        }

        int frontalEstablished = 0;
        int chaseEstablished = 0;
        foreach (float speed in ClosingSpeeds)
        {
            int frontal = successes[(0f, speed)];
            int chase = successes[(135f, speed)];
            frontalEstablished += frontal;
            chaseEstablished += chase;
            int frontalFinishes = finishes[(0f, speed)];
            int chaseFinishes = finishes[(135f, speed)];
            output.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "Monotonic check {0:F0} m/s: frontal {1}/{2} established and {3}/{2} finished; chase " +
                "{4}/{2} established and {5}/{2} finished.",
                speed, frontal, SeedsPerCell, frontalFinishes, chase, chaseFinishes));
            Assert.True(frontalFinishes >= chaseFinishes,
                $"Frontal finishes {frontalFinishes} were worse than the 135-degree chase {chaseFinishes} " +
                $"at {speed} m/s.");
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Aggregate established: frontal {frontalEstablished}/{SeedsPerCell * ClosingSpeeds.Length} " +
            $"versus chase {chaseEstablished}/{SeedsPerCell * ClosingSpeeds.Length}."));
        Assert.True(frontalEstablished >= chaseEstablished,
            $"Aggregate frontal establishment {frontalEstablished} was worse than the chase " +
            $"{chaseEstablished}.");
    }

    private static int Count(Dictionary<TackleOutcome, int> counts, TackleOutcome outcome) =>
        counts.GetValueOrDefault(outcome);
}

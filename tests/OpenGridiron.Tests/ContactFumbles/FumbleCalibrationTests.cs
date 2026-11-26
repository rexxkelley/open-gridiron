// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.ContactFumbles;

/// <summary>
/// Seeded M3-06 calibration batch. This asserts only structural validity and monotone sanity; the printed
/// table is the tuning evidence for the milestone report rather than a brittle exact-frequency gate.
/// </summary>
public sealed class FumbleCalibrationTests(ITestOutputHelper output)
{
    private static readonly float[] Intensities = [0.2f, 0.5f, 0.8f, 0.95f];
    private static readonly float[] Securities = [0.3f, 0.8f, 0.95f];

    [Fact]
    public void ContactFumbles_PrintFrequencyByIntensityAndSecurity()
    {
        ContactBody contact = FumbleCases.Defender();
        var counts = new int[Intensities.Length, Securities.Length];
        int minimumSpeed = int.MaxValue;
        int maximumSpeed = 0;

        output.WriteLine("M3-06 contact fumble frequency, 20 seeds per cell, downed blindside ball-side hit");
        output.WriteLine("intensity | security 0.30 | security 0.80 | security 0.95");
        for (int intensityIndex = 0; intensityIndex < Intensities.Length; intensityIndex++)
        {
            for (int securityIndex = 0; securityIndex < Securities.Length; securityIndex++)
            {
                ContactAttributes attributes = ContactProfiles.RunningBack with
                {
                    BallSecurity = Securities[securityIndex]
                };
                ContactBody carrier = FumbleCases.Carrier(attributes: attributes, balance: 0.5f);
                for (int seed = 1; seed <= 20; seed++)
                {
                    var random = new SplitMix64((ulong)seed);
                    FumbleDecision decision = Fumbles.EvaluateContact(
                        carrier, contact, Intensities[intensityIndex], true, ref random);
                    if (!decision.Fumbled)
                    {
                        continue;
                    }

                    counts[intensityIndex, securityIndex]++;
                    Assert.Equal(FumbleReason.TackleStrip, decision.Reason);
                    FumbleCases.AssertDecisionIsBounded(decision, carrier);
                    int speed = (int)MathF.Round(decision.ReleaseVelocityMetersPerSecond.Length());
                    minimumSpeed = Math.Min(minimumSpeed, speed);
                    maximumSpeed = Math.Max(maximumSpeed, speed);
                }
            }

            output.WriteLine(
                $"{Intensities[intensityIndex],9:F2} | {counts[intensityIndex, 0],13} | "
                + $"{counts[intensityIndex, 1],13} | {counts[intensityIndex, 2],13}");
        }

        output.WriteLine(
            $"Observed release speeds (rounded m/s): min {minimumSpeed}, max {maximumSpeed}; "
            + $"cap {Fumbles.MaximumFumbleReleaseSpeedMetersPerSecond:F0} m/s");

        for (int securityIndex = 0; securityIndex < Securities.Length; securityIndex++)
        {
            Assert.Equal(0, counts[0, securityIndex]);
            for (int intensityIndex = 1; intensityIndex < Intensities.Length; intensityIndex++)
            {
                Assert.True(
                    counts[intensityIndex, securityIndex] >= counts[intensityIndex - 1, securityIndex],
                    "Fumble frequency must not fall as contact intensity rises.");
            }
        }

        for (int intensityIndex = 0; intensityIndex < Intensities.Length; intensityIndex++)
        {
            for (int securityIndex = 1; securityIndex < Securities.Length; securityIndex++)
            {
                Assert.True(
                    counts[intensityIndex, securityIndex] <= counts[intensityIndex, securityIndex - 1],
                    "Fumble frequency must not rise as ball security improves.");
            }
        }

        for (int intensityIndex = 0; intensityIndex < Intensities.Length; intensityIndex++)
        {
            for (int securityIndex = 0; securityIndex < Securities.Length; securityIndex++)
            {
                Assert.InRange(counts[intensityIndex, securityIndex], 0, 20);
            }
        }

        Assert.True(
            counts[Intensities.Length - 1, 0] > counts[Intensities.Length - 1, Securities.Length - 1],
            "The highest-intensity low-security cell must fumble more often than the high-security cell.");
    }
}

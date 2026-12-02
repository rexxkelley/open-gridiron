// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Numerics;
using System.Text;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Passing;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.PassingThrow;

/// <summary>
/// Time-of-flight evidence for planned throws. Short and intermediate throws need NFL-like zip: a 5-10 yard
/// touch pass arrives in roughly 0.4-0.7 s and a 15 yard one in about 0.7-0.9 s, while a deliberate lob still
/// hangs over underneath coverage. Flight time is measured on the authoritative ball integrator, from release to
/// the moment the ball reaches the target's downfield distance.
/// </summary>
public sealed class QuarterbackFlightTimeTests(ITestOutputHelper output)
{
    private const float MetersPerYard = 0.9144f;
    private static readonly float[] Yards = [5f, 10f, 15f, 25f, 40f];

    [Fact]
    public void FlightTimeTableStaysInsideTheNflBands()
    {
        QuarterbackAttributes skill = QuarterbackAttributes.Reference;
        var table = new StringBuilder("style   yards  seconds  release m/s  elevation deg\n");
        foreach (PassStyle style in new[] { PassStyle.Bullet, PassStyle.Touch, PassStyle.Lob })
        {
            foreach (float yards in Yards)
            {
                (float seconds, float speed, float elevation) = Measure(style, yards, skill);
                table.Append(CultureInfo.InvariantCulture,
                    $"{style,-7} {yards,5:F0}  {seconds,7:F3}  {speed,11:F2}  {elevation,13:F1}\n");
            }
        }

        output.WriteLine(table.ToString());

        AssertBand(PassStyle.Bullet, 5f, 0.15f, 0.45f, skill);
        AssertBand(PassStyle.Bullet, 10f, 0.30f, 0.60f, skill);
        AssertBand(PassStyle.Bullet, 15f, 0.45f, 0.80f, skill);
        AssertBand(PassStyle.Bullet, 25f, 0.75f, 1.20f, skill);
        AssertBand(PassStyle.Bullet, 40f, 1.20f, 1.80f, skill);

        AssertBand(PassStyle.Touch, 5f, 0.35f, 0.55f, skill);
        AssertBand(PassStyle.Touch, 10f, 0.45f, 0.72f, skill);
        AssertBand(PassStyle.Touch, 15f, 0.65f, 0.92f, skill);
        AssertBand(PassStyle.Touch, 25f, 0.95f, 1.50f, skill);
        AssertBand(PassStyle.Touch, 40f, 1.50f, 2.20f, skill);

        // A lob is the deliberate throw over underneath coverage: it hangs clearly longer than touch at every
        // range, but a short lob is no longer a full second moon ball.
        AssertBand(PassStyle.Lob, 5f, 0.50f, 0.85f, skill);
        AssertBand(PassStyle.Lob, 10f, 0.65f, 1.00f, skill);
        AssertBand(PassStyle.Lob, 40f, 1.90f, 3.00f, skill);
        foreach (float yards in Yards)
        {
            float touch = Measure(PassStyle.Touch, yards, skill).Seconds;
            float lob = Measure(PassStyle.Lob, yards, skill).Seconds;
            float bullet = Measure(PassStyle.Bullet, yards, skill).Seconds;
            Assert.True(bullet + 0.05f < touch, $"{yards} yd bullet {bullet:F3} s was not quicker than touch {touch:F3} s.");
            Assert.True(touch + 0.10f < lob, $"{yards} yd touch {touch:F3} s was not quicker than lob {lob:F3} s.");
        }
    }

    [Theory]
    [InlineData(PassStyle.Bullet, 25f)]
    [InlineData(PassStyle.Bullet, 40f)]
    [InlineData(PassStyle.Touch, 15f)]
    [InlineData(PassStyle.Touch, 25f)]
    [InlineData(PassStyle.Touch, 40f)]
    public void ArmStrengthStillSeparatesQuarterbacks(PassStyle style, float yards)
    {
        QuarterbackAttributes weak = QuarterbackAttributes.Reference with { MaximumThrowMetersPerSecond = 24f };
        QuarterbackAttributes strong = QuarterbackAttributes.Reference with { MaximumThrowMetersPerSecond = 36f };

        (float weakSeconds, float weakSpeed, _) = Measure(style, yards, weak);
        (float strongSeconds, float strongSpeed, _) = Measure(style, yards, strong);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{style} {yards} yd: weak {weakSeconds:F3} s @ {weakSpeed:F2} m/s, strong {strongSeconds:F3} s @ {strongSpeed:F2} m/s"));

        Assert.True(strongSeconds + 0.03f < weakSeconds,
            $"A 36 m/s arm ({strongSeconds:F3} s) did not beat a 24 m/s arm ({weakSeconds:F3} s).");
        Assert.True(weakSpeed <= 24f * 1.01f, $"The weak arm released at {weakSpeed:F2} m/s over its cap.");
    }

    [Theory]
    [InlineData(PassStyle.Bullet)]
    [InlineData(PassStyle.Touch)]
    [InlineData(PassStyle.Lob)]
    public void FasterShortThrowsStillArriveOnTheTarget(PassStyle style)
    {
        foreach (float yards in Yards)
        {
            Vector3 target = new(yards * MetersPerYard, 0, 1.35f);
            ThrowPlan plan = QuarterbackFixture.Plan(target, style);
            Assert.True(plan.Reachable, $"{style} {yards} yd should be reachable.");
            Assert.True(QuarterbackFixture.ClosestApproach(QuarterbackFixture.ReleasePoint, plan, target) < 0.75f,
                $"{style} {yards} yd missed the chest target.");
        }
    }

    /// <summary>
    /// GF-26: a strong arm with full velocity preference used to fire 5-15 yard bullets near 29 m/s, above the
    /// receiver catch envelope, so the ball passed through the receiver and landed several metres long.
    /// </summary>
    [Theory]
    [InlineData(5f)]
    [InlineData(10f)]
    [InlineData(15f)]
    public void StrongArmShortBulletStaysCatchable(float yards)
    {
        Vector3 target = new(yards * MetersPerYard, 0, 1.35f);
        ThrowPlan plan = QuarterbackFixture.Plan(
            target, PassStyle.Bullet, preference: 1, skill: QuarterbackFixture.FullConfidence(maximumSpeed: 34));
        // Ball speed when it reaches the receiver's distance, which is what the catch envelope judges
        // (about 24 m/s relative for a reference-tracking receiver).
        const float step = 1f / 240f;
        float seconds = 0f;
        Vector3 previous = QuarterbackFixture.ReleasePoint;
        Vector3 position = previous;
        while (position.X < target.X && seconds < 3f)
        {
            seconds += step;
            previous = position;
            position = FootballPhysics.PredictPosition(
                QuarterbackFixture.ReleasePoint, plan.Velocity, FootballProperties.Reference,
                QuarterbackFixture.StepSeconds, seconds);
        }

        float arrival = Vector3.Distance(position, previous) / step;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{yards} yd bullet release {plan.Velocity.Length():F2} m/s, arrival {arrival:F2} m/s"));
        Assert.True(plan.Reachable);
        Assert.True(arrival <= 24f, $"{yards} yd strong-arm bullet arrived at {arrival:F2} m/s.");
        Assert.True(QuarterbackFixture.ClosestApproach(QuarterbackFixture.ReleasePoint, plan, target) < 0.75f);
    }

    private static void AssertBand(PassStyle style, float yards, float minimum, float maximum, QuarterbackAttributes skill)
    {
        float seconds = Measure(style, yards, skill).Seconds;
        Assert.True(seconds >= minimum && seconds <= maximum,
            $"{style} {yards} yd flew {seconds:F3} s, outside [{minimum:F2}, {maximum:F2}] s.");
    }

    /// <summary>Plans a dispersion-free throw and integrates the ball until it reaches the target's distance.</summary>
    internal static (float Seconds, float Speed, float ElevationDegrees) Measure(
        PassStyle style, float yards, QuarterbackAttributes skill)
    {
        float distance = yards * MetersPerYard;
        Vector3 target = new(distance, 0, 1.35f);
        QuarterbackAttributes exact = skill with
        {
            Accuracy = 1,
            Mechanics = 1,
            MovingAccuracy = 1,
            OrientationSensitivity = 0
        };
        ThrowPlan plan = QuarterbackFixture.Plan(target, style, skill: exact);
        float step = 1f / 240f;
        float seconds = 0f;
        Vector3 position = QuarterbackFixture.ReleasePoint;
        while (position.X < distance && seconds < 6f)
        {
            seconds += step;
            position = FootballPhysics.PredictPosition(
                QuarterbackFixture.ReleasePoint, plan.Velocity, FootballProperties.Reference,
                QuarterbackFixture.StepSeconds, seconds);
        }

        float elevation = QuarterbackFixture.ElevationRadians(plan.Velocity) * 180f / MathF.PI;
        return (seconds, plan.Velocity.Length(), elevation);
    }
}

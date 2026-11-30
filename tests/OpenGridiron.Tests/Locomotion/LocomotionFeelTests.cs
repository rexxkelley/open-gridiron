// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Locomotion;

/// <summary>
/// Measures how cuts, stops and re-acceleration feel for the reference athletes and pins them to football-grounded
/// ranges. A cut starts on the tick the stick swings to the new direction (sprint still held) and completes once both
/// travel and facing are within <see cref="AlignedRadians"/> of it. Drift is how far the athlete is carried off the
/// new line by his old momentum: the perpendicular offset for 45 and 90 degree cuts, the overshoot for a reversal.
/// </summary>
public sealed class LocomotionFeelTests(ITestOutputHelper output)
{
    private const double AlignedRadians = 0.15;
    private const double Step = LocomotionScenario.StepSeconds;

    internal readonly record struct CutMeasurement(
        float EntrySpeed,
        double CutSeconds,
        double DriftMeters,
        float MinimumSpeed,
        float ExitSpeed,
        double ReaccelerationSeconds);

    internal readonly record struct StopMeasurement(float EntrySpeed, double Seconds, double Meters);

    public static TheoryData<string> SkillProfiles => new() { "RunningBack", "WideReceiver", "Cornerback" };

    [Fact]
    public void RecordFeelTable()
    {
        output.WriteLine("Profile | Entry | Cut | Seconds | Drift m | Min m/s | Exit m/s | Re-reach 90% s");
        foreach ((string name, PlayerPhysicalProperties physical) in Profiles())
        {
            foreach ((string label, float entry, bool sprint) in Entries(physical))
            {
                foreach (int degrees in new[] { 45, 90, 180 })
                {
                    CutMeasurement cut = MeasureCut(physical, degrees, entry, sprint);
                    output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                        $"{name} | {label} {entry:F2} | {degrees} | {cut.CutSeconds:F3} | {cut.DriftMeters:F2} | " +
                        $"{cut.MinimumSpeed:F2} | {cut.ExitSpeed:F2} | {cut.ReaccelerationSeconds:F3}"));
                }
            }

            StopMeasurement stop = MeasureStop(physical);
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{name} | stop from {stop.EntrySpeed:F2} | {stop.Seconds:F3} s | {stop.Meters:F2} m"));
        }
    }

    [Theory]
    [MemberData(nameof(SkillProfiles))]
    public void NinetyDegreeCutFromEightMetersPerSecond_PlantsAndRedirectsCrisply(string profile)
    {
        PlayerPhysicalProperties physical = Profile(profile);
        CutMeasurement cut = MeasureCut(physical, 90, 8f, sprint: true);

        // Elite backs and receivers finish a 90 degree cut from about 8 m/s in roughly 0.3-0.55 s and are carried
        // one to two meters past the cut point. Anything faster is a robotic snap; anything slower reads as ice.
        Assert.InRange(cut.CutSeconds, 0.3, 0.55);
        Assert.InRange(cut.DriftMeters, 0.6, 2.0);
        Assert.True(cut.MinimumSpeed < 6f, $"A hard cut should cost speed; the minimum was {cut.MinimumSpeed}.");
        Assert.True(cut.ReaccelerationSeconds <= 1.3,
            $"Re-reaching 90% of entry speed took {cut.ReaccelerationSeconds} s.");
    }

    [Theory]
    [MemberData(nameof(SkillProfiles))]
    public void NinetyDegreeCutFromFullSprint_KeepsRealisticMomentum(string profile)
    {
        PlayerPhysicalProperties physical = Profile(profile);
        CutMeasurement cut = MeasureCut(physical, 90, physical.MaxSprintSpeedMetersPerSecond, sprint: true);

        Assert.InRange(cut.CutSeconds, 0.35, 0.7);
        Assert.InRange(cut.DriftMeters, 0.9, 2.8);
    }

    [Theory]
    [MemberData(nameof(SkillProfiles))]
    public void FortyFiveDegreeCutFromFullSprint_CarriesSpeedThroughTheCut(string profile)
    {
        PlayerPhysicalProperties physical = Profile(profile);
        CutMeasurement cut = MeasureCut(physical, 45, physical.MaxSprintSpeedMetersPerSecond, sprint: true);

        Assert.InRange(cut.CutSeconds, 0.2, 0.55);
        Assert.InRange(cut.DriftMeters, 0.2, 1.8);
        Assert.True(cut.MinimumSpeed >= 0.6f * cut.EntrySpeed,
            $"A 45 degree cut should keep most of its speed; the minimum was {cut.MinimumSpeed} of {cut.EntrySpeed}.");
    }

    [Theory]
    [MemberData(nameof(SkillProfiles))]
    public void ReversalFromFullSprint_PlantsBeforeDrivingBack(string profile)
    {
        PlayerPhysicalProperties physical = Profile(profile);
        CutMeasurement cut = MeasureCut(physical, 180, physical.MaxSprintSpeedMetersPerSecond, sprint: true);

        Assert.InRange(cut.CutSeconds, 0.5, 1.0);
        Assert.InRange(cut.DriftMeters, 1.5, 3.6);
        Assert.True(cut.MinimumSpeed < 1f, "A reversal must plant through a near stop.");
    }

    [Theory]
    [MemberData(nameof(SkillProfiles))]
    public void NinetyDegreeCutAtModerateSpeed_IsCrisp(string profile)
    {
        PlayerPhysicalProperties physical = Profile(profile);
        CutMeasurement cut = MeasureCut(physical, 90, 5f, sprint: false);

        Assert.InRange(cut.CutSeconds, 0.15, 0.4);
        Assert.InRange(cut.DriftMeters, 0.1, 0.8);
    }

    [Theory]
    [MemberData(nameof(SkillProfiles))]
    public void ReleaseFromFullSprint_StopsInAFewMeters(string profile)
    {
        StopMeasurement stop = MeasureStop(Profile(profile));

        Assert.InRange(stop.Seconds, 0.8, 1.5);
        Assert.InRange(stop.Meters, 3, 7.5);
    }

    [Fact]
    public void LinemenCutAndStopMoreSlowlyThanBacks()
    {
        PlayerPhysicalProperties back = LocomotionProfiles.RunningBack;
        PlayerPhysicalProperties lineman = LocomotionProfiles.OffensiveLineman;
        const float entry = 5.5f;
        CutMeasurement backCut = MeasureCut(back, 90, entry, sprint: true);
        CutMeasurement linemanCut = MeasureCut(lineman, 90, entry, sprint: true);

        Assert.True(linemanCut.CutSeconds > backCut.CutSeconds * 1.2,
            $"Lineman {linemanCut.CutSeconds} s vs back {backCut.CutSeconds} s.");
        Assert.True(linemanCut.DriftMeters > backCut.DriftMeters * 1.2,
            $"Lineman {linemanCut.DriftMeters} m vs back {backCut.DriftMeters} m.");
    }

    [Fact]
    public void GentleSteeringAtSprint_CarvesWithoutLosingSpeed()
    {
        // A slight stick bend at top speed is a carve, not a plant: speed is held and the turn radius stays wide.
        PlayerPhysicalProperties physical = LocomotionProfiles.RunningBack;
        float entry = physical.MaxSprintSpeedMetersPerSecond;
        using MatchRunner runner = LocomotionScenario.Runner(physical, position: new Vector3(-40, 0, 0),
            velocity: new Vector3(entry, 0, 0));
        double angle = 15 * Math.PI / 180;
        float minimum = entry;
        PlayerSnapshot player = runner.Snapshot.Players[0];
        for (int tick = 0; tick < 60; tick++)
        {
            player = LocomotionScenario.Commit(runner, (float)Math.Cos(angle), (float)Math.Sin(angle), sprint: true);
            minimum = MathF.Min(minimum, LocomotionScenario.Speed(player));
        }

        Assert.True(minimum >= entry * 0.93f, $"A 15 degree carve dropped to {minimum} of {entry} m/s.");
        double travel = Math.Atan2(player.VelocityMetersPerSecond.Y, player.VelocityMetersPerSecond.X);
        Assert.True(LocomotionScenario.HeadingError(travel, angle) <= 0.05, $"Travel settled at {travel} rad.");
    }

    [Fact]
    public void EveryTickStaysWithinThePublishedPlantBudget()
    {
        // Direction cycles through carves, plants and reversals; no tick may exceed the published maximum.
        foreach ((string name, PlayerPhysicalProperties physical) in Profiles())
        {
            using MatchRunner runner = LocomotionScenario.Runner(physical, position: new Vector3(-10, 0, 0));
            double limit = LocomotionProfiles.MaximumPlantAcceleration(physical) * Step * (1 + 1e-4) + 1e-4;
            PlayerSnapshot player = runner.Snapshot.Players[0];
            for (int tick = 0; tick < 1_200; tick++)
            {
                double angle = (tick / 40) * 2.3;
                Vector3 before = player.VelocityMetersPerSecond;
                player = LocomotionScenario.Commit(runner, (float)Math.Cos(angle), (float)Math.Sin(angle),
                    sprint: tick % 120 < 80);
                double change = Vector3.Distance(before, player.VelocityMetersPerSecond);
                SimulationConfiguration configuration = runner.Configuration;
                bool clipped = Math.Abs(player.PositionMeters.X) >=
                    configuration.Field.EndLineXMeters + configuration.PracticeRunoffMeters - 0.01 ||
                    Math.Abs(player.PositionMeters.Y) >=
                    configuration.Field.SidelineYMeters + configuration.PracticeRunoffMeters - 0.01;
                Assert.True(clipped || change <= limit, $"{name} tick {tick} changed velocity by {change / Step} m/s².");
            }
        }
    }

    internal static CutMeasurement MeasureCut(PlayerPhysicalProperties physical, int degrees, float entrySpeed, bool sprint)
    {
        using MatchRunner runner = LocomotionScenario.Runner(physical, position: new Vector3(-20, 0, 0),
            velocity: new Vector3(entrySpeed, 0, 0));
        double angle = degrees * Math.PI / 180;
        var direction = new Vector2((float)Math.Cos(angle), (float)Math.Sin(angle));
        var old = Vector2.UnitX;
        Vector2 offAxis = degrees >= 180 ? old : Vector2.Normalize(old - Vector2.Dot(old, direction) * direction);
        Vector2 start = new(-20, 0);

        int cutTick = -1;
        int reachTick = -1;
        double drift = 0;
        float minimum = entrySpeed;
        float exit = 0;
        for (int tick = 1; tick <= 300 && (cutTick < 0 || reachTick < 0); tick++)
        {
            PlayerSnapshot player = LocomotionScenario.Commit(runner, direction.X, direction.Y, sprint);
            var position = new Vector2(player.PositionMeters.X, player.PositionMeters.Y);
            var velocity = new Vector2(player.VelocityMetersPerSecond.X, player.VelocityMetersPerSecond.Y);
            float speed = velocity.Length();
            if (cutTick < 0)
            {
                minimum = MathF.Min(minimum, speed);
                drift = Math.Max(drift, Vector2.Dot(position - start, offAxis));
                double travel = Math.Atan2(velocity.Y, velocity.X);
                if (speed >= 0.5f && LocomotionScenario.HeadingError(travel, angle) <= AlignedRadians &&
                    LocomotionScenario.HeadingError(player.HeadingRadians, angle) <= AlignedRadians)
                {
                    cutTick = tick;
                    exit = speed;
                }
            }

            if (reachTick < 0 && Vector2.Dot(velocity, direction) >= 0.9f * MathF.Min(entrySpeed,
                    sprint ? physical.MaxSprintSpeedMetersPerSecond : physical.MaxSpeedMetersPerSecond))
            {
                reachTick = tick;
            }
        }

        return new CutMeasurement(entrySpeed,
            cutTick < 0 ? double.PositiveInfinity : cutTick * Step,
            drift, minimum, exit,
            reachTick < 0 ? double.PositiveInfinity : reachTick * Step);
    }

    internal static StopMeasurement MeasureStop(PlayerPhysicalProperties physical)
    {
        float entry = physical.MaxSprintSpeedMetersPerSecond;
        using MatchRunner runner = LocomotionScenario.Runner(physical, position: new Vector3(-20, 0, 0),
            velocity: new Vector3(entry, 0, 0));
        PlayerSnapshot player = runner.Snapshot.Players[0];
        int ticks = 0;
        while (LocomotionScenario.Speed(player) > 1e-4f && ticks < 600)
        {
            player = LocomotionScenario.CommitIdle(runner);
            ticks++;
        }

        return new StopMeasurement(entry, ticks * Step, player.PositionMeters.X + 20);
    }

    private static PlayerPhysicalProperties Profile(string name) => Profiles().Single(entry => entry.Name == name).Physical;

    private static IEnumerable<(string Name, PlayerPhysicalProperties Physical)> Profiles()
    {
        yield return ("RunningBack", LocomotionProfiles.RunningBack);
        yield return ("WideReceiver", LocomotionProfiles.WideReceiver);
        yield return ("Cornerback", LocomotionProfiles.Cornerback);
        yield return ("Linebacker", LocomotionProfiles.Linebacker);
        yield return ("Quarterback", LocomotionProfiles.Quarterback);
        yield return ("OffensiveLineman", LocomotionProfiles.OffensiveLineman);
    }

    private static IEnumerable<(string Label, float Speed, bool Sprint)> Entries(PlayerPhysicalProperties physical)
    {
        yield return ("sprint", physical.MaxSprintSpeedMetersPerSecond, true);
        if (physical.MaxSprintSpeedMetersPerSecond > 8f)
        {
            yield return ("8 m/s", 8f, true);
        }

        yield return ("run", physical.MaxSpeedMetersPerSecond, false);
        yield return ("5 m/s", MathF.Min(5f, physical.MaxSpeedMetersPerSecond), false);
    }
}

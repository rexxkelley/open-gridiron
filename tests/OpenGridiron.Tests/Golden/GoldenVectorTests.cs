// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using OpenGridiron.Cli;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.Golden;

public sealed partial class GoldenVectorTests
{
    private const int DrawCount = 64;
    private const float Tick = 1f / 60f;

    [Fact]
    public void TierOneVectorsCoverDeclaredBranches()
    {
        var tables = new (string Name, object Table)[]
        {
            ("splitmix64", SplitMixVectors()),
            ("numerics", NumericsVectors()),
            ("libm", LibmVectors()),
            ("locomotion", LocomotionVectors()),
            ("ball", BallVectors()),
            ("quarterback", QuarterbackVectors()),
            ("catching", CatchingVectors()),
            ("possession", PossessionVectors()),
            ("contact-geometry", ContactGeometryVectors()),
            ("contact-solver", ContactSolverVectors()),
            ("contested-catching", ContestedCatchingVectors()),
            ("fumbles", FumbleVectors())
        };
        if (Environment.GetEnvironmentVariable("OPENGRIDIRON_EXPORT_GOLDEN_VECTORS") != "1")
        {
            return;
        }

        string path = Path.Combine(GoldenTraceTests.GoldensDirectory, "vectors");
        Directory.CreateDirectory(path);
        foreach ((string name, object table) in tables)
        {
            var document = new
            {
                format = "opengridiron.golden-vector",
                schemaVersion = 1,
                environment = CliIdentity.DefaultEnvironmentId,
                architecture = RuntimeInformation.ProcessArchitecture.ToString(),
                table
            };
            // SplitMix64 fields are at the root for the Rust verifier.
            object payload = name == "splitmix64" ? table : document;
            BoundedFile.WriteAtomic(Path.Combine(path, name + ".json"),
                JsonSerializer.SerializeToUtf8Bytes(payload, GoldenJson.Indented));
        }
    }

    private static object SplitMixVectors()
    {
        ulong[] seeds = [0, 1, 42, 0x0123456789ABCDEF, 0x8000000000000000, ulong.MaxValue];
        var cases = seeds.Select(static seed =>
        {
            var integerRng = new SplitMix64(seed);
            var unitRng = new SplitMix64(seed);
            var draws = new ulong[DrawCount];
            var unitIntervals = new double[DrawCount];
            for (int i = 0; i < DrawCount; i++)
            {
                draws[i] = integerRng.Next();
                unitIntervals[i] = unitRng.NextUnitInterval();
                Assert.Equal((draws[i] >> 11) * (1.0 / (1UL << 53)), unitIntervals[i]);
                Assert.Equal(SplitMix64.StateAfter(seed, (ulong)i + 1), integerRng.State);
                Assert.Equal(integerRng.State, unitRng.State);
            }

            return new
            {
                seed, draws, unitIntervals, unitIntervalsBits = Array.ConvertAll(unitIntervals, GoldenJson.Bits),
                finalState = integerRng.State
            };
        }).ToArray();
        Assert.Equal(0xE220A8397B1DCDAFUL, cases[0].draws[0]);
        return new
        {
            format = "opengridiron.golden-vector", schemaVersion = 1, environment = CliIdentity.DefaultEnvironmentId,
            branches = new[] { "zero-seed", "max-seed-wrap", "high-bit-seeds", "u64-draw", "unit-interval", "state-after" },
            cases
        };
    }

    private static object LocomotionVectors()
    {
        PlayerPhysicalProperties wr = LocomotionProfiles.WideReceiver;
        PlayerPhysicalProperties strongBrake = new(95, 6.8f, 9.5f, 6.2f, 40, 30, 1.85f, 1.2f);
        var bounds = new Vector2(60, 30);
        var required = Enum.GetValues<LocomotionBranch>();
        var observed = new HashSet<LocomotionBranch>();
        var cases = new List<object>();
        Add("rest", default, default, 0, default, wr);
        Add("from-rest-sprint", default, default, 0, new MoveIntent(1, 0, true), wr);
        Add("from-rest-burst", default, default, 0, new MoveIntent(1, 0, true), wr, burst: true);
        Add("below-input-epsilon", default, new Vector2(0.000003f, 0), 0, new MoveIntent(0.000002f, 0, false), wr);
        Add("short-step", default, default, 0, new MoveIntent(0.005f, 0, false), wr);
        Add("track-heading-wrap", default, new Vector2(-4, 0), Math.PI - 0.005,
            new MoveIntent(-0.99f, -0.04f, true), wr);
        Add("keep-facing-side", default, new Vector2(2, 0), 0, new MoveIntent(0, 1, true, true), wr);
        Add("keep-facing-back", default, default, 0, new MoveIntent(-1, 0, true, true), wr);
        Add("brake", default, new Vector2(6, 0), 0, default, wr);
        Add("brake-to-rest", default, new Vector2(0.1f, 0), 0, default, wr);
        Add("reverse", default, new Vector2(8, 0), 0, new MoveIntent(-1, 0, false), wr);
        Add("reverse-to-rest", default, new Vector2(1.2f, 0), 0, new MoveIntent(-1, 0, false), strongBrake);
        Add("partial-plant", default, new Vector2(6, 0), 0, new MoveIntent(0.97f, 0.25f, false), wr);
        Add("slow-ellipse", default, new Vector2(6.82f, 0), 0, new MoveIntent(1, 0, false), wr);
        Add("fast-ellipse", default, new Vector2(8, 0.5f), 0, new MoveIntent(0.65f, 0, false), wr);
        Add("speed-rescale", default, new Vector2(9.47f, 0.75f), 0, new MoveIntent(1, 0, true), wr);
        Add("clamp-positive-corner", bounds - new Vector2(0.02f), new Vector2(4, 4), Math.PI / 4,
            new MoveIntent(0.707f, 0.707f, false), wr);
        Add("clamp-negative-corner", -bounds + new Vector2(0.02f), new Vector2(-4, -4), -3 * Math.PI / 4,
            new MoveIntent(-0.707f, -0.707f, false), wr);

        for (int i = 0; cases.Count < 200; i++)
        {
            PlayerPhysicalProperties athlete = i % 3 == 0 ? LocomotionProfiles.OffensiveLineman :
                i % 3 == 1 ? LocomotionProfiles.RunningBack : wr;
            float angle = (i % 31 - 15) * 0.2f;
            float cut = (i % 13 - 6) * 0.25f;
            float speed = athlete.MaxSprintSpeedMetersPerSecond * (i % 12 / 12f);
            Vector2 velocity = speed * Direction(angle);
            Vector2 stick = (i % 9 / 10f + 0.2f) * Direction(angle + cut);
            Add(FormattableString.Invariant($"sweep-{i}"), new Vector2(i % 40 - 20, i % 23 - 11), velocity,
                angle, new MoveIntent(stick.X, stick.Y, i % 2 == 0, i % 5 == 0), athlete, burst: i % 7 == 0);
        }

        Assert.Empty(required.Except(observed));
        return new { branches = required, cases };

        void Add(string id, Vector2 position, Vector2 velocity, double heading, MoveIntent intent,
            PlayerPhysicalProperties physical, bool burst = false)
        {
            var previous = new PlayerSnapshot(new EntityId(1), new PlayerId(1), new TeamId(1),
                new Vector3(position, 0), new Vector3(velocity, 0), heading);
            var branches = new List<LocomotionBranch>();
            PlayerSnapshot output = PlayerLocomotion.Advance(previous, intent, physical, Tick, bounds, burst, branches.Add);
            observed.UnionWith(branches);
            cases.Add(new
            {
                id, branches, input = new { previous, intent, physical, dt = Tick, halfExtents = bounds, carrierBurst = burst },
                output
            });
        }
    }

    private static Vector2 Direction(float angle) => new(MathF.Cos(angle), MathF.Sin(angle));

    private static object BallVectors()
    {
        FootballProperties reference = FootballProperties.Reference;
        var bounds = new Vector2(5, 6);
        var branches = new List<string>();
        var steps = new List<object>();
        Step("held", BallPhase.Possessed, new Vector3(0, 0, 1.2f), Vector3.Zero, Vector3.Zero,
            step => step.Ball.Owner is not null && step.SweepStart == step.SweepEnd);
        Step("free-flight-default-spiral", BallPhase.InFlight, new Vector3(0, 0, 2), new Vector3(8, 1, 3), Vector3.Zero,
            step => !step.OutOfBounds && !step.GroundContact && step.Ball.AngularVelocityRadiansPerSecond.Length() > 0);
        Step("free-flight-explicit-spin", BallPhase.Loose, new Vector3(0, 0, 2), new Vector3(8, 1, 3), new Vector3(0, 20, 0),
            step => !step.OutOfBounds && !step.GroundContact && step.Ball.AngularVelocityRadiansPerSecond.Y == 20);
        Step("swept-ground-bounce", BallPhase.InFlight, new Vector3(0, 0, reference.RadiusMeters + 0.04f), new Vector3(2, 1, -8),
            new Vector3(0, 0, 20), step => step.GroundContact && !step.OutOfBounds && step.Ball.VelocityMetersPerSecond.Z > 0 &&
                step.SweepSeconds is > 0 and < Tick);
        Step("immediate-bounce", BallPhase.Loose, new Vector3(0, 0, reference.RadiusMeters), new Vector3(2, 0, -2),
            Vector3.Zero, step => step.GroundContact && step.SweepSeconds == 0 && step.Ball.VelocityMetersPerSecond.Z > 0);
        Step("swept-positive-x-wall", BallPhase.InFlight, new Vector3(4.95f, 0, 2), new Vector3(14, 0, 1), Vector3.Zero,
            step => step.OutOfBounds && !step.GroundContact && MathF.Abs(step.SweepEnd.X - bounds.X) < 0.00001f &&
                step.SweepSeconds is > 0 and < Tick);
        Step("swept-negative-y-wall", BallPhase.InFlight, new Vector3(0, -5.96f, 2), new Vector3(0, -9, 1), Vector3.Zero,
            step => step.OutOfBounds && !step.GroundContact && MathF.Abs(step.SweepEnd.Y + bounds.Y) < 0.00001f);
        Step("already-outside", BallPhase.Loose, new Vector3(5.01f, 0, 2), new Vector3(1, 0, 0), Vector3.Zero,
            step => step.OutOfBounds && step.SweepSeconds == 0 && step.SweepEnd.X == bounds.X);
        Step("rolling", BallPhase.Loose, new Vector3(0, 0, reference.RadiusMeters), new Vector3(2, 1, 0),
            Vector3.UnitY, step => !step.GroundContact && !step.OutOfBounds && step.Ball.PositionMeters.X > 0 &&
                step.Ball.VelocityMetersPerSecond.Length() < MathF.Sqrt(5));
        Step("rolling-wall", BallPhase.Loose, new Vector3(4.98f, 0, reference.RadiusMeters), new Vector3(5, 0, 0),
            Vector3.UnitY, step => step.OutOfBounds && step.SweepSeconds > 0 && step.Ball.VelocityMetersPerSecond == Vector3.Zero);
        Step("settled", BallPhase.Loose, new Vector3(0, 0, reference.RadiusMeters), new Vector3(0.02f, 0, 0),
            Vector3.Zero, step => !step.GroundContact && !step.OutOfBounds && step.Ball.VelocityMetersPerSecond == Vector3.Zero);

        string[] predictionBranches = ["predict-zero-time", "predict-partial-substep", "predict-multiple-substeps", "predict-vacuum"];
        Vector3 origin = new(0, 0, 2);
        Vector3 velocity = new(22, -3, 8);
        var predictions = new[]
        {
            Predict(predictionBranches[0], 0, reference),
            Predict(predictionBranches[1], 0.003f, reference),
            Predict(predictionBranches[2], 1.143f, reference),
            Predict(predictionBranches[3], 0.6f, reference with { QuadraticDrag = 0 })
        };
        Assert.Equal(origin, predictions[0].Output);
        Assert.NotEqual(origin, predictions[1].Output);
        Assert.True(predictions[2].Output.X < origin.X + velocity.X * 1.143f);
        Assert.InRange(MathF.Abs(predictions[3].Output.X - (origin.X + velocity.X * 0.6f)), 0, 0.0001f);
        return new { branches = branches.Concat(predictionBranches), steps, predictions };

        void Step(string branch, BallPhase phase, Vector3 at, Vector3 speed, Vector3 spin, Predicate<BallStep> covered)
        {
            var ball = new BallSnapshot(new FootballId(1), phase,
                phase == BallPhase.Possessed ? new PlayerId(1) : null, at, speed, Quaternion.Identity, spin);
            BallStep result = FootballPhysics.Step(ball, reference, bounds, Tick);
            Assert.True(covered(result), $"Ball step did not exercise '{branch}'.");
            steps.Add(new { branch, input = new { ball, properties = reference, halfExtents = bounds, dt = Tick }, output = result });
            branches.Add(branch);
        }

        BallPrediction Predict(string branch, float time, FootballProperties properties) =>
            new(branch, new PredictionInput(origin, velocity, properties, Tick, time),
                FootballPhysics.PredictPosition(origin, velocity, properties, Tick, time));
    }

    private sealed record PredictionInput(Vector3 Origin, Vector3 Velocity, FootballProperties Properties, float Dt, float Seconds);
    private sealed record BallPrediction(string Branch, PredictionInput Input, Vector3 Output);
}

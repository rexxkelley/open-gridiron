// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.Golden;

/// <summary>
/// P2-7 Tier-1 tables for <c>Quarterback.Plan</c>, <c>Catching.Check/Resolve</c> and <c>Possession</c>. Every case
/// records its math tape (D-069) and RNG draws (D-039) so the Rust port replays it bit-exactly. Branch labels are
/// derived from inputs, outputs and the tape (no simulation instrumentation), and each declared branch must occur.
/// </summary>
public sealed partial class GoldenVectorTests
{
    private static readonly Vector2 PassingBounds = new(60, 26.65f);

    private sealed record Taped<T>(T Result, MathCall[] Math, object[] Draws, ulong FinalState);

    /// <summary>Runs <paramref name="run"/> with the math and draw recorders on, restoring them afterwards.</summary>
    private static Taped<T> Record<T>(ulong seed, Func<Ref<SplitMix64>, T> run)
    {
        List<MathCall>? previousMath = SimMath.Recorder;
        List<RandomDraw>? previousDraws = SplitMix64.Recorder;
        var math = new List<MathCall>();
        var draws = new List<RandomDraw>();
        var random = new Ref<SplitMix64>(new SplitMix64(seed));
        SimMath.Recorder = math;
        SplitMix64.Recorder = draws;
        try
        {
            T result = run(random);
            return new Taped<T>(result, [.. math], [.. draws.Select(static draw => (object)new
            {
                site = draw.Site.ToString(),
                actor = draw.Actor,
                value = draw.Value.ToString("x16", CultureInfo.InvariantCulture)
            })], random.Value.State);
        }
        finally
        {
            SimMath.Recorder = previousMath;
            SplitMix64.Recorder = previousDraws;
        }
    }

    private sealed class Ref<T>(T value) where T : struct
    {
        internal T Value = value;
    }

    private static PlayerSnapshot Player(int id, Vector3 position, Vector3 velocity, double heading) =>
        new(new EntityId(id), new PlayerId(id), new TeamId(id <= 11 ? 1 : 2), position, velocity, heading);

    private static object QuarterbackVectors()
    {
        string[] required =
        [
            "style-touch", "style-bullet", "style-lob", "no-receiver", "receiver-lead", "reachable", "best-approximation",
            "aim-out-of-bounds", "aim-below-ground", "placement-clamped", "moving-quarterback", "off-axis",
            "pitch-tilt", "vertical-release", "pressure", "pressure-clamped", "full-field-scale", "preference-clamped",
            "degenerate-target", "dispersion-drawn"
        ];
        var observed = new HashSet<string>(StringComparer.Ordinal);
        var cases = new List<object>();
        QuarterbackAttributes reference = QuarterbackAttributes.Reference;
        QuarterbackAttributes strong = new(38, 0.95f, 0.9f, 0.9f, 0.95f, 0.85f, 0.9f, 0.3f, 1);
        QuarterbackAttributes weak = new(14, 0.4f, 0.3f, 0.2f, 0.3f, 0.1f, 0.2f, 1, 0.2f);
        QuarterbackAttributes average = new(24, 0.7f, 0.5f, 0.6f, 0.6f, 0.5f, 0.6f, 0.6f, 0.6f);
        QuarterbackAttributes[] skills = [reference, strong, weak, average];

        Add("touch-short", Vector3.Zero, Vector3.Zero, 0, null, new Vector3(9, 1, 1.3f), default, PassStyle.Touch, 0, reference);
        Add("bullet-slant", Vector3.Zero, Vector3.Zero, 0, null, new Vector3(12, -4, 1.4f), default, PassStyle.Bullet, 0.5f, reference);
        Add("lob-fade", Vector3.Zero, Vector3.Zero, 0, null, new Vector3(35, 8, 1.6f), default, PassStyle.Lob, -0.5f, reference);
        Add("receiver-lead", new Vector3(-5, 0, 0), Vector3.Zero, 0,
            Player(2, new Vector3(8, 4, 0), new Vector3(6, 2, 0), 0.3), new Vector3(8, 4, 1.3f), default, PassStyle.Touch, 0, reference);
        Add("receiver-unreachable", Vector3.Zero, Vector3.Zero, 0,
            Player(2, new Vector3(52, -6, 0), new Vector3(7, 1, 0), 0), new Vector3(52, -6, 1.3f), default, PassStyle.Bullet, 0, weak);
        Add("beyond-arm", Vector3.Zero, Vector3.Zero, 0, null, new Vector3(58, 0, 1.2f), default, PassStyle.Lob, 0, weak);
        Add("out-of-bounds-target", Vector3.Zero, Vector3.Zero, 1.4, null, new Vector3(5, 29, 1.2f), default, PassStyle.Touch, 0, reference);
        Add("below-ground-target", Vector3.Zero, Vector3.Zero, 0, null, new Vector3(10, 0, -0.6f), default, PassStyle.Bullet, 0, reference);
        Add("placement-clamped", Vector3.Zero, Vector3.Zero, 0, null, new Vector3(14, 2, 1.3f), new Vector2(5, 4), PassStyle.Touch, 0, reference);
        Add("moving-quarterback", new Vector3(-3, 1, 0), new Vector3(4, 2, 0), 0.4, null, new Vector3(15, 6, 1.3f), default,
            PassStyle.Bullet, 0, average);
        Add("off-axis", Vector3.Zero, Vector3.Zero, Math.PI / 2, null, new Vector3(16, -1, 1.3f), default, PassStyle.Touch, 0, reference);
        Add("facing-away", Vector3.Zero, Vector3.Zero, -Math.PI, null, new Vector3(18, 2, 1.3f), default, PassStyle.Lob, 0, weak);
        Add("pressure", Vector3.Zero, Vector3.Zero, 0, null, new Vector3(11, 3, 1.3f), default, PassStyle.Touch, 0, reference,
            pressure: 0.8f);
        Add("pressure-clamped", Vector3.Zero, Vector3.Zero, 0, null, new Vector3(11, -3, 1.3f), default, PassStyle.Bullet, 0, reference,
            pressure: 1.7f);
        Add("full-field-scale", Vector3.Zero, Vector3.Zero, 0, null, new Vector3(20, 5, 1.3f), default, PassStyle.Touch, 0, reference,
            fullField: 1.4f);
        Add("preference-clamped-high", Vector3.Zero, Vector3.Zero, 0, null, new Vector3(13, 0, 1.3f), default, PassStyle.Bullet, 3, reference);
        Add("preference-clamped-low", Vector3.Zero, Vector3.Zero, 0, null, new Vector3(13, 0, 1.3f), default, PassStyle.Lob, -3, reference);
        Add("degenerate-target", Vector3.Zero, Vector3.Zero, 0.7, null, new Vector3(0, 0, 1.9f), default, PassStyle.Touch, 0, reference);
        Add("vertical-target", Vector3.Zero, Vector3.Zero, -0.4, null, new Vector3(0, 0, 4.5f), default, PassStyle.Touch, 0, reference);
        Add("high-target", Vector3.Zero, Vector3.Zero, 0, null, new Vector3(6, 0, 3.4f), default, PassStyle.Lob, 0, strong);

        for (int i = 0; cases.Count < 150; i++)
        {
            var style = (PassStyle)(i % 3);
            float distance = 4 + i * 7 % 53;
            float angle = (i * 37 % 120 - 60) * 0.02f;
            var position = new Vector3((i % 9 - 4) * 1.5f, (i % 7 - 3) * 2f, 0);
            Vector3 velocity = i % 4 == 0 ? new Vector3((i % 5 - 2) * 1.7f, (i % 3 - 1) * 2.3f, 0) : Vector3.Zero;
            double heading = (i * 53 % 628 - 314) / 100.0;
            var target = position + new Vector3(distance * MathF.Cos(angle), distance * MathF.Sin(angle), 0.3f + i % 11 * 0.28f);
            PlayerSnapshot? receiver = null;
            if (i % 2 == 0)
            {
                float speed = i % 6 * 1.6f;
                float run = angle + (i % 5 - 2) * 0.6f;
                receiver = Player(2, target with { Z = 0 }, new Vector3(speed * MathF.Cos(run), speed * MathF.Sin(run), 0), 0);
            }

            Vector2 placement = i % 13 == 0 ? new Vector2(3.5f, -3.1f) : new Vector2((i % 5 - 2) * 0.6f, (i % 3 - 1) * 0.9f);
            float pressure = i % 10 == 0 ? 1.3f : MathF.Min(i % 6 * 0.2f, 1);
            Add(FormattableString.Invariant($"sweep-{i}"), position, velocity, heading, receiver, target, placement, style,
                (i % 9 - 4) * 0.3f, skills[i % 4], pressure, i % 8 == 0 ? 1.35f : 1f);
        }

        Assert.Empty(required.Except(observed));
        return new { branches = required, halfExtents = PassingBounds, dt = Tick, cases };

        void Add(string id, Vector3 position, Vector3 velocity, double heading, PlayerSnapshot? receiver, Vector3 target,
            Vector2 placement, PassStyle style, float preference, QuarterbackAttributes skill, float pressure = 0,
            float fullField = 1)
        {
            PlayerSnapshot quarterback = Player(1, position, velocity, heading);
            Vector3 origin = position + new Vector3(0, 0, 1.9f);
            ulong seed = 0x9E3779B97F4A7C15UL * (ulong)(cases.Count + 1);
            Taped<ThrowPlan> taped = Record(seed, random => Quarterback.Plan(quarterback, origin, receiver, target, placement,
                style, preference, skill, FootballProperties.Reference, PassingBounds, Tick, ref random.Value, pressure, fullField));
            ThrowPlan plan = taped.Result;
            var branches = new List<string> { "style-" + style.ToString().ToLowerInvariant() };
            branches.Add(receiver is null ? "no-receiver" : "receiver-lead");
            branches.Add(plan.Reachable ? "reachable" : "best-approximation");
            if (MathF.Abs(plan.Aim.X) > PassingBounds.X + 0.001f || MathF.Abs(plan.Aim.Y) > PassingBounds.Y + 0.001f)
            {
                branches.Add("aim-out-of-bounds");
            }

            if (plan.Aim.Z < 0)
            {
                branches.Add("aim-below-ground");
            }

            if (placement.Length() > 4)
            {
                branches.Add("placement-clamped");
            }

            if (velocity != Vector3.Zero)
            {
                branches.Add("moving-quarterback");
            }

            var facing = new Vector2(MathF.Cos((float)heading), MathF.Sin((float)heading));
            var toTarget = new Vector2(target.X - origin.X, target.Y - origin.Y);
            if (toTarget.LengthSquared() > 1 && Vector2.Dot(facing, Vector2.Normalize(toTarget)) < 0.7f)
            {
                branches.Add("off-axis");
            }

            // Disperse ends the tape: cos(yaw), sin(yaw) and, unless the release is vertical, tan(pitch).
            branches.Add(taped.Math[^1].Function == MathFn.Tan ? "pitch-tilt" : "vertical-release");
            if (taped.Draws.Length == 9)
            {
                branches.Add("dispersion-drawn");
            }

            if (pressure > 0)
            {
                branches.Add(pressure > 1 ? "pressure-clamped" : "pressure");
            }

            if (fullField != 1)
            {
                branches.Add("full-field-scale");
            }

            if (MathF.Abs(preference) > 1)
            {
                branches.Add("preference-clamped");
            }

            if (Vector3.Distance(origin, target) <= 0.01f)
            {
                branches.Add("degenerate-target");
            }

            observed.UnionWith(branches);
            cases.Add(new
            {
                id, branches,
                input = new
                {
                    quarterback, origin, receiver, target, placement, style, velocityPreference = preference, skill,
                    pressureFactor = pressure, fullFieldDispersionScale = fullField, seed
                },
                output = plan, draws = taped.Draws, finalState = taped.FinalState, math = taped.Math
            });
        }
    }

    private static object CatchingVectors()
    {
        string[] required =
        [
            "reason-none", "reason-outside-reach", "reason-below-reach", "reason-above-reach", "reason-too-fast",
            "reason-poor-alignment", "reason-no-opportunity", "kind-standing", "kind-running", "kind-over-shoulder",
            "kind-high", "kind-low", "height-band-clamp", "zero-planar-travel", "skill-fallback", "body-radius",
            "resolve-success", "resolve-failure", "resolve-skipped", "resolve-quality-fallback", "resolve-zero-hands"
        ];
        var observed = new HashSet<string>(StringComparer.Ordinal);
        var cases = new List<object>();
        CatchAttributes reference = CatchAttributes.Reference;
        var still = Vector3.Zero;
        var running = new Vector3(0, 5, 0);

        // Receiver at the origin facing +X unless stated; the ball crosses in front of the chest.
        Add("standing", B(0.6f, 0.1f, 1.2f), new Vector3(-16, 0, -1), still, still, 0, reference);
        Add("running", B(0.5f, 0.2f, 1.1f), new Vector3(-14, 2, -1), running, running, 0, reference);
        Add("over-shoulder", B(0.1f, 0.05f, 1.9f), new Vector3(2, 14, -3), running, running, 0, reference);
        Add("high", B(0.55f, 0, 2.2f), new Vector3(-12, 0, 0), still, still, 0, reference);
        Add("low", B(0.5f, 0, 0.35f), new Vector3(-12, 0, -0.5f), still, still, 0, reference);
        Add("below-reach", Flat(0.4f, 0, 0.1f), new Vector3(-12, 0, 0), still, still, 0, reference);
        Add("above-reach", Flat(0.4f, 0, 3.2f), new Vector3(-12, 0, 0), still, still, 0, reference);
        Add("outside-reach", Flat(0.4f, 1.6f, 1.2f), new Vector3(-12, 0, 0), still, still, 0, reference);
        Add("poor-alignment", Flat(-0.7f, 0, 1.2f), new Vector3(0, 12, 0), still, still, 0, reference);
        Add("too-fast", B(0.6f, 0, 1.2f), new Vector3(-40, 0, 0), still, still, 0, reference);
        Add("height-band-entry", (new Vector3(0.3f, 0, 3.4f), new Vector3(0.1f, 0, 2.0f)), new Vector3(-12, 0, -84), still, still, 0,
            reference);
        Add("zero-planar-travel", (new Vector3(0.3f, 0.1f, 1.4f), new Vector3(0.3f, 0.1f, 1.2f)), new Vector3(0, 0, -12), still, still, 0,
            reference);
        Add("skill-fallback", B(0.6f, 0.1f, 1.2f), new Vector3(-16, 0, -1), still, still, 0,
            new CatchAttributes(float.NaN, float.PositiveInfinity, float.NaN));
        Add("zero-hands", B(0.6f, 0.1f, 1.2f), new Vector3(-16, 0, -1), still, still, 0, reference with { Hands = 0 });
        Add("unbounded-ball", (new Vector3(20_000, 0, 1), new Vector3(0.5f, 0, 1.2f)), new Vector3(-12, 0, 0), still, still, 0, reference);
        Add("non-finite-velocity", B(0.6f, 0.1f, 1.2f), new Vector3(float.NaN, 0, 0), still, still, 0, reference);
        Add("turning-receiver", B(0.6f, -0.3f, 1.3f), new Vector3(-15, 3, 0), running, running, -3.0, reference, previousHeading: 3.0);

        for (int i = 0; cases.Count < 200; i++)
        {
            float speed = i % 5 * 2f;
            float runAngle = i * 0.9f;
            var receiverVelocity = new Vector3(speed * MathF.Cos(runAngle), speed * MathF.Sin(runAngle), 0);
            var start = new Vector3((i % 13 - 6) * 2f, (i % 7 - 3) * 3f, 0);
            double previousHeading = (i * 37 % 628 - 314) / 100.0;
            double heading = FieldCoordinates.NormalizeHeadingRadians(previousHeading + (i % 5 - 2) * 0.05);
            float lateral = i % 9 * 0.15f;
            float side = i * 0.7f;
            var middle = start + receiverVelocity * (Tick * 0.5f) +
                new Vector3(lateral * MathF.Cos(side), lateral * MathF.Sin(side), 0.05f + i % 12 * 0.25f);
            float ballSpeed = 8 + i % 8 * 3.5f;
            float course = i * 1.3f;
            var ballVelocity = new Vector3(ballSpeed * MathF.Cos(course), ballSpeed * MathF.Sin(course), (i % 5 - 2) * 2f);
            var skill = new CatchAttributes(i % 11 == 0 ? 1 : i % 4 * 0.3f, 0.6f + i % 4 * 0.15f, i % 5 * 0.25f);
            Add(FormattableString.Invariant($"sweep-{i}"),
                (middle - ballVelocity * (Tick * 0.5f), middle + ballVelocity * (Tick * 0.5f)), ballVelocity,
                receiverVelocity, receiverVelocity, heading, skill, start, previousHeading, 1.7f + i % 4 * 0.12f);
        }

        // Resolve on its own: non-finite and out-of-range opportunity qualities and skills.
        var resolves = new List<object>();
        Resolve("quality-nan", new CatchOpportunity(true, 0.5f, float.NaN, CatchKind.Standing, CatchReason.None, 0.2f), reference);
        Resolve("quality-high", new CatchOpportunity(true, 0.5f, 7, CatchKind.Running, CatchReason.None, 0.2f), reference);
        Resolve("quality-negative", new CatchOpportunity(true, 0.5f, -2, CatchKind.Low, CatchReason.None, 0.2f), reference);
        Resolve("hands-nan", new CatchOpportunity(true, 0.5f, 0.8f, CatchKind.High, CatchReason.None, 0.2f),
            new CatchAttributes(float.NaN, 0.9f, float.PositiveInfinity));
        Resolve("certain-hands", new CatchOpportunity(true, 0.1f, 1, CatchKind.Standing, CatchReason.None, 0.1f),
            new CatchAttributes(1, 0.9f, 1));
        Resolve("ineligible", new CatchOpportunity(false, 0, 0.9f, CatchKind.None, CatchReason.TooFast, 0.4f), reference);

        Assert.Empty(required.Except(observed));
        return new { branches = required, cases, resolves };

        static (Vector3 From, Vector3 To) B(float x, float y, float z) =>
            (new Vector3(x + 0.13f, y, z + 0.01f), new Vector3(x - 0.13f, y, z - 0.01f));

        static (Vector3 From, Vector3 To) Flat(float x, float y, float z) =>
            (new Vector3(x + 0.1f, y + 0.1f, z), new Vector3(x - 0.1f, y - 0.1f, z));

        void Add(string id, (Vector3 From, Vector3 To) path, Vector3 ballVelocity, Vector3 previousVelocity, Vector3 velocity,
            double heading, CatchAttributes skill, Vector3? start = null, double? previousHeading = null, float height = 1.85f)
        {
            Vector3 origin = start ?? Vector3.Zero;
            PlayerSnapshot previous = Player(2, origin, previousVelocity, previousHeading ?? heading);
            PlayerSnapshot current = Player(2, origin + velocity * Tick, velocity, heading);
            var physical = new PlayerPhysicalProperties(88, 8.4f, 9.6f, 6.4f, 7, 6, height);
            ulong seed = 0xD1B54A32D192ED03UL * (ulong)(cases.Count + 1);
            Taped<(CatchOpportunity Opportunity, bool Caught)> taped = Record(seed, random =>
            {
                CatchOpportunity opportunity = Catching.Check(path.From, path.To, ballVelocity, previous, current, physical, skill);
                return (opportunity, Catching.Resolve(opportunity, skill, ref random.Value, current.PlayerId.Value));
            });
            CatchOpportunity output = taped.Result.Opportunity;
            var branches = new List<string>
            {
                "reason-" + Kebab(output.Reason.ToString()),
                !output.Eligible ? "resolve-skipped" : taped.Result.Caught ? "resolve-success" : "resolve-failure"
            };
            if (output.Kind != CatchKind.None)
            {
                branches.Add("kind-" + Kebab(output.Kind.ToString()));
            }

            Vector3 relativeTravel = path.To - current.PositionMeters - (path.From - previous.PositionMeters);
            if (output.Reason != CatchReason.NoOpportunity)
            {
                if (MathF.Abs(relativeTravel.Z) > 0.0001f)
                {
                    branches.Add("height-band-clamp");
                }

                if (new Vector2(relativeTravel.X, relativeTravel.Y).LengthSquared() <= 1e-12f)
                {
                    branches.Add("zero-planar-travel");
                }

                Vector3 ball = Vector3.Lerp(path.From, path.To, output.Fraction);
                Vector3 receiver = Vector3.Lerp(previous.PositionMeters, current.PositionMeters, output.Fraction);
                if (new Vector2(ball.X - receiver.X, ball.Y - receiver.Y).Length() <= 0.35f)
                {
                    branches.Add("body-radius");
                }
            }

            if (!float.IsFinite(skill.ReachMeters) || !float.IsFinite(skill.Tracking))
            {
                branches.Add("skill-fallback");
            }

            if (output.Eligible && skill.Hands == 0)
            {
                branches.Add("resolve-zero-hands");
            }

            observed.UnionWith(branches);
            cases.Add(new
            {
                id, branches,
                input = new { from = path.From, to = path.To, ballVelocity, previous, current, physical, skill, seed },
                output, caught = taped.Result.Caught, draws = taped.Draws, finalState = taped.FinalState, math = taped.Math
            });
        }

        void Resolve(string id, CatchOpportunity opportunity, CatchAttributes skill)
        {
            ulong seed = 0xA0761D6478BD642FUL * (ulong)(resolves.Count + 1);
            Taped<bool> taped = Record(seed, random => Catching.Resolve(opportunity, skill, ref random.Value, 7));
            if (!float.IsFinite(opportunity.Quality))
            {
                observed.Add("resolve-quality-fallback");
            }

            resolves.Add(new
            {
                id, input = new { opportunity, skill, seed, actor = 7 },
                caught = taped.Result, draws = taped.Draws, finalState = taped.FinalState, math = taped.Math
            });
        }
    }

    private static string Kebab(string name) =>
        string.Concat(name.Select((c, i) => char.IsUpper(c) && i > 0 ? "-" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

    private static object PossessionVectors()
    {
        string[] required =
        [
            "hand", "ready", "attach-possessed", "attach-preparing", "attach-normalized-heading", "attach-invalid-phase",
            "invalid-height", "begin-snap", "begin-snap-zero-distance", "begin-snap-too-fast", "begin-snap-not-ready",
            "step-snap-transfer", "step-snap-reception", "step-snap-miss", "release", "release-forward-axis",
            "release-backward-axis", "release-invalid-speed", "release-not-owner", "snap-ticks"
        ];
        var observed = new HashSet<string>(StringComparer.Ordinal);
        var cases = new List<object>();
        FootballProperties properties = FootballProperties.Reference;
        double[] headings = [0, -Math.PI, Math.PI / 2, -Math.PI / 2, 2.5, -2.9, 0.123456789, Math.PI - 1e-9];
        float[] heights = [1.85f, 1.0f, 2.5f, 1.93f];

        for (int i = 0; i < headings.Length; i++)
        {
            PlayerSnapshot player = Player(1, new Vector3(i * 1.7f - 3, 2 - i * 0.9f, 0), Vector3.Zero, headings[i]);
            Run("hand", "hand", new { player, heightMeters = heights[i % 4] }, () => Possession.Hand(player, heights[i % 4]));
        }

        PlayerSnapshot center = Player(5, new Vector3(-0.2f, 3.1f, 0), Vector3.Zero, 0);
        BallSnapshot ready = Possession.Ready(center, properties);
        Run("ready", "ready", new { player = center, properties }, () => Possession.Ready(center, properties));
        PlayerSnapshot shifted = Player(5, new Vector3(12.5f, -7.25f, 0.4f), Vector3.Zero, 1);
        Run("ready", "ready", new { player = shifted, properties }, () => Possession.Ready(shifted, properties));

        PlayerSnapshot quarterback = Player(1, new Vector3(-4.6f, 3.1f, 0), new Vector3(0.5f, -0.2f, 0), 0.05);
        PlayerSnapshot under = Player(1, new Vector3(-1.1f, 3.1f, 0), Vector3.Zero, 0);
        BallSnapshot held = Possession.Attach(ready, quarterback, 1.9f, BallPhase.Possessed);
        foreach ((string branch, PlayerSnapshot owner, BallPhase phase) in new[]
        {
            ("attach-possessed", quarterback, BallPhase.Possessed),
            ("attach-preparing", Player(1, new Vector3(2, -1, 0), new Vector3(3, 1, 0), 2.2), BallPhase.Preparing),
            ("attach-normalized-heading", Player(1, Vector3.Zero, Vector3.Zero, -Math.PI), BallPhase.Possessed),
            ("attach-normalized-heading", Player(1, Vector3.Zero, Vector3.Zero, -2.8), BallPhase.Preparing),
            ("attach-invalid-phase", quarterback, BallPhase.InFlight)
        })
        {
            Run(branch, "attach", new { ball = ready, player = owner, heightMeters = 1.9f, phase },
                () => Possession.Attach(ready, owner, 1.9f, phase));
        }

        Run("invalid-height", "hand", new { player = quarterback, heightMeters = 2.6f }, () => Possession.Hand(quarterback, 2.6f));

        BallSnapshot zeroDistance = ready with { PositionMeters = Possession.Hand(under, 1.9f) };
        foreach ((string branch, BallSnapshot ball, PlayerSnapshot receiver, float duration) in new[]
        {
            ("begin-snap", ready, quarterback, Possession.ShotgunSnapSeconds),
            ("begin-snap", ready, under, Possession.UnderCenterSnapSeconds),
            ("begin-snap", ready, Player(1, new Vector3(-6, 2.5f, 0), Vector3.Zero, -0.3), 0.9f),
            ("begin-snap-zero-distance", zeroDistance, under, 0.3f),
            ("begin-snap-too-fast", ready, quarterback, 0.05f),
            ("begin-snap-not-ready", held, quarterback, 0.65f)
        })
        {
            Run(branch, "beginSnap", new { ball, player = receiver, heightMeters = 1.9f, durationSeconds = duration },
                () => Possession.BeginSnap(ball, receiver, 1.9f, duration));
        }

        BallSnapshot snapping = Possession.BeginSnap(ready, quarterback, 1.9f, Possession.ShotgunSnapSeconds);
        for (int tick = 0; tick < 3; tick++)
        {
            snapping = Possession.StepSnap(snapping, quarterback, 1.9f, false, Tick);
        }

        PlayerSnapshot drifted = Player(1, new Vector3(-4.0f, 3.9f, 0), Vector3.Zero, 0.6);
        foreach ((string branch, PlayerSnapshot receiver, bool reception) in new[]
        {
            ("step-snap-transfer", quarterback, false),
            ("step-snap-reception", quarterback, true),
            ("step-snap-miss", drifted, true)
        })
        {
            BallSnapshot late = snapping;
            if (reception)
            {
                for (int tick = 3; tick < Possession.SnapTicks(SnapStyle.Shotgun, 60) - 1; tick++)
                {
                    late = Possession.StepSnap(late, quarterback, 1.9f, false, Tick);
                }
            }

            Run(branch, "stepSnap", new { ball = late, player = receiver, heightMeters = 1.9f, receptionTick = reception, dt = Tick },
                () => Possession.StepSnap(late, receiver, 1.9f, reception, Tick));
        }

        Vector3 spin = new(0, 0, 49);
        foreach ((string branch, PlayerSnapshot owner, Vector3 velocity) in new[]
        {
            ("release", quarterback, new Vector3(18, 4, 6)),
            ("release", Player(1, new Vector3(3, -2, 0), new Vector3(2, 0, 0), -1.1), new Vector3(-9, -14, 11)),
            ("release", quarterback, new Vector3(0, 0, 9)),
            ("release-forward-axis", quarterback, new Vector3(20, 0, 0)),
            ("release-backward-axis", quarterback, new Vector3(-20, 0, 0)),
            ("release-invalid-speed", quarterback, new Vector3(46, 0, 0)),
            ("release-invalid-speed", quarterback, Vector3.Zero),
            ("release-not-owner", Player(2, Vector3.Zero, Vector3.Zero, 0), new Vector3(10, 0, 3))
        })
        {
            Run(branch, "release",
                new { ball = held, player = owner, heightMeters = 1.9f, velocity, angularVelocity = spin },
                () => Possession.Release(held, owner, 1.9f, velocity, spin));
        }

        foreach (SnapStyle style in Enum.GetValues<SnapStyle>())
        {
            foreach (int rate in new[] { 1, 7, 30, 50, 60, 120, 240, 1000, 0 })
            {
                Run("snap-ticks", "snapTicks", new { style, tickRateHz = rate }, () => Possession.SnapTicks(style, rate));
            }
        }

        Assert.Empty(required.Except(observed));
        return new { branches = required, cases };

        void Run<T>(string branch, string operation, object input, Func<T> run)
        {
            Taped<object?> taped = Record(0, _ =>
            {
                try
                {
                    return (object?)run();
                }
                catch (ArgumentException exception)
                {
                    return exception.GetType().Name;
                }
            });
            observed.Add(branch);
            bool failed = taped.Result is string;
            cases.Add(new
            {
                branch, operation, input,
                output = failed ? null : taped.Result,
                error = failed ? taped.Result : null,
                math = taped.Math
            });
        }
    }
}

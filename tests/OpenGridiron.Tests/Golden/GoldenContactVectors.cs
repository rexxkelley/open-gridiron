// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.Golden;

/// <summary>
/// P2-11 Tier-1 tables for <c>ContactGeometry.Detect</c>, the passive <c>ContactSolver</c>,
/// <c>ContestedCatching.Collect/Resolve</c> and <c>Fumbles.EvaluateThrowHit/Recovery</c>. Every case records its math tape
/// (D-069) and RNG draws so the Rust port replays it bit-exactly. Branch labels come from inputs, outputs, draws and
/// test-side mirrors of the branch structure; the geometry and solver mirrors are asserted against the simulation's own
/// results case by case, so a label can never describe a path the simulation did not take. No simulation code is
/// instrumented.
/// </summary>
public sealed partial class GoldenVectorTests
{
    private static readonly Vector2 ContactBounds = new(60, 26.65f);

    private static readonly ContactAttributes[] ContactProfileSet =
    [
        ContactProfiles.WideReceiver, ContactProfiles.RunningBack, ContactProfiles.Quarterback, ContactProfiles.Linebacker,
        ContactProfiles.OffensiveLineman, ContactProfiles.DefensiveLineman, ContactProfiles.EdgeRusher, ContactProfiles.Cornerback,
        ContactProfiles.Safety, ContactProfiles.TightEnd
    ];

    private static ContactBody Body(int slot, float x, float y, float vx = 0, float vy = 0, ContactAttributes? attributes = null,
        double heading = 0, float mass = 100, float traction = 1, float height = 1.85f,
        ContactStatus status = ContactStatus.Open, float balance = 1, float? radius = null)
    {
        ContactAttributes a = attributes ?? ContactProfiles.Linebacker;
        return new ContactBody(slot, new PlayerId(slot + 1), new Vector3(x, y, 0), new Vector3(vx, vy, 0), heading, mass,
            radius ?? a.CollisionRadiusMeters, traction, height, a, status, balance);
    }

    /// <summary>Runs <paramref name="run"/> under the recorders, mapping an argument rejection to its exception name.</summary>
    private static Taped<object?> Guarded(ulong seed, Func<Ref<SplitMix64>, object?> run) => Record(seed, random =>
    {
        try
        {
            return run(random);
        }
        catch (ArgumentException exception)
        {
            return (object?)exception.GetType().Name;
        }
    });

    // ---------------------------------------------------------------------------------------------------------------
    // ContactGeometry.Detect

    private static object ContactGeometryVectors()
    {
        string[] required =
        [
            "start-overlap", "slop-band-closing", "slop-band-resting", "separating", "stationary-apart", "graze-shallow",
            "reach-past-tick", "sweep-hit", "clamped-to-bounds", "coincident-centers", "overlap-clamped", "closing-zero",
            "canonical-reorder", "fraction-tie", "mixed-radii", "slot-swap", "no-contact", "empty", "full-pile-231",
            "rejected-duplicate-slot", "rejected-body", "rejected-half-extents"
        ];
        var observed = new HashSet<string>(StringComparer.Ordinal);
        var cases = new List<object>();
        ContactAttributes lb = ContactProfiles.Linebacker;
        ContactAttributes wr = ContactProfiles.WideReceiver;
        ContactAttributes ol = ContactProfiles.OffensiveLineman;

        // Linebacker pairs: radius sum 0.8 m, slop depth 0.797 m.
        Add("start-overlap", [Body(0, 0, 0), Body(1, 0.5f, 0)]);
        Add("slop-band-closing", [Body(0, 0, 0, 0.3f), Body(1, 0.794f, 0)]);
        Add("slop-band-resting", [Body(0, 0, 0), Body(1, 0.799f, 0)]);
        Add("separating", [Body(0, 0, 0, -2), Body(1, 1, 0)]);
        Add("stationary-apart", [Body(0, 0, 0), Body(1, 1.5f, 0)]);
        Add("graze-shallow", [Body(0, 0, 0.25f, 0, 30), Body(1, 0.798f, 0)]);
        Add("reach-past-tick", [Body(0, 0, 0, 3), Body(1, 0.9f, 0)]);
        Add("sweep-hit", [Body(0, 0, 0, 12), Body(1, 0.7f, 0)]);
        Add("sweep-hit-diagonal", [Body(0, -0.2f, 0.1f, 9, -4), Body(1, 0.5f, -0.3f, -3, 2)]);
        Add("clamped-to-bounds", [Body(0, 61, 3), Body(1, 61.5f, 3)]);
        Add("clamped-corner", [Body(0, -60.2f, -26.9f, -1, -1), Body(1, -59.5f, -26.2f, 2, 0)]);
        Add("closing-zero", [Body(0, 0, 0, -1), Body(1, 0.5f, 0)]);
        Add("overlap-clamped", [Body(0, 0.7f, 0, 60), Body(1, -0.7f, 0, -60)]);
        Add("mixed-radii", [Body(0, 0, 0, 7, 0, ol), Body(1, 0.9f, 0.05f, -2, 0, wr)]);
        Add("slot-swap", [Body(5, 0.6f, 0, -4), Body(2, 0, 0, 1)]);
        Add("empty", []);
        Add("single-body", [Body(0, 0, 0)]);
        Add("no-contact", [Body(0, 0, 0, 1), Body(1, 3, 0, -1), Body(2, 0, 3)]);

        // Coincident centers fall back to one of eight compass normals keyed by the slot pair.
        int[][] coincident = [[0, 8], [0, 3], [0, 6], [0, 1], [0, 4], [0, 7], [0, 2], [0, 5]];
        foreach (int[] pair in coincident)
        {
            Add(FormattableString.Invariant($"coincident-{pair[0]}-{pair[1]}"),
                [Body(pair[0], 2, -1), Body(pair[1], 2, -1, 0, 0, wr)]);
        }

        // Canonical order: a late sweep hit enumerated before an earlier overlap, plus fraction ties.
        Add("canonical-reorder", [Body(0, 0, 0, 12), Body(1, 0.7f, 0), Body(2, 5, 5), Body(3, 5.4f, 5)]);
        Add("fraction-tie", [Body(0, 0, 0), Body(1, 0.4f, 0), Body(2, 4, 0), Body(3, 4.4f, 0), Body(4, 8, 0, 6), Body(5, 8.75f, 0)]);
        Add("three-way", [Body(0, 0, 0, 5), Body(1, 0.75f, 0.1f, -5), Body(2, 0.3f, 0.7f, 0, -5)]);

        // Worst-case buffer: 22 mutually overlapping bodies, all 231 pairs (D-018).
        Add("full-pile-231", [.. Enumerable.Range(0, 22).Select(static i =>
            Body(i, 0.01f * MathF.Cos(i * 0.9f) * (1 + i % 3), 0.01f * MathF.Sin(i * 0.9f) * (1 + i % 3),
                (i % 5 - 2) * 0.5f, (i % 3 - 1) * 0.7f, ContactProfileSet[i % ContactProfileSet.Length]))]);
        Add("full-pile-reversed", [.. Enumerable.Range(0, 22).Reverse().Select(static i =>
            Body(i, 0.02f * (i % 4), 0.015f * (i % 5), 0, 0, ContactProfileSet[(i * 3) % ContactProfileSet.Length]))]);

        // Rejections (C# argument exceptions; Rust must return Err).
        Add("rejected-duplicate-slot", [Body(1, 0, 0), Body(1, 3, 0)]);
        Add("rejected-body-radius", [Body(0, 0, 0, radius: 0.1f), Body(1, 3, 0)]);
        Add("rejected-body-heading", [Body(0, 0, 0, heading: Math.PI), Body(1, 3, 0)]);
        Add("rejected-body-balance", [Body(0, 0, 0, balance: 1.5f), Body(1, 3, 0)]);
        Add("rejected-body-speed", [Body(0, 0, 0, 1200), Body(1, 3, 0)]);
        Add("rejected-half-extents", [Body(0, 0, 0), Body(1, 3, 0)], new Vector2(0, 10));
        Add("rejected-half-extents-large", [Body(0, 0, 0), Body(1, 3, 0)], new Vector2(2000, 10));

        // Two-body sweep around every threshold: start depth, slop band, graze and reach, at mixed radii and speeds.
        float[] gaps = [-0.35f, -0.004f, -0.0025f, -0.0008f, 0.0006f, 0.002f, 0.01f, 0.05f, 0.2f, 0.6f];
        for (int i = 0; cases.Count < 175; i++)
        {
            ContactAttributes a = ContactProfileSet[i % ContactProfileSet.Length];
            ContactAttributes b = ContactProfileSet[(i * 7 + 3) % ContactProfileSet.Length];
            float sum = a.CollisionRadiusMeters + b.CollisionRadiusMeters;
            float angle = i * 0.61f;
            var axis = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            float gap = gaps[i % gaps.Length];
            var first = new Vector2((i % 11 - 5) * 3.1f, (i % 7 - 3) * 2.3f);
            Vector2 second = first + axis * (sum + gap);
            float closing = i % 9 * 1.5f - 3;
            float tangent = (i % 5 - 2) * 2.1f;
            var tangentAxis = new Vector2(-axis.Y, axis.X);
            Vector2 firstVelocity = axis * closing + tangentAxis * tangent;
            Vector2 secondVelocity = i % 3 == 0 ? -axis * (i % 4) : tangentAxis * (i % 6 - 3);
            ContactBody[] bodies =
            [
                Body(i % 2 == 0 ? 0 : 4, first.X, first.Y, firstVelocity.X, firstVelocity.Y, a, mass: 80 + i % 7 * 9),
                Body(i % 2 == 0 ? 1 : 3, second.X, second.Y, secondVelocity.X, secondVelocity.Y, b, mass: 85 + i % 5 * 11)
            ];
            Add(FormattableString.Invariant($"pair-{i}"), bodies);
        }

        // Crowds of 3-12 bodies with mixed radii and velocities.
        for (int i = 0; cases.Count < 205; i++)
        {
            int count = 3 + i % 10;
            int seedIndex = i;
            Add(FormattableString.Invariant($"crowd-{i}"), [.. Enumerable.Range(0, count).Select(k =>
            {
                float angle = (k * 2.4f) + seedIndex;
                float distance = 0.25f + (k * 7 + seedIndex) % 9 * 0.12f;
                ContactAttributes attributes = ContactProfileSet[(k + seedIndex) % ContactProfileSet.Length];
                return Body((k * 7 + seedIndex) % 23,
                    distance * MathF.Cos(angle), distance * MathF.Sin(angle),
                    ((k + seedIndex) % 7 - 3) * 1.4f, ((k * 3 + seedIndex) % 5 - 2) * 1.9f, attributes,
                    mass: 75 + (k * 13 + seedIndex) % 60);
            })]);
        }

        Assert.Empty(required.Except(observed));
        return new { kind = "contact-geometry", branches = required, cases };

        void Add(string id, ContactBody[] bodies, Vector2? halfExtents = null)
        {
            Vector2 half = halfExtents ?? ContactBounds;
            int pairs = bodies.Length * (bodies.Length - 1) / 2;
            var buffer = new ContactManifold[Math.Max(pairs, 1)];
            Taped<object?> taped = Guarded(0, _ => buffer[..ContactGeometry.Detect(bodies, buffer, half)]);
            var branches = new List<string>();
            ContactManifold[]? output = taped.Result as ContactManifold[];
            if (output is null)
            {
                branches.Add(id.StartsWith("rejected-body", StringComparison.Ordinal) ? "rejected-body" : id);
            }
            else
            {
                if (bodies.Length < 2)
                {
                    branches.Add("empty");
                }
                else if (output.Length == 0)
                {
                    branches.Add("no-contact");
                }

                if (output.Length == 231)
                {
                    branches.Add("full-pile-231");
                }

                ClassifyDetect(bodies, half, output, branches);
            }

            observed.UnionWith(branches);
            cases.Add(new
            {
                id, branches = branches.Distinct().ToArray(),
                input = new { bodies, halfExtents = half },
                output, error = output is null ? taped.Result : null, math = taped.Math
            });
        }
    }

    /// <summary>Labels a successful <c>Detect</c> and asserts the mirrored first-touch structure matches its output.</summary>
    private static void ClassifyDetect(ContactBody[] bodies, Vector2 half, ContactManifold[] output, List<string> branches)
    {
        if (bodies.Any(body => MathF.Abs(body.PositionMeters.X) > half.X || MathF.Abs(body.PositionMeters.Y) > half.Y))
        {
            branches.Add("clamped-to-bounds");
        }

        for (int i = 0; i < bodies.Length - 1; i++)
        {
            for (int j = i + 1; j < bodies.Length; j++)
            {
                ContactBody first = bodies[i];
                ContactBody second = bodies[j];
                if (first.Slot > second.Slot)
                {
                    branches.Add("slot-swap");
                    (first, second) = (second, first);
                }

                Vector2 firstVelocity = ContactValidation.Planar(first.VelocityMetersPerSecond);
                Vector2 secondVelocity = ContactValidation.Planar(second.VelocityMetersPerSecond);
                Vector2 firstEnd = ContactValidation.ClampPlanar(ContactValidation.Planar(first.PositionMeters), half);
                Vector2 secondEnd = ContactValidation.ClampPlanar(ContactValidation.Planar(second.PositionMeters), half);
                Vector2 startDelta = ContactValidation.ClampPlanar(firstEnd - firstVelocity * ContactGeometry.TickSeconds, half) -
                    ContactValidation.ClampPlanar(secondEnd - secondVelocity * ContactGeometry.TickSeconds, half);
                Vector2 endDelta = firstEnd - secondEnd;
                float radius = first.CollisionRadiusMeters + second.CollisionRadiusMeters;
                string branch = SweepBranch(startDelta, endDelta, radius);
                branches.Add(branch);
                ContactManifold[] hit = output.Where(m => m.FirstSlot == first.Slot && m.SecondSlot == second.Slot).ToArray();
                bool contact = branch is "start-overlap" or "slop-band-closing" or "sweep-hit";
                Assert.Equal(contact ? 1 : 0, hit.Length);
                if (!contact)
                {
                    continue;
                }

                ContactManifold manifold = hit[0];
                Assert.Equal(branch != "sweep-hit", manifold.Fraction == 0);
                if (first.CollisionRadiusMeters != second.CollisionRadiusMeters)
                {
                    branches.Add("mixed-radii");
                }

                if (Vector2.Lerp(startDelta, endDelta, manifold.Fraction).LengthSquared() <= 1e-7f * 1e-7f)
                {
                    branches.Add("coincident-centers");
                }

                if (manifold.OverlapMeters == 2f * radius)
                {
                    branches.Add("overlap-clamped");
                }

                if (manifold.ClosingSpeedMetersPerSecond == 0)
                {
                    branches.Add("closing-zero");
                }
            }
        }

        for (int k = 1; k < output.Length; k++)
        {
            if (output[k].Fraction == output[k - 1].Fraction)
            {
                branches.Add("fraction-tie");
            }

            if ((output[k].FirstSlot, output[k].SecondSlot).CompareTo((output[k - 1].FirstSlot, output[k - 1].SecondSlot)) < 0)
            {
                branches.Add("canonical-reorder");
            }
        }
    }

    /// <summary>The branch structure of <c>ContactGeometry.FirstTouchFraction</c>, with its exact expressions.</summary>
    private static string SweepBranch(Vector2 startDelta, Vector2 endDelta, float radius)
    {
        float startDistanceSquared = startDelta.LengthSquared();
        float constant = startDistanceSquared - radius * radius;
        float overlapRadius = radius - ContactGeometry.ContactSlopMeters;
        float overlapConstant = startDistanceSquared - overlapRadius * overlapRadius;
        Vector2 travel = endDelta - startDelta;
        double quadratic = (double)travel.X * travel.X + (double)travel.Y * travel.Y;
        double linear = 2.0 * ((double)startDelta.X * travel.X + (double)startDelta.Y * travel.Y);
        bool moving = quadratic > 1e-18;
        bool approaching = moving && linear < 0;
        if (overlapConstant < 0)
        {
            return "start-overlap";
        }

        if (constant <= 0)
        {
            return approaching ? "slop-band-closing" : "slop-band-resting";
        }

        if (!approaching)
        {
            return moving ? "separating" : "stationary-apart";
        }

        double reach = linear * linear - 4.0 * quadratic * overlapConstant;
        if (reach < 0)
        {
            return "graze-shallow";
        }

        return (-linear - Math.Sqrt(reach)) / (2.0 * quadratic) > 1.0 ? "reach-past-tick" : "sweep-hit";
    }

    // ---------------------------------------------------------------------------------------------------------------
    // ContactSolver.Solve

    private static object ContactSolverVectors()
    {
        string[] required =
        [
            "iterations-4", "iterations-other", "restitution-elastic", "restitution-inelastic", "traction-capped",
            "budget-exhausted", "later-pass-impulse", "separating-skip", "position-correction", "position-clamped",
            "balance-clamped", "ke-guard", "normal-normalized", "untouched-adjustments", "empty",
            "rejected-manifold-order", "rejected-manifold", "rejected-adjustments", "rejected-body", "rejected-step",
            "rejected-tuning"
        ];
        var observed = new HashSet<string>(StringComparer.Ordinal);
        var cases = new List<object>();
        ContactTuning reference = ContactTuning.Reference;
        ContactAttributes wr = ContactProfiles.WideReceiver;
        ContactAttributes ol = ContactProfiles.OffensiveLineman;

        Add("head-on-elastic", [Body(0, 0, 0, 6), Body(1, 0.78f, 0, -6)]);
        Add("soft-press", [Body(0, 0, 0, 0.2f), Body(1, 0.79f, 0)]);
        Add("traction-capped", [Body(0, 0, 0, 9, 0, ol, mass: 140), Body(1, 0.7f, 0, -8, 0, wr, mass: 80, traction: 0.6f)]);
        Add("budget-exhausted", [Body(0, 0, 0, 0, 0, wr, mass: 80, traction: 0.2f), Body(1, -0.7f, 0, 9, 0, ol),
            Body(2, 0.7f, 0.02f, -9, 0, ol)]);
        Add("chain-later-pass", [Body(0, 0, 0, 5), Body(1, 0.78f, 0), Body(2, 1.56f, 0)]);
        Add("deep-overlap-clamp", [Body(0, 0, 0), Body(1, 0.3f, 0)]);
        Add("separating-overlap", [Body(0, 0, 0, -1), Body(1, 0.5f, 0, 1)]);
        Add("balance-clamped", [Body(0, 0, 0, 30, 0, ContactProfiles.Quarterback with { ContactStability = 0 }, mass: 60,
            traction: 2), Body(1, 0.7f, 0, -30, 0, ol, mass: 150, traction: 2)], dt: 0.1f);
        Add("pile-6", [.. Enumerable.Range(0, 6).Select(static k => Body(k, 0.3f * MathF.Cos(k), 0.3f * MathF.Sin(k),
            -2 * MathF.Cos(k), -2 * MathF.Sin(k), ContactProfileSet[k % ContactProfileSet.Length], mass: 80 + k * 12))]);
        Add("iterations-1", [Body(0, 0, 0, 5), Body(1, 0.78f, 0), Body(2, 1.56f, 0)], tuning: reference with { SolverIterations = 1 });
        Add("iterations-16", [Body(0, 0, 0, 5), Body(1, 0.78f, 0), Body(2, 1.56f, 0)], tuning: reference with { SolverIterations = 16 });
        Add("tuning-alternate", [Body(0, 0, 0, 6), Body(1, 0.6f, 0, -6)],
            tuning: new ContactTuning(1f, 0.5f, 0.3f, 4));
        Add("slot-gaps", [Body(3, 0, 0, 4), Body(9, 0.7f, 0)], adjustmentExtra: 3);
        Add("empty", [], adjustmentExtra: 3);
        Add("normal-normalized", [Body(0, 0, 0, 3), Body(1, 0.7f, 0)],
            manifolds: [new ContactManifold(0, 1, 0, new Vector2(2, 0), 0.1f, 3)]);
        Add("normal-short", [Body(0, 0, 0, 3, 1), Body(1, 0.7f, 0.1f)],
            manifolds: [new ContactManifold(0, 1, 0.2f, new Vector2(0.48f, 0.21f), 0.05f, 3)]);

        // Rejections.
        Add("rejected-manifold-order", [Body(0, 0, 0), Body(1, 0.5f, 0), Body(2, 1, 0)],
            manifolds: [new ContactManifold(1, 2, 0.5f, Vector2.UnitX, 0.1f, 0), new ContactManifold(0, 1, 0, Vector2.UnitX, 0.1f, 0)]);
        Add("rejected-manifold-slot", [Body(0, 0, 0), Body(1, 0.5f, 0)],
            manifolds: [new ContactManifold(0, 4, 0, Vector2.UnitX, 0.1f, 0)]);
        Add("rejected-manifold-overlap", [Body(0, 0, 0), Body(1, 0.5f, 0)],
            manifolds: [new ContactManifold(0, 1, 0, Vector2.UnitX, 2.5f, 0)]);
        Add("rejected-manifold-normal", [Body(0, 0, 0), Body(1, 0.5f, 0)],
            manifolds: [new ContactManifold(0, 1, 0, new Vector2(0.3f, 0.2f), 0.1f, 0)]);
        Add("rejected-manifold-fraction", [Body(0, 0, 0), Body(1, 0.5f, 0)],
            manifolds: [new ContactManifold(0, 1, 1.5f, Vector2.UnitX, 0.1f, 0)]);
        Add("rejected-manifold-closing", [Body(0, 0, 0), Body(1, 0.5f, 0)],
            manifolds: [new ContactManifold(0, 1, 0, Vector2.UnitX, 0.1f, -1)]);
        Add("rejected-adjustments", [Body(0, 0, 0), Body(4, 0.5f, 0)], adjustmentExtra: -1);
        Add("rejected-body-duplicate", [Body(1, 0, 0), Body(1, 0.5f, 0)], manifolds: []);
        Add("rejected-body-traction", [Body(0, 0, 0, traction: 3), Body(1, 0.5f, 0)], manifolds: []);
        Add("rejected-step", [Body(0, 0, 0), Body(1, 0.5f, 0)], dt: 0.3f);
        Add("rejected-tuning", [Body(0, 0, 0), Body(1, 0.5f, 0)], tuning: reference with { SolverIterations = 0 });
        Add("rejected-tuning-restitution", [Body(0, 0, 0), Body(1, 0.5f, 0)], tuning: reference with { PlayerRestitution = 0.5f });

        // Energy guard: a fast common velocity puts float rounding above the tiny dissipation of a slow press.
        int guards = 0;
        for (int i = 0; guards < 4 && i < 400; i++)
        {
            float common = 900 + i % 97;
            float closing = 0.002f + i % 13 * 0.0007f;
            ContactBody[] bodies =
            [
                Body(0, 0, 0, common, 0.5f * (i % 3), mass: 60 + i % 50, traction: 1.5f),
                Body(1, 0.79f, 0.001f * (i % 7), common - closing, -0.5f * (i % 2), mass: 70 + i % 41)
            ];
            if (Add(FormattableString.Invariant($"energy-guard-{i}"), bodies, probe: true).Contains("ke-guard"))
            {
                Add(FormattableString.Invariant($"energy-guard-{i}"), bodies);
                guards++;
            }
        }

        for (int i = 0; cases.Count < 110; i++)
        {
            int count = 2 + i % 7;
            int seedIndex = i;
            ContactTuning tuning = i % 11 == 5 ? reference with { PlayerRestitution = 0.2f } : reference;
            Add(FormattableString.Invariant($"cluster-{i}"), [.. Enumerable.Range(0, count).Select(k =>
            {
                float angle = (k * 2.1f) + seedIndex * 0.7f;
                float distance = 0.2f + (k * 5 + seedIndex) % 8 * 0.13f;
                ContactAttributes attributes = ContactProfileSet[(k * 3 + seedIndex) % ContactProfileSet.Length];
                return Body(k, distance * MathF.Cos(angle), distance * MathF.Sin(angle),
                    -((k + seedIndex) % 9 - 2) * 1.3f * MathF.Cos(angle), -((k * 2 + seedIndex) % 7 - 1) * 1.1f * MathF.Sin(angle),
                    attributes, mass: 70 + (k * 17 + seedIndex) % 80, traction: 0.4f + (k + seedIndex) % 5 * 0.35f);
            })], tuning: tuning);
        }

        Assert.Empty(required.Except(observed));
        return new { kind = "contact-solver", branches = required, cases };

        HashSet<string> Add(string id, ContactBody[] bodies, ContactManifold[]? manifolds = null, ContactTuning? tuning = null,
            float dt = Tick, int adjustmentExtra = 0, bool probe = false)
        {
            ContactTuning chosen = tuning ?? reference;
            ContactManifold[] chosenManifolds = manifolds ?? Detected(bodies);
            int maximumSlot = bodies.Length == 0 ? -1 : bodies.Max(static body => body.Slot);
            var adjustments = new ContactAdjustment[Math.Max(0, maximumSlot + 1 + adjustmentExtra)];
            Taped<object?> taped = Guarded(0, _ =>
            {
                new ContactSolver(chosen).Solve(bodies, chosenManifolds, adjustments, dt);
                return adjustments;
            });
            var branches = new HashSet<string>(StringComparer.Ordinal);
            ContactAdjustment[]? output = taped.Result as ContactAdjustment[];
            if (output is null)
            {
                branches.Add(id.StartsWith("rejected-manifold-", StringComparison.Ordinal) && id != "rejected-manifold-order"
                    ? "rejected-manifold"
                    : id.StartsWith("rejected-body", StringComparison.Ordinal) ? "rejected-body"
                    : id.StartsWith("rejected-tuning", StringComparison.Ordinal) ? "rejected-tuning" : id);
            }
            else
            {
                branches.UnionWith(SolverMirror(bodies, chosenManifolds, chosen, dt, output));
                branches.Add(chosen.SolverIterations == 4 ? "iterations-4" : "iterations-other");
                if (bodies.Length == 0)
                {
                    branches.Add("empty");
                }

                if (output.Length > bodies.Length)
                {
                    branches.Add("untouched-adjustments");
                }
            }

            if (probe)
            {
                return branches;
            }

            observed.UnionWith(branches);
            cases.Add(new
            {
                id, branches = branches.Order(StringComparer.Ordinal).ToArray(),
                input = new { bodies, manifolds = chosenManifolds, dt, tuning = chosen, adjustmentsLength = adjustments.Length },
                output, error = output is null ? taped.Result : null, math = taped.Math
            });
            return branches;
        }

        static ContactManifold[] Detected(ContactBody[] bodies)
        {
            var buffer = new ContactManifold[Math.Max(1, bodies.Length * (bodies.Length - 1) / 2)];
            try
            {
                return buffer[..ContactGeometry.Detect(bodies, buffer, ContactBounds)];
            }
            catch (ArgumentException)
            {
                return [];
            }
        }
    }

    /// <summary>
    /// The passive solver with its exact expressions, returning the branches it took. The result is asserted equal,
    /// bit for bit, to the simulation's adjustments, which validates every label.
    /// </summary>
    private static HashSet<string> SolverMirror(ContactBody[] bodies, ContactManifold[] manifolds, ContactTuning tuning, float dt,
        ContactAdjustment[] expected)
    {
        var labels = new HashSet<string>(StringComparer.Ordinal);
        int n = bodies.Length;
        var indexOfSlot = new int[ContactValidation.MaximumBodies];
        Array.Fill(indexOfSlot, -1);
        for (int i = 0; i < n; i++)
        {
            indexOfSlot[bodies[i].Slot] = i;
        }

        var states = manifolds.Select(manifold =>
        {
            Vector2 normal = manifold.Normal;
            float length = normal.Length();
            if (length != 1f)
            {
                labels.Add("normal-normalized");
            }

            normal /= length;
            return (First: indexOfSlot[manifold.FirstSlot], Second: indexOfSlot[manifold.SecondSlot], Normal: normal,
                Overlap: manifold.OverlapMeters);
        }).ToArray();
        var vx = new float[n];
        var vy = new float[n];
        var px = new float[n];
        var py = new float[n];
        var balance = new float[n];
        var used = new float[n];
        var budget = new float[n];
        var inverseMass = new float[n];
        float impulseScale = 4f * 60f * dt;
        for (int i = 0; i < n; i++)
        {
            inverseMass[i] = 1f / bodies[i].MassKilograms;
            budget[i] = bodies[i].MassKilograms * bodies[i].GroundTraction * impulseScale;
        }

        for (int pass = 0; pass < tuning.SolverIterations; pass++)
        {
            foreach ((int a, int b, Vector2 normal, float _) in states)
            {
                var firstVelocity = new Vector2(bodies[a].VelocityMetersPerSecond.X + vx[a], bodies[a].VelocityMetersPerSecond.Y + vy[a]);
                var secondVelocity = new Vector2(bodies[b].VelocityMetersPerSecond.X + vx[b], bodies[b].VelocityMetersPerSecond.Y + vy[b]);
                float closing = Vector2.Dot(firstVelocity - secondVelocity, normal);
                if (closing <= 0)
                {
                    labels.Add("separating-skip");
                    continue;
                }

                float restitution = closing > 0.5f ? tuning.PlayerRestitution : 0f;
                float impulse = (1f + restitution) * closing / (inverseMass[a] + inverseMass[b]);
                float applied = MathF.Min(impulse, MathF.Min(budget[a] - used[a], budget[b] - used[b]));
                if (applied <= 0)
                {
                    labels.Add("budget-exhausted");
                    continue;
                }

                labels.Add(closing > 0.5f ? "restitution-elastic" : "restitution-inelastic");
                if (applied < impulse)
                {
                    labels.Add("traction-capped");
                }

                if (pass > 0)
                {
                    labels.Add("later-pass-impulse");
                }

                vx[a] -= normal.X * applied * inverseMass[a];
                vy[a] -= normal.Y * applied * inverseMass[a];
                vx[b] += normal.X * applied * inverseMass[b];
                vy[b] += normal.Y * applied * inverseMass[b];
                used[a] += applied;
                used[b] += applied;
                balance[a] -= applied * inverseMass[a] * (1f - 0.6f * bodies[a].Attributes.ContactStability) * 0.04f;
                balance[b] -= applied * inverseMass[b] * (1f - 0.6f * bodies[b].Attributes.ContactStability) * 0.04f;
            }
        }

        foreach ((int a, int b, Vector2 normal, float overlap) in states)
        {
            float correction = overlap * tuning.PositionCorrectionPercent;
            if (correction <= 0)
            {
                continue;
            }

            labels.Add("position-correction");
            float firstShare = inverseMass[a] / (inverseMass[a] + inverseMass[b]);
            float secondShare = 1f - firstShare;
            px[a] -= normal.X * correction * firstShare;
            py[a] -= normal.Y * correction * firstShare;
            px[b] += normal.X * correction * secondShare;
            py[b] += normal.Y * correction * secondShare;
        }

        float maximum = tuning.MaximumPositionCorrectionMeters;
        for (int i = 0; i < n; i++)
        {
            float lengthSquared = px[i] * px[i] + py[i] * py[i];
            if (lengthSquared > maximum * maximum)
            {
                labels.Add("position-clamped");
                float scale = maximum / MathF.Sqrt(lengthSquared);
                px[i] *= scale;
                py[i] *= scale;
            }

            if (balance[i] < -0.5f)
            {
                labels.Add("balance-clamped");
            }

            balance[i] = Math.Clamp(balance[i], -0.5f, 0f);
        }

        double Energy(float factor)
        {
            double energy = 0;
            for (int i = 0; i < n; i++)
            {
                double velocityX = bodies[i].VelocityMetersPerSecond.X + vx[i] * factor;
                double velocityY = bodies[i].VelocityMetersPerSecond.Y + vy[i] * factor;
                energy += 0.5 * bodies[i].MassKilograms * (velocityX * velocityX + velocityY * velocityY);
            }

            return energy;
        }

        double before = Energy(0f);
        double after = Energy(1f);
        if (after > before)
        {
            labels.Add("ke-guard");
            float factor = 1f;
            for (int step = 0; step < 24 && after > before; step++)
            {
                factor *= 0.5f;
                after = Energy(factor);
            }

            if (after > before)
            {
                labels.Add("ke-guard-zero");
                factor = 0f;
            }

            for (int i = 0; i < n; i++)
            {
                vx[i] *= factor;
                vy[i] *= factor;
                balance[i] *= factor;
            }
        }

        for (int i = 0; i < n; i++)
        {
            ContactAdjustment adjustment = expected[bodies[i].Slot];
            Assert.Equal(new Vector3(px[i], py[i], 0), adjustment.PositionCorrectionMeters);
            Assert.Equal(new Vector3(vx[i], vy[i], 0), adjustment.VelocityAdjustmentMetersPerSecond);
            Assert.Equal(BitConverter.SingleToUInt32Bits(balance[i]), BitConverter.SingleToUInt32Bits(adjustment.BalanceDelta));
        }

        return labels;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // ContestedCatching.Collect + Resolve

    private sealed record CollectInput(Vector3 From, Vector3 To, Vector3 BallVelocity, ContactBody[] Previous, bool[] DefenderFlags);

    private static object ContestedCatchingVectors()
    {
        string[] required =
        [
            "outcome-none", "outcome-uncontested-catch", "outcome-contested-catch", "outcome-interception",
            "outcome-pass-deflected", "outcome-dropped-contest", "outcome-contact-incompletion", "joint-group",
            "joint-contested-catch", "joint-interception", "joint-pass-deflected", "joint-miss", "simultaneous-catch",
            "impaired-window-member", "offense-miss-continue", "defender-miss-continue", "drill-contest",
            "full-field-defender", "full-field-contested-offense", "full-field-open", "tight-window", "deep-throw",
            "deflection-sweep-start", "deflection-heading-fallback", "deflection-vertical-normal", "deflection-slow-ball",
            "zero-hands-defender", "collect", "collect-downed", "collect-ineligible", "rejected"
        ];
        var observed = new HashSet<string>(StringComparer.Ordinal);
        var cases = new List<object>();
        CatchAttributes reference = CatchAttributes.Reference;
        var good = new CatchAttributes(0.95f, 1.0f, 0.95f);
        var poor = new CatchAttributes(0.2f, 0.6f, 0.3f);
        var handless = new CatchAttributes(0f, 0.9f, 0.8f);

        // Synthetic candidates: arbitration order, groups and every resolution path.
        for (int i = 0; i < 112; i++)
        {
            int count = 1 + i % 4;
            bool simultaneous = i % 3 != 2;
            bool fullField = i % 4 >= 2;
            float[] gapChoices = [0f, 0.00005f, 0.0001f, 0.00025f, 0.08f];
            var ballPosition = new Vector3(10 + i % 5, -3 + i % 7 * 0.9f, 1.1f + i % 4 * 0.3f);
            var ballVelocity = new Vector3(-14 + i % 6, 3 - i % 5, -2 + i % 3);
            var participants = new ContactBody[count];
            var skills = new CatchAttributes[count];
            var impaired = new bool[count];
            var candidates = new CatchCandidate[count];
            float fraction = 0.1f + i % 7 * 0.11f;
            for (int k = 0; k < count; k++)
            {
                bool defender = ((i >> k) + k) % 2 == 1;
                int slot = defender ? 11 + k * 2 + i % 3 : 1 + k * 2;
                ContactAttributes attributes = defender ? ContactProfiles.Cornerback with { Anticipation = 0.4f + k * 0.15f }
                    : ContactProfiles.WideReceiver;
                float angle = i * 0.9f + k * 2.2f;
                participants[k] = Body(slot, ballPosition.X + 0.6f * MathF.Cos(angle), ballPosition.Y + 0.6f * MathF.Sin(angle),
                    -3 + k, 2 - k, attributes, heading: (i * 0.37 + k) % 6 - 3, mass: 85 + k * 5, balance: 0.9f);
                skills[k] = (i + k) % 13 == 0 ? handless : (i + k) % 5 == 0 ? good : (i + k) % 5 == 1 ? poor : reference;
                impaired[k] = (i % 17 == 4 && k == 0) || (i % 19 == 7 && k == 1);
                var opportunity = new CatchOpportunity(true, Math.Clamp(fraction, 0, 1), 0.2f + (i + 3 * k) % 9 * 0.1f,
                    (CatchKind)(1 + (i + k) % 5), CatchReason.None, 0.1f + (i * 3 + k) % 7 * 0.12f);
                candidates[k] = new CatchCandidate(slot, participants[k].Player, opportunity, defender);
                fraction += gapChoices[(i + k * 3) % gapChoices.Length];
            }

            // Shuffle the supplied order so Resolve's own sort is exercised.
            if (i % 2 == 1)
            {
                Array.Reverse(candidates);
            }

            Vector3? sweepStart = i % 5 == 1 ? ballPosition - ballVelocity * Tick : null;
            float nearest = (i % 6) switch { 0 => float.PositiveInfinity, 1 => 0.3f, 2 => 1.2f, 3 => 2.9f, 4 => 3.6f, _ => 0.6f };
            float throwDistance = i % 5 * 9f;
            Add(FormattableString.Invariant($"contest-{i}"), participants, skills, impaired, candidates, null,
                Ball(ballPosition, ballVelocity), simultaneous, fullField, sweepStart, nearest, throwDistance);
        }

        // Deflection geometry: ball at the defender (heading fallback), straight above him and too slow to deflect.
        foreach ((string id, Vector3 offset, Vector3 velocity, double heading) in new[]
        {
            ("deflection-at-defender", Vector3.Zero, new Vector3(-15, 2, -1), 1.2),
            ("deflection-above-defender", new Vector3(0, 0, 1.4f), new Vector3(-15, 1, -2), -0.4),
            ("deflection-slow-ball", new Vector3(0.3f, 0.2f, 1.2f), new Vector3(0.005f, 0, 0), 2.6),
            ("deflection-heading-negative", Vector3.Zero, new Vector3(9, -9, 3), -3.1)
        })
        {
            ContactBody defender = Body(12, 4, 2, 0, 0, ContactProfiles.Safety, heading: heading);
            Vector3 position = defender.PositionMeters + offset;
            for (ulong attempt = 0; attempt < 64; attempt++)
            {
                if (TryDeflection(id, defender, position, velocity, attempt))
                {
                    break;
                }
            }
        }

        // An impaired opponent inside the earliest candidate's window is skipped, not pooled.
        ContactBody receiver = Body(3, 9.5f, 1, 0, 0, ContactProfiles.WideReceiver);
        ContactBody impairedDefender = Body(13, 10.4f, 1.2f, 0, 0, ContactProfiles.Cornerback);
        ContactBody trailer = Body(5, 9, 0, 0, 0, ContactProfiles.TightEnd);
        CatchCandidate Opportunity(ContactBody body, float fraction, bool defender) => new(body.Slot, body.Player,
            new CatchOpportunity(true, fraction, 0.6f, CatchKind.Running, CatchReason.None, 0.3f), defender);
        Add("impaired-window-member", [receiver, impairedDefender, trailer], [poor, reference, reference], [false, true, false],
            [Opportunity(receiver, 0.3f, false), Opportunity(impairedDefender, 0.30005f, true), Opportunity(trailer, 0.5f, false)],
            null, Ball(new Vector3(10, 1, 1.2f), new Vector3(-12, 0, -1)), true, true, null, float.PositiveInfinity, 15);

        // No candidates, and rejected inputs.
        ContactBody lone = Body(2, 0, 0, 0, 0, ContactProfiles.WideReceiver);
        Add("outcome-none", [lone], [reference], [false], [], null, Ball(new Vector3(1, 0, 1), new Vector3(-10, 0, 0)),
            true, true, null, float.PositiveInfinity, 10);
        var eligible = new CatchOpportunity(true, 0.5f, 0.7f, CatchKind.Standing, CatchReason.None, 0.2f);
        Add("rejected-ball-owned", [lone], [reference], [false], [new CatchCandidate(2, lone.Player, eligible, false)], null,
            Ball(new Vector3(1, 0, 1), new Vector3(-10, 0, 0)) with { Phase = BallPhase.Possessed, Owner = lone.Player },
            true, true, null, float.PositiveInfinity, 10);
        Add("rejected-candidate-ineligible", [lone], [reference], [false],
            [new CatchCandidate(2, lone.Player, eligible with { Eligible = false }, false)], null,
            Ball(new Vector3(1, 0, 1), new Vector3(-10, 0, 0)), true, true, null, float.PositiveInfinity, 10);
        Add("rejected-candidate-unknown", [lone], [reference], [false], [new CatchCandidate(5, new PlayerId(6), eligible, false)],
            null, Ball(new Vector3(1, 0, 1), new Vector3(-10, 0, 0)), true, true, null, float.PositiveInfinity, 10);
        Add("rejected-skill", [lone], [new CatchAttributes(1.2f, 0.9f, 0.9f)], [false],
            [new CatchCandidate(2, lone.Player, eligible, false)], null, Ball(new Vector3(1, 0, 1), new Vector3(-10, 0, 0)),
            true, true, null, float.PositiveInfinity, 10);
        Add("rejected-impaired-length", [lone], [reference], [], [new CatchCandidate(2, lone.Player, eligible, false)], null,
            Ball(new Vector3(1, 0, 1), new Vector3(-10, 0, 0)), true, true, null, float.PositiveInfinity, 10);

        // Collect + Resolve from swept geometry, with downed and out-of-reach participants filtered out.
        for (int i = 0; cases.Count < 160; i++)
        {
            int count = 2 + i % 4;
            var middle = new Vector3(8 + i % 9 * 1.3f, -6 + i % 11 * 1.1f, 0.9f + i % 6 * 0.25f);
            float course = 2.6f + i * 0.31f;
            float speed = 12 + i % 7 * 3;
            var ballVelocity = new Vector3(speed * MathF.Cos(course), speed * MathF.Sin(course), -1.5f + i % 4);
            Vector3 from = middle - ballVelocity * (Tick * 0.5f);
            Vector3 to = middle + ballVelocity * (Tick * 0.5f);
            var previous = new ContactBody[count];
            var current = new ContactBody[count];
            var skills = new CatchAttributes[count];
            var flags = new bool[count];
            var impaired = new bool[count];
            for (int k = 0; k < count; k++)
            {
                bool defender = (i + k) % 3 == 1;
                int slot = defender ? 12 + k : 2 + k;
                float angle = i * 1.7f + k * 2.4f;
                float reach = 0.15f + (i + k) % 6 * 0.18f;
                var velocity = new Vector3(4 * MathF.Cos(angle + 1), 4 * MathF.Sin(angle + 1), 0);
                var end = new Vector3(middle.X + reach * MathF.Cos(angle), middle.Y + reach * MathF.Sin(angle), 0);
                double heading = FieldCoordinates.NormalizeHeadingRadians(angle + Math.PI);
                ContactStatus status = (i + k) % 11 == 3 ? ContactStatus.Downed : ContactStatus.Open;
                ContactAttributes attributes = defender ? ContactProfiles.Linebacker : ContactProfiles.TightEnd;
                previous[k] = Body(slot, end.X - velocity.X * Tick, end.Y - velocity.Y * Tick, velocity.X, velocity.Y, attributes,
                    heading: heading, status: status, height: 1.8f + k * 0.06f);
                current[k] = previous[k] with { PositionMeters = end };
                skills[k] = (i + k) % 4 == 0 ? good : reference;
                flags[k] = defender;
                impaired[k] = i % 23 == 9 && k == 0;
            }

            Add(FormattableString.Invariant($"collect-{i}"), current, skills, impaired, null,
                new CollectInput(from, to, ballVelocity, previous, flags), Ball(to, ballVelocity), i % 4 != 3, i % 2 == 0,
                i % 3 == 0 ? from : null, i % 5 == 0 ? 1.1f : float.PositiveInfinity, 6 + i % 6 * 6f);
        }

        Assert.Empty(required.Except(observed));
        return new { kind = "contested-catching", branches = required, cases };

        static BallSnapshot Ball(Vector3 position, Vector3 velocity) =>
            new(new FootballId(1), BallPhase.InFlight, null, position, velocity, Quaternion.Identity, Vector3.Zero);

        bool TryDeflection(string id, ContactBody defender, Vector3 position, Vector3 velocity, ulong attempt)
        {
            var opportunity = new CatchOpportunity(true, 0.4f, 0.3f, CatchKind.High, CatchReason.None, 0.05f);
            CatchCandidate[] candidates = [new CatchCandidate(defender.Slot, defender.Player, opportunity, true)];
            ulong seed = 0x6A09E667F3BCC909UL * (attempt + 1);
            Taped<object?> probe = Guarded(seed, random => ContestedCatching.Resolve(candidates, [defender], [poor], Ball(position, velocity),
                [false], ref random.Value, false, false, null, float.PositiveInfinity, 0));
            if (probe.Result is not ContestResolution { Outcome: ContestOutcome.PassDeflected })
            {
                return false;
            }

            Add(id, [defender], [poor], [false], candidates, null, Ball(position, velocity), false, false, null,
                float.PositiveInfinity, 0, seed);
            return true;
        }

        void Add(string id, ContactBody[] participants, CatchAttributes[] skills, bool[] impaired, CatchCandidate[]? candidates,
            CollectInput? collect, BallSnapshot ball, bool simultaneous, bool fullField, Vector3? sweepStart, float nearest,
            float throwDistance, ulong? seedOverride = null)
        {
            ulong seed = seedOverride ?? 0xBB67AE8584CAA73BUL * (ulong)(cases.Count + 1);
            CatchCandidate[]? collected = null;
            Taped<object?> taped = Guarded(seed, random =>
            {
                CatchCandidate[] supplied = candidates ?? [];
                if (collect is not null)
                {
                    var buffer = new CatchCandidate[participants.Length];
                    int count = ContestedCatching.Collect(collect.From, collect.To, collect.BallVelocity, collect.Previous,
                        participants, skills, collect.DefenderFlags, buffer);
                    supplied = collected = buffer[..count];
                }

                return ContestedCatching.Resolve(supplied, participants, skills, ball, impaired, ref random.Value,
                    simultaneous, fullField, sweepStart, nearest, throwDistance);
            });
            var branches = new List<string>();
            if (taped.Result is ContestResolution resolution)
            {
                CatchCandidate[] supplied = collected ?? candidates!;
                LabelContest(branches, resolution, supplied, participants, skills, impaired, taped, simultaneous, fullField,
                    nearest, throwDistance);
                if (resolution.Outcome == ContestOutcome.PassDeflected && sweepStart is not null)
                {
                    branches.Add("deflection-sweep-start");
                }
                if (collect is not null)
                {
                    branches.Add("collect");
                    if (participants.Any(static body => body.Status == ContactStatus.Downed))
                    {
                        branches.Add("collect-downed");
                    }

                    if (collected!.Length < participants.Count(static body => body.Status != ContactStatus.Downed))
                    {
                        branches.Add("collect-ineligible");
                    }
                }
            }
            else
            {
                branches.Add("rejected");
            }

            observed.UnionWith(branches);
            var output = taped.Result is ContestResolution r
                ? new
                {
                    outcome = r.Outcome, winner = r.Winner.Value, deflector = r.Deflector?.Value,
                    deflectionVelocity = r.DeflectionVelocityMetersPerSecond, reason = r.Reason, simultaneous = r.Simultaneous,
                    deflectionPosition = r.DeflectionPositionMeters
                }
                : null;
            cases.Add(new
            {
                id, branches = branches.Distinct().ToArray(),
                input = new
                {
                    candidates, collect, participants, skills, contactImpaired = impaired, ball, seed,
                    simultaneousCatchToOffense = simultaneous, fullFieldContest = fullField, sweepStart,
                    nearestDefenderMeters = nearest, throwDistanceMeters = throwDistance
                },
                collected, output, error = output is null ? taped.Result : null, draws = taped.Draws,
                finalState = taped.FinalState, math = taped.Math
            });
        }
    }

    private static void LabelContest(List<string> branches, ContestResolution resolution, CatchCandidate[] supplied,
        ContactBody[] participants, CatchAttributes[] skills, bool[] impaired, Taped<object?> taped, bool simultaneous,
        bool fullField, float nearest, float throwDistance)
    {
        branches.Add("outcome-" + Kebab(resolution.Outcome.ToString()));
        CatchCandidate[] ordered = [.. supplied.OrderBy(static c => c.Opportunity.Fraction)
            .ThenBy(static c => c.Opportunity.Distance).ThenBy(static c => c.Player.Value)];
        int Index(int slot) => Array.FindIndex(participants, body => body.Slot == slot);
        int draws = taped.Draws.Length;
        if (resolution.Simultaneous)
        {
            branches.Add("simultaneous-catch");
        }

        // The first group: the earliest candidate, when not impaired, with in-window opponents.
        bool group = false;
        if (simultaneous && ordered.Length > 1 && !impaired[Index(ordered[0].Slot)])
        {
            for (int k = 1; k < ordered.Length && ordered[k].Opportunity.Fraction - ordered[0].Opportunity.Fraction <= 0.0001f; k++)
            {
                if (impaired[Index(ordered[k].Slot)])
                {
                    if (ordered[k].Defender != ordered[0].Defender)
                    {
                        branches.Add("impaired-window-member");
                    }

                    continue;
                }

                group |= ordered[k].Defender != ordered[0].Defender;
            }
        }

        if (group)
        {
            branches.Add("joint-group");
            branches.Add(draws == 1 && resolution.Outcome is ContestOutcome.ContestedCatch or ContestOutcome.Interception
                    or ContestOutcome.PassDeflected
                ? "joint-" + Kebab(resolution.Outcome.ToString())
                : "joint-miss");
        }

        // Each draw's actor is the candidate that rolled; a draw followed by another (or a drop) was a miss.
        int[] drawn = [.. taped.Draws.Select(static draw => (int)draw.GetType().GetProperty("actor")!.GetValue(draw)!)];
        for (int k = group ? 1 : 0; k < draws; k++)
        {
            CatchCandidate roller = ordered.First(c => c.Player.Value == drawn[k]);
            if (k < draws - 1 || resolution.Outcome is ContestOutcome.DroppedContest or ContestOutcome.ContactIncompletion)
            {
                branches.Add(roller.Defender ? "defender-miss-continue" : "offense-miss-continue");
            }

            if (roller.Defender && skills[Index(roller.Slot)].Hands == 0)
            {
                branches.Add("zero-hands-defender");
            }
        }

        bool anyDefender = ordered.Any(static c => c.Defender);
        if (!fullField)
        {
            branches.Add("drill-contest");
        }
        else if (draws > 0)
        {
            if (ordered.Any(c => c.Defender && drawn.Contains(c.Player.Value)))
            {
                branches.Add("full-field-defender");
            }

            if (ordered.Length > 1 && anyDefender && ordered.Any(c => !c.Defender && drawn.Contains(c.Player.Value)))
            {
                branches.Add("full-field-contested-offense");
            }

            if (!(ordered.Length > 1 && anyDefender) && ordered.Any(c => !c.Defender && drawn.Contains(c.Player.Value)))
            {
                branches.Add("full-field-open");
                float window = ContestedWindow(throwDistance);
                if (float.IsFinite(nearest) && nearest < window)
                {
                    branches.Add("tight-window");
                }

                if (throwDistance > 12)
                {
                    branches.Add("deep-throw");
                }
            }
        }

        if (resolution.Outcome == ContestOutcome.PassDeflected)
        {
            ContactBody defender = participants[Array.FindIndex(participants, body => body.Player == resolution.Deflector)];
            Vector3 impact = resolution.DeflectionPositionMeters;
            if (Vector3.Distance(impact, defender.PositionMeters) <= 0.0001f)
            {
                branches.Add("deflection-heading-fallback");
            }
            else if (impact.X == defender.PositionMeters.X && impact.Y == defender.PositionMeters.Y)
            {
                branches.Add("deflection-vertical-normal");
            }

            if (resolution.DeflectionVelocityMetersPerSecond == Vector3.Zero)
            {
                branches.Add("deflection-slow-ball");
            }
        }

        static float ContestedWindow(float throwDistance) =>
            2.5f + 1.5f * Math.Clamp((throwDistance - 12f) / 20f, 0f, 1f);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Fumbles.EvaluateThrowHit + Recovery

    private static object FumbleVectors()
    {
        string[] required =
        [
            "throw-hit-below-threshold", "throw-hit-at-threshold", "throw-hit-roll-miss", "throw-hit-strip",
            "throw-hit-moving", "throw-hit-stationary", "throw-hit-heading-normalized", "throw-hit-rejected",
            "recovery-empty", "recovery-downed-skip", "recovery-low-balance-skip", "recovery-out-of-reach-skip",
            "recovery-roll-miss", "recovery-recovered", "recovery-none", "recovery-sorted", "recovery-player-tie",
            "recovery-timing-floor", "recovery-timing-full", "recovery-rejected"
        ];
        var observed = new HashSet<string>(StringComparer.Ordinal);
        var cases = new List<object>();
        ContactAttributes qb = ContactProfiles.Quarterback;

        // EvaluateThrowHit.
        ThrowHit("below-threshold", Body(0, 0, 0, attributes: qb), 0.3f);
        ThrowHit("at-threshold", Body(0, 0, 0, attributes: qb), Fumbles.ThrowHitEvaluationThreshold);
        ThrowHit("heading-wrapped", Body(0, 1, 2, attributes: qb with { BallSecurity = 0 }, heading: -Math.PI, balance: 0), 1f);
        ThrowHit("heading-out-of-range", Body(0, -2, 1, 0, 0, qb with { BallSecurity = 0, ContactStability = 0 }, 7.5,
            balance: 0), 1f);
        ThrowHit("heading-far-negative", Body(0, 3, -1, 2, 1, qb with { BallSecurity = 0 }, -1234.5, balance: 0.1f), 0.97f);
        ThrowHit("rejected-intensity", Body(0, 0, 0, attributes: qb), 1.2f);
        ThrowHit("rejected-intensity-nan", Body(0, 0, 0, attributes: qb), float.NaN);
        ThrowHit("rejected-mass", Body(0, 0, 0, attributes: qb, mass: 600), 0.8f);
        ThrowHit("rejected-attributes", Body(0, 0, 0, attributes: qb with { Grip = 2 }), 0.8f);
        for (int i = 0; cases.Count < 42; i++)
        {
            float intensity = 0.5f + i % 11 * 0.05f;
            bool moving = i % 3 != 0;
            float angle = i * 0.83f;
            float speed = moving ? 0.5f + i % 5 * 1.4f : i % 6 == 0 ? 0.00005f : 0;
            double heading = i % 7 == 3 ? 4.0 + i : (i * 0.91 % 6.2) - 3.1;
            ThrowHit(FormattableString.Invariant($"throw-hit-{i}"),
                Body(0, -4 + i % 5, 2 - i % 3, speed * MathF.Cos(angle), speed * MathF.Sin(angle),
                    qb with { BallSecurity = i % 4 * 0.3f, ContactStability = i % 5 * 0.25f }, heading,
                    height: 1.8f + i % 4 * 0.05f, balance: i % 6 * 0.2f), Math.Min(intensity, 1f));
        }

        // Recovery.
        ContactAttributes lb = ContactProfiles.Linebacker;
        ContactAttributes cb = ContactProfiles.Cornerback;
        Recovery("empty", [], []);
        Recovery("downed-and-low-balance", [Candidate(1, 0.2f, 0.3f, ContactStatus.Downed), Candidate(2, 0.3f, 0.3f, balance: 0.1f)],
            [lb, cb]);
        Recovery("out-of-reach", [Candidate(1, 0.1f, 1.6f)], [lb]);
        Recovery("player-tie", [Candidate(14, 0.5f, 0.4f), Candidate(3, 0.5f, 0.4f)], [lb, cb]);
        Recovery("timing-floor", [Candidate(4, 1f, 0.2f)], [cb with { Anticipation = 0 }]);
        Recovery("rejected-duplicate", [Candidate(4, 0.1f, 0.2f), Candidate(4, 0.3f, 0.2f)], [lb, lb]);
        Recovery("rejected-length", [Candidate(4, 0.1f, 0.2f)], [lb, lb]);
        Recovery("rejected-step", [Candidate(4, 0.1f, 0.2f)], [lb], dt: 0.5f);
        Recovery("rejected-fraction", [Candidate(4, 1.1f, 0.2f)], [lb]);
        Recovery("rejected-skill", [Candidate(4, 0.1f, 0.2f)], [lb with { TackleReachMeters = 2 }]);
        for (int i = 0; cases.Count < 92; i++)
        {
            int count = 1 + i % 5;
            int seedIndex = i;
            RecoveryCandidate[] candidates = [.. Enumerable.Range(0, count).Select(k => Candidate(
                1 + (k * 7 + seedIndex) % 22, (k * 3 + seedIndex) % 6 * 0.2f, 0.1f + (k + seedIndex) % 8 * 0.17f,
                (k + seedIndex) % 9 == 4 ? ContactStatus.Downed : (ContactStatus)((k + seedIndex) % 5),
                balance: (k * 5 + seedIndex) % 10 * 0.11f))];
            candidates = [.. candidates.DistinctBy(static c => c.Player.Value)];
            ContactAttributes[] skills = [.. candidates.Select((c, k) =>
                ContactProfileSet[(k + seedIndex) % ContactProfileSet.Length] with { Anticipation = (k + seedIndex) % 4 * 0.33f })];
            Recovery(FormattableString.Invariant($"recovery-{i}"), candidates, skills);
        }

        Assert.Empty(required.Except(observed));
        return new { kind = "fumbles", branches = required, cases };

        static RecoveryCandidate Candidate(int player, float fraction, float reach, ContactStatus status = ContactStatus.Open,
            float balance = 0.9f) => new(player - 1, new PlayerId(player), fraction, reach, status, balance);

        void ThrowHit(string id, ContactBody quarterback, float intensity)
        {
            ulong seed = 0x3C6EF372FE94F82BUL * (ulong)(cases.Count + 1);
            Taped<object?> taped = Guarded(seed, random => Fumbles.EvaluateThrowHit(quarterback, intensity, ref random.Value));
            var branches = new List<string>();
            if (taped.Result is FumbleDecision decision)
            {
                if (taped.Draws.Length == 0)
                {
                    branches.Add(intensity == Fumbles.ThrowHitEvaluationThreshold ? "throw-hit-at-threshold" : "throw-hit-below-threshold");
                }
                else
                {
                    branches.Add(decision.Fumbled ? "throw-hit-strip" : "throw-hit-roll-miss");
                }

                if (decision.Fumbled)
                {
                    var planar = new Vector2(quarterback.VelocityMetersPerSecond.X, quarterback.VelocityMetersPerSecond.Y);
                    branches.Add(planar.Length() > 0.0001f ? "throw-hit-moving" : "throw-hit-stationary");
                    if (quarterback.HeadingRadians is < -Math.PI or >= Math.PI)
                    {
                        branches.Add("throw-hit-heading-normalized");
                    }
                }
            }
            else
            {
                branches.Add("throw-hit-rejected");
            }

            observed.UnionWith(branches);
            cases.Add(new
            {
                id, operation = "throwHit", branches,
                input = new { quarterback, contactIntensity = intensity, seed },
                output = taped.Result is FumbleDecision ? taped.Result : null,
                error = taped.Result is string ? taped.Result : null, draws = taped.Draws, finalState = taped.FinalState,
                math = taped.Math
            });
        }

        void Recovery(string id, RecoveryCandidate[] candidates, ContactAttributes[] skills, float dt = Tick)
        {
            ulong seed = 0xA54FF53A5F1D36F1UL * (ulong)(cases.Count + 1);
            Taped<object?> taped = Guarded(seed, random => Fumbles.Recovery(candidates, skills, dt, ref random.Value));
            var branches = new List<string>();
            if (taped.Result is RecoveryResolution resolution)
            {
                if (candidates.Length == 0)
                {
                    branches.Add("recovery-empty");
                }

                branches.Add(resolution.Recovered ? "recovery-recovered" : "recovery-none");
                if (taped.Draws.Length > (resolution.Recovered ? 1 : 0))
                {
                    branches.Add("recovery-roll-miss");
                }

                RecoveryCandidate[] sorted = [.. candidates.OrderBy(static c => c.Fraction).ThenBy(static c => c.Player.Value)];
                if (!sorted.SequenceEqual(candidates))
                {
                    branches.Add("recovery-sorted");
                }

                if (sorted.Zip(sorted.Skip(1)).Any(static pair => pair.First.Fraction == pair.Second.Fraction))
                {
                    branches.Add("recovery-player-tie");
                }

                int winner = resolution.Recovered ? Array.FindIndex(sorted, c => c.Player == resolution.Recoverer) : sorted.Length - 1;
                for (int k = 0; k <= winner; k++)
                {
                    RecoveryCandidate candidate = sorted[k];
                    ContactAttributes skill = skills[Array.IndexOf(candidates, candidate)];
                    float reach = skill.TackleReachMeters * (0.85f + 0.15f * skill.Anticipation);
                    if (candidate.Status == ContactStatus.Downed)
                    {
                        branches.Add("recovery-downed-skip");
                    }
                    else if (candidate.Balance < Fumbles.MinimumRecoveryBalance)
                    {
                        branches.Add("recovery-low-balance-skip");
                    }
                    else if (candidate.ReachMeters > reach + 0.0001f)
                    {
                        branches.Add("recovery-out-of-reach-skip");
                    }
                    else
                    {
                        float remaining = MathF.Max(0f, (1f - candidate.Fraction) * dt);
                        float reaction = 1f / 60f * (1.25f - 0.5f * skill.Anticipation);
                        float timing = 0.4f + 0.6f * (remaining / reaction);
                        branches.Add(timing <= 0.4f ? "recovery-timing-floor" : timing >= 1f ? "recovery-timing-full" : "recovery-timing-partial");
                    }
                }
            }
            else
            {
                branches.Add("recovery-rejected");
            }

            observed.UnionWith(branches);
            cases.Add(new
            {
                id, operation = "recovery", branches = branches.Distinct().ToArray(),
                input = new { candidates, skills, dt, seed },
                output = taped.Result is RecoveryResolution ? taped.Result : null,
                error = taped.Result is string ? taped.Result : null, draws = taped.Draws, finalState = taped.FinalState,
                math = taped.Math
            });
        }
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence.Coverage;
using OpenGridiron.Simulation.Kernel;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Coverage;

public sealed class CoverageTests(ITestOutputHelper output)
{
    private static readonly NumberedReceiver C1 = new(CoverageSide.Call, 1);
    private static readonly NumberedReceiver C2 = new(CoverageSide.Call, 2);
    private static readonly NumberedReceiver C3 = new(CoverageSide.Call, 3);
    private static readonly NumberedReceiver A1 = new(CoverageSide.Away, 1);
    private static readonly NumberedReceiver A2 = new(CoverageSide.Away, 2);
    private static readonly BackfieldReceiver B1 = new(1);
    private const float Yard = (float)FootballUnits.MetersPerYard;
    private const float Dt = 1f / 60;
    private static readonly PlayerPhysicalProperties Physical = LocomotionProfiles.WideReceiver;

    public enum Concept { Verticals, Trips, Mesh, FlatWheel, BoundaryTrips, TwoBack }

    [Theory]
    [InlineData("cover-1")]
    [InlineData("cover-3-match")]
    [InlineData("quarters")]
    public void MatchInstallsPreserveOwnershipAndLeverageAcrossFourConcepts(string install)
    {
        foreach (Concept concept in new[] { Concept.Verticals, Concept.Trips, Concept.Mesh, Concept.FlatWheel })
        {
            var rep = new Rep(install, concept);
            Run(rep, requireCovered: true);
            bool quarters = install == "quarters";
            Assert.Equal(7, rep.Read(C1).Owner);
            Assert.Equal(6, rep.Read(A1).Owner);
            Assert.True(rep.Defenders[7].Aim.Y < rep.Players[6].Position.Y);

            if (install == "cover-1")
            {
                Assert.Equal(8, rep.Read(C2).Owner);
                Assert.Equal(concept == Concept.Trips ? 4 : 5, rep.Read(B1).Owner);
                Assert.Equal(concept == Concept.Trips ? 5 : 4, rep.Read(concept == Concept.Trips ? C3 : A2).Owner);
                continue;
            }
            if (concept == Concept.Mesh)
            {
                Assert.Null(rep.Read(C2).Owner);
                Assert.Null(rep.Read(A2).Owner);
                Assert.NotNull(rep.Read(C2).ZoneHelp);
                Assert.NotNull(rep.Read(A2).ZoneHelp);
                continue;
            }

            int c2 = quarters ? 10 : 8;
            Assert.Equal(c2, rep.Read(C2).Owner);
            Assert.Equal(quarters, rep.Defenders[c2].Aim.Y > rep.Players[7].Position.Y);
            if (concept == Concept.Trips)
            {
                Assert.Equal(quarters ? 9 : 5, rep.Read(C3).Owner);
                Assert.Equal(4, rep.Read(B1).ZoneHelp);
            }
            else
            {
                Assert.Equal(quarters ? 9 : 4, rep.Read(A2).Owner);
            }
        }
    }

    [Theory]
    [InlineData("cover-0", Concept.Verticals)]
    [InlineData("cover-2", Concept.Verticals)]
    [InlineData("2-man", Concept.Verticals)]
    [InlineData("cover-3-sky", Concept.Verticals)]
    [InlineData("cover-3-cloud", Concept.Verticals)]
    [InlineData("cover-6", Concept.BoundaryTrips)]
    [InlineData("tampa-2", Concept.Trips)]
    [InlineData("fire-zone", Concept.Trips)]
    [InlineData("cover-1-bracket", Concept.Verticals)]
    [InlineData("cover-1-robber", Concept.Mesh)]
    public void WorkedInstallsExecuteTheirAuthoredAssignments(string install, Concept concept)
    {
        var rep = new Rep(install, concept);
        if (install == "cover-1-robber")
            rep.Set(0, rep.Players[0].Position, default, 0.1);
        bool cut = Run(rep, install is "cover-0" or "2-man" or "cover-1-bracket");
        Vector2 receiver = rep.Players[6].Position;
        DefenderDecision corner = rep.Defenders[7], safety = rep.Defenders[10];
        switch (install)
        {
            case "cover-0":
                Assert.Equal(6, rep.Defenders.Count(d => d.Rule.Kind == CoverageRule.Rush));
                Assert.True(corner.Aim.Y > receiver.Y);
                Assert.Equal(8, rep.Read(C2).Owner);
                break;
            case "cover-2":
                Assert.Null(rep.Read(C1).Owner);
                Assert.Equal(10, rep.Read(C1).ZoneHelp);
                Assert.NotNull(rep.Read(C2).ZoneHelp);
                Assert.InRange(safety.Aim.Y, receiver.Y, rep.Players[7].Position.Y);
                break;
            case "2-man":
                Assert.Equal(7, corner.Owner);
                Assert.True(corner.Aim.Y > receiver.Y && corner.Aim.X < receiver.X);
                break;
            case "cover-3-sky":
                Assert.Equal(7, rep.Read(C1).ZoneHelp);
                Assert.True(corner.Aim.X > safety.Aim.X);
                break;
            case "cover-3-cloud":
                Assert.Equal(10, rep.Read(C1).ZoneHelp);
                Assert.True(safety.Aim.X > corner.Aim.X);
                break;
            case "cover-6":
                Assert.Equal(7, rep.Read(C1).Owner);
                Assert.Equal(9, rep.Read(A1).ZoneHelp);
                Assert.Null(rep.Read(new NumberedReceiver(CoverageSide.Away, 3)).Owner);
                break;
            case "tampa-2":
                Assert.True(rep.Defenders[5].Aim.X > 18 * Yard);
                Assert.InRange(rep.Defenders[5].Aim.Y, -8 * Yard, 8 * Yard);
                Assert.True(safety.Aim.X > rep.Players[7].Position.X);
                break;
            case "fire-zone":
                Assert.Equal(5, rep.Defenders.Count(d => d.Rule.Kind == CoverageRule.Rush));
                break;
            case "cover-1-bracket":
                Assert.True(corner.Aim.Y < receiver.Y && safety.Aim.Y > receiver.Y);
                Assert.Equal(7, safety.Owner);
                break;
            case "cover-1-robber":
                Assert.True(cut);
                break;
        }
    }

    [Fact]
    public void ShortStopWaitsForBothWindowsAndCompressesTheRedZone()
    {
        const float los = 50.5f;
        var rep = new Rep("cover-3-match", Concept.Verticals, los, cornerAwareness: 0);
        int? switched = null;
        bool declined = false;
        for (int tick = 0; tick <= 53; tick++)
        {
            rep.Set(6, new Vector2(los + 0.05f * Math.Min(tick, 25), -16), new Vector2(tick < 26 ? 3 : 0, 0));
            float forward = tick <= 26 ? 9 : 1.6f;
            rep.Set(7, rep.Players[7].Position + new Vector2(tick == 0 ? 0 : forward / 60, 0), new Vector2(forward, 0));
            rep.Set(18, new Vector2(rep.Players[18].Position.X, 9.5f - Math.Max(tick - 8, 0) * 0.15f), default);
            rep.Step(tick);
            if (tick == 0)
                Assert.InRange(MathF.Abs(rep.Defenders[9].Aim.X - ((float)rep.Document.Applicability.Ruleset.EndLine - Yard)), 0, 0.00001f);
            if (tick == 24)
                Assert.Equal(8, rep.Read(C2).Owner);
            if (rep.Defenders[7].Rule.Kind == CoverageRule.ExchangeDeclined)
            {
                declined = true;
                Assert.Equal(8, rep.Read(C2).Owner);
                Assert.NotEqual(CoverageRule.ShortStopSwitch, rep.Defenders[8].Rule.Kind);
            }
            if (rep.Defenders[7].Rule.Kind == CoverageRule.ShortStopSwitch)
            {
                Assert.True(declined);
                Assert.Null(switched);
                switched = tick;
                Assert.Equal(CoverageRule.ShortStopSwitch, rep.Defenders[8].Rule.Kind);
                Assert.Equal(new EntityId(7), rep.Defenders[8].ReceiverId);
                Assert.Equal(8, rep.Read(C1).ZoneHelp);
            }
            if (switched.HasValue) Assert.Equal(7, rep.Read(C2).Owner);
        }
        Assert.Equal(48, switched);
    }

    [Theory]
    [InlineData(false, 37)]
    [InlineData(true, 0)]
    public void GreenDogCommitsAndPublishesOneExposureAfterLateRelease(bool engaged, int commit)
    {
        var rep = new Rep("2-man", Concept.Verticals);
        int exposures = 0;
        for (int tick = 0; tick <= 45; tick++)
        {
            if (tick >= 40)
            {
                rep.Set(10, rep.Players[10].Position - new Vector2(0, 5f / 60), new Vector2(0, -5));
            }
            rep.Step(tick, engaged && tick == 0 ? 1 << 10 : 0);
            Assert.Equal(tick >= commit, rep.Defenders[5].Rule.Kind == CoverageRule.GreenDog);
            Assert.Equal(tick < commit ? 5 : (int?)null, rep.Read(B1).Owner);
            if (rep.Read(B1).NewlyUncovered)
            {
                Assert.Equal(42, tick);
                exposures++;
            }
        }
        Assert.Equal(1, exposures);
    }

    [Fact]
    public void AwarenessChangesReactionDelayButDoesNotRepeatBreakEvents()
    {
        var sharp = new Rep("cover-1", Concept.FlatWheel);
        var slow = new Rep("cover-1", Concept.FlatWheel, nickelAwareness: 0);
        for (int tick = 0; tick <= 50; tick++)
        {
            sharp.Offense(tick);
            slow.Offense(tick);
            sharp.Step(tick);
            slow.Step(tick);
            Assert.Equal(tick == 27, sharp.Read(C2).BrokeThisTick);
            Assert.Equal(sharp.Read(C2), slow.Read(C2));
            if (tick is >= 33 and < 39)
                Assert.True(sharp.Defenders[8].Aim.Y > slow.Defenders[8].Aim.Y);
            else
                Assert.Equal(sharp.Defenders[8].Aim, slow.Defenders[8].Aim);
        }
    }

    [Fact]
    public void HandoffKeepsTheCarrierUntilTheDestinationCanAccept()
    {
        var rep = new Rep("cover-1", Concept.Mesh, edit: doc =>
            WithExchange(doc, 0, new HandOff(8, 10, new RouteRead(C2, RouteCue.Under))));
        for (int tick = 0; tick <= 45; tick++)
        {
            rep.Offense(tick);
            rep.Step(tick, inactive: tick < 34 ? 1 << 21 : 0);
            if (tick == 31) Assert.Equal(CoverageRule.ExchangeDeclined, rep.Defenders[8].Rule.Kind);
            if (tick == 34)
            {
                Assert.Equal(CoverageRule.HandOff, rep.Defenders[8].Rule.Kind);
                Assert.Equal(CoverageRule.HandOff, rep.Defenders[10].Rule.Kind);
            }
            if (tick > 34) Assert.Equal(CoverageRule.Own, rep.Defenders[10].Rule.Kind);
            Assert.Equal(tick < 34 ? 8 : 10, rep.Read(C2).Owner);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BunchSwapKeepsThePointDefenderAndRequiresAClusteredPair(bool bunch)
    {
        var rep = new Rep("cover-1", Concept.Trips,
            edit: doc => WithExchange(doc, 1, new Swap(7, 8, C1, C2, new RouteRead(C2, RouteCue.Under), true)),
            align: points =>
            {
                points[6].Y = bunch ? -8 : -16;
                points[7].Y = -7;
                points[9].Y = -6;
            });
        for (int tick = 0; tick <= 12; tick++)
        {
            rep.Set(7, rep.Players[7].Position + new Vector2(0, 4f / 60), new Vector2(0, 4));
            rep.Step(tick);
            Assert.Equal(bunch && tick == 2, rep.Defenders[7].Rule.Kind == CoverageRule.Swap);
            Assert.Equal(bunch && tick == 2, rep.Defenders[8].Rule.Kind == CoverageRule.Swap);
            Assert.Equal(bunch && tick >= 2 ? 8 : 7, rep.Read(C1).Owner);
            Assert.Equal(bunch && tick >= 2 ? 7 : 8, rep.Read(C2).Owner);
            Assert.Equal(5, rep.Read(C3).Owner);
        }
    }

    public static TheoryData<string> Installs() =>
    [
        "2-man", "cover-0", "cover-1", "cover-1-bracket", "cover-1-robber", "cover-2", "cover-3-cloud",
        "cover-3-match", "cover-3-sky", "cover-6", "fire-zone", "quarters", "tampa-2"
    ];

    // Ticks (0.25 s) a released receiver may stay unowned and outside every reachable zone window.
    private const int ExposureBudgetTicks = 15;

    [Theory]
    [MemberData(nameof(Installs))]
    public void EveryInstallBindsSixConceptsAndBoundsUnclaimedReleases(string install)
    {
        foreach (Concept concept in Enum.GetValues<Concept>())
        {
            var rep = new Rep(install, concept);
            if (concept == Concept.TwoBack)
            {
                // I-form and pistol two-back sets: field-oriented Cover 6 calls the single-receiver field side.
                Assert.Equal(install == "cover-6" ? new Distribution(1, 2, 2) : new Distribution(2, 1, 2),
                    rep.Distribution);
            }
            var exposed = new int[rep.Receivers.Length];
            for (int tick = 0; tick <= 90; tick++)
            {
                rep.Offense(tick);
                rep.Step(tick);
                int owned = 0;
                foreach (DefenderDecision defender in rep.Defenders)
                {
                    Assert.InRange(defender.Movement.Longitudinal, -1, 1);
                    Assert.InRange(defender.Movement.Lateral, -1, 1);
                }
                for (int i = 0; i < rep.Receivers.Length; i++)
                {
                    ReceiverDecision receiver = rep.Receivers[i];
                    if (receiver.Owner is { } slot)
                    {
                        Assert.Equal(0, owned & (1 << slot));
                        owned |= 1 << slot;
                    }
                    if (receiver.Uncovered) exposed[i]++;
                }
                rep.MoveDefense();
            }
            for (int i = 0; i < exposed.Length; i++)
            {
                ReceiverKey key = rep.Receivers[i].Key;
                // Documented teaching costs: the committed 2-Man green-dog (D-077 item 8) and the Tampa pole's checkdown.
                bool accepted = key == B1 && (install, concept) is ("2-man", Concept.Mesh) or
                    ("tampa-2", Concept.Verticals or Concept.Mesh);
                Assert.True(accepted || exposed[i] <= ExposureBudgetTicks,
                    $"{install} {concept} {key}: uncovered {exposed[i]} ticks");
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BunchRotateGivesOutsideTheFirstOutAndInsideTheFirstIn(bool bunch)
    {
        var rep = new Rep("cover-1", Concept.Trips,
            edit: doc => WithExchange(doc, 1, new BunchRotate(7, 8, 5, C1, C2, C3)),
            align: points =>
            {
                points[6].Y = bunch ? -8 : -16;
                points[7].Y = -7;
                points[9].Y = -6;
            });
        int? rotated = null;
        for (int tick = 0; tick <= 30; tick++)
        {
            rep.Set(6, rep.Players[6].Position + new Vector2(1, 4) / 60, new Vector2(1, 4));
            rep.Set(7, rep.Players[7].Position + new Vector2(8, 0) / 60, new Vector2(8, 0));
            rep.Set(9, rep.Players[9].Position + new Vector2(1, -4) / 60, new Vector2(1, -4));
            rep.Step(tick);
            if (rep.Defenders[7].Rule.Kind == CoverageRule.Swap)
            {
                Assert.Null(rotated);
                rotated = tick;
                Assert.Equal(CoverageRule.Swap, rep.Defenders[8].Rule.Kind);
                Assert.Equal(CoverageRule.Swap, rep.Defenders[5].Rule.Kind);
            }
            bool after = rotated.HasValue;
            Assert.Equal(after ? 5 : 7, rep.Read(C1).Owner);
            Assert.Equal(8, rep.Read(C2).Owner);
            Assert.Equal(after ? 7 : 5, rep.Read(C3).Owner);
            rep.MoveDefense();
        }
        Assert.Equal(bunch, rotated.HasValue);
    }

    private static CoverageDocument WithStunt(CoverageDocument doc, int index)
    {
        static Landmark Spot(double depth, double offset) => new(depth, LateralAnchor.Ball, CoverageSide.Call, offset);
        CoverageCheck check = doc.Checks[index];
        check = check with
        {
            Assignments = check.Assignments
                .SetItem(2, new DefenderAssignment(2, new RushLane(CoverageSide.Call, RushGap.Edge, true,
                    [Spot(0.5, 1.2), Spot(-1.3716, 4.1148)])))
                .SetItem(3, new DefenderAssignment(3, new RushLane(CoverageSide.Call, RushGap.B, false,
                    [Spot(-1.3716, 1.8288)]))),
            Stunts = [new Stunt(3, 2, 20)]
        };
        return doc with { Checks = doc.Checks.SetItem(index, check) };
    }

    [Fact]
    public void PairedStuntHoldsTheLooperUntilThePenetratorCrosses()
    {
        var rep = new Rep("cover-1", Concept.Verticals, edit: doc => WithStunt(doc, 0));
        Vector2 jab = default;
        for (int tick = 0; tick <= 60; tick++)
        {
            rep.Step(tick);
            DefenderDecision looper = rep.Defenders[2], penetrator = rep.Defenders[3];
            Assert.Equal(new RuleDecision(CoverageRule.Rush, RelatedSlot: 3, Gap: RushGap.Edge, Contain: true), looper.Rule);
            Assert.Equal(RushGap.B, penetrator.Rule.Gap);
            if (tick == 0) jab = looper.Aim;
            if (tick < 20) Assert.Equal(jab, looper.Aim);
            if (tick == 60) Assert.True(MathF.Abs(looper.Aim.Y) > MathF.Abs(penetrator.Aim.Y) + 2 * Yard ||
                looper.Aim == rep.Players[0].Position, $"{looper.Aim} {penetrator.Aim}");
            rep.MoveDefense();
        }
    }

    [Fact]
    public void StuntAndBunchRotateReadsDoNotAllocate()
    {
        var rep = new Rep("cover-1", Concept.Trips,
            edit: doc => WithExchange(WithStunt(doc, 1), 1, new BunchRotate(7, 8, 5, C1, C2, C3)),
            align: points =>
            {
                points[6].Y = -8;
                points[7].Y = -7;
                points[9].Y = -6;
            });
        for (int tick = 0; tick < 5_000; tick++) rep.Step(tick);
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int tick = 5_000; tick < 6_000; tick++) rep.Step(tick);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - start);
        Assert.Equal(3, rep.Defenders[2].Rule.RelatedSlot);
    }

    [Fact]
    public void LoaderRejectsUnboundedStuntsAndSplitBunchRotations()
    {
        CoverageDocument doc = CoverageLoader.Load(File.ReadAllBytes(InstallPath("cover-1")));
        CoverageCheck check = doc.Checks[1];
        void Rejects(string code, CoverageCheck edited) => Assert.Contains(code, Assert.Throws<InvalidDataException>(() =>
            CoverageLoader.Validate(doc with { Checks = doc.Checks.SetItem(1, edited) })).Message);
        Rejects("InvalidStunt", check with { Stunts = [new Stunt(3, 2, 20)] }); // single-waypoint looper
        Rejects("InvalidStunt", check with { Stunts = [new Stunt(3, 4, 20)] }); // looper is not a rusher
        Rejects("InvalidExchange", check with { Exchanges = [new BunchRotate(7, 8, 6, C1, C2, A1)] });
        Rejects("InvalidExchange", check with { Exchanges = [new BunchRotate(7, 8, 8, C1, C2, C3)] });
        CoverageLoader.Validate(doc with { Checks = doc.Checks.SetItem(1, check with { Exchanges = [new BunchRotate(7, 8, 5, C1, C2, C3)] }) });
    }

    private static CoverageDocument WithExchange(CoverageDocument doc, int index, CoverageExchange exchange) =>
        doc with { Checks = doc.Checks.SetItem(index, doc.Checks[index] with { Exchanges = [exchange] }) };

    [Fact]
    public void InvalidTickIsRejectedAndSteadyStateUsesNoHeapAllocation()
    {
        var rep = new Rep("quarters", Concept.FlatWheel);
        Assert.Throws<ArgumentOutOfRangeException>(() => rep.Step(2));
        for (int tick = 0; tick < 75; tick++)
        {
            rep.Offense(tick);
            rep.Step(tick);
            rep.MoveDefense();
        }
        const int warmupEnd = 20_075;
        for (int tick = 75; tick < warmupEnd; tick++) rep.Step(tick);
        const int samples = 10_000;
        long started = Stopwatch.GetTimestamp();
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int tick = warmupEnd; tick < warmupEnd + samples; tick++) rep.Step(tick);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        double microseconds = Stopwatch.GetElapsedTime(started).TotalMicroseconds / samples;
        output.WriteLine($"Quarters, 22 players, stationary observations after flat-wheel: {microseconds:F2} us/step, {allocated} bytes allocated.");
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void LoaderRejectsDuplicateAndUnknownJsonPropertiesAndDuplicatePrimaryReads()
    {
        byte[] input = File.ReadAllBytes(InstallPath("cover-1"));
        string json = Encoding.UTF8.GetString(input);
        Assert.Throws<JsonException>(() => CoverageLoader.Load(Encoding.UTF8.GetBytes(json.Insert(1, "\"schemaVersion\":2,"))));
        Assert.Throws<JsonException>(() => CoverageLoader.Load(Encoding.UTF8.GetBytes(json.Insert(1, "\"unknown\":2,"))));
        CoverageDocument doc = CoverageLoader.Load(input);
        CoverageCheck check = doc.Checks[0];
        var man = (ManJob)check.Assignments[4].Job;
        var other = (ManJob)check.Assignments[5].Job;
        var duplicate = check with
        {
            Assignments = check.Assignments.SetItem(5, check.Assignments[5] with { Job = other with { Target = man.Target } })
        };
        Assert.Contains("DuplicatePrimaryRead", Assert.Throws<InvalidDataException>(() =>
            CoverageLoader.Validate(doc with { Checks = doc.Checks.SetItem(0, duplicate) })).Message);
    }

    private static string InstallPath(string id) => Path.Combine(AppContext.BaseDirectory, "Coverages", id + ".json");

    private static bool Run(Rep rep, bool requireCovered)
    {
        bool cut = false;
        for (int tick = 0; tick <= 75; tick++)
        {
            rep.Offense(tick);
            rep.Step(tick);
            foreach (DefenderDecision defender in rep.Defenders)
            {
                Assert.InRange(defender.Movement.Longitudinal, -1, 1);
                Assert.InRange(defender.Movement.Lateral, -1, 1);
            }
            int owned = 0;
            foreach (ReceiverDecision receiver in rep.Receivers)
            {
                if (receiver.Owner is { } slot)
                {
                    Assert.Equal(0, owned & (1 << slot));
                    owned |= 1 << slot;
                }
                if (requireCovered)
                    Assert.False(receiver.Uncovered, $"{rep.Document.Id} {rep.Concept} tick {tick}: {receiver}");
            }
            if (tick == 0 && rep.Document.Id == "fire-zone")
            {
                Assert.Equal(new RuleDecision(CoverageRule.PressureReplacement, RelatedSlot: 4), rep.Defenders[0].Rule);
                Assert.Equal(new RuleDecision(CoverageRule.PressureReplacement, RelatedSlot: 8), rep.Defenders[10].Rule);
                Assert.Equal(new EntityId(8), rep.Defenders[10].ReceiverId);
            }
            if (tick == 14 && rep.Concept == Concept.FlatWheel && rep.Document.Id is "cover-3-match" or "quarters")
            {
                Assert.Null(rep.Read(C2).Owner);
                Assert.Equal(8, rep.Read(C2).ZoneHelp);
            }
            if (rep.Document.Id == "cover-1-robber" && rep.Defenders[10].Rule.Action is Drive)
            {
                Assert.NotNull(rep.Defenders[10].Owner);
                Assert.NotEqual(10, rep.Defenders[10].Owner);
                cut = true;
            }
            rep.MoveDefense();
        }
        return cut;
    }

    private sealed class Rep
    {
        private readonly CoveragePlanner _planner;
        private readonly BallSnapshot _ball;
        internal CoverageDocument Document { get; }
        internal Concept Concept { get; }
        internal CoveragePlayer[] Players { get; } = new CoveragePlayer[22];
        internal DefenderDecision[] Defenders { get; } = new DefenderDecision[11];
        internal ReceiverDecision[] Receivers { get; } = new ReceiverDecision[5];

        internal Rep(string install, Concept concept, float los = 0, float cornerAwareness = 1, float nickelAwareness = 1,
            Func<CoverageDocument, CoverageDocument>? edit = null, Action<Vector2[]>? align = null)
        {
            CoverageDocument document = CoverageLoader.Load(File.ReadAllBytes(InstallPath(install)));
            Document = edit?.Invoke(document) ?? document;
            Concept = concept;
            Vector2[] points =
            [
                new(-5, 0), new(0, -2), new(0, -1), new(0, 0), new(0, 1), new(0, 2),
                new(0, -16), new(-0.5f, concept == Concept.BoundaryTrips ? 6.8f : -6.8f),
                new(0, 16), new(0, concept == Concept.Trips ? -3.9f : concept == Concept.BoundaryTrips ? 3.9f : 6.5f),
                new(-4, 0)
            ];
            if (concept == Concept.TwoBack) points[7] = new(-2.5f, 0);
            align?.Invoke(points);
            for (int i = 0; i < Players.Length; i++)
            {
                Set(i, i < points.Length ? points[i] + new Vector2(los, 0) : default, default);
            }
            var geometry = new SnapGeometry(los, 0, -2.6f, 2.6f, AttackDirection.PositiveX);
            EligibleReceiver[] eligibles = Enumerable.Range(0, 5).Select(i =>
                new EligibleReceiver(new EntityId(7 + i), i is 0 or 2 or 3,
                    i == 3 ? PositionRole.TightEnd : PositionRole.Receiver)).ToArray();
            DefenderBinding[] bindings = Enumerable.Range(0, 11).Select(i =>
                new DefenderBinding(new EntityId(12 + i), i == 7 ? cornerAwareness : i == 8 ? nickelAwareness : 1)).ToArray();
            _planner = CoveragePlanner.Bind(Document, CoverageFormat.Pro11, Document.Applicability.Ruleset, 0,
                geometry, Players, new EntityId(1), eligibles, bindings);

            var field = new CoverageField(Document, geometry, _planner.CallSide);
            CoverageCheck check = Document.Checks.Single(c => c.Distribution == _planner.Distribution);
            for (int i = 0; i < bindings.Length; i++)
            {
                Vector2 spot = check.Assignments[i].Job switch
                {
                    ZoneJob zone => field.ZoneSpot(zone),
                    RushLane rush => field.AtDepth(0.8f, field.Landmark(rush.Path[0], false).Y),
                    SpyJob spy => field.Landmark(spy.Landmark, true),
                    ManJob man => ManSpot(man),
                    _ => throw new InvalidOperationException()
                };
                Set(i + 11, spot, default);
            }
            _ball = new BallSnapshot(new FootballId(1), BallPhase.Preparing, new PlayerId(1),
                new Vector3(Players[0].Position, 1), Vector3.Zero, Quaternion.Identity, Vector3.Zero);

            Vector2 ManSpot(ManJob man)
            {
                Vector2 target = Players[_planner.ReceiverId(man.Target)!.Value.Value - 1].Position;
                return field.AtDepth(field.Depth(target) + (float)man.CushionMeters, target.Y);
            }
        }

        internal void Set(int i, Vector2 position, Vector2 velocity, double heading = 0)
        {
            var snapshot = new PlayerSnapshot(new EntityId(i + 1), new PlayerId(i + 1), new TeamId(i < 11 ? 1 : 2),
                new Vector3(position, 0), new Vector3(velocity, 0), heading);
            Players[i] = new CoveragePlayer(snapshot, Physical.MaxSprintSpeedMetersPerSecond);
        }

        internal Distribution Distribution => _planner.Distribution;
        internal ReceiverDecision Read(ReceiverKey key) => Receivers.Single(r => r.Key == key);
        internal void Step(int tick, int protecting = 0, int inactive = 0) =>
            _planner.Step(tick, Players, new CoverageSignals(_ball, PlayRead.Pass, inactive, protecting), Defenders, Receivers);

        internal void MoveDefense()
        {
            for (int i = 0; i < Defenders.Length; i++)
            {
                ref CoveragePlayer player = ref Players[i + 11];
                player = player with
                {
                    Snapshot = PlayerLocomotion.Advance(player.Snapshot, Defenders[i].Movement, Physical, Dt, new Vector2(80, 40))
                };
            }
        }

        internal void Offense(int tick)
        {
            for (int i = 6; i <= 10; i++)
            {
                Vector2 velocity = (Concept, i, tick) switch
                {
                    (Concept.TwoBack, 7, >= 6) => new(1.4f, 6.5f),
                    (Concept.TwoBack, 10, >= 30) => new(3.5f, -5.5f),
                    (Concept.TwoBack, 10, _) => default,
                    (Concept.Mesh, 7, >= 9) => new(1.3f, 8),
                    (Concept.Mesh, 9, >= 9) => new(1.3f, -8),
                    (Concept.FlatWheel, 7, <= 24) => new(1.2f, -8),
                    (Concept.Trips or Concept.BoundaryTrips, 10, _) => new(2.3f, 4.8f),
                    (Concept.Mesh, 10, >= 45) or (Concept.Verticals, 10, >= 25) => new(2.5f, -3.6f),
                    (_, <= 9, _) => new(8.8f, 0),
                    _ => default
                };
                Set(i, Players[i].Position + (tick == 0 ? default : velocity / 60), velocity);
            }
        }
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Tests.IntelligencePlaybook;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.IntelligencePlay;

/// <summary>
/// Play-action evidence: the quarterback and back ride a visible mesh with no ball transfer, the back carries the
/// fake out and then protects or releases, and second-level defenders flow toward the line on the fake more than
/// they do against the same play run as a straight dropback.
/// </summary>
public sealed class PlayActionFakeTests(ITestOutputHelper output)
{
    private const int MaximumTicks = 700;
    private const ulong Seed = 42;
    private const float MeshContactMeters = 1.25f;
    private const int BiteWindowStartTick = 30;
    private const int BiteWindowEndTick = 90;
    private const float MinimumBiteMeters = 0.5f;

    public static TheoryData<string> FakePlays => new()
    {
        "singleback-play-action",
        "strong-i-play-action-post",
        "pistol-boot-flood",
        "pistol-offset-boot-corner",
        "shotgun-pa-glance",
        "pistol-pa-crossers",
        "i-form-pa-shot",
        "singleback-pa-boot",
        "singleback-pa-sail"
    };

    public static TheoryData<string, PlayConcept> NewPlays => new()
    {
        { "shotgun-pa-glance", PlayConcept.PlayAction },
        { "pistol-pa-crossers", PlayConcept.PlayAction },
        { "i-form-pa-shot", PlayConcept.PlayAction },
        { "singleback-pa-boot", PlayConcept.Bootleg },
        { "singleback-pa-sail", PlayConcept.PlayAction }
    };

    [Theory]
    [MemberData(nameof(FakePlays))]
    public void FakeRidesTheMeshWithoutTransferringTheBall(string offenseId)
    {
        PlayDefinition offense = LoadOffense(offenseId);
        Observation rep = Run(Options(offense, LoadDefense("cover3"), diagnostics: true));
        int sell = PlayActionFake.SellTicks(offense);
        int fakeWindow = sell + PlayActionFake.CarryOutTicks;
        Vector2 mesh = PlayActionFake.MeshPoint(offense);

        Assert.DoesNotContain(rep.Events, static fact => fact.Kind == SimulationEventKind.HandoffCompleted);
        int release = rep.FindEventTick(SimulationEventKind.PassReleased);
        int lastHeld = release >= 0 ? release : rep.Snapshots.Count - 1;
        for (int tick = 0; tick < lastHeld; tick++)
        {
            Assert.Equal(1, rep.Snapshots[tick].Passing!.Ball.Owner?.Value);
        }

        float closest = float.MaxValue;
        float deepestCarry = float.MinValue;
        for (int tick = 1; tick <= fakeWindow && tick < rep.Snapshots.Count; tick++)
        {
            Vector2 qb = Planar(rep.Snapshots[tick].Players[0]);
            Vector2 back = Planar(rep.Snapshots[tick].Players[1]);
            closest = MathF.Min(closest, Vector2.Distance(qb, back));
            deepestCarry = MathF.Max(deepestCarry, back.X);
        }

        int quarterbackFake = rep.CountDiagnostic(1, DecisionReason.PlayActionFake) +
            rep.CountDiagnostic(1, DecisionReason.BootlegFake);
        int backMesh = rep.CountDiagnostic(2, DecisionReason.HandoffMesh);
        output.WriteLine(
            $"{offenseId}: sell={sell} closest={closest:F2} carry={deepestCarry:F2} mesh=({mesh.X:F2},{mesh.Y:F2}) " +
            $"qbFake={quarterbackFake} backMesh={backMesh} release={release}");

        Assert.True(closest <= MeshContactMeters,
            $"{offenseId}: the back never reached the quarterback at the mesh (closest {closest:F2} m).");
        Assert.True(quarterbackFake >= sell - 2, $"{offenseId}: the quarterback sold the fake for {quarterbackFake} ticks.");
        Assert.True(backMesh > 0, $"{offenseId}: the back never rode the mesh.");
        Assert.True(deepestCarry >= mesh.X + 1f,
            $"{offenseId}: the back stopped at the mesh instead of carrying the fake out (deepest {deepestCarry:F2}).");
    }

    [Theory]
    [MemberData(nameof(FakePlays))]
    public void FakeBackCarriesOutThenProtectsOrReleases(string offenseId)
    {
        PlayDefinition offense = LoadOffense(offenseId);
        Observation rep = Run(Options(offense, LoadDefense("cover2"), diagnostics: true));
        int after = PlayActionFake.SellTicks(offense) + PlayActionFake.CarryOutTicks;
        int protectOrRelease = 0;
        for (int tick = after; tick < rep.Snapshots.Count; tick++)
        {
            DecisionReason? reason = rep.Reason(tick, 2);
            if (reason is DecisionReason.BlitzPickup or DecisionReason.CheckReleaseFlat)
            {
                protectOrRelease++;
            }
        }

        Assert.True(after < rep.Snapshots.Count, $"{offenseId}: the rep ended during the fake.");
        Assert.True(protectOrRelease > 0, $"{offenseId}: the back never protected or released after the fake.");
    }

    [Theory]
    [InlineData("singleback-play-action", "cover3")]
    [InlineData("strong-i-play-action-post", "cover2")]
    [InlineData("shotgun-pa-glance", "cover3")]
    [InlineData("i-form-pa-shot", "cover2")]
    [InlineData("singleback-pa-sail", "cover3")]
    public void SecondLevelDefendersFlowTowardTheLineOnTheFake(string offenseId, string defenseId)
    {
        PlayDefinition fake = LoadOffense(offenseId);
        PlayDefinition dropback = fake with
        {
            Concept = PlayConcept.Standard,
            Assignments = [.. fake.Assignments.Select(static assignment => assignment.Slot == 1
                ? new PlayAssignment(1, AssignmentKind.CheckRelease, Route: RouteKind.Flat, DepthMeters: 2)
                : assignment)]
        };
        PlayDefinition defense = LoadDefense(defenseId);
        int[] linebackers = [.. defense.Slots.Where(static slot => slot.Role == PositionRole.Linebacker)
            .Select(static slot => slot.Slot)];
        Assert.NotEmpty(linebackers);

        Observation fakeRep = Run(Options(fake, defense, diagnostics: true));
        Observation dropbackRep = Run(Options(dropback, defense, diagnostics: false));
        float fakeDepth = MeanDepth(fakeRep, linebackers);
        float dropbackDepth = MeanDepth(dropbackRep, linebackers);
        int fits = linebackers.Sum(slot => fakeRep.CountDiagnostic(12 + slot, DecisionReason.RunGapFit));
        output.WriteLine($"{offenseId} vs {defenseId}: LB depth fake={fakeDepth:F2} dropback={dropbackDepth:F2} fits={fits}");

        Assert.True(fits > 0, $"{offenseId}: no linebacker read the run action.");
        Assert.True(fakeDepth <= dropbackDepth - MinimumBiteMeters,
            $"{offenseId} vs {defenseId}: linebackers sat at {fakeDepth:F2} m on the fake and " +
            $"{dropbackDepth:F2} m on the dropback.");
    }

    [Fact]
    public void RunActionReadWindowShrinksWithAwarenessAndDifficulty()
    {
        PlayerIntelligenceProfile linebacker = PlayerIntelligenceProfile.Reference with { Awareness = 0.78f };
        int rookie = DefenseCoordination.RunActionReadEndTick(AiDifficultyProfile.Rookie.Apply(linebacker));
        int pro = DefenseCoordination.RunActionReadEndTick(AiDifficultyProfile.Pro.Apply(linebacker));
        int legend = DefenseCoordination.RunActionReadEndTick(AiDifficultyProfile.Legend.Apply(linebacker));
        output.WriteLine($"read window end ticks: rookie={rookie} pro={pro} legend={legend}");

        Assert.True(rookie > pro && pro > legend, $"rookie={rookie} pro={pro} legend={legend}");
        Assert.InRange(legend, 40, 100);
        Assert.InRange(rookie, 40, 100);
    }

    [Fact]
    public void PlayActionRepIsDeterministic()
    {
        PlayOptions options = Options(LoadOffense("shotgun-pa-glance"), LoadDefense("cover3"), diagnostics: true);
        Observation first = Run(options);
        Observation second = Run(options);

        Assert.Equal(first.Hashes, second.Hashes);
    }

    [Theory]
    [MemberData(nameof(NewPlays))]
    public void NewPlayActionPlaysLoadIntoTheScrimmageCatalog(string offenseId, PlayConcept concept)
    {
        PlayDefinition play = LoadOffense(offenseId);
        Assert.Equal(PlayKind.Pass, play.Kind);
        Assert.Equal(concept, play.Concept);
        Assert.Contains(play.Assignments, static assignment => assignment.Slot == 1 && assignment.Kind == AssignmentKind.Carry);

        (var offense, _) = ExhibitionFactory.LoadScrimmagePlaybooks(PlaybookTestSupport.PlaysDirectory);
        Assert.Contains(offense, candidate => candidate.Id == offenseId);
    }

    private static float MeanDepth(Observation rep, int[] slots)
    {
        float sum = 0f;
        int count = 0;
        for (int tick = BiteWindowStartTick; tick <= BiteWindowEndTick && tick < rep.Snapshots.Count; tick++)
        {
            foreach (int slot in slots)
            {
                sum += rep.Snapshots[tick].Players[11 + slot].PositionMeters.X;
                count++;
            }
        }

        return count == 0 ? float.NaN : sum / count;
    }

    private static PlayOptions Options(PlayDefinition offense, PlayDefinition defense, bool diagnostics) =>
        new(offense, defense, defense.Shell ?? CoverageShell.Cover3, Seed, IncludeDecisionDiagnostics: diagnostics);

    private static PlayDefinition LoadOffense(string id) =>
        PlaybookLoader.LoadOffenseFile(Path.Combine(PlaybookTestSupport.PlaysDirectory, id + ".offense.json"));

    private static PlayDefinition LoadDefense(string id) =>
        PlaybookLoader.LoadFile(Path.Combine(PlaybookTestSupport.PlaysDirectory, id + ".defense.json"));

    private static Vector2 Planar(PlayerSnapshot player) => new(player.PositionMeters.X, player.PositionMeters.Y);

    private static Observation Run(PlayOptions options)
    {
        using MatchRunner runner = PlayDrill.Create(options);
        var snapshots = new List<MatchSnapshot> { runner.Snapshot };
        var events = new List<SimulationEvent>();
        var hashes = new List<string> { runner.ComputeStateHash() };
        for (int tick = 0; tick < MaximumTicks; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            snapshots.Add(step.Snapshot);
            events.AddRange(step.Events);
            hashes.Add(runner.ComputeStateHash());
            if (step.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        return new Observation(snapshots, events, hashes);
    }

    private sealed record Observation(
        IReadOnlyList<MatchSnapshot> Snapshots,
        IReadOnlyList<SimulationEvent> Events,
        IReadOnlyList<string> Hashes)
    {
        internal int FindEventTick(SimulationEventKind kind)
        {
            foreach (SimulationEvent fact in Events)
            {
                if (fact.Kind == kind)
                {
                    return (int)fact.Tick.Value;
                }
            }

            return -1;
        }

        internal DecisionReason? Reason(int tick, int playerId)
        {
            IReadOnlyList<PlayerDecisionDiagnostic>? diagnostics = Snapshots[tick].Intelligence?.Diagnostics;
            if (diagnostics is null)
            {
                return null;
            }

            foreach (PlayerDecisionDiagnostic diagnostic in diagnostics)
            {
                if (diagnostic.Player.Value == playerId)
                {
                    return diagnostic.Reason;
                }
            }

            return null;
        }

        internal int CountDiagnostic(int playerId, DecisionReason reason)
        {
            int count = 0;
            for (int tick = 0; tick < Snapshots.Count; tick++)
            {
                if (Reason(tick, playerId) == reason)
                {
                    count++;
                }
            }

            return count;
        }
    }
}

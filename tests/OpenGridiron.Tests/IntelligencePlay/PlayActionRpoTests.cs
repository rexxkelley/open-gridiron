// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.IntelligencePlaybook;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlay;

/// <summary>
/// S11 play-action, bootleg and run-pass option evidence. The concepts are original content built from the
/// schema-v1 run, fake and pass timing, and every branch is committed by the authoritative play runtime.
/// </summary>
public sealed class PlayActionRpoTests
{
    private const string PlayActionId = "singleback-play-action";
    private const string BootId = "pistol-boot-flood";
    private const string RpoId = "shotgun-bubble-rpo";
    private const int MaximumTicks = 700;
    private const ulong GiveSeed = 42;
    private const ulong ThrowSeed = 43;
    private const ulong KeepSeed = 50;

    public static TheoryData<string> NewConceptFiles => new()
    {
        PlayActionId + ".offense.json",
        BootId + ".offense.json",
        RpoId + ".offense.json"
    };

    [Theory]
    [MemberData(nameof(NewConceptFiles))]
    public void NewConceptDocumentLoadsAndReportsCoherentReadMetadata(string fileName)
    {
        PlayDefinition play = PlaybookLoader.LoadOffenseFile(
            Path.Combine(PlaybookTestSupport.PlaysDirectory, fileName));

        Assert.Equal(11, play.Slots.Count);
        Assert.Equal(11, play.Assignments.Count);
        Assert.Equal(5, play.Slots.Count(static slot => AlignmentValidator.IsLineman(slot.Role)));
        Assert.Contains(play.Assignments, static assignment => assignment.Kind == AssignmentKind.Carry);
        Assert.Contains(play.Assignments, static assignment => assignment.Kind == AssignmentKind.PassRoute);

        PlayAssignment quarterback = play.Assignments.Single(static assignment => assignment.Slot == 0);
        Assert.Equal(AssignmentKind.PassRoute, quarterback.Kind);

        switch (play.Id)
        {
            case PlayActionId:
                Assert.Equal(PlayKind.Pass, play.Kind);
                Assert.Equal(PlayConcept.PlayAction, play.Concept);
                Assert.Equal(-1, play.ReadTargetSlot);
                Assert.Equal(AssignmentKind.Carry, play.Assignments.Single(static a => a.Slot == 1).Kind);
                Assert.Equal(5, play.Assignments.Count(static a => a.Kind == AssignmentKind.PassProtect));
                break;
            case BootId:
                Assert.Equal(PlayKind.Pass, play.Kind);
                Assert.Equal(PlayConcept.Bootleg, play.Concept);
                Assert.Equal(-1, play.ReadTargetSlot);
                Assert.Equal(AssignmentKind.Carry, play.Assignments.Single(static a => a.Slot == 1).Kind);
                Assert.Equal(5, play.Assignments.Count(static a => a.Kind == AssignmentKind.PassProtect));
                break;
            case RpoId:
                Assert.Equal(PlayKind.Run, play.Kind);
                Assert.Equal(PlayConcept.RunPassOption, play.Concept);
                Assert.Equal(5, play.ReadTargetSlot);
                int readTarget = play.ReadTargetSlot;
                PlaySlot readSlot = play.Slots.Single(slot => slot.Slot == readTarget);
                Assert.True(readSlot.Eligible);
                Assert.Equal(AssignmentKind.PassRoute, play.Assignments.Single(a => a.Slot == readTarget).Kind);
                Assert.Equal(AssignmentKind.Carry, play.Assignments.Single(static a => a.Slot == 1).Kind);
                Assert.Equal(5, play.Assignments.Count(static a => a.Kind == AssignmentKind.RunBlock));
                break;
            default:
                throw new InvalidOperationException($"Unknown concept fixture {play.Id}.");
        }
    }

    [Theory]
    [MemberData(nameof(NewConceptFiles))]
    public void NewConceptPreSnapAlignmentComesFromTheAuthoredPlay(string fileName)
    {
        PlayDefinition offense = PlaybookLoader.LoadOffenseFile(
            Path.Combine(PlaybookTestSupport.PlaysDirectory, fileName));
        var options = new PlayOptions(offense, LoadDefense("cover2"), CoverageShell.Cover2, Seed: 7);
        using MatchRunner runner = PlayDrill.Create(options);

        MatchSnapshot snap = runner.Snapshot;
        Assert.Equal(22, snap.Players.Count);
        Assert.Equal(DecisionTrace.None, snap.Intelligence!.BallDecision);
        for (int slot = 0; slot < offense.Slots.Count; slot++)
        {
            PlaySlot authored = offense.Slots.Single(candidate => candidate.Slot == slot);
            PlayerSnapshot player = snap.Players[slot];
            Assert.Equal(authored.AlignmentMeters.X, player.PositionMeters.X, 4);
            Assert.Equal(authored.AlignmentMeters.Y, player.PositionMeters.Y, 4);
            Assert.Equal(0f, player.PositionMeters.Z, 4);

            PlayerAssignmentSnapshot row = snap.Intelligence.Players[slot];
            PlayAssignment assignment = offense.Assignments.Single(candidate => candidate.Slot == slot);
            Assert.Equal(assignment.Kind, row.Kind);
            Assert.Equal(assignment.Route, row.Route);
            Assert.Equal(assignment.DepthMeters, row.DepthMeters);
        }
    }

    [Theory]
    [MemberData(nameof(NewConceptFiles))]
    public void NewConceptSnapsLegallyOnTheFullField(string fileName)
    {
        PlayDefinition offense = PlaybookLoader.LoadOffenseFile(
            Path.Combine(PlaybookTestSupport.PlaysDirectory, fileName));
        const float lineOfScrimmage = 9f;
        var options = new PlayOptions(offense, LoadDefense("cover2"), CoverageShell.Cover2, Seed: 7,
            LineOfScrimmageXMeters: lineOfScrimmage, AttackSign: 1, FullField: true);
        using MatchRunner runner = PlayDrill.Create(options);

        Assert.Empty(AlignmentValidator.Inspect(
            runner.Snapshot, offense, lineOfScrimmage, 1, TeamSide.Home, new SimulationTick(1)));
    }

    [Fact]
    public void ExhibitionCatalogLoadsTheNewConceptsAndKeepsExistingIds()
    {
        (var offense, var defense) = ExhibitionFactory.LoadScrimmagePlaybooks(PlaybookTestSupport.PlaysDirectory);
        string[] offenseIds = [.. offense.Select(static play => play.Id)];
        string[] defenseIds = [.. defense.Select(static play => play.Id)];

        Assert.Contains(PlayActionId, offenseIds);
        Assert.Contains(BootId, offenseIds);
        Assert.Contains(RpoId, offenseIds);
        Assert.Contains("shotgun-slants", offenseIds);
        Assert.Contains("singleback-dive", offenseIds);
        Assert.Contains("empty-choice", offenseIds);
        Assert.Contains("cover1", defenseIds);
        Assert.Contains("cover2", defenseIds);
        Assert.Contains("cover3", defenseIds);
        Assert.Equal(offenseIds.Length + defenseIds.Length,
            offenseIds.Concat(defenseIds).Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("cover1", GiveSeed, DecisionTrace.Handoff, 2)]
    [InlineData("cover1", ThrowSeed, DecisionTrace.Throw, 6)]
    [InlineData(RpoTrapId, KeepSeed, DecisionTrace.Carry, 1)]
    public void SeededRunPassOptionCommitsTheExpectedBranch(
        string defenseId, ulong seed, DecisionTrace expectedDecision, int expectedOwner)
    {
        PlayOptions options = Options(RpoId, defenseId, seed);
        Observation rep = Run(options);

        Assert.True(rep.Ended, $"{RpoId}/{defenseId} seed={seed} did not reach a terminal rep.");
        Assert.Equal(expectedDecision, rep.FinalDecision);
        Assert.Equal(new PlayerId(expectedOwner), rep.Final.Passing!.Ball.Owner);
    }

    [Fact]
    public void RunPassOptionGiveHandsTheBallToTheBack()
    {
        Observation rep = Run(Options(RpoId, "cover1", GiveSeed));

        int handoff = rep.FindEventTick(SimulationEventKind.HandoffCompleted);
        Assert.True(handoff >= 0, "The give branch never completed a handoff.");
        Assert.DoesNotContain(rep.Events, static fact => fact.Kind == SimulationEventKind.PassReleased);

        MatchSnapshot after = rep.Snapshots[handoff + 1];
        Assert.Equal(new PlayerId(2), after.Passing!.Ball.Owner);
        Assert.Equal(BallPhase.Possessed, after.Passing.Ball.Phase);
        Assert.Equal(DecisionTrace.Handoff, after.Intelligence!.BallDecision);
    }

    [Fact]
    public void RunPassOptionThrowLeavesTheQuarterbackAndFindsTheAuthoredTarget()
    {
        Observation rep = Run(Options(RpoId, "cover1", ThrowSeed));

        int preparation = rep.FindEventTick(SimulationEventKind.PassPreparing);
        int release = rep.FindEventTick(SimulationEventKind.PassReleased);
        Assert.True(preparation >= 0 && release >= 0, "The throw branch never released a pass.");
        Assert.DoesNotContain(rep.Events, static fact => fact.Kind == SimulationEventKind.HandoffCompleted);
        Assert.Equal(DecisionTrace.Throw, rep.FinalDecision);

        MatchSnapshot before = rep.Snapshots[preparation];
        Assert.Equal(new PlayerId(1), before.Passing!.Ball.Owner);
        ForwardPassState passState = ForwardPassEligibility.Evaluate(rep.Options, before);
        Assert.True(passState.CanThrowForwardPass,
            $"reason={passState.Reason} phase={before.Passing!.Ball.Phase} decision={before.Intelligence?.BallDecision}");
        Assert.True(before.Players[0].PositionMeters.X < 0f,
            "The run-pass option threw from beyond the line of scrimmage.");

        MatchSnapshot after = rep.Snapshots[release + 1];
        Assert.Equal(BallPhase.InFlight, after.Passing!.Ball.Phase);
        Assert.Null(after.Passing.Ball.Owner);
        Assert.Equal(new PlayerId(6), after.Passing.Diagnostics.Target);
    }

    [Fact]
    public void RunPassOptionKeepPullsTheBallAndRunsForTheQuarterback()
    {
        Observation rep = Run(Options(RpoId, RpoTrapId, KeepSeed));

        Assert.True(rep.ContainsDecision(DecisionTrace.Carry), "The keep branch never committed a carry.");
        Assert.DoesNotContain(rep.Events, static fact => fact.Kind == SimulationEventKind.HandoffCompleted);
        Assert.DoesNotContain(rep.Events, static fact => fact.Kind == SimulationEventKind.PassReleased);
        Assert.Contains(rep.Events,
            static fact => fact.Kind == SimulationEventKind.CarrierDowned && fact.PlayerId.Value == 1);

        int crossing = rep.FirstSnapshotIndex(static snapshot =>
            snapshot.Intelligence?.BallDecision == DecisionTrace.Carry &&
            snapshot.Players[0].PositionMeters.X > 0.25f);
        Assert.True(crossing >= 0, "The quarterback keep never crossed the line of scrimmage.");
        Assert.Equal(new PlayerId(1), rep.Snapshots[crossing].Passing!.Ball.Owner);
    }

    [Fact]
    public void PlayActionSellsTheFakeHandoffBeforeReleasingALegalPass()
    {
        PlayOptions options = Options(PlayActionId, "cover2", GiveSeed, diagnostics: true);
        Observation rep = Run(options);

        Assert.DoesNotContain(rep.Events, static fact => fact.Kind == SimulationEventKind.HandoffCompleted);
        int fakeTicks = rep.CountDiagnostic(1, DecisionReason.PlayActionFake);
        Assert.True(fakeTicks >= 10, $"The play-action fake lasted only {fakeTicks} diagnostic ticks.");
        int preparation = rep.FindEventTick(SimulationEventKind.PassPreparing);
        int release = rep.FindEventTick(SimulationEventKind.PassReleased);
        Assert.True(preparation >= 0 && release >= 0, "The play action never released a pass.");
        Assert.True(release > 20, $"The play action released before the fake developed at tick {release}.");

        MatchSnapshot before = rep.Snapshots[preparation];
        Assert.True(ForwardPassEligibility.CanThrowForwardPass(rep.Options, before));
        Assert.True(before.Players[0].PositionMeters.X < 0f);
        Assert.Equal(DecisionTrace.Throw, rep.FinalDecision);
    }

    [Fact]
    public void BootlegRollsOutsideThePocketAndThrowsALegalPass()
    {
        Observation rep = Run(Options(BootId, "cover2", GiveSeed, diagnostics: true));

        Assert.DoesNotContain(rep.Events, static fact => fact.Kind == SimulationEventKind.HandoffCompleted);
        Assert.True(rep.CountDiagnostic(1, DecisionReason.BootlegFake) >= 5,
            "The bootleg never sold the fake handoff.");
        int preparation = rep.FindEventTick(SimulationEventKind.PassPreparing);
        int release = rep.FindEventTick(SimulationEventKind.PassReleased);
        Assert.True(preparation >= 0 && release >= 0, "The bootleg never released a pass.");

        MatchSnapshot before = rep.Snapshots[preparation];
        Assert.True(ForwardPassEligibility.CanThrowForwardPass(rep.Options, before));
        Assert.True(before.Players[0].PositionMeters.X < 0f);
        Assert.True(before.Players[0].PositionMeters.Y < -1.5f,
            $"The bootleg did not roll outside the pocket: Y={before.Players[0].PositionMeters.Y:F2}.");
        Assert.Equal(DecisionTrace.Throw, rep.FinalDecision);
    }

    [Theory]
    [InlineData(PlayActionId, 1)]
    [InlineData("strong-i-play-action-post", -1)]
    [InlineData("singleback-pa-boot", 1)]
    public void AiFacesDownfieldBeforeThrowingAfterTheFake(string playId, int attackSign)
    {
        PlayOptions options = Options(playId, "cover2", GiveSeed) with
        {
            AttackSign = attackSign,
            FullField = true
        };
        Observation rep = Run(options);

        int preparation = rep.FindEventTick(SimulationEventKind.PassPreparing);
        int release = rep.FindEventTick(SimulationEventKind.PassReleased);
        Assert.True(preparation >= 0 && release >= 0, "The quarterback never released a pass after the fake.");

        PlayerSnapshot beforeWindup = rep.Snapshots[preparation].Players[0];
        PlayerSnapshot atRelease = rep.Snapshots[release + 1].Players[0];
        Assert.True(attackSign * Math.Cos(beforeWindup.HeadingRadians) >= 0.5,
            $"The quarterback began the pass facing {beforeWindup.HeadingRadians:F2} rad (attack sign {attackSign}).");
        Assert.True(attackSign * Math.Cos(atRelease.HeadingRadians) >= 0.5,
            $"The quarterback released facing {atRelease.HeadingRadians:F2} rad (attack sign {attackSign}).");
    }

    [Fact]
    public void BootlegCommittedKeepPlansTheQuarterbackCarry()
    {
        PlayDefinition offense = LoadOffense(BootId);
        var options = new PlayOptions(offense, LoadDefense("cover2"), CoverageShell.Cover2, Seed: 42);
        using MatchRunner runner = PlayDrill.Create(options);
        RoleAbilityProfiles.ResolvedRoster resolved = RoleAbilityProfiles.Resolve(options);
        PlayIntent intent = OffenseCoordination.PlanBootleg(
            offense,
            runner.Snapshot,
            runner.Snapshot.Players[0],
            tick: 130,
            PlayerIntelligenceProfile.Reference,
            resolved.Physicals,
            new int[22],
            keepCommitted: true,
            out DecisionTrace decision,
            out PlayerDecisionDiagnostic diagnostic);

        Assert.Equal(DecisionTrace.Carry, decision);
        Assert.Equal(DecisionReason.BootKeep, diagnostic.Reason);
        Assert.True(intent.Move.Longitudinal > 0f, "The bootleg keep did not drive the quarterback forward.");
    }

    [Theory]
    [InlineData("cover1", GiveSeed)]
    [InlineData("cover1", ThrowSeed)]
    [InlineData(RpoTrapId, KeepSeed)]
    public void SeededRunPassOptionIsDeterministicInDecisionEventsAndHashes(string defenseId, ulong seed)
    {
        PlayOptions options = Options(RpoId, defenseId, seed);
        Observation first = Run(options);
        Observation second = Run(options);

        Assert.Equal(first.FinalDecision, second.FinalDecision);
        Assert.Equal(first.Hashes, second.Hashes);
        Assert.Equal(Describe(first.Events), Describe(second.Events));
    }

    [Fact]
    public void ConceptPlayOptionsRoundTripThroughJsonWithTheSameContentDigest()
    {
        var options = new JsonSerializerOptions
        {
            IncludeFields = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectRequiredConstructorParameters = true
        };
        var practice = new PlayOptions(LoadOffense(RpoId), LoadDefense("cover2"), CoverageShell.Cover2, Seed: 42);
        string json = JsonSerializer.Serialize(practice, options);
        Assert.Contains("\"readTargetSlot\":5", json, StringComparison.Ordinal);

        PlayOptions restored = Assert.IsType<PlayOptions>(JsonSerializer.Deserialize<PlayOptions>(json, options));
        Assert.Equal(PlayConcept.RunPassOption, restored.Offense.Concept);
        Assert.Equal(5, restored.Offense.ReadTargetSlot);
        Assert.Equal(PlayDrill.ContentDigest(practice), PlayDrill.ContentDigest(restored));
    }

    [Fact]
    public void ConceptsDoNotChangeExistingPlayDefaults()
    {
        foreach (string id in new[] { "shotgun-slants", "shotgun-verticals", "singleback-dive", "empty-choice" })
        {
            PlayDefinition play = LoadOffense(id);
            Assert.Equal(PlayConcept.Standard, play.Concept);
            Assert.Equal(-1, play.ReadTargetSlot);
        }
    }

    private const string RpoTrapId = "rpo-trap";

    private static PlayDefinition? trapDefense;

    private static PlayOptions Options(string offenseId, string defenseId, ulong seed, bool diagnostics = false) =>
        new(LoadOffense(offenseId),
            defenseId == RpoTrapId ? TrapDefense() : LoadDefense(defenseId),
            CoverageShell.Man, seed, IncludeDecisionDiagnostics: diagnostics);

    private static PlayDefinition LoadOffense(string id) =>
        PlaybookLoader.LoadOffenseFile(Path.Combine(PlaybookTestSupport.PlaysDirectory, id + ".offense.json"));

    private static PlayDefinition LoadDefense(string id) =>
        PlaybookLoader.LoadFile(Path.Combine(PlaybookTestSupport.PlaysDirectory, id + ".defense.json"));

    /// <summary>
    /// Original test-only coverage call: two second-level defenders fit the inside lane while a corner sits on the
    /// bubble. It makes both conflict answers unavailable so the quarterback keeper is exercised deterministically.
    /// </summary>
    private static PlayDefinition TrapDefense()
    {
        if (trapDefense is not null)
        {
            return trapDefense;
        }

        trapDefense = new PlayDefinition(
            RpoTrapId,
            1,
            "RPO Trap",
            false,
            [
                new PlaySlot(0, PositionRole.End, new Vector2(1f, -3.4f), false),
                new PlaySlot(1, PositionRole.DefensiveTackle, new Vector2(1f, -1.1f), false),
                new PlaySlot(2, PositionRole.DefensiveTackle, new Vector2(1f, 1.1f), false),
                new PlaySlot(3, PositionRole.End, new Vector2(1f, 3.4f), false),
                new PlaySlot(4, PositionRole.Linebacker, new Vector2(1.8f, 0.8f), false),
                new PlaySlot(5, PositionRole.Linebacker, new Vector2(1.6f, 0f), false),
                new PlaySlot(6, PositionRole.Cornerback, new Vector2(0.6f, -8.5f), false),
                new PlaySlot(7, PositionRole.Cornerback, new Vector2(5f, 17f), false),
                new PlaySlot(8, PositionRole.Cornerback, new Vector2(5f, -17f), false),
                new PlaySlot(9, PositionRole.Safety, new Vector2(8f, -2f), false),
                new PlaySlot(10, PositionRole.Safety, new Vector2(14f, 0f), false)
            ],
            [
                new PlayAssignment(0, AssignmentKind.Rush),
                new PlayAssignment(1, AssignmentKind.Rush),
                new PlayAssignment(2, AssignmentKind.Rush),
                new PlayAssignment(3, AssignmentKind.Rush),
                new PlayAssignment(4, AssignmentKind.ManCover, TargetSlot: 1),
                new PlayAssignment(5, AssignmentKind.ManCover, TargetSlot: 1),
                new PlayAssignment(6, AssignmentKind.ManCover, TargetSlot: 5),
                new PlayAssignment(7, AssignmentKind.ManCover, TargetSlot: 3),
                new PlayAssignment(8, AssignmentKind.ManCover, TargetSlot: 2),
                new PlayAssignment(9, AssignmentKind.ZoneCover, ZoneCenter: new Vector2(8f, -2f), DepthMeters: 8f),
                new PlayAssignment(10, AssignmentKind.ZoneCover, ZoneCenter: new Vector2(14f, 0f), DepthMeters: 18f)
            ],
            Shell: CoverageShell.Man);
        return trapDefense;
    }

    private static Observation Run(PlayOptions options)
    {
        using MatchRunner runner = PlayDrill.Create(options);
        var snapshots = new List<MatchSnapshot> { runner.Snapshot };
        var tickEvents = new List<IReadOnlyList<SimulationEvent>>();
        var events = new List<SimulationEvent>();
        var hashes = new List<string> { runner.ComputeStateHash() };
        bool ended = false;
        for (int tick = 0; tick < MaximumTicks; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            snapshots.Add(step.Snapshot);
            tickEvents.Add(step.Events.ToArray());
            events.AddRange(step.Events);
            hashes.Add(runner.ComputeStateHash());
            if (step.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
            {
                ended = true;
                break;
            }
        }

        return new Observation(options, snapshots, tickEvents, events, hashes, ended);
    }

    private static string Describe(IEnumerable<SimulationEvent> events) => string.Join('|',
        events.Select(static fact => $"{fact.Tick.Value}:{fact.Kind}:{fact.PlayerId.Value}"));

    private sealed record Observation(
        PlayOptions Options,
        IReadOnlyList<MatchSnapshot> Snapshots,
        IReadOnlyList<IReadOnlyList<SimulationEvent>> TickEvents,
        IReadOnlyList<SimulationEvent> Events,
        IReadOnlyList<string> Hashes,
        bool Ended)
    {
        internal MatchSnapshot Final => Snapshots[^1];

        internal DecisionTrace FinalDecision => Final.Intelligence?.BallDecision ?? DecisionTrace.None;

        internal int FindEventTick(SimulationEventKind kind)
        {
            for (int index = 0; index < TickEvents.Count; index++)
            {
                if (TickEvents[index].Any(fact => fact.Kind == kind))
                {
                    return index;
                }
            }

            return -1;
        }

        internal int FirstSnapshotIndex(Func<MatchSnapshot, bool> predicate)
        {
            for (int index = 0; index < Snapshots.Count; index++)
            {
                if (predicate(Snapshots[index]))
                {
                    return index;
                }
            }

            return -1;
        }

        internal int CountDiagnostic(int playerId, DecisionReason reason) =>
            Snapshots.Sum(snapshot => snapshot.Intelligence?.Diagnostics?.Count(
                diagnostic => diagnostic.Player.Value == playerId && diagnostic.Reason == reason) ?? 0);

        internal bool ContainsDecision(DecisionTrace decision) =>
            Snapshots.Any(snapshot => snapshot.Intelligence?.BallDecision == decision);
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.IntelligencePlaybook;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlay;

/// <summary>
/// Issue #18 (OGR-FILM-18): authored motion-and-set, authored legal motion at the snap, and the additive manual
/// pre-snap motion exhibition command. Every accepted motion commits one receiver's alignment before the snap;
/// illegal requests are rejected without changing the call, personnel or state.
/// </summary>
public sealed class PreSnapMotionTests
{
    private const string JetMotionPlayId = "shotgun-jet-motion";
    private const string StaticPlayId = "shotgun-slants";
    private const string DefenseId = "cover3";
    private const int MotionSlot = 5;
    private static readonly Vector2 JetDestination = new(-6.2f, 3.4f);
    private static readonly Vector2 SlantsDestination = new(-6f, 6f);

    [Fact]
    public void AuthoredMotionDocumentLoadsAsOneLegalShift()
    {
        PlayDefinition play = LoadJetMotion();
        PlaySlot slot = play.Slots.Single(candidate => candidate.Slot == MotionSlot);

        Assert.NotNull(play.Motion);
        PlayMotion motion = Assert.Single(play.Motion);
        Assert.Equal(MotionSlot, motion.Slot);
        Assert.Equal(JetDestination, motion.AlignmentMeters);
        Assert.Equal(MotionTiming.Shift, motion.Timing);
        Assert.NotEqual(slot.AlignmentMeters, motion.AlignmentMeters);
        Assert.True(PreSnapMotion.IsMovableSlot(slot));
        Assert.True(PreSnapMotion.TryValidate(play with { Motion = null }, motion, out string reason), reason);
        Assert.False(PreSnapMotion.TryValidate(play, motion, out _));

        // Static v1 content stays unchanged: no motion member, no authored alignment rewrite.
        PlayDefinition staticPlay = PlaybookTestSupport.Load(StaticPlayId + ".offense.json");
        Assert.Null(staticPlay.Motion);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void AuthoredMotionCommitsTheMotionAlignmentOnTheFullField(int attackSign)
    {
        PlayDefinition play = LoadJetMotion();
        PlayDefinition defense = PlaybookTestSupport.Load(DefenseId + ".defense.json");
        const float los = 9f;
        var options = new PlayOptions(play, defense, Seed: 18, LineOfScrimmageXMeters: los * attackSign,
            AttackSign: attackSign, FullField: true);
        using MatchRunner runner = PlayDrill.Create(options);

        MatchSnapshot snap = runner.Snapshot;
        PlayerSnapshot receiver = snap.Players[MotionSlot];
        Assert.Equal(los * attackSign + attackSign * JetDestination.X, receiver.PositionMeters.X, 4);
        Assert.Equal(attackSign * JetDestination.Y, receiver.PositionMeters.Y, 4);
        Assert.Equal(0f, receiver.PositionMeters.Z, 4);

        Assert.Empty(AlignmentValidator.Inspect(snap, play, los * attackSign, attackSign,
            attackSign > 0 ? TeamSide.Home : TeamSide.Away, new SimulationTick(1)));

        // Assignment art is unchanged by the alignment move; the route still belongs to the same slot.
        PlayerAssignmentSnapshot row = snap.Intelligence!.Players[MotionSlot];
        PlayAssignment assignment = play.Assignments.Single(candidate => candidate.Slot == MotionSlot);
        Assert.Equal(assignment.Kind, row.Kind);
        Assert.Equal(assignment.Route, row.Route);
    }

    [Fact]
    public void AuthoredMotionPlayTwinRunsProduceIdenticalTickHashes()
    {
        PlayDefinition play = LoadJetMotion();
        PlayDefinition defense = PlaybookTestSupport.Load(DefenseId + ".defense.json");
        var options = new PlayOptions(play, defense, Seed: 18, LineOfScrimmageXMeters: 9f,
            AttackSign: 1, FullField: true);
        using MatchRunner first = PlayDrill.Create(options);
        using MatchRunner second = PlayDrill.Create(options);
        Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());

        for (int tick = 0; tick < 120; tick++)
        {
            StepResult expected = first.AdvanceOneTick();
            StepResult actual = second.AdvanceOneTick();
            Assert.Equal(expected.Events, actual.Events);
            if (tick % 30 == 0)
            {
                Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
            }
        }

        Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
    }

    [Fact]
    public void AuthoredMotionAtTheSnapIsLegalOnlyLateralOrBackward()
    {
        PlayDefinition play = LoadJetMotion();
        PlayDefinition atSnap = play with
        {
            Motion = [new PlayMotion(MotionSlot, JetDestination, MotionTiming.AtSnap)]
        };
        atSnap.Validate();

        PlayDefinition defense = PlaybookTestSupport.Load(DefenseId + ".defense.json");
        var options = new PlayOptions(atSnap, defense, Seed: 18, LineOfScrimmageXMeters: 9f,
            AttackSign: 1, FullField: true);
        using MatchRunner runner = PlayDrill.Create(options);
        Assert.Equal(9f + JetDestination.X, runner.Snapshot.Players[MotionSlot].PositionMeters.X, 4);

        PlayDefinition forward = play with
        {
            Motion = [new PlayMotion(MotionSlot, new Vector2(0f, 8f), MotionTiming.AtSnap)]
        };
        ArgumentException error = Assert.Throws<ArgumentException>(forward.Validate);
        Assert.Contains("cannot move forward", error.Message);
    }

    [Fact]
    public void MotionOptionsRoundTripThroughJsonWithoutChangingLegacyDocuments()
    {
        var options = new JsonSerializerOptions
        {
            IncludeFields = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        PlayDefinition play = LoadJetMotion();
        PlayDefinition defense = PlaybookTestSupport.Load(DefenseId + ".defense.json");
        var motionOptions = new PlayOptions(play, defense, Seed: 18);
        string json = JsonSerializer.Serialize(motionOptions, options);
        Assert.Contains("\"motion\"", json, StringComparison.Ordinal);

        PlayOptions restored = Assert.IsType<PlayOptions>(
            JsonSerializer.Deserialize<PlayOptions>(json, options));
        Assert.Equal(PlayDrill.ContentDigest(motionOptions), PlayDrill.ContentDigest(restored));
        Assert.Single(restored.Offense.Motion!);

        var staticOptions = new PlayOptions(PlaybookTestSupport.Load(StaticPlayId + ".offense.json"), defense);
        string staticJson = JsonSerializer.Serialize(staticOptions, options);
        Assert.DoesNotContain("motion", staticJson, StringComparison.OrdinalIgnoreCase);
    }

    public static TheoryData<string, string> InvalidMotionMutations => new()
    {
        { "two motions", "duplicate" },
        { "ineligible mover", "ineligible" },
        { "offside destination", "offside" },
        { "forward motion at the snap", "forward" },
        { "overlong destination", "distance" },
        { "undefined slot", "undefined-slot" },
        { "unknown timing", "timing" }
    };

    [Theory]
    [MemberData(nameof(InvalidMotionMutations))]
    public void LoaderRejectsIllegalAuthoredMotion(string label, string mutation)
    {
        string document = PlaybookTestSupport.Mutate(JetMotionPlayId + ".offense.json", source =>
        {
            var motion = source["motion"]!.AsArray()[0]!.AsObject();
            switch (mutation)
            {
                case "duplicate":
                    source["motion"]!.AsArray().Add(motion.DeepClone());
                    break;
                case "ineligible":
                    motion["slot"] = 6;
                    break;
                case "offside":
                    motion["alignmentMeters"]!["x"] = 2f;
                    break;
                case "forward":
                    motion["timing"] = "AtSnap";
                    motion["alignmentMeters"]!["x"] = 0f;
                    break;
                case "distance":
                    motion["alignmentMeters"]!["y"] = 30f;
                    break;
                case "undefined-slot":
                    motion["slot"] = 12;
                    break;
                case "timing":
                    motion["timing"] = "Wide";
                    break;
                default:
                    throw new InvalidOperationException(label);
            }
        });

        PlaybookTestSupport.AssertRejected(document);
    }

    [Fact]
    public void PreSnapMotionValidatorRejectsNoOpAndUnboundedRequests()
    {
        PlayDefinition play = PlaybookTestSupport.Load(StaticPlayId + ".offense.json");
        PlaySlot slot = play.Slots.Single(candidate => candidate.Slot == MotionSlot);

        Assert.False(PreSnapMotion.TryValidate(play,
            new PlayMotion(MotionSlot, slot.AlignmentMeters, MotionTiming.AtSnap), out _));
        Assert.False(PreSnapMotion.TryValidate(play,
            new PlayMotion(MotionSlot, slot.AlignmentMeters + new Vector2(0f, 13f), MotionTiming.AtSnap), out _));
        Assert.False(PreSnapMotion.TryValidate(play,
            new PlayMotion(MotionSlot, slot.AlignmentMeters + new Vector2(2f, 0f), MotionTiming.AtSnap), out _));
        Assert.True(PreSnapMotion.TryValidate(play,
            new PlayMotion(MotionSlot, SlantsDestination, MotionTiming.AtSnap), out string reason), reason);
    }

    [Fact]
    public void ExhibitionManualMotionCommitsAlignmentBeforeTheSnap()
    {
        using var fixture = new MotionFixture();
        fixture.SelectBothPlaysAndEnterPreSnap(StaticPlayId, DefenseId);
        ExhibitionSnapshot before = fixture.Match.Snapshot;
        ImmutableArray<int> lineupBefore = OffenseLineup(fixture.Match);

        ExhibitionCommit motion = fixture.Submit(fixture.Match.Snapshot.Possession,
            ExhibitionCommandKind.ManualMotion, motionSlot: MotionSlot, motionAlignment: SlantsDestination);
        ExhibitionSnapshot after = motion.After;

        Assert.Equal(ExhibitionPhase.PreSnap, after.Phase);
        Assert.Equal(1, motion.Events.Count(static e => e.Kind == ExhibitionEventKind.ManualMotion));
        Assert.Equal(before.SelectedOffensePlayId, after.SelectedOffensePlayId);
        Assert.True(lineupBefore.SequenceEqual(OffenseLineup(fixture.Match)),
            $"Motion silently changed personnel: before=[{string.Join(',', lineupBefore)}] " +
            $"after=[{string.Join(',', OffenseLineup(fixture.Match))}].");
        AssertAlignedAt(after, MotionSlot, SlantsDestination);

        // The motion is still just pre-snap; the next tick snaps from the committed alignment.
        ExhibitionCommit snap = fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.Snap);
        Assert.Equal(ExhibitionPhase.LivePlay, snap.After.Phase);
        Assert.Contains(snap.Events, static e => e.Kind == ExhibitionEventKind.Snap);
        AssertAlignedAt(snap.After, MotionSlot, SlantsDestination);
    }

    [Fact]
    public void ExhibitionManualMotionIsRejectedWhenTheRequestIsIllegal()
    {
        using var fixture = new MotionFixture();
        TeamSide offense = fixture.Match.Snapshot.Possession;
        TeamSide defense = ScrimmageSpots.Other(offense);

        // Wrong phase: the call has not been selected yet.
        AssertRejectedWithoutMutation(fixture, offense, ExhibitionCommandKind.ManualMotion,
            motionSlot: MotionSlot, motionAlignment: SlantsDestination);

        fixture.SelectBothPlaysAndEnterPreSnap(StaticPlayId, DefenseId);
        string hash = fixture.Match.Snapshot.StateHash;
        string[] before = OffenseLateral(fixture.Match.Snapshot);
        string playBefore = fixture.Match.Snapshot.SelectedOffensePlayId!;

        // Wrong team, wrong distance and illegal direction never reach the authority.
        Assert.False(fixture.TrySubmit(defense, ExhibitionCommandKind.ManualMotion,
            motionSlot: MotionSlot, motionAlignment: SlantsDestination));
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.ManualMotion,
            motionSlot: 6, motionAlignment: new Vector2(-6f, 0f)));
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.ManualMotion,
            motionSlot: MotionSlot, motionAlignment: new Vector2(1f, 6f)));
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.ManualMotion,
            motionSlot: MotionSlot, motionAlignment: new Vector2(-6f, 20f)));
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.ManualMotion,
            motionSlot: 12, motionAlignment: SlantsDestination));
        AssertMalformedMotionRejected(fixture, offense, motionSlot: MotionSlot, motionAlignment: null);
        Assert.Equal(hash, fixture.Match.Snapshot.StateHash);
        Assert.Equal(playBefore, fixture.Match.Snapshot.SelectedOffensePlayId);
        Assert.Equal(before, OffenseLateral(fixture.Match.Snapshot));

        // One motion per snap: the accepted motion blocks a second request.
        fixture.Submit(offense, ExhibitionCommandKind.ManualMotion,
            motionSlot: MotionSlot, motionAlignment: SlantsDestination);
        string motionHash = fixture.Match.Snapshot.StateHash;
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.ManualMotion,
            motionSlot: 2, motionAlignment: new Vector2(-6f, -18f)));
        Assert.Equal(motionHash, fixture.Match.Snapshot.StateHash);

        // Late: once the ball is snapped the motion window is closed.
        fixture.Submit(offense, ExhibitionCommandKind.Snap);
        AssertRejectedWithoutMutation(fixture, offense, ExhibitionCommandKind.ManualMotion,
            motionSlot: 2, motionAlignment: new Vector2(-6f, -18f));
    }

    [Fact]
    public void ManualMotionOptionCommitsAndCannotBeOfferedAgainAfterAnAudible()
    {
        using var fixture = new MotionFixture();
        fixture.SelectBothPlaysAndEnterPreSnap(StaticPlayId, DefenseId);
        TeamSide offense = fixture.Match.Snapshot.Possession;
        PlayMotion option = Assert.IsType<PlayMotion>(fixture.Match.GetManualMotionOption());
        ExhibitionCommit motion = fixture.Submit(offense, ExhibitionCommandKind.ManualMotion,
            motionSlot: option.Slot, motionAlignment: option.AlignmentMeters);
        AssertAlignedAt(motion.After, option.Slot, option.AlignmentMeters);
        Assert.Null(fixture.Match.GetManualMotionOption());
        fixture.Submit(offense, ExhibitionCommandKind.Audible, "two-minute-out");
        Assert.Null(fixture.Match.GetManualMotionOption());
        ExhibitionCommit snap = fixture.Submit(offense, ExhibitionCommandKind.Snap);
        Assert.DoesNotContain(snap.Events, static item => item.Penalty?.Kind == PenaltyKind.IllegalFormation);
    }

    [Fact]
    public void ExhibitionsWithAuthoredOrAiCalledPlaysRejectManualMotion()
    {
        using var authored = new MotionFixture();
        authored.SelectBothPlaysAndEnterPreSnap(JetMotionPlayId, DefenseId);
        string hash = authored.Match.Snapshot.StateHash;
        Assert.False(authored.TrySubmit(authored.Match.Snapshot.Possession, ExhibitionCommandKind.ManualMotion,
            motionSlot: 2, motionAlignment: new Vector2(-6f, -18f)));
        Assert.Equal(hash, authored.Match.Snapshot.StateHash);

        using var ai = new MotionFixture(ControlMode.Ai, ControlMode.Ai);
        ai.AdvanceUntil(static snapshot => snapshot.Phase == ExhibitionPhase.PreSnap, 600);
        Assert.Equal(ExhibitionPhase.PreSnap, ai.Match.Snapshot.Phase);
        Assert.Equal(ControlMode.Ai, ai.Match.Snapshot.Config.HomeControl);
        Assert.False(ai.TrySubmit(ai.Match.Snapshot.Possession, ExhibitionCommandKind.ManualMotion,
            motionSlot: MotionSlot, motionAlignment: SlantsDestination));
    }

    [Fact]
    public void AuthoredMotionExhibitionSnapsFromTheMotionSpot()
    {
        using var fixture = new MotionFixture();
        fixture.SelectBothPlaysAndEnterPreSnap(JetMotionPlayId, DefenseId);

        AssertAlignedAt(fixture.Match.Snapshot, MotionSlot, JetDestination);
        ExhibitionCommit motion = fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.Snap);
        Assert.Equal(ExhibitionPhase.LivePlay, motion.After.Phase);
        Assert.DoesNotContain(motion.Events, static e => e.Kind == ExhibitionEventKind.PenaltyFlagged);
        AssertAlignedAt(motion.After, MotionSlot, JetDestination);
    }

    [Fact]
    public void AudibleRestartsToTheNewPlayAlignmentWithoutReopeningMotion()
    {
        (string[] hashes, string[] motioned, string[] audibled, string finalHash) Run()
        {
            using var fixture = new MotionFixture();
            fixture.SelectBothPlaysAndEnterPreSnap(StaticPlayId, DefenseId);
            var hashes = new List<string>();
            fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.ManualMotion,
                motionSlot: MotionSlot, motionAlignment: SlantsDestination);
            hashes.Add(fixture.Match.Snapshot.StateHash);
            string[] motioned = OffenseLateral(fixture.Match.Snapshot);

            ExhibitionCommit audible = fixture.Submit(fixture.Match.Snapshot.Possession,
                ExhibitionCommandKind.Audible, "two-minute-out");
            Assert.Equal(ExhibitionPhase.PreSnap, audible.After.Phase);
            Assert.Equal("two-minute-out", audible.After.SelectedOffensePlayId);
            hashes.Add(audible.After.StateHash);
            string[] audibled = OffenseLateral(audible.After);

            // The audible restarts alignment from the new call but does not reopen the one-motion-per-snap allowance.
            PlayDefinition twoMinute = PlaybookTestSupport.Load("two-minute-out.offense.json");
            PlaySlot receiver = twoMinute.Slots.Single(slot => slot.Slot == MotionSlot);
            Assert.Equal(receiver.AlignmentMeters.Y, PlayLocalY(audible.After, MotionSlot), 4);
            Assert.False(fixture.TrySubmit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.ManualMotion,
                motionSlot: MotionSlot, motionAlignment: new Vector2(-6f, -2f)));
            fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.Snap);
            for (int tick = 0; tick < 60 && fixture.Match.Snapshot.Phase == ExhibitionPhase.LivePlay; tick++)
            {
                hashes.Add(fixture.Match.AdvanceOneTick().After.StateHash);
            }

            return ([.. hashes], motioned, audibled, fixture.Match.Snapshot.StateHash);
        }

        (string[] hashes, string[] motioned, string[] audibled, string finalHash) first = Run();
        (string[] hashes, string[] motioned, string[] audibled, string finalHash) second = Run();

        Assert.Equal(first.hashes, second.hashes);
        Assert.Equal(first.finalHash, second.finalHash);
        Assert.Equal(first.motioned, second.motioned);
        Assert.Equal(first.audibled, second.audibled);
        Assert.NotEqual(first.motioned, first.audibled);
    }

    [Fact]
    public void MotionAllowanceResetsForTheNextSnap()
    {
        using var fixture = new MotionFixture();
        fixture.SelectBothPlaysAndEnterPreSnap(StaticPlayId, DefenseId);
        fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.ManualMotion,
            motionSlot: MotionSlot, motionAlignment: SlantsDestination);
        fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.Snap);
        fixture.AdvanceUntil(static snapshot => snapshot.Phase == ExhibitionPhase.DeadBall, 2000);
        Assert.Equal(ExhibitionPhase.DeadBall, fixture.Match.Snapshot.Phase);

        fixture.AdvanceUntil(static snapshot => snapshot.Phase == ExhibitionPhase.PlaySelection, 10);
        Assert.Equal(ExhibitionPhase.PlaySelection, fixture.Match.Snapshot.Phase);
        Assert.False(fixture.Match.Snapshot.DownDistance.IsKickoff);
        Assert.False(fixture.Match.Snapshot.DownDistance.IsTryAttempt);

        fixture.SelectBothPlaysAndEnterPreSnap(StaticPlayId, DefenseId);
        Assert.True(fixture.TrySubmit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.ManualMotion,
            motionSlot: MotionSlot, motionAlignment: SlantsDestination));
    }

    [Fact]
    public void DefensiveStrengthFlipKeepsTheMotionAndStaysDeterministic()
    {
        static (string[] hashes, float localX, float localY) Run()
        {
            using var fixture = new MotionFixture();
            fixture.SelectBothPlaysAndEnterPreSnap(StaticPlayId, DefenseId);
            fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.ManualMotion,
                motionSlot: MotionSlot, motionAlignment: SlantsDestination);
            TeamSide defense = ScrimmageSpots.Other(fixture.Match.Snapshot.Possession);
            ExhibitionCommit flip = fixture.Submit(defense, ExhibitionCommandKind.SetDefensiveStrength,
                strength: DefensiveStrengthCall.Flip);
            Assert.Equal(ExhibitionPhase.PreSnap, flip.After.Phase);
            AssertAlignedAt(flip.After, MotionSlot, SlantsDestination);

            // Still one motion for this snap after the defensive adjustment.
            Assert.False(fixture.TrySubmit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.ManualMotion,
                motionSlot: 2, motionAlignment: new Vector2(-6f, -18f)));

            fixture.Submit(fixture.Match.Snapshot.Possession, ExhibitionCommandKind.Snap);
            var hashes = new List<string>();
            for (int tick = 0; tick < 60 && fixture.Match.Snapshot.Phase == ExhibitionPhase.LivePlay; tick++)
            {
                hashes.Add(fixture.Match.AdvanceOneTick().After.StateHash);
            }

            return ([.. hashes], PlayLocalX(fixture.Match.Snapshot, MotionSlot),
                PlayLocalY(fixture.Match.Snapshot, MotionSlot));
        }

        (string[] hashes, float localX, float localY) first = Run();
        (string[] hashes, float localX, float localY) second = Run();

        Assert.Equal(first.hashes, second.hashes);
        Assert.Equal(first.localX, second.localX);
        Assert.Equal(first.localY, second.localY);
        Assert.True(first.localX > SlantsDestination.X,
            "The motioned receiver must still advance from its committed motion spot once the play is live.");
    }

    private static PlayDefinition LoadJetMotion() =>
        PlaybookLoader.LoadOffenseFile(Path.Combine(PlaybookTestSupport.PlaysDirectory,
            JetMotionPlayId + ".offense.json"));

    private static float PlayLocalX(ExhibitionSnapshot snapshot, int slot)
    {
        float lineOfScrimmage = ScrimmageSpots.WorldX(snapshot.DownDistance.LineOfScrimmageYardsFromOwnGoal,
            snapshot.DownDistance.AttackSign);
        return (snapshot.ActivePlaySnapshot!.Players[slot].PositionMeters.X - lineOfScrimmage)
            * snapshot.DownDistance.AttackSign;
    }

    private static float PlayLocalY(ExhibitionSnapshot snapshot, int slot) =>
        snapshot.DownDistance.AttackSign * snapshot.ActivePlaySnapshot!.Players[slot].PositionMeters.Y;

    private static void AssertAlignedAt(ExhibitionSnapshot snapshot, int slot, Vector2 localAlignment)
    {
        Assert.Equal(localAlignment.X, PlayLocalX(snapshot, slot), 4);
        Assert.Equal(localAlignment.Y, PlayLocalY(snapshot, slot), 4);
        Assert.Equal(0f, snapshot.ActivePlaySnapshot!.Players[slot].PositionMeters.Z, 4);
    }

    private static ImmutableArray<int> OffenseLineup(ExhibitionMatch match) =>
        [.. match.ActiveOffenseLineup.Select(static player => player.PlayerId.Value).Order()];

    private static string[] OffenseLateral(ExhibitionSnapshot snapshot) =>
        [.. snapshot.ActivePlaySnapshot!.Players.Take(11).Select(static player =>
            player.PositionMeters.Y.ToString("R", System.Globalization.CultureInfo.InvariantCulture))];

    private static void AssertRejectedWithoutMutation(MotionFixture fixture, TeamSide team,
        ExhibitionCommandKind kind, int? motionSlot, Vector2? motionAlignment)
    {
        string hash = fixture.Match.Snapshot.StateHash;
        Assert.False(fixture.TrySubmit(team, kind, motionSlot: motionSlot, motionAlignment: motionAlignment));
        Assert.Equal(hash, fixture.Match.Snapshot.StateHash);
    }

    private static void AssertMalformedMotionRejected(MotionFixture fixture, TeamSide team,
        int? motionSlot, Vector2? motionAlignment)
    {
        ExhibitionSnapshot snapshot = fixture.Match.Snapshot;
        var command = new ExhibitionCommand(ContractVersion.Current, snapshot.MatchId, 999,
            new SimulationTick(snapshot.GameTick.Value + 1), team, ExhibitionCommandKind.ManualMotion)
        {
            MotionSlot = motionSlot,
            MotionAlignmentMeters = motionAlignment
        };
        Assert.False(command.IsWellFormed());
        Assert.False(fixture.Match.Submit(team, command));

        // Motion payloads cannot ride on any other game command.
        var snapWithMotion = new ExhibitionCommand(ContractVersion.Current, snapshot.MatchId, 1000,
            new SimulationTick(snapshot.GameTick.Value + 1), team, ExhibitionCommandKind.Snap)
        {
            MotionSlot = motionSlot,
            MotionAlignmentMeters = motionAlignment
        };
        Assert.False(snapWithMotion.IsWellFormed());
        Assert.False(fixture.Match.Submit(team, snapWithMotion));
    }

    private sealed class MotionFixture : IDisposable
    {
        private readonly ExhibitionSessionBundle _bundle;
        private readonly long[] _sequences = new long[2];

        internal MotionFixture(ControlMode homeControl = ControlMode.Human,
            ControlMode awayControl = ControlMode.Human, ulong seed = 1818)
        {
            var config = new ExhibitionConfig(
                "cascadia-timber", "harbor-sentinels", homeControl, awayControl,
                RulesetCatalog.Pro2025, seed, QuarterLengthSeconds: 360, OvertimeEnabled: false);
            _bundle = ExhibitionFactory.Create(config);
            Match = _bundle.Match;
            for (int tick = 0; tick < 6000 && !ReadyForScrimmage(); tick++)
            {
                ExhibitionSnapshot snapshot = Match.Snapshot;
                if (snapshot.Phase == ExhibitionPhase.CoinToss && awayControl == ControlMode.Human)
                {
                    Submit(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss);
                }
                else if (snapshot.DownDistance.IsKickoff &&
                    snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap &&
                    snapshot.KickingTeam is { } kicking && Control(snapshot, kicking) == ControlMode.Human)
                {
                    Submit(kicking, ExhibitionCommandKind.KickIntent,
                        kick: new KickIntent(KickKind.Kickoff, 0.9f, 0f, 0.76f));
                }
                else
                {
                    Match.AdvanceOneTick();
                }
            }

            Assert.Equal(ExhibitionPhase.PlaySelection, Match.Snapshot.Phase);
            Assert.False(Match.Snapshot.DownDistance.IsKickoff);
        }

        internal ExhibitionMatch Match { get; }

        internal bool TrySubmit(TeamSide team, ExhibitionCommandKind kind, string? playId = null,
            int? motionSlot = null, Vector2? motionAlignment = null, DefensiveStrengthCall? strength = null,
            KickIntent? kick = null)
        {
            ExhibitionSnapshot snapshot = Match.Snapshot;
            bool toss = kind == ExhibitionCommandKind.ChooseCoinToss;
            long sequence = _sequences[(int)team] + 1;
            var command = new ExhibitionCommand(ContractVersion.Current, snapshot.MatchId, sequence,
                new SimulationTick(snapshot.GameTick.Value + 1), team, kind, playId,
                toss ? CoinTossCall.Heads : null, toss ? CoinTossChoice.Receive : null, kick)
            {
                StrengthCall = strength,
                MotionSlot = motionSlot,
                MotionAlignmentMeters = motionAlignment
            };
            if (!Match.Submit(team, command))
            {
                return false;
            }

            _sequences[(int)team] = sequence;
            return true;
        }

        internal ExhibitionCommit Submit(TeamSide team, ExhibitionCommandKind kind, string? playId = null,
            int? motionSlot = null, Vector2? motionAlignment = null, DefensiveStrengthCall? strength = null,
            KickIntent? kick = null)
        {
            Assert.True(TrySubmit(team, kind, playId, motionSlot, motionAlignment, strength, kick),
                $"{kind} rejected in {Match.Snapshot.Phase}.");
            return Match.AdvanceOneTick();
        }

        internal void SelectBothPlaysAndEnterPreSnap(string offensePlayId, string defensePlayId)
        {
            TeamSide offense = Match.Snapshot.Possession;
            Submit(offense, ExhibitionCommandKind.SelectOffensePlay, offensePlayId);
            Submit(ScrimmageSpots.Other(offense), ExhibitionCommandKind.SelectDefensePlay, defensePlayId);
            Assert.Equal(ExhibitionPhase.PreSnap, Match.Snapshot.Phase);
        }

        internal void AdvanceUntil(Func<ExhibitionSnapshot, bool> predicate, int maximumTicks)
        {
            for (int tick = 0; tick < maximumTicks && !predicate(Match.Snapshot); tick++)
            {
                Match.AdvanceOneTick();
            }
        }

        private bool ReadyForScrimmage() =>
            Match.Snapshot.Phase == ExhibitionPhase.PlaySelection && !Match.Snapshot.DownDistance.IsKickoff;

        private static ControlMode Control(ExhibitionSnapshot snapshot, TeamSide team) =>
            team == TeamSide.Home ? snapshot.Config.HomeControl : snapshot.Config.AwayControl;

        public void Dispose() => _bundle.Dispose();
    }
}

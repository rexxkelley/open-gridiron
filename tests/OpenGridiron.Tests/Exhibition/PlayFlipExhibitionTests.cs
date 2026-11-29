// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Strategy;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>
/// Issue #11: the authority mirrors the selected human offense play before the snap, publishes the exact mirrored
/// definition and keeps late, duplicate or non-human flips from changing the call.
/// </summary>
public sealed class PlayFlipExhibitionTests
{
    [Fact]
    public void FlippedPlayDefinitionMirrorsFormationAssignmentsAndMotion()
    {
        (IReadOnlyDictionary<string, PlayDefinition> offense, IReadOnlyDictionary<string, PlayDefinition> _) =
            LoadBooks();
        PlayDefinition authored = offense["shotgun-slants"];

        PlayDefinition flipped = PlayFlip.Apply(authored);

        Assert.Equal(authored.Id, flipped.Id);
        Assert.Equal(authored.Kind, flipped.Kind);
        Assert.Equal(authored.Shotgun, flipped.Shotgun);
        foreach ((PlaySlot before, PlaySlot after) in authored.Slots.Zip(flipped.Slots))
        {
            Assert.Equal(before.Slot, after.Slot);
            Assert.Equal(before.Role, after.Role);
            Assert.Equal(before.Eligible, after.Eligible);
            Assert.Equal(before.AlignmentMeters.X, after.AlignmentMeters.X);
            Assert.Equal(-before.AlignmentMeters.Y, after.AlignmentMeters.Y);
        }

        foreach ((PlayAssignment before, PlayAssignment after) in authored.Assignments.Zip(flipped.Assignments))
        {
            Assert.Equal(before.Slot, after.Slot);
            Assert.Equal(before.Kind, after.Kind);
            Assert.Equal(before.Route, after.Route);
            Assert.Equal(before.TargetSlot, after.TargetSlot);
            Assert.Equal(before.DepthMeters, after.DepthMeters);
            Assert.Equal(before.ZoneCenter.X, after.ZoneCenter.X);
            Assert.Equal(-before.ZoneCenter.Y, after.ZoneCenter.Y);
        }

        PlayDefinition motionPlay = offense["shotgun-jet-motion"];
        PlayDefinition motionFlipped = PlayFlip.Apply(motionPlay);
        Assert.NotNull(motionFlipped.Motion);
        Assert.Equal(motionPlay.Motion![0].Slot, motionFlipped.Motion![0].Slot);
        Assert.Equal(-motionPlay.Motion[0].AlignmentMeters.Y, motionFlipped.Motion[0].AlignmentMeters.Y);

        // Re-validating through PlayDefinition is part of the contract; an illegal source is rejected.
        PlayDefinition broken = authored with { Slots = [.. authored.Slots.Take(10)] };
        Assert.False(PlayFlip.TryApply(broken, out _, out string reason));
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void FlipCommitsMirroredPlayerPosesAndAssignmentsForBothFieldDirections(int attackSign)
    {
        (IReadOnlyDictionary<string, PlayDefinition> offense, IReadOnlyDictionary<string, PlayDefinition> defense) =
            LoadBooks();
        PlayDefinition authored = offense["shotgun-slants"];
        PlayDefinition flipped = PlayFlip.Apply(authored);
        PlayDefinition defensePlay = defense["cover2"];
        const float lineOfScrimmage = 22f;
        var authoredOptions = new PlayOptions(authored, defensePlay, CoverageShell.Cover2, Seed: 7,
            ScriptedQuarterback: true, LineOfScrimmageXMeters: lineOfScrimmage, AttackSign: attackSign, FullField: true);
        var flippedOptions = new PlayOptions(flipped, defensePlay, CoverageShell.Cover2, Seed: 7,
            ScriptedQuarterback: true, LineOfScrimmageXMeters: lineOfScrimmage, AttackSign: attackSign, FullField: true);
        using MatchRunner authoredRunner = PlayDrill.Create(authoredOptions);
        using MatchRunner flippedRunner = PlayDrill.Create(flippedOptions);

        MatchSnapshot authoredSnap = authoredRunner.Snapshot;
        MatchSnapshot flippedSnap = flippedRunner.Snapshot;
        for (int slot = 0; slot < authored.Slots.Count; slot++)
        {
            Vector3 authoredPose = authoredSnap.Players[slot].PositionMeters;
            Vector3 flippedPose = flippedSnap.Players[slot].PositionMeters;
            Assert.Equal(authoredPose.X, flippedPose.X, 1e-3f);
            Assert.Equal(-authoredPose.Y, flippedPose.Y, 1e-3f);
            Assert.Equal(attackSign * flipped.Slots[slot].AlignmentMeters.Y, flippedPose.Y, 1e-3f);
        }

        IntelligenceSnapshot? projection = flippedSnap.Intelligence;
        Assert.NotNull(projection);
        PlayAssignment[] assignments = [.. flipped.Assignments.OrderBy(static a => a.Slot)];
        for (int index = 0; index < assignments.Length; index++)
        {
            PlayerAssignmentSnapshot row = projection!.Players[index];
            Assert.Equal(assignments[index].Kind, row.Kind);
            Assert.Equal(assignments[index].TargetSlot, row.TargetSlot);
            Assert.Equal(assignments[index].Route, row.Route);
            Assert.Equal(assignments[index].DepthMeters, row.DepthMeters);
        }
    }

    [Fact]
    public void PreSnapFlipCommitsMirroredDefinitionAndRejectsSecondOrLateFlip()
    {
        using var fixture = new Fixture(ControlMode.Human, ControlMode.Human, seed: 2026);
        TeamSide offense = fixture.Match.Snapshot.Possession;
        TeamSide defense = ScrimmageSpots.Other(offense);
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.FlipOffensePlay),
            "A flip is illegal before the offense has selected a play.");

        fixture.Submit(offense, ExhibitionCommandKind.SelectOffensePlay, "shotgun-slants");
        fixture.Submit(defense, ExhibitionCommandKind.SelectDefensePlay, "cover2");
        ExhibitionSnapshot before = fixture.Match.Snapshot;
        Assert.Equal(ExhibitionPhase.PreSnap, before.Phase);
        Assert.Equal("shotgun-slants", before.SelectedOffensePlayId);
        Assert.Null(before.OffenseFlip);
        PlayDefinition authored = fixture.Match.OffensePlaybook["shotgun-slants"];
        PlayDefinition expected = PlayFlip.Apply(authored);
        string beforeHash = before.StateHash;
        (int Id, float X, float Y)[] beforePoses = Poses(before);

        Assert.False(fixture.TrySubmit(defense, ExhibitionCommandKind.FlipOffensePlay),
            "Only the offense may flip its own play.");
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.FlipOffensePlay, playId: "shotgun-slants"),
            "A flip command cannot carry a play id; it always mirrors the selected call.");
        Assert.Equal(beforeHash, fixture.Match.Snapshot.StateHash);
        Assert.Equal(beforePoses, Poses(fixture.Match.Snapshot));
        Assert.Null(fixture.Match.Snapshot.OffenseFlip);

        ExhibitionCommit committed = fixture.Submit(offense, ExhibitionCommandKind.FlipOffensePlay);
        ExhibitionSnapshot flipped = committed.After;
        Assert.Equal(ExhibitionPhase.PreSnap, flipped.Phase);
        Assert.Equal("shotgun-slants", flipped.SelectedOffensePlayId);
        OffensePlayFlipState state = Assert.IsType<OffensePlayFlipState>(flipped.OffenseFlip);
        Assert.Equal("shotgun-slants", state.PlayId);
        Assert.Equal(expected.Slots.Select(static s => (s.Slot, s.Role, s.Eligible, s.AlignmentMeters)),
            state.CommittedPlay.Slots.Select(static s => (s.Slot, s.Role, s.Eligible, s.AlignmentMeters)));
        Assert.Equal(expected.Assignments.Select(static a => (a.Slot, a.Kind, a.Route, a.TargetSlot, a.ZoneCenter)),
            state.CommittedPlay.Assignments.Select(static a => (a.Slot, a.Kind, a.Route, a.TargetSlot, a.ZoneCenter)));
        Assert.Contains(committed.Events, static fact => fact.Kind == ExhibitionEventKind.PlayFlipped &&
            string.Equals(fact.Detail, "shotgun-slants", StringComparison.Ordinal));
        AssertOffenseMatchesCommittedFlip(flipped, expected);
        Assert.NotEmpty(fixture.Match.GetAudibleOffensePlayIds());
        Assert.NotEmpty(fixture.Match.GetHotRouteOptions());

        string flippedHash = flipped.StateHash;
        (int Id, float X, float Y)[] flippedPoses = Poses(flipped);
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.FlipOffensePlay),
            "The authority accepts only one flip per call.");
        Assert.Equal(flippedHash, fixture.Match.Snapshot.StateHash);
        Assert.Equal(flippedPoses, Poses(fixture.Match.Snapshot));

        fixture.Submit(offense, ExhibitionCommandKind.Snap);
        ExhibitionSnapshot live = fixture.Match.Snapshot;
        Assert.Equal(ExhibitionPhase.LivePlay, live.Phase);
        string liveHash = live.StateHash;
        (int Id, float X, float Y)[] livePoses = Poses(live);
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.FlipOffensePlay),
            "A late flip must be rejected after the snap.");
        Assert.Equal(liveHash, fixture.Match.Snapshot.StateHash);
        Assert.Equal(livePoses, Poses(fixture.Match.Snapshot));
        Assert.Equal("shotgun-slants", fixture.Match.Snapshot.SelectedOffensePlayId);
    }

    [Fact]
    public void PlaySelectionFlipCommitsWhenTheDefenseCallPreparesThePlay()
    {
        using var fixture = new Fixture(ControlMode.Human, ControlMode.Human, seed: 2026);
        TeamSide offense = fixture.Match.Snapshot.Possession;
        TeamSide defense = ScrimmageSpots.Other(offense);
        fixture.Submit(offense, ExhibitionCommandKind.SelectOffensePlay, "shotgun-slants");
        Assert.Equal(ExhibitionPhase.PlaySelection, fixture.Match.Snapshot.Phase);

        ExhibitionCommit flipped = fixture.Submit(offense, ExhibitionCommandKind.FlipOffensePlay);
        Assert.Equal(ExhibitionPhase.PlaySelection, flipped.After.Phase);
        OffensePlayFlipState state = Assert.IsType<OffensePlayFlipState>(flipped.After.OffenseFlip);
        Assert.Equal("shotgun-slants", state.PlayId);
        Assert.Null(flipped.After.ActivePlaySnapshot);

        ExhibitionCommit prepared = fixture.Submit(defense, ExhibitionCommandKind.SelectDefensePlay, "cover2");
        Assert.Equal(ExhibitionPhase.PreSnap, prepared.After.Phase);
        Assert.NotNull(prepared.After.ActivePlaySnapshot);
        AssertOffenseMatchesCommittedFlip(prepared.After, state.CommittedPlay);
    }

    [Fact]
    public void AiOffenseCannotFlipAndTwinCommandStreamsAreDeterministic()
    {
        using var aiFixture = new Fixture(ControlMode.Ai, ControlMode.Ai, seed: 2026);
        TeamSide aiOffense = aiFixture.Match.Snapshot.Possession;
        aiFixture.Match.AdvanceOneTick();
        Assert.Equal(ExhibitionPhase.PreSnap, aiFixture.Match.Snapshot.Phase);
        Assert.False(aiFixture.TrySubmit(aiOffense, ExhibitionCommandKind.FlipOffensePlay),
            "A flip is a human-offense adjustment only.");
        Assert.False(aiFixture.TrySubmit(ScrimmageSpots.Other(aiOffense), ExhibitionCommandKind.FlipOffensePlay),
            "The defense can never flip the offense's play.");

        static (string Hash, OffensePlayFlipState? Flip, string[] SlotY, string[] Assignment) Run()
        {
            using var fixture = new Fixture(ControlMode.Human, ControlMode.Human, seed: 2026);
            TeamSide offense = fixture.Match.Snapshot.Possession;
            TeamSide defense = ScrimmageSpots.Other(offense);
            fixture.Submit(offense, ExhibitionCommandKind.SelectOffensePlay, "shotgun-verticals");
            fixture.Submit(defense, ExhibitionCommandKind.SelectDefensePlay, "cover3");
            fixture.Submit(offense, ExhibitionCommandKind.FlipOffensePlay);
            ExhibitionSnapshot snap = fixture.Match.Snapshot;
            return (snap.StateHash, snap.OffenseFlip,
                [.. snap.OffenseFlip!.CommittedPlay.Slots.Select(static s => $"{s.Slot}:{s.AlignmentMeters.X:R}:{s.AlignmentMeters.Y:R}")],
                [.. snap.OffenseFlip.CommittedPlay.Assignments.Select(static a => $"{a.Slot}:{a.Kind}:{a.Route}:{a.ZoneCenter.X:R}:{a.ZoneCenter.Y:R}")]);
        }

        (string Hash, OffensePlayFlipState? Flip, string[] SlotY, string[] Assignment) first = Run();
        (string Hash, OffensePlayFlipState? Flip, string[] SlotY, string[] Assignment) second = Run();
        Assert.Equal(first.Hash, second.Hash);
        Assert.NotNull(first.Flip);
        Assert.NotNull(second.Flip);
        Assert.Equal(first.SlotY, second.SlotY);
        Assert.Equal(first.Assignment, second.Assignment);
    }

    private static void AssertOffenseMatchesCommittedFlip(ExhibitionSnapshot snapshot, PlayDefinition committed)
    {
        MatchSnapshot active = Assert.IsType<MatchSnapshot>(snapshot.ActivePlaySnapshot);
        Assert.Equal(22, active.Players.Count);
        Assert.Equal(22, active.Players.Select(static p => p.PlayerId.Value).Distinct().Count());
        float lineWorldX = ScrimmageSpots.WorldX(snapshot.DownDistance.LineOfScrimmageYardsFromOwnGoal,
            snapshot.DownDistance.AttackSign);
        foreach (PlaySlot slot in committed.Slots)
        {
            PlayerSnapshot player = active.Players[slot.Slot];
            Assert.Equal(snapshot.DownDistance.AttackSign * slot.AlignmentMeters.Y, player.PositionMeters.Y, 1e-3f);
            Assert.Equal(lineWorldX + snapshot.DownDistance.AttackSign * slot.AlignmentMeters.X,
                player.PositionMeters.X, 1e-3f);
        }

        IntelligenceSnapshot projection = Assert.IsType<IntelligenceSnapshot>(active.Intelligence);
        PlayAssignment[] assignments = [.. committed.Assignments.OrderBy(static a => a.Slot)];
        for (int index = 0; index < assignments.Length; index++)
        {
            Assert.Equal(assignments[index].Kind, projection.Players[index].Kind);
            Assert.Equal(assignments[index].Route, projection.Players[index].Route);
            Assert.Equal(assignments[index].TargetSlot, projection.Players[index].TargetSlot);
        }
    }

    private static float AttackWorldY(float lineOfScrimmage, int attackSign, PlaySlot slot) =>
        attackSign * slot.AlignmentMeters.Y + lineOfScrimmage * 0f;

    private static (int Id, float X, float Y)[] Poses(ExhibitionSnapshot snapshot) =>
        [.. snapshot.ActivePlaySnapshot!.Players.Select(static p =>
            (p.PlayerId.Value, p.PositionMeters.X, p.PositionMeters.Y))];

    private static (IReadOnlyDictionary<string, PlayDefinition> Offense, IReadOnlyDictionary<string, PlayDefinition> Defense) LoadBooks()
    {
        (ImmutableArray<PlayDefinition> offense, ImmutableArray<PlayDefinition> defense) =
            ExhibitionFactory.LoadScrimmagePlaybooks(Path.Combine(ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays"));
        return (offense.ToDictionary(static p => p.Id, StringComparer.Ordinal),
            defense.ToDictionary(static p => p.Id, StringComparer.Ordinal));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ExhibitionSessionBundle _bundle;
        private readonly long[] _sequences = new long[2];

        internal Fixture(ControlMode homeControl, ControlMode awayControl, ulong seed)
        {
            var config = new ExhibitionConfig(
                "cascadia-timber", "harbor-sentinels",
                homeControl, awayControl,
                RulesetCatalog.Pro2025,
                Seed: seed,
                QuarterLengthSeconds: 360,
                OvertimeEnabled: false);
            _bundle = ExhibitionFactory.Create(config);
            Match = _bundle.Match;
            for (int i = 0; i < 3000 && (Match.Snapshot.Phase != ExhibitionPhase.PlaySelection || Match.Snapshot.DownDistance.IsKickoff); i++)
            {
                ExhibitionSnapshot snap = Match.Snapshot;
                if (snap.Phase == ExhibitionPhase.CoinToss)
                {
                    Submit(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss);
                }
                else if (snap.DownDistance.IsKickoff && snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap)
                {
                    Submit(snap.KickingTeam!.Value, ExhibitionCommandKind.KickIntent,
                        kick: new KickIntent(KickKind.Kickoff, 0.9f, 0f, 0.76f));
                }
                else
                {
                    Match.AdvanceOneTick();
                }
            }

            Assert.Equal(ExhibitionPhase.PlaySelection, Match.Snapshot.Phase);
        }

        internal ExhibitionMatch Match { get; }

        internal bool TrySubmit(TeamSide team, ExhibitionCommandKind kind, string? playId = null) =>
            TrySubmit(team, kind, playId, null);

        internal bool TrySubmit(TeamSide team, ExhibitionCommandKind kind, string? playId, KickIntent? kick)
        {
            ExhibitionSnapshot snap = Match.Snapshot;
            bool toss = kind == ExhibitionCommandKind.ChooseCoinToss;
            long seq = _sequences[(int)team] + 1;
            var cmd = new ExhibitionCommand(ContractVersion.Current, snap.MatchId, seq,
                new SimulationTick(snap.GameTick.Value + 1), team, kind, playId,
                toss ? CoinTossCall.Heads : null, toss ? CoinTossChoice.Receive : null, kick);
            if (!Match.Submit(team, cmd))
            {
                return false;
            }

            _sequences[(int)team] = seq;
            return true;
        }

        internal ExhibitionCommit Submit(TeamSide team, ExhibitionCommandKind kind, string? play = null,
            KickIntent? kick = null)
        {
            Assert.True(TrySubmit(team, kind, play, kick), $"{kind} rejected in {Match.Snapshot.Phase}.");
            return Match.AdvanceOneTick();
        }

        public void Dispose() => _bundle.Dispose();
    }
}

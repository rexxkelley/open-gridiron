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
/// Issue #23 (OGR-FILM-23): the additive pre-snap defensive reposition command. A legal request commits exactly one
/// defender's alignment after strength alignment; illegal requests are rejected before any state change and one
/// adjustment is allowed per snap. A reposition is a one-shot adjustment consumed by its rebuild: an audible, motion,
/// strength call or new defensive call restores the called alignment deterministically.
/// </summary>
public sealed class PreSnapRepositionTests
{
    private const string OffenseId = "shotgun-slants";
    private const string AudibleId = "two-minute-out";
    private const string DefenseId = "cover3";
    private const int DefenderPlayerId = 16;
    private const int DefenseIndex = 4;
    private static readonly Vector2 Target = new(5.2f, -4f);

    [Theory]
    [InlineData(1, DefensiveStrengthCall.Auto)]
    [InlineData(-1, DefensiveStrengthCall.Auto)]
    [InlineData(1, DefensiveStrengthCall.Flip)]
    public void LegalRepositionCommitsTheExactTargetInBothFieldDirections(int attackSign, DefensiveStrengthCall call)
    {
        PlayDefinition offense = PlaybookTestSupport.Load(OffenseId + ".offense.json");
        PlayDefinition defense = PlaybookTestSupport.Load(DefenseId + ".defense.json");
        const float los = 9f;
        var options = new PlayOptions(offense, defense, Seed: 23, LineOfScrimmageXMeters: los * attackSign,
            AttackSign: attackSign, FullField: true)
        {
            DefensiveStrengthCall = call,
            DefenderAlignmentOverride = new DefenderAlignmentOverride(DefenderPlayerId, Target)
        };
        using MatchRunner runner = PlayDrill.Create(options);

        MatchSnapshot snap = runner.Snapshot;
        PlayerSnapshot defender = snap.Players[DefenderPlayerId - 1];
        Assert.Equal(los * attackSign + attackSign * Target.X, defender.PositionMeters.X, 4);
        Assert.Equal(attackSign * Target.Y, defender.PositionMeters.Y, 4);
        Assert.Equal(0f, defender.PositionMeters.Z, 4);

        Assert.Empty(AlignmentValidator.Inspect(snap, offense, los * attackSign, attackSign,
            attackSign > 0 ? TeamSide.Home : TeamSide.Away, new SimulationTick(1)));

        // Only alignment changes: the defender keeps its called assignment and the authored play is untouched.
        PlayAssignment assignment = defense.Assignments.Single(candidate => candidate.Slot == DefenseIndex);
        PlayerAssignmentSnapshot row = snap.Intelligence!.Players[DefenderPlayerId - 1];
        Assert.Equal(assignment.Kind, row.Kind);
        Assert.Equal(assignment.TargetSlot, row.TargetSlot);
        Assert.Equal(assignment.Route, row.Route);
        Assert.Equal(assignment.DepthMeters, row.DepthMeters);
        Assert.Equal(new Vector2(4.2f, -3f), defense.Slots.Single(candidate => candidate.Slot == DefenseIndex)
            .AlignmentMeters);
    }

    [Fact]
    public void LegalRepositionMovesOnlyTheSelectedDefenderAndKeepsPersonnel()
    {
        using var fixture = new RepositionFixture();
        fixture.SelectBothPlaysAndEnterPreSnap();
        ExhibitionSnapshot before = fixture.Match.Snapshot;
        ImmutableArray<int> offenseBefore = Lineup(fixture.Match.ActiveOffenseLineup);
        ImmutableArray<int> defenseBefore = Lineup(fixture.Match.ActiveDefenseLineup);
        PlayerSnapshot[] playersBefore = before.ActivePlaySnapshot!.Players.ToArray();
        PlayerAssignmentSnapshot[] assignmentsBefore = before.ActivePlaySnapshot.Intelligence!.Players.ToArray();

        ExhibitionCommit commit = fixture.Submit(ScrimmageSpots.Other(fixture.Match.Snapshot.Possession),
            ExhibitionCommandKind.RepositionDefender, defenderPlayerId: DefenderPlayerId, alignment: Target);
        ExhibitionSnapshot after = commit.After;

        Assert.Equal(ExhibitionPhase.PreSnap, after.Phase);
        ExhibitionEvent accepted = Assert.Single(commit.Events.Where(static e =>
            e.Kind == ExhibitionEventKind.RepositionDefender));
        Assert.Equal(ScrimmageSpots.Other(before.Possession), accepted.Team);
        Assert.Equal(offenseBefore.ToArray(), Lineup(fixture.Match.ActiveOffenseLineup).ToArray());
        Assert.Equal(defenseBefore.ToArray(), Lineup(fixture.Match.ActiveDefenseLineup).ToArray());
        Assert.NotEqual(before.StateHash, after.StateHash);
        AssertAlignedAt(after, DefenderPlayerId, Target);

        PlayerSnapshot[] playersAfter = after.ActivePlaySnapshot!.Players.ToArray();
        for (int index = 0; index < playersAfter.Length; index++)
        {
            if (index == DefenderPlayerId - 1)
            {
                continue;
            }

            Assert.Equal(playersBefore[index].PositionMeters, playersAfter[index].PositionMeters);
            Assert.Equal(playersBefore[index].VelocityMetersPerSecond, playersAfter[index].VelocityMetersPerSecond);
            Assert.Equal(playersBefore[index].HeadingRadians, playersAfter[index].HeadingRadians);
        }

        PlayerAssignmentSnapshot[] assignmentsAfter = after.ActivePlaySnapshot.Intelligence!.Players.ToArray();
        Assert.Equal(assignmentsBefore.Length, assignmentsAfter.Length);
        for (int index = 0; index < assignmentsAfter.Length; index++)
        {
            Assert.Equal(assignmentsBefore[index].Player, assignmentsAfter[index].Player);
            Assert.Equal(assignmentsBefore[index].Kind, assignmentsAfter[index].Kind);
            Assert.Equal(assignmentsBefore[index].TargetSlot, assignmentsAfter[index].TargetSlot);
            Assert.Equal(assignmentsBefore[index].Route, assignmentsAfter[index].Route);
            Assert.Equal(assignmentsBefore[index].DepthMeters, assignmentsAfter[index].DepthMeters);
        }
    }

    [Fact]
    public void IllegalRepositionRequestsAreRejectedWithoutStateOrPersonnelChanges()
    {
        using var fixture = new RepositionFixture();
        TeamSide offense = fixture.Match.Snapshot.Possession;
        TeamSide defense = ScrimmageSpots.Other(offense);

        // Wrong phase: no plays are prepared yet.
        AssertRejectedWithoutMutation(fixture, defense, DefenderPlayerId, Target);

        fixture.SelectBothPlaysAndEnterPreSnap();
        string hash = fixture.Match.Snapshot.StateHash;
        ImmutableArray<int> offenseLineup = Lineup(fixture.Match.ActiveOffenseLineup);
        ImmutableArray<int> defenseLineup = Lineup(fixture.Match.ActiveDefenseLineup);
        string[] before = PlayerPositions(fixture.Match.Snapshot);

        // Wrong team, an offensive player, offside/neutral zone, out of bounds, out of range and a no-op are all
        // rejected by admission before any mutation.
        AssertRejectedWithoutMutation(fixture, offense, DefenderPlayerId, Target);
        AssertRejectedWithoutMutation(fixture, defense, 1, Target);
        AssertRejectedWithoutMutation(fixture, defense, 11, Target);
        AssertRejectedWithoutMutation(fixture, defense, 23, Target);
        AssertRejectedWithoutMutation(fixture, defense, 0, Target);
        AssertRejectedWithoutMutation(fixture, defense, DefenderPlayerId, new Vector2(0.1f, -4f));
        AssertRejectedWithoutMutation(fixture, defense, DefenderPlayerId, new Vector2(-1f, -4f));
        AssertRejectedWithoutMutation(fixture, defense, DefenderPlayerId, new Vector2(5.2f, 30f));
        AssertRejectedWithoutMutation(fixture, defense, DefenderPlayerId, new Vector2(55f, -4f));
        AssertRejectedWithoutMutation(fixture, defense, DefenderPlayerId, new Vector2(0.3f, 0f));
        AssertRejectedWithoutMutation(fixture, defense, DefenderPlayerId, new Vector2(4.2f, -3f));
        AssertMalformedRejectedWithoutMutation(fixture, defense, DefenderPlayerId, new Vector2(float.NaN, -4f));

        Assert.Equal(hash, fixture.Match.Snapshot.StateHash);
        Assert.Equal(offenseLineup.ToArray(), Lineup(fixture.Match.ActiveOffenseLineup).ToArray());
        Assert.Equal(defenseLineup.ToArray(), Lineup(fixture.Match.ActiveDefenseLineup).ToArray());
        Assert.Equal(before, PlayerPositions(fixture.Match.Snapshot));

        // One adjustment per snap: an accepted request blocks the next one.
        fixture.Submit(defense, ExhibitionCommandKind.RepositionDefender,
            defenderPlayerId: DefenderPlayerId, alignment: Target);
        string acceptedHash = fixture.Match.Snapshot.StateHash;
        Assert.False(fixture.TrySubmit(defense, ExhibitionCommandKind.RepositionDefender,
            defenderPlayerId: 15, alignment: new Vector2(2.6f, -4.6f)));
        Assert.Equal(acceptedHash, fixture.Match.Snapshot.StateHash);

        // Late: once the ball is snapped the window is closed.
        fixture.Submit(offense, ExhibitionCommandKind.Snap);
        AssertRejectedWithoutMutation(fixture, defense, DefenderPlayerId, new Vector2(6.2f, -5f));
    }

    [Fact]
    public void AiControlledDefenseRejectsReposition()
    {
        using var fixture = new RepositionFixture(ControlMode.Ai, ControlMode.Ai);
        fixture.AdvanceUntil(static snapshot => snapshot.Phase == ExhibitionPhase.PreSnap, 600);
        Assert.Equal(ExhibitionPhase.PreSnap, fixture.Match.Snapshot.Phase);
        TeamSide defense = ScrimmageSpots.Other(fixture.Match.Snapshot.Possession);
        AssertRejectedWithoutMutation(fixture, defense, DefenderPlayerId, Target);
    }

    [Fact]
    public void RepositionedDefenderSnapsFromTheNewSpotLegally()
    {
        using var fixture = new RepositionFixture();
        fixture.SelectBothPlaysAndEnterPreSnap();
        TeamSide offense = fixture.Match.Snapshot.Possession;
        TeamSide defense = ScrimmageSpots.Other(offense);
        fixture.Submit(defense, ExhibitionCommandKind.RepositionDefender,
            defenderPlayerId: DefenderPlayerId, alignment: Target);

        ExhibitionCommit snap = fixture.Submit(offense, ExhibitionCommandKind.Snap);
        Assert.Equal(ExhibitionPhase.LivePlay, snap.After.Phase);
        Assert.Contains(snap.Events, static e => e.Kind == ExhibitionEventKind.Snap);
        Assert.DoesNotContain(snap.Events, static e => e.Kind == ExhibitionEventKind.PenaltyFlagged);
        AssertAlignedAt(snap.After, DefenderPlayerId, Target);

        // The snap is legal because the committed defender is outside the neutral zone.
        float lineOfScrimmage = ScrimmageSpots.WorldX(snap.After.DownDistance.LineOfScrimmageYardsFromOwnGoal,
            snap.After.DownDistance.AttackSign);
        Assert.Empty(AlignmentValidator.Inspect(snap.After.ActivePlaySnapshot!, OffenseDefinition(),
            lineOfScrimmage, snap.After.DownDistance.AttackSign, offense, new SimulationTick(1)));
    }

    [Theory]
    [InlineData("audible")]
    [InlineData("strength")]
    public void RebuildClearsTheRepositionAndTwinRunsStayDeterministic(string rebuild)
    {
        (string[] hashes, float afterX, float afterY, string finalHash) Run()
        {
            using var fixture = new RepositionFixture();
            fixture.SelectBothPlaysAndEnterPreSnap();
            TeamSide offense = fixture.Match.Snapshot.Possession;
            TeamSide defense = ScrimmageSpots.Other(offense);
            var hashes = new List<string>();

            fixture.Submit(defense, ExhibitionCommandKind.RepositionDefender,
                defenderPlayerId: DefenderPlayerId, alignment: Target);
            hashes.Add(fixture.Match.Snapshot.StateHash);
            AssertAlignedAt(fixture.Match.Snapshot, DefenderPlayerId, Target);

            ExhibitionCommit rebuilt = rebuild == "audible"
                ? fixture.Submit(offense, ExhibitionCommandKind.Audible, AudibleId)
                : fixture.Submit(defense, ExhibitionCommandKind.SetDefensiveStrength,
                    strength: DefensiveStrengthCall.Flip);
            hashes.Add(rebuilt.After.StateHash);

            // The one-shot adjustment is consumed by the rebuild: the defender returns to the called alignment.
            Assert.NotEqual(Target, PlayLocalAlignment(rebuilt.After, DefenderPlayerId));
            Vector2 expected = ExpectedBaseAlignment(rebuild);
            Vector2 actual = PlayLocalAlignment(rebuilt.After, DefenderPlayerId);
            Assert.Equal(expected.X, actual.X, 4);
            Assert.Equal(expected.Y, actual.Y, 4);

            // The allowance is still spent for this snap even though the alignment was cleared.
            string rebuiltHash = fixture.Match.Snapshot.StateHash;
            Assert.False(fixture.TrySubmit(defense, ExhibitionCommandKind.RepositionDefender,
                defenderPlayerId: DefenderPlayerId, alignment: new Vector2(6.2f, -5f)));
            Assert.Equal(rebuiltHash, fixture.Match.Snapshot.StateHash);

            fixture.Submit(offense, ExhibitionCommandKind.Snap);
            for (int tick = 0; tick < 60 && fixture.Match.Snapshot.Phase == ExhibitionPhase.LivePlay; tick++)
            {
                hashes.Add(fixture.Match.AdvanceOneTick().After.StateHash);
            }

            Vector2 alignment = PlayLocalAlignment(fixture.Match.Snapshot, DefenderPlayerId);
            return ([.. hashes], alignment.X, alignment.Y, fixture.Match.Snapshot.StateHash);
        }

        (string[] hashes, float afterX, float afterY, string finalHash) first = Run();
        (string[] hashes, float afterX, float afterY, string finalHash) second = Run();

        Assert.Equal(first.hashes, second.hashes);
        Assert.Equal(first.afterX, second.afterX);
        Assert.Equal(first.afterY, second.afterY);
        Assert.Equal(first.finalHash, second.finalHash);
        Assert.NotEqual(Target.X, first.afterX);
        Assert.NotEqual(Target.Y, first.afterY);
    }

    [Fact]
    public void RepositionAllowanceResetsForTheNextSnap()
    {
        using var fixture = new RepositionFixture();
        fixture.SelectBothPlaysAndEnterPreSnap();
        TeamSide offense = fixture.Match.Snapshot.Possession;
        TeamSide defense = ScrimmageSpots.Other(offense);
        fixture.Submit(defense, ExhibitionCommandKind.RepositionDefender,
            defenderPlayerId: DefenderPlayerId, alignment: Target);
        fixture.Submit(offense, ExhibitionCommandKind.Snap);
        fixture.AdvanceUntil(static snapshot => snapshot.Phase == ExhibitionPhase.DeadBall, 2000);
        Assert.Equal(ExhibitionPhase.DeadBall, fixture.Match.Snapshot.Phase);
        fixture.AdvanceUntil(static snapshot => snapshot.Phase == ExhibitionPhase.PlaySelection, 300);
        Assert.Equal(ExhibitionPhase.PlaySelection, fixture.Match.Snapshot.Phase);

        fixture.SelectBothPlaysAndEnterPreSnap();
        Assert.True(fixture.TrySubmit(ScrimmageSpots.Other(fixture.Match.Snapshot.Possession),
            ExhibitionCommandKind.RepositionDefender, defenderPlayerId: DefenderPlayerId, alignment: Target));
    }

    [Fact]
    public void RepositionOverrideParticipatesInJsonAndContentDigest()
    {
        PlayDefinition offense = PlaybookTestSupport.Load(OffenseId + ".offense.json");
        PlayDefinition defense = PlaybookTestSupport.Load(DefenseId + ".defense.json");
        var baseline = new PlayOptions(offense, defense, Seed: 23);
        var repositioned = baseline with
        {
            DefenderAlignmentOverride = new DefenderAlignmentOverride(DefenderPlayerId, Target)
        };

        var jsonOptions = new JsonSerializerOptions
        {
            IncludeFields = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
        string json = JsonSerializer.Serialize(repositioned, jsonOptions);
        Assert.Contains("\"defenderAlignmentOverride\"", json, StringComparison.Ordinal);
        PlayOptions restored = Assert.IsType<PlayOptions>(JsonSerializer.Deserialize<PlayOptions>(json, jsonOptions));
        Assert.Equal(repositioned.DefenderAlignmentOverride, restored.DefenderAlignmentOverride);
        Assert.Equal(PlayDrill.ContentDigest(repositioned), PlayDrill.ContentDigest(restored));
        Assert.NotEqual(PlayDrill.ContentDigest(baseline), PlayDrill.ContentDigest(repositioned));

        string baselineJson = JsonSerializer.Serialize(baseline, jsonOptions);
        Assert.DoesNotContain("defenderAlignmentOverride", baselineJson, StringComparison.Ordinal);

        var offenseOverride = baseline with
        {
            DefenderAlignmentOverride = new DefenderAlignmentOverride(1, Target)
        };
        Assert.Throws<ArgumentException>(offenseOverride.Validate);
    }

    [Fact]
    public void PreSnapRepositionValidatorRejectsIllegalGeometryAndAcceptsBoundedShifts()
    {
        PlayDefinition offense = PlaybookTestSupport.Load(OffenseId + ".offense.json");
        PlayDefinition defense = PlaybookTestSupport.Load(DefenseId + ".defense.json");
        PlayDefinition aligned = DefensiveStrength.AlignedDefense(new PlayOptions(offense, defense));

        Assert.True(PreSnapReposition.TryValidate(offense, aligned,
            new DefenderAlignmentOverride(DefenderPlayerId, Target), out string reason), reason);
        Assert.False(PreSnapReposition.TryValidate(offense, aligned,
            new DefenderAlignmentOverride(DefenderPlayerId, new Vector2(0.1f, -4f)), out _));
        Assert.False(PreSnapReposition.TryValidate(offense, aligned,
            new DefenderAlignmentOverride(DefenderPlayerId, new Vector2(-4f, -4f)), out _));
        Assert.False(PreSnapReposition.TryValidate(offense, aligned,
            new DefenderAlignmentOverride(DefenderPlayerId, new Vector2(5.2f, 30f)), out _));
        Assert.False(PreSnapReposition.TryValidate(offense, aligned,
            new DefenderAlignmentOverride(DefenderPlayerId, new Vector2(5.2f, 4f) + new Vector2(20f, 0f)), out _));
        Assert.False(PreSnapReposition.TryValidate(offense, aligned,
            new DefenderAlignmentOverride(DefenderPlayerId, new Vector2(0.3f, 0f)), out _));
        Assert.False(PreSnapReposition.TryValidate(offense, aligned,
            new DefenderAlignmentOverride(1, Target), out _));
        Assert.False(PreSnapReposition.TryValidate(offense, aligned,
            new DefenderAlignmentOverride(23, Target), out _));
        Assert.False(PreSnapReposition.TryValidate(offense, aligned,
            new DefenderAlignmentOverride(DefenderPlayerId, new Vector2(4.2f, -3f)), out _));
        Assert.True(PreSnapReposition.TryValidate(offense, aligned,
            new DefenderAlignmentOverride(DefenderPlayerId, new Vector2(9.5f, -4f)), 45f, 1, out string goalReason),
            goalReason);
        Assert.False(PreSnapReposition.TryValidate(offense, aligned,
            new DefenderAlignmentOverride(DefenderPlayerId, new Vector2(10f, -4f)), 45f, 1, out _));
        Assert.Throws<ArgumentException>(() => PreSnapReposition.Apply(offense, aligned,
            new DefenderAlignmentOverride(DefenderPlayerId, new Vector2(0.1f, -4f))));

        // The aligned definition the runtime consumes carries the exact target and keeps the authored assignment.
        var options = new PlayOptions(offense, defense)
        {
            DefenderAlignmentOverride = new DefenderAlignmentOverride(DefenderPlayerId, Target)
        };
        PlayDefinition committed = DefensiveStrength.AlignedDefense(options);
        Assert.Equal(Target, committed.Slots.Single(slot => slot.Slot == DefenseIndex).AlignmentMeters);
        Assert.Equal(defense.Assignments.Single(assignment => assignment.Slot == DefenseIndex),
            committed.Assignments.Single(assignment => assignment.Slot == DefenseIndex));
    }

    private static PlayDefinition OffenseDefinition() =>
        PlaybookTestSupport.Load(OffenseId + ".offense.json");

    private static Vector2 PlayLocalAlignment(ExhibitionSnapshot snapshot, int playerId)
    {
        float lineOfScrimmage = ScrimmageSpots.WorldX(snapshot.DownDistance.LineOfScrimmageYardsFromOwnGoal,
            snapshot.DownDistance.AttackSign);
        PlayerSnapshot player = snapshot.ActivePlaySnapshot!.Players[playerId - 1];
        return new Vector2((player.PositionMeters.X - lineOfScrimmage) * snapshot.DownDistance.AttackSign,
            snapshot.DownDistance.AttackSign * player.PositionMeters.Y);
    }

    private static Vector2 ExpectedBaseAlignment(string rebuild)
    {
        PlayDefinition offense = PlaybookTestSupport.Load(
            (rebuild == "audible" ? AudibleId : OffenseId) + ".offense.json");
        PlayDefinition defense = PlaybookTestSupport.Load(DefenseId + ".defense.json");
        DefensiveStrengthCall call = rebuild == "audible" ? DefensiveStrengthCall.Auto : DefensiveStrengthCall.Flip;
        PlayDefinition aligned = DefensiveStrength.AlignedDefense(
            new PlayOptions(offense, defense) { DefensiveStrengthCall = call });
        return aligned.Slots.OrderBy(static slot => slot.Slot).ElementAt(DefenseIndex).AlignmentMeters;
    }

    private static void AssertAlignedAt(ExhibitionSnapshot snapshot, int playerId, Vector2 alignment)
    {
        Vector2 actual = PlayLocalAlignment(snapshot, playerId);
        Assert.Equal(alignment.X, actual.X, 4);
        Assert.Equal(alignment.Y, actual.Y, 4);
        Assert.Equal(0f, snapshot.ActivePlaySnapshot!.Players[playerId - 1].PositionMeters.Z, 4);
    }

    private static ImmutableArray<int> Lineup(ImmutableArray<RosterPlayerDefinition> lineup) =>
        [.. lineup.Select(static player => player.PlayerId.Value).Order()];

    private static string[] PlayerPositions(ExhibitionSnapshot snapshot) =>
        [.. snapshot.ActivePlaySnapshot!.Players.Select(static player =>
            $"{player.PositionMeters.X:R}/{player.PositionMeters.Y:R}/{player.PositionMeters.Z:R}")];

    private static void AssertRejectedWithoutMutation(RepositionFixture fixture, TeamSide team, int playerId,
        Vector2 alignment)
    {
        string hash = fixture.Match.Snapshot.StateHash;
        ImmutableArray<int> offense = Lineup(fixture.Match.ActiveOffenseLineup);
        ImmutableArray<int> defense = Lineup(fixture.Match.ActiveDefenseLineup);
        Assert.False(fixture.TrySubmit(team, ExhibitionCommandKind.RepositionDefender,
            defenderPlayerId: playerId, alignment: alignment));
        Assert.Equal(hash, fixture.Match.Snapshot.StateHash);
        Assert.Equal(offense.ToArray(), Lineup(fixture.Match.ActiveOffenseLineup).ToArray());
        Assert.Equal(defense.ToArray(), Lineup(fixture.Match.ActiveDefenseLineup).ToArray());
    }

    private static void AssertMalformedRejectedWithoutMutation(RepositionFixture fixture, TeamSide team, int playerId,
        Vector2 alignment)
    {
        string hash = fixture.Match.Snapshot.StateHash;
        var command = new ExhibitionCommand(ContractVersion.Current, fixture.Match.Snapshot.MatchId, 999,
            new SimulationTick(fixture.Match.Snapshot.GameTick.Value + 1), team,
            ExhibitionCommandKind.RepositionDefender)
        {
            DefenderPlayerId = playerId,
            DefenderAlignmentMeters = alignment
        };
        Assert.False(command.IsWellFormed());
        Assert.False(fixture.Match.Submit(team, command));
        Assert.Equal(hash, fixture.Match.Snapshot.StateHash);

        // Reposition payloads cannot ride on any other game command.
        var snapWithReposition = new ExhibitionCommand(ContractVersion.Current, fixture.Match.Snapshot.MatchId, 1000,
            new SimulationTick(fixture.Match.Snapshot.GameTick.Value + 1), team, ExhibitionCommandKind.Snap)
        {
            DefenderPlayerId = playerId,
            DefenderAlignmentMeters = alignment
        };
        Assert.False(snapWithReposition.IsWellFormed());
        Assert.False(fixture.Match.Submit(team, snapWithReposition));
        Assert.Equal(hash, fixture.Match.Snapshot.StateHash);
    }

    private sealed class RepositionFixture : IDisposable
    {
        private readonly ExhibitionSessionBundle _bundle;
        private readonly long[] _sequences = new long[2];

        internal RepositionFixture(ControlMode homeControl = ControlMode.Human,
            ControlMode awayControl = ControlMode.Human, ulong seed = 2323)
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
            int? defenderPlayerId = null, Vector2? alignment = null, DefensiveStrengthCall? strength = null,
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
                DefenderPlayerId = defenderPlayerId,
                DefenderAlignmentMeters = alignment
            };
            if (!Match.Submit(team, command))
            {
                return false;
            }

            _sequences[(int)team] = sequence;
            return true;
        }

        internal ExhibitionCommit Submit(TeamSide team, ExhibitionCommandKind kind, string? playId = null,
            int? defenderPlayerId = null, Vector2? alignment = null, DefensiveStrengthCall? strength = null,
            KickIntent? kick = null)
        {
            Assert.True(TrySubmit(team, kind, playId, defenderPlayerId, alignment, strength, kick),
                $"{kind} rejected in {Match.Snapshot.Phase}.");
            return Match.AdvanceOneTick();
        }

        internal void SelectBothPlaysAndEnterPreSnap()
        {
            TeamSide offense = Match.Snapshot.Possession;
            Submit(offense, ExhibitionCommandKind.SelectOffensePlay, OffenseId);
            Submit(ScrimmageSpots.Other(offense), ExhibitionCommandKind.SelectDefensePlay, DefenseId);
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

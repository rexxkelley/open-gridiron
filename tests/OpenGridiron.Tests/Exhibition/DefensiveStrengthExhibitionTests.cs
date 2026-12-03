// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>
/// Issue #20: the exhibition authority publishes the strength alignment pre-snap and accepts a validated defensive
/// Flip override that re-aligns the prepared play before the snap.
/// </summary>
public sealed class DefensiveStrengthExhibitionTests
{
    [Fact]
    public void PreSnapPublishesStrengthAndOnlyTheDefenseMayFlipIt()
    {
        using var fixture = new Fixture();
        TeamSide offense = fixture.Match.Snapshot.Possession;
        TeamSide defense = ScrimmageSpots.Other(offense);
        fixture.Submit(offense, ExhibitionCommandKind.SelectOffensePlay, "shotgun-mesh");
        fixture.Submit(defense, ExhibitionCommandKind.SelectDefensePlay, "cover3");
        Assert.Equal(ExhibitionPhase.PreSnap, fixture.Match.Snapshot.Phase);

        DefensiveStrengthState auto = Assert.IsType<DefensiveStrengthState>(fixture.Match.Snapshot.DefensiveStrength);
        Assert.Equal(new DefensiveStrengthState(StrengthSide.Right, StrengthReason.TightEnd,
            DefensiveStrengthCall.Auto, StrengthSide.Right, Mirrored: true, Eligible: true), auto);
        float[] autoDefenseY = DefenseLateral(fixture.Match.Snapshot);

        // The offense cannot set the defense's strength, and strength calls cannot ride on other commands.
        string before = fixture.Match.Snapshot.StateHash;
        Assert.False(fixture.TrySubmit(offense, ExhibitionCommandKind.SetDefensiveStrength, DefensiveStrengthCall.Flip));
        Assert.False(fixture.TrySubmit(defense, ExhibitionCommandKind.SetDefensiveStrength, DefensiveStrengthCall.Auto));
        Assert.False(fixture.TrySubmit(defense, ExhibitionCommandKind.SetDefensiveStrength, (DefensiveStrengthCall)7));
        Assert.False(fixture.TrySubmit(defense, ExhibitionCommandKind.CallTimeout, DefensiveStrengthCall.Flip));
        Assert.Equal(before, fixture.Match.Snapshot.StateHash);

        ExhibitionCommit flipped = fixture.Submit(defense, ExhibitionCommandKind.SetDefensiveStrength,
            strength: DefensiveStrengthCall.Flip);
        Assert.Equal(ExhibitionPhase.PreSnap, flipped.After.Phase);
        Assert.Equal(new DefensiveStrengthState(StrengthSide.Right, StrengthReason.TightEnd,
            DefensiveStrengthCall.Flip, StrengthSide.Left, Mirrored: false, Eligible: true), flipped.After.DefensiveStrength);
        float[] flippedDefenseY = DefenseLateral(flipped.After);
        for (int i = 0; i < autoDefenseY.Length; i++)
        {
            Assert.Equal(-autoDefenseY[i], flippedDefenseY[i], 1e-3f);
        }

        // The re-aligned play still snaps normally.
        fixture.Submit(offense, ExhibitionCommandKind.Snap);
        Assert.Equal(ExhibitionPhase.LivePlay, fixture.Match.Snapshot.Phase);

        // Strength is a pre-snap adjustment only; the live play state must not change.
        string liveHash = fixture.Match.Snapshot.StateHash;
        Assert.False(fixture.TrySubmit(defense, ExhibitionCommandKind.SetDefensiveStrength,
            DefensiveStrengthCall.Auto));
        Assert.Equal(liveHash, fixture.Match.Snapshot.StateHash);
    }

    [Fact]
    public void ExhibitionCanSelectAndSnapABuiltInCoverageCall()
    {
        using var fixture = new Fixture(includeCoverageV2: true);
        TeamSide offense = fixture.Match.Snapshot.Possession;
        TeamSide defense = ScrimmageSpots.Other(offense);
        Assert.Contains("v2-cover-1", fixture.Match.DefensePlayIds);
        fixture.Submit(offense, ExhibitionCommandKind.SelectOffensePlay, "shotgun-trips-stick");
        fixture.Submit(defense, ExhibitionCommandKind.SelectDefensePlay, "v2-cover-1");
        Assert.Equal(ExhibitionPhase.PreSnap, fixture.Match.Snapshot.Phase);
        Assert.Equal("v2-cover-1", fixture.Match.Snapshot.SelectedDefensePlayId);
        Assert.Contains(fixture.Match.Snapshot.ActivePlaySnapshot!.Intelligence!.Players,
            row => row.Player.Value > 11 && row.Kind == AssignmentKind.ManCover);
        fixture.Submit(offense, ExhibitionCommandKind.Snap);
        Assert.Equal(ExhibitionPhase.LivePlay, fixture.Match.Snapshot.Phase);
        for (int i = 0; i < 10; i++) fixture.Match.AdvanceOneTick();
        Assert.True(fixture.Match.Snapshot.ActivePlaySnapshot!.Tick.Value >= 10);
    }

    [Fact]
    public void SameCommandStreamProducesTheSameStrengthAndHashes()
    {
        static (DefensiveStrengthState? State, string Hash) Run()
        {
            using var fixture = new Fixture();
            TeamSide offense = fixture.Match.Snapshot.Possession;
            TeamSide defense = ScrimmageSpots.Other(offense);
            fixture.Submit(offense, ExhibitionCommandKind.SelectOffensePlay, "two-minute-out");
            fixture.Submit(defense, ExhibitionCommandKind.SelectDefensePlay, "nickel-split-field");
            fixture.Submit(defense, ExhibitionCommandKind.SetDefensiveStrength, strength: DefensiveStrengthCall.Flip);
            return (fixture.Match.Snapshot.DefensiveStrength, fixture.Match.Snapshot.StateHash);
        }

        (DefensiveStrengthState? State, string Hash) first = Run();
        (DefensiveStrengthState? State, string Hash) second = Run();
        Assert.Equal(first, second);
        Assert.True(first.State!.Mirrored);
        Assert.Equal(StrengthReason.TightEnd, first.State.Reason);
    }

    private static float[] DefenseLateral(ExhibitionSnapshot snap) =>
        [.. snap.ActivePlaySnapshot!.Players.Where(static p => p.TeamId.Value == 2)
            .OrderBy(static p => p.PlayerId.Value).Select(static p => p.PositionMeters.Y)];

    private sealed class Fixture : IDisposable
    {
        private readonly ExhibitionSessionBundle _bundle;
        private readonly long[] _sequences = new long[2];

        internal Fixture(bool includeCoverageV2 = false)
        {
            var config = new ExhibitionConfig(
                "cascadia-timber", "harbor-sentinels",
                ControlMode.Human, ControlMode.Human,
                RulesetCatalog.Pro2025,
                Seed: 2020,
                QuarterLengthSeconds: 360,
                OvertimeEnabled: false);
            _bundle = ExhibitionFactory.Create(config, includeCoverageV2: includeCoverageV2);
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

        internal bool TrySubmit(TeamSide team, ExhibitionCommandKind kind, DefensiveStrengthCall strength) =>
            TrySubmit(team, kind, null, null, strength);

        internal bool TrySubmit(TeamSide team, ExhibitionCommandKind kind, string? playId, KickIntent? kick,
            DefensiveStrengthCall? strength)
        {
            ExhibitionSnapshot snap = Match.Snapshot;
            bool toss = kind == ExhibitionCommandKind.ChooseCoinToss;
            long seq = _sequences[(int)team] + 1;
            var cmd = new ExhibitionCommand(ContractVersion.Current, snap.MatchId, seq,
                new SimulationTick(snap.GameTick.Value + 1), team, kind, playId,
                toss ? CoinTossCall.Heads : null, toss ? CoinTossChoice.Receive : null, kick)
            {
                StrengthCall = strength
            };
            if (!Match.Submit(team, cmd))
            {
                return false;
            }

            _sequences[(int)team] = seq;
            return true;
        }

        internal ExhibitionCommit Submit(TeamSide team, ExhibitionCommandKind kind, string? play = null,
            KickIntent? kick = null, DefensiveStrengthCall? strength = null)
        {
            Assert.True(TrySubmit(team, kind, play, kick, strength), $"{kind} rejected in {Match.Snapshot.Phase}.");
            return Match.AdvanceOneTick();
        }

        public void Dispose() => _bundle.Dispose();
    }
}

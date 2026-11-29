// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Strategy;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>
/// Issue #24 (OGR-FILM-24): a visiting offense pays a fixed, committed silent-count cost when it
/// enters a pressured pre-snap; the same home possession pays nothing. The scenario runs headless
/// with no audio subsystem, proving the simulation does not depend on presentation audio.
/// </summary>
public sealed class HomeFieldPressureExhibitionTests
{
    [Fact]
    public void VisitingOffensePaysTheFixedCadenceAndHomeOffenseDoesNot()
    {
        (ExhibitionSnapshot visitorBefore, ExhibitionSnapshot visitorAfter) = RunToPreSnap(homeReceives: false);
        (ExhibitionSnapshot homeBefore, ExhibitionSnapshot homeAfter) = RunToPreSnap(homeReceives: true);

        Assert.Equal(ExhibitionPhase.PreSnap, visitorAfter.Phase);
        Assert.Equal(ExhibitionPhase.PreSnap, homeAfter.Phase);
        Assert.Equal(TeamSide.Away, visitorAfter.Possession);
        Assert.Equal(TeamSide.Home, homeAfter.Possession);
        Assert.Equal(4, visitorAfter.GameClock.Quarter);
        Assert.Equal(4, homeAfter.GameClock.Quarter);

        HomeFieldPressureAssessment visitorPressure = HomeFieldPressureEvaluator.Evaluate(visitorAfter);
        Assert.True(visitorPressure.Applies);
        Assert.Equal(HomeFieldPressureEvaluator.MaxCadenceTicks, visitorPressure.CadenceTicks);
        int visitorCost = visitorBefore.PlayClock.RemainingTicks - visitorAfter.PlayClock.RemainingTicks;
        Assert.Equal(1 + visitorPressure.CadenceTicks, visitorCost);

        HomeFieldPressureAssessment homePressure = HomeFieldPressureEvaluator.Evaluate(homeAfter);
        Assert.False(homePressure.Applies);
        Assert.Equal(0, homePressure.CadenceTicks);
        int homeCost = homeBefore.PlayClock.RemainingTicks - homeAfter.PlayClock.RemainingTicks;
        Assert.Equal(0, homeCost);
    }

    [Fact]
    public void NeutralSiteExhibitionChargesNothing()
    {
        (ExhibitionSnapshot before, ExhibitionSnapshot after) = RunToPreSnap(homeReceives: false, neutralSite: true);

        Assert.Equal(ExhibitionPhase.PreSnap, after.Phase);
        Assert.Equal(TeamSide.Away, after.Possession);
        Assert.False(HomeFieldPressureEvaluator.Evaluate(after).Applies);
        Assert.Equal(1, before.PlayClock.RemainingTicks - after.PlayClock.RemainingTicks);
    }

    [Fact]
    public void SamePressureScenarioCommitsTheSamePreSnapStateHash()
    {
        (ExhibitionSnapshot firstBefore, ExhibitionSnapshot firstAfter) = RunToPreSnap(homeReceives: false);
        (ExhibitionSnapshot secondBefore, ExhibitionSnapshot secondAfter) = RunToPreSnap(homeReceives: false);

        Assert.Equal(firstBefore.PlayClock.RemainingTicks, secondBefore.PlayClock.RemainingTicks);
        Assert.Equal(firstAfter.PlayClock.RemainingTicks, secondAfter.PlayClock.RemainingTicks);
        Assert.Equal(firstAfter.StateHash, secondAfter.StateHash);
    }

    [Fact]
    public void RebuildingTheSamePreSnapDoesNotChargeCadenceAgain()
    {
        RunToPreSnap(homeReceives: false, verify: (match, sequences) =>
        {
            ExhibitionSnapshot before = match.Snapshot;
            Assert.True(HomeFieldPressureEvaluator.Evaluate(before).Applies);
            ExhibitionCommit rebuilt = Submit(match, sequences, TeamSide.Away, ExhibitionCommandKind.Audible,
                playId: "shotgun-verticals");
            Assert.Equal(ExhibitionPhase.PreSnap, rebuilt.After.Phase);
            Assert.Equal("shotgun-verticals", rebuilt.After.SelectedOffensePlayId);
            Assert.NotEqual(before.ActivePlaySnapshot!.MatchId, rebuilt.After.ActivePlaySnapshot!.MatchId);
            Assert.Equal(1, before.PlayClock.RemainingTicks - rebuilt.After.PlayClock.RemainingTicks);
        });
    }

    private static (ExhibitionSnapshot Before, ExhibitionSnapshot After) RunToPreSnap(
        bool homeReceives, bool neutralSite = false, Action<ExhibitionMatch, long[]>? verify = null)
    {
        (ImmutableArray<PlayDefinition> offense, ImmutableArray<PlayDefinition> defense) =
            ExhibitionFactory.LoadScrimmagePlaybooks(
                Path.Combine(ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays"));
        const string offenseId = "shotgun-slants";
        const string defenseId = "cover2";
        Assert.Contains(offense, play => play.Id == offenseId);
        Assert.Contains(defense, play => play.Id == defenseId);

        var config = new ExhibitionConfig(
            "cascadia-timber",
            "harbor-sentinels",
            HomeControl: ControlMode.Ai,
            AwayControl: homeReceives ? ControlMode.Human : ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025 with { Id = "test-home-field-pressure" },
            Seed: 2,
            QuarterLengthSeconds: 180,
            OvertimeEnabled: false)
        {
            NeutralSite = neutralSite
        };
        using var match = new ExhibitionMatch(config, offense, defense,
            progression: new FastForwardToFourthQuarter(),
            coach: new FixedCoach(offenseId, defenseId));
        var sequences = new long[2];

        AdvanceUntil(match, static snapshot => snapshot.Phase == ExhibitionPhase.CoinToss, 100);
        if (homeReceives)
        {
            Submit(match, sequences, TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Defer);
        }

        AdvanceUntil(match, static snapshot =>
            snapshot.Phase == ExhibitionPhase.PlaySelection && !snapshot.DownDistance.IsKickoff, 20_000);

        ExhibitionCommit prepared = match.AdvanceOneTick();
        if (prepared.After.Phase == ExhibitionPhase.PlaySelection)
        {
            Assert.Equal(TeamSide.Home, prepared.After.Possession);
            prepared = Submit(match, sequences, TeamSide.Away, ExhibitionCommandKind.SelectDefensePlay,
                playId: defenseId);
        }

        Assert.Equal(ExhibitionPhase.PreSnap, prepared.After.Phase);
        Assert.Equal(4, prepared.After.GameClock.Quarter);
        verify?.Invoke(match, sequences);
        return (prepared.Before, prepared.After);
    }

    private static ExhibitionCommit Submit(
        ExhibitionMatch match,
        long[] sequences,
        TeamSide team,
        ExhibitionCommandKind kind,
        string? playId = null,
        CoinTossCall? tossCall = null,
        CoinTossChoice? tossChoice = null)
    {
        ExhibitionSnapshot snapshot = match.Snapshot;
        long sequence = ++sequences[(int)team];
        var command = new ExhibitionCommand(
            ContractVersion.Current,
            snapshot.MatchId,
            sequence,
            new SimulationTick(snapshot.GameTick.Value + 1),
            team,
            kind,
            playId,
            tossCall,
            tossChoice);
        Assert.True(match.Submit(team, command), $"{kind} rejected in {snapshot.Phase}.");
        return match.AdvanceOneTick();
    }

    private static void AdvanceUntil(ExhibitionMatch match, Func<ExhibitionSnapshot, bool> ready, int maxTicks)
    {
        for (int tick = 0; tick < maxTicks && !ready(match.Snapshot); tick++)
        {
            match.AdvanceOneTick();
        }

        Assert.True(ready(match.Snapshot),
            $"Unexpected phase {match.Snapshot.Phase} in quarter {match.Snapshot.GameClock.Quarter}.");
    }

    /// <summary>Fast-forwards the first live clock into a loud fourth-quarter context.</summary>
    private sealed class FastForwardToFourthQuarter : IGameProgression
    {
        private readonly BaselineGameProgression _inner = new();

        public GameClockState TickClock(GameClockState clock)
        {
            if (clock.Quarter < 4)
            {
                return clock with
                {
                    Quarter = 4,
                    RemainingTicks = 300 * ExhibitionMatch.TickRateHz,
                    Running = true,
                    TwoMinuteWarningTriggered = true
                };
            }

            return _inner.TickClock(clock);
        }

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign) =>
            _inner.StartSeries(yardsFromOwnGoal, attackSign);

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _inner.NextDown(previous, ruling);
    }

    private sealed class FixedCoach(string offenseId, string defenseId) : ISituationalAiCoach
    {
        public string SelectPlay(ExhibitionSnapshot snapshot, TeamSide team, bool isOffense,
            ImmutableArray<string> choices, ulong seed) => isOffense ? offenseId : defenseId;
    }
}

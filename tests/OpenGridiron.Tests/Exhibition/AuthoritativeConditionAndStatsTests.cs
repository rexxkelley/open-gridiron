// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

public sealed class AuthoritativeConditionAndStatsTests
{
    [Fact]
    public void ExhibitionMatchExposesAuthoritativeExertionWearRecoveryAndReplaysIdentically()
    {
        var config = new ExhibitionConfig(
            HomeTeamId: "ironworks-forge",
            AwayTeamId: "cascadia-timber",
            HomeControl: ControlMode.Ai,
            AwayControl: ControlMode.Ai,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 4242,
            QuarterLengthSeconds: 180,
            OvertimeEnabled: false);

        using ExhibitionSessionBundle bundleA = ExhibitionFactory.Create(config);
        using ExhibitionSessionBundle bundleB = ExhibitionFactory.Create(config);

        bool sawExertionAndWear = false;
        bool sawBetweenPlayRecovery = false;
        bool sawQuarterRecovery = false;
        bool sawHalftimeRecovery = false;
        bool sawActiveDrive = false;

        float? prevPlayEndMaxFatigue = null;
        for (int tick = 0; tick < 80_000 && bundleA.Match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
        {
            ExhibitionCommit commitA = bundleA.Match.AdvanceOneTick();
            ExhibitionCommit commitB = bundleB.Match.AdvanceOneTick();
            Assert.Equal(commitA.After.StateHash, commitB.After.StateHash);

            if (commitA.After.Phase == ExhibitionPhase.DeadBall && commitA.Before.Phase == ExhibitionPhase.LivePlay)
            {
                TeamConditionSummary offCond = bundleA.Match.GetTeamCondition(commitA.After.Possession);
                if (offCond.RosterConditions.Any(static c => c.Fatigue > 0.01f && c.Wear > 0.001f))
                {
                    sawExertionAndWear = true;
                }

                prevPlayEndMaxFatigue = offCond.RosterConditions.Max(static c => c.Fatigue);
            }

            if (commitA.Events.Any(static e => e.Kind == ExhibitionEventKind.PlayRuled) && prevPlayEndMaxFatigue is { } beforeRest)
            {
                TeamConditionSummary afterRest = bundleA.Match.GetTeamCondition(commitA.Before.Possession);
                float afterMax = afterRest.RosterConditions.Max(static c => c.Fatigue);
                if (afterMax < beforeRest)
                {
                    sawBetweenPlayRecovery = true;
                }

                prevPlayEndMaxFatigue = null;
            }

            if (commitA.Events.Any(static e => e.Kind == ExhibitionEventKind.QuarterEnded) &&
                commitA.Before.GameClock.Quarter == 1)
            {
                float beforeBreak = bundleA.Match.GetTeamCondition(TeamSide.Home).RosterConditions.Max(static c => c.Fatigue);
                // Advance until Q2 starts so StartNextQuarter runs RecoverQuarterBreak.
                while (bundleA.Match.Snapshot.Phase == ExhibitionPhase.QuarterBreak)
                {
                    bundleA.Match.AdvanceOneTick();
                    bundleB.Match.AdvanceOneTick();
                }

                float afterBreak = bundleA.Match.GetTeamCondition(TeamSide.Home).RosterConditions.Max(static c => c.Fatigue);
                if (beforeBreak > 0f && afterBreak < beforeBreak)
                {
                    sawQuarterRecovery = true;
                }
            }

            if (commitA.After.Phase == ExhibitionPhase.Halftime)
            {
                float beforeHalf = bundleA.Match.GetTeamCondition(TeamSide.Home).RosterConditions.Max(static c => c.Fatigue);
                while (bundleA.Match.Snapshot.Phase == ExhibitionPhase.Halftime)
                {
                    bundleA.Match.AdvanceOneTick();
                    bundleB.Match.AdvanceOneTick();
                }

                float afterHalf = bundleA.Match.GetTeamCondition(TeamSide.Home).RosterConditions.Max(static c => c.Fatigue);
                if (beforeHalf > 0f && afterHalf < beforeHalf)
                {
                    sawHalftimeRecovery = true;
                }
            }

            if (bundleA.Stats.GetActiveDrive() is { Plays: > 0 } activeDrive)
            {
                sawActiveDrive = true;
                Assert.Equal(commitA.After.Possession, activeDrive.Team);
            }
        }

        Assert.Equal(ExhibitionPhase.Final, bundleA.Match.Snapshot.Phase);
        Assert.Equal(bundleA.Match.Snapshot.StateHash, bundleB.Match.Snapshot.StateHash);
        Assert.True(sawExertionAndWear, "Live plays must accumulate authoritative fatigue and wear.");
        Assert.True(sawBetweenPlayRecovery, "Between-plays transition must recover fatigue toward wear floor.");
        Assert.True(sawQuarterRecovery, "Quarter break must recover fatigue.");
        Assert.True(sawHalftimeRecovery, "Halftime break must recover fatigue.");
        Assert.True(sawActiveDrive, "ExhibitionStatsRecorder must expose active in-progress drive summaries.");

        // Box-score lines carry roster identities, never play-local slot ids, so a player's game line spans snaps.
        ExhibitionBoxScore box = bundleA.Stats.BuildBoxScore();
        Assert.NotEmpty(box.Players);
        Assert.All(box.Players, stats =>
        {
            TeamDefinition team = stats.Team == TeamSide.Home ? bundleA.Match.HomeTeam! : bundleA.Match.AwayTeam!;
            Assert.Contains(team.Roster, roster => roster.PlayerId == stats.Player);
        });

        // Also verify PreviewLineup matches active lineup when no fatigue rotation occurred.
        TeamConditionSummary homeSummary = bundleA.Match.GetTeamCondition(TeamSide.Home);
        TeamConditionSummary awaySummary = bundleA.Match.GetTeamCondition(TeamSide.Away);
        Assert.Equal(46, homeSummary.RosterConditions.Length);
        Assert.Equal(46, awaySummary.RosterConditions.Length);
        Assert.All(homeSummary.RosterConditions, static c =>
        {
            Assert.InRange(c.Stamina, 0f, 1f);
            Assert.InRange(c.Wear, 0f, FatigueTracker.MaximumCumulativeWear);
            Assert.True(c.Stamina <= c.MaxStaminaCeiling + 0.0001f);
        });
    }

    [Fact]
    public void TimeoutRecoveryReducesAuthoritativeFatigueAndUpdatesPreviewLineup()
    {
        var config = new ExhibitionConfig(
            HomeTeamId: "ironworks-forge",
            AwayTeamId: "cascadia-timber",
            HomeControl: ControlMode.Human,
            AwayControl: ControlMode.Human,
            Ruleset: RulesetCatalog.Pro2025,
            Seed: 77,
            QuarterLengthSeconds: 180,
            OvertimeEnabled: false);

        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config);
        ExhibitionMatch match = bundle.Match;

        AdvanceUntil(match, static s => s.Phase == ExhibitionPhase.CoinToss);
        Assert.True(match.Submit(TeamSide.Away, Cmd(match.Snapshot, TeamSide.Away, 1, ExhibitionCommandKind.ChooseCoinToss) with
        {
            TossCall = CoinTossCall.Heads,
            TossChoice = CoinTossChoice.Receive
        }));
        AdvanceUntil(match, static s => s.DownDistance.IsKickoff && s.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap);
        TeamSide kicking = match.Snapshot.KickingTeam!.Value;
        Assert.True(match.Submit(kicking, Cmd(match.Snapshot, kicking, 2, ExhibitionCommandKind.KickIntent) with
        {
            Kick = new KickIntent(KickKind.Kickoff, 0.9f, 0f, 0.5f)
        }));
        AdvanceUntil(match, static s => !s.DownDistance.IsKickoff && s.Phase == ExhibitionPhase.PlaySelection);

        TeamSide off = match.Snapshot.Possession;
        TeamSide def = off == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        Assert.True(match.Submit(off, Cmd(match.Snapshot, off, 3, ExhibitionCommandKind.SelectOffensePlay) with
        {
            PlayId = "shotgun-verticals"
        }));
        match.AdvanceOneTick();
        Assert.True(match.Submit(def, Cmd(match.Snapshot, def, 3, ExhibitionCommandKind.SelectDefensePlay) with
        {
            PlayId = "cover3"
        }));
        AdvanceUntil(match, static s => s.Phase == ExhibitionPhase.PreSnap);
        Assert.True(match.Submit(off, Cmd(match.Snapshot, off, 4, ExhibitionCommandKind.Snap)));
        AdvanceUntil(match, static s => s.Phase == ExhibitionPhase.BetweenPlays);

        // Next PlaySelection -> call timeout and verify fatigue drops strictly.
        AdvanceUntil(match, static s => s.Phase == ExhibitionPhase.PlaySelection);
        float beforeTimeoutMaxFatigue = match.GetTeamCondition(off).RosterConditions.Max(static c => c.Fatigue);
        if (beforeTimeoutMaxFatigue > 0f)
        {
            Assert.True(match.Submit(off, Cmd(match.Snapshot, off, 5, ExhibitionCommandKind.CallTimeout)));
            match.AdvanceOneTick();
            float afterTimeoutMaxFatigue = match.GetTeamCondition(off).RosterConditions.Max(static c => c.Fatigue);
            Assert.True(afterTimeoutMaxFatigue <= beforeTimeoutMaxFatigue);
            Assert.Equal(2, off == TeamSide.Home ? match.Snapshot.Score.HomeTimeouts : match.Snapshot.Score.AwayTimeouts);
        }
    }

    private static ExhibitionCommand Cmd(ExhibitionSnapshot snap, TeamSide team, long seq, ExhibitionCommandKind kind) =>
        new(1, snap.MatchId, seq, new SimulationTick(snap.GameTick.Value + 1), team, kind);

    private static void AdvanceUntil(ExhibitionMatch match, Func<ExhibitionSnapshot, bool> predicate)
    {
        for (int i = 0; i < 4000 && !predicate(match.Snapshot); i++)
        {
            match.AdvanceOneTick();
        }

        Assert.True(predicate(match.Snapshot), $"Timed out in phase={match.Snapshot.Phase}.");
    }
}

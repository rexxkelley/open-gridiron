// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

public sealed class LiveKickIntegrationTests
{
    [Fact]
    public void Kickoff_BecomesLiveAndPublishesTwentyTwoMovingPlayers()
    {
        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(GameConfig(seed: 5601));
        ExhibitionMatch match = bundle.Match;

        KickLiveSnapshot? first = null;
        for (int tick = 0; tick < 600 && first is null; tick++)
        {
            first = match.AdvanceOneTick().After.KickLive;
        }

        Assert.NotNull(first);
        Assert.Equal(ExhibitionPhase.LivePlay, match.Snapshot.Phase);
        Assert.True(match.Snapshot.DownDistance.IsKickoff);
        Assert.Equal(22, first.Players.Players.Count);
        Assert.NotNull(first.ControlledPlayer);
        first.Validate();

        Vector3[] start = [.. first.Players.Players.Select(static player => player.PositionMeters)];
        KickLiveSnapshot? latest = first;
        int moved = 0;
        for (int tick = 0; tick < 600; tick++)
        {
            ExhibitionCommit commit = match.AdvanceOneTick();
            latest = commit.After.KickLive;
            if (latest is null)
            {
                break;
            }

            moved = latest.Players.Players.Where((player, index) =>
                Vector3.Distance(start[index], player.PositionMeters) > 0.5f).Count();
            if (latest.Ball.InFlight)
            {
                Assert.InRange(moved, 0, 2);
            }

            if (moved >= 15)
            {
                break;
            }
        }

        Assert.True(moved >= 15, $"Expected the live kickoff units to release; only {moved} players moved.");

        for (int tick = 0; tick < 1200 && match.Snapshot.KickLive is not null; tick++)
        {
            match.AdvanceOneTick();
        }

        Assert.Null(match.Snapshot.KickLive);
        Assert.NotNull(match.Snapshot.LastKick);
        Assert.Equal(KickKind.Kickoff, match.Snapshot.LastKick!.Kind);
        Assert.NotEqual(ExhibitionPhase.Final, match.Snapshot.Phase);
    }

    [Fact]
    public void KickAlignmentPreviewMatchesTheLiveUnitAndChangesNothing()
    {
        using ExhibitionSessionBundle previewed = ExhibitionFactory.Create(GameConfig(seed: 5601));
        using ExhibitionSessionBundle untouched = ExhibitionFactory.Create(GameConfig(seed: 5601));
        KickLiveSnapshot? preview = null;
        KickLiveSnapshot? live = null;
        for (int tick = 0; tick < 600 && live is null; tick++)
        {
            ExhibitionSnapshot before = previewed.Match.Snapshot;
            if (before.DownDistance.IsKickoff && before.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap)
            {
                preview = previewed.Match.PreviewLiveKickAlignment(KickKind.Kickoff);
                Assert.Same(preview, previewed.Match.PreviewLiveKickAlignment(KickKind.Kickoff));
            }

            live = previewed.Match.AdvanceOneTick().After.KickLive;
            ExhibitionSnapshot other = untouched.Match.AdvanceOneTick().After;
            Assert.Equal(other.GameTick, previewed.Match.Snapshot.GameTick);
        }

        Assert.NotNull(preview);
        Assert.NotNull(live);
        Assert.Equal(KickLivePhase.Setup, preview.Phase);
        Assert.Equal(live.Players.Players.Select(static player => player.PlayerId),
            preview.Players.Players.Select(static player => player.PlayerId));
        for (int index = 0; index < live.Players.Players.Count; index++)
        {
            float gap = Vector3.Distance(live.Players.Players[index].PositionMeters,
                preview.Players.Players[index].PositionMeters);
            Assert.True(gap < 1.2f, $"Preview slot {index} is {gap:0.00} m from the live alignment.");
        }

        // The preview consumes no random state: both matches play the same kick.
        for (int tick = 0; tick < 1200 && previewed.Match.Snapshot.KickLive is not null; tick++)
        {
            KickLiveSnapshot? a = previewed.Match.AdvanceOneTick().After.KickLive;
            KickLiveSnapshot? b = untouched.Match.AdvanceOneTick().After.KickLive;
            Assert.Equal(a?.Ball.PositionMeters, b?.Ball.PositionMeters);
        }

        Assert.Equal(untouched.Match.Snapshot.LastKick, previewed.Match.Snapshot.LastKick);
    }

    [Fact]
    public void Punt_BecomesLiveAfterTheSnap()
    {
        ExhibitionConfig config = GameConfig(seed: 5602) with
        {
            HomeControl = ControlMode.Human,
            AwayControl = ControlMode.Human
        };
        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config);
        ExhibitionMatch match = bundle.Match;
        var sequences = new long[2];

        match.AdvanceOneTick();
        Submit(match, sequences, TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
            tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive);

        for (int tick = 0; tick < 600 &&
            match.Snapshot.Phase is not (ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap); tick++)
        {
            match.AdvanceOneTick();
        }

        TeamSide kicking = match.Snapshot.KickingTeam!.Value;
        Submit(match, sequences, kicking, ExhibitionCommandKind.KickIntent,
            kick: new KickIntent(KickKind.Kickoff, 1f, 0f, MathF.PI / 4));
        for (int tick = 0; tick < 2000 && match.Snapshot.KickLive is not null; tick++)
        {
            match.AdvanceOneTick();
        }

        for (int tick = 0; tick < 2000 &&
            match.Snapshot.Phase is not (ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap); tick++)
        {
            match.AdvanceOneTick();
        }

        if (match.Snapshot.Phase == ExhibitionPhase.PlaySelection)
        {
            TeamSide offense = match.Snapshot.Possession;
            TeamSide defense = offense == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
            Submit(match, sequences, offense, ExhibitionCommandKind.SelectOffensePlay,
                playId: match.OffensePlayIds[0]);
            Submit(match, sequences, defense, ExhibitionCommandKind.SelectDefensePlay,
                playId: match.DefensePlayIds[0]);
        }

        for (int tick = 0; tick < 200 && match.Snapshot.Phase != ExhibitionPhase.PreSnap; tick++)
        {
            match.AdvanceOneTick();
        }

        Assert.Equal(ExhibitionPhase.PreSnap, match.Snapshot.Phase);
        Assert.False(match.Snapshot.DownDistance.IsKickoff);
        TeamSide punting = match.Snapshot.Possession;
        Submit(match, sequences, punting, ExhibitionCommandKind.KickIntent,
            kick: new KickIntent(KickKind.Punt, 0.9f, 0f, MathF.PI / 4));

        KickLiveSnapshot punt = Assert.IsType<KickLiveSnapshot>(match.Snapshot.KickLive);
        Assert.Equal(ExhibitionPhase.LivePlay, match.Snapshot.Phase);
        Assert.False(match.Snapshot.DownDistance.IsKickoff);
        Assert.Equal(22, punt.Players.Players.Count);
        punt.Validate();

        for (int tick = 0; tick < 1200 && match.Snapshot.KickLive is not null; tick++)
        {
            match.AdvanceOneTick();
        }

        Assert.Null(match.Snapshot.KickLive);
        Assert.NotNull(match.Snapshot.LastKick);
        Assert.Equal(KickKind.Punt, match.Snapshot.LastKick!.Kind);
    }

    [Fact]
    public void HumanKickControl_SubmitsMovementAndSwitchesPlayers()
    {
        ExhibitionConfig config = GameConfig(seed: 5603) with
        {
            HomeControl = ControlMode.Human,
            AwayControl = ControlMode.Ai
        };
        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config);
        ExhibitionMatch match = bundle.Match;

        KickLiveSnapshot? live = null;
        for (int tick = 0; tick < 600 && live is null; tick++)
        {
            live = match.AdvanceOneTick().After.KickLive;
        }

        for (int tick = 0; tick < 120 && match.Snapshot.KickLive is { Phase: KickLivePhase.Setup }; tick++)
        {
            match.AdvanceOneTick();
        }

        live = Assert.IsType<KickLiveSnapshot>(match.Snapshot.KickLive);
        Assert.NotNull(live.ControlledPlayer);
        PlayerSnapshot controlled = live.Players.Players.Single(player => player.EntityId == live.ControlledPlayer);
        Assert.Equal(new TeamId(1), controlled.TeamId);

        ControllerId controller = new(match.Snapshot.Possession == TeamSide.Home ? 1 : 2);
        long sequence = 1;
        var malformed = new CommandEnvelope(1, match.Snapshot.MatchId, controller, sequence,
            new SimulationTick(match.Snapshot.GameTick.Value + 1), controlled.PlayerId,
            new MoveIntent(float.NaN, 0f, Sprint: true));
        Assert.Equal(CommandRejection.NonfiniteIntent, match.SubmitPlayer(TeamSide.Home, malformed).Rejection);
        Assert.Equal(CommandRejection.UnsupportedVersion,
            match.SubmitPlayer(TeamSide.Home, malformed with { SchemaVersion = 99 }).Rejection);
        CommandReceipt receipt = match.SubmitPlayer(TeamSide.Home, new CommandEnvelope(
            1, match.Snapshot.MatchId, controller, sequence,
            new SimulationTick(match.Snapshot.GameTick.Value + 1), controlled.PlayerId,
            new MoveIntent(0f, 1f, Sprint: true)));
        Assert.True(receipt.IsScheduled, receipt.Rejection.ToString());

        Vector3 before = controlled.PositionMeters;
        KickLiveSnapshot afterMove = live;
        for (int tick = 0; tick < 20 && match.Snapshot.KickLive is not null; tick++)
        {
            afterMove = Assert.IsType<KickLiveSnapshot>(match.AdvanceOneTick().After.KickLive);
        }

        PlayerSnapshot moved = afterMove.Players.Players.Single(player => player.PlayerId == controlled.PlayerId);
        Assert.True(Vector3.Distance(before, moved.PositionMeters) > 0.01f);

        PlayerSnapshot switchTarget = afterMove.Players.Players.First(player =>
            player.TeamId == new TeamId(1) && player.PlayerId != controlled.PlayerId);
        receipt = match.SubmitPlayer(TeamSide.Home, new CommandEnvelope(
            1, match.Snapshot.MatchId, controller, sequence + 1,
            new SimulationTick(match.Snapshot.GameTick.Value + 1), switchTarget.PlayerId,
            new MoveIntent(0f, 0f, Sprint: false)));
        Assert.True(receipt.IsScheduled, receipt.Rejection.ToString());

        KickLiveSnapshot afterSwitch = match.AdvanceOneTick().After.KickLive!;
        Assert.Equal(switchTarget.EntityId, afterSwitch.ControlledPlayer);
    }

    private static void Submit(ExhibitionMatch match, long[] sequences, TeamSide team,
        ExhibitionCommandKind kind, CoinTossCall? tossCall = null, CoinTossChoice? tossChoice = null,
        KickIntent? kick = null, string? playId = null)
    {
        long sequence = ++sequences[(int)team];
        long tick = match.Snapshot.GameTick.Value + 1;
        bool accepted = match.Submit(team, new ExhibitionCommand(
            1, match.Snapshot.MatchId, sequence, new SimulationTick(tick), team, kind,
            PlayId: playId, TossCall: tossCall, TossChoice: tossChoice, Kick: kick));
        Assert.True(accepted, $"Rejected {kind} for {team}.");
        match.AdvanceOneTick();
    }

    private static ExhibitionConfig GameConfig(ulong seed) => new(
        HomeTeamId: "ironworks-forge",
        AwayTeamId: "sunbelt-zephyrs",
        HomeControl: ControlMode.Ai,
        AwayControl: ControlMode.Ai,
        Ruleset: RulesetCatalog.Pro2025,
        Seed: seed,
        QuarterLengthSeconds: 120,
        OvertimeEnabled: false);
}

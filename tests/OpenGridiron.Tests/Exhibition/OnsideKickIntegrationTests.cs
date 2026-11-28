// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using OpenGridiron.Tests.Rules;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>
/// A declared onside kick is a live exhibition play: legal declaration, the hands-team alignment,
/// one committed possession and the next scrimmage series (#44).
/// </summary>
public sealed class OnsideKickIntegrationTests(ITestOutputHelper output)
{
    private const int MaximumTicks = 20_000;
    private static readonly RulesetDefinition Rules = RulesetCatalog.Pro2025;

    [Fact]
    public void OnsideDeclarationIsRejectedWhenTheKickingTeamIsNotTrailing()
    {
        using ExhibitionMatch match = CreateMatch(seed: 4400);
        var sequences = new long[2];
        AdvanceToOpeningKickoff(match, sequences);
        TeamSide kicking = match.Snapshot.KickingTeam!.Value;
        Assert.Equal(match.Snapshot.Score.HomeScore, match.Snapshot.Score.AwayScore);

        bool rejected = match.Submit(kicking, Command(match.Snapshot, kicking, ++sequences[(int)kicking],
            ExhibitionCommandKind.KickIntent,
            kick: new KickIntent(KickKind.OnsideKick, 0.96f, 0.11f, 0.16f)));
        Assert.False(rejected, "A tied team declared an onside kick under the trailing-only policy.");

        bool normal = match.Submit(kicking, Command(match.Snapshot, kicking, sequences[(int)kicking],
            ExhibitionCommandKind.KickIntent,
            kick: new KickIntent(KickKind.Kickoff, 1f, 0f, MathF.PI / 4)));
        Assert.True(normal, "The normal kickoff declaration was rejected.");
        Assert.Null(match.Snapshot.KickLive);
    }

    [Fact]
    public void TrailingTeamOnsideIsPlayedLiveThenRuledOnce()
    {
        using ExhibitionMatch match = CreateMatch(seed: 4401);
        var sequences = new long[2];
        TeamSide kicking = ForceSafetyAndReturnToKickoff(match, sequences);
        Assert.True(Score(match.Snapshot, kicking) < Score(match.Snapshot,
            kicking == TeamSide.Home ? TeamSide.Away : TeamSide.Home));

        long kickTick = match.Snapshot.GameTick.Value + 1;
        Assert.True(match.Submit(kicking, new ExhibitionCommand(
            1, match.Snapshot.MatchId, ++sequences[(int)kicking], new SimulationTick(kickTick), kicking,
            ExhibitionCommandKind.KickIntent, Kick: new KickIntent(KickKind.OnsideKick, 0.96f, 0.11f, 0.16f))));

        var live = new List<KickLiveSnapshot>();
        int onsideRulings = 0;
        ExhibitionCommit? ruled = null;
        for (int step = 0; step < 4000 && ruled is null; step++)
        {
            ExhibitionCommit commit = match.AdvanceOneTick();
            if (commit.After.KickLive is { } snapshot && snapshot.Kind == KickKind.OnsideKick)
            {
                snapshot.Validate();
                live.Add(snapshot);
            }

            if (commit.Play?.Kick?.Kind == KickKind.OnsideKick)
            {
                onsideRulings++;
                ruled = commit;
            }
        }

        Assert.NotNull(ruled);
        Assert.Equal(1, onsideRulings);
        Assert.NotEmpty(live);
        Assert.Equal(22, live[0].Players.Players.Count);
        Assert.Equal(KickKind.OnsideKick, live[0].Kind);
        Assert.Contains(live, snapshot => snapshot.Phase == KickLivePhase.Flight);
        Assert.Contains(live, snapshot => snapshot.Phase == KickLivePhase.Dead);

        KickOutcomeSnapshot kick = Assert.IsType<KickOutcomeSnapshot>(ruled.After.LastKick);
        PlayRuling ruling = Assert.IsType<PlayRuling>(ruled.After.LastRuling);
        output.WriteLine($"onside {kick.ResultKind} final={kick.FinalSpotXMeters:F2} " +
            $"next={ruling.NextPossessionTeam} ticks={live.Count}");
        Assert.Equal(KickKind.OnsideKick, kick.Kind);
        Assert.Contains(kick.ResultKind, new[]
        {
            KickResultKind.OnsideRecoveredKicking, KickResultKind.OnsideRecoveredReceiving,
            KickResultKind.OutOfBounds
        });
        Assert.Equal(PlayOutcomeKind.Kick, ruling.OutcomeKind);

        TeamSide expected = kick.ResultKind == KickResultKind.OnsideRecoveredKicking
            ? kicking
            : kicking == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        Assert.Equal(expected, ruling.NextPossessionTeam);
        // A kickoff's "possession" is the receiving team, so a kicking recovery flips it.
        Assert.Equal(expected == kicking, ruling.PossessionChanged);
        if (kick.ResultKind == KickResultKind.OutOfBounds)
        {
            Assert.Contains(ruling.Penalties, flag => flag.Kind == PenaltyKind.KickoffOutOfBounds);
        }
        else
        {
            Assert.Equal(expected, ruled.After.Possession);
            Assert.False(ruled.After.DownDistance.IsKickoff);
            Assert.InRange(ruled.After.DownDistance.LineOfScrimmageYardsFromOwnGoal, 0.001f, 99.999f);
            Assert.Equal(1, ruled.After.DownDistance.Down);
        }

        // The live play is disposed after its ruling and the kick is never re-ruled.
        for (int tick = 0; tick < 200; tick++)
        {
            ExhibitionCommit commit = match.AdvanceOneTick();
            if (commit.Play?.Kick?.Kind == KickKind.OnsideKick)
            {
                onsideRulings++;
            }
        }

        Assert.Equal(1, onsideRulings);
        Assert.Null(match.Snapshot.KickLive);
        Assert.Equal(kick, match.Snapshot.LastKick);
    }

    private static TeamSide ForceSafetyAndReturnToKickoff(ExhibitionMatch match, long[] sequences)
    {
        // Away wins the toss and kicks, so Home receives at its own five.
        match.AdvanceOneTick();
        Submit(match, sequences, TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
            tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Kick);
        RunUntil(match, static snapshot => snapshot.DownDistance.IsKickoff &&
            snapshot.KickingTeam is not null && snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap);
        Submit(match, sequences, match.Snapshot.KickingTeam!.Value, ExhibitionCommandKind.KickIntent,
            kick: new KickIntent(KickKind.Kickoff, 1f, 0f, MathF.PI / 4));
        RunUntil(match, static snapshot => snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap &&
            !snapshot.DownDistance.IsKickoff);
        TeamSide offense = match.Snapshot.Possession;
        TeamSide defense = offense == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
        Submit(match, sequences, offense, ExhibitionCommandKind.SelectOffensePlay, playId: RulesFixture.Offense.Id);
        Submit(match, sequences, defense, ExhibitionCommandKind.SelectDefensePlay, playId: RulesFixture.Defense.Id);
        Submit(match, sequences, offense, ExhibitionCommandKind.Snap);

        int direction = match.Snapshot.DownDistance.AttackSign;
        long sequence = 1;
        for (int tick = 0; tick < 2000 && match.Snapshot.Phase == ExhibitionPhase.LivePlay; tick++)
        {
            MatchSnapshot play = Assert.IsType<MatchSnapshot>(match.Snapshot.ActivePlaySnapshot);
            var envelope = new CommandEnvelope(ContractVersion.Current, play.MatchId, PlayDrill.Controller,
                sequence++, new SimulationTick(play.Tick.Value + 1), PlayDrill.QuarterbackId,
                new MoveIntent(-direction, 0, true));
            Assert.True(match.SubmitPlayer(offense, envelope).IsScheduled);
            match.AdvanceOneTick();
        }

        RunUntil(match, static snapshot => snapshot.LastRuling?.ScoringKind == ScoringKind.Safety ||
            snapshot.Phase == ExhibitionPhase.Final);
        Assert.Contains(match.Events, static fact => fact.Kind == ExhibitionEventKind.Safety);

        RunUntil(match, static snapshot => snapshot.DownDistance.IsKickoff &&
            snapshot.KickingTeam is not null && snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap);
        return match.Snapshot.KickingTeam!.Value;
    }

    private static void AdvanceToOpeningKickoff(ExhibitionMatch match, long[] sequences)
    {
        match.AdvanceOneTick();
        Submit(match, sequences, TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
            tossCall: CoinTossCall.Heads, tossChoice: CoinTossChoice.Receive);
        RunUntil(match, static snapshot => snapshot.DownDistance.IsKickoff &&
            snapshot.KickingTeam is not null && snapshot.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap);
    }

    private static void RunUntil(ExhibitionMatch match, Func<ExhibitionSnapshot, bool> done)
    {
        for (int tick = 0; tick < MaximumTicks && !done(match.Snapshot); tick++)
        {
            match.AdvanceOneTick();
        }

        Assert.True(done(match.Snapshot), $"Condition not reached; phase={match.Snapshot.Phase}.");
    }

    private static void Submit(ExhibitionMatch match, long[] sequences, TeamSide team,
        ExhibitionCommandKind kind, CoinTossCall? tossCall = null, CoinTossChoice? tossChoice = null,
        KickIntent? kick = null, string? playId = null)
    {
        long sequence = ++sequences[(int)team];
        bool accepted = match.Submit(team, Command(match.Snapshot, team, sequence, kind,
            tossCall: tossCall, tossChoice: tossChoice, kick: kick, playId: playId));
        Assert.True(accepted, $"Rejected {kind} for {team}.");
        match.AdvanceOneTick();
    }

    private static ExhibitionCommand Command(ExhibitionSnapshot snapshot, TeamSide team, long sequence,
        ExhibitionCommandKind kind, CoinTossCall? tossCall = null, CoinTossChoice? tossChoice = null,
        KickIntent? kick = null, string? playId = null) =>
        new(1, snapshot.MatchId, sequence, new SimulationTick(snapshot.GameTick.Value + 1), team, kind,
            PlayId: playId, TossCall: tossCall, TossChoice: tossChoice, Kick: kick);

    private static ExhibitionMatch CreateMatch(ulong seed)
    {
        string baseDirectory = ExhibitionFactory.FindDefaultContentBaseDirectory();
        string plays = Path.Combine(baseDirectory, "plays");
        TeamCatalog catalog = TeamCatalog.LoadDirectory(Path.Combine(baseDirectory, "teams"));
        TeamDefinition home = catalog.Get("ironworks-forge");
        TeamDefinition away = catalog.Get("sunbelt-zephyrs");
        ImmutableArray<PlayDefinition> special = SpecialTeamsPlaybooks.Load(plays);
        PlayDefinition block = special.Single(static play => play.Id == "field-goal-block");
        PlayDefinition safe = special.Single(static play => play.Id == "field-goal-safe");
        var resolver = new SpecialTeamsResolver(Rules,
            team => DepthChartResolver.SelectKickerPlayer(team == TeamSide.Home ? home : away).Kicker!,
            team => DepthChartResolver.SelectPunterPlayer(team == TeamSide.Home ? home : away).Kicker!,
            block,
            safe);
        PlayDefinition safetyDefense = RulesFixture.Defense with
        {
            Slots = [.. RulesFixture.Defense.Slots.Select(slot =>
                slot with { AlignmentMeters = new Vector2(18, -18 + slot.Slot) })]
        };
        var config = new ExhibitionConfig(
            HomeTeamId: "ironworks-forge",
            AwayTeamId: "sunbelt-zephyrs",
            HomeControl: ControlMode.Human,
            AwayControl: ControlMode.Human,
            Ruleset: Rules,
            Seed: seed,
            QuarterLengthSeconds: 600,
            OvertimeEnabled: false);
        return new ExhibitionMatch(config, [RulesFixture.Offense], [safetyDefense],
            progression: new FixedStartProgression(5),
            specialTeams: resolver,
            homeTeam: home,
            awayTeam: away);
    }

    private static int Score(ExhibitionSnapshot snapshot, TeamSide team) =>
        team == TeamSide.Home ? snapshot.Score.HomeScore : snapshot.Score.AwayScore;

    private sealed class FixedStartProgression(float startYards) : IGameProgression
    {
        private readonly ExhibitionGameProgression _baseline = new(Rules, ExhibitionMatch.TickRateHz);

        public GameClockState TickClock(GameClockState clock) => _baseline.TickClock(clock);

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign) =>
            _baseline.StartSeries(startYards, attackSign);

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _baseline.NextDown(previous, ruling);
    }
}

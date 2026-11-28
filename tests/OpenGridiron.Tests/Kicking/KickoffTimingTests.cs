// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.Foundation;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Kicking;

public sealed class KickoffTimingTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(0.50f, 0, 0.7853982f, 20, KickResultKind.ShortOfLandingZone, 41, 141, 0)]
    [InlineData(0.91f, 0, 0.52f, 20, KickResultKind.Touchback20, 21, 175, 0)]
    [InlineData(0.895f, 0, 0.52f, 20, KickResultKind.Returned, 0, 387, 204)]
    [InlineData(1f, 0, 0.7853982f, 20, KickResultKind.Touchback35, 34, 239, 0)]
    [InlineData(1f, 0.6f, 0.7853982f, 20, KickResultKind.OutOfBounds, 41, 133, 0)]
    [InlineData(0.895f, 0, 0.52f, 1, KickResultKind.ShortOfLandingZone, 41, 169, 0)]
    public void KickoffPublishesAtItsPhysicalEventsAndTimesOnlyTheReturn(
        float power, float aim, float elevation, int zoneEnd, KickResultKind result, int awardedYards,
        int whistleTick, int returnTicks)
    {
        var rules = KickFixture.Rules with
        {
            Id = "timed-kickoff-test",
            KickoffLandingZoneEndYards = zoneEnd,
            ShortKickoffSpotYards = 41,
            BouncedTouchbackYards = 21,
            FlyTouchbackYards = 34
        };
        var config = KickFixture.Config with { Ruleset = rules, HomeControl = ControlMode.Human, AwayControl = ControlMode.Human };
        var plays = SpecialTeamsPlaybooks.Load(Path.Combine(FoundationTestSupport.BaseContentDirectory, "plays"));
        using var match = new ExhibitionMatch(config,
            plays.Where(play => play.Slots[0].Role == PositionRole.Quarterback),
            plays.Where(play => play.Slots[0].Role != PositionRole.Quarterback),
            specialTeams: new SpecialTeamsResolver(rules));
        match.AdvanceOneTick();
        Submit(match, TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss);
        match.AdvanceOneTick();
        int initialClock = match.Snapshot.GameClock.RemainingTicks;
        for (int i = 0; i < 30; i++)
        {
            AssertClock(match.AdvanceOneTick().After, initialClock, running: false);
        }

        TeamSide kicking = match.Snapshot.KickingTeam!.Value;
        ExhibitionCommit release = Submit(match, kicking, ExhibitionCommandKind.KickIntent,
            new KickIntent(KickKind.Kickoff, power, aim, elevation));
        Assert.Equal(ExhibitionPhase.LivePlay, release.After.Phase);
        Assert.Equal(0, Assert.IsType<KickoffFrame>(match.CurrentKickoff).ElapsedTicks);
        Assert.Null(release.After.LastKick);
        Assert.Empty(release.Events);
        AssertClock(release.After, initialClock, running: false);

        long kickTick = release.After.GameTick.Value;
        int? fieldingTick = null;
        int? landingTick = null;
        bool sawAirborneShort = false;
        KickoffFrame frame;
        ExhibitionCommit commit;
        do
        {
            commit = match.AdvanceOneTick();
            frame = Assert.IsType<KickoffFrame>(match.CurrentKickoff);
            Assert.Equal(commit.After.GameTick, frame.Tick);
            Assert.InRange(frame.ElapsedTicks, 1, 24 * ExhibitionMatch.TickRateHz);
            Assert.Null(commit.After.LastKick);
            if (frame.FirstGroundContact is { } landing)
            {
                landingTick ??= (int)(landing.Tick.Value - kickTick);
            }
            else if (frame.BallPositionMeters.Z > 1 &&
                ScrimmageSpots.OwnYards(frame.BallPositionMeters.X, release.After.DownDistance.AttackSign) >
                    rules.KickoffLandingZoneEndYards)
            {
                sawAirborneShort = true;
            }

            if (frame.Fielded)
            {
                fieldingTick ??= frame.ElapsedTicks;
                Assert.Equal(frame.FlightTicks, fieldingTick);
                Assert.NotNull(landingTick);
                Assert.True(landingTick < fieldingTick);
            }

            int timed = fieldingTick is int start ? frame.ElapsedTicks - start : 0;
            AssertClock(commit.After, initialClock - timed, frame.Fielded && frame.Outcome is null);
            if (frame.Outcome is null)
            {
                Assert.Equal(ExhibitionPhase.LivePlay, commit.After.Phase);
                Assert.Empty(commit.Events);
                Assert.Empty(commit.After.PendingPenalties);
            }
        }
        while (frame.Outcome is null);

        Assert.Equal(ExhibitionPhase.DeadBall, commit.After.Phase);
        Assert.Equal(whistleTick, frame.ElapsedTicks);
        Assert.Equal(result, frame.Outcome.ResultKind);
        Assert.Equal(result == KickResultKind.Returned, frame.Fielded);
        int elapsedClock = initialClock - commit.After.GameClock.RemainingTicks;
        Assert.Equal(returnTicks, elapsedClock);
        output.WriteLine(FormattableString.Invariant(
            $"{result}: landing={landingTick}, fielded={fieldingTick}, whistle={frame.ElapsedTicks}, timed={elapsedClock}, finalX={frame.Outcome.FinalSpotXMeters:R}"));
        int attackSign = release.After.DownDistance.AttackSign;
        if (result is KickResultKind.ShortOfLandingZone or KickResultKind.OutOfBounds)
        {
            PenaltyKind expected = result == KickResultKind.ShortOfLandingZone
                ? PenaltyKind.KickoffShortOfLandingZone : PenaltyKind.KickoffOutOfBounds;
            ExhibitionEvent flag = Assert.Single(commit.Events);
            Assert.Equal(ExhibitionEventKind.PenaltyFlagged, flag.Kind);
            Assert.Equal(commit.After.GameTick, flag.Tick);
            Assert.Equal(expected, flag.Penalty!.Kind);
            Assert.Equal(flag.Tick, flag.Penalty.Tick);
            Assert.Equal(frame.BallPositionMeters.X, flag.Penalty.SpotXMeters);
            Assert.Equal(flag.Penalty, Assert.Single(commit.After.PendingPenalties));
            if (result == KickResultKind.ShortOfLandingZone)
            {
                Assert.True(sawAirborneShort);
                Assert.Equal(frame.ElapsedTicks, landingTick);
                Assert.Equal(frame.FirstGroundContact!.Value.PositionMeters, frame.BallPositionMeters);
            }
            else
            {
                Assert.Equal(ScrimmageSpots.Sideline, MathF.Abs(frame.BallPositionMeters.Y), 3);
                Assert.True(frame.BallPositionMeters.Z > 1);
            }

            Assert.Equal(ExhibitionPhase.PenaltyEnforcement, match.AdvanceOneTick().After.Phase);
            commit = Submit(match, ScrimmageSpots.Other(kicking), ExhibitionCommandKind.AcceptPenalty);
            Assert.Single(match.Events, ev => ev.Kind == ExhibitionEventKind.PenaltyFlagged);
            Assert.Single(commit.Events, ev => ev.Kind == ExhibitionEventKind.PenaltyEnforced);
        }
        else
        {
            Assert.Empty(commit.Events);
            Assert.DoesNotContain(match.Events, ev => ev.Kind == ExhibitionEventKind.PenaltyFlagged);
            if (result == KickResultKind.Touchback20)
            {
                var landing = frame.FirstGroundContact!.Value;
                Assert.InRange(ScrimmageSpots.OwnYards(landing.PositionMeters.X, attackSign), 0, zoneEnd);
                Assert.True(landing.Tick.Value < frame.Tick.Value);
                Assert.Equal(ScrimmageSpots.WorldX(0, attackSign), frame.BallPositionMeters.X);
            }

            commit = match.AdvanceOneTick();
        }

        Assert.Equal(frame.Outcome, commit.Play!.Kick);
        Assert.Null(match.CurrentKickoff);
        AssertClock(commit.After, initialClock - elapsedClock, running: false);
        float spot = awardedYards > 0 ? ScrimmageSpots.WorldX(awardedYards, attackSign) : -21.157997f * attackSign;
        Assert.Equal(spot, commit.Play.Ruling.SpotMeters.X, 3);
        Assert.Equal(ScrimmageSpots.OwnYards(spot, attackSign), commit.After.DownDistance.LineOfScrimmageYardsFromOwnGoal, 3);
    }

    private static ExhibitionCommit Submit(ExhibitionMatch match, TeamSide team, ExhibitionCommandKind kind, KickIntent? kick = null)
    {
        ExhibitionSnapshot before = match.Snapshot;
        bool toss = kind == ExhibitionCommandKind.ChooseCoinToss;
        long tick = before.GameTick.Value + 1;
        Assert.True(match.Submit(team, new ExhibitionCommand(1, before.MatchId, tick,
            new SimulationTick(tick), team, kind, TossCall: toss ? CoinTossCall.Heads : null,
            TossChoice: toss ? CoinTossChoice.Receive : null, Kick: kick)));
        return match.AdvanceOneTick();
    }

    private static void AssertClock(ExhibitionSnapshot snapshot, int remaining, bool running)
    {
        Assert.Equal(remaining, snapshot.GameClock.RemainingTicks);
        Assert.Equal(running, snapshot.GameClock.Running);
    }
}

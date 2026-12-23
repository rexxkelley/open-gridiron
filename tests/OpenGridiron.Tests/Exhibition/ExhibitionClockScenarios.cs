// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.Rules;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

public sealed class ExhibitionClockScenarios
{
    private const int Hz = ExhibitionMatch.TickRateHz;
    private const int WarningTicks = 120 * Hz;

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void LivePlayFinishesBeforeWarningStopsClock(int quarter)
    {
        using var game = new Scenario(quarter);
        ExhibitionCommit snap = game.Snap();
        AssertEvents(snap, ExhibitionEventKind.Snap);
        game.Progression.SetNextRunningTick(WarningTicks + 1);
        AssertClock(game.Match.AdvanceOneTick(), ExhibitionPhase.LivePlay, WarningTicks + 1, running: true);

        ExhibitionCommit crossing = game.Match.AdvanceOneTick();
        AssertClock(crossing, ExhibitionPhase.LivePlay, WarningTicks, running: true);
        Assert.False(crossing.After.GameClock.TwoMinuteWarningTriggered);
        AssertEvents(crossing);

        ExhibitionCommit whistle = game.ToWhistle();
        Assert.Equal(ExhibitionPhase.LivePlay, whistle.Before.Phase);
        Assert.InRange(whistle.After.GameClock.RemainingTicks, WarningTicks - Hz, WarningTicks - 1);
        AssertClock(whistle, ExhibitionPhase.DeadBall, whistle.Before.GameClock.RemainingTicks - 1, running: false);
        Assert.True(whistle.After.GameClock.TwoMinuteWarningTriggered);
        ExhibitionEvent warning = Assert.Single(whistle.Events);
        AssertEvents(whistle, ExhibitionEventKind.TwoMinuteWarning);

        ExhibitionCommit ruling = game.Match.AdvanceOneTick();
        AssertClock(ruling, ExhibitionPhase.BetweenPlays, whistle.After.GameClock.RemainingTicks, running: false);
        AssertEvents(ruling, ExhibitionEventKind.PlayRuled);
        Assert.Equal(PlayOutcomeKind.Run, ruling.Play!.Ruling.OutcomeKind);
        Assert.Equal(30, ruling.Play.History[^1].Tick.Value);
        Assert.Equal(25, ruling.After.PlayClock.ResetSeconds);
        Assert.True(ruling.Play.Ruling.ClockRestartsOnSnap);
        Assert.True(snap.After.GameTick.Value < warning.Tick.Value && warning.Tick.Value < ruling.After.GameTick.Value);

        game.AssertNextSnap(ruling.After.GameClock.RemainingTicks, onReady: false, offense: "qb-kneel");
        ExhibitionCommit secondWhistle = game.ToWhistle();
        AssertClock(secondWhistle, ExhibitionPhase.DeadBall,
            secondWhistle.Before.GameClock.RemainingTicks - 1, running: true);
        AssertEvents(secondWhistle);
        ExhibitionCommit secondRuling = game.Match.AdvanceOneTick();
        AssertEvents(secondRuling, ExhibitionEventKind.PlayRuled);
        AssertClock(secondRuling, ExhibitionPhase.BetweenPlays,
            secondWhistle.After.GameClock.RemainingTicks - 1, running: true);
        Assert.Equal(40, secondRuling.After.PlayClock.ResetSeconds);
        Assert.Single(game.Match.Events, fact => fact.Kind == ExhibitionEventKind.TwoMinuteWarning &&
            fact.Tick.Value >= snap.After.GameTick.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void WarningOnARunningPreSnapClockStopsAtTheThreshold(int quarter)
    {
        using var game = new Scenario(quarter);
        game.Snap();
        game.ToWhistle();
        game.Match.AdvanceOneTick();
        game.Match.AdvanceOneTick();
        game.SelectPlays("qb-kneel", RulesFixture.Defense.Id);
        game.Progression.SetNextRunningTick(WarningTicks + 1);
        AssertClock(game.Match.AdvanceOneTick(), ExhibitionPhase.PreSnap, WarningTicks + 1, running: true);

        ExhibitionCommit crossing = game.Match.AdvanceOneTick();
        AssertClock(crossing, ExhibitionPhase.PreSnap, WarningTicks, running: false);
        AssertEvents(crossing, ExhibitionEventKind.TwoMinuteWarning);
        Assert.True(crossing.After.GameClock.TwoMinuteWarningTriggered);
        Assert.Equal(25 * Hz, crossing.After.PlayClock.RemainingTicks);
        AssertClock(game.Match.AdvanceOneTick(), ExhibitionPhase.PreSnap, WarningTicks, running: false);
        ExhibitionCommit snap = game.Submit(game.Match.Snapshot.Possession, ExhibitionCommandKind.Snap);
        AssertClock(snap, ExhibitionPhase.LivePlay, WarningTicks, running: true);
        AssertEvents(snap, ExhibitionEventKind.Snap);
    }

    [Theory]
    [InlineData(2, 130, true)]
    [InlineData(2, 110, false)]
    [InlineData(4, 310, true)]
    [InlineData(4, 290, false)]
    public void SidelineRunStopsAtWhistleThenUsesTheHalfCutoff(int quarter, int seconds, bool onReady)
    {
        using var game = new Scenario(quarter, deepDefense: true);
        if (seconds < 120)
        {
            game.AdministerWarning();
        }

        game.Snap(RulesFixture.Offense.Id);
        game.Progression.SetNextRunningTick(seconds * Hz);
        ExhibitionCommit whistle = game.ToWhistle(static scenario =>
            scenario.SubmitQuarterback(new MoveIntent(0, 1, true)));
        int remaining = whistle.Before.GameClock.RemainingTicks - 1;
        AssertClock(whistle, ExhibitionPhase.DeadBall, remaining, running: false);
        AssertEvents(whistle);

        ExhibitionCommit ruling = game.Match.AdvanceOneTick();
        AssertClock(ruling, ExhibitionPhase.BetweenPlays, remaining, running: false);
        AssertEvents(ruling, ExhibitionEventKind.PlayRuled);
        Assert.Equal(DeadBallReason.OutOfBounds, ruling.Play!.Ruling.DeadBallReason);
        Assert.Equal(ScrimmageSpots.Sideline, MathF.Abs(ruling.Play.Ruling.SpotMeters.Y), 3);
        Assert.Equal(onReady, ruling.Play.Ruling.ClockRestartsOnReady);
        Assert.Equal(!onReady, ruling.Play.Ruling.ClockRestartsOnSnap);
        Assert.Equal(40, ruling.After.PlayClock.ResetSeconds);
        game.AssertNextSnap(remaining, onReady);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void IncompleteForwardPassStaysStoppedUntilTheSnap(int quarter)
    {
        using var game = new Scenario(quarter, deepDefense: true);
        game.AdministerWarning();
        game.Snap(RulesFixture.Offense.Id);
        MatchSnapshot play = game.Match.Snapshot.ActivePlaySnapshot!;
        Vector3 from = play.Players[0].PositionMeters;
        int sign = game.Match.Snapshot.DownDistance.AttackSign;
        game.SubmitQuarterback(default, new BallIntent(BallActionKind.Pass, Style: PassStyle.Lob,
            TargetMeters: new Vector3(from.X + 10 * sign, 23, 0.2f)));
        ExhibitionCommit whistle = game.ToWhistle();
        int remaining = whistle.Before.GameClock.RemainingTicks - 1;
        AssertClock(whistle, ExhibitionPhase.DeadBall, remaining, running: false);
        AssertEvents(whistle);
        ExhibitionCommit ruling = game.Match.AdvanceOneTick();
        AssertClock(ruling, ExhibitionPhase.BetweenPlays, remaining, running: false);
        AssertEvents(ruling, ExhibitionEventKind.PlayRuled);
        Assert.Equal(PlayOutcomeKind.IncompletePass, ruling.Play!.Ruling.OutcomeKind);
        Assert.Contains(ruling.Play.SimulationEvents, fact => fact.Kind == SimulationEventKind.PassReleased);
        game.AssertNextSnap(remaining, onReady: false);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void WarningAtFlaggedWhistlePrecedesPenaltyDecisionAndOfficialRuling(int quarter)
    {
        using var game = new Scenario(quarter);
        AssertEvents(game.Snap(defense: "offside"), ExhibitionEventKind.PenaltyFlagged, ExhibitionEventKind.Snap);
        game.Progression.SetNextRunningTick(WarningTicks + 1);
        ExhibitionCommit whistle = game.ToWhistle();
        int remaining = whistle.Before.GameClock.RemainingTicks - 1;
        Assert.True(remaining < WarningTicks);
        AssertClock(whistle, ExhibitionPhase.DeadBall, remaining, running: false);
        AssertEvents(whistle, ExhibitionEventKind.TwoMinuteWarning);
        AssertClock(game.Match.AdvanceOneTick(), ExhibitionPhase.PenaltyEnforcement, remaining, running: false);
        ExhibitionCommit ruling = game.DecidePenalty(accept: false);
        AssertEvents(ruling, ExhibitionEventKind.PenaltyDeclined, ExhibitionEventKind.PlayRuled);
        AssertClock(ruling, ExhibitionPhase.BetweenPlays, remaining, running: false);
        Assert.Equal(25, ruling.After.PlayClock.ResetSeconds);
        game.AssertNextSnap(remaining, onReady: false);
    }

    [Theory]
    [InlineData(2, false, false, false)]
    [InlineData(2, false, false, true)]
    [InlineData(2, false, true, false)]
    [InlineData(2, false, true, true)]
    [InlineData(2, true, false, false)]
    [InlineData(2, true, false, true)]
    [InlineData(2, true, true, false)]
    [InlineData(2, true, true, true)]
    [InlineData(4, false, false, false)]
    [InlineData(4, false, false, true)]
    [InlineData(4, false, true, false)]
    [InlineData(4, false, true, true)]
    [InlineData(4, true, false, false)]
    [InlineData(4, true, false, true)]
    [InlineData(4, true, true, false)]
    [InlineData(4, true, true, true)]
    public void AcceptedAndDeclinedFoulsUseTheHalfRestartWindow(int quarter, bool defensive, bool accept, bool late)
    {
        using var game = new Scenario(quarter, illegalKneel: !defensive);
        if (quarter == 2 && late)
        {
            game.AdministerWarning();
        }

        VerifyPenaltyRestart(game, quarter, defensive, accept, late);
    }

    [Theory]
    [InlineData(2, PlayOutcomeKind.Interception, 25)]
    [InlineData(2, PlayOutcomeKind.Fumble, 2)]
    [InlineData(4, PlayOutcomeKind.Interception, 25)]
    [InlineData(4, PlayOutcomeKind.Fumble, 207)]
    public void LiveBallTurnoverStopsClockUntilNewPossessionSnaps(int quarter, PlayOutcomeKind outcome, int seed)
    {
        bool fumble = outcome == PlayOutcomeKind.Fumble;
        using var game = new Scenario(quarter, seed: (ulong)seed, stripDefense: fumble);
        game.AdministerWarning();
        TeamSide offense = game.Match.Snapshot.Possession;
        AssertEvents(game.Snap(RulesFixture.Offense.Id), ExhibitionEventKind.Snap);
        if (!fumble)
        {
            Vector3 target = game.Match.Snapshot.ActivePlaySnapshot!.Players[21].PositionMeters;
            game.SubmitQuarterback(default, new BallIntent(BallActionKind.Pass, Style: PassStyle.Touch,
                TargetMeters: target with { Z = 1.4f }));
        }

        ExhibitionCommit whistle = game.ToWhistle(g =>
        {
            ExhibitionSnapshot snapshot = g.Match.Snapshot;
            MatchSnapshot live = snapshot.ActivePlaySnapshot!;
            PlayerId? carrier = live.Passing!.Ball.Owner;
            if (fumble && carrier == PlayDrill.QuarterbackId)
            {
                g.SubmitQuarterback(new MoveIntent(0, snapshot.DownDistance.AttackSign, true));
                Vector3 direction = Vector3.Normalize(live.Players[0].PositionMeters - live.Players[11].PositionMeters);
                g.SubmitDefender(new PlayerId(12), new MoveIntent(direction.X, direction.Y, true));
            }
            else if (fumble && carrier is { Value: > 11 } returner)
            {
                g.SubmitDefender(returner, new MoveIntent(0, snapshot.DownDistance.AttackSign, true));
            }
            else if (!fumble)
            {
                g.SubmitDefender(new PlayerId(22));
            }
        });

        int remaining = whistle.Before.GameClock.RemainingTicks - 1;
        AssertClock(whistle, ExhibitionPhase.DeadBall, remaining, running: false);
        AssertEvents(whistle);
        ExhibitionCommit ruling = game.Match.AdvanceOneTick();
        AssertClock(ruling, ExhibitionPhase.BetweenPlays, remaining, running: false);
        AssertEvents(ruling, ExhibitionEventKind.PlayRuled, ExhibitionEventKind.Turnover);
        Assert.Equal(ScrimmageSpots.Other(offense), ruling.After.Possession);
        Assert.Equal(ruling.After.Possession, ruling.Events[1].Team);
        Assert.Equal(1, ruling.After.DownDistance.Down);
        Assert.Equal(25, ruling.After.PlayClock.ResetSeconds);
        Assert.Equal(outcome, ruling.Play!.Ruling.OutcomeKind);
        Assert.True(ruling.Play.Ruling.ClockRestartsOnSnap);
        SimulationEvent released = Assert.Single(ruling.Play.SimulationEvents, fact =>
            fact.Kind == (fumble ? SimulationEventKind.FumbleForced : SimulationEventKind.PassReleased));
        SimulationEvent gained = Assert.Single(ruling.Play.SimulationEvents, fact =>
            fact.Kind == (fumble ? SimulationEventKind.BallRecovered : SimulationEventKind.Interception));
        Assert.True(gained.PlayerId.Value > 11);
        Assert.True(released.Tick.Value < gained.Tick.Value);
        game.AssertNextSnap(remaining, onReady: false);
    }

    [Theory]
    [InlineData(2, true, true)]
    [InlineData(2, true, false)]
    [InlineData(2, false, true)]
    [InlineData(4, true, true)]
    [InlineData(4, true, false)]
    [InlineData(4, false, true)]
    public void OnlyAnAcceptedLiveDefensiveFoulExtendsTheHalf(int quarter, bool defensive, bool accept)
    {
        using var game = new Scenario(quarter, illegalKneel: !defensive);
        game.AdministerWarning();
        ExhibitionCommit snap = game.Snap(defense: defensive ? "offside" : RulesFixture.Defense.Id);
        AssertEvents(snap, ExhibitionEventKind.PenaltyFlagged, ExhibitionEventKind.Snap);
        game.Progression.SetNextRunningTick(1);
        game.Match.AdvanceOneTick();
        ExhibitionCommit zero = game.Match.AdvanceOneTick();
        AssertClock(zero, ExhibitionPhase.LivePlay, 0, running: false);
        AssertEvents(zero);
        ExhibitionCommit whistle = game.ToWhistle();
        AssertClock(whistle, ExhibitionPhase.DeadBall, 0, running: false);
        AssertEvents(whistle);
        AssertClock(game.Match.AdvanceOneTick(), ExhibitionPhase.PenaltyEnforcement, 0, running: false);
        ExhibitionCommit ruling = game.DecidePenalty(accept);
        AssertClock(ruling, ExhibitionPhase.BetweenPlays, 0, running: false);
        AssertEvents(ruling, accept ? ExhibitionEventKind.PenaltyEnforced : ExhibitionEventKind.PenaltyDeclined,
            ExhibitionEventKind.PlayRuled);

        bool untimed = defensive && accept;
        Assert.Equal(untimed, ruling.Play!.Ruling.UntimedDown);
        if (untimed)
        {
            Assert.False(ruling.Play.Ruling.ClockRestartsOnSnap);
            AssertClock(game.Match.AdvanceOneTick(), ExhibitionPhase.PlaySelection, 0, running: false);
            ExhibitionCommit untimedSnap = game.Snap();
            AssertClock(untimedSnap, ExhibitionPhase.LivePlay, 0, running: false);
            AssertEvents(untimedSnap, ExhibitionEventKind.Snap);
            AssertClock(game.ToWhistle(), ExhibitionPhase.DeadBall, 0, running: false);
            ExhibitionCommit untimedRuling = game.Match.AdvanceOneTick();
            AssertClock(untimedRuling, ExhibitionPhase.BetweenPlays, 0, running: false);
            Assert.False(untimedRuling.Play!.Ruling.UntimedDown);
            AssertEvents(untimedRuling, ExhibitionEventKind.PlayRuled);
        }

        ExhibitionCommit end = game.Match.AdvanceOneTick();
        AssertClock(end, quarter == 2 ? ExhibitionPhase.Halftime : ExhibitionPhase.Final, 0, running: false);
        AssertEvents(end, ExhibitionEventKind.QuarterEnded,
            quarter == 2 ? ExhibitionEventKind.Halftime : ExhibitionEventKind.GameFinal);
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    public void PuntAndTurnoverOnDownsStopClockUntilNewPossessionSnaps(int quarter, bool punt)
    {
        using var game = new Scenario(quarter);
        game.AdministerWarning();
        TeamSide offense = game.Match.Snapshot.Possession;
        ExhibitionCommit whistle;
        if (punt)
        {
            game.SelectPlays("qb-spike", RulesFixture.Defense.Id);
            whistle = game.Submit(offense, ExhibitionCommandKind.KickIntent,
                kick: new KickIntent(KickKind.Punt, 0.9f, 0, 0.7f));
            Assert.True(whistle.After.GameClock.RemainingTicks < whistle.Before.GameClock.RemainingTicks);
        }
        else
        {
            while (game.Match.Snapshot.DownDistance.Down < 4)
            {
                game.Snap("qb-spike");
                game.ToWhistle();
                game.Match.AdvanceOneTick();
                game.Match.AdvanceOneTick();
            }

            game.Snap("qb-spike");
            whistle = game.ToWhistle();
        }

        int remaining = whistle.After.GameClock.RemainingTicks;
        AssertClock(whistle, ExhibitionPhase.DeadBall, remaining, running: false);
        AssertEvents(whistle);
        ExhibitionCommit ruling = game.Match.AdvanceOneTick();
        AssertClock(ruling, ExhibitionPhase.BetweenPlays, remaining, running: false);
        if (punt)
        {
            AssertEvents(ruling, ExhibitionEventKind.PlayRuled);
            Assert.Equal(KickKind.Punt, ruling.Play!.Kick!.Kind);
        }
        else
        {
            AssertEvents(ruling, ExhibitionEventKind.PlayRuled, ExhibitionEventKind.TurnoverOnDowns);
            Assert.Equal(PlayOutcomeKind.TurnoverOnDowns, ruling.Play!.Ruling.OutcomeKind);
        }

        Assert.Equal(ScrimmageSpots.Other(offense), ruling.After.Possession);
        Assert.Equal(1, ruling.After.DownDistance.Down);
        Assert.Equal(25, ruling.After.PlayClock.ResetSeconds);
        Assert.True(ruling.Play.Ruling.ClockRestartsOnSnap);
        game.AssertNextSnap(remaining, onReady: false);
    }

    private static void VerifyPenaltyRestart(Scenario game, int quarter, bool defensive, bool accept, bool late)
    {
        TeamSide offense = game.Match.Snapshot.Possession;
        ExhibitionCommit snap = game.Snap(defense: defensive ? "offside" : RulesFixture.Defense.Id);
        AssertEvents(snap, ExhibitionEventKind.PenaltyFlagged, ExhibitionEventKind.Snap);
        Assert.Equal(defensive ? ScrimmageSpots.Other(offense) : offense, snap.Events[0].Team);
        Assert.Equal(defensive ? PenaltyKind.Offside : PenaltyKind.IllegalFormation, snap.Events[0].Penalty!.Kind);
        int seconds = quarter == 2 ? (late ? 100 : 140) : (late ? 280 : 320);
        game.Progression.SetNextRunningTick(seconds * Hz);
        ExhibitionCommit whistle = game.ToWhistle();
        int remaining = whistle.Before.GameClock.RemainingTicks - 1;
        AssertClock(whistle, ExhibitionPhase.DeadBall, remaining, running: false);
        AssertEvents(whistle);
        ExhibitionCommit enforcement = game.Match.AdvanceOneTick();
        AssertClock(enforcement, ExhibitionPhase.PenaltyEnforcement, remaining, running: false);
        AssertEvents(enforcement);
        AssertClock(game.Match.AdvanceOneTick(), ExhibitionPhase.PenaltyEnforcement, remaining, running: false);

        ExhibitionCommit ruling = game.DecidePenalty(accept);
        AssertEvents(ruling, accept ? ExhibitionEventKind.PenaltyEnforced : ExhibitionEventKind.PenaltyDeclined,
            ExhibitionEventKind.PlayRuled);
        bool resumesImmediately = !accept && !late;
        AssertClock(ruling, ExhibitionPhase.BetweenPlays, remaining, running: resumesImmediately);
        Assert.Equal(accept ? PlayOutcomeKind.NoPlay : PlayOutcomeKind.Run, ruling.Play!.Ruling.OutcomeKind);
        Assert.Equal(accept && !late, ruling.Play.Ruling.ClockRestartsOnReady);
        Assert.Equal(late, ruling.Play.Ruling.ClockRestartsOnSnap);
        Assert.Equal(accept ? 25 : 40, ruling.After.PlayClock.ResetSeconds);
        game.AssertNextSnap(remaining - (resumesImmediately ? 1 : 0), onReady: !late);
    }

    private static void AssertClock(ExhibitionCommit commit, ExhibitionPhase phase, int ticks, bool running)
    {
        Assert.Equal(phase, commit.After.Phase);
        Assert.Equal(ticks, commit.After.GameClock.RemainingTicks);
        Assert.Equal(running, commit.After.GameClock.Running);
    }

    private static void AssertEvents(ExhibitionCommit commit, params ExhibitionEventKind[] expected)
    {
        Assert.Equal(expected, commit.Events.Select(fact => fact.Kind));
        Assert.Equal(Enumerable.Range(0, expected.Length), commit.Events.Select(fact => fact.Ordinal));
        Assert.All(commit.Events, fact => Assert.Equal(commit.After.GameTick, fact.Tick));
    }

    private sealed class Scenario : IDisposable
    {
        private long _sequence;

        internal Scenario(int quarter, bool deepDefense = false, bool illegalKneel = false, ulong seed = 19,
            bool stripDefense = false)
        {
            PlayDefinition offense = RulesFixture.Offense;
            PlayDefinition defense = RulesFixture.Defense;
            PlayDefinition kneel = RulesFixture.Kneel;
            if (illegalKneel)
            {
                // Pull both eligible tight ends into the backfield; only five players remain on the line.
                kneel = kneel with
                {
                    Slots = [.. kneel.Slots.Select(slot => slot.Role == PositionRole.TightEnd
                        ? slot with { AlignmentMeters = slot.AlignmentMeters with { X = -0.8f } } : slot)]
                };
            }
            PlayDefinition offside = defense with
            {
                Id = "offside",
                Slots = [.. defense.Slots.Select(slot => slot.Slot == 0
                    ? slot with { AlignmentMeters = slot.AlignmentMeters with { X = -0.25f } } : slot)]
            };
            if (deepDefense || stripDefense)
            {
                defense = defense with
                {
                    Slots = [.. defense.Slots.Select(slot =>
                        slot with { AlignmentMeters = !stripDefense || slot.Slot > 3 ? new Vector2(24, -18 + slot.Slot)
                            // One man to strip it and three behind him to fall on it.
                            : slot.Slot == 0 ? new Vector2(0.25f, 19) : new Vector2(5 + slot.Slot, 12 + 2 * slot.Slot) })]
                };
            }

            if (stripDefense)
            {
                offense = offense with
                {
                    Slots = [.. offense.Slots.Select(slot => slot.Slot == 0
                        ? slot with { AlignmentMeters = new Vector2(-0.5f, 10) } : slot)]
                };
            }

            Progression = new BoundaryProgression(quarter);
            var config = new ExhibitionConfig("home", "away", ControlMode.Human, ControlMode.Human,
                RulesetCatalog.Pro2025, Seed: seed, QuarterLengthSeconds: 360, OvertimeEnabled: false);
            Match = new ExhibitionMatch(config, [offense, kneel, offense with { Id = "qb-spike" }],
                [defense, offside], progression: Progression,
                specialTeams: new FixedKicks());
            Match.AdvanceOneTick();
            Submit(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss);
            EnterScrimmage();
            while (Match.Snapshot.GameClock.Quarter < quarter)
            {
                Snap("qb-spike");
                ToWhistle();
                Match.AdvanceOneTick();
                Match.AdvanceOneTick();
                EnterScrimmage();
            }
        }

        internal ExhibitionMatch Match { get; }
        internal BoundaryProgression Progression { get; }

        private void EnterScrimmage()
        {
            Match.AdvanceOneTick();
            if (Match.Snapshot.DownDistance.IsKickoff)
            {
                Submit(Match.Snapshot.KickingTeam!.Value, ExhibitionCommandKind.KickIntent,
                    kick: new KickIntent(KickKind.Kickoff, 0.9f, 0, 0.7f));
                for (int i = 0; i < 3 * ExhibitionMatch.TickRateHz && Match.Snapshot.Phase == ExhibitionPhase.LivePlay; i++)
                {
                    Match.AdvanceOneTick();
                }

                Assert.Equal(ExhibitionPhase.DeadBall, Match.Snapshot.Phase);
                Match.AdvanceOneTick();
                Match.AdvanceOneTick();
            }

            Assert.Equal(ExhibitionPhase.PlaySelection, Match.Snapshot.Phase);
        }

        internal ExhibitionCommit Submit(TeamSide team, ExhibitionCommandKind kind, string? play = null,
            KickIntent? kick = null)
        {
            ExhibitionSnapshot before = Match.Snapshot;
            bool toss = kind == ExhibitionCommandKind.ChooseCoinToss;
            var command = new ExhibitionCommand(ContractVersion.Current, before.MatchId, ++_sequence,
                new SimulationTick(before.GameTick.Value + 1), team, kind, play,
                toss ? CoinTossCall.Heads : null, toss ? CoinTossChoice.Receive : null, kick);
            Assert.True(Match.Submit(team, command), $"{kind} rejected in {before.Phase}.");
            return Match.AdvanceOneTick();
        }

        internal void SelectPlays(string offense, string defense)
        {
            TeamSide team = Match.Snapshot.Possession;
            Submit(team, ExhibitionCommandKind.SelectOffensePlay, offense);
            Submit(ScrimmageSpots.Other(team), ExhibitionCommandKind.SelectDefensePlay, defense);
            Assert.Equal(ExhibitionPhase.PreSnap, Match.Snapshot.Phase);
        }

        internal ExhibitionCommit Snap(string offense = "qb-kneel", string defense = "cover3")
        {
            SelectPlays(offense, defense);
            return Submit(Match.Snapshot.Possession, ExhibitionCommandKind.Snap);
        }

        internal void SubmitQuarterback(MoveIntent move, BallIntent ball = default)
        {
            ExhibitionSnapshot snapshot = Match.Snapshot;
            MatchSnapshot live = snapshot.ActivePlaySnapshot!;
            var command = new CommandEnvelope(ContractVersion.Current, live.MatchId, PlayDrill.Controller,
                ++_sequence, new SimulationTick(live.Tick.Value + 1), PlayDrill.QuarterbackId, move, ball);
            CommandReceipt receipt = Match.SubmitPlayer(snapshot.Possession, command);
            Assert.True(receipt.IsScheduled, receipt.Rejection.ToString());
        }

        internal void SubmitDefender(PlayerId defender, MoveIntent move = default)
        {
            ExhibitionSnapshot snapshot = Match.Snapshot;
            MatchSnapshot live = snapshot.ActivePlaySnapshot!;
            var command = new CommandEnvelope(ContractVersion.Current, live.MatchId, new ControllerId(2),
                ++_sequence, new SimulationTick(live.Tick.Value + 1), defender, move);
            CommandReceipt receipt = Match.SubmitPlayer(ScrimmageSpots.Other(snapshot.Possession), command);
            Assert.True(receipt.IsScheduled, receipt.Rejection.ToString());
        }

        internal ExhibitionCommit ToWhistle(Action<Scenario>? command = null)
        {
            Assert.Equal(ExhibitionPhase.LivePlay, Match.Snapshot.Phase);
            for (int tick = 0; tick < 1600; tick++)
            {
                command?.Invoke(this);
                ExhibitionCommit commit = Match.AdvanceOneTick();
                if (commit.After.Phase == ExhibitionPhase.DeadBall)
                {
                    return commit;
                }
            }

            throw new InvalidOperationException("Live play did not reach the whistle.");
        }

        internal void AdministerWarning()
        {
            Snap("qb-spike");
            Progression.SetNextRunningTick(WarningTicks + 1);
            AssertEvents(ToWhistle(), ExhibitionEventKind.TwoMinuteWarning);
            Match.AdvanceOneTick();
            Match.AdvanceOneTick();
        }

        internal ExhibitionCommit DecidePenalty(bool accept) => Submit(
            ScrimmageSpots.Other(Assert.Single(Match.Snapshot.PendingPenalties).OffendingTeam),
            accept ? ExhibitionCommandKind.AcceptPenalty : ExhibitionCommandKind.DeclinePenalty);

        internal void AssertNextSnap(int remaining, bool onReady, string offense = "qb-spike")
        {
            ExhibitionCommit ready = Match.AdvanceOneTick();
            AssertClock(ready, ExhibitionPhase.PlaySelection, remaining, running: onReady);
            AssertEvents(ready);
            ExhibitionCommit wait = Match.AdvanceOneTick();
            AssertClock(wait, ExhibitionPhase.PlaySelection, remaining - (onReady ? 1 : 0), running: onReady);
            AssertEvents(wait);
            SelectPlays(offense, RulesFixture.Defense.Id);
            int beforeSnap = Match.Snapshot.GameClock.RemainingTicks;
            ExhibitionCommit snap = Submit(Match.Snapshot.Possession, ExhibitionCommandKind.Snap);
            AssertClock(snap, ExhibitionPhase.LivePlay, beforeSnap, running: true);
            AssertEvents(snap, ExhibitionEventKind.Snap);
        }

        public void Dispose() => Match.Dispose();
    }

    private sealed class BoundaryProgression(int quarter) : IGameProgression
    {
        private readonly BaselineGameProgression _baseline = new();
        private int? _next;

        // The injected progression only sets up boundary time. All subsequent ticks use the match's normal rate.
        internal void SetNextRunningTick(int ticks) => _next = ticks;

        public GameClockState TickClock(GameClockState clock)
        {
            if (clock.Running && clock.Quarter < quarter)
            {
                return clock with { RemainingTicks = 0, Running = false };
            }

            if (clock.Running && _next is int ticks)
            {
                _next = null;
                return clock with { RemainingTicks = ticks, Running = ticks > 0 };
            }

            return _baseline.TickClock(clock);
        }

        public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign) =>
            _baseline.StartSeries(yardsFromOwnGoal, attackSign);

        public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling) =>
            _baseline.NextDown(previous, ruling);
    }

    private sealed class FixedKicks : ISpecialTeamsResolver
    {
        public KickOutcomeSnapshot Resolve(KickResolutionContext context) => new(context.Intent.Kind,
            30, 0.7f, 8, 2, Vector3.Zero, null, null,
            context.Intent.Kind == KickKind.Punt ? KickResultKind.Downed : KickResultKind.Touchback35,
            0, ScrimmageSpots.WorldX(35, -context.KickingAttackSign));
    }
}

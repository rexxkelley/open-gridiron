// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.Rules;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>
/// Deterministic acceptance tests for Issue #46 (OGR-FILM-46):
/// configurable accelerated-clock pacing comparing enabled vs. disabled across in-bounds plays,
/// incompletions, timeouts, hurry-up plays, two-minute warning, and quarter-end boundaries.
/// </summary>
public sealed class AcceleratedClockTests
{
    private const int Hz = ExhibitionMatch.TickRateHz;
    private const int WarningTicks = 120 * Hz;

    [Theory]
    [InlineData(null, true)]
    [InlineData(1, true)]
    [InlineData(15, true)]
    [InlineData(20, true)]
    [InlineData(39, true)]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    [InlineData(40, false)]
    [InlineData(45, false)]
    public void ExhibitionConfig_ValidatesAcceleratedClockFloorBounds(int? floorSeconds, bool valid)
    {
        var config = new ExhibitionConfig("home", "away", ControlMode.Human, ControlMode.Human,
            RulesetCatalog.Pro2025, Seed: 46)
        {
            AcceleratedClockFloorSeconds = floorSeconds
        };

        if (valid)
        {
            config.Validate();
        }
        else
        {
            Assert.Throws<ArgumentException>(() => config.Validate());
        }
    }

    [Fact]
    public void ClockPolicy_ApplyAcceleratedClock_RespectsEligibilityAndBoundaries()
    {
        var policy = new ClockPolicy(RulesetCatalog.Pro2025, Hz);
        var playClock40 = new PlayClockState(40 * Hz, true, 40);
        var runningQ1 = new GameClockState(1, false, 0, 500 * Hz, true, false, 900 * Hz);

        // Disabled -> 0 runoff.
        AcceleratedClockResult disabled = policy.ApplyAcceleratedClock(runningQ1, playClock40, null, false, false, false);
        Assert.Equal(0, disabled.RunoffTicks);
        Assert.Equal(runningQ1, disabled.GameClock);

        // Enabled floor 20 -> runs 20s off both clocks.
        AcceleratedClockResult floor20 = policy.ApplyAcceleratedClock(runningQ1, playClock40, 20, false, false, false);
        Assert.Equal(20 * Hz, floor20.RunoffTicks);
        Assert.Equal(480 * Hz, floor20.GameClock.RemainingTicks);
        Assert.Equal(20 * Hz, floor20.PlayClock.RemainingTicks);
        Assert.True(floor20.GameClock.Running);
        Assert.False(floor20.TriggeredTwoMinuteWarning);
        Assert.False(floor20.ReachedPeriodEnd);

        // Hurry-up -> 0 runoff.
        AcceleratedClockResult hurry = policy.ApplyAcceleratedClock(runningQ1, playClock40, 20, isHurryUp: true, false, false);
        Assert.Equal(0, hurry.RunoffTicks);

        // Stopped clock -> 0 runoff.
        AcceleratedClockResult stopped = policy.ApplyAcceleratedClock(runningQ1 with { Running = false }, playClock40, 20, false, false, false);
        Assert.Equal(0, stopped.RunoffTicks);

        // Play clock already at or below floor -> 0 runoff (never adds time).
        var playClock15 = new PlayClockState(15 * Hz, true, 40);
        AcceleratedClockResult belowFloor = policy.ApplyAcceleratedClock(runningQ1, playClock15, 20, false, false, false);
        Assert.Equal(0, belowFloor.RunoffTicks);
        Assert.Equal(15 * Hz, belowFloor.PlayClock.RemainingTicks);

        // Kickoff/try and untimed down -> 0 runoff.
        Assert.Equal(0, policy.ApplyAcceleratedClock(runningQ1, playClock40, 20, false, isKickoffOrTry: true, false).RunoffTicks);
        Assert.Equal(0, policy.ApplyAcceleratedClock(runningQ1, playClock40, 20, false, false, untimedDown: true).RunoffTicks);

        // Approaching 2MW (Q2 2:10 -> clamps at 2:00 and triggers warning).
        var q2NearWarning = new GameClockState(2, false, 0, 130 * Hz, true, false, 900 * Hz);
        AcceleratedClockResult warning = policy.ApplyAcceleratedClock(q2NearWarning, playClock40, 20, false, false, false);
        Assert.Equal(10 * Hz, warning.RunoffTicks);
        Assert.Equal(WarningTicks, warning.GameClock.RemainingTicks);
        Assert.False(warning.GameClock.Running);
        Assert.True(warning.GameClock.TwoMinuteWarningTriggered);
        Assert.True(warning.TriggeredTwoMinuteWarning);
        Assert.False(warning.ReachedPeriodEnd);
        Assert.Equal(25 * Hz, warning.PlayClock.RemainingTicks);

        // Approaching quarter end (Q1 0:12 -> clamps at 0:00 and signals period end).
        var q1NearEnd = new GameClockState(1, false, 0, 12 * Hz, true, false, 900 * Hz);
        AcceleratedClockResult periodEnd = policy.ApplyAcceleratedClock(q1NearEnd, playClock40, 20, false, false, false);
        Assert.Equal(12 * Hz, periodEnd.RunoffTicks);
        Assert.Equal(0, periodEnd.GameClock.RemainingTicks);
        Assert.False(periodEnd.GameClock.Running);
        Assert.True(periodEnd.ReachedPeriodEnd);
        Assert.False(periodEnd.TriggeredTwoMinuteWarning);

        Assert.Throws<ArgumentOutOfRangeException>(() => policy.ApplyAcceleratedClock(runningQ1, playClock40, 40, false, false, false));
    }

    [Fact]
    public void NormalInBoundsPlay_EnabledRunsDownToFloorAndAudibleDoesNotDoubleRunoff()
    {
        using var disabled = new AccelScenario(quarter: 1, floorSeconds: null);
        using var enabled20 = new AccelScenario(quarter: 1, floorSeconds: 20);
        using var enabled15 = new AccelScenario(quarter: 1, floorSeconds: 15);

        // Complete an in-bounds play (clock running) then select next plays in huddle.
        ExhibitionCommit disabledPreSnap = RunInBoundsThenSelectNext(disabled);
        ExhibitionCommit enabled20PreSnap = RunInBoundsThenSelectNext(enabled20);
        ExhibitionCommit enabled15PreSnap = RunInBoundsThenSelectNext(enabled15);

        Assert.Equal(ExhibitionPhase.PreSnap, disabledPreSnap.After.Phase);
        Assert.Equal(ExhibitionPhase.PreSnap, enabled20PreSnap.After.Phase);
        Assert.Equal(ExhibitionPhase.PreSnap, enabled15PreSnap.After.Phase);

        Assert.Equal(0, disabledPreSnap.After.AcceleratedClockRunoffTicks);
        Assert.DoesNotContain(disabledPreSnap.Events, static e => e.Kind == ExhibitionEventKind.AcceleratedClockRunoff);

        Assert.True(enabled20PreSnap.After.AcceleratedClockRunoffTicks > 18 * Hz);
        Assert.Contains(enabled20PreSnap.Events, static e => e.Kind == ExhibitionEventKind.AcceleratedClockRunoff);
        Assert.Equal(20 * Hz, enabled20PreSnap.After.PlayClock.RemainingTicks);

        Assert.True(enabled15PreSnap.After.AcceleratedClockRunoffTicks > 23 * Hz);
        Assert.Equal(15 * Hz, enabled15PreSnap.After.PlayClock.RemainingTicks);

        // Game clock delta matches runoff ticks exactly.
        int delta20 = disabledPreSnap.After.GameClock.RemainingTicks - enabled20PreSnap.After.GameClock.RemainingTicks;
        int delta15 = disabledPreSnap.After.GameClock.RemainingTicks - enabled15PreSnap.After.GameClock.RemainingTicks;
        Assert.Equal(enabled20PreSnap.After.AcceleratedClockRunoffTicks, delta20);
        Assert.Equal(enabled15PreSnap.After.AcceleratedClockRunoffTicks, delta15);
        Assert.Equal(5 * Hz, delta15 - delta20);

        // Audible in PreSnap must NOT apply accelerated clock a second time. The formation-aware rule admits a
        // same-formation quick call; the former 22-personnel victory formation cannot audible to 11 personnel.
        int clockBeforeAudible = enabled20.Match.Snapshot.GameClock.RemainingTicks;
        ExhibitionCommit audible = enabled20.Submit(enabled20.Match.Snapshot.Possession,
            ExhibitionCommandKind.Audible, "kneel-check");
        Assert.DoesNotContain(audible.Events, static e => e.Kind == ExhibitionEventKind.AcceleratedClockRunoff);
        Assert.Equal(clockBeforeAudible - 1, audible.After.GameClock.RemainingTicks);
    }

    [Fact]
    public void Incompletion_EnabledAndDisabledHaveIdenticalStoppedClock()
    {
        using var disabled = new AccelScenario(quarter: 1, floorSeconds: null);
        using var enabled = new AccelScenario(quarter: 1, floorSeconds: 20);

        ExhibitionCommit disabledPreSnap = RunPlayThenSelectNext(disabled, "qb-spike");
        ExhibitionCommit enabledPreSnap = RunPlayThenSelectNext(enabled, "qb-spike");

        Assert.False(disabledPreSnap.After.GameClock.Running);
        Assert.False(enabledPreSnap.After.GameClock.Running);
        Assert.Equal(disabledPreSnap.After.GameClock.RemainingTicks, enabledPreSnap.After.GameClock.RemainingTicks);
        Assert.Equal(disabledPreSnap.After.PlayClock.RemainingTicks, enabledPreSnap.After.PlayClock.RemainingTicks);
        Assert.Equal(0, enabledPreSnap.After.AcceleratedClockRunoffTicks);
        Assert.DoesNotContain(enabledPreSnap.Events, static e => e.Kind == ExhibitionEventKind.AcceleratedClockRunoff);
    }

    [Fact]
    public void Timeout_PreventsAcceleratedClockRunoff()
    {
        using var disabled = new AccelScenario(quarter: 1, floorSeconds: null);
        using var enabled = new AccelScenario(quarter: 1, floorSeconds: 20);

        foreach (AccelScenario s in new[] { disabled, enabled })
        {
            s.Snap("qb-kneel");
            s.ToWhistle();
            s.Match.AdvanceOneTick(); // BetweenPlays (running clock)
            s.Match.AdvanceOneTick(); // PlaySelection (running clock)
            s.Submit(s.Match.Snapshot.Possession, ExhibitionCommandKind.CallTimeout);
            s.SelectPlays("qb-kneel", RulesFixture.Defense.Id);
        }

        Assert.False(enabled.Match.Snapshot.GameClock.Running);
        Assert.Equal(disabled.Match.Snapshot.GameClock.RemainingTicks, enabled.Match.Snapshot.GameClock.RemainingTicks);
        Assert.Equal(0, enabled.Match.Snapshot.AcceleratedClockRunoffTicks);
        Assert.DoesNotContain(enabled.Match.Events, static e => e.Kind == ExhibitionEventKind.AcceleratedClockRunoff);
    }

    [Fact]
    public void HurryUpPlay_NeverAppliesAcceleratedClockRunoff()
    {
        using var disabled = new AccelScenario(quarter: 1, floorSeconds: null);
        using var enabled = new AccelScenario(quarter: 1, floorSeconds: 20);

        ExhibitionCommit disabledHurry = RunInBoundsThenHurryUp(disabled);
        ExhibitionCommit enabledHurry = RunInBoundsThenHurryUp(enabled);

        Assert.True(disabledHurry.After.HurryUpActive);
        Assert.True(enabledHurry.After.HurryUpActive);
        Assert.True(enabledHurry.After.GameClock.Running);
        Assert.Equal(0, enabledHurry.After.AcceleratedClockRunoffTicks);
        Assert.DoesNotContain(enabledHurry.Events, static e => e.Kind == ExhibitionEventKind.AcceleratedClockRunoff);
        Assert.Equal(disabledHurry.After.GameClock.RemainingTicks, enabledHurry.After.GameClock.RemainingTicks);
        Assert.Equal(disabledHurry.After.PlayClock.RemainingTicks, enabledHurry.After.PlayClock.RemainingTicks);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void ApproachingTwoMinuteWarning_ClampsAtTwoMinutesAndNeverBypassesWarning(int quarter)
    {
        using var disabled = new AccelScenario(quarter: quarter, floorSeconds: null);
        using var enabled = new AccelScenario(quarter: quarter, floorSeconds: 20);

        // Set running clock to 2:08 (128s) right as the in-bounds play finishes.
        const int startTicks = 128 * Hz;
        foreach (AccelScenario s in new[] { disabled, enabled })
        {
            s.Snap("qb-kneel");
            s.Progression.SetNextRunningTick(startTicks + 46);
            s.ToWhistle();
            s.Match.AdvanceOneTick(); // BetweenPlays
            s.Match.AdvanceOneTick(); // PlaySelection (clock running just above 2:00)
        }

        ExhibitionCommit disabledResult = disabled.SelectPlays("qb-kneel", RulesFixture.Defense.Id);
        ExhibitionCommit enabledResult = enabled.SelectPlays("qb-kneel", RulesFixture.Defense.Id);

        // Disabled enters PreSnap above 2:00 without warning yet.
        Assert.Equal(ExhibitionPhase.PreSnap, disabledResult.After.Phase);
        Assert.True(disabledResult.After.GameClock.RemainingTicks > WarningTicks);
        Assert.False(disabledResult.After.GameClock.TwoMinuteWarningTriggered);

        // Enabled clamps at EXACTLY 2:00 (7200 ticks), triggers TwoMinuteWarning, resets play clock to 25s!
        Assert.Contains(enabledResult.Events, static e => e.Kind == ExhibitionEventKind.AcceleratedClockRunoff);
        Assert.Contains(enabledResult.Events, static e => e.Kind == ExhibitionEventKind.TwoMinuteWarning);
        Assert.Equal(WarningTicks, enabledResult.After.GameClock.RemainingTicks);
        Assert.False(enabledResult.After.GameClock.Running);
        Assert.True(enabledResult.After.GameClock.TwoMinuteWarningTriggered);
        Assert.Equal(25 * Hz, enabledResult.After.PlayClock.RemainingTicks);
        Assert.Equal(ExhibitionPhase.PlaySelection, enabledResult.After.Phase);
    }

    [Theory]
    [InlineData(1, ExhibitionPhase.QuarterBreak)]
    [InlineData(2, ExhibitionPhase.Halftime)]
    [InlineData(4, ExhibitionPhase.Final)]
    public void ApproachingQuarterEnd_ClampsAtZeroAndEndsPeriodLegally(int quarter, ExhibitionPhase expectedEndPhase)
    {
        using var disabled = new AccelScenario(quarter: quarter, floorSeconds: null);
        using var enabled = new AccelScenario(quarter: quarter, floorSeconds: 20);

        // For Q2 and Q4, administer two-minute warning first so we test the 0:00 period boundary cleanly.
        if (quarter is 2 or 4)
        {
            disabled.AdministerWarning();
            enabled.AdministerWarning();
        }

        foreach (AccelScenario s in new[] { disabled, enabled })
        {
            s.Snap("qb-kneel");
            s.Progression.SetNextRunningTick(12 * Hz + 46);
            s.ToWhistle();
            s.Match.AdvanceOneTick(); // BetweenPlays
            s.Match.AdvanceOneTick(); // PlaySelection (~12s left, clock running)
        }

        ExhibitionCommit disabledResult = disabled.SelectPlays("qb-kneel", RulesFixture.Defense.Id);
        ExhibitionCommit enabledResult = enabled.SelectPlays("qb-kneel", RulesFixture.Defense.Id);

        Assert.Equal(ExhibitionPhase.PreSnap, disabledResult.After.Phase);
        Assert.True(disabledResult.After.GameClock.RemainingTicks > 0);

        Assert.Equal(expectedEndPhase, enabledResult.After.Phase);
        Assert.Equal(0, enabledResult.After.GameClock.RemainingTicks);
        Assert.False(enabledResult.After.GameClock.Running);
        Assert.Contains(enabledResult.Events, static e => e.Kind == ExhibitionEventKind.AcceleratedClockRunoff);
        Assert.Contains(enabledResult.Events, static e => e.Kind == ExhibitionEventKind.QuarterEnded);
    }

    private static ExhibitionCommit RunInBoundsThenSelectNext(AccelScenario s) => RunPlayThenSelectNext(s, "qb-kneel");

    private static ExhibitionCommit RunPlayThenSelectNext(AccelScenario s, string playId)
    {
        s.Snap(playId);
        s.ToWhistle();
        s.Match.AdvanceOneTick(); // BetweenPlays
        s.Match.AdvanceOneTick(); // PlaySelection
        return s.SelectPlays("qb-kneel", RulesFixture.Defense.Id);
    }

    private static ExhibitionCommit RunInBoundsThenHurryUp(AccelScenario s)
    {
        s.Snap("qb-kneel");
        s.ToWhistle();
        s.Match.AdvanceOneTick(); // BetweenPlays
        return s.Submit(s.Match.Snapshot.Possession, ExhibitionCommandKind.RequestHurryUp);
    }

    private sealed class AccelScenario : IDisposable
    {
        private readonly long[] _sequences = new long[2];

        internal AccelScenario(int quarter, int? floorSeconds)
        {
            PlayDefinition offense = RulesFixture.Offense;
            PlayDefinition defense = RulesFixture.Defense;
            PlayDefinition kneel = RulesFixture.Kneel;
            PlayDefinition kneelCheck = kneel with { Id = "kneel-check" };
            PlayDefinition spike = offense with { Id = "qb-spike" };

            Progression = new BoundaryProgression(quarter);
            var config = new ExhibitionConfig("home", "away", ControlMode.Human, ControlMode.Human,
                RulesetCatalog.Pro2025, Seed: 46, QuarterLengthSeconds: 360, OvertimeEnabled: false)
            {
                AcceleratedClockFloorSeconds = floorSeconds
            };
            Match = new ExhibitionMatch(config, [offense, kneel, kneelCheck, spike], [defense],
                progression: Progression, specialTeams: new FixedKickoff());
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
                for (int i = 0; i < 3 * Hz && Match.Snapshot.Phase == ExhibitionPhase.LivePlay; i++)
                {
                    Match.AdvanceOneTick();
                }

                Match.AdvanceOneTick();
                Match.AdvanceOneTick();
            }

            Assert.Equal(ExhibitionPhase.PlaySelection, Match.Snapshot.Phase);
        }

        internal ExhibitionCommit Submit(TeamSide team, ExhibitionCommandKind kind, string? play = null, KickIntent? kick = null)
        {
            ExhibitionSnapshot before = Match.Snapshot;
            bool toss = kind == ExhibitionCommandKind.ChooseCoinToss;
            long seq = ++_sequences[(int)team];
            var cmd = new ExhibitionCommand(ContractVersion.Current, before.MatchId, seq,
                new SimulationTick(before.GameTick.Value + 1), team, kind, play,
                toss ? CoinTossCall.Heads : null, toss ? CoinTossChoice.Receive : null, kick);
            Assert.True(Match.Submit(team, cmd), $"{kind} rejected in {before.Phase}.");
            return Match.AdvanceOneTick();
        }

        internal ExhibitionCommit SelectPlays(string offense, string defense)
        {
            TeamSide team = Match.Snapshot.Possession;
            Submit(team, ExhibitionCommandKind.SelectOffensePlay, offense);
            return Submit(ScrimmageSpots.Other(team), ExhibitionCommandKind.SelectDefensePlay, defense);
        }

        internal ExhibitionCommit Snap(string offense = "qb-kneel")
        {
            SelectPlays(offense, RulesFixture.Defense.Id);
            return Submit(Match.Snapshot.Possession, ExhibitionCommandKind.Snap);
        }

        internal ExhibitionCommit ToWhistle()
        {
            for (int i = 0; i < 1600; i++)
            {
                ExhibitionCommit commit = Match.AdvanceOneTick();
                if (commit.After.Phase == ExhibitionPhase.DeadBall)
                {
                    return commit;
                }
            }

            throw new InvalidOperationException("Live play did not reach whistle.");
        }

        internal void AdministerWarning()
        {
            Snap("qb-spike");
            Progression.SetNextRunningTick(WarningTicks + 1);
            ToWhistle();
            Match.AdvanceOneTick();
            Match.AdvanceOneTick();
        }

        public void Dispose() => Match.Dispose();
    }

    private sealed class BoundaryProgression(int quarter) : IGameProgression
    {
        private readonly BaselineGameProgression _baseline = new();
        private int? _next;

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

    private sealed class FixedKickoff : ISpecialTeamsResolver
    {
        public KickOutcomeSnapshot Resolve(KickResolutionContext context) => new(context.Intent.Kind,
            30, 0.7f, 8, 2, Vector3.Zero, null, null, KickResultKind.Touchback35, 0,
            ScrimmageSpots.WorldX(35, -context.KickingAttackSign));
    }
}

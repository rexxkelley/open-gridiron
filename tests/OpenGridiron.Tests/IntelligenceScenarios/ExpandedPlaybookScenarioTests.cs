// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceScenarios;

public sealed class ExpandedPlaybookScenarioTests
{
    private const ulong Seed = 42;
    private const string BaseTwoHigh = "base-43-cover2";
    private const string BaseMatch = "base-34-seam-match";

    [Theory]
    [InlineData("shotgun-inside-zone", 0)]
    [InlineData("shotgun-outside-zone", 1, true)]
    [InlineData("singleback-dive", 0)]
    [InlineData("i-form-iso", 0)]
    [InlineData("strong-i-power", 1)]
    [InlineData("weak-i-counter", -1)]
    [InlineData("strong-i-toss-look", 1)]
    [InlineData("pistol-sweep", -1, true)]
    public void BackfieldConceptsHandOffAndReadDifferentLanes(string offense, int outsideSide, bool expectEarlyCutback = false)
    {
        PlayRep rep = Run(offense, BaseTwoHigh);
        SimulationEvent exchange = Assert.Single(rep.Events, static e => e.Kind == SimulationEventKind.HandoffCompleted);
        Assert.Equal(new PlayerId(2), exchange.PlayerId);
        Assert.Equal(new PlayerId(2), rep.Ticks[(int)exchange.Tick.Value - 1].Snapshot.Passing!.Ball.Owner);
        Assert.DoesNotContain(rep.Events, static e => e.Kind == SimulationEventKind.PassReleased);
        Assert.True(rep.Ended, PlayScenario.Describe(rep));

        float laneY = rep.Options.Offense.Assignments.Single(static a => a.Slot == 1).ZoneCenter.Y;
        Assert.Equal(outsideSide, MathF.Abs(laneY) > 2.5f ? MathF.Sign(laneY) : 0);
        PlayerDecisionDiagnostic firstCarry = rep.Ticks.Select(tick => Diagnostic(tick, 2)).First(IsRunRead);
        if (expectEarlyCutback)
        {
            Assert.Equal(DecisionReason.RunCutback, firstCarry.Reason);
            Assert.True(MathF.Abs(firstCarry.AimPointMeters.Y - laneY) > 3f, firstCarry.ToString());
        }
        else if (outsideSide == 0)
        {
            Assert.InRange(firstCarry.AimPointMeters.Y, -3, 3);
        }
        else
        {
            Assert.True(firstCarry.AimPointMeters.Y * outsideSide > 2.5f, firstCarry.ToString());
        }
    }

    [Fact]
    public void UnderCenterSneakDrivesImmediatelyWhileShotgunDrawSellsThePass()
    {
        PlayRep sneak = Run("goal-line-qb-sneak", "goal-line-bear");
        PlayRep draw = Run("shotgun-qb-draw", BaseTwoHigh);

        Assert.True(IsRunRead(Diagnostic(sneak.Ticks[0], 1)));
        Assert.Equal(DecisionReason.DropbackTiming, Diagnostic(draw.Ticks[0], 1).Reason);
        Assert.NotEqual(DecisionReason.PassSetAnchor, Diagnostic(sneak.Ticks[0], 7).Reason);
        Assert.Equal(DecisionReason.PassSetAnchor, Diagnostic(draw.Ticks[0], 7).Reason);
        Assert.DoesNotContain(sneak.Events, static e => e.Kind == SimulationEventKind.HandoffCompleted);
        Assert.Equal(new PlayerId(1), Assert.Single(sneak.Events, static e => e.Kind == SimulationEventKind.CarrierDowned).PlayerId);
        Assert.True(sneak.Ended, PlayScenario.Describe(sneak));
    }

    [Fact]
    public void QuickFloodDeepAndScreenConceptsProduceDifferentThrowWindows()
    {
        // Slants are the quick game's answer to two-high. Curl-flat is not: the hook defender walls the curl and the
        // cloud corner squats on the flat, so it waits for the curl to settle.
        PlayRep quick = Run("shotgun-slants", BaseTwoHigh);
        PlayRep flood = Run("pistol-flood", BaseTwoHigh);
        PlayRep deep = Run("singleback-post-corner", BaseTwoHigh);
        PlayRep screen = Run("shotgun-rb-screen", BaseTwoHigh);
        PlayTick quickThrow = Release(quick);
        PlayTick floodThrow = Release(flood);
        PlayTick deepThrow = Release(deep);
        PlayTick screenThrow = Release(screen);

        Assert.True(deepThrow.Tick > quickThrow.Tick + 20);
        Assert.True(TargetDepth(deepThrow) > TargetDepth(quickThrow) + 3f);
        // The flood is a three-level read that develops after the quick game's first window. Against this
        // two-high shell it usually ends in the flat, so its depth is not compared with the quick game's.
        Assert.True(floodThrow.Tick > quickThrow.Tick);
        Assert.Equal(new PlayerId(2), screenThrow.Snapshot.Passing!.Diagnostics.Target);
        Assert.True(TargetDepth(screenThrow) < 0);
        Assert.Equal(AssignmentKind.RunBlock, screenThrow.Snapshot.Intelligence!.Players[4].Kind);
        Assert.Contains(screen.Events, static e => e.Kind == SimulationEventKind.CatchCompleted && e.PlayerId.Value == 2);
    }

    [Fact]
    public void EmptyChoiceReadsOpenSlantAndBeatsFiveManPressureWithTheHotSlant()
    {
        PlayRep twoHigh = Run("empty-choice", BaseTwoHigh);
        PlayRep pressure = Run("empty-choice", "dime-cross-pressure");
        PlayTick release = Release(twoHigh);
        Assert.Equal(new PlayerId(5), release.Snapshot.Passing!.Diagnostics.Target);
        Assert.Equal(RouteKind.Slant, release.Snapshot.Intelligence!.Players[4].Route);

        // Five protectors count five rushers, so the slant comes out sooner than against two-high, before the
        // cross dog gets home.
        PlayTick hot = Release(pressure);
        Assert.NotEqual(DecisionTrace.Sack, pressure.Decision);
        Assert.Equal(new PlayerId(5), hot.Snapshot.Passing!.Diagnostics.Target);
        Assert.True(hot.Tick < release.Tick, $"hot {hot.Tick} vs two-high {release.Tick}");
        Assert.DoesNotContain(pressure.Events, static e => e.Kind == SimulationEventKind.QuarterbackSacked);
        Assert.Equal(4, twoHigh.Ticks[0].Snapshot.Intelligence!.Players.Count(static row => row.Kind == AssignmentKind.Rush));
        Assert.Equal(5, pressure.Ticks[0].Snapshot.Intelligence!.Players.Count(static row => row.Kind == AssignmentKind.Rush));
        Assert.Equal(AssignmentKind.Rush, pressure.Ticks[0].Snapshot.Intelligence!.Players[15].Kind);
    }

    [Fact]
    public void ManRobberSpyAndSeamMatchRespondToTheSamePassConceptDifferently()
    {
        const string offense = "shotgun-verticals";
        PlayRep man = Run(offense, "nickel-robber-bracket");
        PlayRep match = Run(offense, BaseMatch);
        PlayRep zone = Run(offense, BaseTwoHigh);
        PlayRep palms = Run(offense, "dime-palms-look");

        PlayerDecisionDiagnostic slotCorner = Diagnostic(man.Ticks[0], 20);
        Assert.Equal(DecisionReason.ManLeverageTrail, slotCorner.Reason);
        Assert.Equal(new PlayerId(6), slotCorner.TargetPlayer);
        Assert.Equal(DecisionReason.ZoneDropLandmark, Diagnostic(man.Ticks[0], 22).Reason);
        Assert.Contains(man.Ticks, static tick =>
            Diagnostic(tick, 22) is { Reason: DecisionReason.ZoneMatchThreat, TargetPlayer.Value: 6 });
        Assert.Equal(DecisionReason.ZoneDropLandmark, Diagnostic(zone.Ticks[0], 21).Reason);
        Assert.Equal(DecisionReason.RunCutbackSpy, Diagnostic(palms.Ticks[0], 16).Reason);
        Assert.Contains(match.Ticks, static tick => tick.Snapshot.Intelligence!.Diagnostics!.Any(static d =>
            d.Player.Value is 16 or 17 or 18 && d.Reason == DecisionReason.ZoneCarrySeam));
    }

    [Theory]
    [InlineData("dime-quarters", 4, 17f, 18f)]
    [InlineData("nickel-split-field", 3, 17f, 18f)]
    [InlineData("cover4-prevent", 4, 23f, 25f)]
    public void DeepZonesHoldSeparateLanesAndMatchVerticalThreats(string defense, int count, float minDepth, float maxDepth)
    {
        PlayRep rep = Run("shotgun-verticals", defense);
        int[] defenders = [.. rep.Options.Defense.Assignments
            .Where(static a => a.Kind == AssignmentKind.ZoneCover && a.DepthMeters >= 15)
            .OrderBy(static a => a.ZoneCenter.Y).Select(static a => a.Slot + 12)];
        Assert.Equal(count, defenders.Length);

        float previousY = float.NegativeInfinity;
        foreach (int defender in defenders)
        {
            PlayerDecisionDiagnostic initial = Diagnostic(rep.Ticks[0], defender);
            Assert.Equal(DecisionReason.ZoneDropLandmark, initial.Reason);
            Assert.InRange(initial.AimPointMeters.X, minDepth - 0.25f, maxDepth + 0.25f);
            Assert.True(initial.AimPointMeters.Y > previousY);
            previousY = initial.AimPointMeters.Y;
        }

        var reads = rep.Ticks.Select(tick => defenders.Select(defender => Diagnostic(tick, defender))
            .Where(static d => d.Reason == DecisionReason.ZoneMatchThreat).ToArray()).ToArray();
        Assert.Contains(reads, static frame => frame.Length >= 2);
        Assert.All(reads, static frame =>
            Assert.Equal(frame.Length, frame.Select(static d => d.TargetPlayer).Distinct().Count()));

        if (defense == "cover4-prevent")
        {
            PlayRep replay = PlayScenario.Run(rep.Options);
            Assert.Equal(rep.FinalHash, replay.FinalHash);
            Assert.Equal(rep.Events, replay.Events);
        }
    }

    [Fact]
    public void GoalLineBearPacksEightInTheBoxAndCommitsAnExtraEdgeRusher()
    {
        PlayDefinition offense = PlayScenario.LoadOffense("goal-line-power");
        PlayDefinition bear = PlayScenario.LoadDefense("goal-line-bear");
        PlayDefinition baseFront = PlayScenario.LoadDefense(BaseTwoHigh);
        using MatchRunner tight = PlayDrill.Create(new PlayOptions(offense, bear, Seed: Seed,
            IncludeDecisionDiagnostics: true));
        using MatchRunner baseRunner = PlayDrill.Create(new PlayOptions(offense, baseFront, Seed: Seed,
            IncludeDecisionDiagnostics: true));

        Assert.Equal(8, InBox(tight.Snapshot));
        Assert.True(InBox(baseRunner.Snapshot) <= 7);
        Assert.Equal(6, tight.AdvanceOneTick().Snapshot.Intelligence!.Players.Count(static row => row.Kind == AssignmentKind.Rush));
        Assert.Equal(4, baseRunner.AdvanceOneTick().Snapshot.Intelligence!.Players.Count(static row => row.Kind == AssignmentKind.Rush));
    }

    private static PlayRep Run(string offense, string defense) =>
        PlayScenario.Run(new PlayOptions(PlayScenario.LoadOffense(offense), PlayScenario.LoadDefense(defense),
            Seed: Seed, IncludeDecisionDiagnostics: true));

    private static PlayTick Release(PlayRep rep)
    {
        Assert.True(rep.Ended, PlayScenario.Describe(rep));
        return Assert.Single(rep.Ticks, static t => t.Events.Any(static e => e.Kind == SimulationEventKind.PassReleased));
    }

    private static float TargetDepth(PlayTick release) =>
        release.Snapshot.Players[release.Snapshot.Passing!.Diagnostics.Target!.Value.Value - 1].PositionMeters.X;

    private static PlayerDecisionDiagnostic Diagnostic(PlayTick tick, int player) =>
        tick.Snapshot.Intelligence!.Diagnostics!.Single(d => d.Player.Value == player);

    private static bool IsRunRead(PlayerDecisionDiagnostic d) =>
        d.Reason is DecisionReason.RunLaneCommit or DecisionReason.RunCutback or DecisionReason.RunFollowLead;

    private static int InBox(MatchSnapshot snapshot) => snapshot.Players.Count(static p =>
        p.TeamId.Value == 2 && p.PositionMeters.X <= 5f && MathF.Abs(p.PositionMeters.Y) <= 5f);
}

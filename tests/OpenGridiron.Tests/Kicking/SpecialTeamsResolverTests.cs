// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.Foundation;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Kicking;

public sealed class SpecialTeamsResolverTests(ITestOutputHelper output)
{
    private static readonly string PlayDirectory = Path.Combine(FoundationTestSupport.BaseContentDirectory, "plays");

    [Theory]
    [InlineData(KickKind.Kickoff, 0.88f, 0.79f, 35)]
    [InlineData(KickKind.OnsideKick, 0.94f, 0.15f, 35)]
    [InlineData(KickKind.Punt, 0.95f, 1.02f, 34)]
    [InlineData(KickKind.FieldGoal, 1, 0.70f, 71)]
    [InlineData(KickKind.ExtraPoint, 0.8f, 0.79f, 85)]
    public void ResolvesEveryKickDeterministicallyAndMirrorsBothAttackDirections(
        KickKind kind, float power, float angle, float yardLine)
    {
        var resolver = new SpecialTeamsResolver(KickFixture.Rules);
        var intent = new KickIntent(kind, power, 0.02f, angle);
        foreach (ulong seed in new ulong[] { 0, 42, ulong.MaxValue })
        {
            KickResolutionContext context = KickFixture.Context(intent, yardLine, seed);
            KickOutcomeSnapshot positive = resolver.Resolve(context);
            KickOutcomeSnapshot negative = resolver.Resolve(context with { KickingAttackSign = -1, KickingTeam = TeamSide.Away });
            Assert.Equal(Bits(positive), Bits(resolver.Resolve(context)));
            Assert.Equal(Bits(negative), Bits(resolver.Resolve(context with { KickingAttackSign = -1, KickingTeam = TeamSide.Away })));
            Assert.Equal(kind, positive.Kind);
            Assert.NotEqual(KickResultKind.None, positive.ResultKind);
            Assert.Equal(positive.ResultKind, negative.ResultKind);
            Assert.Equal(positive.LaunchSpeedMetersPerSecond, negative.LaunchSpeedMetersPerSecond);
            Assert.Equal(positive.LaunchAngleRadians, negative.LaunchAngleRadians);
            Assert.Equal(positive.HangTimeSeconds, negative.HangTimeSeconds, 4);
            Assert.Equal(positive.ReturnYards, negative.ReturnYards, 4);
            Assert.Equal(-positive.FinalSpotXMeters, negative.FinalSpotXMeters, 4);
            Assert.Equal(-positive.LandingSpotMeters.X, negative.LandingSpotMeters.X, 4);
            Assert.Equal(-positive.LandingSpotMeters.Y, negative.LandingSpotMeters.Y, 4);
            Assert.Equal(-positive.GoalpostCrossingYMeters, negative.GoalpostCrossingYMeters);
            Assert.Equal(positive.GoalpostCrossingZMeters, negative.GoalpostCrossingZMeters);
        }
    }

    [Fact]
    public void TeamLookupUsesPunterOnlyForPuntsAndValidatesInput()
    {
        int kickerCalls = 0;
        int punterCalls = 0;
        var resolver = new SpecialTeamsResolver(KickFixture.Rules,
            side =>
            {
                Assert.Equal(TeamSide.Away, side);
                kickerCalls++;
                return KickerAttributes.Reference with { LegStrength = 0.9f };
            },
            side =>
            {
                Assert.Equal(TeamSide.Home, side);
                punterCalls++;
                return KickerAttributes.PunterReference with { LegStrength = 0.55f };
            });
        var reference = new SpecialTeamsResolver(KickFixture.Rules);
        KickResolutionContext place = KickFixture.Context(new KickIntent(KickKind.ExtraPoint, 0.8f, 0, 0.79f), 85)
            with
        { KickingTeam = TeamSide.Away };
        KickResolutionContext punt = KickFixture.Context(new KickIntent(KickKind.Punt, 0.95f, 0, 1f), 34);

        Assert.True(resolver.Resolve(place).LaunchSpeedMetersPerSecond > reference.Resolve(place).LaunchSpeedMetersPerSecond);
        Assert.True(resolver.Resolve(punt).LaunchSpeedMetersPerSecond < reference.Resolve(punt).LaunchSpeedMetersPerSecond);
        Assert.Throws<ArgumentException>(() => resolver.Resolve(punt with { KickingAttackSign = 0 }));
        Assert.Throws<ArgumentException>(() => resolver.Resolve(punt with { Intent = punt.Intent with { Power = float.NaN } }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SpecialTeamsResolver(KickFixture.Rules,
            _ => new KickerAttributes(Accuracy: float.NaN)).Resolve(place));
        Assert.Equal(1, kickerCalls);
        Assert.Equal(1, punterCalls);
    }

    [Theory]
    [InlineData("kickoff-dynamic", true)]
    [InlineData("kickoff-return", false)]
    [InlineData("punt-standard", true)]
    [InlineData("punt-return", false)]
    [InlineData("field-goal", true)]
    [InlineData("field-goal-block", false)]
    [InlineData("qb-kneel", true)]
    [InlineData("qb-spike", true)]
    public void LoadsOriginalSchemaV1FormationsWithElevenAssignments(string id, bool offense)
    {
        string suffix = offense ? ".offense.json" : ".defense.json";
        PlayDefinition play = PlaybookLoader.LoadFile(Path.Combine(PlayDirectory, id + suffix));

        Assert.Equal(id, play.Id);
        Assert.Equal(1, play.SchemaVersion);
        Assert.Equal(Enumerable.Range(0, 11), play.Slots.Select(slot => slot.Slot));
        Assert.Equal(Enumerable.Range(0, 11), play.Assignments.Select(assignment => assignment.Slot));
        Assert.Equal(offense, play.Slots[0].Role == PositionRole.Quarterback);
        Assert.Equal(PlaybookLoader.ComputeDigest(play),
            PlaybookLoader.ComputeDigest(Assert.Single(SpecialTeamsPlaybooks.Load(PlayDirectory), item => item.Id == id)));
    }

    [Fact]
    public void ExhibitionAcceptsTheResolverAndCommitsTheOpeningKick()
    {
        var rules = KickFixture.Rules with { Id = "test-fly-touchback", FlyTouchbackYards = 32 };
        var config = KickFixture.Config with { Ruleset = rules };
        var plays = SpecialTeamsPlaybooks.Load(PlayDirectory);
        using var match = new ExhibitionMatch(config,
            plays.Where(play => play.Slots[0].Role == PositionRole.Quarterback),
            plays.Where(play => play.Slots[0].Role != PositionRole.Quarterback),
            specialTeams: new SpecialTeamsResolver(rules));
        for (int tick = 0; tick < 12 * ExhibitionMatch.TickRateHz && match.Snapshot.LastKick is null; tick++)
        {
            match.AdvanceOneTick();
        }

        KickOutcomeSnapshot kick = Assert.IsType<KickOutcomeSnapshot>(match.Snapshot.LastKick);
        Assert.Equal(KickKind.Kickoff, kick.Kind);
        Assert.Equal(KickResultKind.Touchback35, kick.ResultKind);
        Assert.Equal(32, match.Snapshot.DownDistance.LineOfScrimmageYardsFromOwnGoal, 3);
        Assert.Contains(match.Events, fact => fact.Kind == ExhibitionEventKind.Touchback);
    }

    [Fact]
    public void ReturnCoverageProducesRoutineGainsAndBreakaways()
    {
        var resolver = new SpecialTeamsResolver(KickFixture.Rules);
        var kickoff = new KickIntent(KickKind.Kickoff, 0.88f, 0, 0.79f);
        var punt = new KickIntent(KickKind.Punt, 0.95f, 0, 1.05f);
        var onside = new KickIntent(KickKind.OnsideKick, 1, 0.12f, 0.16f);
        var kickReturns = new List<float>();
        var puntReturns = new List<float>();
        int fairCatches = 0;
        int touchdowns = 0;
        int recovered = 0;
        const int attempts = 2400;
        for (ulong seed = 1; seed <= attempts; seed++)
        {
            KickOutcomeSnapshot kickResult = resolver.Resolve(KickFixture.Context(kickoff, seed: seed));
            if (kickResult.ResultKind == KickResultKind.Returned)
            {
                kickReturns.Add(kickResult.ReturnYards);
                touchdowns += kickResult.FinalSpotXMeters == -ScrimmageSpots.Goal ? 1 : 0;
            }

            KickOutcomeSnapshot puntResult = resolver.Resolve(KickFixture.Context(punt, ownYards: 34, seed: seed));
            if (puntResult.ResultKind == KickResultKind.Returned)
            {
                puntReturns.Add(puntResult.ReturnYards);
            }

            fairCatches += puntResult.ResultKind == KickResultKind.FairCatch ? 1 : 0;
            KickOutcomeSnapshot onsideResult = resolver.Resolve(KickFixture.Context(onside, seed: seed));
            if (onsideResult.ResultKind == KickResultKind.OnsideRecoveredKicking)
            {
                Assert.True(onsideResult.FinalSpotXMeters >= ScrimmageSpots.WorldX(45, 1) - 0.001f);
                recovered++;
            }
        }

        output.WriteLine(FormattableString.Invariant(
            $"Kickoff {kickReturns.Count} returns: mean {kickReturns.Average():F2}, max {kickReturns.Max():F2}, touchdowns {touchdowns}."));
        output.WriteLine(FormattableString.Invariant(
            $"Punt {puntReturns.Count} returns: mean {puntReturns.Average():F2}, max {puntReturns.Max():F2}, fair catches {fairCatches}."));
        output.WriteLine(FormattableString.Invariant($"Kicking-team onside recoveries {recovered}/{attempts}."));
        Assert.InRange(kickReturns.Average(), 24, 28);
        Assert.InRange(puntReturns.Average(), 8, 11);
        Assert.InRange(touchdowns, 1, attempts / 30);
        Assert.True(puntReturns.Max() > 30);
        Assert.InRange(fairCatches, 1, attempts - 1);
        Assert.InRange(recovered, 1, attempts / 2);
    }

    private static int[] Bits(KickOutcomeSnapshot kick) =>
    [
        (int)kick.Kind, (int)kick.ResultKind,
        BitConverter.SingleToInt32Bits(kick.LaunchSpeedMetersPerSecond),
        BitConverter.SingleToInt32Bits(kick.LaunchAngleRadians),
        BitConverter.SingleToInt32Bits(kick.HangTimeSeconds),
        BitConverter.SingleToInt32Bits(kick.MaxHeightMeters),
        BitConverter.SingleToInt32Bits(kick.LandingSpotMeters.X),
        BitConverter.SingleToInt32Bits(kick.LandingSpotMeters.Y),
        BitConverter.SingleToInt32Bits(kick.LandingSpotMeters.Z),
        BitConverter.SingleToInt32Bits(kick.GoalpostCrossingYMeters ?? float.NaN),
        BitConverter.SingleToInt32Bits(kick.GoalpostCrossingZMeters ?? float.NaN),
        BitConverter.SingleToInt32Bits(kick.ReturnYards),
        BitConverter.SingleToInt32Bits(kick.FinalSpotXMeters)
    ];
}

internal static class KickFixture
{
    internal static RulesetDefinition Rules { get; } = RulesetCatalog.Pro2025;
    internal static ExhibitionConfig Config { get; } = new("home", "away", ControlMode.Ai, ControlMode.Ai, Rules, Seed: 88);
    private static readonly ExhibitionSnapshot Snapshot = new(
        new MatchId(1), new SimulationTick(1), ExhibitionPhase.PreSnap, Config, TeamSide.Home, null,
        new ScoreState(0, 0, [], [], 3, 3), new GameClockState(4, false, 0, 120, false, true, 54000),
        default, default, null, null, null, [], null, 0, 0, null, false, "");

    internal static KickResolutionContext Context(KickIntent intent, float ownYards = 67, ulong seed = 42) =>
        new(Snapshot with
        {
            DownDistance = new DownDistanceState(4, 5, ownYards, MathF.Min(100, ownYards + 5), false, 1,
                intent.Kind == KickKind.ExtraPoint, intent.Kind is KickKind.Kickoff or KickKind.OnsideKick)
        }, TeamSide.Home, 1, intent, seed);
}

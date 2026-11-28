// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Passing;
using OpenGridiron.Simulation.Rules;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Kicking;

public sealed class KickingPhysicsTests(ITestOutputHelper output)
{
    private static readonly SpecialTeamsResolver Resolver = new(KickFixture.Rules);
    private static readonly float EndLine = (float)FieldDimensions.Reference.EndLineXMeters;
    private static readonly float BallRadius = FootballProperties.Reference.RadiusMeters;

    [Theory]
    [InlineData(1, 0, 5, KickResultKind.Good)]
    [InlineData(-1, 0, 5, KickResultKind.Good)]
    [InlineData(1, 5, 5, KickResultKind.MissedWideLeft)]
    [InlineData(-1, 5, 5, KickResultKind.MissedWideLeft)]
    [InlineData(1, -5, 5, KickResultKind.MissedWideRight)]
    [InlineData(-1, -5, 5, KickResultKind.MissedWideRight)]
    [InlineData(1, 0, 2, KickResultKind.Short)]
    [InlineData(-1, 0, 2, KickResultKind.Short)]
    public void SweepsTheEndLineInTheKickingTeamsFrame(int direction, float lateral, float elevation, KickResultKind expected)
    {
        var start = new Vector3(direction * (EndLine - 1), direction * lateral, elevation);
        var end = start with { X = direction * (EndLine + 1) };
        GoalpostCrossing hit = GoalpostGeometry.EvaluateCrossing(start, end, BallRadius, direction, KickFixture.Rules);
        Assert.Equal(expected, hit.Result);
        Assert.Equal(direction * EndLine, hit.Position.X);
        Assert.Equal(Vector3.Zero, hit.ContactNormal);
        Assert.Equal(0.5f, hit.Fraction);
    }

    [Fact]
    public void SweepsBothTubesBeforeThePlaneAndReportsAnImpactNormal()
    {
        float height = KickFixture.Rules.CrossbarHeightMeters;
        float halfWidth = KickFixture.Rules.WidthMeters / 2;
        var upright = new Vector3(EndLine - 0.1f, halfWidth, 5);
        var bar = new Vector3(EndLine - 0.1f, 0, height);
        GoalpostCrossing uprightHit = GoalpostGeometry.EvaluateCrossing(upright with { X = EndLine - 1 }, upright,
            BallRadius, 1, KickFixture.Rules);
        GoalpostCrossing barHit = GoalpostGeometry.EvaluateCrossing(bar with { X = EndLine - 1 }, bar,
            BallRadius, 1, KickFixture.Rules);

        Assert.Equal(KickResultKind.MissedWideLeft, uprightHit.Result);
        Assert.Equal(KickResultKind.Short, barHit.Result);
        Assert.InRange(uprightHit.ContactNormal.X, -1, -0.8f);
        Assert.InRange(barHit.ContactNormal.X, -1, -0.8f);
        Assert.True(uprightHit.ContactNormal.Y < 0);
        Assert.True(barHit.ContactNormal.Z > 0);
        Assert.True(uprightHit.Position.X < EndLine && barHit.Position.X < EndLine);

        var clearance = upright with { Y = halfWidth - BallRadius - 0.002f };
        Assert.Equal(KickResultKind.Good, GoalpostGeometry.EvaluateCrossing(clearance,
            clearance with { X = EndLine + 0.1f }, BallRadius, 1, KickFixture.Rules).Result);
    }

    [Fact]
    public void AFlightThatTouchesGroundBeforeTheEndLineIsShort()
    {
        var start = new Vector3(EndLine - 2, 0, 1);
        var ground = new Vector3(EndLine - 1, 0, BallRadius);
        Assert.Equal(KickResultKind.Short,
            GoalpostGeometry.EvaluateCrossing(start, ground, BallRadius, 1, KickFixture.Rules).Result);
    }

    [Fact]
    public void AnUprightImpactCanSendTheBallBackIntoTheField()
    {
        const int distance = 45;
        var intent = new KickIntent(KickKind.FieldGoal, 1, 0, 0.52f);
        KickOutcomeSnapshot center = Resolver.Resolve(KickFixture.Context(intent, 117 - distance, seed: 42));
        Assert.Equal(KickResultKind.Good, center.ResultKind);
        float uprightY = KickFixture.Rules.WidthMeters / 2 + GoalpostGeometry.PostRadiusMeters;
        float horizontal = distance * ScrimmageSpots.Yard;
        float aimAtPost = MathF.Atan2(uprightY, horizontal) -
            MathF.Atan2(center.GoalpostCrossingYMeters!.Value, horizontal);

        KickOutcomeSnapshot doink = Resolver.Resolve(KickFixture.Context(
            intent with { AimOffsetRadians = aimAtPost }, 117 - distance, seed: 42));
        Assert.Equal(KickResultKind.MissedWideLeft, doink.ResultKind);
        Assert.True(doink.LandingSpotMeters.X < EndLine - 1);
        Assert.InRange(doink.GoalpostCrossingYMeters!.Value, uprightY - BallRadius, uprightY + BallRadius);
        Assert.True(center.LandingSpotMeters.X > EndLine);
    }

    [Fact]
    public void FieldGoalCalibrationFallsWithDistanceAndRespondsToAttributes()
    {
        const int attempts = 2000;
        int[] distances = [30, 45, 55, 68];
        long start = Stopwatch.GetTimestamp();
        double[] reference = distances.Select(distance => FieldGoalRate(Resolver, distance, attempts)).ToArray();
        double elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var stronger = new SpecialTeamsResolver(KickFixture.Rules,
            _ => KickerAttributes.Reference with { LegStrength = 0.98f });
        var inaccurate = new SpecialTeamsResolver(KickFixture.Rules,
            _ => KickerAttributes.Reference with { Accuracy = 0.40f });
        double strongAt68 = FieldGoalRate(stronger, 68, attempts);
        double inaccurateAt45 = FieldGoalRate(inaccurate, 45, attempts);
        output.WriteLine(FormattableString.Invariant(
            $"Reference 30/45/55/68 yd: {reference[0]:P2}, {reference[1]:P2}, {reference[2]:P2}, {reference[3]:P2}; stronger at 68 yd: {strongAt68:P2}; lower accuracy at 45 yd: {inaccurateAt45:P2}."));
        output.WriteLine(FormattableString.Invariant(
            $"{attempts * distances.Length} reference kicks in {elapsed:F1} ms ({1000 * elapsed / (attempts * distances.Length):F1} us/kick)."));

        Assert.InRange(reference[0], 0.93, 0.98);
        Assert.InRange(reference[1], 0.77, 0.83);
        Assert.InRange(reference[2], 0.62, 0.73);
        Assert.InRange(reference[3], 0, 0.08);
        Assert.True(strongAt68 > reference[3] + 0.35);
        Assert.True(inaccurateAt45 < reference[1] - 0.15);
    }

    [Theory]
    [InlineData(1f, 0f, 0.7853982f, KickResultKind.Touchback35, 35)]
    [InlineData(0.94f, 0f, 0.52f, KickResultKind.Touchback35, 35)]
    [InlineData(0.895f, 0f, 0.52f, KickResultKind.Touchback20, 20)]
    [InlineData(0.50f, 0f, 0.7853982f, KickResultKind.ShortOfLandingZone, 40)]
    [InlineData(1f, 0.6f, 0.7853982f, KickResultKind.OutOfBounds, 40)]
    [InlineData(0.88f, 0f, 0.7853982f, KickResultKind.Returned, 0)]
    public void DynamicKickoffRulesFollowTheFirstLandingAndSubsequentPath(
        float power, float aim, float elevation, KickResultKind expected, int spot)
    {
        KickOutcomeSnapshot result = Resolver.Resolve(KickFixture.Context(
            new KickIntent(KickKind.Kickoff, power, aim, elevation), seed: 42));

        output.WriteLine(result.ToString());
        Assert.Equal(expected, result.ResultKind);
        if (spot != 0)
        {
            Assert.Equal(spot, ScrimmageSpots.OwnYards(result.FinalSpotXMeters, -1), 3);
        }

        if (expected is KickResultKind.Touchback20 or KickResultKind.Returned)
        {
            Assert.InRange(ScrimmageSpots.OwnYards(result.LandingSpotMeters.X, -1), 0, 20);
        }

        if (expected == KickResultKind.Returned)
        {
            Assert.True(result.ReturnYards > 0);
        }
    }

    [Fact]
    public void PuntCanBeCaughtAtTheEndOfAHighFlight()
    {
        KickOutcomeSnapshot punt = Resolver.Resolve(KickFixture.Context(
            new KickIntent(KickKind.Punt, 0.95f, 0, 0.96f, FairCatchSignaled: true), ownYards: 35, seed: 42));
        Assert.Equal(KickResultKind.FairCatch, punt.ResultKind);
        Assert.InRange(punt.HangTimeSeconds, 3.8f, 5.4f);
        Assert.True(punt.MaxHeightMeters > 15);
        Assert.Equal(0, punt.ReturnYards);
        Assert.Equal(punt.LandingSpotMeters.X, punt.FinalSpotXMeters);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void PuntCanFindTheCoffinCornerOrCarryIntoTheEndZone(int direction)
    {
        var punt = new KickIntent(KickKind.Punt, 0.95f, 0, 1.02f);
        var deep = Resolver.Resolve(KickFixture.Context(punt, 65, seed: 42) with { KickingAttackSign = direction });
        Assert.Equal(KickResultKind.Touchback20, deep.ResultKind);
        Assert.Equal(20, ScrimmageSpots.OwnYards(deep.FinalSpotXMeters, -direction), 3);

        var angled = Resolver.Resolve(KickFixture.Context(punt with { AimOffsetRadians = 0.52f }, 50, seed: 42)
            with
        { KickingAttackSign = direction });
        Assert.Equal(KickResultKind.OutOfBounds, angled.ResultKind);
        Assert.Equal(ScrimmageSpots.Sideline, MathF.Abs(angled.LandingSpotMeters.Y), 3);
        Assert.Equal(angled.LandingSpotMeters.X, angled.FinalSpotXMeters);
        Assert.InRange(ScrimmageSpots.OwnYards(angled.FinalSpotXMeters, -direction), 0, 25);
    }

    [Fact]
    public void AShortOnsideKickCannotBeRecoveredByTheKickingTeam()
    {
        for (ulong seed = 0; seed < 48; seed++)
        {
            KickOutcomeSnapshot result = Resolver.Resolve(KickFixture.Context(
                new KickIntent(KickKind.OnsideKick, 0.22f, 0, 0.14f), seed: seed));
            Assert.Equal(KickResultKind.OnsideRecoveredReceiving, result.ResultKind);
            Assert.InRange(result.FinalSpotXMeters - ScrimmageSpots.WorldX(KickFixture.Rules.KickoffSpotYards, 1),
                0, OnsideContest.LegalTravelMeters - 0.01f);
        }

        var contest = new OnsideContest(4, 8, 7, 0);
        var near = new Vector3(OnsideContest.LegalTravelMeters - 0.001f, 0, BallRadius);
        Assert.Equal(KickResultKind.None, contest.TryRecover(near, 2, crossedRestrainingLine: false));
        Assert.Equal(KickResultKind.OnsideRecoveredKicking,
            contest.TryRecover(near with { X = OnsideContest.LegalTravelMeters }, 2, crossedRestrainingLine: true));
    }

    [Fact]
    public void LowTrajectoryIntersectsTheInteriorRushBehindTheLine()
    {
        int blocks = 0;
        for (ulong seed = 0; seed < 128; seed++)
        {
            KickOutcomeSnapshot low = Resolver.Resolve(KickFixture.Context(
                new KickIntent(KickKind.FieldGoal, 1, 0, 0.22f), seed: seed));
            KickOutcomeSnapshot high = Resolver.Resolve(KickFixture.Context(
                new KickIntent(KickKind.FieldGoal, 1, 0, 0.7f), seed: seed));
            if (low.ResultKind == KickResultKind.Blocked)
            {
                blocks++;
                Assert.True(low.FinalSpotXMeters < ScrimmageSpots.WorldX(67, 1));
                Assert.InRange(low.HangTimeSeconds, 0.05f, 0.6f);
                Assert.NotEqual(KickResultKind.Blocked, high.ResultKind);
            }
        }

        Assert.InRange(blocks, 8, 55);
    }

    [Fact]
    public void CleanerTechniqueReducesBlocksOnLowPlaceKicks()
    {
        var clean = new SpecialTeamsResolver(KickFixture.Rules, _ => KickerAttributes.Reference with { Technique = 1 });
        var slow = new SpecialTeamsResolver(KickFixture.Rules, _ => KickerAttributes.Reference with { Technique = 0.2f });
        var intent = new KickIntent(KickKind.FieldGoal, 1, 0, 0.38f);
        int cleanBlocks = 0;
        int slowBlocks = 0;
        for (ulong seed = 1; seed <= 400; seed++)
        {
            var context = KickFixture.Context(intent, seed: seed);
            cleanBlocks += clean.Resolve(context).ResultKind == KickResultKind.Blocked ? 1 : 0;
            slowBlocks += slow.Resolve(context).ResultKind == KickResultKind.Blocked ? 1 : 0;
        }

        Assert.True(slowBlocks > cleanBlocks, $"Blocks for slow and clean technique were {slowBlocks} and {cleanBlocks}.");
    }

    private static double FieldGoalRate(SpecialTeamsResolver resolver, int yards, int attempts)
    {
        var intent = new KickIntent(KickKind.FieldGoal, 1, 0, 0.70f);
        int good = 0;
        for (ulong seed = 1; seed <= (ulong)attempts; seed++)
        {
            if (resolver.Resolve(KickFixture.Context(intent, ownYards: 117 - yards, seed: seed)).ResultKind == KickResultKind.Good)
            {
                good++;
            }
        }

        return (double)good / attempts;
    }
}

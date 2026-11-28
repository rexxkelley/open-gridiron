// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Kicking;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Kicking;

public sealed class KickPreviewTests(ITestOutputHelper output)
{
    private static readonly SpecialTeamsResolver Resolver = new(KickFixture.Rules);
    private static readonly KickIntent PlaceKick = new(KickKind.FieldGoal, 0.98f, 0, 0.56f);

    [Fact]
    public void PreviewIsDeterministicAndFinite()
    {
        KickResolutionContext context = KickFixture.Context(PlaceKick, ownYards: 72, seed: 42);
        KickPreviewSnapshot first = Resolver.Preview(context);
        KickPreviewSnapshot second = Resolver.Preview(context);

        Assert.Equal(first, second);
        Assert.True(first.IsFinite(), first.ToString());
        Assert.True(first.LaunchSpeedMetersPerSecond > 0);
        Assert.True(first.HangTimeSeconds > 0);
        Assert.True(first.CarryMeters > 0);
        Assert.NotNull(first.EndLineCrossingYMeters);
        Assert.NotNull(first.EndLineCrossingZMeters);
    }

    [Theory]
    [InlineData(0.78f, 0.94f)]
    [InlineData(0.90f, 1.0f)]
    public void MorePowerCarriesFurther(float lowPower, float highPower)
    {
        KickPreviewSnapshot low = Resolver.Preview(KickFixture.Context(
            PlaceKick with { Power = lowPower, Kind = KickKind.Punt, ElevationRadians = 0.9f }, ownYards: 60));
        KickPreviewSnapshot high = Resolver.Preview(KickFixture.Context(
            PlaceKick with { Power = highPower, Kind = KickKind.Punt, ElevationRadians = 0.9f }, ownYards: 60));

        Assert.True(high.CarryMeters > low.CarryMeters,
            $"Power {lowPower} carry {low.CarryMeters:F2} m should be shorter than {high.CarryMeters:F2} m.");
    }

    [Fact]
    public void AimMovesTheEndLineCrossingWithoutChangingTheLaunch()
    {
        KickPreviewSnapshot left = Resolver.Preview(KickFixture.Context(PlaceKick with { AimOffsetRadians = 0.10f },
            ownYards: 72));
        KickPreviewSnapshot right = Resolver.Preview(KickFixture.Context(PlaceKick with { AimOffsetRadians = -0.10f },
            ownYards: 72));

        Assert.NotNull(left.EndLineCrossingYMeters);
        Assert.NotNull(right.EndLineCrossingYMeters);
        Assert.True(left.EndLineCrossingYMeters > 0.5f, left.ToString());
        Assert.True(right.EndLineCrossingYMeters < -0.5f, right.ToString());
        Assert.Equal(left.LaunchSpeedMetersPerSecond, right.LaunchSpeedMetersPerSecond);
        Assert.Equal(left.HangTimeSeconds, right.HangTimeSeconds);
        Assert.True(left.EndLineCrossingZMeters > KickFixture.Rules.CrossbarHeightMeters);
        Assert.True(right.EndLineCrossingZMeters > KickFixture.Rules.CrossbarHeightMeters);
    }

    [Fact]
    public void PreviewMirrorsLandingWithTheAttackDirection()
    {
        KickResolutionContext forward = KickFixture.Context(PlaceKick with { AimOffsetRadians = 0.08f }, ownYards: 72);
        KickResolutionContext reverse = forward with { KickingAttackSign = -1 };
        KickPreviewSnapshot a = Resolver.Preview(forward);
        KickPreviewSnapshot b = Resolver.Preview(reverse);

        Assert.True(a.LandingSpotMeters.X > 0, a.ToString());
        Assert.True(b.LandingSpotMeters.X < 0, b.ToString());
        Assert.Equal(a.LandingSpotMeters.Y, -b.LandingSpotMeters.Y, 3);
        Assert.Equal(a.CarryMeters, b.CarryMeters, 3);
        Assert.Equal(a.EndLineCrossingYMeters, -b.EndLineCrossingYMeters);
    }

    [Fact]
    public void PreviewDoesNotShiftTheCommittedResolverOutcome()
    {
        KickResolutionContext context = KickFixture.Context(PlaceKick, ownYards: 72, seed: 42);
        KickOutcomeSnapshot before = Resolver.Resolve(context);
        _ = Resolver.Preview(context);
        KickOutcomeSnapshot after = Resolver.Resolve(context);

        Assert.Equal(before, after);
    }

    [Theory]
    [InlineData(KickKind.Kickoff)]
    [InlineData(KickKind.OnsideKick)]
    [InlineData(KickKind.Punt)]
    [InlineData(KickKind.FieldGoal)]
    [InlineData(KickKind.ExtraPoint)]
    public void PreviewCoversEverySupportedKickKind(KickKind kind)
    {
        KickIntent intent = kind switch
        {
            KickKind.Kickoff => new KickIntent(kind, 0.94f, 0, 0.72f),
            KickKind.OnsideKick => new KickIntent(kind, 0.4f, 0, 0.14f),
            KickKind.Punt => new KickIntent(kind, 0.9f, 0, 0.95f),
            _ => new KickIntent(kind, 0.9f, 0, 0.56f)
        };
        KickPreviewSnapshot preview = Resolver.Preview(KickFixture.Context(intent, ownYards: 67));

        Assert.True(preview.IsFinite(), preview.ToString());
        Assert.True(preview.HangTimeSeconds > 0);
        Assert.True(preview.CarryMeters > 0);
    }

    [Fact]
    public void SeededAuthorityKicksProduceCommittedMakesAndMisses()
    {
        KickResolutionContext make = KickFixture.Context(PlaceKick, ownYards: 72, seed: 42);
        KickResolutionContext miss = KickFixture.Context(PlaceKick, ownYards: 72, seed: 2);
        KickOutcomeSnapshot made = Resolver.Resolve(make);
        KickOutcomeSnapshot missed = Resolver.Resolve(miss);

        output.WriteLine($"make seed 42: {made}");
        output.WriteLine($"miss seed 2: {missed}");
        Assert.Equal(KickResultKind.Good, made.ResultKind);
        Assert.Equal(KickResultKind.MissedWideRight, missed.ResultKind);
        Assert.NotNull(made.GoalpostCrossingYMeters);
        Assert.NotNull(missed.GoalpostCrossingYMeters);
    }
}

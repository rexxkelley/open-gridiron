// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.Rules;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

/// <summary>P2-Hash: authoritative lateral ball spots on the professional hash marks.</summary>
public sealed class HashSpotTests
{
    // Professional inbound lines: 70'9" from each sideline, 18'6" apart (D-022).
    private const float Hash = 2.8194f;

    [Fact]
    public void ReferenceHashIsTheInboundEdgeOfThePaintedMark()
    {
        Assert.Equal(Hash, FieldLayout.Reference.BallSpotHashYMeters, 4);
        Assert.Equal(FieldLayout.Reference.HashMarkCenterYMeters!.Value - FieldLayout.HashMarkLengthMeters / 2,
            FieldLayout.Reference.BallSpotHashYMeters, 4);
        Assert.Equal(Hash, FieldLayout.Reference.HashSpotYMeters("left"), 4);
        Assert.Equal(-Hash, FieldLayout.Reference.HashSpotYMeters("left", -1), 4);
        Assert.Equal(-Hash, FieldLayout.Reference.HashSpotYMeters("right"), 4);
        Assert.Equal(0f, FieldLayout.Reference.HashSpotYMeters("middle"));
        Assert.Throws<ArgumentException>(() => FieldLayout.Reference.HashSpotYMeters("numbers"));
        Assert.Equal(Hash, ScrimmageSpots.LateralSpot(20f, ScrimmageSpots.Hash), 4);
        Assert.Equal(-Hash, ScrimmageSpots.LateralSpot(-24.384f, ScrimmageSpots.Hash), 4);
        Assert.Equal(1.5f, ScrimmageSpots.LateralSpot(1.5f, ScrimmageSpots.Hash));
    }

    [Fact]
    public void CenterSpotKeepsLegacyJsonAndDigestWhileAHashSpotRoundTrips()
    {
        var json = new JsonSerializerOptions
        {
            IncludeFields = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectRequiredConstructorParameters = true
        };
        var center = new PlayOptions(RulesFixture.Offense, RulesFixture.Defense, LineOfScrimmageXMeters: 10,
            AttackSign: -1, FullField: true);
        Assert.DoesNotContain("ballSpotYMeters", JsonSerializer.Serialize(center, json), StringComparison.Ordinal);
        Assert.DoesNotContain("ball-spot", PlayDrill.ContentDigest(center), StringComparison.Ordinal);

        PlayOptions hash = center with { BallSpotYMeters = -Hash };
        Assert.NotEqual(PlayDrill.ContentDigest(center), PlayDrill.ContentDigest(hash));
        PlayOptions restored = Assert.IsType<PlayOptions>(
            JsonSerializer.Deserialize<PlayOptions>(JsonSerializer.Serialize(hash, json), json));
        Assert.Equal(-Hash, restored.BallSpotYMeters);
        Assert.Equal(PlayDrill.ContentDigest(hash), PlayDrill.ContentDigest(restored));

        // A ball spot alone implies the full-field scrimmage frame.
        Assert.True(new PlayOptions(RulesFixture.Offense, RulesFixture.Defense) { BallSpotYMeters = Hash }.UsesFullField);
        Assert.Throws<ArgumentException>(() => (center with { BallSpotYMeters = Hash + 0.1f }).Validate());
        Assert.Throws<ArgumentException>(() => (center with { BallSpotYMeters = float.NaN }).Validate());
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, -1)]
    [InlineData(-1, 1)]
    [InlineData(-1, -1)]
    public void FormationLinesUpOnTheHashAndReplaysExactly(int side, int direction)
    {
        float los = ScrimmageSpots.WorldX(35, direction);
        float ballY = FieldLayout.Reference.HashSpotYMeters(side > 0 ? "left" : "right", direction);
        Assert.Equal(side * direction * Hash, ballY, 4);
        var centered = new PlayOptions(RulesFixture.Offense, RulesFixture.Defense,
            LineOfScrimmageXMeters: los, AttackSign: direction, FullField: true);
        PlayOptions options = centered with { BallSpotYMeters = ballY };
        using MatchRunner middle = PlayDrill.Create(centered);
        using MatchRunner first = PlayDrill.Create(options);
        using MatchRunner second = PlayDrill.Create(options);

        // The world frame translates the whole formation laterally to the ball; play-frame preview points agree.
        var frame = ScrimmageFrame.For(options);
        for (int i = 0; i < RulesFixture.Offense.Slots.Count; i++)
        {
            Vector3 world = first.Snapshot.Players[i].PositionMeters;
            Vector3 centerWorld = middle.Snapshot.Players[i].PositionMeters;
            Assert.Equal(centerWorld.X, world.X, 4);
            Assert.Equal(MathF.Min(MathF.Abs(centerWorld.Y + ballY), 24.383f) * MathF.Sign(centerWorld.Y + ballY),
                world.Y, 3);
            Vector3 local = frame.ToPlay(world);
            Assert.True(Vector3.Distance(world, frame.ToWorld(local)) < 1e-4f);
        }

        Assert.Equal(ballY, first.Snapshot.Players[0].PositionMeters.Y, 4);
        Assert.True(MathF.Abs(first.Snapshot.Players.Max(static p => p.PositionMeters.Y)) <= 24.384f);
        Assert.True(MathF.Abs(first.Snapshot.Players.Min(static p => p.PositionMeters.Y)) <= 24.384f);

        StepResult result;
        do
        {
            result = first.AdvanceOneTick();
            Assert.Equal(result.Events, second.AdvanceOneTick().Events);
        }
        while (result.Snapshot.Tick.Value < 1500 && result.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Live);

        Assert.Equal(ContactRepState.Ended, result.Snapshot.Contact?.Diagnostics?.RepState);
        Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
        Assert.NotEqual(middle.ComputeStateHash(), first.ComputeStateHash());
    }

    [Fact]
    public void ExhibitionSpotsEachSnapFromTheDeadBallAndReplaysExactly()
    {
        var config = new ExhibitionConfig("ironworks-forge", "cascadia-timber", ControlMode.Ai, ControlMode.Ai,
            RulesetCatalog.Pro2025, Seed: 20260202, QuarterLengthSeconds: 120, OvertimeEnabled: false);
        string first = RunGame(config, out int hashSnaps, out int checkedRulings);
        string second = RunGame(config, out _, out _);
        Assert.Equal(first, second);
        Assert.True(hashSnaps > 0, "No snap came from off the center of the field.");
        Assert.True(checkedRulings > 5, "Too few scrimmage rulings were checked.");
    }

    private static string RunGame(ExhibitionConfig config, out int hashSnaps, out int checkedRulings)
    {
        using ExhibitionSessionBundle bundle = ExhibitionFactory.Create(config);
        ExhibitionMatch match = bundle.Match;
        hashSnaps = 0;
        checkedRulings = 0;
        long seenPlay = -1;
        for (int tick = 0; tick < 120_000 && match.Snapshot.Phase != ExhibitionPhase.Final; tick++)
        {
            ExhibitionCommit commit = match.AdvanceOneTick();
            ExhibitionSnapshot before = commit.Before;
            ExhibitionSnapshot after = commit.After;
            Assert.InRange(after.BallSpotYMeters, -Hash - 0.0001f, Hash + 0.0001f);
            if (after.DownDistance.IsKickoff || after.DownDistance.IsTryAttempt)
            {
                Assert.Equal(0f, after.BallSpotYMeters);
            }

            if (after.Phase == ExhibitionPhase.PreSnap && after.KickLive is null &&
                after.ActivePlaySnapshot is { } play && play.MatchId.Value != seenPlay)
            {
                // The prepared authority snaps from the published spot (every authored QB aligns over the ball).
                seenPlay = play.MatchId.Value;
                Assert.Equal(after.BallSpotYMeters, play.Players[0].PositionMeters.Y, 3);
                hashSnaps += after.BallSpotYMeters != 0 ? 1 : 0;
            }

            if (commit.Play is { } committed && !committed.StartingSituation.IsKickoff &&
                !committed.StartingSituation.IsTryAttempt && !after.DownDistance.IsKickoff &&
                !after.DownDistance.IsTryAttempt && committed.Ruling.Penalties.IsDefaultOrEmpty)
            {
                PlayRuling ruling = committed.Ruling;
                float expected = ruling.OutcomeKind switch
                {
                    PlayOutcomeKind.Touchback => 0f,
                    PlayOutcomeKind.IncompletePass => before.BallSpotYMeters,
                    _ => Math.Clamp(ruling.SpotMeters.Y, -Hash, Hash)
                };
                // A quarter change can follow in the same commit and mirror the spot with the field.
                Assert.Equal(MathF.Abs(expected), MathF.Abs(after.BallSpotYMeters), 3);
                checkedRulings++;
            }
        }

        Assert.Equal(ExhibitionPhase.Final, match.Snapshot.Phase);
        return match.Snapshot.StateHash;
    }
}

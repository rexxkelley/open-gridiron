// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Kicking;

/// <summary>
/// Fixed-seed onside kick scenarios: hands-team alignment, the ten-yard restraining line, legal
/// recovery by either team, illegal early touching, the low bounce and boundary outcomes (#44).
/// </summary>
public sealed class OnsideRecoveryTests(ITestOutputHelper output)
{
    private static readonly TeamCatalog Teams = TeamCatalog.LoadDefaultTeams();
    private static readonly TeamDefinition Home = Teams.Get("ironworks-forge");
    private static readonly TeamDefinition Away = Teams.Get("harbor-sentinels");
    private static readonly RulesetDefinition Rules = RulesetCatalog.Pro2025;
    private static readonly float Yard = ScrimmageSpots.Yard;
    private static readonly float RestrainingLine = OnsideContest.LegalTravelMeters;

    [Fact]
    public void DeclaredOnsideAlignsTheHandsTeamsLegally()
    {
        using var play = new LiveKickPlay(OnsideStart(seed: 44, power: 0.96f, aim: 0.11f));
        KickLiveSnapshot snapshot = play.Snapshot;
        snapshot.Validate();
        Assert.Equal(22, snapshot.Players.Players.Count);
        Assert.Equal(KickKind.OnsideKick, snapshot.Kind);

        float tee = Tee(1);
        PlayerSnapshot[] kicking = [.. snapshot.Players.Players.Where(player => player.TeamId == new TeamId(1))];
        PlayerSnapshot[] receiving = [.. snapshot.Players.Players.Where(player => player.TeamId == new TeamId(2))];
        Assert.Equal(11, kicking.Length);
        Assert.Equal(11, receiving.Length);

        // The kicker and ten hands players all line up behind the ball.
        Assert.All(kicking, player => Assert.True(
            player.PositionMeters.X - tee <= 0.05f,
            $"Kicking player {player.PlayerId.Value} started in front of the ball at {player.PositionMeters.X:F2}."));
        Assert.Contains(kicking, player => MathF.Abs(player.PositionMeters.X - (tee - 1.6f)) < 0.05f);

        // The receiving hands unit is ten to thirteen yards downfield, with one deep returner.
        float[] depths = [.. receiving.Select(player => (player.PositionMeters.X - tee) * 1 / Yard)];
        Assert.Equal(10, depths.Count(depth => depth is >= 10.4f and <= 13.1f));
        Assert.Contains(depths, depth => depth >= 26.9f);
        Assert.DoesNotContain(depths, depth => depth is > 0.1f and < 10.3f);

        // The six hands players are overloaded on the aimed side, with at least four on each side.
        PlayerSnapshot[] frontLine = [.. kicking
            .Where(player => player.PositionMeters.X > tee - 1.5f && player.PositionMeters.X < tee - 0.5f)
            .OrderBy(player => player.PositionMeters.Y)];
        Assert.Equal(10, frontLine.Length);
        Assert.True(frontLine.Count(player => player.PositionMeters.Y > 0) >
            frontLine.Count(player => player.PositionMeters.Y < 0),
            "The hands unit did not overload the aimed side.");
        Assert.True(frontLine.Count(player => player.PositionMeters.Y > 0) >= 4);
        Assert.True(frontLine.Count(player => player.PositionMeters.Y < 0) >= 4);
    }

    [Fact]
    public void LegalReceivingRecoveryEndsTheKickAtTheSpot()
    {
        (ulong seed, KickOutcomeSnapshot outcome) = FindOutcome(
            result => result == KickResultKind.OnsideRecoveredReceiving, power: 0.9f, aim: 0.11f);
        using var play = new LiveKickPlay(OnsideStart(seed, power: 0.9f, aim: 0.11f));
        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot actual = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);

        output.WriteLine(FormattableString.Invariant(
            $"receiving seed={seed} result={actual.ResultKind} landing={actual.LandingSpotMeters} final={actual.FinalSpotXMeters:F2} firstTouch={play.OnsideFirstTouchTick} travel={play.OnsideFirstTouchTravelMeters:F2}m bounces={play.OnsideBounceCount}"));
        Assert.Equal(KickResultKind.OnsideRecoveredReceiving, actual.ResultKind);
        Assert.False(play.OnsideIllegalTouching);
        Assert.True(play.OnsideFirstTouchTick > 0);
        Assert.Equal(actual, outcome);
        Assert.True(play.Complete);
        Assert.Equal(KickLivePhase.Dead, play.Snapshot.Phase);
        Assert.NotNull(play.Snapshot.Ball.Carrier);
        PlayerSnapshot carrier = play.Snapshot.Players.Players.Single(
            player => player.EntityId == play.Snapshot.Ball.Carrier);
        Assert.Equal(new TeamId(2), carrier.TeamId);

        // A dead kick is immutable: replaying the advance cannot award possession a second time.
        KickLiveSnapshot dead = play.Snapshot;
        for (int tick = 0; tick < 60; tick++)
        {
            play.Advance();
        }

        Assert.Same(dead, play.Snapshot);
        Assert.Equal(actual, play.Outcome);
    }

    [Fact]
    public void LegalKickingRecoveryKeepsPossession()
    {
        (ulong seed, KickOutcomeSnapshot outcome) = FindOutcome(
            result => result == KickResultKind.OnsideRecoveredKicking, power: 0.9f, aim: 0.11f);
        using var play = new LiveKickPlay(OnsideStart(seed, power: 0.9f, aim: 0.11f));
        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot actual = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);

        output.WriteLine(FormattableString.Invariant(
            $"kicking seed={seed} result={actual.ResultKind} landing={actual.LandingSpotMeters} final={actual.FinalSpotXMeters:F2} firstTouch={play.OnsideFirstTouchTick} travel={play.OnsideFirstTouchTravelMeters:F2}m bounces={play.OnsideBounceCount}"));
        Assert.Equal(KickResultKind.OnsideRecoveredKicking, actual.ResultKind);
        Assert.True(play.OnsideCrossedRestrainingLine || play.OnsideMuffedByReceiving,
            "The kicking team recovered before the ball was legal.");
        Assert.True(play.OnsideFirstTouchByKickingTeam || play.OnsideMuffedByReceiving,
            "A legal kicking recovery followed neither a kicking touch nor a receiving muff.");
        Assert.False(play.OnsideIllegalTouching);
        Assert.True(play.KickingTeamRecovered);
        Assert.Equal(actual, outcome);
        Assert.True(play.Complete);
        Assert.Equal(actual.FinalSpotXMeters,
            Assert.IsType<KickOutcomeSnapshot>(play.Outcome).FinalSpotXMeters);
        Assert.NotNull(play.Snapshot.Ball.Carrier);
        PlayerSnapshot carrier = play.Snapshot.Players.Players.Single(
            player => player.EntityId == play.Snapshot.Ball.Carrier);
        Assert.Equal(new TeamId(1), carrier.TeamId);

        // Possession is assigned exactly once even after the play is dead.
        KickLiveSnapshot dead = play.Snapshot;
        for (int tick = 0; tick < 60; tick++)
        {
            play.Advance();
        }

        Assert.Same(dead, play.Snapshot);
        Assert.Single(play.Snapshot.Players.Players,
            player => player.EntityId == play.Snapshot.Ball.Carrier);
    }

    [Fact]
    public void IllegalEarlyTouchingAwardsTheReceivingTeamTheTouchSpot()
    {
        using var play = new LiveKickPlay(OnsideStart(seed: 2, power: 0.35f, aim: 0));
        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);

        output.WriteLine(FormattableString.Invariant(
            $"early seed=2 result={outcome.ResultKind} final={outcome.FinalSpotXMeters:F2} travel={play.OnsideFirstTouchTravelMeters:F2}m bounces={play.OnsideBounceCount}"));
        Assert.True(play.OnsideIllegalTouching);
        Assert.True(play.OnsideFirstTouchByKickingTeam);
        Assert.False(play.OnsideCrossedRestrainingLine);
        Assert.InRange(play.OnsideFirstTouchTravelMeters, 0, RestrainingLine - 0.001f);
        Assert.Equal(KickResultKind.OnsideRecoveredReceiving, outcome.ResultKind);
        Assert.Null(play.Snapshot.Ball.Carrier);
        float touchSpot = outcome.FinalSpotXMeters;
        Assert.Equal(touchSpot, Tee(1) + play.OnsideFirstTouchTravelMeters, 0.01f);

        // The same seed always adjudicates the same illegal touch and spot.
        using var replay = new LiveKickPlay(OnsideStart(seed: 2, power: 0.35f, aim: 0));
        AdvanceUntilComplete(replay, 900);
        Assert.Equal(outcome, replay.Outcome);
        Assert.Equal(play.OnsideIllegalTouching, replay.OnsideIllegalTouching);
        Assert.Equal(play.OnsideFirstTouchTravelMeters, replay.OnsideFirstTouchTravelMeters, 6);
    }

    [Fact]
    public void AngledLowKickCanLeaveTheField()
    {
        (ulong seed, KickOutcomeSnapshot _) = FindOutcome(
            result => result == KickResultKind.OutOfBounds, power: 0.9f, aim: 1.35f, elevation: 0.30f);
        using var play = new LiveKickPlay(OnsideStart(seed, power: 0.9f, aim: 1.35f, elevation: 0.30f));
        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);

        output.WriteLine(FormattableString.Invariant(
            $"out seed={seed} result={outcome.ResultKind} landing={outcome.LandingSpotMeters} final={outcome.FinalSpotXMeters:F2} bounces={play.OnsideBounceCount}"));
        Assert.Equal(KickResultKind.OutOfBounds, outcome.ResultKind);
        Assert.Equal(ScrimmageSpots.Sideline, MathF.Abs(outcome.LandingSpotMeters.Y), 2);
        Assert.Equal(outcome.LandingSpotMeters.X, outcome.FinalSpotXMeters, 3);
        Assert.InRange(MathF.Abs(outcome.LandingSpotMeters.X), 0,
            (float)FieldDimensions.Reference.EndLineXMeters);
    }

    [Fact]
    public void WeakOnsideThatNeverReachesTheHandsGoesToTheReceivingTeamAtRest()
    {
        using var play = new LiveKickPlay(OnsideStart(seed: 1, power: 0.08f, aim: 0));
        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);

        output.WriteLine(FormattableString.Invariant(
            $"weak result={outcome.ResultKind} final={outcome.FinalSpotXMeters:F2} firstTouch={play.OnsideFirstTouchTick}"));
        Assert.Equal(KickResultKind.OnsideRecoveredReceiving, outcome.ResultKind);
        Assert.False(play.OnsideIllegalTouching);
        Assert.Equal(-1, play.OnsideFirstTouchTick);
        Assert.Null(play.Snapshot.Ball.Carrier);
        Assert.InRange(outcome.FinalSpotXMeters - Tee(1), 0, 10 * Yard);
    }

    [Fact]
    public void OnsideMirrorsBothAttackDirections()
    {
        using var positive = new LiveKickPlay(OnsideStart(seed: 25, power: 0.9f, aim: 0.11f, attackSign: 1));
        using var negative = new LiveKickPlay(OnsideStart(seed: 25, power: 0.9f, aim: 0.11f, attackSign: -1));
        AdvanceUntilComplete(positive, 900);
        AdvanceUntilComplete(negative, 900);
        KickOutcomeSnapshot first = Assert.IsType<KickOutcomeSnapshot>(positive.Outcome);
        KickOutcomeSnapshot second = Assert.IsType<KickOutcomeSnapshot>(negative.Outcome);

        output.WriteLine($"mirror + {first.ResultKind} final={first.FinalSpotXMeters:F2} | " +
            $"- {second.ResultKind} final={second.FinalSpotXMeters:F2}");
        Assert.Equal(first.ResultKind, second.ResultKind);
        Assert.Equal(positive.OnsideIllegalTouching, negative.OnsideIllegalTouching);
        Assert.Equal(positive.OnsideFirstTouchTravelMeters, negative.OnsideFirstTouchTravelMeters, 3);
        Assert.Equal(-first.FinalSpotXMeters, second.FinalSpotXMeters, 3);
        Assert.Equal(-first.LandingSpotMeters.X, second.LandingSpotMeters.X, 3);
        Assert.Equal(-first.LandingSpotMeters.Y, second.LandingSpotMeters.Y, 3);
        Assert.Equal(first.ReturnYards, second.ReturnYards, 3);
        Assert.Equal(first.LaunchSpeedMetersPerSecond, second.LaunchSpeedMetersPerSecond, 3);
        Assert.Equal(first.HangTimeSeconds, second.HangTimeSeconds, 3);
        Assert.Equal(positive.Snapshot.ElapsedTicks, negative.Snapshot.ElapsedTicks);
    }

    [Fact]
    public void FixedSeedSweepResolvesOnePossessionAndBothLegalRecoveries()
    {
        var counts = new Dictionary<KickResultKind, int>();
        int kickingRecoveries = 0;
        int receivingRecoveries = 0;
        int illegalTouches = 0;
        int bounces = 0;
        for (ulong seed = 1; seed <= 48; seed++)
        {
            using var first = new LiveKickPlay(OnsideStart(seed, power: 0.9f, aim: 0.11f));
            using var second = new LiveKickPlay(OnsideStart(seed, power: 0.9f, aim: 0.11f));
            AdvanceUntilComplete(first, 900);
            AdvanceUntilComplete(second, 900);
            KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(first.Outcome);

            Assert.Equal(outcome, second.Outcome);
            Assert.Equal(first.OnsideIllegalTouching, second.OnsideIllegalTouching);
            Assert.Equal(first.OnsideFirstTouchTravelMeters, second.OnsideFirstTouchTravelMeters, 6);
            Assert.True(first.Complete);
            first.Snapshot.Validate();
            Assert.Contains(outcome.ResultKind, new[]
            {
                KickResultKind.OnsideRecoveredKicking, KickResultKind.OnsideRecoveredReceiving,
                KickResultKind.OutOfBounds
            });
            Assert.True(float.IsFinite(outcome.FinalSpotXMeters));
            Assert.InRange(outcome.FinalSpotXMeters, -(float)FieldDimensions.Reference.EndLineXMeters,
                (float)FieldDimensions.Reference.EndLineXMeters);
            Assert.InRange(outcome.HangTimeSeconds, 0, 30);
            Assert.InRange(outcome.MaxHeightMeters, 0, 200);
            Assert.InRange(outcome.ReturnYards, -120, 120);
            if (outcome.ResultKind == KickResultKind.OnsideRecoveredKicking)
            {
                Assert.True(first.OnsideCrossedRestrainingLine || first.OnsideMuffedByReceiving);
                Assert.False(first.OnsideIllegalTouching);
                kickingRecoveries++;
            }
            else if (outcome.ResultKind == KickResultKind.OnsideRecoveredReceiving)
            {
                receivingRecoveries++;
            }

            illegalTouches += first.OnsideIllegalTouching ? 1 : 0;
            bounces += first.OnsideBounceCount;
            counts[outcome.ResultKind] = counts.GetValueOrDefault(outcome.ResultKind) + 1;
        }

        output.WriteLine(string.Join(", ", counts.OrderBy(pair => pair.Key)
            .Select(pair => $"{pair.Key}={pair.Value}")));
        output.WriteLine($"kicking={kickingRecoveries} receiving={receivingRecoveries} " +
            $"illegal={illegalTouches} bounces={bounces}");
        Assert.True(kickingRecoveries > 0, "The sweep did not produce a legal kicking-team recovery.");
        Assert.True(receivingRecoveries > 0, "The sweep did not produce a legal receiving-team recovery.");
        Assert.True(bounces > 0, "The onside kick never bounced.");
        Assert.Equal(48, counts.Values.Sum());
    }

    [Fact]
    public void LowBounceRisesAfterFirstGroundContact()
    {
        using var play = new LiveKickPlay(OnsideStart(seed: 1, power: 0.9f, aim: 0.11f));
        float minimumHeight = float.PositiveInfinity;
        float minimumAfterContact = float.PositiveInfinity;
        float rebound = 0;
        bool sawContact = false;
        for (int tick = 0; tick < 900 && !play.Complete; tick++)
        {
            play.Advance();
            float height = play.Snapshot.Ball.PositionMeters.Z;
            minimumHeight = MathF.Min(minimumHeight, height);
            if (sawContact)
            {
                minimumAfterContact = MathF.Min(minimumAfterContact, height);
                rebound = MathF.Max(rebound, height - minimumAfterContact);
            }

            if (!sawContact && play.OnsideBounceCount > 0)
            {
                sawContact = true;
            }
        }

        output.WriteLine(FormattableString.Invariant(
            $"bounce seed=1 contacts={play.OnsideBounceCount} minZ={minimumHeight:F3} rebound={rebound:F3}"));
        Assert.True(play.OnsideBounceCount >= 2, "The onside kick did not produce a low bounce.");
        Assert.True(rebound > 0.03f, $"The ball never rose after ground contact (rebound {rebound:F3} m).");
        Assert.True(rebound < 2f, $"The onside bounce was not low (rebound {rebound:F3} m).");
        Assert.True(minimumHeight >= FootballProperties.Reference.RadiusMeters - 0.01f);
    }

    private static (ulong Seed, KickOutcomeSnapshot Outcome) FindOutcome(
        Func<KickResultKind, bool> predicate, float power, float aim, float elevation = 0.16f)
    {
        for (ulong seed = 1; seed <= 128; seed++)
        {
            using var play = new LiveKickPlay(OnsideStart(seed, power, aim, elevation));
            AdvanceUntilComplete(play, 900);
            KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
            if (predicate(outcome.ResultKind))
            {
                return (seed, outcome);
            }
        }

        throw new InvalidOperationException("No onside seed produced the requested outcome.");
    }

    private static float Tee(int attackSign) => ScrimmageSpots.WorldX(Rules.KickoffSpotYards, attackSign);

    private static KickLiveStart OnsideStart(ulong seed, float power, float aim, float elevation = 0.16f,
        int attackSign = 1, TeamSide kickingTeam = TeamSide.Home, TeamDefinition? kicking = null,
        TeamDefinition? receiving = null)
    {
        float tee = ScrimmageSpots.WorldX(Rules.KickoffSpotYards, attackSign);
        return new KickLiveStart(new MatchId(1), KickKind.OnsideKick, kickingTeam, kicking ?? Home,
            receiving ?? Away, attackSign, tee, tee,
            new KickIntent(KickKind.OnsideKick, power, aim, elevation), Rules, seed, 1000);
    }

    private static void AdvanceUntilComplete(LiveKickPlay play, int maximumTicks)
    {
        for (int tick = 0; tick < maximumTicks && !play.Complete; tick++)
        {
            play.Advance();
        }
    }
}

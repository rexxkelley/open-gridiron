// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Kicking;

public sealed class LiveKickPlayTests(ITestOutputHelper output)
{
    private static readonly TeamCatalog Teams = TeamCatalog.LoadDefaultTeams();
    private static readonly TeamDefinition Home = Teams.Get("ironworks-forge");
    private static readonly TeamDefinition Away = Teams.Get("harbor-sentinels");
    private static readonly RulesetDefinition Rules = RulesetCatalog.Pro2025;

    [Fact]
    public void ReplaysIdenticallyForSixHundredTicks()
    {
        KickLiveStart start = KickoffStart(seed: 42, aim: 0);
        using var first = new LiveKickPlay(start);
        using var second = new LiveKickPlay(start);
        for (int tick = 0; tick < 600; tick++)
        {
            first.Advance();
            second.Advance();
            first.Snapshot.Validate();
            second.Snapshot.Validate();
            Assert.Equal(Hash(first.Snapshot), Hash(second.Snapshot));
        }

        Assert.Equal(first.Outcome, second.Outcome);
        output.WriteLine(FormattableString.Invariant(
            $"deterministic phase={first.Snapshot.Phase} ticks={first.Snapshot.ElapsedTicks} outcome={first.Outcome}"));
    }

    [Fact]
    public void KickoffLeftMiddleRightReturnsChooseDifferentLanes()
    {
        float[] aims = [-0.1f, 0, 0.1f];
        ulong[] seeds = [11, 42, 73];
        var lanes = new List<float>();
        var outcomes = new List<KickOutcomeSnapshot>();
        for (int index = 0; index < aims.Length; index++)
        {
            using var play = new LiveKickPlay(KickoffStart(seeds[index], aims[index], power: 0.82f));
            int returnTick = AdvanceUntil(play, KickLivePhase.Return, 600);
            Assert.True(returnTick >= 0, $"Kick {index} never reached the return phase: phase={play.Snapshot.Phase} " +
                $"ticks={play.Snapshot.ElapsedTicks} outcome={play.Outcome} ball={play.Snapshot.Ball}");
            Assert.NotNull(play.Snapshot.Ball.Carrier);
            lanes.Add(play.Snapshot.Players.Players.Single(
                player => player.EntityId == play.Snapshot.Ball.Carrier).PositionMeters.Y);
            AdvanceUntilComplete(play, 900);
            KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
            outcomes.Add(outcome);
            output.WriteLine(FormattableString.Invariant(
                $"aim={aims[index]} lane={lanes[index]:F2} result={outcome.ResultKind} return={outcome.ReturnYards:F2} final={outcome.FinalSpotXMeters:F2}"));
        }

        Assert.True(MathF.Abs(lanes[0] - lanes[1]) > 1 || MathF.Abs(lanes[1] - lanes[2]) > 1 ||
            MathF.Abs(lanes[0] - lanes[2]) > 1, "The three returns did not choose distinct lanes.");
        Assert.Contains(outcomes, outcome => outcome.ResultKind == KickResultKind.Returned);
        Assert.Contains(outcomes, outcome => outcome.ResultKind == KickResultKind.Returned &&
            outcome.FinalSpotXMeters < ScrimmageSpots.Goal);
        Assert.Contains(outcomes, outcome => outcome.ResultKind == KickResultKind.Returned && outcome.ReturnYards > 0);
        Assert.All(outcomes, outcome => Assert.True(
            outcome.FinalSpotXMeters >= -RulesetDefinition.EndLineXMeters &&
            outcome.FinalSpotXMeters <= RulesetDefinition.EndLineXMeters));
    }

    [Fact]
    public void CoverageAndReturnUnitsLeaveTheirInitialRowsAfterTheKick()
    {
        using var play = new LiveKickPlay(KickoffStart(seed: 42, aim: 0));
        Dictionary<int, Vector3> initial = play.Snapshot.Players.Players.ToDictionary(
            player => player.EntityId.Value, player => player.PositionMeters);
        for (int tick = 0; tick < 240; tick++)
        {
            play.Advance();
        }

        float kickingTotal = 0;
        float receivingTotal = 0;
        int kicking = 0;
        int receiving = 0;
        foreach (PlayerSnapshot player in play.Snapshot.Players.Players)
        {
            float distance = Vector3.Distance(initial[player.EntityId.Value], player.PositionMeters);
            Assert.True(distance > 5, $"Player {player.PlayerId.Value} moved only {distance:F2} m by tick 240.");
            if (player.TeamId.Value == 1)
            {
                kickingTotal += distance;
                kicking++;
            }
            else
            {
                receivingTotal += distance;
                receiving++;
            }
        }

        Assert.True(kickingTotal / kicking > 5, $"Kicking unit average movement was {kickingTotal / kicking:F2} m.");
        Assert.True(receivingTotal / receiving > 5,
            $"Return unit average movement was {receivingTotal / receiving:F2} m.");
        output.WriteLine(FormattableString.Invariant(
            $"kick unit {kickingTotal / kicking:F2} m, return unit {receivingTotal / receiving:F2} m by tick 240."));
    }

    [Fact]
    public void PuntSnapsFliesIsFieldedAndEnds()
    {
        using var play = new LiveKickPlay(PuntStart(seed: 42, power: 0.75f, aim: 0));
        var phases = new List<KickLivePhase>();
        for (int tick = 0; tick < 900 && !play.Complete; tick++)
        {
            play.Advance();
            if (phases.Count == 0 || phases[^1] != play.Snapshot.Phase)
            {
                phases.Add(play.Snapshot.Phase);
            }
        }

        Assert.Contains(KickLivePhase.Setup, phases);
        Assert.Contains(KickLivePhase.Flight, phases);
        Assert.Contains(KickLivePhase.Return, phases);
        Assert.True(play.Complete);
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
        Assert.Equal(KickKind.Punt, outcome.Kind);
        Assert.True(outcome.HangTimeSeconds > 1);
        Assert.True(outcome.MaxHeightMeters > 5);
        Assert.InRange(outcome.LaunchSpeedMetersPerSecond, 1, 50);
        Assert.Contains(outcome.ResultKind, new[]
        {
            KickResultKind.Returned, KickResultKind.FairCatch, KickResultKind.Downed,
            KickResultKind.OutOfBounds, KickResultKind.Touchback20
        });
        output.WriteLine(FormattableString.Invariant(
            $"punt phases={string.Join(',', phases)} ticks={play.Snapshot.ElapsedTicks} outcome={outcome}"));
    }

    [Fact]
    public void FastPuntRushCanBlockTheKick()
    {
        TeamDefinition fastReceiving = TuneTeam(Away, fast: true);
        TeamDefinition slowKicking = TuneTeam(Home, fast: false);
        using var play = new LiveKickPlay(PuntStart(
            seed: 42, power: 0.75f, aim: 0, fairCatch: false, kicking: slowKicking, receiving: fastReceiving));
        for (int tick = 0; tick < 900 && !play.Complete; tick++)
        {
            play.Advance();
        }

        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
        output.WriteLine(FormattableString.Invariant(
            $"block attempt ticks={play.Snapshot.ElapsedTicks} outcome={outcome.ResultKind} final={outcome.FinalSpotXMeters:F2}"));
        Assert.Equal(KickResultKind.Blocked, outcome.ResultKind);
        Assert.Equal(0, outcome.MaxHeightMeters);
        Assert.True(outcome.HangTimeSeconds < 1.3f);
    }

    [Fact]
    public void FairCatchStopsThePuntAtTheCatch()
    {
        using var play = new LiveKickPlay(PuntStart(seed: 42, power: 0.75f, aim: 0, fairCatch: true));
        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
        output.WriteLine(FormattableString.Invariant(
            $"fair catch result={outcome.ResultKind} landing={outcome.LandingSpotMeters} return={outcome.ReturnYards:F2}"));
        Assert.Equal(KickResultKind.FairCatch, outcome.ResultKind);
        Assert.Equal(0, outcome.ReturnYards);
        Assert.Equal(outcome.LandingSpotMeters.X, outcome.FinalSpotXMeters, 3);
    }

    [Fact]
    public void AngledPuntCanLeaveTheField()
    {
        using var play = new LiveKickPlay(PuntStart(seed: 42, power: 0.95f, aim: 0.52f));
        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
        output.WriteLine($"punt out outcome={outcome}");
        Assert.Equal(KickResultKind.OutOfBounds, outcome.ResultKind);
        Assert.Equal(ScrimmageSpots.Sideline, MathF.Abs(outcome.LandingSpotMeters.Y), 3);
        Assert.Equal(outcome.LandingSpotMeters.X, outcome.FinalSpotXMeters, 3);
    }

    [Fact]
    public void OnsideKickProducesAnOnsideOutcome()
    {
        using var play = new LiveKickPlay(OnsideStart(seed: 42, power: 0.35f));
        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
        output.WriteLine(FormattableString.Invariant(
            $"onside result={outcome.ResultKind} final={outcome.FinalSpotXMeters:F2}"));
        Assert.Contains(outcome.ResultKind, new[]
        {
            KickResultKind.OnsideRecoveredKicking, KickResultKind.OnsideRecoveredReceiving,
            KickResultKind.OutOfBounds
        });
    }

    [Fact]
    public void SeedSweepAlwaysProducesAValidKickoffOutcome()
    {
        var counts = new Dictionary<KickResultKind, int>();
        for (ulong seed = 1; seed <= 64; seed++)
        {
            using var play = new LiveKickPlay(KickoffStart(seed, aim: 0));
            AdvanceUntilComplete(play, 900);
            KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
            Assert.True(play.Complete);
            Assert.Contains(outcome.ResultKind, new[]
            {
                KickResultKind.Returned, KickResultKind.Downed, KickResultKind.Touchback20,
                KickResultKind.Touchback35, KickResultKind.OutOfBounds, KickResultKind.ShortOfLandingZone
            });
            Assert.True(float.IsFinite(outcome.FinalSpotXMeters));
            Assert.InRange(outcome.FinalSpotXMeters, -(float)FieldDimensions.Reference.EndLineXMeters,
                (float)FieldDimensions.Reference.EndLineXMeters);
            Assert.InRange(outcome.HangTimeSeconds, 0, 30);
            Assert.InRange(outcome.MaxHeightMeters, 0, 200);
            Assert.InRange(outcome.ReturnYards, -120, 120);
            counts[outcome.ResultKind] = counts.GetValueOrDefault(outcome.ResultKind) + 1;
        }

        output.WriteLine(string.Join(", ", counts.OrderBy(pair => pair.Key)
            .Select(pair => $"{pair.Key}={pair.Value}")));
        Assert.True(counts.GetValueOrDefault(KickResultKind.Returned) >= 1,
            "The sweep should exercise at least one live return.");
    }

    [Fact]
    public void FastReturnerCanScoreATouchdown()
    {
        TeamDefinition fastReceiving = TuneTeam(Away, fast: true);
        TeamDefinition slowKicking = TuneTeam(Home, fast: false);
        using var play = new LiveKickPlay(KickoffStart(
            seed: 42, aim: 0, power: 0.82f, kicking: slowKicking, receiving: fastReceiving));
        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
        output.WriteLine(FormattableString.Invariant(
            $"touchdown attempt result={outcome.ResultKind} final={outcome.FinalSpotXMeters:F2} return={outcome.ReturnYards:F2}"));
        Assert.Equal(KickResultKind.Returned, outcome.ResultKind);
        Assert.True(outcome.FinalSpotXMeters <= -ScrimmageSpots.Goal + 0.001f,
            "The fast returner did not reach the opponent goal line.");
        Assert.True(outcome.ReturnYards > 80);
    }

    [Fact]
    public void KickOffsetsMirrorBothAttackDirections()
    {
        using var positive = new LiveKickPlay(KickoffStart(seed: 42, aim: 0.02f, attackSign: 1));
        using var negative = new LiveKickPlay(KickoffStart(
            seed: 42, aim: 0.02f, attackSign: -1, kickingTeam: TeamSide.Away));
        AdvanceUntilComplete(positive, 900);
        AdvanceUntilComplete(negative, 900);
        KickOutcomeSnapshot first = Assert.IsType<KickOutcomeSnapshot>(positive.Outcome);
        KickOutcomeSnapshot second = Assert.IsType<KickOutcomeSnapshot>(negative.Outcome);
        output.WriteLine($"mirror + result={first} | - result={second}");
        Assert.Equal(first.ResultKind, second.ResultKind);
        Assert.Equal(-first.FinalSpotXMeters, second.FinalSpotXMeters, 3);
        Assert.Equal(-first.LandingSpotMeters.X, second.LandingSpotMeters.X, 3);
        Assert.Equal(-first.LandingSpotMeters.Y, second.LandingSpotMeters.Y, 3);
        Assert.Equal(first.ReturnYards, second.ReturnYards, 3);
        Assert.Equal(first.HangTimeSeconds, second.HangTimeSeconds, 3);
    }

    [Fact]
    public void ShortKickoffEndsAtTheShortSpot()
    {
        using var play = new LiveKickPlay(KickoffStart(seed: 42, aim: 0, power: 0.5f));
        AdvanceUntilComplete(play, 900);
        KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
        output.WriteLine($"short outcome={outcome}");
        Assert.Equal(KickResultKind.ShortOfLandingZone, outcome.ResultKind);
        Assert.Equal(ScrimmageSpots.WorldX(Rules.ShortKickoffSpotYards, -1), outcome.FinalSpotXMeters, 3);
    }

    [Fact]
    public void DeepKickIsATouchbackAndAngledKickLeavesTheField()
    {
        using var touchbackPlay = new LiveKickPlay(
            KickoffStart(seed: 42, aim: 0, power: 1f, elevation: MathF.PI / 4));
        AdvanceUntilComplete(touchbackPlay, 900);
        KickOutcomeSnapshot touchback = Assert.IsType<KickOutcomeSnapshot>(touchbackPlay.Outcome);
        output.WriteLine($"touchback outcome={touchback}");
        Assert.Equal(KickResultKind.Touchback35, touchback.ResultKind);
        Assert.Equal(ScrimmageSpots.WorldX(Rules.FlyTouchbackYards, -1), touchback.FinalSpotXMeters, 3);

        using var outPlay = new LiveKickPlay(KickoffStart(seed: 42, aim: 0.6f, power: 1f, elevation: MathF.PI / 4));
        AdvanceUntilComplete(outPlay, 900);
        KickOutcomeSnapshot outOfBounds = Assert.IsType<KickOutcomeSnapshot>(outPlay.Outcome);
        output.WriteLine($"out outcome={outOfBounds}");
        Assert.Equal(KickResultKind.OutOfBounds, outOfBounds.ResultKind);
        Assert.Equal(ScrimmageSpots.Sideline, MathF.Abs(outOfBounds.LandingSpotMeters.Y), 3);
        Assert.Equal(ScrimmageSpots.WorldX(Rules.ShortKickoffSpotYards, -1), outOfBounds.FinalSpotXMeters, 3);
    }

    [Fact]
    public void ControlledReturnerRespondsToMoveIntent()
    {
        KickLiveStart start = KickoffStart(seed: 42, aim: 0);
        using var controlled = new LiveKickPlay(start);
        using var baseline = new LiveKickPlay(start);
        int returnTick = AdvanceUntil(controlled, KickLivePhase.Return, 600);
        Assert.True(returnTick >= 0);
        AdvanceUntil(baseline, KickLivePhase.Return, 600);
        Assert.Equal(controlled.Snapshot.ElapsedTicks, baseline.Snapshot.ElapsedTicks);
        Assert.NotNull(controlled.Snapshot.ControlledPlayer);
        EntityId controlledId = controlled.Snapshot.ControlledPlayer.Value;
        PlayerSnapshot controlledActor = controlled.Snapshot.Players.Players.Single(
            player => player.EntityId == controlledId);
        float startX = controlledActor.PositionMeters.X;
        float baselineStartX = baseline.Snapshot.Players.Players.Single(
            player => player.EntityId == controlledId).PositionMeters.X;
        Assert.Equal(startX, baselineStartX);

        for (int tick = 0; tick < 60; tick++)
        {
            controlled.Submit(controlledActor.PlayerId, new MoveIntent(-1, 0, Sprint: true), default);
            controlled.Advance();
            baseline.Advance();
        }

        float movedX = controlled.Snapshot.Players.Players.Single(
            player => player.EntityId == controlledId).PositionMeters.X - startX;
        float baselineX = baseline.Snapshot.Players.Players.Single(
            player => player.EntityId == controlledId).PositionMeters.X - baselineStartX;
        output.WriteLine(FormattableString.Invariant($"controlled dx={movedX:F2}, ai dx={baselineX:F2}"));
        Assert.True(movedX > baselineX + 1.5,
            "The controlled returner did not respond to the backward move intent.");
    }

    [Fact]
    public void OverlappingRosterIdsAreRemappedToAValidSnapshot()
    {
        using var play = new LiveKickPlay(KickoffStart(seed: 42, aim: 0, power: 0.82f, receiving: Home));
        play.Snapshot.Validate();
        Assert.Equal(22, play.Snapshot.Players.Players.Select(player => player.PlayerId).Distinct().Count());
        for (int tick = 0; tick < 180; tick++)
        {
            play.Advance();
            play.Snapshot.Validate();
        }
    }

    [Fact]
    public void SnapshotValidationRejectsMalformedBallAndControlState()
    {
        using var play = new LiveKickPlay(KickoffStart(seed: 42, aim: 0));
        KickLiveSnapshot valid = play.Snapshot;
        valid.Validate();
        PlayerSnapshot player = valid.Players.Players[0];
        var unknown = new EntityId(999);
        var validBall = new KickBallSnapshot(player.PositionMeters, Vector3.Zero, false, player.EntityId);

        Assert.Throws<ArgumentException>(() => new KickLiveSnapshot(
            valid.Players, validBall with { Carrier = unknown }, KickLivePhase.Return, 1).Validate());
        Assert.Throws<ArgumentException>(() => new KickLiveSnapshot(
            valid.Players, validBall, KickLivePhase.Return, 1, unknown).Validate());
        Assert.Throws<ArgumentException>(() => new KickLiveSnapshot(
            valid.Players, new KickBallSnapshot(player.PositionMeters, Vector3.Zero, true, player.EntityId),
            KickLivePhase.Flight, 1).Validate());
        Assert.Throws<ArgumentException>(() => new KickLiveSnapshot(
            valid.Players, validBall, KickLivePhase.Dead, 1).Validate());
        Assert.Throws<ArgumentException>(() => new KickLiveSnapshot(
            valid.Players, new KickBallSnapshot(new Vector3(float.NaN, 0, 0), Vector3.Zero, false),
            KickLivePhase.Setup, 0).Validate());
    }

    [Fact]
    public void EveryPublishedSnapshotPassesValidation()
    {
        using var play = new LiveKickPlay(KickoffStart(seed: 42, aim: 0));
        for (int tick = 0; tick < 900 && !play.Complete; tick++)
        {
            play.Snapshot.Validate();
            Assert.Equal(22, play.Snapshot.Players.Players.Count);
            Assert.Equal(22, play.Snapshot.Players.Players.Select(player => player.EntityId).Distinct().Count());
            Assert.Equal(22, play.Snapshot.Players.Players.Select(player => player.PlayerId).Distinct().Count());
            play.Advance();
        }

        play.Snapshot.Validate();
    }

    private static KickLiveStart KickoffStart(ulong seed, float aim, float power = 0.88f,
        float elevation = 0.7853982f, TeamDefinition? kicking = null, TeamDefinition? receiving = null,
        int attackSign = 1, TeamSide kickingTeam = TeamSide.Home)
    {
        float tee = ScrimmageSpots.WorldX(Rules.KickoffSpotYards, attackSign);
        return new KickLiveStart(new MatchId(1), KickKind.Kickoff, kickingTeam,
            kicking ?? Home, receiving ?? Away, attackSign, tee, tee,
            new KickIntent(KickKind.Kickoff, power, aim, elevation), Rules, seed, 1000);
    }

    private static KickLiveStart PuntStart(ulong seed, float power, float aim, bool fairCatch = false,
        TeamDefinition? kicking = null, TeamDefinition? receiving = null)
    {
        float line = ScrimmageSpots.WorldX(35, 1);
        float spot = line - 14 * (float)FootballUnits.MetersPerYard;
        return new KickLiveStart(new MatchId(1), KickKind.Punt, TeamSide.Home,
            kicking ?? Home, receiving ?? Away, 1, spot, line,
            new KickIntent(KickKind.Punt, power, aim, 0.94f, fairCatch), Rules, seed, 1000);
    }

    private static KickLiveStart OnsideStart(ulong seed, float power)
    {
        float tee = ScrimmageSpots.WorldX(Rules.KickoffSpotYards, 1);
        return new KickLiveStart(new MatchId(1), KickKind.OnsideKick, TeamSide.Home,
            Home, Away, 1, tee, tee,
            new KickIntent(KickKind.OnsideKick, power, 0, 0.15f), Rules, seed, 1000);
    }

    private static TeamDefinition TuneTeam(TeamDefinition team, bool fast)
    {
        ImmutableArray<RosterPlayerDefinition> roster = [.. team.Roster.Select(player => player with
        {
            Physical = fast
                ? new PlayerPhysicalProperties(88, 24f, 26f, 60f, 60f, 8f)
                : new PlayerPhysicalProperties(108, 3f, 3.5f, 2f, 2f, 2f),
            Contact = player.Contact with { BlockTechnique = 0.05f, Strength = 0.1f, ShedTechnique = 0.95f }
        })];
        return team with { Roster = roster };
    }

    private static int AdvanceUntil(LiveKickPlay play, KickLivePhase phase, int maximumTicks)
    {
        for (int tick = 0; tick < maximumTicks; tick++)
        {
            if (play.Snapshot.Phase == phase)
            {
                return tick;
            }

            play.Advance();
        }

        return play.Snapshot.Phase == phase ? maximumTicks : -1;
    }

    private static void AdvanceUntilComplete(LiveKickPlay play, int maximumTicks)
    {
        for (int tick = 0; tick < maximumTicks && !play.Complete; tick++)
        {
            play.Advance();
        }
    }

    private static ulong Hash(KickLiveSnapshot snapshot)
    {
        ulong hash = 1469598103934665603;
        foreach (PlayerSnapshot player in snapshot.Players.Players)
        {
            hash = Mix(hash, player.EntityId.Value);
            hash = Mix(hash, BitConverter.SingleToInt32Bits(player.PositionMeters.X));
            hash = Mix(hash, BitConverter.SingleToInt32Bits(player.PositionMeters.Y));
            hash = Mix(hash, BitConverter.SingleToInt32Bits(player.PositionMeters.Z));
            hash = Mix(hash, BitConverter.SingleToInt32Bits(player.VelocityMetersPerSecond.X));
            hash = Mix(hash, BitConverter.SingleToInt32Bits(player.VelocityMetersPerSecond.Y));
        }

        hash = Mix(hash, BitConverter.SingleToInt32Bits(snapshot.Ball.PositionMeters.X));
        hash = Mix(hash, BitConverter.SingleToInt32Bits(snapshot.Ball.PositionMeters.Y));
        hash = Mix(hash, BitConverter.SingleToInt32Bits(snapshot.Ball.PositionMeters.Z));
        hash = Mix(hash, (int)snapshot.Phase);
        hash = Mix(hash, snapshot.ElapsedTicks);
        hash = Mix(hash, snapshot.Ball.Carrier?.Value ?? 0);
        return hash;
    }

    private static ulong Mix(ulong hash, int value)
    {
        hash ^= (uint)value;
        return hash * 1099511628211;
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json;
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
    private static readonly JsonSerializerOptions TapeJson = new() { PropertyNameCaseInsensitive = true };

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
        float[] aims = [-0.16f, 0, 0.12f];
        var fielded = new List<float>();
        var finish = new List<float>();
        var outcomes = new List<KickOutcomeSnapshot>();
        float largestCut = 0;
        for (int index = 0; index < aims.Length; index++)
        {
            using var play = new LiveKickPlay(KickoffStart(42, aims[index], power: 0.82f));
            int returnTick = AdvanceUntil(play, KickLivePhase.Return, 600);
            Assert.True(returnTick >= 0, $"Kick {index} never reached the return phase: phase={play.Snapshot.Phase} " +
                $"ticks={play.Snapshot.ElapsedTicks} outcome={play.Outcome} ball={play.Snapshot.Ball}");
            Assert.NotNull(play.Snapshot.Ball.Carrier);
            fielded.Add(play.Snapshot.Players.Players.Single(
                player => player.EntityId == play.Snapshot.Ball.Carrier).PositionMeters.Y);
            var blockTicks = new Dictionary<(PlayerId, PlayerId), int>();
            float narrowestCoverage = float.PositiveInfinity;
            while (!play.Complete)
            {
                play.Advance();
                largestCut = MathF.Max(largestCut, MathF.Abs(play.Snapshot.Ball.PositionMeters.Y - fielded[index]));
                var players = play.Snapshot.Players.Players;
                var coverage = players.Where(player => player.TeamId == new TeamId(1) &&
                    player.PositionMeters.X > 0).ToArray();
                if (coverage.Length >= 9)
                {
                    narrowestCoverage = MathF.Min(narrowestCoverage, coverage.Max(p => p.PositionMeters.Y) -
                        coverage.Min(p => p.PositionMeters.Y));
                }

                var blocks = play.Snapshot.Players.Contact?.Engagements ?? [];
                Assert.Equal(blocks.Count, blocks.Select(block => block.Defender).Distinct().Count());
                foreach (EngagementSnapshot block in blocks)
                {
                    var pair = (block.Blocker, block.Defender);
                    blockTicks[pair] = blockTicks.GetValueOrDefault(pair) + 1;
                }
            }

            finish.Add(play.Snapshot.Ball.PositionMeters.Y);
            KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
            outcomes.Add(outcome);
            Assert.True(blockTicks.Count >= 3 && blockTicks.Values.Max() >= 12,
                $"Expected several separate blocks and sustained contact. Saw {blockTicks.Count} pairs.");
            Assert.True(narrowestCoverage > 10 && float.IsFinite(narrowestCoverage),
                $"Coverage collapsed laterally to {narrowestCoverage:F2} m.");
            Assert.Equal(TackleOutcome.Completed, play.Snapshot.Players.Contact?.Diagnostics?.LastTackleOutcome);
            output.WriteLine(FormattableString.Invariant(
                $"aim={aims[index]:F2} fieldedY={fielded[index]:F2} finishY={finish[index]:F2} return={outcome.ReturnYards:F2}yd blocks={blockTicks.Count} held={blockTicks.Values.Max()}ticks minWidth={narrowestCoverage:F2}m hash={Hash(play.Snapshot):x16}"));
        }

        Assert.True(fielded[0] + 3 < fielded[1] && fielded[1] + 3 < fielded[2]);
        Assert.True(finish.Max() - finish.Min() > 6 && largestCut > 1.1f,
            $"Expected distinct final lanes and at least one cut. Largest cut {largestCut:F2} m.");
        Assert.Contains(outcomes, outcome => outcome.ResultKind == KickResultKind.Returned);
        Assert.Contains(outcomes, outcome => outcome.ResultKind == KickResultKind.Returned &&
            outcome.FinalSpotXMeters < ScrimmageSpots.Goal);
        Assert.Contains(outcomes, outcome => outcome.ResultKind == KickResultKind.Returned && outcome.ReturnYards > 0);
        Assert.All(outcomes, outcome => Assert.True(
            outcome.FinalSpotXMeters >= -RulesetDefinition.EndLineXMeters &&
            outcome.FinalSpotXMeters <= RulesetDefinition.EndLineXMeters));
    }

    [Fact]
    public void CommittedKickTapeReplaysToExpectedFinalHash()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Kicking", "Fixtures", "live-kick-v1.json");
        var tape = JsonSerializer.Deserialize<KickTape>(File.ReadAllText(path), TapeJson);
        Assert.NotNull(tape);
        Assert.Equal(1, tape.Version);
        Assert.Equal(Rules.Id, tape.Ruleset);
        Assert.Equal(Home.Id, tape.KickingTeam);
        Assert.Equal(Away.Id, tape.ReceivingTeam);
        var actual = new List<string>();
        foreach (KickTapeRep rep in tape.Reps)
        {
            KickLiveStart start = rep.Kind == "kickoff" ? KickoffStart(rep.Seed, rep.Aim, rep.Power) :
                PuntStart(rep.Seed, rep.Power, rep.Aim, fairCatch: true);
            using var play = new LiveKickPlay(start);
            AdvanceUntilComplete(play, 900);
            KickOutcomeSnapshot outcome = Assert.IsType<KickOutcomeSnapshot>(play.Outcome);
            string value = FormattableString.Invariant(
                $"{outcome.ResultKind}/{play.Snapshot.ElapsedTicks}/{Hash(play.Snapshot, portable: true):x16}");
            output.WriteLine($"{rep.Kind} {rep.Aim} {value}");
            actual.Add(value);
        }

        Assert.Equal(tape.Reps.Select(rep => rep.Expected), actual);
    }

    private sealed record KickTape(int Version, string Ruleset, string KickingTeam, string ReceivingTeam, KickTapeRep[] Reps);
    private sealed record KickTapeRep(string Kind, ulong Seed, float Aim, float Power, string Expected);

    [Fact]
    public void DynamicKickoffSetupUnitsHoldUntilFirstTouchEvenUnderInput()
    {
        using var play = new LiveKickPlay(KickoffStart(seed: 42, aim: 0));
        Dictionary<int, Vector3> initial = play.Snapshot.Players.Players.ToDictionary(
            player => player.EntityId.Value, player => player.PositionMeters);
        PlayerSnapshot[] coverage = play.Snapshot.Players.Players.Where(player =>
            player.TeamId == new TeamId(1) && player.PositionMeters.X > 0).ToArray();
        PlayerSnapshot[] blockers = play.Snapshot.Players.Players.Where(player =>
            player.TeamId == new TeamId(2) && player.PositionMeters.X < 28).ToArray();
        Assert.Equal(10, coverage.Length);
        Assert.All(coverage, player => Assert.InRange(ScrimmageSpots.OwnYards(player.PositionMeters.X, -1), 40, 40.5f));
        Assert.Equal(10, blockers.Length);
        Assert.Equal(7, blockers.Count(player => ScrimmageSpots.OwnYards(player.PositionMeters.X, -1) > 34.5f));
        Assert.All(blockers, player => Assert.InRange(ScrimmageSpots.OwnYards(player.PositionMeters.X, -1), 30, 35));
        int firstTouch = AdvanceUntil(play, KickLivePhase.Flight, 60);
        Assert.InRange(firstTouch, 1, 60);
        while (play.Snapshot.Ball.InFlight)
        {
            PlayerId selected = coverage[0].PlayerId;
            play.Submit(selected, new MoveIntent(1, 1, Sprint: true), default);
            play.Advance();
            foreach (PlayerSnapshot player in play.Snapshot.Players.Players.Where(player =>
                         coverage.Any(a => a.PlayerId == player.PlayerId) ||
                         blockers.Any(a => a.PlayerId == player.PlayerId)))
            {
                Assert.Equal(initial[player.EntityId.Value], player.PositionMeters);
            }
        }

        Assert.False(play.Complete);
        for (int tick = 0; tick < 75 && !play.Complete; tick++)
        {
            play.Advance();
        }

        Assert.All(play.Snapshot.Players.Players, player =>
            Assert.True(Vector3.Distance(initial[player.EntityId.Value], player.PositionMeters) > 0.5f,
                $"Player {player.PlayerId.Value} failed to release."));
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

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void PunterFacesDownfieldThroughTheStrike(int attackSign)
    {
        KickLiveStart original = PuntStart(seed: 42, power: 0.75f, aim: 0);
        using var play = new LiveKickPlay(original with
        {
            KickingAttackSign = attackSign,
            KickSpotX = original.KickSpotX * attackSign,
            LineOfScrimmageX = original.LineOfScrimmageX * attackSign
        });
        PlayerId punter = play.Snapshot.Players.Players.Where(player => player.TeamId == new TeamId(1))
            .Single(player => player.PositionMeters.X == original.KickSpotX * attackSign &&
                player.PositionMeters.Y == 0f).PlayerId;
        int strike = LiveKickPlay.ScheduledStrikeTick(KickKind.Punt);
        for (int tick = 1; tick <= strike + 18; tick++)
        {
            play.Advance();
            if (tick >= strike)
            {
                Assert.Equal(KickLivePhase.Flight, play.Snapshot.Phase);
                PlayerSnapshot pose = play.Snapshot.Players.Players.Single(player => player.PlayerId == punter);
                Assert.True(Math.Cos(pose.HeadingRadians) * attackSign > 0.99,
                    $"Punter turned away from the kick at tick {tick} in direction {attackSign}.");
            }
        }
    }

    [Theory]
    [InlineData(KickKind.Kickoff, 1, 0.08f)]
    [InlineData(KickKind.Kickoff, -1, 0.08f)]
    [InlineData(KickKind.Kickoff, 1, 0.22f)]
    [InlineData(KickKind.Kickoff, -1, -0.22f)]
    [InlineData(KickKind.Punt, 1, 0.10f)]
    [InlineData(KickKind.Punt, -1, 0.10f)]
    [InlineData(KickKind.Punt, 1, -0.25f)]
    [InlineData(KickKind.Punt, -1, 0.25f)]
    public void ReturnerSettlesUnderTheKickFacingTheIncomingBall(KickKind kind, int attackSign, float aim)
    {
        KickLiveStart start;
        if (kind == KickKind.Kickoff)
        {
            start = KickoffStart(seed: 31, aim: aim, power: 0.80f, attackSign: attackSign);
        }
        else
        {
            KickLiveStart punt = PuntStart(seed: 31, power: 0.62f, aim: aim);
            start = punt with
            {
                KickingAttackSign = attackSign,
                KickSpotX = punt.KickSpotX * attackSign,
                LineOfScrimmageX = punt.LineOfScrimmageX * attackSign
            };
        }

        using var play = new LiveKickPlay(start);
        EntityId returner = play.Snapshot.ControlledPlayer!.Value;
        PlayerSnapshot Returner() => play.Snapshot.Players.Players.Single(player => player.EntityId == returner);
        double previousHeading = Returner().HeadingRadians;
        (PlayerSnapshot Pose, KickBallSnapshot Ball)? lastInAir = null;
        int settledTicks = 0;
        for (int tick = 0; tick < 900 && !play.Complete && play.Snapshot.Ball.Carrier is null; tick++)
        {
            play.Advance();
            PlayerSnapshot pose = Returner();
            KickBallSnapshot ball = play.Snapshot.Ball;
            if (ball.InFlight && ball.Carrier is null && play.Snapshot.Phase == KickLivePhase.Flight)
            {
                lastInAir = (pose, ball);
                double turn = Math.Abs(Math.IEEERemainder(pose.HeadingRadians - previousHeading, 2 * Math.PI));
                if (pose.VelocityMetersPerSecond.Length() < 2f)
                {
                    settledTicks++;
                    Assert.True(turn <= 4 * Math.PI / 60 + 1e-6,
                        $"The settling returner snapped {turn * 180 / Math.PI:0.0} degrees in one tick.");
                }
            }

            previousHeading = pose.HeadingRadians;
        }

        Assert.Equal(returner, play.Snapshot.Ball.Carrier);
        Assert.True(settledTicks > 0, "The returner must settle under the kick before the catch.");
        Assert.NotNull(lastInAir);
        (PlayerSnapshot catchPose, KickBallSnapshot catchBall) = lastInAir.Value;
        var facing = new Vector2((float)Math.Cos(catchPose.HeadingRadians), (float)Math.Sin(catchPose.HeadingRadians));
        Vector2 incoming = Vector2.Normalize(-new Vector2(catchBall.VelocityMetersPerSecond.X, catchBall.VelocityMetersPerSecond.Y));
        Assert.True(Vector2.Dot(facing, incoming) > 0.9f,
            $"The returner caught the {kind} facing {Vector2.Dot(facing, incoming):0.00} toward the ball (direction {attackSign}).");
        // Toward the kicking team.
        Assert.True(facing.X * attackSign < -0.7f, $"The returner must face upfield, facing.X={facing.X:0.00}.");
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
            controlled.Submit(controlledActor.PlayerId, new MoveIntent(1, 0, Sprint: true), default);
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
    public void SwitchedCoveragePlayerNeedsATackleIntent()
    {
        KickLiveStart start = KickoffStart(seed: 42, aim: 0, power: 0.82f);
        using var reference = new LiveKickPlay(start);
        AdvanceUntilComplete(reference, 900);
        ContactDiagnostics contact = Assert.IsType<ContactDiagnostics>(reference.Snapshot.Players.Contact?.Diagnostics);
        PlayerId tackler = Assert.IsType<PlayerId>(contact.LastTackler);
        using var manual = new LiveKickPlay(start);
        using var noTackle = new LiveKickPlay(start);
        int finalTick = reference.Snapshot.ElapsedTicks;
        for (int tick = 1; tick < finalTick; tick++)
        {
            manual.Advance();
            noTackle.Advance();
        }

        Assert.Equal(KickLivePhase.Return, manual.Snapshot.Phase);
        PlayerSnapshot pose = manual.Snapshot.Players.Players.Single(player => player.PlayerId == tackler);
        Vector2 direction = Vector2.Normalize(new Vector2(pose.VelocityMetersPerSecond.X, pose.VelocityMetersPerSecond.Y));
        var move = new MoveIntent(direction.X, direction.Y, Sprint: true);
        manual.Submit(tackler, move, ContactIntent.Tackle(1f));
        noTackle.Submit(tackler, move, default);
        manual.Advance();
        noTackle.Advance();

        Assert.Equal(pose.EntityId, manual.Snapshot.ControlledPlayer);
        Assert.Equal(tackler, manual.Snapshot.Players.Contact?.Diagnostics?.LastTackler);
        Assert.Equal(TackleOutcome.Completed, manual.Snapshot.Players.Contact?.Diagnostics?.LastTackleOutcome);
        Assert.NotEqual(tackler, noTackle.Snapshot.Players.Contact?.Diagnostics?.LastTackler);
    }

    [Theory]
    [InlineData(KickKind.Kickoff, 1)]
    [InlineData(KickKind.Punt, 3)]
    public void CoverageCanFinishAChaseFromBehind(KickKind kind, int seed)
    {
        KickLiveStart start = kind == KickKind.Punt ? PuntStart((ulong)seed, 0.75f, 0.08f)
            : KickoffStart((ulong)seed, 0.12f, power: 0.82f);
        using var play = new LiveKickPlay(start);
        Assert.True(AdvanceUntil(play, KickLivePhase.Return, 600) >= 0);

        EntityId? carrier = play.Snapshot.Ball.Carrier;
        PlayerId returner = play.Snapshot.Players.Players.Single(player => player.EntityId == carrier).PlayerId;
        MatchSnapshot before;
        do
        {
            before = play.Snapshot.Players;
            // The returner reverses the initial return direction. Coverage must track the cutback.
            play.Submit(returner, new MoveIntent(1, 0, Sprint: true), default);
            play.Advance();
        } while (!play.Complete);

        Assert.Equal(KickResultKind.Returned, play.Outcome!.ResultKind);
        ContactDiagnostics tackle = Assert.IsType<ContactDiagnostics>(play.Snapshot.Players.Contact?.Diagnostics);
        Assert.Equal(TackleOutcome.Completed, tackle.LastTackleOutcome);
        PlayerSnapshot runner = before.Players.Single(player => player.PlayerId == returner);
        PlayerSnapshot pursuer = before.Players.Single(player => player.PlayerId == tackle.LastTackler);
        Vector3 separation = runner.PositionMeters - pursuer.PositionMeters;
        Assert.True(Vector3.Dot(separation, runner.VelocityMetersPerSecond) > 2f, "Tackler was behind the runner.");
        Assert.True(Vector3.Dot(separation, pursuer.VelocityMetersPerSecond - runner.VelocityMetersPerSecond) > 0f,
            "Tackler was closing the gap.");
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

    private static ulong Hash(KickLiveSnapshot snapshot, bool portable = false)
    {
        ulong hash = 1469598103934665603;
        int Number(float value) => portable ? (int)MathF.Round(value * 100) : BitConverter.SingleToInt32Bits(value);
        ulong Vector(ulong state, Vector3 value) => Mix(Mix(Mix(state, Number(value.X)), Number(value.Y)), Number(value.Z));
        foreach (PlayerSnapshot player in snapshot.Players.Players)
        {
            hash = Mix(hash, player.EntityId.Value);
            hash = Vector(hash, player.PositionMeters);
            hash = Vector(hash, player.VelocityMetersPerSecond);
        }

        foreach (EngagementSnapshot block in snapshot.Players.Contact?.Engagements ?? [])
        {
            hash = Mix(Mix(Mix(hash, block.Blocker.Value), block.Defender.Value), (int)block.Leverage);
        }

        hash = Vector(hash, snapshot.Ball.PositionMeters);
        hash = Vector(hash, snapshot.Ball.VelocityMetersPerSecond);
        hash = Mix(hash, (int)snapshot.Phase);
        hash = Mix(hash, snapshot.ElapsedTicks);
        hash = Mix(hash, snapshot.Ball.Carrier?.Value ?? 0);
        hash = Mix(hash, snapshot.Players.Contact?.Diagnostics?.LastTackler?.Value ?? 0);
        if (snapshot.Outcome is { } final)
        {
            hash = Mix(hash, (int)final.ResultKind);
            hash = Mix(hash, Number(final.FinalSpotXMeters));
            hash = Mix(hash, Number(final.ReturnYards));
        }

        return hash;
    }

    private static ulong Mix(ulong hash, int value)
    {
        hash ^= (uint)value;
        return hash * 1099511628211;
    }
}

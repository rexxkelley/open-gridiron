// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Tests.IntelligencePlaybook;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlay;

/// <summary>The ball changes hands where two players meet, or crosses real air between them.</summary>
public sealed class BallExchangeTests
{
    private static readonly string[] Defenses = ["cover3", "cover1", "base-43-cover2", "nickel-split-field"];

    [Theory]
    [InlineData("shotgun-inside-zone")]
    [InlineData("shotgun-outside-zone")]
    [InlineData("shotgun-jet-sweep")]
    [InlineData("shotgun-rb-draw")]
    [InlineData("pistol-power")]
    [InlineData("singleback-dive")]
    [InlineData("singleback-end-around")]
    [InlineData("i-form-iso")]
    [InlineData("weak-i-counter")]
    [InlineData("goal-line-power")]
    public void AHandoffHappensWithinArmsReach(string id)
    {
        for (ulong seed = 1; seed <= 6; seed++)
        {
            Rep rep = Play(id, seed);
            Assert.True(rep.Exchange > 0, $"{id} seed {seed} never handed off.");
            MatchSnapshot before = rep.Frames[rep.Exchange - 2], after = rep.Frames[rep.Exchange - 1];
            int back = BallExchange.BackSlot(rep.Offense);
            Assert.InRange(Gap(after.Players[0], after.Players[back]), 0.4f, 1.05f);
            Assert.True(Vector3.Distance(before.Passing!.Ball.PositionMeters, after.Passing!.Ball.PositionMeters) < 1.25f,
                "The ball jumped to the back.");
        }
    }

    [Theory]
    [InlineData("strong-i-toss-look")]
    [InlineData("shotgun-speed-option")]
    public void APitchFliesBackwardThroughTheAirAndCountsAsARun(string id)
    {
        int caught = 0;
        for (ulong seed = 1; seed <= 8; seed++)
        {
            foreach (int attack in (int[])[1, -1])
            {
                Rep rep = Play(id, seed, attack);
                int started = rep.Tick(SimulationEventKind.PitchStarted);
                if (started < 0)
                {
                    continue;
                }

                MatchSnapshot[] flight = [.. rep.Frames.Skip(started).TakeWhile(static frame =>
                    frame.Passing!.Ball.Phase is BallPhase.Preparing or BallPhase.InFlight).Where(static frame =>
                    frame.Passing!.Ball.Phase == BallPhase.InFlight)];
                if (flight.Length == 0)
                {
                    continue;
                }

                Assert.All(flight, frame => Assert.True(frame.Passing!.Ball.VelocityMetersPerSecond.X * attack <= 0f, "A forward pitch."));
                Assert.All(flight.Zip(flight.Skip(1)), static pair => Assert.True(Vector3.Distance(
                    pair.First.Passing!.Ball.PositionMeters, pair.Second.Passing!.Ball.PositionMeters) < 0.35f));
                Assert.DoesNotContain(rep.Events, static fact => fact.Kind is SimulationEventKind.PassReleased or SimulationEventKind.CatchCompleted);
                caught += rep.Exchange > 0 ? 1 : 0;
            }
        }

        Assert.True(caught >= 12, $"Only {caught} of 16 pitches were caught.");
    }

    [Fact]
    public void AZoneReadIsGivenAndKeptAndLooksTheSameUntilTheMesh()
    {
        int given = 0, kept = 0;
        var paths = new Dictionary<bool, Vector3>();
        for (ulong seed = 1; seed <= 24; seed++)
        {
            Rep rep = Play("shotgun-zone-read", seed);
            bool give = rep.Exchange > 0;
            given += give ? 1 : 0;
            kept += give || rep.Tick(SimulationEventKind.FumbleForced) is > 0 and < 60 ? 0 : 1;
            paths.TryAdd(give, rep.Frames[33].Players[0].PositionMeters);
        }

        Assert.True(given >= 4 && kept >= 2, $"Given {given}, kept {kept}.");
        Assert.True(Vector3.Distance(paths[true], paths[false]) < 0.12f, "He gives it away before the mesh.");
    }

    [Fact]
    public void ADrawShowsPassFirst()
    {
        Rep rep = Play("shotgun-rb-draw", 3);
        Assert.True(rep.Frames[23].Players[0].PositionMeters.X < rep.Frames[0].Players[0].PositionMeters.X - 0.3f);
        Assert.InRange(rep.Exchange, 40, 78);
    }

    [Fact]
    public void AMuffedExchangeLeavesOneLooseBall()
    {
        int muffed = 0;
        string[] calls = ["shotgun-inside-zone", "goal-line-power", "i-form-iso"];
        for (ulong seed = 1; seed <= 1800 && muffed == 0; seed++)
        {
            Rep rep = Play(calls[seed % 3], seed, stopAt: 58);
            int tick = rep.Tick(SimulationEventKind.FumbleForced);
            if (tick < 0 || rep.Exchange > 0)
            {
                continue;
            }

            muffed++;
            BallSnapshot ball = rep.Frames[tick - 1].Passing!.Ball;
            Assert.Equal(BallPhase.Loose, ball.Phase);
            Assert.Null(ball.Owner);
            Assert.Single(rep.Events, static fact => fact.Kind == SimulationEventKind.FumbleForced);
        }

        Assert.Equal(1, muffed);
    }

    [Theory]
    [InlineData("shotgun-pa-glance", "shotgun-inside-zone")]
    [InlineData("i-form-pa-shot", "i-form-iso")]
    public void AFakeStartsLikeTheRunItCopies(string fake, string run)
    {
        Rep faked = Play(fake, 5), handed = Play(run, 5);
        int back = BallExchange.BackSlot(handed.Offense);
        for (int frame = 0; frame < handed.Exchange - 2; frame++)
        {
            Assert.True(Gap(faked.Frames[frame].Players[0], handed.Frames[frame].Players[0]) < 0.35f, $"Quarterback at {frame}.");
            Assert.True(Gap(faked.Frames[frame].Players[back], handed.Frames[frame].Players[back]) < 0.35f, $"Back at {frame}.");
        }

        Assert.DoesNotContain(faked.Events, static fact => fact.Kind == SimulationEventKind.HandoffCompleted);
    }

    private sealed record Rep(PlayDefinition Offense, List<MatchSnapshot> Frames, List<SimulationEvent> Events)
    {
        public int Exchange => Tick(SimulationEventKind.HandoffCompleted);

        public int Tick(SimulationEventKind kind) => (int)(Events.Find(fact => fact.Kind == kind)?.Tick.Value ?? -1);
    }

    private static float Gap(PlayerSnapshot one, PlayerSnapshot other) => Vector3.Distance(one.PositionMeters, other.PositionMeters);

    private static Rep Play(string id, ulong seed, int attack = 1, int stopAt = 400)
    {
        PlayDefinition offense = PlaybookLoader.LoadFile(Path.Combine(PlaybookTestSupport.PlaysDirectory, id + ".offense.json"));
        PlayDefinition defense = PlaybookLoader.LoadFile(
            Path.Combine(PlaybookTestSupport.PlaysDirectory, Defenses[seed % 4] + ".defense.json"));
        using MatchRunner runner = PlayDrill.Create(new PlayOptions(offense, defense, CoverageShell.Man, seed, true, null, false, -10f * attack,
            attack, true)
        {
            SkilledMovement = true,
            Snap = SnapKind.Clean
        });
        var rep = new Rep(offense, [], []);
        for (int tick = 1; tick <= stopAt; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            rep.Frames.Add(step.Snapshot);
            rep.Events.AddRange(step.Events);
            if (step.Events.Any(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded))
            {
                break;
            }
        }

        return rep;
    }
}

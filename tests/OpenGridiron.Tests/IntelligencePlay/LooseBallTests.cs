// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlay;

/// <summary>Runs with a back who cannot hold on to the ball, so there is something to look at in a few seconds.</summary>
public sealed class LooseBallTests(LooseBallTests.Fumbles plays) : IClassFixture<LooseBallTests.Fumbles>
{
    [Fact]
    public void NobodyHasItUntilHisHandsAreOnIt()
    {
        foreach (Play play in plays.All)
        {
            for (int i = 1; i < play.Frames.Count; i++)
            {
                MatchSnapshot now = play.Frames[i], before = play.Frames[i - 1];
                if (now.Contact!.LooseBall is not { } loose || before.Passing!.Ball.Phase is not (BallPhase.Loose or BallPhase.Grounded) ||
                    now.Passing!.Ball.Owner is not { } owner)
                {
                    continue;
                }

                RecoverySnapshot his = Assert.Single(loose.Attempts, attempt => attempt.Phase == RecoveryPhase.Secured);
                Assert.Equal(owner, his.Player);
                Assert.True(now.Tick.Value >= his.HandsTick.Value);
                Assert.True(Flat(now.Players[owner.Value - 1].PositionMeters, before.Passing.Ball.PositionMeters) < 1.7f, $"{play.Name}: from too far away.");
            }
        }
    }

    [Fact]
    public void OnlyAFewGoForItAndNobodyIsMovedThere()
    {
        foreach (Play play in plays.All)
        {
            for (int i = 1; i < play.Frames.Count; i++)
            {
                MatchSnapshot now = play.Frames[i];
                if (now.Contact!.LooseBall is not { } loose)
                {
                    continue;
                }

                RecoverySnapshot[] busy = [.. loose.Attempts.Where(static a => a.Phase is RecoveryPhase.Going or RecoveryPhase.Contested)];
                Assert.True(busy.Length <= 3 && busy.Count(static a => a.Player.Value <= 11) <= 2 && busy.Count(static a => a.Player.Value > 11) <= 2);
                foreach (RecoverySnapshot attempt in busy)
                {
                    float step = Flat(now.Players[attempt.Player.Value - 1].PositionMeters, play.Frames[i - 1].Players[attempt.Player.Value - 1].PositionMeters);
                    Assert.True(step < 0.26f, $"{play.Name}: {attempt.Technique} moved {step:F2} m in a tick.");
                }
            }
        }
    }

    [Fact]
    public void EveryWayOfGettingItAndOfNotGettingItHappens()
    {
        RecoverySnapshot[] all = [.. plays.All.SelectMany(static play => play.Frames[^1].Contact!.LooseBall?.Attempts ?? [])];
        Assert.All(Enum.GetValues<RecoveryTechnique>(), way => Assert.Contains(all, attempt => attempt.Technique == way && attempt.Phase == RecoveryPhase.Secured));
        Assert.All(Enum.GetValues<RecoveryMiss>().Skip(1), why => Assert.Contains(all, attempt => attempt.Miss == why));
        Assert.Contains(all, static attempt => attempt.Try > 1);
        Assert.Contains(all, static attempt => attempt.Phase == RecoveryPhase.Secured && attempt.Player.Value <= 11);
        Assert.Contains(all, static attempt => attempt.Phase == RecoveryPhase.Secured && attempt.Player.Value > 11);
    }

    [Fact]
    public void AManOnTheGroundWithItIsDownAndOneOnHisFeetGoesOn()
    {
        int covered = 0, carried = 0;
        foreach (Play play in plays.All)
        {
            int at = play.Frames.FindIndex(static frame => frame.Contact!.LooseBall?.Attempts.Any(static a => a.Phase == RecoveryPhase.Secured) == true);
            if (at < 0)
            {
                continue;
            }

            RecoverySnapshot his = play.Frames[at].Contact!.LooseBall!.Attempts.Single(static a => a.Phase == RecoveryPhase.Secured);
            if (his.Grounds)
            {
                covered++;
                Assert.True(play.Frames.Count - at <= 25, $"{play.Name}: a covered ball stayed live.");
                Assert.True(Flat(play.Frames[^1].Players[his.Player.Value - 1].PositionMeters, play.Frames[at].Players[his.Player.Value - 1].PositionMeters) < 1.2f);
                Assert.Equal(his.Player, play.Frames[^1].Passing!.Ball.Owner);
            }
            else if (play.Frames.Count - at > 30)
            {
                carried++;
            }
        }

        Assert.True(covered > 10 && carried > 3, $"covered {covered}, carried {carried}");
    }

    [Fact]
    public void APileIsDecidedOnceAndByOneOfTheMenInIt()
    {
        int piles = 0;
        foreach (Play play in plays.All)
        {
            int at = play.Frames.FindIndex(static frame => frame.Contact!.LooseBall?.DecidedTick is not null);
            if (at < 0)
            {
                continue;
            }

            LooseBallSnapshot opened = play.Frames[at].Contact!.LooseBall!, last = play.Frames[^1].Contact!.LooseBall!;
            Assert.All(play.Frames.Skip(at), frame => Assert.Equal(opened.DecidedTick, frame.Contact!.LooseBall!.DecidedTick));
            Assert.InRange(opened.DecidedTick!.Value.Value - play.Frames[at].Tick.Value, 20, 62);
            RecoverySnapshot won = Assert.Single(last.Attempts, static a => a.Phase == RecoveryPhase.Secured);
            Assert.True(won.Grounds);
            Assert.Contains(play.Frames.Skip(at), frame => frame.Contact!.LooseBall!.Attempts.Any(a => a.Player == won.Player && a.Phase == RecoveryPhase.Contested));
            piles++;
        }

        Assert.True(piles > 3, $"{piles} piles");
    }

    [Fact]
    public void TheSamePlayRepeatsAndOneWithoutTheOptionHasNoScramble()
    {
        foreach (Play play in plays.All.Take(6))
        {
            Assert.Equal(play.Hash, Run(play.Offense, play.Seed, skilled: true).Hash);
            Assert.All(Run(play.Offense, play.Seed, skilled: false).Frames, static frame => Assert.Null(frame.Contact!.LooseBall));
        }
    }

    [Fact]
    public void MenDoNotAllSeeItAtOnce()
    {
        int[] ticks = [.. Enumerable.Range(0, 22).Select(static slot => LooseBall.AwareAfter(7, slot, 0.75f, atHisFeet: false))];
        Assert.InRange(ticks.Min(), 6, 13);
        Assert.InRange(ticks.Max(), 18, 30);
        Assert.True(LooseBall.AwareAfter(7, 3, 0.75f, atHisFeet: true) < ticks.Min());
    }

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new(a.X, a.Y), new(b.X, b.Y));

    private static Play Run(string offense, ulong seed, bool skilled)
    {
        ContactAttributes loose = ContactProfiles.RunningBack with { BallSecurity = 0.02f };
        var options = new PlayOptions(Load(offense + ".offense.json"), Load("cover1.defense.json"), CoverageShell.Man, seed, true,
            [new SlotAbilityOverride(1, Contact: loose), new SlotAbilityOverride(2, Contact: loose)], false, -20f, 1, true)
        { SkilledMovement = skilled };
        using MatchRunner runner = PlayDrill.Create(options);
        var frames = new List<MatchSnapshot>();
        for (int tick = 0; tick < 1200; tick++)
        {
            MatchSnapshot now = runner.AdvanceOneTick().Snapshot;
            frames.Add(now);
            if (now.Contact!.Diagnostics?.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        return new Play(offense, seed, frames, runner.ComputeStateHash());
    }

    private static PlayDefinition Load(string file) => PlaybookLoader.LoadFile(Path.Combine(
        ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays", file));

    public sealed record Play(string Offense, ulong Seed, List<MatchSnapshot> Frames, string Hash)
    {
        public string Name => $"{Offense} {Seed}";
    }

    public sealed class Fumbles
    {
        public Fumbles()
        {
            var found = new ConcurrentBag<Play>();
            string[] calls = ["i-form-iso", "singleback-dive", "shotgun-outside-zone", "weak-i-counter"];
            Parallel.For(0, 480, new ParallelOptions { MaxDegreeOfParallelism = 6 }, i =>
            {
                Play play = Run(calls[i % calls.Length], (ulong)(1 + i / calls.Length), skilled: true);
                if (play.Frames[^1].Contact!.LooseBall is not null)
                {
                    found.Add(play);
                }
            });
            All = [.. found.OrderBy(static play => play.Name, StringComparer.Ordinal)];
        }

        public IReadOnlyList<Play> All { get; }
    }
}

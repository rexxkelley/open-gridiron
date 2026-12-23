// SPDX-License-Identifier: Apache-2.0

using System.Collections.Concurrent;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Intelligence.Coverage;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlay;

public sealed class BackProtectionTests(BackProtectionTests.Pockets pockets) : IClassFixture<BackProtectionTests.Pockets>
{
    [Fact]
    public void ABackSeesHisManOnlyAfterAWhile()
    {
        long[] waits = [.. pockets.All.SelectMany(static play => play.Frames.Zip(play.Frames.Skip(1)))
            .Select(static pair => (pair.First, Now: pair.Second, Was: pair.First.Intelligence!.BackReads![0], Is: pair.Second.Intelligence!.BackReads![0]))
            .Where(static step => step.Is.Threat is not null && step.Is.Threat != step.Was.Threat)
            .Select(static step => step.Is.SeenTick.Value - step.Now.Tick.Value)];
        Assert.True(waits.Length > 100);
        Assert.InRange(waits.Average(), 5, 16);
        Assert.True(waits.Max() > 20, "Somebody has to be late now and then.");
    }

    [Fact]
    public void ACutIsThrownFromInFrontInTheBoxAtAFreeManAndIsNotAlwaysTheEndOfHim()
    {
        var outcomes = new HashSet<BackBlockOutcome>();
        foreach (Play play in pockets.All)
        {
            for (int i = 1; i < play.Frames.Count; i++)
            {
                MatchSnapshot now = play.Frames[i], before = play.Frames[i - 1];
                foreach (BackBlockSnapshot cut in (now.Contact!.BackBlocks ?? []).Where(static row => row.Style == BlockStyle.Cut))
                {
                    if (cut.StartedTick == now.Tick)
                    {
                        PlayerSnapshot back = before.Players[cut.Back.Value - 1], rusher = before.Players[cut.Rusher.Value - 1];
                        var facing = new Vector2(MathF.Cos((float)rusher.HeadingRadians), MathF.Sin((float)rusher.HeadingRadians));
                        Vector2 way = Vector2.Normalize(Flat(back.PositionMeters - rusher.PositionMeters));
                        Assert.True(Vector2.Dot(facing, way) > 0.55f, $"{play.Name}: from behind.");
                        Assert.DoesNotContain(before.Contact!.Engagements, row => row.Defender == cut.Rusher);
                        Assert.True(MathF.Abs(back.PositionMeters.Y) < 4.5f && back.PositionMeters.X < -20f + 0.1f, $"{play.Name}: outside the box.");
                    }

                    if (cut.ContactTick == now.Tick && cut.Outcome != BackBlockOutcome.Coming)
                    {
                        outcomes.Add(cut.Outcome);
                        Assert.Equal(ContactStatus.Floored, now.Contact.Players[cut.Back.Value - 1].Status);
                        Assert.Equal(cut.Outcome == BackBlockOutcome.Fell, now.Contact.Players[cut.Rusher.Value - 1].Status == ContactStatus.Floored);
                    }
                }
            }
        }

        Assert.Superset(new HashSet<BackBlockOutcome> { BackBlockOutcome.Avoided, BackBlockOutcome.Stumbled, BackBlockOutcome.Fell }, outcomes);
    }

    [Fact]
    public void NobodyCutsWhereTheRulesForbidIt()
    {
        foreach (Play play in pockets.All.Where(static play => play.Last(BlockStyle.Cut) is not null).Take(12))
        {
            Assert.Null(Run(play.Offense, play.Defense, play.Seed, ScrimmageFieldFormat.HighSchool).Last(BlockStyle.Cut));
        }
    }

    [Fact]
    public void AChipCostsTheRusherAStepAndTheBackGoesOut()
    {
        int landed = 0, went = 0;
        foreach (Play play in pockets.All)
        {
            int at = play.Frames.FindIndex(static frame => frame.Contact!.BackBlocks?.Any(static row => row.Style == BlockStyle.Chip) == true);
            if (at < 1)
            {
                continue;
            }

            BackBlockSnapshot chip = play.Frames[at].Contact!.BackBlocks!.First(static row => row.Style == BlockStyle.Chip);
            Assert.DoesNotContain(play.Frames[at].Contact!.Engagements, row => row.Blocker == chip.Back && row.Defender == chip.Rusher);
            if (chip.Outcome != BackBlockOutcome.Missed)
            {
                Vector2 before = Flat(play.Frames[at - 1].Players[chip.Rusher.Value - 1].VelocityMetersPerSecond), after = Flat(play.Frames[at].Players[chip.Rusher.Value - 1].VelocityMetersPerSecond);
                landed += Vector2.Distance(before, after) > 0.3f ? 1 : 0;
            }

            went += play.Frames[^1].Intelligence!.BackReads!.Any(row => row.Back == chip.Back && row.Released) ? 1 : 0;
        }

        Assert.True(landed > 3 && went > 3, $"landed {landed}, went {went}");
    }

    [Fact]
    public void TheSamePlayRepeatsAndAPlayWithoutTheOptionHasNeither()
    {
        Play play = pockets.All.First(static play => play.Last(BlockStyle.Cut) is not null);
        Assert.Equal(play.Hash, Run(play.Offense, play.Defense, play.Seed, ScrimmageFieldFormat.Professional).Hash);
        Play plain = Run(play.Offense, play.Defense, play.Seed, ScrimmageFieldFormat.Professional, skilled: false);
        Assert.All(plain.Frames, static frame => Assert.True(frame.Contact!.BackBlocks is null && frame.Intelligence!.BackReads is null));
    }

    private static Vector2 Flat(Vector3 value) => new(value.X, value.Y);

    private static Play Run(string offense, string defense, ulong seed, ScrimmageFieldFormat format, bool skilled = true)
    {
        PlayDefinition front = defense.StartsWith("v2-", StringComparison.Ordinal)
            ? CoveragePlaybook.Calls.First(call => call.Id == defense) : Load(defense + ".defense.json");
        using MatchRunner runner = PlayDrill.Create(new PlayOptions(Load(offense + ".offense.json"), front, front.Shell ?? CoverageShell.Man, seed, true, null, false, -20f, 1, true)
        { SkilledMovement = skilled, FieldFormat = format });
        var frames = new List<MatchSnapshot> { runner.Snapshot };
        for (int tick = 0; tick < 400 && frames[^1].Contact!.Diagnostics?.RepState != ContactRepState.Ended && frames[^1].Passing!.Ball.Phase != BallPhase.InFlight; tick++)
        {
            frames.Add(runner.AdvanceOneTick().Snapshot);
        }

        return new Play(offense, defense, seed, frames, runner.ComputeStateHash());
    }

    private static PlayDefinition Load(string file) => PlaybookLoader.LoadFile(Path.Combine(
        ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays", file));

    public sealed record Play(string Offense, string Defense, ulong Seed, List<MatchSnapshot> Frames, string Hash)
    {
        public string Name => $"{Offense} against {Defense}, {Seed}";

        public BackBlockSnapshot? Last(BlockStyle style) => Frames[^1].Contact!.BackBlocks?.LastOrDefault(row => row.Style == style);
    }

    public sealed class Pockets
    {
        public Pockets()
        {
            string[] calls = ["goal-line-fade", "shotgun-slants", "shotgun-dagger", "singleback-curl-flat", "pistol-flood"], fronts = ["nickel-double-mug-cover0", "v2-fire-zone", "v2-cover-1"];
            var all = new ConcurrentBag<Play>();
            Parallel.For(0, 600, new ParallelOptions { MaxDegreeOfParallelism = 6 }, i =>
                all.Add(Run(calls[i % calls.Length], fronts[i / calls.Length % fronts.Length], (ulong)(1 + i / 15), ScrimmageFieldFormat.Professional)));
            All = [.. all.OrderBy(static play => play.Name, StringComparer.Ordinal)];
        }

        public IReadOnlyList<Play> All { get; }
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactBlocking;

/// <summary>A won block is announced before anybody falls, and ends the way it was announced.</summary>
public sealed class BlockFinishTests
{
    private static readonly PlayDefinition[] Offenses = [.. new[]
    {
        "shotgun-jet-sweep", "strong-i-play-action-post", "i-form-iso", "shotgun-smash", "shotgun-qb-draw", "redzone-bunch-snag"
    }.Select(static name => Load(name + ".offense.json"))];

    private static readonly PlayDefinition[] Defenses = [.. new[]
    {
        "nickel-robber-bracket", "dime-two-man", "dime-palms-look"
    }.Select(static name => Load(name + ".defense.json"))];

    [Fact]
    public void AWonBlockRunsOnOneClockAndEndsAsAnnounced()
    {
        var kinds = new HashSet<BlockFinishKind>();
        int finished = 0, early = 0;
        foreach ((int seed, List<MatchSnapshot> play) in Plays(120, skilled: true))
        {
            var open = new Dictionary<(PlayerId, PlayerId), BlockFinishSnapshot>();
            for (int i = 1; i < play.Count; i++)
            {
                MatchSnapshot now = play[i], before = play[i - 1];
                if (now.Contact!.Diagnostics?.RepState == ContactRepState.Ended)
                {
                    break;
                }

                var live = new HashSet<(PlayerId, PlayerId)>();
                foreach (EngagementSnapshot block in now.Contact.Engagements.Where(static block => block.Finish is not null))
                {
                    BlockFinishSnapshot finish = block.Finish!.Value;
                    (PlayerId, PlayerId) key = (block.Blocker, block.Defender);
                    live.Add(key);
                    if (!open.TryGetValue(key, out BlockFinishSnapshot known))
                    {
                        Assert.Equal(now.Tick, finish.StartedTick);
                        open[key] = finish;
                        kinds.Add(finish.Kind);
                    }
                    else
                    {
                        Assert.Equal(known, finish);
                    }

                    PlayerId loser = finish.DefenderWins ? block.Blocker : block.Defender;
                    Assert.Equal(ContactStatus.Engaged, Status(now, loser));
                    Assert.NotEqual(loser, now.Passing!.Ball.Owner);
                    Assert.True(now.Tick.Value < finish.DownTick.Value, $"seed {seed}: {finish.Kind} outlived its clock.");
                    float gap = Vector3.Distance(Pose(now, block.Blocker).PositionMeters, Pose(now, block.Defender).PositionMeters);
                    Assert.InRange(gap, 0.15f, 1.7f);
                    foreach (PlayerId id in (PlayerId[])[block.Blocker, block.Defender])
                    {
                        Assert.InRange(Vector3.Distance(Pose(now, id).PositionMeters, Pose(before, id).PositionMeters), 0f, 0.2f);
                    }
                }

                foreach (((PlayerId, PlayerId) key, BlockFinishSnapshot finish) in open.ToArray())
                {
                    if (live.Contains(key))
                    {
                        continue;
                    }

                    open.Remove(key);
                    finished++;
                    PlayerId loser = finish.DefenderWins ? key.Item1 : key.Item2;
                    if (now.Tick.Value < finish.DownTick.Value)
                    {
                        early++;
                        continue;
                    }

                    Assert.Equal(finish.Kind == BlockFinishKind.BlockerThrown ? ContactStatus.Stumbled : ContactStatus.Floored, Status(now, loser));
                }
            }
        }

        Assert.True(kinds.Count >= 6, $"Only {string.Join(", ", kinds)}.");
        Assert.InRange(finished, 15, 90);
        Assert.True(early * 3 < finished, "Most men who lose a block should be let finish losing it.");
    }

    [Fact]
    public void OnlySkilledPlaysDecideABlockAheadOfTheFall() =>
        Assert.DoesNotContain(Plays(24, skilled: false).SelectMany(static play => play.Snapshots),
            static snapshot => snapshot.Contact!.Engagements.Any(static block => block.Finish is not null));

    [Fact]
    public void TheSameSeedLosesTheSameBlocks() => Assert.Equal(Finishes(), Finishes());

    private static List<string> Finishes() => [.. Plays(24, skilled: true).SelectMany(static play => play.Snapshots
        .SelectMany(snapshot => snapshot.Contact!.Engagements.Where(static block => block.Finish is not null)
            .Select(block => $"{play.Seed} {snapshot.Tick.Value} {block.Blocker.Value} {block.Defender.Value} {block.Finish}")))];

    private static IEnumerable<(int Seed, List<MatchSnapshot> Snapshots)> Plays(int count, bool skilled)
    {
        for (int seed = 0; seed < count; seed++)
        {
            using MatchRunner runner = PlayDrill.Create(new PlayOptions(Offenses[seed % Offenses.Length], Defenses[seed / 6 % Defenses.Length],
                CoverageShell.Man, (ulong)(900 + seed), true, null, false, -20f, 1, true)
            { SkilledMovement = skilled });
            var play = new List<MatchSnapshot> { runner.Snapshot };
            while (play.Count < 420 && play[^1].Contact?.Diagnostics?.RepState != ContactRepState.Ended)
            {
                play.Add(runner.AdvanceOneTick().Snapshot);
            }

            yield return (900 + seed, play);
        }
    }

    private static ContactStatus Status(MatchSnapshot snapshot, PlayerId id) =>
        snapshot.Contact!.Players.First(player => player.Player == id).Status;

    private static PlayerSnapshot Pose(MatchSnapshot snapshot, PlayerId id) => snapshot.Players.First(player => player.PlayerId == id);

    private static PlayDefinition Load(string file) => PlaybookLoader.LoadFile(Path.Combine(
        ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays", file));
}

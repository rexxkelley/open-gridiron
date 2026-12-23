// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.IntelligencePlaybook;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlay;

/// <summary>A corner on a receiver at the line: who lines up there, what hands do, and what comes of it.</summary>
public sealed class PressCoverageTests
{
    private const float Line = -20f;
    private const float LimitMeters = 5 * 0.9144f;

    [Fact]
    public void OnlyAPlayedGameHasPressCoverage()
    {
        PlayOptions options = Options("shotgun-verticals", "cover1", 3);
        Assert.NotNull(First(options with { Press = new PressLook(PressTechnique.Press) }).Intelligence!.Press);
        Assert.Null(First(options with { SkilledMovement = false, Press = new PressLook(PressTechnique.Press) }).Intelligence!.Press);
        Assert.Null(First(options with { Press = new PressLook { Off = true } }).Intelligence!.Press);
        string plain = JsonSerializer.Serialize(options);
        Assert.DoesNotContain("press", plain, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(PressTechnique.Press, 0.7f, 1.5f)]
    [InlineData(PressTechnique.Bail, 0.7f, 1.6f)]
    [InlineData(PressTechnique.SoftPress, 1.8f, 2.6f)]
    [InlineData(PressTechnique.Catch, 3.4f, 4.4f)]
    public void ThePressDefenderLinesUpOverHisMan(PressTechnique technique, float nearest, float furthest)
    {
        foreach (PressLeverage leverage in Enum.GetValues<PressLeverage>())
        {
            foreach (int attack in new[] { 1, -1 })
            {
                MatchSnapshot set = First(Options("shotgun-verticals", "cover1", 5, attack) with { Press = new PressLook(technique, leverage) });
                Assert.True(set.Intelligence!.Press!.Count >= 2);
                foreach (PressSnapshot press in set.Intelligence.Press)
                {
                    Assert.Equal((technique, leverage, PressPhase.Set), (press.Technique, press.Leverage, press.Phase));
                    Vector3 receiver = At(set, press.Receiver), gap = (At(set, press.Defender) - receiver) * attack;
                    Assert.InRange(gap.X, nearest, furthest);
                    float outside = (At(set, press.Defender).Y - receiver.Y) * MathF.Sign(receiver.Y);
                    Assert.Equal(leverage switch { PressLeverage.Inside => -1, PressLeverage.Outside => 1, _ => 0 }, MathF.Sign(MathF.Round(outside, 2)));
                    Assert.True((At(set, press.Defender).X - Line) * attack > 0.15f, "He is not offside.");
                }
            }
        }
    }

    [Fact]
    public void NobodyIsPressedThroughAnotherReceiver()
    {
        foreach (string offense in PlayIds())
        {
            PlayDefinition play = PlaybookLoader.LoadFile(Path.Combine(PlaybookTestSupport.PlaysDirectory, offense + ".offense.json"));
            foreach (string defense in new[] { "cover1", "dime-cross-pressure", "nickel-double-mug-cover0" })
            {
                MatchSnapshot set = First(Options(offense, defense, 2) with { Press = new PressLook(PressTechnique.Press) });
                foreach (PressSnapshot press in set.Intelligence!.Press ?? [])
                {
                    Vector3 receiver = At(set, press.Receiver);
                    for (int slot = 1; slot < 11; slot++)
                    {
                        Vector3 other = set.Players[slot].PositionMeters;
                        if (slot != press.Receiver.Value - 1 && play.Slots.First(entry => entry.Slot == slot).Role is PositionRole.Receiver or PositionRole.TightEnd &&
                            slot != press.Receiver.Value - 1 && MathF.Abs(other.Y - receiver.Y) < 1.6f)
                        {
                            Assert.True(other.X < receiver.X, $"{offense}: the man in front is the one pressed.");
                        }
                    }

                    Assert.Single(set.Intelligence.Press!, entry => entry.Receiver == press.Receiver);
                }
            }
        }
    }

    [Fact]
    public void EveryEndingComesUpAndNoneOfThemIsAlwaysTheSame()
    {
        var endings = new Dictionary<PressOutcome, List<int>>();
        for (ulong seed = 0; seed < 90; seed++)
        {
            foreach ((PressSnapshot press, int contact, int _) in Contests(Options("shotgun-verticals", "cover1", seed) with { Press = new PressLook(PressTechnique.Press) }))
            {
                (endings.TryGetValue(press.Outcome, out List<int>? ticks) ? ticks : endings[press.Outcome] = []).Add(contact);
            }
        }

        foreach (PressOutcome outcome in new[]
        {
            PressOutcome.Missed, PressOutcome.CleanRelease, PressOutcome.ReceiverLeverage, PressOutcome.Even, PressOutcome.Redirected, PressOutcome.Pinned
        })
        {
            Assert.True(endings.TryGetValue(outcome, out List<int>? ticks) && ticks.Count >= 3, $"{outcome} never came up.");
        }

        Assert.True(endings[PressOutcome.Redirected].Distinct().Count() > 3, "A jam does not last a fixed time.");
        int all = endings.Values.Sum(static list => list.Count);
        Assert.All(endings, entry => Assert.True(entry.Value.Count < all * 0.5f, $"{entry.Key} is half of all presses."));
    }

    [Fact]
    public void TheBetterManWinsMoreOften()
    {
        (float strong, float delayed) = Won(0.92f, 0.45f);
        (float weak, float quick) = Won(0.42f, 0.92f);
        (float even, _) = Won(0.75f, 0.75f);
        Assert.True(strong > even + 0.1f && even > weak + 0.1f, $"Strong corner {strong:P0}, even {even:P0}, strong receiver {weak:P0}.");
        Assert.True(delayed > quick + 5f, $"Held up {delayed:F0} against {quick:F0} ticks.");
        Assert.InRange(strong, 0f, 0.9f);
        Assert.InRange(weak, 0.005f, 0.4f);

        static (float Won, float Ticks) Won(float corner, float receiver)
        {
            int won = 0, all = 0;
            float ticks = 0f;
            for (ulong seed = 0; seed < 60; seed++)
            {
                PlayOptions options = Options("shotgun-verticals", "cover1", seed) with
                {
                    Press = new PressLook(PressTechnique.Press),
                    AbilityOverrides = [.. Enumerable.Range(0, 22).Select(slot => new SlotAbilityOverride(slot,
                        Contact: ContactAttributes.Reference with { Strength = slot > 10 ? corner : receiver, Grip = corner, Anticipation = corner, Balance = receiver, ShedTechnique = receiver },
                        Intelligence: PlayerIntelligenceProfile.Reference with { TechniqueDiscipline = slot > 10 ? corner : receiver }))]
                };
                foreach ((PressSnapshot press, int _, int three) in Contests(options))
                {
                    all++;
                    won += press.Outcome is PressOutcome.Redirected or PressOutcome.Pinned ? 1 : 0;
                    ticks += three;
                }
            }

            return ((float)won / all, ticks / all);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void HandsMoveTwoBodiesWithoutMagic(int attack)
    {
        foreach (string offense in new[] { "shotgun-verticals", "shotgun-slants", "shotgun-smash", "singleback-curl-flat" })
        {
            for (ulong seed = 0; seed < 12; seed++)
            {
                PlayOptions options = Options(offense, "cover1", seed, attack) with { Press = new PressLook() };
                using MatchRunner runner = PlayDrill.Create(options);
                MatchSnapshot before = runner.Snapshot;
                var reached = new HashSet<PlayerId>();
                PlayerId[] receivers = [.. (before.Intelligence!.Press ?? []).Select(static press => press.Receiver)];
                for (int tick = 1; tick < 200 && before.Contact!.Diagnostics!.Value.RepState == ContactRepState.Live; tick++)
                {
                    MatchSnapshot after = runner.AdvanceOneTick().Snapshot;
                    bool inHand = after.Passing!.Ball.Phase is BallPhase.Possessed or BallPhase.Preparing;
                    foreach (PressSnapshot press in after.Intelligence!.Press ?? [])
                    {
                        foreach (PlayerId man in new[] { press.Receiver, press.Defender })
                        {
                            Vector3 old = before.Players[man.Value - 1].VelocityMetersPerSecond, now = after.Players[man.Value - 1].VelocityMetersPerSecond;
                            Assert.True(press.Phase == PressPhase.Done || (now - old).Length() < 2.4f, $"{offense} {seed}: a jolt of {(now - old).Length():F1} m/s.");
                            Vector3 step = At(after, man) - At(before, man);
                            Assert.True(press.Phase == PressPhase.Done || step.Length() < 0.2f, "He jumped.");
                        }

                        float depth = (At(after, press.Receiver).X - Line) * attack;
                        Assert.True(press.Phase != PressPhase.Fight || inHand, "Nobody is held with the ball in the air.");
                        Assert.True(press.Phase != PressPhase.Fight || press.Holding || depth < LimitMeters + 0.35f, $"Hands on at {depth:F1} m.");
                        Assert.True(press.Phase is not PressPhase.Fight || Vector3.Distance(At(after, press.Receiver), At(after, press.Defender)) < 1.75f, "Too far to touch.");
                        if (depth > 3f)
                        {
                            reached.Add(press.Receiver);
                        }
                    }

                    before = after;
                    if (tick == 170 && inHand)
                    {
                        Assert.All(receivers, man => Assert.Contains(man, reached));
                    }
                }
            }
        }
    }

    [Fact]
    public void TheDefenderReactsToWhatHeSees()
    {
        for (ulong seed = 0; seed < 10; seed++)
        {
            using MatchRunner runner = PlayDrill.Create(Options("shotgun-verticals", "cover1", seed) with
            {
                Press = new PressLook(PressTechnique.Press, Footwork: ReleaseFootwork.Diamond)
            });
            Vector3[] start = [.. runner.Snapshot.Players.Select(static player => player.PositionMeters)];
            PressSnapshot press = runner.Snapshot.Intelligence!.Press![0];
            MatchSnapshot snapshot = runner.Snapshot;
            for (int tick = 1; tick <= 5; tick++)
            {
                snapshot = runner.AdvanceOneTick().Snapshot;
                Assert.Equal(start[press.Defender.Value - 1], At(snapshot, press.Defender));
            }

            Assert.NotEqual(start[press.Receiver.Value - 1], At(snapshot, press.Receiver));
        }
    }

    [Fact]
    public void AHeldUpReceiverRunsHisRouteLateAndTheQuarterbackWaits()
    {
        // The same plays with everybody off and with everybody pressed.
        (float three, float five) = Times(new PressLook { Off = true });
        (float pressedThree, float pressedFive) = Times(new PressLook(PressTechnique.Press));
        Assert.InRange(pressedThree, three + 8f, three + 50f);
        Assert.InRange(pressedFive, five + 8f, five + 50f);

        static (float Three, float Five) Times(PressLook look)
        {
            float three = 0f, five = 0f;
            int count = 0;
            for (ulong seed = 0; seed < 24; seed++)
            {
                using MatchRunner runner = PlayDrill.Create(Options("shotgun-verticals", "cover1", seed) with { Press = look });
                int at3 = 0, at5 = 0;
                for (int tick = 1; tick < 220 && at5 == 0; tick++)
                {
                    float depth = runner.AdvanceOneTick().Snapshot.Players[2].PositionMeters.X - Line;
                    at3 = at3 == 0 && depth > 3f ? tick : at3;
                    at5 = depth > 5f ? tick : 0;
                }

                if (at5 > 0)
                {
                    (three, five, count) = (three + at3, five + at5, count + 1);
                }
            }

            return (three / count, five / count);
        }
    }

    [Fact]
    public void HoldingAndLateHandsAreFouls()
    {
        PressSnapshot late = new(new PlayerId(18), new PlayerId(3), PressTechnique.Catch, PressLeverage.HeadUp, PressPhase.Fight, new SimulationTick(20),
            ReleaseFootwork.Speed, ReleaseHands.None, JamKind.TwoHand, PressOutcome.None, 1, new SimulationTick(20));
        Assert.Equal(PenaltyKind.IllegalContact, Assert.Single(Called(late, 5.4f, RulesetCatalog.Pro2025)).Kind);
        Assert.Empty(Called(late, 4.4f, RulesetCatalog.Pro2025));
        Assert.Empty(Called(late, 5.4f, RulesetCatalog.CollegeScrimmage));
        PenaltyFlag held = Assert.Single(Called(late with { Holding = true }, 3f, RulesetCatalog.CollegeScrimmage));
        Assert.Equal((PenaltyKind.DefensiveHolding, 10f, true, TeamSide.Away), (held.Kind, held.Yardage, held.AutomaticFirstDown, held.OffendingTeam));
        Assert.Empty(Called(late with { Phase = PressPhase.Recover }, 5.4f, RulesetCatalog.Pro2025));

        static IReadOnlyList<PenaltyFlag> Called(PressSnapshot press, float depth, RulesetDefinition rules)
        {
            using MatchRunner runner = PlayDrill.Create(Options("shotgun-verticals", "cover1", 1));
            for (int tick = 0; tick < 40; tick++)
            {
                runner.AdvanceOneTick();
            }

            MatchSnapshot now = runner.Snapshot;
            PlayerSnapshot[] players = [.. now.Players.Select(player => player.PlayerId != press.Receiver ? player : new PlayerSnapshot(
                player.EntityId, player.PlayerId, player.TeamId, player.PositionMeters with { X = Line + depth }, player.VelocityMetersPerSecond, player.HeadingRadians))];
            var frame = new MatchSnapshot(now.MatchId, now.Tick, players, now.Passing, now.Contact, now.Intelligence! with { Press = [press] });
            float yards = 50f + Line / 0.9144f;
            return PenaltyDetector.InspectLivePlay([frame, frame], [], Options("shotgun-verticals", "cover1", 1).Offense,
                new DownDistanceState(1, 10, yards, yards + 10, false, 1, false, false), TeamSide.Home, rules: rules);
        }
    }

    [Fact]
    public void ACornerMovedUpByHandPresses()
    {
        PlayOptions options = Options("shotgun-verticals", "cover1", 4) with { Press = null };
        PlayDefinition defense = options.Defense;
        PlayAssignment job = defense.Assignments.First(static entry => entry.Kind == AssignmentKind.ManCover && entry.TargetSlot == 2);
        Vector2 receiver = options.Offense.Slots.First(static slot => slot.Slot == 2).AlignmentMeters;
        MatchSnapshot set = First(options with { DefenderAlignmentOverride = new DefenderAlignmentOverride(12 + job.Slot, receiver + new Vector2(1.2f, 0.4f)) });
        PressSnapshot press = Assert.Single(set.Intelligence!.Press!, entry => entry.Defender.Value == 12 + job.Slot);
        Assert.Equal((PressTechnique.Press, 3), (press.Technique, press.Receiver.Value));
        Assert.Equal(receiver.Y > 0 ? PressLeverage.Outside : PressLeverage.Inside, press.Leverage);

        MatchSnapshot off = First(options with { DefenderAlignmentOverride = new DefenderAlignmentOverride(12 + job.Slot, receiver + new Vector2(6.4f, 0.8f)) });
        Assert.DoesNotContain(off.Intelligence!.Press ?? [], entry => entry.Defender.Value == 12 + job.Slot);
    }

    [Fact]
    public void ThePressIsPartOfTheReplay()
    {
        for (ulong seed = 0; seed < 4; seed++)
        {
            PlayOptions options = Options("shotgun-smash", "cover1", seed) with { Press = new PressLook(PressTechnique.Press) };
            using MatchRunner first = PlayDrill.Create(options), second = PlayDrill.Create(options);
            for (int tick = 0; tick < 150; tick++)
            {
                first.AdvanceOneTick();
                second.AdvanceOneTick();
                Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
            }

            Assert.Equal(first.Snapshot.Intelligence!.Press, second.Snapshot.Intelligence!.Press);
        }
    }

    private static IEnumerable<(PressSnapshot Press, int ContactTicks, int ThreeMeters)> Contests(PlayOptions options)
    {
        using MatchRunner runner = PlayDrill.Create(options);
        int count = runner.Snapshot.Intelligence!.Press?.Count ?? 0;
        var contact = new int[count];
        var three = new int[count];
        for (int tick = 1; tick < 200; tick++)
        {
            MatchSnapshot snapshot = runner.AdvanceOneTick().Snapshot;
            for (int i = 0; i < count; i++)
            {
                PressSnapshot press = snapshot.Intelligence!.Press![i];
                contact[i] += press.Phase == PressPhase.Fight ? 1 : 0;
                three[i] = three[i] == 0 && (At(snapshot, press.Receiver).X - Line) * options.AttackSign > 3f ? tick : three[i];
            }

            if (snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended || count > 0 && Array.TrueForAll(three, static at => at > 0) &&
                snapshot.Intelligence!.Press!.All(static press => press.Phase == PressPhase.Done))
            {
                break;
            }
        }

        for (int i = 0; i < count; i++)
        {
            yield return (runner.Snapshot.Intelligence!.Press![i], contact[i], three[i] == 0 ? 90 : three[i]);
        }
    }

    private static Vector3 At(MatchSnapshot snapshot, PlayerId player) => snapshot.Players[player.Value - 1].PositionMeters;

    private static MatchSnapshot First(PlayOptions options)
    {
        using MatchRunner runner = PlayDrill.Create(options);
        return runner.Snapshot;
    }

    private static IEnumerable<string> PlayIds() => Directory.GetFiles(PlaybookTestSupport.PlaysDirectory, "*.offense.json")
        .Select(static path => Path.GetFileName(path)[..^".offense.json".Length]).Order(StringComparer.Ordinal);

    private static PlayOptions Options(string offense, string defense, ulong seed, int attack = 1) => new(
        PlaybookLoader.LoadFile(Path.Combine(PlaybookTestSupport.PlaysDirectory, offense + ".offense.json")),
        PlaybookLoader.LoadFile(Path.Combine(PlaybookTestSupport.PlaysDirectory, defense + ".defense.json")),
        CoverageShell.Man, seed, true, null, false, Line, attack, true)
    { SkilledMovement = true };
}

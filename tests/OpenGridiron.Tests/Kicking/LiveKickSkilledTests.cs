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

/// <summary>The live kick of a played game: <see cref="KickLiveStart.SkilledMovement"/>.</summary>
public sealed class LiveKickSkilledTests(ITestOutputHelper output)
{
    private static readonly TeamCatalog Teams = TeamCatalog.LoadDefaultTeams();
    private static readonly TeamDefinition Home = Teams.Get("ironworks-forge");
    private static readonly TeamDefinition Away = Teams.Get("harbor-sentinels");
    private static readonly RulesetDefinition Rules = RulesetCatalog.Pro2025;

    private sealed record Tape(KickLiveStart Start, List<KickLiveSnapshot> Ticks, KickOutcomeSnapshot Outcome)
    {
        public bool Any(Func<KickLiveSnapshot, bool> match) => Ticks.Any(match);
        public KickLiveSnapshot Last => Ticks[^1];
        public KickOperationSnapshot Operation => Ticks[0].Operation!;
    }

    [Theory]
    [InlineData(KickKind.Kickoff)]
    [InlineData(KickKind.Punt)]
    [InlineData(KickKind.FieldGoal)]
    [InlineData(KickKind.OnsideKick)]
    public void TheSameSeedPlaysTheSameKickAndEverySnapshotIsValid(KickKind kind)
    {
        for (ulong seed = 1; seed <= 6; seed++)
        {
            Tape first = Play(Start(kind, seed)), second = Play(Start(kind, seed));
            Assert.Equal(JsonSerializer.Serialize(first.Ticks.Select(Pose)), JsonSerializer.Serialize(second.Ticks.Select(Pose)));
            Assert.Equal(first.Outcome, second.Outcome);
        }

        static object Pose(KickLiveSnapshot tick) => new
        {
            tick.Phase,
            Ball = tick.Ball.PositionMeters.ToString("R", null),
            Men = tick.Players.Players.Select(player => player.PositionMeters.ToString("R", null)).ToArray(),
            tick.Fielding
        };
    }

    [Fact]
    public void AnUnskilledKickPublishesNoneOfIt()
    {
        foreach (KickKind kind in new[] { KickKind.Kickoff, KickKind.Punt, KickKind.FieldGoal })
        {
            string json = JsonSerializer.Serialize(Play(Start(kind, 3) with { SkilledMovement = false }).Last);
            Assert.DoesNotContain("Fielding", json, StringComparison.Ordinal);
            Assert.DoesNotContain("Operation", json, StringComparison.Ordinal);
            Assert.DoesNotContain("Jumps", json, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(KickKind.Kickoff)]
    [InlineData(KickKind.Punt)]
    public void AKickIsTakenAtTheHandsOfAManWhoIsUnderIt(KickKind kind)
    {
        int caught = 0;
        for (ulong seed = 1; seed <= 60; seed++)
        {
            Tape tape = Play(Start(kind, seed) with { Muff = false });
            int first = tape.Ticks.FindIndex(tick => tick.Phase == KickLivePhase.Return);
            if (first < 1 || !tape.Ticks[first - 1].Ball.InFlight)
            {
                continue;
            }

            KickLiveSnapshot before = tape.Ticks[first - 1];
            Vector3 ball = before.Ball.PositionMeters;
            Vector3 man = tape.Ticks[first].Players.Players.Single(player => player.EntityId == tape.Ticks[first].Ball.Carrier).PositionMeters;
            Assert.InRange(ball.Z, 0.3f, 2.1f);
            Assert.InRange(Vector2.Distance(new(ball.X, ball.Y), new(man.X, man.Y)), 0f, 1.2f);
            // He knew where it would be, and when.
            KickLiveSnapshot judged = tape.Ticks[Math.Max(0, first - 45)];
            Assert.Equal(KickFieldingPlan.Field, judged.Fielding!.Plan);
            Assert.InRange(judged.Fielding.TicksToBall, 35, 52);
            Assert.InRange(Vector2.Distance(new(judged.Fielding.SpotMeters.X, judged.Fielding.SpotMeters.Y), new(ball.X, ball.Y)), 0f, 0.9f);
            caught++;
        }

        output.WriteLine($"{kind}: {caught} caught in the air");
        Assert.True(caught >= 12, $"Only {caught} of 60 were caught in the air.");
    }

    [Fact]
    public void AMuffedPuntIsAnybodysAndTheKickersKeepOneTheyFallOn()
    {
        int kickers = 0, receivers = 0;
        for (ulong seed = 1; seed <= 90; seed++)
        {
            using var play = new LiveKickPlay(Start(KickKind.Punt, seed) with { Muff = true });
            KickFieldingSnapshot? muffed = null;
            while (!play.Complete)
            {
                play.Advance();
                if (muffed is null && play.Snapshot.Fielding is { MuffedBy: not null } now)
                {
                    muffed = now;
                    Assert.Null(play.Snapshot.Ball.Carrier);
                    Assert.Equal(now.Returner, now.MuffedBy);
                }
            }

            if (muffed is null)
            {
                continue;
            }

            if (play.KickingTeamRecovered)
            {
                kickers++;
            }
            else
            {
                receivers++;
            }
        }

        output.WriteLine($"muffs recovered by kickers {kickers}, receivers {receivers}");
        Assert.True(kickers > 0 && receivers > 0, $"kickers {kickers}, receivers {receivers}");
    }

    [Fact]
    public void ACrowdedReturnerSignalsBeforeTheBallIsThereAndTheBallIsDeadWhereHeCatchesIt()
    {
        int signaled = 0;
        for (ulong seed = 1; seed <= 60; seed++)
        {
            Tape tape = Play(Start(KickKind.Punt, seed) with { Muff = false });
            if (tape.Outcome.ResultKind != KickResultKind.FairCatch)
            {
                continue;
            }

            KickLiveSnapshot up = tape.Ticks.First(tick => tick.Fielding?.SignalTick is not null);
            Assert.True(up.Ball.InFlight);
            Assert.Equal(KickFieldingPlan.FairCatch, up.Fielding!.Plan);
            Assert.True(up.Fielding.TicksToBall >= 8);
            Assert.DoesNotContain(tape.Ticks, tick => tick.Phase == KickLivePhase.Return);
            Assert.Equal(0, tape.Outcome.ReturnYards);
            signaled++;
        }

        Assert.True(signaled >= 5, $"Only {signaled} fair catches.");
    }

    [Fact]
    public void AUserSignalsWithTheProtectBallButtonAndOnlyThen()
    {
        // A punt the computer would run back: the user waves for it instead.
        ulong seed = Enumerable.Range(1, 60).Select(value => (ulong)value).First(value =>
        {
            Tape tape = Play(Start(KickKind.Punt, value) with { Muff = false });
            return tape.Outcome.ResultKind == KickResultKind.Returned && !tape.Any(tick => tick.Fielding?.Plan == KickFieldingPlan.PickUp);
        });
        foreach (bool wave in new[] { true, false })
        {
            Tape tape = Play(Start(KickKind.Punt, seed) with { Muff = false }, (play, now) =>
            {
                if (now is { Phase: KickLivePhase.Flight, Fielding: { } fielding })
                {
                    PlayerSnapshot man = now.Players.Players.Single(player => player.PlayerId == fielding.Returner);
                    var to = new Vector2(fielding.SpotMeters.X - man.PositionMeters.X, fielding.SpotMeters.Y - man.PositionMeters.Y);
                    to = to.Length() > 0.3f ? Vector2.Normalize(to) : Vector2.Zero;
                    play.Submit(fielding.Returner, new MoveIntent(to.X, to.Y, Sprint: true),
                        wave ? new ContactIntent(ContactActionKind.ProtectBall) : default);
                }
            });
            Assert.Equal(wave, tape.Any(tick => tick.Fielding?.SignalTick is not null));
            Assert.Equal(wave, tape.Outcome.ResultKind == KickResultKind.FairCatch);
        }
    }

    [Fact]
    public void APuntPinnedDeepIsLetGoAndBouncesOnItsWay()
    {
        int letGo = 0, touchbacks = 0, bounced = 0;
        for (ulong seed = 1; seed <= 60; seed++)
        {
            Tape tape = Play(Start(KickKind.Punt, seed, power: 0.95f, ownYards: 48));
            if (!tape.Any(tick => tick.Fielding?.Plan == KickFieldingPlan.LetGo) || tape.Any(tick => tick.Ball.Carrier is not null))
            {
                continue;
            }

            letGo++;
            touchbacks += tape.Outcome.ResultKind == KickResultKind.Touchback20 ? 1 : 0;
            int ground = tape.Ticks.FindIndex(tick => tick is { Phase: KickLivePhase.Flight, Ball.InFlight: false });
            bounced += ground > 0 && tape.Ticks.Skip(ground).Any(tick => tick.Ball.VelocityMetersPerSecond.Z > 1f) ? 1 : 0;
        }

        output.WriteLine($"let go {letGo}, touchbacks {touchbacks}, bounced {bounced}");
        Assert.True(letGo >= 10 && touchbacks > 0 && bounced > 0, $"let go {letGo}, touchbacks {touchbacks}, bounced {bounced}");
    }

    [Fact]
    public void ReturnersUseTheMovesOfAnyBallCarrier()
    {
        var moves = new HashSet<ContactActionKind>();
        int beat = 0;
        for (ulong seed = 1; seed <= 60; seed++)
        {
            Tape tape = Play(Start(KickKind.Kickoff, seed, power: 0.8f));
            foreach (CarrierMoveSnapshot move in tape.Ticks.Select(tick => tick.Players.Contact?.CarrierMove).OfType<CarrierMoveSnapshot>())
            {
                moves.Add(move.Move);
                beat += move.Outcome is CarrierMoveOutcome.Evaded or CarrierMoveOutcome.Broke ? 1 : 0;
            }
        }

        moves.Remove(ContactActionKind.None);
        output.WriteLine($"moves: {string.Join(", ", moves)}; ticks after beating a man {beat}");
        Assert.True(moves.Count >= 3, string.Join(", ", moves));
        Assert.True(beat > 0);
    }

    [Fact]
    public void ABlockedPuntIsLiveAndCanBeTakenIn()
    {
        int blocked = 0, live = 0, advanced = 0;
        TeamDefinition protection = Tune(Home, fast: false);
        for (ulong seed = 1; seed <= 24; seed++)
        {
            // From men who only just get there to men who are there before he has let go of it.
            Tape tape = Play(Start(KickKind.Punt, seed) with
            {
                KickingTeamDefinition = protection, ReceivingTeamDefinition = Tune(Away, fast: true, speed: 8f + 0.25f * seed)
            });
            if (tape.Outcome.ResultKind != KickResultKind.Blocked || tape.Last.Phase == KickLivePhase.Dead && tape.Last.ElapsedTicks <= tape.Operation.DropTick)
            {
                continue;
            }

            blocked++;
            Assert.True(tape.Last.ElapsedTicks > 40);
            live += tape.Ticks.Count(tick => tick is { Phase: KickLivePhase.Flight, Ball: { InFlight: false, Carrier: null } }) > 5 ? 1 : 0;
            advanced += tape.Any(tick => tick.Phase == KickLivePhase.Return) ? 1 : 0;
        }

        output.WriteLine($"blocked {blocked}, live {live}, advanced {advanced}");
        Assert.True(blocked >= 4 && live > 0 && advanced > 0, $"blocked {blocked}, live {live}, advanced {advanced}");
    }

    [Fact]
    public void APuntFallsFreelyFromThePuntersHandsToHisFoot()
    {
        Tape tape = Play(Start(KickKind.Punt, 4) with { Snap = SnapKind.Clean });
        KickOperationSnapshot operation = tape.Operation;
        Assert.InRange(operation.StrikeTick - operation.DropTick, 12, 20);
        PlayerSnapshot Punter(KickLiveSnapshot at) => at.Players.Players.Single(player => player.PlayerId == operation.Kicker);
        KickLiveSnapshot held = tape.Ticks[operation.DropTick], struck = tape.Ticks[operation.StrikeTick];
        Assert.InRange(held.Ball.PositionMeters.Z, 1f, 1.25f);
        for (int tick = operation.DropTick + 2; tick < operation.StrikeTick; tick++)
        {
            float before = tape.Ticks[tick - 1].Ball.VelocityMetersPerSecond.Z, now = tape.Ticks[tick].Ball.VelocityMetersPerSecond.Z;
            Assert.Equal(-9.80665f / 60f, now - before, 3);
        }

        Assert.InRange(Vector3.Distance(tape.Ticks[operation.StrikeTick - 1].Ball.PositionMeters, struck.Ball.PositionMeters), 0f, 0.12f);
        Assert.InRange(struck.Ball.PositionMeters.X - Punter(struck).PositionMeters.X, 0.5f, 0.75f);
    }

    [Fact]
    public void APunterWhoIsReachedWithTheBallGoesDownWithIt()
    {
        TeamDefinition rush = Tune(Away, fast: true), protection = Tune(Home, fast: false);
        int tackled = 0;
        for (ulong seed = 1; seed <= 12; seed++)
        {
            Tape tape = Play(Start(KickKind.Punt, seed) with
            {
                KickingTeamDefinition = protection, ReceivingTeamDefinition = rush, Snap = SnapKind.Bobble
            });
            if (tape.Last.Operation!.BlockedBy is null || tape.Last.ElapsedTicks > tape.Operation.DropTick)
            {
                continue;
            }

            tackled++;
            Assert.Equal(KickResultKind.Blocked, tape.Outcome.ResultKind);
            Assert.Equal(0, tape.Outcome.ReturnYards);
            PlayerSnapshot punter = tape.Last.Players.Players.Single(player => player.PlayerId == tape.Operation.Kicker);
            Assert.Equal(punter.EntityId, tape.Last.Ball.Carrier);
            Assert.Equal(punter.PositionMeters.X, tape.Outcome.FinalSpotXMeters, 2);
        }

        Assert.True(tackled > 0);
    }

    [Fact]
    public void ALeftFootedKickerComesFromTheOtherSide()
    {
        foreach (KickKind kind in new[] { KickKind.Kickoff, KickKind.FieldGoal })
        {
            float right = Side(kind, left: false), left = Side(kind, left: true);
            Assert.True(right > 0.5f && left < -0.5f, $"{kind}: right-footed {right:F2}, left-footed {left:F2}");
        }

        static float Side(KickKind kind, bool left)
        {
            TeamDefinition team = Home with
            {
                Roster = [.. Home.Roster.Select(player => player.Kicker is null ? player : player with { LeftFooted = left })]
            };
            using var play = new LiveKickPlay(Start(kind, 5) with { KickingTeamDefinition = team });
            // Nobody lines up behind the kicker.
            return play.Snapshot.Players.Players.MinBy(player => player.PositionMeters.X)!.PositionMeters.Y;
        }
    }

    [Theory]
    [InlineData(KickKind.Punt)]
    [InlineData(KickKind.FieldGoal)]
    public void ABadSnapIsWhereItSaysItIsAndCostsTime(KickKind kind)
    {
        Tape clean = Play(Start(kind, 9) with { Snap = SnapKind.Clean });
        foreach (SnapKind snap in Enum.GetValues<SnapKind>().Where(value => value != SnapKind.Clean))
        {
            Tape bad = Play(Start(kind, 9) with { Snap = snap });
            Assert.Equal(snap, bad.Operation.Snap);
            Assert.True(bad.Operation.StrikeTick > clean.Operation.StrikeTick, $"{snap}: {bad.Operation.StrikeTick} v {clean.Operation.StrikeTick}");
            if (kind == KickKind.Punt && snap != SnapKind.Bobble)
            {
                Vector3 there = At(bad), normal = At(clean);
                Assert.True(Vector3.Distance(there, normal) > 0.4f, $"{snap} arrives where a clean one does.");
            }
        }

        static Vector3 At(Tape tape) => tape.Ticks.First(tick => tick.ElapsedTicks == 40).Ball.PositionMeters;
    }

    private static Tape Play(KickLiveStart start, Action<LiveKickPlay, KickLiveSnapshot>? drive = null)
    {
        using var play = new LiveKickPlay(start);
        var ticks = new List<KickLiveSnapshot> { play.Snapshot };
        while (!play.Complete)
        {
            drive?.Invoke(play, play.Snapshot);
            play.Advance();
            play.Snapshot.Validate();
            ticks.Add(play.Snapshot);
        }

        return new Tape(start, ticks, play.Outcome!);
    }

    private static KickLiveStart Start(KickKind kind, ulong seed, float? power = null, float ownYards = 35)
    {
        float line = ScrimmageSpots.WorldX(kind == KickKind.FieldGoal ? 75 : ownYards, 1);
        float spot = kind switch
        {
            KickKind.Punt => line - 14 * (float)FootballUnits.MetersPerYard,
            KickKind.FieldGoal => line - 7 * (float)FootballUnits.MetersPerYard,
            _ => line
        };
        KickIntent intent = kind switch
        {
            KickKind.Punt => new(kind, power ?? 0.86f, ((int)(seed % 5) - 2) * 0.04f, 0.92f),
            KickKind.FieldGoal => new(kind, 0.95f, 0, 0.6f),
            KickKind.OnsideKick => new(kind, 0.4f, 0, 0.15f),
            _ => new(kind, power ?? 0.84f, ((int)(seed % 5) - 2) * 0.05f, 0.76f)
        };
        return new KickLiveStart(new MatchId(1), kind, TeamSide.Home, Home, Away, 1, spot, line, intent, Rules, seed * 31 + 7, 1000)
        {
            SkilledMovement = true
        };
    }

    private static TeamDefinition Tune(TeamDefinition team, bool fast, float speed = 24f)
    {
        ImmutableArray<RosterPlayerDefinition> roster = [.. team.Roster.Select(player => player with
        {
            Physical = fast
                ? new PlayerPhysicalProperties(88, speed, speed + 2f, 60f, 60f, 8f)
                : new PlayerPhysicalProperties(108, 3f, 3.5f, 2f, 2f, 2f),
            Contact = player.Contact with { BlockTechnique = 0.05f, Strength = 0.1f, ShedTechnique = 0.95f }
        })];
        return team with { Roster = roster };
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Teams;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlay;

/// <summary>The snap, the pump fake, the throwaway and the throw on the run, all of which only a skilled play has.</summary>
public sealed class QuarterbackPlayTests
{
    [Fact]
    public void ASnapIsAPureFunctionOfThePlayAndNearlyAlwaysClean()
    {
        PlayOptions gun = Options("shotgun-slants", 0);
        int poor = 0;
        for (ulong seed = 0; seed < 5000; seed++)
        {
            SnapResult snap = SnapExchange.For(gun with { Seed = seed });
            Assert.Equal(snap, SnapExchange.For(gun with { Seed = seed }));
            Assert.True(snap.ReadyTick >= snap.ArrivalTick);
            poor += snap.Kind == SnapKind.Clean ? 0 : 1;
        }

        Assert.InRange(poor / 5000f, 0.025f, 0.055f);
        Assert.Equal(0, SnapExchange.For(gun with { SkilledMovement = false }).ReadyTick);
        Assert.Equal(SnapKind.Low, SnapExchange.For(gun with { Snap = SnapKind.Low }).Kind);
        // Under center it is put in his hands; it can be bobbled but not thrown over his head.
        Assert.Equal(SnapKind.Bobble, SnapExchange.For(Options("singleback-curl-flat", 1) with { Snap = SnapKind.High }).Kind);
        Assert.Throws<ArgumentOutOfRangeException>(() => (gun with { Snap = (SnapKind)99 }).Validate());
        Assert.DoesNotContain("\"snap\"", JsonSerializer.Serialize(gun), StringComparison.Ordinal);
    }

    [Fact]
    public void NothingLeavesHisHandsBeforeTheSnapGetsThere()
    {
        PlayOptions options = Options("shotgun-smash", 11) with { Snap = SnapKind.Bobble, ScriptedQuarterback = false };
        SnapResult snap = SnapExchange.For(options);
        using MatchRunner runner = PlayDrill.Create(options);
        var pad = new Pad(runner);
        Assert.True(pad.Submit(new BallIntent(BallActionKind.Pass, new PlayerId(3), PassStyle.Bullet)));
        int released = -1;
        for (int tick = 1; tick < 120 && released < 0; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            released = step.Events.Any(static e => e.Kind == SimulationEventKind.PassReleased) ? tick : -1;
        }

        Assert.InRange(released, snap.ReadyTick + 6, snap.ReadyTick + 20);
    }

    [Fact]
    public void ARusherWhoMissesThePasserIsByHim()
    {
        int seen = 0;
        // He has his back to the blitz until the fake is over, so somebody gets there about one time in eight.
        for (ulong seed = 0; seed < 80 && seen < 2; seed++)
        {
            using MatchRunner runner = PlayDrill.Create(Options("strong-i-play-action-post", seed) with { Defense = Load("cover1-blitz.defense.json") });
            PlayerId? missed = null;
            for (int tick = 0, since = 0; tick < 420; tick++)
            {
                StepResult step = runner.AdvanceOneTick();
                if (missed is { } rusher)
                {
                    Assert.DoesNotContain(step.Events, fact => fact.Kind == SimulationEventKind.TackleAttempted && fact.PlayerId == rusher);
                    if (++since == 20)
                    {
                        seen++;
                        break;
                    }
                }
                else if (step.Snapshot.Passing!.Ball.Owner == PlayDrill.QuarterbackId &&
                    step.Events.FirstOrDefault(static fact => fact.Kind == SimulationEventKind.TackleMissed) is { } miss)
                {
                    missed = miss.PlayerId;
                    Assert.Equal(ContactStatus.Stumbled, step.Snapshot.Contact!.Players[miss.PlayerId.Value - 1].Status);
                }
            }
        }

        Assert.Equal(2, seen);
    }

    [Fact]
    public void APumpFakeKeepsTheBallAndCannotBeRepeatedAtOnce()
    {
        PlayOptions options = Options("shotgun-smash", 12) with { ScriptedQuarterback = false };
        using MatchRunner runner = PlayDrill.Create(options);
        var pad = new Pad(runner);
        for (int tick = 0; tick < 30; tick++)
        {
            runner.AdvanceOneTick();
        }

        Assert.True(pad.Submit(BallIntent.PumpFake));
        StepResult began = runner.AdvanceOneTick();
        Assert.Contains(began.Events, static e => e.Kind == SimulationEventKind.PumpFaked);
        Assert.Equal(BallPhase.Preparing, began.Snapshot.Passing!.Ball.Phase);
        for (int tick = 0; tick < 20; tick++)
        {
            Assert.False(pad.Submit(BallIntent.PumpFake));
            StepResult step = runner.AdvanceOneTick();
            Assert.DoesNotContain(step.Events, static e => e.Kind is SimulationEventKind.PassReleased or SimulationEventKind.PumpFaked or SimulationEventKind.PassPreparing);
            Assert.Equal(PlayDrill.QuarterbackId, step.Snapshot.Passing!.Ball.Owner);
        }

        Assert.Equal(BallPhase.Possessed, runner.Snapshot.Passing!.Ball.Phase);
        // It was shown, not thrown: he may still throw the one forward pass he has.
        Assert.True(pad.Submit(new BallIntent(BallActionKind.Pass, new PlayerId(3), PassStyle.Bullet)));
        Assert.Contains(runner.AdvanceOneTick().Events, static e => e.Kind == SimulationEventKind.PassPreparing);
    }

    [Fact]
    public void WithoutTheOptionAPumpFakeIsRefused()
    {
        using MatchRunner runner = PlayDrill.Create(Options("shotgun-smash", 12) with { ScriptedQuarterback = false, SkilledMovement = false });
        for (int tick = 0; tick < 30; tick++)
        {
            runner.AdvanceOneTick();
        }

        Assert.False(new Pad(runner).Submit(BallIntent.PumpFake));
        StepResult step = runner.AdvanceOneTick();
        Assert.DoesNotContain(step.Events, static e => e.Kind == SimulationEventKind.PumpFaked);
        Assert.Equal(BallPhase.Possessed, step.Snapshot.Passing!.Ball.Phase);
        Assert.True(BallIntent.PumpFake == new BallIntent(BallActionKind.PumpFake));
    }

    [Fact]
    public void ComputerQuarterbacksPumpThrowItAwayAndThrowOnTheRunAndThePlayRepeats()
    {
        (int pumps, int thrownAway, int moving, int passes) = (0, 0, 0, 0);
        string[] calls = ["shotgun-verticals", "pistol-boot-flood", "shotgun-levels", "singleback-pa-boot", "shotgun-mesh", "pistol-offset-boot-corner"];
        var lines = new System.Collections.Concurrent.ConcurrentBag<(int, int, int, int)>();
        Parallel.For(0, 360, number =>
        {
            (int pump, int away, int run, int thrown) = (0, 0, 0, 0);
            PlayOptions options = Options(calls[number % calls.Length], 900 + (ulong)number);
            using MatchRunner runner = PlayDrill.Create(options);
            for (int tick = 0; tick < 700; tick++)
            {
                StepResult step = runner.AdvanceOneTick();
                foreach (SimulationEvent fact in step.Events)
                {
                    if (fact.Kind == SimulationEventKind.PumpFaked)
                    {
                        pump++;
                    }
                    else if (fact.Kind == SimulationEventKind.PassReleased)
                    {
                        thrown++;
                        run += step.Snapshot.Players[0].VelocityMetersPerSecond.Length() > 2f ? 1 : 0;
                        away += step.Snapshot.Passing!.Diagnostics.Target is null ? 1 : 0;
                    }
                }

                if (step.Snapshot.Contact!.Diagnostics?.RepState == ContactRepState.Ended)
                {
                    break;
                }
            }

            Assert.InRange(pump, 0, 1);
            if (number < 4)
            {
                using MatchRunner again = PlayDrill.Create(options);
                while (again.Snapshot.Tick.Value < runner.Snapshot.Tick.Value)
                {
                    again.AdvanceOneTick();
                }

                Assert.Equal(runner.ComputeStateHash(), again.ComputeStateHash());
            }

            lines.Add((pump, away, run, thrown));
        });
        foreach ((int pump, int away, int run, int thrown) in lines)
        {
            (pumps, thrownAway, moving, passes) = (pumps + pump, thrownAway + away, moving + run, passes + thrown);
        }

        Assert.InRange(pumps, 10, 80);
        Assert.InRange(thrownAway, 1, passes / 6);
        Assert.InRange(moving, passes / 10, passes);
    }

    [Fact]
    public void HandednessIsOptionalInATeamDocumentAndSurvivesTheRoundTrip()
    {
        TeamCatalog teams = TeamCatalog.LoadDefaultTeams();
        RosterPlayerDefinition[] everyone = [.. teams.Teams.SelectMany(static team => team.Roster)];

        Assert.Contains(everyone, static player => player is { PrimaryRole: PositionRole.Quarterback, DepthOrder: 1, LeftHanded: true });
        Assert.Contains(everyone, static player => player is { Kicker: not null, LeftFooted: true });
        string plain = JsonSerializer.Serialize(everyone.First(static player => !player.LeftHanded && !player.LeftFooted));
        Assert.DoesNotContain("Left", plain, StringComparison.OrdinalIgnoreCase);
        RosterPlayerDefinition lefty = everyone.First(static player => player.LeftHanded);
        Assert.True(JsonSerializer.Deserialize<RosterPlayerDefinition>(JsonSerializer.Serialize(lefty))!.LeftHanded);
    }

    /// <summary>A player's controller: one command for the next tick at a time.</summary>
    private sealed class Pad(MatchRunner runner)
    {
        private long _sequence;

        public bool Submit(BallIntent ball) => runner.Submit(PlayDrill.Controller, new CommandEnvelope(ContractVersion.Current, runner.Metadata.MatchId,
            PlayDrill.Controller, ++_sequence, new SimulationTick(runner.Snapshot.Tick.Value + 1), PlayDrill.QuarterbackId, default, ball)).IsScheduled;
    }

    private static PlayOptions Options(string offense, ulong seed) => new(
        Load(offense + ".offense.json"), Load("cover3.defense.json"), CoverageShell.Cover3, seed, true, null, false, -20f, 1, true)
    { SkilledMovement = true };

    private static PlayDefinition Load(string file) => PlaybookLoader.LoadFile(Path.Combine(
        ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays", file));
}

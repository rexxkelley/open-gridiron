// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.Rules;
using Xunit;

namespace OpenGridiron.Tests.ContactIntegration;

public sealed class TippedPassScenarios
{
    private const int Lineman = 12;
    private const int DefensiveCatcher = 19;
    private const int OffensiveCatcher = 3;
    private static readonly Vector2 Field = new((float)FieldDimensions.Reference.EndLineXMeters,
        (float)FieldDimensions.Reference.SidelineYMeters);

    [Theory]
    [InlineData(DefensiveCatcher, false, SimulationEventKind.Interception)]
    [InlineData(OffensiveCatcher, false, SimulationEventKind.CatchCompleted)]
    [InlineData(OffensiveCatcher, true, SimulationEventKind.BallGrounded)]
    public void LineTipRemainsLiveForEitherTeamUntilTheWhistle(int catcher, bool drop, SimulationEventKind outcome)
    {
        var (history, events) = Run(seed: 6, catcher, drop);
        var (replay, repeatedEvents) = Run(seed: 6, catcher, drop);
        Assert.Equal(events, repeatedEvents);
        Assert.Equal(history.Select(frame => frame.Passing), replay.Select(frame => frame.Passing));

        SimulationEvent tip = Assert.Single(events, fact => fact.Kind == SimulationEventKind.PassDefended);
        Assert.Equal(PositionRole.End, RulesFixture.Defense.Slots[Lineman - 12].Role);
        Assert.Equal(new PlayerId(Lineman), tip.PlayerId);
        SimulationEvent resolution = Assert.Single(events, fact => fact.Kind == outcome);
        Assert.True(tip.Tick.Value < resolution.Tick.Value);
        MatchSnapshot atTip = history.Single(frame => frame.Tick == tip.Tick);
        PassingSnapshot tippedPass = atTip.Passing!;
        Assert.Equal(BallPhase.InFlight, tippedPass.Ball.Phase);
        Assert.Equal(PassOutcome.None, tippedPass.Diagnostics.Outcome);
        Assert.Null(tippedPass.Ball.Owner);
        Assert.Equal(new SimulationTick(1), tippedPass.PhaseStartedTick);
        Assert.InRange(tippedPass.Ball.VelocityMetersPerSecond.Length(), 0.1f,
            tippedPass.Diagnostics.ReleaseVelocityMetersPerSecond.Length());
        Assert.NotEqual(tippedPass.Diagnostics.ReleaseVelocityMetersPerSecond, tippedPass.Ball.VelocityMetersPerSecond);
        Assert.All(history.Where(frame => frame.Tick.Value >= tip.Tick.Value && frame.Tick.Value < resolution.Tick.Value),
            frame =>
            {
                Assert.Equal(BallPhase.InFlight, frame.Passing!.Ball.Phase);
                Assert.Equal(PassOutcome.None, frame.Passing.Diagnostics.Outcome);
                Assert.Null(frame.Passing.Ball.Owner);
            });

        if (drop)
        {
            Assert.Contains(events, fact => fact.Kind == SimulationEventKind.CatchFailed && fact.PlayerId.Value == catcher &&
                fact.Tick.Value > tip.Tick.Value && fact.Tick.Value < resolution.Tick.Value);
            SimulationEvent whistle = Assert.Single(events, fact => fact.Kind == SimulationEventKind.PracticeRepEnded);
            Assert.Equal(resolution.Tick, whistle.Tick);
            Assert.True(resolution.Ordinal < whistle.Ordinal);
            Assert.DoesNotContain(events, fact => fact.Kind is SimulationEventKind.PossessionAcquired or SimulationEventKind.BallRecovered);
            Assert.Null(history[^1].Passing!.Ball.Owner);
            Assert.Equal(BallPhase.Dead, history[^1].Passing!.Ball.Phase);
            Assert.Equal(PassOutcome.Dropped, history[^1].Passing!.Diagnostics.Outcome);
            PlayRuling ruling = PlayOfficiating.Rule(history, events, RulesetCatalog.Pro2025,
                RulesFixture.Down(), TeamSide.Home, RulesFixture.Clock());
            Assert.Equal(PlayOutcomeKind.IncompletePass, ruling.OutcomeKind);
            return;
        }

        SimulationEvent acquired = Assert.Single(events, fact => fact.Kind == SimulationEventKind.PossessionAcquired);
        Assert.Equal(new PlayerId(catcher), resolution.PlayerId);
        Assert.Equal(resolution.PlayerId, acquired.PlayerId);
        Assert.Equal(resolution.Tick, acquired.Tick);
        Assert.True(resolution.Ordinal < acquired.Ordinal);
        Assert.All(history.Where(frame => frame.Tick.Value >= acquired.Tick.Value), frame =>
        {
            Assert.Equal(BallPhase.Possessed, frame.Passing!.Ball.Phase);
            Assert.Equal(acquired.PlayerId, frame.Passing.Ball.Owner);
            Assert.Single(frame.Players, player => player.PlayerId == frame.Passing.Ball.Owner);
        });

        if (outcome == SimulationEventKind.Interception)
        {
            float catchX = history.Single(frame => frame.Tick == acquired.Tick).Players[catcher - 1].PositionMeters.X;
            Assert.True(history[^1].Players[catcher - 1].PositionMeters.X < catchX - 1f);
        }
    }

    private static (List<MatchSnapshot> History, List<SimulationEvent> Events) Run(ulong seed, int catcher, bool drop)
    {
        PlayerInitialization[] roster = Enumerable.Range(1, 22).Select(id =>
        {
            float x = id == Lineman ? 0.45f : id == catcher ? 1.55f : -12f + 2f * id;
            float y = id == Lineman || id == catcher ? 0f : id < Lineman ? -12f : 12f;
            PlayerSnapshot pose = RulesFixture.Player(id, id < Lineman ? 1 : 2, x, y);
            return new PlayerInitialization(new PlayerSnapshot(pose.EntityId, pose.PlayerId, pose.TeamId,
                pose.PositionMeters, Vector3.Zero, Math.PI - 0.0001), new PlayerPhysicalProperties(100, 6, 8, 5, 6, 7), null);
        }).ToArray();
        CatchAttributes[] skills = roster.Select(player => player.Pose.PlayerId.Value == catcher && drop
            ? CatchAttributes.Reference with { Hands = 0f } : CatchAttributes.Reference).ToArray();
        var runtime = new ContactRuntime(ContactDrill.Resolve(new ContactOptions(ContactDrillKind.CarrierContact,
            Seed: seed)), roster, Field, 60, playOffense: RulesFixture.Offense,
            fieldBounds: Field, catchSkills: skills, scrimmage: new ScrimmageFrame(0, 1));
        ContactState initial = runtime.Initialize();
        Vector3 release = new(0, 0, 1.6f);
        Vector3 velocity = new(17, 0, 0);
        PassDiagnostics pass = RulesFixture.Pass(new PlayerId(OffensiveCatcher)) with
        {
            ReleasePositionMeters = release,
            ReleaseVelocityMetersPerSecond = velocity
        };
        // Start at release so the seed and geometry exercise the actual catch and deflection sweeps.
        ContactState state = initial with
        {
            Ball = initial.Ball with
            {
                Phase = BallPhase.InFlight,
                Owner = null,
                PositionMeters = release,
                VelocityMetersPerSecond = velocity
            },
            PhaseStartedTick = new SimulationTick(1),
            ReleasedTick = 1,
            PassDiag = pass
        };
        PlayerSnapshot[] players = roster.Select(player => player.Pose).ToArray();
        var events = new List<SimulationEvent> { RulesFixture.Event(1, SimulationEventKind.PassReleased, 1) };
        List<MatchSnapshot> history = [Frame(1)];
        var contactIntents = new ContactIntent[roster.Length];
        for (int tick = 2; tick <= 120 && state.RepEndTick < 0; tick++)
        {
            if (state.TipCooldownPlayerSlot >= 0)
            {
                DriveBackfield(Lineman - 1);
            }

            if (state.Ball.Owner is { Value: DefensiveCatcher })
            {
                DriveBackfield(DefensiveCatcher - 1);
            }

            var facts = new List<SimulationEvent>();
            state = runtime.Advance(state, history[^1], players, new SimulationTick(tick), default, contactIntents, facts);
            history.Add(Frame(tick));
            events.AddRange(facts);
        }

        return (history, events);

        void DriveBackfield(int slot) => players[slot] = PlayerLocomotion.Advance(players[slot], new MoveIntent(-1, 0, true),
            roster[slot].PhysicalProperties, 1f / 60f, Field);

        MatchSnapshot Frame(long tick) => new(new MatchId(1), new SimulationTick(tick), players,
            new PassingSnapshot(state.Ball, state.PhaseStartedTick, state.PassDiag), state.Projection);
    }
}

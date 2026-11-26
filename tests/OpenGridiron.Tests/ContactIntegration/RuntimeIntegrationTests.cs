// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.ContactIntegration;

/// <summary>
/// Runtime-level integration tests for the M3 contact pipeline: committed contact displacement, downed-state
/// monotonicity, engagement lifecycle, command gating and state ownership. These cover the integration
/// defects found in independent review rather than the isolated module math.
/// </summary>
public sealed class RuntimeIntegrationTests
{
    private static readonly Vector2 Bounds = new(60, 30);

    [Fact]
    public void OverlappingSpawnedBodiesSeparateInTheCommittedSnapshot()
    {
        // Two bodies spawned nearly coincident must be pushed apart by the passive solver, and the
        // separated positions must be the ones the runtime commits.
        PlayerInitialization[] roster =
        [
            Player(1, new Vector3(0, 0, 0), new TeamId(1)),
            Player(2, new Vector3(0.05f, 0, 0), new TeamId(2))
        ];
        var runtime = new ContactRuntime(ContactDrill.Resolve(new ContactOptions(
            ContactDrillKind.OpenFieldTackle, Seed: 3)), roster, Bounds, 60);
        ContactState state = runtime.Initialize();
        var players = roster.Select(static player => player.Pose).ToArray();
        var events = new List<SimulationEvent>();
        var intents = new MoveIntent[roster.Length];
        var contactIntents = new ContactIntent[roster.Length];
        var commanded = new bool[roster.Length];
        MatchSnapshot previous = Snapshot(players);
        float initialDistance = Vector3.Distance(players[0].PositionMeters, players[1].PositionMeters);
        for (int tick = 1; tick <= 20; tick++)
        {
            state = runtime.PlanMovement(state, previous, intents, contactIntents, commanded);
            float step = 1f / 60;
            for (int slot = 0; slot < players.Length; slot++)
            {
                players[slot] = PlayerLocomotion.Advance(players[slot], intents[slot],
                    roster[slot].PhysicalProperties, step, Bounds);
            }

            state = runtime.Advance(state, previous, players, new SimulationTick(tick), default, contactIntents, events);
            previous = Snapshot(players);
        }

        float separated = Vector3.Distance(players[0].PositionMeters, players[1].PositionMeters);
        Assert.True(separated > initialDistance + 0.25f,
            $"Committed bodies did not separate: {initialDistance:F3} -> {separated:F3} m.");
        Assert.All(players, static player => Assert.True(float.IsFinite(player.PositionMeters.X)));
    }

    [Fact]
    public void SimultaneousTacklersNeverUndownACarrier()
    {
        // Two defenders in contact with the carrier resolve in manifold order. Whenever any attempt
        // completes, the committed status must stay Downed and exactly one down event must fire.
        int completedReps = 0;
        for (ulong seed = 0; seed < 200; seed++)
        {
            // Both defenders start in front of the carrier's facing (bearings about +-51 degrees) and drive
            // through him, so either can be the first or the second simultaneous tackler.
            PlayerInitialization[] roster =
            [
                Player(1, new Vector3(0, 0, 0), new TeamId(1), heading: 0),
                Player(2, new Vector3(0.45f, 0.55f, 0), new TeamId(2), VelocityToward(0.45f, 0.55f, 5.5f),
                    Math.Atan2(-0.55f, -0.45f)),
                Player(3, new Vector3(-0.45f, 0.55f, 0), new TeamId(2), VelocityToward(-0.45f, 0.55f, 5.5f),
                    Math.Atan2(-0.55f, 0.45f))
            ];
            var runtime = new ContactRuntime(ContactDrill.Resolve(new ContactOptions(
                ContactDrillKind.CarrierContact, Seed: seed)), roster, Bounds, 60);
            ContactState state = runtime.Initialize();
            var players = roster.Select(static player => player.Pose).ToArray();
            var events = new List<SimulationEvent>();
            var intents = new MoveIntent[roster.Length];
            var contactIntents = new ContactIntent[roster.Length];
            var commanded = new bool[roster.Length];
            contactIntents[1] = ContactIntent.Tackle();
            contactIntents[2] = ContactIntent.Tackle();
            MatchSnapshot previous = Snapshot(players);
            for (int tick = 1; tick <= 40; tick++)
            {
                state = runtime.Advance(state, previous, players, new SimulationTick(tick), default, contactIntents,
                    events);
                previous = Snapshot(players);
                if (state.RepEndTick >= 0)
                {
                    break;
                }
            }

            int downs = events.Count(static fact => fact.Kind == SimulationEventKind.CarrierDowned);
            bool downed = state.Statuses[0] == ContactStatus.Downed;
            if (downs > 0)
            {
                completedReps++;
                Assert.True(downed, $"Seed {seed}: a down event fired without a committed downed status.");
                Assert.Equal(1, downs);
                Assert.Equal(ContactRepState.Ended, state.Projection.Diagnostics!.Value.RepState);
            }

            Assert.True(downs <= 1);
        }

        Assert.True(completedReps > 0, "The two-tackler probe never produced a completed tackle.");
    }

    [Fact]
    public void FumbleWhileEngagedDoesNotRetireTheRunner()
    {
        // Full-speed low-security reps force mid-contact strips while blockers are engaged. The batch must
        // actually produce fumbles and every rep must survive them without retiring the runner.
        int fumbles = 0;
        int repEnds = 0;
        for (ulong seed = 1; seed <= 40; seed++)
        {
            using MatchRunner runner = ContactDrill.Create(new ContactOptions(
                ContactDrillKind.CarrierContact, Seed: seed, Defenders: 3, Blockers: 1,
                CarrierStartSpeedFactor: 1f,
                Carrier: ContactProfiles.RunningBack with { BallSecurity = 0f }));
            for (int tick = 0; tick < 400; tick++)
            {
                StepResult step = runner.AdvanceOneTick();
                fumbles += step.Events.Count(static fact => fact.Kind == SimulationEventKind.FumbleForced);
                repEnds += step.Events.Count(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded);
                if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
                {
                    break;
                }
            }
        }

        Assert.True(fumbles > 0, "The engaged-fumble probe forced no fumbles; the crash path was not exercised.");
        Assert.Equal(40, repEnds);
    }

    [Fact]
    public void ShedPairsStayDisengagedThroughTheCooldown()
    {
        using MatchRunner runner = ContactDrill.Create(new ContactOptions(
            ContactDrillKind.LineBattle, Seed: 42, Defenders: 1, Blockers: 1,
            Blocker: ContactProfiles.OffensiveLineman with { BlockTechnique = 0.35f, Strength = 0.45f },
            Defender: ContactProfiles.DefensiveLineman with { ShedTechnique = 0.96f }));
        int sheds = 0;
        long lastShedTick = -1000;
        int minimumGap = int.MaxValue;
        int engagementEvents = 0;
        for (int tick = 1; tick <= 600; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            if (step.Events.Any(static fact => fact.Kind == SimulationEventKind.BlockShed))
            {
                sheds++;
                lastShedTick = tick;
            }

            if (step.Events.Any(static fact => fact.Kind == SimulationEventKind.ContactEngaged))
            {
                engagementEvents++;
                if (lastShedTick >= 0 && tick - lastShedTick < minimumGap)
                {
                    minimumGap = (int)(tick - lastShedTick);
                }
            }
        }

        Assert.True(sheds > 0, "The line battle never produced a shed.");
        Assert.True(engagementEvents > 0, "The line battle never re-engaged after a shed.");
        Assert.True(minimumGap >= 25,
            $"A shed pair re-engaged after {minimumGap} ticks, inside the 30-tick cooldown window.");
    }

    [Fact]
    public void ContactCommandsAreValidatedAgainstTeamsAndPhases()
    {
        using MatchRunner line = ContactDrill.Create(new ContactOptions(
            ContactDrillKind.LineBattle, Seed: 42, Defenders: 1, Blockers: 1));
        // Player 2 is the team-1 blocker; a tackle against the team-1 quarterback is illegal.
        CommandReceipt teammateTackle = Submit(line, playerId: 2, controllerId: 2, ContactIntent.Tackle());
        Assert.Equal(CommandRejection.DisallowedPhase, teammateTackle.Rejection);

        using MatchRunner contested = ContactDrill.Create(new ContactOptions(
            ContactDrillKind.ContestedPassing, Seed: 42, Defenders: 1));
        // The controlled contested quarterback may throw through the contact drill's own runtime.
        CommandReceipt pass = Submit(contested, playerId: 1, controllerId: 1, default,
            new BallIntent(BallActionKind.Pass, new PlayerId(2)));
        Assert.True(pass.IsScheduled, $"Contested pass was rejected: {pass.Rejection}.");
        StepResult thrown = contested.AdvanceOneTick();
        Assert.Contains(thrown.Events, static fact => fact.Kind == SimulationEventKind.PassPreparing);
    }

    [Fact]
    public void CommittedBallMatchesTheOwnerHandAfterACatch()
    {
        // Scan seeds until a receiver catch or interception commits, then verify the published ball sits at
        // the owner's hand rather than a discarded pre-contact pose.
        for (ulong seed = 1; seed <= 160; seed++)
        {
            using MatchRunner runner = ContactDrill.Create(new ContactOptions(
                ContactDrillKind.ContestedPassing, Seed: seed, Defenders: 1));
            bool caught = false;
            for (int tick = 0; tick < 400; tick++)
            {
                StepResult step = runner.AdvanceOneTick();
                if (step.Events.Any(static fact =>
                    fact.Kind is SimulationEventKind.CatchCompleted or SimulationEventKind.Interception))
                {
                    caught = true;
                }

                BallSnapshot ball = step.Snapshot.Passing!.Ball;
                if (caught && ball.Phase == BallPhase.Possessed && ball.Owner is { } owner)
                {
                    PlayerSnapshot holder = step.Snapshot.Players[owner.Value - 1];
                    float gap = Vector3.Distance(ball.PositionMeters, Possession.Hand(holder, 1.85f));
                    Assert.True(gap < 0.45f, $"Committed ball is {gap:F2} m away from the owner's hand.");
                    return;
                }

                if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
                {
                    break;
                }
            }
        }

        Assert.Fail("No seeded contested repetition produced a committed catch or interception.");
    }

    private static PlayerInitialization Player(int id, Vector3 position, TeamId team,
        Vector3? velocity = null, double heading = 0) => new(
        new PlayerSnapshot(new EntityId(id), new PlayerId(id), team, position, velocity ?? Vector3.Zero, heading),
        new PlayerPhysicalProperties(100, 6, 8, 5, 6, 7), null);

    private static Vector3 VelocityToward(float x, float y, float speed)
    {
        var planar = new Vector2(-x, -y);
        float length = planar.Length();
        return length < 1e-4f ? Vector3.Zero : new Vector3(planar.X / length * speed, planar.Y / length * speed, 0);
    }

    private static MatchSnapshot Snapshot(PlayerSnapshot[] players) =>
        new(new MatchId(1), default, players);

    private static CommandReceipt Submit(MatchRunner runner, int playerId, int controllerId,
        ContactIntent contact, BallIntent ball = default)
    {
        var controller = new ControllerId(controllerId);
        var command = new CommandEnvelope(ContractVersion.Current, runner.Metadata.MatchId, controller,
            runner.Snapshot.Tick.Value + 1, new SimulationTick(runner.Snapshot.Tick.Value + 1),
            new PlayerId(playerId), default, ball, contact);
        return runner.Submit(controller, command);
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.ContactIntegration;

/// <summary>
/// D-044 fix 3: in scrimmage the contact that downs a runner is still evaluated for a strip. If the ball comes
/// loose before or at the same contact that downs him it is a fumble and the ball stays live; a same-tick tie
/// resolves strip-first. Before the fix scrimmage skipped the strip roll on the down tick entirely.
/// </summary>
public sealed class DownTickStripTests
{
    private static readonly Vector2 Bounds = new(60, 30);

    [Fact]
    public void ScrimmageDownTickStripIsStripFirstAndKeepsTheBallLive()
    {
        int strips = 0;
        int downs = 0;
        for (ulong seed = 0; seed < 200; seed++)
        {
            ContactRuntime runtime = Scrimmage(seed);
            ContactState state = runtime.Initialize();
            PlayerSnapshot[] players = [.. Roster().Select(static player => player.Pose)];
            var contactIntents = new ContactIntent[players.Length];
            contactIntents[1] = ContactIntent.Tackle();
            contactIntents[2] = ContactIntent.Tackle();
            MatchSnapshot previous = new(new MatchId(1), default, players);
            for (int tick = 1; tick <= 40 && state.RepEndTick < 0; tick++)
            {
                var events = new List<SimulationEvent>();
                bool wasHeld = state.Ball.Owner is not null;
                state = runtime.Advance(state, previous, players, new SimulationTick(tick), default, contactIntents,
                    events);
                previous = new MatchSnapshot(new MatchId(1), new SimulationTick(tick), [.. players]);
                downs += events.Count(static fact => fact.Kind == SimulationEventKind.CarrierDowned);
                // A tackle strip is only rolled on the contact that downs the runner.
                if (!wasHeld || !events.Exists(static fact => fact.Kind == SimulationEventKind.FumbleForced) ||
                    state.Projection.Diagnostics!.Value.LastFumbleReason != FumbleReason.TackleStrip)
                {
                    continue;
                }

                // The ball came out on the downing contact: strip first, the ball stays live and the runner is
                // grounded but not down (a downed status is only valid on a dead ball).
                strips++;
                Assert.DoesNotContain(events, static fact => fact.Kind == SimulationEventKind.CarrierDowned);
                Assert.DoesNotContain(events, static fact => fact.Kind == SimulationEventKind.PracticeRepEnded);
                Assert.Equal(ContactRepState.Live, state.Projection.Diagnostics!.Value.RepState);
                Assert.Equal(BallPhase.Loose, state.Ball.Phase);
                Assert.Null(state.Ball.Owner);
                Assert.Equal(ContactStatus.Stumbled, state.Statuses[0]);
                _ = new MatchSnapshot(new MatchId(1), new SimulationTick(tick), [.. players], null, state.Projection);
                break;
            }
        }

        Assert.True(downs > 0, "The probe never downed the runner.");
        Assert.True(strips > 0, "No scrimmage down-tick strip was evaluated across 200 seeds.");
    }

    [Fact]
    public void PreparingQuarterbackStripSackIsStripFirstAndKeepsTheBallLive()
    {
        // D-058(d): a hit that downs or wraps a quarterback during BallPhase.Preparing must still evaluate
        // Fumbles.EvaluateThrowHit strip-first instead of aborting Preparing before the strip check.
        int stripSacks = 0;
        int sacks = 0;
        var pass = new BallIntent(BallActionKind.Pass, null, PassStyle.Bullet, TargetMeters: new Vector3(10f, 0f, 1.5f));
        for (ulong seed = 0; seed < 200; seed++)
        {
            PlayerInitialization[] initialRoster =
            [
                Player(1, new Vector3(0, 0, 0), new TeamId(1), Vector3.Zero, heading: 0),
                Player(2, new Vector3(3.0f, 0.55f, 0), new TeamId(2), VelocityToward(0.45f, 0.55f, 6.5f),
                    Math.Atan2(-0.55f, -0.45f)),
                Player(3, new Vector3(3.0f, -0.55f, 0), new TeamId(2), VelocityToward(0.45f, -0.55f, 6.5f),
                    Math.Atan2(0.55f, -0.45f))
            ];
            ContactRuntime runtime = Scrimmage(seed, initialRoster,
                ContactProfiles.Quarterback with { BallSecurity = 0f, ContactStability = 0f });
            ContactState state = runtime.Initialize();
            PlayerSnapshot[] players = [.. initialRoster.Select(static player => player.Pose)];
            var contactIntents = new ContactIntent[players.Length];
            contactIntents[1] = ContactIntent.Tackle();
            contactIntents[2] = ContactIntent.Tackle();
            MatchSnapshot previous = new(new MatchId(1), default, players);

            // Tick 1: start throw preparation while rushers are outside contact radius.
            var tick1Events = new List<SimulationEvent>();
            state = runtime.Advance(state, previous, players, new SimulationTick(1), pass, contactIntents, tick1Events);
            Assert.Equal(BallPhase.Preparing, state.Ball.Phase);
            previous = new MatchSnapshot(new MatchId(1), new SimulationTick(1), [.. players]);

            // Tick 2: rushers slam into the preparing QB.
            players[1] = AtPosition(players[1], new Vector3(0.45f, 0.55f, 0));
            players[2] = AtPosition(players[2], new Vector3(0.45f, -0.55f, 0));
            for (int tick = 2; tick <= 15 && state.RepEndTick < 0; tick++)
            {
                var events = new List<SimulationEvent>();
                bool wasPreparing = state.Ball.Phase == BallPhase.Preparing;
                state = runtime.Advance(state, previous, players, new SimulationTick(tick), default, contactIntents,
                    events);
                previous = new MatchSnapshot(new MatchId(1), new SimulationTick(tick), [.. players]);
                sacks += events.Count(static fact => fact.Kind == SimulationEventKind.CarrierDowned);
                if (wasPreparing && events.Exists(static fact => fact.Kind == SimulationEventKind.FumbleForced) &&
                    state.Projection.Diagnostics!.Value.LastFumbleReason == FumbleReason.HitWhilePreparing)
                {
                    stripSacks++;
                    Assert.DoesNotContain(events, static fact => fact.Kind == SimulationEventKind.CarrierDowned);
                    Assert.DoesNotContain(events, static fact => fact.Kind == SimulationEventKind.PracticeRepEnded);
                    Assert.Equal(ContactRepState.Live, state.Projection.Diagnostics!.Value.RepState);
                    Assert.Equal(BallPhase.Loose, state.Ball.Phase);
                    Assert.Null(state.Ball.Owner);
                    break;
                }
            }
        }

        Assert.True(sacks > 0, "The probe never downed the preparing quarterback.");
        Assert.True(stripSacks > 0, "No BallPhase.Preparing strip-sack was evaluated across 200 seeds.");
    }

    [Fact]
    public void ReachOnlyDownEvaluatesStripFirstAndKeepsTheBallLive()
    {
        // D-058(d): an open-field arm-reach tackle outside combined torso radii must carry its contact into
        // possession arbitration so reach-only downs still evaluate strip-first.
        int strips = 0;
        int downs = 0;
        for (ulong seed = 0; seed < 200; seed++)
        {
            // Torso radii sum is ~0.90 m; placing defenders at 1.18 m puts them strictly outside torso manifolds
            // while inside open-field arm reach (~1.58 m).
            PlayerInitialization[] initialRoster =
            [
                Player(1, new Vector3(0, 0, 0), new TeamId(1), new Vector3(5f, 0, 0), heading: 0),
                Player(2, new Vector3(1.18f, 0.15f, 0), new TeamId(2), new Vector3(-6f, 0, 0),
                    heading: Math.Atan2(-0.15f, -1.18f)),
                Player(3, new Vector3(1.18f, -0.15f, 0), new TeamId(2), new Vector3(-6f, 0, 0),
                    heading: Math.Atan2(0.15f, -1.18f))
            ];
            ContactRuntime runtime = Scrimmage(seed, initialRoster);
            ContactState state = runtime.Initialize();
            PlayerSnapshot[] players = [.. initialRoster.Select(static player => player.Pose)];
            var contactIntents = new ContactIntent[players.Length];
            contactIntents[1] = ContactIntent.Tackle();
            contactIntents[2] = ContactIntent.Tackle();
            MatchSnapshot previous = new(new MatchId(1), default, players);

            for (int tick = 1; tick <= 20 && state.RepEndTick < 0; tick++)
            {
                var events = new List<SimulationEvent>();
                bool wasHeld = state.Ball.Owner is not null;
                state = runtime.Advance(state, previous, players, new SimulationTick(tick), default, contactIntents,
                    events);
                previous = new MatchSnapshot(new MatchId(1), new SimulationTick(tick), [.. players]);
                downs += events.Count(static fact => fact.Kind == SimulationEventKind.CarrierDowned);
                if (wasHeld && events.Exists(static fact => fact.Kind == SimulationEventKind.FumbleForced) &&
                    state.Projection.Diagnostics!.Value.LastFumbleReason == FumbleReason.TackleStrip)
                {
                    strips++;
                    Assert.DoesNotContain(events, static fact => fact.Kind == SimulationEventKind.CarrierDowned);
                    Assert.DoesNotContain(events, static fact => fact.Kind == SimulationEventKind.PracticeRepEnded);
                    Assert.Equal(ContactRepState.Live, state.Projection.Diagnostics!.Value.RepState);
                    Assert.Equal(BallPhase.Loose, state.Ball.Phase);
                    Assert.Null(state.Ball.Owner);
                    Assert.Equal(ContactStatus.Stumbled, state.Statuses[0]);
                    break;
                }
            }
        }

        Assert.True(downs > 0, "The reach-only probe never downed the runner.");
        Assert.True(strips > 0, "No reach-only down-tick strip was evaluated across 200 seeds.");
    }

    [Fact]
    public void GoalLineStripEvaluatesBeforeFallForwardLean()
    {
        // D-058(d): when a carrier is hit behind the goal line and only the downing fall-forward lean would cross
        // the plane, strip evaluation runs before the lean. A strip keeps the ball live with no touchdown or lean;
        // keeping the ball still credits the lean touchdown.
        float goalLine = (float)FieldDimensions.Reference.GoalLineXMeters;
        float startX = goalLine - 0.16f;
        int strips = 0;
        int leanTouchdowns = 0;
        for (ulong seed = 0; seed < 200; seed++)
        {
            PlayerInitialization[] initialRoster =
            [
                Player(1, new Vector3(startX, 0, 0), new TeamId(1), new Vector3(6.5f, 0, 0), heading: 0),
                Player(2, new Vector3(startX + 0.45f, 0.55f, 0), new TeamId(2), VelocityToward(0.45f, 0.55f, 6f),
                    Math.Atan2(-0.55f, -0.45f)),
                Player(3, new Vector3(startX + 0.45f, -0.55f, 0), new TeamId(2), VelocityToward(0.45f, -0.55f, 6f),
                    Math.Atan2(0.55f, -0.45f))
            ];
            ContactRuntime runtime = Scrimmage(seed, initialRoster, scrimmage: new ScrimmageFrame(35f, 1));
            ContactState state = runtime.Initialize();
            PlayerSnapshot[] players = [.. initialRoster.Select(static player => player.Pose)];
            var contactIntents = new ContactIntent[players.Length];
            contactIntents[1] = ContactIntent.Tackle();
            contactIntents[2] = ContactIntent.Tackle();
            MatchSnapshot previous = new(new MatchId(1), default, players);

            for (int tick = 1; tick <= 20 && state.RepEndTick < 0; tick++)
            {
                var events = new List<SimulationEvent>();
                state = runtime.Advance(state, previous, players, new SimulationTick(tick), default, contactIntents,
                    events);
                previous = new MatchSnapshot(new MatchId(1), new SimulationTick(tick), [.. players]);
                if (events.Exists(static fact => fact.Kind == SimulationEventKind.FumbleForced) &&
                    state.Projection.Diagnostics!.Value.LastFumbleReason == FumbleReason.TackleStrip)
                {
                    strips++;
                    Assert.DoesNotContain(events, static fact => fact.Kind == SimulationEventKind.Touchdown);
                    Assert.DoesNotContain(events, static fact => fact.Kind == SimulationEventKind.CarrierDowned);
                    Assert.Equal(ContactRepState.Live, state.Projection.Diagnostics!.Value.RepState);
                    Assert.Equal(BallPhase.Loose, state.Ball.Phase);
                    Assert.True(players[0].PositionMeters.X < goalLine,
                        $"stripped carrier must not receive the fall-forward lean across the goal line (x={players[0].PositionMeters.X})");
                    break;
                }

                if (events.Exists(static fact => fact.Kind == SimulationEventKind.Touchdown))
                {
                    leanTouchdowns++;
                    break;
                }
            }
        }

        Assert.True(strips > 0, "Expected at least one goal-line strip before the fall-forward lean.");
        Assert.True(leanTouchdowns > 0, "Expected non-stripped goal-line downs to still score via fall-forward lean.");
    }

    [Fact]
    public void GoalLineHeldBallCrossingBeforeLeanStillScoresTouchdown()
    {
        // Control for D-058(d): when the held ball has already crossed the goal line before any fall-forward lean,
        // the touchdown stands immediately even with heavy contact on the same tick.
        float goalLine = (float)FieldDimensions.Reference.GoalLineXMeters;
        for (ulong seed = 0; seed < 50; seed++)
        {
            PlayerInitialization[] initialRoster =
            [
                Player(1, new Vector3(goalLine - 0.05f, 0, 0), new TeamId(1), new Vector3(6.5f, 0, 0), heading: 0),
                Player(2, new Vector3(goalLine + 0.45f, 0.55f, 0), new TeamId(2), VelocityToward(0.45f, 0.55f, 6f),
                    Math.Atan2(-0.55f, -0.45f)),
                Player(3, new Vector3(goalLine + 0.45f, -0.55f, 0), new TeamId(2), VelocityToward(0.45f, -0.55f, 6f),
                    Math.Atan2(0.55f, -0.45f))
            ];
            ContactRuntime runtime = Scrimmage(seed, initialRoster, scrimmage: new ScrimmageFrame(35f, 1));
            ContactState state = runtime.Initialize();
            PlayerSnapshot[] players = [.. initialRoster.Select(static player => player.Pose)];
            MatchSnapshot previous = new(new MatchId(1), default, [.. players]);
            // Advance carrier across the goal plane before contact resolution.
            players[0] = AtPosition(players[0], new Vector3(goalLine + 0.08f, 0, 0));
            var contactIntents = new ContactIntent[players.Length];
            contactIntents[1] = ContactIntent.Tackle();
            contactIntents[2] = ContactIntent.Tackle();
            var events = new List<SimulationEvent>();

            state = runtime.Advance(state, previous, players, new SimulationTick(1), default, contactIntents, events);

            Assert.Contains(events, static fact => fact.Kind == SimulationEventKind.Touchdown);
            Assert.DoesNotContain(events, static fact => fact.Kind == SimulationEventKind.FumbleForced);
        }
    }

    private static ContactRuntime Scrimmage(ulong seed, PlayerInitialization[]? customRoster = null,
        ContactAttributes? carrier = null, ScrimmageFrame? scrimmage = null) => new(
        ContactDrill.Resolve(new ContactOptions(ContactDrillKind.CarrierContact, Seed: seed,
            Carrier: carrier ?? (ContactProfiles.RunningBack with { BallSecurity = 0f }))),
        customRoster ?? Roster(), Bounds, 60, fieldBounds: new Vector2(60, 26.6f),
        scrimmage: scrimmage ?? new ScrimmageFrame(-20f, 1));

    // Two defenders in front of the runner's facing drive through him, so either can make the downing contact.
    private static PlayerInitialization[] Roster() =>
    [
        Player(1, new Vector3(0, 0, 0), new TeamId(1), new Vector3(6f, 0, 0), heading: 0),
        Player(2, new Vector3(0.45f, 0.55f, 0), new TeamId(2), VelocityToward(0.45f, 0.55f, 6f),
            Math.Atan2(-0.55f, -0.45f)),
        Player(3, new Vector3(0.45f, -0.55f, 0), new TeamId(2), VelocityToward(0.45f, -0.55f, 6f),
            Math.Atan2(0.55f, -0.45f))
    ];

    private static PlayerInitialization Player(int id, Vector3 position, TeamId team, Vector3 velocity,
        double heading) => new(
        new PlayerSnapshot(new EntityId(id), new PlayerId(id), team, position, velocity, heading),
        new PlayerPhysicalProperties(100, 6, 8, 5, 6, 7), null);

    private static PlayerSnapshot AtPosition(PlayerSnapshot player, Vector3 position) =>
        new(player.EntityId, player.PlayerId, player.TeamId, position, player.VelocityMetersPerSecond,
            player.HeadingRadians);

    private static Vector3 VelocityToward(float x, float y, float speed)
    {
        var planar = new Vector2(-x, -y);
        return new Vector3(planar.X, planar.Y, 0) * (speed / planar.Length());
    }
}

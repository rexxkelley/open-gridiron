// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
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

    private static ContactRuntime Scrimmage(ulong seed) => new(
        ContactDrill.Resolve(new ContactOptions(ContactDrillKind.CarrierContact, Seed: seed,
            Carrier: ContactProfiles.RunningBack with { BallSecurity = 0f })),
        Roster(), Bounds, 60, fieldBounds: new Vector2(60, 26.6f), scrimmage: new ScrimmageFrame(-20f, 1));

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

    private static Vector3 VelocityToward(float x, float y, float speed)
    {
        var planar = new Vector2(-x, -y);
        return new Vector3(planar.X, planar.Y, 0) * (speed / planar.Length());
    }
}

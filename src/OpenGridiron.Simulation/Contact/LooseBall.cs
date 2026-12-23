// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Simulation.Contact;

/// <summary>
/// Everybody else while the ball is on the ground: when each man sees it, where he runs, and what the ones who will not
/// get there first do instead of joining a crowd on one spot.
/// </summary>
internal static class LooseBall
{
    /// <summary>How far ahead a rolling or bouncing ball is read.</summary>
    internal const int PathTicks = 60;

    private const int ChasersPerTeam = 2;

    /// <summary>Where the ball will be on each of the coming ticks if nobody touches it.</summary>
    internal static void Trace(BallSnapshot ball, FootballProperties properties, Vector2 halfExtents, float dt, Span<Vector3> path)
    {
        path[0] = ball.PositionMeters;
        for (int k = 1; k < path.Length; k++)
        {
            ball = FootballPhysics.Step(ball, properties, halfExtents, dt).Ball;
            path[k] = ball.PositionMeters;
        }
    }

    /// <summary>Ticks at 60 a second before he has seen that it is out. At his feet it does not take long.</summary>
    internal static int AwareAfter(ulong seed, int slot, float anticipation, bool atHisFeet)
    {
        double roll = new SplitMix64(seed ^ 0x53454549544FUL ^ ((ulong)slot << 40)).NextUnitInterval();
        return atHisFeet ? 5 : 6 + (int)((1f - anticipation) * 22f + roll * 12);
    }

    /// <summary>Rewrites the intents of every man who has seen it; the others carry on with what they were doing.</summary>
    internal static void Steer(ulong seed, MatchSnapshot previous, LooseBallSnapshot loose, ReadOnlySpan<Vector3> path, int rate,
        IReadOnlyList<PlayerPhysicalProperties> physicals, IReadOnlyList<ContactAttributes> skills, MoveIntent[] moves, ContactIntent[] contacts,
        ReadOnlySpan<bool> commanded)
    {
        int count = previous.Players.Count;
        Span<float> eta = stackalloc float[count];
        Span<int> meet = stackalloc int[count];
        Vector2 ball = Planar(path[0]);
        for (int slot = 0; slot < count; slot++)
        {
            (eta[slot], meet[slot]) = Arrival(previous.Players[slot], physicals[slot], path, 1f / rate);
        }

        long since = previous.Tick.Value - loose.SinceTick.Value;
        for (int slot = 0; slot < count; slot++)
        {
            if (commanded[slot])
            {
                continue;
            }

            PlayerSnapshot self = previous.Players[slot];
            Vector2 at = Planar(self.PositionMeters);
            float away = Vector2.Distance(at, ball);
            if (since * 60 < AwareAfter(seed, slot, skills[slot].Anticipation, away < 1.2f) * (long)rate)
            {
                if (contacts[slot].Kind == ContactActionKind.Recover)
                {
                    (moves[slot], contacts[slot]) = (PlayerLocomotion.CarryOn(self, physicals[slot]), default);
                }

                continue;
            }

            int sooner = 0;
            for (int other = 0; other < count; other++)
            {
                sooner += previous.Players[other].TeamId == self.TeamId && (eta[other] < eta[slot] || eta[other] == eta[slot] && other < slot) ? 1 : 0;
            }

            if (sooner < ChasersPerTeam && eta[slot] < 4f && loose.DecidedTick is null)
            {
                Vector2 spot = Planar(path[meet[slot]]);
                float left = Vector2.Distance(at, spot);
                if (sooner > 0 && left > 1.5f)
                {
                    // Not the same line as the man in front of him: a stride to his own side of it.
                    Vector2 line = (spot - at) / left;
                    spot += new Vector2(-line.Y, line.X) * (slot % 2 == 0 ? 0.55f : -0.55f);
                }

                float speed = new Vector2(self.VelocityMetersPerSecond.X, self.VelocityMetersPerSecond.Y).Length();
                bool gathers = left < 2.4f && speed > 4.6f && Vector3.Distance(path[0], path[6]) < 0.25f;
                moves[slot] = Toward(at, spot, gathers ? 0.6f : 1f, !gathers);
                contacts[slot] = ContactIntent.Recover();
                continue;
            }

            if (away > 14f)
            {
                if (contacts[slot].Kind == ContactActionKind.Recover)
                {
                    moves[slot] = Toward(at, ball, 0.75f, false);
                    contacts[slot] = default;
                }

                continue;
            }

            // The next man of the side that lost it gets in the way of whoever is coming for it.
            if (sooner is 2 or 3 && Threat(previous, self, ball) is { } threat)
            {
                Vector2 his = Planar(threat.PositionMeters);
                Vector2 between = his + (ball - his) * 0.35f;
                moves[slot] = Toward(at, between, 1f, Vector2.Distance(at, between) > 2f);
                contacts[slot] = self.TeamId.Value == 1 ? ContactIntent.Block(threat.PlayerId) : default;
                continue;
            }

            // Everybody else closes to where he could still get to it, on his own side of it, and waits there.
            float ring = loose.DecidedTick is not null ? 1.5f + 0.5f * (sooner % 4) : 2.4f + 0.7f * (sooner % 5);
            Vector2 out_ = away > 0.1f ? (at - ball) / away : Vector2.UnitX;
            Vector2 waits = ball + out_ * ring;
            float to = Vector2.Distance(at, waits);
            moves[slot] = to < 0.35f ? new MoveIntent(0f, 0f, false, KeepFacing: true) : Toward(at, waits, Math.Clamp(to / 2.5f, 0.3f, 0.85f), false);
            contacts[slot] = default;
        }
    }

    /// <summary>The soonest he and the ball can be in the same place, in seconds, and the tick of the path that is at.</summary>
    private static (float Seconds, int Tick) Arrival(PlayerSnapshot man, PlayerPhysicalProperties physical, ReadOnlySpan<Vector3> path, float dt)
    {
        Vector2 at = Planar(man.PositionMeters);
        var going = new Vector2(man.VelocityMetersPerSecond.X, man.VelocityMetersPerSecond.Y);
        float pace = physical.MaxSprintSpeedMetersPerSecond * 0.82f;
        for (int k = 0; k < path.Length; k += 3)
        {
            Vector2 off = Planar(path[k]) - at;
            float distance = off.Length();
            // Speed the other way has to be lost first.
            float wasted = distance > 0.1f ? MathF.Max(0f, 0.25f - Vector2.Dot(going, off / distance) * 0.06f) : 0f;
            if (distance - 0.6f <= pace * MathF.Max(0f, k * dt - wasted))
            {
                return (k * dt, k);
            }
        }

        float rest = Vector2.Distance(at, Planar(path[^1]));
        return ((path.Length - 1) * dt + rest / pace, path.Length - 1);
    }

    private static PlayerSnapshot? Threat(MatchSnapshot previous, PlayerSnapshot self, Vector2 ball)
    {
        PlayerSnapshot? best = null;
        float nearest = 5f;
        foreach (PlayerSnapshot other in previous.Players)
        {
            float distance = Vector2.Distance(Planar(other.PositionMeters), ball);
            if (other.TeamId != self.TeamId && distance is > 1f && distance < nearest)
            {
                (best, nearest) = (other, distance);
            }
        }

        return best;
    }

    private static MoveIntent Toward(Vector2 from, Vector2 target, float magnitude, bool sprint)
    {
        Vector2 delta = target - from;
        float distance = delta.Length();
        return distance < 0.05f ? default : new MoveIntent(delta.X / distance * magnitude, delta.Y / distance * magnitude, sprint);
    }

    private static Vector2 Planar(Vector3 value) => new(value.X, value.Y);
}

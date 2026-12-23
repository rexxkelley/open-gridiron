// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// When a computer ball carrier uses a move, and which. He judges the one man about to reach him, once per meeting:
/// how soon, from where, and what he himself is good at. It draws nothing from the play's random stream, and the
/// authority still decides whether the move is available and whether it works.
/// </summary>
internal static class CarrierMovePolicy
{
    private const float SoonestSeconds = 0.10f;
    private const float LatestSeconds = 0.34f;
    private const float SpinSeconds = 0.19f;
    private const float ArmsLengthMeters = 0.85f;
    private const int MeetingTicks = 50;
    private const float HurdleApproachSpeed = 4.5f;

    public static ContactIntent? Decide(MatchSnapshot world, int slot, float goalLineMeters, PlayerPhysicalProperties physical,
        ContactAttributes contact, PlayerIntelligenceProfile mind, ulong seed)
    {
        if (world.Contact is not { CarrierMove: { } moves } state || moves.Carrier != world.Players[slot].PlayerId ||
            state.Players[slot].Status != ContactStatus.Open)
        {
            return null;
        }

        PlayerSnapshot self = world.Players[slot];
        Vector2 velocity = Planar(self.VelocityMetersPerSecond);
        float speed = velocity.Length();
        if (speed < 2.5f)
        {
            return null;
        }

        Vector2 travel = velocity / speed;
        int threat = -1;
        float soonest = LatestSeconds;
        bool traffic = false;
        for (int i = 0; i < world.Players.Count; i++)
        {
            PlayerSnapshot other = world.Players[i];
            if (other.TeamId == self.TeamId || state.Players[i].Status == ContactStatus.Engaged)
            {
                continue;
            }

            Vector2 gap = Planar(other.PositionMeters - self.PositionMeters);
            float distance = gap.Length();
            if (state.Players[i].Status == ContactStatus.Floored)
            {
                // Nobody runs through a man on the turf.
                if (distance > 1.1f && distance < 1.35f + 0.13f * speed && Vector2.Dot(gap, travel) > 0.90f * distance &&
                    speed > HurdleApproachSpeed && Has(CarrierMoveAvailability.Hurdle))
                {
                    return ContactIntent.Hurdle();
                }

                continue;
            }

            if (distance is < 0.05f or > 5f || Vector2.Dot(gap, travel) < -0.35f * distance)
            {
                continue;
            }

            float closing = Vector2.Dot(velocity - Planar(other.VelocityMetersPerSecond), gap / distance);
            float seconds = closing > 0.8f ? MathF.Max(0f, distance - ArmsLengthMeters) / closing : float.MaxValue;
            traffic |= threat >= 0 && seconds < LatestSeconds * 1.6f;
            if (seconds < soonest)
            {
                (threat, soonest) = (i, seconds);
            }
        }

        if (threat < 0)
        {
            return null;
        }

        // At the line with somebody on him he lays out for it.
        if (goalLineMeters is > 0.2f and < 1.7f && Has(CarrierMoveAvailability.Dive))
        {
            return ContactIntent.Dive();
        }

        ulong meeting = (ulong)(world.Tick.Value / MeetingTicks) * 131 + (ulong)threat;
        if (soonest < SoonestSeconds || Unit(1) > 0.16f + 0.26f * mind.Vision)
        {
            return null;
        }

        PlayerSnapshot man = world.Players[threat];
        // Where he will be when he gets here, not where he is: a man closing from the side ends up behind.
        Vector2 there = Planar(man.PositionMeters - self.PositionMeters) +
            (Planar(man.VelocityMetersPerSecond) - velocity) * (soonest + 0.04f);
        Vector2 to = there.LengthSquared() > 0.01f ? Vector2.Normalize(there) : travel;
        float ahead = Vector2.Dot(to, travel);
        // Positive when he is to the carrier's right.
        float right = to.X * travel.Y - to.Y * travel.X;
        bool low = state.Players[threat].Status == ContactStatus.Stumbled || state.Players[threat].Balance < 0.5f;
        bool spins = Unit(4) < 0.35f && ahead > 0.60f && Has(CarrierMoveAvailability.Spin);
        if (low && ahead > 0.80f && Has(CarrierMoveAvailability.Hurdle))
        {
            return ContactIntent.Hurdle();
        }

        if (ahead < 0.60f)
        {
            // Beaten to the edge already: nothing he does with his hands or feet reaches a man behind him.
            return ahead > -0.05f && Unit(5) < 0.7f && Has(CarrierMoveAvailability.StiffArm) ? ContactIntent.StiffArm() : null;
        }

        float power = 0.15f + 1.2f * contact.Strength + (physical.MassKilograms - 98f) / 40f;
        float feet = 1.2f * contact.Balance + (speed - 5f) * 0.05f - (traffic ? 0.15f : 0f);
        float side = MathF.Abs(right) > 0.12f ? -MathF.Sign(right) : 0f;
        if (spins)
        {
            // A spin is for a man already on him; until then he just runs at him.
            return soonest < SpinSeconds ? ContactIntent.Spin(side) : null;
        }

        if (power + 0.45f * Unit(2) > feet + 0.45f * Unit(3) && ahead > 0.80f && Has(CarrierMoveAvailability.Truck))
        {
            return ContactIntent.Truck();
        }

        return Has(CarrierMoveAvailability.Juke) ? ContactIntent.Juke(side) : null;

        bool Has(CarrierMoveAvailability kind) => (moves.Available & kind) != 0;

        float Unit(ulong salt) => (Mix(seed ^ (meeting * 0x9E3779B97F4A7C15UL) ^ ((ulong)slot << 40) ^ (salt << 56)) & 0xFFFFUL) / 65535f;
    }

    private static ulong Mix(ulong value)
    {
        value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
        value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;
        return value ^ (value >> 31);
    }

    private static Vector2 Planar(Vector3 value) => new(value.X, value.Y);
}

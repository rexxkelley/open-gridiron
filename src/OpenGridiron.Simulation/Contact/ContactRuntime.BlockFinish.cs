// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Contact;

/// <summary>
/// How a block that has been won ends. The tick it is won decides who goes down, which way and when; until then the two
/// stay on each other and the winner moves both of them. Only for plays with <see cref="PlayOptions.SkilledMovement"/>.
/// </summary>
internal sealed partial class ContactRuntime
{
    // A sustained block is looked at this often, first once both men have settled into it.
    private const int FinishFirstLookTicks = 18;
    private const int FinishLookTicks = 30;
    private const float FinishGapMeters = 0.92f;
    // Somebody running into them this fast ends it early.
    private const float InterruptMetersPerSecond = 2.4f;

    // The men who have lost a block and are on their way down during the tick being advanced.
    private uint _losingThisTick;

    private bool Losing(int slot) => (_losingThisTick & (1u << slot)) != 0;

    private static int TicksOf(BlockFinishKind kind) => kind switch
    {
        BlockFinishKind.OpenField => 11,
        BlockFinishKind.BlockerThrown => 20,
        BlockFinishKind.Overextended => 24,
        BlockFinishKind.BlockerCollapse => 34,
        _ => 30
    };

    private BlockFinishSnapshot Finish(BlockFinishKind kind, float side, SimulationTick tick) =>
        new(kind, MathF.Sign(side), tick, new SimulationTick(tick.Value + (long)TicksOf(kind) * rate / 60));

    /// <summary>A number in [0, 1) that belongs to these two men on this tick and leaves the outcome stream alone.</summary>
    private double FinishRoll(int blocker, int defender, SimulationTick tick, int salt) =>
        new SplitMix64(options.Seed ^ ((ulong)tick.Value << 24) ^ ((ulong)salt << 16) ^ ((ulong)blocker << 8) ^ (ulong)defender)
            .NextUnitInterval();

    /// <summary>A sustained block the blocker is winning: whether this is where it stops being a contest.</summary>
    private BlockFinishSnapshot? BeatsDefender(in EngagementState engagement, in ContactBody blocker, in ContactBody defender,
        ContactIntent blockerIntent, ContactIntent defenderIntent, in BlockResult result, bool doubleTeamed, PlayerId? ballOwner, SimulationTick tick)
    {
        if (!skilledMovement)
        {
            return null;
        }

        if (RunsThrough(blocker, defender, defender.Balance, result.Leverage, ballOwner, engagement.StartedTick, tick, doubleTeamed) is { } hit)
        {
            return hit;
        }

        long age = tick.Value - engagement.StartedTick.Value;
        if (!scrimmage.HasValue || result.Leverage != EngagementLeverage.BlockerAdvantage ||
            age < FinishFirstLookTicks || (age - FinishFirstLookTicks) % FinishLookTicks != 0 ||
            ballOwner == defender.Player || !_defenderFlags[defender.Slot] || !AtArmsLength(blocker, defender))
        {
            return null;
        }

        Vector2 normal = Flat(defender.PositionMeters - blocker.PositionMeters);
        Vector2 left = new(-normal.Y, normal.X);
        if (Vector2.Dot(Facing(defender), normal) > 0.35f)
        {
            // From behind it is a foul, not a pancake.
            return null;
        }

        float chance = Blocking.FinishChance(blocker, defender, normal, blockerIntent.Aggressiveness, doubleTeamed);
        if (FinishRoll(blocker.Slot, defender.Slot, tick, 1) >= chance)
        {
            return null;
        }

        double how = FinishRoll(blocker.Slot, defender.Slot, tick, 2);
        Vector2 drift = Planar(blocker.VelocityMetersPerSecond + defender.VelocityMetersPerSecond) * 0.5f;
        float sliding = Vector2.Dot(drift, left);
        bool driving = blockerIntent.Aggressiveness > 0;
        if (doubleTeamed)
        {
            return Finish(BlockFinishKind.DoubleTeam, 0, tick);
        }

        if (defenderIntent.Kind == ContactActionKind.Shed && how < (driving ? 0.3 : 0.55))
        {
            return Finish(BlockFinishKind.Overextended, sliding != 0 ? sliding : (float)how - 0.2f, tick);
        }

        if (MathF.Abs(sliding) > 0.3f)
        {
            return Finish(BlockFinishKind.Sideways, sliding, tick);
        }

        return Finish(!driving ? BlockFinishKind.Leverage : how > 0.85 ? BlockFinishKind.Both : BlockFinishKind.DriveBack, 0, tick);
    }

    /// <summary>A shed that does more than get him free.</summary>
    private BlockFinishSnapshot? BeatsBlocker(in EngagementState engagement, in ContactBody blocker, in ContactBody defender,
        in BlockResult result, SimulationTick tick)
    {
        if (!skilledMovement || !scrimmage.HasValue || tick.Value - engagement.StartedTick.Value < FinishFirstLookTicks ||
            !AtArmsLength(blocker, defender) || FinishRoll(blocker.Slot, defender.Slot, tick, 3) >= Blocking.ShedFinishChance(blocker, defender, result.Rush))
        {
            return null;
        }

        // The tangent is the blocker's left, which is the right hand of the man facing him: he throws him the other way.
        return result.Rush == RushTechnique.Bull ? Finish(BlockFinishKind.BlockerCollapse, 0, tick)
            : Finish(BlockFinishKind.BlockerThrown, result.RushSide, tick);
    }

    /// <summary>Two men wound round each other have no block to win; they have to come apart first.</summary>
    private static bool AtArmsLength(in ContactBody blocker, in ContactBody defender) =>
        Planar(defender.PositionMeters - blocker.PositionMeters).Length() is > 0.4f and < 1.3f;

    /// <summary>A blow that is already the end of it, most times two men meet that hard.</summary>
    private BlockFinishSnapshot? RunsThrough(in ContactBody blocker, in ContactBody defender, float balance, EngagementLeverage leverage,
        PlayerId? ballOwner, SimulationTick met, SimulationTick tick, bool doubleTeamed = false)
    {
        if (!scrimmage.HasValue || ballOwner == defender.Player || !_defenderFlags[defender.Slot] ||
            FinishRoll(blocker.Slot, defender.Slot, met, 4) > 0.6)
        {
            return null;
        }

        Vector2 normal = Flat(defender.PositionMeters - blocker.PositionMeters);
        float approach = Vector2.Dot(Planar(blocker.VelocityMetersPerSecond), normal);
        // Which shoulder he takes it on, seen by the man who hits him.
        Vector2 facing = Facing(defender);
        float across = facing.X * -normal.Y + facing.Y * normal.X;
        return !Blocking.Floors(blocker, defender, approach, balance, leverage, doubleTeamed) ? null
            : doubleTeamed ? Finish(BlockFinishKind.DoubleTeam, 0, tick)
            : Finish(BlockFinishKind.OpenField, MathF.Abs(across) > 0.6f ? across : 0, tick);
    }

    /// <summary>Moves the men whose block is over and puts the loser down when his time comes.</summary>
    private void AdvanceBlockFinishes(List<EngagementState> engagements, List<ReengageCooldown> cooldowns, PlayerSnapshot[] players,
        MatchSnapshot previous, ContactStatus[] statuses, float[] balances, List<SimulationEvent> events, SimulationTick tick, bool repEnded)
    {
        _losingThisTick = 0;
        for (int i = engagements.Count - 1; i >= 0; i--)
        {
            EngagementState engagement = engagements[i];
            if (engagement.Finish is not { } finish)
            {
                continue;
            }

            int winner = finish.DefenderWins ? engagement.DefenderSlot : engagement.BlockerSlot;
            int loser = finish.DefenderWins ? engagement.BlockerSlot : engagement.DefenderSlot;
            if (repEnded || statuses[winner] != ContactStatus.Engaged || statuses[loser] != ContactStatus.Engaged)
            {
                // One of them has been taken out of it by something else.
                engagements[i] = engagement with { Finish = null };
                continue;
            }

            float into = (float)(tick.Value - finish.StartedTick.Value) / (finish.DownTick.Value - finish.StartedTick.Value);
            CarryFinish(finish, into, winner, loser, players, previous, tick);
            Vector3? struck = StruckBy(engagements, winner, loser, players, previous);
            if (struck is { } blow)
            {
                players[loser] = WithPose(players[loser], players[loser].PositionMeters, players[loser].VelocityMetersPerSecond + blow * 0.35f);
            }

            if (into < 1f && (struck is null || into < 0.35f))
            {
                if (struck is null)
                {
                    _losingThisTick |= 1u << loser;
                    continue;
                }

                // Knocked out of it before it was over: he staggers, and nobody has him.
                End(i, ContactStatus.Stumbled, 0.3f);
            }
            else if (finish.Kind == BlockFinishKind.BlockerThrown)
            {
                End(i, ContactStatus.Stumbled, 0.18f);
            }
            else
            {
                _flooredThisTick |= 1u << loser;
                _knockback[loser] = players[loser].VelocityMetersPerSecond;
                _losingThisTick |= 1u << loser;
                if (finish.Kind == BlockFinishKind.Both)
                {
                    _flooredThisTick |= 1u << winner;
                    _knockback[winner] = players[winner].VelocityMetersPerSecond;
                    _losingThisTick |= 1u << winner;
                }
            }

            void End(int index, ContactStatus left, float balance)
            {
                engagements.RemoveAt(index);
                SetCooldown(cooldowns, engagement.BlockerSlot, engagement.DefenderSlot, tick.Value + ReEngageCooldownTicks);
                statuses[winner] = ContactStatus.Open;
                statuses[loser] = left;
                balances[loser] = MathF.Min(balances[loser], balance);
                Add(events, tick, finish.DefenderWins ? SimulationEventKind.BlockShed : SimulationEventKind.EngagementEnded,
                    roster[engagement.DefenderSlot].Pose.PlayerId);
            }
        }
    }

    /// <summary>Both men are the winner's to move: neither's own command counts until it is over.</summary>
    private void CarryFinish(in BlockFinishSnapshot finish, float into, int winner, int loser, PlayerSnapshot[] players,
        MatchSnapshot previous, SimulationTick tick)
    {
        PlayerSnapshot a = previous.Players[winner], b = previous.Players[loser];
        Vector2 apart = Planar(b.PositionMeters - a.PositionMeters);
        float gap = apart.Length();
        Vector2 normal = gap > 1e-3f ? apart / gap : Facing(a);
        Vector2 left = new(-normal.Y, normal.X);
        float along = Math.Clamp(into, 0f, 1f), late = along * along * (3f - 2f * along);
        (Vector2 wins, Vector2 loses) = finish.Kind switch
        {
            // Out of his way and past him; the man who lunged keeps going.
            BlockFinishKind.Overextended => (left * (-finish.Side * 2.7f * (1f - 0.35f * along)) - normal * 0.1f,
                -normal * (0.9f + 1.4f * late) + left * (finish.Side * 1.2f)),
            BlockFinishKind.Sideways => (normal * 1.25f + left * (finish.Side * 0.7f * late),
                normal * (1.35f - 0.4f * late) + left * (finish.Side * 2.1f * late)),
            BlockFinishKind.OpenField => (Planar(a.VelocityMetersPerSecond) * 0.95f,
                Planar(a.VelocityMetersPerSecond) + left * (finish.Side * 0.5f)),
            BlockFinishKind.BlockerThrown => (normal * (1.1f + 1.6f * late) - left * (finish.Side * 1.1f),
                normal * 0.7f + left * (finish.Side * 2.2f * late)),
            BlockFinishKind.BlockerCollapse => (normal * (1.5f + 0.9f * late), normal * (1.6f + 1.0f * late)),
            BlockFinishKind.Leverage => (normal * (0.6f + 0.9f * late), normal * (0.7f + 1.4f * late)),
            _ => (normal * (1.1f + 1.1f * late), normal * (1.2f + 1.5f * late))
        };
        if (finish.Kind is not (BlockFinishKind.Overextended or BlockFinishKind.BlockerThrown))
        {
            // The hands hold them at a distance until he goes.
            loses += normal * ((FinishGapMeters - gap) * 6f * (1f - 0.5f * late));
        }

        // Whatever they are doing, one does not go through the other.
        Vector2 clear = (finish.Kind is BlockFinishKind.Overextended or BlockFinishKind.BlockerThrown ? left * finish.Side : normal) *
            (MathF.Max(0f, 0.62f - gap) * 7f);
        (wins, loses) = (wins - clear * 0.5f, loses + clear);
        float take = finish.Kind == BlockFinishKind.OpenField ? 0.5f : 0.2f;
        Vector2 u = Vector2.Lerp(Planar(a.VelocityMetersPerSecond), wins, take), v = Vector2.Lerp(Planar(b.VelocityMetersPerSecond), loses, take);
        float turn = 5f * _dt;
        bool turns = finish.Kind is not (BlockFinishKind.OpenField or BlockFinishKind.Overextended);
        players[winner] = Moved(a, u, turns ? Toward(a.HeadingRadians, normal, turn) : a.HeadingRadians);
        players[loser] = Moved(b, v, turns ? Toward(b.HeadingRadians, -normal, turn) : b.HeadingRadians);

        PlayerSnapshot Moved(PlayerSnapshot man, Vector2 velocity, double heading) => new(man.EntityId, man.PlayerId, man.TeamId,
            man.PositionMeters + new Vector3(velocity, 0) * _dt, new Vector3(velocity, 0), heading);

        static double Toward(double heading, Vector2 direction, float most)
        {
            double wanted = Math.IEEERemainder(SimMath.Atan2(direction.Y, direction.X) - heading, Math.Tau);
            return FieldCoordinates.NormalizeHeadingRadians(heading + Math.Clamp(wanted, -most, most));
        }
    }

    /// <summary>The velocity of a third man who has just run into either of them, or null.</summary>
    private Vector3? StruckBy(List<EngagementState> engagements, int winner, int loser, PlayerSnapshot[] players, MatchSnapshot previous)
    {
        for (int slot = 0; slot < players.Length; slot++)
        {
            bool partner = false;
            foreach (EngagementState other in engagements)
            {
                partner |= other.DefenderSlot == loser && other.BlockerSlot == slot || other.BlockerSlot == loser && other.DefenderSlot == slot;
            }

            if (slot == winner || slot == loser || partner)
            {
                continue;
            }

            Vector3 speed = players[slot].VelocityMetersPerSecond;
            foreach (int struck in (ReadOnlySpan<int>)[loser, winner])
            {
                Vector2 gap = Planar(previous.Players[struck].PositionMeters - previous.Players[slot].PositionMeters);
                float distance = gap.Length();
                if (distance > 1e-3f && distance < _attributes[slot].CollisionRadiusMeters + _attributes[struck].CollisionRadiusMeters + 0.04f &&
                    Vector2.Dot(Planar(speed - previous.Players[struck].VelocityMetersPerSecond), gap / distance) > InterruptMetersPerSecond)
                {
                    return speed;
                }
            }
        }

        return null;
    }

    private static Vector2 Planar(Vector3 value) => new(value.X, value.Y);

    private static Vector2 Flat(Vector3 value) => Planar(value) is var flat && flat.LengthSquared() > 1e-6f ? Vector2.Normalize(flat) : Vector2.UnitX;

    private static Vector2 Facing(in ContactBody body) => new((float)SimMath.Cos(body.HeadingRadians), (float)SimMath.Sin(body.HeadingRadians));

    private static Vector2 Facing(PlayerSnapshot pose) => new((float)SimMath.Cos(pose.HeadingRadians), (float)SimMath.Sin(pose.HeadingRadians));
}

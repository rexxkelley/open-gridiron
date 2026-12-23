// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Contact;

/// <summary>
/// The two blocks of a back that are over as soon as they land: the chip on somebody else's man, and the cut. Neither
/// becomes an engagement. A cut commits him before he knows whether the rusher has seen it.
/// </summary>
internal sealed partial class ContactRuntime
{
    private readonly List<BackBlockSnapshot> _backBlocks = [];
    // Backs on their way into somebody's legs, and that somebody: the pair does not shove or engage meanwhile.
    private uint _cutting;

    private bool Cutting(int first, int second)
    {
        if (_cutting == 0 || (_cutting & (1u << first | 1u << second)) == 0)
        {
            return false;
        }

        foreach (BackBlockSnapshot row in _backBlocks)
        {
            if (row.Outcome == BackBlockOutcome.Coming && (row.Back.Value - 1 == first && row.Rusher.Value - 1 == second ||
                row.Back.Value - 1 == second && row.Rusher.Value - 1 == first))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Starts, carries and lands the cuts. Runs before anybody meets anybody.</summary>
    private void AdvanceCuts(ContactState state, MatchSnapshot previous, PlayerSnapshot[] players, ContactStatus[] statuses, float[] balances,
        ReadOnlySpan<ContactIntent> intents, SimulationTick tick)
    {
        _backBlocks.Clear();
        _cutting = 0;
        if (state.Projection.BackBlocks is { } rows)
        {
            _backBlocks.AddRange(rows);
        }

        if (playOffense is null || !skilledMovement)
        {
            return;
        }

        for (int slot = 1; slot < 11 && slot < roster.Length; slot++)
        {
            if (intents[slot] is not { Kind: ContactActionKind.Block, Style: BlockStyle.Cut, Target: { } target } || statuses[slot] != ContactStatus.Open ||
                statuses[target.Value - 1] != ContactStatus.Open || _backBlocks.Exists(row => row.Back.Value == slot + 1))
            {
                continue;
            }

            Vector2 gap = Planar(previous.Players[target.Value - 1].PositionMeters - previous.Players[slot].PositionMeters);
            Vector2 his = Planar(previous.Players[target.Value - 1].VelocityMetersPerSecond), own = Planar(previous.Players[slot].VelocityMetersPerSecond);
            float distance = MathF.Max(gap.Length(), 0.01f), closing = MathF.Max(1f, Vector2.Dot(own - his, gap / distance));
            long lead = Math.Clamp((long)MathF.Round((distance - 0.55f) / closing * rate), Scaled(9), Scaled(17));
            // A little to one side of the middle of him: the leg he will be coming down on.
            Vector2 across = new(-gap.Y / distance, gap.X / distance);
            int side = FinishRoll(slot, target.Value - 1, tick, 11) < 0.5 ? 1 : -1;
            Vector3 aim = previous.Players[target.Value - 1].PositionMeters + new Vector3(his * (lead * _dt) + across * (0.18f * side), 0f);
            _backBlocks.Add(new BackBlockSnapshot(roster[slot].Pose.PlayerId, target, BlockStyle.Cut, BackBlockOutcome.Coming, tick,
                new SimulationTick(tick.Value + lead), side, aim));
        }

        for (int i = 0; i < _backBlocks.Count; i++)
        {
            BackBlockSnapshot row = _backBlocks[i];
            if (row.Outcome != BackBlockOutcome.Coming)
            {
                continue;
            }

            int back = row.Back.Value - 1, rusher = row.Rusher.Value - 1;
            Vector2 way = Planar(row.AimMeters - previous.Players[back].PositionMeters);
            float bearing = way.Length() > 0.1f ? (float)SimMath.Atan2(way.Y, way.X) : (float)previous.Players[back].HeadingRadians;
            players[back] = Commit(row.AimMeters, 0.55f, row.ContactTick, bearing, false, previous.Players[back], back, tick);
            _cutting |= 1u << back;
            if (tick.Value >= row.ContactTick.Value)
            {
                _backBlocks[i] = row with { Outcome = LandCut(row, back, rusher, players, statuses, balances, tick) };
            }
        }
    }

    private BackBlockOutcome LandCut(BackBlockSnapshot row, int back, int rusher, PlayerSnapshot[] players, ContactStatus[] statuses, float[] balances, SimulationTick tick)
    {
        // Whatever comes of it he is on the turf.
        statuses[back] = ContactStatus.Floored;
        balances[back] = MathF.Min(balances[back], 0.22f);
        PlayerSnapshot man = players[rusher];
        Vector2 gap = Planar(man.PositionMeters - players[back].PositionMeters), velocity = Planar(man.VelocityMetersPerSecond);
        if (gap.Length() > 1.0f || statuses[rusher] != ContactStatus.Open)
        {
            return BackBlockOutcome.Missed;
        }

        ContactAttributes skill = _attributes[rusher];
        float mass = roster[rusher].PhysicalProperties.MassKilograms, pace = velocity.Length();
        float nimble = Math.Clamp((118f - mass) / 30f, 0f, 1f);
        float sees = 0.08f + 0.55f * Math.Clamp(skill.Anticipation - 0.45f, 0f, 0.5f);
        float over = 0.08f + 0.13f * nimble;
        float falls = Math.Clamp(0.30f + 0.05f * (pace - 3f) + 0.5f * (0.8f - skill.Balance), 0.12f, 0.6f);
        float roll = (float)FinishRoll(back, rusher, tick, 12);
        Vector2 way = pace > 0.1f ? velocity / pace : Facing(_bodies[rusher]);
        Vector2 across = new(-way.Y * row.Side, way.X * row.Side);
        (BackBlockOutcome outcome, Vector2 after, float balance) = roll < sees ? (BackBlockOutcome.Avoided, way * (pace * 0.5f) - across * 2.4f, 0.8f)
            : roll < sees + over ? (BackBlockOutcome.Hurdled, way * (pace * 0.85f), 0.7f)
            : roll < sees + over + falls * (1f - sees - over) * 1.4f ? (BackBlockOutcome.Fell, way * (pace * 0.55f), 0f)
            : (BackBlockOutcome.Stumbled, way * (pace * 0.35f), 0.16f);
        balances[rusher] = MathF.Min(balances[rusher], balance);
        statuses[rusher] = outcome == BackBlockOutcome.Fell ? ContactStatus.Floored : outcome == BackBlockOutcome.Stumbled ? ContactStatus.Stumbled : statuses[rusher];
        players[rusher] = WithPose(man, man.PositionMeters, new Vector3(after, 0f));
        return outcome;
    }

    /// <summary>One blow with a shoulder or two hands into a man a lineman has, and on.</summary>
    private bool Chip(in ContactBody back, in ContactBody rusher, List<ReengageCooldown> cooldowns, PlayerSnapshot[] players, float[] balances, SimulationTick tick)
    {
        Vector2 normal = Flat(rusher.PositionMeters - back.PositionMeters);
        Vector2 velocity = Planar(rusher.VelocityMetersPerSecond), facing = Facing(rusher);
        int side = facing.X * -normal.Y - facing.Y * -normal.X > 0f ? 1 : -1;
        float roll = (float)FinishRoll(back.Slot, rusher.Slot, tick, 13);
        float hard = Math.Clamp(Vector2.Dot(Planar(back.VelocityMetersPerSecond), normal), 0f, 6f);
        BackBlockOutcome outcome = roll < 0.12f ? BackBlockOutcome.Missed : roll < 0.45f + 0.06f * hard ? BackBlockOutcome.Redirected : BackBlockOutcome.Slowed;
        float share = back.MassKilograms / (back.MassKilograms + rusher.MassKilograms);
        if (outcome != BackBlockOutcome.Missed)
        {
            velocity = velocity * (outcome == BackBlockOutcome.Slowed ? 0.35f : 0.6f) + normal * (share * (0.9f + 0.5f * hard) * (outcome == BackBlockOutcome.Redirected ? 1.4f : 0.8f));
            players[rusher.Slot] = WithPose(players[rusher.Slot], players[rusher.Slot].PositionMeters, new Vector3(velocity, 0f));
            balances[rusher.Slot] = MathF.Max(0f, balances[rusher.Slot] - 0.2f);
            players[back.Slot] = WithPose(players[back.Slot], players[back.Slot].PositionMeters, back.VelocityMetersPerSecond * 0.6f);
        }

        SetCooldown(cooldowns, back.Slot, rusher.Slot, tick.Value + Scaled(45));
        _backBlocks.Add(new BackBlockSnapshot(back.Player, rusher.Player, BlockStyle.Chip, outcome, tick, tick, side, rusher.PositionMeters));
        return true;
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// A back kept in to protect. The line's count tells who is his; he has to see it himself, which takes a moment and
/// sometimes too long. Then he meets the man square, goes at his legs, or, when somebody else has him, hits him and gets
/// out into his route. Only for plays with <see cref="PlayOptions.SkilledMovement"/>.
/// </summary>
internal sealed class BackProtection
{
    private const float SquareUpMeters = 2.6f;
    private const float CutFromMeters = 2.3f;

    private readonly PlayOptions _options;
    private readonly int[] _backs;
    private readonly AssignmentKind[] _jobs;
    private readonly PlayerIntelligenceProfile[] _minds;
    private readonly PlayerPhysicalProperties[] _bodies;

    private BackProtection(PlayOptions options, int[] backs, AssignmentKind[] jobs, PlayerIntelligenceProfile[] minds, PlayerPhysicalProperties[] bodies) =>
        (_options, _backs, _jobs, _minds, _bodies) = (options, backs, jobs, minds, bodies);

    internal static BackProtection? For(PlayOptions options, PlayerIntelligenceProfile[] minds, PlayerPhysicalProperties[] bodies)
    {
        if (!options.SkilledMovement || options.Offense.Kind == PlayKind.Run)
        {
            return null;
        }

        PlayAssignment[] kept = [.. options.Offense.Assignments.Where(a => a.Kind is AssignmentKind.CheckRelease or AssignmentKind.PassProtect &&
            options.Offense.Slots.Any(s => s.Slot == a.Slot && s.Role is PositionRole.RunningBack or PositionRole.Fullback)).OrderBy(static a => a.Slot)];
        return kept.Length == 0 ? null : new BackProtection(options, [.. kept.Select(static a => a.Slot)], [.. kept.Select(static a => a.Kind)], minds, bodies);
    }

    internal ImmutableArray<BackReadSnapshot> Initial => [.. _backs.Select(static slot => new BackReadSnapshot(new PlayerId(slot + 1), null, default))];

    internal bool Keeps(int slot) => Array.IndexOf(_backs, slot) >= 0;

    /// <summary>Follows who is his, and hides the man from him until he has seen him.</summary>
    internal ImmutableArray<BackReadSnapshot> Read(ImmutableArray<BackReadSnapshot> reads, MatchSnapshot previous, int tick,
        Span<int> targets, Span<bool> help, bool throwing)
    {
        ImmutableArray<BackReadSnapshot>.Builder? changed = null;
        for (int i = 0; i < _backs.Length; i++)
        {
            int slot = _backs[i];
            BackReadSnapshot read = reads[i];
            if (HasHit(previous, slot))
            {
                // One hit, and the man belongs to the lineman he hit him for.
                if (help[slot] || Struck(previous, slot, BlockStyle.Cut))
                {
                    (targets[slot], help[slot]) = (0, false);
                }
            }

            else if (targets[slot] == 0 && throwing && !read.Released && _jobs[i] == AssignmentKind.CheckRelease && tick >= 7 &&
                EdgeToChip(slot, previous, targets, read.Threat, tick) is { } edge)
            {
                // Nobody for him: he helps on the end on his way out.
                (targets[slot], help[slot]) = (edge, true);
            }

            bool released = _jobs[i] == AssignmentKind.CheckRelease && targets[slot] == 0 &&
                (read.Released || !throwing || tick >= OffensePolicy.CheckReleaseTicks || Struck(previous, slot, BlockStyle.Chip));
            PlayerId? threat = targets[slot] > 0 ? new PlayerId(targets[slot]) : null;
            if (threat != read.Threat || released != read.Released)
            {
                long seen = threat is { } his && his != read.Threat ? tick + Delay(slot, his, previous, tick) : read.SeenTick.Value;
                read = new BackReadSnapshot(read.Back, threat, new SimulationTick(seen)) { Released = released };
                (changed ??= reads.ToBuilder())[i] = read;
            }

            if (threat is { } unseen && !help[slot] && tick < read.SeenTick.Value && !Engaged(previous, slot) &&
                Vector2.Distance(Planar(previous.Players[slot].PositionMeters), Planar(previous.Players[unseen.Value - 1].PositionMeters)) > 1.3f)
            {
                (targets[slot], help[slot]) = (0, false);
            }
        }

        return changed?.ToImmutable() ?? reads;
    }

    /// <summary>The end or outside rusher on his side of the ball that a lineman already has, in some of the plays.</summary>
    private int? EdgeToChip(int slot, MatchSnapshot previous, ReadOnlySpan<int> targets, PlayerId? already, int tick)
    {
        if (tick >= (already is null ? 30 : 84) || new SplitMix64(_options.Seed ^ 0x43484950UL ^ ((ulong)slot << 40)).NextUnitInterval() >= 0.45)
        {
            return null;
        }

        Vector2 own = Planar(previous.Players[slot].PositionMeters);
        int? best = null;
        float nearest = 6.5f;
        for (int blocker = 1; blocker < targets.Length; blocker++)
        {
            if (blocker == slot || targets[blocker] == 0)
            {
                continue;
            }

            Vector2 his = Planar(previous.Players[targets[blocker] - 1].PositionMeters);
            float distance = Vector2.Distance(own, his);
            if (MathF.Abs(his.Y) > 1.9f && (his.Y * own.Y > 0f || MathF.Abs(own.Y) < 0.6f) && distance < nearest &&
                (already is null || already.Value.Value == targets[blocker]))
            {
                (best, nearest) = (targets[blocker], distance);
            }
        }

        return best;
    }

    /// <summary>Ticks at 60 a second; longer for a rusher from the side he is not looking at, and now and then far too long.</summary>
    private int Delay(int slot, PlayerId threat, MatchSnapshot previous, int tick)
    {
        SplitMix64 random = new(_options.Seed ^ 0x5243414EUL ^ ((ulong)slot << 40) ^ ((ulong)threat.Value << 48));
        float mind = _minds[slot].Awareness;
        float own = previous.Players[slot].PositionMeters.Y, his = previous.Players[threat.Value - 1].PositionMeters.Y;
        int ticks = 2 + (int)((1f - mind) * 16f + random.NextUnitInterval() * 7) + (his * own < 0f && MathF.Abs(his) > 1.5f ? 5 : 0);
        ticks += random.NextUnitInterval() < (1f - mind) * 0.3f ? 16 : 0;
        // Before the snap he has already pointed at some of them.
        return tick <= 1 ? ticks / 2 : ticks;
    }

    /// <summary>The last steps to the rusher: under control, square to him, and the choice of how to take him.</summary>
    internal PlayIntent Meet(PlayIntent plan, int slot, MatchSnapshot previous, bool help)
    {
        if (plan.Contact.Kind != ContactActionKind.Block || plan.Contact.Target is not { } target || Engaged(previous, slot))
        {
            return plan;
        }

        PlayerSnapshot own = previous.Players[slot], his = previous.Players[target.Value - 1];
        Vector2 gap = Planar(his.PositionMeters - own.PositionMeters);
        float distance = gap.Length();
        if (help)
        {
            return plan with { Contact = plan.Contact with { Style = BlockStyle.Chip } };
        }

        if (distance < SquareUpMeters)
        {
            MoveIntent move = plan.Move;
            float ease = Math.Clamp(distance / SquareUpMeters, 0.45f, 0.8f);
            plan = plan with { Move = move with { Longitudinal = move.Longitudinal * ease, Lateral = move.Lateral * ease, Sprint = false } };
        }

        return distance < CutFromMeters && Cuts(slot, target, own, his, gap / MathF.Max(distance, 0.01f), distance, previous)
            ? plan with { Contact = plan.Contact with { Style = BlockStyle.Cut } } : plan;
    }

    /// <summary>
    /// Whether he goes low. It has to be allowed at this level, in the box, from in front and on a man nobody else has a
    /// hand on; and it is for a rusher he does not want to stand up to, once a play.
    /// </summary>
    private bool Cuts(int slot, PlayerId target, PlayerSnapshot own, PlayerSnapshot his, Vector2 way, float distance, MatchSnapshot previous)
    {
        if (_options.FieldFormat == ScrimmageFieldFormat.HighSchool || distance < 1.15f || HasHit(previous, slot) ||
            own.PositionMeters.X is > 0f or < -5.5f || MathF.Abs(own.PositionMeters.Y) > 4.4f || MathF.Abs(his.PositionMeters.Y) > 5f ||
            Blocked(previous, target))
        {
            return false;
        }

        float closing = Vector2.Dot(Planar(own.VelocityMetersPerSecond - his.VelocityMetersPerSecond), way);
        var facing = new Vector2((float)SimMath.Cos(his.HeadingRadians), (float)SimMath.Sin(his.HeadingRadians));
        if (closing < 2.8f || Vector2.Dot(facing, -way) < 0.6f)
        {
            return false;
        }

        float heavier = Math.Clamp((_bodies[target.Value - 1].MassKilograms - _bodies[slot].MassKilograms) / 40f, 0f, 1f);
        SplitMix64 random = new(_options.Seed ^ 0x43555453UL ^ ((ulong)slot << 40) ^ ((ulong)target.Value << 48));
        return random.NextUnitInterval() < 0.14f + 0.24f * heavier;
    }

    private static bool Engaged(MatchSnapshot previous, int slot)
    {
        foreach (EngagementSnapshot engagement in previous.Contact!.Engagements)
        {
            if (engagement.Blocker.Value == slot + 1)
            {
                return true;
            }
        }

        return false;
    }

    private static bool Blocked(MatchSnapshot previous, PlayerId rusher)
    {
        foreach (EngagementSnapshot engagement in previous.Contact!.Engagements)
        {
            if (engagement.Defender == rusher)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool HasHit(MatchSnapshot previous, int slot) => Struck(previous, slot, BlockStyle.Chip) || Struck(previous, slot, BlockStyle.Cut);

    private static bool Struck(MatchSnapshot previous, int slot, BlockStyle style)
    {
        if (previous.Contact?.BackBlocks is { } rows)
        {
            foreach (BackBlockSnapshot row in rows)
            {
                if (row.Back.Value == slot + 1 && row.Style == style)
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static byte[] Encode(ImmutableArray<BackReadSnapshot> reads)
    {
        using var bytes = new MemoryStream(reads.Length * 16);
        using var writer = new BinaryWriter(bytes);
        foreach (BackReadSnapshot read in reads)
        {
            writer.Write(read.Threat?.Value ?? 0);
            writer.Write(read.SeenTick.Value);
            writer.Write(read.Released);
        }

        writer.Flush();
        return bytes.ToArray();
    }

    private static Vector2 Planar(Vector3 value) => new(value.X, value.Y);
}

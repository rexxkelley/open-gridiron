// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// Which receivers run their called route with a double move, a comeback or a whip in it, and the lines those follow.
/// Only for plays with <see cref="PlayOptions.SkilledMovement"/>. The call, its depth and the read stay what they were, so
/// spacing holds; only the path there changes, and coverage and the quarterback both see the real one.
/// </summary>
internal static class RouteMoves
{
    internal static PlayOptions Choose(PlayOptions options)
    {
        if (!options.SkilledMovement || options.Offense.Kind != PlayKind.Pass)
        {
            return options;
        }

        for (int i = 0; i < options.Offense.Assignments.Count; i++)
        {
            PlayAssignment job = options.Offense.Assignments[i];
            if (job.Kind != AssignmentKind.PassRoute || options.Offense.Slots.FirstOrDefault(slot => slot.Slot == job.Slot) is not
                { Eligible: true, Role: PositionRole.Receiver or PositionRole.TightEnd } slot)
            {
                continue;
            }

            // A stream of its own: the outcome stream of the play stays where it is.
            var roll = new SplitMix64(options.Seed ^ 0x2F6B90D47C1E35A8UL ^ ((ulong)job.Slot << 40));
            float wide = MathF.Abs(slot.AlignmentMeters.Y), chance = (float)roll.NextUnitInterval(), pick = (float)roll.NextUnitInterval();
            RouteMove move = job.Route switch
            {
                RouteKind.Streak when job.DepthMeters >= 16f && chance < 0.16f =>
                    pick < 0.4f ? RouteMove.HitchAndGo : pick < 0.7f || wide > 16f ? RouteMove.SlantAndGo : RouteMove.OutAndUp,
                RouteKind.Corner when job.DepthMeters >= 12f && chance < 0.24f => RouteMove.PostCorner,
                RouteKind.Post when job.DepthMeters >= 14f && wide < 17f && chance < 0.18f => RouteMove.CornerPost,
                RouteKind.Curl when job.DepthMeters >= 6f && wide > 11f && chance < 0.4f => RouteMove.Comeback,
                RouteKind.Out or RouteKind.Flat when job.DepthMeters <= 7f && wide is > 4.5f and < 13f && slot.AlignmentMeters.X > -2f && chance < 0.3f =>
                    RouteMove.Whip,
                _ => RouteMove.None
            };
            if (move != RouteMove.None)
            {
                // One a play: the others are there to be thrown to on time.
                PlayAssignment[] assignments = [.. options.Offense.Assignments];
                assignments[i] = job with { Move = move };
                return options with { Offense = options.Offense with { Assignments = assignments } };
            }
        }

        return options;
    }

    /// <summary>Metres from his own alignment, +Y to the outside, for a route run to <paramref name="depth"/>.</summary>
    internal static int Waypoints(RouteMove move, float depth, Span<Vector2> points)
    {
        ReadOnlySpan<Vector2> line = move switch
        {
            RouteMove.HitchAndGo => [default, new(5.6f, 0f), new(5.0f, -0.5f), new(8f, -0.2f), new(MathF.Max(depth, 14f), 0f)],
            RouteMove.SlantAndGo => [default, new(2.4f, 0f), new(4.9f, -1.6f), new(6.6f, -2.1f), new(MathF.Max(depth, 14f), -2.1f)],
            RouteMove.OutAndUp => [default, new(4.8f, 0f), new(5.2f, 1.7f), new(6.8f, 2.3f), new(MathF.Max(depth, 14f), 2.3f)],
            RouteMove.PostCorner => [default, new(depth * 0.42f, 0f), new(depth * 0.58f, -1.5f), new(depth, 1.5f), new(depth + 3f, 4.6f)],
            RouteMove.CornerPost => [default, new(depth * 0.40f, 0f), new(depth * 0.55f, 1.4f), new(depth * 0.85f, -0.6f), new(depth + 1.5f, -3.8f)],
            RouteMove.Comeback => [default, new(depth * 0.5f, 0f), new(depth + 0.8f, 0f), new(depth - 1.6f, 1.7f)],
            _ => [default, new(2.6f, -0.1f), new(3.4f, -1.5f), new(3.1f, 1.6f), new(3.3f, 4.6f)]
        };
        line.CopyTo(points);
        return line.Length;
    }
}

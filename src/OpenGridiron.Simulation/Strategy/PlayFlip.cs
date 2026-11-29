// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Strategy;

/// <summary>
/// Deterministic lateral mirror of an offensive play definition (#11). The play frame follows ADR-019: the offense
/// attacks <c>+X</c> and play-frame <c>+Y</c> is its left, so a flip negates only the lateral component of every
/// alignment, assignment landmark and authored motion. Slot numbers, roles, eligibility, assignment kinds, route
/// vocabulary, depths and read targets never change.
/// <para>
/// The mirrored definition is re-validated with <see cref="PlayDefinition.Validate"/> and the snap formation rules
/// before it can be committed, so a flip can never create a formation the authored content could not declare. The
/// authored definition is never mutated; callers apply the result once to the raw playbook entry.
/// </para>
/// </summary>
public static class PlayFlip
{
    private const float LineToleranceMeters = 0.3f;

    /// <summary>Returns the mirrored definition, or false with a reason when it would be illegal.</summary>
    public static bool TryApply(PlayDefinition offense, out PlayDefinition mirrored, out string reason)
    {
        ArgumentNullException.ThrowIfNull(offense);
        try
        {
            mirrored = Apply(offense);
            reason = string.Empty;
            return true;
        }
        catch (ArgumentException exception)
        {
            mirrored = offense;
            reason = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Mirrors the play across the play-frame lateral axis. Throws <see cref="ArgumentException"/> when the resulting
    /// definition or snap formation is illegal. Idempotent only with respect to the authored input; applying it to an
    /// already mirrored definition would flip it back, so the authority always applies it to the raw playbook entry.
    /// </summary>
    public static PlayDefinition Apply(PlayDefinition offense)
    {
        ArgumentNullException.ThrowIfNull(offense);
        offense.Validate();

        PlaySlot[] slots = [.. offense.Slots
            .OrderBy(static slot => slot.Slot)
            .Select(static slot => slot with { AlignmentMeters = Mirror(slot.AlignmentMeters) })];
        PlayAssignment[] assignments = [.. offense.Assignments
            .OrderBy(static assignment => assignment.Slot)
            .Select(static assignment => assignment with { ZoneCenter = Mirror(assignment.ZoneCenter) })];
        IReadOnlyList<PlayMotion>? motion = offense.Motion is { Count: > 0 }
            ? [.. offense.Motion.Select(static authored => authored with
            {
                AlignmentMeters = Mirror(authored.AlignmentMeters)
            })]
            : null;

        PlayDefinition flipped = offense with
        {
            Slots = slots,
            Assignments = assignments,
            Motion = motion
        };
        flipped.Validate();
        ValidateUnchangedIdentity(offense, flipped);
        ValidateSnapFormation(flipped);
        return flipped;
    }

    /// <summary>The source play's slot, role and eligibility are never changed by a mirror.</summary>
    private static void ValidateUnchangedIdentity(PlayDefinition source, PlayDefinition flipped)
    {
        if (source.Slots.Count != flipped.Slots.Count || source.Assignments.Count != flipped.Assignments.Count)
        {
            throw new ArgumentException("A play flip cannot add or remove slots or assignments.");
        }

        var sourceBySlot = source.Slots.ToDictionary(static slot => slot.Slot);
        foreach (PlaySlot after in flipped.Slots)
        {
            if (!sourceBySlot.TryGetValue(after.Slot, out PlaySlot? before) ||
                before.Role != after.Role || before.Eligible != after.Eligible)
            {
                throw new ArgumentException("A play flip cannot change slot identity, role or eligibility.");
            }
        }
    }

    /// <summary>
    /// The same logical snap rules <c>AlignmentValidator</c> applies to committed player centers: eleven players,
    /// at least seven on the line and eligible ends. Playing-field X is the authored depth from the line, so the
    /// mirrored play keeps the line count while swapping which side of the ball is strong.
    /// </summary>
    private static void ValidateSnapFormation(PlayDefinition play)
    {
        if (play.Slots.Count != 11)
        {
            throw new ArgumentException("A flipped exhibition play needs eleven slots.");
        }

        PlaySlot[] line = [.. play.Slots
            .Where(static slot => MathF.Abs(slot.AlignmentMeters.X) <= LineToleranceMeters)
            .OrderBy(static slot => slot.AlignmentMeters.Y)
            .ThenBy(static slot => slot.Slot)];
        if (line.Length < 7 || play.Slots.Count - line.Length > 4)
        {
            throw new ArgumentException("A flipped play needs seven players on the line and at most four in the backfield.");
        }

        if (!line[0].Eligible || !line[^1].Eligible)
        {
            throw new ArgumentException("A flipped play needs eligible ends on the line.");
        }
    }

    private static Vector2 Mirror(Vector2 point) => new(point.X, -point.Y);
}

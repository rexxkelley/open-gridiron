// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// Commits authored and manual pre-snap receiver motion into the play's execution alignment. Validation and
/// application delegate to <see cref="PlayDefinition.Validate"/> so a manual command can never reach the
/// authority with an alignment or eligibility rule that authored content could not satisfy. Motion is a
/// one-time, pre-snap relocation; it never moves a player during the live play and never changes personnel.
/// </summary>
public static class PreSnapMotion
{
    /// <summary>True when an eligible slot may be motioned: a receiver, tight end or back.</summary>
    public static bool IsMovableSlot(PlaySlot slot)
    {
        ArgumentNullException.ThrowIfNull(slot);
        return slot.Eligible && PlayMotion.IsMovableRole(slot.Role);
    }

    /// <summary>
    /// Validates <paramref name="motion"/> as the single pre-snap motion of <paramref name="offense"/>.
    /// A play that already authors motion therefore rejects a second, manual motion for the same snap.
    /// </summary>
    public static bool TryValidate(PlayDefinition offense, PlayMotion motion, out string reason)
    {
        ArgumentNullException.ThrowIfNull(offense);
        ArgumentNullException.ThrowIfNull(motion);
        if (offense.Motion is not null)
        {
            reason = "The called play already authors a pre-snap motion.";
            return false;
        }

        try
        {
            var candidate = offense with { Motion = [motion] };
            candidate.Validate();
            reason = string.Empty;
            return true;
        }
        catch (ArgumentException exception)
        {
            reason = exception.Message;
            return false;
        }
    }

    /// <summary>
    /// Returns the play with <paramref name="motion"/> committed to its slot alignment. The returned definition
    /// has no pending authored motion, so rebuilding a prepared play cannot apply the same motion twice.
    /// </summary>
    public static PlayDefinition Apply(PlayDefinition offense, PlayMotion motion)
    {
        ArgumentNullException.ThrowIfNull(offense);
        ArgumentNullException.ThrowIfNull(motion);
        PlayDefinition baseline = offense with { Motion = null };
        if (!TryValidate(baseline, motion, out string reason))
        {
            throw new ArgumentException(reason, nameof(motion));
        }

        var slots = new PlaySlot[baseline.Slots.Count];
        for (int index = 0; index < slots.Length; index++)
        {
            PlaySlot slot = baseline.Slots[index];
            slots[index] = slot.Slot == motion.Slot
                ? slot with { AlignmentMeters = motion.AlignmentMeters }
                : slot;
        }

        return baseline with { Slots = Array.AsReadOnly(slots) };
    }

    /// <summary>Commits the play's authored motion, when present, into the alignments the play executes from.</summary>
    internal static PlayDefinition CommitAuthoredMotion(PlayDefinition offense)
    {
        ArgumentNullException.ThrowIfNull(offense);
        return offense.Motion is { Count: 1 } motion ? Apply(offense, motion[0]) : offense;
    }
}

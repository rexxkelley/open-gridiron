// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// Validates and commits the additive #23 pre-snap defensive alignment override. Repositioning is a pure alignment
/// adjustment: it moves exactly one listed defender in the play frame after strength alignment, never touches the
/// offense, and leaves every assignment, man target, zone landmark and depth authored. Snap legality is still
/// adjudicated from the committed roster by <see cref="Rules.AlignmentValidator"/>.
/// </summary>
public static class PreSnapReposition
{
    /// <summary>Shortest legal adjustment so a request cannot be a no-op.</summary>
    public const float MinimumDisplacementMeters = 0.5f;

    /// <summary>Longest legal adjustment so a request cannot teleport a defender across the formation.</summary>
    public const float MaximumDisplacementMeters = 12f;

    /// <summary>
    /// Front of the defensive neutral zone in play-frame meters. Shared with the snap checker, which flags a defender
    /// whose play-frame depth is less than this value.
    /// </summary>
    public const float NeutralZoneFrontMeters = AlignmentValidator.NeutralZoneFrontMeters;

    /// <summary>Minimum spacing kept from every offensive alignment so a defender cannot line up on an opponent.</summary>
    public const float MinimumOffensiveSpacingMeters = 0.9f;

    private const float FieldLimitMarginMeters = 0.001f;

    /// <summary>Defensive roles eligible for a pre-snap adjustment: linemen, linebackers and defensive backs.</summary>
    public static bool IsRepositionableRole(PositionRole role) => role is PositionRole.End or
        PositionRole.DefensiveTackle or PositionRole.Linebacker or PositionRole.Cornerback or PositionRole.Safety;

    /// <summary>
    /// Admission validation. Resolves the defense exactly as the prepared play will and validates the request against
    /// that committed alignment, so a strength call cannot make an accepted request stale before the snap.
    /// </summary>
    public static bool TryValidate(PlayDefinition offense, PlayDefinition defense, DefensiveStrengthCall call,
        int playerId, Vector2 alignmentMeters, out string reason) =>
        TryValidate(offense, defense, call, playerId, alignmentMeters, 0f, 1, out reason);

    /// <summary>
    /// Admission validation at the actual scrimmage spot. The play-frame destination is translated with
    /// <paramref name="attackSign"/> before the field-boundary check so a goal-line request cannot commit a point
    /// beyond the end line.
    /// </summary>
    public static bool TryValidate(PlayDefinition offense, PlayDefinition defense, DefensiveStrengthCall call,
        int playerId, Vector2 alignmentMeters, float lineOfScrimmageXMeters, int attackSign, out string reason,
        float ballSpotYMeters = 0f)
    {
        ArgumentNullException.ThrowIfNull(offense);
        ArgumentNullException.ThrowIfNull(defense);
        if (!Enum.IsDefined(call))
        {
            reason = "The defensive strength call must be defined.";
            return false;
        }

        if (attackSign is not (-1 or 1) || !float.IsFinite(lineOfScrimmageXMeters))
        {
            reason = "The scrimmage spot and direction must be valid.";
            return false;
        }

        PlayDefinition aligned = DefensiveStrength.AlignDefense(
            new PlayOptions(offense, defense) { DefensiveStrengthCall = call }, out _);
        return TryValidate(offense, aligned, new DefenderAlignmentOverride(playerId, alignmentMeters),
            lineOfScrimmageXMeters, attackSign, out reason, ballSpotYMeters);
    }

    /// <summary>
    /// Validates a request against the exact strength-aligned defense the play will execute. The defender must be a
    /// listed defensive player, the destination must be in the play frame outside the neutral zone and inside the
    /// field, within the bounded adjustment distance, and clear of every offensive alignment.
    /// </summary>
    public static bool TryValidate(PlayDefinition offense, PlayDefinition defense,
        DefenderAlignmentOverride reposition, out string reason) =>
        TryValidate(offense, defense, reposition, 0f, 1, out reason);

    /// <summary>
    /// Validates a request against the exact strength-aligned defense the play will execute at the given scrimmage
    /// spot and direction.
    /// </summary>
    public static bool TryValidate(PlayDefinition offense, PlayDefinition defense,
        DefenderAlignmentOverride reposition, float lineOfScrimmageXMeters, int attackSign, out string reason,
        float ballSpotYMeters = 0f)
    {
        ArgumentNullException.ThrowIfNull(offense);
        ArgumentNullException.ThrowIfNull(defense);
        ArgumentNullException.ThrowIfNull(reposition);
        if (!TryFindDefender(offense, defense, reposition.PlayerId, out PlaySlot defender, out reason))
        {
            return false;
        }

        Vector2 target = reposition.AlignmentMeters;
        if (!float.IsFinite(target.X) || !float.IsFinite(target.Y) ||
            MathF.Abs(target.X) > 60 || MathF.Abs(target.Y) > 40)
        {
            reason = "The defensive alignment must be finite and bounded.";
            return false;
        }

        if (attackSign is not (-1 or 1) || !float.IsFinite(lineOfScrimmageXMeters))
        {
            reason = "The scrimmage spot and direction must be valid.";
            return false;
        }

        float endLineLimit = (float)FieldDimensions.Reference.EndLineXMeters - FieldLimitMarginMeters;
        float sidelineLimit = (float)FieldDimensions.Reference.SidelineYMeters - FieldLimitMarginMeters;
        if (target.X < NeutralZoneFrontMeters)
        {
            reason = "A defender cannot align in or beyond the neutral zone.";
            return false;
        }

        float worldX = lineOfScrimmageXMeters + attackSign * target.X;
        float worldY = ballSpotYMeters + attackSign * target.Y;
        if (worldX > endLineLimit || worldX < -endLineLimit || MathF.Abs(worldY) > sidelineLimit)
        {
            reason = "A defender must align inside the field.";
            return false;
        }

        float displacement = Vector2.Distance(defender.AlignmentMeters, target);
        if (displacement < MinimumDisplacementMeters || displacement > MaximumDisplacementMeters)
        {
            reason = "A defensive adjustment must move between 0.5 and 12 meters.";
            return false;
        }

        foreach (PlaySlot slot in offense.Slots)
        {
            if (Vector2.Distance(slot.AlignmentMeters, target) < MinimumOffensiveSpacingMeters)
            {
                reason = "A defender cannot align on an offensive player.";
                return false;
            }
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>
    /// Returns the strength-aligned defense with exactly <paramref name="reposition"/> committed. Every other slot and
    /// every assignment is preserved by reference semantics; the authored definition is never mutated.
    /// </summary>
    public static PlayDefinition Apply(PlayDefinition offense, PlayDefinition defense,
        DefenderAlignmentOverride reposition, float lineOfScrimmageXMeters = 0f, int attackSign = 1,
        float ballSpotYMeters = 0f)
    {
        ArgumentNullException.ThrowIfNull(reposition);
        if (!TryValidate(offense, defense, reposition, lineOfScrimmageXMeters, attackSign, out string reason,
            ballSpotYMeters))
        {
            throw new ArgumentException(reason, nameof(reposition));
        }

        PlaySlot[] sorted = [.. defense.Slots.OrderBy(static slot => slot.Slot)];
        PlaySlot selected = sorted[reposition.PlayerId - offense.Slots.Count - 1];
        var slots = new PlaySlot[defense.Slots.Count];
        for (int index = 0; index < slots.Length; index++)
        {
            PlaySlot slot = defense.Slots[index];
            slots[index] = slot.Slot == selected.Slot
                ? slot with { AlignmentMeters = reposition.AlignmentMeters }
                : slot;
        }

        return defense with { Slots = slots };
    }

    /// <summary>
    /// Maps the play-local player identity onto the defensive roster order the runner builds. Offensive identities are
    /// rejected before any alignment math, so the command can never move an offensive player.
    /// </summary>
    private static bool TryFindDefender(PlayDefinition offense, PlayDefinition defense, int playerId,
        out PlaySlot defender, out string reason)
    {
        defender = null!;
        int index = playerId - offense.Slots.Count - 1;
        if (index < 0)
        {
            reason = "The selected player is on the offense.";
            return false;
        }

        PlaySlot[] sorted = [.. defense.Slots.OrderBy(static slot => slot.Slot)];
        if (index >= sorted.Length)
        {
            reason = "The selected player is not on the defense.";
            return false;
        }

        defender = sorted[index];
        if (!IsRepositionableRole(defender.Role))
        {
            reason = "Only defensive linemen, linebackers and defensive backs may reposition.";
            return false;
        }

        reason = string.Empty;
        return true;
    }
}

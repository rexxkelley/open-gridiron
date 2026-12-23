// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence.Coverage;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// Deterministic offensive-strength detection and defensive strength alignment (#20).
/// <para>
/// Detection reads only the observable pre-snap offensive formation in the play frame (roles and alignments). It
/// applies ordered rules: more receivers to a side; then more tight ends (inline or wing) to a side; then an offset
/// fullback; otherwise the set is balanced and resolves to the defense's authored side, <see cref="StrengthSide.Left"/>
/// (play-frame <c>+Y</c>).
/// </para>
/// <para>
/// Base defensive calls are authored against a <see cref="StrengthSide.Left"/> (<c>+Y</c>) strength. When the applied
/// side is <see cref="StrengthSide.Right"/>, an eligible defense is reflected across the ball: front, zone and
/// contain alignments and landmarks negate their lateral offset. Man defenders on a detached receiver keep their
/// authored target and depth and align over that receiver; man defenders on a back or tight end reflect like the
/// front, so box counts are preserved. Assignment kinds, targets and depths are never changed. Calls without coverage
/// assignments (special teams and pure pressure looks) are not eligible and keep their authored alignment.
/// </para>
/// </summary>
public static class DefensiveStrength
{
    /// <summary>Side the base defensive content is authored against.</summary>
    public const StrengthSide AuthoredSide = StrengthSide.Left;

    /// <summary>Players within this lateral distance of the ball are on neither side.</summary>
    private const float CenterToleranceMeters = 0.25f;

    /// <summary>Backs deeper than this behind the line who stay inside the box are backfield, not receivers.</summary>
    private const float BackfieldDepthMeters = 2.0f;

    /// <summary>Lateral half-width of the box that keeps a deep back in the backfield.</summary>
    private const float BoxHalfWidthMeters = 4.0f;

    /// <summary>A man target this far from the ball (and not deep in the backfield) is a detached receiver.</summary>
    private const float DetachedReceiverMeters = 5.5f;

    /// <summary>Minimum planar spacing kept between defenders after alignment.</summary>
    internal const float MinimumDefenderSpacingMeters = 0.9f;

    private const float SpacingDepthStepMeters = 1.0f;
    private const float SidelineMarginMeters = 1.0f;

    /// <summary>Detects strength from an offensive play definition's authored alignment.</summary>
    public static (StrengthSide Side, StrengthReason Reason) Detect(PlayDefinition offense)
    {
        ArgumentNullException.ThrowIfNull(offense);
        return Detect(offense.Slots);
    }

    /// <summary>
    /// Detects strength from observed offensive slots in the play frame. Callers that move players pre-snap pass the
    /// current observed alignment, so the same rules re-evaluate after any relocation.
    /// </summary>
    public static (StrengthSide Side, StrengthReason Reason) Detect(IReadOnlyList<PlaySlot> offenseSlots)
    {
        ArgumentNullException.ThrowIfNull(offenseSlots);
        float ball = 0f;
        for (int i = 0; i < offenseSlots.Count; i++)
        {
            if (offenseSlots[i].Role == PositionRole.Center)
            {
                ball = offenseSlots[i].AlignmentMeters.Y;
                break;
            }
        }

        int receiversLeft = 0, receiversRight = 0, endsLeft = 0, endsRight = 0, fullbackLeft = 0, fullbackRight = 0;
        for (int i = 0; i < offenseSlots.Count; i++)
        {
            PlaySlot slot = offenseSlots[i];
            if (slot.Role is not (PositionRole.Receiver or PositionRole.TightEnd or PositionRole.RunningBack or
                PositionRole.Fullback))
            {
                continue;
            }

            float lateral = slot.AlignmentMeters.Y - ball;
            if (MathF.Abs(lateral) <= CenterToleranceMeters)
            {
                continue;
            }

            bool left = lateral > 0f;
            bool backfield = slot.AlignmentMeters.X <= -BackfieldDepthMeters && MathF.Abs(lateral) < BoxHalfWidthMeters;
            if (backfield)
            {
                if (slot.Role == PositionRole.Fullback)
                {
                    if (left) fullbackLeft++; else fullbackRight++;
                }

                continue;
            }

            if (left) receiversLeft++; else receiversRight++;
            if (slot.Role == PositionRole.TightEnd)
            {
                if (left) endsLeft++; else endsRight++;
            }
        }

        if (receiversLeft != receiversRight)
        {
            return (receiversLeft > receiversRight ? StrengthSide.Left : StrengthSide.Right, StrengthReason.ReceiverCount);
        }

        if (endsLeft != endsRight)
        {
            return (endsLeft > endsRight ? StrengthSide.Left : StrengthSide.Right, StrengthReason.TightEnd);
        }

        if (fullbackLeft != fullbackRight)
        {
            return (fullbackLeft > fullbackRight ? StrengthSide.Left : StrengthSide.Right, StrengthReason.OffsetFullback);
        }

        return (AuthoredSide, StrengthReason.Balanced);
    }

    /// <summary>A defense mirrors only when it has coverage and no offensive-style (return) assignments.</summary>
    public static bool IsEligible(PlayDefinition defense)
    {
        ArgumentNullException.ThrowIfNull(defense);
        bool coverage = false;
        foreach (PlayAssignment assignment in defense.Assignments)
        {
            switch (assignment.Kind)
            {
                case AssignmentKind.ManCover or AssignmentKind.ZoneCover:
                    coverage = true;
                    break;
                case AssignmentKind.PassRoute or AssignmentKind.PassProtect or AssignmentKind.RunBlock or
                    AssignmentKind.Carry or AssignmentKind.CheckRelease:
                    return false;
            }
        }

        return coverage;
    }

    /// <summary>Resolves the authoritative strength state for a play without building it.</summary>
    public static DefensiveStrengthState Resolve(PlayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (CoveragePlaybook.Resolve(options.Defense.Id) is not null)
        {
            _ = AlignDefense(options, out DefensiveStrengthState state);
            return state;
        }
        return Resolve(options.Offense, options.Defense, options.DefensiveStrengthCall);
    }

    internal static DefensiveStrengthState Resolve(
        PlayDefinition offense, PlayDefinition defense, DefensiveStrengthCall call)
    {
        if (!Enum.IsDefined(call))
        {
            throw new ArgumentOutOfRangeException(nameof(call));
        }

        (StrengthSide detected, StrengthReason reason) = Detect(offense);
        StrengthSide applied = call == DefensiveStrengthCall.Flip ? Opposite(detected) : detected;
        bool eligible = IsEligible(defense);
        return new DefensiveStrengthState(detected, reason, call, applied, eligible && applied != AuthoredSide, eligible);
    }

    public static StrengthSide Opposite(StrengthSide side) =>
        side == StrengthSide.Left ? StrengthSide.Right : StrengthSide.Left;

    /// <summary>Play-frame lateral sign of a side: Left is <c>+1</c>, Right is <c>−1</c>.</summary>
    public static float LateralSign(StrengthSide side) => side == StrengthSide.Left ? 1f : -1f;

    /// <summary>
    /// Authoritative defense definition after applying the resolved strength call, including reflected slot
    /// alignments and zone centers. This is the exact definition the runtime resolves for the play, exposed read-only
    /// for presentation and diagnostics. It is pure and idempotent: the authored definition is never mutated.
    /// </summary>
    public static PlayDefinition AlignedDefense(PlayOptions options) => AlignDefense(options, out _);

    /// <summary>
    /// Returns the defense definition aligned to the resolved strength. Pure and idempotent with respect to
    /// <paramref name="options"/>: the authored definition is never mutated, so freezing/rebuilding cannot double-apply.
    /// </summary>
    internal static PlayDefinition AlignDefense(PlayOptions options, out DefensiveStrengthState state)
    {
        PlayDefinition aligned = PressCoverage.Align(options, CalledDefense(options, out state));

        // #23: a manual adjustment commits after strength alignment, so the requested play-frame point is exact and
        // cannot be negated by a mirrored front. It changes alignment only; assignments stay authored.
        return options.DefenderAlignmentOverride is { } moved
            ? PreSnapReposition.Apply(options.Offense, aligned, moved,
                options.LineOfScrimmageXMeters, options.AttackSign, options.BallSpotYMeters)
            : aligned;
    }

    /// <summary>The call on its strength, before anybody walks up to press or is moved by hand.</summary>
    internal static PlayDefinition CalledDefense(PlayOptions options, out DefensiveStrengthState state)
    {
        state = Resolve(options.Offense, options.Defense, options.DefensiveStrengthCall);
        PlayDefinition aligned;
        if (CoveragePlaybook.Resolve(options.Defense.Id, options.FieldFormat) is { } install)
        {
            PlayDefinition? coverage = CoveragePlaybook.Align(install, options, out CoverageFormation? formation);
            if (formation is not null)
            {
                StrengthSide call = ToStrengthSide(formation.Call);
                state = state with
                {
                    Detected = ToStrengthSide(formation.Strength), Reason = formation.StrengthReason,
                    Applied = call, Mirrored = call != StrengthSide.Right
                };
            }
            bool reflectTemplate = state.Applied == StrengthSide.Left;
            aligned = coverage ?? (reflectTemplate ? MirrorDefense(options with { Defense = install.Call }) : install.Call);
        }
        else if (!state.Mirrored)
        {
            aligned = options.Defense;
        }
        else
        {
            aligned = MirrorDefense(options);
        }

        return aligned;
    }

    private static StrengthSide ToStrengthSide(OffenseSide side) =>
        side == OffenseSide.Left ? StrengthSide.Left : StrengthSide.Right;

    private static PlayDefinition MirrorDefense(PlayOptions options)
    {
        PlayDefinition defense = options.Defense;
        float ball = 0f;
        var offenseBySlot = new Dictionary<int, Vector2>(options.Offense.Slots.Count);
        foreach (PlaySlot slot in options.Offense.Slots)
        {
            offenseBySlot[slot.Slot] = slot.AlignmentMeters;
            if (slot.Role == PositionRole.Center)
            {
                ball = slot.AlignmentMeters.Y;
            }
        }

        var assignmentBySlot = new Dictionary<int, PlayAssignment>(defense.Assignments.Count);
        foreach (PlayAssignment assignment in defense.Assignments)
        {
            assignmentBySlot[assignment.Slot] = assignment;
        }

        float sidelineLimit = (float)FieldDimensions.Reference.SidelineYMeters - SidelineMarginMeters;
        PlaySlot[] sorted = [.. defense.Slots.OrderBy(static slot => slot.Slot)];
        var aligned = new PlaySlot[sorted.Length];
        var manAligned = new bool[sorted.Length];
        for (int i = 0; i < sorted.Length; i++)
        {
            PlaySlot slot = sorted[i];
            Vector2 at = slot.AlignmentMeters;
            if (assignmentBySlot.TryGetValue(slot.Slot, out PlayAssignment? assignment) &&
                assignment.Kind == AssignmentKind.ManCover && assignment.TargetSlot >= 0 &&
                offenseBySlot.TryGetValue(assignment.TargetSlot, out Vector2 target) &&
                MathF.Abs(target.Y - ball) > DetachedReceiverMeters && target.X > -BackfieldDepthMeters)
            {
                // Man defenders travel with their unchanged target: same depth, lined up over the receiver.
                at = new Vector2(at.X, Math.Clamp(target.Y, -sidelineLimit, sidelineLimit));
                manAligned[i] = true;
            }
            else
            {
                at = new Vector2(at.X, -at.Y);
            }

            aligned[i] = slot with { AlignmentMeters = at };
        }

        // Reflected defenders keep their authored mutual spacing; only man defenders placed over a detached receiver can
        // crowd another defender. Resolve in slot order by stepping the later man defender deeper (off the line).
        for (int i = 0; i < aligned.Length; i++)
        {
            if (!manAligned[i])
            {
                continue;
            }

            for (int attempt = 0; attempt < 8 && Crowds(aligned, i); attempt++)
            {
                Vector2 at = aligned[i].AlignmentMeters;
                aligned[i] = aligned[i] with { AlignmentMeters = new Vector2(at.X + SpacingDepthStepMeters, at.Y) };
            }
        }

        PlayAssignment[] assignments = [.. defense.Assignments
            .OrderBy(static assignment => assignment.Slot)
            .Select(static assignment => assignment.ZoneCenter == Vector2.Zero ? assignment : assignment with
            {
                ZoneCenter = new Vector2(assignment.ZoneCenter.X, -assignment.ZoneCenter.Y)
            })];

        return defense with { Slots = aligned, Assignments = assignments };
    }

    private static bool Crowds(PlaySlot[] slots, int index)
    {
        Vector2 at = slots[index].AlignmentMeters;
        for (int j = 0; j < slots.Length; j++)
        {
            if (j != index && Vector2.Distance(at, slots[j].AlignmentMeters) < MinimumDefenderSpacingMeters)
            {
                return true;
            }
        }

        return false;
    }
}

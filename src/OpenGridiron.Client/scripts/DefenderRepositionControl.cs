// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Numerics;
using System.Text;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;

namespace OpenGridiron.Client;

/// <summary>Discrete pre-snap defensive alignment steps exposed by the #23 control.</summary>
public enum DefenderStepDirection
{
    /// <summary>Toward the line of scrimmage.</summary>
    Press,
    /// <summary>Away from the line of scrimmage.</summary>
    Drop,
    /// <summary>Play-frame left.</summary>
    Left,
    /// <summary>Play-frame right.</summary>
    Right
}

/// <summary>
/// Presentation-side projection of the #23 defensive step. It reads only the committed snapshot and mirrors the
/// alignment rules so a refusal can be explained in plain language; the authoritative
/// <see cref="ExhibitionCommandKind.RepositionDefender"/> command still validates and commits every request.
/// </summary>
internal static class DefenderRepositionControl
{
    /// <summary>One nudge in the direction pad or arrow key. The authority's shortest legal move is 0.5 m.</summary>
    internal const float StepMeters = 1f;

    private const float FieldLimitMarginMeters = 0.001f;
    private static readonly PlayerId QuarterbackId = new(1);

    internal static Vector2 Step(Vector2 target, DefenderStepDirection direction) => direction switch
    {
        DefenderStepDirection.Press => new Vector2(target.X - StepMeters, target.Y),
        DefenderStepDirection.Drop => new Vector2(target.X + StepMeters, target.Y),
        DefenderStepDirection.Left => new Vector2(target.X, target.Y + StepMeters),
        DefenderStepDirection.Right => new Vector2(target.X, target.Y - StepMeters),
        _ => target
    };

    internal static PlayerId? NextDefender(PlayOptions options, PlayerId current)
    {
        PlayerId? first = null;
        int id = options.Offense.Slots.Count;
        foreach (PlaySlot slot in options.Defense.Slots.OrderBy(static slot => slot.Slot))
        {
            id++;
            if (!PreSnapReposition.IsRepositionableRole(slot.Role))
            {
                continue;
            }

            var player = new PlayerId(id);
            first ??= player;
            if (id > current.Value)
            {
                return player;
            }
        }

        return first;
    }

    /// <summary>
    /// Reads one defender's committed play-frame alignment from the authoritative roster. The offense is
    /// identified by the quarterback's team so the projection never assumes a fixed home/away mapping.
    /// </summary>
    internal static bool TryCommittedAlignment(ExhibitionSnapshot snapshot, PlayerId playerId, out Vector2 alignment) =>
        TryCommittedAlignment(snapshot.ActivePlaySnapshot, snapshot.DownDistance, playerId, out alignment,
            snapshot.BallSpotYMeters);

    internal static bool TryCommittedAlignment(MatchSnapshot? play, DownDistanceState down, PlayerId playerId,
        out Vector2 alignment, float ballSpotYMeters = 0f)
    {
        alignment = default;
        if (play is null || play.Players.Count == 0)
        {
            return false;
        }

        PlayerSnapshot? quarterback = play.Players.FirstOrDefault(player => player.PlayerId == QuarterbackId);
        PlayerSnapshot? selected = play.Players.FirstOrDefault(player => player.PlayerId == playerId);
        if (quarterback is null || selected is null || selected.TeamId == quarterback.TeamId)
        {
            return false;
        }

        float line = ExhibitionHuddleTransition.LineX(down);
        int attackSign = down.AttackSign;
        if (attackSign is not (-1 or 1))
        {
            return false;
        }

        alignment = new Vector2((selected.PositionMeters.X - line) * attackSign,
            (selected.PositionMeters.Y - ballSpotYMeters) * attackSign);
        return float.IsFinite(alignment.X) && float.IsFinite(alignment.Y);
    }

    /// <summary>
    /// Stable fingerprint of the committed offensive alignments. Used only while a step is pending so an accepted
    /// manual motion (which publishes no play-id change) clears the stale preview before it can be confirmed.
    /// </summary>
    internal static string OffenseAlignmentFingerprint(MatchSnapshot? play)
    {
        if (play is null || play.Players.Count == 0)
        {
            return string.Empty;
        }

        PlayerSnapshot? quarterback = play.Players.FirstOrDefault(player => player.PlayerId == QuarterbackId);
        if (quarterback is null)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        foreach (PlayerSnapshot player in play.Players)
        {
            if (player.TeamId != quarterback.TeamId)
            {
                continue;
            }

            builder.Append(player.PlayerId.Value.ToString(CultureInfo.InvariantCulture))
                .Append(':')
                .Append(player.PositionMeters.X.ToString("R", CultureInfo.InvariantCulture))
                .Append(',')
                .Append(player.PositionMeters.Y.ToString("R", CultureInfo.InvariantCulture))
                .Append(';');
        }

        return builder.ToString();
    }

    /// <summary>
    /// Explains why the authority would refuse this step, or returns null when the committed alignment passes
    /// the same play-frame checks the simulation applies. This is feedback only, never a write.
    /// </summary>
    internal static string? Rejection(ExhibitionSnapshot snapshot, bool usedThisSnap, PlayerId playerId,
        Vector2 target)
    {
        if (snapshot.Phase != ExhibitionPhase.PreSnap)
        {
            return "A defender can only be stepped before the snap.";
        }

        if (usedThisSnap)
        {
            return "Only one defensive adjustment is allowed per snap.";
        }

        if (!TryCommittedAlignment(snapshot, playerId, out Vector2 current))
        {
            return "The selected player is not on the defense.";
        }

        if (!float.IsFinite(target.X) || !float.IsFinite(target.Y))
        {
            return "That alignment is not a finite field position.";
        }

        if (target.X < PreSnapReposition.NeutralZoneFrontMeters)
        {
            return "A defender cannot align in or beyond the neutral zone.";
        }

        float line = ExhibitionHuddleTransition.LineX(snapshot.DownDistance);
        int attackSign = snapshot.DownDistance.AttackSign;
        float endLineLimit = (float)FieldDimensions.Reference.EndLineXMeters - FieldLimitMarginMeters;
        float sidelineLimit = (float)FieldDimensions.Reference.SidelineYMeters - FieldLimitMarginMeters;
        float worldX = line + attackSign * target.X;
        float worldY = snapshot.BallSpotYMeters + attackSign * target.Y;
        if (worldX > endLineLimit || worldX < -endLineLimit || MathF.Abs(worldY) > sidelineLimit)
        {
            return "A defender must align inside the field.";
        }

        float displacement = Vector2.Distance(current, target);
        if (displacement < PreSnapReposition.MinimumDisplacementMeters)
        {
            return "A defensive adjustment must move at least 0.5 meters.";
        }

        if (displacement > PreSnapReposition.MaximumDisplacementMeters)
        {
            return "A defensive adjustment cannot move more than 12 meters.";
        }

        if (snapshot.ActivePlaySnapshot is { } play)
        {
            PlayerSnapshot? quarterback = play.Players.FirstOrDefault(player => player.PlayerId == QuarterbackId);
            if (quarterback is not null)
            {
                foreach (PlayerSnapshot player in play.Players)
                {
                    if (player.TeamId != quarterback.TeamId)
                    {
                        continue;
                    }

                    var offensiveAlignment = new Vector2((player.PositionMeters.X - line) * attackSign,
                        (player.PositionMeters.Y - snapshot.BallSpotYMeters) * attackSign);
                    if (Vector2.Distance(offensiveAlignment, target) <
                        PreSnapReposition.MinimumOffensiveSpacingMeters)
                    {
                        return "A defender cannot align on an offensive player.";
                    }
                }
            }
        }

        return null;
    }
}

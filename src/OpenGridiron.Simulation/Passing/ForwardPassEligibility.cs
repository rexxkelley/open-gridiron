// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Passing;

/// <summary>Authoritative reason a quarterback cannot legally initiate a forward pass on the current tick.</summary>
public enum ForwardPassIneligibilityReason
{
    None = 0,
    PlayEnded,
    BallNotPossessedByQuarterback,
    AlreadyThrown,
    PastLineOfScrimmage,
    PreviouslyCrossedLineOfScrimmage,
    NoEligibleReceivers
}

/// <summary>Authoritative legality evaluation for a throwaway (untargeted pass) intent.</summary>
public enum ThrowawayLegality
{
    LegalOutsideTackleBox = 0,
    LegalReceiverInArea,
    IllegalNotPassEligible,
    IllegalInsideTackleBoxNoReceiver,
    IllegalShortOfLineOfScrimmage
}

/// <summary>
/// Single-source-of-truth forward-pass eligibility projection derived from committed play state.
/// Drives both authoritative pass admission and client receiver prompt / runner control transitions.
/// </summary>
public readonly record struct ForwardPassState(
    bool CanThrowForwardPass,
    bool IsQuarterbackRunner,
    bool BehindLineOfScrimmage,
    bool OutsideTackleBox,
    ForwardPassIneligibilityReason Reason,
    float DistanceBehindLineOfScrimmageMeters,
    float TackleBoxHalfWidthMeters);

/// <summary>
/// Pure, deterministic forward-pass eligibility, tackle-box, throwaway, and aiming catch-point rules shared by
/// authoritative simulation and presentation consumers.
/// </summary>
public static class ForwardPassEligibility
{
    /// <summary>Quarterback center past the line of scrimmage by more than this margin becomes a runner.</summary>
    public const float LineOfScrimmageCrossingEpsilonMeters = 0.05f;

    /// <summary>Fallback half-width of the tackle box when a formation has no declared tackles.</summary>
    public const float DefaultTackleBoxHalfWidthMeters = 3.2f;

    /// <summary>Outer shoulder padding beyond each offensive tackle alignment.</summary>
    public const float TackleBoxPaddingMeters = 0.35f;

    /// <summary>Planar radius within which an eligible receiver counts as "in the area" for grounding.</summary>
    public const float ReceiverInAreaRadiusMeters = 4.5f;

    private const float MaximumPlacementMeters = 4f;
    private const float ThrowawayPastLosMeters = 4.0f;
    private const float ThrowawaySidelineInsetMeters = 0.20f;
    private const float ThrowawaySidelinePushMeters = 2.40f;
    private const float ThrowawayHeightMeters = 2.0f;
    private static readonly PlayerId QuarterbackId = new(1);

    /// <summary>
    /// Returns the sorted list of eligible receiver IDs matching the authoritative play roster,
    /// enforcing full-field line-of-scrimmage eligibility when <see cref="PlayOptions.UsesFullField"/> is set.
    /// </summary>
    public static IReadOnlyList<PlayerId> EligibleReceivers(PlayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var receivers = new List<PlayerId>(5);
        foreach (PlaySlot slot in options.Offense.Slots)
        {
            if (slot.Slot <= 0)
            {
                continue;
            }

            bool eligible = options.UsesFullField
                ? AlignmentValidator.IsEligibleReceiver(options.Offense, slot)
                : slot.Eligible;
            if (eligible)
            {
                receivers.Add(new PlayerId(slot.Slot + 1));
            }
        }

        receivers.Sort(static (a, b) => a.Value.CompareTo(b.Value));
        return receivers;
    }

    /// <summary>True when <paramref name="player"/> is an eligible offensive receiver for <paramref name="options"/>.</summary>
    public static bool IsEligibleReceiver(PlayOptions options, PlayerId player)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (player.Value <= 1)
        {
            return false;
        }

        int targetSlot = player.Value - 1;
        foreach (PlaySlot slot in options.Offense.Slots)
        {
            if (slot.Slot == targetSlot)
            {
                return options.UsesFullField
                    ? AlignmentValidator.IsEligibleReceiver(options.Offense, slot)
                    : slot.Eligible;
            }
        }

        return false;
    }

    /// <summary>Returns the play-local lateral bounds [MinY, MaxY] of the offensive tackle box.</summary>
    public static (float MinY, float MaxY) GetTackleBoxLateralBounds(PlayDefinition offense)
    {
        ArgumentNullException.ThrowIfNull(offense);
        float minY = float.PositiveInfinity;
        float maxY = float.NegativeInfinity;
        bool foundTackle = false;
        foreach (PlaySlot slot in offense.Slots)
        {
            if (slot.Role == PositionRole.Tackle)
            {
                foundTackle = true;
                minY = MathF.Min(minY, slot.AlignmentMeters.Y);
                maxY = MathF.Max(maxY, slot.AlignmentMeters.Y);
            }
        }

        if (!foundTackle)
        {
            return (-DefaultTackleBoxHalfWidthMeters, DefaultTackleBoxHalfWidthMeters);
        }

        return (minY - TackleBoxPaddingMeters, maxY + TackleBoxPaddingMeters);
    }

    /// <summary>True when the quarterback's committed position has crossed past the line of scrimmage.</summary>
    public static bool HasQuarterbackCrossedLineOfScrimmage(PlayOptions options, PlayerSnapshot quarterback)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(quarterback);
        GetScrimmageFrame(options, out float los, out int attackSign);
        float advance = (quarterback.PositionMeters.X - los) * attackSign;
        return advance > LineOfScrimmageCrossingEpsilonMeters;
    }

    /// <summary>True when the quarterback's committed lateral position is outside the tackle box.</summary>
    public static bool IsOutsideTackleBox(PlayOptions options, PlayerSnapshot quarterback)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(quarterback);
        GetScrimmageFrame(options, out _, out int attackSign);
        (float minY, float maxY) = GetTackleBoxLateralBounds(options.Offense);
        float playY = quarterback.PositionMeters.Y * attackSign;
        return playY < minY || playY > maxY;
    }

    /// <summary>
    /// Evaluates forward-pass eligibility for the quarterback on a committed play snapshot. A snapshot-only caller
    /// (presentation) has no crossing latch, so a published Scramble trace also counts as a crossing.
    /// </summary>
    public static ForwardPassState Evaluate(
        PlayOptions options,
        MatchSnapshot snapshot,
        bool previouslyCrossedLineOfScrimmage = false,
        bool forwardPassThrown = false) =>
        EvaluateCore(options, snapshot, previouslyCrossedLineOfScrimmage ? true : null, forwardPassThrown);

    /// <summary>
    /// The authority's evaluation: its tracked crossing latch is used as-is, because escaping the pocket (a
    /// Scramble trace) is not crossing the line (D-044 fix 2, D-058f).
    /// </summary>
    internal static ForwardPassState EvaluateAuthoritative(
        PlayOptions options, MatchSnapshot snapshot, bool crossedLineOfScrimmage, bool forwardPassThrown) =>
        EvaluateCore(options, snapshot, crossedLineOfScrimmage, forwardPassThrown);

    private static ForwardPassState EvaluateCore(
        PlayOptions options,
        MatchSnapshot snapshot,
        bool? previouslyCrossedLineOfScrimmage,
        bool forwardPassThrown)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(snapshot);
        GetScrimmageFrame(options, out float los, out int attackSign);
        (float minY, float maxY) = GetTackleBoxLateralBounds(options.Offense);
        float halfWidth = MathF.Max(MathF.Abs(minY), MathF.Abs(maxY));

        PlayerSnapshot? quarterback = FindPlayer(snapshot, QuarterbackId);
        float distanceBehind = quarterback is not null
            ? (los - quarterback.PositionMeters.X) * attackSign
            : 0f;
        bool behindLos = quarterback is not null && distanceBehind >= -LineOfScrimmageCrossingEpsilonMeters;
        bool outsideBox = quarterback is not null && IsOutsideTackleBox(options, quarterback);

        if (snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
        {
            return new ForwardPassState(false, false, behindLos, outsideBox,
                ForwardPassIneligibilityReason.PlayEnded, distanceBehind, halfWidth);
        }

        PassingSnapshot? passing = snapshot.Passing;
        if (passing is null || passing.Ball.Phase != BallPhase.Possessed || passing.Ball.Owner != QuarterbackId ||
            quarterback is null)
        {
            return new ForwardPassState(false, false, behindLos, outsideBox,
                ForwardPassIneligibilityReason.BallNotPossessedByQuarterback, distanceBehind, halfWidth);
        }

        bool alreadyThrown = forwardPassThrown ||
            passing.Diagnostics.ReleaseVelocityMetersPerSecond != default ||
            passing.Diagnostics.Outcome != PassOutcome.None;
        if (alreadyThrown)
        {
            return new ForwardPassState(false, true, behindLos, outsideBox,
                ForwardPassIneligibilityReason.AlreadyThrown, distanceBehind, halfWidth);
        }

        if (!behindLos)
        {
            return new ForwardPassState(false, true, false, outsideBox,
                ForwardPassIneligibilityReason.PastLineOfScrimmage, distanceBehind, halfWidth);
        }

        // The authority passes its tracked crossing; escaping the pocket is not crossing the line. Only a
        // snapshot-only caller (presentation) infers a crossing from the published Scramble trace, which the
        // runtime also uses for a CPU escape behind the line, so that inference is not authoritative.
        bool crossedAndRetreated = previouslyCrossedLineOfScrimmage ??
            snapshot.Intelligence?.BallDecision == DecisionTrace.Scramble;
        if (crossedAndRetreated)
        {
            return new ForwardPassState(false, true, true, outsideBox,
                ForwardPassIneligibilityReason.PreviouslyCrossedLineOfScrimmage, distanceBehind, halfWidth);
        }

        if (!HasAnyEligibleReceiver(options))
        {
            return new ForwardPassState(false, true, true, outsideBox,
                ForwardPassIneligibilityReason.NoEligibleReceivers, distanceBehind, halfWidth);
        }

        return new ForwardPassState(true, false, true, outsideBox,
            ForwardPassIneligibilityReason.None, distanceBehind, halfWidth);
    }

    /// <summary>Convenience check for whether the quarterback may legally initiate a forward pass right now.</summary>
    public static bool CanThrowForwardPass(
        PlayOptions options,
        MatchSnapshot snapshot,
        bool previouslyCrossedLineOfScrimmage = false,
        bool forwardPassThrown = false) =>
        Evaluate(options, snapshot, previouslyCrossedLineOfScrimmage, forwardPassThrown).CanThrowForwardPass;

    internal static bool CanThrowForwardPassAuthoritative(
        PlayOptions options, MatchSnapshot snapshot, bool crossedLineOfScrimmage, bool forwardPassThrown) =>
        EvaluateAuthoritative(options, snapshot, crossedLineOfScrimmage, forwardPassThrown).CanThrowForwardPass;

    /// <summary>
    /// Evaluates whether an untargeted throwaway intent (<see cref="BallIntent.Receiver"/> is null and
    /// <see cref="BallIntent.TargetMeters"/> is set) is legal under tackle-box, line-of-scrimmage, and
    /// receiver-in-area intentional-grounding rules.
    /// </summary>
    public static ThrowawayLegality EvaluateThrowaway(
        PlayOptions options,
        MatchSnapshot snapshot,
        BallIntent intent,
        bool previouslyCrossedLineOfScrimmage = false,
        bool forwardPassThrown = false) =>
        EvaluateThrowawayCore(options, snapshot, intent, previouslyCrossedLineOfScrimmage ? true : null,
            forwardPassThrown);

    internal static ThrowawayLegality EvaluateThrowawayAuthoritative(PlayOptions options, MatchSnapshot snapshot,
        BallIntent intent, bool crossedLineOfScrimmage, bool forwardPassThrown) =>
        EvaluateThrowawayCore(options, snapshot, intent, crossedLineOfScrimmage, forwardPassThrown);

    private static ThrowawayLegality EvaluateThrowawayCore(
        PlayOptions options,
        MatchSnapshot snapshot,
        BallIntent intent,
        bool? previouslyCrossedLineOfScrimmage,
        bool forwardPassThrown)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(snapshot);
        if (intent.Kind != BallActionKind.Pass || !intent.TargetMeters.HasValue)
        {
            return ThrowawayLegality.IllegalNotPassEligible;
        }

        ForwardPassState state = EvaluateCore(options, snapshot, previouslyCrossedLineOfScrimmage, forwardPassThrown);
        if (!state.CanThrowForwardPass)
        {
            return ThrowawayLegality.IllegalNotPassEligible;
        }

        GetScrimmageFrame(options, out float los, out int attackSign);
        Vector3 effectiveTarget = intent.TargetMeters.Value + ClampPlacement(intent.PlacementMeters);

        // An eligible receiver within the target vicinity makes the pass a targeted throw, not grounding.
        if (HasEligibleReceiverInArea(options, snapshot, effectiveTarget))
        {
            return ThrowawayLegality.LegalReceiverInArea;
        }

        if (!state.OutsideTackleBox)
        {
            return ThrowawayLegality.IllegalInsideTackleBoxNoReceiver;
        }

        float targetAdvance = (effectiveTarget.X - los) * attackSign;
        if (targetAdvance < 0f)
        {
            return ThrowawayLegality.IllegalShortOfLineOfScrimmage;
        }

        return ThrowawayLegality.LegalOutsideTackleBox;
    }

    /// <summary>True when a throwaway legality result permits the pass without intentional grounding.</summary>
    public static bool IsLegalThrowaway(ThrowawayLegality legality) =>
        legality is ThrowawayLegality.LegalOutsideTackleBox or ThrowawayLegality.LegalReceiverInArea;

    /// <summary>
    /// True when an untargeted pass intent aims on or outside the sidelines or end lines (a deliberate throwaway).
    /// </summary>
    public static bool IsOutOfBoundsThrowaway(BallIntent intent)
    {
        if (intent.Kind != BallActionKind.Pass || intent.Receiver.HasValue || !intent.TargetMeters.HasValue)
        {
            return false;
        }

        Vector3 effective = intent.TargetMeters.Value + ClampPlacement(intent.PlacementMeters);
        float sideline = (float)FieldDimensions.Reference.SidelineYMeters;
        float endLine = (float)FieldDimensions.Reference.EndLineXMeters;
        return MathF.Abs(effective.Y) >= sideline || MathF.Abs(effective.X) >= endLine;
    }

    /// <summary>
    /// Builds a canonical throwaway <see cref="BallIntent"/> aimed past the line of scrimmage and out of
    /// bounds over the nearest sideline. Authoritative simulation still validates legality (e.g. tackle box).
    /// </summary>
    public static BallIntent? BuildThrowawayIntent(PlayOptions options, MatchSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(snapshot);
        PlayerSnapshot? quarterback = FindPlayer(snapshot, QuarterbackId);
        if (quarterback is null)
        {
            return null;
        }

        GetScrimmageFrame(options, out float los, out int attackSign);
        float sideline = (float)FieldDimensions.Reference.SidelineYMeters;
        float endLine = (float)FieldDimensions.Reference.EndLineXMeters - 1.0f;

        // Throw toward the sideline the quarterback is closer to (tie-break to the QB's throwing-arm right).
        float sideSign = MathF.Abs(quarterback.PositionMeters.Y) > 0.05f
            ? MathF.Sign(quarterback.PositionMeters.Y)
            : -attackSign;
        float targetX = Math.Clamp(los + attackSign * ThrowawayPastLosMeters, -endLine, endLine);
        float targetY = sideSign * (sideline - ThrowawaySidelineInsetMeters);
        var target = new Vector3(targetX, targetY, ThrowawayHeightMeters);
        var pushOut = new Vector2(0f, sideSign * ThrowawaySidelinePushMeters);
        return new BallIntent(BallActionKind.Pass, Receiver: null, Style: PassStyle.Bullet,
            PlacementMeters: pushOut, TargetMeters: target);
    }

    /// <summary>
    /// Presentation-safe projected catch point for an aimed throw to <paramref name="target"/> with
    /// <paramref name="style"/> and bounded directional <paramref name="passLeadMeters"/>.
    /// </summary>
    public static Vector3? ProjectCatchPoint(
        PlayOptions options,
        MatchSnapshot snapshot,
        PlayerId target,
        PassStyle style,
        Vector2 passLeadMeters)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(snapshot);
        PlayerSnapshot? quarterback = FindPlayer(snapshot, QuarterbackId);
        PlayerSnapshot? receiver = FindPlayer(snapshot, target);
        if (quarterback is null || receiver is null)
        {
            return null;
        }

        Vector3 origin = quarterback.PositionMeters + Vector3.UnitZ * 1.55f;
        Vector3 clampedLead = ClampPlacement(passLeadMeters);
        Vector3 requested = new Vector3(receiver.PositionMeters.X, receiver.PositionMeters.Y, 1.35f) + clampedLead;
        float flightSeconds = Quarterback.EstimateFlightSeconds(
            origin, requested, style, 0f, QuarterbackAttributes.Reference, FootballProperties.Reference, 1f / 60f);
        float clampedHorizon = Math.Clamp(flightSeconds, 0.12f, 1.65f);
        Vector3 projected = requested + new Vector3(
            receiver.VelocityMetersPerSecond.X * clampedHorizon * 0.85f,
            receiver.VelocityMetersPerSecond.Y * clampedHorizon * 0.85f,
            0f);

        float maxX = (float)FieldDimensions.Reference.EndLineXMeters - 0.1f;
        float maxY = (float)FieldDimensions.Reference.SidelineYMeters + 1.5f;
        return new Vector3(
            Math.Clamp(projected.X, -maxX, maxX),
            Math.Clamp(projected.Y, -maxY, maxY),
            projected.Z);
    }

    private static bool HasAnyEligibleReceiver(PlayOptions options)
    {
        foreach (PlaySlot slot in options.Offense.Slots)
        {
            if (slot.Slot <= 0)
            {
                continue;
            }

            bool eligible = options.UsesFullField
                ? AlignmentValidator.IsEligibleReceiver(options.Offense, slot)
                : slot.Eligible;
            if (eligible)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasEligibleReceiverInArea(PlayOptions options, MatchSnapshot snapshot, Vector3 target)
    {
        float radiusSquared = ReceiverInAreaRadiusMeters * ReceiverInAreaRadiusMeters;
        var targetPlanar = new Vector2(target.X, target.Y);
        foreach (PlaySlot slot in options.Offense.Slots)
        {
            if (slot.Slot <= 0)
            {
                continue;
            }

            bool eligible = options.UsesFullField
                ? AlignmentValidator.IsEligibleReceiver(options.Offense, slot)
                : slot.Eligible;
            if (!eligible)
            {
                continue;
            }

            PlayerSnapshot? receiver = FindPlayer(snapshot, new PlayerId(slot.Slot + 1));
            if (receiver is null)
            {
                continue;
            }

            var recPlanar = new Vector2(receiver.PositionMeters.X, receiver.PositionMeters.Y);
            if (Vector2.DistanceSquared(recPlanar, targetPlanar) <= radiusSquared)
            {
                return true;
            }
        }

        return false;
    }

    private static void GetScrimmageFrame(PlayOptions options, out float los, out int attackSign)
    {
        los = options.UsesFullField ? options.LineOfScrimmageXMeters : 0f;
        attackSign = options.UsesFullField ? options.AttackSign : 1;
    }

    private static Vector3 ClampPlacement(Vector2 placement)
    {
        if (!float.IsFinite(placement.X) || !float.IsFinite(placement.Y))
        {
            return Vector3.Zero;
        }

        float lengthSq = placement.LengthSquared();
        if (lengthSq <= MaximumPlacementMeters * MaximumPlacementMeters)
        {
            return new Vector3(placement.X, placement.Y, 0f);
        }

        float scale = MaximumPlacementMeters / MathF.Sqrt(lengthSq);
        return new Vector3(placement.X * scale, placement.Y * scale, 0f);
    }

    private static PlayerSnapshot? FindPlayer(MatchSnapshot snapshot, PlayerId id)
    {
        int index = id.Value - 1;
        if (index >= 0 && index < snapshot.Players.Count && snapshot.Players[index].PlayerId == id)
        {
            return snapshot.Players[index];
        }

        for (int i = 0; i < snapshot.Players.Count; i++)
        {
            if (snapshot.Players[i].PlayerId == id)
            {
                return snapshot.Players[i];
            }
        }

        return null;
    }
}

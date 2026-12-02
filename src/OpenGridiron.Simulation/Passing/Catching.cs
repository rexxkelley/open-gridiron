// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Passing;

/// <summary>Result of sweeping the tick's ball path past one moving receiver.</summary>
internal readonly record struct CatchOpportunity(
    bool Eligible,
    float Fraction,
    float Quality,
    CatchKind Kind,
    CatchReason Reason,
    float Distance);

/// <summary>
/// Catch envelope checks and seeded execution. Eligibility is physical only; a random roll is
/// consumed exactly once for an eligible opportunity and never for an ineligible one.
/// </summary>
internal static class Catching
{
    private const float LowestCatchHeightMeters = 0.18f;
    private const float VerticalReachFactor = 0.85f;
    private const float BodyRadiusMeters = 0.35f;
    private const float PositionEpsilonMeters = 0.0001f;
    // cos(105 degrees): a receiver can reach slightly behind the shoulder but not turn away.
    private const float MinimumAlignmentCosine = -0.25881905f;
    private const float RunningSpeedMetersPerSecond = 2.5f;
    private const float OverShoulderAlignment = 0.5f;
    private const float BaseCatchSpeedMetersPerSecond = 14f;
    private const float CatchSpeedPerTracking = 12f;
    // Keep the diagnostic domain finite without rejecting any field-scale football input.
    private const float MaximumPositionMagnitudeMeters = 10_000f;
    private const float MaximumSpeedMagnitudeMetersPerSecond = 1_000f;

    /// <summary>
    /// Finds the closest relative approach within this tick and checks it against the receiver's
    /// height, reach, facing and relative-speed envelope. All returned diagnostics are finite.
    /// </summary>
    internal static CatchOpportunity Check(
        Vector3 from,
        Vector3 to,
        Vector3 ballVelocity,
        PlayerSnapshot previous,
        PlayerSnapshot current,
        PlayerPhysicalProperties physical,
        CatchAttributes skill)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(physical);
        ArgumentNullException.ThrowIfNull(skill);
        if (!IsBounded(from, MaximumPositionMagnitudeMeters) ||
            !IsBounded(to, MaximumPositionMagnitudeMeters) ||
            !IsBounded(ballVelocity, MaximumSpeedMagnitudeMetersPerSecond) ||
            !IsBounded(previous.PositionMeters, MaximumPositionMagnitudeMeters) ||
            !IsBounded(current.PositionMeters, MaximumPositionMagnitudeMeters) ||
            !IsBounded(previous.VelocityMetersPerSecond, MaximumSpeedMagnitudeMetersPerSecond) ||
            !IsBounded(current.VelocityMetersPerSecond, MaximumSpeedMagnitudeMetersPerSecond))
        {
            return new CatchOpportunity(false, 0f, 0f, CatchKind.None, CatchReason.NoOpportunity, 0f);
        }

        float reach = FiniteClamp(skill.ReachMeters, 0.35f, 1.2f, 0.92f);
        float tracking = FiniteClamp(skill.Tracking, 0f, 1f, 0.84f);
        Vector3 relativeStart = from - previous.PositionMeters;
        Vector3 relativeEnd = to - current.PositionMeters;
        Vector3 relativeTravel = relativeEnd - relativeStart;
        float highestCatchHeight = physical.HeightMeters + VerticalReachFactor * reach;
        Vector2 horizontalStart = new(relativeStart.X, relativeStart.Y);
        Vector2 horizontalTravel = new(relativeTravel.X, relativeTravel.Y);
        float travelLengthSquared = horizontalTravel.LengthSquared();
        float fraction = travelLengthSquared <= 1e-12f
            ? 0f
            : Math.Clamp(-Vector2.Dot(horizontalStart, horizontalTravel) / travelLengthSquared, 0f, 1f);

        // Restrict the planar closest point to the portion at a reachable height. A diagonal
        // ball may cross the reach envelope after its closest approach to the player's feet.
        if (MathF.Abs(relativeTravel.Z) > PositionEpsilonMeters)
        {
            float atBottom = (LowestCatchHeightMeters - relativeStart.Z) / relativeTravel.Z;
            float atTop = (highestCatchHeight - relativeStart.Z) / relativeTravel.Z;
            float entry = MathF.Max(0, MathF.Min(atBottom, atTop));
            float exit = MathF.Min(1, MathF.Max(atBottom, atTop));
            if (entry <= exit)
            {
                fraction = Math.Clamp(fraction, entry, exit);
            }
        }

        Vector3 ball = Vector3.Lerp(from, to, fraction);
        Vector3 receiver = Vector3.Lerp(previous.PositionMeters, current.PositionMeters, fraction);
        Vector3 relative = ball - receiver;
        float distance = relative.Length();
        Vector2 horizontal = new(relative.X, relative.Y);
        float horizontalDistance = horizontal.Length();
        float ballHeight = relative.Z;

        double headingDelta = FieldCoordinates.NormalizeHeadingRadians(
            current.HeadingRadians - previous.HeadingRadians);
        double heading = FieldCoordinates.NormalizeHeadingRadians(
            previous.HeadingRadians + headingDelta * fraction);
        Vector2 facing = new((float)SimMath.Cos(heading), (float)SimMath.Sin(heading));
        float alignment = horizontalDistance <= BodyRadiusMeters
            ? 1f
            : horizontalDistance <= PositionEpsilonMeters
                ? 1f
                : Vector2.Dot(facing, horizontal / horizontalDistance);

        Vector3 receiverVelocity = Vector3.Lerp(
            previous.VelocityMetersPerSecond, current.VelocityMetersPerSecond, fraction);
        Vector3 relativeVelocity = ballVelocity - receiverVelocity;
        float relativeSpeed = relativeVelocity.Length();
        float receiverSpeed = new Vector2(
            receiverVelocity.X, receiverVelocity.Y).Length();

        float maximumRelativeSpeed = BaseCatchSpeedMetersPerSecond + CatchSpeedPerTracking * tracking;
        CatchReason reason = CatchReason.None;
        int actor = current.PlayerId.Value;
        PredicateMargins.Observe(MarginSite.CatchReach, actor, horizontalDistance, reach);
        float lowestHeight = LowestCatchHeightMeters - PositionEpsilonMeters;
        float highestHeight = highestCatchHeight + PositionEpsilonMeters;
        if (PredicateMargins.Observer is not null && horizontalDistance <= reach)
        {
            PredicateMargins.Observe(MarginSite.CatchLowestHeight, actor, ballHeight, lowestHeight);
            if (ballHeight >= lowestHeight)
            {
                PredicateMargins.Observe(MarginSite.CatchHighestHeight, actor, ballHeight, highestHeight);
            }
        }

        if (horizontalDistance > reach)
        {
            reason = CatchReason.OutsideReach;
        }
        else if (ballHeight < lowestHeight)
        {
            reason = CatchReason.BelowReach;
        }
        else if (ballHeight > highestHeight)
        {
            reason = CatchReason.AboveReach;
        }
        else
        {
            PredicateMargins.Observe(MarginSite.CatchAlignment, actor, alignment, MinimumAlignmentCosine);
            if (alignment < MinimumAlignmentCosine)
            {
                reason = CatchReason.PoorAlignment;
            }
            else
            {
                PredicateMargins.Observe(MarginSite.CatchRelativeSpeed, actor, relativeSpeed, maximumRelativeSpeed);
                if (relativeSpeed > maximumRelativeSpeed)
                {
                    reason = CatchReason.TooFast;
                }
            }
        }

        bool eligible = reason == CatchReason.None;
        float horizontalQuality = 1f - Math.Clamp(horizontalDistance / reach, 0f, 1f);
        float verticalCenter = (LowestCatchHeightMeters + highestCatchHeight) * 0.5f;
        float verticalHalfSpan = (highestCatchHeight - LowestCatchHeightMeters) * 0.5f;
        float verticalQuality = verticalHalfSpan <= PositionEpsilonMeters
            ? 0f
            : 1f - Math.Clamp(MathF.Abs(ballHeight - verticalCenter) / verticalHalfSpan, 0f, 1f);
        float alignmentQuality = horizontalDistance <= BodyRadiusMeters
            ? 1f
            : Math.Clamp(
                (alignment - MinimumAlignmentCosine) / (1f - MinimumAlignmentCosine), 0f, 1f);
        float speedQuality = 1f - Math.Clamp(relativeSpeed / maximumRelativeSpeed, 0f, 1f);
        float quality = Math.Clamp(
            0.4f * horizontalQuality + 0.2f * verticalQuality +
            0.2f * alignmentQuality + 0.2f * speedQuality, 0f, 1f);
        CatchKind kind = eligible
            ? Classify(ballHeight, receiverSpeed, alignment, physical)
            : CatchKind.None;

        return new CatchOpportunity(
            eligible,
            Math.Clamp(fraction, 0f, 1f),
            quality,
            kind,
            reason,
            MathF.Max(distance, 0f));
    }

    /// <summary>Executes one eligible catch attempt. The outcome stream advances by one draw.</summary>
    internal static bool Resolve(CatchOpportunity opportunity, CatchAttributes skill, ref SplitMix64 random, int actor = -1)
    {
        ArgumentNullException.ThrowIfNull(skill);
        if (!opportunity.Eligible)
        {
            return false;
        }

        float hands = FiniteClamp(skill.Hands, 0f, 1f, 0f);
        float tracking = FiniteClamp(skill.Tracking, 0f, 1f, 0.84f);
        float quality = float.IsFinite(opportunity.Quality)
            ? Math.Clamp(opportunity.Quality, 0f, 1f)
            : 0f;
        float chance = ExecutionChance(hands, tracking, quality);
        // Consume exactly one draw for every eligible attempt, including a certain success or a
        // zero-hands failure, so the stream stays aligned with the number of executed attempts.
        double roll = random.NextUnitInterval(DrawSite.CatchExecution, actor);
        PredicateMargins.ObserveScaled(MarginSite.CatchExecutionRoll, actor, roll, chance, 1.0);
        return roll < chance;
    }

    internal static float ExecutionChance(float hands, float tracking, float quality)
    {
        float handsFactor = Math.Clamp(hands * 1.15f, 0f, 0.98f);
        float placement = 0.62f + 0.38f * SimMath.Pow(Math.Clamp(quality, 0f, 1f), 0.35f);
        float trackingFactor = 0.88f + 0.12f * Math.Clamp(tracking, 0f, 1f);
        return Math.Clamp(handsFactor * placement * trackingFactor, 0f, 0.98f);
    }

    private static CatchKind Classify(
        float ballHeight,
        float receiverSpeed,
        float alignment,
        PlayerPhysicalProperties physical)
    {
        float kneeHeight = physical.HeightMeters * 0.32f;
        float shoulderHeight = physical.HeightMeters * 0.92f;
        if (ballHeight <= kneeHeight)
        {
            return CatchKind.Low;
        }

        if (ballHeight >= shoulderHeight)
        {
            return receiverSpeed >= RunningSpeedMetersPerSecond && alignment >= OverShoulderAlignment
                ? CatchKind.OverShoulder
                : CatchKind.High;
        }

        return receiverSpeed >= RunningSpeedMetersPerSecond ? CatchKind.Running : CatchKind.Standing;
    }

    private static float FiniteClamp(float value, float minimum, float maximum, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;

    private static bool IsBounded(Vector3 value, float maximumMagnitude) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) &&
        MathF.Abs(value.X) <= maximumMagnitude &&
        MathF.Abs(value.Y) <= maximumMagnitude &&
        MathF.Abs(value.Z) <= maximumMagnitude;
}

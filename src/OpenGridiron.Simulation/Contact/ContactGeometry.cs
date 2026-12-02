// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Contact;

/// <summary>
/// Swept planar-disc collision detection for the M3 passive contact pass.
/// </summary>
/// <remarks>
/// <see cref="Detect"/> treats each <see cref="ContactBody"/> as the locomotion-proposed end-of-tick pose,
/// rewinds both centers by their proposed velocity for the frozen 60 Hz authority tick and sweeps the
/// resulting segments. <see cref="SweptFraction"/> exposes the same first-touch solve directly for callers
/// that supply the sweep's start poses. A pair that was already interpenetrating at the tick start reports
/// fraction zero. Start and end centers are clamped to the practice rectangle so a defensively
/// out-of-bounds pose cannot report geometry beyond the boundary. <see cref="ContactManifold.OverlapMeters"/>
/// is the penetration at the proposed end pose along that first-touch normal, or at least the start depth
/// for a pre-existing overlap.
/// </remarks>
internal static class ContactGeometry
{
    /// <summary>The frozen M3 authority tick. The match runner has no variable-step contact path.</summary>
    internal const float TickSeconds = 1f / 60f;

    /// <summary>Returned by <see cref="SweptFraction"/> when no first touch occurs inside the tick.</summary>
    internal const float NoContactFraction = -1f;

    /// <summary>
    /// D-064 contact slop. A pair whose start centers are inside the combined radius by no more than this depth
    /// is touching, not interpenetrating: it is a contact only while closing. A sweep from outside the radius
    /// sum registers only once it reaches this depth inside the tick. The solver's resting separations therefore
    /// never sit on a detection threshold. Mirrored as the same constant in the Rust port.
    /// </summary>
    internal const float ContactSlopMeters = 0.003f;

    private const double MinimumRelativeMotionSquared = 1e-18;
    private const float CoincidentCenterEpsilonMeters = 1e-7f;
    private const float InverseSquareRootTwo = 0.70710678f;

    /// <summary>
    /// Fills one manifold per contacting unordered slot pair in canonical order: ascending first-touch
    /// fraction, then first slot, then second slot. <paramref name="candidates"/> must have room for every
    /// pair. Bodies must use unique slots; input array order is irrelevant. Bodies outside the practice
    /// rectangle are still detected with their proposed centers clamped to the nearest in-bounds points.
    /// </summary>
    internal static int Detect(
        ReadOnlySpan<ContactBody> bodies, Span<ContactManifold> candidates, Vector2 halfExtents)
    {
        ContactValidation.ValidateHalfExtents(halfExtents);
        if (bodies.Length > ContactValidation.MaximumBodies)
        {
            throw new ArgumentException(
                $"Contact detection supports at most {ContactValidation.MaximumBodies} bodies.", nameof(bodies));
        }

        int pairCount = bodies.Length * (bodies.Length - 1) / 2;
        if (candidates.Length < pairCount)
        {
            throw new ArgumentException(
                "The candidate span must hold one manifold for every unordered body pair.", nameof(candidates));
        }

        for (int index = 0; index < bodies.Length; index++)
        {
            ContactValidation.ValidateBody(bodies[index]);
        }

        int count = 0;
        for (int firstIndex = 0; firstIndex < bodies.Length - 1; firstIndex++)
        {
            for (int secondIndex = firstIndex + 1; secondIndex < bodies.Length; secondIndex++)
            {
                ContactBody first = bodies[firstIndex];
                ContactBody second = bodies[secondIndex];
                if (first.Slot == second.Slot)
                {
                    throw new ArgumentException("Bodies must use unique slots.", nameof(bodies));
                }

                if (first.Slot > second.Slot)
                {
                    (first, second) = (second, first);
                }

                if (TryCreateManifold(first, second, halfExtents, out ContactManifold manifold))
                {
                    candidates[count++] = manifold;
                }
            }
        }

        SortCanonical(candidates[..count]);
        return count;
    }

    /// <summary>
    /// First-touch fraction of a forward sweep that starts at the supplied body poses and advances them by
    /// their velocities for <paramref name="dt"/>. This is the shared conservative-advancement primitive:
    /// <see cref="Detect"/> rewinds proposed end-of-tick poses to the tick start and applies the same
    /// first-touch solve. Returns zero for a pair that already overlaps at the start and
    /// <see cref="NoContactFraction"/> when no touch occurs inside <paramref name="dt"/>.
    /// </summary>
    internal static float SweptFraction(in ContactBody first, in ContactBody second, float dt)
    {
        ContactValidation.ValidateBody(first);
        ContactValidation.ValidateBody(second);
        ContactValidation.ValidateStepSeconds(dt, nameof(dt));

        Vector2 firstStart = ContactValidation.Planar(first.PositionMeters);
        Vector2 secondStart = ContactValidation.Planar(second.PositionMeters);
        Vector2 firstEnd = firstStart + ContactValidation.Planar(first.VelocityMetersPerSecond) * dt;
        Vector2 secondEnd = secondStart + ContactValidation.Planar(second.VelocityMetersPerSecond) * dt;
        float radius = first.CollisionRadiusMeters + second.CollisionRadiusMeters;
        return FirstTouchFraction(firstStart - secondStart, firstEnd - secondEnd, radius, first.Player.Value);
    }

    private static bool TryCreateManifold(
        in ContactBody first, in ContactBody second, Vector2 halfExtents, out ContactManifold manifold)
    {
        Vector2 firstVelocity = ContactValidation.Planar(first.VelocityMetersPerSecond);
        Vector2 secondVelocity = ContactValidation.Planar(second.VelocityMetersPerSecond);
        Vector2 firstEnd = ContactValidation.ClampPlanar(ContactValidation.Planar(first.PositionMeters), halfExtents);
        Vector2 secondEnd = ContactValidation.ClampPlanar(ContactValidation.Planar(second.PositionMeters), halfExtents);
        Vector2 firstStart = ContactValidation.ClampPlanar(firstEnd - firstVelocity * TickSeconds, halfExtents);
        Vector2 secondStart = ContactValidation.ClampPlanar(secondEnd - secondVelocity * TickSeconds, halfExtents);
        Vector2 startDelta = firstStart - secondStart;
        Vector2 endDelta = firstEnd - secondEnd;
        float radius = first.CollisionRadiusMeters + second.CollisionRadiusMeters;
        float fraction = FirstTouchFraction(startDelta, endDelta, radius, first.Player.Value);
        if (fraction < 0)
        {
            manifold = default;
            return false;
        }

        Vector2 touchDelta = Vector2.Lerp(startDelta, endDelta, fraction);
        Vector2 normal = touchDelta.LengthSquared() > CoincidentCenterEpsilonMeters * CoincidentCenterEpsilonMeters
            ? -Vector2.Normalize(touchDelta)
            : FallbackNormal(first.Slot, second.Slot);
        float separation = -Vector2.Dot(endDelta, normal);
        float overlap = radius - separation;
        if (fraction == 0)
        {
            // A pre-existing overlap reports a positive depth even if the pair separated by tick end.
            overlap = MathF.Max(overlap, radius - startDelta.Length());
        }

        overlap = Math.Clamp(overlap, 0f, 2f * radius);
        float closing = MathF.Max(0f, Vector2.Dot(firstVelocity - secondVelocity, normal));
        manifold = new ContactManifold(first.Slot, second.Slot, fraction, normal, overlap, closing);
        return true;
    }

    /// <summary>
    /// Earliest time the relative center distance reaches the combined disc radius inside the swept tick, subject
    /// to the <see cref="ContactSlopMeters"/> band rules.
    /// The centers move linearly from <paramref name="startDelta"/> to <paramref name="endDelta"/>; the
    /// calculation is exact for a constant-velocity tick and therefore cannot tunnel at any supported M1
    /// speed.
    /// </summary>
    private static float FirstTouchFraction(Vector2 startDelta, Vector2 endDelta, float radius, int actor)
    {
        float startDistanceSquared = startDelta.LengthSquared();
        float constant = startDistanceSquared - radius * radius;
        float overlapRadius = radius - ContactSlopMeters;
        float overlapConstant = startDistanceSquared - overlapRadius * overlapRadius;
        Vector2 travel = endDelta - startDelta;
        double quadratic = (double)travel.X * travel.X + (double)travel.Y * travel.Y;
        double linear = 2.0 * ((double)startDelta.X * travel.X + (double)startDelta.Y * travel.Y);
        bool moving = quadratic > MinimumRelativeMotionSquared;
        bool approaching = moving && linear < 0;
        if (PredicateMargins.Observer is not null)
        {
            double startDist = Math.Sqrt((double)startDelta.X * startDelta.X + (double)startDelta.Y * startDelta.Y);
            double travelDist = Math.Sqrt(quadratic);
            if (!approaching)
            {
                // D-056/D-064: physical units against the slop depth. An approaching pair resolves to fraction zero
                // on both sides of this threshold, so only a resting or separating pair can flip it.
                PredicateMargins.Observe(MarginSite.ContactStartsOverlapping, actor, startDist, overlapRadius);
            }

            // The approach sign decides a pair inside the slop band, and a pair outside it only when the sweep is
            // long enough to reach the slop depth (triangle inequality).
            if (moving && overlapConstant >= 0 && (constant <= 0 || startDist <= overlapRadius + travelDist))
            {
                PredicateMargins.ObserveScaled(MarginSite.ContactSweepApproaching, actor,
                    linear, 0.0, 2.0 * startDist * travelDist);
            }
        }

        if (overlapConstant < 0)
        {
            // Genuine pre-existing interpenetration deeper than the slop.
            return 0;
        }

        if (constant <= 0)
        {
            // Touching within the slop: a contact only while the pair is still closing.
            return approaching ? 0 : NoContactFraction;
        }

        if (!approaching)
        {
            return NoContactFraction;
        }

        // From outside the radius sum, the sweep is a hit only if it reaches the slop depth inside this tick. A
        // shallower graze is resolved next tick by the slop band if the pair is still closing.
        double reachDiscriminant = linear * linear - 4.0 * quadratic * overlapConstant;
        if (PredicateMargins.Observer is not null && -linear / (2.0 * quadratic) <= 1.0)
        {
            // Past the tick end the reach root is past it too, so the sign only decides inside the tick.
            PredicateMargins.ObserveScaled(MarginSite.ContactSweepDiscriminant, actor,
                reachDiscriminant, 0.0, 4.0 * quadratic * overlapRadius * overlapRadius);
        }

        if (reachDiscriminant < 0)
        {
            return NoContactFraction;
        }

        double reachFraction = (-linear - Math.Sqrt(reachDiscriminant)) / (2.0 * quadratic);
        PredicateMargins.Observe(MarginSite.ContactSweepHitBound, actor, reachFraction, 1.0);
        if (reachFraction > 1.0)
        {
            return NoContactFraction;
        }

        // Reaching the slop depth implies crossing the radius sum first; report that first-touch fraction.
        double discriminant = linear * linear - 4.0 * quadratic * constant;
        double fraction = (-linear - Math.Sqrt(discriminant)) / (2.0 * quadratic);
        return (float)Math.Clamp(fraction, 0.0, 1.0);
    }

    // Eight compass directions keep coincident-center contacts deterministic while fanning a pile apart
    // instead of pushing every body along one axis.
    private static Vector2 FallbackNormal(int firstSlot, int secondSlot) =>
        ((firstSlot * 5 + secondSlot * 3) & 7) switch
        {
            0 => Vector2.UnitX,
            1 => new Vector2(InverseSquareRootTwo, InverseSquareRootTwo),
            2 => Vector2.UnitY,
            3 => new Vector2(-InverseSquareRootTwo, InverseSquareRootTwo),
            4 => -Vector2.UnitX,
            5 => new Vector2(-InverseSquareRootTwo, -InverseSquareRootTwo),
            6 => -Vector2.UnitY,
            _ => new Vector2(InverseSquareRootTwo, -InverseSquareRootTwo)
        };

    private static void SortCanonical(Span<ContactManifold> manifolds)
    {
        // At most 231 entries for a 22-player roster; insertion sort is allocation free and stable enough
        // to make canonical order independent of collection iteration order.
        for (int index = 1; index < manifolds.Length; index++)
        {
            ContactManifold candidate = manifolds[index];
            int previous = index - 1;
            while (previous >= 0 && Compare(candidate, manifolds[previous]) < 0)
            {
                manifolds[previous + 1] = manifolds[previous];
                previous--;
            }

            manifolds[previous + 1] = candidate;
        }
    }

    private static int Compare(in ContactManifold first, in ContactManifold second)
    {
        PredicateMargins.ObserveContactFractions(first.Fraction, second.Fraction);
        int comparison = first.Fraction.CompareTo(second.Fraction);
        if (comparison != 0)
        {
            return comparison;
        }

        comparison = first.FirstSlot.CompareTo(second.FirstSlot);
        return comparison != 0 ? comparison : first.SecondSlot.CompareTo(second.SecondSlot);
    }
}

/// <summary>Shared bounds and finite-domain checks for the passive contact pair.</summary>
internal static class ContactValidation
{
    /// <summary>The M3 11v11 roster is 22; the bound keeps stack scratch and pair enumeration small.</summary>
    internal const int MaximumBodies = 32;

    internal const int MaximumManifoldCandidates = MaximumBodies * (MaximumBodies - 1) / 2;

    internal const float MaximumStepSeconds = 0.25f;
    internal const float MaximumHalfExtentMeters = 1024f;
    internal const float MinimumCollisionRadiusMeters = 0.2f;
    internal const float MaximumCollisionRadiusMeters = 0.6f;
    internal const float MinimumGroundTraction = 0.2f;
    internal const float MaximumGroundTraction = 2f;
    internal const float MinimumHeightMeters = 1f;
    internal const float MaximumHeightMeters = 2.5f;
    internal const float MaximumMassKilograms = 1_000f;

    // Generous finite domains that still keep squared lengths far from overflow.
    private const float MaximumPositionMeters = 10_000f;
    private const float MaximumSpeedMetersPerSecond = 1_000f;

    internal static void ValidateBody(in ContactBody body)
    {
        if (body.Slot < 0 || body.Slot >= MaximumBodies || body.Player.Value <= 0 ||
            !Enum.IsDefined(body.Status))
        {
            throw new ArgumentException("A contact body needs a non-negative slot, a player and a defined status.",
                nameof(body));
        }

        if (!IsFinite(body.PositionMeters) || body.PositionMeters.Z != 0 ||
            !IsFinite(body.VelocityMetersPerSecond) || body.VelocityMetersPerSecond.Z != 0 ||
            MathF.Abs(body.PositionMeters.X) > MaximumPositionMeters ||
            MathF.Abs(body.PositionMeters.Y) > MaximumPositionMeters ||
            MathF.Abs(body.VelocityMetersPerSecond.X) > MaximumSpeedMetersPerSecond ||
            MathF.Abs(body.VelocityMetersPerSecond.Y) > MaximumSpeedMetersPerSecond)
        {
            throw new ArgumentException("Contact positions and velocities must be finite planar values.",
                nameof(body));
        }

        if (!double.IsFinite(body.HeadingRadians) ||
            body.HeadingRadians < -Math.PI || body.HeadingRadians >= Math.PI)
        {
            throw new ArgumentException("A contact body needs a finite normalized heading.", nameof(body));
        }

        if (!float.IsFinite(body.MassKilograms) || body.MassKilograms <= 0 ||
            body.MassKilograms > MaximumMassKilograms)
        {
            throw new ArgumentException("Contact mass must be positive, finite and within the supported range.",
                nameof(body));
        }

        if (!float.IsFinite(body.CollisionRadiusMeters) ||
            body.CollisionRadiusMeters < MinimumCollisionRadiusMeters ||
            body.CollisionRadiusMeters > MaximumCollisionRadiusMeters)
        {
            throw new ArgumentException("The collision radius is outside the supported contact range.", nameof(body));
        }

        if (!float.IsFinite(body.GroundTraction) ||
            body.GroundTraction < MinimumGroundTraction || body.GroundTraction > MaximumGroundTraction)
        {
            throw new ArgumentException("Ground traction is outside the supported contact range.", nameof(body));
        }

        if (!float.IsFinite(body.HeightMeters) ||
            body.HeightMeters < MinimumHeightMeters || body.HeightMeters > MaximumHeightMeters)
        {
            throw new ArgumentException("Contact height is outside the supported athlete range.", nameof(body));
        }

        if (body.Attributes is null || !float.IsFinite(body.Attributes.ContactStability) ||
            body.Attributes.ContactStability is < 0 or > 1)
        {
            throw new ArgumentException("Contact attributes need a bounded, finite contact stability.", nameof(body));
        }

        if (!float.IsFinite(body.Balance) || body.Balance is < 0 or > 1)
        {
            throw new ArgumentException("Contact balance must be finite and inside [0, 1].", nameof(body));
        }
    }

    internal static void ValidateStepSeconds(float dt, string parameterName)
    {
        if (!float.IsFinite(dt) || dt <= 0 || dt > MaximumStepSeconds)
        {
            throw new ArgumentOutOfRangeException(parameterName, "The contact step must be a short fixed-tick interval.");
        }
    }

    internal static void ValidateHalfExtents(Vector2 halfExtents)
    {
        if (!float.IsFinite(halfExtents.X) || !float.IsFinite(halfExtents.Y) ||
            halfExtents.X <= 0 || halfExtents.Y <= 0 ||
            halfExtents.X > MaximumHalfExtentMeters || halfExtents.Y > MaximumHalfExtentMeters)
        {
            throw new ArgumentOutOfRangeException(nameof(halfExtents));
        }
    }

    internal static Vector2 Planar(Vector3 value) => new(value.X, value.Y);

    internal static Vector2 ClampPlanar(Vector2 position, Vector2 halfExtents) => new(
        Math.Clamp(position.X, -halfExtents.X, halfExtents.X),
        Math.Clamp(position.Y, -halfExtents.Y, halfExtents.Y));

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
}

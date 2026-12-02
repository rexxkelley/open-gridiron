// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Contact;

/// <summary>
/// Deterministic passive contact resolution for non-engaged overlaps: traction-limited inelastic normal
/// impulses, bounded positional correction and negative balance deltas. No random draws are consumed.
/// </summary>
/// <remarks>
/// Inputs are locomotion-proposed end-of-tick poses and canonical manifolds from
/// <see cref="ContactGeometry.Detect"/>. The solver never mutates its inputs. Each successful impulse is
/// applied symmetrically, so total planar momentum is conserved; restitution, a closing-speed threshold and
/// a final kinetic-energy guard keep the solve dissipative.
/// </remarks>
internal sealed class ContactSolver
{
    // A body may receive at most this much normal velocity change per authority tick per unit traction.
    // Expressed as an acceleration so the budget scales with dt. At 60 Hz this is 4 m/s, bounding a violent
    // collision to a shove that completes over consecutive ticks instead of a teleport.
    private const float TractionLimitedAccelerationMetersPerSecondSquared = 4f * 60f;

    // Below this closing speed contact is fully inelastic. It prevents a repeated low-speed press from
    // bouncing or gaining artificial speed across ticks.
    private const float RestitutionSpeedThresholdMetersPerSecond = 0.5f;

    private const float BalanceDeltaPerReceivedSpeedChange = 0.04f;
    private const float BalanceStabilityAttenuation = 0.6f;
    private const float MaximumBalanceDeltaPerTick = 0.5f;

    private const float MinimumNormalLength = 0.5f;
    private const float MaximumManifoldOverlapMeters = 4f * ContactValidation.MaximumCollisionRadiusMeters;
    private const int EnergyGuardSteps = 24;

    private readonly ContactTuning _tuning;

    internal ContactSolver(ContactTuning tuning)
    {
        ArgumentNullException.ThrowIfNull(tuning);
        tuning.Validate();
        _tuning = tuning;
    }

    /// <summary>
    /// Fills one adjustment per body slot. Bodies must use unique slots; input array order is irrelevant. The
    /// adjustments span must cover the highest slot, may be longer than the body span, and untouched entries
    /// stay zero.
    /// </summary>
    internal void Solve(
        ReadOnlySpan<ContactBody> bodies,
        ReadOnlySpan<ContactManifold> manifolds,
        Span<ContactAdjustment> adjustments,
        float dt)
    {
        ContactValidation.ValidateStepSeconds(dt, nameof(dt));
        if (bodies.Length > ContactValidation.MaximumBodies)
        {
            throw new ArgumentException(
                $"Contact resolution supports at most {ContactValidation.MaximumBodies} bodies.", nameof(bodies));
        }

        if (adjustments.Length < bodies.Length)
        {
            throw new ArgumentException("The adjustments span must cover every body slot.", nameof(adjustments));
        }

        if (manifolds.Length > ContactValidation.MaximumManifoldCandidates)
        {
            throw new ArgumentException(
                $"At most {ContactValidation.MaximumManifoldCandidates} manifolds can belong to one solve.",
                nameof(manifolds));
        }

        int maximumSlot = -1;
        for (int index = 0; index < bodies.Length; index++)
        {
            ContactValidation.ValidateBody(bodies[index]);
            maximumSlot = Math.Max(maximumSlot, bodies[index].Slot);
        }

        if (bodies.Length > 0 && adjustments.Length <= maximumSlot)
        {
            throw new ArgumentException("The adjustments span must cover every body slot.", nameof(adjustments));
        }

        for (int index = 0; index < adjustments.Length; index++)
        {
            adjustments[index] = new ContactAdjustment(index, Vector3.Zero, Vector3.Zero, 0);
        }

        if (bodies.Length == 0)
        {
            return;
        }

        Span<int> indexOfSlot = stackalloc int[ContactValidation.MaximumBodies];
        indexOfSlot.Fill(-1);
        for (int index = 0; index < bodies.Length; index++)
        {
            int slot = bodies[index].Slot;
            if (indexOfSlot[slot] >= 0)
            {
                throw new ArgumentException("Bodies must use unique slots.", nameof(bodies));
            }

            indexOfSlot[slot] = index;
        }

        Span<ManifoldState> manifoldStates = stackalloc ManifoldState[manifolds.Length];
        ValidateManifolds(manifolds, indexOfSlot, manifoldStates);

        Span<BodyState> state = stackalloc BodyState[bodies.Length];
        InitializeState(bodies, dt, state);

        for (int pass = 0; pass < _tuning.SolverIterations; pass++)
        {
            for (int index = 0; index < manifoldStates.Length; index++)
            {
                ResolveNormal(bodies, state, manifoldStates[index], _tuning.PlayerRestitution);
            }
        }

        ApplyPositionCorrection(state, manifoldStates);
        LimitKineticEnergy(bodies, state);
        WriteAdjustments(state, adjustments);
    }

    private void ApplyPositionCorrection(Span<BodyState> state, ReadOnlySpan<ManifoldState> manifolds)
    {
        for (int index = 0; index < manifolds.Length; index++)
        {
            ManifoldState manifold = manifolds[index];
            float correction = manifold.Overlap * _tuning.PositionCorrectionPercent;
            if (correction <= 0)
            {
                continue;
            }

            ref BodyState first = ref state[manifold.FirstIndex];
            ref BodyState second = ref state[manifold.SecondIndex];
            float inverseMassSum = first.InverseMass + second.InverseMass;
            float firstShare = first.InverseMass / inverseMassSum;
            float secondShare = 1f - firstShare;
            first.PositionX -= manifold.NormalX * correction * firstShare;
            first.PositionY -= manifold.NormalY * correction * firstShare;
            second.PositionX += manifold.NormalX * correction * secondShare;
            second.PositionY += manifold.NormalY * correction * secondShare;
        }

        float maximum = _tuning.MaximumPositionCorrectionMeters;
        for (int index = 0; index < state.Length; index++)
        {
            ref BodyState body = ref state[index];
            float lengthSquared = body.PositionX * body.PositionX + body.PositionY * body.PositionY;
            if (lengthSquared > maximum * maximum)
            {
                float scale = maximum / MathF.Sqrt(lengthSquared);
                body.PositionX *= scale;
                body.PositionY *= scale;
            }

            body.Balance = Math.Clamp(body.Balance, -MaximumBalanceDeltaPerTick, 0f);
        }
    }

    private static void ResolveNormal(
        ReadOnlySpan<ContactBody> bodies, Span<BodyState> state, in ManifoldState manifold, float restitution)
    {
        ref BodyState first = ref state[manifold.FirstIndex];
        ref BodyState second = ref state[manifold.SecondIndex];
        var firstVelocity = new Vector2(
            bodies[manifold.FirstIndex].VelocityMetersPerSecond.X + first.VelocityX,
            bodies[manifold.FirstIndex].VelocityMetersPerSecond.Y + first.VelocityY);
        var secondVelocity = new Vector2(
            bodies[manifold.SecondIndex].VelocityMetersPerSecond.X + second.VelocityX,
            bodies[manifold.SecondIndex].VelocityMetersPerSecond.Y + second.VelocityY);
        var normal = new Vector2(manifold.NormalX, manifold.NormalY);
        float closing = Vector2.Dot(firstVelocity - secondVelocity, normal);
        if (closing <= 0)
        {
            return;
        }

        float effectiveRestitution = closing > RestitutionSpeedThresholdMetersPerSecond ? restitution : 0f;
        float inverseMassSum = first.InverseMass + second.InverseMass;
        float impulse = (1f + effectiveRestitution) * closing / inverseMassSum;
        float remainingBudget = MathF.Min(
            first.ImpulseBudget - first.ImpulseUsed, second.ImpulseBudget - second.ImpulseUsed);
        float applied = MathF.Min(impulse, remainingBudget);
        if (applied <= 0)
        {
            return;
        }

        first.VelocityX -= normal.X * applied * first.InverseMass;
        first.VelocityY -= normal.Y * applied * first.InverseMass;
        second.VelocityX += normal.X * applied * second.InverseMass;
        second.VelocityY += normal.Y * applied * second.InverseMass;
        first.ImpulseUsed += applied;
        second.ImpulseUsed += applied;
        first.Balance -= applied * first.InverseMass *
            (1f - BalanceStabilityAttenuation * first.Stability) * BalanceDeltaPerReceivedSpeedChange;
        second.Balance -= applied * second.InverseMass *
            (1f - BalanceStabilityAttenuation * second.Stability) * BalanceDeltaPerReceivedSpeedChange;
    }

    /// <summary>
    /// A final deterministic projection against floating-point energy drift. Uniformly scaling every velocity
    /// delta preserves total momentum while reducing kinetic energy; in practice the impulse model already
    /// dissipates, so this guard only fires on numerical noise in dense multi-contact groups.
    /// </summary>
    private static void LimitKineticEnergy(ReadOnlySpan<ContactBody> bodies, Span<BodyState> state)
    {
        double before = KineticEnergy(bodies, state, 0f);
        double after = KineticEnergy(bodies, state, 1f);
        if (after <= before)
        {
            return;
        }

        float factor = 1f;
        for (int step = 0; step < EnergyGuardSteps && after > before; step++)
        {
            factor *= 0.5f;
            after = KineticEnergy(bodies, state, factor);
        }

        if (after > before)
        {
            factor = 0f;
        }

        for (int index = 0; index < state.Length; index++)
        {
            state[index].VelocityX *= factor;
            state[index].VelocityY *= factor;
            state[index].Balance *= factor;
        }
    }

    private static double KineticEnergy(ReadOnlySpan<ContactBody> bodies, Span<BodyState> state, float factor)
    {
        double energy = 0;
        for (int index = 0; index < bodies.Length; index++)
        {
            double velocityX = bodies[index].VelocityMetersPerSecond.X + state[index].VelocityX * factor;
            double velocityY = bodies[index].VelocityMetersPerSecond.Y + state[index].VelocityY * factor;
            energy += 0.5 * bodies[index].MassKilograms * (velocityX * velocityX + velocityY * velocityY);
        }

        return energy;
    }

    private static void InitializeState(ReadOnlySpan<ContactBody> bodies, float dt, Span<BodyState> state)
    {
        float impulseScale = TractionLimitedAccelerationMetersPerSecondSquared * dt;
        for (int index = 0; index < bodies.Length; index++)
        {
            state[index].Slot = bodies[index].Slot;
            state[index].InverseMass = 1f / bodies[index].MassKilograms;
            state[index].ImpulseBudget = bodies[index].MassKilograms * bodies[index].GroundTraction * impulseScale;
            state[index].Stability = bodies[index].Attributes.ContactStability;
        }
    }

    private static void ValidateManifolds(
        ReadOnlySpan<ContactManifold> manifolds, ReadOnlySpan<int> indexOfSlot, Span<ManifoldState> state)
    {
        for (int index = 0; index < manifolds.Length; index++)
        {
            ContactManifold manifold = manifolds[index];
            if (manifold.FirstSlot < 0 || manifold.SecondSlot <= manifold.FirstSlot ||
                manifold.SecondSlot >= indexOfSlot.Length ||
                indexOfSlot[manifold.FirstSlot] < 0 || indexOfSlot[manifold.SecondSlot] < 0)
            {
                throw new ArgumentException(
                    "A manifold needs two distinct supplied body slots in ascending order.", nameof(manifolds));
            }

            if (!float.IsFinite(manifold.Fraction) || manifold.Fraction is < 0 or > 1)
            {
                throw new ArgumentException("A manifold fraction must be finite and inside [0, 1].", nameof(manifolds));
            }

            if (!float.IsFinite(manifold.OverlapMeters) || manifold.OverlapMeters < 0 ||
                manifold.OverlapMeters > MaximumManifoldOverlapMeters)
            {
                throw new ArgumentException("A manifold overlap must be finite and non-negative.", nameof(manifolds));
            }

            if (!float.IsFinite(manifold.ClosingSpeedMetersPerSecond) || manifold.ClosingSpeedMetersPerSecond < 0)
            {
                throw new ArgumentException("A manifold closing speed must be finite and non-negative.",
                    nameof(manifolds));
            }

            Vector2 normal = manifold.Normal;
            float normalLength = normal.Length();
            if (!float.IsFinite(normalLength) || normalLength < MinimumNormalLength)
            {
                throw new ArgumentException("A manifold normal must be a finite unit planar vector.", nameof(manifolds));
            }

            if (index > 0 && Compare(manifolds[index - 1], manifold) > 0)
            {
                throw new ArgumentException("Manifolds must be supplied in canonical order.", nameof(manifolds));
            }

            normal /= normalLength;
            state[index] = new ManifoldState
            {
                FirstIndex = indexOfSlot[manifold.FirstSlot],
                SecondIndex = indexOfSlot[manifold.SecondSlot],
                NormalX = normal.X,
                NormalY = normal.Y,
                Overlap = manifold.OverlapMeters
            };
        }
    }

    private static void WriteAdjustments(ReadOnlySpan<BodyState> state, Span<ContactAdjustment> adjustments)
    {
        for (int index = 0; index < state.Length; index++)
        {
            adjustments[state[index].Slot] = new ContactAdjustment(
                state[index].Slot,
                new Vector3(state[index].PositionX, state[index].PositionY, 0),
                new Vector3(state[index].VelocityX, state[index].VelocityY, 0),
                state[index].Balance);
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

    private struct BodyState
    {
        internal int Slot;
        internal float VelocityX;
        internal float VelocityY;
        internal float PositionX;
        internal float PositionY;
        internal float Balance;
        internal float ImpulseUsed;
        internal float ImpulseBudget;
        internal float InverseMass;
        internal float Stability;
    }

    private struct ManifoldState
    {
        internal int FirstIndex;
        internal int SecondIndex;
        internal float NormalX;
        internal float NormalY;
        internal float Overlap;
    }
}

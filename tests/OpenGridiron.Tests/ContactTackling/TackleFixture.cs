// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;

namespace OpenGridiron.Tests.ContactTackling;

/// <summary>Deterministic bodies and manifolds for tackle scenarios; no production collision code is used.</summary>
internal static class TackleFixture
{
    internal const float Dt = 1f / 60f;
    internal const int TacklerSlot = 2;
    internal const int CarrierSlot = 1;
    internal const int FirstTacklerSlot = 4;

    internal static ContactBody Body(
        int slot,
        Vector3 position,
        Vector3 velocity,
        double heading,
        ContactAttributes attributes,
        ContactStatus status = ContactStatus.Open,
        float balance = 0.85f,
        float mass = 100f,
        float traction = 1f,
        float height = 1.85f) => new(
        slot,
        new PlayerId(slot + 1),
        position,
        velocity,
        heading,
        mass,
        attributes.CollisionRadiusMeters,
        traction,
        height,
        attributes,
        status,
        balance);

    /// <summary>
    /// Builds a carrier at the origin facing +X and a tackler on the carrier's bearing at
    /// <paramref name="approachAngleDegrees"/> (0 is head-on, 180 directly behind). Body velocities are
    /// chosen so the relative normal closure is exactly <paramref name="closingSpeed"/>.
    /// </summary>
    internal static (ContactBody Tackler, ContactBody Carrier, ContactManifold Manifold) Pair(
        float approachAngleDegrees,
        float closingSpeed,
        float distance = 0.9f,
        ContactAttributes? tacklerAttributes = null,
        ContactAttributes? carrierAttributes = null,
        ContactStatus tacklerStatus = ContactStatus.Open,
        ContactStatus carrierStatus = ContactStatus.Open,
        float tacklerBalance = 0.85f,
        float carrierBalance = 0.85f,
        float carrierSpeedOverride = float.NaN,
        float overlap = 0.04f,
        float fraction = 0.45f,
        float tacklerMass = 111f,
        float carrierMass = 96f)
    {
        ContactAttributes tacklerAttrs = tacklerAttributes ?? ContactProfiles.Linebacker;
        ContactAttributes carrierAttrs = carrierAttributes ?? ContactProfiles.RunningBack;
        float radians = approachAngleDegrees * MathF.PI / 180f;
        var bearing = new Vector2(MathF.Cos(radians), MathF.Sin(radians));
        float carrierSpeed = float.IsFinite(carrierSpeedOverride)
            ? carrierSpeedOverride
            : MathF.Min(4f, closingSpeed);
        var carrierVelocity = new Vector3(carrierSpeed, 0f, 0f);
        float tacklerAlongBearing = carrierSpeed * bearing.X - closingSpeed;
        var tacklerVelocity = new Vector3(
            bearing.X * tacklerAlongBearing, bearing.Y * tacklerAlongBearing, 0f);
        var carrierPosition = Vector3.Zero;
        var tacklerPosition = new Vector3(bearing.X * distance, bearing.Y * distance, 0f);
        double tacklerHeading = Math.Atan2(-bearing.Y, -bearing.X);
        ContactBody carrier = Body(
            CarrierSlot, carrierPosition, carrierVelocity, 0d, carrierAttrs, carrierStatus, carrierBalance,
            carrierMass, 1.08f, 1.78f);
        ContactBody tackler = Body(
            TacklerSlot, tacklerPosition, tacklerVelocity, tacklerHeading, tacklerAttrs, tacklerStatus,
            tacklerBalance, tacklerMass, 1.04f, 1.88f);
        ContactManifold manifold = Manifold(tackler, carrier, closingSpeed, overlap, fraction);
        return (tackler, carrier, manifold);
    }

    /// <summary>Builds a manifold whose normal points from the first body toward the second body.</summary>
    internal static ContactManifold Manifold(
        in ContactBody first,
        in ContactBody second,
        float closingSpeed,
        float overlap = 0.04f,
        float fraction = 0.45f)
    {
        var delta = new Vector2(
            second.PositionMeters.X - first.PositionMeters.X,
            second.PositionMeters.Y - first.PositionMeters.Y);
        float length = delta.Length();
        Vector2 normal = length > 0.00001f ? delta / length : new Vector2(1f, 0f);
        return new ContactManifold(first.Slot, second.Slot, fraction, normal, overlap, closingSpeed);
    }

    internal static WrapState Wrap(
        int tacklerSlot = TacklerSlot,
        int carrierSlot = CarrierSlot,
        float grip = 0.80f,
        long startedTick = 10) =>
        new(tacklerSlot, carrierSlot, new SimulationTick(startedTick), grip);

    internal static ContactBody WithBalance(in ContactBody body, float balance) =>
        body with { Balance = balance };

    internal static ContactBody WithStatus(in ContactBody body, ContactStatus status) =>
        body with { Status = status };

    internal static ContactAttributes WeakTackler { get; } = new(
        Strength: 0.35f,
        TackleTechnique: 0.30f,
        BlockTechnique: 0.30f,
        ShedTechnique: 0.30f,
        Balance: 0.40f,
        ContactStability: 0.50f,
        TackleReachMeters: 1.00f,
        Grip: 0.30f,
        Anticipation: 0.50f,
        BallSecurity: 0.50f,
        MomentumRetention: 0.50f,
        CollisionRadiusMeters: 0.36f);

    internal static ContactAttributes StrongCarrier { get; } = new(
        Strength: 0.95f,
        TackleTechnique: 0.50f,
        BlockTechnique: 0.60f,
        ShedTechnique: 0.80f,
        Balance: 0.95f,
        ContactStability: 0.95f,
        TackleReachMeters: 1.00f,
        Grip: 0.60f,
        Anticipation: 0.80f,
        BallSecurity: 0.95f,
        MomentumRetention: 0.95f,
        CollisionRadiusMeters: 0.38f);
}

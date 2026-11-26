// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.ContactCatch;

/// <summary>Shared contact bodies, ball poses and candidate helpers for the contested-catch tests.</summary>
internal static class ContestScenario
{
    internal static readonly PlayerId ReceiverId = new(3);
    internal static readonly PlayerId SecondReceiverId = new(4);
    internal static readonly PlayerId DefenderId = new(7);
    internal static readonly Vector2 PracticeHalfExtents = new(60f, 40f);

    // Vertical centre of the M2 catch envelope for a 1.85 m body with the reference 0.92 m reach.
    internal static readonly Vector3 ChestHeight = new(0f, 0f, 1.406f);

    internal static CatchAttributes SureHands => new(Hands: 1f, ReachMeters: 0.92f, Tracking: 1f);
    internal static CatchAttributes StoneHands => new(Hands: 0f, ReachMeters: 0.92f, Tracking: 1f);
    internal static CatchAttributes ContestHands => new(Hands: 0.82f, ReachMeters: 0.92f, Tracking: 0.84f);

    internal static ContactBody Receiver(
        int slot,
        PlayerId? player = null,
        Vector3 position = default,
        Vector3? velocity = null,
        ContactStatus status = ContactStatus.Open) =>
        Body(slot, player ?? ReceiverId, position, velocity, ContactProfiles.WideReceiver, status);

    internal static ContactBody Defender(
        int slot,
        PlayerId? player = null,
        Vector3 position = default,
        Vector3? velocity = null,
        ContactStatus status = ContactStatus.Open) =>
        Body(slot, player ?? DefenderId, position, velocity, ContactProfiles.Linebacker, status);

    internal static ContactBody Body(
        int slot,
        PlayerId player,
        Vector3 position,
        Vector3? velocity,
        ContactAttributes attributes,
        ContactStatus status = ContactStatus.Open,
        double headingRadians = 0) =>
        new(
            Slot: slot,
            Player: player,
            PositionMeters: position,
            VelocityMetersPerSecond: velocity ?? Vector3.Zero,
            HeadingRadians: headingRadians,
            MassKilograms: 85f,
            CollisionRadiusMeters: attributes.CollisionRadiusMeters,
            GroundTraction: 1f,
            HeightMeters: 1.85f,
            Attributes: attributes,
            Status: status,
            Balance: 1f);

    internal static BallSnapshot Ball(Vector3 position, Vector3 velocity) =>
        new(
            new FootballId(1),
            BallPhase.InFlight,
            null,
            position,
            velocity,
            Quaternion.Identity,
            Vector3.Zero);

    internal static CatchCandidate[] Collect(
        ContactBody[] participants,
        CatchAttributes[] skills,
        bool[]? defenderFlags,
        Vector3 from,
        Vector3 to,
        Vector3 ballVelocity)
    {
        if (defenderFlags is null)
        {
            ReadOnlySpan<CatchCandidate> candidates = ContestedCatching.Collect(
                from, to, ballVelocity, participants, skills);
            return candidates.ToArray();
        }

        CatchCandidate[] buffer = new CatchCandidate[participants.Length];
        int count = ContestedCatching.Collect(
            from, to, ballVelocity, participants, skills, defenderFlags, buffer);
        return buffer[..count];
    }

    internal static ContestResolution Resolve(
        CatchCandidate[] candidates,
        ContactBody[] participants,
        CatchAttributes[] skills,
        BallSnapshot ball,
        bool[]? contactImpaired,
        ref SplitMix64 random)
    {
        bool[] impaired = contactImpaired ?? new bool[participants.Length];
        return ContestedCatching.Resolve(candidates, participants, skills, ball, impaired, ref random);
    }

    internal static void AssertFiniteDeflection(Vector3 velocity)
    {
        Assert.True(float.IsFinite(velocity.X), "Deflection X must be finite.");
        Assert.True(float.IsFinite(velocity.Y), "Deflection Y must be finite.");
        Assert.True(float.IsFinite(velocity.Z), "Deflection Z must be finite.");
        Assert.InRange(
            velocity.Length(), 0f, FootballPhysics.MaximumBallStepSpeedMetersPerSecond + 0.001f);
    }
}

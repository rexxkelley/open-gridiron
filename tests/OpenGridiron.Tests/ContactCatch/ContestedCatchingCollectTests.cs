// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using Xunit;

namespace OpenGridiron.Tests.ContactCatch;

/// <summary>Per-participant eligibility and arbitration ordering from the M2 catch sweep.</summary>
public sealed class ContestedCatchingCollectTests
{
    private static readonly Vector3 From = new(-0.5f, 0f, 1.406f);
    private static readonly Vector3 To = new(0.5f, 0f, 1.406f);
    private static readonly Vector3 RunningBallVelocity = new(12f, 0f, 0f);

    [Fact]
    public void Collect_ReceiverOnlyEligibilityUsesTheM2Sweep()
    {
        ContactBody receiver = ContestScenario.Receiver(0, position: new Vector3(-0.2f, 0f, 0f),
            velocity: RunningBallVelocity);
        ContactBody[] participants = [receiver];
        CatchAttributes[] skills = [ContestScenario.ContestHands];

        ReadOnlySpan<CatchCandidate> candidates = ContestedCatching.Collect(
            From, To, RunningBallVelocity, participants, skills);

        Assert.Equal(1, candidates.Length);
        Assert.False(candidates[0].Defender);
        Assert.Equal(receiver.Slot, candidates[0].Slot);
        Assert.Equal(receiver.Player, candidates[0].Player);
        Assert.True(candidates[0].Opportunity.Eligible);
        Assert.Equal(CatchReason.None, candidates[0].Opportunity.Reason);
        Assert.InRange(candidates[0].Opportunity.Fraction, 0.29f, 0.31f);
        Assert.InRange(candidates[0].Opportunity.Distance, 1.4f, 1.42f);
    }

    [Fact]
    public void Collect_DefenderOnlyEligibilitySetsTheDefenderFlag()
    {
        ContactBody defender = ContestScenario.Defender(0, position: new Vector3(0.2f, 0f, 0f),
            velocity: RunningBallVelocity);
        ContactBody[] participants = [defender];
        CatchAttributes[] skills = [ContestScenario.ContestHands];
        bool[] defenders = [true];
        CatchCandidate[] buffer = new CatchCandidate[1];

        int count = ContestedCatching.Collect(
            From, To, RunningBallVelocity, participants, skills, defenders, buffer);

        Assert.Equal(1, count);
        Assert.True(buffer[0].Defender);
        Assert.Equal(defender.Player, buffer[0].Player);
        Assert.True(buffer[0].Opportunity.Eligible);
        Assert.InRange(buffer[0].Opportunity.Fraction, 0.69f, 0.71f);
    }

    [Fact]
    public void Collect_OrdersSimultaneousCandidatesByAscendingFraction()
    {
        // Input order deliberately puts the later-arriving receiver first.
        ContactBody receiver = ContestScenario.Receiver(
            0, new PlayerId(9), new Vector3(0.2f, 0f, 0f), RunningBallVelocity);
        ContactBody defender = ContestScenario.Defender(
            1, new PlayerId(3), new Vector3(-0.2f, 0f, 0f), RunningBallVelocity);
        ContactBody[] participants = [receiver, defender];
        CatchAttributes[] skills = [ContestScenario.ContestHands, ContestScenario.ContestHands];
        bool[] defenders = [false, true];
        CatchCandidate[] buffer = new CatchCandidate[2];

        int count = ContestedCatching.Collect(
            From, To, RunningBallVelocity, participants, skills, defenders, buffer);

        Assert.Equal(2, count);
        Assert.Equal(new PlayerId(3), buffer[0].Player);
        Assert.True(buffer[0].Defender);
        Assert.Equal(new PlayerId(9), buffer[1].Player);
        Assert.False(buffer[1].Defender);
        Assert.True(buffer[0].Opportunity.Fraction < buffer[1].Opportunity.Fraction);
    }

    [Fact]
    public void Collect_TieBreaksEqualFractionsByDistanceThenPlayerId()
    {
        Vector3 shortSweepFrom = new(0f, 0f, 1.406f);
        Vector3 shortSweepTo = new(0.1f, 0f, 1.406f);
        Vector3 stillBall = Vector3.Zero;

        ContactBody farther = ContestScenario.Receiver(
            0, new PlayerId(9), new Vector3(0.05f, 0.2f, 0f));
        ContactBody nearer = ContestScenario.Defender(
            1, new PlayerId(3), new Vector3(0.05f, 0.1f, 0f));
        ContactBody[] distanceParticipants = [farther, nearer];
        CatchAttributes[] distanceSkills = [ContestScenario.ContestHands, ContestScenario.ContestHands];
        bool[] distanceFlags = [false, true];
        CatchCandidate[] distanceBuffer = new CatchCandidate[2];

        int distanceCount = ContestedCatching.Collect(
            shortSweepFrom, shortSweepTo, stillBall,
            distanceParticipants, distanceSkills, distanceFlags, distanceBuffer);

        Assert.Equal(2, distanceCount);
        Assert.Equal(0.5f, distanceBuffer[0].Opportunity.Fraction, 3);
        Assert.Equal(0.5f, distanceBuffer[1].Opportunity.Fraction, 3);
        Assert.Equal(new PlayerId(3), distanceBuffer[0].Player);
        Assert.True(distanceBuffer[0].Opportunity.Distance < distanceBuffer[1].Opportunity.Distance);

        ContactBody higherId = ContestScenario.Receiver(
            0, new PlayerId(9), new Vector3(0.05f, 0.125f, 0f));
        ContactBody lowerId = ContestScenario.Defender(
            1, new PlayerId(3), new Vector3(0.05f, -0.125f, 0f));
        ContactBody[] idParticipants = [higherId, lowerId];
        CatchAttributes[] idSkills = [ContestScenario.ContestHands, ContestScenario.ContestHands];
        bool[] idFlags = [false, true];
        CatchCandidate[] idBuffer = new CatchCandidate[2];

        int idCount = ContestedCatching.Collect(
            shortSweepFrom, shortSweepTo, stillBall, idParticipants, idSkills, idFlags, idBuffer);

        Assert.Equal(2, idCount);
        Assert.Equal(0.5f, idBuffer[0].Opportunity.Fraction, 3);
        Assert.Equal(idBuffer[0].Opportunity.Distance, idBuffer[1].Opportunity.Distance);
        Assert.Equal(new PlayerId(3), idBuffer[0].Player);
        Assert.Equal(new PlayerId(9), idBuffer[1].Player);
    }

    [Fact]
    public void Collect_HighBallUsesTheExistingReachEnvelope()
    {
        ContactBody receiver = ContestScenario.Receiver(0, position: Vector3.Zero);
        ContactBody[] participants = [receiver];
        CatchAttributes[] skills = [ContestScenario.ContestHands];
        Vector3 ballVelocity = new(5f, 0f, 0f);

        ReadOnlySpan<CatchCandidate> high = ContestedCatching.Collect(
            new Vector3(-0.2f, 0f, 2f), new Vector3(0.2f, 0f, 2f), ballVelocity, participants, skills);

        Assert.Equal(1, high.Length);
        Assert.True(high[0].Opportunity.Eligible);
        Assert.Equal(CatchKind.High, high[0].Opportunity.Kind);

        ReadOnlySpan<CatchCandidate> unreachable = ContestedCatching.Collect(
            new Vector3(-0.2f, 0f, 3.3f), new Vector3(0.2f, 0f, 3.3f), ballVelocity, participants, skills);

        Assert.Equal(0, unreachable.Length);
    }

    [Fact]
    public void Collect_ExcludesIneligibleAndDownedParticipants()
    {
        ContactBody eligible = ContestScenario.Receiver(
            0, position: new Vector3(-0.2f, 0f, 0f), velocity: RunningBallVelocity);
        ContactBody outOfReach = ContestScenario.Receiver(
            1, new PlayerId(4), new Vector3(5f, 0f, 0f), RunningBallVelocity);
        ContactBody downed = ContestScenario.Receiver(
            2, new PlayerId(5), new Vector3(0.2f, 0f, 0f), RunningBallVelocity, ContactStatus.Downed);
        ContactBody[] participants = [eligible, outOfReach, downed];
        CatchAttributes[] skills =
            [ContestScenario.ContestHands, ContestScenario.ContestHands, ContestScenario.ContestHands];
        bool[] defenders = [false, false, false];
        CatchCandidate[] buffer = new CatchCandidate[3];

        int count = ContestedCatching.Collect(
            From, To, RunningBallVelocity, participants, skills, defenders, buffer);

        Assert.Equal(1, count);
        Assert.Equal(eligible.Player, buffer[0].Player);
    }

    [Fact]
    public void Collect_RejectsNonFiniteSegmentOrBallVelocity()
    {
        ContactBody[] participants = [ContestScenario.Receiver(0, position: new Vector3(-0.2f, 0f, 0f))];
        CatchAttributes[] skills = [ContestScenario.ContestHands];

        Assert.Throws<ArgumentException>(() =>
        {
            _ = ContestedCatching.Collect(
                new Vector3(float.NaN, 0f, 1f), To, RunningBallVelocity, participants, skills);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = ContestedCatching.Collect(
                From, new Vector3(float.PositiveInfinity, 0f, 1f), RunningBallVelocity, participants, skills);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = ContestedCatching.Collect(
                From, To, new Vector3(float.NaN, 0f, 0f), participants, skills);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            // Each component is inside 100 m/s while the magnitude is about 113 m/s.
            _ = ContestedCatching.Collect(
                From, To, new Vector3(80f, 80f, 0f), participants, skills);
        });
    }

    [Fact]
    public void Collect_RejectsMismatchedSpansAndSmallBuffers()
    {
        ContactBody[] participants = [ContestScenario.Receiver(0, position: new Vector3(-0.2f, 0f, 0f))];
        CatchAttributes[] noSkills = [];
        CatchAttributes[] skills = [ContestScenario.ContestHands];
        bool[] noFlags = [];
        bool[] flags = [false];

        Assert.Throws<ArgumentException>(() =>
        {
            _ = ContestedCatching.Collect(From, To, RunningBallVelocity, participants, noSkills);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = ContestedCatching.Collect(
                From, To, RunningBallVelocity, participants, skills, noFlags, new CatchCandidate[1]);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = ContestedCatching.Collect(
                From, To, RunningBallVelocity, participants, skills, flags, Span<CatchCandidate>.Empty);
        });
    }

    [Fact]
    public void Collect_RejectsDuplicateSlotsOrPlayers()
    {
        ContactBody first = ContestScenario.Receiver(0, new PlayerId(3), new Vector3(-0.2f, 0f, 0f));
        ContactBody duplicateSlot = ContestScenario.Defender(0, new PlayerId(7), new Vector3(0.2f, 0f, 0f));
        ContactBody duplicatePlayer = ContestScenario.Defender(1, new PlayerId(3), new Vector3(0.2f, 0f, 0f));
        CatchAttributes[] skills = [ContestScenario.ContestHands, ContestScenario.ContestHands];

        Assert.Throws<ArgumentException>(() =>
        {
            ContactBody[] participants = [first, duplicateSlot];
            _ = ContestedCatching.Collect(From, To, RunningBallVelocity, participants, skills);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            ContactBody[] participants = [first, duplicatePlayer];
            _ = ContestedCatching.Collect(From, To, RunningBallVelocity, participants, skills);
        });
    }

    [Fact]
    public void Collect_RejectsUnknownStatusAndMalformedBodies()
    {
        ContactBody[] unknownStatus =
        [
            ContestScenario.Body(
                0, new PlayerId(3), new Vector3(-0.2f, 0f, 0f), RunningBallVelocity,
                ContactProfiles.WideReceiver, (ContactStatus)999)
        ];
        ContactBody[] nonFinitePose = [ContestScenario.Receiver(0, position: new Vector3(float.NaN, 0f, 0f))];
        ContactBody[] tooFast = [ContestScenario.Receiver(
            0, position: new Vector3(-0.2f, 0f, 0f), velocity: new Vector3(800f, 800f, 0f))];
        ContactBody[] badHeight =
        [
            new ContactBody(
                Slot: 0,
                Player: new PlayerId(3),
                PositionMeters: new Vector3(-0.2f, 0f, 0f),
                VelocityMetersPerSecond: RunningBallVelocity,
                HeadingRadians: 0,
                MassKilograms: 85f,
                CollisionRadiusMeters: 0.34f,
                GroundTraction: 1f,
                HeightMeters: 0f,
                Attributes: ContactProfiles.WideReceiver,
                Status: ContactStatus.Open,
                Balance: 1f)
        ];
        CatchAttributes[] skills = [ContestScenario.ContestHands];

        Assert.Throws<ArgumentException>(() =>
        {
            _ = ContestedCatching.Collect(From, To, RunningBallVelocity, unknownStatus, skills);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = ContestedCatching.Collect(From, To, RunningBallVelocity, nonFinitePose, skills);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = ContestedCatching.Collect(From, To, RunningBallVelocity, tooFast, skills);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            _ = ContestedCatching.Collect(From, To, RunningBallVelocity, badHeight, skills);
        });
    }
}

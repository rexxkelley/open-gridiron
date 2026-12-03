// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.ContactCatch;

/// <summary>Arbitration, possession, interception, deflection and draw consumption for catch contests.</summary>
public sealed class ContestedCatchingResolveTests
{
    private static readonly Vector3 From = new(-0.5f, 0f, 1.406f);
    private static readonly Vector3 To = new(0.5f, 0f, 1.406f);
    private static readonly Vector3 RunningBallVelocity = new(12f, 0f, 0f);

    [Fact]
    public void Resolve_UncontestedCatchCommitsExclusivePossession()
    {
        ContactBody receiver = ContestScenario.Receiver(0, position: Vector3.Zero, velocity: RunningBallVelocity);
        ContactBody[] participants = [receiver];
        CatchAttributes[] skills = [ContestScenario.SureHands];
        CatchCandidate[] candidates = ContestScenario.Collect(
            participants, skills, [false], From, To, RunningBallVelocity);
        Assert.Single(candidates);

        var random = new SplitMix64(11);
        ContestResolution resolution = ContestScenario.Resolve(
            candidates, participants, skills, ContestScenario.Ball(From, RunningBallVelocity), null, ref random);

        Assert.Equal(ContestOutcome.UncontestedCatch, resolution.Outcome);
        Assert.Equal(receiver.Player, resolution.Winner);
        Assert.Null(resolution.Deflector);
        Assert.Equal(Vector3.Zero, resolution.DeflectionVelocityMetersPerSecond);
        Assert.Equal(CatchReason.None, resolution.Reason);
        Assert.Equal(SplitMix64.StateAfter(11, 1), random.State);
    }

    [Fact]
    public void FullFieldOpenShortCatchGetsMoreHelpThanADeepCatch()
    {
        ContactBody[] participants = [ContestScenario.Receiver(0, velocity: RunningBallVelocity)];
        CatchAttributes[] skills = [ContestScenario.ContestHands];
        CatchCandidate[] candidates = ContestScenario.Collect(participants, skills, [false], From, To, RunningBallVelocity);
        Assert.Single(candidates);
        BallSnapshot ball = ContestScenario.Ball(From, RunningBallVelocity);

        int extraShortCatches = 0;
        for (ulong seed = 0; seed < 256; seed++)
        {
            var shortRandom = new SplitMix64(seed);
            var deepRandom = new SplitMix64(seed);
            ContestResolution shortPass = ContestedCatching.Resolve(candidates, participants, skills, ball, [false],
                ref shortRandom, fullFieldContest: true, throwDistanceMeters: 12f);
            ContestResolution deepPass = ContestedCatching.Resolve(candidates, participants, skills, ball, [false],
                ref deepRandom, fullFieldContest: true, throwDistanceMeters: 32f);

            Assert.Equal(shortRandom.State, deepRandom.State);
            if (deepPass.Outcome == ContestOutcome.UncontestedCatch)
            {
                Assert.Equal(ContestOutcome.UncontestedCatch, shortPass.Outcome);
            }
            else if (shortPass.Outcome == ContestOutcome.UncontestedCatch)
            {
                extraShortCatches++;
            }
        }

        Assert.True(extraShortCatches > 0);
    }

    [Fact]
    public void Resolve_ContestedCatchUsesTheEarliestCandidate()
    {
        ContactBody receiver = ContestScenario.Receiver(0, position: Vector3.Zero, velocity: RunningBallVelocity);
        ContactBody defender = ContestScenario.Defender(
            1, position: new Vector3(0.2f, 0f, 0f), velocity: Vector3.Zero);
        ContactBody[] participants = [receiver, defender];
        CatchAttributes[] skills = [ContestScenario.SureHands, ContestScenario.StoneHands];
        CatchCandidate[] candidates = ContestScenario.Collect(
            participants, skills, [false, true], From, To, RunningBallVelocity);
        Assert.Equal(2, candidates.Length);

        var random = new SplitMix64(7);
        ContestResolution resolution = ContestScenario.Resolve(
            candidates, participants, skills, ContestScenario.Ball(From, RunningBallVelocity), null, ref random);

        Assert.Equal(ContestOutcome.ContestedCatch, resolution.Outcome);
        Assert.Equal(receiver.Player, resolution.Winner);
        Assert.Null(resolution.Deflector);
        Assert.Equal(Vector3.Zero, resolution.DeflectionVelocityMetersPerSecond);
        Assert.Equal(CatchReason.None, resolution.Reason);
        Assert.Equal(SplitMix64.StateAfter(7, 1), random.State);
    }

    [Fact]
    public void Resolve_InterceptionWhenTheDefenderExecutesFirst()
    {
        ContactBody defender = ContestScenario.Defender(
            0, position: new Vector3(-0.2f, 0f, 0f), velocity: RunningBallVelocity);
        ContactBody receiver = ContestScenario.Receiver(
            1, new PlayerId(4), new Vector3(0.2f, 0f, 0f), Vector3.Zero);
        ContactBody[] participants = [defender, receiver];
        CatchAttributes[] skills = [ContestScenario.SureHands, ContestScenario.SureHands];
        CatchCandidate[] candidates = ContestScenario.Collect(
            participants, skills, [true, false], From, To, RunningBallVelocity);
        Assert.Equal(2, candidates.Length);

        var random = new SplitMix64(7);
        ContestResolution resolution = ContestScenario.Resolve(
            candidates, participants, skills, ContestScenario.Ball(From, RunningBallVelocity), null, ref random);

        Assert.Equal(ContestOutcome.Interception, resolution.Outcome);
        Assert.Equal(defender.Player, resolution.Winner);
        Assert.Null(resolution.Deflector);
        Assert.Equal(Vector3.Zero, resolution.DeflectionVelocityMetersPerSecond);
        Assert.Equal(CatchReason.None, resolution.Reason);
        Assert.Equal(SplitMix64.StateAfter(7, 1), random.State);
    }

    [Fact]
    public void Resolve_LoneDefenderIsAnInterception()
    {
        ContactBody defender = ContestScenario.Defender(0, position: Vector3.Zero, velocity: RunningBallVelocity);
        ContactBody[] participants = [defender];
        CatchAttributes[] skills = [ContestScenario.SureHands];
        CatchCandidate[] candidates = ContestScenario.Collect(
            participants, skills, [true], From, To, RunningBallVelocity);
        Assert.Single(candidates);

        var random = new SplitMix64(13);
        ContestResolution resolution = ContestScenario.Resolve(
            candidates, participants, skills, ContestScenario.Ball(From, RunningBallVelocity), null, ref random);

        Assert.Equal(ContestOutcome.Interception, resolution.Outcome);
        Assert.Equal(defender.Player, resolution.Winner);
        Assert.Equal(SplitMix64.StateAfter(13, 1), random.State);
    }

    [Fact]
    public void Resolve_PassDeflectedSuppressesLaterCandidatesAndStaysBounded()
    {
        ContactBody defender = ContestScenario.Defender(
            0, position: new Vector3(-0.2f, 0f, 0f), velocity: Vector3.Zero);
        ContactBody receiver = ContestScenario.Receiver(
            1, new PlayerId(4), new Vector3(0.2f, 0f, 0f), RunningBallVelocity);
        ContactBody[] participants = [defender, receiver];
        CatchAttributes[] skills = [ContestScenario.ContestHands, ContestScenario.SureHands];
        CatchCandidate[] candidates = ContestScenario.Collect(
            participants, skills, [true, false], From, To, RunningBallVelocity);
        Assert.Equal(2, candidates.Length);

        BallSnapshot ball = ContestScenario.Ball(From, RunningBallVelocity);
        Vector3 ballPosition = ball.PositionMeters;
        bool foundDeflection = false;
        for (ulong seed = 0; seed < 1000; seed++)
        {
            var random = new SplitMix64(seed);
            ContestResolution resolution = ContestScenario.Resolve(
                candidates, participants, skills, ball, null, ref random);
            if (resolution.Outcome != ContestOutcome.PassDeflected)
            {
                continue;
            }

            foundDeflection = true;
            Assert.Equal(defender.Player, resolution.Deflector);
            Assert.Equal(default, resolution.Winner);
            Assert.Equal(CatchReason.SkillError, resolution.Reason);
            Assert.Equal(ballPosition, ball.PositionMeters);
            // The receiver would certainly catch if the deflection did not remove it, so one draw proves
            // the later candidate was suppressed.
            Assert.Equal(SplitMix64.StateAfter(seed, 1), random.State);

            Vector3 deflection = resolution.DeflectionVelocityMetersPerSecond;
            ContestScenario.AssertFiniteDeflection(deflection);
            Assert.True(deflection.Length() > 0f, "A deflection must keep the ball moving.");
            Assert.True(
                deflection.Length() <= RunningBallVelocity.Length() + 0.001f,
                "A deflection must not add speed to the ball.");
            Assert.True(
                Vector3.Distance(RunningBallVelocity, deflection) <= 2f * RunningBallVelocity.Length() + 0.01f,
                "The deflection velocity change must be bounded by the incoming ball speed.");

            // Applying the deflection keeps the ball on a normal physics step rather than teleporting.
            BallSnapshot deflectedBall = ball with
            {
                VelocityMetersPerSecond = resolution.DeflectionVelocityMetersPerSecond
            };
            BallStep step = FootballPhysics.Step(
                deflectedBall, FootballProperties.Reference, ContestScenario.PracticeHalfExtents, 1f / 60f);
            float travel = Vector3.Distance(ball.PositionMeters, step.Ball.PositionMeters);
            Assert.InRange(travel, 0f, 0.2f);

            // A tiny change in the actual ball velocity must produce a tiny, continuous change in the
            // deflection rather than a teleport-sized discontinuity.
            BallSnapshot nudgedBall = ContestScenario.Ball(
                From, RunningBallVelocity + new Vector3(0.01f, 0f, 0f));
            var nudgedRandom = new SplitMix64(seed);
            ContestResolution nudged = ContestScenario.Resolve(
                candidates, participants, skills, nudgedBall, null, ref nudgedRandom);
            Assert.Equal(ContestOutcome.PassDeflected, nudged.Outcome);
            Assert.True(
                Vector3.Distance(deflection, nudged.DeflectionVelocityMetersPerSecond) < 0.5f,
                "The deflection velocity must change continuously with the incoming ball velocity.");
            Assert.True(
                nudged.DeflectionVelocityMetersPerSecond.Length() <=
                nudgedBall.VelocityMetersPerSecond.Length() + 0.001f);
            break;
        }

        Assert.True(foundDeflection, "Expected at least one seeded pass deflection in 1000 attempts.");
    }

    [Fact]
    public void Resolve_DroppedContestWhenBothCandidatesFail()
    {
        ContactBody receiver = ContestScenario.Receiver(0, position: Vector3.Zero, velocity: Vector3.Zero);
        ContactBody defender = ContestScenario.Defender(
            1, position: new Vector3(0.2f, 0f, 0f), velocity: Vector3.Zero);
        ContactBody[] participants = [receiver, defender];
        CatchAttributes[] skills = [ContestScenario.StoneHands, ContestScenario.StoneHands];
        CatchCandidate[] candidates = ContestScenario.Collect(
            participants, skills, [false, true], From, To, RunningBallVelocity);
        Assert.Equal(2, candidates.Length);

        var random = new SplitMix64(42);
        ContestResolution resolution = ContestScenario.Resolve(
            candidates, participants, skills, ContestScenario.Ball(From, RunningBallVelocity), null, ref random);

        Assert.Equal(ContestOutcome.DroppedContest, resolution.Outcome);
        Assert.Equal(default, resolution.Winner);
        Assert.Null(resolution.Deflector);
        Assert.Equal(Vector3.Zero, resolution.DeflectionVelocityMetersPerSecond);
        Assert.Equal(CatchReason.SkillError, resolution.Reason);
        Assert.Equal(SplitMix64.StateAfter(42, 2), random.State);
    }

    [Fact]
    public void Resolve_ContactImpairedShortCircuitsBeforeSkillExecution()
    {
        ContactBody receiver = ContestScenario.Receiver(0, position: Vector3.Zero, velocity: RunningBallVelocity);
        ContactBody[] participants = [receiver];
        CatchAttributes[] skills = [ContestScenario.SureHands];
        CatchCandidate[] candidates = ContestScenario.Collect(
            participants, skills, [false], From, To, RunningBallVelocity);
        bool[] impaired = [true];

        var random = new SplitMix64(21);
        ContestResolution resolution = ContestScenario.Resolve(
            candidates, participants, skills, ContestScenario.Ball(From, RunningBallVelocity), impaired, ref random);

        Assert.Equal(ContestOutcome.ContactIncompletion, resolution.Outcome);
        Assert.Equal(default(PlayerId), resolution.Winner);
        Assert.Null(resolution.Deflector);
        Assert.Equal(Vector3.Zero, resolution.DeflectionVelocityMetersPerSecond);
        Assert.Equal(CatchReason.None, resolution.Reason);
        Assert.Equal(21UL, random.State);

        ContactBody defender = ContestScenario.Defender(
            0, position: new Vector3(-0.2f, 0f, 0f), velocity: RunningBallVelocity);
        ContactBody secondReceiver = ContestScenario.Receiver(
            1, new PlayerId(4), new Vector3(0.2f, 0f, 0f), RunningBallVelocity);
        ContactBody[] twoParticipants = [defender, secondReceiver];
        CatchAttributes[] twoSkills = [ContestScenario.SureHands, ContestScenario.SureHands];
        CatchCandidate[] twoCandidates = ContestScenario.Collect(
            twoParticipants, twoSkills, [true, false], From, To, RunningBallVelocity);
        bool[] firstImpaired = [true, false];

        var twoRandom = new SplitMix64(22);
        ContestResolution twoResolution = ContestScenario.Resolve(
            twoCandidates, twoParticipants, twoSkills,
            ContestScenario.Ball(From, RunningBallVelocity), firstImpaired, ref twoRandom);

        Assert.Equal(ContestOutcome.ContactIncompletion, twoResolution.Outcome);
        Assert.Equal(default(PlayerId), twoResolution.Winner);
        Assert.Equal(22UL, twoRandom.State);
    }

    [Fact]
    public void Resolve_LaterContactImpairmentEndsTheContestAfterEarlierAttempts()
    {
        ContactBody receiver = ContestScenario.Receiver(
            0, position: new Vector3(-0.2f, 0f, 0f), velocity: Vector3.Zero);
        ContactBody defender = ContestScenario.Defender(
            1, position: new Vector3(0.2f, 0f, 0f), velocity: RunningBallVelocity);
        ContactBody[] participants = [receiver, defender];
        CatchAttributes[] skills = [ContestScenario.StoneHands, ContestScenario.SureHands];
        CatchCandidate[] candidates = ContestScenario.Collect(
            participants, skills, [false, true], From, To, RunningBallVelocity);
        Assert.Equal(2, candidates.Length);
        bool[] impaired = [false, true];

        var random = new SplitMix64(23);
        ContestResolution resolution = ContestScenario.Resolve(
            candidates, participants, skills, ContestScenario.Ball(From, RunningBallVelocity), impaired, ref random);

        Assert.Equal(ContestOutcome.ContactIncompletion, resolution.Outcome);
        Assert.Equal(default(PlayerId), resolution.Winner);
        Assert.Equal(SplitMix64.StateAfter(23, 1), random.State);
    }

    [Fact]
    public void Resolve_IsStableAcrossRepeatedRunsAndCandidateOrder()
    {
        ContactBody receiver = ContestScenario.Receiver(
            0, position: new Vector3(-0.2f, 0f, 0f), velocity: RunningBallVelocity);
        ContactBody defender = ContestScenario.Defender(
            1, position: new Vector3(0.2f, 0f, 0f), velocity: Vector3.Zero);
        ContactBody[] participants = [receiver, defender];
        CatchAttributes[] skills = [ContestScenario.ContestHands, ContestScenario.ContestHands];
        CatchCandidate[] candidates = ContestScenario.Collect(
            participants, skills, [false, true], From, To, RunningBallVelocity);
        Assert.Equal(2, candidates.Length);

        BallSnapshot ball = ContestScenario.Ball(From, RunningBallVelocity);
        var referenceRandom = new SplitMix64(123);
        ContestResolution reference = ContestScenario.Resolve(
            candidates, participants, skills, ball, null, ref referenceRandom);
        for (int run = 0; run < 50; run++)
        {
            var random = new SplitMix64(123);
            ContestResolution result = ContestScenario.Resolve(
                candidates, participants, skills, ball, null, ref random);
            Assert.Equal(reference, result);
            Assert.Equal(referenceRandom.State, random.State);
        }

        CatchCandidate[] reversed = [candidates[1], candidates[0]];
        for (ulong seed = 0; seed < 50; seed++)
        {
            var orderedRandom = new SplitMix64(seed);
            ContestResolution ordered = ContestScenario.Resolve(
                candidates, participants, skills, ball, null, ref orderedRandom);
            var reversedRandom = new SplitMix64(seed);
            ContestResolution reversedResolution = ContestScenario.Resolve(
                reversed, participants, skills, ball, null, ref reversedRandom);
            Assert.Equal(ordered, reversedResolution);
            Assert.Equal(orderedRandom.State, reversedRandom.State);
        }
    }

    [Fact]
    public void Resolve_CommitsAtMostOneWinnerAcrossSeeds()
    {
        ContactBody receiver = ContestScenario.Receiver(
            0, position: new Vector3(-0.2f, 0f, 0f), velocity: RunningBallVelocity);
        ContactBody defender = ContestScenario.Defender(
            1, position: new Vector3(0.2f, 0f, 0f), velocity: Vector3.Zero);
        ContactBody[] participants = [receiver, defender];
        CatchAttributes[] skills = [ContestScenario.ContestHands, ContestScenario.ContestHands];
        CatchCandidate[] candidates = ContestScenario.Collect(
            participants, skills, [false, true], From, To, RunningBallVelocity);
        Assert.Equal(2, candidates.Length);

        BallSnapshot ball = ContestScenario.Ball(From, RunningBallVelocity);
        for (ulong seed = 0; seed < 300; seed++)
        {
            var random = new SplitMix64(seed);
            ContestResolution resolution = ContestScenario.Resolve(
                candidates, participants, skills, ball, null, ref random);
            bool hasWinner = resolution.Winner.Value > 0;
            bool hasDeflector = resolution.Deflector is not null;
            Assert.False(hasWinner && hasDeflector, "The ball cannot have an owner and a deflector.");

            switch (resolution.Outcome)
            {
                case ContestOutcome.UncontestedCatch:
                case ContestOutcome.ContestedCatch:
                    Assert.True(hasWinner);
                    Assert.False(hasDeflector);
                    Assert.Equal(receiver.Player, resolution.Winner);
                    Assert.Equal(Vector3.Zero, resolution.DeflectionVelocityMetersPerSecond);
                    Assert.Equal(CatchReason.None, resolution.Reason);
                    break;
                case ContestOutcome.Interception:
                    Assert.True(hasWinner);
                    Assert.False(hasDeflector);
                    Assert.Equal(defender.Player, resolution.Winner);
                    Assert.Equal(Vector3.Zero, resolution.DeflectionVelocityMetersPerSecond);
                    Assert.Equal(CatchReason.None, resolution.Reason);
                    break;
                case ContestOutcome.PassDeflected:
                    Assert.False(hasWinner);
                    Assert.True(hasDeflector);
                    Assert.Equal(defender.Player, resolution.Deflector);
                    Assert.True(resolution.DeflectionVelocityMetersPerSecond.Length() > 0f);
                    ContestScenario.AssertFiniteDeflection(resolution.DeflectionVelocityMetersPerSecond);
                    break;
                case ContestOutcome.DroppedContest:
                    Assert.False(hasWinner);
                    Assert.False(hasDeflector);
                    Assert.Equal(Vector3.Zero, resolution.DeflectionVelocityMetersPerSecond);
                    break;
                default:
                    Assert.Fail($"Unexpected contest outcome {resolution.Outcome}.");
                    break;
            }
        }
    }

    [Fact]
    public void Resolve_DrawAccountingMatchesEvaluatedCandidates()
    {
        ContactBody receiver = ContestScenario.Receiver(0, position: Vector3.Zero, velocity: RunningBallVelocity);
        ContactBody[] participants = [receiver];
        BallSnapshot ball = ContestScenario.Ball(From, RunningBallVelocity);
        bool[] notImpaired = [false];

        var emptyRandom = new SplitMix64(55);
        ContestResolution empty = ContestedCatching.Resolve(
            ReadOnlySpan<CatchCandidate>.Empty, participants, [ContestScenario.ContestHands], ball,
            notImpaired, ref emptyRandom);
        Assert.Equal(ContestOutcome.None, empty.Outcome);
        Assert.Equal(55UL, emptyRandom.State);

        CatchAttributes[] sureSkills = [ContestScenario.SureHands];
        CatchCandidate[] sure = ContestScenario.Collect(
            participants, sureSkills, [false], From, To, RunningBallVelocity);
        var sureRandom = new SplitMix64(55);
        ContestResolution caught = ContestScenario.Resolve(
            sure, participants, sureSkills, ball, null, ref sureRandom);
        Assert.Equal(ContestOutcome.UncontestedCatch, caught.Outcome);
        Assert.Equal(SplitMix64.StateAfter(55, 1), sureRandom.State);

        ContactBody firstReceiver = ContestScenario.Receiver(
            0, new PlayerId(3), new Vector3(-0.2f, 0f, 0f), Vector3.Zero);
        ContactBody secondReceiver = ContestScenario.Receiver(
            1, new PlayerId(4), new Vector3(0.2f, 0f, 0f), Vector3.Zero);
        ContactBody[] twoParticipants = [firstReceiver, secondReceiver];
        CatchAttributes[] stoneSkills = [ContestScenario.StoneHands, ContestScenario.StoneHands];
        CatchCandidate[] stone = ContestScenario.Collect(
            twoParticipants, stoneSkills, [false, false], From, To, RunningBallVelocity);
        Assert.Equal(2, stone.Length);
        var stoneRandom = new SplitMix64(55);
        ContestResolution dropped = ContestScenario.Resolve(
            stone, twoParticipants, stoneSkills, ball, null, ref stoneRandom);
        Assert.Equal(ContestOutcome.DroppedContest, dropped.Outcome);
        Assert.Equal(SplitMix64.StateAfter(55, 2), stoneRandom.State);

        ContactBody runningReceiver = ContestScenario.Receiver(
            1, new PlayerId(4), new Vector3(0.2f, 0f, 0f), RunningBallVelocity);
        ContactBody[] mixedParticipants = [firstReceiver, runningReceiver];
        CatchAttributes[] mixedSkills = [ContestScenario.StoneHands, ContestScenario.SureHands];
        CatchCandidate[] mixed = ContestScenario.Collect(
            mixedParticipants, mixedSkills, [false, false], From, To, RunningBallVelocity);
        Assert.Equal(2, mixed.Length);
        var mixedRandom = new SplitMix64(55);
        ContestResolution recovered = ContestScenario.Resolve(
            mixed, mixedParticipants, mixedSkills, ball, null, ref mixedRandom);
        Assert.Equal(ContestOutcome.ContestedCatch, recovered.Outcome);
        Assert.Equal(runningReceiver.Player, recovered.Winner);
        Assert.Equal(SplitMix64.StateAfter(55, 2), mixedRandom.State);

        CatchCandidate[] impairedCandidates = sure;
        bool[] impaired = [true];
        var impairedRandom = new SplitMix64(55);
        ContestResolution incomplete = ContestScenario.Resolve(
            impairedCandidates, participants, sureSkills, ball, impaired, ref impairedRandom);
        Assert.Equal(ContestOutcome.ContactIncompletion, incomplete.Outcome);
        Assert.Equal(55UL, impairedRandom.State);

        ContactBody defender = ContestScenario.Defender(
            0, position: new Vector3(-0.2f, 0f, 0f), velocity: Vector3.Zero);
        ContactBody laterReceiver = ContestScenario.Receiver(
            1, new PlayerId(4), new Vector3(0.2f, 0f, 0f), RunningBallVelocity);
        ContactBody[] contestParticipants = [defender, laterReceiver];
        CatchAttributes[] contestSkills = [ContestScenario.ContestHands, ContestScenario.SureHands];
        CatchCandidate[] contest = ContestScenario.Collect(
            contestParticipants, contestSkills, [true, false], From, To, RunningBallVelocity);
        Assert.Equal(2, contest.Length);
        bool foundDeflection = false;
        for (ulong seed = 0; seed < 1000; seed++)
        {
            var random = new SplitMix64(seed);
            ContestResolution resolution = ContestScenario.Resolve(
                contest, contestParticipants, contestSkills, ball, null, ref random);
            if (resolution.Outcome != ContestOutcome.PassDeflected)
            {
                continue;
            }

            foundDeflection = true;
            Assert.Equal(SplitMix64.StateAfter(seed, 1), random.State);
            break;
        }

        Assert.True(foundDeflection, "Expected a seeded deflection for draw accounting.");
    }

    [Fact]
    public void Resolve_ExecutionMatchesM2CatchingResolve()
    {
        ContactBody receiver = ContestScenario.Receiver(0, position: Vector3.Zero, velocity: Vector3.Zero);
        ContactBody[] participants = [receiver];
        CatchAttributes[] skills = [ContestScenario.ContestHands];
        CatchCandidate[] candidates = ContestScenario.Collect(
            participants, skills, [false], From, To, RunningBallVelocity);
        Assert.Single(candidates);

        BallSnapshot ball = ContestScenario.Ball(From, RunningBallVelocity);
        for (ulong seed = 0; seed < 200; seed++)
        {
            var m2Random = new SplitMix64(seed);
            bool m2Caught = Catching.Resolve(candidates[0].Opportunity, skills[0], ref m2Random);
            var contestRandom = new SplitMix64(seed);
            ContestResolution resolution = ContestScenario.Resolve(
                candidates, participants, skills, ball, null, ref contestRandom);
            bool contestCaught = resolution.Outcome == ContestOutcome.UncontestedCatch;

            Assert.Equal(m2Caught, contestCaught);
            Assert.Equal(m2Random.State, contestRandom.State);
        }
    }

    [Fact]
    public void Resolve_RejectsMismatchedCandidateSlotsAndPlayers()
    {
        ContactBody receiver = ContestScenario.Receiver(0, position: Vector3.Zero, velocity: RunningBallVelocity);
        ContactBody[] participants = [receiver];
        CatchAttributes[] skills = [ContestScenario.SureHands];
        CatchCandidate[] candidates = ContestScenario.Collect(
            participants, skills, [false], From, To, RunningBallVelocity);
        BallSnapshot ball = ContestScenario.Ball(From, RunningBallVelocity);
        bool[] impaired = [false];

        Assert.Throws<ArgumentException>(() =>
        {
            CatchCandidate[] bad = [candidates[0] with { Slot = 9 }];
            var random = new SplitMix64(1);
            _ = ContestedCatching.Resolve(bad, participants, skills, ball, impaired, ref random);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            CatchCandidate[] bad = [candidates[0] with { Player = new PlayerId(9) }];
            var random = new SplitMix64(1);
            _ = ContestedCatching.Resolve(bad, participants, skills, ball, impaired, ref random);
        });
    }

    [Fact]
    public void Resolve_RejectsMismatchedSpansAndInvalidBall()
    {
        ContactBody receiver = ContestScenario.Receiver(0, position: Vector3.Zero, velocity: RunningBallVelocity);
        ContactBody[] participants = [receiver];
        CatchAttributes[] skills = [ContestScenario.SureHands];
        CatchCandidate[] candidates = ContestScenario.Collect(
            participants, skills, [false], From, To, RunningBallVelocity);
        BallSnapshot ball = ContestScenario.Ball(From, RunningBallVelocity);

        Assert.Throws<ArgumentException>(() =>
        {
            var random = new SplitMix64(1);
            _ = ContestedCatching.Resolve(
                candidates, participants, skills, ball, ReadOnlySpan<bool>.Empty, ref random);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            var random = new SplitMix64(1);
            _ = ContestedCatching.Resolve(
                candidates, participants, [], ball, new bool[1], ref random);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            var random = new SplitMix64(1);
            BallSnapshot nonFinite = ContestScenario.Ball(
                From, new Vector3(float.NaN, 0f, 0f));
            _ = ContestedCatching.Resolve(candidates, participants, skills, nonFinite, new bool[1], ref random);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            var random = new SplitMix64(1);
            // Components are inside the cap while the magnitude is about 113 m/s.
            BallSnapshot tooFast = ContestScenario.Ball(From, new Vector3(80f, 80f, 0f));
            _ = ContestedCatching.Resolve(candidates, participants, skills, tooFast, new bool[1], ref random);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            var random = new SplitMix64(1);
            BallSnapshot unknownPhase = ContestScenario.Ball(From, RunningBallVelocity) with
            {
                Phase = (BallPhase)999
            };
            _ = ContestedCatching.Resolve(candidates, participants, skills, unknownPhase, new bool[1], ref random);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            var random = new SplitMix64(1);
            BallSnapshot owned = ContestScenario.Ball(From, RunningBallVelocity) with
            {
                Owner = new PlayerId(3)
            };
            _ = ContestedCatching.Resolve(candidates, participants, skills, owned, new bool[1], ref random);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            var random = new SplitMix64(1);
            BallSnapshot badOrientation = ContestScenario.Ball(From, RunningBallVelocity) with
            {
                Orientation = new Quaternion(1f, 1f, 1f, 1f)
            };
            _ = ContestedCatching.Resolve(
                candidates, participants, skills, badOrientation, new bool[1], ref random);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            var random = new SplitMix64(1);
            BallSnapshot noId = ContestScenario.Ball(From, RunningBallVelocity) with
            {
                Id = new FootballId(0)
            };
            _ = ContestedCatching.Resolve(candidates, participants, skills, noId, new bool[1], ref random);
        });
    }

    [Fact]
    public void Resolve_RejectsDuplicateOrIneligibleCandidates()
    {
        ContactBody receiver = ContestScenario.Receiver(0, position: Vector3.Zero, velocity: RunningBallVelocity);
        ContactBody[] participants = [receiver];
        CatchAttributes[] skills = [ContestScenario.SureHands];
        CatchCandidate[] candidates = ContestScenario.Collect(
            participants, skills, [false], From, To, RunningBallVelocity);
        BallSnapshot ball = ContestScenario.Ball(From, RunningBallVelocity);
        bool[] impaired = [false];

        Assert.Throws<ArgumentException>(() =>
        {
            CatchCandidate[] duplicate = [candidates[0], candidates[0]];
            var random = new SplitMix64(1);
            _ = ContestedCatching.Resolve(duplicate, participants, skills, ball, impaired, ref random);
        });
        Assert.Throws<ArgumentException>(() =>
        {
            CatchCandidate[] ineligible = [candidates[0] with { Opportunity = default }];
            var random = new SplitMix64(1);
            _ = ContestedCatching.Resolve(ineligible, participants, skills, ball, impaired, ref random);
        });
    }
}

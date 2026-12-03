// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Simulation.Contact;

/// <summary>
/// Multi-player catch eligibility and arbitration for an in-flight ball. Each participant is checked by the
/// M2 <see cref="OpenGridiron.Simulation.Passing.Catching.Check"/> sweep; this class only adds contest
/// ordering, one-draw execution, deflection and interception. It never creates a second trajectory model.
/// </summary>
internal static class ContestedCatching
{
    private const float SimultaneousWindow = 0.0001f;
    private const float TightWindowMeters = 2.5f;
    private const float TightestWindowMeters = 0.5f;
    private const float TightWindowPenalty = 0.45f;
    private const float ShortThrowMeters = 12f;
    private const float LongThrowMeters = 32f;
    private const float DeepWindowExtraMeters = 1.5f;
    private const float DeepWindowExtraPenalty = 0.35f;

    /// <summary>Contact is an 11v11 game; the cap keeps stack and shared buffers bounded.</summary>
    private const int MaximumParticipants = 64;

    private const float MaximumPositionMagnitudeMeters = 10_000f;
    private const float MaximumParticipantSpeedMetersPerSecond = 1_000f;
    private const float PositionEpsilonMeters = 0.0001f;
    private const float MinimumAxisLengthSquared = 1e-8f;
    private const float MinimumDeflectionSpeedMetersPerSecond = 0.01f;

    // A per-thread buffer keeps the contract-shaped span overload allocation-free. A returned span is valid
    // until the next Collect call on the same thread; callers that must retain candidates use the buffer
    // overload instead.
    [ThreadStatic]
    private static CatchCandidate[]? _sharedBuffer;

    /// <summary>
    /// Collects every participant with a physical catch opportunity this tick. Candidates are returned in
    /// arbitration order: ascending intersection fraction, then ascending catch distance, then ascending
    /// player ID. Participants without an opportunity (including downed players) are excluded. The frozen
    /// <see cref="ContactBody"/> vocabulary carries no team identity, so this overload treats every participant
    /// as a non-defender; contests containing defenders must use the overload taking defender flags.
    /// </summary>
    internal static ReadOnlySpan<CatchCandidate> Collect(
        Vector3 from,
        Vector3 to,
        Vector3 ballVelocity,
        ReadOnlySpan<ContactBody> participants,
        ReadOnlySpan<CatchAttributes> skills)
    {
        if (participants.Length > MaximumParticipants)
        {
            throw new ArgumentException(
                $"A catch contest supports at most {MaximumParticipants} participants.", nameof(participants));
        }

        CatchCandidate[] buffer = SharedBuffer(participants.Length);
        int count = CollectCore(
            from, to, ballVelocity, participants, participants, skills, default, buffer, flagDefenders: false);
        return buffer.AsSpan(0, count);
    }

    /// <summary>
    /// Collects eligible candidates in arbitration order and flags defenders. <paramref name="defenderFlags"/>
    /// is parallel to <paramref name="participants"/> and <paramref name="skills"/>.
    /// </summary>
    internal static ReadOnlySpan<CatchCandidate> Collect(
        Vector3 from,
        Vector3 to,
        Vector3 ballVelocity,
        ReadOnlySpan<ContactBody> participants,
        ReadOnlySpan<CatchAttributes> skills,
        ReadOnlySpan<bool> defenderFlags)
    {
        if (participants.Length > MaximumParticipants)
        {
            throw new ArgumentException(
                $"A catch contest supports at most {MaximumParticipants} participants.", nameof(participants));
        }

        CatchCandidate[] buffer = SharedBuffer(participants.Length);
        int count = CollectCore(
            from, to, ballVelocity, participants, participants, skills, defenderFlags, buffer, flagDefenders: true);
        return buffer.AsSpan(0, count);
    }

    /// <summary>
    /// Allocation-free Collect overload: fills <paramref name="buffer"/> in arbitration order and returns the
    /// candidate count. <paramref name="defenderFlags"/> is parallel to the participant spans.
    /// </summary>
    internal static int Collect(
        Vector3 from,
        Vector3 to,
        Vector3 ballVelocity,
        ReadOnlySpan<ContactBody> participants,
        ReadOnlySpan<CatchAttributes> skills,
        ReadOnlySpan<bool> defenderFlags,
        Span<CatchCandidate> buffer) =>
        CollectCore(from, to, ballVelocity, participants, participants, skills, defenderFlags, buffer, flagDefenders: true);

    /// <summary>
    /// Synchronized moving-player sweep overload: interpolates each participant from tick-start pose to
    /// sweep-end pose so moving receivers and defenders are checked continuously against the ball sweep.
    /// </summary>
    internal static int Collect(
        Vector3 from,
        Vector3 to,
        Vector3 ballVelocity,
        ReadOnlySpan<ContactBody> previousParticipants,
        ReadOnlySpan<ContactBody> currentParticipants,
        ReadOnlySpan<CatchAttributes> skills,
        ReadOnlySpan<bool> defenderFlags,
        Span<CatchCandidate> buffer) =>
        CollectCore(from, to, ballVelocity, previousParticipants, currentParticipants, skills, defenderFlags, buffer, flagDefenders: true);

    /// <summary>
    /// Resolves a contest in arbitration order. One seeded draw resolves each mixed simultaneous group or
    /// candidate that reaches skill execution; a contact-impaired candidate short-circuits to
    /// <see cref="ContestOutcome.ContactIncompletion"/> without a draw. The first success owns the ball. A
    /// failed defender consumes the same single draw for its catch attempt and deflection decision; a
    /// deflection removes later candidates and returns a bounded velocity derived from the actual ball
    /// velocity and contact geometry.
    /// </summary>
    /// <param name="contactImpaired">
    /// Parallel to <paramref name="participants"/>: true when heavy same-tick contact prevents that participant
    /// from executing a catch. The caller owns the contact premise; this method never recomputes contact.
    /// </param>
    /// <remarks>
    /// A successful offensive candidate is <see cref="ContestOutcome.UncontestedCatch"/> with one candidate and
    /// <see cref="ContestOutcome.ContestedCatch"/> with multiple; a successful defender is always
    /// <see cref="ContestOutcome.Interception"/>. <see cref="ContestOutcome.PassDeflected"/> sets
    /// <see cref="ContestResolution.Deflector"/> and leaves the winner default;
    /// <see cref="ContestOutcome.DroppedContest"/> and <see cref="ContestOutcome.ContactIncompletion"/> also
    /// leave the winner default. The deflection speed never exceeds the incoming ball speed.
    /// </remarks>
    internal static ContestResolution Resolve(
        ReadOnlySpan<CatchCandidate> candidates,
        ReadOnlySpan<ContactBody> participants,
        ReadOnlySpan<CatchAttributes> skills,
        in BallSnapshot ball,
        ReadOnlySpan<bool> contactImpaired,
        ref SplitMix64 random,
        bool simultaneousCatchToOffense = false,
        bool fullFieldContest = false,
        Vector3? sweepStart = null,
        float nearestDefenderMeters = float.PositiveInfinity,
        float throwDistanceMeters = 0f)
    {
        if (participants.Length != skills.Length)
        {
            throw new ArgumentException("Catch skills must be supplied for every participant.", nameof(skills));
        }

        if (contactImpaired.Length != participants.Length)
        {
            throw new ArgumentException(
                "Contact impairment must be supplied for every participant.", nameof(contactImpaired));
        }

        if (participants.Length > MaximumParticipants)
        {
            throw new ArgumentException(
                $"A catch contest supports at most {MaximumParticipants} participants.", nameof(participants));
        }

        ValidateParticipants(participants);
        ValidateSkills(skills);
        ValidateBall(ball);
        if (candidates.Length == 0)
        {
            return ContestResolution.None;
        }

        if (candidates.Length > MaximumParticipants)
        {
            throw new ArgumentException(
                $"A catch contest supports at most {MaximumParticipants} candidates.", nameof(candidates));
        }

        ValidateCandidates(candidates, participants);

        Span<CatchCandidate> ordered = stackalloc CatchCandidate[candidates.Length];
        candidates.CopyTo(ordered);
        SortCandidates(ordered);

        bool hasDefenderContester = false;
        if (fullFieldContest && ordered.Length > 1)
        {
            for (int k = 0; k < ordered.Length; k++)
            {
                if (ordered[k].Defender)
                {
                    hasDefenderContester = true;
                    break;
                }
            }
        }

        Span<bool> resolved = stackalloc bool[ordered.Length];
        resolved.Clear();
        Span<int> simultaneousMembers = stackalloc int[ordered.Length];
        Span<float> simultaneousChances = stackalloc float[ordered.Length];
        for (int i = 0; i < ordered.Length; i++)
        {
            if (resolved[i])
            {
                continue;
            }

            CatchCandidate candidate = ordered[i];
            int participantIndex = FindParticipantIndex(participants, candidate.Slot);
            if (contactImpaired[participantIndex])
            {
                // No possession transition occurs. The caller supplied the contact premise and already knows
                // which participant was impaired, so ContestResolution.Winner stays default.
                return new ContestResolution(
                    ContestOutcome.ContactIncompletion, default, null, Vector3.Zero, CatchReason.None);
            }

            CatchAttributes skill = skills[participantIndex];
            float chance = ContestChance(candidate, skill);

            int groupEnd = i + 1;
            bool hasOpponent = false;
            if (simultaneousCatchToOffense)
            {
                for (; groupEnd < ordered.Length; groupEnd++)
                {
                    CatchCandidate other = ordered[groupEnd];
                    float gap = other.Opportunity.Fraction - candidate.Opportunity.Fraction;
                    bool withinWindow = gap <= SimultaneousWindow;
                    if (!withinWindow && PredicateMargins.Observer is null)
                    {
                        break;
                    }

                    int otherIndex = FindParticipantIndex(participants, other.Slot);
                    if (resolved[groupEnd] || contactImpaired[otherIndex])
                    {
                        if (!withinWindow)
                        {
                            break;
                        }

                        simultaneousMembers[groupEnd] = -1;
                        continue;
                    }

                    PredicateMargins.Observe(MarginSite.SimultaneousCatchWindow,
                        candidate.Player.Value, gap, SimultaneousWindow);
                    if (!withinWindow)
                    {
                        break;
                    }

                    hasOpponent |= other.Defender != candidate.Defender;
                    simultaneousMembers[groupEnd] = otherIndex;
                }
            }

            if (hasOpponent)
            {
                // D-070: pool all eligible catches within the earliest candidate's window. Each side's
                // probability is the chance that any of its candidates catches independently. Offense
                // wins a simultaneous catch, so defense can intercept only if every receiver misses.
                simultaneousMembers[i] = participantIndex;
                float offenseChance = 0f;
                float defenseChance = 0f;
                for (int j = i; j < groupEnd; j++)
                {
                    int memberIndex = simultaneousMembers[j];
                    if (memberIndex < 0)
                    {
                        simultaneousChances[j] = -1f;
                        continue;
                    }

                    float memberChance = j == i ? chance : ContestChance(ordered[j], skills[memberIndex]);
                    simultaneousChances[j] = memberChance;
                    resolved[j] = true;
                    if (ordered[j].Defender)
                    {
                        defenseChance = AnyCatchChance(defenseChance, memberChance);
                    }
                    else
                    {
                        offenseChance = AnyCatchChance(offenseChance, memberChance);
                    }
                }

                ReadOnlySpan<CatchCandidate> group = ordered[i..groupEnd];
                ReadOnlySpan<float> chances = simultaneousChances[i..groupEnd];
                double jointRoll = random.NextUnitInterval(DrawSite.ContestedCatchExecution, candidate.Player.Value);
                float simultaneousCutoff = offenseChance * defenseChance;
                PredicateMargins.ObserveScaled(MarginSite.ContestedCatchRoll, candidate.Player.Value,
                    jointRoll, simultaneousCutoff, 1.0);
                bool simultaneous = jointRoll < simultaneousCutoff;
                if (!simultaneous)
                {
                    PredicateMargins.ObserveScaled(MarginSite.ContestedCatchRoll, candidate.Player.Value,
                        jointRoll, offenseChance, 1.0);
                }

                if (jointRoll < offenseChance)
                {
                    double offenseRoll = simultaneous
                        ? jointRoll / simultaneousCutoff * offenseChance
                        : (jointRoll - simultaneousCutoff) / (offenseChance - simultaneousCutoff) * offenseChance;
                    PlayerId winner = SimultaneousWinner(group, chances, defender: false, offenseRoll);
                    return new ContestResolution(ContestOutcome.ContestedCatch, winner, null,
                        Vector3.Zero, CatchReason.None, Simultaneous: simultaneous);
                }

                float interceptionStart = 1f - defenseChance * (1f - offenseChance);
                PredicateMargins.ObserveScaled(MarginSite.ContestedCatchRoll, candidate.Player.Value,
                    jointRoll, interceptionStart, 1.0);
                if (jointRoll >= interceptionStart)
                {
                    double defenseRoll = (1.0 - jointRoll) / (1.0 - interceptionStart) * defenseChance;
                    PlayerId winner = SimultaneousWinner(group, chances, defender: true, defenseRoll);
                    return new ContestResolution(ContestOutcome.Interception, winner, null,
                        Vector3.Zero, CatchReason.None);
                }

                float missWidth = interceptionStart - offenseChance;
                float jointResidual = missWidth > 1e-6f
                    ? Math.Clamp((float)((jointRoll - offenseChance) / missWidth), 0f, 1f)
                    : 0f;
                // On a joint miss, preserve arbitration order for the defenders' deflection attempts.
                for (int j = i; j < groupEnd; j++)
                {
                    CatchCandidate defense = ordered[j];
                    if (!defense.Defender || simultaneousChances[j] < 0f)
                    {
                        continue;
                    }

                    int defenseIndex = simultaneousMembers[j];
                    if (!ShouldDeflect(defense, skills[defenseIndex], participants[defenseIndex], jointResidual, fullFieldContest))
                    {
                        continue;
                    }

                    BallSnapshot jointImpact = sweepStart is { } jointStart
                        ? ball with { PositionMeters = Vector3.Lerp(jointStart, ball.PositionMeters, defense.Opportunity.Fraction) }
                        : ball;
                    Vector3 jointDeflection = DeflectionVelocity(
                        jointImpact, participants[defenseIndex], defense.Opportunity, jointResidual);
                    return new ContestResolution(
                        ContestOutcome.PassDeflected, default, defense.Player, jointDeflection, CatchReason.SkillError)
                    { DeflectionPositionMeters = jointImpact.PositionMeters };
                }

                continue;
            }

            double roll = random.NextUnitInterval(DrawSite.ContestedCatchExecution, candidate.Player.Value);
            PredicateMargins.ObserveScaled(MarginSite.ContestedCatchRoll, candidate.Player.Value, roll, chance, 1.0);
            if (roll < chance)
            {
                ContestOutcome outcome = candidate.Defender
                    ? ContestOutcome.Interception
                    : ordered.Length > 1
                        ? ContestOutcome.ContestedCatch
                        : ContestOutcome.UncontestedCatch;
                return new ContestResolution(outcome, candidate.Player, null, Vector3.Zero, CatchReason.None);
            }

            if (!candidate.Defender)
            {
                // A failed offensive attempt drops the ball for the next ordered candidate; it never ends
                // the contest by itself.
                continue;
            }

            float residual = ResidualAfterFailure(roll, chance);
            if (!ShouldDeflect(candidate, skill, participants[participantIndex], residual, fullFieldContest))
            {
                // The defender got a hand to the ball but could not control it; a non-deflecting failure
                // leaves the ball live for later candidates in the same tick.
                continue;
            }

            BallSnapshot impact = sweepStart is { } start
                ? ball with { PositionMeters = Vector3.Lerp(start, ball.PositionMeters, candidate.Opportunity.Fraction) }
                : ball;
            Vector3 deflection = DeflectionVelocity(
                impact, participants[participantIndex], candidate.Opportunity, residual);
            return new ContestResolution(
                ContestOutcome.PassDeflected, default, candidate.Player, deflection, CatchReason.SkillError)
            { DeflectionPositionMeters = impact.PositionMeters };
        }

        return new ContestResolution(
            ContestOutcome.DroppedContest, default, null, Vector3.Zero, CatchReason.SkillError);

        float ContestChance(in CatchCandidate contestant, CatchAttributes contestantSkill)
        {
            float chance = ExecutionChance(contestant.Opportunity, contestantSkill);
            if (!fullFieldContest)
            {
                return chance;
            }

            if (contestant.Defender)
            {
                return Math.Clamp(chance * 1.25f, 0f, 0.72f);
            }

            // In a full game an uncontested receiver finishes most catches the drill execution roll would miss
            // (a receiver who cannot catch still cannot); how close the nearest defender is at the catch point
            // decides the rest.
            return hasDefenderContester
                ? chance * 0.50f
                : (1f - SimMath.Pow(1f - chance, OpenCatchMissExponent(throwDistanceMeters))) *
                    TightWindowFactor(nearestDefenderMeters, throwDistanceMeters);
        }
    }

    private static float OpenCatchMissExponent(float throwDistanceMeters)
    {
        float depth = Math.Clamp((throwDistanceMeters - ShortThrowMeters) / (LongThrowMeters - ShortThrowMeters), 0f, 1f);
        return ScrimmageCalibration.ShortOpenCatchMissExponent +
            (ScrimmageCalibration.DeepOpenCatchMissExponent - ScrimmageCalibration.ShortOpenCatchMissExponent) * depth;
    }

    private static float AnyCatchChance(float earlierChance, float chance) =>
        earlierChance == 0f ? chance : 1f - (1f - earlierChance) * (1f - chance);

    private static PlayerId SimultaneousWinner(ReadOnlySpan<CatchCandidate> group, ReadOnlySpan<float> chances,
        bool defender, double roll)
    {
        float cumulativeChance = 0f;
        PlayerId lastPossibleWinner = default;
        for (int i = 0; i < group.Length; i++)
        {
            if (group[i].Defender != defender || chances[i] <= 0f)
            {
                continue;
            }

            // This candidate wins when it catches and every earlier candidate on its side misses.
            lastPossibleWinner = group[i].Player;
            cumulativeChance = AnyCatchChance(cumulativeChance, chances[i]);
            if (roll < cumulativeChance)
            {
                return lastPossibleWinner;
            }
        }

        // The rescaled roll can land on the group's upper endpoint due to rounding.
        return lastPossibleWinner;
    }

    private static int CollectCore(
        Vector3 from,
        Vector3 to,
        Vector3 ballVelocity,
        ReadOnlySpan<ContactBody> previousParticipants,
        ReadOnlySpan<ContactBody> participants,
        ReadOnlySpan<CatchAttributes> skills,
        ReadOnlySpan<bool> defenderFlags,
        Span<CatchCandidate> buffer,
        bool flagDefenders)
    {
        if (participants.Length != skills.Length || previousParticipants.Length != participants.Length)
        {
            throw new ArgumentException("Catch skills and previous poses must be supplied for every participant.", nameof(skills));
        }

        if (participants.Length > MaximumParticipants)
        {
            throw new ArgumentException(
                $"A catch contest supports at most {MaximumParticipants} participants.", nameof(participants));
        }

        if (buffer.Length < participants.Length)
        {
            throw new ArgumentException(
                "The candidate buffer must have room for every participant.", nameof(buffer));
        }

        if (flagDefenders && defenderFlags.Length != participants.Length)
        {
            throw new ArgumentException(
                "Defender flags must be supplied for every participant.", nameof(defenderFlags));
        }

        ValidateSegment(from, to, ballVelocity);
        ValidateParticipants(participants);
        ValidateSkills(skills);

        int count = 0;
        for (int i = 0; i < participants.Length; i++)
        {
            ContactBody participant = participants[i];
            if (participant.Status == ContactStatus.Downed)
            {
                continue;
            }

            PlayerSnapshot previousPose = ToSnapshot(previousParticipants[i]);
            PlayerSnapshot currentPose = ToSnapshot(participant);
            PlayerPhysicalProperties physical = ToPhysical(participant);
            CatchOpportunity opportunity = Catching.Check(
                from, to, ballVelocity, previousPose, currentPose, physical, skills[i]);
            if (!opportunity.Eligible)
            {
                continue;
            }

            bool defender = flagDefenders && defenderFlags[i];
            buffer[count++] = new CatchCandidate(
                participant.Slot, participant.Player, opportunity, defender);
        }

        SortCandidates(buffer[..count]);
        return count;
    }

    private static CatchCandidate[] SharedBuffer(int length)
    {
        CatchCandidate[]? buffer = _sharedBuffer;
        if (buffer is null || buffer.Length < length)
        {
            buffer = new CatchCandidate[length];
            _sharedBuffer = buffer;
        }

        return buffer;
    }

    /// <summary>
    /// M2 execution roll. This mirrors <see cref="OpenGridiron.Simulation.Passing.Catching.Resolve"/> exactly;
    /// the shared test suite asserts outcome and draw parity against the M2 helper.
    /// </summary>
    private static float ExecutionChance(in CatchOpportunity opportunity, CatchAttributes skill)
    {
        float hands = FiniteClamp(skill.Hands, 0f, 1f, 0f);
        float tracking = FiniteClamp(skill.Tracking, 0f, 1f, 0.84f);
        float quality = float.IsFinite(opportunity.Quality)
            ? Math.Clamp(opportunity.Quality, 0f, 1f)
            : 0f;
        return Catching.ExecutionChance(hands, tracking, quality);
    }

    /// <summary>
    /// An open receiver almost always finishes the catch; a defender closing on him at the catch point, even one
    /// not close enough to play the ball himself, makes the window tight and the catch harder. A longer throw
    /// hangs longer, so a nearby defender has more time to find and play it: the window widens and the
    /// penalty grows with throw distance.
    /// </summary>
    internal static float TightWindowFactor(float nearestDefenderMeters, float throwDistanceMeters = 0f)
    {
        float downfield = Math.Clamp(
            (throwDistanceMeters - ShortThrowMeters) / (LongThrowMeters - ShortThrowMeters), 0f, 1f);
        float window = TightWindowMeters + DeepWindowExtraMeters * downfield;
        if (!float.IsFinite(nearestDefenderMeters) || nearestDefenderMeters >= window)
        {
            return 1f;
        }

        float closeness = Math.Clamp(
            (window - nearestDefenderMeters) / (window - TightestWindowMeters), 0f, 1f);
        return 1f - (TightWindowPenalty + DeepWindowExtraPenalty * downfield) * closeness;
    }

    private static float ResidualAfterFailure(double roll, float chance)
    {
        if (chance >= 1f)
        {
            return 1f;
        }

        double residual = (roll - chance) / (1.0 - chance);
        return float.IsFinite((float)residual) ? Math.Clamp((float)residual, 0f, 1f) : 0f;
    }

    /// <summary>
    /// Converts a failed catch roll into a deflection decision. The draw is shared with the failed execution
    /// attempt, so a candidate consumes exactly one draw either way. Hands gate contact on the ball: a
    /// defender with no ball skill can still fail without a deflection.
    /// </summary>
    private static bool ShouldDeflect(
        in CatchCandidate candidate, CatchAttributes skill, in ContactBody defender, float residual,
        bool fullFieldContest = false)
    {
        float hands = FiniteClamp(skill.Hands, 0f, 1f, 0f);
        if (hands <= 0f)
        {
            return false;
        }

        float quality = FiniteClamp(candidate.Opportunity.Quality, 0f, 1f, 0f);
        float anticipation = FiniteClamp(defender.Attributes.Anticipation, 0f, 1f, 0.7f);
        float deflectionChance = Math.Clamp(
            MathF.Sqrt(hands) * ((fullFieldContest ? 0.56f : 0.42f) + 0.36f * quality + 0.22f * anticipation),
            0f, 0.95f);
        PredicateMargins.ObserveScaled(MarginSite.ContestedCatchRoll, candidate.Player.Value,
            residual, deflectionChance, 1.0);
        return residual < deflectionChance;
    }

    /// <summary>
    /// Produces a finite, bounded deflection velocity from the actual ball velocity and the defender/ball
    /// contact geometry. The outgoing speed never exceeds the incoming speed, so the resolution cannot add
    /// energy or move the ball; the integration applies this velocity at the committed ball position.
    /// </summary>
    private static Vector3 DeflectionVelocity(
        in BallSnapshot ball, in ContactBody defender, in CatchOpportunity opportunity, float residual)
    {
        Vector3 incoming = ball.VelocityMetersPerSecond;
        float speed = incoming.Length();
        if (!float.IsFinite(speed) || speed <= MinimumDeflectionSpeedMetersPerSecond)
        {
            return Vector3.Zero;
        }

        Vector3 normal = ball.PositionMeters - defender.PositionMeters;
        float distance = normal.Length();
        if (distance > PositionEpsilonMeters)
        {
            normal /= distance;
        }
        else
        {
            normal = HeadingDirection(defender.HeadingRadians);
        }

        if (!IsFinite(normal) || normal.LengthSquared() <= MinimumAxisLengthSquared)
        {
            normal = Vector3.UnitX;
        }

        normal = Vector3.Normalize(normal);
        float approach = Vector3.Dot(incoming, normal);
        Vector3 direction = approach < 0f ? incoming - 2f * approach * normal : incoming;
        float directionLength = direction.Length();
        direction = directionLength > PositionEpsilonMeters ? direction / directionLength : normal;

        Vector3 side = Vector3.Cross(normal, Vector3.UnitZ);
        if (side.LengthSquared() <= MinimumAxisLengthSquared)
        {
            side = Vector3.Cross(normal, Vector3.UnitY);
        }

        if (side.LengthSquared() <= MinimumAxisLengthSquared)
        {
            side = Vector3.UnitY;
        }

        side = Vector3.Normalize(side);
        float quality = FiniteClamp(opportunity.Quality, 0f, 1f, 0f);

        // Continuous seeded scatter: residual 0.5 leaves the reflected path nearly intact, while the ends
        // of the unit interval fan the ball toward either shoulder. Quality narrows the fan.
        float scatter = (2f * residual - 1f) * (0.35f + 0.35f * (1f - quality));
        direction += side * scatter;

        // A ball meeting a body above its centre pops slightly upward; this remains a direction change, not
        // a position teleport.
        direction.Z += 0.05f + 0.15f * MathF.Max(0f, normal.Z);
        float length = direction.Length();
        direction = float.IsFinite(length) && length > PositionEpsilonMeters ? direction / length : normal;

        float retention = Math.Clamp(0.45f + 0.25f * (1f - quality) + 0.1f * residual, 0.35f, 0.85f);
        float outgoingSpeed = MathF.Min(speed, speed * retention);
        Vector3 deflection = direction * outgoingSpeed;
        return IsFinite(deflection) ? deflection : Vector3.Zero;
    }

    private static Vector3 HeadingDirection(double heading) =>
        new((float)SimMath.Cos(heading), (float)SimMath.Sin(heading), 0f);

    private static void ValidateSegment(Vector3 from, Vector3 to, Vector3 ballVelocity)
    {
        if (!IsBounded(from, MaximumPositionMagnitudeMeters) ||
            !IsBounded(to, MaximumPositionMagnitudeMeters))
        {
            throw new ArgumentException("The catch sweep segment must be finite and bounded.", nameof(from));
        }

        if (!IsBoundedSpeed(ballVelocity, FootballPhysics.MaximumBallStepSpeedMetersPerSecond))
        {
            throw new ArgumentException("The ball velocity must be finite and bounded.", nameof(ballVelocity));
        }
    }

    private static void ValidateParticipants(ReadOnlySpan<ContactBody> participants)
    {
        for (int i = 0; i < participants.Length; i++)
        {
            ContactBody body = participants[i];
            if (body.Slot < 0 || body.Player.Value <= 0)
            {
                throw new ArgumentException(
                    "Every participant needs a non-negative slot and a positive player ID.", nameof(participants));
            }

            if (!Enum.IsDefined(body.Status))
            {
                throw new ArgumentException("Every participant needs a defined contact status.", nameof(participants));
            }

            if (!IsBounded(body.PositionMeters, MaximumPositionMagnitudeMeters) ||
                !IsBoundedSpeed(body.VelocityMetersPerSecond, MaximumParticipantSpeedMetersPerSecond) ||
                !double.IsFinite(body.HeadingRadians) ||
                body.HeadingRadians is < -Math.PI or >= Math.PI)
            {
                throw new ArgumentException(
                    "Every participant needs a finite pose and bounded velocity.", nameof(participants));
            }

            if (!float.IsFinite(body.MassKilograms) || body.MassKilograms <= 0f ||
                !float.IsFinite(body.CollisionRadiusMeters) || body.CollisionRadiusMeters <= 0f ||
                !float.IsFinite(body.GroundTraction) || body.GroundTraction is < 0.2f or > 2f ||
                !float.IsFinite(body.HeightMeters) || body.HeightMeters is < 1f or > 2.5f ||
                !(body.Balance is >= 0f and <= 1f))
            {
                throw new ArgumentException(
                    "Every participant needs valid physical properties and bounded balance.", nameof(participants));
            }

            if (body.Attributes is null)
            {
                throw new ArgumentException("Every participant needs contact attributes.", nameof(participants));
            }

            body.Attributes.Validate();

            for (int j = 0; j < i; j++)
            {
                if (participants[j].Slot == body.Slot || participants[j].Player == body.Player)
                {
                    throw new ArgumentException(
                        "Participant slots and player IDs must be unique.", nameof(participants));
                }
            }
        }
    }

    private static void ValidateSkills(ReadOnlySpan<CatchAttributes> skills)
    {
        for (int i = 0; i < skills.Length; i++)
        {
            if (skills[i] is null)
            {
                throw new ArgumentException("Every participant needs catch attributes.", nameof(skills));
            }

            skills[i].Validate();
        }
    }

    private static void ValidateCandidates(
        ReadOnlySpan<CatchCandidate> candidates, ReadOnlySpan<ContactBody> participants)
    {
        for (int i = 0; i < candidates.Length; i++)
        {
            CatchCandidate candidate = candidates[i];
            if (candidate.Slot < 0 || candidate.Player.Value <= 0)
            {
                throw new ArgumentException(
                    "Every candidate needs a non-negative slot and a positive player ID.", nameof(candidates));
            }

            int participantIndex = FindParticipantIndex(participants, candidate.Slot);
            if (participantIndex < 0 || participants[participantIndex].Player != candidate.Player)
            {
                throw new ArgumentException(
                    "Every candidate must match a participating slot and player.", nameof(candidates));
            }

            if (!candidate.Opportunity.Eligible)
            {
                throw new ArgumentException("Every candidate must carry an eligible opportunity.", nameof(candidates));
            }

            if (!Enum.IsDefined(candidate.Opportunity.Kind) ||
                !Enum.IsDefined(candidate.Opportunity.Reason))
            {
                throw new ArgumentException(
                    "Every candidate needs a defined catch kind and reason.", nameof(candidates));
            }

            if (candidate.Opportunity.Kind == CatchKind.None ||
                candidate.Opportunity.Reason != CatchReason.None)
            {
                throw new ArgumentException(
                    "An eligible candidate needs a catch kind and no failure reason.", nameof(candidates));
            }

            if (!float.IsFinite(candidate.Opportunity.Fraction) ||
                candidate.Opportunity.Fraction is < 0f or > 1f ||
                !float.IsFinite(candidate.Opportunity.Quality) ||
                candidate.Opportunity.Quality is < 0f or > 1f ||
                !float.IsFinite(candidate.Opportunity.Distance) || candidate.Opportunity.Distance < 0f)
            {
                throw new ArgumentException(
                    "Every candidate needs finite, bounded opportunity diagnostics.", nameof(candidates));
            }

            for (int j = 0; j < i; j++)
            {
                if (candidates[j].Slot == candidate.Slot || candidates[j].Player == candidate.Player)
                {
                    throw new ArgumentException(
                        "A player may appear in only one catch candidate.", nameof(candidates));
                }
            }
        }
    }

    private static void ValidateBall(in BallSnapshot ball)
    {
        if (ball.Id.Value <= 0 || !Enum.IsDefined(ball.Phase))
        {
            throw new ArgumentException("The ball needs a positive ID and a defined phase.", nameof(ball));
        }

        if (ball.Phase is not (BallPhase.InFlight or BallPhase.Loose) || ball.Owner.HasValue)
        {
            throw new ArgumentException("A catch contest requires a live, unowned ball.", nameof(ball));
        }

        if (!IsBounded(ball.PositionMeters, MaximumPositionMagnitudeMeters) ||
            !IsBoundedSpeed(
                ball.VelocityMetersPerSecond, FootballPhysics.MaximumBallStepSpeedMetersPerSecond) ||
            !IsBoundedSpeed(
                ball.AngularVelocityRadiansPerSecond, FootballPhysics.MaximumAngularSpeedRadiansPerSecond))
        {
            throw new ArgumentException("The ball pose and velocities must be finite and bounded.", nameof(ball));
        }

        float orientationLengthSquared = ball.Orientation.LengthSquared();
        if (!IsFinite(ball.Orientation) ||
            !float.IsFinite(orientationLengthSquared) ||
            orientationLengthSquared is < 0.998f or > 1.002f)
        {
            throw new ArgumentException("The ball orientation must be finite and unit length.", nameof(ball));
        }
    }

    private static void SortCandidates(Span<CatchCandidate> candidates)
    {
        for (int i = 1; i < candidates.Length; i++)
        {
            CatchCandidate candidate = candidates[i];
            int j = i - 1;
            while (j >= 0 && Compare(candidate, candidates[j]) < 0)
            {
                candidates[j + 1] = candidates[j];
                j--;
            }

            candidates[j + 1] = candidate;
        }
    }

    private static int Compare(in CatchCandidate first, in CatchCandidate second)
    {
        PredicateMargins.ObserveCatchCandidateFractions(
            first.Opportunity.Fraction, second.Opportunity.Fraction, first.Player.Value);
        int fraction = first.Opportunity.Fraction.CompareTo(second.Opportunity.Fraction);
        if (fraction != 0)
        {
            return fraction;
        }

        if (PredicateMargins.Observer is not null)
        {
            double distanceScale = Math.Max(first.Opportunity.Distance, second.Opportunity.Distance);
            PredicateMargins.ObserveScaled(MarginSite.CatchCandidateDistance, first.Player.Value,
                first.Opportunity.Distance, second.Opportunity.Distance,
                distanceScale > 0.0 ? distanceScale : 1.0);
        }

        int distance = first.Opportunity.Distance.CompareTo(second.Opportunity.Distance);
        return distance != 0 ? distance : first.Player.Value.CompareTo(second.Player.Value);
    }

    private static int FindParticipantIndex(ReadOnlySpan<ContactBody> participants, int slot)
    {
        for (int i = 0; i < participants.Length; i++)
        {
            if (participants[i].Slot == slot)
            {
                return i;
            }
        }

        return -1;
    }

    private static PlayerSnapshot ToSnapshot(in ContactBody body) =>
        new(
            new EntityId(1),
            body.Player,
            new TeamId(1),
            body.PositionMeters,
            body.VelocityMetersPerSecond,
            body.HeadingRadians);

    // Catching.Check consumes height, posed position/velocity/facing and catch attributes only. The other
    // locomotion properties are retained as valid placeholders so the M2 pose type does not need a wider
    // contract for this sweep.
    private static PlayerPhysicalProperties ToPhysical(in ContactBody body) =>
        new(
            body.MassKilograms,
            8f,
            9f,
            10f,
            20f,
            6f,
            body.HeightMeters,
            body.GroundTraction);

    private static float FiniteClamp(float value, float minimum, float maximum, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;

    private static bool IsBounded(Vector3 value, float maximumMagnitude) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) &&
        MathF.Abs(value.X) <= maximumMagnitude &&
        MathF.Abs(value.Y) <= maximumMagnitude &&
        MathF.Abs(value.Z) <= maximumMagnitude;

    private static bool IsBoundedSpeed(Vector3 value, float maximumMagnitude) =>
        IsFinite(value) && value.Length() <= maximumMagnitude;

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool IsFinite(Quaternion value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) &&
        float.IsFinite(value.Z) && float.IsFinite(value.W);
}

// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Contact;

/// <summary>
/// Contact-induced possession loss and deterministic loose-ball recovery. The helpers consume the frozen
/// M3 contact records and the versioned outcomes stream only; they never move players, resolve collisions
/// or advance the football. A committed <see cref="FumbleDecision"/> is handed to the runtime, which turns
/// it into a loose <see cref="BallSnapshot"/> and reuses the M2 <c>FootballPhysics</c> sweep for every
/// subsequent bounce, roll and settle.
/// </summary>
/// <remarks>
/// <para>
/// Seeded draws are consumed only where the milestone contract allows them: exactly one when a contact
/// intensity strictly exceeds <see cref="ContactEvaluationThreshold"/> (carrier contact) or
/// <see cref="ThrowHitEvaluationThreshold"/> (quarterback throw preparation), and exactly one per recovery
/// candidate that survives the deterministic eligibility filters. A contact at or below its threshold, an
/// ineligible recovery candidate and an empty recovery tick consume no draws at all.
/// </para>
/// <para>
/// The carrier contact chance is physical rather than a flat rating roll. It combines the normalized
/// contact severity above the threshold, the impact angle relative to the carrier's facing (blindside and
/// ball-side exposure add risk, front-side bracing reduces it), the carrier's ball security and balance,
/// and the contact's tackle/shed technique. Being downed raises the risk slightly and selects
/// <see cref="FumbleReason.TackleStrip"/> instead of <see cref="FumbleReason.CollisionStrip"/>.
/// </para>
/// </remarks>
internal static class Fumbles
{
    /// <summary>
    /// Minimum normalized contact severity that opens a carrier strip evaluation. A contact at or below this
    /// value returns <see cref="FumbleDecision.None"/> without consuming a draw. The lead's contact runtime
    /// derives the severity from closing speed, effective mass ratio and carrier balance, then applies
    /// carrying/protection intent adjustments before calling; this helper never repeats those adjustments.
    /// </summary>
    internal const float ContactEvaluationThreshold = 0.35f;

    /// <summary>
    /// Minimum normalized contact severity that opens a quarterback throw-preparation strip. It is higher than
    /// <see cref="ContactEvaluationThreshold"/> because a quarterback braces with both hands on the football
    /// while preparing to throw. A hit at or below this value consumes no draw and cannot fumble.
    /// </summary>
    internal const float ThrowHitEvaluationThreshold = 0.55f;

    /// <summary>
    /// Hard ceiling for a fumble release speed. A strip transfers only hand/arm momentum, so it stays well
    /// below <c>FootballPhysics.MaximumBallSpeedMetersPerSecond</c> (50 m/s) and the 45 m/s M2 throw-release
    /// ceiling; 18 m/s is a plausible knockout speed for a bounded release.
    /// </summary>
    internal const float MaximumFumbleReleaseSpeedMetersPerSecond = 18f;

    /// <summary>
    /// Hard ceiling for the release tumble. A knocked-out football tumbles slowly compared with a spiral and
    /// remains far inside <c>FootballPhysics.MaximumAngularSpeedRadiansPerSecond</c> (250 rad/s).
    /// </summary>
    internal const float MaximumTumbleAngularSpeedRadiansPerSecond = 12f;

    /// <summary>Lowest balance at which a player may attempt to fall on a loose football.</summary>
    internal const float MinimumRecoveryBalance = 0.25f;

    /// <summary>Longest accepted recovery step, matching the fixed-step ceiling used by the M2 ball physics.</summary>
    internal const float MaximumRecoveryStepSeconds = 0.25f;

    // Shared with Possession.Hand: the ball is carried at 58% of standing height.
    private const float HandHeightRatio = 0.58f;
    private const float HandForwardMeters = 0.20f;
    private const float HandRightMeters = 0.16f;
    private const float ContactSideOffsetMeters = 0.25f;

    private const float BaseContactStripChance = 0.55f;
    private const float BaseThrowHitChance = 0.60f;
    private const float BaseRecoveryChance = 0.60f;
    private const float MaximumContactChance = 0.95f;
    private const float MaximumRecoveryChance = 0.95f;
    private const float MinimumRecoveryChance = 0.02f;

    private const float MinimumOutwardReleaseSpeedMetersPerSecond = 1.2f;
    private const float ContactImpulseBaseMetersPerSecond = 2.5f;
    private const float ContactImpulsePerIntensityMetersPerSecond = 5.5f;
    private const float ThrowImpulseBaseMetersPerSecond = 3.5f;
    private const float ThrowImpulsePerIntensityMetersPerSecond = 6.0f;
    private const float ReleaseLiftBaseMetersPerSecond = 0.6f;
    private const float ReleaseLiftPerIntensityMetersPerSecond = 1.2f;
    private const float TumbleBaseRadiansPerSecond = 2f;
    private const float TumblePerIntensityRadiansPerSecond = 4f;

    private const float DirectionEpsilon = 0.0001f;
    private const float PositionToleranceMeters = 0.0001f;
    private const float MaximumBodyPositionMagnitudeMeters = 10_000f;
    private const float MaximumBodySpeedMetersPerSecond = 1_000f;
    private const float MinimumRecoveryAnticipation = 0.85f;
    private const float RecoveryAnticipationSpan = 0.15f;
    private const float RecoveryReactionReferenceSeconds = 1f / 60f;
    private const float RecoveryTimingFloor = 0.4f;
    private const float RecoveryTimingSpan = 0.6f;

    /// <summary>
    /// Evaluates one carrier contact for contact-induced possession loss.
    /// </summary>
    /// <param name="carrier">
    /// The authoritative ball carrier before contact adjustment. <see cref="ContactBody.Attributes"/> must
    /// contain the committed M3 attributes, including <see cref="ContactAttributes.BallSecurity"/>; the
    /// pre-contact <see cref="ContactBody.Balance"/> is used directly.
    /// </param>
    /// <param name="contact">
    /// The contacting defender before contact adjustment. Only its position, velocity, heading and
    /// <see cref="ContactAttributes.ShedTechnique"/>/<see cref="ContactAttributes.TackleTechnique"/> affect the
    /// strip; its mass is already folded into <paramref name="contactIntensity"/> by the caller.
    /// </param>
    /// <param name="contactIntensity">
    /// Normalized [0, 1] contact severity. Per the M3 contract the lead's runtime computes it from closing
    /// speed, effective mass ratio and carrier balance, and applies any <c>ProtectBall</c> or carrying-intent
    /// adjustment before calling, so this helper treats the value as final. Values at or below
    /// <see cref="ContactEvaluationThreshold"/> cannot fumble and consume no draw.
    /// </param>
    /// <param name="carrierDowned">
    /// True when a resolved tackle has downed the carrier on this contact. It raises the strip risk slightly
    /// and selects <see cref="FumbleReason.TackleStrip"/>; otherwise a committed strip is
    /// <see cref="FumbleReason.CollisionStrip"/>.
    /// </param>
    /// <param name="random">The versioned outcomes stream. Advanced by exactly one draw above the threshold.</param>
    /// <returns>
    /// A committed fumble with a bounded hand-height release and tumbling velocity, or
    /// <see cref="FumbleDecision.None"/>. The helper never mutates the ball, players or world state.
    /// </returns>
    /// <remarks>
    /// The release position sits 25 cm toward the contact at the carrier's hand height (58% of height). The
    /// release velocity is the carrier's planar velocity plus a contact impulse directed away from the
    /// defender, with an upward lift, capped at <see cref="MaximumFumbleReleaseSpeedMetersPerSecond"/>. The
    /// tumble axis is horizontal and perpendicular to the release direction, capped at
    /// <see cref="MaximumTumbleAngularSpeedRadiansPerSecond"/>.
    /// The ball side is the carrier's right, matching the M2 possession hand socket. The play is not whistled
    /// here; incomplete-versus-fumble legality remains an M6 officiating concern.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// A body is non-finite, out of its supported range or uses an undefined status; the two bodies identify
    /// the same player; or <paramref name="contactIntensity"/> is non-finite or outside [0, 1].
    /// </exception>
    internal static FumbleDecision EvaluateContact(
        in ContactBody carrier,
        in ContactBody contact,
        float contactIntensity,
        bool carrierDowned,
        ref SplitMix64 random)
    {
        ValidateBody(carrier, nameof(carrier));
        ValidateBody(contact, nameof(contact));
        if (carrier.Slot == contact.Slot || carrier.Player == contact.Player)
        {
            throw new ArgumentException(
                "A carrier and contactor must occupy distinct roster slots and players.", nameof(contact));
        }

        ValidateIntensity(contactIntensity, nameof(contactIntensity));
        PredicateMargins.Observe(MarginSite.FumbleContactIntensity, carrier.Player.Value,
            contactIntensity, ContactEvaluationThreshold);
        if (contactIntensity <= ContactEvaluationThreshold)
        {
            return FumbleDecision.None;
        }

        Vector2 towardContact = TowardContact(carrier, contact);
        Vector2 facing = Facing(carrier);
        var right = new Vector2(facing.Y, -facing.X);
        float forwardDot = Vector2.Dot(towardContact, facing);
        float ballSideDot = Vector2.Dot(towardContact, right);
        float blindside = MathF.Max(0, -forwardDot);
        float ballSide = MathF.Max(0, ballSideDot);
        float frontBrace = MathF.Max(0, forwardDot);
        float exposure = Math.Clamp(
            0.70f + 0.35f * blindside + 0.30f * ballSide - 0.18f * frontBrace, 0.52f, 1.35f);

        float pressure = (contactIntensity - ContactEvaluationThreshold)
            / (1f - ContactEvaluationThreshold);
        float pressureCurve = pressure * MathF.Sqrt(pressure);
        float securityLoss = (1f - carrier.Attributes.BallSecurity)
            * MathF.Sqrt(1f - carrier.Attributes.BallSecurity);
        float balanceFactor = 1f + 0.9f * (1f - carrier.Balance);
        float techniqueFactor = 0.55f
            + 0.45f * contact.Attributes.TackleTechnique
            + 0.35f * contact.Attributes.ShedTechnique;
        float downedFactor = carrierDowned ? 1.30f : 1f;
        float chance = Math.Clamp(
            BaseContactStripChance * pressureCurve * exposure * securityLoss * balanceFactor
            * techniqueFactor * downedFactor,
            0f,
            MaximumContactChance);

        // Exactly one draw above the threshold, including the pathological chance-zero and chance-capped
        // cases, so outcome-stream alignment never depends on the attributes.
        double roll = random.NextUnitInterval(DrawSite.ContactStrip, carrier.Player.Value);
        PredicateMargins.ObserveScaled(MarginSite.FumbleStripRoll, carrier.Player.Value, roll, chance, 1.0);
        if (roll >= chance)
        {
            return FumbleDecision.None;
        }

        Vector2 away = -towardContact;
        Vector2 carrierPlanar = new(carrier.VelocityMetersPerSecond.X, carrier.VelocityMetersPerSecond.Y);
        float outwardSpeed = MathF.Max(0, Vector2.Dot(carrierPlanar, away))
            + ContactImpulseBaseMetersPerSecond
            + ContactImpulsePerIntensityMetersPerSecond * contactIntensity;
        Vector2 lateral = carrierPlanar - away * Vector2.Dot(carrierPlanar, away);
        Vector2 planar = away * outwardSpeed + lateral;
        float outward = Vector2.Dot(planar, away);
        if (outward < MinimumOutwardReleaseSpeedMetersPerSecond)
        {
            planar += away * (MinimumOutwardReleaseSpeedMetersPerSecond - outward);
        }

        float planarSpeed = planar.Length();
        if (planarSpeed > MaximumFumbleReleaseSpeedMetersPerSecond)
        {
            planar *= MaximumFumbleReleaseSpeedMetersPerSecond / planarSpeed;
        }

        var velocity = new Vector3(
            planar.X,
            planar.Y,
            ReleaseLiftBaseMetersPerSecond + ReleaseLiftPerIntensityMetersPerSecond * contactIntensity);
        float speed = velocity.Length();
        if (speed > MaximumFumbleReleaseSpeedMetersPerSecond)
        {
            velocity *= MaximumFumbleReleaseSpeedMetersPerSecond / speed;
        }

        float spin = MathF.Min(
            TumbleBaseRadiansPerSecond + TumblePerIntensityRadiansPerSecond * contactIntensity,
            MaximumTumbleAngularSpeedRadiansPerSecond);
        var angularVelocity = new Vector3(-away.Y, away.X, 0) * spin;
        Vector3 releasePosition = carrier.PositionMeters
            + new Vector3(towardContact.X, towardContact.Y, 0) * ContactSideOffsetMeters;
        releasePosition.Z = carrier.HeightMeters * HandHeightRatio;

        FumbleReason reason = carrierDowned ? FumbleReason.TackleStrip : FumbleReason.CollisionStrip;
        return new FumbleDecision(true, reason, releasePosition, velocity, angularVelocity);
    }

    /// <summary>
    /// Evaluates a quarterback hit during throw preparation for a strip. The hit threshold is higher than a
    /// normal carrier contact because the quarterback braces the football with both hands while preparing;
    /// <see cref="ContactAttributes.ContactStability"/> further reduces the chance.
    /// </summary>
    /// <param name="quarterback">
    /// The preparing passer before contact adjustment. Ball security, balance and contact stability are used;
    /// the caller applies any protection-intent adjustment to <paramref name="contactIntensity"/> beforehand.
    /// </param>
    /// <param name="contactIntensity">
    /// Normalized [0, 1] hit severity from the lead's runtime. Values at or below
    /// <see cref="ThrowHitEvaluationThreshold"/> consume no draw and cannot strip the football.
    /// </param>
    /// <param name="random">The versioned outcomes stream. Advanced by exactly one draw above the threshold.</param>
    /// <returns>
    /// A committed <see cref="FumbleReason.HitWhilePreparing"/> strip with a bounded hand-height release, or
    /// <see cref="FumbleDecision.None"/>. The caller cancels the scheduled throw when this commits.
    /// </returns>
    /// <remarks>
    /// <para>
    /// The frozen signature carries no contactor, so the hit direction is a documented deterministic
    /// approximation: a quarterback with meaningful planar locomotion is driven along that momentum, while a
    /// stationary passer is treated as absorbing a pocket hit from the front and the football is driven
    /// backward relative to his facing. A contactor-aware direction requires a shared-contract change; the
    /// M3-10 integration is expected to use this helper for hits that compress or drive the passer.
    /// </para>
    /// <para>
    /// The release starts at the throwing-hand socket (20 cm forward, 16 cm to the right, 58% of height), is
    /// directed along the approximated hit direction with a small upward lift, and is capped at
    /// <see cref="MaximumFumbleReleaseSpeedMetersPerSecond"/>. The tumble is capped at
    /// <see cref="MaximumTumbleAngularSpeedRadiansPerSecond"/>.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// The quarterback body is non-finite, out of its supported range or uses an undefined status; or
    /// <paramref name="contactIntensity"/> is non-finite or outside [0, 1].
    /// </exception>
    internal static FumbleDecision EvaluateThrowHit(
        in ContactBody quarterback,
        float contactIntensity,
        ref SplitMix64 random)
    {
        ValidateBody(quarterback, nameof(quarterback));
        ValidateIntensity(contactIntensity, nameof(contactIntensity));
        PredicateMargins.Observe(MarginSite.FumbleThrowHitIntensity, quarterback.Player.Value,
            contactIntensity, ThrowHitEvaluationThreshold);
        if (contactIntensity <= ThrowHitEvaluationThreshold)
        {
            return FumbleDecision.None;
        }

        float pressure = (contactIntensity - ThrowHitEvaluationThreshold)
            / (1f - ThrowHitEvaluationThreshold);
        float pressureCurve = pressure * MathF.Sqrt(pressure);
        float securityLoss = (1f - quarterback.Attributes.BallSecurity)
            * MathF.Sqrt(1f - quarterback.Attributes.BallSecurity);
        float balanceFactor = 1f + 0.9f * (1f - quarterback.Balance);
        float stabilityFactor = 1.15f - 0.30f * quarterback.Attributes.ContactStability;
        float chance = Math.Clamp(
            BaseThrowHitChance * pressureCurve * securityLoss * balanceFactor * stabilityFactor,
            0f,
            MaximumContactChance);

        double roll = random.NextUnitInterval(DrawSite.ThrowHitStrip, quarterback.Player.Value);
        PredicateMargins.ObserveScaled(MarginSite.FumbleStripRoll, quarterback.Player.Value, roll, chance, 1.0);
        if (roll >= chance)
        {
            return FumbleDecision.None;
        }

        Vector2 facing = Facing(quarterback);
        Vector2 planarVelocity = new(
            quarterback.VelocityMetersPerSecond.X, quarterback.VelocityMetersPerSecond.Y);
        Vector2 hitDirection = planarVelocity.Length() > DirectionEpsilon
            ? Vector2.Normalize(planarVelocity)
            : -facing;
        float impulse = ThrowImpulseBaseMetersPerSecond
            + ThrowImpulsePerIntensityMetersPerSecond * contactIntensity;
        var velocity = new Vector3(
            hitDirection.X * impulse,
            hitDirection.Y * impulse,
            ReleaseLiftBaseMetersPerSecond + ReleaseLiftPerIntensityMetersPerSecond * contactIntensity);
        float speed = velocity.Length();
        if (speed > MaximumFumbleReleaseSpeedMetersPerSecond)
        {
            velocity *= MaximumFumbleReleaseSpeedMetersPerSecond / speed;
        }

        float spin = MathF.Min(
            TumbleBaseRadiansPerSecond + TumblePerIntensityRadiansPerSecond * contactIntensity,
            MaximumTumbleAngularSpeedRadiansPerSecond);
        var angularVelocity = new Vector3(-hitDirection.Y, hitDirection.X, 0) * spin;
        var right = new Vector2(facing.Y, -facing.X);
        Vector3 releasePosition = quarterback.PositionMeters
            + new Vector3(facing.X * HandForwardMeters + right.X * HandRightMeters,
                facing.Y * HandForwardMeters + right.Y * HandRightMeters, 0);
        releasePosition.Z = quarterback.HeightMeters * HandHeightRatio;

        return new FumbleDecision(
            true, FumbleReason.HitWhilePreparing, releasePosition, velocity, angularVelocity);
    }

    /// <summary>
    /// Resolves the tick's loose-ball recovery attempts in deterministic order.
    /// </summary>
    /// <param name="candidates">
    /// Sweep candidates in any caller order. <see cref="RecoveryCandidate.Fraction"/> is the tick fraction at
    /// first reach, <see cref="RecoveryCandidate.ReachMeters"/> is the planar distance from the candidate to
    /// the loose football at that reach (the distance the candidate must make, not the candidate's reach
    /// capability), <see cref="RecoveryCandidate.Balance"/> is the current balance and
    /// <see cref="RecoveryCandidate.Status"/> is the current contact status. The helper sorts by ascending
    /// fraction then ascending player ID and never trusts the caller's order.
    /// </param>
    /// <param name="skills">
    /// Committed attributes parallel to <paramref name="candidates"/>. <see cref="ContactAttributes.Anticipation"/>
    /// extends the effective reach and improves timing; <see cref="ContactAttributes.TackleReachMeters"/> sets
    /// the reach envelope; <see cref="ContactAttributes.ContactStability"/> is used as the recovery-specific
    /// body control needed to gather a bouncing football. The arrays must have equal length.
    /// </param>
    /// <param name="dt">Fixed tick duration in seconds. Must be finite, positive and at most
    /// <see cref="MaximumRecoveryStepSeconds"/>.</param>
    /// <param name="random">
    /// The versioned outcomes stream. Advanced by exactly one draw per candidate that survives sorting and the
    /// downed/balance/reach eligibility filters, in evaluation order. No draw is consumed for a filtered
    /// candidate; the search stops at the first success, so later candidates are not evaluated or drawn.
    /// </param>
    /// <returns>
    /// The single exclusive winner, or <see cref="RecoveryResolution.None"/> when no eligible candidate
    /// gathers the football. A failed resolution leaves the loose ball untouched for the runtime's continuing
    /// physics. A player appears at most once in <paramref name="candidates"/>; duplicate identities are
    /// rejected as invalid input, so duplicate possession cannot arise here.
    /// </returns>
    /// <remarks>
    /// Eligibility requires a defined non-<see cref="ContactStatus.Downed"/> status, balance at least
    /// <see cref="MinimumRecoveryBalance"/>, and a reach distance within
    /// <c>TackleReachMeters * (0.85 + 0.15 * Anticipation)</c>. Anticipation also shortens the reaction window
    /// used by the timing factor. The execution chance additionally factors reach quality, the remaining tick
    /// time after first reach, recovery-specific <see cref="ContactAttributes.ContactStability"/> and balance.
    /// The first successful candidate wins exclusively; no team priority exists.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// <paramref name="dt"/> is non-finite or outside its supported range; the candidate/skill arrays differ
    /// in length; a candidate is non-finite, out of range, uses an undefined status, or duplicates a player;
    /// or a skill record fails its committed validation.
    /// </exception>
    internal static RecoveryResolution Recovery(
        ReadOnlySpan<RecoveryCandidate> candidates,
        ReadOnlySpan<ContactAttributes> skills,
        float dt,
        ref SplitMix64 random)
    {
        ValidateRecoveryStep(dt);
        if (candidates.Length != skills.Length)
        {
            throw new ArgumentException(
                "Recovery candidates and skills must have the same length.", nameof(skills));
        }

        if (candidates.IsEmpty)
        {
            return RecoveryResolution.None;
        }

        ValidateRecoveryCandidates(candidates, skills);

        var entries = new RecoveryEntry[candidates.Length];
        for (int index = 0; index < entries.Length; index++)
        {
            entries[index] = new RecoveryEntry(candidates[index], skills[index]);
        }

        Array.Sort(entries, static (left, right) => CompareCandidates(left.Candidate, right.Candidate));

        foreach (RecoveryEntry entry in entries)
        {
            RecoveryCandidate candidate = entry.Candidate;
            ContactAttributes skill = entry.Skill;
            if (candidate.Status == ContactStatus.Downed
                || candidate.Balance < MinimumRecoveryBalance)
            {
                continue;
            }

            float effectiveReach = EffectiveReach(skill);
            PredicateMargins.Observe(MarginSite.FumbleRecoveryReach, candidate.Player.Value,
                candidate.ReachMeters, effectiveReach + PositionToleranceMeters);
            if (candidate.ReachMeters > effectiveReach + PositionToleranceMeters)
            {
                continue;
            }

            float distanceRatio = effectiveReach <= PositionToleranceMeters
                ? 1f
                : Math.Clamp(candidate.ReachMeters / effectiveReach, 0f, 1f);
            float reachQuality = 1f - 0.6f * distanceRatio;
            float remainingSeconds = MathF.Max(0f, (1f - candidate.Fraction) * dt);
            float reactionSeconds = RecoveryReactionReferenceSeconds
                * (1.25f - 0.5f * skill.Anticipation);
            float timingQuality = Math.Clamp(
                RecoveryTimingFloor + RecoveryTimingSpan * (remainingSeconds / reactionSeconds),
                RecoveryTimingFloor,
                1f);
            float stabilityQuality = 0.70f + 0.6f * skill.ContactStability;
            float balanceQuality = 0.60f + 0.4f * candidate.Balance;
            float chance = Math.Clamp(
                BaseRecoveryChance * reachQuality * timingQuality
                * stabilityQuality * balanceQuality,
                MinimumRecoveryChance,
                MaximumRecoveryChance);

            double roll = random.NextUnitInterval(DrawSite.FumbleRecovery, candidate.Player.Value);
            PredicateMargins.ObserveScaled(MarginSite.FumbleRecoveryRoll, candidate.Player.Value, roll, chance, 1.0);
            if (roll < chance)
            {
                return new RecoveryResolution(true, candidate.Slot, candidate.Player);
            }
        }

        return RecoveryResolution.None;
    }

    private static float EffectiveReach(in ContactAttributes skill) =>
        skill.TackleReachMeters
        * (MinimumRecoveryAnticipation + RecoveryAnticipationSpan * skill.Anticipation);

    private static int CompareCandidates(in RecoveryCandidate left, in RecoveryCandidate right)
    {
        int fractionOrder = left.Fraction.CompareTo(right.Fraction);
        return fractionOrder != 0 ? fractionOrder : left.Player.Value.CompareTo(right.Player.Value);
    }

    private static Vector2 TowardContact(in ContactBody carrier, in ContactBody contact)
    {
        var delta = new Vector2(
            contact.PositionMeters.X - carrier.PositionMeters.X,
            contact.PositionMeters.Y - carrier.PositionMeters.Y);
        float length = delta.Length();
        if (length > DirectionEpsilon)
        {
            return delta / length;
        }

        // Coincident bodies: the defender's relative motion is the only remaining direction cue. Reversing
        // the carrier-relative velocity points back toward the side the contact arrived from.
        var relative = new Vector2(
            carrier.VelocityMetersPerSecond.X - contact.VelocityMetersPerSecond.X,
            carrier.VelocityMetersPerSecond.Y - contact.VelocityMetersPerSecond.Y);
        float relativeLength = relative.Length();
        return relativeLength > DirectionEpsilon ? relative / relativeLength : Facing(carrier);
    }

    private static Vector2 Facing(in ContactBody body)
    {
        double heading = FieldCoordinates.NormalizeHeadingRadians(body.HeadingRadians);
        return new Vector2((float)SimMath.Cos(heading), (float)SimMath.Sin(heading));
    }

    private static void ValidateIntensity(float intensity, string parameterName)
    {
        if (!float.IsFinite(intensity) || intensity is < 0 or > 1)
        {
            throw new ArgumentOutOfRangeException(parameterName, "Contact intensity must be finite and in [0, 1].");
        }
    }

    private static void ValidateRecoveryStep(float dt)
    {
        if (!float.IsFinite(dt) || dt <= 0 || dt > MaximumRecoveryStepSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(dt));
        }
    }

    private static void ValidateBody(in ContactBody body, string parameterName)
    {
        if (body.Slot < 0 || body.Player.Value <= 0
            || !IsFinite(body.PositionMeters) || !IsFinite(body.VelocityMetersPerSecond)
            || !double.IsFinite(body.HeadingRadians) || body.HeadingRadians is < -1e6 or > 1e6
            || !IsFinite(body.MassKilograms) || body.MassKilograms is <= 0 or > 500
            || !IsFinite(body.CollisionRadiusMeters) || body.CollisionRadiusMeters is < 0.2f or > 0.6f
            || !IsFinite(body.GroundTraction) || body.GroundTraction is <= 0 or > 10f
            || !IsFinite(body.HeightMeters) || body.HeightMeters is < 1 or > 2.5f
            || !IsFinite(body.Balance) || body.Balance is < 0 or > 1
            || !Enum.IsDefined(body.Status)
            || body.Attributes is null
            || !Bounded(body.PositionMeters, MaximumBodyPositionMagnitudeMeters)
            || !Bounded(body.VelocityMetersPerSecond, MaximumBodySpeedMetersPerSecond))
        {
            throw new ArgumentException(
                "A contact body needs a valid identity, finite bounded pose, physical properties, "
                + "defined status and balance in [0, 1].",
                parameterName);
        }

        body.Attributes.Validate();
    }

    private static void ValidateRecoveryCandidates(
        ReadOnlySpan<RecoveryCandidate> candidates, ReadOnlySpan<ContactAttributes> skills)
    {
        for (int index = 0; index < candidates.Length; index++)
        {
            RecoveryCandidate candidate = candidates[index];
            if (candidate.Slot < 0 || candidate.Player.Value <= 0
                || !float.IsFinite(candidate.Fraction) || candidate.Fraction is < 0 or > 1
                || !float.IsFinite(candidate.ReachMeters) || candidate.ReachMeters < 0
                || candidate.ReachMeters > MaximumBodyPositionMagnitudeMeters
                || !float.IsFinite(candidate.Balance) || candidate.Balance is < 0 or > 1
                || !Enum.IsDefined(candidate.Status))
            {
                throw new ArgumentException(
                    "A recovery candidate needs a valid identity, fraction in [0, 1], finite non-negative "
                    + "reach, defined status and balance in [0, 1].",
                    nameof(candidates));
            }

            for (int previous = 0; previous < index; previous++)
            {
                if (candidates[previous].Player == candidate.Player
                    || candidates[previous].Slot == candidate.Slot)
                {
                    throw new ArgumentException(
                        "Recovery candidates must identify distinct players and roster slots.",
                        nameof(candidates));
                }
            }

            if (skills[index] is null)
            {
                throw new ArgumentException("Every recovery candidate needs committed skills.", nameof(skills));
            }

            skills[index].Validate();
        }
    }

    private static bool IsFinite(float value) => float.IsFinite(value);

    private static bool IsFinite(Vector3 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);

    private static bool Bounded(Vector3 value, float maximumMagnitude) =>
        MathF.Abs(value.X) <= maximumMagnitude
        && MathF.Abs(value.Y) <= maximumMagnitude
        && MathF.Abs(value.Z) <= maximumMagnitude;

    private readonly record struct RecoveryEntry(RecoveryCandidate Candidate, ContactAttributes Skill);
}

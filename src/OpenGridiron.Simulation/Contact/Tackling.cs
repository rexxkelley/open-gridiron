// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Simulation.Contact;

/// <summary>
/// Bounded, physically influenced tackling and ball-carrier interaction. Eligibility is a pure geometry and
/// state read: it never moves a body and never consumes a random draw. One attempt or sustained tick consumes
/// exactly one draw from the outcomes stream after all no-op paths have returned.
/// </summary>
/// <remarks>
/// The model deliberately keeps the football facts legible. Approach angle is measured from the carrier's
/// facing to the bearing of the tackler, so 0 radians is a head-on contact and pi radians is a contact from
/// directly behind. Closing speed is the manifold's normal approach speed. Execution uses technique, grip,
/// balance, orientation, timing and contact overlap; the resulting contact is then classified by momentum,
/// mass, strength, balance, stability and retention rather than by a second rating roll. A single seeded draw
/// decides only whether the technique lands, mirroring the M2 <c>Catching.Resolve</c> convention.
/// </remarks>
internal static class Tackling
{
    /// <summary>Hard upper bound on carrier displacement produced by one tackle transition, in meters.</summary>
    internal const float MaximumCarrierDisplacementMeters = 0.25f;

    /// <summary>Hard upper bound on tackler displacement produced by one tackle transition, in meters.</summary>
    internal const float MaximumTacklerDisplacementMeters = 0.18f;

    /// <summary>Hard upper bound on the per-tick dragging speed bleed applied by the runtime, in m/s.</summary>
    internal const float MaximumCarrierSpeedBleedMetersPerSecond = 0.12f;

    /// <summary>Carrier balance at or below which a sustained wrap can finish the tackle.</summary>
    internal const float DownCarrierBalanceThreshold = 0.35f;

    /// <summary>Carrier speed at or below which a sustained wrap can finish the tackle, in m/s.</summary>
    internal const float DownCarrierSpeedMetersPerSecond = 2.5f;

    /// <summary>Contacts beyond this carrier-relative angle are a chase, not a tackle opportunity (150 degrees).</summary>
    internal const float MaximumApproachAngleRadians = 2.6179939f;

    /// <summary>A tackler facing more than 105 degrees away from the carrier is not eligible.</summary>
    internal const float MinimumTacklerFacingCosine = -0.25881905f;

    /// <summary>A tackler below this balance is stumbled and cannot begin a tackle.</summary>
    internal const float MinimumTacklerBalance = 0.35f;

    /// <summary>A carrier separating faster than this outside reach has outrun the tackle, in m/s.</summary>
    internal const float MaximumSeparationSpeedMetersPerSecond = 0.5f;

    private const float MaximumPositionMagnitudeMeters = 10_000f;
    private const float MaximumSpeedMagnitudeMetersPerSecond = 1_000f;
    private const float MinimumPlanarLength = 0.00001f;
    private const float MaximumStepSeconds = 0.25f;
    private const float MaximumContactSpeedMetersPerSecond = 30f;
    private const float MaximumControlledClosingSpeedMetersPerSecond = 12f;
    private const float BrokenDominanceThreshold = 0.32f;

    // In the open field a pursuer who gets his hands on a runner usually holds on and drags him: even a low-speed
    // grab from the side or behind establishes a wrap unless the runner clearly overpowers it. Higher floors let
    // almost every chase-down tackle bounce off, which turned short gains into long touchdowns.
    private const float OpenFieldBrokenDominance = 0.18f;
    private const float OpenFieldMomentumBrokenDominance = 0.26f;
    private const float OpenFieldChaseDownDominance = 0.08f;

    // The open-field wrap break is drawn every tick while the carrier is still too fast to go down, so the
    // per-tick rate stays small enough that a typical half-second drag usually ends on the ground.
    private const float OpenFieldBreakSlope = 0.11f;
    private const float OpenFieldBreakCap = 0.18f;
    private const float MomentumBrokenDominanceThreshold = 0.46f;
    private const float CompletedDownScoreThreshold = 0.92f;
    private const float HighSpeedCarrierSpeedMetersPerSecond = 6f;
    private const float HighSpeedCarrierBalance = 0.65f;
    private const float HighSpeedCompletionDominance = 1.12f;
    private const float DraggingCarrierSpeedMetersPerSecond = 3.5f;
    private const float PointBlankClosingSpeedMetersPerSecond = 2.5f;
    private const float PointBlankReachFraction = 0.75f;
    private const float PointBlankMinimumBalance = 0.6f;
    private const float ReducedMassReferenceKilogramMetersPerSecond = 220f;
    private const float AggressiveStyleThreshold = 0.5f;
    private const float ConservativeStyleThreshold = -0.5f;
    private const float MaximumGripTension = 1f;

    private enum TackleTechnique { Standard, Wrap, Power, Dive }

    /// <summary>
    /// Reads whether one defender has a tackle opportunity this tick. The check is purely observational:
    /// it applies no displacement, changes no status and consumes no random draw. A valid opportunity needs
    /// an explicit <see cref="ContactActionKind.Tackle"/> intent, a live and balanced tackler facing the
    /// carrier, proximity within reach plus both collision radii (or a detected manifold, or closure within
    /// this tick), and an approach angle no worse than a rear-quarter chase. A carrier already separated
    /// beyond reach and still pulling away is <see cref="TackleReason.Outrun"/>; a carrier merely beyond
    /// reach is <see cref="TackleReason.OutsideReach"/>.
    /// </summary>
    internal static TackleEligibility Check(
        in ContactBody tackler,
        in ContactBody carrier,
        ContactIntent intent,
        bool manifoldThisTick,
        float dt,
        bool allowChaseTackle = false)
    {
        ValidateBody(in tackler, nameof(tackler));
        ValidateBody(in carrier, nameof(carrier));
        ValidateDistinct(in tackler, in carrier);
        ValidateIntent(intent);
        ValidateStepSeconds(dt);

        Vector2 fromTackler = Planar(carrier.PositionMeters - tackler.PositionMeters);
        float separation = fromTackler.Length();
        Vector2 carrierForward = Facing(carrier.HeadingRadians);
        // Coincident bodies have no bearing; treat the contact as head-on rather than inventing an angle.
        Vector2 toCarrier = separation > MinimumPlanarLength ? fromTackler / separation : -carrierForward;
        Vector2 carrierVelocity = Planar(carrier.VelocityMetersPerSecond);
        Vector2 tacklerVelocity = Planar(tackler.VelocityMetersPerSecond);
        Vector2 fromCarrier = -toCarrier;
        // Positive closure along the carrier-to-tackler bearing: the pair is approaching.
        float closingSpeed = separation > MinimumPlanarLength
            ? Vector2.Dot(carrierVelocity - tacklerVelocity, fromCarrier)
            : 0f;
        float frontality = Vector2.Dot(carrierForward, fromCarrier);
        float approachAngle = SimMath.Acos(Math.Clamp(frontality, -1f, 1f));

        if (intent.Kind != ContactActionKind.Tackle)
        {
            return new TackleEligibility(false, TackleReason.None, MathF.Max(0f, closingSpeed), approachAngle);
        }

        if (carrier.Status == ContactStatus.Downed)
        {
            return new TackleEligibility(false, TackleReason.CarrierDowned, MathF.Max(0f, closingSpeed),
                approachAngle);
        }

        if (tackler.Status is ContactStatus.Downed or ContactStatus.Stumbled ||
            tackler.Balance < MinimumTacklerBalance)
        {
            return new TackleEligibility(false, TackleReason.DefenderImbalance, MathF.Max(0f, closingSpeed),
                approachAngle);
        }

        float reach = TackleReach(in tackler, in carrier);
        float closingThisTick = MathF.Max(0f, closingSpeed) * dt;
        float tackleRange = reach + closingThisTick;
        if (!manifoldThisTick)
        {
            PredicateMargins.Observe(MarginSite.TackleReach, tackler.Player.Value, separation, tackleRange);
        }
        if (!manifoldThisTick && separation > tackleRange)
        {
            float openingSpeed = -closingSpeed;
            TackleReason reason = openingSpeed > MaximumSeparationSpeedMetersPerSecond
                ? TackleReason.Outrun
                : TackleReason.OutsideReach;
            return new TackleEligibility(false, reason, MathF.Max(0f, closingSpeed), approachAngle);
        }

        if (!allowChaseTackle)
        {
            PredicateMargins.Observe(MarginSite.TackleApproachAngle, tackler.Player.Value,
                approachAngle, MaximumApproachAngleRadians);
            if (approachAngle > MaximumApproachAngleRadians)
            {
                return new TackleEligibility(false, TackleReason.PoorAngle, MathF.Max(0f, closingSpeed),
                    approachAngle);
            }
        }

        float facing = Vector2.Dot(Facing(tackler.HeadingRadians), toCarrier);
        PredicateMargins.Observe(MarginSite.TackleFacingCosine, tackler.Player.Value,
            facing, MinimumTacklerFacingCosine);
        if (facing < MinimumTacklerFacingCosine)
        {
            return new TackleEligibility(false, TackleReason.PoorAngle, MathF.Max(0f, closingSpeed),
                approachAngle);
        }

        return new TackleEligibility(true, TackleReason.None, MathF.Max(0f, closingSpeed), approachAngle);
    }

    /// <summary>
    /// Resolves one expressed tackle attempt against the manifold supplied by the collision stage. Exactly one
    /// outcome is returned and exactly one seeded draw is consumed from <paramref name="random"/> unless the
    /// call is a no-op (no tackle intent, a downed carrier or tackler, a stumbled tackler, or a wrap this
    /// tackler already owns). Displacements are momentum directed and bounded by
    /// <see cref="MaximumCarrierDisplacementMeters"/> and <see cref="MaximumTacklerDisplacementMeters"/>; both
    /// are also limited by the body's own speed times <paramref name="dt"/>, so a stationary tackler is never
    /// sucked toward the carrier. Intent aggressiveness selects the conservative wrap, standard or aggressive
    /// style: conservative raises grip and lowers force, aggressive raises force and tackler balance risk.
    /// </summary>
    internal static TackleResult Attempt(
        in ContactBody tackler,
        in ContactBody carrier,
        ContactIntent intent,
        in ContactManifold manifold,
        in WrapState wrap,
        float dt,
        ref SplitMix64 random,
        bool openFieldMode = false,
        bool dive = false)
    {
        ValidateBody(in tackler, nameof(tackler));
        ValidateBody(in carrier, nameof(carrier));
        ValidateDistinct(in tackler, in carrier);
        ValidateIntent(intent);
        ValidateStepSeconds(dt);
        ValidateManifold(in manifold, in tackler, in carrier);
        ValidateAttemptWrap(in wrap, in tackler, in carrier);

        if (intent.Kind != ContactActionKind.Tackle)
        {
            return TackleResult.NoOp(tackler.Status, carrier.Status);
        }

        if (carrier.Status == ContactStatus.Downed)
        {
            return new TackleResult(TackleOutcome.None, TackleReason.CarrierDowned, tackler.Status,
                carrier.Status, 0f, 0f, Vector3.Zero, Vector3.Zero, false);
        }

        if (tackler.Status is ContactStatus.Downed or ContactStatus.Stumbled ||
            tackler.Balance < MinimumTacklerBalance)
        {
            return new TackleResult(TackleOutcome.None, TackleReason.DefenderImbalance, tackler.Status,
                carrier.Status, 0f, 0f, Vector3.Zero, Vector3.Zero, false);
        }

        bool establishedWrap = wrap.GripTension > 0f;
        bool ownWrap = establishedWrap && wrap.Matches(tackler.Slot, carrier.Slot);
        if (ownWrap)
        {
            return new TackleResult(TackleOutcome.None, TackleReason.WrapHeld, tackler.Status, carrier.Status,
                0f, 0f, Vector3.Zero, Vector3.Zero, true);
        }

        bool assisted = establishedWrap && wrap.CarrierSlot == carrier.Slot && wrap.TacklerSlot != tackler.Slot;
        ContactFacts facts = ManifoldFacts(in tackler, in carrier, in manifold);
        TackleTechnique style = dive ? TackleTechnique.Dive : StyleFor(intent.Aggressiveness);
        double roll = random.NextUnitInterval(DrawSite.TackleAttempt, tackler.Player.Value);

        if (assisted && !dive)
        {
            return ResolveAssist(in tackler, in carrier, in wrap, facts, style, dt);
        }

        float chance = ExecutionChance(in tackler, facts, style, openFieldMode);
        PredicateMargins.ObserveScaled(MarginSite.TackleAttemptRoll, tackler.Player.Value, roll, chance, 1.0);
        if (roll >= chance)
        {
            return ResolveFailedAttempt(in tackler, in carrier, facts, style, dt);
        }

        return assisted
            ? ResolveAssist(in tackler, in carrier, in wrap, facts, style, dt)
            : ResolveSuccessfulAttempt(in tackler, in carrier, facts, style, dt, openFieldMode);
    }

    /// <summary>
    /// Advances one established wrap by a tick. Exactly one seeded draw is consumed unless the call is a
    /// no-op (carrier already downed, tackler downed, or no grip left). The carrier's strength, momentum
    /// retention, balance and stability work against the tackler's strength, technique, balance, grip and
    /// mass. A carrier still carrying speed and winning the leverage breaks the wrap; otherwise the pair is
    /// dragged along the carrier's momentum while the carrier's balance drops. When balance is at or below
    /// <see cref="DownCarrierBalanceThreshold"/> and speed at or below
    /// <see cref="DownCarrierSpeedMetersPerSecond"/>, the tackle completes. A sprinting, balanced carrier is
    /// therefore dragged rather than downed. All displacement is bounded and directed by the committed
    /// momentum; apply <see cref="DraggingCarrierSpeedBleedMetersPerSecond"/> for the matching speed bleed.
    /// </summary>
    internal static TackleResult Sustain(
        in ContactBody tackler,
        in ContactBody carrier,
        in WrapState wrap,
        float dt,
        ref SplitMix64 random,
        bool openFieldMode = false)
    {
        ValidateBody(in tackler, nameof(tackler));
        ValidateBody(in carrier, nameof(carrier));
        ValidateDistinct(in tackler, in carrier);
        ValidateStepSeconds(dt);
        ValidateEstablishedWrap(in wrap, in tackler, in carrier);

        if (carrier.Status == ContactStatus.Downed)
        {
            return new TackleResult(TackleOutcome.None, TackleReason.CarrierDowned, tackler.Status,
                carrier.Status, 0f, 0f, Vector3.Zero, Vector3.Zero, false);
        }

        if (tackler.Status == ContactStatus.Downed)
        {
            return new TackleResult(TackleOutcome.None, TackleReason.DefenderImbalance, tackler.Status,
                carrier.Status, 0f, 0f, Vector3.Zero, Vector3.Zero, false);
        }

        if (wrap.GripTension <= 0f)
        {
            return new TackleResult(TackleOutcome.None, TackleReason.WeakGrip, tackler.Status, carrier.Status,
                0f, 0f, Vector3.Zero, Vector3.Zero, false);
        }

        double roll = random.NextUnitInterval(DrawSite.SustainWrap, tackler.Player.Value);
        float carrierSpeed = PlanarSpeed(carrier.VelocityMetersPerSecond);
        float effectiveGrip = MathF.Max(
            0f, wrap.GripTension - GripDecayPerSecond(in carrier, carrierSpeed) * dt);
        float carrierBreak = CarrierLeverage(in carrier, carrierSpeed);
        float hold = TacklerHold(in tackler, in carrier, effectiveGrip);
        if (openFieldMode && carrierSpeed > 3f)
        {
            // A moving back can pull through a side or trailing grip. A square defender still
            // gets the full hold, and losing balance takes away the runner's leverage.
            Vector2 toTackler = Planar(tackler.PositionMeters - carrier.PositionMeters);
            float separation = toTackler.Length();
            if (separation > MinimumPlanarLength)
            {
                Vector2 travel = Planar(carrier.VelocityMetersPerSecond) / carrierSpeed;
                float angle = Vector2.Dot(travel, toTackler / separation);
                float flank = Math.Clamp((0.65f - angle) / 1.25f, 0f, 1f);
                float drive = Math.Clamp((carrierSpeed - 3f) / 4f, 0f, 1f) * carrier.Balance;
                hold *= 1f - 0.38f * flank * drive;
            }
        }

        float breakPressure = carrierBreak / MathF.Max(hold, 0.03f);
        float breakChance = openFieldMode
            ? Math.Clamp((breakPressure - 1.24f) * OpenFieldBreakSlope, 0f, OpenFieldBreakCap)
            : Math.Clamp((breakPressure - 1.06f) * 0.42f, 0f, 0.78f);
        PredicateMargins.ObserveScaled(MarginSite.TackleBreakRoll, tackler.Player.Value, roll, breakChance, 1.0);
        if (roll < breakChance)
        {
            float tacklerDelta = BoundedBalanceDelta(tackler.Balance,
                -(0.10f + 0.12f * Math.Clamp(breakPressure - 1f, 0f, 1f)));
            if (openFieldMode)
            {
                tacklerDelta = MathF.Min(tacklerDelta, 0.48f - tackler.Balance);
            }
            Vector3 carrierDisplacement = MomentumDisplacement(
                in carrier, 1f, MaximumCarrierDisplacementMeters, dt);
            Vector3 tacklerDisplacement = MomentumDisplacement(
                in tackler, 0.25f, MaximumTacklerDisplacementMeters, dt);
            return new TackleResult(TackleOutcome.BrokenByCarrier, TackleReason.CarrierStrength,
                ContactStatus.Stumbled, ContactStatus.Open, tacklerDelta, 0f, carrierDisplacement,
                tacklerDisplacement, false);
        }

        float dragDamage = openFieldMode
            ? Math.Clamp(
                0.055f + 0.055f * Math.Clamp(carrierSpeed / 9f, 0f, 1f) +
                0.015f * (1f - wrap.GripTension), 0f, 0.16f)
            : Math.Clamp(
                0.025f + 0.035f * Math.Clamp(carrierSpeed / 9f, 0f, 1f) +
                0.015f * (1f - wrap.GripTension), 0f, 0.12f);
        float nextCarrierBalance = Math.Clamp(carrier.Balance - dragDamage, 0f, 1f);
        float carrierDelta = nextCarrierBalance - carrier.Balance;
        float tacklerStrain = BoundedBalanceDelta(tackler.Balance, -0.01f);
        float downBalanceThreshold = openFieldMode ? 0.45f : DownCarrierBalanceThreshold;
        float downSpeedThreshold = openFieldMode ? 4.5f : DownCarrierSpeedMetersPerSecond;
        bool downed = nextCarrierBalance <= downBalanceThreshold &&
                      carrierSpeed <= downSpeedThreshold;

        if (downed)
        {
            return new TackleResult(TackleOutcome.Completed, TackleReason.None, ContactStatus.Wrapping,
                ContactStatus.Downed, tacklerStrain, carrierDelta,
                MomentumDisplacement(in carrier, 0.60f, MaximumCarrierDisplacementMeters, dt),
                MomentumDisplacement(in tackler, 0.50f, MaximumTacklerDisplacementMeters, dt), false);
        }

        Vector3 draggedCarrier = MomentumDisplacement(
            in carrier, 0.85f, MaximumCarrierDisplacementMeters, dt);
        Vector3 draggedTackler = MomentumDisplacement(
            in carrier, 0.40f, MaximumTacklerDisplacementMeters, dt);
        TackleReason reason = carrierSpeed >= DraggingCarrierSpeedMetersPerSecond
            ? TackleReason.CarrierStrength
            : TackleReason.None;
        return new TackleResult(TackleOutcome.DraggingCarrier, reason, ContactStatus.Wrapping,
            ContactStatus.Wrapped, tacklerStrain, carrierDelta, draggedCarrier, draggedTackler, true);
    }

    /// <summary>
    /// Deterministically seeds a new wrap's grip tension from the tackler's grip and technique, the contact
    /// speed and angle, and the tackler's balance. Use after an <see cref="Attempt"/> reports
    /// <see cref="TackleResult.WrapEstablished"/> and no wrap already exists. The shared result vocabulary has
    /// no tension field, so this helper is the runtime's supported way to build the matching
    /// <see cref="WrapState"/> without inventing a value.
    /// </summary>
    internal static WrapState EstablishWrap(
        in ContactBody tackler,
        in ContactBody carrier,
        in ContactManifold manifold,
        SimulationTick startedTick)
    {
        ValidateBody(in tackler, nameof(tackler));
        ValidateBody(in carrier, nameof(carrier));
        ValidateDistinct(in tackler, in carrier);
        ValidateManifold(in manifold, in tackler, in carrier);
        ContactFacts facts = ManifoldFacts(in tackler, in carrier, in manifold);
        return new WrapState(tackler.Slot, carrier.Slot, startedTick, SeedGripTension(in tackler, facts));
    }

    /// <summary>
    /// Recommended committed speed reduction for a dragging carrier, in m/s for one tick. The shared
    /// <see cref="TackleResult"/> has no velocity channel, so the runtime applies this along the carrier's
    /// travel when it commits <see cref="TackleOutcome.DraggingCarrier"/>. Grip raises the bleed and carrier
    /// strength reduces it; the result is bounded by <see cref="MaximumCarrierSpeedBleedMetersPerSecond"/>.
    /// </summary>
    internal static float DraggingCarrierSpeedBleedMetersPerSecond(
        in ContactBody carrier,
        in WrapState wrap,
        float dt)
    {
        ValidateBody(in carrier, nameof(carrier));
        ValidateWrapShape(in wrap);
        ValidateStepSeconds(dt);
        if (wrap.GripTension <= 0f)
        {
            return 0f;
        }

        float deceleration = (2.8f + 3.8f * Math.Clamp(wrap.GripTension, 0f, MaximumGripTension)) *
            (1.2f - 0.4f * carrier.Attributes.Strength);
        return MathF.Min(deceleration * dt, MaximumCarrierSpeedBleedMetersPerSecond);
    }

    /// <summary>
    /// Evolves an existing wrap's tension after a sustained tick. The shared <see cref="TackleResult"/> has no
    /// tension field, so the runtime calls this with the same bodies and result to obtain the next immutable
    /// <see cref="WrapState"/>. A released or completed wrap returns <c>default</c>; callers should continue
    /// to trust <see cref="TackleResult.WrapEstablished"/> as the authority. Tension decays with the carrier's
    /// momentum retention and speed while the wrap holds.
    /// </summary>
    internal static WrapState AdvanceWrap(
        in ContactBody tackler,
        in ContactBody carrier,
        in WrapState wrap,
        in TackleResult result,
        float dt)
    {
        ValidateBody(in tackler, nameof(tackler));
        ValidateBody(in carrier, nameof(carrier));
        ValidateStepSeconds(dt);
        ValidateEstablishedWrap(in wrap, in tackler, in carrier);
        if (!result.WrapEstablished || result.Outcome is not (TackleOutcome.Wrapped or
            TackleOutcome.DraggingCarrier))
        {
            return default;
        }

        float carrierSpeed = PlanarSpeed(carrier.VelocityMetersPerSecond);
        float tension = Math.Clamp(
            wrap.GripTension - GripDecayPerSecond(in carrier, carrierSpeed) * dt, 0f, MaximumGripTension);
        return wrap with { GripTension = tension };
    }

    private static TackleResult ResolveAssist(
        in ContactBody tackler,
        in ContactBody carrier,
        in WrapState wrap,
        ContactFacts facts,
        TackleTechnique style,
        float dt)
    {
        // The first wrap's tension and the second tackler's leverage combine. A valid second wrap finishes
        // the gang tackle; the combined force widens the balance damage rather than deciding the status.
        float combined = 0.85f * wrap.GripTension + ContactDominance(in tackler, in carrier, facts, style);
        float carrierBalanceDelta = BoundedBalanceDelta(carrier.Balance,
            -Math.Clamp(0.10f + 0.12f * combined, 0f, 0.42f));
        float tacklerBalanceDelta = BoundedBalanceDelta(tackler.Balance, SelfBalanceRisk(style, 0.015f));
        return new TackleResult(TackleOutcome.Assisted, TackleReason.None, ContactStatus.Wrapping,
            ContactStatus.Downed, tacklerBalanceDelta, carrierBalanceDelta,
            MomentumDisplacement(in carrier, 0.55f, MaximumCarrierDisplacementMeters, dt),
            MomentumDisplacement(in carrier, 0.35f, MaximumTacklerDisplacementMeters, dt), false);
    }

    private static TackleResult ResolveFailedAttempt(
        in ContactBody tackler,
        in ContactBody carrier,
        ContactFacts facts,
        TackleTechnique style,
        float dt)
    {
        if (style == TackleTechnique.Dive)
        {
            TackleReason reason = facts.ReachFraction >= 0.9f ? TackleReason.OutsideReach : TackleReason.WeakGrip;
            return BuildFailure(TackleOutcome.Missed, reason, in tackler, in carrier,
                facts, style, dt, 0f, -0.04f);
        }

        bool rearChase = facts.Frontality < -0.25f;
        bool atEdge = facts.ReachFraction > 0.90f;
        bool tooFast = facts.ClosingSpeed > MaximumControlledClosingSpeedMetersPerSecond;
        bool late = facts.Fraction > 0.88f;
        bool offBalance = tackler.Balance < 0.55f;
        bool weakGrip = tackler.Attributes.Grip < 0.45f;

        if (offBalance)
        {
            return BuildFailure(TackleOutcome.Missed, TackleReason.DefenderImbalance, in tackler, in carrier,
                facts, style, dt, 0f, -0.02f);
        }

        if (rearChase)
        {
            return BuildFailure(TackleOutcome.Glancing, TackleReason.PoorAngle, in tackler, in carrier,
                facts, style, dt, -0.025f, -0.02f);
        }

        if (tooFast || atEdge || late)
        {
            TackleReason reason = tooFast
                ? TackleReason.Outrun
                : TackleReason.OutsideReach;
            return BuildFailure(TackleOutcome.Missed, reason, in tackler, in carrier, facts, style, dt, 0f,
                -0.01f);
        }

        return BuildFailure(TackleOutcome.CarrierStumbled, weakGrip ? TackleReason.WeakGrip : TackleReason.None,
            in tackler, in carrier, facts, style, dt, -0.12f, -0.02f);
    }

    private static TackleResult BuildFailure(
        TackleOutcome outcome,
        TackleReason reason,
        in ContactBody tackler,
        in ContactBody carrier,
        ContactFacts facts,
        TackleTechnique style,
        float dt,
        float carrierRequestedDelta,
        float tacklerRequestedDelta)
    {
        float carrierDelta = BoundedBalanceDelta(carrier.Balance, carrierRequestedDelta);
        float tacklerDelta = BoundedBalanceDelta(tackler.Balance,
            tacklerRequestedDelta + SelfBalanceRisk(style, 0f));
        ContactStatus carrierStatus = outcome == TackleOutcome.CarrierStumbled
            ? ContactStatus.Stumbled
            : carrier.Status;
        ContactStatus tacklerStatus = outcome == TackleOutcome.Missed &&
            (style == TackleTechnique.Dive || (style == TackleTechnique.Power && facts.Frontality < 0.25f))
            ? ContactStatus.Stumbled
            : tackler.Status;
        float carrierScale = outcome switch
        {
            TackleOutcome.Glancing => 0.10f,
            TackleOutcome.CarrierStumbled => 0.40f,
            TackleOutcome.Missed => 0.05f,
            _ => 0.10f
        };
        return new TackleResult(outcome, reason, tacklerStatus, carrierStatus, tacklerDelta, carrierDelta,
            MomentumDisplacement(in carrier, carrierScale, MaximumCarrierDisplacementMeters, dt),
            MomentumDisplacement(in tackler, 0.15f, MaximumTacklerDisplacementMeters, dt), false);
    }

    private static TackleResult ResolveSuccessfulAttempt(
        in ContactBody tackler,
        in ContactBody carrier,
        ContactFacts facts,
        TackleTechnique style,
        float dt,
        bool openFieldMode = false)
    {
        float carrierSpeed = PlanarSpeed(carrier.VelocityMetersPerSecond);
        float dominance = ContactDominance(in tackler, in carrier, facts, style);
        float angleFactor = (facts.Frontality + 1f) * 0.5f;
        float completionAuthority = openFieldMode
            ? 0.78f + 0.22f * angleFactor
            : 0.65f + 0.35f * angleFactor;
        float downScore = dominance * completionAuthority;
        float brokenFloor = openFieldMode ? OpenFieldBrokenDominance : BrokenDominanceThreshold;
        float momentumBrokenFloor = openFieldMode ? OpenFieldMomentumBrokenDominance : MomentumBrokenDominanceThreshold;
        // A pursuer who has run the carrier down grabs from behind with little closing speed, which scores low
        // dominance. In the open field that grab still holds and becomes a drag unless the carrier clearly
        // overpowers it; the drag then decides whether he pulls free.
        bool chaseDown = openFieldMode && facts.Frontality < -0.25f && dominance >= OpenFieldChaseDownDominance;
        bool broken = !chaseDown && (dominance < brokenFloor ||
            (dominance < momentumBrokenFloor &&
             carrierSpeed >= DraggingCarrierSpeedMetersPerSecond));
        if (broken)
        {
            float tacklerDelta = BoundedBalanceDelta(tackler.Balance,
                -Math.Clamp(0.10f + 0.10f * ClampContactSpeed(facts.ClosingSpeed) / 9f, 0f, 0.30f));
            if (openFieldMode)
            {
                tacklerDelta = MathF.Min(tacklerDelta, 0.48f - tackler.Balance);
            }
            float carrierDelta = BoundedBalanceDelta(carrier.Balance, -0.01f);
            return new TackleResult(TackleOutcome.BrokenByCarrier, TackleReason.CarrierStrength,
                ContactStatus.Stumbled, carrier.Status, tacklerDelta, carrierDelta,
                MomentumDisplacement(in carrier, 1f, MaximumCarrierDisplacementMeters, dt),
                MomentumDisplacement(in tackler, 0.25f, MaximumTacklerDisplacementMeters, dt), false);
        }

        float highSpeedDominance = openFieldMode ? 0.72f : HighSpeedCompletionDominance;
        float completedThreshold = openFieldMode ? 0.68f : CompletedDownScoreThreshold;
        bool highSpeedHealthyCarrier = carrierSpeed >= HighSpeedCarrierSpeedMetersPerSecond &&
            carrier.Balance >= HighSpeedCarrierBalance &&
            dominance < highSpeedDominance;
        bool completed = downScore >= completedThreshold && !highSpeedHealthyCarrier;
        if (completed)
        {
            float carrierDelta = BoundedBalanceDelta(carrier.Balance,
                -Math.Clamp(0.18f + 0.10f * ClampContactSpeed(facts.ClosingSpeed) / 9f, 0f, 0.42f));
            float tacklerDelta = BoundedBalanceDelta(tackler.Balance, SelfBalanceRisk(style, -0.015f));
            return new TackleResult(TackleOutcome.Completed, TackleReason.None, ContactStatus.Wrapping,
                ContactStatus.Downed, tacklerDelta, carrierDelta,
                MomentumDisplacement(in carrier, 0.65f, MaximumCarrierDisplacementMeters, dt),
                MomentumDisplacement(in tackler, 0.55f, MaximumTacklerDisplacementMeters, dt), false);
        }

        if (carrierSpeed >= DraggingCarrierSpeedMetersPerSecond)
        {
            float carrierDelta = BoundedBalanceDelta(carrier.Balance, -0.035f);
            float tacklerDelta = BoundedBalanceDelta(tackler.Balance, SelfBalanceRisk(style, -0.01f));
            return new TackleResult(TackleOutcome.DraggingCarrier, TackleReason.CarrierStrength,
                ContactStatus.Wrapping, ContactStatus.Wrapped, tacklerDelta, carrierDelta,
                MomentumDisplacement(in carrier, 0.85f, MaximumCarrierDisplacementMeters, dt),
                MomentumDisplacement(in carrier, 0.40f, MaximumTacklerDisplacementMeters, dt), true);
        }

        float wrappedCarrierDelta = BoundedBalanceDelta(carrier.Balance,
            -Math.Clamp(0.04f + 0.03f * ClampContactSpeed(facts.ClosingSpeed) / 9f, 0f, 0.18f));
        float wrappedTacklerDelta = BoundedBalanceDelta(tackler.Balance, SelfBalanceRisk(style, -0.01f));
        return new TackleResult(TackleOutcome.Wrapped, TackleReason.None, ContactStatus.Wrapping,
            ContactStatus.Wrapped, wrappedTacklerDelta, wrappedCarrierDelta,
            MomentumDisplacement(in carrier, 0.25f, MaximumCarrierDisplacementMeters, dt),
            MomentumDisplacement(in tackler, 0.35f, MaximumTacklerDisplacementMeters, dt), true);
    }

    private static float ExecutionChance(in ContactBody tackler, ContactFacts facts, TackleTechnique style,
        bool openFieldMode = false)
    {
        float angleFactor = (facts.Frontality + 1f) * 0.5f;
        float angleControl = openFieldMode
            ? 0.65f + 0.35f * angleFactor
            : 0.45f + 0.55f * angleFactor;
        float speedControl = 1f - 0.55f * Math.Clamp(
            (ClampContactSpeed(facts.ClosingSpeed) - 6f) / 6f, 0f, 1f);
        float orientation = Math.Clamp(
            Vector2.Dot(Facing(tackler.HeadingRadians), facts.TacklerToCarrier), -1f, 1f);
        float orientationQuality = (orientation + 1f) * 0.5f;
        float timingQuality = 1f - 0.35f * facts.Fraction;
        float overlapQuality = Math.Clamp(facts.OverlapMeters / 0.10f, 0f, 1f);
        float quality = 0.28f * angleControl +
            0.16f * speedControl +
            0.16f * tackler.Attributes.TackleTechnique +
            0.10f * tackler.Attributes.Grip +
            0.10f * tackler.Balance +
            0.08f * orientationQuality +
            0.06f * timingQuality +
            0.06f * overlapQuality;
        quality *= 1f - (openFieldMode ? 0.12f : 0.20f) * Math.Clamp(facts.ReachFraction, 0f, 1f);
        float chance = (openFieldMode ? 0.48f : 0.35f) + (openFieldMode ? 0.52f : 0.65f) * quality;
        chance = style switch
        {
            TackleTechnique.Power => chance * 0.90f * (0.70f + 0.30f * angleControl),
            TackleTechnique.Wrap => chance + 0.03f,
            TackleTechnique.Dive => chance * (0.43f + 0.43f * orientationQuality),
            _ => chance
        };
        chance = Math.Clamp(chance, 0.05f, 0.97f);
        // A balanced defender already in arm's length of a slow, frontal carrier cannot miss the initial
        // wrap. The draw is still consumed so the outcomes stream stays aligned with executed attempts.
        bool pointBlank = facts.Distance <= facts.Reach * PointBlankReachFraction &&
            facts.ClosingSpeed <= PointBlankClosingSpeedMetersPerSecond &&
            facts.Frontality >= 0f &&
            tackler.Balance >= PointBlankMinimumBalance;
        return pointBlank && style != TackleTechnique.Dive ? 1f : chance;
    }

    private static float ContactDominance(
        in ContactBody tackler,
        in ContactBody carrier,
        ContactFacts facts,
        TackleTechnique style)
    {
        float closing = ClampContactSpeed(facts.ClosingSpeed);
        float reducedMass = tackler.MassKilograms * carrier.MassKilograms /
            MathF.Max(tackler.MassKilograms + carrier.MassKilograms, 0.001f);
        float impactFactor = Math.Clamp(
            reducedMass * closing / ReducedMassReferenceKilogramMetersPerSecond, 0f, 1.6f);
        float massRatio = Math.Clamp(tackler.MassKilograms / carrier.MassKilograms, 0.5f, 2f);
        float styleForce = style switch
        {
            TackleTechnique.Power => 1.25f,
            TackleTechnique.Wrap => 0.80f,
            _ => 1f
        };
        float styleGrip = style switch
        {
            TackleTechnique.Power => 0.92f,
            TackleTechnique.Wrap => 1.15f,
            TackleTechnique.Dive => 0.70f,
            _ => 1f
        };
        float angleFactor = (facts.Frontality + 1f) * 0.5f;
        float drive = (0.30f + 0.70f * tackler.Attributes.Strength) *
            (0.30f + 0.70f * tackler.Attributes.TackleTechnique) *
            (0.50f + 0.50f * tackler.Attributes.Grip * styleGrip) *
            (0.55f + 0.45f * tackler.Balance) *
            massRatio *
            (0.35f + 0.90f * impactFactor) *
            (0.55f + 0.45f * angleFactor) *
            styleForce;
        float carrierSpeed = PlanarSpeed(carrier.VelocityMetersPerSecond);
        float resistance = (0.30f + 0.70f * carrier.Attributes.Strength) *
            (0.40f + 0.60f * carrier.Attributes.Balance) *
            (0.55f + 0.45f * carrier.Attributes.ContactStability) *
            (0.50f + 0.50f * carrier.Attributes.MomentumRetention) *
            (0.85f + 0.15f * carrier.Attributes.BallSecurity) *
            (0.80f + 0.20f * Math.Clamp(carrierSpeed / 9f, 0f, 1f));
        return drive / MathF.Max(resistance, 0.05f);
    }

    private static float GripDecayPerSecond(in ContactBody carrier, float carrierSpeed) =>
        0.10f +
        0.30f * carrier.Attributes.MomentumRetention +
        0.10f * Math.Clamp(carrierSpeed / 9f, 0f, 1f);

    private static float CarrierLeverage(in ContactBody carrier, float carrierSpeed) =>
        (0.30f + 0.70f * carrier.Attributes.Strength) *
        (0.35f + 0.65f * carrier.Attributes.MomentumRetention) *
        (0.55f + 0.45f * carrier.Balance) *
        (0.45f + 0.55f * Math.Clamp(carrierSpeed / 9f, 0f, 1f)) *
        (0.85f + 0.15f * carrier.Attributes.BallSecurity) *
        (0.75f + 0.25f * carrier.Attributes.ContactStability);

    private static float TacklerHold(in ContactBody tackler, in ContactBody carrier, float gripTension) =>
        (0.35f + 0.65f * tackler.Attributes.Strength) *
        (0.40f + 0.60f * tackler.Attributes.TackleTechnique) *
        (0.50f + 0.50f * tackler.Balance) *
        (0.40f + 0.60f * Math.Clamp(gripTension, 0f, MaximumGripTension)) *
        Math.Clamp(tackler.MassKilograms / carrier.MassKilograms, 0.5f, 2f);

    private static float SeedGripTension(in ContactBody tackler, ContactFacts facts)
    {
        float angleFactor = (facts.Frontality + 1f) * 0.5f;
        float tension = 0.15f +
            0.50f * tackler.Attributes.Grip +
            0.15f * tackler.Attributes.TackleTechnique +
            0.10f * Math.Clamp(ClampContactSpeed(facts.ClosingSpeed) / 9f, 0f, 1f) +
            0.10f * angleFactor;
        tension *= 0.75f + 0.25f * tackler.Balance;
        return Math.Clamp(tension, 0.05f, MaximumGripTension);
    }

    private static TackleTechnique StyleFor(float aggressiveness) => aggressiveness switch
    {
        >= AggressiveStyleThreshold => TackleTechnique.Power,
        <= ConservativeStyleThreshold => TackleTechnique.Wrap,
        _ => TackleTechnique.Standard
    };

    private static float SelfBalanceRisk(TackleTechnique style, float baseline) => style switch
    {
        TackleTechnique.Power => baseline - 0.04f,
        TackleTechnique.Dive => baseline - 0.08f,
        TackleTechnique.Wrap => baseline + 0.005f,
        _ => baseline
    };

    private static float BoundedBalanceDelta(float balance, float requestedDelta) =>
        Math.Clamp(balance + requestedDelta, 0f, 1f) - balance;

    private static Vector3 MomentumDisplacement(
        in ContactBody body,
        float scale,
        float maximumMeters,
        float dt)
    {
        Vector2 velocity = Planar(body.VelocityMetersPerSecond);
        float speed = velocity.Length();
        if (speed <= MinimumPlanarLength)
        {
            return Vector3.Zero;
        }

        float distance = MathF.Min(speed * dt * scale, maximumMeters);
        Vector2 direction = velocity / speed;
        return new Vector3(direction.X * distance, direction.Y * distance, 0f);
    }

    private static ContactFacts ManifoldFacts(
        in ContactBody tackler,
        in ContactBody carrier,
        in ContactManifold manifold)
    {
        Vector2 firstToSecond = NormalizePlanar(manifold.Normal);
        Vector2 tacklerToCarrier = manifold.FirstSlot == tackler.Slot
            ? firstToSecond
            : -firstToSecond;
        Vector2 carrierToTackler = -tacklerToCarrier;
        float frontality = Vector2.Dot(Facing(carrier.HeadingRadians), carrierToTackler);
        float distance = Planar(carrier.PositionMeters - tackler.PositionMeters).Length();
        float reach = TackleReach(in tackler, in carrier);
        float reachFraction = Math.Clamp(distance / MathF.Max(reach, 0.001f), 0f, 1.5f);
        return new ContactFacts(
            tacklerToCarrier,
            distance,
            reach,
            reachFraction,
            frontality,
            MathF.Max(0f, MathF.Min(manifold.ClosingSpeedMetersPerSecond,
                MaximumContactSpeedMetersPerSecond)),
            Math.Clamp(manifold.Fraction, 0f, 1f),
            MathF.Max(0f, manifold.OverlapMeters));
    }

    private static float TackleReach(in ContactBody tackler, in ContactBody carrier) =>
        MathF.Max(0.1f, tackler.Attributes.TackleReachMeters +
            tackler.CollisionRadiusMeters + carrier.CollisionRadiusMeters);

    private static float PlanarSpeed(Vector3 velocity) => Planar(velocity).Length();

    private static float ClampContactSpeed(float speed) =>
        float.IsFinite(speed) ? Math.Clamp(speed, 0f, MaximumContactSpeedMetersPerSecond) : 0f;

    private static Vector2 NormalizePlanar(Vector2 value)
    {
        float length = value.Length();
        return length > MinimumPlanarLength ? value / length : new Vector2(1f, 0f);
    }

    private static Vector2 Planar(Vector3 value) => new(value.X, value.Y);

    private static Vector2 Facing(double headingRadians)
    {
        double heading = FieldCoordinates.NormalizeHeadingRadians(headingRadians);
        return new Vector2((float)SimMath.Cos(heading), (float)SimMath.Sin(heading));
    }

    private static void ValidateBody(in ContactBody body, string parameterName)
    {
        if (body.Slot < 0 || body.Player.Value <= 0)
        {
            throw new ArgumentException("A contact body needs a non-negative slot and a positive player id.",
                parameterName);
        }

        if (!IsBounded(body.PositionMeters, MaximumPositionMagnitudeMeters) ||
            !IsBounded(body.VelocityMetersPerSecond, MaximumSpeedMagnitudeMetersPerSecond))
        {
            throw new ArgumentException("A contact body needs finite, bounded position and velocity vectors.",
                parameterName);
        }

        if (!double.IsFinite(body.HeadingRadians))
        {
            throw new ArgumentException("A contact body needs a finite heading.", parameterName);
        }

        if (!float.IsFinite(body.MassKilograms) || body.MassKilograms <= 0f || body.MassKilograms > 1_000f ||
            !float.IsFinite(body.CollisionRadiusMeters) ||
            body.CollisionRadiusMeters <= 0f || body.CollisionRadiusMeters > 10f ||
            !float.IsFinite(body.GroundTraction) || body.GroundTraction <= 0f || body.GroundTraction > 10f ||
            !float.IsFinite(body.HeightMeters) || body.HeightMeters <= 0f || body.HeightMeters > 10f)
        {
            throw new ArgumentException("A contact body needs finite, positive physical properties.",
                parameterName);
        }

        if (!float.IsFinite(body.Balance) || body.Balance is < 0f or > 1f)
        {
            throw new ArgumentException("A contact body balance must be finite and in [0, 1].", parameterName);
        }

        if (!Enum.IsDefined(body.Status))
        {
            throw new ArgumentException("A contact body status is not a defined value.", parameterName);
        }

        ArgumentNullException.ThrowIfNull(body.Attributes, parameterName);
        body.Attributes.Validate();
    }

    private static void ValidateDistinct(in ContactBody tackler, in ContactBody carrier)
    {
        if (tackler.Slot == carrier.Slot || tackler.Player == carrier.Player)
        {
            throw new ArgumentException("Tackler and carrier must be distinct bodies.");
        }
    }

    private static void ValidateIntent(ContactIntent intent)
    {
        if (!Enum.IsDefined(intent.Kind))
        {
            throw new ArgumentOutOfRangeException(nameof(intent), "The contact action kind is not defined.");
        }

        if (!float.IsFinite(intent.Aggressiveness) || intent.Aggressiveness is < -1f or > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(intent),
                "Contact aggressiveness must be finite and in [-1, 1].");
        }

        bool canonical = intent.Kind switch
        {
            ContactActionKind.None => intent.Target is null && intent.Aggressiveness == 0f,
            ContactActionKind.Tackle => intent.Target is null,
            ContactActionKind.Block => intent.Target is { Value: > 0 },
            ContactActionKind.Shed => intent.Target is null,
            ContactActionKind.ProtectBall => intent.Target is null,
            ContactActionKind.Recover => intent.Target is null && intent.Aggressiveness == 0f,
            _ => false
        };
        if (!canonical)
        {
            throw new ArgumentException("The contact intent is not in canonical form.", nameof(intent));
        }
    }

    private static void ValidateManifold(
        in ContactManifold manifold,
        in ContactBody tackler,
        in ContactBody carrier)
    {
        bool pairMatches = (manifold.FirstSlot == tackler.Slot && manifold.SecondSlot == carrier.Slot) ||
            (manifold.FirstSlot == carrier.Slot && manifold.SecondSlot == tackler.Slot);
        if (!pairMatches || manifold.FirstSlot == manifold.SecondSlot)
        {
            throw new ArgumentException("The manifold does not describe the tackled pair.", nameof(manifold));
        }

        if (!float.IsFinite(manifold.Fraction) || manifold.Fraction is < 0f or > 1f)
        {
            throw new ArgumentOutOfRangeException(nameof(manifold),
                "The manifold fraction must be finite and in [0, 1].");
        }

        if (!float.IsFinite(manifold.Normal.X) || !float.IsFinite(manifold.Normal.Y) ||
            !float.IsFinite(manifold.OverlapMeters) || manifold.OverlapMeters < 0f ||
            !float.IsFinite(manifold.ClosingSpeedMetersPerSecond) ||
            manifold.ClosingSpeedMetersPerSecond < 0f ||
            manifold.ClosingSpeedMetersPerSecond > MaximumSpeedMagnitudeMetersPerSecond)
        {
            throw new ArgumentOutOfRangeException(nameof(manifold),
                "The manifold normal, overlap and closing speed must be finite and non-negative.");
        }

        if (new Vector2(manifold.Normal.X, manifold.Normal.Y).Length() <= MinimumPlanarLength)
        {
            throw new ArgumentException("The manifold normal must have a planar direction.", nameof(manifold));
        }
    }

    private static void ValidateAttemptWrap(
        in WrapState wrap,
        in ContactBody tackler,
        in ContactBody carrier)
    {
        // The default value is the vocabulary's "no wrap" sentinel; it has no pair to validate.
        if (wrap.TacklerSlot == 0 && wrap.CarrierSlot == 0 && wrap.GripTension == 0f)
        {
            return;
        }

        ValidateWrapShape(in wrap);
        if (wrap.GripTension > 0f &&
            (wrap.CarrierSlot != carrier.Slot || wrap.TacklerSlot == carrier.Slot))
        {
            throw new ArgumentException("The existing wrap does not belong to this carrier.", nameof(wrap));
        }
    }

    private static void ValidateEstablishedWrap(
        in WrapState wrap,
        in ContactBody tackler,
        in ContactBody carrier)
    {
        ValidateWrapShape(in wrap);
        if (!wrap.Matches(tackler.Slot, carrier.Slot))
        {
            throw new ArgumentException("The wrap does not describe the tackled pair.", nameof(wrap));
        }
    }

    private static void ValidateWrapShape(in WrapState wrap)
    {
        if (wrap.TacklerSlot < 0 || wrap.CarrierSlot < 0 || wrap.StartedTick.Value < 0 ||
            wrap.TacklerSlot == wrap.CarrierSlot)
        {
            throw new ArgumentException("The wrap needs two distinct non-negative slots and a non-negative tick.",
                nameof(wrap));
        }

        if (!float.IsFinite(wrap.GripTension) ||
            wrap.GripTension is < 0f or > MaximumGripTension)
        {
            throw new ArgumentOutOfRangeException(nameof(wrap),
                "Wrap grip tension must be finite and in [0, 1].");
        }
    }

    private static void ValidateStepSeconds(float dt)
    {
        if (!float.IsFinite(dt) || dt <= 0f || dt > MaximumStepSeconds)
        {
            throw new ArgumentOutOfRangeException(nameof(dt));
        }
    }

    private static bool IsBounded(Vector3 value, float maximumMagnitude) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z) &&
        MathF.Abs(value.X) <= maximumMagnitude &&
        MathF.Abs(value.Y) <= maximumMagnitude &&
        MathF.Abs(value.Z) <= maximumMagnitude;

    private readonly record struct ContactFacts(
        Vector2 TacklerToCarrier,
        float Distance,
        float Reach,
        float ReachFraction,
        float Frontality,
        float ClosingSpeed,
        float Fraction,
        float OverlapMeters);
}

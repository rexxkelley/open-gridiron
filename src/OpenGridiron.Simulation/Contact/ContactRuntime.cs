// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Simulation.Contact;

internal readonly record struct ReengageCooldown(int BlockerSlot, int DefenderSlot, long UntilTick);

/// <summary>Committed contact-authoritative state. The runner owns exactly one instance per match.</summary>
internal sealed record ContactState(
    ContactSnapshot Projection,
    BallSnapshot Ball,
    SimulationTick PhaseStartedTick,
    ImmutableArray<ContactStatus> Statuses,
    ImmutableArray<float> Balances,
    ImmutableArray<EngagementState> Engagements,
    ImmutableArray<WrapState> Wraps,
    ImmutableArray<int> RouteCursors,
    BallIntent Pending,
    long Deadline,
    long ReleasedTick,
    long RepEndTick,
    ulong OutcomeRandomState,
    Vector3? FirstAttemptPositionMeters = null,
    ImmutableArray<ReengageCooldown> Cooldowns = default,
    PassDiagnostics PassDiag = default,
    bool BallCaughtFromPass = false,
    int TipCooldownPlayerSlot = -1,
    long TipCooldownUntilTick = -1,
    ImmutableArray<float> Stamina = default,
    CarrierMoveState CarrierMove = default)
{
    /// <summary>Stamina in [0, 1]; a state without a stamina track is fully rested.</summary>
    public float StaminaOf(int slot) => Stamina.IsDefault ? 1f : Stamina[slot];

    public static ContactState Initial(ContactSnapshot projection, BallSnapshot ball, int players, ulong outcomeSeed) => new(
        projection, ball, default,
        ImmutableArray.CreateRange(new ContactStatus[players]),
        ImmutableArray.CreateRange(Filled(players, 1f)),
        [], [], ImmutableArray.CreateRange(new int[players]),
        default, 0, -1, -1, outcomeSeed,
        FirstAttemptPositionMeters: null,
        Cooldowns: [],
        PassDiag: new PassDiagnostics(
            Target: null, Style: PassStyle.Touch, AimMeters: default,
            ReleasePositionMeters: default, ReleaseVelocityMetersPerSecond: default,
            PredictedLandingMeters: default, FlightSeconds: 0, ThrowDistanceMeters: 0,
            ClosestApproachMeters: -1, Outcome: PassOutcome.None, Reason: CatchReason.None,
            CatchKind: CatchKind.None),
        BallCaughtFromPass: false,
        TipCooldownPlayerSlot: -1,
        TipCooldownUntilTick: -1,
        Stamina: ImmutableArray.CreateRange(Filled(players, 1f)));

    private static float[] Filled(int players, float value)
    {
        var values = new float[players];
        Array.Fill(values, value);
        return values;
    }
}

/// <summary>
/// The authoritative contact pipeline for one practice repetition. Runs inside the kernel's exclusive step:
/// scripted scenario intents are planned against the previous snapshot, locomotion proposes poses, this
/// runtime detects and resolves contact, finalizes movement, advances the football and arbitrates
/// possession. All seeded draws flow through the versioned outcomes stream at the contract's documented
/// points only.
/// </summary>
internal sealed partial class ContactRuntime(
    ContactOptions options, PlayerInitialization[] roster, Vector2 bounds, int rate,
    ContactAttributes[]? attributes = null, PlayDefinition? playOffense = null, Vector2? fieldBounds = null,
    CatchAttributes[]? catchSkills = null, QuarterbackAttributes? quarterbackAttributes = null,
    ScrimmageFrame? scrimmage = null, bool skilledMovement = false, int snapReadyTick = 0)
{
    private static readonly JsonSerializerOptions HashOptions = new() { IncludeFields = true };
    private const int QuarterbackSlot = 0;
    private const int ContestedReceiverSlot = 1;
    private const float BalanceRecoveryPerTick = 0.02f;
    private const float StumbleRecoveryBalance = 0.6f;
    private const float ChainSeconds = 0.12f;
    // A floored defender regains his feet over about two seconds and slides to a stop where he landed.
    private const float FlooredRecoverySeconds = 1.9f;
    private const float FlooredSlideRetention = 0.93f;
    private const float ProtectBallIntensityScale = 0.65f;
    private const float ContactImpairedBalance = 0.35f;
    private const int MaximumRepTicks = 1500;
    private const int AfterCatchLimitTicks = 180;
    private const float LooseBallDeadSeconds = 6f;
    private const int ScriptedPassWarmupTicks = 45;
    private const float EscapeMeters = 8f;
    private const int ReEngageCooldownTicks = 30;
    private const int TipReCatchCooldownTicks = 6;
    private const float HandoffReachMeters = 2.8f;
    private const float CoverageTrailSeconds = 0.10f;
    private const float CoverageLeverageMeters = 1.2f;

    private readonly FootballProperties _ball = FootballProperties.Reference;
    private readonly QuarterbackAttributes _quarterback = quarterbackAttributes ?? QuarterbackAttributes.Reference;
    private readonly CatchAttributes _catching = CatchAttributes.Reference;
    private readonly float _dt = 1f / rate;
    private readonly bool _pitches = playOffense is not null && BallExchange.Pitches(playOffense);
    private readonly ContactSolver _solver = new(ContactTuning.Reference);
    private readonly ContactManifold[] _manifolds = new ContactManifold[PairCount(roster.Length)];
    private readonly ContactAdjustment[] _adjustments = new ContactAdjustment[roster.Length];
    private readonly bool[] _defenderFlags = new bool[roster.Length];
    private readonly ContactAttributes[] _attributes = new ContactAttributes[roster.Length];
    private readonly bool[] _scripted = new bool[roster.Length];
    private readonly ContactBody[] _bodies = new ContactBody[roster.Length];
    private readonly CatchCandidate[] _candidates = new CatchCandidate[roster.Length];
    private readonly RecoveryCandidate[] _recovery = new RecoveryCandidate[roster.Length];
    private readonly ContactAttributes[] _recoverySkills = new ContactAttributes[roster.Length];
    private readonly CatchAttributes[] _catchSkills = new CatchAttributes[roster.Length];
    private readonly ContactBody[] _previousCatchBodies = new ContactBody[roster.Length];
    private readonly ContactBody[] _catchBodies = new ContactBody[roster.Length];
    private readonly CatchAttributes[] _eligibleSkills = new CatchAttributes[roster.Length];
    private readonly bool[] _eligibleDefenders = new bool[roster.Length];
    private readonly bool[] _eligibleImpaired = new bool[roster.Length];
    private readonly ContactManifold[] _passive = new ContactManifold[PairCount(roster.Length)];

    // Slots a block puts on the ground during the tick being advanced.
    private uint _flooredThisTick;
    private readonly Vector3[] _knockback = new Vector3[roster.Length];

    // Working copy of the carrier move for the tick being advanced; committed into the next state.
    private CarrierMoveState _move;

    private readonly record struct BallAdvance(
        BallSnapshot Ball, BallIntent Pending, long Deadline, PassDiagnostics PassDiag,
        bool BallCaughtFromPass, int TipCooldownPlayerSlot, long TipCooldownUntilTick, bool ResetAttemptAnchor);

    public ContactState Initialize()
    {
        for (int slot = 0; slot < roster.Length; slot++)
        {
            _attributes[slot] = attributes is null
                ? ContactDrill.AttributesFor(options, slot)
                : attributes[slot];
            _defenderFlags[slot] = roster[slot].Pose.TeamId.Value == 2;
            _scripted[slot] = roster[slot].ControllerId is null;
            _catchSkills[slot] = catchSkills is not null && slot < catchSkills.Length
                ? catchSkills[slot]
                : options.Drill == ContactDrillKind.ContestedPassing && slot == ContestedReceiverSlot
                    ? options.Catching!
                    : _catching;
        }

        BallSnapshot ball = Possession.Attach(
            Possession.Ready(roster[QuarterbackSlot].Pose, _ball),
            roster[QuarterbackSlot].Pose, roster[QuarterbackSlot].PhysicalProperties.HeightMeters,
            BallPhase.Possessed);
        var initial = new PlayerContactSnapshot[roster.Length];
        for (int slot = 0; slot < initial.Length; slot++)
        {
            initial[slot] = new PlayerContactSnapshot(roster[slot].Pose.PlayerId, ContactStatus.Open, 1);
        }

        return ContactState.Initial(Projection(initial, [], LiveDiagnostics()), ball, roster.Length, options.Seed);
    }

    /// <summary>Execution-time legality for the envelope's optional contact action against the prior state.</summary>
    public bool Allows(ContactState state, CommandEnvelope command)
    {
        if (state.RepEndTick >= 0)
        {
            // After the whistle contact intents are rejected; movement may continue harmlessly.
            return command.Contact.Kind == ContactActionKind.None;
        }

        BallSnapshot ball = state.Ball;
        return command.Contact.Kind switch
        {
            ContactActionKind.None => true,
            ContactActionKind.Tackle => command.PlayerId != ball.Owner &&
                ball.Phase is BallPhase.Possessed or BallPhase.Preparing &&
                roster[SlotOf(command.PlayerId)].Pose.TeamId != TeamOf(ball.Owner ?? ContactDrill.CarrierId),
            ContactActionKind.Block => command.Contact is { Style: BlockStyle.Hold, Target: { } target } &&
                target != command.PlayerId && target.Value <= roster.Length &&
                roster[target.Value - 1].Pose.TeamId != TeamOf(command.PlayerId) &&
                ball.Owner != command.PlayerId,
            ContactActionKind.Shed => state.Engagements.Any(engagement =>
                engagement.DefenderSlot == SlotOf(command.PlayerId)),
            ContactActionKind.ProtectBall => ball.Owner == command.PlayerId,
            ContactActionKind.Recover => ball.Phase is BallPhase.Loose or BallPhase.Grounded,
            ContactActionKind.Juke or ContactActionKind.Spin or ContactActionKind.StiffArm or
                ContactActionKind.Truck or ContactActionKind.Dive or ContactActionKind.Slide or ContactActionKind.Hurdle =>
                ball.Phase == BallPhase.Possessed && ball.Owner == command.PlayerId &&
                (MovesAvailable(state, SlotOf(command.PlayerId), command.IntendedTick.Value) &
                    CarrierMoves.Flag(command.Contact.Kind)) != 0,
            _ => false
        };
    }

    /// <summary>True when the slot has the stamina for the sprint burst (and full sprint speed).</summary>
    public static bool HasBurst(ContactState state, int slot) =>
        state.StaminaOf(slot) >= CarrierMoves.BurstStaminaThreshold;

    private CarrierMoveAvailability MovesAvailable(ContactState state, int slot, long tick) =>
        CarrierMoves.Available(slot, SlideEligible(slot), state.Statuses[slot], state.Balances[slot],
            state.StaminaOf(slot), state.CarrierMove, tick, skilledMovement,
            // The published projection has measured his run-up already.
            (state.Projection.CarrierMove?.Available & CarrierMoveAvailability.Hurdle) > 0 ? CarrierMoves.HurdleMinimumSpeed : 0f);

    // The give-up slide belongs to the quarterback of a scrimmage play.
    private bool SlideEligible(int slot) => playOffense is not null && slot == QuarterbackSlot;

    /// <summary>
    /// Execution-time legality for the envelope's optional ball action in the contested drill: only the
    /// controlled quarterback may throw a possessed ball, and only at a bounded field target.
    /// </summary>
    public bool AllowsBall(ContactState state, CommandEnvelope command)
    {
        if (state.RepEndTick >= 0 || command.Ball.Kind == BallActionKind.None)
        {
            return command.Ball.Kind == BallActionKind.None;
        }

        if (command.Ball.Kind == BallActionKind.Handoff)
        {
            return command.PlayerId.Value - 1 == QuarterbackSlot &&
                state.Ball.Owner == command.PlayerId &&
                state.Ball.Phase == BallPhase.Possessed &&
                ValidHandoff(command.Ball);
        }

        if (command.Ball.Kind == BallActionKind.PumpFake)
        {
            return skilledMovement && playOffense is not null && command.PlayerId.Value - 1 == QuarterbackSlot &&
                state.Ball.Owner == command.PlayerId && state.Ball.Phase == BallPhase.Possessed;
        }

        if (command.Ball.Kind == BallActionKind.Catch)
        {
            return playOffense is not null && _defenderFlags[SlotOf(command.PlayerId)] &&
                state.Ball.Phase == BallPhase.InFlight && !IsBackwardPass(state.PassDiag);
        }

        return command.Ball.Kind == BallActionKind.Pass &&
            command.PlayerId.Value - 1 == QuarterbackSlot &&
            state.Ball.Owner == command.PlayerId &&
            state.Ball.Phase == BallPhase.Possessed &&
            ValidPass(command.Ball);
    }

    /// <summary>Derives scripted movement and contact intents for participants without admitted commands.</summary>
    public ContactState PlanMovement(ContactState state, MatchSnapshot previous, MoveIntent[] intents,
        ContactIntent[] contactIntents, ReadOnlySpan<bool> commanded)
    {
        if (state.RepEndTick >= 0)
        {
            return state;
        }

        BallSnapshot ball = state.Ball;
        ImmutableArray<int>.Builder? cursors = null;
        for (int slot = 0; slot < roster.Length; slot++)
        {
            if (commanded[slot])
            {
                continue;
            }

            if (options.Drill == ContactDrillKind.ContestedPassing)
            {
                PlanReceiver(slot, previous, state, intents, ref cursors);
                PlanPassDefender(slot, previous, intents);
            }
            else if (!(options.Drill == ContactDrillKind.LineBattle && slot == QuarterbackSlot))
            {
                PlanPursuit(slot, previous, state, intents, contactIntents);
            }
        }

        return cursors is null ? state : state with { RouteCursors = cursors.ToImmutable() };
    }

    private void PlanReceiver(int slot, MatchSnapshot previous, ContactState state, MoveIntent[] intents,
        ref ImmutableArray<int>.Builder? cursors)
    {
        if (slot != ContestedReceiverSlot)
        {
            return;
        }

        PlayerSnapshot player = previous.Players[slot];
        RouteStep move = ReceiverRoutes.Plan(RouteAt(options.Seed), roster[slot].Pose.PositionMeters,
            player, state.RouteCursors[slot], roster[slot].PhysicalProperties, null);
        intents[slot] = move.Intent;
        if (move.Index != state.RouteCursors[slot])
        {
            (cursors ??= state.RouteCursors.ToBuilder())[slot] = move.Index;
        }
    }

    private void PlanPassDefender(int slot, MatchSnapshot previous, MoveIntent[] intents)
    {
        if (slot == QuarterbackSlot || slot == ContestedReceiverSlot || !_defenderFlags[slot])
        {
            return;
        }

        // Bounded coverage mix: most seeds play outside leverage on the receiver's far shoulder; every
        // fourth seed jumps the route from in front (undercut), which is where interceptions come from.
        PlayerSnapshot receiver = previous.Players[ContestedReceiverSlot];
        PlayerSnapshot thrower = previous.Players[QuarterbackSlot];
        Vector3 target;
        if (options.Seed % 4 == 0)
        {
            target = receiver.PositionMeters + receiver.VelocityMetersPerSecond * 0.35f;
        }
        else
        {
            Vector2 velocity = new(receiver.VelocityMetersPerSecond.X, receiver.VelocityMetersPerSecond.Y);
            float speed = velocity.Length();
            Vector2 side = speed > 0.5f
                ? new Vector2(velocity.Y, -velocity.X) / speed
                : new Vector2(0, receiver.PositionMeters.Y <= 0 ? -1 : 1);
            Vector2 toThrower = new(thrower.PositionMeters.X - receiver.PositionMeters.X,
                thrower.PositionMeters.Y - receiver.PositionMeters.Y);
            if (Vector2.Dot(side, toThrower) > 0)
            {
                // The offset must point away from the thrower so the lane stays open.
                side = -side;
            }

            target = receiver.PositionMeters
                - receiver.VelocityMetersPerSecond * CoverageTrailSeconds
                + new Vector3(side.X, side.Y, 0) * CoverageLeverageMeters;
        }

        intents[slot] = Seek(previous.Players[slot], target);
    }

    private void PlanPursuit(int slot, MatchSnapshot previous, ContactState state, MoveIntent[] intents,
        ContactIntent[] contactIntents)
    {
        if (state.Statuses[slot] == ContactStatus.Downed)
        {
            intents[slot] = default;
            contactIntents[slot] = default;
            return;
        }

        // Sustained engagements take precedence: the pair keeps contesting the block even when the ball
        // comes loose, so no unresolved intent can reach the engagement helpers.
        for (int i = 0; i < state.Engagements.Length; i++)
        {
            EngagementState engagement = state.Engagements[i];
            if (engagement.BlockerSlot == slot)
            {
                intents[slot] = Seek(previous.Players[slot],
                    previous.Players[engagement.DefenderSlot].PositionMeters);
                contactIntents[slot] = ContactIntent.Block(new PlayerId(engagement.DefenderSlot + 1));
                return;
            }

            if (engagement.DefenderSlot == slot)
            {
                intents[slot] = Seek(previous.Players[slot],
                    previous.Players[engagement.BlockerSlot].PositionMeters);
                contactIntents[slot] = ContactIntent.Shed();
                return;
            }
        }

        BallSnapshot ball = state.Ball;
        PlayerSnapshot self = previous.Players[slot];
        if (ball.Phase is BallPhase.Loose or BallPhase.Grounded)
        {
            intents[slot] = Seek(self, ball.PositionMeters);
            contactIntents[slot] = ContactIntent.Recover();
            return;
        }

        if (ball.Owner is { } owner)
        {
            if (owner.Value - 1 == slot)
            {
                // An uncommanded ball carrier keeps running downfield in the tackle drills at the
                // configured speed factor so he arrives at the cell's intended contact speed; a
                // protected quarterback holds his ground instead.
                if (options.Drill is ContactDrillKind.OpenFieldTackle or ContactDrillKind.CarrierContact)
                {
                    intents[slot] = CarrierAutopilot(roster[slot].PhysicalProperties);
                }
                else
                {
                    intents[slot] = default;
                }

                contactIntents[slot] = default;
                return;
            }

            PlayerSnapshot carrier = previous.Players[owner.Value - 1];
            float distance = Vector3.Distance(carrier.PositionMeters, self.PositionMeters);
            // Pursuit leads the carrier by his committed velocity over the closing time so a moving
            // carrier is intercepted at his path, not chased from his current position.
            intents[slot] = Seek(self, InterceptTarget(self, carrier,
                roster[slot].PhysicalProperties.MaxSprintSpeedMetersPerSecond));
            if (_defenderFlags[slot])
            {
                float reachDistance = _attributes[slot].TackleReachMeters +
                    _attributes[slot].CollisionRadiusMeters +
                    _attributes[owner.Value - 1].CollisionRadiusMeters + 0.4f;
                // Contact is imminent when the pair closes inside reach during this tick, so high closing
                // speeds still author a tackle intent on the tick the discs first touch.
                Vector2 toCarrier = new(carrier.PositionMeters.X - self.PositionMeters.X,
                    carrier.PositionMeters.Y - self.PositionMeters.Y);
                float distanceNow = toCarrier.Length();
                float closing = distanceNow > 1e-4f
                    ? Vector2.Dot(new Vector2(
                            carrier.VelocityMetersPerSecond.X - self.VelocityMetersPerSecond.X,
                            carrier.VelocityMetersPerSecond.Y - self.VelocityMetersPerSecond.Y),
                        toCarrier / distanceNow)
                    : 0;
                bool imminent = distanceNow - MathF.Max(0, closing) * _dt <= reachDistance;
                contactIntents[slot] = imminent ? ContactIntent.Tackle() : default;
                if (imminent)
                {
                    // Commit into the carrier at speed: near the contact window the intercept target
                    // converges onto the defender's own feet, so brake-free drive keeps him driving through.
                    intents[slot] = Drive(carrier.PositionMeters - self.PositionMeters, 0.85f);
                }
            }
            else
            {
                // A free blocker closes on and engages the nearest cross-team body that is not the carrier.
                int target = NearestOpponent(previous, slot, avoid: owner.Value - 1);
                if (target >= 0)
                {
                    // A blocker closes on his assignment, not on the player he is protecting.
                    intents[slot] = Seek(self, previous.Players[target].PositionMeters);
                    contactIntents[slot] = ContactIntent.Block(new PlayerId(target + 1));
                }
                else
                {
                    intents[slot] = default;
                    contactIntents[slot] = default;
                }
            }
        }
        else if (options.Drill == ContactDrillKind.LineBattle && _defenderFlags[slot])
        {
            // Rushers hunt the protected quarterback and fight their current engagement.
            intents[slot] = Seek(self, previous.Players[QuarterbackSlot].PositionMeters);
            contactIntents[slot] = state.Engagements.Any(e => e.DefenderSlot == slot)
                ? ContactIntent.Shed()
                : default;
        }
        else
        {
            intents[slot] = default;
            contactIntents[slot] = default;
        }
    }

    /// <summary>
    /// Advances one committed tick of the contact pipeline. Locomotion-proposed poses are adjusted in place
    /// so the caller publishes contact-finalized positions and velocities.
    /// </summary>
    public ContactState Advance(
        ContactState state, MatchSnapshot previous, PlayerSnapshot[] players, SimulationTick tick,
        BallIntent ballAction, ReadOnlySpan<ContactIntent> contactIntents, List<SimulationEvent> events,
        PlayDefenseInputs defenseInputs = default, bool quarterbackCrossedLineOfScrimmage = false,
        bool forwardPassThrown = false)
    {
        if (state.RepEndTick >= 0)
        {
            // The whistle freezes the contact projection at the terminal snapshot: no recovery, no balance
            // drift, no engagement expiry and no ball-outcome mutation may follow.
            return state;
        }

        var rng = new SplitMix64(state.OutcomeRandomState);
        ContactStatus[] statuses = [.. state.Statuses];
        float[] balances = [.. state.Balances];
        List<EngagementState> engagements = [.. state.Engagements];
        List<WrapState> wraps = [.. state.Wraps];
        List<ReengageCooldown> cooldowns = state.Cooldowns.IsDefault ? [] : [.. state.Cooldowns];
        PruneExpiredCooldowns(cooldowns, tick.Value);
        ContactDiagnostics diagnostics = state.Projection.Diagnostics!.Value;
        bool repEnded = state.RepEndTick >= 0;
        if (scrimmage.HasValue)
        {
            for (int i = 0; i < engagements.Count; i++)
            {
                engagements[i] = engagements[i] with { Restrained = false };
            }
        }

        ApplyStumbleRecovery(statuses, balances);
        HoldFloored(players, previous, statuses);
        CarryRecoveries(state, previous, players, statuses, wraps, tick);
        AdvanceCuts(state, previous, players, statuses, balances, contactIntents, tick);
        _flooredThisTick = 0;
        AdvanceBlockFinishes(engagements, cooldowns, players, previous, statuses, balances, events, tick, repEnded);
        float[] stamina = new float[roster.Length];
        for (int slot = 0; slot < stamina.Length; slot++)
        {
            stamina[slot] = state.StaminaOf(slot);
        }

        _move = AdvanceCarrierMove(state, previous, players, statuses, stamina, wraps, contactIntents, events, tick);
        BuildBodies(players, statuses, balances);

        int manifoldCount = repEnded ? 0 : ContactGeometry.Detect(_bodies, _manifolds, bounds);
        manifoldCount = WithoutFloored(manifoldCount, statuses);
        Array.Clear(_adjustments);
        float carrierIntensity = 0;
        ContactBody carrierContact = default;
        bool carrierContactExists = false;
        int passiveCount = 0;
        for (int i = 0; i < manifoldCount; i++)
        {
            ContactManifold manifold = _manifolds[i];
            ContactBody first = _bodies[manifold.FirstSlot];
            ContactBody second = _bodies[manifold.SecondSlot];

            // Any contact on the carrier contributes to contact-induced possession evaluation, including
            // manifolds consumed by a tackle attempt or a blocking engagement.
            if (state.Ball.Owner is { } owner)
            {
                int ownerSlot = owner.Value - 1;
                if ((manifold.FirstSlot == ownerSlot || manifold.SecondSlot == ownerSlot) &&
                    (playOffense is null || TeamOf(first.Player) != TeamOf(second.Player)))
                {
                    ContactBody contact = manifold.FirstSlot == ownerSlot ? second : first;
                    float intensity = ContactIntensity(_bodies[ownerSlot], contact, manifold.ClosingSpeedMetersPerSecond);
                    if (contactIntents[ownerSlot].Kind == ContactActionKind.ProtectBall)
                    {
                        intensity *= ProtectBallIntensityScale;
                    }

                    if (intensity > carrierIntensity)
                    {
                        carrierIntensity = intensity;
                        carrierContact = contact;
                        carrierContactExists = true;
                    }
                }
            }

            if (ResolveEngagement(manifold.FirstSlot, manifold.SecondSlot, engagements, cooldowns, contactIntents, players, statuses, balances,
                    events, tick, ref rng, defenseInputs, state.Ball.Owner))
            {
                continue;
            }

            if (ResolveNewEngagement(manifold, engagements, cooldowns, contactIntents, players, statuses, balances,
                    events, tick, ref rng, state.Ball.Owner))
            {
                continue;
            }

            if (ResolveWrapOrAttempt(manifold, state, contactIntents, wraps, players, statuses, balances,
                    events, tick, ref rng, ref diagnostics, defenseInputs))
            {
                continue;
            }

            _passive[passiveCount++] = manifold;
        }

        // Hands can still contest an established block inside engagement reach when the torso
        // discs have drifted apart. Keep the passive solver and new engagement rules unchanged.
        if (playOffense?.Kind == PlayKind.Pass)
        {
            foreach (EngagementState engagement in state.Engagements)
            {
                int defender = engagement.DefenderSlot;
                if (contactIntents[defender].Kind == ContactActionKind.Shed &&
                    defenseInputs.ManualMove(defender).HasValue &&
                    !HasManifold(engagement.BlockerSlot, defender, manifoldCount))
                {
                    ResolveEngagement(engagement.BlockerSlot, defender, engagements, cooldowns,
                        contactIntents, players, statuses, balances, events, tick, ref rng, defenseInputs,
                        state.Ball.Owner);
                }
            }
        }

        if (passiveCount > 0)
        {
            _solver.Solve(_bodies, _passive.AsSpan(0, passiveCount), _adjustments, _dt);
        }

        if (scrimmage.HasValue && !repEnded && (state.Ball.Owner is not { } covering || !OnTheBall(covering.Value - 1)))
        {
            ResolveFullFieldReachTackles(state, contactIntents, wraps, players, statuses, balances,
                events, tick, ref rng, ref diagnostics, manifoldCount, defenseInputs,
                ref carrierIntensity, ref carrierContact, ref carrierContactExists);
        }

        ApplyFloored(engagements, players, statuses, balances, events, tick);
        ExpireSeparated(engagements, cooldowns, wraps, players, statuses, events, tick);
        FinalizeMovement(players, statuses, balances, state.Ball.Owner, state.BallCaughtFromPass);

        // The ball stage sees contact-finalized bodies: same-tick balance damage impairs catches and
        // recovery attempts instead of trailing one tick behind.
        BuildBodies(players, statuses, balances);

        bool gaveUp = _covered || _move.Outcome == CarrierMoveOutcome.GaveUp && state.CarrierMove.Outcome != CarrierMoveOutcome.GaveUp;

        // A down is a contact fact: publish it before any ball-outcome facts.
        Vector3? attemptAnchor = state.FirstAttemptPositionMeters;
        bool downedNow = false;
        bool endedBeforeBall = repEnded;
        bool stripBeforeDown = false;

        bool ApplyFallForwardAndCheckGoal()
        {
            if (scrimmage is { } fallFrame && !repEnded && !gaveUp && state.Ball.Owner is { } fallen &&
                statuses[fallen.Value - 1] == ContactStatus.Downed && state.Statuses[fallen.Value - 1] != ContactStatus.Downed)
            {
                // A carrier tackled while driving forward lands ahead of the contact point (the ball is spotted where
                // he goes down, not where he was hit). The lean can carry the held ball across the goal line.
                int slot = fallen.Value - 1;
                int sign = players[slot].TeamId.Value == 1 ? fallFrame.AttackSign : -fallFrame.AttackSign;
                float fall = CarrierMoves.FallForwardMeters(previous.Players[slot], sign, _attributes[slot]);
                if (fall > 0)
                {
                    Vector3 landed = players[slot].PositionMeters + new Vector3(sign * fall, 0, 0);
                    landed.X = Math.Clamp(landed.X, -bounds.X, bounds.X);
                    players[slot] = WithPose(players[slot], landed, players[slot].VelocityMetersPerSecond);
                    return CrossedGoalInBounds(previous.Players[slot], players[slot]);
                }
            }

            return false;
        }

        void RuleDown()
        {
            diagnostics = gaveUp
                ? diagnostics with { RepState = ContactRepState.Ended }
                : diagnostics with
                {
                    RepState = ContactRepState.Ended,
                    LastTackleOutcome = diagnostics.LastTackleOutcome == TackleOutcome.Assisted
                        ? TackleOutcome.Assisted : TackleOutcome.Completed,
                    LastTackleReason = TackleReason.CarrierDowned
                };
            Add(events, tick, SimulationEventKind.CarrierDowned, state.Ball.Owner ?? ContactDrill.CarrierId);
            downedNow = true;
        }

        if (!repEnded && diagnostics.RepState == ContactRepState.Live)
        {
            bool downed = Array.IndexOf(statuses, ContactStatus.Downed) >= 0;
            bool crossedGoal = scrimmage.HasValue && state.Ball.Owner is { } runner &&
                CrossedGoalInBounds(previous.Players[runner.Value - 1], players[runner.Value - 1]);
            if (crossedGoal)
            {
                diagnostics = diagnostics with { RepState = ContactRepState.Ended };
                Add(events, tick, SimulationEventKind.Touchdown, state.Ball.Owner!.Value);
                Add(events, tick, SimulationEventKind.PracticeRepEnded, state.Ball.Owner.Value);
                endedBeforeBall = true;
            }
            else if (downed && scrimmage.HasValue && !gaveUp && carrierContactExists &&
                state.Ball.Phase is BallPhase.Possessed or BallPhase.Preparing)
            {
                // D-058(d): evaluate the downing contact for a strip BEFORE ruling the down or applying the
                // fall-forward lean (covers Possessed, Preparing strip-sacks, and reach-only downs). A ball
                // stripped at the downing contact stays live; the lean and down/TD ruling run only if held.
                stripBeforeDown = true;
            }
            else if (downed)
            {
                if (ApplyFallForwardAndCheckGoal())
                {
                    diagnostics = diagnostics with { RepState = ContactRepState.Ended };
                    Add(events, tick, SimulationEventKind.Touchdown, state.Ball.Owner!.Value);
                    Add(events, tick, SimulationEventKind.PracticeRepEnded, state.Ball.Owner.Value);
                    endedBeforeBall = true;
                }
                else
                {
                    RuleDown();
                    endedBeforeBall = scrimmage.HasValue;
                }
            }
            else if (fieldBounds is { } field && state.Ball.Owner is { } liveCarrier &&
                IsOutsideField(players[liveCarrier.Value - 1].PositionMeters, field))
            {
                diagnostics = diagnostics with { RepState = ContactRepState.Ended };
                Add(events, tick, SimulationEventKind.BallOut, liveCarrier);
                Add(events, tick, SimulationEventKind.PracticeRepEnded, liveCarrier);
                endedBeforeBall = true;
            }
            else if (attemptAnchor is null &&
                events.Any(static fact => fact.Kind == SimulationEventKind.TackleAttempted) &&
                state.Ball.Owner is { } anchoredCarrier)
            {
                attemptAnchor = players[anchoredCarrier.Value - 1].PositionMeters;
            }
            else if (!scrimmage.HasValue && attemptAnchor is { } anchor &&
                state.Ball.Owner is { } escapingCarrier &&
                Vector3.Distance(players[escapingCarrier.Value - 1].PositionMeters, anchor) >= EscapeMeters)
            {
                diagnostics = diagnostics with { RepState = ContactRepState.Ended };
                Add(events, tick, SimulationEventKind.PracticeRepEnded, escapingCarrier);
                endedBeforeBall = true;
            }
            else if (tick.Value >= MaximumRepTicks || (!scrimmage.HasValue && playOffense is not null && state.BallCaughtFromPass &&
                state.Ball.Owner is { Value: > 1 } && tick.Value - state.PhaseStartedTick.Value >= AfterCatchLimitTicks))
            {
                diagnostics = diagnostics with { RepState = ContactRepState.Ended };
                Add(events, tick, SimulationEventKind.PracticeRepEnded, state.Ball.Owner ?? ContactDrill.CarrierId);
                endedBeforeBall = true;
            }
        }

        BallAdvance advance = AdvanceBall(state, previous, players, statuses, balances, ballAction, contactIntents, events, tick,
            carrierIntensity, carrierContactExists ? carrierContact : null, ref rng, ref diagnostics,
            endedBeforeBall, defenseInputs, quarterbackCrossedLineOfScrimmage, forwardPassThrown);
        if (stripBeforeDown && advance.Ball.Phase != BallPhase.Loose)
        {
            bool leanTouchdown = ApplyFallForwardAndCheckGoal();
            if (advance.Ball.Owner is { } heldBy)
            {
                int slot = heldBy.Value - 1;
                advance = advance with
                {
                    Ball = Possession.Attach(advance.Ball, players[slot],
                        roster[slot].PhysicalProperties.HeightMeters, advance.Ball.Phase)
                };
            }

            if (leanTouchdown)
            {
                diagnostics = diagnostics with { RepState = ContactRepState.Ended };
                Add(events, tick, SimulationEventKind.Touchdown, state.Ball.Owner!.Value);
                Add(events, tick, SimulationEventKind.PracticeRepEnded, state.Ball.Owner.Value);
            }
            else
            {
                RuleDown();
            }

            endedBeforeBall = true;
        }
        else if (stripBeforeDown)
        {
            // Strip first: the runner hit the ground without the ball, so he is not down and gets no fall-forward
            // lean. A downed status is only valid on a dead ball, so he stays live but grounded (stumbled, no
            // balance) while the fumble plays on.
            int stripped = state.Ball.Owner!.Value.Value - 1;
            statuses[stripped] = ContactStatus.Stumbled;
            balances[stripped] = 0f;
        }

        if (advance.ResetAttemptAnchor)
        {
            attemptAnchor = null;
        }

        if (scrimmage is { } fieldFrame && advance.Ball.Owner is { } carrier)
        {
            PlayerSnapshot owner = players[carrier.Value - 1];
            int direction = owner.TeamId.Value == 1 ? fieldFrame.AttackSign : -fieldFrame.AttackSign;
            float goal = (float)FieldDimensions.Reference.GoalLineXMeters;
            if (diagnostics.RepState == ContactRepState.Live &&
                !IsOutsideField(owner.PositionMeters, fieldBounds!.Value) &&
                owner.PositionMeters.X * direction >= goal)
            {
                diagnostics = diagnostics with { RepState = ContactRepState.Ended };
                Add(events, tick, SimulationEventKind.Touchdown, carrier);
                Add(events, tick, SimulationEventKind.PracticeRepEnded, carrier);
            }
            else if (owner.TeamId.Value == 1 && owner.PositionMeters.X * direction <= -goal &&
                (downedNow || endedBeforeBall && events.Exists(static fact => fact.Kind == SimulationEventKind.BallOut)))
            {
                Add(events, tick, SimulationEventKind.Safety, carrier);
            }
        }

        if (downedNow && !events.Any(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded))
        {
            // A ruled down is whistled. In a drill that includes a down-moment strip that left the ball loose;
            // scrimmage rules such a strip first and never rules the down. The ball stage may already have emitted
            // the single rep end (same-tick recovery or boundary).
            Add(events, tick, SimulationEventKind.PracticeRepEnded, state.Ball.Owner ?? ContactDrill.CarrierId);
        }

        long repEnd = diagnostics.RepState == ContactRepState.Ended
            ? (state.RepEndTick >= 0 ? state.RepEndTick : tick.Value)
            : -1;
        long released = state.ReleasedTick;
        if ((advance.Ball.Phase == BallPhase.InFlight && state.Ball.Phase != BallPhase.InFlight) ||
            (advance.Ball.Phase == BallPhase.Loose &&
                state.Ball.Phase is BallPhase.Possessed or BallPhase.Preparing or BallPhase.Snapping))
        {
            released = tick.Value;
        }

        var projection = Projection(
            BuildPlayers(statuses, balances),
            engagements
                .OrderBy(static e => e.BlockerSlot).ThenBy(static e => e.DefenderSlot)
                .Select(e => new EngagementSnapshot(
                    roster[e.BlockerSlot].Pose.PlayerId, roster[e.DefenderSlot].Pose.PlayerId,
                    e.Leverage, e.StartedTick)
                { Restrained = e.Restrained, Rush = e.Rush, RushSide = e.RushSide, Finish = e.Finish })
                .ToList(),
            diagnostics);
        projection = projection with
        {
            CarrierMove = CarrierMoveProjection(advance.Ball, diagnostics, statuses, balances, stamina, players, tick),
            LooseBall = _loose,
            BackBlocks = _backBlocks.Count == 0 ? null : _backBlocks.ToArray()
        };
        cooldowns.Sort(static (a, b) =>
        {
            int c = a.BlockerSlot.CompareTo(b.BlockerSlot);
            return c != 0 ? c : a.DefenderSlot.CompareTo(b.DefenderSlot);
        });
        return new ContactState(
            projection, advance.Ball,
            advance.Ball.Phase == state.Ball.Phase ? state.PhaseStartedTick : tick,
            [.. statuses], [.. balances], [.. engagements], [.. wraps], state.RouteCursors,
            advance.Pending, advance.Deadline, released, repEnd, rng.State,
            attemptAnchor, [.. cooldowns], advance.PassDiag, advance.BallCaughtFromPass,
            advance.TipCooldownPlayerSlot, advance.TipCooldownUntilTick,
            [.. stamina], _move);
    }

    /// <summary>
    /// Starts, steers and ends ball-carrier moves against the locomotion-proposed poses and drains sprint stamina.
    /// A move starts only when its intent is still available against the prior committed state.
    /// </summary>
    private CarrierMoveState AdvanceCarrierMove(ContactState state, MatchSnapshot previous, PlayerSnapshot[] players,
        ContactStatus[] statuses, float[] stamina, List<WrapState> wraps, ReadOnlySpan<ContactIntent> intents,
        List<SimulationEvent> events, SimulationTick tick)
    {
        CarrierMoveState move = state.CarrierMove;
        int carrier = state.Ball.Phase == BallPhase.Possessed && state.Ball.Owner is { } owner ? owner.Value - 1 : -1;
        if (move.IsActive && (move.Slot != carrier || (move.Kind != ContactActionKind.Dive && tick.Value > move.EndTick)))
        {
            move = move with { Outcome = CarrierMoveOutcome.Expired };
        }

        for (int slot = 0; slot < stamina.Length; slot++)
        {
            Vector3 velocity = players[slot].VelocityMetersPerSecond;
            bool sprinting = slot == carrier && new Vector2(velocity.X, velocity.Y).Length() >
                roster[slot].PhysicalProperties.MaxSpeedMetersPerSecond + 0.1f;
            stamina[slot] = Math.Clamp(stamina[slot] +
                (sprinting ? -CarrierMoves.SprintDrainPerSecond : CarrierMoves.RecoveryPerSecond) * _dt, 0, 1);
        }

        if (carrier < 0 || statuses[carrier] == ContactStatus.Downed || OnTheBall(carrier))
        {
            return move;
        }

        PlayerId carrierId = roster[carrier].Pose.PlayerId;
        if (move.IsActive && move.Kind == ContactActionKind.Dive)
        {
            players[carrier] = CarrierMoves.Glide(previous.Players[carrier], move.Direction, _dt);
            if (tick.Value >= move.EndTick)
            {
                GiveUp(carrier, statuses, wraps, events, tick, carrierId);
                move = move with { Outcome = CarrierMoveOutcome.GaveUp };
            }

            return move;
        }

        if (move.IsActive && move.Kind == ContactActionKind.Hurdle)
        {
            players[carrier] = CarrierMoves.Glide(previous.Players[carrier], move.Direction, _dt,
                CarrierMoves.HurdleDecelerationPerSecond);
            return move;
        }

        ContactActionKind kind = intents[carrier].Kind;
        if (!ContactIntent.IsCarrierMove(kind) ||
            (MovesAvailable(state, carrier, tick.Value) & CarrierMoves.Flag(kind)) == 0)
        {
            return move;
        }

        CarrierMoveTuning tuning = CarrierMoves.Tuning(kind);
        PlayerSnapshot before = previous.Players[carrier];
        Vector2 direction = CarrierMoves.TravelDirection(before);
        float side = kind is ContactActionKind.Juke or ContactActionKind.Spin
            ? CarrierMoves.ResolveSide(intents[carrier].Aggressiveness, direction, before, previous.Players)
            : 0;
        stamina[carrier] = MathF.Max(0, stamina[carrier] - tuning.StaminaCost);
        Add(events, tick, SimulationEventKind.CarrierMoveStarted, carrierId);
        players[carrier] = CarrierMoves.Begin(kind, before, players[carrier], direction, side,
            roster[carrier].PhysicalProperties.MaxSprintSpeedMetersPerSecond,
            statuses[carrier] == ContactStatus.Wrapped, _dt);
        move = new CarrierMoveState(carrier, kind, CarrierMoveOutcome.Active, tick.Value,
            tick.Value + CarrierMoves.Ticks(tuning.WindowSeconds, rate), side, direction,
            tick.Value + CarrierMoves.Ticks(tuning.CooldownSeconds, rate));
        if (kind == ContactActionKind.Slide)
        {
            GiveUp(carrier, statuses, wraps, events, tick, carrierId);
            move = move with { Outcome = CarrierMoveOutcome.GaveUp };
        }

        return move;
    }

    private static void GiveUp(int carrier, ContactStatus[] statuses, List<WrapState> wraps,
        List<SimulationEvent> events, SimulationTick tick, PlayerId carrierId)
    {
        statuses[carrier] = ContactStatus.Downed;
        int wrap = IndexOfCarrierWrap(wraps, carrier);
        if (wrap >= 0)
        {
            wraps.RemoveAt(wrap);
        }

        Add(events, tick, SimulationEventKind.CarrierGaveUp, carrierId);
    }

    /// <summary>
    /// Resolves an active juke, spin, stiff-arm or truck against one tackle attempt with one seeded draw. Returns
    /// true when the move defeats the attempt. A failed move costs balance and the attempt proceeds against the
    /// weakened carrier, so a mistimed or wrong-angle move stays punishable.
    /// </summary>
    private bool ResolveCarrierMove(in ContactBody tackler, ref ContactBody carrier, TackleEligibility eligibility, bool diving,
        PlayerSnapshot[] finalized, ContactStatus[] statuses, float[] balances, List<SimulationEvent> events,
        SimulationTick tick, ref SplitMix64 rng, ref ContactDiagnostics diagnostics)
    {
        ContactActionKind kind = _move.Kind;
        float chance = CarrierMoves.CounterChance(kind, carrier, tackler, eligibility.ApproachAngleRadians,
            (int)(tick.Value - _move.StartTick), (int)(_move.EndTick - _move.StartTick), diving);
        double roll = rng.NextUnitInterval(DrawSite.CarrierMoveCounter, carrier.Player.Value);
        int carrierSlot = carrier.Slot;
        bool power = kind is ContactActionKind.StiffArm or ContactActionKind.Truck;
        if (roll < chance)
        {
            statuses[tackler.Slot] = ContactStatus.Stumbled;
            balances[tackler.Slot] = Math.Clamp(balances[tackler.Slot] - (power ? 0.55f : 0.4f), 0, 1);
            balances[carrierSlot] = Math.Clamp(balances[carrierSlot] - (kind == ContactActionKind.Truck ? 0.12f : 0.04f), 0, 1);
            float keep = kind switch { ContactActionKind.Truck => 0.85f, ContactActionKind.StiffArm => 0.93f, _ => 1f };
            finalized[carrierSlot] = WithPose(finalized[carrierSlot], finalized[carrierSlot].PositionMeters,
                finalized[carrierSlot].VelocityMetersPerSecond * keep);
            Add(events, tick, power ? SimulationEventKind.TackleBroken : SimulationEventKind.TackleMissed,
                power ? carrier.Player : tackler.Player);
            diagnostics = diagnostics with
            {
                LastTackler = tackler.Player,
                LastTackleOutcome = power ? TackleOutcome.BrokenByCarrier : TackleOutcome.Missed,
                LastTackleReason = power ? TackleReason.CarrierStrength : TackleReason.PoorAngle
            };
            _move = _move with { Outcome = power ? CarrierMoveOutcome.Broke : CarrierMoveOutcome.Evaded };
            if (skilledMovement)
            {
                // He is through; the next move has to wait only for his feet.
                _move = _move with { EndTick = tick.Value + CarrierMoves.Ticks(ChainSeconds, rate) };
                if (power)
                {
                    ShoveTackler(kind, tackler, carrier, finalized);
                }
            }

            return true;
        }

        balances[carrierSlot] = Math.Clamp(balances[carrierSlot] - CarrierMoves.Tuning(kind).FailBalancePenalty, 0, 1);
        if (balances[carrierSlot] < ContactImpairedBalance && statuses[carrierSlot] == ContactStatus.Open)
        {
            statuses[carrierSlot] = ContactStatus.Stumbled;
        }

        finalized[carrierSlot] = WithPose(finalized[carrierSlot], finalized[carrierSlot].PositionMeters,
            finalized[carrierSlot].VelocityMetersPerSecond * (kind == ContactActionKind.Hurdle ? 0.55f : 0.85f));
        Add(events, tick, SimulationEventKind.CarrierMoveFailed, carrier.Player);
        _move = _move with { Outcome = CarrierMoveOutcome.Failed };
        carrier = LiveBody(carrierSlot, finalized, statuses, balances);
        return false;
    }

    /// <summary>
    /// What a won stiff-arm or truck does to the man who came for it: the hand turns him aside, the shoulder carries him
    /// back with it, and one that hits hard enough for his weight and stance puts him on the ground.
    /// </summary>
    private void ShoveTackler(ContactActionKind kind, in ContactBody tackler, in ContactBody carrier, PlayerSnapshot[] finalized)
    {
        Vector3 toTackler = (tackler.PositionMeters - carrier.PositionMeters) with { Z = 0 };
        float gap = toTackler.Length();
        Vector3 away = gap > 1e-4f ? toTackler / gap : Vector3.Zero;
        Vector3 velocity = kind == ContactActionKind.Truck
            ? carrier.VelocityMetersPerSecond * 0.55f + tackler.VelocityMetersPerSecond * 0.15f
            : tackler.VelocityMetersPerSecond * 0.60f + away * 1.5f;
        finalized[tackler.Slot] = WithPose(finalized[tackler.Slot], finalized[tackler.Slot].PositionMeters, velocity);
        if (kind == ContactActionKind.Truck && scrimmage.HasValue && _defenderFlags[tackler.Slot] &&
            Blocking.Floors(carrier, tackler, Vector3.Dot(carrier.VelocityMetersPerSecond, away), tackler.Balance,
                EngagementLeverage.Neutral))
        {
            _flooredThisTick |= 1u << tackler.Slot;
            _knockback[tackler.Slot] = velocity;
        }
    }

    private CarrierMoveSnapshot? CarrierMoveProjection(BallSnapshot ball, ContactDiagnostics diagnostics,
        ContactStatus[] statuses, float[] balances, float[] stamina, PlayerSnapshot[] players, SimulationTick tick)
    {
        if (ball.Owner is not { } holder || ball.Phase is not (BallPhase.Possessed or BallPhase.Preparing))
        {
            return null;
        }

        int slot = SlotOf(holder);
        Vector3 run = players[slot].VelocityMetersPerSecond;
        float speed = new Vector2(run.X, run.Y).Length();
        CarrierMoveAvailability available = diagnostics.RepState == ContactRepState.Live &&
            ball.Phase == BallPhase.Possessed
            ? CarrierMoves.Available(slot, SlideEligible(slot), statuses[slot], balances[slot], stamina[slot], _move,
                tick.Value + 1, skilledMovement, speed)
            : CarrierMoveAvailability.None;
        bool own = _move.Slot == slot && _move.Kind != ContactActionKind.None;
        return new CarrierMoveSnapshot(holder,
            own ? _move.Kind : ContactActionKind.None,
            own ? _move.Outcome : CarrierMoveOutcome.None,
            own ? new SimulationTick(_move.StartTick) : default,
            stamina[slot], available, own ? _move.Side : 0);
    }

    private static bool IsOutsideField(Vector3 position, Vector2 field) =>
        MathF.Abs(position.X) >= field.X || MathF.Abs(position.Y) >= field.Y;

    private bool CrossedGoalInBounds(PlayerSnapshot before, PlayerSnapshot after)
    {
        int direction = after.TeamId.Value == 1 ? scrimmage!.Value.AttackSign : -scrimmage!.Value.AttackSign;
        float goal = (float)FieldDimensions.Reference.GoalLineXMeters;
        float previousX = before.PositionMeters.X * direction;
        float currentX = after.PositionMeters.X * direction;
        if (currentX < goal)
        {
            return false;
        }

        float fraction = previousX >= goal ? 0 : (goal - previousX) / (currentX - previousX);
        float y = before.PositionMeters.Y + fraction * (after.PositionMeters.Y - before.PositionMeters.Y);
        return MathF.Abs(y) < fieldBounds!.Value.Y;
    }

    private void BuildBodies(PlayerSnapshot[] players, ContactStatus[] statuses, float[] balances)
    {
        for (int slot = 0; slot < roster.Length; slot++)
        {
            _bodies[slot] = ContactBody.Create(slot, players[slot], roster[slot].PhysicalProperties,
                _attributes[slot], statuses[slot], balances[slot]);
        }
    }

    private ContactBody LiveBody(int slot, PlayerSnapshot[] players, ContactStatus[] statuses, float[] balances) =>
        ContactBody.Create(slot, players[slot], roster[slot].PhysicalProperties, _attributes[slot],
            statuses[slot], balances[slot]);

    /// <summary>
    /// Expires engagements and wraps whose committed pair has separated beyond contact reach, emitting the
    /// matching end fact and opening both statuses. Expired pairs enter the same re-engagement cooldown as shed
    /// pairs, so a separation cannot churn back into contact on the next manifold.
    /// </summary>
    private void ExpireSeparated(List<EngagementState> engagements, List<ReengageCooldown> cooldowns, List<WrapState> wraps,
        PlayerSnapshot[] players, ContactStatus[] statuses, List<SimulationEvent> events, SimulationTick tick)
    {
        int write = 0;
        for (int i = 0; i < engagements.Count; i++)
        {
            EngagementState engagement = engagements[i];
            float reach = _attributes[engagement.BlockerSlot].CollisionRadiusMeters +
                _attributes[engagement.DefenderSlot].CollisionRadiusMeters + Blocking.EngagementReachMeters;
            float gap = Vector3.Distance(players[engagement.BlockerSlot].PositionMeters,
                players[engagement.DefenderSlot].PositionMeters);
            PredicateMargins.Observe(MarginSite.BlockEngagementReach,
                roster[engagement.DefenderSlot].Pose.PlayerId.Value, gap, reach);
            if (gap > reach)
            {
                SetCooldown(cooldowns, engagement.BlockerSlot, engagement.DefenderSlot, tick.Value + ReEngageCooldownTicks);
                if (statuses[engagement.BlockerSlot] != ContactStatus.Downed)
                {
                    statuses[engagement.BlockerSlot] = ContactStatus.Open;
                }

                if (statuses[engagement.DefenderSlot] != ContactStatus.Downed)
                {
                    statuses[engagement.DefenderSlot] = ContactStatus.Open;
                }

                Add(events, tick, SimulationEventKind.EngagementEnded,
                    roster[engagement.DefenderSlot].Pose.PlayerId);
                continue;
            }

            engagements[write++] = engagement;
        }

        engagements.RemoveRange(write, engagements.Count - write);

        int wrapWrite = 0;
        for (int i = 0; i < wraps.Count; i++)
        {
            WrapState wrap = wraps[i];
            float reach = _attributes[wrap.TacklerSlot].TackleReachMeters +
                _attributes[wrap.TacklerSlot].CollisionRadiusMeters +
                _attributes[wrap.CarrierSlot].CollisionRadiusMeters + 0.55f;
            float separation = Vector3.Distance(players[wrap.TacklerSlot].PositionMeters,
                players[wrap.CarrierSlot].PositionMeters);
            PredicateMargins.Observe(MarginSite.WrapReach, players[wrap.TacklerSlot].PlayerId.Value, separation, reach);
            if (separation > reach)
            {
                if (statuses[wrap.TacklerSlot] != ContactStatus.Downed)
                {
                    statuses[wrap.TacklerSlot] = ContactStatus.Open;
                }

                if (statuses[wrap.CarrierSlot] != ContactStatus.Downed)
                {
                    statuses[wrap.CarrierSlot] = ContactStatus.Open;
                }

                Add(events, tick, SimulationEventKind.TackleBroken, roster[wrap.CarrierSlot].Pose.PlayerId);
                continue;
            }

            wraps[wrapWrite++] = wrap;
        }

        wraps.RemoveRange(wrapWrite, wraps.Count - wrapWrite);
    }

    private bool ResolveEngagement(int firstSlot, int secondSlot, List<EngagementState> engagements,
        List<ReengageCooldown> cooldowns, ReadOnlySpan<ContactIntent> intents, PlayerSnapshot[] players,
        ContactStatus[] statuses, float[] balances, List<SimulationEvent> events, SimulationTick tick, ref SplitMix64 rng,
        PlayDefenseInputs defenseInputs, PlayerId? ballOwner)
    {
        int index = IndexOfEngagement(engagements, firstSlot, secondSlot);
        if (index < 0)
        {
            return false;
        }

        EngagementState engagement = engagements[index];
        if (Losing(engagement.BlockerSlot) || Losing(engagement.DefenderSlot))
        {
            return true;
        }

        ContactBody blocker = LiveBody(engagement.BlockerSlot, players, statuses, balances);
        ContactBody defender = LiveBody(engagement.DefenderSlot, players, statuses, balances);
        // Detect coordinated double-team when another active engagement also blocks this same defender.
        int activeOnDefender = 0;
        for (int i = 0; i < engagements.Count; i++)
        {
            if (engagements[i].DefenderSlot == engagement.DefenderSlot)
            {
                activeOnDefender++;
            }
        }

        bool doubleTeamed = activeOnDefender >= 2;

        // Engagement intents are normalized: the pair keeps contesting the engagement even when the
        // submitted intent is about something else (a recover attempt, a tackle command, or no input).
        // In 11v11 play mode, only explicit Shed intents attempt a pass-rush or run-fit disengage so
        // hand-fighting ticks sustain authentic pocket/blocking duration instead of shedding on neutral frames.
        ContactIntent blockerIntent = intents[engagement.BlockerSlot].Kind == ContactActionKind.Block &&
            intents[engagement.BlockerSlot].Target == defender.Player
            ? intents[engagement.BlockerSlot]
            : ContactIntent.Block(defender.Player, intents[engagement.BlockerSlot].Aggressiveness);
        ContactIntent defenderIntent = intents[engagement.DefenderSlot].Kind == ContactActionKind.Shed
            ? intents[engagement.DefenderSlot]
            : playOffense is not null
                ? default
                : ContactIntent.Shed(intents[engagement.DefenderSlot].Aggressiveness);
        float rushFatigueBonus = scrimmage.HasValue && playOffense?.Kind == PlayKind.Pass
            ? MathF.Min(doubleTeamed ? 0.08f : 0.21f,
                MathF.Max(0f, tick.Value - engagement.StartedTick.Value - 14) * (doubleTeamed ? 0.0008f : 0.0021f))
            : 0f;
        MoveIntent? manualRush = playOffense?.Kind == PlayKind.Pass && defenderIntent.Kind == ContactActionKind.Shed
            ? defenseInputs.ManualMove(engagement.DefenderSlot) : null;
        if (manualRush.HasValue)
        {
            int recoveryTicks = rate / 4;
            if (engagement.LastManualShedTick > 0 && tick.Value - engagement.LastManualShedTick < recoveryTicks)
            {
                defenderIntent = default;
            }
            else
            {
                engagement = engagement with { LastManualShedTick = tick.Value };
            }
        }

        BlockResult result = Blocking.Sustain(blocker, defender, engagement, blockerIntent, defenderIntent,
            _dt, ref rng, doubleTeamed, rushFatigueBonus, manualRush,
            (tick.Value - engagement.StartedTick.Value) * _dt);
        ApplyPair(result.BlockerDisplacementMeters, result.DefenderDisplacementMeters, players,
            result.BlockerStatus, result.DefenderStatus, statuses, balances,
            result.BlockerBalanceDelta, result.DefenderBalanceDelta, engagement.BlockerSlot, engagement.DefenderSlot);
        // Apply bounded engagement velocity damping/transfer so sustained blocks visibly compress pockets or drive DL.
        if (result.Engaged)
        {
            ApplyEngagementVelocityTransfer(players, engagement.BlockerSlot, engagement.DefenderSlot,
                result.BlockerDisplacementMeters, result.DefenderDisplacementMeters);
        }

        if (!result.Engaged && result.Shed && BeatsBlocker(engagement, blocker, defender, result, tick) is { } beaten)
        {
            engagements[index] = engagement with { Rush = result.Rush, RushSide = result.RushSide, Finish = beaten };
            statuses[engagement.BlockerSlot] = statuses[engagement.DefenderSlot] = ContactStatus.Engaged;
            return true;
        }

        if (!result.Engaged)
        {
            engagements.RemoveAt(index);
            SetCooldown(cooldowns, engagement.BlockerSlot, engagement.DefenderSlot, tick.Value + ReEngageCooldownTicks);
            Add(events, tick, result.Shed ? SimulationEventKind.BlockShed : SimulationEventKind.EngagementEnded,
                defender.Player);
            // The disengaged pair still resolves passively this tick so the bodies separate cleanly.
            return false;
        }

        bool restrained = scrimmage.HasValue && result.Leverage == EngagementLeverage.DefenderAdvantage &&
            intents[engagement.BlockerSlot].Kind == ContactActionKind.Block && defenderIntent.Kind == ContactActionKind.Shed &&
            RetainedOutsideFrame(blocker, defender, players[engagement.DefenderSlot]);
        engagements[index] = engagement with
        {
            Leverage = result.Leverage,
            Restrained = restrained,
            Rush = result.Rush,
            RushSide = result.RushSide,
            Finish = BeatsDefender(engagement, blocker, defender, blockerIntent, defenderIntent, result, doubleTeamed, ballOwner, tick)
        };
        if (!skilledMovement)
        {
            NoteFloored(blocker, defender, balances[engagement.DefenderSlot], result.Leverage, ballOwner, doubleTeamed);
        }

        return true;
    }

    private static bool RetainedOutsideFrame(ContactBody blocker, ContactBody defender, PlayerSnapshot after)
    {
        Vector3 relative = defender.PositionMeters - blocker.PositionMeters;
        float gap = relative.Length();
        if (gap < 0.35f || gap > 1.25f)
        {
            return false;
        }

        Vector3 axis = relative / gap;
        Vector3 facing = new((float)SimMath.Cos(blocker.HeadingRadians), (float)SimMath.Sin(blocker.HeadingRadians), 0);
        float escaping = Vector3.Dot(defender.VelocityMetersPerSecond - blocker.VelocityMetersPerSecond, axis);
        float braked = Vector3.Dot(defender.VelocityMetersPerSecond - after.VelocityMetersPerSecond, axis);
        return Vector3.Dot(facing, axis) < 0.35f && escaping > 0.15f && braked > 0.1f;
    }

    private void ApplyEngagementVelocityTransfer(PlayerSnapshot[] players, int blockerSlot, int defenderSlot,
        Vector3 blockerDisp, Vector3 defenderDisp)
    {
        float invDt = 1f / _dt;
        PlayerSnapshot b = players[blockerSlot];
        PlayerSnapshot d = players[defenderSlot];
        Vector3 bTargetVel = Vector3.Lerp(b.VelocityMetersPerSecond, blockerDisp * invDt, 0.35f);
        Vector3 dTargetVel = Vector3.Lerp(d.VelocityMetersPerSecond, defenderDisp * invDt, 0.35f);
        players[blockerSlot] = new PlayerSnapshot(b.EntityId, b.PlayerId, b.TeamId, b.PositionMeters, bTargetVel, b.HeadingRadians);
        players[defenderSlot] = new PlayerSnapshot(d.EntityId, d.PlayerId, d.TeamId, d.PositionMeters, dTargetVel, d.HeadingRadians);
    }

    /// <summary>
    /// Establishes a new blocking engagement from an explicit Block intent whose manifold appeared this tick.
    /// Returns true when the engagement was created; the pair then skips passive resolution.
    /// </summary>
    private bool ResolveNewEngagement(ContactManifold manifold, List<EngagementState> engagements,
        List<ReengageCooldown> cooldowns, ReadOnlySpan<ContactIntent> intents, PlayerSnapshot[] players,
        ContactStatus[] statuses, float[] balances, List<SimulationEvent> events, SimulationTick tick, ref SplitMix64 rng,
        PlayerId? ballOwner)
    {
        ContactBody? blocker = BlockerWithIntent(manifold, intents);
        if (blocker is null || Losing(manifold.FirstSlot) || Losing(manifold.SecondSlot))
        {
            return false;
        }

        int defenderSlot = manifold.FirstSlot == blocker.Value.Slot ? manifold.SecondSlot : manifold.FirstSlot;
        // A just-shed pair stays disengaged through its cooldown instead of re-engaging the same tick.
        if (IsOnCooldown(cooldowns, blocker.Value.Slot, defenderSlot, tick.Value))
        {
            return false;
        }

        if (statuses[blocker.Value.Slot] == ContactStatus.Downed || statuses[defenderSlot] == ContactStatus.Downed)
        {
            return false;
        }

        ContactBody liveBlocker = LiveBody(blocker.Value.Slot, players, statuses, balances);
        ContactBody defender = LiveBody(defenderSlot, players, statuses, balances);
        if (intents[blocker.Value.Slot].Style == BlockStyle.Chip)
        {
            return Chip(liveBlocker, defender, cooldowns, players, balances, tick);
        }

        BlockResult result = Blocking.Engage(liveBlocker, defender, intents[blocker.Value.Slot], manifold,
            _dt, ref rng);
        ApplyPair(result.BlockerDisplacementMeters, result.DefenderDisplacementMeters, players,
            result.BlockerStatus, result.DefenderStatus, statuses, balances,
            result.BlockerBalanceDelta, result.DefenderBalanceDelta, liveBlocker.Slot, defender.Slot);
        engagements.Add(new EngagementState(liveBlocker.Slot, defender.Slot, tick, result.Leverage));
        Add(events, tick, SimulationEventKind.ContactEngaged, liveBlocker.Player);
        if (skilledMovement)
        {
            engagements[^1] = engagements[^1] with { Finish = RunsThrough(liveBlocker, defender, balances[defenderSlot], result.Leverage, ballOwner, tick, tick) };
            return true;
        }

        NoteFloored(liveBlocker, defender, balances[defenderSlot], result.Leverage, ballOwner);
        return true;
    }

    private static void PruneExpiredCooldowns(List<ReengageCooldown> cooldowns, long tick)
    {
        for (int i = cooldowns.Count - 1; i >= 0; i--)
        {
            if (tick >= cooldowns[i].UntilTick)
            {
                cooldowns.RemoveAt(i);
            }
        }
    }

    private static bool IsOnCooldown(List<ReengageCooldown> cooldowns, int blockerSlot, int defenderSlot, long tick)
    {
        for (int i = 0; i < cooldowns.Count; i++)
        {
            if (cooldowns[i].BlockerSlot == blockerSlot && cooldowns[i].DefenderSlot == defenderSlot &&
                tick < cooldowns[i].UntilTick)
            {
                return true;
            }
        }

        return false;
    }

    private static void SetCooldown(List<ReengageCooldown> cooldowns, int blockerSlot, int defenderSlot, long untilTick)
    {
        for (int i = 0; i < cooldowns.Count; i++)
        {
            if (cooldowns[i].BlockerSlot == blockerSlot && cooldowns[i].DefenderSlot == defenderSlot)
            {
                cooldowns[i] = new ReengageCooldown(blockerSlot, defenderSlot, untilTick);
                return;
            }
        }

        cooldowns.Add(new ReengageCooldown(blockerSlot, defenderSlot, untilTick));
    }

    private ContactBody? BlockerWithIntent(ContactManifold manifold, ReadOnlySpan<ContactIntent> intents)
    {
        if (intents[manifold.FirstSlot].Kind == ContactActionKind.Block &&
            intents[manifold.FirstSlot].Target == _bodies[manifold.SecondSlot].Player)
        {
            return _bodies[manifold.FirstSlot];
        }

        if (intents[manifold.SecondSlot].Kind == ContactActionKind.Block &&
            intents[manifold.SecondSlot].Target == _bodies[manifold.FirstSlot].Player)
        {
            return _bodies[manifold.SecondSlot];
        }

        return null;
    }

    /// <summary>
    /// Resolves a wrap or tackle attempt for one manifold. Returns true only when the pair became or stayed a
    /// sustained wrap; every other outcome falls through to the passive solver so the bodies separate.
    /// </summary>
    private bool ResolveWrapOrAttempt(ContactManifold manifold, ContactState state,
        ReadOnlySpan<ContactIntent> intents, List<WrapState> wraps, PlayerSnapshot[] finalized,
        ContactStatus[] statuses, float[] balances, List<SimulationEvent> events, SimulationTick tick,
        ref SplitMix64 rng, ref ContactDiagnostics diagnostics, PlayDefenseInputs defenseInputs)
    {
        if (state.Ball.Owner is not { } owner)
        {
            return false;
        }

        int carrierSlot = owner.Value - 1;
        if (manifold.FirstSlot != carrierSlot && manifold.SecondSlot != carrierSlot ||
            Losing(manifold.FirstSlot) || Losing(manifold.SecondSlot))
        {
            // Tackles resolve only against the carrier; other contacts are passive or blocking.
            return false;
        }

        if (statuses[carrierSlot] == ContactStatus.Downed)
        {
            // A downed carrier stays down; later simultaneous contacts cannot revive or re-resolve him.
            return true;
        }

        ContactBody carrier = LiveBody(carrierSlot, finalized, statuses, balances);
        bool openFieldTackle = IsOpenFieldTackle(state, carrierSlot, finalized[carrierSlot].PositionMeters);
        int existing = IndexOfCarrierWrap(wraps, carrierSlot);
        if (existing >= 0 && (wraps[existing].TacklerSlot == manifold.FirstSlot ||
                wraps[existing].TacklerSlot == manifold.SecondSlot))
        {
            WrapState wrap = wraps[existing];
            ContactBody tackler = LiveBody(wrap.TacklerSlot, finalized, statuses, balances);
            TackleResult result = Tackling.Sustain(tackler, carrier, wrap, _dt, ref rng,
                openFieldMode: openFieldTackle);
            ApplyPair(result.TacklerDisplacementMeters, result.CarrierDisplacementMeters, finalized,
                result.TacklerStatus, result.CarrierStatus, statuses, balances,
                result.TacklerBalanceDelta, result.CarrierBalanceDelta, wrap.TacklerSlot, carrierSlot);
            diagnostics = diagnostics with
            {
                LastTackler = tackler.Player,
                LastTackleOutcome = result.Outcome,
                LastTackleReason = result.Reason
            };
            WrapState advanced = Tackling.AdvanceWrap(tackler, carrier, wrap, result, _dt);
            if (result.Outcome is TackleOutcome.Completed or TackleOutcome.Assisted)
            {
                wraps.RemoveAt(existing);
                return true;
            }

            if (result.Outcome == TackleOutcome.BrokenByCarrier)
            {
                Add(events, tick, SimulationEventKind.TackleBroken, carrier.Player);
                wraps.RemoveAt(existing);
                return false;
            }

            if (advanced == default)
            {
                wraps.RemoveAt(existing);
                return false;
            }

            wraps[existing] = advanced;
            if (result.Outcome == TackleOutcome.DraggingCarrier)
            {
                ApplyDragBleed(finalized, carrierSlot,
                    Tackling.DraggingCarrierSpeedBleedMetersPerSecond(carrier, advanced, _dt));
            }

            return true;
        }

        ContactBody? attemptTackler = TacklerWithIntent(manifold, intents, carrierSlot);
        if (attemptTackler is null)
        {
            return false;
        }

        attemptTackler = LiveBody(attemptTackler.Value.Slot, finalized, statuses, balances);
        ContactIntent tackle = intents[attemptTackler.Value.Slot];
        bool dive = IsDive(tackle, attemptTackler.Value.Slot, attemptTackler.Value.VelocityMetersPerSecond, defenseInputs);
        TackleEligibility eligibility = Tackling.Check(attemptTackler.Value, carrier, tackle,
            manifoldThisTick: true, _dt, allowChaseTackle: openFieldTackle);
        diagnostics = diagnostics with
        {
            LastClosingSpeedMetersPerSecond = eligibility.ClosingSpeedMetersPerSecond,
            LastTackleReason = eligibility.Reason
        };
        if (!eligibility.Eligible)
        {
            // No valid attempt this tick; the pair still collides passively.
            return false;
        }

        Add(events, tick, SimulationEventKind.TackleAttempted, attemptTackler.Value.Player);
        if (_move.IsActive && _move.Slot == carrierSlot && _move.Kind is ContactActionKind.Juke or
                ContactActionKind.Spin or ContactActionKind.StiffArm or ContactActionKind.Truck or ContactActionKind.Hurdle &&
            ResolveCarrierMove(attemptTackler.Value, ref carrier, eligibility, dive, finalized, statuses, balances,
                events, tick, ref rng, ref diagnostics))
        {
            // The move beat the attempt; the pair separates passively this tick.
            return false;
        }

        TackleResult attempt = Tackling.Attempt(attemptTackler.Value, carrier, tackle,
            manifold, existing >= 0 ? wraps[existing] : default, _dt, ref rng,
            openFieldMode: openFieldTackle, dive: dive);
        ApplyPair(attempt.TacklerDisplacementMeters, attempt.CarrierDisplacementMeters, finalized,
            attempt.TacklerStatus, attempt.CarrierStatus, statuses, balances,
            attempt.TacklerBalanceDelta, attempt.CarrierBalanceDelta, attemptTackler.Value.Slot, carrierSlot);
        diagnostics = diagnostics with
        {
            LastTackler = attemptTackler.Value.Player,
            LastTackleOutcome = attempt.Outcome,
            LastTackleReason = attempt.Reason,
            LastClosingSpeedMetersPerSecond = eligibility.ClosingSpeedMetersPerSecond
        };
        if (attempt.WrapEstablished)
        {
            WrapState established = Tackling.EstablishWrap(attemptTackler.Value, carrier, manifold, tick);
            if (dive)
            {
                established = established with { GripTension = established.GripTension * 0.75f };
            }
            if (existing >= 0)
            {
                // A second simultaneous valid wrap finishes the gang tackle.
                wraps.RemoveAt(existing);
            }

            wraps.Add(established);
            if (attempt.Outcome == TackleOutcome.DraggingCarrier)
            {
                ApplyDragBleed(finalized, carrierSlot,
                    Tackling.DraggingCarrierSpeedBleedMetersPerSecond(carrier, established, _dt));
            }

            return true;
        }

        switch (attempt.Outcome)
        {
            case TackleOutcome.Missed:
                Add(events, tick, SimulationEventKind.TackleMissed, attemptTackler.Value.Player);
                if (skilledMovement && carrierSlot == 0)
                {
                    // A rusher who misses the passer has thrown himself at him: he is by him, and 0.4 s from another try.
                    int beaten = attemptTackler.Value.Slot;
                    statuses[beaten] = ContactStatus.Stumbled;
                    balances[beaten] = MathF.Min(balances[beaten], StumbleRecoveryBalance - 24 * BalanceRecoveryPerTick);
                }

                break;
            case TackleOutcome.BrokenByCarrier:
                Add(events, tick, SimulationEventKind.TackleBroken, carrier.Player);
                break;
        }

        if (existing >= 0 && attempt.CarrierStatus == ContactStatus.Downed)
        {
            wraps.RemoveAt(existing);
        }

        // A failed attempt leaves no sustained contact; the pair separates passively this tick.
        return false;
    }

    /// <summary>
    /// In full-field exhibition play, defenders can wrap and bring down a ball carrier within physical arm's reach
    /// (~0.70 * TackleReachMeters beyond combined torso radii) even when torso discs have not yet overlapped.
    /// Evaluates eligible defenders in canonical slot order, skipping pairs already processed via disc manifolds.
    /// </summary>
    private void ResolveFullFieldReachTackles(ContactState state, ReadOnlySpan<ContactIntent> intents,
        List<WrapState> wraps, PlayerSnapshot[] finalized, ContactStatus[] statuses, float[] balances,
        List<SimulationEvent> events, SimulationTick tick, ref SplitMix64 rng, ref ContactDiagnostics diagnostics,
        int manifoldCount, PlayDefenseInputs defenseInputs,
        ref float carrierIntensity, ref ContactBody carrierContact, ref bool carrierContactExists)
    {
        if (state.Ball.Owner is not { } owner)
        {
            return;
        }

        int carrierSlot = owner.Value - 1;
        if (carrierSlot < 0 || carrierSlot >= roster.Length || statuses[carrierSlot] == ContactStatus.Downed)
        {
            return;
        }

        // Reach tackles apply in open space past the line of scrimmage, on post-catch YAC, or on pass-play QB sacks;
        // inside the tackle box on designed runs, true torso collision manifolds govern gap runs.
        if (!IsOpenFieldTackle(state, carrierSlot, finalized[carrierSlot].PositionMeters))
        {
            return;
        }

        TeamId carrierTeam = roster[carrierSlot].Pose.TeamId;
        for (int slot = 0; slot < roster.Length; slot++)
        {
            if (statuses[carrierSlot] == ContactStatus.Downed)
            {
                return;
            }

            if (slot == carrierSlot || roster[slot].Pose.TeamId == carrierTeam ||
                intents[slot].Kind != ContactActionKind.Tackle ||
                statuses[slot] is ContactStatus.Downed or ContactStatus.Stumbled or ContactStatus.Engaged or
                    ContactStatus.Floored || Losing(slot))
            {
                continue;
            }

            if (HasManifold(slot, carrierSlot, manifoldCount))
            {
                continue;
            }

            Vector2 toCarrier = new(
                finalized[carrierSlot].PositionMeters.X - finalized[slot].PositionMeters.X,
                finalized[carrierSlot].PositionMeters.Y - finalized[slot].PositionMeters.Y);
            float separation = toCarrier.Length();
            float reachFactor = state.BallCaughtFromPass ? 0.72f : 0.62f;
            if (IsDive(intents[slot], slot, finalized[slot].VelocityMetersPerSecond, defenseInputs))
            {
                reachFactor += 0.28f;
            }

            float armReach = _attributes[slot].CollisionRadiusMeters +
                _attributes[carrierSlot].CollisionRadiusMeters +
                _attributes[slot].TackleReachMeters * reachFactor;
            PredicateMargins.Observe(MarginSite.TackleReach, roster[slot].Pose.PlayerId.Value, separation, armReach);
            if (separation > armReach)
            {
                continue;
            }

            Vector2 normal = separation > 1e-4f ? toCarrier / separation : Vector2.UnitX;
            int firstSlot = slot < carrierSlot ? slot : carrierSlot;
            int secondSlot = slot < carrierSlot ? carrierSlot : slot;
            Vector2 canonicalNormal = firstSlot == slot ? normal : -normal;
            Vector2 vFirst = new(finalized[firstSlot].VelocityMetersPerSecond.X,
                finalized[firstSlot].VelocityMetersPerSecond.Y);
            Vector2 vSecond = new(finalized[secondSlot].VelocityMetersPerSecond.X,
                finalized[secondSlot].VelocityMetersPerSecond.Y);
            float closing = MathF.Max(0f, Vector2.Dot(vFirst - vSecond, canonicalNormal));
            var reachManifold = new ContactManifold(firstSlot, secondSlot, 1f, canonicalNormal, 0f, closing);
            bool sustained = ResolveWrapOrAttempt(reachManifold, state, intents, wraps, finalized, statuses, balances,
                events, tick, ref rng, ref diagnostics, defenseInputs);
            // D-058(d): carry reach-only downing contact (and throw-disrupting wraps during Preparing) into
            // possession arbitration so strip-first covers reach-only downs and reach strip-sacks without
            // rolling non-downing CollisionStrip checks on every tick of an arm-reach drag.
            bool reachDown = statuses[carrierSlot] == ContactStatus.Downed;
            bool reachPreparingWrap = state.Ball.Phase == BallPhase.Preparing && sustained;
            if (reachDown || reachPreparingWrap)
            {
                ContactBody contact = _bodies[slot];
                float intensity = ContactIntensity(_bodies[carrierSlot], contact, closing);
                if (intents[carrierSlot].Kind == ContactActionKind.ProtectBall)
                {
                    intensity *= ProtectBallIntensityScale;
                }

                if (intensity > carrierIntensity)
                {
                    carrierIntensity = intensity;
                    carrierContact = contact;
                    carrierContactExists = true;
                }
            }
        }
    }

    private bool HasManifold(int firstSlot, int secondSlot, int count)
    {
        int low = Math.Min(firstSlot, secondSlot);
        int high = Math.Max(firstSlot, secondSlot);
        for (int i = 0; i < count; i++)
        {
            if (_manifolds[i].FirstSlot == low && _manifolds[i].SecondSlot == high)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsDive(ContactIntent intent, int slot, Vector3 velocity, PlayDefenseInputs defenseInputs) =>
        intent.Aggressiveness is >= 0.20f and < 0.5f &&
        defenseInputs.ManualMove(slot) is { Sprint: true } &&
        velocity.LengthSquared() >= 16f;

    private bool IsOpenFieldTackle(ContactState state, int carrierSlot, Vector3 carrierPosition)
    {
        if (scrimmage is not { } frame)
        {
            return false;
        }

        if (state.BallCaughtFromPass)
        {
            return true;
        }

        if (playOffense?.Kind == PlayKind.Pass && carrierSlot == QuarterbackSlot)
        {
            return true;
        }

        float advanceMeters = (carrierPosition.X - frame.LineOfScrimmage) * frame.AttackSign;
        return advanceMeters >= 6.0f;
    }

    private ContactBody? TacklerWithIntent(ContactManifold manifold, ReadOnlySpan<ContactIntent> intents,
        int carrierSlot)
    {
        if (manifold.FirstSlot != carrierSlot && intents[manifold.FirstSlot].Kind == ContactActionKind.Tackle)
        {
            return _bodies[manifold.FirstSlot];
        }

        if (manifold.SecondSlot != carrierSlot && intents[manifold.SecondSlot].Kind == ContactActionKind.Tackle)
        {
            return _bodies[manifold.SecondSlot];
        }

        return null;
    }

    private BallAdvance AdvanceBall(ContactState state, MatchSnapshot previous, PlayerSnapshot[] players,
        ContactStatus[] statuses, float[] balances, BallIntent action, ReadOnlySpan<ContactIntent> intents,
        List<SimulationEvent> events, SimulationTick tick, float carrierIntensity, ContactBody? carrierContact,
        ref SplitMix64 rng, ref ContactDiagnostics diagnostics, bool repEnded, PlayDefenseInputs defenseInputs,
        bool quarterbackCrossedLineOfScrimmage, bool forwardPassThrown)
    {
        BallSnapshot ball = state.Ball;
        PassDiagnostics passDiag = state.PassDiag;
        bool caughtFromPass = state.BallCaughtFromPass;
        int tipSlot = state.TipCooldownPlayerSlot;
        long tipUntil = state.TipCooldownUntilTick;
        int ownerSlot = ball.Owner is { } owner ? owner.Value - 1 : -1;

        switch (ball.Phase)
        {
            case BallPhase.Possessed when !repEnded && _pitches && action.Kind == BallActionKind.Handoff && ValidHandoff(action):
                {
                    // On a toss or a speed option the ball goes to the back through the air.
                    int backSlot = SlotOf(action.Receiver!.Value);
                    ball = Possession.Attach(ball, players[ownerSlot], roster[ownerSlot].PhysicalProperties.HeightMeters, ball.Phase);
                    if (ownerSlot != QuarterbackSlot || statuses[ownerSlot] != ContactStatus.Open || tick.Value < snapReadyTick ||
                        statuses[backSlot] is ContactStatus.Downed or ContactStatus.Floored ||
                        !BallExchange.CanPitch(players[ownerSlot], players[backSlot], scrimmage?.AttackSign ?? 1))
                    {
                        return new BallAdvance(ball, state.Pending, state.Deadline, passDiag, caughtFromPass, tipSlot, tipUntil, false);
                    }

                    Add(events, tick, SimulationEventKind.PitchStarted, ball.Owner!.Value);
                    return new BallAdvance(ball with { Phase = BallPhase.Preparing }, action,
                        checked(tick.Value + BallExchange.PitchTicks), passDiag, caughtFromPass, -1, -1, false);
                }

            case BallPhase.Possessed when !repEnded && statuses[ownerSlot] != ContactStatus.Downed &&
                action.Kind == BallActionKind.Handoff && ValidHandoff(action):
                {
                    int targetSlot = action.Receiver!.Value.Value - 1;
                    float dist = Vector3.Distance(players[ownerSlot].PositionMeters, players[targetSlot].PositionMeters);
                    float reach = playOffense is not null && OffenseCoordination.HandoffSlot(playOffense) > 0
                        ? OffenseCoordination.HandoffReachMeters : HandoffReachMeters;
                    if (dist <= reach && statuses[targetSlot] != ContactStatus.Downed)
                    {
                        if (skilledMovement && playOffense is not null && Muffed(players, statuses, ownerSlot, targetSlot, ref rng))
                        {
                            return DropExchange(ball, players, ownerSlot, targetSlot, events, tick, ref rng, ref diagnostics, passDiag);
                        }

                        Add(events, tick, SimulationEventKind.PossessionReleased, ball.Owner!.Value);
                        Add(events, tick, SimulationEventKind.HandoffCompleted, action.Receiver.Value);
                        Add(events, tick, SimulationEventKind.PossessionAcquired, action.Receiver.Value);
                        BallSnapshot handed = Possession.Attach(ball with { Phase = BallPhase.Loose, Owner = null },
                            players[targetSlot], roster[targetSlot].PhysicalProperties.HeightMeters, BallPhase.Possessed);
                        return new BallAdvance(handed, default, 0, passDiag, BallCaughtFromPass: false,
                            -1, -1, ResetAttemptAnchor: true);
                    }

                    return new BallAdvance(
                        Possession.Attach(ball, players[ownerSlot], roster[ownerSlot].PhysicalProperties.HeightMeters, ball.Phase),
                        state.Pending, state.Deadline, passDiag, caughtFromPass, tipSlot, tipUntil, false);
                }

            case BallPhase.Possessed when !repEnded && statuses[ownerSlot] != ContactStatus.Downed &&
                action.Kind == BallActionKind.Pass && ValidPass(action):
                ball = Possession.Attach(ball, players[ownerSlot],
                    roster[ownerSlot].PhysicalProperties.HeightMeters, BallPhase.Preparing);
                Add(events, tick, SimulationEventKind.PassPreparing, ball.Owner!.Value);
                passDiag = passDiag with { Target = action.Receiver, Style = action.Style };
                return new BallAdvance(ball, action, ReleaseTick(action, players, tick),
                    passDiag, caughtFromPass, -1, -1, false);
            case BallPhase.Possessed when skilledMovement && !repEnded && ownerSlot == QuarterbackSlot &&
                statuses[ownerSlot] is ContactStatus.Open && action.Kind == BallActionKind.PumpFake && tick.Value >= snapReadyTick:
                Add(events, tick, SimulationEventKind.PumpFaked, ball.Owner!.Value);
                return new BallAdvance(
                    Possession.Attach(ball, players[ownerSlot], roster[ownerSlot].PhysicalProperties.HeightMeters, BallPhase.Preparing),
                    action, checked(tick.Value + PocketPlay.PumpTicks), passDiag, caughtFromPass, -1, -1, false);
            case BallPhase.Possessed when !repEnded && statuses[ownerSlot] != ContactStatus.Downed &&
                ScriptedPassDue(state, tick):
                {
                    // The contested-passing drill throws on its own after a warmup when the quarterback is idle.
                    var scripted = new BallIntent(BallActionKind.Pass, new PlayerId(ContestedReceiverSlot + 1),
                        PassStyle.Touch);
                    ball = Possession.Attach(ball, players[ownerSlot],
                        roster[ownerSlot].PhysicalProperties.HeightMeters, BallPhase.Preparing);
                    Add(events, tick, SimulationEventKind.PassPreparing, ball.Owner!.Value);
                    passDiag = passDiag with { Target = scripted.Receiver, Style = scripted.Style };
                    return new BallAdvance(ball, scripted,
                        checked(tick.Value + Quarterback.PreparationTicks(_quarterback, rate)),
                        passDiag, caughtFromPass, -1, -1, false);
                }

            case BallPhase.Preparing when !repEnded &&
                (statuses[ownerSlot] == ContactStatus.Downed ||
                 (playOffense is not null && statuses[ownerSlot] == ContactStatus.Wrapped)):
                {
                    // D-058(d): evaluate a throw-hit strip before aborting the windup on a sack or wrap.
                    if (carrierContact is not null)
                    {
                        FumbleDecision throwStrip = Fumbles.EvaluateThrowHit(_bodies[ownerSlot], carrierIntensity, ref rng);
                        if (throwStrip.Fumbled)
                        {
                            Add(events, tick, SimulationEventKind.FumbleForced, ball.Owner!.Value);
                            Add(events, tick, SimulationEventKind.PossessionReleased, ball.Owner!.Value);
                            diagnostics = diagnostics with
                            {
                                LastFumbleCarrier = ball.Owner,
                                LastFumbleReason = throwStrip.Reason
                            };
                            return new BallAdvance(ball with
                            {
                                Phase = BallPhase.Loose,
                                Owner = null,
                                PositionMeters = throwStrip.ReleasePositionMeters,
                                VelocityMetersPerSecond = throwStrip.ReleaseVelocityMetersPerSecond,
                                AngularVelocityRadiansPerSecond = throwStrip.ReleaseAngularVelocityRadiansPerSecond
                            }, state.Pending, state.Deadline, passDiag, false, -1, -1, true);
                        }
                    }

                    if (state.Pending.Kind == BallActionKind.Handoff && statuses[ownerSlot] == ContactStatus.Wrapped)
                    {
                        // Grabbed with the pitch on its way: he gets rid of it as well as he can.
                        return Pitch(state, players, events, tick, ref rng, passDiag, 1f);
                    }

                    // Otherwise a tackler downing or wrapping the quarterback during the throwing windup disrupts
                    // the throw and returns possession to Possessed so the wrap/sack resolves normally.
                    return new BallAdvance(
                        Possession.Attach(ball, players[ownerSlot], roster[ownerSlot].PhysicalProperties.HeightMeters, BallPhase.Possessed),
                        default, 0, passDiag, caughtFromPass, tipSlot, tipUntil, false);
                }
            case BallPhase.Preparing when !repEnded && tick.Value >= state.Deadline && state.Pending.Kind == BallActionKind.Handoff:
                return Pitch(state, players, events, tick, ref rng, passDiag,
                    Math.Clamp((2.4f - NearestOpponent(players, ownerSlot)) / 1.6f, 0f, 1f));
            case BallPhase.Preparing when !repEnded && tick.Value >= state.Deadline:
                {
                    if (state.Pending.Kind == BallActionKind.PumpFake ||
                        !CanReleaseForwardPass(players[ownerSlot], quarterbackCrossedLineOfScrimmage, forwardPassThrown))
                    {
                        // D-058(b): recheck the crossing latch and final QB pose at release. Crossing during the
                        // windup cancels the pending pass and keeps the ball in the passer's hands.
                        return new BallAdvance(
                            Possession.Attach(ball, players[ownerSlot], roster[ownerSlot].PhysicalProperties.HeightMeters,
                                BallPhase.Possessed),
                            default, 0, passDiag, caughtFromPass, tipSlot, tipUntil, false);
                    }

                    BallSnapshot releasedBall = Release(state, players, events, tick, ref rng, carrierIntensity,
                        carrierContact, ref diagnostics, ref passDiag);
                    return new BallAdvance(releasedBall, state.Pending, state.Deadline, passDiag, false, -1, -1, false);
                }

            case BallPhase.Possessed or BallPhase.Preparing when !repEnded && carrierContact is not null:
                FumbleDecision fumble = ball.Phase == BallPhase.Preparing
                    ? Fumbles.EvaluateThrowHit(_bodies[ownerSlot], carrierIntensity, ref rng)
                    : Fumbles.EvaluateContact(_bodies[ownerSlot], carrierContact.Value, carrierIntensity,
                        statuses[ownerSlot] == ContactStatus.Downed, ref rng);
                if (fumble.Fumbled)
                {
                    Add(events, tick, SimulationEventKind.FumbleForced, ball.Owner!.Value);
                    Add(events, tick, SimulationEventKind.PossessionReleased, ball.Owner!.Value);
                    diagnostics = diagnostics with
                    {
                        LastFumbleCarrier = ball.Owner,
                        LastFumbleReason = fumble.Reason
                    };
                    return new BallAdvance(ball with
                    {
                        Phase = BallPhase.Loose,
                        Owner = null,
                        PositionMeters = fumble.ReleasePositionMeters,
                        VelocityMetersPerSecond = fumble.ReleaseVelocityMetersPerSecond,
                        AngularVelocityRadiansPerSecond = fumble.ReleaseAngularVelocityRadiansPerSecond
                    }, state.Pending, state.Deadline, passDiag, false, -1, -1, true);
                }

                return new BallAdvance(
                    Possession.Attach(ball, players[ownerSlot], roster[ownerSlot].PhysicalProperties.HeightMeters,
                        ball.Phase), state.Pending, state.Deadline, passDiag, caughtFromPass, tipSlot, tipUntil, false);
            case BallPhase.Possessed or BallPhase.Preparing:
                return new BallAdvance(
                    Possession.Attach(ball, players[ownerSlot], roster[ownerSlot].PhysicalProperties.HeightMeters,
                        ball.Phase), state.Pending, state.Deadline, passDiag, caughtFromPass, tipSlot, tipUntil, false);
            case BallPhase.InFlight:
                return AdvanceFlight(state, previous, players, statuses, balances, events, tick, ref rng,
                    ref diagnostics, passDiag, repEnded, defenseInputs);
            case BallPhase.Loose or BallPhase.Grounded:
                return AdvanceLoose(state, previous, players, statuses, balances, intents, events, tick, ref rng,
                    ref diagnostics, passDiag, tipSlot, tipUntil, repEnded);
            default:
                return new BallAdvance(ball, state.Pending, state.Deadline, passDiag, caughtFromPass, tipSlot, tipUntil, false);
        }
    }

    private static float NearestOpponent(PlayerSnapshot[] players, int slot)
    {
        float nearest = float.MaxValue;
        for (int other = 0; other < players.Length; other++)
        {
            if (players[other].TeamId != players[slot].TeamId)
            {
                nearest = MathF.Min(nearest, Vector3.Distance(players[other].PositionMeters, players[slot].PositionMeters));
            }
        }

        return nearest;
    }

    private static bool Muffed(PlayerSnapshot[] players, ContactStatus[] statuses, int owner, int target, ref SplitMix64 rng) =>
        rng.NextUnitInterval(DrawSite.BallExchange, target + 1) < BallExchange.MuffChance(
            MathF.Min(NearestOpponent(players, owner), NearestOpponent(players, target)),
            statuses[owner] == ContactStatus.Wrapped || statuses[target] == ContactStatus.Wrapped);

    /// <summary>The ball is on the ground between them: loose and anybody's.</summary>
    private BallAdvance DropExchange(BallSnapshot ball, PlayerSnapshot[] players, int owner, int target, List<SimulationEvent> events,
        SimulationTick tick, ref SplitMix64 rng, ref ContactDiagnostics diagnostics, PassDiagnostics passDiag)
    {
        Add(events, tick, SimulationEventKind.FumbleForced, ball.Owner!.Value);
        Add(events, tick, SimulationEventKind.PossessionReleased, ball.Owner.Value);
        diagnostics = diagnostics with { LastFumbleCarrier = ball.Owner, LastFumbleReason = FumbleReason.CollisionStrip };
        BallSnapshot held = Possession.Attach(ball, players[owner], roster[owner].PhysicalProperties.HeightMeters, BallPhase.Possessed);
        float wander = (float)rng.NextUnitInterval(DrawSite.BallExchange, owner + 1) - 0.5f;
        Vector3 going = players[target].VelocityMetersPerSecond * 0.45f;
        return new BallAdvance(held with
        {
            Phase = BallPhase.Loose,
            Owner = null,
            PositionMeters = (players[owner].PositionMeters * 0.35f + players[target].PositionMeters * 0.65f) with { Z = 1f },
            VelocityMetersPerSecond = new Vector3(going.X - going.Y * wander, going.Y + going.X * wander, 0.7f),
            AngularVelocityRadiansPerSecond = new Vector3(4f * wander, 7f, 3f)
        }, default, 0, passDiag, false, -1, -1, true);
    }

    private BallAdvance Pitch(ContactState state, PlayerSnapshot[] players, List<SimulationEvent> events, SimulationTick tick,
        ref SplitMix64 rng, PassDiagnostics passDiag, float pressure)
    {
        PlayerSnapshot passer = players[QuarterbackSlot];
        Vector3 origin = Possession.Hand(passer, roster[QuarterbackSlot].PhysicalProperties.HeightMeters);
        Vector3 velocity = BallExchange.PitchVelocity(origin, passer, players[SlotOf(state.Pending.Receiver!.Value)], pressure,
            scrimmage?.AttackSign ?? 1, ref rng, out Vector3 aim);
        Add(events, tick, SimulationEventKind.PossessionReleased, passer.PlayerId);
        return new BallAdvance(state.Ball with
        {
            Phase = BallPhase.InFlight,
            Owner = null,
            PositionMeters = origin,
            VelocityMetersPerSecond = velocity,
            Orientation = FootballPhysics.Align(new Vector3(-velocity.Y, velocity.X, 0f)),
            AngularVelocityRadiansPerSecond = Vector3.Normalize(new Vector3(-velocity.Y, velocity.X, 0f)) * 9f
        }, state.Pending, state.Deadline, passDiag with
        {
            Target = state.Pending.Receiver,
            AimMeters = aim,
            ReleasePositionMeters = origin,
            ReleaseVelocityMetersPerSecond = velocity,
            PredictedLandingMeters = aim,
            AimReachable = true,
            Outcome = PassOutcome.None
        }, false, -1, -1, false);
    }

    /// <summary>
    /// When a throw begun now leaves his hand. A played game has him get rid of a short one quicker and wind up for a
    /// long one, and he cannot start before he has the snap.
    /// </summary>
    private long ReleaseTick(BallIntent action, PlayerSnapshot[] players, SimulationTick tick)
    {
        int preparation = Quarterback.PreparationTicks(_quarterback, rate);
        if (!skilledMovement)
        {
            return checked(tick.Value + preparation);
        }

        Vector3 target = action.TargetMeters ?? players[SlotOf(action.Receiver!.Value)].PositionMeters;
        Vector3 from = players[QuarterbackSlot].PositionMeters;
        float range = Vector2.Distance(new Vector2(target.X, target.Y), new Vector2(from.X, from.Y));
        preparation += range < 9f && action.Style != PassStyle.Lob ? -2 : range > 32f ? 4 : 0;
        return checked(Math.Max(tick.Value, snapReadyTick) + Math.Max(6, preparation));
    }

    private bool CanReleaseForwardPass(PlayerSnapshot passer, bool quarterbackCrossedLineOfScrimmage,
        bool forwardPassThrown)
    {
        if (playOffense is null)
        {
            return true;
        }

        if (quarterbackCrossedLineOfScrimmage || forwardPassThrown)
        {
            return false;
        }

        float los = scrimmage?.LineOfScrimmage ?? 0f;
        int attackSign = scrimmage?.AttackSign ?? 1;
        float advance = (passer.PositionMeters.X - los) * attackSign;
        return advance <= ForwardPassEligibility.LineOfScrimmageCrossingEpsilonMeters;
    }

    private BallSnapshot Release(ContactState state, PlayerSnapshot[] players, List<SimulationEvent> events,
        SimulationTick tick, ref SplitMix64 rng, float carrierIntensity, ContactBody? carrierContact,
        ref ContactDiagnostics diagnostics, ref PassDiagnostics passDiag)
    {
        PlayerSnapshot quarterback = players[QuarterbackSlot];
        float height = roster[QuarterbackSlot].PhysicalProperties.HeightMeters;
        BallSnapshot ball = state.Ball;
        if (carrierContact is not null && carrierIntensity < Fumbles.ThrowHitEvaluationThreshold)
        {
            PredicateMargins.Observe(MarginSite.FumbleThrowHitIntensity, quarterback.PlayerId.Value,
                carrierIntensity, Fumbles.ThrowHitEvaluationThreshold);
        }
        if (carrierIntensity >= Fumbles.ThrowHitEvaluationThreshold && carrierContact is not null)
        {
            FumbleDecision strip = Fumbles.EvaluateThrowHit(_bodies[QuarterbackSlot], carrierIntensity, ref rng);
            if (strip.Fumbled)
            {
                Add(events, tick, SimulationEventKind.FumbleForced, quarterback.PlayerId);
                Add(events, tick, SimulationEventKind.PossessionReleased, quarterback.PlayerId);
                diagnostics = diagnostics with
                {
                    LastFumbleCarrier = quarterback.PlayerId,
                    LastFumbleReason = strip.Reason
                };
                return ball with
                {
                    Phase = BallPhase.Loose,
                    Owner = null,
                    PositionMeters = strip.ReleasePositionMeters,
                    VelocityMetersPerSecond = strip.ReleaseVelocityMetersPerSecond,
                    AngularVelocityRadiansPerSecond = strip.ReleaseAngularVelocityRadiansPerSecond
                };
            }
        }

        DiagnosticBall.BeginRelease();
        Vector3 origin = Possession.Hand(quarterback, height) + Vector3.UnitZ * (0.24f * height);
        int targetSlot = state.Pending.Receiver is { } targetId ? targetId.Value - 1 : -1;
        PlayerSnapshot? receiver = targetSlot >= 0 ? players[targetSlot] : null;
        Vector3 target = state.Pending.TargetMeters ?? receiver!.PositionMeters +
            Vector3.UnitZ * (roster[targetSlot].PhysicalProperties.HeightMeters * 0.72f);
        PlayerSnapshot? lead = receiver is not null && !state.Pending.TargetMeters.HasValue
            ? PredictRouteVelocity(receiver, targetSlot, state.RouteCursors[targetSlot], origin,
                state.Pending.Style, state.Pending.VelocityPreference)
            : null;
        float pressureFactor = 0f;
        if (scrimmage.HasValue)
        {
            float nearestRusherDist = float.MaxValue;
            for (int s = 0; s < players.Length; s++)
            {
                if (players[s].TeamId != quarterback.TeamId)
                {
                    float d = Vector2.Distance(
                        new(players[s].PositionMeters.X, players[s].PositionMeters.Y),
                        new(quarterback.PositionMeters.X, quarterback.PositionMeters.Y));
                    if (d < nearestRusherDist)
                    {
                        nearestRusherDist = d;
                    }
                }
            }

            pressureFactor = Math.Clamp(
                (ScrimmageCalibration.PressureOnsetMeters - nearestRusherDist) / ScrimmageCalibration.PressureRampMeters,
                0f, 1f);
        }

        ThrowPlan plan = Quarterback.Plan(quarterback, origin, lead, target,
            state.Pending.PlacementMeters, state.Pending.Style, state.Pending.VelocityPreference,
            _quarterback, _ball, bounds, _dt, ref rng,
            pressureFactor: pressureFactor,
            fullFieldDispersionScale: scrimmage.HasValue ? ScrimmageCalibration.ThrowDispersionScale : 1f);
        Quaternion orientation = FootballPhysics.Align(plan.Velocity);
        Vector3 spin = Vector3.Transform(Vector3.UnitX, orientation) * _ball.SpiralRadiansPerSecond;
        passDiag = passDiag with
        {
            Target = state.Pending.Receiver,
            Style = state.Pending.Style,
            AimMeters = plan.Aim,
            ReleasePositionMeters = origin,
            ReleaseVelocityMetersPerSecond = plan.Velocity,
            PredictedLandingMeters = plan.Landing,
            AimReachable = plan.Reachable,
            ClosestApproachMeters = -1f,
            Outcome = PassOutcome.None,
            Reason = CatchReason.None,
            CatchKind = CatchKind.None
        };
        Add(events, tick, SimulationEventKind.PossessionReleased, quarterback.PlayerId);
        Add(events, tick, SimulationEventKind.PassReleased, quarterback.PlayerId);
        DiagnosticBall.EndRelease();
        return ball with
        {
            Phase = BallPhase.InFlight,
            Owner = null,
            PositionMeters = origin,
            VelocityMetersPerSecond = plan.Velocity,
            Orientation = orientation,
            AngularVelocityRadiansPerSecond = spin
        };
    }

    private BallAdvance AdvanceFlight(ContactState state, MatchSnapshot previous, PlayerSnapshot[] players,
        ContactStatus[] statuses, float[] balances, List<SimulationEvent> events, SimulationTick tick,
        ref SplitMix64 rng, ref ContactDiagnostics diagnostics, PassDiagnostics passDiag, bool repEnded,
        PlayDefenseInputs defenseInputs)
    {
        BallSnapshot original = state.Ball;
        BallStep step = FootballPhysics.Step(original, _ball, fieldBounds ?? bounds, _dt);
        DiagnosticBall.ObserveStep(step.Ball);
        if (repEnded)
        {
            // The whistle suppresses further outcome mutations; the ball may still fall and roll visually.
            return new BallAdvance(step.Ball, state.Pending, state.Deadline, passDiag, false, -1, -1, false);
        }

        if (state.ReleasedTick >= 0)
        {
            passDiag = passDiag with
            {
                FlightSeconds = MathF.Max(0f, (tick.Value - state.ReleasedTick - 1) / (float)rate + step.SweepSeconds),
                ThrowDistanceMeters = Vector2.Distance(
                    new(passDiag.ReleasePositionMeters.X, passDiag.ReleasePositionMeters.Y),
                    new(step.SweepEnd.X, step.SweepEnd.Y))
            };
        }

        int exclude = tick.Value < state.TipCooldownUntilTick ? state.TipCooldownPlayerSlot : -1;
        int eligibleCount = PopulateCatchSweepParticipants(previous, players, statuses, balances, step, exclude,
            IsBackwardPass(passDiag) ? default : defenseInputs);
        ReadOnlySpan<ContactBody> prevParticipants = _previousCatchBodies.AsSpan(0, eligibleCount);
        ReadOnlySpan<ContactBody> participants = _catchBodies.AsSpan(0, eligibleCount);
        ReadOnlySpan<CatchAttributes> skills = _eligibleSkills.AsSpan(0, eligibleCount);

        UpdateClosestApproachDiagnostic(step, original.VelocityMetersPerSecond, prevParticipants, participants, skills,
            ref passDiag);

        int count = ContestedCatching.Collect(step.SweepStart, step.SweepEnd, original.VelocityMetersPerSecond,
            prevParticipants, participants, skills, _eligibleDefenders.AsSpan(0, eligibleCount), _candidates);
        count = InboundsCatchCount(count, prevParticipants, participants, step.OutOfBounds || step.GroundContact);
        if (count > 0)
        {
            if (ShouldDeferClosingCatch(count, step, original.VelocityMetersPerSecond, participants, skills))
            {
                return ContinueFlight(state, step.Ball, passDiag);
            }

            return ResolveAirborneContest(state, original, step, previous, players, participants, skills, count,
                events, tick, ref rng, ref diagnostics, passDiag);
        }

        if (TryLayOut(state, step, previous, players, statuses, events, tick, ref rng, ref diagnostics, passDiag) is { } laidOut)
        {
            return laidOut;
        }

        if (step.OutOfBounds)
        {
            Add(events, tick, SimulationEventKind.BallOut, ContactDrill.CarrierId);
            Add(events, tick, SimulationEventKind.PracticeRepEnded, ContactDrill.CarrierId);
            diagnostics = diagnostics with { RepState = ContactRepState.Ended };
            passDiag = passDiag with { Outcome = PassOutcome.OutOfBounds };
            return new BallAdvance(step.Ball with { Phase = BallPhase.Dead }, state.Pending, state.Deadline,
                passDiag, false, -1, -1, false);
        }

        if (step.GroundContact)
        {
            Add(events, tick, SimulationEventKind.BallGrounded, ContactDrill.CarrierId);
            passDiag = passDiag with
            {
                Outcome = state.TipCooldownPlayerSlot >= 0 && diagnostics.LastContestOutcome == ContestOutcome.DroppedContest
                    ? PassOutcome.Dropped : PassOutcome.Incomplete,
                Reason = passDiag.Reason == CatchReason.None ? CatchReason.NoOpportunity : passDiag.Reason
            };
            if (playOffense is not null && !IsBackwardPass(passDiag))
            {
                return new BallAdvance(EndIncomplete(step.Ball, events, tick, ref diagnostics),
                    state.Pending, state.Deadline, passDiag, false, -1, -1, false);
            }

            return new BallAdvance(step.Ball with { Phase = BallPhase.Loose }, state.Pending, state.Deadline,
                IsBackwardPass(passDiag) ? passDiag with { Outcome = PassOutcome.None } : passDiag,
                false, -1, -1, false);
        }

        if (state.ReleasedTick >= 0 && tick.Value - state.ReleasedTick >= 10 * rate)
        {
            Add(events, tick, SimulationEventKind.PracticeRepEnded, ContactDrill.CarrierId);
            diagnostics = diagnostics with { RepState = ContactRepState.Ended };
            passDiag = passDiag with { Outcome = PassOutcome.Incomplete };
            return new BallAdvance(step.Ball with { Phase = BallPhase.Dead, VelocityMetersPerSecond = Vector3.Zero },
                state.Pending, state.Deadline, passDiag, false, -1, -1, false);
        }

        return ContinueFlight(state, step.Ball, passDiag);
    }

    /// <summary>
    /// The target's one lay-out attempt (<see cref="LayoutCatch"/>). A catch puts him in the committed dive, so he slides
    /// out and is down where it ends. Draws once, and only when the ball is there to be dived for.
    /// </summary>
    private BallAdvance? TryLayOut(ContactState state, BallStep step, MatchSnapshot previous, PlayerSnapshot[] players,
        ContactStatus[] statuses, List<SimulationEvent> events, SimulationTick tick, ref SplitMix64 rng,
        ref ContactDiagnostics diagnostics, PassDiagnostics passDiag)
    {
        if (!scrimmage.HasValue || playOffense is null || step.OutOfBounds || IsBackwardPass(passDiag) ||
            step.SweepStart.Z <= LayoutCatch.LayoutHeightMeters || step.SweepEnd.Z > LayoutCatch.LayoutHeightMeters ||
            passDiag.Target is not { } target || state.TipCooldownPlayerSlot >= 0)
        {
            return null;
        }

        int slot = target.Value - 1;
        float fraction = (step.SweepStart.Z - LayoutCatch.LayoutHeightMeters) / (step.SweepStart.Z - step.SweepEnd.Z);
        Vector3 ball = Vector3.Lerp(step.SweepStart, step.SweepEnd, fraction);
        PlayerSnapshot receiver = InterpolatePlayer(previous.Players[slot], players[slot], fraction);
        if (!EligibleReceiver(slot) || _defenderFlags[slot] || statuses[slot] != ContactStatus.Open ||
            IsOutsideField(receiver.PositionMeters, fieldBounds!.Value) ||
            LayoutCatch.Stretch(ball, receiver.PositionMeters, receiver.VelocityMetersPerSecond,
                _catchSkills[slot].ReachMeters) is not { } stretch)
        {
            return null;
        }

        float chance = Passing.Catching.ExecutionChance(_catchSkills[slot].Hands, _catchSkills[slot].Tracking,
            LayoutCatch.Quality(stretch));
        if (rng.NextUnitInterval(DrawSite.CatchExecution, target.Value) >= chance)
        {
            return null;
        }

        _candidates[0] = new CatchCandidate(slot, target, new Passing.CatchOpportunity(true, fraction,
            LayoutCatch.Quality(stretch), CatchKind.Diving, CatchReason.None, 0f), false);
        Add(events, tick, SimulationEventKind.CatchOpportunity, target);
        Add(events, tick, SimulationEventKind.CatchCompleted, target);
        Add(events, tick, SimulationEventKind.PossessionAcquired, target);
        diagnostics = diagnostics with
        {
            LastContestWinner = target,
            LastContestOutcome = ContestOutcome.UncontestedCatch
        };
        var contest = new ContestResolution(ContestOutcome.UncontestedCatch, target, null, Vector3.Zero, CatchReason.None);
        passDiag = FinalizeCatch(previous, players, step, contest, 1, events, tick, ref diagnostics, passDiag);
        if (diagnostics.RepState == ContactRepState.Live)
        {
            _move = new CarrierMoveState(slot, ContactActionKind.Dive, CarrierMoveOutcome.Active, tick.Value,
                tick.Value + CarrierMoves.Ticks(CarrierMoves.Tuning(ContactActionKind.Dive).WindowSeconds, rate), 0,
                CarrierMoves.TravelDirection(players[slot]), tick.Value);
        }

        return new BallAdvance(Possession.Attach(step.Ball with { Phase = BallPhase.Loose }, players[slot],
                roster[slot].PhysicalProperties.HeightMeters, BallPhase.Possessed), state.Pending, state.Deadline, passDiag,
            BallCaughtFromPass: true, -1, -1, ResetAttemptAnchor: true);
    }

    private static BallAdvance ContinueFlight(ContactState state, BallSnapshot ball, PassDiagnostics passDiag) =>
        new(ball, state.Pending, state.Deadline, passDiag, false,
            state.TipCooldownPlayerSlot, state.TipCooldownUntilTick, false);

    private BallAdvance ResolveAirborneContest(
        ContactState state, BallSnapshot original, BallStep step, MatchSnapshot previous, PlayerSnapshot[] players,
        ReadOnlySpan<ContactBody> participants, ReadOnlySpan<CatchAttributes> skills, int count,
        List<SimulationEvent> events, SimulationTick tick, ref SplitMix64 rng,
        ref ContactDiagnostics diagnostics, PassDiagnostics passDiag)
    {
        PlayerId firstContestant = _candidates[0].Player;
        bool liveForwardPass = playOffense is not null && !IsBackwardPass(passDiag);
        BallSnapshot contestBall = step.Ball;
        if (liveForwardPass && (step.GroundContact || step.OutOfBounds))
        {
            // The sweep has already applied the boundary stop or bounce at its end. The contest precedes it.
            contestBall = contestBall with
            {
                VelocityMetersPerSecond = original.VelocityMetersPerSecond,
                AngularVelocityRadiansPerSecond = original.AngularVelocityRadiansPerSecond
            };
        }

        ContestResolution contest = ContestedCatching.Resolve(_candidates.AsSpan(0, count), participants,
            skills, contestBall, _eligibleImpaired.AsSpan(0, participants.Length), ref rng,
            simultaneousCatchToOffense: scrimmage.HasValue && !IsBackwardPass(passDiag),
            fullFieldContest: scrimmage.HasValue, sweepStart: liveForwardPass ? step.SweepStart : null,
            nearestDefenderMeters: NearestDefenderToReceiver(participants, count),
            throwDistanceMeters: Vector2.Distance(
                new Vector2(passDiag.ReleasePositionMeters.X, passDiag.ReleasePositionMeters.Y),
                new Vector2(step.SweepEnd.X, step.SweepEnd.Y)));
        diagnostics = diagnostics with
        {
            LastContestWinner = contest.Winner.Value > 0 ? contest.Winner : null,
            LastContestOutcome = contest.Outcome
        };
        Add(events, tick, SimulationEventKind.CatchOpportunity, firstContestant);
        if (contest.Simultaneous)
        {
            Add(events, tick, SimulationEventKind.SimultaneousCatch, contest.Winner);
        }
        switch (contest.Outcome)
        {
            case ContestOutcome.UncontestedCatch or ContestOutcome.ContestedCatch:
                {
                    int winnerSlot = contest.Winner.Value - 1;
                    // A pitch the back has caught is the exchange, not a reception.
                    Add(events, tick, !_pitches ? SimulationEventKind.CatchCompleted
                        : contest.Winner == state.Pending.Receiver ? SimulationEventKind.HandoffCompleted
                        : SimulationEventKind.BallRecovered, contest.Winner);
                    Add(events, tick, SimulationEventKind.PossessionAcquired, contest.Winner);
                    if (playOffense is null)
                    {
                        Add(events, tick, SimulationEventKind.PracticeRepEnded, contest.Winner);
                        diagnostics = diagnostics with { RepState = ContactRepState.Ended };
                    }

                    passDiag = FinalizeCatch(previous, players, step, contest, count, events, tick,
                        ref diagnostics, passDiag);

                    BallSnapshot caughtBall = Possession.Attach(step.Ball with { Phase = BallPhase.Loose },
                        players[winnerSlot], roster[winnerSlot].PhysicalProperties.HeightMeters, BallPhase.Possessed);
                    return new BallAdvance(caughtBall, state.Pending, state.Deadline,
                        _pitches ? passDiag with { Outcome = PassOutcome.None } : passDiag,
                        BallCaughtFromPass: !_pitches, -1, -1, ResetAttemptAnchor: true);
                }

            case ContestOutcome.Interception:
                {
                    int winnerSlot = contest.Winner.Value - 1;
                    Add(events, tick, IsBackwardPass(passDiag) ? SimulationEventKind.BallRecovered :
                        SimulationEventKind.Interception, contest.Winner);
                    Add(events, tick, SimulationEventKind.PossessionAcquired, contest.Winner);
                    if (!scrimmage.HasValue)
                    {
                        Add(events, tick, SimulationEventKind.PracticeRepEnded, contest.Winner);
                        diagnostics = diagnostics with { RepState = ContactRepState.Ended };
                    }
                    passDiag = FinalizeCatch(previous, players, step, contest, count, events, tick,
                        ref diagnostics, passDiag);
                    BallSnapshot pickedBall = Possession.Attach(step.Ball with { Phase = BallPhase.Loose },
                        players[winnerSlot], roster[winnerSlot].PhysicalProperties.HeightMeters, BallPhase.Possessed);
                    return new BallAdvance(pickedBall, state.Pending, state.Deadline, passDiag,
                        BallCaughtFromPass: false, -1, -1, ResetAttemptAnchor: true);
                }

            case ContestOutcome.PassDeflected:
                {
                    PlayerId deflector = contest.Deflector ?? firstContestant;
                    Add(events, tick, SimulationEventKind.PassDefended, deflector);
                    passDiag = passDiag with
                    {
                        Outcome = liveForwardPass ? PassOutcome.None : PassOutcome.Incomplete,
                        Reason = CatchReason.SkillError
                    };
                    return new BallAdvance(contestBall with
                    {
                        Phase = liveForwardPass ? BallPhase.InFlight : BallPhase.Loose,
                        PositionMeters = contest.DeflectionPositionMeters,
                        VelocityMetersPerSecond = contest.DeflectionVelocityMetersPerSecond
                    }, state.Pending, state.Deadline, passDiag, false,
                        TipCooldownPlayerSlot: deflector.Value - 1,
                        TipCooldownUntilTick: tick.Value + TipReCatchCooldownTicks,
                        ResetAttemptAnchor: false);
                }

            default:
                Add(events, tick, SimulationEventKind.CatchFailed, firstContestant);
                if (liveForwardPass && state.TipCooldownPlayerSlot >= 0)
                {
                    if (step.GroundContact || step.OutOfBounds)
                    {
                        Add(events, tick, step.OutOfBounds ? SimulationEventKind.BallOut : SimulationEventKind.BallGrounded,
                            ContactDrill.CarrierId);
                        return new BallAdvance(EndIncomplete(step.Ball, events, tick, ref diagnostics),
                            state.Pending, state.Deadline, passDiag with
                            {
                                Outcome = step.OutOfBounds ? PassOutcome.OutOfBounds : PassOutcome.Dropped,
                                Reason = CatchReason.SkillError
                            }, false, -1, -1, false);
                    }

                    // A failed attempt leaves the deflected trajectory live. Keep its velocity so repeated
                    // attempts cannot arrest gravity and keep the ball hovering inside a catch envelope.
                    return new BallAdvance(step.Ball, state.Pending, state.Deadline,
                        passDiag with { Reason = CatchReason.SkillError }, false,
                        firstContestant.Value - 1, tick.Value + TipReCatchCooldownTicks, false);
                }

                passDiag = passDiag with
                {
                    Outcome = PassOutcome.Dropped,
                    Reason = CatchReason.SkillError
                };
                return new BallAdvance(step.Ball with
                {
                    Phase = BallPhase.Loose,
                    VelocityMetersPerSecond = original.VelocityMetersPerSecond * 0.28f,
                    PositionMeters = step.SweepEnd
                }, state.Pending, state.Deadline, passDiag, false, -1, -1, false);
        }
    }

    private PassDiagnostics FinalizeCatch(MatchSnapshot previous, PlayerSnapshot[] players, BallStep step,
        ContestResolution contest, int count, List<SimulationEvent> events, SimulationTick tick,
        ref ContactDiagnostics diagnostics, PassDiagnostics passDiag)
    {
        int index = 0;
        while (index < count - 1 && _candidates[index].Player != contest.Winner)
        {
            index++;
        }

        CatchOpportunity opportunity = _candidates[index].Opportunity;
        if (scrimmage is { } frame)
        {
            int slot = contest.Winner.Value - 1;
            PlayerSnapshot player = players[slot];
            float fraction = opportunity.Fraction * Math.Clamp(step.SweepSeconds / _dt, 0f, 1f);
            PlayerSnapshot atCatch = InterpolatePlayer(previous.Players[slot], player, fraction);
            Vector2 field = fieldBounds!.Value;
            int direction = player.TeamId.Value == 1 ? frame.AttackSign : -frame.AttackSign;
            float goal = (float)FieldDimensions.Reference.GoalLineXMeters;
            bool atGoal = atCatch.PositionMeters.X * direction >= goal;
            bool outAfterCatch = IsOutsideField(player.PositionMeters, field);
            SimulationEventKind? whistle = atGoal || CrossedGoalInBounds(atCatch, player)
                ? SimulationEventKind.Touchdown
                : outAfterCatch ? SimulationEventKind.BallOut : null;

            if (whistle is { } kind)
            {
                if (kind == SimulationEventKind.Touchdown)
                {
                    // Commit the in-bounds scoring point even if the receiver exits later in this tick.
                    float scoreFraction = atGoal ? 0f :
                        (goal * direction - atCatch.PositionMeters.X) /
                        (player.PositionMeters.X - atCatch.PositionMeters.X);
                    player = InterpolatePlayer(atCatch, player, Math.Clamp(scoreFraction, 0f, 1f));
                }

                diagnostics = diagnostics with { RepState = ContactRepState.Ended };
                Add(events, tick, kind, contest.Winner);
                Add(events, tick, SimulationEventKind.PracticeRepEnded, contest.Winner);
            }

            if (contest.Outcome != ContestOutcome.Interception || whistle.HasValue)
            {
                float retainedSpeed = whistle.HasValue ? 0f : contest.Outcome == ContestOutcome.ContestedCatch ? 0.48f :
                    opportunity.Kind is CatchKind.Running or CatchKind.OverShoulder ? 0.92f : 0.68f;
                players[slot] = new PlayerSnapshot(player.EntityId, player.PlayerId, player.TeamId,
                    player.PositionMeters, player.VelocityMetersPerSecond * retainedSpeed, player.HeadingRadians);
            }
        }

        return passDiag with { Outcome = PassOutcome.Caught, Reason = CatchReason.None, CatchKind = opportunity.Kind };
    }

    /// <summary>Planar distance from the first offensive catch candidate to the nearest eligible defender.</summary>
    private float NearestDefenderToReceiver(ReadOnlySpan<ContactBody> participants, int candidateCount)
    {
        int receiver = -1;
        for (int i = 0; i < candidateCount; i++)
        {
            if (!_candidates[i].Defender)
            {
                receiver = _candidates[i].Slot;
                break;
            }
        }

        if (receiver < 0)
        {
            return float.PositiveInfinity;
        }

        Vector3 at = default;
        for (int i = 0; i < participants.Length; i++)
        {
            if (participants[i].Slot == receiver)
            {
                at = participants[i].PositionMeters;
                break;
            }
        }

        float nearest = float.PositiveInfinity;
        for (int i = 0; i < participants.Length; i++)
        {
            if (_eligibleDefenders[i])
            {
                Vector3 offset = participants[i].PositionMeters - at;
                nearest = MathF.Min(nearest, MathF.Sqrt(offset.X * offset.X + offset.Y * offset.Y));
            }
        }

        return nearest;
    }

    private int PopulateCatchSweepParticipants(
        MatchSnapshot previous, PlayerSnapshot[] players, ContactStatus[] statuses, float[] balances,
        BallStep step, int excludeSlot, PlayDefenseInputs defenseInputs)
    {
        float sweepFraction = Math.Clamp(step.SweepSeconds / _dt, 0f, 1f);
        int eligibleCount = 0;
        for (int slot = 0; slot < roster.Length; slot++)
        {
            if (slot == QuarterbackSlot || slot == excludeSlot || !EligibleReceiver(slot) ||
                statuses[slot] == ContactStatus.Floored ||
                (_defenderFlags[slot] && defenseInputs.RequiresCatchIntent(slot)))
            {
                continue;
            }

            PlayerSnapshot prevPose = previous.Players[slot];
            PlayerSnapshot currPose = sweepFraction < 0.9999f
                ? InterpolatePlayer(prevPose, players[slot], sweepFraction)
                : players[slot];
            _previousCatchBodies[eligibleCount] = ContactBody.Create(
                slot, prevPose, roster[slot].PhysicalProperties, _attributes[slot], statuses[slot], balances[slot]);
            ContactBody body = ContactBody.Create(
                slot, currPose, roster[slot].PhysicalProperties, _attributes[slot], statuses[slot], balances[slot]);
            _catchBodies[eligibleCount] = body;
            _eligibleSkills[eligibleCount] = _catchSkills[slot];
            _eligibleDefenders[eligibleCount] = _defenderFlags[slot];
            _eligibleImpaired[eligibleCount] = body.Balance < ContactImpairedBalance ||
                body.Status == ContactStatus.Stumbled;
            eligibleCount++;
        }

        return eligibleCount;
    }

    /// <summary>
    /// When an uncontested ball has just grazed the outer rim of a receiver's reach bubble at tick end
    /// (fraction == 1) and will arrive closer to their chest on the next tick without hitting the ground,
    /// defer resolution by one tick so the catch evaluates at true closest approach rather than fingertip rim.
    /// </summary>
    private bool ShouldDeferClosingCatch(
        int candidateCount,
        BallStep step,
        Vector3 ballVelocity,
        ReadOnlySpan<ContactBody> participants,
        ReadOnlySpan<CatchAttributes> skills)
    {
        if (playOffense is null || candidateCount <= 0 || step.GroundContact || step.OutOfBounds)
        {
            return false;
        }

        CatchCandidate only = _candidates[0];
        if (only.Defender)
        {
            return false;
        }

        PredicateMargins.Observe(MarginSite.CatchDeferFraction, only.Player.Value, only.Opportunity.Fraction, 0.995f);
        if (only.Opportunity.Fraction < 0.995f)
        {
            return false;
        }

        int pIndex = -1;
        for (int i = 0; i < participants.Length; i++)
        {
            if (participants[i].Slot == only.Slot)
            {
                pIndex = i;
                break;
            }
        }

        if (pIndex < 0)
        {
            return false;
        }

        ContactBody receiver = participants[pIndex];
        Vector2 relNow = new(step.SweepEnd.X - receiver.PositionMeters.X, step.SweepEnd.Y - receiver.PositionMeters.Y);
        float distNow = relNow.Length();
        float deferFloor = candidateCount == 1 ? 0.35f : 0.52f;
        PredicateMargins.Observe(MarginSite.CatchDeferDistance, only.Player.Value, distNow, deferFloor);
        if (distNow <= deferFloor)
        {
            return false;
        }

        Vector3 nextBall = FootballPhysics.PredictPosition(step.SweepEnd, step.Ball.VelocityMetersPerSecond, _ball, _dt, _dt);
        if (nextBall.Z < 0.28f || nextBall.Z > receiver.HeightMeters + 0.85f * skills[pIndex].ReachMeters)
        {
            return false;
        }

        Vector2 nextRec = new(
            receiver.PositionMeters.X + receiver.VelocityMetersPerSecond.X * _dt,
            receiver.PositionMeters.Y + receiver.VelocityMetersPerSecond.Y * _dt);
        if (scrimmage.HasValue && fieldBounds is { } field &&
            (IsOutsideField(nextBall, field) || IsOutsideField(new Vector3(nextRec, 0), field)))
        {
            return false;
        }

        float distNext = Vector2.Distance(new Vector2(nextBall.X, nextBall.Y), nextRec);
        PredicateMargins.ObserveScaled(MarginSite.CatchDeferClosing, only.Player.Value, distNext, distNow - 0.04f, distNow);
        return distNext < distNow - 0.04f;
    }

    private void UpdateClosestApproachDiagnostic(
        BallStep step, Vector3 ballVelocity, ReadOnlySpan<ContactBody> prevParticipants,
        ReadOnlySpan<ContactBody> participants, ReadOnlySpan<CatchAttributes> skills, ref PassDiagnostics passDiag)
    {
        if (passDiag.Target is not { } targetId)
        {
            return;
        }

        int targetSlot = targetId.Value - 1;
        for (int i = 0; i < participants.Length; i++)
        {
            if (participants[i].Slot != targetSlot)
            {
                continue;
            }

            var prevPose = new PlayerSnapshot(new EntityId(1), prevParticipants[i].Player, new TeamId(1),
                prevParticipants[i].PositionMeters, prevParticipants[i].VelocityMetersPerSecond,
                prevParticipants[i].HeadingRadians);
            var currPose = new PlayerSnapshot(new EntityId(1), participants[i].Player, new TeamId(1),
                participants[i].PositionMeters, participants[i].VelocityMetersPerSecond,
                participants[i].HeadingRadians);
            CatchOpportunity check = Catching.Check(step.SweepStart, step.SweepEnd, ballVelocity,
                prevPose, currPose, roster[targetSlot].PhysicalProperties, skills[i]);
            if (float.IsFinite(check.Distance) &&
                (passDiag.ClosestApproachMeters < 0f || check.Distance < passDiag.ClosestApproachMeters))
            {
                passDiag = passDiag with
                {
                    ClosestApproachMeters = check.Distance,
                    Reason = check.Eligible ? CatchReason.None : check.Reason
                };
            }

            break;
        }
    }

    private static PlayerSnapshot InterpolatePlayer(PlayerSnapshot from, PlayerSnapshot to, float ratio) =>
        new(from.EntityId, from.PlayerId, from.TeamId,
            Vector3.Lerp(from.PositionMeters, to.PositionMeters, ratio),
            Vector3.Lerp(from.VelocityMetersPerSecond, to.VelocityMetersPerSecond, ratio),
            FieldCoordinates.NormalizeHeadingRadians(from.HeadingRadians +
                FieldCoordinates.NormalizeHeadingRadians(to.HeadingRadians - from.HeadingRadians) * ratio));

    private static BallSnapshot EndIncomplete(BallSnapshot ball, List<SimulationEvent> events,
        SimulationTick tick, ref ContactDiagnostics diagnostics)
    {
        Add(events, tick, SimulationEventKind.PracticeRepEnded, ContactDrill.CarrierId);
        diagnostics = diagnostics with { RepState = ContactRepState.Ended };
        return ball with
        {
            Phase = BallPhase.Dead,
            VelocityMetersPerSecond = Vector3.Zero,
            AngularVelocityRadiansPerSecond = Vector3.Zero
        };
    }

    private BallAdvance AdvanceLoose(ContactState state, MatchSnapshot previous, PlayerSnapshot[] players,
        ContactStatus[] statuses, float[] balances, ReadOnlySpan<ContactIntent> contactIntents, List<SimulationEvent> events, SimulationTick tick,
        ref SplitMix64 rng, ref ContactDiagnostics diagnostics, PassDiagnostics passDiag,
        int tipSlot, long tipUntil, bool repEnded)
    {
        BallSnapshot original = state.Ball;
        BallStep step = FootballPhysics.Step(original, _ball, fieldBounds ?? bounds, _dt);
        DiagnosticBall.ObserveStep(step.Ball);
        if (repEnded)
        {
            return new BallAdvance(step.Ball, state.Pending, state.Deadline, passDiag, false, tipSlot, tipUntil, false);
        }

        // The ordinary failed-catch path still waits for the ball to become dead. Ground recovery is for fumbles.
        if (playOffense is not null && !IsBackwardPass(passDiag) && diagnostics.LastContestOutcome is
            (ContestOutcome.DroppedContest or ContestOutcome.ContactIncompletion))
        {
            if (step.OutOfBounds)
            {
                Add(events, tick, SimulationEventKind.BallOut, ContactDrill.CarrierId);
            }
            else if (step.GroundContact || step.Ball.PositionMeters.Z <= _ball.RadiusMeters)
            {
                Add(events, tick, SimulationEventKind.BallGrounded, ContactDrill.CarrierId);
            }
            else
            {
                return new BallAdvance(step.Ball, state.Pending, state.Deadline, passDiag, false, tipSlot, tipUntil, false);
            }

            return new BallAdvance(EndIncomplete(step.Ball, events, tick, ref diagnostics),
                state.Pending, state.Deadline, passDiag, false, -1, -1, false);
        }

        if (skilledMovement && playOffense is not null)
        {
            if (!step.OutOfBounds)
            {
                (BallSnapshot scrambled, int winner) = Scramble(step, players, statuses, balances, contactIntents, tick);
                if (winner >= 0)
                {
                    return Recovered(state, scrambled, winner, players, events, tick, ref diagnostics, passDiag);
                }

                step = step with { Ball = scrambled };
            }
        }

        int count = 0;
        for (int slot = 0; slot < roster.Length && !(skilledMovement && playOffense is not null); slot++)
        {
            if (statuses[slot] is ContactStatus.Downed or ContactStatus.Floored ||
                scrimmage.HasValue && IsOutsideField(players[slot].PositionMeters, fieldBounds!.Value))
            {
                continue;
            }

            float reach = _attributes[slot].TackleReachMeters + _attributes[slot].CollisionRadiusMeters;
            // First-reach fraction along the ball sweep: the earliest point where the football enters the
            // candidate's reach envelope around his committed position.
            Vector3 segment = step.SweepEnd - step.SweepStart;
            Vector3 relative = step.SweepStart - players[slot].PositionMeters;
            float a = segment.LengthSquared();
            float b = 2 * Vector3.Dot(relative, segment);
            float c = relative.LengthSquared() - reach * reach;
            float t;
            if (c <= 0)
            {
                t = 0;
            }
            else
            {
                float discriminant = b * b - 4 * a * c;
                if (a < 1e-8f || discriminant < 0)
                {
                    continue;
                }

                t = (-b - MathF.Sqrt(discriminant)) / (2 * a);
                if (t is < 0 or > 1)
                {
                    continue;
                }
            }

            float distance = Vector3.Distance(players[slot].PositionMeters, step.SweepStart + segment * t);
            _recovery[count++] = new RecoveryCandidate(slot, roster[slot].Pose.PlayerId, t, distance,
                statuses[slot], _bodies[slot].Balance);
        }

        if (count > 0)
        {
            Array.Sort(_recovery, 0, count, RecoveryOrder.Instance);
            for (int i = 0; i < count; i++)
            {
                _recoverySkills[i] = _attributes[_recovery[i].Slot];
            }

            RecoveryResolution recovery = Fumbles.Recovery(_recovery.AsSpan(0, count),
                _recoverySkills.AsSpan(0, count), _dt, ref rng);
            if (recovery.Recovered)
            {
                return Recovered(state, step.Ball, recovery.WinnerSlot, players, events, tick, ref diagnostics, passDiag);
            }
        }

        if (step.OutOfBounds)
        {
            Add(events, tick, SimulationEventKind.BallOut, ContactDrill.CarrierId);
            Add(events, tick, SimulationEventKind.PracticeRepEnded, ContactDrill.CarrierId);
            diagnostics = diagnostics with { RepState = ContactRepState.Ended };
            return new BallAdvance(step.Ball with { Phase = BallPhase.Dead }, state.Pending, state.Deadline,
                passDiag, false, -1, -1, false);
        }

        if (step.Ball.VelocityMetersPerSecond.LengthSquared() < 0.0001f &&
            tick.Value - state.PhaseStartedTick.Value >= LooseBallDeadSeconds * rate)
        {
            Add(events, tick, SimulationEventKind.PracticeRepEnded, ContactDrill.CarrierId);
            diagnostics = diagnostics with { RepState = ContactRepState.Ended };
            return new BallAdvance(step.Ball with { Phase = BallPhase.Dead }, state.Pending, state.Deadline,
                passDiag, false, -1, -1, false);
        }

        return new BallAdvance(step.Ball, state.Pending, state.Deadline, passDiag, false, tipSlot, tipUntil, false);
    }

    private BallAdvance Recovered(ContactState state, BallSnapshot ball, int slot, PlayerSnapshot[] players, List<SimulationEvent> events,
        SimulationTick tick, ref ContactDiagnostics diagnostics, PassDiagnostics passDiag)
    {
        PlayerId recoverer = roster[slot].Pose.PlayerId;
        Add(events, tick, SimulationEventKind.BallRecovered, recoverer);
        Add(events, tick, SimulationEventKind.PossessionAcquired, recoverer);
        if (!scrimmage.HasValue)
        {
            Add(events, tick, SimulationEventKind.PracticeRepEnded, recoverer);
            diagnostics = diagnostics with { RepState = ContactRepState.Ended };
        }

        diagnostics = diagnostics with { LastRecoverer = recoverer };
        BallSnapshot held = Possession.Attach(ball with { Phase = BallPhase.Loose },
            players[slot], roster[slot].PhysicalProperties.HeightMeters, BallPhase.Possessed);
        return new BallAdvance(held, state.Pending, state.Deadline, passDiag, false, -1, -1, true);
    }

    /// <summary>Projects the receiver's route over the throw horizon so the release leads the route cut.</summary>
    private PlayerSnapshot PredictRouteVelocity(PlayerSnapshot receiver, int slot, int cursor, Vector3 origin,
        PassStyle style, float velocityPreference)
    {
        PlayAssignment? assignment = null;
        if (playOffense is not null)
        {
            foreach (PlayAssignment candidate in playOffense.Assignments)
            {
                if (candidate.Slot == slot)
                {
                    assignment = candidate;
                    break;
                }
            }
        }

        if (assignment is not null && assignment.Kind is not (AssignmentKind.PassRoute or AssignmentKind.CheckRelease))
        {
            return receiver;
        }

        PlayerSnapshot worldReceiver = receiver;
        if (scrimmage is { } frame)
        {
            receiver = frame.ToPlay(receiver);
            origin = frame.ToPlay(origin);
        }

        float catchHeight = roster[slot].PhysicalProperties.HeightMeters * 0.72f;
        Vector3 initialAim = new(receiver.PositionMeters.X, receiver.PositionMeters.Y, catchHeight);
        float horizon = Quarterback.EstimateFlightSeconds(
            origin, initialAim, style, velocityPreference, _quarterback, _ball, _dt);
        PlayerPhysicalProperties physical = roster[slot].PhysicalProperties;
        RouteKind route = assignment?.Route ?? RouteAt(options.Seed);
        Vector3 anchor = roster[slot].Pose.PositionMeters;
        anchor = scrimmage?.ToPlay(anchor) ?? anchor;

        Vector3 projected = playOffense is not null && assignment is not null
            ? ReceiverRoutes.PredictForPlay(route, anchor, receiver, cursor, horizon, physical, assignment.DepthMeters, assignment.Move)
            : ReceiverRoutes.Predict(route, anchor, receiver, cursor, horizon, physical);

        // Fixed-point refinement against Quarterback's exact drag-inclusive ballistic solver so lead time
        // matches arrival time accurately at every receiver speed and throw range.
        for (int pass = 0; pass < 3; pass++)
        {
            Vector3 refinedAim = new(projected.X, projected.Y, catchHeight);
            float refinedHorizon = Quarterback.EstimateFlightSeconds(
                origin, refinedAim, style, velocityPreference, _quarterback, _ball, _dt);
            if (MathF.Abs(refinedHorizon - horizon) <= 0.015f)
            {
                horizon = refinedHorizon;
                break;
            }

            horizon = refinedHorizon;
            projected = playOffense is not null && assignment is not null
                ? ReceiverRoutes.PredictForPlay(route, anchor, receiver, cursor, horizon, physical, assignment.DepthMeters, assignment.Move)
                : ReceiverRoutes.Predict(route, anchor, receiver, cursor, horizon, physical);
        }

        Vector3 predictedVelocity = (projected - receiver.PositionMeters) / horizon;
        Vector3 velocity = playOffense is not null
            ? predictedVelocity
            : Vector3.Lerp(receiver.VelocityMetersPerSecond, predictedVelocity, 0.78f);
        return new PlayerSnapshot(worldReceiver.EntityId, worldReceiver.PlayerId, worldReceiver.TeamId,
            worldReceiver.PositionMeters, scrimmage?.Direction(velocity) ?? velocity, worldReceiver.HeadingRadians);
    }

    private bool IsBackwardPass(PassDiagnostics pass) => _pitches ||
        DefensiveControl.IsBackwardPass(pass, scrimmage?.AttackSign);

    private int InboundsCatchCount(int count, ReadOnlySpan<ContactBody> prior, ReadOnlySpan<ContactBody> current,
        bool deadAtSweepEnd)
    {
        if (!scrimmage.HasValue)
        {
            return count;
        }

        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            CatchCandidate candidate = _candidates[i];
            if (deadAtSweepEnd && candidate.Opportunity.Fraction >= 1f)
            {
                continue;
            }

            for (int participant = 0; participant < current.Length; participant++)
            {
                if (current[participant].Slot != candidate.Slot)
                {
                    continue;
                }

                Vector3 position = Vector3.Lerp(prior[participant].PositionMeters, current[participant].PositionMeters,
                    candidate.Opportunity.Fraction);
                if (!IsOutsideField(position, fieldBounds!.Value))
                {
                    _candidates[kept++] = candidate;
                }

                break;
            }
        }

        return kept;
    }

    private bool ValidHandoff(BallIntent action) =>
        action.Receiver is { Value: >= 2 } target &&
        target.Value <= roster.Length &&
        roster[target.Value - 1].Pose.TeamId.Value == 1;

    private bool ValidPass(BallIntent action) =>
        (action.Receiver is null || (action.Receiver.Value.Value is >= 2 and var id &&
            id <= roster.Length && roster[id - 1].Pose.TeamId.Value == 1 && EligibleReceiver(id - 1))) &&
        (fieldBounds is not { } field || action.TargetMeters is not { } target ||
            !IsOutsideField(target, field) && target.Z is >= 0.15f and <= 4f);

    private bool EligibleReceiver(int slot)
    {
        if (playOffense is null)
        {
            return true;
        }

        foreach (PlaySlot entry in playOffense.Slots)
        {
            if (entry.Slot == slot)
            {
                return entry.Eligible;
            }
        }

        return true;
    }

    /// <summary>Warmup window before an idle contested-passing quarterback throws on his own.</summary>
    private bool ScriptedPassDue(ContactState state, SimulationTick tick) =>
        options.Drill == ContactDrillKind.ContestedPassing &&
        state.RepEndTick < 0 && tick.Value >= ScriptedPassWarmupTicks;

    private void FinalizeMovement(PlayerSnapshot[] players, ContactStatus[] statuses, float[] balances,
        PlayerId? ballOwner = null, bool ballCaughtFromPass = false)
    {
        int carrierSlot = ballOwner is { } owner ? owner.Value - 1 : -1;
        for (int slot = 0; slot < players.Length; slot++)
        {
            ContactAdjustment adjustment = _adjustments[slot];
            Vector3 position = players[slot].PositionMeters + adjustment.PositionCorrectionMeters;
            position = new Vector3(
                Math.Clamp(position.X, -bounds.X, bounds.X), Math.Clamp(position.Y, -bounds.Y, bounds.Y), 0);
            Vector3 velocity = players[slot].VelocityMetersPerSecond + adjustment.VelocityAdjustmentMetersPerSecond;
            if (scrimmage.HasValue)
            {
                if (statuses[slot] == ContactStatus.Wrapped)
                {
                    // A wrapped carrier carries a tackler's weight and cannot keep accelerating at full stride.
                    velocity *= 0.85f;
                }

                float carrierScale = 1.1f;
                if (slot == carrierSlot)
                {
                    float advance = (position.X - scrimmage.Value.LineOfScrimmage) * scrimmage.Value.AttackSign;
                    // Post-catch YAC carriers run at ~73% of unencumbered sprint speed while securing and reading pursuit;
                    // open-field rushers past 7m run at ~85%; RBs/QBs bursting through the LOS keep full sprint speed.
                    carrierScale = ballCaughtFromPass
                        ? ScrimmageCalibration.AfterCatchSprintScale
                        : advance >= ScrimmageCalibration.LongRunDepthMeters
                            ? ScrimmageCalibration.LongRunSprintScale
                            : 1.1f;
                }

                float carrierCap = roster[slot].PhysicalProperties.MaxSprintSpeedMetersPerSecond * carrierScale;
                float speed = velocity.Length();
                if (speed > carrierCap)
                {
                    velocity *= carrierCap / speed;
                }
            }
            else
            {
                float cap = roster[slot].PhysicalProperties.MaxSprintSpeedMetersPerSecond * 1.1f;
                velocity = velocity.Length() > cap ? velocity * (cap / velocity.Length()) : velocity;
            }

            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) ||
                !float.IsFinite(velocity.X) || !float.IsFinite(velocity.Y) || !float.IsFinite(velocity.Z))
            {
                throw new ArgumentException("Contact-finalized player state must stay finite.");
            }

            players[slot] = new PlayerSnapshot(players[slot].EntityId, players[slot].PlayerId,
                players[slot].TeamId, position, velocity, players[slot].HeadingRadians);
            balances[slot] = Math.Clamp(
                balances[slot] + adjustment.BalanceDelta +
                (statuses[slot] == ContactStatus.Floored ? StumbleRecoveryBalance / FlooredRecoverySeconds * _dt
                    : adjustment.BalanceDelta == 0 ? BalanceRecoveryPerTick : 0), 0, 1);
        }
    }

    private static void ApplyStumbleRecovery(ContactStatus[] statuses, float[] balances)
    {
        for (int slot = 0; slot < statuses.Length; slot++)
        {
            if (statuses[slot] is ContactStatus.Stumbled or ContactStatus.Floored &&
                balances[slot] >= StumbleRecoveryBalance)
            {
                statuses[slot] = ContactStatus.Open;
            }
        }
    }

    /// <summary>A floored man goes nowhere he meant to: his commands are ignored and he slides to a stop.</summary>
    private void HoldFloored(PlayerSnapshot[] players, MatchSnapshot previous, ContactStatus[] statuses)
    {
        for (int slot = 0; slot < statuses.Length; slot++)
        {
            if (statuses[slot] == ContactStatus.Floored)
            {
                PlayerSnapshot before = previous.Players[slot];
                Vector3 velocity = before.VelocityMetersPerSecond * FlooredSlideRetention;
                players[slot] = new PlayerSnapshot(before.EntityId, before.PlayerId, before.TeamId,
                    before.PositionMeters + velocity * _dt, velocity, before.HeadingRadians);
            }
        }
    }

    /// <summary>Everyone else runs around or over a man on the ground; he blocks, tackles and bumps nobody.</summary>
    private int WithoutFloored(int count, ContactStatus[] statuses)
    {
        int kept = 0;
        for (int i = 0; i < count; i++)
        {
            if (statuses[_manifolds[i].FirstSlot] != ContactStatus.Floored && !OnTheBall(_manifolds[i].FirstSlot) &&
                statuses[_manifolds[i].SecondSlot] != ContactStatus.Floored && !OnTheBall(_manifolds[i].SecondSlot) &&
                !Cutting(_manifolds[i].FirstSlot, _manifolds[i].SecondSlot))
            {
                _manifolds[kept++] = _manifolds[i];
            }
        }

        return kept;
    }

    /// <summary>
    /// Marks a defender this block puts on the ground. Full-field play only, and never the man with the ball, who is
    /// brought down by tackles alone. It takes effect once every contact of the tick has been resolved.
    /// </summary>
    private void NoteFloored(in ContactBody blocker, in ContactBody defender, float balance,
        EngagementLeverage leverage, PlayerId? ballOwner, bool doubleTeamed = false)
    {
        if (scrimmage.HasValue && ballOwner != defender.Player && _defenderFlags[defender.Slot])
        {
            Vector3 toDefender = defender.PositionMeters - blocker.PositionMeters;
            float gap = toDefender.Length();
            float approach = gap > 1e-4f ? Vector3.Dot(blocker.VelocityMetersPerSecond, toDefender / gap) : 0;
            if (Blocking.Floors(blocker, defender, approach, balance, leverage, doubleTeamed))
            {
                _flooredThisTick |= 1u << defender.Slot;
                // The blocker runs through him: most of what carries him off his feet is the other man's motion.
                _knockback[defender.Slot] = blocker.VelocityMetersPerSecond * 0.7f + defender.VelocityMetersPerSecond * 0.15f;
            }
        }
    }

    /// <summary>Puts the marked defenders down and ends every block on them.</summary>
    private void ApplyFloored(List<EngagementState> engagements, PlayerSnapshot[] players, ContactStatus[] statuses, float[] balances,
        List<SimulationEvent> events, SimulationTick tick)
    {
        for (int slot = 0; _flooredThisTick != 0 && slot < statuses.Length; slot++)
        {
            // A man who got hold of the runner on the same tick goes down with him instead.
            if ((_flooredThisTick & (1u << slot)) == 0 || statuses[slot] is ContactStatus.Wrapping or ContactStatus.Downed)
            {
                continue;
            }

            for (int i = engagements.Count - 1; i >= 0; i--)
            {
                if (engagements[i].DefenderSlot == slot || engagements[i].BlockerSlot == slot)
                {
                    bool blockerDown = engagements[i].BlockerSlot == slot;
                    int other = blockerDown ? engagements[i].DefenderSlot : engagements[i].BlockerSlot;
                    statuses[other] = ContactStatus.Open;
                    engagements.RemoveAt(i);
                    Add(events, tick, blockerDown ? SimulationEventKind.BlockShed : SimulationEventKind.EngagementEnded,
                        roster[blockerDown ? other : slot].Pose.PlayerId);
                }
            }

            statuses[slot] = ContactStatus.Floored;
            balances[slot] = 0;
            PlayerSnapshot man = players[slot];
            players[slot] = new PlayerSnapshot(man.EntityId, man.PlayerId, man.TeamId, man.PositionMeters,
                _knockback[slot], man.HeadingRadians);
        }
    }

    private static void ApplyPair(Vector3 firstDelta, Vector3 secondDelta, PlayerSnapshot[] players,
        ContactStatus firstStatus, ContactStatus secondStatus, ContactStatus[] statuses, float[] balances,
        float firstBalanceDelta, float secondBalanceDelta, int firstSlot, int secondSlot)
    {
        players[firstSlot] = WithDisplacement(players[firstSlot], firstDelta);
        players[secondSlot] = WithDisplacement(players[secondSlot], secondDelta);
        // Downed is monotonic: a later contact in the same tick cannot revive or reclassify the carrier.
        if (statuses[firstSlot] != ContactStatus.Downed)
        {
            statuses[firstSlot] = firstStatus;
        }

        if (statuses[secondSlot] != ContactStatus.Downed)
        {
            statuses[secondSlot] = secondStatus;
        }

        balances[firstSlot] = Math.Clamp(balances[firstSlot] + firstBalanceDelta, 0, 1);
        balances[secondSlot] = Math.Clamp(balances[secondSlot] + secondBalanceDelta, 0, 1);
    }

    private static void ApplyDragBleed(PlayerSnapshot[] players, int carrierSlot, float bleed)
    {
        if (bleed <= 0)
        {
            return;
        }

        PlayerSnapshot carrier = players[carrierSlot];
        Vector3 velocity = carrier.VelocityMetersPerSecond;
        float speed = new Vector2(velocity.X, velocity.Y).Length();
        if (speed <= 0.01f)
        {
            return;
        }

        float reduced = MathF.Max(0, speed - bleed);
        velocity = new Vector3(velocity.X / speed * reduced, velocity.Y / speed * reduced, velocity.Z);
        players[carrierSlot] = new PlayerSnapshot(carrier.EntityId, carrier.PlayerId, carrier.TeamId,
            carrier.PositionMeters, velocity, carrier.HeadingRadians);
    }

    private static PlayerSnapshot WithPose(PlayerSnapshot player, Vector3 position, Vector3 velocity) =>
        new(player.EntityId, player.PlayerId, player.TeamId, position, velocity, player.HeadingRadians);

    private static PlayerSnapshot WithDisplacement(PlayerSnapshot player, Vector3 displacement) =>
        displacement == Vector3.Zero ? player : new PlayerSnapshot(player.EntityId, player.PlayerId,
            player.TeamId, player.PositionMeters + displacement, player.VelocityMetersPerSecond,
            player.HeadingRadians);

    /// <summary>
    /// Normalized [0, 1] severity of one contact on the ball carrier, from closing speed, effective mass ratio
    /// and the carrier's committed balance. Tuned so a typical gang tackle (3-6 m/s closing, comparable mass)
    /// crosses the fumble evaluation threshold while glancing brushes stay far below it.
    /// </summary>
    private static float ContactIntensity(in ContactBody carrier, in ContactBody contact, float closingSpeed) =>
        Math.Clamp(closingSpeed / 5f, 0, 1) *
        Math.Clamp(contact.MassKilograms / (carrier.MassKilograms * 1.2f), 0, 1) *
        (0.7f + 0.3f * (1 - carrier.Balance));

    private int NearestOpponent(MatchSnapshot previous, int slot, int avoid)
    {
        int best = -1;
        float bestDistance = float.MaxValue;
        for (int other = 0; other < roster.Length; other++)
        {
            if (other == slot || other == avoid || _defenderFlags[other] == _defenderFlags[slot])
            {
                continue;
            }

            float distance = Vector3.DistanceSquared(previous.Players[slot].PositionMeters,
                previous.Players[other].PositionMeters);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = other;
            }
        }

        return best;
    }

    private static MoveIntent Seek(PlayerSnapshot self, Vector3 target)
    {
        Vector2 delta = new(target.X - self.PositionMeters.X, target.Y - self.PositionMeters.Y);
        float length = delta.Length();
        if (length < 0.25f)
        {
            return default;
        }

        float scale = Math.Clamp(length / 3f, 0.35f, 1);
        return new MoveIntent(delta.X / length * scale, delta.Y / length * scale, length > 4.5f);
    }

    private static MoveIntent Face(Vector3 delta)
    {
        Vector2 planar = new(delta.X, delta.Y);
        float length = planar.Length();
        return length < 1e-4f
            ? default
            : new MoveIntent(planar.X / length * 0.25f, planar.Y / length * 0.25f, false);
    }

    private static MoveIntent Drive(Vector3 delta, float magnitude)
    {
        Vector2 planar = new(delta.X, delta.Y);
        float length = planar.Length();
        return length < 1e-4f
            ? default
            : new MoveIntent(planar.X / length * magnitude, planar.Y / length * magnitude, false);
    }

    /// <summary>Intercept point: the carrier's position led by his velocity over the closing time.</summary>
    private static Vector3 InterceptTarget(PlayerSnapshot self, PlayerSnapshot carrier, float pursuitSpeed)
    {
        Vector3 delta = carrier.PositionMeters - self.PositionMeters;
        float distance = MathF.Max(0.1f, delta.Length());
        float toward = Vector3.Dot(carrier.VelocityMetersPerSecond, delta / distance);
        float closing = pursuitSpeed + MathF.Max(0, toward);
        float horizon = Math.Clamp(distance / MathF.Max(closing, 1f), 0f, 0.6f);
        return carrier.PositionMeters + carrier.VelocityMetersPerSecond * horizon;
    }

    /// <summary>Sustains the configured carrier speed factor as a downfield running intent.</summary>
    private MoveIntent CarrierAutopilot(PlayerPhysicalProperties physical)
    {
        float target = options.CarrierStartSpeedFactor * physical.MaxSprintSpeedMetersPerSecond;
        bool sprint = target > physical.MaxSpeedMetersPerSecond;
        float cap = sprint ? physical.MaxSprintSpeedMetersPerSecond : physical.MaxSpeedMetersPerSecond;
        return new MoveIntent(Math.Clamp(target / cap, 0, 1), 0, sprint);
    }

    private static RouteKind RouteAt(ulong seed)
    {
        int index = (int)(seed % 3);
        return index switch
        {
            0 => RouteKind.Slant,
            1 => RouteKind.Streak,
            _ => RouteKind.Curl
        };
    }

    private TeamId TeamOf(PlayerId player) => roster[player.Value - 1].Pose.TeamId;

    private static int SlotOf(PlayerId player) => player.Value - 1;

    private static int IndexOfEngagement(List<EngagementState> engagements, int a, int b)
    {
        for (int i = 0; i < engagements.Count; i++)
        {
            if (engagements[i].Matches(a, b) || engagements[i].Matches(b, a))
            {
                return i;
            }
        }

        return -1;
    }

    private static int IndexOfCarrierWrap(List<WrapState> wraps, int carrierSlot)
    {
        for (int i = 0; i < wraps.Count; i++)
        {
            if (wraps[i].CarrierSlot == carrierSlot)
            {
                return i;
            }
        }

        return -1;
    }

    private static int PairCount(int players) => players * (players - 1) / 2;

    private PlayerContactSnapshot[] BuildPlayers(ContactStatus[] statuses, float[] balances)
    {
        var players = new PlayerContactSnapshot[roster.Length];
        for (int slot = 0; slot < players.Length; slot++)
        {
            players[slot] = new PlayerContactSnapshot(roster[slot].Pose.PlayerId, statuses[slot], balances[slot]);
        }

        return players;
    }

    private static ContactSnapshot Projection(
        PlayerContactSnapshot[] players, List<EngagementSnapshot> engagements,
        ContactDiagnostics diagnostics) => new(
        // Immutable copies keep the published projection safe from external mutation.
        players.ToImmutableList(), engagements.ToImmutableList())
        { Diagnostics = diagnostics };

    private static ContactDiagnostics LiveDiagnostics() => new(
        ContactRepState.Live, null, TackleOutcome.None, TackleReason.None, 0,
        null, FumbleReason.None, null, null, ContestOutcome.None);

    /// <summary>The ball projection published alongside the contact projection, reusing the M2 snapshot type.</summary>
    public static PassingSnapshot BallProjection(ContactState state) => new(
        state.Ball, state.PhaseStartedTick,
        state.PassDiag with
        {
            Target = state.PassDiag.Target ?? state.Pending.Receiver,
            Style = state.PassDiag.Target.HasValue ? state.PassDiag.Style : state.Pending.Style
        })
    {
        ScheduledTransitionTick = state.RepEndTick < 0 && state.Ball.Phase == BallPhase.Preparing
                ? new SimulationTick(state.Deadline) : null
    };

    private static void Add(List<SimulationEvent> events, SimulationTick tick, SimulationEventKind kind, PlayerId player) =>
        events.Add(new SimulationEvent(tick, events.Count, kind, player));

    /// <summary>Canonical recovery-candidate order: ascending fraction, then ascending player ID.</summary>
    private sealed class RecoveryOrder : IComparer<RecoveryCandidate>
    {
        public static readonly RecoveryOrder Instance = new();

        public int Compare(RecoveryCandidate left, RecoveryCandidate right) =>
            left.Fraction != right.Fraction ? left.Fraction.CompareTo(right.Fraction)
                : left.Player.Value.CompareTo(right.Player.Value);
    }

    public byte[] EncodeForHash(ContactState state, byte[] players)
    {
        byte[] contact = JsonSerializer.SerializeToUtf8Bytes(new { options, state }, HashOptions);
        return [.. players, .. contact];
    }
}

// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Simulation.Contact;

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
    Vector3? FirstAttemptPositionMeters = null)
{
    public static ContactState Initial(ContactSnapshot projection, BallSnapshot ball, int players, ulong outcomeSeed) => new(
        projection, ball, default,
        ImmutableArray.CreateRange(new ContactStatus[players]),
        ImmutableArray.CreateRange(Filled(players, 1f)),
        [], [], ImmutableArray.CreateRange(new int[players]),
        default, 0, -1, -1, outcomeSeed);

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
internal sealed class ContactRuntime(
    ContactOptions options, PlayerInitialization[] roster, Vector2 bounds, int rate,
    ContactAttributes[]? attributes = null, PlayDefinition? playOffense = null, Vector2? fieldBounds = null)
{
    private static readonly JsonSerializerOptions HashOptions = new() { IncludeFields = true };
    private const int QuarterbackSlot = 0;
    private const int ContestedReceiverSlot = 1;
    private const float BalanceRecoveryPerTick = 0.02f;
    private const float StumbleRecoveryBalance = 0.6f;
    private const float ProtectBallIntensityScale = 0.65f;
    private const float ContactImpairedBalance = 0.35f;
    private const int MaximumRepTicks = 1500;
    private const int AfterCatchLimitTicks = 180;
    private const float LooseBallDeadSeconds = 6f;
    private const int ScriptedPassWarmupTicks = 45;
    private const float EscapeMeters = 8f;
    private const int ReEngageCooldownTicks = 30;
    private const float CoverageTrailSeconds = 0.10f;
    private const float CoverageLeverageMeters = 1.2f;

    private readonly FootballProperties _ball = FootballProperties.Reference;
    private readonly QuarterbackAttributes _quarterback = QuarterbackAttributes.Reference;
    private readonly CatchAttributes _catching = CatchAttributes.Reference;
    private readonly float _dt = 1f / rate;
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
    private readonly Dictionary<(int Blocker, int Defender), long> _reengageAt = [];
    private readonly CatchAttributes[] _catchSkills = new CatchAttributes[roster.Length];
    private readonly ContactBody[] _catchBodies = new ContactBody[roster.Length];
    private readonly CatchAttributes[] _eligibleSkills = new CatchAttributes[roster.Length];
    private readonly bool[] _eligibleDefenders = new bool[roster.Length];
    private readonly bool[] _eligibleImpaired = new bool[roster.Length];
    private readonly ContactManifold[] _passive = new ContactManifold[PairCount(roster.Length)];

    private readonly record struct BallAdvance(BallSnapshot Ball, BallIntent Pending, long Deadline);

    public ContactState Initialize()
    {
        for (int slot = 0; slot < roster.Length; slot++)
        {
            _attributes[slot] = attributes is null
                ? ContactDrill.AttributesFor(options, slot)
                : attributes[slot];
            _defenderFlags[slot] = roster[slot].Pose.TeamId.Value == 2;
            _scripted[slot] = roster[slot].ControllerId is null;
            // Only the contested receiver carries the configured catching skill; everyone else uses the
            // reference hands/tracking profile.
            _catchSkills[slot] = options.Drill == ContactDrillKind.ContestedPassing && slot == ContestedReceiverSlot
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
            ContactActionKind.Block => command.Contact.Target is { } target &&
                target != command.PlayerId && target.Value <= roster.Length &&
                roster[target.Value - 1].Pose.TeamId != TeamOf(command.PlayerId) &&
                ball.Owner != command.PlayerId,
            ContactActionKind.Shed => state.Engagements.Any(engagement =>
                engagement.DefenderSlot == SlotOf(command.PlayerId)),
            ContactActionKind.ProtectBall => ball.Owner == command.PlayerId,
            ContactActionKind.Recover => ball.Phase is BallPhase.Loose or BallPhase.Grounded,
            _ => false
        };
    }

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
        BallIntent ballAction, ReadOnlySpan<ContactIntent> contactIntents, List<SimulationEvent> events)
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
        ContactDiagnostics diagnostics = state.Projection.Diagnostics!.Value;
        bool repEnded = state.RepEndTick >= 0;

        ApplyStumbleRecovery(statuses, balances);
        BuildBodies(players, statuses, balances);

        int manifoldCount = repEnded ? 0 : ContactGeometry.Detect(_bodies, _manifolds, bounds);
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

            if (ResolveEngagement(manifold, engagements, contactIntents, players, statuses, balances,
                    events, tick, ref rng))
            {
                continue;
            }

            if (ResolveNewEngagement(manifold, engagements, contactIntents, players, statuses, balances,
                    events, tick, ref rng))
            {
                continue;
            }

            if (ResolveWrapOrAttempt(manifold, state, contactIntents, wraps, players, statuses, balances,
                    events, tick, ref rng, ref diagnostics))
            {
                continue;
            }

            _passive[passiveCount++] = manifold;
        }

        if (passiveCount > 0)
        {
            _solver.Solve(_bodies, _passive.AsSpan(0, passiveCount), _adjustments, _dt);
        }

        ExpireSeparated(engagements, wraps, players, statuses, events, tick);
        FinalizeMovement(players, statuses, balances);

        // The ball stage sees contact-finalized bodies: same-tick balance damage impairs catches and
        // recovery attempts instead of trailing one tick behind.
        BuildBodies(players, statuses, balances);

        // A down is a contact fact: publish it before any ball-outcome facts.
        Vector3? attemptAnchor = state.FirstAttemptPositionMeters;
        bool downedNow = false;
        bool endedBeforeBall = repEnded;
        if (!repEnded && diagnostics.RepState == ContactRepState.Live)
        {
            bool downed = Array.IndexOf(statuses, ContactStatus.Downed) >= 0;
            if (downed)
            {
                diagnostics = diagnostics with
                {
                    RepState = ContactRepState.Ended,
                    LastTackleOutcome = TackleOutcome.Completed,
                    LastTackleReason = TackleReason.CarrierDowned
                };
                Add(events, tick, SimulationEventKind.CarrierDowned, state.Ball.Owner ?? ContactDrill.CarrierId);
                downedNow = true;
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
            else if (attemptAnchor is { } anchor &&
                state.Ball.Owner is { } escapingCarrier &&
                Vector3.Distance(players[escapingCarrier.Value - 1].PositionMeters, anchor) >= EscapeMeters)
            {
                diagnostics = diagnostics with { RepState = ContactRepState.Ended };
                Add(events, tick, SimulationEventKind.PracticeRepEnded, escapingCarrier);
                endedBeforeBall = true;
            }
            else if (tick.Value >= MaximumRepTicks || playOffense is not null &&
                state.Ball.Owner is { Value: > 1 } && tick.Value - state.PhaseStartedTick.Value >= AfterCatchLimitTicks)
            {
                diagnostics = diagnostics with { RepState = ContactRepState.Ended };
                Add(events, tick, SimulationEventKind.PracticeRepEnded, state.Ball.Owner ?? ContactDrill.CarrierId);
                endedBeforeBall = true;
            }
        }

        BallAdvance advance = AdvanceBall(state, players, statuses, ballAction, contactIntents, events, tick,
            carrierIntensity, carrierContactExists ? carrierContact : null, ref rng, ref diagnostics,
            endedBeforeBall);

        if (downedNow && !events.Any(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded))
        {
            // The whistle blows on the down whether or not the down-moment strip left the ball loose. The ball
            // stage may already have emitted the single rep end (same-tick recovery or boundary).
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
                    e.Leverage, e.StartedTick))
                .ToList(),
            diagnostics);
        return new ContactState(
            projection, advance.Ball,
            advance.Ball.Phase == state.Ball.Phase ? state.PhaseStartedTick : tick,
            [.. statuses], [.. balances], [.. engagements], [.. wraps], state.RouteCursors,
            advance.Pending, advance.Deadline, released, repEnd, rng.State,
            attemptAnchor);
    }

    private static bool IsOutsideField(Vector3 position, Vector2 field) =>
        MathF.Abs(position.X) >= field.X || MathF.Abs(position.Y) >= field.Y;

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
    private void ExpireSeparated(List<EngagementState> engagements, List<WrapState> wraps,
        PlayerSnapshot[] players, ContactStatus[] statuses, List<SimulationEvent> events, SimulationTick tick)
    {
        int write = 0;
        for (int i = 0; i < engagements.Count; i++)
        {
            EngagementState engagement = engagements[i];
            float reach = _attributes[engagement.BlockerSlot].CollisionRadiusMeters +
                _attributes[engagement.DefenderSlot].CollisionRadiusMeters + Blocking.EngagementReachMeters;
            if (Vector3.Distance(players[engagement.BlockerSlot].PositionMeters,
                    players[engagement.DefenderSlot].PositionMeters) > reach)
            {
                _reengageAt[(engagement.BlockerSlot, engagement.DefenderSlot)] = tick.Value + ReEngageCooldownTicks;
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
            if (Vector3.Distance(players[wrap.TacklerSlot].PositionMeters,
                    players[wrap.CarrierSlot].PositionMeters) > reach)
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

    private bool ResolveEngagement(ContactManifold manifold, List<EngagementState> engagements,
        ReadOnlySpan<ContactIntent> intents, PlayerSnapshot[] players, ContactStatus[] statuses,
        float[] balances, List<SimulationEvent> events, SimulationTick tick, ref SplitMix64 rng)
    {
        int index = IndexOfEngagement(engagements, manifold.FirstSlot, manifold.SecondSlot);
        if (index < 0)
        {
            return false;
        }

        EngagementState engagement = engagements[index];
        ContactBody blocker = LiveBody(engagement.BlockerSlot, players, statuses, balances);
        ContactBody defender = LiveBody(engagement.DefenderSlot, players, statuses, balances);
        // Engagement intents are normalized: the pair keeps contesting the engagement even when the
        // submitted intent is about something else (a recover attempt, a tackle command, or no input).
        ContactIntent blockerIntent = intents[engagement.BlockerSlot].Kind == ContactActionKind.Block &&
            intents[engagement.BlockerSlot].Target == defender.Player
            ? intents[engagement.BlockerSlot]
            : ContactIntent.Block(defender.Player, intents[engagement.BlockerSlot].Aggressiveness);
        ContactIntent defenderIntent = intents[engagement.DefenderSlot].Kind == ContactActionKind.Shed
            ? intents[engagement.DefenderSlot]
            : ContactIntent.Shed(intents[engagement.DefenderSlot].Aggressiveness);
        BlockResult result = Blocking.Sustain(blocker, defender, engagement, blockerIntent, defenderIntent,
            _dt, ref rng);
        ApplyPair(result.BlockerDisplacementMeters, result.DefenderDisplacementMeters, players,
            result.BlockerStatus, result.DefenderStatus, statuses, balances,
            result.BlockerBalanceDelta, result.DefenderBalanceDelta, engagement.BlockerSlot, engagement.DefenderSlot);
        if (!result.Engaged)
        {
            engagements.RemoveAt(index);
            _reengageAt[(engagement.BlockerSlot, engagement.DefenderSlot)] = tick.Value + ReEngageCooldownTicks;
            Add(events, tick, result.Shed ? SimulationEventKind.BlockShed : SimulationEventKind.EngagementEnded,
                defender.Player);
            // The disengaged pair still resolves passively this tick so the bodies separate cleanly.
            return false;
        }

        engagements[index] = engagement with { Leverage = result.Leverage };
        return true;
    }

    /// <summary>
    /// Establishes a new blocking engagement from an explicit Block intent whose manifold appeared this tick.
    /// Returns true when the engagement was created; the pair then skips passive resolution.
    /// </summary>
    private bool ResolveNewEngagement(ContactManifold manifold, List<EngagementState> engagements,
        ReadOnlySpan<ContactIntent> intents, PlayerSnapshot[] players, ContactStatus[] statuses,
        float[] balances, List<SimulationEvent> events, SimulationTick tick, ref SplitMix64 rng)
    {
        ContactBody? blocker = BlockerWithIntent(manifold, intents);
        if (blocker is null)
        {
            return false;
        }

        int defenderSlot = manifold.FirstSlot == blocker.Value.Slot ? manifold.SecondSlot : manifold.FirstSlot;
        // A just-shed pair stays disengaged through its cooldown instead of re-engaging the same tick.
        if (_reengageAt.TryGetValue((blocker.Value.Slot, defenderSlot), out long reengageTick) &&
            tick.Value < reengageTick)
        {
            return false;
        }

        if (statuses[blocker.Value.Slot] == ContactStatus.Downed || statuses[defenderSlot] == ContactStatus.Downed)
        {
            return false;
        }

        ContactBody liveBlocker = LiveBody(blocker.Value.Slot, players, statuses, balances);
        ContactBody defender = LiveBody(defenderSlot, players, statuses, balances);
        BlockResult result = Blocking.Engage(liveBlocker, defender, intents[blocker.Value.Slot], manifold,
            _dt, ref rng);
        ApplyPair(result.BlockerDisplacementMeters, result.DefenderDisplacementMeters, players,
            result.BlockerStatus, result.DefenderStatus, statuses, balances,
            result.BlockerBalanceDelta, result.DefenderBalanceDelta, liveBlocker.Slot, defender.Slot);
        engagements.Add(new EngagementState(liveBlocker.Slot, defender.Slot, tick, result.Leverage));
        Add(events, tick, SimulationEventKind.ContactEngaged, liveBlocker.Player);
        return true;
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
        ref SplitMix64 rng, ref ContactDiagnostics diagnostics)
    {
        if (state.Ball.Owner is not { } owner)
        {
            return false;
        }

        int carrierSlot = owner.Value - 1;
        if (manifold.FirstSlot != carrierSlot && manifold.SecondSlot != carrierSlot)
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
        int existing = IndexOfCarrierWrap(wraps, carrierSlot);
        if (existing >= 0 && (wraps[existing].TacklerSlot == manifold.FirstSlot ||
                wraps[existing].TacklerSlot == manifold.SecondSlot))
        {
            WrapState wrap = wraps[existing];
            ContactBody tackler = LiveBody(wrap.TacklerSlot, finalized, statuses, balances);
            TackleResult result = Tackling.Sustain(tackler, carrier, wrap, _dt, ref rng);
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
        TackleEligibility eligibility = Tackling.Check(attemptTackler.Value, carrier, intents[attemptTackler.Value.Slot],
            manifoldThisTick: true, _dt);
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
        TackleResult attempt = Tackling.Attempt(attemptTackler.Value, carrier, intents[attemptTackler.Value.Slot],
            manifold, existing >= 0 ? wraps[existing] : default, _dt, ref rng);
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
                break;
            case TackleOutcome.BrokenByCarrier:
                Add(events, tick, SimulationEventKind.TackleBroken, carrier.Player);
                break;
        }

        if (existing >= 0)
        {
            wraps.RemoveAt(existing);
        }

        // A failed attempt leaves no sustained contact; the pair separates passively this tick.
        return false;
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

    private BallAdvance AdvanceBall(ContactState state, PlayerSnapshot[] players, ContactStatus[] statuses,
        BallIntent action, ReadOnlySpan<ContactIntent> intents, List<SimulationEvent> events, SimulationTick tick,
        float carrierIntensity, ContactBody? carrierContact, ref SplitMix64 rng,
        ref ContactDiagnostics diagnostics, bool repEnded)
    {
        BallSnapshot ball = state.Ball;
        int ownerSlot = ball.Owner is { } owner ? owner.Value - 1 : -1;
        switch (ball.Phase)
        {
            case BallPhase.Possessed when !repEnded && statuses[ownerSlot] != ContactStatus.Downed &&
                action.Kind == BallActionKind.Pass && ValidPass(action):
                ball = Possession.Attach(ball, players[ownerSlot],
                    roster[ownerSlot].PhysicalProperties.HeightMeters, BallPhase.Preparing);
                Add(events, tick, SimulationEventKind.PassPreparing, ball.Owner!.Value);
                return new BallAdvance(ball, action,
                    checked(tick.Value + Quarterback.PreparationTicks(_quarterback, rate)));
            case BallPhase.Possessed when !repEnded && statuses[ownerSlot] != ContactStatus.Downed &&
                ScriptedPassDue(state, tick):
                {
                    // The contested-passing drill throws on its own after a warmup when the quarterback is idle.
                    var scripted = new BallIntent(BallActionKind.Pass, new PlayerId(ContestedReceiverSlot + 1),
                        PassStyle.Touch);
                    ball = Possession.Attach(ball, players[ownerSlot],
                        roster[ownerSlot].PhysicalProperties.HeightMeters, BallPhase.Preparing);
                    Add(events, tick, SimulationEventKind.PassPreparing, ball.Owner!.Value);
                    return new BallAdvance(ball, scripted,
                        checked(tick.Value + Quarterback.PreparationTicks(_quarterback, rate)));
                }

            case BallPhase.Preparing when !repEnded && tick.Value >= state.Deadline:
                return new BallAdvance(
                    Release(state, players, events, tick, ref rng, carrierIntensity, carrierContact,
                        ref diagnostics), state.Pending, state.Deadline);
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
                    }, state.Pending, state.Deadline);
                }

                return new BallAdvance(
                    Possession.Attach(ball, players[ownerSlot], roster[ownerSlot].PhysicalProperties.HeightMeters,
                        ball.Phase), state.Pending, state.Deadline);
            case BallPhase.Possessed or BallPhase.Preparing:
                return new BallAdvance(
                    Possession.Attach(ball, players[ownerSlot], roster[ownerSlot].PhysicalProperties.HeightMeters,
                        ball.Phase), state.Pending, state.Deadline);
            case BallPhase.InFlight:
                return new BallAdvance(AdvanceFlight(state, players, events, tick, ref rng, ref diagnostics, repEnded),
                    state.Pending, state.Deadline);
            case BallPhase.Loose or BallPhase.Grounded:
                return new BallAdvance(
                    AdvanceLoose(state, players, statuses, events, tick, ref rng, ref diagnostics, repEnded),
                    state.Pending, state.Deadline);
            default:
                return new BallAdvance(ball, state.Pending, state.Deadline);
        }
    }

    private BallSnapshot Release(ContactState state, PlayerSnapshot[] players, List<SimulationEvent> events,
        SimulationTick tick, ref SplitMix64 rng, float carrierIntensity, ContactBody? carrierContact,
        ref ContactDiagnostics diagnostics)
    {
        PlayerSnapshot quarterback = players[QuarterbackSlot];
        float height = roster[QuarterbackSlot].PhysicalProperties.HeightMeters;
        BallSnapshot ball = state.Ball;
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

        Vector3 origin = Possession.Hand(quarterback, height) + Vector3.UnitZ * (0.24f * height);
        int targetSlot = state.Pending.Receiver is { } targetId ? targetId.Value - 1 : -1;
        PlayerSnapshot? receiver = targetSlot >= 0 ? players[targetSlot] : null;
        Vector3 target = state.Pending.TargetMeters ?? receiver!.PositionMeters +
            Vector3.UnitZ * (roster[targetSlot].PhysicalProperties.HeightMeters * 0.72f);
        PlayerSnapshot? lead = receiver is not null && !state.Pending.TargetMeters.HasValue
            ? PredictRouteVelocity(receiver, targetSlot, state.RouteCursors[targetSlot], origin,
                state.Pending.Style)
            : null;
        ThrowPlan plan = Quarterback.Plan(quarterback, origin, lead ?? receiver, target,
            state.Pending.PlacementMeters, state.Pending.Style, state.Pending.VelocityPreference,
            _quarterback, _ball, bounds, _dt, ref rng);
        Quaternion orientation = FootballPhysics.Align(plan.Velocity);
        Vector3 spin = Vector3.Transform(Vector3.UnitX, orientation) * _ball.SpiralRadiansPerSecond;
        Add(events, tick, SimulationEventKind.PossessionReleased, quarterback.PlayerId);
        Add(events, tick, SimulationEventKind.PassReleased, quarterback.PlayerId);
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

    private BallSnapshot AdvanceFlight(ContactState state, PlayerSnapshot[] players, List<SimulationEvent> events,
        SimulationTick tick, ref SplitMix64 rng, ref ContactDiagnostics diagnostics, bool repEnded)
    {
        BallSnapshot original = state.Ball;
        BallStep step = FootballPhysics.Step(original, _ball, fieldBounds ?? bounds, _dt);
        if (repEnded)
        {
            // The whistle suppresses further outcome mutations; the ball may still fall and roll visually.
            return step.Ball;
        }

        int eligibleCount = 0;
        for (int slot = 0; slot < roster.Length; slot++)
        {
            if (slot == QuarterbackSlot || !EligibleReceiver(slot))
            {
                continue;
            }

            ContactBody body = _bodies[slot];
            _catchBodies[eligibleCount] = body;
            _eligibleSkills[eligibleCount] = _catchSkills[slot];
            _eligibleDefenders[eligibleCount] = _defenderFlags[slot];
            _eligibleImpaired[eligibleCount] = body.Balance < ContactImpairedBalance ||
                body.Status == ContactStatus.Stumbled;
            eligibleCount++;
        }

        ReadOnlySpan<ContactBody> participants = _catchBodies.AsSpan(0, eligibleCount);
        ReadOnlySpan<CatchAttributes> skills = _eligibleSkills.AsSpan(0, eligibleCount);
        int count = ContestedCatching.Collect(step.SweepStart, step.SweepEnd, original.VelocityMetersPerSecond,
            participants, skills, _eligibleDefenders.AsSpan(0, eligibleCount), _candidates);
        if (count > 0)
        {
            PlayerId firstContestant = _candidates[0].Player;
            ContestResolution contest = ContestedCatching.Resolve(_candidates.AsSpan(0, count), participants,
                skills, step.Ball, _eligibleImpaired.AsSpan(0, eligibleCount), ref rng);
            diagnostics = diagnostics with
            {
                LastContestWinner = contest.Winner.Value > 0 ? contest.Winner : null,
                LastContestOutcome = contest.Outcome
            };
            Add(events, tick, SimulationEventKind.CatchOpportunity, firstContestant);
            switch (contest.Outcome)
            {
                case ContestOutcome.UncontestedCatch or ContestOutcome.ContestedCatch:
                    {
                        int winnerSlot = contest.Winner.Value - 1;
                        Add(events, tick, SimulationEventKind.CatchCompleted, contest.Winner);
                        Add(events, tick, SimulationEventKind.PossessionAcquired, contest.Winner);
                        if (playOffense is null)
                        {
                            Add(events, tick, SimulationEventKind.PracticeRepEnded, contest.Winner);
                            diagnostics = diagnostics with { RepState = ContactRepState.Ended };
                        }

                        return Possession.Attach(step.Ball with { Phase = BallPhase.Loose }, players[winnerSlot],
                            roster[winnerSlot].PhysicalProperties.HeightMeters, BallPhase.Possessed);
                    }

                case ContestOutcome.Interception:
                    {
                        int winnerSlot = contest.Winner.Value - 1;
                        Add(events, tick, SimulationEventKind.Interception, contest.Winner);
                        Add(events, tick, SimulationEventKind.PossessionAcquired, contest.Winner);
                        Add(events, tick, SimulationEventKind.PracticeRepEnded, contest.Winner);
                        diagnostics = diagnostics with { RepState = ContactRepState.Ended };
                        return Possession.Attach(step.Ball with { Phase = BallPhase.Loose }, players[winnerSlot],
                            roster[winnerSlot].PhysicalProperties.HeightMeters, BallPhase.Possessed);
                    }

                case ContestOutcome.PassDeflected:
                    Add(events, tick, SimulationEventKind.PassDefended,
                        contest.Deflector ?? firstContestant);
                    return step.Ball with
                    {
                        Phase = BallPhase.Loose,
                        VelocityMetersPerSecond = contest.DeflectionVelocityMetersPerSecond
                    };
                default:
                    Add(events, tick, SimulationEventKind.CatchFailed, firstContestant);
                    return step.Ball with
                    {
                        Phase = BallPhase.Loose,
                        VelocityMetersPerSecond = original.VelocityMetersPerSecond * 0.28f,
                        PositionMeters = step.SweepEnd
                    };
            }
        }

        if (step.OutOfBounds)
        {
            Add(events, tick, SimulationEventKind.BallOut, ContactDrill.CarrierId);
            Add(events, tick, SimulationEventKind.PracticeRepEnded, ContactDrill.CarrierId);
            diagnostics = diagnostics with { RepState = ContactRepState.Ended };
            return step.Ball with { Phase = BallPhase.Dead };
        }

        if (step.GroundContact)
        {
            Add(events, tick, SimulationEventKind.BallGrounded, ContactDrill.CarrierId);
            if (playOffense is not null)
            {
                return EndIncomplete(step.Ball, events, tick, ref diagnostics);
            }

            return step.Ball with { Phase = BallPhase.Loose };
        }

        if (state.ReleasedTick >= 0 && tick.Value - state.ReleasedTick >= 10 * rate)
        {
            Add(events, tick, SimulationEventKind.PracticeRepEnded, ContactDrill.CarrierId);
            diagnostics = diagnostics with { RepState = ContactRepState.Ended };
            return step.Ball with { Phase = BallPhase.Dead, VelocityMetersPerSecond = Vector3.Zero };
        }

        return step.Ball;
    }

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

    private BallSnapshot AdvanceLoose(ContactState state, PlayerSnapshot[] players, ContactStatus[] statuses,
        List<SimulationEvent> events, SimulationTick tick, ref SplitMix64 rng,
        ref ContactDiagnostics diagnostics, bool repEnded)
    {
        BallSnapshot original = state.Ball;
        BallStep step = FootballPhysics.Step(original, _ball, fieldBounds ?? bounds, _dt);
        if (repEnded)
        {
            return step.Ball;
        }

        // A tipped or dropped forward pass is still incomplete on first ground contact.
        // Loose-ball recovery in this practice mode is reserved for fumbles.
        if (playOffense is not null && diagnostics.LastContestOutcome is
            ContestOutcome.PassDeflected or ContestOutcome.DroppedContest or ContestOutcome.ContactIncompletion)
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
                return step.Ball;
            }

            return EndIncomplete(step.Ball, events, tick, ref diagnostics);
        }

        int count = 0;
        for (int slot = 0; slot < roster.Length; slot++)
        {
            if (statuses[slot] == ContactStatus.Downed)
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
                Add(events, tick, SimulationEventKind.BallRecovered, recovery.Recoverer);
                Add(events, tick, SimulationEventKind.PossessionAcquired, recovery.Recoverer);
                Add(events, tick, SimulationEventKind.PracticeRepEnded, recovery.Recoverer);
                diagnostics = diagnostics with
                {
                    RepState = ContactRepState.Ended,
                    LastRecoverer = recovery.Recoverer
                };
                return Possession.Attach(step.Ball with { Phase = BallPhase.Loose },
                    players[recovery.WinnerSlot], roster[recovery.WinnerSlot].PhysicalProperties.HeightMeters,
                    BallPhase.Possessed);
            }
        }

        if (step.OutOfBounds)
        {
            Add(events, tick, SimulationEventKind.BallOut, ContactDrill.CarrierId);
            Add(events, tick, SimulationEventKind.PracticeRepEnded, ContactDrill.CarrierId);
            diagnostics = diagnostics with { RepState = ContactRepState.Ended };
            return step.Ball with { Phase = BallPhase.Dead };
        }

        if (step.Ball.VelocityMetersPerSecond.LengthSquared() < 0.0001f &&
            tick.Value - state.PhaseStartedTick.Value >= LooseBallDeadSeconds * rate)
        {
            Add(events, tick, SimulationEventKind.PracticeRepEnded, ContactDrill.CarrierId);
            diagnostics = diagnostics with { RepState = ContactRepState.Ended };
            return step.Ball with { Phase = BallPhase.Dead };
        }

        return step.Ball;
    }

    /// <summary>Projects the receiver's route over the throw horizon so the release leads the route cut.</summary>
    private PlayerSnapshot PredictRouteVelocity(PlayerSnapshot receiver, int slot, int cursor, Vector3 origin,
        PassStyle style)
    {
        PlayAssignment? assignment = playOffense?.Assignments[slot];
        if (assignment is not null && assignment.Kind is not (AssignmentKind.PassRoute or AssignmentKind.CheckRelease))
        {
            return receiver;
        }

        float horizontalRange = Vector2.Distance(new(origin.X, origin.Y),
            new(receiver.PositionMeters.X, receiver.PositionMeters.Y));
        float nominalHorizontalSpeed = style switch { PassStyle.Bullet => 24, PassStyle.Lob => 11, _ => 17 };
        float horizon = Math.Clamp(horizontalRange / nominalHorizontalSpeed, 0.15f, 2f);
        PlayerPhysicalProperties physical = roster[slot].PhysicalProperties;
        RouteKind route = assignment?.Route ?? RouteAt(options.Seed);
        Vector3 projected = ReceiverRoutes.Predict(route, roster[slot].Pose.PositionMeters,
            receiver, cursor, horizon, physical);
        Vector3 velocity = Vector3.Lerp(receiver.VelocityMetersPerSecond,
            (projected - receiver.PositionMeters) / horizon, 0.7f);
        return new PlayerSnapshot(receiver.EntityId, receiver.PlayerId, receiver.TeamId,
            receiver.PositionMeters, velocity, receiver.HeadingRadians);
    }

    private bool ValidPass(BallIntent action) =>
        (action.Receiver is null || (action.Receiver.Value.Value is >= 2 and var id &&
            id <= roster.Length && roster[id - 1].Pose.TeamId.Value == 1 && EligibleReceiver(id - 1))) &&
        (fieldBounds is not { } field || action.TargetMeters is not { } target ||
            !IsOutsideField(target, field) && target.Z is >= 0.15f and <= 4f);

    private bool EligibleReceiver(int slot) => playOffense is null || slot >= playOffense.Slots.Count ||
        playOffense.Slots[slot].Eligible;

    /// <summary>Warmup window before an idle contested-passing quarterback throws on his own.</summary>
    private bool ScriptedPassDue(ContactState state, SimulationTick tick) =>
        options.Drill == ContactDrillKind.ContestedPassing &&
        state.RepEndTick < 0 && tick.Value >= ScriptedPassWarmupTicks;

    private void FinalizeMovement(PlayerSnapshot[] players, ContactStatus[] statuses, float[] balances)
    {
        for (int slot = 0; slot < players.Length; slot++)
        {
            ContactAdjustment adjustment = _adjustments[slot];
            Vector3 position = players[slot].PositionMeters + adjustment.PositionCorrectionMeters;
            position = new Vector3(
                Math.Clamp(position.X, -bounds.X, bounds.X), Math.Clamp(position.Y, -bounds.Y, bounds.Y), 0);
            Vector3 velocity = players[slot].VelocityMetersPerSecond + adjustment.VelocityAdjustmentMetersPerSecond;
            float cap = roster[slot].PhysicalProperties.MaxSprintSpeedMetersPerSecond * 1.1f;
            velocity = velocity.Length() > cap ? velocity * (cap / velocity.Length()) : velocity;
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) ||
                !float.IsFinite(velocity.X) || !float.IsFinite(velocity.Y) || !float.IsFinite(velocity.Z))
            {
                throw new ArgumentException("Contact-finalized player state must stay finite.");
            }

            players[slot] = new PlayerSnapshot(players[slot].EntityId, players[slot].PlayerId,
                players[slot].TeamId, position, velocity, players[slot].HeadingRadians);
            balances[slot] = Math.Clamp(
                balances[slot] + adjustment.BalanceDelta +
                (adjustment.BalanceDelta == 0 ? BalanceRecoveryPerTick : 0), 0, 1);
        }
    }

    private static void ApplyStumbleRecovery(ContactStatus[] statuses, float[] balances)
    {
        for (int slot = 0; slot < statuses.Length; slot++)
        {
            if (statuses[slot] == ContactStatus.Stumbled && balances[slot] >= StumbleRecoveryBalance)
            {
                statuses[slot] = ContactStatus.Open;
            }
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
        new PassDiagnostics(
            Target: state.Pending.Receiver, Style: state.Pending.Style, AimMeters: default,
            ReleasePositionMeters: default, ReleaseVelocityMetersPerSecond: default,
            PredictedLandingMeters: default, FlightSeconds: 0, ThrowDistanceMeters: 0,
            ClosestApproachMeters: -1, Outcome: PassOutcome.None, Reason: CatchReason.None,
            CatchKind: CatchKind.None))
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

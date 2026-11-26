// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>Committed play-intelligence state: the underlying contact/ball state plus the QB decision trace.</summary>
internal sealed record PlayState(
    ContactState Contact,
    DecisionTrace Decision,
    PlayerId BallHandler,
    long DecisionTick);

/// <summary>
/// M4-04 integration runtime. Plans every participant's intent from assignments against the prior committed
/// snapshot, then drives the M3 contact/ball pipeline. Offensive and defensive policies read only committed
/// geometry; the runtime maps defensive local slots onto the shared 0-21 roster and publishes the
/// intelligence projection.
/// </summary>
internal sealed class PlayRuntime
{
    private const int OffenseCount = 11;
    private const int QuarterbackSlot = 0;
    private const int CheckReleaseTicks = 42;

    private readonly PlayOptions _options;
    private readonly PlayerInitialization[] _roster;
    private readonly PlaySlot[] _rosterSlots;
    private readonly PlayAssignment[] _rosterAssignments;
    private readonly ContactRuntime _contact;
    private readonly float _dt;
    private readonly PlayerAssignmentSnapshot[] _assignmentRows;

    public PlayRuntime(PlayOptions options, PlayerInitialization[] roster, Vector2 bounds, int rate)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _dt = 1f / rate;
        _roster = roster;
        _rosterSlots = new PlaySlot[roster.Length];
        _rosterAssignments = new PlayAssignment[roster.Length];
        _assignmentRows = new PlayerAssignmentSnapshot[roster.Length];
        var attributes = new ContactAttributes[roster.Length];
        for (int slot = 0; slot < roster.Length; slot++)
        {
            bool offense = slot < OffenseCount;
            PlayDefinition definition = offense ? options.Offense : options.Defense;
            int local = offense ? slot : slot - OffenseCount;
            PlaySlot source = definition.Slots[local];
            PlayAssignment assignment = definition.Assignments[local];
            // Remap definition-local indices onto the shared roster: offense keeps 0-10, defense maps to 11-21
            // with man-coverage targets pointing at the offense's roster slots.
            _rosterSlots[slot] = new PlaySlot(offense ? local : slot, source.Role, source.AlignmentMeters,
                source.Eligible);
            _rosterAssignments[slot] = assignment with
            {
                Slot = offense ? local : slot,
                TargetSlot = assignment.TargetSlot < 0 ? -1 : assignment.TargetSlot
            };
            attributes[slot] = ContactAttributesFor(source.Role, offense);
        }

        // The play uses the generic contact/ball pipeline with per-role contact attributes.
        var contactOptions = ContactDrill.Resolve(new ContactOptions(ContactDrillKind.CarrierContact,
            Seed: options.Seed, Defenders: 1));
        FieldDimensions field = FieldDimensions.Reference;
        var fieldBounds = new Vector2((float)field.EndLineXMeters, (float)field.SidelineYMeters);
        _contact = new ContactRuntime(contactOptions, roster, bounds, rate, attributes, options.Offense, fieldBounds);
    }

    public PlayState Initialize() => new(_contact.Initialize(), DecisionTrace.None, default, 0);

    /// <summary>Execution-time legality for a human ball action: the driven quarterback may throw a held ball.</summary>
    public bool AllowsBall(PlayState state, CommandEnvelope command) =>
        _contact.AllowsBall(state.Contact, command);

    public bool Allows(PlayState state, CommandEnvelope command)
    {
        if (IsEnded(state))
        {
            return false;
        }

        int slot = command.PlayerId.Value - 1;
        if (slot < OffenseCount && (slot != QuarterbackSlot || !_options.ScriptedQuarterback) &&
            state.Contact.Ball.Owner != command.PlayerId)
        {
            return false;
        }

        return _contact.Allows(state.Contact, command);
    }

    public static bool IsEnded(PlayState state) => state.Contact.RepEndTick >= 0;

    /// <summary>True when the driven quarterback currently owns the ball and the scripted policy is overridden.</summary>
    public static bool QuarterbackControlled(PlayState state, PlayerId player) =>
        player.Value == QuarterbackSlot + 1 && state.Contact.Ball.Owner == player &&
        state.Contact.Ball.Phase is BallPhase.Possessed;

    /// <summary>
    /// Plans every participant for the tick. Returns the quarterback's ball action (a throw) when the read
    /// produces one; all movement and contact intents are written into the shared arrays for locomotion.
    /// </summary>
    public PlayState Plan(PlayState state, MatchSnapshot previous, SimulationTick tick, MoveIntent[] moves,
        ContactIntent[] contacts, ReadOnlySpan<bool> commanded, out BallIntent action)
    {
        action = default;
        if (IsEnded(state))
        {
            return state;
        }

        DecisionTrace decision = state.Decision;
        PlayerId handler = new(QuarterbackSlot + 1);
        ContactState contact = state.Contact;
        ImmutableArray<int>.Builder? routes = null;
        BallSnapshot ball = contact.Ball;
        Span<int> blockTargets = stackalloc int[OffenseCount];
        OffensePolicy.AssignBlocks(_options.Offense, previous, blockTargets);
        for (int slot = 0; slot < _roster.Length; slot++)
        {
            if (commanded[slot])
            {
                // A human-commanded participant keeps the admitted intents; the policy fills the rest.
                continue;
            }

            if (slot == QuarterbackSlot)
            {
                if (!_options.ScriptedQuarterback || ball.Owner != handler || ball.Phase != BallPhase.Possessed)
                {
                    continue;
                }

                PlayIntent plan = OffensePolicy.PlanQuarterback(_options, previous, (int)tick.Value, out decision);
                moves[slot] = plan.Move;
                contacts[slot] = plan.Contact;
                if (plan.Ball.Kind == BallActionKind.Pass)
                {
                    action = plan.Ball;
                }

            }
            else if (slot < OffenseCount)
            {
                if (ball.Owner?.Value == slot + 1)
                {
                    moves[slot] = new MoveIntent(1, 0, Sprint: true);
                    continue;
                }

                PlayAssignment assignment = _rosterAssignments[slot];
                bool trackingPass = ball.Phase == BallPhase.InFlight && contact.Pending.Receiver?.Value == slot + 1;
                bool runningRoute = assignment.Kind == AssignmentKind.PassRoute ||
                    assignment.Kind == AssignmentKind.CheckRelease && (trackingPass || contact.RouteCursors[slot] > 0 ||
                        tick.Value >= CheckReleaseTicks || ball.Phase is BallPhase.InFlight or BallPhase.Loose);
                if (runningRoute)
                {
                    PlayerSnapshot receiver = previous.Players[slot];
                    PlayerPhysicalProperties physical = _roster[slot].PhysicalProperties;
                    Vector3? intercept = trackingPass ? ReceiverRoutes.Intercept(ball, receiver, physical, _dt) : null;
                    RouteStep route = ReceiverRoutes.Plan(assignment.Route, _roster[slot].Pose.PositionMeters,
                        receiver, contact.RouteCursors[slot], physical, intercept);
                    moves[slot] = route.Intent;
                    if (route.Index != contact.RouteCursors[slot])
                    {
                        (routes ??= contact.RouteCursors.ToBuilder())[slot] = route.Index;
                    }
                }
                else
                {
                    PlayIntent plan = OffensePolicy.Plan(assignment, _rosterSlots[slot], previous, slot,
                        (int)tick.Value, blockTargets[slot]);
                    moves[slot] = plan.Move;
                    contacts[slot] = plan.Contact;
                }
            }
            else
            {
                PlayerSnapshot defender = previous.Players[slot];
                AssignmentKind assignment = _rosterAssignments[slot].Kind;
                bool readBall = ball.Phase == BallPhase.InFlight &&
                    assignment is AssignmentKind.ManCover or AssignmentKind.ZoneCover &&
                    Vector3.DistanceSquared(ball.PositionMeters, defender.PositionMeters) <= 36f;
                if (readBall && ReceiverRoutes.Intercept(ball, defender, _roster[slot].PhysicalProperties, _dt)
                        is { } intercept)
                {
                    moves[slot] = DefensePolicy.BreakOnPass(defender, intercept);
                    continue;
                }

                DefenseIntent plan = ball.Owner is { Value: > 1 and <= OffenseCount } ||
                    ball.Owner == handler && previous.Players[QuarterbackSlot].PositionMeters.X >= 0
                    ? DefensePolicy.ChaseCarrier(defender, previous.Players[ball.Owner!.Value.Value - 1])
                    : DefensePolicy.Plan(_rosterAssignments[slot], _rosterSlots[slot], previous,
                        slot, _options.Shell, (int)tick.Value);
                moves[slot] = plan.Move;
                contacts[slot] = plan.Contact;
            }
        }

        if (routes is not null)
        {
            contact = contact with { RouteCursors = routes.ToImmutable() };
        }

        return state with { Contact = contact, Decision = decision, BallHandler = handler, DecisionTick = tick.Value };
    }

    /// <summary>Advances the contact/ball pipeline; callers publish the mutated player poses.</summary>
    public PlayState Advance(PlayState state, MatchSnapshot previous, PlayerSnapshot[] players, SimulationTick tick,
        BallIntent action, ReadOnlySpan<ContactIntent> contacts, List<SimulationEvent> events)
    {
        if (IsEnded(state))
        {
            for (int slot = 0; slot < players.Length; slot++)
            {
                players[slot] = previous.Players[slot];
            }

            return state;
        }

        ContactState contact = _contact.Advance(state.Contact, previous, players, tick, action, contacts, events);
        DecisionTrace decision = events.Exists(static fact => fact.Kind == SimulationEventKind.PassPreparing) &&
            state.Decision is not (DecisionTrace.Throw or DecisionTrace.CheckDown)
            ? DecisionTrace.Throw : state.Decision;
        return state with { Contact = contact, Decision = decision, BallHandler = contact.Ball.Owner ?? state.BallHandler };
    }

    /// <summary>The intelligence projection published alongside the proven contact and ball projections.</summary>
    public IntelligenceSnapshot Projection(PlayState state)
    {
        for (int slot = 0; slot < _roster.Length; slot++)
        {
            PlayAssignment assignment = _rosterAssignments[slot];
            DecisionTrace decision = slot == QuarterbackSlot ? state.Decision : DecisionTrace.None;
            _assignmentRows[slot] = new PlayerAssignmentSnapshot(
                _roster[slot].Pose.PlayerId, assignment.Kind, assignment.TargetSlot, assignment.Route,
                decision, assignment.DepthMeters);
        }

        return new IntelligenceSnapshot([.. _assignmentRows], state.BallHandler, state.Decision);
    }

    private static ContactAttributes ContactAttributesFor(PositionRole role, bool offense) => role switch
    {
        PositionRole.Quarterback => ContactProfiles.Quarterback,
        PositionRole.RunningBack or PositionRole.Fullback => ContactProfiles.RunningBack,
        PositionRole.Receiver or PositionRole.TightEnd when offense => ContactProfiles.WideReceiver,
        PositionRole.Cornerback or PositionRole.Safety => ContactProfiles.WideReceiver,
        PositionRole.Linebacker => ContactProfiles.Linebacker,
        PositionRole.End or PositionRole.DefensiveTackle => ContactProfiles.DefensiveLineman,
        _ => ContactProfiles.OffensiveLineman
    };

    private static readonly System.Text.Json.JsonSerializerOptions HashOptions = new() { IncludeFields = true };

    /// <summary>Canonical play state bytes for replay hashing (players + policy decision + contact state).</summary>
    public byte[] EncodeForHash(PlayState state, byte[] players)
    {
        byte[] contact = _contact.EncodeForHash(state.Contact, players);
        byte[] play = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
            new { options = _options, decision = state.Decision, handler = state.BallHandler.Value }, HashOptions);
        return [.. contact, .. play];
    }
}

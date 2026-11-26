// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;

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

    private readonly PlayOptions _options;
    private readonly PlayerInitialization[] _roster;
    private readonly PlaySlot[] _rosterSlots;
    private readonly PlayAssignment[] _rosterAssignments;
    private readonly ContactRuntime _contact;
    private readonly MoveIntent[] _moves;
    private readonly ContactIntent[] _contacts;
    private readonly bool[] _commanded;
    private readonly PlayerAssignmentSnapshot[] _assignmentRows;
    private readonly BallIntent[] _ballActions = new BallIntent[OffenseCount];

    public PlayRuntime(PlayOptions options, PlayerInitialization[] roster, Vector2 bounds, int rate)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _roster = roster;
        _rosterSlots = new PlaySlot[roster.Length];
        _rosterAssignments = new PlayAssignment[roster.Length];
        _moves = new MoveIntent[roster.Length];
        _contacts = new ContactIntent[roster.Length];
        _commanded = new bool[roster.Length];
        Array.Fill(_commanded, true);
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
        _contact = new ContactRuntime(contactOptions, roster, bounds, rate, attributes);
    }

    public PlayState Initialize() => new(_contact.Initialize(), DecisionTrace.None, default, 0);

    /// <summary>Execution-time legality for a human ball action: the driven quarterback may throw a held ball.</summary>
    public bool AllowsBall(PlayState state, CommandEnvelope command) =>
        _contact.AllowsBall(state.Contact, command);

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
        DecisionTrace decision = state.Decision;
        PlayerId handler = new(QuarterbackSlot + 1);
        for (int slot = 0; slot < _roster.Length; slot++)
        {
            if (commanded[slot])
            {
                // A human-commanded participant keeps the admitted intents; the policy fills the rest.
                continue;
            }

            if (slot == QuarterbackSlot)
            {
                BallSnapshot ball = previous.Passing?.Ball ?? default;
                bool owns = ball.Owner?.Value == QuarterbackSlot + 1 &&
                    ball.Phase is BallPhase.Possessed or BallPhase.Preparing;
                if (!owns)
                {
                    // Once the ball has left the quarterback, the committed read is frozen and the policy
                    // stops issuing ball decisions.
                    _moves[slot] = default;
                    _contacts[slot] = default;
                    continue;
                }

                if (ball.Phase == BallPhase.Preparing)
                {
                    // The release is already scheduled; hold the pocket without re-deciding.
                    _moves[slot] = default;
                    _contacts[slot] = default;
                    continue;
                }

                PlayIntent plan = OffensePolicy.PlanQuarterback(_options, previous, (int)tick.Value, out decision);
                _moves[slot] = plan.Move;
                _contacts[slot] = plan.Contact;
                if (plan.Ball.Kind == BallActionKind.Pass)
                {
                    action = plan.Ball;
                }

                handler = _roster[slot].Pose.PlayerId;
            }
            else if (slot < OffenseCount)
            {
                PlayIntent plan = OffensePolicy.Plan(_rosterAssignments[slot], _rosterSlots[slot], previous, slot,
                    (int)tick.Value);
                _moves[slot] = plan.Move;
                _contacts[slot] = plan.Contact;
            }
            else
            {
                DefenseIntent plan = DefensePolicy.Plan(_rosterAssignments[slot], _rosterSlots[slot], previous,
                    slot, _options.Shell, (int)tick.Value);
                _moves[slot] = plan.Move;
                _contacts[slot] = plan.Contact;
            }
        }

        for (int slot = 0; slot < _roster.Length; slot++)
        {
            if (commanded[slot])
            {
                // A human-commanded participant keeps the admitted intents; the policy must not overwrite.
                continue;
            }

            moves[slot] = _moves[slot];
            contacts[slot] = _contacts[slot];
        }

        return state with { Decision = decision, BallHandler = handler, DecisionTick = tick.Value };
    }

    /// <summary>Advances the contact/ball pipeline; callers publish the mutated player poses.</summary>
    public PlayState Advance(PlayState state, MatchSnapshot previous, PlayerSnapshot[] players, SimulationTick tick,
        BallIntent action, ReadOnlySpan<ContactIntent> contacts, List<SimulationEvent> events)
    {
        // Pass through to the contact runtime with every slot explicitly commanded (no drill autopilot).
        ContactState contact = _contact.Advance(state.Contact, previous, players, tick, action, contacts, events);
        return state with { Contact = contact };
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

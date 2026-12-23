// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using System.Text.Json;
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
    long DecisionTick,
    bool ScrambleCommitted = false,
    ImmutableArray<PlayerDecisionDiagnostic> Diagnostics = default,
    bool QuarterbackCrossedLineOfScrimmage = false,
    bool ForwardPassThrown = false,
    MatchSnapshot? CommittedSnapshot = null,
    long HandoffTick = -1,
    bool CarryAssistReleased = false,
    long PumpTick = -1,
    ImmutableArray<PressState> Press = default,
    ImmutableArray<BackReadSnapshot> BackReads = default);

/// <summary>
/// M4/M5 integration runtime. Plans every participant's intent from assignments against the prior committed
/// snapshot, then drives the M3 contact/ball pipeline. Offensive and defensive policies read only committed
/// geometry; the runtime maps defensive local slots onto the shared 0-21 roster, resolves role capabilities,
/// classifies quarterback sacks, and optionally publishes structured decision diagnostics without altering hashes.
/// </summary>
internal sealed partial class PlayRuntime
{
    private const int OffenseCount = 11;
    private const int QuarterbackSlot = 0;
    // A user-controlled back keeps carrying the design for 0.75 s after the handoff unless the stick takes over.
    private const int CarryAssistTicks = 45;
    private const float CarryAssistFadeStart = 2f / 3f;
    private const float DeliberateCarryInput = 0.5f;

    private readonly PlayOptions _options;
    private readonly ScrimmageFrame? _frame;
    private readonly PlayerInitialization[] _roster;
    private readonly PlaySlot[] _rosterSlots;
    private readonly PlayAssignment[] _rosterAssignments;
    private readonly PlayerPhysicalProperties[] _physicals;
    private readonly PlayerIntelligenceProfile[] _intelligence;
    private readonly CatchAttributes[] _catches;
    private readonly Vector2[] _initialOffenseAlignments;
    private readonly CoverageShell _effectiveShell;
    private readonly (float MinY, float MaxY)?[]? _deepZoneLanes;
    private readonly ContactRuntime _contact;
    private readonly ContactAttributes[] _carrierContacts;
    private readonly Vector2 _looseBounds;
    private readonly Vector3[] _ballPath = new Vector3[LooseBall.PathTicks + 1];
    private readonly float _dt;
    private readonly PlayerId? _handoffTarget;
    private readonly PlayerAssignmentSnapshot[] _assignmentRows;
    private readonly int[] _routeCursorsScratch;
    private readonly PlayerDecisionDiagnostic[] _diagnosticsScratch;
    private readonly LiveCoverage? _coverage;
    private readonly SnapResult _snap;
    private readonly bool _exchanges;
    private readonly PressCoverage? _press;
    private readonly BackProtection? _backs;
    private const int RunPassOptionMeshTicks = 40;

    public PlayRuntime(PlayOptions options, PlayerInitialization[] roster, Vector2 bounds, int rate)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = RouteMoves.Choose(PlayDrill.Freeze(options));
        _handoffTarget = PlayDrill.HandoffTarget(_options.Offense);
        _snap = SnapExchange.For(_options);
        // A back to meet, or to look like meeting, and either the played game or a concept that has no other plan.
        _exchanges = BallExchange.BackSlot(_options.Offense) > 0 && (_options.SkilledMovement || BallExchange.Plans(_options.Offense));
        _dt = 1f / rate;
        _roster = roster;

        RoleAbilityProfiles.ResolvedRoster resolved = RoleAbilityProfiles.Resolve(_options);
        _rosterSlots = resolved.Slots;
        _rosterAssignments = resolved.Assignments;
        _physicals = resolved.Physicals;
        _intelligence = resolved.Intelligence;
        _catches = resolved.Catches;
        _effectiveShell = resolved.EffectiveShell;
        _deepZoneLanes = ResolveDeepZoneLanes(DefensiveStrength.AlignDefense(_options, out _));
        _assignmentRows = new PlayerAssignmentSnapshot[roster.Length];
        _routeCursorsScratch = new int[roster.Length];
        _diagnosticsScratch = new PlayerDecisionDiagnostic[roster.Length];

        _frame = _options.UsesFullField
            ? ScrimmageFrame.For(_options)
            : null;
        _initialOffenseAlignments = new Vector2[OffenseCount];
        for (int i = 0; i < OffenseCount && i < _rosterSlots.Length; i++)
        {
            Vector3? playPosition = _frame?.ToPlay(_roster[i].Pose.PositionMeters);
            _initialOffenseAlignments[i] = playPosition is { } point
                ? new Vector2(point.X, point.Y)
                : _rosterSlots[i].AlignmentMeters;
        }

        // The play uses the generic contact/ball pipeline with per-role contact, catch, and QB attributes.
        var contactOptions = ContactDrill.Resolve(new ContactOptions(ContactDrillKind.CarrierContact,
            Seed: _options.Seed, Defenders: 1));
        FieldDimensions field = FieldDimensions.Reference;
        var fieldBounds = new Vector2((float)field.EndLineXMeters, (float)field.SidelineYMeters);
        _looseBounds = fieldBounds;
        _contact = new ContactRuntime(
            contactOptions, roster, bounds, rate,
            attributes: resolved.Contacts,
            playOffense: _options.Offense,
            fieldBounds: fieldBounds,
            catchSkills: resolved.Catches,
            quarterbackAttributes: resolved.Quarterback,
            scrimmage: _frame,
            skilledMovement: _options.SkilledMovement,
            snapReadyTick: _snap.ReadyTick);
        _carrierContacts = resolved.Contacts;
        _coverage = InitializeCoverage();
        _backs = BackProtection.For(_options, resolved.Intelligence, resolved.Physicals);
        _press = PressCoverage.For(_options, resolved, Array.ConvertAll(roster, static player => player.Pose.PlayerId));
    }

    private static (float MinY, float MaxY)?[]? ResolveDeepZoneLanes(PlayDefinition defense)
    {
        // A v1 call without a legacy shell can partition split-field or quarters coverage by its landmarks.
        if (defense.Shell.HasValue)
        {
            return null;
        }

        float sideline = (float)FieldDimensions.Reference.SidelineYMeters;
        var deep = defense.Assignments
            .Select(static (assignment, index) => (Assignment: assignment, Index: index))
            .Where(static entry => entry.Assignment.Kind == AssignmentKind.ZoneCover &&
                entry.Assignment.DepthMeters >= 15f)
            .OrderBy(static entry => entry.Assignment.ZoneCenter.Y)
            .ToArray();
        if (deep.Length < 3 || deep.Any(entry => MathF.Abs(entry.Assignment.ZoneCenter.Y) >= sideline) ||
            deep.Select(static entry => entry.Assignment.ZoneCenter.Y).Distinct().Count() != deep.Length)
        {
            return null;
        }

        var lanes = new (float MinY, float MaxY)?[defense.Slots.Count];
        for (int i = 0; i < deep.Length; i++)
        {
            float center = deep[i].Assignment.ZoneCenter.Y;
            float minY = i == 0 ? -sideline : (deep[i - 1].Assignment.ZoneCenter.Y + center) * 0.5f;
            float maxY = i == deep.Length - 1 ? sideline :
                MathF.BitDecrement((center + deep[i + 1].Assignment.ZoneCenter.Y) * 0.5f);
            lanes[deep[i].Index] = (minY, maxY);
        }

        return lanes;
    }

    public PlayState Initialize()
    {
        ContactState initialContact = _contact.Initialize();
        var initialState = new PlayState(initialContact, DecisionTrace.None, default, 0, Press: _press?.Initial ?? [], BackReads: _backs?.Initial ?? []);
        MatchSnapshot initialSnapshot = new(
            new MatchId(1),
            default,
            Array.ConvertAll(_roster, static player => player.Pose),
            ContactRuntime.BallProjection(initialContact),
            initialContact.Projection,
            Projection(initialState));
        return initialState with { CommittedSnapshot = initialSnapshot };
    }

    /// <summary>Execution-time legality for a human ball action: enforces forward-pass eligibility and throwaway rules.</summary>
    public bool AllowsBall(PlayState state, CommandEnvelope command)
    {
        if (!_contact.AllowsBall(state.Contact, command))
        {
            return false;
        }

        if (command.Ball.Kind == BallActionKind.Handoff && _options.Offense.Kind == PlayKind.Run)
        {
            return command.Ball.Receiver == _handoffTarget;
        }

        if (command.Ball.Kind == BallActionKind.PumpFake)
        {
            return !state.QuarterbackCrossedLineOfScrimmage && !state.ForwardPassThrown &&
                (state.PumpTick < 0 || command.IntendedTick.Value - state.PumpTick >= PocketPlay.PumpCooldownTicks);
        }

        if (command.Ball.Kind != BallActionKind.Pass)
        {
            return true;
        }

        if (state.CommittedSnapshot is not { } committed)
        {
            return !state.QuarterbackCrossedLineOfScrimmage && !state.ForwardPassThrown;
        }

        return AllowsPass(state, committed, command.Ball);
    }

    private bool AllowsPass(PlayState state, MatchSnapshot committed, BallIntent pass)
    {
        if (pass.Receiver is { } target)
        {
            return ForwardPassEligibility.IsEligibleReceiver(_options, target) &&
                ForwardPassEligibility.CanThrowForwardPassAuthoritative(_options, committed,
                    state.QuarterbackCrossedLineOfScrimmage, state.ForwardPassThrown);
        }

        if (ForwardPassEligibility.IsOutOfBoundsThrowaway(pass))
        {
            ThrowawayLegality legality = ForwardPassEligibility.EvaluateThrowawayAuthoritative(_options, committed,
                pass, state.QuarterbackCrossedLineOfScrimmage, state.ForwardPassThrown);
            return ForwardPassEligibility.IsLegalThrowaway(legality);
        }

        return ForwardPassEligibility.CanThrowForwardPassAuthoritative(_options, committed,
            state.QuarterbackCrossedLineOfScrimmage, state.ForwardPassThrown);
    }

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
    /// Plans every participant for the tick. Returns the quarterback's ball action (a throw or handoff) when the
    /// policy produces one; all movement and contact intents are written into the shared arrays for locomotion.
    /// </summary>
    public PlayState Plan(PlayState state, MatchSnapshot previous, SimulationTick tick, MoveIntent[] moves,
        ContactIntent[] contacts, ReadOnlySpan<bool> commanded, BallIntent requestedAction, out BallIntent action)
    {
        action = default;
        if (IsEnded(state))
        {
            return state;
        }

        DecisionTrace decision = state.Decision;
        bool commandedByBall = false;
        bool scrambleCommitted = state.ScrambleCommitted;
        bool carryAssistReleased = state.CarryAssistReleased;
        PlayerId handler = state.Contact.Ball.Owner ?? new PlayerId(QuarterbackSlot + 1);
        ContactState contact = state.Contact;
        MatchSnapshot worldSnapshot = previous;
        ImmutableArray<int>.Builder? routes = null;
        BallSnapshot ball = contact.Ball;
        bool tippedPass = ball.Phase == BallPhase.InFlight && contact.TipCooldownPlayerSlot >= 0;
        if (_frame is { } playFrame)
        {
            previous = playFrame.ToPlay(previous);
            ball = playFrame.ToPlay(ball);
        }
        bool captureDiagnostics = _options.IncludeDecisionDiagnostics;
        StageCoverage(worldSnapshot, previous, contact, tick);

        for (int i = 0; i < contact.RouteCursors.Length && i < _routeCursorsScratch.Length; i++)
        {
            _routeCursorsScratch[i] = contact.RouteCursors[i];
        }

        Span<int> blockTargets = stackalloc int[OffenseCount];
        Span<bool> doubleTeamHelp = stackalloc bool[OffenseCount];
        OffensePolicy.AssignBlocks(_options.Offense, previous, blockTargets, doubleTeamHelp,
            Span<DecisionReason>.Empty, _options.ProtectionSlide);

        ImmutableArray<BackReadSnapshot> backReads = state.BackReads;
        if (_backs is not null)
        {
            backReads = _backs.Read(backReads, previous, (int)tick.Value, blockTargets, doubleTeamHelp,
                ball.Phase is not (BallPhase.InFlight or BallPhase.Loose or BallPhase.Grounded) && ball.Owner is null or { Value: QuarterbackSlot + 1 });
        }

        ImmutableArray<PressState> press = state.Press;
        if (_press is not null)
        {
            press = _press.Step(press, previous, contact, (int)tick.Value,
                ball.Phase is not (BallPhase.InFlight or BallPhase.Loose or BallPhase.Grounded) && ball.Owner is null or { Value: QuarterbackSlot + 1 } &&
                    !state.QuarterbackCrossedLineOfScrimmage && !state.ForwardPassThrown,
                commanded, moves, _options.AttackSign);
        }

        for (int slot = 0; slot < _roster.Length; slot++)
        {
            if (commanded[slot])
            {
                if (slot == QuarterbackSlot && ball is { Phase: BallPhase.Possessed, Owner.Value: 1 } &&
                    moves[slot] is { Longitudinal: 0f, Lateral: 0f, Sprint: false })
                {
                    Vector3 position = previous.Players[slot].PositionMeters;
                    Vector2 point = new(position.X, position.Y);
                    MoveIntent assist = default;
                    if (_handoffTarget.HasValue && requestedAction.Kind == BallActionKind.Handoff &&
                        tick.Value <= OffenseCoordination.ExchangeEnd(_options.Offense))
                    {
                        assist = _exchanges
                            ? BallExchange.QuarterbackMove(_options.Offense, point)
                            : OffenseCoordination.QuarterbackExchangeMove(_options.Offense, point);
                        decision = DecisionTrace.Handoff;
                    }
                    else if (_options.Offense.Kind == PlayKind.Pass && moves[slot].KeepFacing &&
                        requestedAction.Kind == BallActionKind.None && !state.QuarterbackCrossedLineOfScrimmage)
                    {
                        assist = Selling(previous, tick.Value)
                            ? BallExchange.QuarterbackMove(_options.Offense, point)
                            : OffenseCoordination.AssistedDropback(_options.Offense, point, (int)tick.Value);
                        if (assist != default)
                        {
                            decision = DecisionTrace.Dropback;
                        }
                    }

                    moves[slot] = _frame is { } assistFrame ? assistFrame.ToWorld(assist) : assist;
                }

                if (captureDiagnostics)
                {
                    _diagnosticsScratch[slot] = new PlayerDecisionDiagnostic(
                        _roster[slot].Pose.PlayerId, DecisionReason.None);
                }

                if (!carryAssistReleased && slot != QuarterbackSlot && _handoffTarget?.Value == slot + 1 &&
                    ball is { Phase: BallPhase.Possessed } && ball.Owner == _handoffTarget &&
                    state.HandoffTick >= 0)
                {
                    moves[slot] = CarryAssist(previous.Players[slot], moves[slot], tick.Value - state.HandoffTick,
                        ref carryAssistReleased, out Vector2 carryAim);
                    if (captureDiagnostics && !carryAssistReleased)
                    {
                        _diagnosticsScratch[slot] = new PlayerDecisionDiagnostic(
                            _roster[slot].Pose.PlayerId, DecisionReason.RunLaneCommit, null, carryAim);
                    }
                }

                // Directional input overrides the coached set and exchange footwork.
                continue;
            }

            if (_frame.HasValue && ball.Owner is { Value: > OffenseCount } returner)
            {
                PlayerSnapshot self = previous.Players[slot];
                Vector3 target = previous.Players[returner.Value - 1].PositionMeters;
                if (slot == returner.Value - 1)
                {
                    moves[slot] = new MoveIntent(-1, 0, true);
                }
                else if (slot < OffenseCount)
                {
                    Vector3 direction = target - self.PositionMeters;
                    direction /= MathF.Max(1, direction.Length());
                    moves[slot] = new MoveIntent(direction.X, direction.Y, true);
                    if (Vector3.DistanceSquared(self.PositionMeters, target) <= 6f)
                    {
                        contacts[slot] = ContactIntent.Tackle();
                    }
                }

                if (captureDiagnostics)
                {
                    _diagnosticsScratch[slot] = new PlayerDecisionDiagnostic(self.PlayerId, DecisionReason.None);
                }
            }
            else if (slot == QuarterbackSlot)
            {
                PlayerId qbId = new(QuarterbackSlot + 1);
                if (!_options.ScriptedQuarterback || ball.Owner != qbId || ball.Phase != BallPhase.Possessed)
                {
                    if (_options.SkilledMovement && ball.Phase == BallPhase.Preparing && contact.Pending.Kind is BallActionKind.Pass or BallActionKind.Handoff &&
                        previous.Players[slot].VelocityMetersPerSecond is { } going && going.X > -0.6f * going.Length())
                    {
                        // Rolling out he throws without pulling up; off a retreat he sets his feet.
                        moves[slot] = PlayerLocomotion.CarryOn(previous.Players[slot], _physicals[slot]);
                    }

                    if (_exchanges && _options.ScriptedQuarterback && state.HandoffTick >= 0 && ball.Phase == BallPhase.Possessed)
                    {
                        moves[slot] = BallExchange.CarryOut(_options.Offense, tick.Value - state.HandoffTick);
                    }

                    if (captureDiagnostics)
                    {
                        _diagnosticsScratch[slot] = new PlayerDecisionDiagnostic(qbId, DecisionReason.None);
                    }

                    continue;
                }

                PlayIntent plan;
                PlayerDecisionDiagnostic qbDiag;
                if (BallExchange.Plans(_options.Offense))
                {
                    plan = BallExchange.PlanQuarterback(_options.Offense, previous, (int)tick.Value, _intelligence[slot],
                        scrambleCommitted || state.QuarterbackCrossedLineOfScrimmage, out decision, out qbDiag, out scrambleCommitted);
                }
                else if (_exchanges && !scrambleCommitted && (Selling(previous, tick.Value) ||
                    _options.Offense.Concept == PlayConcept.RunPassOption && BallExchange.StillMeshing(_options.Offense, previous) && tick.Value < RunPassOptionMeshTicks))
                {
                    // The run and the fake of it, and an option before he has made up his mind, all look the same.
                    decision = DecisionTrace.Read;
                    plan = new PlayIntent(BallExchange.QuarterbackMove(_options.Offense,
                        new Vector2(previous.Players[slot].PositionMeters.X, previous.Players[slot].PositionMeters.Y)), default);
                    qbDiag = new PlayerDecisionDiagnostic(qbId, _options.Offense.Concept switch
                    {
                        PlayConcept.PlayAction => DecisionReason.PlayActionFake,
                        PlayConcept.Bootleg => DecisionReason.BootlegFake,
                        _ => DecisionReason.RunPassOptionRead
                    });
                }
                else
                {
                    plan = OffenseCoordination.PlanQuarterbackPlay(
                        _options.Offense, previous, (int)tick.Value, _options.Seed,
                        _intelligence[slot], _physicals, _routeCursorsScratch, scrambleCommitted,
                        out decision, out qbDiag, out scrambleCommitted,
                        fullField: _frame.HasValue, catches: _catches,
                        crossedLineOfScrimmage: state.QuarterbackCrossedLineOfScrimmage);
                    if (_exchanges && decision == DecisionTrace.Handoff)
                    {
                        plan = plan with
                        {
                            Move = BallExchange.QuarterbackMove(_options.Offense,
                                new Vector2(previous.Players[slot].PositionMeters.X, previous.Players[slot].PositionMeters.Y))
                        };
                    }
                }

                moves[slot] = plan.Move;
                contacts[slot] = plan.Contact;
                if (plan.Ball.Kind is BallActionKind.Pass or BallActionKind.Handoff)
                {
                    action = plan.Ball;
                }

                if (captureDiagnostics)
                {
                    _diagnosticsScratch[slot] = qbDiag;
                }
            }
            else if (slot < OffenseCount)
            {
                PlayerSnapshot player = previous.Players[slot];
                if (ball.Owner?.Value == slot + 1)
                {
                    // Live ball carrier (RB after handoff OR WR/TE YAC after catch): run vision-guided carrier AI!
                    Vector2 designedLane = _options.Offense.Kind == PlayKind.Run
                        ? OffensePolicy.GetRunLane(_options.Offense)
                        : new Vector2(player.PositionMeters.X + 12f, player.PositionMeters.Y);
                    MoveIntent carryMove = OffenseCoordination.PlanBallCarrier(
                        _options.Offense, previous, player, designedLane, _intelligence[slot],
                        out DecisionReason carryReason, out Vector2 carryAim);
                    moves[slot] = carryMove;
                    if (captureDiagnostics)
                    {
                        _diagnosticsScratch[slot] = new PlayerDecisionDiagnostic(
                            player.PlayerId, carryReason, null, carryAim, 1f, 0f, 0f);
                    }

                    continue;
                }

                PlayAssignment assignment = _rosterAssignments[slot];
                bool trackingPass = ball.Phase == BallPhase.InFlight && (tippedPass
                    ? _rosterSlots[slot].Eligible && Vector3.DistanceSquared(ball.PositionMeters, player.PositionMeters) <=
                        ReceiverRoutes.TippedPassPursuitRangeMeters * ReceiverRoutes.TippedPassPursuitRangeMeters
                    : contact.Pending.Receiver?.Value == slot + 1);
                // Check-release RB stays in to pick up an unblocked blitzer if AssignBlocks assigned one!
                bool hasBlitzPickup = assignment.Kind == AssignmentKind.CheckRelease && blockTargets[slot] > 0;
                bool runningRoute = assignment.Kind == AssignmentKind.PassRoute ||
                    (assignment.Kind == AssignmentKind.CheckRelease && !hasBlitzPickup &&
                     (trackingPass || contact.RouteCursors[slot] > 0 || tick.Value >= OffensePolicy.CheckReleaseTicks ||
                      _backs is not null && BackProtection.HasHit(previous, slot) ||
                      ball.Phase is BallPhase.InFlight or BallPhase.Loose));

                if (_exchanges && assignment.Kind == AssignmentKind.Carry && slot == BallExchange.BackSlot(_options.Offense) &&
                    (_options.Offense.Kind == PlayKind.Run || Selling(previous, tick.Value)))
                {
                    PlayIntent run = trackingPass && _handoffTarget is not null
                        ? new PlayIntent(BallExchange.TrackPitch(player, ball, _frame?.ToPlay(contact.PassDiag.AimMeters) ?? contact.PassDiag.AimMeters,
                            _physicals[slot]), default)
                        : BallExchange.PlanBack(_options.Offense, previous, player, (int)tick.Value, _snap.ReadyTick, out _, out _);
                    moves[slot] = run.Move;
                    if (captureDiagnostics)
                    {
                        _diagnosticsScratch[slot] = new PlayerDecisionDiagnostic(player.PlayerId, DecisionReason.HandoffMesh);
                    }
                }
                else if (runningRoute)
                {
                    PlayerPhysicalProperties physical = _physicals[slot];
                    ReceiverRoutes.BallIntercept? intercept = trackingPass
                        ? ReceiverRoutes.InterceptWithTime(ball, player, physical, _dt)
                        : null;
                    RouteStep route = ReceiverRoutes.PlanForPlay(
                        assignment.Route, _frame?.ToPlay(_roster[slot].Pose.PositionMeters) ??
                            _roster[slot].Pose.PositionMeters, player,
                        contact.RouteCursors[slot], physical, intercept, assignment.DepthMeters, previous,
                        out DecisionReason routeReason, out Vector2 routeAim, assignment.Move);
                    moves[slot] = route.Intent;
                    int cursor = _press is not null && _press.Presses(slot)
                        ? ReceiverRoutes.SkipPassed(assignment.Route, _frame?.ToPlay(_roster[slot].Pose.PositionMeters) ?? _roster[slot].Pose.PositionMeters,
                            player, route.Index, assignment.DepthMeters, assignment.Move)
                        : route.Index;
                    if (cursor != contact.RouteCursors[slot])
                    {
                        (routes ??= contact.RouteCursors.ToBuilder())[slot] = cursor;
                    }

                    if (captureDiagnostics)
                    {
                        _diagnosticsScratch[slot] = new PlayerDecisionDiagnostic(
                            player.PlayerId, routeReason, null, routeAim);
                    }
                }
                else
                {
                    PlayIntent plan = OffensePolicy.PlanForPlay(
                        _options.Offense, assignment, _rosterSlots[slot], previous, slot,
                        (int)tick.Value, blockTargets[slot], doubleTeamHelp[slot], _options.ProtectionSlide,
                        out PlayerDecisionDiagnostic blockDiag);
                    plan = _backs?.Keeps(slot) == true ? _backs.Meet(plan, slot, previous, doubleTeamHelp[slot]) : plan;
                    moves[slot] = plan.Move;
                    contacts[slot] = plan.Contact;
                    if (captureDiagnostics)
                    {
                        _diagnosticsScratch[slot] = blockDiag;
                    }
                }
            }
            else
            {
                // Diagnostic only: retags this defender's tape entries; inactive without a math recorder.
                using var defenseStage = new SimMath.StageScope(MathStage.PlanDefense);
                bool liveCoverage = TryCoverageDecision(slot, tippedPass, out var coverage);
                DefenseIntent plan = default;
                PlayerDecisionDiagnostic defDiag = default;
                if (!liveCoverage || coverage.Rule.Kind is Coverage.CoverageRule.Rush or Coverage.CoverageRule.GreenDog)
                {
                    PlayAssignment assignment = _rosterAssignments[slot];
                    if (liveCoverage && coverage.Rule.Kind == Coverage.CoverageRule.GreenDog)
                        assignment = assignment with { Kind = AssignmentKind.Rush };
                    plan = DefenseCoordination.PlanForPlay(
                        assignment, _rosterSlots[slot], _rosterSlots, _rosterAssignments,
                        _initialOffenseAlignments, previous, slot, _effectiveShell,
                        (int)tick.Value, _options.Seed, _physicals[slot], _intelligence[slot], _dt,
                        out defDiag, fullField: _frame.HasValue,
                        deepZoneLane: _deepZoneLanes?[slot - OffenseCount], tippedPass: tippedPass);
                }
                if (liveCoverage && plan.Contact.Kind != ContactActionKind.Tackle)
                {
                    plan = CoverageIntent(coverage, plan.Contact, out defDiag);
                    if (_press is not null && _press.Presses(slot))
                    {
                        plan = plan with { Contact = default };
                    }
                }

                if (ball.Phase == BallPhase.Preparing && contact.Pending.Kind == BallActionKind.PumpFake &&
                    _rosterAssignments[slot].Kind is AssignmentKind.ManCover or AssignmentKind.ZoneCover &&
                    PocketPlay.Bite(_options, contact.Deadline, tick.Value, slot, _intelligence[slot].Awareness) is { } fooled)
                    plan = plan with { Move = fooled };
                moves[slot] = plan.Move;
                contacts[slot] = plan.Contact;
                if (captureDiagnostics)
                {
                    _diagnosticsScratch[slot] = defDiag;
                }
            }
        }

        if (routes is not null)
        {
            contact = contact with { RouteCursors = routes.ToImmutable() };
        }

        _press?.Steer(press, previous, (int)tick.Value, moves, contacts, commanded);
        if (contact.Projection.LooseBall is { } loose && ball.Phase is BallPhase.Loose or BallPhase.Grounded)
        {
            LooseBall.Trace(contact.Ball, FootballProperties.Reference, _looseBounds, _dt, _ballPath);
            for (int k = 0; k < _ballPath.Length && _frame.HasValue; k++)
            {
                _ballPath[k] = _frame.Value.ToPlay(_ballPath[k]);
            }

            LooseBall.Steer(_options.Seed, previous, loose, _ballPath, (int)MathF.Round(1f / _dt), _physicals, _carrierContacts, moves, contacts, commanded);
        }

        if (_options.SkilledMovement && ball is { Phase: BallPhase.Possessed, Owner: { } runner } && !commanded[runner.Value - 1] &&
            contacts[runner.Value - 1].Kind is ContactActionKind.None or ContactActionKind.ProtectBall &&
            (runner.Value - 1 != QuarterbackSlot || state.QuarterbackCrossedLineOfScrimmage))
        {
            int slot = runner.Value - 1;
            int attacking = slot < OffenseCount ? _options.AttackSign : -_options.AttackSign;
            float toGoal = (float)FieldDimensions.Reference.GoalLineXMeters -
                worldSnapshot.Players[slot].PositionMeters.X * attacking;
            contacts[slot] = CarrierMovePolicy.Decide(worldSnapshot, slot, _frame.HasValue ? toGoal : -1f, _physicals[slot],
                _carrierContacts[slot], _intelligence[slot], _options.Seed) ?? contacts[slot];
        }

        if (ball.Owner is { Value: > 0 and <= OffenseCount } carrier &&
            contacts[carrier.Value - 1].Kind == ContactActionKind.ProtectBall)
        {
            int slot = carrier.Value - 1;
            MoveIntent move = moves[slot];
            moves[slot] = move with { Longitudinal = move.Longitudinal * 0.9f, Lateral = move.Lateral * 0.9f, Sprint = false };
        }

        if (_frame is { } frame)
        {
            action = frame.ToWorld(action);
            if (_options.SkilledMovement && _options.ScriptedQuarterback && !commanded[QuarterbackSlot] && action == default &&
                ball is { Phase: BallPhase.Possessed, Owner.Value: QuarterbackSlot + 1 })
            {
                action = PocketPlay.Decide(_options, state, worldSnapshot, decision, tick.Value);
            }

            if (tick.Value < _snap.ReadyTick && _snap.Kind != SnapKind.Clean)
            {
                // He is still after the ball.
                moves[QuarterbackSlot] = frame.ToWorld(new MoveIntent(0f, 0f, Sprint: false, KeepFacing: true));
                commandedByBall = true;
            }

            for (int slot = 0; slot < _roster.Length; slot++)
            {
                if (!commanded[slot] && (slot != QuarterbackSlot || !commandedByBall))
                {
                    moves[slot] = frame.ToWorld(moves[slot]);
                    if (_options.SkilledMovement && slot >= OffenseCount && _rosterAssignments[slot].Kind is AssignmentKind.ManCover or AssignmentKind.ZoneCover &&
                        ball.Phase is BallPhase.Possessed or BallPhase.Preparing or BallPhase.Snapping && ball.Owner is null or { Value: 1 })
                    {
                        moves[slot] = PlayerLocomotion.Backpedal(moves[slot], previous.Players[slot], _physicals[slot], _dt);
                    }
                }

                if (captureDiagnostics && _diagnosticsScratch[slot].Reason != DecisionReason.None)
                {
                    Vector2 aim = _diagnosticsScratch[slot].AimPointMeters;
                    Vector3 world = frame.ToWorld(new Vector3(aim, 0));
                    _diagnosticsScratch[slot] = _diagnosticsScratch[slot] with
                    {
                        AimPointMeters = new Vector2(world.X, world.Y)
                    };
                }
            }
        }

        ImmutableArray<PlayerDecisionDiagnostic> diagnostics = captureDiagnostics
            ? [.. _diagnosticsScratch]
            : default;

        return state with
        {
            Contact = contact,
            Decision = decision,
            BallHandler = handler,
            DecisionTick = tick.Value,
            ScrambleCommitted = scrambleCommitted,
            Diagnostics = diagnostics,
            CarryAssistReleased = carryAssistReleased,
            Press = press,
            BackReads = backReads
        };
    }

    /// <summary>True while a play fake is still being sold with the footwork of the run it copies: until the back is past.</summary>
    private bool Selling(MatchSnapshot previous, long tick) => _exchanges && _options.Offense.Kind == PlayKind.Pass &&
        _options.Offense.Concept is PlayConcept.PlayAction or PlayConcept.Bootleg && tick < PlayActionFake.MaximumSellTicks &&
        (tick < PlayActionFake.SellTicks(_options.Offense) || BallExchange.StillMeshing(_options.Offense, previous));

    /// <summary>
    /// Keeps a user-controlled back on his designed path for a short window after the handoff, so a neutral stick
    /// at the exchange does not plant him in the backfield. Partial stick blends toward the user's direction in
    /// proportion to deflection; a deliberate input (or the end of the window) hands full control back for the rest
    /// of the play. Inputs and outputs are field-frame typed intents; the plan reads the play-frame snapshot.
    /// </summary>
    private MoveIntent CarryAssist(PlayerSnapshot carrier, MoveIntent input, long elapsedTicks, ref bool released,
        out Vector2 aimPoint)
    {
        aimPoint = default;
        var userInput = new Vector2(input.Longitudinal, input.Lateral);
        float deflection = userInput.Length();
        if (elapsedTicks >= CarryAssistTicks || deflection >= DeliberateCarryInput)
        {
            released = true;
            return input;
        }

        int slot = carrier.PlayerId.Value - 1;
        MoveIntent designed = OffenseCoordination.DesignedCarryMove(_options.Offense, carrier,
            _roster[slot].PhysicalProperties, input.Sprint, out aimPoint);
        if (_frame is { } frame)
        {
            designed = frame.ToWorld(designed);
        }

        // The final third of the window eases the assist out so an idle back slows naturally instead of stopping.
        float fade = Math.Clamp((CarryAssistTicks - elapsedTicks) / (CarryAssistTicks * (1f - CarryAssistFadeStart)),
            0f, 1f);
        // A partial stick steers the designed run toward the user's direction in proportion to its deflection,
        // keeping the designed pace, so the hand-over to full control is a blend rather than a snap.
        var path = new Vector2(designed.Longitudinal, designed.Lateral);
        float pace = path.Length();
        if (deflection > 0f && pace > 0f)
        {
            float user = deflection / DeliberateCarryInput;
            Vector2 steer = path * (1f - user) + userInput * (pace * user / deflection);
            path = steer.LengthSquared() > 1e-8f ? Vector2.Normalize(steer) * pace : Vector2.Zero;
        }

        path = Vector2.Lerp(userInput, path, fade);
        return new MoveIntent(path.X, path.Y, designed.Sprint || input.Sprint, input.KeepFacing);
    }

    /// <summary>Advances the contact/ball pipeline; classifies sacks and keeps event ordinals contiguous.</summary>
    public PlayState Advance(PlayState state, MatchSnapshot previous, PlayerSnapshot[] players, SimulationTick tick,
        BallIntent action, ReadOnlySpan<ContactIntent> contacts, List<SimulationEvent> events,
        PlayDefenseInputs defenseInputs = default)
    {
        if (IsEnded(state))
        {
            for (int slot = 0; slot < players.Length; slot++)
            {
                players[slot] = previous.Players[slot];
            }

            return state;
        }

        if (action.Kind == BallActionKind.Pass && state.CommittedSnapshot is { } committedBefore &&
            !AllowsPass(state, committedBefore, action))
        {
            action = default;
        }

        if (action.Kind == BallActionKind.Handoff && _handoffTarget is { } handoffTarget)
        {
            bool receiverExchangeAheadOfLine = handoffTarget.Value > 2 &&
                (state.QuarterbackCrossedLineOfScrimmage ||
                 ForwardPassEligibility.HasQuarterbackCrossedLineOfScrimmage(_options, players[QuarterbackSlot]) ||
                 ForwardPassEligibility.HasQuarterbackCrossedLineOfScrimmage(_options, players[handoffTarget.Value - 1]));
            if (action.Receiver != handoffTarget || receiverExchangeAheadOfLine || tick.Value < _snap.ReadyTick ||
                !OffenseCoordination.IsExchangeOpen(_options.Offense, tick.Value) ||
                _exchanges && !BallExchange.Pitches(_options.Offense) && !BallExchange.Meets(previous.Players[QuarterbackSlot],
                    previous.Players[handoffTarget.Value - 1], players[QuarterbackSlot], players[handoffTarget.Value - 1]))
            {
                action = default;
            }
        }

        _press?.Push(state.Press, previous, players, _options.AttackSign, _dt);
        ContactState contact = _contact.Advance(state.Contact, previous, players, tick, action, contacts, events,
            defenseInputs, state.QuarterbackCrossedLineOfScrimmage, state.ForwardPassThrown);
        DecisionTrace decision = state.Decision;

        if (events.Exists(static fact => fact.Kind == SimulationEventKind.PassPreparing) &&
            decision is not (DecisionTrace.Throw or DecisionTrace.CheckDown))
        {
            decision = DecisionTrace.Throw;
        }
        else if (events.Exists(static fact => fact.Kind == SimulationEventKind.HandoffCompleted))
        {
            decision = DecisionTrace.Handoff;
        }

        long handoffTick = events.Exists(static fact => fact.Kind == SimulationEventKind.HandoffCompleted)
            ? tick.Value : state.HandoffTick;

        bool forwardPassThrown = state.ForwardPassThrown;
        int attackSign = _frame?.AttackSign ?? 1;
        if (!forwardPassThrown &&
            events.Exists(static fact => fact.Kind == SimulationEventKind.PassReleased) &&
            contact.PassDiag.ReleaseVelocityMetersPerSecond.X * attackSign > 0f)
        {
            forwardPassThrown = true;
        }

        bool crossedLos = state.QuarterbackCrossedLineOfScrimmage;
        if (!crossedLos && contact.Ball.Owner == PlayDrill.QuarterbackId &&
            contact.Ball.Phase is BallPhase.Possessed or BallPhase.Preparing &&
            ForwardPassEligibility.HasQuarterbackCrossedLineOfScrimmage(_options, players[QuarterbackSlot]))
        {
            crossedLos = true;
        }

        if (crossedLos && !forwardPassThrown && contact.Ball.Owner == PlayDrill.QuarterbackId &&
            decision is not (DecisionTrace.Sack or DecisionTrace.Carry))
        {
            decision = DecisionTrace.Scramble;
        }

        // Classify quarterback sacks: on a pass play, if the QB (Player 1) is downed behind the LOS (x < 0m)
        // while still possessing the ball, emit QuarterbackSacked before PracticeRepEnded and record DecisionTrace.Sack.
        if (_options.Offense.Kind == PlayKind.Pass)
        {
            int downedIndex = events.FindIndex(static fact =>
                fact.Kind == SimulationEventKind.CarrierDowned && fact.PlayerId.Value == QuarterbackSlot + 1);
            float quarterbackX = players[QuarterbackSlot].PositionMeters.X;
            float relativeX = _frame is { } frame ? frame.AttackSign * (quarterbackX - frame.LineOfScrimmage) : quarterbackX;
            if (downedIndex >= 0 && relativeX < 0f)
            {
                decision = DecisionTrace.Sack;
                int insertIndex = downedIndex + 1;
                events.Insert(insertIndex, new SimulationEvent(
                    tick, insertIndex, SimulationEventKind.QuarterbackSacked, new PlayerId(QuarterbackSlot + 1)));
                for (int i = insertIndex + 1; i < events.Count; i++)
                {
                    SimulationEvent existing = events[i];
                    events[i] = new SimulationEvent(existing.Tick, i, existing.Kind, existing.PlayerId);
                }

                if (_options.IncludeDecisionDiagnostics && !state.Diagnostics.IsDefaultOrEmpty)
                {
                    var builder = state.Diagnostics.ToBuilder();
                    builder[QuarterbackSlot] = builder[QuarterbackSlot] with { Reason = DecisionReason.SackedInPocket };
                    state = state with { Diagnostics = builder.ToImmutable() };
                }
            }
        }

        PlayState nextState = state with
        {
            Contact = contact,
            Decision = decision,
            BallHandler = contact.Ball.Owner ?? state.BallHandler,
            QuarterbackCrossedLineOfScrimmage = crossedLos,
            ForwardPassThrown = forwardPassThrown,
            HandoffTick = handoffTick,
            PumpTick = events.Exists(static fact => fact.Kind == SimulationEventKind.PumpFaked) ? tick.Value : state.PumpTick
        };
        MatchSnapshot committedSnapshot = new(
            previous.MatchId,
            tick,
            players,
            ContactRuntime.BallProjection(contact),
            contact.Projection,
            Projection(nextState));
        return nextState with { CommittedSnapshot = committedSnapshot };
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
                decision, assignment.DepthMeters)
            { Move = assignment.Move };
        }

        return new IntelligenceSnapshot([.. _assignmentRows], state.BallHandler, state.Decision)
        {
            Diagnostics = _options.IncludeDecisionDiagnostics && !state.Diagnostics.IsDefaultOrEmpty
                ? state.Diagnostics
                : null,
            Press = _press?.Project(state.Press),
            BackReads = _backs is null ? null : [.. state.BackReads]
        };
    }

    private static readonly JsonSerializerOptions HashOptions = new() { IncludeFields = true };

    /// <summary>
    /// Canonical play state bytes for replay hashing. Deliberately excludes diagnostic-only flags and
    /// <see cref="PlayState.Diagnostics"/> so enabling decision tracing never alters simulation state hashes.
    /// </summary>
    public byte[] EncodeForHash(PlayState state, byte[] players)
    {
        byte[] contact = _contact.EncodeForHash(state.Contact, players);
        PlayOptions hashableOptions = _options with { IncludeDecisionDiagnostics = false };
        byte[] play = JsonSerializer.SerializeToUtf8Bytes(
            new
            {
                options = hashableOptions,
                decision = state.Decision,
                handler = state.BallHandler.Value,
                scramble = state.ScrambleCommitted,
                crossedLos = state.QuarterbackCrossedLineOfScrimmage,
                passThrown = state.ForwardPassThrown,
                handoffTick = state.HandoffTick,
                carryAssistReleased = state.CarryAssistReleased
            },
            HashOptions);
        // Added only once there is something to add, so plays without one keep the hash they had.
        play = state.PumpTick < 0 ? play : [.. play, .. BitConverter.GetBytes(state.PumpTick)];
        play = state.BackReads.IsDefaultOrEmpty ? play : [.. play, .. BackProtection.Encode(state.BackReads)];
        return EncodeCoverage(contact, state.Press.IsDefaultOrEmpty ? play : [.. play, .. PressCoverage.Encode(state.Press)]);
    }
}

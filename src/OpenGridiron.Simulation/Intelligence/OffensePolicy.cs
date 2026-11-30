// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>One participant's bounded movement, contact and ball request for a tick.</summary>
internal readonly record struct PlayIntent(MoveIntent Move, ContactIntent Contact, BallIntent Ball = default);

/// <summary>
/// Assignment-driven offense policy for the M4 eleven-on-eleven practice play. Every branch reads only the
/// committed snapshot geometry (positions and velocities), the assigned play slot and the offensive play
/// definition; defensive assignments and the defensive definition are never consulted. Movement stays inside
/// the M1 intent envelope and sprint is requested only when the planar step has a forward component.
/// </summary>
internal static partial class OffensePolicy
{
    private const int DropbackTicks = 25;
    private const float DropbackDepthMeters = 6f;
    private const float DropbackAxis = -0.7f;
    private const int ReadinessTick = 45;
    private const int ReadinessTicksPerRouteMeter = 4;
    private const int MaximumReadinessTick = 140;
    private const float ReadinessPressureMeters = 2f;
    private const float ScramblePressureMeters = 1.5f;
    private const float TargetSeparationMeters = 1.2f;
    private const float CheckDownSeparationMeters = 0.8f;
    private const float BlockContactMeters = 2.5f;
    private const float RusherRadiusMeters = 12f;
    private const float ImmediateRusherMeters = 8f;
    private const float RouteArrivalRadiusMeters = 0.45f;
    private const float MinimumThrottle = 0.6f;
    private const float FullThrottleMeters = 6f;
    private const float SprintMeters = 4f;
    private const float BackfieldHoldRadiusMeters = 1.2f;
    private const float CheckReleaseDriftAxis = 0.3f;
    private const float PocketStepAxis = 0.2f;
    private const float ScrambleAxis = 0.9f;
    private const float CarryAxis = 0.8f;
    private const float NoOpponentMeters = 1000f;

    /// <summary>
    /// Plans one non-quarterback offensive participant. The assignment and slot must identify the same roster
    /// slot. Route shapes come from the M2 authored polylines, anchored at the slot alignment.
    /// </summary>
    public static PlayIntent Plan(
        PlayAssignment assignment, PlaySlot slot, MatchSnapshot previous, int playerSlot, int tick,
        int? blockTarget = null)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentOutOfRangeException.ThrowIfNegative(tick, nameof(tick));
        if (playerSlot is < 0 or > 21)
        {
            throw new ArgumentOutOfRangeException(
                nameof(playerSlot), playerSlot, "The player slot must be a roster slot in 0-21.");
        }

        if (playerSlot == 0)
        {
            throw new ArgumentException("The quarterback is planned by PlanQuarterback.", nameof(playerSlot));
        }

        if (playerSlot > 10)
        {
            throw new ArgumentOutOfRangeException(
                nameof(playerSlot), playerSlot, "The offense occupies roster slots 1-10.");
        }

        if (assignment.Slot != playerSlot || slot.Slot != playerSlot)
        {
            throw new ArgumentException(
                "The assignment, slot and player slot must identify the same participant.", nameof(assignment));
        }

        ValidateSlot(slot);
        if (!Enum.IsDefined(assignment.Kind))
        {
            throw new ArgumentException("The assignment kind must be defined.", nameof(assignment));
        }

        if (assignment.Kind == AssignmentKind.PassRoute && !Enum.IsDefined(assignment.Route))
        {
            throw new ArgumentOutOfRangeException(nameof(assignment), assignment.Route, "Unknown route kind.");
        }

        PlayerSnapshot player = RequirePlayer(previous, playerSlot + 1);
        Vector2 position = Planar(player);
        var anchor = new Vector2(slot.AlignmentMeters.X, slot.AlignmentMeters.Y);
        return assignment.Kind switch
        {
            AssignmentKind.PassRoute => new PlayIntent(RunRoute(assignment.Route, anchor, position), default, default),
            AssignmentKind.PassProtect or AssignmentKind.RunBlock when blockTarget is { } target =>
                PlanAssignedBlock(assignment.Kind, previous, position, anchor, target),
            AssignmentKind.PassProtect => Protect(previous, player, position),
            AssignmentKind.CheckRelease => CheckRelease(previous, player, position, anchor),
            AssignmentKind.RunBlock => RunBlock(previous, player, position),
            AssignmentKind.Carry => new PlayIntent(
                new MoveIntent(CarryAxis, 0f, Sprint: true), default, default),
            _ => throw new ArgumentException(
                "The offense policy does not own that assignment kind.", nameof(assignment))
        };
    }

    /// <summary>
    /// The progression times out with the routes: readiness starts at the base tick plus four ticks per meter
    /// of the deepest primary route, bounded. Immediate pressure still forces the read early.
    /// </summary>
    private static int ReadinessTickFor(PlayDefinition offense)
    {
        float deepest = 0;
        foreach (PlayAssignment assignment in offense.Assignments)
        {
            if (assignment.Kind == AssignmentKind.PassRoute)
            {
                deepest = MathF.Max(deepest, assignment.DepthMeters);
            }
        }

        return Math.Min(MaximumReadinessTick,
            ReadinessTick + (int)MathF.Round(deepest * ReadinessTicksPerRouteMeter));
    }

    /// <summary>A designed carry approaches its authored lane before turning upfield.</summary>
    private static MoveIntent CarryRun(PlayDefinition offense, PlayerSnapshot quarterback)
    {
        Vector2 position = Planar(quarterback);
        Vector2 lane = RunLane(offense);
        Vector2 direction = Vector2.Normalize(new Vector2(
            Math.Clamp(lane.X - position.X, 2f, 6f), lane.Y - position.Y));
        return new MoveIntent(direction.X, direction.Y, Sprint: direction.X >= 0.65f);
    }

    /// <summary>
    /// Plans the quarterback dropback, read and ball decision. The read utility is
    /// <c>nearest-defender separation + receiver depth / 4 - pressure distance</c>; eligibility and the
    /// separation floors bound the choice, and ties resolve by ascending roster slot.
    /// </summary>
    public static PlayIntent PlanQuarterback(
        PlayOptions options, MatchSnapshot previous, int tick, out DecisionTrace decision)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentOutOfRangeException.ThrowIfNegative(tick, nameof(tick));
        if (!Enum.IsDefined(options.Shell))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.Shell, "Unknown coverage shell.");
        }

        if (options.Offense is null)
        {
            throw new ArgumentException("The play options must include an offense definition.", nameof(options));
        }

        // Validate only the offensive definition. The defensive definition and its assignments are deliberately
        // untouched so the quarterback has no assignment channel.
        ValidateOffense(options.Offense);
        PlayerSnapshot quarterback = RequirePlayer(previous, 1);
        Vector2 quarterbackPosition = Planar(quarterback);
        PlayerSnapshot? nearestRusher = NearestOpponent(
            previous, quarterback, quarterbackPosition, out float pressure);

        bool ready = tick >= ReadinessTickFor(options.Offense) || pressure < ReadinessPressureMeters;
        if (options.Offense.Kind == PlayKind.Run)
        {
            // Designed run: the quarterback carries downhill immediately; the read and pass branches are
            // unreachable and the trace commits to Carry.
            decision = DecisionTrace.Carry;
            return new PlayIntent(CarryRun(options.Offense, quarterback), default, default);
        }

        if (!ready)
        {
            if (tick < DropbackTicks && quarterbackPosition.X > -DropbackDepthMeters)
            {
                decision = DecisionTrace.Dropback;
                return new PlayIntent(new MoveIntent(DropbackAxis, 0f, Sprint: false, KeepFacing: true), default, default);
            }

            decision = DecisionTrace.Read;
            return new PlayIntent(PocketStep(quarterbackPosition, nearestRusher), default, default);
        }

        PlayerSnapshot? target = null;
        float bestUtility = float.NegativeInfinity;
        for (int slotIndex = 1; slotIndex <= 21; slotIndex++)
        {
            PlayAssignment? assignment = FindAssignment(options.Offense, slotIndex);
            // The primary read is the route runners; the check-release back is the documented checkdown
            // fallback below, never the first read (he is always "open" behind the line).
            if (assignment is null || assignment.Kind != AssignmentKind.PassRoute)
            {
                continue;
            }

            PlaySlot? routeSlot = FindSlot(options.Offense, slotIndex);
            if (routeSlot is null || !routeSlot.Eligible)
            {
                continue;
            }

            PlayerSnapshot? receiver = FindPlayer(previous, slotIndex + 1);
            if (receiver is null)
            {
                continue;
            }

            float separation = NearestOpponentDistance(previous, receiver, Planar(receiver));
            if (separation < TargetSeparationMeters)
            {
                continue;
            }

            float utility = separation + receiver.PositionMeters.X / 4f - pressure;
            if (target is null || utility > bestUtility)
            {
                target = receiver;
                bestUtility = utility;
            }
        }

        if (target is not null)
        {
            decision = DecisionTrace.Throw;
            return new PlayIntent(
                PocketStep(quarterbackPosition, nearestRusher), default,
                new BallIntent(BallActionKind.Pass, target.PlayerId, PassStyle.Touch));
        }

        if (pressure < ScramblePressureMeters)
        {
            decision = DecisionTrace.Scramble;
            return new PlayIntent(Scramble(quarterbackPosition, nearestRusher), default, default);
        }

        PlayerSnapshot? checkDown = null;
        float checkDownSeparation = 0f;
        for (int slotIndex = 1; slotIndex <= 21; slotIndex++)
        {
            PlayAssignment? assignment = FindAssignment(options.Offense, slotIndex);
            if (assignment is null || assignment.Kind != AssignmentKind.CheckRelease)
            {
                continue;
            }

            PlaySlot? routeSlot = FindSlot(options.Offense, slotIndex);
            if (routeSlot is null || !routeSlot.Eligible)
            {
                continue;
            }

            PlayerSnapshot? receiver = FindPlayer(previous, slotIndex + 1);
            if (receiver is null)
            {
                continue;
            }

            float separation = NearestOpponentDistance(previous, receiver, Planar(receiver));
            if (separation < CheckDownSeparationMeters)
            {
                continue;
            }

            if (checkDown is null || separation > checkDownSeparation)
            {
                checkDown = receiver;
                checkDownSeparation = separation;
            }
        }

        if (checkDown is not null)
        {
            decision = DecisionTrace.CheckDown;
            return new PlayIntent(
                PocketStep(quarterbackPosition, nearestRusher), default,
                new BallIntent(BallActionKind.Pass, checkDown.PlayerId, PassStyle.Touch));
        }

        decision = DecisionTrace.Read;
        return new PlayIntent(PocketStep(quarterbackPosition, nearestRusher), default, default);
    }

    private static PlayIntent Protect(MatchSnapshot previous, PlayerSnapshot blocker, Vector2 position)
    {
        PlayerSnapshot quarterback = RequirePlayer(previous, 1);
        Vector2 quarterbackPosition = Planar(quarterback);
        float blockerDistance = Vector2.Distance(position, quarterbackPosition);
        PlayerSnapshot? target = null;
        float targetDistance = float.MaxValue;
        foreach (PlayerSnapshot candidate in previous.Players)
        {
            if (candidate.TeamId == blocker.TeamId)
            {
                continue;
            }

            Vector2 candidatePosition = Planar(candidate);
            float quarterbackDistance = Vector2.Distance(candidatePosition, quarterbackPosition);
            if (quarterbackDistance > RusherRadiusMeters)
            {
                continue;
            }

            // Inside eight meters every opponent is an immediate rusher. Out to twelve meters only a defender
            // who is closer to the quarterback than this blocker is counts as a threat.
            if (quarterbackDistance >= ImmediateRusherMeters && quarterbackDistance >= blockerDistance)
            {
                continue;
            }

            float distance = Vector2.Distance(candidatePosition, position);
            if (target is null || distance < targetDistance ||
                (distance == targetDistance && candidate.PlayerId.Value < target.PlayerId.Value))
            {
                target = candidate;
                targetDistance = distance;
            }
        }

        if (target is null)
        {
            return new PlayIntent(default, default, default);
        }

        MoveIntent move = Seek(position, Planar(target));
        ContactIntent contact = targetDistance <= BlockContactMeters
            ? ContactIntent.Block(target.PlayerId, PassAnchorEffort)
            : default;
        return new PlayIntent(move, contact, default);
    }

    /// <summary>
    /// Coordinated 11v11 non-quarterback offensive plan supporting anchored pass sets, double-team help,
    /// RB blitz pickup, pre-handoff mesh approach, scheme-aware run blocking, and structured diagnostics.
    /// </summary>
    internal static PlayIntent PlanForPlay(
        PlayDefinition offense,
        PlayAssignment assignment,
        PlaySlot slot,
        MatchSnapshot previous,
        int playerSlot,
        int tick,
        int blockTarget,
        bool isDoubleTeamHelp,
        ProtectionSlide slide,
        out PlayerDecisionDiagnostic diagnostic)
    {
        PlayerSnapshot player = RequirePlayer(previous, playerSlot + 1);
        Vector2 position = Planar(player);
        Vector2 anchor = new(slot.AlignmentMeters.X, slot.AlignmentMeters.Y);

        if (PlayActionFake.IsFakeCarry(offense, assignment))
        {
            // A pass play's carry is a fake: ride the mesh, carry out the fake, then protect or check release.
            PlayIntent fake = PlayActionFake.PlanBack(
                offense, previous, player, tick, out DecisionReason fakeReason, out Vector2 fakeAim);
            diagnostic = new PlayerDecisionDiagnostic(player.PlayerId, fakeReason, null, fakeAim);
            return fake;
        }

        if (assignment.Kind == AssignmentKind.Carry)
        {
            // Approach the exchange while the QB owns the ball. After the exchange, PlayRuntime routes
            // to OffenseCoordination.PlanBallCarrier directly.
            PlayIntent mesh = OffenseCoordination.PlanPreHandoff(
                offense, previous, player, tick, out DecisionReason meshReason, out Vector2 meshAim);
            diagnostic = new PlayerDecisionDiagnostic(player.PlayerId, meshReason, new PlayerId(1), meshAim);
            return mesh;
        }

        if (assignment.Kind is AssignmentKind.PassProtect or AssignmentKind.RunBlock)
        {
            PlayIntent block = PlanAssignedBlock(
                offense, assignment.Kind, slot, previous, position, anchor, blockTarget, tick,
                isDoubleTeamHelp, slide, out DecisionReason blockReason, out Vector2 blockAim);
            diagnostic = new PlayerDecisionDiagnostic(
                player.PlayerId, blockReason, blockTarget > 0 ? new PlayerId(blockTarget) : null, blockAim);
            return block;
        }

        if (assignment.Kind == AssignmentKind.CheckRelease)
        {
            // If AssignBlocks detected an unblocked blitzer for the RB, pick up the blitz first!
            if (blockTarget > 0)
            {
                PlayIntent pickup = PlanAssignedBlock(
                    offense, AssignmentKind.CheckRelease, slot, previous, position, anchor, blockTarget, tick,
                    isDoubleTeamHelp, slide, out DecisionReason pickupReason, out Vector2 pickupAim);
                diagnostic = new PlayerDecisionDiagnostic(
                    player.PlayerId, pickupReason, new PlayerId(blockTarget), pickupAim);
                return pickup;
            }

            PlayIntent check = CheckRelease(previous, player, position, anchor);
            diagnostic = new PlayerDecisionDiagnostic(
                player.PlayerId, DecisionReason.CheckReleaseHold, null, anchor);
            return check;
        }

        MoveIntent routeMove = RunRoute(assignment.Route, anchor, position);
        diagnostic = new PlayerDecisionDiagnostic(player.PlayerId, DecisionReason.RouteStem, null, position);
        return new PlayIntent(routeMove, default, default);
    }

    private static PlayIntent CheckRelease(
        MatchSnapshot previous, PlayerSnapshot back, Vector2 position, Vector2 anchor)
    {
        PlayerSnapshot quarterback = RequirePlayer(previous, 1);
        Vector2 quarterbackPosition = Planar(quarterback);
        float pressure = NearestOpponentDistance(previous, back, quarterbackPosition);
        if (HasThrown(previous, quarterback.PlayerId) || pressure < ReadinessPressureMeters)
        {
            return new PlayIntent(RunRoute(RouteKind.Flat, anchor, position), default, default);
        }

        if (Vector2.Distance(position, anchor) > BackfieldHoldRadiusMeters)
        {
            return new PlayIntent(Seek(position, anchor), default, default);
        }

        float offset = quarterbackPosition.Y - position.Y;
        float lateral = offset switch
        {
            > 0f => CheckReleaseDriftAxis,
            < 0f => -CheckReleaseDriftAxis,
            _ => 0f
        };
        return new PlayIntent(new MoveIntent(0f, Axis(lateral), Sprint: false), default, default);
    }

    private static PlayIntent RunBlock(MatchSnapshot previous, PlayerSnapshot blocker, Vector2 position)
    {
        PlayerSnapshot carrier = Carrier(previous);
        PlayerSnapshot? target = NearestOpponent(previous, blocker, Planar(carrier), out _);
        if (target is null)
        {
            return new PlayIntent(default, default, default);
        }

        return new PlayIntent(
            Seek(position, Planar(target)), ContactIntent.Block(target.PlayerId), default);
    }

    private static MoveIntent RunRoute(RouteKind route, Vector2 anchor, Vector2 position)
    {
        ReadOnlySpan<Vector2> points = ReceiverRoutes.Waypoints(route);
        float lateralSign = anchor.Y < 0 ? -1f : 1f;
        int segment = 0;
        float bestDistance = float.MaxValue;
        for (int index = 0; index < points.Length - 1; index++)
        {
            Vector2 start = WorldPoint(points, index, anchor, lateralSign);
            Vector2 end = WorldPoint(points, index + 1, anchor, lateralSign);
            Vector2 delta = end - start;
            float lengthSquared = delta.LengthSquared();
            float fraction = lengthSquared <= 0.000001f
                ? 0f
                : Math.Clamp(Vector2.Dot(position - start, delta) / lengthSquared, 0f, 1f);
            float distance = Vector2.Distance(position, start + delta * fraction);
            if (distance <= bestDistance)
            {
                // A tie at a shared vertex selects the later segment, which advances the route.
                bestDistance = distance;
                segment = index;
            }
        }

        int next = segment + 1;
        while (next < points.Length - 1 &&
            Vector2.Distance(position, WorldPoint(points, next, anchor, lateralSign)) <= RouteArrivalRadiusMeters)
        {
            next++;
        }

        Vector2 target = WorldPoint(points, next, anchor, lateralSign);
        return Vector2.Distance(position, target) <= RouteArrivalRadiusMeters
            ? default
            : Seek(position, target);
    }

    private static Vector2 WorldPoint(ReadOnlySpan<Vector2> points, int index, Vector2 anchor, float lateralSign) =>
        new(anchor.X + points[index].X, anchor.Y + points[index].Y * lateralSign);

    private static MoveIntent Seek(Vector2 from, Vector2 target)
    {
        Vector2 delta = target - from;
        float distance = delta.Length();
        if (distance <= RouteArrivalRadiusMeters)
        {
            return default;
        }

        Vector2 direction = delta / distance;
        float throttle = Math.Clamp(
            MinimumThrottle + (1f - MinimumThrottle) * (distance / FullThrottleMeters), MinimumThrottle, 1f);
        bool sprint = distance >= SprintMeters && direction.X > 0f;
        return new MoveIntent(
            Axis(direction.X * throttle), Axis(direction.Y * throttle), sprint);
    }

    private static MoveIntent PocketStep(Vector2 quarterback, PlayerSnapshot? rusher)
    {
        float lateral = 0f;
        if (rusher is not null)
        {
            float offset = quarterback.Y - Planar(rusher).Y;
            lateral = offset switch
            {
                > 0f => PocketStepAxis,
                < 0f => -PocketStepAxis,
                _ => quarterback.Y >= 0f ? -PocketStepAxis : PocketStepAxis
            };
        }

        return new MoveIntent(0f, Axis(lateral), Sprint: false, KeepFacing: true);
    }

    private static MoveIntent Scramble(Vector2 quarterback, PlayerSnapshot? rusher)
    {
        float direction = 0f;
        if (rusher is not null)
        {
            float offset = quarterback.Y - Planar(rusher).Y;
            direction = offset switch
            {
                > 0f => 1f,
                < 0f => -1f,
                _ => quarterback.Y >= 0f ? -1f : 1f
            };
        }

        return new MoveIntent(0f, Axis(direction * ScrambleAxis), Sprint: false);
    }

    private static bool HasThrown(MatchSnapshot previous, PlayerId quarterback)
    {
        if (previous.Passing is not { } passing)
        {
            return false;
        }

        return passing.Ball.Phase is BallPhase.InFlight or BallPhase.Loose or BallPhase.Grounded ||
            (passing.Ball.Owner is { } owner && owner != quarterback);
    }

    private static PlayerSnapshot Carrier(MatchSnapshot previous)
    {
        if (previous.Passing is { Ball.Owner: { } owner } &&
            FindPlayer(previous, owner.Value) is { } carrier)
        {
            return carrier;
        }

        return RequirePlayer(previous, 1);
    }

    private static PlayerSnapshot? NearestOpponent(
        MatchSnapshot previous, PlayerSnapshot self, Vector2 position, out float distance)
    {
        PlayerSnapshot? nearest = null;
        distance = NoOpponentMeters;
        foreach (PlayerSnapshot candidate in previous.Players)
        {
            if (candidate.TeamId == self.TeamId)
            {
                continue;
            }

            float candidateDistance = Vector2.Distance(position, Planar(candidate));
            if (nearest is null || candidateDistance < distance)
            {
                nearest = candidate;
                distance = candidateDistance;
            }
        }

        if (nearest is null)
        {
            distance = NoOpponentMeters;
        }

        return nearest;
    }

    private static float NearestOpponentDistance(
        MatchSnapshot previous, PlayerSnapshot self, Vector2 position)
    {
        NearestOpponent(previous, self, position, out float distance);
        return distance;
    }

    private static PlayAssignment? FindAssignment(PlayDefinition definition, int slot)
    {
        foreach (PlayAssignment assignment in definition.Assignments)
        {
            if (assignment.Slot == slot)
            {
                return assignment;
            }
        }

        return null;
    }

    private static PlaySlot? FindSlot(PlayDefinition definition, int slot)
    {
        foreach (PlaySlot candidate in definition.Slots)
        {
            if (candidate.Slot == slot)
            {
                return candidate;
            }
        }

        return null;
    }

    private static void ValidateOffense(PlayDefinition offense)
    {
        ArgumentNullException.ThrowIfNull(offense.Slots);
        ArgumentNullException.ThrowIfNull(offense.Assignments);
        if (offense.Slots.Count is < 1 or > 11)
        {
            throw new ArgumentException(
                "The offense definition needs between one and eleven aligned slots.", nameof(offense));
        }

        foreach (PlaySlot slot in offense.Slots)
        {
            if (slot is null || slot.Slot is < 0 or > 21)
            {
                throw new ArgumentException("The offense definition has an invalid slot.", nameof(offense));
            }

            ValidateSlot(slot);
        }

        foreach (PlayAssignment assignment in offense.Assignments)
        {
            if (assignment is null || assignment.Slot is < 0 or > 21 ||
                !Enum.IsDefined(assignment.Kind) || assignment.TargetSlot is < -1 or > 21 ||
                !float.IsFinite(assignment.ZoneCenter.X) || !float.IsFinite(assignment.ZoneCenter.Y) ||
                !(assignment.DepthMeters is >= -5 and <= 40))
            {
                throw new ArgumentException("The offense definition has an invalid assignment.", nameof(offense));
            }

            if (assignment.Kind == AssignmentKind.PassRoute && !Enum.IsDefined(assignment.Route))
            {
                throw new ArgumentException("The offense definition has an unknown route.", nameof(offense));
            }
        }

        ValidateQuarterbackSlot(offense);
    }

    private static void ValidateQuarterbackSlot(PlayDefinition offense)
    {
        PlaySlot? slot = FindSlot(offense, 0);
        if (slot is null || slot.Role != PositionRole.Quarterback)
        {
            throw new ArgumentException(
                "The offense definition must align a quarterback at slot zero.", nameof(offense));
        }
    }

    private static void ValidateSlot(PlaySlot slot)
    {
        if (!Enum.IsDefined(slot.Role) ||
            !float.IsFinite(slot.AlignmentMeters.X) || !float.IsFinite(slot.AlignmentMeters.Y) ||
            MathF.Abs(slot.AlignmentMeters.X) > 60f || MathF.Abs(slot.AlignmentMeters.Y) > 40f)
        {
            throw new ArgumentException(
                "The slot needs a defined role and a bounded finite alignment.", nameof(slot));
        }
    }

    private static PlayerSnapshot RequirePlayer(MatchSnapshot previous, int playerId) =>
        FindPlayer(previous, playerId) ??
        throw new ArgumentException("The committed snapshot does not contain the planned player.", nameof(previous));

    private static PlayerSnapshot? FindPlayer(MatchSnapshot previous, int playerId)
    {
        foreach (PlayerSnapshot player in previous.Players)
        {
            if (player.PlayerId.Value == playerId)
            {
                return player;
            }
        }

        return null;
    }

    private static Vector2 Planar(PlayerSnapshot player) =>
        new(player.PositionMeters.X, player.PositionMeters.Y);

    private static float Axis(float value) => value == 0f ? 0f : Math.Clamp(value, -1f, 1f);
}

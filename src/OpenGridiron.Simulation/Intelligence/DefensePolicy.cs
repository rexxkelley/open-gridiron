// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Intelligence;

/// <summary>
/// One tick of defensive movement and contact. Coverage keeps the contact action empty; only the ball
/// carrier, loose-ball recovery and an in-range rush target may author contact.
/// </summary>
internal readonly record struct DefenseIntent(MoveIntent Move, ContactIntent Contact);

/// <summary>
/// Assignment-driven defensive policy for the M4 practice slice. Every plan reads the prior committed
/// snapshot only: player positions, velocities, the ball's phase/owner/position and the defender's own
/// assignment. It never reads the opposing play definition, opposing assignments or the published
/// intelligence projection. The reaction lag is exactly one committed tick because the snapshot is the
/// previous tick's state.
/// </summary>
internal static class DefensePolicy
{
    /// <summary>Outside leverage: trail the receiver by this much on the shoulder away from the ball.</summary>
    private const float ManLeverageMeters = 0.9f;

    /// <summary>When the away-from-ball direction is not already downfield, keep at least this X component.</summary>
    private const float MinimumDeepLeverageComponent = 0.35f;

    /// <summary>A receiver inside this distance can be attacked when the ball arrives.</summary>
    private const float ContestRadiusMeters = 2f;

    /// <summary>The in-flight ball must be this close to the receiver for a contest opportunity.</summary>
    private const float ContestBallRadiusMeters = 6f;

    /// <summary>Man/zone defenders may leave a covered target to tackle a carrier inside this distance.</summary>
    private const float CarrierPursuitRadiusMeters = 4f;

    /// <summary>A target closer than this is considered covered ("not open") for the carrier check.</summary>
    private const float NotOpenSeparationMeters = 2f;

    /// <summary>Underneath zone reaction radius to the nearest opponent.</summary>
    private const float ZoneReactionRadiusMeters = 8f;

    /// <summary>Cover 2 deep-half landmark as a fraction of the alignment-to-zone-center drop.</summary>
    private const float DeepHalfAnchorFraction = 0.6f;

    /// <summary>A zone assignment at or beyond this depth may be treated as a deep half without a safety role.</summary>
    private const float DeepZoneDepthMeters = 10f;

    /// <summary>A non-safety deep half must be offset from the middle by at least this much.</summary>
    private const float DeepHalfMinimumOffsetMeters = 6f;

    /// <summary>Cover 3 middle safety adds this much depth to the zone center.</summary>
    private const float MiddleSafetyExtraDepthMeters = 8f;

    /// <summary>A safety whose zone center is this close to the middle plays the deep middle.</summary>
    private const float MiddleZoneHalfWidthMeters = 4f;

    /// <summary>Cover 3 cornerbacks drive on receivers entering this radius.</summary>
    private const float CornerDriveRadiusMeters = 6f;

    /// <summary>The M4 baseline fixes the quarterback at roster slot zero.</summary>
    private const int QuarterbackRosterSlot = 0;

    /// <summary>Closing-time lead bounds shared with the M3 pursuit helper.</summary>
    private const float LeadDistanceDivisorMeters = 7f;
    private const float MinimumLeadSeconds = 0.05f;
    private const float MaximumLeadSeconds = 0.4f;

    private const float RushTackleRadiusMeters = 2.5f;
    private const float PursueTackleRadiusMeters = 2.5f;

    /// <summary>Contain landmark lateral clamp around the assignment's zone center.</summary>
    private const float ContainLateralClampMeters = 3f;

    /// <summary>Contain never asks for more than this axis magnitude.</summary>
    private const float ContainMaximumIntentMagnitude = 0.7f;

    private const float ArrivalRadiusMeters = 0.25f;
    private const float ApproachDistanceMeters = 3f;
    private const float MinimumApproachMagnitude = 0.35f;
    private const float SprintDistanceMeters = 4.5f;
    private const float PlanarEpsilon = 0.0001f;

    /// <summary>
    /// Plans one defender's tick from its own assignment and the prior snapshot. Unsupported assignment
    /// kinds, undefined enums, unbounded slots/targets and non-finite geometry are rejected.
    /// </summary>
    public static DefenseIntent Plan(PlayAssignment assignment, PlaySlot slot, MatchSnapshot previous,
        int playerSlot, CoverageShell shell, int tick)
    {
        Validate(assignment, slot, previous, playerSlot, shell, tick);

        PlayerSnapshot? self = FindRosterSlot(previous, playerSlot);
        if (self is null)
        {
            throw new ArgumentException(
                "The committed snapshot does not contain the planning roster slot.", nameof(playerSlot));
        }

        BallView ball = ReadBall(previous);
        return assignment.Kind switch
        {
            AssignmentKind.ManCover => PlanMan(self, assignment, previous, ball),
            AssignmentKind.ZoneCover when shell == CoverageShell.Man && slot.Role != PositionRole.Safety =>
                PlanMan(self, assignment, previous, ball),
            AssignmentKind.ZoneCover => PlanZone(self, assignment, slot, previous, ball, shell),
            AssignmentKind.Rush => PlanRush(self, previous, ball),
            AssignmentKind.Pursue => PlanPursue(self, ball),
            AssignmentKind.Contain => PlanContain(self, assignment, ball),
            _ => throw new ArgumentException(
                "The defense policy only executes defensive assignments.", nameof(assignment))
        };
    }

    /// <summary>
    /// Man leverage: trail the target 0.9 m on the far shoulder from the ball. The downfield component is
    /// clamped so an unusual ball position cannot pull the defender underneath the receiver. With the ball
    /// snapped behind the receiver this is the normal over-the-top trail.
    /// </summary>
    private static DefenseIntent PlanMan(PlayerSnapshot self, PlayAssignment assignment, MatchSnapshot previous,
        BallView ball)
    {
        PlayerSnapshot? receiver = ResolveCoverageTarget(assignment, previous, self);
        if (receiver is null)
        {
            return default;
        }

        Vector2 selfPosition = Planar(self.PositionMeters);
        Vector2 receiverPosition = Planar(receiver.PositionMeters);
        bool contest = ball.Present && ball.Phase == BallPhase.InFlight &&
            Vector2.Distance(selfPosition, receiverPosition) <= ContestRadiusMeters &&
            Vector2.Distance(Planar(ball.PositionMeters), receiverPosition) <= ContestBallRadiusMeters;
        MoveIntent move = contest
            ? DriveToward(selfPosition, receiverPosition)
            : Seek(selfPosition, LeverageTarget(receiverPosition + Planar(receiver.VelocityMetersPerSecond) * 0.14f, ball));
        return CoverageIntent(self, ball, receiver, move);
    }

    /// <summary>
    /// Zone coverage. Cover 2 drops the safeties to 60 percent of the alignment-to-zone-center landmark and
    /// reacts underneath within 8 m. Cover 3 adds 8 m of middle safety depth and lets corners drive on a
    /// receiver within 6 m. Zone coverage never pinpoints an opposing route: only the nearest visible body
    /// and the assignment's own zone center are used.
    /// </summary>
    private static DefenseIntent PlanZone(PlayerSnapshot self, PlayAssignment assignment, PlaySlot slot,
        MatchSnapshot previous, BallView ball, CoverageShell shell)
    {
        PlayerSnapshot? nearest = NearestOpponent(self, previous);
        Vector2 selfPosition = Planar(self.PositionMeters);
        Vector2 zoneCenter = assignment.ZoneCenter;

        MoveIntent move;
        if (shell == CoverageShell.Cover2)
        {
            if (IsDeepHalf(slot, assignment))
            {
                Vector2 landmark = Vector2.Lerp(slot.AlignmentMeters, zoneCenter, DeepHalfAnchorFraction);
                move = Seek(selfPosition, landmark);
            }
            else
            {
                move = ZoneDrop(selfPosition, zoneCenter, nearest);
            }
        }
        else if (IsMiddleSafety(slot, assignment))
        {
            var landmark = new Vector2(zoneCenter.X + MiddleSafetyExtraDepthMeters, zoneCenter.Y);
            move = Seek(selfPosition, landmark);
        }
        else if (slot.Role == PositionRole.Cornerback)
        {
            move = CornerDrop(selfPosition, zoneCenter, nearest);
        }
        else
        {
            move = ZoneDrop(selfPosition, zoneCenter, nearest);
        }

        return CoverageIntent(self, ball, nearest, move);
    }

    /// <summary>Rush the quarterback's committed position with the M3 closing-time lead.</summary>
    private static DefenseIntent PlanRush(PlayerSnapshot self, MatchSnapshot previous, BallView ball)
    {
        Vector2 selfPosition = Planar(self.PositionMeters);
        PlayerSnapshot? quarterback = ball.HasOpponentCarrier(self)
            ? ball.Carrier
            : FindRosterSlot(previous, QuarterbackRosterSlot);
        if (quarterback is null || quarterback.PlayerId == self.PlayerId)
        {
            return default;
        }

        Vector2 quarterbackPosition = Planar(quarterback.PositionMeters);
        Vector2 quarterbackVelocity = Planar(quarterback.VelocityMetersPerSecond);
        float distance = Vector2.Distance(selfPosition, quarterbackPosition);
        float leadSeconds = Math.Clamp(
            distance / LeadDistanceDivisorMeters, MinimumLeadSeconds, MaximumLeadSeconds);
        Vector2 intercept = quarterbackPosition + quarterbackVelocity * leadSeconds;
        bool canTackle = ball.Present && ball.Phase is BallPhase.Possessed or BallPhase.Preparing &&
            ball.Carrier is { } carrier && carrier.PlayerId == quarterback.PlayerId &&
            carrier.TeamId != self.TeamId;
        if (canTackle && distance <= RushTackleRadiusMeters)
        {
            return new DefenseIntent(DriveToward(selfPosition, quarterbackPosition), ContactIntent.Tackle());
        }

        return new DefenseIntent(Seek(selfPosition, intercept), default);
    }

    /// <summary>Recover a loose ball; otherwise pursue a live carrier with the closing-time lead.</summary>
    private static DefenseIntent PlanPursue(PlayerSnapshot self, BallView ball)
    {
        if (!ball.Present)
        {
            return default;
        }

        Vector2 selfPosition = Planar(self.PositionMeters);
        if (ball.Phase is BallPhase.Loose or BallPhase.Grounded)
        {
            return new DefenseIntent(Seek(selfPosition, Planar(ball.PositionMeters)), ContactIntent.Recover());
        }

        if (ball.Phase == BallPhase.InFlight)
        {
            return new DefenseIntent(Seek(selfPosition, Planar(ball.PositionMeters)), default);
        }

        if (ball.Phase is not (BallPhase.Possessed or BallPhase.Preparing) ||
            ball.Carrier is not { } carrier || carrier.TeamId == self.TeamId ||
            carrier.PlayerId == self.PlayerId)
        {
            return default;
        }

        return ChaseCarrier(self, carrier);
    }

    internal static DefenseIntent ChaseCarrier(PlayerSnapshot self, PlayerSnapshot carrier)
    {
        Vector2 selfPosition = Planar(self.PositionMeters);
        Vector2 carrierPosition = Planar(carrier.PositionMeters);
        float distance = Vector2.Distance(selfPosition, carrierPosition);
        if (distance <= PursueTackleRadiusMeters)
        {
            return new DefenseIntent(DriveToward(selfPosition, carrierPosition), ContactIntent.Tackle());
        }

        Vector2 carrierVelocity = Planar(carrier.VelocityMetersPerSecond);
        float leadSeconds = Math.Clamp(
            distance / LeadDistanceDivisorMeters, MinimumLeadSeconds, MaximumLeadSeconds);
        return new DefenseIntent(
            Seek(selfPosition, carrierPosition + carrierVelocity * leadSeconds), default);
    }

    internal static MoveIntent BreakOnPass(PlayerSnapshot defender, Vector3 intercept) =>
        DriveToward(Planar(defender.PositionMeters), Planar(intercept));

    /// <summary>
    /// Contain keeps the assignment's longitudinal landmark and mirrors the carrier's clamped lateral
    /// position. Approach magnitude is capped at 0.7 so the defender never overcommits.
    /// </summary>
    private static DefenseIntent PlanContain(PlayerSnapshot self, PlayAssignment assignment, BallView ball)
    {
        Vector2 anchor = ball.Carrier is { } carrier
            ? Planar(carrier.PositionMeters)
            : ball.Present ? Planar(ball.PositionMeters) : Vector2.Zero;
        float lateral = Math.Clamp(anchor.Y, -ContainLateralClampMeters, ContainLateralClampMeters);
        var landmark = new Vector2(assignment.ZoneCenter.X, lateral + assignment.ZoneCenter.Y);
        MoveIntent move = Seek(
            Planar(self.PositionMeters), landmark, ContainMaximumIntentMagnitude, allowSprint: false);
        return new DefenseIntent(move, default);
    }

    /// <summary>
    /// A covered man/zone target can be abandoned for a nearby live carrier. The runtime still owns
    /// tackle eligibility; the policy only authors Tackle against an opponent who actually has the ball.
    /// </summary>
    private static DefenseIntent CoverageIntent(PlayerSnapshot self, BallView ball,
        PlayerSnapshot? coverageTarget, MoveIntent coverageMove)
    {
        if (!ball.Present || ball.Phase is not (BallPhase.Possessed or BallPhase.Preparing) ||
            ball.Carrier is not { } carrier || carrier.TeamId == self.TeamId ||
            carrier.PlayerId == self.PlayerId)
        {
            return new DefenseIntent(coverageMove, default);
        }

        Vector2 selfPosition = Planar(self.PositionMeters);
        Vector2 carrierPosition = Planar(carrier.PositionMeters);
        if (Vector2.Distance(selfPosition, carrierPosition) > CarrierPursuitRadiusMeters)
        {
            return new DefenseIntent(coverageMove, default);
        }

        bool targetNotOpen = coverageTarget is null ||
            coverageTarget.PlayerId == carrier.PlayerId ||
            Vector2.Distance(selfPosition, Planar(coverageTarget.PositionMeters)) <= NotOpenSeparationMeters;
        return targetNotOpen
            ? new DefenseIntent(DriveToward(selfPosition, carrierPosition), ContactIntent.Tackle())
            : new DefenseIntent(coverageMove, default);
    }

    private static MoveIntent ZoneDrop(Vector2 selfPosition, Vector2 zoneCenter, PlayerSnapshot? nearest)
    {
        if (nearest is not null &&
            Vector2.Distance(selfPosition, Planar(nearest.PositionMeters)) <= ZoneReactionRadiusMeters)
        {
            Vector2 receiver = Planar(nearest.PositionMeters);
            return Seek(selfPosition, (receiver + zoneCenter) * 0.5f);
        }

        return Seek(selfPosition, zoneCenter);
    }

    private static MoveIntent CornerDrop(Vector2 selfPosition, Vector2 zoneCenter, PlayerSnapshot? nearest)
    {
        if (nearest is not null &&
            Vector2.Distance(selfPosition, Planar(nearest.PositionMeters)) <= CornerDriveRadiusMeters)
        {
            return DriveToward(selfPosition, Planar(nearest.PositionMeters));
        }

        return Seek(selfPosition, zoneCenter);
    }

    private static Vector2 LeverageTarget(Vector2 receiverPosition, BallView ball)
    {
        Vector2 away;
        if (ball.Present)
        {
            away = receiverPosition - Planar(ball.PositionMeters);
            if (away.LengthSquared() <= PlanarEpsilon * PlanarEpsilon)
            {
                away = Vector2.UnitX;
            }
            else
            {
                away /= away.Length();
            }
        }
        else
        {
            away = Vector2.UnitX;
        }

        if (away.X < MinimumDeepLeverageComponent)
        {
            away = new Vector2(MinimumDeepLeverageComponent, away.Y);
            away /= away.Length();
        }

        return receiverPosition + away * ManLeverageMeters;
    }

    private static bool IsDeepHalf(PlaySlot slot, PlayAssignment assignment) =>
        slot.Role == PositionRole.Safety ||
        (assignment.DepthMeters >= DeepZoneDepthMeters &&
            MathF.Abs(assignment.ZoneCenter.Y) >= DeepHalfMinimumOffsetMeters);

    private static bool IsMiddleSafety(PlaySlot slot, PlayAssignment assignment) =>
        slot.Role == PositionRole.Safety &&
        MathF.Abs(assignment.ZoneCenter.Y) <= MiddleZoneHalfWidthMeters;

    private static PlayerSnapshot? ResolveCoverageTarget(PlayAssignment assignment, MatchSnapshot previous,
        PlayerSnapshot self)
    {
        if (assignment.TargetSlot >= 0 && FindRosterSlot(previous, assignment.TargetSlot) is { } target &&
            target.PlayerId != self.PlayerId && target.TeamId != self.TeamId)
        {
            return target;
        }

        return NearestOpponent(self, previous);
    }

    /// <summary>
    /// Nearest opponent by planar distance. Eligibility is not part of the committed snapshot, so team
    /// identity is the only available filter. Ties resolve to the lowest roster slot because the snapshot
    /// is sorted and the comparison is strict.
    /// </summary>
    private static PlayerSnapshot? NearestOpponent(PlayerSnapshot self, MatchSnapshot previous)
    {
        PlayerSnapshot? nearest = null;
        float bestDistance = float.MaxValue;
        foreach (PlayerSnapshot candidate in previous.Players)
        {
            if (candidate.PlayerId == self.PlayerId || candidate.TeamId == self.TeamId)
            {
                continue;
            }

            float distance = Vector2.Distance(
                Planar(self.PositionMeters), Planar(candidate.PositionMeters));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                nearest = candidate;
            }
        }

        return nearest;
    }

    private static PlayerSnapshot? FindRosterSlot(MatchSnapshot snapshot, int rosterSlot)
    {
        if (rosterSlot is < 0 or > 21)
        {
            return null;
        }

        IReadOnlyList<PlayerSnapshot> players = snapshot.Players;
        int playerId = rosterSlot + 1;
        if (rosterSlot < players.Count && players[rosterSlot].PlayerId.Value == playerId)
        {
            return players[rosterSlot];
        }

        foreach (PlayerSnapshot player in players)
        {
            if (player.PlayerId.Value == playerId)
            {
                return player;
            }
        }

        return null;
    }

    private static BallView ReadBall(MatchSnapshot previous)
    {
        if (previous.Passing is null)
        {
            return default;
        }

        BallSnapshot ball = previous.Passing.Ball;
        PlayerSnapshot? carrier = ball.Owner is { } owner
            ? FindRosterSlot(previous, owner.Value - 1)
            : null;
        return new BallView(true, ball.Phase, ball.PositionMeters, carrier);
    }

    private static MoveIntent Seek(Vector2 from, Vector2 target) =>
        Seek(from, target, maximumMagnitude: 1f, allowSprint: true);

    /// <summary>
    /// Bounded arrival steering. The axis magnitude is a pure function of remaining distance so no wall
    /// clock or athlete-specific speed is invented; M1 owns the actual acceleration and speed cap.
    /// </summary>
    private static MoveIntent Seek(Vector2 from, Vector2 target, float maximumMagnitude, bool allowSprint)
    {
        Vector2 delta = target - from;
        float distance = delta.Length();
        if (distance <= ArrivalRadiusMeters)
        {
            return default;
        }

        float magnitude = MathF.Min(
            Math.Clamp(distance / ApproachDistanceMeters, MinimumApproachMagnitude, 1f), maximumMagnitude);
        Vector2 direction = delta / distance;
        return new MoveIntent(
            direction.X * magnitude, direction.Y * magnitude,
            allowSprint && distance > SprintDistanceMeters);
    }

    private static MoveIntent DriveToward(Vector2 from, Vector2 target)
    {
        Vector2 delta = target - from;
        float distance = delta.Length();
        if (distance <= PlanarEpsilon)
        {
            return default;
        }

        Vector2 direction = delta / distance;
        return new MoveIntent(direction.X, direction.Y, Sprint: true);
    }

    private static Vector2 Planar(Vector3 value) => new(value.X, value.Y);

    private static void Validate(PlayAssignment assignment, PlaySlot slot, MatchSnapshot previous,
        int playerSlot, CoverageShell shell, int tick)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(previous);
        if (!Enum.IsDefined(shell))
        {
            throw new ArgumentException("The coverage shell must be defined.", nameof(shell));
        }

        if (playerSlot is < 0 or > 21)
        {
            throw new ArgumentException("The planning slot must be a roster slot in 0..21.", nameof(playerSlot));
        }

        if (tick < 0)
        {
            throw new ArgumentException("The planning tick cannot be negative.", nameof(tick));
        }

        if (assignment.Slot is < 0 or > 21 || assignment.Slot != playerSlot)
        {
            throw new ArgumentException(
                "The assignment must belong to the planning roster slot.", nameof(assignment));
        }

        if (!Enum.IsDefined(assignment.Kind) ||
            assignment.Kind is not (AssignmentKind.ManCover or AssignmentKind.ZoneCover or
                AssignmentKind.Rush or AssignmentKind.Pursue or AssignmentKind.Contain))
        {
            throw new ArgumentException("The assignment must be a defensive kind.", nameof(assignment));
        }

        if (assignment.TargetSlot is < -1 or > 21)
        {
            throw new ArgumentException("The assignment target must be -1 or a slot in 0..21.", nameof(assignment));
        }

        if (!float.IsFinite(assignment.ZoneCenter.X) || !float.IsFinite(assignment.ZoneCenter.Y) ||
            !float.IsFinite(assignment.DepthMeters))
        {
            throw new ArgumentException("The assignment geometry must be finite.", nameof(assignment));
        }

        if (slot.Slot is < 0 or > 21 || slot.Slot != playerSlot)
        {
            throw new ArgumentException("The play slot must belong to the planning roster slot.", nameof(slot));
        }

        if (!Enum.IsDefined(slot.Role))
        {
            throw new ArgumentException("The play slot role must be defined.", nameof(slot));
        }

        if (!float.IsFinite(slot.AlignmentMeters.X) || !float.IsFinite(slot.AlignmentMeters.Y))
        {
            throw new ArgumentException("The play slot alignment must be finite.", nameof(slot));
        }
    }

    private readonly record struct BallView(
        bool Present, BallPhase Phase, Vector3 PositionMeters, PlayerSnapshot? Carrier)
    {
        public bool HasOpponentCarrier(PlayerSnapshot self) =>
            Carrier is { } carrier && carrier.TeamId != self.TeamId && carrier.PlayerId != self.PlayerId;
    }
}

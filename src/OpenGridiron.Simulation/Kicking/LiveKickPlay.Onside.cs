// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Kicking;

/// <summary>
/// Live onside kick: the kicking team's hands unit, the receiving hands unit and a low, seeded
/// bounce contest resolved by the first lawful recovery. The ten-yard restraining line, illegal
/// early touching and the sideline/end-line outcomes are all decided here by committed state.
/// </summary>
public sealed partial class LiveKickPlay
{
    /// <summary>The kicking team may not touch a declared onside kick before it travels ten yards.</summary>
    private const float OnsideRestrainingLineMeters = OnsideContest.LegalTravelMeters;

    /// <summary>Hands players line up just behind the tee so they are behind the ball at the strike.</summary>
    private const float OnsideHandsBehindMeters = 0.8f;

    private const float OnsideReceiverFrontYards = 10.5f;
    private const float OnsideReceiverBackYards = 13f;
    private const float OnsideReturnerYards = 27f;

    /// <summary>A ball at or below this height can be fielded by a hands player.</summary>
    private const float OnsideFieldingHeightMeters = 1.3f;

    /// <summary>The low bounce may kick back toward the kicking team once the ball is legal.</summary>
    private const float OnsideBackwardBounceChance = 0.42f;

    private const int OnsideReceiverReadTicks = 18;
    private const int OnsideReceiverReadJitterTicks = 14;
    private const int OnsideMaximumBounces = 7;

    /// <summary>A fast line-drive kick is harder to field cleanly than a slow bouncing ball.</summary>
    private const float OnsideFastBallSpeedMetersPerSecond = 10f;
    private const float OnsideFastBallFieldingRadiusMeters = 0.85f;

    private bool _onsideCrossedRestrainingLine;
    private bool _onsideReceivingTouched;
    private bool _onsideMuffedByReceiving;
    private int _onsideBounceCount;

    /// <summary>True when the first touching was an illegal early touch by the kicking team.</summary>
    internal bool OnsideIllegalTouching { get; private set; }

    /// <summary>True when the first touch belonged to the kicking team, legally or not.</summary>
    internal bool OnsideFirstTouchByKickingTeam { get; private set; }

    /// <summary>Distance the ball had traveled when it was first touched, in meters.</summary>
    internal float OnsideFirstTouchTravelMeters { get; private set; }

    /// <summary>Tick of the first touching, or -1 before anyone touches the ball.</summary>
    internal int OnsideFirstTouchTick { get; private set; } = -1;

    /// <summary>Number of committed ground contacts in the onside bounce contest.</summary>
    internal int OnsideBounceCount => _onsideBounceCount;

    /// <summary>True once the ball has traveled the ten yards required for a legal kicking recovery.</summary>
    internal bool OnsideCrossedRestrainingLine => _onsideCrossedRestrainingLine;

    /// <summary>True when a receiving hands player muffed the first touch and the ball stayed live.</summary>
    internal bool OnsideMuffedByReceiving => _onsideMuffedByReceiving;

    /// <summary>A kicking recovery is legal after ten yards or after any receiving-team touch.</summary>
    private bool OnsideKickingTouchIsLegal => _onsideCrossedRestrainingLine || _onsideReceivingTouched;

    private float OnsideTravelMeters(float worldX) =>
        (worldX - _start.KickSpotX) * _start.KickingAttackSign;

    private static float OnsideHandsScore(RosterPlayerDefinition player) =>
        RoleBonus(player, PositionRole.Receiver, PositionRole.RunningBack, PositionRole.Cornerback,
            PositionRole.Safety, PositionRole.TightEnd) +
        5f * player.Catch.Hands + 3f * player.Catch.Tracking +
        1.5f * player.Physical.MaxSprintSpeedMetersPerSecond - 0.02f * player.DepthOrder;

    /// <summary>
    /// Declared onside alignment: the kicker, six hands players on the aim side, four escorts on the
    /// other side, the receiving hands unit at ten to thirteen yards and one deep returner. Every
    /// kicking player starts behind the ball.
    /// </summary>
    private void BuildOnsideUnits(List<LiveActor> actors)
    {
        TeamDefinition kicking = _start.KickingTeamDefinition;
        TeamDefinition receiving = _start.ReceivingTeamDefinition;
        bool[] kickingUsed = new bool[kicking.Roster.Length];
        bool[] receivingUsed = new bool[receiving.Roster.Length];
        float tee = _start.KickSpotX;
        int sign = _start.KickingAttackSign;

        int kicker = Best(kicking, kickingUsed, static player => player.Kicker is { } attributes
            ? 1000 - 10 * player.DepthOrder + attributes.LegStrength
            : 0);
        AddActor(actors, kicking, kickingTeam: true, LiveRole.KickoffKicker, kicker,
            Skilled ? new Vector2(tee - sign * OnsideRunMeters, FromLeft(kicking.Roster[kicker]) * OnsideSideMeters) : new Vector2(tee - sign * 1.6f, 0), 0);

        // The aim side is the overloaded hands side; a zero aim picks a side from the seeded stream.
        float aimSide = _start.Intent.AimOffsetRadians switch
        {
            > 0 => 1,
            < 0 => -1,
            _ => Unit(ref _random) < 0.5f ? -1 : 1
        };
        for (int lane = 0; lane < 6; lane++)
        {
            float lateral = aimSide * (1.4f + 1.25f * lane);
            int player = Best(kicking, kickingUsed, OnsideHandsScore);
            AddActor(actors, kicking, kickingTeam: true, LiveRole.OnsideHands, player,
                new Vector2(tee - sign * (OnsideHandsBehindMeters + 0.12f * lane), lateral), lateral);
        }

        for (int lane = 0; lane < 4; lane++)
        {
            float lateral = -aimSide * (2.5f + 2.2f * lane);
            int player = Best(kicking, kickingUsed, CoverageScore);
            AddActor(actors, kicking, kickingTeam: true, LiveRole.OnsideEscort, player,
                new Vector2(tee - sign * (OnsideHandsBehindMeters + 0.12f * lane), lateral), lateral);
        }

        for (int lane = 0; lane < 10; lane++)
        {
            bool front = lane < 5;
            int row = front ? lane : lane - 5;
            float lateral = front ? (row - 2f) * 6.4f : (row - 2f) * 8f;
            float depth = front ? OnsideReceiverFrontYards : OnsideReceiverBackYards;
            int player = Best(receiving, receivingUsed, OnsideHandsScore);
            AddActor(actors, receiving, kickingTeam: false, LiveRole.OnsideReceiver, player,
                new Vector2(tee + sign * depth * Yard, lateral), lateral);
        }

        int returner = Best(receiving, receivingUsed, ReturnerScore);
        AddActor(actors, receiving, kickingTeam: false, LiveRole.KickoffReturner, returner,
            new Vector2(tee + sign * OnsideReturnerYards * Yard, 0), 0);
    }

    /// <summary>The kicking unit holds behind the ball until the strike.</summary>
    private void MoveOnsideSetup()
    {
        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (_hasCommand && index == _controlledIndex && actor.Role != LiveRole.KickoffKicker)
            {
                MoveControlled(actor);
                ApplyControlledContact(actor);
                if (actor.KickingTeam)
                {
                    // A kicking player may not cross the ball before the strike.
                    float limit = _start.KickSpotX - _start.KickingAttackSign * 0.05f;
                    if ((actor.Position.X - limit) * _start.KickingAttackSign > 0)
                    {
                        actor.Position = actor.Position with { X = limit };
                        actor.Velocity = actor.Velocity with { X = 0 };
                    }
                }

                continue;
            }

            if (actor.Role == LiveRole.KickoffKicker && Skilled)
            {
                MoveKickoffApproach(actor);
                continue;
            }

            if (actor.Role == LiveRole.KickoffKicker)
            {
                Steer(actor, new Vector2(_start.KickSpotX, 0), actor.MaxSpeed, braking: true);
                continue;
            }

            Steer(actor, actor.Anchor, actor.MaxSpeed, braking: true);
        }
    }

    /// <summary>
    /// After the strike, the six hands players converge from behind, the four escorts pick up the
    /// nearest receiving hands player, the receiving unit reacts after its read delay and the
    /// returner stays deep unless the kick carries past the hands unit.
    /// </summary>
    private void MoveOnsideUnits()
    {
        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (HasMovementControl(index))
            {
                MoveControlled(actor);
                ApplyControlledContact(actor);
                continue;
            }

            switch (actor.Role)
            {
                case LiveRole.KickoffKicker when Skilled:
                    // He goes after it like everybody else, a step behind them.
                    Steer(actor, OnsideRecoveryTarget(approachFromBehind: true) - new Vector2(_start.KickingAttackSign * 2.5f, 0),
                        actor.MaxSpeed, braking: true);
                    break;
                case LiveRole.KickoffKicker:
                    Steer(actor, new Vector2(_start.KickSpotX - _start.KickingAttackSign * 2f, 0),
                        actor.MaxSpeed, braking: true);
                    break;
                case LiveRole.OnsideHands:
                    Steer(actor, OnsideRecoveryTarget(approachFromBehind: true), actor.SprintSpeed, braking: false);
                    break;
                case LiveRole.OnsideEscort:
                    int target = NearestOnsideReceiver(actor);
                    Steer(actor, target >= 0 ? Ground(_actors[target]) : OnsideRecoveryTarget(approachFromBehind: true),
                        actor.SprintSpeed, braking: false);
                    break;
                case LiveRole.OnsideReceiver:
                    if (_elapsedTicks < actor.ReleaseTick)
                    {
                        Steer(actor, actor.Anchor, actor.MaxSpeed, braking: true);
                    }
                    else
                    {
                        Steer(actor, OnsideRecoveryTarget(approachFromBehind: false), actor.SprintSpeed, braking: false);
                    }

                    break;
                case LiveRole.KickoffReturner:
                    Steer(actor, OnsideReturnerTarget(), actor.SprintSpeed, braking: false);
                    break;
                default:
                    Steer(actor, actor.Anchor, actor.MaxSpeed, braking: true);
                    break;
            }
        }
    }

    private Vector2 OnsideRecoveryTarget(bool approachFromBehind)
    {
        Vector2 point;
        if (_ballInFlight && _firstGroundTick < 0)
        {
            point = _predictedLanding;
        }
        else
        {
            point = XY(_ballPosition + _ballVelocity * 0.16f);
        }

        point.X = Math.Clamp(point.X, -EndLine + 1f, EndLine - 1f);
        point.Y = Math.Clamp(point.Y, -Sideline + 1f, Sideline - 1f);
        float offset = (approachFromBehind ? -1f : 1f) * _start.KickingAttackSign * 0.55f;
        return new Vector2(point.X + offset, point.Y);
    }

    private Vector2 OnsideReturnerTarget()
    {
        Vector2 ball = XY(_ballPosition);
        if (OnsideTravelMeters(ball.X) > 20f * Yard)
        {
            return ball;
        }

        return new Vector2(
            _start.KickSpotX + _start.KickingAttackSign * OnsideReturnerYards * Yard,
            Math.Clamp(ball.Y * 0.45f, -Sideline + 2f, Sideline - 2f));
    }

    private int NearestOnsideReceiver(LiveActor actor)
    {
        int best = -1;
        float bestDistance = 18f * 18f;
        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor other = _actors[index];
            if (other.Role != LiveRole.OnsideReceiver || other.EngagedWith >= 0)
            {
                continue;
            }

            float distance = Vector2.DistanceSquared(Ground(actor), Ground(other));
            if (distance < bestDistance ||
                distance == bestDistance && best >= 0 && other.PlayerId < _actors[best].PlayerId)
            {
                bestDistance = distance;
                best = index;
            }
        }

        return best;
    }

    /// <summary>
    /// The first lawful touching is the only possession decision. The receiving team may field the
    /// ball anywhere; the kicking team only after the ball has crossed the ten-yard restraining line.
    /// An early kicking touch awards the receiving team the spot, deterministically.
    /// </summary>
    private bool TryFieldOnsideLooseBall()
    {
        float travel = OnsideTravelMeters(_ballPosition.X);
        if (travel < 2f)
        {
            // The ball has just left the tee; nobody can have fielded it yet.
            return false;
        }

        float ballSpeed = new Vector2(_ballVelocity.X, _ballVelocity.Y).Length();
        float radius = ballSpeed > OnsideFastBallSpeedMetersPerSecond
            ? OnsideFastBallFieldingRadiusMeters
            : FieldingRadiusMeters;
        int best = -1;
        float bestDistance = radius * radius;
        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (actor.Role == LiveRole.KickoffKicker || actor.EngagedWith >= 0 ||
                _elapsedTicks < actor.OnsideFieldImmuneUntilTick)
            {
                continue;
            }

            float distance = Vector2.DistanceSquared(Ground(actor), XY(_ballPosition));
            if (distance < bestDistance ||
                distance == bestDistance && best >= 0 &&
                (_actors[best].KickingTeam && !actor.KickingTeam ||
                 _actors[best].KickingTeam == actor.KickingTeam && actor.PlayerId < _actors[best].PlayerId))
            {
                bestDistance = distance;
                best = index;
            }
        }

        if (best < 0)
        {
            return false;
        }

        LiveActor winner = _actors[best];
        bool kickingTeam = winner.KickingTeam;
        bool legalKickingTouch = !kickingTeam || OnsideKickingTouchIsLegal;
        if (OnsideFirstTouchTick < 0)
        {
            OnsideFirstTouchTick = _elapsedTicks;
            OnsideFirstTouchByKickingTeam = kickingTeam;
            OnsideFirstTouchTravelMeters = travel;
        }

        RecordOnsideTouch();

        if (!kickingTeam && ShouldMuffOnsideField(ballSpeed))
        {
            // The receiving hands player gets there first but cannot secure the low, moving ball.
            // It stays live; the first clean recovery still decides possession once.
            _onsideMuffedByReceiving = true;
            _onsideReceivingTouched = true;
            winner.OnsideFieldImmuneUntilTick = _elapsedTicks + 12;
            _ballPosition = _ballPosition with { Z = BallRadiusMeters };
            _ballVelocity = MuffBounce();
            _ballInFlight = false;
            _looseTicks = 0;
            return true;
        }

        _onsideReceivingTouched |= !kickingTeam;
        if (kickingTeam && !legalKickingTouch)
        {
            // Illegal early touching is not a recovery: the receiving team takes the spot.
            OnsideIllegalTouching = true;
            Finish(KickResultKind.OnsideRecoveredReceiving, _ballPosition.X, carrier: false);
            return true;
        }

        if (_ballPosition.X * _start.KickingAttackSign >= Goal)
        {
            FinishTouchback();
            return true;
        }

        _carrierIndex = best;
        Finish(kickingTeam ? KickResultKind.OnsideRecoveredKicking : KickResultKind.OnsideRecoveredReceiving,
            _ballPosition.X, carrier: true);
        return true;
    }

    private bool ShouldMuffOnsideField(float ballSpeed)
    {
        if (ballSpeed < 4f)
        {
            // A ball at rest or barely moving is a clean recovery, not a muff.
            return false;
        }

        float pressure = NearestKickingDistance(XY(_ballPosition)) < 3f ? 1f : 0f;
        float speedFactor = Math.Clamp((ballSpeed - 6f) / 14f, 0, 1);
        float chance = Math.Clamp(0.12f + 0.18f * speedFactor + 0.18f * pressure, 0.08f, 0.55f);
        return Unit(ref _random) < chance;
    }

    /// <summary>A muffed kick squirts low and usually back toward the oncoming kicking team.</summary>
    private Vector3 MuffBounce()
    {
        float horizontal = new Vector2(_ballVelocity.X, _ballVelocity.Y).Length();
        float speed = MathF.Max(2.5f, horizontal * 0.55f);
        float angle = (Unit(ref _random) - 0.5f) * 1.2f;
        float direction = _ballVelocity.X < 0 ? -1f : 1f;
        if (_onsideCrossedRestrainingLine || Unit(ref _random) < 0.5f)
        {
            direction = -direction;
        }

        return new Vector3(
            direction * speed * MathF.Cos(angle),
            _start.KickingAttackSign * speed * MathF.Sin(angle) * 0.7f,
            0);
    }

    private void RecordOnsideTouch()
    {
        if (_firstGroundTick >= 0)
        {
            return;
        }

        _landingSpot = _ballPosition;
        _hangTimeSeconds = MathF.Max(0, (_elapsedTicks - _launchTick) / (float)TickRateHz);
    }

    /// <summary>
    /// A low bounce: the ball loses most of its forward speed, skips laterally and, once legal, can
    /// kick back toward the kicking team. Every draw comes from the committed kick stream.
    /// </summary>
    private Vector3 OnsideBounce(Vector3 velocity)
    {
        _onsideBounceCount++;
        float horizontal = new Vector2(velocity.X, velocity.Y).Length();
        if (horizontal < 0.4f)
        {
            return Vector3.Zero;
        }

        float retention = 0.38f + 0.34f * Unit(ref _random);
        float speed = horizontal * retention;
        float angle = (Unit(ref _random) - 0.5f) * 1.6f;
        bool backward = _onsideCrossedRestrainingLine && Unit(ref _random) < OnsideBackwardBounceChance;
        float direction = velocity.X < 0 ? -1f : 1f;
        if (backward)
        {
            direction = -direction;
        }

        float vertical = _onsideBounceCount > OnsideMaximumBounces
            ? 0
            : MathF.Min(1.8f, 0.55f * MathF.Abs(velocity.Z) + 0.25f);
        return new Vector3(
            direction * speed * MathF.Cos(angle),
            _start.KickingAttackSign * speed * MathF.Sin(angle) * 0.8f,
            vertical);
    }

    private void OnsideGroundContact(Vector3 contact, Vector3 velocity)
    {
        _ballPosition = contact;
        if (_firstGroundTick < 0)
        {
            _firstGroundTick = _elapsedTicks;
            _landingSpot = contact;
            _hangTimeSeconds = MathF.Max(0, (_elapsedTicks - _launchTick) / (float)TickRateHz);
        }

        _groundedInField |= contact.X * _start.KickingAttackSign < Goal;
        if (contact.X * _start.KickingAttackSign >= Goal)
        {
            FinishTouchback();
            return;
        }

        if (OnsideTravelMeters(contact.X) >= OnsideRestrainingLineMeters - 0.0001f)
        {
            _onsideCrossedRestrainingLine = true;
        }

        Vector3 bounce = OnsideBounce(velocity);
        _ballVelocity = bounce;
        _ballInFlight = bounce.Z > 0.01f;
        _looseTicks = 0;
    }
}

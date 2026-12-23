// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Kicking;

/// <summary>
/// The played game's version of a live kick (<see cref="KickLiveStart.SkilledMovement"/>): an operation with a real
/// approach and an occasional bad snap, a returner who judges the ball and takes it at his hands or does not, bounces,
/// muffs, blocked punts that stay live, and the ball-carrier moves of an ordinary play. Nothing here runs without the option.
/// </summary>
public sealed partial class LiveKickPlay
{
    private const int KickoffApproachTicks = 88;
    private const int PuntSnapFlightTicks = 44;
    private const int PlaceSkilledSnapTicks = 23;

    /// <summary>The snapper has his hands on the ball for this much of it, bringing it back between his legs.</summary>
    private const int SnapWhipTicks = 6;
    private const int BobbleTicks = 14;
    private const float SpottedBallMeters = 0.10f;
    private const float OnsideRunMeters = 2.4f;
    private const float OnsideSideMeters = 0.9f;
    private const int OnsideApproachTicks = 58;

    /// <summary>How long after the strike he is still facing the way he kicked it.</summary>
    private const int FollowThroughTicks = 30;
    private const int PuntOperationTicks = 112;
    private const float PuntStepsMeters = 2.3f;
    private const float KickoffRunMeters = 5.6f;
    private const float KickoffSideMeters = 2.1f;
    private const float PuntStrikeAheadMeters = 0.74f;
    private const float PuntStrikeHeightMeters = 0.62f;

    /// <summary>The ball falls this long between his hands and his foot.</summary>
    private const int PuntDropTicks = 19;
    private const float PuntHandsHeightMeters = 1.12f;
    private const float PunterTackleMeters = 0.8f;

    /// <summary>The long snapper first, then the guards and tackles.</summary>
    private static readonly float[] PuntLineLanes = [0f, -1.15f, 1.15f, -2.3f, 2.3f];

    /// <summary>The gunners get out of the press at the line about when the punter has the ball.</summary>
    private const int GunnerReleaseTick = 46;

    /// <summary>The ball is taken at the belt, on its way down.</summary>
    private const float HandsHeightMeters = 1.2f;

    private const float FieldingReachMeters = 1.15f;
    private const float PickUpReachMeters = 0.85f;

    /// <summary>He stands this far behind where the ball comes down, so it comes to his belt and not his helmet.</summary>
    private const float BehindBallMeters = 0.3f;

    private const float LetGoInsideYards = 7f;

    /// <summary>How much further than his arms a man gets by throwing himself at the legs.</summary>
    private const float DivingReachMeters = 0.75f;

    /// <summary>What is left of his speed with a ball under his arm.</summary>
    private const float BallSpeedShare = 0.94f;
    private const float FairCatchCrowdMeters = 10f;
    private const int SignalTicks = 66;
    private const float BounceHeld = 0.30f;

    private KickFieldingPlan _fielding;
    private Vector3 _fieldingSpot;
    private int _fieldingTick;
    private int _signalTick = -1;
    private bool _chasing;
    private int _muffer = -1;
    private int _muffTick = -1;
    private bool _touched;
    private bool _puntBlocked;
    private int _blockerIndex = -1;
    private bool _humanReturner;
    private bool _userFields;
    private SnapKind _snap;
    private CarrierMoveState _move = new(-1, ContactActionKind.None, CarrierMoveOutcome.None, 0, 0, 0, default, 0);
    private float _stamina = 1f;
    private float _runnerBalance = 1f;

    private bool Skilled => _start.SkilledMovement;

    /// <summary>The stick is off centre: without it, the man under a kick goes where the ball does by himself.</summary>
    private bool Steers => _pendingMove.Longitudinal != 0 || _pendingMove.Lateral != 0;

    /// <summary>When the foot meets the ball in a played game, counted from live setup.</summary>
    public static int ScheduledStrikeTick(KickKind kind, bool skilled) => !skilled ? ScheduledStrikeTick(kind) : kind switch
    {
        KickKind.Punt => PuntOperationTicks,
        KickKind.FieldGoal or KickKind.ExtraPoint => PlaceLaunchTick,
        _ => KickoffApproachTicks
    };

    // --- The operation ------------------------------------------------------------------------------------------------

    /// <summary>Decides the snap before anything else is drawn, and how much later the kick is for it.</summary>
    private int PlanOperation()
    {
        if (_start.Kind is KickKind.Kickoff or KickKind.OnsideKick)
        {
            return 0;
        }

        float roll = Unit(ref _random);
        _snap = _start.Snap ?? roll switch
        {
            < 0.012f => SnapKind.High,
            < 0.026f => SnapKind.Low,
            < 0.033f => SnapKind.WideLeft,
            < 0.040f => SnapKind.WideRight,
            < 0.045f => SnapKind.Bobble,
            _ => SnapKind.Clean
        };
        return _snap switch { SnapKind.Clean => 0, SnapKind.Bobble => 16, _ => 9 };
    }

    /// <summary>A hurried kick off a bad snap is not struck as well.</summary>
    private KickerAttributes Hurried(KickerAttributes kicker) => _snap == SnapKind.Clean ? kicker : kicker with
    {
        Technique = kicker.Technique * 0.86f,
        Accuracy = kicker.Accuracy * 0.88f,
        Consistency = kicker.Consistency * 0.9f
    };

    /// <summary>Share of the way back a snap has gone: gathering speed in the snapper's hands, then steady.</summary>
    private static float SnapFraction(int tick, int arrival)
    {
        float length = arrival - SnapWhipTicks * 0.5f;
        return Math.Clamp((tick < SnapWhipTicks ? tick * tick / (2f * SnapWhipTicks) : tick - SnapWhipTicks * 0.5f) / length, 0f, 1f);
    }

    /// <summary>Where the snap gets to the man it is for: height, and metres to his left.</summary>
    private (float Height, float Left) SnapSpot(float clean) => _snap switch
    {
        SnapKind.High => (clean + 0.85f, 0f),
        SnapKind.Low => (MathF.Max(0.12f, clean - 0.8f), 0f),
        SnapKind.WideLeft => (clean, 0.55f),
        SnapKind.WideRight => (clean, -0.55f),
        _ => (clean, 0f)
    };

    /// <summary>+1 for a man who kicks with his right foot and so comes from the left of the ball.</summary>
    private static float FromLeft(RosterPlayerDefinition kicker) => kicker.LeftFooted ? -1f : 1f;

    private void AdvancePuntOperation()
    {
        LiveActor punter = _actors[_punterIndex];
        int arrival = PuntSnapFlightTicks, caught = arrival + (_launchTick - PuntOperationTicks) + 4;
        int sign = _start.KickingAttackSign;
        (float height, float left) = SnapSpot(1.15f);
        var hands = new Vector3(punter.Anchor.X + sign * 0.42f, sign * left, height);
        if (_elapsedTicks <= arrival)
        {
            // A spiral on a flat arc.
            float t = SnapFraction(_elapsedTicks, arrival);
            Vector3 next = Vector3.Lerp(new Vector3(_start.LineOfScrimmageX, 0, SpottedBallMeters), hands, t) + new Vector3(0, 0, 1.4f * t * (1 - t));
            _ballVelocity = (next - _ballPosition) / TickSeconds;
            _ballPosition = next;
        }
        else if (_elapsedTicks <= PuntDropTick)
        {
            // Carried at the belt, then held out over where his foot will be.
            float reach = Math.Clamp((_elapsedTicks - PuntDropTick + 22) / 20f, 0f, 1f);
            Vector3 next = punter.Position + new Vector3(sign * (0.42f + 0.17f * reach), 0, PuntHandsHeightMeters);
            next = Vector3.Lerp(_ballPosition, next, 0.35f);
            _ballVelocity = (next - _ballPosition) / TickSeconds;
            _ballPosition = next;
        }
        else
        {
            // Let go: it falls by itself, and is on his foot when it gets there.
            float remains = MathF.Max(1, _launchTick - _elapsedTicks + 1) * TickSeconds;
            var foot = new Vector3(_start.KickSpotX, 0, PuntStrikeHeightMeters);
            if (_elapsedTicks == PuntDropTick + 1)
            {
                _ballVelocity = (foot - _ballPosition) / remains + new Vector3(0, 0, 0.5f * GravityMetersPerSecondSquared * remains);
            }

            _ballPosition += _ballVelocity * TickSeconds - new Vector3(0, 0, 0.5f * GravityMetersPerSecondSquared * TickSeconds * TickSeconds);
            _ballVelocity -= new Vector3(0, 0, GravityMetersPerSecondSquared * TickSeconds);
        }

        Vector2 target = new(_start.KickSpotX - sign * PuntStrikeAheadMeters, 0);
        if (_elapsedTicks < caught)
        {
            // He goes to a bad one before he can go anywhere else.
            Steer(punter, punter.Anchor + new Vector2(0, sign * left * 0.7f), punter.MaxSpeed, braking: true);
        }
        else
        {
            // Two and a half steps, so that he is there as the ball is.
            float remaining = MathF.Max(1, _launchTick - _elapsedTicks + 1) * TickSeconds;
            Approach(punter, target, remaining, 6f);
        }

        punter.Heading = HeadingForDirection(sign);
    }

    private int PuntDropTick => _launchTick - PuntDropTicks;

    private KickOperationSnapshot? OperationProjection()
    {
        int kicker = _punterIndex >= 0 ? _punterIndex : _placeKickerIndex >= 0 ? _placeKickerIndex : FindRole(LiveRole.KickoffKicker);
        if (!Skilled || kicker < 0)
        {
            return null;
        }

        bool punt = _start.Kind == KickKind.Punt;
        PlayerId? Id(int index) => index >= 0 ? new PlayerId(_actors[index].PlayerId) : null;
        return new KickOperationSnapshot(_start.Intent, Id(kicker)!.Value, _launchTick,
            punt ? PuntSnapFlightTicks : IsPlaceKick ? PlaceSkilledSnapTicks : 0, punt ? PuntDropTick : 0,
            Id(punt ? FindRole(LiveRole.PuntProtection) : FindRole(LiveRole.PlaceSnapper)), Id(_holderIndex), _snap,
            KickerSide(_actors[kicker]) < 0, Id(_blockerIndex));
    }

    private KickJumpSnapshot[]? JumpProjection()
    {
        if (!Skilled || !IsPlaceKick || !_actors.Any(IsJumping))
        {
            return null;
        }

        return [.. _actors.Where(IsJumping).Select(actor => new KickJumpSnapshot(new PlayerId(actor.PlayerId),
            new SimulationTick(_start.StartTick + actor.JumpStartTick)))];
    }

    /// <summary>He gets to him while the ball is still in his hands.</summary>
    private bool TacklePunter(LiveActor rusher)
    {
        LiveActor punter = _actors[_punterIndex];
        _carrierIndex = _punterIndex;
        _lastTackler = _blockerIndex = Array.IndexOf(_actors, rusher);
        _lastTackleOutcome = TackleOutcome.Completed;
        _lastTackleClosingSpeed = XY(rusher.Velocity - punter.Velocity).Length();
        _landingSpot = _ballPosition;
        _hangTimeSeconds = _elapsedTicks / (float)TickRateHz;
        Finish(KickResultKind.Blocked, punter.Position.X, carrier: true);
        return true;
    }

    /// <summary>One tick along a run-up that is on the mark at the strike: he gathers speed until he has what he needs.</summary>
    private static void Approach(LiveActor actor, Vector2 mark, float seconds, float acceleration)
    {
        Vector2 offset = mark - Ground(actor);
        float distance = offset.Length();
        if (distance < 0.005f)
        {
            actor.Velocity = Vector3.Zero;
            return;
        }

        float speed = MathF.Min(distance / MathF.Max(TickSeconds, seconds), XY(actor.Velocity).Length() + acceleration * TickSeconds);
        Vector2 velocity = offset / distance * speed;
        actor.Velocity = new Vector3(velocity, 0);
        actor.Position += actor.Velocity * TickSeconds;
        actor.Heading = NormalizeHeading(Math.Atan2(velocity.Y, velocity.X));
    }

    private void MoveKickoffApproach(LiveActor kicker)
    {
        int sign = _start.KickingAttackSign;
        float left = KickerSide(kicker);
        bool onside = _start.Kind == KickKind.OnsideKick;
        var plant = new Vector2(_start.KickSpotX - sign * 0.50f, sign * left * 0.36f);
        int hold = onside ? _launchTick - OnsideApproachTicks : 10;
        if (_elapsedTicks > hold)
        {
            Approach(kicker, plant, (_launchTick - _elapsedTicks + 1) * TickSeconds, 7f);
        }

        // Hips and shoulders are on where it is going, whatever line he comes up to it on.
        kicker.Heading = HeadingForDirection(sign);
    }

    /// <summary>A kicker's leg is still going through it: his body has not turned to go anywhere else yet.</summary>
    private bool FollowsThrough(LiveActor actor) => Skilled && _phase != KickLivePhase.Setup && _elapsedTicks < _launchTick + FollowThroughTicks &&
        !_puntBlocked && !_placeBlocked && (actor.Role is LiveRole.KickoffKicker or LiveRole.PuntPunter or LiveRole.PlaceKicker);

    private float KickerSide(LiveActor kicker) => FromLeft(_start.KickingTeamDefinition.Roster[
        FindRosterPlayer(_start.KickingTeamDefinition, kicker.OriginalPlayerId)]);

    /// <summary>The rush goes round the kicker, the punter and the holder, not through them.</summary>
    private void KeepOffSpecialists()
    {
        foreach (int index in (ReadOnlySpan<int>)[_punterIndex, _placeKickerIndex, _holderIndex])
        {
            if (index < 0 || index == _carrierIndex)
            {
                continue;
            }

            LiveActor specialist = _actors[index];
            foreach (LiveActor other in _actors)
            {
                float space = specialist.CollisionRadius + other.CollisionRadius;
                Vector2 away = Ground(other) - Ground(specialist);
                float distance = away.Length();
                if (other.KickingTeam || distance >= space)
                {
                    continue;
                }

                Vector2 clear = distance > 0.001f ? away / distance : Vector2.UnitY;
                other.Position += new Vector3(clear * MathF.Min(space - distance, 0.15f), 0);
            }
        }
    }

    /// <summary>
    /// A rusher who is there when he kicks it gets a hand on it, and the ball is anybody's. One who is there sooner takes
    /// the ball off the punter's hands.
    /// </summary>
    private bool BlockPunt(LiveActor rusher)
    {
        LiveActor punter = _actors[_punterIndex];
        int sign = _start.KickingAttackSign;
        _puntBlocked = _touched = true;
        _blockerIndex = Array.IndexOf(_actors, rusher);
        _ballPosition = punter.Position + new Vector3(sign * 0.8f, 0, 1.25f);
        float away = Unit(ref _random) - 0.5f;
        _ballVelocity = new Vector3(-sign * (3f + 3f * Unit(ref _random)), away * 6f, 1.5f + 2f * Unit(ref _random));
        _landingSpot = _ballPosition;
        _hangTimeSeconds = _elapsedTicks / (float)TickRateHz;
        _phase = KickLivePhase.Flight;
        _ballInFlight = false;
        _looseTicks = 0;
        _firstGroundTick = _elapsedTicks;
        rusher.StumbleUntilTick = _elapsedTicks + 14;
        return true;
    }

    // --- Under the ball -----------------------------------------------------------------------------------------------

    /// <summary>Where and when the ball comes down to his hands, stepped exactly as it is going to fly.</summary>
    private void JudgeKick()
    {
        Vector3 position = _ballPosition, velocity = _ballVelocity;
        int substeps = 0;
        while (substeps < MaximumPredictionSubsteps && !(velocity.Z < 0 && position.Z <= HandsHeightMeters))
        {
            velocity += BallAcceleration(velocity) * FlightSubstepSeconds;
            position += velocity * FlightSubstepSeconds;
            substeps++;
        }

        _fieldingSpot = position;
        _fieldingTick = _elapsedTicks + (substeps + FlightSubsteps - 1) / FlightSubsteps;
        float beyond = position.X * _start.KickingAttackSign;
        bool deep = beyond >= Goal - 0.05f;
        bool pinned = _start.Kind == KickKind.Punt &&
            ScrimmageSpots.OwnYards(position.X, -_start.KickingAttackSign) < LetGoInsideYards;
        _fielding = _start.ReturnCall != ReturnVariant.FairCatch && (deep || pinned) || MathF.Abs(position.Y) >= Sideline - 0.3f
            ? KickFieldingPlan.LetGo : KickFieldingPlan.Field;
    }

    private int TicksToBall => Math.Max(0, _fieldingTick - _elapsedTicks);

    /// <summary>What he decides with the ball in the air: whether there is room to run, and once it is down whether to touch it.</summary>
    private void DecideFielding()
    {
        if (_returnerIndex < 0 || _phase != KickLivePhase.Flight)
        {
            return;
        }

        LiveActor returner = _actors[_returnerIndex];
        if (_hasCommand && _controlledIndex == _returnerIndex)
        {
            _humanReturner = true;
            _userFields = Steers || _signalTick >= 0;
        }

        if (_ballInFlight)
        {
            if (_start.Kind == KickKind.Punt && _signalTick < 0 && (_fielding == KickFieldingPlan.Field || _humanReturner) && WantsFairCatch(returner))
            {
                _signalTick = _elapsedTicks;
                _fielding = KickFieldingPlan.FairCatch;
            }

            return;
        }

        if (_fielding != KickFieldingPlan.PickUp && _start.Kind != KickKind.OnsideKick)
        {
            // Somebody has touched it, or he can have it and be gone before they are there.
            float own = Vector2.Distance(Ground(returner), XY(_ballPosition)) / returner.SprintSpeed;
            float theirs = NearestKickingDistance(XY(_ballPosition)) / 8f;
            bool must = _touched || _start.Kind == KickKind.Kickoff;
            if (must || _fielding != KickFieldingPlan.LetGo && theirs > own + 0.55f)
            {
                _fielding = KickFieldingPlan.PickUp;
            }
            else if (_fielding != KickFieldingPlan.LetGo)
            {
                _fielding = KickFieldingPlan.LetGo;
            }
        }
    }

    private bool WantsFairCatch(LiveActor returner)
    {
        int left = TicksToBall;
        if (left > SignalTicks || left < 8)
        {
            return false;
        }

        if (_start.ReturnCall == ReturnVariant.FairCatch || _start.Intent.FairCatchSignaled)
        {
            return true;
        }

        if (_humanReturner)
        {
            return _hasCommand && _controlledIndex == _returnerIndex && _pendingContact.Kind == ContactActionKind.ProtectBall;
        }

        if (_start.ReturnCall is not null)
        {
            return false;
        }

        // How close the first man will be when it gets here.
        float nearest = float.PositiveInfinity;
        Vector2 spot = XY(_fieldingSpot);
        foreach (LiveActor cover in _actors)
        {
            if (cover.KickingTeam && cover.EngagedWith < 0)
            {
                float run = cover.SprintSpeed * left * TickSeconds;
                nearest = MathF.Min(nearest, Vector2.Distance(Ground(cover), spot) - run);
            }
        }

        return nearest < FairCatchCrowdMeters - 2f * returner.Balance;
    }

    private void MoveReturnerUnderKick(LiveActor actor)
    {
        int sign = _start.KickingAttackSign;
        Vector2 at = Ground(actor);
        if (!_ballInFlight)
        {
            if (_fielding == KickFieldingPlan.PickUp)
            {
                Vector2 ball = XY(_ballPosition + _ballVelocity * 0.16f);
                float gap = Vector2.Distance(ball, at);
                // Gathers himself for it instead of running over it.
                SteerDirection(actor, gap > 0.05f ? Vector2.Normalize(ball - at) : default,
                    gap > 3f ? actor.SprintSpeed : MathF.Max(2.4f, 1.6f + gap * 1.5f), braking: gap < 2.5f);
                return;
            }

            StandClear(actor, XY(_ballPosition));
            return;
        }

        if (_fielding == KickFieldingPlan.LetGo)
        {
            StandClear(actor, XY(_predictedLanding2()));
            return;
        }

        var under = new Vector2(
            Math.Clamp(_fieldingSpot.X + sign * (_chasing ? -BehindBallMeters : BehindBallMeters), -Goal - 6f, Goal + 6f),
            Math.Clamp(_fieldingSpot.Y, -Sideline + 0.6f, Sideline - 0.6f));
        float seconds = TicksToBall * TickSeconds;
        if (_start.Kind == KickKind.Kickoff && _signalTick < 0)
        {
            // There is nobody near him yet: he waits behind it and takes it going forward.
            const float run = 2.1f, start = 0.84f;
            if (seconds > start)
            {
                Settle(actor, under + new Vector2(sign * run, 0), seconds - start);
                return;
            }

            Vector2 to = under - at;
            float gap = to.Length();
            Vector2 through = under - new Vector2(sign * 1.5f, 0) - at;
            SteerDirection(actor, Vector2.Normalize(through.LengthSquared() > 0.01f ? through : new Vector2(-sign, 0)),
                Math.Clamp(gap / MathF.Max(0.05f, seconds), 1.5f, actor.SprintSpeed));
            return;
        }

        Settle(actor, under, seconds);

        Vector3 _predictedLanding2() => new(_predictedLanding, 0);
    }

    /// <summary>Gets there in time and not much before, then only small steps to stay under it.</summary>
    private void Settle(LiveActor actor, Vector2 spot, float seconds)
    {
        Vector2 offset = spot - Ground(actor);
        float distance = offset.Length();
        if (distance < 0.12f)
        {
            SteerDirection(actor, Vector2.Zero, 0, braking: true);
            return;
        }

        float speed = distance < 0.9f ? Math.Clamp(distance * 2.4f, 0.4f, 2f)
            : Math.Clamp(distance / MathF.Max(0.2f, seconds - 0.7f), 2.2f, actor.SprintSpeed);
        // Never faster than he can stop from.
        speed = MathF.Min(speed, MathF.Sqrt(2f * 6f * distance) + 0.3f);
        if (distance > speed * MathF.Max(0.05f, seconds))
        {
            speed = actor.SprintSpeed;
        }

        SteerDirection(actor, offset / distance, speed, braking: distance < 1.5f);
    }

    /// <summary>Down the lane to where it is coming down, closing in as he gets there, and room for the man who is catching it.</summary>
    private Vector2 CoverUnderKick(LiveActor actor)
    {
        // The gunners go to the man; the rest come down in two waves behind them, each in his own lane.
        bool gunner = actor.Role == LiveRole.PuntGunner;
        float halo = gunner ? 3f : 9f + actor.SelectionOrder % 3 * 4f;
        Vector2 spot = _ballInFlight ? XY(_fieldingSpot) : XY(_ballPosition), at = Ground(actor);
        float distance = Vector2.Distance(spot, at);
        if (!_ballInFlight && distance < 14f)
        {
            return spot;
        }

        float closes = Math.Clamp(1f - (distance - 6f) / 24f, 0.12f, gunner ? 1f : 0.55f);
        return new Vector2(spot.X - _start.KickingAttackSign * halo, actor.Lane + (spot.Y - actor.Lane) * closes);
    }

    private void StandClear(LiveActor actor, Vector2 ball)
    {
        Vector2 offset = Ground(actor) - ball;
        float distance = offset.Length();
        if (distance > 4.5f)
        {
            // Close enough to know where it goes.
            Settle(actor, ball + offset / distance * 4.2f, 1.5f);
            return;
        }

        Vector2 away = distance > 0.05f ? offset / distance : new Vector2(0, 1);
        SteerDirection(actor, distance < 3.4f ? away : Vector2.Zero, distance < 3.4f ? actor.MaxSpeed * 0.7f : 0f, braking: distance >= 3.4f);
    }

    /// <summary>Whether this ball, this tick, is where a man standing or running can take it.</summary>
    private static bool AtHands(Vector3 ball, Vector3 velocity) =>
        ball.Z >= 0.3f && (ball.Z <= HandsHeightMeters || ball.Z <= 2.1f && XY(velocity).Length() > 1.4f * MathF.Abs(velocity.Z));

    /// <summary>In his hands and out of them again. Mostly it is his feet that were wrong, or somebody was on top of him.</summary>
    private bool Muffs(LiveActor actor, bool fromGround)
    {
        if (_start.Muff is { } decided)
        {
            return decided && _muffer < 0;
        }

        float reach = Vector2.Distance(Ground(actor), XY(_ballPosition));
        float crowd = NearestKickingDistance(Ground(actor));
        float chance = (fromGround ? 0.035f : 0.006f) + 0.05f * (1f - actor.Hands) + 0.045f * reach * reach +
            (crowd < 1.8f ? 0.05f : 0f) + 0.0025f * XY(actor.Velocity).Length() + (fromGround ? 0.006f * XY(_ballVelocity).Length() : 0f);
        return Unit(ref _random) < chance * (_signalTick >= 0 ? 0.6f : 1f);
    }

    private void Muff(int index, bool fromGround)
    {
        LiveActor actor = _actors[index];
        _ballInFlight = false;
        (_muffer, _muffTick, _touched) = (index, _elapsedTicks, true);
        if (_firstGroundTick < 0)
        {
            _firstGroundTick = _elapsedTicks;
            _landingSpot = _ballPosition;
            _hangTimeSeconds = MathF.Max(0, (_elapsedTicks - _launchTick) / (float)TickRateHz);
        }

        _groundedInField = true;
        _looseTicks = 0;
        float side = Unit(ref _random) - 0.5f;
        Vector2 clear = XY(actor.Velocity) * 0.55f + new Vector2(-_start.KickingAttackSign * (0.8f + 3.2f * Unit(ref _random)), side * 8f);
        _ballVelocity = new Vector3(clear, fromGround ? 1.2f : 2.4f);
        _ballPosition = _ballPosition with { Z = MathF.Max(_ballPosition.Z, 0.35f) };
        // He has to find it before he can go after it.
        actor.FieldImmuneUntilTick = _elapsedTicks + 34;
        actor.StumbleUntilTick = _elapsedTicks + 12;
        ReleaseKickoffUnits();
    }

    // --- On the ground ------------------------------------------------------------------------------------------------

    private void Bounce(Vector3 contact, Vector3 velocity)
    {
        // The point it lands on decides where it goes: mostly on, sometimes anywhere.
        float turn = (Unit(ref _random) - 0.5f) * 1.3f, held = 0.36f + 0.26f * Unit(ref _random);
        Vector2 flat = XY(velocity) * held;
        (float s, float c) = MathF.SinCos(turn);
        _ballVelocity = new Vector3(flat.X * c - flat.Y * s, flat.X * s + flat.Y * c, Math.Clamp(-velocity.Z * BounceHeld, 0f, 5.2f));
        _ballPosition = contact;
    }

    /// <summary>One tick of a ball nobody has: it falls, bounces lower each time and in the end rolls.</summary>
    private Vector3 StepLooseBall()
    {
        bool airborne = _ballPosition.Z > BallRadiusMeters + 0.001f || _ballVelocity.Z > 0.3f;
        Vector2 flat = XY(_ballVelocity);
        float speed = flat.Length();
        float next = airborne ? speed : MathF.Max(0, speed - 5.2f * TickSeconds);
        if (!airborne && next <= 0.02f)
        {
            _ballVelocity = Vector3.Zero;
            return _ballPosition with { Z = BallRadiusMeters };
        }

        flat = speed > 0 ? flat * (next / speed) : flat;
        float rise = airborne ? _ballVelocity.Z - GravityMetersPerSecondSquared * TickSeconds : 0f;
        Vector3 position = _ballPosition + new Vector3(flat, rise) * TickSeconds;
        _ballVelocity = new Vector3(flat, rise);
        if (airborne && position.Z <= BallRadiusMeters)
        {
            position.Z = BallRadiusMeters;
            Bounce(position, _ballVelocity);
            if (_ballVelocity.Z < 0.7f)
            {
                _ballVelocity.Z = 0f;
            }
        }

        return position;
    }

    private bool FieldLooseBall()
    {
        if (_ballPosition.Z > 1.25f)
        {
            return false;
        }

        bool kickoff = _start.Kind == KickKind.Kickoff;
        int best = -1;
        float bestDistance = float.PositiveInfinity;
        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (actor.EngagedWith >= 0 || _elapsedTicks < actor.FieldImmuneUntilTick)
            {
                continue;
            }

            if (!actor.KickingTeam && !_touched && !kickoff && (index != _returnerIndex || _fielding != KickFieldingPlan.PickUp && !_userFields))
            {
                // Nobody else goes near it: touching it is how a punt is lost.
                continue;
            }

            float distance = Vector2.Distance(Ground(actor), XY(_ballPosition));
            float reach = actor.KickingTeam && !_touched ? PickUpReachMeters + 0.25f : PickUpReachMeters;
            if (distance <= reach && (distance < bestDistance || distance == bestDistance && best >= 0 && _actors[best].KickingTeam && !actor.KickingTeam))
            {
                (best, bestDistance) = (index, distance);
            }
        }

        if (best < 0)
        {
            return false;
        }

        if (_actors[best].KickingTeam)
        {
            bool blocked = _puntBlocked;
            _carrierIndex = best;
            Finish(blocked ? KickResultKind.Blocked : KickResultKind.Downed, _ballPosition.X, carrier: true);
            return true;
        }

        if (Muffs(_actors[best], fromGround: true))
        {
            Muff(best, fromGround: true);
            return true;
        }

        BeginKickReturn(best);
        return true;
    }

    // --- With the ball ------------------------------------------------------------------------------------------------

    /// <summary>The moves of any other ball carrier. Called after he has been moved as he would without one.</summary>
    private void AdvanceCarrierMove()
    {
        if (_carrierIndex < 0)
        {
            return;
        }

        LiveActor runner = _actors[_carrierIndex];
        PlayerSnapshot before = _snapshot.Players.Players[_carrierIndex];
        float speed = XY(runner.Velocity).Length();
        _stamina = Math.Clamp(_stamina + (speed > runner.MaxSpeed + 0.1f ? -CarrierMoves.SprintDrainPerSecond : CarrierMoves.RecoveryPerSecond) *
            TickSeconds, 0, 1);
        _runnerBalance = MathF.Min(1f, _runnerBalance + 0.45f * TickSeconds);
        if (_move.IsActive && _elapsedTicks >= _move.EndTick && _move.Kind != ContactActionKind.Dive)
        {
            _move = _move with { Outcome = CarrierMoveOutcome.Expired };
        }

        if (_move.IsActive && _move.Kind is ContactActionKind.Dive or ContactActionKind.Hurdle)
        {
            Take(runner, _move.Kind == ContactActionKind.Dive ? CarrierMoves.Glide(before, _move.Direction, TickSeconds)
                : CarrierMoves.Glide(before, _move.Direction, TickSeconds, CarrierMoves.HurdleDecelerationPerSecond));
            if (_move.Kind == ContactActionKind.Dive && _elapsedTicks >= _move.EndTick)
            {
                _move = _move with { Outcome = CarrierMoveOutcome.GaveUp };
                Finish(KickResultKind.Returned, runner.Position.X, carrier: true);
            }

            return;
        }

        bool human = _hasCommand && _controlledIndex == _carrierIndex || _humanReturner && _carrierIndex == _returnerIndex;
        float toGoal = Goal + runner.Position.X * _start.KickingAttackSign;
        ContactIntent wanted = human ? _pendingContact
            : CarrierMovePolicy.Decide(_snapshot.Players, _carrierIndex, toGoal, runner.Physical, runner.Contact, runner.Mind, _start.Seed) ?? default;
        CarrierMoveAvailability flag = CarrierMoves.Flag(wanted.Kind);
        if (!ContactIntent.IsCarrierMove(wanted.Kind) || wanted.Kind == ContactActionKind.Slide || (Available(speed) & flag) == 0)
        {
            return;
        }

        CarrierMoveTuning tuning = CarrierMoves.Tuning(wanted.Kind);
        Vector2 direction = CarrierMoves.TravelDirection(before);
        float side = wanted.Kind is ContactActionKind.Juke or ContactActionKind.Spin
            ? CarrierMoves.ResolveSide(wanted.Aggressiveness, direction, before, _snapshot.Players.Players) : 0f;
        _stamina = MathF.Max(0, _stamina - tuning.StaminaCost);
        Take(runner, CarrierMoves.Begin(wanted.Kind, before, Pose(_carrierIndex), direction, side, runner.SprintSpeed, wrapped: false, TickSeconds));
        _move = new CarrierMoveState(_carrierIndex, wanted.Kind, CarrierMoveOutcome.Active, _elapsedTicks,
            _elapsedTicks + CarrierMoves.Ticks(tuning.WindowSeconds, TickRateHz), side, direction,
            _elapsedTicks + CarrierMoves.Ticks(tuning.CooldownSeconds, TickRateHz));
    }

    private CarrierMoveAvailability Available(float speed) => CarrierMoves.Available(_carrierIndex, slideEligible: false,
        _elapsedTicks < _actors[_carrierIndex].StumbleUntilTick ? ContactStatus.Stumbled : ContactStatus.Open,
        _runnerBalance, _stamina, _move, _elapsedTicks + 1, skilled: true, speed);

    private static void Take(LiveActor actor, in PlayerSnapshot pose)
    {
        actor.Position = pose.PositionMeters with
        {
            X = Math.Clamp(pose.PositionMeters.X, -EndLine + 0.03f, EndLine - 0.03f),
            Y = Math.Clamp(pose.PositionMeters.Y, -Sideline + 0.03f, Sideline - 0.03f)
        };
        actor.Velocity = pose.VelocityMetersPerSecond;
        actor.Heading = pose.HeadingRadians;
    }

    private PlayerSnapshot Pose(int index)
    {
        LiveActor actor = _actors[index];
        return new PlayerSnapshot(new EntityId(actor.EntityId), new PlayerId(actor.PlayerId), new TeamId(actor.TeamId),
            actor.Position, actor.Velocity, actor.Heading);
    }

    /// <summary>A move that is on when the tackler gets there, against him. True when it beats him.</summary>
    private bool BeatsTackle(int defenderIndex, float closing)
    {
        if (!_move.IsActive || _move.Kind == ContactActionKind.Dive)
        {
            return false;
        }

        LiveActor runner = _actors[_carrierIndex], defender = _actors[defenderIndex];
        Vector2 bearing = Vector2.Normalize(Ground(defender) - Ground(runner));
        float approach = MathF.Acos(Math.Clamp(Vector2.Dot(CarrierMoves.TravelDirection(Pose(_carrierIndex)), bearing), -1f, 1f));
        float chance = CarrierMoves.CounterChance(_move.Kind,
            ContactBody.Create(_carrierIndex, Pose(_carrierIndex), runner.Physical, runner.Contact, ContactStatus.Open, _runnerBalance),
            ContactBody.Create(defenderIndex, Pose(defenderIndex), defender.Physical, defender.Contact, ContactStatus.Open, 1f),
            approach, (int)(_elapsedTicks - _move.StartTick), (int)(_move.EndTick - _move.StartTick));
        bool power = _move.Kind is ContactActionKind.StiffArm or ContactActionKind.Truck;
        (_lastTackler, _lastTackleClosingSpeed) = (defenderIndex, MathF.Max(0, closing));
        if (Unit(ref _random) < chance)
        {
            _lastTackleOutcome = power ? TackleOutcome.BrokenByCarrier : TackleOutcome.Missed;
            _move = _move with
            {
                Outcome = power ? CarrierMoveOutcome.Broke : CarrierMoveOutcome.Evaded,
                EndTick = _elapsedTicks + CarrierMoves.Ticks(0.12f, TickRateHz)
            };
            defender.MissedTackleUntilTick = _elapsedTicks + 34;
            defender.StumbleUntilTick = _elapsedTicks + 22;
            if (power)
            {
                runner.Velocity *= _move.Kind == ContactActionKind.Truck ? 0.85f : 0.93f;
            }

            return true;
        }

        _move = _move with { Outcome = CarrierMoveOutcome.Failed };
        _runnerBalance = MathF.Max(0, _runnerBalance - CarrierMoves.Tuning(_move.Kind).FailBalancePenalty);
        return false;
    }

    /// <summary>As near as he is going to get: the two of them pass, and it will not be within an arm's length.</summary>
    private static bool LastChance(LiveActor defender, LiveActor carrier)
    {
        Vector2 offset = Ground(carrier) - Ground(defender), relative = XY(carrier.Velocity - defender.Velocity);
        float speed = relative.LengthSquared();
        if (speed < 4f || XY(defender.Velocity).LengthSquared() < 9f)
        {
            return false;
        }

        // Seconds to the closest point: he goes when it is upon him.
        float nearest = -Vector2.Dot(offset, relative) / speed;
        return nearest is > -0.02f and < 0.10f;
    }

    private CarrierMoveSnapshot? MoveProjection()
    {
        if (!Skilled || _carrierIndex < 0 || _phase != KickLivePhase.Return)
        {
            return null;
        }

        LiveActor runner = _actors[_carrierIndex];
        bool own = _move.Slot == _carrierIndex && _move.Kind != ContactActionKind.None;
        return new CarrierMoveSnapshot(new PlayerId(runner.PlayerId), own ? _move.Kind : ContactActionKind.None,
            own ? _move.Outcome : CarrierMoveOutcome.None, own ? new SimulationTick(_start.StartTick + _move.StartTick) : default,
            _stamina, Available(XY(runner.Velocity).Length()), own ? _move.Side : 0);
    }

    private KickFieldingSnapshot? FieldingProjection()
    {
        if (!Skilled || _returnerIndex < 0 || IsPlaceKick || _phase is not (KickLivePhase.Flight or KickLivePhase.Return or KickLivePhase.Dead))
        {
            return null;
        }

        SimulationTick At(int tick) => new(_start.StartTick + tick);
        return new KickFieldingSnapshot(new PlayerId(_actors[_returnerIndex].PlayerId), _fielding,
            _ballInFlight ? _fieldingSpot : _ballPosition, _ballInFlight ? TicksToBall : 0,
            _signalTick >= 0 ? At(_signalTick) : null, _muffer >= 0 ? new PlayerId(_actors[_muffer].PlayerId) : null,
            _muffer >= 0 ? At(_muffTick) : null);
    }
}

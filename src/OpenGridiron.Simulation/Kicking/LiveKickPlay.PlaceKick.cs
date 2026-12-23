// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Simulation.Kicking;

/// <summary>
/// Live field goal and extra point: snap, hold and kick against the selected block assignments. The
/// flight uses the aggregate resolver's launch, ball physics and goalpost geometry so make rates stay
/// unchanged; only the block and any return are now decided by the 22 committed players.
/// </summary>
public sealed partial class LiveKickPlay
{
    /// <summary>Snap arrives in the holder's hands (about 0.33 s), as in a professional operation.</summary>
    private const int PlaceSnapTicks = 20;

    /// <summary>The holder has the ball down on the spot.</summary>
    private const int PlaceSetTicks = 30;

    /// <summary>Snap-to-kick operation time of 1.3 s.</summary>
    private const int PlaceLaunchTick = 78;

    private const int PlaceApproachStartTick = 44;
    private const float PlaceHolderHandsHeight = 0.55f;

    /// <summary>Raised-hand reach of a standing rusher, measured to the ball center.</summary>
    private const float StandingReachMeters = 2.30f;

    /// <summary>Additional reach at the top of a well-timed block jump.</summary>
    private const float JumpReachMeters = 0.80f;

    /// <summary>A block jump lasts about 0.57 s and peaks halfway through.</summary>
    private const int JumpTicks = 34;

    private const float EngagedReachPenaltyMeters = 0.30f;
    private const float BlockLateralMeters = 0.62f;
    private const int PlaceRestingDeadTicks = 45;

    /// <summary>Field-goal protection sets a short, firm base: engaged players barely move.</summary>
    private const float PlaceEngagedSpeedScale = 0.22f;

    /// <summary>A place-kick block holds through the whole operation unless the rusher wins.</summary>
    private const int PlaceEngagementTicks = 150;

    // Fallback rush alignment (depth off the ball, lateral) matching content/base/plays/field-goal-block.
    private static readonly (Vector2 Alignment, bool Rush)[] DefaultBlockAlignment =
    [
        (new Vector2(0.9f, -4.4f), true), (new Vector2(0.75f, -1.65f), true), (new Vector2(0.75f, 1.65f), true),
        (new Vector2(0.9f, 4.4f), true), (new Vector2(0.8f, 0), true), (new Vector2(1.25f, -6.25f), true),
        (new Vector2(1.25f, 6.25f), true), (new Vector2(2.7f, -2.5f), true), (new Vector2(2.7f, 2.5f), true),
        (new Vector2(4f, -7f), false), (new Vector2(12f, 0), false)
    ];

    private BallSnapshot _placeBall;
    private float _placeHoldX;
    private float _placeBallHeight;
    private float _placeFlightSeconds;
    private KickResultKind _placeResult;
    private Vector3? _placeCrossing;
    private bool _placeBlocked;
    private int _placeLooseTicks;
    private int _holderIndex = -1;
    private int _placeKickerIndex = -1;
    private Vector2 _placeKickerStart;
    private Vector2 _placeKickerPlant;

    private bool IsPlaceKick => _start.Kind is KickKind.FieldGoal or KickKind.ExtraPoint;

    /// <summary>True after a rusher got a hand on the kick.</summary>
    internal bool PlaceKickBlocked => _placeBlocked;

    /// <summary>
    /// For a human kicking unit facing an AI rush: the protector the user steers. Specialists are
    /// scripted, so the user never takes the holder or kicker. Null for kickoffs and punts.
    /// </summary>
    internal PlayerId? DefaultKickingControl
    {
        get
        {
            if (!IsPlaceKick)
            {
                return null;
            }

            int index = FindRole(LiveRole.PlaceProtection);
            return index >= 0 ? new PlayerId(_actors[index].PlayerId) : null;
        }
    }

    private static bool IsPlaceSpecialist(LiveRole role) => role is LiveRole.PlaceHolder or LiveRole.PlaceKicker;

    private void BuildPlaceKickUnits(List<LiveActor> actors)
    {
        TeamDefinition kicking = _start.KickingTeamDefinition;
        TeamDefinition receiving = _start.ReceivingTeamDefinition;
        bool[] kickingUsed = new bool[kicking.Roster.Length];
        bool[] receivingUsed = new bool[receiving.Roster.Length];
        float line = _start.LineOfScrimmageX;
        float hold = _start.KickSpotX;
        int sign = _start.KickingAttackSign;

        // Specialists use the depth chart's kicker so the attempt has the same leg as the aggregate model.
        int kicker = RosterIndex(kicking, DepthChartResolver.SelectKickerPlayer(kicking).PlayerId.Value);
        kickingUsed[kicker] = true;
        // The right-footed kicker starts back and to the left of the spot and plants on its left. Lateral is
        // measured toward the kicker's left, so it mirrors with the kicking direction.
        // A left-footed one does all of it from the other side.
        float left = Skilled ? FromLeft(kicking.Roster[kicker]) : 1f;
        _placeKickerStart = new Vector2(hold - sign * 2.6f, 1.75f * left);
        _placeKickerPlant = new Vector2(hold - sign * 0.45f, sign * 0.40f * left);
        AddActor(actors, kicking, kickingTeam: true, LiveRole.PlaceKicker, kicker, _placeKickerStart, 1.75f * left);

        int holder = RosterIndex(kicking, DepthChartResolver.SelectPunterPlayer(kicking).PlayerId.Value);
        if (kickingUsed[holder])
        {
            holder = Best(kicking, kickingUsed, HolderScore);
        }

        kickingUsed[holder] = true;
        AddActor(actors, kicking, kickingTeam: true, LiveRole.PlaceHolder, holder,
            new Vector2(hold - sign * 0.15f, -0.70f * left), -0.70f * left);

        int snapper = Best(kicking, kickingUsed, ProtectionScore);
        AddActor(actors, kicking, kickingTeam: true, LiveRole.PlaceSnapper, snapper,
            new Vector2(line - sign * 0.35f, 0), 0);

        float[] lineWidths = [-0.95f, 0.95f, -1.9f, 1.9f, -2.85f, 2.85f];
        foreach (float y in lineWidths)
        {
            int player = Best(kicking, kickingUsed, ProtectionScore);
            AddActor(actors, kicking, kickingTeam: true, LiveRole.PlaceProtection, player,
                new Vector2(line - sign * 0.40f, y), y);
        }

        for (int side = 0; side < 2; side++)
        {
            float y = side == 0 ? -3.75f : 3.75f;
            int player = Best(kicking, kickingUsed, ProtectionScore);
            AddActor(actors, kicking, kickingTeam: true, LiveRole.PlaceProtection, player,
                new Vector2(line - sign * 1.15f, y), y);
        }

        (Vector2 Alignment, bool Rush)[] block = BlockAlignment();
        int returnerSlot = -1;
        if (_start.Kind == KickKind.FieldGoal)
        {
            // Only a deep middle safety becomes the returner; a wide contain player never fields the kick.
            float deepest = 8f;
            for (int slot = 0; slot < block.Length; slot++)
            {
                if (!block[slot].Rush && MathF.Abs(block[slot].Alignment.Y) <= 10f && block[slot].Alignment.X >= deepest)
                {
                    deepest = block[slot].Alignment.X;
                    returnerSlot = slot;
                }
            }
        }

        if (returnerSlot >= 0)
        {
            // A long attempt can fall short in the field of play, so the deep player sits at the goal line.
            float toGoal = (sign * Goal - line) * sign;
            float depth = toGoal >= 28 * Yard
                ? toGoal - 2 * Yard
                : MathF.Min(block[returnerSlot].Alignment.X, MathF.Max(1, toGoal - Yard));
            float y = block[returnerSlot].Alignment.Y;
            int player = Best(receiving, receivingUsed, ReturnerScore);
            AddActor(actors, receiving, kickingTeam: false, LiveRole.PlaceReturner, player,
                new Vector2(ClampX(line + sign * depth), y), y);
        }

        for (int pass = 0; pass < 2; pass++)
        {
            bool rushPass = pass == 0;
            for (int slot = 0; slot < block.Length; slot++)
            {
                if (slot == returnerSlot || block[slot].Rush != rushPass)
                {
                    continue;
                }

                // Every defender lines up on its side of the neutral zone.
                Vector2 alignment = block[slot].Alignment;
                float depth = MathF.Max(0.70f, alignment.X);
                int player = Best(receiving, receivingUsed, rushPass ? RusherScore : ViceScore);
                AddActor(actors, receiving, kickingTeam: false,
                    rushPass ? LiveRole.PlaceRusher : LiveRole.PlaceContain, player,
                    new Vector2(ClampX(line + sign * depth), alignment.Y), alignment.Y);
            }
        }
    }

    private (Vector2 Alignment, bool Rush)[] BlockAlignment()
    {
        if (_start.BlockPlay is not { } play)
        {
            return DefaultBlockAlignment;
        }

        var result = new (Vector2, bool)[play.Slots.Count];
        for (int index = 0; index < play.Slots.Count; index++)
        {
            PlaySlot slot = play.Slots[index];
            bool rush = false;
            foreach (PlayAssignment assignment in play.Assignments)
            {
                if (assignment.Slot == slot.Slot)
                {
                    rush = assignment.Kind == AssignmentKind.Rush;
                    break;
                }
            }

            result[index] = (slot.AlignmentMeters, rush);
        }

        return result;
    }

    private static int RosterIndex(TeamDefinition team, int playerId)
    {
        for (int index = 0; index < team.Roster.Length; index++)
        {
            if (team.Roster[index].PlayerId.Value == playerId)
            {
                return index;
            }
        }

        throw new ArgumentException("The depth chart named a specialist outside the roster.");
    }

    private static float HolderScore(RosterPlayerDefinition player) =>
        RoleBonus(player, PositionRole.Quarterback, PositionRole.Receiver) +
        5f * player.Catch.Hands - 0.02f * player.DepthOrder;

    private int DefaultPlaceControl()
    {
        // The user rushes from the middle of the formation: the nearest rusher to the ball's lane.
        int best = -1;
        float bestDistance = float.PositiveInfinity;
        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (actor.Role != LiveRole.PlaceRusher)
            {
                continue;
            }

            float distance = MathF.Abs(actor.Position.Y) + 0.5f * MathF.Abs(actor.Position.X - _start.LineOfScrimmageX);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = index;
            }
        }

        return best;
    }

    private void ComputePlaceLaunch()
    {
        RosterPlayerDefinition kicker = _start.KickingTeamDefinition.Roster[
            FindRosterPlayer(_start.KickingTeamDefinition, _actors[_placeKickerIndex].OriginalPlayerId)];
        KickerAttributes attributes = Hurried(kicker.Kicker ?? KickerAttributes.Reference);
        _placeBall = KickingPhysics.LaunchPlaceKick(_start.Intent, _start.KickingAttackSign,
            _start.LineOfScrimmageX, attributes, _random.Next(DrawSite.LivePlaceKick, -1), out _launchSpeed, out _launchAngle);
        _placeHoldX = _placeBall.PositionMeters.X;
        _placeBallHeight = _placeBall.PositionMeters.Z;
        _launchVelocity = _placeBall.VelocityMetersPerSecond;
        (_predictedLanding, _predictedHangTime, _) = PredictFlight(_placeBall.PositionMeters, _launchVelocity);
        _landingSpot = new Vector3(_predictedLanding.X, _predictedLanding.Y, BallRadiusMeters);
    }

    private void AdvancePlaceKick()
    {
        if (_phase == KickLivePhase.Setup)
        {
            UpdatePlaceSetupBall();
            MovePlaceActors();
            UpdateEngagements();
            if (_elapsedTicks >= _launchTick)
            {
                LaunchPlaceBall();
            }
        }
        else if (_phase == KickLivePhase.Flight)
        {
            MovePlaceActors();
            UpdateEngagements();
            AdvancePlaceBall();
        }
        else if (_phase == KickLivePhase.Return)
        {
            AdvanceReturn();
        }
    }

    private void UpdatePlaceSetupBall()
    {
        var snap = new Vector3(_start.LineOfScrimmageX, 0, Skilled ? SpottedBallMeters : 0.20f);
        (float height, float left) = SnapSpot(PlaceHolderHandsHeight);
        var hands = new Vector3(_placeHoldX, _start.KickingAttackSign * left, height);
        var spot = new Vector3(_placeHoldX, 0, _placeBallHeight);
        // Off a bad snap the ball is late getting down; the kick waits for it.
        int arrival = Skilled ? PlaceSkilledSnapTicks : PlaceSnapTicks, down = PlaceSetTicks + (Skilled ? 9 + (_launchTick - PlaceLaunchTick) : 0);
        int held = _snap == SnapKind.Bobble ? arrival + BobbleTicks : arrival;
        Vector3 next = _elapsedTicks <= arrival
            ? Vector3.Lerp(snap, hands, Skilled ? SnapFraction(_elapsedTicks, arrival) : _elapsedTicks / (float)arrival)
            : _elapsedTicks < down
                ? Vector3.Lerp(hands, spot, Math.Max(0, _elapsedTicks - held) / (float)(down - held))
                : spot;
        if (_snap == SnapKind.Bobble && _elapsedTicks > arrival && _elapsedTicks < arrival + BobbleTicks)
        {
            // Off his fingers, and he has to get hold of it again.
            float loose = (_elapsedTicks - arrival) / (float)BobbleTicks;
            next = hands + new Vector3(_start.KickingAttackSign * 0.10f * MathF.Sin(MathF.PI * loose), 0, 0.13f * MathF.Sin(MathF.Tau * loose));
        }

        _ballVelocity = (next - _ballPosition) / TickSeconds;
        _ballPosition = next;
    }

    private void LaunchPlaceBall()
    {
        _phase = KickLivePhase.Flight;
        _ballInFlight = true;
        _ballPosition = _placeBall.PositionMeters;
        _ballVelocity = _placeBall.VelocityMetersPerSecond;
        _observedMaxHeight = _placeBall.PositionMeters.Z;
        _hangTimeSeconds = _predictedHangTime;
    }

    private void MovePlaceActors()
    {
        bool loose = _phase == KickLivePhase.Flight && !_ballInFlight;
        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (IsPlaceSpecialist(actor.Role))
            {
                MovePlaceSpecialist(actor, loose);
                continue;
            }

            if (_hasCommand && index == _controlledIndex)
            {
                MoveControlled(actor);
                ApplyPlaceControlledContact(actor);
                continue;
            }

            if (actor.Role == LiveRole.PlaceRusher)
            {
                TryAiBlockJump(actor);
            }

            Vector2 target;
            float speed = actor.SprintSpeed;
            if (loose && Vector2.Distance(Ground(actor), XY(_ballPosition)) < 14f)
            {
                target = XY(_ballPosition);
            }
            else
            {
                switch (actor.Role)
                {
                    case LiveRole.PlaceRusher:
                        target = RushPoint(actor);
                        break;
                    case LiveRole.PlaceSnapper:
                    case LiveRole.PlaceProtection:
                        target = ProtectionTarget(actor);
                        speed = actor.MaxSpeed;
                        break;
                    case LiveRole.PlaceReturner:
                        target = _phase == KickLivePhase.Flight && !_placeBlocked
                            ? CatchTarget(actor)
                            : actor.Anchor;
                        break;
                    default:
                        // Contain players hold their landmark for a fake, then trail toward the ball.
                        target = _phase == KickLivePhase.Flight
                            ? new Vector2(actor.Anchor.X, Math.Clamp(_ballPosition.Y, actor.Anchor.Y - 3f, actor.Anchor.Y + 3f))
                            : actor.Anchor;
                        speed = actor.MaxSpeed;
                        break;
                }
            }

            Steer(actor, target, speed, braking: false);
        }
    }

    private void MovePlaceSpecialist(LiveActor actor, bool loose)
    {
        if (actor.Role == LiveRole.PlaceHolder || _phase != KickLivePhase.Setup)
        {
            Vector2 rest = actor.Role == LiveRole.PlaceKicker
                ? _placeKickerPlant + new Vector2(_start.KickingAttackSign * 1.6f, 0)
                : actor.Anchor;
            if (loose && Vector2.Distance(Ground(actor), XY(_ballPosition)) < 8f)
            {
                rest = XY(_ballPosition);
            }

            Steer(actor, rest, actor.MaxSpeed * 0.6f, braking: !loose);
            return;
        }

        int start = Skilled ? _launchTick - 38 : PlaceApproachStartTick;
        if (_elapsedTicks < start)
        {
            Steer(actor, actor.Anchor, actor.MaxSpeed, braking: true);
            return;
        }

        // The approach is part of the kick operation: two steps from the stance to the plant foot.
        float fraction = Math.Clamp((_elapsedTicks - start) / (float)(_launchTick - start), 0, 1);
        if (Skilled)
        {
            // From a standstill; quickest onto the plant.
            fraction = fraction * (0.55f + 0.45f * fraction);
        }

        Vector2 from = Ground(actor);
        Vector2 next = Vector2.Lerp(new Vector2(actor.Anchor.X, actor.Anchor.Y), _placeKickerPlant, fraction);
        Vector2 velocity = (next - from) / TickSeconds;
        actor.Velocity = new Vector3(velocity, 0);
        actor.Position = new Vector3(next, 0);
        if (Skilled)
        {
            // Hips and shoulders are on where it is going, whatever line he comes up to it on.
            actor.Heading = HeadingForDirection(_start.KickingAttackSign);
        }
        else if (velocity.LengthSquared() > 0.01f)
        {
            actor.Heading = NormalizeHeading(Math.Atan2(velocity.Y, velocity.X));
        }
    }

    private Vector2 RushPoint(LiveActor actor)
    {
        // Rushers converge on the kick's release lane about two meters in front of the spot, where
        // a raised hand can still reach a normally struck ball.
        float y = Math.Clamp(actor.Lane * 0.25f, -1.1f, 1.1f);
        return new Vector2(_placeHoldX + _start.KickingAttackSign * 2.0f, y);
    }

    private Vector2 ProtectionTarget(LiveActor actor)
    {
        // Protectors hinge: hold the gap, slide toward the nearest threat and never chase upfield.
        Vector2 anchor = actor.Anchor;
        Vector2 threat = NearestOpponentPosition(actor, LiveRole.PlaceRusher, 3.2f, out bool found);
        if (!found)
        {
            return anchor - new Vector2(_start.KickingAttackSign * 0.3f, 0);
        }

        Vector2 offset = threat - anchor;
        if (offset.LengthSquared() > 0.81f)
        {
            offset = Vector2.Normalize(offset) * 0.9f;
        }

        return anchor + offset;
    }

    private void TryAiBlockJump(LiveActor actor)
    {
        if (_phase != KickLivePhase.Setup || actor.EngagedWith >= 0 || IsJumping(actor))
        {
            return;
        }

        int lead = 11 + actor.EntityId % 5;
        if (_elapsedTicks == _launchTick - lead &&
            Vector2.Distance(Ground(actor), new Vector2(_placeHoldX, 0)) < 5f)
        {
            actor.JumpStartTick = _elapsedTicks;
        }
    }

    private void ApplyPlaceControlledContact(LiveActor actor)
    {
        bool jumpInput = _pendingContact.Kind == ContactActionKind.Tackle ||
            _pendingContact.Kind == ContactActionKind.Block && _pendingContact.Target is null;
        if (!actor.KickingTeam && jumpInput && actor.EngagedWith >= 0 && _phase == KickLivePhase.Setup)
        {
            // While a protector has the rusher engaged, the same button is a rip or swim move.
            _pendingContact = ContactIntent.Shed(_pendingContact.Aggressiveness);
            ApplyControlledContact(actor);
            return;
        }

        if (!actor.KickingTeam && jumpInput)
        {
            // The timed block attempt: a jump is committed once and only helps while the kick is low.
            bool kickLive = _phase == KickLivePhase.Setup || _ballInFlight && !_placeBlocked;
            if (kickLive && !IsJumping(actor))
            {
                actor.JumpStartTick = _elapsedTicks;
            }

            return;
        }

        if (_pendingContact.Kind == ContactActionKind.Recover)
        {
            return;
        }

        ApplyControlledContact(actor);
    }

    private bool PlaceShed(int age, float power) =>
        age >= 20 && age % 9 == 0 && Unit(ref _random) < Math.Clamp(0.07f - power * 0.25f, 0.015f, 0.30f);

    private bool IsJumping(LiveActor actor)
    {
        int age = _elapsedTicks - actor.JumpStartTick;
        return age >= 0 && age <= JumpTicks;
    }

    private float JumpReach(LiveActor actor)
    {
        int age = _elapsedTicks - actor.JumpStartTick;
        if (age < 0 || age > JumpTicks)
        {
            return 0;
        }

        float t = age / (float)JumpTicks;
        return JumpReachMeters * 4 * t * (1 - t);
    }

    private void AdvancePlaceBall()
    {
        if (!_ballInFlight)
        {
            AdvancePlaceLooseBall();
            return;
        }

        var bounds = new Vector2(150, Sideline);
        int steps = (int)MathF.Round(TickSeconds / KickingPhysics.PlaceStepSeconds);
        for (int substep = 0; substep < steps && _phase == KickLivePhase.Flight && _ballInFlight; substep++)
        {
            BallStep step = KickingPhysics.StepBall(_placeBall, bounds);
            _placeBall = step.Ball;
            _placeFlightSeconds += step.SweepSeconds > 0 ? step.SweepSeconds : KickingPhysics.PlaceStepSeconds;
            _observedMaxHeight = MathF.Max(_observedMaxHeight, _placeBall.PositionMeters.Z);
            if (!_placeBlocked && TryPlaceBlock(step, out Vector3 impact))
            {
                BlockPlaceKick(impact);
                return;
            }

            if (!_placeBlocked)
            {
                GoalpostCrossing hit = GoalpostGeometry.EvaluateCrossing(step.SweepStart, step.SweepEnd,
                    KickingPhysics.BallRadius, _start.KickingAttackSign, _rules);
                if (hit.ContactNormal != Vector3.Zero)
                {
                    // A doink counts only if the deflected ball then clears the opening.
                    _placeResult = hit.Result;
                    _placeCrossing = hit.Position;
                    _placeBall = KickingPhysics.DeflectOffPost(_placeBall, hit);
                    SyncPlaceBall();
                    continue;
                }

                if (hit.Result != KickResultKind.None && hit.Position.X == _start.KickingAttackSign * EndLine)
                {
                    _placeResult = hit.Result;
                    _placeCrossing = hit.Position;
                    if (hit.Result == KickResultKind.Good)
                    {
                        FinishPlaceGood(hit.Position, bounds);
                        return;
                    }
                }
            }

            SyncPlaceBall();
            if (_start.Kind == KickKind.FieldGoal && !_placeBlocked)
            {
                // Touch exception: once the receiving team fields a short miss beyond the line, it is a
                // live scrimmage kick and the spot-of-kick rule no longer applies.
                int catcher = FindCatch(step.SweepStart, step.SweepEnd);
                if (catcher >= 0)
                {
                    _ballInFlight = false;
                    _ballVelocity = Vector3.Zero;
                    _hangTimeSeconds = _placeFlightSeconds;
                    _landingSpot = _ballPosition;
                    BeginKickReturn(catcher);
                    return;
                }
            }

            if (step.GroundContact || step.OutOfBounds)
            {
                OnPlaceBallDown(step);
                return;
            }
        }
    }

    private void FinishPlaceGood(Vector3 crossing, Vector2 bounds)
    {
        // The crossing ends the play. Forecast the rest of the unimpeded flight for the outcome's
        // landing and hang-time metrics without advancing players, scoring or the game clock.
        BallSnapshot ball = _placeBall;
        _hangTimeSeconds = _placeFlightSeconds;
        int stepsPerTick = (int)MathF.Round(TickSeconds / KickingPhysics.PlaceStepSeconds);
        for (int stepIndex = 0; stepIndex < (MaximumTicks - _elapsedTicks + 1) * stepsPerTick; stepIndex++)
        {
            BallStep step = KickingPhysics.StepBall(ball, bounds);
            ball = step.Ball;
            _hangTimeSeconds += step.SweepSeconds > 0 ? step.SweepSeconds : KickingPhysics.PlaceStepSeconds;
            _observedMaxHeight = MathF.Max(_observedMaxHeight, ball.PositionMeters.Z);
            if (step.GroundContact || step.OutOfBounds)
            {
                break;
            }
        }

        _landingSpot = ball.PositionMeters with { Z = BallRadiusMeters };
        _ballPosition = crossing;
        Finish(KickResultKind.Good, crossing.X, carrier: false);
    }

    private void SyncPlaceBall()
    {
        _ballPosition = _placeBall.PositionMeters;
        _ballVelocity = _placeBall.VelocityMetersPerSecond;
    }

    private bool TryPlaceBlock(BallStep step, out Vector3 impact)
    {
        impact = default;
        float bestFraction = float.PositiveInfinity;
        Vector2 start = XY(step.SweepStart);
        Vector2 segment = XY(step.SweepEnd) - start;
        float lengthSquared = segment.LengthSquared();
        float radius = KickingPhysics.BallRadius;
        foreach (LiveActor actor in _actors)
        {
            if (actor.KickingTeam)
            {
                continue;
            }

            Vector2 hands = Ground(actor);
            float fraction = lengthSquared > 0.000001f
                ? Math.Clamp(Vector2.Dot(hands - start, segment) / lengthSquared, 0, 1)
                : 0;
            Vector3 at = Vector3.Lerp(step.SweepStart, step.SweepEnd, fraction);
            float reach = StandingReachMeters + JumpReach(actor) -
                (actor.EngagedWith >= 0 ? EngagedReachPenaltyMeters : 0);
            if (fraction < bestFraction &&
                Vector2.Distance(XY(at), hands) <= BlockLateralMeters + radius &&
                at.Z <= reach + radius)
            {
                bestFraction = fraction;
                impact = at;
                _blockerIndex = Array.IndexOf(_actors, actor);
            }
        }

        return bestFraction <= 1;
    }

    private void BlockPlaceKick(Vector3 impact)
    {
        _placeBlocked = true;
        _placeResult = KickResultKind.Blocked;
        _landingSpot = impact;
        _hangTimeSeconds = _placeFlightSeconds;
        Vector3 velocity = _placeBall.VelocityMetersPerSecond;
        float lateral = (Unit(ref _random) - 0.5f) * 5f;
        var rebound = new Vector3(-0.18f * velocity.X, 0.25f * velocity.Y + lateral,
            MathF.Max(1.5f, 0.20f * MathF.Abs(velocity.Z)));
        _placeBall = _placeBall with
        {
            PositionMeters = impact,
            VelocityMetersPerSecond = rebound,
            AngularVelocityRadiansPerSecond = _placeBall.AngularVelocityRadiansPerSecond * 0.3f
        };
        SyncPlaceBall();
        if (_start.Kind == KickKind.ExtraPoint)
        {
            // The try ends when the kick is blocked; this slice does not award defensive two-point returns.
            Finish(KickResultKind.Blocked, _start.LineOfScrimmageX, carrier: false);
        }
    }

    private void OnPlaceBallDown(BallStep step)
    {
        _ballInFlight = false;
        _ballPosition = step.Ball.PositionMeters with { Z = BallRadiusMeters };
        if (_firstGroundTick < 0)
        {
            _firstGroundTick = _elapsedTicks;
            if (!_placeBlocked)
            {
                _landingSpot = _ballPosition;
                _hangTimeSeconds = _placeFlightSeconds;
            }
        }

        if (_placeBlocked)
        {
            if (step.OutOfBounds)
            {
                FinishPlaceBlocked(_ballPosition.X);
                return;
            }

            _ballVelocity = new Vector3(_placeBall.VelocityMetersPerSecond.X, _placeBall.VelocityMetersPerSecond.Y, 0) * 0.35f;
            _placeLooseTicks = 0;
            return;
        }

        if (_placeResult == KickResultKind.None)
        {
            _placeResult = KickResultKind.Short;
        }

        bool endZone = _ballPosition.X * _start.KickingAttackSign >= Goal;
        if (_start.Kind == KickKind.ExtraPoint || step.OutOfBounds || endZone)
        {
            FinishPlaceMiss();
            return;
        }

        // A short miss in the field of play stays live for the receiving team until it comes to rest.
        _ballVelocity = new Vector3(_placeBall.VelocityMetersPerSecond.X, _placeBall.VelocityMetersPerSecond.Y, 0) * 0.45f;
        _placeLooseTicks = 0;
    }

    private void AdvancePlaceLooseBall()
    {
        _placeLooseTicks++;
        float speed = XY(_ballVelocity).Length();
        if (speed > 0)
        {
            float nextSpeed = MathF.Max(0, speed - 6.5f * TickSeconds);
            _ballVelocity = nextSpeed <= 0.02f ? Vector3.Zero : _ballVelocity * (nextSpeed / speed);
            Vector3 next = _ballPosition + _ballVelocity * TickSeconds;
            if (MathF.Abs(next.Y) >= Sideline || MathF.Abs(next.X) >= EndLine)
            {
                _ballPosition = ClipToBoundary(_ballPosition, next);
                _ballVelocity = Vector3.Zero;
                FinishPlaceDead();
                return;
            }

            _ballPosition = next;
        }

        int sign = _start.KickingAttackSign;
        if (!_placeBlocked && _ballPosition.X * sign >= Goal)
        {
            // An untouched miss that rolls into the end zone is dead; the spot-of-kick rule applies.
            FinishPlaceMiss();
            return;
        }

        int recovering = -1;
        float bestDistance = FieldingRadiusMeters * FieldingRadiusMeters;
        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (actor.EngagedWith >= 0)
            {
                continue;
            }

            float distance = Vector2.DistanceSquared(Ground(actor), XY(_ballPosition));
            if (distance < bestDistance || distance == bestDistance && recovering >= 0 &&
                _actors[recovering].KickingTeam && !actor.KickingTeam)
            {
                bestDistance = distance;
                recovering = index;
            }
        }

        if (recovering >= 0)
        {
            if (_actors[recovering].KickingTeam || _start.Kind == KickKind.ExtraPoint)
            {
                // The kicking team may not advance its own kick; the defense's try recovery ends the try.
                FinishPlaceDead();
            }
            else
            {
                BeginKickReturn(recovering);
            }

            return;
        }

        if (_ballVelocity == Vector3.Zero && _placeLooseTicks > PlaceRestingDeadTicks)
        {
            FinishPlaceDead();
        }
    }

    private void FinishPlaceDead()
    {
        if (_placeBlocked)
        {
            FinishPlaceBlocked(_ballPosition.X);
        }
        else
        {
            FinishPlaceMiss();
        }
    }

    private void FinishPlaceMiss()
    {
        KickResultKind result = _placeResult == KickResultKind.None
            ? KickResultKind.Short
            : _placeResult;
        float final = _start.Kind == KickKind.FieldGoal
            ? KickingPhysics.MissedFieldGoalSpot(_placeHoldX, _start.KickingAttackSign, _rules)
            : _start.LineOfScrimmageX;
        Finish(result, final, carrier: false);
    }

    private void FinishPlaceBlocked(float x)
    {
        // A blocked kick recovered without a return is next put in play where it died, inside the field.
        float limit = Goal - 0.5f;
        Finish(KickResultKind.Blocked, Math.Clamp(x, -limit, limit), carrier: false);
    }

    private void FinishPlaceAtHardCap()
    {
        if (_carrierIndex >= 0)
        {
            Finish(KickResultKind.Returned, _actors[_carrierIndex].Position.X, carrier: true);
        }
        else
        {
            FinishPlaceDead();
        }
    }
}

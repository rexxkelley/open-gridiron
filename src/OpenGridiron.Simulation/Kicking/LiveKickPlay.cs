// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Kicking;

/// <summary>
/// Inputs for one authoritative live kick phase. <c>KickSpotX</c> is the ball's launch spot (the tee
/// for a kickoff, the punter's spot for a punt, the holder's spot for a field goal or extra point);
/// <c>LineOfScrimmageX</c> is the scrimmage line used for the snap path. <c>BlockPlay</c> is the
/// selected place-kick block alignment and assignments; null uses the bundled block alignment.
/// </summary>
public sealed record KickLiveStart(
    MatchId MatchId,
    KickKind Kind,
    TeamSide KickingTeam,
    TeamDefinition KickingTeamDefinition,
    TeamDefinition ReceivingTeamDefinition,
    int KickingAttackSign,
    float KickSpotX,
    float LineOfScrimmageX,
    KickIntent Intent,
    RulesetDefinition Ruleset,
    ulong Seed,
    long StartTick,
    PlayDefinition? BlockPlay = null,
    ReturnVariant? ReturnCall = null)
{
    /// <summary>The played game: a real run-up, bad snaps, muffs, bounces, live blocked punts and ball-carrier moves.</summary>
    public bool SkilledMovement { get; init; }

    /// <summary>With <see cref="SkilledMovement"/>: this long snap instead of one drawn from the seed.</summary>
    public SnapKind? Snap { get; init; }

    /// <summary>With <see cref="SkilledMovement"/>: whether the first man to get his hands on the kick loses it.</summary>
    public bool? Muff { get; init; }
}

/// <summary>
/// Single authoritative writer for a live kickoff or punt. Twenty-two actors move under AI (or one
/// controlled actor), the ball flies as a ballistic arc and the phase ends in one football outcome.
/// Pre-snap alignment is supplied by the exhibition and is not owned here.
/// </summary>
public sealed partial class LiveKickPlay : IDisposable
{
    private const int TickRateHz = 60;
    private const float TickSeconds = 1f / TickRateHz;
    private const int MaximumTicks = 15 * TickRateHz;
    private const int KickoffLaunchTick = 33;
    private const int PuntSnapTicks = 21;
    private const int PuntLaunchTick = 72;
    private const float GravityMetersPerSecondSquared = 9.80665f;
    private const float QuadraticDrag = 0.0075f;
    private const float FlightSubstepSeconds = 1f / 240f;
    private const int FlightSubsteps = 4;
    private const int MaximumPredictionSubsteps = 20 * 240;
    private const float BallRadiusMeters = 0.086f;
    private const float EngagementRadiusMeters = 1.45f;
    private const float EngagementBreakMeters = 2.8f;
    private const float FieldingRadiusMeters = 1.45f;
    private const float PuntBlockRadiusMeters = 1.25f;
    private const float MaximumLaunchSpeedMetersPerSecond = 50f;

    /// <summary>Within this distance of the catch point the returner is settling under the ball.</summary>
    private const float ReturnerSettleMeters = 8f;
    private const float ReturnerChaseMetersPerSecond = 3.2f;

    /// <summary>720 degrees per second: a settling returner squares up in about a tenth of a second.</summary>
    private const double ReturnerTurnRadiansPerTick = 4 * Math.PI / TickRateHz;

    private static readonly float EndLine = (float)FieldDimensions.Reference.EndLineXMeters;
    private static readonly float Sideline = (float)FieldDimensions.Reference.SidelineYMeters;
    private static readonly float Goal = (float)FieldDimensions.Reference.GoalLineXMeters;
    private static readonly float Yard = (float)FootballUnits.MetersPerYard;

    private readonly KickLiveStart _start;
    private readonly RulesetDefinition _rules;
    private SplitMix64 _random;
    private readonly LiveActor[] _actors;
    private readonly int _returnerIndex;
    private int _controlledIndex;
    private readonly int _kickerIndex;
    private readonly int _punterIndex;
    private readonly int _launchTick;
    private readonly float _launchHeight;
    private float _launchSpeed;
    private float _launchAngle;
    private Vector3 _launchVelocity;
    private float _predictedHangTime;
    private Vector2 _predictedLanding;

    private KickLiveSnapshot _snapshot;
    private KickLivePhase _phase = KickLivePhase.Setup;
    private int _elapsedTicks;
    private Vector3 _ballPosition;
    private Vector3 _ballVelocity;
    private bool _ballInFlight;
    private int _carrierIndex = -1;
    private int _firstGroundTick = -1;
    private int _looseTicks;
    private Vector3 _landingSpot;
    private Vector3 _fieldedSpot;
    private bool _hasFieldedSpot;
    private bool _groundedInField;
    private float _observedMaxHeight;
    private float _hangTimeSeconds;
    private float _returnTargetY;
    private float? _returnLanePreference;
    private int _nextLaneDecisionTick;
    private bool _crossedGoalInFlight;
    private bool _hasCommand;
    private MoveIntent _pendingMove;
    private ContactIntent _pendingContact;
    private int _protectBallUntilTick;
    private KickOutcomeSnapshot? _outcome;
    private bool _disposed;
    private int _lastTackler = -1;
    private TackleOutcome _lastTackleOutcome;
    private float _lastTackleClosingSpeed;

    /// <summary>Builds the live phase, its 22 actors and the deterministic launch from the supplied inputs.</summary>
    public LiveKickPlay(KickLiveStart start)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(start.KickingTeamDefinition);
        ArgumentNullException.ThrowIfNull(start.ReceivingTeamDefinition);
        ArgumentNullException.ThrowIfNull(start.Ruleset);
        if (start.Kind is not (KickKind.Kickoff or KickKind.OnsideKick or KickKind.Punt or
                KickKind.FieldGoal or KickKind.ExtraPoint) ||
            !Enum.IsDefined(start.Kind) || !Enum.IsDefined(start.KickingTeam) ||
            start.KickingAttackSign is not (-1 or 1) || !start.Intent.IsValid() || start.Intent.Kind != start.Kind ||
            !float.IsFinite(start.KickSpotX) || !float.IsFinite(start.LineOfScrimmageX) ||
            MathF.Abs(start.KickSpotX) > EndLine || MathF.Abs(start.LineOfScrimmageX) > EndLine ||
            start.Snap is { } snap && !Enum.IsDefined(snap) || start.StartTick < 0 || start.StartTick > long.MaxValue - MaximumTicks ||
            start.ReturnCall is { } returnCall &&
                (!Enum.IsDefined(returnCall) ||
                 start.Kind is not (KickKind.Kickoff or KickKind.Punt) ||
                 start.Kind == KickKind.Kickoff && returnCall == ReturnVariant.FairCatch))
        {
            throw new ArgumentException("The live kick start is not a valid kick.", nameof(start));
        }

        start.KickingTeamDefinition.Validate();
        start.ReceivingTeamDefinition.Validate();
        start.Ruleset.Validate();
        _start = start;
        _rules = start.Ruleset;
        _random = new SplitMix64(start.Seed);
        _launchTick = ScheduledStrikeTick(start.Kind, Skilled) + (Skilled ? PlanOperation() : 0);
        _launchHeight = start.Kind == KickKind.Punt ? Skilled ? PuntStrikeHeightMeters : 1.05f : 0.24f;
        if (start.BlockPlay is { } blockPlay)
        {
            blockPlay.Validate();
            if (blockPlay.Slots.Count != 11)
            {
                throw new ArgumentException("A place-kick block call must align eleven defenders.", nameof(start));
            }
        }

        var actors = new List<LiveActor>(22);
        if (start.Kind == KickKind.Punt)
        {
            BuildPuntUnits(actors);
        }
        else if (IsPlaceKick)
        {
            BuildPlaceKickUnits(actors);
        }
        else if (start.Kind == KickKind.OnsideKick)
        {
            BuildOnsideUnits(actors);
        }
        else
        {
            BuildKickoffUnits(actors);
        }

        actors.Sort(CompareActorOrder);
        AssignIdentities(actors);
        _actors = [.. actors];
        _returnerIndex = FindRole(LiveRole.KickoffReturner, LiveRole.PuntReturner, LiveRole.PlaceReturner);
        if (_returnerIndex < 0 && !IsPlaceKick)
        {
            throw new InvalidOperationException("The live kick must include a receiving returner.");
        }

        _controlledIndex = IsPlaceKick ? DefaultPlaceControl() : _returnerIndex;
        _kickerIndex = FindRole(LiveRole.KickoffKicker);
        _punterIndex = FindRole(LiveRole.PuntPunter);
        _holderIndex = FindRole(LiveRole.PlaceHolder);
        _placeKickerIndex = FindRole(LiveRole.PlaceKicker);
        _returnTargetY = _returnerIndex >= 0 ? _actors[_returnerIndex].Position.Y : 0;

        if (IsPlaceKick)
        {
            ComputePlaceLaunch();
        }
        else
        {
            ComputeLaunch();
        }

        _ballPosition = start.Kind == KickKind.Punt
            ? new Vector3(start.LineOfScrimmageX, 0, Skilled ? SpottedBallMeters : 0.9f)
            : IsPlaceKick
                ? new Vector3(start.LineOfScrimmageX, 0, Skilled ? SpottedBallMeters : 0.20f)
                : new Vector3(start.KickSpotX, 0, _launchHeight);
        _ballVelocity = Vector3.Zero;
        _landingSpot = new Vector3(_predictedLanding.X, _predictedLanding.Y, BallRadiusMeters);
        _snapshot = BuildSnapshot();
    }

    /// <summary>Latest committed live-kick state. Immutable and safe to hand to the presentation.</summary>
    public KickLiveSnapshot Snapshot => _snapshot;

    /// <summary>True after the whistle, when <see cref="Outcome"/> is available.</summary>
    public bool Complete => _phase == KickLivePhase.Dead;

    /// <summary>The final football outcome, or null while the play is live.</summary>
    public KickOutcomeSnapshot? Outcome => _outcome;

    /// <summary>Animation timing for an uninterrupted kick windup, measured from live setup.</summary>
    public static int ScheduledStrikeTick(KickKind kind) => kind switch
    {
        KickKind.Punt => PuntLaunchTick,
        KickKind.FieldGoal or KickKind.ExtraPoint => PlaceLaunchTick,
        _ => KickoffLaunchTick
    };

    internal bool KickingTeamRecovered => (_start.Kind is KickKind.Kickoff or KickKind.OnsideKick ||
            _start.Kind == KickKind.Punt && _touched && !_puntBlocked) &&
        _carrierIndex >= 0 && _actors[_carrierIndex].KickingTeam;

    /// <summary>
    /// Rebinds the human actor for the rest of the live kick. The exhibition validates that the
    /// player belongs to the human team before calling; the runtime only requires a live actor.
    /// </summary>
    public bool SetControlled(PlayerId playerId)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_phase == KickLivePhase.Dead)
        {
            return false;
        }

        int index = FindActor(playerId);
        if (index < 0)
        {
            return false;
        }

        _controlledIndex = index;
        _hasCommand = false;
        _snapshot = BuildSnapshot();
        return true;
    }

    /// <summary>
    /// Queues movement and contact for the controlled actor on the next advance. A valid intent for
    /// another live actor rebinds control first, so a coverage switch takes effect immediately.
    /// Non-finite axes and finished plays are ignored.
    /// </summary>
    public void Submit(PlayerId playerId, MoveIntent move, ContactIntent contact)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_phase == KickLivePhase.Dead ||
            !float.IsFinite(move.Longitudinal) || !float.IsFinite(move.Lateral) ||
            !Enum.IsDefined(contact.Kind) || !float.IsFinite(contact.Aggressiveness))
        {
            return;
        }

        int index = FindActor(playerId);
        if (index < 0)
        {
            return;
        }

        _controlledIndex = index;

        _pendingMove = new MoveIntent(
            Math.Clamp(move.Longitudinal, -1, 1), Math.Clamp(move.Lateral, -1, 1),
            move.Sprint, move.KeepFacing);
        _pendingContact = contact;
        _hasCommand = true;
    }

    /// <summary>Advances the live phase by one authoritative 1/60 second tick.</summary>
    public void Advance()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_phase == KickLivePhase.Dead)
        {
            return;
        }

        _elapsedTicks = checked(_elapsedTicks + 1);
        _lastTackler = -1;
        double returnerHeading = _returnerIndex >= 0 ? _actors[_returnerIndex].Heading : 0;
        if (IsPlaceKick)
        {
            AdvancePlaceKick();
        }
        else if (_phase == KickLivePhase.Setup)
        {
            UpdateSetupBall();
            MoveActorsInSetup();
            UpdateEngagements();
            CheckPuntBlock();
            if (_phase == KickLivePhase.Setup && _elapsedTicks >= _launchTick)
            {
                LaunchBall();
            }
        }
        else if (_phase == KickLivePhase.Flight)
        {
            if (Skilled)
            {
                DecideFielding();
            }

            MoveActorsInFlight();
            UpdateEngagements();
            AdvanceBall();
        }
        else if (_phase == KickLivePhase.Return)
        {
            AdvanceReturn();
        }

        if (_phase != KickLivePhase.Dead && _elapsedTicks >= MaximumTicks)
        {
            FinishAtHardCap();
        }

        FaceIncomingKick(returnerHeading);
        _hasCommand = false;
        _snapshot = BuildSnapshot();
    }

    /// <summary>Releases the runtime. The committed snapshot remains readable.</summary>
    public void Dispose()
    {
        _disposed = true;
        GC.SuppressFinalize(this);
    }

    private void BuildKickoffUnits(List<LiveActor> actors)
    {
        TeamDefinition kicking = _start.KickingTeamDefinition;
        TeamDefinition receiving = _start.ReceivingTeamDefinition;
        bool[] kickingUsed = new bool[kicking.Roster.Length];
        bool[] receivingUsed = new bool[receiving.Roster.Length];
        float tee = _start.KickSpotX;
        float receivingGoal = _start.KickingAttackSign * Goal;

        int kicker = Best(kicking, kickingUsed, static player => player.Kicker is { } kicker
            ? 1000 - 10 * player.DepthOrder + kicker.LegStrength
            : 0);
        AddActor(actors, kicking, kickingTeam: true, LiveRole.KickoffKicker, kicker, Skilled
            ? new Vector2(tee - _start.KickingAttackSign * KickoffRunMeters, KickoffSideMeters * FromLeft(kicking.Roster[kicker]))
            : new Vector2(tee - _start.KickingAttackSign * 1.6f, 0), 0);

        for (int lane = 0; lane < 10; lane++)
        {
            bool safety = _start.Kind == KickKind.Kickoff ? lane == 5 : lane == 0;
            Vector2 position = _start.Kind == KickKind.Kickoff
                ? KickoffSetupPosition(lane + 1, tee)
                : new Vector2(tee - _start.KickingAttackSign * (safety ? 3.4f : 0.25f),
                    safety ? 0 : (lane - 4.5f) * 4.4f);
            int player = Best(kicking, kickingUsed, CoverageScore);
            AddActor(actors, kicking, kickingTeam: true,
                safety ? LiveRole.KickoffSafety : LiveRole.KickoffCoverage, player,
                position, position.Y);
        }

        int returner = Best(receiving, receivingUsed, ReturnerScore);
        AddActor(actors, receiving, kickingTeam: false, LiveRole.KickoffReturner, returner,
            new Vector2(receivingGoal - _start.KickingAttackSign * 3.5f * Yard, 0), 0);

        for (int lane = 0; lane < 10; lane++)
        {
            bool front = lane < 5;
            int row = front ? lane : lane - 5;
            Vector2 position = _start.Kind == KickKind.Kickoff
                ? KickoffSetupPosition(lane + 11, tee)
                : new Vector2(receivingGoal - _start.KickingAttackSign * (front ? 29f : 21f) * Yard,
                    front ? (row - 2) * 9.5f : (row - 2) * 10.5f);
            int player = Best(receiving, receivingUsed, BlockerScore);
            AddActor(actors, receiving, kickingTeam: false, LiveRole.KickoffBlocker, player,
                position, position.Y);
        }
    }

    private Vector2 KickoffSetupPosition(int slot, float tee)
    {
        Vector2 position = DynamicKickoffAlignment(slot, tee, _start.KickingAttackSign);
        return new Vector2(position.X, position.Y * _start.KickingAttackSign);
    }

    private void BuildPuntUnits(List<LiveActor> actors)
    {
        TeamDefinition kicking = _start.KickingTeamDefinition;
        TeamDefinition receiving = _start.ReceivingTeamDefinition;
        bool[] kickingUsed = new bool[kicking.Roster.Length];
        bool[] receivingUsed = new bool[receiving.Roster.Length];
        float punterX = _start.KickSpotX;
        float line = _start.LineOfScrimmageX;
        int sign = _start.KickingAttackSign;

        int punter = Best(kicking, kickingUsed, static player => player.Kicker is { } kicker
            ? 100 + 8 * kicker.LegStrength + 2 * kicker.Technique - 0.01f * player.DepthOrder
            : 0);
        AddActor(actors, kicking, kickingTeam: true, LiveRole.PuntPunter, punter,
            new Vector2(Skilled ? punterX - sign * (PuntStepsMeters + PuntStrikeAheadMeters) : punterX, 0), 0);

        int protector = Best(kicking, kickingUsed, ProtectionScore);
        AddActor(actors, kicking, kickingTeam: true, LiveRole.PuntProtector, protector,
            new Vector2(punterX + sign * 6f, 0), 0);

        for (int lane = 0; lane < 4; lane++)
        {
            float y = Skilled ? PuntLineLanes[lane] : (lane - 1.5f) * 3.5f;
            int player = Best(kicking, kickingUsed, ProtectionScore);
            AddActor(actors, kicking, kickingTeam: true, LiveRole.PuntProtection, player,
                new Vector2(line, y), y);
        }

        for (int side = 0; side < 2; side++)
        {
            float y = side == 0 ? -21.5f : 21.5f;
            int player = Best(kicking, kickingUsed, GunnerScore);
            AddActor(actors, kicking, kickingTeam: true, LiveRole.PuntGunner, player,
                new Vector2(line, y), y);
        }

        for (int lane = 0; lane < 3; lane++)
        {
            bool safety = lane == 0;
            float y = safety ? 0 : (lane == 1 ? -8 : 8);
            float x = punterX + sign * (safety ? -2.5f : 9f);
            if (Skilled)
            {
                // A tackle and two wings, on the line until it is kicked.
                (x, y) = safety ? (line, PuntLineLanes[4]) : (line - sign * 1.2f, y < 0 ? -3.7f : 3.7f);
            }

            int player = Best(kicking, kickingUsed, CoverageScore);
            AddActor(actors, kicking, kickingTeam: true,
                safety ? LiveRole.PuntSafety : LiveRole.PuntCoverage, player,
                new Vector2(x, y), y);
        }

        int returner = Best(receiving, receivingUsed, ReturnerScore);
        AddActor(actors, receiving, kickingTeam: false, LiveRole.PuntReturner, returner,
            new Vector2(ClampX(line + sign * 40f * Yard), 0), 0);

        for (int side = 0; side < 2; side++)
        {
            float y = side == 0 ? -18f : 18f;
            int player = Best(receiving, receivingUsed, ViceScore);
            AddActor(actors, receiving, kickingTeam: false, LiveRole.PuntVice, player,
                new Vector2(ClampX(line + sign * 37f * Yard), y), y);
        }

        for (int side = 0; side < 2; side++)
        {
            float y = side == 0 ? -9f : 9f;
            int player = Best(receiving, receivingUsed, RusherScore);
            AddActor(actors, receiving, kickingTeam: false, LiveRole.PuntRusher, player,
                new Vector2(line + sign * 0.6f, y), y);
        }

        for (int lane = 0; lane < 6; lane++)
        {
            float y = (lane - 2.5f) * 8f;
            int player = Best(receiving, receivingUsed, BlockerScore);
            AddActor(actors, receiving, kickingTeam: false, LiveRole.PuntBlocker, player,
                new Vector2(ClampX(line + sign * 10f * Yard), y), y);
        }
    }

    private static float CoverageScore(RosterPlayerDefinition player) =>
        RoleBonus(player, PositionRole.Linebacker, PositionRole.Cornerback, PositionRole.Safety,
            PositionRole.End, PositionRole.Receiver) +
        1.5f * player.Physical.MaxSprintSpeedMetersPerSecond + 3f * player.Contact.TackleTechnique -
        0.01f * player.DepthOrder;

    private static float GunnerScore(RosterPlayerDefinition player) =>
        RoleBonus(player, PositionRole.Cornerback, PositionRole.Safety, PositionRole.Receiver) +
        2f * player.Physical.MaxSprintSpeedMetersPerSecond + 2f * player.Contact.TackleTechnique -
        0.01f * player.DepthOrder;

    private static float ProtectionScore(RosterPlayerDefinition player) =>
        RoleBonus(player, PositionRole.Center, PositionRole.Guard, PositionRole.Tackle,
            PositionRole.TightEnd, PositionRole.Fullback) +
        5f * player.Contact.BlockTechnique + 2f * player.Contact.Strength +
        0.02f * player.Physical.MassKilograms - 0.02f * player.DepthOrder;

    private static float BlockerScore(RosterPlayerDefinition player) =>
        RoleBonus(player, PositionRole.TightEnd, PositionRole.Fullback, PositionRole.RunningBack,
            PositionRole.Guard, PositionRole.Tackle, PositionRole.Center, PositionRole.End,
            PositionRole.DefensiveTackle, PositionRole.Linebacker) +
        4f * player.Contact.BlockTechnique + 2f * player.Contact.Strength +
        0.015f * player.Physical.MassKilograms - 0.02f * player.DepthOrder;

    private static float RusherScore(RosterPlayerDefinition player) =>
        RoleBonus(player, PositionRole.End, PositionRole.DefensiveTackle, PositionRole.Linebacker,
            PositionRole.Cornerback) +
        2.4f * player.Physical.MaxSprintSpeedMetersPerSecond + 4f * player.Contact.ShedTechnique +
        2f * player.Contact.TackleTechnique - 0.02f * player.DepthOrder;

    private static float ViceScore(RosterPlayerDefinition player) =>
        RoleBonus(player, PositionRole.Cornerback, PositionRole.Safety, PositionRole.Linebacker) +
        1.6f * player.Physical.MaxSprintSpeedMetersPerSecond + 3f * player.Contact.TackleTechnique -
        0.02f * player.DepthOrder;

    private static float ReturnerScore(RosterPlayerDefinition player) =>
        RoleBonus(player, PositionRole.Receiver, PositionRole.RunningBack, PositionRole.Cornerback) +
        5f * player.Catch.Hands + 3f * player.Catch.Tracking + 2f * player.Intelligence.Vision +
        1.2f * player.Physical.MaxSprintSpeedMetersPerSecond - 0.02f * player.DepthOrder;

    private static float RoleBonus(RosterPlayerDefinition player, params PositionRole[] roles)
    {
        foreach (PositionRole role in roles)
        {
            if (player.PrimaryRole == role)
            {
                return 6;
            }
        }

        return 0;
    }

    private static int Best(TeamDefinition team, bool[] used, Func<RosterPlayerDefinition, float> score)
    {
        int best = -1;
        float bestScore = float.NegativeInfinity;
        for (int index = 0; index < team.Roster.Length; index++)
        {
            if (used[index])
            {
                continue;
            }

            RosterPlayerDefinition candidate = team.Roster[index];
            float candidateScore = score(candidate);
            if (best < 0 || candidateScore > bestScore ||
                candidateScore == bestScore && candidate.PlayerId.Value < team.Roster[best].PlayerId.Value)
            {
                best = index;
                bestScore = candidateScore;
            }
        }

        if (best < 0)
        {
            throw new ArgumentException("A team roster does not contain enough players for a live kick unit.");
        }

        used[best] = true;
        return best;
    }

    private void AddActor(List<LiveActor> actors, TeamDefinition team, bool kickingTeam, LiveRole role,
        int rosterIndex, Vector2 position, float lane)
    {
        RosterPlayerDefinition player = team.Roster[rosterIndex];
        float side = _start.KickingAttackSign;
        // Place-kick linemen stand in tight splits, so their stance varies far less than a kick unit's.
        float jitter = (Unit(ref _random) - 0.5f) * (IsPlaceRole(role) ? 0.15f : 1.2f) * side;
        float speedScale = 0.96f + 0.08f * Unit(ref _random);
        float releaseJitter = Unit(ref _random);
        float y = role == LiveRole.PuntPunter ? 0f : Skilled && role == LiveRole.KickoffKicker ? position.Y * side :
            Math.Clamp(position.Y * side + jitter, -Sideline + 0.8f, Sideline - 0.8f);
        var spot = new Vector3(Math.Clamp(position.X, -EndLine + 0.05f, EndLine - 0.05f), y, 0);
        int selectionOrder = actors.Count;
        int releaseTick = role switch
        {
            LiveRole.KickoffCoverage or LiveRole.KickoffSafety =>
                _launchTick + 18 + selectionOrder % 5 * 4 + (int)(releaseJitter * 11),
            LiveRole.PuntGunner => Skilled ? GunnerReleaseTick + (int)(releaseJitter * 24) : _launchTick + 5 + (int)(releaseJitter * 9),
            LiveRole.PuntCoverage or LiveRole.PuntSafety => _launchTick + 18 + (int)(releaseJitter * 15),
            LiveRole.OnsideReceiver =>
                _launchTick + OnsideReceiverReadTicks + (int)(releaseJitter * OnsideReceiverReadJitterTicks),
            LiveRole.PuntProtection or LiveRole.PuntProtector or LiveRole.PuntRusher => 1,
            LiveRole.PlaceProtection or LiveRole.PlaceRusher or LiveRole.PlaceContain => 1,
            LiveRole.PlaceSnapper => 6,
            _ => 0
        };
        bool kicker = role is LiveRole.KickoffKicker or LiveRole.PuntPunter or LiveRole.PlaceKicker or LiveRole.PlaceHolder;
        float roleScale = role is LiveRole.KickoffReturner or LiveRole.PuntReturner or LiveRole.PuntRusher ? 1.02f : 1f;
        if (kicker)
        {
            roleScale = 0.92f;
        }

        actors.Add(new LiveActor
        {
            OriginalPlayerId = player.PlayerId.Value,
            KickingTeam = kickingTeam,
            Role = role,
            Position = spot,
            MaxSpeed = player.Physical.MaxSpeedMetersPerSecond * speedScale * roleScale,
            SprintSpeed = player.Physical.MaxSprintSpeedMetersPerSecond * speedScale * roleScale,
            Acceleration = player.Physical.AccelerationMetersPerSecondSquared,
            TackleTechnique = player.Contact.TackleTechnique,
            TackleReach = player.Contact.TackleReachMeters,
            Mass = player.Physical.MassKilograms,
            BlockTechnique = player.Contact.BlockTechnique,
            CollisionRadius = player.Contact.CollisionRadiusMeters,
            ShedTechnique = player.Contact.ShedTechnique,
            Balance = player.Contact.Balance,
            CatchReach = player.Catch.ReachMeters,
            Hands = player.Catch.Hands,
            Physical = player.Physical,
            Contact = player.Contact,
            Mind = player.Intelligence,
            Lane = y,
            Anchor = new Vector2(spot.X, y),
            Heading = kickingTeam ? HeadingForDirection(_start.KickingAttackSign) :
                HeadingForDirection(-_start.KickingAttackSign),
            ReleaseTick = releaseTick,
            IsSafety = role is LiveRole.KickoffSafety or LiveRole.PuntSafety,
            SelectionOrder = selectionOrder
        });
    }

    private static int CompareActorOrder(LiveActor left, LiveActor right)
    {
        int compare = left.OriginalPlayerId.CompareTo(right.OriginalPlayerId);
        if (compare != 0)
        {
            return compare;
        }

        compare = left.TeamId.CompareTo(right.TeamId);
        return compare != 0 ? compare : left.SelectionOrder.CompareTo(right.SelectionOrder);
    }

    private void AssignIdentities(List<LiveActor> actors)
    {
        int nextId = 1;
        foreach (LiveActor actor in actors)
        {
            nextId = Math.Max(nextId, actor.OriginalPlayerId + 1);
        }

        int lastPlayerId = 0;
        for (int index = 0; index < actors.Count; index++)
        {
            LiveActor actor = actors[index];
            actor.EntityId = index + 1;
            actor.PlayerId = actor.OriginalPlayerId > lastPlayerId ? actor.OriginalPlayerId : nextId++;
            lastPlayerId = actor.PlayerId;
            actor.TeamId = actor.KickingTeam == (_start.KickingTeam == TeamSide.Home) ? 1 : 2;
        }
    }

    private int FindRole(params LiveRole[] roles)
    {
        for (int index = 0; index < _actors.Length; index++)
        {
            foreach (LiveRole role in roles)
            {
                if (_actors[index].Role == role)
                {
                    return index;
                }
            }
        }

        return -1;
    }

    private int FindActor(PlayerId playerId)
    {
        for (int index = 0; index < _actors.Length; index++)
        {
            if (_actors[index].PlayerId == playerId.Value)
            {
                return index;
            }
        }

        return -1;
    }

    private void ComputeLaunch()
    {
        RosterPlayerDefinition kicker = _kickerIndex >= 0 ? _start.KickingTeamDefinition.Roster[
            FindRosterPlayer(_start.KickingTeamDefinition, _actors[_kickerIndex].OriginalPlayerId)] :
            _start.KickingTeamDefinition.Roster[0];
        if (_punterIndex >= 0)
        {
            kicker = _start.KickingTeamDefinition.Roster[
                FindRosterPlayer(_start.KickingTeamDefinition, _actors[_punterIndex].OriginalPlayerId)];
        }

        KickerAttributes attributes = kicker.Kicker ??
            (_start.Kind == KickKind.Punt ? KickerAttributes.PunterReference : KickerAttributes.Reference);
        attributes = Hurried(attributes);
        (float maxSpeed, float aimScale) = _start.Kind switch
        {
            KickKind.Kickoff => (22f + 14f * attributes.LegStrength, 0.65f),
            // The live onside must clear the receiving hands unit at ten yards; the aggregate
            // resolver keeps its own calibrated, shorter onside profile.
            KickKind.OnsideKick => (13f + 12f * attributes.LegStrength, 0.75f),
            _ => (20f + 14f * attributes.LegStrength, 0.85f)
        };
        float inconsistency = 1 - attributes.Consistency;
        float inaccuracy = 1 - attributes.Accuracy;
        float power = _start.Intent.Power;
        float speed = Math.Clamp(
            (maxSpeed + 0.5f * (attributes.Technique - 0.8f) +
                (0.25f + 1.8f * inconsistency) * Normal(ref _random)) * power,
            0, MaximumLaunchSpeedMetersPerSecond);
        float aim = _start.Intent.AimOffsetRadians +
            aimScale * (0.022f + 0.12f * inaccuracy + 0.05f * inconsistency) * Normal(ref _random);
        float elevationError = (0.018f + 0.10f * (1 - attributes.Technique) + 0.065f * inaccuracy +
            0.05f * inconsistency) * Normal(ref _random);
        float strikeLift = 0.08f * (attributes.Technique - 0.8f);
        float elevation = Math.Clamp(_start.Intent.ElevationRadians + strikeLift + elevationError * aimScale,
            0, _start.Kind == KickKind.OnsideKick ? 0.30f : MathF.PI / 2);

        float horizontal = speed * MathF.Cos(elevation);
        float vertical = speed * MathF.Sin(elevation);
        var direction = new Vector2(_start.KickingAttackSign * MathF.Cos(aim), _start.KickingAttackSign * MathF.Sin(aim));
        _launchSpeed = speed;
        _launchAngle = elevation;
        _launchVelocity = new Vector3(direction.X * horizontal, direction.Y * horizontal, vertical);
        var origin = new Vector3(_start.KickSpotX, 0, _launchHeight);
        (_predictedLanding, _predictedHangTime, _) = PredictFlight(origin, _launchVelocity);
        _landingSpot = new Vector3(_predictedLanding.X, _predictedLanding.Y, BallRadiusMeters);
    }

    private static (Vector2 Landing, float HangTime, float MaximumHeight) PredictFlight(
        Vector3 origin, Vector3 velocity)
    {
        Vector3 position = origin;
        Vector3 currentVelocity = velocity;
        float maximumHeight = origin.Z;
        for (int step = 0; step < MaximumPredictionSubsteps; step++)
        {
            Vector3 nextVelocity = currentVelocity + BallAcceleration(currentVelocity) * FlightSubstepSeconds;
            Vector3 next = position + nextVelocity * FlightSubstepSeconds;
            maximumHeight = MathF.Max(maximumHeight, next.Z);
            if (next.Z <= BallRadiusMeters && nextVelocity.Z < 0)
            {
                float denominator = position.Z - next.Z;
                float fraction = denominator > 0.0001f
                    ? Math.Clamp((position.Z - BallRadiusMeters) / denominator, 0, 1)
                    : 1;
                Vector3 contact = Vector3.Lerp(position, next, fraction);
                return (new Vector2(contact.X, contact.Y), (step + 1) * FlightSubstepSeconds, maximumHeight);
            }

            if (MathF.Abs(next.X) >= EndLine || MathF.Abs(next.Y) >= Sideline)
            {
                return (new Vector2(next.X, next.Y), (step + 1) * FlightSubstepSeconds, maximumHeight);
            }

            position = next;
            currentVelocity = nextVelocity;
        }

        return (new Vector2(position.X, position.Y), MaximumPredictionSubsteps * FlightSubstepSeconds, maximumHeight);
    }

    private static Vector3 BallAcceleration(Vector3 velocity)
    {
        float speed = velocity.Length();
        return new Vector3(0, 0, -GravityMetersPerSecondSquared) - QuadraticDrag * speed * velocity;
    }

    private static int FindRosterPlayer(TeamDefinition team, int playerId)
    {
        for (int index = 0; index < team.Roster.Length; index++)
        {
            if (team.Roster[index].PlayerId.Value == playerId)
            {
                return index;
            }
        }

        return 0;
    }

    private void UpdateSetupBall()
    {
        if (_start.Kind == KickKind.Punt && Skilled)
        {
            AdvancePuntOperation();
            return;
        }

        if (_start.Kind != KickKind.Punt || _elapsedTicks > PuntSnapTicks)
        {
            _ballVelocity = Vector3.Zero;
            _ballPosition = _start.Kind == KickKind.Punt
                ? new Vector3(_start.KickSpotX, 0, 1.05f)
                : new Vector3(_start.KickSpotX, 0, _launchHeight);
            return;
        }

        float fraction = Math.Clamp(_elapsedTicks / (float)PuntSnapTicks, 0, 1);
        float x = _start.LineOfScrimmageX + (_start.KickSpotX - _start.LineOfScrimmageX) * fraction;
        var next = new Vector3(x, 0, 0.9f);
        _ballVelocity = (next - _ballPosition) / TickSeconds;
        _ballPosition = next;
    }

    private void MoveActorsInSetup()
    {
        if (_start.Kind == KickKind.OnsideKick)
        {
            MoveOnsideSetup();
            return;
        }

        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (_start.Kind == KickKind.Kickoff && actor.Role != LiveRole.KickoffKicker ||
                Skilled && actor.Role == LiveRole.PuntPunter)
            {
                continue;
            }

            if (Skilled && actor.Role == LiveRole.KickoffKicker)
            {
                MoveKickoffApproach(actor);
                continue;
            }

            if (_hasCommand && index == _controlledIndex && actor.Role is not (LiveRole.KickoffKicker or LiveRole.PuntPunter))
            {
                MoveControlled(actor);
                ApplyControlledContact(actor);
                continue;
            }

            Vector2 target;
            if (actor.Role is LiveRole.KickoffKicker or LiveRole.PuntPunter)
            {
                target = new Vector2(_start.KickSpotX, 0);
            }
            else if (actor.Role is LiveRole.PuntProtection or LiveRole.PuntProtector)
            {
                target = NearestOpponentPosition(actor, LiveRole.PuntRusher, 18f, out bool found);
                if (!found)
                {
                    target = actor.Anchor;
                }
            }
            else if (actor.Role == LiveRole.PuntRusher)
            {
                target = new Vector2(_start.KickSpotX, 0);
                if (Skilled && _elapsedTicks < PuntDropTick && Vector2.Distance(Ground(actor), target) < 4f)
                {
                    // There before the kick: the man and not the spot.
                    target = Ground(_actors[_punterIndex]);
                }
            }
            else if (Skilled && actor.Role == LiveRole.PuntGunner && _elapsedTicks >= actor.ReleaseTick)
            {
                // Off the jam and gone, down his own lane until he can see where it is going.
                SteerDirection(actor, new Vector2(_start.KickingAttackSign, 0), actor.SprintSpeed);
                continue;
            }
            else
            {
                target = actor.Anchor;
            }

            float speed = actor.Role == LiveRole.PuntRusher
                ? actor.SprintSpeed
                : actor.MaxSpeed;
            Steer(actor, target, speed, braking: false);
        }
    }

    private void MoveActorsInFlight()
    {
        if (_start.Kind == KickKind.Kickoff)
        {
            MoveDynamicKickoff();
            return;
        }

        if (_start.Kind == KickKind.OnsideKick)
        {
            MoveOnsideUnits();
            return;
        }

        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (actor.Role == LiveRole.PuntPunter && _elapsedTicks - _launchTick <= 18)
            {
                // Finish the kicking stride before turning toward the coverage landmark.
                SteerDirection(actor, new Vector2(_start.KickingAttackSign, 0), actor.MaxSpeed * 0.45f);
                continue;
            }

            if (HasMovementControl(index))
            {
                MoveControlled(actor);
                ApplyControlledContact(actor);
                continue;
            }

            if (Skilled && IsReturner(actor))
            {
                MoveReturnerUnderKick(actor);
                continue;
            }

            Vector2 target;
            float speed;
            if (Skilled && _touched && !_ballInFlight && actor.EngagedWith < 0 && Vector2.Distance(Ground(actor), XY(_ballPosition)) < 9f)
            {
                target = XY(_ballPosition + _ballVelocity * 0.1f);
                speed = actor.SprintSpeed;
            }
            else if (IsReturner(actor))
            {
                target = CatchTarget(actor);
                speed = actor.SprintSpeed;
            }
            else if (IsKickingCoverage(actor))
            {
                target = actor.IsSafety ? ContainTarget(actor) : CoverageTarget(actor);
                speed = _elapsedTicks >= actor.ReleaseTick ? actor.SprintSpeed : actor.MaxSpeed;
            }
            else if (actor.Role is LiveRole.KickoffKicker or LiveRole.PuntPunter)
            {
                target = ContainTarget(actor);
                speed = actor.SprintSpeed;
            }
            else if (IsReceivingBlocker(actor))
            {
                target = BlockerTarget(actor);
                speed = actor.SprintSpeed;
            }
            else if (actor.Role is LiveRole.PuntProtection or LiveRole.PuntProtector)
            {
                target = _elapsedTicks >= actor.ReleaseTick ? CoverageTarget(actor) : actor.Anchor;
                speed = actor.MaxSpeed;
            }
            else
            {
                target = actor.Anchor;
                speed = actor.MaxSpeed;
            }

            Steer(actor, target, speed, braking: false);
        }
    }

    private void MoveActorsInReturn()
    {
        if (_start.Kind == KickKind.Kickoff)
        {
            MoveDynamicKickoff();
            return;
        }

        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (index == _carrierIndex)
            {
                if (_hasCommand && index == _controlledIndex)
                {
                    MoveControlled(actor);
                    ApplyControlledContact(actor);
                }
                else
                {
                    MoveAiCarrier(actor);
                }

                continue;
            }

            if (_hasCommand && index == _controlledIndex)
            {
                MoveControlled(actor);
                ApplyControlledContact(actor);
                continue;
            }

            if (actor.KickingTeam)
            {
                LiveActor carrier = _actors[_carrierIndex];
                Vector2 runner = Ground(carrier);
                Vector2 velocity = XY(carrier.Velocity);
                float depth = (runner.X - actor.Position.X) * _start.KickingAttackSign;
                bool deeperAssignment = actor.IsSafety ||
                    actor.Role is LiveRole.PuntPunter or LiveRole.PuntProtector or LiveRole.PuntProtection;
                if (deeperAssignment && depth > 6f)
                {
                    Steer(actor, ContainTarget(actor), actor.SprintSpeed, braking: false);
                }
                else if (!Skilled && depth > 0f && Vector2.DistanceSquared(runner, Ground(actor)) > 12f * 12f)
                {
                    // Keep the lane while there is still room to close. Switch to the runner once the play
                    // is within tackling range or the carrier has gone past this defender.
                    Vector2 lane = runner + velocity * 0.22f;
                    lane.Y += Math.Clamp(actor.Lane - runner.Y, -8f, 8f) * 0.35f;
                    Steer(actor, lane, actor.SprintSpeed, braking: false);
                }
                else
                {
                    DriveAtRunner(actor, runner, velocity);
                }
            }
            else
            {
                Steer(actor, BlockerTarget(actor), actor.SprintSpeed, braking: false);
            }
        }
    }

    private void MoveControlled(LiveActor actor)
    {
        double heading = actor.Heading;
        var direction = new Vector2(_pendingMove.Longitudinal, _pendingMove.Lateral);
        if (direction.LengthSquared() > 1)
        {
            direction = Vector2.Normalize(direction);
        }

        SteerDirection(actor, direction, _pendingMove.Sprint ? actor.SprintSpeed : actor.MaxSpeed);
        if (_pendingMove.KeepFacing)
        {
            actor.Heading = heading;
        }
    }

    private bool HasMovementControl(int index) => _hasCommand && index == _controlledIndex &&
        !(_phase == KickLivePhase.Flight && IsReturner(_actors[index]) &&
            (Skilled ? !Steers || _signalTick >= 0 : _pendingMove == default && _pendingContact == default));

    private void MoveAiCarrier(LiveActor actor)
    {
        if (_elapsedTicks >= _nextLaneDecisionTick)
        {
            _nextLaneDecisionTick = _elapsedTicks + 14;
            ChooseReturnLane(actor);
        }

        Vector2 target = new(actor.Position.X - _start.KickingAttackSign * 8f, _returnTargetY);
        Steer(actor, target, actor.SprintSpeed * (Skilled ? BallSpeedShare : 1f), braking: false);
    }

    private void ChooseReturnLane(LiveActor carrier)
    {
        float bestScore = float.NegativeInfinity;
        float bestLane = _returnTargetY;
        float currentY = carrier.Position.Y;
        int last = _returnLanePreference is null ? 2 : 3;
        for (int candidate = -2; candidate <= last; candidate++)
        {
            float lane = candidate == 3
                ? _returnLanePreference!.Value
                : Math.Clamp(currentY + candidate * 5f, -Sideline + 2.2f, Sideline - 2.2f);
            var point = new Vector2(carrier.Position.X - _start.KickingAttackSign * 8f, lane);
            float space = NearestKickingDistance(point);
            float score = space - MathF.Abs(lane - currentY) * 0.25f;
            if (candidate == 0)
            {
                score += 0.6f;
            }

            if (_returnLanePreference is { } preferred)
            {
                // The called direction is a preference, not a script: a closed lane can still force a cut.
                score -= MathF.Abs(lane - preferred) * 0.9f;
            }

            if (score > bestScore)
            {
                bestScore = score;
                bestLane = lane;
            }
        }

        _returnTargetY = bestLane;
    }

    private float NearestKickingDistance(Vector2 point)
    {
        float nearest = 24f;
        foreach (LiveActor actor in _actors)
        {
            if (!actor.KickingTeam || actor.EngagedWith >= 0)
            {
                continue;
            }

            float distance = Vector2.Distance(point, new Vector2(actor.Position.X, actor.Position.Y));
            if (distance < nearest)
            {
                nearest = distance;
            }
        }

        return nearest;
    }

    private Vector2 CoverageTarget(LiveActor actor)
    {
        if (Skilled)
        {
            return CoverUnderKick(actor);
        }

        Vector2 ball = new(_ballPosition.X, _ballPosition.Y);
        float lane = Math.Clamp(actor.Lane, -Sideline + 2f, Sideline - 2f);
        if (Vector2.Distance(ball, new Vector2(actor.Position.X, actor.Position.Y)) < 7f)
        {
            return ball;
        }

        return new Vector2(_ballPosition.X, lane);
    }

    private Vector2 ContainTarget(LiveActor actor)
    {
        Vector2 carrier = _carrierIndex >= 0
            ? new Vector2(_actors[_carrierIndex].Position.X, _actors[_carrierIndex].Position.Y)
            : Skilled && _ballInFlight ? XY(_fieldingSpot) : new Vector2(_ballPosition.X, _ballPosition.Y);
        float lateral = Math.Clamp(actor.Lane * 0.35f, -6f, 6f);
        return new Vector2(carrier.X - _start.KickingAttackSign * 9f, carrier.Y + lateral);
    }

    private Vector2 CatchTarget(LiveActor actor)
    {
        Vector2 landing = _predictedLanding;
        if (_phase == KickLivePhase.Flight && !_ballInFlight)
        {
            landing = XY(_ballPosition + _ballVelocity * 0.20f);
        }
        else if (_ballInFlight && _ballPosition.Z < 1.5f && _ballVelocity.Z < 0)
        {
            landing = new Vector2(_ballPosition.X, _ballPosition.Y);
        }

        // Returners do not retreat into their own end zone for a kick that will be a touchback.
        landing.X = _start.KickingAttackSign > 0
            ? MathF.Min(landing.X, Goal - 0.4f)
            : MathF.Max(landing.X, -Goal + 0.4f);
        landing.Y = Math.Clamp(landing.Y, -Sideline + 1.6f, Sideline - 1.6f);
        return landing;
    }

    /// <summary>
    /// A returner settling under a kick in the air faces the incoming ball, not the direction he drifts to get
    /// under it; steering alone points the heading along the velocity, which leaves a sideways catch. While the
    /// ball is in the air his turn is rate limited from the previous tick, so the published heading never snaps
    /// as he starts, stops or squares up.
    /// </summary>
    private void FaceIncomingKick(double previousHeading)
    {
        if (Skilled && _carrierIndex >= 0 && _carrierIndex == _returnerIndex && _phase == KickLivePhase.Return && !_move.IsActive)
        {
            // Caught with his back to where he is going: he comes round with his first steps.
            LiveActor runner = _actors[_carrierIndex];
            runner.Heading = Toward(runner.Heading);
            return;
        }

        if (_returnerIndex < 0 || _carrierIndex >= 0 || !_ballInFlight || _phase != KickLivePhase.Flight)
        {
            return;
        }

        LiveActor returner = _actors[_returnerIndex];
        Vector2 position = Ground(returner);
        double desired = returner.Heading;
        if (Vector2.DistanceSquared(position, Skilled ? XY(_fieldingSpot) : CatchTarget(returner)) <= ReturnerSettleMeters * ReturnerSettleMeters)
        {
            // Look at the ball while it is upfield; once it is nearly overhead, face back along its flight.
            Vector2 toBall = XY(_ballPosition) - position;
            Vector2 incoming = toBall.LengthSquared() > 4f ? toBall : -XY(_ballVelocity);
            // One kicked over his head he goes back for with his back to it, and looks over his shoulder.
            var facing = new Vector2((float)Math.Cos(previousHeading), (float)Math.Sin(previousHeading));
            bool turned = Vector2.Dot(facing, incoming) < 0f;
            // Past a certain point there is no time to turn round again and get behind it.
            _chasing = Skilled && turned && _chasing && TicksToBall < 45 ||
                Skilled && Vector2.Dot(XY(returner.Velocity), incoming) < -(turned ? 0.8f : ReturnerChaseMetersPerSecond) * incoming.Length();
            if (!_chasing && incoming.LengthSquared() > 0.0001f)
            {
                desired = Math.Atan2(incoming.Y, incoming.X);
            }
        }

        returner.Heading = Toward(desired);

        double Toward(double heading) => NormalizeHeading(previousHeading + Math.Clamp(NormalizeHeading(heading - previousHeading),
            -ReturnerTurnRadiansPerTick, ReturnerTurnRadiansPerTick));
    }

    private Vector2 BlockerTarget(LiveActor actor)
    {
        int target = NearestOpponent(actor, 16f);
        if (target >= 0)
        {
            return new Vector2(_actors[target].Position.X, _actors[target].Position.Y);
        }

        Vector2 focus = _carrierIndex >= 0
            ? new Vector2(_actors[_carrierIndex].Position.X, _actors[_carrierIndex].Position.Y)
            : new Vector2(_ballPosition.X, _ballPosition.Y);
        float lane = _returnLanePreference is { } preferred
            ? actor.Lane * 0.6f + preferred * 0.4f
            : actor.Lane;
        return new Vector2(focus.X - _start.KickingAttackSign * 3f, lane);
    }

    private Vector2 NearestOpponentPosition(LiveActor actor, LiveRole role, float radius, out bool found)
    {
        float bestDistance = radius * radius;
        Vector2 best = actor.Anchor;
        found = false;
        foreach (LiveActor other in _actors)
        {
            if (other.Role != role || other.KickingTeam == actor.KickingTeam)
            {
                continue;
            }

            float distance = Vector2.DistanceSquared(
                new Vector2(actor.Position.X, actor.Position.Y),
                new Vector2(other.Position.X, other.Position.Y));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = new Vector2(other.Position.X, other.Position.Y);
                found = true;
            }
        }

        return best;
    }

    private int NearestOpponent(LiveActor actor, float radius)
    {
        int best = -1;
        float bestDistance = radius * radius;
        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor other = _actors[index];
            if (other.KickingTeam == actor.KickingTeam || other.EngagedWith >= 0)
            {
                continue;
            }

            float distance = Vector2.DistanceSquared(
                new Vector2(actor.Position.X, actor.Position.Y),
                new Vector2(other.Position.X, other.Position.Y));
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = index;
            }
        }

        return best;
    }

    private void Steer(LiveActor actor, Vector2 target, float speed, bool braking)
    {
        var position = new Vector2(actor.Position.X, actor.Position.Y);
        Vector2 offset = target - position;
        float length = offset.Length();
        if (length <= 0.4f)
        {
            SteerDirection(actor, Vector2.Zero, 0, braking: true);
            return;
        }

        Vector2 direction = offset / length;
        float arrival = Math.Clamp(length / 3.5f, 0.2f, 1f);
        SteerDirection(actor, direction, speed * arrival, braking || length < 2.5f);
    }

    private void SteerDirection(LiveActor actor, Vector2 direction, float speed, bool braking = false)
    {
        if (actor.EngagedWith >= 0)
        {
            speed *= IsPlaceKick ? PlaceEngagedSpeedScale : 0.48f;
        }

        if (_elapsedTicks < actor.StumbleUntilTick)
        {
            speed *= 0.35f;
        }

        if (IsPlaceKick && IsJumping(actor))
        {
            // A committed block jump gives up ground progress.
            speed *= 0.3f;
        }

        if (direction.LengthSquared() > 1)
        {
            direction = Vector2.Normalize(direction);
        }

        var current = new Vector2(actor.Velocity.X, actor.Velocity.Y);
        Vector2 desired = direction * speed;
        Vector2 change = desired - current;
        float acceleration = braking || speed == 0
            ? MathF.Max(actor.Acceleration, 7f) * 1.4f
            : actor.Acceleration;
        float maximumChange = acceleration * TickSeconds;
        if (change.Length() > maximumChange)
        {
            change = Vector2.Normalize(change) * maximumChange;
        }

        current += change;
        actor.Velocity = new Vector3(current.X, current.Y, 0);
        if (FollowsThrough(actor))
        {
            actor.Heading = HeadingForDirection(_start.KickingAttackSign);
        }
        else if (actor.Velocity.LengthSquared() > 0.01f)
        {
            actor.Heading = NormalizeHeading(Math.Atan2(actor.Velocity.Y, actor.Velocity.X));
        }

        actor.Position += actor.Velocity * TickSeconds;
        actor.Position = new Vector3(
            Math.Clamp(actor.Position.X, -EndLine + 0.03f, EndLine - 0.03f),
            Math.Clamp(actor.Position.Y, -Sideline + 0.03f, Sideline - 0.03f), 0);
    }

    private void UpdateEngagements()
    {
        if (_start.Kind == KickKind.Kickoff && _kickoffReleasedTick < 0 ||
            _start.Kind == KickKind.OnsideKick && _elapsedTicks <= _launchTick)
        {
            return;
        }

        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (actor.EngagedWith >= 0)
            {
                if (actor.InitiatedBlock)
                {
                    SustainBlock(index);
                }

                continue;
            }

            if (!IsBlockerRole(actor.Role) ||
                (_start.Kind != KickKind.Kickoff && _elapsedTicks < actor.ReleaseTick) ||
                _elapsedTicks == _kickoffReleasedTick ||
                _elapsedTicks < actor.EngageImmuneUntilTick)
            {
                continue;
            }

            int target = _start.Kind == KickKind.Kickoff
                ? actor.KickoffAssignment
                : NearestOpponent(actor, EngagementRadiusMeters);
            if (target >= 0)
            {
                TryStartBlock(index, target);
            }
        }

        if (_start.Kind is KickKind.Kickoff or KickKind.OnsideKick)
        {
            SeparateKickoffActors();
        }
        else if (Skilled)
        {
            KeepOffSpecialists();
        }
    }

    private void TryStartBlock(int blockerIndex, int opponentIndex)
    {
        LiveActor blocker = _actors[blockerIndex];
        LiveActor opponent = _actors[opponentIndex];
        if (blocker.EngagedWith >= 0 || opponent.EngagedWith >= 0 || blocker.KickingTeam == opponent.KickingTeam ||
            _elapsedTicks < opponent.EngageImmuneUntilTick || _elapsedTicks < blocker.EngageImmuneUntilTick ||
            blocker.ReleasedOpponent == opponentIndex || opponentIndex == _carrierIndex)
        {
            return;
        }

        Vector2 offset = Ground(opponent) - Ground(blocker);
        float reach = blocker.CollisionRadius + opponent.CollisionRadius + 0.50f;
        if (offset.LengthSquared() > reach * reach ||
            _start.Kind == KickKind.Kickoff && offset.X * _start.KickingAttackSign > 0.42f)
        {
            return;
        }

        // Contact from clearly behind the opponent's shoulders is not a block opportunity.
        var opponentFacing = new Vector2((float)Math.Cos(opponent.Heading), (float)Math.Sin(opponent.Heading));
        if (offset.LengthSquared() > 0.01f && Vector2.Dot(Vector2.Normalize(offset), opponentFacing) > 0.64f)
        {
            return;
        }

        blocker.EngagedWith = opponentIndex;
        blocker.InitiatedBlock = true;
        blocker.EngagementStartTick = _elapsedTicks;
        blocker.BlockLeverage = EngagementLeverage.Neutral;
        opponent.EngagedWith = blockerIndex;
        SustainBlock(blockerIndex);
    }

    private void SustainBlock(int blockerIndex)
    {
        LiveActor blocker = _actors[blockerIndex];
        int opponentIndex = blocker.EngagedWith;
        LiveActor opponent = _actors[opponentIndex];
        Vector2 offset = Ground(opponent) - Ground(blocker);
        float distance = offset.Length();
        int age = _elapsedTicks - blocker.EngagementStartTick;
        float technique = blocker.BlockTechnique - opponent.ShedTechnique;
        float power = technique + (blocker.Mass - opponent.Mass) * 0.007f;
        if (_start.Kind == KickKind.Kickoff)
        {
            power += -offset.X * _start.KickingAttackSign * 0.28f -
                MathF.Abs(offset.Y) * 0.16f;
        }

        blocker.BlockLeverage = power > 0.15f ? EngagementLeverage.BlockerAdvantage :
            power < -0.14f ? EngagementLeverage.DefenderAdvantage : EngagementLeverage.Neutral;
        bool shed = IsPlaceKick
            ? PlaceShed(age, power)
            : age >= 14 && age % 7 == 0 && Unit(ref _random) < Math.Clamp((Skilled ? 0.36f : 0.24f) - power * 0.58f, 0.05f, 0.68f);
        if (shed || distance > EngagementBreakMeters || age >= (IsPlaceKick ? PlaceEngagementTicks : Skilled ? 52 : 69) ||
            _start.Kind == KickKind.Kickoff && offset.X * _start.KickingAttackSign > 0.86f)
        {
            ReleaseAt(blockerIndex);
            opponent.EngageImmuneUntilTick = _elapsedTicks + 16;
            blocker.EngageImmuneUntilTick = _elapsedTicks + 9;
            return;
        }

        if (distance > 0.05f)
        {
            Vector2 axis = offset / distance;
            float closing = Vector2.Dot(XY(blocker.Velocity - opponent.Velocity), axis);
            if (closing > 0)
            {
                // Share only the normal component of the collision. Both players can drive or slide laterally.
                float share = opponent.Mass / (blocker.Mass + opponent.Mass);
                Vector2 impulse = axis * (closing * 0.72f);
                blocker.Velocity -= new Vector3(impulse * share, 0);
                opponent.Velocity += new Vector3(impulse * (1 - share), 0);
            }
        }
    }

    private void SeparateKickoffActors()
    {
        for (int i = 0; i < _actors.Length; i++)
        {
            LiveActor player = _actors[i];
            for (int j = i + 1; j < _actors.Length; j++)
            {
                LiveActor other = _actors[j];
                float bodySpace = player.CollisionRadius + other.CollisionRadius;
                Vector2 offset = Ground(other) - Ground(player);
                float squared = offset.LengthSquared();
                if (squared >= bodySpace * bodySpace)
                {
                    continue;
                }

                float distance = MathF.Sqrt(squared);
                Vector2 normal = distance > 0.001f ? offset / distance : Vector2.UnitY * _start.KickingAttackSign;
                Vector3 correction = new(normal * MathF.Min(bodySpace - distance, 0.21f), 0);
                float share = other.Mass / (player.Mass + other.Mass);
                player.Position -= correction * share;
                other.Position += correction * (1 - share);
            }
        }
    }

    private void ReleaseAt(int index)
    {
        LiveActor actor = _actors[index];
        int partnerIndex = actor.EngagedWith;
        if (partnerIndex < 0)
        {
            return;
        }

        LiveActor partner = _actors[partnerIndex];
        if (_start.Kind == KickKind.Kickoff)
        {
            LiveActor blocker = actor.InitiatedBlock ? actor : partner;
            blocker.ReleasedOpponent = actor.InitiatedBlock ? partnerIndex : index;
        }

        actor.EngagedWith = -1;
        actor.InitiatedBlock = false;
        if (partner.EngagedWith == index)
        {
            partner.EngagedWith = -1;
            partner.InitiatedBlock = false;
        }
    }

    private void CheckPuntBlock()
    {
        if (_start.Kind != KickKind.Punt || _elapsedTicks < (Skilled ? PuntSnapFlightTicks : PuntSnapTicks) || _elapsedTicks >= _launchTick)
        {
            return;
        }

        LiveActor punter = _actors[_punterIndex];
        foreach (LiveActor actor in _actors)
        {
            if (actor.Role != LiveRole.PuntRusher || actor.EngagedWith >= 0)
            {
                continue;
            }

            float distance = Vector2.Distance(
                new Vector2(actor.Position.X, actor.Position.Y),
                new Vector2(punter.Position.X, punter.Position.Y));
            if (Skilled && _elapsedTicks < PuntDropTick)
            {
                if (distance <= PunterTackleMeters && TacklePunter(actor))
                {
                    return;
                }

                continue;
            }

            if (distance <= PuntBlockRadiusMeters)
            {
                if (Skilled && BlockPunt(actor))
                {
                    return;
                }

                _ballPosition = new Vector3(punter.Position.X, punter.Position.Y, 1.05f);
                _ballVelocity = Vector3.Zero;
                _ballInFlight = false;
                _landingSpot = _ballPosition;
                _hangTimeSeconds = _elapsedTicks / (float)TickRateHz;
                Finish(KickResultKind.Blocked, punter.Position.X, carrier: false);
                return;
            }
        }
    }

    private void LaunchBall()
    {
        _ballPosition = new Vector3(_start.KickSpotX, 0, _launchHeight);
        _ballVelocity = _launchVelocity;
        _ballInFlight = true;
        _phase = KickLivePhase.Flight;
        _observedMaxHeight = _launchHeight;
        _landingSpot = new Vector3(_predictedLanding.X, _predictedLanding.Y, BallRadiusMeters);
        _hangTimeSeconds = _predictedHangTime;
        if (Skilled)
        {
            JudgeKick();
        }
    }

    private void AdvanceBall()
    {
        if (!_ballInFlight)
        {
            AdvanceLooseBall();
            return;
        }

        for (int substep = 0; substep < FlightSubsteps && _phase == KickLivePhase.Flight && _ballInFlight; substep++)
        {
            if (_start.Kind == KickKind.OnsideKick && _ballPosition.Z <= OnsideFieldingHeightMeters &&
                TryFieldOnsideLooseBall())
            {
                return;
            }

            Vector3 previous = _ballPosition;
            Vector3 velocity = _ballVelocity + BallAcceleration(_ballVelocity) * FlightSubstepSeconds;
            Vector3 next = previous + velocity * FlightSubstepSeconds;
            _observedMaxHeight = MathF.Max(_observedMaxHeight, next.Z);
            if (_start.Kind == KickKind.OnsideKick &&
                OnsideTravelMeters(next.X) >= OnsideRestrainingLineMeters - 0.0001f)
            {
                _onsideCrossedRestrainingLine = true;
            }

            if (!_crossedGoalInFlight &&
                (previous.X - _start.KickingAttackSign * Goal) * _start.KickingAttackSign < 0 &&
                (next.X - _start.KickingAttackSign * Goal) * _start.KickingAttackSign >= 0)
            {
                _crossedGoalInFlight = true;
            }

            int catchIndex = FindCatch(previous, next);
            if (catchIndex >= 0)
            {
                _ballPosition = next;
                _ballVelocity = velocity;
                CatchBall(catchIndex);
                return;
            }

            if (MathF.Abs(next.Y) >= Sideline || MathF.Abs(next.X) >= EndLine)
            {
                Vector3 contact = ClipToBoundary(previous, next);
                _ballPosition = contact;
                _ballVelocity = Vector3.Zero;
                _ballInFlight = false;
                _landingSpot = contact;
                _hangTimeSeconds = MathF.Max(0, (_elapsedTicks - _launchTick) / (float)TickRateHz);
                if (_crossedGoalInFlight || contact.X * _start.KickingAttackSign >= Goal)
                {
                    FinishTouchback();
                }
                else
                {
                    Finish(KickResultKind.OutOfBounds, contact.X, carrier: false);
                }

                return;
            }

            if (next.Z <= BallRadiusMeters && velocity.Z < 0)
            {
                float denominator = previous.Z - next.Z;
                float fraction = denominator > 0.0001f
                    ? Math.Clamp((previous.Z - BallRadiusMeters) / denominator, 0, 1)
                    : 1;
                Vector3 contact = Vector3.Lerp(previous, next, fraction);
                contact.Z = BallRadiusMeters;
                OnGroundContact(contact, velocity);
                return;
            }

            _ballPosition = next;
            _ballVelocity = velocity;
        }
    }

    private void OnGroundContact(Vector3 contact, Vector3 velocity)
    {
        if (_start.Kind == KickKind.OnsideKick)
        {
            OnsideGroundContact(contact, velocity);
            return;
        }

        _ballPosition = contact;
        _ballInFlight = false;
        _ballVelocity = new Vector3(velocity.X * 0.62f, velocity.Y * 0.62f, 0);
        if (Skilled)
        {
            Bounce(contact, velocity);
        }

        _looseTicks = 0;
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

        if (_start.Kind == KickKind.Kickoff)
        {
            float ownYards = ScrimmageSpots.OwnYards(contact.X, -_start.KickingAttackSign);
            if (ownYards > _rules.KickoffLandingZoneEndYards)
            {
                Finish(KickResultKind.ShortOfLandingZone,
                    ScrimmageSpots.WorldX(_rules.ShortKickoffSpotYards, -_start.KickingAttackSign),
                    carrier: false);
                return;
            }

            ReleaseKickoffUnits();
        }
    }

    private void AdvanceLooseBall()
    {
        _looseTicks++;
        float speed = new Vector2(_ballVelocity.X, _ballVelocity.Y).Length();
        bool rolls = !Skilled || _start.Kind == KickKind.OnsideKick;
        if (!rolls)
        {
            Vector3 next = StepLooseBall();
            if (LeavesField(next))
            {
                return;
            }

            _ballPosition = next;
        }
        else if (speed > 0)
        {
            float friction = 6.5f * TickSeconds;
            float nextSpeed = MathF.Max(0, speed - friction);
            if (nextSpeed <= 0.02f)
            {
                nextSpeed = 0;
                _ballVelocity = Vector3.Zero;
            }
            else
            {
                Vector2 direction = new Vector2(_ballVelocity.X, _ballVelocity.Y) / speed;
                _ballVelocity = new Vector3(direction.X * nextSpeed, direction.Y * nextSpeed, 0);
            }

            Vector3 next = _ballPosition + _ballVelocity * TickSeconds;
            if (LeavesField(next))
            {
                return;
            }

            _ballPosition = next;
        }

        if (_start.Kind == KickKind.OnsideKick &&
            OnsideTravelMeters(_ballPosition.X) >= OnsideRestrainingLineMeters - 0.0001f)
        {
            _onsideCrossedRestrainingLine = true;
        }

        if (_ballPosition.X * _start.KickingAttackSign >= Goal)
        {
            FinishTouchback();
            return;
        }

        if (TryFieldLooseBall())
        {
            return;
        }

        if (_ballVelocity.LengthSquared() <= 0.0004f && _looseTicks > 90)
        {
            Finish(_puntBlocked ? KickResultKind.Blocked : KickResultKind.Downed, _ballPosition.X, carrier: false);
        }
    }

    private bool LeavesField(Vector3 next)
    {
        if (MathF.Abs(next.Y) < Sideline && MathF.Abs(next.X) < EndLine)
        {
            return false;
        }

        _ballPosition = ClipToBoundary(_ballPosition, next);
        _ballVelocity = Vector3.Zero;
        if (_ballPosition.X * _start.KickingAttackSign >= Goal)
        {
            FinishTouchback();
        }
        else if (_puntBlocked)
        {
            Finish(KickResultKind.Blocked, Math.Clamp(_ballPosition.X, -Goal + 0.5f, Goal - 0.5f), carrier: false);
        }
        else
        {
            if (_firstGroundTick < 0)
            {
                _landingSpot = _ballPosition;
            }

            Finish(KickResultKind.OutOfBounds, _ballPosition.X, carrier: false);
        }

        return true;
    }

    private int FindCatch(Vector3 previous, Vector3 next)
    {
        if (_start.Kind == KickKind.OnsideKick)
        {
            return -1;
        }

        if (next.Z is > 2.5f or < 0.2f || MathF.Abs(next.Y) >= Sideline || MathF.Abs(next.X) >= EndLine ||
            Skilled && (!AtHands(next, _ballVelocity) || _fielding == KickFieldingPlan.LetGo && !_userFields))
        {
            return -1;
        }

        // A kick that has crossed the receiving goal plane is a touchback when untouched.
        if (next.X * _start.KickingAttackSign >= Goal - 0.05f)
        {
            return -1;
        }

        int best = -1;
        float bestDistance = float.PositiveInfinity;
        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (actor.KickingTeam || !IsReturner(actor))
            {
                continue;
            }

            float radius = Skilled ? FieldingReachMeters : 1.05f + 0.45f * actor.CatchReach;
            float distance = SegmentDistance(
                new Vector2(previous.X, previous.Y), new Vector2(next.X, next.Y),
                new Vector2(actor.Position.X, actor.Position.Y));
            if (distance <= radius && distance < bestDistance)
            {
                bestDistance = distance;
                best = index;
            }
        }

        return best;
    }

    private static float SegmentDistance(Vector2 start, Vector2 end, Vector2 point)
    {
        Vector2 segment = end - start;
        float lengthSquared = segment.LengthSquared();
        if (lengthSquared <= 0.0001f)
        {
            return Vector2.Distance(start, point);
        }

        float fraction = Math.Clamp(Vector2.Dot(point - start, segment) / lengthSquared, 0, 1);
        return Vector2.Distance(start + segment * fraction, point);
    }

    private void CatchBall(int index)
    {
        _ballInFlight = false;
        _ballVelocity = Vector3.Zero;
        _hangTimeSeconds = MathF.Max(0, (_elapsedTicks - _launchTick) / (float)TickRateHz);
        _landingSpot = _ballPosition;
        Vector3 catchSpot = _ballPosition;
        if (_start.Kind == KickKind.Kickoff &&
            ScrimmageSpots.OwnYards(catchSpot.X, -_start.KickingAttackSign) > _rules.KickoffLandingZoneEndYards)
        {
            Finish(KickResultKind.ShortOfLandingZone,
                ScrimmageSpots.WorldX(_rules.ShortKickoffSpotYards, -_start.KickingAttackSign), carrier: false);
            return;
        }

        ReleaseKickoffUnits();
        if (Skilled && Muffs(_actors[index], fromGround: false))
        {
            Muff(index, fromGround: false);
            return;
        }

        if (_start.Kind == KickKind.Punt &&
            (_start.ReturnCall == ReturnVariant.FairCatch || _start.Intent.FairCatchSignaled || _signalTick >= 0))
        {
            Finish(KickResultKind.FairCatch, catchSpot.X, carrier: false);
            return;
        }

        BeginKickReturn(index);
    }

    private void BeginKickReturn(int index)
    {
        LiveActor actor = _actors[index];
        if (_controlledIndex >= 0 && !_actors[_controlledIndex].KickingTeam)
        {
            _controlledIndex = index;
        }

        _carrierIndex = index;
        _fieldedSpot = _ballPosition with { Z = 0 };
        _hasFieldedSpot = true;
        _returnLanePreference = CommittedReturnLane(actor);
        _returnTargetY = _returnLanePreference ?? actor.Position.Y;
        _nextLaneDecisionTick = _elapsedTicks + 1;
        _phase = KickLivePhase.Return;
        MoveHeldBall(actor);
    }

    private float? CommittedReturnLane(LiveActor actor)
    {
        if (_start.ReturnCall is not { } call)
        {
            return null;
        }

        float lane = call switch
        {
            ReturnVariant.Middle => actor.Position.Y * 0.25f,
            ReturnVariant.Left => actor.Position.Y - _start.KickingAttackSign * 10f,
            ReturnVariant.Right => actor.Position.Y + _start.KickingAttackSign * 10f,
            _ => actor.Position.Y
        };
        return Math.Clamp(lane, -Sideline + 2.2f, Sideline - 2.2f);
    }

    private bool TryFieldLooseBall()
    {
        if (_start.Kind == KickKind.OnsideKick)
        {
            return TryFieldOnsideLooseBall();
        }

        if (Skilled)
        {
            return FieldLooseBall();
        }

        bool kickoff = _start.Kind == KickKind.Kickoff;
        int best = -1;
        float bestDistance = FieldingRadiusMeters * FieldingRadiusMeters;
        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (actor.KickingTeam && (!kickoff || actor.EngagedWith >= 0))
            {
                continue;
            }

            float distance = Vector2.DistanceSquared(
                new Vector2(actor.Position.X, actor.Position.Y),
                new Vector2(_ballPosition.X, _ballPosition.Y));
            if (distance < bestDistance || distance == bestDistance && best >= 0 &&
                _actors[best].KickingTeam && !actor.KickingTeam)
            {
                bestDistance = distance;
                best = index;
            }
        }

        if (best >= 0)
        {
            if (_ballPosition.X * _start.KickingAttackSign >= Goal)
            {
                FinishTouchback();
                return true;
            }

            if (_start.Kind == KickKind.OnsideKick)
            {
                Finish(KickResultKind.OnsideRecoveredReceiving, _ballPosition.X, carrier: false);
                return true;
            }

            if (_actors[best].KickingTeam)
            {
                _carrierIndex = best;
                Finish(KickResultKind.Downed, _ballPosition.X, carrier: true);
            }
            else
            {
                BeginKickReturn(best);
            }

            return true;
        }

        if (kickoff)
        {
            return false;
        }

        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (!actor.KickingTeam)
            {
                continue;
            }

            float distance = Vector2.DistanceSquared(
                new Vector2(actor.Position.X, actor.Position.Y),
                new Vector2(_ballPosition.X, _ballPosition.Y));
            if (distance > FieldingRadiusMeters * FieldingRadiusMeters)
            {
                continue;
            }

            if (_start.Kind == KickKind.OnsideKick)
            {
                float traveled = (_ballPosition.X - _start.KickSpotX) * _start.KickingAttackSign;
                if (traveled < 10 * Yard)
                {
                    // The kicking team may not touch an onside kick before it travels ten yards.
                    continue;
                }

                Finish(KickResultKind.OnsideRecoveredKicking, _ballPosition.X, carrier: false);
            }
            else
            {
                Finish(KickResultKind.Downed, _ballPosition.X, carrier: false);
            }

            return true;
        }

        return false;
    }

    private void AdvanceReturn()
    {
        MoveActorsInReturn();
        if (Skilled)
        {
            AdvanceCarrierMove();
            if (_phase == KickLivePhase.Dead)
            {
                return;
            }
        }

        UpdateEngagements();
        ResolveReturn();
    }

    private void ResolveReturn()
    {
        LiveActor carrier = _actors[_carrierIndex];
        if (carrier.Position.X * _start.KickingAttackSign <= -Goal + 0.05f)
        {
            float final = -_start.KickingAttackSign * Goal;
            carrier.Position = new Vector3(final, carrier.Position.Y, 0);
            Finish(KickResultKind.Returned, final, carrier: true);
            return;
        }

        // The receiving team's own end zone is not a return target in this slice; keep the
        // carrier at the goal line rather than inventing safety scoring.
        float ownGoal = _start.KickingAttackSign * Goal;
        float ownGoalLimit = _start.KickingAttackSign > 0 ? ownGoal - 0.05f : ownGoal + 0.05f;
        carrier.Position = carrier.Position with
        {
            X = _start.KickingAttackSign > 0
                ? MathF.Min(carrier.Position.X, ownGoalLimit)
                : MathF.Max(carrier.Position.X, ownGoalLimit)
        };

        if (MathF.Abs(carrier.Position.Y) >= Sideline - 0.06f)
        {
            Finish(KickResultKind.Returned, carrier.Position.X, carrier: true);
            return;
        }

        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor defender = _actors[index];
            if (!defender.KickingTeam ||
                _elapsedTicks < defender.MissedTackleUntilTick)
            {
                continue;
            }

            bool controlled = _hasCommand && index == _controlledIndex;
            if (controlled && _pendingContact.Kind != ContactActionKind.Tackle)
            {
                continue;
            }

            TryTackle(index, carrier, controlled ? _pendingContact.Aggressiveness : 0);
            if (_phase == KickLivePhase.Dead)
            {
                return;
            }
        }

        MoveHeldBall(carrier);
    }

    private void MoveHeldBall(LiveActor carrier)
    {
        _ballPosition = carrier.Position with { Z = 0.95f };
        _ballVelocity = carrier.Velocity;
    }

    private void TryTackle(int defenderIndex, LiveActor carrier, float aggression)
    {
        LiveActor defender = _actors[defenderIndex];
        if (defender.EngagedWith >= 0)
        {
            return;
        }

        Vector2 offset = Ground(carrier) - Ground(defender);
        float distance = offset.Length();
        float reach = defender.TackleReach + 0.16f * MathF.Max(0, aggression);
        if (distance < 0.001f || distance > reach + (Skilled ? DivingReachMeters : 0f) + (defender.SprintSpeed + carrier.SprintSpeed) * TickSeconds)
        {
            return;
        }

        Vector2 bearing = offset / distance;
        float closing = Vector2.Dot(XY(defender.Velocity - carrier.Velocity), bearing);
        // A closing defender can reach the carrier during this tick, including from the rear.
        bool diving = false;
        if (distance > reach + MathF.Max(0, closing) * TickSeconds || closing < -1.4f)
        {
            // Out of arm's length and about to be past him, he leaves his feet for the legs.
            diving = Skilled && distance < reach + DivingReachMeters && LastChance(defender, carrier);
            if (!diving)
            {
                return;
            }
        }

        var facing = new Vector2((float)Math.Cos(defender.Heading), (float)Math.Sin(defender.Heading));
        float angle = Vector2.Dot(facing, bearing);
        if (angle < -0.10f)
        {
            return;
        }

        if (BeatsTackle(defenderIndex, closing))
        {
            return;
        }

        float chance = Math.Clamp(
            (!Skilled ? 0.37f : _start.Kind == KickKind.Punt ? 0.40f : 0.5f) + 0.33f * defender.TackleTechnique - 0.17f * carrier.Balance +
            angle * 0.20f + Math.Clamp(closing, 0, 8) * 0.028f + 0.06f * aggression, 0.12f, 0.96f);
        if (_protectBallUntilTick > _elapsedTicks)
        {
            chance -= 0.15f;
        }

        chance *= diving ? 0.7f : 1f;

        _lastTackler = defenderIndex;
        _lastTackleClosingSpeed = MathF.Max(0, closing);
        if (Unit(ref _random) < chance)
        {
            _lastTackleOutcome = TackleOutcome.Completed;
            Finish(KickResultKind.Returned, carrier.Position.X, carrier: true);
            return;
        }

        _lastTackleOutcome = diving ? TackleOutcome.Missed : TackleOutcome.BrokenByCarrier;
        defender.MissedTackleUntilTick = _elapsedTicks + (diving ? 80 : 28);
        defender.StumbleUntilTick = _elapsedTicks + (diving ? 60 : 10);
        if (Skilled)
        {
            // Out of it, but not for nothing: the others have had time to get there.
            carrier.Velocity *= diving ? 0.82f : 0.62f;
        }
    }

    private void ApplyControlledContact(LiveActor actor)
    {
        if (_pendingContact.Kind == ContactActionKind.None)
        {
            return;
        }

        if (_pendingContact.Kind == ContactActionKind.ProtectBall)
        {
            if (_controlledIndex == _carrierIndex)
            {
                _protectBallUntilTick = _elapsedTicks + 2;
            }

            return;
        }

        if (_pendingContact.Kind == ContactActionKind.Shed)
        {
            if (actor.EngagedWith >= 0 && Unit(ref _random) < 0.7f)
            {
                ReleaseAt(_controlledIndex);
                actor.EngageImmuneUntilTick = _elapsedTicks + 15;
            }

            return;
        }

        if (_pendingContact.Kind == ContactActionKind.Recover && _phase == KickLivePhase.Flight && !_ballInFlight)
        {
            if (Vector2.Distance(
                    new Vector2(actor.Position.X, actor.Position.Y),
                    new Vector2(_ballPosition.X, _ballPosition.Y)) <= FieldingRadiusMeters)
            {
                TryFieldLooseBall();
            }

            return;
        }

        if (_pendingContact.Kind == ContactActionKind.Block && _pendingContact.Target is { } targetId)
        {
            int actorIndex = _controlledIndex;
            for (int index = 0; index < _actors.Length; index++)
            {
                LiveActor target = _actors[index];
                if (target.PlayerId == targetId.Value &&
                    (_start.Kind != KickKind.Punt || _elapsedTicks >= PuntSnapTicks))
                {
                    TryStartBlock(actorIndex, index);
                    return;
                }
            }

            return;
        }

    }

    private void FinishTouchback()
    {
        if (_firstGroundTick < 0)
        {
            _landingSpot = _ballPosition;
            _hangTimeSeconds = MathF.Max(0, (_elapsedTicks - _launchTick) / (float)TickRateHz);
        }

        KickResultKind kind;
        int spot;
        if (_start.Kind == KickKind.Kickoff)
        {
            kind = _groundedInField ? KickResultKind.Touchback20 : KickResultKind.Touchback35;
            spot = kind == KickResultKind.Touchback35 ? _rules.FlyTouchbackYards : _rules.BouncedTouchbackYards;
        }
        else
        {
            kind = KickResultKind.Touchback20;
            spot = _rules.ScrimmageTouchbackYards;
        }

        Finish(kind, ScrimmageSpots.WorldX(spot, -_start.KickingAttackSign), carrier: false);
    }

    private void FinishAtHardCap()
    {
        if (IsPlaceKick)
        {
            FinishPlaceAtHardCap();
        }
        else if (_carrierIndex >= 0)
        {
            Finish(KickResultKind.Returned, _actors[_carrierIndex].Position.X, carrier: true);
        }
        else if (_ballPosition.X * _start.KickingAttackSign >= Goal)
        {
            FinishTouchback();
        }
        else
        {
            Finish(KickResultKind.Downed, _ballPosition.X, carrier: false);
        }
    }

    private void Finish(KickResultKind result, float finalX, bool carrier)
    {
        if (_start.Kind == KickKind.Kickoff && result == KickResultKind.OutOfBounds)
        {
            // The existing exhibition ruling enforces an untouched kickoff out of bounds at the
            // receiving team's short-kickoff spot; the landing stays at the boundary.
            finalX = ScrimmageSpots.WorldX(_rules.ShortKickoffSpotYards, -_start.KickingAttackSign);
        }
        else if (_start.Kind == KickKind.OnsideKick &&
            result is KickResultKind.Touchback20 or KickResultKind.Touchback35 or KickResultKind.FairCatch)
        {
            result = KickResultKind.OnsideRecoveredReceiving;
            finalX = ScrimmageSpots.WorldX(_rules.ScrimmageTouchbackYards, -_start.KickingAttackSign);
        }
        else if (_start.Kind == KickKind.OnsideKick && result == KickResultKind.Downed)
        {
            result = KickResultKind.OnsideRecoveredReceiving;
        }

        _phase = KickLivePhase.Dead;
        _ballInFlight = false;
        _ballVelocity = Vector3.Zero;
        if (!carrier)
        {
            _carrierIndex = -1;
        }
        else if (_carrierIndex >= 0)
        {
            _ballPosition = new Vector3(
                _actors[_carrierIndex].Position.X, _actors[_carrierIndex].Position.Y, 0.95f);
        }

        float clampedFinal = Math.Clamp(finalX, -EndLine, EndLine);
        float returnYards = 0;
        if (result == KickResultKind.Returned && _carrierIndex >= 0)
        {
            float startX = _hasFieldedSpot ? _fieldedSpot.X : _landingSpot.X;
            returnYards = (clampedFinal - startX) * -_start.KickingAttackSign / Yard;
        }

        if ((_placeBlocked || _puntBlocked) && result == KickResultKind.Returned)
        {
            // A scooped block remains a blocked kick; the return yards and spot carry the advance.
            result = KickResultKind.Blocked;
        }

        returnYards = Math.Clamp(returnYards, -120, 120);
        float hangTime = _hangTimeSeconds;
        if (hangTime <= 0)
        {
            hangTime = _elapsedTicks / (float)TickRateHz;
        }

        float maxHeight = result == KickResultKind.Blocked
            ? 0
            : MathF.Max(_observedMaxHeight, _launchHeight);
        _outcome = new KickOutcomeSnapshot(
            _start.Kind, _launchSpeed, _launchAngle, maxHeight,
            hangTime, _landingSpot, _placeCrossing?.Y, _placeCrossing?.Z, result, returnYards, clampedFinal);
    }

    private static Vector3 ClipToBoundary(Vector3 start, Vector3 end)
    {
        float best = 1;
        if (end.X > EndLine)
        {
            best = MathF.Min(best, (EndLine - start.X) / (end.X - start.X));
        }
        else if (end.X < -EndLine)
        {
            best = MathF.Min(best, (-EndLine - start.X) / (end.X - start.X));
        }

        if (end.Y > Sideline)
        {
            best = MathF.Min(best, (Sideline - start.Y) / (end.Y - start.Y));
        }
        else if (end.Y < -Sideline)
        {
            best = MathF.Min(best, (-Sideline - start.Y) / (end.Y - start.Y));
        }

        best = Math.Clamp(best, 0, 1);
        Vector3 point = Vector3.Lerp(start, end, best);
        point.X = Math.Clamp(point.X, -EndLine, EndLine);
        point.Y = Math.Clamp(point.Y, -Sideline, Sideline);
        return point;
    }

    private KickLiveSnapshot BuildSnapshot()
    {
        var players = new PlayerSnapshot[_actors.Length];
        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            players[index] = new PlayerSnapshot(
                new EntityId(actor.EntityId), new PlayerId(actor.PlayerId), new TeamId(actor.TeamId),
                actor.Position, actor.Velocity, actor.Heading);
        }

        EntityId? carrier = _carrierIndex >= 0 ? new EntityId(_actors[_carrierIndex].EntityId) : null;
        EntityId? controlled = _controlledIndex >= 0 ? new EntityId(_actors[_controlledIndex].EntityId) : null;
        var ball = new KickBallSnapshot(_ballPosition, _ballVelocity, _ballInFlight, carrier);
        var tick = new SimulationTick(_start.StartTick + _elapsedTicks);
        var match = new MatchSnapshot(_start.MatchId, tick, players, contact: BuildContactSnapshot());
        return new KickLiveSnapshot(match, ball, _phase, _elapsedTicks, controlled, _outcome)
        {
            Kind = _start.Kind,
            ReturnCall = _start.ReturnCall,
            Fielding = FieldingProjection(),
            Operation = OperationProjection(),
            Jumps = JumpProjection()
        };
    }

    private ContactSnapshot? BuildContactSnapshot()
    {
        ImmutableArray<PlayerContactSnapshot>.Builder? contacts = null;
        ImmutableArray<EngagementSnapshot>.Builder? engagements = null;
        bool tackled = _lastTackler >= 0 && _lastTackleOutcome == TackleOutcome.Completed;
        for (int index = 0; index < _actors.Length; index++)
        {
            LiveActor actor = _actors[index];
            if (actor.InitiatedBlock)
            {
                (engagements ??= ImmutableArray.CreateBuilder<EngagementSnapshot>()).Add(new EngagementSnapshot(new PlayerId(actor.PlayerId),
                    new PlayerId(_actors[actor.EngagedWith].PlayerId), actor.BlockLeverage,
                    new SimulationTick(_start.StartTick + actor.EngagementStartTick)));
            }

            ContactStatus status = tackled && index == _carrierIndex ? ContactStatus.Downed :
                actor.EngagedWith >= 0 ? ContactStatus.Engaged :
                _elapsedTicks < actor.StumbleUntilTick ? ContactStatus.Stumbled : ContactStatus.Open;
            if (status != ContactStatus.Open || Skilled && _carrierIndex >= 0)
            {
                (contacts ??= ImmutableArray.CreateBuilder<PlayerContactSnapshot>())
                    .Add(new PlayerContactSnapshot(new PlayerId(actor.PlayerId), status,
                        Skilled && index == _carrierIndex ? _runnerBalance : actor.Balance));
            }
        }

        if (contacts is null && _lastTackler < 0)
        {
            return null;
        }

        return new ContactSnapshot(contacts?.ToImmutable() ?? [], engagements?.ToImmutable() ?? [])
        {
            CarrierMove = MoveProjection(),
            Diagnostics = _lastTackler >= 0
                ? new ContactDiagnostics(tackled ? ContactRepState.Ended : ContactRepState.Live,
                    new PlayerId(_actors[_lastTackler].PlayerId), _lastTackleOutcome,
                    tackled ? TackleReason.CarrierDowned : TackleReason.WeakGrip, _lastTackleClosingSpeed,
                    null, FumbleReason.None, null, null, ContestOutcome.None)
                : null
        };
    }

    private static double HeadingForDirection(int xSign) => xSign > 0 ? 0 : -Math.PI;

    private static double NormalizeHeading(double heading)
    {
        heading %= Math.Tau;
        if (heading >= Math.PI)
        {
            heading -= Math.Tau;
        }
        else if (heading < -Math.PI)
        {
            heading += Math.Tau;
        }

        return heading == 0 ? 0 : heading;
    }

    private static bool IsReturner(LiveActor actor) =>
        actor.Role is LiveRole.KickoffReturner or LiveRole.PuntReturner or LiveRole.PlaceReturner;

    private static bool IsPlaceRole(LiveRole role) => role >= LiveRole.PlaceKicker;

    private static bool IsKickingCoverage(LiveActor actor) =>
        actor.Role is LiveRole.KickoffCoverage or LiveRole.KickoffSafety or LiveRole.PuntGunner or
            LiveRole.PuntCoverage or LiveRole.PuntSafety;

    private static bool IsReceivingBlocker(LiveActor actor) =>
        actor.Role is LiveRole.KickoffBlocker or LiveRole.PuntVice or LiveRole.PuntBlocker or LiveRole.PuntRusher;

    private static bool IsBlockerRole(LiveRole role) =>
        role is LiveRole.KickoffBlocker or LiveRole.OnsideEscort or LiveRole.PuntVice or LiveRole.PuntBlocker or
            LiveRole.PuntProtection or LiveRole.PuntProtector or LiveRole.PlaceSnapper or LiveRole.PlaceProtection;

    private static float ClampX(float x) => Math.Clamp(x, -EndLine + 0.5f, EndLine - 0.5f);

    private static float Unit(ref SplitMix64 random) => (float)random.NextUnitInterval(DrawSite.LiveKickPlay, -1);

    private static float Normal(ref SplitMix64 random)
    {
        double radius = Math.Sqrt(-2 * Math.Log(1 - random.NextUnitInterval(DrawSite.LiveKickPlay, -1)));
        return (float)(radius * Math.Cos(Math.Tau * random.NextUnitInterval(DrawSite.LiveKickPlay, -1)));
    }

    private enum LiveRole : byte
    {
        KickoffKicker,
        KickoffCoverage,
        KickoffSafety,
        PuntPunter,
        PuntProtector,
        PuntProtection,
        PuntGunner,
        PuntCoverage,
        PuntSafety,
        KickoffReturner,
        KickoffBlocker,
        PuntReturner,
        PuntVice,
        PuntRusher,
        PuntBlocker,
        OnsideHands,
        OnsideEscort,
        OnsideReceiver,
        PlaceKicker,
        PlaceHolder,
        PlaceSnapper,
        PlaceProtection,
        PlaceRusher,
        PlaceContain,
        PlaceReturner
    }

    private sealed class LiveActor
    {
        public int EntityId { get; set; }
        public int PlayerId { get; set; }
        public int OriginalPlayerId { get; init; }
        public int TeamId { get; set; }
        public bool KickingTeam { get; init; }
        public LiveRole Role { get; init; }
        public Vector3 Position { get; set; }
        public Vector3 Velocity { get; set; }
        public float MaxSpeed { get; init; }
        public float SprintSpeed { get; init; }
        public float Acceleration { get; init; }
        public float TackleTechnique { get; init; }
        public float TackleReach { get; init; }
        public float Mass { get; init; }
        public float BlockTechnique { get; init; }
        public float CollisionRadius { get; init; }
        public float ShedTechnique { get; init; }
        public float Balance { get; init; }
        public float CatchReach { get; init; }
        public float Hands { get; init; }
        public required PlayerPhysicalProperties Physical { get; init; }
        public required ContactAttributes Contact { get; init; }
        public required PlayerIntelligenceProfile Mind { get; init; }
        public int FieldImmuneUntilTick { get; set; }
        public float Lane { get; init; }
        public Vector2 Anchor { get; init; }
        public double Heading { get; set; }
        public int ReleaseTick { get; init; }
        public bool IsSafety { get; init; }
        public int EngagedWith { get; set; } = -1;
        public int EngageImmuneUntilTick { get; set; }
        public int KickoffAssignment { get; set; } = -1;
        public int ReleasedOpponent { get; set; } = -1;
        public int EngagementStartTick { get; set; }
        public bool InitiatedBlock { get; set; }
        public EngagementLeverage BlockLeverage { get; set; }
        public int MissedTackleUntilTick { get; set; }
        public int StumbleUntilTick { get; set; }
        public int OnsideFieldImmuneUntilTick { get; set; }
        public int SelectionOrder { get; init; }
        public int JumpStartTick { get; set; } = -10_000;
    }
}

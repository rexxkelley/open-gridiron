// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.ObjectModel;
using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Passing;
using OpenGridiron.Simulation.Stats;
using OpenGridiron.Simulation.Teams;
using FieldDirection = System.Numerics.Vector2;
using FieldPosition = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Full-game Exhibition presentation controller. Owns one authoritative <see cref="ExhibitionSessionBundle"/>,
/// advances it at fixed 60 Hz, bridges live <see cref="MatchSnapshot"/>s to <see cref="PlayView"/>, and drives
/// <see cref="ExhibitionHud"/>, <see cref="ExhibitionPlayCallerUi"/>, and <see cref="ExhibitionKickMeter"/>.
/// Never mutates simulation state directly; every user action is submitted as a validated command.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns attached child nodes; the authoritative ExhibitionSessionBundle is explicitly disposed on exit.")]
public sealed partial class ExhibitionController : Node3D
{
    private const int MaxTicksPerFrame = 4;
    private const string RepositionRefusedTitle = "REPOSITION REFUSED";
    private static readonly ControllerId OffenseController = new(1);
    private static readonly ControllerId DefenseController = new(2);

    private enum PassStyleMode { Auto, Bullet, Touch, Lob }
    private readonly record struct ThrowButton(int? Joypad, int? IconIndex);
    private readonly record struct ThrowGesture(ThrowButton Button, PlayerId Target, int StartTick);

    private readonly ExhibitionConfig _config;
    private GameplayFeelConfig _feel;
    private readonly ExhibitionSessionBundle _bundle;
    private readonly SimulationConfiguration _simConfig = new(1, ExhibitionMatch.TickRateHz, FieldDimensions.Reference,
        SimulationConfiguration.DefaultPracticeRunoffMeters);
    private readonly long[] _gameCommandSeq = new long[2];
    private readonly long[] _playCommandSeq = new long[2];
    private readonly Dictionary<PlayerId, PracticeMotion> _motions = [];

    private readonly Camera3D _overviewCamera;
    private readonly PlayAudio _stadiumAudio;
    private bool? _gamepadReceiverPrompts;
    private readonly ExhibitionHud _hud;
    private readonly ExhibitionPlayCallerUi _playCaller;
    private readonly ExhibitionKickMeter _kickMeter;
    private readonly ExhibitionCutawayCamera _cutaway = new();
    private readonly Officials _officials = new();
    private readonly SpecialTeamsResolver? _kickPreviewResolver;
    private bool _presentationEnabled = DisplayServer.GetName() != "headless";
    private ExhibitionHuddleTransition? _huddle;
    // The between-play football: held by the carrier until the umpire's relay takes it (a toss to him, or he picks a
    // loose ball up), then carried by the relay to the spot. Presentation only, on its own clock.
    private PassingSnapshot? _huddleBallHeld;
    private BallSpotRelay? _ballRelay;
    private readonly HashSet<PlayerId> _playersOnMarks = [];
    private int _ballRelayHolderIndex = -1;
    private OfficialRole _ballRelayOfficial = Officials.BallSpotter;
    // Personal space for the between-play walks, owned by the after-play or transition it reshapes.
    private CrowdSpacing? _crowd;
    private object? _crowdOwner;
    // A human's call arrived while the after-play was still settling: the break waits for everyone to be upright.
    private bool _breakDeferred;
    private MatchSnapshot? _huddlePose;
    private TeamSide? _huddlePoseOffense;
    private (MatchId Match, int Play, TeamSide Team)? _queuedSnap;
    private (Transform3D Transform, float Fov)? _overviewTarget;
    private ColorRect? _sceneFade;
    private Tween? _sceneFadeTween;
    // After the whistle: presentation-only choreography seeded from the last committed play snapshot. It is
    // discarded when the huddle gather or the next committed pre-snap snapshot takes over.
    private AfterPlayChoreography? _afterPlay;
    private MatchSnapshot? _afterPlayPose;
    private float _afterPlayCameraGlideStart = -1;
    private float _afterPlayCameraGlideSeconds;
    private int _afterPlayAttackSign;
    // A live kick's after-play: its actors are the live-kick roster, and its camera glides from the kick shot.
    private bool _afterPlayFromKick;
    private Transform3D? _afterPlayCameraFrom;
    private float _afterPlayCameraFromFov;
    private const float AfterPlayMinimumHoldSeconds = 0.6f;
    // The current scrimmage play's authoritative simulation events. The ruling is committed only after the
    // whistle beat, so the after-play reads the play's facts (touchdown, sack, interception) from these.
    private readonly List<SimulationEvent> _playFacts = [];
    private ExhibitionKickPresentation? _kickPresentation;
    private ExhibitionCommit? _presentedKick;
    private KickLiveSnapshot? _previousLiveKick;
    private double _liveKickHoldSeconds;
    private ExhibitionCommit? _scoredKickCommit;
    private PlayerId? _liveKickControlledOverride;
    private EntityId? _lastLiveControlledEntity;
    private int _liveKickTackleBuffer;
    private float _liveKickTackleEffort;
    private TeamSide _liveKickKickingSide;
    private bool _liveKickOutcomeShown;
    private readonly HashSet<PlayerId> _liveKickKickingPlayers = [];
    private readonly List<ContactActor> _liveKickCarriedStances = [];
    private PlayerId? _liveKickKickerId;
    private bool _liveKickStrikeSoundPlayed;
    private readonly HashSet<PlayerId> _liveKickReceivingPlayers = [];
    private bool _kickBannerShown;
    private bool _pendingGather;
    private bool _gatherWithKickActors;
    private float _finishSeconds;
    private bool _skipFinishBannerHold;
    private int _skippedHoldPlayNumber = -1;

    private Node3D? _playWorldRoot;
    private PlayView? _playView;
    private PlayOptions? _activePlayOptions;
    private IReadOnlyDictionary<PlayerId, PlayVisual> _visuals = new Dictionary<PlayerId, PlayVisual>();
    private readonly FieldScrimmageMarkers _scrimmageMarkers;
    private DefensiveStrengthCue? _strengthCue;
    private Dictionary<PlayerId, ActorRosterIdentity> _activeRosterIdentities = [];
    private Dictionary<PlayerId, ContactActor> _activePlayActors = [];
    private IReadOnlyList<SimulationEvent> _lastStepEventsForCheck = Array.Empty<SimulationEvent>();
    private TeamSide? _viewOffenseSide;
    private int _boundPlayIdentity = -1;
    // Play number whose pre-snap formation is on screen; a rebind on the same down (audible, flip, strength) walks.
    private int _boundPreSnapPlayNumber = -1;
    private MatchSnapshot? _previousPlaySnapshot;
    private MatchSnapshot? _currentPlaySnapshot;

    private double _tickAccumulator;
    private double _phaseHoldSeconds;
    private bool _paused;
    private ExhibitionPhase _lastPresentedPhase = (ExhibitionPhase)(-1);
    private int _lastPresentedPlayNumber = -1;
    private int _lastResultCueMatchId = -1;
    private int _lastResultCuePlayNumber = -1;
    private readonly List<ExhibitionResultCue> _resultCueHistoryForCheck = [];
    private bool _tryChoicePromptedForPlay;
    private bool _patDefensePromptedForPlay;
    // Caller commands that must wait for an earlier one to commit (the authority queues one command at a time):
    // the play behind a two-point try choice, and the defense call behind a punt-return call.
    private string? _pendingTwoPointPlayId;
    private string? _pendingReturnDefenseCall;
    // The receiving human's return calls are offered as cards in the caller sheet; the top-right strip only stands
    // in when the sheet is busy with the other team (human versus human).
    private bool _returnCardsOffered;
    private KickKind? _pendingHumanKick;
    private string? _lastUiStateKey;

    // Live human input state (mirrors M5.5 PlayPractice feel)
    private int _livePlayTicks;
    private BallIntent _pendingPass;
    private ThrowGesture? _throwGesture;
    private PlayerId? _humanThrowTarget;
    private PlayerId? _targetOverride;
    private PlayerId? _defaultTarget;
    private ReadOnlyCollection<PlayerId> _receiverTargets = Array.AsReadOnly(Array.Empty<PlayerId>());
    private PassStyleMode _passStyle;
    private PlayerId? _handoffTarget;
    private bool _handoffQueued;
    private bool _qbScrambleLatched;
    private bool _protectBallHeld;
    private int _runnerProtectBufferTicks;
    private readonly CarrierMoveInput _carrierMoves = new();
    private PlayerId _controlledDefender = new(12);
    private MatchId? _defenderSelectionMatch;
    private TeamSide? _defenderSelectionTeam;
    private readonly DefensivePlayInput _defenseInput = new();
    private readonly CameraRelativeInputStabilizer _inputStabilizer = new();

    // #23 pre-snap defensive step. The pending target is presentation-only; the command carries it to the authority.
    private FieldDirection? _repositionPending;
    private int _repositionPendingPlayerId = -1;
    private string _repositionPendingFormation = string.Empty;
    private (MatchId Match, int Play)? _repositionUsed;
    private string _repositionSignature = string.Empty;
    private string _repositionRejection = string.Empty;
    private bool _repositionStickArmed = true;

    /// <param name="progressionForCheck">Optional series/clock progression for scripted checks and captures that
    /// must reach a specific down; the default is the ruleset progression.</param>
    public ExhibitionController(ExhibitionConfig config, GameplayFeelConfig? feel = null,
        IGameProgression? progressionForCheck = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        Name = "ExhibitionController";
        _config = config;
        _feel = feel ?? GameplayFeelConfig.Default;
        StadiumPresentation.ApplyLook(_feel);

        _bundle = ExhibitionFactory.Create(config, progression: progressionForCheck, includeCoverageV2: true);

        // Stadium field with team-tinted endzones & accurate 3D yellow goalposts at both end lines.
        AddChild(PracticeField.Create(
            FieldDimensions.Reference,
            SimulationConfiguration.DefaultPracticeRunoffMeters,
            practicePresentation: true,
            homeEndZoneColor: new Color(_bundle.HomeTeam.PrimaryColorHex).Darkened(0.32f),
            awayEndZoneColor: new Color(_bundle.AwayTeam.PrimaryColorHex).Darkened(0.32f),
            ruleset: config.Ruleset,
            branding: new PracticeField.FieldBranding(_bundle.HomeTeam.Name, _bundle.AwayTeam.Name,
                new Color(_bundle.HomeTeam.SecondaryColorHex), new Color(_bundle.AwayTeam.SecondaryColorHex),
                _bundle.HomeTeam.Abbreviation, new Color(_bundle.HomeTeam.PrimaryColorHex).Darkened(0.2f),
                StadiumPresentation.TeamLogo(_bundle.HomeTeam, 4f))));
        // Players wear their team's emblem on both sides of the helmet.
        StadiumPresentation.RegisterHelmetLogo(new Color(_bundle.HomeTeam.PrimaryColorHex),
            StadiumPresentation.TeamLogo(_bundle.HomeTeam, 2f));
        StadiumPresentation.RegisterHelmetLogo(new Color(_bundle.AwayTeam.PrimaryColorHex),
            StadiumPresentation.TeamLogo(_bundle.AwayTeam, 2f));

        // Overview camera used when no active scrimmage PlayView is on field (coin toss, kickoff, halftime, final).
        _overviewCamera = new Camera3D
        {
            Name = "StadiumOverviewCamera",
            Current = true,
            Far = 2000f
        };
        AddChild(_overviewCamera);
        _overviewCamera.LookAtFromPosition(new Vector3(0f, 34f, 44f), Vector3.Zero, Vector3.Up);

        AddChild(StadiumPresentation.CreateEnvironment("ExhibitionEnvironment"));
        StadiumPresentation.AddFloodlights(this);
        Node3D stadium = StadiumPresentation.CreateStadium(new Color(_bundle.HomeTeam.PrimaryColorHex),
            new Color(_bundle.AwayTeam.PrimaryColorHex));
        AddChild(stadium);
        AddChild(new VideoBoards(_bundle.Match, _bundle.HomeTeam, _bundle.AwayTeam, stadium));
        AddChild(new SidelineTeams(new Color(_bundle.HomeTeam.PrimaryColorHex),
            new Color(_bundle.AwayTeam.PrimaryColorHex), (float)FieldDimensions.Reference.SidelineYMeters));
        AddChild(_officials);

        _hud = new ExhibitionHud();
        _hud.ApplyFeelConfig(_feel);
        _playCaller = new ExhibitionPlayCallerUi();
        _playCaller.SetInsightSource(new StatsRecorderInsightSource(_bundle.Stats), _bundle.HomeTeam, _bundle.AwayTeam);
        KickerAttributes homeKicker = DepthChartResolver.SelectKickerPlayer(_bundle.HomeTeam).Kicker!;
        KickerAttributes awayKicker = DepthChartResolver.SelectKickerPlayer(_bundle.AwayTeam).Kicker!;
        KickerAttributes homePunter = DepthChartResolver.SelectPunterPlayer(_bundle.HomeTeam).Kicker!;
        KickerAttributes awayPunter = DepthChartResolver.SelectPunterPlayer(_bundle.AwayTeam).Kicker!;
        _kickPreviewResolver = new SpecialTeamsResolver(config.Ruleset,
            team => team == TeamSide.Home ? homeKicker : awayKicker,
            team => team == TeamSide.Home ? homePunter : awayPunter);
        _kickMeter = new ExhibitionKickMeter
        {
            PreviewSource = (snap, team, direction, intent) => _kickPreviewResolver.Preview(
                new KickResolutionContext(snap, team, direction, intent, 0))
        };
        _scrimmageMarkers = new FieldScrimmageMarkers(this, FieldDimensions.Reference);
        _strengthCue = new DefensiveStrengthCue(this);
        _stadiumAudio = new PlayAudio(this, new PlayAudioSettings(
            _feel.MasterVolume, _feel.SfxVolume, _feel.Muted, _feel.HapticsEnabled, _feel.HapticsIntensity),
            enableCrowdAmbience: true);
        AddChild(_hud);
        AddChild(_playCaller);
        AddChild(_kickMeter);
        AddChild(_cutaway);

        WireUiCallbacks();
        SyncUiAndWorld(_bundle.Match.Snapshot, force: true);
    }

    public event Action? ReturnToMainMenuRequested;
    public event Action? OpenSettingsRequested;

    public ExhibitionMatch Match => _bundle.Match;
    public ExhibitionStatsRecorder Stats => _bundle.Stats;
    public TeamDefinition HomeTeam => _bundle.HomeTeam;
    public TeamDefinition AwayTeam => _bundle.AwayTeam;
    public ExhibitionHud Hud => _hud;
    public ExhibitionPlayCallerUi PlayCaller => _playCaller;
    public ExhibitionKickMeter KickMeter => _kickMeter;

    internal bool IsHumanOffenseForCheck => ControlOf(_bundle.Match.Snapshot.Possession) == ControlMode.Human;
    internal PlayerId ControlledDefenderForCheck => _controlledDefender;
    internal PlayerId? PlayFocusForCheck => _playView?.FocusPlayer;
    internal float? ControlledStaminaRingForCheck =>
        _playView is { ControlledRingVisible: true } view ? view.ControlledStaminaShown : null;
    internal FieldDirection? RepositionPendingForCheck => _repositionPending;
    internal string RepositionStatusForCheck => _playCaller.DefenderRepositionHintForCheck;
    internal bool IsRepositionUsedThisSnapForCheck =>
        RepositionUsed(_bundle.Match.Snapshot);
    internal bool IsShotgunPlayForCheck => _activePlayOptions?.Offense.Shotgun == true;
    internal int ReceiverTargetCountForCheck => _receiverTargets.Count;
    internal bool CanHumanThrowForCheck => CanHumanThrowNow;
    internal int VisibleReceiverBadgeCountForCheck => _playView?.VisibleReceiverBadgeCount ?? 0;
    internal string ProtectionBannerForCheck => _playView?.ProtectionBannerText ?? string.Empty;
    internal PlayOptions? ActivePlayOptionsForCheck => _activePlayOptions;
    internal ForwardPassState ForwardPassStateForCheck => _activePlayOptions is not null && _currentPlaySnapshot is not null
        ? ForwardPassEligibility.Evaluate(_activePlayOptions, _currentPlaySnapshot)
        : default;
    internal Camera3D OverviewCameraForCheck => _overviewCamera;
    internal ExhibitionKickPresentation? KickPresentationForCheck => _kickPresentation;
    internal FieldScrimmageMarkers ScrimmageMarkersForCheck => _scrimmageMarkers;
    internal IReadOnlyDictionary<PlayerId, ContactActor> ActivePlayActorsForCheck => _activePlayActors;

    /// <summary>The live ball carrier and the drawn football, on scrimmage downs and live kick returns.</summary>
    internal (ContactActor Actor, Vector3 Ball, bool KickReturn)? BallCarrierForCheck
    {
        get
        {
            if (_previousLiveKick is { Ball.Carrier: { } entity } live && _kickPresentation is { } kick)
            {
                PlayerSnapshot? carrier = live.Players.Players.FirstOrDefault(player => player.EntityId == entity);
                return carrier is not null && _activePlayActors.TryGetValue(carrier.PlayerId, out ContactActor? returner)
                    ? (returner, kick.BallWorldForCheck, true)
                    : null;
            }

            return _currentPlaySnapshot?.Passing?.Ball is { Owner: { } owner, Phase: BallPhase.Possessed } &&
                _playView is { } view && _activePlayActors.TryGetValue(owner, out ContactActor? actor)
                ? (actor, view.BallVisualPosition, false)
                : null;
        }
    }

    internal IReadOnlyList<SimulationEvent> LastStepEventsForCheck => _lastStepEventsForCheck;
    internal IReadOnlyDictionary<PlayerId, ActorRosterIdentity> ActiveRosterIdentitiesForCheck => _activeRosterIdentities;
    internal IReadOnlyList<ExhibitionResultCue> ResultCueHistoryForCheck => _resultCueHistoryForCheck;
    internal AfterPlayChoreography? AfterPlayForCheck => _afterPlay;
    internal IReadOnlyList<SimulationEvent> PlayFactsForCheck => _playFacts;
    internal MatchSnapshot? AfterPlayPoseForCheck => _afterPlayPose;
    internal Vector3? BallVisualPositionForCheck => _playView?.BallVisualPosition;
    internal bool PlayBallVisibleForCheck => _playView?.BallVisible == true && _playWorldRoot?.Visible == true;
    internal bool IsAfterPlayFromKickForCheck => _afterPlayFromKick;
    internal bool PlayBallHeldForCheck => _playView?.BallHeld == true;
    internal bool IsHuddleGatherForCheck => _huddle is { Breaking: false };
    internal bool IsHuddleBreakForCheck => _huddle is { Breaking: true };
    internal bool PresentHuddleBreakForCheck { get; set; }
    internal MatchSnapshot? HuddlePoseForCheck => _huddlePose;
    internal ExhibitionHuddleTransition? HuddleForCheck => _huddle;
    internal BallSpotRelay? BallRelayForCheck => _ballRelay;
    internal OfficialRole BallRelayOfficialForCheck => _ballRelayOfficial;
    internal bool IsBreakDeferredForCheck => _breakDeferred;
    internal bool IsAfterPlayCameraGlideForCheck => _afterPlayCameraGlideStart >= 0;
    internal float FinishSecondsForCheck => _finishSeconds;
    internal double PhaseHoldSecondsForCheck => _phaseHoldSeconds;
    internal ExhibitionCutawayCamera CutawayForCheck => _cutaway;
    private float _overviewOpen;

    /// <summary>Every player and official on the field, for the cutaway lens to keep clear of (presentation only).</summary>
    private List<Vector3> CutawayObstacles()
    {
        var bodies = new List<Vector3>(_activePlayActors.Count + 7);
        foreach (ContactActor actor in _activePlayActors.Values)
        {
            bodies.Add(actor.Root.GlobalPosition);
        }

        _officials.AppendVisibleOfficialPositions(bodies);
        return bodies;
    }
    internal Officials OfficialsForCheck => _officials;

    /// <summary>Feeds one input event through the controller's skip/advance input handler for headless checks.</summary>
    internal void HandleInputForCheck(InputEvent @event) => _Input(@event);

    internal bool IsPresentingKickForCheck => IsPresentingKick;

    /// <summary>Runs the windowed between-play presentation (huddles, camera glides) in a headless check.</summary>
    internal void EnablePresentationForCheck() => _presentationEnabled = true;
    private bool IsPresentingKick => _presentedKick is not null || _previousLiveKick is not null ||
        _kickPresentation is { PlayingKickoff: true };

    /// <summary>Feeds one input event through the production live-play handler for the headless exhibition check.</summary>
    internal void HandleLivePlayInputForCheck(InputEvent @event) =>
        HandleLivePlayInput(@event, _bundle.Match.Snapshot);

    /// <summary>Feeds one input event through the controller's unhandled input handler for headless pause checks.</summary>
    internal void HandleUnhandledInputForCheck(InputEvent @event) => _UnhandledInput(@event);

    internal bool IsPausedForCheck => _paused;

    internal void SetPausedForCheck(bool paused) => SetPaused(paused);

    internal void PerformRematchForCheck() => PerformRematch();

    internal ExhibitionCommit AdvanceOneTickPresentingForCheck() =>
        AdvanceOneAuthoritativeTick(presentTransitions: true);

    internal void StepKickPresentationForCheck(double seconds)
    {
        if (IsPresentingKick)
        {
            AdvanceKickPresentation(seconds);
        }
    }

    public void ApplyFeelConfig(GameplayFeelConfig feel)
    {
        ArgumentNullException.ThrowIfNull(feel);
        _feel = feel;
        StadiumPresentation.ApplyLook(feel);
        _playView?.ApplyFeelConfig(feel);
        _hud.ApplyFeelConfig(feel);
        _stadiumAudio.ApplySettings(new PlayAudioSettings(
            feel.MasterVolume, feel.SfxVolume, feel.Muted, feel.HapticsEnabled, feel.HapticsIntensity));
    }

    public override void _ExitTree()
    {
        _bundle.Dispose();
    }

    public override void _Process(double delta)
    {
        if (!double.IsFinite(delta) || delta <= 0)
        {
            return;
        }

        if (_paused)
        {
            PresentActivePlay(0);
            return;
        }

        ExhibitionSnapshot snap = _bundle.Match.Snapshot;
        if (IsPresentingKick)
        {
            AdvanceKickPresentation(delta);
            return;
        }

        if (_finishSeconds > 0)
        {
            _finishSeconds = Math.Max(0, _finishSeconds - (float)delta);
            PresentActivePlay(delta);
            return;
        }

        if ((_phaseHoldSeconds > 0 || HoldingForAfterPlay(snap.Phase)) &&
            snap.Phase is ExhibitionPhase.BetweenPlays or ExhibitionPhase.QuarterBreak)
        {
            _phaseHoldSeconds = Math.Max(0, _phaseHoldSeconds - delta);
            PresentActivePlay(delta);
            return;
        }

        // The unit is still jogging out of the huddle: step the authority later rather than let an AI snap (two seconds
        // into PreSnap) cut the speed-capped break short. Presentation-only and capped, like the between-play holds.
        if (HoldingForBreak(snap.Phase))
        {
            _breakHoldSeconds += delta;
            FastForwardBreakClock(snap, delta);
            PresentActivePlay(delta);
            return;
        }

        _breakHoldSeconds = 0;
        _fastForwardAccumulator = 0;

        // Pause automatic ticking while waiting on human modal/menu choices (play clock still ticks in PlaySelection/PreSnap!).
        bool holdForModal = snap.Phase is ExhibitionPhase.Halftime or ExhibitionPhase.Final ||
            (snap.Phase is ExhibitionPhase.CoinToss or ExhibitionPhase.OvertimeCoinToss &&
             (ControlOf(TeamSide.Away) == ControlMode.Human ||
              _overviewTarget is not null && snap.Phase == ExhibitionPhase.OvertimeCoinToss));

        if (!holdForModal)
        {
            _tickAccumulator = Math.Min(_tickAccumulator + delta * ExhibitionMatch.TickRateHz, MaxTicksPerFrame);
            for (int i = 0; i < MaxTicksPerFrame && _tickAccumulator >= 1.0; i++)
            {
                AdvanceOneAuthoritativeTick(_presentationEnabled);
                _tickAccumulator -= 1.0;
                ExhibitionPhase phaseNow = _bundle.Match.Snapshot.Phase;
                if (phaseNow is ExhibitionPhase.Halftime or ExhibitionPhase.Final || _phaseHoldSeconds > 0 ||
                    _finishSeconds > 0 || IsPresentingKick || HoldingForAfterPlay(phaseNow) || HoldingForBreak(phaseNow))
                {
                    _tickAccumulator = 0;
                    break;
                }
            }
        }

        PresentActivePlay(delta);
    }

    public override void _Input(InputEvent @event)
    {
        _gamepadReceiverPrompts = PracticeInput.ReceiverPromptDevice(@event) ?? _gamepadReceiverPrompts;
        ExhibitionSnapshot inputSnap = _bundle.Match.Snapshot;
        if (!_paused && !_kickMeter.IsActive && !_hud.IsCoinTossVisible && !_hud.IsPenaltyPromptVisible &&
            !_hud.IsHalftimeVisible && !_hud.IsPostgameVisible &&
            inputSnap.Phase == ExhibitionPhase.PreSnap &&
            (_playCaller.HandleOffenseAdjustmentInput(@event) ||
                IsDefenderStepAvailable(inputSnap) && TryHandleDefenderStepInput(@event, inputSnap)))
        {
            GetViewport().SetInputAsHandled();
            return;
        }

        if (_paused || !@event.IsPressed() || @event.IsEcho() ||
            @event is not (InputEventKey { PhysicalKeycode: Key.Enter or Key.Space } or
                InputEventJoypadButton { ButtonIndex: JoyButton.A }))
        {
            return;
        }

        if (_presentedKick is not null || _kickPresentation is { PlayingKickoff: true, OutcomeVisible: true })
        {
            FinishKickPresentation();
        }
        else if (_finishSeconds > 0)
        {
            SkipAfterPlay();
        }
        else if (inputSnap.Phase == ExhibitionPhase.BetweenPlays && _afterPlay is { Skipped: false })
        {
            AdvancePresentationPhase();
        }
        else
        {
            return;
        }

        GetViewport().SetInputAsHandled();
    }

    /// <summary>
    /// The between-play hold lets players finish getting up or celebrating before the next setup.
    /// </summary>
    // A hurried break can carry a unit from deep downfield to the line at a capped sprint; let it finish.
    private const double MaxBreakHoldSeconds = 8.0;
    private const double MaxDeferredBreakSeconds = 1.5;
    private double _breakHoldSeconds;

    /// <summary>
    /// A human's called play fast-forwards to the snap: the break plays back faster (players visibly hurry to their
    /// marks; a long break from far downfield faster still, aiming at <see cref="TargetBreakRealSeconds"/> on screen)
    /// while the authority's pre-snap clocks run <see cref="FastForwardClockRate"/> times real time to stand in for
    /// the time a real unit spends getting set.
    /// </summary>
    internal const float MinBreakPlaybackRate = 1.8f;
    internal const float MaxBreakPlaybackRate = 3f;
    internal const float TargetBreakRealSeconds = 2f;
    internal const double FastForwardClockRate = 8.0;
    /// <summary>The fast-forward never takes the play clock below this; whoever snaps keeps real time to do it.</summary>
    internal const int FastForwardPlayClockFloorTicks = 10 * ExhibitionMatch.TickRateHz;
    /// <summary>An AI offense snaps two seconds into PreSnap (one in hurry-up); stay this far short of it.</summary>
    private const int AiSnapMarginTicks = 6;
    private const int MaxFastForwardTicksPerFrame = 16;
    private double _fastForwardAccumulator;
    private long _preSnapStartTick;

    /// <summary>
    /// A human calls plays: the caller opens after the whistle beat instead of waiting for the after-play to settle
    /// and the unit to reach its huddle. An AI-only game keeps the full between-play pace.
    /// </summary>
    private bool EarlyCaller => _presentationEnabled &&
        (ControlOf(TeamSide.Home) == ControlMode.Human || ControlOf(TeamSide.Away) == ControlMode.Human);

    private bool HoldingForBreak(ExhibitionPhase phase) =>
        _presentationEnabled && phase == ExhibitionPhase.PreSnap && _breakHoldSeconds < MaxBreakHoldSeconds &&
        (_breakDeferred || _huddle is { Breaking: true, Complete: false });

    /// <summary>
    /// Runs the authority faster than real time while a human's call breaks to the line, so the play clock (and a
    /// running game clock) drains as if the unit had taken the usual time to get set. Only the authority's own ticks
    /// move the clocks: nothing here writes match state. It stops at the play-clock floor, and against an AI offense
    /// it spreads what is left of the AI's two-second ready window over the rest of the break so the AI cannot snap
    /// before its unit is on the line.
    /// </summary>
    private void FastForwardBreakClock(ExhibitionSnapshot snap, double delta)
    {
        if (!EarlyCaller || snap.HurryUpActive || !snap.PlayClock.Running || snap.Phase != ExhibitionPhase.PreSnap)
        {
            _fastForwardAccumulator = 0;
            return;
        }

        long budget = snap.PlayClock.RemainingTicks - FastForwardPlayClockFloorTicks;
        double rate = FastForwardClockRate;
        if (ControlOf(snap.Possession) == ControlMode.Ai)
        {
            long aiBudget = 2L * ExhibitionMatch.TickRateHz - AiSnapMarginTicks - (snap.GameTick.Value - _preSnapStartTick);
            budget = Math.Min(budget, aiBudget);
            rate = Math.Min(rate, Math.Max(0, aiBudget) / Math.Max(0.05, BreakRemainingSeconds()) / ExhibitionMatch.TickRateHz);
        }

        if (budget < 1)
        {
            _fastForwardAccumulator = 0;
            return;
        }

        _fastForwardAccumulator = Math.Min(_fastForwardAccumulator + delta * rate * ExhibitionMatch.TickRateHz,
            MaxFastForwardTicksPerFrame);
        for (int i = 0; i < MaxFastForwardTicksPerFrame && _fastForwardAccumulator >= 1.0 && budget >= 1; i++, budget--)
        {
            AdvanceOneAuthoritativeTick(presentTransitions: true);
            _fastForwardAccumulator -= 1.0;
            if (_bundle.Match.Snapshot.Phase != ExhibitionPhase.PreSnap)
            {
                _fastForwardAccumulator = 0;
                break;
            }
        }
    }

    /// <summary>How much faster than its own timeline a break plays back (1 unless a human called the play).</summary>
    internal float BreakPlaybackRate(ExhibitionHuddleTransition transition) => transition.Breaking && EarlyCaller
        ? Math.Clamp(transition.DurationSeconds / TargetBreakRealSeconds, MinBreakPlaybackRate, MaxBreakPlaybackRate)
        : 1f;

    /// <summary>Real seconds until the break reaches the line (an estimate while it is still deferred).</summary>
    private double BreakRemainingSeconds() => _huddle is { Breaking: true } breaking
        ? Math.Max(0f, breaking.DurationSeconds - breaking.ElapsedSeconds) / BreakPlaybackRate(breaking)
        : Math.Max(0, MaxDeferredBreakSeconds - _breakHoldSeconds) + 1.5;

    private bool HoldingForAfterPlay(ExhibitionPhase phase) =>
        phase == ExhibitionPhase.BetweenPlays && !EarlyCaller &&
        (_afterPlay is { Skipped: false } && (!_afterPlay.Settled || _afterPlayFromKick && _pendingGather) ||
         _huddle is { Breaking: false, Complete: false });

    public override void _UnhandledInput(InputEvent @event)
    {
        // Pre-snap right-stick nudges are analog motion events; every other motion event keeps the old filter.
        bool preSnapStick = @event is InputEventJoypadMotion &&
            _bundle.Match.Snapshot.Phase == ExhibitionPhase.PreSnap;
        if (!@event.IsPressed() && !preSnapStick && !PlayControls.IsThrowReleaseEvent(@event, out _))
        {
            return;
        }

        if (@event.IsPressed() && !@event.IsEcho())
        {
            bool pausePressed = @event is InputEventKey { PhysicalKeycode: Key.Escape } ||
                @event is InputEventJoypadButton { ButtonIndex: JoyButton.Start };
            if (pausePressed && !_kickMeter.IsActive && !_hud.IsCoinTossVisible && !_hud.IsPostgameVisible)
            {
                TogglePause();
                GetViewport().SetInputAsHandled();
                return;
            }
        }

        if (_paused || _kickMeter.IsActive || _hud.IsCoinTossVisible || _hud.IsPenaltyPromptVisible ||
            _hud.IsHalftimeVisible || _hud.IsPostgameVisible)
        {
            return;
        }

        ExhibitionSnapshot snap = _bundle.Match.Snapshot;
        if (snap.KickLive is { } liveKick)
        {
            HandleLiveKickInput(@event, snap, liveKick);
            return;
        }

        if (snap.Phase is ExhibitionPhase.BetweenPlays or ExhibitionPhase.QuarterBreak)
        {
            if (@event.IsPressed() && !@event.IsEcho() &&
                (@event is InputEventKey { PhysicalKeycode: Key.Enter or Key.Space } ||
                 @event is InputEventJoypadButton { ButtonIndex: JoyButton.A }))
            {
                AdvancePresentationPhase();
                GetViewport().SetInputAsHandled();
            }

            return;
        }

        if (snap.Phase == ExhibitionPhase.PreSnap)
        {
            HandlePreSnapInput(@event, snap);
            return;
        }

        if (snap.Phase == ExhibitionPhase.LivePlay && !snap.DownDistance.IsKickoff)
        {
            HandleLivePlayInput(@event, snap);
        }
    }

    /// <summary>Advances one authoritative tick and updates visuals/UI. Also callable by ExhibitionChecks.</summary>
    public ExhibitionCommit AdvanceOneAuthoritativeTick()
    {
        _finishSeconds = 0;
        _phaseHoldSeconds = 0;
        if (_presentedKick is not null)
        {
            FinishKickPresentation();
        }
        else if (_kickPresentation is { PlayingKickoff: true } kickoffView)
        {
            kickoffView.Hide();
        }

        FinishHuddleBreak();
        _huddle = null;
        _huddlePose = null;
        _huddlePoseOffense = null;
        _pendingGather = false;
        _gatherWithKickActors = false;
        _breakDeferred = false;
        DiscardBallRelay();
        DiscardAfterPlay();
        return AdvanceOneAuthoritativeTick(presentTransitions: false);
    }

    private ExhibitionCommit AdvanceOneAuthoritativeTick(bool presentTransitions)
    {
        ExhibitionSnapshot before = _bundle.Match.Snapshot;
        if (_queuedSnap is { } queued && _huddle is not { Breaking: true } && !_breakDeferred)
        {
            // A pre-snap adjustment may already own this tick's command slot.
            if (queued != (before.MatchId, before.PlayNumber, before.Possession) ||
                before.Phase != ExhibitionPhase.PreSnap ||
                TrySubmitGameCommand(queued.Team, ExhibitionCommandKind.Snap))
            {
                _queuedSnap = null;
            }
        }

        if (before.KickLive is { } liveKick)
        {
            SubmitLiveKickInputs(before, liveKick);
        }
        else if (before.Phase == ExhibitionPhase.LivePlay)
        {
            SubmitLiveHumanInputs(before);
        }

        ExhibitionCommit commit = _bundle.Match.AdvanceOneTick(out StepResult? playStep);
        HandleCommit(commit, playStep, presentTransitions);
        return commit;
    }

    /// <summary>Submits a validated game-level command for the next authoritative tick.</summary>
    public bool TrySubmitGameCommand(
        TeamSide team,
        ExhibitionCommandKind kind,
        string? playId = null,
        CoinTossCall? tossCall = null,
        CoinTossChoice? tossChoice = null,
        KickIntent? kick = null,
        TryOption? tryOption = null,
        DefensiveStrengthCall? strengthCall = null,
        int? hotRouteSlot = null,
        RouteKind? hotRouteRoute = null,
        ProtectionSlide? protectionSlide = null,
        int? defenderPlayerId = null,
        FieldDirection? defenderAlignmentMeters = null,
        PlayMotion? motion = null,
        ReturnVariant? returnCall = null)
    {
        ExhibitionSnapshot snap = _bundle.Match.Snapshot;
        if (kind == ExhibitionCommandKind.Snap && (_huddle is { Breaking: true } || _breakDeferred) &&
            snap.Phase == ExhibitionPhase.PreSnap && team == snap.Possession)
        {
            _queuedSnap = (snap.MatchId, snap.PlayNumber, team);
            return true;
        }

        long nextSeq = checked(_gameCommandSeq[(int)team] + 1);
        var command = new ExhibitionCommand(
            SchemaVersion: 1,
            MatchId: snap.MatchId,
            Sequence: nextSeq,
            IntendedTick: new SimulationTick(checked(snap.GameTick.Value + 1)),
            Team: team,
            Kind: kind,
            PlayId: playId,
            TossCall: tossCall,
            TossChoice: tossChoice,
            Kick: kick,
            Try: tryOption)
        {
            StrengthCall = strengthCall,
            HotRouteSlot = hotRouteSlot,
            HotRouteRoute = hotRouteRoute,
            ProtectionSlide = protectionSlide,
            DefenderPlayerId = defenderPlayerId,
            DefenderAlignmentMeters = defenderAlignmentMeters,
            MotionSlot = motion?.Slot,
            MotionAlignmentMeters = motion?.AlignmentMeters,
            ReturnCall = returnCall
        };

        if (_bundle.Match.Submit(team, command))
        {
            _gameCommandSeq[(int)team] = nextSeq;
            if (kind == ExhibitionCommandKind.Snap)
            {
                _hud.HideBanner();
                _playView?.OnSnapAudio();
            }

            return true;
        }

        return false;
    }

    private void SkipAfterPlay()
    {
        _skipFinishBannerHold = _finishSeconds > 0;
        // A skip moves on: a later result card of the skipped play (score, penalty enforcement) still shows but
        // must not re-arm the between-play hold.
        _skippedHoldPlayNumber = _bundle.Match.Snapshot.PlayNumber;
        _finishSeconds = 0;
        _phaseHoldSeconds = 0;
        _afterPlay?.Skip();
    }

    private void AdvancePresentationPhase()
    {
        SkipAfterPlay();
        TrySubmitGameCommand(HumanOrHome(), ExhibitionCommandKind.AdvancePhase);
    }

    private void WireUiCallbacks()
    {
        _hud.CoinTossSubmitted += (call, choice) =>
        {
            if (TrySubmitGameCommand(TeamSide.Away, ExhibitionCommandKind.ChooseCoinToss,
                tossCall: call, tossChoice: choice))
            {
                _hud.HideCoinToss();
            }
        };

        _hud.PenaltyDecisionSubmitted += accept =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            if (snap.PendingPenalties.IsDefaultOrEmpty)
            {
                return;
            }

            TeamSide deciding = OtherTeam(snap.PendingPenalties[0].OffendingTeam);
            if (TrySubmitGameCommand(deciding,
                accept ? ExhibitionCommandKind.AcceptPenalty : ExhibitionCommandKind.DeclinePenalty))
            {
                _hud.HidePenaltyPrompt();
            }
        };

        _hud.AdvancePhaseRequested += AdvancePresentationPhase;

        _hud.ResumeRequested += () => SetPaused(false);
        _hud.SettingsRequested += () => OpenSettingsRequested?.Invoke();
        _hud.MainMenuRequested += () => ReturnToMainMenuRequested?.Invoke();
        _hud.RematchRequested += PerformRematch;
        _hud.ExportReportRequested += ExportBoxScoreJson;

        _playCaller.OffensePlaySelected += playId =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            _pendingHumanKick = null;
            if (snap.Phase == ExhibitionPhase.PlaySelection && snap.DownDistance.IsTryAttempt &&
                !_tryChoicePromptedForPlay)
            {
                // The try sheet lists the extra point next to the playbook: any scrimmage play goes for two. The
                // two-point choice commits first and the play follows on a later sync (FlushQueuedCallerCommands).
                if (TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.ChooseTryOption,
                        tryOption: TryOption.TwoPoint))
                {
                    _tryChoicePromptedForPlay = true;
                    _pendingTwoPointPlayId = playId;
                    _playCaller.HideAll();
                }

                return;
            }

            TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.SelectOffensePlay, playId: playId);
        };

        _playCaller.DefensePlaySelected += playId =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            if (snap.DownDistance.IsTryAttempt)
            {
                _patDefensePromptedForPlay = true;
            }

            TrySubmitGameCommand(OtherTeam(snap.Possession), ExhibitionCommandKind.SelectDefensePlay, playId: playId);
        };

        _playCaller.AudibleRequested += playId =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            if (TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.Audible, playId: playId))
            {
                _hud.ShowBanner("AUDIBLE!", playId.Replace('-', ' ').ToUpperInvariant(),
                    new Color(TeamFor(snap.Possession).PrimaryColorHex), 1.2);
            }
        };

        _playCaller.HotRouteRequested += option =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            if (TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.HotRoute,
                hotRouteSlot: option.Slot, hotRouteRoute: option.Route))
            {
                _hud.ShowBanner("HOT ROUTE!", FormattableString.Invariant($"P{option.Slot + 1} {option.Route}"),
                    new Color(TeamFor(snap.Possession).PrimaryColorHex), 1.2);
            }
        };

        _playCaller.ProtectionSlideRequested += slide =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            if (TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.ProtectionSlide,
                protectionSlide: slide))
            {
                _hud.ShowBanner("PROTECTION SLIDE", slide.ToString().ToUpperInvariant(),
                    new Color(TeamFor(snap.Possession).PrimaryColorHex), 1.2);
            }
        };

        _playCaller.ManualMotionRequested += motion =>
        {
            TrySubmitGameCommand(_bundle.Match.Snapshot.Possession, ExhibitionCommandKind.ManualMotion, motion: motion);
        };

        _playCaller.ReturnCallRequested += call =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            TeamSide receiving = ReturningTeam(snap);
            if (TrySubmitGameCommand(receiving, ExhibitionCommandKind.ReturnCall, returnCall: call))
            {
                _hud.ShowBanner("RETURN CALL", ExhibitionPlayCallerUi.ReturnCallLabel(call),
                    new Color(TeamFor(receiving).PrimaryColorHex), 1.2);
            }
        };

        _playCaller.TryOptionSelected += option =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            _tryChoicePromptedForPlay = true;
            if (TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.ChooseTryOption, tryOption: option))
            {
                if (option == TryOption.ExtraPoint)
                {
                    _pendingHumanKick = KickKind.ExtraPoint;
                }
            }
        };

        _playCaller.SpecialTeamsKickRequested += kind =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            if (kind is KickKind.Kickoff or KickKind.OnsideKick)
            {
                TeamSide kicking = snap.KickingTeam ?? snap.Possession;
                _playCaller.HideAll();
                _hud.ClearExpiredNotifications();
                _kickMeter.Open(snap, kind, kind == KickKind.OnsideKick ? "ONSIDE KICK" : "KICKOFF",
                    new Color(TeamFor(kicking).PrimaryColorHex));
                return;
            }

            // Punt or Field Goal: ExhibitionMatch allows them in PreSnap.
            if (snap.Phase == ExhibitionPhase.PreSnap)
            {
                OpenKickMeterFor(snap, kind);
            }
            else if (snap.Phase == ExhibitionPhase.PlaySelection)
            {
                _pendingHumanKick = kind;
                string fallbackPlay = _bundle.Match.OffensePlayIds[0];
                TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.SelectOffensePlay, playId: fallbackPlay);
            }
        };

        _playCaller.ReturnPlaySelected += call =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            TeamSide receiving = ReturningTeam(snap);
            if (!TrySubmitGameCommand(receiving, ExhibitionCommandKind.ReturnCall, returnCall: call))
            {
                return;
            }

            _hud.ShowBanner("RETURN CALL", ExhibitionPlayCallerUi.ReturnCallLabel(call),
                new Color(TeamFor(receiving).PrimaryColorHex), 1.2);
            // A punt return called from the fourth-down defense sheet is that defense's call: line up in the safe
            // look (fewest rushers) in case the offense goes for it. A kickoff needs no defense call.
            if (snap.Phase == ExhibitionPhase.PlaySelection && !snap.DownDistance.IsKickoff &&
                snap.SelectedDefensePlayId is null && receiving == OtherTeam(snap.Possession))
            {
                _pendingReturnDefenseCall = RepresentativePlaceKickDefenseCalls().Safe;
            }

            _playCaller.HideAll();
            _lastUiStateKey = null;
        };

        _playCaller.CallerSheetVisibilityChanged += visible => _hud.SetMatchStatsSuppressed(visible);

        _playCaller.TimeoutRequested += caller =>
        {
            // The caller reports the team it is showing; in human-vs-human the defense caller must charge the
            // defense, never the possession team whose count it does not display.
            if (ControlOf(caller) == ControlMode.Human)
            {
                TrySubmitGameCommand(caller, ExhibitionCommandKind.CallTimeout);
            }
        };

        _playCaller.SnapRequested += () =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            if (snap.Phase == ExhibitionPhase.PreSnap && ControlOf(snap.Possession) == ControlMode.Human)
            {
                TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.Snap);
            }
        };

        _playCaller.DefensiveStrengthRequested += call =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            if (snap.Phase == ExhibitionPhase.PreSnap && snap.DefensiveStrength is { Eligible: true } &&
                ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human)
            {
                TrySubmitGameCommand(OtherTeam(snap.Possession), ExhibitionCommandKind.SetDefensiveStrength,
                    strengthCall: call);
            }
        };

        _playCaller.DefenderSwitchRequested += () =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            if (snap.Phase == ExhibitionPhase.PreSnap && ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human)
            {
                SwitchDefender();
            }
        };

        _playCaller.FlipRequested += () =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            if ((snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap) &&
                ControlOf(snap.Possession) == ControlMode.Human)
            {
                TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.FlipOffensePlay);
            }
        };

        _playCaller.DefenderStepRequested += direction => TryStepDefender(direction);
        _playCaller.DefenderStepConfirmRequested += () => TryConfirmDefenderStep();

        _kickMeter.KickSubmitted += intent =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            TeamSide kicking = snap.KickingTeam ?? snap.Possession;
            _pendingHumanKick = null;
            TrySubmitGameCommand(kicking, ExhibitionCommandKind.KickIntent, kick: intent);
        };

        _kickMeter.KickCancelled += () =>
        {
            _pendingHumanKick = null;
            _lastUiStateKey = null;
            SyncUiAndWorld(_bundle.Match.Snapshot, force: true);
        };
    }

    private void PerformRematch()
    {
        SetPaused(false);
        ExhibitionSnapshot snap = _bundle.Match.Snapshot;
        if (snap.Phase == ExhibitionPhase.Final)
        {
            if (TrySubmitGameCommand(HumanOrHome(), ExhibitionCommandKind.Rematch))
            {
                Array.Clear(_gameCommandSeq);
                Array.Clear(_playCommandSeq);
                _activeRosterIdentities.Clear();
                _activePlayActors.Clear();
                _pendingHumanKick = null;
                _tryChoicePromptedForPlay = false;
                _pendingTwoPointPlayId = null;
                _pendingReturnDefenseCall = null;
                _lastUiStateKey = null;
                _lastPresentedPlayNumber = -1;
                _lastPresentedPhase = (ExhibitionPhase)(-1);
                _lastResultCueMatchId = -1;
                _lastResultCuePlayNumber = -1;
                _resultCueHistoryForCheck.Clear();
                _phaseHoldSeconds = 0;
                _finishSeconds = 0;
                _hud.ResetTransientState();
                AdvanceOneAuthoritativeTick();
            }
        }
        else
        {
            ReturnToMainMenuRequested?.Invoke();
        }
    }

    private void ExportBoxScoreJson()
    {
        ExhibitionBoxScore boxScore = _bundle.Stats.BuildBoxScore();
        string json = GameReportExporter.ExportJson(boxScore, _bundle.Match.Snapshot, _bundle.HomeTeam, _bundle.AwayTeam);
        string fileName = string.Create(CultureInfo.InvariantCulture,
            $"opengridiron-match-{boxScore.MatchId.Value}.json");
        string fullPath = ProjectSettings.GlobalizePath("user://" + fileName);
        try
        {
            File.WriteAllText(fullPath, json);
            _hud.SetExportStatus($"Exported box score JSON ({json.Length} bytes) -> {fullPath}");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            _hud.SetExportStatus($"Box score generated ({json.Length} bytes); disk write skipped: {error.Message}");
        }
    }

    private void TogglePause() => SetPaused(!_paused);

    private void SetPaused(bool paused)
    {
        if (_paused == paused)
        {
            return;
        }

        _paused = paused;
        _playView?.SetPaused(paused);
        _kickPresentation?.SetPaused(paused);

        if (paused)
        {
            // Suspend play caller first (captures prior focus & hides its layer) before showing Pause Menu.
            _playCaller.SetPausedSuspension(true);
            _hud.ShowPauseMenu(true);
        }
        else
        {
            // Hide Pause Menu first, then cleanly restore play caller visibility & exact prior focus.
            _hud.ShowPauseMenu(false);
            _playCaller.SetPausedSuspension(false);
        }
    }

    private void HandleCommit(ExhibitionCommit commit, StepResult? playStep, bool presentTransitions)
    {
        _lastStepEventsForCheck = playStep?.Events ?? Array.Empty<SimulationEvent>();
        ExhibitionSnapshot after = commit.After;
        if (commit.Before.Phase != ExhibitionPhase.LivePlay)
        {
            _playFacts.Clear();
        }

        if (playStep is not null)
        {
            foreach (SimulationEvent fact in playStep.Events)
            {
                if (fact.Kind is SimulationEventKind.CarrierDowned or SimulationEventKind.QuarterbackSacked or
                    SimulationEventKind.Touchdown or SimulationEventKind.Safety or SimulationEventKind.Interception or
                    SimulationEventKind.PassDefended or SimulationEventKind.PassReleased or
                    SimulationEventKind.CatchCompleted or SimulationEventKind.CatchFailed or SimulationEventKind.FumbleForced or
                    SimulationEventKind.BallRecovered or SimulationEventKind.BallOut)
                {
                    _playFacts.Add(fact);
                }
            }
        }

        if (presentTransitions && after.KickLive is { } live)
        {
            PresentLiveKick(commit, live);
            return;
        }

        bool finishedLiveKick = presentTransitions && _previousLiveKick is not null;
        if (finishedLiveKick)
        {
            if (commit.Before.Phase == ExhibitionPhase.DeadBall &&
                _previousLiveKick?.Outcome?.ResultKind == KickResultKind.Good && _liveKickHoldSeconds > 0)
            {
                // Publish the points on the normal ruling tick while keeping the kick camera up for the ball.
                _scoredKickCommit = commit;
                _hud.UpdateScoreboard(after, _bundle.HomeTeam, _bundle.AwayTeam);
                _hud.UpdateMatchStats(after, _bundle.Stats.BuildBoxScore(), _bundle.Stats.GetActiveDrive(),
                    _bundle.HomeTeam, _bundle.AwayTeam);
                return;
            }

            FinishLiveKickPresentation(commit);
        }

        if (presentTransitions && _bundle.Match.CurrentKickoff is { ElapsedTicks: 0 } kickoff)
        {
            PrepareKickPresentation();
            ExhibitionKickPresentation kickView = KickView(commit.Before);
            kickView.StartKickoff(commit.Before, kickoff);
            _scrimmageMarkers.Update(after);
            _hud.UpdateScoreboard(after, _bundle.HomeTeam, _bundle.AwayTeam);
            _hud.UpdateMatchStats(after, _bundle.Stats.BuildBoxScore(), _bundle.Stats.GetActiveDrive(),
                _bundle.HomeTeam, _bundle.AwayTeam);
            return;
        }

        if (presentTransitions && !finishedLiveKick && commit.Play?.Kick is { } kick &&
            (kick.Kind != KickKind.Kickoff || commit.Before.Phase != ExhibitionPhase.PenaltyEnforcement))
        {
            StartKickPresentation(commit, kick);
            return;
        }

        PresentCommittedCues(commit, presentTransitions);
        bool whistle = presentTransitions && commit.Before.Phase == ExhibitionPhase.LivePlay &&
            after.Phase == ExhibitionPhase.DeadBall;
        if (presentTransitions && _afterPlay is { Skipped: false } && commit.Before.Phase == ExhibitionPhase.DeadBall &&
            after.Phase == ExhibitionPhase.BetweenPlays)
        {
            // Keep a short beat between the whistle and the huddle so the camera can glide over instead of cutting.
            _phaseHoldSeconds = Math.Max(_phaseHoldSeconds, AfterPlayMinimumHoldSeconds);
            BeginAfterPlayCameraGlide(after);
        }

        if (after.Phase == ExhibitionPhase.PreSnap && commit.Before.Phase != ExhibitionPhase.PreSnap)
        {
            _preSnapStartTick = after.GameTick.Value;
        }

        bool returnedToCallerForTimeout = commit.Before.Phase == ExhibitionPhase.PreSnap &&
            after.Phase == ExhibitionPhase.PlaySelection &&
            commit.Events.Any(static ev => ev.Kind == ExhibitionEventKind.TimeoutCalled);
        if (after.Phase != ExhibitionPhase.PreSnap)
        {
            _queuedSnap = null;
            if (after.Phase == ExhibitionPhase.LivePlay &&
                (_huddle is { Breaking: true, Complete: false } || _breakDeferred))
            {
                // An authoritative AI snap can beat a long reform. Hide the handoff to live actors.
                HideSceneReset();
                _breakDeferred = false;
                FinishHuddleBreak();
            }
            else if (_huddle is { Breaking: true } && !returnedToCallerForTimeout)
            {
                _huddle = null;
                _huddlePose = null;
                _huddlePoseOffense = null;
            }
        }

        if (_skipFinishBannerHold || !presentTransitions)
        {
            _phaseHoldSeconds = 0;
            _skipFinishBannerHold = false;
        }

        // The ruling may change possession while still publishing the old play's runner.
        // That snapshot belongs to the whistle actors until the next formation is committed.
        if (after.ActivePlaySnapshot is { } activeSnap &&
            after.Phase is ExhibitionPhase.PreSnap or ExhibitionPhase.LivePlay or ExhibitionPhase.DeadBall)
        {
            EnsurePlayViewBound(after, activeSnap);
        }

        if (commit.Events.Any(static ev => ev.Kind == ExhibitionEventKind.RepositionDefender))
        {
            _repositionUsed = (after.MatchId, after.PlayNumber);
            _hud.ShowBanner("DEFENDER STEPPED", "Alignment committed", new Color(TeamFor(OtherTeam(after.Possession)).PrimaryColorHex), 1.6);
            _playView?.OnUiSound(PlayUiSound.Select);
        }

        if (playStep is { } step && _currentPlaySnapshot is { } previous)
        {
            _livePlayTicks++;
            _previousPlaySnapshot = previous;
            _currentPlaySnapshot = step.Snapshot;
            // At the whistle the after-play carries the committed velocities on, so locomotion is not told to stop.
            RefreshPlayMotions(snap: false, holdMotion: whistle);
            _playView?.Commit(step, previous, _motions);
            ApplyPlayActorCues(after, step.Snapshot);
        }

        if (whistle)
        {
            // The ruling is not committed until the whistle beat ends, so read the play's own facts here.
            bool tackled = _playFacts.Any(static ev =>
                ev.Kind is SimulationEventKind.CarrierDowned or SimulationEventKind.QuarterbackSacked);
            _finishSeconds = tackled ? 1.55f : 1.1f;
            _pendingGather = true;
            if (!BeginAfterPlay(commit))
            {
                PresentCommitReactions(commit);
            }
        }
        else if (_afterPlay is null && commit.Play is { Kick: null })
        {
            PresentCommitReactions(commit);
        }

        if (returnedToCallerForTimeout)
        {
            BeginTimeoutHuddle(presentTransitions);
        }

        if (presentTransitions && _pendingGather && after.Phase == ExhibitionPhase.PlaySelection && !after.DownDistance.IsKickoff)
        {
            bool changedEnds = commit.Before.Phase == ExhibitionPhase.QuarterBreak &&
                commit.Before.DownDistance.AttackSign != after.DownDistance.AttackSign;
            // With the caller already open, players still getting up or celebrating finish first; the gather then
            // starts from where they stand (PresentActivePlay).
            if (changedEnds || _afterPlay is not { Skipped: false, Settled: false })
            {
                BeginHuddleGather(after, changedEnds, maxSeconds: _afterPlayFromKick ? 4.5f : 3.0f);
                _pendingGather = false;
            }
        }

        // Keep the safety or try celebration (including a failed try's dead ball) through the ruling.
        bool finishingBeforeKickoff = after.Phase == ExhibitionPhase.BetweenPlays;
        if (after.Phase is ExhibitionPhase.Halftime or ExhibitionPhase.Final or ExhibitionPhase.CoinToss or
            ExhibitionPhase.OvertimeCoinToss || after.DownDistance.IsKickoff && !finishingBeforeKickoff)
        {
            _pendingGather = false;
            _breakDeferred = false;
            _huddle = null;
            _huddlePose = null;
            DiscardBallRelay();
            if (after.Phase is ExhibitionPhase.Halftime or ExhibitionPhase.Final or ExhibitionPhase.CoinToss or
                ExhibitionPhase.OvertimeCoinToss)
            {
                PositionOverviewCamera(after);
            }

            DiscardAfterPlay();
        }

        SyncUiAndWorld(after, force: false);
    }

    /// <summary>
    /// A timeout after the call drops both called plays: clear the pending kick and 4th-down choice so the caller
    /// asks again, and walk the unit on screen (scrimmage formation or kick alignment) back into the huddle.
    /// </summary>
    private void BeginTimeoutHuddle(bool presentTransitions)
    {
        _pendingHumanKick = null;
        _kickMeter.Close();
        _pendingTwoPointPlayId = null;
        _pendingReturnDefenseCall = null;
        _lastUiStateKey = null;
        _huddle = null;
        if (_kickPresentation is { Showing: true, Playing: false } kickView)
        {
            _huddlePose = kickView.CapturePoses();
            _huddlePoseOffense = kickView.Team;
            _gatherWithKickActors = true;
        }

        _pendingGather = presentTransitions;
    }

    private void PresentCommittedCues(ExhibitionCommit commit, bool presentTransitions)
    {
        if (commit.Play is not null)
        {
            int matchId = commit.After.MatchId.Value;
            int playNumber = commit.After.PlayNumber;
            if (_lastResultCueMatchId == matchId && _lastResultCuePlayNumber == playNumber)
            {
                return;
            }

            ExhibitionResultCue? playCue = ExhibitionResultCueProjector.ProjectPlayCue(
                commit, _bundle.Stats.BuildBoxScore(), _bundle.HomeTeam, _bundle.AwayTeam);
            if (playCue is not null)
            {
                RecordAndShowResultCue(playCue, presentTransitions);
            }

            return;
        }

        ExhibitionResultCue? eventCue = ExhibitionResultCueProjector.ProjectEventCue(
            commit, _bundle.HomeTeam, _bundle.AwayTeam);
        if (eventCue is not null)
        {
            _hud.ShowResultCue(eventCue);
            if (presentTransitions && eventCue.HoldSeconds > 0)
            {
                _phaseHoldSeconds = Math.Max(_phaseHoldSeconds, eventCue.HoldSeconds);
            }
        }
    }

    private void RecordAndShowResultCue(ExhibitionResultCue cue, bool presentTransitions)
    {
        _lastResultCueMatchId = cue.MatchId;
        _lastResultCuePlayNumber = cue.PlayNumber;
        _resultCueHistoryForCheck.Add(cue);
        _hud.ShowResultCue(cue);
        if (presentTransitions && cue.HoldSeconds > 0 && cue.PlayNumber != _skippedHoldPlayNumber)
        {
            _phaseHoldSeconds = Math.Max(_phaseHoldSeconds, cue.HoldSeconds);
        }

        float crowdIntensity = cue.Category switch
        {
            ResultCueCategory.Touchdown or ResultCueCategory.Safety => 1.0f,
            ResultCueCategory.Interception or ResultCueCategory.FumbleLost or ResultCueCategory.TurnoverOnDowns => 0.90f,
            ResultCueCategory.FieldGoalGood or ResultCueCategory.Sack => 0.72f,
            ResultCueCategory.FirstDown or ResultCueCategory.ExtraPointGood or ResultCueCategory.TwoPointGood => 0.45f,
            _ => 0f
        };
        if (crowdIntensity > 0f)
        {
            _stadiumAudio.OnCrowdSwell(crowdIntensity);
        }
    }

    private void SyncUiAndWorld(ExhibitionSnapshot snap, bool force)
    {
        ExhibitionBoxScore boxScore = _bundle.Stats.BuildBoxScore();
        DriveSummary? activeDrive = _bundle.Stats.GetActiveDrive();
        _hud.UpdateScoreboard(snap, _bundle.HomeTeam, _bundle.AwayTeam);
        _hud.UpdateMatchStats(snap, boxScore, activeDrive, _bundle.HomeTeam, _bundle.AwayTeam);
        _scrimmageMarkers.Update(snap);
        bool viewingDefense = ControlOf(snap.Possession) == ControlMode.Ai &&
            ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human;
        _strengthCue?.Sync(snap, viewingDefense);
        _stadiumAudio.UpdatePreSnapCrowdBuild(snap);
        RefreshPreSnapReposition(snap);
        if (snap.PlayNumber != _lastPresentedPlayNumber)
        {
            _lastPresentedPlayNumber = snap.PlayNumber;
            _tryChoicePromptedForPlay = false;
            _patDefensePromptedForPlay = false;
            _pendingTwoPointPlayId = null;
            _pendingReturnDefenseCall = null;
        }

        FlushQueuedCallerCommands(snap);

        if (snap.ActivePlaySnapshot is { } activeSnap &&
            snap.Phase is ExhibitionPhase.PreSnap or ExhibitionPhase.LivePlay or ExhibitionPhase.DeadBall)
        {
            EnsurePlayViewBound(snap, activeSnap);
        }
        else if (!IsPresentingKick && PreviewKickKind(snap) is null && _huddle is null &&
                 snap.Phase is ExhibitionPhase.Halftime or ExhibitionPhase.Final or ExhibitionPhase.CoinToss or
                     ExhibitionPhase.OvertimeCoinToss or ExhibitionPhase.PenaltyEnforcement or ExhibitionPhase.QuarterBreak)
        {
            PositionOverviewCamera(snap);
        }

        long callerSeconds = snap.Phase == ExhibitionPhase.PlaySelection && !snap.DownDistance.IsKickoff
            ? (snap.GameClock.RemainingTicks + ExhibitionMatch.TickRateHz - 1) / ExhibitionMatch.TickRateHz
            : 0;
        string uiKey = string.Create(CultureInfo.InvariantCulture,
            $"{snap.Phase}|{snap.Possession}|{snap.SelectedOffensePlayId}|{snap.SelectedDefensePlayId}|" +
            $"{snap.DownDistance.IsKickoff}|{snap.DownDistance.IsTryAttempt}|{_tryChoicePromptedForPlay}|" +
            $"{_patDefensePromptedForPlay}|{_pendingTwoPointPlayId}|{_pendingReturnDefenseCall}|{callerSeconds}|" +
            $"{_pendingHumanKick}|{_kickMeter.IsActive}|{snap.PendingPenalties.Length}|" +
            $"{snap.Score.HomeTimeouts}|{snap.Score.AwayTimeouts}|{snap.PlayNumber}|" +
            $"{snap.DefensiveStrength?.Call}|{snap.DefensiveStrength?.Eligible}|" +
            $"{snap.ProtectionSlide}|{snap.HotRoute?.Slot}|{snap.HotRoute?.Route}|{snap.HotRoute?.DepthMeters}|" +
            $"{snap.ReturnCall}|{snap.OffenseFlip?.PlayId}|" +
            $"{(snap.Phase == ExhibitionPhase.PreSnap ? snap.ActivePlaySnapshot?.MatchId.Value : null)}");
        if (!force && uiKey == _lastUiStateKey && snap.Phase == _lastPresentedPhase)
        {
            return;
        }

        _lastUiStateKey = uiKey;
        _lastPresentedPhase = snap.Phase;

        // Expired phase banners must not linger under the next modal or kick meter.
        _hud.ClearExpiredNotifications();

        // Hide transient overlays before showing the phase-appropriate one.
        if (snap.Phase is not (ExhibitionPhase.CoinToss or ExhibitionPhase.OvertimeCoinToss))
        {
            _hud.HideCoinToss();
        }

        if (snap.Phase != ExhibitionPhase.PenaltyEnforcement)
        {
            _hud.HidePenaltyPrompt();
        }

        if (snap.Phase != ExhibitionPhase.Halftime)
        {
            _hud.HideHalftime();
        }

        if (snap.Phase != ExhibitionPhase.Final)
        {
            _hud.HidePostgame();
        }

        _returnCardsOffered = false;
        switch (snap.Phase)
        {
            case ExhibitionPhase.CoinToss:
            case ExhibitionPhase.OvertimeCoinToss:
                _playCaller.HideAll();
                _kickMeter.Close();
                if (ControlOf(TeamSide.Away) == ControlMode.Human)
                {
                    _hud.ShowCoinToss(_bundle.AwayTeam, snap.Phase == ExhibitionPhase.OvertimeCoinToss);
                }

                break;

            case ExhibitionPhase.PlaySelection:
                if (_presentationEnabled && !snap.DownDistance.IsKickoff && _huddle is null && _afterPlay is null &&
                    PreviewKickKind(snap) is null)
                {
                    _overviewCamera.Fov = ExhibitionHuddleTransition.BetweenPlayFovDegrees;
                    _overviewCamera.GlobalTransform = ExhibitionHuddleTransition.CameraAt(snap.DownDistance, snap.BallSpotYMeters, _overviewOpen);
                    _overviewCamera.MakeCurrent();
                }

                if (snap.DownDistance.IsKickoff)
                {
                    TeamSide kicking = snap.KickingTeam ?? snap.Possession;
                    if (ControlOf(kicking) == ControlMode.Human && !_kickMeter.IsActive)
                    {
                        bool trailing = kicking == TeamSide.Home
                            ? snap.Score.HomeScore < snap.Score.AwayScore
                            : snap.Score.AwayScore < snap.Score.HomeScore;
                        _playCaller.ShowKickoffSelection(
                            snap, kicking, TeamFor(kicking), trailing,
                            _bundle.Match.GetTeamCondition(kicking),
                            ExhibitionResultCueProjector.FormatCallerStatsSummary(
                                snap, kicking, isOffense: true, boxScore, activeDrive, _bundle.HomeTeam, _bundle.AwayTeam));
                    }
                    else if (!TryShowReturnSheet(snap, kickoff: true))
                    {
                        _playCaller.HideAll();
                    }
                }
                else if (snap.DownDistance.IsTryAttempt && ControlOf(snap.Possession) == ControlMode.Human &&
                         !_tryChoicePromptedForPlay)
                {
                    TeamSide offTeam = snap.Possession;
                    _playCaller.ShowPlaySelection(snap, offTeam, isOffense: true, TeamFor(offTeam),
                        CommittedOffenseBook(snap), _bundle.Match.DefensePlaybook, showTryChoice: true,
                        _bundle.Match.GetTeamCondition(offTeam),
                        play => _bundle.Match.PreviewLineup(offTeam, play, isOffense: true),
                        ExhibitionResultCueProjector.FormatCallerStatsSummary(
                            snap, offTeam, isOffense: true, boxScore, activeDrive, _bundle.HomeTeam, _bundle.AwayTeam));
                }
                else if (snap.DownDistance.IsTryAttempt && !_patDefensePromptedForPlay &&
                         ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human)
                {
                    TeamSide defense = OtherTeam(snap.Possession);
                    _playCaller.ShowTryDefenseSelection(snap, defense, TeamFor(defense),
                        _bundle.Match.GetPlaceKickDefense("field-goal-block"),
                        _bundle.Match.GetPlaceKickDefense("field-goal-safe"),
                        _bundle.Match.GetTeamCondition(defense),
                        ExhibitionResultCueProjector.FormatCallerStatsSummary(
                            snap, defense, isOffense: false, boxScore, activeDrive, _bundle.HomeTeam, _bundle.AwayTeam));
                }
                else if (_pendingHumanKick == KickKind.ExtraPoint && ControlOf(snap.Possession) == ControlMode.Human)
                {
                    _playCaller.HideAll();
                    if (!_kickMeter.IsActive)
                    {
                        OpenKickMeterFor(snap, KickKind.ExtraPoint);
                    }
                }
                else if (_pendingTwoPointPlayId is not null && ControlOf(snap.Possession) == ControlMode.Human)
                {
                    // The two-point play is on its way (FlushQueuedCallerCommands); never re-open the sheet for it.
                    _playCaller.HideAll();
                }
                else if (snap.SelectedOffensePlayId is null && ControlOf(snap.Possession) == ControlMode.Human)
                {
                    // Fourth down shows the full playbook with Punt and Field Goal pinned in front of it: there is no
                    // separate go-for-it step.
                    TeamSide offTeam = snap.Possession;
                    _playCaller.ShowPlaySelection(snap, offTeam, isOffense: true, TeamFor(offTeam),
                        CommittedOffenseBook(snap), _bundle.Match.DefensePlaybook, showTryChoice: false,
                        _bundle.Match.GetTeamCondition(offTeam),
                        play => _bundle.Match.PreviewLineup(offTeam, play, isOffense: true),
                        ExhibitionResultCueProjector.FormatCallerStatsSummary(
                            snap, offTeam, isOffense: true, boxScore, activeDrive, _bundle.HomeTeam, _bundle.AwayTeam),
                        specialTeamsKicks: FourthDownKicks(snap));
                }
                else if (_pendingHumanKick == KickKind.FieldGoal && snap.SelectedDefensePlayId is null &&
                         ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human)
                {
                    TeamSide defense = OtherTeam(snap.Possession);
                    (string blockCall, string safeCall) = RepresentativePlaceKickDefenseCalls();
                    _playCaller.ShowTryDefenseSelection(snap, defense, TeamFor(defense),
                        _bundle.Match.GetPlaceKickDefense("field-goal-block"),
                        _bundle.Match.GetPlaceKickDefense("field-goal-safe"),
                        _bundle.Match.GetTeamCondition(defense),
                        ExhibitionResultCueProjector.FormatCallerStatsSummary(
                            snap, defense, isOffense: false, boxScore, activeDrive, _bundle.HomeTeam, _bundle.AwayTeam),
                        fieldGoalBlockCallId: blockCall,
                        fieldGoalSafeCallId: safeCall);
                }
                else if (_pendingHumanKick == KickKind.Punt && snap.SelectedDefensePlayId is null &&
                         ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human)
                {
                    // A live punt ignores the defense call, so the human receiving team never sees the scrimmage
                    // caller (or the offense's placeholder personnel). A neutral call satisfies the authority and the
                    // receiving team picks its return on the return strip. The authority admits one command per tick,
                    // so this is submitted on the sync after the offense's kick choice has committed.
                    _playCaller.HideAll();
                    TrySubmitGameCommand(OtherTeam(snap.Possession), ExhibitionCommandKind.SelectDefensePlay,
                        playId: RepresentativePlaceKickDefenseCalls().Safe);
                }
                else if (_pendingReturnDefenseCall is not null && ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human)
                {
                    _playCaller.HideAll(); // The punt-return defense call is on its way (FlushQueuedCallerCommands).
                }
                else if (snap.SelectedDefensePlayId is null && ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human)
                {
                    // On fourth down the return calls sit in front of the defensive playbook; calling one lines the
                    // defense up in its safe look.
                    TeamSide defense = OtherTeam(snap.Possession);
                    bool offerReturns = snap.DownDistance is { Down: 4, IsTryAttempt: false } && snap.ReturnCall is null;
                    _returnCardsOffered = offerReturns;
                    _playCaller.ShowPlaySelection(snap, defense, isOffense: false, TeamFor(defense),
                        CommittedOffenseBook(snap), _bundle.Match.DefensePlaybook, showTryChoice: false,
                        _bundle.Match.GetTeamCondition(defense),
                        play => _bundle.Match.PreviewLineup(defense, play, isOffense: false),
                        ExhibitionResultCueProjector.FormatCallerStatsSummary(
                            snap, defense, isOffense: false, boxScore, activeDrive, _bundle.HomeTeam, _bundle.AwayTeam),
                        returnCalls: offerReturns
                            ? [ReturnVariant.Middle, ReturnVariant.Left, ReturnVariant.Right, ReturnVariant.FairCatch]
                            : null);
                }
                else if (TryShowReturnSheet(snap, kickoff: false))
                {
                    // A human punt is pending against a human receiving team: its return is called on the sheet.
                }
                else
                {
                    _playCaller.HideAll();
                }

                break;

            case ExhibitionPhase.PreSnap:
                if (snap.DownDistance.IsKickoff)
                {
                    TeamSide kicking = snap.KickingTeam ?? snap.Possession;
                    _playCaller.HideAll();
                    if (ControlOf(kicking) == ControlMode.Human && !_kickMeter.IsActive)
                    {
                        OpenKickMeterFor(snap, KickKind.Kickoff);
                    }
                    else
                    {
                        TryShowReturnSheet(snap, kickoff: true);
                    }
                }
                else if (_pendingHumanKick is { } kickKind && ControlOf(snap.Possession) == ControlMode.Human)
                {
                    _playCaller.HideAll();
                    if (!_kickMeter.IsActive)
                    {
                        OpenKickMeterFor(snap, kickKind);
                    }
                }
                else if (snap.ActivePlaySnapshot is null && _bundle.Match.PlannedAiKickKind is { } aiKick)
                {
                    // An AI punt or field goal lined up from the call. A human defense picks a block/safe look
                    // against the field goal; a punt is answered on the return strip.
                    TeamSide defense = OtherTeam(snap.Possession);
                    if (aiKick == KickKind.FieldGoal && snap.SelectedDefensePlayId is null &&
                        ControlOf(defense) == ControlMode.Human)
                    {
                        (string blockCall, string safeCall) = RepresentativePlaceKickDefenseCalls();
                        _playCaller.ShowTryDefenseSelection(snap, defense, TeamFor(defense),
                            _bundle.Match.GetPlaceKickDefense("field-goal-block"),
                            _bundle.Match.GetPlaceKickDefense("field-goal-safe"),
                            _bundle.Match.GetTeamCondition(defense),
                            ExhibitionResultCueProjector.FormatCallerStatsSummary(
                                snap, defense, isOffense: false, boxScore, activeDrive, _bundle.HomeTeam, _bundle.AwayTeam),
                            fieldGoalBlockCallId: blockCall,
                            fieldGoalSafeCallId: safeCall);
                    }
                    else if (aiKick != KickKind.Punt || !TryShowReturnSheet(snap, kickoff: false))
                    {
                        _playCaller.HideAll();
                    }
                }
                else
                {
                    bool humanOffense = ControlOf(snap.Possession) == ControlMode.Human;
                    bool humanDefense = ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human;
                    if (humanOffense || humanDefense)
                    {
                        TeamSide caller = humanOffense ? snap.Possession : OtherTeam(snap.Possession);
                        _playCaller.ShowPreSnapBar(snap, humanOffense, TeamFor(caller),
                            CommittedOffenseBook(snap), _bundle.Match.GetTeamCondition(caller),
                            audiblePlayIds: humanOffense ? _bundle.Match.GetAudibleOffensePlayIds() : null,
                            hotRouteOptions: humanOffense ? _bundle.Match.GetHotRouteOptions() : null,
                            canSlide: humanOffense && _bundle.Match.CanSetProtectionSlide(),
                            motion: humanOffense ? _bundle.Match.GetManualMotionOption() : null,
                            lineup: humanOffense ? _bundle.Match.ActiveOffenseLineup : null);
                    }
                    else
                    {
                        _playCaller.HideAll();
                    }
                }

                break;

            case ExhibitionPhase.LivePlay:
                _hud.HideBanner();
                _playCaller.HideAll();
                _kickMeter.Close();
                break;

            case ExhibitionPhase.PenaltyEnforcement:
                _playCaller.HideAll();
                _kickMeter.Close();
                if (!snap.PendingPenalties.IsDefaultOrEmpty)
                {
                    PenaltyFlag flag = snap.PendingPenalties[0];
                    TeamSide deciding = OtherTeam(flag.OffendingTeam);
                    _hud.ShowPenaltyPrompt(flag, TeamFor(flag.OffendingTeam), TeamFor(deciding),
                        ControlOf(deciding) == ControlMode.Human);
                }

                break;

            case ExhibitionPhase.Halftime:
                _hud.HideBanner();
                _playCaller.HideAll();
                _kickMeter.Close();
                _hud.ShowHalftime(snap, _bundle.Stats.BuildBoxScore(), _bundle.HomeTeam, _bundle.AwayTeam);
                break;

            case ExhibitionPhase.Final:
                _hud.HideBanner();
                _playCaller.HideAll();
                _kickMeter.Close();
                _hud.ShowPostgame(snap, _bundle.Stats.BuildBoxScore(), _bundle.HomeTeam, _bundle.AwayTeam,
                    ExhibitionMenuUi.LoadTeamLogoTexture(_bundle.HomeTeam),
                    ExhibitionMenuUi.LoadTeamLogoTexture(_bundle.AwayTeam));
                break;

            default:
                _playCaller.HideAll();
                break;
        }

        SyncReturnCallPanel(snap);
    }

    /// <summary>
    /// Shows the receiving human's return calls as a caller sheet when the return is still open and the caller is
    /// free: a kickoff the AI (or nobody yet) is kicking, or a punt already on its way. Returns false otherwise.
    /// </summary>
    private bool TryShowReturnSheet(ExhibitionSnapshot snap, bool kickoff)
    {
        TeamSide receiving = ReturningTeam(snap);
        // The kicking human's meter owns the screen; the strip stands in for the return then.
        if (snap.ReturnCall is not null || ControlOf(receiving) != ControlMode.Human ||
            snap.DownDistance.IsTryAttempt || _kickMeter.IsActive)
        {
            return false;
        }

        if (kickoff)
        {
            // A human kicking team's own kickoff sheet owns the caller while the kick is being chosen.
            if (snap.Phase == ExhibitionPhase.PlaySelection &&
                ControlOf(snap.KickingTeam ?? snap.Possession) == ControlMode.Human)
            {
                return false;
            }
        }
        else
        {
            bool puntComing = _bundle.Match.PlannedAiKickKind == KickKind.Punt || _pendingHumanKick == KickKind.Punt;
            // The authority opens the punt return on a fourth-down selection or any pre-snap punt look.
            if (!puntComing || (snap.Phase == ExhibitionPhase.PlaySelection && snap.DownDistance.Down != 4))
            {
                return false;
            }
        }

        _returnCardsOffered = true;
        _playCaller.ShowReturnCallSelection(snap, receiving, TeamFor(receiving), kickoff,
            _bundle.Match.GetTeamCondition(receiving));
        return true;
    }

    /// <summary>Kicks pinned in front of a fourth-down playbook: always the punt, the field goal when in range.</summary>
    private static KickKind[] FourthDownKicks(ExhibitionSnapshot snap) =>
        snap.DownDistance is { Down: 4, IsKickoff: false, IsTryAttempt: false }
            ? ExhibitionPlayCallerUi.EstimateFieldGoalYards(snap.DownDistance) <= 64
                ? [KickKind.Punt, KickKind.FieldGoal]
                : [KickKind.Punt]
            : [];

    /// <summary>
    /// Submits a caller command that waited for an earlier one (one queued command at a time): the play behind a
    /// two-point choice and the safe defense behind a punt-return call. Runs every sync until admitted or moot.
    /// </summary>
    private void FlushQueuedCallerCommands(ExhibitionSnapshot snap)
    {
        if (_pendingTwoPointPlayId is { } twoPointPlay)
        {
            if (snap.Phase != ExhibitionPhase.PlaySelection || !snap.DownDistance.IsTryAttempt ||
                snap.SelectedOffensePlayId is not null)
            {
                _pendingTwoPointPlayId = null;
            }
            else if (TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.SelectOffensePlay, playId: twoPointPlay))
            {
                _pendingTwoPointPlayId = null;
            }
        }

        if (_pendingReturnDefenseCall is { } defenseCall)
        {
            if (snap.Phase != ExhibitionPhase.PlaySelection || snap.SelectedDefensePlayId is not null)
            {
                _pendingReturnDefenseCall = null;
            }
            else if (TrySubmitGameCommand(OtherTeam(snap.Possession), ExhibitionCommandKind.SelectDefensePlay,
                         playId: defenseCall))
            {
                _pendingReturnDefenseCall = null;
            }
        }
    }

    /// <summary>
    /// Shows the #37 return strip independently of the kicking team's caller. The strip appears only while a
    /// return can still be called: kickoff selection or pre-snap, and a fourth-down selection or pre-snap punt look.
    /// </summary>
    private void SyncReturnCallPanel(ExhibitionSnapshot snap)
    {
        if (snap.Phase is not (ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap) ||
            snap.DownDistance.IsTryAttempt || _returnCardsOffered)
        {
            _playCaller.HideReturnSelection();
            return;
        }

        bool kickoff = snap.DownDistance.IsKickoff;
        if (!kickoff && snap.DownDistance.Down != 4)
        {
            _playCaller.HideReturnSelection();
            return;
        }

        // A committed field goal has no return to call; a "PUNT RETURN · FAIR CATCH" strip would misstate the play.
        if (!kickoff && (_pendingHumanKick == KickKind.FieldGoal || (_kickMeter.IsActive && _kickMeter.ActiveKind == KickKind.FieldGoal)))
        {
            _playCaller.HideReturnSelection();
            return;
        }

        TeamSide receiving = ReturningTeam(snap);
        if (ControlOf(receiving) != ControlMode.Human)
        {
            _playCaller.HideReturnSelection();
            return;
        }

        _playCaller.ShowReturnSelection(snap, TeamFor(receiving), kickoff, snap.ReturnCall,
            takeFocus: !_kickMeter.IsActive);
    }

    /// <summary>
    /// Scrimmage defense calls whose rusher counts map to the block (five or more rushers) and safe place-kick looks
    /// under the authority's place-kick translation. Chosen in ordinal id order so the mapping is stable.
    /// </summary>
    internal (string Block, string Safe) RepresentativePlaceKickDefenseCalls()
    {
        string? block = null;
        string? safe = null;
        int fewestRushers = int.MaxValue;
        foreach (PlayDefinition play in _bundle.Match.DefensePlaybook.Values.OrderBy(static p => p.Id, StringComparer.Ordinal))
        {
            int rushers = play.Assignments.Count(static a => a.Kind == AssignmentKind.Rush);
            if (rushers >= 5 && block is null)
            {
                block = play.Id;
            }

            if (rushers < 5 && rushers < fewestRushers)
            {
                fewestRushers = rushers;
                safe = play.Id;
            }
        }

        string fallback = _bundle.Match.DefensePlaybook.Keys.Order(StringComparer.Ordinal).First();
        return (block ?? fallback, safe ?? fallback);
    }

    private static TeamSide ReturningTeam(ExhibitionSnapshot snap) =>
        OtherTeam(snap.DownDistance.IsKickoff ? snap.KickingTeam ?? snap.Possession : snap.Possession);

    private void OpenKickMeterFor(ExhibitionSnapshot snap, KickKind kind)
    {
        if (_hud.IsCoinTossVisible)
        {
            _kickMeter.Close();
            return;
        }

        TeamSide kicking = snap.KickingTeam ?? snap.Possession;
        string title = kind switch
        {
            KickKind.FieldGoal => string.Create(CultureInfo.InvariantCulture,
                $"{ExhibitionPlayCallerUi.EstimateFieldGoalYards(snap.DownDistance)} YD FIELD GOAL"),
            KickKind.ExtraPoint => "EXTRA POINT (PAT)",
            KickKind.Punt => "PUNT",
            KickKind.OnsideKick => "ONSIDE KICK",
            _ => "KICKOFF"
        };
        _hud.ClearExpiredNotifications();
        _kickMeter.Open(snap, kind, title, new Color(TeamFor(kicking).PrimaryColorHex));
    }

    private ExhibitionKickPresentation KickView(ExhibitionSnapshot snap)
    {
        TeamSide team = snap.KickingTeam ?? snap.Possession;
        TeamSide receiving = OtherTeam(team);
        if (_kickPresentation is null || _kickPresentation.Team != team)
        {
            _kickPresentation?.Free();
            _kickPresentation = new ExhibitionKickPresentation(this, team,
                new Color(TeamFor(team).PrimaryColorHex), new Color(TeamFor(receiving).PrimaryColorHex))
            {
                AlignmentSource = _bundle.Match.PreviewLiveKickAlignment
            };
        }

        _kickPresentation.SetRosterTeams(
            TeamFor(team),
            TeamFor(receiving),
            ControlOf(team) == ControlMode.Human,
            ControlOf(receiving) == ControlMode.Human,
            _bundle.Match.GetPlayerCondition);

        if (_playWorldRoot is not null)
        {
            _playWorldRoot.Hide();
            _playView?.SetPaused(true);
        }

        return _kickPresentation;
    }

    private void StartKickPresentation(ExhibitionCommit commit, KickOutcomeSnapshot kick)
    {
        PrepareKickPresentation();
        _presentedKick = commit;
        KickView(commit.Before).Start(commit.Before, kick);
    }

    private void PrepareKickPresentation()
    {
        _scoredKickCommit = null;
        _huddle = null;
        _huddlePose = null;
        _gatherWithKickActors = false;
        DiscardAfterPlay();
        _tickAccumulator = 0;
        _kickBannerShown = false;
        _playCaller.HideAll();
        _kickMeter.Close();
        _hud.HideBanner();
    }

    private void AdvanceKickPresentation(double delta)
    {
        if (_previousLiveKick is not null)
        {
            AdvanceLiveKickPresentation(delta);
            _playView?.KeepKickTime(delta);
            return;
        }

        if (_kickPresentation is null)
        {
            return;
        }

        ExhibitionKickPresentation view = _kickPresentation;
        if (view.PlayingKickoff && !view.OutcomeVisible)
        {
            AdvanceLiveKickoff(view, delta);
            return;
        }

        view.Advance(delta);
        if (!view.PlayingKickoff && view.OutcomeVisible)
        {
            ShowCommittedKickOutcome();
        }

        if (view.Complete)
        {
            FinishKickPresentation();
        }
    }

    private void AdvanceLiveKickoff(ExhibitionKickPresentation view, double delta)
    {
        double seconds = view.AdvanceKickoffSetup(delta);
        _tickAccumulator = Math.Min(_tickAccumulator + seconds * ExhibitionMatch.TickRateHz, MaxTicksPerFrame);
        while (_tickAccumulator >= 1)
        {
            _tickAccumulator--;
            ExhibitionCommit commit = _bundle.Match.AdvanceOneTick();
            var frame = _bundle.Match.CurrentKickoff!;
            view.PresentKickoffFrame(frame);
            _scrimmageMarkers.Update(commit.After);
            _hud.UpdateScoreboard(commit.After, _bundle.HomeTeam, _bundle.AwayTeam);
            if (frame.Outcome is { } kick)
            {
                if (commit.Events.FirstOrDefault(static ev => ev.Kind == ExhibitionEventKind.PenaltyFlagged)?.Penalty is { } flag)
                {
                    _hud.ShowPenaltyPrompt(flag, TeamFor(flag.OffendingTeam), TeamFor(OtherTeam(flag.OffendingTeam)),
                        humanDecides: false);
                }

                if (!(_lastResultCueMatchId == commit.After.MatchId.Value &&
                      _lastResultCuePlayNumber == commit.After.PlayNumber))
                {
                    ExhibitionResultCue cue = ExhibitionResultCueProjector.ProjectKickoffOutcomeCue(
                        commit.Before, commit.After, kick, commit.Events, _bundle.HomeTeam, _bundle.AwayTeam);
                    RecordAndShowResultCue(cue, presentTransitions: false);
                }

                _tickAccumulator = 0;
                break;
            }
        }
    }

    /// <summary>Same predicate as the result cue: a returned kick that ends on a goal line is a return touchdown.</summary>
    internal static bool IsKickReturnTouchdown(KickOutcomeSnapshot outcome) =>
        outcome.ResultKind == KickResultKind.Returned &&
        MathF.Abs(outcome.FinalSpotXMeters) >= (float)FieldDimensions.Reference.GoalLineXMeters - 0.01f;

    internal static double LiveKickOutcomeHoldSeconds(KickOutcomeSnapshot outcome) => outcome.ResultKind switch
    {
        KickResultKind.Returned when IsKickReturnTouchdown(outcome) => 2.1,
        KickResultKind.Returned => 0.95,
        KickResultKind.FairCatch or KickResultKind.Touchback20 or KickResultKind.Touchback35 or
            KickResultKind.OutOfBounds or KickResultKind.Short => 0.95,
        KickResultKind.OnsideRecoveredKicking or KickResultKind.OnsideRecoveredReceiving => 1.1,
        _ when outcome.Kind is KickKind.FieldGoal or KickKind.ExtraPoint => 1.0,
        _ => 0
    };

    private void AdvanceLiveKickPresentation(double delta)
    {
        if (_kickPresentation is not { Live: true } view)
        {
            return;
        }

        if (_liveKickHoldSeconds > 0)
        {
            if (_previousLiveKick?.Outcome?.ResultKind == KickResultKind.Good && _scoredKickCommit is null)
            {
                AdvanceOneAuthoritativeTick(presentTransitions: true);
            }

            // The whistle does not stop anybody's legs, or a catch he is still finishing.
            _tickAccumulator = Math.Min(_tickAccumulator + delta * ExhibitionMatch.TickRateHz, MaxTicksPerFrame);
            for (; _tickAccumulator >= 1 && _previousLiveKick is { } dead; _tickAccumulator -= 1)
            {
                _playView?.CommitLiveKick(dead);
            }

            view.AdvanceScoredBall(Math.Min(delta, _liveKickHoldSeconds));
            _liveKickHoldSeconds = Math.Max(0, _liveKickHoldSeconds - delta);
            _playView?.TrackCamera(delta, _feel.FollowDistanceMeters, _feel.FollowPitchDegrees, _paused);
            return;
        }

        if (_scoredKickCommit is { } ruled)
        {
            _scoredKickCommit = null;
            HandleCommit(ruled, null, presentTransitions: true);
            return;
        }

        _tickAccumulator = Math.Min(_tickAccumulator + delta * ExhibitionMatch.TickRateHz, MaxTicksPerFrame);
        bool advanced = false;
        while (_tickAccumulator >= 1 && _previousLiveKick is not null && _liveKickHoldSeconds <= 0)
        {
            _tickAccumulator -= 1;
            advanced = true;
            AdvanceOneAuthoritativeTick(presentTransitions: true);
        }

        if (!advanced && _previousLiveKick is { } current)
        {
            view.PresentLive(current, current, delta);
            _playView?.TrackCamera(delta, _feel.FollowDistanceMeters, _feel.FollowPitchDegrees, _paused);
        }
    }

    private void PresentLiveKick(ExhibitionCommit commit, KickLiveSnapshot live)
    {
        if (_previousLiveKick is null)
        {
            PrepareKickPresentation();
            _liveKickKickingSide = commit.Before.KickingTeam ?? commit.Before.Possession;
            _liveKickControlledOverride = null;
            _liveKickTackleBuffer = 0;
            _liveKickOutcomeShown = false;
            _liveKickStrikeSoundPlayed = false;
            _liveKickKickerId = null;
            _lastLiveControlledEntity = live.ControlledPlayer;
            // The scrimmage camera's last basis must not latch onto the special-teams view.
            _inputStabilizer.Reset();
            _liveKickKickingPlayers.Clear();
            _liveKickReceivingPlayers.Clear();
            int kickingTeamId = _liveKickKickingSide == TeamSide.Home ? 1 : 2;
            foreach (PlayerSnapshot player in live.Players.Players)
            {
                (player.TeamId.Value == kickingTeamId ? _liveKickKickingPlayers : _liveKickReceivingPlayers)
                    .Add(player.PlayerId);
            }
            ExhibitionKickPresentation view = KickView(commit.Before);
            KickKind kind = live.Kind ?? commit.Play?.Kick?.Kind ??
                (commit.After.DownDistance.IsKickoff ? KickKind.Kickoff : KickKind.Punt);
            // Where the waiting unit stood and how it was set: live actors ease from there and carry stances across.
            Dictionary<PlayerId, Vector3> aligned = view.AlignedActorPositions();
            Dictionary<PlayerId, string> stances = view.AlignedActorStances();
            view.BeginLive(commit.Before, live, kind);
            EnsureLiveKickPlayView(commit.Before, live, kind);
            view.LiveBall = _playView?.Ball;
            _liveKickKickerId = live.Operation?.Kicker;
            if (view.Ritual is { } ritual && _liveKickKickerId is { } early && _activePlayActors.TryGetValue(early, out ContactActor? readying))
            {
                // Still telling the referee he is ready, or measuring it.
                readying.PlaySpecialTeamsAction(ritual.Clip, ritual.Seconds);
            }

            ApplyCarriedKickStances(stances);
            _playWorldRoot?.Show();
            _playView?.SetPaused(false);
            _playView?.CommitLiveKick(live);
            HandOffAlignedActors(aligned);
            view.PresentLive(live, live, 1.0 / ExhibitionMatch.TickRateHz);
        }
        else
        {
            KickLiveSnapshot previous = _previousLiveKick;
            if (live.ControlledPlayer != _lastLiveControlledEntity)
            {
                _lastLiveControlledEntity = live.ControlledPlayer;
                _liveKickControlledOverride = null;
            }

            _playView?.CommitLiveKick(live);
            _kickPresentation?.PresentLive(live, previous, 1.0 / ExhibitionMatch.TickRateHz);
        }

        _previousLiveKick = live;
        if (live.Phase != KickLivePhase.Setup)
        {
            if (_liveKickCarriedStances.Count > 0)
            {
                foreach (ContactActor carried in _liveKickCarriedStances)
                {
                    carried.SetSpecialStance(null);
                }

                _liveKickCarriedStances.Clear();
            }
        }

        if (!_liveKickStrikeSoundPlayed && live.Phase != KickLivePhase.Setup)
        {
            _liveKickStrikeSoundPlayed = true;
            _stadiumAudio.OnKickStrike();
        }

        _playView?.TrackCamera(1.0 / ExhibitionMatch.TickRateHz, _feel.FollowDistanceMeters,
            _feel.FollowPitchDegrees, _paused);
        ApplyLiveKickActorCues(live);
        _scrimmageMarkers.Update(commit.After);
        _hud.UpdateScoreboard(commit.After, _bundle.HomeTeam, _bundle.AwayTeam);
        if (live.Outcome is { } outcome)
        {
            if (!_liveKickOutcomeShown)
            {
                _stadiumAudio.OnWhistle();
                if (IsKickReturnTouchdown(outcome))
                {
                    PlayerId? scorerId = LivePlayerIdForEntity(live, live.Ball.Carrier);
                    foreach ((PlayerId id, ContactActor actor) in _activePlayActors)
                    {
                        bool scoringTeam = _liveKickReceivingPlayers.Contains(id);
                        actor.QueueScoreReaction(id == scorerId, scoringTeam);
                    }
                }
                else if (IsLiveKickTakeaway(live, outcome, out PlayerId? recovererId, out bool kickingTeamRecovered))
                {
                    foreach ((PlayerId id, ContactActor actor) in _activePlayActors)
                    {
                        bool recoveringTeam = kickingTeamRecovered
                            ? _liveKickKickingPlayers.Contains(id)
                            : _liveKickReceivingPlayers.Contains(id);
                        actor.QueueTurnoverReaction(id == recovererId, recoveringTeam);
                    }
                }
            }

            if (live.Players.Contact?.Diagnostics?.LastTackleOutcome == TackleOutcome.Completed)
            {
                _liveKickHoldSeconds = Math.Max(_liveKickHoldSeconds, 0.95);
                _tickAccumulator = 0;
            }
            else if (!_liveKickOutcomeShown && LiveKickOutcomeHoldSeconds(outcome) is > 0 and var hold)
            {
                // Presentation-only beat so the recovery, return score or kick through the uprights reads before
                // the next caller covers the field. The authority result is already committed.
                _liveKickHoldSeconds = Math.Max(hold, _kickPresentation?.ScoredBallHoldSeconds ?? 0f);
                _tickAccumulator = 0;
            }

            if (commit.Events.FirstOrDefault(static ev => ev.Kind == ExhibitionEventKind.PenaltyFlagged)?.Penalty is { } flag)
            {
                _hud.ShowPenaltyPrompt(flag, TeamFor(flag.OffendingTeam), TeamFor(OtherTeam(flag.OffendingTeam)),
                    humanDecides: false);
            }

            _hud.UpdateMatchStats(commit.After, _bundle.Stats.BuildBoxScore(), _bundle.Stats.GetActiveDrive(),
                _bundle.HomeTeam, _bundle.AwayTeam);
            ShowLiveKickOutcomeCue(commit, outcome);
        }
    }

    private void HandOffAlignedActors(Dictionary<PlayerId, Vector3> aligned)
    {
        foreach ((PlayerId id, ContactActor actor) in _activePlayActors)
        {
            if (aligned.TryGetValue(id, out Vector3 shown) &&
                (shown - actor.Root.Position) with { Y = 0 } is var gap &&
                gap.LengthSquared() > 0f)
            {
                actor.SetHandoffOffset(gap);
            }
        }
    }

    private void ApplyCarriedKickStances(Dictionary<PlayerId, string> stances)
    {
        _liveKickCarriedStances.Clear();
        foreach ((PlayerId id, string stance) in stances)
        {
            if (_activePlayActors.TryGetValue(id, out ContactActor? actor) && actor.SpecialStance is null)
            {
                actor.SetSpecialStance(stance);
                _liveKickCarriedStances.Add(actor);
            }
        }
    }

    private void EnsureLiveKickPlayView(ExhibitionSnapshot snap, KickLiveSnapshot live, KickKind kind)
    {
        PlayOptions options = LiveKickPresentationSupport.CreateOptions(
            ExhibitionHuddleTransition.LineX(snap.DownDistance), snap.DownDistance.AttackSign);
        if (_playWorldRoot is not null)
        {
            RemoveChild(_playWorldRoot);
            _playWorldRoot.QueueFree();
        }

        _playWorldRoot = new Node3D { Name = "ExhibitionPlayWorld" };
        AddChild(_playWorldRoot);
        PlaySetup setup = LiveKickPresentationSupport.CreateSetup(options) with { FeelConfig = _feel };
        _playView = new PlayView(_playWorldRoot, live.Players, _simConfig, setup, options,
            new Color(_bundle.HomeTeam.PrimaryColorHex), new Color(_bundle.AwayTeam.PrimaryColorHex));
        _playView.ApplyFeelConfig(_feel);
        if (_playWorldRoot.GetNodeOrNull<CanvasLayer>("PlayHud") is { } practiceHud)
        {
            practiceHud.Visible = false;
        }

        _activePlayOptions = options;
        _visuals = PlayVisuals.Build(options);
        _viewOffenseSide = null;
        _boundPlayIdentity = -1;
        _previousPlaySnapshot = live.Players;
        _currentPlaySnapshot = live.Players;
        _livePlayTicks = 0;
        Array.Clear(_playCommandSeq);
        ClearLiveInput();
        _activeRosterIdentities = [];
        int kickDirection = ExhibitionKickPresentation.IsTee(kind) ? -snap.DownDistance.AttackSign : snap.DownDistance.AttackSign;
        PlayerId? returner = live.Players.Players.Where(player => _liveKickReceivingPlayers.Contains(player.PlayerId))
            .MaxBy(player => player.PositionMeters.X * kickDirection)?.PlayerId;
        foreach (PlayerSnapshot pose in live.Players.Players)
        {
            TeamSide side = pose.TeamId.Value == 1 ? TeamSide.Home : TeamSide.Away;
            RosterPlayerDefinition? player = TeamFor(side).Roster.FirstOrDefault(player => player.PlayerId == pose.PlayerId);
            if (player is not null)
            {
                PlayerConditionSnapshot condition = _bundle.Match.GetPlayerCondition(side, player.PlayerId);
                string role = pose.PlayerId == returner && kind is KickKind.Kickoff or KickKind.Punt
                    ? kind == KickKind.Punt ? "PR" : "KR" :
                    PlayVisuals.RoleLabel(player.PrimaryRole);
                _activeRosterIdentities[pose.PlayerId] = new ActorRosterIdentity(pose.PlayerId, player, role,
                    condition.Stamina, Wear: condition.Wear, ConditionBand: condition.Band);
            }
        }

        _activePlayActors = ContactActor.FindInScene(_playWorldRoot);
        foreach ((PlayerId id, ContactActor actor) in _activePlayActors)
        {
            if (_activeRosterIdentities.TryGetValue(id, out ActorRosterIdentity? identity))
            {
                actor.SetRosterIdentity(identity);
            }
        }

        PlayerId controlled = _liveKickControlledOverride ??
            LivePlayerIdForEntity(live, live.ControlledPlayer) ?? new PlayerId(12);
        _playView.SetManualControl(controlled, controllingDefense: false, smoothCamera: false);
    }

    private void ApplyLiveKickActorCues(KickLiveSnapshot live)
    {
        if (_activePlayActors.Count == 0)
        {
            return;
        }

        PlayerId? controlled = _liveKickControlledOverride ??
            LivePlayerIdForEntity(live, live.ControlledPlayer);
        // On place kicks where the defense is AI-controlled, spotlight the kicker rather than a defensive back.
        if (live.Kind is KickKind.FieldGoal or KickKind.ExtraPoint &&
            _liveKickKickerId is { } kickerId &&
            ControlOf(OtherTeam(_liveKickKickingSide)) == ControlMode.Ai)
        {
            controlled = kickerId;
        }

        PlayerId? carrier = LivePlayerIdForEntity(live, live.Ball.Carrier);
        foreach ((PlayerId id, ContactActor actor) in _activePlayActors)
        {
            ActorRosterIdentity? identity = _activeRosterIdentities.GetValueOrDefault(id);
            actor.SetCueState(id == controlled, showControlledGroundRing: id == controlled,
                isBallCarrier: id == carrier, stamina: identity?.Stamina, wear: identity?.Wear,
                conditionBand: identity?.ConditionBand);
        }

        bool controllingDefense = controlled is { } selectedPlayer && IsKickingLivePlayer(live, selectedPlayer);
        if (controlled is { } selected)
        {
            _playView?.SetManualControl(selected, controllingDefense);
        }
    }

    private void ShowLiveKickOutcomeCue(ExhibitionCommit commit, KickOutcomeSnapshot outcome)
    {
        if (_liveKickOutcomeShown)
        {
            return;
        }

        _liveKickOutcomeShown = true;
        ExhibitionResultCue cue = ExhibitionResultCueProjector.ProjectKickoffOutcomeCue(
            commit.Before, commit.After, outcome, commit.Events, _bundle.HomeTeam, _bundle.AwayTeam);
        RecordAndShowResultCue(cue, presentTransitions: false);
    }

    private void FinishLiveKickPresentation(ExhibitionCommit commit)
    {
        _scoredKickCommit = null;
        KickLiveSnapshot? last = _previousLiveKick;
        _previousLiveKick = null;
        _liveKickControlledOverride = null;
        _lastLiveControlledEntity = null;
        _liveKickTackleBuffer = 0;
        _liveKickHoldSeconds = 0;
        foreach (ContactActor carried in _liveKickCarriedStances)
        {
            carried.SetSpecialStance(null);
        }

        _liveKickCarriedStances.Clear();
        _liveKickKickerId = null;
        _liveKickStrikeSoundPlayed = false;
        Camera3D? kickShot = GetViewport()?.GetCamera3D();
        Transform3D kickShotTransform = kickShot?.GlobalTransform ?? Transform3D.Identity;
        float kickShotFov = kickShot?.Fov ?? ExhibitionHuddleTransition.BetweenPlayFovDegrees;
        _kickPresentation?.Hide();
        if (last is not null)
        {
            // Live kick rosters interleave the teams by PlayerId with TeamId 1 the home side; the huddle helpers
            // read TeamId 1 as the poses' offense, so the poses' offense is home.
            _huddlePose = _playView?.ShownKick ?? last.Players;
            _huddlePoseOffense = TeamSide.Home;
            if (last.Outcome is { } outcome)
            {
                ShowLiveKickOutcomeCue(commit, outcome);
            }
        }

        _gatherWithKickActors = false;
        _viewOffenseSide = null;
        _boundPlayIdentity = -1;
        _playWorldRoot?.Show();
        _playView?.SetPaused(_paused);
        _tickAccumulator = 0;
        InitializeNextCameraAfterKick(commit.After);
        if (last is not null && kickShot is not null &&
            BeginLiveKickAfterPlay(commit.After, last, kickShotTransform, kickShotFov))
        {
            // Hold the kick shot; PresentAfterPlay glides it to the huddle framing.
            _overviewCamera.GlobalTransform = kickShotTransform;
            _overviewCamera.Fov = kickShotFov;
            _overviewCamera.MakeCurrent();
        }
    }

    /// <summary>
    /// After a live kick's whistle the same choreography as a scrimmage play runs on the live-kick actors: downed
    /// players get up, everyone walks toward the next huddle, and the gather then continues from those poses. The
    /// next offense is named by team, so it is the choreography's "offense" and possession does not change.
    /// Presentation only; it reads the committed live snapshot and never writes gameplay state.
    /// </summary>
    private bool BeginLiveKickAfterPlay(ExhibitionSnapshot after, KickLiveSnapshot live, Transform3D shot, float fov)
    {
        int offenseTeamId = after.Possession == TeamSide.Home ? 1 : 2;
        if (_playView is null || _activePlayOptions is null || after.DownDistance.IsKickoff ||
            after.Phase != ExhibitionPhase.BetweenPlays || live.Outcome is not { } outcome ||
            _huddlePose is not { Players.Count: 22 } ordered ||
            ordered.Players.Count(player => player.TeamId.Value == offenseTeamId) != 11)
        {
            return false;
        }

        PlayerId? carrier = LivePlayerIdForEntity(live, live.Ball.Carrier);
        var grounded = new HashSet<PlayerId>();
        foreach ((PlayerId id, ContactActor actor) in _activePlayActors)
        {
            if (actor.OnGround)
            {
                grounded.Add(id);
            }
        }

        foreach (PlayerContactSnapshot player in live.Players.Contact?.Players ?? [])
        {
            if (player.Status == ContactStatus.Downed)
            {
                grounded.Add(player.Player);
            }
        }

        bool touchdown = IsKickReturnTouchdown(outcome);
        bool tackled = live.Players.Contact?.Diagnostics?.LastTackleOutcome == TackleOutcome.Completed ||
            carrier is { } downed && grounded.Contains(downed);
        AfterPlayOutcome kind = touchdown ? AfterPlayOutcome.Touchdown
            : tackled ? AfterPlayOutcome.Tackle
            : outcome.ResultKind == KickResultKind.OutOfBounds ? AfterPlayOutcome.OutOfBounds
            : AfterPlayOutcome.Other;
        // The ball as the kick view handed it over: in the carrier's hands, or dead where it lay.
        PlayerSnapshot? holder = carrier is { } held ? ordered.Players.FirstOrDefault(p => p.PlayerId == held) : null;
        System.Numerics.Vector3 lying = live.Ball.PositionMeters with
        {
            Z = MathF.Max(live.Ball.PositionMeters.Z, FootballProperties.Reference.RadiusMeters)
        };
        var ball = new BallSnapshot(new FootballId(1), holder is null ? BallPhase.Dead : BallPhase.Possessed,
            holder?.PlayerId, holder is null ? lying : holder.PositionMeters with { Z = 1.0f }, default,
            System.Numerics.Quaternion.Identity, default);
        var whistle = new MatchSnapshot(ordered.MatchId, ordered.Tick, ordered.Players,
            new PassingSnapshot(ball, ordered.Tick, default), live.Players.Contact, live.Players.Intelligence);
        var spot = new System.Numerics.Vector3(ExhibitionHuddleTransition.LineX(after.DownDistance), after.BallSpotYMeters, 0);
        var setup = new AfterPlaySetup(
            whistle,
            OffenseSlots: 11,
            kind,
            spot,
            after.DownDistance.AttackSign,
            PossessionChanged: false,
            FirstDown: false,
            YardsGained: touchdown ? 30f : 0f,
            OffenseScored: true,
            BallCarrier: carrier,
            IntendedReceiver: null,
            PassDefender: null,
            Interception: false,
            grounded,
            Seed: unchecked(_config.Seed * 7_368_787UL + (ulong)whistle.MatchId.Value * 1_000_003UL + (ulong)after.PlayNumber),
            OffenseTeam: new TeamId(offenseTeamId));
        _afterPlay = new AfterPlayChoreography(setup);
        _afterPlayFromKick = true;
        _afterPlayPose = null;
        _afterPlayCameraFrom = shot;
        _afterPlayCameraFromFov = fov;
        _afterPlayCameraGlideStart = -1;
        _afterPlayAttackSign = after.DownDistance.AttackSign;
        _huddlePose = null;
        _pendingGather = true;
        foreach ((PlayerId id, ContactActor actor) in _activePlayActors)
        {
            ActorRosterIdentity? identity = _activeRosterIdentities.GetValueOrDefault(id);
            actor.SetCueState(isControlled: false, showControlledGroundRing: false, isBallCarrier: id == carrier,
                stamina: identity?.Stamina, wear: identity?.Wear, conditionBand: identity?.ConditionBand);
        }

        _playView.ReleaseContactForAfterPlay();
        PresentAfterPlay(after, 0);
        BeginAfterPlayBallRelay(whistle, spot);
        return true;
    }

    private void HandleLiveKickInput(InputEvent @event, ExhibitionSnapshot snap, KickLiveSnapshot live)
    {
        if (!@event.IsPressed() || @event.IsEcho())
        {
            return;
        }

        PlayerId? driven = _liveKickControlledOverride ?? LivePlayerIdForEntity(live, live.ControlledPlayer);
        if (driven is not null && driven == LivePlayerIdForEntity(live, live.Ball.Carrier) &&
            _carrierMoves.Capture(@event, passEligible: false, _feel.InputBufferTicks))
        {
            GetViewport().SetInputAsHandled();
            return;
        }

        if (PlayControls.DefensiveTackleEffort(@event) is { } tackleEffort)
        {
            _liveKickTackleBuffer = _feel.InputBufferTicks;
            _liveKickTackleEffort = tackleEffort;
            GetViewport().SetInputAsHandled();
            return;
        }

        if (PlayControls.CommandFor(@event) is not { } command)
        {
            return;
        }

        switch (command)
        {
            case PlayCommand.FocusNext:
                SwitchLiveKickActor(live);
                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.Model:
                _playView?.ToggleModel();
                GetViewport().SetInputAsHandled();
                break;
        }
    }

    private void SwitchLiveKickActor(KickLiveSnapshot live)
    {
        TeamSide humanSide = ControlOf(_liveKickKickingSide) == ControlMode.Human
            ? _liveKickKickingSide
            : OtherTeam(_liveKickKickingSide);
        HashSet<PlayerId> teamIds = humanSide == _liveKickKickingSide
            ? _liveKickKickingPlayers
            : _liveKickReceivingPlayers;
        System.Numerics.Vector3 intercept = live.Ball.PositionMeters + live.Ball.VelocityMetersPerSecond *
            (live.Ball.InFlight ? 1f : 0.30f);
        List<PlayerId> candidates = live.Players.Players
            .Where(pose => teamIds.Contains(pose.PlayerId))
            .OrderBy(pose => System.Numerics.Vector3.DistanceSquared(pose.PositionMeters, intercept))
            .Select(pose => pose.PlayerId).ToList();

        if (candidates.Count < 2)
        {
            return;
        }

        PlayerId current = _liveKickControlledOverride ??
            LivePlayerIdForEntity(live, live.ControlledPlayer) ?? candidates[0];
        int currentIndex = candidates.IndexOf(current);
        PlayerId next = candidates[(currentIndex + 1) % candidates.Count];
        _liveKickControlledOverride = next;
        _liveKickTackleBuffer = 0;
        _inputStabilizer.Reset();
        _playView?.SetManualControl(next, controllingDefense: humanSide == _liveKickKickingSide);
        _playView?.OnUiSound(PlayUiSound.Switch);
        ApplyLiveKickActorCues(live);
    }

    private void SubmitLiveKickInputs(ExhibitionSnapshot snap, KickLiveSnapshot live)
    {
        PlayerId? controlled = _liveKickControlledOverride ??
            LivePlayerIdForEntity(live, live.ControlledPlayer);
        if (controlled is not { } player)
        {
            return;
        }

        bool kicking = IsKickingLivePlayer(live, player);
        TeamSide team = kicking ? _liveKickKickingSide : OtherTeam(_liveKickKickingSide);
        if (ControlOf(team) != ControlMode.Human)
        {
            return;
        }

        // Resolve against the rendered special-teams camera, including its kicker-to-returner turn, so a held stick
        // keeps its field direction through the turn and stick-up is away from the lens once it settles.
        CameraInputFrame frame = LiveKickInputFrame;
        MoveIntent move = PracticeInput.Read(frame, _inputStabilizer, locomotion: true, _feel);
        ContactIntent contact = default;
        if (LivePlayerIdForEntity(live, live.Ball.Carrier) == player)
        {
            contact = _carrierMoves.Take(live.Players, player) ??
                (PracticeInput.IsProtectBallHeld() ? ContactIntent.ProtectBall() : default);
        }
        else if (!kicking && live is { Kind: KickKind.Punt, Phase: KickLivePhase.Flight } && player == live.Fielding?.Returner &&
            PracticeInput.IsProtectBallHeld())
        {
            // With a punt over his head, covering up is asking for a fair catch.
            contact = ContactIntent.ProtectBall();
        }
        else if (_liveKickTackleBuffer > 0)
        {
            _liveKickTackleBuffer--;
            contact = ContactIntent.Tackle(_liveKickTackleEffort);
        }

        ControllerId controller = team == snap.Possession ? OffenseController : DefenseController;
        SubmitPlayCommand(team, controller, live.Players, player, move, default, contact);
    }

    internal CameraInputFrame LiveKickInputFrame => _kickPresentation?.InputFrame ??
        new CameraInputFrame(Basis.Identity, Basis.Identity, Basis.Identity, SwingActive: false, SwingProgress: 0f);

    private bool IsKickingLivePlayer(KickLiveSnapshot live, PlayerId player) =>
        _liveKickKickingPlayers.Contains(player);

    private static PlayerId? LivePlayerIdForEntity(KickLiveSnapshot live, EntityId? entity)
    {
        if (entity is not { } entityId)
        {
            return null;
        }

        IReadOnlyList<PlayerSnapshot> players = live.Players.Players;
        for (int index = 0; index < players.Count; index++)
        {
            if (players[index].EntityId == entityId)
            {
                return players[index].PlayerId;
            }
        }

        return null;
    }

    private void ShowCommittedKickOutcome()
    {
        if (_kickBannerShown || _presentedKick is not { Play.Kick: not null } commit)
        {
            return;
        }

        _kickBannerShown = true;
        if (!(_lastResultCueMatchId == commit.After.MatchId.Value &&
              _lastResultCuePlayNumber == commit.After.PlayNumber))
        {
            ExhibitionResultCue? cue = ExhibitionResultCueProjector.ProjectPlayCue(
                commit, _bundle.Stats.BuildBoxScore(), _bundle.HomeTeam, _bundle.AwayTeam);
            if (cue is not null)
            {
                RecordAndShowResultCue(cue, presentTransitions: false);
            }
        }

        _hud.UpdateScoreboard(commit.After, _bundle.HomeTeam, _bundle.AwayTeam);
        _hud.UpdateMatchStats(commit.After, _bundle.Stats.BuildBoxScore(), _bundle.Stats.GetActiveDrive(),
            _bundle.HomeTeam, _bundle.AwayTeam);
    }

    private void FinishKickPresentation()
    {
        ExhibitionSnapshot after;
        if (_kickPresentation is { PlayingKickoff: true } view)
        {
            view.EndKickoff();
            after = _bundle.Match.AdvanceOneTick().After;
        }
        else
        {
            ShowCommittedKickOutcome();
            after = _presentedKick!.After;
        }

        _presentedKick = null;
        _huddlePose = _kickPresentation!.CapturePoses();
        _huddlePoseOffense = _kickPresentation.Team;
        _gatherWithKickActors = !after.DownDistance.IsKickoff;
        _pendingGather = !after.DownDistance.IsKickoff;
        SyncUiAndWorld(after, force: true);
        InitializeNextCameraAfterKick(after);
    }

    private void InitializeNextCameraAfterKick(ExhibitionSnapshot after)
    {
        if (PreviewKickKind(after) is { } nextKick)
        {
            KickView(after).Preview(after, nextKick);
            return;
        }

        if (after.DownDistance.IsKickoff)
        {
            _kickPresentation?.Hide();
        }

        if (after.ActivePlaySnapshot is null && _huddle is null)
        {
            PositionOverviewCamera(after, cutFromKick: true);
        }
    }

    private void PositionOverviewCamera(ExhibitionSnapshot snap, bool cutFromKick = false)
    {
        bool stadium = snap.Phase is ExhibitionPhase.Halftime or ExhibitionPhase.Final or ExhibitionPhase.CoinToss or
            ExhibitionPhase.OvertimeCoinToss or ExhibitionPhase.QuarterBreak;
        Transform3D target = stadium
            ? new Transform3D(Basis.Identity, new Vector3(0f, 34f, 44f)).LookingAt(Vector3.Zero, Vector3.Up)
            : ExhibitionHuddleTransition.CameraAt(snap.DownDistance, snap.BallSpotYMeters, _overviewOpen);
        float fov = stadium ? 75f : ExhibitionHuddleTransition.BetweenPlayFovDegrees;
        if (cutFromKick && !stadium)
        {
            _overviewTarget = null;
            _overviewCamera.GlobalTransform = target;
            _overviewCamera.Fov = fov;
            _overviewCamera.MakeCurrent();
            return;
        }

        if (GetViewport().GetCamera3D() is { } current && current != _overviewCamera)
        {
            _overviewCamera.GlobalTransform = current.GlobalTransform;
            _overviewCamera.Fov = current.Fov;
        }

        _cutaway.End();
        _overviewTarget = (target, fov);
        _overviewCamera.MakeCurrent();
    }

    private void AdvanceOverviewCamera(double delta)
    {
        if (_overviewTarget is not { } target || !_overviewCamera.Current || _paused || delta <= 0)
        {
            return;
        }

        float seconds = (float)Math.Min(delta, 0.1);
        _overviewCamera.GlobalTransform = StepOverviewCamera(_overviewCamera.GlobalTransform, target.Transform, seconds);
        _overviewCamera.Fov = Mathf.MoveToward(_overviewCamera.Fov, target.Fov, 30f * seconds);
        if (_overviewCamera.GlobalTransform.IsEqualApprox(target.Transform) && _overviewCamera.Fov == target.Fov)
        {
            _overviewTarget = null;
        }
    }

    internal static Transform3D StepOverviewCamera(Transform3D from, Transform3D to, float seconds)
    {
        float distance = from.Origin.DistanceTo(to.Origin);
        float radians = from.Basis.GetRotationQuaternion().AngleTo(to.Basis.GetRotationQuaternion());
        float progress = Math.Min(1f, Math.Min(36f * seconds / Math.Max(distance, 0.001f),
            Mathf.Pi * seconds / Math.Max(radians, 0.001f)));
        return progress >= 1f ? to : from.InterpolateWith(to, progress);
    }

    private void HideSceneReset()
    {
        if (!_presentationEnabled)
        {
            return;
        }

        if (_sceneFade is null)
        {
            var layer = new CanvasLayer { Layer = 10 };
            AddChild(layer);
            _sceneFade = new ColorRect { MouseFilter = Control.MouseFilterEnum.Ignore };
            layer.AddChild(_sceneFade);
            _sceneFade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        }

        _sceneFade.Color = Colors.Black;
        _sceneFadeTween?.Kill();
        _sceneFadeTween = CreateTween();
        _sceneFadeTween.TweenProperty(_sceneFade, "color:a", 0f, 0.18).SetDelay(0.05);
    }

    /// <summary>
    /// The poses on screen when a kick preview takes over (huddle jog or after-play walk), kicking team first, so the
    /// special-teams unit jogs onto its alignment. Null when nothing is on screen to continue from.
    /// </summary>
    private MatchSnapshot? KickEntryPoses(ExhibitionSnapshot snap)
    {
        if (_kickPresentation is { Showing: true } && !_gatherWithKickActors)
        {
            return null;
        }

        MatchSnapshot? poses = _huddle is not null ? _huddlePose : _afterPlay is not null ? _afterPlayPose : null;
        TeamSide? first = _huddle is not null ? _huddlePoseOffense : _viewOffenseSide;
        if (poses is not { Players.Count: 22 } || first is null)
        {
            return null;
        }

        TeamSide kicking = snap.KickingTeam ?? snap.Possession;
        return first == kicking ? poses : ExhibitionHuddleTransition.WithFormationRoster(poses, poses, rolesSwapped: true);
    }

    private KickKind? PreviewKickKind(ExhibitionSnapshot snap)
    {
        if (snap.Phase is not (ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap))
        {
            return null;
        }

        if (_kickMeter.IsActive)
        {
            return _kickMeter.ActiveKind;
        }

        if (snap.DownDistance.IsKickoff)
        {
            return KickKind.Kickoff;
        }

        if (snap.Phase == ExhibitionPhase.PreSnap && snap.ActivePlaySnapshot is null &&
            _bundle.Match.PlannedAiKickKind is { } plannedAiKick)
        {
            return plannedAiKick;
        }

        // A human's punt or field-goal call rides a placeholder scrimmage selection; show the kick unit from the call.
        if (_pendingHumanKick is { } humanKick && ControlOf(snap.Possession) == ControlMode.Human)
        {
            return humanKick;
        }

        return snap.Phase == ExhibitionPhase.PreSnap && snap.DownDistance.IsTryAttempt && snap.ActivePlaySnapshot is null
            ? KickKind.ExtraPoint : null;
    }

    private void BeginHuddleGather(ExhibitionSnapshot snap, bool changedEnds, float maxSeconds = 3.0f)
    {
        bool cut = changedEnds || _afterPlay is { Skipped: true };
        bool flowing = !cut && (_huddlePose is not null ||
            _afterPlayPose is not null && _afterPlay is { Settled: true });
        MatchSnapshot? from = _huddlePose ?? _afterPlayPose ?? _currentPlaySnapshot;
        TeamSide? fromOffense = _huddlePoseOffense ?? _viewOffenseSide;
        DiscardAfterPlay();
        if (from is null || from.Players.Count != 22 || fromOffense is null)
        {
            return;
        }

        MatchSnapshot target = ExhibitionHuddleTransition.Gather(from, snap.DownDistance, fromOffense != snap.Possession,
            snap.BallSpotYMeters);
        if (cut)
        {
            HideSceneReset();
            _overviewTarget = null;
            _overviewCamera.Fov = ExhibitionHuddleTransition.BetweenPlayFovDegrees;
            _overviewCamera.GlobalTransform = ExhibitionHuddleTransition.CameraAt(snap.DownDistance, snap.BallSpotYMeters, _overviewOpen);
            _overviewCamera.MakeCurrent();
        }
        else
        {
            PositionOverviewCamera(snap);
        }

        // Changing ends transfers the scene while the screen is covered. There is no cross-field jog.
        if (changedEnds)
        {
            from = target;
        }

        // Kick units spread over half the field may take longer (maxSeconds); the transition caps the speed.
        float distance = FarthestMove(from, target);
        _huddle = new ExhibitionHuddleTransition(from, target, Math.Clamp(distance / 6 + 0.35f, 1.1f, maxSeconds),
            _overviewCamera.GlobalTransform, breaking: false, carryStartVelocity: flowing);
        _huddlePose = _huddle.Sample();
        _huddlePoseOffense = fromOffense;
        // The carrier keeps the ball on his walk in until the umpire's relay takes it from him.
        bool carrierStillHolds = _ballRelay is null || _ballRelay.Held;
        _huddleBallHeld = flowing && carrierStillHolds &&
            from.Passing is { Ball: { Phase: BallPhase.Possessed, Owner: not null } } held
                ? held
                : null;
        Vector3? shownBall = _playView is { BallVisible: true } && !_gatherWithKickActors ? _playView.BallVisualPosition : null;
        if (cut || _ballRelay is { Held: true } && _huddleBallHeld is null)
        {
            // The scene is cut (or the holder's hands are gone): the ball is simply set at the spot.
            _ballRelay?.Complete();
        }
        else if (_ballRelay is null && shownBall is { } ball)
        {
            BeginBallRelay(ball, BallSpotWorld(snap), held: _huddleBallHeld is not null,
                holderIndex: _huddleBallHeld?.Ball.Owner is { } owner ? IndexOf(from, owner) : -1, delaySeconds: 0.2f);
        }

        if (!_gatherWithKickActors)
        {
            _playView?.Reset(_huddlePose, keepStandingAnimation: flowing);
        }
    }

    /// <summary>
    /// Starts the after-the-whistle choreography from the committed whistle snapshot. The ruling is only committed
    /// after the whistle beat, so the outcome comes from the play's authoritative simulation events and the whistle
    /// snapshot. Presentation only: it reads the snapshot, events and the actors' on-ground flags and never writes
    /// gameplay state.
    /// </summary>
    private bool BeginAfterPlay(ExhibitionCommit commit)
    {
        if (_playView is null || _activePlayOptions is null ||
            _currentPlaySnapshot is not { Players.Count: > 0 } whistle)
        {
            return false;
        }

        int offenseSlots = _activePlayOptions.Offense.Slots.Count;
        bool Has(SimulationEventKind kind) => _playFacts.Any(fact => fact.Kind == kind);
        PlayerId? Last(SimulationEventKind kind) =>
            _playFacts.LastOrDefault(fact => fact.Kind == kind) is { } fact ? fact.PlayerId : null;

        bool tackled = Has(SimulationEventKind.CarrierDowned) || Has(SimulationEventKind.QuarterbackSacked);
        bool interception = Has(SimulationEventKind.Interception);
        PlayerId? recoveredBy = Last(SimulationEventKind.BallRecovered);
        bool possessionChanged = interception || recoveredBy is { } recoverer && recoverer.Value > offenseSlots;
        bool incomplete = Has(SimulationEventKind.PassReleased) && !Has(SimulationEventKind.CatchCompleted) &&
            !interception && recoveredBy is null;
        // A flag can overturn a score.
        bool clearScore = commit.After.PendingPenalties.IsDefaultOrEmpty;
        PlayerId? scorer = clearScore ? Last(SimulationEventKind.Touchdown) : null;
        AfterPlayOutcome outcome = scorer is not null ? AfterPlayOutcome.Touchdown
            : clearScore && Has(SimulationEventKind.Safety) ? AfterPlayOutcome.Safety
            : incomplete ? AfterPlayOutcome.Incomplete
            : tackled ? AfterPlayOutcome.Tackle
            : Has(SimulationEventKind.BallOut) ? AfterPlayOutcome.OutOfBounds
            : AfterPlayOutcome.Other;
        bool offenseScored = scorer is { } touchdown ? touchdown.Value <= offenseSlots
            : outcome != AfterPlayOutcome.Safety;

        var grounded = new HashSet<PlayerId>();
        foreach ((PlayerId id, ContactActor actor) in _activePlayActors)
        {
            if (actor.OnGround)
            {
                grounded.Add(id);
            }
        }

        if (whistle.Contact is { } contact)
        {
            foreach (PlayerContactSnapshot player in contact.Players)
            {
                if (player.Status == ContactStatus.Downed)
                {
                    grounded.Add(player.Player);
                }
            }
        }

        // Where the next snap will be, as far as the presentation needs it: the old line after an incompletion,
        // otherwise the ball at the whistle. The huddle gather later walks to the ruled spot from wherever this left.
        DownDistanceState down = commit.Before.DownDistance;
        int sign = _activePlayOptions.AttackSign < 0 ? -1 : 1;
        float line = ExhibitionHuddleTransition.LineX(down);
        PlayerId? carrier = whistle.Passing?.Ball.Owner;
        PlayerId? takeawayHero = recoveredBy ?? Last(SimulationEventKind.Interception);
        PlayerId? hero = scorer ?? carrier ?? takeawayHero;
        FieldPosition ball = hero is { } owner && whistle.Players.FirstOrDefault(p => p.PlayerId == owner) is { } holder
            ? holder.PositionMeters
            : whistle.Passing?.Ball.PositionMeters ?? new FieldPosition(line, 0, 0);
        FieldPosition spot = incomplete ? new FieldPosition(line, ball.Y, 0) : ball with { Z = 0 };
        float yardsGained = incomplete || possessionChanged
            ? 0
            : (float)((spot.X - line) * sign / FootballUnits.MetersPerYard);
        float lineToGain = (float)((down.LineToGainYardsFromOwnGoal - 50.0) * FootballUnits.MetersPerYard * sign);
        bool firstDown = !incomplete && !possessionChanged && !down.IsTryAttempt && (spot.X - lineToGain) * sign >= 0;

        var setup = new AfterPlaySetup(
            whistle,
            offenseSlots,
            outcome,
            spot,
            _activePlayOptions.AttackSign,
            possessionChanged,
            firstDown,
            yardsGained,
            offenseScored,
            hero,
            whistle.Passing?.Diagnostics.Target,
            // A defender who had it in his hands and let it go broke it up as well.
            Last(SimulationEventKind.PassDefended) ?? (Last(SimulationEventKind.CatchFailed) is { } spilled && spilled.Value > offenseSlots ? spilled : null),
            interception,
            grounded,
            Seed: unchecked(_config.Seed * 7_368_787UL + (ulong)whistle.MatchId.Value * 1_000_003UL + (ulong)commit.After.PlayNumber),
            Previous: _previousPlaySnapshot,
            Story: TellPlay(commit, whistle, outcome, hero, incomplete, yardsGained, (lineToGain - spot.X) * sign));
        _afterPlay = new AfterPlayChoreography(setup);
        Remember(_afterPlay);
        if (_cutaway.TryBegin(outcome, possessionChanged, yardsGained, hero, possessionChanged ? -sign : sign) &&
            OS.HasFeature("movie"))
        {
            GD.Print($"OPENGRIDIRON_CUTAWAY play={commit.After.PlayNumber} outcome={outcome} turnover={possessionChanged} " +
                string.Create(CultureInfo.InvariantCulture, $"yards={yardsGained:0.0}"));
        }

        _afterPlayPose = null;
        _afterPlayCameraGlideStart = -1;
        _afterPlayAttackSign = _activePlayOptions.AttackSign;
        _afterPlayFromKick = false;
        _afterPlayCameraFrom = null;
        _playView.ReleaseContactForAfterPlay();
        PresentAfterPlay(_bundle.Match.Snapshot, 0);
        BeginAfterPlayBallRelay(whistle, new System.Numerics.Vector3(spot.X, spot.Y, 0));
        return true;
    }

    // What each player did about his last play, by who he is and not where he lined up.
    private readonly Dictionary<int, string> _lastActs = [];

    private int CharacterOf(PlayerId player)
    {
        if (_activeRosterIdentities.GetValueOrDefault(player) is not { } identity)
        {
            return player.Value;
        }

        // The same man is the same man all game, whichever slot he is in.
        uint hash = 2166136261;
        foreach (char c in identity.RosterPlayer.Name)
        {
            hash = (hash ^ c) * 16777619;
        }

        return (int)((hash ^ (uint)identity.RosterPlayer.JerseyNumber) & 0x7FFFFFFF);
    }

    private void Remember(AfterPlayChoreography plan)
    {
        foreach ((PlayerId player, string act) in plan.Shown)
        {
            _lastActs[CharacterOf(player)] = act;
        }
    }

    /// <summary>What the play was about, from what has been committed: nothing here is guessed ahead or written back.</summary>
    private AfterPlayStory TellPlay(ExhibitionCommit commit, MatchSnapshot whistle, AfterPlayOutcome outcome, PlayerId? hero, bool incomplete, float yardsGained, float shortMeters)
    {
        ExhibitionSnapshot before = commit.Before;
        PassDiagnostics? pass = whistle.Passing?.Diagnostics;
        bool Has(SimulationEventKind kind) => _playFacts.Any(fact => fact.Kind == kind);
        PlayerId? Of(SimulationEventKind kind) => _playFacts.LastOrDefault(fact => fact.Kind == kind) is { } fact ? fact.PlayerId : null;
        PlayerSnapshot? At(PlayerId? player) => player is { } id ? whistle.Players.FirstOrDefault(p => p.PlayerId == id) : null;
        float Apart(PlayerSnapshot a, System.Numerics.Vector3 b) => new System.Numerics.Vector2(a.PositionMeters.X - b.X, a.PositionMeters.Y - b.Y).Length();
        PlayerSnapshot? NearestOf(System.Numerics.Vector3 point, Func<PlayerId, bool> who) => whistle.Players.Where(p => who(p.PlayerId)).MinBy(p => Apart(p, point));

        bool defended = Has(SimulationEventKind.PassDefended);
        bool missed = pass is
        {
            Reason: CatchReason.OutsideReach or CatchReason.AboveReach or CatchReason.BelowReach or CatchReason.NoOpportunity or
            CatchReason.Underthrown or CatchReason.Overthrown
        };
        PlayerSnapshot? target = At(pass?.Target);
        PlayerSnapshot? spilled = At(Of(SimulationEventKind.CatchFailed));
        bool defenderSpilled = spilled is not null && whistle.Players[0].TeamId != spilled.TeamId;
        // With a man on him it was a contest that nobody won.
        bool dropped = incomplete && !defended && spilled is not null && !defenderSpilled &&
            NearestOf(spilled.PositionMeters, id => At(id)!.TeamId != spilled.TeamId) is { } closest && Apart(closest, spilled.PositionMeters) > 0.9f;
        bool nearPick = incomplete && defenderSpilled;
        if (!nearPick && incomplete && defended && At(Of(SimulationEventKind.PassDefended)) is { } breaker && target is not null &&
            (_previousPlaySnapshot ?? whistle).Passing?.Ball.PositionMeters is { } ball)
        {
            // It hit him, and nobody else was near it.
            nearPick = Apart(breaker, ball) < 0.9f && Apart(target, ball) > 1.25f;
        }

        PlayerId? beaten = null;
        bool thrown = Has(SimulationEventKind.PassReleased);
        if (thrown && target is not null && (incomplete && !defended || yardsGained >= 15f || outcome == AfterPlayOutcome.Touchdown) &&
            NearestOf(target.PositionMeters, id => _activeRosterIdentities.GetValueOrDefault(id)?.RoleLabel is "CB" or "S") is { } cover && Apart(cover, target.PositionMeters) is > 1.5f and < 9f)
        {
            beaten = cover.PlayerId;
        }

        bool sacked = Has(SimulationEventKind.QuarterbackSacked);
        PlayerId? missedBlock = sacked && At(hero) is { } down
            ? NearestOf(down.PositionMeters, id => _activeRosterIdentities.GetValueOrDefault(id)?.RoleLabel is "C" or "G" or "T")?.PlayerId : null;
        GameClockState clock = before.GameClock;
        float left = clock.RemainingTicks / (float)ExhibitionMatch.TickRateHz;
        bool late = clock.Quarter is 2 or >= 4 && left < 120f;
        int margin = Math.Abs(before.Score.HomeScore - before.Score.AwayScore), number = before.DownDistance.IsTryAttempt ? 0 : before.DownDistance.Down;
        float weight = 0.2f + (number >= 4 ? 0.45f : number == 3 ? 0.3f : 0f) + (clock.Quarter >= 4 && margin <= 8 ? 0.35f : 0f) + (late ? 0.1f : 0f);
        var men = new Dictionary<PlayerId, AfterPlayMan>();
        foreach (PlayerSnapshot player in whistle.Players)
        {
            ActorRosterIdentity? identity = _activeRosterIdentities.GetValueOrDefault(player.PlayerId);
            int character = CharacterOf(player.PlayerId);
            men[player.PlayerId] = new AfterPlayMan(identity?.RoleLabel ?? "", identity is null ? 0f : Math.Clamp(1f - identity.Stamina, 0f, 1f), character, _lastActs.GetValueOrDefault(character));
        }

        return new AfterPlayStory(number, shortMeters / (float)FootballUnits.MetersPerYard, Math.Clamp(weight, 0f, 1f),
            Brief: commit.After.HurryUpActive || before.HurryUpActive || late && clock.Running)
        {
            Passer = thrown ? Of(SimulationEventKind.PassReleased) : men.FirstOrDefault(static pair => pair.Value.Role == "QB").Key is { Value: > 0 } passer ? passer : null,
            Tackler = whistle.Contact?.Diagnostics?.LastTackler,
            Sacked = sacked,
            Dropped = dropped,
            Uncatchable = incomplete && !defended && spilled is null && missed,
            NearPick = nearPick,
            Fumbler = Of(SimulationEventKind.FumbleForced),
            Beaten = beaten,
            MissedBlock = missedBlock,
            BallInLeftArm = hero is { } holder && _activePlayActors.GetValueOrDefault(holder)?.BallInLeftArm == true,
            Men = men
        };
    }

    private void DiscardAfterPlay()
    {
        _cutaway.End();
        _afterPlay = null;
        _afterPlayPose = null;
        _afterPlayCameraGlideStart = -1;
        _afterPlayFromKick = false;
        _afterPlayCameraFrom = null;
    }

    /// <summary>
    /// Once the ruling is committed the next huddle's framing is known: glide from the live follow camera to it
    /// over the rest of the between-play beat instead of cutting at the huddle. A flipped field or a kickoff keeps
    /// the existing cut.
    /// </summary>
    private void BeginAfterPlayCameraGlide(ExhibitionSnapshot after)
    {
        if (_afterPlay is null || after.DownDistance.IsKickoff || after.DownDistance.AttackSign != _afterPlayAttackSign ||
            _playView is null)
        {
            return;
        }

        Transform3D target = ExhibitionHuddleTransition.CameraAt(after.DownDistance, after.BallSpotYMeters, _overviewOpen);
        if ((_afterPlayCameraFrom ?? _playView.Camera.GlobalTransform).Origin.DistanceTo(target.Origin) > 95f)
        {
            return;
        }

        float remaining = (float)Math.Max(AfterPlayMinimumHoldSeconds,
            Math.Max(_phaseHoldSeconds, _afterPlay.SettledSeconds - _afterPlay.ElapsedSeconds));
        // Keep the follow shot on the touchdown group or dead ball until the final beat.
        bool holdFollowShot = _afterPlay.Outcome == AfterPlayOutcome.Touchdown || _afterPlay.HasDeadBallMotion;
        _afterPlayCameraGlideSeconds = holdFollowShot ? AfterPlayMinimumHoldSeconds : remaining;
        _afterPlayCameraGlideStart = _afterPlay.ElapsedSeconds + remaining - _afterPlayCameraGlideSeconds;
    }

    private void PresentAfterPlay(ExhibitionSnapshot snap, double delta)
    {
        AfterPlayChoreography afterPlay = _afterPlay!;
        PlayView view = _playView!;
        double seconds = _paused || !double.IsFinite(delta) ? 0 : Math.Clamp(delta, 0, 0.1);
        if (!ReferenceEquals(_crowdOwner, afterPlay) || _crowd is null)
        {
            _crowd = new CrowdSpacing(afterPlay.Whistle.Players.Count);
            _crowdOwner = afterPlay;
        }

        MatchSnapshot previous = _afterPlayPose ?? afterPlay.Sample();
        foreach (AfterPlayCue cue in afterPlay.Advance(seconds))
        {
            DispatchAfterPlayCue(afterPlay, cue);
        }

        // Walkers step around each other; players on the turf, coasting or reacting hold their planned spots.
        MatchSnapshot current = _crowd.Apply(afterPlay.Sample(), (float)seconds,
            i => afterPlay.IsWalkingOff(i) ? 1f : 0f);
        _afterPlayPose = current;
        _motions.Clear();
        for (int i = 0; i < current.Players.Count; i++)
        {
            PlayerSnapshot player = current.Players[i];
            PlayerPhysicalProperties physical = _visuals.TryGetValue(player.PlayerId, out PlayVisual? visual)
                ? visual.Physical : LocomotionProfiles.WideReceiver;
            _motions[player.PlayerId] = PracticeMotion.From(previous.Players[i], player, Math.Max(seconds, 1.0 / 240),
                physical);
        }

        view.SetPlayArtInspect(false);
        if (_activePlayOptions is not null)
        {
            view.SetFrame(new PlayFrameState(PlayPhase.Result, _activePlayOptions, null, string.Empty, null, null)
            { Muted = _feel.Muted });
        }

        view.UpdateMotion(_motions, _paused, snap: false);
        view.Present(WithoutHeldBall(previous), WithoutHeldBall(current), 1, _motions, _paused, CommandRejection.None,
            string.Empty);
        DrawRelayBall(view);
        if (!_afterPlayFromKick)
        {
            ApplyPlayActorCues(snap, current);
        }

        view.TrackCamera(seconds, _feel.FollowDistanceMeters, _feel.FollowPitchDegrees, _paused);
        if (snap.Phase is ExhibitionPhase.PenaltyEnforcement or ExhibitionPhase.QuarterBreak ||
            !_presentationEnabled || _cutaway.Present(!afterPlay.Skipped && _cutaway.Subject is { } subject &&
                _activePlayActors.TryGetValue(subject, out ContactActor? subjectActor) ? subjectActor.Root.GlobalPosition : null,
                seconds, view.Camera, _cutaway.NeedsAim ? CutawayObstacles() : null))
        {
            return;
        }

        if (snap.Phase == ExhibitionPhase.DeadBall && !view.Camera.Current)
        {
            view.Camera.MakeCurrent();
        }
        else if (snap.Phase is ExhibitionPhase.BetweenPlays or ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap &&
                 _afterPlayCameraGlideStart >= 0)
        {
            float progress = ExhibitionHuddleTransition.Ease(Math.Clamp(
                (afterPlay.ElapsedSeconds - _afterPlayCameraGlideStart) / Math.Max(0.05f, _afterPlayCameraGlideSeconds),
                0f, 1f));
            _overviewCamera.GlobalTransform = (_afterPlayCameraFrom ?? view.Camera.GlobalTransform).InterpolateWith(
                ExhibitionHuddleTransition.CameraAt(snap.DownDistance, snap.BallSpotYMeters, _overviewOpen), progress);
            _overviewCamera.Fov = Mathf.Lerp(_afterPlayCameraFrom is null ? view.Camera.Fov : _afterPlayCameraFromFov,
                ExhibitionHuddleTransition.BetweenPlayFovDegrees, progress);
            _overviewCamera.MakeCurrent();
        }
    }

    /// <summary>How far the body is from the spot it was ruled down on, and the way he will face as he gets up.</summary>
    private static (FieldDirection Offset, double? Heading) LiesAt(ContactActor actor)
    {
        (Vector3 offset, Vector3 head) = actor.RestingBody();
        FieldPosition fieldOffset = FieldCoordinates.FromGodot(new FieldPosition(offset.X, offset.Y, offset.Z));
        FieldPosition fieldHead = FieldCoordinates.FromGodot(new FieldPosition(head.X, head.Y, head.Z));
        return (new FieldDirection(fieldOffset.X, fieldOffset.Y), fieldHead.X * fieldHead.X + fieldHead.Y * fieldHead.Y > 0.04f
            ? Math.Atan2(fieldHead.Y, fieldHead.X) : null);
    }

    private void DispatchAfterPlayCue(AfterPlayChoreography afterPlay, AfterPlayCue cue)
    {
        ContactActor? actor = _activePlayActors.GetValueOrDefault(cue.Player);
        if (cue.Kind == AfterPlayCueKind.GetUp)
        {
            if (actor is not null)
            {
                // Put the root under the body where the presentation tackle left it, facing along the body.
                (FieldDirection offset, double? heading) = LiesAt(actor);
                afterPlay.AnchorRestingBody(cue.Player, offset, heading);
            }

            _playView?.BeginGetUp(cue.Player, cue.Clip is null ? AfterPlayChoreography.GetUpPlaybackScale : cue.Pace, cue.Clip);
        }
        else if (cue.Kind is AfterPlayCueKind.Act or AfterPlayCueKind.Carry)
        {
            if (cue.Clip is { } act)
            {
                actor?.PlayAct(act, cue.HoldSeconds, cue.Pace, cue.Kind == AfterPlayCueKind.Carry);
            }
            else
            {
                actor?.StopLayer(0.3f);
            }
        }
        else if (cue.Kind == AfterPlayCueKind.Rest)
        {
            if (actor is { OnGround: true })
            {
                (FieldDirection offset, double? heading) = LiesAt(actor);
                afterPlay.ReportRest(cue.Player, offset, heading ?? afterPlay.Whistle.Players.First(p => p.PlayerId == cue.Player).HeadingRadians, ContactView.LiesHow(actor));
            }
        }
        else if (cue.Kind == AfterPlayCueKind.Together)
        {
            if (cue.Partner is { } partner && cue.Clip is { } family)
            {
                bool helps = family.StartsWith("TeammateHelpUp", StringComparison.Ordinal);
                if (helps && _activePlayActors.GetValueOrDefault(partner) is { } down)
                {
                    (FieldDirection offset, double? heading) = LiesAt(down);
                    afterPlay.AnchorRestingBody(partner, offset, heading);
                }

                _playView?.StartTogether(cue.Player, partner, family, helps ? AfterPlayChoreography.HelpPlaybackScale : 1f);
            }
        }
        else
        {
            actor?.PlayAfterPlayReaction(cue.Reaction, cue.HoldSeconds);
        }
    }

    /// <summary>A jog over the longest re-alignment: quick for a split change, about a second across the formation.</summary>
    internal static float ReformSeconds(MatchSnapshot from, MatchSnapshot to) =>
        Math.Clamp(FarthestMove(from, to) / 6f + 0.25f, 0.35f, 1.6f);

    /// <summary>
    /// The huddle break: the standard beat, stretched so the farthest player (a wide split, or a unit still walking in
    /// from the dead-ball spot) jogs to his mark instead of sprinting; it stays inside the AI's two-second ready
    /// window, and a late play clock keeps the quick break.
    /// </summary>
    internal static float BreakSeconds(MatchSnapshot from, MatchSnapshot to, PlayClockState clock)
    {
        float standard = ExhibitionHuddleTransition.BreakDurationSeconds(clock, ExhibitionMatch.TickRateHz);
        return standard < ExhibitionHuddleTransition.StandardBreakSeconds
            ? standard
            : Math.Clamp(FarthestMove(from, to) / 12f, standard, 1.8f);
    }

    /// <summary>
    /// The break after a late call's hurried huddle: a bit quicker than the standard break (the hurried profile
    /// runs at a steadier pace and only eases off over the last stretch), never quicker than a late-clock break.
    /// </summary>
    internal static float HurriedBreakSeconds(MatchSnapshot huddle, MatchSnapshot formation, PlayClockState clock) =>
        Math.Max(ExhibitionHuddleTransition.LateClockBreakSeconds, 0.85f * BreakSeconds(huddle, formation, clock));

    private static float FarthestMove(MatchSnapshot from, MatchSnapshot to)
    {
        float farthest = 0;
        for (int i = 0; i < Math.Min(from.Players.Count, to.Players.Count); i++)
        {
            farthest = Math.Max(farthest, FieldPosition.Distance(from.Players[i].PositionMeters, to.Players[i].PositionMeters));
        }

        return farthest;
    }

    private void FinishHuddleBreak()
    {
        if (_huddle is not { Breaking: true } || _currentPlaySnapshot is null)
        {
            return;
        }

        _huddle = null;
        _huddlePose = null;
        _huddlePoseOffense = null;
        _huddleBallHeld = null;
        DiscardBallRelay();
        _playView?.SetPlayersOnMarks(null);
        _playView?.Reset(_currentPlaySnapshot);
        RefreshPlayMotions(snap: true);
        _playView?.Camera.MakeCurrent();
        _hud.DismissStaleResultBanner();
        PresentActivePlay(0);
    }

    /// <summary>
    /// Playbook view for the caller: the authored book with the committed flipped definition substituted for the
    /// active play. Other plays stay authored, so browsing and audible lists are unchanged.
    /// </summary>
    private IReadOnlyDictionary<string, PlayDefinition> CommittedOffenseBook(ExhibitionSnapshot snap)
    {
        IReadOnlyDictionary<string, PlayDefinition> authored = _bundle.Match.OffensePlaybook;
        if (snap.OffenseFlip is not { } flip || !authored.ContainsKey(flip.PlayId))
        {
            return authored;
        }

        var committed = new Dictionary<string, PlayDefinition>(authored, StringComparer.Ordinal)
        {
            [flip.PlayId] = flip.CommittedPlay
        };
        return committed;
    }

    private void EnsurePlayViewBound(ExhibitionSnapshot snap, MatchSnapshot activeSnap)
    {
        if (snap.SelectedOffensePlayId is null || snap.SelectedDefensePlayId is null ||
            !_bundle.Match.OffensePlaybook.TryGetValue(snap.SelectedOffensePlayId, out PlayDefinition? authoredOffense) ||
            !_bundle.Match.DefensePlaybook.TryGetValue(snap.SelectedDefensePlayId, out PlayDefinition? defensePlay))
        {
            return;
        }

        // A committed flip publishes the exact mirrored definition the authority is executing; never re-derive art
        // from the authored playbook when the two could disagree.
        PlayDefinition offensePlay = snap.OffenseFlip is { } flip &&
            string.Equals(flip.PlayId, snap.SelectedOffensePlayId, StringComparison.Ordinal)
                ? flip.CommittedPlay
                : authoredOffense;

        if (_boundPlayIdentity == activeSnap.MatchId.Value && _viewOffenseSide == snap.Possession && _playView is not null)
        {
            return;
        }

        // A human called the play while players are still getting up or celebrating: the break waits (with the
        // authority held) until everyone is on his feet, then hurries the unit through the huddle to the line.
        if (_presentationEnabled && snap.Phase == ExhibitionPhase.PreSnap && _afterPlay is { Skipped: false, Settled: false } &&
            activeSnap.Players.Count == 22)
        {
            _breakDeferred = true;
            return;
        }

        _breakDeferred = false;

        if (snap.HotRoute is { } hotRoute &&
            offensePlay.Assignments.Any(a => a.Slot == hotRoute.Slot && a.Kind == AssignmentKind.PassRoute))
        {
            offensePlay = offensePlay.WithRoute(hotRoute.Slot, hotRoute.Route, hotRoute.DepthMeters);
        }

        // An audible, flip or strength call on the same down re-forms the unit already standing at the line: walk
        // the players from the formation on screen to the new one rather than resetting them onto it.
        bool presentBreak = _presentationEnabled || PresentHuddleBreakForCheck;
        MatchSnapshot? reform = presentBreak && snap.Phase == ExhibitionPhase.PreSnap && _playView is not null &&
            _viewOffenseSide == snap.Possession && _boundPreSnapPlayNumber == snap.PlayNumber &&
            _afterPlay is null && _huddle is null or { Breaking: true } && activeSnap.Players.Count == 22
                ? (_huddle is { Breaking: true } ? _huddlePose : _currentPlaySnapshot) is { Players.Count: 22 } shown
                    ? ExhibitionHuddleTransition.WithFormationRoster(shown, activeSnap, rolesSwapped: false)
                    : null
                : null;
        if (_huddle is not { Breaking: true } && reform is not null && FarthestMove(reform, activeSnap) < 0.05f)
        {
            reform = null; // a hot route or slide moves nobody; keep the pre-snap view as it is
        }

        _boundPreSnapPlayNumber = snap.Phase == ExhibitionPhase.PreSnap ? snap.PlayNumber : -1;

        float losWorldX = ExhibitionHuddleTransition.LineX(snap.DownDistance);
        var options = new PlayOptions(
            offensePlay,
            defensePlay,
            defensePlay.Shell ?? PlayOptionsParser.ShellFor(defensePlay.Id),
            Seed: (ulong)Math.Max(1, activeSnap.MatchId.Value),
            ScriptedQuarterback: ControlOf(snap.Possession) == ControlMode.Ai,
            LineOfScrimmageXMeters: losWorldX,
            AttackSign: snap.DownDistance.AttackSign,
            FullField: true)
        {
            ProtectionSlide = snap.ProtectionSlide,
            BallSpotYMeters = snap.BallSpotYMeters,
            FieldFormat = _config.Ruleset.FieldFormat,
            SkilledMovement = true
        };

        _activePlayOptions = options;
        _visuals = PlayVisuals.Build(options);
        _boundPlayIdentity = activeSnap.MatchId.Value;
        _previousPlaySnapshot = activeSnap;
        _currentPlaySnapshot = activeSnap;
        _livePlayTicks = 0;
        Array.Clear(_playCommandSeq);
        ClearLiveInput();
        _qbScrambleLatched = false;
        _humanThrowTarget = null;
        _targetOverride = null;
        _handoffTarget = PlayDrill.HandoffTarget(offensePlay);
        _receiverTargets = Array.AsReadOnly(PlayRouteGeometry.EligibleReceivers(options, activeSnap).ToArray());
        _defaultTarget = _receiverTargets.FirstOrDefault(target => offensePlay.Assignments.Any(
            a => a.Slot == target.Value - 1 && a.Kind == AssignmentKind.PassRoute));
        if (offensePlay is { Concept: PlayConcept.RunPassOption, ReadTargetSlot: >= 1 } &&
            _receiverTargets.Contains(new PlayerId(offensePlay.ReadTargetSlot + 1)))
        {
            _defaultTarget = new PlayerId(offensePlay.ReadTargetSlot + 1);
        }
        if (_defaultTarget == default(PlayerId) && _receiverTargets.Count > 0)
        {
            _defaultTarget = _receiverTargets[0];
        }
        else if (_defaultTarget == default(PlayerId))
        {
            _defaultTarget = null;
        }

        TeamSide defense = OtherTeam(snap.Possession);
        if (_defenderSelectionMatch != snap.MatchId || _defenderSelectionTeam != defense ||
            !DefenderRepositionControl.TryCommittedAlignment(activeSnap, snap.DownDistance, _controlledDefender, out _,
                snap.BallSpotYMeters))
        {
            _controlledDefender = new PlayerId(offensePlay.Slots.Count + 1);
            _defenderSelectionMatch = snap.MatchId;
            _defenderSelectionTeam = defense;
        }
        // A no-huddle snap can break straight from the after-play poses.
        bool carryBreakVelocity = _huddlePose is not null || _afterPlay is { Skipped: false, Settled: true };
        MatchSnapshot? fromHuddle = _huddlePose ?? (_afterPlay is not null ? _afterPlayPose : null);
        TeamSide? fromOffense = _huddlePose is not null ? _huddlePoseOffense : _viewOffenseSide;
        MatchSnapshot? breakStart = reform ?? (presentBreak && snap.Phase == ExhibitionPhase.PreSnap &&
            fromHuddle is { Players.Count: 22 } && activeSnap.Players.Count == 22
            ? ExhibitionHuddleTransition.WithFormationRoster(fromHuddle, activeSnap, fromOffense != snap.Possession)
            : null);
        // Called before the unit reached its huddle: hurry everyone in, break it together, then jog to the line.
        MatchSnapshot? huddleSpots = null;
        if (reform is null && breakStart is not null && fromHuddle is not null)
        {
            if (_huddle is { Breaking: false } gather && FarthestMove(fromHuddle, gather.Target) > 0.3f)
            {
                huddleSpots = gather.Target;
            }
            else if (_huddle is null && EarlyCaller && _afterPlay is { Skipped: false })
            {
                MatchSnapshot spots = ExhibitionHuddleTransition.Gather(fromHuddle, snap.DownDistance,
                    fromOffense != snap.Possession, snap.BallSpotYMeters);
                huddleSpots = FarthestMove(fromHuddle, spots) > 0.3f ? spots : null;
            }
        }

        MatchSnapshot? breakVia = huddleSpots is not null
            ? ExhibitionHuddleTransition.WithFormationRoster(huddleSpots, activeSnap, fromOffense != snap.Possession)
            : null;
        if (breakStart is not null && _afterPlay is { Skipped: true })
        {
            HideSceneReset();
            _ballRelay?.Complete();
        }

        DiscardAfterPlay();
        Vector3? shownBall = _playView is { BallVisible: true } ? _playView.BallVisualPosition : null;
        // The shot on screen now: a rebuilt PlayView below can take over as the viewport camera at its default pose.
        Camera3D shownCamera = GetViewport().GetCamera3D() ?? _overviewCamera;
        Transform3D shownCameraTransform = shownCamera.GlobalTransform;
        float shownCameraFov = shownCamera.Fov;
        Dictionary<PlayerId, ContactActor> shownActors = _activePlayActors;
        Node3D? retiredWorld = null;

        // Rebuild PlayView when possession flips so offense/defense uniform colors always match the teams!
        if (_playView is null || _viewOffenseSide != snap.Possession)
        {
            // Removed only after the new actors have picked up the old ones' gait (below).
            // Rename first so Godot does not auto-rename the replacement ExhibitionPlayWorld sibling.
            retiredWorld = _playWorldRoot;
            if (retiredWorld is not null)
            {
                retiredWorld.Name = "RetiredExhibitionPlayWorld";
            }

            _playWorldRoot = new Node3D { Name = "ExhibitionPlayWorld" };
            AddChild(_playWorldRoot);
            TeamDefinition offenseTeam = TeamFor(snap.Possession);
            TeamDefinition defenseTeam = TeamFor(OtherTeam(snap.Possession));
            var setup = new PlaySetup(options, PlayDebug.Off, string.Empty,
                [offensePlay.Id], [defensePlay.Id],
                new Dictionary<string, PlayDefinition>(StringComparer.Ordinal) { [offensePlay.Id] = offensePlay },
                new Dictionary<string, PlayDefinition>(StringComparer.Ordinal) { [defensePlay.Id] = defensePlay },
                options.Seed, 0)
            { FeelConfig = _feel };
            _playView = new PlayView(_playWorldRoot, breakStart ?? activeSnap, _simConfig, setup, options,
                new Color(offenseTeam.PrimaryColorHex), new Color(defenseTeam.PrimaryColorHex));
            _playView.ApplyFeelConfig(_feel);
            // Hide PlayView's practice CanvasLayer HUD so ExhibitionHud owns the broadcast chrome.
            if (_playWorldRoot.GetNodeOrNull<CanvasLayer>("PlayHud") is { } practiceHud)
            {
                practiceHud.Visible = false;
            }

            _viewOffenseSide = snap.Possession;
        }
        else
        {
            _playView.SetOptions(options, activeSnap);
            _playView.Reset(breakStart ?? activeSnap, keepStandingAnimation: breakStart is not null && carryBreakVelocity);
        }

        bool controllingDefense = ControlOf(snap.Possession) == ControlMode.Ai &&
            ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human;
        bool hasHumanControl = ControlOf(controllingDefense ? OtherTeam(snap.Possession) : snap.Possession) ==
            ControlMode.Human;
        _playView.SetHumanControl(hasHumanControl);
        _activeRosterIdentities = RosterIdentityResolver.ResolveFromAuthoritative(
            _bundle.Match,
            snap.Possession,
            offensePlay,
            defensePlay);
        _activePlayActors = _playWorldRoot is not null
            ? ContactActor.FindInScene(_playWorldRoot)
            : [];
        foreach ((PlayerId id, ContactActor actor) in _activePlayActors)
        {
            if (_activeRosterIdentities.TryGetValue(id, out ActorRosterIdentity? identity))
            {
                actor.SetRosterIdentity(identity);
            }
        }

        if (retiredWorld is not null)
        {
            // The rebuilt actors start on the poses on screen; let each continue the stride or idle of the actor that
            // stood there instead of restarting its animation.
            if (reform is null && breakStart is not null && fromHuddle is { Players.Count: 22 })
            {
                int[] sources = ExhibitionHuddleTransition.SlotSources(fromHuddle, fromOffense != snap.Possession);
                for (int i = 0; i < breakStart.Players.Count; i++)
                {
                    PlayerId shownId = fromHuddle.Players[sources[i]].PlayerId;
                    if (_activePlayActors.TryGetValue(breakStart.Players[i].PlayerId, out ContactActor? rebuilt) &&
                        shownActors.TryGetValue(shownId, out ContactActor? previousActor))
                    {
                        rebuilt.ContinueAnimationFrom(previousActor);
                    }
                }
            }

            RemoveChild(retiredWorld);
            retiredWorld.QueueFree();
        }

        _playView.SetManualControl(controllingDefense ? _controlledDefender : PlayDrill.QuarterbackId,
            controllingDefense, smoothCamera: false);
        // Kneel and spike cannot target a receiver: receiver hot-keys and the target ring would misstate the play.
        _playView.SuppressPassPrompts = PlayCallerCatalog.Classify(offensePlay, isOffense: true).IsClockPlay;
        _playView.SetDefensiveStrength(snap.DefensiveStrength);
        ApplyPlayActorCues(snap, activeSnap);
        if (PreviewKickKind(snap) is not null)
        {
            // A called punt or field goal shows its unit from the call: the placeholder scrimmage formation the
            // authority needs is never broken into or put on camera.
        }
        else if (breakStart is { } start)
        {
            _kickPresentation?.Hide();
            _playWorldRoot?.Show();
            _gatherWithKickActors = false;
            Transform3D breakStartCamera = shownCameraTransform;
            _overviewTarget = null;
            float breakDuration = reform is not null ? ReformSeconds(start, activeSnap)
                : breakVia is not null ? HurriedBreakSeconds(breakVia, activeSnap, snap.PlayClock)
                : BreakSeconds(start, activeSnap, snap.PlayClock);
            _huddle = new ExhibitionHuddleTransition(start, activeSnap, breakDuration, breakStartCamera,
                breaking: true, carryStartVelocity: carryBreakVelocity, via: breakVia);
            _breakHoldSeconds = 0;
            _huddlePose = start;
            _huddlePoseOffense = snap.Possession;
            _huddleBallHeld = null;
            // The rebuilt actors no longer carry the ball: the umpire already has it at the spot.
            if (reform is null)
            {
                if (_ballRelay is null && shownBall is { } loose)
                {
                    BeginBallRelay(loose, BallSpotWorld(snap), held: false, holderIndex: -1, delaySeconds: 0f);
                }

                _ballRelay?.AppearAtSpot(_officials.OfficialPosition(_ballRelayOfficial));
            }
            _overviewCamera.Fov = shownCameraFov;
            _overviewCamera.GlobalTransform = breakStartCamera;
            _overviewCamera.MakeCurrent();
        }
        else if (snap.Phase == ExhibitionPhase.PreSnap)
        {
            _huddle = null;
            _huddlePose = null;
            _huddlePoseOffense = null;
            DiscardBallRelay();
            if (_presentationEnabled)
            {
                _playView.Camera.MakeCurrent();
            }
        }

        PresentActivePlay(0.016);
    }

    private void RefreshPlayMotions(bool snap, bool holdMotion = false)
    {
        if (_currentPlaySnapshot is null || _previousPlaySnapshot is null)
        {
            return;
        }

        _motions.Clear();
        bool ended = !holdMotion && _currentPlaySnapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended;
        for (int i = 0; i < _currentPlaySnapshot.Players.Count; i++)
        {
            PlayerSnapshot current = _currentPlaySnapshot.Players[i];
            PlayerSnapshot previous = i < _previousPlaySnapshot.Players.Count ? _previousPlaySnapshot.Players[i] : current;
            PlayerPhysicalProperties physical = _visuals.TryGetValue(current.PlayerId, out PlayVisual? visual)
                ? visual.Physical
                : LocomotionProfiles.WideReceiver;
            _motions[current.PlayerId] = ended
                ? default
                : PracticeMotion.From(previous, current, _simConfig.StepSeconds, physical);
        }

        _playView?.UpdateMotion(_motions, _paused, snap);
    }

    internal void PresentActivePlay(double delta)
    {
        ExhibitionSnapshot snap = _bundle.Match.Snapshot;
        // The between-play lens frames above the caller sheet while it is up and tilts down to the huddles when it
        // is not; ease rather than cut as the sheet opens and closes.
        float openTarget = _playCaller.IsPlayCallerVisible ? 0f : 1f;
        _overviewOpen = _paused ? _overviewOpen : Mathf.MoveToward(_overviewOpen, openTarget, (float)delta * 2.6f);
        AdvanceOverviewCamera(delta);
        AdvanceBallRelay(snap, _paused ? 0 : delta);
        _officials.Sync(snap, _currentPlaySnapshot, _paused ? 0 : delta);
        if (_presentationEnabled)
        {
            if (IsPresentingKick)
            {
                return;
            }

            if (PreviewKickKind(snap) is { } kickKind)
            {
                ExhibitionKickPresentation view = KickView(snap);
                view.Preview(snap, kickKind, _paused ? 0 : delta, KickEntryPoses(snap));
                if (_kickMeter.IsActive && _kickMeter.PreviewForCheck is { } preview)
                {
                    view.ShowAimGuide(preview, _kickMeter.AimOnTargetForCheck);
                }
                else
                {
                    view.HideAimGuide();
                }

                return;
            }

            if (_kickPresentation is { Showing: true } && !_gatherWithKickActors)
            {
                _kickPresentation.Hide();
                _playWorldRoot?.Show();
                _playView?.SetPaused(_paused);
                if (_huddle is null && _playView is not null)
                {
                    _playView.Camera.MakeCurrent();
                }
                else
                {
                    _overviewCamera.MakeCurrent();
                }
            }

            if (_afterPlay is { Skipped: false, Settled: true } && _pendingGather && !snap.DownDistance.IsKickoff &&
                (_afterPlayFromKick && snap.Phase == ExhibitionPhase.BetweenPlays || snap.Phase == ExhibitionPhase.PlaySelection))
            {
                // A kick's units are spread over half the field: jog them into the huddles (an AI game holds the
                // call for it) rather than leaving it all to the pre-snap break. With the caller already open, the
                // gather starts as soon as the after-play has everyone on his feet.
                _pendingGather = false;
                BeginHuddleGather(snap, changedEnds: false, maxSeconds: _afterPlayFromKick ? 4.5f : 3.0f);
            }

            if (_breakDeferred && snap.Phase == ExhibitionPhase.PreSnap && snap.ActivePlaySnapshot is { } called)
            {
                if (_afterPlay is { Skipped: false, Settled: false } && _breakHoldSeconds >= MaxDeferredBreakSeconds)
                {
                    // Out of patience: cut to the break rather than hold the call any longer.
                    _afterPlay.Skip();
                }

                if (_afterPlay is not { Skipped: false, Settled: false })
                {
                    _breakDeferred = false;
                    _pendingGather = false;
                    EnsurePlayViewBound(snap, called);
                    return;
                }
            }

            if (_huddle is not null)
            {
                PresentHuddle(snap, delta);
                return;
            }

            if (_afterPlay is not null && _playView is not null)
            {
                PresentAfterPlay(snap, delta);
                return;
            }

            if (snap.Phase == ExhibitionPhase.PlaySelection && !snap.DownDistance.IsKickoff)
            {
                _overviewCamera.Fov = ExhibitionHuddleTransition.BetweenPlayFovDegrees;
                _overviewCamera.GlobalTransform = ExhibitionHuddleTransition.CameraAt(snap.DownDistance, snap.BallSpotYMeters, _overviewOpen);
                _overviewCamera.MakeCurrent();
                return;
            }

            if (_playView is not null && !_playView.Camera.Current &&
                snap.Phase is ExhibitionPhase.PreSnap or ExhibitionPhase.LivePlay or ExhibitionPhase.DeadBall)
            {
                _playView.Camera.MakeCurrent();
            }
        }
        else if (PresentHuddleBreakForCheck && _huddle is not null)
        {
            PresentHuddle(snap, delta);
            return;
        }
        else if (_afterPlay is not null && _huddle is null && _playView is not null)
        {
            PresentAfterPlay(snap, delta);
            return;
        }

        if (_playView is null || _currentPlaySnapshot is null || _previousPlaySnapshot is null || _activePlayOptions is null)
        {
            return;
        }

        PlayPhase phase = snap.Phase switch
        {
            ExhibitionPhase.PreSnap => PlayPhase.PreSnap,
            ExhibitionPhase.LivePlay => PlayPhase.Live,
            _ => PlayPhase.Result
        };
        bool controllingDefense = ControlOf(snap.Possession) == ControlMode.Ai &&
            ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human;
        if (controllingDefense && phase == PlayPhase.Live && DefensiveCarrier(_currentPlaySnapshot) is { } defensiveCarrier)
        {
            _controlledDefender = defensiveCarrier;
        }

        if (phase != PlayPhase.Live)
        {
            _inputStabilizer.Reset();
        }

        PlayerId controlled = controllingDefense
            ? _controlledDefender
            : OffensiveCarrier(_currentPlaySnapshot) ?? PlayDrill.QuarterbackId;
        ForwardPassState passState = ForwardPassEligibility.Evaluate(_activePlayOptions, _currentPlaySnapshot);
        PlayerId? selectedTarget = !controllingDefense && (phase == PlayPhase.PreSnap || passState.CanThrowForwardPass)
            ? SelectedTarget()
            : null;

        _playView.GamepadReceiverPrompts = _gamepadReceiverPrompts;
        _playView.SetManualControl(controlled, controllingDefense, smoothCamera: true);
        _playView.SetDefensiveStrength(snap.DefensiveStrength);
        _playView.SetAimingPassLead(!controllingDefense && phase == PlayPhase.Live && passState.CanThrowForwardPass
            ? PracticeInput.ReadPassLead(_playView.CameraBasis, _feel)
            : default);
        _playView.SetFrame(new PlayFrameState(phase, _activePlayOptions, null, string.Empty, _humanThrowTarget, null)
        {
            SelectedTarget = selectedTarget,
            PassStyleLabel = _passStyle.ToString(),
            ControllingDefense = controllingDefense,
            ProtectBallHeld = _protectBallHeld && phase == PlayPhase.Live,
            ThrowChargeFraction = _throwGesture is { } g
                ? Math.Clamp((_livePlayTicks - g.StartTick) / (float)(_feel.TouchMaxHoldTicks + 1), 0f, 1f)
                : 0f,
            Muted = _feel.Muted
        });

        float alpha = phase == PlayPhase.Live ? (float)Math.Clamp(_tickAccumulator, 0, 1) : 1f;
        _playView.SetPlayArtInspect(phase == PlayPhase.PreSnap && PracticeInput.IsPlayArtInspectHeld());
        bool hasHumanControl = ControlOf(controllingDefense ? OtherTeam(snap.Possession) : snap.Possession) ==
            ControlMode.Human;
        _playView.Present(_previousPlaySnapshot, _currentPlaySnapshot, alpha, _motions, _paused,
            CommandRejection.None, string.Empty, _protectBallHeld ? controlled : null, hasHumanControl);
        ApplyPlayActorCues(snap, _currentPlaySnapshot);
        bool preSnap = phase == PlayPhase.PreSnap;
        if (preSnap && !_paused)
        {
            // A held pre-snap commits no play steps, so nothing else drives locomotion once the break has finished
            // (and its reset left every rig on Idle): start the stance each actor's state now names.
            _playView.SettleStances();
        }
        _playView.TrackCamera(delta,
            preSnap ? _feel.PreSnapDistanceMeters : _feel.FollowDistanceMeters,
            preSnap ? _feel.PreSnapPitchDegrees : _feel.FollowPitchDegrees,
            _paused);
    }

    private void PresentHuddle(ExhibitionSnapshot snap, double delta)
    {
        ExhibitionHuddleTransition transition = _huddle!;
        Transform3D cameraTarget = ExhibitionHuddleTransition.CameraAt(snap.DownDistance, snap.BallSpotYMeters, _overviewOpen);
        if (transition.Complete)
        {
            if (transition.Breaking)
            {
                FinishHuddleBreak();
            }

            return;
        }

        if (!ReferenceEquals(_crowdOwner, transition) || _crowd is null)
        {
            _crowd = new CrowdSpacing(transition.Target.Players.Count, transition.Target, transition.Via);
            _crowdOwner = transition;
        }

        double seconds = _paused ? 0 : delta;
        // A human's call fast-forwards the break: the unit hurries to the line on a quicker clock.
        double playback = seconds * BreakPlaybackRate(transition);
        MatchSnapshot previous = _huddlePose!;
        transition.Advance(playback);
        MatchSnapshot current = _crowd.Apply(transition.Sample(), (float)playback, mobility: null,
            arrival: transition.PlayerProgress,
            ahead: transition.SampleAt(transition.ElapsedSeconds + CrowdSpacing.LookAheadSeconds));
        _huddlePose = current;

        float targetFov = ExhibitionHuddleTransition.BetweenPlayFovDegrees;
        if (_gatherWithKickActors)
        {
            _kickPresentation?.PresentHuddle(current, seconds);
        }
        else if (_playView is not null && _activePlayOptions is not null)
        {
            _motions.Clear();
            for (int i = 0; i < current.Players.Count; i++)
            {
                PlayerSnapshot player = current.Players[i];
                PlayerPhysicalProperties physical = _visuals.TryGetValue(player.PlayerId, out PlayVisual? visual)
                    ? visual.Physical : LocomotionProfiles.WideReceiver;
                _motions[player.PlayerId] = PracticeMotion.From(previous.Players[i], player, Math.Max(seconds, 0.001), physical);
            }

            _playView.SetPlayArtInspect(false);
            _playView.SetPlayersOnMarks(transition.Breaking ? PlayersOnMarks(transition, current) : null);
            _playView.SetFrame(new PlayFrameState(PlayPhase.Result, _activePlayOptions, null, string.Empty, null, null)
            { Muted = _feel.Muted });
            _playView.UpdateMotion(_motions, _paused, snap: false);
            // The carrier keeps the ball through the walk-in until he tosses it to the umpire.
            PassingSnapshot? held = transition.Breaking || _ballRelay is { Held: false } ? null : _huddleBallHeld;
            _playView.Present(WithBall(previous, held), WithBall(current, held), 1, _motions, _paused,
                CommandRejection.None, string.Empty);
            DrawRelayBall(_playView);

            if (transition.Breaking && _currentPlaySnapshot is { } formation)
            {
                bool defense = ControlOf(snap.Possession) == ControlMode.Ai && ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human;
                _playView.UpdateCameraContext(formation, defense, preSnap: true);
            }

            _playView.TrackCamera(seconds, _feel.PreSnapDistanceMeters, _feel.PreSnapPitchDegrees, _paused);
            if (transition.Breaking)
            {
                cameraTarget = _playView.Camera.GlobalTransform;
                targetFov = _playView.Camera.Fov;
            }
        }

        if (transition.Breaking)
        {
            _overviewCamera.GlobalTransform = ExhibitionHuddleTransition.SampleCamera(
                transition.StartCamera, cameraTarget, breaking: true, transition.Progress);
            _overviewCamera.Fov = Mathf.Lerp(ExhibitionHuddleTransition.BetweenPlayFovDegrees, targetFov,
                ExhibitionHuddleTransition.Ease(transition.Progress));
        }
    }

    /// <summary>Who has reached his formation mark (not a huddle spot) during a break, and takes his stance there.</summary>
    private HashSet<PlayerId> PlayersOnMarks(ExhibitionHuddleTransition transition, MatchSnapshot poses)
    {
        _playersOnMarks.Clear();
        for (int i = 0; i < poses.Players.Count; i++)
        {
            if ((!transition.InLead || transition.GoesStraightToSpot(i)) && transition.PlayerProgress(i) >= 1f)
            {
                _playersOnMarks.Add(poses.Players[i].PlayerId);
            }
        }

        return _playersOnMarks;
    }

    private static MatchSnapshot WithBall(MatchSnapshot poses, PassingSnapshot? ball) =>
        ball is null ? poses : new MatchSnapshot(poses.MatchId, poses.Tick, poses.Players,
            ball with { PhaseStartedTick = poses.Tick, ScheduledTransitionTick = null });

    /// <summary>Once the umpire's relay has the ball, no player's hands draw it any more.</summary>
    private MatchSnapshot WithoutHeldBall(MatchSnapshot poses) =>
        _ballRelay is { OwnsBall: true } && poses.Passing is { Ball.Owner: not null } passing
            ? new MatchSnapshot(poses.MatchId, poses.Tick, poses.Players,
                passing with { Ball = passing.Ball with { Owner = null, Phase = BallPhase.Dead } }, poses.Contact,
                poses.Intelligence)
            : poses;

    private void DrawRelayBall(PlayView view)
    {
        if (_ballRelay is { OwnsBall: true } relay)
        {
            view.PlaceDeadBall(relay.BallPosition);
        }
    }

    /// <summary>The ruled spot (or, before the ruling, the presentation's estimate) on the turf, in world space.</summary>
    private static Vector3 BallSpotWorld(ExhibitionSnapshot snap) => PracticeField.Point(new System.Numerics.Vector3(
        ExhibitionHuddleTransition.LineX(snap.DownDistance), snap.BallSpotYMeters, 0f));

    private static int IndexOf(MatchSnapshot poses, PlayerId player)
    {
        for (int i = 0; i < poses.Players.Count; i++)
        {
            if (poses.Players[i].PlayerId == player)
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>At the whistle: the umpire comes in for the ball from whoever holds it, or for where it lies.</summary>
    private void BeginAfterPlayBallRelay(MatchSnapshot whistle, System.Numerics.Vector3 estimatedSpot)
    {
        if (_playView is not { BallVisible: true } view)
        {
            DiscardBallRelay();
            return;
        }

        float hash = FieldLayout.Reference.BallSpotHashYMeters;
        var spot = new System.Numerics.Vector3(estimatedSpot.X,
            float.IsFinite(estimatedSpot.Y) ? Math.Clamp(estimatedSpot.Y, -hash, hash) : 0f, 0f);
        PlayerId? owner = whistle.Passing?.Ball.Owner;
        int holder = owner is { } id ? IndexOf(whistle, id) : -1;
        BeginBallRelay(view.BallVisualPosition, PracticeField.Point(spot), held: holder >= 0, holder, delaySeconds: 0.55f);
    }

    private void BeginBallRelay(Vector3 ballShown, Vector3 spot, bool held, int holderIndex, float delaySeconds)
    {
        _ballRelay = new BallSpotRelay(ballShown, spot, held, delaySeconds, FootballProperties.Reference.RadiusMeters);
        _ballRelayHolderIndex = holderIndex;
        _ballRelayOfficial = _officials.RelayOfficialFor(ballShown);
        if (!held && ballShown.DistanceTo(_ballRelay.Spot) < 0.3f)
        {
            // Already at the spot (a timeout walk-back from the line): it stays put.
            _ballRelay.Complete();
        }
    }

    private void DiscardBallRelay()
    {
        _ballRelay = null;
        _ballRelayHolderIndex = -1;
    }

    /// <summary>
    /// Advances the umpire's relay on its own clock (before <see cref="Officials.Sync"/>, which then poses him). The
    /// ruled spot replaces the whistle estimate once it is committed.
    /// </summary>
    private void AdvanceBallRelay(ExhibitionSnapshot snap, double delta)
    {
        if (_ballRelay is not { } relay || _playView is null)
        {
            return;
        }

        if (snap.Phase is not (ExhibitionPhase.LivePlay or ExhibitionPhase.DeadBall) && !snap.DownDistance.IsKickoff)
        {
            relay.SetSpot(BallSpotWorld(snap));
            if (snap.Phase is ExhibitionPhase.PlaySelection or ExhibitionPhase.PreSnap)
            {
                // The call is up: nobody waits for the umpire to jog in. He appears at the spot with the ball.
                relay.AppearAtSpot(_officials.OfficialPosition(_ballRelayOfficial));
            }
        }

        bool available = relay.Held
            ? _afterPlay is not { Skipped: false } afterPlay || afterPlay.IsWalkingOff(_ballRelayHolderIndex)
            : _afterPlay is not { BallStillMoving: true };
        relay.Advance((float)delta, _playView.BallVisualPosition, available,
            _officials.OfficialPosition(_ballRelayOfficial), _officials.OfficialYaw(_ballRelayOfficial));
        if (relay.ControlsOfficial)
        {
            _officials.DriveSpotter(_ballRelayOfficial, relay.OfficialPosition, relay.OfficialYaw, relay.Pose);
        }
    }

    private void HandlePreSnapInput(InputEvent @event, ExhibitionSnapshot snap)
    {
        bool stickMotion = @event is InputEventJoypadMotion;
        if ((!stickMotion && !@event.IsPressed()) || @event.IsEcho())
        {
            return;
        }

        if (TryHandleDefenderStepInput(@event, snap))
        {
            GetViewport().SetInputAsHandled();
            return;
        }

        if (DefensiveStrengthCue.IsFlipInput(@event) && snap.DefensiveStrength is { Eligible: true } strength &&
            ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human)
        {
            TrySubmitGameCommand(OtherTeam(snap.Possession), ExhibitionCommandKind.SetDefensiveStrength,
                strengthCall: DefensiveStrengthCue.NextCall(strength));
            GetViewport().SetInputAsHandled();
            return;
        }

        if (PlayControls.CommandFor(@event) is not { } command)
        {
            return;
        }

        switch (command)
        {
            case PlayCommand.Snap when ControlOf(snap.Possession) == ControlMode.Human:
                TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.Snap);
                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.FocusNext when ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human:
                // Pre-snap defender selection is available whenever the defense is human, even when
                // the offense is also human; offensive target focus stays on TargetPrev/TargetNext.
                SwitchDefender();
                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.Camera:
                _playView?.CycleCamera();
                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.Model:
                _playView?.ToggleModel();
                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.TargetPrev:
                CycleTarget(-1);
                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.TargetNext:
                CycleTarget(1);
                GetViewport().SetInputAsHandled();
                break;
            case >= PlayCommand.SelectTarget1 and <= PlayCommand.SelectTarget5 when ControlOf(snap.Possession) == ControlMode.Human:
                int preSnapIdx = (int)(command - PlayCommand.SelectTarget1);
                if (preSnapIdx < _receiverTargets.Count)
                {
                    _targetOverride = _receiverTargets[preSnapIdx];
                    _playView?.OnUiSound(PlayUiSound.Target);
                }

                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.CyclePassStyle when ControlOf(snap.Possession) == ControlMode.Human:
                _passStyle = (PassStyleMode)(((int)_passStyle + 1) % 4);
                _playView?.OnUiSound(PlayUiSound.Select);
                GetViewport().SetInputAsHandled();
                break;
        }
    }

    /// <summary>
    /// Production bindings for the #23 step: Arrows or the right stick nudge the pending target; Enter/A commits
    /// only while a target is pending, so an empty Enter/A still snaps exactly as before.
    /// </summary>
    private bool TryHandleDefenderStepInput(InputEvent @event, ExhibitionSnapshot snap)
    {
        if (@event.IsEcho())
        {
            return false;
        }

        if (@event is InputEventJoypadMotion motion)
        {
            if (motion.Axis is not (JoyAxis.RightX or JoyAxis.RightY))
            {
                return false;
            }

            float value = motion.AxisValue;
            if (MathF.Abs(value) < 0.35f)
            {
                _repositionStickArmed = true;
                return false;
            }

            if (!_repositionStickArmed || MathF.Abs(value) < 0.65f)
            {
                return false;
            }

            _repositionStickArmed = false;
            DefenderStepDirection stickDirection = motion.Axis == JoyAxis.RightX
                ? value > 0 ? DefenderStepDirection.Right : DefenderStepDirection.Left
                : value < 0 ? DefenderStepDirection.Press : DefenderStepDirection.Drop;
            if (IsDefenderStepAvailable(snap))
            {
                TryStepDefender(stickDirection);
            }

            return true;
        }

        if (@event is InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.A } &&
            _repositionPending is not null)
        {
            TryConfirmDefenderStep();
            return true;
        }

        if (@event is not InputEventKey { Pressed: true } key)
        {
            return false;
        }

        if (key.PhysicalKeycode == Key.Enter && _repositionPending is not null)
        {
            TryConfirmDefenderStep();
            return true;
        }

        DefenderStepDirection? keyboardDirection = key.PhysicalKeycode switch
        {
            Key.Up => DefenderStepDirection.Press,
            Key.Down => DefenderStepDirection.Drop,
            Key.Left => DefenderStepDirection.Left,
            Key.Right => DefenderStepDirection.Right,
            _ => null
        };
        if (keyboardDirection is not { } stepDirection)
        {
            return false;
        }

        if (IsDefenderStepAvailable(snap))
        {
            TryStepDefender(stepDirection);
        }

        return true;
    }

    private void HandleLivePlayInput(InputEvent @event, ExhibitionSnapshot snap)
    {
        int? joypad = @event is InputEventJoypadButton ? @event.Device : null;
        bool humanOffense = ControlOf(snap.Possession) == ControlMode.Human;
        bool humanDefense = ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human;
        ForwardPassState passState = _activePlayOptions is not null && _currentPlaySnapshot is not null
            ? ForwardPassEligibility.Evaluate(_activePlayOptions, _currentPlaySnapshot)
            : default;

        if (PlayControls.IsThrowReleaseEvent(@event, out int? iconIndex))
        {
            if (ReleaseThrow(new ThrowButton(joypad, iconIndex)))
            {
                GetViewport().SetInputAsHandled();
            }

            return;
        }

        if (humanOffense && _currentPlaySnapshot is { } moveSnap && OffensiveCarrier(moveSnap).HasValue &&
            _carrierMoves.Capture(@event, passState.CanThrowForwardPass, _feel.InputBufferTicks))
        {
            GetViewport().SetInputAsHandled();
            return;
        }

        if (humanOffense && passState.CanThrowForwardPass)
        {
            if (PlayControls.IsLiveThrowawayEvent(@event))
            {
                QueueThrowaway();
                GetViewport().SetInputAsHandled();
                return;
            }

            if (PlayControls.IsLivePumpEvent(@event) && _pendingPass.Kind == BallActionKind.None && !_throwGesture.HasValue)
            {
                _pendingPass = BallIntent.PumpFake;
                GetViewport().SetInputAsHandled();
                return;
            }

            if (PlayControls.TryGetLivePassReceiverButton(@event, out int directIcon, out bool directPressed) && directPressed)
            {
                if (_handoffTarget.HasValue && joypad.HasValue && directIcon == 0)
                {
                    _handoffQueued = true;
                }
                else if (directIcon < _receiverTargets.Count)
                {
                    _targetOverride = _receiverTargets[directIcon];
                    QueueThrow(new ThrowButton(joypad, directIcon), _receiverTargets[directIcon]);
                }

                GetViewport().SetInputAsHandled();
                return;
            }
        }

        if (humanDefense && !humanOffense && PlayControls.DefensiveTackleEffort(@event) is { } tackleEffort)
        {
            _defenseInput.Queue(_feel.InputBufferTicks, tackleEffort);
            GetViewport().SetInputAsHandled();
            return;
        }

        if (PlayControls.CommandFor(@event) is not { } command)
        {
            return;
        }

        switch (command)
        {
            case PlayCommand.Camera:
                _playView?.CycleCamera();
                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.Model:
                _playView?.ToggleModel();
                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.TargetPrev when humanOffense && passState.CanThrowForwardPass:
                CycleTarget(-1);
                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.TargetNext when humanOffense && passState.CanThrowForwardPass:
                CycleTarget(1);
                GetViewport().SetInputAsHandled();
                break;
            case >= PlayCommand.SelectTarget1 and <= PlayCommand.SelectTarget5 when humanOffense && passState.CanThrowForwardPass:
                int idx = (int)(command - PlayCommand.SelectTarget1);
                if (idx < _receiverTargets.Count)
                {
                    _targetOverride = _receiverTargets[idx];
                    QueueThrow(new ThrowButton(null, idx), _receiverTargets[idx]);
                }

                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.CyclePassStyle when humanOffense && passState.CanThrowForwardPass:
                _passStyle = (PassStyleMode)(((int)_passStyle + 1) % 4);
                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.Throwaway when humanOffense && passState.CanThrowForwardPass:
                QueueThrowaway();
                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.PassBlockHint or PlayCommand.Snap:
                if (humanOffense && passState.CanThrowForwardPass)
                {
                    if (_handoffTarget.HasValue)
                    {
                        _handoffQueued = true;
                    }
                    else
                    {
                        QueueThrow(new ThrowButton(joypad, null));
                    }
                }
                else if (humanOffense && _currentPlaySnapshot is not null && OffensiveCarrier(_currentPlaySnapshot).HasValue)
                {
                    // Once the quarterback becomes a runner (or another offensive carrier holds the ball),
                    // primary throw input cleanly switches to runner ball-protection control.
                    _runnerProtectBufferTicks = _feel.InputBufferTicks;
                }
                else if (humanDefense)
                {
                    _defenseInput.Queue(_feel.InputBufferTicks);
                }

                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.FocusNext when humanDefense && !humanOffense:
                SwitchDefender();
                GetViewport().SetInputAsHandled();
                break;
        }
    }

    private void SubmitLiveHumanInputs(ExhibitionSnapshot snap)
    {
        if (snap.ActivePlaySnapshot is not { } playSnap || _playView is null || _activePlayOptions is null)
        {
            return;
        }

        bool humanOffense = ControlOf(snap.Possession) == ControlMode.Human;
        bool humanDefense = ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human;

        if (humanOffense && OffensiveCarrier(playSnap) is { } carrier)
        {
            MoveIntent move = PracticeInput.Read(_playView.CameraInputFrame, _inputStabilizer, locomotion: true, _feel);
            bool qb = carrier == PlayDrill.QuarterbackId;
            ForwardPassState passState = ForwardPassEligibility.Evaluate(_activePlayOptions, playSnap);
            BallIntent ball = default;
            if (qb)
            {
                _qbScrambleLatched |= move.Sprint || !passState.BehindLineOfScrimmage || passState.IsQuarterbackRunner;
                if (_feel.AutoPocketKeepFacing && _activePlayOptions.Offense.Kind == PlayKind.Pass &&
                    !_qbScrambleLatched && passState.CanThrowForwardPass)
                {
                    move = move with { KeepFacing = true };
                }

                if (passState.CanThrowForwardPass)
                {
                    ball = ReadQuarterbackAction(move);
                }
                else
                {
                    _throwGesture = null;
                    _pendingPass = default;
                    _handoffQueued = false;
                }
            }
            else
            {
                _throwGesture = null;
                _pendingPass = default;
                _handoffQueued = false;
            }

            bool runnerProtectBuffered = _runnerProtectBufferTicks > 0;
            if (runnerProtectBuffered)
            {
                _runnerProtectBufferTicks--;
            }

            bool runnerMode = !qb || passState.IsQuarterbackRunner || _qbScrambleLatched ||
                _activePlayOptions.Offense.Kind == PlayKind.Run;
            _protectBallHeld = runnerMode && (PracticeInput.IsProtectBallHeld() || runnerProtectBuffered);
            ContactIntent contact = _carrierMoves.Take(playSnap, carrier) ??
                (_protectBallHeld ? ContactIntent.ProtectBall() : default);
            SubmitPlayCommand(snap.Possession, OffenseController, playSnap, carrier, move, ball, contact);
        }

        if (humanDefense && !humanOffense)
        {
            MoveIntent move = PracticeInput.Read(_playView.CameraInputFrame, _inputStabilizer, locomotion: true, _feel);
            BallIntent ball = default;
            ContactIntent contact;
            if (DefensiveCarrier(playSnap) is { } defensiveReturner)
            {
                _controlledDefender = defensiveReturner;
                _defenseInput.Clear();
                _protectBallHeld = PracticeInput.IsProtectBallHeld();
                contact = _protectBallHeld ? ContactIntent.ProtectBall() : default;
            }
            else
            {
                _protectBallHeld = false;
                move = _defenseInput.WithCoverageFacing(playSnap, _controlledDefender, move);
                (ball, contact) = _defenseInput.Read(playSnap, _controlledDefender, move, _activePlayOptions.AttackSign);
            }

            SubmitPlayCommand(OtherTeam(snap.Possession), DefenseController, playSnap, _controlledDefender, move, ball, contact);
        }
    }

    private void SubmitPlayCommand(TeamSide team, ControllerId controller, MatchSnapshot playSnap,
        PlayerId player, MoveIntent move, BallIntent ball, ContactIntent contact)
    {
        int slot = controller.Value == 1 ? 0 : 1;
        long nextSeq = checked(_playCommandSeq[slot] + 1);
        var envelope = new CommandEnvelope(
            ContractVersion.Current,
            playSnap.MatchId,
            controller,
            nextSeq,
            new SimulationTick(checked(playSnap.Tick.Value + 1)),
            player,
            move,
            ball,
            contact);
        CommandReceipt receipt = _bundle.Match.SubmitPlayer(team, envelope);
        if (receipt.IsScheduled)
        {
            _playCommandSeq[slot] = nextSeq;
            if (ball.Kind == BallActionKind.Pass)
            {
                _humanThrowTarget = ball.Receiver;
            }
        }
    }

    private BallIntent ReadQuarterbackAction(MoveIntent move)
    {
        if (_throwGesture is { } gesture && _livePlayTicks + 1 - gesture.StartTick > _feel.TouchMaxHoldTicks)
        {
            QueuePass(gesture.Target, PassStyle.Bullet);
        }

        BallIntent pass = _pendingPass;
        _pendingPass = default;
        if (pass.Kind != BallActionKind.None)
        {
            _handoffQueued &= pass.Kind != BallActionKind.Pass;
            return pass;
        }

        bool autoHandoff = _feel.AutoHandoffMesh && !move.Sprint &&
            !BallExchange.IsOption(_activePlayOptions!.Offense);
        return _handoffTarget is { } handoffTarget && _livePlayTicks < PlayDrill.ExchangeEndTick(_activePlayOptions!.Offense) &&
            (_handoffQueued || autoHandoff) ? BallIntent.Handoff(handoffTarget) : default;
    }

    private void QueueThrow(ThrowButton? button, PlayerId? explicitTarget = null)
    {
        if (_throwGesture.HasValue || _pendingPass.Kind != BallActionKind.None || !CanHumanThrowNow)
        {
            return;
        }

        if ((explicitTarget ?? SelectedTarget()) is not { } target)
        {
            return;
        }

        if (_passStyle == PassStyleMode.Auto && button is { } src)
        {
            _throwGesture = new ThrowGesture(src, target, _livePlayTicks);
            return;
        }

        PassStyle style = _passStyle switch
        {
            PassStyleMode.Bullet => PassStyle.Bullet,
            PassStyleMode.Touch => PassStyle.Touch,
            _ => PassStyle.Lob
        };
        QueuePass(target, style);
    }

    private bool ReleaseThrow(ThrowButton button)
    {
        if (_throwGesture is not { } gesture || gesture.Button != button)
        {
            return false;
        }

        int holdTicks = Math.Max(0, _livePlayTicks - gesture.StartTick);
        _throwGesture = null;
        PassStyle style = holdTicks <= _feel.LobMaxHoldTicks ? PassStyle.Lob
            : holdTicks <= _feel.TouchMaxHoldTicks ? PassStyle.Touch
            : PassStyle.Bullet;
        if (CanHumanThrowNow)
        {
            QueuePass(gesture.Target, style);
        }

        return true;
    }

    private void QueueThrowaway()
    {
        if (_activePlayOptions is null || _currentPlaySnapshot is null || !CanHumanThrowNow ||
            _pendingPass.Kind != BallActionKind.None)
        {
            return;
        }

        if (ForwardPassEligibility.BuildThrowawayIntent(_activePlayOptions, _currentPlaySnapshot) is { } intent)
        {
            _throwGesture = null;
            _pendingPass = intent;
        }
    }

    private void QueuePass(PlayerId target, PassStyle style)
    {
        _throwGesture = null;
        FieldDirection lead = _playView is not null
            ? PracticeInput.ReadPassLead(_playView.CameraBasis, _feel)
            : default;
        _pendingPass = new BallIntent(BallActionKind.Pass, target, style, lead);
    }

    private void ClearLiveInput()
    {
        _pendingPass = default;
        _throwGesture = null;
        _handoffQueued = false;
        _defenseInput.Clear();
        _runnerProtectBufferTicks = 0;
        _protectBallHeld = false;
        _carrierMoves.Clear();
        _inputStabilizer.Reset();
    }

    private void CycleTarget(int delta)
    {
        if (_receiverTargets.Count == 0)
        {
            return;
        }

        PlayerId? current = SelectedTarget();
        int idx = current is { } c ? _receiverTargets.IndexOf(c) : 0;
        if (idx < 0)
        {
            idx = 0;
        }

        _targetOverride = _receiverTargets[(idx + delta + _receiverTargets.Count) % _receiverTargets.Count];
        _playView?.OnUiSound(PlayUiSound.Target);
    }

    private PlayerId? SelectedTarget() => _targetOverride ?? _defaultTarget ??
        (_receiverTargets.Count > 0 ? _receiverTargets[0] : null);

    private bool CanHumanThrowNow => _currentPlaySnapshot is { } snap && CanHumanThrow(snap);

    private bool CanHumanThrow(MatchSnapshot playSnap) =>
        _activePlayOptions is not null &&
        ForwardPassEligibility.CanThrowForwardPass(_activePlayOptions, playSnap);

    private bool IsLiveKickTakeaway(KickLiveSnapshot live, KickOutcomeSnapshot outcome,
        out PlayerId? recovererId, out bool kickingTeamRecovered)
    {
        recovererId = LivePlayerIdForEntity(live, live.Ball.Carrier);
        if (outcome.ResultKind == KickResultKind.OnsideRecoveredKicking)
        {
            kickingTeamRecovered = true;
            return true;
        }

        if (outcome.ResultKind == KickResultKind.Blocked)
        {
            kickingTeamRecovered = false;
            return true;
        }

        if (recovererId is { } carrier && _liveKickKickingPlayers.Contains(carrier))
        {
            kickingTeamRecovered = true;
            return true;
        }

        kickingTeamRecovered = false;
        return false;
    }

    private int PresentCommitReactions(ExhibitionCommit commit)
    {
        int scoreReacting = PresentScoreReactions(commit);
        if (scoreReacting > 0)
        {
            return scoreReacting;
        }

        return PresentTurnoverReactions(commit);
    }

    /// <summary>
    /// Dead-ball reactions to a touchdown or safety, from the committed ruling: the scorer (the ball's owner at the
    /// whistle) leaps, the scorer's teammates celebrate and the other side hangs its heads. Presentation only.
    /// Returns the number of players reacting.
    /// </summary>
    private int PresentScoreReactions(ExhibitionCommit commit)
    {
        if (commit.Play is not { } play ||
            play.Ruling.ScoringKind is not (ScoringKind.Touchdown or ScoringKind.Safety) ||
            _activePlayOptions is null)
        {
            return 0;
        }

        TeamSide scoring = play.Ruling.ScoringTeam ?? play.Offense;
        PlayerId? scorer = play.Ruling.ScoringKind == ScoringKind.Touchdown
            ? play.SimulationEvents.LastOrDefault(static ev => ev.Kind == SimulationEventKind.Touchdown)?.PlayerId
                ?? _currentPlaySnapshot?.Passing?.Ball.Owner
            : null;
        return QueueScoreReactions(scorer, scoring == play.Offense);
    }

    /// <summary>
    /// Dead-ball reactions to an interception or fumble recovery takeaway from the committed ruling: the recoverer
    /// strikes the turnover pose, teammates celebrate and the losing side hangs its heads. Presentation only.
    /// Returns the number of players reacting.
    /// </summary>
    private int PresentTurnoverReactions(ExhibitionCommit commit)
    {
        if (commit.Play is not { } play ||
            play.Ruling.ScoringKind != ScoringKind.None ||
            !play.Ruling.PossessionChanged ||
            play.Ruling.OutcomeKind is not (PlayOutcomeKind.Interception or PlayOutcomeKind.Fumble) ||
            _activePlayOptions is null)
        {
            return 0;
        }

        PlayerId? recoverer =
            play.SimulationEvents.LastOrDefault(static ev => ev.Kind == SimulationEventKind.BallRecovered)?.PlayerId
            ?? play.SimulationEvents.LastOrDefault(static ev => ev.Kind == SimulationEventKind.Interception)?.PlayerId
            ?? _currentPlaySnapshot?.Passing?.Ball.Owner;
        bool offenseRecovered = play.Ruling.NextPossessionTeam == play.Offense;
        return QueueTurnoverReactions(recoverer, offenseRecovered);
    }

    /// <summary>Graphics review: the current play's actors react as if <paramref name="scorer"/> had just scored.</summary>
    internal int PresentScoreReactionsForCheck(PlayerId? scorer, bool offenseScored) =>
        QueueScoreReactions(scorer, offenseScored);

    /// <summary>Headless check: the current play's actors react as if <paramref name="recoverer"/> had forced a takeaway.</summary>
    internal int PresentTurnoverReactionsForCheck(PlayerId? recoverer, bool offenseRecovered) =>
        QueueTurnoverReactions(recoverer, offenseRecovered);

    /// <summary>Headless check: triggers commit-level score or turnover reactions when after-play choreography is inactive.</summary>
    internal int PresentCommitReactionsForCheck(ExhibitionCommit commit) =>
        _afterPlay is null ? PresentCommitReactions(commit) : 0;

    /// <summary>Graphics review: the kicking unit's static pre-snap preview for <paramref name="kind"/>.</summary>
    internal ExhibitionKickPresentation PreviewKickForCheck(KickKind kind)
    {
        ExhibitionSnapshot snap = _bundle.Match.Snapshot;
        ExhibitionKickPresentation view = KickView(snap);
        view.Preview(snap, kind);
        return view;
    }

    private int QueueScoreReactions(PlayerId? scorer, bool offenseScored)
    {
        if (_activePlayOptions is null)
        {
            return 0;
        }

        int offenseSlots = _activePlayOptions.Offense.Slots.Count;
        int reacting = 0;
        foreach ((PlayerId id, ContactActor actor) in _activePlayActors)
        {
            bool scoringTeam = (id.Value <= offenseSlots) == offenseScored;
            if (actor.QueueScoreReaction(id == scorer, scoringTeam) is not null)
            {
                reacting++;
            }
        }

        return reacting;
    }

    private int QueueTurnoverReactions(PlayerId? recoverer, bool offenseRecovered)
    {
        if (_activePlayOptions is null)
        {
            return 0;
        }

        int offenseSlots = _activePlayOptions.Offense.Slots.Count;
        int reacting = 0;
        foreach ((PlayerId id, ContactActor actor) in _activePlayActors)
        {
            bool recoveringTeam = (id.Value <= offenseSlots) == offenseRecovered;
            if (actor.QueueTurnoverReaction(id == recoverer, recoveringTeam) is not null)
            {
                reacting++;
            }
        }

        return reacting;
    }

    private PlayerId? OffensiveCarrier(MatchSnapshot playSnap) =>
        _activePlayOptions is not null &&
        playSnap.Passing?.Ball is { Phase: BallPhase.Possessed or BallPhase.Preparing, Owner: { } owner } &&
        owner.Value <= _activePlayOptions.Offense.Slots.Count
            ? owner
            : null;

    private PlayerId? DefensiveCarrier(MatchSnapshot playSnap) =>
        _activePlayOptions is not null &&
        playSnap.Passing?.Ball is { Phase: BallPhase.Possessed or BallPhase.Preparing, Owner: { } owner } &&
        owner.Value > _activePlayOptions.Offense.Slots.Count
            ? owner
            : null;

    private static PlayerSnapshot PlayerPose(MatchSnapshot playSnap, PlayerId id)
    {
        for (int i = 0; i < playSnap.Players.Count; i++)
        {
            if (playSnap.Players[i].PlayerId == id)
            {
                return playSnap.Players[i];
            }
        }

        return playSnap.Players[0];
    }

    private void SwitchDefender()
    {
        ExhibitionSnapshot snapshot = _bundle.Match.Snapshot;
        // Scrimmage snapshots use play-local team identities: the offensive slots come first and the
        // defensive players follow them. Game-level commands use Home/Away sides, so read the
        // defense's play-local TeamId from the authoritative roster boundary instead of assuming
        // Home=1/Away=2 (or a fixed 2) here.
        PlayerId? selection = IsDefenderStepAvailable(snapshot) && _activePlayOptions is { } options
            ? DefenderRepositionControl.NextDefender(options, _controlledDefender)
            : _currentPlaySnapshot is { } play
                ? DefensiveControl.Select(play, DefensiveTeamIdFor(play), _controlledDefender)
                : null;
        if (selection is { } next && next != _controlledDefender)
        {
            _defenseInput.Clear();
            _controlledDefender = next;
            _repositionPending = null;
            _repositionPendingFormation = string.Empty;
            _repositionPendingPlayerId = -1;
            _repositionRejection = string.Empty;
            _playView?.SetManualControl(next, controllingDefense: true);
            _playView?.OnUiSound(PlayUiSound.Switch);
            RefreshPreSnapReposition(snapshot);
        }
    }

    /// <summary>
    /// Queues one pre-snap defensive nudge. The pending destination is presentation state only; the authority
    /// validates and commits it on the next tick when <see cref="TryConfirmDefenderStep"/> submits the typed command.
    /// </summary>
    private bool TryStepDefender(DefenderStepDirection direction)
    {
        ExhibitionSnapshot snap = _bundle.Match.Snapshot;
        if (!IsDefenderStepAvailable(snap))
        {
            _repositionPending = null;
            _repositionPendingFormation = string.Empty;
            _repositionRejection = "A defender can only be stepped before the snap.";
            RefreshPreSnapReposition(snap);
            return false;
        }

        if (RepositionUsed(snap))
        {
            _repositionPending = null;
            _repositionPendingFormation = string.Empty;
            _repositionRejection = "Only one defensive adjustment is allowed per snap.";
            RefreshPreSnapReposition(snap);
            _hud.ShowBanner("STEP USED", _repositionRejection, new Color("#ffd36e"), 1.8);
            return false;
        }

        if (!DefenderRepositionControl.TryCommittedAlignment(snap, _controlledDefender, out FieldDirection committed))
        {
            _repositionPending = null;
            _repositionPendingFormation = string.Empty;
            _repositionRejection = "The selected player is not on the defense.";
            RefreshPreSnapReposition(snap);
            return false;
        }

        FieldDirection baseline = _repositionPending is { } pending &&
            _repositionPendingPlayerId == _controlledDefender.Value
                ? pending
                : committed;
        _repositionPending = DefenderRepositionControl.Step(baseline, direction);
        _repositionPendingPlayerId = _controlledDefender.Value;
        _repositionPendingFormation =
            DefenderRepositionControl.OffenseAlignmentFingerprint(snap.ActivePlaySnapshot);
        _repositionRejection = string.Empty;
        if (_hud.BannerTitleText == RepositionRefusedTitle)
        {
            _hud.HideBanner();
        }
        RefreshPreSnapReposition(snap);
        _playView?.OnUiSound(PlayUiSound.Target);
        return true;
    }

    /// <summary>
    /// Submits the pending step as a validated <see cref="ExhibitionCommandKind.RepositionDefender"/> command. A
    /// refusal leaves the committed alignment and state hash untouched and drops the pending target so the control
    /// returns to neutral; the next Enter/A snaps as before.
    /// </summary>
    private bool TryConfirmDefenderStep()
    {
        ExhibitionSnapshot snap = _bundle.Match.Snapshot;
        if (_repositionPending is not { } target || _repositionPendingPlayerId != _controlledDefender.Value)
        {
            _repositionPending = null;
            _repositionPendingFormation = string.Empty;
            _repositionRejection = "Choose a defender step first.";
            RefreshPreSnapReposition(snap);
            return false;
        }

        var player = new PlayerId(_repositionPendingPlayerId);
        TeamSide defense = OtherTeam(snap.Possession);
        if (!IsDefenderStepAvailable(snap) ||
            RepositionUsed(snap))
        {
            _repositionRejection = DefenderRepositionControl.Rejection(
                    snap, RepositionUsed(snap), player, target)
                ?? "The authority refused the adjustment.";
            _repositionPending = null;
            _repositionPendingFormation = string.Empty;
            RefreshPreSnapReposition(snap);
            _hud.ShowBanner(RepositionRefusedTitle, _repositionRejection, new Color("#ff6b6b"), 2.4);
            return false;
        }

        bool submitted = TrySubmitGameCommand(defense, ExhibitionCommandKind.RepositionDefender,
            defenderPlayerId: player.Value, defenderAlignmentMeters: target);
        if (submitted)
        {
            _repositionPending = null;
            _repositionPendingFormation = string.Empty;
            _repositionRejection = string.Empty;
        }
        else
        {
            _repositionRejection = DefenderRepositionControl.Rejection(snap, usedThisSnap: false, player, target)
                ?? "The authority refused the adjustment.";
            _repositionPending = null;
            _repositionPendingFormation = string.Empty;
            _hud.ShowBanner(RepositionRefusedTitle, _repositionRejection, new Color("#ff6b6b"), 2.4);
            _playView?.OnUiSound(PlayUiSound.Switch);
        }

        RefreshPreSnapReposition(snap);
        return submitted;
    }

    private bool RepositionUsed(ExhibitionSnapshot snap) => _repositionUsed == (snap.MatchId, snap.PlayNumber);

    private bool IsDefenderStepAvailable(ExhibitionSnapshot snap) =>
        snap.Phase == ExhibitionPhase.PreSnap && !snap.DownDistance.IsKickoff && !snap.DownDistance.IsTryAttempt &&
        ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human && snap.ActivePlaySnapshot is not null;

    /// <summary>Rebuilds the discoverable pre-snap hint from committed state and the pending presentation target.</summary>
    private void RefreshPreSnapReposition(ExhibitionSnapshot snap)
    {
        string signature = string.Create(CultureInfo.InvariantCulture,
            $"{snap.MatchId.Value}|{snap.PlayNumber}|{snap.Phase}|{snap.SelectedOffensePlayId}|" +
            $"{snap.SelectedDefensePlayId}|{snap.DefensiveStrength?.Call}|{snap.ProtectionSlide}|" +
            $"{snap.HotRoute?.Slot}|{snap.HotRoute?.Route}|{snap.HotRoute?.DepthMeters}");
        if (!string.Equals(signature, _repositionSignature, StringComparison.Ordinal))
        {
            _repositionSignature = signature;
            _repositionPending = null;
            _repositionPendingFormation = string.Empty;
            _repositionPendingPlayerId = -1;
            _repositionRejection = string.Empty;
        }

        if (_repositionPending is not null && _repositionPendingPlayerId != _controlledDefender.Value)
        {
            _repositionPending = null;
            _repositionPendingFormation = string.Empty;
            _repositionPendingPlayerId = -1;
        }

        if (_repositionPending is not null &&
            !string.Equals(_repositionPendingFormation,
                DefenderRepositionControl.OffenseAlignmentFingerprint(snap.ActivePlaySnapshot),
                StringComparison.Ordinal))
        {
            _repositionPending = null;
            _repositionPendingFormation = string.Empty;
            _repositionPendingPlayerId = -1;
            _repositionRejection = "The play changed; choose the step again.";
        }

        bool visible = IsDefenderStepAvailable(snap);
        string hint = visible ? DescribePreSnapReposition(snap) : string.Empty;
        _playCaller.SetDefenderRepositionHint(hint, visible);
    }

    private string DescribePreSnapReposition(ExhibitionSnapshot snap)
    {
        bool used = RepositionUsed(snap);
        if (!DefenderRepositionControl.TryCommittedAlignment(snap, _controlledDefender, out FieldDirection committed))
        {
            return "STEP DEFENDER · select a listed defender · Arrows/R-Stick nudge · Enter/A commit";
        }

        string at = FormattableString.Invariant(
            $"P{_controlledDefender.Value} · {committed.X:0.0} m deep, {committed.Y:+0.0;-0.0;0.0} m lateral");
        if (used)
        {
            return $"STEP USED THIS SNAP · {at} · one adjustment per snap";
        }

        if (!string.IsNullOrWhiteSpace(_repositionRejection))
        {
            return "STEP REFUSED · " + _repositionRejection;
        }

        if (_repositionPending is { } pending)
        {
            return FormattableString.Invariant(
                $"STEP PENDING · {at} → {pending.X:0.0} m deep, {pending.Y:+0.0;-0.0;0.0} m lateral") +
                " · Enter/A commit · Arrows/R-Stick nudge";
        }

        return $"STEP DEFENDER · {at} · Arrows/R-Stick nudge · Enter/A commit";
    }

    private TeamId DefensiveTeamIdFor(MatchSnapshot play)
    {
        int offenseSlots = _activePlayOptions?.Offense.Slots.Count ?? play.Players.Count / 2;
        foreach (PlayerSnapshot player in play.Players)
        {
            if (player.PlayerId.Value > offenseSlots)
            {
                return player.TeamId;
            }
        }

        return default;
    }

    private void ApplyPlayActorCues(ExhibitionSnapshot snap, MatchSnapshot playSnap)
    {
        if (_activePlayActors.Count == 0)
        {
            return;
        }

        bool controllingDefense = ControlOf(snap.Possession) == ControlMode.Ai &&
            ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human;
        if (controllingDefense && snap.Phase == ExhibitionPhase.LivePlay &&
            DefensiveCarrier(playSnap) is { } defensiveCarrier)
        {
            _controlledDefender = defensiveCarrier;
        }

        PlayerId controlled = controllingDefense
            ? _controlledDefender
            : OffensiveCarrier(playSnap) ?? PlayDrill.QuarterbackId;
        PlayerId? ballCarrier = playSnap.Passing?.Ball is
        { Phase: BallPhase.Possessed or BallPhase.Preparing, Owner: { } owner }
            ? owner
            : null;

        foreach ((PlayerId id, ContactActor actor) in _activePlayActors)
        {
            float? stamina = null;
            float? wear = null;
            PlayerConditionBand? band = null;
            if (_activeRosterIdentities.TryGetValue(id, out ActorRosterIdentity? identity))
            {
                TeamSide actorTeam = id.Value <= (_activePlayOptions?.Offense.Slots.Count ?? 11)
                    ? snap.Possession
                    : OtherTeam(snap.Possession);
                PlayerConditionSnapshot cond = _bundle.Match.GetPlayerCondition(actorTeam, identity.RosterPlayer.PlayerId);
                stamina = cond.Stamina;
                wear = cond.Wear;
                band = cond.Band;
            }

            actor.SetCueState(
                isControlled: id == controlled,
                showControlledGroundRing: false,
                isBallCarrier: ballCarrier == id,
                stamina: stamina,
                wear: wear,
                conditionBand: band);
        }
    }

    private ControlMode ControlOf(TeamSide side) => side == TeamSide.Home ? _config.HomeControl : _config.AwayControl;
    private TeamDefinition TeamFor(TeamSide side) => side == TeamSide.Home ? _bundle.HomeTeam : _bundle.AwayTeam;
    private static TeamSide OtherTeam(TeamSide side) => side == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
    private TeamSide HumanOrHome() => _config.HomeControl == ControlMode.Human ? TeamSide.Home
        : _config.AwayControl == ControlMode.Human ? TeamSide.Away
        : TeamSide.Home;
}

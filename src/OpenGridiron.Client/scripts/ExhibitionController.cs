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
    private static readonly PlayerId RunningBack = new(2);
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
    private readonly ExhibitionHud _hud;
    private readonly ExhibitionPlayCallerUi _playCaller;
    private readonly ExhibitionKickMeter _kickMeter;
    private readonly bool _presentationEnabled = DisplayServer.GetName() != "headless";
    private ExhibitionHuddleTransition? _huddle;
    private MatchSnapshot? _huddlePose;
    private TeamSide? _huddlePoseOffense;
    private ExhibitionKickPresentation? _kickPresentation;
    private ExhibitionCommit? _presentedKick;
    private bool _kickBannerShown;
    private bool _pendingGather;
    private bool _gatherWithKickActors;
    private float _finishSeconds;
    private bool _skipFinishBannerHold;

    private Node3D? _playWorldRoot;
    private PlayView? _playView;
    private PlayOptions? _activePlayOptions;
    private IReadOnlyDictionary<PlayerId, PlayVisual> _visuals = new Dictionary<PlayerId, PlayVisual>();
    private readonly FieldScrimmageMarkers _scrimmageMarkers;
    private readonly FatigueTracker _homeDisplayFatigue = new();
    private readonly FatigueTracker _awayDisplayFatigue = new();
    private Dictionary<PlayerId, ActorRosterIdentity> _activeRosterIdentities = [];
    private Dictionary<PlayerId, ContactActor> _activePlayActors = [];
    private TeamSide? _viewOffenseSide;
    private int _boundPlayIdentity = -1;
    private MatchSnapshot? _previousPlaySnapshot;
    private MatchSnapshot? _currentPlaySnapshot;

    private double _tickAccumulator;
    private double _phaseHoldSeconds;
    private bool _paused;
    private ExhibitionPhase _lastPresentedPhase = (ExhibitionPhase)(-1);
    private int _lastPresentedPlayNumber = -1;
    private bool _tryChoicePromptedForPlay;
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
    private bool _handoffPlay;
    private int _handoffBufferTicks;
    private bool _qbScrambleLatched;
    private bool _protectBallHeld;
    private int _runnerProtectBufferTicks;
    private PlayerId _controlledDefender = new(12);
    private int _defenseInputTicks;
    private readonly CameraRelativeInputStabilizer _inputStabilizer = new();

    public ExhibitionController(ExhibitionConfig config, GameplayFeelConfig? feel = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        Name = "ExhibitionController";
        _config = config;
        _feel = feel ?? GameplayFeelConfig.Default;

        _bundle = ExhibitionFactory.Create(config);

        // Stadium field with team-tinted endzones & accurate 3D yellow goalposts at both end lines.
        AddChild(PracticeField.Create(
            FieldDimensions.Reference,
            SimulationConfiguration.DefaultPracticeRunoffMeters,
            practicePresentation: true,
            homeEndZoneColor: new Color(_bundle.HomeTeam.PrimaryColorHex).Darkened(0.32f),
            awayEndZoneColor: new Color(_bundle.AwayTeam.PrimaryColorHex).Darkened(0.32f),
            ruleset: config.Ruleset));

        // Overview camera used when no active scrimmage PlayView is on field (coin toss, kickoff, halftime, final).
        _overviewCamera = new Camera3D
        {
            Name = "StadiumOverviewCamera",
            Current = true,
            Far = 2000f
        };
        AddChild(_overviewCamera);
        _overviewCamera.LookAtFromPosition(new Vector3(0f, 34f, 44f), Vector3.Zero, Vector3.Up);

        AddChild(new WorldEnvironment
        {
            Name = "ExhibitionEnvironment",
            Environment = new Godot.Environment
            {
                AmbientLightSource = Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color("#cedff0"),
                AmbientLightEnergy = 0.6f
            }
        });
        AddChild(new DirectionalLight3D
        {
            Name = "ExhibitionSun",
            RotationDegrees = new Vector3(-52, -32, 0),
            LightEnergy = 1.15f
        });

        _hud = new ExhibitionHud();
        _playCaller = new ExhibitionPlayCallerUi();
        _kickMeter = new ExhibitionKickMeter();
        _scrimmageMarkers = new FieldScrimmageMarkers(this, FieldDimensions.Reference);
        AddChild(_hud);
        AddChild(_playCaller);
        AddChild(_kickMeter);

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
    internal bool IsShotgunPlayForCheck => _activePlayOptions?.Offense.Shotgun == true;
    internal int ReceiverTargetCountForCheck => _receiverTargets.Count;
    internal bool CanHumanThrowForCheck => CanHumanThrowNow;
    internal int VisibleReceiverBadgeCountForCheck => _playView?.VisibleReceiverBadgeCount ?? 0;
    internal ForwardPassState ForwardPassStateForCheck => _activePlayOptions is not null && _currentPlaySnapshot is not null
        ? ForwardPassEligibility.Evaluate(_activePlayOptions, _currentPlaySnapshot)
        : default;
    internal Camera3D OverviewCameraForCheck => _overviewCamera;
    internal ExhibitionKickPresentation? KickPresentationForCheck => _kickPresentation;
    internal FieldScrimmageMarkers ScrimmageMarkersForCheck => _scrimmageMarkers;
    internal IReadOnlyDictionary<PlayerId, ContactActor> ActivePlayActorsForCheck => _activePlayActors;
    internal IReadOnlyDictionary<PlayerId, ActorRosterIdentity> ActiveRosterIdentitiesForCheck => _activeRosterIdentities;
    internal bool IsPresentingKickForCheck => IsPresentingKick;
    private bool IsPresentingKick => _presentedKick is not null || _kickPresentation is { PlayingKickoff: true };

    /// <summary>Feeds one input event through the production live-play handler for the headless exhibition check.</summary>
    internal void HandleLivePlayInputForCheck(InputEvent @event) =>
        HandleLivePlayInput(@event, _bundle.Match.Snapshot);

    /// <summary>Feeds one input event through the controller's unhandled input handler for headless pause checks.</summary>
    internal void HandleUnhandledInputForCheck(InputEvent @event) => _UnhandledInput(@event);

    internal bool IsPausedForCheck => _paused;

    internal void SetPausedForCheck(bool paused) => SetPaused(paused);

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
        _playView?.ApplyFeelConfig(feel);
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

        if (_phaseHoldSeconds > 0 && snap.Phase is ExhibitionPhase.BetweenPlays or ExhibitionPhase.QuarterBreak)
        {
            _phaseHoldSeconds = Math.Max(0, _phaseHoldSeconds - delta);
            PresentActivePlay(delta);
            return;
        }

        // Pause automatic ticking while waiting on human modal/menu choices (play clock still ticks in PlaySelection/PreSnap!).
        bool holdForModal = snap.Phase is ExhibitionPhase.Halftime or ExhibitionPhase.Final ||
            (snap.Phase is ExhibitionPhase.CoinToss or ExhibitionPhase.OvertimeCoinToss &&
             ControlOf(TeamSide.Away) == ControlMode.Human);

        if (!holdForModal)
        {
            _tickAccumulator = Math.Min(_tickAccumulator + delta * ExhibitionMatch.TickRateHz, MaxTicksPerFrame);
            for (int i = 0; i < MaxTicksPerFrame && _tickAccumulator >= 1.0; i++)
            {
                AdvanceOneAuthoritativeTick(_presentationEnabled);
                _tickAccumulator -= 1.0;
                ExhibitionPhase phaseNow = _bundle.Match.Snapshot.Phase;
                if (phaseNow is ExhibitionPhase.Halftime or ExhibitionPhase.Final || _phaseHoldSeconds > 0 ||
                    _finishSeconds > 0 || IsPresentingKick)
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
            _finishSeconds = 0;
            _skipFinishBannerHold = true;
        }
        else
        {
            return;
        }

        GetViewport().SetInputAsHandled();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (!@event.IsPressed() && !PlayControls.IsThrowReleaseEvent(@event, out _))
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
        if (snap.Phase is ExhibitionPhase.BetweenPlays or ExhibitionPhase.QuarterBreak)
        {
            if (@event.IsPressed() && !@event.IsEcho() &&
                (@event is InputEventKey { PhysicalKeycode: Key.Enter or Key.Space } ||
                 @event is InputEventJoypadButton { ButtonIndex: JoyButton.A }))
            {
                _phaseHoldSeconds = 0;
                TrySubmitGameCommand(HumanOrHome(), ExhibitionCommandKind.AdvancePhase);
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
        return AdvanceOneAuthoritativeTick(presentTransitions: false);
    }

    private ExhibitionCommit AdvanceOneAuthoritativeTick(bool presentTransitions)
    {
        ExhibitionSnapshot before = _bundle.Match.Snapshot;
        if (before.Phase == ExhibitionPhase.LivePlay)
        {
            SubmitLiveHumanInputs(before);
        }

        ExhibitionCommit commit = _bundle.Match.AdvanceOneTick();
        HandleCommit(commit, presentTransitions);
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
        TryOption? tryOption = null)
    {
        ExhibitionSnapshot snap = _bundle.Match.Snapshot;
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
            Try: tryOption);

        if (_bundle.Match.Submit(team, command))
        {
            _gameCommandSeq[(int)team] = nextSeq;
            if (kind is ExhibitionCommandKind.Snap or ExhibitionCommandKind.Audible)
            {
                FinishHuddleBreak();
            }

            return true;
        }

        return false;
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

        _hud.AdvancePhaseRequested += () =>
        {
            _phaseHoldSeconds = 0;
            TrySubmitGameCommand(HumanOrHome(), ExhibitionCommandKind.AdvancePhase);
        };

        _hud.ResumeRequested += () => SetPaused(false);
        _hud.SettingsRequested += () => OpenSettingsRequested?.Invoke();
        _hud.MainMenuRequested += () => ReturnToMainMenuRequested?.Invoke();
        _hud.RematchRequested += PerformRematch;
        _hud.ExportReportRequested += ExportBoxScoreJson;

        _playCaller.OffensePlaySelected += playId =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            _pendingHumanKick = null;
            TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.SelectOffensePlay, playId: playId);
        };

        _playCaller.DefensePlaySelected += playId =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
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
                _kickMeter.Open(kind, kind == KickKind.OnsideKick ? "ONSIDE KICK" : "KICKOFF",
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

        _playCaller.TimeoutRequested += () =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            TeamSide caller = ControlOf(snap.Possession) == ControlMode.Human
                ? snap.Possession
                : OtherTeam(snap.Possession);
            TrySubmitGameCommand(caller, ExhibitionCommandKind.CallTimeout);
        };

        _playCaller.SnapRequested += () =>
        {
            ExhibitionSnapshot snap = _bundle.Match.Snapshot;
            if (snap.Phase == ExhibitionPhase.PreSnap && ControlOf(snap.Possession) == ControlMode.Human)
            {
                if (TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.Snap))
                {
                    _playView?.OnSnapAudio();
                }
            }
        };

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
                _homeDisplayFatigue.Reset();
                _awayDisplayFatigue.Reset();
                _activeRosterIdentities.Clear();
                _activePlayActors.Clear();
                _pendingHumanKick = null;
                _tryChoicePromptedForPlay = false;
                _lastUiStateKey = null;
                _hud.HidePostgame();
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

    private void HandleCommit(ExhibitionCommit commit, bool presentTransitions)
    {
        ExhibitionSnapshot after = commit.After;
        UpdateDisplayFatigue(commit);
        if (presentTransitions && _bundle.Match.CurrentKickoff is { ElapsedTicks: 0 } kickoff)
        {
            PrepareKickPresentation();
            ExhibitionKickPresentation kickView = KickView(commit.Before);
            kickView.StartKickoff(commit.Before, kickoff);
            _scrimmageMarkers.Update(after);
            _hud.UpdateScoreboard(after, _bundle.HomeTeam, _bundle.AwayTeam);
            UpdateKickoffHudIdentity(kickView);
            return;
        }

        if (presentTransitions && commit.Play?.Kick is { } kick &&
            (kick.Kind != KickKind.Kickoff || commit.Before.Phase != ExhibitionPhase.PenaltyEnforcement))
        {
            StartKickPresentation(commit, kick);
            return;
        }

        foreach (ExhibitionEvent ev in commit.Events)
        {
            PresentEventBanner(ev);
        }

        if (after.Phase != ExhibitionPhase.PreSnap)
        {
            FinishHuddleBreak();
        }

        if (_skipFinishBannerHold || !presentTransitions)
        {
            _phaseHoldSeconds = 0;
            _skipFinishBannerHold = false;
        }

        // Bridge live play ticks to PlayView!
        if (after.ActivePlaySnapshot is { } activeSnap)
        {
            EnsurePlayViewBound(after, activeSnap);
            if (commit.Before.Phase == ExhibitionPhase.LivePlay && _previousPlaySnapshot is not null)
            {
                _livePlayTicks++;
                _previousPlaySnapshot = _currentPlaySnapshot ?? activeSnap;
                _currentPlaySnapshot = activeSnap;
                RefreshPlayMotions(snap: false);
                IReadOnlyList<SimulationEvent> simEvents = commit.Play is not null
                    ? commit.Play.SimulationEvents
                    : Array.Empty<SimulationEvent>();
                var step = new StepResult(activeSnap, simEvents, Array.Empty<CommandEnvelope>());
                _playView?.Commit(step, _previousPlaySnapshot, _motions);
                ApplyPlayActorCues(after, activeSnap);
            }
        }

        if (presentTransitions && commit.Before.Phase == ExhibitionPhase.LivePlay && after.Phase == ExhibitionPhase.DeadBall)
        {
            _finishSeconds = 1.1f;
            _pendingGather = true;
        }

        if (presentTransitions && _pendingGather && after.Phase == ExhibitionPhase.PlaySelection && !after.DownDistance.IsKickoff)
        {
            BeginHuddleGather(after);
            _pendingGather = false;
        }

        if (after.Phase is ExhibitionPhase.Halftime or ExhibitionPhase.Final or ExhibitionPhase.CoinToss or
            ExhibitionPhase.OvertimeCoinToss || after.DownDistance.IsKickoff)
        {
            _pendingGather = false;
            _huddle = null;
            _huddlePose = null;
        }

        SyncUiAndWorld(after, force: false);
    }

    private void PresentEventBanner(ExhibitionEvent ev)
    {
        TeamDefinition? team = ev.Team is { } side ? TeamFor(side) : null;
        Color accent = team is not null ? new Color(team.PrimaryColorHex) : new Color("#ffd36e");
        switch (ev.Kind)
        {
            case ExhibitionEventKind.Touchdown:
                _hud.ShowBanner("TOUCHDOWN!", $"{team?.City} {team?.Name}", accent, 2.6);
                _phaseHoldSeconds = 1.4;
                break;
            case ExhibitionEventKind.FieldGoalGood:
                _hud.ShowBanner("FIELD GOAL IS GOOD!", $"{team?.Abbreviation} +3", accent, 2.2);
                _phaseHoldSeconds = 1.1;
                break;
            case ExhibitionEventKind.FieldGoalMissed:
                _hud.ShowBanner("FIELD GOAL NO GOOD", ev.Ruling?.Summary ?? string.Empty, new Color("#ff6b6b"), 2.0);
                _phaseHoldSeconds = 1.0;
                break;
            case ExhibitionEventKind.ExtraPointGood:
                _hud.ShowBanner("EXTRA POINT GOOD!", $"{team?.Abbreviation} +1", accent, 1.8);
                _phaseHoldSeconds = 0.9;
                break;
            case ExhibitionEventKind.ExtraPointMissed:
                _hud.ShowBanner("EXTRA POINT MISSED", string.Empty, new Color("#ff6b6b"), 1.8);
                _phaseHoldSeconds = 0.9;
                break;
            case ExhibitionEventKind.TwoPointGood:
                _hud.ShowBanner("2-POINT CONVERSION GOOD!", $"{team?.Abbreviation} +2", accent, 2.2);
                _phaseHoldSeconds = 1.1;
                break;
            case ExhibitionEventKind.TwoPointFailed:
                _hud.ShowBanner("2-POINT CONVERSION FAILED", string.Empty, new Color("#ff6b6b"), 1.8);
                _phaseHoldSeconds = 0.9;
                break;
            case ExhibitionEventKind.Safety:
                _hud.ShowBanner("SAFETY!", $"{team?.Abbreviation} +2", accent, 2.4);
                _phaseHoldSeconds = 1.2;
                break;
            case ExhibitionEventKind.Turnover:
                _hud.ShowBanner("TURNOVER!", $"{team?.Abbreviation} ball", accent, 2.2);
                _phaseHoldSeconds = 1.1;
                break;
            case ExhibitionEventKind.TurnoverOnDowns:
                _hud.ShowBanner("TURNOVER ON DOWNS", $"{team?.Abbreviation} ball", accent, 2.0);
                _phaseHoldSeconds = 0.9;
                break;
            case ExhibitionEventKind.FirstDown:
                _hud.ShowBanner("FIRST DOWN!", $"{team?.Abbreviation} moves the chains", accent, 1.4);
                break;
            case ExhibitionEventKind.TwoMinuteWarning:
                _hud.ShowBanner("TWO-MINUTE WARNING", "Clock stopped", new Color("#ffd36e"), 2.0);
                break;
            case ExhibitionEventKind.TimeoutCalled:
                _hud.ShowBanner("TIMEOUT", $"{team?.City} {team?.Name}", accent, 1.6);
                break;
            case ExhibitionEventKind.QuarterEnded:
                _hud.ShowBanner("END OF QUARTER", string.Empty, new Color("#ffd36e"), 1.8);
                _phaseHoldSeconds = 1.0;
                break;
            case ExhibitionEventKind.CoinTossResolved:
                _hud.ShowBanner("COIN TOSS", $"{team?.Abbreviation} won toss · {ev.Detail}", accent, 2.0);
                break;
        }
    }

    private void SyncUiAndWorld(ExhibitionSnapshot snap, bool force)
    {
        _hud.UpdateScoreboard(snap, _bundle.HomeTeam, _bundle.AwayTeam);
        _scrimmageMarkers.Update(snap);
        if (snap.Phase is not (ExhibitionPhase.PreSnap or ExhibitionPhase.LivePlay or ExhibitionPhase.DeadBall) &&
            !IsPresentingKick)
        {
            _hud.UpdatePlayerIdentity(null, null, false, visible: false);
        }

        if (snap.PlayNumber != _lastPresentedPlayNumber)
        {
            _lastPresentedPlayNumber = snap.PlayNumber;
            _tryChoicePromptedForPlay = false;
        }

        if (snap.ActivePlaySnapshot is { } activeSnap)
        {
            EnsurePlayViewBound(snap, activeSnap);
        }
        else if (!IsPresentingKick && PreviewKickKind(snap) is null && _huddle is null &&
                 snap.Phase is ExhibitionPhase.Halftime or ExhibitionPhase.Final or ExhibitionPhase.CoinToss or
                     ExhibitionPhase.PenaltyEnforcement or ExhibitionPhase.QuarterBreak)
        {
            PositionOverviewCamera(snap);
        }

        string uiKey = string.Create(CultureInfo.InvariantCulture,
            $"{snap.Phase}|{snap.Possession}|{snap.SelectedOffensePlayId}|{snap.SelectedDefensePlayId}|" +
            $"{snap.DownDistance.IsKickoff}|{snap.DownDistance.IsTryAttempt}|{_tryChoicePromptedForPlay}|" +
            $"{_pendingHumanKick}|{_kickMeter.IsActive}|{snap.PendingPenalties.Length}");
        if (!force && uiKey == _lastUiStateKey && snap.Phase == _lastPresentedPhase)
        {
            return;
        }

        _lastUiStateKey = uiKey;
        _lastPresentedPhase = snap.Phase;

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
                if (_presentationEnabled && !snap.DownDistance.IsKickoff && _huddle is null && !_kickMeter.IsActive)
                {
                    _overviewCamera.Fov = ExhibitionHuddleTransition.BetweenPlayFovDegrees;
                    _overviewCamera.GlobalTransform = ExhibitionHuddleTransition.CameraAt(snap.DownDistance);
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
                        _playCaller.ShowKickoffSelection(snap, kicking, TeamFor(kicking), trailing);
                    }
                    else
                    {
                        _playCaller.HideAll();
                    }
                }
                else if (snap.DownDistance.IsTryAttempt && ControlOf(snap.Possession) == ControlMode.Human &&
                         !_tryChoicePromptedForPlay)
                {
                    _playCaller.ShowPlaySelection(snap, snap.Possession, isOffense: true, TeamFor(snap.Possession),
                        _bundle.Match.OffensePlaybook, _bundle.Match.DefensePlaybook, showTryChoice: true);
                }
                else if (_pendingHumanKick == KickKind.ExtraPoint && ControlOf(snap.Possession) == ControlMode.Human)
                {
                    _playCaller.HideAll();
                    if (!_kickMeter.IsActive)
                    {
                        OpenKickMeterFor(snap, KickKind.ExtraPoint);
                    }
                }
                else if (snap.SelectedOffensePlayId is null && ControlOf(snap.Possession) == ControlMode.Human)
                {
                    _playCaller.ShowPlaySelection(snap, snap.Possession, isOffense: true, TeamFor(snap.Possession),
                        _bundle.Match.OffensePlaybook, _bundle.Match.DefensePlaybook, showTryChoice: false);
                }
                else if (snap.SelectedDefensePlayId is null && ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human)
                {
                    TeamSide defense = OtherTeam(snap.Possession);
                    _playCaller.ShowPlaySelection(snap, defense, isOffense: false, TeamFor(defense),
                        _bundle.Match.OffensePlaybook, _bundle.Match.DefensePlaybook, showTryChoice: false);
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
                }
                else if (_pendingHumanKick is { } kickKind && ControlOf(snap.Possession) == ControlMode.Human)
                {
                    _playCaller.HideAll();
                    if (!_kickMeter.IsActive)
                    {
                        OpenKickMeterFor(snap, kickKind);
                    }
                }
                else
                {
                    bool humanOffense = ControlOf(snap.Possession) == ControlMode.Human;
                    bool humanDefense = ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human;
                    if (humanOffense || humanDefense)
                    {
                        TeamSide caller = humanOffense ? snap.Possession : OtherTeam(snap.Possession);
                        _playCaller.ShowPreSnapBar(snap, humanOffense, TeamFor(caller), _bundle.Match.OffensePlaybook);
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
    }

    private void OpenKickMeterFor(ExhibitionSnapshot snap, KickKind kind)
    {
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
        _kickMeter.Open(kind, title, new Color(TeamFor(kicking).PrimaryColorHex));
    }

    private ExhibitionKickPresentation KickView(ExhibitionSnapshot snap)
    {
        TeamSide team = snap.KickingTeam ?? snap.Possession;
        TeamSide receiving = OtherTeam(team);
        if (_kickPresentation is null || _kickPresentation.Team != team)
        {
            _kickPresentation?.Free();
            _kickPresentation = new ExhibitionKickPresentation(this, team,
                new Color(TeamFor(team).PrimaryColorHex), new Color(TeamFor(receiving).PrimaryColorHex));
        }

        _kickPresentation.SetRosterTeams(
            TeamFor(team),
            TeamFor(receiving),
            ControlOf(team) == ControlMode.Human,
            ControlOf(receiving) == ControlMode.Human);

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
        _huddle = null;
        _huddlePose = null;
        _gatherWithKickActors = false;
        _tickAccumulator = 0;
        _kickBannerShown = false;
        _playCaller.HideAll();
        _kickMeter.Close();
        _hud.HideBanner();
    }

    private void AdvanceKickPresentation(double delta)
    {
        ExhibitionKickPresentation view = _kickPresentation!;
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
            UpdateKickoffHudIdentity(view);
            if (frame.Outcome is { } kick)
            {
                if (commit.Events.FirstOrDefault(static ev => ev.Kind == ExhibitionEventKind.PenaltyFlagged)?.Penalty is { } flag)
                {
                    _hud.ShowPenaltyPrompt(flag, TeamFor(flag.OffendingTeam), TeamFor(OtherTeam(flag.OffendingTeam)),
                        humanDecides: false);
                }
                else
                {
                    ShowKickOutcome(kick, view.Team, frame.Ruling!.ScoringKind);
                }

                foreach (ExhibitionEvent ev in commit.Events)
                {
                    PresentEventBanner(ev);
                }

                _tickAccumulator = 0;
                break;
            }
        }
    }

    private void ShowCommittedKickOutcome()
    {
        if (_kickBannerShown || _presentedKick is not { Play.Kick: { } kick } commit)
        {
            return;
        }

        _kickBannerShown = true;
        TeamSide kicking = commit.Before.KickingTeam ?? commit.Before.Possession;
        ShowKickOutcome(kick, kicking, commit.Play.Ruling.ScoringKind);
        _hud.UpdateScoreboard(commit.After, _bundle.HomeTeam, _bundle.AwayTeam);
    }

    private void ShowKickOutcome(KickOutcomeSnapshot kick, TeamSide kicking, ScoringKind scoring)
    {
        string title = kick.Kind switch
        {
            KickKind.FieldGoal => kick.ResultKind == KickResultKind.Good ? "FIELD GOAL IS GOOD!" : "FIELD GOAL NO GOOD",
            KickKind.ExtraPoint => kick.ResultKind == KickResultKind.Good ? "EXTRA POINT GOOD!" : "EXTRA POINT MISSED",
            _ => kick.ResultKind switch
            {
                KickResultKind.Touchback20 or KickResultKind.Touchback35 => "TOUCHBACK",
                KickResultKind.Returned when scoring == ScoringKind.Touchdown => "RETURN TOUCHDOWN!",
                KickResultKind.Returned => $"RETURNED TO THE {DisplayYard(kick.FinalSpotXMeters)}",
                KickResultKind.FairCatch => "FAIR CATCH",
                KickResultKind.OutOfBounds => "KICK OUT OF BOUNDS",
                KickResultKind.ShortOfLandingZone => "SHORT OF LANDING ZONE",
                KickResultKind.OnsideRecoveredKicking => "KICKING TEAM RECOVERS!",
                KickResultKind.OnsideRecoveredReceiving => "RECEIVING TEAM RECOVERS",
                KickResultKind.Blocked => "KICK BLOCKED!",
                _ => "KICK DOWNED"
            }
        };
        string detail = kick.ResultKind == KickResultKind.Returned
            ? FormattableString.Invariant($"{kick.ReturnYards:0} YD RETURN") : string.Empty;
        _hud.ShowBanner(title, detail, new Color(TeamFor(kicking).PrimaryColorHex), 2.3);
    }

    private static string DisplayYard(float worldX) => Math.Round(50 - Math.Abs(worldX) / FootballUnits.MetersPerYard)
        .ToString(CultureInfo.InvariantCulture);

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
            PositionOverviewCamera(after);
        }
    }

    private void PositionOverviewCamera(ExhibitionSnapshot snap)
    {
        if (snap.Phase is ExhibitionPhase.Halftime or ExhibitionPhase.Final or ExhibitionPhase.CoinToss or
            ExhibitionPhase.OvertimeCoinToss)
        {
            _overviewCamera.Fov = 75f;
            _overviewCamera.LookAtFromPosition(new Vector3(0f, 34f, 44f), Vector3.Zero, Vector3.Up);
        }
        else
        {
            _overviewCamera.Fov = ExhibitionHuddleTransition.BetweenPlayFovDegrees;
            _overviewCamera.GlobalTransform = ExhibitionHuddleTransition.CameraAt(snap.DownDistance);
        }

        _overviewCamera.MakeCurrent();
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

        return snap.Phase == ExhibitionPhase.PreSnap && snap.DownDistance.IsTryAttempt && snap.ActivePlaySnapshot is null
            ? KickKind.ExtraPoint : null;
    }

    private void BeginHuddleGather(ExhibitionSnapshot snap)
    {
        MatchSnapshot? from = _huddlePose ?? _currentPlaySnapshot;
        TeamSide? fromOffense = _huddlePoseOffense ?? _viewOffenseSide;
        if (from is null || from.Players.Count != 22 || fromOffense is null)
        {
            return;
        }

        MatchSnapshot target = ExhibitionHuddleTransition.Gather(from, snap.DownDistance, fromOffense != snap.Possession);
        float distance = 0;
        for (int i = 0; i < from.Players.Count; i++)
        {
            distance = Math.Max(distance, FieldPosition.Distance(from.Players[i].PositionMeters, target.Players[i].PositionMeters));
        }

        Transform3D stableCamera = ExhibitionHuddleTransition.CameraAt(snap.DownDistance);
        _overviewCamera.Fov = ExhibitionHuddleTransition.BetweenPlayFovDegrees;
        _overviewCamera.GlobalTransform = stableCamera;
        _overviewCamera.MakeCurrent();
        _huddle = new ExhibitionHuddleTransition(from, target, Math.Clamp(distance / 6 + 0.35f, 1.1f, 3.0f),
            stableCamera, breaking: false);
        _huddlePose = _huddle.Sample();
        _huddlePoseOffense = fromOffense;
        if (!_gatherWithKickActors)
        {
            _playView?.Reset(_huddlePose);
        }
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
        _playView?.Reset(_currentPlaySnapshot);
        RefreshPlayMotions(snap: true);
        _playView?.Camera.MakeCurrent();
        PresentActivePlay(0);
    }

    private void EnsurePlayViewBound(ExhibitionSnapshot snap, MatchSnapshot activeSnap)
    {
        if (snap.SelectedOffensePlayId is null || snap.SelectedDefensePlayId is null ||
            !_bundle.Match.OffensePlaybook.TryGetValue(snap.SelectedOffensePlayId, out PlayDefinition? offensePlay) ||
            !_bundle.Match.DefensePlaybook.TryGetValue(snap.SelectedDefensePlayId, out PlayDefinition? defensePlay))
        {
            return;
        }

        if (_boundPlayIdentity == activeSnap.MatchId.Value && _viewOffenseSide == snap.Possession && _playView is not null)
        {
            return;
        }

        float losWorldX = ExhibitionHuddleTransition.LineX(snap.DownDistance);
        var options = new PlayOptions(
            offensePlay,
            defensePlay,
            defensePlay.Shell ?? PlayOptionsParser.ShellFor(defensePlay.Id),
            Seed: (ulong)Math.Max(1, activeSnap.MatchId.Value),
            ScriptedQuarterback: ControlOf(snap.Possession) == ControlMode.Ai,
            LineOfScrimmageXMeters: losWorldX,
            AttackSign: snap.DownDistance.AttackSign,
            FullField: true);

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
        _handoffPlay = offensePlay.Kind == PlayKind.Run && offensePlay.Assignments.Any(
            static a => a is { Slot: 1, Kind: AssignmentKind.Carry });
        _receiverTargets = Array.AsReadOnly(ForwardPassEligibility.EligibleReceivers(options).ToArray());
        _defaultTarget = _receiverTargets.FirstOrDefault(target => offensePlay.Assignments.Any(
            a => a.Slot == target.Value - 1 && a.Kind == AssignmentKind.PassRoute));
        if (_defaultTarget == default(PlayerId) && _receiverTargets.Count > 0)
        {
            _defaultTarget = _receiverTargets[0];
        }
        else if (_defaultTarget == default(PlayerId))
        {
            _defaultTarget = null;
        }

        _controlledDefender = new PlayerId(offensePlay.Slots.Count + 1);
        MatchSnapshot? fromHuddle = _huddlePose;
        TeamSide? fromOffense = _huddlePoseOffense;

        // Rebuild PlayView when possession flips so offense/defense uniform colors always match the teams!
        if (_playView is null || _viewOffenseSide != snap.Possession)
        {
            if (_playWorldRoot is not null)
            {
                RemoveChild(_playWorldRoot);
                _playWorldRoot.QueueFree();
            }

            _playWorldRoot = new Node3D { Name = "ExhibitionPlayWorld" };
            AddChild(_playWorldRoot);
            TeamDefinition offenseTeam = TeamFor(snap.Possession);
            TeamDefinition defenseTeam = TeamFor(OtherTeam(snap.Possession));
            var setup = new PlaySetup(options, PlayDebug.Off, string.Empty,
                [offensePlay.Id], [defensePlay.Id],
                new Dictionary<string, PlayDefinition>(StringComparer.Ordinal) { [offensePlay.Id] = offensePlay },
                new Dictionary<string, PlayDefinition>(StringComparer.Ordinal) { [defensePlay.Id] = defensePlay },
                options.Seed, 0) { FeelConfig = _feel };
            _playView = new PlayView(_playWorldRoot, activeSnap, _simConfig, setup, options,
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
            _playView.SetOptions(options);
            _playView.Reset(activeSnap);
        }

        bool controllingDefense = ControlOf(snap.Possession) == ControlMode.Ai &&
            ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human;
        _activeRosterIdentities = RosterIdentityResolver.ResolveScrimmage(
            TeamFor(snap.Possession),
            TeamFor(OtherTeam(snap.Possession)),
            offensePlay,
            defensePlay,
            DisplayFatigueFor(snap.Possession),
            DisplayFatigueFor(OtherTeam(snap.Possession)));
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

        _playView.SetManualControl(controllingDefense ? _controlledDefender : PlayDrill.QuarterbackId,
            controllingDefense, smoothCamera: false);
        ApplyPlayActorCues(snap, activeSnap);
        RefreshPlayMotions(snap: true);
        if (_presentationEnabled && snap.Phase == ExhibitionPhase.PreSnap && fromHuddle is { Players.Count: 22 } &&
            activeSnap.Players.Count == 22)
        {
            MatchSnapshot start = ExhibitionHuddleTransition.WithFormationRoster(fromHuddle, activeSnap,
                fromOffense != snap.Possession);
            _kickPresentation?.Hide();
            _playWorldRoot?.Show();
            _gatherWithKickActors = false;
            Transform3D breakStartCamera = ExhibitionHuddleTransition.CameraAt(snap.DownDistance);
            float breakDuration = ExhibitionHuddleTransition.BreakDurationSeconds(snap.PlayClock, ExhibitionMatch.TickRateHz);
            _huddle = new ExhibitionHuddleTransition(start, activeSnap, breakDuration, breakStartCamera, breaking: true);
            _huddlePose = start;
            _huddlePoseOffense = snap.Possession;
            _playView.Reset(start);
            _overviewCamera.Fov = ExhibitionHuddleTransition.BetweenPlayFovDegrees;
            _overviewCamera.GlobalTransform = breakStartCamera;
            _overviewCamera.MakeCurrent();
        }
        else if (_presentationEnabled && snap.Phase == ExhibitionPhase.PreSnap)
        {
            _playView.Camera.MakeCurrent();
        }

        PresentActivePlay(0.016);
    }

    private void RefreshPlayMotions(bool snap)
    {
        if (_currentPlaySnapshot is null || _previousPlaySnapshot is null)
        {
            return;
        }

        _motions.Clear();
        bool ended = _currentPlaySnapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended;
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
        if (_presentationEnabled)
        {
            if (IsPresentingKick)
            {
                return;
            }

            if (PreviewKickKind(snap) is { } kickKind)
            {
                KickView(snap).Preview(snap, kickKind);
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

            if (_huddle is not null)
            {
                PresentHuddle(snap, delta);
                return;
            }

            if (snap.Phase == ExhibitionPhase.PlaySelection && !snap.DownDistance.IsKickoff)
            {
                _overviewCamera.Fov = ExhibitionHuddleTransition.BetweenPlayFovDegrees;
                _overviewCamera.GlobalTransform = ExhibitionHuddleTransition.CameraAt(snap.DownDistance);
                _overviewCamera.MakeCurrent();
                return;
            }

            if (_playView is not null && !_playView.Camera.Current &&
                snap.Phase is ExhibitionPhase.PreSnap or ExhibitionPhase.LivePlay or ExhibitionPhase.DeadBall)
            {
                _playView.Camera.MakeCurrent();
            }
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

        _playView.SetManualControl(controlled, controllingDefense, smoothCamera: true);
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
        _playView.Present(_previousPlaySnapshot, _currentPlaySnapshot, alpha, _motions, _paused,
            CommandRejection.None, string.Empty, _protectBallHeld ? controlled : null);
        ApplyPlayActorCues(snap, _currentPlaySnapshot);
        bool preSnap = phase == PlayPhase.PreSnap;
        _playView.TrackCamera(delta,
            preSnap ? _feel.PreSnapDistanceMeters : _feel.FollowDistanceMeters,
            preSnap ? _feel.PreSnapPitchDegrees : _feel.FollowPitchDegrees,
            _paused);
    }

    private void PresentHuddle(ExhibitionSnapshot snap, double delta)
    {
        ExhibitionHuddleTransition transition = _huddle!;
        Transform3D cameraTarget = ExhibitionHuddleTransition.CameraAt(snap.DownDistance);
        if (transition.Complete)
        {
            if (!transition.Breaking)
            {
                _overviewCamera.Fov = ExhibitionHuddleTransition.BetweenPlayFovDegrees;
                _overviewCamera.GlobalTransform = cameraTarget;
            }

            return;
        }

        double seconds = _paused ? 0 : delta;
        MatchSnapshot previous = _huddlePose!;
        transition.Advance(seconds);
        MatchSnapshot current = transition.Sample();
        _huddlePose = current;

        if (transition.Breaking && transition.Complete)
        {
            FinishHuddleBreak();
            return;
        }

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
            _playView.SetFrame(new PlayFrameState(PlayPhase.Result, _activePlayOptions, null, string.Empty, null, null)
                { Muted = _feel.Muted });
            _playView.UpdateMotion(_motions, _paused, snap: false);
            _playView.Present(previous, current, 1, _motions, _paused, CommandRejection.None, string.Empty);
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

        _overviewCamera.GlobalTransform = ExhibitionHuddleTransition.SampleCamera(
            transition.StartCamera, cameraTarget, transition.Breaking, transition.Progress);
        _overviewCamera.Fov = transition.Breaking
            ? Mathf.Lerp(ExhibitionHuddleTransition.BetweenPlayFovDegrees, targetFov,
                ExhibitionHuddleTransition.Ease(transition.Progress))
            : ExhibitionHuddleTransition.BetweenPlayFovDegrees;
    }

    private void HandlePreSnapInput(InputEvent @event, ExhibitionSnapshot snap)
    {
        if (!@event.IsPressed() || @event.IsEcho())
        {
            return;
        }

        if (PlayControls.CommandFor(@event) is not { } command)
        {
            return;
        }

        switch (command)
        {
            case PlayCommand.Snap when ControlOf(snap.Possession) == ControlMode.Human:
                if (TrySubmitGameCommand(snap.Possession, ExhibitionCommandKind.Snap))
                {
                    _playView?.OnSnapAudio();
                }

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

        if (humanOffense && passState.CanThrowForwardPass)
        {
            if (PlayControls.IsLiveThrowawayEvent(@event))
            {
                QueueThrowaway();
                GetViewport().SetInputAsHandled();
                return;
            }

            if (PlayControls.TryGetLivePassReceiverButton(@event, out int directIcon, out bool directPressed) && directPressed)
            {
                if (_handoffPlay && joypad.HasValue && directIcon == 0)
                {
                    _handoffBufferTicks = _feel.InputBufferTicks;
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
                    if (_handoffPlay)
                    {
                        _handoffBufferTicks = _feel.InputBufferTicks;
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
                    _defenseInputTicks = _feel.InputBufferTicks;
                }

                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.FocusNext when humanDefense && _currentPlaySnapshot is not null:
                _controlledDefender = NearestDefender(_currentPlaySnapshot);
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
                    ball = ReadQuarterbackAction(playSnap, move);
                }
                else
                {
                    _throwGesture = null;
                    _pendingPass = default;
                    _handoffBufferTicks = 0;
                }
            }
            else
            {
                _throwGesture = null;
                _pendingPass = default;
                _handoffBufferTicks = 0;
            }

            bool runnerProtectBuffered = _runnerProtectBufferTicks > 0;
            if (runnerProtectBuffered)
            {
                _runnerProtectBufferTicks--;
            }

            bool runnerMode = !qb || passState.IsQuarterbackRunner || _qbScrambleLatched ||
                _activePlayOptions.Offense.Kind == PlayKind.Run;
            _protectBallHeld = runnerMode && (PracticeInput.IsProtectBallHeld() || runnerProtectBuffered);
            ContactIntent contact = _protectBallHeld ? ContactIntent.ProtectBall() : default;
            SubmitPlayCommand(snap.Possession, OffenseController, playSnap, carrier, move, ball, contact);
        }

        if (humanDefense && !humanOffense)
        {
            MoveIntent move = PracticeInput.Read(_playView.CameraInputFrame, _inputStabilizer, locomotion: true, _feel);
            ContactIntent contact = default;
            if (DefensiveCarrier(playSnap) is { } defensiveReturner)
            {
                _controlledDefender = defensiveReturner;
                _defenseInputTicks = 0;
                _protectBallHeld = PracticeInput.IsProtectBallHeld();
                contact = _protectBallHeld ? ContactIntent.ProtectBall() : default;
            }
            else if (_defenseInputTicks > 0)
            {
                _defenseInputTicks--;
                if (BlockerFor(playSnap, _controlledDefender) is { } blocker)
                {
                    contact = ContactIntent.Shed(ShedEffort(playSnap, move, _controlledDefender, blocker));
                }
                else if (playSnap.Passing?.Ball.Phase is BallPhase.Loose or BallPhase.Grounded)
                {
                    contact = ContactIntent.Recover();
                }
                else if (OffensiveCarrier(playSnap).HasValue)
                {
                    contact = ContactIntent.Tackle();
                }
            }

            SubmitPlayCommand(OtherTeam(snap.Possession), DefenseController, playSnap, _controlledDefender, move, default, contact);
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

    private BallIntent ReadQuarterbackAction(MatchSnapshot playSnap, MoveIntent move)
    {
        if (_throwGesture is { } gesture && _livePlayTicks + 1 - gesture.StartTick > _feel.TouchMaxHoldTicks)
        {
            QueuePass(gesture.Target, PassStyle.Bullet);
        }

        BallIntent pass = _pendingPass;
        _pendingPass = default;
        if (pass.Kind == BallActionKind.Pass)
        {
            _handoffBufferTicks = 0;
            return pass;
        }

        bool manualHandoff = false;
        if (_handoffBufferTicks > 0)
        {
            _handoffBufferTicks--;
            manualHandoff = true;
        }

        bool autoHandoff = _handoffPlay && _feel.AutoHandoffMesh && !move.Sprint &&
            _livePlayTicks + 1 is >= 6 and <= 24 &&
            FieldPosition.DistanceSquared(PlayerPose(playSnap, PlayDrill.QuarterbackId).PositionMeters,
                PlayerPose(playSnap, RunningBack).PositionMeters) <= 2.6f * 2.6f;
        return _handoffPlay && (manualHandoff || autoHandoff) ? BallIntent.Handoff(RunningBack) : default;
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
        _handoffBufferTicks = 0;
        _defenseInputTicks = 0;
        _runnerProtectBufferTicks = 0;
        _protectBallHeld = false;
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

    private static PlayerId? BlockerFor(MatchSnapshot playSnap, PlayerId defender)
    {
        if (playSnap.Contact is { } contact)
        {
            foreach (EngagementSnapshot engagement in contact.Engagements)
            {
                if (engagement.Defender == defender)
                {
                    return engagement.Blocker;
                }
            }
        }

        return null;
    }

    private static float ShedEffort(MatchSnapshot playSnap, MoveIntent move, PlayerId defender, PlayerId blocker)
    {
        var dir = new FieldDirection(move.Longitudinal, move.Lateral);
        FieldPosition diff = PlayerPose(playSnap, blocker).PositionMeters - PlayerPose(playSnap, defender).PositionMeters;
        var toBlocker = new FieldDirection(diff.X, diff.Y);
        if (toBlocker.LengthSquared() < 0.0001f)
        {
            return 0f;
        }

        FieldDirection fwd = FieldDirection.Normalize(toBlocker);
        float toward = FieldDirection.Dot(dir, fwd);
        float lateral = MathF.Abs(FieldDirection.Dot(dir, new FieldDirection(-fwd.Y, fwd.X)));
        return toward >= 0.35f && toward >= lateral ? -0.8f : lateral >= 0.35f ? 0.85f : 0f;
    }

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

    private PlayerId NearestDefender(MatchSnapshot playSnap)
    {
        int offCount = _activePlayOptions?.Offense.Slots.Count ?? 11;
        FieldPosition ball = playSnap.Passing?.Ball.PositionMeters ?? default;
        PlayerId best = new(offCount + 1);
        float bestDist = float.PositiveInfinity;
        foreach (PlayerSnapshot p in playSnap.Players)
        {
            if (p.PlayerId.Value <= offCount)
            {
                continue;
            }

            float d = FieldPosition.DistanceSquared(p.PositionMeters, ball);
            if (d < bestDist)
            {
                bestDist = d;
                best = p.PlayerId;
            }
        }

        return best;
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
            if (_activeRosterIdentities.TryGetValue(id, out ActorRosterIdentity? identity))
            {
                TeamSide actorTeam = id.Value <= (_activePlayOptions?.Offense.Slots.Count ?? 11)
                    ? snap.Possession
                    : OtherTeam(snap.Possession);
                stamina = 1f - DisplayFatigueFor(actorTeam).GetFatigue(identity.RosterPlayer.PlayerId);
            }

            actor.SetCueState(
                isControlled: id == controlled,
                showControlledGroundRing: false,
                isBallCarrier: ballCarrier == id,
                stamina: stamina);
        }

        ActorRosterIdentity? controlledId = _activeRosterIdentities.GetValueOrDefault(controlled);
        if (controlledId is not null && _activePlayActors.TryGetValue(controlled, out ContactActor? cActor))
        {
            controlledId = controlledId with { Stamina = cActor.Stamina };
        }

        ActorRosterIdentity? carrierId = ballCarrier is { } bId
            ? _activeRosterIdentities.GetValueOrDefault(bId)
            : null;
        if (carrierId is not null && ballCarrier is { } bKey &&
            _activePlayActors.TryGetValue(bKey, out ContactActor? bActor))
        {
            carrierId = carrierId with { Stamina = bActor.Stamina };
        }

        _hud.UpdatePlayerIdentity(
            controlledId,
            carrierId,
            controllingDefense,
            visible: snap.Phase is ExhibitionPhase.PreSnap or ExhibitionPhase.LivePlay or ExhibitionPhase.DeadBall);
    }

    private void UpdateKickoffHudIdentity(ExhibitionKickPresentation view)
    {
        (int controlledIdx, int? carrierIdx) = view.ActiveParticipantIndices();
        ActorRosterIdentity? controlled = view.GetActorIdentity(controlledIdx);
        ActorRosterIdentity? carrier = carrierIdx is { } ci ? view.GetActorIdentity(ci) : null;
        bool receivingHuman = ControlOf(OtherTeam(view.Team)) == ControlMode.Human;
        _hud.UpdatePlayerIdentity(controlled, carrier, controllingDefense: receivingHuman && carrierIdx is null,
            visible: view.Showing && (controlled is not null || carrier is not null));
    }

    private void UpdateDisplayFatigue(ExhibitionCommit commit)
    {
        foreach (ExhibitionEvent ev in commit.Events)
        {
            switch (ev.Kind)
            {
                case ExhibitionEventKind.TimeoutCalled when ev.Team is { } team:
                    DisplayFatigueFor(team).RecoverTimeout();
                    break;
                case ExhibitionEventKind.QuarterEnded:
                    if (commit.After.Phase == ExhibitionPhase.Halftime)
                    {
                        _homeDisplayFatigue.RecoverHalftime();
                        _awayDisplayFatigue.RecoverHalftime();
                    }
                    else
                    {
                        _homeDisplayFatigue.RecoverQuarterBreak();
                        _awayDisplayFatigue.RecoverQuarterBreak();
                    }

                    break;
                case ExhibitionEventKind.PlayRuled:
                    _homeDisplayFatigue.RecoverBetweenPlays();
                    _awayDisplayFatigue.RecoverBetweenPlays();
                    break;
            }
        }

        if (commit.Before.Phase == ExhibitionPhase.LivePlay &&
            _previousPlaySnapshot is { } prev &&
            commit.After.ActivePlaySnapshot is { } curr &&
            _activeRosterIdentities.Count > 0)
        {
            int offCount = _activePlayOptions?.Offense.Slots.Count ?? 11;
            FatigueTracker offTracker = DisplayFatigueFor(commit.After.Possession);
            FatigueTracker defTracker = DisplayFatigueFor(OtherTeam(commit.After.Possession));
            for (int i = 0; i < curr.Players.Count && i < prev.Players.Count; i++)
            {
                PlayerSnapshot pCurr = curr.Players[i];
                if (!_activeRosterIdentities.TryGetValue(pCurr.PlayerId, out ActorRosterIdentity? id))
                {
                    continue;
                }

                PlayerSnapshot pPrev = prev.Players[i];
                float dist = Math.Clamp(FieldPosition.Distance(pPrev.PositionMeters, pCurr.PositionMeters), 0f, 5f);
                float speed = Math.Clamp(pCurr.VelocityMetersPerSecond.Length(), 0f, 15f);
                bool sprinting = speed >= 5.5f;
                bool inContact = false;
                if (curr.Contact is { } c)
                {
                    for (int k = 0; k < c.Players.Count; k++)
                    {
                        if (c.Players[k].Player == pCurr.PlayerId)
                        {
                            inContact = c.Players[k].Status != ContactStatus.Open;
                            break;
                        }
                    }
                }

                FatigueTracker target = pCurr.PlayerId.Value <= offCount ? offTracker : defTracker;
                target.RecordLiveTick(id.RosterPlayer.PlayerId, dist, speed, sprinting, inContact);
            }
        }
    }

    private FatigueTracker DisplayFatigueFor(TeamSide side) =>
        side == TeamSide.Home ? _homeDisplayFatigue : _awayDisplayFatigue;

    private ControlMode ControlOf(TeamSide side) => side == TeamSide.Home ? _config.HomeControl : _config.AwayControl;
    private TeamDefinition TeamFor(TeamSide side) => side == TeamSide.Home ? _bundle.HomeTeam : _bundle.AwayTeam;
    private static TeamSide OtherTeam(TeamSide side) => side == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
    private TeamSide HumanOrHome() => _config.HomeControl == ControlMode.Human ? TeamSide.Home
        : _config.AwayControl == ControlMode.Human ? TeamSide.Away
        : TeamSide.Home;
}

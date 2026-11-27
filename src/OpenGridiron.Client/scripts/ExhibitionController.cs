// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Stats;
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
    private static readonly PracticeMotion Standing = new(0, 0, "Idle", null);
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

    private Node3D? _playWorldRoot;
    private PlayView? _playView;
    private PlayOptions? _activePlayOptions;
    private IReadOnlyDictionary<PlayerId, PlayVisual> _visuals = new Dictionary<PlayerId, PlayVisual>();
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
    private PlayerId _controlledDefender = new(12);
    private int _defenseInputTicks;

    public ExhibitionController(ExhibitionConfig config, GameplayFeelConfig? feel = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        Name = "ExhibitionController";
        _config = config;
        _feel = feel ?? GameplayFeelConfig.Default;

        _bundle = ExhibitionFactory.Create(config, coach: new ExhibitionSituationalCoach());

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
                AdvanceOneAuthoritativeTick();
                _tickAccumulator -= 1.0;
                ExhibitionPhase phaseNow = _bundle.Match.Snapshot.Phase;
                if (phaseNow is ExhibitionPhase.Halftime or ExhibitionPhase.Final || _phaseHoldSeconds > 0)
                {
                    _tickAccumulator = 0;
                    break;
                }
            }
        }

        PresentActivePlay(delta);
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

        if (snap.Phase == ExhibitionPhase.LivePlay)
        {
            HandleLivePlayInput(@event, snap);
        }
    }

    /// <summary>Advances one authoritative tick and updates visuals/UI. Also callable by ExhibitionChecks.</summary>
    public ExhibitionCommit AdvanceOneAuthoritativeTick()
    {
        ExhibitionSnapshot before = _bundle.Match.Snapshot;
        if (before.Phase == ExhibitionPhase.LivePlay)
        {
            SubmitLiveHumanInputs(before);
        }

        ExhibitionCommit commit = _bundle.Match.AdvanceOneTick();
        HandleCommit(commit);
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
        _paused = paused;
        _playView?.SetPaused(paused);
        _hud.ShowPauseMenu(paused);
    }

    private void HandleCommit(ExhibitionCommit commit)
    {
        ExhibitionSnapshot after = commit.After;
        foreach (ExhibitionEvent ev in commit.Events)
        {
            PresentEventBanner(ev);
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
            }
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

        if (snap.PlayNumber != _lastPresentedPlayNumber)
        {
            _lastPresentedPlayNumber = snap.PlayNumber;
            _tryChoicePromptedForPlay = false;
        }

        if (snap.ActivePlaySnapshot is { } activeSnap)
        {
            EnsurePlayViewBound(snap, activeSnap);
        }
        else if (_playWorldRoot is not null && snap.Phase is ExhibitionPhase.Halftime or ExhibitionPhase.Final or ExhibitionPhase.CoinToss)
        {
            _overviewCamera.Current = true;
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
                _playCaller.HideAll();
                _kickMeter.Close();
                _hud.ShowHalftime(snap, _bundle.Stats.BuildBoxScore(), _bundle.HomeTeam, _bundle.AwayTeam);
                break;

            case ExhibitionPhase.Final:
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

        var options = new PlayOptions(
            offensePlay,
            defensePlay,
            defensePlay.Shell ?? PlayOptionsParser.ShellFor(defensePlay.Id),
            Seed: (ulong)Math.Max(1, activeSnap.MatchId.Value),
            ScriptedQuarterback: ControlOf(snap.Possession) == ControlMode.Ai,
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
        _receiverTargets = Array.AsReadOnly(offensePlay.Slots
            .Where(static s => s.Slot > 0 && s.Eligible)
            .OrderBy(static s => s.Slot)
            .Select(static s => new PlayerId(s.Slot + 1))
            .ToArray());
        _defaultTarget = _receiverTargets.FirstOrDefault(target => offensePlay.Assignments.Any(
            a => a.Slot == target.Value - 1 && a.Kind == AssignmentKind.PassRoute));
        if (_defaultTarget == default(PlayerId))
        {
            _defaultTarget = null;
        }

        _controlledDefender = new PlayerId(offensePlay.Slots.Count + 1);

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
        _playView.SetManualControl(controllingDefense ? _controlledDefender : PlayDrill.QuarterbackId,
            controllingDefense, smoothCamera: false);
        RefreshPlayMotions(snap: true);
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
                ? Standing
                : PracticeMotion.From(previous, current, _simConfig.StepSeconds, physical);
        }

        _playView?.UpdateMotion(_motions, _paused, snap);
    }

    private void PresentActivePlay(double delta)
    {
        if (_playView is null || _currentPlaySnapshot is null || _previousPlaySnapshot is null || _activePlayOptions is null)
        {
            return;
        }

        ExhibitionSnapshot snap = _bundle.Match.Snapshot;
        PlayPhase phase = snap.Phase switch
        {
            ExhibitionPhase.PreSnap => PlayPhase.PreSnap,
            ExhibitionPhase.LivePlay => PlayPhase.Live,
            _ => PlayPhase.Result
        };
        bool controllingDefense = ControlOf(snap.Possession) == ControlMode.Ai &&
            ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human;
        PlayerId controlled = controllingDefense
            ? _controlledDefender
            : OffensiveCarrier(_currentPlaySnapshot) ?? PlayDrill.QuarterbackId;
        PlayerId? selectedTarget = !controllingDefense && (phase == PlayPhase.PreSnap || CanHumanThrow(_currentPlaySnapshot))
            ? SelectedTarget()
            : null;

        _playView.SetManualControl(controlled, controllingDefense, smoothCamera: true);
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
        _playView.Present(_previousPlaySnapshot, _currentPlaySnapshot, alpha, _motions, _paused,
            CommandRejection.None, string.Empty, _protectBallHeld ? controlled : null);
        bool preSnap = phase == PlayPhase.PreSnap;
        _playView.TrackCamera(delta,
            preSnap ? _feel.PreSnapDistanceMeters : _feel.FollowDistanceMeters,
            preSnap ? _feel.PreSnapPitchDegrees : _feel.FollowPitchDegrees,
            _paused);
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
        }
    }

    private void HandleLivePlayInput(InputEvent @event, ExhibitionSnapshot snap)
    {
        int? joypad = @event is InputEventJoypadButton ? @event.Device : null;
        if (PlayControls.IsThrowReleaseEvent(@event, out int? iconIndex))
        {
            if (ReleaseThrow(new ThrowButton(joypad, iconIndex)))
            {
                GetViewport().SetInputAsHandled();
            }

            return;
        }

        if (PlayControls.CommandFor(@event) is not { } command)
        {
            return;
        }

        bool humanOffense = ControlOf(snap.Possession) == ControlMode.Human;
        bool humanDefense = ControlOf(OtherTeam(snap.Possession)) == ControlMode.Human;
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
            case PlayCommand.TargetPrev when humanOffense:
                CycleTarget(-1);
                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.TargetNext when humanOffense:
                CycleTarget(1);
                GetViewport().SetInputAsHandled();
                break;
            case >= PlayCommand.SelectTarget1 and <= PlayCommand.SelectTarget5 when humanOffense:
                int idx = (int)(command - PlayCommand.SelectTarget1);
                if (idx < _receiverTargets.Count)
                {
                    _targetOverride = _receiverTargets[idx];
                    QueueThrow(new ThrowButton(null, idx), _receiverTargets[idx]);
                }

                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.CyclePassStyle when humanOffense:
                _passStyle = (PassStyleMode)(((int)_passStyle + 1) % 4);
                GetViewport().SetInputAsHandled();
                break;
            case PlayCommand.PassBlockHint or PlayCommand.Snap:
                if (humanOffense && _currentPlaySnapshot is not null && CanHumanThrow(_currentPlaySnapshot))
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
            MoveIntent move = PracticeInput.Read(_playView.CameraBasis, locomotion: true, _feel);
            bool qb = carrier == PlayDrill.QuarterbackId;
            BallIntent ball = default;
            if (qb)
            {
                _qbScrambleLatched |= move.Sprint;
                if (_feel.AutoPocketKeepFacing && _activePlayOptions.Offense.Kind == PlayKind.Pass && !_qbScrambleLatched)
                {
                    move = move with { KeepFacing = true };
                }

                if (playSnap.Passing?.Ball.Phase == BallPhase.Possessed)
                {
                    ball = ReadQuarterbackAction(playSnap, move);
                }
            }

            _protectBallHeld = (!qb || _qbScrambleLatched || _activePlayOptions.Offense.Kind == PlayKind.Run) &&
                PracticeInput.IsProtectBallHeld();
            ContactIntent contact = _protectBallHeld ? ContactIntent.ProtectBall() : default;
            SubmitPlayCommand(snap.Possession, OffenseController, playSnap, carrier, move, ball, contact);
        }

        if (humanDefense && !humanOffense)
        {
            MoveIntent move = PracticeInput.Read(_playView.CameraBasis, locomotion: true, _feel);
            ContactIntent contact = default;
            if (_defenseInputTicks > 0)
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
        if (_throwGesture.HasValue || _pendingPass.Kind != BallActionKind.None)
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
        PassStyle style = holdTicks <= _feel.LobMaxHoldTicks ? PassStyle.Lob
            : holdTicks <= _feel.TouchMaxHoldTicks ? PassStyle.Touch
            : PassStyle.Bullet;
        QueuePass(gesture.Target, style);
        return true;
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
        _protectBallHeld = false;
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

    private bool CanHumanThrow(MatchSnapshot playSnap) =>
        _activePlayOptions is not null &&
        playSnap.Passing?.Ball is { Phase: BallPhase.Possessed, Owner: { } owner } &&
        owner == PlayDrill.QuarterbackId;

    private PlayerId? OffensiveCarrier(MatchSnapshot playSnap) =>
        _activePlayOptions is not null &&
        playSnap.Passing?.Ball is { Phase: BallPhase.Possessed or BallPhase.Preparing, Owner: { } owner } &&
        owner.Value <= _activePlayOptions.Offense.Slots.Count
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

    private ControlMode ControlOf(TeamSide side) => side == TeamSide.Home ? _config.HomeControl : _config.AwayControl;
    private TeamDefinition TeamFor(TeamSide side) => side == TeamSide.Home ? _bundle.HomeTeam : _bundle.AwayTeam;
    private static TeamSide OtherTeam(TeamSide side) => side == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
    private TeamSide HumanOrHome() => _config.HomeControl == ControlMode.Human ? TeamSide.Home
        : _config.AwayControl == ControlMode.Human ? TeamSide.Away
        : TeamSide.Home;

    /// <summary>
    /// Deterministic situational AI coach for exhibition play calling, 4th-down punts/FGs, and PATs.
    /// Uses only the match-supplied state and seed; never mutates simulation state.
    /// </summary>
    private sealed class ExhibitionSituationalCoach : ISituationalAiCoach
    {
        public string SelectPlay(ExhibitionSnapshot snapshot, TeamSide team, bool isOffense,
            ImmutableArray<string> choices, ulong seed)
        {
            if (!isOffense)
            {
                return choices[(int)(seed % (ulong)choices.Length)];
            }

            // Filter out spike/kneel in ordinary situations so AI plays realistic football.
            var normal = choices.Where(static id =>
                !string.Equals(id, "qb-spike", StringComparison.Ordinal) &&
                !string.Equals(id, "qb-kneel", StringComparison.Ordinal)).ToArray();
            return normal.Length > 0
                ? normal[(int)(seed % (ulong)normal.Length)]
                : choices[(int)(seed % (ulong)choices.Length)];
        }

        public KickIntent? SelectKick(ExhibitionSnapshot snapshot, TeamSide team, ulong seed)
        {
            if (snapshot.DownDistance.IsKickoff)
            {
                return new KickIntent(KickKind.Kickoff, 0.94f, 0f, 0.72f);
            }

            if (snapshot.DownDistance.IsTryAttempt)
            {
                return new KickIntent(KickKind.ExtraPoint, 0.88f, 0f, 0.54f);
            }

            if (snapshot.DownDistance.Down == 4 && !snapshot.DownDistance.IsTryAttempt)
            {
                float los = snapshot.DownDistance.LineOfScrimmageYardsFromOwnGoal;
                if (los >= 65f)
                {
                    return new KickIntent(KickKind.FieldGoal, 0.92f, 0f, 0.56f);
                }

                if (los < 60f)
                {
                    return new KickIntent(KickKind.Punt, 0.90f, 0f, 0.84f);
                }
            }

            return null;
        }

        public TryOption SelectTry(ExhibitionSnapshot snapshot, TeamSide team, ulong seed) => TryOption.ExtraPoint;
    }
}

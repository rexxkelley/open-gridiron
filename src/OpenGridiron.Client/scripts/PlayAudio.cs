// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Strategy;

namespace OpenGridiron.Client;

/// <summary>User-facing presentation audio and gamepad haptics settings.</summary>
internal sealed record PlayAudioSettings(
    float MasterVolume = 0.85f,
    float SfxVolume = 0.90f,
    bool Muted = false,
    bool HapticsEnabled = true,
    float HapticsIntensity = 0.80f);

/// <summary>Discrete UI audio cues triggered by explicit presentation interactions.</summary>
internal enum PlayUiSound
{
    Select,
    Target,
    Switch
}

/// <summary>
/// Deterministic procedural 22,050 Hz 16-bit mono PCM audio engine and gamepad haptics driver.
/// Driven strictly from committed simulation events, snapshots, motion and UI callbacks; never
/// mutates simulation state, never loads external audio files, and no-ops cleanly when headless.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification =
    "Godot owns the attached AudioStreamPlayer nodes through the scene tree.")]
internal sealed class PlayAudio
{
    private const int SampleRate = 22050;
    private const int PooledVoiceCount = 10;
    private const int MaxTrackedEventKeys = 4096;
    private const int MaxTrackedWhistleMatches = 256;

    internal enum SoundCue
    {
        SnapThump,
        ThrowWhoosh,
        CatchPop,
        InterceptionSting,
        DropThud,
        PassBreakupSwat,
        BlockEngage,
        BlockShedRip,
        TackleImpact,
        TackleWrap,
        BigHitImpact,
        BrokenTackle,
        PadCrack,
        BodyFall,
        TurfSlide,
        FumblePop,
        HandoffPat,
        RefereeWhistle,
        TurfFootstep,
        KickStrike,
        CrowdSwell,
        ThirdDownCrowdBuild,
        UiSelect,
        UiTarget,
        UiSwitch
    }

    internal readonly record struct ContactImpactAudio(
        SoundCue Cue,
        float Gain,
        float Pitch,
        float WeakHaptic,
        float StrongHaptic,
        float HapticDurationSeconds);

    internal readonly record struct DispatchedAudioCue(
        int MatchId,
        long Tick,
        SoundCue Cue,
        float Gain,
        float Pitch,
        float WeakHaptic,
        float StrongHaptic);

    private readonly record struct CommittedEventKey(int MatchId, long Tick, int Ordinal);
    private readonly record struct TickCueKey(int MatchId, long Tick, SoundCue Cue);

    private readonly bool _headless;
    private readonly AudioStreamPlayer[] _sfxVoices = [];
    private readonly AudioStreamPlayer? _whistleVoice;
    private readonly AudioStreamPlayer? _footstepVoice;
    private readonly AudioStreamPlayer? _crowdAmbienceVoice;
    private readonly AudioStreamPlayer? _crowdSwellVoice;
    private readonly AudioStreamPlayer? _crowdBuildVoice;
    private readonly Dictionary<SoundCue, AudioStreamWav> _streams = [];
    private readonly Dictionary<SoundCue, double> _lastPlayedSeconds = [];
    private readonly HashSet<CommittedEventKey> _committedEvents = [];
    private readonly Queue<CommittedEventKey> _committedEventOrder = [];
    private readonly HashSet<TickCueKey> _committedTickCues = [];
    private readonly Queue<TickCueKey> _committedTickCueOrder = [];
    private readonly HashSet<int> _whistleMatches = [];
    private readonly Queue<int> _whistleMatchOrder = [];
    private int _nextVoiceIndex;
    private double _footstepTimer;
    private bool _leftFoot;

    public PlayAudio(Node parent, PlayAudioSettings? settings = null, bool enableCrowdAmbience = false)
    {
        ArgumentNullException.ThrowIfNull(parent);
        Settings = ClampSettings(settings ?? new PlayAudioSettings());
        _headless = ResolveHeadless(
            DisplayServer.GetName(),
            AudioServer.GetDriverName(),
            OS.HasFeature("movie"));
        if (_headless)
        {
            return;
        }

        var root = new Node { Name = "PlayAudio" };
        parent.AddChild(root);

        _sfxVoices = new AudioStreamPlayer[PooledVoiceCount];
        for (int index = 0; index < PooledVoiceCount; index++)
        {
            var voice = new AudioStreamPlayer { Name = $"SfxVoice{index}" };
            root.AddChild(voice);
            _sfxVoices[index] = voice;
        }

        _whistleVoice = new AudioStreamPlayer { Name = "WhistleVoice" };
        root.AddChild(_whistleVoice);

        _footstepVoice = new AudioStreamPlayer { Name = "FootstepVoice" };
        root.AddChild(_footstepVoice);

        SynthesizeAllCues();

        _crowdBuildVoice = new AudioStreamPlayer
        {
            Name = "ThirdDownCrowdBuildVoice",
            Stream = _streams[SoundCue.ThirdDownCrowdBuild]
        };
        root.AddChild(_crowdBuildVoice);

        if (enableCrowdAmbience)
        {
            _crowdSwellVoice = new AudioStreamPlayer { Name = "CrowdSwellVoice" };
            root.AddChild(_crowdSwellVoice);

            _crowdAmbienceVoice = new AudioStreamPlayer
            {
                Name = "CrowdAmbienceVoice",
                Stream = BuildCrowdAmbience()
            };
            root.AddChild(_crowdAmbienceVoice);
            UpdateCrowdAmbienceLevel();
        }
    }

    public PlayAudioSettings Settings { get; private set; }
    public bool IsHeadless => _headless;
    public bool Muted => Settings.Muted;
    public bool ThirdDownCrowdBuildActive { get; private set; }
    public float ThirdDownCrowdBuildIntensity { get; private set; }
    internal List<DispatchedAudioCue>? DispatchLogForCheck { get; set; }

    internal static bool ResolveHeadless(string displayDriver, string audioDriver, bool movieCapture) =>
        string.Equals(displayDriver, "headless", StringComparison.OrdinalIgnoreCase) ||
        (!movieCapture && string.Equals(audioDriver, "Dummy", StringComparison.OrdinalIgnoreCase));

    public void ApplySettings(PlayAudioSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Settings = ClampSettings(settings);
        if (Settings.Muted)
        {
            StopAll();
        }
        else
        {
            UpdateCrowdAmbienceLevel();
            UpdateCrowdBuildLevel();
        }
    }

    public bool ToggleMute()
    {
        ApplySettings(Settings with { Muted = !Settings.Muted });
        return Settings.Muted;
    }

    /// <summary>
    /// Resets per-play audio state when starting a new rep or play (subsides crowd build and clears
    /// replay deduplication keys). Separate from <see cref="StopAll"/> so muting never drops deduplication.
    /// </summary>
    public void ResetPlayState()
    {
        OnThirdDownCrowdBuild(active: false, intensity: 0f);
        _committedEvents.Clear();
        _committedEventOrder.Clear();
        _committedTickCues.Clear();
        _committedTickCueOrder.Clear();
        _whistleMatches.Clear();
        _whistleMatchOrder.Clear();
    }

    public void OnSnap()
    {
        OnThirdDownCrowdBuild(active: false, intensity: 0f);
        if (_headless)
        {
            return;
        }

        PlayCue(SoundCue.SnapThump, gain: 0.90f, pitch: 1.0f, cooldownSeconds: 0.08);
        Vibrate(weak: 0.24f, strong: 0.14f, durationSeconds: 0.07f);
    }

    public void OnKickStrike(float power = 0.85f)
    {
        if (_headless)
        {
            return;
        }

        float p = Math.Clamp(power, 0.35f, 1f);
        PlayCue(SoundCue.KickStrike, gain: Mathf.Lerp(0.75f, 1.02f, p), pitch: Mathf.Lerp(0.92f, 1.08f, p),
            cooldownSeconds: 0.12);
        Vibrate(weak: 0.36f, strong: 0.28f, durationSeconds: 0.09f);
    }

    public void OnWhistle()
    {
        OnThirdDownCrowdBuild(active: false, intensity: 0f);
        if (_headless)
        {
            return;
        }

        PlayWhistle();
    }

    /// <summary>
    /// Builds or subsides procedural stadium crowd tension before 3rd/4th-down snaps for the home defense.
    /// Respects <see cref="PlayAudioSettings.MasterVolume"/>, <see cref="PlayAudioSettings.SfxVolume"/>,
    /// <see cref="PlayAudioSettings.Muted"/>, and headless silence.
    /// </summary>
    public void OnThirdDownCrowdBuild(bool active, float intensity = 0.75f)
    {
        float clamped = float.IsFinite(intensity) ? Math.Clamp(intensity, 0f, 1f) : 0.75f;
        ThirdDownCrowdBuildActive = active && clamped > 0.001f;
        ThirdDownCrowdBuildIntensity = ThirdDownCrowdBuildActive ? clamped : 0f;
        UpdateCrowdBuildLevel();
    }

    /// <summary>
    /// Evaluates the committed exhibition snapshot and activates the 3rd/4th-down crowd build only during
    /// pre-snap when the home defense is on the field in a non-neutral venue. Subsides at snap or play end.
    /// </summary>
    public void UpdatePreSnapCrowdBuild(ExhibitionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        (bool active, float intensity) = ResolveThirdDownCrowdBuild(snapshot);
        OnThirdDownCrowdBuild(active, intensity);
    }

    internal static (bool Active, float Intensity) ResolveThirdDownCrowdBuild(ExhibitionSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Config.NeutralSite ||
            snapshot.Phase != ExhibitionPhase.PreSnap ||
            snapshot.Possession != TeamSide.Away ||
            snapshot.DownDistance.IsKickoff ||
            snapshot.DownDistance.IsTryAttempt ||
            snapshot.DownDistance.Down < 3)
        {
            return (false, 0f);
        }

        float intensity = snapshot.DownDistance.Down >= 4 ? 0.78f : 0.56f;
        HomeFieldPressureAssessment pressure = HomeFieldPressureEvaluator.Evaluate(snapshot);
        if (pressure.Applies)
        {
            intensity += pressure.Heat * 0.08f;
        }

        if (snapshot.DownDistance.YardsToGain >= 7f)
        {
            intensity += 0.06f;
        }

        return (true, Math.Clamp(intensity, 0.45f, 1.0f));
    }

    internal float EffectiveCrowdBuildGain() =>
        _headless ? 0f : ComputeCrowdBuildGain(Settings, ThirdDownCrowdBuildActive, ThirdDownCrowdBuildIntensity);

    internal static float ComputeCrowdBuildGain(PlayAudioSettings settings, bool active, float intensity)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!active || settings.Muted)
        {
            return 0f;
        }

        float clamped = float.IsFinite(intensity) ? Math.Clamp(intensity, 0f, 1f) : 0f;
        if (clamped <= 0.001f)
        {
            return 0f;
        }

        PlayAudioSettings safe = ClampSettings(settings);
        float cueGain = Mathf.Lerp(0.14f, 0.40f, clamped);
        return Mathf.Clamp(safe.MasterVolume * safe.SfxVolume * cueGain, 0f, 1.2f);
    }

    public void OnCrowdSwell(float intensity = 0.75f)
    {
        if (_headless || Settings.Muted || _crowdSwellVoice is null ||
            !_streams.TryGetValue(SoundCue.CrowdSwell, out AudioStreamWav? stream))
        {
            return;
        }

        double now = NowSeconds();
        if (_lastPlayedSeconds.TryGetValue(SoundCue.CrowdSwell, out double prior) && now - prior < 0.85)
        {
            return;
        }

        float clamped = Math.Clamp(intensity, 0.2f, 1f);
        float linear = EffectiveSfxGain(Mathf.Lerp(0.24f, 0.56f, clamped));
        if (linear <= 0.001f)
        {
            return;
        }

        _lastPlayedSeconds[SoundCue.CrowdSwell] = now;
        _crowdSwellVoice.Stream = stream;
        _crowdSwellVoice.VolumeDb = Mathf.LinearToDb(linear);
        _crowdSwellVoice.PitchScale = Mathf.Lerp(0.94f, 1.06f, clamped);
        _crowdSwellVoice.Play();
    }

    public void OnUiClick(PlayUiSound kind)
    {
        if (_headless)
        {
            return;
        }

        SoundCue cue = kind switch
        {
            PlayUiSound.Target => SoundCue.UiTarget,
            PlayUiSound.Switch => SoundCue.UiSwitch,
            _ => SoundCue.UiSelect
        };
        PlayCue(cue, gain: 0.55f, pitch: 1.0f, cooldownSeconds: 0.03);
    }

    public void OnCommit(StepResult result, MatchSnapshot previous, PlayerId focusPlayer)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(previous);
        MatchSnapshot current = result.Snapshot;
        bool snapshotBecameDead = !IsSnapshotDeadBall(previous) && IsSnapshotDeadBall(current);
        if (result.Events.Count == 0 && !snapshotBecameDead)
        {
            return;
        }

        int matchId = current.MatchId.Value;
        long tick = current.Tick.Value;
        float closingSpeed = current.Contact?.Diagnostics?.LastClosingSpeedMetersPerSecond ?? 5.0f;
        TackleOutcome tackleOutcome = current.Contact?.Diagnostics?.LastTackleOutcome ?? TackleOutcome.None;
        TackleReason tackleReason = current.Contact?.Diagnostics?.LastTackleReason ?? TackleReason.None;
        PassStyle passStyle = current.Passing?.Diagnostics.Style ?? previous.Passing?.Diagnostics.Style ?? PassStyle.Touch;

        bool hasSackInStep = false;
        for (int i = 0; i < result.Events.Count; i++)
        {
            if (result.Events[i].Kind == SimulationEventKind.QuarterbackSacked)
            {
                hasSackInStep = true;
                break;
            }
        }

        bool deadBallInStep = snapshotBecameDead;
        bool tackleImpactDispatched = false;

        foreach (SimulationEvent fact in result.Events)
        {
            if (!TryRecordCommittedEvent(new CommittedEventKey(matchId, fact.Tick.Value, fact.Ordinal)))
            {
                continue;
            }

            switch (fact.Kind)
            {
                case SimulationEventKind.SnapStarted:
                    _whistleMatches.Remove(matchId);
                    OnThirdDownCrowdBuild(active: false, intensity: 0f);
                    DispatchCommittedCue(matchId, tick, SoundCue.SnapThump, gain: 0.90f, pitch: 1.0f,
                        cooldownSeconds: 0.08, weakHaptic: 0.24f, strongHaptic: 0.14f, hapticDurationSeconds: 0.07f);
                    break;

                case SimulationEventKind.PassReleased:
                    {
                        (float gain, float pitch) = passStyle switch
                        {
                            PassStyle.Bullet => (1.02f, 1.22f),
                            PassStyle.Lob => (0.76f, 0.82f),
                            _ => (0.88f, 1.00f)
                        };
                        DispatchCommittedCue(matchId, tick, SoundCue.ThrowWhoosh, gain, pitch, cooldownSeconds: 0.06,
                            weakHaptic: 0.26f, strongHaptic: 0.10f, hapticDurationSeconds: 0.065f);
                        break;
                    }

                case SimulationEventKind.CatchCompleted:
                    DispatchCommittedCue(matchId, tick, SoundCue.CatchPop, gain: 0.92f, pitch: 1.0f,
                        cooldownSeconds: 0.05, weakHaptic: 0.30f, strongHaptic: 0.16f, hapticDurationSeconds: 0.08f);
                    break;

                case SimulationEventKind.Interception:
                    DispatchCommittedCue(matchId, tick, SoundCue.InterceptionSting, gain: 0.95f, pitch: 1.0f,
                        cooldownSeconds: 0.10, weakHaptic: 0.45f, strongHaptic: 0.40f, hapticDurationSeconds: 0.15f);
                    break;

                case SimulationEventKind.CatchFailed:
                    DispatchCommittedCue(matchId, tick, SoundCue.DropThud, gain: 0.82f, pitch: 1.0f,
                        cooldownSeconds: 0.06);
                    break;

                case SimulationEventKind.PassDefended:
                    DispatchCommittedCue(matchId, tick, SoundCue.PassBreakupSwat, gain: 0.90f, pitch: 1.0f,
                        cooldownSeconds: 0.05, weakHaptic: 0.34f, strongHaptic: 0.18f, hapticDurationSeconds: 0.07f);
                    break;

                case SimulationEventKind.ContactEngaged:
                    {
                        float blockClosing = ResolveEngagementClosingSpeed(previous, current, fact.PlayerId, closingSpeed);
                        ContactImpactAudio impact = ResolveBlockImpact(blockClosing);
                        bool vibrate = InvolvesFocus(current, fact.PlayerId, focusPlayer);
                        DispatchCommittedCue(matchId, tick, impact.Cue, impact.Gain, impact.Pitch,
                            cooldownSeconds: 0.055,
                            weakHaptic: vibrate ? impact.WeakHaptic : 0f,
                            strongHaptic: vibrate ? impact.StrongHaptic : 0f,
                            hapticDurationSeconds: vibrate ? impact.HapticDurationSeconds : 0f);
                        break;
                    }

                case SimulationEventKind.BlockShed:
                    {
                        bool vibrate = fact.PlayerId == focusPlayer || InvolvesFocus(previous, fact.PlayerId, focusPlayer);
                        DispatchCommittedCue(matchId, tick, SoundCue.BlockShedRip, gain: 0.84f, pitch: 1.0f,
                            cooldownSeconds: 0.06,
                            weakHaptic: vibrate ? 0.42f : 0f,
                            strongHaptic: vibrate ? 0.22f : 0f,
                            hapticDurationSeconds: vibrate ? 0.08f : 0f);
                        break;
                    }

                case SimulationEventKind.TackleAttempted:
                    {
                        if (!tackleImpactDispatched)
                        {
                            ContactImpactAudio impact = ResolveTackleImpact(
                                closingSpeed, tackleOutcome, tackleReason, isDowning: false, isSack: false);
                            bool vibrate = fact.PlayerId == focusPlayer || current.Passing?.Ball.Owner == focusPlayer;
                            DispatchCommittedCue(matchId, tick, impact.Cue, impact.Gain, impact.Pitch,
                                cooldownSeconds: 0.065,
                                weakHaptic: vibrate ? impact.WeakHaptic : 0f,
                                strongHaptic: vibrate ? impact.StrongHaptic : 0f,
                                hapticDurationSeconds: vibrate ? impact.HapticDurationSeconds : 0f);
                            tackleImpactDispatched = true;
                        }

                        break;
                    }

                case SimulationEventKind.CarrierDowned:
                case SimulationEventKind.QuarterbackSacked:
                    {
                        deadBallInStep = true;
                        if (!tackleImpactDispatched)
                        {
                            bool isSack = fact.Kind == SimulationEventKind.QuarterbackSacked || hasSackInStep;
                            ContactImpactAudio impact = ResolveTackleImpact(
                                closingSpeed, tackleOutcome, tackleReason, isDowning: true, isSack: isSack);
                            DispatchCommittedCue(matchId, tick, impact.Cue, impact.Gain, impact.Pitch,
                                cooldownSeconds: 0.065,
                                weakHaptic: impact.WeakHaptic,
                                strongHaptic: impact.StrongHaptic,
                                hapticDurationSeconds: impact.HapticDurationSeconds);
                            tackleImpactDispatched = true;
                        }

                        break;
                    }

                case SimulationEventKind.TackleBroken:
                    {
                        float t = ClosingIntensity(closingSpeed);
                        DispatchCommittedCue(matchId, tick, SoundCue.BrokenTackle, gain: Mathf.Lerp(0.84f, 0.98f, t),
                            pitch: Mathf.Lerp(0.95f, 1.08f, t), cooldownSeconds: 0.07,
                            weakHaptic: 0.55f, strongHaptic: Mathf.Lerp(0.45f, 0.78f, t),
                            hapticDurationSeconds: 0.14f);
                        break;
                    }

                case SimulationEventKind.FumbleForced:
                    DispatchCommittedCue(matchId, tick, SoundCue.FumblePop, gain: 1.00f, pitch: 1.0f,
                        cooldownSeconds: 0.08, weakHaptic: 0.70f, strongHaptic: 0.85f, hapticDurationSeconds: 0.20f);
                    break;

                case SimulationEventKind.HandoffCompleted:
                    DispatchCommittedCue(matchId, tick, SoundCue.HandoffPat, gain: 0.82f, pitch: 1.0f,
                        cooldownSeconds: 0.06, weakHaptic: 0.22f, strongHaptic: 0.12f, hapticDurationSeconds: 0.06f);
                    break;

                case SimulationEventKind.PracticeRepEnded:
                case SimulationEventKind.BallOut:
                case SimulationEventKind.Touchdown:
                case SimulationEventKind.Safety:
                case SimulationEventKind.CarrierGaveUp:
                    deadBallInStep = true;
                    break;

                case SimulationEventKind.BallGrounded:
                    if (IsSnapshotDeadBall(current))
                    {
                        deadBallInStep = true;
                    }

                    break;

                default:
                    break;
            }
        }

        if (deadBallInStep)
        {
            DispatchCommittedWhistle(matchId, tick);
        }
    }

    public void UpdateFootsteps(double deltaSeconds, PracticeMotion focusMotion, bool live, bool paused)
    {
        if (_headless || !live || paused || Settings.Muted || !double.IsFinite(deltaSeconds) || deltaSeconds <= 0)
        {
            return;
        }

        if (focusMotion.Speed < 0.65f)
        {
            _footstepTimer = 0;
            return;
        }

        double strideInterval = Math.Clamp(1.35 / Math.Max(focusMotion.Speed, 0.8f), 0.17, 0.52);
        _footstepTimer += deltaSeconds;
        if (_footstepTimer < strideInterval)
        {
            return;
        }

        _footstepTimer %= strideInterval;
        _leftFoot = !_leftFoot;
        if (_footstepVoice is null || !_streams.TryGetValue(SoundCue.TurfFootstep, out AudioStreamWav? stream))
        {
            return;
        }

        float linear = EffectiveSfxGain(Mathf.Lerp(0.24f, 0.52f, Mathf.Clamp(focusMotion.Speed / 8.5f, 0f, 1f)));
        if (linear <= 0.001f)
        {
            return;
        }

        _footstepVoice.Stream = stream;
        _footstepVoice.VolumeDb = Mathf.LinearToDb(linear);
        _footstepVoice.PitchScale = _leftFoot ? 0.94f : 1.06f;
        _footstepVoice.Play();
    }

    public void StopAll()
    {
        if (_headless)
        {
            return;
        }

        foreach (AudioStreamPlayer voice in _sfxVoices)
        {
            voice.Stop();
        }

        _whistleVoice?.Stop();
        _footstepVoice?.Stop();
        _crowdAmbienceVoice?.Stop();
        _crowdSwellVoice?.Stop();
        if (_crowdBuildVoice is not null)
        {
            _crowdBuildVoice.Autoplay = false;
            _crowdBuildVoice.Stop();
        }

        _footstepTimer = 0;

        Godot.Collections.Array<int> pads = Input.GetConnectedJoypads();
        if (pads.Count > 0)
        {
            Input.StopJoyVibration(pads[0]);
        }
    }

    /// <summary>
    /// The physical layers of a tackle: pads when the bodies meet, then every landing and slide as it happens. They
    /// play over the committed hit cue and are only presentation, so none of them is keyed to a simulation event.
    /// </summary>
    public void OnTackleImpact(TackleImpact impact)
    {
        (SoundCue cue, float gain, float pitch) = ResolveTackleLayer(impact.Part, impact.Speed);
        if (_headless || Settings.Muted || !float.IsFinite(impact.Speed))
        {
            return;
        }

        PlayCue(cue, gain, pitch, cooldownSeconds: 0.045);
    }

    internal static (SoundCue Cue, float Gain, float Pitch) ResolveTackleLayer(TackleImpactPart part, float speed)
    {
        float t = Mathf.Clamp(speed / 7f, 0f, 1f);
        return part switch
        {
            TackleImpactPart.Pads => (SoundCue.PadCrack, Mathf.Lerp(0.26f, 0.80f, t), Mathf.Lerp(0.86f, 1.10f, t)),
            TackleImpactPart.Hip or TackleImpactPart.Shoulder => (SoundCue.BodyFall, Mathf.Lerp(0.30f, 0.74f, t),
                Mathf.Lerp(1.08f, 0.86f, t)),
            TackleImpactPart.Slide => (SoundCue.TurfSlide, Mathf.Lerp(0.14f, 0.42f, t), Mathf.Lerp(0.9f, 1.15f, t)),
            _ => (SoundCue.TurfFootstep, Mathf.Lerp(0.18f, 0.46f, t), part == TackleImpactPart.Knee ? 0.74f : 0.98f)
        };
    }

    private void DispatchCommittedCue(
        int matchId,
        long tick,
        SoundCue cue,
        float gain,
        float pitch,
        double cooldownSeconds,
        float weakHaptic = 0f,
        float strongHaptic = 0f,
        float hapticDurationSeconds = 0f)
    {
        if (!TryRecordTickCue(new TickCueKey(matchId, tick, cue)))
        {
            return;
        }

        if (Settings.Muted || EffectiveSfxGain(gain) <= 0.001f)
        {
            return;
        }

        DispatchLogForCheck?.Add(new DispatchedAudioCue(
            matchId, tick, cue, gain, pitch, weakHaptic, strongHaptic));
        if (_headless)
        {
            return;
        }

        PlayCue(cue, gain, pitch, cooldownSeconds);
        if (hapticDurationSeconds > 0f && (weakHaptic > 0f || strongHaptic > 0f))
        {
            Vibrate(weakHaptic, strongHaptic, hapticDurationSeconds);
        }
    }

    private void DispatchCommittedWhistle(int matchId, long tick)
    {
        OnThirdDownCrowdBuild(active: false, intensity: 0f);
        if (!TryRecordWhistleMatch(matchId) || !TryRecordTickCue(new TickCueKey(matchId, tick, SoundCue.RefereeWhistle)))
        {
            return;
        }

        if (Settings.Muted || EffectiveSfxGain(0.76f) <= 0.001f)
        {
            return;
        }

        DispatchLogForCheck?.Add(new DispatchedAudioCue(
            matchId, tick, SoundCue.RefereeWhistle, 0.76f, 1.0f, 0.18f, 0.08f));
        if (_headless)
        {
            return;
        }

        PlayWhistle();
        Vibrate(weak: 0.18f, strong: 0.08f, durationSeconds: 0.11f);
    }

    private bool TryRecordCommittedEvent(CommittedEventKey key)
    {
        if (!_committedEvents.Add(key))
        {
            return false;
        }

        _committedEventOrder.Enqueue(key);
        while (_committedEventOrder.Count > MaxTrackedEventKeys)
        {
            _committedEvents.Remove(_committedEventOrder.Dequeue());
        }

        return true;
    }

    private bool TryRecordTickCue(TickCueKey key)
    {
        if (!_committedTickCues.Add(key))
        {
            return false;
        }

        _committedTickCueOrder.Enqueue(key);
        while (_committedTickCueOrder.Count > MaxTrackedEventKeys)
        {
            _committedTickCues.Remove(_committedTickCueOrder.Dequeue());
        }

        return true;
    }

    private bool TryRecordWhistleMatch(int matchId)
    {
        if (!_whistleMatches.Add(matchId))
        {
            return false;
        }

        _whistleMatchOrder.Enqueue(matchId);
        while (_whistleMatchOrder.Count > MaxTrackedWhistleMatches)
        {
            _whistleMatches.Remove(_whistleMatchOrder.Dequeue());
        }

        return true;
    }

    private void PlayWhistle()
    {
        if (_whistleVoice is null || Settings.Muted ||
            !_streams.TryGetValue(SoundCue.RefereeWhistle, out AudioStreamWav? stream))
        {
            return;
        }

        double now = NowSeconds();
        if (_lastPlayedSeconds.TryGetValue(SoundCue.RefereeWhistle, out double prior) && now - prior < 0.25)
        {
            return;
        }

        float linear = EffectiveSfxGain(0.76f);
        if (linear <= 0.001f)
        {
            return;
        }

        _lastPlayedSeconds[SoundCue.RefereeWhistle] = now;
        _whistleVoice.Stream = stream;
        _whistleVoice.VolumeDb = Mathf.LinearToDb(linear);
        _whistleVoice.PitchScale = 1.0f;
        _whistleVoice.Play();
    }

    private void PlayCue(SoundCue cue, float gain, float pitch, double cooldownSeconds)
    {
        if (Settings.Muted || _sfxVoices.Length == 0 || !_streams.TryGetValue(cue, out AudioStreamWav? stream))
        {
            return;
        }

        double now = NowSeconds();
        if (_lastPlayedSeconds.TryGetValue(cue, out double prior) && now - prior < cooldownSeconds)
        {
            return;
        }

        float linear = EffectiveSfxGain(gain);
        if (linear <= 0.001f)
        {
            return;
        }

        _lastPlayedSeconds[cue] = now;
        AudioStreamPlayer voice = AcquireVoice();
        voice.Stream = stream;
        voice.VolumeDb = Mathf.LinearToDb(linear);
        voice.PitchScale = Mathf.Clamp(pitch, 0.5f, 1.8f);
        voice.Play();
    }

    private AudioStreamPlayer AcquireVoice()
    {
        for (int offset = 0; offset < _sfxVoices.Length; offset++)
        {
            int idx = (_nextVoiceIndex + offset) % _sfxVoices.Length;
            if (!_sfxVoices[idx].Playing)
            {
                _nextVoiceIndex = (idx + 1) % _sfxVoices.Length;
                return _sfxVoices[idx];
            }
        }

        AudioStreamPlayer stolen = _sfxVoices[_nextVoiceIndex];
        _nextVoiceIndex = (_nextVoiceIndex + 1) % _sfxVoices.Length;
        return stolen;
    }

    private void Vibrate(float weak, float strong, float durationSeconds)
    {
        if (_headless || !Settings.HapticsEnabled || Settings.HapticsIntensity <= 0.001f)
        {
            return;
        }

        Godot.Collections.Array<int> pads = Input.GetConnectedJoypads();
        if (pads.Count == 0)
        {
            return;
        }

        float scale = Settings.HapticsIntensity;
        Input.StartJoyVibration(pads[0], Mathf.Clamp(weak * scale, 0f, 1f),
            Mathf.Clamp(strong * scale, 0f, 1f), Mathf.Clamp(durationSeconds, 0.02f, 0.45f));
    }

    private float EffectiveSfxGain(float cueGain) =>
        Settings.Muted ? 0f : Mathf.Clamp(Settings.MasterVolume * Settings.SfxVolume * cueGain, 0f, 1.2f);

    private static bool InvolvesFocus(MatchSnapshot snapshot, PlayerId actor, PlayerId focus)
    {
        if (actor == focus)
        {
            return true;
        }

        foreach (EngagementSnapshot engagement in snapshot.Contact?.Engagements ?? Array.Empty<EngagementSnapshot>())
        {
            if ((engagement.Blocker == actor && engagement.Defender == focus) ||
                (engagement.Defender == actor && engagement.Blocker == focus))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsSnapshotDeadBall(MatchSnapshot snapshot) =>
        snapshot.Passing?.Ball.Phase == BallPhase.Dead ||
        snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended;

    internal static float ClosingIntensity(float closingSpeedMetersPerSecond) =>
        float.IsFinite(closingSpeedMetersPerSecond)
            ? Mathf.Clamp((closingSpeedMetersPerSecond - 2.0f) / 9.0f, 0f, 1f)
            : 0.4f;

    internal static ContactImpactAudio ResolveTackleImpact(
        float closingSpeedMetersPerSecond,
        TackleOutcome outcome,
        TackleReason reason,
        bool isDowning,
        bool isSack)
    {
        float t = ClosingIntensity(closingSpeedMetersPerSecond);
        bool isWrap = !isSack && (
            outcome is TackleOutcome.Wrapped or TackleOutcome.DraggingCarrier or TackleOutcome.Assisted ||
            reason == TackleReason.WrapHeld ||
            (!isDowning && t < 0.35f));
        bool isBigHit = !isWrap && (t >= 0.65f || (isSack && t >= 0.45f));

        if (isWrap)
        {
            return new ContactImpactAudio(
                Cue: SoundCue.TackleWrap,
                Gain: Mathf.Lerp(isDowning ? 0.64f : 0.54f, isDowning ? 0.88f : 0.78f, t),
                Pitch: Mathf.Lerp(0.88f, 1.02f, t),
                WeakHaptic: Mathf.Lerp(isDowning ? 0.32f : 0.24f, isDowning ? 0.56f : 0.46f, t),
                StrongHaptic: Mathf.Lerp(isDowning ? 0.28f : 0.20f, isDowning ? 0.54f : 0.42f, t),
                HapticDurationSeconds: Mathf.Lerp(isDowning ? 0.11f : 0.08f, isDowning ? 0.17f : 0.13f, t));
        }

        if (isBigHit)
        {
            float sackBoost = isSack ? 0.04f : 0f;
            return new ContactImpactAudio(
                Cue: SoundCue.BigHitImpact,
                Gain: Math.Clamp(Mathf.Lerp(0.86f, 1.14f, t) + sackBoost, 0.80f, 1.18f),
                Pitch: Mathf.Lerp(0.84f, 1.06f, t),
                WeakHaptic: Mathf.Lerp(0.56f, 0.86f, t),
                StrongHaptic: Mathf.Lerp(0.64f, 0.98f, t),
                HapticDurationSeconds: Mathf.Lerp(0.16f, 0.26f, t));
        }

        if (isDowning)
        {
            return new ContactImpactAudio(
                Cue: SoundCue.TackleImpact,
                Gain: Mathf.Lerp(0.76f, 1.06f, t),
                Pitch: Mathf.Lerp(0.88f, 1.08f, t),
                WeakHaptic: Mathf.Lerp(0.45f, 0.78f, t),
                StrongHaptic: Mathf.Lerp(0.50f, 0.90f, t),
                HapticDurationSeconds: Mathf.Lerp(0.14f, 0.23f, t));
        }

        return new ContactImpactAudio(
            Cue: SoundCue.TackleImpact,
            Gain: Mathf.Lerp(0.64f, 0.95f, t),
            Pitch: Mathf.Lerp(0.92f, 1.14f, t),
            WeakHaptic: Mathf.Lerp(0.32f, 0.65f, t),
            StrongHaptic: Mathf.Lerp(0.28f, 0.70f, t),
            HapticDurationSeconds: Mathf.Lerp(0.09f, 0.16f, t));
    }

    internal static ContactImpactAudio ResolveBlockImpact(float closingSpeedMetersPerSecond)
    {
        float t = ClosingIntensity(closingSpeedMetersPerSecond);
        return new ContactImpactAudio(
            Cue: SoundCue.BlockEngage,
            Gain: Mathf.Lerp(0.52f, 0.94f, t),
            Pitch: Mathf.Lerp(0.90f, 1.14f, t),
            WeakHaptic: Mathf.Lerp(0.22f, 0.56f, t),
            StrongHaptic: Mathf.Lerp(0.16f, 0.48f, t),
            HapticDurationSeconds: Mathf.Lerp(0.055f, 0.115f, t));
    }

    private static float ResolveEngagementClosingSpeed(
        MatchSnapshot previous, MatchSnapshot current, PlayerId actor, float fallbackSpeed)
    {
        foreach (EngagementSnapshot engagement in current.Contact?.Engagements ?? Array.Empty<EngagementSnapshot>())
        {
            if (engagement.Blocker != actor && engagement.Defender != actor)
            {
                continue;
            }

            PlayerSnapshot? blocker = FindPlayer(previous, engagement.Blocker) ?? FindPlayer(current, engagement.Blocker);
            PlayerSnapshot? defender = FindPlayer(previous, engagement.Defender) ?? FindPlayer(current, engagement.Defender);
            if (blocker is null || defender is null)
            {
                break;
            }

            System.Numerics.Vector3 delta = defender.PositionMeters - blocker.PositionMeters;
            float distSq = delta.X * delta.X + delta.Y * delta.Y;
            if (distSq <= 1e-5f)
            {
                System.Numerics.Vector3 rel = blocker.VelocityMetersPerSecond - defender.VelocityMetersPerSecond;
                return MathF.Sqrt(rel.X * rel.X + rel.Y * rel.Y);
            }

            float invDist = 1f / MathF.Sqrt(distSq);
            float nx = delta.X * invDist;
            float ny = delta.Y * invDist;
            float closing = (blocker.VelocityMetersPerSecond.X - defender.VelocityMetersPerSecond.X) * nx +
                (blocker.VelocityMetersPerSecond.Y - defender.VelocityMetersPerSecond.Y) * ny;
            return MathF.Max(0f, closing);
        }

        return fallbackSpeed;
    }

    private static PlayerSnapshot? FindPlayer(MatchSnapshot snapshot, PlayerId playerId)
    {
        foreach (PlayerSnapshot player in snapshot.Players)
        {
            if (player.PlayerId == playerId)
            {
                return player;
            }
        }

        return null;
    }

    private static double NowSeconds() => Time.GetTicksMsec() * 0.001;

    private static PlayAudioSettings ClampSettings(PlayAudioSettings settings) => new(
        MasterVolume: float.IsFinite(settings.MasterVolume) ? Mathf.Clamp(settings.MasterVolume, 0f, 1f) : 0.85f,
        SfxVolume: float.IsFinite(settings.SfxVolume) ? Mathf.Clamp(settings.SfxVolume, 0f, 1f) : 0.90f,
        Muted: settings.Muted,
        HapticsEnabled: settings.HapticsEnabled,
        HapticsIntensity: float.IsFinite(settings.HapticsIntensity) ? Mathf.Clamp(settings.HapticsIntensity, 0f, 1f) : 0.80f);

    private void SynthesizeAllCues()
    {
        foreach (SoundCue cue in Enum.GetValues<SoundCue>())
        {
            _streams[cue] = SynthesizeCue(cue);
        }
    }

    internal static AudioStreamWav SynthesizeCueForCheck(SoundCue cue) => SynthesizeCue(cue);

    private static AudioStreamWav SynthesizeCue(SoundCue cue) => cue switch
    {
        SoundCue.SnapThump => BuildSnapThump(),
        SoundCue.ThrowWhoosh => BuildThrowWhoosh(),
        SoundCue.CatchPop => BuildCatchPop(),
        SoundCue.InterceptionSting => BuildInterceptionSting(),
        SoundCue.DropThud => BuildDropThud(),
        SoundCue.PassBreakupSwat => BuildPassBreakupSwat(),
        SoundCue.BlockEngage => BuildBlockEngage(),
        SoundCue.BlockShedRip => BuildBlockShedRip(),
        SoundCue.TackleImpact => BuildTackleImpact(),
        SoundCue.TackleWrap => BuildTackleWrap(),
        SoundCue.BigHitImpact => BuildBigHitImpact(),
        SoundCue.BrokenTackle => BuildBrokenTackle(),
        SoundCue.PadCrack => BuildPadCrack(),
        SoundCue.BodyFall => BuildBodyFall(),
        SoundCue.TurfSlide => BuildTurfSlide(),
        SoundCue.FumblePop => BuildFumblePop(),
        SoundCue.HandoffPat => BuildHandoffPat(),
        SoundCue.RefereeWhistle => BuildRefereeWhistle(),
        SoundCue.TurfFootstep => BuildTurfFootstep(),
        SoundCue.KickStrike => BuildKickStrike(),
        SoundCue.CrowdSwell => BuildCrowdSwell(),
        SoundCue.ThirdDownCrowdBuild => BuildThirdDownCrowdBuild(),
        SoundCue.UiSelect => BuildUiSelect(),
        SoundCue.UiTarget => BuildUiTarget(),
        SoundCue.UiSwitch => BuildUiSwitch(),
        _ => throw new ArgumentOutOfRangeException(nameof(cue))
    };

    private void UpdateCrowdBuildLevel()
    {
        if (_headless || _crowdBuildVoice is null)
        {
            return;
        }

        float linear = ComputeCrowdBuildGain(Settings, ThirdDownCrowdBuildActive, ThirdDownCrowdBuildIntensity);
        if (!ThirdDownCrowdBuildActive || Settings.Muted || linear <= 0.001f)
        {
            _crowdBuildVoice.Autoplay = false;
            if (_crowdBuildVoice.Playing)
            {
                _crowdBuildVoice.Stop();
            }

            return;
        }

        _crowdBuildVoice.VolumeDb = Mathf.LinearToDb(linear);
        _crowdBuildVoice.PitchScale = Mathf.Lerp(0.94f, 1.08f, ThirdDownCrowdBuildIntensity);
        if (!_crowdBuildVoice.Playing)
        {
            if (_crowdBuildVoice.IsInsideTree())
            {
                _crowdBuildVoice.Play();
            }
            else
            {
                _crowdBuildVoice.Autoplay = true;
            }
        }
    }

    private void UpdateCrowdAmbienceLevel()
    {
        if (_crowdAmbienceVoice is null)
        {
            return;
        }

        float linear = EffectiveSfxGain(0.11f);
        if (Settings.Muted || linear <= 0.001f)
        {
            _crowdAmbienceVoice.Stop();
            return;
        }

        _crowdAmbienceVoice.VolumeDb = Mathf.LinearToDb(linear);
        if (!_crowdAmbienceVoice.Playing)
        {
            // The constructor runs before the controller joins the scene tree; Play() would be refused there.
            if (_crowdAmbienceVoice.IsInsideTree())
            {
                _crowdAmbienceVoice.Play();
            }
            else
            {
                _crowdAmbienceVoice.Autoplay = true;
            }
        }
    }

    private static AudioStreamWav BuildSnapThump() => Synthesize(0.095f, 0x101u, static (float t, float dur, ref uint rng) =>
    {
        _ = dur;
        float env = MathF.Exp(-t * 36f) * SmoothAttack(t, 0.003f);
        float freq = Mathf.Lerp(118f, 52f, MathF.Min(1f, t / 0.055f));
        float body = MathF.Sin(Mathf.Tau * freq * t) * env * 0.78f;
        float slap = NextNoise(ref rng) * MathF.Exp(-t * 95f) * 0.42f;
        return body + slap;
    });

    private static AudioStreamWav BuildThrowWhoosh()
    {
        float lp = 0f;
        float hpPrev = 0f;
        return Synthesize(0.165f, 0x202u, (float t, float dur, ref uint rng) =>
        {
            float progress = t / dur;
            float env = MathF.Sin(Mathf.Pi * progress) * MathF.Exp(-progress * 1.4f);
            float raw = NextNoise(ref rng);
            lp += (raw - lp) * Mathf.Lerp(0.10f, 0.36f, progress);
            float band = lp - hpPrev * 0.55f;
            hpPrev = lp;
            float breath = MathF.Sin(Mathf.Tau * Mathf.Lerp(260f, 520f, progress) * t) * 0.14f;
            return (band * 1.35f + breath) * env;
        });
    }

    private static AudioStreamWav BuildCatchPop() => Synthesize(0.085f, 0x303u, static (float t, float dur, ref uint rng) =>
    {
        _ = dur;
        float env = MathF.Exp(-t * 48f) * SmoothAttack(t, 0.002f);
        float freq = Mathf.Lerp(275f, 130f, MathF.Min(1f, t / 0.045f));
        float pop = MathF.Sin(Mathf.Tau * freq * t) * env * 0.72f;
        float leather = NextNoise(ref rng) * MathF.Exp(-t * 140f) * 0.55f;
        return pop + leather;
    });

    private static AudioStreamWav BuildInterceptionSting() => Synthesize(0.26f, 0x404u, static (float t, float dur, ref uint rng) =>
    {
        _ = dur;
        float snap = NextNoise(ref rng) * MathF.Exp(-t * 120f) * 0.35f;
        float env = SmoothAttack(t, 0.008f) * MathF.Exp(-t * 8.5f);
        float note = t < 0.085f
            ? MathF.Sin(Mathf.Tau * 440f * t) * 0.55f + MathF.Sin(Mathf.Tau * 523.25f * t) * 0.35f
            : MathF.Sin(Mathf.Tau * 349.23f * t) * 0.55f + MathF.Sin(Mathf.Tau * 523.25f * t) * 0.30f;
        return snap + note * env * 0.75f;
    });

    private static AudioStreamWav BuildDropThud()
    {
        float lp = 0f;
        return Synthesize(0.115f, 0x505u, (float t, float dur, ref uint rng) =>
        {
            _ = dur;
            float env = MathF.Exp(-t * 30f) * SmoothAttack(t, 0.003f);
            float freq = Mathf.Lerp(155f, 70f, MathF.Min(1f, t / 0.07f));
            float raw = NextNoise(ref rng);
            lp += (raw - lp) * 0.16f;
            return (MathF.Sin(Mathf.Tau * freq * t) * 0.65f + lp * 0.45f) * env;
        });
    }

    private static AudioStreamWav BuildPassBreakupSwat()
    {
        float prev = 0f;
        return Synthesize(0.09f, 0x606u, (float t, float dur, ref uint rng) =>
        {
            _ = dur;
            float raw = NextNoise(ref rng);
            float hp = raw - prev * 0.75f;
            prev = raw;
            float crack = hp * MathF.Exp(-t * 85f) * 0.65f;
            float snap = MathF.Sin(Mathf.Tau * Mathf.Lerp(680f, 260f, MathF.Min(1f, t / 0.04f)) * t)
                * MathF.Exp(-t * 55f) * 0.48f;
            return crack + snap;
        });
    }

    private static AudioStreamWav BuildBlockEngage()
    {
        float lp = 0f;
        return Synthesize(0.105f, 0x707u, (float t, float dur, ref uint rng) =>
        {
            _ = dur;
            float env = MathF.Exp(-t * 32f) * SmoothAttack(t, 0.002f);
            float freq = Mathf.Lerp(148f, 66f, MathF.Min(1f, t / 0.06f));
            float raw = NextNoise(ref rng);
            lp += (raw - lp) * 0.28f;
            float pad = MathF.Sin(Mathf.Tau * freq * t) * 0.72f + lp * 0.55f;
            return pad * env;
        });
    }

    private static AudioStreamWav BuildBlockShedRip()
    {
        float lp = 0f;
        float prev = 0f;
        return Synthesize(0.115f, 0x808u, (float t, float dur, ref uint rng) =>
        {
            float progress = t / dur;
            float env = SmoothAttack(t, 0.006f) * MathF.Exp(-t * 24f);
            float raw = NextNoise(ref rng);
            lp += (raw - lp) * Mathf.Lerp(0.18f, 0.55f, progress);
            float rip = (lp - prev * 0.6f) * 0.85f;
            prev = lp;
            float punch = MathF.Sin(Mathf.Tau * Mathf.Lerp(190f, 340f, progress) * t) * 0.35f;
            return (rip + punch) * env;
        });
    }

    private static AudioStreamWav BuildTackleImpact()
    {
        float lp = 0f;
        return Synthesize(0.185f, 0x909u, (float t, float dur, ref uint rng) =>
        {
            _ = dur;
            float subEnv = MathF.Exp(-t * 20f) * SmoothAttack(t, 0.002f);
            float subFreq = Mathf.Lerp(98f, 38f, MathF.Min(1f, t / 0.09f));
            float sub = MathF.Sin(Mathf.Tau * subFreq * t) * subEnv * 0.88f;
            float raw = NextNoise(ref rng);
            lp += (raw - lp) * 0.32f;
            float crunch = lp * MathF.Exp(-t * 36f) * 0.62f;
            float crack = raw * MathF.Exp(-t * 145f) * 0.38f;
            return sub + crunch + crack;
        });
    }

    private static AudioStreamWav BuildTackleWrap()
    {
        float lp = 0f;
        return Synthesize(0.145f, 0x91Au, (float t, float dur, ref uint rng) =>
        {
            _ = dur;
            float env = MathF.Exp(-t * 24f) * SmoothAttack(t, 0.006f);
            float subFreq = Mathf.Lerp(112f, 52f, MathF.Min(1f, t / 0.075f));
            float body = MathF.Sin(Mathf.Tau * subFreq * t) * env * 0.66f;
            float raw = NextNoise(ref rng);
            lp += (raw - lp) * 0.18f;
            float fabric = lp * MathF.Exp(-t * 28f) * 0.48f;
            return body + fabric;
        });
    }

    private static AudioStreamWav BuildBigHitImpact()
    {
        float lp = 0f;
        return Synthesize(0.24f, 0x92Bu, (float t, float dur, ref uint rng) =>
        {
            _ = dur;
            float subEnv = MathF.Exp(-t * 14.5f) * SmoothAttack(t, 0.0015f);
            float subFreq = Mathf.Lerp(116f, 30f, MathF.Min(1f, t / 0.11f));
            float sub = MathF.Sin(Mathf.Tau * subFreq * t) * subEnv * 1.02f;
            float raw = NextNoise(ref rng);
            lp += (raw - lp) * 0.40f;
            float crunch = lp * MathF.Exp(-t * 28f) * 0.74f;
            float crack = raw * MathF.Exp(-t * 110f) * 0.54f;
            return sub + crunch + crack;
        });
    }

    private static AudioStreamWav BuildBrokenTackle()
    {
        float lp = 0f;
        return Synthesize(0.13f, 0xA0Au, (float t, float dur, ref uint rng) =>
        {
            float progress = t / dur;
            float env = SmoothAttack(t, 0.004f) * MathF.Exp(-t * 22f);
            float raw = NextNoise(ref rng);
            lp += (raw - lp) * 0.34f;
            float surge = MathF.Sin(Mathf.Tau * Mathf.Lerp(160f, 320f, progress) * t) * 0.52f;
            return (surge + lp * 0.55f) * env;
        });
    }

    private static AudioStreamWav BuildPadCrack()
    {
        float lp = 0f;
        return Synthesize(0.095f, 0xA1Bu, (float t, float dur, ref uint rng) =>
        {
            _ = dur;
            float raw = NextNoise(ref rng);
            lp += (raw - lp) * 0.52f;
            float shell = MathF.Sin(Mathf.Tau * Mathf.Lerp(610f, 330f, MathF.Min(1f, t / 0.03f)) * t) * MathF.Exp(-t * 78f) * 0.42f;
            return shell + (raw - lp) * MathF.Exp(-t * 150f) * 0.50f + lp * MathF.Exp(-t * 58f) * 0.44f;
        });
    }

    private static AudioStreamWav BuildBodyFall()
    {
        float lp = 0f;
        return Synthesize(0.21f, 0xA2Cu, (float t, float dur, ref uint rng) =>
        {
            _ = dur;
            float env = MathF.Exp(-t * 21f) * SmoothAttack(t, 0.004f);
            float raw = NextNoise(ref rng);
            lp += (raw - lp) * 0.12f;
            float thud = MathF.Sin(Mathf.Tau * Mathf.Lerp(82f, 40f, MathF.Min(1f, t / 0.08f)) * t) * 0.80f;
            return thud * env + lp * MathF.Exp(-t * 15f) * 0.60f;
        });
    }

    private static AudioStreamWav BuildTurfSlide()
    {
        float lp = 0f;
        float slow = 0f;
        return Synthesize(0.34f, 0xA3Du, (float t, float dur, ref uint rng) =>
        {
            float raw = NextNoise(ref rng);
            lp += (raw - lp) * 0.42f;
            slow += (raw - slow) * 0.05f;
            return (lp - slow) * SmoothAttack(t, 0.03f) * MathF.Pow(MathF.Max(0f, 1f - t / dur), 1.6f) * 0.62f;
        });
    }

    private static AudioStreamWav BuildFumblePop() => Synthesize(0.155f, 0xB0Bu, static (float t, float dur, ref uint rng) =>
    {
        _ = dur;
        float first = MathF.Sin(Mathf.Tau * Mathf.Lerp(380f, 170f, MathF.Min(1f, t / 0.045f)) * t)
            * MathF.Exp(-t * 52f) * 0.72f;
        float firstSnap = NextNoise(ref rng) * MathF.Exp(-t * 130f) * 0.45f;
        float t2 = t - 0.055f;
        float second = t2 > 0f
            ? MathF.Sin(Mathf.Tau * Mathf.Lerp(260f, 120f, MathF.Min(1f, t2 / 0.04f)) * t2)
                * MathF.Exp(-t2 * 45f) * 0.52f
            : 0f;
        return first + firstSnap + second;
    });

    private static AudioStreamWav BuildHandoffPat()
    {
        float lp = 0f;
        return Synthesize(0.075f, 0xC0Cu, (float t, float dur, ref uint rng) =>
        {
            _ = dur;
            float env = MathF.Exp(-t * 54f) * SmoothAttack(t, 0.003f);
            float freq = Mathf.Lerp(215f, 112f, MathF.Min(1f, t / 0.04f));
            float raw = NextNoise(ref rng);
            lp += (raw - lp) * 0.22f;
            return (MathF.Sin(Mathf.Tau * freq * t) * 0.68f + lp * 0.35f) * env;
        });
    }

    private static AudioStreamWav BuildRefereeWhistle() => Synthesize(0.42f, 0xD0Du, static (float t, float dur, ref uint rng) =>
    {
        float attack = SmoothAttack(t, 0.018f);
        float release = t > dur - 0.09f ? MathF.Max(0f, (dur - t) / 0.09f) : 1f;
        float trill = 0.62f + 0.38f * MathF.Sin(Mathf.Tau * 34f * t);
        float carrier = MathF.Sin(Mathf.Tau * 2780f * t) * 0.52f + MathF.Sin(Mathf.Tau * 2960f * t) * 0.42f;
        float air = NextNoise(ref rng) * 0.08f;
        return (carrier * trill + air) * attack * release * 0.65f;
    });

    private static AudioStreamWav BuildTurfFootstep()
    {
        float lp = 0f;
        return Synthesize(0.062f, 0xE0Eu, (float t, float dur, ref uint rng) =>
        {
            _ = dur;
            float env = MathF.Exp(-t * 62f) * SmoothAttack(t, 0.002f);
            float raw = NextNoise(ref rng);
            lp += (raw - lp) * 0.30f;
            float thud = MathF.Sin(Mathf.Tau * Mathf.Lerp(135f, 65f, MathF.Min(1f, t / 0.035f)) * t) * 0.42f;
            return (lp * 0.72f + thud) * env;
        });
    }

    private static AudioStreamWav BuildKickStrike()
    {
        float lp = 0f;
        return Synthesize(0.165f, 0xE1Fu, (float t, float dur, ref uint rng) =>
        {
            _ = dur;
            float env = SmoothAttack(t, 0.003f) * MathF.Exp(-t * 26f);
            float freq = Mathf.Lerp(148f, 44f, MathF.Min(1f, t / 0.075f));
            float thump = MathF.Sin(Mathf.Tau * freq * t) * 0.88f;
            float raw = NextNoise(ref rng);
            lp += (raw - lp) * 0.24f;
            float leather = lp * MathF.Exp(-t * 58f) * 0.58f;
            return (thump + leather) * env;
        });
    }

    private static AudioStreamWav BuildCrowdSwell()
    {
        float lp1 = 0f;
        float lp2 = 0f;
        float hp = 0f;
        return Synthesize(2.35f, 0xC40u, (float t, float dur, ref uint rng) =>
        {
            float rise = SmoothAttack(t, 0.22f);
            float sustain = t < 0.65f ? 1f : MathF.Exp(-(t - 0.65f) * 1.65f);
            float tail = t > dur - 0.25f ? MathF.Max(0f, (dur - t) / 0.25f) : 1f;
            float raw = NextNoise(ref rng);
            lp1 += (raw - lp1) * 0.14f;
            lp2 += (lp1 - lp2) * 0.08f;
            hp += (lp1 - hp) * 0.015f;
            float cheer = (lp1 - hp) * 1.15f + lp2 * 0.75f;
            float shimmer = 0.88f + 0.12f * MathF.Sin(Mathf.Tau * 3.1f * t);
            return cheer * rise * sustain * tail * shimmer * 0.85f;
        });
    }

    private static AudioStreamWav BuildCrowdAmbience()
    {
        const float duration = 4.0f;
        float lp1 = 0f;
        float lp2 = 0f;
        AudioStreamWav stream = Synthesize(duration, 0xC41u, (float t, float dur, ref uint rng) =>
        {
            float raw = NextNoise(ref rng);
            lp1 += (raw - lp1) * 0.09f;
            lp2 += (lp1 - lp2) * 0.045f;
            // Gentle crossfade window near boundaries so the seamless loop never clicks.
            float edge = MathF.Min(t / 0.12f, (dur - t) / 0.12f);
            float loopEnv = edge < 1f ? 0.85f + 0.15f * MathF.Max(0f, edge) : 1f;
            float swell = 0.88f + 0.12f * MathF.Sin(Mathf.Tau * t / dur);
            return (lp1 * 0.55f + lp2 * 0.65f) * loopEnv * swell * 0.65f;
        });
        stream.LoopMode = AudioStreamWav.LoopModeEnum.Forward;
        stream.LoopBegin = 0;
        stream.LoopEnd = stream.Data.Length / 2;
        return stream;
    }

    private static AudioStreamWav BuildThirdDownCrowdBuild()
    {
        const float duration = 3.0f;
        float lp1 = 0f;
        float lp2 = 0f;
        float hp = 0f;
        AudioStreamWav stream = Synthesize(duration, 0xC42u, (float t, float dur, ref uint rng) =>
        {
            float raw = NextNoise(ref rng);
            lp1 += (raw - lp1) * 0.16f;
            lp2 += (lp1 - lp2) * 0.06f;
            hp += (lp1 - hp) * 0.018f;
            float roar = (lp1 - hp) * 0.95f + lp2 * 0.85f;
            // Subtle rhythmic stadium tension pulse and low-end bowl rumble.
            float pulse = 0.82f + 0.18f * MathF.Sin(Mathf.Tau * 2.0f * t);
            float rumble = MathF.Sin(Mathf.Tau * 58f * t) * 0.14f;
            float edge = MathF.Min(t / 0.14f, (dur - t) / 0.14f);
            float loopEnv = edge < 1f ? 0.85f + 0.15f * MathF.Max(0f, edge) : 1f;
            return (roar * pulse + rumble) * loopEnv * 0.78f;
        });
        stream.LoopMode = AudioStreamWav.LoopModeEnum.Forward;
        stream.LoopBegin = 0;
        stream.LoopEnd = stream.Data.Length / 2;
        return stream;
    }

    private static AudioStreamWav BuildUiSelect() => Synthesize(0.065f, 0xF01u, static (float t, float dur, ref uint rng) =>
    {
        _ = dur;
        _ = rng;
        float env = SmoothAttack(t, 0.003f) * MathF.Exp(-t * 48f);
        float freq = t < 0.022f ? 660f : 880f;
        return MathF.Sin(Mathf.Tau * freq * t) * env * 0.60f;
    });

    private static AudioStreamWav BuildUiTarget() => Synthesize(0.052f, 0xF02u, static (float t, float dur, ref uint rng) =>
    {
        _ = dur;
        _ = rng;
        float env = SmoothAttack(t, 0.002f) * MathF.Exp(-t * 64f);
        return (MathF.Sin(Mathf.Tau * 920f * t) * 0.55f + MathF.Sin(Mathf.Tau * 1380f * t) * 0.20f) * env;
    });

    private static AudioStreamWav BuildUiSwitch() => Synthesize(0.060f, 0xF03u, static (float t, float dur, ref uint rng) =>
    {
        _ = dur;
        _ = rng;
        float env = SmoothAttack(t, 0.002f) * MathF.Exp(-t * 52f);
        float freq = t < 0.020f ? 520f : 740f;
        return MathF.Sin(Mathf.Tau * freq * t) * env * 0.58f;
    });

    private delegate float SampleGenerator(float timeSeconds, float durationSeconds, ref uint rng);

    private static AudioStreamWav Synthesize(float durationSeconds, uint seed, SampleGenerator generator)
    {
        int sampleCount = Math.Max(1, (int)MathF.Round(durationSeconds * SampleRate));
        byte[] pcm = new byte[sampleCount * 2];
        uint rng = seed == 0 ? 0x6D2B79F5u : seed;

        for (int index = 0; index < sampleCount; index++)
        {
            float t = index / (float)SampleRate;
            float sample = generator(t, durationSeconds, ref rng);
            float shaped = MathF.Tanh(sample * 1.15f);
            short quantized = (short)Math.Clamp((int)MathF.Round(shaped * 30000f), short.MinValue, short.MaxValue);
            int byteIndex = index * 2;
            pcm[byteIndex] = (byte)(quantized & 0xFF);
            pcm[byteIndex + 1] = (byte)((quantized >> 8) & 0xFF);
        }

        return new AudioStreamWav
        {
            Data = pcm,
            Format = AudioStreamWav.FormatEnum.Format16Bits,
            MixRate = SampleRate,
            Stereo = false
        };
    }

    private static float SmoothAttack(float timeSeconds, float attackSeconds) =>
        attackSeconds <= 0f ? 1f : MathF.Min(1f, timeSeconds / attackSeconds);

    private static float NextNoise(ref uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return (state & 0x00FFFFFFu) / 8388608.0f - 1.0f;
    }
}

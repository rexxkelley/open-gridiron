// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OpenGridiron.Contracts;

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

    private enum SoundCue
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
        BrokenTackle,
        FumblePop,
        HandoffPat,
        RefereeWhistle,
        TurfFootstep,
        KickStrike,
        CrowdSwell,
        UiSelect,
        UiTarget,
        UiSwitch
    }

    private readonly bool _headless;
    private readonly AudioStreamPlayer[] _sfxVoices = [];
    private readonly AudioStreamPlayer? _whistleVoice;
    private readonly AudioStreamPlayer? _footstepVoice;
    private readonly AudioStreamPlayer? _crowdAmbienceVoice;
    private readonly AudioStreamPlayer? _crowdSwellVoice;
    private readonly Dictionary<SoundCue, AudioStreamWav> _streams = [];
    private readonly Dictionary<SoundCue, double> _lastPlayedSeconds = [];
    private int _nextVoiceIndex;
    private double _footstepTimer;
    private bool _leftFoot;

    public PlayAudio(Node parent, PlayAudioSettings? settings = null, bool enableCrowdAmbience = false)
    {
        ArgumentNullException.ThrowIfNull(parent);
        Settings = ClampSettings(settings ?? new PlayAudioSettings());
        bool movieCapture = OS.HasFeature("movie");
        _headless = DisplayServer.GetName().Equals("headless", StringComparison.OrdinalIgnoreCase) ||
            (!movieCapture && AudioServer.GetDriverName().Equals("Dummy", StringComparison.OrdinalIgnoreCase));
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
        }
    }

    public bool ToggleMute()
    {
        ApplySettings(Settings with { Muted = !Settings.Muted });
        return Settings.Muted;
    }

    public void OnSnap()
    {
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
        if (_headless)
        {
            return;
        }

        PlayWhistle();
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
        if (_headless || result.Events.Count == 0)
        {
            return;
        }

        MatchSnapshot current = result.Snapshot;
        float closingSpeed = current.Contact?.Diagnostics?.LastClosingSpeedMetersPerSecond ?? 5.0f;
        PassStyle passStyle = current.Passing?.Diagnostics.Style ?? previous.Passing?.Diagnostics.Style ?? PassStyle.Touch;

        foreach (SimulationEvent fact in result.Events)
        {
            switch (fact.Kind)
            {
                case SimulationEventKind.SnapStarted:
                    PlayCue(SoundCue.SnapThump, gain: 0.90f, pitch: 1.0f, cooldownSeconds: 0.08);
                    Vibrate(weak: 0.24f, strong: 0.14f, durationSeconds: 0.07f);
                    break;

                case SimulationEventKind.PassReleased:
                    {
                        (float gain, float pitch) = passStyle switch
                        {
                            PassStyle.Bullet => (1.02f, 1.22f),
                            PassStyle.Lob => (0.76f, 0.82f),
                            _ => (0.88f, 1.00f)
                        };
                        PlayCue(SoundCue.ThrowWhoosh, gain, pitch, cooldownSeconds: 0.06);
                        Vibrate(weak: 0.26f, strong: 0.10f, durationSeconds: 0.065f);
                        break;
                    }

                case SimulationEventKind.CatchCompleted:
                    PlayCue(SoundCue.CatchPop, gain: 0.92f, pitch: 1.0f, cooldownSeconds: 0.05);
                    Vibrate(weak: 0.30f, strong: 0.16f, durationSeconds: 0.08f);
                    break;

                case SimulationEventKind.Interception:
                    PlayCue(SoundCue.InterceptionSting, gain: 0.95f, pitch: 1.0f, cooldownSeconds: 0.10);
                    Vibrate(weak: 0.45f, strong: 0.40f, durationSeconds: 0.15f);
                    break;

                case SimulationEventKind.CatchFailed:
                    PlayCue(SoundCue.DropThud, gain: 0.82f, pitch: 1.0f, cooldownSeconds: 0.06);
                    break;

                case SimulationEventKind.PassDefended:
                    PlayCue(SoundCue.PassBreakupSwat, gain: 0.90f, pitch: 1.0f, cooldownSeconds: 0.05);
                    Vibrate(weak: 0.34f, strong: 0.18f, durationSeconds: 0.07f);
                    break;

                case SimulationEventKind.ContactEngaged:
                    PlayCue(SoundCue.BlockEngage, gain: 0.72f, pitch: 1.0f, cooldownSeconds: 0.055);
                    if (InvolvesFocus(current, fact.PlayerId, focusPlayer))
                    {
                        Vibrate(weak: 0.38f, strong: 0.26f, durationSeconds: 0.075f);
                    }

                    break;

                case SimulationEventKind.BlockShed:
                    PlayCue(SoundCue.BlockShedRip, gain: 0.84f, pitch: 1.0f, cooldownSeconds: 0.06);
                    if (fact.PlayerId == focusPlayer || InvolvesFocus(previous, fact.PlayerId, focusPlayer))
                    {
                        Vibrate(weak: 0.42f, strong: 0.22f, durationSeconds: 0.08f);
                    }

                    break;

                case SimulationEventKind.TackleAttempted:
                    {
                        float t = ClosingIntensity(closingSpeed);
                        PlayCue(SoundCue.TackleImpact, gain: Mathf.Lerp(0.62f, 0.95f, t),
                            pitch: Mathf.Lerp(0.92f, 1.14f, t), cooldownSeconds: 0.065);
                        if (fact.PlayerId == focusPlayer || current.Passing?.Ball.Owner == focusPlayer)
                        {
                            Vibrate(weak: Mathf.Lerp(0.32f, 0.65f, t), strong: Mathf.Lerp(0.28f, 0.70f, t),
                                durationSeconds: Mathf.Lerp(0.09f, 0.16f, t));
                        }

                        break;
                    }

                case SimulationEventKind.CarrierDowned:
                case SimulationEventKind.QuarterbackSacked:
                    {
                        float t = ClosingIntensity(closingSpeed);
                        PlayCue(SoundCue.TackleImpact, gain: Mathf.Lerp(0.76f, 1.08f, t),
                            pitch: Mathf.Lerp(0.86f, 1.08f, t), cooldownSeconds: 0.065);
                        Vibrate(weak: Mathf.Lerp(0.45f, 0.80f, t), strong: Mathf.Lerp(0.50f, 0.95f, t),
                            durationSeconds: Mathf.Lerp(0.14f, 0.24f, t));
                        break;
                    }

                case SimulationEventKind.TackleBroken:
                    {
                        float t = ClosingIntensity(closingSpeed);
                        PlayCue(SoundCue.BrokenTackle, gain: 0.92f, pitch: Mathf.Lerp(0.95f, 1.08f, t),
                            cooldownSeconds: 0.07);
                        Vibrate(weak: 0.55f, strong: Mathf.Lerp(0.45f, 0.78f, t), durationSeconds: 0.14f);
                        break;
                    }

                case SimulationEventKind.FumbleForced:
                    PlayCue(SoundCue.FumblePop, gain: 1.00f, pitch: 1.0f, cooldownSeconds: 0.08);
                    Vibrate(weak: 0.70f, strong: 0.85f, durationSeconds: 0.20f);
                    break;

                case SimulationEventKind.HandoffCompleted:
                    PlayCue(SoundCue.HandoffPat, gain: 0.82f, pitch: 1.0f, cooldownSeconds: 0.06);
                    Vibrate(weak: 0.22f, strong: 0.12f, durationSeconds: 0.06f);
                    break;

                case SimulationEventKind.PracticeRepEnded:
                    PlayWhistle();
                    Vibrate(weak: 0.18f, strong: 0.08f, durationSeconds: 0.11f);
                    break;

                default:
                    break;
            }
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
        _footstepTimer = 0;

        Godot.Collections.Array<int> pads = Input.GetConnectedJoypads();
        if (pads.Count > 0)
        {
            Input.StopJoyVibration(pads[0]);
        }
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

    private static float ClosingIntensity(float closingSpeedMetersPerSecond) =>
        float.IsFinite(closingSpeedMetersPerSecond)
            ? Mathf.Clamp((closingSpeedMetersPerSecond - 2.0f) / 9.0f, 0f, 1f)
            : 0.4f;

    private static double NowSeconds() => Time.GetTicksMsec() * 0.001;

    private static PlayAudioSettings ClampSettings(PlayAudioSettings settings) => new(
        MasterVolume: float.IsFinite(settings.MasterVolume) ? Mathf.Clamp(settings.MasterVolume, 0f, 1f) : 0.85f,
        SfxVolume: float.IsFinite(settings.SfxVolume) ? Mathf.Clamp(settings.SfxVolume, 0f, 1f) : 0.90f,
        Muted: settings.Muted,
        HapticsEnabled: settings.HapticsEnabled,
        HapticsIntensity: float.IsFinite(settings.HapticsIntensity) ? Mathf.Clamp(settings.HapticsIntensity, 0f, 1f) : 0.80f);

    private void SynthesizeAllCues()
    {
        _streams[SoundCue.SnapThump] = BuildSnapThump();
        _streams[SoundCue.ThrowWhoosh] = BuildThrowWhoosh();
        _streams[SoundCue.CatchPop] = BuildCatchPop();
        _streams[SoundCue.InterceptionSting] = BuildInterceptionSting();
        _streams[SoundCue.DropThud] = BuildDropThud();
        _streams[SoundCue.PassBreakupSwat] = BuildPassBreakupSwat();
        _streams[SoundCue.BlockEngage] = BuildBlockEngage();
        _streams[SoundCue.BlockShedRip] = BuildBlockShedRip();
        _streams[SoundCue.TackleImpact] = BuildTackleImpact();
        _streams[SoundCue.BrokenTackle] = BuildBrokenTackle();
        _streams[SoundCue.FumblePop] = BuildFumblePop();
        _streams[SoundCue.HandoffPat] = BuildHandoffPat();
        _streams[SoundCue.RefereeWhistle] = BuildRefereeWhistle();
        _streams[SoundCue.TurfFootstep] = BuildTurfFootstep();
        _streams[SoundCue.KickStrike] = BuildKickStrike();
        _streams[SoundCue.CrowdSwell] = BuildCrowdSwell();
        _streams[SoundCue.UiSelect] = BuildUiSelect();
        _streams[SoundCue.UiTarget] = BuildUiTarget();
        _streams[SoundCue.UiSwitch] = BuildUiSwitch();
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

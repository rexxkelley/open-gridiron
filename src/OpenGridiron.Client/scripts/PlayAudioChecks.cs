// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Immutable;
using System.Globalization;
using Godot;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Rules;
using FieldPoint = System.Numerics.Vector3;
using FieldQuat = System.Numerics.Quaternion;

namespace OpenGridiron.Client;

/// <summary>
/// Headless verification routine for GF-23 event audio: dead-ball whistle coverage, contact-strength-scaled
/// tackle and block impacts, 3rd/4th-down home-defense crowd build, replay/tick deduplication, deterministic
/// procedural PCM, and headless silence (with Movie Maker capture preserved).
/// </summary>
internal static class PlayAudioChecks
{
    public static void Run(Node parent)
    {
        ArgumentNullException.ThrowIfNull(parent);

        CheckHeadlessAndMovieMaker(parent);
        CheckProceduralPcmDeterminism();
        CheckDeadBallWhistlesAndDeduplication(parent);
        CheckContactStrengthScaling(parent);
        CheckThirdDownCrowdBuild(parent);

        GD.Print("OPENGRIDIRON_PLAY_AUDIO_OK");
    }

    private static void CheckHeadlessAndMovieMaker(Node parent)
    {
        Require(PlayAudio.ResolveHeadless("headless", "WASAPI", movieCapture: false),
            "Headless display driver must stay silent.");
        Require(PlayAudio.ResolveHeadless("headless", "Dummy", movieCapture: true),
            "Headless display driver must remain silent even if movie feature is reported.");
        Require(PlayAudio.ResolveHeadless("Windows", "Dummy", movieCapture: false),
            "Dummy audio driver outside Movie Maker must be treated as headless/silent.");
        Require(!PlayAudio.ResolveHeadless("Windows", "Dummy", movieCapture: true),
            "Movie Maker capture with Dummy audio driver must preserve audio capture.");
        Require(!PlayAudio.ResolveHeadless("Windows", "WASAPI", movieCapture: false),
            "Desktop display with real audio driver must not be headless.");

        int childrenBefore = parent.GetChildCount();
        var audio = new PlayAudio(parent, enableCrowdAmbience: true);
        Require(audio.IsHeadless, "PlayAudio must detect headless mode under --headless.");
        Require(parent.GetChildCount() == childrenBefore,
            "Headless PlayAudio must not attach AudioStreamPlayer nodes to the scene tree.");
        audio.OnThirdDownCrowdBuild(active: true, intensity: 0.9f);
        Require(audio.EffectiveCrowdBuildGain() == 0f,
            "Headless PlayAudio must report zero effective crowd build gain.");
    }

    private static void CheckProceduralPcmDeterminism()
    {
        foreach (PlayAudio.SoundCue cue in Enum.GetValues<PlayAudio.SoundCue>())
        {
            AudioStreamWav first = PlayAudio.SynthesizeCueForCheck(cue);
            AudioStreamWav second = PlayAudio.SynthesizeCueForCheck(cue);

            Require(first.Format == AudioStreamWav.FormatEnum.Format16Bits && !first.Stereo && first.MixRate == 22050,
                $"Cue {cue} must be 22,050 Hz 16-bit mono PCM.");
            Require(first.Data.Length >= 200 && first.Data.Length == second.Data.Length,
                $"Cue {cue} must synthesize a deterministic non-empty PCM buffer.");
            Require(first.Data.AsSpan().SequenceEqual(second.Data),
                $"Cue {cue} PCM bytes must be identical across repeated synthesis calls.");

            int peak = 0;
            for (int i = 0; i + 1 < first.Data.Length; i += 2)
            {
                short sample = (short)(first.Data[i] | (first.Data[i + 1] << 8));
                peak = Math.Max(peak, Math.Abs((int)sample));
            }

            Require(peak > 100, $"Cue {cue} must produce audible non-silent PCM (peak={peak}).");

            if (cue == PlayAudio.SoundCue.ThirdDownCrowdBuild)
            {
                Require(first.LoopMode == AudioStreamWav.LoopModeEnum.Forward &&
                    first.LoopEnd == first.Data.Length / 2,
                    "ThirdDownCrowdBuild must configure a seamless forward loop.");
            }
        }
    }

    private static void CheckDeadBallWhistlesAndDeduplication(Node parent)
    {
        var audio = new PlayAudio(parent);
        var log = new List<PlayAudio.DispatchedAudioCue>();
        audio.DispatchLogForCheck = log;

        var focus = new PlayerId(1);

        // 1. PracticeRepEnded -> single whistle.
        MatchSnapshot livePrev = Snapshot(matchId: 10, tick: 19, ballPhase: BallPhase.Possessed, owner: focus);
        MatchSnapshot ended = Snapshot(matchId: 10, tick: 20, ballPhase: BallPhase.Dead, owner: null,
            repState: ContactRepState.Ended);
        StepResult repEndStep = Step(ended, (SimulationEventKind.PracticeRepEnded, focus));
        audio.OnCommit(repEndStep, livePrev, focus);
        Require(CountCue(log, PlayAudio.SoundCue.RefereeWhistle) == 1,
            "PracticeRepEnded must fire exactly one whistle.");

        // Re-committing the exact same StepResult (replay / repeated tick) must not double-fire.
        audio.OnCommit(repEndStep, livePrev, focus);
        Require(CountCue(log, PlayAudio.SoundCue.RefereeWhistle) == 1,
            "Replaying the same committed step must not double-fire the whistle.");

        // Muting and unmuting must not clear replay deduplication.
        audio.ApplySettings(audio.Settings with { Muted = true });
        audio.ApplySettings(audio.Settings with { Muted = false });
        audio.OnCommit(repEndStep, livePrev, focus);
        Require(CountCue(log, PlayAudio.SoundCue.RefereeWhistle) == 1,
            "Mute/unmute must preserve committed event deduplication.");

        // 2. Sack + CarrierDowned + PracticeRepEnded on same tick -> 1 big-hit impact + 1 whistle.
        log.Clear();
        MatchSnapshot sackPrev = Snapshot(matchId: 11, tick: 29, ballPhase: BallPhase.Possessed, owner: focus);
        MatchSnapshot sackCurr = Snapshot(matchId: 11, tick: 30, ballPhase: BallPhase.Dead, owner: null,
            repState: ContactRepState.Ended, closingSpeed: 8.8f, tackleOutcome: TackleOutcome.Completed);
        StepResult sackStep = Step(sackCurr,
            (SimulationEventKind.CarrierDowned, focus),
            (SimulationEventKind.QuarterbackSacked, focus),
            (SimulationEventKind.PracticeRepEnded, focus));
        audio.OnCommit(sackStep, sackPrev, focus);
        Require(CountCue(log, PlayAudio.SoundCue.RefereeWhistle) == 1,
            "Sack + CarrierDowned + PracticeRepEnded on one tick must fire exactly one whistle.");
        Require(CountCue(log, PlayAudio.SoundCue.BigHitImpact) == 1,
            "High-speed sack must fire a single BigHitImpact without double-firing tackle audio.");
        audio.OnCommit(sackStep, sackPrev, focus);
        Require(log.Count == 2, "Replaying the sack step must dispatch zero additional cues.");

        // 3. CarrierDowned on tick 40 followed by PracticeRepEnded on tick 41 -> still 1 whistle for that play.
        log.Clear();
        MatchSnapshot t39 = Snapshot(matchId: 12, tick: 39, ballPhase: BallPhase.Possessed, owner: focus);
        MatchSnapshot t40 = Snapshot(matchId: 12, tick: 40, ballPhase: BallPhase.Possessed, owner: focus,
            closingSpeed: 6.2f, tackleOutcome: TackleOutcome.Completed);
        MatchSnapshot t41 = Snapshot(matchId: 12, tick: 41, ballPhase: BallPhase.Dead, owner: null,
            repState: ContactRepState.Ended);
        audio.OnCommit(Step(t40, (SimulationEventKind.CarrierDowned, focus)), t39, focus);
        audio.OnCommit(Step(t41, (SimulationEventKind.PracticeRepEnded, focus)), t40, focus);
        Require(CountCue(log, PlayAudio.SoundCue.RefereeWhistle) == 1,
            "CarrierDowned followed by PracticeRepEnded on the next tick must not double-blow the whistle.");

        // 4. BallOut -> 1 whistle.
        log.Clear();
        MatchSnapshot oobPrev = Snapshot(matchId: 13, tick: 14, ballPhase: BallPhase.Possessed, owner: focus);
        MatchSnapshot oobCurr = Snapshot(matchId: 13, tick: 15, ballPhase: BallPhase.Dead, owner: null,
            repState: ContactRepState.Ended);
        audio.OnCommit(Step(oobCurr, (SimulationEventKind.BallOut, focus)), oobPrev, focus);
        Require(CountCue(log, PlayAudio.SoundCue.RefereeWhistle) == 1,
            "BallOut must fire a dead-ball whistle.");

        // 5. Incomplete pass (BallGrounded with BallPhase.Dead) -> 1 whistle.
        log.Clear();
        MatchSnapshot incPrev = Snapshot(matchId: 14, tick: 24, ballPhase: BallPhase.InFlight, owner: null);
        MatchSnapshot incCurr = Snapshot(matchId: 14, tick: 25, ballPhase: BallPhase.Dead, owner: null,
            repState: ContactRepState.Ended);
        audio.OnCommit(Step(incCurr, (SimulationEventKind.BallGrounded, focus)), incPrev, focus);
        Require(CountCue(log, PlayAudio.SoundCue.RefereeWhistle) == 1,
            "Incomplete pass BallGrounded with BallPhase.Dead must fire a dead-ball whistle.");

        // 6. Live fumble bounce (BallGrounded with BallPhase.Loose) -> 0 whistles.
        log.Clear();
        MatchSnapshot fumPrev = Snapshot(matchId: 15, tick: 24, ballPhase: BallPhase.Loose, owner: null);
        MatchSnapshot fumCurr = Snapshot(matchId: 15, tick: 25, ballPhase: BallPhase.Loose, owner: null);
        audio.OnCommit(Step(fumCurr, (SimulationEventKind.BallGrounded, focus)), fumPrev, focus);
        Require(CountCue(log, PlayAudio.SoundCue.RefereeWhistle) == 0,
            "Live loose-ball BallGrounded must NOT blow a dead-ball whistle.");

        // 7. ResetPlayState allows a fresh rep with the same MatchId to fire cleanly.
        log.Clear();
        audio.ResetPlayState();
        audio.OnCommit(repEndStep, livePrev, focus);
        Require(CountCue(log, PlayAudio.SoundCue.RefereeWhistle) == 1,
            "ResetPlayState must allow a new rep to dispatch audio cleanly.");
    }

    private static void CheckContactStrengthScaling(Node parent)
    {
        float low = PlayAudio.ClosingIntensity(2.5f);
        float mid = PlayAudio.ClosingIntensity(6.5f);
        float high = PlayAudio.ClosingIntensity(10.5f);
        Require(low < mid && mid < high && low >= 0f && high <= 1f,
            string.Create(CultureInfo.InvariantCulture,
                $"ClosingIntensity must rise smoothly in [0,1] (got {low:F3}, {mid:F3}, {high:F3})."));

        PlayAudio.ContactImpactAudio wrap = PlayAudio.ResolveTackleImpact(
            3.2f, TackleOutcome.Wrapped, TackleReason.WrapHeld, isDowning: true, isSack: false);
        PlayAudio.ContactImpactAudio standard = PlayAudio.ResolveTackleImpact(
            6.0f, TackleOutcome.Completed, TackleReason.CarrierDowned, isDowning: true, isSack: false);
        PlayAudio.ContactImpactAudio bigHit = PlayAudio.ResolveTackleImpact(
            9.5f, TackleOutcome.Completed, TackleReason.CarrierDowned, isDowning: true, isSack: false);

        Require(wrap.Cue == PlayAudio.SoundCue.TackleWrap, "Wrap-up tackle must select TackleWrap cue.");
        Require(standard.Cue == PlayAudio.SoundCue.TackleImpact, "Mid-speed tackle must select TackleImpact cue.");
        Require(bigHit.Cue == PlayAudio.SoundCue.BigHitImpact, "High-speed tackle must select BigHitImpact cue.");
        Require(wrap.Gain < standard.Gain && standard.Gain < bigHit.Gain,
            "Tackle gain must scale monotonically from wrap-up to big hit.");
        Require(wrap.StrongHaptic < standard.StrongHaptic && standard.StrongHaptic < bigHit.StrongHaptic,
            "Tackle haptics must scale monotonically from wrap-up to big hit.");

        PlayAudio.ContactImpactAudio softBlock = PlayAudio.ResolveBlockImpact(2.5f);
        PlayAudio.ContactImpactAudio hardBlock = PlayAudio.ResolveBlockImpact(9.0f);
        Require(softBlock.Cue == PlayAudio.SoundCue.BlockEngage && hardBlock.Cue == PlayAudio.SoundCue.BlockEngage,
            "Block impacts must use BlockEngage cue.");
        Require(softBlock.Gain < hardBlock.Gain && softBlock.Pitch < hardBlock.Pitch &&
            softBlock.StrongHaptic < hardBlock.StrongHaptic,
            "Block impact gain, pitch, and haptics must scale with closing speed.");

        // End-to-end OnCommit check: ContactEngaged derives closing speed from committed player velocities.
        var audio = new PlayAudio(parent);
        var log = new List<PlayAudio.DispatchedAudioCue>();
        audio.DispatchLogForCheck = log;
        var blocker = new PlayerId(1);
        var defender = new PlayerId(2);

        MatchSnapshot slowPrev = BlockSnapshot(matchId: 20, tick: 9, blockerVelX: 1.5f, defenderVelX: -1.0f, engaged: false);
        MatchSnapshot slowCurr = BlockSnapshot(matchId: 20, tick: 10, blockerVelX: 1.5f, defenderVelX: -1.0f, engaged: true);
        audio.OnCommit(Step(slowCurr, (SimulationEventKind.ContactEngaged, blocker)), slowPrev, blocker);

        MatchSnapshot fastPrev = BlockSnapshot(matchId: 21, tick: 9, blockerVelX: 4.5f, defenderVelX: -5.0f, engaged: false);
        MatchSnapshot fastCurr = BlockSnapshot(matchId: 21, tick: 10, blockerVelX: 4.5f, defenderVelX: -5.0f, engaged: true);
        audio.OnCommit(Step(fastCurr, (SimulationEventKind.ContactEngaged, blocker)), fastPrev, blocker);

        Require(log.Count == 2 && log[0].Cue == PlayAudio.SoundCue.BlockEngage && log[1].Cue == PlayAudio.SoundCue.BlockEngage,
            "Both ContactEngaged commits must dispatch BlockEngage.");
        Require(log[0].Gain < log[1].Gain && log[0].Pitch < log[1].Pitch && log[0].StrongHaptic < log[1].StrongHaptic,
            "Higher closing-speed block engagement must produce stronger gain, pitch, and haptics.");
    }

    private static void CheckThirdDownCrowdBuild(Node parent)
    {
        ExhibitionSnapshot thirdDownHomeDef = ExhibitionSnap(
            ExhibitionPhase.PreSnap, TeamSide.Away, down: 3, yardsToGain: 8f, quarter: 2, neutralSite: false);
        ExhibitionSnapshot fourthDownLateClose = ExhibitionSnap(
            ExhibitionPhase.PreSnap, TeamSide.Away, down: 4, yardsToGain: 8f, quarter: 4, neutralSite: false);
        ExhibitionSnapshot firstDownHomeDef = ExhibitionSnap(
            ExhibitionPhase.PreSnap, TeamSide.Away, down: 1, yardsToGain: 10f, quarter: 4, neutralSite: false);
        ExhibitionSnapshot thirdDownHomeOff = ExhibitionSnap(
            ExhibitionPhase.PreSnap, TeamSide.Home, down: 3, yardsToGain: 8f, quarter: 4, neutralSite: false);
        ExhibitionSnapshot thirdDownNeutral = ExhibitionSnap(
            ExhibitionPhase.PreSnap, TeamSide.Away, down: 3, yardsToGain: 8f, quarter: 4, neutralSite: true);
        ExhibitionSnapshot thirdDownLive = ExhibitionSnap(
            ExhibitionPhase.LivePlay, TeamSide.Away, down: 3, yardsToGain: 8f, quarter: 4, neutralSite: false);

        (bool active3, float intensity3) = PlayAudio.ResolveThirdDownCrowdBuild(thirdDownHomeDef);
        (bool active4, float intensity4) = PlayAudio.ResolveThirdDownCrowdBuild(fourthDownLateClose);
        Require(active3 && intensity3 is >= 0.45f and <= 1f,
            "3rd-down pre-snap for home defense must activate crowd build.");
        Require(active4 && intensity4 > intensity3,
            "4th-down late close-game home defense must build stronger crowd intensity than early 3rd down.");
        Require(!PlayAudio.ResolveThirdDownCrowdBuild(firstDownHomeDef).Active,
            "1st down must not activate 3rd-down crowd build.");
        Require(!PlayAudio.ResolveThirdDownCrowdBuild(thirdDownHomeOff).Active,
            "Home offense on 3rd down must not activate home-defense crowd build.");
        Require(!PlayAudio.ResolveThirdDownCrowdBuild(thirdDownNeutral).Active,
            "Neutral site must not activate home-defense crowd build.");
        Require(!PlayAudio.ResolveThirdDownCrowdBuild(thirdDownLive).Active,
            "LivePlay after the snap must subside the 3rd-down crowd build.");

        // Volume and mute scaling.
        var fullSettings = new PlayAudioSettings(MasterVolume: 1f, SfxVolume: 1f, Muted: false);
        var halfSettings = new PlayAudioSettings(MasterVolume: 0.5f, SfxVolume: 0.5f, Muted: false);
        var mutedSettings = new PlayAudioSettings(MasterVolume: 1f, SfxVolume: 1f, Muted: true);
        float fullGain = PlayAudio.ComputeCrowdBuildGain(fullSettings, active: true, intensity: 0.8f);
        float halfGain = PlayAudio.ComputeCrowdBuildGain(halfSettings, active: true, intensity: 0.8f);
        float mutedGain = PlayAudio.ComputeCrowdBuildGain(mutedSettings, active: true, intensity: 0.8f);
        Require(fullGain > halfGain && halfGain > 0f && mutedGain == 0f,
            "Crowd build gain must scale with MasterVolume/SfxVolume and silence when Muted.");

        // Lifecycle: UpdatePreSnapCrowdBuild activates, OnSnap subsides.
        var audio = new PlayAudio(parent);
        audio.UpdatePreSnapCrowdBuild(thirdDownHomeDef);
        Require(audio.ThirdDownCrowdBuildActive && audio.ThirdDownCrowdBuildIntensity > 0f,
            "UpdatePreSnapCrowdBuild must activate crowd build on 3rd-down home defense.");
        audio.OnSnap();
        Require(!audio.ThirdDownCrowdBuildActive && audio.ThirdDownCrowdBuildIntensity == 0f,
            "OnSnap must subside the 3rd-down crowd build.");
    }

    private static int CountCue(List<PlayAudio.DispatchedAudioCue> log, PlayAudio.SoundCue cue)
    {
        int count = 0;
        for (int i = 0; i < log.Count; i++)
        {
            if (log[i].Cue == cue)
            {
                count++;
            }
        }

        return count;
    }

    private static StepResult Step(MatchSnapshot snapshot, params (SimulationEventKind Kind, PlayerId Player)[] events)
    {
        var list = new List<SimulationEvent>(events.Length);
        for (int i = 0; i < events.Length; i++)
        {
            list.Add(new SimulationEvent(snapshot.Tick, i, events[i].Kind, events[i].Player));
        }

        return new StepResult(snapshot, list, Array.Empty<CommandEnvelope>());
    }

    private static MatchSnapshot Snapshot(
        int matchId,
        long tick,
        BallPhase ballPhase,
        PlayerId? owner,
        ContactRepState repState = ContactRepState.Live,
        float closingSpeed = 5.0f,
        TackleOutcome tackleOutcome = TackleOutcome.None)
    {
        var p1 = new PlayerSnapshot(new EntityId(1), new PlayerId(1), new TeamId(1),
            new FieldPoint(0f, 0f, 0f), FieldPoint.Zero, 0.0);
        var p2 = new PlayerSnapshot(new EntityId(2), new PlayerId(2), new TeamId(2),
            new FieldPoint(2f, 0f, 0f), FieldPoint.Zero, 0.0);
        var ball = new BallSnapshot(new FootballId(1), ballPhase, owner,
            new FieldPoint(0f, 0f, 1f), FieldPoint.Zero, FieldQuat.Identity, FieldPoint.Zero);
        var passDiag = new PassDiagnostics(
            null, PassStyle.Touch, FieldPoint.Zero, FieldPoint.Zero, FieldPoint.Zero, FieldPoint.Zero,
            0f, 0f, 0f, PassOutcome.None, CatchReason.None, CatchKind.None);
        var passing = new PassingSnapshot(ball, new SimulationTick(0), passDiag);
        var contactDiag = new ContactDiagnostics(
            repState, null, tackleOutcome, TackleReason.None, closingSpeed,
            null, FumbleReason.None, null, null, ContestOutcome.None);
        var contact = new ContactSnapshot(Array.Empty<PlayerContactSnapshot>(), Array.Empty<EngagementSnapshot>())
        {
            Diagnostics = contactDiag
        };
        return new MatchSnapshot(new MatchId(matchId), new SimulationTick(tick), [p1, p2], passing, contact);
    }

    private static MatchSnapshot BlockSnapshot(int matchId, long tick, float blockerVelX, float defenderVelX, bool engaged)
    {
        var blocker = new PlayerSnapshot(new EntityId(1), new PlayerId(1), new TeamId(1),
            new FieldPoint(0f, 0f, 0f), new FieldPoint(blockerVelX, 0f, 0f), 0.0);
        var defender = new PlayerSnapshot(new EntityId(2), new PlayerId(2), new TeamId(2),
            new FieldPoint(1.2f, 0f, 0f), new FieldPoint(defenderVelX, 0f, 0f), Math.PI - 0.01);
        EngagementSnapshot[] engagements = engaged
            ? [new EngagementSnapshot(new PlayerId(1), new PlayerId(2), EngagementLeverage.Neutral, new SimulationTick(tick))]
            : [];
        var contact = new ContactSnapshot(Array.Empty<PlayerContactSnapshot>(), engagements);
        return new MatchSnapshot(new MatchId(matchId), new SimulationTick(tick), [blocker, defender], null, contact);
    }

    private static ExhibitionSnapshot ExhibitionSnap(
        ExhibitionPhase phase,
        TeamSide possession,
        int down,
        float yardsToGain,
        int quarter,
        bool neutralSite)
    {
        var config = new ExhibitionConfig(
            "home_team", "away_team", ControlMode.Ai, ControlMode.Ai, RulesetCatalog.Pro2025)
        {
            NeutralSite = neutralSite
        };
        var score = new ScoreState(14, 10, ImmutableArray.Create(7, 7, 0, 0), ImmutableArray.Create(7, 3, 0, 0), 3, 3);
        var clock = new GameClockState(quarter, IsOvertime: false, OvertimePeriod: 0, RemainingTicks: 3600,
            Running: false, TwoMinuteWarningTriggered: false, QuarterLengthTicks: 7200);
        var playClock = new PlayClockState(1200, Running: true, ResetSeconds: 40);
        var downDist = new DownDistanceState(down, yardsToGain, 35f, 35f + yardsToGain,
            IsGoalToGo: false, AttackSign: 1, IsTryAttempt: false, IsKickoff: false);
        return new ExhibitionSnapshot(
            new MatchId(100), new SimulationTick(100), phase, config, possession, KickingTeam: null,
            score, clock, playClock, downDist, ActivePlaySnapshot: null,
            SelectedOffensePlayId: null, SelectedDefensePlayId: null,
            PendingPenalties: ImmutableArray<PenaltyFlag>.Empty, LastRuling: null,
            PlayNumber: 12, DriveNumber: 3, Winner: null, IsTie: false, StateHash: "check");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException($"PlayAudioChecks failed: {message}");
        }
    }
}

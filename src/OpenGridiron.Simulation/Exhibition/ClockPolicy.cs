// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Exhibition;

/// <summary>Discrete administrative reasons that reset or stop the game and play clocks.</summary>
public enum ClockStopReason
{
    None,
    IncompletePass,
    OutOfBounds,
    ScoringPlay,
    ChangeOfPossession,
    Penalty,
    Timeout,
    TwoMinuteWarning,
    Spike,
    PeriodStart
}

/// <summary>Deterministic clock instructions for one dead-ball or administrative event.</summary>
public readonly record struct ClockStoppage(
    ClockStopReason Reason,
    bool StopsGameClock,
    bool RestartsOnReady,
    bool RestartsOnSnap,
    int PlayClockSeconds,
    bool AdministrativePlayClock,
    bool SetsTwoMinuteWarning,
    bool UntimedDown);

/// <summary>Applied clock state after an administrative event or official ruling.</summary>
public readonly record struct ClockApplication(
    GameClockState GameClock,
    PlayClockState PlayClock,
    bool RestartsOnReady,
    bool RestartsOnSnap,
    bool UntimedDown);

/// <summary>The clock and timeout consequences of moving to the next period.</summary>
public readonly record struct PeriodTransition(
    GameClockState Clock,
    bool FlipsEnds,
    bool IsHalftime,
    bool KicksOff,
    bool ResetsTimeouts,
    int TimeoutsPerSide);

/// <summary>Result of evaluating accelerated-clock runoff between eligible plays.</summary>
public readonly record struct AcceleratedClockResult(
    GameClockState GameClock,
    PlayClockState PlayClock,
    int RunoffTicks,
    bool TriggeredTwoMinuteWarning,
    bool ReachedPeriodEnd);

/// <summary>
/// Pure timing rules for the configured football ruleset. The match host owns when a play
/// starts and ends; this policy only describes the clock and play-clock consequences.
/// </summary>
public sealed class ClockPolicy
{
    private readonly RulesetDefinition _ruleset;
    private readonly int _tickRateHz;

    public ClockPolicy(RulesetDefinition ruleset, int tickRateHz = 60)
    {
        ArgumentNullException.ThrowIfNull(ruleset);
        ruleset.Validate();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickRateHz);
        _ruleset = ruleset;
        _tickRateHz = tickRateHz;
    }

    public RulesetDefinition Ruleset => _ruleset;

    public int TickRateHz => _tickRateHz;

    public int TwoMinuteWarningTicks => _ruleset.TwoMinuteWarningSeconds * _tickRateHz;

    public int QuarterLengthTicks => _ruleset.QuarterLengthSeconds * _tickRateHz;

    public static bool IsTwoMinuteWarningQuarter(GameClockState clock) =>
        clock.IsOvertime || clock.Quarter is 2 or >= 4;

    /// <summary>True when a normal-length quarter can administer a two-minute warning.</summary>
    public bool TwoMinuteWarningApplies(GameClockState clock) =>
        IsTwoMinuteWarningQuarter(clock) && clock.QuarterLengthTicks > TwoMinuteWarningTicks;

    /// <summary>True after the clock has crossed into the warning window.</summary>
    public bool IsWithinTwoMinuteWarningWindow(GameClockState clock) =>
        TwoMinuteWarningApplies(clock) && clock.RemainingTicks <= TwoMinuteWarningTicks;

    /// <summary>
    /// A warning is administered once. Quarters no longer than the warning threshold begin
    /// inside the window and therefore never trigger a spurious tick-zero warning.
    /// </summary>
    public bool ShouldTriggerTwoMinuteWarning(GameClockState clock) =>
        !clock.TwoMinuteWarningTriggered && TwoMinuteWarningApplies(clock) &&
        clock.RemainingTicks > 0 && clock.RemainingTicks <= TwoMinuteWarningTicks;

    internal bool CrossedTwoMinuteWarning(GameClockState before, int remainingTicks) =>
        !before.TwoMinuteWarningTriggered && TwoMinuteWarningApplies(before) &&
        before.RemainingTicks > TwoMinuteWarningTicks && remainingTicks <= TwoMinuteWarningTicks;

    public int OutOfBoundsWindowSeconds(GameClockState clock) => OutOfBoundsWindowSeconds(_ruleset, clock);

    private static int OutOfBoundsWindowSeconds(RulesetDefinition rules, GameClockState clock) =>
        clock.IsOvertime ? rules.SecondHalfOutOfBoundsSeconds
        : clock.Quarter == 2 ? rules.FirstHalfOutOfBoundsSeconds
        : clock.Quarter >= 4 ? rules.SecondHalfOutOfBoundsSeconds
        : 0;

    /// <summary>The final two minutes of the second quarter and final five minutes of the fourth or overtime.</summary>
    public bool IsOutOfBoundsStoppageWindow(GameClockState clock) =>
        IsOutOfBoundsStoppageWindow(_ruleset, clock, _tickRateHz);

    internal static bool IsOutOfBoundsStoppageWindow(RulesetDefinition rules, GameClockState clock, int tickRateHz)
    {
        int seconds = OutOfBoundsWindowSeconds(rules, clock);
        return seconds > 0 && clock.RemainingTicks <= seconds * tickRateHz;
    }

    /// <summary>Resolves a general administrative reason into clock instructions.</summary>
    public ClockStoppage Describe(ClockStopReason reason, GameClockState clock)
    {
        if (!Enum.IsDefined(reason))
        {
            throw new ArgumentOutOfRangeException(nameof(reason));
        }

        return reason switch
        {
            ClockStopReason.None => new(reason, false, false, false, _ruleset.StandardPlayClockSeconds,
                false, false, false),
            ClockStopReason.IncompletePass or ClockStopReason.Spike => new(reason, true, false, true,
                _ruleset.StandardPlayClockSeconds, false, false, false),
            ClockStopReason.OutOfBounds => OutOfBounds(clock),
            ClockStopReason.ScoringPlay or ClockStopReason.ChangeOfPossession or ClockStopReason.Penalty or
                ClockStopReason.Timeout or ClockStopReason.TwoMinuteWarning or ClockStopReason.PeriodStart =>
                Administrative(reason),
            _ => throw new ArgumentOutOfRangeException(nameof(reason))
        };
    }

    /// <summary>Resolves an official play ruling, including the ruleset-specific out-of-bounds window.</summary>
    public ClockStoppage Describe(PlayRuling ruling, GameClockState clock)
    {
        ArgumentNullException.ThrowIfNull(ruling);
        ClockStopReason reason =
            ruling.ScoringKind != ScoringKind.None || ruling.PointsAwarded > 0 ? ClockStopReason.ScoringPlay :
            ruling.PossessionChanged ? ClockStopReason.ChangeOfPossession :
            ruling.DeadBallReason == DeadBallReason.DeadBallPenalty ? ClockStopReason.Penalty :
            ruling.OutcomeKind == PlayOutcomeKind.IncompletePass ? ClockStopReason.IncompletePass :
            ruling.DeadBallReason == DeadBallReason.OutOfBounds ? ClockStopReason.OutOfBounds :
            ClockStopReason.None;

        ClockStoppage stoppage = reason == ClockStopReason.None
            ? new ClockStoppage(reason, ruling.ClockStops, ruling.ClockRestartsOnReady,
                ruling.ClockRestartsOnSnap,
                Math.Clamp(ruling.PlayClockResetSeconds, _ruleset.AdministrativePlayClockSeconds,
                    _ruleset.StandardPlayClockSeconds),
                ruling.PlayClockResetSeconds == _ruleset.AdministrativePlayClockSeconds, false, ruling.UntimedDown)
            : Describe(reason, clock);
        if (reason == ClockStopReason.Penalty || !ruling.Penalties.IsDefaultOrEmpty)
        {
            stoppage = stoppage with
            {
                StopsGameClock = ruling.ClockStops,
                RestartsOnReady = ruling.ClockRestartsOnReady,
                RestartsOnSnap = ruling.ClockRestartsOnSnap
            };
        }

        return ruling.UntimedDown
            ? stoppage with { UntimedDown = true, RestartsOnReady = false, RestartsOnSnap = false }
            : stoppage;
    }

    /// <summary>Applies an administrative reason to the clock and resets the play clock.</summary>
    public ClockApplication Apply(ClockStopReason reason, GameClockState clock)
    {
        ClockStoppage stoppage = Describe(reason, clock);
        return Apply(stoppage, clock);
    }

    /// <summary>Applies an official ruling to the clock and resets the play clock.</summary>
    public ClockApplication Apply(PlayRuling ruling, GameClockState clock)
    {
        ArgumentNullException.ThrowIfNull(ruling);
        return Apply(Describe(ruling, clock), clock);
    }

    public PlayClockState ResetPlayClock(ClockStopReason reason)
    {
        int seconds = PlayClockSeconds(reason);
        return new PlayClockState(seconds * _tickRateHz, true, seconds);
    }

    public int PlayClockSeconds(ClockStopReason reason)
    {
        if (!Enum.IsDefined(reason))
        {
            throw new ArgumentOutOfRangeException(nameof(reason));
        }

        return reason is ClockStopReason.ScoringPlay or ClockStopReason.ChangeOfPossession or
            ClockStopReason.Penalty or ClockStopReason.Timeout or ClockStopReason.TwoMinuteWarning or
            ClockStopReason.PeriodStart
            ? _ruleset.AdministrativePlayClockSeconds
            : _ruleset.StandardPlayClockSeconds;
    }

    public static GameClockState Stop(GameClockState clock) => clock with { Running = false };

    public static GameClockState Start(GameClockState clock) =>
        clock with { Running = clock.RemainingTicks > 0 };

    public static GameClockState TriggerTwoMinuteWarning(GameClockState clock) =>
        clock with { Running = false, TwoMinuteWarningTriggered = true };

    /// <summary>
    /// A period ends only after a play that began before zero completes, and never while an
    /// untimed down remains to be run.
    /// </summary>
    public static bool ShouldEndPeriod(GameClockState clock, bool playInProgress, bool untimedDown) =>
        clock.RemainingTicks <= 0 && !playInProgress && !untimedDown;

    /// <summary>An accepted defensive foul on the final timed play awards one untimed down.</summary>
    public static bool IsUntimedDown(GameClockState clock, TeamSide offense, PenaltyFlag flag, bool accepted)
    {
        ArgumentNullException.ThrowIfNull(flag);
        if (!Enum.IsDefined(offense))
        {
            throw new ArgumentOutOfRangeException(nameof(offense));
        }

        return accepted && clock.RemainingTicks <= 0 && flag.OffendingTeam != offense && !flag.DeadBallFoul;
    }

    public static bool FlipsAttackDirection(int completedQuarter) => completedQuarter is 1 or 3;

    public int TimeoutAllotment(bool overtime) =>
        overtime ? _ruleset.OvertimeTimeouts : _ruleset.TimeoutsPerHalf;

    /// <summary>
    /// Computes deterministic accelerated-clock runoff down to <paramref name="floorSeconds"/> on
    /// eligible running-clock transitions. Never runs in hurry-up, on stopped clocks, kickoffs/tries,
    /// or untimed downs, and never bypasses a two-minute warning or period boundary.
    /// </summary>
    public AcceleratedClockResult ApplyAcceleratedClock(
        GameClockState gameClock,
        PlayClockState playClock,
        int? floorSeconds,
        bool isHurryUp,
        bool isKickoffOrTry,
        bool untimedDown)
    {
        if (floorSeconds is not int floor)
        {
            return new AcceleratedClockResult(gameClock, playClock, 0, false, false);
        }

        if (floor < 1 || floor >= _ruleset.StandardPlayClockSeconds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(floorSeconds),
                "Accelerated-clock floor must be between 1 and StandardPlayClockSeconds - 1.");
        }

        if (isHurryUp || isKickoffOrTry || untimedDown || !gameClock.Running || !playClock.Running ||
            gameClock.RemainingTicks <= 0)
        {
            return new AcceleratedClockResult(gameClock, playClock, 0, false, false);
        }

        if (ShouldTriggerTwoMinuteWarning(gameClock))
        {
            return new AcceleratedClockResult(
                TriggerTwoMinuteWarning(gameClock),
                ResetPlayClock(ClockStopReason.TwoMinuteWarning),
                0,
                TriggeredTwoMinuteWarning: true,
                ReachedPeriodEnd: false);
        }

        int floorTicks = floor * _tickRateHz;
        int desiredRunoff = Math.Max(0, playClock.RemainingTicks - floorTicks);
        if (desiredRunoff <= 0)
        {
            return new AcceleratedClockResult(gameClock, playClock, 0, false, false);
        }

        int candidateRemaining = gameClock.RemainingTicks - desiredRunoff;
        if (CrossedTwoMinuteWarning(gameClock, candidateRemaining))
        {
            int warningRunoff = Math.Max(0, gameClock.RemainingTicks - TwoMinuteWarningTicks);
            GameClockState warningClock = TriggerTwoMinuteWarning(
                gameClock with { RemainingTicks = TwoMinuteWarningTicks });
            return new AcceleratedClockResult(
                warningClock,
                ResetPlayClock(ClockStopReason.TwoMinuteWarning),
                warningRunoff,
                TriggeredTwoMinuteWarning: true,
                ReachedPeriodEnd: false);
        }

        if (candidateRemaining <= 0)
        {
            int periodRunoff = gameClock.RemainingTicks;
            GameClockState expiredClock = gameClock with { RemainingTicks = 0, Running = false };
            PlayClockState expiredPlayClock = playClock with
            {
                RemainingTicks = Math.Max(0, playClock.RemainingTicks - periodRunoff),
                Running = false
            };
            return new AcceleratedClockResult(
                expiredClock,
                expiredPlayClock,
                periodRunoff,
                TriggeredTwoMinuteWarning: false,
                ReachedPeriodEnd: true);
        }

        GameClockState nextGameClock = gameClock with { RemainingTicks = candidateRemaining, Running = true };
        PlayClockState nextPlayClock = playClock with
        {
            RemainingTicks = playClock.RemainingTicks - desiredRunoff,
            Running = true
        };
        return new AcceleratedClockResult(
            nextGameClock,
            nextPlayClock,
            desiredRunoff,
            TriggeredTwoMinuteWarning: false,
            ReachedPeriodEnd: false);
    }

    /// <summary>
    /// Advances to the next regulation quarter, including halftime administration. A fourth
    /// quarter advances to the first overtime period; an overtime period advances to another
    /// overtime period.
    /// </summary>
    public PeriodTransition AdvanceQuarter(GameClockState clock)
    {
        if (clock.IsOvertime)
        {
            return StartOvertimePeriod(clock);
        }

        if (clock.Quarter is < 1 or > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(clock));
        }

        if (clock.Quarter == 4)
        {
            return StartOvertime(clock);
        }

        int nextQuarter = clock.Quarter + 1;
        int length = clock.QuarterLengthTicks > 0 ? clock.QuarterLengthTicks : QuarterLengthTicks;
        bool halftime = clock.Quarter == 2;
        return new PeriodTransition(clock with
        {
            Quarter = nextQuarter,
            RemainingTicks = length,
            QuarterLengthTicks = length,
            Running = false,
            TwoMinuteWarningTriggered = false
        }, FlipsAttackDirection(clock.Quarter), halftime, halftime, halftime, _ruleset.TimeoutsPerHalf);
    }

    /// <summary>Starts the first overtime period after regulation.</summary>
    public PeriodTransition StartOvertime(GameClockState clock)
    {
        if (clock.IsOvertime)
        {
            throw new ArgumentException("The clock is already in overtime.", nameof(clock));
        }

        int length = _ruleset.OvertimePeriodLengthSeconds * _tickRateHz;
        return new PeriodTransition(clock with
        {
            Quarter = clock.Quarter + 1,
            IsOvertime = true,
            OvertimePeriod = 1,
            RemainingTicks = length,
            QuarterLengthTicks = length,
            Running = false,
            TwoMinuteWarningTriggered = false
        }, false, false, true, true, _ruleset.OvertimeTimeouts);
    }

    private PeriodTransition StartOvertimePeriod(GameClockState clock)
    {
        int length = _ruleset.OvertimePeriodLengthSeconds * _tickRateHz;
        return new PeriodTransition(clock with
        {
            Quarter = clock.Quarter + 1,
            OvertimePeriod = clock.OvertimePeriod + 1,
            RemainingTicks = length,
            QuarterLengthTicks = length,
            Running = false,
            TwoMinuteWarningTriggered = false
        }, false, false, true, true, _ruleset.OvertimeTimeouts);
    }

    private ClockStoppage OutOfBounds(GameClockState clock)
    {
        bool untilSnap = IsOutOfBoundsStoppageWindow(clock);
        return new ClockStoppage(ClockStopReason.OutOfBounds, true, !untilSnap, untilSnap,
            _ruleset.StandardPlayClockSeconds, false, false, false);
    }

    private ClockStoppage Administrative(ClockStopReason reason) =>
        new(reason, true, false, true, _ruleset.AdministrativePlayClockSeconds, true,
            reason == ClockStopReason.TwoMinuteWarning, false);

    private ClockApplication Apply(ClockStoppage stoppage, GameClockState clock)
    {
        GameClockState gameClock = clock;
        if (stoppage.StopsGameClock)
        {
            gameClock = Stop(gameClock);
        }

        if (stoppage.SetsTwoMinuteWarning)
        {
            gameClock = TriggerTwoMinuteWarning(gameClock);
        }

        if (gameClock.RemainingTicks <= 0)
        {
            gameClock = Stop(gameClock);
        }

        return new ClockApplication(gameClock,
            new PlayClockState(stoppage.PlayClockSeconds * _tickRateHz, true, stoppage.PlayClockSeconds),
            stoppage.RestartsOnReady, stoppage.RestartsOnSnap, stoppage.UntimedDown);
    }
}

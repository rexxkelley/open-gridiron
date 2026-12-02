// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Exhibition;

/// <summary>
/// Authoritative regulation progression for the exhibition ruleset: a 60 Hz game clock,
/// two-minute warning boundary detection and four-down series administration.
/// </summary>
public sealed class ExhibitionGameProgression : IGameProgression
{
    internal const float FirstDownToleranceYards = 0.0001f;
    private const float MinimumSpotYards = 0.001f;
    private const float MaximumSpotYards = 99.999f;
    private const float ChainLengthYards = 10f;
    private const float GoalLineYards = 100f;

    private readonly ClockPolicy _clockPolicy;

    public ExhibitionGameProgression(RulesetDefinition ruleset, int tickRateHz = 60)
    {
        _clockPolicy = new ClockPolicy(ruleset, tickRateHz);
    }

    public RulesetDefinition Ruleset => _clockPolicy.Ruleset;

    public int TickRateHz => _clockPolicy.TickRateHz;

    /// <summary>The result of one clock tick and whether this tick first crossed the warning boundary.</summary>
    public readonly record struct ClockTick(GameClockState Clock, bool TwoMinuteWarningStarted);

    /// <summary>Advances a running clock by one tick and reports a first crossing of the warning boundary.</summary>
    public ClockTick Tick(GameClockState clock)
    {
        if (!clock.Running || clock.RemainingTicks <= 0)
        {
            return new(clock.RemainingTicks < 0 ? clock with { RemainingTicks = 0, Running = false } : clock, false);
        }

        int next = clock.RemainingTicks - 1;
        bool warningStarts = _clockPolicy.CrossedTwoMinuteWarning(clock, next);
        return new(clock with
        {
            RemainingTicks = next,
            Running = next > 0,
            TwoMinuteWarningTriggered = clock.TwoMinuteWarningTriggered || warningStarts
        }, warningStarts);
    }

    /// <summary>Advances the game clock one tick without permitting a negative remaining time.</summary>
    public GameClockState TickClock(GameClockState clock) => Tick(clock).Clock;

    /// <summary>Starts a first-and-ten series at a clamped own-field spot.</summary>
    public DownDistanceState StartSeries(float yardsFromOwnGoal, int attackSign)
    {
        ValidateAttackSign(attackSign);
        if (!float.IsFinite(yardsFromOwnGoal))
        {
            throw new ArgumentOutOfRangeException(nameof(yardsFromOwnGoal));
        }

        float spot = ClampSpot(yardsFromOwnGoal);
        return AtSpot(1, spot, MathF.Min(GoalLineYards, spot + ChainLengthYards), attackSign);
    }

    /// <summary>
    /// Applies an official ruling to the previous situation. Possession changes flip the
    /// attack direction, touchbacks use the configured scrimmage spot and safeties
    /// become a free kick for the scoring side.
    /// </summary>
    public DownDistanceState NextDown(DownDistanceState previous, PlayRuling ruling)
    {
        ArgumentNullException.ThrowIfNull(ruling);
        Validate(previous);

        bool safety = ruling.OutcomeKind == PlayOutcomeKind.Safety || ruling.ScoringKind == ScoringKind.Safety;
        if (safety)
        {
            // The scoring team receives in its own attack direction; an offensive safety keeps the possession.
            int kickoffDirection = ruling.PossessionChanged ? -previous.AttackSign : previous.AttackSign;
            return StartSeries(Ruleset.FlyTouchbackYards, kickoffDirection) with { IsKickoff = true };
        }

        bool possessionChanged = ruling.PossessionChanged ||
            ruling.OutcomeKind is PlayOutcomeKind.Touchback or PlayOutcomeKind.TurnoverOnDowns;
        int direction = possessionChanged ? -previous.AttackSign : previous.AttackSign;

        if (ruling.OutcomeKind == PlayOutcomeKind.Touchback && !previous.IsKickoff)
        {
            // A scrimmage touchback can return the ball to the snapping offense (a defensive return fumbled out
            // through the offense's end zone), so the ruling's possession decides the direction.
            return StartSeries(Ruleset.ScrimmageTouchbackYards,
                ruling.PossessionChanged ? -previous.AttackSign : previous.AttackSign);
        }

        if (previous.IsKickoff || previous.IsTryAttempt)
        {
            return StartSeries(OwnYards(SpotWorldX(ruling, previous), direction), direction);
        }

        if (possessionChanged)
        {
            return StartSeries(OwnYards(SpotWorldX(ruling, previous), direction), direction);
        }

        float spot = ClampSpot(OwnYards(ForwardProgressWorldX(ruling, previous), previous.AttackSign));
        bool measuredFirstDown = spot >= previous.LineToGainYardsFromOwnGoal - FirstDownToleranceYards;
        if (ruling.FirstDownEarned || measuredFirstDown)
        {
            return StartSeries(spot, previous.AttackSign);
        }

        if (ruling.ReplayDown)
        {
            return AtSpot(previous.Down, spot, previous.LineToGainYardsFromOwnGoal, previous.AttackSign);
        }

        if (previous.Down >= 4)
        {
            int turnoverDirection = -previous.AttackSign;
            return StartSeries(OwnYards(ForwardProgressWorldX(ruling, previous), turnoverDirection),
                turnoverDirection);
        }

        return AtSpot(previous.Down + 1, spot, previous.LineToGainYardsFromOwnGoal, previous.AttackSign);
    }

    private static void ValidateAttackSign(int attackSign)
    {
        if (attackSign is not (1 or -1))
        {
            throw new ArgumentOutOfRangeException(nameof(attackSign));
        }
    }

    private static void Validate(DownDistanceState down)
    {
        if (down.Down is < 1 or > 4 || down.AttackSign is not (1 or -1) ||
            !float.IsFinite(down.LineOfScrimmageYardsFromOwnGoal) ||
            !float.IsFinite(down.LineToGainYardsFromOwnGoal))
        {
            throw new ArgumentException("A valid scrimmage down and attack direction are required.", nameof(down));
        }
    }

    private static float SpotWorldX(PlayRuling ruling, DownDistanceState previous) =>
        float.IsFinite(ruling.SpotMeters.X)
            ? ruling.SpotMeters.X
            : ScrimmageSpots.WorldX(ClampSpot(previous.LineOfScrimmageYardsFromOwnGoal), previous.AttackSign);

    private static float ForwardProgressWorldX(PlayRuling ruling, DownDistanceState previous) =>
        float.IsFinite(ruling.ForwardProgressXMeters)
            ? ruling.ForwardProgressXMeters
            : SpotWorldX(ruling, previous);

    private static float OwnYards(float worldX, int attackSign) =>
        ClampSpot(ScrimmageSpots.OwnYards(worldX, attackSign));

    private static float ClampSpot(float yards) => Math.Clamp(yards, MinimumSpotYards, MaximumSpotYards);

    private static DownDistanceState AtSpot(int down, float spot, float lineToGain, int attackSign)
    {
        spot = ClampSpot(spot);
        float target = Math.Clamp(lineToGain, spot, GoalLineYards);
        return new DownDistanceState(down, MathF.Max(0, target - spot), spot, target,
            target >= GoalLineYards, attackSign, false, false);
    }
}

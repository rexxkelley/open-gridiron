// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Exhibition;

/// <summary>Committed overtime state for one period or extra period.</summary>
public readonly record struct OvertimeState(
    int Period,
    TeamSide? FirstPossessionTeam,
    bool HomePossessed,
    bool AwayPossessed,
    bool BothTeamsPossessed,
    bool OpeningTouchdown,
    bool SuddenDeath,
    bool Ended,
    TeamSide? Winner,
    bool IsTie,
    bool RequiresAnotherPeriod)
{
    public bool HasPossessed(TeamSide team) =>
        team == TeamSide.Home ? HomePossessed : team == TeamSide.Away && AwayPossessed;

    /// <summary>True while the opening team's touchdown still owes the opponent a possession.</summary>
    public bool AnsweringPossessionPending =>
        OpeningTouchdown && FirstPossessionTeam is { } opening && !HasPossessed(Other(opening));

    private static TeamSide Other(TeamSide team) =>
        team == TeamSide.Home ? TeamSide.Away : TeamSide.Home;
}

/// <summary>
/// 2025 regular-season and exhibition overtime administration. It tracks possession
/// opportunities, sudden death and period expiration; the match host supplies official
/// scores and rulings after each play.
/// </summary>
public sealed class OvertimePolicy
{
    private readonly RulesetDefinition _ruleset;
    private readonly int _tickRateHz;
    private OvertimeState _state;

    public OvertimePolicy(RulesetDefinition ruleset, int tickRateHz = 60)
    {
        ArgumentNullException.ThrowIfNull(ruleset);
        ruleset.Validate();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickRateHz);
        _ruleset = ruleset;
        _tickRateHz = tickRateHz;
    }

    public RulesetDefinition Ruleset => _ruleset;

    public int TickRateHz => _tickRateHz;

    public OvertimeState State => _state;

    public int PeriodLengthTicks => _ruleset.OvertimePeriodLengthSeconds * _tickRateHz;

    public int TimeoutAllotment => _ruleset.OvertimeTimeouts;

    public bool BothTeamsPossessRequired => _ruleset.OvertimeBothTeamsPossess;

    public bool TiesAllowed => _ruleset.OvertimeAllowTies;

    public int TimeoutsFor(TeamSide team)
    {
        ValidateTeam(team);
        return _ruleset.OvertimeTimeouts;
    }

    /// <summary>Starts a fresh overtime period, including its coin-toss possession and timeout allotment.</summary>
    public OvertimeState StartPeriod(TeamSide firstPossessionTeam)
    {
        ValidateTeam(firstPossessionTeam);
        _state = new OvertimeState(_state.Period + 1, firstPossessionTeam,
            firstPossessionTeam == TeamSide.Home, firstPossessionTeam == TeamSide.Away,
            false, false, false, false, null, false, false);
        return _state;
    }

    /// <summary>Records that a team has begun a possession. The opening team may be inferred.</summary>
    public OvertimeState RegisterPossession(TeamSide team)
    {
        ValidateTeam(team);
        if (_state.Ended || _state.RequiresAnotherPeriod)
        {
            return _state;
        }

        TeamSide? first = _state.FirstPossessionTeam ?? team;
        bool home = _state.HomePossessed || team == TeamSide.Home;
        bool away = _state.AwayPossessed || team == TeamSide.Away;
        _state = _state with
        {
            FirstPossessionTeam = first,
            HomePossessed = home,
            AwayPossessed = away,
            BothTeamsPossessed = home && away
        };
        return _state;
    }

    /// <summary>
    /// Applies the official result of one play. Touchdowns defer until the try unless the
    /// scoring team already leads, while defensive scores on the opening possession end the game.
    /// </summary>
    public OvertimeState ResolvePlay(TeamSide offense, PlayRuling ruling, ScoreState score)
    {
        ArgumentNullException.ThrowIfNull(ruling);
        ArgumentNullException.ThrowIfNull(score);
        ValidateTeam(offense);
        if (_state.Ended || _state.RequiresAnotherPeriod)
        {
            return _state;
        }

        RegisterPossession(offense);
        bool openingOffense = offense == _state.FirstPossessionTeam;
        bool bothPossessed = _state.BothTeamsPossessed;
        TeamSide? scoringTeam = ruling.ScoringKind == ScoringKind.None ? null : ruling.ScoringTeam;

        if (!bothPossessed && openingOffense && ruling.OutcomeKind != PlayOutcomeKind.Try &&
            scoringTeam is { } openingDefensiveScore && openingDefensiveScore != offense)
        {
            return End(openingDefensiveScore);
        }

        if (ruling.OutcomeKind == PlayOutcomeKind.Try && bothPossessed)
        {
            return DecideOnScore(score);
        }

        if (ruling.ScoringKind == ScoringKind.Touchdown)
        {
            if (scoringTeam is not { } touchdownTeam)
            {
                return _state;
            }

            if (touchdownTeam != offense)
            {
                return End(touchdownTeam);
            }

            _state = _state with { OpeningTouchdown = _state.OpeningTouchdown || openingOffense };
            if (!_ruleset.OvertimeBothTeamsPossess && openingOffense)
            {
                return End(touchdownTeam);
            }

            if (bothPossessed && !ScoreIsTied(score) && Leader(score) == touchdownTeam)
            {
                return End(touchdownTeam);
            }

            // Tied or trailing after the touchdown: the try can still decide the game.
            return _state;
        }

        if (scoringTeam is not null)
        {
            return bothPossessed ? DecideOnScore(score) : _state;
        }

        return ruling.PossessionChanged ? ResolvePossessionEnd(offense, score) : _state;
    }

    /// <summary>
    /// Applies a possession that ended without a score. Once both teams have possessed,
    /// a tie begins sudden death and any lead ends the game.
    /// </summary>
    public OvertimeState ResolvePossessionEnd(TeamSide offense, ScoreState score)
    {
        ArgumentNullException.ThrowIfNull(score);
        ValidateTeam(offense);
        if (_state.Ended || _state.RequiresAnotherPeriod || !_state.BothTeamsPossessed)
        {
            return _state;
        }

        return DecideOnScore(score);
    }

    /// <summary>
    /// Expires the overtime clock. A tie is final only when the ruleset permits ties;
    /// otherwise the caller starts another overtime period.
    /// </summary>
    public OvertimeState ExpireClock(ScoreState score)
    {
        ArgumentNullException.ThrowIfNull(score);
        if (_state.Ended || _state.RequiresAnotherPeriod)
        {
            return _state;
        }

        if (!ScoreIsTied(score))
        {
            return End(Leader(score));
        }

        return _ruleset.OvertimeAllowTies
            ? End(null, tie: true)
            : _state with { RequiresAnotherPeriod = true };
    }

    private OvertimeState DecideOnScore(ScoreState score)
    {
        if (ScoreIsTied(score))
        {
            _state = _state with { SuddenDeath = true };
            return _state;
        }

        return End(Leader(score));
    }

    private OvertimeState End(TeamSide? winner, bool tie = false)
    {
        _state = _state with
        {
            Ended = true,
            Winner = winner,
            IsTie = tie,
            RequiresAnotherPeriod = false,
            SuddenDeath = tie ? false : _state.SuddenDeath
        };
        return _state;
    }

    private static bool ScoreIsTied(ScoreState score) => score.HomeScore == score.AwayScore;

    private static TeamSide Leader(ScoreState score) =>
        score.HomeScore > score.AwayScore ? TeamSide.Home : TeamSide.Away;

    private static void ValidateTeam(TeamSide team)
    {
        if (!Enum.IsDefined(team))
        {
            throw new ArgumentOutOfRangeException(nameof(team));
        }
    }
}

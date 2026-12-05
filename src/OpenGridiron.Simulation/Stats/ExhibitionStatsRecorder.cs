// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;

namespace OpenGridiron.Simulation.Stats;

/// <summary>
/// Read-only observer of authoritative exhibition commits. It owns its own aggregation and never mutates
/// match state. Every committed tick is admitted once per match, so replay or duplicate delivery cannot
/// double-count a play, drive or scoring summary.
/// </summary>
public sealed class ExhibitionStatsRecorder : IExhibitionStatsRecorder
{
    private const float YardMeters = (float)FootballUnits.MetersPerYard;

    private readonly object _gate = new();
    private readonly Dictionary<(TeamSide Team, int PlayerId), PlayerAccumulator> _players = [];
    private readonly HashSet<(int MatchId, long Tick, int PlayNumber)> _committed = [];
    private readonly List<ScoringPlaySummary> _scoringPlays = [];
    private readonly List<DriveSummary> _drives = [];
    private readonly TeamAccumulator _home = new(TeamSide.Home);
    private readonly TeamAccumulator _away = new(TeamSide.Away);
    private readonly PlayCallLog _calls = new();

    private MatchId _matchId = new(1);
    private ScoreState _score = new(0, 0, [0, 0, 0, 0], [0, 0, 0, 0], 0, 0);
    private bool _hasCommit;
    private DriveAccumulator? _drive;
    private ExhibitionPlayCommit? _creditingPlay;
    private TeamSide? _pendingDriveTeam;
    private long _pendingDriveTicks;
    private PlayOutcomeKind _lastDriveResult = PlayOutcomeKind.NoPlay;

    /// <summary>Consumes one committed tick. The call is idempotent for an identical match tick and play number.</summary>
    public void Record(ExhibitionCommit commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        lock (_gate)
        {
            ExhibitionSnapshot after = commit.After;
            if (_hasCommit && after.MatchId != _matchId)
            {
                ResetCore();
            }

            if (!_committed.Add((after.MatchId.Value, after.GameTick.Value, after.PlayNumber)))
            {
                return;
            }

            _matchId = after.MatchId;
            _hasCommit = true;
            _score = after.Score;
            AccumulateTimeOfPossession(commit);

            if (commit.Play is { } play)
            {
                _creditingPlay = play;
                try
                {
                    RecordPlay(commit, play);
                }
                finally
                {
                    _creditingPlay = null;
                }
            }

            CloseDriveAtBreak(commit.Events);
        }
    }

    /// <summary>Returns an immutable snapshot of the aggregate, with players sorted by team then player ID.</summary>
    public ExhibitionBoxScore BuildBoxScore()
    {
        lock (_gate)
        {
            TeamGameStats home = _home.ToRecord();
            TeamGameStats away = _away.ToRecord();
            ImmutableArray<PlayerGameStats> players = [.. _players.Values
                .Select(static accumulator => accumulator.ToRecord())
                .OrderBy(static player => player.Team)
                .ThenBy(static player => player.Player.Value)];
            return new ExhibitionBoxScore(_matchId, _score, home, away, players,
                [.. _scoringPlays], [.. _drives]);
        }
    }

    /// <summary>Returns an immutable snapshot of the active in-progress drive, or null if no drive is open.</summary>
    public DriveSummary? GetActiveDrive()
    {
        lock (_gate)
        {
            return _drive is { } drive
                ? new DriveSummary(drive.DriveNumber, drive.Team, drive.StartQuarter,
                    drive.StartRemainingTicks, drive.StartYardLine, drive.Plays, drive.Yards,
                    drive.TimeOfPossessionTicks, PlayOutcomeKind.NoPlay, drive.Points)
                : null;
        }
    }

    /// <summary>Returns the active drive if open, otherwise the most recently completed drive.</summary>
    public DriveSummary? GetLatestDrive()
    {
        lock (_gate)
        {
            if (_drive is { } drive)
            {
                return new DriveSummary(drive.DriveNumber, drive.Team, drive.StartQuarter,
                    drive.StartRemainingTicks, drive.StartYardLine, drive.Plays, drive.Yards,
                    drive.TimeOfPossessionTicks, PlayOutcomeKind.NoPlay, drive.Points);
            }

            return _drives.Count > 0 ? _drives[^1] : null;
        }
    }

    /// <summary>
    /// Team special-teams accounting that the frozen box-score contract cannot carry. The commit stream has no
    /// kicker or returner identity, so these totals remain team-scoped and are never assigned to a player.
    /// </summary>
    public TeamSpecialTeamsStats GetSpecialTeams(TeamSide team)
    {
        lock (_gate)
        {
            return Team(team).ToSpecialTeams();
        }
    }

    /// <summary>
    /// The most recent ruled down with the calls the authority executed (after audibles), or null before the
    /// first ruling. Pre-snap dead-ball fouls are skipped because neither call ran.
    /// </summary>
    public ExecutedPlayCall? GetLastExecutedCall()
    {
        lock (_gate)
        {
            return _calls.Last;
        }
    }

    /// <summary>
    /// Per-call usage for <paramref name="team"/> as offense (<paramref name="offense"/> true) or defense.
    /// Counting semantics are documented on <see cref="PlayCallUsage"/>.
    /// </summary>
    public ImmutableArray<PlayCallUsage> GetPlayCallUsage(TeamSide team, bool offense)
    {
        lock (_gate)
        {
            return _calls.Usage(team, offense);
        }
    }

    /// <summary>Clears every aggregate so the recorder can be reused for another match.</summary>
    public void Reset()
    {
        lock (_gate)
        {
            ResetCore();
        }
    }

    private void ResetCore()
    {
        _players.Clear();
        _committed.Clear();
        _scoringPlays.Clear();
        _drives.Clear();
        _calls.Clear();
        _home.Clear();
        _away.Clear();
        _matchId = new MatchId(1);
        _score = new ScoreState(0, 0, [0, 0, 0, 0], [0, 0, 0, 0], 0, 0);
        _hasCommit = false;
        _drive = null;
        _pendingDriveTeam = null;
        _pendingDriveTicks = 0;
        _lastDriveResult = PlayOutcomeKind.NoPlay;
    }

    private void AccumulateTimeOfPossession(ExhibitionCommit commit)
    {
        ExhibitionSnapshot before = commit.Before;
        ExhibitionSnapshot after = commit.After;
        long elapsed = before.GameClock.RemainingTicks - after.GameClock.RemainingTicks;
        if (elapsed <= 0 || before.GameClock.Quarter != after.GameClock.Quarter)
        {
            return;
        }

        Team(before.Possession).TimeOfPossessionTicks += elapsed;
        if (_drive is { } drive && drive.Team == before.Possession)
        {
            drive.TimeOfPossessionTicks += elapsed;
        }
        else if (_drive is null && !before.DownDistance.IsKickoff && !before.DownDistance.IsTryAttempt)
        {
            if (_pendingDriveTeam != before.Possession)
            {
                _pendingDriveTeam = before.Possession;
                _pendingDriveTicks = 0;
            }

            _pendingDriveTicks += elapsed;
        }
    }

    private void RecordPlay(ExhibitionCommit commit, ExhibitionPlayCommit play)
    {
        PlayRuling ruling = play.Ruling;
        DownDistanceState start = play.StartingSituation;
        bool noPlay = ruling.OutcomeKind == PlayOutcomeKind.NoPlay;
        bool tryAttempt = start.IsTryAttempt;
        bool kickoff = start.IsKickoff;
        bool regularDown = !tryAttempt && !kickoff;
        bool scrimmage = regularDown && play.Kick is null;

        foreach (PenaltyFlag flag in AcceptedPenalties(commit, play))
        {
            CreditPenalty(flag, ruling);
        }

        if (noPlay)
        {
            // A nullified play never ends the series, so the active drive remains open.
            _calls.Record(commit, play, officialScrimmagePlay: false, offensiveYards: 0f);
            return;
        }

        bool scrimmageKick = regularDown && play.Kick?.Kind is KickKind.Punt or KickKind.FieldGoal;
        if (play.Kick is { } kick)
        {
            CreditKick(commit, play, kick);
            _calls.Record(commit, play, officialScrimmagePlay: false, offensiveYards: 0f);
        }
        else if (scrimmage)
        {
            // The call log takes the exact box-score delta so per-call yards always reconcile with team totals.
            TeamAccumulator offenseTotals = Team(play.Offense);
            float yardsBefore = offenseTotals.NetPassingYards + offenseTotals.RushingYards;
            CreditScrimmagePlay(play);
            _calls.Record(commit, play, officialScrimmagePlay: true,
                offenseTotals.NetPassingYards + offenseTotals.RushingYards - yardsBefore);
        }
        else
        {
            _calls.Record(commit, play, officialScrimmagePlay: false, offensiveYards: 0f);
        }

        if (scrimmage || scrimmageKick)
        {
            EnsureDrive(commit, play);
            if (_drive is { } drive)
            {
                drive.Plays++;
                drive.Yards += OffensiveYards(play);
            }
        }
        else if (kickoff && _drive is not null)
        {
            CloseDrive(PlayOutcomeKind.Kick);
        }

        if (tryAttempt)
        {
            RecordScoring(commit, play);
            return;
        }

        if (scrimmage)
        {
            TeamSide offense = play.Offense;
            TeamAccumulator offenseStats = Team(offense);
            bool converted = ruling.FirstDownEarned ||
                ruling.ScoringKind == ScoringKind.Touchdown && ruling.ScoringTeam == offense;
            if (start.Down == 3)
            {
                offenseStats.ThirdDownAttempts++;
                if (converted)
                {
                    offenseStats.ThirdDownConversions++;
                }
            }
            else if (start.Down == 4)
            {
                offenseStats.FourthDownAttempts++;
                if (converted)
                {
                    offenseStats.FourthDownConversions++;
                }
            }

            if (ruling.FirstDownEarned)
            {
                offenseStats.FirstDowns++;
            }
        }

        _lastDriveResult = ruling.OutcomeKind;
        RecordScoring(commit, play);
        CloseDriveForPlay(play);
    }

    private void CreditScrimmagePlay(ExhibitionPlayCommit play)
    {
        TeamSide offense = play.Offense;
        TeamSide defense = Other(offense);
        TeamAccumulator offenseStats = Team(offense);
        offenseStats.Plays++;

        SimulationEvent? released = Find(play.SimulationEvents, SimulationEventKind.PassReleased);
        SimulationEvent? sack = Find(play.SimulationEvents, SimulationEventKind.QuarterbackSacked);
        PlayerId? carrier = Carrier(play);
        PlayerId? tackler = Tackler(play);

        if (sack is not null)
        {
            float yardsLost = SackYards(play);
            offenseStats.NetPassingYards -= yardsLost;
            Team(defense).Sacks++;
            CreditPlayer(offense, sack.PlayerId, stats =>
            {
                stats.SacksTaken++;
                stats.SackYardsLost += yardsLost;
            });
            if (tackler is { } sacker)
            {
                CreditPlayer(TeamOf(play, sacker), sacker, stats =>
                {
                    stats.Tackles++;
                    stats.TacklesForLoss++;
                    stats.Sacks += 1;
                });
            }
        }
        else if (released is not null)
        {
            CreditPass(play, released);
        }
        else
        {
            CreditRush(play, carrier);
        }

        bool tackled = sack is null && Find(play.SimulationEvents, SimulationEventKind.CarrierDowned) is not null;
        if (tackled && tackler is { } primary)
        {
            CreditPlayer(TeamOf(play, primary), primary, stats => stats.Tackles++);
        }

        if (sack is null && play.Ruling.YardsGained < 0 && tackler is { } behindLine &&
            TeamOf(play, behindLine) == defense)
        {
            CreditPlayer(defense, behindLine, stats => stats.TacklesForLoss++);
        }

        CreditDefensiveEvents(play, defense);
    }

    private void CreditPass(ExhibitionPlayCommit play, SimulationEvent released)
    {
        TeamSide offense = play.Offense;
        TeamAccumulator offenseStats = Team(offense);
        PlayerId passer = released.PlayerId;
        SimulationEvent? caught = Find(play.SimulationEvents, SimulationEventKind.CatchCompleted);
        bool completion = play.Ruling.Completion || caught is not null;
        PlayerId? receiver = caught?.PlayerId ?? Target(play);
        float yards = completion ? ScrimmageYards(play) : 0;

        offenseStats.PassAttempts++;
        CreditPlayer(offense, passer, stats => stats.PassAttempts++);
        PlayerId? target = Target(play);
        if (target is { } targeted && TeamOf(play, targeted) == offense)
        {
            CreditPlayer(offense, targeted, stats => stats.Targets++);
        }

        if (completion)
        {
            offenseStats.PassCompletions++;
            offenseStats.NetPassingYards += yards;
            CreditPlayer(offense, passer, stats =>
            {
                stats.PassCompletions++;
                stats.PassingYards += yards;
                if (play.Ruling.ScoringKind == ScoringKind.Touchdown &&
                    play.Ruling.ScoringTeam == offense)
                {
                    stats.PassingTouchdowns++;
                }
            });
            if (receiver is { } catcher && TeamOf(play, catcher) == offense)
            {
                CreditPlayer(offense, catcher, stats =>
                {
                    if (catcher != passer)
                    {
                        stats.Receptions++;
                    }

                    stats.ReceivingYards += yards;
                    if (play.Ruling.ScoringKind == ScoringKind.Touchdown &&
                        play.Ruling.ScoringTeam == offense)
                    {
                        stats.ReceivingTouchdowns++;
                    }
                });
            }
        }

        if (Find(play.SimulationEvents, SimulationEventKind.Interception) is { } interception &&
            TeamOf(play, interception.PlayerId) != offense)
        {
            offenseStats.InterceptionsThrown++;
            CreditPlayer(offense, passer, stats => stats.InterceptionsThrown++);
            CreditPlayer(Other(offense), interception.PlayerId, stats => stats.Interceptions++);
        }
    }

    private void CreditRush(ExhibitionPlayCommit play, PlayerId? carrier)
    {
        if (carrier is not { } runner || TeamOf(play, runner) != play.Offense)
        {
            return;
        }

        float yards = ScrimmageYards(play);
        TeamSide offense = play.Offense;
        TeamAccumulator offenseStats = Team(offense);
        offenseStats.RushAttempts++;
        offenseStats.RushingYards += yards;
        CreditPlayer(offense, runner, stats =>
        {
            stats.RushAttempts++;
            stats.RushingYards += yards;
            if (play.Ruling.ScoringKind == ScoringKind.Touchdown && play.Ruling.ScoringTeam == offense)
            {
                stats.RushingTouchdowns++;
            }
        });
    }

    private void CreditDefensiveEvents(ExhibitionPlayCommit play, TeamSide defense)
    {
        TeamSide offense = play.Offense;
        foreach (SimulationEvent fact in play.SimulationEvents)
        {
            switch (fact.Kind)
            {
                case SimulationEventKind.PassDefended when TeamOf(play, fact.PlayerId) != offense:
                    CreditPlayer(defense, fact.PlayerId, stats => stats.PassDeflections++);
                    break;
                case SimulationEventKind.Interception when TeamOf(play, fact.PlayerId) != offense:
                    // The interception itself is credited with the passing line so the passer can be
                    // credited with the throw in the same pass.
                    break;
                case SimulationEventKind.FumbleForced:
                    TeamSide fumblerTeam = TeamOf(play, fact.PlayerId);
                    CreditPlayer(fumblerTeam, fact.PlayerId, stats => stats.Fumbles++);
                    if (ForcedFumbleDefender(play, fact) is { } forcer)
                    {
                        CreditPlayer(Other(fumblerTeam), forcer, stats => stats.ForcedFumbles++);
                    }

                    break;
                case SimulationEventKind.BallRecovered:
                    TeamSide recovererTeam = TeamOf(play, fact.PlayerId);
                    CreditPlayer(recovererTeam, fact.PlayerId, stats => stats.FumbleRecoveries++);
                    if (Find(play.SimulationEvents, SimulationEventKind.FumbleForced) is { } forced &&
                        recovererTeam != TeamOf(play, forced.PlayerId))
                    {
                        TeamSide lostByTeam = TeamOf(play, forced.PlayerId);
                        Team(lostByTeam).FumblesLost++;
                        CreditPlayer(lostByTeam, forced.PlayerId, stats => stats.FumblesLost++);
                    }

                    break;
            }
        }
    }

    private void CreditKick(ExhibitionCommit commit, ExhibitionPlayCommit play, KickOutcomeSnapshot kick)
    {
        TeamSide kicking = kick.Kind == KickKind.Kickoff || kick.Kind == KickKind.OnsideKick
            ? commit.Before.KickingTeam ?? Other(play.Offense)
            : play.Offense;
        TeamSide receiving = Other(kicking);
        TeamAccumulator kickingStats = Team(kicking);
        TeamAccumulator receivingStats = Team(receiving);
        bool touchback = kick.ResultKind is KickResultKind.Touchback20 or KickResultKind.Touchback35;
        bool returned = kick.ResultKind == KickResultKind.Returned;

        switch (kick.Kind)
        {
            case KickKind.Kickoff:
            case KickKind.OnsideKick:
                kickingStats.Kickoffs++;
                if (touchback)
                {
                    kickingStats.KickoffTouchbacks++;
                }

                if (returned)
                {
                    receivingStats.KickoffReturns++;
                    receivingStats.KickoffReturnYards += kick.ReturnYards;
                    receivingStats.ReturnYards += kick.ReturnYards;
                    if (play.Ruling.ScoringKind == ScoringKind.Touchdown)
                    {
                        receivingStats.ReturnTouchdowns++;
                    }
                }

                break;
            case KickKind.Punt:
                float puntYards = PuntYards(play, kick);
                kickingStats.Punts++;
                kickingStats.PuntYards += puntYards;
                if (!touchback && PuntEndsInsideTwenty(play, kick))
                {
                    kickingStats.PuntsInsideTwenty++;
                }

                if (returned)
                {
                    receivingStats.PuntReturns++;
                    receivingStats.PuntReturnYards += kick.ReturnYards;
                    receivingStats.ReturnYards += kick.ReturnYards;
                    if (play.Ruling.ScoringKind == ScoringKind.Touchdown)
                    {
                        receivingStats.ReturnTouchdowns++;
                    }
                }

                break;
            case KickKind.FieldGoal:
                kickingStats.FieldGoalAttempts++;
                if (play.Ruling.ScoringKind == ScoringKind.FieldGoal)
                {
                    kickingStats.FieldGoalsMade++;
                    float distance = 100 - play.StartingSituation.LineOfScrimmageYardsFromOwnGoal + 10;
                    kickingStats.LongestFieldGoalYards = MathF.Max(kickingStats.LongestFieldGoalYards, distance);
                }

                break;
            case KickKind.ExtraPoint:
                kickingStats.ExtraPointAttempts++;
                if (play.Ruling.ScoringKind == ScoringKind.ExtraPoint)
                {
                    kickingStats.ExtraPointsMade++;
                }

                break;
        }
    }

    private void RecordScoring(ExhibitionCommit commit, ExhibitionPlayCommit play)
    {
        PlayRuling ruling = play.Ruling;
        if (ruling.PointsAwarded <= 0 || ruling.ScoringTeam is not { } team)
        {
            return;
        }

        _scoringPlays.Add(new ScoringPlaySummary(
            commit.After.PlayNumber, commit.After.GameClock.Quarter, commit.After.GameClock.RemainingTicks,
            team, ruling.ScoringKind, ruling.PointsAwarded, commit.After.Score.HomeScore,
            commit.After.Score.AwayScore, ScoringDescription(ruling)));
        if (_drive is { } drive && drive.Team == team)
        {
            drive.Points += ruling.PointsAwarded;
        }
    }

    private static string ScoringDescription(PlayRuling ruling)
    {
        string description = ruling.ScoringKind switch
        {
            ScoringKind.Touchdown => "Touchdown",
            ScoringKind.FieldGoal => "Field goal",
            ScoringKind.Safety => "Safety",
            ScoringKind.ExtraPoint => "Extra point",
            ScoringKind.TwoPoint => "Two-point conversion",
            ScoringKind.DefensiveTwoPoint => "Defensive two-point conversion",
            _ => ruling.OutcomeKind.ToString()
        };
        return string.IsNullOrWhiteSpace(ruling.Summary) ||
            string.Equals(ruling.Summary, description, StringComparison.Ordinal)
                ? description
                : $"{description} ({ruling.Summary})";
    }

    private void CreditPenalty(PenaltyFlag flag, PlayRuling ruling)
    {
        float yards = flag.Yardage > 0 ? flag.Yardage : MathF.Abs(ruling.YardsGained);
        Team(flag.OffendingTeam).Penalties++;
        Team(flag.OffendingTeam).PenaltyYards += yards;
        if (flag.OffendingPlayer is { } player)
        {
            CreditPlayer(flag.OffendingTeam, player, stats =>
            {
                stats.Penalties++;
                stats.PenaltyYards += yards;
            });
        }
    }

    private static ImmutableArray<PenaltyFlag> AcceptedPenalties(ExhibitionCommit commit, ExhibitionPlayCommit play)
    {
        ImmutableArray<PenaltyFlag> enforced = [.. commit.Events
            .Where(static fact => fact.Kind == ExhibitionEventKind.PenaltyEnforced && fact.Penalty is not null &&
                (fact.Detail is null || string.Equals(fact.Detail, nameof(PenaltyDecisionKind.Accept), StringComparison.Ordinal)))
            .Select(static fact => fact.Penalty!)];
        if (!enforced.IsEmpty)
        {
            return enforced;
        }

        bool adjudicated = commit.Events.Any(static fact =>
            fact.Kind is ExhibitionEventKind.PenaltyDeclined or ExhibitionEventKind.PenaltyEnforced);
        return play.Ruling.OutcomeKind == PlayOutcomeKind.NoPlay && !adjudicated &&
            !play.Ruling.Penalties.IsDefaultOrEmpty
            ? play.Ruling.Penalties
            : [];
    }

    private void EnsureDrive(ExhibitionCommit commit, ExhibitionPlayCommit play)
    {
        if (_drive is { } existing && existing.Team == play.Offense &&
            existing.DriveNumber == commit.Before.DriveNumber)
        {
            return;
        }

        CloseDrive(_lastDriveResult);
        _drive = new DriveAccumulator(commit.Before.DriveNumber, play.Offense,
            commit.Before.GameClock.Quarter, commit.Before.GameClock.RemainingTicks,
            play.StartingSituation.LineOfScrimmageYardsFromOwnGoal);
        if (_pendingDriveTeam == play.Offense && _pendingDriveTicks > 0)
        {
            _drive.TimeOfPossessionTicks += _pendingDriveTicks;
        }

        _pendingDriveTeam = null;
        _pendingDriveTicks = 0;
    }

    private void CloseDriveForPlay(ExhibitionPlayCommit play)
    {
        PlayRuling ruling = play.Ruling;
        bool terminal = ruling.PossessionChanged || ruling.ScoringKind != ScoringKind.None ||
            ruling.OutcomeKind is PlayOutcomeKind.Kick or PlayOutcomeKind.Touchback or
                PlayOutcomeKind.TurnoverOnDowns or PlayOutcomeKind.Safety;
        if (!terminal || _drive is not { } drive)
        {
            return;
        }

        PlayOutcomeKind result = ruling.ScoringKind switch
        {
            ScoringKind.Touchdown when ruling.ScoringTeam == drive.Team => PlayOutcomeKind.Touchdown,
            ScoringKind.Touchdown when play.Kick?.Kind is KickKind.Punt or KickKind.FieldGoal => PlayOutcomeKind.Kick,
            ScoringKind.Touchdown => TurnoverResult(play),
            ScoringKind.Safety => PlayOutcomeKind.Safety,
            ScoringKind.FieldGoal => PlayOutcomeKind.Kick,
            ScoringKind.ExtraPoint or ScoringKind.TwoPoint or ScoringKind.DefensiveTwoPoint => PlayOutcomeKind.Try,
            _ => ruling.OutcomeKind
        };
        _lastDriveResult = result;
        CloseDrive(result);
    }

    private static PlayOutcomeKind TurnoverResult(ExhibitionPlayCommit play)
    {
        if (Find(play.SimulationEvents, SimulationEventKind.Interception) is not null)
        {
            return PlayOutcomeKind.Interception;
        }

        if (Find(play.SimulationEvents, SimulationEventKind.FumbleForced) is not null)
        {
            return PlayOutcomeKind.Fumble;
        }

        return play.Ruling.OutcomeKind;
    }

    private void CloseDriveAtBreak(ImmutableArray<ExhibitionEvent> events)
    {
        if (_drive is not null &&
            events.Any(static fact => fact.Kind is ExhibitionEventKind.Halftime or ExhibitionEventKind.GameFinal))
        {
            CloseDrive(_lastDriveResult);
        }
    }

    private void CloseDrive(PlayOutcomeKind result)
    {
        if (_drive is not { } drive)
        {
            return;
        }

        _drives.Add(new DriveSummary(drive.DriveNumber, drive.Team, drive.StartQuarter,
            drive.StartRemainingTicks, drive.StartYardLine, drive.Plays, drive.Yards,
            drive.TimeOfPossessionTicks, result, drive.Points));
        _drive = null;
    }

    private static PlayerId? Carrier(ExhibitionPlayCommit play)
    {
        if (Find(play.SimulationEvents, SimulationEventKind.HandoffCompleted) is { } handoff)
        {
            return handoff.PlayerId;
        }

        foreach (SimulationEventKind kind in new[]
        {
            SimulationEventKind.FumbleForced, SimulationEventKind.CarrierDowned,
            SimulationEventKind.Touchdown, SimulationEventKind.PassReleased
        })
        {
            if (Find(play.SimulationEvents, kind) is { } fact)
            {
                return fact.PlayerId;
            }
        }

        for (int index = play.History.Length - 1; index >= 0; index--)
        {
            if (play.History[index].Passing?.Ball.Owner is { } owner)
            {
                return owner;
            }
        }

        return null;
    }

    private static PlayerId? Target(ExhibitionPlayCommit play)
    {
        for (int index = play.History.Length - 1; index >= 0; index--)
        {
            if (play.History[index].Passing?.Diagnostics.Target is { } target)
            {
                return target;
            }
        }

        return null;
    }

    private static PlayerId? Tackler(ExhibitionPlayCommit play)
    {
        for (int index = play.History.Length - 1; index >= 0; index--)
        {
            if (play.History[index].Contact?.Diagnostics?.LastTackler is { } tackler)
            {
                return tackler;
            }
        }

        return null;
    }

    private static PlayerId? ForcedFumbleDefender(ExhibitionPlayCommit play, SimulationEvent fumble)
    {
        MatchSnapshot? frame = FrameAt(play.History, fumble.Tick);
        if (frame?.Contact?.Diagnostics?.LastTackler is { } tackler &&
            TeamOf(play, tackler) != TeamOf(play, fumble.PlayerId))
        {
            return tackler;
        }

        return null;
    }

    private static MatchSnapshot? FrameAt(ImmutableArray<MatchSnapshot> history, SimulationTick tick)
    {
        for (int index = history.Length - 1; index >= 0; index--)
        {
            if (history[index].Tick.Value <= tick.Value)
            {
                return history[index];
            }
        }

        return null;
    }

    private static SimulationEvent? Find(ImmutableArray<SimulationEvent> events, SimulationEventKind kind)
    {
        foreach (SimulationEvent fact in events)
        {
            if (fact.Kind == kind)
            {
                return fact;
            }
        }

        return null;
    }

    private static PlayerSnapshot? FindPlayer(MatchSnapshot frame, PlayerId player)
    {
        foreach (PlayerSnapshot candidate in frame.Players)
        {
            if (candidate.PlayerId == player)
            {
                return candidate;
            }
        }

        return null;
    }

    private static TeamSide TeamOf(ExhibitionPlayCommit play, PlayerId player)
    {
        if (!play.History.IsDefaultOrEmpty)
        {
            PlayerSnapshot? snapshot = FindPlayer(play.History[^1], player);
            if (snapshot is not null)
            {
                return snapshot.TeamId.Value == 1 ? play.Offense : Other(play.Offense);
            }
        }

        // The play roster is offense slots 1-11 and defense slots 12-22. The fallback only applies
        // when a commit carries no history, which is common for synthetic fixtures.
        return player.Value <= 11 ? play.Offense : Other(play.Offense);
    }

    private static float SackYards(ExhibitionPlayCommit play)
    {
        float gained = play.Ruling.YardsGained;
        return gained < 0 ? -gained : 0;
    }

    private static float OffensiveYards(ExhibitionPlayCommit play)
    {
        if (play.Kick is not null)
        {
            return 0;
        }

        if (Find(play.SimulationEvents, SimulationEventKind.QuarterbackSacked) is not null)
        {
            return -SackYards(play);
        }

        if (Find(play.SimulationEvents, SimulationEventKind.PassReleased) is not null)
        {
            return play.Ruling.Completion ? ScrimmageYards(play) : 0;
        }

        return Carrier(play) is { } runner && TeamOf(play, runner) == play.Offense
            ? ScrimmageYards(play)
            : 0;
    }

    private static float ScrimmageYards(ExhibitionPlayCommit play)
    {
        SimulationEvent? fumble = Find(play.SimulationEvents, SimulationEventKind.FumbleForced);
        if (fumble is null)
        {
            return play.Ruling.YardsGained;
        }

        if (play.History.IsDefaultOrEmpty)
        {
            return play.Ruling.PossessionChanged ? 0 : play.Ruling.YardsGained;
        }

        PlayerId runner = fumble.PlayerId;
        float los = WorldX(play.StartingSituation.LineOfScrimmageYardsFromOwnGoal, play.StartingSituation.AttackSign);
        float best = float.NegativeInfinity;
        bool seen = false;
        long until = fumble.Tick.Value;
        foreach (MatchSnapshot frame in play.History)
        {
            if (frame.Tick.Value > until)
            {
                break;
            }

            if (frame.Passing?.Ball.Owner != runner || FindPlayer(frame, runner) is not { } player)
            {
                continue;
            }

            seen = true;
            best = MathF.Max(best, (player.PositionMeters.X - los) * play.StartingSituation.AttackSign / YardMeters);
        }

        return seen ? best : 0;
    }

    private static float PuntYards(ExhibitionPlayCommit play, KickOutcomeSnapshot kick)
    {
        float los = play.StartingSituation.LineOfScrimmageYardsFromOwnGoal;
        if (kick.ResultKind == KickResultKind.Blocked)
        {
            return 0;
        }

        if (kick.ResultKind is KickResultKind.Touchback20 or KickResultKind.Touchback35)
        {
            return MathF.Max(0, 100 - los);
        }

        float landing = OwnYards(kick.LandingSpotMeters.X, play.StartingSituation.AttackSign);
        float final = OwnYards(kick.FinalSpotXMeters, play.StartingSituation.AttackSign);
        float end = landing is > 0 and < 100 ? landing : final;
        return Math.Clamp(end - los, 0, 100);
    }

    private static bool PuntEndsInsideTwenty(ExhibitionPlayCommit play, KickOutcomeSnapshot kick)
    {
        if (kick.ResultKind == KickResultKind.Blocked)
        {
            return false;
        }

        float landing = OwnYards(kick.LandingSpotMeters.X, play.StartingSituation.AttackSign);
        float final = OwnYards(kick.FinalSpotXMeters, play.StartingSituation.AttackSign);
        float end = landing is > 0 and < 100 ? landing : final;
        return end is >= 80 and < 100;
    }

    private static float WorldX(float yardsFromOwnGoal, int attackSign) =>
        (yardsFromOwnGoal - 50f) * YardMeters * attackSign;

    private static float OwnYards(float worldX, int attackSign) =>
        50f + worldX * attackSign / YardMeters;

    private static TeamSide Other(TeamSide team) => team == TeamSide.Home ? TeamSide.Away : TeamSide.Home;

    private TeamAccumulator Team(TeamSide team) => team == TeamSide.Home ? _home : _away;

    private void CreditPlayer(TeamSide team, PlayerId player, Action<PlayerAccumulator> credit)
    {
        if (player.Value <= 0)
        {
            return;
        }

        player = RosterIdentity(player);
        if (!_players.TryGetValue((team, player.Value), out PlayerAccumulator? accumulator))
        {
            accumulator = new PlayerAccumulator(team, player);
            _players.Add((team, player.Value), accumulator);
        }

        credit(accumulator);
    }

    /// <summary>
    /// Maps a play-local id (offense slots first, then defense) to the roster player who filled that slot, so a
    /// player's line accumulates across every snap they take. Without lineups the play-local id is kept.
    /// </summary>
    private PlayerId RosterIdentity(PlayerId playLocal)
    {
        if (_creditingPlay is not { } play || play.OffenseLineup.IsDefaultOrEmpty || play.DefenseLineup.IsDefaultOrEmpty)
        {
            return playLocal;
        }

        int slot = playLocal.Value - 1;
        int offenseCount = play.OffenseLineup.Length;
        if (slot < offenseCount)
        {
            return play.OffenseLineup[slot].PlayerId;
        }

        slot -= offenseCount;
        return slot < play.DefenseLineup.Length ? play.DefenseLineup[slot].PlayerId : playLocal;
    }

    private sealed class TeamAccumulator(TeamSide team)
    {
        public TeamSide Team { get; } = team;
        public int FirstDowns { get; set; }
        public int ThirdDownAttempts { get; set; }
        public int ThirdDownConversions { get; set; }
        public int FourthDownAttempts { get; set; }
        public int FourthDownConversions { get; set; }
        public float NetPassingYards { get; set; }
        public float RushingYards { get; set; }
        public int Penalties { get; set; }
        public float PenaltyYards { get; set; }
        public long TimeOfPossessionTicks { get; set; }
        public int Plays { get; set; }
        public int PassAttempts { get; set; }
        public int PassCompletions { get; set; }
        public int RushAttempts { get; set; }
        public int InterceptionsThrown { get; set; }
        public int FumblesLost { get; set; }
        public int Sacks { get; set; }
        public int FieldGoalAttempts { get; set; }
        public int FieldGoalsMade { get; set; }
        public float LongestFieldGoalYards { get; set; }
        public int ExtraPointAttempts { get; set; }
        public int ExtraPointsMade { get; set; }
        public int Punts { get; set; }
        public float PuntYards { get; set; }
        public int PuntsInsideTwenty { get; set; }
        public int Kickoffs { get; set; }
        public int KickoffTouchbacks { get; set; }
        public int KickoffReturns { get; set; }
        public float KickoffReturnYards { get; set; }
        public int PuntReturns { get; set; }
        public float PuntReturnYards { get; set; }
        public int ReturnTouchdowns { get; set; }
        public float ReturnYards { get; set; }

        public void Clear()
        {
            FirstDowns = 0;
            ThirdDownAttempts = 0;
            ThirdDownConversions = 0;
            FourthDownAttempts = 0;
            FourthDownConversions = 0;
            NetPassingYards = 0;
            RushingYards = 0;
            Penalties = 0;
            PenaltyYards = 0;
            TimeOfPossessionTicks = 0;
            Plays = 0;
            PassAttempts = 0;
            PassCompletions = 0;
            RushAttempts = 0;
            InterceptionsThrown = 0;
            FumblesLost = 0;
            Sacks = 0;
            FieldGoalAttempts = 0;
            FieldGoalsMade = 0;
            LongestFieldGoalYards = 0;
            ExtraPointAttempts = 0;
            ExtraPointsMade = 0;
            Punts = 0;
            PuntYards = 0;
            PuntsInsideTwenty = 0;
            Kickoffs = 0;
            KickoffTouchbacks = 0;
            KickoffReturns = 0;
            KickoffReturnYards = 0;
            PuntReturns = 0;
            PuntReturnYards = 0;
            ReturnTouchdowns = 0;
            ReturnYards = 0;
        }

        public TeamGameStats ToRecord() => new(Team, FirstDowns, ThirdDownAttempts, ThirdDownConversions,
            FourthDownAttempts, FourthDownConversions, NetPassingYards + RushingYards, NetPassingYards,
            RushingYards, InterceptionsThrown + FumblesLost, Penalties, PenaltyYards, TimeOfPossessionTicks,
            Plays, PassAttempts, PassCompletions, RushAttempts, InterceptionsThrown, FumblesLost, Sacks,
            FieldGoalAttempts, FieldGoalsMade, ExtraPointAttempts, ExtraPointsMade, Punts, PuntYards, ReturnYards);

        public TeamSpecialTeamsStats ToSpecialTeams() => new(Team, Kickoffs, KickoffTouchbacks, KickoffReturns,
            KickoffReturnYards, Punts, PuntYards, PuntsInsideTwenty, PuntReturns, PuntReturnYards,
            FieldGoalAttempts, FieldGoalsMade, LongestFieldGoalYards, ExtraPointAttempts, ExtraPointsMade,
            ReturnTouchdowns);
    }

    private sealed class PlayerAccumulator(TeamSide team, PlayerId player)
    {
        public TeamSide Team { get; } = team;
        public PlayerId Player { get; } = player;
        public int PassAttempts { get; set; }
        public int PassCompletions { get; set; }
        public float PassingYards { get; set; }
        public int PassingTouchdowns { get; set; }
        public int InterceptionsThrown { get; set; }
        public int SacksTaken { get; set; }
        public float SackYardsLost { get; set; }
        public int RushAttempts { get; set; }
        public float RushingYards { get; set; }
        public int RushingTouchdowns { get; set; }
        public int Targets { get; set; }
        public int Receptions { get; set; }
        public float ReceivingYards { get; set; }
        public int ReceivingTouchdowns { get; set; }
        public int Tackles { get; set; }
        public int TacklesForLoss { get; set; }
        public float Sacks { get; set; }
        public int PassDeflections { get; set; }
        public int Interceptions { get; set; }
        public int ForcedFumbles { get; set; }
        public int Fumbles { get; set; }
        public int FumblesLost { get; set; }
        public int FumbleRecoveries { get; set; }
        public int Penalties { get; set; }
        public float PenaltyYards { get; set; }

        public PlayerGameStats ToRecord() => new(Team, Player, PassAttempts, PassCompletions, PassingYards,
            PassingTouchdowns, InterceptionsThrown, SacksTaken, SackYardsLost, RushAttempts, RushingYards,
            RushingTouchdowns, Targets, Receptions, ReceivingYards, ReceivingTouchdowns, Tackles,
            TacklesForLoss, Sacks, PassDeflections, Interceptions, ForcedFumbles, Fumbles, FumblesLost,
            FumbleRecoveries, Penalties: Penalties, PenaltyYards: PenaltyYards);
    }

    private sealed class DriveAccumulator(
        int driveNumber, TeamSide team, int startQuarter, int startRemainingTicks, float startYardLine)
    {
        public int DriveNumber { get; } = driveNumber;
        public TeamSide Team { get; } = team;
        public int StartQuarter { get; } = startQuarter;
        public int StartRemainingTicks { get; } = startRemainingTicks;
        public float StartYardLine { get; } = startYardLine;
        public int Plays { get; set; }
        public float Yards { get; set; }
        public long TimeOfPossessionTicks { get; set; }
        public int Points { get; set; }
    }
}

/// <summary>
/// Team-scoped kicking and return totals. The authoritative commit stream does not identify a kicker or
/// returner, so these values deliberately stay separate from <see cref="PlayerGameStats"/>.
/// </summary>
public sealed record TeamSpecialTeamsStats(
    TeamSide Team,
    int Kickoffs,
    int KickoffTouchbacks,
    int KickoffReturns,
    float KickoffReturnYards,
    int Punts,
    float PuntYards,
    int PuntsInsideTwenty,
    int PuntReturns,
    float PuntReturnYards,
    int FieldGoalAttempts,
    int FieldGoalsMade,
    float LongestFieldGoalYards,
    int ExtraPointAttempts,
    int ExtraPointsMade,
    int ReturnTouchdowns);

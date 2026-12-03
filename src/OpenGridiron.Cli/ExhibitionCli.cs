// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Stats;
using OpenGridiron.Simulation.Strategy;
using OpenGridiron.Simulation.Teams;

namespace OpenGridiron.Cli;

/// <summary>
/// Headless M6 exhibition harness: one deterministic game, seeded parallel batches across the four fictional
/// teams with live-tick and throughput measurements, and an exact two-run replay verifier. Every reported
/// number is derived from committed match state, the event stream or the box score; nothing is authored here.
/// </summary>
internal static class ExhibitionCli
{
    private const string ReportFormat = "opengridiron.exhibition-batch";
    private const int ReportFormatVersion = 1;
    private const int TickRate = ExhibitionMatch.TickRateHz;
    private const int AdministrativeSlackSeconds = 1800;
    private const int DefaultQuarterSeconds = 900;
    private const int MaximumGames = 10_000;
    private const int MaximumParallelism = 64;
    private const int HistogramBucketMicroseconds = 100;
    private const int MaximumHistogramBucket = 1_000;

    private static readonly string[] TeamIds =
    [
        "ironworks-forge",
        "cascadia-timber",
        "sunbelt-zephyrs",
        "harbor-sentinels"
    ];

    private static readonly Lazy<CoachBook> CoachBookCache =
        new(LoadCoachBook, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly (string Home, string Away)[] MatchupRotation =
    [
        ("ironworks-forge", "cascadia-timber"),
        ("sunbelt-zephyrs", "harbor-sentinels"),
        ("ironworks-forge", "sunbelt-zephyrs"),
        ("cascadia-timber", "harbor-sentinels"),
        ("ironworks-forge", "harbor-sentinels"),
        ("cascadia-timber", "sunbelt-zephyrs"),
        ("cascadia-timber", "ironworks-forge"),
        ("harbor-sentinels", "sunbelt-zephyrs"),
        ("sunbelt-zephyrs", "ironworks-forge"),
        ("harbor-sentinels", "cascadia-timber"),
        ("harbor-sentinels", "ironworks-forge"),
        ("sunbelt-zephyrs", "cascadia-timber")
    ];

    public static int Run(IReadOnlyList<string> arguments, TextWriter stdout)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(stdout);

        CliArguments args = CliArguments.Parse(
            arguments,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "--home", "--away", "--seed", "--quarter-seconds", "--json", "--coach", "--difficulty",
                "--home-difficulty", "--away-difficulty", "--format"
            },
            new HashSet<string>(StringComparer.Ordinal) { "--no-ot", "--summary" });
        if (args.Positionals.Count != 0)
        {
            throw new CliUsageException("exhibition accepts options only.");
        }

        string home = Team(args.Optional("--home"), "ironworks-forge", "--home");
        string away = Team(args.Optional("--away"), "cascadia-timber", "--away");
        RejectSameTeam(home, away);
        ulong seed = args.ULong("--seed", 42);
        int quarterSeconds = args.Int("--quarter-seconds", DefaultQuarterSeconds, 120, 900);
        bool overtime = !args.Has("--no-ot");
        string coachMode = CoachMode(args.Optional("--coach"));
        ISituationalAiCoach? coach = CreateCoach(coachMode, home, away);
        Difficulty difficulty = Difficulties(args);
        RulesetDefinition rules;
        try
        {
            rules = RulesetCatalog.ForScrimmage(FieldLayout.ParseScrimmageFormat(args.Optional("--format") ?? "pro"));
        }
        catch (ArgumentException error)
        {
            throw new CliUsageException(error.Message);
        }

        GameRun run = RunGame(0, home, away, seed, quarterSeconds, overtime, coach, difficulty, collectTicks: true,
            ruleset: rules);
        if (!run.Completed || run.Error is not null)
        {
            string detail = run.Bundle is { } stuck
                ? string.Create(CultureInfo.InvariantCulture,
                    $" phase={stuck.Match.Snapshot.Phase} quarter={stuck.Match.Snapshot.GameClock.Quarter} " +
                    $"remaining={stuck.Match.Snapshot.GameClock.RemainingTicks} tick={stuck.Match.Snapshot.GameTick.Value} " +
                    $"plays={stuck.Match.Snapshot.PlayNumber} score={stuck.Match.Snapshot.Score.HomeScore}-" +
                    $"{stuck.Match.Snapshot.Score.AwayScore}")
                : string.Empty;
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"EXHIBITION_FAILED home={home} away={away} seed={seed} coach={coachMode} " +
                $"reason={run.Error ?? "game did not reach Final"}{detail}"));
            run.Bundle?.Dispose();
            return CliExitCodes.VerificationFailed;
        }

        using ExhibitionSessionBundle bundle = run.Bundle!;
        ExhibitionSnapshot final = bundle.Match.Snapshot;
        ExhibitionBoxScore box = run.BoxScore!;
        string json = GameReportExporter.ExportJson(box, final, bundle.HomeTeam, bundle.AwayTeam);
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"EXHIBITION_OK home={home} away={away} coach={coachMode} {difficulty} " +
            $"score={box.Score.HomeScore}-{box.Score.AwayScore} " +
            $"plays={final.PlayNumber} ticks={final.GameTick.Value} hash={final.StateHash}"));

        if (args.Has("--summary"))
        {
            stdout.WriteLine(GameReportExporter.FormatSummaryText(box, final, bundle.HomeTeam, bundle.AwayTeam));
        }

        if (args.Optional("--json") is { } path)
        {
            BoundedFile.WriteAtomic(path, Encoding.UTF8.GetBytes(json + Environment.NewLine));
            stdout.WriteLine($"EXHIBITION_JSON path={path} bytes={Encoding.UTF8.GetByteCount(json)}");
        }

        return CliExitCodes.Success;
    }

    public static int RunBatch(IReadOnlyList<string> arguments, TextWriter stdout)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(stdout);

        CliArguments args = CliArguments.Parse(
            arguments,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "--games", "--seed-start", "--quarter-seconds", "--parallel", "--json", "--coach", "--difficulty",
                "--home-difficulty", "--away-difficulty", "--plays-csv"
            },
            new HashSet<string>(StringComparer.Ordinal));
        if (args.Positionals.Count != 0)
        {
            throw new CliUsageException("exhibition-batch accepts options only.");
        }

        int games = args.Int("--games", 100, 1, MaximumGames);
        ulong seedStart = args.ULong("--seed-start", 1000);
        int quarterSeconds = args.Int("--quarter-seconds", DefaultQuarterSeconds, 120, 900);
        int parallel = args.Int("--parallel", Math.Min(Environment.ProcessorCount, MaximumParallelism), 1,
            MaximumParallelism);
        string coachMode = CoachMode(args.Optional("--coach"));
        Difficulty difficulty = Difficulties(args);
        string? playsCsv = args.Optional("--plays-csv");
        if (seedStart > ulong.MaxValue - (ulong)(games - 1))
        {
            throw new CliUsageException("--seed-start plus the game count overflows the seed range.");
        }

        var runs = new GameRun[games];
        long wallStart = Stopwatch.GetTimestamp();
        try
        {
            Parallel.For(0, games, new ParallelOptions { MaxDegreeOfParallelism = parallel }, index =>
            {
                (string home, string away) = Matchup(index);
                runs[index] = RunGame(index, home, away, seedStart + (ulong)index, quarterSeconds,
                    overtime: true, CreateCoach(coachMode, home, away), difficulty, collectTicks: false,
                    collectSnaps: playsCsv is not null);
            });
        }
        catch (AggregateException error)
        {
            Exception inner = error.Flatten().InnerExceptions[0];
            stdout.WriteLine($"EXHIBITION_BATCH_FAILED games={games} error={inner.GetType().Name}: {inner.Message}");
            return CliExitCodes.InternalError;
        }

        TimeSpan wall = Stopwatch.GetElapsedTime(wallStart);
        BatchSummary summary = Summarize(runs, games, seedStart, quarterSeconds, parallel, coachMode, wall);
        WriteBatch(stdout, summary);
        WriteSides(stdout, runs, difficulty);

        if (args.Optional("--json") is { } path)
        {
            string json = CliJson.SerializeResult(summary.Report);
            BoundedFile.WriteAtomic(path, Encoding.UTF8.GetBytes(json + Environment.NewLine));
            stdout.WriteLine($"EXHIBITION_BATCH_JSON path={path} bytes={Encoding.UTF8.GetByteCount(json)}");
        }

        if (playsCsv is not null)
        {
            WritePlaysCsv(playsCsv, runs, stdout);
        }

        return summary.Report.Ok ? CliExitCodes.Success : CliExitCodes.VerificationFailed;
    }

    public static int RunReplay(IReadOnlyList<string> arguments, TextWriter stdout)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(stdout);

        CliArguments args = CliArguments.Parse(
            arguments,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "--home", "--away", "--seed", "--quarter-seconds", "--coach", "--difficulty",
                "--home-difficulty", "--away-difficulty"
            },
            new HashSet<string>(StringComparer.Ordinal));
        if (args.Positionals.Count != 0)
        {
            throw new CliUsageException("exhibition-replay accepts options only.");
        }

        string home = Team(args.Optional("--home"), "ironworks-forge", "--home");
        string away = Team(args.Optional("--away"), "cascadia-timber", "--away");
        RejectSameTeam(home, away);
        ulong seed = args.ULong("--seed", 42);
        int quarterSeconds = args.Int("--quarter-seconds", DefaultQuarterSeconds, 120, 900);
        string coachMode = CoachMode(args.Optional("--coach"));
        Difficulty difficulty = Difficulties(args);

        var config = new ExhibitionConfig(home, away, ControlMode.Ai, ControlMode.Ai,
            RulesetCatalog.Pro2025, seed, quarterSeconds, OvertimeEnabled: true)
        {
            HomeDifficulty = difficulty.Home,
            AwayDifficulty = difficulty.Away
        };
        using ExhibitionSessionBundle first = ExhibitionFactory.Create(config,
            CreateCoach(coachMode, home, away));
        using ExhibitionSessionBundle second = ExhibitionFactory.Create(config,
            CreateCoach(coachMode, home, away));
        long limit = MaximumTicks(quarterSeconds, overtime: true);

        for (long tick = 0; tick < limit; tick++)
        {
            ExhibitionCommit a = first.Match.AdvanceOneTick();
            ExhibitionCommit b = second.Match.AdvanceOneTick();
            if (!string.Equals(a.After.StateHash, b.After.StateHash, StringComparison.Ordinal) ||
                !EventKeys(a.Events).SequenceEqual(EventKeys(b.Events)))
            {
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"EXHIBITION_REPLAY_FAILED home={home} away={away} seed={seed} coach={coachMode} " +
                    $"tick={a.After.GameTick.Value} first={a.After.StateHash} second={b.After.StateHash}"));
                return CliExitCodes.VerificationFailed;
            }

            if (a.After.Phase == ExhibitionPhase.Final)
            {
                break;
            }
        }

        ExhibitionSnapshot firstFinal = first.Match.Snapshot;
        ExhibitionSnapshot secondFinal = second.Match.Snapshot;
        if (firstFinal.Phase != ExhibitionPhase.Final || secondFinal.Phase != ExhibitionPhase.Final)
        {
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"EXHIBITION_REPLAY_FAILED home={home} away={away} seed={seed} coach={coachMode} reason=game did not reach Final"));
            return CliExitCodes.VerificationFailed;
        }

        ExhibitionBoxScore firstBox = first.Stats.BuildBoxScore();
        ExhibitionBoxScore secondBox = second.Stats.BuildBoxScore();
        string firstJson = GameReportExporter.ExportJson(firstBox, firstFinal, first.HomeTeam, first.AwayTeam);
        string secondJson = GameReportExporter.ExportJson(secondBox, secondFinal, second.HomeTeam, second.AwayTeam);
        if (!string.Equals(firstFinal.StateHash, secondFinal.StateHash, StringComparison.Ordinal) ||
            firstFinal.Score.HomeScore != secondFinal.Score.HomeScore ||
            firstFinal.Score.AwayScore != secondFinal.Score.AwayScore ||
            !string.Equals(firstJson, secondJson, StringComparison.Ordinal))
        {
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"EXHIBITION_REPLAY_FAILED home={home} away={away} seed={seed} coach={coachMode} reason=final state, score or box score differ"));
            return CliExitCodes.VerificationFailed;
        }

        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"EXHIBITION_REPLAY_OK home={home} away={away} seed={seed} coach={coachMode} {difficulty} " +
            $"score={firstFinal.Score.HomeScore}-{firstFinal.Score.AwayScore} " +
            $"plays={firstFinal.PlayNumber} ticks={firstFinal.GameTick.Value} hash={firstFinal.StateHash}"));
        return CliExitCodes.Success;
    }

    private static (string Home, string Away) Matchup(int index)
    {
        int slot = index % MatchupRotation.Length;
        return MatchupRotation[slot];
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "One failed batch game is recorded and reported without hiding other completed games.")]
    private static GameRun RunGame(int index, string home, string away, ulong seed, int quarterSeconds,
        bool overtime, ISituationalAiCoach? coach, Difficulty difficulty, bool collectTicks,
        bool collectSnaps = false, RulesetDefinition? ruleset = null)
    {
        var histogram = new LiveTickHistogram();
        var fieldGoals = new List<FieldGoalAttempt>();
        List<string>? snaps = collectSnaps ? [] : null;
        ExhibitionSessionBundle? bundle = null;
        try
        {
            var config = new ExhibitionConfig(home, away, ControlMode.Ai, ControlMode.Ai,
                ruleset ?? RulesetCatalog.Pro2025, seed, quarterSeconds, overtime)
            {
                HomeDifficulty = difficulty.Home,
                AwayDifficulty = difficulty.Away
            };
            bundle = ExhibitionFactory.Create(config, coach, useSituationalCoach: coach is not null);
            long limit = MaximumTicks(quarterSeconds, overtime);
            bool completed = false;
            for (long tick = 0; tick < limit; tick++)
            {
                long tickStart = Stopwatch.GetTimestamp();
                ExhibitionCommit commit = bundle.Match.AdvanceOneTick();
                if (commit.Before.Phase == ExhibitionPhase.LivePlay)
                {
                    histogram.Add(Stopwatch.GetElapsedTime(tickStart).TotalMicroseconds);
                }

                if (commit.Play is { } play)
                {
                    CollectFieldGoal(play, fieldGoals);
                    if (snaps is not null && SnapRow(index, seed, home, away, difficulty, commit.Before, play) is { } row)
                    {
                        snaps.Add(row);
                    }
                }

                if (commit.After.Phase == ExhibitionPhase.Final)
                {
                    completed = true;
                    break;
                }
            }

            ExhibitionSnapshot final = bundle.Match.Snapshot;
            ExhibitionBoxScore box = bundle.Stats.BuildBoxScore();
            return new GameRun
            {
                Index = index,
                Home = home,
                Away = away,
                Seed = seed,
                Completed = completed,
                Ticks = (int)Math.Min(final.GameTick.Value, int.MaxValue),
                HomeScore = final.Score.HomeScore,
                AwayScore = final.Score.AwayScore,
                FinalHash = final.StateHash,
                BoxScore = collectTicks ? box : null,
                Bundle = collectTicks ? bundle : null,
                Histogram = histogram,
                FieldGoals = fieldGoals,
                Snaps = snaps ?? [],
                HomeStats = TeamTotals.From(box.Home),
                AwayStats = TeamTotals.From(box.Away),
                Drives = box.Drives.Length,
                DrivePlays = box.Drives.Sum(static drive => (long)drive.Plays),
                DriveTicks = box.Drives.Sum(static drive => drive.TimeOfPossessionTicks),
                Touchdowns = box.ScoringPlays.Count(static play => play.Kind == ScoringKind.Touchdown),
                FieldGoalsMade = box.ScoringPlays.Count(static play => play.Kind == ScoringKind.FieldGoal),
                ExtraPointsMade = box.ScoringPlays.Count(static play => play.Kind == ScoringKind.ExtraPoint),
                TwoPointConversions = box.ScoringPlays.Count(static play =>
                    play.Kind is ScoringKind.TwoPoint or ScoringKind.DefensiveTwoPoint),
                Safeties = box.ScoringPlays.Count(static play => play.Kind == ScoringKind.Safety)
            };
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            bundle?.Dispose();
            return new GameRun
            {
                Index = index,
                Home = home,
                Away = away,
                Seed = seed,
                Completed = false,
                Error = $"{exception.GetType().Name}: {exception.Message}",
                Histogram = histogram,
                FieldGoals = fieldGoals
            };
        }
        finally
        {
            if (!collectTicks)
            {
                bundle?.Dispose();
            }
        }
    }

    private static void CollectFieldGoal(ExhibitionPlayCommit play, List<FieldGoalAttempt> fieldGoals)
    {
        if (play.Kick?.Kind != KickKind.FieldGoal)
        {
            return;
        }

        float distance = 100 - play.StartingSituation.LineOfScrimmageYardsFromOwnGoal + 10;
        bool made = play.Ruling.ScoringKind == ScoringKind.FieldGoal;
        fieldGoals.Add(new FieldGoalAttempt((int)MathF.Round(distance, MidpointRounding.AwayFromZero), made));
    }

    private const string PlaysCsvHeader =
        "game,seed,offense,defense,offense_level,defense_level,offense_call,defense_call,offense_family," +
        "offense_concepts,coverage_family,coverage_look,quarter,remaining_seconds,down,yards_to_gain," +
        "line_of_scrimmage,yards,success,first_down,outcome,touchdown,turnover,sack,completion,pass_released," +
        "release_ticks,sack_ticks,penalties,tackle_attempts,tackles_broken,tackles_missed,yards_after_catch,pass_depth,pass_result,catch_separation";

    /// <summary>
    /// One committed scrimmage snap as a CSV row, or null for kicks, tries and kickoffs. Success follows the
    /// film ledger: 40% of the distance on first down, 60% on second, the line to gain on third or fourth; an
    /// offensive touchdown always succeeds and a turnover never does. Every field is read from committed state.
    /// </summary>
    private static string? SnapRow(int index, ulong seed, string home, string away, Difficulty difficulty,
        ExhibitionSnapshot before, ExhibitionPlayCommit play)
    {
        DownDistanceState start = play.StartingSituation;
        if (play.Kick is not null || start.IsTryAttempt || start.IsKickoff ||
            before.SelectedOffensePlayId is not { } offenseCall || before.SelectedDefensePlayId is not { } defenseCall)
        {
            return null;
        }

        CoachBook book = CoachBookCache.Value;
        PlayDefinition? offensePlay = book.Offense.FirstOrDefault(p => string.Equals(p.Id, offenseCall, StringComparison.Ordinal));
        PlayDefinition? defensePlay = book.Defense.FirstOrDefault(p => string.Equals(p.Id, defenseCall, StringComparison.Ordinal));
        (string offenseFamily, string concepts) = offensePlay is null ? ("", "") : CallClassification.Offense(offensePlay);
        (string coverageFamily, string look) = defensePlay is null ? ("", "") : CallClassification.Defense(defensePlay);

        PlayRuling ruling = play.Ruling;
        bool offenseHome = play.Offense == TeamSide.Home;
        bool touchdown = ruling.ScoringKind == ScoringKind.Touchdown && ruling.ScoringTeam == play.Offense;
        bool turnover = ruling.PossessionChanged && ruling.OutcomeKind is PlayOutcomeKind.Interception or
            PlayOutcomeKind.Fumble;
        float yards = ruling.YardsGained + 0f;
        float need = start.Down switch { 1 => 0.4f, 2 => 0.6f, _ => 1f } * start.YardsToGain;
        bool success = !turnover && (touchdown || ruling.FirstDownEarned || yards >= need);
        // Scrimmage plays start with the ball in the quarterback's hands when no snap exchange is simulated, so
        // the play's first committed snapshot is the snap unless a snap event says otherwise.
        long snapTick = play.History.IsDefaultOrEmpty ? -1 : play.History[0].Tick.Value;
        bool snapSeen = false;
        long releaseTick = -1;
        long sackTick = -1;
        long catchTick = -1;
        long arrivalTick = -1;
        string passResult = "";
        PlayerId catcher = default;
        int tackleAttempts = 0;
        int tacklesBroken = 0;
        int tacklesMissed = 0;
        foreach (SimulationEvent simulationEvent in play.SimulationEvents)
        {
            switch (simulationEvent.Kind)
            {
                case SimulationEventKind.SnapCompleted when !snapSeen:
                    snapTick = simulationEvent.Tick.Value;
                    snapSeen = true;
                    break;
                case SimulationEventKind.PassReleased when releaseTick < 0:
                    releaseTick = simulationEvent.Tick.Value;
                    break;
                case SimulationEventKind.QuarterbackSacked when sackTick < 0:
                    sackTick = simulationEvent.Tick.Value;
                    break;
                case SimulationEventKind.CatchCompleted when catchTick < 0:
                    catchTick = simulationEvent.Tick.Value;
                    catcher = simulationEvent.PlayerId;
                    arrivalTick = arrivalTick < 0 ? catchTick : arrivalTick;
                    passResult = passResult.Length == 0 ? nameof(SimulationEventKind.CatchCompleted) : passResult;
                    break;
                case SimulationEventKind.CatchFailed or SimulationEventKind.PassDefended or
                    SimulationEventKind.Interception or SimulationEventKind.BallGrounded
                    when passResult.Length == 0 && releaseTick >= 0:
                    arrivalTick = arrivalTick < 0 ? simulationEvent.Tick.Value : arrivalTick;
                    passResult = simulationEvent.Kind.ToString();
                    break;
                case SimulationEventKind.CatchOpportunity when arrivalTick < 0 && releaseTick >= 0:
                    arrivalTick = simulationEvent.Tick.Value;
                    break;
                case SimulationEventKind.TackleAttempted:
                    tackleAttempts++;
                    break;
                case SimulationEventKind.TackleBroken:
                    tacklesBroken++;
                    break;
                case SimulationEventKind.TackleMissed:
                    tacklesMissed++;
                    break;
            }
        }

        string afterCatch = "";
        string catchSeparation = "";
        if (catchTick >= 0 && !play.History.IsDefaultOrEmpty)
        {
            MatchSnapshot? atCatch = play.History.FirstOrDefault(h => h.Tick.Value == catchTick);
            MatchSnapshot last = play.History[^1];
            PlayerSnapshot? caught = atCatch?.Players.FirstOrDefault(p => p.PlayerId == catcher);
            PlayerSnapshot? ended = last.Players.FirstOrDefault(p => p.PlayerId == catcher);
            if (caught is not null && ended is not null)
            {
                float meters = start.AttackSign * (ended.PositionMeters.X - caught.PositionMeters.X);
                afterCatch = (meters / FootballUnits.MetersPerYard).ToString("0.##", CultureInfo.InvariantCulture);
                float nearest = atCatch!.Players.Where(p => p.TeamId != caught.TeamId)
                    .Min(p => new Vector2(p.PositionMeters.X - caught.PositionMeters.X,
                        p.PositionMeters.Y - caught.PositionMeters.Y).Length());
                catchSeparation = nearest.ToString("0.##", CultureInfo.InvariantCulture);
            }
        }

        // Depth of the ball past the line when it reached a receiver, defender or the ground.
        string passDepth = "";
        if (arrivalTick >= 0 && play.History.FirstOrDefault(h => h.Tick.Value == arrivalTick)?.Passing?.Ball is { } ball)
        {
            float lineX = (start.LineOfScrimmageYardsFromOwnGoal - 50f) * (float)FootballUnits.MetersPerYard * start.AttackSign;
            float depth = start.AttackSign * (ball.PositionMeters.X - lineX) / (float)FootballUnits.MetersPerYard;
            passDepth = depth.ToString("0.#", CultureInfo.InvariantCulture);
        }

        static string Ticks(long snap, long tick) =>
            snap >= 0 && tick >= 0 ? (tick - snap).ToString(CultureInfo.InvariantCulture) : "";
        static int Bit(bool value) => value ? 1 : 0;

        return string.Create(CultureInfo.InvariantCulture,
            $"{index},{seed},{(offenseHome ? home : away)},{(offenseHome ? away : home)}," +
            $"{DifficultyName(offenseHome ? difficulty.Home : difficulty.Away)},{DifficultyName(offenseHome ? difficulty.Away : difficulty.Home)}," +
            $"{offenseCall},{defenseCall},{offenseFamily},{concepts},{coverageFamily},{look}," +
            $"{before.GameClock.Quarter},{before.GameClock.RemainingTicks / TickRate},{start.Down},{start.YardsToGain:0.#}," +
            $"{start.LineOfScrimmageYardsFromOwnGoal:0.#},{yards:0.##},{Bit(success)},{Bit(ruling.FirstDownEarned)}," +
            $"{ruling.OutcomeKind},{Bit(touchdown)},{Bit(turnover)},{Bit(sackTick >= 0)},{Bit(ruling.Completion)}," +
            $"{Bit(releaseTick >= 0)},{Ticks(snapTick, releaseTick)},{Ticks(snapTick, sackTick)},{ruling.Penalties.Length}," +
            $"{tackleAttempts},{tacklesBroken},{tacklesMissed},{afterCatch},{passDepth},{passResult},{catchSeparation}");
    }

    private static void WritePlaysCsv(string path, GameRun[] runs, TextWriter stdout)
    {
        var builder = new StringBuilder(PlaysCsvHeader).Append('\n');
        int rows = 0;
        foreach (GameRun run in runs)
        {
            foreach (string row in run.Snaps)
            {
                builder.Append(row).Append('\n');
                rows++;
            }
        }

        byte[] bytes = Encoding.UTF8.GetBytes(builder.ToString());
        BoundedFile.WriteAtomic(path, bytes);
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"EXHIBITION_BATCH_PLAYS path={path} rows={rows} bytes={bytes.Length}"));
    }

    private static BatchSummary Summarize(GameRun[] runs, int games, ulong seedStart, int quarterSeconds,
        int parallel, string coachMode, TimeSpan wall)
    {
        var globalHistogram = new LiveTickHistogram();
        var fieldGoals = new List<FieldGoalAttempt>();
        var teams = TeamIds.ToDictionary(static id => id,
            static id => new MutableTeam(id), StringComparer.Ordinal);
        int completed = 0;
        int errors = 0;
        long totalTicks = 0;
        long drivePlays = 0;
        long driveTicks = 0;
        int drives = 0;
        int touchdowns = 0;
        int fieldGoalsMade = 0;
        int extraPointsMade = 0;
        int twoPointConversions = 0;
        int safeties = 0;

        var teamStats = new TeamTotals();
        foreach (GameRun run in runs)
        {
            if (run.Completed)
            {
                completed++;
            }

            if (run.Error is not null)
            {
                errors++;
            }

            totalTicks += run.Ticks;
            drivePlays += run.DrivePlays;
            driveTicks += run.DriveTicks;
            drives += run.Drives;
            touchdowns += run.Touchdowns;
            fieldGoalsMade += run.FieldGoalsMade;
            extraPointsMade += run.ExtraPointsMade;
            twoPointConversions += run.TwoPointConversions;
            safeties += run.Safeties;
            globalHistogram.Merge(run.Histogram);
            fieldGoals.AddRange(run.FieldGoals);
            teamStats.Add(run.HomeStats, run.HomeScore);
            teamStats.Add(run.AwayStats, run.AwayScore);

            MutableTeam home = teams[run.Home];
            MutableTeam away = teams[run.Away];
            home.Games++;
            away.Games++;
            home.PointsFor += run.HomeScore;
            home.PointsAgainst += run.AwayScore;
            away.PointsFor += run.AwayScore;
            away.PointsAgainst += run.HomeScore;
            if (run.HomeScore > run.AwayScore)
            {
                home.Wins++;
            }
            else if (run.AwayScore > run.HomeScore)
            {
                away.Wins++;
            }
        }

        double seconds = wall.TotalSeconds;
        double teamGames = Math.Max(1, completed * 2);
        int fgUnder40Attempts = fieldGoals.Count(static fg => fg.Distance < 40);
        int fgUnder40Made = fieldGoals.Count(static fg => fg.Distance < 40 && fg.Made);
        int fgMidAttempts = fieldGoals.Count(static fg => fg.Distance is >= 40 and < 50);
        int fgMidMade = fieldGoals.Count(static fg => fg.Distance is >= 40 and < 50 && fg.Made);
        int fgLongAttempts = fieldGoals.Count(static fg => fg.Distance >= 50);
        int fgLongMade = fieldGoals.Count(static fg => fg.Distance >= 50 && fg.Made);

        var report = new ExhibitionBatchReport
        {
            Format = ReportFormat,
            FormatVersion = ReportFormatVersion,
            Command = "exhibition-batch",
            Ok = completed == games && errors == 0,
            Request = new ExhibitionBatchRequest(games, seedStart, seedStart + (ulong)(games - 1), quarterSeconds,
                parallel, coachMode, OvertimeEnabled: true),
            Completion = new ExhibitionBatchCompletion(completed, games - completed, errors,
                games == 0 ? 0 : 100.0 * completed / games),
            Performance = new ExhibitionBatchPerformance(
                seconds,
                seconds <= 0 ? 0 : completed / seconds,
                seconds <= 0 ? 0 : totalTicks / seconds,
                totalTicks,
                completed == 0 ? 0 : totalTicks / (double)completed / TickRate,
                completed == 0 ? 0 : totalTicks / (double)completed,
                globalHistogram.PercentileMicroseconds(0.50),
                globalHistogram.PercentileMicroseconds(0.95),
                globalHistogram.PercentileMicroseconds(0.99),
                globalHistogram.Total),
            Offense = new ExhibitionBatchOffense(
                completed == 0 ? 0 : (teamStats.PointsFor / teamGames),
                teamStats.RushAttempts == 0 ? 0 : (double)teamStats.RushingYards / teamStats.RushAttempts,
                teamStats.PassAttempts == 0 ? 0 : (double)teamStats.PassCompletions / teamStats.PassAttempts,
                teamStats.PassAttempts + teamStats.Sacks == 0
                    ? 0
                    : (double)teamStats.Sacks / (teamStats.PassAttempts + teamStats.Sacks),
                teamGames == 0 ? 0 : teamStats.Turnovers / teamGames,
                teamGames == 0 ? 0 : teamStats.Penalties / teamGames,
                completed == 0 ? 0 : (teamStats.Plays / (double)completed),
                completed == 0 ? 0 : teamStats.PassAttempts / (double)completed,
                completed == 0 ? 0 : teamStats.RushAttempts / (double)completed,
                drives == 0 ? 0 : drivePlays / (double)drives,
                drives == 0 ? 0 : driveTicks / (double)drives / TickRate,
                completed == 0 ? 0 : touchdowns / (double)completed,
                completed == 0 ? 0 : fieldGoalsMade / (double)completed,
                completed == 0 ? 0 : extraPointsMade / (double)completed,
                completed == 0 ? 0 : twoPointConversions / (double)completed,
                completed == 0 ? 0 : safeties / (double)completed),
            FieldGoals =
            [
                new ExhibitionFieldGoalBucket("<40", fgUnder40Attempts, fgUnder40Made,
                    Rate(fgUnder40Made, fgUnder40Attempts)),
                new ExhibitionFieldGoalBucket("40-49", fgMidAttempts, fgMidMade, Rate(fgMidMade, fgMidAttempts)),
                new ExhibitionFieldGoalBucket("50+", fgLongAttempts, fgLongMade, Rate(fgLongMade, fgLongAttempts))
            ],
            Teams =
            [
                .. TeamIds.Select(id =>
                {
                    MutableTeam team = teams[id];
                    return new ExhibitionTeamSummary(id, team.Games, team.Wins,
                        team.Games == 0 ? 0 : (double)team.Wins / team.Games,
                        team.Games == 0 ? 0 : team.PointsFor / (double)team.Games,
                        team.Games == 0 ? 0 : team.PointsAgainst / (double)team.Games,
                        team.Games == 0 ? 0 : (team.PointsFor - team.PointsAgainst) / (double)team.Games);
                })
            ],
            Games =
            [
                .. runs.Select(static run => new ExhibitionGameSummary(
                    run.Index, run.Home, run.Away, run.Seed, run.HomeScore, run.AwayScore, run.Ticks,
                    run.Completed, run.Error, run.FinalHash))
            ],
            Digest = ComputeDigest(runs)
        };

        return new BatchSummary(report, completed, errors, globalHistogram.Total, seconds);
    }

    private static void WriteBatch(TextWriter stdout, BatchSummary summary)
    {
        ExhibitionBatchReport report = summary.Report;
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"EXHIBITION_BATCH games={report.Request.Games} completed={report.Completion.Completed} " +
            $"deadlocks={report.Completion.Deadlocks} errors={report.Completion.Errors} " +
            $"coach={report.Request.Coach} " +
            $"completion={report.Completion.CompletionPercent:F1}% " +
            $"ppg={report.Offense.PointsPerTeamGame:F2} yards_rush={report.Offense.YardsPerRush:F2} " +
            $"completion_pct={report.Offense.CompletionRate * 100:F1}% sack_rate={report.Offense.SackRate * 100:F1}% " +
            $"turnovers={report.Offense.TurnoversPerTeamGame:F2} penalties={report.Offense.PenaltiesPerTeamGame:F2} " +
            $"plays={report.Offense.PlaysPerGame:F1} pass={report.Offense.PassAttemptsPerGame:F1} " +
            $"rush={report.Offense.RushAttemptsPerGame:F1}"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"EXHIBITION_BATCH_SPECTRUM fg_under_40={report.FieldGoals[0].Made}/{report.FieldGoals[0].Attempts} " +
            $"({report.FieldGoals[0].Rate * 100:F1}%) fg_40_49={report.FieldGoals[1].Made}/{report.FieldGoals[1].Attempts} " +
            $"({report.FieldGoals[1].Rate * 100:F1}%) fg_50_plus={report.FieldGoals[2].Made}/{report.FieldGoals[2].Attempts} " +
            $"({report.FieldGoals[2].Rate * 100:F1}%) drive_plays={report.Offense.DrivePlays:F1} " +
            $"drive_seconds={report.Offense.DriveSeconds:F1} td={report.Offense.TouchdownsPerGame:F2} " +
            $"fg={report.Offense.FieldGoalsPerGame:F2} pat={report.Offense.ExtraPointsPerGame:F2} " +
            $"two_pt={report.Offense.TwoPointConversionsPerGame:F2} safety={report.Offense.SafetiesPerGame:F2}"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"EXHIBITION_BATCH_PERF wall_seconds={report.Performance.WallSeconds:F3} " +
            $"games_sec={report.Performance.GamesPerSecond:F2} ticks_sec={report.Performance.TicksPerSecond:F0} " +
            $"avg_game_ticks={report.Performance.AverageGameTicks:F0} " +
            $"avg_game_seconds={report.Performance.AverageGameSeconds:F1} " +
            $"p50_us={report.Performance.P50Microseconds:F1} p95_us={report.Performance.P95Microseconds:F1} " +
            $"p99_us={report.Performance.P99Microseconds:F1} live_ticks={report.Performance.LiveTicks} " +
            $"digest={report.Digest}"));
        foreach (ExhibitionTeamSummary team in report.Teams)
        {
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"EXHIBITION_TEAM id={team.Id} games={team.Games} wins={team.Wins} win_rate={team.WinRate:F3} " +
                $"ppg={team.PointsPerGame:F2} papg={team.PointsAgainstPerGame:F2} diff={team.PointDifferential:F2}"));
        }

        if (report.Ok)
        {
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"EXHIBITION_BATCH_OK games={report.Request.Games} completed={report.Completion.Completed} " +
                $"deadlocks=0 errors=0 coach={report.Request.Coach} " +
                $"wall_seconds={report.Performance.WallSeconds:F3} " +
                $"digest={report.Digest}"));
        }
        else
        {
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"EXHIBITION_BATCH_FAILED games={report.Request.Games} completed={report.Completion.Completed} " +
                $"deadlocks={report.Completion.Deadlocks} errors={report.Completion.Errors}"));
        }
    }

    /// <summary>
    /// Difficulty for each computer-controlled side: <c>--difficulty</c> sets both, and <c>--home-difficulty</c>
    /// or <c>--away-difficulty</c> override one side. The default is the reference level, pro.
    /// </summary>
    private static Difficulty Difficulties(CliArguments args)
    {
        AiDifficulty both = ParseDifficulty(args.Optional("--difficulty"), AiDifficulty.Pro, "--difficulty");
        return new Difficulty(
            ParseDifficulty(args.Optional("--home-difficulty"), both, "--home-difficulty"),
            ParseDifficulty(args.Optional("--away-difficulty"), both, "--away-difficulty"));
    }

    private static AiDifficulty ParseDifficulty(string? value, AiDifficulty fallback, string option) => value switch
    {
        null => fallback,
        "rookie" => AiDifficulty.Rookie,
        "pro" => AiDifficulty.Pro,
        "all-pro" => AiDifficulty.AllPro,
        "legend" => AiDifficulty.Legend,
        _ => throw new CliUsageException($"Option '{option}' must be rookie, pro, all-pro or legend.")
    };

    internal static string DifficultyName(AiDifficulty difficulty) => difficulty switch
    {
        AiDifficulty.Rookie => "rookie",
        AiDifficulty.AllPro => "all-pro",
        AiDifficulty.Legend => "legend",
        _ => "pro"
    };

    /// <summary>Results by configured side, so a harder side can be measured against an easier one.</summary>
    private static void WriteSides(TextWriter stdout, GameRun[] runs, Difficulty difficulty)
    {
        GameRun[] done = runs.Where(static run => run is { Completed: true, Error: null }).ToArray();
        int homeWins = done.Count(static run => run.HomeScore > run.AwayScore);
        int awayWins = done.Count(static run => run.AwayScore > run.HomeScore);
        double games = Math.Max(1, done.Length);
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"EXHIBITION_BATCH_SIDES {difficulty} games={done.Length} home_wins={homeWins} away_wins={awayWins} " +
            $"ties={done.Length - homeWins - awayWins} home_ppg={done.Sum(static run => run.HomeScore) / games:F2} " +
            $"away_ppg={done.Sum(static run => run.AwayScore) / games:F2}"));
    }

    private readonly record struct Difficulty(AiDifficulty Home, AiDifficulty Away)
    {
        public override string ToString() => $"difficulty={DifficultyName(Home)}/{DifficultyName(Away)}";
    }

    private static string CoachMode(string? value) => value switch
    {
        null or "situational" => "situational",
        "baseline" => "baseline",
        _ => throw new CliUsageException("Option '--coach' must be baseline or situational.")
    };

    private static SituationalCoach? CreateCoach(string mode, string home, string away) =>
        mode == "baseline"
            ? null
            : new SituationalCoach(
                new Dictionary<TeamSide, TeamDefinition>
                {
                    [TeamSide.Home] = CoachBookCache.Value.Catalog.Get(home),
                    [TeamSide.Away] = CoachBookCache.Value.Catalog.Get(away)
                },
                CoachBookCache.Value.Offense.ToDictionary(static p => p.Id, StringComparer.Ordinal),
                CoachBookCache.Value.Defense.ToDictionary(static p => p.Id, StringComparer.Ordinal),
                new OpponentAdaptationTracker());

    private static CoachBook LoadCoachBook()
    {
        string baseDirectory = ExhibitionFactory.FindDefaultContentBaseDirectory();
        TeamCatalog catalog = TeamCatalog.LoadDirectory(Path.Combine(baseDirectory, "teams"));
        (ImmutableArray<PlayDefinition> offense, ImmutableArray<PlayDefinition> defense) =
            ExhibitionFactory.LoadScrimmagePlaybooks(Path.Combine(baseDirectory, "plays"));
        return new CoachBook(catalog, offense, defense);
    }

    private static string Team(string? value, string fallback, string option)
    {
        string id = value ?? fallback;
        if (!TeamIds.Contains(id, StringComparer.Ordinal))
        {
            throw new CliUsageException(
                $"Option '{option}' must be one of {string.Join(", ", TeamIds)}.");
        }

        return id;
    }

    private static void RejectSameTeam(string home, string away)
    {
        if (string.Equals(home, away, StringComparison.Ordinal))
        {
            throw new CliUsageException("--home and --away must name different teams.");
        }
    }

    private static long MaximumTicks(int quarterSeconds, bool overtime) =>
        ((long)quarterSeconds * 4 + (overtime ? RulesetCatalog.Pro2025.OvertimePeriodLengthSeconds : 0) +
            AdministrativeSlackSeconds) * TickRate;

    private static double Rate(int numerator, int denominator) =>
        denominator == 0 ? 0 : numerator / (double)denominator;

    private static IEnumerable<(long Tick, int Ordinal, ExhibitionEventKind Kind, TeamSide? Team, string? Detail,
        PlayOutcomeKind? Outcome, ScoringKind? Scoring, int Points, float Yards, bool PossessionChanged,
        PenaltyKind? Penalty, TeamSide? PenaltyTeam, float PenaltyYards)> EventKeys(
        IEnumerable<ExhibitionEvent> events) => events.Select(static fact =>
        (
            fact.Tick.Value,
            fact.Ordinal,
            fact.Kind,
            fact.Team,
            fact.Detail,
            fact.Ruling?.OutcomeKind,
            fact.Ruling?.ScoringKind,
            fact.Ruling?.PointsAwarded ?? 0,
            fact.Ruling?.YardsGained ?? 0,
            fact.Ruling?.PossessionChanged ?? false,
            fact.Penalty?.Kind,
            fact.Penalty?.OffendingTeam,
            fact.Penalty?.Yardage ?? 0
        ));

    private static string ComputeDigest(GameRun[] runs)
    {
        var text = new StringBuilder();
        foreach (GameRun run in runs)
        {
            text.Append(run.Index.ToString(CultureInfo.InvariantCulture)).Append(':')
                .Append(run.Seed.ToString(CultureInfo.InvariantCulture)).Append(':')
                .Append(run.HomeScore.ToString(CultureInfo.InvariantCulture)).Append('-')
                .Append(run.AwayScore.ToString(CultureInfo.InvariantCulture)).Append(':')
                .Append(run.FinalHash).Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private sealed class LiveTickHistogram
    {
        private readonly long[] _buckets = new long[MaximumHistogramBucket + 1];

        public long Total { get; private set; }

        public void Add(double microseconds)
        {
            int bucket = microseconds <= 0
                ? 0
                : Math.Min(MaximumHistogramBucket, (int)(microseconds / HistogramBucketMicroseconds));
            _buckets[bucket]++;
            Total++;
        }

        public void Merge(LiveTickHistogram other)
        {
            for (int index = 0; index < _buckets.Length; index++)
            {
                _buckets[index] += other._buckets[index];
            }

            Total += other.Total;
        }

        public double PercentileMicroseconds(double percentile)
        {
            if (Total == 0)
            {
                return 0;
            }

            long rank = (long)Math.Ceiling(percentile * (Total - 1));
            long cumulative = 0;
            for (int index = 0; index < _buckets.Length; index++)
            {
                cumulative += _buckets[index];
                if (cumulative > rank)
                {
                    return index * HistogramBucketMicroseconds;
                }
            }

            return MaximumHistogramBucket * HistogramBucketMicroseconds;
        }
    }

    private sealed record FieldGoalAttempt(int Distance, bool Made);

    private sealed record CoachBook(TeamCatalog Catalog, ImmutableArray<PlayDefinition> Offense,
        ImmutableArray<PlayDefinition> Defense);

    private sealed class GameRun
    {
        public required int Index { get; init; }
        public required string Home { get; init; }
        public required string Away { get; init; }
        public required ulong Seed { get; init; }
        public bool Completed { get; init; }
        public int Ticks { get; init; }
        public int HomeScore { get; init; }
        public int AwayScore { get; init; }
        public string FinalHash { get; init; } = string.Empty;
        public string? Error { get; init; }
        public ExhibitionBoxScore? BoxScore { get; init; }
        public ExhibitionSessionBundle? Bundle { get; init; }
        public required LiveTickHistogram Histogram { get; init; }
        public required IReadOnlyList<FieldGoalAttempt> FieldGoals { get; init; }
        public IReadOnlyList<string> Snaps { get; init; } = [];
        public TeamTotals HomeStats { get; init; } = new();
        public TeamTotals AwayStats { get; init; } = new();
        public int Drives { get; init; }
        public long DrivePlays { get; init; }
        public long DriveTicks { get; init; }
        public int Touchdowns { get; init; }
        public int FieldGoalsMade { get; init; }
        public int ExtraPointsMade { get; init; }
        public int TwoPointConversions { get; init; }
        public int Safeties { get; init; }
    }

    private sealed record TeamTotals
    {
        public int Plays { get; private set; }
        public int PassAttempts { get; private set; }
        public int PassCompletions { get; private set; }
        public int RushAttempts { get; private set; }
        public int RushingYards { get; private set; }
        public int Sacks { get; private set; }
        public int Turnovers { get; private set; }
        public int Penalties { get; private set; }
        public long PointsFor { get; private set; }

        public static TeamTotals From(TeamGameStats stats) => new()
        {
            Plays = stats.Plays,
            PassAttempts = stats.PassAttempts,
            PassCompletions = stats.PassCompletions,
            RushAttempts = stats.RushAttempts,
            RushingYards = (int)MathF.Round(stats.RushingYards),
            Sacks = stats.Sacks,
            Turnovers = stats.Turnovers,
            Penalties = stats.Penalties
        };

        public void Add(TeamTotals other, int pointsFor)
        {
            Plays += other.Plays;
            PassAttempts += other.PassAttempts;
            PassCompletions += other.PassCompletions;
            RushAttempts += other.RushAttempts;
            RushingYards += other.RushingYards;
            Sacks += other.Sacks;
            Turnovers += other.Turnovers;
            Penalties += other.Penalties;
            PointsFor += pointsFor;
        }
    }

    private sealed class MutableTeam(string id)
    {
        public string Id { get; } = id;
        public int Games { get; set; }
        public int Wins { get; set; }
        public long PointsFor { get; set; }
        public long PointsAgainst { get; set; }
    }

    private sealed record BatchSummary(ExhibitionBatchReport Report, int Completed, int Errors, long LiveTicks,
        double WallSeconds);

    private sealed record ExhibitionBatchReport
    {
        public required string Format { get; init; }
        public required int FormatVersion { get; init; }
        public required string Command { get; init; }
        public required bool Ok { get; init; }
        public required ExhibitionBatchRequest Request { get; init; }
        public required ExhibitionBatchCompletion Completion { get; init; }
        public required ExhibitionBatchPerformance Performance { get; init; }
        public required ExhibitionBatchOffense Offense { get; init; }
        public required IReadOnlyList<ExhibitionFieldGoalBucket> FieldGoals { get; init; }
        public required IReadOnlyList<ExhibitionTeamSummary> Teams { get; init; }
        public required IReadOnlyList<ExhibitionGameSummary> Games { get; init; }
        public required string Digest { get; init; }
    }

    private sealed record ExhibitionBatchRequest(int Games, ulong SeedStart, ulong SeedEnd, int QuarterSeconds,
        int Parallelism, string Coach, bool OvertimeEnabled);

    private sealed record ExhibitionBatchCompletion(int Completed, int Deadlocks, int Errors, double CompletionPercent);

    private sealed record ExhibitionBatchPerformance(double WallSeconds, double GamesPerSecond, double TicksPerSecond,
        long TotalTicks, double AverageGameSeconds, double AverageGameTicks, double P50Microseconds,
        double P95Microseconds, double P99Microseconds, long LiveTicks);

    private sealed record ExhibitionBatchOffense(
        double PointsPerTeamGame,
        double YardsPerRush,
        double CompletionRate,
        double SackRate,
        double TurnoversPerTeamGame,
        double PenaltiesPerTeamGame,
        double PlaysPerGame,
        double PassAttemptsPerGame,
        double RushAttemptsPerGame,
        double DrivePlays,
        double DriveSeconds,
        double TouchdownsPerGame,
        double FieldGoalsPerGame,
        double ExtraPointsPerGame,
        double TwoPointConversionsPerGame,
        double SafetiesPerGame);

    private sealed record ExhibitionFieldGoalBucket(string Bucket, int Attempts, int Made, double Rate);

    private sealed record ExhibitionTeamSummary(string Id, int Games, int Wins, double WinRate, double PointsPerGame,
        double PointsAgainstPerGame, double PointDifferential);

    private sealed record ExhibitionGameSummary(int Index, string Home, string Away, ulong Seed, int HomeScore,
        int AwayScore, int Ticks, bool Completed, string? Error, string FinalHash);
}

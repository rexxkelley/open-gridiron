// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Intelligence.Coverage;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Strategy;

namespace OpenGridiron.Cli;

/// <summary>
/// Headless M5/P2 statistical calibration and matchup report sweep. For every (offense, defense) pair in the
/// pools it runs a seeded batch of 11v11 play repetitions through <see cref="PlayDrill"/> and derives every
/// reported fact from committed snapshots, events, and read-only <see cref="DiagnosticRead"/> observations. No
/// number is authored by this command: distances come from published player/ball poses, outcome counts come
/// from the committed event stream, engagement times come from <see cref="ContactSnapshot.Engagements"/>, and
/// yardage comes from the last committed offensive ball position relative to the line of scrimmage.
/// </summary>
internal static class CalibrateCli
{
    private const string ReportFormat = "opengridiron.calibrate";
    private const int ReportFormatVersion = 2;
    private const string ReplayTapeFormat = "opengridiron.play-replay";
    private const int ReplayTapeVersion = 1;
    private const int PlayCliMaximumTicks = 900;
    private const int MaximumExportedReplays = 384;
    private const int TickRate = 60;
    private const int MaximumTicks = 1600;
    private const int MaximumSeeds = 500;
    private const int MaximumPoolEntries = 16;
    private const int MaximumRepetitions = 20_000;
    private const double PressureMeters = 2.25;
    private const double PocketMeters = 2.0;
    private const double ShortDepthMeters = 10 * FootballUnits.MetersPerYard;
    private const double DeepDepthMeters = 20 * FootballUnits.MetersPerYard;
    private const double ExplosiveRunYards = 10;
    private const double ExplosivePassYards = 20;
    private const double NoOpponentMeters = 1000;
    private const string DefaultPlaysRoot = "content/base/plays";
    private static readonly Action<PredicateMargin> NoOpMarginObserver = static _ => { };
    private static readonly JsonSerializerOptions ReplayTapeJson = new(CliJson.InputOptions) { IncludeFields = true };

    private static readonly string[] DefaultOffensePool =
    [
        "shotgun-slants",
        "shotgun-verticals",
        "shotgun-levels",
        "shotgun-mesh",
        "shotgun-qb-draw",
        "shotgun-qb-sweep",
        "shotgun-inside-zone",
        "shotgun-outside-zone"
    ];

    private static readonly string[] DefaultDefensePool =
        ["cover1", "cover2", "cover3", "cover1-blitz", "cover3-blitz"];

    private static readonly string[] AbilityProfileNames =
        ["default", "elite-offense", "elite-defense", "mismatch-wr-cb", "weak-ol"];

    private static readonly string[] ReadBucketOrder =
        ["read-1", "read-2", "read-3", "read-4", "read-5", "checkdown", "unknown"];

    public static int Run(IReadOnlyList<string> arguments, TextWriter stdout)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(stdout);

        CliArguments args = CliArguments.Parse(
            arguments,
            new HashSet<string>(StringComparer.Ordinal)
            {
                "--seeds", "--base-seed", "--offense-pool", "--defense-pool", "--plays-root", "--output",
                "--ability-profile", "--hash", "--los-yards", "--attack-sign", "--strength-call",
                "--protection-slide", "--down", "--yards-to-gain", "--replays-dir"
            },
            new HashSet<string>(StringComparer.Ordinal)
            {
                "--json", "--diagnostics", "--paired-seeds", "--coverage-v2", "--full-field"
            });
        if (args.Positionals.Count != 0)
        {
            throw new CliUsageException("calibrate accepts options only.");
        }

        if (args.Has("--coverage-v2") && args.Optional("--defense-pool") is not null)
        {
            throw new CliUsageException("Specify either --defense-pool or --coverage-v2, not both.");
        }

        int seeds = args.Int("--seeds", 40, 1, MaximumSeeds);
        ulong baseSeed = args.ULong("--base-seed", 1000);
        bool pairedSeeds = args.Has("--paired-seeds");
        string root = args.Optional("--plays-root") ?? DefaultPlaysRoot;
        if (string.IsNullOrWhiteSpace(root) || root.Length > 4096)
        {
            throw new CliUsageException("Option '--plays-root' must contain 1 to 4096 characters.");
        }

        string? outputPath = args.Optional("--output");
        if (outputPath is not null && (string.IsNullOrWhiteSpace(outputPath) || outputPath.Length > 4096))
        {
            throw new CliUsageException("Option '--output' must contain 1 to 4096 characters.");
        }

        string? replaysDir = args.Optional("--replays-dir");
        if (replaysDir is not null && (string.IsNullOrWhiteSpace(replaysDir) || replaysDir.Length > 4096))
        {
            throw new CliUsageException("Option '--replays-dir' must contain 1 to 4096 characters.");
        }

        string[] offensePool = args.Optional("--offense-pool") is { } offenseText
            ? ParsePool(offenseText, "--offense-pool")
            : DefaultOffensePool;
        string[] defensePool = args.Has("--coverage-v2")
            ? [.. CoveragePlaybook.Calls.Select(static call => call.Id)]
            : args.Optional("--defense-pool") is { } defenseText
                ? ParsePool(defenseText, "--defense-pool")
                : DefaultDefensePool;
        string abilityProfile = ParseAbilityProfile(args.Optional("--ability-profile"));
        List<SlotAbilityOverride>? abilityOverrides = BuildAbilityOverrides(abilityProfile);
        bool includeDiagnostics = args.Has("--diagnostics");
        string hashSelection = ParseHashSelection(args.Optional("--hash"));
        int attackSign = ParseAttackSign(args.Optional("--attack-sign"));
        double? losYards = ParseLosYards(args.Optional("--los-yards"));
        bool explicitFullField = args.Has("--full-field") || losYards.HasValue || hashSelection != "center" || attackSign != 1;
        float losXMeters = losYards.HasValue
            ? (float)FieldLayout.Reference.YardLineXMeters(losYards.Value, attackSign)
            : 0f;
        float ballSpotYMeters = ResolveBallSpotY(hashSelection, attackSign);
        DefensiveStrengthCall strengthCall = ParseStrengthCall(args.Optional("--strength-call"));
        ProtectionSlide protectionSlide = ParseProtectionSlide(args.Optional("--protection-slide"));
        int down = args.Int("--down", 1, 1, 4);
        int yardsToGain = args.Int("--yards-to-gain", 10, 1, 99);
        double successThresholdYards = SuccessThresholdYards(down, yardsToGain);

        int cellCount = offensePool.Length * defensePool.Length;
        long totalRepetitions = (long)seeds * cellCount;
        if (totalRepetitions > MaximumRepetitions)
        {
            throw new CliUsageException(
                $"{totalRepetitions} repetitions exceed the {MaximumRepetitions} limit; reduce --seeds or the pools.");
        }

        if (replaysDir is not null && cellCount * 3 > MaximumExportedReplays)
        {
            throw new CliUsageException(
                $"--replays-dir supports at most {MaximumExportedReplays} representative replays (3 per matchup; requested {cellCount} matchups).");
        }

        ulong requiredSeedSpan = pairedSeeds ? (ulong)seeds : (ulong)totalRepetitions;
        if (baseSeed > ulong.MaxValue - requiredSeedSpan)
        {
            throw new CliUsageException("--base-seed plus the repetition count overflows the seed range.");
        }

        var fieldCondition = new FieldCondition(
            hashSelection, losYards, losXMeters, ballSpotYMeters, attackSign, explicitFullField,
            strengthCall, protectionSlide, down, yardsToGain, successThresholdYards);

        var definitions = new Dictionary<(string Id, bool Offense), PlayDefinition>();
        PlayDefinition Load(string id, bool offense)
        {
            if (definitions.TryGetValue((id, offense), out PlayDefinition? cached))
            {
                return cached;
            }

            if (!offense && CoveragePlaybook.Find(id) is { } coverageCall)
            {
                definitions[(id, offense)] = coverageCall;
                return coverageCall;
            }

            PlayDefinition definition;
            try
            {
                definition = PlaybookLoader.LoadFile(
                    Path.Combine(root, id + (offense ? ".offense.json" : ".defense.json")));
            }
            catch (IOException error)
            {
                throw new CliUsageException($"Playbook fixture '{id}' could not be read: {error.Message}");
            }
            catch (ArgumentException error)
            {
                throw new CliUsageException($"Invalid playbook fixture '{id}': {error.Message}");
            }

            definitions[(id, offense)] = definition;
            return definition;
        }

        // Load every fixture up front so a bad pool fails before any simulation time is spent.
        var offenses = new Dictionary<string, PlayDefinition>(StringComparer.Ordinal);
        var defenses = new Dictionary<string, PlayDefinition>(StringComparer.Ordinal);
        foreach (string offenseId in offensePool)
        {
            offenses[offenseId] = Load(offenseId, offense: true);
        }

        foreach (string defenseId in defensePool)
        {
            defenses[defenseId] = Load(defenseId, offense: false);
        }

        var repetitions = new List<RepObservation>(checked((int)totalRepetitions));
        var cellObservations = new RepObservation[offensePool.Length, defensePool.Length][];
        var cellSummaries = new CalibrationSummary[offensePool.Length, defensePool.Length];
        var matchups = new List<MatchupCalibration>(cellCount);
        var failures = new List<CalibrationFailure>();
        var diagnostics = includeDiagnostics ? new DiagnosticAccumulator() : null;
        int cellIndex = 0;
        long wallStart = Stopwatch.GetTimestamp();
        long allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        long totalTicks = 0;
        for (int offenseIndex = 0; offenseIndex < offensePool.Length; offenseIndex++)
        {
            string offenseId = offensePool[offenseIndex];
            PlayDefinition offense = offenses[offenseId];
            (string offenseFamily, string offenseConcepts) = CallClassification.Offense(offense);
            for (int defenseIndex = 0; defenseIndex < defensePool.Length; defenseIndex++)
            {
                string defenseId = defensePool[defenseIndex];
                PlayDefinition defense = defenses[defenseId];
                CoverageShell shell = defense.Shell ?? ShellFor(defenseId);
                (string coverageFamily, string coverageLook) = CallClassification.Defense(defense);
                PlayOptions sampleOptions = BuildPlayOptions(
                    offense, defense, shell, baseSeed, abilityOverrides, includeDiagnostics, fieldCondition);
                CoverageMetadata coverageMetadata = InspectCoverage(defenseId, sampleOptions);
                string[] rosterRoles = BuildRosterRoles(offense, defense);
                var cellRepetitions = new List<RepObservation>(seeds);
                ulong seedStart = pairedSeeds ? baseSeed : baseSeed + (ulong)(cellIndex * seeds);
                for (int seedIndex = 0; seedIndex < seeds; seedIndex++)
                {
                    ulong seed = seedStart + (ulong)seedIndex;
                    PlayOptions options = BuildPlayOptions(
                        offense, defense, shell, seed, abilityOverrides, includeDiagnostics, fieldCondition);
                    RepObservation repetition = RunRepetition(
                        offenseId, defenseId, shell, options, rosterRoles, diagnostics);
                    repetitions.Add(repetition);
                    cellRepetitions.Add(repetition);
                    totalTicks += repetition.Ticks;
                    if (!repetition.Ended)
                    {
                        failures.Add(new CalibrationFailure
                        {
                            Offense = offenseId,
                            Defense = defenseId,
                            Seed = seed,
                            Ticks = repetition.Ticks,
                            Reason = $"Repetition did not terminate within {MaximumTicks} ticks."
                        });
                    }
                }

                cellObservations[offenseIndex, defenseIndex] = [.. cellRepetitions];
                CalibrationSummary cellSummary = Summarize(cellRepetitions, down, yardsToGain, successThresholdYards);
                cellSummaries[offenseIndex, defenseIndex] = cellSummary;
                PairedBaselineSummary? pairedBaseline = pairedSeeds && defenseIndex > 0
                    ? BuildPairedBaseline(
                        defensePool[0],
                        cellObservations[offenseIndex, 0],
                        cellSummaries[offenseIndex, 0],
                        cellObservations[offenseIndex, defenseIndex],
                        cellSummary)
                    : null;
                RepresentativeReplay[] representatives = SelectRepresentatives(
                    cellRepetitions, cellSummary, offense, defense, shell, abilityOverrides, fieldCondition,
                    abilityProfile, root, replaysDir);

                matchups.Add(new MatchupCalibration
                {
                    Offense = offenseId,
                    Defense = defenseId,
                    Shell = shell.ToString(),
                    DefenseSource = coverageMetadata.DefenseSource,
                    CoverageV2Active = coverageMetadata.CoverageV2Active,
                    CoverageDistribution = coverageMetadata.Distribution,
                    CoverageInstallDigest = coverageMetadata.InstallDigest,
                    OffenseFamily = offenseFamily,
                    OffenseConcepts = offenseConcepts,
                    CoverageFamily = coverageFamily,
                    CoverageLook = coverageLook,
                    Seeds = seeds,
                    SeedStart = seedStart,
                    SeedEnd = seedStart + (ulong)seeds - 1,
                    Summary = cellSummary,
                    PairedBaseline = pairedBaseline,
                    Representatives = representatives
                });
                cellIndex++;
            }
        }

        TimeSpan wall = Stopwatch.GetElapsedTime(wallStart);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        double seconds = wall.TotalSeconds;
        var performance = new CalibrationPerformance
        {
            Repetitions = repetitions.Count,
            TerminalRepetitions = repetitions.Count(static repetition => repetition.Ended),
            FailedRepetitions = failures.Count,
            TotalTicks = totalTicks,
            WallMilliseconds = wall.TotalMilliseconds,
            TicksPerSecond = seconds <= 0 ? 0 : totalTicks / seconds,
            RepetitionsPerSecond = seconds <= 0 ? 0 : repetitions.Count / seconds,
            AllocatedBytes = allocated,
            BytesPerTick = totalTicks == 0 ? 0 : allocated / (double)totalTicks
        };

        CalibrationSummary overall = Summarize(repetitions, down, yardsToGain, successThresholdYards);
        var byOffense = new List<GroupCalibration>(offensePool.Length);
        foreach (string offenseId in offensePool)
        {
            var group = repetitions.Where(repetition =>
                string.Equals(repetition.Offense, offenseId, StringComparison.Ordinal)).ToArray();
            byOffense.Add(new GroupCalibration
            {
                Group = offenseId,
                Repetitions = group.Length,
                Summary = Summarize(group, down, yardsToGain, successThresholdYards)
            });
        }

        var byDefense = new List<GroupCalibration>(defensePool.Length);
        foreach (string defenseId in defensePool)
        {
            var group = repetitions.Where(repetition =>
                string.Equals(repetition.Defense, defenseId, StringComparison.Ordinal)).ToArray();
            byDefense.Add(new GroupCalibration
            {
                Group = defenseId,
                Repetitions = group.Length,
                Summary = Summarize(group, down, yardsToGain, successThresholdYards)
            });
        }

        var byShell = new List<GroupCalibration>(3);
        foreach (CoverageShell shell in new[] { CoverageShell.Man, CoverageShell.Cover2, CoverageShell.Cover3 })
        {
            var group = repetitions.Where(repetition =>
                string.Equals(repetition.Shell, shell.ToString(), StringComparison.Ordinal)).ToArray();
            if (group.Length == 0)
            {
                continue;
            }

            byShell.Add(new GroupCalibration
            {
                Group = shell.ToString(),
                Repetitions = group.Length,
                Summary = Summarize(group, down, yardsToGain, successThresholdYards)
            });
        }

        string digest = ComputeDigest(overall, matchups, byOffense, byDefense, byShell);
        var report = new CalibrationReport
        {
            Format = ReportFormat,
            FormatVersion = ReportFormatVersion,
            Command = "calibrate",
            Ok = failures.Count == 0,
            Request = new CalibrationRequest
            {
                Seeds = seeds,
                BaseSeed = baseSeed,
                PairedSeeds = pairedSeeds,
                OffensePool = offensePool,
                DefensePool = defensePool,
                CoverageV2Selected = args.Has("--coverage-v2"),
                PlaysRoot = root,
                AbilityProfile = abilityProfile,
                AbilityOverrideCount = abilityOverrides?.Count ?? 0,
                Hash = hashSelection,
                BallSpotYMeters = ballSpotYMeters,
                LineOfScrimmageYards = losYards,
                LineOfScrimmageXMeters = losXMeters,
                AttackSign = attackSign,
                FullField = explicitFullField,
                StrengthCall = strengthCall.ToString(),
                ProtectionSlide = protectionSlide.ToString(),
                Down = down,
                YardsToGain = yardsToGain,
                SuccessThresholdYards = successThresholdYards,
                IncludeDecisionDiagnostics = includeDiagnostics,
                ReplaysDir = replaysDir,
                MatchupCount = cellCount,
                MaximumTicks = MaximumTicks,
                TickRateHz = TickRate
            },
            Performance = performance,
            Overall = overall,
            Matchups = [.. matchups],
            ByOffense = [.. byOffense],
            ByDefense = [.. byDefense],
            ByShell = [.. byShell],
            Digest = digest,
            Diagnostics = diagnostics?.Build(),
            Failures = failures.Count == 0 ? null : [.. failures]
        };

        string json = CliJson.SerializeResult(report);
        if (outputPath is not null)
        {
            BoundedFile.WriteAtomic(outputPath, System.Text.Encoding.UTF8.GetBytes(json + Environment.NewLine));
        }

        if (args.Has("--json"))
        {
            stdout.WriteLine(json);
        }
        else
        {
            WriteHuman(stdout, report);
        }

        return report.Ok ? CliExitCodes.Success : CliExitCodes.VerificationFailed;
    }

    private static RepObservation RunRepetition(
        string offenseId, string defenseId, CoverageShell shell,
        PlayOptions options, string[] rosterRoles, DiagnosticAccumulator? diagnostics)
    {
        MatchRunner runner;
        try
        {
            runner = PlayDrill.Create(options);
        }
        catch (ArgumentException error)
        {
            throw new CliUsageException(
                $"Invalid play options for '{offenseId}' vs '{defenseId}': {error.Message}");
        }

        PlayDefinition offense = options.Offense;
        PlayDefinition committedOffense = PlayDrill.OffenseForField(options);
        SlotMeta[] slotMetas = BuildOffenseSlotMeta(committedOffense);
        bool runPlay = offense.Kind == PlayKind.Run;
        int ticks = 0;
        int passPreparingTick = -1;
        int passReleasedTick = -1;
        int arrivalTick = -1;
        int firstPressureTick = -1;
        int firstPocketBreachTick = -1;
        int firstScrambleTick = -1;
        int passAttempts = 0;
        int completions = 0;
        int catchFailures = 0;
        int passDeflections = 0;
        int interceptions = 0;
        int sackEvents = 0;
        int handoffEvents = 0;
        PassOutcome diagnosticsOutcome = PassOutcome.None;
        CatchReason diagnosticsReason = CatchReason.None;
        int tackleAttempts = 0;
        int tackleBroken = 0;
        int tackleMissed = 0;
        int fumbles = 0;
        int contactEngagements = 0;
        int blockSheds = 0;
        bool decisionScramble = false;
        bool checkDown = false;
        bool quarterbackCrossedLos = false;
        bool quarterbackDowned = false;
        bool offensiveTouchdown = false;
        bool ended = false;
        int lastBallOwnerId = PlayDrill.QuarterbackId.Value;
        double lastOffensiveBallMeters = 0;
        double? nearestAtPreparing = null;
        double? nearestAtRelease = null;
        double? releaseTargetDepth = null;
        double? releaseSeparation = null;
        double? arrivalSeparation = null;
        double? throwDepth = null;
        PlayerId? target = null;
        DecisionTrace preparingDecision = DecisionTrace.None;
        var reads = new List<DiagnosticRead>(4);
        double?[] availableAtRelease = new double?[11];
        var activeEngagements = new Dictionary<(int Blocker, int Defender), long>();
        var engagementSeconds = new List<double>();
        string finalHash;

        using (runner)
        {
            MatchSnapshot snapshot = runner.Snapshot;
            for (int stepIndex = 0; stepIndex < MaximumTicks; stepIndex++)
            {
                StepResult step = runner.AdvanceDiagnosticObservationTick(NoOpMarginObserver, reads.Add);
                ticks++;
                snapshot = step.Snapshot;
                int tick = (int)snapshot.Tick.Value;

                bool preparingNow = false;
                bool releasedNow = false;
                bool arrivalNow = false;
                bool groundedNow = false;
                bool ballOutNow = false;
                foreach (SimulationEvent fact in step.Events)
                {
                    switch (fact.Kind)
                    {
                        case SimulationEventKind.PassPreparing:
                            preparingNow = true;
                            passPreparingTick = tick;
                            break;
                        case SimulationEventKind.PassReleased:
                            releasedNow = true;
                            passAttempts++;
                            break;
                        case SimulationEventKind.CatchCompleted:
                            completions++;
                            arrivalNow = true;
                            break;
                        case SimulationEventKind.CatchFailed:
                            catchFailures++;
                            arrivalNow = true;
                            break;
                        case SimulationEventKind.PassDefended:
                            passDeflections++;
                            arrivalNow = true;
                            break;
                        case SimulationEventKind.Interception:
                            interceptions++;
                            arrivalNow = true;
                            break;
                        case SimulationEventKind.QuarterbackSacked:
                            sackEvents++;
                            break;
                        case SimulationEventKind.HandoffCompleted:
                            handoffEvents++;
                            break;
                        case SimulationEventKind.BallGrounded:
                            groundedNow = true;
                            break;
                        case SimulationEventKind.BallOut:
                            ballOutNow = true;
                            break;
                        case SimulationEventKind.Touchdown:
                            if (fact.PlayerId.Value <= 11)
                            {
                                offensiveTouchdown = true;
                            }

                            break;
                        case SimulationEventKind.BallRecovered:
                            lastBallOwnerId = fact.PlayerId.Value;
                            break;
                        case SimulationEventKind.CarrierDowned:
                            if (fact.PlayerId == PlayDrill.QuarterbackId)
                            {
                                quarterbackDowned = true;
                            }

                            break;
                        case SimulationEventKind.TackleAttempted:
                            tackleAttempts++;
                            break;
                        case SimulationEventKind.TackleBroken:
                            tackleBroken++;
                            break;
                        case SimulationEventKind.TackleMissed:
                            tackleMissed++;
                            break;
                        case SimulationEventKind.FumbleForced:
                            fumbles++;
                            break;
                        case SimulationEventKind.ContactEngaged:
                            contactEngagements++;
                            break;
                        case SimulationEventKind.BlockShed:
                            blockSheds++;
                            break;
                        default:
                            break;
                    }
                }

                PlayerSnapshot? quarterback = FindPlayer(snapshot, PlayDrill.QuarterbackId);
                double nearestDefender = quarterback is null
                    ? NoOpponentMeters
                    : NearestDefenderDistance(snapshot, quarterback);
                if (snapshot.Passing?.Diagnostics.Target is { } currentTarget)
                {
                    target = currentTarget;
                }

                if (snapshot.Passing is { } passingDiagnostics &&
                    passingDiagnostics.Diagnostics.Outcome != PassOutcome.None)
                {
                    diagnosticsOutcome = passingDiagnostics.Diagnostics.Outcome;
                    diagnosticsReason = passingDiagnostics.Diagnostics.Reason;
                }

                if (diagnostics is not null && snapshot.Intelligence?.Diagnostics is { } decisionDiagnostics)
                {
                    foreach (PlayerDecisionDiagnostic diagnostic in decisionDiagnostics)
                    {
                        int slot = diagnostic.Player.Value - 1;
                        if (slot >= 0 && slot < rosterRoles.Length)
                        {
                            diagnostics.Add(rosterRoles[slot], diagnostic.Reason);
                        }
                    }
                }

                if (preparingNow)
                {
                    preparingDecision = snapshot.Intelligence?.BallDecision ?? DecisionTrace.None;
                    if (quarterback is not null)
                    {
                        nearestAtPreparing = nearestDefender;
                    }
                }

                if (releasedNow && quarterback is not null)
                {
                    passReleasedTick = tick;
                    nearestAtRelease = nearestDefender;
                    releaseSeparation = TargetSeparation(snapshot, target);
                    if (target is { } targetId && FindPlayer(snapshot, targetId) is { } receiver)
                    {
                        releaseTargetDepth = RelativeX(options, receiver.PositionMeters.X);
                    }

                    for (int slot = 1; slot < slotMetas.Length; slot++)
                    {
                        if (slotMetas[slot].Eligible &&
                            FindPlayer(snapshot, new PlayerId(slot + 1)) is { } eligibleReceiver)
                        {
                            availableAtRelease[slot] = NearestDefenderDistance(snapshot, eligibleReceiver);
                        }
                    }
                }

                // A contest, first ground contact or boundary is the ball's arrival. The ball pose at that
                // committed tick supplies the depth and the intended receiver supplies the separation.
                if (arrivalNow && arrivalTick < 0 ||
                    passReleasedTick >= 0 && arrivalTick < 0 && (groundedNow || ballOutNow))
                {
                    arrivalTick = tick;
                    if (snapshot.Passing is { } arrivalPassing)
                    {
                        throwDepth = RelativeX(options, arrivalPassing.Ball.PositionMeters.X);
                    }

                    arrivalSeparation = TargetSeparation(snapshot, target);
                }

                if (!runPlay)
                {
                    // Pressure is a dropback fact. Once the ball is released the quarterback can no longer be
                    // sacked, so the first pressure is sampled only up to and including the release tick.
                    if (nearestDefender <= PressureMeters && firstPressureTick < 0 &&
                        (passReleasedTick < 0 || tick <= passReleasedTick))
                    {
                        firstPressureTick = tick;
                    }

                    if (nearestDefender <= PocketMeters && firstPocketBreachTick < 0)
                    {
                        firstPocketBreachTick = tick;
                    }

                    if (snapshot.Intelligence?.BallDecision == DecisionTrace.Scramble)
                    {
                        decisionScramble = true;
                        if (firstScrambleTick < 0)
                        {
                            firstScrambleTick = tick;
                        }
                    }

                    if (snapshot.Intelligence?.BallDecision == DecisionTrace.CheckDown)
                    {
                        checkDown = true;
                    }

                    if (snapshot.Passing?.Ball.Owner is { } owner &&
                        quarterback is not null && owner == quarterback.PlayerId &&
                        RelativeX(options, quarterback.PositionMeters.X) >= 0)
                    {
                        quarterbackCrossedLos = true;
                        if (firstScrambleTick < 0)
                        {
                            firstScrambleTick = tick;
                        }
                    }
                }

                if (snapshot.Passing?.Ball.Owner is { } ballOwner)
                {
                    lastBallOwnerId = ballOwner.Value;
                    if (FindPlayer(snapshot, ballOwner) is { } carrier && carrier.TeamId.Value == 1)
                    {
                        lastOffensiveBallMeters = RelativeX(options, snapshot.Passing.Ball.PositionMeters.X);
                    }
                }

                TrackEngagements(snapshot, tick, activeEngagements, engagementSeconds);
                if (step.Events.Any(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded) ||
                    snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
                {
                    ended = true;
                    break;
                }
            }

            finalHash = runner.ComputeStateHash();
            int terminalTick = (int)snapshot.Tick.Value;
            double quarterbackFinalRelativeX = FindPlayer(snapshot, PlayDrill.QuarterbackId) is { } qbFinal
                ? RelativeX(options, qbFinal.PositionMeters.X)
                : 0;
            bool sack = !runPlay && (sackEvents > 0 ||
                (quarterbackDowned && passReleasedTick < 0 && quarterbackFinalRelativeX < 0));
            bool scrambled = !runPlay && (decisionScramble || quarterbackCrossedLos);
            bool turnover = interceptions > 0 || (fumbles > 0 && lastBallOwnerId > 11);
            double? timeToThrow = passReleasedTick < 0 ? null : passReleasedTick / (double)TickRate;
            double? timeToPressure = firstPressureTick < 0 ? null : firstPressureTick / (double)TickRate;
            double? pocketSeconds = null;
            if (!runPlay)
            {
                int stopTick = terminalTick;
                if (passReleasedTick >= 0)
                {
                    stopTick = Math.Min(stopTick, passReleasedTick);
                }

                if (firstScrambleTick >= 0)
                {
                    stopTick = Math.Min(stopTick, firstScrambleTick);
                }

                if (firstPocketBreachTick >= 0)
                {
                    stopTick = Math.Min(stopTick, firstPocketBreachTick);
                }

                pocketSeconds = stopTick / (double)TickRate;
            }

            if (passAttempts > 0)
            {
                throwDepth ??= releaseTargetDepth;
                if (throwDepth is null && snapshot.Passing is { } endPassing)
                {
                    throwDepth = RelativeX(options, endPassing.Ball.PositionMeters.X);
                }

                arrivalSeparation ??= TargetSeparation(snapshot, target);
            }

            double netYards;
            if (runPlay)
            {
                netYards = lastOffensiveBallMeters / FootballUnits.MetersPerYard;
            }
            else if (passAttempts > 0 && completions == 0)
            {
                // Incompletions, interceptions, deflections and boundary throws gain no offensive yardage.
                netYards = 0;
            }
            else
            {
                netYards = lastOffensiveBallMeters / FootballUnits.MetersPerYard;
            }

            double? pressureAtRelease = nearestAtPreparing is null
                ? nearestAtRelease
                : nearestAtRelease is null
                    ? nearestAtPreparing
                    : Math.Min(nearestAtPreparing.Value, nearestAtRelease.Value);

            string? targetReadKey = ResolveTargetReadKey(
                passAttempts, target, passPreparingTick, preparingDecision, reads);
            int? targetSlot = target is { } thrownTo ? thrownTo.Value - 1 : null;
            bool explosive = !turnover &&
                netYards >= (runPlay || (passAttempts == 0 && !sack) ? ExplosiveRunYards : ExplosivePassYards);
            bool negative = turnover || sack || netYards < 0;
            string outcomeLabel = ClassifyOutcomeLabel(
                runPlay, offensiveTouchdown, interceptions, fumbles, turnover, sack, passAttempts, completions,
                scrambled, diagnosticsOutcome);

            return new RepObservation
            {
                Offense = offenseId,
                Defense = defenseId,
                Shell = shell.ToString(),
                Seed = options.Seed,
                IsRunPlay = runPlay,
                Ended = ended,
                Ticks = ticks,
                TerminalTick = terminalTick,
                FinalHash = finalHash,
                OutcomeLabel = outcomeLabel,
                OffensiveTouchdown = offensiveTouchdown,
                Turnover = turnover,
                Explosive = explosive,
                Negative = negative,
                PassAttempts = passAttempts,
                Completions = completions,
                CatchFailures = catchFailures,
                PassDeflections = passDeflections,
                Interceptions = interceptions,
                Sack = sack,
                SackEvents = sackEvents,
                HandoffEvents = handoffEvents,
                Outcome = diagnosticsOutcome,
                Reason = diagnosticsReason,
                Scrambled = scrambled,
                CheckDown = checkDown,
                TargetSlot = targetSlot,
                TargetReadKey = targetReadKey,
                SlotMetas = slotMetas,
                AvailableSeparationAtRelease = availableAtRelease,
                ThrowDepthMeters = throwDepth,
                PressureAtReleaseMeters = pressureAtRelease,
                ReleaseSeparationMeters = releaseSeparation,
                ArrivalSeparationMeters = arrivalSeparation,
                TimeToThrowSeconds = timeToThrow,
                TimeToPressureSeconds = timeToPressure,
                PocketSeconds = pocketSeconds,
                NetYards = netYards,
                TackleAttempts = tackleAttempts,
                TackleBroken = tackleBroken,
                TackleMissed = tackleMissed,
                Fumbles = fumbles,
                ContactEngagements = contactEngagements,
                BlockSheds = blockSheds,
                CompletedEngagements = engagementSeconds.Count,
                OngoingEngagements = activeEngagements.Count,
                EngagementSeconds = [.. engagementSeconds]
            };
        }
    }

    private static void TrackEngagements(
        MatchSnapshot snapshot, int tick,
        Dictionary<(int Blocker, int Defender), long> active, List<double> completed)
    {
        if (snapshot.Contact is not { } contact)
        {
            return;
        }

        var current = new HashSet<(int Blocker, int Defender)>();
        foreach (EngagementSnapshot engagement in contact.Engagements)
        {
            (int, int) key = (engagement.Blocker.Value, engagement.Defender.Value);
            current.Add(key);
            active.TryAdd(key, engagement.StartedTick.Value);
        }

        if (active.Count == 0)
        {
            return;
        }

        foreach ((int Blocker, int Defender) key in active.Keys.ToArray())
        {
            if (current.Contains(key))
            {
                continue;
            }

            long started = active[key];
            active.Remove(key);
            double seconds = (tick - started) / (double)TickRate;
            if (seconds >= 0)
            {
                completed.Add(seconds);
            }
        }
    }

    private static CalibrationSummary Summarize(
        IReadOnlyList<RepObservation> repetitions, int down, int yardsToGain, double successThresholdYards)
    {
        int plays = repetitions.Count;
        int passPlays = 0;
        int runPlays = 0;
        int terminalPlays = 0;
        int successes = 0;
        int explosiveTotal = 0;
        int negativePlays = 0;
        int touchdowns = 0;
        int turnovers = 0;
        int attempts = 0;
        int completions = 0;
        int catchFailures = 0;
        int passDeflections = 0;
        int interceptions = 0;
        int sacks = 0;
        int sackEvents = 0;
        int handoffs = 0;
        int scrambles = 0;
        int checkDowns = 0;
        int tackleAttempts = 0;
        int tackleBroken = 0;
        int tackleMissed = 0;
        int fumbles = 0;
        int engagements = 0;
        int blockSheds = 0;
        int ongoingEngagements = 0;
        int pressuredDropbacks = 0;
        int stuffed = 0;
        int explosiveRuns = 0;
        int depthAttempts0 = 0;
        int depthAttempts1 = 0;
        int depthAttempts2 = 0;
        int depthCompletions0 = 0;
        int depthCompletions1 = 0;
        int depthCompletions2 = 0;
        int cleanAttempts = 0;
        int cleanCompletions = 0;
        int pressuredAttempts = 0;
        int pressuredCompletions = 0;
        int explosivePasses = 0;
        double depthSum0 = 0;
        double depthSum1 = 0;
        double depthSum2 = 0;
        double cleanPressureSum = 0;
        double pressuredPressureSum = 0;
        double passingYards = 0;
        var timeToThrow = new List<double>();
        var timeToPressure = new List<double>();
        var pocketDuration = new List<double>();
        var releaseSeparation = new List<double>();
        var arrivalSeparation = new List<double>();
        var rushYards = new List<double>();
        var netYards = new List<double>();
        var engagementSeconds = new List<double>();
        var terminalTickValues = new HashSet<int>();
        var yardageValues = new HashSet<long>();
        var passOutcomeCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var passReasonCounts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var readBuckets = new Dictionary<string, TargetAccumulator>(StringComparer.Ordinal);
        var slotBuckets = new SortedDictionary<int, SlotTargetAccumulator>();

        foreach (RepObservation repetition in repetitions)
        {
            if (repetition.OffensiveTouchdown)
            {
                touchdowns++;
            }

            if (repetition.Turnover)
            {
                turnovers++;
            }

            if (!repetition.Turnover && (repetition.OffensiveTouchdown || repetition.NetYards >= successThresholdYards))
            {
                successes++;
            }

            if (repetition.Explosive)
            {
                explosiveTotal++;
            }

            if (repetition.Negative)
            {
                negativePlays++;
            }

            if (repetition.IsRunPlay)
            {
                runPlays++;
                rushYards.Add(repetition.NetYards);
                if (repetition.NetYards <= 0)
                {
                    stuffed++;
                }

                if (repetition.NetYards >= ExplosiveRunYards)
                {
                    explosiveRuns++;
                }
            }
            else
            {
                passPlays++;
                if (repetition.TimeToPressureSeconds is { } pressureTime)
                {
                    timeToPressure.Add(pressureTime);
                    pressuredDropbacks++;
                }

                if (repetition.PocketSeconds is { } pocketSeconds)
                {
                    pocketDuration.Add(pocketSeconds);
                }
            }

            if (repetition.Ended)
            {
                terminalPlays++;
            }

            attempts += repetition.PassAttempts;
            completions += repetition.Completions;
            catchFailures += repetition.CatchFailures;
            passDeflections += repetition.PassDeflections;
            interceptions += repetition.Interceptions;
            sackEvents += repetition.SackEvents;
            handoffs += repetition.HandoffEvents;
            if (repetition.Interceptions > 0)
            {
                passOutcomeCounts["Interception"] = passOutcomeCounts.GetValueOrDefault("Interception") + 1;
            }
            else if (repetition.Outcome != PassOutcome.None)
            {
                string outcome = repetition.Outcome.ToString();
                passOutcomeCounts[outcome] = passOutcomeCounts.GetValueOrDefault(outcome) + 1;
            }

            if (repetition.Reason != CatchReason.None)
            {
                string reason = repetition.Reason.ToString();
                passReasonCounts[reason] = passReasonCounts.GetValueOrDefault(reason) + 1;
            }

            if (repetition.Sack)
            {
                sacks++;
            }

            if (repetition.Scrambled)
            {
                scrambles++;
            }

            if (repetition.CheckDown)
            {
                checkDowns++;
            }

            tackleAttempts += repetition.TackleAttempts;
            tackleBroken += repetition.TackleBroken;
            tackleMissed += repetition.TackleMissed;
            fumbles += repetition.Fumbles;
            engagements += repetition.ContactEngagements;
            blockSheds += repetition.BlockSheds;
            ongoingEngagements += repetition.OngoingEngagements;
            engagementSeconds.AddRange(repetition.EngagementSeconds);
            netYards.Add(repetition.NetYards);
            terminalTickValues.Add(repetition.TerminalTick);
            yardageValues.Add((long)Math.Round(repetition.NetYards * 1000, MidpointRounding.AwayFromZero));

            if (repetition.PassAttempts > 0)
            {
                double depth = repetition.ThrowDepthMeters ?? 0;
                switch (DepthBucket(depth))
                {
                    case 0:
                        depthAttempts0++;
                        depthSum0 += depth;
                        if (repetition.Completions > 0)
                        {
                            depthCompletions0++;
                        }

                        break;
                    case 1:
                        depthAttempts1++;
                        depthSum1 += depth;
                        if (repetition.Completions > 0)
                        {
                            depthCompletions1++;
                        }

                        break;
                    default:
                        depthAttempts2++;
                        depthSum2 += depth;
                        if (repetition.Completions > 0)
                        {
                            depthCompletions2++;
                        }

                        break;
                }

                double pressure = repetition.PressureAtReleaseMeters ?? NoOpponentMeters;
                if (pressure <= PressureMeters)
                {
                    pressuredAttempts++;
                    pressuredPressureSum += pressure;
                    if (repetition.Completions > 0)
                    {
                        pressuredCompletions++;
                    }
                }
                else
                {
                    cleanAttempts++;
                    cleanPressureSum += pressure;
                    if (repetition.Completions > 0)
                    {
                        cleanCompletions++;
                    }
                }

                if (repetition.Completions > 0)
                {
                    passingYards += repetition.NetYards;
                    if (repetition.NetYards >= ExplosivePassYards)
                    {
                        explosivePasses++;
                    }
                }

                if (repetition.TargetReadKey is { } readKey)
                {
                    if (!readBuckets.TryGetValue(readKey, out TargetAccumulator? readAcc))
                    {
                        readAcc = new TargetAccumulator();
                        readBuckets[readKey] = readAcc;
                    }

                    readAcc.AddAttempt(repetition);
                }

                if (repetition.TargetSlot is { } targetSlot)
                {
                    SlotTargetAccumulator slotAcc = GetOrAddSlotAccumulator(slotBuckets, targetSlot, repetition.SlotMetas);
                    slotAcc.Target.AddAttempt(repetition);
                }

                for (int slot = 1; slot < repetition.AvailableSeparationAtRelease.Length; slot++)
                {
                    if (repetition.AvailableSeparationAtRelease[slot] is { } availableSep)
                    {
                        SlotTargetAccumulator slotAcc = GetOrAddSlotAccumulator(slotBuckets, slot, repetition.SlotMetas);
                        slotAcc.AddMeta(repetition.SlotMetas[slot]);
                        slotAcc.AvailableSeparations.Add(availableSep);
                    }
                }
            }

            if (repetition.TimeToThrowSeconds is { } throwTime)
            {
                timeToThrow.Add(throwTime);
            }

            if (repetition.ReleaseSeparationMeters is { } release)
            {
                releaseSeparation.Add(release);
            }

            if (repetition.ArrivalSeparationMeters is { } arrival)
            {
                arrivalSeparation.Add(arrival);
            }
        }

        DistributionSummary netYardDistribution = Distribution(netYards);
        return new CalibrationSummary
        {
            Plays = new PlaySummary
            {
                Plays = plays,
                PassPlays = passPlays,
                RunPlays = runPlays,
                TerminalPlays = terminalPlays,
                TerminalRate = Rate(terminalPlays, plays)
            },
            Outcomes = new OutcomeSummary
            {
                Down = down,
                YardsToGain = yardsToGain,
                SuccessThresholdYards = successThresholdYards,
                Successes = successes,
                SuccessRate = Rate(successes, plays),
                ExplosivePlays = explosiveTotal,
                ExplosiveRate = Rate(explosiveTotal, plays),
                NegativePlays = negativePlays,
                NegativeRate = Rate(negativePlays, plays),
                Touchdowns = touchdowns,
                TouchdownRate = Rate(touchdowns, plays),
                Turnovers = turnovers,
                TurnoverRate = Rate(turnovers, plays)
            },
            Pass = new PassSummary
            {
                Dropbacks = passPlays,
                Attempts = attempts,
                Completions = completions,
                CompletionRate = Rate(completions, attempts),
                Incompletions = attempts - completions - interceptions,
                DropsAndDeflections = catchFailures + passDeflections,
                Interceptions = interceptions,
                InterceptionRatePerAttempt = Rate(interceptions, attempts),
                Sacks = sacks,
                SackEvents = sackEvents,
                SackRatePerDropback = Rate(sacks, passPlays),
                Scrambles = scrambles,
                CheckDowns = checkDowns,
                PressuredDropbacks = pressuredDropbacks,
                PressureRate = Rate(pressuredDropbacks, passPlays)
            },
            TargetShare = SummarizeTargetShare(attempts, readBuckets, slotBuckets),
            CompletionByDepth =
            [
                DepthSummary("behind-short", ShortDepthMeters, depthAttempts0, depthCompletions0, depthSum0),
                DepthSummary("intermediate", DeepDepthMeters, depthAttempts1, depthCompletions1, depthSum1),
                DepthSummary("deep", null, depthAttempts2, depthCompletions2, depthSum2)
            ],
            CompletionByPressure =
            [
                new PressureBucketSummary
                {
                    Bucket = "clean",
                    ThresholdMeters = PressureMeters,
                    Attempts = cleanAttempts,
                    Completions = cleanCompletions,
                    CompletionRate = Rate(cleanCompletions, cleanAttempts),
                    MeanNearestDefenderMeters = cleanAttempts == 0 ? 0 : cleanPressureSum / cleanAttempts
                },
                new PressureBucketSummary
                {
                    Bucket = "pressured",
                    ThresholdMeters = PressureMeters,
                    Attempts = pressuredAttempts,
                    Completions = pressuredCompletions,
                    CompletionRate = Rate(pressuredCompletions, pressuredAttempts),
                    MeanNearestDefenderMeters = pressuredAttempts == 0 ? 0 : pressuredPressureSum / pressuredAttempts
                }
            ],
            PassOutcomes = [.. passOutcomeCounts.Select(pair => new PassOutcomeSummary
            {
                Outcome = pair.Key,
                Count = pair.Value,
                RatePerAttempt = Rate(pair.Value, attempts)
            })],
            PassReasons = [.. passReasonCounts.Select(pair => new PassReasonSummary
            {
                Reason = pair.Key,
                Count = pair.Value
            })],
            TimeToThrow = Distribution(timeToThrow),
            TimeToPressure = Distribution(timeToPressure),
            PocketDuration = Distribution(pocketDuration),
            Separation = new SeparationSummary
            {
                AtRelease = Distribution(releaseSeparation),
                AtArrival = Distribution(arrivalSeparation)
            },
            Rushing = new RushingSummary
            {
                Carries = runPlays,
                YardsPerCarry = Distribution(rushYards),
                Stuffed = stuffed,
                StuffedRate = Rate(stuffed, runPlays),
                Explosive = explosiveRuns,
                ExplosiveRate = Rate(explosiveRuns, runPlays),
                Handoffs = handoffs
            },
            PassingEfficiency = new PassingEfficiencySummary
            {
                Attempts = attempts,
                Completions = completions,
                Yards = passingYards,
                YardsPerAttempt = attempts == 0 ? 0 : passingYards / attempts,
                YardsPerCompletion = completions == 0 ? 0 : passingYards / completions,
                ExplosivePlays = explosivePasses,
                ExplosiveRatePerAttempt = Rate(explosivePasses, attempts)
            },
            Tackling = new TackleSummary
            {
                Attempted = tackleAttempts,
                Broken = tackleBroken,
                BrokenRatePerAttempt = Rate(tackleBroken, tackleAttempts),
                Missed = tackleMissed
            },
            Blocking = new BlockingSummary
            {
                Engagements = engagements,
                CompletedEngagements = engagementSeconds.Count,
                OngoingEngagements = ongoingEngagements,
                DurationSeconds = Distribution(engagementSeconds),
                BlockSheds = blockSheds,
                ShedRate = Rate(blockSheds, engagements)
            },
            Fumbles = new FumbleSummary
            {
                Count = fumbles,
                RatePerPlay = Rate(fumbles, plays)
            },
            Variability = new VariabilitySummary
            {
                UniqueTerminalTicks = terminalTickValues.Count,
                UniqueYardageOutcomes = yardageValues.Count,
                NetYardsStdDev = netYardDistribution.StdDev
            },
            NetYards = netYardDistribution
        };
    }

    private static DepthBucketSummary DepthSummary(
        string bucket, double? upperBoundMeters, int attempts, int completions, double depthSum) => new()
        {
            Bucket = bucket,
            UpperBoundMeters = upperBoundMeters,
            Attempts = attempts,
            Completions = completions,
            CompletionRate = Rate(completions, attempts),
            MeanDepthMeters = attempts == 0 ? 0 : depthSum / attempts
        };

    private static int DepthBucket(double depthMeters) =>
        depthMeters < ShortDepthMeters ? 0 : depthMeters < DeepDepthMeters ? 1 : 2;

    private static DistributionSummary Distribution(List<double> values)
    {
        if (values.Count == 0)
        {
            return new DistributionSummary
            {
                Count = 0,
                Sum = 0,
                Mean = 0,
                Median = 0,
                P25 = 0,
                P75 = 0,
                P90 = 0,
                Min = 0,
                Max = 0,
                StdDev = 0
            };
        }

        double[] sorted = [.. values];
        Array.Sort(sorted);
        double sum = 0;
        foreach (double value in sorted)
        {
            sum += value;
        }

        double mean = sum / sorted.Length;
        double variance = 0;
        foreach (double value in sorted)
        {
            double delta = value - mean;
            variance += delta * delta;
        }

        variance /= sorted.Length;
        return new DistributionSummary
        {
            Count = sorted.Length,
            Sum = sum,
            Mean = mean,
            Median = Percentile(sorted, 0.50),
            P25 = Percentile(sorted, 0.25),
            P75 = Percentile(sorted, 0.75),
            P90 = Percentile(sorted, 0.90),
            Min = sorted[0],
            Max = sorted[^1],
            StdDev = Math.Sqrt(variance)
        };
    }

    private static double Percentile(double[] sorted, double percentile)
    {
        if (sorted.Length == 0)
        {
            return 0;
        }

        if (sorted.Length == 1)
        {
            return sorted[0];
        }

        double rank = percentile * (sorted.Length - 1);
        int lower = (int)Math.Floor(rank);
        int upper = (int)Math.Ceiling(rank);
        return lower == upper
            ? sorted[lower]
            : sorted[lower] + ((sorted[upper] - sorted[lower]) * (rank - lower));
    }

    private static double Rate(int numerator, int denominator) =>
        denominator == 0 ? 0 : numerator / (double)denominator;

    private static double NearestDefenderDistance(MatchSnapshot snapshot, PlayerSnapshot point)
    {
        double nearest = NoOpponentMeters;
        foreach (PlayerSnapshot player in snapshot.Players)
        {
            if (player.TeamId.Value != 2)
            {
                continue;
            }

            double dx = player.PositionMeters.X - point.PositionMeters.X;
            double dy = player.PositionMeters.Y - point.PositionMeters.Y;
            double distance = Math.Sqrt((dx * dx) + (dy * dy));
            if (distance < nearest)
            {
                nearest = distance;
            }
        }

        return nearest;
    }

    private static double? TargetSeparation(MatchSnapshot snapshot, PlayerId? target)
    {
        if (target is not { } targetId || FindPlayer(snapshot, targetId) is not { } receiver)
        {
            return null;
        }

        return NearestDefenderDistance(snapshot, receiver);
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

    private static string[] ParsePool(string text, string option)
    {
        string[] parts = text.Split(',');
        if (parts.Length is 0 or > MaximumPoolEntries)
        {
            throw new CliUsageException(
                $"Option '{option}' must contain 1 to {MaximumPoolEntries} comma-separated fixture ids.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pool = new string[parts.Length];
        for (int index = 0; index < parts.Length; index++)
        {
            string id = parts[index].Trim();
            if (id.Length is 0 or > 64 || !id.All(static character =>
                    char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
            {
                throw new CliUsageException(
                    $"Option '{option}' entry '{parts[index]}' must be 1-64 letters, digits, '-' or '_'.");
            }

            if (!seen.Add(id))
            {
                throw new CliUsageException($"Option '{option}' contains duplicate fixture id '{id}'.");
            }

            pool[index] = id;
        }

        return pool;
    }

    private static string ParseAbilityProfile(string? text)
    {
        string profile = text ?? "default";
        foreach (string candidate in AbilityProfileNames)
        {
            if (string.Equals(profile, candidate, StringComparison.Ordinal))
            {
                return profile;
            }
        }

        throw new CliUsageException(
            "Option '--ability-profile' must be one of default, elite-offense, elite-defense, mismatch-wr-cb or weak-ol.");
    }

    private static List<SlotAbilityOverride>? BuildAbilityOverrides(string profile) => profile switch
    {
        "default" => null,
        "elite-offense" => BuildEliteOffense(),
        "elite-defense" => BuildEliteDefense(),
        "mismatch-wr-cb" => BuildMismatchWideReceiverCorner(),
        "weak-ol" => BuildWeakOffensiveLine(),
        _ => throw new InvalidOperationException($"Unknown ability profile '{profile}'.")
    };

    /// <summary>Upper-body skill contact for elite backs, tight ends and receivers.</summary>
    private static ContactAttributes EliteSkillContact() => new(
        Strength: 0.72f,
        TackleTechnique: 0.62f,
        BlockTechnique: 0.55f,
        ShedTechnique: 0.58f,
        Balance: 0.86f,
        ContactStability: 0.84f,
        TackleReachMeters: 1.12f,
        Grip: 0.78f,
        Anticipation: 0.78f,
        BallSecurity: 0.86f,
        MomentumRetention: 0.82f,
        CollisionRadiusMeters: 0.38f);

    /// <summary>Technique-led blocking for an elite offensive line or tight end.</summary>
    private static ContactAttributes EliteBlockContact() => new(
        Strength: 0.84f,
        TackleTechnique: 0.55f,
        BlockTechnique: 0.9f,
        ShedTechnique: 0.5f,
        Balance: 0.86f,
        ContactStability: 0.86f,
        TackleReachMeters: 1.1f,
        Grip: 0.84f,
        Anticipation: 0.74f,
        BallSecurity: 0.82f,
        MomentumRetention: 0.84f,
        CollisionRadiusMeters: 0.4f);

    private static List<SlotAbilityOverride> BuildEliteOffense()
    {
        var overrides = new List<SlotAbilityOverride>
        {
            new(0,
                Physical: new PlayerPhysicalProperties(103, 6.2f, 8.4f, 5.8f, 7.2f, 7.1f, 1.91f),
                Contact: new ContactAttributes(
                    Strength: 0.62f, TackleTechnique: 0.5f, BlockTechnique: 0.5f, ShedTechnique: 0.5f,
                    Balance: 0.78f, ContactStability: 0.78f, TackleReachMeters: 1.05f, Grip: 0.7f,
                    Anticipation: 0.7f, BallSecurity: 0.84f, MomentumRetention: 0.76f,
                    CollisionRadiusMeters: 0.36f),
                Quarterback: new QuarterbackAttributes(
                    MaximumThrowMetersPerSecond: 36, Accuracy: 0.95f, ReleaseSpeed: 0.92f, Footwork: 0.94f,
                    Mechanics: 0.95f, MovingAccuracy: 0.86f, MovingStrength: 0.9f,
                    OrientationSensitivity: 0.3f, Anticipation: 0.97f),
                Intelligence: new PlayerIntelligenceProfile(
                    Awareness: 0.93f, ReactionSpeed: 0.91f, RiskTolerance: 0.55f, Vision: 0.95f,
                    TechniqueDiscipline: 0.9f)),
            new(1,
                Physical: new PlayerPhysicalProperties(98, 7.1f, 9.8f, 7.8f, 9.2f, 8.8f, 1.78f, 1.1f),
                Contact: EliteSkillContact(),
                Catch: new CatchAttributes(Hands: 0.9f, ReachMeters: 0.96f, Tracking: 0.92f),
                Intelligence: new PlayerIntelligenceProfile(
                    Awareness: 0.84f, ReactionSpeed: 0.86f, RiskTolerance: 0.58f, Vision: 0.85f,
                    TechniqueDiscipline: 0.8f)),
            new(4,
                Physical: new PlayerPhysicalProperties(112, 6.5f, 8.8f, 6.6f, 8f, 7.6f, 1.92f, 1.02f),
                Contact: EliteBlockContact(),
                Catch: new CatchAttributes(Hands: 0.9f, ReachMeters: 0.97f, Tracking: 0.92f),
                Intelligence: new PlayerIntelligenceProfile(
                    Awareness: 0.84f, ReactionSpeed: 0.84f, RiskTolerance: 0.5f, Vision: 0.85f,
                    TechniqueDiscipline: 0.86f))
        };

        int[] receiverSlots = [2, 3, 5];
        foreach (int slot in receiverSlots)
        {
            overrides.Add(new SlotAbilityOverride(
                slot,
                Physical: new PlayerPhysicalProperties(88, 7.4f, 10.2f, 7.2f, 8.4f, 8f, 1.88f),
                Contact: EliteSkillContact(),
                Catch: new CatchAttributes(Hands: 0.95f, ReachMeters: 0.99f, Tracking: 0.96f),
                Intelligence: new PlayerIntelligenceProfile(
                    Awareness: 0.9f, ReactionSpeed: 0.92f, RiskTolerance: 0.55f, Vision: 0.93f,
                    TechniqueDiscipline: 0.86f)));
        }

        int[] lineSlots = [6, 7, 8, 9, 10];
        foreach (int slot in lineSlots)
        {
            overrides.Add(new SlotAbilityOverride(slot, Contact: EliteBlockContact()));
        }

        overrides.Sort(static (left, right) => left.Slot.CompareTo(right.Slot));
        return overrides;
    }

    private static List<SlotAbilityOverride> BuildEliteDefense()
    {
        var overrides = new List<SlotAbilityOverride>();
        int[] rushSlots = [11, 12, 13, 14];
        foreach (int slot in rushSlots)
        {
            overrides.Add(new SlotAbilityOverride(
                slot,
                Physical: new PlayerPhysicalProperties(128, 6.9f, 9.1f, 6.6f, 8f, 7.4f, 1.94f, 1.06f),
                Contact: new ContactAttributes(
                    Strength: 0.9f, TackleTechnique: 0.82f, BlockTechnique: 0.7f, ShedTechnique: 0.9f,
                    Balance: 0.82f, ContactStability: 0.84f, TackleReachMeters: 1.1f, Grip: 0.82f,
                    Anticipation: 0.82f, BallSecurity: 0.8f, MomentumRetention: 0.8f,
                    CollisionRadiusMeters: 0.4f),
                Intelligence: new PlayerIntelligenceProfile(
                    Awareness: 0.82f, ReactionSpeed: 0.85f, RiskTolerance: 0.55f, Vision: 0.82f,
                    TechniqueDiscipline: 0.88f)));
        }

        int[] linebackerSlots = [15, 16];
        foreach (int slot in linebackerSlots)
        {
            overrides.Add(new SlotAbilityOverride(
                slot,
                Physical: new PlayerPhysicalProperties(114, 6.8f, 9f, 6.8f, 8f, 7.8f, 1.9f, 1.05f),
                Contact: new ContactAttributes(
                    Strength: 0.88f, TackleTechnique: 0.9f, BlockTechnique: 0.65f, ShedTechnique: 0.85f,
                    Balance: 0.82f, ContactStability: 0.84f, TackleReachMeters: 1.1f, Grip: 0.85f,
                    Anticipation: 0.86f, BallSecurity: 0.82f, MomentumRetention: 0.82f,
                    CollisionRadiusMeters: 0.39f),
                Intelligence: new PlayerIntelligenceProfile(
                    Awareness: 0.88f, ReactionSpeed: 0.88f, RiskTolerance: 0.58f, Vision: 0.88f,
                    TechniqueDiscipline: 0.9f)));
        }

        int[] coverageSlots = [17, 18, 19, 20, 21];
        foreach (int slot in coverageSlots)
        {
            overrides.Add(new SlotAbilityOverride(
                slot,
                Physical: new PlayerPhysicalProperties(88, 7.4f, 10.1f, 7.4f, 8.6f, 8.4f, 1.88f),
                Contact: new ContactAttributes(
                    Strength: 0.62f, TackleTechnique: 0.78f, BlockTechnique: 0.5f, ShedTechnique: 0.58f,
                    Balance: 0.82f, ContactStability: 0.8f, TackleReachMeters: 1.08f, Grip: 0.78f,
                    Anticipation: 0.82f, BallSecurity: 0.8f, MomentumRetention: 0.78f,
                    CollisionRadiusMeters: 0.36f),
                Intelligence: new PlayerIntelligenceProfile(
                    Awareness: 0.9f, ReactionSpeed: 0.92f, RiskTolerance: 0.55f, Vision: 0.94f,
                    TechniqueDiscipline: 0.88f)));
        }

        return overrides;
    }

    private static List<SlotAbilityOverride> BuildMismatchWideReceiverCorner()
    {
        var overrides = new List<SlotAbilityOverride>();
        int[] receiverSlots = [2, 3, 5];
        foreach (int slot in receiverSlots)
        {
            overrides.Add(new SlotAbilityOverride(
                slot,
                Physical: new PlayerPhysicalProperties(90, 7.6f, 10.4f, 7.6f, 8.8f, 8.4f, 1.9f),
                Contact: EliteSkillContact(),
                Catch: new CatchAttributes(Hands: 0.97f, ReachMeters: 1.02f, Tracking: 0.98f),
                Intelligence: new PlayerIntelligenceProfile(
                    Awareness: 0.94f, ReactionSpeed: 0.94f, RiskTolerance: 0.6f, Vision: 0.96f,
                    TechniqueDiscipline: 0.88f)));
        }

        int[] cornerSlots = [17, 18, 19];
        foreach (int slot in cornerSlots)
        {
            overrides.Add(new SlotAbilityOverride(
                slot,
                Physical: new PlayerPhysicalProperties(82, 5.6f, 7f, 4.6f, 5.2f, 5.4f, 1.84f),
                Contact: new ContactAttributes(
                    Strength: 0.42f, TackleTechnique: 0.38f, BlockTechnique: 0.45f, ShedTechnique: 0.35f,
                    Balance: 0.5f, ContactStability: 0.48f, TackleReachMeters: 0.95f, Grip: 0.45f,
                    Anticipation: 0.45f, BallSecurity: 0.6f, MomentumRetention: 0.5f,
                    CollisionRadiusMeters: 0.34f),
                Intelligence: new PlayerIntelligenceProfile(
                    Awareness: 0.48f, ReactionSpeed: 0.5f, RiskTolerance: 0.5f, Vision: 0.48f,
                    TechniqueDiscipline: 0.45f)));
        }

        return overrides;
    }

    private static List<SlotAbilityOverride> BuildWeakOffensiveLine()
    {
        var overrides = new List<SlotAbilityOverride>();
        int[] lineSlots = [6, 7, 8, 9, 10];
        foreach (int slot in lineSlots)
        {
            overrides.Add(new SlotAbilityOverride(
                slot,
                Physical: new PlayerPhysicalProperties(124, 4.2f, 5.6f, 3.4f, 5f, 4.2f, 1.94f, 0.94f),
                Contact: new ContactAttributes(
                    Strength: 0.42f, TackleTechnique: 0.35f, BlockTechnique: 0.32f, ShedTechnique: 0.3f,
                    Balance: 0.52f, ContactStability: 0.48f, TackleReachMeters: 0.98f, Grip: 0.42f,
                    Anticipation: 0.45f, BallSecurity: 0.7f, MomentumRetention: 0.46f,
                    CollisionRadiusMeters: 0.36f)));
        }

        int[] rushSlots = [11, 12, 13, 14];
        foreach (int slot in rushSlots)
        {
            overrides.Add(new SlotAbilityOverride(
                slot,
                Physical: new PlayerPhysicalProperties(130, 6.8f, 8.7f, 6.2f, 7.6f, 7f, 1.94f, 1.06f),
                Contact: new ContactAttributes(
                    Strength: 0.92f, TackleTechnique: 0.85f, BlockTechnique: 0.7f, ShedTechnique: 0.92f,
                    Balance: 0.84f, ContactStability: 0.86f, TackleReachMeters: 1.12f, Grip: 0.85f,
                    Anticipation: 0.85f, BallSecurity: 0.8f, MomentumRetention: 0.82f,
                    CollisionRadiusMeters: 0.4f)));
        }

        int[] linebackerSlots = [15, 16];
        foreach (int slot in linebackerSlots)
        {
            overrides.Add(new SlotAbilityOverride(
                slot,
                Physical: new PlayerPhysicalProperties(116, 6.9f, 9.1f, 7f, 8.2f, 7.8f, 1.9f, 1.05f),
                Contact: new ContactAttributes(
                    Strength: 0.9f, TackleTechnique: 0.88f, BlockTechnique: 0.65f, ShedTechnique: 0.88f,
                    Balance: 0.82f, ContactStability: 0.84f, TackleReachMeters: 1.1f, Grip: 0.86f,
                    Anticipation: 0.86f, BallSecurity: 0.82f, MomentumRetention: 0.84f,
                    CollisionRadiusMeters: 0.39f)));
        }

        return overrides;
    }

    /// <summary>Maps roster slots 0-21 onto the role names used by decision diagnostics.</summary>
    private static string[] BuildRosterRoles(PlayDefinition offense, PlayDefinition defense)
    {
        var roles = new string[22];
        foreach (PlaySlot slot in offense.Slots)
        {
            if (slot.Slot is >= 0 and < 11)
            {
                roles[slot.Slot] = slot.Role.ToString();
            }
        }

        foreach (PlaySlot slot in defense.Slots)
        {
            if (slot.Slot is >= 0 and < 11)
            {
                roles[slot.Slot + 11] = slot.Role.ToString();
            }
        }

        return roles;
    }

    private static CoverageShell ShellFor(string defenseId) => defenseId switch
    {
        "cover2" or "v2-cover-2" or "v2-tampa-2" or "v2-quarters" or "v2-cover-6" => CoverageShell.Cover2,
        "cover3" or "cover3-blitz" or "v2-cover-3-cloud" or "v2-cover-3-match" or "v2-cover-3-sky"
            or "v2-fire-zone" => CoverageShell.Cover3,
        _ => CoverageShell.Man
    };

    private static PlayOptions BuildPlayOptions(
        PlayDefinition offense,
        PlayDefinition defense,
        CoverageShell shell,
        ulong seed,
        IReadOnlyList<SlotAbilityOverride>? abilityOverrides,
        bool includeDiagnostics,
        FieldCondition field) =>
        new(
            offense,
            defense,
            shell,
            seed,
            AbilityOverrides: abilityOverrides,
            IncludeDecisionDiagnostics: includeDiagnostics,
            LineOfScrimmageXMeters: field.LosXMeters,
            AttackSign: field.AttackSign,
            FullField: field.ExplicitFullField)
        {
            DefensiveStrengthCall = field.StrengthCall,
            ProtectionSlide = field.ProtectionSlide,
            BallSpotYMeters = field.BallSpotYMeters
        };

    private static CoverageMetadata InspectCoverage(string defenseId, PlayOptions sampleOptions)
    {
        if (CoveragePlaybook.Resolve(defenseId) is not { } install)
        {
            return new CoverageMetadata("playbook", false, null, null);
        }

        PlayDefinition? aligned = CoveragePlaybook.Align(install, sampleOptions, out CoverageFormation? formation);
        string? distribution = formation is { } bound
            ? $"{bound.Distribution.CallSide}x{bound.Distribution.AwaySide}+{bound.Distribution.Backfield}"
            : null;
        return new CoverageMetadata("coverage-v2", aligned is not null, distribution, install.Digest);
    }

    private static double RelativeX(PlayOptions options, float worldX) =>
        options.AttackSign * ((double)worldX - options.LineOfScrimmageXMeters);

    private static SlotMeta[] BuildOffenseSlotMeta(PlayDefinition committedOffense)
    {
        var metas = new SlotMeta[11];
        for (int i = 0; i < metas.Length; i++)
        {
            metas[i] = new SlotMeta(i, "Unknown", null, false);
        }

        var assignments = committedOffense.Assignments.ToDictionary(static assignment => assignment.Slot);
        foreach (PlaySlot slot in committedOffense.Slots)
        {
            if (slot.Slot is >= 0 and < 11)
            {
                string? route = assignments.TryGetValue(slot.Slot, out PlayAssignment? assignment) &&
                    assignment.Kind is AssignmentKind.PassRoute or AssignmentKind.CheckRelease
                    ? assignment.Route.ToString()
                    : null;
                metas[slot.Slot] = new SlotMeta(slot.Slot, slot.Role.ToString(), route, slot.Eligible);
            }
        }

        return metas;
    }

    private static string? ResolveTargetReadKey(
        int passAttempts,
        PlayerId? target,
        int passPreparingTick,
        DecisionTrace preparingDecision,
        List<DiagnosticRead> reads)
    {
        if (passAttempts == 0)
        {
            return null;
        }

        if (target is { } targetId)
        {
            for (int i = reads.Count - 1; i >= 0; i--)
            {
                DiagnosticRead read = reads[i];
                if (read.Target == targetId && (passPreparingTick < 0 || read.Tick == passPreparingTick) &&
                    read.ReadNumber is >= 1 and <= 5)
                {
                    return $"read-{read.ReadNumber}";
                }
            }

            for (int i = reads.Count - 1; i >= 0; i--)
            {
                DiagnosticRead read = reads[i];
                if (read.Target == targetId && read.ReadNumber is >= 1 and <= 5)
                {
                    return $"read-{read.ReadNumber}";
                }
            }
        }

        return preparingDecision == DecisionTrace.CheckDown ? "checkdown" : "unknown";
    }

    private static string ClassifyOutcomeLabel(
        bool runPlay,
        bool offensiveTouchdown,
        int interceptions,
        int fumbles,
        bool turnover,
        bool sack,
        int passAttempts,
        int completions,
        bool scrambled,
        PassOutcome passOutcome)
    {
        if (offensiveTouchdown)
        {
            return "Touchdown";
        }

        if (interceptions > 0)
        {
            return "Interception";
        }

        if (fumbles > 0 && turnover)
        {
            return "FumbleLost";
        }

        if (sack)
        {
            return "Sack";
        }

        if (completions > 0)
        {
            return "Completion";
        }

        if (passAttempts > 0)
        {
            return passOutcome == PassOutcome.None ? "Incompletion" : passOutcome.ToString();
        }

        if (scrambled)
        {
            return "Scramble";
        }

        return runPlay ? "Run" : "Other";
    }

    private static SlotTargetAccumulator GetOrAddSlotAccumulator(
        SortedDictionary<int, SlotTargetAccumulator> map, int slot, SlotMeta[] metas)
    {
        if (!map.TryGetValue(slot, out SlotTargetAccumulator? accumulator))
        {
            accumulator = new SlotTargetAccumulator(slot);
            if (slot >= 0 && slot < metas.Length)
            {
                accumulator.AddMeta(metas[slot]);
            }

            map[slot] = accumulator;
        }

        return accumulator;
    }

    private static TargetShareSummary SummarizeTargetShare(
        int totalAttempts,
        Dictionary<string, TargetAccumulator> readBuckets,
        SortedDictionary<int, SlotTargetAccumulator> slotBuckets)
    {
        var byRead = new List<ReadTargetSummary>(readBuckets.Count);
        foreach (string readKey in ReadBucketOrder)
        {
            if (!readBuckets.TryGetValue(readKey, out TargetAccumulator? bucket) || bucket.Attempts == 0)
            {
                continue;
            }

            byRead.Add(new ReadTargetSummary
            {
                Read = readKey,
                Attempts = bucket.Attempts,
                TargetShare = Rate(bucket.Attempts, totalAttempts),
                Completions = bucket.Completions,
                CompletionRate = Rate(bucket.Completions, bucket.Attempts),
                Interceptions = bucket.Interceptions,
                Yards = bucket.Yards,
                YardsPerAttempt = bucket.Attempts == 0 ? 0 : bucket.Yards / bucket.Attempts,
                ReleaseSeparation = Distribution(bucket.ReleaseSeparations),
                ArrivalSeparation = Distribution(bucket.ArrivalSeparations)
            });
        }

        var bySlot = new List<SlotTargetSummary>(slotBuckets.Count);
        foreach (SlotTargetAccumulator slotAcc in slotBuckets.Values)
        {
            TargetAccumulator target = slotAcc.Target;
            bySlot.Add(new SlotTargetSummary
            {
                Slot = slotAcc.Slot,
                Role = slotAcc.ResolveRole(),
                Route = slotAcc.ResolveRoute(),
                Attempts = target.Attempts,
                TargetShare = Rate(target.Attempts, totalAttempts),
                Completions = target.Completions,
                CompletionRate = Rate(target.Completions, target.Attempts),
                Interceptions = target.Interceptions,
                Yards = target.Yards,
                YardsPerAttempt = target.Attempts == 0 ? 0 : target.Yards / target.Attempts,
                ReleaseSeparation = Distribution(target.ReleaseSeparations),
                ArrivalSeparation = Distribution(target.ArrivalSeparations),
                AvailableSeparationAtRelease = Distribution(slotAcc.AvailableSeparations)
            });
        }

        return new TargetShareSummary
        {
            Attempts = totalAttempts,
            ByRead = [.. byRead],
            BySlot = [.. bySlot]
        };
    }

    private static PairedBaselineSummary BuildPairedBaseline(
        string baselineDefense,
        RepObservation[] baselineReps,
        CalibrationSummary baselineSummary,
        RepObservation[] candidateReps,
        CalibrationSummary candidateSummary)
    {
        var deltas = new List<double>(candidateReps.Length);
        for (int i = 0; i < candidateReps.Length && i < baselineReps.Length; i++)
        {
            deltas.Add(candidateReps[i].NetYards - baselineReps[i].NetYards);
        }

        return new PairedBaselineSummary
        {
            BaselineDefense = baselineDefense,
            PairedSeeds = deltas.Count,
            NetYardsDelta = Distribution(deltas),
            SuccessRateDelta = candidateSummary.Outcomes.SuccessRate - baselineSummary.Outcomes.SuccessRate,
            ExplosiveRateDelta = candidateSummary.Outcomes.ExplosiveRate - baselineSummary.Outcomes.ExplosiveRate,
            NegativeRateDelta = candidateSummary.Outcomes.NegativeRate - baselineSummary.Outcomes.NegativeRate,
            CompletionRateDelta = candidateSummary.Pass.CompletionRate - baselineSummary.Pass.CompletionRate,
            SackRateDelta = candidateSummary.Pass.SackRatePerDropback - baselineSummary.Pass.SackRatePerDropback,
            PressureRateDelta = candidateSummary.Pass.PressureRate - baselineSummary.Pass.PressureRate
        };
    }

    private static RepresentativeReplay[] SelectRepresentatives(
        List<RepObservation> cellReps,
        CalibrationSummary summary,
        PlayDefinition offense,
        PlayDefinition defense,
        CoverageShell shell,
        IReadOnlyList<SlotAbilityOverride>? abilityOverrides,
        FieldCondition field,
        string abilityProfile,
        string playsRoot,
        string? replaysDir)
    {
        if (cellReps.Count == 0)
        {
            return [];
        }

        var selected = new List<(string Category, RepObservation Rep)>(3);
        var seenSeeds = new HashSet<ulong>();

        RepObservation medianRep = cellReps
            .OrderBy(rep => Math.Abs(rep.NetYards - summary.NetYards.Median))
            .ThenBy(static rep => rep.Seed)
            .First();
        selected.Add(("median", medianRep));
        seenSeeds.Add(medianRep.Seed);

        RepObservation? bestOffense = cellReps
            .Where(rep => !seenSeeds.Contains(rep.Seed) &&
                (rep.OffensiveTouchdown || rep.Explosive || rep.NetYards > medianRep.NetYards))
            .OrderByDescending(static rep => rep.OffensiveTouchdown ? 1 : 0)
            .ThenByDescending(static rep => rep.NetYards)
            .ThenBy(static rep => rep.Seed)
            .FirstOrDefault();
        if (bestOffense is not null)
        {
            selected.Add(("best-offense", bestOffense));
            seenSeeds.Add(bestOffense.Seed);
        }

        RepObservation? bestDefense = cellReps
            .Where(rep => !seenSeeds.Contains(rep.Seed) &&
                (rep.Turnover || rep.Sack || rep.Negative || rep.NetYards < medianRep.NetYards))
            .OrderByDescending(static rep => rep.Turnover ? 2 : rep.Sack ? 1 : 0)
            .ThenBy(static rep => rep.NetYards)
            .ThenBy(static rep => rep.Seed)
            .FirstOrDefault();
        if (bestDefense is not null)
        {
            selected.Add(("best-defense", bestDefense));
            seenSeeds.Add(bestDefense.Seed);
        }

        if (replaysDir is not null)
        {
            Directory.CreateDirectory(replaysDir);
        }

        bool playCliCompatible = string.Equals(abilityProfile, "default", StringComparison.Ordinal) &&
            !field.ExplicitFullField &&
            field.StrengthCall == DefensiveStrengthCall.Auto &&
            field.ProtectionSlide == ProtectionSlide.None;

        var results = new RepresentativeReplay[selected.Count];
        for (int i = 0; i < selected.Count; i++)
        {
            (string category, RepObservation rep) = selected[i];
            bool replaySupported = rep.Ended && rep.Ticks is > 0 and <= PlayCliMaximumTicks;
            string? replayFile = null;
            if (replaysDir is not null && replaySupported)
            {
                PlayOptions replayOptions = BuildPlayOptions(
                    offense, defense, shell, rep.Seed, abilityOverrides, includeDiagnostics: false, field);
                replayFile = ExportRepresentativeReplay(
                    replaysDir, rep.Offense, rep.Defense, category, rep.Seed, replayOptions);
            }

            results[i] = new RepresentativeReplay
            {
                Category = category,
                Offense = rep.Offense,
                Defense = rep.Defense,
                Shell = rep.Shell,
                Seed = rep.Seed,
                Outcome = rep.OutcomeLabel,
                NetYards = rep.NetYards,
                Ticks = rep.Ticks,
                FinalHash = rep.FinalHash,
                ReplaySupported = replaySupported,
                PlayCommand = playCliCompatible
                    ? FormatPlayCommand(rep.Offense, rep.Defense, shell, rep.Seed, playsRoot)
                    : null,
                CalibrateCommand = FormatSingleCalibrateCommand(
                    rep.Offense, rep.Defense, rep.Seed, abilityProfile, field, playsRoot),
                ReplayFile = replayFile
            };
        }

        return results;
    }

    private static string? ExportRepresentativeReplay(
        string replaysDir,
        string offenseId,
        string defenseId,
        string category,
        ulong seed,
        PlayOptions options)
    {
        using MatchRunner match = PlayDrill.Create(options);
        string initial = match.ComputeStateHash();
        var ticks = new List<PlayReplayTick>();
        int endedEvents = 0;
        for (int tick = 1; tick <= PlayCliMaximumTicks; tick++)
        {
            StepResult step = match.AdvanceOneTick();
            if (step.Events.Any(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded))
            {
                endedEvents++;
            }

            ticks.Add(new PlayReplayTick(
                [.. step.AppliedCommands],
                [.. step.Events],
                match.ComputeStateHash()));
            if (step.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        if (endedEvents != 1 || ticks.Count == 0 ||
            !ticks[^1].Events.Any(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded))
        {
            return null;
        }

        string fileName = $"{offenseId}__{defenseId}__{category}__seed-{seed}.replay.json";
        string path = Path.Combine(replaysDir, fileName);
        var tape = new PlayReplayTape(
            ReplayTapeFormat, ReplayTapeVersion, CliIdentity.DefaultBuildId, CliIdentity.DefaultEnvironmentId,
            options, initial, [.. ticks]);
        BoundedFile.WriteAtomic(path, JsonSerializer.SerializeToUtf8Bytes(tape, ReplayTapeJson));
        return path;
    }

    private static string FormatPlayCommand(
        string offense, string defense, CoverageShell shell, ulong seed, string playsRoot)
    {
        string shellArg = shell switch
        {
            CoverageShell.Cover2 => "cover2",
            CoverageShell.Cover3 => "cover3",
            _ => "man"
        };
        string rootPart = string.Equals(playsRoot, DefaultPlaysRoot, StringComparison.Ordinal)
            ? string.Empty
            : $" --plays-root {QuoteArgument(playsRoot)}";
        return string.Create(CultureInfo.InvariantCulture,
            $"dotnet run --project src/OpenGridiron.Cli -c Release -- play --offense {offense} --defense {defense} --shell {shellArg} --seed {seed}{rootPart}");
    }

    private static string FormatSingleCalibrateCommand(
        string offense,
        string defense,
        ulong seed,
        string abilityProfile,
        FieldCondition field,
        string playsRoot)
    {
        var parts = new List<string>
        {
            "dotnet run --project src/OpenGridiron.Cli -c Release -- calibrate",
            "--seeds 1",
            string.Create(CultureInfo.InvariantCulture, $"--base-seed {seed}"),
            $"--offense-pool {offense}",
            $"--defense-pool {defense}"
        };
        if (!string.Equals(abilityProfile, "default", StringComparison.Ordinal))
        {
            parts.Add($"--ability-profile {abilityProfile}");
        }

        if (!string.Equals(field.Hash, "center", StringComparison.Ordinal))
        {
            parts.Add($"--hash {field.Hash}");
        }

        if (field.LosYards is { } losYards)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"--los-yards {losYards:0.##}"));
        }
        else if (field.ExplicitFullField)
        {
            parts.Add("--full-field");
        }

        if (field.AttackSign != 1)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"--attack-sign {field.AttackSign}"));
        }

        if (field.StrengthCall != DefensiveStrengthCall.Auto)
        {
            parts.Add($"--strength-call {field.StrengthCall.ToString().ToLowerInvariant()}");
        }

        if (field.ProtectionSlide != ProtectionSlide.None)
        {
            parts.Add($"--protection-slide {field.ProtectionSlide.ToString().ToLowerInvariant()}");
        }

        if (field.Down != 1)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"--down {field.Down}"));
        }

        if (field.YardsToGain != 10)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"--yards-to-gain {field.YardsToGain}"));
        }

        if (!string.Equals(playsRoot, DefaultPlaysRoot, StringComparison.Ordinal))
        {
            parts.Add($"--plays-root {QuoteArgument(playsRoot)}");
        }

        parts.Add("--json");
        return string.Join(' ', parts);
    }

    private static string QuoteArgument(string value) =>
        value.IndexOfAny([' ', '"', '\t']) >= 0 ? $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\"" : value;

    private static string ParseHashSelection(string? text) => text?.ToLowerInvariant() switch
    {
        null or "center" => "center",
        "left" => "left",
        "right" => "right",
        _ => throw new CliUsageException("Option '--hash' must be center, left or right.")
    };

    private static int ParseAttackSign(string? text) => text switch
    {
        null or "1" or "+1" => 1,
        "-1" => -1,
        _ => throw new CliUsageException("Option '--attack-sign' must be 1 or -1.")
    };

    private static double? ParseLosYards(string? text)
    {
        if (text is null)
        {
            return null;
        }

        if (!double.TryParse(
                text,
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out double yards) ||
            !double.IsFinite(yards) || yards < 1 || yards > 99)
        {
            throw new CliUsageException("Option '--los-yards' must be a finite number from 1 to 99.");
        }

        return yards;
    }

    private static float ResolveBallSpotY(string hashSelection, int attackSign)
    {
        float hashMeters = FieldLayout.Reference.BallSpotHashYMeters;
        return hashSelection switch
        {
            "left" => attackSign * hashMeters,
            "right" => -attackSign * hashMeters,
            _ => 0f
        };
    }

    private static DefensiveStrengthCall ParseStrengthCall(string? text) => text?.ToLowerInvariant() switch
    {
        null or "auto" => DefensiveStrengthCall.Auto,
        "flip" => DefensiveStrengthCall.Flip,
        _ => throw new CliUsageException("Option '--strength-call' must be auto or flip.")
    };

    private static ProtectionSlide ParseProtectionSlide(string? text) => text?.ToLowerInvariant() switch
    {
        null or "none" => ProtectionSlide.None,
        "left" => ProtectionSlide.Left,
        "right" => ProtectionSlide.Right,
        "center" => ProtectionSlide.Center,
        _ => throw new CliUsageException("Option '--protection-slide' must be none, left, right or center.")
    };

    private static double SuccessThresholdYards(int down, int yardsToGain) =>
        (down switch { 1 => 0.4, 2 => 0.6, _ => 1.0 }) * yardsToGain;

    private static string ComputeDigest(
        CalibrationSummary overall,
        IReadOnlyList<MatchupCalibration> matchups,
        IReadOnlyList<GroupCalibration> byOffense,
        IReadOnlyList<GroupCalibration> byDefense,
        IReadOnlyList<GroupCalibration> byShell)
    {
        var matchupFacts = matchups.Select(static matchup => new
        {
            matchup.Offense,
            matchup.Defense,
            matchup.Shell,
            matchup.DefenseSource,
            matchup.CoverageV2Active,
            matchup.CoverageDistribution,
            matchup.CoverageInstallDigest,
            matchup.OffenseFamily,
            matchup.OffenseConcepts,
            matchup.CoverageFamily,
            matchup.CoverageLook,
            matchup.Seeds,
            matchup.SeedStart,
            matchup.SeedEnd,
            matchup.Summary,
            matchup.PairedBaseline,
            Representatives = matchup.Representatives.Select(static rep => new
            {
                rep.Category,
                rep.Offense,
                rep.Defense,
                rep.Shell,
                rep.Seed,
                rep.Outcome,
                rep.NetYards,
                rep.Ticks,
                rep.FinalHash,
                rep.ReplaySupported
            })
        }).ToArray();

        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(
            new { overall, matchups = matchupFacts, byOffense, byDefense, byShell }, CliJson.ResultOptions);
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static void WriteHuman(TextWriter stdout, CalibrationReport report)
    {
        CalibrationPerformance performance = report.Performance;
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"CALIBRATE {(report.Ok ? "OK" : "FAILED")} seeds={report.Request.Seeds} " +
            $"baseSeed={report.Request.BaseSeed} paired={report.Request.PairedSeeds} " +
            $"matchups={report.Request.MatchupCount} profile={report.Request.AbilityProfile} " +
            $"hash={report.Request.Hash} down={report.Request.Down}/{report.Request.YardsToGain} " +
            $"diagnostics={report.Request.IncludeDecisionDiagnostics} " +
            $"reps={performance.Repetitions} terminal={performance.TerminalRepetitions} " +
            $"failed={performance.FailedRepetitions} ticks={performance.TotalTicks} " +
            $"wallMs={performance.WallMilliseconds:F2} ticksPerSec={performance.TicksPerSecond:F0} " +
            $"digest={report.Digest}"));
        WriteSummary(stdout, "OVERALL", report.Overall);
        foreach (MatchupCalibration matchup in report.Matchups)
        {
            string covTag = string.Equals(matchup.DefenseSource, "coverage-v2", StringComparison.Ordinal)
                ? $" covV2={matchup.CoverageV2Active} dist={matchup.CoverageDistribution ?? "—"}"
                : string.Empty;
            WriteCompact(
                stdout,
                $"MATCHUP offense={matchup.Offense} defense={matchup.Defense} shell={matchup.Shell}{covTag} " +
                $"seeds={matchup.Seeds} digestSeedRange={matchup.SeedStart}-{matchup.SeedEnd}",
                matchup.Summary);
            if (matchup.PairedBaseline is { } paired)
            {
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"PAIRED_DELTA offense={matchup.Offense} defense={matchup.Defense} vs={paired.BaselineDefense} " +
                    $"n={paired.PairedSeeds} netYardsDeltaMean={paired.NetYardsDelta.Mean:F3} " +
                    $"netYardsDeltaStdDev={paired.NetYardsDelta.StdDev:F3} " +
                    $"successDelta={Pct(paired.SuccessRateDelta)} compDelta={Pct(paired.CompletionRateDelta)} " +
                    $"sackDelta={Pct(paired.SackRateDelta)}"));
            }

            foreach (RepresentativeReplay rep in matchup.Representatives)
            {
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"REPRESENTATIVE offense={rep.Offense} defense={rep.Defense} category={rep.Category} " +
                    $"seed={rep.Seed} outcome={rep.Outcome} netYards={rep.NetYards:F3} ticks={rep.Ticks} " +
                    $"hash={rep.FinalHash}"));
            }
        }

        foreach (GroupCalibration group in report.ByOffense)
        {
            WriteCompact(stdout, $"OFFENSE {group.Group} reps={group.Repetitions}", group.Summary);
        }

        foreach (GroupCalibration group in report.ByDefense)
        {
            WriteCompact(stdout, $"DEFENSE {group.Group} reps={group.Repetitions}", group.Summary);
        }

        foreach (GroupCalibration group in report.ByShell)
        {
            WriteCompact(stdout, $"SHELL {group.Group} reps={group.Repetitions}", group.Summary);
        }

        if (report.Diagnostics is { } diagnostics)
        {
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"DIAGNOSTICS samples={diagnostics.Samples} roles={diagnostics.Roles.Length}"));
            foreach (RoleDiagnosticSummary role in diagnostics.Roles)
            {
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"DIAGNOSTICS_ROLE role={role.Role} samples={role.Samples} " +
                    $"top={string.Join(',', role.TopReasons.Select(static reason =>
                        $"{reason.Reason}:{reason.Count}"))}"));
            }
        }

        if (report.Failures is { } failures)
        {
            foreach (CalibrationFailure failure in failures)
            {
                stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"CALIBRATE_FAILURE offense={failure.Offense} defense={failure.Defense} " +
                    $"seed={failure.Seed} ticks={failure.Ticks} reason={failure.Reason}"));
            }
        }
    }

    private static void WriteSummary(TextWriter stdout, string label, CalibrationSummary summary)
    {
        PlaySummary plays = summary.Plays;
        OutcomeSummary outcomes = summary.Outcomes;
        PassSummary pass = summary.Pass;
        RushingSummary rushing = summary.Rushing;
        PassingEfficiencySummary passing = summary.PassingEfficiency;
        TackleSummary tackling = summary.Tackling;
        BlockingSummary blocking = summary.Blocking;
        FumbleSummary fumbles = summary.Fumbles;
        DistributionSummary net = summary.NetYards;
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{label}_PLAYS total={plays.Plays} pass={plays.PassPlays} run={plays.RunPlays} " +
            $"terminal={plays.TerminalPlays} terminalRate={Pct(plays.TerminalRate)}"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{label}_OUTCOMES down={outcomes.Down}/{outcomes.YardsToGain} need={outcomes.SuccessThresholdYards:F1}yd " +
            $"successes={outcomes.Successes} successRate={Pct(outcomes.SuccessRate)} " +
            $"explosive={outcomes.ExplosivePlays} explosiveRate={Pct(outcomes.ExplosiveRate)} " +
            $"negative={outcomes.NegativePlays} negativeRate={Pct(outcomes.NegativeRate)} " +
            $"tds={outcomes.Touchdowns} turnovers={outcomes.Turnovers}"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{label}_PASS dropbacks={pass.Dropbacks} attempts={pass.Attempts} completions={pass.Completions} " +
            $"completionRate={Pct(pass.CompletionRate)} incompletions={pass.Incompletions} " +
            $"dropsDeflections={pass.DropsAndDeflections} interceptions={pass.Interceptions} " +
            $"intRate={Pct(pass.InterceptionRatePerAttempt)} sacks={pass.Sacks} " +
            $"sackEvents={pass.SackEvents} " +
            $"sackRate={Pct(pass.SackRatePerDropback)} scrambles={pass.Scrambles} checkdowns={pass.CheckDowns} " +
            $"pressured={pass.PressuredDropbacks} pressureRate={Pct(pass.PressureRate)}"));
        foreach (ReadTargetSummary read in summary.TargetShare.ByRead)
        {
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{label}_TARGET_READ read={read.Read} attempts={read.Attempts} share={Pct(read.TargetShare)} " +
                $"comp={read.Completions} compRate={Pct(read.CompletionRate)} ints={read.Interceptions} " +
                $"ypa={read.YardsPerAttempt:F3} relSepMean={read.ReleaseSeparation.Mean:F3} " +
                $"arrSepMean={read.ArrivalSeparation.Mean:F3}"));
        }

        foreach (SlotTargetSummary slot in summary.TargetShare.BySlot)
        {
            string availMean = slot.AvailableSeparationAtRelease.Count == 0
                ? "—"
                : F3(slot.AvailableSeparationAtRelease.Mean);
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{label}_TARGET_SLOT slot={slot.Slot} role={slot.Role} route={slot.Route ?? "—"} " +
                $"attempts={slot.Attempts} share={Pct(slot.TargetShare)} comp={slot.Completions} " +
                $"relSepMean={slot.ReleaseSeparation.Mean:F3} availSepMean={availMean}"));
        }

        WriteDepth(stdout, $"{label}_DEPTH", summary.CompletionByDepth);
        WritePressure(stdout, $"{label}_PRESSURE", summary.CompletionByPressure);
        if (summary.PassOutcomes.Length > 0)
        {
            stdout.WriteLine($"{label}_PASS_OUTCOMES " + string.Join(' ', summary.PassOutcomes.Select(
                static outcome => string.Create(
                    CultureInfo.InvariantCulture, $"{outcome.Outcome}={outcome.Count}"))));
        }

        if (summary.PassReasons.Length > 0)
        {
            stdout.WriteLine($"{label}_PASS_REASONS " + string.Join(' ', summary.PassReasons.Select(
                static reason => string.Create(
                    CultureInfo.InvariantCulture, $"{reason.Reason}={reason.Count}"))));
        }
        WriteDistribution(stdout, $"{label}_TIME_TO_THROW", summary.TimeToThrow);
        WriteDistribution(stdout, $"{label}_TIME_TO_PRESSURE", summary.TimeToPressure);
        WriteDistribution(stdout, $"{label}_POCKET", summary.PocketDuration);
        WriteDistribution(stdout, $"{label}_SEPARATION_RELEASE", summary.Separation.AtRelease);
        WriteDistribution(stdout, $"{label}_SEPARATION_ARRIVAL", summary.Separation.AtArrival);
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{label}_RUSH carries={rushing.Carries} ypcMean={rushing.YardsPerCarry.Mean:F3} " +
            $"ypcMedian={rushing.YardsPerCarry.Median:F3} ypcP90={rushing.YardsPerCarry.P90:F3} " +
            $"stuffed={rushing.Stuffed} stuffedRate={Pct(rushing.StuffedRate)} " +
            $"explosive={rushing.Explosive} explosiveRate={Pct(rushing.ExplosiveRate)} " +
            $"handoffs={rushing.Handoffs}"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{label}_PASS_EFF yards={passing.Yards:F3} ypa={passing.YardsPerAttempt:F3} " +
            $"ypc={passing.YardsPerCompletion:F3} explosive={passing.ExplosivePlays} " +
            $"explosiveRate={Pct(passing.ExplosiveRatePerAttempt)}"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{label}_TACKLES attempted={tackling.Attempted} broken={tackling.Broken} " +
            $"brokenRate={Pct(tackling.BrokenRatePerAttempt)} missed={tackling.Missed}"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{label}_BLOCKING engagements={blocking.Engagements} completed={blocking.CompletedEngagements} " +
            $"ongoing={blocking.OngoingEngagements} mean={blocking.DurationSeconds.Mean:F3}s " +
            $"median={blocking.DurationSeconds.Median:F3}s p90={blocking.DurationSeconds.P90:F3}s " +
            $"sheds={blocking.BlockSheds} shedRate={Pct(blocking.ShedRate)}"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{label}_FUMBLES count={fumbles.Count} rate={Pct(fumbles.RatePerPlay)}"));
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{label}_VARIABILITY uniqueTicks={summary.Variability.UniqueTerminalTicks} " +
            $"uniqueYards={summary.Variability.UniqueYardageOutcomes} " +
            $"stdDev={summary.Variability.NetYardsStdDev:F3}"));
        WriteDistribution(stdout, $"{label}_NET_YARDS", net);
    }

    private static void WriteCompact(TextWriter stdout, string label, CalibrationSummary summary)
    {
        OutcomeSummary outcomes = summary.Outcomes;
        PassSummary pass = summary.Pass;
        RushingSummary rushing = summary.Rushing;
        PassingEfficiencySummary passing = summary.PassingEfficiency;
        BlockingSummary blocking = summary.Blocking;
        string completionRate = pass.Attempts == 0 ? "—" : Pct(pass.CompletionRate);
        string yardsPerCarry = rushing.Carries == 0 ? "—" : F3(rushing.YardsPerCarry.Mean);
        string yardsPerAttempt = passing.Attempts == 0 ? "—" : F3(passing.YardsPerAttempt);
        string tttMean = summary.TimeToThrow.Count == 0 ? "—" : F3(summary.TimeToThrow.Mean) + "s";
        string ttpMean = summary.TimeToPressure.Count == 0 ? "—" : F3(summary.TimeToPressure.Mean) + "s";
        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{label} plays={summary.Plays.Plays} passPlays={summary.Plays.PassPlays} " +
            $"runPlays={summary.Plays.RunPlays} terminalRate={Pct(summary.Plays.TerminalRate)} " +
            $"successRate={Pct(outcomes.SuccessRate)} explosiveRate={Pct(outcomes.ExplosiveRate)} " +
            $"negativeRate={Pct(outcomes.NegativeRate)} " +
            $"attempts={pass.Attempts} completionRate={completionRate} " +
            $"pressureRate={Pct(pass.PressureRate)} tttMean={tttMean} ttpMean={ttpMean} " +
            $"sacks={pass.Sacks} scrambles={pass.Scrambles} ints={pass.Interceptions} " +
            $"handoffs={rushing.Handoffs} " +
            $"ypc={yardsPerCarry} ypa={yardsPerAttempt} " +
            $"broken={summary.Tackling.Broken} fumbles={summary.Fumbles.Count} " +
            $"blockMean={F3(blocking.DurationSeconds.Mean)}s " +
            $"stdDev={F3(summary.Variability.NetYardsStdDev)} " +
            $"uniqueTicks={summary.Variability.UniqueTerminalTicks} " +
            $"uniqueYards={summary.Variability.UniqueYardageOutcomes}"));
    }

    private static void WriteDepth(TextWriter stdout, string label, IReadOnlyList<DepthBucketSummary> buckets)
    {
        foreach (DepthBucketSummary bucket in buckets)
        {
            string rate = bucket.Attempts == 0 ? "—" : Pct(bucket.CompletionRate);
            string meanDepth = bucket.Attempts == 0 ? "—" : F3(bucket.MeanDepthMeters);
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{label}_{bucket.Bucket.ToUpperInvariant()} attempts={bucket.Attempts} " +
                $"completions={bucket.Completions} rate={rate} " +
                $"meanDepth={meanDepth}"));
        }
    }

    private static void WritePressure(TextWriter stdout, string label, IReadOnlyList<PressureBucketSummary> buckets)
    {
        foreach (PressureBucketSummary bucket in buckets)
        {
            string rate = bucket.Attempts == 0 ? "—" : Pct(bucket.CompletionRate);
            string meanNearest = bucket.Attempts == 0 ? "—" : F3(bucket.MeanNearestDefenderMeters);
            stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{label}_{bucket.Bucket.ToUpperInvariant()} attempts={bucket.Attempts} " +
                $"completions={bucket.Completions} rate={rate} " +
                $"meanNearest={meanNearest}"));
        }
    }

    private static void WriteDistribution(TextWriter stdout, string label, DistributionSummary distribution)
    {
        if (distribution.Count == 0)
        {
            stdout.WriteLine($"{label} n=0 (no samples)");
            return;
        }

        stdout.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{label} n={distribution.Count} mean={distribution.Mean:F3} median={distribution.Median:F3} " +
            $"p25={distribution.P25:F3} p75={distribution.P75:F3} p90={distribution.P90:F3} " +
            $"min={distribution.Min:F3} max={distribution.Max:F3} stdDev={distribution.StdDev:F3}"));
    }

    private static string F3(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);

    private static string Pct(double rate) => (rate * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    /// <summary>Accumulates published decision diagnostics by role without touching simulation state.</summary>
    private sealed class DiagnosticAccumulator
    {
        private const int MaximumReasonsPerRole = 5;

        private readonly Dictionary<string, Dictionary<DecisionReason, int>> _byRole =
            new(StringComparer.Ordinal);

        public int Samples { get; private set; }

        public void Add(string role, DecisionReason reason)
        {
            Samples++;
            if (!_byRole.TryGetValue(role, out Dictionary<DecisionReason, int>? counts))
            {
                counts = [];
                _byRole[role] = counts;
            }

            counts[reason] = counts.GetValueOrDefault(reason) + 1;
        }

        public DecisionDiagnosticsSummary Build() => new()
        {
            Samples = Samples,
            Roles =
            [
                .. _byRole
                    .OrderBy(static pair => pair.Key, StringComparer.Ordinal)
                    .Select(static pair => new RoleDiagnosticSummary
                    {
                        Role = pair.Key,
                        Samples = pair.Value.Values.Sum(),
                        TopReasons =
                        [
                            .. pair.Value
                                .OrderByDescending(static entry => entry.Value)
                                .ThenBy(static entry => entry.Key.ToString(), StringComparer.Ordinal)
                                .Take(MaximumReasonsPerRole)
                                .Select(static entry => new ReasonCount
                                {
                                    Reason = entry.Key.ToString(),
                                    Count = entry.Value
                                })
                        ]
                    })
            ]
        };
    }

    private sealed class TargetAccumulator
    {
        public int Attempts { get; private set; }
        public int Completions { get; private set; }
        public int Interceptions { get; private set; }
        public double Yards { get; private set; }
        public List<double> ReleaseSeparations { get; } = [];
        public List<double> ArrivalSeparations { get; } = [];

        public void AddAttempt(RepObservation rep)
        {
            Attempts++;
            if (rep.Completions > 0)
            {
                Completions++;
                Yards += rep.NetYards;
            }

            if (rep.Interceptions > 0)
            {
                Interceptions++;
            }

            if (rep.ReleaseSeparationMeters is { } release)
            {
                ReleaseSeparations.Add(release);
            }

            if (rep.ArrivalSeparationMeters is { } arrival)
            {
                ArrivalSeparations.Add(arrival);
            }
        }
    }

    private sealed class SlotTargetAccumulator(int slot)
    {
        private readonly HashSet<string> _roles = new(StringComparer.Ordinal);
        private readonly HashSet<string> _routes = new(StringComparer.Ordinal);
        private bool _hasNullRoute;

        public int Slot { get; } = slot;
        public TargetAccumulator Target { get; } = new();
        public List<double> AvailableSeparations { get; } = [];

        public void AddMeta(SlotMeta meta)
        {
            _roles.Add(meta.Role);
            if (meta.Route is null)
            {
                _hasNullRoute = true;
            }
            else
            {
                _routes.Add(meta.Route);
            }
        }

        public string ResolveRole() => _roles.Count switch
        {
            0 => "Unknown",
            1 => _roles.First(),
            _ => "Mixed"
        };

        public string? ResolveRoute() => _routes.Count switch
        {
            0 => null,
            1 when !_hasNullRoute => _routes.First(),
            _ => "Mixed"
        };
    }

    private readonly record struct CoverageMetadata(
        string DefenseSource, bool CoverageV2Active, string? Distribution, string? InstallDigest);

    private readonly record struct FieldCondition(
        string Hash,
        double? LosYards,
        float LosXMeters,
        float BallSpotYMeters,
        int AttackSign,
        bool ExplicitFullField,
        DefensiveStrengthCall StrengthCall,
        ProtectionSlide ProtectionSlide,
        int Down,
        int YardsToGain,
        double SuccessThresholdYards);

    private sealed record PlayReplayTape(
        string Format, int Version, string Build, string Environment,
        PlayOptions Options, string InitialHash, PlayReplayTick[] Ticks);

    private sealed record PlayReplayTick(
        CommandEnvelope[] Applied, SimulationEvent[] Events, string Hash);
}

internal sealed record CalibrationReport
{
    public required string Format { get; init; }
    public required int FormatVersion { get; init; }
    public required string Command { get; init; }
    public required bool Ok { get; init; }
    public required CalibrationRequest Request { get; init; }
    public required CalibrationPerformance Performance { get; init; }
    public required CalibrationSummary Overall { get; init; }
    public required MatchupCalibration[] Matchups { get; init; }
    public required GroupCalibration[] ByOffense { get; init; }
    public required GroupCalibration[] ByDefense { get; init; }
    public required GroupCalibration[] ByShell { get; init; }
    public required string Digest { get; init; }
    public DecisionDiagnosticsSummary? Diagnostics { get; init; }
    public CalibrationFailure[]? Failures { get; init; }
}

internal sealed record CalibrationRequest
{
    public required int Seeds { get; init; }
    public required ulong BaseSeed { get; init; }
    public required bool PairedSeeds { get; init; }
    public required string[] OffensePool { get; init; }
    public required string[] DefensePool { get; init; }
    public required bool CoverageV2Selected { get; init; }
    public required string PlaysRoot { get; init; }
    public required string AbilityProfile { get; init; }
    public required int AbilityOverrideCount { get; init; }
    public required string Hash { get; init; }
    public required float BallSpotYMeters { get; init; }
    public double? LineOfScrimmageYards { get; init; }
    public required float LineOfScrimmageXMeters { get; init; }
    public required int AttackSign { get; init; }
    public required bool FullField { get; init; }
    public required string StrengthCall { get; init; }
    public required string ProtectionSlide { get; init; }
    public required int Down { get; init; }
    public required int YardsToGain { get; init; }
    public required double SuccessThresholdYards { get; init; }
    public required bool IncludeDecisionDiagnostics { get; init; }
    public string? ReplaysDir { get; init; }
    public required int MatchupCount { get; init; }
    public required int MaximumTicks { get; init; }
    public required int TickRateHz { get; init; }
}

internal sealed record CalibrationPerformance
{
    public required int Repetitions { get; init; }
    public required int TerminalRepetitions { get; init; }
    public required int FailedRepetitions { get; init; }
    public required long TotalTicks { get; init; }
    public required double WallMilliseconds { get; init; }
    public required double TicksPerSecond { get; init; }
    public required double RepetitionsPerSecond { get; init; }
    public required long AllocatedBytes { get; init; }
    public required double BytesPerTick { get; init; }
}

internal sealed record CalibrationSummary
{
    public required PlaySummary Plays { get; init; }
    public required OutcomeSummary Outcomes { get; init; }
    public required PassSummary Pass { get; init; }
    public required TargetShareSummary TargetShare { get; init; }
    public required DepthBucketSummary[] CompletionByDepth { get; init; }
    public required PressureBucketSummary[] CompletionByPressure { get; init; }
    public required PassOutcomeSummary[] PassOutcomes { get; init; }
    public required PassReasonSummary[] PassReasons { get; init; }
    public required DistributionSummary TimeToThrow { get; init; }
    public required DistributionSummary TimeToPressure { get; init; }
    public required DistributionSummary PocketDuration { get; init; }
    public required SeparationSummary Separation { get; init; }
    public required RushingSummary Rushing { get; init; }
    public required PassingEfficiencySummary PassingEfficiency { get; init; }
    public required TackleSummary Tackling { get; init; }
    public required BlockingSummary Blocking { get; init; }
    public required FumbleSummary Fumbles { get; init; }
    public required VariabilitySummary Variability { get; init; }
    public required DistributionSummary NetYards { get; init; }
}

internal sealed record PlaySummary
{
    public required int Plays { get; init; }
    public required int PassPlays { get; init; }
    public required int RunPlays { get; init; }
    public required int TerminalPlays { get; init; }
    public required double TerminalRate { get; init; }
}

internal sealed record OutcomeSummary
{
    public required int Down { get; init; }
    public required int YardsToGain { get; init; }
    public required double SuccessThresholdYards { get; init; }
    public required int Successes { get; init; }
    public required double SuccessRate { get; init; }
    public required int ExplosivePlays { get; init; }
    public required double ExplosiveRate { get; init; }
    public required int NegativePlays { get; init; }
    public required double NegativeRate { get; init; }
    public required int Touchdowns { get; init; }
    public required double TouchdownRate { get; init; }
    public required int Turnovers { get; init; }
    public required double TurnoverRate { get; init; }
}

internal sealed record PassSummary
{
    public required int Dropbacks { get; init; }
    public required int Attempts { get; init; }
    public required int Completions { get; init; }
    public required double CompletionRate { get; init; }
    public required int Incompletions { get; init; }
    public required int DropsAndDeflections { get; init; }
    public required int Interceptions { get; init; }
    public required double InterceptionRatePerAttempt { get; init; }
    public required int Sacks { get; init; }
    public required int SackEvents { get; init; }
    public required double SackRatePerDropback { get; init; }
    public required int Scrambles { get; init; }
    public required int CheckDowns { get; init; }
    public required int PressuredDropbacks { get; init; }
    public required double PressureRate { get; init; }
}

internal sealed record TargetShareSummary
{
    public required int Attempts { get; init; }
    public required ReadTargetSummary[] ByRead { get; init; }
    public required SlotTargetSummary[] BySlot { get; init; }
}

internal sealed record ReadTargetSummary
{
    public required string Read { get; init; }
    public required int Attempts { get; init; }
    public required double TargetShare { get; init; }
    public required int Completions { get; init; }
    public required double CompletionRate { get; init; }
    public required int Interceptions { get; init; }
    public required double Yards { get; init; }
    public required double YardsPerAttempt { get; init; }
    public required DistributionSummary ReleaseSeparation { get; init; }
    public required DistributionSummary ArrivalSeparation { get; init; }
}

internal sealed record SlotTargetSummary
{
    public required int Slot { get; init; }
    public required string Role { get; init; }
    public string? Route { get; init; }
    public required int Attempts { get; init; }
    public required double TargetShare { get; init; }
    public required int Completions { get; init; }
    public required double CompletionRate { get; init; }
    public required int Interceptions { get; init; }
    public required double Yards { get; init; }
    public required double YardsPerAttempt { get; init; }
    public required DistributionSummary ReleaseSeparation { get; init; }
    public required DistributionSummary ArrivalSeparation { get; init; }
    public required DistributionSummary AvailableSeparationAtRelease { get; init; }
}

internal sealed record DepthBucketSummary
{
    public required string Bucket { get; init; }
    public required double? UpperBoundMeters { get; init; }
    public required int Attempts { get; init; }
    public required int Completions { get; init; }
    public required double CompletionRate { get; init; }
    public required double MeanDepthMeters { get; init; }
}

internal sealed record PressureBucketSummary
{
    public required string Bucket { get; init; }
    public required double ThresholdMeters { get; init; }
    public required int Attempts { get; init; }
    public required int Completions { get; init; }
    public required double CompletionRate { get; init; }
    public required double MeanNearestDefenderMeters { get; init; }
}

/// <summary>A committed <see cref="PassOutcome"/> count when the passing diagnostics populate one.</summary>
internal sealed record PassOutcomeSummary
{
    public required string Outcome { get; init; }
    public required int Count { get; init; }
    public required double RatePerAttempt { get; init; }
}

/// <summary>A committed <see cref="CatchReason"/> count when the passing diagnostics populate one.</summary>
internal sealed record PassReasonSummary
{
    public required string Reason { get; init; }
    public required int Count { get; init; }
}

internal sealed record SeparationSummary
{
    public required DistributionSummary AtRelease { get; init; }
    public required DistributionSummary AtArrival { get; init; }
}

internal sealed record RushingSummary
{
    public required int Carries { get; init; }
    public required DistributionSummary YardsPerCarry { get; init; }
    public required int Stuffed { get; init; }
    public required double StuffedRate { get; init; }
    public required int Explosive { get; init; }
    public required double ExplosiveRate { get; init; }
    public required int Handoffs { get; init; }
}

internal sealed record PassingEfficiencySummary
{
    public required int Attempts { get; init; }
    public required int Completions { get; init; }
    public required double Yards { get; init; }
    public required double YardsPerAttempt { get; init; }
    public required double YardsPerCompletion { get; init; }
    public required int ExplosivePlays { get; init; }
    public required double ExplosiveRatePerAttempt { get; init; }
}

internal sealed record TackleSummary
{
    public required int Attempted { get; init; }
    public required int Broken { get; init; }
    public required double BrokenRatePerAttempt { get; init; }
    public required int Missed { get; init; }
}

internal sealed record BlockingSummary
{
    public required int Engagements { get; init; }
    public required int CompletedEngagements { get; init; }
    public required int OngoingEngagements { get; init; }
    public required DistributionSummary DurationSeconds { get; init; }
    public required int BlockSheds { get; init; }
    public required double ShedRate { get; init; }
}

internal sealed record FumbleSummary
{
    public required int Count { get; init; }
    public required double RatePerPlay { get; init; }
}

internal sealed record VariabilitySummary
{
    public required int UniqueTerminalTicks { get; init; }
    public required int UniqueYardageOutcomes { get; init; }
    public required double NetYardsStdDev { get; init; }
}

internal sealed record DistributionSummary
{
    public required int Count { get; init; }
    public required double Sum { get; init; }
    public required double Mean { get; init; }
    public required double Median { get; init; }
    public required double P25 { get; init; }
    public required double P75 { get; init; }
    public required double P90 { get; init; }
    public required double Min { get; init; }
    public required double Max { get; init; }
    public required double StdDev { get; init; }
}

internal sealed record MatchupCalibration
{
    public required string Offense { get; init; }
    public required string Defense { get; init; }
    public required string Shell { get; init; }
    public required string DefenseSource { get; init; }
    public required bool CoverageV2Active { get; init; }
    public string? CoverageDistribution { get; init; }
    public string? CoverageInstallDigest { get; init; }
    public required string OffenseFamily { get; init; }
    public required string OffenseConcepts { get; init; }
    public required string CoverageFamily { get; init; }
    public required string CoverageLook { get; init; }
    public required int Seeds { get; init; }
    public required ulong SeedStart { get; init; }
    public required ulong SeedEnd { get; init; }
    public required CalibrationSummary Summary { get; init; }
    public PairedBaselineSummary? PairedBaseline { get; init; }
    public required RepresentativeReplay[] Representatives { get; init; }
}

internal sealed record PairedBaselineSummary
{
    public required string BaselineDefense { get; init; }
    public required int PairedSeeds { get; init; }
    public required DistributionSummary NetYardsDelta { get; init; }
    public required double SuccessRateDelta { get; init; }
    public required double ExplosiveRateDelta { get; init; }
    public required double NegativeRateDelta { get; init; }
    public required double CompletionRateDelta { get; init; }
    public required double SackRateDelta { get; init; }
    public required double PressureRateDelta { get; init; }
}

internal sealed record RepresentativeReplay
{
    public required string Category { get; init; }
    public required string Offense { get; init; }
    public required string Defense { get; init; }
    public required string Shell { get; init; }
    public required ulong Seed { get; init; }
    public required string Outcome { get; init; }
    public required double NetYards { get; init; }
    public required int Ticks { get; init; }
    public required string FinalHash { get; init; }
    public required bool ReplaySupported { get; init; }
    public string? PlayCommand { get; init; }
    public required string CalibrateCommand { get; init; }
    public string? ReplayFile { get; init; }
}

internal sealed record GroupCalibration
{
    public required string Group { get; init; }
    public required int Repetitions { get; init; }
    public required CalibrationSummary Summary { get; init; }
}

internal sealed record CalibrationFailure
{
    public required string Offense { get; init; }
    public required string Defense { get; init; }
    public required ulong Seed { get; init; }
    public required int Ticks { get; init; }
    public required string Reason { get; init; }
}

/// <summary>Published decision-reason distribution, grouped by the participant's role name.</summary>
internal sealed record DecisionDiagnosticsSummary
{
    public required int Samples { get; init; }
    public required RoleDiagnosticSummary[] Roles { get; init; }
}

internal sealed record RoleDiagnosticSummary
{
    public required string Role { get; init; }
    public required int Samples { get; init; }
    public required ReasonCount[] TopReasons { get; init; }
}

internal sealed record ReasonCount
{
    public required string Reason { get; init; }
    public required int Count { get; init; }
}

/// <summary>One committed 11v11 repetition, reduced to event- and snapshot-derived facts.</summary>
internal sealed record RepObservation
{
    public required string Offense { get; init; }
    public required string Defense { get; init; }
    public required string Shell { get; init; }
    public required ulong Seed { get; init; }
    public required bool IsRunPlay { get; init; }
    public required bool Ended { get; init; }
    public required int Ticks { get; init; }
    public required int TerminalTick { get; init; }
    public required string FinalHash { get; init; }
    public required string OutcomeLabel { get; init; }
    public required bool OffensiveTouchdown { get; init; }
    public required bool Turnover { get; init; }
    public required bool Explosive { get; init; }
    public required bool Negative { get; init; }
    public required int PassAttempts { get; init; }
    public required int Completions { get; init; }
    public required int CatchFailures { get; init; }
    public required int PassDeflections { get; init; }
    public required int Interceptions { get; init; }
    public required bool Sack { get; init; }
    public required int SackEvents { get; init; }
    public required int HandoffEvents { get; init; }
    public required PassOutcome Outcome { get; init; }
    public required CatchReason Reason { get; init; }
    public required bool Scrambled { get; init; }
    public required bool CheckDown { get; init; }
    public int? TargetSlot { get; init; }
    public string? TargetReadKey { get; init; }
    public required SlotMeta[] SlotMetas { get; init; }
    public required double?[] AvailableSeparationAtRelease { get; init; }
    public required double? ThrowDepthMeters { get; init; }
    public required double? PressureAtReleaseMeters { get; init; }
    public required double? ReleaseSeparationMeters { get; init; }
    public required double? ArrivalSeparationMeters { get; init; }
    public required double? TimeToThrowSeconds { get; init; }
    public required double? TimeToPressureSeconds { get; init; }
    public required double? PocketSeconds { get; init; }
    public required double NetYards { get; init; }
    public required int TackleAttempts { get; init; }
    public required int TackleBroken { get; init; }
    public required int TackleMissed { get; init; }
    public required int Fumbles { get; init; }
    public required int ContactEngagements { get; init; }
    public required int BlockSheds { get; init; }
    public required int CompletedEngagements { get; init; }
    public required int OngoingEngagements { get; init; }
    public required double[] EngagementSeconds { get; init; }
}

internal readonly record struct SlotMeta(int Slot, string Role, string? Route, bool Eligible);

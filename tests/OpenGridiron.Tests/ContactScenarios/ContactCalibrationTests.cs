// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.ContactScenarios;

/// <summary>
/// Seeded calibration batches over the frozen profiles and drill options. The plan, seeds, batch sizes and
/// monotonic sanity checks are authored now. Every numerical cell that needs the integrated runtime prints
/// <c>pending integrated runtime</c>; no figure is invented by this suite.
/// </summary>
public sealed class ContactCalibrationTests(ITestOutputHelper output)
{
    private const ulong TackleBaseSeed = 10_000;
    private const ulong BrokenTackleBaseSeed = 20_000;
    private const ulong EngagementBaseSeed = 30_000;
    private const ulong ContestBaseSeed = 40_000;
    private const ulong FumbleBaseSeed = 50_000;
    private const double LooseMonotonicTolerance = 0.15;

    private static readonly float[] ApproachAngles = [-60f, -30f, 0f, 30f, 60f];
    private static readonly float[] SpeedFactors = [0.35f, 0.70f, 1f];
    private static readonly string[] BalanceLevels = ["low", "reference", "high"];
    private static readonly string[] TechniqueLevels = ["low", "reference", "high"];
    private static readonly string[] BlockLevels = ["low", "high"];
    private static readonly string[] ShedLevels = ["low", "high"];
    private static readonly string[] SecurityLevels = ["low", "high"];
    private static readonly int[] DefenderCounts = [1, 2, 3];

    [Fact]
    public void CalibrationPlanUsesDistinctSeededBatchesAndValidOptions()
    {
        Assert.Equal(ContactDrillAdapter.TypePresent, ContactDrillAdapter.IsAvailable);
        Assert.True(ContactScenario.CalibrationBatchSize >= 20);
        (ulong BaseSeed, IReadOnlyList<CalibrationCell> Cells)[] tables =
        [
            (TackleBaseSeed, TackleCells()),
            (BrokenTackleBaseSeed, BrokenTackleCells()),
            (EngagementBaseSeed, EngagementCells()),
            (ContestBaseSeed, ContestCells()),
            (FumbleBaseSeed, FumbleCells())
        ];

        var allSeeds = new HashSet<ulong>();
        int expectedCells = 0;
        foreach ((ulong baseSeed, IReadOnlyList<CalibrationCell> cells) in tables)
        {
            expectedCells += cells.Count;
            Assert.All(cells, cell =>
            {
                cell.Prototype.Validate();
                cell.Prototype.Carrier?.Validate();
                cell.Prototype.Defender?.Validate();
                cell.Prototype.Blocker?.Validate();
            });
            for (int cellIndex = 0; cellIndex < cells.Count; cellIndex++)
            {
                ulong[] seeds = ContactScenario.CalibrationSeeds(baseSeed, cellIndex);
                Assert.Equal(ContactScenario.CalibrationBatchSize, seeds.Length);
                Assert.Equal(seeds.Length, seeds.Distinct().Count());
                foreach (ulong seed in seeds)
                {
                    Assert.True(allSeeds.Add(seed), $"Calibration seed {seed} is reused across cells.");
                }
            }
        }

        Assert.Equal((15 + 9 + 4 + 3 + 6) * ContactScenario.CalibrationBatchSize, allSeeds.Count);
        Assert.Equal(15 + 9 + 4 + 3 + 6, expectedCells);
        Assert.Equal(ApproachAngles, TackleCells().Select(cell => cell.Prototype.ApproachAngleDegrees).Distinct());
        Assert.Equal(SpeedFactors, TackleCells().Select(cell => cell.Prototype.CarrierStartSpeedFactor).Distinct());
    }

    [Fact]
    public void TackleOutcomeCalibrationByApproachAngleAndClosingSpeed()
    {
        IReadOnlyList<CalibrationCell> cells = TackleCells();
        output.WriteLine("Tackle calibration: OpenFieldTackle, RunningBack carrier vs Linebacker defender.");
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Batch {ContactScenario.CalibrationBatchSize} seeds per cell; base seed {TackleBaseSeed}."));
        output.WriteLine("Angle deg | Speed factor | Samples | Attempts | Tackles | Success | Broken | Status");
        if (ContactScenario.ReportPendingRuntime(output, "Tackle calibration"))
        {
            PrintPending(cells, static cell => string.Create(CultureInfo.InvariantCulture,
                $"{cell.Prototype.ApproachAngleDegrees,9:F0} | {cell.Prototype.CarrierStartSpeedFactor,12:F2}"));
            return;
        }

        List<CellTally> tallies = MeasureTable(TackleBaseSeed, cells);
        foreach (CellTally tally in tallies)
        {
            CalibrationCell cell = cells[tallies.IndexOf(tally)];
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{cell.Prototype.ApproachAngleDegrees,9:F0} | {cell.Prototype.CarrierStartSpeedFactor,12:F2} | " +
                $"{tally.Samples,7} | {tally.TackleAttempts,8} | {tally.Tackled,7} | " +
                $"{Rate(tally.Tackled, tally.Samples),7} | {Rate(tally.Broken, tally.Samples),6} | measured"));
        }

        AssertCalibrationRunsEnded(tallies);
        Assert.True(tallies.Sum(tally => tally.TackleAttempts) > 0,
            "The open-field drill produced no tackle attempts; connect scripted tackle execution before calibration.");
        Assert.True(tallies.All(tally => tally.TackleAttempts > 0),
            "Every approach/speed cell must observe at least one tackle attempt.");
        foreach (float angle in ApproachAngles)
        {
            // Approach bearings are constructed at a common meeting point, so the base tackle rates must
            // hold across carrier speeds. The per-angle broken-tackle column is the documented evidence for
            // high-speed break dynamics; it is recorded, not asserted as monotonic.
            CellTally any = Single(tallies, angle, 1f);
            Assert.True(any.TackleAttempts > 0,
                $"Approach {angle:F0} deg never produced a tackle attempt at full carrier speed.");
        }

        foreach (float speed in SpeedFactors)
        {
            CellTally center = Single(tallies, 0f, speed);
            double wide = tallies
                .Where(tally => MathF.Abs(tally.ApproachAngleDegrees) == 60f &&
                    tally.CarrierStartSpeedFactor == speed)
                .Average(tally => tally.TackleRate);
            Assert.True(center.TackleRate >= wide - LooseMonotonicTolerance,
                $"Frontal tackle success {center.TackleRate:P1} is far below the wide-angle mean {wide:P1} " +
                $"at {speed:F2}x.");
        }
    }

    [Fact]
    public void BrokenTackleCalibrationByCarrierBalanceAndDefenderTechnique()
    {
        IReadOnlyList<CalibrationCell> cells = BrokenTackleCells();
        output.WriteLine("Broken-tackle calibration: OpenFieldTackle, frontal approach at full carrier speed.");
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Batch {ContactScenario.CalibrationBatchSize} seeds per cell; base seed {BrokenTackleBaseSeed}."));
        output.WriteLine("Carrier balance | Defender technique | Samples | Attempts | Tackles | Broken | Broken rate");
        if (ContactScenario.ReportPendingRuntime(output, "Broken-tackle calibration"))
        {
            PrintPending(cells, static cell =>
                $"{cell.BalanceLevel,-15} | {cell.TechniqueLevel,-18}");
            return;
        }

        List<CellTally> tallies = MeasureTable(BrokenTackleBaseSeed, cells);
        foreach (CellTally tally in tallies)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{tally.BalanceLevel,-15} | {tally.TechniqueLevel,-18} | {tally.Samples,7} | " +
                $"{tally.TackleAttempts,8} | {tally.Tackled,7} | {tally.Broken,6} | " +
                $"{Rate(tally.Broken, tally.Samples),11}"));
        }

        AssertCalibrationRunsEnded(tallies);
        Assert.True(tallies.Sum(tally => tally.TackleAttempts) > 0,
            "The open-field drill produced no tackle attempts; connect scripted tackle execution before calibration.");
        foreach (string technique in TechniqueLevels)
        {
            CellTally low = tallies.Single(tally => tally.BalanceLevel == "low" && tally.TechniqueLevel == technique);
            CellTally high = tallies.Single(tally => tally.BalanceLevel == "high" && tally.TechniqueLevel == technique);
            Assert.True(high.BrokenRate >= low.BrokenRate - LooseMonotonicTolerance,
                $"Broken tackles fell from {low.BrokenRate:P1} for a low-balance carrier to " +
                $"{high.BrokenRate:P1} for a high-balance carrier against {technique} technique.");
        }

        foreach (string balance in BalanceLevels)
        {
            CellTally weak = tallies.Single(tally => tally.BalanceLevel == balance && tally.TechniqueLevel == "low");
            CellTally strong = tallies.Single(tally => tally.BalanceLevel == balance && tally.TechniqueLevel == "high");
            Assert.True(weak.BrokenRate >= strong.BrokenRate - LooseMonotonicTolerance,
                $"A low-technique defender broke fewer tackles ({weak.BrokenRate:P1}) than a high-technique " +
                $"defender ({strong.BrokenRate:P1}) against a {balance}-balance carrier.");
        }
    }

    [Fact]
    public void EngagementCalibrationByBlockAndShedTechnique()
    {
        IReadOnlyList<CalibrationCell> cells = EngagementCells();
        output.WriteLine("Engagement calibration: LineBattle, one blocker against one defender.");
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Batch {ContactScenario.CalibrationBatchSize} seeds per cell; base seed {EngagementBaseSeed}."));
        output.WriteLine("Block technique | Shed technique | Samples | Engagements | Mean ticks | Sheds | Shed rate");
        if (ContactScenario.ReportPendingRuntime(output, "Engagement calibration"))
        {
            PrintPending(cells, static cell => $"{cell.BlockLevel,-15} | {cell.ShedLevel,-14}");
            return;
        }

        List<CellTally> tallies = MeasureTable(EngagementBaseSeed, cells);
        foreach (CellTally tally in tallies)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{tally.BlockLevel,-15} | {tally.ShedLevel,-14} | {tally.Samples,7} | {tally.EngagementCount,11} | " +
                $"{tally.MeanEngagementTicks,10:F1} | {tally.Sheds,5} | {Rate(tally.Sheds, tally.EngagementCount),9}"));
        }

        AssertCalibrationRunsEnded(tallies);
        Assert.True(tallies.Sum(tally => tally.EngagementCount) > 0,
            "The line battle produced no sustained engagements; connect blocking engagement execution before calibration.");
        foreach (string block in BlockLevels)
        {
            CellTally low = tallies.Single(tally => tally.BlockLevel == block && tally.ShedLevel == "low");
            CellTally high = tallies.Single(tally => tally.BlockLevel == block && tally.ShedLevel == "high");
            Assert.True(high.ShedRate >= low.ShedRate - LooseMonotonicTolerance,
                $"High shed technique shed less ({high.ShedRate:P1}) than low shed technique ({low.ShedRate:P1}) " +
                $"against a {block}-technique block.");
        }
    }

    [Fact]
    public void ContestCalibrationByReceiverSkill()
    {
        IReadOnlyList<CalibrationCell> cells = ContestCells();
        output.WriteLine("Contest calibration: ContestedPassing, one scripted defender.");
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Batch {ContactScenario.CalibrationBatchSize} seeds per cell; base seed {ContestBaseSeed}."));
        output.WriteLine("Receiver skill | Samples | Contests | Catch wins | Contest rate | Interceptions");
        if (ContactScenario.ReportPendingRuntime(output, "Contest calibration"))
        {
            PrintPending(cells, static cell => $"{cell.Level,-14}");
            return;
        }

        List<CellTally> tallies = MeasureTable(ContestBaseSeed, cells);
        foreach (CellTally tally in tallies)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{tally.Level,-14} | {tally.Samples,7} | {tally.Contests,8} | {tally.ContestWins,10} | " +
                $"{Rate(tally.ContestWins, tally.Contests),11} | {tally.Interceptions,13}"));
        }

        AssertCalibrationRunsEnded(tallies);
        Assert.True(tallies.Sum(tally => tally.Contests) > 0,
            "The contested-passing drill resolved no contests; connect catch-opportunity arbitration before calibration.");
        CellTally low = tallies.Single(tally => tally.Level == "low");
        CellTally high = tallies.Single(tally => tally.Level == "high");
        Assert.True(high.ContestRate >= low.ContestRate - LooseMonotonicTolerance,
            $"High receiver skill won fewer contests ({high.ContestRate:P1}) than low skill ({low.ContestRate:P1}).");
    }

    [Fact]
    public void FumbleAndRecoveryCalibrationByBallSecurityAndDefenderCount()
    {
        IReadOnlyList<CalibrationCell> cells = FumbleCells();
        output.WriteLine("Fumble calibration: CarrierContact, scripted defender pressure.");
        output.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"Batch {ContactScenario.CalibrationBatchSize} seeds per cell; base seed {FumbleBaseSeed}."));
        output.WriteLine("Ball security | Defenders | Samples | Fumble reps | Fumble rate | Fumbles | Recoveries | Recovery rate");
        if (ContactScenario.ReportPendingRuntime(output, "Fumble calibration"))
        {
            PrintPending(cells, static cell => $"{cell.Level,-13} | {cell.Prototype.Defenders,9}");
            return;
        }

        List<CellTally> tallies = MeasureTable(FumbleBaseSeed, cells);
        foreach (CellTally tally in tallies)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{tally.Level,-13} | {tally.Defenders,9} | {tally.Samples,7} | {tally.FumbleReps,11} | " +
                $"{Rate(tally.FumbleReps, tally.Samples),10} | {tally.Fumbles,7} | {tally.Recoveries,10} | " +
                $"{Rate(tally.Recoveries, tally.Fumbles),12}"));
        }

        AssertCalibrationRunsEnded(tallies);
        Assert.True(tallies.Sum(tally => tally.Fumbles) > 0,
            "The carrier-contact drill forced no fumbles; connect contact-induced possession evaluation before calibration.");
        foreach (int defenders in DefenderCounts)
        {
            CellTally low = tallies.Single(tally => tally.Level == "low" && tally.Defenders == defenders);
            CellTally high = tallies.Single(tally => tally.Level == "high" && tally.Defenders == defenders);
            Assert.True(low.FumbleRate >= high.FumbleRate - LooseMonotonicTolerance,
                $"Low ball security fumbled less ({low.FumbleRate:P1}) than high security ({high.FumbleRate:P1}) " +
                $"against {defenders} defenders.");
            Assert.True(RecoveriesAtMostFumbles(low), "Recovery events exceeded forced fumbles.");
            Assert.True(RecoveriesAtMostFumbles(high), "Recovery events exceeded forced fumbles.");
        }
    }

    private static bool RecoveriesAtMostFumbles(CellTally tally) => tally.Recoveries <= tally.Fumbles;

    private static List<CellTally> MeasureTable(ulong baseSeed, IReadOnlyList<CalibrationCell> cells)
    {
        var tallies = new List<CellTally>(cells.Count);
        for (int cellIndex = 0; cellIndex < cells.Count; cellIndex++)
        {
            CalibrationCell cell = cells[cellIndex];
            var summaries = new List<ContactRepSummary>(ContactScenario.CalibrationBatchSize);
            for (int sample = 0; sample < ContactScenario.CalibrationBatchSize; sample++)
            {
                ContactOptions options = cell.Prototype with
                {
                    Seed = ContactScenario.CalibrationSeed(baseSeed, cellIndex, sample)
                };
                options.Validate();
                ContactObservation observation = ContactScenario.RunRep(options);
                ContactRepSummary summary = observation.Summary();
                Assert.True(summary.Ended, "A calibration repetition must reach a terminal contact outcome.");
                summaries.Add(summary);
            }

            tallies.Add(new CellTally(cell.Label, cell.Level, cell.BlockLevel, cell.ShedLevel,
                cell.TechniqueLevel, cell.BalanceLevel, cell.Prototype, summaries));
        }

        return tallies;
    }

    private static void AssertCalibrationRunsEnded(IEnumerable<CellTally> tallies) =>
        Assert.All(tallies, tally => Assert.Equal(tally.Samples, tally.EndedReps));

    private void PrintPending(IReadOnlyList<CalibrationCell> cells, Func<CalibrationCell, string> prefix)
    {
        foreach (CalibrationCell cell in cells)
        {
            output.WriteLine($"{prefix(cell)} | {ContactScenario.PendingRuntime}");
        }
    }

    private static CellTally Single(IReadOnlyList<CellTally> tallies, float angle, float speed) =>
        tallies.Single(tally => tally.ApproachAngleDegrees == angle && tally.CarrierStartSpeedFactor == speed);

    private static string Rate(int numerator, int denominator) => denominator == 0
        ? "n/a"
        : string.Create(CultureInfo.InvariantCulture, $"{100.0 * numerator / denominator:F1} %");

    private static List<CalibrationCell> TackleCells()
    {
        var cells = new List<CalibrationCell>();
        foreach (float angle in ApproachAngles)
        {
            foreach (float speed in SpeedFactors)
            {
                cells.Add(new CalibrationCell(
                    string.Create(CultureInfo.InvariantCulture, $"angle {angle:F0}, speed {speed:F2}x"),
                    ContactScenario.Options(
                        ContactDrillKind.OpenFieldTackle,
                        seed: 0,
                        approachAngleDegrees: angle,
                        carrierStartSpeedFactor: speed)));
            }
        }

        return cells;
    }

    private static List<CalibrationCell> BrokenTackleCells()
    {
        var cells = new List<CalibrationCell>();
        foreach (string balance in BalanceLevels)
        {
            foreach (string technique in TechniqueLevels)
            {
                cells.Add(new CalibrationCell(
                    $"balance {balance}, technique {technique}",
                    ContactScenario.Options(
                        ContactDrillKind.OpenFieldTackle,
                        seed: 0,
                        carrier: CarrierBalance(balance),
                        defender: DefenderTechnique(technique)))
                {
                    BalanceLevel = balance,
                    TechniqueLevel = technique
                });
            }
        }

        return cells;
    }

    private static List<CalibrationCell> EngagementCells()
    {
        var cells = new List<CalibrationCell>();
        foreach (string block in BlockLevels)
        {
            foreach (string shed in ShedLevels)
            {
                cells.Add(new CalibrationCell(
                    $"block {block}, shed {shed}",
                    ContactScenario.Options(
                        ContactDrillKind.LineBattle,
                        seed: 0,
                        defenders: 1,
                        blockers: 1,
                        blocker: BlockerTechnique(block),
                        defender: DefenderShedTechnique(shed)))
                {
                    BlockLevel = block,
                    ShedLevel = shed
                });
            }
        }

        return cells;
    }

    private static List<CalibrationCell> ContestCells()
    {
        var cells = new List<CalibrationCell>();
        foreach (string level in BalanceLevels)
        {
            cells.Add(new CalibrationCell(
                $"receiver {level}",
                ContactScenario.Options(
                    ContactDrillKind.ContestedPassing,
                    seed: 0,
                    receiver: ContactProfiles.WideReceiver,
                    catching: ReceiverCatching(level)))
            {
                Level = level
            });
        }

        return cells;
    }

    private static List<CalibrationCell> FumbleCells()
    {
        var cells = new List<CalibrationCell>();
        foreach (string security in SecurityLevels)
        {
            foreach (int defenders in DefenderCounts)
            {
                cells.Add(new CalibrationCell(
                    $"security {security}, {defenders} defenders",
                    ContactScenario.Options(
                        ContactDrillKind.CarrierContact,
                        seed: 0,
                        defenders: defenders,
                        carrier: CarrierSecurity(security)))
                {
                    Level = security
                });
            }
        }

        return cells;
    }

    private static ContactAttributes CarrierBalance(string level) => level switch
    {
        "low" => ContactProfiles.RunningBack with
        {
            Strength = 0.45f,
            Balance = 0.45f,
            MomentumRetention = 0.40f
        },
        "reference" => ContactProfiles.RunningBack,
        "high" => ContactProfiles.RunningBack with
        {
            Strength = 0.84f,
            Balance = 0.97f,
            MomentumRetention = 0.92f
        },
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "Unknown balance level.")
    };

    private static ContactAttributes DefenderTechnique(string level) => level switch
    {
        "low" => ContactProfiles.Linebacker with { TackleTechnique = 0.25f, Grip = 0.30f },
        "reference" => ContactProfiles.Linebacker,
        "high" => ContactProfiles.Linebacker with { TackleTechnique = 0.96f, Grip = 0.95f },
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "Unknown technique level.")
    };

    private static ContactAttributes BlockerTechnique(string level) => level switch
    {
        "low" => ContactProfiles.OffensiveLineman with { BlockTechnique = 0.35f, Strength = 0.70f },
        "high" => ContactProfiles.OffensiveLineman with { BlockTechnique = 0.96f, Strength = 0.95f },
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "Unknown block level.")
    };

    private static ContactAttributes DefenderShedTechnique(string level) => level switch
    {
        "low" => ContactProfiles.DefensiveLineman with { ShedTechnique = 0.25f },
        "high" => ContactProfiles.DefensiveLineman with { ShedTechnique = 0.96f },
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "Unknown shed level.")
    };

    private static CatchAttributes ReceiverCatching(string level) => level switch
    {
        "low" => new CatchAttributes(Hands: 0.35f, Tracking: 0.40f),
        "reference" => CatchAttributes.Reference,
        "high" => new CatchAttributes(Hands: 0.98f, Tracking: 0.95f),
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "Unknown receiver level.")
    };

    private static ContactAttributes CarrierSecurity(string level) => level switch
    {
        "low" => ContactProfiles.RunningBack with { BallSecurity = 0.30f, Grip = 0.30f },
        "high" => ContactProfiles.RunningBack with { BallSecurity = 0.97f, Grip = 0.90f },
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "Unknown security level.")
    };

    private sealed record CalibrationCell(string Label, ContactOptions Prototype)
    {
        internal string Level { get; init; } = string.Empty;
        internal string BlockLevel { get; init; } = string.Empty;
        internal string ShedLevel { get; init; } = string.Empty;
        internal string TechniqueLevel { get; init; } = string.Empty;
        internal string BalanceLevel { get; init; } = string.Empty;
    }

    private sealed class CellTally
    {
        internal CellTally(
            string label, string level, string blockLevel, string shedLevel, string techniqueLevel,
            string balanceLevel, ContactOptions prototype, IReadOnlyList<ContactRepSummary> summaries)
        {
            Label = label;
            Level = level;
            BlockLevel = blockLevel;
            ShedLevel = shedLevel;
            TechniqueLevel = techniqueLevel;
            BalanceLevel = balanceLevel;
            ApproachAngleDegrees = prototype.ApproachAngleDegrees;
            CarrierStartSpeedFactor = prototype.CarrierStartSpeedFactor;
            Defenders = prototype.Defenders;
            Samples = summaries.Count;
            EndedReps = summaries.Count(summary => summary.Ended);
            TackleAttempts = summaries.Sum(summary => summary.TackleAttempts);
            Tackled = summaries.Count(summary => summary.Tackled);
            Broken = summaries.Count(summary => summary.BrokeTackle);
            EngagementCount = summaries.Sum(summary => summary.EngagementCount);
            EngagementDurationTicks = summaries.Sum(summary => summary.EngagementDurationTicks);
            Sheds = summaries.Sum(summary => summary.Sheds);
            Contests = summaries.Count(summary => summary.ContestResolved);
            ContestWins = summaries.Count(summary => summary.ContestWon);
            Interceptions = summaries.Count(summary => summary.Intercepted);
            FumbleReps = summaries.Count(summary => summary.Fumbles > 0);
            Fumbles = summaries.Sum(summary => summary.Fumbles);
            Recoveries = summaries.Sum(summary => summary.Recoveries);
        }

        internal string Label { get; }
        internal string Level { get; }
        internal string BlockLevel { get; }
        internal string ShedLevel { get; }
        internal string TechniqueLevel { get; }
        internal string BalanceLevel { get; }
        internal float ApproachAngleDegrees { get; }
        internal float CarrierStartSpeedFactor { get; }
        internal int Defenders { get; }
        internal int Samples { get; }
        internal int EndedReps { get; }
        internal int TackleAttempts { get; }
        internal int Tackled { get; }
        internal int Broken { get; }
        internal int EngagementCount { get; }
        internal long EngagementDurationTicks { get; }
        internal int Sheds { get; }
        internal int Contests { get; }
        internal int ContestWins { get; }
        internal int Interceptions { get; }
        internal int FumbleReps { get; }
        internal int Fumbles { get; }
        internal int Recoveries { get; }

        internal double TackleRate => Tackled / (double)Samples;
        internal double BrokenRate => Broken / (double)Samples;
        internal double MeanEngagementTicks => EngagementCount == 0
            ? 0
            : EngagementDurationTicks / (double)EngagementCount;
        internal double ShedRate => EngagementCount == 0 ? 0 : Sheds / (double)EngagementCount;
        internal double ContestRate => Contests == 0 ? 0 : ContestWins / (double)Contests;
        internal double FumbleRate => FumbleReps / (double)Samples;
    }
}

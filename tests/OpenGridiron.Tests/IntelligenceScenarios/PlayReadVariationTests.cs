// SPDX-License-Identifier: Apache-2.0

using System.Text.Json.Nodes;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.IntelligenceScenarios;

/// <summary>
/// M4-05 read-variation evidence. The same committed offense must commit at least two distinct
/// (decision, target slot) reads against the three coverage shells, and the read must not change when the
/// defensive playbook is re-serialized with different assignment depths while slots, alignments and
/// coverage targets stay identical.
/// </summary>
public sealed class PlayReadVariationTests(ITestOutputHelper output)
{
    private const ulong FixedSeed = 42;
    private const float SemanticsNeutralDepthMeters = 5f;

    [Fact]
    public void SameOffenseCommitsMultipleReadsAcrossShellsAtAFixedSeed()
    {
        foreach (string offenseId in PlayScenario.Offenses)
        {
            var reads = new Dictionary<CoverageShell, (DecisionTrace Decision, int TargetSlot)>();
            foreach (CoverageShell shell in Shells())
            {
                PlayRep rep = PlayScenario.Run(offenseId, shell, FixedSeed);
                Assert.True(rep.Ended, $"{PlayScenario.Label(rep)} did not reach a terminal rep.");
                reads[shell] = (rep.Decision, rep.TargetSlot);
            }

            output.WriteLine($"{offenseId} seed={FixedSeed}: " + string.Join(", ",
                reads.Select(pair => $"{pair.Key}={pair.Value.Decision}/{pair.Value.TargetSlot}")));
            int distinct = reads.Values.Distinct().Count();
            Assert.True(distinct >= 2,
                $"{offenseId} produced one committed read across shells at seed {FixedSeed}: " +
                string.Join(", ", reads.Select(pair => $"{pair.Key}={pair.Value.Decision}/{pair.Value.TargetSlot}")));
        }
    }

    [Fact]
    public void TwentySeedBatchRecordsReadDistributionsPerShell()
    {
        foreach (string offenseId in PlayScenario.Offenses)
        {
            var distributions = new Dictionary<CoverageShell, SortedDictionary<string, int>>();
            foreach (CoverageShell shell in Shells())
            {
                var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
                foreach (ulong seed in PlayScenario.ReadBatchSeeds)
                {
                    PlayRep rep = PlayScenario.Run(offenseId, shell, seed);
                    Assert.True(rep.Ended, $"{PlayScenario.Label(rep)} did not reach a terminal rep.");
                    string read = $"{rep.Decision}/{rep.TargetSlot}";
                    counts[read] = counts.GetValueOrDefault(read) + 1;
                }

                Assert.Equal(PlayScenario.ReadBatchSeeds.Length, counts.Values.Sum());
                distributions[shell] = counts;
                output.WriteLine($"| {offenseId} | {shell} | " +
                    $"{string.Join(", ", counts.Select(pair => $"{pair.Key} x{pair.Value}"))} |");
            }

            int distinct = distributions.Values.SelectMany(static counts => counts.Keys).Distinct().Count();
            Assert.True(distinct >= 2,
                $"{offenseId} produced one committed read across the 20-seed shell batch: " +
                string.Join("; ", distributions.Select(pair =>
                    $"{pair.Key}={string.Join(',', pair.Value.Keys)}")));
        }
    }

    [Fact]
    public void DefensiveAssignmentDepthChangesDoNotChangeTheQuarterbackRead()
    {
        string directory = Path.Combine(Path.GetTempPath(), "opengridiron-m4-05", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var variants = new Dictionary<string, PlayDefinition>(StringComparer.Ordinal);
            foreach (string defenseId in new[] { "cover1", "cover2", "cover3" })
            {
                string sourcePath = Path.Combine(PlayScenario.PlaysRoot, defenseId + ".defense.json");
                PlayDefinition original = PlaybookLoader.LoadFile(sourcePath);
                JsonNode root = JsonNode.Parse(File.ReadAllText(sourcePath))
                    ?? throw new InvalidOperationException($"Fixture {defenseId} did not parse.");
                foreach (JsonNode? assignment in root["assignments"]!.AsArray())
                {
                    assignment!["depthMeters"] = SemanticsNeutralDepthMeters;
                }

                string variantPath = Path.Combine(directory, defenseId + ".variant.defense.json");
                File.WriteAllText(variantPath, root.ToJsonString());
                PlayDefinition variant = PlaybookLoader.LoadFile(variantPath);

                Assert.Equal(original.Slots, variant.Slots);
                Assert.Equal(original.Assignments.Count, variant.Assignments.Count);
                bool anyChanged = false;
                for (int index = 0; index < original.Assignments.Count; index++)
                {
                    PlayAssignment before = original.Assignments[index];
                    PlayAssignment after = variant.Assignments[index];
                    Assert.Equal(before.Slot, after.Slot);
                    Assert.Equal(before.Kind, after.Kind);
                    Assert.Equal(before.Route, after.Route);
                    Assert.Equal(before.TargetSlot, after.TargetSlot);
                    Assert.Equal(before.ZoneCenter, after.ZoneCenter);
                    Assert.Equal(SemanticsNeutralDepthMeters, after.DepthMeters);
                    anyChanged |= before.DepthMeters != after.DepthMeters;
                }

                Assert.True(anyChanged, $"{defenseId} variant did not change any assignment depth.");
                Assert.NotEqual(
                    PlaybookLoader.ComputeDigest(original), PlaybookLoader.ComputeDigest(variant));
                variants[defenseId] = variant;
            }

            int comparisons = 0;
            foreach (ScenarioMatchup matchup in PlayScenario.Matrix)
            {
                PlayDefinition offense = PlayScenario.LoadOffense(matchup.OffenseId);
                PlayDefinition originalDefense = PlayScenario.LoadDefense(matchup.DefenseId);
                PlayDefinition variantDefense = variants[matchup.DefenseId];
                foreach (ulong seed in PlayScenario.Seeds)
                {
                    PlayRep original = PlayScenario.Run(
                        new PlayOptions(offense, originalDefense, matchup.Shell, seed));
                    PlayRep variant = PlayScenario.Run(
                        new PlayOptions(offense, variantDefense, matchup.Shell, seed));
                    Assert.True(original.Ended && variant.Ended, "Both blindness variants must reach a terminal rep.");
                    Assert.Equal(original.Decision, variant.Decision);
                    Assert.Equal(original.TargetSlot, variant.TargetSlot);
                    comparisons++;
                }
            }

            Assert.Equal(PlayScenario.Matrix.Count * PlayScenario.Seeds.Length, comparisons);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static CoverageShell[] Shells() =>
        [CoverageShell.Man, CoverageShell.Cover2, CoverageShell.Cover3];
}

// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using OpenGridiron.Cli;
using OpenGridiron.Contracts;
using OpenGridiron.Tests.Cli;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Golden;

public sealed class GoldenCorpusTests(ITestOutputHelper output)
{
    [Fact]
    public void V6CorpusPreservesPublishedSeedsAndCoversAllMatrixCellsAndRequiredOutcomes()
    {
        string corpusPath = Path.Combine(GoldenTraceTests.GoldensDirectory, "corpus.v6.json");
        GoldenCorpus corpus = GoldenCorpus.Read(File.ReadAllBytes(corpusPath));
        Assert.Equal(6, corpus.SchemaVersion);
        GoldenCorpus v4 = GoldenCorpus.Read(File.ReadAllBytes(Path.Combine(GoldenTraceTests.GoldensDirectory, "corpus.v4.json")));
        // GF-26 slowed strong-arm bullets, so the published touchback seed 378 no longer ends in a touchback.
        // It is the only reseeded case; every other seed stays as published.
        GoldenCase[] expected = [.. v4.Cases.Select(static entry =>
            entry.Id == "target-touchback" ? entry with { Seed = 950 } : entry)];
        Assert.Equal(expected, corpus.Cases);
        GoldenCorpus v5 = GoldenCorpus.Read(File.ReadAllBytes(Path.Combine(GoldenTraceTests.GoldensDirectory, "corpus.v5.json")));
        Assert.Equal(v4.Cases, v5.Cases);
        using JsonDocument v3 = JsonDocument.Parse(File.ReadAllBytes(
            Path.Combine(GoldenTraceTests.GoldensDirectory, "manifest.v3.json")));
        Assert.Equal(v3.RootElement.GetProperty("cases").EnumerateArray().Select(static entry =>
                (entry.GetProperty("id").GetString()!, entry.GetProperty("seed").GetUInt64())),
            v4.Cases.Select(static entry => (entry.Id, entry.Seed)));
        string root = Path.Combine(CliTestSupport.RepoRoot(), "content", "base", "plays");
        GoldenPlay[] plays = corpus.Resolve(root);
        var selected = plays.Select(static play => (Play: play, Outcome: GoldenTrace.Inspect(play))).ToArray();
        var matrix = selected.Where(static entry => entry.Play.Case.Notes.StartsWith("Matrix:", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(128, matrix.Length);
        Assert.Equal(8, matrix.Select(static entry => entry.Play.Case.Offense).Distinct().Count());
        Assert.Equal(8, matrix.Select(static entry => entry.Play.Case.Defense).Distinct().Count());
        var cells = matrix.GroupBy(static entry => (entry.Play.Case.Offense, entry.Play.Case.Defense)).ToArray();
        Assert.Equal(64, cells.Length);
        Assert.All(cells, static cell =>
        {
            Assert.Equal(2, cell.Select(static entry => entry.Play.Case.Seed).Distinct().Count());
            Assert.Equal(new[] { -1, 1 }, cell.Select(static entry => entry.Play.Case.AttackSign).Order());
        });
        Assert.Contains(matrix, static entry => entry.Play.Case.AttackSign * entry.Play.Case.LosXMeters >= 27.432);
        foreach (var entry in selected)
        {
            if (entry.Play.Case.TargetOutcome is { } target)
            {
                Assert.True(entry.Outcome.Outcomes.Contains(target),
                    $"{entry.Play.Case.Id} at seed {entry.Play.Case.Seed} no longer covers {target}.");
            }
        }

        var covered = selected.SelectMany(static entry => entry.Outcome.Outcomes).ToHashSet();
        GoldenOutcomeKind[] required = Enum.GetValues<GoldenOutcomeKind>();
        foreach (GoldenOutcomeKind kind in required)
        {
            output.WriteLine($"{kind}: {selected.Count(entry => entry.Outcome.Outcomes.Contains(kind))}");
        }
        Assert.All(required, kind => Assert.Contains(kind, covered));
        Assert.Equal(required, selected.Select(static entry => entry.Play.Case.TargetOutcome)
            .OfType<GoldenOutcomeKind>().Distinct().Order());

        // D-059 coverage: Flip, bootleg play action, motion/jet, a designed QB run and sim/match defenses.
        Assert.Contains(selected, static entry => entry.Play.Case.StrengthCall == DefensiveStrengthCall.Flip);
        Assert.Contains(selected, static entry => entry.Play.Options.Offense.Concept == PlayConcept.Bootleg &&
            entry.Outcome.Outcomes.Contains(GoldenOutcomeKind.PlayActionCompletion));
        Assert.Contains(selected, static entry => entry.Play.Case.Offense.Contains("jet", StringComparison.Ordinal));
        Assert.Contains(selected, static entry => entry.Play.Case.Offense == "shotgun-qb-draw");
        Assert.Contains(selected, static entry => entry.Play.Case.Defense.Contains("sim", StringComparison.Ordinal));
        Assert.Contains(selected, static entry => entry.Play.Case.Defense.Contains("match", StringComparison.Ordinal));
    }
}

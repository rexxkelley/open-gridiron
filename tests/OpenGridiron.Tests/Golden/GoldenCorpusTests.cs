// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Cli;
using OpenGridiron.Contracts;
using OpenGridiron.Tests.Cli;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Golden;

public sealed class GoldenCorpusTests(ITestOutputHelper output)
{
    [Fact]
    public void V3CorpusCoversAllMatrixCellsAndRequiredOutcomes()
    {
        string corpusPath = Path.Combine(GoldenTraceTests.GoldensDirectory, "corpus.v3.json");
        GoldenCorpus corpus = GoldenCorpus.Read(File.ReadAllBytes(corpusPath));
        Assert.Equal(3, corpus.SchemaVersion);
        string root = Path.Combine(CliTestSupport.RepoRoot(), "content", "base", "plays");
        GoldenPlay[] plays = corpus.Resolve(root);
        var rejections = new GoldenRejections();
        GoldenSelection[] selected = GoldenCorpus.Select(plays, rejections);
        output.WriteLine(rejections.ToString());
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
        foreach (GoldenSelection entry in selected)
        {
            Assert.True(entry.Outcome.MinimumMargin?.Relative >= GoldenMargins.RequiredMinimum, entry.Play.Case.Id);
            if (entry.Play.Case.TargetOutcome is { } target)
            {
                Assert.Contains(target, entry.Outcome.Outcomes);
                Assert.True(entry.Play.Case.Seed >= entry.RequestedSeed, entry.Play.Case.Id);
            }
        }

        var covered = selected.SelectMany(static entry => entry.Outcome.Outcomes).ToHashSet();
        GoldenOutcomeKind[] required = Enum.GetValues<GoldenOutcomeKind>();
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

// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Cli;
using OpenGridiron.Tests.Cli;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Golden;

public sealed class GoldenCorpusTests(ITestOutputHelper output)
{
    [Fact]
    public void V2CorpusCoversAllMatrixCellsAndRequiredOutcomes()
    {
        string corpusPath = Path.Combine(GoldenTraceTests.GoldensDirectory, "corpus.v2.json");
        GoldenCorpus corpus = GoldenCorpus.Read(File.ReadAllBytes(corpusPath));
        Assert.Equal(2, corpus.SchemaVersion);
        string root = Path.Combine(CliTestSupport.RepoRoot(), "content", "base", "plays");
        GoldenPlay[] plays = corpus.Resolve(root);
        var rejections = new GoldenRejections();
        GoldenSelection[] selected = GoldenCorpus.Select(plays, rejections);
        output.WriteLine(rejections.ToString());
        var matrix = selected.Where(static entry => entry.Play.Case.TargetOutcome is null).ToArray();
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
        // No qualifying QB scramble run was found in the bounded searches documented in golden-format.md.
        GoldenOutcomeKind[] required = Enum.GetValues<GoldenOutcomeKind>()
            .Where(static kind => kind != GoldenOutcomeKind.QuarterbackScrambleRun).ToArray();
        Assert.All(required, kind => Assert.Contains(kind, covered));
        Assert.Equal(required, selected.Select(static entry => entry.Play.Case.TargetOutcome)
            .OfType<GoldenOutcomeKind>().Order());
    }
}

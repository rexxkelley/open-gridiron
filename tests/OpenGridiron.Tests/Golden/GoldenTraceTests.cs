// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using OpenGridiron.Cli;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Tests.Cli;
using Xunit;

namespace OpenGridiron.Tests.Golden;

public sealed class GoldenTraceTests
{
    internal static string GoldensDirectory => Path.Combine(CliTestSupport.RepoRoot(), "playlab", "goldens");

    [Fact]
    public void FiveCorpusCasesProduceIdenticalGoldenBytes()
    {
        GoldenPlay[] plays = Corpus();
        Assert.True(plays.Length >= 5);
        foreach (GoldenPlay play in plays.Take(5))
        {
            using var first = new MemoryStream();
            using var second = new MemoryStream();
            GoldenOutcome outcome = GoldenTrace.Write(play, first);
            Assert.Equal(outcome, GoldenTrace.Write(play, second));
            bool identical = first.GetBuffer().AsSpan(0, checked((int)first.Length))
                .SequenceEqual(second.GetBuffer().AsSpan(0, checked((int)second.Length)));
            Assert.True(identical, $"Case {play.Case.Id} changed between runs.");

            using JsonDocument document = JsonDocument.Parse(first.GetBuffer().AsMemory(0, checked((int)first.Length)));
            JsonElement root = document.RootElement;
            Assert.True(root.GetProperty("resolved").GetProperty("usesFullField").GetBoolean());
            JsonElement ticks = root.GetProperty("ticks");
            Assert.Equal(outcome.TickCount, ticks.GetArrayLength());
            Assert.Contains(ticks[ticks.GetArrayLength() - 1].GetProperty("events").EnumerateArray(),
                static evt => evt.GetProperty("kind").GetString() == "PracticeRepEnded");
            Assert.All(ticks.EnumerateArray(), static tick =>
                Assert.Equal(22, tick.GetProperty("plannedIntents").GetArrayLength()));
            JsonElement player = ticks[0].GetProperty("state").GetProperty("players")[0];
            Assert.Equal(GoldenJson.Bits(player.GetProperty("heading").GetDouble()), player.GetProperty("headingb").GetString());
        }
    }

    [Fact]
    public void RecorderAndTickCapturePreserveStateHashAndCopyPlannedIntents()
    {
        PlayOptions options = Corpus()[0].Options;
        using MatchRunner captured = PlayDrill.Create(options with { IncludeDecisionDiagnostics = true });
        using MatchRunner baseline = PlayDrill.Create(options);
        Assert.Null(SplitMix64.Recorder);
        Assert.Equal(baseline.ComputeStateHash(), captured.ComputeStateHash());
        ulong lastOutcomesState = captured.CaptureDiagnosticState().Random.Outcomes;
        DiagnosticTick first = captured.AdvanceDiagnosticTick();
        DiagnosticIntent[] firstIntents = first.Intents.ToArray();
        DiagnosticTick latest = first;
        int draws = 0;
        do
        {
            StepResult expected = baseline.AdvanceOneTick();
            Assert.Equal(expected.Events, latest.Events);
            Assert.Equal(baseline.ComputeStateHash(), captured.ComputeStateHash());
            Assert.Null(SplitMix64.Recorder);
            Assert.Equal(SplitMix64.StateAfter(lastOutcomesState, (ulong)latest.Draws.Length), latest.State.Random.Outcomes);
            lastOutcomesState = latest.State.Random.Outcomes;
            draws += latest.Draws.Length;
            if (latest.Events.Any(static evt => evt.Kind == SimulationEventKind.PracticeRepEnded))
            {
                break;
            }

            latest = captured.AdvanceDiagnosticTick();
        }
        while (latest.State.Snapshot.Tick.Value < GoldenTrace.MaximumTicks);

        Assert.Contains(latest.Events, static evt => evt.Kind == SimulationEventKind.PracticeRepEnded);
        Assert.True(draws > 0);
        Assert.Equal(firstIntents, first.Intents.ToArray());
        Assert.Equal(Enumerable.Range(1, 22), first.Intents.Select(static intent => intent.PlayerId.Value));
    }

    [Fact]
    public void UnitIntervalRecordsExactlyOneRawDrawAtItsCaller()
    {
        var reference = new SplitMix64(0);
        ulong expected = reference.Next();
        Assert.Equal(0xE220A8397B1DCDAFUL, expected);
        List<RandomDraw> recorder = [];
        List<RandomDraw>? previous = SplitMix64.Recorder;
        try
        {
            SplitMix64.Recorder = recorder;
            var rng = new SplitMix64(0);
            int callerLine = Line() + 1;
            double interval = rng.NextUnitInterval();
            RandomDraw draw = Assert.Single(recorder);
            Assert.Equal(FormattableString.Invariant($"tests/OpenGridiron.Tests/Golden/GoldenTraceTests.cs:{callerLine}"), draw.Site);
            Assert.Equal(expected, draw.Value);
            Assert.Equal((expected >> 11) * (1.0 / (1UL << 53)), interval);
            Assert.Equal(reference.State, rng.State);
        }
        finally
        {
            SplitMix64.Recorder = previous;
        }
    }

    [Theory]
    [InlineData("../escaped", 1)]
    [InlineData("bad-sign", 0)]
    public void CorpusRejectsInvalidCaseInput(string id, int attackSign)
    {
        byte[] corpus = Encoding.UTF8.GetBytes($$"""
            {"schemaVersion":1,"cases":[{"id":"{{id}}","offense":"empty-choice","defense":"cover1","seed":42,
            "losXMeters":0,"attackSign":{{attackSign}},"notes":"invalid case"}]}
            """);
        Assert.Throws<CliMalformedInputException>(() => GoldenCorpus.Read(corpus));
    }

    private static int Line([CallerLineNumber] int line = 0) => line;

    private static GoldenPlay[] Corpus()
    {
        GoldenCorpus corpus = GoldenCorpus.Read(File.ReadAllBytes(Path.Combine(GoldensDirectory, "corpus.v1.json")));
        return corpus.Resolve(Path.Combine(CliTestSupport.RepoRoot(), "content", "base", "plays"));
    }
}

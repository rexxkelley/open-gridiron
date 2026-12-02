// SPDX-License-Identifier: Apache-2.0

using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenGridiron.Cli;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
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
        using JsonDocument v1 = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(GoldensDirectory, "manifest.v1.json")));
        var archived = v1.RootElement.GetProperty("cases").EnumerateArray()
            .ToDictionary(static item => item.GetProperty("id").GetString()!, static item => item.GetProperty("sha256").GetString());
        Assert.True(plays.Length >= 5);
        foreach (GoldenPlay play in plays.Take(5))
        {
            using var first = new MemoryStream();
            using var second = new MemoryStream();
            GoldenOutcome outcome = GoldenTrace.Write(play, first);
            GoldenTrace.Write(play, second);
            bool identical = first.GetBuffer().AsSpan(0, checked((int)first.Length))
                .SequenceEqual(second.GetBuffer().AsSpan(0, checked((int)second.Length)));
            Assert.True(identical, $"Case {play.Case.Id} changed between runs.");

            using JsonDocument document = JsonDocument.Parse(first.GetBuffer().AsMemory(0, checked((int)first.Length)));
            JsonElement root = document.RootElement;
            Assert.Equal(6, root.GetProperty("schemaVersion").GetInt32());
            Assert.NotEqual(archived[play.Case.Id], Convert.ToHexStringLower(SHA256.HashData(
                first.GetBuffer().AsSpan(0, checked((int)first.Length)))));
            Assert.False(root.GetProperty("initial").GetProperty("latent").GetProperty("play")
                .TryGetProperty("committedSnapshot", out _));
            Assert.True(root.GetProperty("resolved").GetProperty("usesFullField").GetBoolean());
            JsonElement ticks = root.GetProperty("ticks");
            Assert.Equal(outcome.TickCount, ticks.GetArrayLength());
            Assert.Contains(ticks[ticks.GetArrayLength() - 1].GetProperty("events").EnumerateArray(),
                static evt => evt.GetProperty("kind").GetString() == "PracticeRepEnded");
            Assert.All(ticks.EnumerateArray(), static tick =>
            {
                Assert.Equal(22, tick.GetProperty("plannedIntents").GetArrayLength());
                JsonElement proposed = tick.GetProperty("proposedPlayers");
                Assert.Equal(22, proposed.GetArrayLength());
                Assert.Equal(Enumerable.Range(1, 22), proposed.EnumerateArray().Select(static player =>
                    player.GetProperty("id").GetInt32()));
                Assert.Equal(GoldenJson.Bits(proposed[0].GetProperty("heading").GetDouble()),
                    proposed[0].GetProperty("headingb").GetString());
                Assert.Equal(JsonValueKind.Array, tick.GetProperty("math").ValueKind);
                Assert.All(tick.GetProperty("math").EnumerateArray(),
                    static entry => Assert.InRange(entry[0].GetInt32(), 0, 5));
                // D-075a: every ball-stage tape belongs to a captured Step output.
                if (tick.GetProperty("math").EnumerateArray().Any(static entry => entry[0].GetInt32() == 3))
                {
                    Assert.Equal(JsonValueKind.Object, tick.GetProperty("steppedBall").ValueKind);
                }
            });
            JsonElement call = ticks.EnumerateArray().SelectMany(static tick => tick.GetProperty("math").EnumerateArray())
                .First(static call => call[0].GetInt32() == 1 && call[1].GetInt32() == 3);
            Assert.Equal(6, call.GetArrayLength());
            Assert.Equal(1, call[2].GetInt32());
            Assert.Equal(16, call[3].GetString()!.Length);
            Assert.Equal(16, call[4].GetString()!.Length);
            Assert.Equal(16, call[5].GetString()!.Length);
            JsonElement[] draws = ticks.EnumerateArray()
                .SelectMany(static tick => tick.GetProperty("draws").EnumerateArray()).ToArray();
            bool released = ticks.EnumerateArray().Any(static tick =>
                tick.GetProperty("events").EnumerateArray().Any(static evt => evt.GetProperty("kind").GetString() == "PassReleased"));
            JsonElement[] releases = ticks.EnumerateArray()
                .Where(static tick => tick.GetProperty("releaseMath").ValueKind != JsonValueKind.Null).ToArray();
            Assert.Equal(released ? 1 : 0, releases.Length);
            foreach (JsonElement tick in releases)
            {
                Assert.Contains(tick.GetProperty("events").EnumerateArray(),
                    static evt => evt.GetProperty("kind").GetString() == "PassReleased");
                int start = tick.GetProperty("releaseMath").GetProperty("start").GetInt32();
                int end = tick.GetProperty("releaseMath").GetProperty("end").GetInt32();
                Assert.InRange(start, 0, end - 1);
                Assert.InRange(end, start + 1, tick.GetProperty("math").GetArrayLength());
                Assert.All(tick.GetProperty("math").EnumerateArray().Skip(start).Take(end - start),
                    static entry => Assert.Equal(2, entry[0].GetInt32()));
            }

            if (released)
            {
                Assert.Contains(ticks.EnumerateArray().SelectMany(static tick => tick.GetProperty("math").EnumerateArray()),
                    static entry => entry[0].GetInt32() == 3 && entry[1].GetInt32() == 0 && entry[2].GetInt32() == 0 &&
                        entry[3].GetString()!.Length == 8 && entry[4].ValueKind == JsonValueKind.Null &&
                        entry[5].GetString()!.Length == 8);
            }
            foreach (DrawSite site in new[] { DrawSite.QbDispersionYaw, DrawSite.QbDispersionPitch, DrawSite.QbDispersionSpeed })
            {
                JsonElement[] group = draws.Where(draw => draw.GetProperty("site").GetString() == site.ToString()).ToArray();
                Assert.Equal(released ? 3 : 0, group.Length);
                Assert.All(group, static draw => Assert.Equal(1, draw.GetProperty("actor").GetInt32()));
            }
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
        Assert.Null(SimMath.Recorder);
        Assert.Null(SimMath.CurrentStage);
        Assert.Equal(baseline.ComputeStateHash(), captured.ComputeStateHash());
        ulong lastOutcomesState = captured.CaptureDiagnosticState().Random.Outcomes;
        DiagnosticTick first = captured.AdvanceDiagnosticTick();
        DiagnosticIntent[] firstIntents = first.Intents.ToArray();
        PlayerSnapshot[] firstProposed = first.ProposedPlayers.ToArray();
        MathCall[] firstMath = first.Math.ToArray();
        DiagnosticTick latest = first;
        int draws = 0;
        bool contactMovedPlayer = false;
        do
        {
            StepResult expected = baseline.AdvanceOneTick();
            Assert.Equal(expected.Events, latest.Events);
            Assert.Equal(baseline.ComputeStateHash(), captured.ComputeStateHash());
            Assert.Null(SplitMix64.Recorder);
            Assert.Null(SimMath.Recorder);
            Assert.Null(SimMath.CurrentStage);
            Assert.Null(DiagnosticBall.Current);
            contactMovedPlayer |= latest.ProposedPlayers.Where((pose, i) =>
                pose.PositionMeters != latest.State.Snapshot.Players[i].PositionMeters).Any();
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
        Assert.True(contactMovedPlayer);
        Assert.Equal(firstIntents, first.Intents.ToArray());
        Assert.Equal(firstProposed, first.ProposedPlayers.ToArray());
        Assert.NotEmpty(firstMath);
        Assert.Equal(firstMath, first.Math.ToArray());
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
            double interval = rng.NextUnitInterval(DrawSite.QbDispersionYaw, 17);
            RandomDraw draw = Assert.Single(recorder);
            Assert.Equal(DrawSite.QbDispersionYaw, draw.Site);
            Assert.Equal(17, draw.Actor);
            Assert.Equal("tests/OpenGridiron.Tests/Golden/GoldenTraceTests.cs", draw.File);
            Assert.Equal(callerLine, draw.Line);
            Assert.Equal(expected, draw.Value);
            Assert.Equal((expected >> 11) * (1.0 / (1UL << 53)), interval);
            Assert.Equal(reference.State, rng.State);
        }
        finally
        {
            SplitMix64.Recorder = previous;
        }
    }

    [Fact]
    public void NonPlayCaptureDefaultsCatchFlagsToFalse()
    {
        using MatchRunner runner = PassingDrill.Create();
        DiagnosticTick tick = runner.AdvanceDiagnosticTick();
        Assert.NotEmpty(tick.Intents);
        Assert.All(tick.Intents, static intent => Assert.False(intent.Catch));
    }

    [Fact]
    public void HistoricalExemptMarginsStayVisibleAndSweptTiesRemainDiagnostic()
    {
        var margins = new GoldenMargins();
        margins.Observe(new PredicateMargin(1, MarginSite.ContactFractionTieOverlap, -1, 0, 0, Scale: 1));
        margins.Observe(new PredicateMargin(1, MarginSite.PlantStartCosine, 1, 0.995, 0.995));
        Assert.Null(margins.Minimum);
        Assert.Equal(2, margins.BySite().Length);
        margins.Observe(new PredicateMargin(2, MarginSite.ContactManifoldFraction, -1, 0.5, 0.5));
        Assert.Equal(MarginSite.ContactManifoldFraction, margins.Minimum!.Site);
        Assert.Equal(0, margins.Minimum.Relative);
    }

    [Fact]
    public void ExportRequiresCallerCleanlinessBeforeOpeningOutput()
    {
        Assert.Throws<CliUsageException>(() => GoldenCli.Run(
            ["--corpus", "unused.json", "--out", "unused", "--source-commit", new string('0', 40)],
            TextWriter.Null, TextWriter.Null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void ExportRequiresV6Corpus(int schemaVersion)
    {
        CliUsageException error = Assert.Throws<CliUsageException>(() => GoldenCli.Run(
            ["--corpus", Path.Combine(GoldensDirectory, $"corpus.v{schemaVersion}.json"), "--out", "unused",
                "--source-commit", new string('0', 40), "--tree-clean"], TextWriter.Null, TextWriter.Null));
        Assert.Contains("requires a v6 corpus", error.Message, StringComparison.Ordinal);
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

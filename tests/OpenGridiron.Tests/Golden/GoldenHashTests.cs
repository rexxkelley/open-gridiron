// SPDX-License-Identifier: Apache-2.0

using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;
using OpenGridiron.Cli;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Tests.Cli;
using Xunit;

namespace OpenGridiron.Tests.Golden;

public sealed class GoldenHashTests
{
    [Fact]
    public void FiveCasesPreserveEveryPinnedStateHash()
    {
        string directory = GoldenTraceTests.GoldensDirectory;
        GoldenPlay[] plays = GoldenCorpus.Read(File.ReadAllBytes(Path.Combine(directory, "corpus.v1.json")))
            .Resolve(Path.Combine(CliTestSupport.RepoRoot(), "content", "base", "plays"));
        var baseline = new List<string>();
        var margins = new GoldenMargins();
        foreach (GoldenPlay play in plays.Take(5))
        {
            using MatchRunner reference = PlayDrill.Create(play.Options);
            using MatchRunner runner = PlayDrill.Create(play.Options with { IncludeDecisionDiagnostics = true });
            Action<PredicateMargin> observe = margins.Observe;
            using var hashes = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            Append();
            DiagnosticTick step;
            do
            {
                step = runner.AdvanceDiagnosticTick(observe, static _ => { });
                Assert.Equal(reference.AdvanceOneTick().Events, step.Events);
                Append();
            }
            while (!step.Events.Any(static evt => evt.Kind == SimulationEventKind.PracticeRepEnded) &&
                step.State.Snapshot.Tick.Value < GoldenTrace.MaximumTicks);
            Assert.Contains(step.Events, static evt => evt.Kind == SimulationEventKind.PracticeRepEnded);
            baseline.Add($"{play.Case.Id} {step.State.Snapshot.Tick.Value} {Convert.ToHexStringLower(hashes.GetHashAndReset())}");

            void Append()
            {
                string hash = runner.ComputeStateHash();
                Assert.Equal(reference.ComputeStateHash(), hash);
                hashes.AppendData(Convert.FromHexString(hash));
            }
        }

        if (Fma.IsSupported && CliIdentity.DefaultEnvironmentId == "dotnet-10.0.3-win-x64")
        {
            string fixture = Path.Combine(directory, "p1-c-state-hashes.txt");
            if (Environment.GetEnvironmentVariable("OPENGRIDIRON_EXPORT_STATE_HASHES") == "1")
            {
                // Only for a reference-fixed behavior change; instrumentation must never need this.
                File.WriteAllText(fixture, string.Join('\n', baseline) + "\n");
            }

            Assert.Equal(File.ReadAllLines(fixture), baseline);
        }
    }
}

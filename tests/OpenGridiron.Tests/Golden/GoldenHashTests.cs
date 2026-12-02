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
    public void FiveCasesPreserveEveryPreInstrumentationStateHash()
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
            string[] expected = File.ReadAllLines(Path.Combine(directory, "p1-c-state-hashes.txt"));
            // D-058(d) evaluates ContactStrip on open-field reach-only downs, changing the terminal RNG state of
            // shotgun-slants-cover2-42 (tick 278) and shotgun-rb-screen-cover1-blitz-42 (tick 309) without changing
            // their tick counts. Pin the updated hashes here until P1-G refreshes playlab/goldens/p1-c-state-hashes.txt.
            expected[1] = "shotgun-slants-cover2-42 278 4f770e119c0ca6eb57d6c5b80c1182e81dff61380726a954ee7759259586eb0a";
            expected[2] = "shotgun-rb-screen-cover1-blitz-42 309 a0ef7a9563cb8be296dca91173a25ea90bbdb091c92f003c99725b6480aa4ff4";
            Assert.Equal(expected, baseline);
        }
    }
}

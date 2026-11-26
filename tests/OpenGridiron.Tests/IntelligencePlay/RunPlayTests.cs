// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlay;

/// <summary>M5 run-concept integration: designed quarterback runs carry, engage blockers and terminate on contact.</summary>
public sealed class RunPlayTests
{
    private static readonly string PlaysRoot = FindPlaysRoot();

    [Fact]
    public void QuarterbackDrawCarriesAndEndsOnContact()
    {
        using MatchRunner runner = PlayDrill.Create(Options("shotgun-qb-draw"));
        bool carried = false;
        int downs = 0;
        int repEnds = 0;
        for (int tick = 0; tick < 500; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            carried |= step.Snapshot.Intelligence!.BallDecision == DecisionTrace.Carry;
            downs += step.Events.Count(static fact => fact.Kind == SimulationEventKind.CarrierDowned);
            repEnds += step.Events.Count(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded);
            if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        Assert.True(carried, "The designed run never committed the Carry decision.");
        Assert.True(downs > 0, "The carry was never brought down by contact.");
        Assert.Equal(1, repEnds);
    }

    [Fact]
    public void RunPlayProducesNoPassAttempts()
    {
        using MatchRunner runner = PlayDrill.Create(Options("shotgun-qb-sweep"));
        for (int tick = 0; tick < 500; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            Assert.DoesNotContain(step.Events, static fact => fact.Kind == SimulationEventKind.PassReleased);
            if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
            {
                break;
            }
        }
    }

    private static PlayOptions Options(string offenseId) => new(
        PlaybookLoader.LoadFile(Path.Combine(PlaysRoot, offenseId + ".offense.json")),
        PlaybookLoader.LoadFile(Path.Combine(PlaysRoot, "cover2.defense.json")),
        CoverageShell.Cover2, Seed: 11);

    private static string FindPlaysRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "OpenGridiron.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "content", "base", "plays");
    }
}

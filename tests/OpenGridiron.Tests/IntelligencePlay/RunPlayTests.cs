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

    [Fact]
    public void SweepMovesOutsideTheDrawLaneAndBothFinishOnContact()
    {
        (float drawLateralTravel, bool drawDown) = ObserveCarry("shotgun-qb-draw");
        (float sweepLateralTravel, bool sweepDown) = ObserveCarry("shotgun-qb-sweep");

        Assert.InRange(drawLateralTravel, -0.2f, 1.25f);
        Assert.True(sweepLateralTravel > drawLateralTravel + 1f,
            $"Sweep lateral travel was {sweepLateralTravel:F2} m versus {drawLateralTravel:F2} m on draw.");
        Assert.True(drawDown);
        Assert.True(sweepDown);
    }

    private static (float LateralTravel, bool Down) ObserveCarry(string offenseId)
    {
        PlayOptions options = Options(offenseId) with { Seed = 14 };
        using MatchRunner runner = PlayDrill.Create(options);
        float startY = options.Offense.Slots.Single(static slot => slot.Slot == 0).AlignmentMeters.Y;
        float lateralTravel = 0f;
        bool down = false;
        for (int tick = 1; tick <= 500; tick++)
        {
            StepResult result = runner.AdvanceOneTick();
            if (tick <= 75)
            {
                lateralTravel = result.Snapshot.Players[0].PositionMeters.Y - startY;
            }

            down |= result.Events.Any(static fact => fact.Kind == SimulationEventKind.CarrierDowned);
            if (result.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        return (lateralTravel, down);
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

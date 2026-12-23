// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlay;

/// <summary>What <see cref="PlayOptions.SkilledMovement"/> adds, and that a play without it is the play it always was.</summary>
public sealed class SkilledMovementTests
{
    [Fact]
    public void OffByDefaultAndAbsentFromTheSerializedOptions()
    {
        PlayOptions options = Options("shotgun-slants", "cover2", 7, skilled: false);

        Assert.False(options.SkilledMovement);
        Assert.DoesNotContain("skilledMovement", JsonSerializer.Serialize(options), StringComparison.Ordinal);
        Assert.Contains("\"skilledMovement\":true", JsonSerializer.Serialize(options with { SkilledMovement = true }), StringComparison.Ordinal);
    }

    [Fact]
    public void CoverageGivesGroundFacingThePlayThenTurnsAndRuns()
    {
        (int facing, int turned, float depth) = Drop(skilled: true);
        (int plainFacing, _, float plainDepth) = Drop(skilled: false);

        Assert.True(facing >= 20, $"Only {facing} ticks of backpedal.");
        Assert.True(facing > 2 * plainFacing, $"{facing} against {plainFacing} without the option.");
        Assert.True(turned > 0, "Nobody opened up and ran.");
        Assert.InRange(depth, plainDepth - 0.6f, plainDepth + 0.6f);
    }

    [Fact]
    public void ComputerCarriersUseTheirMovesOnlyWithTheOptionAndTheSamePlayRepeats()
    {
        int started = 0;
        for (ulong seed = 500; seed < 540; seed++)
        {
            (List<SimulationEvent> events, string hash) = Play(Options("shotgun-inside-zone", "nickel-robber-bracket", seed, skilled: true));
            started += events.Count(static e => e.Kind == SimulationEventKind.CarrierMoveStarted);
            if (seed < 503)
            {
                Assert.Equal(hash, Play(Options("shotgun-inside-zone", "nickel-robber-bracket", seed, skilled: true)).Hash);
            }

            if (seed < 510)
            {
                Assert.DoesNotContain(Play(Options("shotgun-inside-zone", "nickel-robber-bracket", seed, skilled: false)).Events,
                    static e => e.Kind == SimulationEventKind.CarrierMoveStarted);
            }
        }

        Assert.InRange(started, 3, 40);
    }

    private static (int Facing, int Turned, float Depth) Drop(bool skilled)
    {
        using MatchRunner runner = PlayDrill.Create(Options("singleback-pa-sail", "cover3", 539, skilled) with { Press = new PressLook { Off = true } });
        int facing = 0, turned = 0;
        var pedalled = new HashSet<int>();
        float depth = 0;
        for (int tick = 0; tick < 75; tick++)
        {
            MatchSnapshot now = runner.AdvanceOneTick().Snapshot;
            depth = 0;
            for (int slot = 11; slot < 22; slot++)
            {
                PlayerSnapshot man = now.Players[slot];
                depth += man.PositionMeters.X / 11f;
                float speed = man.VelocityMetersPerSecond.Length();
                if (now.Intelligence!.Players[slot].Kind != AssignmentKind.ZoneCover || speed < 0.8f)
                {
                    continue;
                }

                double along = (man.VelocityMetersPerSecond.X * Math.Cos(man.HeadingRadians) +
                    man.VelocityMetersPerSecond.Y * Math.Sin(man.HeadingRadians)) / speed;
                if (along < -0.6)
                {
                    facing++;
                    pedalled.Add(slot);
                }
                else if (along > 0.8 && pedalled.Remove(slot))
                {
                    turned++;
                }
            }
        }

        return (facing, turned, depth);
    }

    private static (List<SimulationEvent> Events, string Hash) Play(PlayOptions options)
    {
        using MatchRunner runner = PlayDrill.Create(options);
        var events = new List<SimulationEvent>();
        for (int tick = 0; tick < 900; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            events.AddRange(step.Events);
            if (step.Snapshot.Contact!.Diagnostics?.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        return (events, runner.ComputeStateHash());
    }

    private static PlayOptions Options(string offense, string defense, ulong seed, bool skilled) => new(
        Load(offense + ".offense.json"), Load(defense + ".defense.json"), CoverageShell.Cover3, seed, true, null, false, -20f, 1, true)
    { SkilledMovement = skilled };

    private static PlayDefinition Load(string file) => PlaybookLoader.LoadFile(Path.Combine(
        ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays", file));
}

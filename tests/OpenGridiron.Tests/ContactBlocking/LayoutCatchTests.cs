// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactBlocking;

/// <summary>Leaving his feet for a ball he cannot run down: when it is on, and that it costs him the rest of the play.</summary>
public sealed class LayoutCatchTests
{
    private const float Reach = 0.95f;
    private static readonly Vector3 Running = new(6f, 0f, 0f);

    [Fact]
    public void Stretch_IsOnlyForABallAheadAndJustOutOfReach()
    {
        float full = Reach + LayoutCatch.ExtensionMeters;

        Assert.Null(LayoutCatch.Stretch(new Vector3(Reach, 0, 1), Vector3.Zero, Running, Reach));
        Assert.InRange(LayoutCatch.Stretch(new Vector3(Reach + 0.5f, 0, 1), Vector3.Zero, Running, Reach)!.Value, 0.4f, 0.6f);
        Assert.Null(LayoutCatch.Stretch(new Vector3(full + 0.05f, 0, 1), Vector3.Zero, Running, Reach));
        Assert.Null(LayoutCatch.Stretch(new Vector3(-Reach - 0.5f, 0, 1), Vector3.Zero, Running, Reach));
        Assert.Null(LayoutCatch.Stretch(new Vector3(0, Reach + 0.5f, 1), Vector3.Zero, Running, Reach));
        Assert.Null(LayoutCatch.Stretch(new Vector3(Reach + 0.5f, 0, 1), Vector3.Zero, new Vector3(2f, 0, 0), Reach));
        Assert.Null(LayoutCatch.Stretch(new Vector3(float.NaN, 0, 1), Vector3.Zero, Running, Reach));
    }

    [Theory]
    [InlineData("singleback-y-cross", "nickel-double-mug-cover0", 747)]
    [InlineData("shotgun-levels", "nickel-double-mug-sim-two", 2834)]
    public void InPlay_ALayoutCatchPutsHimDownWhereItEnds(string play, string call, int seed)
    {
        using MatchRunner runner = PlayDrill.Create(new PlayOptions(
            Load(play + ".offense.json"), Load(call + ".defense.json"), CoverageShell.Man, (ulong)seed, true, null,
            false, -20f, 1, true));
        PlayerId? catcher = null;
        long caught = 0;
        Vector3 spot = default;
        for (int tick = 0; tick < 900; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            MatchSnapshot now = step.Snapshot;
            if (catcher is null && step.Events.Any(static e => e.Kind == SimulationEventKind.CatchCompleted))
            {
                PassingSnapshot passing = now.Passing!;
                Assert.Equal(CatchKind.Diving, passing.Diagnostics.CatchKind);
                catcher = passing.Ball.Owner;
                caught = now.Tick.Value;
                spot = now.Players.First(p => p.PlayerId == catcher).PositionMeters;
            }

            if (now.Contact!.Diagnostics?.RepState == ContactRepState.Ended)
            {
                Assert.NotNull(catcher);
                Assert.InRange(now.Tick.Value - caught, 1, 45);
                Assert.Equal(ContactStatus.Downed, now.Contact.Players.First(p => p.Player == catcher).Status);
                Assert.InRange(Vector3.Distance(spot, now.Players.First(p => p.PlayerId == catcher).PositionMeters), 0f, 3.5f);
                return;
            }
        }

        Assert.Fail("The play never ended.");
    }

    private static PlayDefinition Load(string file) => PlaybookLoader.LoadFile(Path.Combine(
        ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays", file));
}

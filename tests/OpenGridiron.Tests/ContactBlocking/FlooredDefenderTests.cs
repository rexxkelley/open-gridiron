// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Exhibition;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.ContactBlocking;

/// <summary>The knockdown rule and what a defender on his back can still do.</summary>
public sealed class FlooredDefenderTests
{
    private static ContactBody Lineman(Vector2 velocity) => BlockingTestHarness.Body(
        0, 1, Vector2.Zero, velocity, 0, BlockingTestHarness.Attributes(strength: 0.9f), massKilograms: 140);

    private static ContactBody Linebacker(double heading) => BlockingTestHarness.Body(
        1, 2, new Vector2(0.9f, 0), Vector2.Zero, heading,
        BlockingTestHarness.Attributes(contactStability: 0.75f), massKilograms: 108);

    [Fact]
    public void Floors_NeedsAFastBlockerAndADefenderWhoIsNotSquaredUp()
    {
        ContactBody blocker = Lineman(new Vector2(4.5f, 0));

        Assert.True(Blocking.Floors(blocker, Linebacker(Math.PI / 2), 4.5f, 1, EngagementLeverage.Neutral));
        Assert.False(Blocking.Floors(blocker, Linebacker(Math.PI), 4.5f, 1, EngagementLeverage.Neutral));
        Assert.False(Blocking.Floors(blocker, Linebacker(Math.PI / 2), 2.5f, 1, EngagementLeverage.BlockerAdvantage));
        Assert.False(Blocking.Floors(blocker, Linebacker(0), 4.5f, 1, EngagementLeverage.Neutral), "Never from behind.");
    }

    [Fact]
    public void Floors_ADrivenManWithNoBalanceGoesDownOnlyToTwoBlockers()
    {
        ContactBody blocker = Lineman(new Vector2(0.5f, 0));
        ContactBody defender = Linebacker(Math.PI);

        Assert.True(Blocking.Floors(blocker, defender, 0.5f, 0.1f, EngagementLeverage.BlockerAdvantage, doubleTeamed: true));
        Assert.False(Blocking.Floors(blocker, defender, 0.5f, 0.1f, EngagementLeverage.BlockerAdvantage));
        Assert.False(Blocking.Floors(blocker, defender, 0.5f, 0.1f, EngagementLeverage.DefenderAdvantage, doubleTeamed: true));
        Assert.False(Blocking.Floors(blocker, defender, 0.5f, 0.6f, EngagementLeverage.BlockerAdvantage, doubleTeamed: true));
    }

    [Theory]
    [InlineData("pistol-rpo-glance", "dime-two-man", 533)]
    [InlineData("shotgun-inside-zone", "nickel-robber-bracket", 587)]
    [InlineData("weak-i-counter", "dime-cross-pressure", 655)]
    [InlineData("strong-i-power", "dime-palms-look", 696)]
    public void InPlay_AFlooredDefenderSlidesToAStopStaysDownThenReturns(string play, string call, int seed)
    {
        using MatchRunner runner = PlayDrill.Create(new PlayOptions(
            Load(play + ".offense.json"), Load(call + ".defense.json"), CoverageShell.Man, (ulong)seed, true, null,
            false, -20f, 1, true));
        MatchSnapshot before = runner.Snapshot;
        var downSince = new Dictionary<int, long>();
        int knockdowns = 0;
        for (int tick = 0; tick < 600; tick++)
        {
            MatchSnapshot now = runner.AdvanceOneTick().Snapshot;
            ContactSnapshot contact = now.Contact!;
            for (int slot = 0; slot < contact.Players.Count; slot++)
            {
                bool floored = contact.Players[slot].Status == ContactStatus.Floored;
                if (floored && !downSince.ContainsKey(slot))
                {
                    downSince[slot] = now.Tick.Value;
                    knockdowns++;
                    Assert.True(slot >= 11, "Only a defender can be floored by a block.");
                }
                else if (floored)
                {
                    PlayerId id = contact.Players[slot].Player;
                    Assert.DoesNotContain(contact.Engagements, pair => pair.Defender == id || pair.Blocker == id);
                    Assert.NotEqual(id, now.Passing!.Ball.Owner);
                    Assert.True(now.Players[slot].VelocityMetersPerSecond.Length() <=
                        before.Players[slot].VelocityMetersPerSecond.Length() + 1e-4f, "He slides to a stop.");
                }
                else if (downSince.Remove(slot, out long since))
                {
                    Assert.InRange(now.Tick.Value - since, 110, 118);
                    Assert.NotEqual(ContactStatus.Downed, contact.Players[slot].Status);
                }
            }

            before = now;
            if (contact.Diagnostics?.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        Assert.InRange(knockdowns, 1, 2);
    }

    private static PlayDefinition Load(string file) => PlaybookLoader.LoadFile(Path.Combine(
        ExhibitionFactory.FindDefaultContentBaseDirectory(), "plays", file));
}

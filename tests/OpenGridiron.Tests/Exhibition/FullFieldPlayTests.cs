// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.Rules;
using Xunit;

namespace OpenGridiron.Tests.Exhibition;

public sealed class FullFieldPlayTests
{
    [Fact]
    public void PracticeJsonOmitsNewOptionsAndReverseFieldRoundTrips()
    {
        var options = new JsonSerializerOptions
        {
            IncludeFields = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectRequiredConstructorParameters = true
        };
        var practice = new PlayOptions(RulesFixture.Offense, RulesFixture.Defense);
        string legacyJson = JsonSerializer.Serialize(practice, options);
        Assert.DoesNotContain("attackSign", legacyJson, StringComparison.Ordinal);
        Assert.DoesNotContain("lineOfScrimmageXMeters", legacyJson, StringComparison.Ordinal);
        Assert.DoesNotContain("fullField", legacyJson, StringComparison.Ordinal);
        PlayOptions imported = Assert.IsType<PlayOptions>(JsonSerializer.Deserialize<PlayOptions>(legacyJson, options));
        Assert.Equal(1, imported.AttackSign);
        Assert.False(imported.UsesFullField);

        PlayOptions reverse = practice with { LineOfScrimmageXMeters = 18, AttackSign = -1 };
        string json = JsonSerializer.Serialize(reverse, options);
        PlayOptions restored = Assert.IsType<PlayOptions>(JsonSerializer.Deserialize<PlayOptions>(json, options));
        Assert.Equal(-1, restored.AttackSign);
        Assert.Equal(18, restored.LineOfScrimmageXMeters);
        Assert.Equal(PlayDrill.ContentDigest(reverse), PlayDrill.ContentDigest(restored));
    }

    [Theory]
    [InlineData(5, 1)]
    [InlineData(5, -1)]
    [InlineData(50, 1)]
    [InlineData(50, -1)]
    [InlineData(95, 1)]
    [InlineData(95, -1)]
    public void PlaysFromEitherWorldDirectionAndReplaysExactly(int yards, int direction)
    {
        float los = ScrimmageSpots.WorldX(yards, direction);
        var options = new PlayOptions(RulesFixture.Offense, RulesFixture.Defense, IncludeDecisionDiagnostics: true,
            LineOfScrimmageXMeters: los, AttackSign: direction, FullField: true);
        using MatchRunner first = PlayDrill.Create(options);
        using MatchRunner second = PlayDrill.Create(options);
        Assert.Equal(los - direction * 5.5f, first.Snapshot.Players[0].PositionMeters.X, 4);
        Assert.Equal(direction > 0 ? 0 : -Math.PI, first.Snapshot.Players[0].HeadingRadians);
        Assert.Equal(direction * -18, first.Snapshot.Players[2].PositionMeters.Y, 4);
        Assert.Equal(22, first.Snapshot.Players.Count);
        StepResult result;
        do
        {
            result = first.AdvanceOneTick();
            StepResult copy = second.AdvanceOneTick();
            Assert.Equal(result.Events, copy.Events);
            if (result.Snapshot.Tick.Value % 30 == 0)
            {
                Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
            }
        }
        while (result.Snapshot.Tick.Value < 1500 && result.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Live);

        Assert.Equal(ContactRepState.Ended, result.Snapshot.Contact?.Diagnostics?.RepState);
        Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
        Assert.DoesNotContain(result.Snapshot.Players, player => !float.IsFinite(player.PositionMeters.X) ||
            MathF.Abs(player.PositionMeters.X) > FieldDimensions.Reference.EndLineXMeters + 10);
    }

    [Theory]
    [InlineData(1, 95, 1, 0, SimulationEventKind.Touchdown)]
    [InlineData(-1, 95, 1, 0, SimulationEventKind.Touchdown)]
    [InlineData(1, 5, -1, 0, SimulationEventKind.Safety)]
    [InlineData(-1, 5, -1, 0, SimulationEventKind.Safety)]
    [InlineData(1, 50, 0, 1, SimulationEventKind.BallOut)]
    [InlineData(-1, 50, 0, 1, SimulationEventKind.BallOut)]
    public void FullFieldWhistlesAtTheCorrectBoundary(int direction, int yardLine, int x, int y,
        SimulationEventKind terminalFact)
    {
        PlayDefinition defense = RulesFixture.Defense with
        {
            Slots = [.. RulesFixture.Defense.Slots.Select(slot => slot with { AlignmentMeters = new Vector2(18, -18 + slot.Slot) })]
        };
        PlayDefinition offense = terminalFact == SimulationEventKind.Touchdown
            ? RulesFixture.Offense with
            {
                Slots = [.. RulesFixture.Offense.Slots.Select(slot => slot.Slot == 0
                    ? slot with { AlignmentMeters = new Vector2(-1, 14) } : slot)]
            }
            : RulesFixture.Offense;
        float los = ScrimmageSpots.WorldX(yardLine, direction);
        using MatchRunner runner = PlayDrill.Create(new PlayOptions(offense, defense,
            ScriptedQuarterback: false, LineOfScrimmageXMeters: los, AttackSign: direction, FullField: true));
        for (int t = 1; t <= 1000; t++)
        {
            var command = new CommandEnvelope(ContractVersion.Current, runner.Snapshot.MatchId, PlayDrill.Controller,
                t, new SimulationTick(t), PlayDrill.QuarterbackId, new MoveIntent(x * direction, y * direction, true));
            Assert.True(runner.Submit(PlayDrill.Controller, command).IsScheduled);
            StepResult result = runner.AdvanceOneTick();
            if (result.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
            {
                Assert.Contains(result.Events, fact => fact.Kind == terminalFact);
                return;
            }
        }

        Assert.Fail("The controlled carrier did not reach the expected field boundary.");
    }

    [Theory]
    [InlineData(1, 25, 42UL)]
    [InlineData(-1, 25, 42UL)]
    [InlineData(1, 50, 99UL)]
    [InlineData(-1, 50, 99UL)]
    public void HeadlessPassingOutcomesReplayIdenticallyWithoutCameraPresentation(int direction, int yardLine, ulong seed)
    {
        float los = ScrimmageSpots.WorldX(yardLine, direction);
        var options = new PlayOptions(
            RulesFixture.Offense,
            RulesFixture.Defense,
            CoverageShell.Man,
            Seed: seed,
            ScriptedQuarterback: true,
            LineOfScrimmageXMeters: los,
            AttackSign: direction,
            FullField: true);

        using MatchRunner first = PlayDrill.Create(options);
        using MatchRunner second = PlayDrill.Create(options);

        bool sawInFlight = false;
        PassOutcome firstOutcome = PassOutcome.None;
        PassOutcome secondOutcome = PassOutcome.None;

        for (int tick = 0; tick < 900; tick++)
        {
            StepResult a = first.AdvanceOneTick();
            StepResult b = second.AdvanceOneTick();
            Assert.Equal(a.Snapshot.Tick, b.Snapshot.Tick);
            Assert.Equal(a.Events, b.Events);
            Assert.Equal(a.Snapshot.Passing?.Ball.Phase, b.Snapshot.Passing?.Ball.Phase);
            Assert.Equal(a.Snapshot.Passing?.Diagnostics.Outcome, b.Snapshot.Passing?.Diagnostics.Outcome);

            if (a.Snapshot.Passing?.Ball.Phase == BallPhase.InFlight)
            {
                sawInFlight = true;
            }

            if (a.Snapshot.Passing is { Diagnostics.Outcome: not PassOutcome.None } pA)
            {
                firstOutcome = pA.Diagnostics.Outcome;
            }

            if (b.Snapshot.Passing is { Diagnostics.Outcome: not PassOutcome.None } pB)
            {
                secondOutcome = pB.Diagnostics.Outcome;
            }

            if (a.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        Assert.True(sawInFlight, "Expected deterministic passing play to enter BallPhase.InFlight.");
        Assert.Equal(firstOutcome, secondOutcome);
        Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
    }
}

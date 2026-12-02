// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Tests.IntelligenceScenarios;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.Rules;

public sealed class PassDefenseScenarios(ITestOutputHelper output)
{
    [Fact]
    public void SeededFullFieldPassDefenseCohort()
    {
        var elapsed = Stopwatch.StartNew();
        int steps = 0;
        int releases = 0;
        int tips = 0;
        int dpi = 0;
        int tipsWithDpi = 0;
        int breakups = 0;
        foreach (ScenarioMatchup matchup in PlayScenario.Matrix)
        {
            // Verticals against Cover 3, seed 36, includes restriction followed by a tip.
            IEnumerable<ulong> seeds = matchup.OffenseId == PlayScenario.Verticals && matchup.Shell == CoverageShell.Cover3
                ? PlayScenario.ReadBatchSeeds.Append(36UL)
                : PlayScenario.ReadBatchSeeds;
            foreach (ulong seed in seeds)
            {
                PlayOptions options = PlayScenario.Options(matchup.OffenseId, matchup.Shell, seed) with { FullField = true };
                using MatchRunner runner = PlayDrill.Create(options);
                List<MatchSnapshot> history = [runner.Snapshot];
                var events = new List<SimulationEvent>();
                for (int tick = 0; tick < 1500; tick++)
                {
                    StepResult step = runner.AdvanceOneTick();
                    steps++;
                    history.Add(step.Snapshot);
                    events.AddRange(step.Events);
                    if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
                    {
                        break;
                    }
                }

                if (!events.Any(fact => fact.Kind == SimulationEventKind.PassReleased))
                {
                    continue;
                }

                releases++;
                SimulationEvent? tip = events.FirstOrDefault(fact => fact.Kind == SimulationEventKind.PassDefended);
                PenaltyFlag[] flags = PenaltyDetector.InspectLivePlay(history, events, options.Offense,
                    RulesFixture.Down(), TeamSide.Home).Where(flag => flag.Kind == PenaltyKind.DefensivePassInterference)
                    .ToArray();
                dpi += flags.Length > 0 ? 1 : 0;
                if (tip is not null)
                {
                    tips++;
                    tipsWithDpi += flags.Length > 0 ? 1 : 0;
                    SimulationEvent? catchFact = events.FirstOrDefault(fact => fact.Kind is
                        SimulationEventKind.CatchCompleted or SimulationEventKind.Interception);
                    PassingSnapshot flight = history[(int)tip.Tick.Value].Passing!;
                    Assert.Equal(BallPhase.InFlight, flight.Ball.Phase);
                    Assert.Equal(PassOutcome.None, flight.Diagnostics.Outcome);
                    Assert.Null(flight.Ball.Owner);
                    breakups += catchFact is null ? 1 : 0;
                    Assert.All(flags, flag => Assert.True(flag.Tick.Value < tip.Tick.Value));
                    output.WriteLine($"{matchup.OffenseId}/{matchup.Shell} seed {seed}: tip {tip.PlayerId.Value} at {tip.Tick.Value}, " +
                        $"{catchFact?.Kind.ToString() ?? "breakup"} {catchFact?.PlayerId.Value}, DPI {string.Join(',', flags.Select(f => f.Tick.Value))}");
                }
            }
        }

        output.WriteLine($"Released {releases}, tips {tips}, breakups {breakups}, DPI {dpi}, tips with DPI {tipsWithDpi}.");
        output.WriteLine($"{steps:N0} committed ticks and officiating in {elapsed.Elapsed.TotalSeconds:F2} seconds.");
        Assert.True(releases > 0);
        Assert.True(breakups > 0);
        // Clear restriction remains a foul when it precedes a later tip.
        // The per-rep assertion prohibits a flag at or after the tip.
        // D-058(e) simultaneous-catch partition produces 2 pre-tip DPI reps in this cohort (Man/20, Cover3/4).
        Assert.Equal(2, tipsWithDpi);
    }

    [Theory]
    [InlineData("early restriction", true)]
    [InlineData("incidental brush", false)]
    [InlineData("receiver initiates", false)]
    [InlineData("already off balance", false)]
    [InlineData("neutral engagement", false)]
    [InlineData("same tick swat", false)]
    [InlineData("post tip", false)]
    [InlineData("ball arrival", false)]
    [InlineData("unreachable aim", false)]
    [InlineData("actual ball too wide", false)]
    [InlineData("actual ball too high", false)]
    public void SeededRestrictionCohort(string scenario, bool shouldFlag)
    {
        const int trials = 16;
        const long exhibitionOffset = 900;
        int flagged = 0;
        for (ulong seed = 1; seed <= trials; seed++)
        {
            var random = new SplitMix64(seed);
            float variation = (float)random.NextUnitInterval() * 0.2f;
            int sign = seed % 2 == 0 ? -1 : 1;
            float approach = scenario == "receiver initiates" ? 3f : -4.6f - variation;
            PlayerSnapshot receiver = At(3, 1, 6.8f, 4f + variation);
            PlayerSnapshot defender = At(12, 2, 7.56f, approach);
            bool incidental = scenario is "incidental brush" or "already off balance" or "neutral engagement";
            PlayerSnapshot checkedReceiver = At(3, 1, 6.85f, incidental ? 3.85f + variation : 0.7f);
            PlayerSnapshot checkingDefender = At(12, 2, 7.52f, incidental ? approach + 0.1f : -1.2f);
            float ballX = scenario == "ball arrival" ? 6.7f : 0;
            float verticalSpeed = scenario == "actual ball too high" ? 11f : 3f;
            float lateralSpeed = scenario == "actual ball too wide" ? 9f : 0f;
            PassDiagnostics pass = RulesFixture.Pass(receiver.PlayerId, sign, reachable: scenario != "unreachable aim") with
            {
                AimMeters = new Vector3(sign * 9, 0, 1.5f),
                ReleaseVelocityMetersPerSecond = new Vector3(sign * 15, lateralSpeed, verticalSpeed)
            };
            Vector3 priorBall = new(sign * ballX, 0, 1.5f);
            var engagements = scenario == "neutral engagement"
                ? new[] { new EngagementSnapshot(defender.PlayerId, receiver.PlayerId, EngagementLeverage.Neutral, new(101)) }
                : Array.Empty<EngagementSnapshot>();
            MatchSnapshot prior = Frame(100, receiver, defender, priorBall, scenario == "already off balance" ? 0.85f : 1f, []);
            MatchSnapshot collision = Frame(101, checkedReceiver, checkingDefender, priorBall + pass.ReleaseVelocityMetersPerSecond / 60f,
                scenario == "incidental brush" ? 0.99f : scenario == "neutral engagement" ? 1f : 0.85f, engagements);
            var facts = new List<SimulationEvent> { RulesFixture.Event(100, SimulationEventKind.PassReleased, 1) };
            if (scenario is "post tip" or "same tick swat")
            {
                long tipTick = scenario == "post tip" ? 100 : 101;
                facts.Add(RulesFixture.Event(tipTick, SimulationEventKind.PassDefended, 12, ordinal: 1));
            }

            if (shouldFlag)
            {
                facts.Add(RulesFixture.Event(102, SimulationEventKind.PassDefended, 12));
            }

            DownDistanceState down = RulesFixture.Down(number: 2, sign: sign);
            var flags = PenaltyDetector.InspectLivePlay([prior, collision], facts, RulesFixture.Offense, down,
                TeamSide.Home, exhibitionOffset);
            if (shouldFlag)
            {
                PenaltyFlag flag = Assert.Single(flags);
                Assert.Equal(PenaltyKind.DefensivePassInterference, flag.Kind);
                Assert.Equal(new SimulationTick(exhibitionOffset + 101), flag.Tick);
                Assert.Equal(defender.PlayerId, flag.OffendingPlayer);
                Assert.Equal(checkedReceiver.PositionMeters.X, flag.SpotXMeters);
                Assert.True(flag.AutomaticFirstDown);

                MatchSnapshot grounded = RulesFixture.Frame(140, collision.Players, null, pass.AimMeters,
                    pass: pass with { Outcome = PassOutcome.Incomplete });
                facts.Add(RulesFixture.Event(140, SimulationEventKind.BallGrounded, 1));
                PlayRuling original = PlayOfficiating.Rule([prior, collision, grounded], facts, RulesetCatalog.Pro2025,
                    down, TeamSide.Home, RulesFixture.Clock(), flags);
                PlayRuling accepted = PenaltyEnforcer.Resolve(original, PenaltyDecisionKind.Accept, down,
                    TeamSide.Home, RulesFixture.Clock(), RulesetCatalog.Pro2025);
                Assert.Equal(PlayOutcomeKind.IncompletePass, original.OutcomeKind);
                Assert.True(accepted.FirstDownEarned);
                Assert.Equal(flag.SpotXMeters, accepted.SpotMeters.X, 3);
                flagged++;
            }
            else
            {
                Assert.Empty(flags);
            }

            PlayerSnapshot At(int id, int team, float x, float velocity) => new(new EntityId(id), new PlayerId(id),
                new TeamId(team), new Vector3(sign * x, 0, 0), new Vector3(sign * velocity, 0, 0), 0);

            MatchSnapshot Frame(long tick, PlayerSnapshot target, PlayerSnapshot coverage, Vector3 ball, float balance,
                IReadOnlyList<EngagementSnapshot> pairings)
            {
                MatchSnapshot flight = RulesFixture.Frame(tick, [target, coverage], null, ball, phase: BallPhase.InFlight,
                    pass: pass);
                var contact = new ContactSnapshot([new(target.PlayerId, ContactStatus.Open, balance)], pairings);
                return new MatchSnapshot(flight.MatchId, flight.Tick, flight.Players, flight.Passing, contact);
            }
        }

        output.WriteLine($"{scenario}: {flagged}/{trials} DPI. Contact tick 101, flight from tick 100.");
    }
}

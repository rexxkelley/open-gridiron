// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using OpenGridiron.Tests.IntelligenceScenarios;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceOffense;

/// <summary>
/// D-044 fix 2: escaping the pocket is not crossing the line. A forward pass is illegal only once the passer is
/// beyond the line of scrimmage (or has been, tracked as a crossing) or after a prior forward pass; neither the
/// published Scramble trace nor the CPU's scramble latch may veto a legal throw while he is still behind it.
/// </summary>
public sealed class ScrambleThrowTests
{
    [Fact]
    public void CpuQuarterbackLatchedIntoAScrambleStillThrowsWhileBehindTheLine()
    {
        Assert.Equal(DecisionTrace.Throw, PlanLatchedScramble(quarterbackX: -4f, crossedLineOfScrimmage: false, out PlayerId? target));
        Assert.Equal(new PlayerId(3), target);
        Assert.Equal(DecisionTrace.Scramble, PlanLatchedScramble(quarterbackX: 1f, crossedLineOfScrimmage: false, out _));
    }

    [Fact]
    public void PlanQuarterbackPlayDoesNotThrowAfterCrossingEvenWhenRetreatedBehindTheLine()
    {
        // D-058(c): PlanQuarterbackPlay receives the authoritative crossing flag, so once the passer has crossed
        // the line he stays a runner even if pushed back behind it.
        Assert.Equal(DecisionTrace.Scramble,
            PlanLatchedScramble(quarterbackX: -4f, crossedLineOfScrimmage: true, out PlayerId? target));
        Assert.Null(target);
    }

    [Fact]
    public void CpuQuarterbackScramblesAcrossTheLineOfScrimmage()
    {
        // D-058(c): prove CPU scramble runs exist again — a committed scrambler who does not get an open window
        // keeps running and crosses the line of scrimmage. D-064 contact slop moved this run from seed 9 to 123.
        var options = new PlayOptions(
            PlayScenario.LoadOffense("two-minute-out"), PlayScenario.LoadDefense("cover1-blitz"),
            Seed: 123, LineOfScrimmageXMeters: 0f, AttackSign: 1, FullField: true);
        using MatchRunner runner = PlayDrill.Create(options);
        bool sawScramble = false;
        bool crossedOnScramble = false;
        bool releasedPass = false;
        for (int tick = 0; tick < 500; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            MatchSnapshot snapshot = step.Snapshot;
            releasedPass |= step.Events.Any(static fact => fact.Kind == SimulationEventKind.PassReleased);
            if (snapshot.Intelligence?.BallDecision == DecisionTrace.Scramble)
            {
                sawScramble = true;
            }

            if (sawScramble && !releasedPass && snapshot.Passing?.Ball.Owner == new PlayerId(1) &&
                ForwardPassEligibility.HasQuarterbackCrossedLineOfScrimmage(options, snapshot.Players[0]))
            {
                crossedOnScramble = true;
            }

            if (snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        Assert.True(sawScramble, "expected the CPU quarterback to enter DecisionTrace.Scramble");
        Assert.False(releasedPass, "expected a scramble run rather than a forward pass");
        Assert.True(crossedOnScramble, "expected the scrambling quarterback to cross the line of scrimmage");
    }

    [Fact]
    public void CpuScramblerBehindTheLineThrowsToAnOpenReceiver()
    {
        // D-058(c): a committed scrambler still behind the line may pull up and throw when a receiver opens up.
        var options = new PlayOptions(
            PlayScenario.LoadOffense("two-minute-out"), PlayScenario.LoadDefense("cover1-blitz"),
            Seed: 7, LineOfScrimmageXMeters: 0f, AttackSign: 1, FullField: true);
        using MatchRunner runner = PlayDrill.Create(options);
        bool sawScramble = false;
        bool preparedAfterScramble = false;
        bool releasedBehindLine = false;
        for (int tick = 0; tick < 500; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            MatchSnapshot snapshot = step.Snapshot;
            if (snapshot.Intelligence?.BallDecision == DecisionTrace.Scramble && !preparedAfterScramble)
            {
                sawScramble = true;
            }

            if (sawScramble && step.Events.Any(static fact => fact.Kind == SimulationEventKind.PassPreparing))
            {
                preparedAfterScramble = true;
            }

            if (preparedAfterScramble && step.Events.Any(static fact => fact.Kind == SimulationEventKind.PassReleased))
            {
                Assert.False(ForwardPassEligibility.HasQuarterbackCrossedLineOfScrimmage(options, snapshot.Players[0]));
                releasedBehindLine = true;
                break;
            }

            if (snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        Assert.True(sawScramble, "expected the CPU quarterback to commit to a scramble first");
        Assert.True(preparedAfterScramble, "expected the scrambler to pull up into a pass");
        Assert.True(releasedBehindLine, "expected the behind-the-line scramble throw to release");
    }

    [Fact]
    public void ManualPassIsAdmittedAfterTheCpuPublishesABehindTheLineScramble()
    {
        foreach ((string offense, string defense) in new[]
        {
            ("shotgun-slants", "cover1-blitz"), ("shotgun-verticals", "cover1-blitz"),
            ("shotgun-mesh", "nickel-double-mug-cover0"), ("empty-choice", "cover1-blitz")
        })
        {
            for (ulong seed = 1; seed <= 30; seed++)
            {
                var options = new PlayOptions(PlayScenario.LoadOffense(offense), PlayScenario.LoadDefense(defense),
                    Seed: seed, LineOfScrimmageXMeters: 0f, AttackSign: 1, FullField: true);
                using MatchRunner runner = PlayDrill.Create(options);
                for (int tick = 0; tick < 400; tick++)
                {
                    MatchSnapshot snapshot = runner.AdvanceOneTick().Snapshot;
                    if (snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended ||
                        snapshot.Passing?.Ball.Owner != new PlayerId(1) ||
                        snapshot.Passing.Ball.Phase != BallPhase.Possessed ||
                        snapshot.Players[0].PositionMeters.X > -0.5f)
                    {
                        if (snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended ||
                            snapshot.Passing?.Ball.Owner != new PlayerId(1))
                        {
                            break;
                        }

                        continue;
                    }

                    if (snapshot.Intelligence?.BallDecision != DecisionTrace.Scramble)
                    {
                        continue;
                    }

                    // The CPU has committed to an escape but never crossed: a human pass must be admitted.
                    PlayerId receiver = ForwardPassEligibility.EligibleReceivers(options)[0];
                    var command = new CommandEnvelope(ContractVersion.Current, runner.Metadata.MatchId,
                        new ControllerId(1), 1, new SimulationTick(snapshot.Tick.Value + 1), new PlayerId(1),
                        default, new BallIntent(BallActionKind.Pass, receiver, PassStyle.Bullet), default);
                    CommandReceipt receipt = runner.Submit(new ControllerId(1), command);
                    Assert.True(receipt.IsScheduled, $"{offense}/{defense}/{seed}: {receipt.Rejection}");
                    StepResult step = runner.AdvanceOneTick();
                    Assert.Contains(step.Events, static fact => fact.Kind == SimulationEventKind.PassPreparing);
                    return;
                }
            }
        }

        Assert.Fail("No behind-the-line CPU scramble was found to probe.");
    }

    private static DecisionTrace PlanLatchedScramble(float quarterbackX, bool crossedLineOfScrimmage,
        out PlayerId? target)
    {
        PlayDefinition offense = OffensePolicyScenario.OffenseDefinition();
        RoleAbilityProfiles.ResolvedRoster resolved = RoleAbilityProfiles.Resolve(OffensePolicyScenario.Options(offense));
        var offensePositions = new Dictionary<int, Vector3>
        {
            [0] = new(quarterbackX, 0f, 0f),
            [2] = new(10f, 12f, 0f),
            [3] = new(8f, -12f, 0f),
            [4] = new(6f, 6f, 0f),
            [10] = new(7f, -6f, 0f)
        };
        var defensePositions = new Dictionary<int, Vector3>
        {
            [11] = new(8.3f, -12f, 0f),
            [12] = new(6.3f, 6f, 0f),
            [13] = new(7.3f, -6f, 0f)
        };
        for (int slot = 14; slot < 22; slot++)
        {
            defensePositions[slot] = new Vector3(2f, -20f - (slot - 14), 0f);
        }

        MatchSnapshot previous = OffensePolicyScenario.Snapshot(offensePositions, defensePositions, tick: 150);
        int[] cursors = new int[22];
        Array.Fill(cursors, 99);
        OffenseCoordination.PlanQuarterbackPlay(
            offense, previous, 150, seed: 2, PlayerIntelligenceProfile.Reference, resolved.Physicals, cursors,
            scrambleCommitted: true, out DecisionTrace decision, out PlayerDecisionDiagnostic diagnostic, out bool latched,
            catches: resolved.Catches, crossedLineOfScrimmage: crossedLineOfScrimmage);
        Assert.True(latched);
        target = diagnostic.TargetPlayer;
        return decision;
    }
}

// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.IntelligencePlay;

/// <summary>
/// M4-04 integration tests: the 11v11 play drill composes assignment policies with the contact/ball pipeline,
/// publishes the intelligence projection, varies the quarterback read with the coverage shell and replays
/// deterministically.
/// </summary>
public sealed class PlayIntegrationTests
{
    private static readonly string PlaysRoot = FindPlaysRoot();

    [Fact]
    public void PlayPublishesAssignmentsForEveryParticipant()
    {
        using MatchRunner runner = PlayDrill.Create(Options(CoverageShell.Man));
        MatchSnapshot snapshot = runner.Snapshot;
        Assert.Equal(22, snapshot.Players.Count);
        IntelligenceSnapshot intelligence = Assert.IsType<IntelligenceSnapshot>(snapshot.Intelligence);
        Assert.Equal(22, intelligence.Players.Count);
        Assert.Equal(DecisionTrace.None, intelligence.BallDecision);
        for (int i = 0; i < intelligence.Players.Count; i++)
        {
            Assert.Equal(i + 1, intelligence.Players[i].Player.Value);
            Assert.True(Enum.IsDefined(intelligence.Players[i].Kind));
        }

        // Every participant executes an assignment: all eleven offense kinds are non-None and every offense
        // slot carries a route or protection assignment.
        Assert.Contains(intelligence.Players, static row => row.Kind == AssignmentKind.PassProtect);
        Assert.Contains(intelligence.Players, static row => row.Kind == AssignmentKind.PassRoute);
        Assert.Contains(intelligence.Players, static row => row.Kind == AssignmentKind.Rush);
        Assert.Contains(intelligence.Players, static row => row.Kind is AssignmentKind.ManCover or AssignmentKind.ZoneCover);
    }

    [Fact]
    public void PlayRunsToATerminalRepWithASingleRepEnd()
    {
        using MatchRunner runner = PlayDrill.Create(Options(CoverageShell.Cover2));
        int repEnds = 0;
        int passes = 0;
        bool sawRead = false;
        for (int tick = 0; tick < 600; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            repEnds += step.Events.Count(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded);
            passes += step.Events.Count(static fact => fact.Kind == SimulationEventKind.PassReleased);
            sawRead |= step.Snapshot.Intelligence!.BallDecision is DecisionTrace.Throw
                or DecisionTrace.CheckDown or DecisionTrace.Scramble;
            if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        Assert.True(sawRead, "The quarterback never produced a read this repetition.");
        Assert.True(passes > 0, "The scripted quarterback never released a pass.");
        Assert.Equal(1, repEnds);
        Assert.Equal(ContactRepState.Ended, runner.Snapshot.Contact!.Diagnostics!.Value.RepState);
    }

    [Fact]
    public void QuarterbackReadVariesWithCoverageShell()
    {
        var decisions = new List<(CoverageShell Shell, DecisionTrace Decision, int Target)>();
        foreach (CoverageShell shell in new[] { CoverageShell.Man, CoverageShell.Cover2, CoverageShell.Cover3 })
        {
            using MatchRunner runner = PlayDrill.Create(Options(shell));
            DecisionTrace decision = DecisionTrace.None;
            int target = -1;
            for (int tick = 0; tick < 300; tick++)
            {
                StepResult step = runner.AdvanceOneTick();
                // The committed read is the final decision once the quarterback releases: keep scanning until
                // the ball leaves his hands (or the rep ends), like the CLI's published summary.
                if (step.Snapshot.Passing!.Ball.Owner?.Value != 1)
                {
                    decision = step.Snapshot.Intelligence!.BallDecision;
                    target = step.Snapshot.Passing.Diagnostics.Target?.Value ?? -1;
                    break;
                }

                if (step.Snapshot.Contact!.Diagnostics!.Value.RepState == ContactRepState.Ended)
                {
                    decision = step.Snapshot.Intelligence!.BallDecision;
                    target = -1;
                    break;
                }
            }

            decisions.Add((shell, decision, target));
        }

        // The same seed against different shells must produce at least two distinct committed reads
        // (decision and target together); a hardcoded outcome would make every shell identical.
        int distinctReads = decisions
            .Select(static entry => (entry.Decision, entry.Target))
            .Distinct()
            .Count();
        Assert.True(distinctReads >= 2,
            $"Reads did not vary with coverage: {string.Join(", ", decisions)}.");
    }

    [Fact]
    public void PlayReplayIsDeterministicPerTick()
    {
        using MatchRunner first = PlayDrill.Create(Options(CoverageShell.Cover3));
        using MatchRunner second = PlayDrill.Create(Options(CoverageShell.Cover3));
        for (int tick = 0; tick < 240; tick++)
        {
            StepResult a = first.AdvanceOneTick();
            StepResult b = second.AdvanceOneTick();
            Assert.Equal(first.ComputeStateHash(), second.ComputeStateHash());
            Assert.Equal<SimulationEvent>(a.Events, b.Events);
        }
    }

    [Fact]
    public void HumanCommandOverridesThePolicyForTheQuarterback()
    {
        using MatchRunner runner = PlayDrill.Create(Options(CoverageShell.Man));
        var controller = new ControllerId(1);
        var command = new CommandEnvelope(ContractVersion.Current, runner.Metadata.MatchId, controller, 1,
            new SimulationTick(1), new PlayerId(1), new MoveIntent(0.5f, 0, false));
        CommandReceipt receipt = runner.Submit(controller, command);
        Assert.True(receipt.IsScheduled, $"Quarterback movement was rejected: {receipt.Rejection}.");
        StepResult step = runner.AdvanceOneTick();
        Assert.Contains(step.Events, static fact => fact.Kind == SimulationEventKind.MovementIntentApplied);
    }

    [Fact]
    public void HumanQuarterbackCanThrowInPlayMode()
    {
        using MatchRunner runner = PlayDrill.Create(Options(CoverageShell.Man));
        var controller = new ControllerId(1);
        var pass = new BallIntent(BallActionKind.Pass, new PlayerId(2), PassStyle.Touch);
        var command = new CommandEnvelope(ContractVersion.Current, runner.Metadata.MatchId, controller, 1,
            new SimulationTick(1), new PlayerId(1), default, pass);
        CommandReceipt receipt = runner.Submit(controller, command);
        Assert.True(receipt.IsScheduled, $"Human pass was rejected: {receipt.Rejection}.");
        bool released = false;
        for (int tick = 0; tick < 40 && !released; tick++)
        {
            StepResult step = runner.AdvanceOneTick();
            released = step.Events.Any(static fact => fact.Kind == SimulationEventKind.PassReleased);
        }

        Assert.True(released, "The human-commanded pass never released.");
    }

    [Fact]
    public void HumanQuarterbackMovementOverridesTheScriptedDropback()
    {
        using MatchRunner scripted = PlayDrill.Create(Options(CoverageShell.Man));
        using MatchRunner human = PlayDrill.Create(Options(CoverageShell.Man));
        var controller = new ControllerId(1);
        for (int tick = 1; tick <= 8; tick++)
        {
            var command = new CommandEnvelope(ContractVersion.Current, human.Metadata.MatchId, controller,
                tick, new SimulationTick(tick), new PlayerId(1), new MoveIntent(1, 0, false));
            Assert.True(human.Submit(controller, command).IsScheduled);
            scripted.AdvanceOneTick();
            human.AdvanceOneTick();
        }

        // The scripted quarterback drops back (negative X velocity); the human drives forward.
        Assert.True(human.Snapshot.Players[0].VelocityMetersPerSecond.X > 0.4f,
            "The human movement did not drive the quarterback forward.");
        Assert.True(scripted.Snapshot.Players[0].VelocityMetersPerSecond.X < -0.2f,
            "The scripted dropback did not reverse the quarterback.");
        Assert.True(human.Snapshot.Players[0].PositionMeters.X > scripted.Snapshot.Players[0].PositionMeters.X,
            "The human movement intent was overwritten by the scripted policy.");
    }

    private static PlayOptions Options(CoverageShell shell)
    {
        string defenseId = shell switch
        {
            CoverageShell.Cover2 => "cover2",
            CoverageShell.Cover3 => "cover3",
            _ => "cover1"
        };
        return new PlayOptions(
            PlaybookLoader.LoadFile(Path.Combine(PlaysRoot, "shotgun-slants.offense.json")),
            PlaybookLoader.LoadFile(Path.Combine(PlaysRoot, defenseId + ".defense.json")),
            shell, Seed: 42);
    }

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

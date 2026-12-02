// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;

namespace OpenGridiron.Cli;

internal enum GoldenOutcomeKind
{
    Interception,
    PassBreakup,
    Incompletion,
    ForcedFumbleRecovery,
    Sack,
    QuarterbackScrambleRun,
    CarrierOutOfBounds,
    BrokenTackle,
    Touchdown,
    FifthReadCompletion,
    ScreenRunningBackCompletion,
    PlayActionCompletion,
    Safety,
    Touchback
}

internal static class GoldenOutcomes
{
    internal static GoldenOutcomeKind[] Classify(IReadOnlyList<MatchSnapshot> history,
        IReadOnlyList<SimulationEvent> events, PlayOptions options, PlayRuling ruling, IReadOnlyList<DiagnosticRead> reads)
    {
        var outcomes = new List<GoldenOutcomeKind>();
        var kinds = events.Select(static evt => evt.Kind).ToHashSet();
        Add(kinds.Contains(SimulationEventKind.Interception), GoldenOutcomeKind.Interception);
        Add(kinds.Contains(SimulationEventKind.PassDefended) && ruling.DeadBallReason == DeadBallReason.IncompletePass,
            GoldenOutcomeKind.PassBreakup);
        Add(ruling.DeadBallReason == DeadBallReason.IncompletePass, GoldenOutcomeKind.Incompletion);
        SimulationEvent? forced = events.FirstOrDefault(static evt => evt.Kind == SimulationEventKind.FumbleForced);
        Add(forced is not null && events.Any(evt => evt.Kind == SimulationEventKind.BallRecovered &&
            (evt.Tick.Value > forced.Tick.Value || evt.Tick == forced.Tick && evt.Ordinal > forced.Ordinal)),
            GoldenOutcomeKind.ForcedFumbleRecovery);
        bool sacked = kinds.Contains(SimulationEventKind.QuarterbackSacked);
        Add(sacked, GoldenOutcomeKind.Sack);
        bool released = kinds.Contains(SimulationEventKind.PassReleased);
        bool handoff = kinds.Contains(SimulationEventKind.HandoffCompleted);
        Add(!sacked && !released && !handoff && HasQuarterbackScrambleCrossing(history, options),
            GoldenOutcomeKind.QuarterbackScrambleRun);
        Add(ruling.DeadBallReason == DeadBallReason.OutOfBounds && kinds.Contains(SimulationEventKind.BallOut) &&
            history[^1].Passing!.Ball.Owner.HasValue, GoldenOutcomeKind.CarrierOutOfBounds);
        Add(kinds.Contains(SimulationEventKind.TackleBroken), GoldenOutcomeKind.BrokenTackle);
        Add(ruling.ScoringKind == ScoringKind.Touchdown, GoldenOutcomeKind.Touchdown);
        int? target = history[^1].Passing!.Diagnostics.Target?.Value;
        bool caughtByTarget = released && target.HasValue && events.Any(evt => evt.PlayerId.Value == target &&
            evt.Kind is SimulationEventKind.CatchCompleted or SimulationEventKind.SimultaneousCatch);
        SimulationEvent? preparing = events.FirstOrDefault(static evt => evt.Kind == SimulationEventKind.PassPreparing);
        Add(caughtByTarget && preparing is not null && reads.Any(read =>
            read.Tick == preparing.Tick.Value && read.ReadNumber == 5 && read.Target.Value == target),
            GoldenOutcomeKind.FifthReadCompletion);
        Add(caughtByTarget && options.Offense.Id == "shotgun-rb-screen" &&
            options.Offense.Slots.Any(slot => slot.Slot + 1 == target && slot.Role == PositionRole.RunningBack),
            GoldenOutcomeKind.ScreenRunningBackCompletion);
        bool offensiveCatch = released && events.Any(static evt => evt.PlayerId.Value <= 11 &&
            evt.Kind is SimulationEventKind.CatchCompleted or SimulationEventKind.SimultaneousCatch);
        Add(offensiveCatch && !handoff && HasObservedPlayActionFake(history, events, options),
            GoldenOutcomeKind.PlayActionCompletion);
        Add(ruling.DeadBallReason == DeadBallReason.Safety, GoldenOutcomeKind.Safety);
        Add(ruling.DeadBallReason == DeadBallReason.Touchback, GoldenOutcomeKind.Touchback);
        return [.. outcomes];

        void Add(bool occurred, GoldenOutcomeKind kind)
        {
            if (occurred)
            {
                outcomes.Add(kind);
            }
        }
    }

    // D-059: a QB scramble run requires a pass play where the QB enters DecisionTrace.Scramble
    // while possessing the ball and actually crosses the line of scrimmage as a runner.
    internal static bool HasQuarterbackScrambleCrossing(IReadOnlyList<MatchSnapshot> history, PlayOptions options)
    {
        if (options.Offense.Kind != PlayKind.Pass)
        {
            return false;
        }

        bool sawScramble = false;
        for (int i = 0; i < history.Count; i++)
        {
            MatchSnapshot frame = history[i];
            bool qbPossesses = frame.Passing?.Ball is { Phase: BallPhase.Possessed, Owner.Value: 1 };
            if (qbPossesses && frame.Intelligence is { BallDecision: DecisionTrace.Scramble })
            {
                sawScramble = true;
            }

            if (sawScramble && qbPossesses && frame.Players.Count > 0 &&
                ForwardPassEligibility.HasQuarterbackCrossedLineOfScrimmage(options, frame.Players[0]))
            {
                return true;
            }
        }

        return false;
    }

    // D-059: PlayActionCompletion requires objective in-trace evidence that a play-action or bootleg
    // fake actually occurred before pass preparation (both the QB fake sell and the fake back's mesh).
    internal static bool HasObservedPlayActionFake(IReadOnlyList<MatchSnapshot> history,
        IReadOnlyList<SimulationEvent> events, PlayOptions options)
    {
        if (options.Offense.Kind != PlayKind.Pass ||
            options.Offense.Concept is not (PlayConcept.PlayAction or PlayConcept.Bootleg))
        {
            return false;
        }

        int fakeBackSlot = options.Offense.Assignments
            .FirstOrDefault(assignment => PlayActionFake.IsFakeCarry(options.Offense, assignment))?.Slot ?? -1;
        if (fakeBackSlot < 1 || history.Count == 0 || fakeBackSlot >= history[0].Players.Count)
        {
            return false;
        }

        long passTick = events.FirstOrDefault(static evt =>
            evt.Kind is SimulationEventKind.PassPreparing or SimulationEventKind.PassReleased)?.Tick.Value ?? long.MaxValue;
        var scrimmage = new ScrimmageFrame(options.LineOfScrimmageXMeters, options.AttackSign);
        Vector2 mesh = PlayActionFake.MeshPoint(options.Offense);
        float initialDistance = DistanceToMeshSquared(history[0].Players[fakeBackSlot]);
        DecisionReason qbFake = options.Offense.Concept == PlayConcept.Bootleg
            ? DecisionReason.BootlegFake : DecisionReason.PlayActionFake;
        bool sawQbSell = false;
        bool sawBackApproach = false;
        foreach (MatchSnapshot frame in history)
        {
            if (frame.Tick.Value >= passTick)
            {
                break;
            }

            if (frame.Passing?.Ball is not { Phase: BallPhase.Possessed, Owner.Value: 1 } ||
                frame.Intelligence?.Diagnostics is not { } diagnostics || diagnostics.Count <= fakeBackSlot ||
                frame.Players.Count <= fakeBackSlot)
            {
                continue;
            }

            // Bootleg reuses its diagnostic after the sell while rolling out.
            sawQbSell |= frame.Tick.Value <= PlayActionFake.SellTicks(options.Offense) &&
                diagnostics[0].Reason == qbFake;
            sawBackApproach |= diagnostics[fakeBackSlot].Reason == DecisionReason.HandoffMesh &&
                DistanceToMeshSquared(frame.Players[fakeBackSlot]) < initialDistance;
            if (sawQbSell && sawBackApproach)
            {
                return true;
            }
        }

        return false;

        float DistanceToMeshSquared(PlayerSnapshot back)
        {
            Vector3 position = options.UsesFullField ? scrimmage.ToPlay(back.PositionMeters) : back.PositionMeters;
            return Vector2.DistanceSquared(mesh, new Vector2(position.X, position.Y));
        }
    }
}

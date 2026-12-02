// SPDX-License-Identifier: Apache-2.0

using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;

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
        Add(!sacked && !released && !kinds.Contains(SimulationEventKind.HandoffCompleted) &&
            history.Any(static frame => frame.Intelligence is { BallDecision: DecisionTrace.Scramble } &&
                frame.Passing?.Ball is { Phase: BallPhase.Possessed, Owner.Value: 1 }),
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
        Add(released && options.Offense.Concept == PlayConcept.PlayAction &&
            events.Any(static evt => evt.PlayerId.Value <= 11 &&
                evt.Kind is SimulationEventKind.CatchCompleted or SimulationEventKind.SimultaneousCatch),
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
}

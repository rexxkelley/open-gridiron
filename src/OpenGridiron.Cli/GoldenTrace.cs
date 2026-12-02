// SPDX-License-Identifier: Apache-2.0

using System.Text.Json;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Cli;

internal static class GoldenTrace
{
    internal const int MaximumTicks = 900;

    internal static GoldenOutcome Write(GoldenPlay play, Stream destination)
    {
        PlayOptions options = play.Options with { IncludeDecisionDiagnostics = true };
        using MatchRunner runner = PlayDrill.Create(options);
        DiagnosticState initial = runner.CaptureDiagnosticState();
        var history = new List<MatchSnapshot> { initial.Snapshot };
        var events = new List<SimulationEvent>();
        using var writer = new Utf8JsonWriter(destination);
        writer.WriteStartObject();
        writer.WriteString("format", "opengridiron.golden");
        writer.WriteNumber("schemaVersion", GoldenCorpus.CurrentVersion);
        WriteProperty(writer, "case", play.Case);
        WriteProperty(writer, "metadata", runner.Metadata);
        PlayOptions frozen = PlayDrill.Freeze(options);
        WriteProperty(writer, "resolved", new
        {
            frozen.UsesFullField,
            frozen.LineOfScrimmageXMeters,
            frozen.AttackSign,
            ballSpotYMeters = 0f,
            frozen.DefensiveStrengthCall,
            frozen.ScriptedQuarterback,
            frozen.Offense,
            frozen.Defense,
            ratings = RoleAbilityProfiles.Resolve(frozen),
            football = FootballProperties.Reference,
            practiceHalfExtents = new FieldLayout(runner.Configuration.Field)
                .PracticeHalfExtents(runner.Configuration.PracticeRunoffMeters)
        });
        WriteProperty(writer, "initial", Projection(initial));
        writer.WriteStartArray("ticks");
        var margins = new GoldenMargins();
        Action<PredicateMargin> observe = margins.Observe;
        var reads = new List<DiagnosticRead>();
        Action<DiagnosticRead> observeRead = reads.Add;
        DiagnosticTick tick;
        do
        {
            tick = runner.AdvanceDiagnosticTick(observe, observeRead);
            history.Add(tick.State.Snapshot);
            events.AddRange(tick.Events);
            JsonSerializer.Serialize(writer, new
            {
                state = Projection(tick.State),
                plannedIntents = tick.Intents,
                proposedPlayers = ProjectPlayers(tick.ProposedPlayers),
                steppedBall = tick.SteppedBall is { } stepped ? ProjectBall(stepped) : null,
                tick.ReleaseMath,
                plannedBallAction = tick.BallAction,
                progressionRead = reads.Count > 0 && reads[^1].Tick == tick.State.Snapshot.Tick.Value
                    ? reads[^1] : (DiagnosticRead?)null,
                tick.Events,
                tick.AppliedCommands,
                tick.Draws,
                tick.Math
            }, GoldenJson.Compact);
        }
        while (!Ended(tick.Events) && tick.State.Snapshot.Tick.Value < MaximumTicks);

        RequireTerminal(play, tick.Events);
        GoldenOutcome outcome = Classify(history, events, tick.Events, frozen, margins, reads);
        writer.WriteEndArray();
        WriteProperty(writer, "outcome", outcome);
        writer.WriteEndObject();
        writer.Flush();
        return outcome;
    }

    internal static long RunWithoutDiagnostics(GoldenPlay play)
    {
        using MatchRunner runner = PlayDrill.Create(play.Options);
        StepResult step;
        do
        {
            step = runner.AdvanceOneTick();
        }
        while (!Ended(step.Events) && step.Snapshot.Tick.Value < MaximumTicks);

        RequireTerminal(play, step.Events);
        return step.Snapshot.Tick.Value;
    }

    internal static GoldenOutcome Inspect(GoldenPlay play)
    {
        PlayOptions options = play.Options with { IncludeDecisionDiagnostics = true };
        using MatchRunner runner = PlayDrill.Create(options);
        var history = new List<MatchSnapshot> { runner.Snapshot };
        var events = new List<SimulationEvent>();
        var margins = new GoldenMargins();
        Action<PredicateMargin> observe = margins.Observe;
        var reads = new List<DiagnosticRead>();
        Action<DiagnosticRead> observeRead = reads.Add;
        StepResult step;
        do
        {
            step = runner.AdvanceDiagnosticObservationTick(observe, observeRead);
            history.Add(step.Snapshot);
            events.AddRange(step.Events);
        }
        while (!Ended(step.Events) && step.Snapshot.Tick.Value < MaximumTicks);

        RequireTerminal(play, step.Events);
        return Classify(history, events, step.Events, PlayDrill.Freeze(options), margins, reads);
    }

    private static bool Ended(IReadOnlyList<SimulationEvent> events) =>
        events.Any(static fact => fact.Kind == SimulationEventKind.PracticeRepEnded);

    private static void RequireTerminal(GoldenPlay play, IReadOnlyList<SimulationEvent> events)
    {
        if (!Ended(events))
        {
            throw new GoldenTickLimitException(play.Case.Id, play.Case.Seed);
        }
    }

    private static GoldenOutcome Classify(List<MatchSnapshot> history, List<SimulationEvent> events,
        IReadOnlyList<SimulationEvent> terminalEvents, PlayOptions options, GoldenMargins margins, IReadOnlyList<DiagnosticRead> reads)
    {
        SimulationEventKind kind = terminalEvents.LastOrDefault(static fact => fact.Kind is
            SimulationEventKind.CarrierDowned or SimulationEventKind.QuarterbackSacked or
            SimulationEventKind.Touchdown or SimulationEventKind.Safety or SimulationEventKind.BallOut or
            SimulationEventKind.BallGrounded or SimulationEventKind.CatchFailed or SimulationEventKind.BallRecovered or
            SimulationEventKind.Interception or SimulationEventKind.CarrierGaveUp)?.Kind ??
            SimulationEventKind.PracticeRepEnded;
        float ownYards = ScrimmageSpots.OwnYards(options.LineOfScrimmageXMeters, options.AttackSign);
        float toGain = MathF.Min(10f, 100f - ownYards);
        var down = new DownDistanceState(1, toGain, ownYards, ownYards + toGain, toGain < 10,
            options.AttackSign, false, false);
        PlayRuling ruling = PlayOfficiating.Rule(history, events, RulesetCatalog.Pro2025, down, TeamSide.Home,
            new GameClockState(1, false, 0, 54000, false, false, 54000));
        MatchSnapshot snapshot = history[^1];
        return new GoldenOutcome(kind, ruling.YardsGained, snapshot.Passing!.Ball.Owner?.Value,
            snapshot.Tick.Value, ruling.DeadBallReason, ruling.NextPossessionTeam, margins.Minimum, margins.BySite(),
            GoldenOutcomes.Classify(history, events, options, ruling, reads));
    }

    private static object Projection(DiagnosticState capture)
    {
        return new
        {
            tick = capture.Snapshot.Tick.Value,
            players = ProjectPlayers(capture.Snapshot.Players),
            ball = ProjectBall(capture.Snapshot.Passing!.Ball),
            rng = capture.Random,
            latent = new { capture.Passing, capture.Contact, capture.Play }
        };
    }

    private static object ProjectBall(BallSnapshot ball) => new
    {
        id = ball.Id.Value,
        ball.Phase,
        owner = ball.Owner?.Value,
        position = ball.PositionMeters,
        velocity = ball.VelocityMetersPerSecond,
        ball.Orientation,
        angularVelocity = ball.AngularVelocityRadiansPerSecond
    };

    private static object ProjectPlayers(IEnumerable<PlayerSnapshot> players) => players.Select(static player => new
    {
        id = player.PlayerId.Value,
        entity = player.EntityId.Value,
        team = player.TeamId.Value,
        position = player.PositionMeters,
        velocity = player.VelocityMetersPerSecond,
        heading = player.HeadingRadians
    });

    private static void WriteProperty<T>(Utf8JsonWriter writer, string name, T value)
    {
        writer.WritePropertyName(name);
        JsonSerializer.Serialize(writer, value, GoldenJson.Compact);
    }
}

internal sealed record GoldenOutcome(SimulationEventKind EventKind, float YardsFromLos, int? BallPossessor,
    long TickCount, DeadBallReason DeadBallReason, TeamSide NextPossessionTeam,
    GoldenMinimumMargin? MinimumMargin, GoldenMinimumMargin[] MarginsBySite, GoldenOutcomeKind[] Outcomes);

internal sealed record GoldenMinimumMargin(long Tick, MarginSite Site, int Actor, double Value, double Threshold,
    double Relative, double Scale);

internal sealed class GoldenMargins
{
    private readonly GoldenMinimumMargin?[] _bySite = new GoldenMinimumMargin[Enum.GetValues<MarginSite>().Length];

    internal GoldenMinimumMargin? Minimum { get; private set; }

    // Keep the global diagnostic comparable to the archives. Every site retains its own minimum.
    private static bool ContributesToMinimum(MarginSite site) => site is not
        (MarginSite.ContactFractionTieOverlap or MarginSite.CatchCandidateFractionTieClamped or
            MarginSite.PlantStartCosine or MarginSite.PlantFullCosine);

    internal GoldenMinimumMargin[] BySite() => [.. _bySite.OfType<GoldenMinimumMargin>()];

    internal void Observe(PredicateMargin observation)
    {
        // An explicit physical scale wins; otherwise a nonzero threshold is its own scale (D-056: no epsilon floor).
        double scale = observation.Scale > 0.0 ? observation.Scale : Math.Abs(observation.Threshold);
        if (!double.IsFinite(observation.Value) || !double.IsFinite(scale) || scale <= 0.0)
        {
            throw new InvalidOperationException(
                $"Margin site '{observation.Site}' requires a finite value and positive normalization scale.");
        }

        double relative = Math.Abs(observation.Value - observation.Threshold) / scale;
        int index = (int)observation.Site;
        if (_bySite[index] is { } prior && relative >= prior.Relative)
        {
            return;
        }

        var margin = new GoldenMinimumMargin(observation.Tick, observation.Site, observation.Actor,
            observation.Value, observation.Threshold, relative, scale);
        _bySite[index] = margin;
        if (ContributesToMinimum(observation.Site) &&
            (Minimum is null || relative < Minimum.Relative))
        {
            Minimum = margin;
        }
    }
}

internal sealed class GoldenTickLimitException(string id, ulong seed)
    : Exception($"Case '{id}' seed {seed} had no PracticeRepEnded event within {GoldenTrace.MaximumTicks} ticks.");

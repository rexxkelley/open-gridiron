// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.IntelligenceScenarios;

/// <summary>
/// Independent M4-05 full-play harness. It drives the public <see cref="PlayDrill"/> runner, keeps every
/// committed snapshot, ordered event list and canonical state hash, and derives only observations that a
/// downstream viewer or reviewer could see. It never references policy internals or mutates the authority.
/// </summary>
internal static class PlayScenario
{
    internal const int MaximumTicks = 900; // Mirrors the play CLI's tape bound.
    internal const float MaximumTickDisplacementMeters = 0.5f; // M3 contact budget.
    internal const float DisplacementToleranceMeters = 1e-4f;
    internal const float BoundsToleranceMeters = 1e-3f;
    internal const string Slants = "shotgun-slants";
    internal const string Verticals = "shotgun-verticals";

    internal static readonly string PlaysRoot = FindPlaysRoot();
    internal static readonly IReadOnlyList<string> Offenses = [Slants, Verticals];
    internal static readonly ulong[] Seeds = [1, 2, 3, 4, 5];
    internal static readonly ulong[] ReadBatchSeeds = [.. Enumerable.Range(1, 20).Select(static seed => (ulong)seed)];
    internal static readonly IReadOnlyList<ScenarioMatchup> Matrix =
    [
        new(Slants, "cover1", CoverageShell.Man),
        new(Slants, "cover2", CoverageShell.Cover2),
        new(Slants, "cover3", CoverageShell.Cover3),
        new(Verticals, "cover1", CoverageShell.Man),
        new(Verticals, "cover2", CoverageShell.Cover2),
        new(Verticals, "cover3", CoverageShell.Cover3)
    ];
    internal static readonly Vector2 PracticeHalfExtents = new FieldLayout(FieldDimensions.Reference)
        .PracticeHalfExtents(SimulationConfiguration.DefaultPracticeRunoffMeters);

    internal static string DefenseId(CoverageShell shell) => shell switch
    {
        CoverageShell.Man => "cover1",
        CoverageShell.Cover2 => "cover2",
        CoverageShell.Cover3 => "cover3",
        _ => throw new ArgumentOutOfRangeException(nameof(shell), shell, "Unknown coverage shell.")
    };

    internal static PlayDefinition LoadOffense(string offenseId) =>
        PlaybookLoader.LoadFile(Path.Combine(PlaysRoot, offenseId + ".offense.json"));

    internal static PlayDefinition LoadDefense(string defenseId) =>
        PlaybookLoader.LoadFile(Path.Combine(PlaysRoot, defenseId + ".defense.json"));

    internal static PlayOptions Options(string offenseId, CoverageShell shell, ulong seed) =>
        new(LoadOffense(offenseId), LoadDefense(DefenseId(shell)), shell, seed);

    /// <summary>Runs one practice repetition until the contact authority reports the terminal rep state.</summary>
    internal static PlayRep Run(string offenseId, CoverageShell shell, ulong seed) =>
        Run(Options(offenseId, shell, seed));

    /// <summary>Runs one practice repetition until the contact authority reports the terminal rep state.</summary>
    internal static PlayRep Run(PlayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        using MatchRunner runner = PlayDrill.Create(options);
        string initialHash = runner.ComputeStateHash();
        MatchSnapshot previous = runner.Snapshot;
        var ticks = new List<PlayTick>();
        var events = new List<SimulationEvent>();
        float[] movementTotals = new float[previous.Players.Count];
        float maximumDisplacement = 0;
        bool ended = false;
        bool ballLeftQuarterback = false;
        int passReleases = 0;
        int minimumAssignmentRows = previous.Players.Count;
        for (int step = 0; step < MaximumTicks; step++)
        {
            StepResult result = runner.AdvanceOneTick();
            string hash = runner.ComputeStateHash();
            ticks.Add(new PlayTick(result.Snapshot, result.Events.ToArray(), hash));
            events.AddRange(result.Events);
            passReleases += result.Events.Count(static fact => fact.Kind == SimulationEventKind.PassReleased);
            minimumAssignmentRows = Math.Min(
                minimumAssignmentRows, result.Snapshot.Intelligence?.Players.Count ?? 0);

            foreach (PlayerSnapshot player in result.Snapshot.Players)
            {
                PlayerSnapshot prior = previous.Players[player.PlayerId.Value - 1];
                float dx = player.PositionMeters.X - prior.PositionMeters.X;
                float dy = player.PositionMeters.Y - prior.PositionMeters.Y;
                float displacement = MathF.Sqrt(dx * dx + dy * dy);
                movementTotals[player.PlayerId.Value - 1] += displacement;
                maximumDisplacement = MathF.Max(maximumDisplacement, displacement);
            }

            if (!QuarterbackOwnsBall(result.Snapshot))
            {
                ballLeftQuarterback = true;
            }

            previous = result.Snapshot;
            if (result.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
            {
                ended = true;
                break;
            }
        }

        if (ticks.Count == 0)
        {
            throw new InvalidOperationException("The play drill committed no ticks.");
        }

        MatchSnapshot final = ticks[^1].Snapshot;
        DecisionTrace decision = final.Intelligence?.BallDecision ?? DecisionTrace.None;
        PlayerId? target = final.Passing?.Diagnostics.Target;
        bool endedWithQuarterbackPossession = ended && QuarterbackOwnsBall(final);
        return new PlayRep(
            options,
            initialHash,
            ticks,
            events,
            movementTotals,
            maximumDisplacement,
            decision,
            target is { } intended ? intended.Value - 1 : -1,
            Outcome(events),
            events.Count(static fact => fact.Kind == SimulationEventKind.CarrierDowned),
            events.Count(static fact => fact.Kind == SimulationEventKind.CatchOpportunity),
            events.Count(static fact => fact.Kind == SimulationEventKind.FumbleForced),
            minimumAssignmentRows,
            final.Intelligence?.Players.Count ?? 0,
            passReleases,
            ballLeftQuarterback,
            endedWithQuarterbackPossession,
            ended);
    }

    /// <summary>Asserts the M4-05 terminal, assignment, movement and publication invariants for one rep.</summary>
    internal static void AssertTerminalRep(PlayRep rep)
    {
        ArgumentNullException.ThrowIfNull(rep);
        Assert.True(rep.Ended, $"{Label(rep)} never reached the terminal rep state within {MaximumTicks} ticks.");
        Assert.NotEmpty(rep.Ticks);
        Assert.Equal((long)rep.Ticks.Count, rep.FinalSnapshot.Tick.Value);
        Assert.Equal(ContactRepState.Ended, rep.FinalSnapshot.Contact?.Diagnostics?.RepState);
        SimulationEvent[] ends = [.. rep.Events.Where(
            static fact => fact.Kind == SimulationEventKind.PracticeRepEnded)];
        Assert.Single(ends);
        Assert.Equal(rep.FinalSnapshot.Tick, ends[0].Tick);

        Assert.Equal(22, rep.MinimumAssignmentRows);
        Assert.Equal(22, rep.FinalAssignmentRows);
        Assert.All(rep.Ticks, tick => Assert.Equal(22, tick.Snapshot.Intelligence?.Players.Count ?? 0));
        Assert.True(rep.PassReleases >= 1,
            $"{Label(rep)} never released a pass (releases={rep.PassReleases}).");
        Assert.True(rep.BallLeftQuarterback || rep.EndedWithQuarterbackPossession,
            $"{Label(rep)} neither released the ball nor ended under quarterback pressure.");
        Assert.True(rep.MaximumTickDisplacementMeters <=
            MaximumTickDisplacementMeters + DisplacementToleranceMeters,
            $"{Label(rep)} exceeded the M3 displacement budget with {rep.MaximumTickDisplacementMeters} m.");
        Assert.Equal(rep.FinalSnapshot.Players.Count, rep.MovementTotalsBySlot.Count);
        Assert.All(rep.MovementTotalsBySlot, total =>
            Assert.True(float.IsFinite(total) && total >= 0, "Movement totals must be finite and non-negative."));
        Assert.All(rep.Ticks, tick => AssertInsidePracticeBounds(tick.Snapshot));
        AssertHash(rep.InitialHash, "initial");
        Assert.All(rep.Ticks, tick => AssertHash(tick.Hash, $"tick {tick.Tick}"));
    }

    internal static void AssertInsidePracticeBounds(MatchSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        foreach (PlayerSnapshot player in snapshot.Players)
        {
            Assert.True(MathF.Abs(player.PositionMeters.X) <= PracticeHalfExtents.X + BoundsToleranceMeters,
                $"Player {player.PlayerId.Value} X {player.PositionMeters.X} left the practice bounds.");
            Assert.True(MathF.Abs(player.PositionMeters.Y) <= PracticeHalfExtents.Y + BoundsToleranceMeters,
                $"Player {player.PlayerId.Value} Y {player.PositionMeters.Y} left the practice bounds.");
        }
    }

    internal static void AssertHash(string hash, string label) =>
        Assert.True(hash is { Length: 64 } && hash.All(char.IsAsciiHexDigitLower),
            $"{label} hash is not a lowercase SHA-256: '{hash}'.");

    internal static string Label(PlayRep rep) =>
        $"{rep.Options.Offense.Id}/{rep.Options.Defense.Id} shell={rep.Options.Shell} seed={rep.Options.Seed}";

    internal static string Describe(PlayRep rep) => string.Join(' ',
        $"offense={rep.Options.Offense.Id}",
        $"defense={rep.Options.Defense.Id}",
        $"shell={rep.Options.Shell}",
        $"seed={rep.Options.Seed}",
        $"ticks={rep.TickCount}",
        $"decision={rep.Decision}",
        $"target={rep.TargetSlot}",
        $"outcome={rep.Outcome}",
        $"downs={rep.Downs}",
        $"contests={rep.Contests}",
        $"fumbles={rep.Fumbles}",
        $"rows={rep.MinimumAssignmentRows}/{rep.FinalAssignmentRows}",
        $"passes={rep.PassReleases}",
        $"left={rep.BallLeftQuarterback}",
        $"pressureEnd={rep.EndedWithQuarterbackPossession}",
        $"maxStep={rep.MaximumTickDisplacementMeters:F4}",
        $"movement={string.Join(',', rep.MovementTotalsBySlot.Select(
            static total => total.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)))}",
        $"hash={rep.FinalHash}");

    private static bool QuarterbackOwnsBall(MatchSnapshot snapshot) =>
        snapshot.Passing is { } passing &&
        passing.Ball.Owner?.Value == PlayDrill.QuarterbackId.Value &&
        passing.Ball.Phase is BallPhase.Possessed or BallPhase.Preparing;

    /// <summary>Same outcome priority the headless play CLI publishes.</summary>
    private static SimulationEventKind Outcome(List<SimulationEvent> events)
    {
        for (int index = events.Count - 1; index >= 0; index--)
        {
            if (events[index].Kind is SimulationEventKind.CatchCompleted or SimulationEventKind.Interception
                or SimulationEventKind.CarrierDowned or SimulationEventKind.BallOut
                or SimulationEventKind.BallRecovered or SimulationEventKind.CatchFailed)
            {
                return events[index].Kind;
            }
        }

        return SimulationEventKind.PracticeRepEnded;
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

internal sealed record ScenarioMatchup(string OffenseId, string DefenseId, CoverageShell Shell);

/// <summary>One committed tick: the published snapshot, its ordered events and the canonical state hash.</summary>
internal sealed record PlayTick(MatchSnapshot Snapshot, IReadOnlyList<SimulationEvent> Events, string Hash)
{
    internal long Tick => Snapshot.Tick.Value;
}

/// <summary>Observations from one complete repetition, all derived from the public play drill surface.</summary>
internal sealed record PlayRep(
    PlayOptions Options,
    string InitialHash,
    IReadOnlyList<PlayTick> Ticks,
    IReadOnlyList<SimulationEvent> Events,
    IReadOnlyList<float> MovementTotalsBySlot,
    float MaximumTickDisplacementMeters,
    DecisionTrace Decision,
    int TargetSlot,
    SimulationEventKind Outcome,
    int Downs,
    int Contests,
    int Fumbles,
    int MinimumAssignmentRows,
    int FinalAssignmentRows,
    int PassReleases,
    bool BallLeftQuarterback,
    bool EndedWithQuarterbackPossession,
    bool Ended)
{
    internal MatchSnapshot FinalSnapshot => Ticks[^1].Snapshot;
    internal string FinalHash => Ticks[^1].Hash;
    internal int TickCount => Ticks.Count;
}

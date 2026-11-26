// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingScenarios;

/// <summary>Public-contract driver, observations and assertions shared by the independent M2 scenarios.</summary>
internal static class PassingScenario
{
    internal const int TickRateHz = 60;
    internal const int MaximumRepTicks = 1_500;
    internal const int MaximumSnapTicks = 120;

    internal static readonly ControllerId QuarterbackController = new(1);
    internal static readonly PlayerId Quarterback = new(1);
    internal static readonly PlayerId Center = new(2);
    internal static readonly PlayerId PrimaryReceiver = new(3);
    internal static readonly PlayerId SecondReceiver = new(4);
    internal static readonly PlayerId ThirdReceiver = new(5);

    internal static PassingOptions Options(
        SnapStyle snap = SnapStyle.Shotgun,
        RouteKind primaryRoute = RouteKind.Slant,
        ulong seed = 42,
        QuarterbackAttributes? quarterback = null,
        CatchAttributes? receiver = null,
        int playerCount = 5,
        FootballProperties? football = null) =>
        new(
            Snap: snap,
            PrimaryRoute: primaryRoute,
            Seed: seed,
            Quarterback: quarterback,
            Receiver: receiver,
            PlayerCount: playerCount,
            Football: football);

    internal static MatchRunner Create(PassingOptions? options = null) => PassingDrill.Create(options);

    internal static PassingSnapshot AssertPassing(MatchSnapshot snapshot)
    {
        PassingSnapshot passing = Assert.IsType<PassingSnapshot>(snapshot.Passing);
        return passing;
    }

    internal static PassingSnapshot Passing(MatchRunner runner) => AssertPassing(runner.Snapshot);

    internal static PlayerSnapshot Player(MatchSnapshot snapshot, PlayerId player) =>
        snapshot.Players.Single(candidate => candidate.PlayerId == player);

    internal static Vector2 Planar(Vector3 value) => new(value.X, value.Y);

    internal static float PlanarDistance(Vector3 left, Vector3 right) =>
        Vector2.Distance(Planar(left), Planar(right));

    internal static void AssertReady(MatchSnapshot snapshot)
    {
        PassingSnapshot passing = AssertPassing(snapshot);
        Assert.Equal(BallPhase.Ready, passing.Ball.Phase);
        Assert.Null(passing.Ball.Owner);
        Assert.Equal(0, (int)passing.PhaseStartedTick.Value);
        Assert.Equal(PassOutcome.None, passing.Diagnostics.Outcome);
        PlayerSnapshot center = Player(snapshot, Center);
        Assert.True(PlanarDistance(passing.Ball.PositionMeters, center.PositionMeters) <= 1.5f,
            $"Ready ball {passing.Ball.PositionMeters} is not at the center snap spot {center.PositionMeters}.");
        AssertBallInvariants(snapshot);
    }

    internal static void AssertBallInvariants(MatchSnapshot snapshot)
    {
        PassingSnapshot passing = AssertPassing(snapshot);
        BallSnapshot ball = passing.Ball;
        Assert.True(ball.Id.Value > 0, "The football must use a positive local ID.");
        AssertFinite(ball.PositionMeters, "ball position");
        AssertFinite(ball.VelocityMetersPerSecond, "ball velocity");
        AssertFinite(ball.AngularVelocityRadiansPerSecond, "ball angular velocity");
        double orientationLength = Math.Sqrt(
            (ball.Orientation.X * ball.Orientation.X) + (ball.Orientation.Y * ball.Orientation.Y) +
            (ball.Orientation.Z * ball.Orientation.Z) + (ball.Orientation.W * ball.Orientation.W));
        Assert.InRange(orientationLength, 0.99, 1.01);
        Assert.True(passing.PhaseStartedTick.Value <= snapshot.Tick.Value,
            "PhaseStartedTick cannot be ahead of the committed snapshot.");

        bool owned = ball.Phase is BallPhase.Possessed or BallPhase.Preparing;
        if (owned)
        {
            Assert.NotNull(ball.Owner);
            Assert.Contains(snapshot.Players, player => player.PlayerId == ball.Owner);
            PlayerSnapshot owner = Player(snapshot, ball.Owner!.Value);
            Assert.True(PlanarDistance(ball.PositionMeters, owner.PositionMeters) <= 1.5f,
                $"Held ball {ball.PositionMeters} is too far from owner {owner.PlayerId.Value} at {owner.PositionMeters}.");
            Assert.InRange(ball.PositionMeters.Z, -0.1f, 2.75f);
        }
        else
        {
            Assert.Null(ball.Owner);
        }

        float speed = ball.VelocityMetersPerSecond.Length();
        Assert.True(speed <= 100f, $"Ball speed {speed} is outside the finite field-scale range.");
        Assert.True(MathF.Abs(ball.AngularVelocityRadiansPerSecond.Length()) <= 1_000f,
            "Ball angular velocity is outside the finite field-scale range.");
    }

    internal static void AssertPlayerFinite(PlayerSnapshot player, float maximumSpeed = 12f)
    {
        AssertFinite(player.PositionMeters, $"player {player.PlayerId.Value} position");
        AssertFinite(player.VelocityMetersPerSecond, $"player {player.PlayerId.Value} velocity");
        Assert.True(double.IsFinite(player.HeadingRadians), "Heading must stay finite.");
        Assert.InRange(player.HeadingRadians, -Math.PI, Math.PI);
        Assert.True(player.VelocityMetersPerSecond.Length() <= maximumSpeed,
            $"Player {player.PlayerId.Value} speed {player.VelocityMetersPerSecond.Length()} exceeds {maximumSpeed}.");
    }

    internal static void AssertInsidePracticeBounds(PlayerSnapshot player, SimulationConfiguration configuration)
    {
        double boundX = configuration.Field.EndLineXMeters + configuration.PracticeRunoffMeters + 0.5;
        double boundY = configuration.Field.SidelineYMeters + configuration.PracticeRunoffMeters + 0.5;
        Assert.True(Math.Abs(player.PositionMeters.X) <= boundX,
            $"Player {player.PlayerId.Value} X {player.PositionMeters.X} is outside practice bounds.");
        Assert.True(Math.Abs(player.PositionMeters.Y) <= boundY,
            $"Player {player.PlayerId.Value} Y {player.PositionMeters.Y} is outside practice bounds.");
    }

    internal static void AssertFinite(Vector3 value, string name)
    {
        Assert.True(float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z),
            $"{name} must be finite, found {value}.");
    }

    internal static void AssertPassReleased(PassingObservation observation)
    {
        Assert.NotNull(observation.ReleaseSnapshot);
        PassingSnapshot release = AssertPassing(observation.ReleaseSnapshot!);
        Assert.Equal(BallPhase.InFlight, release.Ball.Phase);
        Assert.Null(release.Ball.Owner);
        Assert.True(release.Ball.VelocityMetersPerSecond.Length() > 0.1f,
            "An in-flight ball must carry a release velocity.");
        Assert.Equal(PassOutcome.None, release.Diagnostics.Outcome);
        AssertEqual(observation.PassRequestedStyle, release.Diagnostics.Style, "diagnostic pass style");
        Assert.Equal(observation.PassRequestedTarget, release.Diagnostics.Target);

        PassDiagnostics diagnostics = observation.OutcomePassing?.Diagnostics ??
            AssertPassing(observation.Final).Diagnostics;
        AssertFinite(diagnostics.AimMeters, "aim");
        AssertFinite(diagnostics.ReleasePositionMeters, "release position");
        AssertFinite(diagnostics.ReleaseVelocityMetersPerSecond, "release velocity");
        AssertFinite(diagnostics.PredictedLandingMeters, "predicted landing");
        Assert.True(diagnostics.FlightSeconds > 0 && diagnostics.FlightSeconds < 20,
            $"Flight estimate {diagnostics.FlightSeconds} s is outside the field-scale range.");
        Assert.True(diagnostics.ThrowDistanceMeters > 0 && diagnostics.ThrowDistanceMeters < 150,
            $"Throw distance {diagnostics.ThrowDistanceMeters} m is outside the field-scale range.");
        Assert.True(diagnostics.ClosestApproachMeters >= 0 && diagnostics.ClosestApproachMeters < 150,
            $"Closest approach {diagnostics.ClosestApproachMeters} m is outside the field-scale range.");
        Assert.True(diagnostics.ReleaseVelocityMetersPerSecond.Length() <=
            observation.MaximumThrowMetersPerSecond + 0.5f,
            $"Release speed {diagnostics.ReleaseVelocityMetersPerSecond.Length()} exceeds the quarterback cap " +
            $"{observation.MaximumThrowMetersPerSecond}.");
    }

    internal static void AssertTerminal(PassingObservation observation)
    {
        PassingSnapshot terminal = AssertPassing(observation.Final);
        Assert.NotEqual(PassOutcome.None, terminal.Diagnostics.Outcome);
        Assert.NotNull(observation.OutcomeSnapshot);
        PassDiagnostics diagnostics = terminal.Diagnostics;

        if (observation.ReleaseSnapshot is not null)
        {
            AssertPassReleased(observation);
        }

        IReadOnlyList<SimulationEvent> events = observation.Events;
        Assert.NotEmpty(events);
        Assert.Equal(SimulationEventKind.PracticeRepEnded, events[^1].Kind);
        Assert.Equal(1, events.Count(simulationEvent => simulationEvent.Kind == SimulationEventKind.PracticeRepEnded));

        int firstPassPreparing = observation.IndexOfEvent(SimulationEventKind.PassPreparing);
        int firstPassReleased = observation.IndexOfEvent(SimulationEventKind.PassReleased);
        if (firstPassPreparing >= 0 && firstPassReleased >= 0)
        {
            Assert.True(firstPassPreparing < firstPassReleased, "PassPreparing must precede PassReleased.");
        }

        int firstOpportunity = observation.IndexOfEvent(SimulationEventKind.CatchOpportunity);
        int firstCatchCompleted = observation.IndexOfEvent(SimulationEventKind.CatchCompleted);
        int firstCatchFailed = observation.IndexOfEvent(SimulationEventKind.CatchFailed);
        if (firstOpportunity >= 0 && firstCatchCompleted >= 0)
        {
            Assert.True(firstOpportunity < firstCatchCompleted, "CatchOpportunity must precede CatchCompleted.");
        }

        if (firstOpportunity >= 0 && firstCatchFailed >= 0)
        {
            Assert.True(firstOpportunity < firstCatchFailed, "CatchOpportunity must precede CatchFailed.");
        }

        switch (diagnostics.Outcome)
        {
            case PassOutcome.Caught:
                Assert.True(firstCatchCompleted >= 0, "A caught pass must publish CatchCompleted.");
                PassingSnapshot caught = observation.OutcomePassing!;
                Assert.NotNull(caught.Ball.Owner);
                Assert.InRange(caught.Ball.Owner!.Value.Value, 3, 22);
                Assert.Contains(caught.Ball.Phase,
                    new[] { BallPhase.Possessed, BallPhase.Preparing, BallPhase.Dead });
                Assert.Equal(CatchReason.None, diagnostics.Reason);
                break;
            case PassOutcome.Dropped:
                Assert.True(firstCatchFailed >= 0, "A dropped pass must publish CatchFailed.");
                Assert.Equal(CatchReason.SkillError, diagnostics.Reason);
                Assert.Null(terminal.Ball.Owner);
                break;
            case PassOutcome.Incomplete:
            case PassOutcome.OutOfBounds:
                Assert.Null(terminal.Ball.Owner);
                break;
            case PassOutcome.MissedSnap:
                Assert.Null(terminal.Ball.Owner);
                break;
            default:
                Assert.Fail($"Unexpected terminal pass outcome {diagnostics.Outcome}.");
                break;
        }

        AssertBallInvariants(observation.Final);
        AssertPlayerFinite(Player(observation.Final, Quarterback));
    }

    internal static void AssertEqual<T>(T expected, T actual, string name) =>
        Assert.True(EqualityComparer<T>.Default.Equals(expected, actual),
            $"{name}: expected {expected} but found {actual}.");

    internal static CommandReceipt Submit(
        MatchRunner runner, MoveIntent move, BallIntent ball = default, PlayerId? player = null)
    {
        PlayerId target = player ?? Quarterback;
        long tick = runner.Snapshot.Tick.Value + 1;
        var command = new CommandEnvelope(
            ContractVersion.Current,
            runner.Metadata.MatchId,
            QuarterbackController,
            tick,
            new SimulationTick(tick),
            target,
            move,
            ball);
        CommandReceipt receipt = runner.Submit(QuarterbackController, command);
        Assert.True(receipt.IsScheduled, $"QB tick {tick} command {ball.Kind} was rejected: {receipt.Rejection}.");
        return receipt;
    }

    internal static CommandReceipt Admission(
        MatchRunner runner, MoveIntent move, BallIntent ball = default, PlayerId? player = null)
    {
        PlayerId target = player ?? Quarterback;
        long tick = runner.Snapshot.Tick.Value + 1;
        var command = new CommandEnvelope(
            ContractVersion.Current,
            runner.Metadata.MatchId,
            QuarterbackController,
            tick,
            new SimulationTick(tick),
            target,
            move,
            ball);
        return runner.Submit(QuarterbackController, command);
    }

    /// <summary>Creates a drill and delivers the snap. The runner stays owned by the caller.</summary>
    internal static PassingObservation Snap(MatchRunner runner, MoveIntent move = default, bool captureHashes = false)
    {
        var observation = new PassingObservation(runner.Snapshot) { CaptureHashes = captureHashes };
        Submit(runner, move, BallIntent.Snap);
        StepResult step = Advance(runner, observation);
        Assert.True(step.Events.Any(item => item.Kind == SimulationEventKind.SnapStarted) ||
            Passing(runner).Ball.Phase != BallPhase.Ready,
            $"Snap command was not executed: {runner.GetDiagnostics().LastExecutionRejection}.");
        int elapsed = 1;
        while (Passing(runner).Ball.Phase is BallPhase.Ready or BallPhase.Snapping &&
            elapsed < MaximumSnapTicks)
        {
            Advance(runner, observation);
            elapsed++;
        }

        Assert.Contains(Passing(runner).Ball.Phase, new[] { BallPhase.Possessed, BallPhase.Preparing });
        PassingSnapshot passing = Passing(runner);
        Assert.Equal(Quarterback, passing.Ball.Owner);
        observation.SnapTicks = elapsed;
        observation.PossessionTick = (int)runner.Snapshot.Tick.Value;
        return observation;
    }

    /// <summary>Submits a snap, optionally holds, then submits a pass and advances to a terminal outcome.</summary>
    internal static PassingObservation RunRep(
        PassingOptions options,
        BallIntent? pass = null,
        int holdTicks = 0,
        MoveIntent holdMove = default,
        MoveIntent prepareMove = default,
        Func<MatchRunner, BallIntent>? passFactory = null,
        bool catchSpam = false,
        bool captureHashes = false,
        bool verify = true)
    {
        MatchRunner runner = Create(options);
        try
        {
            AssertReady(runner.Snapshot);
            PassingObservation observation = new(runner.Snapshot)
            {
                CaptureHashes = captureHashes,
                PassRequestedStyle = pass?.Style ?? default,
                PassRequestedTarget = pass?.Receiver,
                MaximumThrowMetersPerSecond = (options.Quarterback ?? QuarterbackAttributes.Reference)
                    .MaximumThrowMetersPerSecond
            };
            PassingObservation snapObservation = Snap(runner, holdMove, captureHashes);
            observation.CopySnap(snapObservation, runner);

            for (int tick = 0; tick < holdTicks; tick++)
            {
                if (observation.Outcome != PassOutcome.None)
                {
                    break;
                }

                Advance(runner, observation, holdMove);
            }

            BallIntent? requested = passFactory?.Invoke(runner) ?? pass;
            if (requested is { } ballIntent)
            {
                observation.PassRequestedStyle = ballIntent.Style;
                observation.PassRequestedTarget = ballIntent.Receiver;
                observation.PassRequestTick = (int)runner.Snapshot.Tick.Value + 1;
                Submit(runner, prepareMove, ballIntent);
                Advance(runner, observation);
                bool passStarted = observation.HasPassStarted();
                int retries = 0;
                while (observation.Outcome == PassOutcome.None &&
                    observation.Steps.Count < MaximumRepTicks)
                {
                    BallSnapshot ball = Passing(runner).Ball;
                    if (!passStarted && ball.Phase == BallPhase.Possessed && retries >= 2)
                    {
                        Submit(runner, prepareMove, ballIntent);
                        Advance(runner, observation);
                        retries = 0;
                        passStarted = observation.HasPassStarted();
                        continue;
                    }

                    if (catchSpam && ball.Phase == BallPhase.InFlight)
                    {
                        Admission(runner, prepareMove, BallIntent.Catch);
                    }

                    bool stillHeld = ball.Phase is BallPhase.Possessed or BallPhase.Preparing;
                    Advance(runner, observation, stillHeld ? prepareMove : default);
                    passStarted = observation.HasPassStarted();
                    retries++;
                }
            }

            observation.Finish(runner.Snapshot);
            if (requested is not null)
            {
                for (int tick = 0; tick < 3 && !observation.HasEvent(SimulationEventKind.PracticeRepEnded); tick++)
                {
                    Advance(runner, observation, default);
                }

                observation.Finish(runner.Snapshot);
                if (verify)
                {
                    AssertTerminal(observation);
                }
            }

            return observation;
        }
        finally
        {
            runner.Dispose();
        }
    }

    /// <summary>Snaps and holds without a pass so route and possession behavior can be inspected.</summary>
    internal static PassingObservation RunHold(
        PassingOptions options, int holdTicks, MoveIntent move = default, bool captureHashes = false) =>
        RunRep(options, pass: null, holdTicks: holdTicks, holdMove: move, captureHashes: captureHashes);

    internal static IReadOnlyList<Vector2> Positions(PassingObservation observation, PlayerId player) =>
        observation.Steps
            .Select(step => Planar(Player(step.Snapshot, player).PositionMeters))
            .ToArray();

    internal static int MovementOnset(IReadOnlyList<Vector2> positions, float threshold = 0.25f)
    {
        if (positions.Count == 0)
        {
            return -1;
        }

        Vector2 start = positions[0];
        for (int i = 1; i < positions.Count; i++)
        {
            if (Vector2.Distance(start, positions[i]) >= threshold)
            {
                return i;
            }
        }

        return -1;
    }

    internal static double Mean(IEnumerable<double> values)
    {
        double sum = 0;
        int count = 0;
        foreach (double value in values)
        {
            sum += value;
            count++;
        }

        return count == 0 ? 0 : sum / count;
    }

    private static StepResult Advance(MatchRunner runner, PassingObservation observation, MoveIntent move = default)
    {
        if (move != default)
        {
            Submit(runner, move);
        }

        StepResult step = runner.AdvanceOneTick();
        observation.Add(step, runner);
        return step;
    }
}

/// <summary>Committed steps, phases, events and terminal facts for one practice repetition.</summary>
internal sealed class PassingObservation
{
    private readonly List<StepResult> _steps = [];
    private readonly List<string> _hashes = [];

    internal PassingObservation(MatchSnapshot initial) => Initial = initial;

    internal MatchSnapshot Initial { get; }
    internal MatchSnapshot Final { get; private set; } = null!;
    internal IReadOnlyList<StepResult> Steps => _steps;
    internal IReadOnlyList<string> Hashes => _hashes;
    internal bool CaptureHashes { get; init; }
    internal PassStyle PassRequestedStyle { get; set; }
    internal PlayerId? PassRequestedTarget { get; set; }
    internal float MaximumThrowMetersPerSecond { get; set; } = QuarterbackAttributes.Reference.MaximumThrowMetersPerSecond;
    internal int SnapTicks { get; set; }
    internal int PossessionTick { get; set; }
    internal int PassRequestTick { get; set; }
    internal int ReleaseTick { get; private set; } = -1;
    internal int OutcomeTick { get; private set; } = -1;
    internal MatchSnapshot? ReleaseSnapshot { get; private set; }
    internal MatchSnapshot? OutcomeSnapshot { get; private set; }
    internal MatchSnapshot? ReleaseQuarterbackSnapshot { get; private set; }

    internal PassingSnapshot? OutcomePassing => OutcomeSnapshot?.Passing;
    internal PassOutcome Outcome => Final.Passing?.Diagnostics.Outcome ?? PassOutcome.None;

    internal IReadOnlyList<SimulationEvent> Events =>
        _steps.SelectMany(step => step.Events).ToArray();

    internal int IndexOfEvent(SimulationEventKind kind)
    {
        int index = 0;
        foreach (StepResult step in _steps)
        {
            foreach (SimulationEvent simulationEvent in step.Events)
            {
                if (simulationEvent.Kind == kind)
                {
                    return index;
                }

                index++;
            }
        }

        return -1;
    }

    internal bool HasEvent(SimulationEventKind kind) => IndexOfEvent(kind) >= 0;

    internal bool HasPassStarted() =>
        HasEvent(SimulationEventKind.PassPreparing) ||
        HasEvent(SimulationEventKind.PassReleased) ||
        Final.Passing?.Ball.Phase is BallPhase.InFlight or BallPhase.Loose or BallPhase.Grounded or BallPhase.Dead;

    internal void Add(StepResult step, MatchRunner runner)
    {
        _steps.Add(step);
        Final = step.Snapshot;
        if (CaptureHashes)
        {
            _hashes.Add(runner.ComputeStateHash());
        }

        if (step.Snapshot.Passing is not { } passing)
        {
            return;
        }

        if (ReleaseTick < 0 && passing.Ball.Phase == BallPhase.InFlight)
        {
            ReleaseTick = (int)step.Snapshot.Tick.Value;
            ReleaseSnapshot = step.Snapshot;
            ReleaseQuarterbackSnapshot = step.Snapshot;
        }

        if (OutcomeTick < 0 && passing.Diagnostics.Outcome != PassOutcome.None)
        {
            OutcomeTick = (int)step.Snapshot.Tick.Value;
            OutcomeSnapshot = step.Snapshot;
        }
    }

    internal void CopySnap(PassingObservation snap, MatchRunner runner)
    {
        SnapTicks = snap.SnapTicks;
        PossessionTick = snap.PossessionTick;
        foreach (StepResult step in snap.Steps)
        {
            _steps.Add(step);
        }

        if (CaptureHashes)
        {
            foreach (string hash in snap.Hashes)
            {
                _hashes.Add(hash);
            }
        }

        if (ReleaseTick < 0 && snap.ReleaseTick >= 0)
        {
            ReleaseTick = snap.ReleaseTick;
            ReleaseSnapshot = snap.ReleaseSnapshot;
            ReleaseQuarterbackSnapshot = snap.ReleaseQuarterbackSnapshot;
        }

        if (snap.OutcomeTick >= 0)
        {
            OutcomeTick = snap.OutcomeTick;
            OutcomeSnapshot = snap.OutcomeSnapshot;
        }

        Final = runner.Snapshot;
    }

    internal void Finish(MatchSnapshot final) => Final = final;
}

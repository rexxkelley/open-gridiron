// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Passing;
using Xunit;
using Xunit.Abstractions;

namespace OpenGridiron.Tests.ContactScenarios;

/// <summary>
/// Shared independent-contact scenarios. The suite owns frozen record fixtures, policy ordering proofs and
/// observations only. The single <see cref="ContactDrillAdapter"/> entry point is the one place the M3-10
/// integration owner reconnects the public drill runtime.
/// </summary>
internal static class ContactScenario
{
    internal const string PendingRuntime = "pending integrated runtime";
    internal const int TickRateHz = 60;
    internal const float StepSeconds = 1f / TickRateHz;
    internal const int MaximumRepTicks = 1_500;
    internal const int CalibrationBatchSize = 20;
    internal const int BenchmarkRepetitions = 120;
    internal const float MaximumPlanarSpeedMetersPerSecond = 12f;
    internal const float MaximumTickDisplacementMeters = 0.5f;

    internal static readonly MatchId Match = new(1);
    internal static readonly PlayerId Carrier = new(1);
    internal static readonly PlayerId PrimaryDefender = new(2);
    internal static readonly PlayerId SecondDefender = new(3);
    internal static readonly PlayerId Blocker = new(4);

    internal static bool RuntimeAvailable => ContactDrillAdapter.IsAvailable;

    /// <summary>Fixture profiles per drill kind. Profiles are frozen M3 vocabulary, not tuning.</summary>
    internal static ContactFixture Fixture(ContactDrillKind kind) => kind switch
    {
        ContactDrillKind.OpenFieldTackle => new ContactFixture(
            "open-field tackle", kind, ContactProfiles.RunningBack, ContactProfiles.Linebacker,
            ContactProfiles.OffensiveLineman),
        ContactDrillKind.LineBattle => new ContactFixture(
            "line battle", kind, ContactProfiles.Quarterback, ContactProfiles.DefensiveLineman,
            ContactProfiles.OffensiveLineman),
        ContactDrillKind.ContestedPassing => new ContactFixture(
            "contested passing", kind, ContactProfiles.WideReceiver, ContactProfiles.Linebacker,
            ContactProfiles.OffensiveLineman),
        ContactDrillKind.CarrierContact => new ContactFixture(
            "carrier contact", kind, ContactProfiles.RunningBack, ContactProfiles.Linebacker,
            ContactProfiles.OffensiveLineman),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown contact drill kind.")
    };

    internal static ContactOptions Options(
        ContactDrillKind drill = ContactDrillKind.OpenFieldTackle,
        ulong seed = 42,
        int defenders = 1,
        int blockers = 0,
        float approachAngleDegrees = 0,
        float carrierStartSpeedFactor = 1,
        ContactAttributes? carrier = null,
        ContactAttributes? defender = null,
        ContactAttributes? blocker = null,
        ContactAttributes? receiver = null,
        CatchAttributes? catching = null)
    {
        ContactFixture fixture = Fixture(drill);
        var options = new ContactOptions(
            drill,
            seed,
            defenders,
            blockers,
            carrier ?? fixture.Carrier,
            defender ?? fixture.Defender,
            blocker ?? fixture.Blocker,
            approachAngleDegrees,
            carrierStartSpeedFactor,
            receiver,
            catching);
        options.Validate();
        return options;
    }

    internal static ReplayMetadata Metadata(ulong seed = 42) => new(
        ContractVersion.Current,
        Match,
        SimulationConfiguration.Default,
        new string('a', 64),
        MatchRunner.RulesId,
        MatchRunner.LocomotionBackendId,
        "m3-contact-test-build",
        "m3-contact-test-environment",
        MatchRunner.RandomAlgorithmId,
        new DeterministicSeeds(seed, seed + 1, seed + 2));

    internal static ulong CalibrationSeed(ulong baseSeed, int cellIndex, int sampleIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(cellIndex);
        ArgumentOutOfRangeException.ThrowIfNegative(sampleIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(sampleIndex, CalibrationBatchSize);
        return baseSeed + (ulong)((cellIndex * 100) + sampleIndex);
    }

    internal static ulong[] CalibrationSeeds(ulong baseSeed, int cellIndex) =>
        Enumerable.Range(0, CalibrationBatchSize).Select(sample => CalibrationSeed(baseSeed, cellIndex, sample)).ToArray();

    internal static ContactBody Body(
        int playerId,
        ContactAttributes attributes,
        Vector3 positionMeters,
        Vector3 velocityMetersPerSecond,
        ContactStatus status = ContactStatus.Open,
        float balance = 1f,
        float massKilograms = 92f,
        float groundTraction = 1f,
        float heightMeters = 1.85f,
        double headingRadians = 0d)
    {
        ArgumentNullException.ThrowIfNull(attributes);
        attributes.Validate();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(playerId);
        if (!float.IsFinite(massKilograms) || massKilograms <= 0 ||
            !float.IsFinite(groundTraction) || groundTraction <= 0 ||
            !float.IsFinite(heightMeters) || heightMeters <= 0 ||
            !float.IsFinite(balance) || balance is < 0 or > 1 ||
            !float.IsFinite(positionMeters.X) || !float.IsFinite(positionMeters.Y) ||
            !float.IsFinite(positionMeters.Z) || !float.IsFinite(velocityMetersPerSecond.X) ||
            !float.IsFinite(velocityMetersPerSecond.Y) || !float.IsFinite(velocityMetersPerSecond.Z) ||
            !double.IsFinite(headingRadians))
        {
            throw new ArgumentOutOfRangeException(nameof(massKilograms), "Contact fixture values must be finite and bounded.");
        }

        return new ContactBody(
            playerId - 1,
            new PlayerId(playerId),
            positionMeters,
            velocityMetersPerSecond,
            headingRadians,
            massKilograms,
            attributes.CollisionRadiusMeters,
            groundTraction,
            heightMeters,
            attributes,
            status,
            balance);
    }

    internal static ContactBody Body(
        PlayerId player,
        ContactAttributes attributes,
        Vector3 positionMeters,
        Vector3 velocityMetersPerSecond,
        ContactStatus status = ContactStatus.Open,
        float balance = 1f,
        float massKilograms = 92f,
        float groundTraction = 1f,
        float heightMeters = 1.85f,
        double headingRadians = 0d) =>
        Body(player.Value, attributes, positionMeters, velocityMetersPerSecond, status, balance,
            massKilograms, groundTraction, heightMeters, headingRadians);

    /// <summary>A deliberately unsorted manifold whose normal points from the first body toward the second.</summary>
    internal static ContactManifold Manifold(
        in ContactBody first,
        in ContactBody second,
        float fraction,
        float overlapMeters = 0.02f,
        float closingSpeedMetersPerSecond = 2f)
    {
        if (!float.IsFinite(fraction) || fraction is < 0 or > 1 ||
            !float.IsFinite(overlapMeters) || overlapMeters < 0 ||
            !float.IsFinite(closingSpeedMetersPerSecond) || closingSpeedMetersPerSecond < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(fraction), "Manifold fixture values must be finite and bounded.");
        }

        Vector2 normal = Planar(second.PositionMeters - first.PositionMeters);
        normal = normal.LengthSquared() <= 1e-8f ? Vector2.UnitX : Vector2.Normalize(normal);
        return new ContactManifold(first.Slot, second.Slot, fraction, normal, overlapMeters, closingSpeedMetersPerSecond);
    }

    internal static ContactManifold Manifold(
        int firstSlot, int secondSlot, float fraction, Vector2 normal, float overlapMeters = 0.02f,
        float closingSpeedMetersPerSecond = 2f) =>
        new(firstSlot, secondSlot, fraction, normal, overlapMeters, closingSpeedMetersPerSecond);

    /// <summary>Documented manifold order: fraction, then first slot, then second slot.</summary>
    internal static int CompareManifolds(ContactManifold left, ContactManifold right)
    {
        int result = left.Fraction.CompareTo(right.Fraction);
        if (result != 0)
        {
            return result;
        }

        result = left.FirstSlot.CompareTo(right.FirstSlot);
        return result != 0 ? result : left.SecondSlot.CompareTo(right.SecondSlot);
    }

    internal static ContactManifold[] CanonicalManifolds(IEnumerable<ContactManifold> manifolds)
    {
        ArgumentNullException.ThrowIfNull(manifolds);
        ContactManifold[] ordered = manifolds.ToArray();
        Array.Sort(ordered, CompareManifolds);
        return ordered;
    }

    /// <summary>Documented contest order: fraction, then catch distance, then player ID. Slot is not a key.</summary>
    internal static int CompareCatchCandidates(CatchCandidate left, CatchCandidate right)
    {
        int result = left.Opportunity.Fraction.CompareTo(right.Opportunity.Fraction);
        if (result != 0)
        {
            return result;
        }

        result = left.Opportunity.Distance.CompareTo(right.Opportunity.Distance);
        return result != 0 ? result : left.Player.Value.CompareTo(right.Player.Value);
    }

    internal static CatchCandidate[] CanonicalCatchCandidates(IEnumerable<CatchCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        CatchCandidate[] ordered = candidates.ToArray();
        Array.Sort(ordered, CompareCatchCandidates);
        return ordered;
    }

    internal static CatchCandidate CatchCandidate(
        int slot, int playerId, float fraction, float distance, bool defender = false,
        float quality = 0.5f, CatchKind kind = CatchKind.Running)
    {
        var opportunity = new CatchOpportunity(true, fraction, quality, kind, CatchReason.None, distance);
        return new CatchCandidate(slot, new PlayerId(playerId), opportunity, defender);
    }

    /// <summary>Documented loose-ball order: sweep fraction, then player ID. Slot is not a key.</summary>
    internal static int CompareRecoveryCandidates(RecoveryCandidate left, RecoveryCandidate right)
    {
        int result = left.Fraction.CompareTo(right.Fraction);
        return result != 0 ? result : left.Player.Value.CompareTo(right.Player.Value);
    }

    internal static RecoveryCandidate[] CanonicalRecoveryCandidates(IEnumerable<RecoveryCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        RecoveryCandidate[] ordered = candidates.ToArray();
        Array.Sort(ordered, CompareRecoveryCandidates);
        return ordered;
    }

    internal static RecoveryCandidate RecoveryCandidate(
        int slot, int playerId, float fraction, float reachMeters = 0.9f,
        ContactStatus status = ContactStatus.Open, float balance = 1f) =>
        new(slot, new PlayerId(playerId), fraction, reachMeters, status, balance);

    /// <summary>
    /// Independent reference sweep for fixture audits. It implements the documented conservative-advancement
    /// primitive over planar discs; production detection remains M3-02's responsibility.
    /// </summary>
    internal static float ReferenceSweptFraction(
        in ContactBody first, in ContactBody second, float stepSeconds = StepSeconds)
    {
        if (!float.IsFinite(stepSeconds) || stepSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(stepSeconds));
        }

        Vector2 position = Planar(second.PositionMeters - first.PositionMeters);
        Vector2 travel = Planar(second.VelocityMetersPerSecond - first.VelocityMetersPerSecond) * stepSeconds;
        float radius = first.CollisionRadiusMeters + second.CollisionRadiusMeters;
        float constant = position.LengthSquared() - (radius * radius);
        if (constant <= 0)
        {
            return 0f;
        }

        float quadratic = travel.LengthSquared();
        if (quadratic <= 1e-12f)
        {
            return float.NaN;
        }

        float linear = 2f * Vector2.Dot(position, travel);
        float discriminant = (linear * linear) - (4f * quadratic * constant);
        if (discriminant < 0)
        {
            return float.NaN;
        }

        float fraction = (-linear - MathF.Sqrt(discriminant)) / (2f * quadratic);
        return fraction is >= 0 and <= 1 ? fraction : float.NaN;
    }

    internal static ReferenceImpulse ReferenceInelasticImpulse(
        in ContactBody first, in ContactBody second, in ContactManifold manifold, float restitution = 0.05f)
    {
        if (!float.IsFinite(restitution) || restitution is < 0 or > 0.3f)
        {
            throw new ArgumentOutOfRangeException(nameof(restitution));
        }

        Vector3 normal = new(manifold.Normal, 0f);
        Vector3 relative = second.VelocityMetersPerSecond - first.VelocityMetersPerSecond;
        float normalSpeed = Vector3.Dot(relative, normal);
        float energyBefore = PlanarKineticEnergy(first) + PlanarKineticEnergy(second);
        if (normalSpeed >= 0)
        {
            return new ReferenceImpulse(first.VelocityMetersPerSecond, second.VelocityMetersPerSecond,
                energyBefore, energyBefore);
        }

        float inverseFirst = 1f / first.MassKilograms;
        float inverseSecond = 1f / second.MassKilograms;
        float impulse = -(1f + restitution) * normalSpeed / (inverseFirst + inverseSecond);
        Vector3 firstVelocity = first.VelocityMetersPerSecond - (normal * (impulse * inverseFirst));
        Vector3 secondVelocity = second.VelocityMetersPerSecond + (normal * (impulse * inverseSecond));
        float energyAfter = PlanarKineticEnergy(firstVelocity, first.MassKilograms) +
            PlanarKineticEnergy(secondVelocity, second.MassKilograms);
        return new ReferenceImpulse(firstVelocity, secondVelocity, energyBefore, energyAfter);
    }

    internal static float PlanarKineticEnergy(in ContactBody body) =>
        PlanarKineticEnergy(body.VelocityMetersPerSecond, body.MassKilograms);

    internal static float PlanarKineticEnergy(Vector3 velocity, float mass)
    {
        var planar = new Vector2(velocity.X, velocity.Y);
        return 0.5f * mass * planar.LengthSquared();
    }

    /// <summary>Bodies in a straight overlapping chain; adjacent pairs overlap, second neighbours do not.</summary>
    internal static ContactBody[] ChainBodies(int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 22);
        var bodies = new ContactBody[count];
        for (int i = 0; i < count; i++)
        {
            ContactAttributes attributes = (i % 3) switch
            {
                0 => ContactProfiles.RunningBack,
                1 => ContactProfiles.Linebacker,
                _ => ContactProfiles.WideReceiver
            };
            bodies[i] = Body(i + 1, attributes, new Vector3(i * 0.45f, 0f, 0f), Vector3.Zero);
        }

        return bodies;
    }

    /// <summary>Twenty-two bodies in a five-column pile with many deliberate overlaps.</summary>
    internal static ContactBody[] DensePile(int count = 22)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 22);
        var bodies = new ContactBody[count];
        for (int i = 0; i < count; i++)
        {
            int column = i % 5;
            int row = i / 5;
            ContactAttributes attributes = (i % 5) switch
            {
                0 => ContactProfiles.OffensiveLineman,
                1 => ContactProfiles.DefensiveLineman,
                2 => ContactProfiles.Linebacker,
                3 => ContactProfiles.RunningBack,
                _ => ContactProfiles.WideReceiver
            };
            bodies[i] = Body(
                i + 1,
                attributes,
                new Vector3((column - 2) * 0.55f, (row - 2) * 0.55f, 0f),
                Vector3.Zero);
        }

        return bodies;
    }

    internal static Vector2 Planar(Vector3 value) => new(value.X, value.Y);

    internal static float PlanarDistance(Vector3 left, Vector3 right) =>
        Vector2.Distance(Planar(left), Planar(right));

    internal static Vector3 PlanarVelocity(float x, float y = 0f) => new(x, y, 0f);

    internal static void AssertFinite(Vector3 value, string name) =>
        Assert.True(float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z),
            $"{name} must be finite, found {value}.");

    internal static void AssertInsidePracticeBounds(PlayerSnapshot player)
    {
        SimulationConfiguration configuration = SimulationConfiguration.Default;
        // The contact drill runs with the default practice runoff; the plain Default keeps zero for old data.
        double boundX = configuration.Field.EndLineXMeters + SimulationConfiguration.DefaultPracticeRunoffMeters + 0.5;
        double boundY = configuration.Field.SidelineYMeters + SimulationConfiguration.DefaultPracticeRunoffMeters + 0.5;
        Assert.True(Math.Abs(player.PositionMeters.X) <= boundX,
            $"Player {player.PlayerId.Value} X {player.PositionMeters.X} is outside practice bounds.");
        Assert.True(Math.Abs(player.PositionMeters.Y) <= boundY,
            $"Player {player.PlayerId.Value} Y {player.PositionMeters.Y} is outside practice bounds.");
    }

    internal static void SubmitMove(MatchRunner runner, PlayerId player, MoveIntent intent)
    {
        ArgumentNullException.ThrowIfNull(runner);
        long tick = runner.Snapshot.Tick.Value + 1;
        var controller = new ControllerId(player.Value);
        var command = new CommandEnvelope(
            ContractVersion.Current,
            runner.Metadata.MatchId,
            controller,
            tick,
            new SimulationTick(tick),
            player,
            intent);
        CommandReceipt receipt = runner.Submit(controller, command);
        Assert.True(receipt.IsScheduled, $"Movement input for player {player.Value} was rejected: {receipt.Rejection}.");
    }

    internal static MoveIntent CycleIntent(long tick, int playerIndex)
    {
        int phase = (int)((tick / 45 + playerIndex) % 4);
        return phase switch
        {
            0 => new MoveIntent(1f, 0f, false, false),
            1 => new MoveIntent(0f, 1f, false, false),
            2 => new MoveIntent(-1f, 0f, false, false),
            _ => new MoveIntent(0f, -1f, false, false)
        };
    }

    /// <summary>Runs one headless contact repetition through the reconnected drill adapter.</summary>
    internal static ContactObservation RunRep(
        ContactOptions options, int maximumTicks = MaximumRepTicks, bool captureHashes = false,
        bool requireTerminal = true)
    {
        ArgumentNullException.ThrowIfNull(options);
        using MatchRunner runner = ContactDrillAdapter.Create(options);
        var observation = new ContactObservation(options, runner.Snapshot) { CaptureHashes = captureHashes };
        while (!observation.Ended && observation.Ticks < maximumTicks)
        {
            StepResult step = runner.AdvanceOneTick();
            observation.Add(step, runner);
        }

        observation.Finish(runner.Snapshot);
        if (requireTerminal)
        {
            Assert.True(observation.Ended,
                $"Contact rep {options.Drill} seed {options.Seed} did not end within {maximumTicks} ticks.");
        }

        return observation;
    }

    internal static bool ReportPendingRuntime(ITestOutputHelper output, string area)
    {
        if (ContactDrillAdapter.IsAvailable)
        {
            return false;
        }

        output.WriteLine($"{area}: {PendingRuntime} (ContactDrill.Create is not present in this build).");
        return true;
    }
}

/// <summary>Frozen per-drill profile bundle used to author independent fixtures.</summary>
internal readonly record struct ContactFixture(
    string Name, ContactDrillKind Drill, ContactAttributes Carrier, ContactAttributes Defender, ContactAttributes Blocker);

/// <summary>Velocities and planar kinetic energy from the independent inelastic-impulse policy audit.</summary>
internal readonly record struct ReferenceImpulse(
    Vector3 FirstVelocityMetersPerSecond,
    Vector3 SecondVelocityMetersPerSecond,
    float KineticEnergyBefore,
    float KineticEnergyAfter);

/// <summary>Committed observations for one headless contact repetition.</summary>
internal sealed class ContactObservation
{
    private const float DisplacementToleranceMeters = 1e-4f;

    private readonly List<SimulationEvent> _events = [];
    private readonly List<string> _hashes = [];
    private readonly Dictionary<(int Blocker, int Defender), long> _engagementStarts = [];
    private readonly List<long> _engagementDurations = [];
    private readonly Dictionary<PlayerId, Vector3> _previousPositions = [];

    internal ContactObservation(ContactOptions options, MatchSnapshot initial)
    {
        Options = options;
        Initial = initial;
        Final = initial;
        StartTick = initial.Tick.Value;
        foreach (PlayerSnapshot player in initial.Players)
        {
            _previousPositions[player.PlayerId] = player.PositionMeters;
        }
    }

    internal ContactOptions Options { get; }
    internal MatchSnapshot Initial { get; }
    internal MatchSnapshot Final { get; private set; }
    internal long StartTick { get; }
    internal int Ticks { get; private set; }
    internal bool Ended { get; private set; }
    internal int EndTick { get; private set; } = -1;
    internal bool CaptureHashes { get; init; }
    internal IReadOnlyList<SimulationEvent> Events => _events;
    internal IReadOnlyList<string> Hashes => _hashes;

    internal void Add(StepResult step, MatchRunner runner)
    {
        ArgumentNullException.ThrowIfNull(step);
        ArgumentNullException.ThrowIfNull(runner);
        AssertSnapshot(step.Snapshot);
        AssertDisplacements(step.Snapshot);
        AssertEventExclusivity(step.Events);
        TrackEngagements(step.Snapshot);
        _events.AddRange(step.Events);
        if (CaptureHashes)
        {
            _hashes.Add(runner.ComputeStateHash());
        }

        foreach (PlayerSnapshot player in step.Snapshot.Players)
        {
            _previousPositions[player.PlayerId] = player.PositionMeters;
        }

        Ticks++;
        Final = step.Snapshot;
        if (!Ended && (step.Events.Any(item => item.Kind == SimulationEventKind.PracticeRepEnded) ||
            step.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended))
        {
            Ended = true;
            EndTick = (int)step.Snapshot.Tick.Value;
            // Once a rep reports terminal it must also have published exactly one rep-end fact; a missing
            // event means the whistle was lost and replay verification would reject the tape.
            Assert.Equal(1, _events.Count(item => item.Kind == SimulationEventKind.PracticeRepEnded));
        }
    }

    internal void Finish(MatchSnapshot final)
    {
        ArgumentNullException.ThrowIfNull(final);
        Final = final;
        CloseOpenEngagements(final.Tick.Value);
    }

    internal ContactRepSummary Summary()
    {
        ContactDiagnostics? diagnostics = Final.Contact?.Diagnostics;
        ContestOutcome contestOutcome = diagnostics?.LastContestOutcome ?? ContestOutcome.None;
        return new ContactRepSummary(
            Ticks,
            Ended,
            CountEvent(SimulationEventKind.TackleAttempted),
            CountEvent(SimulationEventKind.CarrierDowned),
            CountEvent(SimulationEventKind.TackleBroken),
            _engagementDurations.Count,
            _engagementDurations.Sum(),
            CountEvent(SimulationEventKind.BlockShed),
            contestOutcome,
            CountEvent(SimulationEventKind.FumbleForced),
            CountEvent(SimulationEventKind.BallRecovered));
    }

    internal int CountEvent(SimulationEventKind kind) => _events.Count(item => item.Kind == kind);

    private void AssertSnapshot(MatchSnapshot snapshot)
    {
        Assert.True(snapshot.Tick.Value > StartTick, "Observed contact steps must advance the committed tick.");
        foreach (PlayerSnapshot player in snapshot.Players)
        {
            ContactScenario.AssertFinite(player.PositionMeters, $"player {player.PlayerId.Value} position");
            ContactScenario.AssertFinite(player.VelocityMetersPerSecond, $"player {player.PlayerId.Value} velocity");
            Assert.True(double.IsFinite(player.HeadingRadians), "Heading must stay finite.");
            Assert.InRange(player.HeadingRadians, -Math.PI, Math.PI);
            float speed = ContactScenario.Planar(player.VelocityMetersPerSecond).Length();
            Assert.True(speed <= ContactScenario.MaximumPlanarSpeedMetersPerSecond + 1e-3f,
                $"Player {player.PlayerId.Value} speed {speed} exceeds the field-scale cap.");
            ContactScenario.AssertInsidePracticeBounds(player);
        }

        ContactSnapshot contact = Assert.IsType<ContactSnapshot>(snapshot.Contact);
        (int Blocker, int Defender) pair = (0, 0);
        foreach (EngagementSnapshot engagement in contact.Engagements)
        {
            Assert.True(engagement.StartedTick.Value <= snapshot.Tick.Value,
                "An engagement cannot start after the committed tick.");
            (int, int) next = (engagement.Blocker.Value, engagement.Defender.Value);
            Assert.True(next.CompareTo(pair) > 0,
                "Engagements must be unique and ordered by blocker then defender.");
            pair = next;
        }

        foreach (PlayerContactSnapshot player in contact.Players)
        {
            Assert.True(Enum.IsDefined(player.Status), "Contact status must be defined.");
            Assert.InRange(player.Balance, 0f, 1f);
            if (player.Status == ContactStatus.Downed)
            {
                Assert.Equal(ContactRepState.Ended, contact.Diagnostics?.RepState);
            }
        }

        if (contact.Diagnostics is { } diagnostics)
        {
            Assert.True(float.IsFinite(diagnostics.LastClosingSpeedMetersPerSecond) &&
                diagnostics.LastClosingSpeedMetersPerSecond >= 0);
        }

        if (snapshot.Passing is { } passing)
        {
            ContactScenario.AssertFinite(passing.Ball.PositionMeters, "ball position");
            ContactScenario.AssertFinite(passing.Ball.VelocityMetersPerSecond, "ball velocity");
            bool owned = passing.Ball.Phase is BallPhase.Possessed or BallPhase.Preparing;
            Assert.Equal(owned, passing.Ball.Owner is not null);
            if (passing.Ball.Owner is { } owner)
            {
                Assert.Contains(snapshot.Players, player => player.PlayerId == owner);
            }
        }
    }

    private void AssertDisplacements(MatchSnapshot snapshot)
    {
        foreach (PlayerSnapshot player in snapshot.Players)
        {
            if (!_previousPositions.TryGetValue(player.PlayerId, out Vector3 previous))
            {
                continue;
            }

            float displacement = ContactScenario.PlanarDistance(previous, player.PositionMeters);
            Assert.True(displacement <= ContactScenario.MaximumTickDisplacementMeters + DisplacementToleranceMeters,
                $"Player {player.PlayerId.Value} moved {displacement} m in one tick, beyond the bounded contact budget.");
        }
    }

    private static void AssertEventExclusivity(IReadOnlyList<SimulationEvent> events)
    {
        Assert.True(events.Count(item => item.Kind == SimulationEventKind.CarrierDowned) <= 1,
            "A carrier can be downed at most once per tick.");
        Assert.True(events.Count(item => item.Kind == SimulationEventKind.PossessionAcquired) <= 1,
            "At most one possession transition may commit per tick.");
        Assert.True(events.Count(item => item.Kind == SimulationEventKind.BallRecovered) <= 1,
            "At most one loose-ball recovery may commit per tick.");
        Assert.True(events.Count(item => item.Kind == SimulationEventKind.Interception) <= 1,
            "At most one interception may commit per tick.");
        Assert.True(events.Count(item => item.Kind == SimulationEventKind.PracticeRepEnded) <= 1,
            "A repetition ends once.");
    }

    private void TrackEngagements(MatchSnapshot snapshot)
    {
        if (snapshot.Contact is not { } contact)
        {
            return;
        }

        var active = new HashSet<(int, int)>();
        foreach (EngagementSnapshot engagement in contact.Engagements)
        {
            active.Add((engagement.Blocker.Value, engagement.Defender.Value));
        }

        var closed = new List<(int, int)>();
        foreach ((int Blocker, int Defender) pair in _engagementStarts.Keys)
        {
            if (!active.Contains(pair))
            {
                closed.Add(pair);
            }
        }

        foreach ((int, int) pair in closed)
        {
            _engagementDurations.Add(snapshot.Tick.Value - _engagementStarts[pair]);
            _engagementStarts.Remove(pair);
        }

        foreach ((int, int) pair in active)
        {
            _engagementStarts.TryAdd(pair, snapshot.Tick.Value);
        }
    }

    private void CloseOpenEngagements(long tick)
    {
        foreach (((int, int) pair, long start) in _engagementStarts)
        {
            _engagementDurations.Add(Math.Max(0, tick - start));
        }

        _engagementStarts.Clear();
    }
}

/// <summary>Per-repetition aggregate used by calibration and benchmark tables.</summary>
internal readonly record struct ContactRepSummary(
    int Ticks,
    bool Ended,
    int TackleAttempts,
    int CarrierDowns,
    int BrokenTackles,
    int EngagementCount,
    long EngagementDurationTicks,
    int Sheds,
    ContestOutcome ContestOutcome,
    int Fumbles,
    int Recoveries)
{
    internal bool Tackled => CarrierDowns > 0;
    internal bool BrokeTackle => BrokenTackles > 0;
    internal bool ContestResolved => ContestOutcome != ContestOutcome.None;
    internal bool ContestWon => ContestOutcome is ContestOutcome.ContestedCatch or ContestOutcome.UncontestedCatch;
    internal bool Intercepted => ContestOutcome == ContestOutcome.Interception;
    internal double MeanEngagementTicks => EngagementCount == 0 ? 0 : EngagementDurationTicks / (double)EngagementCount;
}

/// <summary>
/// The single integration seam for M3-10. M3-02 through M3-06 do not own the drill; while
/// <c>OpenGridiron.Simulation.Contact.ContactDrill</c> is absent every dependent observation reports
/// <c>pending integrated runtime</c>. Once the public drill lands at the documented name and
/// <c>Create(ContactOptions?)</c> signature this adapter activates without test changes.
/// </summary>
internal static class ContactDrillAdapter
{
    internal const string DrillTypeName = "OpenGridiron.Simulation.Contact.ContactDrill";
    private const string CreateMethodName = "Create";

    private static readonly Lazy<MethodInfo?> CreateMethod = new(ResolveCreate);
    private static readonly Lazy<Type?> DrillType = new(ResolveType);

    internal static bool IsAvailable => CreateMethod.Value is not null;
    internal static bool TypePresent => DrillType.Value is not null;

    internal static MatchRunner Create(ContactOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        MethodInfo method = CreateMethod.Value ?? throw new InvalidOperationException(
            $"The integrated contact runtime is not available; expected {DrillTypeName}.Create(ContactOptions?).");
        object? result;
        try
        {
            result = method.Invoke(null, [options]);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
            throw;
        }

        return result as MatchRunner ?? throw new InvalidOperationException(
            $"{DrillTypeName}.Create must return {nameof(MatchRunner)}.");
    }

    private static Type? ResolveType() => typeof(MatchRunner).Assembly.GetType(DrillTypeName, throwOnError: false);

    private static MethodInfo? ResolveCreate()
    {
        Type? type = DrillType.Value;
        return type?.GetMethod(
            CreateMethodName,
            BindingFlags.Public | BindingFlags.Static,
            binder: null,
            types: [typeof(ContactOptions)],
            modifiers: null);
    }
}

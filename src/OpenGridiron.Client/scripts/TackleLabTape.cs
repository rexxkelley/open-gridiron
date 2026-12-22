// SPDX-License-Identifier: GPL-3.0-only

using System.Numerics;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Contact;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;

namespace OpenGridiron.Client;

/// <summary>What the committed facts say happened to a scripted tackle attempt.</summary>
internal enum TackleLabResult { Down, Broken, Missed, Glancing, Stumbled }

/// <summary>Another defender who reaches the carrier <see cref="DelaySeconds"/> after the first attempt.</summary>
internal sealed record TackleLabHelper(float BearingDegrees, float DelaySeconds, float SpeedMetersPerSecond = 6f,
    string Role = "LB", bool Attempts = true);

/// <summary>
/// One repeatable tackle for the lab. Bearing is where the tackler stands around the carrier at contact: 0 dead ahead,
/// +90 on the carrier's left, 180 directly behind. Defaults follow the medians measured over 600 AI plays: attempts
/// commit 1.1 m apart and two thirds of them down the carrier on the same tick.
/// </summary>
internal sealed record TackleScenario(string Name, float CarrierSpeed, float DefenderSpeed, float BearingDegrees)
{
    public float Separation { get; init; } = 1.1f;
    public TackleLabResult Result { get; init; } = TackleLabResult.Down;

    /// <summary>Ticks the committed wrap holds before the result. Zero resolves on the attempt tick.</summary>
    public int WrapTicks { get; init; }

    public string CarrierRole { get; init; } = "RB";
    public string DefenderRole { get; init; } = "LB";
    public float CarrierHeight { get; init; } = 1.80f;
    public float DefenderHeight { get; init; } = 1.88f;
    public float CarrierMass { get; init; } = 98f;
    public float DefenderMass { get; init; } = 108f;
    public float CarrierStrength { get; init; } = 0.72f;
    public float DefenderStrength { get; init; } = 0.80f;
    public float CarrierBalance { get; init; } = 1f;
    public bool LeftArm { get; init; }

    /// <summary>Technique and height to look at; null leaves the choice to the game.</summary>
    public TackleFamily? Family { get; init; }
    public ContactHeight? Height { get; init; }

    /// <summary>A cut this many degrees, <see cref="CutSeconds"/> before contact.</summary>
    public float CutDegrees { get; init; }
    public float CutSeconds { get; init; } = 0.25f;
    public float FieldY { get; init; }
    public ContactActionKind CarrierMove { get; init; }
    public IReadOnlyList<TackleLabHelper> Helpers { get; init; } = [];
    public ulong Seed { get; init; } = 1;

    public static readonly TackleScenario[] Library =
    [
        new("head-on-wrap", 5.5f, 5.5f, 8),
        new("head-on-drive", 7.8f, 7.6f, -6) { Separation = 1.3f },
        new("goal-line", 2.2f, 2.0f, 5) { Separation = 0.78f, WrapTicks = 36, CarrierMass = 104, DefenderMass = 112 },
        new("small-on-big", 6.2f, 6.6f, 30)
        {
            WrapTicks = 22, DefenderRole = "CB", DefenderHeight = 1.78f, DefenderMass = 85, DefenderStrength = 0.6f,
            CarrierMass = 114, CarrierHeight = 1.88f, CarrierRole = "FB", CarrierStrength = 0.88f
        },
        new("big-on-small", 4.5f, 6.4f, -20)
        {
            DefenderRole = "DE", DefenderHeight = 1.95f, DefenderMass = 124, DefenderStrength = 0.9f, CarrierRole = "WR",
            CarrierMass = 82, CarrierHeight = 1.78f, CarrierStrength = 0.55f
        },
        new("left-side", 6.5f, 6.8f, 88),
        new("right-side", 6.5f, 6.8f, -88),
        new("rear-pursuit", 6.8f, 9.0f, 168) { Separation = 1.42f, WrapTicks = 12 },
        new("dive", 7.4f, 9.2f, 140) { Separation = 1.5f, Family = TackleFamily.Dive },
        new("dive-miss", 7.6f, 9.0f, 125) { Separation = 1.5f, Result = TackleLabResult.Missed, Family = TackleFamily.Dive },
        new("shoestring", 8.2f, 9.4f, 172) { Separation = 1.55f, Result = TackleLabResult.Stumbled, Family = TackleFamily.Shoestring },
        new("broken-arm", 7.2f, 6.0f, -62) { Separation = 1.0f, Result = TackleLabResult.Broken },
        new("broken-wrap", 6.4f, 6.0f, 25) { Separation = 0.8f, WrapTicks = 24, Result = TackleLabResult.Broken },
        new("shoulder", 6.6f, 6.8f, 60) { Separation = 0.75f, Result = TackleLabResult.Glancing },
        new("fall-forward", 7.4f, 3.4f, 28)
        {
            Separation = 0.8f, WrapTicks = 14, CarrierMass = 112, CarrierRole = "FB", DefenderMass = 92, DefenderRole = "S"
        },
        new("driven-back", 3.0f, 7.6f, -5) { Separation = 0.95f, DefenderMass = 118, CarrierMass = 90 },
        new("gang-two", 5.8f, 5.6f, 15) { WrapTicks = 14, Separation = 0.8f, Helpers = [new(-80, 0.23f)] },
        new("gang-three", 5.0f, 5.4f, 10)
        {
            WrapTicks = 18, Separation = 0.8f, Helpers = [new(95, 0.18f), new(-120, 0.30f, 6.8f, "S")]
        },
        new("left-arm-carry", 6.2f, 6.0f, 35) { LeftArm = true, WrapTicks = 8, Separation = 0.9f },
        new("right-arm-carry", 6.2f, 6.0f, -35) { WrapTicks = 8, Separation = 0.9f },
        new("after-cut", 6.6f, 6.4f, 50) { CutDegrees = 55 },
        new("sideline", 7.0f, 7.2f, 75) { FieldY = -22.5f },
        new("stumbling", 5.0f, 5.8f, -30) { CarrierBalance = 0.35f, Separation = 0.9f },
        new("standing-catch", 0.6f, 7.4f, 160) { CarrierRole = "WR", CarrierMass = 86, Separation = 1.1f },
        new("strip-left", 5.6f, 6.0f, 120)
        {
            WrapTicks = 16, LeftArm = true, Separation = 0.9f, Family = TackleFamily.Strip
        }
    ];
}

/// <summary>
/// Committed snapshots and events the lab plays back: either a scripted tackle or a real 11v11 play from
/// <see cref="PlayDrill"/>. The lab feeds both to the shipping <see cref="ContactView"/>.
/// </summary>
internal sealed class TackleLabTape
{
    private const float Dt = 1f / 60f;
    private const int LeadTicks = 66;
    private const int HoldTicks = 200;

    public required string Name { get; init; }
    public required MatchSnapshot Initial { get; init; }
    public required IReadOnlyList<StepResult> Steps { get; init; }
    public required SimulationConfiguration Configuration { get; init; }
    public required IReadOnlyDictionary<PlayerId, ContactPresentationProfile> Profiles { get; init; }
    public required IReadOnlyDictionary<PlayerId, PlayerPhysicalProperties> Physical { get; init; }
    public required PlayerId Carrier { get; init; }
    public required PlayerId Tackler { get; init; }

    /// <summary>Step index of the attempt every time in the lab is measured from.</summary>
    public required int AttemptStep { get; init; }

    /// <summary>Step index at which the carrier is down, or -1.</summary>
    public required int DownStep { get; init; }
    /// <summary>What a scripted tackle asked for; null for a real play, which leaves everything to the game.</summary>
    public TackleScenario? Scenario { get; init; }

    public static TackleLabTape Script(TackleScenario scenario)
    {
        using MatchRunner reference = ContactDrill.Create(new ContactOptions(Seed: scenario.Seed));
        int count = 2 + scenario.Helpers.Count;
        var profiles = new Dictionary<PlayerId, ContactPresentationProfile>();
        var physical = new Dictionary<PlayerId, PlayerPhysicalProperties>();
        for (int i = 0; i < count; i++)
        {
            string role = i == 0 ? scenario.CarrierRole : i == 1 ? scenario.DefenderRole : scenario.Helpers[i - 2].Role;
            float height = i == 0 ? scenario.CarrierHeight : i == 1 ? scenario.DefenderHeight : 1.86f;
            float mass = i == 0 ? scenario.CarrierMass : i == 1 ? scenario.DefenderMass : 104f;
            profiles[new PlayerId(i + 1)] = new ContactPresentationProfile(role, height, 0.31f + (mass - 80f) * 0.0024f, mass);
            physical[new PlayerId(i + 1)] = new PlayerPhysicalProperties(mass, 6.4f, 9.4f, 6.4f, 8f, 7.4f, height, 1.04f);
        }

        // Carrier runs +X and is at `meet` on the attempt tick; the tackler arrives at the bearing and separation.
        Vector3 forward = Vector3.UnitX;
        var meet = new Vector3(0, scenario.FieldY, 0);
        Vector3 runVelocity = forward * scenario.CarrierSpeed;
        float cut = scenario.CutDegrees * MathF.PI / 180f;
        int cutTick = LeadTicks - (int)(scenario.CutSeconds / Dt);
        Vector3 preCut = new Vector3(MathF.Cos(cut), MathF.Sin(cut), 0) * scenario.CarrierSpeed;

        var positions = new Vector3[count];
        var velocities = new Vector3[count];
        var arrival = new int[count];
        var arrivalPoint = new Vector3[count];
        for (int i = 1; i < count; i++)
        {
            float bearing = (i == 1 ? scenario.BearingDegrees : scenario.Helpers[i - 2].BearingDegrees) * MathF.PI / 180f;
            float speed = i == 1 ? scenario.DefenderSpeed : scenario.Helpers[i - 2].SpeedMetersPerSecond;
            float delay = i == 1 ? 0f : scenario.Helpers[i - 2].DelaySeconds;
            arrival[i] = LeadTicks + (int)MathF.Round(delay / Dt);
            Vector3 carrierThen = meet + runVelocity * (i == 1 ? 0f : MathF.Min(delay, 0.12f));
            Vector3 offset = new Vector3(MathF.Cos(bearing), MathF.Sin(bearing), 0) * (i == 1 ? scenario.Separation : 0.85f);
            arrivalPoint[i] = carrierThen + offset;
            Vector3 carrierSpeedThen = i == 1 ? runVelocity : runVelocity * 0.3f;

            // Aim at where the carrier will be when the gap closes, as the pursuit AI does.
            float lead = 0.1f;
            Vector3 direction = Vector3.Normalize(-offset);
            for (int pass = 0; pass < 4; pass++)
            {
                Vector3 aim = carrierThen + carrierSpeedThen * lead - arrivalPoint[i];
                direction = aim.Length() > 0.01f ? Vector3.Normalize(aim) : direction;
                float closing = Vector3.Dot(direction * speed - carrierSpeedThen, Vector3.Normalize(-offset));
                lead = Math.Clamp((offset.Length() - 0.55f) / MathF.Max(closing, 1f), 0f, 0.35f);
            }

            velocities[i] = direction * speed;
        }

        positions[0] = meet - runVelocity * ((LeadTicks - cutTick) * Dt) - preCut * (cutTick * Dt);
        velocities[0] = cutTick > 0 && cut != 0 ? preCut : runVelocity;
        for (int i = 1; i < count; i++)
        {
            positions[i] = arrivalPoint[i] - velocities[i] * (arrival[i] * Dt);
        }

        var headings = new double[count];
        var statuses = new ContactStatus[count];
        var balances = new float[count];
        Array.Fill(balances, 1f);
        balances[0] = scenario.CarrierBalance;
        for (int i = 0; i < count; i++)
        {
            headings[i] = Math.Atan2(velocities[i].Y, velocities[i].X);
        }

        TackleOutcome outcome = TackleOutcome.None;
        PlayerId? lastTackler = null;
        bool ended = false;
        float closingSpeed = 0f;
        int resultTick = LeadTicks + scenario.WrapTicks;
        MatchSnapshot Snapshot(int tick)
        {
            var players = new PlayerSnapshot[count];
            var contacts = new PlayerContactSnapshot[count];
            for (int i = 0; i < count; i++)
            {
                double heading = FieldCoordinates.NormalizeHeadingRadians(headings[i]);
                players[i] = new PlayerSnapshot(new EntityId(i + 1), new PlayerId(i + 1), new TeamId(i == 0 ? 1 : 2),
                    positions[i], velocities[i], heading);
                contacts[i] = new PlayerContactSnapshot(new PlayerId(i + 1), statuses[i], balances[i]);
            }

            PlayerSnapshot owner = players[0];
            var facing = new Vector3(MathF.Cos((float)headings[0]), MathF.Sin((float)headings[0]), 0);
            var ball = new BallSnapshot(new FootballId(1), BallPhase.Possessed, owner.PlayerId,
                owner.PositionMeters + facing * 0.2f + new Vector3(facing.Y, -facing.X, 0) * 0.16f +
                Vector3.UnitZ * (scenario.CarrierHeight * 0.58f),
                owner.VelocityMetersPerSecond, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)headings[0]), Vector3.Zero);
            var passing = new PassingSnapshot(ball, new SimulationTick(0), default);
            var contact = new ContactSnapshot(contacts, [])
            {
                Diagnostics = new ContactDiagnostics(ended ? ContactRepState.Ended : ContactRepState.Live, lastTackler,
                    outcome, ended ? TackleReason.CarrierDowned : TackleReason.None, closingSpeed, null, FumbleReason.None,
                    null, null, ContestOutcome.None)
            };
            return new MatchSnapshot(reference.Snapshot.MatchId, new SimulationTick(tick), players, passing, contact);
        }

        MatchSnapshot initial = Snapshot(0);
        var steps = new List<StepResult>();
        int attemptStep = -1, downStep = -1;
        for (int tick = 1; tick <= LeadTicks + scenario.WrapTicks + HoldTicks; tick++)
        {
            var events = new List<(SimulationEventKind Kind, int Slot)>();
            if (!ended)
            {
                if (tick == cutTick && cut != 0)
                {
                    velocities[0] = runVelocity;
                }

                if (tick > LeadTicks)
                {
                    Advance(tick);
                }

                headings[0] = velocities[0].Length() > 0.4f
                    ? TurnToward(headings[0], Math.Atan2(velocities[0].Y, velocities[0].X), 9f * Dt)
                    : headings[0];
                for (int i = 0; i < count; i++)
                {
                    positions[i] += velocities[i] * Dt;
                }

                // The runtime never lets two standing bodies share a spot; neither does the tape.
                for (int i = 1; tick > LeadTicks && i < count; i++)
                {
                    Vector3 apart = positions[i] - positions[0];
                    float distance = apart.Length();
                    if (distance is > 0.01f and < 0.62f)
                    {
                        // Bumped off to the side he is already on.
                        var aside = new Vector3(0, apart.Y >= 0 ? 1 : -1, 0);
                        positions[i] += Vector3.Normalize(apart / distance + aside) * (0.62f - distance);
                    }
                }

                if (tick == LeadTicks)
                {
                    attemptStep = steps.Count;
                    lastTackler = new PlayerId(2);
                    Vector3 normal = Vector3.Normalize(positions[0] - positions[1]);
                    closingSpeed = MathF.Max(0f, Vector3.Dot(velocities[1] - velocities[0], normal));
                    events.Add((SimulationEventKind.TackleAttempted, 1));
                    if (scenario.WrapTicks > 0)
                    {
                        outcome = velocities[0].Length() > 3.5f ? TackleOutcome.DraggingCarrier : TackleOutcome.Wrapped;
                        statuses[1] = ContactStatus.Wrapping;
                        statuses[0] = ContactStatus.Wrapped;
                    }
                }

                if (tick == resultTick)
                {
                    Resolve(events);
                }
                else
                {
                    for (int i = 2; i < count; i++)
                    {
                        if (tick == arrival[i] && scenario.Helpers[i - 2].Attempts && statuses[0] == ContactStatus.Wrapped)
                        {
                            events.Add((SimulationEventKind.TackleAttempted, i));
                            statuses[i] = ContactStatus.Wrapping;
                        }
                    }
                }
            }

            MatchSnapshot snapshot = Snapshot(tick);
            int ordinal = 0;
            steps.Add(new StepResult(snapshot,
                [.. events.Select(e => new SimulationEvent(new SimulationTick(tick), ordinal++, e.Kind, new PlayerId(e.Slot + 1)))],
                []));
            if (ended && downStep < 0)
            {
                downStep = steps.Count - 1;
            }
        }

        return new TackleLabTape
        {
            Name = scenario.Name,
            Initial = initial,
            Steps = steps,
            Configuration = reference.Configuration,
            Profiles = profiles,
            Physical = physical,
            Carrier = new PlayerId(1),
            Tackler = new PlayerId(2),
            AttemptStep = attemptStep,
            DownStep = downStep,
            Scenario = scenario
        };

        void Advance(int tick)
        {
            bool wrapped = statuses[0] == ContactStatus.Wrapped;
            if (wrapped)
            {
                // The runtime scales a wrapped carrier's committed velocity by 0.85 every tick against his own drive.
                velocities[0] = velocities[0] * 0.85f + forward * MathF.Min(scenario.CarrierSpeed, 3f) * 0.075f;
                balances[0] = MathF.Max(0.36f, balances[0] - 0.02f);
                Vector3 gap = positions[0] - positions[1];
                float distance = gap.Length();
                velocities[1] = velocities[0] + gap / MathF.Max(distance, 0.01f) * Math.Clamp((distance - 0.68f) * 8f, -1f, 2.2f);
                headings[1] = Math.Atan2(gap.Y, gap.X);
            }
            else if (tick > resultTick)
            {
                bool dive = statuses[1] == ContactStatus.Stumbled;
                velocities[1] *= dive ? 0.90f : 0.955f;
                balances[1] = MathF.Min(1f, balances[1] + 0.012f);
                if (statuses[1] == ContactStatus.Stumbled && balances[1] > 0.75f)
                {
                    statuses[1] = ContactStatus.Open;
                }

                if (statuses[0] == ContactStatus.Stumbled)
                {
                    velocities[0] *= 0.99f;
                    balances[0] = MathF.Min(1f, balances[0] + 0.01f);
                    if (balances[0] > 0.8f)
                    {
                        statuses[0] = ContactStatus.Open;
                    }
                }
                else if (velocities[0].Length() < scenario.CarrierSpeed)
                {
                    velocities[0] += forward * 6f * Dt;
                }
            }

            for (int i = 2; i < count; i++)
            {
                if (tick > arrival[i])
                {
                    Vector3 gap = positions[0] - positions[i];
                    float distance = gap.Length();
                    velocities[i] = velocities[0] + gap / MathF.Max(distance, 0.01f) * Math.Clamp((distance - 0.72f) * 7f, -1f, 2f);
                }
            }
        }

        void Resolve(List<(SimulationEventKind Kind, int Slot)> events)
        {
            switch (scenario.Result)
            {
                case TackleLabResult.Down:
                    outcome = scenario.Helpers.Any(h => h.Attempts) ? TackleOutcome.Assisted : TackleOutcome.Completed;
                    statuses[0] = ContactStatus.Downed;
                    statuses[1] = ContactStatus.Wrapping;
                    balances[0] = 0.3f;
                    ended = true;
                    events.Add((SimulationEventKind.CarrierDowned, 0));
                    events.Add((SimulationEventKind.PracticeRepEnded, 0));
                    break;
                case TackleLabResult.Broken:
                    outcome = TackleOutcome.BrokenByCarrier;
                    statuses[0] = ContactStatus.Open;
                    statuses[1] = ContactStatus.Stumbled;
                    balances[1] = 0.48f;
                    events.Add((SimulationEventKind.TackleBroken, 0));
                    break;
                case TackleLabResult.Missed:
                    outcome = TackleOutcome.Missed;
                    statuses[1] = ContactStatus.Stumbled;
                    balances[1] = 0.5f;
                    events.Add((SimulationEventKind.TackleMissed, 1));
                    break;
                case TackleLabResult.Glancing:
                    outcome = TackleOutcome.Glancing;
                    balances[0] = MathF.Max(0f, balances[0] - 0.05f);
                    break;
                case TackleLabResult.Stumbled:
                    outcome = TackleOutcome.CarrierStumbled;
                    statuses[0] = ContactStatus.Stumbled;
                    balances[0] = 0.42f;
                    break;
            }
        }
    }

    /// <summary>A real 11v11 rep, trimmed to begin a second before its last tackle attempt.</summary>
    public static TackleLabTape? Play(PlayDefinition offense, PlayDefinition defense, ulong seed)
    {
        var options = new PlayOptions(offense, defense, CoverageShell.Man, seed, true, null, false, -20f, 1, true);
        using MatchRunner runner = PlayDrill.Create(options);
        var snapshots = new List<MatchSnapshot> { runner.Snapshot };
        var steps = new List<StepResult>();
        while (steps.Count < 900)
        {
            StepResult step = runner.AdvanceOneTick();
            steps.Add(step);
            snapshots.Add(step.Snapshot);
            if (step.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        int down = steps.FindIndex(step => step.Events.Any(e =>
            e.Kind is SimulationEventKind.CarrierDowned or SimulationEventKind.QuarterbackSacked));
        if (down < 0 || steps[down].Snapshot.Contact?.Diagnostics?.LastTackler is not { } tackler)
        {
            return null;
        }

        PlayerId carrier = steps[down].Events.First(e =>
            e.Kind is SimulationEventKind.CarrierDowned or SimulationEventKind.QuarterbackSacked).PlayerId;
        int attempt = down;
        while (attempt > 0 && down - attempt < 60 &&
               (steps[attempt].Snapshot.Contact!.Players.Any(p => p.Status == ContactStatus.Wrapped) || attempt == down) &&
               !steps[attempt].Events.Any(e => e.Kind == SimulationEventKind.TackleAttempted && e.PlayerId == tackler))
        {
            attempt--;
        }

        int start = Math.Max(0, attempt - 90);
        IReadOnlyDictionary<PlayerId, PlayVisual> visuals = PlayVisuals.Build(options);
        MatchSnapshot last = steps[^1].Snapshot;
        List<StepResult> trimmed = steps.GetRange(start, steps.Count - start);
        for (int i = 1; i <= HoldTicks; i++)
        {
            trimmed.Add(new StepResult(new MatchSnapshot(last.MatchId, new SimulationTick(last.Tick.Value + i), last.Players,
                last.Passing, last.Contact, last.Intelligence), [], []));
        }

        return new TackleLabTape
        {
            Name = FormattableString.Invariant($"play-{offense.Id}-{seed}"),
            Initial = snapshots[start],
            Steps = trimmed,
            Configuration = runner.Configuration,
            Profiles = visuals.ToDictionary(static p => p.Key, static p => new ContactPresentationProfile(p.Value.RoleLabel,
                p.Value.Physical.HeightMeters, p.Value.CollisionRadiusMeters, p.Value.Physical.MassKilograms)),
            Physical = visuals.ToDictionary(static p => p.Key, static p => p.Value.Physical),
            Carrier = carrier,
            Tackler = tackler,
            AttemptStep = attempt - start,
            DownStep = down - start
        };
    }

    private static double TurnToward(double from, double to, double limit)
    {
        double delta = FieldCoordinates.NormalizeHeadingRadians(to - from);
        return from + Math.Clamp(delta, -limit, limit);
    }
}

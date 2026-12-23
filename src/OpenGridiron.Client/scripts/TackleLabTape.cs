// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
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
    /// <summary>The play it was recorded from; null for a scripted hit.</summary>
    public PlayOptions? Called { get; init; }
    public required MatchSnapshot Initial { get; init; }
    /// <summary>How many ticks of the play were cut off before it.</summary>
    public int FirstStep { get; init; }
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
    /// <summary>The kick behind it: the opening tick, then one for every step. Null for a play from scrimmage.</summary>
    public IReadOnlyList<KickLiveSnapshot>? Kicks { get; init; }

    /// <summary>What a scripted tackle asked for; null for a real play, which leaves everything to the game.</summary>
    public TackleScenario? Scenario { get; init; }

    /// <summary>The same men with something else to do.</summary>
    public TackleLabTape With(IReadOnlyList<StepResult> steps) => new()
    {
        Name = Name,
        Initial = Initial,
        Steps = steps,
        Configuration = Configuration,
        Profiles = Profiles,
        Physical = Physical,
        Carrier = Carrier,
        Tackler = Tackler,
        AttemptStep = AttemptStep,
        DownStep = DownStep
    };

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
        var options = new PlayOptions(offense, defense, CoverageShell.Man, seed, true, null, false, -20f, 1, true) { SkilledMovement = true };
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
            FirstStep = start,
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

    /// <summary>
    /// A real 11v11 rep around its first <paramref name="wanted"/> event (or the snap), told from the player the event
    /// names and the man he is dealing with. Null when the rep has no such event.
    /// </summary>
    /// <summary>Changes of direction in degrees, a stop, or a held curve, looked for in the committed motion.</summary>
    private static (float From, float To)? Movement(string wanted) => wanted switch
    {
        "Cut20" => (15f, 35f),
        "Cut45" => (35f, 60f),
        "Cut80" => (60f, 100f),
        "Cut130" => (100f, 200f),
        "Stop" => (-1f, -1f),
        "Curve" => (-2f, -2f),
        "Across" => (-3f, -3f),
        "Back" => (-4f, -4f),
        "HipTurn" => (-5f, -5f),
        _ => null
    };

    private static (int Step, PlayerId Player)? Moment(List<MatchSnapshot> snapshots, (float From, float To) wanted, PlayerId? who)
    {
        (int Step, PlayerId Player, float Speed)? best = null;
        for (int p = 0; p < snapshots[0].Players.Count; p++)
        {
            PlayerId id = snapshots[0].Players[p].PlayerId;
            if (who is { } only && only != id)
            {
                continue;
            }

            int start = -1, quiet = 0;
            float turned = 0f, entry = 0f, held = 0f;
            for (int i = 1; i < snapshots.Count; i++)
            {
                Vector3 before = snapshots[i - 1].Players[p].VelocityMetersPerSecond, after = snapshots[i].Players[p].VelocityMetersPerSecond;
                float speed = after.Length();
                bool open = snapshots[i].Contact?.Players[p].Status == ContactStatus.Open;
                float rate = speed > 1f && before.Length() > 1f && open ? (float)FieldCoordinates.NormalizeHeadingRadians(
                    Math.Atan2(after.Y, after.X) - Math.Atan2(before.Y, before.X)) * 60f : 0f;
                if (wanted.From == -1f)
                {
                    if (open && i > 40 && speed < 1.5f && snapshots[i - 40].Players[p].VelocityMetersPerSecond.Length() is var was and > 5f)
                    {
                        Keep(i - 30, was);
                        break;
                    }
                }
                else if (wanted.From == -2f)
                {
                    held = speed > 5f && MathF.Abs(rate) is > 0.5f and < 2.2f ? held + 1f : 0f;
                    if (held > 36f)
                    {
                        Keep(i - 36, speed);
                        break;
                    }
                }
                else if (wanted.From <= -3f)
                {
                    double off = Math.Abs(FieldCoordinates.NormalizeHeadingRadians(
                        Math.Atan2(after.Y, after.X) - snapshots[i].Players[p].HeadingRadians)) * 57.3;
                    bool there = open && (wanted.From == -3f ? speed > 2.5f && off is > 55 and < 120 : speed > 1.6f && off > 130);
                    if (wanted.From == -5f && !there && held > 8f && open && speed > 1.5f && off < 90)
                    {
                        Keep(i, 4f + speed);
                        break;
                    }

                    // A change of facing passes through every angle; a turn is still a turn a moment later.
                    held = there ? held + 1f : wanted.From == -5f && off > 60 ? held : 0f;
                    if (wanted.From != -5f && held > 14f)
                    {
                        Keep(i - 8, 4f + speed);
                        break;
                    }
                }
                else if (MathF.Abs(rate) > 2.2f)
                {
                    (start, turned, entry) = start < 0 ? (i, 0f, before.Length()) : (start, turned, entry);
                    turned += rate / 60f;
                    quiet = 0;
                }
                else if (start >= 0 && ++quiet > 4)
                {
                    if (MathF.Abs(turned) * 57.3f >= wanted.From && MathF.Abs(turned) * 57.3f < wanted.To)
                    {
                        Keep(start, entry);
                    }

                    start = -1;
                }

                void Keep(int step, float at)
                {
                    if (at > (best?.Speed ?? 3f))
                    {
                        best = (Math.Min(step, snapshots.Count - 2), id, at);
                    }
                }
            }
        }

        return best is { } found ? (found.Step, found.Player) : null;
    }

    public static TackleLabTape? Around(PlayDefinition offense, PlayDefinition defense, ulong seed, string wanted,
        PlayerId? who = null, int? atStep = null, MovePress? press = null, SnapKind? snap = null, PressLook? look = null,
        IReadOnlyList<SlotAbilityOverride>? abilities = null)
    {
        var options = new PlayOptions(offense, defense, CoverageShell.Man, seed, press is null, abilities, false, press?.Line ?? -20f, 1, true)
        { SkilledMovement = true, Snap = snap, Press = look };
        using MatchRunner runner = PlayDrill.Create(options);
        var pad = new PlayController(runner);
        var snapshots = new List<MatchSnapshot> { runner.Snapshot };
        var steps = new List<StepResult>();
        while (steps.Count < 900)
        {
            press?.Play(pad, runner.Snapshot, steps.Count, offense);
            StepResult step = runner.AdvanceOneTick();
            steps.Add(step);
            snapshots.Add(step.Snapshot);
            if (step.Snapshot.Contact?.Diagnostics?.RepState == ContactRepState.Ended)
            {
                break;
            }
        }

        int at = 0;
        PlayerId focus = who ?? new PlayerId(3);
        PlayerId? partnered = null;
        if (wanted == nameof(ContactStatus.Floored))
        {
            // A status rather than an event: the block that puts a defender on his back.
            int fallen = -1;
            at = steps.FindIndex(step => (fallen = step.Snapshot.Contact!.Players.ToList()
                .FindIndex(static player => player.Status == ContactStatus.Floored)) >= 0);
            if (at < 0)
            {
                return null;
            }

            focus = steps[at].Snapshot.Contact!.Players[fallen].Player;
        }
        else if (wanted.StartsWith("Finish:", StringComparison.Ordinal))
        {
            // Finish:DriveBack, the tick a block is won that way.
            BlockFinishKind kind = Enum.Parse<BlockFinishKind>(wanted["Finish:".Length..]);
            at = steps.FindIndex(step => step.Snapshot.Contact!.Engagements.Any(block => block.Finish?.Kind == kind));
            if (at < 0)
            {
                return null;
            }

            EngagementSnapshot won = steps[at].Snapshot.Contact!.Engagements.First(block => block.Finish?.Kind == kind);
            focus = won.Finish!.Value.DefenderWins ? won.Blocker : won.Defender;
        }
        else if (wanted.StartsWith("Move:", StringComparison.Ordinal))
        {
            // Move:Juke, or Move:Truck:Broke for one that ended that way.
            string[] parts = wanted.Split(':');
            ContactActionKind move = Enum.Parse<ContactActionKind>(parts[1]);
            CarrierMoveOutcome? ended = parts.Length > 2 ? Enum.Parse<CarrierMoveOutcome>(parts[2]) : null;
            if (press is { PressedStep: < 0 })
            {
                return null;
            }

            at = steps.FindIndex(press?.PressedStep ?? 0, step => step.Snapshot.Contact?.CarrierMove is { } made && made.Move == move &&
                made.StartedTick == step.Snapshot.Tick && (ended is null || steps.Any(later =>
                    later.Snapshot.Contact?.CarrierMove is { } then && then.StartedTick == made.StartedTick && then.Outcome == ended)));
            if (at < 0)
            {
                return null;
            }

            focus = steps[at].Snapshot.Contact!.CarrierMove!.Value.Carrier;
        }
        else if (wanted.StartsWith("Press", StringComparison.Ordinal))
        {
            // Press, or Press:Missed for one that ended that way: the tick the hands land or should have.
            PressOutcome? ended = wanted.Contains(':') ? Enum.Parse<PressOutcome>(wanted[(wanted.IndexOf(':') + 1)..]) : null;
            PressSnapshot? row = steps[^1].Snapshot.Intelligence?.Press?.FirstOrDefault(pair =>
                (ended is null ? pair.ContactTick.Value > 0 : pair.Outcome == ended) && (who is null || pair.Receiver == who || pair.Defender == who));
            if (row is null)
            {
                return null;
            }

            at = Math.Clamp(row.ContactTick.Value > 0 ? (int)row.ContactTick.Value - 1 : 24, 0, steps.Count - 1);
            focus = row.Receiver;
            partnered = row.Defender;
        }
        else if (wanted.StartsWith("Recover", StringComparison.Ordinal) && wanted != nameof(SimulationEventKind.BallRecovered))
        {
            // Recover, Recover:Dive, Recover:Scoop:Secured or Recover:Fall:Bobble: the tick his hands get there.
            string[] parts = wanted.Split(':');
            RecoverySnapshot? Fits(StepResult step) => step.Snapshot.Contact?.LooseBall?.Attempts.FirstOrDefault(go =>
                (who is null || go.Player == who) && (parts.Length < 2 || go.Technique.ToString() == parts[1]) &&
                (parts.Length < 3 ? go.Phase != RecoveryPhase.Going : go.Phase.ToString() == parts[2] || go.Miss.ToString() == parts[2]));
            at = steps.FindIndex(step => Fits(step) is not null);
            if (at < 0)
            {
                return null;
            }

            focus = Fits(steps[at])!.Player;
        }
        else if (wanted.StartsWith("Pile:", StringComparison.Ordinal))
        {
            // Pile:2 or Pile:3, that many men with a hand on it.
            int men = int.Parse(wanted[5..], CultureInfo.InvariantCulture);
            at = steps.FindIndex(step => step.Snapshot.Contact?.LooseBall?.Attempts.Count(static go => go.Phase == RecoveryPhase.Contested) >= men);
            if (at < 0)
            {
                return null;
            }

            RecoverySnapshot[] on = [.. steps[at].Snapshot.Contact!.LooseBall!.Attempts.Where(static go => go.Phase == RecoveryPhase.Contested)];
            (focus, partnered) = (on[0].Player, on[1].Player);
        }
        else if (wanted.StartsWith("BackBlock", StringComparison.Ordinal))
        {
            // BackBlock:Chip, BackBlock:Cut:Fell, as the simulation rules it.
            string[] parts = wanted.Split(':');
            BackBlockSnapshot? Fits(StepResult step) => step.Snapshot.Contact?.BackBlocks?.FirstOrDefault(row => (parts.Length < 2 || row.Style.ToString() == parts[1]) &&
                (parts.Length < 3 ? row.Outcome != BackBlockOutcome.Coming : row.Outcome.ToString() == parts[2]) && (who is null || row.Back == who));
            at = steps.FindIndex(step => Fits(step) is not null);
            if (at < 0)
            {
                return null;
            }

            (focus, partnered) = (Fits(steps[at])!.Back, Fits(steps[at])!.Rusher);
        }
        else if (wanted.StartsWith("BackRead", StringComparison.Ordinal))
        {
            // BackRead:Seen, a back who has just found his man; BackRead:Released, one who has nobody and goes out.
            bool gone = wanted.EndsWith("Released", StringComparison.Ordinal);
            BackReadSnapshot? Fits(StepResult step) => step.Snapshot.Intelligence?.BackReads?.FirstOrDefault(row => row.Released == gone && (gone || row.Threat is not null) && (who is null || row.Back == who));
            at = steps.FindIndex(step => Fits(step) is not null);
            if (at < 0)
            {
                return null;
            }

            focus = Fits(steps[at])!.Back;
            partnered = Fits(steps[at])!.Threat;
        }
        else if (wanted.StartsWith("Route:", StringComparison.Ordinal))
        {
            // Route:PostCorner or Route:Dig: a receiver as he makes his break.
            string route = wanted["Route:".Length..];
            int slot = snapshots[0].Intelligence!.Players.ToList().FindIndex(row => row.Kind == AssignmentKind.PassRoute &&
                (row.Move == RouteMove.None ? row.Route.ToString() : row.Move.ToString()) == route && (who is null || row.Player == who));
            if (slot < 1)
            {
                return null;
            }

            focus = snapshots[0].Players[slot].PlayerId;
            // His first real turn, or where he has all but stopped.
            at = steps.FindIndex(Math.Min(45, steps.Count - 1), step => step.Snapshot.Players[slot].VelocityMetersPerSecond is var run &&
                (MathF.Abs(run.Y) > 0.6f * MathF.Abs(run.X) || run.Length() < 2f));
            if (at < 0)
            {
                return null;
            }
        }
        else if (Movement(wanted) is { } moves)
        {
            // Something he does with his feet rather than an event.
            if (Moment(snapshots, moves, who) is not { } sighted)
            {
                return null;
            }

            (at, focus) = sighted;
        }
        else if (atStep is { } chosen)
        {
            at = Math.Min(chosen, steps.Count - 1);
        }
        else if (wanted != "Snap")
        {
            SimulationEventKind kind = Enum.Parse<SimulationEventKind>(wanted, ignoreCase: true);
            at = steps.FindIndex(step => step.Events.Any(e => e.Kind == kind && (who is null || e.PlayerId == who)));
            if (at < 0)
            {
                return null;
            }

            focus = steps[at].Events.First(e => e.Kind == kind && (who is null || e.PlayerId == who)).PlayerId;
        }

        MatchSnapshot moment = steps[at].Snapshot;
        PlayerSnapshot self = moment.Players.First(p => p.PlayerId == focus);
        // The man a carrier move turned out to be for.
        PlayerId? met = wanted.StartsWith("Move:", StringComparison.Ordinal)
            ? steps.Skip(at).Take(50).SelectMany(static step => step.Events)
                .Where(static e => e.Kind == SimulationEventKind.TackleAttempted).Select(static e => (PlayerId?)e.PlayerId).FirstOrDefault()
            : null;
        PlayerId partner = partnered ?? met ?? Pairs(moment).Concat(Pairs(snapshots[at]))
            .Where(pair => pair.Blocker == focus || pair.Defender == focus)
            .Select(pair => pair.Blocker == focus ? pair.Defender : pair.Blocker)
            .Concat(moment.Players.Where(p => p.TeamId != self.TeamId)
                .OrderBy(p => Vector3.DistanceSquared(p.PositionMeters, self.PositionMeters)).Select(p => p.PlayerId))
            .First();
        // A route is measured from where he lined up, and a clip follows from the ones before it: those are watched from the snap.
        int start = atStep is not null || wanted.StartsWith("Route:", StringComparison.Ordinal) ? 0 : Math.Max(0, at - 45);
        MatchSnapshot last = steps[^1].Snapshot;
        List<StepResult> trimmed = steps.GetRange(start, steps.Count - start);
        for (int i = 1; i <= HoldTicks; i++)
        {
            trimmed.Add(new StepResult(new MatchSnapshot(last.MatchId, new SimulationTick(last.Tick.Value + i), last.Players,
                last.Passing, last.Contact, last.Intelligence), [], []));
        }

        IReadOnlyDictionary<PlayerId, PlayVisual> visuals = PlayVisuals.Build(options);
        int down = steps.FindIndex(step => step.Events.Any(e =>
            e.Kind is SimulationEventKind.CarrierDowned or SimulationEventKind.QuarterbackSacked));
        return new TackleLabTape
        {
            Name = FormattableString.Invariant($"{wanted.Replace(':', '-')}-{offense.Id}-{seed}"),
            Called = options,
            Initial = snapshots[start],
            FirstStep = start,
            Steps = trimmed,
            Configuration = runner.Configuration,
            Profiles = visuals.ToDictionary(static p => p.Key, static p => new ContactPresentationProfile(p.Value.RoleLabel,
                p.Value.Physical.HeightMeters, p.Value.CollisionRadiusMeters, p.Value.Physical.MassKilograms)),
            Physical = visuals.ToDictionary(static p => p.Key, static p => p.Value.Physical),
            Carrier = focus,
            Tackler = partner,
            AttemptStep = at - start,
            DownStep = down < 0 ? -1 : down - start
        };

        static IReadOnlyList<EngagementSnapshot> Pairs(MatchSnapshot snapshot) => snapshot.Contact?.Engagements ?? [];
    }

    public TackleLabTape Named(string name) => new()
    {
        Name = name,
        Called = Called,
        Initial = Initial,
        Steps = Steps,
        Configuration = Configuration,
        Profiles = Profiles,
        Physical = Physical,
        Carrier = Carrier,
        Tackler = Tackler,
        AttemptStep = AttemptStep,
        DownStep = DownStep
    };

    private static double TurnToward(double from, double to, double limit)
    {
        double delta = FieldCoordinates.NormalizeHeadingRadians(to - from);
        return from + Math.Clamp(delta, -limit, limit);
    }
}

/// <summary>
/// A player pressing a move: on a real play the computer runs until the ball carrier is in the situation asked for, then
/// the same typed commands a pad sends take over. <see cref="Moves"/> are pressed in turn, each as soon as it is offered.
/// </summary>
internal sealed class MovePress(IReadOnlyList<(ContactActionKind Kind, float Side)> moves)
{
    private const int HeldTicks = 45;
    private int _next;
    private PlayerId _carrier;
    private MoveIntent _run;

    public IReadOnlyList<(ContactActionKind Kind, float Side)> Moves => moves;
    /// <summary>Line of scrimmage along the field; the goal line is at 45.7.</summary>
    public float Line { get; init; } = -20f;
    public (float From, float To) Seconds { get; init; } = (0.15f, 0.40f);
    public (float From, float To) Speed { get; init; } = (0f, 12f);
    /// <summary>Degrees from the way he runs to the man coming, on either side.</summary>
    public (float From, float To) Bearing { get; init; } = (0f, 180f);
    /// <summary>Metres still to go to the goal line.</summary>
    public (float From, float To) Goal { get; init; } = (-1f, 200f);
    /// <summary>Runs for the near front pylon instead of where the computer would take him.</summary>
    public bool Corner { get; init; }
    /// <summary>Metres to the nearer sideline.</summary>
    public (float From, float To) Sideline { get; init; } = (-1f, 99f);
    /// <summary>Waits until somebody has hold of him.</summary>
    public bool Held { get; init; }
    public int PressedStep { get; private set; } = -1;

    public static MovePress? Parse(Func<string, string?> option)
    {
        if (option("--press") is not { } list)
        {
            return null;
        }

        (float, float) Range(string name, (float, float) otherwise) => option(name)?.Split('~') is [var a, var b]
            ? (float.Parse(a, CultureInfo.InvariantCulture), float.Parse(b, CultureInfo.InvariantCulture)) : otherwise;
        return new MovePress([.. list.Split(',').Select(static move => move.Split(':')).Select(static part =>
            (Enum.Parse<ContactActionKind>(part[0]), part.Length > 1 ? float.Parse(part[1], CultureInfo.InvariantCulture) : 0f))])
        {
            Line = option("--line") is { } line ? float.Parse(line, CultureInfo.InvariantCulture) : -20f,
            Seconds = Range("--within", (0.15f, 0.40f)),
            Speed = Range("--speed", (0f, 12f)),
            Bearing = Range("--bearing", (0f, 180f)),
            Goal = Range("--goal", (-1f, 200f)),
            Sideline = Range("--sideline", (-1f, 99f)),
            Corner = option("--to") == "corner",
            Held = option("--status") == "held"
        };
    }

    /// <summary>The same situation, from the start, for the next play.</summary>
    public MovePress Fresh() => new(moves) { Line = Line, Seconds = Seconds, Speed = Speed, Bearing = Bearing, Goal = Goal, Sideline = Sideline, Corner = Corner, Held = Held };

    public void Play(PlayController pad, MatchSnapshot now, int step, PlayDefinition offense)
    {
        if (now.Passing?.Ball.Owner == PlayDrill.QuarterbackId && step < PlayDrill.ExchangeEndTick(offense) &&
            PlayDrill.HandoffTarget(offense) is { } back)
        {
            // Nobody is throwing here: he gives it to the back as practice does for a player who touches nothing.
            pad.Submit(PlayDrill.Controller, PlayDrill.QuarterbackId, default, BallIntent.Handoff(back));
            return;
        }

        if (now.Contact?.CarrierMove is not { } state || now.Passing?.Ball is not { Phase: BallPhase.Possessed, Owner: { } owner })
        {
            return;
        }

        PlayerSnapshot self = now.Players[owner.Value - 1];
        var velocity = new Vector2(self.VelocityMetersPerSecond.X, self.VelocityMetersPerSecond.Y);
        if (PressedStep < 0)
        {
            if (!Offered(state.Available, moves[0].Kind) || state.Outcome == CarrierMoveOutcome.Active || !Suits(now, self, velocity))
            {
                if (Corner)
                {
                    FieldDimensions field = FieldDimensions.Reference;
                    Vector2 way = Vector2.Normalize(new Vector2((float)field.GoalLineXMeters + 1f - self.PositionMeters.X,
                        (self.PositionMeters.Y < 0f ? -1f : 1f) * ((float)field.SidelineYMeters - 1.2f) - self.PositionMeters.Y));
                    pad.Submit(PlayDrill.Controller, owner, new MoveIntent(way.X, way.Y, true));
                }

                return;
            }

            (PressedStep, _carrier) = (step, owner);
            Vector2 on = Vector2.Normalize(velocity);
            _run = new MoveIntent(on.X, on.Y, true);
        }

        if (owner != _carrier || step - PressedStep > HeldTicks)
        {
            return;
        }

        ContactIntent action = default;
        if (_next < moves.Count && Offered(state.Available, moves[_next].Kind))
        {
            action = Intent(moves[_next++]);
        }

        pad.Submit(PlayDrill.Controller, owner, _run, default, action);
    }

    private static bool Offered(CarrierMoveAvailability available, ContactActionKind kind) =>
        (available & CarrierMoveInput.Flag(kind)) != 0;

    private static ContactIntent Intent((ContactActionKind Kind, float Side) move) => move.Kind switch
    {
        ContactActionKind.Juke => ContactIntent.Juke(move.Side),
        ContactActionKind.Spin => ContactIntent.Spin(move.Side),
        ContactActionKind.StiffArm => ContactIntent.StiffArm(),
        ContactActionKind.Truck => ContactIntent.Truck(),
        ContactActionKind.Hurdle => ContactIntent.Hurdle(),
        ContactActionKind.Slide => ContactIntent.Slide(),
        _ => ContactIntent.Dive()
    };

    private bool Suits(MatchSnapshot now, PlayerSnapshot self, Vector2 velocity)
    {
        float speed = velocity.Length();
        float toGo = (float)FieldDimensions.Reference.GoalLineXMeters - self.PositionMeters.X;
        float wide = (float)FieldDimensions.Reference.SidelineYMeters - MathF.Abs(self.PositionMeters.Y);
        if (wide < Sideline.From || wide > Sideline.To || speed < MathF.Max(1f, Speed.From) || speed > Speed.To || toGo < Goal.From || toGo > Goal.To)
        {
            return false;
        }

        if (Held || Seconds.To >= 9f)
        {
            return !Held || now.Contact!.Players[(int)self.PlayerId.Value - 1].Status == ContactStatus.Wrapped;
        }

        for (int i = 0; i < now.Players.Count; i++)
        {
            PlayerSnapshot other = now.Players[i];
            if (other.TeamId == self.TeamId || now.Contact!.Players[i].Status is not (ContactStatus.Open or ContactStatus.Stumbled))
            {
                continue;
            }

            var gap = new Vector2(other.PositionMeters.X - self.PositionMeters.X, other.PositionMeters.Y - self.PositionMeters.Y);
            float distance = gap.Length();
            float closing = Vector2.Dot(velocity - new Vector2(other.VelocityMetersPerSecond.X, other.VelocityMetersPerSecond.Y), gap / distance);
            float seconds = closing > 0.5f ? (distance - 0.85f) / closing : 9f;
            double off = Math.Abs(FieldCoordinates.NormalizeHeadingRadians(
                Math.Atan2(gap.Y, gap.X) - Math.Atan2(velocity.Y, velocity.X))) * 57.3;
            if (seconds >= Seconds.From && seconds <= Seconds.To && off >= Bearing.From && off <= Bearing.To)
            {
                return true;
            }
        }

        return false;
    }
}
